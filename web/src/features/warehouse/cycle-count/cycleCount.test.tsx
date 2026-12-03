import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { CYCLE_COUNT_PERMISSIONS } from './api';
import { CycleCountPage } from './CycleCountPage';

const ccMocks = vi.hoisted(() => ({
  listAbc: vi.fn(),
  upsertAbc: vi.fn(),
  recalculateAbc: vi.fn(),
  listRules: vi.fn(),
  createRule: vi.fn(),
  updateRule: vi.fn(),
  deleteRule: vi.fn(),
  generateDuePlans: vi.fn(),
  listRunLogs: vi.fn(),
  evaluateVariance: vi.fn(),
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
}));

vi.mock('./api', async () => {
  const actual = await vi.importActual<typeof import('./api')>('./api');
  return {
    ...actual,
    cycleCountApi: {
      listAbc: ccMocks.listAbc,
      upsertAbc: ccMocks.upsertAbc,
      recalculateAbc: ccMocks.recalculateAbc,
      listRules: ccMocks.listRules,
      createRule: ccMocks.createRule,
      updateRule: ccMocks.updateRule,
      deleteRule: ccMocks.deleteRule,
      generateDuePlans: ccMocks.generateDuePlans,
      listRunLogs: ccMocks.listRunLogs,
      evaluateVariance: ccMocks.evaluateVariance,
    },
    cycleCountMasterDataApi: {
      listMaterials: ccMocks.listMaterials,
      listWarehouses: ccMocks.listWarehouses,
    },
  };
});

function renderPage(ui: ReactNode) {
  const client = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter>{ui}</MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('CycleCountPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      accessToken: 'token',
      refreshToken: 'refresh',
      activeTenantId: '1',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: Object.values(CYCLE_COUNT_PERMISSIONS),
      menus: [],
    });

    ccMocks.listWarehouses.mockResolvedValue([
      { id: '10', code: 'WH-01', name: '主仓库' },
    ]);
    ccMocks.listMaterials.mockResolvedValue([]);

    ccMocks.listAbc.mockResolvedValue({
      items: [
        {
          id: '1',
          warehouseId: '10',
          warehouseName: '主仓库',
          materialId: '100',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          abcClass: 'A',
          cycleDays: 7,
          varianceThresholdQty: 2,
          varianceThresholdPct: 0.02,
          nextCountDate: '2026-12-01',
          isDue: true,
          autoClassified: true,
          updatedAt: '2026-12-01T00:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    ccMocks.listRules.mockResolvedValue([
      {
        id: '10',
        ruleName: 'A类周盘策略',
        abcClass: 'A',
        cycleDays: 7,
        maxItemsPerPlan: 50,
        varianceThresholdQty: 2,
        varianceThresholdPct: 0.02,
        enabled: true,
        updatedAt: '2026-12-01T00:00:00Z',
      },
    ]);

    ccMocks.listRunLogs.mockResolvedValue({
      items: [
        {
          id: '50',
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '主仓库',
          abcClass: 'A',
          generatedPlanId: '9001',
          generatedPlanNo: 'STK-20261203-0001',
          itemCount: 3,
          runAt: '2026-12-03T08:00:00Z',
          runDate: '2026-12-03',
          triggeredBy: '1',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    ccMocks.recalculateAbc.mockResolvedValue({
      totalEvaluated: 5,
      classACount: 1,
      classBCount: 2,
      classCCount: 2,
      skippedManualCount: 0,
      calculatedAt: '2026-12-03T08:00:00Z',
    });

    ccMocks.generateDuePlans.mockResolvedValue({
      runDate: '2026-12-03',
      generatedCount: 1,
      skippedIdempotentCount: 0,
      totalItemCount: 3,
      plans: [
        {
          warehouseId: '10',
          warehouseName: '主仓库',
          planId: '9001',
          planNo: 'STK-20261203-0001',
          abcClass: 'A',
          itemCount: 3,
          alreadyGeneratedToday: false,
        },
      ],
    });

    ccMocks.evaluateVariance.mockResolvedValue({
      planId: '9001',
      planNo: 'STK-20261203-0001',
      warehouseId: '10',
      totalLines: 1,
      exceededCount: 1,
      recountRequired: true,
      createdTaskId: '777',
      lines: [
        {
          lineId: '1',
          materialId: '100',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          lotNo: 'L1',
          abcClass: 'A',
          bookQty: 100,
          countedQty: 90,
          diffQty: -10,
          diffPct: 0.1,
          varianceThresholdQty: 2,
          varianceThresholdPct: 0.02,
          needsRecount: true,
          reason: '差异数量 10 > 阈值 2',
        },
      ],
    });
  });

  it('renders ABC list, triggers recalculate, generates due plan, and evaluates variance', async () => {
    const user = userEvent.setup();
    renderPage(<CycleCountPage />);

    await waitFor(() => {
      expect(screen.getByText('MAT-A')).toBeInTheDocument();
      expect(screen.getByText('已到期')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /ABC 自动计算/ }));
    await user.click(screen.getByRole('button', { name: '确认计算' }));
    await waitFor(() => {
      expect(ccMocks.recalculateAbc).toHaveBeenCalledTimes(1);
    });

    await user.click(screen.getByRole('button', { name: /一键生成到期盘点单/ }));
    await waitFor(() => {
      expect(ccMocks.generateDuePlans).toHaveBeenCalledTimes(1);
    });

    await user.click(screen.getByRole('tab', { name: /盘点策略规则/ }));
    await waitFor(() => {
      expect(screen.getByText('A类周盘策略')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('tab', { name: /生单与复盘记录/ }));
    await waitFor(() => {
      expect(screen.getByText('STK-20261203-0001')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /差异阈值复盘检查/ }));
    await waitFor(() => {
      expect(ccMocks.evaluateVariance).toHaveBeenCalledWith('9001');
      expect(screen.getByText(/差异阈值复盘结果/)).toBeInTheDocument();
    });
  });
});
