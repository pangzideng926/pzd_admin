using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Purchase.Gates;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 低代码命令管线第 10 步单据流转副作用处理器（Spec §7.12 / §7.13）：
/// 同一事务内完成来源锁定、余量/上限/池/超额控制、关联占用、防重复回写、追加冲回、上游保护、进度计算与自动推单入队。
/// </summary>
public sealed class TransitionSideEffectHandler(
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    IPermissionProvider permissionProvider,
    ITransitionQuantityEngine quantityEngine,
    ILowCodeRuleEngine ruleEngine,
    IRuleReferenceLoader referenceLoader,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ICommandSideEffectHandler
{
    public async Task ExecuteAsync(CommandPipelineContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var db = ctx.Db;
        var now = DateTime.UtcNow;

        if (string.Equals(ctx.CommandType, "create", StringComparison.OrdinalIgnoreCase))
        {
            await HandleCreateAsync(ctx, db, now, ct);
            return;
        }

        if (string.Equals(ctx.CommandType, "update", StringComparison.OrdinalIgnoreCase))
        {
            await HandleUpdateAsync(ctx, db, now, ct);
            return;
        }

        if (string.Equals(ctx.CommandType, "delete", StringComparison.OrdinalIgnoreCase))
        {
            await HandleDeleteAsync(ctx, db, now, ct);
            return;
        }

        var handler = ctx.ActionConfig?.Handler ?? string.Empty;
        if (string.Equals(handler, "builtin.revokeLine", StringComparison.Ordinal))
        {
            await HandleRevokeLineAsync(ctx, db, now, ct);
            return;
        }

        if (ctx.ToStatus.HasValue && ctx.FromStatus.HasValue)
        {
            await HandleStatusTransitionAsync(ctx, db, now, ct);
        }
    }

    private async Task HandleCreateAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var state = TransitionRuntimeExecutionScope.Current;
        var forceNoSource = state?.ForceNoSource;

        if (ctx.SourceLink is { FromId: > 0 } sl && !string.IsNullOrWhiteSpace(sl.FromPage))
        {
            if (!string.Equals(sl.Action, "split", StringComparison.OrdinalIgnoreCase))
            {
                await ValidateAndApplyCreateLinksAsync(ctx, db, sl, now, ct);
            }
        }
        else if (forceNoSource == true || await HasSourceRequiredRuleAsync(db, ctx.PageCode, ct))
        {
            await MarkHeaderNoSourceAsync(db, ctx.PageCode, ctx.Config, ctx.RecordId, ctx.TenantId, isNoSource: true);
            ctx.HeaderValues["no_source"] = true;
        }

        // 若保存即审核（autoAudit），同步执行 confirmed + audited 回写与自动推单入队
        if (ctx.ToStatus == DocStatus.Audited)
        {
            await HandleStatusForwardAsync(
                ctx,
                db,
                ["confirmed", "audited"],
                now,
                ct);
        }
    }

    private async Task ValidateAndApplyCreateLinksAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        SourceLinkInput sl,
        DateTime now,
        CancellationToken ct)
    {
        var rule = await ResolveCreateRuleAsync(db, sl.FromPage, ctx.PageCode, sl.RuleCode, ct);
        if (rule is null)
        {
            // 若调用方显式指定了不存在或未启用的流转规则编码，抛出 422；否则视为普通 openPage 关联
            if (!string.IsNullOrWhiteSpace(sl.RuleCode))
            {
                throw new BizException($"流转规则 '{sl.RuleCode}' 不存在或未启用", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            return;
        }

        var insertedLinks = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == ctx.TenantId && !l.IsDeleted && l.IsActive
                     && l.ToPage == ctx.PageCode && l.ToId == ctx.RecordId)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        if (insertedLinks.Count == 0)
            return;

        // 补齐空 ruleCode
        foreach (var link in insertedLinks.Where(l => string.IsNullOrWhiteSpace(l.RuleCode)))
        {
            link.RuleCode = rule.Code;
            await db.Updateable<LcDocLink>()
                .SetColumns(l => l.RuleCode == rule.Code)
                .Where(l => l.Id == link.Id)
                .ExecuteCommandAsync(ct);
        }

        await ValidateLinksAndApplyWritebacksOnSavedAsync(ctx, db, rule, insertedLinks, now, ct);
    }

    private async Task HandleUpdateAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existingLinks = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == ctx.TenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                     && l.ToPage == ctx.PageCode && l.ToId == ctx.RecordId)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        if (existingLinks.Count == 0)
            return;

        var firstRuleCode = existingLinks.Select(l => l.RuleCode).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
        if (string.IsNullOrWhiteSpace(firstRuleCode))
            return;

        var rule = await LoadRuleByCodeAsync(db, firstRuleCode, ct);
        if (rule is null)
            return;

        var detailRows = await TransitionMetadataHelper.LoadRawDetailsAsync(
            db, ctx.Config, rule.Target.Detail, ctx.RecordId, ctx.TenantId, systemSourceRegistry);
        var targetFields = TransitionMetadataHelper.GetEndpointFields(ctx.Config, rule.Target.Detail);
        var rowById = detailRows.ToDictionary(r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture));

        var remainingActiveLinks = new List<LcDocLink>();
        var removedLineIds = new List<long>();

        foreach (var link in existingLinks)
        {
            if (link.ToLineId.HasValue && !rowById.ContainsKey(link.ToLineId.Value))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => l.IsActive == false)
                    .Where(l => l.Id == link.Id)
                    .ExecuteCommandAsync(ct);
                removedLineIds.Add(link.ToLineId.Value);
                continue;
            }

            if (link.ToLineId.HasValue && rowById.TryGetValue(link.ToLineId.Value, out var rawLine))
            {
                var typedLine = TransitionMetadataHelper.ReadTypedDetailValues(
                    ctx.Config, rule.Target.Detail, rawLine, systemSourceRegistry);
                var newQty = TransitionMetadataHelper.ReadSlotOrFieldDecimal(typedLine, targetFields, rule.Target.Slot);
                if (newQty != link.Qty)
                {
                    link.Qty = newQty;
                    await db.Updateable<LcDocLink>()
                        .SetColumns(l => l.Qty == newQty)
                        .Where(l => l.Id == link.Id)
                        .ExecuteCommandAsync(ct);
                }
            }

            remainingActiveLinks.Add(link);
        }

        // 若删除了明细行，先冲回该行已执行的 saved 回写
        var touchedSources = new HashSet<(string Page, long Id)>();
        foreach (var removedLineId in removedLineIds)
        {
            var reversed = await ReverseWritebacksAsync(
                db, ctx.PageCode, ctx.RecordId, removedLineId, ["saved", "confirmed", "audited"],
                ctx.TenantId, ctx.UserId, ctx.OperatorAccount, ctx.PendingDiffLogs, now, ct);
            foreach (var item in reversed)
            {
                touchedSources.Add(item);
            }
        }

        if (remainingActiveLinks.Count > 0)
        {
            await ValidateLinksAndApplyWritebacksOnSavedAsync(ctx, db, rule, remainingActiveLinks, now, ct);
        }

        await RecalculateUpstreamProgressAsync(db, touchedSources, ctx.TenantId, ctx.UserId, allowAutoClose: false, allowAutoReopen: true, ct);
    }

    private async Task ValidateLinksAndApplyWritebacksOnSavedAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        TransitionRuleConfig rule,
        List<LcDocLink> links,
        DateTime now,
        CancellationToken ct)
    {
        var state = TransitionRuntimeExecutionScope.Current;
        var overrideReason = state?.OverrideReason ?? ctx.Reason;
        var isUpdate = string.Equals(ctx.CommandType, "update", StringComparison.OrdinalIgnoreCase);

        // 1. 按 (FromPage + detail, FromLineId) 确定性升序加锁
        var lockGroups = links
            .Select(l => (
                FromPage: l.FromPage,
                Detail: ResolveSourceDetailForPage(rule, l.FromPage),
                FromId: l.FromId,
                FromLineId: l.FromLineId))
            .Distinct()
            .OrderBy(x => x.FromPage, StringComparer.Ordinal)
            .ThenBy(x => x.Detail, StringComparer.Ordinal)
            .ThenBy(x => x.FromLineId ?? x.FromId)
            .ThenBy(x => x.FromId)
            .ToList();

        var sourcePageCache = new Dictionary<string, PageConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in lockGroups.GroupBy(x => (x.FromPage, x.Detail)))
        {
            var loadedSrc = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, grp.Key.FromPage, ct)
                ?? throw new BizException($"来源页面 '{grp.Key.FromPage}' 不存在或尚未发布", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            sourcePageCache[grp.Key.FromPage] = loadedSrc.Config;

            var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(loadedSrc.Config.Basic.Code, loadedSrc.Config, systemSourceRegistry);
            await dbLockManager.LockRowsAsync(db, hdrSchema.PhysicalTable, grp.Select(x => x.FromId), ct);

            if (!string.Equals(grp.Key.Detail, "header", StringComparison.OrdinalIgnoreCase))
            {
                var lineIds = grp.Where(x => x.FromLineId.HasValue).Select(x => x.FromLineId!.Value).ToList();
                if (lineIds.Count > 0)
                {
                    var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(loadedSrc.Config.Basic.Code, grp.Key.Detail, loadedSrc.Config, systemSourceRegistry);
                    await dbLockManager.LockRowsAsync(db, dSchema.PhysicalTable, lineIds, ct);
                }
            }
        }

        var poolRuleCodes = await ResolvePoolRuleCodesAsync(db, rule, ct);
        var hasOverridePermission = await HasPermissionAsync(ctx.UserId, ctx.TenantId, $"lc:{ctx.PageCode}:action:override", ct);
        var usedOverride = false;
        string? appliedOverrideReason = null;

        // 2. 按 (FromPage, FromId, FromLineId) 分组校验状态、maxTimes、supersede 与剩余数量/超额策略
        var groupedBySource = links
            .GroupBy(l => (l.FromPage, l.FromId, l.FromLineId))
            .OrderBy(g => g.Key.FromPage, StringComparer.Ordinal)
            .ThenBy(g => g.Key.FromLineId ?? g.Key.FromId)
            .ThenBy(g => g.Key.FromId);

        var touchedUpstreamForReversal = new HashSet<(string Page, long Id)>();

        foreach (var group in groupedBySource)
        {
            var (fromPage, fromId, fromLineId) = group.Key;
            var srcConfig = sourcePageCache[fromPage];
            var srcDetail = ResolveSourceDetailForPage(rule, fromPage);

            var rawSrcHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, srcConfig, fromId, ctx.TenantId, systemSourceRegistry)
                ?? throw new BizException($"来源单据 {fromPage}#{fromId} 不存在或已删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

            var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(srcConfig.Basic.Code, srcConfig, systemSourceRegistry);
            if (LowCodeTableSchemaHelper.HasDocStatusColumn(srcConfig, hdrSchema.SystemSource))
            {
                var docStatus = rawSrcHeader.TryGetValue("doc_status", out var ds) && ds is not null and not DBNull
                    ? Convert.ToInt32(ds, CultureInfo.InvariantCulture)
                    : 0;

                if (string.Equals(rule.RequireSourceStatus, "audited", StringComparison.OrdinalIgnoreCase))
                {
                    if (docStatus != (int)DocStatus.Audited)
                    {
                        throw new BizException("来源单据尚未终审，不允许流转", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                    }
                }
                else
                {
                    if (docStatus < (int)DocStatus.Confirmed || docStatus == (int)DocStatus.Closed)
                    {
                        throw new BizException(
                            docStatus == (int)DocStatus.Closed ? "来源单据已关闭，不允许流转" : "来源单据尚未确认，不允许流转",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }
                }
            }

            // 校验 maxTimes（按目标单据维度统计有效+已替代的历史触发次数）
            if (!isUpdate && rule.MaxTimes is > 0)
            {
                var priorLinks = await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == ctx.TenantId && !l.IsDeleted
                             && (l.IsActive || l.IsSuperseded)
                             && l.FromPage == fromPage && l.FromId == fromId
                             && l.RuleCode == rule.Code
                             && !(l.ToPage == ctx.PageCode && l.ToId == ctx.RecordId))
                    .WhereIF(fromLineId.HasValue, l => l.FromLineId == fromLineId!.Value)
                    .WhereIF(!fromLineId.HasValue, l => l.FromLineId == null)
                    .ToListAsync(ct);

                var distinctPriorTargets = priorLinks
                    .Select(l => (l.ToPage.ToLowerInvariant(), l.ToId))
                    .Distinct()
                    .Count();

                if (distinctPriorTargets >= rule.MaxTimes.Value)
                {
                    throw new BizException(
                        $"来源行触发规则「{rule.Name}」已达到最大次数上限 {rule.MaxTimes.Value} 次",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }
            }

            // 处理 supersede（替代同一规则同一来源行之前生成的旧目标单）
            if (!isUpdate && rule.Supersede)
            {
                var priorActiveLinks = await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == ctx.TenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                             && l.FromPage == fromPage && l.FromId == fromId
                             && l.RuleCode == rule.Code
                             && !(l.ToPage == ctx.PageCode && l.ToId == ctx.RecordId))
                    .WhereIF(fromLineId.HasValue, l => l.FromLineId == fromLineId!.Value)
                    .WhereIF(!fromLineId.HasValue, l => l.FromLineId == null)
                    .ToListAsync(ct);

                if (priorActiveLinks.Count > 0)
                {
                    var oldLinkIds = priorActiveLinks.Select(l => l.Id).ToList();
                    await db.Updateable<LcDocLink>()
                        .SetColumns(l => l.IsSuperseded == true)
                        .SetColumns(l => l.IsActive == false)
                        .SetColumns(l => l.SupersededById == ctx.RecordId)
                        .Where(l => oldLinkIds.Contains(l.Id))
                        .ExecuteCommandAsync(ct);

                    foreach (var oldTarget in priorActiveLinks.Select(l => (l.ToPage, l.ToId, l.ToLineId)).Distinct())
                    {
                        var reversed = await ReverseWritebacksAsync(
                            db, oldTarget.ToPage, oldTarget.ToId, oldTarget.ToLineId,
                            ["saved", "confirmed", "audited"],
                            ctx.TenantId, ctx.UserId, ctx.OperatorAccount, ctx.PendingDiffLogs, now, ct,
                            ruleCodeFilter: rule.Code);
                        foreach (var t in reversed)
                            touchedUpstreamForReversal.Add(t);
                    }
                }
            }

            // 加载来源行数据并计算真实可用余量（排除本次目标单自身的新增 link）
            Dictionary<string, object?> sourceRowDict;
            int rowNo = 1;
            var sourceFields = TransitionMetadataHelper.GetEndpointFields(srcConfig, srcDetail);

            if (string.Equals(srcDetail, "header", StringComparison.OrdinalIgnoreCase))
            {
                sourceRowDict = TransitionMetadataHelper.ReadTypedHeaderValues(srcConfig, rawSrcHeader, systemSourceRegistry);
            }
            else
            {
                var allSrcLines = await TransitionMetadataHelper.LoadRawDetailsAsync(
                    db, srcConfig, srcDetail, fromId, ctx.TenantId, systemSourceRegistry);
                var rawLineIdx = fromLineId.HasValue
                    ? allSrcLines.FindIndex(r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture) == fromLineId.Value)
                    : 0;
                if (rawLineIdx < 0)
                {
                    throw new BizException($"来源明细行 {fromPage}#{fromLineId} 不存在或已删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

                rowNo = rawLineIdx + 1;
                sourceRowDict = TransitionMetadataHelper.ReadTypedDetailValues(
                    srcConfig, srcDetail, allSrcLines[rawLineIdx], systemSourceRegistry);
            }

            var effective = await quantityEngine.ComputeSourceLineRemainingExcludingTargetAsync(
                rule,
                fromPage,
                fromId,
                fromLineId,
                sourceRowDict,
                sourceFields,
                excludeTargetPage: ctx.PageCode,
                excludeTargetId: ctx.RecordId,
                ct);

            if (fromLineId is > 0
                && string.Equals(fromPage, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(ctx.PageCode, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ctx.PageCode, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ctx.PageCode, PurchaseDocTypes.Receipt, StringComparison.OrdinalIgnoreCase)))
            {
                var customRemaining = await PurchaseGateHelper.ComputeTransitionPullRemainingAsync(
                    db,
                    ctx.TenantId,
                    fromPage,
                    ctx.PageCode,
                    fromLineId.Value,
                    ct,
                    excludeTargetPage: ctx.PageCode,
                    excludeTargetId: ctx.RecordId);
                if (customRemaining.HasValue)
                {
                    var remaining = Math.Max(0m, customRemaining.Value);
                    var effectiveRemaining = effective.LimitValues.Count > 0
                        ? Math.Max(0m, Math.Min(remaining, effective.LimitValues.Min()))
                        : remaining;
                    effective = new EffectiveRemainingResult(
                        effective.SourceCalculation with { Remaining = remaining },
                        effective.LimitValues,
                        effectiveRemaining);
                }
            }

            var requestedQty = group.Sum(l => l.Qty);
            string? occupiedMsg = null;
            if (requestedQty > effective.EffectiveRemaining)
            {
                occupiedMsg = await BuildOccupiedMessageExcludingTargetAsync(
                    db, fromPage, fromId, fromLineId, rowNo, effective.EffectiveRemaining,
                    poolRuleCodes, ctx.PageCode, ctx.RecordId, ct);
            }

            var eval = TransitionQuantityEngine.EvaluateOverLimit(
                rule,
                requestedQty,
                effective.EffectiveRemaining,
                ctx.ParamSnapshot,
                paramContext: null,
                hasOverridePermission: hasOverridePermission,
                overrideReason: overrideReason,
                occupiedDetailMessage: occupiedMsg);

            eval.EnsureAllowed();

            if (eval.UsedOverride)
            {
                usedOverride = true;
                appliedOverrideReason = eval.OverrideReason;
            }
        }

        if (usedOverride && !string.IsNullOrWhiteSpace(appliedOverrideReason))
        {
            await db.Insertable(new LcOpinion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = ctx.TenantId,
                PageCode = ctx.PageCode,
                RecordId = ctx.RecordId,
                Action = "Override",
                Opinion = appliedOverrideReason,
                OperatorId = ctx.UserId,
                At = now
            }).ExecuteCommandAsync(ct);

            state?.PendingOpLogs.Add(new OpLogEntry
            {
                Module = $"低代码/{ctx.PageCode}",
                Action = $"超额流转放行:{rule.Code}({appliedOverrideReason})",
                OperatorId = ctx.UserId,
                OperatorAccount = ctx.OperatorAccount,
                TenantId = ctx.TenantId,
                CreatedAt = now
            });
        }

        // 若有因 supersede 产生的冲回，重算上游进度
        if (touchedUpstreamForReversal.Count > 0)
        {
            await RecalculateUpstreamProgressAsync(db, touchedUpstreamForReversal, ctx.TenantId, ctx.UserId, allowAutoClose: false, allowAutoReopen: true, ct);
        }

        // 3. 若配置了 on == "saved" 的回写，立即同事务执行
        await ExecuteWritebacksForLinksAsync(ctx, db, rule, links, ["saved"], now, ct);
    }

    private async Task HandleStatusTransitionAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var from = ctx.FromStatus!.Value;
        var to = ctx.ToStatus!.Value;
        var handler = ctx.ActionConfig?.Handler ?? string.Empty;

        // 1. 退回 / 反审核 / 驳回：上游保护 + 追加反向回写冲回
        if (handler is "builtin.flow.unconfirm" or "builtin.flow.unaudit" or "builtin.flow.reject"
            || to < from)
        {
            var actionText = handler switch
            {
                "builtin.flow.unconfirm" => "取消确认",
                "builtin.flow.unaudit" => "反审核",
                "builtin.flow.reject" => "驳回",
                _ => "退回"
            };
            await EnsureNoActiveDownstreamLinksAsync(db, ctx.PageCode, ctx.RecordId, ctx.TenantId, actionText, ct);

            var stagesToReverse = from == DocStatus.Audited && to == DocStatus.Confirmed
                ? new[] { "audited" }
                : from == DocStatus.Audited && to == DocStatus.Draft
                    ? new[] { "confirmed", "audited" }
                    : new[] { "confirmed", "audited" };

            var touchedUpstream = await ReverseWritebacksAsync(
                db, ctx.PageCode, ctx.RecordId, targetLineId: null, stagesToReverse,
                ctx.TenantId, ctx.UserId, ctx.OperatorAccount, ctx.PendingDiffLogs, now, ct);

            await RecalculateUpstreamProgressAsync(db, touchedUpstream, ctx.TenantId, ctx.UserId, allowAutoClose: false, allowAutoReopen: true, ct);
            return;
        }

        // 2. 正向流转（Confirm / Audit）
        if (to is DocStatus.Confirmed or DocStatus.Audited && to > from)
        {
            var stages = (from, to) switch
            {
                (DocStatus.Draft, DocStatus.Confirmed) => new[] { "confirmed" },
                (DocStatus.Confirmed, DocStatus.Audited) => new[] { "audited" },
                (DocStatus.Draft, DocStatus.Audited) => new[] { "confirmed", "audited" },
                _ => Array.Empty<string>()
            };

            if (stages.Length > 0)
            {
                await HandleStatusForwardAsync(ctx, db, stages, now, ct);
            }
        }
    }

    private async Task HandleStatusForwardAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        IReadOnlyList<string> reachedStages,
        DateTime now,
        CancellationToken ct)
    {
        // 无源单终审权限校验
        if (reachedStages.Contains("audited", StringComparer.OrdinalIgnoreCase))
        {
            var isNoSource = await CheckRecordIsNoSourceAsync(db, ctx.PageCode, ctx.Config, ctx.RecordId, ctx.TenantId, ctx.HeaderValues);
            if (isNoSource)
            {
                var allowed = await HasPermissionAsync(ctx.UserId, ctx.TenantId, $"lc:{ctx.PageCode}:action:audit_no_source", ct);
                if (!allowed)
                {
                    throw new BizException(
                        $"无源单据终审需要独立权限 lc:{ctx.PageCode}:action:audit_no_source",
                        StatusCodes.Status403Forbidden,
                        StatusCodes.Status403Forbidden);
                }
            }
        }

        // 1. 查询本单据关联的有效上游连接并执行回写
        var activeLinks = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == ctx.TenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                     && l.ToPage == ctx.PageCode && l.ToId == ctx.RecordId)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        foreach (var ruleGroup in activeLinks.Where(l => !string.IsNullOrWhiteSpace(l.RuleCode)).GroupBy(l => l.RuleCode!, StringComparer.OrdinalIgnoreCase))
        {
            var rule = await LoadRuleByCodeAsync(db, ruleGroup.Key, ct);
            if (rule is null)
                continue;

            await ExecuteWritebacksForLinksAsync(ctx, db, rule, ruleGroup.ToList(), reachedStages, now, ct);
        }

        // 2. 自动推单（autoPush）：写入 PendingOutboxMessages 交第 12 步同事务入库
        await EnqueueAutoPushMessagesAsync(ctx, db, reachedStages, ct);
    }

    private async Task HandleDeleteAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var touchedUpstream = new HashSet<(string Page, long Id)>();
        foreach (var recId in ctx.Ids)
        {
            await EnsureNoActiveDownstreamLinksAsync(db, ctx.PageCode, recId, ctx.TenantId, "删除", ct);

            await db.Updateable<LcDocLink>()
                .SetColumns(l => l.IsActive == false)
                .Where(l => l.TenantId == ctx.TenantId && l.ToPage == ctx.PageCode && l.ToId == recId && l.IsActive)
                .ExecuteCommandAsync(ct);

            var reversed = await ReverseWritebacksAsync(
                db, ctx.PageCode, recId, targetLineId: null, ["saved", "confirmed", "audited"],
                ctx.TenantId, ctx.UserId, ctx.OperatorAccount, ctx.PendingDiffLogs, now, ct);
            foreach (var item in reversed)
                touchedUpstream.Add(item);
        }

        await RecalculateUpstreamProgressAsync(db, touchedUpstream, ctx.TenantId, ctx.UserId, allowAutoClose: false, allowAutoReopen: true, ct);
    }

    private async Task HandleRevokeLineAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var lineId = ctx.LineId ?? 0;
        if (lineId <= 0 && ctx.Payload is not null && ctx.Payload.TryGetValue("lineId", out var lidEl))
        {
            if (lidEl.ValueKind == JsonValueKind.Number && lidEl.TryGetInt64(out var lNum)) lineId = lNum;
            else if (lidEl.ValueKind == JsonValueKind.String && long.TryParse(lidEl.GetString(), out var lStr)) lineId = lStr;
        }

        if (lineId <= 0)
            return;

        // 撤销目标单据明细行时，冲回该行对应全部有效回写，并重算/重开上游单据
        var touchedUpstream = await ReverseWritebacksAsync(
            db, ctx.PageCode, ctx.RecordId, targetLineId: lineId, ["saved", "confirmed", "audited"],
            ctx.TenantId, ctx.UserId, ctx.OperatorAccount, ctx.PendingDiffLogs, now, ct);

        await RecalculateUpstreamProgressAsync(db, touchedUpstream, ctx.TenantId, ctx.UserId, allowAutoClose: false, allowAutoReopen: true, ct);
    }

    private async Task ExecuteWritebacksForLinksAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        TransitionRuleConfig rule,
        IReadOnlyList<LcDocLink> links,
        IReadOnlyList<string> reachedStages,
        DateTime now,
        CancellationToken ct)
    {
        var matchingWritebacks = (rule.Writebacks ?? [])
            .Where(wb => reachedStages.Contains(wb.On?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (matchingWritebacks.Count == 0)
            return;

        var touchedUpstream = new HashSet<(string Page, long Id)>();
        var targetFields = TransitionMetadataHelper.GetEndpointFields(ctx.Config, rule.Target.Detail);
        var commandId = Guid.NewGuid().ToString("N");

        // 加载目标明细行以提取 wb.From 值
        Dictionary<long, Dictionary<string, object?>> targetDetailRowsById = new();
        if (!string.Equals(rule.Target.Detail, "header", StringComparison.OrdinalIgnoreCase))
        {
            var rawTargetRows = await TransitionMetadataHelper.LoadRawDetailsAsync(
                db, ctx.Config, rule.Target.Detail, ctx.RecordId, ctx.TenantId, systemSourceRegistry);
            foreach (var r in rawTargetRows)
            {
                var rId = Convert.ToInt64(r["id"], CultureInfo.InvariantCulture);
                targetDetailRowsById[rId] = TransitionMetadataHelper.ReadTypedDetailValues(
                    ctx.Config, rule.Target.Detail, r, systemSourceRegistry);
            }
        }

        foreach (var link in links)
        {
            IReadOnlyDictionary<string, object?> targetRowDict = link.ToLineId.HasValue && targetDetailRowsById.TryGetValue(link.ToLineId.Value, out var tRow)
                ? tRow
                : new Dictionary<string, object?>(ctx.HeaderValues, StringComparer.Ordinal);
            var headerReadOnly = new Dictionary<string, object?>(ctx.HeaderValues, StringComparer.Ordinal);

            foreach (var wb in matchingWritebacks)
            {
                var rawValObj = TransitionMetadataHelper.ReadSlotOrFieldValue(targetRowDict, targetFields, wb.From);
                rawValObj ??= TransitionMetadataHelper.ReadSlotOrFieldValue(headerReadOnly, ctx.Config.Header?.Fields, wb.From);

                var deltaQty = TransitionMetadataHelper.ToDecimalOrZero(rawValObj);
                if (deltaQty == 0m && link.Qty > 0m && string.Equals(wb.From, rule.Target.Slot, StringComparison.OrdinalIgnoreCase))
                {
                    deltaQty = link.Qty;
                }

                // 解析需要回写的上游行列表（source 或 origin:{page}）
                var targets = await ResolveWritebackTargetsAsync(db, wb, link, ctx.TenantId, ct);
                if (targets.Count == 0)
                    continue;

                var wbPageLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, wb.Page, ct);
                if (wbPageLoaded is null)
                    continue;

                var wbConfig = wbPageLoaded.Value.Config;
                var wbFields = TransitionMetadataHelper.GetEndpointFields(wbConfig, wb.Detail);
                var wbFieldCfg = wbFields.FirstOrDefault(f => string.Equals(f.Code, wb.Field, StringComparison.OrdinalIgnoreCase));
                if (wbFieldCfg is null)
                    continue;

                foreach (var (wbRecordId, wbLineId) in targets)
                {
                    // 防重复累计：检查是否存在未冲回的正向记录
                    var existingPositive = await db.Queryable<LcWritebackLog>()
                        .Where(w => w.TenantId == ctx.TenantId && !w.IsDeleted && !w.IsReversal
                                 && w.RuleCode == rule.Code
                                 && w.TargetPage == ctx.PageCode && w.TargetId == ctx.RecordId
                                 && w.WritebackPage == wb.Page && w.WritebackDetail == wb.Detail
                                 && w.WritebackRecordId == wbRecordId
                                 && w.WritebackField == wb.Field
                                 && w.TriggeredOn == wb.On)
                        .WhereIF(link.ToLineId.HasValue, w => w.TargetLineId == link.ToLineId!.Value)
                        .WhereIF(!link.ToLineId.HasValue, w => w.TargetLineId == null)
                        .WhereIF(wbLineId.HasValue, w => w.WritebackLineId == wbLineId!.Value)
                        .WhereIF(!wbLineId.HasValue, w => w.WritebackLineId == null)
                        .ToListAsync(ct);

                    var hasUnreversed = false;
                    if (existingPositive.Count > 0)
                    {
                        var posIds = existingPositive.Select(p => p.Id).ToList();
                        var reversedIds = (await db.Queryable<LcWritebackLog>()
                            .Where(w => w.TenantId == ctx.TenantId && !w.IsDeleted && w.IsReversal
                                     && w.ReversalOfId != null && posIds.Contains(w.ReversalOfId.Value))
                            .Select(w => w.ReversalOfId!.Value)
                            .ToListAsync(ct)).ToHashSet();

                        hasUnreversed = existingPositive.Any(p => !reversedIds.Contains(p.Id));
                    }

                    if (hasUnreversed)
                        continue;

                    var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(wbConfig.Basic.Code, wbConfig, systemSourceRegistry);
                    await dbLockManager.LockRowsAsync(db, hdrSchema.PhysicalTable, [wbRecordId], ct);

                    var isHeaderWb = string.Equals(wb.Detail, "header", StringComparison.OrdinalIgnoreCase);
                    var rawWbRow = isHeaderWb
                        ? await TransitionMetadataHelper.LoadRawHeaderAsync(db, wbConfig, wbRecordId, ctx.TenantId, systemSourceRegistry)
                        : wbLineId.HasValue
                            ? await TransitionMetadataHelper.LoadRawDetailRowAsync(db, wbConfig, wb.Detail, wbLineId.Value, ctx.TenantId, systemSourceRegistry)
                            : null;

                    if (rawWbRow is null)
                        continue;

                    string physTable;
                    string physCol;
                    long rowPk;
                    if (isHeaderWb)
                    {
                        physTable = hdrSchema.PhysicalTable;
                        physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(wbFieldCfg.Code, hdrSchema.IsSystemStorage, hdrSchema.SystemFieldCodes);
                        rowPk = wbRecordId;
                    }
                    else
                    {
                        var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(wbConfig.Basic.Code, wb.Detail, wbConfig, systemSourceRegistry);
                        physTable = dSchema.PhysicalTable;
                        physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(wbFieldCfg.Code, dSchema.IsSystemStorage, dSchema.SystemFieldCodes);
                        rowPk = wbLineId!.Value;
                    }

                    rawWbRow.TryGetValue(physCol, out var currentRawCell);
                    var isNumericField = wbFieldCfg.DataType is "int" or "decimal";
                    decimal? oldNum = null;
                    decimal? newNum = null;
                    object? persistedValue;

                    if (isNumericField)
                    {
                        oldNum = TransitionMetadataHelper.ToDecimalOrZero(currentRawCell);
                        newNum = wb.Op?.Trim().ToLowerInvariant() switch
                        {
                            "add" => oldNum.Value + deltaQty,
                            "subtract" => oldNum.Value - deltaQty,
                            "set" => deltaQty,
                            _ => oldNum.Value + deltaQty
                        };

                        if (newNum.Value < 0m)
                        {
                            throw new BizException(
                                $"回写后「{wbPageLoaded.Value.Page.Name}.{wbFieldCfg.Label}」不能为负数",
                                StatusCodes.Status422UnprocessableEntity,
                                StatusCodes.Status422UnprocessableEntity);
                        }

                        persistedValue = wbFieldCfg.DataType == "int"
                            ? (int)Math.Round(newNum.Value, 0, MidpointRounding.AwayFromZero)
                            : Math.Round(newNum.Value, wbFieldCfg.Scale ?? 4, MidpointRounding.AwayFromZero);
                    }
                    else
                    {
                        persistedValue = rawValObj ?? DBNull.Value;
                    }

                    await db.Ado.ExecuteCommandAsync(
                        $"UPDATE {LowCodeTableSchemaHelper.QuoteIdent(physTable)} " +
                        $"SET {LowCodeTableSchemaHelper.QuoteIdent(physCol)} = @val, \"updated_by\" = @userId, \"updated_at\" = @now " +
                        "WHERE \"id\" = @rowPk AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                        new[]
                        {
                            new SugarParameter("@val", persistedValue ?? DBNull.Value),
                            new SugarParameter("@userId", ctx.UserId),
                            new SugarParameter("@now", now),
                            new SugarParameter("@rowPk", rowPk),
                            new SugarParameter("@tenantId", ctx.TenantId)
                        });

                    var execSeq = existingPositive.Count + 1;
                    var uniqueKey = $"{ctx.PageCode}:{ctx.RecordId}:{link.ToLineId ?? 0}:{rule.Code}:{wb.Page}:{wbLineId ?? 0}:{wb.Field}:{wb.On}:v{execSeq}";

                    await db.Insertable(new LcWritebackLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = ctx.TenantId,
                        UniqueKey = uniqueKey,
                        RuleCode = rule.Code,
                        TargetPage = ctx.PageCode,
                        TargetId = ctx.RecordId,
                        TargetLineId = link.ToLineId,
                        WritebackPage = wb.Page,
                        WritebackDetail = wb.Detail,
                        WritebackRecordId = wbRecordId,
                        WritebackLineId = wbLineId,
                        WritebackField = wb.Field,
                        Op = wb.Op ?? "add",
                        DeltaQty = deltaQty,
                        OldValue = oldNum,
                        NewValue = newNum,
                        IsReversal = false,
                        ReversalOfId = null,
                        TriggeredOn = wb.On,
                        CommandId = commandId,
                        At = now
                    }).ExecuteCommandAsync(ct);

                    ctx.PendingDiffLogs.Add(new DiffLogEntry
                    {
                        TableName = physTable,
                        PrimaryKey = rowPk.ToString(CultureInfo.InvariantCulture),
                        DiffType = "Writeback",
                        OperatorAccount = ctx.OperatorAccount,
                        BeforeJson = JsonSerializer.Serialize(new Dictionary<string, object?> { [wbFieldCfg.Code] = currentRawCell }, TransitionMetadataHelper.JsonOptions),
                        AfterJson = JsonSerializer.Serialize(new Dictionary<string, object?> { [wbFieldCfg.Code] = persistedValue }, TransitionMetadataHelper.JsonOptions),
                        OperatorId = ctx.UserId,
                        TenantId = ctx.TenantId,
                        CreatedAt = now
                    });

                    touchedUpstream.Add((wb.Page, wbRecordId));
                }
            }
        }

        await RecalculateUpstreamProgressAsync(db, touchedUpstream, ctx.TenantId, ctx.UserId, allowAutoClose: true, allowAutoReopen: false, ct);
    }

    private async Task<HashSet<(string Page, long Id)>> ReverseWritebacksAsync(
        ISqlSugarClient db,
        string targetPage,
        long targetId,
        long? targetLineId,
        IReadOnlyCollection<string> triggeredOnStages,
        long tenantId,
        long userId,
        string? operatorAccount,
        List<DiffLogEntry> pendingDiffLogs,
        DateTime now,
        CancellationToken ct,
        string? ruleCodeFilter = null)
    {
        var touchedUpstream = new HashSet<(string Page, long Id)>();

        var positiveLogs = await db.Queryable<LcWritebackLog>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && !w.IsReversal
                     && w.TargetPage == targetPage && w.TargetId == targetId)
            .WhereIF(targetLineId.HasValue, w => w.TargetLineId == targetLineId!.Value)
            .WhereIF(!string.IsNullOrWhiteSpace(ruleCodeFilter), w => w.RuleCode == ruleCodeFilter!)
            .OrderByDescending(w => w.Id)
            .ToListAsync(ct);

        var filteredPositives = positiveLogs
            .Where(w => triggeredOnStages.Contains(w.TriggeredOn, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (filteredPositives.Count == 0)
            return touchedUpstream;

        var posIds = filteredPositives.Select(p => p.Id).ToList();
        var alreadyReversedIds = (await db.Queryable<LcWritebackLog>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.IsReversal
                     && w.ReversalOfId != null && posIds.Contains(w.ReversalOfId.Value))
            .Select(w => w.ReversalOfId!.Value)
            .ToListAsync(ct)).ToHashSet();

        var commandId = Guid.NewGuid().ToString("N");

        foreach (var orig in filteredPositives)
        {
            if (alreadyReversedIds.Contains(orig.Id))
                continue;

            var wbLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, orig.WritebackPage, ct);
            if (wbLoaded is null)
                continue;

            var wbConfig = wbLoaded.Value.Config;
            var wbFields = TransitionMetadataHelper.GetEndpointFields(wbConfig, orig.WritebackDetail);
            var wbFieldCfg = wbFields.FirstOrDefault(f => string.Equals(f.Code, orig.WritebackField, StringComparison.OrdinalIgnoreCase));
            if (wbFieldCfg is null)
                continue;

            var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(wbConfig.Basic.Code, wbConfig, systemSourceRegistry);
            await dbLockManager.LockRowsAsync(db, hdrSchema.PhysicalTable, [orig.WritebackRecordId], ct);

            var isHeaderWb = string.Equals(orig.WritebackDetail, "header", StringComparison.OrdinalIgnoreCase);
            var rawWbRow = isHeaderWb
                ? await TransitionMetadataHelper.LoadRawHeaderAsync(db, wbConfig, orig.WritebackRecordId, tenantId, systemSourceRegistry)
                : orig.WritebackLineId.HasValue
                    ? await TransitionMetadataHelper.LoadRawDetailRowAsync(db, wbConfig, orig.WritebackDetail, orig.WritebackLineId.Value, tenantId, systemSourceRegistry)
                    : null;

            if (rawWbRow is null)
                continue;

            string physTable;
            string physCol;
            long rowPk;
            if (isHeaderWb)
            {
                physTable = hdrSchema.PhysicalTable;
                physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(wbFieldCfg.Code, hdrSchema.IsSystemStorage, hdrSchema.SystemFieldCodes);
                rowPk = orig.WritebackRecordId;
            }
            else
            {
                var dSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(wbConfig.Basic.Code, orig.WritebackDetail, wbConfig, systemSourceRegistry);
                physTable = dSchema.PhysicalTable;
                physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(wbFieldCfg.Code, dSchema.IsSystemStorage, dSchema.SystemFieldCodes);
                rowPk = orig.WritebackLineId!.Value;
            }

            rawWbRow.TryGetValue(physCol, out var currentRawCell);
            var isNumericField = wbFieldCfg.DataType is "int" or "decimal";
            decimal? oldNum = null;
            decimal? newNum = null;
            object? persistedValue;

            if (isNumericField)
            {
                oldNum = TransitionMetadataHelper.ToDecimalOrZero(currentRawCell);
                newNum = orig.Op?.Trim().ToLowerInvariant() switch
                {
                    "add" => oldNum.Value - orig.DeltaQty,
                    "subtract" => oldNum.Value + orig.DeltaQty,
                    "set" => orig.OldValue ?? 0m,
                    _ => oldNum.Value - orig.DeltaQty
                };

                if (newNum.Value < 0m)
                {
                    throw new BizException(
                        $"冲回后「{wbLoaded.Value.Page.Name}.{wbFieldCfg.Label}」将变为负数（{newNum.Value:0.####}），不允许执行",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                persistedValue = wbFieldCfg.DataType == "int"
                    ? (int)Math.Round(newNum.Value, 0, MidpointRounding.AwayFromZero)
                    : Math.Round(newNum.Value, wbFieldCfg.Scale ?? 4, MidpointRounding.AwayFromZero);
            }
            else
            {
                persistedValue = DBNull.Value;
            }

            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {LowCodeTableSchemaHelper.QuoteIdent(physTable)} " +
                $"SET {LowCodeTableSchemaHelper.QuoteIdent(physCol)} = @val, \"updated_by\" = @userId, \"updated_at\" = @now " +
                "WHERE \"id\" = @rowPk AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                new[]
                {
                    new SugarParameter("@val", persistedValue ?? DBNull.Value),
                    new SugarParameter("@userId", userId),
                    new SugarParameter("@now", now),
                    new SugarParameter("@rowPk", rowPk),
                    new SugarParameter("@tenantId", tenantId)
                });

            var revOp = orig.Op?.Trim().ToLowerInvariant() switch
            {
                "add" => "subtract",
                "subtract" => "add",
                _ => "set"
            };

            await db.Insertable(new LcWritebackLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                UniqueKey = $"rev:{orig.Id}",
                RuleCode = orig.RuleCode,
                TargetPage = orig.TargetPage,
                TargetId = orig.TargetId,
                TargetLineId = orig.TargetLineId,
                WritebackPage = orig.WritebackPage,
                WritebackDetail = orig.WritebackDetail,
                WritebackRecordId = orig.WritebackRecordId,
                WritebackLineId = orig.WritebackLineId,
                WritebackField = orig.WritebackField,
                Op = revOp,
                DeltaQty = orig.DeltaQty,
                OldValue = oldNum,
                NewValue = newNum,
                IsReversal = true,
                ReversalOfId = orig.Id,
                TriggeredOn = orig.TriggeredOn,
                CommandId = commandId,
                At = now
            }).ExecuteCommandAsync(ct);

            pendingDiffLogs.Add(new DiffLogEntry
            {
                TableName = physTable,
                PrimaryKey = rowPk.ToString(CultureInfo.InvariantCulture),
                DiffType = "WritebackReversal",
                OperatorAccount = operatorAccount,
                BeforeJson = JsonSerializer.Serialize(new Dictionary<string, object?> { [wbFieldCfg.Code] = currentRawCell }, TransitionMetadataHelper.JsonOptions),
                AfterJson = JsonSerializer.Serialize(new Dictionary<string, object?> { [wbFieldCfg.Code] = persistedValue }, TransitionMetadataHelper.JsonOptions),
                OperatorId = userId,
                TenantId = tenantId,
                CreatedAt = now
            });

            touchedUpstream.Add((orig.WritebackPage, orig.WritebackRecordId));
        }

        return touchedUpstream;
    }

    private async Task RecalculateUpstreamProgressAsync(
        ISqlSugarClient db,
        HashSet<(string Page, long Id)> touchedUpstream,
        long tenantId,
        long userId,
        bool allowAutoClose,
        bool allowAutoReopen,
        CancellationToken ct)
    {
        if (touchedUpstream.Count == 0)
            return;

        var calculator = new TransitionProgressCalculator(db, ruleEngine, systemSourceRegistry);
        foreach (var (pageCode, recordId) in touchedUpstream)
        {
            await calculator.RecalculateAndSyncAsync(
                pageCode, recordId, tenantId, userId, allowAutoClose, allowAutoReopen, ct);
        }
    }

    private async Task EnqueueAutoPushMessagesAsync(
        CommandPipelineContext ctx,
        ISqlSugarClient db,
        IReadOnlyList<string> reachedStages,
        CancellationToken ct)
    {
        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        var currentDepth = TransitionRuntimeExecutionScope.Current?.Depth ?? 1;

        foreach (var rule in rules)
        {
            if (!string.Equals(rule.Trigger?.Mode?.Trim(), "autoPush", StringComparison.OrdinalIgnoreCase))
                continue;

            var triggerOn = rule.Trigger?.On?.Trim();
            if (string.IsNullOrWhiteSpace(triggerOn) || !reachedStages.Contains(triggerOn, StringComparer.OrdinalIgnoreCase))
                continue;

            var matchedSources = (rule.Sources ?? [])
                .Where(s => string.Equals(s.Page?.Trim(), ctx.PageCode, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchedSources.Count == 0)
                continue;

            // 检查 condition 是否至少在单头或某一行满足
            var matchedAny = false;
            var hdrDict = ctx.HeaderValues as IReadOnlyDictionary<string, object?>
                ?? new Dictionary<string, object?>(ctx.HeaderValues, StringComparer.Ordinal);
            var detDict = ctx.DetailRows as IReadOnlyDictionary<string, List<Dictionary<string, object?>>>
                ?? new Dictionary<string, List<Dictionary<string, object?>>>(ctx.DetailRows, StringComparer.Ordinal);

            foreach (var src in matchedSources)
            {
                if (string.Equals(src.Detail, "header", StringComparison.OrdinalIgnoreCase))
                {
                    if (await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                        rule, ctx.Config, hdrDict, detDict, hdrDict, db, referenceLoader, ctx.ParamSnapshot, ruleEngine, ctx.TenantId, ct))
                    {
                        matchedAny = true;
                        break;
                    }
                }
                else if (detDict.TryGetValue(src.Detail, out var rows))
                {
                    foreach (var row in rows)
                    {
                        if (await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                            rule, ctx.Config, hdrDict, detDict, row, db, referenceLoader, ctx.ParamSnapshot, ruleEngine, ctx.TenantId, ct))
                        {
                            matchedAny = true;
                            break;
                        }
                    }
                }

                if (matchedAny)
                    break;
            }

            if (!matchedAny)
                continue;

            var payload = new AutoPushOutboxPayload
            {
                RuleCode = rule.Code,
                SourcePage = ctx.PageCode,
                SourceId = ctx.RecordId,
                SourceLineId = null,
                Event = triggerOn,
                Depth = currentDepth,
                TraceId = TraceContext.CurrentTraceId
            };

            ctx.PendingOutboxMessages.Add(new OutboxEnqueueItem(
                Type: TransitionAutoPushOutboxHandler.OutboxType,
                Payload: payload,
                BizKey: $"lc-autopush:{rule.Code}:{ctx.PageCode}:{ctx.RecordId}:{triggerOn}"));
        }
    }

    private static async Task<List<(long RecordId, long? LineId)>> ResolveWritebackTargetsAsync(
        ISqlSugarClient db,
        TransitionWritebackSpec wb,
        LcDocLink directLink,
        long tenantId,
        CancellationToken ct)
    {
        if (string.Equals(wb.Via, "source", StringComparison.OrdinalIgnoreCase))
        {
            var isHeader = string.Equals(wb.Detail, "header", StringComparison.OrdinalIgnoreCase);
            return [(directLink.FromId, isHeader ? null : directLink.FromLineId)];
        }

        if (wb.Via.StartsWith("origin:", StringComparison.OrdinalIgnoreCase))
        {
            var originPage = wb.Via["origin:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(originPage))
                return [];

            var isHeader = string.Equals(wb.Detail, "header", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(directLink.FromPage, originPage, StringComparison.OrdinalIgnoreCase))
            {
                return [(directLink.FromId, isHeader ? null : directLink.FromLineId)];
            }

            var results = new List<(long RecordId, long? LineId)>();
            var visited = new HashSet<(string Page, long Id, long? LineId)>();
            var queue = new Queue<(string Page, long Id, long? LineId, int Depth)>();
            queue.Enqueue((directLink.FromPage, directLink.FromId, directLink.FromLineId, 0));

            const int maxDepth = 10;
            while (queue.Count > 0)
            {
                var (page, id, lineId, depth) = queue.Dequeue();
                if (depth >= maxDepth || !visited.Add((page, id, lineId)))
                    continue;

                var upstreamLinks = await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                             && l.ToPage == page && l.ToId == id)
                    .WhereIF(lineId.HasValue, l => l.ToLineId == null || l.ToLineId == lineId!.Value)
                    .ToListAsync(ct);

                foreach (var link in upstreamLinks)
                {
                    if (string.Equals(link.FromPage, originPage, StringComparison.OrdinalIgnoreCase))
                    {
                        var item = (link.FromId, isHeader ? null : link.FromLineId);
                        if (!results.Contains(item))
                            results.Add(item);
                    }
                    else
                    {
                        queue.Enqueue((link.FromPage, link.FromId, link.FromLineId, depth + 1));
                    }
                }
            }

            return results;
        }

        return [];
    }

    private async Task<string?> BuildOccupiedMessageExcludingTargetAsync(
        ISqlSugarClient db,
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        int rowNo,
        decimal remaining,
        HashSet<string> poolRuleCodes,
        string excludeTargetPage,
        long excludeTargetId,
        CancellationToken ct)
    {
        var activeLinks = await db.Queryable<LcDocLink>()
            .Where(l => !l.IsDeleted && l.IsActive && !l.IsSuperseded
                     && l.FromPage == sourcePage && l.FromId == sourceId)
            .WhereIF(sourceLineId.HasValue, l => l.FromLineId == sourceLineId!.Value)
            .WhereIF(!sourceLineId.HasValue, l => l.FromLineId == null)
            .ToListAsync(ct);

        var otherLinks = activeLinks
            .Where(l => !(string.Equals(l.ToPage, excludeTargetPage, StringComparison.OrdinalIgnoreCase) && l.ToId == excludeTargetId))
            .Where(l => !string.IsNullOrWhiteSpace(l.RuleCode) && poolRuleCodes.Contains(l.RuleCode!))
            .ToList();

        if (otherLinks.Count == 0)
            return null;

        return await quantityEngine.BuildOccupiedDetailMessageAsync(
            sourcePage, sourceId, sourceLineId, rowNo, remaining, poolRuleCodes,
            excludeTargetPage: excludeTargetPage, excludeTargetId: excludeTargetId, ct: ct);
    }

    private async Task EnsureNoActiveDownstreamLinksAsync(
        ISqlSugarClient db,
        string pageCode,
        long recordId,
        long tenantId,
        string actionName,
        CancellationToken ct)
    {
        var links = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.IsActive && !l.IsSuperseded
                     && l.FromPage == pageCode && l.FromId == recordId)
            .ToListAsync(ct);

        var count = links.Select(l => (l.ToPage.ToLowerInvariant(), l.ToId)).Distinct().Count();
        if (count > 0)
        {
            throw new BizException(
                $"已被 {count} 张下游单据引用，请先处理或删除下游单据",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private async Task<bool> CheckRecordIsNoSourceAsync(
        ISqlSugarClient db,
        string pageCode,
        PageConfig config,
        long recordId,
        long tenantId,
        IDictionary<string, object?> headerValues)
    {
        if (headerValues.TryGetValue("no_source", out var nsVal) && nsVal is not null and not DBNull)
        {
            if (nsVal is bool b) return b;
            if (Convert.ToInt64(nsVal, CultureInfo.InvariantCulture) != 0) return true;
        }

        var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        if (hdrSchema.IsSystemStorage && !db.DbMaintenance.IsAnyColumn(hdrSchema.PhysicalTable, "no_source", false))
            return false;

        if (!LowCodeTableSchemaHelper.IsAuditEnabled(config) && !db.DbMaintenance.IsAnyColumn(hdrSchema.PhysicalTable, "no_source", false))
            return false;

        var raw = await TransitionMetadataHelper.LoadRawHeaderAsync(db, config, recordId, tenantId, systemSourceRegistry);
        return raw is not null
            && raw.TryGetValue("no_source", out var val)
            && val is not null and not DBNull
            && Convert.ToInt64(val, CultureInfo.InvariantCulture) != 0;
    }

    private async Task MarkHeaderNoSourceAsync(
        ISqlSugarClient db,
        string pageCode,
        PageConfig config,
        long recordId,
        long tenantId,
        bool isNoSource)
    {
        var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        if (!LowCodeTableSchemaHelper.IsAuditEnabled(config) && !db.DbMaintenance.IsAnyColumn(hdrSchema.PhysicalTable, "no_source", false))
            return;

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {LowCodeTableSchemaHelper.QuoteIdent(hdrSchema.PhysicalTable)} SET \"no_source\" = @val " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@val", isNoSource ? 1 : 0),
                new SugarParameter("@id", recordId),
                new SugarParameter("@tenantId", tenantId)
            });
    }

    private async Task<bool> HasPermissionAsync(long userId, long tenantId, string permissionCode, CancellationToken ct)
    {
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return true;

        var state = TransitionRuntimeExecutionScope.Current;
        if (state?.SkipPermissionCheck == true)
            return true;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        return perms.Contains(permissionCode);
    }

    private static async Task<bool> HasSourceRequiredRuleAsync(ISqlSugarClient db, string targetPage, CancellationToken ct)
    {
        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        return rules.Any(r =>
            string.Equals(r.Target?.Page?.Trim(), targetPage, StringComparison.OrdinalIgnoreCase)
            && r.SourceRequired);
    }

    private static async Task<TransitionRuleConfig?> ResolveCreateRuleAsync(
        ISqlSugarClient db,
        string fromPage,
        string toPage,
        string? ruleCode,
        CancellationToken ct)
    {
        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        if (!string.IsNullOrWhiteSpace(ruleCode))
        {
            return rules.FirstOrDefault(r => string.Equals(r.Code, ruleCode.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        return rules.FirstOrDefault(r =>
            string.Equals(r.Target?.Page?.Trim(), toPage, StringComparison.OrdinalIgnoreCase)
            && (r.Sources?.Any(s => string.Equals(s.Page?.Trim(), fromPage, StringComparison.OrdinalIgnoreCase)) ?? false));
    }

    private static async Task<TransitionRuleConfig?> LoadRuleByCodeAsync(ISqlSugarClient db, string code, CancellationToken ct)
    {
        var entity = await db.Queryable<LcTransition>()
            .Where(t => t.Code == code && !t.IsDeleted)
            .FirstAsync(ct);

        return entity is null ? null : TransitionMetadataHelper.TryDeserializeRule(entity);
    }

    private static async Task<HashSet<string>> ResolvePoolRuleCodesAsync(
        ISqlSugarClient db,
        TransitionRuleConfig rule,
        CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(rule.Code))
            set.Add(rule.Code.Trim());

        var pool = rule.Pool?.Trim();
        if (string.IsNullOrWhiteSpace(pool))
            return set;

        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        foreach (var r in rules)
        {
            if (string.Equals(r.Pool?.Trim(), pool, StringComparison.OrdinalIgnoreCase))
            {
                set.Add(r.Code);
            }
        }
        return set;
    }

    private static string ResolveSourceDetailForPage(TransitionRuleConfig rule, string fromPage)
    {
        var match = (rule.Sources ?? []).FirstOrDefault(s =>
            string.Equals(s.Page?.Trim(), fromPage, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(match?.Detail) ? "header" : match.Detail.Trim();
    }
}
