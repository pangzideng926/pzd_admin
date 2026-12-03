import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { INVENTORY_REPORT_PERMISSIONS } from './api';
import { InventoryReportsPage } from './InventoryReportsPage';
import type {
  InventoryAgingReportDto,
  InventoryInOutBalanceReportDto,
  InventorySluggishReportDto,
} from './types';

const reportMocks = vi.hoisted(() => ({
  getAging: vi.fn(),
  exportAging: vi.fn(),
  getSluggish: vi.fn(),
  exportSluggish: vi.fn(),
  getInOutBalance: vi.fn(),
  exportInOutBalance: vi.fn(),
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
}));

vi.mock('./api', async () => {
  const actual = await vi.importActual<typeof import('./api')>('./api');
  return {
    ...actual,
    inventoryReportsApi: {
      getAging: reportMocks.getAging,
      exportAging: reportMocks.exportAging,
      getSluggish: reportMocks.getSluggish,
      exportSluggish: reportMocks.exportSluggish,
      getInOutBalance: reportMocks.getInOutBalance,
      exportInOutBalance: reportMocks.exportInOutBalance,
    },
    inventoryReportMasterDataApi: {
      listMaterials: reportMocks.listMaterials,
      listWarehouses: reportMocks.listWarehouses,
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

describe('InventoryReportsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    if (typeof URL.createObjectURL !== 'function') {
      Object.defineProperty(URL, 'createObjectURL', {
        writable: true,
        value: vi.fn(() => 'blob:mock-report'),
      });
    }
    if (typeof URL.revokeObjectURL !== 'function') {
      Object.defineProperty(URL, 'revokeObjectURL', {
        writable: true,
        value: vi.fn(),
      });
    }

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
        INVENTORY_REPORT_PERMISSIONS.Select,
        INVENTORY_REPORT_PERMISSIONS.Export,
      ],
      menus: [],
    });

    reportMocks.listWarehouses.mockResolvedValue([
      { id: '10', code: 'WH-01', name: '主仓库' },
    ]);
    reportMocks.listMaterials.mockResolvedValue([
      { id: '100', code: 'MAT-01', name: '高强螺栓' },
    ]);

    const agingData: InventoryAgingReportDto = {
      asOfDate: '2026-12-03',
      summary: {
        totalOnHand: 50,
        totalAvailable: 45,
        buckets: [
          { bucketCode: '0-30', label: '0~30天', itemCount: 1, onHandQty: 20, availableQty: 20, ratioPct: 40 },
          { bucketCode: '31-60', label: '31~60天', itemCount: 0, onHandQty: 0, availableQty: 0, ratioPct: 0 },
          { bucketCode: '61-90', label: '61~90天', itemCount: 0, onHandQty: 0, availableQty: 0, ratioPct: 0 },
          { bucketCode: '90+', label: '90天以上', itemCount: 1, onHandQty: 30, availableQty: 25, ratioPct: 60 },
        ],
      },
      items: [
        {
          balanceId: '1',
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '主仓库',
          locationId: '11',
          locationCode: 'A-01',
          materialId: '100',
          materialCode: 'MAT-01',
          materialName: '高强螺栓',
          lotNo: 'LOT-OLD',
          onHand: 30,
          locked: 5,
          reserved: 0,
          available: 25,
          firstInDate: '2026-08-01',
          agingDays: 124,
          bucketCode: '90+',
          bucketLabel: '90天以上',
          remainingShelfLifeDays: 45,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    };

    const sluggishData: InventorySluggishReportDto = {
      asOfDate: '2026-12-03',
      summary: {
        inactiveDays: 90,
        totalItemCount: 1,
        totalOnHand: 30,
        totalAvailable: 25,
      },
      items: [
        {
          balanceId: '1',
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '主仓库',
          locationId: '11',
          locationCode: 'A-01',
          materialId: '100',
          materialCode: 'MAT-01',
          materialName: '高强螺栓',
          lotNo: 'LOT-DEAD',
          onHand: 30,
          available: 25,
          firstInDate: '2026-07-01',
          lastOutboundAt: null,
          sluggishDays: 155,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    };

    const iobData: InventoryInOutBalanceReportDto = {
      startDate: '2026-11-01',
      endDate: '2026-12-03',
      summary: {
        totalOpeningQty: 100,
        totalInQty: 50,
        totalOutQty: 20,
        totalClosingQty: 130,
      },
      items: [
        {
          warehouseId: '10',
          warehouseCode: 'WH-01',
          warehouseName: '主仓库',
          materialId: '100',
          materialCode: 'MAT-01',
          materialName: '高强螺栓',
          uomName: '个',
          openingQty: 100,
          inQty: 50,
          outQty: 20,
          closingQty: 130,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    };

    reportMocks.getAging.mockResolvedValue(agingData);
    reportMocks.getSluggish.mockResolvedValue(sluggishData);
    reportMocks.getInOutBalance.mockResolvedValue(iobData);
    reportMocks.exportAging.mockResolvedValue(new Blob(['xlsx']));
    reportMocks.exportSluggish.mockResolvedValue(new Blob(['xlsx']));
    reportMocks.exportInOutBalance.mockResolvedValue(new Blob(['xlsx']));
  });

  it('renders aging buckets, switches tabs across sluggish & in-out-balance, and exports Excel', async () => {
    const user = userEvent.setup();
    renderPage(<InventoryReportsPage />);

    await waitFor(() => {
      expect(screen.getByText('LOT-OLD')).toBeInTheDocument();
      expect(screen.getByText('124 天')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /导出库龄 Excel/ }));
    await waitFor(() => {
      expect(reportMocks.exportAging).toHaveBeenCalledTimes(1);
    });

    await user.click(screen.getByRole('tab', { name: /呆滞库存/ }));
    await waitFor(() => {
      expect(screen.getByText('LOT-DEAD')).toBeInTheDocument();
      expect(screen.getByText('155 天')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('tab', { name: /收发存汇总/ }));
    await waitFor(() => {
      expect(screen.getAllByText('+50').length).toBeGreaterThanOrEqual(1);
      expect(screen.getAllByText('-20').length).toBeGreaterThanOrEqual(1);
    });

    await user.click(screen.getByRole('button', { name: /导出收发存 Excel/ }));
    await waitFor(() => {
      expect(reportMocks.exportInOutBalance).toHaveBeenCalledTimes(1);
    });
  });

  it('shows permission alert when inv:report:select is missing', () => {
    useAuthStore.setState({ permissions: [], user: { id: '2', tenantId: '1', account: 'guest', name: '访客', status: 1, isSuperAdmin: false, isTenantAdmin: false } });
    renderPage(<InventoryReportsPage />);
    expect(screen.getByText('无权访问')).toBeInTheDocument();
  });
});
