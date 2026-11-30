using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>md_operation</c> 工序系统表数据源声明（Spec §9.6）。
/// </summary>
public sealed class MdOperationSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_operation";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "工序编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "工序名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("is_outsource", "是否委外", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("is_inspect", "是否质检", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 255, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetails =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    public string Code => SourceCode;
    public string Name => "工序";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_operation";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetails;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = [];
    public IReadOnlyList<string> FilterableFields { get; } = ["code", "name", "is_outsource", "is_inspect", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["code", "name", "is_outsource", "is_inspect", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>md_operation</c> 工序系统表写入适配器。
/// </summary>
public sealed class MdOperationSystemPageWriter(
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => MdOperationSystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "工序");
        ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "工序");

        var duplicate = await context.Db.Queryable<MdOperation>()
            .Where(x => x.Code == code && (!context.IsUpdate || x.Id != context.RecordId))
            .AnyAsync(ct);
        if (duplicate)
            throw new BizException($"工序编码 '{code}' 已存在", 422, 422);

        if (context.IsUpdate)
        {
            var existing = await context.Db.Queryable<MdOperation>()
                .Where(x => x.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("工序不存在", 404, 404);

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
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var now = DateTime.UtcNow;
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "工序");
        var name = ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "工序");
        var isOutsource = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_outsource");
        var isInspect = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_inspect");
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();

        if (!context.IsUpdate)
        {
            var id = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var entity = new MdOperation
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = ProdQualityWriterHelper.ResolveOrgId(context, currentUser),
                Code = code,
                Name = name,
                IsOutsource = isOutsource,
                IsInspect = isInspect,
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

        var existing = await db.Queryable<MdOperation>()
            .Where(x => x.Id == context.RecordId)
            .FirstAsync(ct)
            ?? throw new BizException("工序不存在", 404, 404);

        ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

        var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
        var prevVersion = existing.Version;
        var nextVersion = prevVersion + 1;

        var affected = await db.Updateable<MdOperation>()
            .SetColumns(x => x.Code == code)
            .SetColumns(x => x.Name == name)
            .SetColumns(x => x.IsOutsource == isOutsource)
            .SetColumns(x => x.IsInspect == isInspect)
            .SetColumns(x => x.Status == nextStatus)
            .SetColumns(x => x.Remark == remark)
            .SetColumns(x => x.Version == nextVersion)
            .SetColumns(x => x.UpdatedBy == context.UserId)
            .SetColumns(x => x.UpdatedAt == now)
            .Where(x => x.Id == context.RecordId && x.Version == prevVersion)
            .ExecuteCommandAsync(ct);

        if (affected == 0)
            throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);

        return context.RecordId;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
            return;

        var rows = await context.Db.Queryable<MdOperation>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分工序不存在或无权删除", 404, 404);

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<MdOperation>(x => context.Ids.Contains(x.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("工序主数据不支持单据审核流转，请使用启用/停用维护", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<MdOperation>(
            context,
            referenceGuard,
            SourceCode,
            "工序",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            ct: ct);
    }
}
