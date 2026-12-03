using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-04 生产看板实时统计（严格对账 <c>mes_work_order</c>/<c>mes_wo_operation</c>/<c>mes_report</c>）
/// 与生产异常协作任务提报（复用 <see cref="ITaskService"/> / <c>SysTask</c>）实现。
/// </summary>
public sealed class MesBoardService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ITaskService taskService,
    TimeProvider? timeProvider = null) : IMesBoardService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<MesBoardOverviewDto> GetOverviewAsync(MesBoardOverviewQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var statDate = (query.Date ?? _timeProvider.GetUtcNow().UtcDateTime).Date;
        var nextDate = statDate.AddDays(1);

        var woQuery = db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.Status != MesWorkOrderStatuses.Cancelled);

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            woQuery = woQuery.Where(w => w.Id == woId);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            woQuery = woQuery.Where(w => w.WorkCenterId == wcId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!MesWorkOrderStatuses.IsValid(query.Status))
            {
                throw new BizException($"无效的工单状态 '{query.Status}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            var status = MesWorkOrderStatuses.Normalize(query.Status);
            woQuery = woQuery.Where(w => w.Status == status);
        }

        var wos = await woQuery
            .OrderBy(w => w.Priority)
            .OrderByDescending(w => w.Id)
            .ToListAsync(ct);

        var woIds = wos.Select(w => w.Id).ToList();
        var ops = woIds.Count > 0
            ? await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && woIds.Contains(o.WorkOrderId))
                .OrderBy(o => o.StepSeq)
                .ToListAsync(ct)
            : [];

        var matIds = wos.Select(w => w.MaterialId).Distinct().ToList();
        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
                .ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();

        var workCenters = await db.Queryable<MesWorkCenter>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.Status == MasterDataStatus.Enabled)
            .OrderBy(w => w.Code)
            .ToListAsync(ct);
        var wcMap = workCenters.ToDictionary(w => w.Id);

        var opsByWo = ops.GroupBy(o => o.WorkOrderId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.StepSeq).ToList());

        var woProgressList = new List<MesBoardWorkOrderProgressDto>(wos.Count);
        decimal totalWipAll = 0m;

        foreach (var wo in wos)
        {
            matMap.TryGetValue(wo.MaterialId, out var mat);
            MesWorkCenter? woWc = wo.WorkCenterId.HasValue && wcMap.TryGetValue(wo.WorkCenterId.Value, out var ww) ? ww : null;
            var woOps = opsByWo.GetValueOrDefault(wo.Id, []);
            var opByStep = woOps.ToDictionary(o => o.StepSeq);

            var opDtos = new List<MesBoardOperationProgressDto>(woOps.Count);
            decimal woWipSum = 0m;

            foreach (var op in woOps)
            {
                var opProcessed = op.GoodQty + op.NgQty + op.ScrapQty;
                decimal wipQty;
                if (op.PredecessorStepSeq is > 0 && opByStep.TryGetValue(op.PredecessorStepSeq.Value, out var predOp))
                {
                    wipQty = Math.Max(0m, predOp.GoodQty - opProcessed);
                }
                else
                {
                    wipQty = Math.Max(0m, op.InQty - opProcessed);
                }

                woWipSum += wipQty;
                MesWorkCenter? opWc = op.WorkCenterId.HasValue && wcMap.TryGetValue(op.WorkCenterId.Value, out var owc) ? owc : null;

                opDtos.Add(new MesBoardOperationProgressDto
                {
                    WoOperationId = op.Id,
                    StepSeq = op.StepSeq,
                    OperationCode = op.OperationCode,
                    OperationName = op.OperationName,
                    WorkCenterId = op.WorkCenterId,
                    WorkCenterName = opWc?.Name,
                    PredecessorStepSeq = op.PredecessorStepSeq,
                    PlanQty = op.PlanQty,
                    InQty = op.InQty,
                    GoodQty = op.GoodQty,
                    NgQty = op.NgQty,
                    ScrapQty = op.ScrapQty,
                    WipQty = Math.Round(wipQty, 6, MidpointRounding.AwayFromZero),
                    Status = op.Status
                });
            }

            if (wo.Status is MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Paused)
            {
                totalWipAll += woWipSum;
            }

            var achievementRate = wo.PlanQty > 0m
                ? Math.Round(wo.CompletedQty / wo.PlanQty * 100m, 2, MidpointRounding.AwayFromZero)
                : 0m;

            woProgressList.Add(new MesBoardWorkOrderProgressDto
            {
                WorkOrderId = wo.Id,
                WoNo = wo.WoNo,
                MaterialId = wo.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WorkCenterId = wo.WorkCenterId,
                WorkCenterName = woWc?.Name,
                Priority = wo.Priority,
                Status = wo.Status,
                PlanQty = wo.PlanQty,
                CompletedQty = wo.CompletedQty,
                GoodQty = wo.GoodQty,
                NgQty = wo.NgQty,
                ScrapQty = wo.ScrapQty,
                AchievementRate = achievementRate,
                WipQty = Math.Round(woWipSum, 6, MidpointRounding.AwayFromZero),
                PlanStartDate = wo.PlanStartDate,
                PlanEndDate = wo.PlanEndDate,
                Operations = opDtos
            });
        }

        // 当日报工统计（严格从 mes_report 汇总：complete 与 reverse 净合计数）
        var todayReportQuery = db.Queryable<MesReport>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.OccurredAt >= statDate && r.OccurredAt < nextDate);

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            todayReportQuery = todayReportQuery.Where(r => r.WorkCenterId == wcId);
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            todayReportQuery = todayReportQuery.Where(r => r.WorkOrderId == woId);
        }

        var todayReports = await todayReportQuery.ToListAsync(ct);

        var startCount = todayReports.Count(r => r.ActionType == MesReportActionTypes.Start);
        var completeCount = todayReports.Count(r => r.ActionType == MesReportActionTypes.Complete);
        var activeCompleteCount = todayReports.Count(r => r.ActionType == MesReportActionTypes.Complete && !r.IsReversed);
        var reverseCount = todayReports.Count(r => r.ActionType == MesReportActionTypes.Reverse);

        var netReports = todayReports
            .Where(r => r.ActionType is MesReportActionTypes.Complete or MesReportActionTypes.Reverse)
            .ToList();

        var todayGood = Math.Round(netReports.Sum(r => r.GoodQty), 6, MidpointRounding.AwayFromZero);
        var todayNg = Math.Round(netReports.Sum(r => r.NgQty), 6, MidpointRounding.AwayFromZero);
        var todayScrap = Math.Round(netReports.Sum(r => r.ScrapQty), 6, MidpointRounding.AwayFromZero);
        var todayMinutes = Math.Round(netReports.Sum(r => r.WorkMinutes), 2, MidpointRounding.AwayFromZero);
        var todayTotalProcessed = todayGood + todayNg + todayScrap;
        var yieldRate = todayTotalProcessed > 0m
            ? Math.Round(todayGood / todayTotalProcessed * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;

        // 工作中心当日排产负荷与报工产出
        var dayDispatches = await db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId
                        && !d.IsDeleted
                        && d.ScheduledDate >= statDate
                        && d.ScheduledDate < nextDate
                        && d.Status != MesDispatchStatuses.Cancelled)
            .ToListAsync(ct);

        var dispatchesByWc = dayDispatches.GroupBy(d => d.WorkCenterId).ToDictionary(g => g.Key, g => g.ToList());
        var reportsByWc = netReports.Where(r => r.WorkCenterId is > 0)
            .GroupBy(r => r.WorkCenterId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var targetWorkCenters = query.WorkCenterId is > 0
            ? workCenters.Where(w => w.Id == query.WorkCenterId.Value).ToList()
            : workCenters;

        var wcLoads = targetWorkCenters.Select(wc =>
        {
            var wcDispatches = dispatchesByWc.GetValueOrDefault(wc.Id, []);
            var wcReports = reportsByWc.GetValueOrDefault(wc.Id, []);
            var dispatchedHours = Math.Round(wcDispatches.Sum(d => d.EstimatedHours), 2, MidpointRounding.AwayFromZero);
            var remainingHours = Math.Round(Math.Max(0m, wc.DailyCapacityHours - dispatchedHours), 2, MidpointRounding.AwayFromZero);
            var loadRate = wc.DailyCapacityHours > 0m
                ? Math.Round(dispatchedHours / wc.DailyCapacityHours * 100m, 2, MidpointRounding.AwayFromZero)
                : 0m;

            return new MesBoardWorkCenterLoadDto
            {
                WorkCenterId = wc.Id,
                WorkCenterCode = wc.Code,
                WorkCenterName = wc.Name,
                CenterType = wc.CenterType,
                DailyCapacityHours = wc.DailyCapacityHours,
                DispatchedHours = dispatchedHours,
                RemainingCapacityHours = remainingHours,
                LoadRate = loadRate,
                IsOverloaded = wc.DailyCapacityHours > 0m && dispatchedHours > wc.DailyCapacityHours,
                ActiveDispatchCount = wcDispatches.Count(d => d.Status is MesDispatchStatuses.Dispatched or MesDispatchStatuses.InProgress),
                TodayGoodQty = Math.Round(wcReports.Sum(r => r.GoodQty), 6, MidpointRounding.AwayFromZero),
                TodayNgQty = Math.Round(wcReports.Sum(r => r.NgQty), 6, MidpointRounding.AwayFromZero),
                TodayScrapQty = Math.Round(wcReports.Sum(r => r.ScrapQty), 6, MidpointRounding.AwayFromZero),
                TodayWorkMinutes = Math.Round(wcReports.Sum(r => r.WorkMinutes), 2, MidpointRounding.AwayFromZero)
            };
        }).ToList();

        // 生产异常任务（SysTask）
        var exceptionTasks = await db.Queryable<SysTask>()
            .Where(t => t.TenantId == tenantId && !t.IsDeleted && t.Type == "mes_exception")
            .OrderByDescending(t => t.Id)
            .Take(20)
            .ToListAsync(ct);

        var openExceptionCount = await db.Queryable<SysTask>()
            .Where(t => t.TenantId == tenantId
                        && !t.IsDeleted
                        && t.Type == "mes_exception"
                        && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.InProgress))
            .CountAsync(ct);

        var totalPlanQty = Math.Round(wos.Sum(w => w.PlanQty), 6, MidpointRounding.AwayFromZero);
        var totalCompletedQty = Math.Round(wos.Sum(w => w.CompletedQty), 6, MidpointRounding.AwayFromZero);
        var overallAchievementRate = totalPlanQty > 0m
            ? Math.Round(totalCompletedQty / totalPlanQty * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;

        return new MesBoardOverviewDto
        {
            Summary = new MesBoardSummaryDto
            {
                StatDate = statDate,
                TotalWorkOrders = wos.Count,
                ReleasedWorkOrders = wos.Count(w => w.Status == MesWorkOrderStatuses.Released),
                InProgressWorkOrders = wos.Count(w => w.Status == MesWorkOrderStatuses.InProgress),
                CompletedWorkOrders = wos.Count(w => w.Status is MesWorkOrderStatuses.Completed or MesWorkOrderStatuses.Closed),
                PausedWorkOrders = wos.Count(w => w.Status == MesWorkOrderStatuses.Paused),
                TotalPlanQty = totalPlanQty,
                TotalCompletedQty = totalCompletedQty,
                TotalGoodQty = Math.Round(wos.Sum(w => w.GoodQty), 6, MidpointRounding.AwayFromZero),
                TotalNgQty = Math.Round(wos.Sum(w => w.NgQty), 6, MidpointRounding.AwayFromZero),
                TotalScrapQty = Math.Round(wos.Sum(w => w.ScrapQty), 6, MidpointRounding.AwayFromZero),
                OverallAchievementRate = overallAchievementRate,
                TotalWipQty = Math.Round(totalWipAll, 6, MidpointRounding.AwayFromZero),
                OpenExceptionCount = openExceptionCount
            },
            TodayReports = new MesBoardTodayReportStatsDto
            {
                StatDate = statDate,
                StartCount = startCount,
                CompleteCount = completeCount,
                ActiveCompleteCount = activeCompleteCount,
                ReverseCount = reverseCount,
                GoodQty = todayGood,
                NgQty = todayNg,
                ScrapQty = todayScrap,
                WorkMinutes = todayMinutes,
                YieldRate = yieldRate
            },
            WorkOrders = woProgressList,
            WorkCenterLoads = wcLoads,
            RecentExceptions = exceptionTasks.Select(t => new MesBoardExceptionItemDto
            {
                Id = t.Id,
                Title = t.Title,
                Content = t.Content,
                Status = t.Status,
                SourceId = t.SourceId,
                AssigneeId = t.AssigneeId,
                ReporterId = t.ReporterId,
                DueAt = t.DueAt,
                CreatedAt = t.CreatedAt
            }).ToList()
        };
    }

    public async Task<TaskDto> ReportExceptionAsync(ReportMesExceptionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var title = request.Title?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new BizException("异常标题不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (title.Length > 200)
        {
            throw new BizException("异常标题长度不能超过 200 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        MesWorkOrder? wo = null;
        if (request.WorkOrderId is > 0)
        {
            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == request.WorkOrderId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("关联生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }
        else if (!string.IsNullOrWhiteSpace(request.WoNo))
        {
            var trimmedNo = request.WoNo.Trim();
            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.WoNo == trimmedNo && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"生产工单 '{trimmedNo}' 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        MesWorkOrderOperation? op = null;
        if (request.WoOperationId is > 0)
        {
            op = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.Id == request.WoOperationId.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("关联工单工序不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (wo is null)
            {
                wo = await db.Queryable<MesWorkOrder>()
                    .Where(w => w.Id == op.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                    .FirstAsync(ct);
            }
        }
        else if (wo is not null && request.StepSeq is > 0)
        {
            op = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.WorkOrderId == wo.Id && o.StepSeq == request.StepSeq.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct);
        }

        MesWorkCenter? wc = null;
        var wcId = request.WorkCenterId ?? op?.WorkCenterId ?? wo?.WorkCenterId;
        if (wcId is > 0)
        {
            wc = await db.Queryable<MesWorkCenter>()
                .Where(w => w.Id == wcId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct);
        }

        var assigneeType = string.IsNullOrWhiteSpace(request.AssigneeType)
            ? TaskAssigneeTypes.User
            : request.AssigneeType.Trim();

        var assigneeId = request.AssigneeId ?? 0;
        if (assigneeId <= 0 && string.Equals(assigneeType, TaskAssigneeTypes.User, StringComparison.Ordinal))
        {
            assigneeId = currentUser.UserId ?? 0;
            if (assigneeId <= 0)
            {
                var adminUser = await db.Queryable<SysUser>()
                    .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
                    .OrderBy(u => u.Id)
                    .FirstAsync(ct);
                assigneeId = adminUser?.Id ?? 0;
            }
        }

        var exType = string.IsNullOrWhiteSpace(request.ExceptionType) ? "process" : request.ExceptionType.Trim();
        var contextParts = new List<string> { $"异常类型：{exType}" };
        if (wo is not null)
        {
            contextParts.Add($"工单：{wo.WoNo}");
        }
        if (op is not null)
        {
            contextParts.Add($"工序：[{op.StepSeq}] {op.OperationName}");
        }
        if (wc is not null)
        {
            contextParts.Add($"工作中心：{wc.Code} {wc.Name}");
        }
        if (!string.IsNullOrWhiteSpace(request.Content))
        {
            contextParts.Add($"异常描述：{request.Content.Trim()}");
        }

        var task = await taskService.CreateAsync(new TaskCreateRequest
        {
            Type = "mes_exception",
            Title = wo is not null && !title.Contains(wo.WoNo, StringComparison.OrdinalIgnoreCase)
                ? $"[{wo.WoNo}] {title}"
                : title,
            Content = string.Join(" | ", contextParts),
            LinkPage = "mes_work_order",
            LinkId = wo?.Id,
            AssigneeType = assigneeType,
            AssigneeId = assigneeId,
            DueAt = request.DueAt,
            SourceType = op is not null ? "mes_wo_operation" : (wo is not null ? "mes_work_order" : "mes_exception"),
            SourceId = op?.Id ?? wo?.Id,
            ReporterId = currentUser.UserId,
            RequireReporterConfirm = request.RequireReporterConfirm
        }, ct);

        return task;
    }
}
