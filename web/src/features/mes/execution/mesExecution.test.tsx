import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { DispatchPage } from './DispatchPage';
import { ProductionBoardPage } from './ProductionBoardPage';
import { ReportsPage } from './ReportsPage';
import type { MesBoardOverviewDto, MesDispatchDto, MesReportDto } from './types';

const mockDispatchApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getPending: vi.fn(),
  getOperators: vi.fn(),
  batchDispatch: vi.fn(),
  update: vi.fn(),
  cancel: vi.fn(),
}));

const mockReportApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  start: vi.fn(),
  complete: vi.fn(),
  reverse: vi.fn(),
}));

const mockBoardApi = vi.hoisted(() => ({
  getOverview: vi.fn(),
  reportException: vi.fn(),
}));

const mockWorkCenterApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getOptions: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  getShifts: vi.fn(),
}));

const mockWorkOrderApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getById: vi.fn(),
}));

vi.mock('./api', () => ({
  mesDispatchApi: mockDispatchApi,
  mesReportApi: mockReportApi,
  mesBoardApi: mockBoardApi,
}));

vi.mock('@/features/mes/api', () => ({
  mesWorkCenterApi: mockWorkCenterApi,
  mesWorkOrderApi: mockWorkOrderApi,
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

describe('MES Execution Pages (Dispatch / Reports / Board)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'mes_exec',
        name: '生产调度',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      permissions: [
        'mes:dispatch:select',
        'mes:dispatch:create',
        'mes:dispatch:update',
        'mes:dispatch:delete',
        'mes:report:select',
        'mes:report:create',
        'mes:report:reverse',
        'mes:board:select',
      ],
      menus: [],
      meLoaded: true,
    });

    mockWorkCenterApi.getOptions.mockResolvedValue([
      { id: '601', code: 'LINE-01', name: '一号装配线', centerType: 'line' },
    ]);
    mockWorkCenterApi.getShifts.mockResolvedValue({
      items: [{ id: '701', shiftCode: 'DAY', shiftName: '白班', startTime: '08:00', endTime: '17:00', workMinutes: 480, workDays: '1,2,3,4,5', status: 1, createdAt: '', updatedAt: '' }],
      total: 1,
      page: 1,
      pageSize: 100,
    });
    mockDispatchApi.getOperators.mockResolvedValue([
      { id: '11', account: 'op1', name: '张三' },
    ]);
  });

  it('DispatchPage supports selecting pending operations, batch dispatching, and displays over-capacity warning banner', async () => {
    const user = userEvent.setup();
    mockDispatchApi.getPending.mockResolvedValue({
      items: [
        {
          workOrderId: '1001',
          woNo: 'WO-20261203-0001',
          materialId: '201',
          materialCode: 'FG-001',
          materialName: '智能控制器A',
          woPriority: 20,
          woStatus: 'Released',
          woOperationId: '1201',
          stepSeq: 10,
          operationCode: 'OP-SMT',
          operationName: 'SMT贴片',
          workCenterId: '601',
          workCenterCode: 'LINE-01',
          workCenterName: '一号装配线',
          setupMinutes: 30,
          runMinutes: 60,
          planQty: 10,
          dispatchedQty: 0,
          remainingDispatchQty: 10,
          opStatus: 'Pending',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    });

    const dispatchedRow: MesDispatchDto = {
      id: '3001',
      dispatchNo: 'DP-20261203-0001',
      workOrderId: '1001',
      woNo: 'WO-20261203-0001',
      materialId: '201',
      materialCode: 'FG-001',
      materialName: '智能控制器A',
      woOperationId: '1201',
      stepSeq: 10,
      operationName: 'SMT贴片',
      workCenterId: '601',
      workCenterCode: 'LINE-01',
      workCenterName: '一号装配线',
      dailyCapacityHours: 8,
      assigneeUserId: '11',
      assigneeUserName: '张三',
      scheduledDate: '2026-12-03T00:00:00Z',
      priority: 20,
      planQty: 10,
      estimatedHours: 10.5,
      status: 'Dispatched',
      overCapacityWarning: true,
      opGoodQty: 0,
      opNgQty: 0,
      opScrapQty: 0,
      opStatus: 'Dispatched',
      createdAt: '2026-12-03T08:00:00Z',
      updatedAt: '2026-12-03T08:00:00Z',
    };

    mockDispatchApi.getPage.mockResolvedValue({
      items: [dispatchedRow],
      total: 1,
      page: 1,
      pageSize: 50,
    });
    mockDispatchApi.batchDispatch.mockResolvedValue({
      dispatches: [dispatchedRow],
      hasCapacityWarning: true,
      capacityWarnings: [
        {
          workCenterId: '601',
          workCenterCode: 'LINE-01',
          workCenterName: '一号装配线',
          scheduledDate: '2026-12-03T00:00:00Z',
          dailyCapacityHours: 8,
          totalScheduledHours: 10.5,
          exceededHours: 2.5,
          message: '工作中心 [LINE-01 一号装配线] 在 2026-12-03 累计派工工时 10.5h 超出日产能 8h',
        },
      ],
    });

    renderWithProviders(<DispatchPage />);

    await waitFor(() => {
      expect(screen.getByText('WO-20261203-0001')).toBeInTheDocument();
    });

    await user.click(screen.getByLabelText('选择工序 WO-20261203-0001-10'));
    await user.click(screen.getByRole('button', { name: /批量派工/ }));
    await user.click(screen.getByRole('button', { name: '确认批量派工' }));

    await waitFor(() => {
      expect(mockDispatchApi.batchDispatch).toHaveBeenCalledTimes(1);
      expect(screen.getByTestId('dispatch-capacity-warning-banner')).toHaveTextContent('超出日产能');
    });
  });

  it('ReportsPage renders report ledger and reverses a completed report', async () => {
    const user = userEvent.setup();
    const reportRow: MesReportDto = {
      id: '4001',
      reportNo: 'RP-20261203-0001',
      workOrderId: '1001',
      woNo: 'WO-20261203-0001',
      materialId: '201',
      materialCode: 'FG-001',
      materialName: '智能控制器A',
      woOperationId: '1201',
      stepSeq: 10,
      operationCode: 'OP-SMT',
      operationName: 'SMT贴片',
      workCenterId: '601',
      workCenterName: '一号装配线',
      operatorId: '11',
      operatorName: '张三',
      actionType: 'complete',
      goodQty: 8,
      ngQty: 1,
      scrapQty: 0,
      workMinutes: 45,
      isReversed: false,
      occurredAt: '2026-12-03T09:00:00Z',
      createdAt: '2026-12-03T09:00:00Z',
    };

    mockReportApi.getPage.mockResolvedValue({
      items: [reportRow],
      total: 1,
      page: 1,
      pageSize: 20,
    });
    mockReportApi.reverse.mockResolvedValue({
      ...reportRow,
      id: '4002',
      reportNo: 'RP-20261203-0002',
      actionType: 'reverse',
      goodQty: -8,
      ngQty: -1,
      reversalOfId: '4001',
    });

    renderWithProviders(<ReportsPage />);

    await waitFor(() => {
      expect(screen.getByText('RP-20261203-0001')).toBeInTheDocument();
    });

    await user.click(screen.getByLabelText('撤销报工 RP-20261203-0001'));
    await user.type(screen.getByLabelText('冲回原因'), '录入错误');
    await user.click(screen.getByRole('button', { name: '确认撤销冲回' }));

    await waitFor(() => {
      expect(mockReportApi.reverse).toHaveBeenCalledWith('4001', '录入错误');
    });
  });

  it('ProductionBoardPage displays KPIs, operation WIP, work center loads and submits exception task', async () => {
    const user = userEvent.setup();
    const overview: MesBoardOverviewDto = {
      summary: {
        statDate: '2026-12-03T00:00:00Z',
        totalWorkOrders: 1,
        releasedWorkOrders: 0,
        inProgressWorkOrders: 1,
        completedWorkOrders: 0,
        pausedWorkOrders: 0,
        totalPlanQty: 10,
        totalCompletedQty: 4,
        totalGoodQty: 4,
        totalNgQty: 1,
        totalScrapQty: 0,
        overallAchievementRate: 40,
        totalWipQty: 3,
        openExceptionCount: 1,
      },
      todayReports: {
        statDate: '2026-12-03T00:00:00Z',
        startCount: 1,
        completeCount: 2,
        activeCompleteCount: 2,
        reverseCount: 0,
        goodQty: 9,
        ngQty: 1,
        scrapQty: 0,
        workMinutes: 90,
        yieldRate: 90,
      },
      workOrders: [
        {
          workOrderId: '1001',
          woNo: 'WO-20261203-0001',
          materialId: '201',
          materialCode: 'FG-001',
          materialName: '智能控制器A',
          priority: 50,
          status: 'InProgress',
          planQty: 10,
          completedQty: 4,
          goodQty: 4,
          ngQty: 1,
          scrapQty: 0,
          achievementRate: 40,
          wipQty: 3,
          operations: [
            {
              woOperationId: '1201',
              stepSeq: 10,
              operationCode: 'OP-SMT',
              operationName: 'SMT贴片',
              workCenterName: '一号装配线',
              planQty: 10,
              inQty: 10,
              goodQty: 8,
              ngQty: 1,
              scrapQty: 0,
              wipQty: 1,
              status: 'InProgress',
            },
            {
              woOperationId: '1202',
              stepSeq: 20,
              operationCode: 'OP-ASM',
              operationName: '总装测试',
              workCenterName: '一号装配线',
              predecessorStepSeq: 10,
              planQty: 10,
              inQty: 6,
              goodQty: 4,
              ngQty: 0,
              scrapQty: 0,
              wipQty: 4,
              status: 'InProgress',
            },
          ],
        },
      ],
      workCenterLoads: [
        {
          workCenterId: '601',
          workCenterCode: 'LINE-01',
          workCenterName: '一号装配线',
          centerType: 'line',
          dailyCapacityHours: 8,
          dispatchedHours: 9,
          remainingCapacityHours: 0,
          loadRate: 112.5,
          isOverloaded: true,
          activeDispatchCount: 1,
          todayGoodQty: 9,
          todayNgQty: 1,
          todayScrapQty: 0,
          todayWorkMinutes: 90,
        },
      ],
      recentExceptions: [
        {
          id: '9001',
          title: '[WO-20261203-0001] 供料器卡料',
          content: '异常类型：equipment',
          status: 'Open',
          assigneeId: '1',
          reporterId: '1',
          createdAt: '2026-12-03T09:10:00Z',
        },
      ],
    };

    mockBoardApi.getOverview.mockResolvedValue(overview);
    mockBoardApi.reportException.mockResolvedValue({
      id: '9002',
      title: '测试异常',
      status: 'Open',
    });

    renderWithProviders(<ProductionBoardPage />);

    await waitFor(() => {
      expect(screen.getAllByText('40%').length).toBeGreaterThanOrEqual(1);
      expect(screen.getByText('112.5%')).toBeInTheDocument();
      expect(screen.getByText('[WO-20261203-0001] 供料器卡料')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /生产异常提报/ }));
    await user.type(screen.getByLabelText('异常标题'), '测试异常');
    await user.click(screen.getByRole('button', { name: '提交异常任务' }));

    await waitFor(() => {
      expect(mockBoardApi.reportException).toHaveBeenCalledWith(
        expect.objectContaining({
          title: '测试异常',
          exceptionType: 'process',
        }),
      );
    });
  });
});
