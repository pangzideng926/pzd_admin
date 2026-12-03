import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import * as pdaFeedback from '@/core/pdaFeedback';
import { pdaHttpClient } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import MesWorkstationPage, { type PdaMesScanWorkOrderDto } from '@/pages/MesWorkstationPage';

function setMesOperatorAuth() {
  usePdaAuthStore.setState({
    accessToken: 'mes-token',
    user: {
      id: '10',
      tenantId: '1',
      account: 'mes_op',
      name: '工位操作员',
      status: 1,
      isSuperAdmin: false,
      isTenantAdmin: false,
    },
    permissions: ['mes:report:select', 'mes:report:create'],
    enableMes: true,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
  });
}

function makeScanPayload(overrides?: Partial<PdaMesScanWorkOrderDto>): PdaMesScanWorkOrderDto {
  return {
    matchedBy: 'work_order',
    scannedCode: 'WO-20261203-0001',
    workOrder: {
      id: '1001',
      woNo: 'WO-20261203-0001',
      materialId: '201',
      materialCode: 'FG-001',
      materialName: '智能控制器A',
      uomName: '台',
      planQty: 10,
      completedQty: 0,
      goodQty: 0,
      ngQty: 0,
      scrapQty: 0,
      status: 'Released',
      workCenterId: '601',
      workCenterName: '一号装配线',
    },
    selectedOperationId: '1201',
    selectedDispatchId: '3001',
    operations: [
      {
        woOperationId: '1201',
        stepSeq: 10,
        operationCode: 'OP-SMT',
        operationName: 'SMT贴片',
        workCenterId: '601',
        workCenterCode: 'LINE-01',
        workCenterName: '一号装配线',
        needReport: true,
        needQc: true,
        qcCheckpointType: 'first',
        predecessorStepSeq: null,
        planQty: 10,
        inQty: 0,
        goodQty: 0,
        ngQty: 0,
        scrapQty: 0,
        remainingQty: 10,
        status: 'Dispatched',
        activeDispatchId: '3001',
        activeDispatchNo: 'DP-20261203-0001',
      },
      {
        woOperationId: '1202',
        stepSeq: 20,
        operationCode: 'OP-ASM',
        operationName: '总装测试',
        workCenterId: '601',
        workCenterCode: 'LINE-01',
        workCenterName: '一号装配线',
        needReport: true,
        needQc: true,
        qcCheckpointType: 'final',
        predecessorStepSeq: 10,
        planQty: 10,
        inQty: 0,
        goodQty: 0,
        ngQty: 0,
        scrapQty: 0,
        remainingQty: 10,
        status: 'Pending',
      },
    ],
    ...overrides,
  };
}

describe('PDA MesWorkstationPage', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    setMesOperatorAuth();
  });

  it('auto-focuses scan bar, resolves work order, starts operation and completes report with defect & idempotency key', async () => {
    const initialScan = makeScanPayload();
    const afterStart = makeScanPayload({
      workOrder: { ...initialScan.workOrder, status: 'InProgress' },
      operations: [
        { ...initialScan.operations[0], inQty: 10, status: 'InProgress' },
        initialScan.operations[1],
      ],
    });
    const afterComplete = makeScanPayload({
      workOrder: { ...initialScan.workOrder, status: 'InProgress', ngQty: 1 },
      operations: [
        {
          ...initialScan.operations[0],
          inQty: 10,
          goodQty: 9,
          ngQty: 1,
          remainingQty: 0,
          status: 'Completed',
        },
        initialScan.operations[1],
      ],
    });

    let scanCount = 0;
    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/pda/mes/defects') {
        return [{ id: '91', code: 'DEF-01', name: '焊点虚焊', level: 'major' }];
      }
      if (url === '/pda/mes/work-orders/scan') {
        scanCount += 1;
        if (scanCount === 1) return initialScan;
        if (scanCount === 2) return afterStart;
        return afterComplete;
      }
      return [];
    });

    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockImplementation(async (url: string) => {
      if (url === '/pda/mes/start') {
        return {
          duplicated: false,
          idempotencyKey: 'k1',
          commandType: 'pda:start',
          executedAt: '2026-12-03T09:00:00Z',
          generatedBarcodes: [],
          data: {
            id: '5001',
            reportNo: 'RP-20261203-0001',
            workOrderId: '1001',
            woNo: 'WO-20261203-0001',
            woOperationId: '1201',
            stepSeq: 10,
            operationName: 'SMT贴片',
            actionType: 'start',
            goodQty: 0,
            ngQty: 0,
            scrapQty: 0,
            workMinutes: 0,
            occurredAt: '2026-12-03T09:00:00Z',
          },
        };
      }
      if (url === '/pda/mes/complete') {
        return {
          duplicated: false,
          idempotencyKey: 'k2',
          commandType: 'pda:complete',
          executedAt: '2026-12-03T09:15:00Z',
          generatedBarcodes: [],
          data: {
            id: '5002',
            reportNo: 'RP-20261203-0002',
            workOrderId: '1001',
            woNo: 'WO-20261203-0001',
            woOperationId: '1201',
            stepSeq: 10,
            operationName: 'SMT贴片',
            actionType: 'complete',
            goodQty: 9,
            ngQty: 1,
            scrapQty: 0,
            workMinutes: 20,
            defectReason: 'DEF-01 焊点虚焊',
            occurredAt: '2026-12-03T09:15:00Z',
          },
        };
      }
      return {};
    });

    render(
      <MemoryRouter>
        <MesWorkstationPage />
      </MemoryRouter>,
    );

    const scanInput = screen.getByLabelText(/工位扫码/);
    expect(document.activeElement).toBe(scanInput);

    fireEvent.change(scanInput, { target: { value: 'WO-20261203-0001' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByText('WO-20261203-0001')).toBeInTheDocument();
      expect(screen.getByText('[10] SMT贴片')).toBeInTheDocument();
    });
    expect(getSpy).toHaveBeenCalledWith('/pda/mes/work-orders/scan', {
      params: { code: 'WO-20261203-0001' },
    });

    // 一键开工
    fireEvent.click(screen.getByTestId('mes-start-btn'));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/pda/mes/start',
        expect.objectContaining({ workOrderId: '1001', woOperationId: '1201' }),
        expect.objectContaining({ headers: expect.objectContaining({ 'Idempotency-Key': expect.any(String) }) }),
      );
      expect(screen.getByTestId('mes-last-report-banner')).toHaveTextContent('RP-20261203-0001');
    });

    // 选择不良原因并完工报工
    await waitFor(() => {
      expect(screen.getByRole('button', { name: '焊点虚焊' })).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '焊点虚焊' }));
    fireEvent.change(screen.getByLabelText('良品数量'), { target: { value: '9' } });
    fireEvent.change(screen.getByLabelText('不良数量'), { target: { value: '1' } });
    fireEvent.change(screen.getByLabelText('工时（分钟）'), { target: { value: '20' } });

    fireEvent.click(screen.getByRole('button', { name: '提交完工报工' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/pda/mes/complete',
        expect.objectContaining({
          workOrderId: '1001',
          woOperationId: '1201',
          goodQty: 9,
          ngQty: 1,
          scrapQty: 0,
          workMinutes: 20,
          defectReason: 'DEF-01 焊点虚焊',
        }),
        expect.objectContaining({ headers: expect.objectContaining({ 'Idempotency-Key': expect.any(String) }) }),
      );
    });
  });

  it('triggers pdaFeedback error sound/vibration and full-screen error overlay on wrong scan or over-report rejection', async () => {
    const feedbackSpy = vi.spyOn(pdaFeedback, 'playScanFeedback');
    let scanCalls = 0;
    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/pda/mes/defects') return [];
      if (url === '/pda/mes/work-orders/scan') {
        scanCalls += 1;
        if (scanCalls === 1) {
          throw new Error('未找到与 WRONG-WO 匹配的工单');
        }
        return makeScanPayload();
      }
      return [];
    });
    vi.spyOn(pdaHttpClient, 'post').mockRejectedValueOnce(
      new Error('工序累计报工数量 15 超出计划量上限 10'),
    );

    render(
      <MemoryRouter>
        <MesWorkstationPage />
      </MemoryRouter>,
    );

    const scanInput = screen.getByLabelText(/工位扫码/);
    fireEvent.change(scanInput, { target: { value: 'WRONG-WO' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-error-overlay')).toBeInTheDocument();
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent('未找到与 WRONG-WO 匹配的工单');
    });
    expect(feedbackSpy).toHaveBeenCalledWith('error');

    fireEvent.click(screen.getByRole('button', { name: /已知晓|关闭|继续扫码/ }));

    // 扫入正确工单并触发超报报错
    fireEvent.change(scanInput, { target: { value: 'WO-20261203-0001' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByText('WO-20261203-0001')).toBeInTheDocument();
    });

    fireEvent.change(screen.getByLabelText('良品数量'), { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: '提交完工报工' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent('超出计划量上限');
    });
    expect(feedbackSpy).toHaveBeenCalledWith('error');
  });

  it('detects offline mode and disables/blocks start, complete and exception submissions', async () => {
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: false,
    });
    usePdaAuthStore.setState({ isOnline: false });

    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue([]);
    const postSpy = vi.spyOn(pdaHttpClient, 'post');

    render(
      <MemoryRouter>
        <MesWorkstationPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/pda/mes/defects');
    });
    expect(screen.getByTestId('mes-offline-warning')).toHaveTextContent('当前网络离线，禁止提交');
    expect(screen.getByTestId('pda-offline-banner')).toBeInTheDocument();

    fireEvent.click(screen.getByTestId('mes-toggle-exception-btn'));
    expect(screen.getByTestId('mes-toggle-exception-btn')).toHaveClass('min-h-10');
    const exBtn = screen.getByTestId('mes-submit-exception-btn');
    expect(exBtn).toBeDisabled();

    expect(postSpy).not.toHaveBeenCalled();
  });

  it('shows friendly Chinese notice without calling MES APIs when enableMes is false and supports returning home (#112)', async () => {
    usePdaAuthStore.setState({ enableMes: false, meLoaded: true });
    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={['/work/mes']}>
        <Routes>
          <Route path="/work/mes" element={<MesWorkstationPage />} />
          <Route path="/" element={<div data-testid="pda-home-route">PDA首页</div>} />
        </Routes>
      </MemoryRouter>,
    );

    const notice = await screen.findByTestId('mes-disabled-notice');
    expect(notice).toHaveTextContent('当前租户未开启 MES 生产制造功能');
    expect(getSpy).not.toHaveBeenCalled();

    const backBtn = screen.getByTestId('mes-disabled-back-home');
    expect(backBtn).toHaveClass('min-h-10');
    fireEvent.click(backBtn);

    expect(await screen.findByTestId('pda-home-route')).toBeInTheDocument();
  });
});
