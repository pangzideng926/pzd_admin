using SqlSugar;

namespace Admin.Server.Features.Inventory.Entities;

/// <summary>
/// 库存中心 10 张物理表清单及幂等索引迁移器（供 <c>DatabaseInitializer</c> 与测试初始化调用）。
/// </summary>
public static class InventorySchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(InvBalance),
        typeof(InvLedger),
        typeof(InvLedgerBarcode),
        typeof(InvInTransit),
        typeof(InvLock),
        typeof(InvPosting),
        typeof(InvFreeze),
        typeof(InvFifoViolation),
        typeof(InvCheckResult),
        typeof(InvReservation)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("inv_balance", "uq_inv_balance_dim", ["tenant_id", "material_id", "warehouse_id", "location_id", "lot_no"], true),
        new("inv_balance", "ix_inv_balance_wh_loc", ["tenant_id", "warehouse_id", "location_id"], false),
        new("inv_balance", "ix_inv_balance_material", ["tenant_id", "material_id"], false),
        new("inv_ledger", "ix_inv_ledger_dim_time", ["tenant_id", "material_id", "warehouse_id", "location_id", "lot_no", "occurred_at"], false),
        new("inv_ledger", "ix_inv_ledger_source", ["tenant_id", "source_page", "source_id"], false),
        new("inv_ledger", "ix_inv_ledger_posting", ["tenant_id", "posting_id"], false),
        new("inv_ledger", "ix_inv_ledger_reversal", ["tenant_id", "reversal_of_id"], false),
        new("inv_ledger_barcode", "ix_inv_ledger_barcode_ledger", ["tenant_id", "ledger_id"], false),
        new("inv_ledger_barcode", "ix_inv_ledger_barcode_barcode", ["tenant_id", "barcode_id"], false),
        new("inv_in_transit", "ix_inv_in_transit_source", ["tenant_id", "source_page", "source_id", "source_line_id"], false),
        new("inv_in_transit", "ix_inv_in_transit_status", ["tenant_id", "to_warehouse_id", "status"], false),
        new("inv_lock", "ix_inv_lock_dim_status", ["tenant_id", "material_id", "warehouse_id", "location_id", "lot_no", "status"], false),
        new("inv_lock", "ix_inv_lock_source", ["tenant_id", "source_page", "source_id"], false),
        new("inv_posting", "uq_inv_posting_idempotency", ["tenant_id", "idempotency_key"], true),
        new("inv_posting", "ix_inv_posting_source", ["tenant_id", "source_page", "source_id"], false),
        new("inv_freeze", "ix_inv_freeze_stocktake", ["tenant_id", "stocktake_id", "status"], false),
        new("inv_freeze", "ix_inv_freeze_wh_loc", ["tenant_id", "warehouse_id", "location_id", "status"], false),
        new("inv_fifo_violation", "ix_inv_fifo_violation_doc", ["tenant_id", "doc_page", "doc_id"], false),
        new("inv_fifo_violation", "ix_inv_fifo_violation_mat", ["tenant_id", "material_id", "occurred_at"], false),
        new("inv_check_result", "ix_inv_check_result_run", ["tenant_id", "run_id", "rule_code", "status"], false),
        new("inv_check_result", "ix_inv_check_result_date", ["tenant_id", "check_date", "status"], false),
        new("inv_reservation", "ix_inv_reservation_dim_status", ["tenant_id", "material_id", "warehouse_id", "location_id", "lot_no", "status"], false),
        new("inv_reservation", "ix_inv_reservation_source", ["tenant_id", "source_page", "source_id", "source_line_id"], false),
        new("inv_reservation", "ix_inv_reservation_status_expires", ["tenant_id", "status", "expires_at"], false)
    ];

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        MigrateLegacyBalanceExpireDate(db);
        MigrateLegacyBalanceReserved(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        MigrateLegacyCheckResultDirection(db);
        EnsureIndexes(db);
    }

    /// <summary>
    /// 幂等迁移：为存量 <c>inv_balance</c> 表补齐 <c>reserved</c> 列并回填 NULL 为 0，兼容旧版 SQLite/PostgreSQL 数据库升级。
    /// </summary>
    private static void MigrateLegacyBalanceReserved(ISqlSugarClient db)
    {
        if (!db.DbMaintenance.IsAnyTable("inv_balance", false))
        {
            return;
        }

        if (!db.DbMaintenance.IsAnyColumn("inv_balance", "reserved", false))
        {
            var dbType = db.CurrentConnectionConfig.DbType;
            if (dbType == DbType.Sqlite)
            {
                db.Ado.ExecuteCommand("ALTER TABLE \"inv_balance\" ADD COLUMN \"reserved\" DECIMAL(18,6) NOT NULL DEFAULT 0");
            }
            else if (dbType == DbType.PostgreSQL)
            {
                db.Ado.ExecuteCommand("ALTER TABLE \"inv_balance\" ADD COLUMN IF NOT EXISTS \"reserved\" NUMERIC(18,6) NOT NULL DEFAULT 0");
            }
        }

        db.Ado.ExecuteCommand("UPDATE \"inv_balance\" SET \"reserved\" = 0 WHERE \"reserved\" IS NULL");
    }

    /// <summary>
    /// 幂等迁移：为存量 <c>inv_balance</c> 表补齐可空 <c>expire_date</c> 列，兼容旧版 SQLite/PostgreSQL 数据库升级。
    /// </summary>
    private static void MigrateLegacyBalanceExpireDate(ISqlSugarClient db)
    {
        if (!db.DbMaintenance.IsAnyTable("inv_balance", false)
            || db.DbMaintenance.IsAnyColumn("inv_balance", "expire_date", false))
        {
            return;
        }

        var dbType = db.CurrentConnectionConfig.DbType;
        if (dbType == DbType.Sqlite)
        {
            db.Ado.ExecuteCommand("ALTER TABLE \"inv_balance\" ADD COLUMN \"expire_date\" TEXT NULL");
        }
        else if (dbType == DbType.PostgreSQL)
        {
            db.Ado.ExecuteCommand("ALTER TABLE \"inv_balance\" ADD COLUMN IF NOT EXISTS \"expire_date\" TIMESTAMP NULL");
        }
    }

    /// <summary>
    /// 幂等迁移：<c>inv_check_result.direction</c> 改名为 <c>diff_type</c>（2026-12）。
    /// CodeFirst 已确保 <c>diff_type</c> 列存在；旧库若仍带 <c>direction</c> 列，
    /// 把遗留数据拷贝进新列，旧列保留但不再读写，迁移可重复执行。
    /// </summary>
    private static void MigrateLegacyCheckResultDirection(ISqlSugarClient db)
    {
        if (!db.DbMaintenance.IsAnyTable("inv_check_result", false)
            || !db.DbMaintenance.IsAnyColumn("inv_check_result", "direction", false))
        {
            return;
        }

        db.Ado.ExecuteCommand(
            "UPDATE inv_check_result SET diff_type = direction WHERE diff_type IS NULL AND direction IS NOT NULL");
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
}
