using SqlSugar;

namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 单据审核状态常量（0=待确认，1=已确认，2=已审核，3=已关闭）。
/// </summary>
public static class DocStatuses
{
    public const int Draft = 0;
    public const int Confirmed = 1;
    public const int Audited = 2;
    public const int Closed = 3;

    public static bool IsValid(int status) => status is Draft or Confirmed or Audited or Closed;
}

/// <summary>
/// 单据执行进度常量（0=未执行，1=部分执行，2=已执行，与 <see cref="DocStatuses"/> 互相独立）。
/// </summary>
public static class DocProgresses
{
    public const int NotStarted = 0;
    public const int Partial = 1;
    public const int Completed = 2;

    public static bool IsValid(int progress) => progress is NotStarted or Partial or Completed;
}

/// <summary>
/// 通用单据聚合内存投影（单头 + 明细行 + 条码记录）。
/// </summary>
public sealed class DocumentAggregate
{
    public long Id { get; set; }
    public long TenantId { get; set; }
    public long OrgId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public string DocType { get; set; } = string.Empty;
    public int DocStatus { get; set; } = DocStatuses.Draft;
    public int Progress { get; set; } = DocProgresses.NotStarted;
    public bool NoSource { get; set; }
    public int Version { get; set; } = 1;
    public long? PartnerId { get; set; }
    public long? WarehouseId { get; set; }
    public long? ToWarehouseId { get; set; }
    public long? ConfirmedBy { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public long? AuditedBy { get; set; }
    public DateTime? AuditedAt { get; set; }
    public long? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public long? PostingId { get; set; }
    public long? ReversedPostingId { get; set; }
    public bool AutoAudit { get; set; }
    public string? SourceDocNo { get; set; }
    public string? Remark { get; set; }
    public long CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public long UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Dictionary<string, object?> ExtraFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DocumentLine> Lines { get; set; } = [];
    public List<DocumentBarcodeRecord> Barcodes { get; set; } = [];

    /// <summary>新增明细行（未指定主键时自动分配雪花 ID，并补齐排序号）。</summary>
    public DocumentLine AddLine(DocumentLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Id <= 0)
        {
            line.Id = SnowFlakeSingle.Instance.NextId();
        }
        line.HeaderId = Id;
        if (line.Sort <= 0)
        {
            line.Sort = Lines.Count + 1;
        }
        if (line.Version <= 0)
        {
            line.Version = 1;
        }
        Lines.Add(line);
        return line;
    }

    /// <summary>更新指定明细行。</summary>
    public bool UpdateLine(long lineId, Action<DocumentLine> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        var line = Lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null)
        {
            return false;
        }
        updater(line);
        return true;
    }

    /// <summary>移除指定明细行及其关联条码记录。</summary>
    public bool RemoveLine(long lineId)
    {
        var removed = Lines.RemoveAll(l => l.Id == lineId) > 0;
        if (removed)
        {
            Barcodes.RemoveAll(b => b.LineId == lineId);
        }
        return removed;
    }

    /// <summary>新增条码明细记录（未指定主键时自动分配雪花 ID）。</summary>
    public DocumentBarcodeRecord AddBarcode(DocumentBarcodeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Id <= 0)
        {
            record.Id = SnowFlakeSingle.Instance.NextId();
        }
        record.HeaderId = Id;
        if (record.Sort <= 0)
        {
            record.Sort = Barcodes.Count + 1;
        }
        if (record.Version <= 0)
        {
            record.Version = 1;
        }
        Barcodes.Add(record);
        return record;
    }

    /// <summary>更新指定条码明细记录。</summary>
    public bool UpdateBarcode(long barcodeRecordId, Action<DocumentBarcodeRecord> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        var rec = Barcodes.FirstOrDefault(b => b.Id == barcodeRecordId);
        if (rec is null)
        {
            return false;
        }
        updater(rec);
        return true;
    }

    /// <summary>移除指定条码明细记录。</summary>
    public bool RemoveBarcode(long barcodeRecordId)
        => Barcodes.RemoveAll(b => b.Id == barcodeRecordId) > 0;

    /// <summary>获取关联到指定明细行的条码记录列表。</summary>
    public IReadOnlyList<DocumentBarcodeRecord> GetBarcodesForLine(long lineId)
        => Barcodes.Where(b => b.LineId == lineId && !b.IsReversed).ToList();

    /// <summary>
    /// 独立重算所有明细行与单头的执行进度（0=未执行，1=部分执行，2=已执行），不改变 <see cref="DocStatus"/>。
    /// </summary>
    public void RecalculateProgress(bool supportsProgress = true)
    {
        if (!supportsProgress)
        {
            return;
        }

        if (Lines.Count == 0)
        {
            Progress = DocProgresses.NotStarted;
            return;
        }

        var allNotStarted = true;
        var allCompleted = true;

        foreach (var line in Lines)
        {
            if (line.Qty <= 0m)
            {
                line.Progress = line.ExecutedQty > 0m ? DocProgresses.Completed : DocProgresses.NotStarted;
            }
            else if (line.ExecutedQty <= 0m)
            {
                line.Progress = DocProgresses.NotStarted;
            }
            else if (line.ExecutedQty < line.Qty)
            {
                line.Progress = DocProgresses.Partial;
            }
            else
            {
                line.Progress = DocProgresses.Completed;
            }

            if (line.Progress != DocProgresses.NotStarted)
            {
                allNotStarted = false;
            }

            if (line.Progress != DocProgresses.Completed)
            {
                allCompleted = false;
            }
        }

        Progress = allNotStarted
            ? DocProgresses.NotStarted
            : allCompleted
                ? DocProgresses.Completed
                : DocProgresses.Partial;
    }

    /// <summary>检查当前单据状态是否允许执行目标动作。</summary>
    public bool CanTransition(StateMachineSpec states, DocAction action)
    {
        ArgumentNullException.ThrowIfNull(states);
        return states.TryGetRule(action, out var rule)
               && rule.Enabled
               && rule.AllowedFromStatuses.Contains(DocStatus);
    }

    /// <summary>应用单据状态迁移并同步维护确认/审核/关闭人及时间审计字段。</summary>
    public void ApplyStatusTransition(DocAction action, int? targetStatus, long operatorId, DateTime utcNow)
    {
        if (targetStatus.HasValue)
        {
            DocStatus = targetStatus.Value;
        }

        switch (action)
        {
            case DocAction.Confirm:
                ConfirmedBy = operatorId;
                ConfirmedAt = utcNow;
                break;

            case DocAction.Unconfirm:
            case DocAction.Reject:
                ConfirmedBy = null;
                ConfirmedAt = null;
                break;

            case DocAction.Audit:
                AuditedBy = operatorId;
                AuditedAt = utcNow;
                break;

            case DocAction.Unaudit:
                AuditedBy = null;
                AuditedAt = null;
                break;

            case DocAction.Close:
                ClosedBy = operatorId;
                ClosedAt = utcNow;
                break;

            case DocAction.Reopen:
                ClosedBy = null;
                ClosedAt = null;
                break;
        }
    }
}

/// <summary>
/// 通用单据明细行内存投影。
/// </summary>
public sealed class DocumentLine
{
    public long Id { get; set; }
    public long HeaderId { get; set; }
    public int Sort { get; set; }
    public int Version { get; set; } = 1;
    public int Progress { get; set; } = DocProgresses.NotStarted;
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public decimal Qty { get; set; }
    public decimal ExecutedQty { get; set; }
    public decimal ReceivedQty { get; set; }
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public decimal ReturnedQty { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? ToWarehouseId { get; set; }
    public long? ToLocationId { get; set; }
    public string? LotNo { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public long? InTransitId { get; set; }
    public long? PostingId { get; set; }
    public string? Remark { get; set; }

    public Dictionary<string, object?> ExtraFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public decimal RemainingQty => Math.Max(0m, Qty - ExecutedQty);
}

/// <summary>
/// 通用单据条码/容器扫码明细内存投影。
/// </summary>
public sealed class DocumentBarcodeRecord
{
    public long Id { get; set; }
    public long HeaderId { get; set; }
    public long? LineId { get; set; }
    public int Sort { get; set; }
    public int Version { get; set; } = 1;
    public int Progress { get; set; } = DocProgresses.NotStarted;
    public long? BarcodeId { get; set; }
    public string BarcodeCode { get; set; } = string.Empty;
    public long? ContainerId { get; set; }
    public string? ContainerCode { get; set; }
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? ResultBarcodeId { get; set; }
    public string? ResultBarcodeCode { get; set; }
    public string? Action { get; set; }
    public bool IsReversed { get; set; }
    public string? Remark { get; set; }

    public Dictionary<string, object?> ExtraFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
