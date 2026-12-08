import { useCallback, useState } from 'react';
import { create } from 'zustand';
import { createJSONStorage, persist } from 'zustand/middleware';
import { ApiClientError } from '@shared/api/client';
import { errorDialog, uncertainDialog } from '@/ui/feedbackApi';
import { pdaApi } from './pdaHttp';
import type { PdaRequestStatusDto } from './pdaTypes';

export type PdaSubmitPhase =
  | 'idle'
  | 'submitting'
  | 'pending_confirm'
  | 'success'
  | 'error';

export interface PdaPendingRecord {
  idempotencyKey: string;
  actionLabel: string;
  createdAt: string;
  notFoundConfirmed: boolean;
  lastCheckedMessage?: string | null;
}

interface PdaPendingStoreState {
  pending: PdaPendingRecord | null;
  lastConfirmedResult: unknown | null;
  querying: boolean;
  setPending: (record: PdaPendingRecord) => void;
  markNotFound: (message: string) => void;
  markConfirmedSuccess: (result: unknown) => void;
  setQuerying: (querying: boolean) => void;
  clearPending: () => void;
}

export const usePdaPendingSubmitStore = create<PdaPendingStoreState>()(
  persist(
    (set) => ({
      pending: null,
      lastConfirmedResult: null,
      querying: false,

      setPending: (record) =>
        set({
          pending: record,
          lastConfirmedResult: null,
        }),

      markNotFound: (message) =>
        set((state) => ({
          pending: state.pending
            ? {
                ...state.pending,
                notFoundConfirmed: true,
                lastCheckedMessage: message,
              }
            : null,
        })),

      markConfirmedSuccess: (result) =>
        set({
          pending: null,
          lastConfirmedResult: result,
        }),

      setQuerying: (querying) => set({ querying }),

      clearPending: () =>
        set({
          pending: null,
          lastConfirmedResult: null,
          querying: false,
        }),
    }),
    {
      name: 'pzd-pda-pending-submit',
      storage: createJSONStorage(() => localStorage),
      partialize: (state) => ({
        pending: state.pending,
      }),
    },
  ),
);

export function createIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

/**
 * 判断错误是否为网络超时或无 HTTP 响应（如 ECONNABORTED / ERR_NETWORK / 无 status）。
 * 只有这类未知结果错误才会进入 `pending_confirm`，绝不自动重发。
 */
export function isTimeoutOrNetworkError(error: unknown): boolean {
  if (!error || typeof error !== 'object') {
    return false;
  }

  const record = error as {
    code?: unknown;
    httpStatus?: unknown;
    message?: unknown;
    response?: unknown;
    raw?: { code?: unknown; message?: unknown } | unknown;
  };

  const rawCode =
    record.raw && typeof record.raw === 'object'
      ? (record.raw as { code?: unknown }).code
      : undefined;

  if (
    record.code === 'ECONNABORTED' ||
    record.code === 'ERR_NETWORK' ||
    rawCode === 'ECONNABORTED' ||
    rawCode === 'ERR_NETWORK'
  ) {
    return true;
  }

  if (error instanceof ApiClientError && error.httpStatus === undefined) {
    return true;
  }

  if (record.code === -1 && record.httpStatus === undefined && !record.response) {
    return true;
  }

  const msg = typeof record.message === 'string' ? record.message.toLowerCase() : '';
  return (
    record.httpStatus === undefined &&
    (msg.includes('timeout') || msg.includes('network error') || msg.includes('超时'))
  );
}

function extractErrorMessage(error: unknown): string {
  if (error instanceof Error && error.message.trim()) {
    return error.message;
  }
  if (typeof error === 'string' && error.trim()) {
    return error;
  }
  return '作业提交失败，请检查数据后重试';
}

export function extractSubmitDocNo(res: unknown): string | null {
  if (!res || typeof res !== 'object') {
    return null;
  }
  const r = res as Record<string, unknown>;
  const data = r.data && typeof r.data === 'object' ? (r.data as Record<string, unknown>) : null;
  const result =
    r.result && typeof r.result === 'object' ? (r.result as Record<string, unknown>) : null;
  const document =
    r.document && typeof r.document === 'object' ? (r.document as Record<string, unknown>) : null;
  const dataDoc =
    data?.document && typeof data.document === 'object'
      ? (data.document as Record<string, unknown>)
      : null;
  const resultDoc =
    result?.document && typeof result.document === 'object'
      ? (result.document as Record<string, unknown>)
      : null;

  const docExtra =
    document?.extraFields && typeof document.extraFields === 'object'
      ? (document.extraFields as Record<string, unknown>)
      : null;
  const dataDocExtra =
    dataDoc?.extraFields && typeof dataDoc.extraFields === 'object'
      ? (dataDoc.extraFields as Record<string, unknown>)
      : null;

  const candidates: unknown[] = [
    r.docNo,
    r.doc_no,
    r.diffDocNo,
    document?.docNo,
    document?.doc_no,
    docExtra?.diff_doc_no,
    dataDoc?.docNo,
    dataDoc?.doc_no,
    dataDocExtra?.diff_doc_no,
    data?.docNo,
    data?.doc_no,
    data?.diffDocNo,
    resultDoc?.docNo,
    result?.docNo,
    data?.reportNo,
    data?.callNo,
    data?.taskNo,
    data?.pickNo,
  ];
  for (const c of candidates) {
    if (typeof c === 'string' && c.trim().length > 0) {
      return c.trim();
    }
  }
  return null;
}

export interface UsePdaSubmitOptions {
  actionLabel?: string;
}

export interface SubmitOutcome<T> {
  ok: boolean;
  data?: T;
  pendingConfirm?: boolean;
  error?: string;
}

export function usePdaSubmit<T = unknown>(options?: UsePdaSubmitOptions) {
  const [status, setStatus] = useState<PdaSubmitPhase>(() =>
    usePdaPendingSubmitStore.getState().pending ? 'pending_confirm' : 'idle',
  );
  const [idempotencyKey, setIdempotencyKey] = useState<string | null>(
    () => usePdaPendingSubmitStore.getState().pending?.idempotencyKey ?? null,
  );
  const [result, setResult] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [queryMessage, setQueryMessage] = useState<string | null>(null);
  const [notFoundConfirmed, setNotFoundConfirmed] = useState<boolean>(
    () => usePdaPendingSubmitStore.getState().pending?.notFoundConfirmed ?? false,
  );
  const [confirmedFromQuery, setConfirmedFromQuery] = useState(false);

  const globalPending = usePdaPendingSubmitStore((s) => s.pending);
  const globalLastConfirmedResult = usePdaPendingSubmitStore((s) => s.lastConfirmedResult);
  const setGlobalPending = usePdaPendingSubmitStore((s) => s.setPending);
  const markGlobalNotFound = usePdaPendingSubmitStore((s) => s.markNotFound);
  const markGlobalSuccess = usePdaPendingSubmitStore((s) => s.markConfirmedSuccess);
  const clearGlobalPending = usePdaPendingSubmitStore((s) => s.clearPending);
  const setGlobalQuerying = usePdaPendingSubmitStore((s) => s.setQuerying);

  // 顶部全局横幅也能触发“查询提交结果”或重置，该路径只写全局 store。
  // 这里在渲染期把横幅造成的全局状态变化派生进 footer 呈现状态（与 effectiveStatus 同一模式），
  // 避免横幅已成功/已重置而按钮仍锁定；不用 effect 同步写本地 state（react-hooks/set-state-in-effect）。
  const bannerResolved = !globalPending && status === 'pending_confirm';
  const bannerSucceeded = bannerResolved && globalLastConfirmedResult !== null;
  const bannerReset = bannerResolved && !bannerSucceeded;

  const effectiveStatus: PdaSubmitPhase =
    globalPending && status !== 'submitting'
      ? 'pending_confirm'
      : bannerSucceeded
        ? 'success'
        : bannerReset
          ? 'idle'
          : status;
  const effectiveKey = globalPending?.idempotencyKey ?? (bannerReset ? null : idempotencyKey);
  const effectiveResult = bannerSucceeded ? (globalLastConfirmedResult as T) : result;
  const effectiveNotFound = globalPending?.notFoundConfirmed ?? (bannerResolved ? false : notFoundConfirmed);
  const effectiveError = bannerReset ? null : error;
  const effectiveQueryMessage = bannerSucceeded
    ? '服务端已成功处理该笔作业，已呈现首次提交结果'
    : queryMessage;
  const effectiveConfirmedFromQuery = confirmedFromQuery || bannerSucceeded;
  const isLocked = effectiveStatus === 'submitting' || effectiveStatus === 'pending_confirm';

  const submit = useCallback(
    async (submitFn: (key: string) => Promise<T>, label?: string): Promise<SubmitOutcome<T>> => {
      // 锁定判定只看全局 store：本地 pending_confirm 总是与全局 pending 同时产生，
      // 横幅查询/重置解除全局 pending 后必须能再次提交（本地状态残留不构成锁定）。
      if (usePdaPendingSubmitStore.getState().pending) {
        const msg = '存在待确认的超时提交，已锁定提交按钮，请先查询提交结果';
        setError(msg);
        setStatus('pending_confirm');
        return { ok: false, pendingConfirm: true, error: msg };
      }

      if (typeof navigator !== 'undefined' && navigator.onLine === false) {
        const offlineMsg = '当前处于离线状态，不能提交作业';
        setStatus('error');
        setError(offlineMsg);
        return { ok: false, error: offlineMsg };
      }

      const key = createIdempotencyKey();
      setIdempotencyKey(key);
      setStatus('submitting');
      setError(null);
      setQueryMessage(null);
      setNotFoundConfirmed(false);
      setConfirmedFromQuery(false);

      try {
        const res = await submitFn(key);
        setResult(res);
        setStatus('success');
        return { ok: true, data: res };
      } catch (err) {
        if (isTimeoutOrNetworkError(err)) {
          const pendingRecord: PdaPendingRecord = {
            idempotencyKey: key,
            actionLabel: label ?? options?.actionLabel ?? 'PDA 作业提交',
            createdAt: new Date().toISOString(),
            notFoundConfirmed: false,
          };
          setGlobalPending(pendingRecord);
          setStatus('pending_confirm');
          const pendingText = '网络异常，提交结果待确认，请先返回核实单据状态避免重复过账';
          setError(pendingText);
          uncertainDialog();
          return { ok: false, pendingConfirm: true, error: '待确认' };
        }

        const msg = extractErrorMessage(err);
        setStatus('error');
        setError(msg);
        errorDialog(msg);
        return { ok: false, error: msg };
      }
    },
    [options?.actionLabel, setGlobalPending],
  );

  const queryResult = useCallback(async (): Promise<PdaRequestStatusDto<T> | null> => {
    const key = usePdaPendingSubmitStore.getState().pending?.idempotencyKey ?? idempotencyKey;
    if (!key) {
      return null;
    }

    setGlobalQuerying(true);
    setError(null);
    try {
      const res = await pdaApi.getRequestStatus<T>(key);
      if (res.found) {
        const resolvedResult = (res.result ?? null) as T;
        setResult(resolvedResult);
        setStatus('success');
        setConfirmedFromQuery(true);
        setNotFoundConfirmed(false);
        setQueryMessage('服务端已成功处理该笔作业，已呈现首次提交结果');
        markGlobalSuccess(resolvedResult);
      } else {
        const notFoundMsg = '服务端未收到该笔提交记录';
        setStatus('pending_confirm');
        setNotFoundConfirmed(true);
        setQueryMessage(notFoundMsg);
        markGlobalNotFound(notFoundMsg);
      }
      return res;
    } catch (err) {
      setError(extractErrorMessage(err));
      return null;
    } finally {
      setGlobalQuerying(false);
    }
  }, [idempotencyKey, markGlobalNotFound, markGlobalSuccess, setGlobalQuerying]);

  const confirmReset = useCallback(() => {
    clearGlobalPending();
    setStatus('idle');
    setIdempotencyKey(null);
    setError(null);
    setQueryMessage(null);
    setNotFoundConfirmed(false);
    setConfirmedFromQuery(false);
  }, [clearGlobalPending]);

  const clearFeedback = useCallback(() => {
    if (effectiveStatus === 'pending_confirm') {
      return;
    }
    setStatus('idle');
    setError(null);
    setQueryMessage(null);
  }, [effectiveStatus]);

  return {
    status: effectiveStatus,
    idempotencyKey: effectiveKey,
    result: effectiveResult,
    docNo: extractSubmitDocNo(effectiveResult),
    error: effectiveError,
    queryMessage: effectiveQueryMessage,
    notFoundConfirmed: effectiveNotFound,
    confirmedFromQuery: effectiveConfirmedFromQuery,
    isLocked,
    submit,
    queryResult,
    confirmReset,
    clearFeedback,
  };
}

export async function queryGlobalPendingSubmit(): Promise<PdaRequestStatusDto<unknown> | null> {
  const store = usePdaPendingSubmitStore.getState();
  const pending = store.pending;
  if (!pending) {
    return null;
  }
  store.setQuerying(true);
  try {
    const res = await pdaApi.getRequestStatus(pending.idempotencyKey);
    if (res.found) {
      store.markConfirmedSuccess(res.result ?? null);
    } else {
      store.markNotFound('服务端未收到该笔提交记录');
    }
    return res;
  } finally {
    usePdaPendingSubmitStore.getState().setQuerying(false);
  }
}
