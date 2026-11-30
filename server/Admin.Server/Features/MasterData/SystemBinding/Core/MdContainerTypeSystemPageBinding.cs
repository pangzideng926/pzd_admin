using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_container_type</c> 容器类型主数据系统数据源声明（Spec §9.5）。
/// </summary>
public sealed class MdContainerTypeSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_container_type";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "容器编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "容器名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("kind", "容器分类", "string", Length: 32, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("capacity_mode", "容量计算方式", "string", Length: 32, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: false),
        new("capacity", "最大容量", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: true),
        new("allow_nested", "允许嵌套", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false),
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
    public string Name => "容器类型";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_container_type";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_container_type</c> 容器类型领域写入适配器。
/// </summary>
public sealed class MdContainerTypeSystemPageWriter(IMasterDataReferenceGuard referenceGuard)
    : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdContainerTypeSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "容器编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "容器名称");

        MdContainerType? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdContainerType>()
                .Where(c => c.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("容器类型不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var kindRaw = h.ContainsKey("kind")
            ? MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "kind")
            : existing?.Kind ?? ContainerKinds.Pallet;
        var kind = string.IsNullOrWhiteSpace(kindRaw) ? ContainerKinds.Pallet : kindRaw.ToLowerInvariant();
        if (!ContainerKinds.IsValid(kind))
        {
            throw new BizException($"不支持的容器分类 '{kindRaw}'", 422, 422);
        }

        var modeRaw = h.ContainsKey("capacity_mode")
            ? MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "capacity_mode")
            : existing?.CapacityMode ?? ContainerCapacityModes.BarcodeCount;
        var capacityMode = string.IsNullOrWhiteSpace(modeRaw) ? ContainerCapacityModes.BarcodeCount : modeRaw.ToLowerInvariant();
        if (!ContainerCapacityModes.IsValid(capacityMode))
        {
            throw new BizException($"不支持的容量计算方式 '{modeRaw}'", 422, 422);
        }

        var capacity = (!context.IsUpdate || h.ContainsKey("capacity"))
            ? (MasterDataSystemBindingHelper.ReadNullableDecimal(h, "capacity", "最大容量") ?? 0m)
            : existing!.Capacity;
        if (capacity <= 0m)
        {
            throw new BizException("容器最大容量必须大于 0", 422, 422);
        }

        if (string.Equals(capacityMode, ContainerCapacityModes.BarcodeCount, StringComparison.OrdinalIgnoreCase)
            && capacity != Math.Truncate(capacity))
        {
            throw new BizException("按条码个数计容时，最大容量必须为正整数", 422, 422);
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
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "容器编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "容器名称");

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdContainerType>(
            db,
            c => c.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"容器类型编码 '{code}' 已存在",
            ct);

        if (!context.IsUpdate)
        {
            var id = MasterDataSystemBindingHelper.ResolveNewId(context);
            var kind = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "kind") ?? ContainerKinds.Pallet).ToLowerInvariant();
            var capacityMode = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "capacity_mode") ?? ContainerCapacityModes.BarcodeCount).ToLowerInvariant();

            var entity = new MdContainerType
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                Kind = kind,
                CapacityMode = capacityMode,
                Capacity = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "capacity", "最大容量") ?? 1m,
                AllowNested = MasterDataSystemBindingHelper.ReadBool(h, "allow_nested", false),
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
            var existing = await db.Queryable<MdContainerType>()
                .Where(c => c.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("容器类型不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("kind"))
            {
                existing.Kind = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "kind") ?? ContainerKinds.Pallet).ToLowerInvariant();
            }
            if (h.ContainsKey("capacity_mode"))
            {
                existing.CapacityMode = (MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "capacity_mode") ?? ContainerCapacityModes.BarcodeCount).ToLowerInvariant();
            }
            if (h.ContainsKey("capacity")) existing.Capacity = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "capacity", "最大容量") ?? 1m;
            if (h.ContainsKey("allow_nested")) existing.AllowNested = MasterDataSystemBindingHelper.ReadBool(h, "allow_nested", existing.AllowNested);
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(c => new
                {
                    c.Code,
                    c.Name,
                    c.Kind,
                    c.CapacityMode,
                    c.Capacity,
                    c.AllowNested,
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

        var items = await context.Db.Queryable<MdContainerType>()
            .Where(c => context.Ids.Contains(c.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分容器类型不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdContainerType>(c => context.Ids.Contains(c.Id), context.UserId);
    }
}
