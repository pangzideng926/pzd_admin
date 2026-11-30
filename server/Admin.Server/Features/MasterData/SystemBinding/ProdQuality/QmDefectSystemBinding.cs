using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>qm_defect</c> 不良信息系统表数据源声明（Spec §9.7）。
/// </summary>
public sealed class QmDefectSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "qm_defect";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "不良编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "不良名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("category_id", "不良分类", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("level", "严重等级", "string", Length: 16, Control: "select", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 255, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> EmptyDetails =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);

    public string Code => SourceCode;
    public string Name => "不良信息";
    public string Category => "quality";
    public string AuditMode => "none";
    public string HeaderTable => "qm_defect";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => EmptyDetails;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = [];
    public IReadOnlyList<string> FilterableFields { get; } = ["code", "name", "category_id", "level", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["code", "name", "category_id", "level", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>qm_defect</c> 不良信息系统表写入适配器。
/// </summary>
public sealed class QmDefectSystemPageWriter(
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => QmDefectSystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "不良信息");
        ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "不良信息");

        var level = ProdQualityWriterHelper.ReadString(context.HeaderValues, "level")?.Trim();
        if (string.IsNullOrWhiteSpace(level))
            level = DefectLevels.Minor;
        if (!DefectLevels.IsValid(level))
            throw new BizException($"不良严重等级 '{level}' 无效，必须为 critical、major 或 minor", 422, 422);

        var duplicate = await context.Db.Queryable<QmDefect>()
            .Where(x => x.Code == code && (!context.IsUpdate || x.Id != context.RecordId))
            .AnyAsync(ct);
        if (duplicate)
            throw new BizException($"不良编码 '{code}' 已存在", 422, 422);

        QmDefect? existing = null;
        if (context.IsUpdate)
        {
            existing = await context.Db.Queryable<QmDefect>()
                .Where(x => x.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("不良信息不存在", 404, 404);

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

        var categoryId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "category_id");
        if (categoryId is > 0)
        {
            var cat = await context.Db.Queryable<QmDefectCategory>()
                .Where(c => c.Id == categoryId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("关联的不良分类不存在", 422, 422);

            if ((!context.IsUpdate || existing?.CategoryId != categoryId)
                && cat.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"不良分类 '{cat.Code}' 已停用，禁止新单据选择", 422, 422);
            }
        }
    }

    public async Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await ValidateGatesAsync(context, ct);

        var db = context.Db;
        var now = DateTime.UtcNow;
        var orgId = ProdQualityWriterHelper.ResolveOrgId(context, currentUser);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "不良信息");
        var name = ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "不良信息");
        var rawCatId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "category_id");
        long? categoryId = rawCatId is > 0 ? rawCatId.Value : null;
        var rawLevel = ProdQualityWriterHelper.ReadString(context.HeaderValues, "level")?.Trim();
        var level = string.IsNullOrWhiteSpace(rawLevel) ? DefectLevels.Minor : rawLevel.ToLowerInvariant();
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();

        if (!context.IsUpdate)
        {
            var id = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var entity = new QmDefect
            {
                Id = id,
                TenantId = context.TenantId,
                OrgId = orgId,
                Code = code,
                Name = name,
                CategoryId = categoryId,
                Level = level,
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

        var existing = await db.Queryable<QmDefect>()
            .Where(x => x.Id == context.RecordId)
            .FirstAsync(ct)
            ?? throw new BizException("不良信息不存在", 404, 404);

        ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

        var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
        var prevVersion = existing.Version;
        var nextVersion = prevVersion + 1;

        var affected = await db.Updateable<QmDefect>()
            .SetColumns(x => x.Code == code)
            .SetColumns(x => x.Name == name)
            .SetColumns(x => x.CategoryId == categoryId)
            .SetColumns(x => x.Level == level)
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

        var rows = await context.Db.Queryable<QmDefect>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分不良信息不存在或无权删除", 404, 404);

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<QmDefect>(x => context.Ids.Contains(x.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("不良信息主数据不支持单据审核流转，请使用启用/停用维护", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<QmDefect>(
            context,
            referenceGuard,
            SourceCode,
            "不良信息",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            ct: ct);
    }
}
