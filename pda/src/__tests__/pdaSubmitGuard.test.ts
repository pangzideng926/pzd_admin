import { act, renderHook } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClientError } from '@shared/api/client';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import {
  isTimeoutOrNetworkError,
  usePdaPendingSubmitStore,
  usePdaSubmit,
} from '@/core/pdaSubmitGuard';

function setOnlineState(online: boolean) {
  Object.defineProperty(window.navigator, 'onLine', {
    configurable: true,
    value: online,
  });
}

describe('pdaSubmitGuard & pdaHttp', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaPendingSubmitStore.getState().clearPending();
    setOnlineState(true);
    vi.restoreAllMocks();
  });

  it('rejects submission when offline with exact Chinese error and never calls submitFn', async () => {
    setOnlineState(false);
    const submitFn = vi.fn();
    const { result } = renderHook(() => usePdaSubmit({ actionLabel: '采购入库' }));

    let outcome: Awaited<ReturnType<typeof result.current.submit>> | undefined;
    await act(async () => {
      outcome = await result.current.submit(submitFn);
    });

    expect(outcome?.ok).toBe(false);
    expect(outcome?.error).toBe('当前处于离线状态，不能提交作业');
    expect(submitFn).not.toHaveBeenCalled();
    expect(result.current.status).toBe('error');
    expect(result.current.error).toBe('当前处于离线状态，不能提交作业');
  });

  it('transitions to pending_confirm on timeout, locks duplicate submits, and resolves when found === true', async () => {
    const capturedKeys: string[] = [];
    const timeoutErr = new ApiClientError('timeout of 15000ms exceeded', -1, undefined, {
      code: 'ECONNABORTED',
    });
    expect(isTimeoutOrNetworkError(timeoutErr)).toBe(true);

    const submitFn = vi.fn(async (key: string) => {
      capturedKeys.push(key);
      throw timeoutErr;
    });

    const getStatusSpy = vi.spyOn(pdaApi, 'getRequestStatus').mockResolvedValueOnce({
      found: true,
      status: 'completed',
      idempotencyKey: 'will-match',
      result: { docNo: 'PR-20261201-0001' },
    });

    const { result } = renderHook(() => usePdaSubmit<{ docNo: string }>({ actionLabel: '采购入库' }));

    await act(async () => {
      await result.current.submit(submitFn);
    });

    expect(capturedKeys).toHaveLength(1);
    expect(capturedKeys[0]).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i,
    );
    expect(result.current.status).toBe('pending_confirm');
    expect(result.current.isLocked).toBe(true);
    expect(usePdaPendingSubmitStore.getState().pending?.idempotencyKey).toBe(capturedKeys[0]);

    // Attempting to submit again while pending_confirm MUST NOT auto-retransmit
    await act(async () => {
      const blocked = await result.current.submit(submitFn);
      expect(blocked.ok).toBe(false);
      expect(blocked.pendingConfirm).toBe(true);
    });
    expect(submitFn).toHaveBeenCalledTimes(1);

    // Manually query result
    await act(async () => {
      await result.current.queryResult();
    });

    expect(getStatusSpy).toHaveBeenCalledWith(capturedKeys[0]);
    expect(result.current.status).toBe('success');
    expect(result.current.confirmedFromQuery).toBe(true);
    expect(result.current.result).toEqual({ docNo: 'PR-20261201-0001' });
    expect(usePdaPendingSubmitStore.getState().pending).toBeNull();
  });

  it('handles found === false by showing not-found prompt and unlocking only after confirmReset', async () => {
    const errNetwork = new ApiClientError('Network Error', -1, undefined, {
      code: 'ERR_NETWORK',
    });
    const submitFn = vi.fn().mockRejectedValue(errNetwork);

    vi.spyOn(pdaApi, 'getRequestStatus').mockResolvedValueOnce({
      found: false,
      status: 'not_found',
      idempotencyKey: 'k',
      message: '服务端未收到该笔提交记录',
    });

    const { result } = renderHook(() => usePdaSubmit({ actionLabel: '调拨调出' }));

    await act(async () => {
      await result.current.submit(submitFn);
    });
    expect(result.current.status).toBe('pending_confirm');

    await act(async () => {
      await result.current.queryResult();
    });

    expect(result.current.status).toBe('pending_confirm');
    expect(result.current.notFoundConfirmed).toBe(true);
    expect(result.current.queryMessage).toBe('服务端未收到该笔提交记录');
    expect(result.current.isLocked).toBe(true);

    act(() => {
      result.current.confirmReset();
    });

    expect(result.current.status).toBe('idle');
    expect(result.current.isLocked).toBe(false);
    expect(result.current.idempotencyKey).toBeNull();
  });

  it('treats HTTP 422 validation error as recoverable error instead of pending_confirm', async () => {
    const bizErr = new ApiClientError('条码已在未完成的单据中使用', 422, 422);
    expect(isTimeoutOrNetworkError(bizErr)).toBe(false);

    const { result } = renderHook(() => usePdaSubmit());
    await act(async () => {
      const outcome = await result.current.submit(async () => {
        throw bizErr;
      });
      expect(outcome.ok).toBe(false);
    });

    expect(result.current.status).toBe('error');
    expect(result.current.error).toBe('条码已在未完成的单据中使用');
    expect(result.current.isLocked).toBe(false);
  });

  it('sends client="app" on login and attaches Idempotency-Key header on write calls', async () => {
    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockResolvedValue({
      accessToken: 'at',
      refreshToken: 'rt',
    });

    await pdaApi.login({
      tenantCode: 'default',
      account: 'pda_user',
      password: '123',
    });
    expect(postSpy).toHaveBeenCalledWith('/auth/login', {
      tenantCode: 'default',
      account: 'pda_user',
      password: '123',
      client: 'app',
    });

    await pdaApi.submitDocument(
      'pur_receipt',
      { lines: [], barcodes: [], submitAndExecute: true },
      'idem-key-123',
    );
    expect(postSpy).toHaveBeenCalledWith(
      '/pda/documents/pur_receipt/submit',
      { lines: [], barcodes: [], submitAndExecute: true },
      { headers: { 'Idempotency-Key': 'idem-key-123' } },
    );

    expect(() =>
      pdaApi.generateBarcodes(
        { kind: 'lot', materialId: '1', totalQty: 10 },
        '   ',
      ),
    ).toThrow('Idempotency-Key');
  });
});
