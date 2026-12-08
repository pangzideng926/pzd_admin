import { AlertCircle, Loader2, RefreshCw, RotateCcw } from 'lucide-react';
import { createPortal } from 'react-dom';
import { extractSubmitDocNo, type PdaSubmitPhase } from '@/core/pdaSubmitGuard';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { ResultPanel, type ResultLink } from '@/ui/ResultPanel';

interface PdaSubmitFooterProps {
  label: string;
  status: PdaSubmitPhase;
  isLocked: boolean;
  error: string | null;
  queryMessage: string | null;
  notFoundConfirmed: boolean;
  confirmedFromQuery: boolean;
  disabled?: boolean;
  onSubmit: () => void;
  onOfflineEnqueue?: () => void;
  onQueryResult: () => void;
  onConfirmReset: () => void;
  successText?: string;
  docNo?: string | null;
  result?: unknown;
  links?: ResultLink[];
  onContinue?: () => void;
}

export function PdaSubmitFooter({
  label,
  status,
  isLocked,
  error,
  queryMessage,
  notFoundConfirmed,
  confirmedFromQuery,
  disabled = false,
  onSubmit,
  onOfflineEnqueue,
  onQueryResult,
  onConfirmReset,
  successText = '作业提交成功',
  docNo,
  result,
  links,
  onContinue,
}: PdaSubmitFooterProps) {
  const isOnline = usePdaAuthStore((s) => s.isOnline);
  const resolvedDocNo = docNo ?? extractSubmitDocNo(result);
  const canOfflineEnqueue = !isOnline && Boolean(onOfflineEnqueue);

  return (
    <div className="sticky bottom-0 z-20 space-y-2 border-t border-[#eee] bg-white p-3">
      {status === 'pending_confirm' ? (
        <div
          role="alert"
          className="space-y-2 rounded-lg border-2 border-amber-500 bg-amber-50 p-3 text-xs text-amber-950"
        >
          <div className="font-bold">状态：待确认（提交按钮已锁定，绝不自动重发）</div>
          <div>{queryMessage || error || '请点击“查询提交结果”核对服务端是否已执行'}</div>
          <div className="flex flex-wrap gap-2">
            <button
              type="button"
              onClick={onQueryResult}
              className="inline-flex h-10 items-center gap-1.5 rounded-lg bg-amber-600 px-3 text-xs font-bold text-white active:bg-amber-700"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              查询提交结果
            </button>
            {notFoundConfirmed ? (
              <button
                type="button"
                onClick={onConfirmReset}
                className="inline-flex h-10 items-center gap-1.5 rounded-lg border border-red-400 bg-white px-3 text-xs font-bold text-red-700 active:bg-red-50"
              >
                <RotateCcw className="h-3.5 w-3.5" />
                确认重置以重新提交
              </button>
            ) : null}
          </div>
        </div>
      ) : null}

      {status === 'error' && error ? (
        <div
          role="alert"
          className="flex items-start gap-2 rounded-lg border border-red-300 bg-red-50 p-2.5 text-xs font-semibold text-red-800"
        >
          <AlertCircle className="mt-0.5 h-4 w-4 shrink-0 text-red-600" />
          <span>{error}</span>
        </div>
      ) : null}

      {status === 'success'
        ? createPortal(
        <div className="fixed inset-0 z-[60] overflow-y-auto bg-pda-bg">
          <div className="mx-auto w-full max-w-[440px]">
          <ResultPanel
            title={successText}
            docNo={resolvedDocNo}
            subtitle={confirmedFromQuery ? '来自超时结果查询' : undefined}
            links={links}
            testId="pda-submit-success-banner"
          />
          <div className="px-3.5 pb-6">
            <button
              type="button"
              onClick={onContinue ?? onConfirmReset}
              className="flex h-11 w-full items-center justify-center rounded-pda border border-pda-border bg-white text-base"
            >
              继续作业
            </button>
          </div>
          </div>
        </div>,
        document.body,
      ) : null}

      <button
        type="button"
        disabled={isLocked || (!canOfflineEnqueue && !isOnline) || disabled}
        onClick={canOfflineEnqueue ? onOfflineEnqueue : onSubmit}
        className={`flex h-12 w-full items-center justify-center gap-2 rounded-xl px-4 text-base font-bold text-white disabled:bg-slate-300 disabled:text-slate-500 ${
          canOfflineEnqueue
            ? 'bg-amber-600 active:bg-amber-700'
            : 'bg-pda-primary active:bg-pda-primary-press'
        }`}
      >
        {status === 'submitting' ? <Loader2 className="h-5 w-5 animate-spin" /> : null}
        {status === 'pending_confirm'
          ? '待确认（已锁定）'
          : !isOnline
            ? canOfflineEnqueue
              ? '离线暂存'
              : '离线状态禁止提交'
            : label}
      </button>
    </div>
  );
}
