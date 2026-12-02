using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Opening.Entities;

[SugarTable(OpeningTables.OpeningHeader)]
public class WmsOpeningHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "opening_date", IsNullable = true)]
    public DateTime? OpeningDate { get; set; }

    [SugarColumn(ColumnName = "opening_batch", Length = 64, IsNullable = true)]
    public string? OpeningBatch { get; set; }
}

[SugarTable(OpeningTables.OpeningLine)]
public class WmsOpeningLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "produce_date", IsNullable = true)]
    public DateTime? ProduceDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }
}

[SugarTable(OpeningTables.OpeningBarcode)]
public class WmsOpeningBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
