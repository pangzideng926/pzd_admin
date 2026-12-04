using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存四层一致性核对服务实现（Spec §11.3）：
/// - C-01：单品/批号管控物料的在库正常条码合计 = inv_balance.OnHand（双向核对）；
/// - C-02：inv_ledger 按维度累计净入出量 = inv_balance.OnHand（双向核对）；
/// - C-03：每行 inv_balance 满足 OnHand &gt;= 0、Locked &gt;= 0、Reserved &gt;= 0、Locked + Reserved &lt;= OnHand；
/// - C-04：inv_in_transit 未确认余额之和 = 调拨在途净流水；
/// - C-05：inv_balance.reserved = SUM(active inv_reservation remaining)；
/// 发现不一致时绝不静默修正，仅写 inv_check_result(mismatch) 并将对应 inv_balance.NeedsCheck 置为 true。
/// </summary>
public sealed class InventoryConsistencyService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IInventoryConsistencyService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<InvCheckRunSummaryDto> RunCheckAsync(CancellationToken ct = default)
    {
        var (tenantId, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var checkDate = now.Date;
            var runId = $"CHK-{now:yyyyMMddHHmmss}-{SnowFlakeSingle.Instance.NextId()}";
            var traceId = TraceContext.CurrentTraceId;

            var balances = await db.Queryable<InvBalance>()
                .OrderBy(b => b.Id)
                .ToListAsync(ct);

            var balanceByDim = balances.ToDictionary(
                b => new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo));

            var materials = await db.Queryable<MdMaterial>()
                .ToListAsync(ct);
            var materialById = materials.ToDictionary(m => m.Id);

            var whIds = balances.Select(b => b.WarehouseId).Distinct().ToList();
            var locIds = balances.Select(b => b.LocationId).Distinct().ToList();

            var barcodes = db.DbMaintenance.IsAnyTable("bc_barcode", false)
                ? await db.Queryable<BcBarcode>()
                    .Where(b => b.ValidStatus == BarcodeValidStatuses.Normal
                             && b.FlowStatus == BarcodeFlowStatuses.InStock
                             && b.MaterialId.HasValue
                             && b.WarehouseId.HasValue
                             && b.LocationId.HasValue)
                    .ToListAsync(ct)
                : [];

            var ledgers = await db.Queryable<InvLedger>()
                .OrderBy(l => l.Id)
                .ToListAsync(ct);

            var barcodedLedgerIds = db.DbMaintenance.IsAnyTable("inv_ledger_barcode", false)
                ? (await db.Queryable<InvLedgerBarcode>()
                        .Select(lb => lb.LedgerId)
                        .ToListAsync(ct))
                    .ToHashSet()
                : [];

            var transits = await db.Queryable<InvInTransit>()
                .ToListAsync(ct);

            var needsCheckBalanceIds = new HashSet<long>();
            var checkRows = new List<InvCheckResult>();
            var totalEvaluated = 0;

            // ==================== C-01：条码层与现存量双向核对 ====================
            var trackedMaterialIds = materials
                .Where(m => string.Equals(m.ControlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(m.ControlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Id)
                .ToHashSet();

            var unbarcodedLedgerNetByDim = ledgers
                .Where(l => trackedMaterialIds.Contains(l.MaterialId) && !barcodedLedgerIds.Contains(l.Id))
                .GroupBy(l => new InventoryDimensionKey(l.MaterialId, l.WarehouseId, l.LocationId, l.LotNo))
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(x => string.Equals(x.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase)
                        ? x.Qty
                        : -x.Qty));

            // 统计在库补码（BindInStock）已把无码库存转化为有码库存的数量，避免后续 C-01 重复把已补码量视为无码流水净额
            var boundInStockByDim = new Dictionary<InventoryDimensionKey, decimal>();
            if (db.DbMaintenance.IsAnyTable("bc_barcode_log", false)
                && db.DbMaintenance.IsAnyTable("bc_barcode", false))
            {
                var bindLogs = await db.Queryable<BcBarcodeLog>()
                    .Where(l => l.Action == BarcodeActions.BindInStock)
                    .ToListAsync(ct);

                if (bindLogs.Count > 0)
                {
                    var bindBcIds = bindLogs.Select(l => l.BarcodeId).Distinct().ToList();
                    var bindBarcodeById = (await db.Queryable<BcBarcode>()
                            .Where(b => bindBcIds.Contains(b.Id))
                            .ToListAsync(ct))
                        .ToDictionary(b => b.Id);

                    var splitOrMergedParentIds = db.DbMaintenance.IsAnyTable("bc_barcode_relation", false)
                        ? (await db.Queryable<BcBarcodeRelation>()
                                .Where(r => bindBcIds.Contains(r.ParentId))
                                .Select(r => r.ParentId)
                                .ToListAsync(ct))
                            .ToHashSet()
                        : [];

                    foreach (var log in bindLogs)
                    {
                        if (!bindBarcodeById.TryGetValue(log.BarcodeId, out var bc) || !bc.MaterialId.HasValue)
                        {
                            continue;
                        }

                        // 若补码条码尚在库时被直接作废且无拆并换码子码替代，则不扣减无码净额（由 C-01 暴露缺码）
                        if (string.Equals(bc.ValidStatus, BarcodeValidStatuses.Void, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(bc.FlowStatus, BarcodeFlowStatuses.InStock, StringComparison.OrdinalIgnoreCase)
                            && !splitOrMergedParentIds.Contains(bc.Id))
                        {
                            continue;
                        }

                        var whId = log.ToWarehouseId ?? bc.WarehouseId;
                        var locId = log.ToLocationId ?? bc.LocationId;
                        if (!whId.HasValue || !locId.HasValue)
                        {
                            continue;
                        }

                        var dim = new InventoryDimensionKey(
                            bc.MaterialId.Value,
                            whId.Value,
                            locId.Value,
                            InventoryLotHelper.NormalizeLotNo(bc.LotNo));
                        var boundQty = log.QtyAfter > 0m ? log.QtyAfter.Value : Math.Abs(log.QtyDelta ?? 0m);
                        boundInStockByDim[dim] = boundInStockByDim.GetValueOrDefault(dim) + boundQty;
                    }
                }
            }

            var barcodeQtyByDim = barcodes
                .Where(b => b.MaterialId.HasValue && (trackedMaterialIds.Contains(b.MaterialId.Value)
                                                      || b.Kind is BarcodeKinds.Unit or BarcodeKinds.Lot))
                .GroupBy(b => new InventoryDimensionKey(
                    b.MaterialId!.Value,
                    b.WarehouseId!.Value,
                    b.LocationId!.Value,
                    InventoryLotHelper.NormalizeLotNo(b.LotNo)))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));

            var c01Dims = balanceByDim.Keys
                .Where(k => trackedMaterialIds.Contains(k.MaterialId))
                .Union(barcodeQtyByDim.Keys)
                .OrderBy(k => k)
                .ToList();

            var c01Mismatches = 0;
            foreach (var dim in c01Dims)
            {
                totalEvaluated++;
                balanceByDim.TryGetValue(dim, out var bal);
                barcodeQtyByDim.TryGetValue(dim, out var bcQty);
                var balQty = bal?.OnHand ?? 0m;
                var unbarcodedNet = Math.Max(0m, unbarcodedLedgerNetByDim.GetValueOrDefault(dim, 0m) - boundInStockByDim.GetValueOrDefault(dim, 0m));
                var expectedBarcodeQty = Math.Max(0m, balQty - unbarcodedNet);
                var diff = expectedBarcodeQty - bcQty;

                if (diff != 0m)
                {
                    c01Mismatches++;
                    var marked = bal is not null;
                    if (bal is not null)
                    {
                        needsCheckBalanceIds.Add(bal.Id);
                    }

                    var message = unbarcodedNet > 0m
                        ? $"条码在库合计 {bcQty:0.######} 与应有条码在库 {expectedBarcodeQty:0.######}（账面 {balQty:0.######}，无码流水净额 {unbarcodedNet:0.######}）不一致"
                        : $"条码在库合计 {bcQty:0.######} 与账面在库 {balQty:0.######} 不一致";

                    checkRows.Add(CreateCheckRow(
                        tenantId, userId, now, checkDate, runId, traceId,
                        InventoryCheckRules.C01, InventoryCheckStatuses.Mismatch,
                        dim.MaterialId, dim.WarehouseId, dim.LocationId, dim.NormalizedLotNo,
                        expectedBarcodeQty, bcQty, diff,
                        diff > 0m ? "balance_over" : "balance_short",
                        marked,
                        message));
                }
            }

            if (c01Mismatches == 0)
            {
                totalEvaluated = Math.Max(totalEvaluated, 1);
                var totalBal = c01Dims.Sum(d => balanceByDim.TryGetValue(d, out var b) ? b.OnHand : 0m);
                var totalBc = barcodeQtyByDim.Values.Sum();
                checkRows.Add(CreateCheckRow(
                    tenantId, userId, now, checkDate, runId, traceId,
                    InventoryCheckRules.C01, InventoryCheckStatuses.Pass,
                    null, null, null, null,
                    totalBal, totalBc, 0m, "matched", false,
                    $"条码层与现存量核对一致（共核对 {c01Dims.Count} 个维度）"));
            }

            // ==================== C-02：流水累计与现存量双向核对 ====================
            var ledgerNetByDim = ledgers
                .GroupBy(l => new InventoryDimensionKey(l.MaterialId, l.WarehouseId, l.LocationId, l.LotNo))
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(x => string.Equals(x.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase)
                        ? x.Qty
                        : -x.Qty));

            var c02Dims = balanceByDim.Keys
                .Union(ledgerNetByDim.Keys)
                .OrderBy(k => k)
                .ToList();

            var c02Mismatches = 0;
            foreach (var dim in c02Dims)
            {
                totalEvaluated++;
                balanceByDim.TryGetValue(dim, out var bal);
                ledgerNetByDim.TryGetValue(dim, out var netQty);
                var balQty = bal?.OnHand ?? 0m;
                var diff = balQty - netQty;

                if (diff != 0m)
                {
                    c02Mismatches++;
                    var marked = bal is not null;
                    if (bal is not null)
                    {
                        needsCheckBalanceIds.Add(bal.Id);
                    }

                    checkRows.Add(CreateCheckRow(
                        tenantId, userId, now, checkDate, runId, traceId,
                        InventoryCheckRules.C02, InventoryCheckStatuses.Mismatch,
                        dim.MaterialId, dim.WarehouseId, dim.LocationId, dim.NormalizedLotNo,
                        balQty, netQty, diff,
                        diff > 0m ? "balance_over" : "balance_short",
                        marked,
                        $"流水累计净额 {netQty:0.######} 与账面在库 {balQty:0.######} 不一致"));
                }
            }

            if (c02Mismatches == 0)
            {
                totalEvaluated = Math.Max(totalEvaluated, 1);
                var totalBal = balances.Sum(b => b.OnHand);
                var totalNet = ledgerNetByDim.Values.Sum();
                checkRows.Add(CreateCheckRow(
                    tenantId, userId, now, checkDate, runId, traceId,
                    InventoryCheckRules.C02, InventoryCheckStatuses.Pass,
                    null, null, null, null,
                    totalBal, totalNet, 0m, "matched", false,
                    $"库存流水累计与现存量核对一致（共核对 {c02Dims.Count} 个维度）"));
            }

            // ==================== C-03：现存量行约束检查 ====================
            var c03Mismatches = 0;
            foreach (var bal in balances)
            {
                totalEvaluated++;
                if (bal.OnHand < 0m || bal.Locked < 0m || bal.Reserved < 0m || (bal.Locked + bal.Reserved) > bal.OnHand)
                {
                    c03Mismatches++;
                    needsCheckBalanceIds.Add(bal.Id);
                    var diff = bal.OnHand < 0m
                        ? bal.OnHand
                        : bal.Locked < 0m
                            ? bal.Locked
                            : bal.Reserved < 0m
                                ? bal.Reserved
                                : (bal.Locked + bal.Reserved) - bal.OnHand;
                    checkRows.Add(CreateCheckRow(
                        tenantId, userId, now, checkDate, runId, traceId,
                        InventoryCheckRules.C03, InventoryCheckStatuses.Mismatch,
                        bal.MaterialId, bal.WarehouseId, bal.LocationId, bal.LotNo,
                        bal.OnHand, bal.Locked + bal.Reserved, diff,
                        "invariant_violation", true,
                        $"现存量不满足约束：OnHand={bal.OnHand:0.######}, Locked={bal.Locked:0.######}, Reserved={bal.Reserved:0.######}"));
                }
            }

            if (c03Mismatches == 0)
            {
                totalEvaluated = Math.Max(totalEvaluated, 1);
                checkRows.Add(CreateCheckRow(
                    tenantId, userId, now, checkDate, runId, traceId,
                    InventoryCheckRules.C03, InventoryCheckStatuses.Pass,
                    null, null, null, null,
                    balances.Sum(b => b.OnHand), balances.Sum(b => b.Locked + b.Reserved), 0m, "matched", false,
                    $"现存量行约束（OnHand>=0, Locked>=0, Reserved>=0, Locked+Reserved<=OnHand）全部通过（共 {balances.Count} 行）"));
            }

            // ==================== C-04：在途记录与调拨流水核对 ====================
            totalEvaluated++;
            var openTransitSum = transits
                .Where(t => t.Status is InventoryInTransitStatuses.Open or InventoryInTransitStatuses.Partial)
                .Sum(t => t.Qty - t.ConfirmedQty);

            var invalidTransits = transits
                .Where(t => t.ConfirmedQty < 0m || t.ConfirmedQty > t.Qty)
                .ToList();

            decimal ledgerTransitNet = 0m;
            foreach (var l in ledgers)
            {
                if (string.Equals(l.ChangeType, InventoryChangeTypes.TransferOut, StringComparison.OrdinalIgnoreCase))
                {
                    ledgerTransitNet += string.Equals(l.Direction, InventoryDirections.Out, StringComparison.OrdinalIgnoreCase)
                        ? l.Qty
                        : -l.Qty;
                }
                else if (string.Equals(l.ChangeType, InventoryChangeTypes.TransferIn, StringComparison.OrdinalIgnoreCase))
                {
                    ledgerTransitNet += string.Equals(l.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase)
                        ? -l.Qty
                        : l.Qty;
                }
            }

            var transitDiff = openTransitSum - ledgerTransitNet;
            if (transitDiff != 0m || invalidTransits.Count > 0)
            {
                if (invalidTransits.Count > 0)
                {
                    foreach (var inv in invalidTransits)
                    {
                        checkRows.Add(CreateCheckRow(
                            tenantId, userId, now, checkDate, runId, traceId,
                            InventoryCheckRules.C04, InventoryCheckStatuses.Mismatch,
                            inv.MaterialId, inv.FromWarehouseId, inv.FromLocationId, inv.LotNo,
                            inv.Qty - inv.ConfirmedQty, ledgerTransitNet, inv.ConfirmedQty - inv.Qty,
                            "transit_invalid", false,
                            $"在途记录 {inv.Id} 已确认数量 {inv.ConfirmedQty:0.######} 超出调出数量 {inv.Qty:0.######}"));
                    }
                }

                if (transitDiff != 0m)
                {
                    checkRows.Add(CreateCheckRow(
                        tenantId, userId, now, checkDate, runId, traceId,
                        InventoryCheckRules.C04, InventoryCheckStatuses.Mismatch,
                        null, null, null, null,
                        openTransitSum, ledgerTransitNet, transitDiff,
                        transitDiff > 0m ? "transit_over" : "transit_short", false,
                        $"在途未确认合计 {openTransitSum:0.######} 与调拨在途净流水 {ledgerTransitNet:0.######} 不一致"));
                }
            }
            else
            {
                checkRows.Add(CreateCheckRow(
                    tenantId, userId, now, checkDate, runId, traceId,
                    InventoryCheckRules.C04, InventoryCheckStatuses.Pass,
                    null, null, null, null,
                    openTransitSum, ledgerTransitNet, 0m, "matched", false,
                    $"在途记录与调拨在途流水一致（在途合计 {openTransitSum:0.######}）"));
            }

            // ==================== C-05：预留合计与现存量 Reserved 核对 ====================
            if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
            {
                var activeReservations = await db.Queryable<InvReservation>()
                    .Where(r => r.Status == InventoryReservationStatuses.Active)
                    .ToListAsync(ct);

                var activeReservedByDim = activeReservations
                    .GroupBy(r => new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo))
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQty));

                var c05Dims = balanceByDim.Keys
                    .Union(activeReservedByDim.Keys)
                    .OrderBy(k => k)
                    .ToList();

                var c05Mismatches = 0;
                foreach (var dim in c05Dims)
                {
                    totalEvaluated++;
                    balanceByDim.TryGetValue(dim, out var bal);
                    var balReserved = bal?.Reserved ?? 0m;
                    var actualReserved = activeReservedByDim.GetValueOrDefault(dim, 0m);
                    var diff = balReserved - actualReserved;

                    if (diff != 0m)
                    {
                        c05Mismatches++;
                        var marked = bal is not null;
                        if (bal is not null)
                        {
                            needsCheckBalanceIds.Add(bal.Id);
                        }

                        checkRows.Add(CreateCheckRow(
                            tenantId, userId, now, checkDate, runId, traceId,
                            InventoryCheckRules.C05, InventoryCheckStatuses.Mismatch,
                            dim.MaterialId, dim.WarehouseId, dim.LocationId, dim.NormalizedLotNo,
                            balReserved, actualReserved, diff,
                            diff > 0m ? "reserved_over" : "reserved_short",
                            marked,
                            $"有效预留剩余合计 {actualReserved:0.######} 与账面预留 {balReserved:0.######} 不一致"));
                    }
                }

                if (c05Mismatches == 0)
                {
                    totalEvaluated = Math.Max(totalEvaluated, 1);
                    checkRows.Add(CreateCheckRow(
                        tenantId, userId, now, checkDate, runId, traceId,
                        InventoryCheckRules.C05, InventoryCheckStatuses.Pass,
                        null, null, null, null,
                        balances.Sum(b => b.Reserved), activeReservedByDim.Values.Sum(), 0m, "matched", false,
                        $"库存预留守恒核对一致（共核对 {c05Dims.Count} 个维度）"));
                }
            }

            // 标记待核及恢复一致行复位（绝不修改 OnHand / Locked）
            var newlyMarkedCount = 0;
            var toResetBalances = balances
                .Where(b => b.NeedsCheck && !needsCheckBalanceIds.Contains(b.Id))
                .ToList();
            var toTouchIds = needsCheckBalanceIds
                .Concat(toResetBalances.Select(b => b.Id))
                .Distinct()
                .OrderBy(id => id)
                .ToList();
            if (toTouchIds.Count > 0)
            {
                await dbLockManager.LockRowsAsync(db, "inv_balance", toTouchIds, ct);
                foreach (var bal in balances.Where(b => needsCheckBalanceIds.Contains(b.Id)))
                {
                    if (!bal.NeedsCheck)
                    {
                        newlyMarkedCount++;
                    }
                    bal.NeedsCheck = true;
                    bal.UpdatedBy = userId;
                    bal.UpdatedAt = now;
                    await db.Updateable(bal)
                        .UpdateColumns(b => new { b.NeedsCheck, b.UpdatedBy, b.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }

                foreach (var bal in toResetBalances)
                {
                    bal.NeedsCheck = false;
                    bal.UpdatedBy = userId;
                    bal.UpdatedAt = now;
                    await db.Updateable(bal)
                        .UpdateColumns(b => new { b.NeedsCheck, b.UpdatedBy, b.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }

            foreach (var chunk in checkRows.Chunk(50))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            var matNameIds = checkRows.Where(r => r.MaterialId.HasValue).Select(r => r.MaterialId!.Value).Distinct().ToList();
            var allWhIds = checkRows.Where(r => r.WarehouseId.HasValue).Select(r => r.WarehouseId!.Value).Concat(whIds).Distinct().ToList();
            var allLocIds = checkRows.Where(r => r.LocationId.HasValue).Select(r => r.LocationId!.Value).Concat(locIds).Distinct().ToList();

            var extraMatIds = matNameIds.Where(id => !materialById.ContainsKey(id)).ToList();
            if (extraMatIds.Count > 0)
            {
                foreach (var m in await db.Queryable<MdMaterial>().Where(x => extraMatIds.Contains(x.Id)).ToListAsync(ct))
                {
                    materialById[m.Id] = m;
                }
            }

            var whMap = allWhIds.Count == 0
                ? []
                : (await db.Queryable<MdWarehouse>().Where(w => allWhIds.Contains(w.Id)).ToListAsync(ct))
                    .ToDictionary(w => w.Id);

            var locMap = allLocIds.Count == 0
                ? []
                : (await db.Queryable<MdLocation>().Where(l => allLocIds.Contains(l.Id)).ToListAsync(ct))
                    .ToDictionary(l => l.Id);

            var resultDtos = checkRows.Select(r =>
            {
                var mat = r.MaterialId.HasValue && materialById.TryGetValue(r.MaterialId.Value, out var m) ? m : null;
                var wh = r.WarehouseId.HasValue && whMap.TryGetValue(r.WarehouseId.Value, out var w) ? w : null;
                var loc = r.LocationId.HasValue && locMap.TryGetValue(r.LocationId.Value, out var l) ? l : null;
                return new InvCheckResultDto
                {
                    Id = r.Id,
                    RunId = r.RunId,
                    CheckDate = r.CheckDate,
                    RuleCode = r.RuleCode,
                    Status = r.Status,
                    MaterialId = r.MaterialId,
                    MaterialCode = mat?.Code,
                    MaterialName = mat?.Name,
                    WarehouseId = r.WarehouseId,
                    WarehouseName = wh?.Name,
                    LocationId = r.LocationId,
                    LocationCode = loc?.Code,
                    LotNo = r.LotNo,
                    BalanceQty = r.BalanceQty,
                    ActualQty = r.ActualQty,
                    DiffQty = r.DiffQty,
                    DiffType = r.DiffType,
                    MarkedNeedsCheck = r.MarkedNeedsCheck,
                    CheckedAt = r.CheckedAt,
                    TraceId = r.TraceId,
                    DetailMessage = r.DetailMessage
                };
            }).ToList();

            return new InvCheckRunSummaryDto
            {
                RunId = runId,
                CheckedAt = now,
                TotalChecked = totalEvaluated,
                MismatchCount = checkRows.Count(r => r.Status == InventoryCheckStatuses.Mismatch),
                NeedsCheckMarkedCount = needsCheckBalanceIds.Count,
                Results = resultDtos
            };
        }, ct);
    }

    private static InvCheckResult CreateCheckRow(
        long tenantId,
        long userId,
        DateTime now,
        DateTime checkDate,
        string runId,
        string? traceId,
        string ruleCode,
        string status,
        long? materialId,
        long? warehouseId,
        long? locationId,
        string? lotNo,
        decimal balanceQty,
        decimal actualQty,
        decimal diffQty,
        string? diffType,
        bool markedNeedsCheck,
        string detailMessage)
        => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            RunId = runId,
            CheckDate = checkDate,
            RuleCode = ruleCode,
            Status = status,
            MaterialId = materialId,
            WarehouseId = warehouseId,
            LocationId = locationId,
            LotNo = lotNo,
            BalanceQty = balanceQty,
            ActualQty = actualQty,
            DiffQty = diffQty,
            DiffType = diffType,
            MarkedNeedsCheck = markedNeedsCheck,
            CheckedAt = now,
            TraceId = traceId,
            DetailMessage = detailMessage
        };

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);
}
