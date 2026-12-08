import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi, pdaHttpClient, registerPdaHttpHandlers } from '@/core/pdaHttp';
import { buildLoginRedirectUrl, resolveSafeRedirectPath } from '@/core/pdaRedirect';
import {
  extractSubmitDocNo,
  usePdaPendingSubmitStore,
} from '@/core/pdaSubmitGuard';
import {
  buildPdaDraftKey,
  readPdaDraft,
  writePdaDraft,
} from '@/core/usePdaDraft';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaSubmitStatusBanner } from '@/components/PdaSubmitStatusBanner';
import LoginPage from '@/pages/LoginPage';
import MesWorkstationPage, {
  type PdaMesScanWorkOrderDto,
} from '@/pages/MesWorkstationPage';
import MoveTransferWorkPage from '@/pages/MoveTransferWorkPage';
import OtherScrapWorkPage from '@/pages/OtherScrapWorkPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';

function setAdminAuth(userId = '1', tenantId = '1') {
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    activeTenantId: tenantId,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
    permissions: ['*'],
    enableMes: true,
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

describe('Field review PDA fixes (#104, #107, #114, #116, #117, #120)', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    Object.defineProperty(window.navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    vi.restoreAllMocks();
  });

  it('#104 PurchaseWorkPage renders AQL info and multi-line IQC editor, auto-derives conclusion, and submits via /inspect', async () => {
    setAdminAuth();
    vi.spyOn(pdaApi, 'getTodos').mockImplementation(async (docType) =>
      docType === 'pur_iqc'
        ? [
            {
              id: '501',
              docNo: 'IQC-20261203-0001',
              docType: 'pur_iqc',
              docStatus: 1,
              progress: 0,
              version: 2,
              remainingQty: 15,
            },
          ]
        : [],
    );

    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '501',
      docNo: 'IQC-20261203-0001',
      docType: 'pur_iqc',
      docStatus: 1,
      progress: 0,
      version: 2,
      extraFields: {
        inspect_plan_code: 'IP-AQL-01',
        sampling_mode: 'aql',
        sample_qty: 8,
        aql_code_letter: 'E',
        aql_ac: 1,
        aql_re: 2,
        aql_severity: 'normal',
      },
      lines: [
        {
          id: '5011',
          headerId: '501',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'RM-01',
          materialName: '铝壳',
          qty: 10,
          inspectQty: 10,
          executedQty: 0,
        },
        {
          id: '5012',
          headerId: '501',
          sort: 2,
          version: 1,
          progress: 0,
          materialId: '102',
          materialCode: 'RM-02',
          materialName: '密封圈',
          qty: 5,
          inspectQty: 5,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });

    const execActionSpy = vi.spyOn(pdaApi, 'executeDocumentAction');
    const inspectSpy = vi.spyOn(pdaApi, 'submitIqcInspection').mockResolvedValue({
      duplicated: false,
      docNo: 'IQC-20261203-0001',
    });

    render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByRole('button', { name: '来料检验' }));
    await waitFor(() => {
      expect(screen.getByText('IQC-20261203-0001')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByText('IQC-20261203-0001'));

    const aqlCard = await screen.findByTestId('iqc-aql-info-card');
    expect(aqlCard).toHaveTextContent('IP-AQL-01');
    expect(aqlCard).toHaveTextContent('AQL 抽样');
    expect(aqlCard).toHaveTextContent('8');
    expect(aqlCard).toHaveTextContent('E · 1 / 2');
    expect(aqlCard).toHaveTextContent('正常检验');

    // Both lines rendered
    expect(screen.getByTestId('iqc-line-card-1')).toBeInTheDocument();
    expect(screen.getByTestId('iqc-line-card-2')).toBeInTheDocument();

    // Line 2 partial unqualified -> auto-derives partial_qualified and requires defect reason
    fireEvent.change(screen.getByLabelText('行 2 合格数'), { target: { value: '3' } });
    fireEvent.change(screen.getByLabelText('行 2 不合格数'), { target: { value: '2' } });

    expect(screen.getByRole('button', { name: '部分合格' }).className).toContain('bg-blue-600');
    expect(screen.getByPlaceholderText('请填写该行不良原因（必填）')).toBeInTheDocument();

    // Missing defect reason -> blocked
    fireEvent.click(screen.getByRole('button', { name: '提交来料检验结果' }));
    expect(inspectSpy).not.toHaveBeenCalled();

    // Fill defect reason and submit -> calls submitIqcInspection with all lines
    fireEvent.change(screen.getByLabelText('行 2 不良原因'), { target: { value: '表面划伤' } });
    fireEvent.change(screen.getByLabelText('整单不良说明'), { target: { value: '来料抽检异常' } });
    fireEvent.click(screen.getByRole('button', { name: '提交来料检验结果' }));

    await waitFor(() => {
      expect(inspectSpy).toHaveBeenCalledTimes(1);
    });
    expect(execActionSpy).not.toHaveBeenCalled();
    expect(inspectSpy).toHaveBeenCalledWith(
      '501',
      expect.objectContaining({
        expectedVersion: 2,
        conclusion: 'partial_qualified',
        defectDesc: '来料抽检异常',
        lines: [
          { lineId: '5011', qualifiedQty: 10, unqualifiedQty: 0, defectDesc: undefined },
          { lineId: '5012', qualifiedQty: 3, unqualifiedQty: 2, defectDesc: '表面划伤' },
        ],
      }),
      expect.any(String),
    );
    const iqcBanner = screen.getByTestId('pda-submit-success-banner');
    expect(iqcBanner).toHaveTextContent('来料检验提交成功');
    expect(iqcBanner).toHaveTextContent('IQC-20261203-0001');
    expect(iqcBanner.textContent?.match(/IQC-20261203-0001/g)).toHaveLength(1);
  });

  it('#107/#116 SalesWorkPage supports SO scan via resolveScanGet, lot picking from available-lots, and direct lot scan', async () => {
    setAdminAuth();
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '成品仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'F-01', name: 'F区01', warehouseId: '1' },
      { id: '12', code: 'F-02', name: 'F区02', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'resolveScanGet').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'SO-20261203-0008',
      kind: 'document',
      document: {
        pageCode: 'sal_order',
        pageName: '销售订单',
        recordId: '808',
        docNo: 'SO-20261203-0008',
        docStatus: 2,
        progress: 0,
      },
      expandedBarcodes: [],
    });
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '808',
      docNo: 'SO-20261203-0008',
      docType: 'sal_order',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '8081',
          headerId: '808',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '301',
          materialCode: 'FG-LOT-01',
          materialName: '批次成品A',
          controlType: 'lot',
          qty: 10,
          executedQty: 0,
          remainingQty: 10,
        },
        {
          id: '8082',
          headerId: '808',
          sort: 2,
          version: 1,
          progress: 0,
          materialId: '302',
          materialCode: 'FG-LOT-02',
          materialName: '批次成品B',
          controlType: 'lot',
          qty: 6,
          executedQty: 0,
          remainingQty: 6,
        },
      ],
      barcodes: [],
    });

    const getLotsSpy = vi.spyOn(pdaApi, 'getAvailableLots').mockResolvedValue([
      {
        materialId: '301',
        materialCode: 'FG-LOT-01',
        materialName: '批次成品A',
        warehouseId: '1',
        warehouseCode: 'WH01',
        warehouseName: '成品仓',
        locationId: '11',
        locationCode: 'F-01',
        locationName: 'F区01',
        lotNo: 'LOT-FEFO-01',
        onHand: 12,
        available: 8,
        expireDate: '2027-01-15',
      },
    ]);

    vi.spyOn(pdaApi, 'checkScan').mockResolvedValueOnce({
      valid: true,
      matched: true,
      rawValue: 'LOT-SCAN-02',
      kind: 'lot',
      lot: {
        materialId: '302',
        materialCode: 'FG-LOT-02',
        materialName: '批次成品B',
        warehouseId: '1',
        warehouseCode: 'WH01',
        warehouseName: '成品仓',
        locationId: '12',
        locationCode: 'F-02',
        locationName: 'F区02',
        lotNo: 'LOT-SCAN-02',
        onHand: 10,
        available: 6,
        expireDate: '2027-03-01',
      },
      expandedBarcodes: [],
    });

    const submitDocSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
      docNo: 'SD-20261203-0009',
    });

    render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'SO-20261203-0008' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByText(/当前单据：SO-20261203-0008/)).toBeInTheDocument();
    });

    // Pick lot for line 1 via available-lots
    fireEvent.click(screen.getByTestId('sales-pick-lot-btn-8081'));
    await waitFor(() => {
      expect(getLotsSpy).toHaveBeenCalledWith('301', '1', undefined, 'sal_order', '808');
      expect(screen.getByTestId('sales-lot-picker-panel')).toHaveTextContent('LOT-FEFO-01');
    });

    fireEvent.change(screen.getByLabelText('选批出库数量'), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: '确认加入批号明细' }));

    await waitFor(() => {
      expect(screen.getByText(/批次 LOT-FEFO-01/)).toBeInTheDocument();
    });

    // Direct lot scan for line 2
    fireEvent.change(scanInput, { target: { value: 'LOT-SCAN-02' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByText(/批次 LOT-SCAN-02/)).toBeInTheDocument();
    });

    // Submit and verify unbarcoded lot lines carry locationId + lotNo + sourceLineId and docNo banner shows
    fireEvent.click(screen.getByRole('button', { name: '一次性提交发货' }));
    await waitFor(() => {
      expect(submitDocSpy).toHaveBeenCalledTimes(1);
    });
    expect(submitDocSpy.mock.calls[0][0]).toBe('sal_delivery');
    expect(submitDocSpy.mock.calls[0][1]).toEqual(
      expect.objectContaining({
        sourceDocNo: 'SO-20261203-0008',
        barcodes: [],
        lines: [
          expect.objectContaining({
            materialId: '301',
            warehouseId: '1',
            locationId: '11',
            lotNo: 'LOT-FEFO-01',
            qty: 5,
            sourceLineId: '8081',
          }),
          expect.objectContaining({
            materialId: '302',
            warehouseId: '1',
            locationId: '12',
            lotNo: 'LOT-SCAN-02',
            qty: 6,
            sourceLineId: '8082',
          }),
        ],
      }),
    );
    const shipBanner = screen.getByTestId('pda-submit-success-banner');
    expect(shipBanner).toHaveTextContent('销售出库提交成功');
    expect(shipBanner).toHaveTextContent('SD-20261203-0009');
    expect(shipBanner.textContent?.match(/SD-20261203-0009/g)).toHaveLength(1);
  });

  it('#114 restores PurchaseWorkPage draft after refresh, isolates by user/TTL, clears on submit, and supports 401 redirect back to original route', async () => {
    setAdminAuth('10', 't1');
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '188',
        docNo: 'PRCV-20261203-0005',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '188',
      docNo: 'PRCV-20261203-0005',
      docType: 'pur_receive',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '1881',
          headerId: '188',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '301',
          materialCode: 'M-001',
          materialName: '紧固螺栓',
          controlType: 'item',
          qty: 10,
          executedQty: 0,
          remainingQty: 10,
        },
      ],
      barcodes: [],
    });

    const draftKey = buildPdaDraftKey('/work/purchase', 't1', '10');
    writePdaDraft(draftKey, {
      mode: 'pur_receipt',
      sourceDocType: 'pur_receive',
      selectedDoc: {
        id: '188',
        docNo: 'PRCV-20261203-0005',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        lines: [
          {
            id: '1881',
            headerId: '188',
            sort: 1,
            version: 1,
            progress: 0,
            materialId: '301',
            materialCode: 'M-001',
            materialName: '紧固螺栓',
            controlType: 'item',
            qty: 10,
            executedQty: 0,
            remainingQty: 10,
          },
        ],
        barcodes: [],
      },
      scannedEntries: [
        {
          key: 'manual::301::::1::11',
          entryMode: 'manual',
          controlType: 'item',
          barcodeCode: '',
          materialId: '301',
          materialCode: 'M-001',
          materialName: '紧固螺栓',
          qty: 4,
          warehouseId: '1',
          locationId: '11',
          sourceLineId: '1881',
        },
      ],
      warehouseId: '1',
      locationId: '11',
    });

    // Expired draft check (> 12h TTL)
    const expiredKey = buildPdaDraftKey('/work/sales', 't1', '10');
    writePdaDraft(expiredKey, { mode: 'order_ship' }, 1000, Date.now() - 5000);
    expect(readPdaDraft(expiredKey)).toBeNull();

    // Different user isolation check
    expect(readPdaDraft(buildPdaDraftKey('/work/purchase', 't1', '99'))).toBeNull();

    const submitSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
      docNo: 'PR-20261203-0005',
    });

    const { unmount } = render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    expect(await screen.findByTestId('pda-draft-restored-banner')).toHaveTextContent(
      '已恢复上次未提交的作业草稿',
    );
    expect(screen.getByText(/当前单据：PRCV-20261203-0005/)).toBeInTheDocument();
    expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: '一次性提交作业' }));
    await waitFor(() => {
      expect(submitSpy).toHaveBeenCalledTimes(1);
    });
    expect(readPdaDraft(draftKey)).toBeNull();
    unmount();

    // 401 redirect helper & LoginPage redirect back
    expect(buildLoginRedirectUrl('/work/purchase?mode=pur_iqc')).toBe(
      '/login?redirect=%2Fwork%2Fpurchase%3Fmode%3Dpur_iqc',
    );
    expect(resolveSafeRedirectPath('/work/purchase?mode=pur_iqc')).toBe(
      '/work/purchase?mode=pur_iqc',
    );
    expect(resolveSafeRedirectPath('https://evil.example/phish')).toBe('/');
    expect(resolveSafeRedirectPath('//evil.example')).toBe('/');

    const onLoginRedirectSpy = vi.fn();
    registerPdaHttpHandlers({ onLoginRedirect: onLoginRedirectSpy });
    const prevAdapter = pdaHttpClient.instance.defaults.adapter;
    const prevPathname = window.location.pathname;
    window.history.replaceState({}, '', '/work/purchase?mode=pur_iqc');
    pdaHttpClient.instance.defaults.adapter = async (config) => {
      throw {
        isAxiosError: true,
        config,
        response: { status: 401, data: { code: 401, message: '未登录' } },
      };
    };
    try {
      await expect(pdaHttpClient.get('/pda/bootstrap')).rejects.toThrow();
    } finally {
      pdaHttpClient.instance.defaults.adapter = prevAdapter;
      window.history.replaceState({}, '', prevPathname);
    }
    expect(onLoginRedirectSpy).toHaveBeenCalledWith(
      '/login?redirect=%2Fwork%2Fpurchase%3Fmode%3Dpur_iqc',
    );

    vi.spyOn(pdaApi, 'login').mockResolvedValue({
      accessToken: 'new-access',
      refreshToken: 'new-refresh',
    });
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '10',
        tenantId: 't1',
        account: 'op_10',
        name: '操作员10',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      menus: [],
      todoCounts: {},
    });

    function LocationProbe() {
      const loc = useLocation();
      return <div data-testid="restored-route">{loc.pathname + loc.search}</div>;
    }

    render(
      <MemoryRouter
        initialEntries={['/login?redirect=%2Fwork%2Fpurchase%3Fmode%3Dpur_iqc']}
      >
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/work/purchase" element={<LocationProbe />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.change(screen.getByLabelText('账号'), { target: { value: 'op_10' } });
    fireEvent.change(screen.getByLabelText('密码'), { target: { value: 'Admin@123' } });
    fireEvent.click(screen.getByRole('button', { name: '登录 PDA 终端' }));

    await waitFor(() => {
      expect(screen.getByTestId('restored-route')).toHaveTextContent(
        '/work/purchase?mode=pur_iqc',
      );
    });
  });

  it('#117 MoveTransferWorkPage defaults scanWhTarget to "from" and auto-switches to "to" after source location scan', async () => {
    setAdminAuth();
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'SRC-01', name: '源库位01', warehouseId: '1' },
      { id: '12', code: 'DST-02', name: '目标库位02', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'checkScan')
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'SRC-01',
        kind: 'location',
        location: {
          id: '11',
          code: 'SRC-01',
          name: '源库位01',
          warehouseId: '1',
          isDefault: false,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'DST-02',
        kind: 'location',
        location: {
          id: '12',
          code: 'DST-02',
          name: '目标库位02',
          warehouseId: '1',
          isDefault: false,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      });

    render(
      <MemoryRouter initialEntries={['/work/move']}>
        <MoveTransferWorkPage />
      </MemoryRouter>,
    );

    const fromBtn = screen.getByRole('button', { name: '移出/调出方' });
    const toBtn = screen.getByRole('button', { name: '移入/调入目标' });
    expect(fromBtn).toHaveAttribute('aria-pressed', 'true');
    expect(toBtn).toHaveAttribute('aria-pressed', 'false');

    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'SRC-01' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect((screen.getByLabelText('移出库位') as HTMLSelectElement).value).toBe('11');
      expect(toBtn).toHaveAttribute('aria-pressed', 'true');
    });

    fireEvent.change(scanInput, { target: { value: 'DST-02' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect((screen.getByLabelText('移入库位') as HTMLSelectElement).value).toBe('12');
    });
  });

  it('#120 extracts docNo in submit banner/footer, places PdaScanBar above todo lists, and refocuses MesWorkstationPage after start & complete', async () => {
    setAdminAuth();
    expect(extractSubmitDocNo({ docNo: 'PRCV-20261203-0005' })).toBe('PRCV-20261203-0005');
    expect(
      extractSubmitDocNo({ data: { document: { docNo: 'SD-20261203-0010' } } }),
    ).toBe('SD-20261203-0010');

    usePdaPendingSubmitStore.setState({
      pending: null,
      lastConfirmedResult: { data: { docNo: 'MOV-20261203-0003' } },
      querying: false,
    });
    const { unmount: unmountBanner } = render(
      <div>
        <PdaSubmitStatusBanner />
        <PdaSubmitFooter
          label="提交"
          status="success"
          isLocked={false}
          error={null}
          queryMessage={null}
          notFoundConfirmed={false}
          confirmedFromQuery={false}
          onSubmit={vi.fn()}
          onQueryResult={vi.fn()}
          onConfirmReset={vi.fn()}
          docNo="PRCV-20261203-0005"
          successText="采购暂收提交成功"
        />
      </div>,
    );
    expect(
      screen.getByText(/已确认服务端完成上次提交：MOV-20261203-0003/),
    ).toBeInTheDocument();
    const receiveBanner = screen.getByTestId('pda-submit-success-banner');
    expect(receiveBanner).toHaveTextContent('采购暂收提交成功');
    expect(receiveBanner).toHaveTextContent('PRCV-20261203-0005');
    expect(receiveBanner.textContent?.match(/PRCV-20261203-0005/g)).toHaveLength(1);
    unmountBanner();

    // Verify PdaScanBar appears BEFORE todo list on SalesWorkPage, MoveTransferWorkPage, OtherScrapWorkPage, StocktakeWorkPage
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);

    for (const [el, todoHeading] of [
      [<SalesWorkPage key="s" />, '待发货销售订单'],
      [<OtherScrapWorkPage key="o" />, '可选申请单据（可无源直接作业）'],
      [<StocktakeWorkPage key="st" />, /已审核盘点计划单/],
    ] as const) {
      const { unmount } = render(<MemoryRouter>{el}</MemoryRouter>);
      const scanInput = screen.getByLabelText(/扫码输入/);
      const todoHeader = screen.getByText(todoHeading);
      expect(
        scanInput.compareDocumentPosition(todoHeader) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
      unmount();
    }

    // MoveTransferWorkPage in transfer_in mode: scan bar appears before in-transit list
    const { unmount: unmountMove } = render(
      <MemoryRouter>
        <MoveTransferWorkPage />
      </MemoryRouter>,
    );
    fireEvent.click(screen.getByRole('button', { name: '调入确认' }));
    const moveScan = screen.getByLabelText(/扫码输入/);
    const moveTodos = screen.getByText(/在途待调入调拨单/);
    expect(
      moveScan.compareDocumentPosition(moveTodos) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    unmountMove();

    // MesWorkstationPage refocuses scan bar after start & complete
    const scanDto: PdaMesScanWorkOrderDto = {
      matchedBy: 'work_order',
      scannedCode: 'WO-1',
      workOrder: {
        id: '1',
        woNo: 'WO-1',
        materialId: '2',
        materialCode: 'FG-1',
        materialName: '成品',
        uomName: '件',
        planQty: 5,
        completedQty: 0,
        goodQty: 0,
        ngQty: 0,
        scrapQty: 0,
        status: 'Released',
      },
      selectedOperationId: '10',
      operations: [
        {
          woOperationId: '10',
          stepSeq: 10,
          operationCode: 'OP-1',
          operationName: '装配',
          needReport: true,
          needQc: false,
          qcCheckpointType: 'none',
          planQty: 5,
          inQty: 0,
          goodQty: 0,
          ngQty: 0,
          scrapQty: 0,
          remainingQty: 5,
          status: 'Dispatched',
        },
      ],
    };
    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/pda/mes/defects') return [];
      if (url === '/pda/mes/work-orders/scan') return scanDto;
      return [];
    });
    vi.spyOn(pdaHttpClient, 'post').mockResolvedValue({
      duplicated: false,
      docNo: 'RP-100',
      data: { reportNo: 'RP-100' },
    });

    render(
      <MemoryRouter>
        <MesWorkstationPage />
      </MemoryRouter>,
    );
    const mesScan = screen.getByLabelText(/工位扫码/);
    fireEvent.change(mesScan, { target: { value: 'WO-1' } });
    fireEvent.keyDown(mesScan, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByTestId('mes-start-btn')).toBeInTheDocument();
    });

    const startBtn = screen.getByTestId('mes-start-btn');
    startBtn.focus();
    fireEvent.click(startBtn);
    await waitFor(() => {
      expect(screen.getByTestId('mes-last-report-banner')).toHaveTextContent('RP-100');
    });
    expect(document.activeElement).toBe(mesScan);

    const completeBtn = screen.getByRole('button', { name: '提交完工报工' });
    completeBtn.focus();
    fireEvent.click(completeBtn);
    await waitFor(() => {
      expect(screen.getByTestId('pda-submit-success-banner')).toHaveTextContent('RP-100');
    });
    expect(document.activeElement).toBe(mesScan);
  });
});
