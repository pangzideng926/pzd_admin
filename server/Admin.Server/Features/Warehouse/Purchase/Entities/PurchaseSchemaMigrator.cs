using SqlSugar;

namespace Admin.Server.Features.Warehouse.Purchase.Entities;

/// <summary>
/// 采购收发 22 张物理表清单及幂等索引迁移器（供 <c>DatabaseInitializer</c> 与测试初始化调用）。
/// </summary>
public static class PurchaseSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsPurOrderHeader),
        typeof(WmsPurOrderLine),
        typeof(WmsPurOrderBarcode),

        typeof(WmsPurDeliveryHeader),
        typeof(WmsPurDeliveryLine),
        typeof(WmsPurDeliveryBarcode),

        typeof(WmsPurReceiveHeader),
        typeof(WmsPurReceiveLine),
        typeof(WmsPurReceiveBarcode),

        typeof(WmsPurIqcHeader),
        typeof(WmsPurIqcLine),
        typeof(WmsPurIqcBarcode),
        typeof(WmsPurIqcItem),

        typeof(WmsPurReceiptHeader),
        typeof(WmsPurReceiptLine),
        typeof(WmsPurReceiptBarcode),

        typeof(WmsPurTempReceiptHeader),
        typeof(WmsPurTempReceiptLine),
        typeof(WmsPurTempReceiptBarcode),

        typeof(WmsPurReturnHeader),
        typeof(WmsPurReturnLine),
        typeof(WmsPurReturnBarcode)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly string[] HeaderTables =
    [
        PurchaseTables.OrderHeader,
        PurchaseTables.DeliveryHeader,
        PurchaseTables.ReceiveHeader,
        PurchaseTables.IqcHeader,
        PurchaseTables.ReceiptHeader,
        PurchaseTables.TempReceiptHeader,
        PurchaseTables.ReturnHeader
    ];

    private static readonly string[] LineTables =
    [
        PurchaseTables.OrderLine,
        PurchaseTables.DeliveryLine,
        PurchaseTables.ReceiveLine,
        PurchaseTables.IqcLine,
        PurchaseTables.ReceiptLine,
        PurchaseTables.TempReceiptLine,
        PurchaseTables.ReturnLine
    ];

    private static readonly string[] BarcodeTables =
    [
        PurchaseTables.OrderBarcode,
        PurchaseTables.DeliveryBarcode,
        PurchaseTables.ReceiveBarcode,
        PurchaseTables.IqcBarcode,
        PurchaseTables.ReceiptBarcode,
        PurchaseTables.TempReceiptBarcode,
        PurchaseTables.ReturnBarcode
    ];

    private static readonly List<IndexSpec> Indexes = BuildIndexes();

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        EnsureIqcPlanColumns(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        EnsureIqcPlanColumns(db);
        EnsureIndexes(db);
    }

    /// <summary>
    /// 兼容存量旧库：幂等为 <c>wms_pur_iqc</c> 补齐检验方案、GB/T 2828.1 AQL 抽样及自动 NC 关联字段。
    /// </summary>
    public static void EnsureIqcPlanColumns(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.IqcHeader, false))
        {
            return;
        }

        var existingCols = db.DbMaintenance.GetColumnInfosByTableName(PurchaseTables.IqcHeader, false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        void EnsureColumn(string colName, string sqliteAlterSql, DbColumnInfo nonSqliteCol)
        {
            if (existingCols.Contains(colName))
            {
                return;
            }

            if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
            {
                db.Ado.ExecuteCommand(sqliteAlterSql);
            }
            else
            {
                db.DbMaintenance.AddColumn(PurchaseTables.IqcHeader, nonSqliteCol);
            }

            existingCols.Add(colName);
        }

        EnsureColumn("inspect_plan_id",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"inspect_plan_id\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "inspect_plan_id", PropertyName = nameof(WmsPurIqcHeader.InspectPlanId), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
        EnsureColumn("inspect_plan_code",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"inspect_plan_code\" VARCHAR(64) NULL",
            new DbColumnInfo { DbColumnName = "inspect_plan_code", PropertyName = nameof(WmsPurIqcHeader.InspectPlanCode), DataType = "varchar", Length = 64, IsNullable = true, PropertyType = typeof(string) });
        EnsureColumn("inspect_plan_version",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"inspect_plan_version\" VARCHAR(32) NULL",
            new DbColumnInfo { DbColumnName = "inspect_plan_version", PropertyName = nameof(WmsPurIqcHeader.InspectPlanVersion), DataType = "varchar", Length = 32, IsNullable = true, PropertyType = typeof(string) });
        EnsureColumn("sampling_mode",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"sampling_mode\" VARCHAR(16) NULL",
            new DbColumnInfo { DbColumnName = "sampling_mode", PropertyName = nameof(WmsPurIqcHeader.SamplingMode), DataType = "varchar", Length = 16, IsNullable = true, PropertyType = typeof(string) });
        EnsureColumn("sample_qty",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"sample_qty\" DECIMAL(18,6) NULL",
            new DbColumnInfo { DbColumnName = "sample_qty", PropertyName = nameof(WmsPurIqcHeader.SampleQty), DataType = "decimal", Length = 18, DecimalDigits = 6, IsNullable = true, PropertyType = typeof(decimal?) });
        EnsureColumn("aql_code_letter",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"aql_code_letter\" VARCHAR(8) NULL",
            new DbColumnInfo { DbColumnName = "aql_code_letter", PropertyName = nameof(WmsPurIqcHeader.AqlCodeLetter), DataType = "varchar", Length = 8, IsNullable = true, PropertyType = typeof(string) });
        EnsureColumn("aql_ac",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"aql_ac\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "aql_ac", PropertyName = nameof(WmsPurIqcHeader.AqlAc), DataType = "int", IsNullable = true, PropertyType = typeof(int?) });
        EnsureColumn("aql_re",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"aql_re\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "aql_re", PropertyName = nameof(WmsPurIqcHeader.AqlRe), DataType = "int", IsNullable = true, PropertyType = typeof(int?) });
        EnsureColumn("aql_severity",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"aql_severity\" VARCHAR(16) NULL",
            new DbColumnInfo { DbColumnName = "aql_severity", PropertyName = nameof(WmsPurIqcHeader.AqlSeverity), DataType = "varchar", Length = 16, IsNullable = true, PropertyType = typeof(string) });
        EnsureColumn("nc_id",
            $"ALTER TABLE \"{PurchaseTables.IqcHeader}\" ADD COLUMN \"nc_id\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "nc_id", PropertyName = nameof(WmsPurIqcHeader.NcId), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
    }

    public static void EnsureIndexes(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var dbType = db.CurrentConnectionConfig.DbType;

        foreach (var spec in Indexes)
        {
            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", spec.Columns.Select(c => $"\"{c}\""));
                var uniquePrefix = spec.IsUnique ? "UNIQUE " : string.Empty;
                db.Ado.ExecuteCommand(
                    $"CREATE {uniquePrefix}INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols}) WHERE \"is_deleted\" = 0");
            }
            else if (!db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: spec.IsUnique);
            }
        }
    }

    private static List<IndexSpec> BuildIndexes()
    {
        var list = new List<IndexSpec>();

        foreach (var h in HeaderTables)
        {
            list.Add(new IndexSpec(h, $"uq_{h}_doc_no", ["tenant_id", "doc_no"], IsUnique: true));
            list.Add(new IndexSpec(h, $"ix_{h}_status_time", ["tenant_id", "doc_status", "created_at"], IsUnique: false));
            list.Add(new IndexSpec(h, $"ix_{h}_partner", ["tenant_id", "partner_id"], IsUnique: false));
        }

        foreach (var l in LineTables)
        {
            list.Add(new IndexSpec(l, $"ix_{l}_header_sort", ["tenant_id", "header_id", "sort"], IsUnique: false));
            list.Add(new IndexSpec(l, $"ix_{l}_source", ["tenant_id", "source_page", "source_line_id"], IsUnique: false));
            list.Add(new IndexSpec(l, $"ix_{l}_material", ["tenant_id", "material_id"], IsUnique: false));
        }

        foreach (var b in BarcodeTables)
        {
            list.Add(new IndexSpec(b, $"ix_{b}_header_sort", ["tenant_id", "header_id", "sort"], IsUnique: false));
            list.Add(new IndexSpec(b, $"ix_{b}_barcode", ["tenant_id", "barcode_id"], IsUnique: false));
        }

        list.Add(new IndexSpec(PurchaseTables.ReceiveLine, "ix_wms_pur_receive_line_iqc", ["tenant_id", "iqc_id", "iqc_line_id"], IsUnique: false));
        list.Add(new IndexSpec(PurchaseTables.IqcLine, "ix_wms_pur_iqc_line_receive", ["tenant_id", "receive_id", "receive_line_id"], IsUnique: false));
        list.Add(new IndexSpec(PurchaseTables.IqcItem, "ix_wms_pur_iqc_item_line", ["tenant_id", "header_id", "line_id"], IsUnique: false));
        list.Add(new IndexSpec(PurchaseTables.ReceiptLine, "ix_wms_pur_receipt_line_pool", ["tenant_id", "receive_line_id", "iqc_line_id"], IsUnique: false));
        list.Add(new IndexSpec(PurchaseTables.TempReceiptLine, "ix_wms_pur_temp_receipt_line_pool", ["tenant_id", "receive_line_id"], IsUnique: false));

        return list;
    }
}
