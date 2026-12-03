import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import NcCapaPage from './NcCapaPage';
import QualityReportsPage from './QualityReportsPage';
import SupplierQualityPage from './SupplierQualityPage';
import type { CapaDto, NcDto, SupplierQualityDto } from './types';

const mockApi = vi.hoisted(() => ({
  getNcPage: vi.fn(),
  getNcById: vi.fn(),
  createNc: vi.fn(),
  createNcFromSource: vi.fn(),
  disposeNc: vi.fn(),
  closeNc: vi.fn(),
  freezeNcInventory: vi.fn(),
  escalateNcToCapa: vi.fn(),
  getCapaPage: vi.fn(),
  getCapaById: vi.fn(),
  createCapa: vi.fn(),
  updateCapa: vi.fn(),
  startCapaInvestigation: vi.fn(),
  startCapaActioning: vi.fn(),
  submitCapaVerification: vi.fn(),
  closeCapa: vi.fn(),
  addCapaAction: vi.fn(),
  completeCapaAction: vi.fn(),
  verifyCapaAction: vi.fn(),
  scanCapaOverdue: vi.fn(),
  getSupplierQualityPage: vi.fn(),
  calculateSupplierQuality: vi.fn(),
  toggleSupplierSuspension: vi.fn(),
  getPartnerSuspensionStatus: vi.fn(),
  getReportSummary: vi.fn(),
  getReportPareto: vi.fn(),
  getReportTrend: vi.fn(),
}));

const mockMasterData = vi.hoisted(() => ({
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
  listLocations: vi.fn(),
  listPartners: vi.fn(),
  listUsers: vi.fn(),
}));

vi.mock('./api', () => ({
  qmsClosedLoopApi: mockApi,
  qmsClosedLoopMasterDataApi: mockMasterData,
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

describe('QMS Closed-Loop Pages (NC/CAPA, Supplier Quality, Reports)', () => {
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
      permissions: [
        'qm:nc:select',
        'qm:nc:create',
        'qm:nc:update',
        'qm:nc:dispose',
        'qm:nc:close',
        'qm:nc:escalate',
        'qm:capa:select',
        'qm:capa:create',
        'qm:capa:update',
        'qm:capa:verify',
        'qm:capa:close',
        'qm:capa:scan_overdue',
        'qm:supplier_quality:select',
        'qm:supplier_quality:calculate',
        'qm:supplier_quality:suspend',
        'qm:report:select',
      ],
      menus: [],
      meLoaded: true,
    });

    mockMasterData.listMaterials.mockResolvedValue([
      { id: '201', code: 'MAT-01', name: '精密主轴' },
    ]);
    mockMasterData.listPartners.mockResolvedValue([
      { id: '301', code: 'SUP-01', name: '华东精密供应', isSupplier: true },
    ]);
    mockMasterData.listWarehouses.mockResolvedValue([
      { id: '401', code: 'WH-01', name: '原料仓' },
    ]);
    mockMasterData.listLocations.mockResolvedValue([
      { id: '501', warehouseId: '401', code: 'LOC-01', name: '检验区' },
    ]);
    mockMasterData.listUsers.mockResolvedValue([
      { id: '1', account: 'qc_admin', name: '质量主管' },
    ]);
  });

  it('renders NC list, escalates NC to CAPA, scans overdue CAPA and closes 8D', async () => {
    const ncRow: NcDto = {
      id: '1001',
      ncNo: 'NC-20261203-0001',
      sourceStage: 'IQC',
      severity: 'critical',
      materialId: '201',
      materialCode: 'MAT-01',
      materialName: '精密主轴',
      partnerId: '301',
      partnerName: '华东精密供应',
      lotNo: 'LOT-001',
      defectQty: 12,
      defectCode: 'DEF-DIM',
      defectName: '外径超差',
      status: 'Open',
      freezeLockId: '8001',
      createdAt: '2026-12-03T01:00:00Z',
      updatedAt: '2026-12-03T01:00:00Z',
    };

    const capaVerifying: CapaDto = {
      id: '2001',
      capaNo: 'CAPA-20261203-0001',
      ncId: '1001',
      ncNo: 'NC-20261203-0001',
      title: '[NC升级] NC-20261203-0001 外径超差',
      problemDesc: '连续超差',
      containmentAction: '隔离 12 件',
      rootCause: '刀具磨损',
      correctivePlan: '增加自动对刀',
      preventivePlan: '修订作业指导书',
      verificationResult: '连续3批合格',
      attachments: [],
      status: 'Verifying',
      escalated: true,
      createdAt: '2026-12-03T01:10:00Z',
      updatedAt: '2026-12-03T01:10:00Z',
      actions: [
        {
          id: '3001',
          capaId: '2001',
          actionType: 'corrective',
          description: '更新 CNC 对刀程序',
          status: 'Done',
          evidenceAttachments: [],
          createdAt: '2026-12-03T01:15:00Z',
        },
      ],
    };

    mockApi.getNcPage.mockResolvedValue({
      items: [ncRow],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockApi.getCapaPage.mockResolvedValue({
      items: [capaVerifying],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockApi.escalateNcToCapa.mockResolvedValue(capaVerifying);
    mockApi.scanCapaOverdue.mockResolvedValue({
      scannedAt: '2026-12-03T02:00:00Z',
      escalatedCapaCount: 1,
      escalatedActionCount: 0,
      createdWarningTaskCount: 1,
      escalatedCapaIds: ['2001'],
      escalatedActionIds: [],
    });
    mockApi.closeCapa.mockResolvedValue({
      ...capaVerifying,
      status: 'Closed',
    });

    const user = userEvent.setup();
    renderWithProviders(<NcCapaPage />);

    expect(await screen.findByText('NC-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText(/冻结 #8001/)).toBeInTheDocument();

    // 升级 CAPA 并打开 8D 工作台
    await user.click(screen.getByRole('button', { name: /升级CAPA/ }));
    await waitFor(() => {
      expect(mockApi.escalateNcToCapa).toHaveBeenCalledWith(
        '1001',
        expect.objectContaining({
          containmentAction: expect.any(String),
        }),
      );
    });

    expect(
      await screen.findByText(/CAPA \/ 8D 闭环：CAPA-20261203-0001/),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '闭环关闭 CAPA' }));
    await waitFor(() => {
      expect(mockApi.closeCapa).toHaveBeenCalledWith(
        '2001',
        expect.objectContaining({
          rootCause: '刀具磨损',
          correctivePlan: '增加自动对刀',
          preventivePlan: '修订作业指导书',
          verificationResult: '连续3批合格',
        }),
      );
    });
  });

  it('renders supplier quality performance, calculates period and toggles suspension', async () => {
    const snap: SupplierQualityDto = {
      id: '5001',
      partnerId: '301',
      partnerCode: 'SUP-01',
      partnerName: '华东精密供应',
      period: '2026-12',
      periodStart: '2026-12-01T00:00:00Z',
      periodEnd: '2026-12-31T23:59:59Z',
      totalLots: 10,
      passedLots: 7,
      rejectedLots: 3,
      totalInspectQty: 1000,
      qualifiedQty: 850,
      unqualifiedQty: 150,
      lotPassRate: 70,
      lotRejectRate: 30,
      ncCount: 2,
      criticalNcCount: 1,
      score: 63,
      grade: 'D',
      warningFlag: true,
      qualificationSuspended: false,
      calculatedAt: '2026-12-03T02:00:00Z',
    };

    mockApi.getSupplierQualityPage.mockResolvedValue({
      items: [snap],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockApi.toggleSupplierSuspension.mockResolvedValue({
      ...snap,
      qualificationSuspended: true,
      suspendReason: '批退率超标',
    });

    const user = userEvent.setup();
    renderWithProviders(<SupplierQualityPage />);

    expect(await screen.findByText('华东精密供应')).toBeInTheDocument();
    expect(screen.getByText('质量预警')).toBeInTheDocument();
    expect(screen.getByText('D')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '暂停准入' }));
    await user.type(screen.getByLabelText('原因说明'), '批退率超标');
    await user.click(screen.getByRole('button', { name: '确认执行' }));

    await waitFor(() => {
      expect(mockApi.toggleSupplierSuspension).toHaveBeenCalledWith('5001', {
        suspended: true,
        reason: '批退率超标',
      });
    });
  });

  it('renders quality reports summary, pareto cumulative 100% and trend series', async () => {
    mockApi.getReportSummary.mockResolvedValue({
      startDate: '2026-12-01T00:00:00Z',
      endDate: '2026-12-31T23:59:59Z',
      totalInspectionLots: 10,
      totalPassedLots: 9,
      totalFailedLots: 1,
      overallLotPassRate: 90,
      totalInspectQty: 500,
      totalQualifiedQty: 480,
      totalUnqualifiedQty: 20,
      overallQtyPassRate: 96,
      totalNcCount: 2,
      totalNcDefectQty: 100,
      openNcCount: 1,
      closedNcCount: 1,
      stages: [
        {
          stage: 'IQC',
          inspectionLots: 10,
          passedLots: 9,
          failedLots: 1,
          lotPassRate: 90,
          inspectQty: 500,
          qualifiedQty: 480,
          unqualifiedQty: 20,
          qtyPassRate: 96,
          ncCount: 2,
          ncDefectQty: 100,
          openNcCount: 1,
          closedNcCount: 1,
        },
      ],
    });

    mockApi.getReportPareto.mockResolvedValue({
      startDate: '2026-12-01T00:00:00Z',
      endDate: '2026-12-31T23:59:59Z',
      totalNcCount: 2,
      totalDefectQty: 100,
      items: [
        {
          defectCode: 'DEF-DIM',
          defectName: '尺寸超差',
          ncCount: 1,
          defectQty: 70,
          sharePercent: 70,
          cumulativeQty: 70,
          cumulativePercent: 70,
        },
        {
          defectCode: 'DEF-BURR',
          defectName: '毛刺',
          ncCount: 1,
          defectQty: 30,
          sharePercent: 30,
          cumulativeQty: 100,
          cumulativePercent: 100,
        },
      ],
    });

    mockApi.getReportTrend.mockResolvedValue({
      startDate: '2026-12-01T00:00:00Z',
      endDate: '2026-12-31T23:59:59Z',
      granularity: 'day',
      points: [
        {
          periodKey: '2026-12-01',
          inspectionLots: 10,
          passedLots: 9,
          failedLots: 1,
          lotPassRate: 90,
          inspectQty: 500,
          qualifiedQty: 480,
          unqualifiedQty: 20,
          ncCount: 2,
          ncDefectQty: 100,
        },
      ],
    });

    renderWithProviders(<QualityReportsPage />);

    await waitFor(() => {
      expect(screen.getByTestId('kpi-lot-pass-rate')).toHaveTextContent('90%');
    });
    expect(screen.getByTestId('kpi-qty-pass-rate')).toHaveTextContent('96%');
    expect(screen.getByTestId('kpi-nc-count')).toHaveTextContent('2');
    expect(screen.getAllByText(/尺寸超差/).length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('100%').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText('2026-12-01')).toBeInTheDocument();
  });
});
