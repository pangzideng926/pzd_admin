using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Roles.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Roles;

public interface IFieldPermService
{
    Task<FieldPermFormDto> GetFieldPermsAsync(long roleId, long formId, CancellationToken ct = default);
    Task SaveFieldPermsAsync(long roleId, long formId, SaveFieldPermsRequest request, CancellationToken ct = default);
}

public sealed class FieldPermService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IMemoryCache cache) : IFieldPermService
{
    public async Task<FieldPermFormDto> GetFieldPermsAsync(
        long roleId,
        long formId,
        CancellationToken ct = default)
    {
        var roleExists = await db.Queryable<SysRole>()
            .AnyAsync(r => r.Id == roleId, ct);
        if (!roleExists)
        {
            throw new BizException("角色不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var form = await db.Queryable<LcForm>()
            .Where(f => f.Id == formId)
            .FirstAsync(ct)
            ?? throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var savedPerms = await db.Queryable<SysFieldPerm>()
            .Where(fp => fp.RoleId == roleId && fp.FormId == formId)
            .ToListAsync(ct);

        var modeByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var perm in savedPerms)
        {
            if (!string.IsNullOrWhiteSpace(perm.FieldPath))
            {
                modeByPath[perm.FieldPath] = NormalizeMode(perm.Mode);
            }
        }

        var tables = await db.Queryable<LcTable>()
            .Where(t => t.FormId == formId && t.Status == LcMetaStatus.Active)
            .OrderBy(t => t.Role)
            .OrderBy(t => t.Sort)
            .ToListAsync(ct);

        var groups = new List<FieldPermGroupDto>();

        if (tables.Count > 0)
        {
            var tableIds = tables.Select(t => t.Id).ToList();
            var columns = await db.Queryable<LcColumn>()
                .Where(c => tableIds.Contains(c.TableId) && c.Status == LcMetaStatus.Active)
                .OrderBy(c => c.Sort)
                .ToListAsync(ct);

            var colsByTableId = columns
                .GroupBy(c => c.TableId)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var table in tables)
            {
                var tableCols = colsByTableId.GetValueOrDefault(table.Id, []);
                var isMain = table.Role == LcTableRole.Main;
                var fields = tableCols.Select(col =>
                {
                    var fieldPath = isMain ? col.Code : $"{table.Code}.{col.Code}";
                    var mode = modeByPath.TryGetValue(fieldPath, out var savedMode)
                        ? savedMode
                        : FieldPermissionMode.Editable;

                    return new FieldPermItemDto
                    {
                        FieldPath = fieldPath,
                        Code = col.Code,
                        Label = col.Name,
                        DataType = col.DataType,
                        Mode = mode
                    };
                }).ToList();

                groups.Add(new FieldPermGroupDto
                {
                    TableCode = table.Code,
                    TableName = table.Name,
                    Role = table.Role,
                    Fields = fields
                });
            }
        }
        else if (!string.IsNullOrWhiteSpace(form.DesignJson))
        {
            var compiled = LowCodeMetaValidator.ParseValidateAndCompile(form.Code, form.DesignJson);
            foreach (var table in compiled.AllTables)
            {
                var isMain = table.Role == LcTableRole.Main;
                var fields = table.Columns.Select(col =>
                {
                    var fieldPath = isMain ? col.Code : $"{table.Code}.{col.Code}";
                    var mode = modeByPath.TryGetValue(fieldPath, out var savedMode)
                        ? savedMode
                        : FieldPermissionMode.Editable;

                    return new FieldPermItemDto
                    {
                        FieldPath = fieldPath,
                        Code = col.Code,
                        Label = col.Name,
                        DataType = col.DataType,
                        Mode = mode
                    };
                }).ToList();

                groups.Add(new FieldPermGroupDto
                {
                    TableCode = table.Code,
                    TableName = table.Name,
                    Role = table.Role,
                    Fields = fields
                });
            }
        }

        return new FieldPermFormDto
        {
            FormId = form.Id,
            FormCode = form.Code,
            FormName = form.Name,
            Groups = groups
        };
    }

    public async Task SaveFieldPermsAsync(
        long roleId,
        long formId,
        SaveFieldPermsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var roleExists = await db.Queryable<SysRole>()
            .AnyAsync(r => r.Id == roleId, ct);
        if (!roleExists)
        {
            throw new BizException("角色不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var formExists = await db.Queryable<LcForm>()
            .AnyAsync(f => f.Id == formId, ct);
        if (!formExists)
        {
            throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        var deduped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in request.Items ?? [])
        {
            var path = item.FieldPath?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                throw new BizException("字段路径不能为空");
            }

            if (item.Mode is not (FieldPermissionMode.Hidden
                or FieldPermissionMode.ReadOnly
                or FieldPermissionMode.Editable))
            {
                throw new BizException($"无效的字段权限模式 '{item.Mode}'");
            }

            deduped[path] = item.Mode;
        }

        var entities = deduped.Select(kvp => new SysFieldPerm
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RoleId = roleId,
            FormId = formId,
            FieldPath = kvp.Key,
            Mode = kvp.Value
        }).ToList();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteAsync<SysFieldPerm>(
                fp => fp.TenantId == tenantId && fp.RoleId == roleId && fp.FormId == formId,
                currentUser.UserId);

            if (entities.Count > 0)
            {
                await db.Insertable(entities).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        });

        if (tenantId > 0)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }
    }

    private static string NormalizeMode(string? mode) => mode switch
    {
        FieldPermissionMode.Hidden => FieldPermissionMode.Hidden,
        FieldPermissionMode.ReadOnly => FieldPermissionMode.ReadOnly,
        _ => FieldPermissionMode.Editable
    };
}
