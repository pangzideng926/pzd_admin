using System.Globalization;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Purchase.Gates;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Purchase.Extensions;

internal static class PurchaseExtensionHelper
{
    public static int ComputeLineProgress(decimal qty, decimal executedQty)
    {
        if (qty <= 0m)
        {
            return executedQty > 0m ? DocProgresses.Completed : DocProgresses.NotStarted;
        }
        if (executedQty <= 0m)
        {
            return DocProgresses.NotStarted;
        }
        return executedQty < qty ? DocProgresses.Partial : DocProgresses.Completed;
    }

    internal sealed record ChainWritebackEntry(
        long WritebackRecordId,
        long WritebackLineId,
        string FieldName,
        decimal OldValue,
        decimal NewValue,
        IReadOnlyList<(string TargetPage, long TargetLineId)> CandidateTargets);

    public static async Task RecordChainWritebackLogsAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        string writebackPage,
        IReadOnlyList<ChainWritebackEntry> entries,
        DateTime now,
        CancellationToken ct,
        string? fallbackTargetPage = null,
        long? fallbackTargetId = null)
    {
        if (entries.Count == 0
            || !db.DbMaintenance.IsAnyTable("lc_doc_link", false)
            || !db.DbMaintenance.IsAnyTable("lc_writeback_log", false))
        {
            return;
        }

        var lineIds = entries.Select(e => e.WritebackLineId).Distinct().ToList();
        var links = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == tenantId
                     && !l.IsDeleted
                     && !l.IsSuperseded
                     && l.FromPage == writebackPage
                     && l.FromLineId != null
                     && lineIds.Contains(l.FromLineId.Value))
            .OrderByDescending(l => l.IsActive)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        var linksBySrcLine = links
            .Where(l => l.FromLineId is > 0)
            .GroupBy(l => l.FromLineId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        string? fallbackRuleCode = null;
        if (linksBySrcLine.Count == 0
            && !string.IsNullOrWhiteSpace(fallbackTargetPage)
            && fallbackTargetId is > 0
            && db.DbMaintenance.IsAnyTable("lc_transition", false))
        {
            var trans = await db.Queryable<LcTransition>()
                .Where(t => !t.IsDeleted && t.Enabled && t.SourcePage == writebackPage && t.TargetPage == fallbackTargetPage)
                .OrderBy(t => t.Id)
                .FirstAsync(ct);
            fallbackRuleCode = trans?.Code;
        }

        if (linksBySrcLine.Count == 0 && string.IsNullOrWhiteSpace(fallbackRuleCode))
        {
            return;
        }

        var logs = new List<LcWritebackLog>(entries.Count);
        foreach (var entry in entries)
        {
            var delta = entry.NewValue - entry.OldValue;
            if (delta == 0m)
            {
                continue;
            }

            LcDocLink? matched = null;
            if (linksBySrcLine.TryGetValue(entry.WritebackLineId, out var candidates))
            {
                foreach (var (targetPage, targetLineId) in entry.CandidateTargets)
                {
                    matched = candidates.FirstOrDefault(l =>
                        string.Equals(l.ToPage, targetPage, StringComparison.OrdinalIgnoreCase)
                        && l.ToLineId == targetLineId);
                    if (matched is not null)
                    {
                        break;
                    }
                }
                matched ??= candidates.FirstOrDefault();
            }

            string? resolvedRuleCode;
            string resolvedTargetPage;
            long resolvedTargetId;
            long? resolvedTargetLineId = null;

            if (matched is not null)
            {
                resolvedRuleCode = matched.RuleCode;
                resolvedTargetPage = matched.ToPage;
                resolvedTargetId = matched.ToId;
                resolvedTargetLineId = matched.ToLineId;
            }
            else if (!string.IsNullOrWhiteSpace(fallbackRuleCode)
                     && !string.IsNullOrWhiteSpace(fallbackTargetPage)
                     && fallbackTargetId is > 0)
            {
                resolvedRuleCode = fallbackRuleCode;
                resolvedTargetPage = fallbackTargetPage;
                resolvedTargetId = fallbackTargetId.Value;
                foreach (var (tp, tlid) in entry.CandidateTargets)
                {
                    if (string.Equals(tp, fallbackTargetPage, StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedTargetLineId = tlid;
                        break;
                    }
                }
            }
            else
            {
                continue;
            }

            logs.Add(new LcWritebackLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                UpdatedBy = userId,
                CreatedAt = now,
                UpdatedAt = now,
                IsDeleted = false,
                UniqueKey = $"ext:{resolvedTargetPage}:{resolvedTargetId}:{resolvedTargetLineId ?? 0}:{resolvedRuleCode}:{writebackPage}:{entry.WritebackLineId}:{entry.FieldName}:{Guid.NewGuid():N}",
                RuleCode = resolvedRuleCode ?? string.Empty,
                TargetPage = resolvedTargetPage,
                TargetId = resolvedTargetId,
                TargetLineId = resolvedTargetLineId,
                WritebackPage = writebackPage,
                WritebackDetail = "lines",
                WritebackRecordId = entry.WritebackRecordId,
                WritebackLineId = entry.WritebackLineId,
                WritebackField = entry.FieldName,
                Op = "add",
                DeltaQty = Math.Abs(delta),
                OldValue = entry.OldValue,
                NewValue = entry.NewValue,
                IsReversal = delta < 0m,
                ReversalOfId = null,
                TriggeredOn = "domain_ext",
                CommandId = Guid.NewGuid().ToString("N")[..16],
                At = now
            });
        }

        if (logs.Count > 0)
        {
            await db.Insertable(logs).ExecuteCommandAsync(ct);
        }
    }

    public static async Task<int> ComputeOrderHeaderProgressAsync(
        ISqlSugarClient db,
        long tenantId,
        IEnumerable<WmsPurOrderLine> lines,
        CancellationToken ct)
    {
        var list = lines.ToList();
        if (list.Count == 0)
        {
            return DocProgresses.NotStarted;
        }

        var allNotStarted = true;
        var allCompleted = true;
        foreach (var line in list)
        {
            var effectiveExecuted = line.ReturnedQty > 0m
                ? await PurchaseGateHelper.ComputeOrderLineEffectiveExecutedAsync(db, tenantId, line, ct)
                : line.ExecutedQty;
            var p = ComputeLineProgress(line.Qty, effectiveExecuted);
            if (p != DocProgresses.NotStarted) allNotStarted = false;
            if (p != DocProgresses.Completed) allCompleted = false;
        }

        return allNotStarted
            ? DocProgresses.NotStarted
            : allCompleted
                ? DocProgresses.Completed
                : DocProgresses.Partial;
    }

    public static int ComputeHeaderProgress(IEnumerable<WmsDocumentLineBase> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0)
        {
            return DocProgresses.NotStarted;
        }

        var allNotStarted = true;
        var allCompleted = true;
        foreach (var line in list)
        {
            var p = ComputeLineProgress(line.Qty, line.ExecutedQty);
            if (p != DocProgresses.NotStarted) allNotStarted = false;
            if (p != DocProgresses.Completed) allCompleted = false;
        }

        return allNotStarted
            ? DocProgresses.NotStarted
            : allCompleted
                ? DocProgresses.Completed
                : DocProgresses.Partial;
    }

    public static async Task<long?> TraceOrderLineIdAsync(
        ISqlSugarClient db,
        long tenantId,
        string? sourcePage,
        long? sourceLineId,
        CancellationToken ct)
    {
        if (sourceLineId is not > 0 || string.IsNullOrWhiteSpace(sourcePage))
        {
            return null;
        }

        var curPage = sourcePage.Trim().ToLowerInvariant();
        var curLineId = sourceLineId.Value;

        for (var hop = 0; hop < 5; hop++)
        {
            switch (curPage)
            {
                case PurchaseDocTypes.Order:
                    return curLineId;

                case PurchaseDocTypes.Receipt:
                {
                    var rec = await db.Queryable<WmsPurReceiptLine>()
                        .Where(l => l.Id == curLineId && l.TenantId == tenantId && !l.IsDeleted)
                        .FirstAsync(ct);
                    if (rec?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(rec.SourcePage)) return null;
                    curPage = rec.SourcePage.Trim().ToLowerInvariant();
                    curLineId = rec.SourceLineId.Value;
                    break;
                }

                case PurchaseDocTypes.TempReceipt:
                {
                    var tmp = await db.Queryable<WmsPurTempReceiptLine>()
                        .Where(l => l.Id == curLineId && l.TenantId == tenantId && !l.IsDeleted)
                        .FirstAsync(ct);
                    if (tmp?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(tmp.SourcePage)) return null;
                    curPage = tmp.SourcePage.Trim().ToLowerInvariant();
                    curLineId = tmp.SourceLineId.Value;
                    break;
                }

                case PurchaseDocTypes.Iqc:
                {
                    var iqc = await db.Queryable<WmsPurIqcLine>()
                        .Where(l => l.Id == curLineId && l.TenantId == tenantId && !l.IsDeleted)
                        .FirstAsync(ct);
                    if (iqc is null) return null;
                    if (iqc.ReceiveLineId is > 0)
                    {
                        curPage = PurchaseDocTypes.Receive;
                        curLineId = iqc.ReceiveLineId.Value;
                    }
                    else if (iqc.SourceLineId is > 0 && !string.IsNullOrWhiteSpace(iqc.SourcePage))
                    {
                        curPage = iqc.SourcePage.Trim().ToLowerInvariant();
                        curLineId = iqc.SourceLineId.Value;
                    }
                    else
                    {
                        return null;
                    }
                    break;
                }

                case PurchaseDocTypes.Receive:
                {
                    var rcv = await db.Queryable<WmsPurReceiveLine>()
                        .Where(l => l.Id == curLineId && l.TenantId == tenantId && !l.IsDeleted)
                        .FirstAsync(ct);
                    if (rcv?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(rcv.SourcePage)) return null;
                    curPage = rcv.SourcePage.Trim().ToLowerInvariant();
                    curLineId = rcv.SourceLineId.Value;
                    break;
                }

                case PurchaseDocTypes.Delivery:
                {
                    var dlv = await db.Queryable<WmsPurDeliveryLine>()
                        .Where(l => l.Id == curLineId && l.TenantId == tenantId && !l.IsDeleted)
                        .FirstAsync(ct);
                    if (dlv?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(dlv.SourcePage)) return null;
                    curPage = dlv.SourcePage.Trim().ToLowerInvariant();
                    curLineId = dlv.SourceLineId.Value;
                    break;
                }

                default:
                    return null;
            }
        }

        return null;
    }

    public static async Task<(ResolvedInspectPlanDto? Plan, SamplingCalculateResult? Sampling)> ResolveIqcPlanAndSamplingAsync(
        IInspectPlanService? inspectPlanService,
        ISamplingEngine? samplingEngine,
        ISqlSugarClient db,
        long materialId,
        long? partnerId,
        decimal lotQty,
        DateTime asOfDate,
        CancellationToken ct)
    {
        if (inspectPlanService is null || materialId <= 0 || !db.DbMaintenance.IsAnyTable("qm_inspect_plan", false))
        {
            return (null, null);
        }

        var plan = await inspectPlanService.ResolvePlanAsync(
            QmsStages.Iqc,
            materialId,
            partnerId,
            asOfDate,
            ct);

        if (plan is null || plan.IsFallback)
        {
            return (null, null);
        }

        SamplingCalculateResult? sampling = null;
        if (samplingEngine is not null && lotQty > 0m)
        {
            sampling = await samplingEngine.CalculateSamplingAsync(new SamplingCalculateRequest
            {
                PlanId = plan.PlanId,
                SamplingMode = plan.SamplingMode,
                LotSize = lotQty,
                InspectionLevel = plan.InspectionLevel,
                Aql = plan.DefaultAql,
                FixedSampleQty = plan.FixedSampleQty,
                SamplePercent = plan.SamplePercent,
                Stage = QmsStages.Iqc,
                MaterialId = materialId,
                PartnerId = partnerId
            }, ct);
        }

        return (plan, sampling);
    }

    public static decimal? ComputePlanLineSampleQty(
        ResolvedInspectPlanDto plan,
        SamplingCalculateResult? sampling,
        decimal lotQty)
    {
        if (sampling is not null)
        {
            return sampling.SampleQty;
        }

        if (lotQty <= 0m)
        {
            return null;
        }

        var mode = QmsSamplingModes.Normalize(plan.SamplingMode);
        if (mode == QmsSamplingModes.Fixed && plan.FixedSampleQty is > 0m)
        {
            return Math.Min(lotQty, Math.Ceiling(plan.FixedSampleQty.Value));
        }

        if (mode == QmsSamplingModes.Percent && plan.SamplePercent is > 0m)
        {
            return Math.Min(lotQty, Math.Max(1m, Math.Ceiling(lotQty * plan.SamplePercent.Value / 100m)));
        }

        return null;
    }

    public static List<WmsPurIqcItem> BuildIqcItemsFromPlan(
        long tenantId,
        long orgId,
        long userId,
        long iqcHeaderId,
        long iqcLineId,
        long materialId,
        decimal lotQty,
        ResolvedInspectPlanDto plan,
        SamplingCalculateResult? headerSampling,
        DateTime now)
    {
        var list = new List<WmsPurIqcItem>(plan.Items.Count);
        var defaultSampleQty = ComputePlanLineSampleQty(plan, headerSampling, lotQty) ?? lotQty;
        var sort = 1;

        foreach (var item in plan.Items)
        {
            var itemMode = string.IsNullOrWhiteSpace(item.SamplingMode)
                ? (headerSampling?.SamplingMode ?? plan.SamplingMode)
                : item.SamplingMode.Trim().ToLowerInvariant();

            decimal samplingValue;
            decimal sampleQty;
            if (string.Equals(itemMode, QmsSamplingModes.Percent, StringComparison.OrdinalIgnoreCase))
            {
                var pct = item.SamplePercent ?? plan.SamplePercent ?? 0m;
                samplingValue = pct;
                sampleQty = pct > 0m && lotQty > 0m
                    ? Math.Min(lotQty, Math.Max(1m, Math.Ceiling(lotQty * pct / 100m)))
                    : defaultSampleQty;
            }
            else if (string.Equals(itemMode, QmsSamplingModes.Fixed, StringComparison.OrdinalIgnoreCase))
            {
                var fixedQty = item.FixedSampleQty ?? plan.FixedSampleQty ?? defaultSampleQty;
                samplingValue = fixedQty;
                sampleQty = lotQty > 0m ? Math.Min(lotQty, fixedQty) : fixedQty;
            }
            else
            {
                samplingValue = item.Aql ?? plan.DefaultAql;
                sampleQty = defaultSampleQty;
            }

            decimal? stdValue = null;
            if (!string.IsNullOrWhiteSpace(item.TargetValue)
                && decimal.TryParse(item.TargetValue.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedStd))
            {
                stdValue = parsedStd;
            }

            var kind = string.Equals(item.InspectType, QmsInspectTypes.Quantitative, StringComparison.OrdinalIgnoreCase)
                ? InspectItemKinds.Measure
                : InspectItemKinds.Count;

            list.Add(new WmsPurIqcItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                HeaderId = iqcHeaderId,
                LineId = iqcLineId,
                Sort = sort++,
                MaterialId = materialId,
                InspectItemId = item.InspectItemId ?? 0L,
                InspectItemCode = item.ItemCode,
                InspectItemName = item.ItemName,
                Kind = kind,
                SamplingMode = itemMode,
                SamplingValue = samplingValue,
                SampleQty = sampleQty,
                StdValue = stdValue,
                Upper = item.UpperLimit,
                Lower = item.LowerLimit,
                Result = PurchaseIqcItemResults.Pending
            });
        }

        return list;
    }
}

/// <summary>
/// 扩展点 1：暂收单（<c>pur_receive</c>）审核后处理：
/// 1) 保持暂收行 <c>ExecutedQty = 0</c>（<c>ReceivedQty = Qty</c>），使暂收池 <c>Qty - ExecutedQty</c> 供下游暂收入库/检验入库使用；
/// 2) 筛选需检/严控且未生成检验单的行，同事务自动创建来料检验单（草稿）并带出 <c>wms_pur_iqc_item</c>、回标 <c>HasIqc</c>/<c>IqcId</c>、写 <c>lc_doc_link</c>；
/// 3) 反审核时若关联检验单仍为草稿且未被下游入库引用，则软删草稿检验单并清空质量标志，否则 422 拦截。
/// </summary>
public sealed class ReceiveAutoIqcExtension(
    ISerialNumberGenerator serialGenerator,
    IInspectPlanService? inspectPlanService = null,
    ISamplingEngine? samplingEngine = null,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string LinkedDraftIqcIdsKey = "PurReceive.LinkedDraftIqcIds";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => PurchaseExtensionCodes.ReceiveAutoIqc;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action != DocAction.Unaudit)
        {
            return;
        }

        var db = context.Db;
        var doc = context.Document;
        var receiveLines = await db.Queryable<WmsPurReceiveLine>()
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .ToListAsync(ct);

        if (receiveLines.Any(l => l.ExecutedQty > 0m))
        {
            throw new BizException("暂收单已有后续入库数量，禁止反审核", 422, 422);
        }

        var lineIds = receiveLines.Select(l => l.Id).ToList();
        if (lineIds.Count == 0)
        {
            return;
        }

        var hasDownstreamTemp = await db.Queryable<WmsPurTempReceiptLine>()
            .Where(l => l.TenantId == context.TenantId
                     && !l.IsDeleted
                     && ((l.ReceiveLineId != null && lineIds.Contains(l.ReceiveLineId.Value))
                         || (l.SourcePage == PurchaseDocTypes.Receive && l.SourceLineId != null && lineIds.Contains(l.SourceLineId.Value))))
            .AnyAsync(ct);

        if (hasDownstreamTemp)
        {
            throw new BizException("暂收单已被下游暂收入库单引用，禁止反审核", 422, 422);
        }

        var hasDownstreamReceipt = await db.Queryable<WmsPurReceiptLine>()
            .Where(l => l.TenantId == context.TenantId
                     && !l.IsDeleted
                     && ((l.ReceiveLineId != null && lineIds.Contains(l.ReceiveLineId.Value))
                         || (l.SourcePage == PurchaseDocTypes.Receive && l.SourceLineId != null && lineIds.Contains(l.SourceLineId.Value))))
            .AnyAsync(ct);

        if (hasDownstreamReceipt)
        {
            throw new BizException("暂收单已被下游采购入库单引用，禁止反审核", 422, 422);
        }

        var linkedIqcLines = await db.Queryable<WmsPurIqcLine>()
            .Where(q => q.TenantId == context.TenantId
                     && !q.IsDeleted
                     && ((q.ReceiveLineId != null && lineIds.Contains(q.ReceiveLineId.Value))
                         || (q.SourcePage == PurchaseDocTypes.Receive && q.SourceLineId != null && lineIds.Contains(q.SourceLineId.Value))))
            .ToListAsync(ct);

        if (linkedIqcLines.Count > 0)
        {
            var iqcHeaderIds = linkedIqcLines.Select(q => q.HeaderId).Distinct().ToList();
            var iqcHeaders = await db.Queryable<WmsPurIqcHeader>()
                .Where(h => iqcHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                .ToListAsync(ct);

            if (iqcHeaders.Any(h => h.DocStatus != DocStatuses.Draft))
            {
                throw new BizException("关联的来料检验单已确认或审核，禁止反审核暂收单", 422, 422);
            }

            context.Items[LinkedDraftIqcIdsKey] = iqcHeaders.Select(h => h.Id).ToList();
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Audit)
        {
            await HandleAfterAuditAsync(context, ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await HandleAfterUnauditAsync(context, ct);
        }
    }

    private async Task HandleAfterAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // 暂收审核只完成暂收（ReceivedQty = Qty），ExecutedQty 保留 0 供下游入库单回写与共用池扣减
        var needResetProgress = false;
        foreach (var line in doc.Lines)
        {
            if (line.ReceivedQty < line.Qty)
            {
                line.ReceivedQty = line.Qty;
            }
            if (line.ExecutedQty != 0m || line.Progress != DocProgresses.NotStarted)
            {
                line.ExecutedQty = 0m;
                line.Progress = DocProgresses.NotStarted;
                needResetProgress = true;
            }
        }
        if (needResetProgress)
        {
            doc.Progress = DocProgresses.NotStarted;
            foreach (var line in doc.Lines)
            {
                await db.Updateable<WmsPurReceiveLine>()
                    .SetColumns(l => new WmsPurReceiveLine
                    {
                        ExecutedQty = 0m,
                        ReceivedQty = line.ReceivedQty,
                        Progress = DocProgresses.NotStarted,
                        UpdatedBy = context.UserId,
                        UpdatedAt = now
                    })
                    .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
            await db.Updateable<WmsPurReceiveHeader>()
                .SetColumns(h => new WmsPurReceiveHeader
                {
                    Progress = DocProgresses.NotStarted,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
                .ExecuteCommandAsync(ct);
        }

        if (doc.Lines.Count == 0)
        {
            return;
        }

        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var dbLines = (await db.Queryable<WmsPurReceiveLine>()
                .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var lineIds = doc.Lines.Select(l => l.Id).ToList();
        var existingIqcReceiveLineIds = (await db.Queryable<WmsPurIqcLine, WmsPurIqcHeader>((q, h) => q.HeaderId == h.Id)
                .Where((q, h) => q.TenantId == context.TenantId
                              && !q.IsDeleted
                              && !h.IsDeleted
                              && ((q.ReceiveLineId != null && lineIds.Contains(q.ReceiveLineId.Value))
                                  || (q.SourcePage == PurchaseDocTypes.Receive && q.SourceLineId != null && lineIds.Contains(q.SourceLineId.Value))))
                .Select((q, h) => q.ReceiveLineId ?? q.SourceLineId)
                .ToListAsync(ct))
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .ToHashSet();

        var linesNeedingIqc = new List<DocumentLine>();
        foreach (var line in doc.Lines)
        {
            if (!matMap.TryGetValue(line.MaterialId, out var mat))
            {
                continue;
            }

            var mode = MaterialInspectModes.Normalize(mat.InspectMode);
            if (!string.Equals(mode, MaterialInspectModes.Required, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(mode, MaterialInspectModes.Strict, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var alreadyMarked = dbLines.TryGetValue(line.Id, out var dbLine) && dbLine.HasIqc;
            if (alreadyMarked || existingIqcReceiveLineIds.Contains(line.Id))
            {
                continue;
            }

            linesNeedingIqc.Add(line);
        }

        if (linesNeedingIqc.Count == 0)
        {
            return;
        }

        var resolvedByLineId = new Dictionary<long, (ResolvedInspectPlanDto? Plan, SamplingCalculateResult? Sampling)>(linesNeedingIqc.Count);
        foreach (var rcvLine in linesNeedingIqc)
        {
            resolvedByLineId[rcvLine.Id] = await PurchaseExtensionHelper.ResolveIqcPlanAndSamplingAsync(
                inspectPlanService,
                samplingEngine,
                db,
                rcvLine.MaterialId,
                doc.PartnerId,
                rcvLine.Qty,
                now,
                ct);
        }

        var primaryMatched = resolvedByLineId.Values.FirstOrDefault(x => x.Plan is not null);
        decimal? totalPlanSampleQty = null;
        foreach (var rcvLine in linesNeedingIqc)
        {
            if (resolvedByLineId.TryGetValue(rcvLine.Id, out var pair) && pair.Plan is not null)
            {
                var lineSampleQty = PurchaseExtensionHelper.ComputePlanLineSampleQty(pair.Plan, pair.Sampling, rcvLine.Qty);
                if (lineSampleQty.HasValue)
                {
                    totalPlanSampleQty = (totalPlanSampleQty ?? 0m) + lineSampleQty.Value;
                }
            }
        }

        var iqcHeaderId = SnowFlakeSingle.Instance.NextId();
        var iqcDocNo = await serialGenerator.NextAsync(
            context.TenantId,
            PurchaseNumberRules.Iqc,
            async (candidate, token) =>
            {
                var cnt = await db.Ado.GetIntAsync(
                    $"SELECT COUNT(1) FROM \"{PurchaseTables.IqcHeader}\" WHERE \"tenant_id\" = @tenantId AND \"doc_no\" = @docNo AND \"is_deleted\" = 0",
                    new[]
                    {
                        new SugarParameter("@tenantId", context.TenantId),
                        new SugarParameter("@docNo", candidate)
                    });
                return cnt > 0;
            },
            PurchaseNumberRules.DefaultIqcPattern,
            ct);

        var iqcHeader = new WmsPurIqcHeader
        {
            Id = iqcHeaderId,
            TenantId = context.TenantId,
            OrgId = context.OrgId,
            CreatedBy = context.UserId,
            CreatedAt = now,
            UpdatedBy = context.UserId,
            UpdatedAt = now,
            IsDeleted = false,
            DocNo = iqcDocNo,
            DocType = PurchaseDocTypes.Iqc,
            DocStatus = DocStatuses.Draft,
            Progress = DocProgresses.NotStarted,
            NoSource = false,
            Version = 1,
            PartnerId = doc.PartnerId,
            WarehouseId = doc.WarehouseId,
            SourceDocNo = doc.DocNo,
            ReceiveId = doc.Id,
            InspectDate = now,
            RecheckCount = 0,
            Conclusion = PurchaseIqcConclusions.Pending,
            InspectPlanId = primaryMatched.Plan?.PlanId,
            InspectPlanCode = primaryMatched.Plan?.PlanCode,
            InspectPlanVersion = primaryMatched.Plan?.Version,
            SamplingMode = primaryMatched.Sampling?.SamplingMode ?? primaryMatched.Plan?.SamplingMode,
            SampleQty = totalPlanSampleQty,
            AqlCodeLetter = primaryMatched.Sampling?.CodeLetter,
            AqlAc = primaryMatched.Sampling?.Ac,
            AqlRe = primaryMatched.Sampling?.Re,
            AqlSeverity = primaryMatched.Sampling?.Severity,
            Remark = $"暂收单 {doc.DocNo} 自动生成"
        };
        await db.Insertable(iqcHeader).ExecuteCommandAsync(ct);

        var neededMatIds = linesNeedingIqc.Select(l => l.MaterialId).Distinct().ToList();
        var inspectConfigs = await db.Queryable<MdMaterialInspect>()
            .Where(mi => mi.TenantId == context.TenantId && !mi.IsDeleted && neededMatIds.Contains(mi.HeaderId))
            .OrderBy(mi => mi.Sort)
            .OrderBy(mi => mi.Id)
            .ToListAsync(ct);

        var inspectItemIds = inspectConfigs.Select(c => c.InspectItemId).Distinct().ToList();
        var inspectItemsById = inspectItemIds.Count == 0
            ? new Dictionary<long, QmInspectItem>()
            : (await db.Queryable<QmInspectItem>()
                    .Where(q => inspectItemIds.Contains(q.Id) && !q.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(q => q.Id);

        var iqcLinesToInsert = new List<WmsPurIqcLine>(linesNeedingIqc.Count);
        var iqcItemsToInsert = new List<WmsPurIqcItem>();
        var iqcBarcodesToInsert = new List<WmsPurIqcBarcode>();
        var linksToInsert = new List<LcDocLink>(linesNeedingIqc.Count);

        var lineSort = 1;
        var bcSort = 1;
        foreach (var rcvLine in linesNeedingIqc)
        {
            resolvedByLineId.TryGetValue(rcvLine.Id, out var matchedPair);
            var lineInspectQty = matchedPair.Plan is not null
                ? (PurchaseExtensionHelper.ComputePlanLineSampleQty(matchedPair.Plan, matchedPair.Sampling, rcvLine.Qty) ?? rcvLine.Qty)
                : rcvLine.Qty;

            var iqcLineId = SnowFlakeSingle.Instance.NextId();
            iqcLinesToInsert.Add(new WmsPurIqcLine
            {
                Id = iqcLineId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now,
                IsDeleted = false,
                HeaderId = iqcHeaderId,
                Sort = lineSort++,
                Version = 1,
                Progress = DocProgresses.NotStarted,
                MaterialId = rcvLine.MaterialId,
                UomId = rcvLine.UomId,
                Qty = rcvLine.Qty,
                WarehouseId = rcvLine.WarehouseId ?? doc.WarehouseId,
                LocationId = rcvLine.LocationId,
                LotNo = rcvLine.LotNo,
                SourcePage = PurchaseDocTypes.Receive,
                SourceId = doc.Id,
                SourceLineId = rcvLine.Id,
                ReceiveId = doc.Id,
                ReceiveLineId = rcvLine.Id,
                InspectQty = lineInspectQty,
                RecheckCount = 0,
                Conclusion = PurchaseIqcConclusions.Pending,
                Remark = rcvLine.Remark
            });

            if (matchedPair.Plan is { Items.Count: > 0 })
            {
                iqcItemsToInsert.AddRange(PurchaseExtensionHelper.BuildIqcItemsFromPlan(
                    context.TenantId,
                    context.OrgId,
                    context.UserId,
                    iqcHeaderId,
                    iqcLineId,
                    rcvLine.MaterialId,
                    rcvLine.Qty,
                    matchedPair.Plan,
                    matchedPair.Sampling,
                    now));
            }
            else
            {
                var matConfigs = inspectConfigs.Where(c => c.HeaderId == rcvLine.MaterialId).ToList();
                var itemSort = 1;
                foreach (var cfg in matConfigs)
                {
                    inspectItemsById.TryGetValue(cfg.InspectItemId, out var qItem);
                    var sampleQty = string.Equals(cfg.SamplingMode, MaterialSamplingModes.Percent, StringComparison.OrdinalIgnoreCase)
                        ? Math.Round(rcvLine.Qty * cfg.SamplingValue / 100m, 4, MidpointRounding.AwayFromZero)
                        : Math.Min(rcvLine.Qty, cfg.SamplingValue);

                    iqcItemsToInsert.Add(new WmsPurIqcItem
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = context.TenantId,
                        OrgId = context.OrgId,
                        CreatedBy = context.UserId,
                        CreatedAt = now,
                        UpdatedBy = context.UserId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        HeaderId = iqcHeaderId,
                        LineId = iqcLineId,
                        Sort = itemSort++,
                        MaterialId = rcvLine.MaterialId,
                        InspectItemId = cfg.InspectItemId,
                        InspectItemCode = qItem?.Code ?? string.Empty,
                        InspectItemName = qItem?.Name ?? string.Empty,
                        Kind = qItem?.Kind ?? InspectItemKinds.Count,
                        SamplingMode = cfg.SamplingMode,
                        SamplingValue = cfg.SamplingValue,
                        SampleQty = sampleQty,
                        StdValue = qItem?.StdValue,
                        Upper = qItem?.Upper,
                        Lower = qItem?.Lower,
                        Result = PurchaseIqcItemResults.Pending
                    });
                }
            }

            foreach (var bc in doc.GetBarcodesForLine(rcvLine.Id))
            {
                iqcBarcodesToInsert.Add(new WmsPurIqcBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    HeaderId = iqcHeaderId,
                    LineId = iqcLineId,
                    Sort = bcSort++,
                    Version = 1,
                    Progress = DocProgresses.NotStarted,
                    BarcodeId = bc.BarcodeId,
                    BarcodeCode = bc.BarcodeCode,
                    ContainerId = bc.ContainerId,
                    ContainerCode = bc.ContainerCode,
                    MaterialId = bc.MaterialId,
                    LotNo = bc.LotNo,
                    Qty = bc.Qty,
                    WarehouseId = bc.WarehouseId,
                    LocationId = bc.LocationId,
                    Remark = bc.Remark
                });
            }

            await db.Updateable<WmsPurReceiveLine>()
                .SetColumns(l => new WmsPurReceiveLine
                {
                    HasIqc = true,
                    IqcId = iqcHeaderId,
                    IqcLineId = iqcLineId,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == rcvLine.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            rcvLine.ExtraFields["has_iqc"] = true;
            rcvLine.ExtraFields["iqc_id"] = iqcHeaderId;
            rcvLine.ExtraFields["iqc_line_id"] = iqcLineId;

            linksToInsert.Add(new LcDocLink
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now,
                IsDeleted = false,
                FromPage = PurchaseDocTypes.Receive,
                FromId = doc.Id,
                FromLineId = rcvLine.Id,
                ToPage = PurchaseDocTypes.Iqc,
                ToId = iqcHeaderId,
                ToLineId = iqcLineId,
                Qty = rcvLine.Qty,
                Action = "autoPush",
                IsActive = true
            });
        }

        await db.Insertable(iqcLinesToInsert).ExecuteCommandAsync(ct);
        if (iqcItemsToInsert.Count > 0)
        {
            await db.Insertable(iqcItemsToInsert).ExecuteCommandAsync(ct);
        }
        if (iqcBarcodesToInsert.Count > 0)
        {
            await db.Insertable(iqcBarcodesToInsert).ExecuteCommandAsync(ct);
        }
        if (linksToInsert.Count > 0 && db.DbMaintenance.IsAnyTable("lc_doc_link", false))
        {
            await db.Insertable(linksToInsert).ExecuteCommandAsync(ct);
        }

        context.Items["GeneratedIqcId"] = iqcHeaderId;
        context.Items["GeneratedIqcDocNo"] = iqcDocNo;
    }

    private async Task HandleAfterUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (context.Items.TryGetValue(LinkedDraftIqcIdsKey, out var rawIds) && rawIds is List<long> draftIqcIds && draftIqcIds.Count > 0)
        {
            await db.Updateable<WmsPurIqcItem>()
                .SetColumns(i => new WmsPurIqcItem { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(i => draftIqcIds.Contains(i.HeaderId) && i.TenantId == context.TenantId && !i.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<WmsPurIqcBarcode>()
                .SetColumns(b => new WmsPurIqcBarcode { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(b => draftIqcIds.Contains(b.HeaderId) && b.TenantId == context.TenantId && !b.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<WmsPurIqcLine>()
                .SetColumns(l => new WmsPurIqcLine { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(l => draftIqcIds.Contains(l.HeaderId) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<WmsPurIqcHeader>()
                .SetColumns(h => new WmsPurIqcHeader { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(h => draftIqcIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                .ExecuteCommandAsync(ct);

            if (db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { IsActive = false, IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                    .Where(l => l.TenantId == context.TenantId && l.FromPage == PurchaseDocTypes.Receive && l.FromId == doc.Id && l.ToPage == PurchaseDocTypes.Iqc && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        foreach (var line in doc.Lines)
        {
            line.ReceivedQty = 0m;
            line.ExecutedQty = 0m;
            line.QualifiedQty = 0m;
            line.UnqualifiedQty = 0m;
            line.Progress = DocProgresses.NotStarted;
            line.ExtraFields["has_iqc"] = false;
            line.ExtraFields["iqc_id"] = null;
            line.ExtraFields["iqc_line_id"] = null;
            line.ExtraFields["iqc_conclusion"] = null;
        }
        doc.Progress = DocProgresses.NotStarted;

        await db.Updateable<WmsPurReceiveLine>()
            .SetColumns(l => new WmsPurReceiveLine
            {
                HasIqc = false,
                IqcId = null,
                IqcLineId = null,
                IqcConclusion = null,
                QualifiedQty = 0m,
                UnqualifiedQty = 0m,
                ReceivedQty = 0m,
                ExecutedQty = 0m,
                Progress = DocProgresses.NotStarted,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .ExecuteCommandAsync(ct);

        await db.Updateable<WmsPurReceiveHeader>()
            .SetColumns(h => new WmsPurReceiveHeader
            {
                Progress = DocProgresses.NotStarted,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }
}

/// <summary>
/// 扩展点 2：来料检验单（<c>pur_iqc</c>）审核后回写暂收行合格/不合格数及条码质量状态；
/// 反审核时若已被检验入库引用则 422 拦截，否则恢复暂收行质量统计与条码质量状态。
/// </summary>
public sealed class IqcSyncReceiveExtension(
    IDbLockManager dbLockManager,
    IBarcodePostingApplier barcodeApplier,
    IInventoryPostingKernel? postingKernel = null,
    ITaskService? taskService = null,
    ISerialNumberGenerator? serialGenerator = null,
    IInspectPlanService? inspectPlanService = null,
    ISamplingEngine? samplingEngine = null,
    IQmNcService? ncService = null,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => PurchaseExtensionCodes.IqcSyncReceive;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action != DocAction.Unaudit)
        {
            return;
        }

        var db = context.Db;
        var doc = context.Document;
        if (db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false))
        {
            var hasDisposedReview = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.TenantId == context.TenantId
                         && !r.IsDeleted
                         && r.IqcId == doc.Id
                         && r.Status == NonconformingReviewStatuses.Disposed)
                .AnyAsync(ct);

            if (hasDisposedReview)
            {
                throw new BizException("来料检验单关联的不合格品已完成评审处置，禁止反审核", 422, 422);
            }
        }

        var iqcLines = await db.Queryable<WmsPurIqcLine>()
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .ToListAsync(ct);

        if (iqcLines.Any(l => l.ExecutedQty > 0m || l.ReturnedQty > 0m))
        {
            throw new BizException("来料检验单已有后续检验入库或退货记录，禁止反审核", 422, 422);
        }

        var lineIds = iqcLines.Select(l => l.Id).ToList();
        if (lineIds.Count == 0)
        {
            return;
        }

        var hasReceiptRef = await db.Queryable<WmsPurReceiptLine>()
            .Where(r => r.TenantId == context.TenantId
                     && !r.IsDeleted
                     && ((r.IqcLineId != null && lineIds.Contains(r.IqcLineId.Value))
                         || (r.SourcePage == PurchaseDocTypes.Iqc && r.SourceLineId != null && lineIds.Contains(r.SourceLineId.Value))))
            .AnyAsync(ct);

        if (hasReceiptRef)
        {
            throw new BizException("来料检验单已被检验入库单引用，禁止反审核", 422, 422);
        }

        var hasReturnRef = await db.Queryable<WmsPurReturnLine>()
            .Where(r => r.TenantId == context.TenantId
                     && !r.IsDeleted
                     && r.SourcePage == PurchaseDocTypes.Iqc
                     && r.SourceLineId != null
                     && lineIds.Contains(r.SourceLineId.Value))
            .AnyAsync(ct);

        if (hasReturnRef)
        {
            throw new BizException("来料检验单已被采购退货单引用，禁止反审核", 422, 422);
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Save)
        {
            await HandleAfterSaveAsync(context, ct);
        }
        else if (context.Action == DocAction.Audit)
        {
            await HandleAfterAuditAsync(context, ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await HandleAfterUnauditAsync(context, ct);
        }
    }

    private async Task HandleAfterSaveAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        if (doc.Id <= 0 || doc.Lines.Count == 0 || inspectPlanService is null)
        {
            return;
        }

        if (PurchaseGateHelper.ReadLong(doc.ExtraFields, "inspect_plan_id") is > 0)
        {
            return;
        }

        var db = context.Db;
        var hasExistingItems = await db.Queryable<WmsPurIqcItem>()
            .AnyAsync(i => i.HeaderId == doc.Id && i.TenantId == context.TenantId && !i.IsDeleted, ct);
        if (hasExistingItems)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var resolvedPairs = new List<(DocumentLine Line, ResolvedInspectPlanDto Plan, SamplingCalculateResult? Sampling)>();
        foreach (var line in doc.Lines)
        {
            var (plan, sampling) = await PurchaseExtensionHelper.ResolveIqcPlanAndSamplingAsync(
                inspectPlanService,
                samplingEngine,
                db,
                line.MaterialId,
                doc.PartnerId,
                line.Qty,
                now,
                ct);
            if (plan is not null)
            {
                resolvedPairs.Add((line, plan, sampling));
            }
        }

        if (resolvedPairs.Count == 0)
        {
            return;
        }

        var primary = resolvedPairs[0];
        decimal? totalSampleQty = null;
        var itemsToInsert = new List<WmsPurIqcItem>();

        foreach (var (line, plan, sampling) in resolvedPairs)
        {
            var lineSampleQty = PurchaseExtensionHelper.ComputePlanLineSampleQty(plan, sampling, line.Qty);
            if (lineSampleQty.HasValue)
            {
                totalSampleQty = (totalSampleQty ?? 0m) + lineSampleQty.Value;
                await db.Updateable<WmsPurIqcLine>()
                    .SetColumns(l => new WmsPurIqcLine
                    {
                        InspectQty = lineSampleQty.Value,
                        UpdatedBy = context.UserId,
                        UpdatedAt = now
                    })
                    .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
                line.ExtraFields["inspect_qty"] = lineSampleQty.Value;
            }

            if (plan.Items.Count > 0)
            {
                itemsToInsert.AddRange(PurchaseExtensionHelper.BuildIqcItemsFromPlan(
                    context.TenantId,
                    context.OrgId,
                    context.UserId,
                    doc.Id,
                    line.Id,
                    line.MaterialId,
                    line.Qty,
                    plan,
                    sampling,
                    now));
            }
        }

        if (itemsToInsert.Count > 0)
        {
            await db.Insertable(itemsToInsert).ExecuteCommandAsync(ct);
        }

        var samplingMode = primary.Sampling?.SamplingMode ?? primary.Plan.SamplingMode;
        var aqlCodeLetter = primary.Sampling?.CodeLetter;
        var aqlAc = primary.Sampling?.Ac;
        var aqlRe = primary.Sampling?.Re;
        var aqlSeverity = primary.Sampling?.Severity;
        await db.Updateable<WmsPurIqcHeader>()
            .SetColumns(h => new WmsPurIqcHeader
            {
                InspectPlanId = primary.Plan.PlanId,
                InspectPlanCode = primary.Plan.PlanCode,
                InspectPlanVersion = primary.Plan.Version,
                SamplingMode = samplingMode,
                SampleQty = totalSampleQty,
                AqlCodeLetter = aqlCodeLetter,
                AqlAc = aqlAc,
                AqlRe = aqlRe,
                AqlSeverity = aqlSeverity,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        doc.ExtraFields["inspect_plan_id"] = primary.Plan.PlanId;
        doc.ExtraFields["inspect_plan_code"] = primary.Plan.PlanCode;
        doc.ExtraFields["inspect_plan_version"] = primary.Plan.Version;
        doc.ExtraFields["sampling_mode"] = samplingMode;
        doc.ExtraFields["sample_qty"] = totalSampleQty;
        doc.ExtraFields["aql_code_letter"] = aqlCodeLetter;
        doc.ExtraFields["aql_ac"] = aqlAc;
        doc.ExtraFields["aql_re"] = aqlRe;
        doc.ExtraFields["aql_severity"] = aqlSeverity;
    }

    private async Task HandleAfterAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var totalQual = doc.Lines.Sum(l => l.QualifiedQty);
        var totalUnqual = doc.Lines.Sum(l => l.UnqualifiedQty);
        var headerConclusion = ResolveConclusion(totalQual, totalUnqual);

        foreach (var line in doc.Lines)
        {
            var lineConclusion = ResolveConclusion(line.QualifiedQty, line.UnqualifiedQty);
            line.ExtraFields["conclusion"] = lineConclusion;
            await db.Updateable<WmsPurIqcLine>()
                .SetColumns(l => new WmsPurIqcLine
                {
                    Conclusion = lineConclusion,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }

        doc.ExtraFields["conclusion"] = headerConclusion;
        await db.Updateable<WmsPurIqcHeader>()
            .SetColumns(h => new WmsPurIqcHeader
            {
                Conclusion = headerConclusion,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        await SyncLinkedReceiveLinesAsync(db, context.TenantId, context.UserId, doc.Id, doc.Lines, now, ct);
        await ApplyBarcodeInspectionAsync(db, doc, context.Opinion, ct);
        await FreezeUnqualifiedAndCreateReviewsAsync(context, now, ct);
        await RecordIqcAqlResultsAsync(context, ct);
        if (totalUnqual > 0m)
        {
            await EnsureIqcNcCreatedAsync(context, now, ct);
        }
    }

    private async Task RecordIqcAqlResultsAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        if (samplingEngine is null || !context.Db.DbMaintenance.IsAnyTable("qm_aql_switch_state", false))
        {
            return;
        }

        var doc = context.Document;
        foreach (var grp in doc.Lines.Where(l => l.MaterialId > 0).GroupBy(l => l.MaterialId))
        {
            var passed = grp.All(l => l.UnqualifiedQty <= 0m);
            await samplingEngine.RecordInspectionResultAsync(new RecordInspectionResultRequest
            {
                Stage = QmsStages.Iqc,
                MaterialId = grp.Key,
                PartnerId = doc.PartnerId,
                Accepted = passed,
                DocNo = doc.DocNo
            }, ct);
        }
    }

    private async Task EnsureIqcNcCreatedAsync(
        DocumentExtensionContext context,
        DateTime now,
        CancellationToken ct)
    {
        var db = context.Db;
        if (ncService is null || !db.DbMaintenance.IsAnyTable("qm_nc", false))
        {
            return;
        }

        var doc = context.Document;
        var existingNc = await db.Queryable<QmNonconformance>()
            .Where(n => n.TenantId == context.TenantId
                     && !n.IsDeleted
                     && n.SourceDocPage == PurchaseDocTypes.Iqc
                     && n.SourceDocId == doc.Id)
            .OrderBy(n => n.Id)
            .FirstAsync(ct);

        long ncId;
        if (existingNc is not null)
        {
            ncId = existingNc.Id;
        }
        else
        {
            var createdNc = await ncService.CreateFromSourceAsync(new CreateNcFromSourceRequest
            {
                SourceStage = QmsNcSourceStages.Iqc,
                SourceDocPage = PurchaseDocTypes.Iqc,
                SourceDocId = doc.Id,
                OwnerUserId = context.UserId > 0 ? context.UserId : null
            }, ct);
            ncId = createdNc.Id;
        }

        doc.ExtraFields["nc_id"] = ncId;
        await db.Updateable<WmsPurIqcHeader>()
            .SetColumns(h => new WmsPurIqcHeader
            {
                NcId = ncId,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task HandleAfterUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ReleasePendingNonconformingReviewsAsync(context, now, ct);

        foreach (var line in doc.Lines)
        {
            line.ExtraFields["conclusion"] = PurchaseIqcConclusions.Pending;
            await db.Updateable<WmsPurIqcLine>()
                .SetColumns(l => new WmsPurIqcLine
                {
                    Conclusion = PurchaseIqcConclusions.Pending,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }

        doc.ExtraFields["conclusion"] = PurchaseIqcConclusions.Pending;
        await db.Updateable<WmsPurIqcHeader>()
            .SetColumns(h => new WmsPurIqcHeader
            {
                Conclusion = PurchaseIqcConclusions.Pending,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        await SyncLinkedReceiveLinesAsync(db, context.TenantId, context.UserId, doc.Id, doc.Lines, now, ct);
        await ReverseBarcodeInspectionAsync(db, doc, context.Opinion, ct);
    }

    private async Task SyncLinkedReceiveLinesAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        long iqcHeaderId,
        IReadOnlyList<DocumentLine> iqcDocLines,
        DateTime now,
        CancellationToken ct)
    {
        var dbIqcLines = await db.Queryable<WmsPurIqcLine>()
            .Where(l => l.HeaderId == iqcHeaderId && l.TenantId == tenantId && !l.IsDeleted)
            .ToListAsync(ct);

        var receiveLineIds = dbIqcLines
            .Select(l => l.ReceiveLineId ?? (string.Equals(l.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? l.SourceLineId : null))
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (receiveLineIds.Count == 0)
        {
            return;
        }

        await dbLockManager.LockRowsAsync(db, PurchaseTables.ReceiveLine, receiveLineIds, ct);

        foreach (var recLineId in receiveLineIds)
        {
            var auditedIqcLines = await db.Queryable<WmsPurIqcLine, WmsPurIqcHeader>((q, h) => q.HeaderId == h.Id)
                .Where((q, h) => q.TenantId == tenantId
                              && !q.IsDeleted
                              && !h.IsDeleted
                              && h.DocStatus == DocStatuses.Audited
                              && (q.ReceiveLineId == recLineId
                                  || (q.SourcePage == PurchaseDocTypes.Receive && q.SourceLineId == recLineId)))
                .Select((q, h) => new { q.QualifiedQty, q.UnqualifiedQty })
                .ToListAsync(ct);

            var qualSum = auditedIqcLines.Sum(x => x.QualifiedQty);
            var unqualSum = auditedIqcLines.Sum(x => x.UnqualifiedQty);
            string? conclusion = auditedIqcLines.Count == 0
                ? null
                : ResolveConclusion(qualSum, unqualSum);

            await db.Updateable<WmsPurReceiveLine>()
                .SetColumns(r => new WmsPurReceiveLine
                {
                    QualifiedQty = qualSum,
                    UnqualifiedQty = unqualSum,
                    IqcConclusion = conclusion,
                    UpdatedBy = userId,
                    UpdatedAt = now
                })
                .Where(r => r.Id == recLineId && r.TenantId == tenantId && !r.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task ApplyBarcodeInspectionAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        string? opinion,
        CancellationToken ct)
    {
        var cmds = new List<BarcodePostingCommand>();

        foreach (var line in doc.Lines)
        {
            var lineBarcodes = doc.GetBarcodesForLine(line.Id).ToList();
            if (lineBarcodes.Count == 0)
            {
                var receiveLineId = PurchaseGateHelper.ReadLong(line.ExtraFields, "receive_line_id")
                    ?? (string.Equals(line.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? line.SourceLineId : null);
                if (receiveLineId is > 0)
                {
                    var rcvBarcodes = await db.Queryable<WmsPurReceiveBarcode>()
                        .Where(b => b.LineId == receiveLineId.Value && b.TenantId == doc.TenantId && !b.IsDeleted && !b.IsReversed)
                        .OrderBy(b => b.Sort)
                        .ToListAsync(ct);
                    lineBarcodes = rcvBarcodes.Select(b => new DocumentBarcodeRecord
                    {
                        Id = b.Id,
                        HeaderId = b.HeaderId,
                        LineId = line.Id,
                        BarcodeId = b.BarcodeId,
                        BarcodeCode = b.BarcodeCode,
                        Qty = b.Qty
                    }).ToList();
                }
            }

            if (lineBarcodes.Count == 0)
            {
                continue;
            }

            var remainingQual = line.QualifiedQty;
            foreach (var bcRec in lineBarcodes)
            {
                var bcId = bcRec.BarcodeId;
                if (bcId is not > 0 && !string.IsNullOrWhiteSpace(bcRec.BarcodeCode))
                {
                    var bc = await db.Queryable<BcBarcode>()
                        .Where(b => b.Code == bcRec.BarcodeCode.Trim())
                        .Select(b => new { b.Id, b.Qty })
                        .FirstAsync(ct);
                    bcId = bc?.Id;
                }
                if (bcId is not > 0)
                {
                    continue;
                }

                var explicitQuality = PurchaseGateHelper.ReadString(bcRec.ExtraFields, "quality_status");
                string targetQuality;
                if (!string.IsNullOrWhiteSpace(explicitQuality) && BarcodeQualityStatuses.IsValid(explicitQuality))
                {
                    targetQuality = BarcodeQualityStatuses.Normalize(explicitQuality);
                }
                else if (line.UnqualifiedQty <= 0m)
                {
                    targetQuality = BarcodeQualityStatuses.Qualified;
                }
                else if (line.QualifiedQty <= 0m)
                {
                    targetQuality = BarcodeQualityStatuses.Unqualified;
                }
                else if (remainingQual > 0m)
                {
                    targetQuality = BarcodeQualityStatuses.Qualified;
                    remainingQual -= bcRec.Qty > 0m ? bcRec.Qty : 0m;
                }
                else
                {
                    targetQuality = BarcodeQualityStatuses.Unqualified;
                }

                cmds.Add(new BarcodePostingCommand(
                    BarcodeId: bcId.Value,
                    Action: BarcodePostingActions.Inspect,
                    DocPage: PurchaseDocTypes.Iqc,
                    DocId: doc.Id,
                    DocNo: doc.DocNo,
                    Qty: bcRec.Qty > 0m ? bcRec.Qty : null,
                    QualityStatus: targetQuality,
                    Remark: opinion ?? bcRec.Remark ?? doc.Remark));
            }
        }

        if (cmds.Count > 0)
        {
            await barcodeApplier.ApplyBatchAsync(cmds, ct);
        }
    }

    private async Task ReverseBarcodeInspectionAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        string? opinion,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("bc_barcode_log", false))
        {
            return;
        }

        var logs = await db.Queryable<BcBarcodeLog>()
            .Where(l => l.DocPage == PurchaseDocTypes.Iqc && l.DocId == doc.Id && l.Action == BarcodeActions.Inspect)
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        if (logs.Count == 0)
        {
            return;
        }

        var latestByBc = logs.GroupBy(l => l.BarcodeId).ToDictionary(g => g.Key, g => g.First());
        var bcIds = latestByBc.Keys.OrderBy(id => id).ToList();
        var currentBarcodes = (await db.Queryable<BcBarcode>()
                .Where(b => bcIds.Contains(b.Id))
                .ToListAsync(ct))
            .ToDictionary(b => b.Id);

        var cmds = new List<BarcodePostingCommand>(bcIds.Count);
        foreach (var bcId in bcIds)
        {
            if (!currentBarcodes.TryGetValue(bcId, out var cur))
            {
                continue;
            }
            var log = latestByBc[bcId];
            cmds.Add(new BarcodePostingCommand(
                BarcodeId: bcId,
                Action: BarcodePostingActions.Reverse,
                DocPage: PurchaseDocTypes.Iqc,
                DocId: doc.Id,
                DocNo: doc.DocNo,
                RestoreFlowStatus: cur.FlowStatus,
                RestoreQualityStatus: log.FromQualityStatus ?? BarcodeQualityStatuses.Uninspected,
                RestoreWarehouseId: cur.WarehouseId,
                RestoreLocationId: cur.LocationId,
                RestoreContainerId: cur.ContainerId,
                Remark: opinion ?? $"反审核来料检验单 {doc.DocNo}"));
        }

        if (cmds.Count > 0)
        {
            await barcodeApplier.ApplyBatchAsync(cmds, ct);
        }
    }

    private static string ResolveConclusion(decimal qualifiedQty, decimal unqualifiedQty)
    {
        if (qualifiedQty > 0m && unqualifiedQty <= 0m) return PurchaseIqcConclusions.Qualified;
        if (unqualifiedQty > 0m && qualifiedQty <= 0m) return PurchaseIqcConclusions.Unqualified;
        if (qualifiedQty > 0m && unqualifiedQty > 0m) return PurchaseIqcConclusions.PartialQualified;
        return PurchaseIqcConclusions.Pending;
    }

    private async Task FreezeUnqualifiedAndCreateReviewsAsync(
        DocumentExtensionContext context,
        DateTime now,
        CancellationToken ct)
    {
        if (postingKernel is null)
        {
            return;
        }

        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false))
        {
            return;
        }

        var doc = context.Document;
        var unqualLines = doc.Lines.Where(l => l.UnqualifiedQty > 0m).ToList();
        if (unqualLines.Count == 0)
        {
            return;
        }

        var existingLineIds = (await db.Queryable<QmNonconformingReview>()
                .Where(r => r.TenantId == context.TenantId
                         && !r.IsDeleted
                         && r.IqcId == doc.Id
                         && r.Status != NonconformingReviewStatuses.Cancelled)
                .Select(r => r.IqcLineId)
                .ToListAsync(ct))
            .ToHashSet();

        var matIds = unqualLines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id) && !m.IsDeleted).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        long? fallbackWhId = null;
        var fallbackLocByWh = new Dictionary<long, long>();

        async Task<(long WarehouseId, long LocationId)> ResolveFreezeWhLocAsync(DocumentLine line)
        {
            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            if (whId <= 0)
            {
                fallbackWhId ??= await db.Queryable<MdWarehouse>()
                    .Where(w => w.TenantId == context.TenantId && !w.IsDeleted && w.Status == MasterDataStatus.Enabled)
                    .OrderBy(w => w.Id)
                    .Select(w => w.Id)
                    .FirstAsync(ct);
                whId = fallbackWhId.Value;
            }

            if (whId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行存在不合格数量，请先指定仓库后再审核触发质量冻结", 422, 422);
            }

            var locId = line.LocationId ?? 0;
            if (locId <= 0)
            {
                if (!fallbackLocByWh.TryGetValue(whId, out locId))
                {
                    locId = await db.Queryable<MdLocation>()
                        .Where(l => l.TenantId == context.TenantId && l.WarehouseId == whId && !l.IsDeleted && l.Status == MasterDataStatus.Enabled)
                        .OrderBy(l => l.Id)
                        .Select(l => l.Id)
                        .FirstAsync(ct);
                    fallbackLocByWh[whId] = locId;
                }
            }

            if (locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行对应仓库尚未设置有效库位，无法将不合格品转入质量冻结区", 422, 422);
            }

            return (whId, locId);
        }

        var inspectorId = PurchaseGateHelper.ReadLong(doc.ExtraFields, "inspector_id");
        var assigneeId = inspectorId is > 0 ? inspectorId.Value : context.UserId;
        var headerDefectDesc = PurchaseGateHelper.ReadString(doc.ExtraFields, "defect_desc");

        foreach (var line in unqualLines)
        {
            if (existingLineIds.Contains(line.Id))
            {
                continue;
            }

            var (whId, locId) = await ResolveFreezeWhLocAsync(line);
            var lotNo = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var defectDesc = PurchaseGateHelper.ReadString(line.ExtraFields, "defect_desc")
                ?? headerDefectDesc
                ?? line.Remark
                ?? "来料检验判定不合格";

            var dim = new InventoryDimensionKey(line.MaterialId, whId, locId, lotNo);
            var freezeBatch = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:iqc_unqualified_freeze:{line.Id}:{Guid.NewGuid():N}",
                SourcePage = doc.DocType,
                SourceId = doc.Id,
                SourceNo = doc.DocNo,
                Action = "iqc_freeze",
                Remark = $"来料检验 {doc.DocNo} 不合格自动进入质量冻结区：{defectDesc}",
                Commands =
                [
                    PostingCommand.In(
                        dim,
                        line.UnqualifiedQty,
                        InventoryChangeTypes.InspectInbound,
                        lockReason: InventoryLockReasons.QcUnqualified,
                        detailReason: $"来料检验 {doc.DocNo} 不合格自动质量冻结",
                        sourceLineId: line.Id,
                        qualityStatus: BarcodeQualityStatuses.Unqualified,
                        remark: defectDesc)
                ]
            }, ct);

            var lockId = freezeBatch.CommandResults.FirstOrDefault()?.LockId;
            var reviewNo = serialGenerator is not null
                ? await serialGenerator.NextAsync(
                    context.TenantId,
                    QualityNumberRules.NonconformingReview,
                    async (candidate, token) => await db.Queryable<QmNonconformingReview>()
                        .AnyAsync(r => r.TenantId == context.TenantId && r.ReviewNo == candidate && !r.IsDeleted, token),
                    QualityNumberRules.DefaultPattern,
                    ct)
                : $"MRB-{now:yyyyMMdd}-{SnowFlakeSingle.Instance.NextId() % 100000:D5}";

            var review = new QmNonconformingReview
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                ReviewNo = reviewNo,
                IqcId = doc.Id,
                IqcLineId = line.Id,
                IqcDocNo = doc.DocNo,
                PartnerId = doc.PartnerId,
                MaterialId = line.MaterialId,
                UomId = line.UomId,
                WarehouseId = whId,
                LocationId = locId,
                LotNo = lotNo,
                Qty = line.UnqualifiedQty,
                FreezePostingId = freezeBatch.PostingId,
                LockId = lockId,
                DefectDesc = defectDesc,
                Status = NonconformingReviewStatuses.Pending,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            };

            await db.Insertable(review).ExecuteCommandAsync(ct);

            if (taskService is not null && assigneeId > 0)
            {
                matMap.TryGetValue(line.MaterialId, out var mat);
                var matLabel = mat is not null ? $"{mat.Code} {mat.Name}" : $"物料 #{line.MaterialId}";
                var createdTask = await taskService.CreateAsync(new TaskCreateRequest
                {
                    Type = "mrb_review",
                    Title = $"不合格品评审：{doc.DocNo}（{matLabel} × {line.UnqualifiedQty:0.##}）",
                    Content = $"来料检验单 {doc.DocNo} 存在不合格数量 {line.UnqualifiedQty:0.##}，已自动进入质量冻结区，请评审选择退货、让步接收或报废。原因：{defectDesc}",
                    LinkPage = "/quality/nonconforming",
                    LinkId = review.Id,
                    AssigneeType = TaskAssigneeTypes.User,
                    AssigneeId = assigneeId,
                    SourceType = "qm_nonconforming_review",
                    SourceId = review.Id,
                    ReporterId = context.UserId
                }, ct);

                await db.Updateable<QmNonconformingReview>()
                    .SetColumns(r => new QmNonconformingReview { TaskId = createdTask.Id, UpdatedAt = now })
                    .Where(r => r.Id == review.Id)
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private async Task ReleasePendingNonconformingReviewsAsync(
        DocumentExtensionContext context,
        DateTime now,
        CancellationToken ct)
    {
        if (postingKernel is null)
        {
            return;
        }

        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false))
        {
            return;
        }

        var doc = context.Document;
        var pendingReviews = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == context.TenantId
                     && !r.IsDeleted
                     && r.IqcId == doc.Id
                     && r.Status == NonconformingReviewStatuses.Pending)
            .ToListAsync(ct);

        if (pendingReviews.Count == 0)
        {
            return;
        }

        foreach (var review in pendingReviews)
        {
            long? releasePostingId = null;
            if (review.FreezePostingId > 0)
            {
                var origPosting = await db.Queryable<InvPosting>()
                    .Where(p => p.Id == review.FreezePostingId)
                    .Select(p => new { p.Id, p.IsReversed })
                    .FirstAsync(ct);

                if (origPosting is { IsReversed: false })
                {
                    var rev = await postingKernel.PostAsync(new PostingBatchRequest
                    {
                        IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:iqc_unqual_unfreeze:{review.Id}:{Guid.NewGuid():N}",
                        SourcePage = doc.DocType,
                        SourceId = doc.Id,
                        SourceNo = doc.DocNo,
                        Action = "iqc_unaudit_unfreeze",
                        Remark = $"反审核来料检验单 {doc.DocNo} 自动冲销不合格冻结",
                        Commands =
                        [
                            PostingCommand.Reverse(review.FreezePostingId, $"反审核来料检验单 {doc.DocNo} 自动冲销不合格冻结")
                        ]
                    }, ct);
                    releasePostingId = rev.PostingId;
                }
            }

            await db.Updateable<QmNonconformingReview>()
                .SetColumns(r => new QmNonconformingReview
                {
                    Status = NonconformingReviewStatuses.Cancelled,
                    ReleasePostingId = releasePostingId ?? r.ReleasePostingId,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(r => r.Id == review.Id)
                .ExecuteCommandAsync(ct);

            if (taskService is not null)
            {
                await taskService.AutoCloseBySourceAsync(
                    "qm_nonconforming_review",
                    review.Id,
                    $"来料检验单 {doc.DocNo} 已反审核，评审待办自动关闭",
                    ct);
            }
        }
    }
}

/// <summary>
/// 扩展点 3：采购入库单 / 暂收入库单（<c>pur_receipt</c> / <c>pur_temp_receipt</c>）沿链路
/// <c>pur_iqc -&gt; pur_receive -&gt; pur_delivery -&gt; pur_order</c> 双向回写与订单自动关闭/恢复（<c>ext.pur_receipt_chain_writeback</c>）。
/// </summary>
public sealed class ReceiptChainWritebackExtension(
    IDbLockManager dbLockManager,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string ReversalMapKey = "PurReceipt.ChainReversalMap";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record UpstreamChain(
        long ReceiptLineId,
        decimal DeltaQty,
        long? IqcLineId,
        long? ReceiveLineId,
        long? DeliveryLineId,
        long? OrderLineId);

    public string Code => PurchaseExtensionCodes.ReceiptChainWriteback;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Unaudit or DocAction.Unexecute or DocAction.RevokeLine))
        {
            return;
        }

        var db = context.Db;
        var doc = context.Document;
        var isTemp = string.Equals(doc.DocType, PurchaseDocTypes.TempReceipt, StringComparison.OrdinalIgnoreCase);
        var targetLineIds = context.Action == DocAction.RevokeLine && context.LineId is > 0
            ? new List<long> { context.LineId.Value }
            : doc.Lines.Select(l => l.Id).ToList();

        if (targetLineIds.Count == 0)
        {
            return;
        }

        // 检查是否已有退货记录
        var hasReturnedInLines = doc.Lines
            .Where(l => targetLineIds.Contains(l.Id))
            .Any(l => l.ReturnedQty > 0m);

        var sourcePage = isTemp ? PurchaseDocTypes.TempReceipt : PurchaseDocTypes.Receipt;
        var hasReturnDoc = await db.Queryable<WmsPurReturnLine>()
            .Where(r => r.TenantId == context.TenantId
                     && !r.IsDeleted
                     && r.SourcePage == sourcePage
                     && r.SourceLineId != null
                     && targetLineIds.Contains(r.SourceLineId.Value))
            .AnyAsync(ct);

        if (hasReturnedInLines || hasReturnDoc)
        {
            throw new BizException("入库单已有采购退货记录，禁止反审核或撤销", 422, 422);
        }

        // 在内核清零 ExecutedQty 之前记录需要冲回的数量
        var reversalMap = new Dictionary<long, decimal>();
        if (isTemp)
        {
            var dbLines = await db.Queryable<WmsPurTempReceiptLine>()
                .Where(l => targetLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            foreach (var l in dbLines.Where(x => x.ChainWrittenBack))
            {
                reversalMap[l.Id] = l.ExecutedQty > 0m ? l.ExecutedQty : l.Qty;
            }
        }
        else
        {
            var dbLines = await db.Queryable<WmsPurReceiptLine>()
                .Where(l => targetLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            foreach (var l in dbLines.Where(x => x.ChainWrittenBack))
            {
                reversalMap[l.Id] = l.ExecutedQty > 0m ? l.ExecutedQty : l.Qty;
            }
        }

        context.Items[ReversalMapKey] = reversalMap;
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Audit)
        {
            await HandleForwardWritebackAsync(context, ct);
        }
        else if (context.Action is DocAction.Unaudit or DocAction.Unexecute or DocAction.RevokeLine)
        {
            await HandleReverseWritebackAsync(context, ct);
        }
    }

    private async Task HandleForwardWritebackAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var isTemp = string.Equals(doc.DocType, PurchaseDocTypes.TempReceipt, StringComparison.OrdinalIgnoreCase);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var alreadyWritten = await LoadChainWrittenBackFlagsAsync(db, context.TenantId, doc.Id, isTemp, ct);
        var chains = new List<UpstreamChain>();

        foreach (var line in doc.Lines)
        {
            if (alreadyWritten.TryGetValue(line.Id, out var done) && done)
            {
                continue;
            }

            if (line.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(line.SourcePage))
            {
                continue;
            }

            var delta = line.ExecutedQty > 0m ? line.ExecutedQty : line.Qty;
            if (delta <= 0m)
            {
                continue;
            }

            var chain = await ResolveChainAsync(db, context.TenantId, line.Id, delta, line.SourcePage, line.SourceLineId.Value, ct);
            chains.Add(chain);
        }

        var isConcession = !isTemp && string.Equals(
            PurchaseGateHelper.ReadString(doc.ExtraFields, "receipt_path"),
            "concession",
            StringComparison.OrdinalIgnoreCase);

        if (chains.Count > 0)
        {
            await ApplyChainDeltasAsync(db, context.TenantId, context.UserId, doc.DocType, doc.Id, chains, isReverse: false, now, ct, skipIqcLineUpdate: isConcession);
        }

        // 标记已回写（同时同步内存 ExtraFields，以兼容 AutoAudit 随后的 UpdateExecutionStateAsync）
        var lineIdsToMark = doc.Lines
            .Where(l => !alreadyWritten.GetValueOrDefault(l.Id))
            .Select(l => l.Id)
            .ToList();

        if (lineIdsToMark.Count > 0)
        {
            await SetChainWrittenBackFlagAsync(db, context.TenantId, context.UserId, lineIdsToMark, isTemp, true, now, ct);
            foreach (var l in doc.Lines.Where(l => lineIdsToMark.Contains(l.Id)))
            {
                l.ExtraFields["chain_written_back"] = true;
            }
        }
    }

    private async Task HandleReverseWritebackAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        if (!context.Items.TryGetValue(ReversalMapKey, out var raw)
            || raw is not Dictionary<long, decimal> reversalMap
            || reversalMap.Count == 0)
        {
            return;
        }

        var db = context.Db;
        var doc = context.Document;
        var isTemp = string.Equals(doc.DocType, PurchaseDocTypes.TempReceipt, StringComparison.OrdinalIgnoreCase);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var chains = new List<UpstreamChain>();
        foreach (var line in doc.Lines)
        {
            if (!reversalMap.TryGetValue(line.Id, out var delta) || delta <= 0m)
            {
                continue;
            }

            if (line.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(line.SourcePage))
            {
                continue;
            }

            var chain = await ResolveChainAsync(db, context.TenantId, line.Id, delta, line.SourcePage, line.SourceLineId.Value, ct);
            chains.Add(chain);
        }

        var isConcession = !isTemp && string.Equals(
            PurchaseGateHelper.ReadString(doc.ExtraFields, "receipt_path"),
            "concession",
            StringComparison.OrdinalIgnoreCase);

        if (chains.Count > 0)
        {
            await ApplyChainDeltasAsync(db, context.TenantId, context.UserId, doc.DocType, doc.Id, chains, isReverse: true, now, ct, skipIqcLineUpdate: isConcession);
        }

        var reversedIds = reversalMap.Keys.ToList();
        await SetChainWrittenBackFlagAsync(db, context.TenantId, context.UserId, reversedIds, isTemp, false, now, ct);
        foreach (var l in doc.Lines.Where(l => reversedIds.Contains(l.Id)))
        {
            l.ExtraFields["chain_written_back"] = false;
        }
    }

    private async Task<UpstreamChain> ResolveChainAsync(
        ISqlSugarClient db,
        long tenantId,
        long receiptLineId,
        decimal deltaQty,
        string sourcePage,
        long sourceLineId,
        CancellationToken ct)
    {
        long? iqcLineId = null;
        long? receiveLineId = null;
        long? deliveryLineId = null;
        long? orderLineId = null;

        var curPage = sourcePage.Trim().ToLowerInvariant();
        var curId = sourceLineId;

        for (var hop = 0; hop < 4; hop++)
        {
            switch (curPage)
            {
                case PurchaseDocTypes.Iqc:
                {
                    iqcLineId ??= curId;
                    var iqcLine = await db.Queryable<WmsPurIqcLine>()
                        .Where(q => q.Id == curId && q.TenantId == tenantId && !q.IsDeleted)
                        .FirstAsync(ct);
                    if (iqcLine is null) return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
                    var nextRec = iqcLine.ReceiveLineId ?? (string.Equals(iqcLine.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? iqcLine.SourceLineId : null);
                    if (nextRec is > 0)
                    {
                        curPage = PurchaseDocTypes.Receive;
                        curId = nextRec.Value;
                    }
                    else if (iqcLine.SourceLineId is > 0 && !string.IsNullOrWhiteSpace(iqcLine.SourcePage))
                    {
                        curPage = iqcLine.SourcePage.Trim().ToLowerInvariant();
                        curId = iqcLine.SourceLineId.Value;
                    }
                    else
                    {
                        return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
                    }
                    break;
                }

                case PurchaseDocTypes.Receive:
                {
                    receiveLineId ??= curId;
                    var rcvLine = await db.Queryable<WmsPurReceiveLine>()
                        .Where(r => r.Id == curId && r.TenantId == tenantId && !r.IsDeleted)
                        .FirstAsync(ct);
                    if (rcvLine?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(rcvLine.SourcePage))
                    {
                        return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
                    }
                    curPage = rcvLine.SourcePage.Trim().ToLowerInvariant();
                    curId = rcvLine.SourceLineId.Value;
                    break;
                }

                case PurchaseDocTypes.Delivery:
                {
                    deliveryLineId ??= curId;
                    var dlvLine = await db.Queryable<WmsPurDeliveryLine>()
                        .Where(d => d.Id == curId && d.TenantId == tenantId && !d.IsDeleted)
                        .FirstAsync(ct);
                    if (dlvLine?.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(dlvLine.SourcePage))
                    {
                        return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
                    }
                    curPage = dlvLine.SourcePage.Trim().ToLowerInvariant();
                    curId = dlvLine.SourceLineId.Value;
                    break;
                }

                case PurchaseDocTypes.Order:
                {
                    orderLineId ??= curId;
                    return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
                }

                default:
                    return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
            }
        }

        return new(receiptLineId, deltaQty, iqcLineId, receiveLineId, deliveryLineId, orderLineId);
    }

    private static List<(string TargetPage, long TargetLineId)> BuildCandidateTargets(
        string stagePage,
        UpstreamChain chain,
        string targetDocType)
    {
        var list = new List<(string, long)>(4);
        switch (stagePage)
        {
            case PurchaseDocTypes.Iqc:
                list.Add((targetDocType, chain.ReceiptLineId));
                break;

            case PurchaseDocTypes.Receive:
                if (chain.IqcLineId is > 0) list.Add((PurchaseDocTypes.Iqc, chain.IqcLineId.Value));
                list.Add((targetDocType, chain.ReceiptLineId));
                break;

            case PurchaseDocTypes.Delivery:
                if (chain.ReceiveLineId is > 0) list.Add((PurchaseDocTypes.Receive, chain.ReceiveLineId.Value));
                if (chain.IqcLineId is > 0) list.Add((PurchaseDocTypes.Iqc, chain.IqcLineId.Value));
                list.Add((targetDocType, chain.ReceiptLineId));
                break;

            case PurchaseDocTypes.Order:
                if (chain.DeliveryLineId is > 0) list.Add((PurchaseDocTypes.Delivery, chain.DeliveryLineId.Value));
                if (chain.ReceiveLineId is > 0) list.Add((PurchaseDocTypes.Receive, chain.ReceiveLineId.Value));
                if (chain.IqcLineId is > 0) list.Add((PurchaseDocTypes.Iqc, chain.IqcLineId.Value));
                list.Add((targetDocType, chain.ReceiptLineId));
                break;
        }
        return list;
    }

    private static void AppendChainWritebackEntries(
        List<PurchaseExtensionHelper.ChainWritebackEntry> entries,
        string stagePage,
        long headerId,
        long lineId,
        decimal oldVal,
        decimal newVal,
        IReadOnlyList<UpstreamChain> matchingChains,
        string targetDocType)
    {
        var totalActualDelta = newVal - oldVal;
        if (totalActualDelta == 0m || matchingChains.Count == 0)
        {
            return;
        }

        if (matchingChains.Count == 1)
        {
            entries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                headerId,
                lineId,
                "executed_qty",
                oldVal,
                newVal,
                BuildCandidateTargets(stagePage, matchingChains[0], targetDocType)));
            return;
        }

        var sumChainQty = matchingChains.Sum(c => Math.Abs(c.DeltaQty));
        var cur = oldVal;
        for (var i = 0; i < matchingChains.Count; i++)
        {
            var chain = matchingChains[i];
            var next = i == matchingChains.Count - 1
                ? newVal
                : sumChainQty > 0m
                    ? cur + totalActualDelta * (Math.Abs(chain.DeltaQty) / sumChainQty)
                    : cur;
            entries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                headerId,
                lineId,
                "executed_qty",
                cur,
                next,
                BuildCandidateTargets(stagePage, chain, targetDocType)));
            cur = next;
        }
    }

    private async Task ApplyChainDeltasAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        string targetDocType,
        long targetDocId,
        List<UpstreamChain> chains,
        bool isReverse,
        DateTime now,
        CancellationToken ct,
        bool skipIqcLineUpdate = false)
    {
        var sign = isReverse ? -1m : 1m;

        // 1. 回写 pur_iqc（让步接收不回写合格池 ExecutedQty）
        var iqcDeltas = skipIqcLineUpdate
            ? new Dictionary<long, decimal>()
            : chains.Where(c => c.IqcLineId is > 0)
                .GroupBy(c => c.IqcLineId!.Value)
                .OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.DeltaQty) * sign);

        if (iqcDeltas.Count > 0)
        {
            var ids = iqcDeltas.Keys.ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.IqcLine, ids, ct);
            var lines = await db.Queryable<WmsPurIqcLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var touchedHeaderIds = new HashSet<long>();
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(lines.Count);
            foreach (var l in lines)
            {
                var oldVal = l.ExecutedQty;
                l.ExecutedQty = Math.Max(0m, l.ExecutedQty + iqcDeltas[l.Id]);
                l.Progress = PurchaseExtensionHelper.ComputeLineProgress(l.Qty, l.ExecutedQty);
                l.UpdatedBy = userId;
                l.UpdatedAt = now;
                await db.Updateable(l)
                    .UpdateColumns(x => new { x.ExecutedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                touchedHeaderIds.Add(l.HeaderId);
                AppendChainWritebackEntries(
                    wbEntries, PurchaseDocTypes.Iqc, l.HeaderId, l.Id, oldVal, l.ExecutedQty,
                    chains.Where(c => c.IqcLineId == l.Id).ToList(), targetDocType);
            }

            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, tenantId, userId, PurchaseDocTypes.Iqc, wbEntries, now, ct, targetDocType, targetDocId);

            foreach (var hid in touchedHeaderIds.OrderBy(x => x))
            {
                var allLines = await db.Queryable<WmsPurIqcLine>()
                    .Where(l => l.HeaderId == hid && l.TenantId == tenantId && !l.IsDeleted)
                    .ToListAsync(ct);
                var progress = PurchaseExtensionHelper.ComputeHeaderProgress(allLines);
                await db.Updateable<WmsPurIqcHeader>()
                    .SetColumns(h => new WmsPurIqcHeader { Progress = progress, UpdatedBy = userId, UpdatedAt = now })
                    .Where(h => h.Id == hid && h.TenantId == tenantId && !h.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        // 2. 回写 pur_receive
        var recDeltas = chains.Where(c => c.ReceiveLineId is > 0)
            .GroupBy(c => c.ReceiveLineId!.Value)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DeltaQty) * sign);

        if (recDeltas.Count > 0)
        {
            var ids = recDeltas.Keys.ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.ReceiveLine, ids, ct);
            var lines = await db.Queryable<WmsPurReceiveLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var touchedHeaderIds = new HashSet<long>();
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(lines.Count);
            foreach (var l in lines)
            {
                var oldVal = l.ExecutedQty;
                l.ExecutedQty = Math.Max(0m, l.ExecutedQty + recDeltas[l.Id]);
                l.ReceivedQty = Math.Max(l.ReceivedQty, l.ExecutedQty);
                l.Progress = PurchaseExtensionHelper.ComputeLineProgress(l.Qty, l.ExecutedQty);
                l.UpdatedBy = userId;
                l.UpdatedAt = now;
                await db.Updateable(l)
                    .UpdateColumns(x => new { x.ExecutedQty, x.ReceivedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                touchedHeaderIds.Add(l.HeaderId);
                AppendChainWritebackEntries(
                    wbEntries, PurchaseDocTypes.Receive, l.HeaderId, l.Id, oldVal, l.ExecutedQty,
                    chains.Where(c => c.ReceiveLineId == l.Id).ToList(), targetDocType);
            }

            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, tenantId, userId, PurchaseDocTypes.Receive, wbEntries, now, ct, targetDocType, targetDocId);

            foreach (var hid in touchedHeaderIds.OrderBy(x => x))
            {
                var allLines = await db.Queryable<WmsPurReceiveLine>()
                    .Where(l => l.HeaderId == hid && l.TenantId == tenantId && !l.IsDeleted)
                    .ToListAsync(ct);
                var progress = PurchaseExtensionHelper.ComputeHeaderProgress(allLines);
                await db.Updateable<WmsPurReceiveHeader>()
                    .SetColumns(h => new WmsPurReceiveHeader { Progress = progress, UpdatedBy = userId, UpdatedAt = now })
                    .Where(h => h.Id == hid && h.TenantId == tenantId && !h.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        // 3. 回写 pur_delivery
        var dlvDeltas = chains.Where(c => c.DeliveryLineId is > 0)
            .GroupBy(c => c.DeliveryLineId!.Value)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DeltaQty) * sign);

        if (dlvDeltas.Count > 0)
        {
            var ids = dlvDeltas.Keys.ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.DeliveryLine, ids, ct);
            var lines = await db.Queryable<WmsPurDeliveryLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var touchedHeaderIds = new HashSet<long>();
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(lines.Count);
            foreach (var l in lines)
            {
                var oldVal = l.ExecutedQty;
                var d = dlvDeltas[l.Id];
                l.ExecutedQty = Math.Max(0m, l.ExecutedQty + d);
                l.ReceivedQty = Math.Max(0m, l.ReceivedQty + d);
                l.Progress = PurchaseExtensionHelper.ComputeLineProgress(l.Qty, l.ExecutedQty);
                l.UpdatedBy = userId;
                l.UpdatedAt = now;
                await db.Updateable(l)
                    .UpdateColumns(x => new { x.ExecutedQty, x.ReceivedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                touchedHeaderIds.Add(l.HeaderId);
                AppendChainWritebackEntries(
                    wbEntries, PurchaseDocTypes.Delivery, l.HeaderId, l.Id, oldVal, l.ExecutedQty,
                    chains.Where(c => c.DeliveryLineId == l.Id).ToList(), targetDocType);
            }

            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, tenantId, userId, PurchaseDocTypes.Delivery, wbEntries, now, ct, targetDocType, targetDocId);

            foreach (var hid in touchedHeaderIds.OrderBy(x => x))
            {
                var allLines = await db.Queryable<WmsPurDeliveryLine>()
                    .Where(l => l.HeaderId == hid && l.TenantId == tenantId && !l.IsDeleted)
                    .ToListAsync(ct);
                var progress = PurchaseExtensionHelper.ComputeHeaderProgress(allLines);
                await db.Updateable<WmsPurDeliveryHeader>()
                    .SetColumns(h => new WmsPurDeliveryHeader { Progress = progress, UpdatedBy = userId, UpdatedAt = now })
                    .Where(h => h.Id == hid && h.TenantId == tenantId && !h.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        // 4. 回写 pur_order 并处理自动关闭 / 反审核恢复
        var ordDeltas = chains.Where(c => c.OrderLineId is > 0)
            .GroupBy(c => c.OrderLineId!.Value)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.DeltaQty) * sign);

        if (ordDeltas.Count > 0)
        {
            var ids = ordDeltas.Keys.ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.OrderLine, ids, ct);
            var lines = await db.Queryable<WmsPurOrderLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var touchedHeaderIds = new HashSet<long>();
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(lines.Count);
            foreach (var l in lines)
            {
                var oldVal = l.ExecutedQty;
                var d = ordDeltas[l.Id];
                l.ExecutedQty = Math.Max(0m, l.ExecutedQty + d);
                l.ReceivedQty = Math.Max(0m, l.ReceivedQty + d);
                var effectiveExecuted = l.ReturnedQty > 0m
                    ? await PurchaseGateHelper.ComputeOrderLineEffectiveExecutedAsync(db, tenantId, l, ct)
                    : l.ExecutedQty;
                l.Progress = PurchaseExtensionHelper.ComputeLineProgress(l.Qty, effectiveExecuted);
                l.UpdatedBy = userId;
                l.UpdatedAt = now;
                await db.Updateable(l)
                    .UpdateColumns(x => new { x.ExecutedQty, x.ReceivedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                touchedHeaderIds.Add(l.HeaderId);
                AppendChainWritebackEntries(
                    wbEntries, PurchaseDocTypes.Order, l.HeaderId, l.Id, oldVal, l.ExecutedQty,
                    chains.Where(c => c.OrderLineId == l.Id).ToList(), targetDocType);
            }

            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, tenantId, userId, PurchaseDocTypes.Order, wbEntries, now, ct, targetDocType, targetDocId);

            var orderedHeaderIds = touchedHeaderIds.OrderBy(x => x).ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.OrderHeader, orderedHeaderIds, ct);

            foreach (var hid in orderedHeaderIds)
            {
                var orderHeader = await db.Queryable<WmsPurOrderHeader>()
                    .Where(h => h.Id == hid && h.TenantId == tenantId && !h.IsDeleted)
                    .FirstAsync(ct);
                if (orderHeader is null)
                {
                    continue;
                }

                var allLines = await db.Queryable<WmsPurOrderLine>()
                    .Where(l => l.HeaderId == hid && l.TenantId == tenantId && !l.IsDeleted)
                    .ToListAsync(ct);

                var progress = await PurchaseExtensionHelper.ComputeOrderHeaderProgressAsync(db, tenantId, allLines, ct);
                orderHeader.Progress = progress;
                orderHeader.UpdatedBy = userId;
                orderHeader.UpdatedAt = now;

                if (!isReverse
                    && progress == DocProgresses.Completed
                    && orderHeader.DocStatus == DocStatuses.Audited)
                {
                    orderHeader.DocStatus = DocStatuses.Closed;
                    orderHeader.ClosedBy = userId;
                    orderHeader.ClosedAt = now;
                    orderHeader.AutoClosed = true;
                }
                else if (isReverse
                         && orderHeader.DocStatus == DocStatuses.Closed
                         && orderHeader.AutoClosed
                         && progress != DocProgresses.Completed)
                {
                    orderHeader.DocStatus = DocStatuses.Audited;
                    orderHeader.ClosedBy = null;
                    orderHeader.ClosedAt = null;
                    orderHeader.AutoClosed = false;
                }

                await db.Updateable(orderHeader)
                    .UpdateColumns(x => new
                    {
                        x.DocStatus,
                        x.Progress,
                        x.ClosedBy,
                        x.ClosedAt,
                        x.AutoClosed,
                        x.UpdatedBy,
                        x.UpdatedAt
                    })
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private static async Task<Dictionary<long, bool>> LoadChainWrittenBackFlagsAsync(
        ISqlSugarClient db,
        long tenantId,
        long headerId,
        bool isTemp,
        CancellationToken ct)
    {
        if (isTemp)
        {
            var rows = await db.Queryable<WmsPurTempReceiptLine>()
                .Where(l => l.HeaderId == headerId && l.TenantId == tenantId && !l.IsDeleted)
                .Select(l => new { l.Id, l.ChainWrittenBack })
                .ToListAsync(ct);
            return rows.ToDictionary(r => r.Id, r => r.ChainWrittenBack);
        }
        else
        {
            var rows = await db.Queryable<WmsPurReceiptLine>()
                .Where(l => l.HeaderId == headerId && l.TenantId == tenantId && !l.IsDeleted)
                .Select(l => new { l.Id, l.ChainWrittenBack })
                .ToListAsync(ct);
            return rows.ToDictionary(r => r.Id, r => r.ChainWrittenBack);
        }
    }

    private static async Task SetChainWrittenBackFlagAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        List<long> lineIds,
        bool isTemp,
        bool flag,
        DateTime now,
        CancellationToken ct)
    {
        if (isTemp)
        {
            await db.Updateable<WmsPurTempReceiptLine>()
                .SetColumns(l => new WmsPurTempReceiptLine { ChainWrittenBack = flag, UpdatedBy = userId, UpdatedAt = now })
                .Where(l => lineIds.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
        else
        {
            await db.Updateable<WmsPurReceiptLine>()
                .SetColumns(l => new WmsPurReceiptLine { ChainWrittenBack = flag, UpdatedBy = userId, UpdatedAt = now })
                .Where(l => lineIds.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
    }
}

/// <summary>
/// 扩展点 4：采购退货单（<c>pur_return</c>）执行成功后回写关联入库行与采购订单行 <c>ReturnedQty</c>；
/// 反执行或撤销明细时扣减回写（<c>ext.pur_return_writeback</c>）。
/// </summary>
public sealed class ReturnWritebackExtension(
    IDbLockManager dbLockManager,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string BeforeQtyKey = "PurReturn.BeforeExecutedQty";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => PurchaseExtensionCodes.ReturnWriteback;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Unaudit)
        {
            await EnsureNoClosedLinkedNcAsync(context, "采购退货单", ct);
        }

        if (context.Action is DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine)
        {
            context.Items[BeforeQtyKey] = context.Document.Lines.ToDictionary(l => l.Id, l => l.ExecutedQty);
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine))
        {
            return;
        }

        var beforeMap = context.Items.TryGetValue(BeforeQtyKey, out var raw) && raw is Dictionary<long, decimal> map
            ? map
            : new Dictionary<long, decimal>();

        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var receiptDeltas = new Dictionary<long, decimal>();
        var tempReceiptDeltas = new Dictionary<long, decimal>();
        var iqcDeltas = new Dictionary<long, decimal>();
        var orderDeltas = new Dictionary<long, decimal>();
        var directReturnTargetsBySrc = new Dictionary<(string SrcPage, long SrcLineId), List<(string TargetPage, long TargetLineId)>>();
        var orderReturnTargetsByOrderLine = new Dictionary<long, List<(string TargetPage, long TargetLineId)>>();

        foreach (var line in doc.Lines)
        {
            var before = beforeMap.GetValueOrDefault(line.Id);
            var delta = line.ExecutedQty - before; // Execute 时为正，Unexecute/RevokeLine 时为负
            if (delta == 0m || line.SourceLineId is not > 0 || string.IsNullOrWhiteSpace(line.SourcePage))
            {
                continue;
            }

            var srcPage = line.SourcePage.Trim().ToLowerInvariant();
            var srcLineId = line.SourceLineId.Value;

            var srcKey = (srcPage, srcLineId);
            if (!directReturnTargetsBySrc.TryGetValue(srcKey, out var dirList))
            {
                dirList = [];
                directReturnTargetsBySrc[srcKey] = dirList;
            }
            dirList.Add((PurchaseDocTypes.Return, line.Id));

            switch (srcPage)
            {
                case PurchaseDocTypes.Receipt:
                    receiptDeltas[srcLineId] = receiptDeltas.GetValueOrDefault(srcLineId) + delta;
                    break;
                case PurchaseDocTypes.TempReceipt:
                    tempReceiptDeltas[srcLineId] = tempReceiptDeltas.GetValueOrDefault(srcLineId) + delta;
                    break;
                case PurchaseDocTypes.Iqc:
                    iqcDeltas[srcLineId] = iqcDeltas.GetValueOrDefault(srcLineId) + delta;
                    break;
            }

            var orderLineId = await PurchaseExtensionHelper.TraceOrderLineIdAsync(
                db, context.TenantId, srcPage, srcLineId, ct);
            if (orderLineId is > 0)
            {
                orderDeltas[orderLineId.Value] = orderDeltas.GetValueOrDefault(orderLineId.Value) + delta;
                if (!orderReturnTargetsByOrderLine.TryGetValue(orderLineId.Value, out var ordList))
                {
                    ordList = [];
                    orderReturnTargetsByOrderLine[orderLineId.Value] = ordList;
                }
                ordList.Add((srcPage, srcLineId));
                ordList.Add((PurchaseDocTypes.Return, line.Id));
            }
        }

        if (receiptDeltas.Count > 0)
        {
            var ids = receiptDeltas.Keys.OrderBy(id => id).ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.ReceiptLine, ids, ct);
            var rows = await db.Queryable<WmsPurReceiptLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(rows.Count);
            foreach (var r in rows)
            {
                var oldVal = r.ReturnedQty;
                r.ReturnedQty = Math.Max(0m, r.ReturnedQty + receiptDeltas[r.Id]);
                r.UpdatedBy = context.UserId;
                r.UpdatedAt = now;
                await db.Updateable(r)
                    .UpdateColumns(x => new { x.ReturnedQty, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                if (r.ReturnedQty != oldVal && directReturnTargetsBySrc.TryGetValue((PurchaseDocTypes.Receipt, r.Id), out var targets))
                {
                    wbEntries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                        r.HeaderId, r.Id, "returned_qty", oldVal, r.ReturnedQty, targets));
                }
            }
            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, context.TenantId, context.UserId, PurchaseDocTypes.Receipt, wbEntries, now, ct);
        }

        if (tempReceiptDeltas.Count > 0)
        {
            var ids = tempReceiptDeltas.Keys.OrderBy(id => id).ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.TempReceiptLine, ids, ct);
            var rows = await db.Queryable<WmsPurTempReceiptLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(rows.Count);
            foreach (var r in rows)
            {
                var oldVal = r.ReturnedQty;
                r.ReturnedQty = Math.Max(0m, r.ReturnedQty + tempReceiptDeltas[r.Id]);
                r.UpdatedBy = context.UserId;
                r.UpdatedAt = now;
                await db.Updateable(r)
                    .UpdateColumns(x => new { x.ReturnedQty, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                if (r.ReturnedQty != oldVal && directReturnTargetsBySrc.TryGetValue((PurchaseDocTypes.TempReceipt, r.Id), out var targets))
                {
                    wbEntries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                        r.HeaderId, r.Id, "returned_qty", oldVal, r.ReturnedQty, targets));
                }
            }
            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, context.TenantId, context.UserId, PurchaseDocTypes.TempReceipt, wbEntries, now, ct);
        }

        if (iqcDeltas.Count > 0)
        {
            var ids = iqcDeltas.Keys.OrderBy(id => id).ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.IqcLine, ids, ct);
            var rows = await db.Queryable<WmsPurIqcLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(rows.Count);
            foreach (var r in rows)
            {
                var oldVal = r.ReturnedQty;
                r.ReturnedQty = Math.Max(0m, r.ReturnedQty + iqcDeltas[r.Id]);
                r.UpdatedBy = context.UserId;
                r.UpdatedAt = now;
                await db.Updateable(r)
                    .UpdateColumns(x => new { x.ReturnedQty, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                if (r.ReturnedQty != oldVal && directReturnTargetsBySrc.TryGetValue((PurchaseDocTypes.Iqc, r.Id), out var targets))
                {
                    wbEntries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                        r.HeaderId, r.Id, "returned_qty", oldVal, r.ReturnedQty, targets));
                }
            }
            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, context.TenantId, context.UserId, PurchaseDocTypes.Iqc, wbEntries, now, ct);
        }

        if (orderDeltas.Count > 0)
        {
            var ids = orderDeltas.Keys.OrderBy(id => id).ToList();
            await dbLockManager.LockRowsAsync(db, PurchaseTables.OrderLine, ids, ct);
            var rows = await db.Queryable<WmsPurOrderLine>()
                .Where(l => ids.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);
            var wbEntries = new List<PurchaseExtensionHelper.ChainWritebackEntry>(rows.Count);
            var touchedOrderHeaderIds = new HashSet<long>();
            foreach (var r in rows)
            {
                var oldVal = r.ReturnedQty;
                r.ReturnedQty = Math.Max(0m, r.ReturnedQty + orderDeltas[r.Id]);
                var effectiveExecuted = await PurchaseGateHelper.ComputeOrderLineEffectiveExecutedAsync(
                    db, context.TenantId, r, ct);
                r.Progress = PurchaseExtensionHelper.ComputeLineProgress(r.Qty, effectiveExecuted);
                r.UpdatedBy = context.UserId;
                r.UpdatedAt = now;
                await db.Updateable(r)
                    .UpdateColumns(x => new { x.ReturnedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                touchedOrderHeaderIds.Add(r.HeaderId);
                if (r.ReturnedQty != oldVal && orderReturnTargetsByOrderLine.TryGetValue(r.Id, out var targets))
                {
                    wbEntries.Add(new PurchaseExtensionHelper.ChainWritebackEntry(
                        r.HeaderId, r.Id, "returned_qty", oldVal, r.ReturnedQty, targets));
                }
            }
            await PurchaseExtensionHelper.RecordChainWritebackLogsAsync(db, context.TenantId, context.UserId, PurchaseDocTypes.Order, wbEntries, now, ct);

            if (touchedOrderHeaderIds.Count > 0)
            {
                var orderedHeaderIds = touchedOrderHeaderIds.OrderBy(x => x).ToList();
                await dbLockManager.LockRowsAsync(db, PurchaseTables.OrderHeader, orderedHeaderIds, ct);

                foreach (var hid in orderedHeaderIds)
                {
                    var orderHeader = await db.Queryable<WmsPurOrderHeader>()
                        .Where(h => h.Id == hid && h.TenantId == context.TenantId && !h.IsDeleted)
                        .FirstAsync(ct);
                    if (orderHeader is null)
                    {
                        continue;
                    }

                    var allLines = await db.Queryable<WmsPurOrderLine>()
                        .Where(l => l.HeaderId == hid && l.TenantId == context.TenantId && !l.IsDeleted)
                        .ToListAsync(ct);

                    var progress = await PurchaseExtensionHelper.ComputeOrderHeaderProgressAsync(db, context.TenantId, allLines, ct);
                    orderHeader.Progress = progress;
                    orderHeader.UpdatedBy = context.UserId;
                    orderHeader.UpdatedAt = now;

                    if (progress != DocProgresses.Completed
                        && orderHeader.DocStatus == DocStatuses.Closed
                        && orderHeader.AutoClosed)
                    {
                        orderHeader.DocStatus = DocStatuses.Audited;
                        orderHeader.ClosedBy = null;
                        orderHeader.ClosedAt = null;
                        orderHeader.AutoClosed = false;
                    }
                    else if (progress == DocProgresses.Completed
                             && orderHeader.DocStatus == DocStatuses.Audited)
                    {
                        orderHeader.DocStatus = DocStatuses.Closed;
                        orderHeader.ClosedBy = context.UserId;
                        orderHeader.ClosedAt = now;
                        orderHeader.AutoClosed = true;
                    }

                    await db.Updateable(orderHeader)
                        .UpdateColumns(x => new
                        {
                            x.DocStatus,
                            x.Progress,
                            x.ClosedBy,
                            x.ClosedAt,
                            x.AutoClosed,
                            x.UpdatedBy,
                            x.UpdatedAt
                        })
                        .ExecuteCommandAsync(ct);
                }
            }
        }

        if (context.Action is DocAction.Audit or DocAction.Unaudit)
        {
            await SyncMrbFreezeLockStatusAsync(context, now, ct);
        }
    }

    private static async Task EnsureNoClosedLinkedNcAsync(
        DocumentExtensionContext context,
        string docLabel,
        CancellationToken ct)
    {
        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false)
            || !db.DbMaintenance.IsAnyTable("qm_nc", false))
        {
            return;
        }

        var doc = context.Document;
        var reviewIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase) && l.SourceId is > 0)
            .Select(l => l.SourceId!.Value)
            .Distinct()
            .ToList();
        var iqcLineIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase) && l.SourceLineId is > 0)
            .Select(l => l.SourceLineId!.Value)
            .Distinct()
            .ToList();

        var reviews = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted)
            .Where(r => (r.ResultDocType == doc.DocType && r.ResultDocId == doc.Id)
                     || (reviewIdsFromLines.Count > 0 && reviewIdsFromLines.Contains(r.Id))
                     || (iqcLineIdsFromLines.Count > 0 && iqcLineIdsFromLines.Contains(r.IqcLineId)))
            .ToListAsync(ct);

        if (reviews.Count == 0)
        {
            return;
        }

        var reviewIds = reviews.Select(r => r.Id).Distinct().ToList();
        var lockIds = reviews.Where(r => r.LockId is > 0).Select(r => r.LockId!.Value).Distinct().ToList();

        var closedNc = await db.Queryable<QmNonconformance>()
            .Where(n => n.TenantId == context.TenantId
                     && !n.IsDeleted
                     && n.Status == QmsNcStatuses.Closed
                     && ((n.ReviewId != null && reviewIds.Contains(n.ReviewId.Value))
                         || (lockIds.Count > 0 && n.FreezeLockId != null && lockIds.Contains(n.FreezeLockId.Value))))
            .OrderBy(n => n.Id)
            .FirstAsync(ct);

        if (closedNc is not null)
        {
            throw new BizException(
                $"关联质量异常单「{closedNc.NcNo}」已关闭，禁止反审核{docLabel}「{doc.DocNo}」，请先确认异常处理闭环状态",
                422,
                422);
        }
    }

    private static async Task SyncMrbFreezeLockStatusAsync(
        DocumentExtensionContext context,
        DateTime now,
        CancellationToken ct)
    {
        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false)
            || !db.DbMaintenance.IsAnyTable("inv_lock", false))
        {
            return;
        }

        var doc = context.Document;
        var reviewIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase) && l.SourceId is > 0)
            .Select(l => l.SourceId!.Value)
            .Distinct()
            .ToList();
        var iqcLineIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase) && l.SourceLineId is > 0)
            .Select(l => l.SourceLineId!.Value)
            .Distinct()
            .ToList();

        var reviews = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted && r.LockId != null && r.LockId > 0)
            .Where(r => (r.ResultDocType == doc.DocType && r.ResultDocId == doc.Id)
                     || (reviewIdsFromLines.Count > 0 && reviewIdsFromLines.Contains(r.Id))
                     || (iqcLineIdsFromLines.Count > 0 && iqcLineIdsFromLines.Contains(r.IqcLineId)))
            .ToListAsync(ct);

        var lockIds = reviews.Where(r => r.LockId is > 0).Select(r => r.LockId!.Value).Distinct().ToList();
        if (lockIds.Count == 0)
        {
            return;
        }

        if (context.Action == DocAction.Audit)
        {
            await db.Updateable<InvLock>()
                .SetColumns(l => new InvLock
                {
                    Status = InventoryLockStatuses.Released,
                    ReleasedQty = l.Qty,
                    ReleasedBy = context.UserId,
                    ReleasedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => lockIds.Contains(l.Id) && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await db.Updateable<InvLock>()
                .SetColumns(l => new InvLock
                {
                    Status = InventoryLockStatuses.Active,
                    ReleasedQty = 0m,
                    ReleasedBy = null,
                    ReleasedAt = null,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => lockIds.Contains(l.Id) && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
    }
}
