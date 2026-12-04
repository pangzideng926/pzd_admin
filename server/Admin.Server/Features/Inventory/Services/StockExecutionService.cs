using System.Globalization;
using System.Text.Json;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 通用入库 / 出库 / 移库执行服务默认实现（Spec §11.5）：
/// 1. 通用门禁（物料启用、仓库/库位启用与归属、盘点冻结及常规冻结、批号必填、单位精度与换算）；
/// 2. 自动展开容器码、校验条码物料/批号/状态/挂起一致性；
/// 3. 出库自动按 FIFO 推荐分配或触发四级越序校验与记录，批号码部分出库交由过账内核自动拆新码；
/// 4. 统一组装 <see cref="PostingCommand"/> 交由 <see cref="IInventoryPostingKernel"/> 原子过账。
/// </summary>
public sealed class StockExecutionService(
    ISqlSugarClient db,
    IInventoryPostingKernel postingKernel,
    IInventoryFreezeService freezeService,
    ILocationFreezeChecker locationFreezeChecker,
    IFifoService fifoService,
    IUomConversionService uomConversionService,
    ICurrentTenant currentTenant,
    IContainerService? containerService = null,
    IReservationExecutionHintAccessor? reservationHintAccessor = null) : IStockExecution
{
    public async Task<StockExecutionResult> InboundAsync(StockInboundRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateHeader(request.IdempotencyKey, request.SourcePage, request.SourceId, request.Lines.Count);

        var replay = await TryReplayFromKernelAsync(request.IdempotencyKey, request.Lines.Count, ct);
        if (replay is not null)
        {
            return replay;
        }

        var changeType = RequireValidChangeType(request.ChangeType);
        var commands = new List<PostingCommand>(request.Lines.Count);
        var lineMeta = new List<ExecutionLineMeta>(request.Lines.Count);

        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var (material, stockQty) = await ValidateMaterialAndQtyAsync(line.MaterialId, line.UomId, line.Qty, ct);
            await EnsureLocationUsableAsync(line.WarehouseId, line.LocationId, request.AllowedStocktakeId, ct);

            var resolvedBarcodes = await ResolveAndValidateLineBarcodesAsync(
                line.MaterialId,
                material.ControlType,
                line.LotNo,
                stockQty,
                line.Barcodes,
                line.BarcodeIds,
                line.BarcodeCodes,
                line.ContainerCodes,
                allowedFlowStatuses: [BarcodeFlowStatuses.Created, BarcodeFlowStatuses.Received, BarcodeFlowStatuses.Issued],
                requireLocationMatch: false,
                expectedWarehouseId: null,
                expectedLocationId: null,
                allowPartialSplit: false,
                ct);

            var lotNo = ResolveEffectiveLotNo(material.ControlType, line.LotNo, resolvedBarcodes, requireLotForLotMaterial: true);
            var key = new InventoryDimensionKey(material.Id, line.WarehouseId, line.LocationId, lotNo);
            var specs = BuildSpecs(resolvedBarcodes, stockQty, allowPartialSplit: false);

            var effectiveExpireDate = line.ExpireDate;
            if (!effectiveExpireDate.HasValue && line.ProduceDate.HasValue && material.ShelfLifeDays is > 0)
            {
                effectiveExpireDate = line.ProduceDate.Value.AddDays(material.ShelfLifeDays.Value);
            }
            if (!effectiveExpireDate.HasValue && resolvedBarcodes.Any(x => x.Barcode.ExpireDate.HasValue))
            {
                effectiveExpireDate = resolvedBarcodes
                    .Where(x => x.Barcode.ExpireDate.HasValue)
                    .Min(x => x.Barcode.ExpireDate!.Value);
            }

            var lockReason = string.IsNullOrWhiteSpace(line.LockReason) ? null : line.LockReason.Trim();
            commands.Add(PostingCommand.In(
                key,
                stockQty,
                changeType,
                specs.Count > 0 ? specs : null,
                lockReason,
                line.DetailReason,
                line.SourceLineId,
                line.QualityStatus,
                line.Remark ?? request.Remark,
                effectiveExpireDate));

            lineMeta.Add(new ExecutionLineMeta(i, line.SourceLineId, material.Id, key.WarehouseId, key.LocationId, null, null, key.NormalizedLotNo, stockQty));
        }

        return await ExecuteKernelBatchAsync(
            request.IdempotencyKey,
            request.SourcePage,
            request.SourceId,
            request.SourceNo,
            request.Action,
            request.AllowedStocktakeId,
            request.OccurredAt,
            request.Remark,
            commands,
            lineMeta,
            ct);
    }

    public async Task<StockExecutionResult> OutboundAsync(StockOutboundRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateHeader(request.IdempotencyKey, request.SourcePage, request.SourceId, request.Lines.Count);

        var replay = await TryReplayFromKernelAsync(request.IdempotencyKey, request.Lines.Count, ct);
        if (replay is not null)
        {
            return replay;
        }

        var changeType = RequireValidChangeType(request.ChangeType);
        var commands = new List<PostingCommand>(request.Lines.Count);
        var lineMeta = new List<ExecutionLineMeta>(request.Lines.Count);

        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var (material, stockQty) = await ValidateMaterialAndQtyAsync(line.MaterialId, line.UomId, line.Qty, ct);

            var explicitBarcodes = await ResolveAndValidateLineBarcodesAsync(
                line.MaterialId,
                material.ControlType,
                line.LotNo,
                stockQty,
                line.Barcodes,
                line.BarcodeIds,
                line.BarcodeCodes,
                line.ContainerCodes,
                allowedFlowStatuses: [BarcodeFlowStatuses.InStock],
                requireLocationMatch: line.WarehouseId.HasValue || line.LocationId.HasValue,
                expectedWarehouseId: line.WarehouseId,
                expectedLocationId: line.LocationId,
                allowPartialSplit: true,
                ct);

            var targetWhId = line.WarehouseId;
            var targetLocId = line.LocationId;
            var targetLotNo = string.IsNullOrWhiteSpace(line.LotNo) ? null : InventoryLotHelper.NormalizeLotNo(line.LotNo);

            if (explicitBarcodes.Count > 0)
            {
                var firstBc = explicitBarcodes[0].Barcode;
                targetWhId ??= firstBc.WarehouseId;
                targetLocId ??= firstBc.LocationId;
                if (targetLotNo is null && material.ControlType == MaterialControlTypes.Lot)
                {
                    targetLotNo = InventoryLotHelper.NormalizeLotNo(firstBc.LotNo);
                }
            }

            var hasFullExplicitDimension = targetWhId is > 0
                                           && targetLocId is > 0
                                           && (material.ControlType != MaterialControlTypes.Lot || !string.IsNullOrEmpty(targetLotNo));

            var consumeResId = line.ConsumeReservationId;
            var consumeResSrcPage = line.ConsumeReservationSourcePage;
            var consumeResSrcId = line.ConsumeReservationSourceId;
            var consumeResSrcLineId = line.ConsumeReservationSourceLineId;
            if (consumeResId is not > 0
                && string.IsNullOrWhiteSpace(consumeResSrcPage)
                && reservationHintAccessor?.TryGetHint(request.SourcePage, request.SourceId, line.SourceLineId, out var hint) == true)
            {
                consumeResSrcPage = hint.SourcePage;
                consumeResSrcId = hint.SourceId;
                consumeResSrcLineId = hint.SourceLineId;
            }

            if (hasFullExplicitDimension)
            {
                var effWhId = targetWhId!.Value;
                var effLocId = targetLocId!.Value;
                await EnsureLocationUsableAsync(effWhId, effLocId, request.AllowedStocktakeId, ct);

                var effLot = material.ControlType == MaterialControlTypes.Item
                    ? string.Empty
                    : InventoryLotHelper.NormalizeLotNo(targetLotNo);

                if (line.FromLockReasons is not { Count: > 0 })
                {
                    await fifoService.ValidateAndRecordViolationAsync(
                        new FifoValidationRequest
                        {
                            DocPage = request.SourcePage,
                            DocId = request.SourceId,
                            DocNo = request.SourceNo,
                            DocLineId = line.SourceLineId,
                            MaterialId = material.Id,
                            WarehouseId = effWhId,
                            LocationId = effLocId,
                            ActualLotNo = effLot,
                            ActualQty = stockQty,
                            AllowFifoOverride = line.AllowFifoOverride,
                            OverrideReason = line.OverrideReason,
                            AuthorizedByUserId = line.AuthorizedByUserId,
                            IncludeReservationId = consumeResId,
                            IncludeReservationSourcePage = consumeResSrcPage,
                            IncludeReservationSourceId = consumeResSrcId,
                            IncludeReservationSourceLineId = consumeResSrcLineId
                        },
                        ct);
                }

                var specs = explicitBarcodes.Count > 0
                    ? BuildSpecs(explicitBarcodes, stockQty, allowPartialSplit: true)
                    : await TryAutoPickBarcodesAsync(material, effWhId, effLocId, effLot, stockQty, ct);

                var key = new InventoryDimensionKey(material.Id, effWhId, effLocId, effLot);
                commands.Add(PostingCommand.Out(
                    key,
                    stockQty,
                    changeType,
                    specs.Count > 0 ? specs : null,
                    line.FromLockReasons,
                    line.SourceLineId,
                    line.IsScrap,
                    line.Remark ?? request.Remark,
                    consumeReservationId: consumeResId,
                    consumeReservationSourcePage: consumeResSrcPage,
                    consumeReservationSourceId: consumeResSrcId,
                    consumeReservationSourceLineId: consumeResSrcLineId));

                lineMeta.Add(new ExecutionLineMeta(i, line.SourceLineId, material.Id, effWhId, effLocId, null, null, effLot, stockQty));
            }
            else
            {
                if (line.FromLockReasons is { Count: > 0 })
                {
                    throw new BizException("动用锁定库存出库时必须明确指定仓库、库位与批号", 422, 422);
                }

                if (explicitBarcodes.Count > 0)
                {
                    throw new BizException("指定条码出库时条码必须具有有效的在库仓库与库位", 422, 422);
                }

                var remaining = stockQty;
                var allocatedFromReservations = 0m;
                var hasResTarget = consumeResId is > 0
                    || (!string.IsNullOrWhiteSpace(consumeResSrcPage) && consumeResSrcId is > 0);

                if (hasResTarget && db.DbMaintenance.IsAnyTable("inv_reservation", false))
                {
                    var normPage = consumeResSrcPage?.Trim();
                    var activeReservations = await db.Queryable<InvReservation>()
                        .Where(r => r.MaterialId == material.Id && r.Status == InventoryReservationStatuses.Active)
                        .WhereIF(consumeResId is > 0, r => r.Id == consumeResId!.Value)
                        .WhereIF(consumeResId is not > 0 && normPage != null && consumeResSrcId is > 0,
                            r => r.SourcePage == normPage! && r.SourceId == consumeResSrcId!.Value)
                        .WhereIF(consumeResId is not > 0 && consumeResSrcLineId is > 0,
                            r => r.SourceLineId == consumeResSrcLineId!.Value)
                        .WhereIF(targetWhId is > 0, r => r.WarehouseId == targetWhId!.Value)
                        .WhereIF(targetLocId is > 0, r => r.LocationId == targetLocId!.Value)
                        .WhereIF(targetLotNo is not null, r => r.LotNo == targetLotNo!)
                        .OrderBy(r => r.ReservedAt)
                        .OrderBy(r => r.Id)
                        .ToListAsync(ct);

                    foreach (var res in activeReservations)
                    {
                        if (remaining <= 0m) break;
                        var resRem = res.RemainingQty;
                        if (resRem <= 0m) continue;

                        var bal = await db.Queryable<InvBalance>()
                            .Where(b => b.MaterialId == res.MaterialId
                                     && b.WarehouseId == res.WarehouseId
                                     && b.LocationId == res.LocationId
                                     && b.LotNo == res.LotNo)
                            .FirstAsync(ct);

                        if (bal is null || bal.NeedsCheck || bal.Reserved <= 0m)
                        {
                            continue;
                        }

                        var take = Math.Min(remaining, Math.Min(resRem, bal.Reserved));
                        if (take <= 0m) continue;

                        await EnsureLocationUsableAsync(res.WarehouseId, res.LocationId, request.AllowedStocktakeId, ct);

                        var specs = await TryAutoPickBarcodesAsync(
                            material,
                            res.WarehouseId,
                            res.LocationId,
                            res.LotNo,
                            take,
                            ct);

                        var key = new InventoryDimensionKey(material.Id, res.WarehouseId, res.LocationId, res.LotNo);
                        commands.Add(PostingCommand.Out(
                            key,
                            take,
                            changeType,
                            specs.Count > 0 ? specs : null,
                            line.FromLockReasons,
                            line.SourceLineId,
                            line.IsScrap,
                            line.Remark ?? request.Remark,
                            consumeReservationId: res.Id));

                        lineMeta.Add(new ExecutionLineMeta(i, line.SourceLineId, material.Id, res.WarehouseId, res.LocationId, null, null, res.LotNo, take));
                        remaining -= take;
                        allocatedFromReservations += take;
                    }
                }

                if (remaining > 0m)
                {
                    var recommend = await fifoService.RecommendAsync(
                        new FifoRecommendQuery
                        {
                            MaterialId = material.Id,
                            WarehouseId = targetWhId,
                            LocationId = targetLocId,
                            LotNo = targetLotNo,
                            RequiredQty = remaining,
                            IncludeBarcodes = true
                        },
                        ct);

                    if (recommend.TotalAvailable < remaining)
                    {
                        var matLabel = string.IsNullOrWhiteSpace(material.Name)
                            ? material.Code
                            : $"{material.Code} {material.Name}".Trim();
                        var lotPart = string.IsNullOrWhiteSpace(targetLotNo)
                            ? string.Empty
                            : $"（批号：{targetLotNo.Trim()}）";
                        throw new BizException(
                            $"物料「{matLabel}」{lotPart}可用不足，当前可发 {FormatQty(allocatedFromReservations + recommend.TotalAvailable)}（本次需发 {FormatQty(line.Qty)}）",
                            422,
                            422);
                    }

                    foreach (var cand in recommend.Candidates)
                    {
                        if (remaining <= 0m) break;
                        var take = Math.Min(remaining, cand.Available);
                        if (take <= 0m) continue;

                        await EnsureLocationUsableAsync(cand.WarehouseId, cand.LocationId, request.AllowedStocktakeId, ct);

                        var specs = await TryAutoPickBarcodesAsync(
                            material,
                            cand.WarehouseId,
                            cand.LocationId,
                            cand.LotNo,
                            take,
                            ct);

                        var key = new InventoryDimensionKey(material.Id, cand.WarehouseId, cand.LocationId, cand.LotNo);
                        commands.Add(PostingCommand.Out(
                            key,
                            take,
                            changeType,
                            specs.Count > 0 ? specs : null,
                            line.FromLockReasons,
                            line.SourceLineId,
                            line.IsScrap,
                            line.Remark ?? request.Remark));

                        lineMeta.Add(new ExecutionLineMeta(i, line.SourceLineId, material.Id, cand.WarehouseId, cand.LocationId, null, null, cand.LotNo, take));
                        remaining -= take;
                    }
                }
            }
        }

        return await ExecuteKernelBatchAsync(
            request.IdempotencyKey,
            request.SourcePage,
            request.SourceId,
            request.SourceNo,
            request.Action,
            request.AllowedStocktakeId,
            request.OccurredAt,
            request.Remark,
            commands,
            lineMeta,
            ct);
    }

    public async Task<StockExecutionResult> MoveAsync(StockMoveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateHeader(request.IdempotencyKey, request.SourcePage, request.SourceId, request.Lines.Count);

        var replay = await TryReplayFromKernelAsync(request.IdempotencyKey, request.Lines.Count, ct);
        if (replay is not null)
        {
            return replay;
        }

        var moveKind = (request.MoveKind ?? StockMoveKinds.Move).Trim().ToLowerInvariant();
        if (moveKind is not (StockMoveKinds.Move or StockMoveKinds.TransitOut or StockMoveKinds.TransitIn))
        {
            throw new BizException($"不支持的移库模式 '{request.MoveKind}'", 422, 422);
        }

        var commands = new List<PostingCommand>(request.Lines.Count);
        var lineMeta = new List<ExecutionLineMeta>(request.Lines.Count);

        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var (material, stockQty) = await ValidateMaterialAndQtyAsync(line.MaterialId, line.UomId, line.Qty, ct);

            switch (moveKind)
            {
                case StockMoveKinds.Move:
                {
                    if (line.FromWarehouseId != line.ToWarehouseId)
                    {
                        throw new BizException("同仓移库不允许跨仓库执行，跨仓请使用仓间调拨", 422, 422);
                    }

                    if (!line.ToLocationId.HasValue || line.ToLocationId.Value <= 0)
                    {
                        throw new BizException("同仓移库必须指定目标库位", 422, 422);
                    }

                    await EnsureLocationUsableAsync(line.FromWarehouseId, line.FromLocationId, request.AllowedStocktakeId, ct);
                    await EnsureLocationUsableAsync(line.ToWarehouseId, line.ToLocationId.Value, request.AllowedStocktakeId, ct);

                    var resolvedBarcodes = await ResolveAndValidateLineBarcodesAsync(
                        line.MaterialId,
                        material.ControlType,
                        line.LotNo,
                        stockQty,
                        line.Barcodes,
                        line.BarcodeIds,
                        line.BarcodeCodes,
                        line.ContainerCodes,
                        allowedFlowStatuses: [BarcodeFlowStatuses.InStock],
                        requireLocationMatch: true,
                        expectedWarehouseId: line.FromWarehouseId,
                        expectedLocationId: line.FromLocationId,
                        allowPartialSplit: false,
                        ct);

                    var lotNo = ResolveEffectiveLotNo(material.ControlType, line.LotNo, resolvedBarcodes, requireLotForLotMaterial: true);
                    var fromKey = new InventoryDimensionKey(material.Id, line.FromWarehouseId, line.FromLocationId, lotNo);
                    var toKey = new InventoryDimensionKey(material.Id, line.ToWarehouseId, line.ToLocationId.Value, lotNo);
                    var specs = BuildSpecs(resolvedBarcodes, stockQty, allowPartialSplit: false);

                    commands.Add(PostingCommand.Move(
                        fromKey,
                        toKey,
                        stockQty,
                        request.ChangeType ?? InventoryChangeTypes.MoveOut,
                        specs.Count > 0 ? specs : null,
                        request.TargetChangeType ?? InventoryChangeTypes.MoveIn,
                        line.SourceLineId,
                        line.Remark ?? request.Remark));

                    lineMeta.Add(new ExecutionLineMeta(
                        i, line.SourceLineId, material.Id, line.FromWarehouseId, line.FromLocationId,
                        line.ToWarehouseId, line.ToLocationId, lotNo, stockQty));
                    break;
                }

                case StockMoveKinds.TransitOut:
                {
                    if (line.FromWarehouseId == line.ToWarehouseId)
                    {
                        throw new BizException("仓间调拨调出的源仓库与目标仓库不能相同", 422, 422);
                    }

                    await EnsureLocationUsableAsync(line.FromWarehouseId, line.FromLocationId, request.AllowedStocktakeId, ct);
                    await EnsureWarehouseEnabledAsync(line.ToWarehouseId, ct);

                    var resolvedBarcodes = await ResolveAndValidateLineBarcodesAsync(
                        line.MaterialId,
                        material.ControlType,
                        line.LotNo,
                        stockQty,
                        line.Barcodes,
                        line.BarcodeIds,
                        line.BarcodeCodes,
                        line.ContainerCodes,
                        allowedFlowStatuses: [BarcodeFlowStatuses.InStock],
                        requireLocationMatch: true,
                        expectedWarehouseId: line.FromWarehouseId,
                        expectedLocationId: line.FromLocationId,
                        allowPartialSplit: false,
                        ct);

                    var lotNo = ResolveEffectiveLotNo(material.ControlType, line.LotNo, resolvedBarcodes, requireLotForLotMaterial: true);
                    var fromKey = new InventoryDimensionKey(material.Id, line.FromWarehouseId, line.FromLocationId, lotNo);
                    var specs = BuildSpecs(resolvedBarcodes, stockQty, allowPartialSplit: false);

                    commands.Add(PostingCommand.TransitOut(
                        fromKey,
                        line.ToWarehouseId,
                        stockQty,
                        request.ChangeType ?? InventoryChangeTypes.TransferOut,
                        specs.Count > 0 ? specs : null,
                        line.SourceLineId,
                        line.Remark ?? request.Remark));

                    lineMeta.Add(new ExecutionLineMeta(
                        i, line.SourceLineId, material.Id, line.FromWarehouseId, line.FromLocationId,
                        line.ToWarehouseId, null, lotNo, stockQty));
                    break;
                }

                case StockMoveKinds.TransitIn:
                {
                    if (!line.ToLocationId.HasValue || line.ToLocationId.Value <= 0)
                    {
                        throw new BizException("调入确认必须指定目标库位", 422, 422);
                    }

                    await EnsureLocationUsableAsync(line.ToWarehouseId, line.ToLocationId.Value, request.AllowedStocktakeId, ct);

                    var resolvedBarcodes = await ResolveAndValidateLineBarcodesAsync(
                        line.MaterialId,
                        material.ControlType,
                        line.LotNo,
                        stockQty,
                        line.Barcodes,
                        line.BarcodeIds,
                        line.BarcodeCodes,
                        line.ContainerCodes,
                        allowedFlowStatuses: [BarcodeFlowStatuses.InTransit],
                        requireLocationMatch: false,
                        expectedWarehouseId: null,
                        expectedLocationId: null,
                        allowPartialSplit: false,
                        ct);

                    var lotNo = ResolveEffectiveLotNo(material.ControlType, line.LotNo, resolvedBarcodes, requireLotForLotMaterial: true);
                    var toKey = new InventoryDimensionKey(material.Id, line.ToWarehouseId, line.ToLocationId.Value, lotNo);
                    var specs = BuildSpecs(resolvedBarcodes, stockQty, allowPartialSplit: false);

                    commands.Add(PostingCommand.TransitIn(
                        toKey,
                        stockQty,
                        line.InTransitId,
                        request.ChangeType ?? InventoryChangeTypes.TransferIn,
                        specs.Count > 0 ? specs : null,
                        line.SourceLineId,
                        line.QualityStatus,
                        line.Remark ?? request.Remark));

                    lineMeta.Add(new ExecutionLineMeta(
                        i, line.SourceLineId, material.Id, line.ToWarehouseId, line.ToLocationId.Value,
                        line.ToWarehouseId, line.ToLocationId, lotNo, stockQty));
                    break;
                }
            }
        }

        return await ExecuteKernelBatchAsync(
            request.IdempotencyKey,
            request.SourcePage,
            request.SourceId,
            request.SourceNo,
            request.Action,
            request.AllowedStocktakeId,
            request.OccurredAt,
            request.Remark,
            commands,
            lineMeta,
            ct);
    }

    private async Task<StockExecutionResult?> TryReplayFromKernelAsync(
        string idempotencyKey,
        int expectedLineCount,
        CancellationToken ct)
    {
        var key = idempotencyKey.Trim();
        if (!db.DbMaintenance.IsAnyTable("inv_posting", false))
        {
            return null;
        }

        var existing = await db.Queryable<InvPosting>()
            .Where(p => p.IdempotencyKey == key)
            .FirstAsync(ct);

        if (existing is null)
        {
            return null;
        }

        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = key,
            SourcePage = existing.SourcePage,
            SourceId = existing.SourceId,
            Action = existing.Action,
            Commands = [PostingCommand.Reverse(existing.Id)] // 不会执行，内核在幂等检查处直接重放
        }, ct);

        var commands = JsonSerializer.Deserialize<List<PostingCommand>>(
            existing.CommandsJson,
            AdminJsonOptions.Default) ?? [];

        var lines = new List<StockExecutionLineResult>(batchResult.CommandResults.Count);
        for (var i = 0; i < batchResult.CommandResults.Count; i++)
        {
            var cr = batchResult.CommandResults[i];
            var cmd = i < commands.Count ? commands[i] : null;
            var dimKey = cmd?.Key ?? new InventoryDimensionKey(0, 0, 0, string.Empty);

            lines.Add(new StockExecutionLineResult
            {
                LineIndex = i < expectedLineCount ? i : cr.CommandIndex,
                SourceLineId = cmd?.SourceLineId,
                MaterialId = dimKey.MaterialId,
                WarehouseId = dimKey.WarehouseId,
                LocationId = dimKey.LocationId,
                ToWarehouseId = cmd?.ToKey?.WarehouseId ?? cmd?.ToWarehouseId,
                ToLocationId = cmd?.ToKey?.LocationId,
                LotNo = dimKey.NormalizedLotNo,
                Qty = cmd?.Qty ?? 0m,
                LedgerIds = cr.LedgerIds,
                LockId = cr.LockId,
                InTransitId = cr.InTransitId,
                Barcodes = cr.BarcodeResults
            });
        }

        return new StockExecutionResult
        {
            PostingId = batchResult.PostingId,
            IdempotencyKey = batchResult.IdempotencyKey,
            Duplicated = true,
            PostedAt = batchResult.PostedAt,
            TraceId = batchResult.TraceId,
            Lines = lines
        };
    }

    private async Task<StockExecutionResult> ExecuteKernelBatchAsync(
        string idempotencyKey,
        string sourcePage,
        long sourceId,
        string? sourceNo,
        string action,
        long? allowedStocktakeId,
        DateTime? occurredAt,
        string? remark,
        List<PostingCommand> commands,
        List<ExecutionLineMeta> lineMeta,
        CancellationToken ct)
    {
        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = idempotencyKey.Trim(),
            SourcePage = sourcePage.Trim(),
            SourceId = sourceId,
            SourceNo = string.IsNullOrWhiteSpace(sourceNo) ? null : sourceNo.Trim(),
            Action = action.Trim(),
            AllowedStocktakeId = allowedStocktakeId,
            OccurredAt = occurredAt,
            Remark = remark,
            Commands = commands
        }, ct);

        var lineResults = new List<StockExecutionLineResult>(batchResult.CommandResults.Count);
        for (var i = 0; i < batchResult.CommandResults.Count; i++)
        {
            var cr = batchResult.CommandResults[i];
            var meta = i < lineMeta.Count
                ? lineMeta[i]
                : new ExecutionLineMeta(i, null, 0, 0, 0, null, null, string.Empty, 0m);

            lineResults.Add(new StockExecutionLineResult
            {
                LineIndex = meta.LineIndex,
                SourceLineId = meta.SourceLineId,
                MaterialId = meta.MaterialId,
                WarehouseId = meta.WarehouseId,
                LocationId = meta.LocationId,
                ToWarehouseId = meta.ToWarehouseId,
                ToLocationId = meta.ToLocationId,
                LotNo = meta.LotNo,
                Qty = meta.Qty,
                LedgerIds = cr.LedgerIds,
                LockId = cr.LockId,
                InTransitId = cr.InTransitId,
                Barcodes = cr.BarcodeResults
            });
        }

        return new StockExecutionResult
        {
            PostingId = batchResult.PostingId,
            IdempotencyKey = batchResult.IdempotencyKey,
            Duplicated = batchResult.Duplicated,
            PostedAt = batchResult.PostedAt,
            TraceId = batchResult.TraceId,
            Lines = lineResults
        };
    }

    private async Task<(MdMaterial Material, decimal StockQty)> ValidateMaterialAndQtyAsync(
        long materialId,
        long? inputUomId,
        decimal rawQty,
        CancellationToken ct)
    {
        if (materialId <= 0)
        {
            throw new BizException("物料 ID 无效", 422, 422);
        }

        if (rawQty <= 0m)
        {
            throw new BizException("过账数量必须大于 0", 422, 422);
        }

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == materialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        if (material.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"物料「{material.Code}」已停用，不能执行出入库过账", 422, 422);
        }

        var effectiveUomId = inputUomId is > 0 ? inputUomId.Value : material.StockUomId;
        var inputUom = await db.Queryable<MdUom>()
            .Where(u => u.Id == effectiveUomId)
            .FirstAsync(ct)
            ?? throw new BizException("计量单位不存在", 404, 404);

        EnsureQtyPrecision(rawQty, inputUom.Precision, inputUom.Name);

        var stockQty = effectiveUomId == material.StockUomId
            ? rawQty
            : await uomConversionService.ConvertQtyAsync(material.Id, effectiveUomId, material.StockUomId, rawQty, ct);

        if (effectiveUomId != material.StockUomId)
        {
            var stockUom = await db.Queryable<MdUom>()
                .Where(u => u.Id == material.StockUomId)
                .FirstAsync(ct);
            if (stockUom is not null)
            {
                EnsureQtyPrecision(stockQty, stockUom.Precision, stockUom.Name);
            }
        }

        if (string.Equals(material.ControlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
            && decimal.Truncate(stockQty) != stockQty)
        {
            throw new BizException($"单品管控物料「{material.Code}」数量必须为整数", 422, 422);
        }

        return (material, stockQty);
    }

    private async Task EnsureWarehouseEnabledAsync(long warehouseId, CancellationToken ct)
    {
        if (warehouseId <= 0)
        {
            throw new BizException("仓库 ID 无效", 422, 422);
        }

        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == warehouseId)
            .FirstAsync(ct)
            ?? throw new BizException("仓库不存在", 422, 422);

        if (wh.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"仓库「{wh.Code}」已停用", 422, 422);
        }
    }

    private async Task EnsureLocationUsableAsync(
        long warehouseId,
        long locationId,
        long? allowedStocktakeId,
        CancellationToken ct)
    {
        if (warehouseId <= 0 || locationId <= 0)
        {
            throw new BizException("仓库和库位 ID 必须有效", 422, 422);
        }

        if (allowedStocktakeId.HasValue)
        {
            // 盘点调整单豁免对应盘点单在 inv_freeze 中的冻结，同时仍严格校验仓库/库位启用、归属与物理冻结
            await freezeService.EnsureNotFrozenAsync(warehouseId, locationId, allowedStocktakeId, ct);
            return;
        }

        var locCheck = await locationFreezeChecker.CheckLocationAsync(locationId, ct);
        if (!locCheck.IsAvailable)
        {
            throw new BizException(locCheck.Reason ?? "库位不可用或已冻结", 422, 422);
        }

        await freezeService.EnsureNotFrozenAsync(warehouseId, locationId, null, ct);
    }

    private async Task<List<(BcBarcode Barcode, decimal? SpecQty)>> ResolveAndValidateLineBarcodesAsync(
        long materialId,
        string controlType,
        string? lineLotNo,
        decimal lineQty,
        List<BarcodePostingSpec>? specs,
        List<long>? barcodeIds,
        List<string>? barcodeCodes,
        List<string>? containerCodes,
        IReadOnlyCollection<string> allowedFlowStatuses,
        bool requireLocationMatch,
        long? expectedWarehouseId,
        long? expectedLocationId,
        bool allowPartialSplit,
        CancellationToken ct)
    {
        var collected = new List<(BcBarcode Barcode, decimal? SpecQty)>();
        var seenIds = new HashSet<long>();
        var tenantId = currentTenant.TenantId ?? 0;

        void AddBarcode(BcBarcode bc, decimal? specQty)
        {
            if (!seenIds.Add(bc.Id))
            {
                throw new BizException($"同一过账行不能重复指定条码「{bc.Code}」", 422, 422);
            }
            collected.Add((bc, specQty));
        }

        async Task ExpandContainerByCodeAsync(string code)
        {
            if (containerService is null)
            {
                throw new InvalidOperationException("未注册 IContainerService 服务，无法展开容器条码");
            }

            var container = await db.Queryable<BcContainer>()
                .Where(c => c.Code == code)
                .FirstAsync(ct)
                ?? throw new BizException($"容器「{code}」不存在", 404, 404);

            if (string.Equals(container.Status, ContainerStatuses.Disabled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"容器「{code}」已停用，不能执行单据过账", 422, 422);
            }

            var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, container.Id, ct);
            if (expanded.Count == 0)
            {
                throw new BizException($"容器「{code}」为空，没有可过账条码", 422, 422);
            }

            foreach (var bc in expanded)
            {
                AddBarcode(bc, null);
            }
        }

        if (containerCodes is { Count: > 0 })
        {
            foreach (var rawCode in containerCodes.Where(c => !string.IsNullOrWhiteSpace(c)))
            {
                await ExpandContainerByCodeAsync(rawCode.Trim());
            }
        }

        if (specs is { Count: > 0 })
        {
            var ids = specs.Select(s => s.BarcodeId).Distinct().ToList();
            var map = (await db.Queryable<BcBarcode>().Where(b => ids.Contains(b.Id)).ToListAsync(ct))
                .ToDictionary(b => b.Id);

            foreach (var spec in specs)
            {
                if (!map.TryGetValue(spec.BarcodeId, out var bc))
                {
                    throw new BizException($"条码 {spec.BarcodeId} 不存在", 404, 404);
                }
                AddBarcode(bc, spec.Qty);
            }
        }

        if (barcodeIds is { Count: > 0 })
        {
            var ids = barcodeIds.Distinct().ToList();
            var map = (await db.Queryable<BcBarcode>().Where(b => ids.Contains(b.Id)).ToListAsync(ct))
                .ToDictionary(b => b.Id);

            foreach (var id in barcodeIds)
            {
                if (!map.TryGetValue(id, out var bc))
                {
                    throw new BizException($"条码 {id} 不存在", 404, 404);
                }
                AddBarcode(bc, null);
            }
        }

        if (barcodeCodes is { Count: > 0 })
        {
            var codes = barcodeCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();
            var map = codes.Count == 0
                ? []
                : (await db.Queryable<BcBarcode>().Where(b => codes.Contains(b.Code)).ToListAsync(ct))
                    .ToDictionary(b => b.Code, StringComparer.Ordinal);

            foreach (var code in codes)
            {
                if (!map.TryGetValue(code, out var bc))
                {
                    throw new BizException($"条码「{code}」不存在", 404, 404);
                }

                if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
                {
                    await ExpandContainerByCodeAsync(bc.Code);
                }
                else
                {
                    AddBarcode(bc, null);
                }
            }
        }

        if (collected.Count == 0)
        {
            return collected;
        }

        if (string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("品号管控物料无单品/批号条码，不能绑定条码过账", 422, 422);
        }

        await EnsureBarcodesNotHeldAsync(collected.Select(x => x.Barcode).ToList(), ct);

        var normalizedLineLot = string.IsNullOrWhiteSpace(lineLotNo) ? null : InventoryLotHelper.NormalizeLotNo(lineLotNo);
        foreach (var (bc, specQty) in collected)
        {
            if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」已作废，不能过账", 422, 422);
            }

            if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」为容器码，不能直接作为物料条码过账", 422, 422);
            }

            if (bc.MaterialId != materialId)
            {
                throw new BizException($"条码「{bc.Code}」物料与过账行物料不一致", 422, 422);
            }

            if (normalizedLineLot is not null
                && !string.Equals(InventoryLotHelper.NormalizeLotNo(bc.LotNo), normalizedLineLot, StringComparison.Ordinal))
            {
                throw new BizException($"条码「{bc.Code}」批号与过账行批号不一致", 422, 422);
            }

            var flow = BarcodeFlowStatuses.Normalize(bc.FlowStatus);
            if (!allowedFlowStatuses.Contains(flow))
            {
                throw new BizException($"条码「{bc.Code}」流转状态 '{bc.FlowStatus}' 不允许当前过账操作", 422, 422);
            }

            if (requireLocationMatch)
            {
                if (expectedWarehouseId.HasValue && bc.WarehouseId != expectedWarehouseId.Value)
                {
                    throw new BizException($"条码「{bc.Code}」不在指定仓库", 422, 422);
                }
                if (expectedLocationId.HasValue && bc.LocationId != expectedLocationId.Value)
                {
                    throw new BizException($"条码「{bc.Code}」不在指定库位", 422, 422);
                }
            }

            if (specQty.HasValue && (specQty.Value <= 0m || specQty.Value > bc.Qty))
            {
                throw new BizException($"条码「{bc.Code}」指定数量无效或超出当前数量 {FormatQty(bc.Qty)}", 422, 422);
            }
        }

        // 若单张批号码且出库数量小于条码当前数量，允许走自动拆零
        if (allowPartialSplit
            && collected.Count == 1
            && !collected[0].SpecQty.HasValue
            && string.Equals(collected[0].Barcode.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase)
            && lineQty < collected[0].Barcode.Qty)
        {
            return [(collected[0].Barcode, lineQty)];
        }

        var totalSpecQty = collected.Sum(x => x.SpecQty ?? x.Barcode.Qty);
        if (totalSpecQty != lineQty)
        {
            throw new BizException($"条码数量合计 {FormatQty(totalSpecQty)} 与过账行数量 {FormatQty(lineQty)} 不一致", 422, 422);
        }

        return collected;
    }

    private async Task<List<BarcodePostingSpec>> TryAutoPickBarcodesAsync(
        MdMaterial material,
        long warehouseId,
        long locationId,
        string lotNo,
        decimal qty,
        CancellationToken ct)
    {
        if (string.Equals(material.ControlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (!db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            return [];
        }

        var normalizedLot = InventoryLotHelper.NormalizeLotNo(lotNo);
        var inStockBarcodes = await db.Queryable<BcBarcode>()
            .Where(b => b.MaterialId == material.Id
                     && b.WarehouseId == warehouseId
                     && b.LocationId == locationId
                     && b.ValidStatus == BarcodeValidStatuses.Normal
                     && b.FlowStatus == BarcodeFlowStatuses.InStock)
            .OrderBy(b => b.InDate)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        var matching = inStockBarcodes
            .Where(b => string.Equals(InventoryLotHelper.NormalizeLotNo(b.LotNo), normalizedLot, StringComparison.Ordinal))
            .ToList();

        if (matching.Count == 0)
        {
            return [];
        }

        if (db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            var ids = matching.Select(b => b.Id).ToList();
            var heldIds = (await db.Queryable<LcHold>()
                    .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode && ids.Contains(h.RecordId) && h.IsActive)
                    .Select(h => h.RecordId)
                    .ToListAsync(ct))
                .ToHashSet();

            matching = matching.Where(b => !heldIds.Contains(b.Id)).ToList();
        }

        if (matching.Sum(b => b.Qty) < qty)
        {
            return [];
        }

        var picked = new List<BarcodePostingSpec>();
        var remaining = qty;
        foreach (var bc in matching)
        {
            if (remaining <= 0m) break;

            if (bc.Qty <= remaining)
            {
                picked.Add(new BarcodePostingSpec(bc.Id, bc.Qty));
                remaining -= bc.Qty;
            }
            else if (string.Equals(bc.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase))
            {
                // 批号码部分出库：传出库数量触发内核自动拆新码
                picked.Add(new BarcodePostingSpec(bc.Id, remaining));
                remaining = 0m;
            }
        }

        return remaining == 0m ? picked : [];
    }

    private async Task EnsureBarcodesNotHeldAsync(IReadOnlyList<BcBarcode> barcodes, CancellationToken ct)
    {
        if (barcodes.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var ids = barcodes.Select(b => b.Id).Distinct().ToList();
        var held = await db.Queryable<LcHold>()
            .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode && ids.Contains(h.RecordId) && h.IsActive)
            .FirstAsync(ct);

        if (held is not null)
        {
            var code = barcodes.FirstOrDefault(b => b.Id == held.RecordId)?.Code ?? held.RecordId.ToString(CultureInfo.InvariantCulture);
            throw new BizException($"条码「{code}」已挂起，不允许执行当前过账（原因：{held.Reason}）", 422, 422);
        }
    }

    private static List<BarcodePostingSpec> BuildSpecs(
        IReadOnlyList<(BcBarcode Barcode, decimal? SpecQty)> resolved,
        decimal lineQty,
        bool allowPartialSplit)
    {
        if (resolved.Count == 0)
        {
            return [];
        }

        if (allowPartialSplit
            && resolved.Count == 1
            && resolved[0].SpecQty.HasValue
            && resolved[0].SpecQty!.Value < resolved[0].Barcode.Qty)
        {
            return [new BarcodePostingSpec(resolved[0].Barcode.Id, resolved[0].SpecQty!.Value)];
        }

        if (allowPartialSplit
            && resolved.Count == 1
            && !resolved[0].SpecQty.HasValue
            && lineQty < resolved[0].Barcode.Qty)
        {
            return [new BarcodePostingSpec(resolved[0].Barcode.Id, lineQty)];
        }

        return resolved
            .Select(x => new BarcodePostingSpec(x.Barcode.Id, x.SpecQty ?? x.Barcode.Qty))
            .ToList();
    }

    private static string ResolveEffectiveLotNo(
        string controlType,
        string? lineLotNo,
        IReadOnlyList<(BcBarcode Barcode, decimal? SpecQty)> resolvedBarcodes,
        bool requireLotForLotMaterial)
    {
        if (string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var normalized = InventoryLotHelper.NormalizeLotNo(lineLotNo);
        if (string.IsNullOrEmpty(normalized) && resolvedBarcodes.Count > 0)
        {
            normalized = InventoryLotHelper.NormalizeLotNo(resolvedBarcodes[0].Barcode.LotNo);
        }

        if (requireLotForLotMaterial
            && string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(normalized))
        {
            throw new BizException("批号管控物料必须填写批号", 422, 422);
        }

        return normalized;
    }

    private static void EnsureQtyPrecision(decimal qty, int precision, string uomName)
    {
        if (Math.Round(qty, precision, MidpointRounding.AwayFromZero) != qty)
        {
            throw new BizException($"数量 {FormatQty(qty)} 小数位数超出计量单位「{uomName}」精度（{precision} 位）", 422, 422);
        }
    }

    private static void ValidateHeader(string idempotencyKey, string sourcePage, long sourceId, int lineCount)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new BizException("过账幂等键不能为空", 400, 400);
        }

        if (string.IsNullOrWhiteSpace(sourcePage))
        {
            throw new BizException("来源单据页面标识不能为空", 400, 400);
        }

        if (sourceId <= 0)
        {
            throw new BizException("来源单据 ID 无效", 400, 400);
        }

        if (lineCount <= 0)
        {
            throw new BizException("过账明细行不能为空", 422, 422);
        }
    }

    private static string RequireValidChangeType(string? changeType)
    {
        if (!InventoryChangeTypes.IsValid(changeType))
        {
            throw new BizException($"不支持的库存变动类型 '{changeType}'", 422, 422);
        }

        return InventoryChangeTypes.Normalize(changeType);
    }

    private static string FormatQty(decimal value)
        => value.ToString("0.######", CultureInfo.InvariantCulture);

    private sealed record ExecutionLineMeta(
        int LineIndex,
        long? SourceLineId,
        long MaterialId,
        long WarehouseId,
        long LocationId,
        long? ToWarehouseId,
        long? ToLocationId,
        string LotNo,
        decimal Qty);
}
