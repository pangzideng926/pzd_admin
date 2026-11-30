using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Publish;

public interface ILowCodePublishService
{
    Task<PublishPreviewDto> PreviewAsync(long formId, CancellationToken ct = default);
    Task<PublishOutcome> PublishAsync(long formId, PublishFormRequest request, CancellationToken ct = default);
}

public sealed class LowCodePublishService(
    ISqlSugarClient db,
    ILowCodeDdlExecutor ddlExecutor,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMemoryCache cache) : ILowCodePublishService
{
    public async Task<PublishPreviewDto> PreviewAsync(long formId, CancellationToken ct = default)
    {
        var form = await LoadFormAsync(formId, ct);
        var compiled = LowCodeMetaValidator.ParseValidateAndCompile(form.Code, form.DesignJson);
        var (existingTables, existingColumns) = await LoadExistingMetaAsync(form.Id, ct);
        var diff = DdlDiffCalculator.Calculate(compiled, existingTables, existingColumns);

        return new PublishPreviewDto
        {
            HasDestructiveChanges = diff.HasDestructiveChanges,
            Changes = diff.Changes
        };
    }

    public async Task<PublishOutcome> PublishAsync(
        long formId,
        PublishFormRequest request,
        CancellationToken ct = default)
    {
        var form = await LoadFormAsync(formId, ct);
        var compiled = LowCodeMetaValidator.ParseValidateAndCompile(form.Code, form.DesignJson);
        var (existingTables, existingColumns) = await LoadExistingMetaAsync(form.Id, ct);
        var diff = DdlDiffCalculator.Calculate(compiled, existingTables, existingColumns);

        if (diff.HasDestructiveChanges && !request.ConfirmDestructive)
        {
            return PublishOutcome.NeedConfirmation(diff.Changes);
        }

        var now = DateTime.UtcNow;
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var newVersion = form.Version + 1;
        var metaJson = JsonSerializer.Serialize(compiled, AdminJsonOptions.Default);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            // 1. Execute DDL (create tables / alter columns / SQLite table rebuild)
            await ddlExecutor.ExecuteAsync(db, diff, ct);

            // 2. Sync lc_table and lc_column metadata
            await SyncMetadataAsync(form.Id, form.TenantId, diff, ct);

            // 3. Record version snapshot
            var versionEntity = new LcFormVersion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = form.TenantId,
                FormId = form.Id,
                Version = newVersion,
                DesignJson = form.DesignJson,
                MetaJson = metaJson,
                PublishedBy = currentUser.UserId ?? 0,
                PublishedAt = now
            };
            await db.Insertable(versionEntity).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            // 4. Create or update sys_menu & permissions
            var menuId = await SyncMenuAndPermissionsAsync(
                form,
                request.ParentMenuId,
                tenantId,
                now,
                ct);

            // 5. Update lc_form status & version
            form.Status = LcFormStatus.Published;
            form.Version = newVersion;
            form.PublishedAt = now;
            form.MenuId = menuId;

            await db.Updateable(form)
                .UpdateColumns(f => new
                {
                    f.Status,
                    f.Version,
                    f.PublishedAt,
                    f.MenuId,
                    f.UpdatedAt,
                    f.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        });

        PermissionCacheKeys.BumpGlobalVersion(cache);
        if (tenantId > 0)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }

        return PublishOutcome.Succeeded(LowCodeDesignService.ToDto(form), diff.Changes);
    }

    private async Task<LcForm> LoadFormAsync(long formId, CancellationToken ct)
        => await db.Queryable<LcForm>()
               .Where(f => f.Id == formId)
               .FirstAsync(ct)
           ?? throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<(List<LcTable> Tables, List<LcColumn> Columns)> LoadExistingMetaAsync(
        long formId,
        CancellationToken ct)
    {
        var tables = await db.Queryable<LcTable>()
            .Where(t => t.FormId == formId)
            .ToListAsync(ct);

        if (tables.Count == 0)
            return (tables, []);

        var tableIds = tables.Select(t => t.Id).ToList();
        var columns = await db.Queryable<LcColumn>()
            .Where(c => tableIds.Contains(c.TableId))
            .ToListAsync(ct);

        return (tables, columns);
    }

    private async Task SyncMetadataAsync(long formId, long tenantId, DdlDiffResult diff, CancellationToken ct)
    {
        foreach (var tablePlan in diff.TablePlans)
        {
            if (tablePlan.Action == TableDdlAction.CreateTable)
            {
                var table = new LcTable
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    FormId = formId,
                    Role = tablePlan.Role,
                    Code = tablePlan.Code,
                    PhysicalName = tablePlan.PhysicalName,
                    Name = tablePlan.Name,
                    Sort = tablePlan.Sort,
                    Status = LcMetaStatus.Active
                };
                await db.Insertable(table).EnableDiffLogEvent().ExecuteCommandAsync(ct);

                var cols = tablePlan.Columns
                    .Where(c => c.Target is not null)
                    .Select(c => BuildNewColumnEntity(tenantId, table.Id, c.Target!))
                    .ToList();

                if (cols.Count > 0)
                {
                    await db.Insertable(cols).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }

                continue;
            }

            if (tablePlan.ExistingTable is null)
                continue;

            var existingTable = tablePlan.ExistingTable;
            if (tablePlan.Action == TableDdlAction.DisableTable)
            {
                existingTable.Status = LcMetaStatus.Disabled;
                await db.Updateable(existingTable)
                    .UpdateColumns(t => new { t.Status, t.UpdatedAt, t.UpdatedBy })
                    .EnableDiffLogEvent()
                    .ExecuteCommandAsync(ct);

                foreach (var colPlan in tablePlan.Columns.Where(c => c.Existing is not null && c.Existing.Status == LcMetaStatus.Active))
                {
                    var col = colPlan.Existing!;
                    col.Status = LcMetaStatus.Disabled;
                    await db.Updateable(col)
                        .UpdateColumns(c => new { c.Status, c.UpdatedAt, c.UpdatedBy })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }

                continue;
            }

            // Active or re-enabled table
            existingTable.Status = LcMetaStatus.Active;
            existingTable.Name = tablePlan.Name;
            existingTable.Sort = tablePlan.Sort;
            await db.Updateable(existingTable)
                .UpdateColumns(t => new { t.Status, t.Name, t.Sort, t.UpdatedAt, t.UpdatedBy })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            var newColsToInsert = new List<LcColumn>();
            foreach (var colPlan in tablePlan.Columns)
            {
                if (colPlan.Action == ColumnDdlAction.Add && colPlan.Target is not null)
                {
                    newColsToInsert.Add(BuildNewColumnEntity(tenantId, existingTable.Id, colPlan.Target));
                }
                else if (colPlan.Action == ColumnDdlAction.Disable && colPlan.Existing is not null)
                {
                    var col = colPlan.Existing;
                    col.Status = LcMetaStatus.Disabled;
                    await db.Updateable(col)
                        .UpdateColumns(c => new { c.Status, c.UpdatedAt, c.UpdatedBy })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }
                else if (colPlan.Target is not null && colPlan.Existing is not null)
                {
                    var col = colPlan.Existing;
                    var target = colPlan.Target;
                    col.Status = LcMetaStatus.Active;
                    col.Name = target.Name;
                    col.DataType = target.DataType;
                    col.Length = target.Length;
                    col.Precision = target.Precision;
                    col.Scale = target.Scale;
                    col.Required = target.Required;
                    col.Unique = target.Unique;
                    col.DefaultValue = target.DefaultValue;
                    col.DictCode = target.DictCode;
                    col.Sort = target.Sort;

                    await db.Updateable(col)
                        .UpdateColumns(c => new
                        {
                            c.Status,
                            c.Name,
                            c.DataType,
                            c.Length,
                            c.Precision,
                            c.Scale,
                            c.Required,
                            c.Unique,
                            c.DefaultValue,
                            c.DictCode,
                            c.Sort,
                            c.UpdatedAt,
                            c.UpdatedBy
                        })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }
            }

            if (newColsToInsert.Count > 0)
            {
                await db.Insertable(newColsToInsert).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        }
    }

    private static LcColumn BuildNewColumnEntity(long tenantId, long tableId, CompiledColumnMeta target) => new()
    {
        Id = SnowFlakeSingle.Instance.NextId(),
        TenantId = tenantId,
        TableId = tableId,
        Code = target.Code,
        Name = target.Name,
        DataType = target.DataType,
        Length = target.Length,
        Precision = target.Precision,
        Scale = target.Scale,
        Required = target.Required,
        Unique = target.Unique,
        DefaultValue = target.DefaultValue,
        DictCode = target.DictCode,
        Status = LcMetaStatus.Active,
        Sort = target.Sort
    };

    private async Task<long> SyncMenuAndPermissionsAsync(
        LcForm form,
        long? requestedParentMenuId,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        if (form.MenuId.HasValue)
        {
            var existingMenu = await db.Queryable<SysMenu>()
                .Where(m => m.Id == form.MenuId.Value && !m.IsDeleted)
                .FirstAsync(ct);

            if (existingMenu is not null)
            {
                existingMenu.Title = form.Name;
                await db.Updateable(existingMenu)
                    .UpdateColumns(m => new { m.Title, m.UpdatedAt, m.UpdatedBy })
                    .EnableDiffLogEvent()
                    .ExecuteCommandAsync(ct);

                return existingMenu.Id;
            }
        }

        // First publish: create sys_menu + 4 child buttons
        var parentMenuId = await ResolveParentMenuIdAsync(requestedParentMenuId, tenantId, ct);

        var maxSort = await db.Queryable<SysMenu>()
            .Where(m => m.ParentId == parentMenuId && !m.IsDeleted)
            .MaxAsync(m => (int?)m.Sort) ?? 0;

        var viewPermCode = $"lc:{form.Code}:view";
        var permConflict = await db.Queryable<SysMenu>()
            .AnyAsync(m => !m.IsDeleted && m.PermissionCode == viewPermCode && m.LowCodeFormId != form.Id, ct);
        if (permConflict)
        {
            throw new BizException($"菜单权限标识 '{viewPermCode}' 已存在");
        }

        var menu = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = parentMenuId,
            Type = MenuType.Menu,
            Title = form.Name,
            Path = $"/lowcode/runtime/{form.Code}",
            Component = "lowcode/runtime",
            Icon = "TableOutlined",
            PermissionCode = viewPermCode,
            Sort = maxSort + 1,
            Visible = true,
            KeepAlive = false,
            LowCodeFormId = form.Id,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };

        var buttons = new List<SysMenu>
        {
            BuildButtonMenu(menu.Id, form.Id, "新增", $"lc:{form.Code}:add", 1, now),
            BuildButtonMenu(menu.Id, form.Id, "编辑", $"lc:{form.Code}:edit", 2, now),
            BuildButtonMenu(menu.Id, form.Id, "删除", $"lc:{form.Code}:delete", 3, now),
            BuildButtonMenu(menu.Id, form.Id, "打印", $"lc:{form.Code}:print", 4, now)
        };

        await db.Insertable(menu).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        await db.Insertable(buttons).EnableDiffLogEvent().ExecuteCommandAsync(ct);

        var allCreatedIds = new List<long>(5) { menu.Id };
        allCreatedIds.AddRange(buttons.Select(b => b.Id));

        if (tenantId > 0)
        {
            await GrantMenusToTenantAndAdminRolesAsync(tenantId, allCreatedIds, now, ct);
        }

        return menu.Id;
    }

    private async Task<long> ResolveParentMenuIdAsync(
        long? requestedParentMenuId,
        long tenantId,
        CancellationToken ct)
    {
        if (requestedParentMenuId.HasValue && requestedParentMenuId.Value > 0)
        {
            var parent = await db.Queryable<SysMenu>()
                .Where(m => m.Id == requestedParentMenuId.Value && !m.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的上级菜单不存在");

            if (parent.Type == MenuType.Button)
                throw new BizException("不能将表单发布到按钮类型菜单下");

            if (!currentUser.IsSuperAdmin && tenantId > 0)
            {
                using (db.WithoutTenantFilter())
                {
                    var hasAccess = await db.Queryable<SysTenantMenu>()
                        .AnyAsync(tm => tm.TenantId == tenantId && tm.MenuId == parent.Id && !tm.IsDeleted, ct);
                    if (!hasAccess)
                        throw new BizException("当前租户无权使用指定的上级菜单");
                }
            }

            return parent.Id;
        }

        var defaultLowCodeDir = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && (m.Path == "/lowcode" || m.Title == "低代码平台"))
            .OrderBy(m => m.Sort)
            .FirstAsync(ct);

        return defaultLowCodeDir?.Id ?? 0;
    }

    private async Task GrantMenusToTenantAndAdminRolesAsync(
        long tenantId,
        IReadOnlyList<long> menuIds,
        DateTime now,
        CancellationToken ct)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existingTenantMenus = (await db.Queryable<SysTenantMenu>()
                    .Where(tm => tm.TenantId == tenantId && menuIds.Contains(tm.MenuId) && !tm.IsDeleted)
                    .Select(tm => tm.MenuId)
                    .ToListAsync(ct))
                .ToHashSet();

            var tenantGrants = menuIds
                .Where(id => !existingTenantMenus.Contains(id))
                .Select(id => new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MenuId = id,
                    CreatedAt = now,
                    UpdatedAt = now
                })
                .ToList();

            if (tenantGrants.Count > 0)
            {
                await db.Insertable(tenantGrants).ExecuteCommandAsync(ct);
            }

            // Grant to current tenant's admin roles (if any)
            var tenantAdminUserIds = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && u.IsTenantAdmin && !u.IsDeleted)
                .Select(u => u.Id)
                .ToListAsync(ct);

            var roleIdsFromAdmins = tenantAdminUserIds.Count > 0
                ? await db.Queryable<SysUserRole>()
                    .Where(ur => ur.TenantId == tenantId && tenantAdminUserIds.Contains(ur.UserId) && !ur.IsDeleted)
                    .Select(ur => ur.RoleId)
                    .ToListAsync(ct)
                : [];

            var namedAdminRoleIds = await db.Queryable<SysRole>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted
                            && (r.Code == "admin" || r.Code == "tenant_admin"))
                .Select(r => r.Id)
                .ToListAsync(ct);

            var adminRoleIds = roleIdsFromAdmins
                .Concat(namedAdminRoleIds)
                .Distinct()
                .ToList();

            if (adminRoleIds.Count == 0)
                return;

            var existingRoleMenus = await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId
                             && adminRoleIds.Contains(rm.RoleId)
                             && menuIds.Contains(rm.MenuId)
                             && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct);

            var existingSet = existingRoleMenus
                .Select(x => (x.RoleId, x.MenuId))
                .ToHashSet();

            var roleGrants = new List<SysRoleMenu>();
            foreach (var roleId in adminRoleIds)
            {
                foreach (var menuId in menuIds)
                {
                    if (!existingSet.Contains((roleId, menuId)))
                    {
                        roleGrants.Add(new SysRoleMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            RoleId = roleId,
                            MenuId = menuId,
                            CreatedAt = now,
                            UpdatedAt = now
                        });
                    }
                }
            }

            if (roleGrants.Count > 0)
            {
                await db.Insertable(roleGrants).ExecuteCommandAsync(ct);
            }
        }
    }

    private static SysMenu BuildButtonMenu(
        long parentId,
        long formId,
        string title,
        string permissionCode,
        int sort,
        DateTime now) => new()
    {
        Id = SnowFlakeSingle.Instance.NextId(),
        ParentId = parentId,
        Type = MenuType.Button,
        Title = title,
        Path = null,
        Component = null,
        Icon = null,
        PermissionCode = permissionCode,
        Sort = sort,
        Visible = false,
        KeepAlive = false,
        LowCodeFormId = formId,
        Client = MenuClient.All,
        CreatedAt = now,
        UpdatedAt = now
    };
}
