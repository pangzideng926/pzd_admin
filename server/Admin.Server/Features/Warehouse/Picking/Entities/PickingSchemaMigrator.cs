using SqlSugar;

namespace Admin.Server.Features.Warehouse.Picking.Entities;

/// <summary>
/// 拣货与波次管理 6 张物理表幂等建表与索引迁移器（S1 B1-03 / B1-04）。
/// </summary>
public static class PickingSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsPickList),
        typeof(WmsPickListLine),
        typeof(WmsPickShortage),
        typeof(WmsPackRecord),
        typeof(WmsWave),
        typeof(WmsWaveOrder)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new(PickingTables.PickList, "uq_wms_pick_list_no", ["tenant_id", "pick_no"], true),
        new(PickingTables.PickList, "ix_wms_pick_list_wh_status", ["tenant_id", "warehouse_id", "status", "created_at"], false),
        new(PickingTables.PickList, "ix_wms_pick_list_wave", ["tenant_id", "wave_id"], false),
        new(PickingTables.PickList, "ix_wms_pick_list_source", ["tenant_id", "source_page", "source_id"], false),

        new(PickingTables.PickListLine, "ix_wms_pick_line_header_seq", ["tenant_id", "pick_list_id", "pick_seq"], false),
        new(PickingTables.PickListLine, "ix_wms_pick_line_loc", ["tenant_id", "pick_list_id", "location_code"], false),
        new(PickingTables.PickListLine, "ix_wms_pick_line_res", ["tenant_id", "reservation_id"], false),

        new(PickingTables.PickShortage, "ix_wms_pick_shortage_pick", ["tenant_id", "pick_list_id", "pick_list_line_id"], false),
        new(PickingTables.PickShortage, "ix_wms_pick_shortage_status", ["tenant_id", "status", "reported_at"], false),

        new(PickingTables.PackRecord, "uq_wms_pack_record_no", ["tenant_id", "package_no"], true),
        new(PickingTables.PackRecord, "ix_wms_pack_record_pick", ["tenant_id", "pick_list_id"], false),

        new(PickingTables.Wave, "uq_wms_wave_no", ["tenant_id", "wave_no"], true),
        new(PickingTables.Wave, "ix_wms_wave_wh_status", ["tenant_id", "warehouse_id", "status", "created_at"], false),

        new(PickingTables.WaveOrder, "ix_wms_wave_order_wave", ["tenant_id", "wave_id"], false),
        new(PickingTables.WaveOrder, "ix_wms_wave_order_source", ["tenant_id", "source_page", "source_id", "status"], false)
    ];

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        EnsureIndexes(db);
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
