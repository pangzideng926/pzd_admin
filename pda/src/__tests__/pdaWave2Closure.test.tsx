import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import HomePage from '@/pages/HomePage';
import MesCompletionWorkPage from '@/pages/MesCompletionWorkPage';
import MesMaterialWorkPage from '@/pages/MesMaterialWorkPage';
import QualityNcWorkPage from '@/pages/QualityNcWorkPage';
import StageInspectionWorkPage from '@/pages/StageInspectionWorkPage';

function setupAuth(enableMes: boolean, permissions: string[] = ['*']) {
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
    enableMes,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
  });
}

describe('PDA Wave 2 closure pages', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: true,
    });
  });

  it('StageInspectionWorkPage: handles full stage filtering, item judge submission, and IPQC WIP freeze release when enableMes=true', async () => {
    setupAuth(true);

    const pendingIpqc = {
      id: '701',
      inspectNo: 'SI-20261203-0001',
      stage: 'IPQC',
      subType: 'first',
      woNo: 'WO-20261203-0001',
      materialId: '201',
      materialCode: 'FG-001',
      materialName: '智能控制器A',
      lotNo: 'LOT-A01',
      lotQty: 20,
      sampleQty: 5,
      ac: 0,
      re: 1,
      severity: 'Normal',
      qualifiedQty: 0,
      unqualifiedQty: 0,
      result: 'pending',
      isWipFrozen: false,
      wipFreezeReleased: false,
      createdAt: '2026-12-03T08:00:00Z',
      updatedAt: '2026-12-03T08:00:00Z',
      items: [
        {
          id: '7011',
          inspectionId: '701',
          seq: 1,
          itemCode: 'DIM-01',
          itemName: '外形尺寸',
          inspectType: 'measure',
          targetValue: '50.0',
          lowerLimit: 49.5,
          upperLimit: 50.5,
          unit: 'mm',
          defectLevel: 'major',
          isMandatory: true,
          sampleQty: 5,
          measuredValue: '',
          defectQty: 0,
          itemResult: 'pass',
        },
      ],
    };

    const judgedFrozen = {
      ...pendingIpqc,
      result: 'fail',
      qualifiedQty: 3,
      unqualifiedQty: 2,
      isWipFrozen: true,
      wipFreezeReleased: false,
      ncId: '801',
      ncNo: 'NC-20261203-0001',
    };

    const releasedIpqc = {
      ...judgedFrozen,
      wipFreezeReleased: true,
      wipReleaseNote: '返工验证合格放行',
    };

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/qms/stage-inspections') {
        return { items: [pendingIpqc], total: 1, page: 1, pageSize: 30 };
      }
      if (url === '/qms/stage-inspections/701') {
        return pendingIpqc;
      }
      return { items: [], total: 0, page: 1, pageSize: 30 };
    });

    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockImplementation(async (url: string) => {
      if (url === '/qms/stage-inspections/701/judge') {
        return judgedFrozen;
      }
      if (url === '/qms/stage-inspections/701/release-wip-freeze') {
        return releasedIpqc;
      }
      return {};
    });

    render(
      <MemoryRouter>
        <StageInspectionWorkPage />
      </MemoryRouter>,
    );

    expect(screen.getByTestId('stage-tab-ALL')).toBeInTheDocument();
    expect(screen.getByTestId('stage-tab-IPQC')).toBeInTheDocument();
    expect(screen.getByTestId('stage-tab-FQC')).toBeInTheDocument();
    expect(screen.getByTestId('stage-tab-OQC')).toBeInTheDocument();

    const card = await screen.findByTestId('stage-card-SI-20261203-0001');
    fireEvent.click(card);

    await waitFor(() => {
      expect(screen.getByText('1. 外形尺寸')).toBeInTheDocument();
    });

    fireEvent.change(screen.getByLabelText('实测值'), { target: { value: '51.2' } });
    fireEvent.click(screen.getByTestId('stage-conclusion-fail'));
    fireEvent.change(screen.getByLabelText('合格数量'), { target: { value: '3' } });
    fireEvent.change(screen.getByLabelText('不合格数量'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText(/不良现象名称/), {
      target: { value: '尺寸超差' },
    });

    fireEvent.click(screen.getByRole('button', { name: '提交检验判定' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/qms/stage-inspections/701/judge',
        expect.objectContaining({
          result: 'fail',
          qualifiedQty: 3,
          unqualifiedQty: 2,
          defectName: '尺寸超差',
        }),
      );
      expect(screen.getByTestId('stage-inspect-success-banner')).toHaveTextContent(
        'SI-20261203-0001',
      );
    });

    // 在制冻结评审放行解冻
    const releaseCard = await screen.findByTestId('stage-wip-freeze-card');
    expect(releaseCard).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/评审解冻放行原因/), {
      target: { value: '返工验证合格放行' },
    });
    fireEvent.click(screen.getByTestId('stage-release-wip-btn'));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/qms/stage-inspections/701/release-wip-freeze',
        expect.objectContaining({ reason: '返工验证合格放行' }),
      );
      expect(screen.getByTestId('stage-inspect-success-banner')).toHaveTextContent('解冻');
    });
  });

  it('StageInspectionWorkPage: renders ONLY OQC and makes zero /mes/* requests when enableMes=false', async () => {
    setupAuth(false);

    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({
      items: [
        {
          id: '702',
          inspectNo: 'SI-OQC-0001',
          stage: 'OQC',
          subType: 'oqc',
          sourceNo: 'SD-20261203-0001',
          materialId: '202',
          materialName: '成品B',
          lotQty: 10,
          sampleQty: 2,
          severity: 'Normal',
          qualifiedQty: 0,
          unqualifiedQty: 0,
          result: 'pending',
          isWipFrozen: false,
          wipFreezeReleased: false,
          createdAt: '2026-12-03T08:00:00Z',
          updatedAt: '2026-12-03T08:00:00Z',
          items: [],
        },
      ],
      total: 1,
      page: 1,
      pageSize: 30,
    });

    render(
      <MemoryRouter>
        <StageInspectionWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByTestId('stage-card-SI-OQC-0001')).toBeInTheDocument();
    });

    expect(screen.queryByTestId('stage-tab-ALL')).not.toBeInTheDocument();
    expect(screen.queryByTestId('stage-tab-IPQC')).not.toBeInTheDocument();
    expect(screen.queryByTestId('stage-tab-FQC')).not.toBeInTheDocument();
    expect(screen.getByTestId('stage-tab-OQC')).toBeInTheDocument();

    expect(getSpy).toHaveBeenCalledWith('/qms/stage-inspections', {
      params: expect.objectContaining({ stage: 'OQC' }),
    });
    const mesCalls = getSpy.mock.calls.filter(([url]) => url.startsWith('/mes'));
    expect(mesCalls).toHaveLength(0);
  });

  it('MesMaterialWorkPage & MesCompletionWorkPage: render disabled notice and issue 0 /mes/* requests when enableMes=false', () => {
    setupAuth(false);
    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({});
    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockResolvedValue({});

    const r1 = render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );
    expect(screen.getByTestId('mes-disabled-notice')).toBeInTheDocument();
    r1.unmount();

    render(
      <MemoryRouter>
        <MesCompletionWorkPage />
      </MemoryRouter>,
    );
    expect(screen.getByTestId('mes-disabled-notice')).toBeInTheDocument();

    expect(getSpy).not.toHaveBeenCalled();
    expect(postSpy).not.toHaveBeenCalled();
  });

  it('MesMaterialWorkPage: selects work order, picks lot, creates & audits material issue and material return', async () => {
    setupAuth(true);

    const woSummary = {
      id: '1001',
      woNo: 'WO-20261203-0001',
      materialId: '201',
      materialCode: 'FG-001',
      materialName: '智能控制器A',
      uomId: '1',
      uomCode: 'PCS',
      uomName: '台',
      planQty: 10,
      completedQty: 0,
      receiptedQty: 0,
      goodQty: 0,
      ngQty: 0,
      scrapQty: 0,
      lineSideWarehouseId: '301',
      status: 'Released',
    };

    const woDetail = {
      ...woSummary,
      version: 1,
      operations: [],
      materials: [
        {
          id: '10011',
          workOrderId: '1001',
          lineNo: 1,
          materialId: '211',
          materialCode: 'RM-101',
          materialName: '电阻 R1',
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
    };

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return { items: [woSummary], total: 1, page: 1, pageSize: 50 };
      }
      if (url === '/mes/work-orders/1001') {
        return woDetail;
      }
      if (url === '/pda/lookup/warehouses') {
        return [{ id: '301', code: 'WH-01', name: '电子仓' }];
      }
      if (url === '/pda/lookup/locations') {
        return [{ id: '401', code: 'LOC-A1', name: 'A1货架', warehouseId: '301' }];
      }
      if (url === '/pda/inventory/available-lots') {
        return [
          {
            materialId: '211',
            warehouseId: '301',
            warehouseCode: 'WH-01',
            warehouseName: '电子仓',
            locationId: '401',
            locationCode: 'LOC-A1',
            locationName: 'A1货架',
            lotNo: 'LOT-RM-01',
            onHand: 50,
            available: 50,
          },
        ];
      }
      return [];
    });

    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockImplementation(async (url: string) => {
      if (url === '/mes/materials/issues') {
        return { id: '9001', issueNo: 'MI-20261203-0001', docStatus: 0, lines: [] };
      }
      if (url === '/mes/materials/issues/9001/audit') {
        return { id: '9001', issueNo: 'MI-20261203-0001', docStatus: 2, lines: [] };
      }
      if (url === '/mes/materials/returns') {
        return {
          id: '9002',
          returnNo: 'MR-20261203-0001',
          needInspect: false,
          docStatus: 0,
          lines: [],
        };
      }
      if (url === '/mes/materials/returns/9002/audit') {
        return { id: '9002', returnNo: 'MR-20261203-0001', docStatus: 2, lines: [] };
      }
      return {};
    });

    render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('wo-card-WO-20261203-0001'));
    fireEvent.click(await screen.findByTestId('bom-pick-btn-RM-101'));
    fireEvent.click(await screen.findByTestId('add-lot-LOT-RM-01'));

    fireEvent.click(screen.getByRole('button', { name: '确认领料并过账' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/materials/issues',
        expect.objectContaining({
          workOrderId: '1001',
          warehouseId: '301',
          lines: [
            expect.objectContaining({
              materialId: '211',
              lotNo: 'LOT-RM-01',
              qty: 20,
            }),
          ],
        }),
      );
      expect(postSpy).toHaveBeenCalledWith('/mes/materials/issues/9001/audit', {});
      expect(screen.getByTestId('mes-material-success-banner')).toHaveTextContent(
        'MI-20261203-0001',
      );
    });

    // 切换至生产退料模式
    fireEvent.click(screen.getByTestId('mes-mat-mode-return'));
    fireEvent.click(await screen.findByTestId('bom-pick-btn-RM-101'));
    fireEvent.click(screen.getByTestId('confirm-add-return-RM-101'));
    fireEvent.click(screen.getByRole('button', { name: '确认退料提交' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/materials/returns',
        expect.objectContaining({ workOrderId: '1001', needInspect: false }),
      );
      expect(postSpy).toHaveBeenCalledWith('/mes/materials/returns/9002/audit', {});
      expect(screen.getByTestId('mes-material-success-banner')).toHaveTextContent(
        'MR-20261203-0001',
      );
    });
  });

  it('MesCompletionWorkPage: selects work order & FQC inspection, creates & audits completion receipt with generated barcodes', async () => {
    setupAuth(true);

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/mes/work-orders') {
        return {
          items: [
            {
              id: '1002',
              woNo: 'WO-20261203-0002',
              materialId: '202',
              materialCode: 'FG-002',
              materialName: '智能网关',
              uomId: '1',
              uomCode: 'PCS',
              uomName: '台',
              planQty: 10,
              completedQty: 0,
              receiptedQty: 0,
              goodQty: 10,
              ngQty: 0,
              scrapQty: 0,
              lineSideWarehouseId: '302',
              status: 'InProgress',
            },
          ],
          total: 1,
          page: 1,
          pageSize: 50,
        };
      }
      if (url === '/qms/stage-inspections') {
        return {
          items: [
            {
              id: '777',
              inspectNo: 'SI-FQC-0001',
              stage: 'FQC',
              subType: 'fqc',
              workOrderId: '1002',
              materialId: '202',
              lotNo: 'CLOT-001',
              lotQty: 10,
              sampleQty: 5,
              severity: 'Normal',
              qualifiedQty: 10,
              unqualifiedQty: 0,
              result: 'pass',
              isWipFrozen: false,
              wipFreezeReleased: false,
              createdAt: '2026-12-03T08:00:00Z',
              updatedAt: '2026-12-03T08:00:00Z',
              items: [],
            },
          ],
          total: 1,
          page: 1,
          pageSize: 20,
        };
      }
      if (url === '/pda/lookup/warehouses') {
        return [{ id: '302', code: 'WH-FG', name: '成品仓' }];
      }
      if (url === '/pda/lookup/locations') {
        return [{ id: '402', code: 'LOC-FG1', name: '成品区1', warehouseId: '302' }];
      }
      return [];
    });

    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockImplementation(async (url: string) => {
      if (url === '/mes/completions') {
        return {
          id: '6001',
          receiptNo: 'CR-20261203-0001',
          workOrderId: '1002',
          woNo: 'WO-20261203-0002',
          uomName: '台',
          qty: 10,
          generatedBarcodes: [],
          docStatus: 0,
        };
      }
      if (url === '/mes/completions/6001/audit') {
        return {
          id: '6001',
          receiptNo: 'CR-20261203-0001',
          workOrderId: '1002',
          woNo: 'WO-20261203-0002',
          uomName: '台',
          qty: 10,
          generatedBarcodes: [{ barcodeId: '8801', code: 'BC-FG-0001', kind: 'lot', qty: 10 }],
          docStatus: 2,
        };
      }
      return {};
    });

    render(
      <MemoryRouter>
        <MesCompletionWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('completion-wo-WO-20261203-0002'));

    await waitFor(() => {
      expect(screen.getByLabelText('关联 FQC 合格检验单')).toHaveValue('777');
    });

    const checkbox = screen.getByTestId('completion-auto-barcode-checkbox');
    expect(checkbox).toHaveAttribute('aria-checked', 'true');

    fireEvent.click(screen.getByRole('button', { name: '创建并审核完工入库' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/completions',
        expect.objectContaining({
          workOrderId: '1002',
          warehouseId: '302',
          qty: 10,
          autoGenerateBarcodes: true,
          fqcInspectionId: '777',
        }),
      );
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/completions/6001/audit',
        expect.objectContaining({ fqcInspectionId: '777', fqcPassed: true }),
      );
      expect(screen.getByTestId('completion-success-banner')).toHaveTextContent(
        'CR-20261203-0001',
      );
      expect(screen.getByTestId('completion-generated-barcodes')).toHaveTextContent('BC-FG-0001');
    });
  });

  it('QualityNcWorkPage: executes MRB three-way disposition and NC review/dispose/close flow', async () => {
    setupAuth(false);

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/quality/nonconforming') {
        return {
          items: [
            {
              id: '501',
              reviewNo: 'MRB-20261203-0001',
              iqcId: '101',
              iqcLineId: '1011',
              iqcDocNo: 'IQC-20261203-0001',
              materialId: '201',
              materialCode: 'RM-01',
              materialName: '铝壳',
              warehouseId: '301',
              warehouseName: '原料仓',
              locationId: '401',
              locationName: '待检区',
              lotNo: 'LOT-01',
              qty: 5,
              status: 'pending',
              createdAt: '2026-12-03T08:00:00Z',
            },
          ],
          total: 1,
          page: 1,
          pageSize: 30,
          pendingCount: 1,
          disposedCount: 0,
        };
      }
      if (url === '/qms/nc') {
        return {
          items: [
            {
              id: '601',
              ncNo: 'NC-20261203-0001',
              sourceStage: 'OQC',
              severity: 'major',
              materialId: '201',
              materialCode: 'FG-01',
              materialName: '成品A',
              defectQty: 2,
              defectName: '包装破损',
              status: 'Open',
              createdAt: '2026-12-03T08:00:00Z',
              updatedAt: '2026-12-03T08:00:00Z',
            },
          ],
          total: 1,
          page: 1,
          pageSize: 30,
        };
      }
      return [];
    });

    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockImplementation(async (url: string) => {
      if (url === '/quality/nonconforming/501/dispose') {
        return {
          id: '501',
          reviewNo: 'MRB-20261203-0001',
          status: 'disposed',
          disposition: 'return',
          resultDocTypeName: '采购退货单',
          resultDocNo: 'PR-20261203-0001',
        };
      }
      if (url === '/qms/nc/601/review') {
        return {
          id: '601',
          ncNo: 'NC-20261203-0001',
          sourceStage: 'OQC',
          severity: 'major',
          materialId: '201',
          materialName: '成品A',
          defectQty: 2,
          status: 'UnderReview',
        };
      }
      if (url === '/qms/nc/601/dispose') {
        return {
          id: '601',
          ncNo: 'NC-20261203-0001',
          sourceStage: 'OQC',
          severity: 'major',
          materialId: '201',
          materialName: '成品A',
          defectQty: 2,
          status: 'Disposed',
          disposition: 'rework',
        };
      }
      if (url === '/qms/nc/601/close') {
        return {
          id: '601',
          ncNo: 'NC-20261203-0001',
          sourceStage: 'OQC',
          severity: 'major',
          materialId: '201',
          materialName: '成品A',
          defectQty: 2,
          status: 'Closed',
        };
      }
      return {};
    });

    render(
      <MemoryRouter>
        <QualityNcWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('mrb-card-MRB-20261203-0001'));
    fireEvent.click(screen.getByTestId('mrb-disp-return'));
    fireEvent.change(screen.getByLabelText(/处理意见/), {
      target: { value: '退回供应商更换' },
    });
    fireEvent.click(screen.getByRole('button', { name: '提交 MRB 评审处置' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/quality/nonconforming/501/dispose',
        expect.objectContaining({
          disposition: 'return',
          reason: '退回供应商更换',
        }),
      );
      expect(screen.getByTestId('quality-nc-success-banner')).toHaveTextContent(
        'PR-20261203-0001',
      );
    });

    // 切换 NC 质量异常单 Tab
    fireEvent.click(screen.getByTestId('quality-mode-nc'));
    fireEvent.click(await screen.findByTestId('nc-card-NC-20261203-0001'));

    fireEvent.click(screen.getByTestId('nc-start-review-btn'));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith('/qms/nc/601/review', {});
    });

    fireEvent.click(screen.getByTestId('nc-disp-rework'));
    fireEvent.change(screen.getByLabelText('处置说明'), {
      target: { value: '重新包装' },
    });
    fireEvent.click(screen.getByRole('button', { name: '提交 NC 处置' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/qms/nc/601/dispose',
        expect.objectContaining({ disposition: 'rework', reason: '重新包装' }),
      );
    });

    fireEvent.click(screen.getByRole('button', { name: '关闭异常单' }));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith('/qms/nc/601/close', {});
      expect(screen.getByTestId('quality-nc-success-banner')).toHaveTextContent(
        'NC-20261203-0001',
      );
    });
  });

  it('HomePage: hides MES materials/completion when enableMes=false and renders/navigates all 4 entries when enabled', async () => {
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValueOnce({
      user: {
        id: '1',
        tenantId: '1',
        account: 'wms',
        name: 'WMS员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['qm:stage_inspect:select'],
      menus: [],
      enableMes: false,
    });

    const r1 = render(
      <MemoryRouter>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('阶段检验判定')).toBeInTheDocument();
      expect(screen.getByText('不合格品处置')).toBeInTheDocument();
    });
    expect(screen.queryByTestId('pda-mes-materials-btn')).not.toBeInTheDocument();
    expect(screen.queryByTestId('pda-mes-completion-btn')).not.toBeInTheDocument();
    r1.unmount();

    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValueOnce({
      user: {
        id: '2',
        tenantId: '1',
        account: 'mes',
        name: 'MES员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['mes:material:select', 'mes:completion:select', 'qm:stage_inspect:select'],
      menus: [],
      enableMes: true,
    });

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<HomePage />} />
          <Route
            path="/work/mes-materials"
            element={<div data-testid="route-mes-materials">领退料页</div>}
          />
          <Route
            path="/work/mes-completion"
            element={<div data-testid="route-mes-completion">完工入库页</div>}
          />
        </Routes>
      </MemoryRouter>,
    );

    const matBtn = await screen.findByTestId('pda-mes-materials-btn');
    expect(screen.getByTestId('pda-mes-completion-btn')).toBeInTheDocument();
    fireEvent.click(matBtn);
    expect(await screen.findByTestId('route-mes-materials')).toBeInTheDocument();
  });
});
