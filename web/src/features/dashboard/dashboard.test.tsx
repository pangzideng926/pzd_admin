import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import DashboardPage from './DashboardPage';
import type { DashboardOverviewDto } from './types';

const mockGetOverview = vi.hoisted(() => vi.fn());
const mockOnboardingGetStatus = vi.hoisted(() => vi.fn());
const mockOnboardingDismiss = vi.hoisted(() => vi.fn());

vi.mock('./api', () => ({
  dashboardApi: {
    getOverview: mockGetOverview,
  },
}));

vi.mock('@/features/onboarding/api', () => ({
  onboardingApi: {
    getStatus: mockOnboardingGetStatus,
    dismiss: mockOnboardingDismiss,
  },
}));

function LocationProbe() {
  const loc = useLocation();
  return <div data-testid="navigated-target">{`${loc.pathname}${loc.search}`}</div>;
}

function buildAdminOverview(days = 7): DashboardOverviewDto {
  return {
    generatedAt: '2026-12-02T10:00:00Z',
    roleNames: ['仓库主管'],
    roleSummary: '仓库主管',
    expiryWarnDays: 30,
    canViewInventoryAlerts: true,
    canViewReports: true,
    todos: [
      {
        key: 'pending_receive',
        title: '待收货',
        description: '已审核尚未完成收货的采购订单与送货单',
        count: 2,
        targetPath: '/lc/pur_order?docStatus=2&progress=0',
        severity: 'warning',
        items: [
          {
            id: '101',
            docType: 'pur_order',
            docTypeName: '采购订单',
            docNo: 'PO-2026-001',
            summary: '交货日期 2026-12-02',
            statusLabel: '待收货',
            createdAt: '2026-12-02T08:00:00Z',
            targetPath: '/lc/pur_order/101',
          },
        ],
      },
      {
        key: 'pending_transfer_in',
        title: '待调入确认',
        description: '已调出在途等待收货确认的仓间调拨单',
        count: 1,
        targetPath: '/lc/inv_transfer?docStatus=2',
        severity: 'warning',
        items: [],
      },
    ],
    lowStockTotal: 1,
    lowStockAlerts: [
      {
        materialId: '201',
        materialCode: 'MAT-001',
        materialName: '核心轴承',
        spec: '6205-2RS',
        safetyStock: 100,
        onHandQty: 20,
        availableQty: 15,
        shortageQty: 85,
        targetPath: '/inventory/balances?materialId=201',
      },
    ],
    expiringTotal: 1,
    expiredTotal: 1,
    expiringAlerts: [
      {
        sourceKind: 'barcode',
        barcodeCode: 'LOT-EXP-01',
        materialId: '202',
        materialCode: 'MAT-002',
        materialName: '密封胶',
        warehouseId: '301',
        warehouseName: '一号主仓',
        locationName: 'A01',
        lotNo: 'B202611',
        qty: 12,
        expireDate: '2026-11-30T00:00:00Z',
        daysRemaining: -2,
        isExpired: true,
        targetPath: '/inventory/balances?materialId=202&warehouseId=301',
      },
    ],
    overdueDocTotal: 1,
    overdueDocAlerts: [
      {
        docType: 'pur_order',
        docTypeName: '采购订单',
        docId: '101',
        docNo: 'PO-2026-001',
        dueDate: '2026-11-28T00:00:00Z',
        overdueDays: 4,
        statusLabel: '已审核执行中',
        summary: '原定交货日期 2026-11-28',
        targetPath: '/lc/pur_order/101',
      },
    ],
    reports: {
      days,
      startDate: '2026-11-26',
      endDate: '2026-12-02',
      totalInQty: days === 30 ? 400 : 100,
      totalOutQty: days === 30 ? 200 : 50,
      netQty: days === 30 ? 200 : 50,
      inCount: 4,
      outCount: 3,
      otherInQty: days === 30 ? 120 : 30,
      otherInRatioPercent: 30,
      otherOutQty: days === 30 ? 40 : 10,
      otherOutRatioPercent: 20,
      dailySeries: [
        { date: '2026-12-01', inQty: 40, outQty: 20, otherInQty: 10, otherOutQty: 5 },
        { date: '2026-12-02', inQty: 60, outQty: 30, otherInQty: 20, otherOutQty: 5 },
      ],
      changeTypeBreakdown: [
        {
          changeType: 'purchase_inbound',
          changeTypeName: '采购入库',
          direction: 'in',
          qty: 70,
          ratioPercent: 70,
          count: 3,
        },
        {
          changeType: 'other_inbound',
          changeTypeName: '其他入库',
          direction: 'in',
          qty: 30,
          ratioPercent: 30,
          count: 1,
        },
      ],
      warehouseBreakdown: [
        {
          warehouseId: '301',
          warehouseName: '一号主仓',
          inQty: 100,
          outQty: 50,
        },
      ],
    },
  };
}

function renderDashboard() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter initialEntries={['/dashboard']}>
          <Routes>
            <Route path="/dashboard" element={<DashboardPage />} />
            <Route path="*" element={<LocationProbe />} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('DashboardPage', () => {
  beforeEach(() => {
    mockGetOverview.mockReset();
    mockOnboardingGetStatus.mockReset();
    mockOnboardingDismiss.mockReset();
    mockOnboardingGetStatus.mockResolvedValue({
      isCompleted: true,
      dismissed: false,
      completedStepCount: 5,
      totalStepCount: 5,
      steps: [],
    });
    mockOnboardingDismiss.mockResolvedValue({
      isCompleted: false,
      dismissed: true,
      completedStepCount: 1,
      totalStepCount: 5,
      steps: [],
    });
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '2127998525924052992',
        tenantName: '默认租户',
        tenantCode: 'default',
        account: 'wh_mgr',
        name: '李主管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      activeTenantId: '2127998525924052992',
      permissions: [
        'inv:balance:select',
        'inv:ledger:select',
        'system:role:select',
      ],
      menus: [],
      meLoaded: true,
    });
  });

  it('renders role todos, alerts, reports with other-in/out ratio, and supports 30-day switch & drilldown', async () => {
    mockGetOverview.mockImplementation((days: number) =>
      Promise.resolve(buildAdminOverview(days)),
    );

    const user = userEvent.setup();
    renderDashboard();

    expect(await screen.findByText('欢迎回来，李主管')).toBeInTheDocument();
    expect(screen.getByTestId('dashboard-tenant-badge')).toHaveTextContent('默认租户');
    expect(screen.queryByText(/2127998525924052992/)).not.toBeInTheDocument();
    expect((await screen.findAllByText('仓库主管')).length).toBeGreaterThan(0);

    // 今日待办卡片与预览项
    expect(screen.getAllByText('待收货').length).toBeGreaterThan(0);
    expect(screen.getByText('待调入确认')).toBeInTheDocument();
    expect(screen.getByText('PO-2026-001')).toBeInTheDocument();

    // 低库存预警
    expect(screen.getByText('核心轴承')).toBeInTheDocument();
    expect(screen.getByText('缺口 85')).toBeInTheDocument();

    // 切换临期/过期预警 Tab
    await user.click(screen.getByRole('tab', { name: /临期\/过期预警/ }));
    expect(await screen.findByText('密封胶')).toBeInTheDocument();
    expect(screen.getByText('已过期 2 天')).toBeInTheDocument();

    // 切换超期单据 Tab
    await user.click(screen.getByRole('tab', { name: /超期未完成单据/ }));
    expect(await screen.findByText('超期 4 天')).toBeInTheDocument();

    // 报表核心指标与 SVG 趋势图、其他出入库占比
    expect(screen.getByText('30%')).toBeInTheDocument();
    expect(screen.getByText('20%')).toBeInTheDocument();
    expect(screen.getByRole('img', { name: '每日出入库趋势图' })).toBeInTheDocument();

    // 切换近 30 天报表
    await user.click(screen.getByRole('button', { name: '近 30 天' }));
    await waitFor(() => {
      expect(mockGetOverview).toHaveBeenCalledWith(30);
    });
    expect(await screen.findByText('400')).toBeInTheDocument();

    // 快捷入口应按权限过滤（有角色权限、无低代码页面配置权限）
    expect(screen.getByText('角色与权限配置')).toBeInTheDocument();
    expect(screen.queryByText('低代码页面配置')).not.toBeInTheDocument();

    // 点击“查看全部低库存”下钻到库存余额页
    await user.click(screen.getByRole('button', { name: /查看全部低库存/ }));
    const target = await screen.findByTestId('navigated-target');
    expect(within(target).getByText('/inventory/balances?belowSafetyOnly=true')).toBeInTheDocument();
  });

  it('hides inventory alerts & reports when user lacks inventory permissions', async () => {
    useAuthStore.setState({
      permissions: ['lc:pur_iqc:select'],
    });
    mockGetOverview.mockResolvedValue({
      generatedAt: '2026-12-02T10:00:00Z',
      roleNames: ['质检员'],
      roleSummary: '质检员',
      expiryWarnDays: 30,
      canViewInventoryAlerts: false,
      canViewReports: false,
      todos: [
        {
          key: 'pending_iqc',
          title: '待检验',
          description: '待执行或待审核的来料质量检验单',
          count: 3,
          targetPath: '/lc/pur_iqc?docStatus=0',
          severity: 'warning',
          items: [],
        },
      ],
      lowStockTotal: 0,
      lowStockAlerts: [],
      expiringTotal: 0,
      expiredTotal: 0,
      expiringAlerts: [],
      overdueDocTotal: 0,
      overdueDocAlerts: [],
      reports: null,
    } satisfies DashboardOverviewDto);

    renderDashboard();

    expect(await screen.findByText('待检验')).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: /低库存预警/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: /临期\/过期预警/ })).not.toBeInTheDocument();
    expect(screen.queryByText('基础仓储报表')).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /超期未完成单据/ })).toBeInTheDocument();
  });

  it('shows onboarding wizard banner when incomplete and supports dismiss', async () => {
    mockOnboardingGetStatus.mockResolvedValue({
      isCompleted: false,
      dismissed: false,
      completedStepCount: 2,
      totalStepCount: 5,
      steps: [],
    });
    mockGetOverview.mockResolvedValue(buildAdminOverview(7));

    const user = userEvent.setup();
    renderDashboard();

    expect(
      await screen.findByText(/新客户初始化向导（已完成 2 \/ 5 步）/),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '暂不提醒' }));
    await waitFor(() => {
      expect(mockOnboardingDismiss).toHaveBeenCalledTimes(1);
    });
  });

  it('maps raw backend enum/code strings to natural Chinese labels in UI', async () => {
    mockGetOverview.mockResolvedValue({
      generatedAt: '2026-12-02T10:00:00Z',
      roleNames: ['仓库主管'],
      roleSummary: '仓库主管',
      expiryWarnDays: 30,
      canViewInventoryAlerts: true,
      canViewReports: true,
      todos: [
        {
          key: 'pending_audit',
          title: 'pending_audit',
          description: '待审核单据',
          count: 1,
          targetPath: '/lc/pur_receipt?docStatus=1',
          severity: 'warning',
          items: [
            {
              id: '501',
              docType: 'pur_receipt',
              docTypeName: 'pur_receipt',
              docNo: 'PR-RAW-001',
              summary: '当前结论：pending',
              statusLabel: 'confirmed',
              createdAt: '2026-12-02T08:00:00Z',
              targetPath: '/lc/pur_receipt/501',
            },
          ],
        },
      ],
      lowStockTotal: 0,
      lowStockAlerts: [],
      expiringTotal: 0,
      expiredTotal: 0,
      expiringAlerts: [],
      overdueDocTotal: 1,
      overdueDocAlerts: [
        {
          docType: 'pur_receipt',
          docTypeName: 'pur_receipt',
          docId: '502',
          docNo: 'PR-OVERDUE-001',
          dueDate: '2026-11-30T00:00:00Z',
          overdueDays: 2,
          statusLabel: 'audited',
          summary: 'overdue',
          targetPath: '/lc/pur_receipt/502',
        },
      ],
      reports: {
        days: 7,
        startDate: '2026-11-26',
        endDate: '2026-12-02',
        totalInQty: 10,
        totalOutQty: 0,
        netQty: 10,
        inCount: 1,
        outCount: 0,
        otherInQty: 0,
        otherInRatioPercent: 0,
        otherOutQty: 0,
        otherOutRatioPercent: 0,
        dailySeries: [
          { date: '2026-12-02', inQty: 10, outQty: 0, otherInQty: 0, otherOutQty: 0 },
        ],
        changeTypeBreakdown: [
          {
            changeType: 'purchase_inbound',
            changeTypeName: 'purchase_inbound',
            direction: 'in',
            qty: 10,
            ratioPercent: 100,
            count: 1,
          },
        ],
        warehouseBreakdown: [],
      },
    } satisfies DashboardOverviewDto);

    const user = userEvent.setup();
    renderDashboard();

    expect(await screen.findByText('PR-RAW-001')).toBeInTheDocument();
    expect(screen.queryByText('confirmed')).not.toBeInTheDocument();
    expect(screen.queryByText('pending_audit')).not.toBeInTheDocument();
    expect(screen.queryByText('purchase_inbound')).not.toBeInTheDocument();
    expect(screen.getByText('待审核')).toBeInTheDocument();
    expect(screen.getByText('当前结论：待判定')).toBeInTheDocument();
    expect(screen.getByText('采购入库')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /超期未完成单据/ }));
    expect(await screen.findByText('PR-OVERDUE-001')).toBeInTheDocument();
    expect(screen.queryByText('pur_receipt')).not.toBeInTheDocument();
    expect(screen.getByText('采购入库单')).toBeInTheDocument();
    expect(screen.getByText(/已审核执行中/)).toBeInTheDocument();
  });
});
