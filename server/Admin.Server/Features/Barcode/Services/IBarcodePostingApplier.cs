using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.SerialRules;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 换码时的库存联动扩展上下文（供 WP8 库存中心订阅更新库存条码引用/台账关联）。
/// </summary>
public sealed record BarcodeReplaceContext(
    long TenantId,
    long OldBarcodeId,
    string OldCode,
    long NewBarcodeId,
    string NewCode,
    long? MaterialId,
    string? LotNo,
    decimal Qty,
    long? WarehouseId,
    long? LocationId,
    long? ContainerId,
    long OperatorId,
    DateTime OccurredAt,
    string? TraceId);

/// <summary>
/// 换码库存扩展钩子接口（Spec §10.4：换码后继承容器与库存归属）。
/// </summary>
public interface IBarcodeReplaceStockHook
{
    Task OnBarcodeReplacedAsync(BarcodeReplaceContext context, CancellationToken ct = default);
}

/// <summary>过账内核驱动的条码状态变更动作常量（Spec §10.1 &amp; §11.7）。</summary>
public static class BarcodePostingActions
{
    public const string Receive = "receive";
    public const string Inspect = "inspect";
    public const string Putaway = "putaway";
    public const string Move = "move";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
    public const string Issue = "issue";
    public const string ScrapIssue = "scrap_issue";
    public const string Return = "return";
    public const string Reverse = "reverse";
}

/// <summary>过账内核单条条码指令。</summary>
public sealed record BarcodePostingCommand(
    long BarcodeId,
    string Action,
    string DocPage,
    long DocId,
    string? DocNo = null,
    decimal? Qty = null,
    long? WarehouseId = null,
    long? LocationId = null,
    long? ContainerId = null,
    string? QualityStatus = null,
    bool UnpackFromContainer = false,
    string? RestoreFlowStatus = null,
    string? RestoreQualityStatus = null,
    long? RestoreWarehouseId = null,
    long? RestoreLocationId = null,
    long? RestoreContainerId = null,
    string? Remark = null);

/// <summary>过账内核单条条码变更结果。</summary>
public sealed record BarcodePostingResult(
    long BarcodeId,
    string Code,
    long? SplitChildBarcodeId,
    string? SplitChildCode,
    decimal AffectedQty,
    string FlowStatus,
    string QualityStatus);

/// <summary>
/// 供 WP8 库存过账内核调用的条码状态变更应用器接口（Spec §10.1：条码状态只能由单据通过过账内核或条码操作改变）。
/// </summary>
public interface IBarcodePostingApplier
{
    Task<BarcodePostingResult> ApplyAsync(BarcodePostingCommand command, CancellationToken ct = default);

    Task<IReadOnlyList<BarcodePostingResult>> ApplyBatchAsync(
        IReadOnlyList<BarcodePostingCommand> commands,
        CancellationToken ct = default);
}

/// <summary>
/// 默认条码过账状态应用器实现：负责检验挂起、流转/质量/仓位迁移、批号码部分出库自动拆新码及履历/关系落库。
/// </summary>
public sealed class BarcodePostingApplier(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IBarcodePostingApplier
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<BarcodePostingResult> ApplyAsync(BarcodePostingCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var results = await ApplyBatchAsync([command], ct);
        return results[0];
    }

    public async Task<IReadOnlyList<BarcodePostingResult>> ApplyBatchAsync(
        IReadOnlyList<BarcodePostingCommand> commands,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commands);
        if (commands.Count == 0)
        {
            return [];
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var operatorId = currentUser.UserId ?? 0;

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var orderedIds = commands
                .Select(c => c.BarcodeId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            await dbLockManager.LockRowsAsync(db, "bc_barcode", orderedIds, ct);

            var barcodes = (await db.Queryable<BcBarcode>()
                    .Where(b => orderedIds.Contains(b.Id))
                    .ToListAsync(ct))
                .ToDictionary(b => b.Id);

            if (barcodes.Count != orderedIds.Count)
            {
                var missingId = orderedIds.First(id => !barcodes.ContainsKey(id));
                throw new BizException($"条码记录 {missingId} 不存在", 404, 404);
            }

            if (db.DbMaintenance.IsAnyTable("lc_hold", false))
            {
                var held = await db.Queryable<LcHold>()
                    .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                             && orderedIds.Contains(h.RecordId)
                             && h.IsActive)
                    .FirstAsync(ct);

                if (held is not null)
                {
                    var heldCode = barcodes.TryGetValue(held.RecordId, out var bc) ? bc.Code : held.RecordId.ToString();
                    throw new BizException($"条码「{heldCode}」已挂起，不允许执行当前过账操作（原因：{held.Reason}）", 422, 422);
                }
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var results = new List<BarcodePostingResult>(commands.Count);
            var logsToInsert = new List<BcBarcodeLog>();
            var relationsToInsert = new List<BcBarcodeRelation>();
            var newBarcodesToInsert = new List<BcBarcode>();
            var updatedBarcodes = new Dictionary<long, BcBarcode>();

            foreach (var cmd in commands)
            {
                var barcode = barcodes[cmd.BarcodeId];
                if (!string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{barcode.Code}」已作废，不能执行过账操作", 422, 422);
                }

                var result = await ApplySingleCommandAsync(
                    tenantId,
                    operatorId,
                    now,
                    traceId,
                    barcode,
                    cmd,
                    logsToInsert,
                    relationsToInsert,
                    newBarcodesToInsert,
                    ct);

                updatedBarcodes[barcode.Id] = barcode;
                results.Add(result);
            }

            foreach (var entity in updatedBarcodes.Values)
            {
                entity.UpdatedBy = operatorId;
                entity.UpdatedAt = now;
                await db.Updateable(entity)
                    .UpdateColumns(b => new
                    {
                        b.Qty,
                        b.FlowStatus,
                        b.QualityStatus,
                        b.WarehouseId,
                        b.LocationId,
                        b.ContainerId,
                        b.InDate,
                        b.UpdatedBy,
                        b.UpdatedAt
                    })
                    .ExecuteCommandAsync(ct);
            }

            foreach (var chunk in newBarcodesToInsert.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in relationsToInsert.Chunk(50))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in logsToInsert.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            return (IReadOnlyList<BarcodePostingResult>)results;
        }, ct);
    }

    private async Task<BarcodePostingResult> ApplySingleCommandAsync(
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        BcBarcode barcode,
        BarcodePostingCommand cmd,
        List<BcBarcodeLog> logsToInsert,
        List<BcBarcodeRelation> relationsToInsert,
        List<BcBarcode> newBarcodesToInsert,
        CancellationToken ct)
    {
        var action = cmd.Action.Trim().ToLowerInvariant();
        var oldQty = barcode.Qty;
        var oldWh = barcode.WarehouseId;
        var oldLoc = barcode.LocationId;
        var oldContainer = barcode.ContainerId;
        var oldQuality = barcode.QualityStatus;

        switch (action)
        {
            case BarcodePostingActions.Receive:
                barcode.FlowStatus = BarcodeFlowStatuses.Received;
                barcode.WarehouseId = cmd.WarehouseId;
                barcode.LocationId = cmd.LocationId;
                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Receive, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.Inspect:
                if (!BarcodeQualityStatuses.IsValid(cmd.QualityStatus))
                {
                    throw new BizException($"非法的检验质量状态 '{cmd.QualityStatus}'", 422, 422);
                }

                barcode.QualityStatus = BarcodeQualityStatuses.Normalize(cmd.QualityStatus);
                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Inspect, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.Putaway:
            case BarcodePostingActions.Return:
                barcode.FlowStatus = BarcodeFlowStatuses.InStock;
                barcode.WarehouseId = cmd.WarehouseId;
                barcode.LocationId = cmd.LocationId;
                barcode.InDate ??= now;
                if (!string.IsNullOrWhiteSpace(cmd.QualityStatus))
                {
                    if (!BarcodeQualityStatuses.IsValid(cmd.QualityStatus))
                    {
                        throw new BizException($"非法的质量状态 '{cmd.QualityStatus}'", 422, 422);
                    }
                    barcode.QualityStatus = BarcodeQualityStatuses.Normalize(cmd.QualityStatus);
                }

                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id,
                    action == BarcodePostingActions.Return ? BarcodeActions.Return : BarcodeActions.Putaway,
                    cmd, oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.Move:
                barcode.FlowStatus = BarcodeFlowStatuses.InStock;
                barcode.WarehouseId = cmd.WarehouseId;
                barcode.LocationId = cmd.LocationId;
                if (cmd.UnpackFromContainer)
                {
                    barcode.ContainerId = null;
                }
                else if (cmd.ContainerId.HasValue)
                {
                    barcode.ContainerId = cmd.ContainerId;
                }

                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Move, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.TransferOut:
                barcode.FlowStatus = BarcodeFlowStatuses.InTransit;
                barcode.WarehouseId = null;
                barcode.LocationId = null;
                if (cmd.UnpackFromContainer)
                {
                    barcode.ContainerId = null;
                }

                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.TransferOut, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, null, null,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.TransferIn:
                barcode.FlowStatus = BarcodeFlowStatuses.InStock;
                barcode.WarehouseId = cmd.WarehouseId;
                barcode.LocationId = cmd.LocationId;
                barcode.InDate ??= now;

                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.TransferIn, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            case BarcodePostingActions.Issue:
            case BarcodePostingActions.ScrapIssue:
                return await ApplyIssueAsync(
                    tenantId,
                    operatorId,
                    now,
                    traceId,
                    barcode,
                    cmd,
                    isScrap: action == BarcodePostingActions.ScrapIssue,
                    logsToInsert,
                    relationsToInsert,
                    newBarcodesToInsert,
                    ct);

            case BarcodePostingActions.Reverse:
                if (string.IsNullOrWhiteSpace(cmd.RestoreFlowStatus) || !BarcodeFlowStatuses.IsValid(cmd.RestoreFlowStatus))
                {
                    throw new BizException("冲销恢复的流转状态无效", 422, 422);
                }

                barcode.FlowStatus = BarcodeFlowStatuses.Normalize(cmd.RestoreFlowStatus);
                barcode.WarehouseId = cmd.RestoreWarehouseId;
                barcode.LocationId = cmd.RestoreLocationId;
                barcode.ContainerId = cmd.RestoreContainerId;
                if (!string.IsNullOrWhiteSpace(cmd.RestoreQualityStatus))
                {
                    barcode.QualityStatus = BarcodeQualityStatuses.Normalize(cmd.RestoreQualityStatus);
                }

                logsToInsert.Add(CreateLog(
                    tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Return, cmd,
                    oldQty, 0m, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                    oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));
                return new BarcodePostingResult(barcode.Id, barcode.Code, null, null, barcode.Qty, barcode.FlowStatus, barcode.QualityStatus);

            default:
                throw new BizException($"不支持的条码过账动作 '{cmd.Action}'", 422, 422);
        }
    }

    private async Task<BarcodePostingResult> ApplyIssueAsync(
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        BcBarcode barcode,
        BarcodePostingCommand cmd,
        bool isScrap,
        List<BcBarcodeLog> logsToInsert,
        List<BcBarcodeRelation> relationsToInsert,
        List<BcBarcode> newBarcodesToInsert,
        CancellationToken ct)
    {
        var oldQty = barcode.Qty;
        var oldWh = barcode.WarehouseId;
        var oldLoc = barcode.LocationId;
        var oldContainer = barcode.ContainerId;
        var oldQuality = barcode.QualityStatus;

        var issueQty = cmd.Qty ?? barcode.Qty;
        if (issueQty <= 0m || issueQty > barcode.Qty)
        {
            throw new BizException($"条码「{barcode.Code}」出库数量 {issueQty} 超出当前数量 {barcode.Qty}", 422, 422);
        }

        // Spec §10.4：批号码部分出库时固定拆出新码随货出库，原码保留剩余数量仍在库
        if (issueQty < barcode.Qty)
        {
            if (!string.Equals(barcode.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{barcode.Code}」为非批号码，不支持部分出库拆零", 422, 422);
            }

            var childCode = await serialGenerator.NextAsync(
                tenantId,
                BarcodeSerialRuleCodes.LotBarcode,
                fallbackPattern: BarcodeSerialRuleCodes.DefaultLotPattern,
                ct: ct);

            var childId = SnowFlakeSingle.Instance.NextId();
            var childQuality = isScrap ? BarcodeQualityStatuses.Scrapped : barcode.QualityStatus;

            var child = new BcBarcode
            {
                Id = childId,
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                Code = childCode,
                Kind = BarcodeKinds.Lot,
                MaterialId = barcode.MaterialId,
                LotNo = barcode.LotNo,
                Qty = issueQty,
                UomId = barcode.UomId,
                FlowStatus = BarcodeFlowStatuses.Issued,
                ValidStatus = BarcodeValidStatuses.Normal,
                QualityStatus = childQuality,
                WarehouseId = null,
                LocationId = null,
                ContainerId = null,
                ProduceDate = barcode.ProduceDate,
                ExpireDate = barcode.ExpireDate,
                InDate = barcode.InDate,
                GenerateBatchId = barcode.GenerateBatchId,
                SourcePage = barcode.SourcePage,
                SourceId = barcode.SourceId,
                SourceLineId = barcode.SourceLineId
            };
            newBarcodesToInsert.Add(child);

            barcode.Qty -= issueQty;

            relationsToInsert.Add(new BcBarcodeRelation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                ParentId = barcode.Id,
                ChildId = childId,
                Type = BarcodeRelationTypes.Split,
                Qty = issueQty,
                OperatorId = operatorId,
                OccurredAt = now,
                TraceId = traceId
            });

            logsToInsert.Add(CreateLog(
                tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Split, cmd,
                oldQty, -issueQty, barcode.Qty, oldWh, oldLoc, barcode.WarehouseId, barcode.LocationId,
                oldContainer, barcode.ContainerId, oldQuality, barcode.QualityStatus));

            logsToInsert.Add(CreateLog(
                tenantId, operatorId, now, traceId, childId, BarcodeActions.Issue, cmd,
                0m, issueQty, issueQty, oldWh, oldLoc, null, null,
                oldContainer, null, oldQuality, childQuality));

            return new BarcodePostingResult(
                barcode.Id,
                barcode.Code,
                childId,
                childCode,
                issueQty,
                barcode.FlowStatus,
                barcode.QualityStatus);
        }

        // 整码出库 / 报废出库
        barcode.FlowStatus = BarcodeFlowStatuses.Issued;
        if (isScrap)
        {
            barcode.QualityStatus = BarcodeQualityStatuses.Scrapped;
        }
        barcode.WarehouseId = null;
        barcode.LocationId = null;
        barcode.ContainerId = null;

        logsToInsert.Add(CreateLog(
            tenantId, operatorId, now, traceId, barcode.Id, BarcodeActions.Issue, cmd,
            oldQty, 0m, barcode.Qty, oldWh, oldLoc, null, null,
            oldContainer, null, oldQuality, barcode.QualityStatus));

        return new BarcodePostingResult(
            barcode.Id,
            barcode.Code,
            null,
            null,
            issueQty,
            barcode.FlowStatus,
            barcode.QualityStatus);
    }

    private static BcBarcodeLog CreateLog(
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        long barcodeId,
        string action,
        BarcodePostingCommand cmd,
        decimal qtyBefore,
        decimal qtyDelta,
        decimal qtyAfter,
        long? fromWh,
        long? fromLoc,
        long? toWh,
        long? toLoc,
        long? fromContainer,
        long? toContainer,
        string? fromQuality,
        string? toQuality)
        => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now,
            IsDeleted = false,
            BarcodeId = barcodeId,
            Action = action,
            DocPage = cmd.DocPage,
            DocId = cmd.DocId,
            DocNo = cmd.DocNo,
            QtyBefore = qtyBefore,
            QtyDelta = qtyDelta,
            QtyAfter = qtyAfter,
            FromWarehouseId = fromWh,
            FromLocationId = fromLoc,
            ToWarehouseId = toWh,
            ToLocationId = toLoc,
            FromContainerId = fromContainer,
            ToContainerId = toContainer,
            FromQualityStatus = fromQuality,
            ToQualityStatus = toQuality,
            OperatorId = operatorId,
            OccurredAt = now,
            TraceId = traceId,
            Remark = cmd.Remark
        };
}
