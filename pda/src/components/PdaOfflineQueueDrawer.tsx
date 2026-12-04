import { useEffect, useState } from 'react';
import { CloudOff, Loader2, RefreshCw, RotateCcw, Trash2, X } from 'lucide-react';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';

export function PdaOfflineQueueDrawer() {
  const isOnline = usePdaAuthStore((s) => s.isOnline);
  const items = usePdaOfflineQueueStore((s) => s.items);
  const syncing = usePdaOfflineQueueStore((s) => s.syncing);
  const lastSyncSummary = usePdaOfflineQueueStore((s) => s.lastSyncSummary);
  const refreshScope = usePdaOfflineQueueStore((s) => s.refreshScope);
  const syncAll = usePdaOfflineQueueStore((s) => s.syncAll);
  const retryItem = usePdaOfflineQueueStore((s) => s.retryItem);
  const removeItem = usePdaOfflineQueueStore((s) => s.removeItem);
  const clearAll = usePdaOfflineQueueStore((s) => s.clearAll);

  const [open, setOpen] = useState(false);

  useEffect(() => {
    refreshScope();
  }, [refreshScope]);

  if (items.length === 0 && isOnline && !open) {
    return null;
  }

  return (
    <>
      <button
        type="button"
        data-testid="pda-offline-queue-btn"
        onClick={() => {
          refreshScope();
          setOpen(true);
        }}
        className={`inline-flex min-h-10 shrink-0 items-center gap-1 rounded-lg px-2.5 text-[11px] font-bold active:opacity-85 ${
          items.some((i) => i.status === 'failed')
            ? 'bg-red-600 text-white'
            : items.length > 0
              ? 'bg-amber-500 text-slate-950'
              : 'bg-slate-800 text-slate-100'
        }`}
      >
        <CloudOff className="h-3.5 w-3.5 shrink-0" />
        <span>离线队列 {items.length}</span>
      </button>

      {open ? (
        <div
          role="dialog"
          aria-modal="true"
          aria-label="离线提交队列"
          data-testid="pda-offline-queue-drawer"
          className="fixed inset-0 z-50 flex flex-col justify-end bg-slate-950/60"
        >
          <div className="mx-auto flex max-h-[82dvh] w-full max-w-[430px] flex-col rounded-t-2xl bg-white shadow-xl">
            <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3">
              <div>
                <h2 className="text-sm font-bold text-slate-900">
                  离线提交队列（{items.length}）
                </h2>
                <p className="text-[11px] text-slate-500">
                  {isOnline
                    ? '当前已联网，可立即按先进先出顺序重放同步'
                    : '当前处于离线状态，联网后将自动同步队列任务'}
                </p>
              </div>
              <button
                type="button"
                aria-label="关闭离线队列"
                onClick={() => setOpen(false)}
                className="flex h-9 w-9 items-center justify-center rounded-lg text-slate-500 hover:bg-slate-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>

            {lastSyncSummary ? (
              <div
                data-testid="pda-offline-sync-summary"
                className={`border-b px-4 py-2 text-xs font-semibold ${
                  lastSyncSummary.failed > 0
                    ? 'border-amber-200 bg-amber-50 text-amber-900'
                    : 'border-emerald-200 bg-emerald-50 text-emerald-900'
                }`}
              >
                {lastSyncSummary.message}
              </div>
            ) : null}

            <div className="flex items-center gap-2 border-b border-slate-200 px-4 py-2.5">
              <button
                type="button"
                disabled={!isOnline || syncing || items.length === 0}
                onClick={() => void syncAll()}
                className="inline-flex min-h-10 flex-1 items-center justify-center gap-1.5 rounded-lg bg-slate-900 px-3 text-xs font-bold text-white active:bg-slate-800 disabled:bg-slate-300 disabled:text-slate-500"
              >
                {syncing ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <RefreshCw className="h-3.5 w-3.5" />
                )}
                全部立即同步
              </button>
              {items.length > 0 ? (
                <button
                  type="button"
                  disabled={syncing}
                  onClick={() => clearAll()}
                  className="inline-flex min-h-10 items-center justify-center rounded-lg border border-slate-300 px-3 text-xs font-semibold text-slate-700 active:bg-slate-100 disabled:opacity-50"
                >
                  清空
                </button>
              ) : null}
            </div>

            <div className="flex-1 space-y-2 overflow-y-auto p-4">
              {items.length === 0 ? (
                <div className="py-8 text-center text-xs text-slate-400">
                  暂无待同步离线任务
                </div>
              ) : (
                items.map((item) => (
                  <div
                    key={item.id}
                    data-testid={`offline-queue-item-${item.id}`}
                    className="space-y-2 rounded-xl border border-slate-200 bg-slate-50 p-3 text-xs"
                  >
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0 flex-1">
                        <div className="font-bold text-slate-900">{item.actionLabel}</div>
                        <div className="mt-0.5 text-[11px] text-slate-600">{item.summary}</div>
                        <div className="mt-0.5 font-mono text-[10px] text-slate-400">
                          {item.method} {item.endpoint}
                        </div>
                      </div>
                      <span
                        className={`shrink-0 rounded-full px-2 py-0.5 text-[11px] font-bold ${
                          item.status === 'failed'
                            ? 'bg-red-100 text-red-700'
                            : item.status === 'syncing'
                              ? 'bg-blue-100 text-blue-700'
                              : 'bg-amber-100 text-amber-800'
                        }`}
                      >
                        {item.status === 'failed'
                          ? '同步失败'
                          : item.status === 'syncing'
                            ? '同步中'
                            : '待同步'}
                      </span>
                    </div>

                    {item.status === 'failed' && item.errorMessage ? (
                      <div
                        role="alert"
                        className="rounded-lg border border-red-200 bg-red-50 px-2.5 py-1.5 text-[11px] font-semibold text-red-700"
                      >
                        {item.errorMessage}
                      </div>
                    ) : null}

                    <div className="flex items-center justify-end gap-2">
                      <button
                        type="button"
                        disabled={!isOnline || syncing || item.status === 'syncing'}
                        onClick={() => void retryItem(item.id)}
                        className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-slate-300 bg-white px-3 text-xs font-semibold text-slate-800 active:bg-slate-100 disabled:opacity-50"
                      >
                        <RotateCcw className="h-3.5 w-3.5" />
                        重试
                      </button>
                      <button
                        type="button"
                        disabled={item.status === 'syncing'}
                        onClick={() => removeItem(item.id)}
                        className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-red-200 bg-white px-3 text-xs font-semibold text-red-700 active:bg-red-50 disabled:opacity-50"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                        删除
                      </button>
                    </div>
                  </div>
                ))
              )}
            </div>
          </div>
        </div>
      ) : null}
    </>
  );
}
