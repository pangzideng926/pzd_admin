import { act, renderHook } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClientError } from '@shared/api/client';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import { useFeedbackStore } from '@/ui/feedbackApi';
import {
  isTimeoutOrNetworkError,
  queryGlobalPendingSubmit,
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
    expect(result.current.error).not.toContain(capturedKeys[0]);
    expect(useFeedbackStore.getState().dialog?.title).toBe('提交结果待确认');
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
    expect(useFeedbackStore.getState().dialog?.title).toBe('提交失败');
    expect(useFeedbackStore.getState().dialog?.body).toContain('条码已在未完成的单据中使用');
    expect(useFeedbackStore.getState().dialog?.body).toContain('本次未过账');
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

  it('unwraps paged todo responses and maps backend lineCount to linesCount', async () => {
    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({
      items: [
        {
          id: '88',
          docNo: 'PO-1',
          docType: 'pur_order',
          docStatus: 2,
          progress: 0,
          lineCount: 2,
          remainingQty: 5,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });

    const todos = await pdaApi.getTodos('pur_order');

    expect(getSpy).toHaveBeenCalledWith('/pda/documents/pur_order/todos', { params: undefined });
    expect(todos).toHaveLength(1);
    expect(todos[0]).toMatchObject({
      id: '88',
      docNo: 'PO-1',
      lineCount: 2,
      linesCount: 2,
    });
  });

  it('unwraps backend document detail wrappers and flattens line display fields/extraFields', async () => {
    vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({
      document: {
        id: '700',
        docNo: 'STK-1',
        docType: 'stk_plan',
        docStatus: 2,
        progress: 0,
        version: 3,
        warehouseId: '1',
        lines: [],
        barcodes: [],
      },
      docTypeName: '盘点计划单',
      partnerName: null,
      warehouseName: '主仓',
      lines: [
        {
          line: {
            id: '7001',
            headerId: '700',
            sort: 1,
            version: 1,
            progress: 0,
            materialId: '101',
            uomId: '201',
            qty: 6,
            executedQty: 0,
            warehouseId: '1',
            locationId: '10',
            lotNo: 'L-1',
            extraFields: {
              book_qty: '6',
              first_count_qty: null,
              diff_qty: '0',
            },
          },
          materialCode: 'M-001',
          materialName: '铝板',
          uomName: '件',
          warehouseName: '主仓',
          locationCode: 'A-01',
          locationName: 'A区01',
        },
      ],
    });

    const detail = await pdaApi.getDocument('stk_plan', '700');

    expect(detail).toMatchObject({
      id: '700',
      docNo: 'STK-1',
      version: 3,
      warehouseName: '主仓',
      linesCount: 1,
      barcodes: [],
    });
    expect(detail.lines).toHaveLength(1);
    expect(detail.lines[0]).toMatchObject({
      id: '7001',
      materialId: '101',
      materialCode: 'M-001',
      materialName: '铝板',
      uomName: '件',
      locationCode: 'A-01',
      bookQty: 6,
      firstCountQty: null,
      diffQty: 0,
    });
  });

  it('synchronizes global pending-query success back into the local submit footer state', async () => {
    const timeoutErr = new ApiClientError('Network Error', -1, undefined, {
      code: 'ERR_NETWORK',
    });
    const submitFn = vi.fn().mockRejectedValue(timeoutErr);
    vi.spyOn(pdaApi, 'getRequestStatus').mockResolvedValueOnce({
      found: true,
      status: 'completed',
      idempotencyKey: 'k',
      result: { docNo: 'OIN-1' },
    });

    const { result } = renderHook(() => usePdaSubmit<{ docNo: string }>());

    await act(async () => {
      await result.current.submit(submitFn);
    });
    expect(result.current.status).toBe('pending_confirm');

    await act(async () => {
      await queryGlobalPendingSubmit();
    });

    expect(result.current.status).toBe('success');
    expect(result.current.confirmedFromQuery).toBe(true);
    expect(result.current.result).toEqual({ docNo: 'OIN-1' });
    expect(result.current.isLocked).toBe(false);
  });
});
