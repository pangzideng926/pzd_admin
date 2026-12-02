import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import QualityNonconformingPage from './index';
import type { NonconformingReviewPageDto } from './types';

const mockMrbApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  dispose: vi.fn(),
}));

const mockInvMdApi = vi.hoisted(() => ({
  listWarehouses: vi.fn(),
  listLocations: vi.fn(),
}));

vi.mock('./api', () => ({
  qualityNonconformingApi: mockMrbApi,
}));

vi.mock('@/features/inventory/api', () => ({
  inventoryMasterDataApi: mockInvMdApi,
}));

function renderPage() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter initialEntries={['/quality/nonconforming']}>
          <Routes>
            <Route path="/quality/nonconforming" element={<QualityNonconformingPage />} />
            <Route path="*" element={<div>TargetRoute</div>} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('QualityNonconformingPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'qc_admin',
        name: '质量主管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      permissions: ['qm:review:select', 'qm:review:dispose'],
      menus: [],
      meLoaded: true,
    });
    mockInvMdApi.listWarehouses.mockResolvedValue([]);
    mockInvMdApi.listLocations.mockResolvedValue([]);
  });

  it('lists frozen nonconforming items and executes 3-way disposition', async () => {
    const initialPage: NonconformingReviewPageDto = {
      items: [
        {
          id: '501',
          reviewNo: 'MRB-20261202-0001',
          iqcId: '901',
          iqcLineId: '902',
          iqcDocNo: 'IQC-2026-001',
          materialId: '101',
          materialCode: 'MAT-QC-01',
          materialName: '精密轴套',
          warehouseId: '201',
          warehouseName: '一号主仓',
          locationId: '301',
          locationName: '冻结区A1',
          lotNo: 'LOT-01',
          qty: 5,
          freezePostingId: '801',
          lockId: '701',
          defectDesc: '表面划伤',
          status: 'pending',
          createdAt: '2026-12-02T10:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
      pendingCount: 1,
      disposedCount: 0,
    };

    mockMrbApi.getPage.mockResolvedValue(initialPage);
    mockMrbApi.dispose.mockResolvedValue({
      ...initialPage.items[0],
      status: 'disposed',
      disposition: 'scrap',
      dispositionReason: '严重划伤无法修复，执行报废',
      resultDocType: 'inv_scrap',
      resultDocTypeName: '库存报废单',
      resultDocId: '999',
      resultDocNo: 'SCR-20261202-0001',
      resultDocPath: '/lc/inv_scrap/999',
    });

    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('MRB-20261202-0001')).toBeInTheDocument();
    expect(screen.getByText('精密轴套')).toBeInTheDocument();
    expect(screen.getByText('表面划伤')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '评审处置' }));
    expect(await screen.findByText('选择处置结论（三选一）')).toBeInTheDocument();
    expect(screen.getByText('退货处理')).toBeInTheDocument();
    expect(screen.getByText('让步接收')).toBeInTheDocument();
    expect(screen.getByText('报废核销')).toBeInTheDocument();

    await user.click(screen.getByLabelText(/报废核销/));
    await user.type(
      screen.getByLabelText(/评审意见 \/ 原因说明/),
      '严重划伤无法修复，执行报废',
    );
    await user.click(screen.getByRole('button', { name: '确认评审并生成单据' }));

    await waitFor(() => {
      expect(mockMrbApi.dispose).toHaveBeenCalledWith('501', {
        disposition: 'scrap',
        reason: '严重划伤无法修复，执行报废',
      });
    });
  });
});
