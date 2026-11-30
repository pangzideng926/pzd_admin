using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_warehouse</c> 仓库主数据系统数据源声明（Spec §9.3）。
/// </summary>
public sealed class MdWarehouseSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_warehouse";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "仓库编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "仓库名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("type", "仓库类型", "string", Length: 32, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("partner_id", "所属供应商", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
        new("location_required", "启用库位管理", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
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
    public string Name => "仓库";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_warehouse";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_warehouse</c> 仓库领域写入适配器：
/// 当 <c>location_required == false</c> 且尚无默认库位时，保存后自动生成或确保存在编码为 <c>DEFAULT</c> 的默认 <c>md_location</c>。
/// </summary>
public sealed class MdWarehouseSystemPageWriter(
    IPartnerQueries partnerQueries,
    IMasterDataReferenceGuard referenceGuard) : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdWarehouseSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "仓库编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "仓库名称");

        MdWarehouse? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdWarehouse>()
                .Where(w => w.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("仓库不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var rawType = h.ContainsKey("type")
            ? MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "type")
            : existing?.Type ?? WarehouseTypes.Normal;
        var whType = string.IsNullOrWhiteSpace(rawType) ? WarehouseTypes.Normal : rawType.ToLowerInvariant();
        if (!WarehouseTypes.IsValid(whType))
        {
            throw new BizException($"不支持的仓库类型 '{rawType}'", 422, 422);
        }

        var partnerId = h.ContainsKey("partner_id")
            ? MasterDataSystemBindingHelper.ReadNullableLong(h, "partner_id", "所属供应商")
            : existing?.PartnerId;
        if (partnerId is > 0)
        {
            var partner = await partnerQueries.GetByIdAsync(partnerId.Value, ct)
                ?? throw new BizException("所属往来单位不存在", 422, 422);
            if (string.Equals(whType, WarehouseTypes.Outsource, StringComparison.OrdinalIgnoreCase) && !partner.IsSupplier)
            {
                throw new BizException($"委外仓关联的往来单位 '{partner.Name}' 必须是供应商", 422, 422);
            }
        }

        var status = MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled);
        if (existing is not null)
        {
            var targetStatus = h.ContainsKey("status") ? status : existing.Status;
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
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "仓库编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "仓库名称");

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdWarehouse>(
            db,
            w => w.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"仓库编码 '{code}' 已存在",
            ct);

        long headerId;
        bool locationRequired;
        if (!context.IsUpdate)
        {
            headerId = MasterDataSystemBindingHelper.ResolveNewId(context);
            var whType = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "type") ?? WarehouseTypes.Normal).ToLowerInvariant();
            locationRequired = MasterDataSystemBindingHelper.ReadBool(h, "location_required", defaultValue: true);

            var entity = new MdWarehouse
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                Type = whType,
                PartnerId = MasterDataSystemBindingHelper.ReadNullableLong(h, "partner_id", "所属供应商"),
                LocationRequired = locationRequired,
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
            var existing = await db.Queryable<MdWarehouse>()
                .Where(w => w.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("仓库不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("type"))
            {
                existing.Type = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "type") ?? WarehouseTypes.Normal).ToLowerInvariant();
            }
            if (h.ContainsKey("partner_id")) existing.PartnerId = MasterDataSystemBindingHelper.ReadNullableLong(h, "partner_id", "所属供应商");
            if (h.ContainsKey("location_required")) existing.LocationRequired = MasterDataSystemBindingHelper.ReadBool(h, "location_required", existing.LocationRequired);
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            locationRequired = existing.LocationRequired;

            var affected = await db.Updateable(existing)
                .UpdateColumns(w => new
                {
                    w.Code,
                    w.Name,
                    w.Type,
                    w.PartnerId,
                    w.LocationRequired,
                    w.Status,
                    w.Remark,
                    w.Version,
                    w.UpdatedBy,
                    w.UpdatedAt
                })
                .Where(w => w.Id == headerId && w.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }

        if (!locationRequired)
        {
            await EnsureDefaultLocationExistsAsync(context, headerId, now, ct);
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

        var items = await context.Db.Queryable<MdWarehouse>()
            .Where(w => context.Ids.Contains(w.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分仓库不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdWarehouse>(w => context.Ids.Contains(w.Id), context.UserId);
    }

    private static async Task EnsureDefaultLocationExistsAsync(
        SystemWriteContext context,
        long warehouseId,
        DateTime now,
        CancellationToken ct)
    {
        var db = context.Db;

        var existingDefault = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId && l.IsDefault && l.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct);
        if (existingDefault is not null)
        {
            return;
        }

        var defaultByCode = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId && l.Code == "DEFAULT")
            .FirstAsync(ct);

        if (defaultByCode is not null)
        {
            defaultByCode.IsDefault = true;
            defaultByCode.Status = MasterDataStatus.Enabled;
            defaultByCode.Version += 1;
            defaultByCode.UpdatedBy = context.UserId;
            defaultByCode.UpdatedAt = now;
            await db.Updateable(defaultByCode)
                .UpdateColumns(l => new { l.IsDefault, l.Status, l.Version, l.UpdatedBy, l.UpdatedAt })
                .ExecuteCommandAsync(ct);
            return;
        }

        var defaultLoc = new MdLocation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = context.TenantId,
            OrgId = context.OrgId,
            WarehouseId = warehouseId,
            Code = "DEFAULT",
            Name = "默认库位",
            IsDefault = true,
            IsFrozen = false,
            Status = MasterDataStatus.Enabled,
            Version = 1,
            Progress = 0,
            CreatedBy = context.UserId,
            CreatedAt = now,
            UpdatedBy = context.UserId,
            UpdatedAt = now
        };
        await db.Insertable(defaultLoc).ExecuteCommandAsync(ct);
    }
}
