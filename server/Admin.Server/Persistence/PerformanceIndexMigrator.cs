using SqlSugar;

namespace Admin.Server.Persistence;

/// <summary>
/// 高频业务热点复合索引幂等迁移器（S10 B10-02）：
/// 覆盖库存过账/预留/流水报表、生产谱系与 MES 执行、波次与拣货单核心热路径。
/// 每次创建前先校验目标表与索引列是否存在，保证 100% 幂等且不破坏部分初始化场景。
/// </summary>
public static class PerformanceIndexMigrator
{
    public sealed record IndexSpec(string TableName, string IndexName, string[] Columns);

    /// <summary>
    /// 全部高频复合索引清单（供初始化及集成测试校验使用）。
    /// </summary>
    public static readonly IReadOnlyList<IndexSpec> AllIndexes =
    [
        // 1. 库存过账 / 预留 / 流水与报表
        new("inv_balance", "ix_perf_inv_balance_wh_mat_loc_lot", ["tenant_id", "warehouse_id", "material_id", "location_id", "lot_no"]),
        new("inv_balance", "ix_perf_inv_balance_tenant_del_onhand", ["tenant_id", "is_deleted", "on_hand"]),
        new("inv_ledger", "ix_perf_inv_ledger_wh_mat_time", ["tenant_id", "warehouse_id", "material_id", "occurred_at"]),
        new("inv_ledger", "ix_perf_inv_ledger_source", ["tenant_id", "source_page", "source_id"]),
        new("inv_reservation", "ix_perf_inv_reservation_status_wh_mat_loc", ["tenant_id", "status", "warehouse_id", "material_id", "location_id"]),
        new("inv_reservation", "ix_perf_inv_reservation_source", ["tenant_id", "source_page", "source_id"]),
        new("inv_posting", "ix_perf_inv_posting_source_rev", ["tenant_id", "source_page", "source_id", "is_reversed"]),

        // 2. 生产谱系与 MES 热路径
        new("mes_genealogy", "ix_perf_mes_genealogy_child_lot", ["tenant_id", "is_reversed", "child_lot_no"]),
        new("mes_genealogy", "ix_perf_mes_genealogy_child_bc", ["tenant_id", "is_reversed", "child_barcode_code"]),
        new("mes_genealogy", "ix_perf_mes_genealogy_parent_lot", ["tenant_id", "is_reversed", "parent_lot_no"]),
        new("mes_genealogy", "ix_perf_mes_genealogy_parent_bc", ["tenant_id", "is_reversed", "parent_barcode_code"]),
        new("mes_genealogy", "ix_perf_mes_genealogy_wo", ["tenant_id", "work_order_id"]),
        new("mes_report", "ix_perf_mes_report_wo_op_rev", ["tenant_id", "work_order_id", "wo_operation_id", "is_reversed"]),
        new("mes_wip_balance", "ix_perf_mes_wip_balance_wo_mat", ["tenant_id", "work_order_id", "material_id"]),
        new("qm_stage_inspection", "ix_perf_qm_stage_inspect_source_res", ["tenant_id", "stage", "source_page", "source_id", "result"]),

        // 3. 波次与拣货热路径
        new("wms_wave", "ix_perf_wms_wave_wh_status", ["tenant_id", "warehouse_id", "status"]),
        new("wms_wave_order", "ix_perf_wms_wave_order_wave_src", ["tenant_id", "wave_id", "source_page", "source_id"]),
        new("wms_pick_list", "ix_perf_wms_pick_list_wh_status_wave", ["tenant_id", "warehouse_id", "status", "wave_id"]),
        new("wms_pick_list_line", "ix_perf_wms_pick_line_list_seq", ["tenant_id", "pick_list_id", "pick_seq"])
    ];

    public static void EnsureIndexes(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var dbType = db.CurrentConnectionConfig.DbType;
        var tableColumnsCache = new Dictionary<string, HashSet<string>?>(StringComparer.OrdinalIgnoreCase);

        foreach (var spec in AllIndexes)
        {
            if (!TryGetTableColumns(db, spec.TableName, tableColumnsCache, out var columns)
                || !spec.Columns.All(columns.Contains))
            {
                continue;
            }

            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", spec.Columns.Select(c => $"\"{c}\""));
                db.Ado.ExecuteCommand(
                    $"CREATE INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols})");
            }
            else if (!db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: false);
            }
        }
    }

    private static bool TryGetTableColumns(
        ISqlSugarClient db,
        string tableName,
        Dictionary<string, HashSet<string>?> cache,
        out HashSet<string> columns)
    {
        if (cache.TryGetValue(tableName, out var cached))
        {
            columns = cached ?? [];
            return cached is not null;
        }

        if (!db.DbMaintenance.IsAnyTable(tableName, false))
        {
            cache[tableName] = null;
            columns = [];
            return false;
        }

        var colInfos = db.DbMaintenance.GetColumnInfosByTableName(tableName, false);
        var set = colInfos
            .Select(c => c.DbColumnName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        cache[tableName] = set;
        columns = set;
        return true;
    }
}
