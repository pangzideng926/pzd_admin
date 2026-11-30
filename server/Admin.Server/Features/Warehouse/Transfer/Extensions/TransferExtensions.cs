using System.Globalization;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using Admin.Server.Features.Warehouse.Transfer.Gates;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Transfer.Extensions;

/// <summary>
/// 同作用域门禁与扩展点之间的调入确认计划桥接器（保留顶层 <c>request.Qty</c> 解析结果）。
/// </summary>
public sealed class TransferActionExecutionBridge
{
    private readonly Dictionary<long, List<TransferConfirmLinePlan>> _pendingPlans = [];

    internal void SetPendingExecutePlan(long docId, List<TransferConfirmLinePlan> plans)
        => _pendingPlans[docId] = plans;

    internal List<TransferConfirmLinePlan>? ConsumePendingExecutePlan(long docId)
    {
        if (_pendingPlans.Remove(docId, out var plans))
        {
            return plans;
        }
        return null;
    }
}

/// <summary>
/// 仓间调拨全生命周期扩展点（<c>ext.trf_transfer_lifecycle</c>）：
/// - <c>Audit</c>：批量调用 <see cref="IInventoryPostingKernel"/> 执行 <c>TransitOut</c>，记录在途与 <c>out_qty</c>，创建 <c>transfer_in</c> 任务；
/// - <c>Unaudit</c>：冲销 <c>out_posting_id</c>，清空调出数据并恢复 <c>draft</c>，关闭关联任务；
/// - <c>Execute</c>：批量执行 <c>TransitIn</c>（支持部分调入与多次确认），全行调完自动关闭单据并关闭任务，少收置 <c>partial_in</c> 并给制单人生成 <c>transfer_short_handle</c> 任务。
/// </summary>
public sealed class TransferLifecycleExtension(
    IInventoryPostingKernel postingKernel,
    ITaskService? taskService = null,
    IParamResolver? paramResolver = null,
    IContainerService? containerService = null,
    TransferActionExecutionBridge? executionBridge = null,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string ExecuteCompletedFlagKey = "Trf.ExecuteAllCompleted";
    private const string ExecuteShortReasonKey = "Trf.ExecuteShortReason";
    private const string ExecutePlansKey = "Trf.ExecutePlans";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => TransferExtensionCodes.TransferLifecycle;

    public Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var currentStatus = TransferHelper.ReadString(doc.ExtraFields, "transfer_status");
        if (string.IsNullOrWhiteSpace(currentStatus))
        {
            doc.ExtraFields["transfer_status"] = TransferStatuses.Draft;
        }

        foreach (var line in doc.Lines)
        {
            if (!line.ExtraFields.ContainsKey("out_qty") || line.ExtraFields["out_qty"] is null)
            {
                line.ExtraFields["out_qty"] = 0m;
            }
            if (!line.ExtraFields.ContainsKey("in_qty") || line.ExtraFields["in_qty"] is null)
            {
                line.ExtraFields["in_qty"] = 0m;
            }
        }

        if (doc.ToWarehouseId is not > 0)
        {
            var distinctToWh = doc.Lines
                .Select(l => l.ToWarehouseId)
                .Where(w => w is > 0)
                .Select(w => w!.Value)
                .Distinct()
                .ToList();
            if (distinctToWh.Count == 1)
            {
                doc.ToWarehouseId = distinctToWh[0];
            }
        }

        return Task.CompletedTask;
    }

    public Task AfterSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
        => Task.CompletedTask;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        switch (context.Action)
        {
            case DocAction.Audit:
                await OnBeforeAuditAsync(context, ct);
                break;

            case DocAction.Unaudit:
                await OnBeforeUnauditAsync(context, ct);
                break;

            case DocAction.Execute:
                await OnBeforeExecuteAsync(context, ct);
                break;
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        switch (context.Action)
        {
            case DocAction.Audit:
                await OnAfterAuditAsync(context, ct);
                break;

            case DocAction.Unaudit:
                await OnAfterUnauditAsync(context, ct);
                break;

            case DocAction.Execute:
                await OnAfterExecuteAsync(context, ct);
                break;
        }
    }

    // ==================== Audit（调出：TransitOut） ====================

    private async Task OnBeforeAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        var commands = new List<PostingCommand>(doc.Lines.Count);

        foreach (var line in doc.Lines)
        {
            var fromWh = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var fromLoc = line.LocationId ?? 0;
            var toWh = line.ToWarehouseId ?? doc.ToWarehouseId ?? 0;
            if (fromWh <= 0 || fromLoc <= 0 || toWh <= 0)
            {
                throw new BizException($"第 {line.Sort} 行调拨调出必须指定调出仓库、调出库位与调入仓库", 422, 422);
            }

            if (fromWh == toWh)
            {
                throw new BizException($"第 {line.Sort} 行仓间调拨的调出仓库与调入仓库不能相同", 422, 422);
            }

            var lot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            var specs = await ResolveBarcodeSpecsAsync(context.Db, context.TenantId, lineBarcodes, ct);

            commands.Add(PostingCommand.TransitOut(
                new InventoryDimensionKey(line.MaterialId, fromWh, fromLoc, lot),
                toWh,
                line.Qty,
                InventoryChangeTypes.TransferOut,
                specs.Count > 0 ? specs : null,
                line.Id,
                context.Opinion ?? context.Reason ?? line.Remark ?? doc.Remark));
        }

        var outBatch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{TransferDocTypes.Transfer}:{doc.Id}:audit:v{doc.Version}:{Guid.NewGuid():N}",
            SourcePage = TransferDocTypes.Transfer,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "audit",
            Remark = context.Opinion ?? context.Reason ?? doc.Remark,
            Commands = commands
        }, ct);

        doc.PostingId = outBatch.PostingId;
        doc.ReversedPostingId = null;
        doc.ExtraFields["out_posting_id"] = outBatch.PostingId;
        doc.ExtraFields["transfer_status"] = TransferStatuses.InTransit;

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            line.ExecutedQty = 0m; // 追踪调入进度
            line.PostingId = outBatch.PostingId;
            line.ExtraFields["out_qty"] = line.Qty;
            line.ExtraFields["in_qty"] = 0m;

            if (i < outBatch.CommandResults.Count)
            {
                var cmdRes = outBatch.CommandResults[i];
                if (cmdRes.InTransitId.HasValue)
                {
                    line.InTransitId = cmdRes.InTransitId.Value;
                }
                SyncBarcodeResults(doc, line.Id, cmdRes.BarcodeResults, BarcodePostingActions.TransferOut);
            }
        }

        context.PostingResult = outBatch;
    }

    private async Task OnAfterAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var outPostingId = TransferHelper.ReadLong(doc.ExtraFields, "out_posting_id") ?? doc.PostingId;

        await db.Updateable<WmsTransferHeader>()
            .SetColumns(h => new WmsTransferHeader
            {
                OutPostingId = outPostingId,
                TransferStatus = TransferStatuses.InTransit,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        foreach (var line in doc.Lines)
        {
            await db.Updateable<WmsTransferLine>()
                .SetColumns(l => new WmsTransferLine
                {
                    OutQty = line.Qty,
                    InQty = 0m,
                    InTransitId = line.InTransitId,
                    PostingId = outPostingId,
                    ExecutedQty = 0m,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }

        if (taskService is not null)
        {
            var (assigneeType, assigneeId) = await ResolveTransferInAssigneeAsync(context, doc, ct);
            if (assigneeId > 0)
            {
                var totalQty = doc.Lines.Sum(l => l.Qty);
                await CreateTaskSafelyAsync(context, new TaskCreateRequest
                {
                    Type = TransferTaskTypes.TransferIn,
                    Title = $"调拨单 {doc.DocNo} 待调入确认",
                    Content = $"调拨单「{doc.DocNo}」已调出（数量 {totalQty.ToString("0.######", CultureInfo.InvariantCulture)}），请调入方及时确认入库。",
                    LinkPage = TransferDocTypes.Transfer,
                    LinkId = doc.Id,
                    AssigneeType = assigneeType,
                    AssigneeId = assigneeId,
                    SourceType = TransferDocTypes.Transfer,
                    SourceId = doc.Id,
                    ReporterId = context.UserId > 0 ? context.UserId : doc.CreatedBy
                }, ct);
            }
        }
    }

    // ==================== Unaudit（撤销调出：Reverse） ====================

    private async Task OnBeforeUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;

        var outPostingId = TransferHelper.ReadLong(doc.ExtraFields, "out_posting_id") ?? doc.PostingId;
        if (outPostingId is > 0)
        {
            var origPosting = await db.Queryable<InvPosting>()
                .Where(p => p.Id == outPostingId.Value && !p.IsDeleted)
                .FirstAsync(ct);

            if (origPosting is not null && !origPosting.IsReversed)
            {
                var revBatch = await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"doc:{TransferDocTypes.Transfer}:{doc.Id}:unaudit:v{doc.Version}:{Guid.NewGuid():N}",
                    SourcePage = TransferDocTypes.Transfer,
                    SourceId = doc.Id,
                    SourceNo = doc.DocNo,
                    Action = "reverse",
                    Remark = context.Opinion ?? context.Reason ?? $"调拨单 {doc.DocNo} 反审核撤销调出",
                    Commands = [PostingCommand.Reverse(outPostingId.Value, context.Opinion ?? context.Reason ?? $"调拨单 {doc.DocNo} 撤销调出")]
                }, ct);

                doc.ReversedPostingId = revBatch.PostingId;
                context.PostingResult = revBatch;
            }
        }

        doc.PostingId = null;
        doc.ExtraFields["out_posting_id"] = null;
        doc.ExtraFields["in_posting_id"] = null;
        doc.ExtraFields["transfer_status"] = TransferStatuses.Draft;

        foreach (var line in doc.Lines)
        {
            line.ExecutedQty = 0m;
            line.InTransitId = null;
            line.PostingId = null;
            line.ExtraFields["out_qty"] = 0m;
            line.ExtraFields["in_qty"] = 0m;
        }

        foreach (var bc in doc.Barcodes.Where(b => !b.IsReversed))
        {
            bc.IsReversed = true;
            bc.Action = BarcodePostingActions.Reverse;
            bc.Progress = DocProgresses.NotStarted;
        }
    }

    private async Task OnAfterUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await db.Updateable<WmsTransferHeader>()
            .SetColumns(h => new WmsTransferHeader
            {
                OutPostingId = null,
                InPostingId = null,
                PostingId = null,
                TransferStatus = TransferStatuses.Draft,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        await db.Updateable<WmsTransferLine>()
            .SetColumns(l => new WmsTransferLine
            {
                OutQty = 0m,
                InQty = 0m,
                InTransitId = null,
                PostingId = null,
                ExecutedQty = 0m,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .ExecuteCommandAsync(ct);

        if (taskService is not null)
        {
            await AutoCloseTasksBySourceSafelyAsync(
                context,
                TransferDocTypes.Transfer,
                doc.Id,
                "调拨单反审核撤销调出，自动关闭调入待办任务",
                ct);
        }
    }

    // ==================== Execute（调入确认：TransitIn） ====================

    private async Task OnBeforeExecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        var db = context.Db;

        var plans = executionBridge?.ConsumePendingExecutePlan(doc.Id)
            ?? TransferHelper.ResolveConfirmPlans(
                doc,
                context.LineId,
                TransferHelper.ReadDecimal(context.Payload, "qty"),
                context.Payload);

        var hasShortage = TransferHelper.HasShortageOrShortClose(plans, context.Payload);
        var effectiveReason = TransferHelper.ResolveShortReason(
            doc,
            plans,
            context.Reason,
            context.Opinion,
            context.Payload);

        if (hasShortage && string.IsNullOrWhiteSpace(effectiveReason))
        {
            throw new BizException("调入差异（少收）必须说明原因", 422, 422);
        }

        // 解析并校验目标库位，组装 TransitIn 指令
        var commands = new List<PostingCommand>(plans.Count);
        var resolvedTargets = new List<(TransferConfirmLinePlan Plan, long ToWarehouseId, long ToLocationId)>(plans.Count);

        foreach (var plan in plans)
        {
            var line = plan.Line;
            var toWh = line.ToWarehouseId ?? doc.ToWarehouseId ?? 0;
            if (toWh <= 0)
            {
                throw new BizException($"第 {line.Sort} 行调入确认必须指定目标仓库", 422, 422);
            }

            var toLoc = plan.RequestedToLocationId ?? line.ToLocationId ?? 0;
            if (toLoc <= 0)
            {
                var defaultLoc = await db.Queryable<MdLocation>()
                    .Where(l => l.TenantId == context.TenantId
                             && l.WarehouseId == toWh
                             && !l.IsDeleted
                             && l.Status == MasterDataStatus.Enabled)
                    .OrderByDescending(l => l.IsDefault)
                    .OrderBy(l => l.Id)
                    .FirstAsync(ct);
                toLoc = defaultLoc?.Id ?? 0;
            }

            if (toLoc <= 0)
            {
                throw new BizException($"第 {line.Sort} 行调入确认必须指定目标库位", 422, 422);
            }

            var locEntity = await db.Queryable<MdLocation>()
                .Where(l => l.Id == toLoc && !l.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"第 {line.Sort} 行目标库位不存在", 422, 422);

            if (locEntity.Status != MasterDataStatus.Enabled || locEntity.WarehouseId != toWh)
            {
                throw new BizException($"第 {line.Sort} 行目标库位「{locEntity.Code}」已停用或不属于调入仓库", 422, 422);
            }

            line.ToLocationId = toLoc;

            var lot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var specs = await ResolveTransitInBarcodeSpecsAsync(db, doc, line.Id, plan.ConfirmQty, ct);

            commands.Add(PostingCommand.TransitIn(
                new InventoryDimensionKey(line.MaterialId, toWh, toLoc, lot),
                plan.ConfirmQty,
                line.InTransitId,
                InventoryChangeTypes.TransferIn,
                specs.Count > 0 ? specs : null,
                line.Id,
                remark: effectiveReason ?? context.Opinion ?? context.Reason ?? line.Remark ?? doc.Remark));

            resolvedTargets.Add((plan, toWh, toLoc));
        }

        var inBatch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{TransferDocTypes.Transfer}:{doc.Id}:execute:v{doc.Version}:{Guid.NewGuid():N}",
            SourcePage = TransferDocTypes.Transfer,
            SourceId = doc.Id,
            SourceLineId = context.LineId,
            SourceNo = doc.DocNo,
            Action = "execute",
            Remark = effectiveReason ?? context.Opinion ?? context.Reason ?? doc.Remark,
            Commands = commands
        }, ct);

        doc.PostingId = inBatch.PostingId;
        doc.ReversedPostingId = null;
        doc.ExtraFields["in_posting_id"] = inBatch.PostingId;
        if (!string.IsNullOrWhiteSpace(effectiveReason))
        {
            doc.ExtraFields["short_reason"] = effectiveReason;
        }

        for (var i = 0; i < resolvedTargets.Count; i++)
        {
            var (plan, _, _) = resolvedTargets[i];
            var line = plan.Line;
            var newIn = plan.InQty + plan.ConfirmQty;

            line.ExtraFields["in_qty"] = newIn;
            line.ExecutedQty += plan.ConfirmQty;
            line.PostingId = inBatch.PostingId;

            if (newIn < plan.OutQty && !string.IsNullOrWhiteSpace(effectiveReason))
            {
                line.ExtraFields["short_reason"] = effectiveReason;
            }

            if (i < inBatch.CommandResults.Count)
            {
                SyncBarcodeResults(doc, line.Id, inBatch.CommandResults[i].BarcodeResults, BarcodePostingActions.TransferIn);
            }
        }

        var allCompleted = doc.Lines.All(l =>
        {
            var outQ = TransferHelper.ReadDecimal(l.ExtraFields, "out_qty") ?? l.Qty;
            var inQ = TransferHelper.ReadDecimal(l.ExtraFields, "in_qty") ?? 0m;
            return outQ > 0m && inQ >= outQ;
        });

        doc.ExtraFields["transfer_status"] = allCompleted
            ? TransferStatuses.Completed
            : TransferStatuses.PartialIn;

        context.PostingResult = inBatch;
        context.Items[ExecuteCompletedFlagKey] = allCompleted;
        context.Items[ExecuteShortReasonKey] = effectiveReason;
        context.Items[ExecutePlansKey] = plans;
    }

    private async Task OnAfterExecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var allCompleted = context.Items.TryGetValue(ExecuteCompletedFlagKey, out var compObj) && compObj is true;
        var effectiveReason = context.Items.TryGetValue(ExecuteShortReasonKey, out var reasonObj) ? reasonObj as string : null;
        var inPostingId = TransferHelper.ReadLong(doc.ExtraFields, "in_posting_id") ?? doc.PostingId;
        var transferStatus = allCompleted ? TransferStatuses.Completed : TransferStatuses.PartialIn;

        await db.Updateable<WmsTransferHeader>()
            .SetColumns(h => new WmsTransferHeader
            {
                InPostingId = inPostingId,
                TransferStatus = transferStatus,
                ShortReason = string.IsNullOrWhiteSpace(effectiveReason) ? h.ShortReason : effectiveReason,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        var updatedLineIds = context.Items.TryGetValue(ExecutePlansKey, out var plansObj) && plansObj is List<TransferConfirmLinePlan> plans
            ? plans.Select(p => p.Line.Id).ToHashSet()
            : doc.Lines.Select(l => l.Id).ToHashSet();

        foreach (var line in doc.Lines.Where(l => updatedLineIds.Contains(l.Id)))
        {
            var inQty = TransferHelper.ReadDecimal(line.ExtraFields, "in_qty") ?? 0m;
            var lineReason = TransferHelper.ReadString(line.ExtraFields, "short_reason");
            await db.Updateable<WmsTransferLine>()
                .SetColumns(l => new WmsTransferLine
                {
                    InQty = inQty,
                    ExecutedQty = line.ExecutedQty,
                    ToLocationId = line.ToLocationId,
                    PostingId = inPostingId,
                    ShortReason = string.IsNullOrWhiteSpace(lineReason) ? l.ShortReason : lineReason,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }

        if (taskService is null)
        {
            return;
        }

        if (allCompleted)
        {
            await AutoCloseTasksBySourceSafelyAsync(
                context,
                TransferDocTypes.Transfer,
                doc.Id,
                "调拨单已全部调入完成，系统自动关闭任务",
                ct);
            return;
        }

        // 存在少收差异：为原单创建人生成 transfer_short_handle 任务以便调出方退回或报损
        var hasOpenShortTask = await db.Queryable<SysTask>()
            .Where(t => t.TenantId == context.TenantId
                     && !t.IsDeleted
                     && t.Type == TransferTaskTypes.TransferShortHandle
                     && t.SourceType == TransferDocTypes.Transfer
                     && t.SourceId == doc.Id
                     && t.Status != TaskStatuses.Closed
                     && t.Status != TaskStatuses.Cancelled)
            .AnyAsync(ct);

        if (hasOpenShortTask)
        {
            return;
        }

        var shortQty = doc.Lines.Sum(l =>
        {
            var outQ = TransferHelper.ReadDecimal(l.ExtraFields, "out_qty") ?? l.Qty;
            var inQ = TransferHelper.ReadDecimal(l.ExtraFields, "in_qty") ?? 0m;
            return Math.Max(0m, outQ - inQ);
        });

        var assigneeUserId = doc.CreatedBy > 0 ? doc.CreatedBy : context.UserId;
        if (assigneeUserId > 0)
        {
            bool userExists;
            using (db.WithoutDataScopeFilter())
            {
                userExists = await db.Queryable<SysUser>()
                    .AnyAsync(u => u.Id == assigneeUserId && !u.IsDeleted, ct);
            }

            if (userExists)
            {
                await CreateTaskSafelyAsync(context, new TaskCreateRequest
                {
                    Type = TransferTaskTypes.TransferShortHandle,
                    Title = $"调拨单 {doc.DocNo} 调入少收差异处理",
                    Content = $"调拨单「{doc.DocNo}」调入存在少收差异（剩余在途 {shortQty.ToString("0.######", CultureInfo.InvariantCulture)}），原因：{effectiveReason ?? "未说明"}，请调出方确认退回或报损。",
                    LinkPage = TransferDocTypes.Transfer,
                    LinkId = doc.Id,
                    AssigneeType = TaskAssigneeTypes.User,
                    AssigneeId = assigneeUserId,
                    SourceType = TransferDocTypes.Transfer,
                    SourceId = doc.Id,
                    ReporterId = context.UserId > 0 ? context.UserId : assigneeUserId
                }, ct);
            }
        }
    }

    // ==================== 内部辅助 ====================

    private async Task<(string AssigneeType, long AssigneeId)> ResolveTransferInAssigneeAsync(
        DocumentExtensionContext context,
        DocumentAggregate doc,
        CancellationToken ct)
    {
        var db = context.Db;
        var receiverUserId = TransferHelper.ReadLong(doc.ExtraFields, "receiver_user_id");
        if (receiverUserId is > 0)
        {
            bool exists;
            using (db.WithoutDataScopeFilter())
            {
                exists = await db.Queryable<SysUser>().AnyAsync(u => u.Id == receiverUserId.Value && !u.IsDeleted, ct);
            }
            if (exists)
            {
                return (TaskAssigneeTypes.User, receiverUserId.Value);
            }
        }

        var receiverRoleId = TransferHelper.ReadLong(doc.ExtraFields, "receiver_role_id");
        if (receiverRoleId is > 0)
        {
            var roleExists = await db.Queryable<SysRole>()
                .AnyAsync(r => r.Id == receiverRoleId.Value && r.TenantId == context.TenantId && !r.IsDeleted, ct);
            if (roleExists)
            {
                return (TaskAssigneeTypes.Role, receiverRoleId.Value);
            }
        }

        if (context.UserId > 0)
        {
            bool actorExists;
            using (db.WithoutDataScopeFilter())
            {
                actorExists = await db.Queryable<SysUser>().AnyAsync(u => u.Id == context.UserId && !u.IsDeleted, ct);
            }
            if (actorExists)
            {
                return (TaskAssigneeTypes.User, context.UserId);
            }
        }

        var adminRole = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted
                     && (r.Code == "admin" || r.Code == "tenant_admin" || r.Code == "super_admin"))
            .OrderBy(r => r.Id)
            .FirstAsync(ct);

        if (adminRole is not null)
        {
            return (TaskAssigneeTypes.Role, adminRole.Id);
        }

        var anyRole = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted)
            .OrderBy(r => r.Id)
            .FirstAsync(ct);

        return anyRole is not null
            ? (TaskAssigneeTypes.Role, anyRole.Id)
            : (TaskAssigneeTypes.User, 0L);
    }

    private async Task<List<BarcodePostingSpec>> ResolveBarcodeSpecsAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<DocumentBarcodeRecord> records,
        CancellationToken ct)
    {
        var specs = new List<BarcodePostingSpec>();
        foreach (var rec in records)
        {
            if (rec.BarcodeId is > 0)
            {
                specs.Add(new BarcodePostingSpec(rec.BarcodeId.Value, rec.Qty > 0m ? rec.Qty : null));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                var bc = await db.Queryable<BcBarcode>()
                    .Where(b => b.Code == rec.BarcodeCode.Trim() && !b.IsDeleted)
                    .FirstAsync(ct);
                if (bc is not null)
                {
                    if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase) && containerService is not null)
                    {
                        var container = await db.Queryable<BcContainer>()
                            .Where(c => c.Code == bc.Code && !c.IsDeleted)
                            .FirstAsync(ct);
                        if (container is not null)
                        {
                            var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, container.Id, ct);
                            specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
                            continue;
                        }
                    }

                    specs.Add(new BarcodePostingSpec(bc.Id, rec.Qty > 0m ? rec.Qty : bc.Qty));
                    continue;
                }
            }

            if (rec.ContainerId is > 0 && containerService is not null)
            {
                var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, rec.ContainerId.Value, ct);
                specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
            }
        }

        return specs;
    }

    private async Task<List<BarcodePostingSpec>> ResolveTransitInBarcodeSpecsAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        long lineId,
        decimal confirmQty,
        CancellationToken ct)
    {
        var lineBarcodes = doc.Barcodes.Where(b => b.LineId == lineId).ToList();
        if (lineBarcodes.Count == 0)
        {
            return [];
        }

        var specs = new List<BarcodePostingSpec>();
        decimal totalQty = 0m;
        foreach (var rec in lineBarcodes)
        {
            var bc = rec.BarcodeId is > 0
                ? await db.Queryable<BcBarcode>().Where(b => b.Id == rec.BarcodeId.Value && !b.IsDeleted).FirstAsync(ct)
                : (!string.IsNullOrWhiteSpace(rec.BarcodeCode)
                    ? await db.Queryable<BcBarcode>().Where(b => b.Code == rec.BarcodeCode.Trim() && !b.IsDeleted).FirstAsync(ct)
                    : null);

            if (bc is not null && string.Equals(bc.FlowStatus, BarcodeFlowStatuses.InTransit, StringComparison.OrdinalIgnoreCase))
            {
                var qty = rec.Qty > 0m ? rec.Qty : bc.Qty;
                specs.Add(new BarcodePostingSpec(bc.Id, qty));
                totalQty += qty;
            }
        }

        // 部分调入且无拆码匹配整批在途条码数量时，留待后续调入或手工处理条码，避免数量不匹配阻断部分收货
        return specs.Count > 0 && totalQty == confirmQty ? specs : [];
    }

    private static void SyncBarcodeResults(
        DocumentAggregate doc,
        long lineId,
        IReadOnlyList<BarcodePostingResult> results,
        string barcodeAction)
    {
        if (results.Count == 0)
        {
            return;
        }

        var lineRecords = doc.Barcodes.Where(b => b.LineId == lineId).ToList();
        foreach (var br in results)
        {
            var rec = lineRecords.FirstOrDefault(r => r.BarcodeId == br.BarcodeId || string.Equals(r.BarcodeCode, br.Code, StringComparison.Ordinal));
            if (rec is null)
            {
                continue;
            }

            rec.BarcodeId ??= br.BarcodeId;
            if (string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                rec.BarcodeCode = br.Code;
            }
            rec.Action = barcodeAction;
            rec.IsReversed = false;
            rec.Progress = DocProgresses.Completed;
        }
    }

    /// <summary>
    /// 在存在外层事务（如 <c>DbLockManager.ExecuteImmediateAsync</c> 创建的 SQLite 显式事务）时，
    /// 直接复用当前 <c>context.Db</c> 写入 <c>sys_task</c> / <c>sys_task_log</c>，避免 <c>TaskService</c> 内部的
    /// <c>DbTransactionHelper.ExecuteAsync</c> 提前提交外层 <c>SqliteTransaction</c>。
    /// </summary>
    private async Task CreateTaskSafelyAsync(
        DocumentExtensionContext context,
        TaskCreateRequest request,
        CancellationToken ct)
    {
        if (taskService is null)
        {
            return;
        }

        var db = context.Db;
        if (db.Ado.Transaction is null || taskService is not TaskService)
        {
            await taskService.CreateAsync(request, ct);
            return;
        }

        switch (request.AssigneeType)
        {
            case TaskAssigneeTypes.User:
            {
                bool exists;
                using (db.WithoutDataScopeFilter())
                {
                    exists = await db.Queryable<SysUser>()
                        .AnyAsync(u => u.Id == request.AssigneeId && !u.IsDeleted, ct);
                }
                if (!exists)
                {
                    throw new BizException("指派用户不存在");
                }
                break;
            }
            case TaskAssigneeTypes.Role:
            {
                var exists = await db.Queryable<SysRole>()
                    .AnyAsync(r => r.Id == request.AssigneeId && !r.IsDeleted, ct);
                if (!exists)
                {
                    throw new BizException("指派角色不存在");
                }
                break;
            }
            case TaskAssigneeTypes.Group:
            {
                var exists = await db.Queryable<SysTaskGroup>()
                    .AnyAsync(g => g.Id == request.AssigneeId && !g.IsDeleted, ct);
                if (!exists)
                {
                    throw new BizException("任务处理组不存在");
                }
                break;
            }
            default:
                throw new BizException($"不支持的指派对象类型 '{request.AssigneeType}'");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var dueAt = request.DueAt;
        if (dueAt is null && paramResolver is not null)
        {
            try
            {
                var minutes = await paramResolver.GetAsync<int>("sys.task.default_due_minutes", ct: ct);
                if (minutes > 0)
                {
                    dueAt = now.AddMinutes(minutes);
                }
            }
            catch
            {
                // 参数读取失败时退化为无截止时间，与 TaskService 保持一致
            }
        }

        var reporterId = request.ReporterId is > 0
            ? request.ReporterId.Value
            : (context.UserId > 0 ? context.UserId : 0L);

        var entity = new SysTask
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = context.TenantId,
            Type = request.Type.Trim(),
            Title = request.Title.Trim(),
            Content = request.Content,
            LinkPage = request.LinkPage?.Trim(),
            LinkId = request.LinkId,
            AssigneeType = request.AssigneeType,
            AssigneeId = request.AssigneeId,
            Status = TaskStatuses.Open,
            DueAt = dueAt,
            EscalationLevel = 0,
            SourceType = request.SourceType?.Trim(),
            SourceId = request.SourceId,
            ReporterId = reporterId,
            RequireReporterConfirm = request.RequireReporterConfirm,
            CreatedBy = context.UserId,
            CreatedAt = now,
            UpdatedBy = context.UserId,
            UpdatedAt = now
        };

        var log = new SysTaskLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = context.TenantId,
            TaskId = entity.Id,
            Action = TaskLogActions.Create,
            Note = "创建任务",
            OperatorId = context.UserId > 0 ? context.UserId : null,
            At = now,
            CreatedBy = context.UserId,
            CreatedAt = now,
            UpdatedBy = context.UserId,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        await db.Insertable(log).ExecuteCommandAsync(ct);
    }

    private async Task AutoCloseTasksBySourceSafelyAsync(
        DocumentExtensionContext context,
        string sourceType,
        long sourceId,
        string? note,
        CancellationToken ct)
    {
        if (taskService is null)
        {
            return;
        }

        var db = context.Db;
        if (db.Ado.Transaction is null || taskService is not TaskService)
        {
            await taskService.AutoCloseBySourceAsync(sourceType, sourceId, note, ct);
            return;
        }

        var normalizedType = sourceType.Trim();
        var openTasks = await db.Queryable<SysTask>()
            .Where(t => t.TenantId == context.TenantId
                     && !t.IsDeleted
                     && t.SourceType == normalizedType
                     && t.SourceId == sourceId
                     && t.Status != TaskStatuses.Closed
                     && t.Status != TaskStatuses.Cancelled)
            .ToListAsync(ct);

        if (openTasks.Count == 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var logNote = string.IsNullOrWhiteSpace(note) ? "关联单据处理完成，系统自动关闭" : note.Trim();
        var logs = new List<SysTaskLog>(openTasks.Count);
        var operatorId = context.UserId > 0 ? context.UserId : (long?)null;

        foreach (var task in openTasks)
        {
            task.Status = TaskStatuses.Closed;
            task.UpdatedBy = context.UserId;
            task.UpdatedAt = now;
            logs.Add(new SysTaskLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                TaskId = task.Id,
                Action = TaskLogActions.Confirm,
                Note = logNote,
                OperatorId = operatorId,
                At = now,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            });
        }

        await db.Updateable(openTasks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        await db.Insertable(logs).ExecuteCommandAsync(ct);
    }
}
