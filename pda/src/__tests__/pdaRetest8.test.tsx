import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiClientError } from '@shared/api/client';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi, pdaHttpClient } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import MesMaterialWorkPage from '@/pages/MesMaterialWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';

function setupAuth(online = true) {
  Object.defineProperty(window.navigator, 'onLine', {
    configurable: true,
    value: online,
  });
  usePdaAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    activeTenantId: '1',
    tenantCode: 'default',
    meLoaded: true,
    isOnline: online,
    permissions: ['*'],
    enableMes: true,
    params: {},
    user: {
      id: '10',
      tenantId: '1',
      account: 'pda_op',
      name: '现场作业员',
      status: 1,
      isSuperAdmin: true,
      isTenantAdmin: true,
    },
  });
}

function ScannerOverlayHarness() {
  const scanner = usePdaScanner({ onScan: vi.fn() });
  return (
    <div>
      <button
        type="button"
        onClick={() =>
          scanner.setErrorFeedback('请选择补码物料', {
            category: 'validation',
            showOverlay: true,
          })
        }
      >
        触发校验失败
      </button>
      <button
        type="button"
        onClick={() =>
          scanner.setErrorFeedback('物料「MAT-01 螺母」可用不足，当前可发 2', {
            category: 'submit',
            showOverlay: true,
          })
        }
      >
        触发提交失败
      </button>
      <button
        type="button"
        onClick={() =>
          scanner.setErrorFeedback('未识别条码 BAD-001', {
            errorCode: 'unknown',
            rawValue: 'BAD-001',
            showOverlay: true,
          })
        }
      >
        触发扫码失败
      </button>
      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        inputRef={scanner.inputRef}
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />
    </div>
  );
}

describe('Retest 20261203-8 PDA fixes (#142, #144, #145)', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    usePdaOfflineQueueStore.getState().clearAll();
    Object.defineProperty(window.navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    vi.restoreAllMocks();
  });

  it('#142 error overlay distinguishes validation and submit alerts from scan alerts', () => {
    setupAuth(true);
    render(<ScannerOverlayHarness />);

    // 1. 表单校验弹窗：显示「校验失败提示」与「我知道了，返回修改」，不含扫码告警文案
    fireEvent.click(screen.getByRole('button', { name: '触发校验失败' }));
    let overlay = screen.getByTestId('pda-scan-error-overlay');
    expect(overlay).toHaveTextContent('校验失败提示');
    expect(overlay).not.toHaveTextContent('扫码失败告警');
    expect(overlay).not.toHaveTextContent('继续扫码');
    fireEvent.click(screen.getByRole('button', { name: '我知道了，返回修改' }));
    expect(screen.queryByTestId('pda-scan-error-overlay')).not.toBeInTheDocument();

    // 2. 提交失败弹窗：显示「提交失败告警」与「我知道了」，不含扫码告警文案
    fireEvent.click(screen.getByRole('button', { name: '触发提交失败' }));
    overlay = screen.getByTestId('pda-scan-error-overlay');
    expect(overlay).toHaveTextContent('提交失败告警');
    expect(overlay).not.toHaveTextContent('扫码失败告警');
    expect(overlay).not.toHaveTextContent('继续扫码');
    fireEvent.click(screen.getByRole('button', { name: '我知道了' }));
    expect(screen.queryByTestId('pda-scan-error-overlay')).not.toBeInTheDocument();

    // 3. 真正扫码错误：保持「扫码失败告警」与「我知道了，继续扫码」
    fireEvent.click(screen.getByRole('button', { name: '触发扫码失败' }));
    overlay = screen.getByTestId('pda-scan-error-overlay');
    expect(overlay).toHaveTextContent('扫码失败告警');
    fireEvent.click(screen.getByRole('button', { name: '我知道了，继续扫码' }));
    expect(screen.queryByTestId('pda-scan-error-overlay')).not.toBeInTheDocument();
  });

  it('#144 MesMaterialWorkPage displays unbatched in-stock balance (143) for item material and falls back across warehouses', async () => {
    setupAuth(true);
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '303', code: 'WH-RM', name: '原料主仓', type: 'normal' },
      { id: '305', code: 'WH-ALT', name: '辅料备仓', type: 'normal' },
    ]);

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url.split('?')[0] === '/mes/work-orders') {
        return {
          items: [
            {
              id: '2001',
              woNo: 'WO-R8-2001',
              materialId: '501',
              materialCode: 'FG-R8',
              materialName: '测试整机',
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
              status: 'InProgress',
            },
          ],
          total: 1,
          page: 1,
          pageSize: 50,
        };
      }
      if (url === '/mes/work-orders/2001') {
        return {
          id: '2001',
          woNo: 'WO-R8-2001',
          materialId: '501',
          materialCode: 'FG-R8',
          materialName: '测试整机',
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
          status: 'InProgress',
          version: 1,
          operations: [],
          materials: [
            {
              id: '20011',
              workOrderId: '2001',
              lineNo: 1,
              materialId: '601',
              materialCode: 'ITEM-601',
              materialName: '普通铜螺母',
              controlType: 'item',
              uomId: '2',
              uomCode: 'PCS',
              uomName: '个',
              unitQty: 5,
              scrapRate: 0,
              requiredQty: 50,
              issuedQty: 0,
              returnedQty: 0,
              backflushQty: 0,
              stillRequiredQty: 50,
              issueMode: 'pick',
            },
          ],
        };
      }
      return {};
    });

    // 默认原料主仓 303 无库存，自动兜底查询全仓并返回在库 143（lotNo=""）
    const lotsSpy = vi
      .spyOn(pdaApi, 'getAvailableLots')
      .mockResolvedValueOnce([])
      .mockResolvedValueOnce([
        {
          materialId: '601',
          materialCode: 'ITEM-601',
          materialName: '普通铜螺母',
          warehouseId: '305',
          warehouseCode: 'WH-ALT',
          warehouseName: '辅料备仓',
          locationId: '405',
          locationCode: 'B-01',
          locationName: 'B区01',
          lotNo: '',
          onHand: 143,
          available: 143,
        },
      ]);

    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockResolvedValue({ id: '9001', issueNo: 'MI-R8-0001' });

    render(
      <MemoryRouter>
        <MesMaterialWorkPage />
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByTestId('wo-card-WO-R8-2001'));
    const pickBtn = await screen.findByTestId('bom-pick-btn-ITEM-601');
    fireEvent.click(pickBtn);

    await waitFor(() => {
      expect(lotsSpy).toHaveBeenNthCalledWith(1, '601', '303');
      expect(lotsSpy).toHaveBeenNthCalledWith(2, '601', undefined);
      expect(screen.getByText('无批次库存（普通物料）')).toBeInTheDocument();
      expect(screen.getByText('可用 143')).toBeInTheDocument();
      expect(
        screen.getByText('当前所选仓库暂无可用库存，已自动展示其他仓库可用库存'),
      ).toBeInTheDocument();
    });

    fireEvent.click(screen.getByTestId('add-lot-none'));
    expect(screen.getByText('待提交领料清单（1 条）')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: '确认领料并过账' }));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/mes/materials/issues/create-and-audit',
        expect.objectContaining({
          lines: [
            expect.objectContaining({
              materialId: '601',
              warehouseId: '305',
              locationId: '405',
              qty: 50,
            }),
          ],
        }),
      );
      expect(screen.getByTestId('mes-material-success-banner')).toHaveTextContent('MI-R8-0001');
    });
  });

  it('#145 offline queue shows material tags, allows editing failed tasks with new idempotency key, and displays synced docNo in drawer & shell banner', async () => {
    setupAuth(false);

    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([
      { id: '1', code: 'WH01', name: '成品仓' },
    ]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([
      { id: '11', code: 'F-01', name: 'F区01', warehouseId: '1' },
    ]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: '901',
        docNo: 'SO-R8-0001',
        docType: 'sal_order',
        docStatus: 2,
        progress: 0,
        warehouseId: '1',
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '901',
      docNo: 'SO-R8-0001',
      docType: 'sal_order',
      docStatus: 2,
      progress: 0,
      warehouseId: '1',
      lines: [
        {
          id: '9011',
          headerId: '901',
          sort: 1,
          version: 1,
          progress: 0,
          materialId: '301',
          materialCode: 'MAT-FG-301',
          materialName: '高速电机',
          controlType: 'lot',
          qty: 10,
          executedQty: 0,
          remainingQty: 10,
        },
      ],
      barcodes: [],
    });
    vi.spyOn(pdaApi, 'getAvailableLots').mockResolvedValue([
      {
        materialId: '301',
        materialCode: 'MAT-FG-301',
        materialName: '高速电机',
        warehouseId: '1',
        warehouseCode: 'WH01',
        warehouseName: '成品仓',
        locationId: '11',
        locationCode: 'F-01',
        locationName: 'F区01',
        lotNo: 'LOT-OLD',
        onHand: 10,
        available: 8,
      },
    ]);

    render(
      <MemoryRouter initialEntries={['/work/sales']}>
        <SalesWorkPage />
      </MemoryRouter>,
    );

    // 1. 选择销售订单并从选批加入 8 件后暂存离线队列
    fireEvent.click(await screen.findByText('SO-R8-0001'));
    await waitFor(() => {
      expect(screen.getByText(/当前单据：SO-R8-0001/)).toBeInTheDocument();
    });
    fireEvent.click(screen.getByRole('button', { name: '选批出库' }));
    const lotOption = await screen.findByText(/LOT-OLD/);
    fireEvent.click(lotOption);
    fireEvent.change(screen.getByLabelText('选批出库数量'), { target: { value: '8' } });
    fireEvent.click(screen.getByRole('button', { name: '确认加入批号明细' }));
    fireEvent.click(screen.getByRole('button', { name: '离线暂存' }));

    const queueItemsBefore = usePdaOfflineQueueStore.getState().items;
    expect(queueItemsBefore).toHaveLength(1);
    const queuedItem = queueItemsBefore[0];
    const oldKey = queuedItem.idempotencyKey;
    expect(queuedItem.lineMeta?.[0]).toMatchObject({
      materialCode: 'MAT-FG-301',
      materialName: '高速电机',
      lotNo: 'LOT-OLD',
      qty: 8,
    });

    // 2. 打开抽屉并模拟联网同步失败（报错带物料名称）
    fireEvent.click(screen.getByTestId('pda-offline-queue-btn'));
    const drawer = await screen.findByTestId('pda-offline-queue-drawer');
    expect(drawer).toHaveTextContent('MAT-FG-301 高速电机');

    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockRejectedValueOnce(
        new ApiClientError('物料「MAT-FG-301 高速电机」可用不足，当前可发 5', 422, 422),
      )
      .mockResolvedValueOnce({
        document: { docNo: 'SD-20261204-8888' },
      });

    await act(async () => {
      Object.defineProperty(window.navigator, 'onLine', {
        configurable: true,
        value: true,
      });
      window.dispatchEvent(new Event('online'));
    });
    expect(postSpy).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: '确认提交' }));

    await waitFor(() => {
      expect(screen.getByTestId('pda-offline-queue-drawer')).toHaveTextContent(
        '物料「MAT-FG-301 高速电机」可用不足，当前可发 5',
      );
      expect(screen.getByTestId('pda-offline-queue-drawer')).toHaveTextContent('涉及物料：MAT-FG-301 高速电机');
    });

    // 3. 点击「修改」，将数量改为 5、批号改为 LOT-NEW，点击「保存并重试」
    fireEvent.click(screen.getByTestId(`offline-queue-edit-${queuedItem.id}`));
    const editor = await screen.findByTestId(`offline-queue-editor-${queuedItem.id}`);
    expect(editor).toHaveTextContent('MAT-FG-301 · 高速电机');

    fireEvent.change(screen.getByLabelText('数量'), { target: { value: '5' } });
    fireEvent.change(screen.getByLabelText('批号（可选）'), { target: { value: 'LOT-NEW' } });
    fireEvent.click(screen.getByRole('button', { name: '保存并重试' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledTimes(2);
      expect(usePdaOfflineQueueStore.getState().items).toHaveLength(0);
    });

    // 验证第二次请求携带新 Idempotency-Key 与修改后 body
    const retryCall = postSpy.mock.calls[1];
    expect(retryCall[1]).toMatchObject({
      lines: [expect.objectContaining({ materialId: '301', qty: 5, lotNo: 'LOT-NEW' })],
    });
    const retryHeaders = (retryCall[2] as { headers?: Record<string, string> })?.headers;
    expect(retryHeaders?.['Idempotency-Key']).toBeTruthy();
    expect(retryHeaders?.['Idempotency-Key']).not.toBe(oldKey);

    // 验证抽屉内汇总与全局横幅均明确显示同步生成单号 SD-20261204-8888
    expect(screen.getByTestId('pda-offline-sync-docnos')).toHaveTextContent('SD-20261204-8888');
    expect(screen.getByTestId('pda-offline-sync-banner')).toHaveTextContent('SD-20261204-8888');
  });

  it('#145 syncAll batch summary and PdaShell banner show all synced docNos', async () => {
    setupAuth(true);
    usePdaOfflineQueueStore.getState().enqueue({
      actionLabel: '采购收货 (PO-1)',
      summary: 'PO-1 · 1 条明细',
      method: 'POST',
      endpoint: '/pda/documents/pur_receipt/submit',
      body: { lines: [{ materialId: '1', qty: 3 }] },
      lineMeta: [{ materialCode: 'RM-1', materialName: '钢板', qty: 3 }],
    });
    usePdaOfflineQueueStore.getState().enqueue({
      actionLabel: '销售发货 (SO-2)',
      summary: 'SO-2 · 1 条明细',
      method: 'POST',
      endpoint: '/pda/documents/sal_delivery/submit',
      body: { lines: [{ materialId: '2', qty: 4 }] },
      lineMeta: [{ materialCode: 'FG-2', materialName: '整机', qty: 4 }],
    });

    vi.spyOn(pdaHttpClient, 'post')
      .mockResolvedValueOnce({ docNo: 'PR-BATCH-01' })
      .mockResolvedValueOnce({ data: { document: { docNo: 'SD-BATCH-02' } } });

    render(
      <MemoryRouter>
        <PdaShell title="离线同步横幅测试">
          <div>content</div>
        </PdaShell>
      </MemoryRouter>,
    );

    const result = await act(() => usePdaOfflineQueueStore.getState().syncAll());
    expect(result).toEqual({ succeeded: 2, failed: 0 });

    const banner = await screen.findByTestId('pda-offline-sync-banner');
    expect(banner).toHaveTextContent('PR-BATCH-01');
    expect(banner).toHaveTextContent('SD-BATCH-02');
  });
});
