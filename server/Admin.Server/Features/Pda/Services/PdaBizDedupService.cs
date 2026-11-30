using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Pda.Services;

/// <summary>
/// PDA 业务去重校验服务（Spec §13）：
/// 1) 跨未完成采购暂收/入库单（<c>pur_receive</c>/<c>pur_receipt</c>/<c>pur_temp_receipt</c>）条码占用冲突拦截（422）；
/// 2) 同单容器码重复扫入拦截（422）。
/// </summary>
public sealed class PdaBizDedupService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IContainerService? containerService = null)
{
    private static readonly IReadOnlySet<string> PurchaseDedupDocTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        PurchaseDocTypes.Receive,
        PurchaseDocTypes.Receipt,
        PurchaseDocTypes.TempReceipt
    };

    public static bool IsPurchaseDedupDocType(string? docType)
        => !string.IsNullOrWhiteSpace(docType) && PurchaseDedupDocTypes.Contains(docType.Trim());

    /// <summary>
    /// 在单据保存/提交前执行同单容器码去重与跨未完成单据条码去重校验。
    /// </summary>
    public async Task ValidateBeforeSubmitAsync(
        string docType,
        DocumentAggregate doc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var activeBarcodes = doc.Barcodes.Where(b => !b.IsReversed).ToList();
        if (activeBarcodes.Count == 0)
        {
            return;
        }

        await ValidateSameDocumentContainersAsync(activeBarcodes, ct);

        if (!IsPurchaseDedupDocType(docType))
        {
            return;
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var excludedDocs = await BuildExcludedDocsAsync(docType, doc, tenantId, ct);

        var checkIds = new HashSet<long>();
        var checkCodes = new HashSet<string>(StringComparer.Ordinal);
        var containerCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in activeBarcodes)
        {
            if (rec.BarcodeId is > 0)
            {
                checkIds.Add(rec.BarcodeId.Value);
            }

            if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                checkCodes.Add(rec.BarcodeCode.Trim());
            }

            if (!string.IsNullOrWhiteSpace(rec.ContainerCode))
            {
                containerCodes.Add(rec.ContainerCode.Trim());
            }
        }

        // 若扫码记录是容器码，展开容器内条码一并检查跨单占用
        if (containerService is not null && (containerCodes.Count > 0 || checkCodes.Count > 0))
        {
            var candidateContainerCodes = containerCodes.Concat(checkCodes).Distinct(StringComparer.Ordinal).ToList();
            if (candidateContainerCodes.Count > 0 && db.DbMaintenance.IsAnyTable("bc_container", false))
            {
                var containers = await db.Queryable<BcContainer>()
                    .Where(c => candidateContainerCodes.Contains(c.Code))
                    .ToListAsync(ct);

                foreach (var container in containers)
                {
                    var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, container.Id, ct);
                    foreach (var childBc in expanded)
                    {
                        checkIds.Add(childBc.Id);
                        checkCodes.Add(childBc.Code);
                    }
                }
            }
        }

        var conflict = await FindCrossDocumentConflictAsync(
            tenantId,
            checkIds,
            checkCodes,
            containerCodes,
            excludedDocs,
            ct);

        if (conflict is not null)
        {
            throw new BizException(conflict, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>
    /// 扫码预检阶段检查单个条码/容器是否已在其他未完成暂收/入库单中使用，返回中文冲突原因（无冲突返回 null）。
    /// </summary>
    public async Task<string?> CheckScanConflictAsync(
        string docType,
        IReadOnlyCollection<long> barcodeIds,
        IReadOnlyCollection<string> barcodeCodes,
        IReadOnlyCollection<string> containerCodes,
        long? currentDocId = null,
        string? sourceDocType = null,
        long? sourceDocId = null,
        CancellationToken ct = default)
    {
        if (!IsPurchaseDedupDocType(docType))
        {
            return null;
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var excluded = new HashSet<(string DocType, long DocId)>();
        if (currentDocId is > 0)
        {
            excluded.Add((docType.Trim(), currentDocId.Value));
        }

        if (!string.IsNullOrWhiteSpace(sourceDocType) && sourceDocId is > 0)
        {
            excluded.Add((sourceDocType.Trim(), sourceDocId.Value));
            await AppendTransitiveReceiveSourceAsync(sourceDocType.Trim(), sourceDocId.Value, tenantId, excluded, ct);
        }

        return await FindCrossDocumentConflictAsync(
            tenantId,
            barcodeIds.ToHashSet(),
            barcodeCodes.ToHashSet(StringComparer.Ordinal),
            containerCodes.ToHashSet(StringComparer.OrdinalIgnoreCase),
            excluded,
            ct);
    }

    private async Task ValidateSameDocumentContainersAsync(
        List<DocumentBarcodeRecord> activeBarcodes,
        CancellationToken ct)
    {
        var seenContainers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 识别在 BarcodeCode 中直接传入容器编码的情况
        var rawCodes = activeBarcodes
            .Where(b => string.IsNullOrWhiteSpace(b.ContainerCode) && !string.IsNullOrWhiteSpace(b.BarcodeCode))
            .Select(b => b.BarcodeCode.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        HashSet<string> containerBarcodeCodes = [];
        if (rawCodes.Count > 0 && db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var matched = await db.Queryable<BcBarcode>()
                .Where(b => rawCodes.Contains(b.Code) && b.Kind == BarcodeKinds.Container)
                .Select(b => b.Code)
                .ToListAsync(ct);
            containerBarcodeCodes = matched.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var rec in activeBarcodes)
        {
            string? effectiveContainer = null;
            if (!string.IsNullOrWhiteSpace(rec.ContainerCode))
            {
                effectiveContainer = rec.ContainerCode.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(rec.BarcodeCode)
                     && containerBarcodeCodes.Contains(rec.BarcodeCode.Trim()))
            {
                effectiveContainer = rec.BarcodeCode.Trim();
            }

            if (effectiveContainer is null)
            {
                continue;
            }

            if (!seenContainers.Add(effectiveContainer))
            {
                throw new BizException(
                    $"容器码「{effectiveContainer}」在同一张单据中只能扫入一次",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }
    }

    private async Task<HashSet<(string DocType, long DocId)>> BuildExcludedDocsAsync(
        string currentDocType,
        DocumentAggregate doc,
        long tenantId,
        CancellationToken ct)
    {
        var excluded = new HashSet<(string DocType, long DocId)>();
        if (doc.Id > 0)
        {
            excluded.Add((currentDocType.Trim(), doc.Id));
        }

        var receiveLineIds = new List<long>();

        foreach (var line in doc.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.SourcePage) && line.SourceId is > 0)
            {
                var srcPage = line.SourcePage.Trim();
                excluded.Add((srcPage, line.SourceId.Value));
                await AppendTransitiveReceiveSourceAsync(srcPage, line.SourceId.Value, tenantId, excluded, ct);
            }

            if (line.ExtraFields.TryGetValue("receive_line_id", out var rcvLineObj)
                && TryReadLong(rcvLineObj, out var rcvLineId)
                && rcvLineId > 0)
            {
                receiveLineIds.Add(rcvLineId);
            }
        }

        if (receiveLineIds.Count > 0 && db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false))
        {
            var rcvHeaderIds = await db.Queryable<WmsPurReceiveLine>()
                .Where(l => l.TenantId == tenantId && receiveLineIds.Contains(l.Id))
                .Select(l => l.HeaderId)
                .ToListAsync(ct);

            foreach (var hid in rcvHeaderIds)
            {
                excluded.Add((PurchaseDocTypes.Receive, hid));
            }
        }

        return excluded;
    }

    private async Task AppendTransitiveReceiveSourceAsync(
        string sourcePage,
        long sourceId,
        long tenantId,
        HashSet<(string DocType, long DocId)> excluded,
        CancellationToken ct)
    {
        if (!string.Equals(sourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
            || !db.DbMaintenance.IsAnyTable(PurchaseTables.IqcHeader, false))
        {
            return;
        }

        var iqc = await db.Queryable<WmsPurIqcHeader>()
            .Where(h => h.Id == sourceId && h.TenantId == tenantId)
            .Select(h => new { h.ReceiveId })
            .FirstAsync(ct);

        if (iqc?.ReceiveId is > 0)
        {
            excluded.Add((PurchaseDocTypes.Receive, iqc.ReceiveId.Value));
        }
    }

    private async Task<string?> FindCrossDocumentConflictAsync(
        long tenantId,
        IReadOnlyCollection<long> barcodeIds,
        IReadOnlyCollection<string> barcodeCodes,
        IReadOnlyCollection<string> containerCodes,
        HashSet<(string DocType, long DocId)> excludedDocs,
        CancellationToken ct)
    {
        if (barcodeIds.Count == 0 && barcodeCodes.Count == 0 && containerCodes.Count == 0)
        {
            return null;
        }

        return await CheckTableConflictAsync<WmsPurReceiveHeader, WmsPurReceiveBarcode>(
                   PurchaseDocTypes.Receive, PurchaseTables.ReceiveHeader, PurchaseTables.ReceiveBarcode,
                   tenantId, barcodeIds, barcodeCodes, containerCodes, excludedDocs, ct)
               ?? await CheckTableConflictAsync<WmsPurReceiptHeader, WmsPurReceiptBarcode>(
                   PurchaseDocTypes.Receipt, PurchaseTables.ReceiptHeader, PurchaseTables.ReceiptBarcode,
                   tenantId, barcodeIds, barcodeCodes, containerCodes, excludedDocs, ct)
               ?? await CheckTableConflictAsync<WmsPurTempReceiptHeader, WmsPurTempReceiptBarcode>(
                   PurchaseDocTypes.TempReceipt, PurchaseTables.TempReceiptHeader, PurchaseTables.TempReceiptBarcode,
                   tenantId, barcodeIds, barcodeCodes, containerCodes, excludedDocs, ct);
    }

    private async Task<string?> CheckTableConflictAsync<THeader, TBarcode>(
        string targetDocType,
        string headerTable,
        string barcodeTable,
        long tenantId,
        IReadOnlyCollection<long> barcodeIds,
        IReadOnlyCollection<string> barcodeCodes,
        IReadOnlyCollection<string> containerCodes,
        HashSet<(string DocType, long DocId)> excludedDocs,
        CancellationToken ct)
        where THeader : WmsDocumentHeaderBase, new()
        where TBarcode : WmsDocumentBarcodeBase, new()
    {
        if (!db.DbMaintenance.IsAnyTable(headerTable, false) || !db.DbMaintenance.IsAnyTable(barcodeTable, false))
        {
            return null;
        }

        var hasIds = barcodeIds.Count > 0;
        var hasCodes = barcodeCodes.Count > 0;
        var hasContainers = containerCodes.Count > 0;

        var candidates = await db.Queryable<TBarcode>()
            .InnerJoin<THeader>((bc, hdr) => bc.HeaderId == hdr.Id)
            .Where((bc, hdr) => !bc.IsDeleted
                                && !bc.IsReversed
                                && !hdr.IsDeleted
                                && hdr.TenantId == tenantId
                                && hdr.DocStatus != DocStatuses.Closed
                                && hdr.Progress != DocProgresses.Completed)
            .Where((bc, hdr) =>
                (hasIds && bc.BarcodeId != null && barcodeIds.Contains(bc.BarcodeId.Value))
                || (hasCodes && barcodeCodes.Contains(bc.BarcodeCode))
                || (hasContainers && bc.ContainerCode != null && containerCodes.Contains(bc.ContainerCode)))
            .Select((bc, hdr) => new
            {
                HeaderId = hdr.Id,
                hdr.DocNo,
                bc.BarcodeCode,
                bc.ContainerCode
            })
            .ToListAsync(ct);

        foreach (var hit in candidates)
        {
            if (excludedDocs.Contains((targetDocType, hit.HeaderId)))
            {
                continue;
            }

            var codeDisplay = !string.IsNullOrWhiteSpace(hit.BarcodeCode)
                ? hit.BarcodeCode
                : hit.ContainerCode ?? string.Empty;

            return $"条码「{codeDisplay}」已在未完成的单据「{hit.DocNo}」中使用，不可重复作业";
        }

        return null;
    }

    private static bool TryReadLong(object? value, out long result)
    {
        switch (value)
        {
            case null:
                result = 0;
                return false;
            case long l:
                result = l;
                return true;
            case int i:
                result = i;
                return true;
            case string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                result = parsed;
                return true;
            default:
                return long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }
    }
}
