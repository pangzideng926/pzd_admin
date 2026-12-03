import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import GateLogsPage from './GateLogsPage';
import InspectPlansPage from './InspectPlansPage';
import type { InspectPlanDto } from './types';

const mockQmsApi = vi.hoisted(() => ({
  getPlans: vi.fn(),
  getPlanById: vi.fn(),
  createPlan: vi.fn(),
  updatePlan: vi.fn(),
  deletePlan: vi.fn(),
  auditPlan: vi.fn(),
  invalidatePlan: vi.fn(),
  createNewVersion: vi.fn(),
  calculateSampling: vi.fn(),
  getSwitchState: vi.fn(),
  getOverrides: vi.fn(),
  createOverride: vi.fn(),
  updateOverride: vi.fn(),
  deleteOverride: vi.fn(),
  getLogs: vi.fn(),
  checkGate: vi.fn(),
}));

vi.mock('./api', () => ({
  qmsEngineApi: mockQmsApi,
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

describe('QMS Engine Pages (Plans, GB/T 2828.1 Calculator, Gate Logs)', () => {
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
        'qm:plan:select',
        'qm:plan:create',
        'qm:plan:update',
        'qm:plan:delete',
        'qm:plan:audit',
        'qm:plan:invalidate',
        'qm:sampling:calculate',
        'qm:gate:select',
        'qm:gate:manage',
        'qm:gate:check',
      ],
      menus: [],
      meLoaded: true,
    });
  });

  it('renders inspect plans, audits draft, creates new version, and calculates GB/T 2828.1 AQL', async () => {
    const draftPlan: InspectPlanDto = {
      id: '101',
      planCode: 'QMP-IQC-01',
      planName: '主轴来料AQL方案',
      stage: 'IQC',
      materialId: '201',
      materialCode: 'MAT-01',
      materialName: '精密主轴',
      version: 'V1.0',
      docStatus: 0,
      samplingMode: 'aql',
      inspectionLevel: 'II',
      defaultAql: 1.0,
      createdAt: '2026-12-03T00:00:00Z',
      updatedAt: '2026-12-03T00:00:00Z',
      items: [],
    };

    const auditedPlan: InspectPlanDto = { ...draftPlan, docStatus: 2 };

    mockQmsApi.getPlans
      .mockResolvedValueOnce({
        items: [draftPlan],
        total: 1,
        page: 1,
        pageSize: 15,
      })
      .mockResolvedValue({
        items: [auditedPlan],
        total: 1,
        page: 1,
        pageSize: 15,
      });

    mockQmsApi.auditPlan.mockResolvedValue(auditedPlan);
    mockQmsApi.createNewVersion.mockResolvedValue({
      ...auditedPlan,
      id: '102',
      version: 'V2.0',
      docStatus: 0,
    });
    mockQmsApi.calculateSampling.mockResolvedValue({
      samplingMode: 'aql',
      lotSize: 1000,
      sampleQty: 80,
      isFullInspection: false,
      codeLetter: 'J',
      redirectedCodeLetter: 'J',
      inspectionLevel: 'II',
      severity: 'Normal',
      aql: 1.0,
      ac: 2,
      re: 3,
      description: 'GB/T 2828.1 [Normal] 水平 II / 字码 J / AQL 1：n=80, Ac=2, Re=3',
    });

    const user = userEvent.setup();
    renderWithProviders(<InspectPlansPage />);

    expect(await screen.findByText('QMP-IQC-01')).toBeInTheDocument();
    expect(screen.getByText('主轴来料AQL方案')).toBeInTheDocument();

    // 审核生效
    await user.click(screen.getByRole('button', { name: '审核生效' }));
    await waitFor(() => {
      expect(mockQmsApi.auditPlan).toHaveBeenCalledWith('101');
    });

    // 已审核状态显示“生成新版本”
    expect(await screen.findByRole('button', { name: '生成新版本' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '生成新版本' }));
    await waitFor(() => {
      expect(mockQmsApi.createNewVersion).toHaveBeenCalledWith('101');
    });

    // 切换到 GB/T 2828.1 抽样试算器
    await user.click(screen.getByRole('tab', { name: /抽样试算器/ }));
    await user.click(screen.getByRole('button', { name: '立即试算抽样方案' }));

    await waitFor(() => {
      expect(mockQmsApi.calculateSampling).toHaveBeenCalledWith(
        expect.objectContaining({
          samplingMode: 'aql',
          lotSize: 1000,
          inspectionLevel: 'II',
          aql: 1,
          severity: 'Normal',
        }),
      );
    });

    expect(await screen.findByTestId('calc-code-letter')).toHaveTextContent('J');
    expect(screen.getByTestId('calc-sample-qty')).toHaveTextContent('80');
    expect(screen.getByTestId('calc-ac')).toHaveTextContent('2');
    expect(screen.getByTestId('calc-re')).toHaveTextContent('3');
  });

  it('renders gate audit logs and creates material/partner gate override', async () => {
    mockQmsApi.getLogs.mockResolvedValue({
      items: [
        {
          id: '9001',
          stage: 'FQC',
          sourcePage: 'mes_finish_in',
          sourceNo: 'FIN-20261203-01',
          materialId: '201',
          materialCode: 'MAT-01',
          materialName: '精密主轴',
          decision: 'Blocked',
          planCode: 'PLAN-FQC-01',
          evaluatedAt: '2026-12-03T03:00:00Z',
          detailMessage: '未找到已审核通过的 FQC 检验结果',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mockQmsApi.getOverrides.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 15,
    });
    mockQmsApi.createOverride.mockResolvedValue({
      id: '701',
      stage: 'OQC',
      materialId: '201',
      partnerId: '301',
      isBypassed: true,
      reason: '客户免检协议',
      status: 1,
      createdAt: '2026-12-03T03:05:00Z',
      updatedAt: '2026-12-03T03:05:00Z',
    });

    const user = userEvent.setup();
    renderWithProviders(<GateLogsPage />);

    expect(await screen.findByText('FIN-20261203-01')).toBeInTheDocument();
    expect(screen.getByText('拦截 (Blocked)')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '新增门禁豁免' }));
    await user.type(screen.getByLabelText('物料 ID（选填）'), '201');
    await user.type(screen.getByLabelText('往来单位 ID（选填）'), '301');
    await user.type(screen.getByLabelText('豁免原因说明'), '客户免检协议');
    await user.click(screen.getByRole('button', { name: '保存豁免开关' }));

    await waitFor(() => {
      expect(mockQmsApi.createOverride).toHaveBeenCalledWith(
        expect.objectContaining({
          stage: 'OQC',
          materialId: '201',
          partnerId: '301',
          isBypassed: true,
          reason: '客户免检协议',
          status: 1,
        }),
      );
    });
  });
});
