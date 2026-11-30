using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using SqlSugar;

namespace Admin.Server.Features.Documents.Core;

/// <summary>
/// 基于 <see cref="DocTables"/> 与 SqlSugar 的泛化单据读写仓储：
/// 统一支持单头、明细、条码明细及扩展列持久化、乐观并发锁与 <see cref="IDbLockManager"/> 行锁。
/// </summary>
public sealed partial class DocumentRepository(
    ISqlSugarClient db,
    IDbLockManager dbLockManager)
{
    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeIdentifierRegex();

    private static readonly HashSet<string> StandardHeaderColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "doc_no", "doc_type", "doc_status", "progress", "no_source", "version", "partner_id",
        "warehouse_id", "to_warehouse_id", "confirmed_by", "confirmed_at", "audited_by", "audited_at",
        "closed_by", "closed_at", "posting_id", "reversed_posting_id", "auto_audit", "source_doc_no", "remark"
    };

    private static readonly HashSet<string> StandardLineColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "header_id", "sort", "version", "progress", "material_id", "uom_id", "qty", "executed_qty",
        "received_qty", "qualified_qty", "unqualified_qty", "returned_qty", "warehouse_id", "location_id",
        "to_warehouse_id", "to_location_id", "lot_no", "source_page", "source_id", "source_line_id",
        "in_transit_id", "posting_id", "remark"
    };

    private static readonly HashSet<string> StandardBarcodeColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
        "header_id", "line_id", "sort", "version", "progress", "barcode_id", "barcode_code",
        "container_id", "container_code", "material_id", "lot_no", "qty", "warehouse_id", "location_id",
        "result_barcode_id", "result_barcode_code", "action", "is_reversed", "remark"
    };

    public async Task LockHeaderAsync(DocTypeDefinition def, long headerId, CancellationToken ct = default)
    {
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        await dbLockManager.LockRowsAsync(db, headerTable, [headerId], ct);
    }

    public async Task<bool> ExistsDocNoAsync(
        DocTypeDefinition def,
        long tenantId,
        string docNo,
        CancellationToken ct = default)
    {
        var headerTable = QuoteIdent(ValidateTableName(def.Tables.HeaderTable));
        var count = await db.Ado.GetIntAsync(
            $"SELECT COUNT(1) FROM {headerTable} WHERE \"tenant_id\" = @tenantId AND \"doc_no\" = @docNo AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@docNo", docNo)
            });
        return count > 0;
    }

    public async Task<DocumentAggregate?> GetByIdAsync(
        DocTypeDefinition def,
        long id,
        long tenantId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        var lineTable = ValidateTableName(def.Tables.LineTable);

        var hdrDt = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {QuoteIdent(headerTable)} WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 LIMIT 1",
            new[]
            {
                new SugarParameter("@id", id),
                new SugarParameter("@tenantId", tenantId)
            });

        if (hdrDt.Rows.Count == 0)
        {
            return null;
        }

        var doc = MapHeader(hdrDt.Rows[0]);

        var lineDt = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {QuoteIdent(lineTable)} WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 ORDER BY \"sort\" ASC, \"id\" ASC",
            new[]
            {
                new SugarParameter("@headerId", id),
                new SugarParameter("@tenantId", tenantId)
            });

        foreach (DataRow row in lineDt.Rows)
        {
            doc.Lines.Add(MapLine(row));
        }

        if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable))
        {
            var bcTable = ValidateTableName(def.Tables.BarcodeTable);
            if (db.DbMaintenance.IsAnyTable(bcTable, false))
            {
                var bcDt = await db.Ado.GetDataTableAsync(
                    $"SELECT * FROM {QuoteIdent(bcTable)} WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 ORDER BY \"sort\" ASC, \"id\" ASC",
                    new[]
                    {
                        new SugarParameter("@headerId", id),
                        new SugarParameter("@tenantId", tenantId)
                    });

                foreach (DataRow row in bcDt.Rows)
                {
                    doc.Barcodes.Add(MapBarcode(row));
                }
            }
        }

        return doc;
    }

    public async Task InsertAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        CancellationToken ct = default)
    {
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        var lineTable = ValidateTableName(def.Tables.LineTable);

        doc.TenantId = tenantId;
        doc.OrgId = orgId;
        doc.CreatedBy = userId;
        doc.CreatedAt = now;
        doc.UpdatedBy = userId;
        doc.UpdatedAt = now;
        doc.Version = doc.Version <= 0 ? 1 : doc.Version;

        await InsertRowAsync(headerTable, BuildHeaderColumnMap(doc, tenantId, orgId, userId, now, isInsert: true), ct);

        foreach (var line in doc.Lines)
        {
            await InsertRowAsync(lineTable, BuildLineColumnMap(line, doc.Id, tenantId, orgId, userId, now, isInsert: true), ct);
        }

        if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable) && doc.Barcodes.Count > 0)
        {
            var bcTable = ValidateTableName(def.Tables.BarcodeTable);
            if (db.DbMaintenance.IsAnyTable(bcTable, false))
            {
                foreach (var bc in doc.Barcodes)
                {
                    await InsertRowAsync(bcTable, BuildBarcodeColumnMap(bc, doc.Id, tenantId, orgId, userId, now, isInsert: true), ct);
                }
            }
        }
    }

    public async Task UpdateAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        int expectedVersion,
        long tenantId,
        long userId,
        DateTime now,
        CancellationToken ct = default)
    {
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        var lineTable = ValidateTableName(def.Tables.LineTable);

        doc.UpdatedBy = userId;
        doc.UpdatedAt = now;

        var headerMap = BuildHeaderColumnMap(doc, tenantId, doc.OrgId, userId, now, isInsert: false);
        await UpdateHeaderWithOptimisticLockAsync(headerTable, doc.Id, tenantId, expectedVersion, headerMap, ct);
        doc.Version = expectedVersion + 1;

        await SyncChildRowsAsync(
            lineTable,
            doc.Id,
            tenantId,
            userId,
            now,
            doc.Lines.Select(l => (l.Id, BuildLineColumnMap(l, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: false), BuildLineColumnMap(l, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: true))).ToList(),
            ct);

        if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable))
        {
            var bcTable = ValidateTableName(def.Tables.BarcodeTable);
            if (db.DbMaintenance.IsAnyTable(bcTable, false))
            {
                await SyncChildRowsAsync(
                    bcTable,
                    doc.Id,
                    tenantId,
                    userId,
                    now,
                    doc.Barcodes.Select(b => (b.Id, BuildBarcodeColumnMap(b, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: false), BuildBarcodeColumnMap(b, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: true))).ToList(),
                    ct);
            }
        }
    }

    public async Task UpdateExecutionStateAsync(
        DocTypeDefinition def,
        DocumentAggregate doc,
        int expectedVersion,
        long tenantId,
        long userId,
        DateTime now,
        CancellationToken ct = default)
    {
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        var lineTable = ValidateTableName(def.Tables.LineTable);

        doc.UpdatedBy = userId;
        doc.UpdatedAt = now;

        var headerMap = BuildHeaderColumnMap(doc, tenantId, doc.OrgId, userId, now, isInsert: false);
        await UpdateHeaderWithOptimisticLockAsync(headerTable, doc.Id, tenantId, expectedVersion, headerMap, ct);
        doc.Version = expectedVersion + 1;

        var lineCols = GetTableColumnMap(lineTable);
        foreach (var line in doc.Lines)
        {
            line.Version += 1;
            var map = BuildLineColumnMap(line, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: false);
            await UpdateChildRowByIdAsync(lineTable, lineCols, line.Id, doc.Id, tenantId, map, ct);
        }

        if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable) && doc.Barcodes.Count > 0)
        {
            var bcTable = ValidateTableName(def.Tables.BarcodeTable);
            if (db.DbMaintenance.IsAnyTable(bcTable, false))
            {
                var bcCols = GetTableColumnMap(bcTable);
                foreach (var bc in doc.Barcodes)
                {
                    bc.Version += 1;
                    var map = BuildBarcodeColumnMap(bc, doc.Id, tenantId, doc.OrgId, userId, now, isInsert: false);
                    await UpdateChildRowByIdAsync(bcTable, bcCols, bc.Id, doc.Id, tenantId, map, ct);
                }
            }
        }
    }

    public async Task SoftDeleteAsync(
        DocTypeDefinition def,
        long id,
        long tenantId,
        long userId,
        DateTime now,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var headerTable = ValidateTableName(def.Tables.HeaderTable);
        var lineTable = ValidateTableName(def.Tables.LineTable);

        if (!string.IsNullOrWhiteSpace(def.Tables.BarcodeTable))
        {
            var bcTable = ValidateTableName(def.Tables.BarcodeTable);
            if (db.DbMaintenance.IsAnyTable(bcTable, false))
            {
                await db.Ado.ExecuteCommandAsync(
                    $"UPDATE {QuoteIdent(bcTable)} SET \"is_deleted\" = 1, \"updated_by\" = @userId, \"updated_at\" = @now WHERE \"header_id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                    new[]
                    {
                        new SugarParameter("@userId", userId),
                        new SugarParameter("@now", now),
                        new SugarParameter("@id", id),
                        new SugarParameter("@tenantId", tenantId)
                    });
            }
        }

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {QuoteIdent(lineTable)} SET \"is_deleted\" = 1, \"updated_by\" = @userId, \"updated_at\" = @now WHERE \"header_id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@userId", userId),
                new SugarParameter("@now", now),
                new SugarParameter("@id", id),
                new SugarParameter("@tenantId", tenantId)
            });

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {QuoteIdent(headerTable)} SET \"is_deleted\" = 1, \"updated_by\" = @userId, \"updated_at\" = @now WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@userId", userId),
                new SugarParameter("@now", now),
                new SugarParameter("@id", id),
                new SugarParameter("@tenantId", tenantId)
            });
    }

    private async Task SyncChildRowsAsync(
        string tableName,
        long headerId,
        long tenantId,
        long userId,
        DateTime now,
        List<(long Id, Dictionary<string, object?> UpdateMap, Dictionary<string, object?> InsertMap)> rows,
        CancellationToken ct)
    {
        var existingDt = await db.Ado.GetDataTableAsync(
            $"SELECT \"id\" FROM {QuoteIdent(tableName)} WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[]
            {
                new SugarParameter("@headerId", headerId),
                new SugarParameter("@tenantId", tenantId)
            });

        var existingIds = new HashSet<long>();
        foreach (DataRow row in existingDt.Rows)
        {
            existingIds.Add(Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
        }

        var incomingIds = rows.Select(r => r.Id).ToHashSet();
        var toDelete = existingIds.Where(id => !incomingIds.Contains(id)).ToList();
        if (toDelete.Count > 0)
        {
            var pars = new List<SugarParameter>
            {
                new("@userId", userId),
                new("@now", now),
                new("@headerId", headerId),
                new("@tenantId", tenantId)
            };
            var names = new List<string>(toDelete.Count);
            for (var i = 0; i < toDelete.Count; i++)
            {
                var p = $"@del_{i}";
                names.Add(p);
                pars.Add(new SugarParameter(p, toDelete[i]));
            }

            await db.Ado.ExecuteCommandAsync(
                $"UPDATE {QuoteIdent(tableName)} SET \"is_deleted\" = 1, \"updated_by\" = @userId, \"updated_at\" = @now WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"id\" IN ({string.Join(", ", names)})",
                pars.ToArray());
        }

        var tableCols = GetTableColumnMap(tableName);
        foreach (var (rowId, updateMap, insertMap) in rows)
        {
            if (existingIds.Contains(rowId))
            {
                await UpdateChildRowByIdAsync(tableName, tableCols, rowId, headerId, tenantId, updateMap, ct);
            }
            else
            {
                await InsertRowAsync(tableName, insertMap, ct);
            }
        }
    }

    private async Task InsertRowAsync(
        string tableName,
        Dictionary<string, object?> values,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tableCols = GetTableColumnMap(tableName);
        var cols = new List<string>();
        var parNames = new List<string>();
        var pars = new List<SugarParameter>();

        var idx = 0;
        foreach (var col in tableCols.Values)
        {
            if (!values.TryGetValue(col.DbColumnName, out var val))
            {
                if (col.IsNullable)
                {
                    continue;
                }
                val = GetColumnFallbackDefault(col);
            }

            cols.Add(QuoteIdent(col.DbColumnName));
            var pName = $"@p_{idx++}";
            parNames.Add(pName);
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var sql = $"INSERT INTO {QuoteIdent(tableName)} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", parNames)})";
        await db.Ado.ExecuteCommandAsync(sql, pars.ToArray());
    }

    private async Task UpdateHeaderWithOptimisticLockAsync(
        string headerTable,
        long id,
        long tenantId,
        int expectedVersion,
        Dictionary<string, object?> values,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tableCols = GetTableColumnMap(headerTable);
        var setClauses = new List<string> { "\"version\" = \"version\" + 1" };
        var pars = new List<SugarParameter>
        {
            new("@id", id),
            new("@tenantId", tenantId),
            new("@expectedVersion", expectedVersion)
        };

        var idx = 0;
        foreach (var (colName, val) in values)
        {
            if (!tableCols.ContainsKey(colName)
                || string.Equals(colName, "id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "tenant_id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "created_by", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "created_at", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "is_deleted", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "version", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var pName = $"@u_{idx++}";
            setClauses.Add($"{QuoteIdent(colName)} = {pName}");
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var sql =
            $"UPDATE {QuoteIdent(headerTable)} SET {string.Join(", ", setClauses)} " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"version\" = @expectedVersion";

        var affected = await db.Ado.ExecuteCommandAsync(sql, pars.ToArray());
        if (affected == 0)
        {
            throw new BizException("单据已被他人修改，请刷新后重试", 409, 409);
        }
    }

    private async Task UpdateChildRowByIdAsync(
        string tableName,
        IReadOnlyDictionary<string, DbColumnInfo> tableCols,
        long rowId,
        long headerId,
        long tenantId,
        Dictionary<string, object?> values,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var setClauses = new List<string>();
        var pars = new List<SugarParameter>
        {
            new("@id", rowId),
            new("@headerId", headerId),
            new("@tenantId", tenantId)
        };

        var idx = 0;
        foreach (var (colName, val) in values)
        {
            if (!tableCols.ContainsKey(colName)
                || string.Equals(colName, "id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "tenant_id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "header_id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "created_by", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "created_at", StringComparison.OrdinalIgnoreCase)
                || string.Equals(colName, "is_deleted", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var pName = $"@c_{idx++}";
            setClauses.Add($"{QuoteIdent(colName)} = {pName}");
            pars.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        if (setClauses.Count == 0)
        {
            return;
        }

        var sql =
            $"UPDATE {QuoteIdent(tableName)} SET {string.Join(", ", setClauses)} " +
            "WHERE \"id\" = @id AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";

        await db.Ado.ExecuteCommandAsync(sql, pars.ToArray());
    }

    private Dictionary<string, DbColumnInfo> GetTableColumnMap(string tableName)
        => db.DbMaintenance.GetColumnInfosByTableName(tableName, false)
            .ToDictionary(c => c.DbColumnName, c => c, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, object?> BuildHeaderColumnMap(
        DocumentAggregate doc,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        bool isInsert)
    {
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in doc.ExtraFields)
        {
            if (!string.IsNullOrWhiteSpace(k))
            {
                map[k.Trim()] = v;
            }
        }

        if (isInsert)
        {
            map["id"] = doc.Id;
            map["tenant_id"] = tenantId;
            map["org_id"] = orgId;
            map["created_by"] = userId;
            map["created_at"] = now;
            map["is_deleted"] = false;
            map["version"] = doc.Version <= 0 ? 1 : doc.Version;
        }

        map["updated_by"] = userId;
        map["updated_at"] = now;
        map["doc_no"] = doc.DocNo;
        map["doc_type"] = doc.DocType;
        map["doc_status"] = doc.DocStatus;
        map["progress"] = doc.Progress;
        map["no_source"] = doc.NoSource;
        map["partner_id"] = doc.PartnerId;
        map["warehouse_id"] = doc.WarehouseId;
        map["to_warehouse_id"] = doc.ToWarehouseId;
        map["confirmed_by"] = doc.ConfirmedBy;
        map["confirmed_at"] = doc.ConfirmedAt;
        map["audited_by"] = doc.AuditedBy;
        map["audited_at"] = doc.AuditedAt;
        map["closed_by"] = doc.ClosedBy;
        map["closed_at"] = doc.ClosedAt;
        map["posting_id"] = doc.PostingId;
        map["reversed_posting_id"] = doc.ReversedPostingId;
        map["auto_audit"] = doc.AutoAudit;
        map["source_doc_no"] = doc.SourceDocNo;
        map["remark"] = doc.Remark;
        return map;
    }

    private static Dictionary<string, object?> BuildLineColumnMap(
        DocumentLine line,
        long headerId,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        bool isInsert)
    {
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in line.ExtraFields)
        {
            if (!string.IsNullOrWhiteSpace(k))
            {
                map[k.Trim()] = v;
            }
        }

        if (isInsert)
        {
            map["id"] = line.Id;
            map["tenant_id"] = tenantId;
            map["org_id"] = orgId;
            map["created_by"] = userId;
            map["created_at"] = now;
            map["is_deleted"] = false;
            map["header_id"] = headerId;
        }

        map["updated_by"] = userId;
        map["updated_at"] = now;
        map["sort"] = line.Sort;
        map["version"] = line.Version <= 0 ? 1 : line.Version;
        map["progress"] = line.Progress;
        map["material_id"] = line.MaterialId;
        map["uom_id"] = line.UomId;
        map["qty"] = line.Qty;
        map["executed_qty"] = line.ExecutedQty;
        map["received_qty"] = line.ReceivedQty;
        map["qualified_qty"] = line.QualifiedQty;
        map["unqualified_qty"] = line.UnqualifiedQty;
        map["returned_qty"] = line.ReturnedQty;
        map["warehouse_id"] = line.WarehouseId;
        map["location_id"] = line.LocationId;
        map["to_warehouse_id"] = line.ToWarehouseId;
        map["to_location_id"] = line.ToLocationId;
        map["lot_no"] = line.LotNo;
        map["source_page"] = line.SourcePage;
        map["source_id"] = line.SourceId;
        map["source_line_id"] = line.SourceLineId;
        map["in_transit_id"] = line.InTransitId;
        map["posting_id"] = line.PostingId;
        map["remark"] = line.Remark;
        return map;
    }

    private static Dictionary<string, object?> BuildBarcodeColumnMap(
        DocumentBarcodeRecord bc,
        long headerId,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        bool isInsert)
    {
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in bc.ExtraFields)
        {
            if (!string.IsNullOrWhiteSpace(k))
            {
                map[k.Trim()] = v;
            }
        }

        if (isInsert)
        {
            map["id"] = bc.Id;
            map["tenant_id"] = tenantId;
            map["org_id"] = orgId;
            map["created_by"] = userId;
            map["created_at"] = now;
            map["is_deleted"] = false;
            map["header_id"] = headerId;
        }

        map["updated_by"] = userId;
        map["updated_at"] = now;
        map["line_id"] = bc.LineId;
        map["sort"] = bc.Sort;
        map["version"] = bc.Version <= 0 ? 1 : bc.Version;
        map["progress"] = bc.Progress;
        map["barcode_id"] = bc.BarcodeId;
        map["barcode_code"] = bc.BarcodeCode;
        map["container_id"] = bc.ContainerId;
        map["container_code"] = bc.ContainerCode;
        map["material_id"] = bc.MaterialId;
        map["lot_no"] = bc.LotNo;
        map["qty"] = bc.Qty;
        map["warehouse_id"] = bc.WarehouseId;
        map["location_id"] = bc.LocationId;
        map["result_barcode_id"] = bc.ResultBarcodeId;
        map["result_barcode_code"] = bc.ResultBarcodeCode;
        map["action"] = bc.Action;
        map["is_reversed"] = bc.IsReversed;
        map["remark"] = bc.Remark;
        return map;
    }

    private static DocumentAggregate MapHeader(DataRow row)
    {
        var doc = new DocumentAggregate
        {
            Id = ReadLong(row, "id"),
            TenantId = ReadLong(row, "tenant_id"),
            OrgId = ReadLong(row, "org_id"),
            CreatedBy = ReadLong(row, "created_by"),
            CreatedAt = ReadDateTime(row, "created_at"),
            UpdatedBy = ReadLong(row, "updated_by"),
            UpdatedAt = ReadDateTime(row, "updated_at"),
            DocNo = ReadString(row, "doc_no") ?? string.Empty,
            DocType = ReadString(row, "doc_type") ?? string.Empty,
            DocStatus = ReadInt(row, "doc_status"),
            Progress = ReadInt(row, "progress"),
            NoSource = ReadBool(row, "no_source"),
            Version = ReadInt(row, "version", 1),
            PartnerId = ReadNullableLong(row, "partner_id"),
            WarehouseId = ReadNullableLong(row, "warehouse_id"),
            ToWarehouseId = ReadNullableLong(row, "to_warehouse_id"),
            ConfirmedBy = ReadNullableLong(row, "confirmed_by"),
            ConfirmedAt = ReadNullableDateTime(row, "confirmed_at"),
            AuditedBy = ReadNullableLong(row, "audited_by"),
            AuditedAt = ReadNullableDateTime(row, "audited_at"),
            ClosedBy = ReadNullableLong(row, "closed_by"),
            ClosedAt = ReadNullableDateTime(row, "closed_at"),
            PostingId = ReadNullableLong(row, "posting_id"),
            ReversedPostingId = ReadNullableLong(row, "reversed_posting_id"),
            AutoAudit = ReadBool(row, "auto_audit"),
            SourceDocNo = ReadString(row, "source_doc_no"),
            Remark = ReadString(row, "remark")
        };

        foreach (DataColumn col in row.Table.Columns)
        {
            if (!StandardHeaderColumns.Contains(col.ColumnName))
            {
                var val = row[col];
                doc.ExtraFields[col.ColumnName] = val is DBNull ? null : val;
            }
        }

        return doc;
    }

    private static DocumentLine MapLine(DataRow row)
    {
        var line = new DocumentLine
        {
            Id = ReadLong(row, "id"),
            HeaderId = ReadLong(row, "header_id"),
            Sort = ReadInt(row, "sort"),
            Version = ReadInt(row, "version", 1),
            Progress = ReadInt(row, "progress"),
            MaterialId = ReadLong(row, "material_id"),
            UomId = ReadNullableLong(row, "uom_id"),
            Qty = ReadDecimal(row, "qty"),
            ExecutedQty = ReadDecimal(row, "executed_qty"),
            ReceivedQty = ReadDecimal(row, "received_qty"),
            QualifiedQty = ReadDecimal(row, "qualified_qty"),
            UnqualifiedQty = ReadDecimal(row, "unqualified_qty"),
            ReturnedQty = ReadDecimal(row, "returned_qty"),
            WarehouseId = ReadNullableLong(row, "warehouse_id"),
            LocationId = ReadNullableLong(row, "location_id"),
            ToWarehouseId = ReadNullableLong(row, "to_warehouse_id"),
            ToLocationId = ReadNullableLong(row, "to_location_id"),
            LotNo = ReadString(row, "lot_no"),
            SourcePage = ReadString(row, "source_page"),
            SourceId = ReadNullableLong(row, "source_id"),
            SourceLineId = ReadNullableLong(row, "source_line_id"),
            InTransitId = ReadNullableLong(row, "in_transit_id"),
            PostingId = ReadNullableLong(row, "posting_id"),
            Remark = ReadString(row, "remark")
        };

        foreach (DataColumn col in row.Table.Columns)
        {
            if (!StandardLineColumns.Contains(col.ColumnName))
            {
                var val = row[col];
                line.ExtraFields[col.ColumnName] = val is DBNull ? null : val;
            }
        }

        return line;
    }

    private static DocumentBarcodeRecord MapBarcode(DataRow row)
    {
        var bc = new DocumentBarcodeRecord
        {
            Id = ReadLong(row, "id"),
            HeaderId = ReadLong(row, "header_id"),
            LineId = ReadNullableLong(row, "line_id"),
            Sort = ReadInt(row, "sort"),
            Version = ReadInt(row, "version", 1),
            Progress = ReadInt(row, "progress"),
            BarcodeId = ReadNullableLong(row, "barcode_id"),
            BarcodeCode = ReadString(row, "barcode_code") ?? string.Empty,
            ContainerId = ReadNullableLong(row, "container_id"),
            ContainerCode = ReadString(row, "container_code"),
            MaterialId = ReadNullableLong(row, "material_id"),
            LotNo = ReadString(row, "lot_no"),
            Qty = ReadDecimal(row, "qty"),
            WarehouseId = ReadNullableLong(row, "warehouse_id"),
            LocationId = ReadNullableLong(row, "location_id"),
            ResultBarcodeId = ReadNullableLong(row, "result_barcode_id"),
            ResultBarcodeCode = ReadString(row, "result_barcode_code"),
            Action = ReadString(row, "action"),
            IsReversed = ReadBool(row, "is_reversed"),
            Remark = ReadString(row, "remark")
        };

        foreach (DataColumn col in row.Table.Columns)
        {
            if (!StandardBarcodeColumns.Contains(col.ColumnName))
            {
                var val = row[col];
                bc.ExtraFields[col.ColumnName] = val is DBNull ? null : val;
            }
        }

        return bc;
    }

    private static object GetColumnFallbackDefault(DbColumnInfo col)
    {
        var dt = col.DataType?.ToLowerInvariant() ?? string.Empty;
        if (dt.Contains("int") || dt.Contains("bit") || dt.Contains("bool"))
        {
            return 0;
        }
        if (dt.Contains("dec") || dt.Contains("num") || dt.Contains("real") || dt.Contains("float") || dt.Contains("double"))
        {
            return 0m;
        }
        if (dt.Contains("date") || dt.Contains("time"))
        {
            return DateTime.UtcNow;
        }
        return string.Empty;
    }

    private static long ReadLong(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToInt64(row[col], CultureInfo.InvariantCulture)
            : 0L;

    private static long? ReadNullableLong(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToInt64(row[col], CultureInfo.InvariantCulture)
            : null;

    private static int ReadInt(DataRow row, string col, int fallback = 0)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToInt32(row[col], CultureInfo.InvariantCulture)
            : fallback;

    private static decimal ReadDecimal(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToDecimal(row[col], CultureInfo.InvariantCulture)
            : 0m;

    private static bool ReadBool(DataRow row, string col)
    {
        if (!row.Table.Columns.Contains(col) || row[col] is null or DBNull)
        {
            return false;
        }

        return row[col] switch
        {
            bool b => b,
            string s => s == "1" || bool.TryParse(s, out var pb) && pb,
            _ => Convert.ToInt64(row[col], CultureInfo.InvariantCulture) != 0
        };
    }

    private static string? ReadString(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToString(row[col], CultureInfo.InvariantCulture)
            : null;

    private static DateTime ReadDateTime(DataRow row, string col)
        => ReadNullableDateTime(row, col) ?? DateTime.MinValue;

    private static DateTime? ReadNullableDateTime(DataRow row, string col)
        => row.Table.Columns.Contains(col) && row[col] is not null and not DBNull
            ? Convert.ToDateTime(row[col], CultureInfo.InvariantCulture)
            : null;

    private static string ValidateTableName(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName) || !SafeIdentifierRegex().IsMatch(tableName.Trim()))
        {
            throw new ArgumentException($"非法的数据库表名: '{tableName}'", nameof(tableName));
        }

        return tableName.Trim();
    }

    private static string QuoteIdent(string ident) => $"\"{ident}\"";
}
