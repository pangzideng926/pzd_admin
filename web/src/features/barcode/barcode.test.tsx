import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { BarcodeDetailDrawer } from './components/BarcodeDetailDrawer';
import { ContainerPackDialog } from './components/ContainerActionDialogs';
import { ScanResolveDialog } from './components/ScanResolveDialog';
import BarcodeGeneratePage from './generate';
import BarcodeRecordsPage from './records';
import type {
  BarcodeDetailDto,
  BarcodeGenerateResultDto,
  BcBarcodeDto,
  ScanResolveResultDto,
} from './types';
import {
  BARCODE_PERMISSIONS,
  calculateBarcodePackBreakdown,
  calculateExpireDate,
  evaluateBarcodeActionGuards,
} from './utils';

const apiMocks = vi.hoisted(() => ({
  generate: vi.fn(),
  batches: vi.fn(),
  page: vi.fn(),
  detail: vi.fn(),
  recordPrint: vi.fn(),
  reprint: vi.fn(),
  void: vi.fn(),
  split: vi.fn(),
  merge: vi.fn(),
  replace: vi.fn(),
  containerPage: vi.fn(),
  containerDetail: vi.fn(),
  containerGenerate: vi.fn(),
  containerPack: vi.fn(),
  containerUnpack: vi.fn(),
  containerTransfer: vi.fn(),
  scanResolve: vi.fn(),
  listMaterials: vi.fn(),
  listPackageSpecs: vi.fn(),
  listUoms: vi.fn(),
  listContainerTypes: vi.fn(),
  listWarehouses: vi.fn(),
  listLocations: vi.fn(),
  listPublishedPages: vi.fn(),
  printTemplatesPage: vi.fn(),
}));

const printModalSpy = vi.hoisted(() => ({
  lastOnPrinted: null as null | (() => void),
}));

vi.mock('./api', () => ({
  barcodeApi: {
    generate: apiMocks.generate,
    batches: apiMocks.batches,
    page: apiMocks.page,
    detail: apiMocks.detail,
    recordPrint: apiMocks.recordPrint,
    reprint: apiMocks.reprint,
    void: apiMocks.void,
    split: apiMocks.split,
    merge: apiMocks.merge,
    replace: apiMocks.replace,
  },
  containerApi: {
    page: apiMocks.containerPage,
    detail: apiMocks.containerDetail,
    generate: apiMocks.containerGenerate,
    pack: apiMocks.containerPack,
    unpack: apiMocks.containerUnpack,
    transfer: apiMocks.containerTransfer,
  },
  scanApi: {
    resolve: apiMocks.scanResolve,
  },
  barcodeMasterDataApi: {
    listMaterials: apiMocks.listMaterials,
    listPackageSpecs: apiMocks.listPackageSpecs,
    listUoms: apiMocks.listUoms,
    listContainerTypes: apiMocks.listContainerTypes,
    listWarehouses: apiMocks.listWarehouses,
    listLocations: apiMocks.listLocations,
    listPublishedPages: apiMocks.listPublishedPages,
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    page: apiMocks.printTemplatesPage,
  },
}));

vi.mock('@/features/print/preview/PrintPreviewModal', () => ({
  PrintPreviewModal: (props: {
    open: boolean;
    title?: string;
    data: unknown[];
    onPrinted?: () => void;
    onClose: () => void;
  }) => {
    printModalSpy.lastOnPrinted = props.onPrinted ?? null;
    if (!props.open) return null;
    return (
      <div data-testid="mock-print-modal">
        <div>{props.title}</div>
        <div>共 {props.data.length} 条标签数据</div>
        <button type="button" onClick={() => props.onPrinted?.()}>
          模拟完成打印
        </button>
        <button type="button" onClick={props.onClose}>
          关闭模拟打印
        </button>
      </div>
    );
  },
}));

function renderWithProviders(ui: ReactNode) {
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

function makeBarcode(overrides: Partial<BcBarcodeDto> = {}): BcBarcodeDto {
  return {
    id: '101',
    code: 'L-20261130-000001',
    kind: 'lot',
    materialId: '1',
    materialCode: 'MAT-LOT-01',
    materialName: '不锈钢螺丝',
    lotNo: 'LOT-20261130-0001',
    qty: 10,
    uomId: '10',
    uomCode: 'PCS',
    uomName: '个',
    flowStatus: 'created',
    validStatus: 'normal',
    qualityStatus: 'uninspected',
    printCount: 0,
    isHeld: false,
    createdAt: '2026-11-30T10:00:00Z',
    updatedAt: '2026-11-30T10:00:00Z',
    ...overrides,
  };
}

describe('Barcode utilities & pages', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      accessToken: 'test-token',
      refreshToken: 'test-refresh',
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
      permissions: Object.values(BARCODE_PERMISSIONS),
      menus: [],
    });

    apiMocks.listMaterials.mockResolvedValue([
      {
        id: '1',
        code: 'MAT-LOT-01',
        name: '不锈钢螺丝',
        spec: 'M4*10',
        controlType: 'lot',
        stockUomId: '10',
        shelfLifeDays: 180,
        inspectMode: 'required',
        defaultPackageSpecId: '20',
        status: 1,
      },
      {
        id: '2',
        code: 'MAT-UNIT-01',
        name: '精密传感器',
        controlType: 'unit',
        stockUomId: '10',
        shelfLifeDays: 365,
        inspectMode: 'exempt',
        status: 1,
      },
      {
        id: '3',
        code: 'MAT-ITEM-01',
        name: '普通劳保手套',
        controlType: 'item',
        stockUomId: '10',
        inspectMode: 'exempt',
        status: 1,
      },
    ]);
    apiMocks.listPackageSpecs.mockResolvedValue([
      {
        id: '20',
        code: 'PKG-10',
        name: '10个/包',
        materialId: '1',
        qtyPerPack: 10,
        uomId: '10',
        status: 1,
      },
    ]);
    apiMocks.listUoms.mockResolvedValue([
      { id: '10', code: 'PCS', name: '个', precision: 2, status: 1 },
    ]);
    apiMocks.listPublishedPages.mockResolvedValue([]);
    apiMocks.printTemplatesPage.mockResolvedValue({
      items: [
        {
          id: 'tpl-lot',
          code: 'bc_lot_label',
          name: '批号码标准标签',
          templateType: 'LotLabel',
          paperType: 'Custom',
          width: 60,
          height: 40,
          orientation: 'landscape',
          templateJson: '{}',
          status: 1,
        },
        {
          id: 'tpl-unit',
          code: 'bc_unit_label',
          name: '单品码标准标签',
          templateType: 'UnitLabel',
          paperType: 'Custom',
          width: 60,
          height: 40,
          orientation: 'landscape',
          templateJson: '{}',
          status: 1,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 100,
    });
  });

  it('calculates pack breakdown with remainder and expire date accurately', () => {
    const exact = calculateBarcodePackBreakdown({
      kind: 'lot',
      totalQty: 10000,
      perPackQty: 10,
    });
    expect(exact.valid).toBe(true);
    expect(exact.packCount).toBe(1000);
    expect(exact.remainderQty).toBe(0);
    expect(exact.summaryText).toBe('10000 / 10 = 1000 张');

    const withRemainder = calculateBarcodePackBreakdown({
      kind: 'lot',
      totalQty: 100,
      perPackQty: 30,
    });
    expect(withRemainder.valid).toBe(true);
    expect(withRemainder.fullPackCount).toBe(3);
    expect(withRemainder.remainderQty).toBe(10);
    expect(withRemainder.packCount).toBe(4);
    expect(withRemainder.summaryText).toBe('100 / 30 = 3 张×30 + 1 张尾数×10');

    const unitInvalid = calculateBarcodePackBreakdown({
      kind: 'unit',
      totalQty: 2.5,
    });
    expect(unitInvalid.valid).toBe(false);

    const overLimit = calculateBarcodePackBreakdown({
      kind: 'lot',
      totalQty: 5001,
      perPackQty: 1,
    });
    expect(overLimit.valid).toBe(false);

    expect(calculateExpireDate('2026-01-01', 30)).toBe('2026-01-31');
    expect(calculateExpireDate('', 30)).toBeNull();
  });

  it('enforces action guards for held, in-stock, void, and unit barcodes', () => {
    const perms = {
      canReprint: true,
      canVoid: true,
      canSplit: true,
      canMerge: true,
      canReplace: true,
    };

    const inStockLot = makeBarcode({ flowStatus: 'in_stock' });
    const inStockGuards = evaluateBarcodeActionGuards(inStockLot, perms);
    expect(inStockGuards.void.allowed).toBe(false);
    expect(inStockGuards.void.reason).toContain('不能直接作废');
    expect(inStockGuards.split.allowed).toBe(true);

    const heldLot = makeBarcode({ isHeld: true, holdReason: '待质量复核' });
    const heldGuards = evaluateBarcodeActionGuards(heldLot, perms);
    expect(heldGuards.reprint.allowed).toBe(true);
    expect(heldGuards.void.allowed).toBe(false);
    expect(heldGuards.split.allowed).toBe(false);
    expect(heldGuards.merge.allowed).toBe(false);
    expect(heldGuards.replace.allowed).toBe(false);

    const unitBarcode = makeBarcode({ kind: 'unit', qty: 1 });
    const unitGuards = evaluateBarcodeActionGuards(unitBarcode, perms);
    expect(unitGuards.split.allowed).toBe(false);
    expect(unitGuards.merge.allowed).toBe(false);
    expect(unitGuards.replace.allowed).toBe(true);
  });

  it('supports material selection, breakdown calculation, preview, 1000-barcode generation pagination, and print-record', async () => {
    const user = userEvent.setup();

    const previewResponse: BarcodeGenerateResultDto = {
      batch: null,
      barcodes: [],
      previewCodes: ['L-20261130-000001', 'L-20261130-000002', 'L-20261130-000003', 'L-20261130-000004'],
      lotNo: 'LOT-20261130-0001',
      perPackQty: 30,
      packCount: 4,
      expireDate: '2027-05-29',
      qualityStatus: 'uninspected',
      duplicated: false,
    };

    const thousandBarcodes = Array.from({ length: 1000 }, (_, i) =>
      makeBarcode({
        id: String(1000 + i),
        code: `L-20261130-${String(i + 1).padStart(6, '0')}`,
        qty: 10,
      }),
    );

    const generateResponse: BarcodeGenerateResultDto = {
      batch: {
        id: '9001',
        batchNo: 'BG-20261130-0001',
        materialId: '1',
        materialCode: 'MAT-LOT-01',
        materialName: '不锈钢螺丝',
        kind: 'lot',
        lotNo: 'LOT-20261130-0001',
        totalQty: 10000,
        perPackQty: 10,
        packCount: 1000,
        uomId: '10',
        uomName: '个',
        generatedBy: '1',
        generatedAt: '2026-11-30T10:00:00Z',
        printedCount: 0,
        traceId: 'trace-gen-1000',
      },
      barcodes: thousandBarcodes,
      previewCodes: [],
      lotNo: 'LOT-20261130-0001',
      perPackQty: 10,
      packCount: 1000,
      expireDate: '2027-05-29',
      qualityStatus: 'uninspected',
      duplicated: false,
    };

    apiMocks.generate
      .mockResolvedValueOnce(previewResponse)
      .mockResolvedValueOnce(generateResponse);
    apiMocks.recordPrint.mockResolvedValue(undefined);

    renderWithProviders(<BarcodeGeneratePage />);

    // Wait for materials to load
    const selectTrigger = await screen.findByLabelText('选择物料');
    await user.click(selectTrigger);

    // Item material should be disabled with clear badge
    const itemOption = await screen.findByRole('option', {
      name: /MAT-ITEM-01/,
    });
    expect(itemOption).toHaveAttribute('aria-disabled', 'true');
    expect(itemOption).toHaveTextContent('品号管控·不可生码');

    // Choose lot material
    const lotOption = screen.getByRole('option', { name: /MAT-LOT-01/ });
    await user.click(lotOption);

    // Default package spec qtyPerPack = 10 should populate
    const perPackInput = screen.getByLabelText('每码数量') as HTMLInputElement;
    expect(perPackInput.value).toBe('10');

    // Enter totalQty = 100, perPack = 30 -> shows remainder breakdown
    const totalInput = screen.getByLabelText('总数量 *');
    await user.clear(totalInput);
    await user.type(totalInput, '100');
    await user.clear(perPackInput);
    await user.type(perPackInput, '30');

    expect(screen.getByTestId('pack-breakdown-text')).toHaveTextContent(
      '100 / 30 = 3 张×30 + 1 张尾数×10',
    );

    // Click preview
    await user.click(screen.getByRole('button', { name: '预览条码' }));
    await waitFor(() => {
      expect(apiMocks.generate).toHaveBeenCalledWith(
        expect.objectContaining({
          previewOnly: true,
          kind: 'lot',
          materialId: '1',
          totalQty: 100,
          perPackQty: 30,
        }),
      );
    });
    expect(await screen.findByText('L-20261130-000001')).toBeInTheDocument();

    // Update to 10000 / 10 = 1000 packs and confirm generate
    await user.clear(totalInput);
    await user.type(totalInput, '10000');
    await user.clear(perPackInput);
    await user.type(perPackInput, '10');
    expect(screen.getByTestId('pack-breakdown-text')).toHaveTextContent(
      '10000 / 10 = 1000 张',
    );

    await user.click(screen.getByRole('button', { name: '确认生成' }));
    await waitFor(() => {
      expect(apiMocks.generate).toHaveBeenLastCalledWith(
        expect.objectContaining({
          previewOnly: false,
          totalQty: 10000,
          perPackQty: 10,
        }),
        expect.stringMatching(/^bcgen-/),
      );
    });

    // Shows batch summary and paginated 1000 barcodes (page 1 / 20)
    expect(
      await screen.findByText(/批次 BG-20261130-0001 已落库（共 1000 张/),
    ).toBeInTheDocument();
    expect(screen.getByText(/当前第 1 \/ 20 页/)).toBeInTheDocument();

    // Navigate to page 2
    await user.click(screen.getByRole('button', { name: '下一页' }));
    expect(screen.getByText(/当前第 2 \/ 20 页/)).toBeInTheDocument();
    expect(screen.getByText('L-20261130-000051')).toBeInTheDocument();

    // Click print labels -> triggers PrintPreviewModal -> onPrinted calls recordPrint
    await user.click(screen.getByRole('button', { name: /打印标签 \(1000\)/ }));
    expect(await screen.findByTestId('mock-print-modal')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '模拟完成打印' }));

    await waitFor(() => {
      expect(apiMocks.recordPrint).toHaveBeenCalledWith(
        expect.objectContaining({
          copies: 1,
          codes: expect.arrayContaining(['L-20261130-000001', 'L-20261130-001000']),
        }),
      );
    });
  });

  it('renders BarcodeDetailDrawer with hold guard, logs, and navigable parent/child relations', async () => {
    const user = userEvent.setup();
    const onSelectCode = vi.fn();

    const detailDto: BarcodeDetailDto = {
      barcode: makeBarcode({
        code: 'L-20261130-000002',
        flowStatus: 'in_stock',
        isHeld: true,
        holdReason: '质检复核挂起',
      }),
      hold: {
        id: '55',
        reason: '质检复核挂起',
        heldBy: '2',
        heldByName: '质检员',
        heldAt: '2026-11-30T11:00:00Z',
      },
      logs: [
        {
          id: '1',
          barcodeId: '101',
          action: 'split',
          qtyBefore: 0,
          qtyDelta: 10,
          qtyAfter: 10,
          operatorId: '1',
          operatorName: '张三',
          occurredAt: '2026-11-30T10:30:00Z',
          traceId: 'trace-split-1',
          remark: '现场拆包',
        },
      ],
      parents: [
        {
          id: '10',
          relatedBarcodeId: '100',
          relatedCode: 'L-20261130-000001',
          relatedKind: 'lot',
          relatedQty: 90,
          relatedFlowStatus: 'in_stock',
          relatedValidStatus: 'normal',
          type: 'split',
          qty: 10,
          operatorId: '1',
          occurredAt: '2026-11-30T10:30:00Z',
        },
      ],
      children: [],
      docLinks: [],
    };

    apiMocks.detail.mockResolvedValue(detailDto);

    renderWithProviders(
      <BarcodeDetailDrawer
        open
        code="L-20261130-000002"
        onOpenChange={vi.fn()}
        onSelectCode={onSelectCode}
        onTriggerAction={vi.fn()}
      />,
    );

    // Hold banner visible; reprint enabled while void/split/merge/replace disabled
    expect(await screen.findByTestId('barcode-hold-banner')).toHaveTextContent(
      '质检复核挂起',
    );
    expect(screen.getByRole('button', { name: '补打' })).toBeEnabled();
    expect(screen.getByRole('button', { name: '拆分' })).toBeDisabled();
    expect(screen.getByRole('button', { name: '合并' })).toBeDisabled();
    expect(screen.getByRole('button', { name: '换码' })).toBeDisabled();
    expect(screen.getByRole('button', { name: '作废' })).toBeDisabled();

    // Switch to logs tab
    await user.click(screen.getByRole('tab', { name: /履历/ }));
    expect(await screen.findByText(/现场拆包/)).toBeInTheDocument();
    expect(screen.getByText(/张三/)).toBeInTheDocument();

    // Switch to relations tab and click parent code
    await user.click(screen.getByRole('tab', { name: /溯源/ }));
    const parentBtn = await screen.findByRole('button', {
      name: 'L-20261130-000001',
    });
    await user.click(parentBtn);
    expect(onSelectCode).toHaveBeenCalledWith('L-20261130-000001');
  });

  it('resolves container code in ScanResolveDialog and expands nested barcodes', async () => {
    const user = userEvent.setup();

    const scanResult: ScanResolveResultDto = {
      matched: true,
      rawValue: 'C-20261130-00001',
      kind: 'container',
      container: {
        container: {
          id: '501',
          barcodeId: '601',
          code: 'C-20261130-00001',
          containerTypeId: '30',
          containerTypeCode: 'PALLET-A',
          containerTypeName: '标准木托盘',
          kind: 'pallet',
          capacityMode: 'barcode_count',
          capacity: 50,
          allowNest: true,
          status: 'in_use',
          warehouseName: '主仓库',
          locationName: 'A-01-01',
          directItemCount: 2,
          totalBarcodeCount: 2,
          totalQty: 45,
          createdAt: '2026-11-30T09:00:00Z',
          updatedAt: '2026-11-30T10:00:00Z',
        },
        items: [],
        childContainers: [],
        expandedBarcodes: [
          makeBarcode({
            id: '701',
            code: 'L-20261130-000011',
            qty: 20,
            containerCode: 'C-20261130-00001',
            flowStatus: 'in_stock',
          }),
          makeBarcode({
            id: '702',
            code: 'L-20261130-000012',
            qty: 25,
            containerCode: 'C-20261130-00002',
            flowStatus: 'in_stock',
          }),
        ],
        logs: [],
      },
      expandedBarcodes: [
        makeBarcode({
          id: '701',
          code: 'L-20261130-000011',
          qty: 20,
          containerCode: 'C-20261130-00001',
          flowStatus: 'in_stock',
        }),
        makeBarcode({
          id: '702',
          code: 'L-20261130-000012',
          qty: 25,
          containerCode: 'C-20261130-00002',
          flowStatus: 'in_stock',
        }),
      ],
    };

    apiMocks.scanResolve.mockResolvedValue(scanResult);

    renderWithProviders(
      <ScanResolveDialog open onOpenChange={vi.fn()} />,
    );

    const input = screen.getByLabelText('扫码输入');
    await user.type(input, 'C-20261130-00001');
    await user.click(screen.getByRole('button', { name: '解析' }));

    await waitFor(() => {
      expect(apiMocks.scanResolve).toHaveBeenCalledWith('C-20261130-00001');
    });

    expect(await screen.findByText('标准木托盘 (托盘)')).toBeInTheDocument();
    expect(
      screen.getByText('递归展开全部内容物（共 2 条）'),
    ).toBeInTheDocument();
    expect(screen.getByText('L-20261130-000011')).toBeInTheDocument();
    expect(screen.getByText('L-20261130-000012')).toBeInTheDocument();
  });

  it('supports batch drill-down on BarcodeRecordsPage and surfaces 422 validation error on ContainerPackDialog', async () => {
    const user = userEvent.setup();
    apiMocks.listWarehouses.mockResolvedValue([]);
    apiMocks.listLocations.mockResolvedValue([]);
    apiMocks.batches.mockResolvedValue({
      items: [
        {
          id: '9001',
          batchNo: 'BG-20261130-0001',
          materialId: '1',
          materialCode: 'MAT-LOT-01',
          materialName: '不锈钢螺丝',
          kind: 'lot',
          lotNo: 'LOT-20261130-0001',
          totalQty: 100,
          perPackQty: 50,
          packCount: 2,
          uomId: '10',
          uomName: '个',
          generatedBy: '1',
          generatedByName: '管理员',
          generatedAt: '2026-11-30T10:00:00Z',
          printedCount: 1,
          traceId: 'trace-batch-1',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    apiMocks.page.mockResolvedValue({
      items: [
        makeBarcode({
          id: '101',
          code: 'L-20261130-000001',
          generateBatchId: '9001',
          flowStatus: 'in_stock',
        }),
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    renderWithProviders(<BarcodeRecordsPage />);

    expect(await screen.findByText('BG-20261130-0001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '下钻明细' }));

    await waitFor(() => {
      expect(apiMocks.page).toHaveBeenCalledWith(
        expect.objectContaining({ batchId: '9001' }),
      );
    });
    expect(await screen.findByText('L-20261130-000001')).toBeInTheDocument();

    apiMocks.containerPack.mockRejectedValueOnce(
      new Error('容器不允许混装不同物料'),
    );
    renderWithProviders(
      <ContainerPackDialog
        open
        onOpenChange={vi.fn()}
        container={{
          id: '501',
          barcodeId: '601',
          code: 'C-20261130-00001',
          containerTypeId: '30',
          status: 'in_use',
          directItemCount: 1,
          totalBarcodeCount: 1,
          totalQty: 10,
          createdAt: '2026-11-30T09:00:00Z',
          updatedAt: '2026-11-30T09:00:00Z',
        }}
        onSuccess={vi.fn()}
      />,
    );

    const packTextarea = screen.getByLabelText(/条码 \/ 子容器编码/);
    await user.type(packTextarea, 'L-20261130-000099');
    await user.click(screen.getByRole('button', { name: '确认装箱' }));

    expect(await screen.findByTestId('pack-error-alert')).toHaveTextContent(
      '容器不允许混装不同物料',
    );
  });
});
