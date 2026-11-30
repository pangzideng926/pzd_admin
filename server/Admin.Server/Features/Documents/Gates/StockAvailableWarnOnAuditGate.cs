using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;

namespace Admin.Server.Features.Documents.Gates;

/// <summary>
/// 门禁：出库类单据审核阶段只计算当前可用库存并输出 <c>当前可用 N</c> 警告提示，绝不拦截审核（<c>gate.stock_available_warn_on_audit</c>）。
/// </summary>
public sealed class StockAvailableWarnOnAuditGate : IDocumentGate
{
    public string Code => DocumentGateCodes.StockAvailableWarnOnAudit;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.Lines.Count == 0)
        {
            return;
        }

        var matMap = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, doc, null, ct);
        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        if (matIds.Count == 0)
        {
            return;
        }

        var balances = context.Db.DbMaintenance.IsAnyTable("inv_balance", false)
            ? await context.Db.Queryable<InvBalance>()
                .Where(b => matIds.Contains(b.MaterialId) && !b.NeedsCheck)
                .ToListAsync(ct)
            : [];

        foreach (var line in doc.Lines)
        {
            var effectiveWhId = line.WarehouseId ?? doc.WarehouseId;
            var hasLotFilter = !string.IsNullOrWhiteSpace(line.LotNo);
            var normLot = InventoryLotHelper.NormalizeLotNo(line.LotNo);

            var available = balances
                .Where(b => b.MaterialId == line.MaterialId
                         && (effectiveWhId is not > 0 || b.WarehouseId == effectiveWhId.Value)
                         && (line.LocationId is not > 0 || b.LocationId == line.LocationId.Value)
                         && (!hasLotFilter || string.Equals(b.LotNo, normLot, StringComparison.Ordinal)))
                .Sum(b => Math.Max(0m, b.Available));

            var matCode = matMap.TryGetValue(line.MaterialId, out var mat)
                ? mat.Code
                : line.MaterialId.ToString();

            var availStr = DocumentGateHelper.FormatQty(available);
            if (available < line.Qty)
            {
                context.Warnings.Add(
                    $"物料「{matCode}」需求 {DocumentGateHelper.FormatQty(line.Qty)}，当前可用 {availStr}（库存不足，执行时将以实际可用量为准）");
            }
            else
            {
                context.Warnings.Add($"物料「{matCode}」当前可用 {availStr}");
            }
        }
    }
}
