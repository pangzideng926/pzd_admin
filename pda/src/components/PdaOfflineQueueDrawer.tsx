import { useEffect, useState } from 'react';
import {
  CheckCircle2,
  CloudOff,
  Loader2,
  Pencil,
  RefreshCw,
  RotateCcw,
  Save,
  Trash2,
  X,
} from 'lucide-react';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { formatDateTime } from '@/core/dateTime';
import {
  applyEditableQueueDraft,
  extractEditableQueueDraft,
  getQueueItemMaterialTags,
  usePdaOfflineQueueStore,
  type EditableQueueDraft,
  type EditableQueueLineDraft,
  type PdaOfflineQueueItem,
} from '@/core/pdaOfflineQueue';

export function PdaOfflineQueueDrawer({
  forceOpen = false,
  hideTrigger = false,
  filter,
  hideEmpty = false,
}: {
  forceOpen?: boolean;
  hideTrigger?: boolean;
  filter?: 'pending' | 'done' | 'failed';
  hideEmpty?: boolean;
} = {}) {
  const isOnline = usePdaAuthStore((s) => s.isOnline);
  const items = usePdaOfflineQueueStore((s) => s.items);
  const syncing = usePdaOfflineQueueStore((s) => s.syncing);
  const lastSyncSummary = usePdaOfflineQueueStore((s) => s.lastSyncSummary);
  const refreshScope = usePdaOfflineQueueStore((s) => s.refreshScope);
  const syncAll = usePdaOfflineQueueStore((s) => s.syncAll);
  const retryItem = usePdaOfflineQueueStore((s) => s.retryItem);
  const verifyItem = usePdaOfflineQueueStore((s) => s.verifyItem);
  const updateItem = usePdaOfflineQueueStore((s) => s.updateItem);
  const removeItem = usePdaOfflineQueueStore((s) => s.removeItem);
  const clearAll = usePdaOfflineQueueStore((s) => s.clearAll);

  const [open, setOpen] = useState(forceOpen);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editDraft, setEditDraft] = useState<EditableQueueDraft | null>(null);
  const [editError, setEditError] = useState<string | null>(null);

  useEffect(() => {
    refreshScope();
  }, [refreshScope]);

  const startEdit = (item: PdaOfflineQueueItem) => {
    const parsed = extractEditableQueueDraft(item);
    if (!parsed) {
      setEditError('当前任务不支持明细编辑，请删除后重新提交');
      setEditingId(item.id);
      setEditDraft(null);
      return;
    }
    setEditingId(item.id);
    setEditDraft(parsed);
    setEditError(null);
  };

  const cancelEdit = () => {
    setEditingId(null);
    setEditDraft(null);
    setEditError(null);
  };

  const updateDraftLine = (
    idxInDraft: number,
    patch: Partial<EditableQueueLineDraft>,
  ) => {
    setEditDraft((prev) => {
      if (!prev) return prev;
      return {
        ...prev,
        lines: prev.lines.map((line, i) =>
          i === idxInDraft ? { ...line, ...patch } : line,
        ),
      };
    });
    setEditError(null);
  };

  const removeDraftLine = (idxInDraft: number) => {
    setEditDraft((prev) => {
      if (!prev || prev.lines.length <= 1) return prev;
      return {
        ...prev,
        lines: prev.lines.filter((_, i) => i !== idxInDraft),
      };
    });
    setEditError(null);
  };

  const validateAndCommitEdit = (item: PdaOfflineQueueItem): boolean => {
    if (!editDraft) {
      setEditError('无可保存的编辑内容');
      return false;
    }
    if (editDraft.lines.length === 0) {
      setEditError('至少保留 1 条明细行');
      return false;
    }

    for (const line of editDraft.lines) {
      if (editDraft.kind === 'stocktake') {
        if (
          typeof line.firstCountQty !== 'number' ||
          !Number.isFinite(line.firstCountQty) ||
          line.firstCountQty < 0
        ) {
          setEditError(`${line.label} 实盘数量不能为负数`);
          return false;
        }
      } else if (editDraft.kind === 'iqc') {
        if (
          typeof line.qualifiedQty !== 'number' ||
          !Number.isFinite(line.qualifiedQty) ||
          line.qualifiedQty < 0 ||
          typeof line.unqualifiedQty !== 'number' ||
          !Number.isFinite(line.unqualifiedQty) ||
          line.unqualifiedQty < 0
        ) {
          setEditError(`${line.label} 合格与不合格数量不能为负数`);
          return false;
        }
      } else if (
        typeof line.qty !== 'number' ||
        !Number.isFinite(line.qty) ||
        line.qty <= 0
      ) {
        setEditError(`${line.label} 数量必须大于 0`);
        return false;
      }
    }

    const applied = applyEditableQueueDraft(item, editDraft);
    updateItem(item.id, {
      body: applied.body,
      summary: applied.summary,
      lineMeta: applied.lineMeta,
      resetIdempotencyKey: true,
    });
    cancelEdit();
    return true;
  };

  const handleSaveAndRetry = async (item: PdaOfflineQueueItem) => {
    const ok = validateAndCommitEdit(item);
    if (ok && isOnline) {
      await retryItem(item.id);
    }
  };

  const docNos =
    lastSyncSummary?.docNos && lastSyncSummary.docNos.length > 0
      ? lastSyncSummary.docNos
      : lastSyncSummary?.lastDocNo
        ? [lastSyncSummary.lastDocNo]
        : [];

  return (
    <>
      {hideTrigger ? null : (
      <button
        type="button"
        data-testid="pda-offline-queue-btn"
        onClick={() => {
          refreshScope();
          setOpen(true);
        }}
        className={`relative inline-flex h-8 min-h-10 w-8 shrink-0 items-center justify-center rounded-lg text-[11px] font-bold active:opacity-85 ${
          items.some((i) => i.status === 'failed')
            ? 'bg-red-600 text-white'
            : items.length > 0
              ? 'bg-amber-500 text-slate-950'
              : 'bg-pda-card text-pda-title'
        }`}
      >
        <CloudOff className="h-3.5 w-3.5 shrink-0" />
        <span className="sr-only">离线队列 {items.length}</span>
        {items.length > 0 ? (
          <span className="absolute -top-1 -right-1 min-w-4 rounded-full bg-pda-danger px-1 text-center text-[10px] leading-4 text-white">
            {items.length}
          </span>
        ) : null}
      </button>
      )}

      {open || forceOpen ? (
        <div
          role="dialog"
          aria-modal="true"
          aria-label="离线提交队列"
          data-testid="pda-offline-queue-drawer"
          className={
            forceOpen
              ? 'flex flex-col'
              : 'fixed inset-0 z-50 flex flex-col justify-end bg-slate-950/60'
          }
        >
          <div className={forceOpen ? 'flex w-full flex-col bg-transparent' : 'mx-auto flex max-h-[82dvh] w-full max-w-[430px] flex-col rounded-t-2xl bg-white shadow-xl'}>
            {forceOpen ? null : (
            <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3">
              <div>
                <h2 className="text-sm font-bold text-slate-900">
                  离线提交队列（{items.length}）
                </h2>
                <p className="text-[11px] text-slate-500">
                  {isOnline
                    ? '已联网。逐笔确认后才会过账'
                    : '当前离线 · 恢复网络后逐笔确认，不会自动过账'}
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
            )}

            {lastSyncSummary && !forceOpen ? (
              <div
                data-testid="pda-offline-sync-summary"
                className={`space-y-1 border-b px-4 py-2 text-xs font-semibold ${
                  lastSyncSummary.failed > 0
                    ? 'border-amber-200 bg-amber-50 text-amber-900'
                    : 'border-emerald-200 bg-emerald-50 text-emerald-900'
                }`}
              >
                <div className="flex items-center gap-1.5">
                  <CheckCircle2 className="h-3.5 w-3.5 shrink-0" />
                  <span>{lastSyncSummary.message}</span>
                </div>
                {docNos.length > 0 ? (
                  <div
                    data-testid="pda-offline-sync-docnos"
                    className="flex flex-wrap items-center gap-1 text-[11px]"
                  >
                    <span>生成单号：</span>
                    {docNos.map((docNo) => (
                      <span
                        key={docNo}
                        className="rounded bg-white/80 px-1.5 py-0.5 font-mono font-bold text-emerald-800"
                      >
                        {docNo}
                      </span>
                    ))}
                  </div>
                ) : null}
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
                全部确认提交
              </button>
              {items.length > 0 ? (
                <button
                  type="button"
                  disabled={syncing}
                  onClick={() => {
                    cancelEdit();
                    clearAll();
                  }}
                  className="inline-flex min-h-10 items-center justify-center rounded-lg border border-slate-300 px-3 text-xs font-semibold text-slate-700 active:bg-slate-100 disabled:opacity-50"
                >
                  清空
                </button>
              ) : null}
            </div>

            <div className="flex-1 space-y-2 overflow-y-auto p-4">
              {(() => {
                const visibleItems =
                  filter === 'failed'
                    ? items.filter((item) => item.status === 'failed')
                    : filter === 'pending'
                      ? items.filter((item) => item.status !== 'failed')
                      : filter === 'done'
                        ? []
                        : items;
                if (filter === 'done') {
                  const done = lastSyncSummary?.succeededItems ?? [];
                  if (done.length === 0) {
                    return <div className="py-8 text-center text-xs text-slate-400">暂无已完成记录</div>;
                  }
                  return done.map((item) => (
                    <div key={item.id} className="rounded-xl border border-emerald-200 bg-emerald-50 p-3 text-xs">
                      <div className="font-bold">{item.actionLabel}</div>
                      <div className="mt-1 text-emerald-800">已过账 {item.docNo || ''}</div>
                    </div>
                  ));
                }
                if (visibleItems.length === 0) {
                  if (hideEmpty) {
                    return null;
                  }
                  return (
                    <div className="py-8 text-center text-xs text-slate-400">
                      暂无待确认记录
                    </div>
                  );
                }
                return visibleItems.map((item) => {
                  const materialTags = getQueueItemMaterialTags(item);
                  const isEditing = editingId === item.id;

                  return (
                    <div
                      key={item.id}
                      data-testid={`offline-queue-item-${item.id}`}
                      className="space-y-2 rounded-xl border border-slate-200 bg-slate-50 p-3 text-xs"
                    >
                      <div className="flex items-start justify-between gap-2">
                        <div className="min-w-0 flex-1">
                          <div className="font-bold text-slate-900">{item.actionLabel}</div>
                          <div className="mt-0.5 text-[11px] text-slate-600">{item.summary}</div>
                          {materialTags.length > 0 ? (
                            <div
                              data-testid={`offline-queue-materials-${item.id}`}
                              className="mt-1 flex flex-wrap gap-1"
                            >
                              {materialTags.map((tag, idx) => (
                                <span
                                  key={`${tag}-${idx}`}
                                  className="rounded bg-slate-200/80 px-1.5 py-0.5 text-[10px] font-medium text-slate-700"
                                >
                                  {tag}
                                </span>
                              ))}
                            </div>
                          ) : null}
                          <div className="mt-0.5 text-[10px] text-slate-400">
                            {formatDateTime(item.createdAt)}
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
                            : item.status === 'uncertain'
                              ? '结果待核实'
                              : item.status === 'syncing'
                                ? '同步中'
                                : '离线暂存'}
                        </span>
                      </div>

                      {item.status === 'failed' && item.errorMessage ? (
                        <div
                          role="alert"
                          className="space-y-0.5 rounded-lg border border-red-200 bg-red-50 px-2.5 py-1.5 text-[11px] font-semibold text-red-700"
                        >
                          <div>{item.errorMessage}</div>
                          {materialTags.length > 0 ? (
                            <div className="text-[10px] font-normal text-red-600">
                              涉及物料：{materialTags.join('；')}
                            </div>
                          ) : null}
                        </div>
                      ) : null}

                      {isEditing ? (
                        <div
                          data-testid={`offline-queue-editor-${item.id}`}
                          className="space-y-2 rounded-lg border border-blue-200 bg-white p-2.5"
                        >
                          <div className="text-[11px] font-bold text-blue-900">
                            修改任务参数（保存后将生成新幂等键重新提交）
                          </div>

                          {editDraft ? (
                            <div className="space-y-2">
                              {editDraft.lines.map((line, lineIdx) => (
                                <div
                                  key={`${line.index}-${lineIdx}`}
                                  className="space-y-1.5 rounded-lg border border-slate-200 bg-slate-50 p-2"
                                >
                                  <div className="flex items-center justify-between gap-2">
                                    <span className="truncate font-semibold text-slate-800">
                                      {line.label}
                                    </span>
                                    {editDraft.lines.length > 1 &&
                                    (editDraft.kind === 'standard_lines' ||
                                      editDraft.kind === 'action_lines') ? (
                                      <button
                                        type="button"
                                        onClick={() => removeDraftLine(lineIdx)}
                                        className="text-[11px] font-semibold text-red-600"
                                      >
                                        移除此行
                                      </button>
                                    ) : null}
                                  </div>

                                  {editDraft.kind === 'stocktake' ? (
                                    <div className="grid grid-cols-2 gap-2">
                                      <div>
                                        <label
                                          htmlFor={`edit-count-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          实盘数量
                                        </label>
                                        <input
                                          id={`edit-count-${item.id}-${lineIdx}`}
                                          type="number"
                                          min="0"
                                          step="any"
                                          value={line.firstCountQty ?? 0}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              firstCountQty: Number(e.target.value),
                                            })
                                          }
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs font-bold text-slate-900"
                                        />
                                      </div>
                                      <div>
                                        <label
                                          htmlFor={`edit-diff-reason-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          差异原因
                                        </label>
                                        <input
                                          id={`edit-diff-reason-${item.id}-${lineIdx}`}
                                          type="text"
                                          value={line.diffReason ?? ''}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              diffReason: e.target.value,
                                            })
                                          }
                                          placeholder="可选"
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs text-slate-900"
                                        />
                                      </div>
                                    </div>
                                  ) : editDraft.kind === 'iqc' ? (
                                    <div className="grid grid-cols-2 gap-2">
                                      <div>
                                        <label
                                          htmlFor={`edit-qual-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          合格数量
                                        </label>
                                        <input
                                          id={`edit-qual-${item.id}-${lineIdx}`}
                                          type="number"
                                          min="0"
                                          step="any"
                                          value={line.qualifiedQty ?? 0}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              qualifiedQty: Number(e.target.value),
                                            })
                                          }
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs font-bold text-slate-900"
                                        />
                                      </div>
                                      <div>
                                        <label
                                          htmlFor={`edit-unqual-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          不合格数量
                                        </label>
                                        <input
                                          id={`edit-unqual-${item.id}-${lineIdx}`}
                                          type="number"
                                          min="0"
                                          step="any"
                                          value={line.unqualifiedQty ?? 0}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              unqualifiedQty: Number(e.target.value),
                                            })
                                          }
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs font-bold text-slate-900"
                                        />
                                      </div>
                                    </div>
                                  ) : (
                                    <div className="grid grid-cols-2 gap-2">
                                      <div>
                                        <label
                                          htmlFor={`edit-qty-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          数量
                                        </label>
                                        <input
                                          id={`edit-qty-${item.id}-${lineIdx}`}
                                          type="number"
                                          min="0"
                                          step="any"
                                          value={line.qty ?? 1}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              qty: Number(e.target.value),
                                            })
                                          }
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs font-bold text-slate-900"
                                        />
                                      </div>
                                      <div>
                                        <label
                                          htmlFor={`edit-lot-${item.id}-${lineIdx}`}
                                          className="block text-[10px] text-slate-500"
                                        >
                                          批号（可选）
                                        </label>
                                        <input
                                          id={`edit-lot-${item.id}-${lineIdx}`}
                                          type="text"
                                          value={line.lotNo ?? ''}
                                          onChange={(e) =>
                                            updateDraftLine(lineIdx, {
                                              lotNo: e.target.value,
                                            })
                                          }
                                          placeholder="批号"
                                          className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs text-slate-900"
                                        />
                                      </div>
                                    </div>
                                  )}
                                </div>
                              ))}

                              {editDraft.noteLabel ? (
                                <div>
                                  <label
                                    htmlFor={`edit-note-${item.id}`}
                                    className="block text-[10px] text-slate-500"
                                  >
                                    {editDraft.noteLabel}
                                  </label>
                                  <input
                                    id={`edit-note-${item.id}`}
                                    type="text"
                                    value={editDraft.noteValue ?? ''}
                                    onChange={(e) =>
                                      setEditDraft((prev) =>
                                        prev ? { ...prev, noteValue: e.target.value } : prev,
                                      )
                                    }
                                    placeholder="可选说明"
                                    className="mt-0.5 h-9 w-full rounded border border-slate-300 bg-white px-2 text-xs text-slate-900"
                                  />
                                </div>
                              ) : null}
                            </div>
                          ) : null}

                          {editError ? (
                            <div className="text-[11px] font-semibold text-red-600">{editError}</div>
                          ) : null}

                          <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
                            <button
                              type="button"
                              onClick={cancelEdit}
                              className="inline-flex min-h-9 items-center rounded-lg border border-slate-300 bg-white px-3 text-xs font-semibold text-slate-700"
                            >
                              取消
                            </button>
                            {editDraft ? (
                              <>
                                <button
                                  type="button"
                                  onClick={() => validateAndCommitEdit(item)}
                                  className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-blue-600 bg-white px-3 text-xs font-semibold text-blue-700"
                                >
                                  <Save className="h-3.5 w-3.5" />
                                  保存修改
                                </button>
                                <button
                                  type="button"
                                  disabled={!isOnline || syncing}
                                  onClick={() => void handleSaveAndRetry(item)}
                                  className="inline-flex min-h-9 items-center gap-1 rounded-lg bg-blue-600 px-3 text-xs font-bold text-white disabled:bg-slate-300"
                                >
                                  <RotateCcw className="h-3.5 w-3.5" />
                                  保存并重试
                                </button>
                              </>
                            ) : null}
                          </div>
                        </div>
                      ) : null}

                      <div className="flex items-center justify-end gap-2">
                        {item.status !== 'syncing' ? (
                          <button
                            type="button"
                            data-testid={`offline-queue-edit-${item.id}`}
                            disabled={syncing}
                            onClick={() => startEdit(item)}
                            className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-blue-300 bg-white px-3 text-xs font-semibold text-blue-700 active:bg-blue-50 disabled:opacity-50"
                          >
                            <Pencil className="h-3.5 w-3.5" />
                            修改
                          </button>
                        ) : null}
                        <button
                          type="button"
                          disabled={!isOnline || syncing || item.status === 'syncing'}
                          onClick={() =>
                            void (item.status === 'uncertain' && !item.statusVerified
                              ? verifyItem(item.id)
                              : retryItem(item.id))
                          }
                          className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-slate-300 bg-white px-3 text-xs font-semibold text-slate-800 active:bg-slate-100 disabled:opacity-50"
                        >
                          <RotateCcw className="h-3.5 w-3.5" />
                          {item.status === 'failed'
                            ? '重试'
                            : item.status === 'uncertain'
                              ? item.statusVerified
                                ? '已核实·重提'
                                : '查单据状态'
                              : '确认提交'}
                        </button>
                        <button
                          type="button"
                          disabled={item.status === 'syncing'}
                          onClick={() => {
                            if (editingId === item.id) {
                              cancelEdit();
                            }
                            removeItem(item.id);
                          }}
                          className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-red-200 bg-white px-3 text-xs font-semibold text-red-700 active:bg-red-50 disabled:opacity-50"
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                          删除
                        </button>
                      </div>
                    </div>
                  );
                });
              })()}
            </div>
          </div>
        </div>
      ) : null}
    </>
  );
}
