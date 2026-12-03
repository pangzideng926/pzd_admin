import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import HomePage from '@/pages/HomePage';
import PickingWorkPage from '@/pages/PickingWorkPage';
import type { PickListDetailDto } from '@/core/pdaTypes';

function setAdminAuth() {
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    user: {
      id: '1',
      tenantId: '1',
      account: 'admin',
      name: '管理员',
      status: 1,
      isSuperAdmin: true,
      isTenantAdmin: true,
    },
    permissions: ['*'],
    tenantCode: 'default',
    meLoaded: true,
  });
}

function makePickDetail(overrides?: Partial<PickListDetailDto>): PickListDetailDto {
  return {
    id: '1001',
    pickNo: 'PK-20261203-0001',
    warehouseId: '10',
    warehouseCode: 'WH-01',
    warehouseName: '成品主仓',
    sourcePage: 'sal_order',
    sourceId: '501',
    sourceNo: 'SO-20261203-0001',
    status: 'Released',
    totalPlanQty: 10,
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
        planQty: 10,
        pickedQty: 0,
        shortQty: 0,
        remainingQty: 10,
        reservationOwnedByPick: false,
        status: 'Pending',
        pickedBarcodes: [],
      },
    ],
    shortages: [],
    packRecords: [],
    ...overrides,
  };
}

describe('PDA PickingWorkPage', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    setAdminAuth();
  });

  it('HomePage renders 拣货打包 tile for permitted user', async () => {
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '1',
        tenantId: '1',
        account: 'op',
        name: '操作员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['wms:pick:select'],
      menus: [],
      todoCounts: { wms_pick_list: 2 },
    });

    render(
      <MemoryRouter>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('拣货打包')).toBeInTheDocument();
    });
    expect(screen.getByTestId('todo-badge-picking')).toHaveTextContent('2');
  });

  it('guides location scan -> barcode scan -> pick confirm and blocks wrong location & over-pick', async () => {
    const initial = makePickDetail();
    const afterPick = makePickDetail({
      status: 'Picked',
      totalPickedQty: 10,
      lines: [
        {
          ...initial.lines[0],
          pickedQty: 10,
          remainingQty: 0,
          status: 'Picked',
        },
      ],
    });
    const afterPack = makePickDetail({
      status: 'Packed',
      totalPickedQty: 10,
      lines: afterPick.lines,
      packRecords: [
        {
          id: '9001',
          pickListId: '1001',
          packageNo: 'PKG-20261203-0001',
          carrier: '顺丰',
          trackingNo: 'SF123456',
          boxCount: 1,
          packedItems: [],
          packedBy: '1',
          packedAt: '2026-12-03T10:10:00Z',
        },
      ],
    });

    vi.spyOn(pdaApi, 'getPickingTodos').mockResolvedValue([initial]);
    vi.spyOn(pdaApi, 'getPickingDetail').mockResolvedValue(initial);
    vi.spyOn(pdaApi, 'checkScan')
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'B-99-99',
        kind: 'location',
        location: {
          id: '999',
          code: 'B-99-99',
          name: '错库位',
          warehouseId: '10',
          isDefault: false,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'A-01-01',
        kind: 'location',
        location: {
          id: '101',
          code: 'A-01-01',
          name: 'A区01',
          warehouseId: '10',
          isDefault: false,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      })
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'BC-LOT-01',
        kind: 'lot',
        barcode: {
          id: '801',
          code: 'BC-LOT-01',
          kind: 'lot',
          materialId: '301',
          materialCode: 'MAT-A',
          materialName: '成品A',
          lotNo: 'LOT-01',
          qty: 10,
          flowStatus: 'in_stock',
          validStatus: 'normal',
          qualityStatus: 'qualified',
          locationId: '101',
          printCount: 1,
          isHeld: false,
        },
        expandedBarcodes: [],
      });

    const pickLineSpy = vi.spyOn(pdaApi, 'pickLine').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k1',
      data: afterPick,
    });
    const packSpy = vi.spyOn(pdaApi, 'packPickList').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k2',
      data: afterPack,
    });

    render(
      <MemoryRouter>
        <PickingWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('PK-20261203-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('PK-20261203-0001'));

    await waitFor(() => {
      expect(screen.getByTestId('active-pick-line-card')).toBeInTheDocument();
    });

    const scanInput = screen.getByPlaceholderText(/第 1 步：请扫描库位 A-01-01/);
    // 1. 扫错库位触发全屏错误告警
    fireEvent.change(scanInput, { target: { value: 'B-99-99' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent('库位不匹配');
    });
    fireEvent.click(screen.getByRole('button', { name: /继续|关闭|知道了/ }));

    // 2. 扫正确库位 A-01-01
    fireEvent.change(scanInput, { target: { value: 'A-01-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText('1. 库位校验：已确认')).toBeInTheDocument();
    });

    // 3. 扫条码 BC-LOT-01
    fireEvent.change(scanInput, { target: { value: 'BC-LOT-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText('2. 物料/条码：BC-LOT-01')).toBeInTheDocument();
    });

    // 4. 输入超拣数量 15 触发拦截
    const qtyInput = screen.getByLabelText('拣货数量');
    fireEvent.change(qtyInput, { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: '确认拣货' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent('超拣拦截');
    });
    expect(pickLineSpy).not.toHaveBeenCalled();

    // 5. 输入正常数量 10 确认拣货
    fireEvent.change(qtyInput, { target: { value: '10' } });
    fireEvent.click(screen.getByRole('button', { name: '确认拣货' }));

    await waitFor(() => {
      expect(pickLineSpy).toHaveBeenCalledTimes(1);
    });

    // 6. 切换至复核打包，复核勾选件数并提交
    fireEvent.click(screen.getByRole('button', { name: '去复核打包' }));
    await waitFor(() => {
      expect(screen.getByLabelText('承运商')).toBeInTheDocument();
    });

    const verifyCheckbox = screen.getByRole('checkbox');
    fireEvent.click(verifyCheckbox);
    fireEvent.change(screen.getByLabelText('承运商'), { target: { value: '顺丰' } });
    fireEvent.change(screen.getByLabelText('运单号'), { target: { value: 'SF123456' } });
    fireEvent.click(screen.getByRole('button', { name: '提交复核打包' }));

    await waitFor(() => {
      expect(packSpy).toHaveBeenCalledTimes(1);
      expect(screen.getAllByText(/PKG-20261203-0001/).length).toBeGreaterThanOrEqual(1);
    });
  });

  it('reports shortage with reason into wms_pick_shortage', async () => {
    const initial = makePickDetail();
    const afterShortage = makePickDetail({
      status: 'Picked',
      totalShortQty: 4,
      lines: [
        {
          ...initial.lines[0],
          shortQty: 4,
          remainingQty: 6,
        },
      ],
    });

    vi.spyOn(pdaApi, 'getPickingTodos').mockResolvedValue([initial]);
    vi.spyOn(pdaApi, 'getPickingDetail').mockResolvedValue(initial);
    const shortageSpy = vi.spyOn(pdaApi, 'reportPickShortage').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k-short',
      data: afterShortage,
    });

    render(
      <MemoryRouter>
        <PickingWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('PK-20261203-0001')).toBeInTheDocument();
    });
    fireEvent.click(screen.getByText('PK-20261203-0001'));

    await waitFor(() => {
      expect(screen.getByRole('button', { name: '缺货上报' })).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '缺货上报' }));
    fireEvent.change(screen.getByLabelText('缺货数量'), { target: { value: '4' } });
    fireEvent.change(screen.getByLabelText('缺货原因'), { target: { value: '货位无货' } });
    fireEvent.click(screen.getByRole('button', { name: '提交缺货记录' }));

    await waitFor(() => {
      expect(shortageSpy).toHaveBeenCalledWith(
        '1001',
        expect.objectContaining({
          lineId: '2001',
          shortQty: 4,
          reason: '货位无货',
          createTask: true,
        }),
        expect.any(String),
      );
    });
  });
});
