using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_uom_conversion</c> 全局单位换算系统数据源声明（Spec §9.2）。
/// </summary>
public sealed class MdUomConversionSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_uom_conversion";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("from_uom_id", "来源单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("to_uom_id", "目标单位", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("rate", "换算率", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: true, Required: true, Unique: false, Filterable: false, Sortable: true),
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
    public string Name => "全局单位换算";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_uom_conversion";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_uom_conversion</c> 全局单位换算领域写入适配器（同单位校验、rate > 0、双向重复检查）。
/// </summary>
public sealed class MdUomConversionSystemPageWriter(IMasterDataReferenceGuard referenceGuard)
    : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdUomConversionSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        MdUomConversion? existing = null;
        if (context.IsUpdate)
        {
            existing = await db.Queryable<MdUomConversion>()
                .Where(c => c.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("单位换算记录不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
        }

        var fromUomId = (!context.IsUpdate || h.ContainsKey("from_uom_id"))
            ? MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "from_uom_id", "来源单位")
            : existing!.FromUomId;

        var toUomId = (!context.IsUpdate || h.ContainsKey("to_uom_id"))
            ? MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "to_uom_id", "目标单位")
            : existing!.ToUomId;

        if (fromUomId == toUomId)
        {
            throw new BizException("来源单位与目标单位不能相同", 422, 422);
        }

        var rate = (!context.IsUpdate || h.ContainsKey("rate"))
            ? MasterDataSystemBindingHelper.ReadNullableDecimal(h, "rate", "换算率")
            : existing!.Rate;
        if (!rate.HasValue || rate.Value <= 0m)
        {
            throw new BizException("换算率必须大于 0", 422, 422);
        }

        await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, fromUomId, "来源单位", ct);
        await MasterDataSystemBindingHelper.EnsureEntityExistsAsync<MdUom>(db, toUomId, "目标单位", ct);

        var status = MasterDataSystemBindingHelper.ReadStatus(h, existing?.Status ?? MasterDataStatus.Enabled);
        if (existing is not null)
        {
            var targetStatus = h.ContainsKey("status") ? status : existing.Status;
            await EnsureCanDisableIfTransitionedAsync(existing.Status, targetStatus, existing.Id, ct);
        }

        var conflictQuery = db.Queryable<MdUomConversion>()
            .Where(c => (c.FromUomId == fromUomId && c.ToUomId == toUomId)
                     || (c.FromUomId == toUomId && c.ToUomId == fromUomId));
        if (context.IsUpdate)
        {
            conflictQuery = conflictQuery.Where(c => c.Id != context.RecordId);
        }

        if (await conflictQuery.AnyAsync(ct))
        {
            throw new BizException("该单位组合（含反向换算）已存在换算关系，请勿重复配置", 422, 422);
        }
    }

    public override async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var h = context.HeaderValues;
        var now = DateTime.UtcNow;

        if (!context.IsUpdate)
        {
            var id = MasterDataSystemBindingHelper.ResolveNewId(context);
            var entity = new MdUomConversion
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                FromUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "from_uom_id", "来源单位"),
                ToUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "to_uom_id", "目标单位"),
                Rate = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "rate", "换算率")!.Value,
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
            var existing = await db.Queryable<MdUomConversion>()
                .Where(c => c.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("单位换算记录不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            if (h.ContainsKey("from_uom_id")) existing.FromUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "from_uom_id", "来源单位");
            if (h.ContainsKey("to_uom_id")) existing.ToUomId = MasterDataSystemBindingHelper.ReadRequiredPositiveLong(h, "to_uom_id", "目标单位");
            if (h.ContainsKey("rate")) existing.Rate = MasterDataSystemBindingHelper.ReadNullableDecimal(h, "rate", "换算率")!.Value;
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(c => new
                {
                    c.FromUomId,
                    c.ToUomId,
                    c.Rate,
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

        var items = await context.Db.Queryable<MdUomConversion>()
            .Where(c => context.Ids.Contains(c.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分单位换算记录不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdUomConversion>(c => context.Ids.Contains(c.Id), context.UserId);
    }
}
