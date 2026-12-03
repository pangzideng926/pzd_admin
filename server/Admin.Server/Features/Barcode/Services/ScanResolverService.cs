using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 统一扫码解析服务接口（Web 与 PDA 共用，Spec §10.6）。
/// </summary>
public interface IScanResolverService
{
    Task<ScanResolveResultDto> ResolveAsync(string value, CancellationToken ct = default);
    Task<ScanResolveResultDto> ResolveAsync(string value, long? preferredWarehouseId, CancellationToken ct = default);
}

/// <summary>
/// 统一扫码解析服务实现：支持前缀指令（WH:/LOC:/仓库:库位），并按 条码/容器 -> 物料 -> 仓库 -> 库位 -> 已发布低代码单据号 顺序识别。
/// </summary>
public sealed partial class ScanResolverService(
    ISqlSugarClient db,
    IContainerService containerService,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IScanResolverService
{
    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeTableNameRegex();

    public Task<ScanResolveResultDto> ResolveAsync(string value, CancellationToken ct = default)
        => ResolveAsync(value, null, ct);

    public async Task<ScanResolveResultDto> ResolveAsync(
        string value,
        long? preferredWarehouseId,
        CancellationToken ct = default)
    {
        var raw = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw))
        {
            return new ScanResolveResultDto
            {
                Matched = false,
                RawValue = raw,
                Kind = ScanResolveKinds.Unknown
            };
        }

        // 0. 支持显式扫码指令（WH:仓库编码 / LOC:库位编码 / 仓库编码:库位编码）
        if (raw.StartsWith("WH:", StringComparison.OrdinalIgnoreCase))
        {
            var whCode = raw[3..].Trim();
            if (!string.IsNullOrEmpty(whCode))
            {
                var whMatch = await TryResolveWarehouseAsync(whCode, ct);
                if (whMatch is not null)
                {
                    return new ScanResolveResultDto
                    {
                        Matched = true,
                        RawValue = raw,
                        Kind = ScanResolveKinds.Warehouse,
                        Warehouse = whMatch
                    };
                }
            }

            return new ScanResolveResultDto
            {
                Matched = false,
                RawValue = raw,
                Kind = ScanResolveKinds.Unknown
            };
        }

        if (raw.StartsWith("LOC:", StringComparison.OrdinalIgnoreCase))
        {
            var locCode = raw[4..].Trim();
            if (!string.IsNullOrEmpty(locCode))
            {
                var locMatch = await TryResolveLocationAsync(locCode, preferredWarehouseId, ct);
                if (locMatch is not null)
                {
                    return new ScanResolveResultDto
                    {
                        Matched = true,
                        RawValue = raw,
                        Kind = ScanResolveKinds.Location,
                        Location = locMatch
                    };
                }
            }

            return new ScanResolveResultDto
            {
                Matched = false,
                RawValue = raw,
                Kind = ScanResolveKinds.Unknown
            };
        }

        var colonIdx = raw.IndexOf(':');
        if (colonIdx > 0 && colonIdx < raw.Length - 1)
        {
            var leftWhCode = raw[..colonIdx].Trim();
            var rightLocCode = raw[(colonIdx + 1)..].Trim();
            if (!string.IsNullOrEmpty(leftWhCode) && !string.IsNullOrEmpty(rightLocCode))
            {
                var prefixWh = await db.Queryable<MdWarehouse>()
                    .Where(w => w.Code == leftWhCode)
                    .FirstAsync(ct);
                if (prefixWh is not null)
                {
                    var scopedLoc = await TryResolveLocationAsync(rightLocCode, prefixWh.Id, ct);
                    if (scopedLoc is not null && scopedLoc.WarehouseId == prefixWh.Id)
                    {
                        return new ScanResolveResultDto
                        {
                            Matched = true,
                            RawValue = raw,
                            Kind = ScanResolveKinds.Location,
                            Location = scopedLoc
                        };
                    }
                }
            }
        }

        // 1. 优先识别 bc_barcode（unit / lot / container）
        var barcode = await db.Queryable<BcBarcode>()
            .Where(b => b.Code == raw)
            .FirstAsync(ct);

        if (barcode is not null)
        {
            var mappedBarcode = (await BarcodeServiceHelper.MapBarcodesAsync(db, [barcode], ct))[0];

            if (string.Equals(barcode.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
            {
                var containerExists = await db.Queryable<BcContainer>()
                    .Where(c => c.Code == barcode.Code)
                    .AnyAsync(ct);

                if (containerExists)
                {
                    var detail = await containerService.GetDetailAsync(barcode.Code, ct);
                    return new ScanResolveResultDto
                    {
                        Matched = true,
                        RawValue = raw,
                        Kind = ScanResolveKinds.Container,
                        Barcode = mappedBarcode,
                        Container = detail.Container,
                        ExpandedBarcodes = detail.ExpandedBarcodes
                    };
                }
            }

            return new ScanResolveResultDto
            {
                Matched = true,
                RawValue = raw,
                Kind = BarcodeKinds.Normalize(barcode.Kind),
                Barcode = mappedBarcode
            };
        }

        // 2. 按物料编码识别 md_material
        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Code == raw)
            .FirstAsync(ct);

        if (material is not null)
        {
            var uom = await db.Queryable<MdUom>()
                .Where(u => u.Id == material.StockUomId)
                .Select(u => new { u.Code, u.Name })
                .FirstAsync(ct);

            return new ScanResolveResultDto
            {
                Matched = true,
                RawValue = raw,
                Kind = ScanResolveKinds.Material,
                Material = new ScanMaterialDto
                {
                    Id = material.Id,
                    Code = material.Code,
                    Name = material.Name,
                    Spec = material.Spec,
                    Model = material.Model,
                    ControlType = material.ControlType,
                    InspectMode = material.InspectMode,
                    StockUomId = material.StockUomId,
                    StockUomCode = uom?.Code,
                    StockUomName = uom?.Name,
                    Status = material.Status
                }
            };
        }

        // 3. 按仓库编码识别 md_warehouse
        var warehouse = await TryResolveWarehouseAsync(raw, ct);
        if (warehouse is not null)
        {
            return new ScanResolveResultDto
            {
                Matched = true,
                RawValue = raw,
                Kind = ScanResolveKinds.Warehouse,
                Warehouse = warehouse
            };
        }

        // 4. 按库位编码识别 md_location（支持首选仓库消歧）
        var location = await TryResolveLocationAsync(raw, preferredWarehouseId, ct);
        if (location is not null)
        {
            return new ScanResolveResultDto
            {
                Matched = true,
                RawValue = raw,
                Kind = ScanResolveKinds.Location,
                Location = location
            };
        }

        // 5. 检索已发布的低代码业务单据（检查表含 doc_no 列）
        var docMatch = await TryResolvePublishedDocumentAsync(raw, ct);
        if (docMatch is not null)
        {
            return new ScanResolveResultDto
            {
                Matched = true,
                RawValue = raw,
                Kind = ScanResolveKinds.Document,
                Document = docMatch
            };
        }

        return new ScanResolveResultDto
        {
            Matched = false,
            RawValue = raw,
            Kind = ScanResolveKinds.Unknown
        };
    }

    private async Task<ScanDocumentDto?> TryResolvePublishedDocumentAsync(string docNo, CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_page", false))
        {
            return null;
        }

        var publishedPages = await db.Queryable<LcPage>()
            .Where(p => p.Status == LcPageStatus.Published)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        if (publishedPages.Count == 0)
        {
            return null;
        }

        var pageIds = publishedPages.Select(p => p.Id).ToList();
        var headerTableMap = new Dictionary<long, string>();
        if (db.DbMaintenance.IsAnyTable("lc_table", false))
        {
            var headerTables = await db.Queryable<LcTable>()
                .Where(t => pageIds.Contains(t.PageId) && t.Role == LcTableRole.Header && t.Status == LcMetaStatus.Active)
                .ToListAsync(ct);

            foreach (var t in headerTables)
            {
                if (!string.IsNullOrWhiteSpace(t.PhysicalName))
                {
                    headerTableMap[t.PageId] = t.PhysicalName.Trim();
                }
            }
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        foreach (var page in publishedPages)
        {
            var physicalTable = headerTableMap.TryGetValue(page.Id, out var explicitName)
                ? explicitName
                : $"lc_{page.Code}";

            if (!SafeTableNameRegex().IsMatch(physicalTable)
                || !db.DbMaintenance.IsAnyTable(physicalTable, false))
            {
                continue;
            }

            var columns = db.DbMaintenance
                .GetColumnInfosByTableName(physicalTable, false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (!columns.Contains("doc_no") || !columns.Contains("id"))
            {
                continue;
            }

            var selectCols = new List<string> { "\"id\"", "\"doc_no\"" };
            var hasDocStatus = columns.Contains("doc_status");
            var hasProgress = columns.Contains("progress");
            var hasCreatedAt = columns.Contains("created_at");
            var hasTenantId = columns.Contains("tenant_id");
            var hasIsDeleted = columns.Contains("is_deleted");

            if (hasDocStatus) selectCols.Add("\"doc_status\"");
            if (hasProgress) selectCols.Add("\"progress\"");
            if (hasCreatedAt) selectCols.Add("\"created_at\"");

            var whereClauses = new List<string> { "\"doc_no\" = @docNo COLLATE NOCASE" };
            var parameters = new List<SugarParameter> { new("@docNo", docNo) };

            if (hasTenantId)
            {
                whereClauses.Add("\"tenant_id\" = @tenantId");
                parameters.Add(new("@tenantId", tenantId));
            }

            if (hasIsDeleted)
            {
                whereClauses.Add("\"is_deleted\" = 0");
            }

            var sql = $"SELECT {string.Join(", ", selectCols)} FROM \"{physicalTable}\" WHERE {string.Join(" AND ", whereClauses)} LIMIT 1";
            var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
            if (table.Rows.Count == 0)
            {
                continue;
            }

            var row = table.Rows[0];
            return new ScanDocumentDto
            {
                PageCode = page.Code,
                PageName = page.Name,
                RecordId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
                DocNo = Convert.ToString(row["doc_no"], CultureInfo.InvariantCulture) ?? docNo,
                DocStatus = hasDocStatus && row["doc_status"] is not null and not DBNull
                    ? Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture)
                    : null,
                Progress = hasProgress && row["progress"] is not null and not DBNull
                    ? Convert.ToInt32(row["progress"], CultureInfo.InvariantCulture)
                    : null,
                CreatedAt = hasCreatedAt && row["created_at"] is not null and not DBNull
                    ? Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture)
                    : null
            };
        }

        // 兜底：若页面元数据尚未初始化，仍支持直接按销售订单主表识别 SO 单号
        if (docNo.StartsWith("SO-", StringComparison.OrdinalIgnoreCase)
            && db.DbMaintenance.IsAnyTable("wms_sal_order_header", false))
        {
            var fallbackSql = "SELECT \"id\", \"doc_no\", \"doc_status\", \"progress\", \"created_at\" " +
                              "FROM \"wms_sal_order_header\" " +
                              "WHERE \"doc_no\" = @docNo COLLATE NOCASE AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 LIMIT 1";
            var table = await db.Ado.GetDataTableAsync(
                fallbackSql,
                new SugarParameter[]
                {
                    new("@docNo", docNo),
                    new("@tenantId", tenantId)
                });
            if (table.Rows.Count > 0)
            {
                var row = table.Rows[0];
                return new ScanDocumentDto
                {
                    PageCode = "sal_order",
                    PageName = "销售订单",
                    RecordId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
                    DocNo = Convert.ToString(row["doc_no"], CultureInfo.InvariantCulture) ?? docNo,
                    DocStatus = row["doc_status"] is not null and not DBNull
                        ? Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture)
                        : null,
                    Progress = row["progress"] is not null and not DBNull
                        ? Convert.ToInt32(row["progress"], CultureInfo.InvariantCulture)
                        : null,
                    CreatedAt = row["created_at"] is not null and not DBNull
                        ? Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture)
                        : null
                };
            }
        }

        return null;
    }

    private async Task<ScanWarehouseDto?> TryResolveWarehouseAsync(string code, CancellationToken ct)
    {
        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Code == code)
            .OrderByDescending(w => w.Status)
            .OrderBy(w => w.Id)
            .FirstAsync(ct);

        if (wh is null)
        {
            return null;
        }

        var defaultLoc = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == wh.Id && l.Status == 1 && !l.IsFrozen)
            .OrderByDescending(l => l.IsDefault)
            .OrderBy(l => l.Id)
            .FirstAsync(ct);

        if (defaultLoc is not null && !defaultLoc.IsDefault && wh.LocationRequired)
        {
            defaultLoc = null;
        }

        return new ScanWarehouseDto
        {
            Id = wh.Id,
            Code = wh.Code,
            Name = wh.Name,
            Type = wh.Type,
            LocationRequired = wh.LocationRequired,
            Status = wh.Status,
            DefaultLocationId = defaultLoc?.Id,
            DefaultLocationCode = defaultLoc?.Code,
            DefaultLocationName = defaultLoc?.Name
        };
    }

    private async Task<ScanLocationDto?> TryResolveLocationAsync(
        string code,
        long? preferredWarehouseId,
        CancellationToken ct)
    {
        var candidates = await db.Queryable<MdLocation>()
            .Where(l => l.Code == code)
            .OrderByDescending(l => l.Status)
            .OrderBy(l => l.IsFrozen)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        if (candidates.Count == 0)
        {
            return null;
        }

        var location = candidates
            .OrderByDescending(l => preferredWarehouseId is > 0 && l.WarehouseId == preferredWarehouseId.Value)
            .ThenByDescending(l => l.Status)
            .ThenBy(l => l.IsFrozen)
            .ThenBy(l => l.Id)
            .First();

        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == location.WarehouseId)
            .Select(w => new { w.Code, w.Name })
            .FirstAsync(ct);

        return new ScanLocationDto
        {
            Id = location.Id,
            Code = location.Code,
            Name = location.Name,
            WarehouseId = location.WarehouseId,
            WarehouseCode = wh?.Code,
            WarehouseName = wh?.Name,
            Zone = location.Zone,
            IsDefault = location.IsDefault,
            IsFrozen = location.IsFrozen,
            Status = location.Status
        };
    }
}
