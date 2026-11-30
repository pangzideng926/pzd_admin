using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_material_category</c> 物料分类系统数据源声明（树形结构，Spec §9.2）。
/// </summary>
public sealed class MdMaterialCategorySystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_material_category";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("parent_id", "上级分类", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("code", "分类编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "分类名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("tree_path", "树路径", "string", Length: 500, Control: "input", Editable: false, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "text", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetailMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    private static readonly IReadOnlyList<string> FilterableList =
        MasterDataSystemBindingHelper.BuildFilterableFields(HeaderFieldList);

    private static readonly IReadOnlyList<string> SortableList =
        MasterDataSystemBindingHelper.BuildSortableFields(HeaderFieldList);

    public string Code => SourceCode;
    public string Name => "物料分类";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_material_category";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_material_category</c> 物料分类领域写入适配器（防自我父级与循环父级、TreePath 维护、删除/停用守卫）。
/// </summary>
public sealed class MdMaterialCategorySystemPageWriter(IMasterDataReferenceGuard referenceGuard)
    : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdMaterialCategorySystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "分类编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "分类名称");
        var status = MasterDataSystemBindingHelper.ReadStatus(h, MasterDataStatus.Enabled);

        MdMaterialCategory? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("物料分类不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);

            var targetStatus = h.ContainsKey("status") ? status : existing.Status;
            await EnsureCanDisableIfTransitionedAsync(existing.Status, targetStatus, existing.Id, ct);
        }

        var parentId = (!context.IsUpdate || h.ContainsKey("parent_id"))
            ? (MasterDataSystemBindingHelper.ReadNullableLong(h, "parent_id", "上级分类") ?? 0L)
            : existing!.ParentId;

        if (parentId < 0)
        {
            throw new BizException("上级物料分类标识无效", 422, 422);
        }

        if (parentId > 0)
        {
            if (context.IsUpdate && parentId == context.RecordId)
            {
                throw new BizException("上级物料分类不能选择当前分类自身", 422, 422);
            }

            var parent = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == parentId)
                .FirstAsync(ct)
                ?? throw new BizException("上级物料分类不存在", 422, 422);

            if (context.IsUpdate)
            {
                await EnsureNoParentCycleAsync(db, context.RecordId, parent, ct);
            }
        }
    }

    public override async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var h = context.HeaderValues;
        var now = DateTime.UtcNow;
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "分类编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "分类名称");

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdMaterialCategory>(
            db,
            c => c.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"物料分类编码 '{code}' 已存在",
            ct);

        if (!context.IsUpdate)
        {
            var id = MasterDataSystemBindingHelper.ResolveNewId(context);
            var parentId = MasterDataSystemBindingHelper.ReadNullableLong(h, "parent_id", "上级分类") ?? 0L;
            string treePath;
            if (parentId > 0)
            {
                var parent = await db.Queryable<MdMaterialCategory>().Where(c => c.Id == parentId).FirstAsync(ct)!;
                treePath = BuildTreePath(parent.TreePath, id);
            }
            else
            {
                treePath = $"/{id}/";
            }

            var entity = new MdMaterialCategory
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                ParentId = parentId,
                Code = code,
                Name = name,
                TreePath = treePath,
                Sort = MasterDataSystemBindingHelper.ReadNullableInt(h, "sort", "排序") ?? 0,
                Status = MasterDataSystemBindingHelper.ReadStatus(h, MasterDataStatus.Enabled),
                Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark"),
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
        else
        {
            var id = context.RecordId;
            var existing = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("物料分类不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;
            var oldTreePath = existing.TreePath;

            var newParentId = h.ContainsKey("parent_id")
                ? (MasterDataSystemBindingHelper.ReadNullableLong(h, "parent_id", "上级分类") ?? 0L)
                : existing.ParentId;

            var newTreePath = oldTreePath;
            if (newParentId != existing.ParentId)
            {
                if (newParentId > 0)
                {
                    var parent = await db.Queryable<MdMaterialCategory>().Where(c => c.Id == newParentId).FirstAsync(ct)!;
                    newTreePath = BuildTreePath(parent.TreePath, id);
                }
                else
                {
                    newTreePath = $"/{id}/";
                }
            }

            existing.ParentId = newParentId;
            existing.Code = code;
            existing.Name = name;
            existing.TreePath = newTreePath;
            if (h.ContainsKey("sort")) existing.Sort = MasterDataSystemBindingHelper.ReadNullableInt(h, "sort", "排序") ?? 0;
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(c => new
                {
                    c.ParentId,
                    c.Code,
                    c.Name,
                    c.TreePath,
                    c.Sort,
                    c.Status,
                    c.Remark,
                    c.Version,
                    c.UpdatedBy,
                    c.UpdatedAt
                })
                .Where(c => c.Id == id && c.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }

            if (!string.Equals(oldTreePath, newTreePath, StringComparison.Ordinal) && !string.IsNullOrEmpty(oldTreePath))
            {
                var descendants = await db.Queryable<MdMaterialCategory>()
                    .Where(c => c.Id != id && c.TreePath.StartsWith(oldTreePath))
                    .ToListAsync(ct);

                foreach (var desc in descendants)
                {
                    desc.TreePath = newTreePath + desc.TreePath[oldTreePath.Length..];
                    desc.UpdatedBy = context.UserId;
                    desc.UpdatedAt = now;
                    await db.Updateable(desc)
                        .UpdateColumns(c => new { c.TreePath, c.UpdatedBy, c.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }

            return id;
        }
    }

    public override async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var items = await context.Db.Queryable<MdMaterialCategory>()
            .Where(c => context.Ids.Contains(c.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分物料分类不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdMaterialCategory>(c => context.Ids.Contains(c.Id), context.UserId);
    }

    private static string BuildTreePath(string? parentTreePath, long selfId)
    {
        if (string.IsNullOrWhiteSpace(parentTreePath) || parentTreePath == "/")
        {
            return $"/{selfId}/";
        }

        return $"{parentTreePath.TrimEnd('/')}/{selfId}/";
    }

    private static async Task EnsureNoParentCycleAsync(
        ISqlSugarClient db,
        long currentId,
        MdMaterialCategory targetParent,
        CancellationToken ct)
    {
        if (targetParent.TreePath.Contains($"/{currentId}/", StringComparison.Ordinal))
        {
            throw new BizException("上级物料分类不能选择当前分类或其子孙分类（存在循环引用）", 422, 422);
        }

        var visited = new HashSet<long> { currentId, targetParent.Id };
        var cursorParentId = targetParent.ParentId;
        while (cursorParentId > 0)
        {
            if (!visited.Add(cursorParentId))
            {
                throw new BizException("物料分类树存在循环引用", 422, 422);
            }

            var ancestor = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == cursorParentId)
                .FirstAsync(ct);
            if (ancestor is null)
            {
                break;
            }

            cursorParentId = ancestor.ParentId;
        }
    }
}
