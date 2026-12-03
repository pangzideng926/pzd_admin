import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { MesMaterialsPage } from './MesMaterialsPage';
import { MesWipPage } from './MesWipPage';
import type {
  BackflushLogDto,
  ProdIssueDto,
  ProdReturnDto,
  WipBalanceDto,
  WorkOrderWipSummaryDto,
} from './types';

const mockMaterialApi = vi.hoisted(() => ({
  getIssues: vi.fn(),
  getIssueById: vi.fn(),
  getIssuePullCandidates: vi.fn(),
  createIssue: vi.fn(),
  deleteIssue: vi.fn(),
  reserveIssue: vi.fn(),
  auditIssue: vi.fn(),
  unauditIssue: vi.fn(),
  cancelIssue: vi.fn(),
  getReturns: vi.fn(),
  getReturnById: vi.fn(),
  createReturn: vi.fn(),
  deleteReturn: vi.fn(),
  inspectReturn: vi.fn(),
  auditReturn: vi.fn(),
  unauditReturn: vi.fn(),
  cancelReturn: vi.fn(),
  getBackflushLogs: vi.fn(),
  executeBackflush: vi.fn(),
  reverseBackflush: vi.fn(),
  getWipPage: vi.fn(),
  getWipLedgers: vi.fn(),
  getWorkOrderWipSummary: vi.fn(),
  listLocations: vi.fn(),
}));

const mockWorkOrderApi = vi.hoisted(() => ({
  getPage: vi.fn(),
}));

const mockMasterDataApi = vi.hoisted(() => ({
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
}));

vi.mock('./api', () => ({
  mesMaterialApi: mockMaterialApi,
}));

vi.mock('../api', () => ({
  mesWorkOrderApi: mockWorkOrderApi,
  mesMasterDataApi: mockMasterDataApi,
}));

function renderWithProviders(ui: React.ReactElement) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter>{ui}</MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('MES Materials & WIP Frontend Pages', () => {
  const sampleIssue: ProdIssueDto = {
    id: '5001',
    orgId: '1',
    issueNo: 'MI-20261203-0001',
    issueType: 'issue',
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    warehouseId: '701',
    warehouseCode: 'WH-RM',
    warehouseName: '主原料仓',
    lineSideWarehouseId: '702',
    lineSideWarehouseCode: 'WH-LS',
    lineSideWarehouseName: '产线边仓',
    docStatus: 0,
    isOverIssue: false,
    version: 1,
    createdAt: '2026-12-03T08:00:00Z',
    updatedAt: '2026-12-03T08:00:00Z',
    lines: [
      {
        id: '5101',
        issueId: '5001',
        lineNo: 10,
        woMaterialId: '1101',
        materialId: '202',
        materialCode: 'RM-PCB',
        materialName: '主控PCB板',
        uomId: '301',
        uomCode: 'PCS',
        uomName: '片',
        warehouseId: '701',
        warehouseCode: 'WH-RM',
        warehouseName: '主原料仓',
        locationId: '801',
        locationCode: 'A-01',
        locationName: 'A区01位',
        lotNo: '',
        qty: 10,
        requiredQty: 20,
        alreadyIssuedNetQty: 0,
      },
    ],
  };

  const sampleReturn: ProdReturnDto = {
    id: '6001',
    orgId: '1',
    returnNo: 'MR-20261203-0001',
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    warehouseId: '701',
    warehouseCode: 'WH-RM',
    warehouseName: '主原料仓',
    needInspect: true,
    inspectPassed: null,
    docStatus: 0,
    version: 1,
    createdAt: '2026-12-03T09:00:00Z',
    updatedAt: '2026-12-03T09:00:00Z',
    lines: [],
  };

  const sampleBackflush: BackflushLogDto = {
    id: '7001',
    backflushNo: 'BF-20261203-0001',
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    reportId: '9001',
    triggerType: 'report',
    producedQty: 5,
    materialId: '203',
    materialCode: 'RM-SCREW',
    materialName: '紧固螺丝',
    warehouseId: '702',
    warehouseCode: 'WH-LS',
    warehouseName: '产线边仓',
    locationId: '802',
    locationCode: 'LS-01',
    lotNo: 'LOT-01',
    expectedQty: 10,
    deductedQty: 8,
    shortageQty: 2,
    varianceStocktakePlanId: '9901',
    varianceStocktakePlanNo: 'STK-20261203-0001',
    status: 'partial_shortage',
    isReversed: false,
    createdAt: '2026-12-03T10:00:00Z',
  };

  const sampleWip: WipBalanceDto = {
    id: '8001',
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    workOrderStatus: 'InProgress',
    materialId: '202',
    materialCode: 'RM-PCB',
    materialName: '主控PCB板',
    uomId: '301',
    uomCode: 'PCS',
    uomName: '片',
    lineSideWarehouseId: '702',
    lineSideWarehouseCode: 'WH-LS',
    lineSideWarehouseName: '产线边仓',
    issuedQty: 15,
    returnedQty: 3,
    backflushQty: 0,
    consumedByCompletionQty: 5,
    scrapQty: 1,
    wipQty: 6,
    isEquationBalanced: true,
    updatedAt: '2026-12-03T10:00:00Z',
  };

  const sampleSummary: WorkOrderWipSummaryDto = {
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    workOrderStatus: 'InProgress',
    planQty: 10,
    completedQty: 5,
    goodQty: 5,
    ngQty: 0,
    scrapQty: 1,
    totalIssuedQty: 15,
    totalReturnedQty: 3,
    totalBackflushQty: 0,
    totalConsumedByCompletionQty: 5,
    totalScrapQty: 1,
    totalWipQty: 6,
    isBalanced: true,
    balanceCheckMessage: '投入产出与在制余额完全平衡',
    lineSideSummary: [
      {
        lineSideWarehouseId: '702',
        warehouseCode: 'WH-LS',
        warehouseName: '产线边仓',
        issuedQty: 15,
        returnedQty: 3,
        backflushQty: 0,
        consumedByCompletionQty: 5,
        scrapQty: 1,
        wipQty: 6,
      },
    ],
    operationWip: [
      {
        workOrderOperationId: '1201',
        stepSeq: 10,
        operationId: '801',
        operationCode: 'OP-ASM',
        operationName: '总装工序',
        planQty: 10,
        inQty: 8,
        goodQty: 5,
        ngQty: 0,
        scrapQty: 1,
        operationWipQty: 2,
        status: 'InProgress',
      },
    ],
    materialBalances: [sampleWip],
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: [
        'mes:issue:select',
        'mes:issue:create',
        'mes:issue:audit',
        'mes:issue:unaudit',
        'mes:issue:delete',
        'mes:return:select',
        'mes:return:create',
        'mes:return:inspect',
        'mes:return:audit',
        'mes:backflush:select',
        'mes:backflush:execute',
        'mes:wip:select',
      ],
      menus: [],
      meLoaded: true,
    });

    mockWorkOrderApi.getPage.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 100,
    });
    mockMasterDataApi.listWarehouses.mockResolvedValue([]);
    mockMasterDataApi.listMaterials.mockResolvedValue([]);
    mockMaterialApi.listLocations.mockResolvedValue([]);
  });

  it('renders production issues, audits issue, views returns with inspection, and inspects backflush logs', async () => {
    mockMaterialApi.getIssues.mockResolvedValue({
      items: [sampleIssue],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockMaterialApi.auditIssue.mockResolvedValue({
      ...sampleIssue,
      docStatus: 2,
    });
    mockMaterialApi.getReturns.mockResolvedValue({
      items: [sampleReturn],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockMaterialApi.getBackflushLogs.mockResolvedValue({
      items: [sampleBackflush],
      total: 1,
      page: 1,
      pageSize: 15,
    });

    const user = userEvent.setup();
    renderWithProviders(<MesMaterialsPage />);

    expect(await screen.findByText('MI-20261203-0001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '审核过账' }));
    await waitFor(() => {
      expect(mockMaterialApi.auditIssue).toHaveBeenCalledWith(
        '5001',
        undefined,
      );
    });

    await user.click(screen.getByRole('tab', { name: '生产退料' }));
    expect(await screen.findByText('MR-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('待检')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: '倒扣料记录' }));
    expect(await screen.findByText('BF-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('STK-20261203-0001')).toBeInTheDocument();
  });

  it('renders WIP balances and opens work order reconciliation drawer', async () => {
    mockMaterialApi.getWipPage.mockResolvedValue({
      items: [sampleWip],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockMaterialApi.getWorkOrderWipSummary.mockResolvedValue(sampleSummary);
    mockMaterialApi.getWipLedgers.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 50,
    });

    const user = userEvent.setup();
    renderWithProviders(<MesWipPage />);

    expect(await screen.findByText('WO-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText(/主控PCB板/)).toBeInTheDocument();
    expect(screen.getByText('平衡')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '平衡对账' }));
    expect(await screen.findByText('投入产出平衡通过')).toBeInTheDocument();
    expect(screen.getByText('总装工序')).toBeInTheDocument();
  });
});
