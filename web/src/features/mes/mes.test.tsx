import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { BomExplodePage } from './BomExplodePage';
import { WorkCentersPage } from './WorkCentersPage';
import { WorkOrdersPage } from './WorkOrdersPage';
import type {
  BomExplodeResultDto,
  WorkCenterDto,
  WorkOrderDetailDto,
  WorkOrderKitCheckDto,
  WorkOrderListItemDto,
} from './types';

const mockWorkOrderApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getById: vi.fn(),
  create: vi.fn(),
  createFromSalesOrder: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  release: vi.fn(),
  pause: vi.fn(),
  resume: vi.fn(),
  close: vi.fn(),
  reopen: vi.fn(),
  cancel: vi.fn(),
  kitCheck: vi.fn(),
  getSalesOrderCandidates: vi.fn(),
}));

const mockWorkCenterApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getOptions: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  getShifts: vi.fn(),
}));

const mockBomApi = vi.hoisted(() => ({
  explode: vi.fn(),
  whereUsed: vi.fn(),
}));

const mockMasterDataApi = vi.hoisted(() => ({
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
  listBoms: vi.fn(),
}));

vi.mock('./api', () => ({
  mesWorkOrderApi: mockWorkOrderApi,
  mesWorkCenterApi: mockWorkCenterApi,
  mesBomApi: mockBomApi,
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

describe('MES Frontend Pages', () => {
  const draftWoItem: WorkOrderListItemDto = {
    id: '1001',
    orgId: '1',
    woNo: 'WO-20261203-0001',
    materialId: '201',
    materialCode: 'FG-001',
    materialName: '智能控制器A',
    uomId: '301',
    uomCode: 'PCS',
    uomName: '台',
    planQty: 10,
    completedQty: 0,
    receiptedQty: 0,
    goodQty: 0,
    ngQty: 0,
    scrapQty: 0,
    bomId: '401',
    bomVersion: 'V1.0',
    routingId: '501',
    routingVersion: 'V1.0',
    workCenterId: '601',
    workCenterCode: 'LINE-01',
    workCenterName: '一号装配线',
    lineSideWarehouseId: '701',
    lineSideWarehouseCode: 'WH-LS',
    lineSideWarehouseName: '一线边仓',
    priority: 50,
    status: 'Draft',
    materialCount: 2,
    operationCount: 2,
    createdAt: '2026-12-03T08:00:00Z',
    updatedAt: '2026-12-03T08:00:00Z',
  };

  const detailWo: WorkOrderDetailDto = {
    ...draftWoItem,
    version: 1,
    materials: [
      {
        id: '1101',
        workOrderId: '1001',
        lineNo: 10,
        materialId: '202',
        materialCode: 'RM-PCB',
        materialName: '主控PCB板',
        uomId: '301',
        uomCode: 'PCS',
        uomName: '片',
        unitQty: 1,
        scrapRate: 0.05,
        requiredQty: 10.5,
        issuedQty: 0,
        returnedQty: 0,
        backflushQty: 0,
        stillRequiredQty: 10.5,
        issueMode: 'pick',
        substitutes: [],
      },
      {
        id: '1102',
        workOrderId: '1001',
        lineNo: 20,
        materialId: '203',
        materialCode: 'RM-SHELL',
        materialName: '铝合金外壳',
        uomId: '301',
        uomCode: 'PCS',
        uomName: '个',
        unitQty: 1,
        scrapRate: 0,
        requiredQty: 10,
        issuedQty: 0,
        returnedQty: 0,
        backflushQty: 0,
        stillRequiredQty: 10,
        issueMode: 'backflush',
        substitutes: [],
      },
    ],
    operations: [
      {
        id: '1201',
        workOrderId: '1001',
        stepSeq: 10,
        operationId: '801',
        operationCode: 'OP-SMT',
        operationName: 'SMT贴片',
        workCenterId: '601',
        workCenterCode: 'LINE-01',
        workCenterName: '一号装配线',
        needReport: true,
        needQc: true,
        qcCheckpointType: 'first',
        setupMinutes: 10,
        runMinutes: 5,
        planQty: 10,
        inQty: 0,
        goodQty: 0,
        ngQty: 0,
        scrapQty: 0,
        status: 'Pending',
      },
      {
        id: '1202',
        workOrderId: '1001',
        stepSeq: 20,
        operationId: '802',
        operationCode: 'OP-ASM',
        operationName: '组装测试',
        workCenterId: '601',
        workCenterCode: 'LINE-01',
        workCenterName: '一号装配线',
        needReport: true,
        needQc: true,
        qcCheckpointType: 'final',
        setupMinutes: 5,
        runMinutes: 8,
        planQty: 10,
        inQty: 0,
        goodQty: 0,
        ngQty: 0,
        scrapQty: 0,
        status: 'Pending',
      },
    ],
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'mes_mgr',
        name: '生产主管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      permissions: [
        'mes:work_order:select',
        'mes:work_order:create',
        'mes:work_order:update',
        'mes:work_order:delete',
        'mes:work_order:release',
        'mes:work_order:close',
        'mes:work_center:select',
        'mes:work_center:create',
        'mes:work_center:delete',
      ],
      menus: [],
      meLoaded: true,
    });

    mockWorkCenterApi.getOptions.mockResolvedValue([
      { id: '601', code: 'LINE-01', name: '一号装配线', centerType: 'line' },
    ]);
    mockMasterDataApi.listMaterials.mockResolvedValue([
      { id: '201', code: 'FG-001', name: '智能控制器A' },
    ]);
    mockMasterDataApi.listWarehouses.mockResolvedValue([
      { id: '701', code: 'WH-LS', name: '一线边仓' },
    ]);
    mockMasterDataApi.listBoms.mockResolvedValue([
      { id: '401', parentMaterialId: '201', bomVersion: 'V1.0', docStatus: 2, status: 1 },
    ]);
  });

  it('renders work orders, opens detail drawer with BOM & routing snapshots, runs kit-check highlighting shortages, and executes lifecycle transitions', async () => {
    const kitResult: WorkOrderKitCheckDto = {
      workOrderId: '1001',
      woNo: 'WO-20261203-0001',
      warehouseId: '701',
      isAllKitted: false,
      overallKitRate: 0.75,
      totalLines: 2,
      kittedLines: 1,
      shortageLines: 1,
      checkedAt: '2026-12-03T08:10:00Z',
      lines: [
        {
          workOrderMaterialId: '1101',
          lineNo: 10,
          materialId: '202',
          materialCode: 'RM-PCB',
          materialName: '主控PCB板',
          uomId: '301',
          uomCode: 'PCS',
          uomName: '片',
          requiredQty: 10.5,
          issuedQty: 0,
          returnedQty: 0,
          stillRequiredQty: 10.5,
          availableQty: 12,
          shortageQty: 0,
          isKitted: true,
          kitRate: 1,
          issueMode: 'pick',
        },
        {
          workOrderMaterialId: '1102',
          lineNo: 20,
          materialId: '203',
          materialCode: 'RM-SHELL',
          materialName: '铝合金外壳',
          uomId: '301',
          uomCode: 'PCS',
          uomName: '个',
          requiredQty: 10,
          issuedQty: 0,
          returnedQty: 0,
          stillRequiredQty: 10,
          availableQty: 5,
          shortageQty: 5,
          isKitted: false,
          kitRate: 0.5,
          issueMode: 'backflush',
        },
      ],
    };

    mockWorkOrderApi.getPage.mockResolvedValue({
      items: [draftWoItem],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockWorkOrderApi.getById.mockResolvedValue(detailWo);
    mockWorkOrderApi.kitCheck.mockResolvedValue(kitResult);
    mockWorkOrderApi.release.mockResolvedValue({
      ...detailWo,
      status: 'Released',
    });

    const user = userEvent.setup();
    renderWithProviders(<WorkOrdersPage />);

    expect(await screen.findByText('WO-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('智能控制器A')).toBeInTheDocument();

    // 打开详情抽屉查看 BOM 用料快照与工序展开表
    await user.click(screen.getByRole('button', { name: '详情' }));
    expect(await screen.findByText('主控PCB板')).toBeInTheDocument();
    expect(screen.getByText('铝合金外壳')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /工序展开表/ }));
    expect(await screen.findByText('SMT贴片')).toBeInTheDocument();
    expect(screen.getByText('组装测试')).toBeInTheDocument();

    // 关闭抽屉（使用关闭抽屉按钮）
    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));

    // 齐套检查弹窗：高亮缺料行
    await user.click(screen.getByRole('button', { name: '齐套检查' }));
    expect(await screen.findByText(/存在缺料 \(1 项\)/)).toBeInTheDocument();
    expect(screen.getByText('缺料')).toBeInTheDocument();
    expect(screen.getByText('齐套')).toBeInTheDocument();
    const shortageRow = screen.getByText('铝合金外壳').closest('tr');
    expect(shortageRow).toHaveAttribute('data-shortage', 'true');

    const kitDialogCloseButtons = screen.getAllByRole('button', { name: '关闭' });
    await user.click(kitDialogCloseButtons[0]);

    // 下达操作
    await user.click(screen.getByRole('button', { name: '下达' }));
    await waitFor(() => {
      expect(mockWorkOrderApi.release).toHaveBeenCalledWith('1001');
    });
  });

  it('executes pause, resume, and close transitions on active work orders', async () => {
    const releasedWo: WorkOrderListItemDto = { ...draftWoItem, status: 'Released' };
    const pausedWo: WorkOrderListItemDto = { ...draftWoItem, status: 'Paused' };

    mockWorkOrderApi.getPage
      .mockResolvedValueOnce({ items: [releasedWo], total: 1, page: 1, pageSize: 15 })
      .mockResolvedValueOnce({ items: [pausedWo], total: 1, page: 1, pageSize: 15 })
      .mockResolvedValue({ items: [releasedWo], total: 1, page: 1, pageSize: 15 });
    mockWorkOrderApi.pause.mockResolvedValue({ ...detailWo, status: 'Paused' });
    mockWorkOrderApi.resume.mockResolvedValue({ ...detailWo, status: 'Released' });
    mockWorkOrderApi.close.mockResolvedValue({ ...detailWo, status: 'Closed' });

    const user = userEvent.setup();
    renderWithProviders(<WorkOrdersPage />);

    expect(await screen.findByText('WO-20261203-0001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '暂停' }));
    await waitFor(() => {
      expect(mockWorkOrderApi.pause).toHaveBeenCalledWith('1001');
    });

    await waitFor(() => {
      expect(screen.getByRole('button', { name: '恢复' })).toBeInTheDocument();
    });
    await user.click(screen.getByRole('button', { name: '恢复' }));
    await waitFor(() => {
      expect(mockWorkOrderApi.resume).toHaveBeenCalledWith('1001');
    });

    await user.click(screen.getByRole('button', { name: '关闭' }));
    await waitFor(() => {
      expect(mockWorkOrderApi.close).toHaveBeenCalledWith('1001');
    });
  });

  it('displays receiptedQty separately from plan/goodQty and supports reopening a closed work order with confirmation', async () => {
    const closedWo: WorkOrderListItemDto = {
      ...draftWoItem,
      status: 'Closed',
      planQty: 10,
      goodQty: 8,
      completedQty: 8,
      receiptedQty: 5,
    };
    const closedDetail: WorkOrderDetailDto = {
      ...detailWo,
      status: 'Closed',
      planQty: 10,
      goodQty: 8,
      completedQty: 8,
      receiptedQty: 5,
    };

    mockWorkOrderApi.getPage.mockResolvedValue({
      items: [closedWo],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockWorkOrderApi.getById.mockResolvedValue(closedDetail);
    mockWorkOrderApi.reopen.mockResolvedValue({
      ...closedDetail,
      status: 'InProgress',
    });

    const user = userEvent.setup();
    renderWithProviders(<WorkOrdersPage />);

    expect(await screen.findByText('WO-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('计划 / 报工良品 / 已入库')).toBeInTheDocument();
    expect(screen.getAllByText(/已入库/).length).toBeGreaterThanOrEqual(2);
    expect(screen.getByText('5')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '详情' }));
    expect(await screen.findByText(/工单详情 · WO-20261203-0001/)).toBeInTheDocument();
    expect(screen.getByText('已入库数量')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));

    await user.click(screen.getByRole('button', { name: '重开工单' }));
    expect(await screen.findByText(/确认重开工单/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认重开' }));

    await waitFor(() => {
      expect(mockWorkOrderApi.reopen).toHaveBeenCalledWith('1001');
    });
  });

  it('renders work centers page and shift calendar tab', async () => {
    const wcRow: WorkCenterDto = {
      id: '601',
      orgId: '1',
      code: 'LINE-01',
      name: '一号装配线',
      centerType: 'line',
      warehouseName: '一线边仓',
      dailyCapacityHours: 16,
      status: 1,
      operations: [],
      createdAt: '2026-12-03T08:00:00Z',
      updatedAt: '2026-12-03T08:00:00Z',
    };
    mockWorkCenterApi.getPage.mockResolvedValue({
      items: [wcRow],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockWorkCenterApi.getShifts.mockResolvedValue({
      items: [
        {
          id: '901',
          shiftCode: 'DAY',
          shiftName: '标准白班',
          startTime: '08:00',
          endTime: '17:00',
          workMinutes: 480,
          workDays: '1,2,3,4,5',
          status: 1,
          createdAt: '2026-12-03T08:00:00Z',
          updatedAt: '2026-12-03T08:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    });

    const user = userEvent.setup();
    renderWithProviders(<WorkCentersPage />);

    expect(await screen.findByText('一号装配线')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /班次日历/ }));
    expect(await screen.findByText('标准白班')).toBeInTheDocument();
  });

  it('renders BOM multi-level explode page', async () => {
    const explodeResult: BomExplodeResultDto = {
      bomId: '401',
      bomVersion: 'V1.0',
      docStatus: 2,
      parentMaterialId: '201',
      parentMaterialCode: 'FG-001',
      parentMaterialName: '智能控制器A',
      requestQty: 10,
      asOfDate: '2026-12-03',
      items: [
        {
          level: 1,
          path: '1',
          bomId: '401',
          lineId: '411',
          parentMaterialId: '201',
          parentMaterialCode: 'FG-001',
          parentMaterialName: '智能控制器A',
          childMaterialId: '202',
          childMaterialCode: 'RM-PCB',
          childMaterialName: '主控PCB板',
          uomId: '301',
          uomCode: 'PCS',
          uomName: '片',
          unitQty: 2,
          scrapRate: 0.1,
          issueMode: 'pick',
          netQty: 20,
          grossQty: 22,
          hasChildBom: false,
          substitutes: [],
        },
      ],
      summary: [
        {
          materialId: '202',
          materialCode: 'RM-PCB',
          materialName: '主控PCB板',
          uomId: '301',
          uomCode: 'PCS',
          uomName: '片',
          totalNetQty: 20,
          totalGrossQty: 22,
        },
      ],
    };
    mockBomApi.explode.mockResolvedValue(explodeResult);

    renderWithProviders(<BomExplodePage />);
    expect(await screen.findByText('BOM 多级展开与反查')).toBeInTheDocument();
  });
});
