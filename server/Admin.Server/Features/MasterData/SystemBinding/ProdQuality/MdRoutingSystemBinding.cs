using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Services;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// <c>md_routing</c> 工艺路线系统表数据源声明（含明细表 <c>steps</c> -> <c>md_routing_step</c>，Spec §9.6 / S3 B3-02）。
/// </summary>
public sealed class MdRoutingSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "md_routing";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new("code", "路线编码", "string", Length: 64, Control: "input", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
        new("name", "路线名称", "string", Length: 120, Control: "input", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("material_id", "适用物料", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("routing_version", "版本号", "string", Length: 32, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("effective_from", "生效日期", "date", Control: "date", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("effective_to", "失效日期", "date", Control: "date", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("is_default", "默认路线", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("status", "状态", "int", Control: "select", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true),
        new("remark", "备注", "string", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> StepFieldList =
    [
        new("seq", "工序号", "int", Control: "int", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: true),
        new("operation_id", "工序", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Unique: false, Filterable: true, Sortable: false),
        new("work_center_id", "工作中心", "string", Length: 32, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("qc_checkpoint_type", "检验点", "string", Length: 16, Control: "select", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("predecessor_step_seq", "前道工序号", "int", Control: "int", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("successor_step_seq", "后道工序号", "int", Control: "int", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("is_report", "是否报工", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("is_inspect", "是否质检", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("setup_minutes", "准备工时(分)", "decimal", Precision: 12, Scale: 2, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("run_minutes", "加工工时(分)", "decimal", Precision: 12, Scale: 2, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("std_minutes", "标准工时(分)", "decimal", Precision: 12, Scale: 2, Control: "decimal", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false),
        new("remark", "备注", "string", Length: 255, Control: "input", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemDetailDescriptor> DetailTableList =
    [
        new("steps", "工序步骤", "md_routing_step", StepFieldList)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["steps"] = StepFieldList
        };

    public string Code => SourceCode;
    public string Name => "工艺路线";
    public string Category => "master";
    public string AuditMode => "none";
    public string HeaderTable => "md_routing";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => DetailTableList;
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => DetailFieldMap;
    public IReadOnlyList<string> AllowedActions => ProdQualityWriterHelper.StandardMasterActions;
    public IReadOnlyList<string> StatusFields { get; } = ["doc_status"];
    public IReadOnlyList<string> FilterableFields { get; } = ["code", "name", "material_id", "routing_version", "doc_status", "effective_from", "effective_to", "is_default", "status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["code", "name", "material_id", "routing_version", "doc_status", "effective_from", "effective_to", "status", "created_at", "updated_at"];
}

/// <summary>
/// <c>md_routing</c> 工艺路线系统表写入适配器。
/// </summary>
public sealed class MdRoutingSystemPageWriter(
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null) : ISystemPageWriter
{
    public string SourceCode => MdRoutingSystemPageSource.SourceCode;

    public async Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "工艺路线");
        ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "工艺路线");

        var duplicate = await context.Db.Queryable<MdRouting>()
            .Where(x => x.Code == code && (!context.IsUpdate || x.Id != context.RecordId))
            .AnyAsync(ct);
        if (duplicate)
            throw new BizException($"工艺路线编码 '{code}' 已存在", 422, 422);

        MdRouting? existing = null;
        HashSet<long> existingOperationIds = [];
        if (context.IsUpdate)
        {
            existing = await context.Db.Queryable<MdRouting>()
                .Where(x => x.Id == context.RecordId)
                .FirstAsync(ct)
                ?? throw new BizException("工艺路线不存在", 404, 404);

            if (MesMasterDocStatus.IsReadOnly(existing.DocStatus))
                throw new BizException($"工艺路线 '{existing.Code}' 已审核或已失效，禁止直接修改", 422, 422);

            var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
            if (existing.Status == MasterDataStatus.Enabled && nextStatus == MasterDataStatus.Disabled)
            {
                await referenceGuard.EnsureCanDisableAsync(SourceCode, existing.Id, ct);
            }

            existingOperationIds = (await context.Db.Queryable<MdRoutingStep>()
                    .Where(s => s.HeaderId == existing.Id)
                    .Select(s => s.OperationId)
                    .ToListAsync(ct))
                .ToHashSet();
        }
        else
        {
            ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, MasterDataStatus.Enabled);
        }

        var routingVersion = ResolveRoutingVersion(context.HeaderValues, existing);
        if (routingVersion.Length > 32)
            throw new BizException("工艺路线版本号不能超过 32 个字符", 422, 422);

        var effectiveFrom = context.HeaderValues.ContainsKey("effective_from")
            ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_from")?.Date
            : existing?.EffectiveFrom?.Date;
        var effectiveTo = context.HeaderValues.ContainsKey("effective_to")
            ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date
            : existing?.EffectiveTo?.Date;
        if (effectiveFrom.HasValue && effectiveTo.HasValue && effectiveTo.Value < effectiveFrom.Value)
            throw new BizException("工艺路线失效日期不能早于生效日期", 422, 422);

        var materialId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "material_id");
        if (materialId is > 0)
        {
            var material = await context.Db.Queryable<MdMaterial>()
                .Where(m => m.Id == materialId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("关联物料不存在", 422, 422);

            if ((!context.IsUpdate || existing?.MaterialId != materialId)
                && material.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"物料 '{material.Code}' 已停用，禁止新单据选择", 422, 422);
            }

            var matVerDup = await context.Db.Queryable<MdRouting>()
                .Where(x => x.MaterialId == materialId.Value
                            && x.RoutingVersion == routingVersion
                            && (!context.IsUpdate || x.Id != context.RecordId))
                .AnyAsync(ct);
            if (matVerDup)
                throw new BizException($"物料 '{material.Code}' 已存在工艺路线版本 '{routingVersion}'", 422, 422);
        }

        var steps = context.DetailRows.TryGetValue("steps", out var stepRows) ? stepRows : [];
        var stepInputs = new List<RoutingStepGraphInput>(steps.Count);
        var operationIds = new HashSet<long>();

        for (var i = 0; i < steps.Count; i++)
        {
            var row = steps[i];
            var seq = ProdQualityWriterHelper.ReadInt(row, "seq") ?? 0;
            var opId = ProdQualityWriterHelper.ReadLong(row, "operation_id") ?? 0L;
            var wcId = ProdQualityWriterHelper.ReadLong(row, "work_center_id");
            var qcType = ProdQualityWriterHelper.ReadString(row, "qc_checkpoint_type")?.Trim();
            var predSeq = ProdQualityWriterHelper.ReadInt(row, "predecessor_step_seq");
            var succSeq = ProdQualityWriterHelper.ReadInt(row, "successor_step_seq");
            var setupMinutes = ProdQualityWriterHelper.ReadDecimal(row, "setup_minutes") ?? 0m;
            var runMinutes = ProdQualityWriterHelper.ReadDecimal(row, "run_minutes") ?? 0m;
            var stdMinutes = ProdQualityWriterHelper.ReadDecimal(row, "std_minutes") ?? 0m;

            stepInputs.Add(new RoutingStepGraphInput(
                seq,
                opId,
                wcId,
                qcType,
                predSeq,
                succSeq,
                stdMinutes,
                setupMinutes,
                runMinutes));

            if (opId > 0)
            {
                operationIds.Add(opId);
            }
        }

        RoutingService.ValidateStepsSequenceAndGraphStatic(stepInputs);

        if (operationIds.Count > 0)
        {
            var ops = (await context.Db.Queryable<MdOperation>()
                    .Where(o => operationIds.Contains(o.Id))
                    .ToListAsync(ct))
                .ToDictionary(o => o.Id);

            foreach (var opId in operationIds)
            {
                if (!ops.TryGetValue(opId, out var op))
                    throw new BizException($"工序步骤引用的工序(ID={opId})不存在", 422, 422);

                if (!existingOperationIds.Contains(opId) && op.Status != MasterDataStatus.Enabled)
                    throw new BizException($"工序 '{op.Code}' 已停用，禁止新单据选择", 422, 422);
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
        var code = ProdQualityWriterHelper.RequireNonEmptyCode(context.HeaderValues, "工艺路线");
        var name = ProdQualityWriterHelper.RequireNonEmptyName(context.HeaderValues, "工艺路线");
        var rawMatId = ProdQualityWriterHelper.ReadLong(context.HeaderValues, "material_id");
        long? materialId = rawMatId is > 0 ? rawMatId.Value : null;
        var remark = ProdQualityWriterHelper.ReadString(context.HeaderValues, "remark")?.Trim();
        var steps = context.DetailRows.TryGetValue("steps", out var stepRows) ? stepRows : [];

        long headerId;
        if (!context.IsUpdate)
        {
            headerId = context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();
            var routingVersion = ResolveRoutingVersion(context.HeaderValues, existing: null);
            var effectiveFrom = ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_from")?.Date;
            var effectiveTo = ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date;
            var isDefault = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_default", false);

            var header = new MdRouting
            {
                Id = headerId,
                TenantId = context.TenantId,
                OrgId = orgId,
                Code = code,
                Name = name,
                MaterialId = materialId,
                RoutingVersion = routingVersion,
                DocStatus = MesMasterDocStatus.Draft,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = effectiveTo,
                IsDefault = isDefault,
                Status = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, MasterDataStatus.Enabled),
                Remark = remark,
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };
            await db.Insertable(header).ExecuteCommandAsync(ct);
        }
        else
        {
            headerId = context.RecordId;
            var existing = await db.Queryable<MdRouting>()
                .Where(x => x.Id == headerId)
                .FirstAsync(ct)
                ?? throw new BizException("工艺路线不存在", 404, 404);

            ProdQualityWriterHelper.EnsureVersionMatch(existing.Version, context.ExpectedVersion);

            var routingVersion = ResolveRoutingVersion(context.HeaderValues, existing);
            var effectiveFrom = context.HeaderValues.ContainsKey("effective_from")
                ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_from")?.Date
                : existing.EffectiveFrom;
            var effectiveTo = context.HeaderValues.ContainsKey("effective_to")
                ? ProdQualityWriterHelper.ReadDateTime(context.HeaderValues, "effective_to")?.Date
                : existing.EffectiveTo;
            var isDefault = ProdQualityWriterHelper.ReadBool(context.HeaderValues, "is_default", existing.IsDefault);
            var nextStatus = ProdQualityWriterHelper.ResolveStatusOrDefault(context.HeaderValues, existing.Status);
            var prevVersion = existing.Version;
            var nextVersion = prevVersion + 1;

            var affected = await db.Updateable<MdRouting>()
                .SetColumns(x => x.Code == code)
                .SetColumns(x => x.Name == name)
                .SetColumns(x => x.MaterialId == materialId)
                .SetColumns(x => x.RoutingVersion == routingVersion)
                .SetColumns(x => x.EffectiveFrom == effectiveFrom)
                .SetColumns(x => x.EffectiveTo == effectiveTo)
                .SetColumns(x => x.IsDefault == isDefault)
                .SetColumns(x => x.Status == nextStatus)
                .SetColumns(x => x.Remark == remark)
                .SetColumns(x => x.Version == nextVersion)
                .SetColumns(x => x.UpdatedBy == context.UserId)
                .SetColumns(x => x.UpdatedAt == now)
                .Where(x => x.Id == headerId && x.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);

            await db.SoftDeleteAsync<MdRoutingStep>(s => s.HeaderId == headerId, context.UserId);
        }

        var stepEntities = BuildStepEntities(headerId, context, orgId, steps, now);
        if (stepEntities.Count > 0)
        {
            await db.Insertable(stepEntities).ExecuteCommandAsync(ct);
        }

        return headerId;
    }

    public async Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Ids.Count == 0)
            return;

        var rows = await context.Db.Queryable<MdRouting>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (rows.Count != context.Ids.Count)
            throw new BizException("部分工艺路线不存在或无权删除", 404, 404);

        foreach (var row in rows)
        {
            if (MesMasterDocStatus.IsReadOnly(row.DocStatus))
                throw new BizException($"工艺路线 '{row.Code}' 已审核或已失效，禁止删除", 422, 422);
        }

        foreach (var id in context.Ids)
        {
            await referenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }

        await context.Db.SoftDeleteAsync<MdRoutingStep>(s => context.Ids.Contains(s.HeaderId), context.UserId);
        await context.Db.SoftDeleteAsync<MdRouting>(x => context.Ids.Contains(x.Id), context.UserId);
    }

    public Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
        => throw new BizException("工艺路线审核请使用 /api/v1/mes/routing/{id}/audit 等专用接口", 422, 422);

    public Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ProdQualityWriterHelper.ExecuteStandardEnableDisableAsync<MdRouting>(
            context,
            referenceGuard,
            SourceCode,
            "工艺路线",
            x => x.Status,
            (x, s) => x.Status = s,
            x => x.Version,
            (x, v) => x.Version = v,
            ct: ct);
    }

    private static string ResolveRoutingVersion(IDictionary<string, object?> headerValues, MdRouting? existing)
    {
        var raw = ProdQualityWriterHelper.ReadString(headerValues, "routing_version")?.Trim();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            return raw;
        }

        return string.IsNullOrWhiteSpace(existing?.RoutingVersion) ? "V1.0" : existing.RoutingVersion;
    }

    private static List<MdRoutingStep> BuildStepEntities(
        long headerId,
        SystemWriteContext context,
        long orgId,
        List<Dictionary<string, object?>> steps,
        DateTime now)
    {
        var result = new List<MdRoutingStep>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var row = steps[i];
            var setupMinutes = Math.Round(ProdQualityWriterHelper.ReadDecimal(row, "setup_minutes") ?? 0m, 2, MidpointRounding.AwayFromZero);
            var runMinutes = Math.Round(ProdQualityWriterHelper.ReadDecimal(row, "run_minutes") ?? 0m, 2, MidpointRounding.AwayFromZero);
            var rawStd = ProdQualityWriterHelper.ReadDecimal(row, "std_minutes");
            var stdMinutes = rawStd.HasValue && (rawStd.Value > 0m || (setupMinutes == 0m && runMinutes == 0m))
                ? Math.Round(rawStd.Value, 2, MidpointRounding.AwayFromZero)
                : Math.Round(setupMinutes + runMinutes, 2, MidpointRounding.AwayFromZero);
            var rawWcId = ProdQualityWriterHelper.ReadLong(row, "work_center_id");

            result.Add(new MdRoutingStep
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                OrgId = orgId,
                HeaderId = headerId,
                Sort = i + 1,
                Seq = ProdQualityWriterHelper.ReadInt(row, "seq") ?? (i + 1) * 10,
                OperationId = ProdQualityWriterHelper.ReadLong(row, "operation_id") ?? 0L,
                WorkCenterId = rawWcId is > 0 ? rawWcId.Value : null,
                QcCheckpointType = QcCheckpointTypes.Normalize(ProdQualityWriterHelper.ReadString(row, "qc_checkpoint_type")),
                PredecessorStepSeq = ProdQualityWriterHelper.ReadInt(row, "predecessor_step_seq"),
                SuccessorStepSeq = ProdQualityWriterHelper.ReadInt(row, "successor_step_seq"),
                IsReport = ProdQualityWriterHelper.ReadBool(row, "is_report"),
                IsInspect = ProdQualityWriterHelper.ReadBool(row, "is_inspect"),
                StdMinutes = stdMinutes,
                SetupMinutes = setupMinutes,
                RunMinutes = runMinutes,
                Remark = ProdQualityWriterHelper.ReadString(row, "remark")?.Trim(),
                Version = 1,
                Progress = 0,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            });
        }
        return result;
    }
}
