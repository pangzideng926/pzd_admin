import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import HomePage from '@/pages/HomePage';
import PutawayReplenishWorkPage from '@/pages/PutawayReplenishWorkPage';
import type { ReplenishTaskDto } from '@/core/pdaTypes';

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

function makeReplenishTask(overrides?: Partial<ReplenishTaskDto>): ReplenishTaskDto {
  return {
    id: '3001',
    taskNo: 'RP-20261203-0001',
    ruleId: '501',
    warehouseId: '10',
    warehouseCode: 'WH-01',
    warehouseName: '一号主仓',
    materialId: '201',
    materialCode: 'MAT-A',
    materialName: '核心物料A',
    fromLocationId: '102',
    fromLocationCode: 'BULK-01',
    fromLocationName: '存储位01',
    toLocationId: '101',
    toLocationCode: 'PICK-01',
    toLocationName: '拣货位01',
    lotNo: 'LOT-01',
    planQty: 30,
    actualQty: 0,
    status: 'Open',
    createdAt: '2026-12-03T10:00:00Z',
    ...overrides,
  };
}

describe('PDA PutawayReplenishWorkPage', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    setAdminAuth();
  });

  it('HomePage renders 上架与补货 tile for permitted user', async () => {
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
      permissions: ['wms:putaway:select'],
      menus: [],
      todoCounts: { wms_replenish_task: 3 },
    });

    render(
      <MemoryRouter>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('上架与补货')).toBeInTheDocument();
    });
    expect(screen.getByTestId('todo-badge-putaway-replenish')).toHaveTextContent('3');
  });

  it('recommends putaway location and logs override reason when operator scans different location', async () => {
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '10', code: 'WH-01', name: '一号主仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '101', code: 'A-01-01', name: 'A区01', warehouseId: '10' },
      { id: '102', code: 'A-01-02', name: 'A区02', warehouseId: '10' },
    ]);
    vi.spyOn(pdaApi, 'lookupMaterials').mockResolvedValue([
      { id: '201', code: 'MAT-A', name: '核心物料A' },
    ]);

    const recommendSpy = vi.spyOn(pdaApi, 'recommendPutaway').mockResolvedValue({
      warehouseId: '10',
      warehouseCode: 'WH-01',
      warehouseName: '一号主仓',
      materialId: '201',
      materialCode: 'MAT-A',
      materialName: '核心物料A',
      lotNo: 'LOT-01',
      qty: 10,
      matchedRuleId: '701',
      matchedRuleCode: 'PA-A01',
      matchedRuleName: 'A区优先规则',
      matchType: 'rule',
      recommendedLocationId: '101',
      recommendedLocationCode: 'A-01-01',
      recommendedLocationName: 'A区01',
      candidates: [
        {
          locationId: '101',
          locationCode: 'A-01-01',
          locationName: 'A区01',
          currentQty: 0,
          isEmpty: true,
        },
        {
          locationId: '102',
          locationCode: 'A-01-02',
          locationName: 'A区02',
          currentQty: 0,
          isEmpty: true,
        },
      ],
    });

    vi.spyOn(pdaApi, 'checkScan').mockResolvedValueOnce({
      valid: true,
      matched: true,
      rawValue: 'A-01-02',
      kind: 'location',
      location: {
        id: '102',
        code: 'A-01-02',
        name: 'A区02',
        warehouseId: '10',
        isDefault: false,
        isFrozen: false,
        status: 1,
      },
      expandedBarcodes: [],
    });

    const confirmSpy = vi.spyOn(pdaApi, 'confirmPutaway').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k-put-1',
      data: {
        postingId: null,
        log: {
          id: '901',
          warehouseId: '10',
          warehouseName: '一号主仓',
          materialId: '201',
          materialCode: 'MAT-A',
          materialName: '核心物料A',
          lotNo: 'LOT-01',
          qty: 10,
          matchedRuleId: '701',
          matchedRuleCode: 'PA-A01',
          recommendedLocationId: '101',
          recommendedLocationCode: 'A-01-01',
          actualLocationId: '102',
          actualLocationCode: 'A-01-02',
          actualLocationName: 'A区02',
          isOverridden: true,
          overrideReason: 'A-01-01通道维修',
          operatorId: '1',
          occurredAt: '2026-12-03T10:05:00Z',
        },
      },
    });

    render(
      <MemoryRouter>
        <PutawayReplenishWorkPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByLabelText('上架仓库')).toBeInTheDocument();
    });

    fireEvent.change(screen.getByLabelText('上架仓库'), { target: { value: '10' } });
    fireEvent.change(screen.getByLabelText('上架物料'), { target: { value: '201' } });
    fireEvent.change(screen.getByLabelText('上架数量'), { target: { value: '10' } });
    fireEvent.click(screen.getByRole('button', { name: /获取推荐库位/ }));

    await waitFor(() => {
      expect(recommendSpy).toHaveBeenCalledTimes(1);
      expect(screen.getByTestId('putaway-recommend-card')).toHaveTextContent('A-01-01');
    });

    // 扫描不同库位覆盖推荐
    const scanInput = screen.getByPlaceholderText(/扫描物料条码/);
    fireEvent.change(scanInput, { target: { value: 'A-01-02' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('putaway-override-box')).toBeInTheDocument();
    });

    fireEvent.change(screen.getByLabelText('覆盖原因'), {
      target: { value: 'A-01-01通道维修' },
    });
    fireEvent.click(screen.getByRole('button', { name: '确认上架并留痕' }));

    await waitFor(() => {
      expect(confirmSpy).toHaveBeenCalledWith(
        expect.objectContaining({
          warehouseId: '10',
          materialId: '201',
          recommendedLocationId: '101',
          actualLocationId: '102',
          overrideReason: 'A-01-01通道维修',
        }),
        expect.any(String),
      );
    });
  });

  it('guides replenishment scan flow and blocks mismatched location with error overlay', async () => {
    const task = makeReplenishTask();
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupMaterials').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getReplenishmentTodos').mockResolvedValue([task]);

    vi.spyOn(pdaApi, 'checkScan')
      .mockResolvedValueOnce({
        valid: true,
        matched: true,
        rawValue: 'WRONG-LOC',
        kind: 'location',
        location: {
          id: '999',
          code: 'WRONG-LOC',
          name: '错误库位',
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
        rawValue: 'BULK-01',
        kind: 'location',
        location: {
          id: '102',
          code: 'BULK-01',
          name: '存储位01',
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
        rawValue: 'PICK-01',
        kind: 'location',
        location: {
          id: '101',
          code: 'PICK-01',
          name: '拣货位01',
          warehouseId: '10',
          isDefault: false,
          isFrozen: false,
          status: 1,
        },
        expandedBarcodes: [],
      });

    const execSpy = vi.spyOn(pdaApi, 'executeReplenishmentTask').mockResolvedValue({
      duplicated: false,
      idempotencyKey: 'k-rep-1',
      data: { ...task, status: 'Completed', actualQty: 30 },
    });

    render(
      <MemoryRouter>
        <PutawayReplenishWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByRole('button', { name: '补货移库任务' }));

    await waitFor(() => {
      expect(screen.getByText('RP-20261203-0001')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByText('RP-20261203-0001'));
    await waitFor(() => {
      expect(screen.getByTestId('active-replenish-task-card')).toBeInTheDocument();
    });

    const scanInput = screen.getByPlaceholderText(/第 1 步：扫描源存储位 BULK-01/);
    fireEvent.change(scanInput, { target: { value: 'WRONG-LOC' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-scan-error-overlay')).toHaveTextContent('源存储位不匹配');
    });
    fireEvent.click(screen.getByRole('button', { name: /继续|关闭|知道了/ }));

    fireEvent.change(scanInput, { target: { value: 'BULK-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText(/源存储位 BULK-01：已扫描确认/)).toBeInTheDocument();
    });

    fireEvent.change(scanInput, { target: { value: 'PICK-01' } });
    fireEvent.click(screen.getByRole('button', { name: '扫码' }));

    await waitFor(() => {
      expect(screen.getByText(/目标拣货位 PICK-01：已扫描确认/)).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: '确认补货移库过账' }));

    await waitFor(() => {
      expect(execSpy).toHaveBeenCalledWith(
        '3001',
        expect.objectContaining({
          fromLocationId: '102',
          toLocationId: '101',
          qty: 30,
        }),
        expect.any(String),
      );
    });
  });
});
