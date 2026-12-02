using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Documents.Gates;

/// <summary>
/// 门禁：条码/容器展开后核对物料、批号、生效正常、非挂起以及条码数量总和与单据行一致（<c>gate.barcode_matches_line</c>）。
/// </summary>
public sealed class BarcodeMatchesLineGate(
    IContainerService? containerService = null) : IDocumentGate
{
    public string Code => DocumentGateCodes.BarcodeMatchesLine;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        if (context.Stage == DocGateStage.Scan)
        {
            await EvaluateScanAsync(context, ct);
            return;
        }

        await EvaluateDocumentBarcodesAsync(context, ct);
    }

    private async Task EvaluateScanAsync(DocumentGateContext context, CancellationToken ct)
    {
        var scan = context.ScanResult;
        if (scan is null || !scan.Matched)
        {
            throw new BizException($"未识别的条码或编码「{scan?.RawValue}」", 422, 422);
        }

        var doc = context.Document;
        var candidateLines = context.TargetLine is not null
            ? [context.TargetLine]
            : doc.Lines;

        var matMap = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, doc, context.TargetLine, ct);

        if (string.Equals(scan.Kind, ScanResolveKinds.Material, StringComparison.OrdinalIgnoreCase) && scan.Material is not null)
        {
            if (candidateLines.Count > 0 && candidateLines.All(l => l.MaterialId != scan.Material.Id))
            {
                throw new BizException($"扫到的物料是 {scan.Material.Code}，与订单物料不符", 422, 422);
            }
            return;
        }

        List<BcBarcodeDto> scannedBarcodes;
        if (string.Equals(scan.Kind, ScanResolveKinds.Container, StringComparison.OrdinalIgnoreCase))
        {
            if (scan.Container is not null && string.Equals(scan.Container.Status, ContainerStatuses.Disabled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"容器「{scan.Container.Code}」已停用，不能扫入", 422, 422);
            }

            if (scan.Container is { IsHeld: true })
            {
                throw new BizException($"容器「{scan.Container.Code}」已挂起（原因：{scan.Container.HoldReason}）", 422, 422);
            }

            if (scan.ExpandedBarcodes.Count == 0)
            {
                throw new BizException($"容器「{scan.Container?.Code ?? scan.RawValue}」为空，没有可核对的物料条码", 422, 422);
            }

            scannedBarcodes = scan.ExpandedBarcodes.ToList();
        }
        else if (scan.Barcode is not null)
        {
            scannedBarcodes = [scan.Barcode];
        }
        else
        {
            return;
        }

        var scannedMatIds = scannedBarcodes
            .Where(b => b.MaterialId.HasValue)
            .Select(b => b.MaterialId!.Value)
            .Distinct()
            .ToList();
        var scannedMatMap = scannedMatIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await context.Db.Queryable<MdMaterial>().Where(m => scannedMatIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        await EnsureBarcodesNotHeldAsync(context.Db, scannedBarcodes.Select(b => b.Id).ToList(), scannedBarcodes.ToDictionary(b => b.Id, b => b.Code), ct);

        foreach (var bc in scannedBarcodes)
        {
            if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」已作废，不允许操作", 422, 422);
            }

            if (bc.IsHeld)
            {
                throw new BizException($"条码「{bc.Code}」已挂起（原因：{bc.HoldReason}）", 422, 422);
            }

            if (context.Definition.Execution.Values.FirstOrDefault(e => e.PostingMode != DocPostingMode.None) is { } execSpec)
            {
                var flow = BarcodeFlowStatuses.Normalize(bc.FlowStatus);
                if (execSpec.PostingMode is DocPostingMode.StockOutbound or DocPostingMode.StockMove or DocPostingMode.StockTransitOut
                    && flow != BarcodeFlowStatuses.InStock)
                {
                    throw new BizException($"条码「{bc.Code}」不在库，不允许出库/移库操作", 422, 422);
                }

                if (execSpec.PostingMode == DocPostingMode.StockTransitIn && flow != BarcodeFlowStatuses.InTransit)
                {
                    throw new BizException($"条码「{bc.Code}」不处于在途状态，不允许调入确认", 422, 422);
                }

                if (execSpec.PostingMode == DocPostingMode.StockInbound
                    && flow is not (BarcodeFlowStatuses.Created or BarcodeFlowStatuses.Received or BarcodeFlowStatuses.Issued))
                {
                    throw new BizException($"条码「{bc.Code}」已在库或在途，不允许重复入库", 422, 422);
                }
            }

            if (candidateLines.Count == 0)
            {
                continue;
            }

            var scannedMatCode = bc.MaterialCode;
            if (string.IsNullOrWhiteSpace(scannedMatCode)
                && bc.MaterialId.HasValue
                && scannedMatMap.TryGetValue(bc.MaterialId.Value, out var sm))
            {
                scannedMatCode = sm.Code;
            }
            scannedMatCode ??= bc.MaterialId?.ToString() ?? "未知物料";

            var materialMatches = candidateLines.Where(l => bc.MaterialId.HasValue && l.MaterialId == bc.MaterialId.Value).ToList();
            if (materialMatches.Count == 0)
            {
                throw new BizException($"扫到的物料是 {scannedMatCode}，与订单物料不符", 422, 422);
            }

            var bcLot = InventoryLotHelper.NormalizeLotNo(bc.LotNo);
            var linesWithExplicitLot = materialMatches.Where(l => !string.IsNullOrWhiteSpace(l.LotNo)).ToList();
            if (linesWithExplicitLot.Count > 0)
            {
                var lotMatch = linesWithExplicitLot.Any(l =>
                    string.Equals(InventoryLotHelper.NormalizeLotNo(l.LotNo), bcLot, StringComparison.Ordinal));
                if (!lotMatch)
                {
                    var expectedLot = linesWithExplicitLot[0].LotNo;
                    throw new BizException($"扫到的批号是 {bc.LotNo ?? "空"}，与订单批号「{expectedLot}」不符", 422, 422);
                }
            }

            // 校验扫描物料本身启用状态
            if (bc.MaterialId.HasValue && matMap.TryGetValue(bc.MaterialId.Value, out var lineMat) && lineMat.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"物料「{lineMat.Code}」已停用", 422, 422);
            }
        }
    }

    private async Task EvaluateDocumentBarcodesAsync(DocumentGateContext context, CancellationToken ct)
    {
        var doc = context.Document;
        var activeRecords = doc.Barcodes.Where(b => !b.IsReversed).ToList();
        if (activeRecords.Count == 0)
        {
            return;
        }

        var lineById = doc.Lines.ToDictionary(l => l.Id);
        var allowPartial = IsAllowPartialConfigured(context);
        var partialTargetLineId = TryGetPartialTargetLineId(context, out var partialQty);

        var matMap = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, doc, null, ct);

        foreach (var group in activeRecords.GroupBy(b => b.LineId))
        {
            if (!group.Key.HasValue)
            {
                continue;
            }

            if (!lineById.TryGetValue(group.Key.Value, out var line))
            {
                throw new BizException($"条码记录关联的明细行 {group.Key.Value} 不存在", 422, 422);
            }

            var resolvedBarcodes = await ExpandRecordGroupAsync(context, group.ToList(), ct);
            if (resolvedBarcodes.Count == 0)
            {
                continue;
            }

            var codeById = resolvedBarcodes.ToDictionary(x => x.Barcode.Id, x => x.Barcode.Code);
            await EnsureBarcodesNotHeldAsync(context.Db, resolvedBarcodes.Select(x => x.Barcode.Id).ToList(), codeById, ct);

            var lineLot = string.IsNullOrWhiteSpace(line.LotNo) ? null : InventoryLotHelper.NormalizeLotNo(line.LotNo);
            matMap.TryGetValue(line.MaterialId, out var lineMat);

            foreach (var (bc, _) in resolvedBarcodes)
            {
                if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{bc.Code}」已作废，不允许过账", 422, 422);
                }

                if (bc.MaterialId != line.MaterialId)
                {
                    throw new BizException($"条码「{bc.Code}」物料与单据明细行物料不符", 422, 422);
                }

                if (lineLot is not null
                    && !string.Equals(InventoryLotHelper.NormalizeLotNo(bc.LotNo), lineLot, StringComparison.Ordinal))
                {
                    throw new BizException($"条码「{bc.Code}」批号「{bc.LotNo}」与单据明细行批号「{line.LotNo}」不符", 422, 422);
                }
            }

            var expectedQty = partialTargetLineId == line.Id && partialQty is > 0m
                ? partialQty.Value
                : line.Qty;

            var totalQty = resolvedBarcodes.Sum(x => x.EffectiveQty);
            if (allowPartial)
            {
                if (totalQty > expectedQty)
                {
                    throw new BizException(
                        $"条码数量合计 {DocumentGateHelper.FormatQty(totalQty)} 超出单据行数量 {DocumentGateHelper.FormatQty(expectedQty)}",
                        422,
                        422);
                }
            }
            else if (totalQty != expectedQty)
            {
                // 若单张批号码且处于出库过账阶段（Execute 或 Audit=StockOutbound/StockMove），允许单张大于等于行数量的批号码拆零
                var isAuditPostingStage = context.Stage == DocGateStage.Audit
                    && context.Definition.Execution.TryGetValue(DocAction.Audit, out var auditExec)
                    && auditExec.PostingMode != DocPostingMode.None;
                var isSingleLotSplitAllowed = (context.Stage == DocGateStage.Execute || isAuditPostingStage)
                    && resolvedBarcodes.Count == 1
                    && string.Equals(resolvedBarcodes[0].Barcode.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase)
                    && expectedQty < resolvedBarcodes[0].Barcode.Qty
                    && lineMat is not null;

                if (!isSingleLotSplitAllowed)
                {
                    throw new BizException(
                        $"条码数量合计 {DocumentGateHelper.FormatQty(totalQty)} 与单据行数量 {DocumentGateHelper.FormatQty(expectedQty)} 不一致",
                        422,
                        422);
                }
            }
        }
    }

    private async Task<List<(BcBarcode Barcode, decimal EffectiveQty)>> ExpandRecordGroupAsync(
        DocumentGateContext context,
        List<DocumentBarcodeRecord> records,
        CancellationToken ct)
    {
        var result = new List<(BcBarcode, decimal)>();
        var barcodeIds = records.Where(r => r.BarcodeId is > 0).Select(r => r.BarcodeId!.Value).Distinct().ToList();
        var barcodeCodes = records
            .Where(r => r.BarcodeId is not > 0 && !string.IsNullOrWhiteSpace(r.BarcodeCode))
            .Select(r => r.BarcodeCode.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var byId = barcodeIds.Count == 0
            ? new Dictionary<long, BcBarcode>()
            : (await context.Db.Queryable<BcBarcode>().Where(b => barcodeIds.Contains(b.Id)).ToListAsync(ct))
                .ToDictionary(b => b.Id);

        var byCode = barcodeCodes.Count == 0
            ? new Dictionary<string, BcBarcode>(StringComparer.Ordinal)
            : (await context.Db.Queryable<BcBarcode>().Where(b => barcodeCodes.Contains(b.Code)).ToListAsync(ct))
                .ToDictionary(b => b.Code, StringComparer.Ordinal);

        foreach (var rec in records)
        {
            if (rec.BarcodeId is > 0)
            {
                if (!byId.TryGetValue(rec.BarcodeId.Value, out var bc))
                {
                    throw new BizException($"条码（ID: {rec.BarcodeId.Value}）不存在", 422, 422);
                }
                result.Add((bc, rec.Qty > 0m ? rec.Qty : bc.Qty));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                var trimmed = rec.BarcodeCode.Trim();
                if (!byCode.TryGetValue(trimmed, out var bc))
                {
                    throw new BizException($"条码「{trimmed}」不存在", 422, 422);
                }

                if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
                {
                    await ExpandContainerByCodeAsync(context, trimmed, result, ct);
                }
                else
                {
                    result.Add((bc, rec.Qty > 0m ? rec.Qty : bc.Qty));
                }
                continue;
            }

            if (rec.ContainerId is > 0 || !string.IsNullOrWhiteSpace(rec.ContainerCode))
            {
                var container = rec.ContainerId is > 0
                    ? await context.Db.Queryable<BcContainer>().Where(c => c.Id == rec.ContainerId.Value).FirstAsync(ct)
                    : await context.Db.Queryable<BcContainer>().Where(c => c.Code == rec.ContainerCode!.Trim()).FirstAsync(ct);

                if (container is null)
                {
                    throw new BizException($"容器「{rec.ContainerCode ?? rec.ContainerId?.ToString()}」不存在", 422, 422);
                }

                await ExpandContainerEntityAsync(context, container, result, ct);
            }
        }

        return result;
    }

    private async Task ExpandContainerByCodeAsync(
        DocumentGateContext context,
        string code,
        List<(BcBarcode Barcode, decimal EffectiveQty)> result,
        CancellationToken ct)
    {
        var container = await context.Db.Queryable<BcContainer>()
            .Where(c => c.Code == code)
            .FirstAsync(ct)
            ?? throw new BizException($"容器「{code}」不存在", 422, 422);

        await ExpandContainerEntityAsync(context, container, result, ct);
    }

    private async Task ExpandContainerEntityAsync(
        DocumentGateContext context,
        BcContainer container,
        List<(BcBarcode Barcode, decimal EffectiveQty)> result,
        CancellationToken ct)
    {
        if (string.Equals(container.Status, ContainerStatuses.Disabled, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"容器「{container.Code}」已停用，不允许过账", 422, 422);
        }

        IReadOnlyList<BcBarcode> expanded;
        if (containerService is not null)
        {
            expanded = await containerService.ExpandContainerBarcodesAsync(context.TenantId, container.Id, ct);
        }
        else
        {
            expanded = await context.Db.Queryable<BcBarcode>()
                .Where(b => b.ContainerId == container.Id)
                .OrderBy(b => b.Id)
                .ToListAsync(ct);
        }

        if (expanded.Count == 0)
        {
            throw new BizException($"容器「{container.Code}」为空，没有可核对条码", 422, 422);
        }

        foreach (var bc in expanded)
        {
            result.Add((bc, bc.Qty));
        }
    }

    private static async Task EnsureBarcodesNotHeldAsync(
        ISqlSugarClient db,
        IReadOnlyList<long> barcodeIds,
        IReadOnlyDictionary<long, string> codeById,
        CancellationToken ct)
    {
        if (barcodeIds.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var distinctIds = barcodeIds.Distinct().ToList();
        var held = await db.Queryable<LcHold>()
            .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                     && distinctIds.Contains(h.RecordId)
                     && h.IsActive)
            .FirstAsync(ct);

        if (held is not null)
        {
            var code = codeById.TryGetValue(held.RecordId, out var c) ? c : held.RecordId.ToString();
            throw new BizException($"条码「{code}」已挂起，不允许执行当前操作（原因：{held.Reason}）", 422, 422);
        }
    }

    private static bool IsAllowPartialConfigured(DocumentGateContext context)
    {
        var json = context.Binding?.ConfigJson;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("allowPartial", out var prop)
                && prop.ValueKind == JsonValueKind.True)
            {
                return true;
            }
        }
        catch (JsonException)
        {
            // 忽略非 JSON 配置
        }

        return false;
    }

    private static long? TryGetPartialTargetLineId(DocumentGateContext context, out decimal? qty)
    {
        qty = null;
        if (context.ActionPayload is null)
        {
            return null;
        }

        long? lineId = null;
        if (context.ActionPayload.TryGetValue("lineId", out var lidObj) && lidObj is long lid)
        {
            lineId = lid;
        }
        if (context.ActionPayload.TryGetValue("qty", out var qtyObj) && qtyObj is decimal q)
        {
            qty = q;
        }

        return lineId;
    }
}
