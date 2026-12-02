import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClientError } from '@shared/api/client';
import { MenuClient, MenuType } from '@shared/api/types';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import { PdaShell } from '@/components/PdaShell';
import BarcodeWorkPage from '@/pages/BarcodeWorkPage';
import ContainerWorkPage from '@/pages/ContainerWorkPage';
import HomePage from '@/pages/HomePage';
import LoginPage from '@/pages/LoginPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import ScanResolvePage from '@/pages/ScanResolvePage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';

describe('PDA pages integration flows', () => {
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

  it('LoginPage submits client="app", stores bootstrap mobile menus, and navigates home', async () => {
    const loginSpy = vi.spyOn(pdaApi, 'login').mockResolvedValue({
      accessToken: 'pda-access',
      refreshToken: 'pda-refresh',
    });
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '1',
        tenantId: '100',
        account: 'pda_op',
        name: '张三',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['lc:pur_receipt:select', 'lc:stk_plan:select'],
      menus: [
        {
          id: 'm1',
          type: MenuType.Menu,
          title: 'Web报表',
          path: '/web-only',
          sort: 1,
          visible: true,
          client: MenuClient.Web,
        },
        {
          id: 'm2',
          type: MenuType.Menu,
          title: '采购入库',
          path: '/work/purchase',
          sort: 2,
          visible: true,
          client: MenuClient.Mobile,
        },
      ],
      todoCounts: { pur_receive: 3, stk_plan: 1 },
    });

    render(
      <MemoryRouter initialEntries={['/login']}>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/" element={<HomePage />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.change(screen.getByLabelText('账号'), { target: { value: 'pda_op' } });
    fireEvent.change(screen.getByLabelText('密码'), { target: { value: 'pass123' } });
    fireEvent.click(screen.getByRole('button', { name: '登录 PDA 终端' }));

    await waitFor(() => {
      expect(screen.getByText('WMS 作业工作台')).toBeInTheDocument();
    });

    expect(loginSpy).toHaveBeenCalledWith({
      tenantCode: 'default',
      account: 'pda_op',
      password: 'pass123',
    });
    // Web-only menu is filtered out by filterMobileMenus
    expect(usePdaAuthStore.getState().menus).toHaveLength(1);
    expect(usePdaAuthStore.getState().menus[0].title).toBe('采购入库');
    // Todo badge rendered
    expect(screen.getByTestId('todo-badge-purchase')).toHaveTextContent('3');
    // Permission-filtered tile without permission is hidden
    expect(screen.queryByText('销售发货/退货')).not.toBeInTheDocument();
  });

  it('PurchaseWorkPage rejects mismatched material scan with red error banner and locks on timeout', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      tenantCode: 'default',
      meLoaded: true,
    });

    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '10', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '88',
        docNo: 'PRCV-20261201-0001',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        remainingQty: 10,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '88',
      docNo: 'PRCV-20261201-0001',
      docType: 'pur_receive',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '881',
          headerId: '88',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          qty: 10,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });

    const checkScanSpy = vi
      .spyOn(pdaApi, 'checkScan')
      .mockResolvedValueOnce({
        valid: false,
        matched: true,
        errorCode: 'material_mismatch',
        reason: '扫到的物料是 M-002，与订单物料不符',
        rawValue: 'BC-M002',
        kind: 'lot',
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'BC-M001',
        kind: 'lot',
        barcode: {
          id: '501',
          code: 'BC-M001',
          kind: 'lot',
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          lotNo: 'LOT-1',
          qty: 10,
          flowStatus: 'received',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
        expandedBarcodes: [],
      });

    const timeoutErr = new ApiClientError('timeout', -1, undefined, { code: 'ECONNABORTED' });
    const submitDocSpy = vi.spyOn(pdaApi, 'submitDocument').mockRejectedValueOnce(timeoutErr);

    render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('PRCV-20261201-0001')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByText('PRCV-20261201-0001'));

    await waitFor(() => {
      expect(screen.getByText(/当前单据：PRCV-20261201-0001/)).toBeInTheDocument();
    });

    // 1. Scan mismatched barcode
    const scanInput = screen.getByPlaceholderText('请扫描条码 / 箱码 / 库位码 / 单号');
    fireEvent.change(scanInput, { target: { value: 'BC-M002' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
        '扫到的物料是 M-002，与订单物料不符',
      );
    });
    expect(screen.getByText('尚未扫描条码或容器')).toBeInTheDocument();

    // 2. Scan valid barcode
    fireEvent.change(scanInput, { target: { value: 'BC-M001' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
      expect(screen.getAllByText('BC-M001').length).toBeGreaterThanOrEqual(1);
    });
    expect(checkScanSpy).toHaveBeenCalledTimes(2);
    expect(checkScanSpy).toHaveBeenNthCalledWith(
      1,
      expect.objectContaining({
        scanValue: 'BC-M002',
        docType: 'pur_receipt',
        alreadyScannedBarcodes: [],
      }),
    );
    expect(checkScanSpy).toHaveBeenNthCalledWith(
      2,
      expect.objectContaining({
        scanValue: 'BC-M001',
        docType: 'pur_receipt',
        alreadyScannedBarcodes: [],
      }),
    );

    // 3. Submit -> times out -> enters pending_confirm & locks submit button
    fireEvent.click(screen.getByRole('button', { name: '一次性提交作业' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-pending-confirm-banner')).toBeInTheDocument();
    });
    expect(submitDocSpy).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('button', { name: '待确认（已锁定）' })).toBeDisabled();
    expect(screen.getAllByRole('button', { name: '查询提交结果' }).length).toBeGreaterThanOrEqual(1);
  });

  it('StocktakeWorkPage submits counted qty with Idempotency-Key', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      tenantCode: 'default',
      meLoaded: true,
    });

    vi.spyOn(pdaApi, 'getTodos')
      .mockResolvedValueOnce([
        {
          id: '700',
          docNo: 'STK-20261201-0001',
          docType: 'stk_plan',
          docStatus: 2,
          progress: 0,
          linesCount: 1,
        },
      ])
      .mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '700',
      docNo: 'STK-20261201-0001',
      docType: 'stk_plan',
      docStatus: 2,
      progress: 0,
      lines: [
        {
          id: '7001',
          headerId: '700',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          locationId: '10',
          locationCode: 'A-01',
          qty: 20,
          bookQty: 20,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });
    const countSpy = vi.spyOn(pdaApi, 'submitStocktakeCount').mockResolvedValue({
      duplicated: false,
    });

    render(
      <MemoryRouter initialEntries={['/work/stocktake']}>
        <StocktakeWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('STK-20261201-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('STK-20261201-0001'));

    await waitFor(() => {
      expect(screen.getByLabelText('行 1 初盘数')).toBeInTheDocument();
    });

    fireEvent.change(screen.getByLabelText('行 1 初盘数'), { target: { value: '18' } });
    fireEvent.click(screen.getByRole('button', { name: '提交盘点并生成差异单' }));

    await waitFor(() => {
      expect(countSpy).toHaveBeenCalledTimes(1);
    });
    expect(countSpy.mock.calls[0][0]).toBe('700');
    expect(countSpy.mock.calls[0][1]).toEqual({
      lines: [
        {
          lineId: '7001',
          firstCountQty: 18,
          recountQty: undefined,
        },
      ],
      submit: true,
    });
    expect(countSpy.mock.calls[0][2]).toBeTruthy();

    await waitFor(() => {
      expect(screen.getByText('暂无待盘点计划单')).toBeInTheDocument();
    });
    expect(screen.queryByLabelText('行 1 初盘数')).not.toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('作业提交成功');
  });

  it('ScanResolvePage renders container and all expandedBarcodes', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      tenantCode: 'default',
      meLoaded: true,
    });

    vi.spyOn(pdaApi, 'resolveScanGet').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'BOX-99',
      kind: 'container',
      container: {
        id: '99',
        barcodeId: '990',
        code: 'BOX-99',
        containerTypeId: '1',
        containerTypeName: '标准周转箱',
        kind: 'box',
        capacityMode: 'qty',
        capacity: 50,
        allowNest: false,
        status: 'in_use',
        warehouseName: '主仓',
        locationCode: 'A-01',
        directItemCount: 2,
        totalBarcodeCount: 2,
        totalQty: 12,
        isHeld: false,
      },
      expandedBarcodes: [
        {
          id: '1',
          code: 'BC-A1',
          kind: 'lot',
          materialCode: 'M-001',
          materialName: '铝板',
          lotNo: 'L-1',
          qty: 7,
          flowStatus: 'in_stock',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
        {
          id: '2',
          code: 'BC-A2',
          kind: 'lot',
          materialCode: 'M-001',
          materialName: '铝板',
          lotNo: 'L-1',
          qty: 5,
          flowStatus: 'in_stock',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
      ],
    });

    render(
      <MemoryRouter initialEntries={['/scan?code=BOX-99']}>
        <ScanResolvePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('全部展开内容物（2 条）')).toBeInTheDocument();
    });
    expect(screen.getByText('BC-A1')).toBeInTheDocument();
    expect(screen.getByText('BC-A2')).toBeInTheDocument();
  });

  it('BarcodeWorkPage generates barcodes and ContainerWorkPage packs container with Idempotency-Key', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      tenantCode: 'default',
      meLoaded: true,
    });

    const snowflakeMaterialId = '2127449153423413248';
    vi.spyOn(pdaApi, 'lookupMaterials').mockResolvedValue([
      { id: snowflakeMaterialId, code: 'M-001', name: '铝板' },
    ]);
    const genSpy = vi.spyOn(pdaApi, 'generateBarcodes').mockResolvedValue({ duplicated: false });

    const { unmount } = render(
      <MemoryRouter initialEntries={['/work/barcode']}>
        <BarcodeWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByLabelText('选择物料')).toBeInTheDocument();
    });
    const materialSelect = screen.getByLabelText('选择物料') as HTMLSelectElement;
    fireEvent.change(materialSelect, { target: { value: snowflakeMaterialId } });
    expect(materialSelect.value).toBe(snowflakeMaterialId);
    fireEvent.click(screen.getByRole('button', { name: '确认生成条码' }));

    await waitFor(() => {
      expect(genSpy).toHaveBeenCalledTimes(1);
    });
    expect(genSpy.mock.calls[0][0]).toMatchObject({
      kind: 'lot',
      materialId: snowflakeMaterialId,
      totalQty: 10,
      perPackQty: 5,
    });
    expect(genSpy.mock.calls[0][1]).toBeTruthy();
    unmount();

    vi.spyOn(pdaApi, 'getContainerDetail').mockResolvedValue({
      container: {
        id: '50',
        barcodeId: '500',
        code: 'BOX-50',
        containerTypeId: '1',
        kind: 'box',
        capacityMode: 'qty',
        capacity: 100,
        allowNest: false,
        status: 'empty',
        directItemCount: 0,
        totalBarcodeCount: 0,
        totalQty: 0,
        isHeld: false,
      },
      items: [],
      childContainers: [],
      expandedBarcodes: [],
    });
    const packSpy = vi.spyOn(pdaApi, 'packContainer').mockResolvedValue({ duplicated: false });

    render(
      <MemoryRouter initialEntries={['/work/container']}>
        <ContainerWorkPage />
      </MemoryRouter>,
    );

    const scanInput = screen.getByPlaceholderText('先扫描源容器码');
    fireEvent.change(scanInput, { target: { value: 'BOX-50' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText(/容器：BOX-50/)).toBeInTheDocument();
    });

    const itemScanInput = screen.getByPlaceholderText('扫描条码或子容器码');
    fireEvent.change(itemScanInput, { target: { value: 'BC-001' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText('BC-001 ×')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '确认装箱' }));
    await waitFor(() => {
      expect(packSpy).toHaveBeenCalledTimes(1);
    });
    expect(packSpy.mock.calls[0][0]).toBe('BOX-50');
    expect(packSpy.mock.calls[0][1]).toEqual({ targetCodes: ['BC-001'] });
    expect(packSpy.mock.calls[0][2]).toBeTruthy();
  });

  it('HomePage renders all 9 tiles including barcode:* permissions', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      user: {
        id: '1',
        tenantId: '1',
        account: 'operator',
        name: '仓管员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: [
        'lc:pur_receipt:select',
        'lc:sal_delivery:select',
        'lc:inv_move:select',
        'lc:oth_in:select',
        'lc:stk_plan:select',
        'barcode:barcode:select',
        'barcode:container:select',
        'inv:balance:select',
      ],
      tenantCode: 'default',
    });

    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: usePdaAuthStore.getState().user!,
      menus: [],
      permissions: usePdaAuthStore.getState().permissions,
      todoCounts: { pur_receive: 2 },
      params: {},
    });

    render(
      <MemoryRouter initialEntries={['/']}>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('条码现场作业')).toBeInTheDocument();
    });
    for (const label of [
      '采购暂收/入库',
      '销售发货/退货',
      '移库与调拨',
      '其他出入/报废',
      '盘点扫码录入',
      '条码现场作业',
      '容器装拆转箱',
      '万能扫码解析',
      '现存量与履历',
    ]) {
      expect(screen.getByText(label)).toBeInTheDocument();
    }
  });

  it('PdaShell auto-bootstraps user info when accessToken exists and meLoaded is false', async () => {
    usePdaAuthStore.setState({
      accessToken: 'persisted-token',
      meLoaded: false,
      user: null,
      permissions: [],
      tenantCode: 'default',
    });

    const bootSpy = vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '平台超级管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: ['*'],
      todoCounts: {},
      params: {},
    });

    render(
      <MemoryRouter initialEntries={['/work/barcode']}>
        <PdaShell title="条码现场作业">
          <div>child</div>
        </PdaShell>
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(bootSpy).toHaveBeenCalledTimes(1);
    });
    await waitFor(() => {
      expect(screen.getByText('作业员：平台超级管理员')).toBeInTheDocument();
    });
  });

  it('SalesWorkPage refreshes selectedDoc after action and clears selection when removed from todos (#66)', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
      tenantCode: 'default',
      meLoaded: true,
    });

    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    const getTodosSpy = vi
      .spyOn(pdaApi, 'getTodos')
      .mockResolvedValueOnce([]) // initial order_ship load
      .mockResolvedValueOnce([
        {
          id: '900',
          docNo: 'SD-20261202-0001',
          docType: 'sal_delivery',
          docStatus: 2,
          progress: 0,
          remainingQty: 10,
        },
      ]) // switch to delivery_exec
      .mockResolvedValueOnce([
        {
          id: '900',
          docNo: 'SD-20261202-0001',
          docType: 'sal_delivery',
          docStatus: 2,
          progress: 1,
          remainingQty: 6,
        },
      ]) // after 1st partial execute -> still in todos
      .mockResolvedValueOnce([]); // after 2nd execute -> removed from todos

    const getDocSpy = vi
      .spyOn(pdaApi, 'getDocument')
      .mockResolvedValueOnce({
        id: '900',
        docNo: 'SD-20261202-0001',
        docType: 'sal_delivery',
        docStatus: 2,
        progress: 0,
        version: 1,
        lines: [],
        barcodes: [],
      })
      .mockResolvedValueOnce({
        id: '900',
        docNo: 'SD-20261202-0001',
        docType: 'sal_delivery',
        docStatus: 2,
        progress: 1,
        version: 2,
        lines: [],
        barcodes: [],
      });

    const execSpy = vi
      .spyOn(pdaApi, 'executeDocumentAction')
      .mockResolvedValue({ duplicated: false });

    render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByRole('button', { name: '发货单出库' }));

    await waitFor(() => {
      expect(screen.getByText('SD-20261202-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('SD-20261202-0001'));

    await waitFor(() => {
      expect(screen.getByText('已选')).toBeInTheDocument();
    });

    // 1st execution -> version=1 submitted, then selectedDoc refreshed to version=2
    fireEvent.click(screen.getByRole('button', { name: '执行发货出库' }));
    await waitFor(() => {
      expect(execSpy).toHaveBeenCalledTimes(1);
    });
    expect(execSpy.mock.calls[0][3]).toEqual(expect.objectContaining({ expectedVersion: 1 }));

    await waitFor(() => {
      expect(getDocSpy).toHaveBeenCalledTimes(2);
    });
    expect(screen.getByText('已选')).toBeInTheDocument();

    // Reset submit guard or trigger next action after clearing confirmation state -> check version=2 & clears selection when todos becomes []
    fireEvent.click(screen.getByRole('button', { name: '执行发货出库' }));
    await waitFor(() => {
      expect(execSpy).toHaveBeenCalledTimes(2);
    });
    expect(execSpy.mock.calls[1][3]).toEqual(expect.objectContaining({ expectedVersion: 2 }));

    await waitFor(() => {
      expect(screen.getByText('暂无待办单据')).toBeInTheDocument();
    });
    expect(screen.queryByText('已选')).not.toBeInTheDocument();
    expect(getTodosSpy).toHaveBeenCalledTimes(4);
  });
});
