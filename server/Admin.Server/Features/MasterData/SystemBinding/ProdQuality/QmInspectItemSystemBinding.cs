using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>qm_inspect_item</c> 检验项目系统表数据源声明（Spec §9.7）。
/// </summary>
public sealed class QmInspectItemSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "qm_inspect_item";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "项目编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "项目名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("kind", "检验类型", "string", Length: 16, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("unit", "计量单位", "string", Length: 32, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("std_value", "标准值", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("upper", "上限", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("lower", "下限", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("is_key", "关键项", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 255, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetails =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    public string Code => SourceCode;
    public string Name => "检验项目";
    public string Category => "quality";
    public string AuditMode => "none";
    public string HeaderTable => "qm_inspect_item";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetails;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = [];
    public IReadOnlyList<string> FilterableFields { get; } = ["code", "name", "kind", "is_key", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["code", "name", "kind", "is_key", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>qm_inspect_item</c> 检验项目系统表写入适配器。
/// </summary>
public sealed class QmInspectItemSystemPageWriter(
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => QmInspectItemSystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "检验项目");
        ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "检验项目");

        var kind = ProdQualityWriterHelper.ReadString(context.HeaderValues, "kind")?.Trim();
        if (string.IsNullOrWhiteSpace(kind))
            kind = InspectItemKinds.Count;
        if (!InspectItemKinds.IsValid(kind))
            throw new BizException($"检验项目类型 '{kind}' 无效，必须为 count、measure 或 text", 422, 422);

        var stdValue = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "std_value");
        var upper = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "upper");
        var lower = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "lower");

        if (lower.HasValue && upper.HasValue && lower.Value > upper.Value)
            throw new BizException("检验项目下限不能大于上限", 422, 422);

        if (stdValue.HasValue)
        {
            if (lower.HasValue && stdValue.Value < lower.Value)
                throw new BizException("检验项目标准值不能小于下限", 422, 422);
            if (upper.HasValue && stdValue.Value > upper.Value)
                throw new BizException("检验项目标准值不能大于上限", 422, 422);
        }

        var duplicate = await context.Db.Queryable<QmInspectItem>()
            .Where(x => x.Code == code && (!context.IsUpdate || x.Id != context.RecordId))
            .AnyAsync(ct);
        if (duplicate)
            throw new BizException($"检验项目编码 '{code}' 已存在", 422, 422);

        if (context.IsUpdate)
        {
            var existing = await context.Db.Queryable<QmInspectItem>()
                .Where(x => x.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("检验项目不存在", 404, 404);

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
        var orgId = ProdQualityWriterHelper.ResolveOrgId(context, currentUser);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "检验项目");
        var name = ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "检验项目");
        var rawKind = ProdQualityWriterHelper.ReadString(context.HeaderValues, "kind")?.Trim();
        var kind = string.IsNullOrWhiteSpace(rawKind) ? InspectItemKinds.Count : rawKind.ToLowerInvariant();
        var unit = ProdQualityWriterHelper.ReadString(context.HeaderValues, "unit")?.Trim();
        var stdValue = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "std_value");
        var upper = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "upper");
        var lower = ProdQualityWriterHelper.ReadDecimal(context.HeaderValues, "lower");
        var isKey = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_key");
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();

        if (!context.IsUpdate)
        {
            var id = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var entity = new QmInspectItem
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = orgId,
                Code = code,
                Name = name,
                Kind = kind,
                Unit = unit,
                StdValue = stdValue.HasValue ? Math.Round(stdValue.Value, 4, MidpointRounding.AwayFromZero) : null,
                Upper = upper.HasValue ? Math.Round(upper.Value, 4, MidpointRounding.AwayFromZero) : null,
                Lower = lower.HasValue ? Math.Round(lower.Value, 4, MidpointRounding.AwayFromZero) : null,
                IsKey = isKey,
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

        var existing = await db.Queryable<QmInspectItem>()
            .Where(x => x.Id == context.RecordId)
            .FirstAsync(ct)
            ?? throw new BizException("检验项目不存在", 404, 404);

        ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

        var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
        var prevVersion = existing.Version;
        var nextVersion = prevVersion + 1;
        decimal? nextStd = stdValue.HasValue ? Math.Round(stdValue.Value, 4, MidpointRounding.AwayFromZero) : null;
        decimal? nextUpper = upper.HasValue ? Math.Round(upper.Value, 4, MidpointRounding.AwayFromZero) : null;
        decimal? nextLower = lower.HasValue ? Math.Round(lower.Value, 4, MidpointRounding.AwayFromZero) : null;

        var affected = await db.Updateable<QmInspectItem>()
            .SetColumns(x => x.Code == code)
            .SetColumns(x => x.Name == name)
            .SetColumns(x => x.Kind == kind)
            .SetColumns(x => x.Unit == unit)
            .SetColumns(x => x.StdValue == nextStd)
            .SetColumns(x => x.Upper == nextUpper)
            .SetColumns(x => x.Lower == nextLower)
            .SetColumns(x => x.IsKey == isKey)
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

        var rows = await context.Db.Queryable<QmInspectItem>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分检验项目不存在或无权删除", 404, 404);

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<QmInspectItem>(x => context.Ids.Contains(x.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("检验项目主数据不支持单据审核流转，请使用启用/停用维护", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<QmInspectItem>(
            context,
            referenceGuard,
            SourceCode,
            "检验项目",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            ct: ct);
    }
}
