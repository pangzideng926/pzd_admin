using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_package_spec</c> 包装规格主数据系统数据源声明（Spec §9.5）。
/// </summary>
public sealed class MdPackageSpecSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_package_spec";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "包装编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "包装名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("material_id", "专属物料", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("qty_per_pack", "每包数量", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: true),
        new("uom_id", "包装单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: false),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetailMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    private static readonly IReadOnlyList<string> FilterableList =
        MasterDataSystemBindingHelper.BuildFilterableFields(HeaderFieldList);

    private static readonly IReadOnlyList<string> SortableList =
        MasterDataSystemBindingHelper.BuildSortableFields(HeaderFieldList);

    public string Code => SourceCode;
    public string Name => "包装规格";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_package_spec";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_package_spec</c> 包装规格领域写入适配器。
/// </summary>
public sealed class MdPackageSpecSystemPageWriter(IMasterDataReferenceGuard referenceGuard)
    : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdPackageSpecSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "包装编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "包装名称");

        MdPackageSpec? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdPackageSpec>()
                .Where(p => p.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("包装规格不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var qtyPerPack = (!context.IsUpdate || h.ContainsKey("qty_per_pack"))
            ? (MasterDataSystemBindingHelper.ReadNullableDecimal(h, "qty_per_pack", "每包数量") ?? 0m)
            : existing!.QtyPerPack;
        if (qtyPerPack <= 0m)
        {
            throw new BizException("每包数量必须大于 0", 422, 422);
        }

        var uomId = (!context.IsUpdate || h.ContainsKey("uom_id"))
            ? MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "uom_id", "包装单位")
            : existing!.UomId;
        await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, uomId, "包装单位", ct);

        var status = MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled);
        var targetStatus = h.ContainsKey("status") ? status : existing?.Status ?? MasterDataStatus.Enabled;

        var materialId = h.ContainsKey("material_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "material_id", "专属物料")
            : existing?.MaterialId;
        if (materialId is > 0)
        {
            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == materialId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("专属物料不存在", 422, 422);

            if (string.Equals(material.ControlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
                && targetStatus == MasterDataStatus.Enabled
                && qtyPerPack != 1m)
            {
                throw new BizException("单品管控物料的专属包装规格每包数量必须为 1", 422, 422);
            }
        }

        if (existing is not null)
        {
            await EnsureCanDisableIfTransitionedAsync(existing.Status, targetStatus, existing.Id, ct);
        }
    }

    public override async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var h = context.HeaderValues;
        var now = DateTime.UtcNow;
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "包装编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "包装名称");

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdPackageSpec>(
            db,
            p => p.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"包装规格编码 '{code}' 已存在",
            ct);

        if (!context.IsUpdate)
        {
            var id = MasterDataSystemBindingHelper.ResolveNewId(context);
            var entity = new MdPackageSpec
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                MaterialId = MasterDataSystemBindingHelper.ReadNullableLong(h, "material_id", "专属物料"),
                QtyPerPack = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "qty_per_pack", "每包数量") ?? 1m,
                UomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "uom_id", "包装单位"),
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
            var existing = await db.Queryable<MdPackageSpec>()
                .Where(p => p.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("包装规格不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("material_id")) existing.MaterialId = MasterDataSystemBindingHelper.ReadNullableLong(h, "material_id", "专属物料");
            if (h.ContainsKey("qty_per_pack")) existing.QtyPerPack = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "qty_per_pack", "每包数量") ?? 1m;
            if (h.ContainsKey("uom_id")) existing.UomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "uom_id", "包装单位");
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(p => new
                {
                    p.Code,
                    p.Name,
                    p.MaterialId,
                    p.QtyPerPack,
                    p.UomId,
                    p.Status,
                    p.Remark,
                    p.Version,
                    p.UpdatedBy,
                    p.UpdatedAt
                })
                .Where(p => p.Id == id && p.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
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

        var items = await context.Db.Queryable<MdPackageSpec>()
            .Where(p => context.Ids.Contains(p.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分包装规格不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdPackageSpec>(p => context.Ids.Contains(p.Id), context.UserId);
    }
}
