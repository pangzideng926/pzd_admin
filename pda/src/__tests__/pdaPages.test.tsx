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
      expect(screen.getByText('作业首页')).toBeInTheDocument();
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
    expect(screen.queryByText('销售发货')).not.toBeInTheDocument();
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
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent(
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
      expect(screen.getByText('条码生成')).toBeInTheDocument();
    });
    for (const label of [
      '采购收货',
      '销售发货',
      '同仓移库',
      '其他入库',
      '盘点',
      '条码生成',
      '装箱',
      '万能扫码',
      '现存量',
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
    fireEvent.click(screen.getByRole('button', { name: '设置' }));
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

    const fifoLabel = screen.getByTestId('sales-fifo-override-label');
    expect(fifoLabel).toHaveClass('min-h-11');
    const fifoCheckbox = screen.getByRole('checkbox', { name: '允许先进先出越序出库' });
    expect(fifoCheckbox).toHaveClass('min-h-11');
    expect(fifoCheckbox).toHaveAttribute('aria-checked', 'false');
    fireEvent.click(fifoCheckbox);
    expect(fifoCheckbox).toHaveAttribute('aria-checked', 'true');
    const reasonInput = screen.getByPlaceholderText('请输入越序原因（FIFO 警告/授权必填）');
    expect(reasonInput).toHaveClass('h-10');
    fireEvent.click(fifoCheckbox);
    expect(fifoCheckbox).toHaveAttribute('aria-checked', 'false');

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

  it('PurchaseWorkPage supports warehouse/location scan, manual qty for item material, dock label reprint, and camera modal', async () => {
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
      { id: '1', code: 'WH01', name: '主仓', locationRequired: true },
      { id: '2', code: 'WH02', name: '二号仓', locationRequired: true },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockImplementation(async (whId) =>
      whId === '2'
        ? [{ id: '21', code: 'B-02', name: 'B区02', warehouseId: '2', isDefault: true }]
        : [{ id: '11', code: 'A-01', name: 'A区01', warehouseId: '1', isDefault: true }],
    );
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '188',
        docNo: 'PO-20261202-0099',
        docType: 'pur_receive',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        remainingQty: 15,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '188',
      docNo: 'PO-20261202-0099',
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
          materialCode: 'MAT-ITEM-301',
          materialName: '紧固螺栓',
          controlType: 'item',
          qty: 15,
          executedQty: 0,
          remainingQty: 15,
        },
      ],
      barcodes: [],
    });

    const checkScanSpy = vi
      .spyOn(pdaApi, 'checkScan')
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'WH02',
        kind: 'warehouse',
        warehouse: {
          id: '2',
          code: 'WH02',
          name: '二号仓',
          type: 'normal',
          locationRequired: true,
          status: 1,
          defaultLocationId: '21',
          defaultLocationCode: 'B-02',
          defaultLocationName: 'B区02',
        },
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'B-02',
        kind: 'location',
        location: {
          id: '21',
          code: 'B-02',
          name: 'B区02',
          warehouseId: '2',
          warehouseCode: 'WH02',
          warehouseName: '二号仓',
          isDefault: true,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      });

    const reprintSpy = vi.spyOn(pdaApi, 'reprintBarcode').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k1',
      data: {
        barcode: {
          id: '501',
          code: 'L-20261202-0001',
          kind: 'lot',
          materialId: '302',
          materialCode: 'MAT-LOT-01',
          materialName: '铝型材',
          qty: 10,
          flowStatus: 'received',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 2,
          isHeld: false,
        },
      },
    });
    const submitDocSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
    });
    window.print = vi.fn();

    render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    // 1. Scan bar is immediately rendered & autofocused before selecting any doc
    const scanInput = screen.getByPlaceholderText('请扫描待办单据号 / 仓库 / 库位编码');
    expect(document.activeElement).toBe(scanInput);

    // Camera modal button opens fallback view cleanly
    fireEvent.click(screen.getByRole('button', { name: '摄像头扫码' }));
    expect(await screen.findByTestId('pda-camera-modal')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '关闭摄像头扫码' }));
    expect(screen.queryByTestId('pda-camera-modal')).not.toBeInTheDocument();

    // Select todo doc -> scan warehouse & location codes directly
    await waitFor(() => {
      expect(screen.getByText('PO-20261202-0099')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('PO-20261202-0099'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：PO-20261202-0099/)).toBeInTheDocument();
    });

    const activeScanInput = screen.getByPlaceholderText('请扫描条码 / 箱码 / 库位码 / 单号');
    fireEvent.change(activeScanInput, { target: { value: 'WH02' } });
    fireEvent.keyDown(activeScanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(checkScanSpy).toHaveBeenCalledTimes(1);
    });
    expect((screen.getByLabelText('入库/收货仓库') as HTMLSelectElement).value).toBe('2');

    fireEvent.change(activeScanInput, { target: { value: 'B-02' } });
    fireEvent.keyDown(activeScanInput, { key: 'Enter' });
    await waitFor(() => {
      expect((screen.getByLabelText('目标库位') as HTMLSelectElement).value).toBe('21');
    });

    // 2. Manual qty receiving for unbarcoded item material -> submits with barcodes: []
    fireEvent.click(screen.getByRole('button', { name: '无码手填数量' }));
    const qtyInput = await screen.findByLabelText('无码手填数量');
    fireEvent.change(qtyInput, { target: { value: '8' } });
    fireEvent.click(screen.getByRole('button', { name: '加入无码收货明细' }));

    await waitFor(() => {
      expect(screen.getByText('无码手工')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '一次性提交作业' }));
    await waitFor(() => {
      expect(submitDocSpy).toHaveBeenCalledTimes(1);
    });
    expect(submitDocSpy.mock.calls[0][1]).toEqual(
      expect.objectContaining({
        warehouseId: '2',
        lines: [
          expect.objectContaining({
            materialId: '301',
            qty: 8,
            warehouseId: '2',
            locationId: '21',
          }),
        ],
        barcodes: [],
      }),
    );

    // 3. Receiving dock on-site reprint opens PdaLabelPrintSheet and prints with terminal='Pda'
    fireEvent.click(screen.getByRole('button', { name: '收货口打标/补打' }));
    const printSheet = await screen.findByTestId('pda-label-print-sheet');
    expect(printSheet).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '补打已有条码' }));
    fireEvent.change(screen.getByPlaceholderText('输入或粘贴 U-/L-/C- 条码号'), {
      target: { value: 'L-20261202-0001' },
    });
    fireEvent.click(screen.getByRole('button', { name: '确认补打并预览打印' }));

    await waitFor(() => {
      expect(reprintSpy).toHaveBeenCalledWith(
        'L-20261202-0001',
        expect.objectContaining({ copies: 1, terminal: 'Pda' }),
        expect.any(String),
      );
    });
    expect(await screen.findByTestId('pda-label-print-area')).toBeInTheDocument();
    expect(window.print).toHaveBeenCalled();
  });

  it('PurchaseWorkPage manual unit qty N hints auto-generation, displays generated unit barcodes, supports one-click reprint, and avoids raw internal codes', async () => {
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
      { id: '1', code: 'WH01', name: '主仓', locationRequired: true },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1', isDefault: true },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '288',
        docNo: 'PO-20261203-0001',
        docType: 'pur_order',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
        remainingQty: 5,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '288',
      docNo: 'PO-20261203-0001',
      docType: 'pur_order',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '2881',
          headerId: '288',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '401',
          materialCode: 'MAT-UNIT-401',
          materialName: '单品伺服电机',
          controlType: 'unit',
          uomName: '台',
          qty: 5,
          executedQty: 0,
          remainingQty: 5,
        },
      ],
      barcodes: [],
    });

    const submitDocSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
      generatedBarcodes: [
        {
          id: '9001',
          code: 'U-20261203-0001',
          kind: 'unit',
          materialId: '401',
          materialCode: 'MAT-UNIT-401',
          materialName: '单品伺服电机',
          lotNo: 'LOT-U-1',
          qty: 1,
          uomName: '台',
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          warehouseName: '主仓',
          locationCode: 'A-01',
          printCount: 0,
          isHeld: false,
        },
        {
          id: '9002',
          code: 'U-20261203-0002',
          kind: 'unit',
          materialId: '401',
          materialCode: 'MAT-UNIT-401',
          materialName: '单品伺服电机',
          lotNo: 'LOT-U-1',
          qty: 1,
          uomName: '台',
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          warehouseName: '主仓',
          locationCode: 'A-01',
          printCount: 0,
          isHeld: false,
        },
        {
          id: '9003',
          code: 'U-20261203-0003',
          kind: 'unit',
          materialId: '401',
          materialCode: 'MAT-UNIT-401',
          materialName: '单品伺服电机',
          lotNo: 'LOT-U-1',
          qty: 1,
          uomName: '台',
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          warehouseName: '主仓',
          locationCode: 'A-01',
          printCount: 0,
          isHeld: false,
        },
      ],
    });
    const printReqSpy = vi.spyOn(pdaApi, 'submitPrintRequest').mockResolvedValue({});
    window.print = vi.fn();

    render(
      <MemoryRouter initialEntries={['/work/purchase']}>
        <PurchaseWorkPage />
      </MemoryRouter>,
    );

    // Source doc type buttons should render Chinese labels instead of raw codes
    expect(screen.queryByRole('button', { name: 'pur_receive' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: '采购暂收单' })).toBeInTheDocument();

    await waitFor(() => {
      expect(screen.getByText('PO-20261203-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('PO-20261203-0001'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：PO-20261203-0001/)).toBeInTheDocument();
    });

    // Open manual qty editor on unit line
    const manualBtn = screen.getByRole('button', { name: '无码手填数量' });
    expect(manualBtn.className).toContain('min-h-10');
    fireEvent.click(manualBtn);

    const qtyInput = await screen.findByLabelText('无码手填数量');
    // Decimal qty rejected in UI
    fireEvent.change(qtyInput, { target: { value: '1.5' } });
    fireEvent.click(screen.getByRole('button', { name: /加入/ }));
    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent('正整数');

    // Valid integer N=3 -> clear hint
    fireEvent.change(qtyInput, { target: { value: '3' } });
    expect(screen.getByTestId('pda-manual-qty-panel')).toHaveTextContent(
      '将自动生成 3 个单品码并入库',
    );
    fireEvent.change(screen.getByLabelText('无码手填批次'), { target: { value: 'LOT-U-1' } });
    fireEvent.click(screen.getByRole('button', { name: /加入/ }));

    fireEvent.click(screen.getByRole('button', { name: '一次性提交作业' }));
    await waitFor(() => {
      expect(submitDocSpy).toHaveBeenCalledTimes(1);
    });
    expect(submitDocSpy.mock.calls[0][1]).toEqual(
      expect.objectContaining({
        lines: [
          expect.objectContaining({
            materialId: '401',
            qty: 3,
            lotNo: 'LOT-U-1',
            autoGenerateUnitBarcodes: true,
          }),
        ],
        barcodes: [],
      }),
    );

    // Displays generated unit barcodes & supports one-click batch print
    const genCard = await screen.findByTestId('pda-generated-unit-barcodes');
    expect(genCard).toHaveTextContent('U-20261203-0001');
    expect(genCard).toHaveTextContent('U-20261203-0002');
    expect(genCard).toHaveTextContent('U-20261203-0003');

    fireEvent.click(screen.getByRole('button', { name: '一键全部补打标签' }));
    await waitFor(() => {
      expect(printReqSpy).toHaveBeenCalledWith(
        expect.objectContaining({
          templateCode: 'bc_unit_label',
          terminal: 'Pda',
          bizIds: ['U-20261203-0001', 'U-20261203-0002', 'U-20261203-0003'],
        }),
      );
    });
    expect(await screen.findByTestId('pda-label-print-area')).toBeInTheDocument();
  });
});
