using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// <c>md_uom</c> 计量单位系统数据源声明（Spec §9.2）。
/// </summary>
public sealed class MdUomSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_uom";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "单位编码", "string", Length: 32, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "单位名称", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("precision", "小数位精度", "int", Control: "int", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: true),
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
    public string Name => "计量单位";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_uom";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetailMap;
    public IReadOnlyList<string> AllowedActions => MasterDataSystemBindingHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields => MasterDataSystemBindingHelper.EmptyStatusFields;
    public IReadOnlyList<string> FilterableFields => FilterableList;
    public IReadOnlyList<string> SortableFields => SortableList;
}

/// <summary>
/// <c>md_uom</c> 计量单位领域写入适配器（编码唯一、precision 0~6 合法性及引用守卫）。
/// </summary>
public sealed class MdUomSystemPageWriter(IMasterDataReferenceGuard referenceGuard)
    : MasterDataSystemPageWriterBase(referenceGuard)
{
    public override string SourceCode => MdUomSystemPageSource.SourceCode;

    public override async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var db = context.Db;
        var h = context.HeaderValues;

        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "单位编码");
        _ = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "单位名称");

        var precision = MasterDataSystemBindingHelper.ReadNullableInt(h, "precision", "小数位精度") ?? 2;
        if (precision is < 0 or > 6)
        {
            throw new BizException("小数位精度必须在 0 到 6 之间", 422, 422);
        }

        var status = MasterDataSystemBindingHelper.ReadStatus(h, MasterDataStatus.Enabled);

        if (context.IsUpdate)
        {
            var existing = await db.Queryable<MdUom>()
                .Where(u => u.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("计量单位不存在", 404, 404);
            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);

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
        var code = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "code", "单位编码");
        var name = MasterDataSystemBindingHelper.ReadRequiredTrimmedString(h, "name", "单位名称");

        await MasterDataSystemBindingHelper.EnsureUniqueAsync<MdUom>(
            db,
            u => u.Code == code,
            context.IsUpdate ? context.RecordId : null,
            $"计量单位编码 '{code}' 已存在",
            ct);

        if (!context.IsUpdate)
        {
            var id = MasterDataSystemBindingHelper.ResolveNewId(context);
            var entity = new MdUom
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                Code = code,
                Name = name,
                Precision = MasterDataSystemBindingHelper.ReadNullableInt(h, "precision", "小数位精度") ?? 2,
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
            var existing = await db.Queryable<MdUom>()
                .Where(u => u.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("计量单位不存在", 404, 404);

            MasterDataSystemBindingHelper.EnsureExpectedVersion(existing.Version, context.ExpectedVersion);
            var prevVersion = existing.Version;

            existing.Code = code;
            existing.Name = name;
            if (h.ContainsKey("precision")) existing.Precision = MasterDataSystemBindingHelper.ReadNullableInt(h, "precision", "小数位精度") ?? 2;
            if (h.ContainsKey("status")) existing.Status = MasterDataSystemBindingHelper.ReadStatus(h, existing.Status);
            if (h.ContainsKey("remark")) existing.Remark = MasterDataSystemBindingHelper.ReadOptionalTrimmedString(h, "remark");
            existing.Version = prevVersion + 1;
            existing.UpdatedBy = context.UserId;
            existing.UpdatedAt = now;

            var affected = await db.Updateable(existing)
                .UpdateColumns(u => new
                {
                    u.Code,
                    u.Name,
                    u.Precision,
                    u.Status,
                    u.Remark,
                    u.Version,
                    u.UpdatedBy,
                    u.UpdatedAt
                })
                .Where(u => u.Id == id && u.Version == prevVersion)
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

        var items = await context.Db.Queryable<MdUom>()
            .Where(u => context.Ids.Contains(u.Id))
            .ToListAsync(ct);
        if (items.Count != context.Ids.Count)
        {
            throw new BizException("部分计量单位不存在或无权删除", 404, 404);
        }

        await EnsureCanDeleteAllAsync(context.Ids, ct);
        await context.Db.SoftDeleteAsync<MdUom>(u => context.Ids.Contains(u.Id), context.UserId);
    }
}
