import { AlertTriangle, CheckCircle2, Loader2, RefreshCw, RotateCcw } from 'lucide-react';
import {
  extractSubmitDocNo,
  queryGlobalPendingSubmit,
  usePdaPendingSubmitStore,
} from '@/core/pdaSubmitGuard';

export function PdaSubmitStatusBanner() {
  const pending = usePdaPendingSubmitStore((s) => s.pending);
  const querying = usePdaPendingSubmitStore((s) => s.querying);
  const lastConfirmedResult = usePdaPendingSubmitStore((s) => s.lastConfirmedResult);
  const clearPending = usePdaPendingSubmitStore((s) => s.clearPending);

  if (pending) {
    return (
      <div
        role="alert"
        data-testid="pda-pending-confirm-banner"
        className="border-b-2 border-amber-500 bg-amber-50 px-3 py-2.5 text-amber-950"
      >
        <div className="flex items-start gap-2">
          <AlertTriangle className="mt-0.5 h-5 w-5 shrink-0 text-amber-600" />
          <div className="min-w-0 flex-1 space-y-1">
            <div className="text-sm font-bold">
              待确认：{pending.actionLabel}
            </div>
            <div className="break-all font-mono text-[11px] text-amber-800">
              Key: {pending.idempotencyKey}
            </div>
            <div className="text-xs text-amber-900">
              {pending.notFoundConfirmed
                ? '服务端未收到该笔提交记录，可确认重置后重新提交。'
                : '网络超时，已锁定提交以防重复过账，请查询提交结果。'}
            </div>
            <div className="flex flex-wrap gap-2 pt-1">
              <button
                type="button"
                disabled={querying}
                onClick={() => void queryGlobalPendingSubmit()}
                className="inline-flex h-9 items-center gap-1.5 rounded-lg bg-amber-600 px-3 text-xs font-semibold text-white active:bg-amber-700 disabled:opacity-60"
              >
                {querying ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <RefreshCw className="h-3.5 w-3.5" />
                )}
                查询提交结果
              </button>
              {pending.notFoundConfirmed ? (
                <button
                  type="button"
                  onClick={clearPending}
                  className="inline-flex h-9 items-center gap-1.5 rounded-lg border border-red-300 bg-white px-3 text-xs font-semibold text-red-700 active:bg-red-50"
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  确认重置以重新提交
                </button>
              ) : null}
            </div>
          </div>
        </div>
      </div>
    );
  }

  if (lastConfirmedResult) {
    const docNo = extractSubmitDocNo(lastConfirmedResult);
    return (
      <div
        role="status"
        className="flex items-center justify-between gap-2 border-b border-emerald-300 bg-emerald-50 px-3 py-2 text-xs font-medium text-emerald-900"
      >
        <div className="flex items-center gap-1.5">
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
          <span>
            {docNo
              ? `已确认服务端完成上次提交：${docNo}（首次结果已同步）`
              : '已确认服务端完成上次提交（首次结果已同步）'}
          </span>
        </div>
        <button
          type="button"
          onClick={clearPending}
          className="rounded px-2 py-0.5 text-emerald-700 underline"
        >
          关闭
        </button>
      </div>
    );
  }

  return null;
}
