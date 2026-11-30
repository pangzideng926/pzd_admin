using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>qm_defect_category</c> 不良分类系统表数据源声明（树形结构，Spec §9.7）。
/// </summary>
public sealed class QmDefectCategorySystemPageSource : ISystemPageSource
{
    public const string SourceCode = "qm_defect_category";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("parent_id", "上级分类", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("code", "分类编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "分类名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("tree_path", "树路径", "string", Length: 500, Control: "input", Editable: false, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 255, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetails =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    public string Code => SourceCode;
    public string Name => "不良分类";
    public string Category => "quality";
    public string AuditMode => "none";
    public string HeaderTable => "qm_defect_category";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetails;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = [];
    public IReadOnlyList<string> FilterableFields { get; } = ["parent_id", "code", "name", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["code", "name", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>qm_defect_category</c> 不良分类系统表写入适配器（维护 <c>tree_path</c> 并拦截自环与子孙循环）。
/// </summary>
public sealed class QmDefectCategorySystemPageWriter(
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => QmDefectCategorySystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "不良分类");
        ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "不良分类");

        var duplicate = await context.Db.Queryable<QmDefectCategory>()
            .Where(x => x.Code == code && (!context.IsUpdate || x.Id != context.RecordId))
            .AnyAsync(ct);
        if (duplicate)
            throw new BizException($"不良分类编码 '{code}' 已存在", 422, 422);

        QmDefectCategory? existing = null;
        if (context.IsUpdate)
        {
            existing = await context.Db.Queryable<QmDefectCategory>()
                .Where(x => x.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("不良分类不存在", 404, 404);

            var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
            if (existing.Status == MasterDataStatus.Enabled && nextStatus == MasterDataStatus.Disabled)
            {
                await referenceGuard.EnsureCanDisableAsync(SourceCode, existing.Id, ct);
            }
        }
        else
        {
            ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, MasterDataStatus.Enabled);
        }

        var parentId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "parent_id") ?? 0L;
        if (parentId < 0)
            throw new BizException("上级分类无效", 422, 422);

        if (parentId > 0)
        {
            if (context.IsUpdate && parentId == context.RecordId)
                throw new BizException("上级分类不能选择自身", 422, 422);

            var parent = await context.Db.Queryable<QmDefectCategory>()
                .Where(x => x.Id == parentId)
                .FirstAsync(ct)
                ?? throw new BizException("上级不良分类不存在", 422, 422);

            if ((!context.IsUpdate || existing?.ParentId != parentId)
                && parent.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"上级不良分类 '{parent.Code}' 已停用，禁止新单据选择", 422, 422);
            }

            if (context.IsUpdate)
            {
                var visited = new HashSet<long> { context.RecordId };
                var cursor = parent;
                while (cursor is not null)
                {
                    if (!visited.Add(cursor.Id))
                        throw new BizException("上级分类不能选择当前分类或其下级分类，否则将形成循环", 422, 422);

                    if (cursor.ParentId <= 0)
                        break;

                    cursor = await context.Db.Queryable<QmDefectCategory>()
                        .Where(x => x.Id == cursor.ParentId)
                        .FirstAsync(ct);
                }
            }
        }
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var now = DateTime.UtcNow;
        var orgId = ProdQualityWriterHelper.ResolveOrgId(context, currentUser);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "不良分类");
        var name = ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "不良分类");
        var parentId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "parent_id") ?? 0L;
        var sort = ProdQualityWriterHelper.ReadInt(context.HeaderValues, "sort") ?? 0;
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();

        string parentTreePath = "/";
        if (parentId > 0)
        {
            var parent = await db.Queryable<QmDefectCategory>()
                .Where(x => x.Id == parentId)
                .FirstAsync(ct);
            if (parent is not null && !string.IsNullOrWhiteSpace(parent.TreePath))
                parentTreePath = parent.TreePath;
        }

        if (!context.IsUpdate)
        {
            var id = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var treePath = $"{parentTreePath.TrimEnd('/')}/{id}/";
            var entity = new QmDefectCategory
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = orgId,
                ParentId = parentId,
                Code = code,
                Name = name,
                TreePath = treePath,
                Sort = sort,
                Status = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, MasterDataStatus.Enabled),
                Remark = remark,
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };
            await db.Insertable(entity).ExecuteCommandAsync(ct);
            return id;
        }

        var existing = await db.Queryable<QmDefectCategory>()
            .Where(x => x.Id == context.RecordId)
            .FirstAsync(ct)
            ?? throw new BizException("不良分类不存在", 404, 404);

        ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

        var oldTreePath = existing.TreePath;
        var newTreePath = $"{parentTreePath.TrimEnd('/')}/{existing.Id}/";
        var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
        var prevVersion = existing.Version;
        var nextVersion = prevVersion + 1;

        var affected = await db.Updateable<QmDefectCategory>()
            .SetColumns(x => x.ParentId == parentId)
            .SetColumns(x => x.Code == code)
            .SetColumns(x => x.Name == name)
            .SetColumns(x => x.TreePath == newTreePath)
            .SetColumns(x => x.Sort == sort)
            .SetColumns(x => x.Status == nextStatus)
            .SetColumns(x => x.Remark == remark)
            .SetColumns(x => x.Version == nextVersion)
            .SetColumns(x => x.UpdatedBy == context.UserId)
            .SetColumns(x => x.UpdatedAt == now)
            .Where(x => x.Id == context.RecordId && x.Version == prevVersion)
            .ExecuteCommandAsync(ct);

        if (affected == 0)
            throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);

        if (!string.Equals(oldTreePath, newTreePath, StringComparison.Ordinal) && !string.IsNullOrEmpty(oldTreePath))
        {
            var descendants = await db.Queryable<QmDefectCategory>()
                .Where(x => x.Id != existing.Id && x.TreePath.StartsWith(oldTreePath))
                .ToListAsync(ct);

            foreach (var desc in descendants)
            {
                var updatedDescPath = string.Concat(newTreePath, desc.TreePath.AsSpan(oldTreePath.Length));
                await db.Updateable<QmDefectCategory>()
                    .SetColumns(x => x.TreePath == updatedDescPath)
                    .SetColumns(x => x.UpdatedBy == context.UserId)
                    .SetColumns(x => x.UpdatedAt == now)
                    .Where(x => x.Id == desc.Id)
                    .ExecuteCommandAsync(ct);
            }
        }

        return context.RecordId;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
            return;

        var rows = await context.Db.Queryable<QmDefectCategory>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分不良分类不存在或无权删除", 404, 404);

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<QmDefectCategory>(x => context.Ids.Contains(x.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("不良分类主数据不支持单据审核流转，请使用启用/停用维护", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<QmDefectCategory>(
            context,
            referenceGuard,
            SourceCode,
            "不良分类",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            ct: ct);
    }
}
