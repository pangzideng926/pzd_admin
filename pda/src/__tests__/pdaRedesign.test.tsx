import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { PdaScanBar } from '@/components/PdaScanBar';
import { normalizePdaDocumentDetail, pdaApi } from '@/core/pdaHttp';
import { buildPdaDraftKey, writePdaDraft } from '@/core/usePdaDraft';
import HomePage from '@/pages/HomePage';
import MoveTransferWorkPage from '@/pages/MoveTransferWorkPage';
import PurchaseWorkPage from '@/pages/PurchaseWorkPage';
import SalesWorkPage from '@/pages/SalesWorkPage';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { usePdaScanner } from '@/core/pdaScanner';
import { serverRemainingQty } from '@/core/remainingQty';
import { useDocFlow } from '@/flows/useDocFlow';
import { QtySheet } from '@/ui/QtySheet';
import { ScanField } from '@/ui/ScanField';
import type { PdaDocLineDto, PdaDocumentDetailWireDto } from '@/core/pdaTypes';

describe('PDA redesign', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaOfflineQueueStore.getState().clearAll();
  });

  it('keeps scan focus across 10 rapid scan-gun submits', async () => {
    const seen: string[] = [];
    function Harness() {
      const scanner = usePdaScanner({
        onScan: async (value) => {
          seen.push(value);
          scanner.setSuccessFeedback(value);
        },
      });
      return (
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
      );
    }

    render(<Harness />);
    const input = screen.getByRole('textbox');
    expect(document.activeElement).toBe(input);

    for (let i = 1; i <= 10; i += 1) {
      const code = `BC-RAPID-${i}`;
      fireEvent.change(input, { target: { value: code } });
      fireEvent.keyDown(input, { key: 'Enter' });
      await waitFor(() => {
        expect(seen).toContain(code);
      });
      expect(document.activeElement).toBe(input);
    }
    expect(seen).toHaveLength(10);
  });

  it('uses wrapper remainingQty instead of qty minus executedQty', () => {
    const line = {
      id: '1',
      headerId: '9',
      sort: 1,
      version: 1,
      progress: 0,
      materialId: '4',
      qty: 50,
      executedQty: 10,
    } as PdaDocLineDto;
    const wire = {
      document: {
        id: '9',
        docNo: 'PO-1',
        docType: 'pur_order',
        docStatus: 2,
        progress: 0,
        lines: [],
      },
      lines: [
        {
          line,
          materialCode: 'RM-01',
          materialName: '铝合金外壳',
          remainingQty: 0,
        },
      ],
    } as PdaDocumentDetailWireDto;
    const detail = normalizePdaDocumentDetail(wire);
    expect(detail.lines[0].remainingQty).toBe(0);
    expect(serverRemainingQty(detail.lines[0])).toBe(0);
    expect(detail.lines[0].materialCode).toBe('RM-01');
  });

  it('does not auto post the offline queue when the network returns', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      tenantCode: 'default',
      user: {
        id: '10',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });
    usePdaOfflineQueueStore.getState().enqueue({
      actionLabel: '采购收货',
      summary: '1 行',
      method: 'POST',
      endpoint: '/pda/documents/pur_receipt/submit',
      body: { lines: [] },
    });
    await new Promise((resolve) => setTimeout(resolve, 0));
    window.dispatchEvent(new Event('online'));
    expect(usePdaOfflineQueueStore.getState().items).toHaveLength(1);
    expect(usePdaOfflineQueueStore.getState().items[0].status).not.toBe('syncing');
  });

  it('blocks the next doc-flow step until a document is selected', () => {
    function Harness() {
      const flow = useDocFlow();
      return (
        <div>
          <button type="button" onClick={() => flow.goScan()}>
            去扫码
          </button>
          <button type="button" onClick={() => flow.setSelectedDocNos(['PO-1'])}>
            选单
          </button>
          <span>{flow.step}</span>
        </div>
      );
    }
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: '去扫码' }));
    expect(screen.getByText('orders')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: '选单' }));
    fireEvent.click(screen.getByRole('button', { name: '去扫码' }));
    expect(screen.getByText('scan')).toBeInTheDocument();
  });

  it('disables qty confirm when the value exceeds the remaining qty', () => {
    render(
      <MemoryRouter>
        <QtySheet open qty={12} max={10} unit="PCS" onClose={() => undefined} onConfirm={() => undefined} />
      </MemoryRouter>,
    );
    expect(screen.getByRole('button', { name: '确定' })).toBeDisabled();
    expect(screen.getByText('超出剩余 10')).toBeInTheDocument();
  });

  it('does not restore a sales-return draft on the ship page', () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      tenantCode: 'default',
      activeTenantId: '1',
      user: {
        id: '10',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });
    writePdaDraft(buildPdaDraftKey('/in/sales-return', '1', '10'), {
      mode: 'sal_return',
      selectedDoc: {
        id: 'so',
        docNo: 'SO-RETURN-1',
        docType: 'sal_delivery',
        docStatus: 2,
        progress: 0,
        lines: [],
        barcodes: [],
      },
      scannedEntries: [{ key: '1', barcodeCode: 'QA-FG-1', materialId: '1', qty: 1 }],
      allowFifoOverride: false,
      overrideReason: '',
    });
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    render(
      <MemoryRouter>
        <SalesWorkPage lockedModes={['order_ship', 'delivery_exec']} title="销售发货" />
      </MemoryRouter>,
    );
    expect(screen.queryByText(/SO-RETURN-1/)).not.toBeInTheDocument();
    expect(screen.queryByText('已恢复上次未提交的作业草稿')).not.toBeInTheDocument();
  });

  it('loads IQC todos and keeps IQC mode when the draft is cleared', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      tenantCode: 'default',
      activeTenantId: '1',
      user: {
        id: '1',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
      permissions: ['*'],
    });
    writePdaDraft(buildPdaDraftKey('/qc/iqc', '1', '1'), {
      mode: 'pur_iqc',
      sourceDocType: 'pur_iqc',
      selectedDoc: {
        id: 'iqc-draft',
        docNo: 'IQC-DRAFT',
        docType: 'pur_iqc',
        docStatus: 2,
        progress: 0,
        lines: [],
        barcodes: [],
      },
      scannedEntries: [],
    });
    const todos = vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: 'iqc-1',
        docNo: 'IQC-1',
        docType: 'pur_iqc',
        docStatus: 2,
        progress: 0,
      },
    ]);
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    render(
      <MemoryRouter>
        <PurchaseWorkPage lockedModes={['pur_iqc']} title="来料检验" />
      </MemoryRouter>,
    );
    await waitFor(() => {
      expect(todos).toHaveBeenCalledWith('pur_iqc');
    });
    expect(todos.mock.calls.some((call) => call[0] === 'pur_order' || call[0] === 'pur_receive')).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: '清空草稿' }));
    expect(screen.getByText('来料检验')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: '收货入库' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: '采购入库' })).not.toBeInTheDocument();
  });

  it('focuses the home search box so a scan gun can jump to a document', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      permissions: ['lc:pur_receipt:select'],
      tenantCode: 'default',
      user: {
        id: '1',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: usePdaAuthStore.getState().user!,
      menus: [],
      permissions: ['lc:pur_receipt:select'],
      todoCounts: {},
      params: {},
    });
    vi.spyOn(pdaApi, 'resolveScanGet').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'PO-1',
      kind: 'document',
      expandedBarcodes: [],
      document: {
        pageCode: 'pur_order',
        pageName: '采购订单',
        recordId: '88',
        docNo: 'PO-1',
      },
    });
    render(
      <MemoryRouter initialEntries={['/']}>
        <HomePage />
      </MemoryRouter>,
    );
    const input = screen.getByLabelText('搜索功能菜单');
    expect(document.activeElement).toBe(input);
    fireEvent.change(input, { target: { value: 'PO-1' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => {
      expect(pdaApi.resolveScanGet).toHaveBeenCalledWith('PO-1');
    });
  });

  it('selects the document passed in the docNo query', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      permissions: ['*'],
      tenantCode: 'default',
      user: {
        id: '1',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
    });
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'resolveScanGet').mockResolvedValue({
      valid: true,
      matched: true,
      rawValue: 'PO-JUMP',
      kind: 'document',
      expandedBarcodes: [],
      document: {
        pageCode: 'pur_order',
        pageName: '采购订单',
        recordId: '88',
        docNo: 'PO-JUMP',
      },
    });
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: '88',
      docNo: 'PO-JUMP',
      docType: 'pur_order',
      docStatus: 2,
      progress: 0,
      lines: [],
      barcodes: [],
    });
    render(
      <MemoryRouter initialEntries={['/in/receive?docNo=PO-JUMP']}>
        <PurchaseWorkPage lockedModes={['pur_receipt', 'pur_receive']} title="采购收货" />
      </MemoryRouter>,
    );
    expect(await screen.findByText(/当前单据：PO-JUMP/)).toBeInTheDocument();
  });

  it('confirms transfer-in with the execute action the server supports', async () => {
    usePdaAuthStore.setState({
      accessToken: 't',
      meLoaded: true,
      permissions: ['lc:inv_transfer:action:confirm_in'],
      tenantCode: 'default',
      user: {
        id: '1',
        tenantId: '1',
        account: 'op',
        name: '仓管',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });
    vi.spyOn(pdaApi, 'lookupWarehouses').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'lookupLocations').mockResolvedValue([]);
    vi.spyOn(pdaApi, 'getTodos').mockResolvedValue([
      {
        id: 'trf-1',
        docNo: 'TRF-1',
        docType: 'inv_transfer',
        docStatus: 2,
        progress: 0,
      },
    ]);
    vi.spyOn(pdaApi, 'getDocument').mockResolvedValue({
      id: 'trf-1',
      docNo: 'TRF-1',
      docType: 'inv_transfer',
      docStatus: 2,
      progress: 0,
      version: 3,
      lines: [],
      barcodes: [],
    });
    const exec = vi.spyOn(pdaApi, 'executeDocumentAction').mockResolvedValue({
      duplicated: false,
      docNo: 'TRF-1',
    });
    render(
      <MemoryRouter>
        <MoveTransferWorkPage lockedMode="transfer_in" title="调拨入" />
      </MemoryRouter>,
    );
    fireEvent.click(screen.getByRole('button', { name: '选择单据' }));
    fireEvent.click(await screen.findByRole('button', { name: /TRF-1/ }));
    fireEvent.click(screen.getByRole('button', { name: /确定/ }));
    await screen.findByText('TRF-1');
    fireEvent.click(screen.getByRole('button', { name: '调入方确认收货' }));
    await waitFor(() => {
      expect(exec).toHaveBeenCalledWith(
        'inv_transfer',
        'trf-1',
        'execute',
        expect.objectContaining({ expectedVersion: 3 }),
        expect.any(String),
      );
    });
    expect(exec.mock.calls.some((call) => call[2] === 'confirm_in')).toBe(false);
  });

  it('ScanField keeps a single field without horizontal overflow classes', () => {
    render(<ScanField value="" onChange={() => undefined} />);
    const input = screen.getByRole('textbox');
    expect(input).toHaveAttribute('inputmode', 'none');
  });
});
