using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_location</c> 库位主数据系统数据源声明（Spec §9.3）。
/// </summary>
public sealed class MdLocationSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_location";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("warehouse_id", "所属仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("zone_id", "所属库区", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("zone", "库区标识", "string", Length: 64, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("code", "库位编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("name", "库位名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("is_default", "是否默认库位", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("is_frozen", "是否冻结", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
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
    public string Name => "库位";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_location";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_location</c> 库位领域写入适配器（所属仓库与可选库区一致性、仓内编码唯一、冻结状态保护与引用守卫）。
/// </summary>
public sealed class MdLocationSystemPageWriter(
    IWarehouseQueries warehouseQueries,
    ILocationFreezeChecker freezeChecker,
    IMasterDataReferenceGuard referenceGuard) : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdLocationSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "库位编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "库位名称");

        MdLocation? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdLocation>()
                .Where(l => l.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("库位不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var warehouseId = (!context.IsUpdate || h.ContainsKey("warehouse_id"))
            ? MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "warehouse_id", "所属仓库")
            : existing!.WarehouseId;

        var wh = await warehouseQueries.GetWarehouseByIdAsync(warehouseId, ct)
            ?? throw new BizException("所属仓库不存在", 422, 422);
        if ((!context.IsUpdate || existing!.WarehouseId != warehouseId) && wh.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"仓库 '{wh.Code}' 已停用，禁止绑定新库位", 422, 422);
        }

        var zoneId = h.ContainsKey("zone_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "zone_id", "所属库区")
            : existing?.ZoneId;
        if (zoneId is > 0)
        {
            var zone = await warehouseQueries.GetZoneByIdAsync(zoneId.Value, ct)
                ?? throw new BizException("所属库区不存在", 422, 422);
            if (zone.WarehouseId != warehouseId)
            {
                throw new BizException($"库区 '{zone.Code}' 不属于仓库 '{wh.Code}'", 422, 422);
            }
            if ((!context.IsUpdate || existing!.ZoneId != zoneId) && zone.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"库区 '{zone.Code}' 已停用", 422, 422);
            }
        }

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdLocation>(
            db,
            l => l.WarehouseId == warehouseId && l.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"仓库 '{wh.Code}' 下已存在库位编码 '{code}'",
            ct);

        var isDefault = h.ContainsKey("is_default")
            ? MasterDataSystemBindingHelper.ReadBool(h, "is_default", existing?.IsDefault ?? false)
            : existing?.IsDefault ?? false;
        var isFrozen = h.ContainsKey("is_frozen")
            ? MasterDataSystemBindingHelper.ReadBool(h, "is_frozen", existing?.IsFrozen ?? false)
            : existing?.IsFrozen ?? false;
        var targetStatus = h.ContainsKey("status")
            ? MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled)
            : existing?.Status ?? MasterDataStatus.Enabled;

        if (isDefault && (isFrozen || targetStatus != MasterDataStatus.Enabled))
        {
            throw new BizException("已冻结或已停用的库位不能设为默认库位", 422, 422);
        }

        if (existing is not null)
        {
            if (existing.IsFrozen && existing.WarehouseId != warehouseId)
            {
                throw new BizException("已冻结的库位不能变更所属仓库", 422, 422);
            }

            if (existing.IsFrozen && !isFrozen && await HasInventoryFreezeAsync(db, existing.TenantId, existing.WarehouseId, existing.Id))
            {
                throw new BizException($"库位 '{existing.Code}' 存在盘点冻结记录，不能直接解除冻结", 422, 422);
            }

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
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "库位编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "库位名称");

        long headerId;
        long warehouseId;
        bool isDefault;

        if (!context.IsUpdate)
        {
            headerId = MasterDataSystemBindingHelper.ResolveNewId(context);
            warehouseId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "warehouse_id", "所属仓库");
            var zoneId = MasterDataSystemBindingHelper.ReadNullableLong(h, "zone_id", "所属库区");
            var zoneText = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "zone");
            if (zoneText is null && zoneId is > 0)
            {
                var z = await warehouseQueries.GetZoneByIdAsync(zoneId.Value, ct);
                zoneText = z?.Code;
            }

            isDefault = MasterDataSystemBindingHelper.ReadBool(h, "is_default", false);
            var entity = new MdLocation
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                WarehouseId = warehouseId,
                ZoneId = zoneId,
                Zone = zoneText,
                Code = code,
                Name = name,
                IsDefault = isDefault,
                IsFrozen = MasterDataSystemBindingHelper.ReadBool(h, "is_frozen", false),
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
            var existing = await db.Queryable<MdLocation>()
                .Where(l => l.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("库位不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            if (h.ContainsKey("warehouse_id")) existing.WarehouseId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "warehouse_id", "所属仓库");
            if (h.ContainsKey("zone_id")) existing.ZoneId = MasterDataSystemBindingHelper.ReadNullableLong(h, "zone_id", "所属库区");
            if (h.ContainsKey("zone"))
            {
                existing.Zone = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "zone");
            }
            else if (h.ContainsKey("zone_id") && existing.ZoneId is > 0 && string.IsNullOrWhiteSpace(existing.Zone))
            {
                var z = await warehouseQueries.GetZoneByIdAsync(existing.ZoneId.Value, ct);
                existing.Zone = z?.Code;
            }

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("is_default")) existing.IsDefault = MasterDataSystemBindingHelper.ReadBool(h, "is_default", existing.IsDefault);
            if (h.ContainsKey("is_frozen")) existing.IsFrozen = MasterDataSystemBindingHelper.ReadBool(h, "is_frozen", existing.IsFrozen);
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            warehouseId = existing.WarehouseId;
            isDefault = existing.IsDefault;

            var affected = await db.Updateable(existing)
                .UpdateColumns(l => new
                {
                    l.WarehouseId,
                    l.ZoneId,
                    l.Zone,
                    l.Code,
                    l.Name,
                    l.IsDefault,
                    l.IsFrozen,
                    l.Status,
                    l.Remark,
                    l.Version,
                    l.UpdatedBy,
                    l.UpdatedAt
                })
                .Where(l => l.Id == headerId && l.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }

        if (isDefault)
        {
            await db.Updateable<MdLocation>()
                .SetColumns(l => l.IsDefault == false)
                .SetColumns(l => l.UpdatedBy == context.UserId)
                .SetColumns(l => l.UpdatedAt == now)
                .Where(l => l.WarehouseId == warehouseId && l.Id != headerId && l.IsDefault)
                .ExecuteCommandAsync(ct);
        }

        return headerId;
    }

    public override async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
        {
            return;
        }

        var items = await context.Db.Queryable<MdLocation>()
            .Where(l => context.Ids.Contains(l.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分库位不存在或无权删除", 404, 404);
        }

        foreach (var loc in items)
        {
            if (loc.IsFrozen)
            {
                throw new BizException($"库位 '{loc.Code}' 已冻结，禁止删除", 422, 422);
            }

            var freezeCheck = await freezeChecker.CheckLocationAsync(loc.Id, ct);
            if (freezeCheck.IsFrozen)
            {
                throw new BizException(freezeCheck.Reason ?? $"库位 '{loc.Code}' 已冻结，禁止删除", 422, 422);
            }
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdLocation>(l => context.Ids.Contains(l.Id), context.UserId);
    }

    private static async Task<bool> HasInventoryFreezeAsync(ISqlSugarClient db, long tenantId, long warehouseId, long locationId)
    {
        if (!db.DbMaintenance.IsAnyTable("inv_freeze", false))
        {
            return false;
        }

        var count = await db.Ado.GetIntAsync(
            "SELECT COUNT(1) FROM \"inv_freeze\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"status\" = 1 AND (\"location_id\" = @locationId OR (\"warehouse_id\" = @warehouseId AND \"location_id\" IS NULL))",
            new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@warehouseId", warehouseId),
                new SugarParameter("@locationId", locationId)
            });

        return count > 0;
    }
}
