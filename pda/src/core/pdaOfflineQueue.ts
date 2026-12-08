import { create } from 'zustand';
import { usePdaAuthStore } from './pdaAuthStore';
import { pdaHttpClient } from './pdaHttp';
import { createIdempotencyKey, extractSubmitDocNo, isTimeoutOrNetworkError } from './pdaSubmitGuard';
import { pdaApi } from './pdaHttp';

export type OfflineQueueItemStatus = 'pending' | 'syncing' | 'failed' | 'uncertain';

export interface PdaOfflineLineMeta {
  materialId?: string;
  materialCode?: string;
  materialName?: string;
  lotNo?: string;
  qty?: number;
  barcodeCode?: string;
  label?: string;
}

export interface PdaOfflineQueueItem {
  id: string;
  idempotencyKey: string;
  actionLabel: string;
  summary: string;
  method: 'POST' | 'PUT';
  endpoint: string;
  body: unknown;
  lineMeta?: PdaOfflineLineMeta[];
  createdAt: string;
  status: OfflineQueueItemStatus;
  errorMessage?: string;
  /** 超时记录必须先查单据状态，查实未过账后才允许重提。 */
  statusVerified?: boolean;
}

export interface PdaOfflineEnqueueInput {
  id?: string;
  idempotencyKey?: string;
  actionLabel: string;
  summary: string;
  method: 'POST' | 'PUT';
  endpoint: string;
  body: unknown;
  lineMeta?: PdaOfflineLineMeta[];
  createdAt?: string;
}

export interface PdaOfflineSyncResultItem {
  id: string;
  actionLabel: string;
  docNo?: string | null;
  syncedAt: string;
}

export interface PdaOfflineSyncSummary {
  succeeded: number;
  failed: number;
  syncedAt: string;
  lastDocNo?: string | null;
  docNos?: string[];
  succeededItems?: PdaOfflineSyncResultItem[];
  message: string;
}

export type EditableQueueKind = 'standard_lines' | 'action_lines' | 'stocktake' | 'iqc';

export interface EditableQueueLineDraft {
  index: number;
  label: string;
  materialCode?: string;
  materialName?: string;
  lotNo?: string;
  qty?: number;
  qualifiedQty?: number;
  unqualifiedQty?: number;
  firstCountQty?: number;
  diffReason?: string;
  barcodeCode?: string;
}

export interface EditableQueueDraft {
  kind: EditableQueueKind;
  lines: EditableQueueLineDraft[];
  noteLabel?: string;
  noteValue?: string;
}

interface PdaOfflineQueueStoreState {
  scopeKey: string;
  items: PdaOfflineQueueItem[];
  syncing: boolean;
  lastSyncSummary: PdaOfflineSyncSummary | null;
  refreshScope: () => void;
  enqueue: (input: PdaOfflineEnqueueInput) => PdaOfflineQueueItem;
  updateItem: (
    id: string,
    patch: {
      body: unknown;
      summary?: string;
      lineMeta?: PdaOfflineLineMeta[];
      resetIdempotencyKey?: boolean;
    },
  ) => PdaOfflineQueueItem | null;
  syncAll: () => Promise<{ succeeded: number; failed: number }>;
  retryItem: (id: string) => Promise<boolean>;
  verifyItem: (id: string) => Promise<'posted' | 'open' | 'error'>;
  removeItem: (id: string) => void;
  clearAll: () => void;
  dismissSyncSummary: () => void;
}

export function buildOfflineQueueKey(
  tenantKey?: string | null,
  userKey?: string | null,
): string {
  const t = tenantKey?.trim() || 'default';
  const u = userKey?.trim() || 'anon';
  return `pzd-pda-offline-queue::${t}::${u}`;
}

export function getActiveOfflineQueueScopeKey(): string {
  const auth = usePdaAuthStore.getState();
  return buildOfflineQueueKey(
    auth.activeTenantId ?? auth.user?.tenantId ?? auth.tenantCode,
    auth.user?.id ?? auth.user?.account,
  );
}

function readQueueFromStorage(scopeKey: string): PdaOfflineQueueItem[] {
  if (typeof window === 'undefined' || !window.localStorage) {
    return [];
  }
  try {
    const raw = window.localStorage.getItem(scopeKey);
    if (!raw) {
      return [];
    }
    const parsed = JSON.parse(raw) as unknown;
    if (!Array.isArray(parsed)) {
      return [];
    }
    return parsed
      .filter((item): item is PdaOfflineQueueItem => Boolean(item && typeof item === 'object'))
      .map((item) => ({
        ...item,
        status:
          item.status === 'failed' || item.status === 'uncertain' ? item.status : 'pending',
        statusVerified: Boolean(item.statusVerified),
      }));
  } catch {
    return [];
  }
}

function writeQueueToStorage(scopeKey: string, items: PdaOfflineQueueItem[]): void {
  if (typeof window === 'undefined' || !window.localStorage) {
    return;
  }
  try {
    if (items.length === 0) {
      window.localStorage.removeItem(scopeKey);
    } else {
      window.localStorage.setItem(scopeKey, JSON.stringify(items));
    }
  } catch {
    // Ignore storage quota or private mode failures
  }
}

function isPlainRecord(val: unknown): val is Record<string, unknown> {
  return Boolean(val && typeof val === 'object' && !Array.isArray(val));
}

function resolveLineMaterialLabel(
  line: Record<string, unknown>,
  meta?: PdaOfflineLineMeta,
  fallbackIndex = 0,
): string {
  const code = meta?.materialCode?.trim() || (typeof line.materialCode === 'string' ? line.materialCode.trim() : '');
  const name = meta?.materialName?.trim() || (typeof line.materialName === 'string' ? line.materialName.trim() : '');
  if (code && name) return `${code} · ${name}`;
  if (name) return name;
  if (code) return code;
  if (meta?.label?.trim()) return meta.label.trim();
  if (meta?.barcodeCode?.trim()) return `条码 ${meta.barcodeCode.trim()}`;
  const matId = typeof line.materialId === 'string' || typeof line.materialId === 'number'
    ? String(line.materialId)
    : '';
  return matId ? `物料 #${matId}` : `第 ${fallbackIndex + 1} 行`;
}

/**
 * 从队列任务中提取可读的物料上下文标签列表（供抽屉与报错区块展示）。
 */
export function getQueueItemMaterialTags(item: PdaOfflineQueueItem): string[] {
  const metaList = Array.isArray(item.lineMeta) ? item.lineMeta : [];
  const tags: string[] = [];
  if (metaList.length > 0) {
    for (const meta of metaList) {
      const codeName = [meta.materialCode, meta.materialName].filter(Boolean).join(' ').trim();
      const base = codeName || meta.label || (meta.materialId ? `物料 #${meta.materialId}` : '');
      if (!base) continue;
      const lot = meta.lotNo?.trim() ? `批次 ${meta.lotNo.trim()}` : '';
      const qty = typeof meta.qty === 'number' ? `×${meta.qty}` : '';
      tags.push([base, lot, qty].filter(Boolean).join(' · '));
    }
    if (tags.length > 0) {
      return tags;
    }
  }

  if (!isPlainRecord(item.body)) return [];
  const payload = isPlainRecord(item.body.payload) ? item.body.payload : null;
  const rawLines = Array.isArray(item.body.lines)
    ? item.body.lines
    : payload && Array.isArray(payload.lines)
      ? payload.lines
      : [];

  rawLines.forEach((raw, idx) => {
    if (!isPlainRecord(raw)) return;
    const base = resolveLineMaterialLabel(raw, undefined, idx);
    const lot = typeof raw.lotNo === 'string' && raw.lotNo.trim() ? `批次 ${raw.lotNo.trim()}` : '';
    const qtyVal = typeof raw.qty === 'number' ? raw.qty : typeof raw.firstCountQty === 'number' ? raw.firstCountQty : undefined;
    const qty = qtyVal !== undefined ? `×${qtyVal}` : '';
    tags.push([base, lot, qty].filter(Boolean).join(' · '));
  });
  return tags;
}

/**
 * 解析离线任务请求体为可交互修改的草稿模型。
 */
export function extractEditableQueueDraft(item: PdaOfflineQueueItem): EditableQueueDraft | null {
  if (!isPlainRecord(item.body)) return null;
  const body = item.body;
  const metaList = Array.isArray(item.lineMeta) ? item.lineMeta : [];

  if (item.endpoint.includes('/stocktake/') && Array.isArray(body.lines)) {
    const lines: EditableQueueLineDraft[] = body.lines
      .filter(isPlainRecord)
      .map((line, index) => ({
        index,
        label: resolveLineMaterialLabel(line, metaList[index], index),
        materialCode: metaList[index]?.materialCode,
        materialName: metaList[index]?.materialName,
        firstCountQty:
          typeof line.firstCountQty === 'number'
            ? line.firstCountQty
            : typeof line.recountQty === 'number'
              ? line.recountQty
              : 0,
        diffReason: typeof line.diffReason === 'string' ? line.diffReason : '',
      }));
    return {
      kind: 'stocktake',
      lines,
      noteLabel: '盘点备注',
      noteValue:
        typeof body.remark === 'string'
          ? body.remark
          : typeof body.diffReason === 'string'
            ? body.diffReason
            : '',
    };
  }

  if (item.endpoint.includes('/pur_iqc/') && Array.isArray(body.lines)) {
    const lines: EditableQueueLineDraft[] = body.lines
      .filter(isPlainRecord)
      .map((line, index) => ({
        index,
        label: resolveLineMaterialLabel(line, metaList[index], index),
        materialCode: metaList[index]?.materialCode,
        materialName: metaList[index]?.materialName,
        qualifiedQty: typeof line.qualifiedQty === 'number' ? line.qualifiedQty : 0,
        unqualifiedQty: typeof line.unqualifiedQty === 'number' ? line.unqualifiedQty : 0,
      }));
    return {
      kind: 'iqc',
      lines,
      noteLabel: '检验备注',
      noteValue: typeof body.remark === 'string' ? body.remark : '',
    };
  }

  if (Array.isArray(body.lines) && body.lines.length > 0) {
    const lines: EditableQueueLineDraft[] = body.lines
      .filter(isPlainRecord)
      .map((line, index) => ({
        index,
        label: resolveLineMaterialLabel(line, metaList[index], index),
        materialCode: metaList[index]?.materialCode,
        materialName: metaList[index]?.materialName,
        lotNo: typeof line.lotNo === 'string' ? line.lotNo : metaList[index]?.lotNo ?? '',
        qty: typeof line.qty === 'number' ? line.qty : 1,
        barcodeCode: metaList[index]?.barcodeCode,
      }));
    return {
      kind: 'standard_lines',
      lines,
      noteLabel: '备注',
      noteValue: typeof body.remark === 'string' ? body.remark : '',
    };
  }

  if (isPlainRecord(body.payload)) {
    const payload = body.payload;
    const rawLines = Array.isArray(payload.lines) ? payload.lines.filter(isPlainRecord) : [];
    const rawBarcodes = Array.isArray(payload.barcodes) ? payload.barcodes.filter(isPlainRecord) : [];
    if (rawLines.length > 0 || rawBarcodes.length > 0) {
      const sourceArr = rawLines.length > 0 ? rawLines : rawBarcodes;
      const lines: EditableQueueLineDraft[] = sourceArr.map((line, index) => ({
        index,
        label: resolveLineMaterialLabel(line, metaList[index], index),
        materialCode: metaList[index]?.materialCode,
        materialName: metaList[index]?.materialName,
        lotNo: typeof line.lotNo === 'string' ? line.lotNo : metaList[index]?.lotNo ?? '',
        qty: typeof line.qty === 'number' ? line.qty : 1,
        barcodeCode:
          (typeof line.barcodeCode === 'string' ? line.barcodeCode : undefined) ??
          metaList[index]?.barcodeCode,
      }));
      return {
        kind: 'action_lines',
        lines,
        noteLabel: '作业说明/原因',
        noteValue:
          typeof body.reason === 'string'
            ? body.reason
            : typeof body.overrideReason === 'string'
              ? body.overrideReason
              : '',
      };
    }
  }

  return null;
}

/**
 * 将编辑后的草稿写回队列任务 body 与 lineMeta（联动更新 lines 与 barcodes）。
 */
export function applyEditableQueueDraft(
  item: PdaOfflineQueueItem,
  draft: EditableQueueDraft,
): { body: unknown; summary: string; lineMeta?: PdaOfflineLineMeta[] } {
  const prevBody = isPlainRecord(item.body) ? { ...item.body } : {};
  const prevMeta = Array.isArray(item.lineMeta) ? item.lineMeta : [];
  const nextNote = draft.noteValue?.trim() ? draft.noteValue.trim() : undefined;

  if (draft.kind === 'stocktake' && Array.isArray(prevBody.lines)) {
    const linesMap = new Map(draft.lines.map((d) => [d.index, d]));
    const nextLines = prevBody.lines.map((raw, idx) => {
      if (!isPlainRecord(raw)) return raw;
      const edited = linesMap.get(idx);
      if (!edited) return raw;
      const qtyVal = edited.firstCountQty ?? raw.firstCountQty ?? raw.recountQty;
      const isRecount = raw.firstCountQty === undefined && raw.recountQty !== undefined;
      return {
        ...raw,
        ...(isRecount ? { recountQty: qtyVal } : { firstCountQty: qtyVal }),
        ...(edited.diffReason?.trim() ? { diffReason: edited.diffReason.trim() } : { diffReason: undefined }),
      };
    });
    const nextMeta = prevMeta.map((m, idx) => {
      const edited = linesMap.get(idx);
      return edited ? { ...m, qty: edited.firstCountQty ?? m.qty } : m;
    });
    const prefix = item.summary.split(' · ')[0] ?? item.actionLabel;
    const isDiffReasonRoot =
      typeof prevBody.diffReason === 'string' && prevBody.remark === undefined;
    return {
      body: {
        ...prevBody,
        lines: nextLines,
        ...(isDiffReasonRoot ? { diffReason: nextNote } : { remark: nextNote }),
      },
      summary: `${prefix} · ${nextLines.length} 行实盘（已修改）`,
      lineMeta: nextMeta.length > 0 ? nextMeta : item.lineMeta,
    };
  }

  if (draft.kind === 'iqc' && Array.isArray(prevBody.lines)) {
    const linesMap = new Map(draft.lines.map((d) => [d.index, d]));
    const nextLines = prevBody.lines.map((raw, idx) => {
      if (!isPlainRecord(raw)) return raw;
      const edited = linesMap.get(idx);
      if (!edited) return raw;
      return {
        ...raw,
        qualifiedQty: edited.qualifiedQty ?? raw.qualifiedQty,
        unqualifiedQty: edited.unqualifiedQty ?? raw.unqualifiedQty,
      };
    });
    const prefix = item.summary.split(' · ')[0] ?? item.actionLabel;
    return {
      body: { ...prevBody, lines: nextLines, remark: nextNote },
      summary: `${prefix} · ${nextLines.length} 行（已修改）`,
      lineMeta: item.lineMeta,
    };
  }

  const keptIndexes = new Set(draft.lines.map((d) => d.index));
  const editedByIdx = new Map(draft.lines.map((d) => [d.index, d]));
  const nextMeta: PdaOfflineLineMeta[] = draft.lines.map((d) => ({
    ...(prevMeta[d.index] ?? {}),
    materialCode: d.materialCode ?? prevMeta[d.index]?.materialCode,
    materialName: d.materialName ?? prevMeta[d.index]?.materialName,
    lotNo: d.lotNo?.trim() || undefined,
    qty: d.qty,
    barcodeCode: d.barcodeCode ?? prevMeta[d.index]?.barcodeCode,
    label: d.label,
  }));

  if (draft.kind === 'standard_lines' && Array.isArray(prevBody.lines)) {
    const origLines = prevBody.lines.filter(isPlainRecord);
    const nextLines: Record<string, unknown>[] = [];
    const oldIdxToNewSort = new Map<number, number>();

    prevBody.lines.forEach((raw, idx) => {
      if (!keptIndexes.has(idx) || !isPlainRecord(raw)) return;
      const edited = editedByIdx.get(idx)!;
      const nextLot = edited.lotNo?.trim() ? edited.lotNo.trim() : undefined;
      nextLines.push({
        ...raw,
        qty: edited.qty ?? raw.qty,
        ...(nextLot !== undefined ? { lotNo: nextLot } : { lotNo: undefined }),
      });
      oldIdxToNewSort.set(idx + 1, nextLines.length);
    });

    let nextBarcodes = Array.isArray(prevBody.barcodes) ? prevBody.barcodes : undefined;
    if (nextBarcodes) {
      const barcodesByLineSort = new Map<number, number[]>();
      nextBarcodes.forEach((bc, bIdx) => {
        if (!isPlainRecord(bc)) return;
        const ls = typeof bc.lineSort === 'number' ? bc.lineSort : -1;
        if (ls > 0) {
          const arr = barcodesByLineSort.get(ls) ?? [];
          arr.push(bIdx);
          barcodesByLineSort.set(ls, arr);
        }
      });

      if (barcodesByLineSort.size > 0) {
        nextBarcodes = nextBarcodes
          .map((bc): Record<string, unknown> | null => {
            if (!isPlainRecord(bc)) return null;
            const origSort = typeof bc.lineSort === 'number' ? bc.lineSort : -1;
            const newSort = oldIdxToNewSort.get(origSort);
            if (!newSort) return null;
            const edited = editedByIdx.get(origSort - 1);
            const siblingCount = barcodesByLineSort.get(origSort)?.length ?? 0;
            const nextLot = edited?.lotNo?.trim() ? edited.lotNo.trim() : undefined;
            return {
              ...bc,
              lineSort: newSort,
              ...(nextLot !== undefined ? { lotNo: nextLot } : {}),
              ...(siblingCount === 1 && edited?.qty !== undefined ? { qty: edited.qty } : {}),
            };
          })
          .filter((x): x is Record<string, unknown> => x !== null);
      } else if (nextBarcodes.length === origLines.length) {
        nextBarcodes = nextBarcodes
          .map((bc, idx): Record<string, unknown> | null => {
            if (!keptIndexes.has(idx) || !isPlainRecord(bc)) return null;
            const edited = editedByIdx.get(idx)!;
            return { ...bc, qty: edited.qty ?? bc.qty };
          })
          .filter((x): x is Record<string, unknown> => x !== null);
      } else {
        const keptMatIds = new Set(
          origLines
            .filter((_, idx) => keptIndexes.has(idx))
            .map((l) => String(l.materialId ?? '')),
        );
        nextBarcodes = nextBarcodes.filter(
          (bc) => isPlainRecord(bc) && (!bc.materialId || keptMatIds.has(String(bc.materialId))),
        );
      }
    }

    const prefix = item.summary.split(' · ')[0] ?? item.actionLabel;
    return {
      body: {
        ...prevBody,
        lines: nextLines,
        ...(nextBarcodes !== undefined ? { barcodes: nextBarcodes } : {}),
        ...(nextNote !== undefined ? { remark: nextNote } : {}),
      },
      summary: `${prefix} · ${nextLines.length} 条明细（已修改）`,
      lineMeta: nextMeta,
    };
  }

  if (draft.kind === 'action_lines' && isPlainRecord(prevBody.payload)) {
    const prevPayload = { ...prevBody.payload };
    const nextPayload: Record<string, unknown> = { ...prevPayload };

    if (Array.isArray(prevPayload.lines) && prevPayload.lines.length > 0) {
      nextPayload.lines = prevPayload.lines
        .map((raw, idx): Record<string, unknown> | null => {
          if (!keptIndexes.has(idx) || !isPlainRecord(raw)) return null;
          const edited = editedByIdx.get(idx)!;
          const nextLot = edited.lotNo?.trim() ? edited.lotNo.trim() : undefined;
          return {
            ...raw,
            qty: edited.qty ?? raw.qty,
            ...(nextLot !== undefined ? { lotNo: nextLot } : { lotNo: undefined }),
          };
        })
        .filter((x): x is Record<string, unknown> => x !== null);
    }

    if (Array.isArray(prevPayload.barcodes) && prevPayload.barcodes.length > 0) {
      const payloadLinesLen = Array.isArray(prevPayload.lines) ? prevPayload.lines.length : 0;
      if (payloadLinesLen === 0 || prevPayload.barcodes.length === payloadLinesLen) {
        nextPayload.barcodes = prevPayload.barcodes
          .map((bc, idx): Record<string, unknown> | null => {
            if (!keptIndexes.has(idx) || !isPlainRecord(bc)) return null;
            const edited = editedByIdx.get(idx)!;
            return { ...bc, qty: edited.qty ?? bc.qty };
          })
          .filter((x): x is Record<string, unknown> => x !== null);
      } else if (draft.lines.length === 1 && prevPayload.barcodes.length === 1 && isPlainRecord(prevPayload.barcodes[0])) {
        nextPayload.barcodes = [
          { ...prevPayload.barcodes[0], qty: draft.lines[0].qty ?? prevPayload.barcodes[0].qty },
        ];
      }
    }

    const prefix = item.summary.split(' · ')[0] ?? item.actionLabel;
    return {
      body: {
        ...prevBody,
        ...(nextNote !== undefined ? { reason: nextNote } : {}),
        payload: nextPayload,
      },
      summary: `${prefix} · ${draft.lines.length} 条明细（已修改）`,
      lineMeta: nextMeta,
    };
  }

  return { body: item.body, summary: item.summary, lineMeta: item.lineMeta };
}

function extractQueueErrorMessage(err: unknown): string {
  const raw =
    err instanceof Error && err.message.trim()
      ? err.message.trim()
      : typeof err === 'string' && err.trim()
        ? err.trim()
        : '离线同步失败，请稍后重试';
  if (/timeout|econnaborted|network error|ERR_NETWORK/i.test(raw)) {
    return '提交超时，服务端可能已过账';
  }
  return raw;
}

async function replayQueueItem(item: PdaOfflineQueueItem): Promise<unknown> {
  const headers = { 'Idempotency-Key': item.idempotencyKey };
  if (item.method === 'PUT') {
    return pdaHttpClient.put(item.endpoint, item.body, { headers });
  }
  return pdaHttpClient.post(item.endpoint, item.body, { headers });
}

let activeSyncPromise: Promise<{ succeeded: number; failed: number }> | null = null;
const initialScopeKey = getActiveOfflineQueueScopeKey();

export const usePdaOfflineQueueStore = create<PdaOfflineQueueStoreState>((set, get) => {
  const syncScopeState = () => {
    const scopeKey = getActiveOfflineQueueScopeKey();
    const current = get();
    const stored = readQueueFromStorage(scopeKey);
    const sameScope = current.scopeKey === scopeKey;
    const sameData =
      sameScope && JSON.stringify(current.items) === JSON.stringify(stored);
    if (!sameData) {
      set({
        scopeKey,
        items: stored,
        ...(sameScope ? {} : { lastSyncSummary: null }),
      });
    }
    return scopeKey;
  };

  const commitItems = (scopeKey: string, nextItems: PdaOfflineQueueItem[]) => {
    writeQueueToStorage(scopeKey, nextItems);
    set({ scopeKey, items: nextItems });
  };

  return {
    scopeKey: initialScopeKey,
    items: readQueueFromStorage(initialScopeKey),
    syncing: false,
    lastSyncSummary: null,

    refreshScope: () => {
      syncScopeState();
    },

    enqueue: (input) => {
      const scopeKey = syncScopeState();
      const item: PdaOfflineQueueItem = {
        id: input.id ?? createIdempotencyKey(),
        idempotencyKey: input.idempotencyKey ?? createIdempotencyKey(),
        actionLabel: input.actionLabel,
        summary: input.summary,
        method: input.method,
        endpoint: input.endpoint,
        body: input.body,
        lineMeta: input.lineMeta,
        createdAt: input.createdAt ?? new Date().toISOString(),
        status: 'pending',
      };
      const nextItems = [...get().items, item];
      commitItems(scopeKey, nextItems);
      return item;
    },

    updateItem: (id, patch) => {
      const scopeKey = syncScopeState();
      const target = get().items.find((item) => item.id === id);
      if (!target || target.status === 'syncing') {
        return null;
      }

      const updated: PdaOfflineQueueItem = {
        ...target,
        idempotencyKey:
          patch.resetIdempotencyKey === false
            ? target.idempotencyKey
            : createIdempotencyKey(),
        body: patch.body,
        summary: patch.summary ?? target.summary,
        lineMeta: patch.lineMeta ?? target.lineMeta,
        status: 'pending',
        errorMessage: undefined,
      };
      commitItems(
        scopeKey,
        get().items.map((item) => (item.id === id ? updated : item)),
      );
      return updated;
    },

    removeItem: (id) => {
      const scopeKey = syncScopeState();
      const nextItems = get().items.filter((item) => item.id !== id);
      commitItems(scopeKey, nextItems);
    },

    clearAll: () => {
      const scopeKey = syncScopeState();
      writeQueueToStorage(scopeKey, []);
      set({ scopeKey, items: [], lastSyncSummary: null });
    },

    dismissSyncSummary: () => {
      set({ lastSyncSummary: null });
    },

    verifyItem: async (id) => {
      const scopeKey = syncScopeState();
      const target = get().items.find((item) => item.id === id);
      if (!target) {
        return 'error';
      }
      try {
        const status = await pdaApi.getRequestStatus(target.idempotencyKey);
        if (status.found) {
          const docNo = extractSubmitDocNo(status.result);
          const syncedAt = new Date().toISOString();
          commitItems(
            scopeKey,
            get().items.filter((item) => item.id !== id),
          );
          set({
            lastSyncSummary: {
              succeeded: 1,
              failed: 0,
              syncedAt,
              lastDocNo: docNo,
              docNos: docNo ? [docNo] : [],
              succeededItems: [
                { id: target.id, actionLabel: target.actionLabel, docNo, syncedAt },
              ],
              message: docNo ? `已过账 ${docNo}` : '已过账',
            },
          });
          return 'posted';
        }
        commitItems(
          scopeKey,
          get().items.map((item) =>
            item.id === id ? { ...item, status: 'uncertain', statusVerified: true } : item,
          ),
        );
        return 'open';
      } catch (err) {
        const errorMessage = extractQueueErrorMessage(err);
        commitItems(
          scopeKey,
          get().items.map((item) =>
            item.id === id ? { ...item, errorMessage } : item,
          ),
        );
        return 'error';
      }
    },

    retryItem: async (id) => {
      const scopeKey = syncScopeState();
      const target = get().items.find((item) => item.id === id);
      if (!target || target.status === 'syncing') {
        return false;
      }
      if (target.status === 'uncertain' && !target.statusVerified) {
        return false;
      }

      commitItems(
        scopeKey,
        get().items.map((item) =>
          item.id === id ? { ...item, status: 'syncing', errorMessage: undefined } : item,
        ),
      );
      set({ syncing: true });

      try {
        const res = await replayQueueItem(target);
        const docNo = extractSubmitDocNo(res);
        const syncedAt = new Date().toISOString();
        commitItems(
          scopeKey,
          get().items.filter((item) => item.id !== id),
        );
        set({
          syncing: false,
          lastSyncSummary: {
            succeeded: 1,
            failed: 0,
            syncedAt,
            lastDocNo: docNo,
            docNos: docNo ? [docNo] : [],
            succeededItems: [
              {
                id: target.id,
                actionLabel: target.actionLabel,
                docNo,
                syncedAt,
              },
            ],
            message: docNo
              ? `已同步「${target.actionLabel}」，生成单号：${docNo}`
              : `已同步「${target.actionLabel}」`,
          },
        });
        return true;
      } catch (err) {
        const errorMessage = extractQueueErrorMessage(err);
        const nextStatus: OfflineQueueItemStatus = isTimeoutOrNetworkError(err) ? 'uncertain' : 'failed';
        commitItems(
          scopeKey,
          get().items.map((item) =>
            item.id === id
              ? { ...item, status: nextStatus, statusVerified: false, errorMessage }
              : item,
          ),
        );
        set({
          syncing: false,
          lastSyncSummary: {
            succeeded: 0,
            failed: 1,
            syncedAt: new Date().toISOString(),
            message: `重试「${target.actionLabel}」失败：${errorMessage}`,
          },
        });
        return false;
      }
    },

    syncAll: async () => {
      if (activeSyncPromise) {
        return activeSyncPromise;
      }

      const run = async (): Promise<{ succeeded: number; failed: number }> => {
        const scopeKey = syncScopeState();
        const fifoIds = get()
          .items.filter((item) => item.status !== 'syncing')
          .map((item) => item.id);

        if (fifoIds.length === 0) {
          return { succeeded: 0, failed: 0 };
        }

        set({ syncing: true });
        let succeeded = 0;
        let failed = 0;
        let lastDocNo: string | null = null;
        const docNos: string[] = [];
        const succeededItems: PdaOfflineSyncResultItem[] = [];

        try {
          for (const id of fifoIds) {
            const current = get().items.find((item) => item.id === id);
            if (!current || (current.status === 'uncertain' && !current.statusVerified)) {
              continue;
            }

            commitItems(
              scopeKey,
              get().items.map((item) =>
                item.id === id
                  ? { ...item, status: 'syncing', errorMessage: undefined }
                  : item,
              ),
            );

            try {
              const res = await replayQueueItem(current);
              const docNo = extractSubmitDocNo(res);
              if (docNo) {
                lastDocNo = docNo;
                docNos.push(docNo);
              }
              succeededItems.push({
                id: current.id,
                actionLabel: current.actionLabel,
                docNo,
                syncedAt: new Date().toISOString(),
              });
              commitItems(
                scopeKey,
                get().items.filter((item) => item.id !== id),
              );
              succeeded += 1;
            } catch (err) {
              const errorMessage = extractQueueErrorMessage(err);
              const nextStatus: OfflineQueueItemStatus = isTimeoutOrNetworkError(err) ? 'uncertain' : 'failed';
              commitItems(
                scopeKey,
                get().items.map((item) =>
                  item.id === id
                    ? { ...item, status: nextStatus, statusVerified: false, errorMessage }
                    : item,
                ),
              );
              failed += 1;
            }
          }

          if (succeeded > 0 || failed > 0) {
            const docNoSuffix = docNos.length > 0 ? `，单号：${docNos.join('、')}` : '';
            set({
              lastSyncSummary: {
                succeeded,
                failed,
                syncedAt: new Date().toISOString(),
                lastDocNo,
                docNos,
                succeededItems,
                message:
                  failed === 0
                    ? `离线队列已同步完成（${succeeded} 条成功${docNoSuffix}）`
                    : `离线队列同步完成：${succeeded} 条成功${docNoSuffix}，${failed} 条失败`,
              },
            });
          }

          return { succeeded, failed };
        } finally {
          set({ syncing: false });
          activeSyncPromise = null;
        }
      };

      activeSyncPromise = run();
      return activeSyncPromise;
    },
  };
});

usePdaAuthStore.subscribe(() => {
  const nextScope = getActiveOfflineQueueScopeKey();
  const state = usePdaOfflineQueueStore.getState();
  if (state.scopeKey !== nextScope) {
    usePdaOfflineQueueStore.setState({
      scopeKey: nextScope,
      items: readQueueFromStorage(nextScope),
      lastSyncSummary: null,
    });
  }
});

if (typeof window !== 'undefined') {
  const w = window as Window & { __pdaOfflineQueueOnlineInstalled?: boolean };
  if (!w.__pdaOfflineQueueOnlineInstalled) {
    w.__pdaOfflineQueueOnlineInstalled = true;
    window.addEventListener('online', () => {
      usePdaAuthStore.getState().setOnline(true);
      usePdaOfflineQueueStore.getState().refreshScope();
    });
  }
}
