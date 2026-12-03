using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 先进先出（FIFO）四级管控与排序推荐实现（Spec §11.8）：
/// 1. 经 <see cref="IParamResolver"/> 按 Material &gt; Category &gt; Warehouse &gt; Global 解析 <c>inv.fifo_level</c> 与 <c>inv.fifo_order</c>；
/// 2. 推荐可用且非“待核”且库位启用未冻结的维度与条码；
/// 3. 出库越序时按 none / warn / strict / strict_by_day 拦截或校验授权并记录 <c>inv_fifo_violation</c>。
/// </summary>
public sealed class FifoService(
    ISqlSugarClient db,
    IParamResolver paramResolver,
    ILocationFreezeChecker locationFreezeChecker,
    IPermissionProvider permissionProvider,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IFifoService
{
    public const string FifoOverridePermission = "inv:fifo:action:override";
    private const string DefaultFifoLevel = InventoryFifoLevels.None;
    private const string DefaultFifoOrder = "in_date";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<FifoRecommendResultDto> RecommendAsync(
        FifoRecommendQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.MaterialId <= 0)
        {
            throw new BizException("物料 ID 无效", 422, 422);
        }

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == query.MaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        var (fifoLevel, fifoOrder) = await ResolveFifoParamsAsync(material, query.WarehouseId, ct);
        var orderTokens = ParseOrderTokens(fifoOrder);

        var normalizedLot = string.IsNullOrWhiteSpace(query.LotNo)
            ? null
            : InventoryLotHelper.NormalizeLotNo(query.LotNo);

        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == query.MaterialId
                     && !b.NeedsCheck
                     && b.OnHand > b.Locked)
            .WhereIF(query.WarehouseId.HasValue && query.WarehouseId.Value > 0, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue && query.LocationId.Value > 0, b => b.LocationId == query.LocationId!.Value)
            .WhereIF(normalizedLot is not null, b => b.LotNo == normalizedLot!)
            .ToListAsync(ct);

        if (balances.Count == 0)
        {
            return new FifoRecommendResultDto
            {
                MaterialId = query.MaterialId,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                TotalAvailable = 0m,
                Candidates = []
            };
        }

        var locationIds = balances.Select(b => b.LocationId).Distinct().ToList();
        var freezeChecks = await locationFreezeChecker.CheckLocationsAsync(locationIds, ct);

        var usableBalances = balances
            .Where(b => freezeChecks.TryGetValue(b.LocationId, out var chk) && chk.IsAvailable)
            .ToList();

        if (usableBalances.Count == 0)
        {
            return new FifoRecommendResultDto
            {
                MaterialId = query.MaterialId,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                TotalAvailable = 0m,
                Candidates = []
            };
        }

        var whIds = usableBalances.Select(b => b.WarehouseId).Distinct().ToList();
        var locIds = usableBalances.Select(b => b.LocationId).Distinct().ToList();

        var whMap = (await db.Queryable<MdWarehouse>()
                .Where(w => whIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var locMap = (await db.Queryable<MdLocation>()
                .Where(l => locIds.Contains(l.Id))
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var inStockBarcodes = db.DbMaintenance.IsAnyTable("bc_barcode", false)
            ? await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == query.MaterialId
                         && b.ValidStatus == BarcodeValidStatuses.Normal
                         && b.FlowStatus == BarcodeFlowStatuses.InStock
                         && b.WarehouseId.HasValue && whIds.Contains(b.WarehouseId.Value)
                         && b.LocationId.HasValue && locIds.Contains(b.LocationId.Value))
                .ToListAsync(ct)
            : [];

        var containerIds = inStockBarcodes
            .Where(b => b.ContainerId.HasValue)
            .Select(b => b.ContainerId!.Value)
            .Distinct()
            .ToList();
        var containerCodeMap = containerIds.Count > 0 && db.DbMaintenance.IsAnyTable("bc_container", false)
            ? (await db.Queryable<BcContainer>()
                    .Where(c => containerIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.Code })
                    .ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.Code)
            : [];

        var barcodesByDim = inStockBarcodes
            .GroupBy(b => (
                WarehouseId: b.WarehouseId!.Value,
                LocationId: b.LocationId!.Value,
                LotNo: InventoryLotHelper.NormalizeLotNo(b.LotNo)))
            .ToDictionary(g => g.Key, g => g.ToList());

        var hasOwnReservationFilter = query.IncludeReservationId is > 0
            || (!string.IsNullOrWhiteSpace(query.IncludeReservationSourcePage) && query.IncludeReservationSourceId is > 0);

        Dictionary<(long WarehouseId, long LocationId, string LotNo), decimal> ownReservedByDim = [];
        if (hasOwnReservationFilter && db.DbMaintenance.IsAnyTable("inv_reservation", false))
        {
            var srcPage = query.IncludeReservationSourcePage?.Trim();
            var ownRows = await db.Queryable<InvReservation>()
                .Where(r => r.MaterialId == query.MaterialId
                         && r.Status == InventoryReservationStatuses.Active)
                .WhereIF(query.IncludeReservationId is > 0, r => r.Id == query.IncludeReservationId!.Value)
                .WhereIF(query.IncludeReservationId is not > 0 && srcPage != null && query.IncludeReservationSourceId is > 0,
                    r => r.SourcePage == srcPage! && r.SourceId == query.IncludeReservationSourceId!.Value)
                .WhereIF(query.IncludeReservationId is not > 0 && query.IncludeReservationSourceLineId is > 0,
                    r => r.SourceLineId == query.IncludeReservationSourceLineId!.Value)
                .ToListAsync(ct);

            ownReservedByDim = ownRows
                .Where(r => r.RemainingQty > 0m)
                .GroupBy(r => (r.WarehouseId, r.LocationId, InventoryLotHelper.NormalizeLotNo(r.LotNo)))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQty));
        }

        var rawCandidates = new List<FifoCandidateDto>(usableBalances.Count);
        foreach (var bal in usableBalances)
        {
            var dimKey = (bal.WarehouseId, bal.LocationId, bal.LotNo);
            var ownReserved = ownReservedByDim.GetValueOrDefault(dimKey, 0m);
            var effectiveAvailable = Math.Max(0m, bal.Available + Math.Min(ownReserved, bal.Reserved));
            if (effectiveAvailable <= 0m)
            {
                continue;
            }

            var dimBarcodes = barcodesByDim.TryGetValue(dimKey, out var list) ? list : [];

            var produceDate = dimBarcodes
                .Where(b => b.ProduceDate.HasValue)
                .Select(b => b.ProduceDate!.Value)
                .DefaultIfEmpty()
                .Min();
            DateTime? effProduceDate = dimBarcodes.Any(b => b.ProduceDate.HasValue) ? produceDate : null;

            DateTime? barcodeExpireDate = dimBarcodes.Any(b => b.ExpireDate.HasValue)
                ? dimBarcodes.Where(b => b.ExpireDate.HasValue).Min(b => b.ExpireDate!.Value)
                : null;
            DateTime? effExpireDate = (barcodeExpireDate, bal.ExpireDate) switch
            {
                (not null, not null) => barcodeExpireDate.Value <= bal.ExpireDate.Value ? barcodeExpireDate : bal.ExpireDate,
                (not null, null) => barcodeExpireDate,
                (null, not null) => bal.ExpireDate,
                _ => null
            };

            DateTime? firstInDate = bal.FirstInDate
                ?? (dimBarcodes.Any(b => b.InDate.HasValue)
                    ? dimBarcodes.Where(b => b.InDate.HasValue).Min(b => b.InDate!.Value)
                    : bal.CreatedAt);

            whMap.TryGetValue(bal.WarehouseId, out var wh);
            locMap.TryGetValue(bal.LocationId, out var loc);

            var sortedBarcodes = query.IncludeBarcodes
                ? dimBarcodes
                    .OrderBy(b => b.InDate ?? firstInDate ?? DateTime.MaxValue)
                    .ThenBy(b => b.ProduceDate ?? DateTime.MaxValue)
                    .ThenBy(b => b.ExpireDate ?? DateTime.MaxValue)
                    .ThenBy(b => b.Code, StringComparer.Ordinal)
                    .Select(b => new FifoCandidateBarcodeDto
                    {
                        BarcodeId = b.Id,
                        Code = b.Code,
                        Kind = b.Kind,
                        Qty = b.Qty,
                        ContainerId = b.ContainerId,
                        ContainerCode = b.ContainerId.HasValue && containerCodeMap.TryGetValue(b.ContainerId.Value, out var cc) ? cc : null,
                        InDate = b.InDate,
                        ProduceDate = b.ProduceDate,
                        ExpireDate = b.ExpireDate,
                        QualityStatus = b.QualityStatus
                    })
                    .ToList()
                : [];

            rawCandidates.Add(new FifoCandidateDto
            {
                BalanceId = bal.Id,
                MaterialId = bal.MaterialId,
                MaterialCode = material.Code,
                MaterialName = material.Name,
                WarehouseId = bal.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = bal.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LocationName = loc?.Name ?? string.Empty,
                LotNo = bal.LotNo,
                OnHand = bal.OnHand,
                Locked = bal.Locked,
                Reserved = bal.Reserved,
                Available = effectiveAvailable,
                FirstInDate = firstInDate,
                ProduceDate = effProduceDate,
                ExpireDate = effExpireDate,
                RecommendedQty = 0m,
                Barcodes = sortedBarcodes
            });
        }

        rawCandidates.Sort((a, b) => CompareCandidates(a, b, orderTokens));

        var remaining = query.RequiredQty.GetValueOrDefault();
        var allocateQty = query.RequiredQty is > 0m;
        var finalCandidates = new List<FifoCandidateDto>(rawCandidates.Count);
        foreach (var cand in rawCandidates)
        {
            var recQty = 0m;
            if (allocateQty && remaining > 0m)
            {
                recQty = Math.Min(remaining, cand.Available);
                remaining -= recQty;
            }

            finalCandidates.Add(new FifoCandidateDto
            {
                BalanceId = cand.BalanceId,
                MaterialId = cand.MaterialId,
                MaterialCode = cand.MaterialCode,
                MaterialName = cand.MaterialName,
                WarehouseId = cand.WarehouseId,
                WarehouseCode = cand.WarehouseCode,
                WarehouseName = cand.WarehouseName,
                LocationId = cand.LocationId,
                LocationCode = cand.LocationCode,
                LocationName = cand.LocationName,
                LotNo = cand.LotNo,
                OnHand = cand.OnHand,
                Locked = cand.Locked,
                Reserved = cand.Reserved,
                Available = cand.Available,
                FirstInDate = cand.FirstInDate,
                ProduceDate = cand.ProduceDate,
                ExpireDate = cand.ExpireDate,
                RecommendedQty = recQty,
                Barcodes = cand.Barcodes
            });
        }

        return new FifoRecommendResultDto
        {
            MaterialId = query.MaterialId,
            FifoLevel = fifoLevel,
            FifoOrder = fifoOrder,
            TotalAvailable = finalCandidates.Sum(c => c.Available),
            Candidates = finalCandidates
        };
    }

    public async Task<FifoValidationResultDto> ValidateAndRecordViolationAsync(
        FifoValidationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        var (fifoLevel, fifoOrder) = await ResolveFifoParamsAsync(material, request.WarehouseId, ct);
        if (string.Equals(fifoLevel, InventoryFifoLevels.None, StringComparison.OrdinalIgnoreCase))
        {
            return new FifoValidationResultDto
            {
                Passed = true,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                HasViolation = false
            };
        }

        var recommend = await RecommendAsync(
            new FifoRecommendQuery
            {
                MaterialId = request.MaterialId,
                WarehouseId = request.WarehouseId > 0 ? request.WarehouseId : null,
                IncludeBarcodes = false,
                IncludeReservationId = request.IncludeReservationId,
                IncludeReservationSourcePage = request.IncludeReservationSourcePage,
                IncludeReservationSourceId = request.IncludeReservationSourceId,
                IncludeReservationSourceLineId = request.IncludeReservationSourceLineId
            },
            ct);

        if (recommend.Candidates.Count <= 1)
        {
            return new FifoValidationResultDto
            {
                Passed = true,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                HasViolation = false
            };
        }

        var actualLot = InventoryLotHelper.NormalizeLotNo(request.ActualLotNo);
        var orderTokens = ParseOrderTokens(fifoOrder);

        var chosenCandidate = recommend.Candidates.FirstOrDefault(c =>
                                  c.WarehouseId == request.WarehouseId
                                  && c.LocationId == request.LocationId
                                  && string.Equals(c.LotNo, actualLot, StringComparison.Ordinal))
                              ?? recommend.Candidates.FirstOrDefault(c =>
                                  string.Equals(c.LotNo, actualLot, StringComparison.Ordinal));

        var skippedCandidates = recommend.Candidates
            .Where(c => !string.Equals(c.LotNo, actualLot, StringComparison.Ordinal))
            .Where(c => chosenCandidate is null || CompareOrderKeys(c, chosenCandidate, orderTokens) < 0)
            .ToList();

        if (skippedCandidates.Count == 0)
        {
            return new FifoValidationResultDto
            {
                Passed = true,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                HasViolation = false
            };
        }

        if (string.Equals(fifoLevel, InventoryFifoLevels.StrictByDay, StringComparison.OrdinalIgnoreCase)
            && chosenCandidate?.FirstInDate is not null)
        {
            var chosenDay = chosenCandidate.FirstInDate.Value.Date;
            var hasEarlierDay = skippedCandidates.Any(s =>
                s.FirstInDate.HasValue && s.FirstInDate.Value.Date < chosenDay);

            if (!hasEarlierDay)
            {
                return new FifoValidationResultDto
                {
                    Passed = true,
                    FifoLevel = fifoLevel,
                    FifoOrder = fifoOrder,
                    HasViolation = false
                };
            }
        }

        var skippedDtos = skippedCandidates
            .Select(s => new FifoSkippedLotDto
            {
                LotNo = s.LotNo,
                WarehouseId = s.WarehouseId,
                WarehouseCode = s.WarehouseCode,
                LocationId = s.LocationId,
                LocationCode = s.LocationCode,
                Available = s.Available,
                FirstInDate = s.FirstInDate,
                ProduceDate = s.ProduceDate,
                ExpireDate = s.ExpireDate
            })
            .ToList();

        var best = skippedDtos[0];
        var bestDesc = BuildCandidateDescription(best);

        if (string.Equals(fifoLevel, InventoryFifoLevels.Warn, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.OverrideReason))
            {
                throw new BizException(
                    $"先进先出提醒：存在更早可发候选（{bestDesc}），请填写越序原因后再放行",
                    422,
                    422);
            }

            var violation = await RecordViolationAsync(request, actualLot, fifoLevel, skippedDtos, ct);
            return new FifoValidationResultDto
            {
                Passed = true,
                FifoLevel = fifoLevel,
                FifoOrder = fifoOrder,
                HasViolation = true,
                ViolationId = violation.Id,
                SkippedLots = skippedDtos,
                Message = $"已记录越序出库原因：{violation.Reason}"
            };
        }

        // strict 或跨天 strict_by_day：必须携带 allowFifoOverride + overrideReason + authorizedByUserId，且当前用户或授权人拥有 inv:fifo:action:override
        if (!request.AllowFifoOverride
            || string.IsNullOrWhiteSpace(request.OverrideReason)
            || request.AuthorizedByUserId is not > 0)
        {
            throw new BizException(
                $"先进先出管控拦截：存在更早可发候选（{bestDesc}），须提供越序授权放行开关、越序原因及授权人",
                422,
                422);
        }

        var (tenantId, operatorId) = ResolveActor();
        var hasOverridePermission = await HasFifoOverridePermissionAsync(
            tenantId,
            operatorId,
            request.AuthorizedByUserId.Value,
            ct);

        if (!hasOverridePermission)
        {
            throw new BizException(
                $"越序放行失败：当前用户或指定授权人不具备权限 {FifoOverridePermission}",
                422,
                422);
        }

        var strictViolation = await RecordViolationAsync(request, actualLot, fifoLevel, skippedDtos, ct);
        return new FifoValidationResultDto
        {
            Passed = true,
            FifoLevel = fifoLevel,
            FifoOrder = fifoOrder,
            HasViolation = true,
            ViolationId = strictViolation.Id,
            SkippedLots = skippedDtos,
            Message = $"已授权越序放行：{strictViolation.Reason}"
        };
    }

    private async Task<bool> HasFifoOverridePermissionAsync(
        long tenantId,
        long operatorId,
        long authorizedByUserId,
        CancellationToken ct)
    {
        if (currentUser.IsSuperAdmin)
        {
            return true;
        }

        if (operatorId > 0)
        {
            var opPerms = await permissionProvider.GetPermissionsAsync(operatorId, tenantId, ct);
            if (opPerms.Contains(FifoOverridePermission))
            {
                return true;
            }
        }

        if (authorizedByUserId > 0)
        {
            var authPerms = await permissionProvider.GetPermissionsAsync(authorizedByUserId, tenantId, ct);
            if (authPerms.Contains(FifoOverridePermission))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<InvFifoViolation> RecordViolationAsync(
        FifoValidationRequest request,
        string actualLot,
        string fifoLevel,
        IReadOnlyList<FifoSkippedLotDto> skippedDtos,
        CancellationToken ct)
    {
        var (tenantId, operatorId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var traceId = TraceContext.CurrentTraceId;

        var entity = new InvFifoViolation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now,
            IsDeleted = false,
            DocPage = string.IsNullOrWhiteSpace(request.DocPage) ? "stock_outbound" : request.DocPage.Trim(),
            DocId = request.DocId,
            DocNo = string.IsNullOrWhiteSpace(request.DocNo) ? null : request.DocNo.Trim(),
            DocLineId = request.DocLineId,
            MaterialId = request.MaterialId,
            WarehouseId = request.WarehouseId,
            LocationId = request.LocationId,
            SkippedLotsJson = JsonSerializer.Serialize(skippedDtos, AdminJsonOptions.Default),
            ActualLotNo = actualLot,
            ActualQty = request.ActualQty,
            FifoLevel = fifoLevel,
            Reason = request.OverrideReason?.Trim(),
            OperatorId = operatorId,
            AuthorizedBy = request.AuthorizedByUserId,
            OccurredAt = now,
            TraceId = traceId
        };

        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return entity;
    }

    private async Task<(string FifoLevel, string FifoOrder)> ResolveFifoParamsAsync(
        MdMaterial material,
        long? warehouseId,
        CancellationToken ct)
    {
        string? categoryTreePath = null;
        if (material.CategoryId.HasValue && material.CategoryId.Value > 0)
        {
            var category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == material.CategoryId.Value)
                .Select(c => new { c.Id, c.TreePath })
                .FirstAsync(ct);
            categoryTreePath = category?.TreePath;
        }

        var ctx = new ParamResolveContext(
            MaterialId: material.Id,
            CategoryAncestorIds: material.CategoryId is > 0 && string.IsNullOrWhiteSpace(categoryTreePath)
                ? [material.CategoryId.Value]
                : null,
            WarehouseId: warehouseId is > 0 ? warehouseId : null,
            CategoryTreePath: categoryTreePath);

        var level = DefaultFifoLevel;
        var order = DefaultFifoOrder;

        try
        {
            var rawLevel = await paramResolver.GetRawAsync(InventoryParamKeys.FifoLevel, ctx, ct);
            if (!string.IsNullOrWhiteSpace(rawLevel))
            {
                level = rawLevel.Trim().ToLowerInvariant();
            }
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            level = DefaultFifoLevel;
        }

        try
        {
            var rawOrder = await paramResolver.GetRawAsync(InventoryParamKeys.FifoOrder, ctx, ct);
            if (!string.IsNullOrWhiteSpace(rawOrder))
            {
                order = rawOrder.Trim().ToLowerInvariant();
            }
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            order = DefaultFifoOrder;
        }

        return (level, order);
    }

    private static IReadOnlyList<string> ParseOrderTokens(string? fifoOrder)
    {
        if (string.IsNullOrWhiteSpace(fifoOrder))
        {
            return [DefaultFifoOrder];
        }

        var tokens = fifoOrder
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t is "in_date" or "produce_date" or "expire_date" or "lot_no")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return tokens.Count > 0 ? tokens : [DefaultFifoOrder];
    }

    private static int CompareOrderKeys(
        FifoCandidateDto a,
        FifoCandidateDto b,
        IReadOnlyList<string> orderTokens)
    {
        foreach (var token in orderTokens)
        {
            var cmp = token switch
            {
                "in_date" => CompareNullableDate(a.FirstInDate, b.FirstInDate),
                "produce_date" => CompareNullableDate(a.ProduceDate, b.ProduceDate),
                "expire_date" => CompareNullableDate(a.ExpireDate, b.ExpireDate),
                "lot_no" => string.Compare(a.LotNo, b.LotNo, StringComparison.Ordinal),
                _ => 0
            };

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    private static int CompareCandidates(
        FifoCandidateDto a,
        FifoCandidateDto b,
        IReadOnlyList<string> orderTokens)
    {
        var primary = CompareOrderKeys(a, b, orderTokens);
        if (primary != 0)
        {
            return primary;
        }

        var cmp = CompareNullableDate(a.FirstInDate, b.FirstInDate);
        if (cmp != 0) return cmp;

        cmp = string.Compare(a.LotNo, b.LotNo, StringComparison.Ordinal);
        if (cmp != 0) return cmp;

        cmp = a.WarehouseId.CompareTo(b.WarehouseId);
        if (cmp != 0) return cmp;

        cmp = a.LocationId.CompareTo(b.LocationId);
        if (cmp != 0) return cmp;

        return a.BalanceId.CompareTo(b.BalanceId);
    }

    private static int CompareNullableDate(DateTime? left, DateTime? right)
    {
        if (!left.HasValue && !right.HasValue) return 0;
        if (!left.HasValue) return 1;
        if (!right.HasValue) return -1;
        return DateTime.Compare(left.Value, right.Value);
    }

    private static string BuildCandidateDescription(FifoSkippedLotDto cand)
    {
        var lotPart = string.IsNullOrEmpty(cand.LotNo) ? "无批号" : $"批号 {cand.LotNo}";
        var inDatePart = cand.FirstInDate.HasValue
            ? $"入库 {cand.FirstInDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : "入库未知";
        return $"{lotPart}，库位 {cand.LocationCode}，可用 {cand.Available:0.######}，{inDatePart}";
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);
}
