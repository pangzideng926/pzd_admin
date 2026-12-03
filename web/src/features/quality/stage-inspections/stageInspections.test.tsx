import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import StageInspectionsPage from './StageInspectionsPage';
import type { StageInspectionDto } from './types';

const mockStageApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getById: vi.fn(),
  previewSampling: vi.fn(),
  create: vi.fn(),
  judge: vi.fn(),
  releaseWipFreeze: vi.fn(),
  remove: vi.fn(),
}));

const mockMasterApi = vi.hoisted(() => ({
  listMaterials: vi.fn(),
  listPartners: vi.fn(),
  listWorkOrders: vi.fn(),
  listDeliveries: vi.fn(),
}));

vi.mock('./api', () => ({
  stageInspectionsApi: mockStageApi,
  stageInspectionMasterDataApi: mockMasterApi,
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

describe('StageInspectionsPage (IPQC / FQC / OQC)', () => {
  const frozenIpqc: StageInspectionDto = {
    id: '501',
    inspectNo: 'SI-20261203-0001',
    stage: 'IPQC',
    subType: 'first',
    sourcePage: 'mes_report',
    sourceNo: 'RP-20261203-0001',
    workOrderId: '301',
    woNo: 'WO-20261203-0001',
    woOperationId: '401',
    stepSeq: 10,
    operationName: '粗加工',
    materialId: '201',
    materialCode: 'MAT-01',
    materialName: '精密主轴',
    lotQty: 100,
    sampleQty: 13,
    ac: 0,
    re: 1,
    severity: 'Normal',
    qualifiedQty: 11,
    unqualifiedQty: 2,
    result: 'fail',
    isWipFrozen: true,
    wipFreezeReleased: false,
    ncId: '901',
    ncNo: 'NC-20261203-0001',
    createdAt: '2026-12-03T01:00:00Z',
    updatedAt: '2026-12-03T01:05:00Z',
    items: [],
  };

  const pendingFqc: StageInspectionDto = {
    id: '502',
    inspectNo: 'SI-20261203-0002',
    stage: 'FQC',
    subType: 'fqc',
    sourcePage: 'mes_work_order',
    sourceNo: 'WO-20261203-0002',
    workOrderId: '302',
    woNo: 'WO-20261203-0002',
    materialId: '201',
    materialCode: 'MAT-01',
    materialName: '精密主轴',
    lotQty: 50,
    sampleQty: 8,
    ac: 0,
    re: 1,
    severity: 'Normal',
    qualifiedQty: 0,
    unqualifiedQty: 0,
    result: 'pending',
    isWipFrozen: false,
    wipFreezeReleased: false,
    createdAt: '2026-12-03T02:00:00Z',
    updatedAt: '2026-12-03T02:00:00Z',
    items: [
      {
        id: '601',
        inspectionId: '502',
        seq: 1,
        itemCode: 'QM-OD',
        itemName: '外径尺寸',
        inspectType: 'quantitative',
        lowerLimit: 24.95,
        upperLimit: 25.05,
        unit: 'mm',
        defectLevel: 'critical',
        isMandatory: true,
        sampleQty: 8,
        defectQty: 0,
        itemResult: 'pending',
      },
    ],
  };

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
        'qm:stage_inspect:select',
        'qm:stage_inspect:create',
        'qm:stage_inspect:judge',
        'qm:stage_inspect:release',
        'qm:stage_inspect:delete',
      ],
      menus: [],
      enableMes: true,
      meLoaded: true,
    });

    mockMasterApi.listMaterials.mockResolvedValue([
      { id: '201', code: 'MAT-01', name: '精密主轴' },
    ]);
    mockMasterApi.listPartners.mockResolvedValue([
      { id: '801', code: 'CUS-A', name: '重点客户A' },
    ]);
    mockMasterApi.listWorkOrders.mockResolvedValue([
      {
        id: '302',
        woNo: 'WO-20261203-0002',
        materialId: '201',
        materialCode: 'MAT-01',
        materialName: '精密主轴',
        planQty: 50,
      },
    ]);
    mockMasterApi.listDeliveries.mockResolvedValue([]);

    mockStageApi.getPage.mockResolvedValue({
      items: [frozenIpqc, pendingFqc],
      total: 2,
      page: 1,
      pageSize: 15,
    });
    mockStageApi.getById.mockResolvedValue(pendingFqc);
  });

  it('renders IPQC frozen and pending FQC rows, previews sampling on create, judges pass, and releases WIP freeze', async () => {
    mockStageApi.previewSampling.mockResolvedValue({
      planId: '701',
      planCode: 'PLAN-FQC-01',
      planName: '主轴FQC方案',
      samplingMode: 'aql',
      sampleQty: 8,
      ac: 0,
      re: 1,
      codeLetter: 'D',
      severity: 'Normal',
      description: 'GB/T 2828.1 [Normal] n=8, Ac=0, Re=1',
      items: [
        {
          seq: 1,
          itemCode: 'QM-OD',
          itemName: '外径尺寸',
          inspectType: 'quantitative',
          defectLevel: 'critical',
          isMandatory: true,
        },
      ],
    });
    mockStageApi.create.mockResolvedValue(pendingFqc);
    mockStageApi.judge.mockResolvedValue({
      ...pendingFqc,
      result: 'pass',
      qualifiedQty: 8,
      unqualifiedQty: 0,
    });
    mockStageApi.releaseWipFreeze.mockResolvedValue({
      ...frozenIpqc,
      wipFreezeReleased: true,
    });

    const user = userEvent.setup();
    renderWithProviders(<StageInspectionsPage />);

    expect(await screen.findByText('SI-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('在制已冻结')).toBeInTheDocument();
    expect(screen.getByText('SI-20261203-0002')).toBeInTheDocument();
    await waitFor(() => {
      expect(mockMasterApi.listWorkOrders).toHaveBeenCalledTimes(1);
    });

    // 1. 新建检验单并自动带出抽样方案
    await user.click(screen.getByRole('button', { name: '新建检验单' }));
    await user.click(screen.getByLabelText('检验物料'));
    await user.click(
      await screen.findByRole('option', { name: /MAT-01 - 精密主轴/ }),
    );
    await user.click(screen.getByRole('button', { name: '自动带出抽样方案' }));

    await waitFor(() => {
      expect(mockStageApi.previewSampling).toHaveBeenCalledWith(
        expect.objectContaining({
          stage: 'FQC',
          materialId: '201',
          lotQty: 50,
        }),
      );
    });
    expect(await screen.findByTestId('preview-sample-qty')).toHaveTextContent(
      '8',
    );

    await user.click(screen.getByRole('button', { name: '创建检验单' }));
    await waitFor(() => {
      expect(mockStageApi.create).toHaveBeenCalledWith(
        expect.objectContaining({
          stage: 'FQC',
          materialId: '201',
          lotQty: 50,
        }),
      );
    });

    // 2. 录入判定
    await user.click(screen.getByRole('button', { name: '录入判定' }));
    const measureInput = await screen.findByLabelText('实测值-QM-OD');
    await user.type(measureInput, '25.00');
    await user.click(screen.getByRole('button', { name: '提交检验判定' }));

    await waitFor(() => {
      expect(mockStageApi.judge).toHaveBeenCalledWith(
        '502',
        expect.objectContaining({
          result: 'pass',
          items: expect.arrayContaining([
            expect.objectContaining({
              itemId: '601',
              measuredValue: '25.00',
            }),
          ]),
        }),
      );
    });

    // 3. 评审放行解冻
    await user.click(screen.getByRole('button', { name: '评审解冻放行' }));
    const reasonBox = await screen.findByLabelText('放行评审说明');
    await user.type(reasonBox, '首件返修合格准予放行');
    await user.click(screen.getByRole('button', { name: '确认解冻放行' }));

    await waitFor(() => {
      expect(mockStageApi.releaseWipFreeze).toHaveBeenCalledWith('501', {
        disposition: 'rework',
        reason: '首件返修合格准予放行',
      });
    });
  });

  it('does not call listWorkOrders (/mes/work-orders) and limits creation to OQC when enableMes is false (#101)', async () => {
    useAuthStore.setState({ enableMes: false });
    const user = userEvent.setup();
    renderWithProviders(<StageInspectionsPage />);

    expect(await screen.findByText('SI-20261203-0001')).toBeInTheDocument();
    expect(mockMasterApi.listWorkOrders).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: '新建检验单' }));
    expect(await screen.findByTestId('si-mes-disabled-hint')).toHaveTextContent(
      '当前租户未开启 MES，仅支持 OQC 出货检验',
    );
    expect(mockMasterApi.listWorkOrders).not.toHaveBeenCalled();

    await user.click(screen.getByLabelText('检验阶段'));
    expect(screen.getByRole('option', { name: 'OQC 出货检验' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'IPQC 过程检验' })).not.toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'FQC 完工检验' })).not.toBeInTheDocument();
  });
});
