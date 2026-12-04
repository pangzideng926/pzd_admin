import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import MesCompletionWorkPage from '@/pages/MesCompletionWorkPage';
import MesMaterialWorkPage from '@/pages/MesMaterialWorkPage';

function setupAuth(permissions: string[] = ['*']) {
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    user: {
      id: '10',
      tenantId: '1',
      account: 'pda_op',
      name: '现场作业员',
      status: 1,
      isSuperAdmin: false,
      isTenantAdmin: false,
    },
    permissions,
    enableMes: true,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
  });
}

function makeWorkOrderSummary(overrides: Record<string, unknown> = {}) {
  return {
    id: '1001',
    woNo: 'WO-20261204-0001',
    materialId: '201',
    materialCode: 'FG-001',
    materialName: '智能控制器A',
    uomId: '1',
    uomCode: 'PCS',
    uomName: '台',
    planQty: 10,
    completedQty: 0,
    receiptedQty: 0,
    goodQty: 10,
    ngQty: 0,
    scrapQty: 0,
    lineSideWarehouseId: '301',
    lineSideWarehouseCode: 'WH-LS',
    lineSideWarehouseName: '线边仓',
    status: 'InProgress',
    ...overrides,
  };
}

function makeWorkOrderDetail(overrides: Record<string, unknown> = {}) {
  return {
    ...makeWorkOrderSummary(overrides),
    version: 1,
    operations: [],
    materials: [
      {
        id: '10011',
        workOrderId: '1001',
        lineNo: 1,
        materialId: '211',
        materialCode: 'RM-LOT-01',
        materialName: '核心芯片',
        controlType: 'lot',
        uomId: '2',
        uomCode: 'PCS',
        uomName: '颗',
        unitQty: 1,
        scrapRate: 0,
        requiredQty: 10,
        issuedQty: 0,
        returnedQty: 0,
        backflushQty: 0,
        stillRequiredQty: 10,
        issueMode: 'pick',
      },
      {
        id: '10012',
        workOrderId: '1001',
        lineNo: 2,
        materialId: '212',
        materialCode: 'RM-ITEM-01',
        materialName: '标准螺丝',
        controlType: 'item',
        uomId: '2',
        uomCode: 'PCS',
        uomName: '颗',
        unitQty: 2,
        scrapRate: 0,
        requiredQty: 20,
        issuedQty: 0,
        returnedQty: 0,
        backflushQty: 0,
        stillRequiredQty: 20,
        issueMode: 'pick',
      },
    ],
    ...overrides,
  };
}

describe('PDA retest 7 MES fixes (#134, #135, #139, #140, #142)', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    setupAuth();
  });

  it('#134: scanning pure material code of lot/unit material opens lot picker instead of adding empty lot line, while item material adds directly', async () => {
    const woSummary = makeWorkOrderSummary();
    const woDetail = makeWorkOrderDetail();

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return { items: [woSummary], total: 1, page: 1, pageSize: 50 };
      }
      if (url === '/mes/work-orders/1001') {
        return woDetail;
      }
      if (url === '/pda/lookup/warehouses') {
        return [
          { id: '301', code: 'WH-LS', name: '线边仓', type: 'lineside' },
          { id: '302', code: 'WH-RM', name: '原料主仓', type: 'normal' },
        ];
      }
      if (url === '/pda/lookup/locations') {
        return [{ id: '402', code: 'LOC-RM1', name: '原料区1', warehouseId: '302' }];
      }
      if (url === '/pda/inventory/available-lots') {
        return [
          {
            materialId: '211',
            warehouseId: '302',
            warehouseCode: 'WH-RM',
            warehouseName: '原料主仓',
            locationId: '402',
            locationCode: 'LOC-RM1',
            locationName: '原料区1',
            lotNo: 'LOT-CHIP-001',
            onHand: 50,
            available: 50,
          },
        ];
      }
      return [];
    });

    vi.spyOn(pdaApi, 'resolveScanGet').mockImplementation(async (value: string) => {
      if (value === 'RM-LOT-01') {
        return {
          valid: true,
          matched: true,
          rawValue: 'RM-LOT-01',
          kind: 'material',
          expandedBarcodes: [],
          material: {
            id: '211',
            code: 'RM-LOT-01',
            name: '核心芯片',
            controlType: 'lot',
            inspectMode: 'none',
            stockUomId: '2',
            status: 1,
          },
        };
      }
      return {
        valid: true,
        matched: true,
        rawValue: 'RM-ITEM-01',
        kind: 'material',
        expandedBarcodes: [],
        material: {
          id: '212',
          code: 'RM-ITEM-01',
          name: '标准螺丝',
          controlType: 'item',
          inspectMode: 'none',
          stockUomId: '2',
          status: 1,
        },
      };
    });

    render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('wo-card-WO-20261204-0001'));
    await screen.findByText(/BOM 用料明细/);

    const scanInput = screen.getByLabelText('扫码定位工单 / 物料条码 / 库位');
    fireEvent.change(scanInput, { target: { value: 'RM-LOT-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('add-lot-LOT-CHIP-001')).toBeInTheDocument();
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
        '物料「核心芯片」为批次管控，请在下方选择在库批次或扫描批次条码',
      );
    });
    expect(screen.getByText('待提交领料清单（0 条）')).toBeInTheDocument();

    // 无批号管控 (item) 允许扫纯物料码直接加入
    fireEvent.change(scanInput, { target: { value: 'RM-ITEM-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText('待提交领料清单（1 条）')).toBeInTheDocument();
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent('已加入物料 标准螺丝');
    });
  });

  it('#140 + #135 + #142 (MesMaterialWorkPage): selects non-lineside raw warehouse by default, uses single atomic create-and-audit, preserves lines and shows business guidance on failure', async () => {
    const woSummary = makeWorkOrderSummary({ lineSideWarehouseId: '301' });
    const woDetail = makeWorkOrderDetail({ lineSideWarehouseId: '301' });

    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return { items: [woSummary], total: 1, page: 1, pageSize: 50 };
      }
      if (url === '/mes/work-orders/1001') {
        return woDetail;
      }
      if (url === '/pda/lookup/warehouses') {
        return [
          { id: '301', code: 'WH-LS', name: '线边仓', type: 'lineside' },
          { id: '302', code: 'WH-FG', name: '成品仓', type: 'normal' },
          { id: '303', code: 'WH-RM', name: '原料主仓', type: 'normal' },
        ];
      }
      if (url === '/pda/lookup/locations') {
        return [];
      }
      if (url === '/pda/inventory/available-lots') {
        return [
          {
            materialId: '211',
            warehouseId: '303',
            warehouseCode: 'WH-RM',
            warehouseName: '原料主仓',
            locationId: '403',
            locationCode: 'LOC-RM3',
            locationName: '原料区3',
            lotNo: 'LOT-RAW-01',
            onHand: 100,
            available: 100,
          },
        ];
      }
      return [];
    });

    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockRejectedValueOnce(new Error('原料主仓库存不足'))
      .mockResolvedValueOnce({
        id: '9010',
        issueNo: 'MI-20261204-0010',
        docStatus: 2,
        lines: [],
      })
      .mockResolvedValueOnce({
        id: '9011',
        returnNo: 'MR-20261204-0011',
        needInspect: true,
        docStatus: 2,
        lines: [],
      });

    render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('wo-card-WO-20261204-0001'));

    await waitFor(() => {
      expect(screen.getByLabelText('默认发料仓库')).toHaveValue('303');
    });

    fireEvent.click(await screen.findByTestId('bom-pick-btn-RM-LOT-01'));
    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/pda/inventory/available-lots', {
        params: expect.objectContaining({ materialId: '211', warehouseId: '303' }),
      });
    });

    fireEvent.click(await screen.findByTestId('add-lot-LOT-RAW-01'));
    expect(screen.getByText('待提交领料清单（1 条）')).toBeInTheDocument();

    // 首次原子提审失败：只调用 create-and-audit 一次，保留待提交明细，不显示扫码建议文案
    fireEvent.click(screen.getByRole('button', { name: '确认领料并过账' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledTimes(1);
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/materials/issues/create-and-audit',
        expect.objectContaining({ workOrderId: '1001', warehouseId: '303' }),
      );
      const overlay = screen.getByTestId('pda-scan-error-overlay');
      expect(overlay).toHaveTextContent('提交失败告警');
      expect(overlay).not.toHaveTextContent('扫码失败告警');
      expect(overlay).toHaveTextContent('原料主仓库存不足');
      expect(overlay).toHaveTextContent('请根据错误原因核对库存余量、FQC 检验单或工单状态后重试。');
      expect(overlay).not.toHaveTextContent('请核对所扫条码');
      expect(screen.getByTestId('pda-scan-feedback')).not.toHaveTextContent('继续扫码');
    });
    expect(screen.getByText('待提交领料清单（1 条）')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: '我知道了' }));

    // 重试提交成功
    fireEvent.click(screen.getByRole('button', { name: '确认领料并过账' }));
    await waitFor(() => {
      expect(screen.getByTestId('mes-material-success-banner')).toHaveTextContent(
        'MI-20261204-0010',
      );
    });
    expect(postSpy).toHaveBeenCalledTimes(2);
    expect(postSpy).not.toHaveBeenCalledWith('/mes/materials/issues', expect.anything());

    // 切换到退料模式：默认退回仓仍选原料主仓 303，并单次调用 create-and-audit 透传 autoPassInspect
    fireEvent.click(screen.getByTestId('mes-mat-mode-return'));
    await waitFor(() => {
      expect(screen.getByLabelText('退入仓库')).toHaveValue('303');
    });

    fireEvent.click(await screen.findByTestId('bom-pick-btn-RM-LOT-01'));
    fireEvent.click(screen.getByTestId('confirm-add-return-RM-LOT-01'));
    fireEvent.click(screen.getByRole('checkbox', { name: /退料需质量检验/ }));
    fireEvent.click(screen.getByRole('button', { name: '确认退料提交' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/materials/returns/create-and-audit',
        expect.objectContaining({
          workOrderId: '1001',
          warehouseId: '303',
          needInspect: true,
          autoPassInspect: true,
        }),
      );
      expect(screen.getByTestId('mes-material-success-banner')).toHaveTextContent(
        'MR-20261204-0011',
      );
    });
  });

  it('#139 + #140 + #135 + #142 (MesCompletionWorkPage): auto-fills FQC lotNo, picks materialDefaultWarehouseId or non-lineside finished warehouse, uses atomic create-and-audit, and shows non-scan guidance', async () => {
    const woWithDefault = makeWorkOrderSummary({
      id: '1002',
      woNo: 'WO-20261204-0002',
      lineSideWarehouseId: '301',
      materialDefaultWarehouseId: '304',
      materialDefaultLocationId: '404',
    });
    const woWithoutDefault = makeWorkOrderSummary({
      id: '1003',
      woNo: 'WO-20261204-0003',
      lineSideWarehouseId: '301',
      materialDefaultWarehouseId: null,
      materialDefaultLocationId: null,
    });

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string, config?: unknown) => {
      if (url === '/mes/work-orders') {
        return {
          items: [woWithDefault, woWithoutDefault],
          total: 2,
          page: 1,
          pageSize: 50,
        };
      }
      if (url === '/qms/stage-inspections') {
        const params = (config as { params?: { workOrderId?: string } } | undefined)?.params;
        if (params?.workOrderId === '1002') {
          return {
            items: [
              {
                id: '801',
                inspectNo: 'SI-FQC-01',
                stage: 'FQC',
                subType: 'fqc',
                workOrderId: '1002',
                materialId: '201',
                lotNo: 'FQC-LOT-A',
                lotQty: 10,
                sampleQty: 5,
                severity: 'Normal',
                qualifiedQty: 6,
                unqualifiedQty: 0,
                result: 'pass',
                isWipFrozen: false,
                wipFreezeReleased: false,
                createdAt: '2026-12-04T08:00:00Z',
                updatedAt: '2026-12-04T08:00:00Z',
                items: [],
              },
              {
                id: '802',
                inspectNo: 'SI-FQC-02',
                stage: 'FQC',
                subType: 'fqc',
                workOrderId: '1002',
                materialId: '201',
                lotNo: 'FQC-LOT-B',
                lotQty: 10,
                sampleQty: 5,
                severity: 'Normal',
                qualifiedQty: 4,
                unqualifiedQty: 0,
                result: 'pass',
                isWipFrozen: false,
                wipFreezeReleased: false,
                createdAt: '2026-12-04T08:30:00Z',
                updatedAt: '2026-12-04T08:30:00Z',
                items: [],
              },
            ],
            total: 2,
            page: 1,
            pageSize: 20,
          };
        }
        return { items: [], total: 0, page: 1, pageSize: 20 };
      }
      if (url === '/pda/lookup/warehouses') {
        return [
          { id: '301', code: 'WH-LS', name: '线边仓', type: 'lineside' },
          { id: '304', code: 'WH-FG', name: '成品主仓', type: 'normal' },
        ];
      }
      if (url === '/pda/lookup/locations') {
        const params = (config as { params?: { warehouseId?: string } } | undefined)?.params;
        if (params?.warehouseId === '304') {
          return [{ id: '404', code: 'LOC-FG1', name: '成品区1', warehouseId: '304' }];
        }
        return [];
      }
      return [];
    });

    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockRejectedValueOnce(new Error('FQC 检验合格量不足'))
      .mockResolvedValueOnce({
        id: '6010',
        receiptNo: 'CR-20261204-0010',
        workOrderId: '1002',
        woNo: 'WO-20261204-0002',
        uomName: '台',
        qty: 10,
        generatedBarcodes: [],
        docStatus: 2,
      });

    render(
      <MemoryRouter>
        <MesCompletionWorkPage />
      </MemoryRouter>,
    );

    // 1. 工单无 materialDefaultWarehouseId 时，也不得默认选线边仓 301，应选非线边成品仓 304
    fireEvent.click(await screen.findByTestId('completion-wo-WO-20261204-0003'));
    await waitFor(() => {
      expect(screen.getByLabelText('成品入库仓库')).toHaveValue('304');
    });

    // 2. 切换至带 materialDefaultWarehouseId / materialDefaultLocationId 及 2 张 FQC 的工单
    fireEvent.click(screen.getByTestId('completion-wo-WO-20261204-0002'));
    await waitFor(() => {
      expect(screen.getByLabelText('成品入库仓库')).toHaveValue('304');
      expect(screen.getByLabelText('成品入库库位')).toHaveValue('404');
      expect(screen.getByLabelText('关联 FQC 合格检验单')).toHaveValue('801');
      expect(screen.getByLabelText('成品批号（留空自动生成）')).toHaveValue('FQC-LOT-A');
    });

    // 3. 切换 FQC 下拉框时同步更新成品批号
    const fqcSelect = screen.getByLabelText('关联 FQC 合格检验单');
    expect(fqcSelect).toHaveTextContent('SI-FQC-02 · 批号 FQC-LOT-B · 合格 4');
    fireEvent.change(fqcSelect, { target: { value: '802' } });
    expect(screen.getByLabelText('成品批号（留空自动生成）')).toHaveValue('FQC-LOT-B');

    // 4. 表单校验报错（超产未填原因）应显示表单业务指引，不显示扫码建议
    fireEvent.change(screen.getByLabelText('完工入库数量'), { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: '创建并审核完工入库' }));

    await waitFor(() => {
      const overlay = screen.getByTestId('pda-scan-error-overlay');
      expect(overlay).toHaveTextContent('校验失败提示');
      expect(overlay).not.toHaveTextContent('扫码失败告警');
      expect(overlay).toHaveTextContent('超出可正常入库上限，必须填写超产原因');
      expect(overlay).toHaveTextContent('请补全表单必填项后重新提交。');
      expect(overlay).not.toHaveTextContent('请核对所扫条码');
      expect(screen.getByTestId('pda-scan-feedback')).not.toHaveTextContent('继续扫码');
    });
    expect(postSpy).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: '我知道了，返回修改' }));

    // 5. 填回正常数量，首次原子提审失败保留输入且只调 create-and-audit
    fireEvent.change(screen.getByLabelText('完工入库数量'), { target: { value: '10' } });
    fireEvent.click(screen.getByRole('button', { name: '创建并审核完工入库' }));

    await waitFor(() => {
      const overlay = screen.getByTestId('pda-scan-error-overlay');
      expect(overlay).toHaveTextContent('提交失败告警');
      expect(overlay).not.toHaveTextContent('扫码失败告警');
      expect(overlay).toHaveTextContent('FQC 检验合格量不足');
      expect(overlay).toHaveTextContent('请根据错误原因核对库存余量、FQC 检验单或工单状态后重试。');
      expect(overlay).not.toHaveTextContent('请核对所扫条码');
      expect(screen.getByTestId('pda-scan-feedback')).not.toHaveTextContent('继续扫码');
    });
    expect(screen.getByLabelText('成品批号（留空自动生成）')).toHaveValue('FQC-LOT-B');
    expect(screen.getByLabelText('完工入库数量')).toHaveValue(10);

    fireEvent.click(screen.getByRole('button', { name: '我知道了' }));

    // 6. 再次提审成功，走 /mes/completions/create-and-audit
    fireEvent.click(screen.getByRole('button', { name: '创建并审核完工入库' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/completions/create-and-audit',
        expect.objectContaining({
          workOrderId: '1002',
          warehouseId: '304',
          locationId: '404',
          lotNo: 'FQC-LOT-B',
          fqcInspectionId: '802',
          fqcPassed: true,
        }),
      );
      expect(screen.getByTestId('completion-success-banner')).toHaveTextContent(
        'CR-20261204-0010',
      );
    });
    expect(postSpy).not.toHaveBeenCalledWith('/mes/completions', expect.anything());
  });

  it('#134 (unit controlType) & #142 (qty <= 0 form validation): blocks direct empty-lot append for unit material and shows non-scan guidance on qty <= 0', async () => {
    const woSummary = makeWorkOrderSummary({ id: '1004', woNo: 'WO-20261204-0004' });
    const woDetail = makeWorkOrderDetail({
      id: '1004',
      woNo: 'WO-20261204-0004',
      materials: [
        {
          id: '10041',
          workOrderId: '1004',
          lineNo: 1,
          materialId: '213',
          materialCode: 'RM-UNIT-01',
          materialName: '序列化模块',
          controlType: 'unit',
          uomId: '2',
          uomCode: 'PCS',
          uomName: '件',
          unitQty: 1,
          scrapRate: 0,
          requiredQty: 1,
          issuedQty: 0,
          returnedQty: 0,
          backflushQty: 0,
          stillRequiredQty: 1,
          issueMode: 'pick',
        },
      ],
    });

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return { items: [woSummary], total: 1, page: 1, pageSize: 50 };
      }
      if (url === '/mes/work-orders/1004') {
        return woDetail;
      }
      if (url === '/pda/lookup/warehouses') {
        return [{ id: '303', code: 'WH-RM', name: '原料主仓', type: 'normal' }];
      }
      if (url === '/pda/inventory/available-lots') {
        return [];
      }
      return [];
    });

    vi.spyOn(pdaApi, 'resolveScanGet').mockResolvedValueOnce({
      valid: true,
      matched: true,
      rawValue: 'RM-UNIT-01',
      kind: 'material',
      expandedBarcodes: [],
      material: {
        id: '213',
        code: 'RM-UNIT-01',
        name: '序列化模块',
        controlType: 'unit',
        inspectMode: 'none',
        stockUomId: '2',
        status: 1,
      },
    });

    const { unmount } = render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('wo-card-WO-20261204-0004'));
    await screen.findByText(/BOM 用料明细/);

    const scanInput = screen.getByLabelText('扫码定位工单 / 物料条码 / 库位');
    fireEvent.change(scanInput, { target: { value: 'RM-UNIT-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-feedback')).toHaveTextContent(
        '物料「序列化模块」为单品管控，请在下方选择在库批次或扫描批次条码',
      );
    });
    expect(screen.getByText('待提交领料清单（0 条）')).toBeInTheDocument();
    unmount();

    // MesCompletionWorkPage qty <= 0 validation shows non-scan guidance
    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return { items: [woSummary], total: 1, page: 1, pageSize: 50 };
      }
      if (url === '/qms/stage-inspections') {
        return { items: [], total: 0, page: 1, pageSize: 20 };
      }
      if (url === '/pda/lookup/warehouses') {
        return [{ id: '304', code: 'WH-FG', name: '成品主仓', type: 'normal' }];
      }
      return [];
    });

    render(
      <MemoryRouter>
        <MesCompletionWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('completion-wo-WO-20261204-0004'));
    await waitFor(() => {
      expect(screen.getByLabelText('成品入库仓库')).toHaveValue('304');
    });

    fireEvent.change(screen.getByLabelText('完工入库数量'), { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: '创建并审核完工入库' }));

    await waitFor(() => {
      const overlay = screen.getByTestId('pda-scan-error-overlay');
      expect(overlay).toHaveTextContent('校验失败提示');
      expect(overlay).not.toHaveTextContent('扫码失败告警');
      expect(overlay).toHaveTextContent('完工入库数量必须大于 0');
      expect(overlay).toHaveTextContent('请补全表单必填项后重新提交。');
      expect(screen.getByTestId('pda-scan-feedback')).not.toHaveTextContent('继续扫码');
    });
  });
});
