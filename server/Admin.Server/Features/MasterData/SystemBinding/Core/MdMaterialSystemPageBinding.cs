using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_material</c> 物料主数据系统数据源声明（含 5 个明细页签，Spec §9.2）。
/// </summary>
public sealed class MdMaterialSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_material";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "品号", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "品名", "string", Length: 200, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("spec", "规格", "string", Length: 200, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("model", "型号", "string", Length: 120, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("drawing_no", "图号", "string", Length: 120, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("category_id", "物料分类", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("source", "来源", "string", Length: 32, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("control_type", "管控类型", "string", Length: 16, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("stock_uom_id", "库存单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: false),
        new("purchase_uom_id", "采购单位", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("sales_uom_id", "销售单位", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("shelf_life_days", "有效天数", "int", Control: "int", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: true),
        new("safety_stock", "安全库存", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: true),
        new("default_warehouse_id", "预设仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("default_location_id", "预设库位", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("inspect_mode", "来料检验方式", "string", Length: 16, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("is_backflush", "是否倒扣料", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("default_package_spec_id", "默认包装规格", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "text", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> UomFields =
    [
        new("uom_id", "换算单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true),
        new("rate", "换算率", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: true, Required: true),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> PartnerFields =
    [
        new("partner_id", "往来单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true),
        new("partner_material_code", "往来料号", "string", Length: 64, Control: "input", Editable: true, Required: true),
        new("partner_material_name", "往来品名", "string", Length: 200, Control: "input", Editable: true, Required: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> LocationFields =
    [
        new("scene_code", "适用场景", "string", Length: 32, Control: "select", Editable: true, Required: true),
        new("priority", "优先级", "int", Control: "int", Editable: true, Required: true),
        new("warehouse_id", "仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: true),
        new("zone_id", "库区", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
        new("location_id", "库位", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> PackageFields =
    [
        new("package_spec_id", "包装规格", "string", Length: 32, Control: "lookup", Editable: true, Required: true),
        new("is_default", "是否默认", "bool", Control: "switch", Editable: true, Required: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> InspectFields =
    [
        new("inspect_item_id", "检验项目", "string", Length: 32, Control: "lookup", Editable: true, Required: true),
        new("sampling_mode", "抽样方式", "string", Length: 16, Control: "select", Editable: true, Required: true),
        new("sampling_value", "抽样数值", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: true),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false)
    ];

    private static readonly IReadOnlyList<SystemDetailDescriptor> DetailTableList =
    [
        new("uoms", "单位换算", "md_material_uom", UomFields),
        new("partners", "往来料号", "md_material_partner", PartnerFields),
        new("locations", "场景默认仓位", "md_material_location", LocationFields),
        new("packages", "包装规格", "md_material_package", PackageFields),
        new("inspects", "检验配置", "md_material_inspect", InspectFields)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["uoms"] = UomFields,
            ["partners"] = PartnerFields,
            ["locations"] = LocationFields,
            ["packages"] = PackageFields,
            ["inspects"] = InspectFields
        };

    private static readonly IReadOnlyList<string> FilterableList =
        MasterDataSystemBindingHelper.BuildFilterableFields(HeaderFieldList);

    private static readonly IReadOnlyList<string> SortableList =
        MasterDataSystemBindingHelper.BuildSortableFields(HeaderFieldList);

    public string Code => SourceCode;
    public string Name => "物料主数据";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_material";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => DetailTableList;
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => DetailFieldMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_material</c> 物料主数据领域写入适配器（管控类型守卫、引用守卫与 5 个明细页签持久化）。
/// </summary>
public sealed class MdMaterialSystemPageWriter(
    IMaterialQueries materialQueries,
    IWarehouseQueries warehouseQueries,
    IMaterialControlTypeChangeGuard controlTypeChangeGuard,
    IMasterDataReferenceGuard referenceGuard) : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdMaterialSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        MdMaterial? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("物料不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "品号");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "品名");

        var source = ResolveRequiredEnumOnWrite(h, "source", existing?.Source, MaterialSources.Purchase, MaterialSources.IsValid, MaterialSources.Normalize, "物料来源");
        _ = source;
        var controlType = ResolveRequiredEnumOnWrite(h, "control_type", existing?.ControlType, MaterialControlTypes.Lot, MaterialControlTypes.IsValid, MaterialControlTypes.Normalize, "物料管控类型");
        _ = ResolveRequiredEnumOnWrite(h, "inspect_mode", existing?.InspectMode, MaterialInspectModes.Exempt, MaterialInspectModes.IsValid, MaterialInspectModes.Normalize, "来料检验方式");

        var stockUomId = (!context.IsUpdate || h.ContainsKey("stock_uom_id"))
            ? MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "stock_uom_id", "库存单位")
            : existing!.StockUomId;
        await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, stockUomId, "库存单位", ct);

        var categoryId = h.ContainsKey("category_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "category_id", "物料分类")
            : existing?.CategoryId;
        if (categoryId is > 0)
        {
            await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdMaterialCategory>(db, categoryId.Value, "物料分类", ct);
        }

        var purchaseUomId = h.ContainsKey("purchase_uom_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "purchase_uom_id", "采购单位")
            : existing?.PurchaseUomId;
        if (purchaseUomId is > 0)
        {
            await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, purchaseUomId.Value, "采购单位", ct);
        }

        var salesUomId = h.ContainsKey("sales_uom_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "sales_uom_id", "销售单位")
            : existing?.SalesUomId;
        if (salesUomId is > 0)
        {
            await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, salesUomId.Value, "销售单位", ct);
        }

        var shelfLifeDays = h.ContainsKey("shelf_life_days")
            ? MasterDataSystemBindingHelper.ReadNullableInt(h, "shelf_life_days", "有效天数")
            : existing?.ShelfLifeDays;
        if (shelfLifeDays is < 0)
        {
            throw new BizException("有效天数不能为负数", 422, 422);
        }

        var safetyStock = h.ContainsKey("safety_stock")
            ? MasterDataSystemBindingHelper.ReadNullableDecimal(h, "safety_stock", "安全库存") ?? 0m
            : existing?.SafetyStock ?? 0m;
        if (safetyStock < 0m)
        {
            throw new BizException("安全库存不能为负数", 422, 422);
        }

        var defaultWhId = h.ContainsKey("default_warehouse_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "default_warehouse_id", "预设仓库")
            : existing?.DefaultWarehouseId;
        if (defaultWhId is > 0)
        {
            await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdWarehouse>(db, defaultWhId.Value, "预设仓库", ct);
        }

        var defaultLocId = h.ContainsKey("default_location_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "default_location_id", "预设库位")
            : existing?.DefaultLocationId;
        if (defaultLocId is > 0)
        {
            var loc = await warehouseQueries.GetLocationByIdAsync(defaultLocId.Value, ct)
                ?? throw new BizException("预设库位不存在", 422, 422);
            if (defaultWhId is > 0 && loc.WarehouseId != defaultWhId.Value)
            {
                throw new BizException("预设库位不属于所选预设仓库", 422, 422);
            }
        }

        var defaultPkgId = h.ContainsKey("default_package_spec_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "default_package_spec_id", "默认包装规格")
            : existing?.DefaultPackageSpecId;
        if (defaultPkgId is > 0)
        {
            var pkg = await db.Queryable<MdPackageSpec>().Where(p => p.Id == defaultPkgId.Value).FirstAsync(ct)
                ?? throw new BizException("默认包装规格不存在", 422, 422);
            if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase) && pkg.QtyPerPack != 1m)
            {
                throw new BizException("单品管控物料默认包装规格的每码数量必须为 1", 422, 422);
            }
        }

        var targetStatus = h.ContainsKey("status")
            ? MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled)
            : existing?.Status ?? MasterDataStatus.Enabled;

        if (existing is not null)
        {
            await controlTypeChangeGuard.EnsureCanChangeAsync(existing.Id, controlType, ct);
            await EnsureCanDisableIfTransitionedAsync(existing.Status, targetStatus, existing.Id, ct);
        }

        await ValidateDetailTabsAsync(db, context.DetailRows, stockUomId, controlType, ct);
    }

    public override async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var h = context.HeaderValues;
        var now = DateTime.UtcNow;
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "品号");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "品名");

        await materialQueries.EnsureCodeUniqueAsync(code, context.IsUpdate ? context.RecordId : null, ct);

        long headerId;
        if (!context.IsUpdate)
        {
            headerId = MasterDataSystemBindingHelper.ResolveNewId(context);
            var entity = new MdMaterial
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                Spec = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "spec"),
                Model = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "model"),
                DrawingNo = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "drawing_no"),
                CategoryId = MasterDataSystemBindingHelper.ReadNullableLong(h, "category_id", "物料分类"),
                Source = MaterialSources.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "source")),
                ControlType = MaterialControlTypes.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "control_type")),
                StockUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "stock_uom_id", "库存单位"),
                PurchaseUomId = MasterDataSystemBindingHelper.ReadNullableLong(h, "purchase_uom_id", "采购单位"),
                SalesUomId = MasterDataSystemBindingHelper.ReadNullableLong(h, "sales_uom_id", "销售单位"),
                ShelfLifeDays = MasterDataSystemBindingHelper.ReadNullableInt(h, "shelf_life_days", "有效天数"),
                SafetyStock = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "safety_stock", "安全库存") ?? 0m,
                DefaultWarehouseId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_warehouse_id", "预设仓库"),
                DefaultLocationId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_location_id", "预设库位"),
                InspectMode = MaterialInspectModes.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "inspect_mode")),
                IsBackflush = MasterDataSystemBindingHelper.ReadBool(h, "is_backflush", false),
                DefaultPackageSpecId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_package_spec_id", "默认包装规格"),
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
        }
        else
        {
            headerId = context.RecordId;
            var existing = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("物料不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("spec")) existing.Spec = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "spec");
            if (h.ContainsKey("model")) existing.Model = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "model");
            if (h.ContainsKey("drawing_no")) existing.DrawingNo = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "drawing_no");
            if (h.ContainsKey("category_id")) existing.CategoryId = MasterDataSystemBindingHelper.ReadNullableLong(h, "category_id", "物料分类");
            if (h.ContainsKey("source")) existing.Source = MaterialSources.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "source"));
            if (h.ContainsKey("control_type")) existing.ControlType = MaterialControlTypes.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "control_type"));
            if (h.ContainsKey("stock_uom_id")) existing.StockUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "stock_uom_id", "库存单位");
            if (h.ContainsKey("purchase_uom_id")) existing.PurchaseUomId = MasterDataSystemBindingHelper.ReadNullableLong(h, "purchase_uom_id", "采购单位");
            if (h.ContainsKey("sales_uom_id")) existing.SalesUomId = MasterDataSystemBindingHelper.ReadNullableLong(h, "sales_uom_id", "销售单位");
            if (h.ContainsKey("shelf_life_days")) existing.ShelfLifeDays = MasterDataSystemBindingHelper.ReadNullableInt(h, "shelf_life_days", "有效天数");
            if (h.ContainsKey("safety_stock")) existing.SafetyStock = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "safety_stock", "安全库存") ?? 0m;
            if (h.ContainsKey("default_warehouse_id")) existing.DefaultWarehouseId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_warehouse_id", "预设仓库");
            if (h.ContainsKey("default_location_id")) existing.DefaultLocationId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_location_id", "预设库位");
            if (h.ContainsKey("inspect_mode")) existing.InspectMode = MaterialInspectModes.Normalize(MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "inspect_mode"));
            if (h.ContainsKey("is_backflush")) existing.IsBackflush = MasterDataSystemBindingHelper.ReadBool(h, "is_backflush", existing.IsBackflush);
            if (h.ContainsKey("default_package_spec_id")) existing.DefaultPackageSpecId = MasterDataSystemBindingHelper.ReadNullableLong(h, "default_package_spec_id", "默认包装规格");
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(m => new
                {
                    m.Code,
                    m.Name,
                    m.Spec,
                    m.Model,
                    m.DrawingNo,
                    m.CategoryId,
                    m.Source,
                    m.ControlType,
                    m.StockUomId,
                    m.PurchaseUomId,
                    m.SalesUomId,
                    m.ShelfLifeDays,
                    m.SafetyStock,
                    m.DefaultWarehouseId,
                    m.DefaultLocationId,
                    m.InspectMode,
                    m.IsBackflush,
                    m.DefaultPackageSpecId,
                    m.Status,
                    m.Remark,
                    m.Version,
                    m.UpdatedBy,
                    m.UpdatedAt
                })
                .Where(m => m.Id == headerId && m.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }

        await SyncDetailsAsync(context, headerId, now, ct);
        return headerId;
    }

    public override async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var items = await context.Db.Queryable<MdMaterial>()
            .Where(m => context.Ids.Contains(m.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分物料不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);

        await context.Db.SoftDeleteAsync<MdMaterialUom>(x => context.Ids.Contains(x.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdMaterialPartner>(x => context.Ids.Contains(x.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdMaterialLocation>(x => context.Ids.Contains(x.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdMaterialPackage>(x => context.Ids.Contains(x.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdMaterialInspect>(x => context.Ids.Contains(x.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdMaterial>(m => context.Ids.Contains(m.Id), context.UserId);
    }

    private static string ResolveRequiredEnumOnWrite(
        IDictionary<string, object?> h,
        string key,
        string? existingValue,
        string defaultOnCreate,
        Func<string?, bool> isValid,
        Func<string?, string> normalize,
        string label)
    {
        if (!h.ContainsKey(key))
        {
            return existingValue ?? defaultOnCreate;
        }

        var raw = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, key);
        if (raw is null)
        {
            if (existingValue is null)
            {
                return defaultOnCreate;
            }
            throw new BizException($"{label}不能为空", 422, 422);
        }

        var normalized = normalize(raw);
        if (!isValid(normalized))
        {
            throw new BizException($"不支持的{label} '{raw}'", 422, 422);
        }

        return normalized;
    }

    private async Task ValidateDetailTabsAsync(
        ISqlSugarClient db,
        IDictionary<string, List<Dictionary<string, object?>>> detailRows,
        long stockUomId,
        string controlType,
        CancellationToken ct)
    {
        if (detailRows.TryGetValue("uoms", out var uoms) && uoms.Count > 0)
        {
            var seenUoms = new HashSet<long>();
            for (var i = 0; i < uoms.Count; i++)
            {
                var row = uoms[i];
                var uomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "uom_id", $"单位换算第 {i + 1} 行换算单位");
                if (uomId == stockUomId)
                {
                    throw new BizException($"单位换算第 {i + 1} 行不能配置库存单位自身", 422, 422);
                }
                if (!seenUoms.Add(uomId))
                {
                    throw new BizException($"单位换算第 {i + 1} 行换算单位重复", 422, 422);
                }
                await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, uomId, $"单位换算第 {i + 1} 行单位", ct);
                var rate = MasterDataSystemBindingHelper.ReadNullableDecimal(row, "rate", $"单位换算第 {i + 1} 行换算率");
                if (!rate.HasValue || rate.Value <= 0m)
                {
                    throw new BizException($"单位换算第 {i + 1} 行换算率必须大于 0", 422, 422);
                }
            }
        }

        if (detailRows.TryGetValue("partners", out var partners) && partners.Count > 0)
        {
            var seenPartners = new HashSet<long>();
            for (var i = 0; i < partners.Count; i++)
            {
                var row = partners[i];
                var partnerId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "partner_id", $"往来料号第 {i + 1} 行往来单位");
                if (!seenPartners.Add(partnerId))
                {
                    throw new BizException($"往来料号第 {i + 1} 行往来单位重复", 422, 422);
                }
                await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdPartner>(db, partnerId, $"往来料号第 {i + 1} 行往来单位", ct);
                _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "partner_material_code", $"往来料号第 {i + 1} 行往来料号");
            }
        }

        if (detailRows.TryGetValue("locations", out var locations) && locations.Count > 0)
        {
            var seenScenePrio = new HashSet<(string Scene, int Priority)>();
            for (var i = 0; i < locations.Count; i++)
            {
                var row = locations[i];
                var sceneRaw = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "scene_code", $"场景默认仓位第 {i + 1} 行适用场景");
                var scene = MaterialLocationScenes.Normalize(sceneRaw);
                if (!MaterialLocationScenes.IsValid(scene))
                {
                    throw new BizException($"场景默认仓位第 {i + 1} 行适用场景 '{sceneRaw}' 无效", 422, 422);
                }

                var prio = MasterDataSystemBindingHelper.ReadNullableInt(row, "priority", $"场景默认仓位第 {i + 1} 行优先级") ?? 1;
                if (prio is < 1 or > 5)
                {
                    throw new BizException($"场景默认仓位第 {i + 1} 行优先级必须在 1 到 5 之间", 422, 422);
                }

                if (!seenScenePrio.Add((scene, prio)))
                {
                    throw new BizException($"场景默认仓位第 {i + 1} 行场景与优先级组合重复", 422, 422);
                }

                var whId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "warehouse_id", $"场景默认仓位第 {i + 1} 行仓库");
                await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdWarehouse>(db, whId, $"场景默认仓位第 {i + 1} 行仓库", ct);

                var zoneId = MasterDataSystemBindingHelper.ReadNullableLong(row, "zone_id", $"场景默认仓位第 {i + 1} 行库区");
                if (zoneId is > 0)
                {
                    var zone = await warehouseQueries.GetZoneByIdAsync(zoneId.Value, ct)
                        ?? throw new BizException($"场景默认仓位第 {i + 1} 行库区不存在", 422, 422);
                    if (zone.WarehouseId != whId)
                    {
                        throw new BizException($"场景默认仓位第 {i + 1} 行库区不属于所选仓库", 422, 422);
                    }
                }

                var locId = MasterDataSystemBindingHelper.ReadNullableLong(row, "location_id", $"场景默认仓位第 {i + 1} 行库位");
                if (locId is > 0)
                {
                    var loc = await warehouseQueries.GetLocationByIdAsync(locId.Value, ct)
                        ?? throw new BizException($"场景默认仓位第 {i + 1} 行库位不存在", 422, 422);
                    if (loc.WarehouseId != whId)
                    {
                        throw new BizException($"场景默认仓位第 {i + 1} 行库位不属于所选仓库", 422, 422);
                    }
                    if (zoneId is > 0 && loc.ZoneId != zoneId.Value)
                    {
                        throw new BizException($"场景默认仓位第 {i + 1} 行库位不属于所选库区", 422, 422);
                    }
                }
            }
        }

        if (detailRows.TryGetValue("packages", out var packages) && packages.Count > 0)
        {
            var seenSpecs = new HashSet<long>();
            var defaultCount = 0;
            for (var i = 0; i < packages.Count; i++)
            {
                var row = packages[i];
                var specId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "package_spec_id", $"包装规格第 {i + 1} 行包装规格");
                if (!seenSpecs.Add(specId))
                {
                    throw new BizException($"包装规格第 {i + 1} 行包装规格重复", 422, 422);
                }

                var spec = await db.Queryable<MdPackageSpec>().Where(p => p.Id == specId).FirstAsync(ct)
                    ?? throw new BizException($"包装规格第 {i + 1} 行包装规格不存在", 422, 422);

                if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
                    && spec.Status == MasterDataStatus.Enabled
                    && spec.QtyPerPack != 1m)
                {
                    throw new BizException($"单品管控物料不允许绑定每码数量不为 1 的包装规格 '{spec.Code}'", 422, 422);
                }

                if (MasterDataSystemBindingHelper.ReadBool(row, "is_default", false))
                {
                    defaultCount++;
                }
            }

            if (defaultCount > 1)
            {
                throw new BizException("包装规格明细最多只能设置一条默认包装规格", 422, 422);
            }
        }

        if (detailRows.TryGetValue("inspects", out var inspects) && inspects.Count > 0)
        {
            var seenItems = new HashSet<long>();
            for (var i = 0; i < inspects.Count; i++)
            {
                var row = inspects[i];
                var itemId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "inspect_item_id", $"检验配置第 {i + 1} 行检验项目");
                if (!seenItems.Add(itemId))
                {
                    throw new BizException($"检验配置第 {i + 1} 行检验项目重复", 422, 422);
                }

                await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<QmInspectItem>(db, itemId, $"检验配置第 {i + 1} 行检验项目", ct);

                var mode = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "sampling_mode") ?? MaterialSamplingModes.Fixed;
                if (!MaterialSamplingModes.IsValid(mode))
                {
                    throw new BizException($"检验配置第 {i + 1} 行抽样方式 '{mode}' 无效", 422, 422);
                }

                var val = MasterDataSystemBindingHelper.ReadNullableDecimal(row, "sampling_value", $"检验配置第 {i + 1} 行抽样数值") ?? 0m;
                if (val <= 0m)
                {
                    throw new BizException($"检验配置第 {i + 1} 行抽样数值必须大于 0", 422, 422);
                }
                if (string.Equals(mode, MaterialSamplingModes.Percent, StringComparison.OrdinalIgnoreCase) && val > 100m)
                {
                    throw new BizException($"检验配置第 {i + 1} 行百分比抽样数值不能超过 100", 422, 422);
                }
            }
        }
    }

    private static async Task SyncDetailsAsync(
        SystemWriteContext context,
        long headerId,
        DateTime now,
        CancellationToken ct)
    {
        var db = context.Db;

        if (context.DetailRows.TryGetValue("uoms", out var uoms))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdMaterialUom>(x => x.HeaderId == headerId, context.UserId);
            }

            if (uoms.Count > 0)
            {
                var entities = uoms.Select((row, idx) => new MdMaterialUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    UomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "uom_id", "换算单位"),
                    Rate = MasterDataSystemBindingHelper.ReadNullableDecimal(row, "rate", "换算率")!.Value,
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }

        if (context.DetailRows.TryGetValue("partners", out var partners))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdMaterialPartner>(x => x.HeaderId == headerId, context.UserId);
            }

            if (partners.Count > 0)
            {
                var entities = partners.Select((row, idx) => new MdMaterialPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    PartnerId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "partner_id", "往来单位"),
                    PartnerMaterialCode = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "partner_material_code", "往来料号"),
                    PartnerMaterialName = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "partner_material_name"),
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }

        if (context.DetailRows.TryGetValue("locations", out var locations))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdMaterialLocation>(x => x.HeaderId == headerId, context.UserId);
            }

            if (locations.Count > 0)
            {
                var entities = locations.Select((row, idx) => new MdMaterialLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    SceneCode = MaterialLocationScenes.Normalize(MasterDataSystemBindingHelper.ReadRequiredTrimmedString(row, "scene_code", "适用场景")),
                    Priority = MasterDataSystemBindingHelper.ReadNullableInt(row, "priority", "优先级") ?? 1,
                    WarehouseId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "warehouse_id", "仓库"),
                    ZoneId = MasterDataSystemBindingHelper.ReadNullableLong(row, "zone_id", "库区"),
                    LocationId = MasterDataSystemBindingHelper.ReadNullableLong(row, "location_id", "库位"),
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }

        if (context.DetailRows.TryGetValue("packages", out var packages))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdMaterialPackage>(x => x.HeaderId == headerId, context.UserId);
            }

            if (packages.Count > 0)
            {
                var entities = packages.Select((row, idx) => new MdMaterialPackage
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    PackageSpecId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "package_spec_id", "包装规格"),
                    IsDefault = MasterDataSystemBindingHelper.ReadBool(row, "is_default", false),
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }

        if (context.DetailRows.TryGetValue("inspects", out var inspects))
        {
            if (context.IsUpdate)
            {
                await db.SoftDeleteAsync<MdMaterialInspect>(x => x.HeaderId == headerId, context.UserId);
            }

            if (inspects.Count > 0)
            {
                var entities = inspects.Select((row, idx) => new MdMaterialInspect
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    HeaderId = headerId,
                    Sort = idx + 1,
                    InspectItemId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(row, "inspect_item_id", "检验项目"),
                    SamplingMode = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "sampling_mode") ?? MaterialSamplingModes.Fixed).ToLowerInvariant(),
                    SamplingValue = MasterDataSystemBindingHelper.ReadNullableDecimal(row, "sampling_value", "抽样数值") ?? 1m,
                    Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(row, "remark"),
                    Version = 1,
                    Progress = 0,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(entities).ExecuteCommandAsync(ct);
            }
        }
    }
}
