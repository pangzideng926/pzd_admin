import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import {
  PUTAWAY_PERMISSIONS,
  REPLENISH_PERMISSIONS,
} from './api';
import { PutawayRulesPage } from './PutawayRulesPage';
import { ReplenishmentPage } from './ReplenishmentPage';

const mocks = vi.hoisted(() => ({
  listPutawayRules: vi.fn(),
  createPutawayRule: vi.fn(),
  updatePutawayRule: vi.fn(),
  deletePutawayRule: vi.fn(),
  recommendPutaway: vi.fn(),
  listPutawayLogs: vi.fn(),
  listReplenishRules: vi.fn(),
  createReplenishRule: vi.fn(),
  updateReplenishRule: vi.fn(),
  deleteReplenishRule: vi.fn(),
  scanReplenish: vi.fn(),
  listReplenishTasks: vi.fn(),
  executeReplenishTask: vi.fn(),
  cancelReplenishTask: vi.fn(),
  listWarehouses: vi.fn(),
  listLocations: vi.fn(),
  listMaterials: vi.fn(),
  listContainerTypes: vi.fn(),
  listMaterialCategories: vi.fn(),
}));

vi.mock('./api', async () => {
  const actual = await vi.importActual<typeof import('./api')>('./api');
  return {
    ...actual,
    putawayApi: {
      listRules: mocks.listPutawayRules,
      createRule: mocks.createPutawayRule,
      updateRule: mocks.updatePutawayRule,
      deleteRule: mocks.deletePutawayRule,
      recommend: mocks.recommendPutaway,
      listLogs: mocks.listPutawayLogs,
    },
    replenishmentApi: {
      listRules: mocks.listReplenishRules,
      createRule: mocks.createReplenishRule,
      updateRule: mocks.updateReplenishRule,
      deleteRule: mocks.deleteReplenishRule,
      scan: mocks.scanReplenish,
      listTasks: mocks.listReplenishTasks,
      executeTask: mocks.executeReplenishTask,
      cancelTask: mocks.cancelReplenishTask,
    },
    putawayReplenishMasterDataApi: {
      listWarehouses: mocks.listWarehouses,
      listLocations: mocks.listLocations,
      listMaterials: mocks.listMaterials,
      listContainerTypes: mocks.listContainerTypes,
      listMaterialCategories: mocks.listMaterialCategories,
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

describe('PutawayRulesPage & ReplenishmentPage', () => {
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
      permissions: [
        ...Object.values(PUTAWAY_PERMISSIONS),
        ...Object.values(REPLENISH_PERMISSIONS),
      ],
      menus: [],
    });

    mocks.listWarehouses.mockResolvedValue([
      { id: '10', code: 'WH-01', name: '一号主仓' },
    ]);
    mocks.listLocations.mockResolvedValue([
      { id: '101', code: 'A-01-01', name: 'A区01', warehouseId: '10' },
      { id: '102', code: 'BULK-01', name: '存储位01', warehouseId: '10' },
    ]);
    mocks.listMaterials.mockResolvedValue([
      { id: '201', code: 'MAT-A', name: '核心物料A' },
    ]);
    mocks.listContainerTypes.mockResolvedValue([]);
    mocks.listMaterialCategories.mockResolvedValue([]);

    mocks.listPutawayRules.mockResolvedValue({
      items: [
        {
          id: '1',
          ruleCode: 'PA-A01',
          ruleName: 'A区上架策略',
          priority: 10,
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '一号主仓',
          targetZone: 'A',
          allowMixedMaterial: false,
          allowMixedLot: false,
          enabled: true,
          updatedAt: '2026-12-03T10:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.listPutawayLogs.mockResolvedValue({
      items: [
        {
          id: '901',
          warehouseId: '10',
          warehouseName: '一号主仓',
          materialId: '201',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          lotNo: 'LOT-01',
          qty: 20,
          recommendedLocationCode: 'A-01-01',
          actualLocationId: '102',
          actualLocationCode: 'A-01-02',
          actualLocationName: 'A区02',
          isOverridden: true,
          overrideReason: '推荐位满',
          operatorId: '1',
          occurredAt: '2026-12-03T10:05:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.listReplenishTasks.mockResolvedValue({
      items: [
        {
          id: '501',
          taskNo: 'RP-20261203-0001',
          ruleId: '301',
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '一号主仓',
          materialId: '201',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          fromLocationId: '102',
          fromLocationCode: 'BULK-01',
          fromLocationName: '存储位01',
          toLocationId: '101',
          toLocationCode: 'A-01-01',
          toLocationName: 'A区01',
          lotNo: 'LOT-01',
          planQty: 40,
          actualQty: 0,
          status: 'Open',
          createdAt: '2026-12-03T10:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.listReplenishRules.mockResolvedValue({
      items: [
        {
          id: '301',
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '一号主仓',
          materialId: '201',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          pickLocationId: '101',
          pickLocationCode: 'A-01-01',
          pickLocationName: 'A区01',
          sourceLocationId: '102',
          sourceLocationCode: 'BULK-01',
          sourceLocationName: '存储位01',
          minQty: 10,
          maxQty: 50,
          currentPickAvailable: 5,
          enabled: true,
          updatedAt: '2026-12-03T10:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.scanReplenish.mockResolvedValue({
      evaluatedRules: 1,
      generatedCount: 1,
      skippedExistingTaskCount: 0,
      skippedSufficientStockCount: 0,
      skippedNoSourceStockCount: 0,
      tasks: [],
    });

    mocks.executeReplenishTask.mockResolvedValue({
      id: '501',
      taskNo: 'RP-20261203-0001',
      status: 'Completed',
    });
  });

  it('PutawayRulesPage renders rules and override logs tab', async () => {
    const user = userEvent.setup();
    renderPage(<PutawayRulesPage />);

    await waitFor(() => {
      expect(screen.getByText('PA-A01')).toBeInTheDocument();
      expect(screen.getByText('A区上架策略')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('tab', { name: /推荐与覆盖留痕/ }));
    await waitFor(() => {
      expect(screen.getByText('已覆盖推荐')).toBeInTheDocument();
      expect(screen.getByText('推荐位满')).toBeInTheDocument();
    });
  });

  it('ReplenishmentPage scans low stock, executes task, and displays min-max rules', async () => {
    const user = userEvent.setup();
    renderPage(<ReplenishmentPage />);

    await waitFor(() => {
      expect(screen.getByText('RP-20261203-0001')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /扫描低库存生成补货任务/ }));
    await waitFor(() => {
      expect(mocks.scanReplenish).toHaveBeenCalledTimes(1);
    });

    await user.click(screen.getByRole('button', { name: /执行补货/ }));
    await waitFor(() => {
      expect(mocks.executeReplenishTask).toHaveBeenCalledWith('501', { qty: 40 });
    });

    await user.click(screen.getByRole('tab', { name: /最小最大补货规则/ }));
    await waitFor(() => {
      expect(screen.getByText('低于下限')).toBeInTheDocument();
      expect(screen.getByText('10 / 50')).toBeInTheDocument();
    });
  });
});
