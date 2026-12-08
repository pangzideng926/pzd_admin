import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import BarcodeWorkPage from '@/pages/BarcodeWorkPage';
import OtherScrapWorkPage from '@/pages/OtherScrapWorkPage';
import StocktakeWorkPage from '@/pages/StocktakeWorkPage';

function setupAuth(params: Record<string, unknown> = {}) {
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    activeTenantId: '1',
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
    permissions: ['*'],
    enableMes: false,
    params,
    user: {
      id: '1',
      tenantId: '1',
      account: 'wms_op',
      name: '仓管员',
      status: 1,
      isSuperAdmin: true,
      isTenantAdmin: true,
    },
  });
}

describe('Wave 2 PDA WMS enhancements (#112, #113, #130)', () => {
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

  it('stores stocktakeBlindCount and scrapPdaRequireApproval in pdaAuthStore on bootstrap', () => {
    usePdaAuthStore.getState().setBootstrap({
      user: {
        id: '1',
        tenantId: '1',
        account: 'wms_op',
        name: '仓管员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['*'],
      menus: [],
      params: {
        stocktakeBlindCount: true,
        scrapPdaRequireApproval: true,
      },
    });

    const storedParams = usePdaAuthStore.getState().params;
    expect(storedParams.stocktakeBlindCount).toBe(true);
    expect(storedParams.scrapPdaRequireApproval).toBe(true);
  });

  it('#112 StocktakeWorkPage enforces blind mode, accumulates repeat scans, passes diffReason, and audits diff doc', async () => {
    setupAuth({ stocktakeBlindCount: true });

    vi.spyOn(pdaApi, 'getTodos')
      .mockResolvedValueOnce([
        {
          id: '710',
          docNo: 'STK-20261203-0010',
          docType: 'stk_plan',
          docStatus: 2,
          progress: 0,
          linesCount: 1,
        },
      ])
      .mockResolvedValue([]);

    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '710',
      docNo: 'STK-20261203-0010',
      docType: 'stk_plan',
      docStatus: 2,
      progress: 0,
      version: 3,
      lines: [
        {
          id: '7101',
          headerId: '710',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          locationId: '10',
          locationCode: 'A-01',
          lotNo: 'LOT-01',
          qty: 20,
          bookQty: 20,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });

    const resolveSpy = vi
      .spyOn(pdaApi, 'resolveScanGet')
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'U-001',
        kind: 'unit',
        barcode: {
          id: 'b1',
          code: 'U-001',
          kind: 'unit',
          materialId: '101',
          materialCode: 'M-001',
          locationId: '10',
          lotNo: 'LOT-01',
          qty: 1,
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'L-001',
        kind: 'lot',
        barcode: {
          id: 'b2',
          code: 'L-001',
          kind: 'lot',
          materialId: '101',
          materialCode: 'M-001',
          locationId: '10',
          lotNo: 'LOT-01',
          qty: 2,
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
        expandedBarcodes: [],
      });

    const countSpy = vi.spyOn(pdaApi, 'submitStocktakeCount').mockResolvedValue({
      duplicated: false,
      docNo: 'SDIFF-20261203-0001',
      diffDocId: '8801',
      diffDocNo: 'SDIFF-20261203-0001',
    });

    const auditSpy = vi.spyOn(pdaApi, 'auditStocktakeDiff').mockResolvedValue({
      duplicated: false,
      docNo: 'SDIFF-20261203-0001',
    });

    render(
      <MemoryRouter initialEntries={['/work/stocktake']}>
        <StocktakeWorkPage />
      </MemoryRouter>,
    );

    expect(screen.getByTestId('stocktake-blind-badge')).toHaveTextContent('盲盘模式已启用');
    expect(screen.queryByRole('button', { name: /关闭盲盘模式/ })).not.toBeInTheDocument();

    await waitFor(() => {
      expect(screen.getByText('STK-20261203-0010')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('STK-20261203-0010'));

    await waitFor(() => {
      expect(screen.getByLabelText('行 1 初盘数')).toBeInTheDocument();
    });

    // Blind mode hides bookQty everywhere
    expect(screen.queryByText(/账面：20/)).not.toBeInTheDocument();
    expect(screen.queryByText(/账面数量/)).not.toBeInTheDocument();

    // First scan (+1)
    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'U-001' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent('累计实盘：1');
    });
    expect(screen.getByTestId('pda-scan-feedback')).not.toHaveTextContent('账面');
    expect((screen.getByLabelText('行 1 初盘数') as HTMLInputElement).value).toBe('1');

    // Repeat scan (+2) -> accumulates to 3
    fireEvent.change(scanInput, { target: { value: 'L-001' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });

    await waitFor(() => {
      expect(resolveSpy).toHaveBeenCalledTimes(2);
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent('累计实盘：3');
    });
    expect((screen.getByLabelText('行 1 初盘数') as HTMLInputElement).value).toBe('3');

    // Select preset header diff reason & line diff reason
    fireEvent.click(screen.getByRole('button', { name: '损耗/破损' }));
    fireEvent.change(screen.getByLabelText('行 1 差异原因'), {
      target: { value: '现场破损少计' },
    });

    fireEvent.click(screen.getByRole('button', { name: '提交盘点并生成差异单' }));

    await waitFor(() => {
      expect(countSpy).toHaveBeenCalledTimes(1);
    });
    expect(countSpy.mock.calls[0][0]).toBe('710');
    expect(countSpy.mock.calls[0][1]).toEqual({
      expectedVersion: 3,
      diffReason: '损耗/破损',
      lines: [
        {
          lineId: '7101',
          firstCountQty: 3,
          recountQty: undefined,
          diffReason: '现场破损少计',
        },
      ],
      submit: true,
    });

    // Diff document card appears and supports one-click audit
    const diffCard = await screen.findByTestId('stocktake-diff-audit-card');
    expect(diffCard).toHaveTextContent('SDIFF-20261203-0001');

    fireEvent.change(screen.getByLabelText('差异单审核原因'), {
      target: { value: '盘亏核销确认' },
    });
    fireEvent.click(screen.getByRole('button', { name: '审核差异单' }));

    await waitFor(() => {
      expect(auditSpy).toHaveBeenCalledTimes(1);
    });
    expect(auditSpy.mock.calls[0][0]).toBe('8801');
    expect(auditSpy.mock.calls[0][1]).toEqual({ diffReason: '盘亏核销确认' });
    expect(auditSpy.mock.calls[0][2]).toBeTruthy();

    expect(await screen.findByTestId('stocktake-diff-audited-banner')).toHaveTextContent(
      'SDIFF-20261203-0001',
    );
  });

  it('#112 StocktakeWorkPage allows manual blind mode toggle when system param is false', async () => {
    setupAuth({ stocktakeBlindCount: false });
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '711',
        docNo: 'STK-20261203-0011',
        docType: 'stk_plan',
        docStatus: 2,
        progress: 0,
        linesCount: 1,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '711',
      docNo: 'STK-20261203-0011',
      docType: 'stk_plan',
      docStatus: 2,
      progress: 0,
      lines: [
        {
          id: '7111',
          headerId: '711',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          qty: 15,
          bookQty: 15,
          executedQty: 0,
        },
      ],
      barcodes: [],
    });

    render(
      <MemoryRouter initialEntries={['/work/stocktake']}>
        <StocktakeWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('STK-20261203-0011')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('STK-20261203-0011'));
    await waitFor(() => {
      expect(screen.getByText('账面：15')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '切换盲盘模式' }));
    expect(screen.getByTestId('stocktake-blind-badge')).toHaveTextContent('盲盘模式已启用');
    expect(screen.queryByText('账面：15')).not.toBeInTheDocument();
  });

  it('#113 OtherScrapWorkPage validates scrap reason and submits draft when scrapPdaRequireApproval=true', async () => {
    setupAuth({ scrapPdaRequireApproval: true });
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'checkScan').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'BC-SCRAP-1',
      kind: 'lot',
      barcode: {
        id: '601',
        code: 'BC-SCRAP-1',
        kind: 'lot',
        materialId: '201',
        materialCode: 'M-201',
        materialName: '铜管',
        lotNo: 'LOT-S1',
        qty: 4,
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

    const submitSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
      docNo: 'SCR-20261203-0008',
    });

    render(
      <MemoryRouter initialEntries={['/work/other']}>
        <OtherScrapWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByRole('button', { name: '报废执行' }));

    expect(screen.getByTestId('scrap-approval-notice')).toHaveTextContent(
      '当前需审批：提交后生成报废草稿单待审核',
    );
    expect(screen.getByRole('button', { name: '提交报废草稿（待审核）' })).toBeInTheDocument();

    // Scan barcode first
    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'BC-SCRAP-1' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
    });

    // Empty scrap reason -> blocked
    fireEvent.click(screen.getByRole('button', { name: '提交报废草稿（待审核）' }));
    expect(submitSpy).not.toHaveBeenCalled();
    expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent('报废原因');

    // Select preset reason '过期报废' and customize detail
    fireEvent.click(screen.getByRole('button', { name: '过期报废' }));
    expect((screen.getByLabelText('报废类型') as HTMLSelectElement).value).toBe('expired');
    fireEvent.change(screen.getByLabelText('报废原因说明'), {
      target: { value: '超过保质期 6 个月' },
    });

    fireEvent.click(screen.getByRole('button', { name: '提交报废草稿（待审核）' }));

    await waitFor(() => {
      expect(submitSpy).toHaveBeenCalledTimes(1);
    });
    expect(submitSpy.mock.calls[0][0]).toBe('inv_scrap');
    expect(submitSpy.mock.calls[0][1]).toMatchObject({
      submitAndExecute: false,
      remark: '超过保质期 6 个月',
      extraFields: {
        disposal_mode: 'scrap_out',
        scrap_type: 'expired',
        scrap_reason: '超过保质期 6 个月',
      },
    });
    const scrapDraftBanner = screen.getByTestId('pda-submit-success-banner');
    expect(scrapDraftBanner).toHaveTextContent('报废草稿单已提交待审核');
    expect(scrapDraftBanner).toHaveTextContent('SCR-20261203-0008');
    expect(scrapDraftBanner.textContent?.match(/SCR-20261203-0008/g)).toHaveLength(1);
  });

  it('#113 OtherScrapWorkPage posts directly when scrapPdaRequireApproval=false with preset scrap reason', async () => {
    setupAuth({ scrapPdaRequireApproval: false });
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'checkScan').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'BC-SCRAP-2',
      kind: 'lot',
      barcode: {
        id: '602',
        code: 'BC-SCRAP-2',
        kind: 'lot',
        materialId: '202',
        materialCode: 'M-202',
        materialName: '钢板',
        lotNo: 'LOT-S2',
        qty: 2,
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

    const submitSpy = vi.spyOn(pdaApi, 'submitDocument').mockResolvedValue({
      duplicated: false,
      docNo: 'SCR-20261203-0009',
    });

    render(
      <MemoryRouter initialEntries={['/work/other']}>
        <OtherScrapWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByRole('button', { name: '报废执行' }));
    expect(screen.getByTestId('scrap-direct-notice')).toHaveTextContent('直过账模式');

    const scanInput = screen.getByLabelText(/扫码输入/);
    fireEvent.change(scanInput, { target: { value: 'BC-SCRAP-2' } });
    fireEvent.keyDown(scanInput, { key: 'Enter' });
    await waitFor(() => {
      expect(screen.getByText('已扫明细（1 条）')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '破损报废' }));
    fireEvent.click(screen.getByRole('button', { name: '确认执行报废' }));

    await waitFor(() => {
      expect(submitSpy).toHaveBeenCalledTimes(1);
    });
    expect(submitSpy.mock.calls[0][1]).toMatchObject({
      submitAndExecute: true,
      remark: '破损报废',
      extraFields: {
        scrap_type: 'damaged',
        scrap_reason: '破损报废',
      },
    });
    const scrapBanner = screen.getByTestId('pda-submit-success-banner');
    expect(scrapBanner).toHaveTextContent('报废执行提交成功');
    expect(scrapBanner).toHaveTextContent('SCR-20261203-0009');
    expect(scrapBanner.textContent?.match(/SCR-20261203-0009/g)).toHaveLength(1);
  });

  it('#130 BarcodeWorkPage binds in-stock barcode from inventory balance and opens print sheet', async () => {
    setupAuth();
    vi.spyOn(pdaApi, 'lookupMaterials').mockResolvedValue([
      { id: '301', code: 'M-301', name: '无码铝件' },
    ]);
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'A-01', name: 'A区01', warehouseId: '1' },
    ]);
    const balanceSpy = vi.spyOn(pdaApi, 'getInventoryBalances').mockResolvedValue({
      items: [
        {
          id: 'bal-1',
          materialId: '301',
          materialCode: 'M-301',
          materialName: '无码铝件',
          controlType: 'lot',
          uomId: '1',
          uomName: '件',
          warehouseId: '1',
          warehouseCode: 'WH01',
          warehouseName: '主仓',
          locationId: '11',
          locationCode: 'A-01',
          locationName: 'A区01',
          lotNo: 'LOT-IN-01',
          onHand: 12,
          locked: 0,
          available: 10,
          inTransitQty: 0,
          needsCheck: false,
          updatedAt: '2026-12-03T10:00:00Z',
        },
      ],
      total: 1,
    });

    const bindSpy = vi.spyOn(pdaApi, 'bindInStockBarcode').mockResolvedValue({
      duplicated: false,
      data: {
        barcodes: [
          {
            id: 'bc-901',
            code: 'L-20261203-9001',
            kind: 'lot',
            materialId: '301',
            materialCode: 'M-301',
            materialName: '无码铝件',
            lotNo: 'LOT-IN-01',
            qty: 10,
            uomName: '件',
            flowStatus: 'InStock',
            validStatus: 'Normal',
            qualityStatus: 'Qualified',
            warehouseId: '1',
            locationId: '11',
            printCount: 0,
            isHeld: false,
          },
        ],
      },
    });

    render(
      <MemoryRouter initialEntries={['/work/barcode']}>
        <BarcodeWorkPage />
      </MemoryRouter>,
    );

    const bindTabBtn = screen.getByRole('button', { name: '在库补码' });
    expect(bindTabBtn.className).toContain('min-h-10');
    fireEvent.click(bindTabBtn);

    await waitFor(() => {
      expect(balanceSpy).toHaveBeenCalled();
      expect(screen.getByTestId('bind-balance-row-bal-1')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByTestId('bind-balance-row-bal-1'));
    expect((screen.getByLabelText('补码物料') as HTMLSelectElement).value).toBe('301');
    expect((screen.getByLabelText('补码批次号') as HTMLInputElement).value).toBe('LOT-IN-01');
    expect((screen.getByLabelText('补码数量') as HTMLInputElement).value).toBe('10');

    fireEvent.click(screen.getByRole('button', { name: '生成并绑定在库条码' }));

    await waitFor(() => {
      expect(bindSpy).toHaveBeenCalledTimes(1);
    });
    expect(bindSpy.mock.calls[0][0]).toEqual({
      materialId: '301',
      warehouseId: '1',
      locationId: '11',
      lotNo: 'LOT-IN-01',
      kind: 'lot',
      totalQty: 10,
      perPackQty: 10,
    });
    expect(bindSpy.mock.calls[0][1]).toBeTruthy();

    const resultCard = await screen.findByTestId('bind-instock-result');
    expect(resultCard).toHaveTextContent('在库可用（InStock）');
    expect(resultCard).toHaveTextContent('L-20261203-9001');
    expect(resultCard).toHaveTextContent('可直接用于出库扫码');

    fireEvent.click(screen.getByRole('button', { name: '现场补打标签' }));
    const sheet = await screen.findByTestId('pda-label-print-sheet');
    expect(sheet).toHaveTextContent('L-20261203-9001');
    expect(await screen.findByTestId('pda-label-print-area')).toBeInTheDocument();
  });
});
