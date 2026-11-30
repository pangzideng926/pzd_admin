using SqlSugar;

namespace Admin.Server.Features.Warehouse.Transfer.Entities;

/// <summary>
/// 调拨移库 6 张物理表清单及幂等索引迁移器。
/// </summary>
public static class TransferSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsMoveHeader),
        typeof(WmsMoveLine),
        typeof(WmsMoveBarcode),

        typeof(WmsTransferHeader),
        typeof(WmsTransferLine),
        typeof(WmsTransferBarcode)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly string[] HeaderTables =
    [
        TransferTables.MoveHeader,
        TransferTables.TransferHeader
    ];

    private static readonly string[] LineTables =
    [
        TransferTables.MoveLine,
        TransferTables.TransferLine
    ];

    private static readonly string[] BarcodeTables =
    [
        TransferTables.MoveBarcode,
        TransferTables.TransferBarcode
    ];

    private static readonly List<IndexSpec> Indexes = BuildIndexes();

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

    private static List<IndexSpec> BuildIndexes()
    {
        var list = new List<IndexSpec>();

        foreach (var h in HeaderTables)
        {
            list.Add(new IndexSpec(h, $"uq_{h}_doc_no", ["tenant_id", "doc_no"], IsUnique: true));
            list.Add(new IndexSpec(h, $"ix_{h}_status_time", ["tenant_id", "doc_status", "created_at"], IsUnique: false));
        }

        foreach (var l in LineTables)
        {
            list.Add(new IndexSpec(l, $"ix_{l}_header_sort", ["tenant_id", "header_id", "sort"], IsUnique: false));
            list.Add(new IndexSpec(l, $"ix_{l}_material", ["tenant_id", "material_id"], IsUnique: false));
        }

        foreach (var b in BarcodeTables)
        {
            list.Add(new IndexSpec(b, $"ix_{b}_header_sort", ["tenant_id", "header_id", "sort"], IsUnique: false));
            list.Add(new IndexSpec(b, $"ix_{b}_barcode", ["tenant_id", "barcode_id"], IsUnique: false));
        }

        list.Add(new IndexSpec(
            TransferTables.TransferHeader,
            "ix_wms_transfer_header_status",
            ["tenant_id", "transfer_status"],
            IsUnique: false));

        list.Add(new IndexSpec(
            TransferTables.TransferHeader,
            "ix_wms_transfer_header_receiver",
            ["tenant_id", "receiver_user_id", "receiver_role_id"],
            IsUnique: false));

        return list;
    }
}
