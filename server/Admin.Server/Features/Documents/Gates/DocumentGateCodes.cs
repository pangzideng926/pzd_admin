using System.Globalization;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Documents.Gates;

/// <summary>
/// 单据内核内置门禁编码常量。
/// </summary>
public static class DocumentGateCodes
{
    public const string LinesNotEmpty = "gate.lines_not_empty";
    public const string MaterialEnabled = "gate.material_enabled";
    public const string LotRequired = "gate.lot_required";
    public const string LocationBelongsToWarehouse = "gate.location_belongs_to_warehouse";
    public const string SameWarehouseOnly = "gate.same_warehouse_only";
    public const string DiffWarehouseRequired = "gate.diff_warehouse_required";
    public const string BarcodeMatchesLine = "gate.barcode_matches_line";
    public const string StockAvailableWarnOnAudit = "gate.stock_available_warn_on_audit";
    public const string UomPrecision = "gate.uom_precision";
    public const string NoSourcePermission = "gate.no_source_permission";
}

internal static class DocumentGateHelper
{
    public static async Task<Dictionary<long, MdMaterial>> LoadMaterialsByLinesAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        DocumentLine? extraLine,
        CancellationToken ct)
    {
        var ids = doc.Lines
            .Select(l => l.MaterialId)
            .Concat(extraLine is not null ? [extraLine.MaterialId] : [])
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
        {
            return [];
        }

        var list = await db.Queryable<MdMaterial>()
            .Where(m => ids.Contains(m.Id))
            .ToListAsync(ct);

        return list.ToDictionary(m => m.Id);
    }

    public static string FormatQty(decimal value)
        => value.ToString("0.######", CultureInfo.InvariantCulture);
}
