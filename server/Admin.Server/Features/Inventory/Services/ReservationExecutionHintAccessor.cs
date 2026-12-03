namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 预留消耗线索：供下游单据（如由销售订单转出的销售发货单）在经过通用单据出库管线时告知内核优先消耗上游来源预留。
/// </summary>
public sealed record ReservationConsumeHint(
    string SourcePage,
    long SourceId,
    long? SourceLineId);

/// <summary>
/// Scoped 预留消耗线索访问器。
/// </summary>
public interface IReservationExecutionHintAccessor
{
    void SetHints(string targetDocPage, long targetDocId, IReadOnlyDictionary<long, ReservationConsumeHint> hintsByTargetLineId);
    bool TryGetHint(string targetDocPage, long targetDocId, long? targetLineId, out ReservationConsumeHint hint);
    void ClearHints(string targetDocPage, long targetDocId);
}

public sealed class ReservationExecutionHintAccessor : IReservationExecutionHintAccessor
{
    private readonly Dictionary<(string DocPage, long DocId, long LineId), ReservationConsumeHint> _hints = new();

    public void SetHints(
        string targetDocPage,
        long targetDocId,
        IReadOnlyDictionary<long, ReservationConsumeHint> hintsByTargetLineId)
    {
        ClearHints(targetDocPage, targetDocId);
        if (string.IsNullOrWhiteSpace(targetDocPage) || targetDocId <= 0 || hintsByTargetLineId.Count == 0)
        {
            return;
        }

        var page = targetDocPage.Trim();
        foreach (var kv in hintsByTargetLineId)
        {
            _hints[(page, targetDocId, kv.Key)] = kv.Value;
        }
    }

    public bool TryGetHint(
        string targetDocPage,
        long targetDocId,
        long? targetLineId,
        out ReservationConsumeHint hint)
    {
        if (!string.IsNullOrWhiteSpace(targetDocPage) && targetDocId > 0 && targetLineId is > 0)
        {
            return _hints.TryGetValue((targetDocPage.Trim(), targetDocId, targetLineId.Value), out hint!);
        }

        hint = default!;
        return false;
    }

    public void ClearHints(string targetDocPage, long targetDocId)
    {
        if (string.IsNullOrWhiteSpace(targetDocPage) || targetDocId <= 0)
        {
            return;
        }

        var page = targetDocPage.Trim();
        var keys = _hints.Keys
            .Where(k => string.Equals(k.DocPage, page, StringComparison.OrdinalIgnoreCase) && k.DocId == targetDocId)
            .ToList();
        foreach (var key in keys)
        {
            _hints.Remove(key);
        }
    }
}
