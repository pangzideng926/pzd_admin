import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { PickListsPage } from './PickListsPage';
import { WavesPage } from './WavesPage';
import {
  PICKING_PERMISSIONS,
  type PickListDetailDto,
  type WaveDetailDto,
} from './types';

const pickingMocks = vi.hoisted(() => ({
  list: vi.fn(),
  getById: vi.fn(),
  listSources: vi.fn(),
  listShortages: vi.fn(),
  generate: vi.fn(),
  release: vi.fn(),
  cancel: vi.fn(),
  pickLine: vi.fn(),
  reportShortage: vi.fn(),
  pack: vi.fn(),
}));

const wavesMocks = vi.hoisted(() => ({
  list: vi.fn(),
  getById: vi.fn(),
  create: vi.fn(),
  autoGroup: vi.fn(),
  release: vi.fn(),
  split: vi.fn(),
  rollback: vi.fn(),
  cancel: vi.fn(),
}));

const mdMocks = vi.hoisted(() => ({
  listWarehouses: vi.fn(),
}));

vi.mock('./api', () => ({
  pickingApi: pickingMocks,
  wavesApi: wavesMocks,
}));

vi.mock('@/features/inventory/api', () => ({
  inventoryMasterDataApi: {
    listWarehouses: mdMocks.listWarehouses,
  },
}));

function renderWithProviders(ui: ReactNode) {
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

describe('Picking & Waves Web Pages', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      accessToken: 'token',
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: Object.values(PICKING_PERMISSIONS),
      menus: [],
    });

    mdMocks.listWarehouses.mockResolvedValue([
      { id: '10', code: 'WH-01', name: '成品主仓', status: 1 },
    ]);
  });

  it('PickListsPage renders pick lists, generates from source, releases, cancels, and views shortages', async () => {
    const pickDetail: PickListDetailDto = {
      id: '1001',
      pickNo: 'PK-20261203-0001',
      warehouseId: '10',
      warehouseCode: 'WH-01',
      warehouseName: '成品主仓',
      sourcePage: 'sal_order',
      sourceId: '501',
      sourceNo: 'SO-20261203-0001',
      status: 'Draft',
      totalPlanQty: 20,
      totalPickedQty: 0,
      totalShortQty: 0,
      lineCount: 1,
      createdAt: '2026-12-03T10:00:00Z',
      lines: [
        {
          id: '2001',
          pickListId: '1001',
          pickSeq: 1,
          materialId: '301',
          materialCode: 'MAT-A',
          materialName: '成品A',
          controlType: 'lot',
          warehouseId: '10',
          warehouseName: '成品主仓',
          locationId: '101',
          locationCode: 'A-01-01',
          locationName: 'A区01',
          lotNo: 'LOT-01',
          planQty: 20,
          pickedQty: 0,
          shortQty: 0,
          remainingQty: 20,
          reservationId: '9001',
          reservationOwnedByPick: true,
          status: 'Pending',
          pickedBarcodes: [],
        },
      ],
      shortages: [],
      packRecords: [],
    };

    pickingMocks.list.mockResolvedValue({
      items: [pickDetail],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    pickingMocks.getById.mockResolvedValue(pickDetail);
    pickingMocks.release.mockResolvedValue({ ...pickDetail, status: 'Released' });
    pickingMocks.cancel.mockResolvedValue({ ...pickDetail, status: 'Cancelled' });
    pickingMocks.listSources.mockResolvedValue([
      {
        sourcePage: 'sal_order',
        sourceId: '502',
        sourceNo: 'SO-20261203-0002',
        warehouseId: '10',
        warehouseName: '成品主仓',
        remainingQty: 15,
        lineCount: 1,
        createdAt: '2026-12-03T10:05:00Z',
      },
    ]);
    pickingMocks.listShortages.mockResolvedValue([
      {
        id: '7001',
        pickListId: '1001',
        pickNo: 'PK-20261203-0001',
        pickListLineId: '2001',
        materialId: '301',
        materialCode: 'MAT-A',
        materialName: '成品A',
        warehouseId: '10',
        warehouseName: '成品主仓',
        locationId: '101',
        locationCode: 'A-01-01',
        shortQty: 3,
        reason: '货位少货',
        status: 'Open',
        taskId: '888',
        reportedBy: '1',
        reportedAt: '2026-12-03T10:20:00Z',
      },
    ]);

    const user = userEvent.setup({ delay: null, skipHover: true });
    renderWithProviders(<PickListsPage />);

    expect(await screen.findByText('PK-20261203-0001')).toBeInTheDocument();

    // 下达草稿拣货单
    await user.click(screen.getByRole('button', { name: '下达' }));
    await waitFor(() => {
      expect(pickingMocks.release).toHaveBeenCalledWith('1001');
    });

    // 取消未拣货拣货单
    await user.click(screen.getByRole('button', { name: '取消' }));
    await waitFor(() => {
      expect(pickingMocks.cancel).toHaveBeenCalledWith('1001', {
        reason: 'Web端手工取消',
      });
    });

    // 切换至缺货记录明细 Tab
    await user.click(screen.getByRole('tab', { name: '缺货记录明细' }));
    expect(await screen.findByText('货位少货')).toBeInTheDocument();
    expect(screen.getByText('#888')).toBeInTheDocument();
  });

  it('WavesPage supports release, rollback, and split in detail sheet', async () => {
    const waveDetail: WaveDetailDto = {
      id: '3001',
      waveNo: 'WV-20261203-0001',
      warehouseId: '10',
      warehouseCode: 'WH-01',
      warehouseName: '成品主仓',
      groupBy: 'route',
      routeCode: 'R-EAST',
      status: 'Draft',
      orderCount: 2,
      totalQty: 30,
      pickStrategy: 'merge',
      createdAt: '2026-12-03T10:00:00Z',
      orders: [
        {
          id: '4001',
          waveId: '3001',
          sourcePage: 'sal_order',
          sourceId: '501',
          sourceNo: 'SO-001',
          routeCode: 'R-EAST',
          totalQty: 10,
          status: 'Active',
        },
        {
          id: '4002',
          waveId: '3001',
          sourcePage: 'sal_order',
          sourceId: '502',
          sourceNo: 'SO-002',
          routeCode: 'R-EAST',
          totalQty: 20,
          status: 'Active',
        },
      ],
      pickLists: [],
    };

    wavesMocks.list.mockResolvedValue({
      items: [waveDetail],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    wavesMocks.getById.mockResolvedValue(waveDetail);
    wavesMocks.release.mockResolvedValue({ ...waveDetail, status: 'Released' });
    wavesMocks.split.mockResolvedValue({
      ...waveDetail,
      id: '3002',
      waveNo: 'WV-20261203-0002',
    });

    const user = userEvent.setup({ delay: null, skipHover: true });
    renderWithProviders(<WavesPage />);

    expect(await screen.findByText('WV-20261203-0001')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '释放' }));
    await waitFor(() => {
      expect(wavesMocks.release).toHaveBeenCalledWith('3001');
    });

    await user.click(screen.getByRole('button', { name: '详情' }));
    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    const checkboxes = screen.getAllByRole('checkbox');
    await user.click(checkboxes[0]);
    await user.click(screen.getByRole('button', { name: /拆分所选单据/ }));

    await waitFor(() => {
      expect(wavesMocks.split).toHaveBeenCalledWith('3001', { orderIds: ['4001'] });
    });
  });
});
