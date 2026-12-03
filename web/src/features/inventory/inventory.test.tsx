import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { ScanResolveDialog } from '@/features/barcode/components/ScanResolveDialog';
import BarcodeGeneratePage from '@/features/barcode/generate';
import type {
  BarcodeGenerateResultDto,
  BcBarcodeDto,
  ScanResolveResultDto,
} from '@/features/barcode/types';
import InventoryBalancesPage from './balances';
import InventoryChecksPage from './checks';
import InventoryFifoViolationsPage from './fifo-violations';
import InventoryLedgerPage from './ledger';
import InventoryLocksPage from './locks';
import InventoryTracePage from './trace';
import type {
  InvBalanceDrilldownDto,
  InvBalanceDto,
  InvCheckResultDto,
  InvCheckRunSummaryDto,
  InvFifoViolationDto,
  InvLedgerDto,
  InvLockDto,
  InvReservationDto,
  InvTraceResultDto,
} from './types';
import { INVENTORY_PERMISSIONS } from './utils';

const invApiMocks = vi.hoisted(() => ({
  listBalances: vi.fn(),
  getBalanceDrilldown: vi.fn(),
  listLedger: vi.fn(),
  listLocks: vi.fn(),
  createLock: vi.fn(),
  unlock: vi.fn(),
  listFifoViolations: vi.fn(),
  exportFifoViolations: vi.fn(),
  listChecks: vi.fn(),
  runChecks: vi.fn(),
  trace: vi.fn(),
  listReservations: vi.fn(),
  releaseReservation: vi.fn(),
  expireReservations: vi.fn(),
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
  listLocations: vi.fn(),
  listPublishedPages: vi.fn(),
  listChangeTypes: vi.fn(),
}));

const barcodeApiMocks = vi.hoisted(() => ({
  generate: vi.fn(),
  recordPrint: vi.fn(),
  scanResolve: vi.fn(),
  listMaterials: vi.fn(),
  listPackageSpecs: vi.fn(),
  listUoms: vi.fn(),
  listPublishedPages: vi.fn(),
  printTemplatesPage: vi.fn(),
}));

vi.mock('./api', () => ({
  inventoryApi: {
    listBalances: invApiMocks.listBalances,
    getBalanceDrilldown: invApiMocks.getBalanceDrilldown,
    listLedger: invApiMocks.listLedger,
    listLocks: invApiMocks.listLocks,
    createLock: invApiMocks.createLock,
    unlock: invApiMocks.unlock,
    listFifoViolations: invApiMocks.listFifoViolations,
    exportFifoViolations: invApiMocks.exportFifoViolations,
    listChecks: invApiMocks.listChecks,
    runChecks: invApiMocks.runChecks,
    trace: invApiMocks.trace,
    listReservations: invApiMocks.listReservations,
    releaseReservation: invApiMocks.releaseReservation,
    expireReservations: invApiMocks.expireReservations,
  },
  inventoryMasterDataApi: {
    listMaterials: invApiMocks.listMaterials,
    listWarehouses: invApiMocks.listWarehouses,
    listLocations: invApiMocks.listLocations,
    listPublishedPages: invApiMocks.listPublishedPages,
    listChangeTypes: invApiMocks.listChangeTypes,
  },
}));

vi.mock('@/features/barcode/api', () => ({
  barcodeApi: {
    generate: barcodeApiMocks.generate,
    recordPrint: barcodeApiMocks.recordPrint,
  },
  scanApi: {
    resolve: barcodeApiMocks.scanResolve,
  },
  barcodeMasterDataApi: {
    listMaterials: barcodeApiMocks.listMaterials,
    listPackageSpecs: barcodeApiMocks.listPackageSpecs,
    listUoms: barcodeApiMocks.listUoms,
    listPublishedPages: barcodeApiMocks.listPublishedPages,
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    page: barcodeApiMocks.printTemplatesPage,
  },
}));

vi.mock('@/features/print/preview/PrintPreviewModal', () => ({
  PrintPreviewModal: (props: {
    open: boolean;
    data: unknown[];
    onPrinted?: () => void;
    onClose: () => void;
  }) => {
    if (!props.open) return null;
    return (
      <div data-testid="mock-print-modal">
        <div data-testid="mock-print-count">共 {props.data.length} 条标签</div>
        <button type="button" onClick={() => props.onPrinted?.()}>
          模拟完成打印
        </button>
        <button type="button" onClick={props.onClose}>
          关闭
        </button>
      </div>
    );
  },
}));

function renderWithProviders(
  ui: ReactNode,
  initialEntries: string[] = ['/'],
) {
  const client = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter initialEntries={initialEntries}>{ui}</MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

function setAuthPermissions(perms: string[], isSuperAdmin = false) {
  useAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    activeTenantId: '1',
    user: {
      id: '1',
      tenantId: '1',
      account: 'admin',
      name: '仓储管理员',
      status: 1,
      isSuperAdmin,
      isTenantAdmin: isSuperAdmin,
    },
    permissions: perms,
    menus: [],
  });
}

describe('Inventory Center Pages & WP7 UX Polish', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    if (typeof URL.createObjectURL !== 'function') {
      Object.defineProperty(URL, 'createObjectURL', {
        writable: true,
        value: vi.fn(() => 'blob:mock-url'),
      });
    }
    if (typeof URL.revokeObjectURL !== 'function') {
      Object.defineProperty(URL, 'revokeObjectURL', {
        writable: true,
        value: vi.fn(),
      });
    }

    setAuthPermissions(Object.values(INVENTORY_PERMISSIONS), true);

    const sampleMaterials = [
      {
        id: '101',
        code: 'MAT-01',
        name: '高强螺栓',
        spec: 'M8*30',
        controlType: 'lot',
        stockUomId: '1',
        inspectMode: 'required',
        status: 1,
      },
    ];
    const sampleWarehouses = [
      { id: '201', code: 'WH-01', name: '原料主仓', status: 1 },
    ];
    const sampleLocations = [
      { id: '301', warehouseId: '201', code: 'A-01-01', name: 'A区1排', status: 1 },
    ];

    invApiMocks.listMaterials.mockResolvedValue(sampleMaterials);
    invApiMocks.listWarehouses.mockResolvedValue(sampleWarehouses);
    invApiMocks.listLocations.mockResolvedValue(sampleLocations);
    invApiMocks.listPublishedPages.mockResolvedValue([
      { code: 'purchase_inbound', name: '采购入库单' },
    ]);
    invApiMocks.listChangeTypes.mockResolvedValue([]);

    barcodeApiMocks.listMaterials.mockResolvedValue(sampleMaterials);
    barcodeApiMocks.listPackageSpecs.mockResolvedValue([]);
    barcodeApiMocks.listUoms.mockResolvedValue([
      { id: '1', code: 'PCS', name: '个', precision: 0, status: 1 },
    ]);
    barcodeApiMocks.listPublishedPages.mockResolvedValue([]);
    barcodeApiMocks.printTemplatesPage.mockResolvedValue({
      items: [
        {
          id: 'tpl-1',
          code: 'bc_lot_label',
          name: '批号码标签',
          templateType: 'LotLabel',
          paperType: 'Custom',
          width: 60,
          height: 40,
          orientation: 'landscape',
          templateJson: '{}',
          status: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 100,
    });
  });

  it('1. 现存量页：展示低安全库存与待核警示徽章，支持筛选与下钻条码/锁定明细并跳转追溯', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const balanceRow: InvBalanceDto = {
      id: '5001',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      materialSpec: 'M8*30',
      controlType: 'lot',
      uomId: '1',
      uomName: '个',
      safetyStock: 100,
      isBelowSafety: true,
      warehouseId: '201',
      warehouseCode: 'WH-01',
      warehouseName: '原料主仓',
      locationId: '301',
      locationCode: 'A-01-01',
      locationName: 'A区1排',
      lotNo: 'LOT-20261130-01',
      onHand: 60,
      locked: 10,
      reserved: 5,
      available: 0,
      inTransitQty: 15,
      needsCheck: true,
      firstInDate: '2026-11-28',
      updatedAt: '2026-11-30T10:00:00Z',
    };

    const drilldownDto: InvBalanceDrilldownDto = {
      balance: balanceRow,
      barcodes: [
        {
          id: '9001',
          code: 'L-20261130-000001',
          kind: 'lot',
          materialId: '101',
          materialCode: 'MAT-01',
          materialName: '高强螺栓',
          lotNo: 'LOT-20261130-01',
          qty: 60,
          uomName: '个',
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          containerCode: 'C-0001',
          printCount: 1,
          isHeld: false,
          createdAt: '2026-11-28T08:00:00Z',
          updatedAt: '2026-11-30T10:00:00Z',
        },
      ],
      locks: [
        {
          id: '7001',
          materialId: '101',
          warehouseId: '201',
          locationId: '301',
          lotNo: 'LOT-20261130-01',
          qty: 10,
          releasedQty: 0,
          remainingQty: 10,
          reason: 'qc_pending',
          detailReason: '抽检复核',
          sourceNo: 'PI-20261130-001',
          lockedAt: '2026-11-30T09:00:00Z',
          status: 'active',
        },
      ],
    };

    invApiMocks.listBalances.mockResolvedValue({
      items: [balanceRow],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.getBalanceDrilldown.mockResolvedValue(drilldownDto);
    invApiMocks.trace.mockResolvedValue({
      direction: 'forward',
      hasBrokenLink: false,
      nodes: [],
      edges: [],
    });

    renderWithProviders(
      <Routes>
        <Route path="/inventory/balances" element={<InventoryBalancesPage />} />
        <Route path="/inventory/trace" element={<InventoryTracePage />} />
      </Routes>,
      ['/inventory/balances'],
    );

    expect(await screen.findByTestId('below-safety-5001')).toHaveTextContent(
      '低于安全库存',
    );
    expect(screen.getByTestId('needs-check-5001')).toHaveTextContent('待核');
    expect(screen.getByRole('columnheader', { name: '预留' })).toBeInTheDocument();

    // Toggle filters and query
    await user.click(screen.getByLabelText('仅看低于安全库存'));
    await user.click(screen.getByLabelText('仅看“待核”'));
    await user.click(screen.getByRole('button', { name: '查询' }));

    await waitFor(() => {
      expect(invApiMocks.listBalances).toHaveBeenLastCalledWith(
        expect.objectContaining({
          belowSafetyOnly: true,
          needsCheckOnly: true,
        }),
      );
    });

    // Open drilldown drawer
    await user.click(screen.getByRole('button', { name: '下钻明细' }));
    expect(await screen.findByText('L-20261130-000001')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /有效锁定记录/ }));
    expect(await screen.findByText('抽检复核')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /关联在库条码/ }));
    await user.click(screen.getByRole('button', { name: '去追溯' }));

    await waitFor(() => {
      expect(invApiMocks.trace).toHaveBeenCalledWith(
        expect.objectContaining({
          direction: 'forward',
          barcodeCode: 'L-20261130-000001',
        }),
      );
    });
  });

  it('2. 库存流水页：正负方向区分、条码明细展开以及原流水与冲销流水双向互链跳转', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });

    const origLedger: InvLedgerDto = {
      id: '1001',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseId: '201',
      warehouseName: '原料主仓',
      locationId: '301',
      locationCode: 'A-01-01',
      lotNo: 'LOT-01',
      changeType: 'purchase_inbound',
      changeTypeName: '采购入库',
      direction: 'in',
      qty: 50,
      balanceAfter: 50,
      lockedAfter: 0,
      sourcePage: 'purchase_inbound',
      sourceNo: 'PI-001',
      reversedByLedgerIds: ['1002'],
      operatorName: '张三',
      occurredAt: '2026-11-30T08:00:00Z',
      traceId: 'trace-ledger-1001',
      barcodes: [
        {
          id: '1',
          barcodeCode: 'L-20261130-000010',
          lotNo: 'LOT-01',
          qty: 50,
          containerCode: 'C-100',
        },
      ],
    };

    const revLedger: InvLedgerDto = {
      id: '1002',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseId: '201',
      warehouseName: '原料主仓',
      locationId: '301',
      locationCode: 'A-01-01',
      lotNo: 'LOT-01',
      changeType: 'purchase_inbound',
      changeTypeName: '采购入库冲销',
      direction: 'out',
      qty: 50,
      balanceAfter: 0,
      lockedAfter: 0,
      sourcePage: 'purchase_inbound',
      sourceNo: 'PI-001',
      reversalOfId: '1001',
      operatorName: '李四',
      occurredAt: '2026-11-30T09:00:00Z',
      traceId: 'trace-ledger-1002',
      barcodes: [],
    };

    invApiMocks.listLedger.mockResolvedValue({
      items: [origLedger, revLedger],
      total: 2,
      page: 1,
      pageSize: 10,
    });

    renderWithProviders(<InventoryLedgerPage />);

    expect(await screen.findByText('+50')).toBeInTheDocument();
    expect(screen.getByText('-50')).toBeInTheDocument();
    expect(screen.getByText('已被冲销')).toBeInTheDocument();
    expect(screen.getByText('冲销流水')).toBeInTheDocument();

    // Expand barcode row on original ledger
    const expandBtn = screen.getByRole('button', { name: '展开明细' });
    await user.click(expandBtn);
    expect(await screen.findByText('L-20261130-000010')).toBeInTheDocument();

    // Click cross-link from reversal ledger -> opens original ledger #1001 in detail drawer
    await user.click(screen.getByRole('button', { name: /原流水 #1001/ }));
    const drawer = await screen.findByTestId('ledger-detail-drawer');
    expect(drawer).toHaveTextContent('流水详情 #1001');
    expect(drawer).toHaveTextContent('trace-ledger-1001');

    // Click cross-link inside drawer -> switches to reversal ledger #1002
    await user.click(
      within(drawer).getByRole('button', { name: /查看冲销流水 #1002/ }),
    );
    expect(drawer).toHaveTextContent('流水详情 #1002');
    expect(drawer).toHaveTextContent('trace-ledger-1002');
  });

  it('3. 锁定管理页：权限控制按钮显隐，支持手动加锁弹窗与解锁数量校验提交', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const activeLock: InvLockDto = {
      id: '8001',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseId: '201',
      warehouseName: '原料主仓',
      locationId: '301',
      locationCode: 'A-01-01',
      lotNo: 'LOT-01',
      qty: 30,
      releasedQty: 10,
      remainingQty: 20,
      reason: 'admin_freeze',
      detailReason: '工艺待确认',
      lockedByName: '管理员',
      lockedAt: '2026-11-30T10:00:00Z',
      status: 'partial',
    };

    invApiMocks.listLocks.mockResolvedValue({
      items: [activeLock],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.createLock.mockResolvedValue({ ...activeLock, id: '8002' });
    invApiMocks.unlock.mockResolvedValue({
      ...activeLock,
      releasedQty: 30,
      remainingQty: 0,
      status: 'released',
    });

    // First verify without inv:lock:update permission
    setAuthPermissions([INVENTORY_PERMISSIONS.LockSelect], false);
    const { unmount } = renderWithProviders(<InventoryLocksPage />);
    expect(await screen.findByText('工艺待确认')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: '手动加锁' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: '解锁' }),
    ).not.toBeInTheDocument();
    unmount();

    // Now render with full permissions
    setAuthPermissions(Object.values(INVENTORY_PERMISSIONS), true);
    renderWithProviders(<InventoryLocksPage />);

    expect(await screen.findByText('工艺待确认')).toBeInTheDocument();

    // Test manual lock dialog
    await user.click(screen.getByRole('button', { name: '手动加锁' }));
    await user.click(screen.getByLabelText('加锁物料'));
    await user.click(await screen.findByRole('option', { name: /MAT-01/ }));
    await user.click(screen.getByLabelText('加锁仓库'));
    await user.click(await screen.findByRole('option', { name: /原料主仓/ }));
    await user.click(screen.getByLabelText('加锁库位'));
    await user.click(await screen.findByRole('option', { name: /A-01-01/ }));

    await user.type(screen.getByLabelText('批号（选填）'), 'LOT-02');
    await user.type(screen.getByLabelText('锁定数量 *'), '15');
    await user.type(screen.getByLabelText('原因备注 *'), '盘点前人工冻结');
    await user.click(screen.getByRole('button', { name: '确认加锁' }));

    await waitFor(() => {
      expect(invApiMocks.createLock).toHaveBeenCalledWith(
        expect.objectContaining({
          materialId: '101',
          warehouseId: '201',
          locationId: '301',
          lotNo: 'LOT-02',
          qty: 15,
          reason: 'admin_freeze',
          detailReason: '盘点前人工冻结',
          idempotencyKey: expect.stringMatching(/^invlock-/),
        }),
      );
    });

    // Test unlock dialog validation + submit
    await user.click(screen.getByRole('button', { name: '解锁' }));
    const unlockQtyInput = await screen.findByLabelText('释放数量 *');
    await user.clear(unlockQtyInput);
    await user.type(unlockQtyInput, '25');
    await user.type(screen.getByLabelText('解锁原因 *'), '工艺确认放行');
    await user.click(screen.getByRole('button', { name: '确认解锁' }));

    expect(await screen.findByTestId('unlock-lock-error')).toHaveTextContent(
      '释放数量不能超过当前剩余锁定数量',
    );

    await user.clear(unlockQtyInput);
    await user.type(unlockQtyInput, '20');
    await user.click(screen.getByRole('button', { name: '确认解锁' }));

    await waitFor(() => {
      expect(invApiMocks.unlock).toHaveBeenCalledWith(
        '8001',
        expect.objectContaining({
          qty: 20,
          reason: '工艺确认放行',
          idempotencyKey: expect.stringMatching(/^invunlock-/),
        }),
      );
    });
  });

  it('4. 越序记录页：渲染被跳过批次与授权人，支持导出 Excel', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const violation: InvFifoViolationDto = {
      id: '4001',
      docPage: 'sales_outbound',
      docNo: 'SO-20261130-008',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseName: '原料主仓',
      locationCode: 'A-01-01',
      skippedLotsJson: JSON.stringify([
        { lotNo: 'LOT-OLD-01', locationCode: 'A-01-01', availableQty: 25 },
      ]),
      actualLotNo: 'LOT-NEW-02',
      actualQty: 10,
      fifoLevel: 'strict',
      reason: '客户指定新批次发货',
      operatorName: '王五',
      authorizedByName: '质量经理',
      occurredAt: '2026-11-30T11:30:00Z',
      traceId: 'trace-fifo-4001',
    };

    invApiMocks.listFifoViolations.mockResolvedValue({
      items: [violation],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    const mockBlob = new Blob(['excel-bytes'], {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    invApiMocks.exportFifoViolations.mockResolvedValue(mockBlob);

    renderWithProviders(<InventoryFifoViolationsPage />);

    expect(await screen.findByText('SO-20261130-008')).toBeInTheDocument();
    expect(screen.getByText(/LOT-OLD-01@A-01-01 ×25/)).toBeInTheDocument();
    expect(screen.getByText('LOT-NEW-02')).toBeInTheDocument();
    expect(screen.getByText('授权：质量经理')).toBeInTheDocument();

    const createObjectUrlSpy = vi
      .spyOn(URL, 'createObjectURL')
      .mockReturnValue('blob:mock-url');

    await user.click(screen.getByRole('button', { name: '导出 Excel' }));
    await waitFor(() => {
      expect(invApiMocks.exportFifoViolations).toHaveBeenCalled();
    });
    expect(createObjectUrlSpy).toHaveBeenCalledWith(mockBlob);
  });

  it('5. 一致性核对页：展示差异实算值与待核标记，支持手动执行核对并更新摘要卡片', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const mismatchRow: InvCheckResultDto = {
      id: '6001',
      runId: 'RUN-20261130-01',
      checkDate: '2026-11-30',
      ruleCode: 'C-01',
      status: 'mismatch',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseName: '原料主仓',
      locationCode: 'A-01-01',
      lotNo: 'LOT-01',
      balanceQty: 100,
      actualQty: 95,
      diffQty: -5,
      diffType: '条码少于账面',
      markedNeedsCheck: true,
      checkedAt: '2026-11-30T12:00:00Z',
      traceId: 'trace-chk-1',
      detailMessage: 'C-01 条码层合计 95 与账面 100 不一致',
    };

    const runSummary: InvCheckRunSummaryDto = {
      runId: 'RUN-20261130-02',
      checkedAt: '2026-11-30T12:15:00Z',
      totalChecked: 48,
      mismatchCount: 1,
      needsCheckMarkedCount: 1,
      results: [mismatchRow],
    };

    invApiMocks.listChecks.mockResolvedValue({
      items: [mismatchRow],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.runChecks.mockResolvedValue(runSummary);

    renderWithProviders(<InventoryChecksPage />);

    expect(await screen.findByText('C-01')).toBeInTheDocument();
    expect(screen.getByText('不一致')).toBeInTheDocument();
    expect(screen.getByText('待核')).toBeInTheDocument();
    expect(screen.getByText('-5')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '手动执行核对' }));
    await waitFor(() => {
      expect(invApiMocks.runChecks).toHaveBeenCalled();
    });

    const cards = screen.getByTestId('check-summary-cards');
    expect(cards).toHaveTextContent('RUN-20261130-02');
    expect(cards).toHaveTextContent('48');
  });

  it('6. 库存追溯页：支持正向/反向追溯切换并在链路断开处高亮红色断链徽章与说明', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const brokenTrace: InvTraceResultDto = {
      direction: 'forward',
      hasBrokenLink: true,
      brokenSummary: '节点 N-2 缺少关联来源采购入库单',
      nodes: [
        {
          nodeId: 'N-1',
          nodeType: 'barcode',
          title: '批号码 L-20261130-000001',
          subtitle: 'MAT-01 高强螺栓 · 数量 50',
          status: '在库',
          timestamp: '2026-11-30T08:00:00Z',
          traceId: 'trace-n1',
        },
        {
          nodeId: 'N-2',
          nodeType: 'inbound',
          title: '未知入库来源',
          docPage: 'purchase_inbound',
          docNo: 'PI-MISSING',
          brokenReason: '未找到对应的已审核来源入库单记录',
        },
      ],
      edges: [{ fromNodeId: 'N-1', toNodeId: 'N-2', label: '入库关联' }],
    };

    const backwardTrace: InvTraceResultDto = {
      direction: 'backward',
      hasBrokenLink: false,
      nodes: [
        {
          nodeId: 'B-1',
          nodeType: 'outbound',
          title: '销售发货单 SO-001',
          docNo: 'SO-001',
          status: '已执行',
          traceId: 'trace-b1',
        },
      ],
      edges: [],
    };

    invApiMocks.trace
      .mockResolvedValueOnce(brokenTrace)
      .mockResolvedValueOnce(backwardTrace);

    renderWithProviders(<InventoryTracePage />);

    // Query by barcode
    await user.click(screen.getByRole('tab', { name: '按条码号' }));
    await user.type(
      screen.getByLabelText('条码号 *'),
      'L-20261130-000001',
    );
    await user.click(screen.getByRole('button', { name: '开始追溯' }));

    expect(await screen.findByTestId('trace-broken-alert')).toHaveTextContent(
      '节点 N-2 缺少关联来源采购入库单',
    );
    expect(screen.getByTestId('broken-badge-N-2')).toHaveTextContent('断链');
    expect(
      screen.getByText(/未找到对应的已审核来源入库单记录/),
    ).toBeInTheDocument();

    // Switch to backward direction
    await user.click(screen.getByRole('tab', { name: '反向追溯' }));
    await waitFor(() => {
      expect(invApiMocks.trace).toHaveBeenLastCalledWith({
        direction: 'backward',
        barcodeCode: 'L-20261130-000001',
      });
    });
    expect(await screen.findByText('销售发货单 SO-001')).toBeInTheDocument();
  });

  it('7. WP7 UX 微调验证：ScanResolveDialog 容器卡片正文字段清晰渲染 & BarcodeGeneratePage 超100张预览打印保护', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });

    const containerScan: ScanResolveResultDto = {
      matched: true,
      rawValue: 'C-20261130-00009',
      kind: 'container',
      container: {
        container: {
          id: '509',
          barcodeId: '609',
          code: 'C-20261130-00009',
          containerTypeId: '30',
          containerTypeName: '标准周转箱',
          kind: 'tote',
          capacityMode: 'qty',
          capacity: 200,
          allowNest: false,
          status: 'empty',
          warehouseName: '成品仓',
          locationName: 'B-02-01',
          directItemCount: 0,
          totalBarcodeCount: 0,
          totalQty: 0,
          createdAt: '2026-11-30T09:00:00Z',
          updatedAt: '2026-11-30T09:00:00Z',
        },
        items: [],
        childContainers: [],
        expandedBarcodes: [],
        logs: [],
      },
      expandedBarcodes: [],
    };
    barcodeApiMocks.scanResolve.mockResolvedValue(containerScan);

    const { unmount } = renderWithProviders(
      <ScanResolveDialog open onOpenChange={vi.fn()} />,
    );

    await user.type(screen.getByLabelText('扫码输入'), 'C-20261130-00009');
    await user.click(screen.getByRole('button', { name: '解析' }));

    const card = await screen.findByTestId('scan-container-card');
    expect(card).toHaveTextContent('容器状态');
    expect(card).toHaveTextContent('空');
    expect(card).toHaveTextContent('标准周转箱 (周转箱)');
    expect(card).toHaveTextContent('按数量 / 上限 200');
    expect(card).toHaveTextContent('成品仓 / B-02-01');
    unmount();

    // Test >100 barcode generation print guard
    const largeBarcodes: BcBarcodeDto[] = Array.from({ length: 150 }, (_, i) => ({
      id: String(i + 1),
      code: `L-20261130-${String(i + 1).padStart(6, '0')}`,
      kind: 'lot',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      qty: 10,
      flowStatus: 'created',
      validStatus: 'normal',
      qualityStatus: 'uninspected',
      printCount: 0,
      isHeld: false,
      createdAt: '2026-11-30T10:00:00Z',
      updatedAt: '2026-11-30T10:00:00Z',
    }));
    const genResult: BarcodeGenerateResultDto = {
      batch: {
        id: '999',
        batchNo: 'BG-LARGE-01',
        materialId: '101',
        kind: 'lot',
        totalQty: 1500,
        perPackQty: 10,
        packCount: 150,
        uomId: '1',
        generatedBy: '1',
        generatedAt: '2026-11-30T10:00:00Z',
        printedCount: 0,
      },
      barcodes: largeBarcodes,
      previewCodes: [],
      perPackQty: 10,
      packCount: 150,
      qualityStatus: 'uninspected',
      duplicated: false,
    };
    barcodeApiMocks.generate.mockResolvedValue(genResult);

    renderWithProviders(<BarcodeGeneratePage />);
    await user.click(await screen.findByLabelText('选择物料'));
    await user.click(await screen.findByRole('option', { name: /MAT-01/ }));
    await user.type(screen.getByLabelText('总数量 *'), '1500');
    await user.type(screen.getByLabelText('每码数量'), '10');
    await user.click(screen.getByRole('button', { name: '确认生成' }));

    const guard = await screen.findByTestId('large-batch-print-guard');
    expect(guard).toHaveTextContent('大批量预览打印保护（共 150 张）');

    await user.click(
      screen.getByRole('button', { name: '仅预览打印前 100 张' }),
    );
    await user.click(screen.getByRole('button', { name: /打印标签 \(100\)/ }));
    expect(await screen.findByTestId('mock-print-count')).toHaveTextContent(
      '共 100 条标签',
    );
  });

  it('initializes balance filter state from URL query params for dashboard drilldown', async () => {
    setAuthPermissions([INVENTORY_PERMISSIONS.BalanceSelect]);
    invApiMocks.listBalances.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.listMaterials.mockResolvedValue([]);
    invApiMocks.listWarehouses.mockResolvedValue([]);
    invApiMocks.listLocations.mockResolvedValue([]);

    renderWithProviders(<InventoryBalancesPage />, [
      '/inventory/balances?belowSafetyOnly=true&materialId=201',
    ]);

    await waitFor(() => {
      expect(invApiMocks.listBalances).toHaveBeenCalledWith(
        expect.objectContaining({
          belowSafetyOnly: true,
          materialId: '201',
        }),
      );
    });
  });

  it('8. 库存预留管理页签：展示预留明细、支持手动释放校验提交及清理过期预留', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const activeRes: InvReservationDto = {
      id: '9101',
      materialId: '101',
      materialCode: 'MAT-01',
      materialName: '高强螺栓',
      warehouseId: '201',
      warehouseName: '原料主仓',
      locationId: '301',
      locationCode: 'A-01-01',
      lotNo: 'LOT-01',
      reservedQty: 30,
      consumedQty: 5,
      releasedQty: 0,
      remainingQty: 25,
      status: 'active',
      sourcePage: 'sal_order',
      sourceId: '8801',
      sourceLineId: '88011',
      sourceNo: 'SO-20261203-001',
      reservedByName: '仓储管理员',
      reservedAt: '2026-12-03T08:00:00Z',
    };

    invApiMocks.listBalances.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.listReservations.mockResolvedValue({
      items: [activeRes],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    invApiMocks.releaseReservation.mockResolvedValue({
      ...activeRes,
      releasedQty: 10,
      remainingQty: 15,
    });
    invApiMocks.expireReservations.mockResolvedValue({ expiredCount: 2 });

    renderWithProviders(<InventoryBalancesPage />, ['/inventory/balances']);

    await user.click(screen.getByRole('tab', { name: /库存预留管理/ }));

    expect(await screen.findByText('SO-20261203-001')).toBeInTheDocument();
    expect(screen.getByText('剩余：25')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '释放预留' }));
    const qtyInput = await screen.findByLabelText('释放数量 *');
    await user.clear(qtyInput);
    await user.type(qtyInput, '30');
    await user.click(screen.getByRole('button', { name: '确认释放' }));

    expect(await screen.findByTestId('release-res-error')).toHaveTextContent(
      '释放数量不能超过当前剩余预留',
    );

    await user.clear(qtyInput);
    await user.type(qtyInput, '10');
    await user.type(screen.getByLabelText('释放原因（选填）'), '订单减量');
    await user.click(screen.getByRole('button', { name: '确认释放' }));

    await waitFor(() => {
      expect(invApiMocks.releaseReservation).toHaveBeenCalledWith('9101', {
        qty: 10,
        remark: '订单减量',
      });
    });

    await user.click(screen.getByRole('button', { name: '清理过期预留' }));
    await waitFor(() => {
      expect(invApiMocks.expireReservations).toHaveBeenCalled();
    });
  });
});
