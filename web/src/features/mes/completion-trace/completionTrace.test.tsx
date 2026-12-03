import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { CompletionReceiptsPage } from './CompletionReceiptsPage';
import { GenealogyTracePage } from './GenealogyTracePage';
import type {
  CompletionReceiptDto,
  GenealogyBackwardTraceResultDto,
  RecallFreezeResultDto,
  RecallReportDto,
} from './types';

const mockCompletionApi = vi.hoisted(() => ({
  getPage: vi.fn(),
  getById: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  audit: vi.fn(),
  unaudit: vi.fn(),
  cancel: vi.fn(),
  listLocations: vi.fn(),
}));

const mockGenealogyApi = vi.hoisted(() => ({
  forwardTrace: vi.fn(),
  backwardTrace: vi.fn(),
  getRecallReport: vi.fn(),
  exportRecallReport: vi.fn(),
  freezeAffectedInventory: vi.fn(),
}));

const mockWorkOrderApi = vi.hoisted(() => ({
  getPage: vi.fn(),
}));

const mockMasterDataApi = vi.hoisted(() => ({
  listMaterials: vi.fn(),
  listWarehouses: vi.fn(),
}));

vi.mock('./api', () => ({
  mesCompletionApi: mockCompletionApi,
  mesGenealogyApi: mockGenealogyApi,
}));

vi.mock('../api', () => ({
  mesWorkOrderApi: mockWorkOrderApi,
  mesMasterDataApi: mockMasterDataApi,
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

describe('MES Completion Receipts & Genealogy Trace Frontend Pages', () => {
  const sampleDraftReceipt: CompletionReceiptDto = {
    id: '9101',
    orgId: '1',
    receiptNo: 'CR-20261203-0001',
    workOrderId: '1001',
    woNo: 'WO-20261203-0001',
    workOrderPlanQty: 10,
    workOrderCompletedQty: 0,
    workOrderStatus: 'InProgress',
    materialId: '201',
    materialCode: 'FG-ECU',
    materialName: '域控制器总成',
    materialControlType: 'lot',
    uomId: '301',
    uomName: '台',
    warehouseId: '701',
    warehouseCode: 'WH-FG',
    warehouseName: '成品仓',
    locationId: '801',
    locationCode: 'FG-01',
    locationName: '成品01位',
    lotNo: 'CLOT-20261203-0001',
    produceDate: '2026-12-01T00:00:00Z',
    expireDate: '2027-05-30T00:00:00Z',
    qty: 12,
    autoGenerateBarcodes: true,
    generatedBarcodesJson: null,
    generatedBarcodes: [],
    isOverProduce: true,
    overProduceReason: '客户加单2台',
    fqcConclusion: 'qualified',
    backflushTriggered: false,
    docStatus: 0,
    version: 1,
    createdAt: '2026-12-03T08:00:00Z',
    updatedAt: '2026-12-03T08:00:00Z',
  };

  const sampleAuditedReceipt: CompletionReceiptDto = {
    ...sampleDraftReceipt,
    id: '9102',
    receiptNo: 'CR-20261203-0002',
    qty: 5,
    isOverProduce: false,
    overProduceReason: null,
    backflushTriggered: true,
    docStatus: 2,
    generatedBarcodes: [
      {
        barcodeId: '9901',
        code: 'L-20261203-000001',
        kind: 'lot',
        lotNo: 'CLOT-20261203-0002',
        qty: 5,
      },
    ],
  };

  const sampleRecallReport: RecallReportDto = {
    rootMaterialId: '101',
    rootMaterialCode: 'RM-CU',
    rootMaterialName: '高纯铜杆',
    rootLotNo: 'SUP-LOT-999',
    generatedAt: '2026-12-03T10:00:00Z',
    affectedLotCount: 3,
    totalInStockOnHand: 69,
    totalInStockLocked: 0,
    totalInStockAvailable: 69,
    totalWipQty: 4,
    totalShippedQty: 2,
    affectedNodes: [
      {
        materialId: '101',
        materialCode: 'RM-CU',
        materialName: '高纯铜杆',
        lotNo: 'SUP-LOT-999',
        depth: 0,
      },
      {
        materialId: '201',
        materialCode: 'FG-ECU',
        materialName: '域控制器总成',
        lotNo: 'FG-LOT-777',
        barcodeCode: 'U-20261203-000001',
        depth: 1,
      },
    ],
    links: [
      {
        id: '6001',
        depth: 1,
        completionReceiptId: '9102',
        receiptNo: 'CR-20261203-0002',
        workOrderId: '1001',
        woNo: 'WO-20261203-0001',
        parentMaterialId: '201',
        parentMaterialCode: 'FG-ECU',
        parentMaterialName: '域控制器总成',
        parentLotNo: 'FG-LOT-777',
        parentBarcodeCode: 'U-20261203-000001',
        parentQty: 5,
        childMaterialId: '101',
        childMaterialCode: 'RM-CU',
        childMaterialName: '高纯铜杆',
        childLotNo: 'SUP-LOT-999',
        childQty: 10,
        consumptionType: 'issue',
        consumptionDocNo: 'MI-20261203-0001',
        isReversed: false,
        linkedAt: '2026-12-03T09:00:00Z',
      },
    ],
    inStockItems: [
      {
        balanceId: '7001',
        warehouseId: '701',
        warehouseCode: 'WH-FG',
        warehouseName: '成品仓',
        locationId: '801',
        locationCode: 'FG-01',
        locationName: '成品01位',
        materialId: '201',
        materialCode: 'FG-ECU',
        materialName: '域控制器总成',
        lotNo: 'FG-LOT-777',
        onHand: 3,
        locked: 0,
        reserved: 0,
        available: 3,
      },
    ],
    wipWorkOrders: [
      {
        workOrderId: '1002',
        woNo: 'WO-WIP-002',
        materialId: '201',
        materialCode: 'FG-ECU',
        materialName: '域控制器总成',
        status: 'InProgress',
        planQty: 5,
        completedQty: 0,
        wipQty: 4,
      },
    ],
    shippedDeliveries: [
      {
        deliveryId: '8001',
        deliveryNo: 'SD-20261203-0001',
        deliveryDate: '2026-12-03T00:00:00Z',
        partnerId: '501',
        partnerCode: 'CUST-Z',
        partnerName: '整车大客户Z',
        materialId: '201',
        materialCode: 'FG-ECU',
        materialName: '域控制器总成',
        lotNo: 'FG-LOT-777',
        barcodeCode: 'U-20261203-000001',
        qty: 2,
      },
    ],
  };

  const sampleBackwardResult: GenealogyBackwardTraceResultDto = {
    targetMaterialId: '201',
    targetMaterialCode: 'FG-ECU',
    targetMaterialName: '域控制器总成',
    targetBarcodeCode: 'U-20261203-000001',
    nodes: [],
    links: sampleRecallReport.links,
    purchaseSources: [
      {
        sourceDocType: 'pur_receipt',
        headerId: '4001',
        docNo: 'PR-20261201-0001',
        receiptDate: '2026-12-01T00:00:00Z',
        supplierId: '301',
        supplierCode: 'SUP-A',
        supplierName: '华东铜业供应商',
        materialId: '101',
        materialCode: 'RM-CU',
        materialName: '高纯铜杆',
        lotNo: 'SUP-LOT-999',
        qty: 100,
      },
    ],
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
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
        'mes:completion:select',
        'mes:completion:create',
        'mes:completion:update',
        'mes:completion:delete',
        'mes:completion:audit',
        'mes:completion:unaudit',
        'mes:completion:over_authorize',
        'mes:genealogy:select',
        'mes:genealogy:export',
        'mes:genealogy:freeze',
      ],
      menus: [],
      meLoaded: true,
    });

    mockWorkOrderApi.getPage.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 100,
    });
    mockMasterDataApi.listWarehouses.mockResolvedValue([]);
    mockMasterDataApi.listMaterials.mockResolvedValue([
      { id: '101', code: 'RM-CU', name: '高纯铜杆', stockUomId: '301' },
    ]);
    mockCompletionApi.listLocations.mockResolvedValue([]);
    mockCompletionApi.getPage.mockResolvedValue({
      items: [sampleDraftReceipt, sampleAuditedReceipt],
      total: 2,
      page: 1,
      pageSize: 15,
    });
    mockCompletionApi.getById.mockResolvedValue(sampleAuditedReceipt);
    mockCompletionApi.audit.mockResolvedValue(sampleAuditedReceipt);
    mockCompletionApi.unaudit.mockResolvedValue(sampleDraftReceipt);

    mockGenealogyApi.getRecallReport.mockResolvedValue(sampleRecallReport);
    mockGenealogyApi.backwardTrace.mockResolvedValue(sampleBackwardResult);
    mockGenealogyApi.exportRecallReport.mockResolvedValue(
      new Blob(['xlsx-data'], {
        type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      }),
    );
    const freezeRes: RecallFreezeResultDto = {
      postingId: '9999',
      duplicated: false,
      frozenCount: 1,
      totalFrozenQty: 3,
      alreadyLockedQty: 0,
      message: '已冻结 1 条在库库存记录，合计锁定 3',
      items: [],
    };
    mockGenealogyApi.freezeAffectedInventory.mockResolvedValue(freezeRes);

    Object.defineProperty(URL, 'createObjectURL', {
      writable: true,
      value: vi.fn(() => 'blob:mock-recall'),
    });
    Object.defineProperty(URL, 'revokeObjectURL', {
      writable: true,
      value: vi.fn(),
    });
  });

  it('renders completion receipts, supports audit with FQC/over-produce reason, detail sheet, and unaudit', async () => {
    const user = userEvent.setup();
    renderWithProviders(<CompletionReceiptsPage />);

    expect(
      await screen.findByText('CR-20261203-0001'),
    ).toBeInTheDocument();
    expect(screen.getByText('CR-20261203-0002')).toBeInTheDocument();
    expect(screen.getByText('超产')).toBeInTheDocument();
    expect(screen.getByText('已倒扣')).toBeInTheDocument();

    // 点击审核入库并提交
    await user.click(screen.getByRole('button', { name: /审核入库/ }));
    expect(await screen.findByText('审核完工入库单')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认审核入库' }));

    await waitFor(() => {
      expect(mockCompletionApi.audit).toHaveBeenCalledWith(
        '9101',
        expect.objectContaining({
          fqcConclusion: 'qualified',
          fqcPassed: true,
          overProduceReason: '客户加单2台',
        }),
      );
    });

    // 查看详情抽屉显示自动生码列表
    await user.click(
      screen.getByRole('button', { name: '查看 CR-20261203-0002' }),
    );
    expect(
      await screen.findByText('L-20261203-000001'),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));

    // 点击反审核
    await user.click(screen.getByRole('button', { name: '反审核' }));
    await waitFor(() => {
      expect(mockCompletionApi.unaudit).toHaveBeenCalledWith('9102');
    });
  });

  it('renders forward recall report, exports xlsx, freezes affected inventory, and supports backward trace', async () => {
    const user = userEvent.setup();
    renderWithProviders(<GenealogyTracePage />);

    const lotInput = screen.getByPlaceholderText('输入原料/半成品/成品批次号');
    await user.type(lotInput, 'SUP-LOT-999');
    await user.click(screen.getByRole('button', { name: '执行正向召回分析' }));

    expect(await screen.findByText('WO-20261203-0001')).toBeInTheDocument();
    expect(screen.getByText('FG-LOT-777')).toBeInTheDocument();

    // 切换三个召回影响清单 Tab
    await user.click(screen.getByRole('tab', { name: /受影响在制工单/ }));
    expect(await screen.findByText('WO-WIP-002')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /受影响已发货清单/ }));
    expect(
      await screen.findByText('SD-20261203-0001'),
    ).toBeInTheDocument();
    expect(screen.getByText(/整车大客户Z/)).toBeInTheDocument();

    // 导出 .xlsx
    await user.click(
      screen.getByRole('button', { name: /导出召回报告/ }),
    );
    await waitFor(() => {
      expect(mockGenealogyApi.exportRecallReport).toHaveBeenCalledWith(
        expect.objectContaining({ lotNo: 'SUP-LOT-999' }),
      );
    });

    // 一键冻结受影响库存
    await user.click(
      screen.getByRole('button', { name: /受影响库存一键冻结/ }),
    );
    const reasonInput = await screen.findByPlaceholderText(
      '如：供应商批次质量异常召回冻结',
    );
    await user.type(reasonInput, '铜杆召回冻结');
    await user.click(screen.getByRole('button', { name: '确认一键冻结' }));

    await waitFor(() => {
      expect(mockGenealogyApi.freezeAffectedInventory).toHaveBeenCalledWith(
        expect.objectContaining({
          lotNo: 'SUP-LOT-999',
          reason: '铜杆召回冻结',
        }),
      );
    });

    // 切换反向追溯并查看源头供应商采购入库
    await user.click(screen.getByText(/反向追溯（成品 → 供应商）/));
    await user.click(screen.getByRole('button', { name: '执行反向溯源' }));
    expect(
      await screen.findByText('PR-20261201-0001'),
    ).toBeInTheDocument();
    expect(screen.getByText(/华东铜业供应商/)).toBeInTheDocument();
  });
});
