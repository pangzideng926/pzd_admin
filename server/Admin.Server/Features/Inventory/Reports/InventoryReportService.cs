using System.Data;
using System.Globalization;
using Admin.Framework.DataScope;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Reports;

/// <summary>
/// 库存统计报表服务实现（B2-04）：
/// 严格执行按用户分仓数据权限过滤，并提供 MiniExcel <c>.xlsx</c> 导出。
/// </summary>
public sealed class InventoryReportService(
    ISqlSugarClient db,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IInventoryReportService
{
    private const int MaxExportRows = 10_000;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private static readonly (string Code, string Label)[] AgingBucketsOrder =
    [
        ("0-30", "0~30天"),
        ("31-60", "31~60天"),
        ("61-90", "61~90天"),
        ("90+", "90天以上")
    ];

    private bool TryGetRestrictedWarehouses(out IReadOnlyList<long> allowedWarehouseIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWarehouseIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWarehouseIds = [];
        return false;
    }

    private void EnsureWarehouseAccess(long? warehouseId)
    {
        if (warehouseId is > 0 && TryGetRestrictedWarehouses(out _) && !dataScopeContext!.Current.HasWarehouseAccess(warehouseId.Value))
        {
            throw new BizException("当前用户无权查询所选仓库的库存报表", 403, 403);
        }
    }

    // ==================== 1. 库龄分析报表 ====================

    public async Task<InventoryAgingReportDto> GetAgingReportAsync(
        InventoryAgingReportQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (asOfDate, summary, filtered) = await BuildAgingDataAsync(query, ct);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var paged = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new InventoryAgingReportDto
        {
            AsOfDate = asOfDate,
            Summary = summary,
            Items = paged,
            Total = filtered.Count,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<(byte[] Content, string FileName)> ExportAgingReportAsync(
        InventoryAgingReportQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (_, _, filtered) = await BuildAgingDataAsync(query, ct);

        using var table = new DataTable();
        table.Columns.Add("仓库编码", typeof(string));
        table.Columns.Add("仓库名称", typeof(string));
        table.Columns.Add("库位编码", typeof(string));
        table.Columns.Add("物料编码", typeof(string));
        table.Columns.Add("物料名称", typeof(string));
        table.Columns.Add("规格型号", typeof(string));
        table.Columns.Add("单位", typeof(string));
        table.Columns.Add("批次号", typeof(string));
        table.Columns.Add("在库数量", typeof(decimal));
        table.Columns.Add("可用数量", typeof(decimal));
        table.Columns.Add("首次入库日期", typeof(string));
        table.Columns.Add("库龄(天)", typeof(int));
        table.Columns.Add("库龄分桶", typeof(string));
        table.Columns.Add("有效期至", typeof(string));
        table.Columns.Add("剩余效期(天)", typeof(string));

        foreach (var item in filtered.Take(MaxExportRows))
        {
            var r = table.NewRow();
            r["仓库编码"] = item.WarehouseCode;
            r["仓库名称"] = item.WarehouseName;
            r["库位编码"] = item.LocationCode;
            r["物料编码"] = item.MaterialCode;
            r["物料名称"] = item.MaterialName;
            r["规格型号"] = item.MaterialSpec ?? string.Empty;
            r["单位"] = item.UomName ?? string.Empty;
            r["批次号"] = item.LotNo;
            r["在库数量"] = item.OnHand;
            r["可用数量"] = item.Available;
            r["首次入库日期"] = item.FirstInDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            r["库龄(天)"] = item.AgingDays;
            r["库龄分桶"] = item.BucketLabel;
            r["有效期至"] = item.ExpireDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
            r["剩余效期(天)"] = item.RemainingShelfLifeDays?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            table.Rows.Add(r);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        return (ms.ToArray(), $"inv-aging-report-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx");
    }

    private async Task<(DateTime AsOfDate, InventoryAgingSummaryDto Summary, List<InventoryAgingItemDto> Filtered)> BuildAgingDataAsync(
        InventoryAgingReportQuery query,
        CancellationToken ct)
    {
        EnsureWarehouseAccess(query.WarehouseId);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var asOfDate = (query.AsOfDate ?? _timeProvider.GetUtcNow().UtcDateTime).Date;
        var lotNoFilter = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.OnHand > 0m)
            .WhereIF(hasScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.MaterialId is > 0, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.LocationId is > 0, b => b.LocationId == query.LocationId!.Value)
            .WhereIF(lotNoFilter is not null, b => b.LotNo.Contains(lotNoFilter!))
            .WhereIF(!string.IsNullOrEmpty(keyword), b =>
                b.LotNo.Contains(keyword!)
                || (keywordMatIds != null && keywordMatIds.Contains(b.MaterialId)))
            .ToListAsync(ct);

        var (materials, warehouses, locations, uoms) = await LoadMasterDataMapsAsync(
            balances.Select(b => b.MaterialId).Distinct().ToList(),
            balances.Select(b => b.WarehouseId).Distinct().ToList(),
            balances.Select(b => b.LocationId).Distinct().ToList(),
            ct);

        var allItems = new List<InventoryAgingItemDto>(balances.Count);
        foreach (var bal in balances)
        {
            materials.TryGetValue(bal.MaterialId, out var mat);
            warehouses.TryGetValue(bal.WarehouseId, out var wh);
            locations.TryGetValue(bal.LocationId, out var loc);
            string? uomName = mat is not null && uoms.TryGetValue(mat.StockUomId, out var uom) ? uom.Name : null;

            var firstInDate = (bal.FirstInDate ?? bal.CreatedAt).Date;
            var agingDays = Math.Max(0, (int)(asOfDate - firstInDate).TotalDays);
            var (bucketCode, bucketLabel) = ResolveAgingBucket(agingDays);

            DateTime? expireDate = bal.ExpireDate
                ?? (mat?.ShelfLifeDays is > 0 ? firstInDate.AddDays(mat.ShelfLifeDays.Value) : null);
            int? remainingShelfLifeDays = expireDate.HasValue
                ? (int)(expireDate.Value.Date - asOfDate).TotalDays
                : null;

            allItems.Add(new InventoryAgingItemDto
            {
                BalanceId = bal.Id,
                WarehouseId = bal.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = bal.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                MaterialId = bal.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                UomName = uomName,
                LotNo = bal.LotNo,
                OnHand = bal.OnHand,
                Locked = bal.Locked,
                Reserved = bal.Reserved,
                Available = bal.Available,
                FirstInDate = firstInDate,
                AgingDays = agingDays,
                BucketCode = bucketCode,
                BucketLabel = bucketLabel,
                ExpireDate = expireDate,
                RemainingShelfLifeDays = remainingShelfLifeDays
            });
        }

        var totalOnHand = allItems.Sum(x => x.OnHand);
        var totalAvailable = allItems.Sum(x => x.Available);

        var buckets = AgingBucketsOrder.Select(b =>
        {
            var matched = allItems.Where(x => x.BucketCode == b.Code).ToList();
            var qty = matched.Sum(x => x.OnHand);
            var ratio = totalOnHand > 0m
                ? Math.Round(qty / totalOnHand * 100m, 2, MidpointRounding.AwayFromZero)
                : 0m;
            return new InventoryAgingBucketDto
            {
                BucketCode = b.Code,
                Label = b.Label,
                ItemCount = matched.Count,
                OnHandQty = qty,
                AvailableQty = matched.Sum(x => x.Available),
                RatioPct = ratio
            };
        }).ToList();

        var summary = new InventoryAgingSummaryDto
        {
            TotalOnHand = totalOnHand,
            TotalAvailable = totalAvailable,
            Buckets = buckets
        };

        var ageBucketFilter = string.IsNullOrWhiteSpace(query.AgeBucket) ? null : NormalizeBucketFilter(query.AgeBucket);
        var filtered = allItems
            .Where(x => ageBucketFilter is null || x.BucketCode == ageBucketFilter)
            .OrderByDescending(x => x.AgingDays)
            .ThenBy(x => x.WarehouseCode)
            .ThenBy(x => x.MaterialCode)
            .ThenBy(x => x.BalanceId)
            .ToList();

        return (asOfDate, summary, filtered);
    }

    private static (string Code, string Label) ResolveAgingBucket(int agingDays)
        => agingDays switch
        {
            <= 30 => ("0-30", "0~30天"),
            <= 60 => ("31-60", "31~60天"),
            <= 90 => ("61-90", "61~90天"),
            _ => ("90+", "90天以上")
        };

    private static string NormalizeBucketFilter(string raw)
        => raw.Trim() switch
        {
            "0-30" or "0~30天" => "0-30",
            "31-60" or "31~60天" => "31-60",
            "61-90" or "61~90天" => "61-90",
            "90+" or "90天以上" => "90+",
            _ => raw.Trim()
        };

    // ==================== 2. 呆滞库存报表 ====================

    public async Task<InventorySluggishReportDto> GetSluggishReportAsync(
        InventorySluggishReportQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (asOfDate, summary, items) = await BuildSluggishDataAsync(query, ct);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var paged = items.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new InventorySluggishReportDto
        {
            AsOfDate = asOfDate,
            Summary = summary,
            Items = paged,
            Total = items.Count,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<(byte[] Content, string FileName)> ExportSluggishReportAsync(
        InventorySluggishReportQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (_, _, items) = await BuildSluggishDataAsync(query, ct);

        using var table = new DataTable();
        table.Columns.Add("仓库编码", typeof(string));
        table.Columns.Add("仓库名称", typeof(string));
        table.Columns.Add("库位编码", typeof(string));
        table.Columns.Add("物料编码", typeof(string));
        table.Columns.Add("物料名称", typeof(string));
        table.Columns.Add("规格型号", typeof(string));
        table.Columns.Add("单位", typeof(string));
        table.Columns.Add("批次号", typeof(string));
        table.Columns.Add("在库数量", typeof(decimal));
        table.Columns.Add("可用数量", typeof(decimal));
        table.Columns.Add("首次入库日期", typeof(string));
        table.Columns.Add("最后出库日期", typeof(string));
        table.Columns.Add("呆滞天数", typeof(int));

        foreach (var item in items.Take(MaxExportRows))
        {
            var r = table.NewRow();
            r["仓库编码"] = item.WarehouseCode;
            r["仓库名称"] = item.WarehouseName;
            r["库位编码"] = item.LocationCode;
            r["物料编码"] = item.MaterialCode;
            r["物料名称"] = item.MaterialName;
            r["规格型号"] = item.MaterialSpec ?? string.Empty;
            r["单位"] = item.UomName ?? string.Empty;
            r["批次号"] = item.LotNo;
            r["在库数量"] = item.OnHand;
            r["可用数量"] = item.Available;
            r["首次入库日期"] = item.FirstInDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            r["最后出库日期"] = item.LastOutboundAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "从未出库";
            r["呆滞天数"] = item.SluggishDays;
            table.Rows.Add(r);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        return (ms.ToArray(), $"inv-sluggish-report-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx");
    }

    private async Task<(DateTime AsOfDate, InventorySluggishSummaryDto Summary, List<InventorySluggishItemDto> Items)> BuildSluggishDataAsync(
        InventorySluggishReportQuery query,
        CancellationToken ct)
    {
        if (query.InactiveDays <= 0)
        {
            throw new BizException("呆滞天数 inactiveDays 必须大于 0", 422, 422);
        }

        EnsureWarehouseAccess(query.WarehouseId);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var asOfDate = (query.AsOfDate ?? now).Date;
        var upperOccurredExclusive = asOfDate.AddDays(1);
        var cutoffDate = asOfDate.AddDays(-query.InactiveDays);
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.OnHand > 0m)
            .WhereIF(hasScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.MaterialId is > 0, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.LocationId is > 0, b => b.LocationId == query.LocationId!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), b =>
                b.LotNo.Contains(keyword!)
                || (keywordMatIds != null && keywordMatIds.Contains(b.MaterialId)))
            .ToListAsync(ct);

        if (balances.Count == 0)
        {
            return (asOfDate, new InventorySluggishSummaryDto { InactiveDays = query.InactiveDays }, []);
        }

        var matIds = balances.Select(b => b.MaterialId).Distinct().ToList();
        var whIds = balances.Select(b => b.WarehouseId).Distinct().ToList();
        var locIds = balances.Select(b => b.LocationId).Distinct().ToList();

        var outLedgers = await db.Queryable<InvLedger>()
            .Where(l => l.Direction == InventoryDirections.Out
                     && l.OccurredAt < upperOccurredExclusive
                     && matIds.Contains(l.MaterialId)
                     && whIds.Contains(l.WarehouseId))
            .ToListAsync(ct);

        var lastOutByDim = outLedgers
            .GroupBy(l => new InventoryDimensionKey(l.MaterialId, l.WarehouseId, l.LocationId, l.LotNo).Normalize())
            .ToDictionary(g => g.Key, g => g.Max(x => x.OccurredAt));

        var (materials, warehouses, locations, uoms) = await LoadMasterDataMapsAsync(matIds, whIds, locIds, ct);

        var items = new List<InventorySluggishItemDto>();
        foreach (var bal in balances)
        {
            var dim = new InventoryDimensionKey(bal.MaterialId, bal.WarehouseId, bal.LocationId, bal.LotNo).Normalize();
            var hasOut = lastOutByDim.TryGetValue(dim, out var lastOutAt);
            var firstInDate = (bal.FirstInDate ?? bal.CreatedAt).Date;

            var refDate = hasOut ? lastOutAt.Date : firstInDate;
            if (refDate > cutoffDate)
            {
                continue;
            }

            var sluggishDays = Math.Max(0, (int)(asOfDate - refDate).TotalDays);

            materials.TryGetValue(bal.MaterialId, out var mat);
            warehouses.TryGetValue(bal.WarehouseId, out var wh);
            locations.TryGetValue(bal.LocationId, out var loc);
            string? uomName = mat is not null && uoms.TryGetValue(mat.StockUomId, out var uom) ? uom.Name : null;

            items.Add(new InventorySluggishItemDto
            {
                BalanceId = bal.Id,
                WarehouseId = bal.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = bal.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                MaterialId = bal.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                UomName = uomName,
                LotNo = bal.LotNo,
                OnHand = bal.OnHand,
                Available = bal.Available,
                FirstInDate = firstInDate,
                LastOutboundAt = hasOut ? lastOutAt : null,
                SluggishDays = sluggishDays
            });
        }

        items = items
            .OrderByDescending(x => x.SluggishDays)
            .ThenByDescending(x => x.OnHand)
            .ThenBy(x => x.WarehouseCode)
            .ThenBy(x => x.MaterialCode)
            .ThenBy(x => x.BalanceId)
            .ToList();

        var summary = new InventorySluggishSummaryDto
        {
            InactiveDays = query.InactiveDays,
            TotalItemCount = items.Count,
            TotalOnHand = items.Sum(x => x.OnHand),
            TotalAvailable = items.Sum(x => x.Available)
        };

        return (asOfDate, summary, items);
    }

    // ==================== 3. 收发存汇总报表（数量口径） ====================

    public async Task<InventoryInOutBalanceReportDto> GetInOutBalanceReportAsync(
        InventoryInOutBalanceQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (startDate, endDate, summary, items) = await BuildInOutBalanceDataAsync(query, ct);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var paged = items.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new InventoryInOutBalanceReportDto
        {
            StartDate = startDate,
            EndDate = endDate,
            Summary = summary,
            Items = paged,
            Total = items.Count,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<(byte[] Content, string FileName)> ExportInOutBalanceReportAsync(
        InventoryInOutBalanceQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (_, _, _, items) = await BuildInOutBalanceDataAsync(query, ct);

        using var table = new DataTable();
        table.Columns.Add("仓库编码", typeof(string));
        table.Columns.Add("仓库名称", typeof(string));
        table.Columns.Add("物料编码", typeof(string));
        table.Columns.Add("物料名称", typeof(string));
        table.Columns.Add("规格型号", typeof(string));
        table.Columns.Add("单位", typeof(string));
        table.Columns.Add("期初结存", typeof(decimal));
        table.Columns.Add("期间入库", typeof(decimal));
        table.Columns.Add("期间出库", typeof(decimal));
        table.Columns.Add("期末结存", typeof(decimal));

        foreach (var item in items.Take(MaxExportRows))
        {
            var r = table.NewRow();
            r["仓库编码"] = item.WarehouseCode;
            r["仓库名称"] = item.WarehouseName;
            r["物料编码"] = item.MaterialCode;
            r["物料名称"] = item.MaterialName;
            r["规格型号"] = item.MaterialSpec ?? string.Empty;
            r["单位"] = item.UomName ?? string.Empty;
            r["期初结存"] = item.OpeningQty;
            r["期间入库"] = item.InQty;
            r["期间出库"] = item.OutQty;
            r["期末结存"] = item.ClosingQty;
            table.Rows.Add(r);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        return (ms.ToArray(), $"inv-in-out-balance-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx");
    }

    private async Task<(DateTime StartDate, DateTime EndDate, InventoryInOutBalanceSummaryDto Summary, List<InventoryInOutBalanceItemDto> Items)> BuildInOutBalanceDataAsync(
        InventoryInOutBalanceQuery query,
        CancellationToken ct)
    {
        EnsureWarehouseAccess(query.WarehouseId);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        var today = _timeProvider.GetUtcNow().UtcDateTime.Date;
        var startDate = (query.StartDate ?? today.AddDays(-30)).Date;
        var endDate = (query.EndDate ?? today).Date;

        if (endDate < startDate)
        {
            throw new BizException("结束日期不能早于开始日期", 422, 422);
        }

        var startUtc = startDate;
        var endExclusiveUtc = endDate.AddDays(1);
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (keywordMatIds.Count == 0)
            {
                return (startDate, endDate, new InventoryInOutBalanceSummaryDto(), []);
            }
        }

        var balances = await db.Queryable<InvBalance>()
            .WhereIF(hasScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.MaterialId is > 0, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(keywordMatIds is not null, b => keywordMatIds!.Contains(b.MaterialId))
            .ToListAsync(ct);

        var ledgers = await db.Queryable<InvLedger>()
            .WhereIF(hasScope, l => allowedWhIds.Contains(l.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, l => l.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.MaterialId is > 0, l => l.MaterialId == query.MaterialId!.Value)
            .WhereIF(keywordMatIds is not null, l => keywordMatIds!.Contains(l.MaterialId))
            .ToListAsync(ct);

        var currentOnHandByDim = balances
            .GroupBy(b => (b.WarehouseId, b.MaterialId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.OnHand));

        var ledgerByDim = ledgers
            .GroupBy(l => (l.WarehouseId, l.MaterialId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var allDims = currentOnHandByDim.Keys
            .Union(ledgerByDim.Keys)
            .ToList();

        if (allDims.Count == 0)
        {
            return (startDate, endDate, new InventoryInOutBalanceSummaryDto(), []);
        }

        var (materials, warehouses, _, uoms) = await LoadMasterDataMapsAsync(
            allDims.Select(d => d.MaterialId).Distinct().ToList(),
            allDims.Select(d => d.WarehouseId).Distinct().ToList(),
            [],
            ct);

        var items = new List<InventoryInOutBalanceItemDto>(allDims.Count);
        foreach (var dim in allDims)
        {
            currentOnHandByDim.TryGetValue(dim, out var currentOnHand);
            ledgerByDim.TryGetValue(dim, out var dimLedgers);

            decimal inQty = 0m;
            decimal outQty = 0m;
            decimal afterEndNet = 0m;

            if (dimLedgers is not null)
            {
                foreach (var l in dimLedgers)
                {
                    var isIn = string.Equals(l.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase);
                    if (l.OccurredAt >= startUtc && l.OccurredAt < endExclusiveUtc)
                    {
                        if (isIn) inQty += l.Qty;
                        else outQty += l.Qty;
                    }
                    else if (l.OccurredAt >= endExclusiveUtc)
                    {
                        afterEndNet += isIn ? l.Qty : -l.Qty;
                    }
                }
            }

            // 期末 = 实时在库 - 区间结束后的净变动；期初 = 期末 - 期间入库 + 期间出库
            // 严格保证：期初 + 入库 - 出库 == 期末，且与 InvBalance + InvLedger 一致
            var closingQty = currentOnHand - afterEndNet;
            var openingQty = closingQty - inQty + outQty;

            if (!query.IncludeZero
                && openingQty == 0m
                && inQty == 0m
                && outQty == 0m
                && closingQty == 0m)
            {
                continue;
            }

            materials.TryGetValue(dim.MaterialId, out var mat);
            warehouses.TryGetValue(dim.WarehouseId, out var wh);
            string? uomName = mat is not null && uoms.TryGetValue(mat.StockUomId, out var uom) ? uom.Name : null;

            items.Add(new InventoryInOutBalanceItemDto
            {
                WarehouseId = dim.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                MaterialId = dim.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                UomName = uomName,
                OpeningQty = openingQty,
                InQty = inQty,
                OutQty = outQty,
                ClosingQty = closingQty
            });
        }

        items = items
            .OrderBy(x => x.WarehouseCode)
            .ThenBy(x => x.MaterialCode)
            .ThenBy(x => x.WarehouseId)
            .ThenBy(x => x.MaterialId)
            .ToList();

        var summary = new InventoryInOutBalanceSummaryDto
        {
            TotalOpeningQty = items.Sum(x => x.OpeningQty),
            TotalInQty = items.Sum(x => x.InQty),
            TotalOutQty = items.Sum(x => x.OutQty),
            TotalClosingQty = items.Sum(x => x.ClosingQty)
        };

        return (startDate, endDate, summary, items);
    }

    private async Task<(
        Dictionary<long, MdMaterial> Materials,
        Dictionary<long, MdWarehouse> Warehouses,
        Dictionary<long, MdLocation> Locations,
        Dictionary<long, MdUom> Uoms)> LoadMasterDataMapsAsync(
        IReadOnlyList<long> matIds,
        IReadOnlyList<long> whIds,
        IReadOnlyList<long> locIds,
        CancellationToken ct)
    {
        var materials = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var warehouses = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locations = locIds.Count == 0
            ? new Dictionary<long, MdLocation>()
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var uomIds = materials.Values.Select(m => m.StockUomId).Where(id => id > 0).Distinct().ToList();
        var uoms = uomIds.Count == 0
            ? new Dictionary<long, MdUom>()
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct))
                .ToDictionary(u => u.Id);

        return (materials, warehouses, locations, uoms);
    }
}
