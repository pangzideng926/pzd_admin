using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Outbox.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 自动推单与定时流转 Outbox 处理器（<c>lc.transition.auto_push</c>）及人工重试处理器（Spec §7.12）。
/// </summary>
public sealed class TransitionAutoPushOutboxHandler(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ITransitionQuantityEngine quantityEngine,
    ILowCodeRuleEngine ruleEngine,
    IRuleReferenceLoader referenceLoader,
    IParamResolver paramResolver,
    ISceneDefaultResolver sceneDefaultResolver,
    ITaskService taskService,
    IServiceProvider serviceProvider,
    ISystemPageSourceRegistry? systemSourceRegistry = null)
    : IOutboxHandler, ITransitionPushRetryHandler
{
    public const string OutboxType = "lc.transition.auto_push";

    public string Type => OutboxType;

    public async Task HandleAsync(SysOutbox message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        AutoPushOutboxPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<AutoPushOutboxPayload>(message.PayloadJson, TransitionMetadataHelper.JsonOptions);
        }
        catch (JsonException ex)
        {
            await RecordSysExLogAsync(message.TenantId, TraceContext.CurrentTraceId ?? message.TraceId, "AutoPushPayloadInvalid", ex.Message, ct);
            return;
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.RuleCode) || string.IsNullOrWhiteSpace(payload.SourcePage))
            return;

        var tenantId = currentTenant.TenantId ?? (message.TenantId > 0 ? message.TenantId : 0);
        var traceId = TraceContext.CurrentTraceId ?? payload.TraceId ?? message.TraceId;

        await ProcessAutoPushAsync(payload, tenantId, traceId, isRetry: false, existingPushLog: null, ct);
    }

    public async Task<object?> RetryAsync(long pushLogId, CancellationToken ct = default)
    {
        var log = await db.Queryable<LcPushLog>()
            .Where(l => l.Id == pushLogId && !l.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("推单执行记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (string.Equals(log.Status, LcPushLogStatus.Success, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("已推单成功的记录无需重试", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? log.TenantId;
        var traceId = TraceContext.CurrentTraceId ?? log.TraceId;

        // 若此前为 Draft 且目标草稿仍存在且尚未审核，优先尝试推进既有草稿单至 TargetStatus
        if (string.Equals(log.Status, LcPushLogStatus.Draft, StringComparison.OrdinalIgnoreCase) && log.TargetId is > 0)
        {
            var promoted = await TryPromoteExistingDraftAsync(log, tenantId, traceId, ct);
            if (promoted is not null)
            {
                return TransitionConfigService.ToPushLogDto(promoted);
            }
        }

        var payload = new AutoPushOutboxPayload
        {
            RuleCode = log.RuleCode,
            SourcePage = log.SourcePage,
            SourceId = log.SourceId,
            SourceLineId = log.SourceLineId,
            Event = log.Event,
            Depth = log.Depth,
            TraceId = traceId,
            RetryPushLogId = log.Id
        };

        var updatedLog = await ProcessAutoPushAsync(payload, tenantId, traceId, isRetry: true, existingPushLog: log, ct);
        return updatedLog is null ? null : TransitionConfigService.ToPushLogDto(updatedLog);
    }

    private async Task<LcPushLog?> TryPromoteExistingDraftAsync(
        LcPushLog log,
        long tenantId,
        string? traceId,
        CancellationToken ct)
    {
        var loadedTarget = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, log.TargetPage, ct);
        var ruleEntity = await db.Queryable<LcTransition>()
            .Where(t => t.Code == log.RuleCode && !t.IsDeleted)
            .FirstAsync(ct);
        var rule = ruleEntity is null ? null : TransitionMetadataHelper.TryDeserializeRule(ruleEntity);
        if (loadedTarget is null || rule is null)
            return null;

        var rawDraft = await TransitionMetadataHelper.LoadRawHeaderAsync(
            db, loadedTarget.Value.Config, log.TargetId!.Value, tenantId, systemSourceRegistry);
        if (rawDraft is null)
            return null;

        var (actorUserId, actorAccount) = await ResolveActorAsync(tenantId, rawDraft, ct);
        var pipeline = serviceProvider.GetRequiredService<LowCodeCommandPipeline>();
        var execState = new TransitionRuntimeExecutionState
        {
            Depth = log.Depth + 1,
            ActorUserId = actorUserId,
            ActorTenantId = tenantId,
            ActorAccount = actorAccount,
            SkipPermissionCheck = true
        };

        try
        {
            using (TransitionRuntimeExecutionScope.Push(execState))
            {
                await dbLockManager.ExecuteImmediateAsync(db, async () =>
                {
                    await AdvanceTargetStatusIfNeededAsync(pipeline, loadedTarget.Value.Config, rule, log.TargetId.Value, ct);
                }, ct);
            }

            log.Status = LcPushLogStatus.Success;
            log.Error = null;
            log.Attempts += 1;
            log.TraceId = traceId;
            await db.Updateable(log).UpdateColumns(l => new { l.Status, l.Error, l.Attempts, l.TraceId, l.UpdatedAt }).ExecuteCommandAsync(ct);

            if (log.TaskId is > 0)
            {
                await taskService.AutoCloseBySourceAsync("lc_transition", log.SourceId, "草稿已补全并重试推单成功", ct);
            }

            return log;
        }
        catch (Exception ex) when (ex is ValidationException or BizException)
        {
            log.Error = ExtractErrorMessage(ex);
            log.Attempts += 1;
            log.TraceId = traceId;
            await db.Updateable(log).UpdateColumns(l => new { l.Error, l.Attempts, l.TraceId, l.UpdatedAt }).ExecuteCommandAsync(ct);
            return log;
        }
    }

    private async Task<LcPushLog?> ProcessAutoPushAsync(
        AutoPushOutboxPayload payload,
        long tenantId,
        string? traceId,
        bool isRetry,
        LcPushLog? existingPushLog,
        CancellationToken ct)
    {
        existingPushLog ??= await FindExistingPushLogAsync(tenantId, payload, ct);

        // 1. 级联深度 > 5 层熔断：记录 Failed 推单日志与 SysExLog，不抛出死信异常
        if (payload.Depth > 5)
        {
            const string depthErr = "自动推单深度超过 5 层限制";
            var ruleEntity = await db.Queryable<LcTransition>().Where(t => t.Code == payload.RuleCode && !t.IsDeleted).FirstAsync(ct);
            var targetPage = ruleEntity?.TargetPage ?? string.Empty;

            var failedLog = await UpsertPushLogAsync(
                existingPushLog,
                tenantId,
                payload,
                LcPushLogStatus.Failed,
                targetPage,
                targetId: null,
                taskId: null,
                error: depthErr,
                traceId: traceId,
                isRetry: isRetry,
                ct);

            await RecordSysExLogAsync(
                tenantId,
                traceId,
                "TransitionDepthLimitExceeded",
                $"{depthErr}（规则：{payload.RuleCode}，来源：{payload.SourcePage}#{payload.SourceId}，深度：{payload.Depth}）",
                ct);

            return failedLog;
        }

        // 2. 幂等短路：非重试且已有 Success / Draft 记录时直接跳过
        if (!isRetry && existingPushLog is not null
            && existingPushLog.Status is LcPushLogStatus.Success or LcPushLogStatus.Draft)
        {
            return existingPushLog;
        }

        // 3. 加载规则、来源单与目标页面配置
        var ruleRow = await db.Queryable<LcTransition>()
            .Where(t => t.Code == payload.RuleCode && !t.IsDeleted)
            .FirstAsync(ct);
        var rule = ruleRow is null ? null : TransitionMetadataHelper.TryDeserializeRule(ruleRow);
        if (rule is null || !rule.Enabled)
        {
            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Failed,
                ruleRow?.TargetPage ?? string.Empty, null, null,
                $"流转规则 '{payload.RuleCode}' 不存在或未启用", traceId, isRetry, ct);
        }

        var srcLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, payload.SourcePage, ct);
        var targetLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, rule.Target.Page, ct);
        if (srcLoaded is null || targetLoaded is null)
        {
            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Failed,
                rule.Target.Page, null, null,
                "来源或目标低代码页面尚未发布", traceId, isRetry, ct);
        }

        var srcConfig = srcLoaded.Value.Config;
        var targetConfig = targetLoaded.Value.Config;
        var rawSrcHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, srcConfig, payload.SourceId, tenantId, systemSourceRegistry);
        if (rawSrcHeader is null)
        {
            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Failed,
                rule.Target.Page, null, null,
                $"来源单据 {payload.SourcePage}#{payload.SourceId} 不存在或已删除", traceId, isRetry, ct);
        }

        var (actorUserId, actorAccount) = await ResolveActorAsync(tenantId, rawSrcHeader, ct);
        var srcEndpoint = (rule.Sources ?? []).FirstOrDefault(s => string.Equals(s.Page?.Trim(), payload.SourcePage, StringComparison.OrdinalIgnoreCase));
        var srcDetailCode = string.IsNullOrWhiteSpace(srcEndpoint?.Detail) ? "header" : srcEndpoint!.Detail.Trim();
        var isHeaderSrc = string.Equals(srcDetailCode, "header", StringComparison.OrdinalIgnoreCase);

        var typedSrcHeader = TransitionMetadataHelper.ReadTypedHeaderValues(srcConfig, rawSrcHeader, systemSourceRegistry);
        var allSrcDetails = await LoadAllTypedDetailsAsync(srcConfig, payload.SourceId, tenantId);
        var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);
        var srcFields = TransitionMetadataHelper.GetEndpointFields(srcConfig, srcDetailCode);

        var qualifyingLines = new List<(long? SourceLineId, Dictionary<string, object?> Line, decimal Qty)>();
        var candidateRows = isHeaderSrc
            ? new List<(long? LineId, Dictionary<string, object?> Row)> { (null, typedSrcHeader) }
            : allSrcDetails.GetValueOrDefault(srcDetailCode, [])
                .Select(r => (LineId: (long?)Convert.ToInt64(r["id"], CultureInfo.InvariantCulture), Row: r))
                .ToList();

        foreach (var (lineId, row) in candidateRows)
        {
            if (payload.SourceLineId.HasValue && lineId != payload.SourceLineId.Value)
                continue;

            var condOk = await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                rule, srcConfig, typedSrcHeader, allSrcDetails, row, db, referenceLoader, paramSnapshot, ruleEngine, tenantId, ct);
            if (!condOk)
                continue;

            if (rule.MaxTimes is > 0)
            {
                var priorLinks = await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && (l.IsActive || l.IsSuperseded)
                             && l.FromPage == payload.SourcePage && l.FromId == payload.SourceId
                             && l.RuleCode == rule.Code)
                    .WhereIF(lineId.HasValue, l => l.FromLineId == lineId!.Value)
                    .WhereIF(!lineId.HasValue, l => l.FromLineId == null)
                    .ToListAsync(ct);

                var count = priorLinks.Select(l => (l.ToPage.ToLowerInvariant(), l.ToId)).Distinct().Count();
                if (count >= rule.MaxTimes.Value)
                    continue;
            }

            var eff = await quantityEngine.ComputeSourceLineRemainingAsync(
                rule, payload.SourcePage, payload.SourceId, lineId, row, srcFields, ct);
            if (eff.EffectiveRemaining <= 0m)
                continue;

            qualifyingLines.Add((lineId, row, eff.EffectiveRemaining));
        }

        if (qualifyingLines.Count == 0)
        {
            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Failed,
                rule.Target.Page, null, null,
                "来源单据无满足条件且余量大于 0 的可推单明细行", traceId, isRetry, ct);
        }

        // 4. 组装目标单据载荷
        var orgId = rawSrcHeader.TryGetValue("org_id", out var orgObj) && orgObj is not null and not DBNull
            ? Convert.ToInt64(orgObj, CultureInfo.InvariantCulture)
            : 0L;

        var headMap = await TransitionMetadataHelper.BuildTargetHeaderMapAsync(
            rule, srcConfig, targetConfig, typedSrcHeader, qualifyingLines[0].Line, sceneDefaultResolver, currentUser, orgId, ct);

        var detailList = new List<Dictionary<string, object?>>(qualifyingLines.Count);
        var lineLinks = new List<SourceLineLinkInput>(qualifyingLines.Count);

        for (var i = 0; i < qualifyingLines.Count; i++)
        {
            var qLine = qualifyingLines[i];
            var lineMap = await TransitionMetadataHelper.BuildTargetLineMapAsync(
                rule, srcConfig, targetConfig, typedSrcHeader, qLine.Line, qLine.Qty, sceneDefaultResolver, currentUser, orgId, ct);
            detailList.Add(lineMap);
            lineLinks.Add(new SourceLineLinkInput(payload.SourceId, qLine.SourceLineId, TargetRowIndex: i, Qty: qLine.Qty));
        }

        var createBodyDict = new Dictionary<string, object?>(headMap, StringComparer.Ordinal);
        if (!string.Equals(rule.Target.Detail, "header", StringComparison.OrdinalIgnoreCase))
        {
            createBodyDict[rule.Target.Detail] = detailList;
        }
        var createBodyJson = JsonSerializer.SerializeToElement(createBodyDict, AdminJsonOptions.Default);

        var sourceLink = new SourceLinkInput(
            FromPage: payload.SourcePage,
            FromId: payload.SourceId,
            FromLineId: lineLinks.Count == 1 ? lineLinks[0].FromLineId : null,
            Qty: lineLinks.Sum(x => x.Qty),
            RuleCode: rule.Code,
            Action: "autoPush",
            LineLinks: lineLinks);

        var pipeline = serviceProvider.GetRequiredService<LowCodeCommandPipeline>();

        // 5. 严格模式尝试建单并推进至 TargetStatus
        try
        {
            long createdId = 0;
            var strictState = new TransitionRuntimeExecutionState
            {
                Depth = payload.Depth + 1,
                ActorUserId = actorUserId,
                ActorTenantId = tenantId,
                ActorAccount = actorAccount,
                SkipPermissionCheck = true
            };

            using (TransitionRuntimeExecutionScope.Push(strictState))
            {
                await dbLockManager.ExecuteImmediateAsync(db, async () =>
                {
                    var createRes = await pipeline.ExecuteCreateAsync(
                        rule.Target.Page,
                        createBodyJson,
                        new RuntimeCreateOptions
                        {
                            ActionName = "自动推单",
                            UseExistingTransaction = true,
                            SkipPermissionCheck = true,
                            SourceLink = sourceLink
                        },
                        LoadRecordAfterCommandInternalAsync,
                        ct);

                    createdId = createRes.RecordId ?? 0;
                    await AdvanceTargetStatusIfNeededAsync(pipeline, targetConfig, rule, createdId, ct);
                }, ct);
            }

            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Success,
                rule.Target.Page, createdId, null, null, traceId, isRetry, ct);
        }
        catch (Exception ex) when (ex is ValidationException or BizException)
        {
            var errMsg = ExtractErrorMessage(ex);

            if (!string.Equals(rule.OnIncomplete, "draftWithTask", StringComparison.OrdinalIgnoreCase))
            {
                return await UpsertPushLogAsync(
                    existingPushLog, tenantId, payload, LcPushLogStatus.Failed,
                    rule.Target.Page, null, null, errMsg, traceId, isRetry, ct);
            }

            // 6. 降级为草稿单 + 派发 SysTask（不回滚来源单）
            long draftId = 0;
            string? draftDocNo = null;
            var draftState = new TransitionRuntimeExecutionState
            {
                Depth = payload.Depth + 1,
                AllowIncompleteDraft = true,
                ActorUserId = actorUserId,
                ActorTenantId = tenantId,
                ActorAccount = actorAccount,
                SkipPermissionCheck = true
            };

            using (TransitionRuntimeExecutionScope.Push(draftState))
            {
                await dbLockManager.ExecuteImmediateAsync(db, async () =>
                {
                    var draftRes = await pipeline.ExecuteCreateAsync(
                        rule.Target.Page,
                        createBodyJson,
                        new RuntimeCreateOptions
                        {
                            ActionName = "自动推单草稿",
                            UseExistingTransaction = true,
                            SkipPermissionCheck = true,
                            SourceLink = sourceLink
                        },
                        LoadRecordAfterCommandInternalAsync,
                        ct);

                    draftId = draftRes.RecordId ?? 0;
                    draftDocNo = draftRes.DocNo;
                }, ct);
            }

            var (assigneeType, assigneeId) = ResolveTaskAssignee(rule, actorUserId);
            var task = await taskService.CreateAsync(new TaskCreateRequest
            {
                Type = "lc_transition_draft",
                Title = $"请补全自动推单草稿：{rule.Name}（{draftDocNo ?? draftId.ToString(CultureInfo.InvariantCulture)}）",
                Content = $"自动推单规则「{rule.Name}」因校验未通过已降级保存为草稿，请补全必填字段并审核。原因：{errMsg}",
                LinkPage = rule.Target.Page,
                LinkId = draftId,
                AssigneeType = assigneeType,
                AssigneeId = assigneeId,
                SourceType = "lc_transition",
                SourceId = payload.SourceId,
                ReporterId = actorUserId,
                RequireReporterConfirm = false
            }, ct);

            return await UpsertPushLogAsync(
                existingPushLog, tenantId, payload, LcPushLogStatus.Draft,
                rule.Target.Page, draftId, task.Id, errMsg, traceId, isRetry, ct);
        }
    }

    private async Task AdvanceTargetStatusIfNeededAsync(
        LowCodeCommandPipeline pipeline,
        PageConfig targetConfig,
        TransitionRuleConfig rule,
        long targetId,
        CancellationToken ct)
    {
        if (!LowCodeTableSchemaHelper.IsAuditEnabled(targetConfig))
            return;

        if (string.Equals(rule.TargetStatus, "confirmed", StringComparison.OrdinalIgnoreCase))
        {
            await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 1 }, ct);
        }
        else if (string.Equals(rule.TargetStatus, "audited", StringComparison.OrdinalIgnoreCase))
        {
            await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 1 }, ct);
            await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 2 }, ct);
        }
    }

    private async Task<LcPushLog?> FindExistingPushLogAsync(
        long tenantId,
        AutoPushOutboxPayload payload,
        CancellationToken ct)
    {
        return await db.Queryable<LcPushLog>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted
                     && l.RuleCode == payload.RuleCode
                     && l.SourceId == payload.SourceId
                     && l.Event == payload.Event)
            .WhereIF(payload.SourceLineId.HasValue, l => l.SourceLineId == payload.SourceLineId!.Value)
            .WhereIF(!payload.SourceLineId.HasValue, l => l.SourceLineId == null)
            .FirstAsync(ct);
    }

    private async Task<LcPushLog> UpsertPushLogAsync(
        LcPushLog? existing,
        long tenantId,
        AutoPushOutboxPayload payload,
        string status,
        string targetPage,
        long? targetId,
        long? taskId,
        string? error,
        string? traceId,
        bool isRetry,
        CancellationToken ct)
    {
        if (existing is not null)
        {
            existing.Status = status;
            existing.TargetPage = string.IsNullOrWhiteSpace(targetPage) ? existing.TargetPage : targetPage;
            existing.TargetId = targetId ?? existing.TargetId;
            existing.TaskId = taskId ?? existing.TaskId;
            existing.Error = error;
            existing.TraceId = traceId;
            existing.Depth = payload.Depth;
            if (isRetry)
            {
                existing.Attempts += 1;
            }
            await db.Updateable(existing).UpdateColumns(l => new
            {
                l.Status,
                l.TargetPage,
                l.TargetId,
                l.TaskId,
                l.Error,
                l.TraceId,
                l.Depth,
                l.Attempts,
                l.UpdatedAt
            }).ExecuteCommandAsync(ct);
            return existing;
        }

        var entity = new LcPushLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RuleCode = payload.RuleCode,
            SourcePage = payload.SourcePage,
            SourceId = payload.SourceId,
            SourceLineId = payload.SourceLineId,
            Event = payload.Event,
            Depth = payload.Depth,
            Status = status,
            TargetPage = targetPage,
            TargetId = targetId,
            TaskId = taskId,
            Error = error,
            TraceId = traceId,
            Attempts = 1
        };

        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return entity;
    }

    private async Task RecordSysExLogAsync(
        long tenantId,
        string? traceId,
        string exceptionType,
        string message,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await db.Insertable(new SysExLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            ExceptionType = exceptionType,
            Message = LogSanitizer.Truncate(message, 2000) ?? message,
            Method = "OUTBOX",
            Url = OutboxType,
            TraceId = traceId,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync(ct);
    }

    private async Task<(long UserId, string Account)> ResolveActorAsync(
        long tenantId,
        IReadOnlyDictionary<string, object?> rawSrcHeader,
        CancellationToken ct)
    {
        if (currentUser.IsAuthenticated && currentUser.UserId is > 0)
        {
            return (currentUser.UserId.Value, currentUser.Account ?? "system");
        }

        long? candidateId = null;
        if (rawSrcHeader.TryGetValue("created_by", out var cb) && cb is not null and not DBNull)
        {
            var id = Convert.ToInt64(cb, CultureInfo.InvariantCulture);
            if (id > 0) candidateId = id;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            SysUser? user = null;
            if (candidateId.HasValue)
            {
                user = await db.Queryable<SysUser>()
                    .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Id == candidateId.Value)
                    .FirstAsync(ct);
            }

            user ??= await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
                .OrderBy(u => u.Id)
                .FirstAsync(ct);

            if (user is not null)
            {
                return (user.Id, user.Account);
            }
        }

        return (candidateId ?? 1L, "system");
    }

    private static (string AssigneeType, long AssigneeId) ResolveTaskAssignee(TransitionRuleConfig rule, long fallbackUserId)
    {
        if (rule.TaskAssigneeUserId is > 0)
            return (TaskAssigneeTypes.User, rule.TaskAssigneeUserId.Value);
        if (rule.TaskAssigneeRoleId is > 0)
            return (TaskAssigneeTypes.Role, rule.TaskAssigneeRoleId.Value);
        return (TaskAssigneeTypes.User, fallbackUserId > 0 ? fallbackUserId : 1L);
    }

    private async Task<Dictionary<string, List<Dictionary<string, object?>>>> LoadAllTypedDetailsAsync(
        PageConfig config,
        long headerId,
        long tenantId)
    {
        var dict = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var detail in config.Details ?? [])
        {
            var rawRows = await TransitionMetadataHelper.LoadRawDetailsAsync(
                db, config, detail.Code, headerId, tenantId, systemSourceRegistry);
            var list = new List<Dictionary<string, object?>>(rawRows.Count);
            foreach (var rawRow in rawRows)
            {
                list.Add(TransitionMetadataHelper.ReadTypedDetailValues(config, detail.Code, rawRow, systemSourceRegistry));
            }
            dict[detail.Code] = list;
        }
        return dict;
    }

    private async Task<Dictionary<string, object?>> LoadRecordAfterCommandInternalAsync(string pageCode, long id)
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var loaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, pageCode, CancellationToken.None);
        if (loaded is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var rawHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, loaded.Value.Config, id, tenantId, systemSourceRegistry);
        if (rawHeader is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var typed = TransitionMetadataHelper.ReadTypedHeaderValues(loaded.Value.Config, rawHeader, systemSourceRegistry);
        typed["id"] = id.ToString(CultureInfo.InvariantCulture);
        return typed;
    }

    private static string ExtractErrorMessage(Exception ex) => ex switch
    {
        ValidationException vex => string.Join("；", vex.Errors.Select(e => e.ErrorMessage).Distinct()),
        _ => ex.Message
    };
}
