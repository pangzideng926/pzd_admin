import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { AndonOeePage } from './AndonOeePage';
import { EquipmentPage } from './EquipmentPage';

const mockEquipmentApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getOptions: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  bindWorkCenter: vi.fn(),
  changeStatus: vi.fn(),
  getDowntimes: vi.fn(),
  getMaintenancePlans: vi.fn(),
  createMaintenancePlan: vi.fn(),
  updateMaintenancePlan: vi.fn(),
  removeMaintenancePlan: vi.fn(),
  generateDueMaintenance: vi.fn(),
  getMaintenanceRecords: vi.fn(),
  completeMaintenanceRecord: vi.fn(),
  getOee: vi.fn(),
}));

const mockAndonApi = vi.hoisted(() => ({
  getCalls: vi.fn(),
  createCall: vi.fn(),
  acknowledge: vi.fn(),
  resolve: vi.fn(),
  close: vi.fn(),
  scanEscalations: vi.fn(),
  getStats: vi.fn(),
}));

const mockWorkCenterApi = vi.hoisted(() => ({
  getOptions: vi.fn(),
}));

vi.mock('./api', () => ({
  mesEquipmentApi: mockEquipmentApi,
  mesAndonApi: mockAndonApi,
}));

vi.mock('@/features/mes/api', () => ({
  mesWorkCenterApi: mockWorkCenterApi,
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

describe('MES Equipment, Maintenance, Andon & OEE Pages', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'equip_admin',
        name: '设备主管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      permissions: [
        'mes:equipment:select',
        'mes:equipment:create',
        'mes:equipment:update',
        'mes:equipment:delete',
        'mes:andon:select',
        'mes:andon:create',
        'mes:andon:acknowledge',
        'mes:andon:resolve',
        'mes:andon:close',
        'mes:andon:escalate',
        'mes:oee:select',
      ],
      menus: [],
      meLoaded: true,
    });

    mockWorkCenterApi.getOptions.mockResolvedValue([
      { id: '601', code: 'WC-01', name: '一号CNC产线', centerType: 'line' },
    ]);
    mockEquipmentApi.getOptions.mockResolvedValue([
      {
        id: '701',
        equipmentCode: 'CNC-001',
        equipmentName: '五轴加工中心',
        workCenterId: '601',
        workCenterName: '一号CNC产线',
        status: 'Running',
      },
    ]);
  });

  it('EquipmentPage renders equipment list, generates due maintenance tasks, and completes task', async () => {
    const user = userEvent.setup();

    mockEquipmentApi.getPage.mockResolvedValue({
      items: [
        {
          id: '701',
          orgId: '1',
          equipmentCode: 'CNC-001',
          equipmentName: '五轴加工中心',
          category: 'CNC',
          model: 'DMG-50',
          workCenterId: '601',
          workCenterCode: 'WC-01',
          workCenterName: '一号CNC产线',
          status: 'Running',
          createdAt: '2026-12-03T08:00:00Z',
          updatedAt: '2026-12-03T08:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    });

    mockEquipmentApi.generateDueMaintenance.mockResolvedValue({
      asOfDate: '2026-12-03',
      generatedCount: 1,
      skippedCount: 0,
      records: [],
    });

    mockEquipmentApi.getMaintenanceRecords.mockResolvedValue({
      items: [
        {
          id: '801',
          planId: '81',
          planCode: 'MP-20261203-0001',
          planName: 'CNC日常点检',
          equipmentId: '701',
          equipmentCode: 'CNC-001',
          equipmentName: '五轴加工中心',
          planType: 'inspect',
          taskId: '991',
          dueDate: '2026-12-03T00:00:00Z',
          status: 'Pending',
          createdAt: '2026-12-03T08:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    });

    mockEquipmentApi.completeMaintenanceRecord.mockResolvedValue({
      id: '801',
      status: 'Completed',
      result: 'normal',
    });

    renderWithProviders(<EquipmentPage />);

    await waitFor(() => {
      expect(screen.getByText('CNC-001')).toBeInTheDocument();
      expect(screen.getByText('五轴加工中心')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /扫描生成到期任务/ }));
    await waitFor(() => {
      expect(mockEquipmentApi.generateDueMaintenance).toHaveBeenCalledTimes(1);
      expect(screen.getByText('CNC日常点检')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /执行确认/ }));
    await user.click(screen.getByRole('button', { name: '确认完成' }));

    await waitFor(() => {
      expect(mockEquipmentApi.completeMaintenanceRecord).toHaveBeenCalledWith(
        '801',
        expect.objectContaining({ result: 'normal' }),
      );
    });
  });

  it('AndonOeePage renders Andon calls, triggers escalation scan, and displays OEE KPIs', async () => {
    const user = userEvent.setup();

    mockAndonApi.getCalls.mockResolvedValue({
      items: [
        {
          id: '9001',
          callNo: 'AD-20261203-0001',
          callType: 'equipment',
          callTypeName: '设备故障',
          workCenterId: '601',
          workCenterCode: 'WC-01',
          workCenterName: '一号CNC产线',
          equipmentId: '701',
          equipmentCode: 'CNC-001',
          equipmentName: '五轴加工中心',
          description: '主轴报警',
          status: 'Open',
          currentLevel: 1,
          escalationTimeoutMinutes: 15,
          escalationUserIds: ['1'],
          reportedBy: '1',
          reportedByName: '设备主管',
          reportedAt: '2026-12-03T08:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 50,
    });

    mockAndonApi.getStats.mockResolvedValue({
      totalCalls: 1,
      openCalls: 1,
      acknowledgedCalls: 0,
      escalatedCalls: 0,
      resolvedCalls: 0,
      closedCalls: 0,
      avgResponseSeconds: 45,
      avgResolveSeconds: 300,
      byType: [],
    });

    mockAndonApi.scanEscalations.mockResolvedValue({
      asOfTime: '2026-12-03T08:20:00Z',
      scannedCount: 1,
      escalatedCount: 1,
      escalatedCalls: [],
    });

    mockEquipmentApi.getOee.mockResolvedValue({
      startDate: '2026-12-03',
      endDate: '2026-12-03',
      equipmentCount: 1,
      plannedMinutes: 480,
      downtimeMinutes: 60,
      operatingMinutes: 420,
      reportedWorkMinutes: 336,
      goodQty: 90,
      ngQty: 5,
      scrapQty: 5,
      totalOutputQty: 100,
      availability: 0.875,
      performanceRate: 0.8,
      qualityRate: 0.9,
      oee: 0.63,
      availabilityPct: 87.5,
      performanceRatePct: 80,
      qualityRatePct: 90,
      oeePct: 63,
      downtimeByReason: [],
      items: [
        {
          equipmentId: '701',
          equipmentCode: 'CNC-001',
          equipmentName: '五轴加工中心',
          status: 'Running',
          workCenterId: '601',
          workCenterCode: 'WC-01',
          workCenterName: '一号CNC产线',
          plannedMinutes: 480,
          downtimeMinutes: 60,
          operatingMinutes: 420,
          reportedWorkMinutes: 336,
          goodQty: 90,
          ngQty: 5,
          scrapQty: 5,
          totalOutputQty: 100,
          availability: 0.875,
          performanceRate: 0.8,
          qualityRate: 0.9,
          oee: 0.63,
          availabilityPct: 87.5,
          performanceRatePct: 80,
          qualityRatePct: 90,
          oeePct: 63,
          downtimeByReason: [],
        },
      ],
    });

    renderWithProviders(<AndonOeePage />);

    await waitFor(() => {
      expect(screen.getByText('AD-20261203-0001')).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /扫描超时升级/ }));
    await waitFor(() => {
      expect(mockAndonApi.scanEscalations).toHaveBeenCalledTimes(1);
    });

    await user.click(screen.getByRole('tab', { name: /设备简版 OEE 看板/ }));
    await waitFor(() => {
      expect(screen.getByTestId('oee-kpi-cards')).toHaveTextContent('63%');
      expect(screen.getByTestId('oee-kpi-cards')).toHaveTextContent('87.5%');
      expect(screen.getByTestId('oee-kpi-cards')).toHaveTextContent('90%');
    });
  });
});
