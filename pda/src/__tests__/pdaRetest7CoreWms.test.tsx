import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClientError } from '@shared/api/client';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { resolveScanErrorGuidance } from '@/core/pdaFeedback';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import {
  buildOfflineQueueKey,
  usePdaOfflineQueueStore,
} from '@/core/pdaOfflineQueue';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import MoveTransferWorkPage from '@/pages/MoveTransferWorkPage';
import OtherScrapWorkPage from '@/pages/OtherScrapWorkPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';

function setupAuth(userId = '1', tenantId = '1', online = true) {
  Object.defineProperty(window.navigator, 'onLine', {
    configurable: true,
    value: online,
  });
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    activeTenantId: tenantId,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: online,
    permissions: ['*'],
    enableMes: false,
    params: {},
    user: {
      id: userId,
      tenantId,
      account: `op_${userId}`,
      name: `操作员${userId}`,
      status: 1,
      isSuperAdmin: true,
      isTenantAdmin: true,
    },
  });
}

describe('Retest 20261203-7 Core & WMS PDA fixes (#123, #133, #134, #138, #141, #142)', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    usePdaOfflineQueueStore.getState().clearAll();
    Object.defineProperty(window.navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    vi.restoreAllMocks();
  });

  it('#123 offline queue isolates by tenant+user, persists in localStorage, enqueues across pages, syncs FIFO on online, and supports retry/remove', async () => {
    setupAuth('10', 't1', false);

    // Unconfigured onOfflineEnqueue keeps original disabled button
    const { unmount: unmountFooter } = render(
      <PdaSubmitFooter
        label="提交"
        status="idle"
        isLocked={false}
        error={null}
        queryMessage={null}
        notFoundConfirmed={false}
        confirmedFromQuery={false}
        onSubmit={vi.fn()}
        onQueryResult={vi.fn()}
        onConfirmReset={vi.fn()}
      />,
    );
    expect(screen.getByRole('button', { name: '离线状态禁止提交' })).toBeDisabled();
    unmountFooter();

    // PurchaseWorkPage offline continuous multi-order enqueue
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '101',
        docNo: 'PRCV-OFF-001',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
      },
      {
        id: '102',
        docNo: 'PRCV-OFF-002',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument')
      .mockResolvedValueOnce({
        id: '101',
        docNo: 'PRCV-OFF-001',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        lines: [
          {
            id: '1011',
            headerId: '101',
            sort: 1,
            version: 1,
            progress: 0,
            materialId: '201',
            materialCode: 'M-201',
            materialName: '紧固件',
            controlType: 'item',
            qty: 5,
            executedQty: 0,
            remainingQty: 5,
          },
        ],
        barcodes: [],
      })
      .mockResolvedValueOnce({
        id: '102',
        docNo: 'PRCV-OFF-002',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        lines: [
          {
            id: '1021',
            headerId: '102',
            sort: 1,
            version: 1,
            progress: 0,
            materialId: '202',
            materialCode: 'M-202',
            materialName: '垫片',
            controlType: 'item',
            qty: 8,
            executedQty: 0,
            remainingQty: 8,
          },
        ],
        barcodes: [],
      });

    const { unmount } = render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    const queueBtn = screen.getByTestId('pda-offline-queue-btn');
    expect(queueBtn.className).toContain('min-h-10');
    expect(queueBtn).toHaveTextContent('离线队列 0');

    // Order 1 offline enqueue
    await waitFor(() => {
      expect(screen.getByText('PRCV-OFF-001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('PRCV-OFF-001'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：PRCV-OFF-001/)).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '无码手填数量' }));
    fireEvent.change(await screen.findByLabelText('无码手填数量'), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: '加入无码收货明细' }));

    const enqueueBtn = screen.getByRole('button', {
      name: '离线暂存',
    });
    expect(enqueueBtn).not.toBeDisabled();
    fireEvent.click(enqueueBtn);

    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
      '已加入待确认，恢复网络后逐笔确认',
    );
    expect(screen.getByTestId('pda-offline-queue-btn')).toHaveTextContent('离线队列 1');

    // Order 2 continuous offline enqueue
    fireEvent.click(screen.getByText('PRCV-OFF-002'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：PRCV-OFF-002/)).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '无码手填数量' }));
    fireEvent.change(await screen.findByLabelText('无码手填数量'), { target: { value: '8' } });
    fireEvent.click(screen.getByRole('button', { name: '加入无码收货明细' }));
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));

    expect(screen.getByTestId('pda-offline-queue-btn')).toHaveTextContent('离线队列 2');

    // Persisted under tenant+user isolated localStorage key
    const storageKeyUser10 = buildOfflineQueueKey('t1', '10');
    const persistedRaw = localStorage.getItem(storageKeyUser10);
    expect(persistedRaw).toBeTruthy();
    const persistedItems = JSON.parse(persistedRaw!) as Array<{
      id: string;
      idempotencyKey: string;
      actionLabel: string;
    }>;
    expect(persistedItems).toHaveLength(2);
    expect(persistedItems[0].actionLabel).toContain('PRCV-OFF-001');
    expect(persistedItems[1].actionLabel).toContain('PRCV-OFF-002');

    // Switching user isolates queue
    act(() => {
      setupAuth('20', 't1', false);
    });
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(0);
    act(() => {
      setupAuth('10', 't1', false);
    });
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(2);

    // Open drawer and inspect items
    fireEvent.click(screen.getByTestId('pda-offline-queue-btn'));
    const drawer = await screen.findByTestId('pda-offline-queue-drawer');
    expect(drawer).toHaveTextContent('PRCV-OFF-001');
    expect(drawer).toHaveTextContent('PRCV-OFF-002');

    // Simulate online event -> FIFO syncAll: 1st succeeds, 2nd fails with errorMessage
    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockResolvedValueOnce({ docNo: 'PR-SYNC-001' })
      .mockRejectedValueOnce(new ApiClientError('库存余量不足', 422, 422))
      .mockResolvedValueOnce({ docNo: 'PR-SYNC-002' });

    await act(async () => {
      Object.defineProperty(window.navigator, 'onLine', {
        configurable: true,
        value: true,
      });
      window.dispatchEvent(new Event('online'));
    });
    expect(postSpy).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: '全部确认提交' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledTimes(2);
    });
    expect(postSpy.mock.calls[0][0]).toBe('/pda/documents/pur_receipt/submit');
    expect(postSpy.mock.calls[0][1]).toMatchObject({ sourceDocNo: 'PRCV-OFF-001' });
    expect(postSpy.mock.calls[0][2]).toEqual({
      headers: { 'Idempotency-Key': persistedItems[0].idempotencyKey },
    });
    expect(postSpy.mock.calls[1][1]).toMatchObject({ sourceDocNo: 'PRCV-OFF-002' });

    await waitFor(() => {
      expect(screen.getByTestId('pda-offline-queue-btn')).toHaveTextContent('离线队列 1');
    });
    expect(screen.getByTestId('pda-offline-queue-drawer')).toHaveTextContent('同步失败');
    expect(screen.getByTestId('pda-offline-queue-drawer')).toHaveTextContent('库存余量不足');

    // Retry failed item -> succeeds and clears queue
    fireEvent.click(screen.getByRole('button', { name: '重试' }));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledTimes(3);
      expect(usePdaOfflineQueueStore.getState().items).toHaveLength(0);
    });

    unmount();
  });

  it('#133 SalesWorkPage forwards sourceDocType/sourceDocId to available-lots and displays reservedForSourceQty badge', async () => {
    setupAuth();
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '成品仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'F-01', name: 'F区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '901',
        docNo: 'SO-20261204-0001',
        docType: 'sal_order',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '901',
      docNo: 'SO-20261204-0001',
      docType: 'sal_order',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '9011',
          headerId: '901',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '301',
          materialCode: 'FG-LOT-301',
          materialName: '定制成品A',
          controlType: 'lot',
          qty: 10,
          executedQty: 0,
          remainingQty: 10,
        },
      ],
      barcodes: [],
    });

    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue([
      {
        materialId: '301',
        materialCode: 'FG-LOT-301',
        materialName: '定制成品A',
        warehouseId: '1',
        warehouseCode: 'WH01',
        warehouseName: '成品仓',
        locationId: '11',
        locationCode: 'F-01',
        locationName: 'F区01',
        lotNo: 'LOT-MTO-001',
        onHand: 10,
        available: 10,
        reservedForSourceQty: 10,
      },
    ]);

    render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('SO-20261204-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('SO-20261204-0001'));

    const pickBtn = await screen.findByTestId('sales-pick-lot-btn-9011');
    fireEvent.click(pickBtn);

    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/pda/inventory/available-lots', {
        params: {
          materialId: '301',
          warehouseId: '1',
          sourceDocType: 'sal_order',
          sourceDocId: '901',
        },
      });
    });

    const reservedBadge = await screen.findByTestId('sales-lot-reserved-LOT-MTO-001');
    expect(reservedBadge).toHaveTextContent('本单预留 10');
    expect(reservedBadge.className).toContain('bg-emerald-100');
  });

  it('#134 scanning plain lot-controlled material code never adds empty-lot row and auto-opens lot picker on SalesWorkPage', async () => {
    setupAuth();
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '902',
        docNo: 'SO-20261204-0002',
        docType: 'sal_order',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '902',
      docNo: 'SO-20261204-0002',
      docType: 'sal_order',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '9021',
          headerId: '902',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '305',
          materialCode: 'MAT-LOT-305',
          materialName: '批次原料',
          controlType: 'lot',
          qty: 6,
          executedQty: 0,
          remainingQty: 6,
        },
      ],
      barcodes: [],
    });
    vi.spyOn(pdaApi, 'getAvailableLots').mockResolvedValue([
      {
        materialId: '305',
        warehouseId: '1',
        locationId: '11',
        locationCode: 'A-01',
        lotNo: 'LOT-305-A',
        onHand: 10,
        available: 10,
      },
    ]);
    vi.spyOn(pdaApi, 'checkScan').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'MAT-LOT-305',
      kind: 'material',
      material: {
        id: '305',
        code: 'MAT-LOT-305',
        name: '批次原料',
        controlType: 'lot',
        inspectMode: 'exempt',
        stockUomId: '1',
        status: 1,
      },
      expandedBarcodes: [],
    });

    const { unmount: unmountSales } = render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('SO-20261204-0002')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('SO-20261204-0002'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：SO-20261204-0002/)).toBeInTheDocument();
    });

    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'MAT-LOT-305' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByTestId('sales-lot-picker-panel')).toBeInTheDocument();
    });
    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
      '物料 MAT-LOT-305 为批次管控，请在下方选择在库批次或扫描批次标签',
    );
    expect(screen.getByText('尚未扫描条码或容器')).toBeInTheDocument();
    unmountSales();

    // OtherScrapWorkPage outbound & MoveTransferWorkPage also reject empty-lot material scans
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'checkScan').mockResolvedValue({
      valid: false,
      errorCode: 'lot_required',
      reason: '批次管控物料请扫描批次条码',
      matched: true,
      rawValue: 'MAT-LOT-305',
      kind: 'material',
      material: {
        id: '305',
        code: 'MAT-LOT-305',
        name: '批次原料',
        controlType: 'lot',
        inspectMode: 'exempt',
        stockUomId: '1',
        status: 1,
      },
      expandedBarcodes: [],
    });

    const { unmount: unmountOther } = render(
      <MemoryRouter initialEntries={['/work/other']}>
        <OtherScrapWorkPage />
      </MemoryRouter>,
    );
    fireEvent.click(screen.getByRole('button', { name: '其他出库' }));
    const otherInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(otherInput, { target: { value: 'MAT-LOT-305' } });
    fireEvent.keyDown(otherInput, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
        '物料 MAT-LOT-305 为批次管控，请直接扫描批次条码或批号',
      );
    });
    expect(screen.getByText('尚未扫描条码或容器')).toBeInTheDocument();
    unmountOther();

    render(
      <MemoryRouter initialEntries={['/work/move']}>
        <MoveTransferWorkPage />
      </MemoryRouter>,
    );
    const moveInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(moveInput, { target: { value: 'MAT-LOT-305' } });
    fireEvent.keyDown(moveInput, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
        '物料 MAT-LOT-305 为批次管控，请直接扫描批次条码或批号',
      );
    });
    expect(screen.getByText('尚未扫描条码或容器')).toBeInTheDocument();
  });

  it('#138 StocktakeWorkPage loads pending stk_diff todos on re-entry, annotates plans with diffDocNo, and audits diff doc', async () => {
    setupAuth();
    vi.spyOn(pdaApi, 'getTodos').mockImplementation(async (docType) => {
      if (docType === 'stk_plan') {
        return [
          {
            id: '720',
            docNo: 'STK-20261204-0001',
            docType: 'stk_plan',
            docStatus: 2,
            progress: 1,
            linesCount: 1,
            diffDocId: '8820',
            diffDocNo: 'STD-20261204-0001',
            diffDocStatus: 0,
          },
        ];
      }
      if (docType === 'stk_diff') {
        return [
          {
            id: '8820',
            docNo: 'STD-20261204-0001',
            docType: 'stk_diff',
            docStatus: 0,
            progress: 0,
            sourceDocNo: 'STK-20261204-0001',
          },
        ];
      }
      return [];
    });
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '8820',
      docNo: 'STD-20261204-0001',
      docType: 'stk_diff',
      docStatus: 0,
      progress: 0,
      version: 2,
      sourceDocNo: 'STK-20261204-0001',
      lines: [],
      barcodes: [],
    });
    const auditSpy = vi.spyOn(pdaApi, 'auditStocktakeDiff').mockResolvedValue({
      duplicated: false,
      docNo: 'STD-20261204-0001',
    });

    render(
      <MemoryRouter initialEntries={['/work/stocktake']}>
        <StocktakeWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('已生成差异单 STD-20261204-0001（待审核）')).toBeInTheDocument();
      expect(screen.getByText('待审核盘点差异单（1 条）')).toBeInTheDocument();
    });

    const diffList = screen.getByTestId('stocktake-pending-diff-list');
    expect(diffList).toHaveTextContent('STD-20261204-0001');
    expect(diffList).toHaveTextContent('来源盘点计划：STK-20261204-0001');

    fireEvent.click(screen.getByTestId('stocktake-diff-todo-8820'));

    const auditCard = await screen.findByTestId('stocktake-diff-audit-card');
    expect(auditCard).toHaveTextContent('STD-20261204-0001');
    expect(auditCard).toHaveTextContent('STK-20261204-0001');

    fireEvent.change(screen.getByLabelText('差异单审核原因'), {
      target: { value: '库位复核盘亏' },
    });
    fireEvent.click(screen.getByRole('button', { name: '审核差异单' }));

    await waitFor(() => {
      expect(auditSpy).toHaveBeenCalledWith(
        '8820',
        { expectedVersion: 2, diffReason: '库位复核盘亏' },
        expect.any(String),
      );
    });
    expect(await screen.findByTestId('stocktake-diff-audited-banner')).toHaveTextContent(
      'STD-20261204-0001',
    );
  });

  it('#141 OtherScrapWorkPage validation messages match preset/other logic 1:1', async () => {
    setupAuth();
    const whSpy = vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    const todoSpy = vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={['/work/other']}>
        <OtherScrapWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(whSpy).toHaveBeenCalled();
      expect(todoSpy).toHaveBeenCalled();
    });

    fireEvent.click(screen.getByRole('button', { name: '报废执行' }));
    await waitFor(() => {
      expect(todoSpy).toHaveBeenCalledWith('inv_scrap');
    });
    expect(screen.getByTestId('scrap-reason-section')).toHaveTextContent(
      '请选择预设原因（选「其他」须补充说明）',
    );

    // Case 1: neither preset nor text
    fireEvent.click(screen.getByRole('button', { name: '确认执行报废' }));
    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
      '请选择报废原因预设或填写具体报废原因说明',
    );

    // Case 2: preset '其他' selected with empty text
    fireEvent.click(screen.getByRole('button', { name: '其他' }));
    fireEvent.click(screen.getByRole('button', { name: '确认执行报废' }));
    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
      '已选择「其他」，请填写具体报废原因说明',
    );
  });

  it('#142 non-scan validation and submit errors never show scan-barcodes guidance', async () => {
    // Direct helper checks
    expect(resolveScanErrorGuidance(undefined, '请先选择待办', 'validation')).not.toContain(
      '所扫条码',
    );
    expect(resolveScanErrorGuidance(undefined, '单据提交失败', 'submit')).not.toContain(
      '所扫条码',
    );
    expect(resolveScanErrorGuidance(undefined, '请选择目标库位')).not.toContain('所扫条码');
    expect(resolveScanErrorGuidance(undefined, '审核失败：状态已变更')).not.toContain(
      '所扫条码',
    );

    // UI check on SalesWorkPage submitting empty form
    setupAuth();
    const whSpy = vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    const todoSpy = vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(whSpy).toHaveBeenCalled();
      expect(todoSpy).toHaveBeenCalled();
    });

    fireEvent.click(screen.getByRole('button', { name: '一次性提交发货' }));
    const fb = screen.getByTestId('pda-scan-feedback');
    expect(fb).toHaveTextContent('请先扫描出库/退货条码或批号');
    expect(fb).not.toHaveTextContent('请核对所扫条码');
    expect(screen.queryByTestId('pda-scan-error-overlay')).not.toBeInTheDocument();
  });

  it('#123 offline enqueue works on SalesWorkPage, MoveTransferWorkPage, OtherScrapWorkPage, and StocktakeWorkPage', async () => {
    setupAuth('10', 't1', false);
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockImplementation(async (docType) =>
      docType === 'stk_plan'
        ? [
            {
              id: '790',
              docNo: 'STK-OFF-01',
              docType: 'stk_plan',
              docStatus: 2,
              progress: 0,
              linesCount: 1,
            },
          ]
        : [],
    );
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '790',
      docNo: 'STK-OFF-01',
      docType: 'stk_plan',
      docStatus: 2,
      progress: 0,
      lines: [
        {
          id: '7901',
          headerId: '790',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          qty: 10,
          bookQty: 10,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });
    vi.spyOn(pdaApi, 'checkScan').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'BC-OFF-1',
      kind: 'lot',
      barcode: {
        id: '501',
        code: 'BC-OFF-1',
        kind: 'lot',
        materialId: '101',
        materialCode: 'M-001',
        materialName: '铝板',
        lotNo: 'LOT-1',
        qty: 3,
        warehouseId: '1',
        locationId: '11',
        flowStatus: 'in_stock',
        validStatus: 'normal',
        qualityStatus: 'qualified',
        printCount: 1,
        isHeld: false,
      },
      expandedBarcodes: [],
    });

    // 1. SalesWorkPage offline enqueue
    const { unmount: unmountSales } = render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );
    fireEvent.click(screen.getByRole('button', { name: '销售退货' }));
    const salesScan = screen.getByLabelText(/扫码输入/);
    fireEvent.change(salesScan, { target: { value: 'BC-OFF-1' } });
    fireEvent.keyDown(salesScan, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(1);
    expect(usePdaOfflineQueueStore.getState().items[0].endpoint).toBe(
      '/pda/documents/sal_return/submit',
    );
    unmountSales();

    // 2. MoveTransferWorkPage offline enqueue
    const { unmount: unmountMove } = render(
      <MemoryRouter initialEntries={['/work/move']}>
        <MoveTransferWorkPage />
      </MemoryRouter>,
    );
    await waitFor(() => {
      expect(screen.getAllByText(/A-01/).length).toBeGreaterThanOrEqual(1);
    });
    fireEvent.change(screen.getByLabelText('所属仓库'), { target: { value: '1' } });
    fireEvent.change(screen.getByLabelText('移入库位'), { target: { value: '11' } });
    const moveScan = screen.getByLabelText(/扫码输入/);
    fireEvent.change(moveScan, { target: { value: 'BC-OFF-1' } });
    fireEvent.keyDown(moveScan, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(2);
    expect(usePdaOfflineQueueStore.getState().items[1].endpoint).toBe(
      '/pda/documents/inv_move/submit',
    );
    unmountMove();

    // 3. OtherScrapWorkPage offline enqueue
    const { unmount: unmountOther } = render(
      <MemoryRouter initialEntries={['/work/other']}>
        <OtherScrapWorkPage />
      </MemoryRouter>,
    );
    const otherScan = screen.getByLabelText(/扫码输入/);
    fireEvent.change(otherScan, { target: { value: 'BC-OFF-1' } });
    fireEvent.keyDown(otherScan, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(3);
    expect(usePdaOfflineQueueStore.getState().items[2].endpoint).toBe(
      '/pda/documents/oth_in/submit',
    );
    unmountOther();

    // 4. StocktakeWorkPage offline enqueue
    render(
      <MemoryRouter initialEntries={['/work/stocktake']}>
        <StocktakeWorkPage />
      </MemoryRouter>,
    );
    await waitFor(() => {
      expect(screen.getByText('STK-OFF-01')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('STK-OFF-01'));
    fireEvent.change(await screen.findByLabelText('行 1 初盘数'), {
      target: { value: '9' },
    });
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(4);
    expect(usePdaOfflineQueueStore.getState().items[3].endpoint).toBe(
      '/pda/stocktake/790/count',
    );
  });
});
