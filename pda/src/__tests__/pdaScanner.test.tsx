import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { PdaScanBar } from '@/components/PdaScanBar';
import { errorDialog } from '@/ui/feedbackApi';
import { FeedbackHost } from '@/ui/feedback';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import {
  buildSubmitPayloadFromEntries,
  mergeScanResultIntoEntries,
  upsertManualEntry,
  type ScannedEntry,
} from '@/core/pdaScanHelpers';
import { usePdaScanner } from '@/core/pdaScanner';
import type { PdaScanCheckResultDto } from '@/core/pdaTypes';

function ScannerHarness({
  onScan,
  debounceMs = 150,
}: {
  onScan: (value: string, source: string) => void;
  debounceMs?: number;
}) {
  const scanner = usePdaScanner({ onScan, debounceMs });
  return (
    <PdaScanBar
      value={scanner.inputValue}
      onChange={scanner.setInputValue}
      onKeyDown={scanner.handleInputKeyDown}
      onScanClick={scanner.submitManual}
      onCameraScan={scanner.submitCameraScan}
      inputRef={scanner.inputRef}
      scanning={scanner.scanning}
      feedback={scanner.feedback}
      errorOverlay={scanner.errorOverlay}
      onDismissErrorOverlay={scanner.dismissErrorOverlay}
    />
  );
}

describe('pdaScanner & scan validation helpers', () => {
  it('captures HID keyboard wedge input on Enter and debounces duplicate rapid scans', async () => {
    vi.useFakeTimers();
    const onScan = vi.fn();
    render(<ScannerHarness onScan={onScan} debounceMs={200} />);

    await act(async () => {
      for (const ch of ['B', 'C', '-', '1', '0', '1']) {
        fireEvent.keyDown(document.body, { key: ch });
      }
      fireEvent.keyDown(document.body, { key: 'Enter' });
    });

    expect(onScan).toHaveBeenCalledTimes(1);
    expect(onScan).toHaveBeenLastCalledWith('BC-101', 'hid');

    // Duplicate within debounce window is ignored
    await act(async () => {
      for (const ch of ['B', 'C', '-', '1', '0', '1']) {
        fireEvent.keyDown(document.body, { key: ch });
      }
      fireEvent.keyDown(document.body, { key: 'Enter' });
    });
    expect(onScan).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(250);
    await act(async () => {
      for (const ch of ['B', 'C', '-', '1', '0', '1']) {
        fireEvent.keyDown(document.body, { key: ch });
      }
      fireEvent.keyDown(document.body, { key: 'Enter' });
    });
    expect(onScan).toHaveBeenCalledTimes(2);
    vi.useRealTimers();
  });

  it('does not steal a lot scan that is typed into an open dialog', async () => {
    const onScan = vi.fn();
    render(
      <>
        <ScannerHarness onScan={onScan} debounceMs={0} />
        <div role="dialog" aria-label="批号">
          <input aria-label="批号" />
        </div>
      </>,
    );
    const lot = screen.getByRole('textbox', { name: '批号' });
    lot.focus();
    await userEvent.type(lot, 'QALOT-1');
    fireEvent.keyDown(lot, { key: 'Enter' });
    expect(onScan).not.toHaveBeenCalled();
    expect(lot).toHaveValue('QALOT-1');
  });

  it('returns focus to the scan box after a failure dialog closes', async () => {
    render(
      <>
        <ScannerHarness onScan={() => undefined} />
        <FeedbackHost />
        <button type="button" onClick={() => errorDialog('仓库不匹配')}>
          触发失败
        </button>
      </>,
    );
    const scan = screen.getByLabelText('扫码输入');
    fireEvent.click(screen.getByRole('button', { name: '触发失败' }));
    fireEvent.click(screen.getByRole('button', { name: '知道了' }));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(document.activeElement).toBe(scan);
  });

  it('keeps all 10 scans when they arrive 30ms apart and the handler updates a list', async () => {
    const commits: string[][] = [];
    function Harness() {
      const [items, setItems] = useState<string[]>([]);
      const scanner = usePdaScanner({
        debounceMs: 0,
        onScan: async (value) => {
          await new Promise((resolve) => setTimeout(resolve, 40));
          const next = [...items, value];
          commits.push(next);
          setItems(next);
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
    for (let i = 1; i <= 10; i += 1) {
      fireEvent.change(input, { target: { value: `C${i}` } });
      fireEvent.keyDown(input, { key: 'Enter' });
      await act(async () => {
        await new Promise((resolve) => setTimeout(resolve, 30));
      });
    }
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 600));
    });
    const last = commits.at(-1) ?? [];
    expect(last).toHaveLength(10);
    expect(last).toEqual(['C1', 'C2', 'C3', 'C4', 'C5', 'C6', 'C7', 'C8', 'C9', 'C10']);
  });

  it('supports Android DataWedge Broadcast CustomEvent and window.__pdaTriggerScan bridge', async () => {
    const onScan = vi.fn();
    render(<ScannerHarness onScan={onScan} debounceMs={0} />);

    await act(async () => {
      window.__pdaTriggerScan?.('BOX-8899');
    });
    expect(onScan).toHaveBeenNthCalledWith(1, 'BOX-8899', 'broadcast');

    await act(async () => {
      window.dispatchEvent(new CustomEvent('pda-scan', { detail: { code: 'BC-202' } }));
    });
    expect(onScan).toHaveBeenNthCalledWith(2, 'BC-202', 'broadcast');
  });

  it('supports touch manual input and scan button click', async () => {
    const onScan = vi.fn();
    render(<ScannerHarness onScan={onScan} />);

    const input = screen.getByRole('textbox');
    await act(async () => {
      fireEvent.change(input, { target: { value: 'LOC-A01' } });
      fireEvent.click(screen.getByRole('button', { name: '扫码' }));
    });

    expect(onScan).toHaveBeenCalledWith('LOC-A01', 'manual');
  });

  it('rejects mismatched material, duplicate container, and expands valid container without polluting entries', () => {
    const current: ScannedEntry[] = [];

    const mismatchRes: PdaScanCheckResultDto = {
      valid: false,
      matched: true,
      errorCode: 'material_mismatch',
      reason: '扫到的物料是 M-002（铜线），与订单物料不符',
      rawValue: 'BC-WRONG',
      kind: 'lot',
      expandedBarcodes: [],
    };
    const r1 = mergeScanResultIntoEntries(current, mismatchRes);
    expect(r1.ok).toBe(false);
    expect(r1.error).toContain('与订单物料不符');
    expect(r1.entries).toHaveLength(0);

    const validContainerRes: PdaScanCheckResultDto = {
      valid: true,
      matched: true,
      rawValue: 'BOX-01',
      kind: 'container',
      container: {
        id: '50',
        barcodeId: '500',
        code: 'BOX-01',
        containerTypeId: '1',
        kind: 'box',
        capacityMode: 'qty',
        capacity: 100,
        allowNest: false,
        status: 'in_use',
        directItemCount: 2,
        totalBarcodeCount: 2,
        totalQty: 15,
        isHeld: false,
      },
      expandedBarcodes: [
        {
          id: '11',
          code: 'BC-011',
          kind: 'lot',
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          lotNo: 'L1',
          qty: 10,
          flowStatus: 'in_stock',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
        {
          id: '12',
          code: 'BC-012',
          kind: 'lot',
          materialId: '101',
          materialCode: 'M-001',
          materialName: '铝板',
          lotNo: 'L1',
          qty: 5,
          flowStatus: 'in_stock',
          validStatus: 'valid',
          qualityStatus: 'qualified',
          printCount: 1,
          isHeld: false,
        },
      ],
    };

    const r2 = mergeScanResultIntoEntries(current, validContainerRes, [
      {
        id: '901',
        headerId: '1',
        sort: 1,
        version: 1,
        progress: 0,
        materialId: '101',
        qty: 20,
        executedQty: 0,
      },
    ]);
    expect(r2.ok).toBe(true);
    expect(r2.addedCount).toBe(2);
    expect(r2.entries).toHaveLength(2);

    // Scanning the same container again MUST fail and keep entries unchanged
    const r3 = mergeScanResultIntoEntries(r2.entries, validContainerRes);
    expect(r3.ok).toBe(false);
    expect(r3.error).toContain('只能扫入一次');
    expect(r3.entries).toHaveLength(2);
  });

  it('auto-focuses scan input, triggers distinct vibrate feedback + error overlay, and omits manual entries from barcodes[]', async () => {
    const vibrateSpy = vi.fn(() => true);
    Object.defineProperty(window.navigator, 'vibrate', {
      configurable: true,
      value: vibrateSpy,
    });

    function FeedbackHarness() {
      const scanner = usePdaScanner({
        onScan: async (val) => {
          if (val === 'BAD-CODE') {
            scanner.setErrorFeedback('条码「BAD-CODE」已作废，不允许作业', {
              errorCode: 'barcode_void',
              rawValue: val,
            });
          } else {
            scanner.setSuccessFeedback(`已扫入 ${val}`);
          }
        },
      });
      return (
        <PdaScanBar
          value={scanner.inputValue}
          onChange={scanner.setInputValue}
          onKeyDown={scanner.handleInputKeyDown}
          onScanClick={scanner.submitManual}
          onCameraScan={scanner.submitCameraScan}
          inputRef={scanner.inputRef}
          scanning={scanner.scanning}
          feedback={scanner.feedback}
          errorOverlay={scanner.errorOverlay}
          onDismissErrorOverlay={scanner.dismissErrorOverlay}
        />
      );
    }

    render(<FeedbackHarness />);
    const input = screen.getByRole('textbox');
    expect(document.activeElement).toBe(input);

    // 1. Valid HID Enter scan -> short vibrate (45)
    await act(async () => {
      fireEvent.change(input, { target: { value: 'OK-01' } });
      fireEvent.keyDown(input, { key: 'Enter' });
    });
    expect(vibrateSpy).toHaveBeenLastCalledWith(45);
    expect(screen.queryByTestId('pda-scan-error-overlay')).not.toBeInTheDocument();

    // 2. Error scan -> long alert vibrate pattern + full-screen error overlay with guidance
    await act(async () => {
      fireEvent.change(input, { target: { value: 'BAD-CODE' } });
      fireEvent.keyDown(input, { key: 'Enter' });
    });
    expect(vibrateSpy).toHaveBeenLastCalledWith([120, 60, 180, 60, 180]);
    const overlay = screen.getByTestId('pda-scan-error-overlay');
    expect(overlay).toHaveTextContent('条码「BAD-CODE」已作废，不允许作业');
    expect(overlay).not.toHaveTextContent('现场处理建议');
    expect(overlay).not.toHaveTextContent('我知道了');
    expect(screen.getAllByText('条码「BAD-CODE」已作废，不允许作业')).toHaveLength(1);
    expect(document.activeElement).toBe(input);

    // 3. Item-control material scan & manual qty entries omit barcodes[]
    const matRes: PdaScanCheckResultDto = {
      valid: true,
      matched: true,
      rawValue: 'MAT-ITEM-01',
      kind: 'material',
      material: {
        id: '201',
        code: 'MAT-ITEM-01',
        name: '不锈钢螺丝',
        controlType: 'item',
        inspectMode: 'exempt',
        stockUomId: '10',
        status: 1,
      },
      expandedBarcodes: [],
    };
    const mergedMat = mergeScanResultIntoEntries([], matRes);
    expect(mergedMat.ok).toBe(true);
    const updatedMat = upsertManualEntry(mergedMat.entries, {
      materialId: '201',
      materialCode: 'MAT-ITEM-01',
      materialName: '不锈钢螺丝',
      controlType: 'item',
      qty: 12,
      mode: 'replace',
    });
    const payload = buildSubmitPayloadFromEntries(updatedMat, {
      warehouseId: '1',
      locationId: '2',
    });
    expect(payload.lines).toHaveLength(1);
    expect(payload.lines[0].qty).toBe(12);
    expect(payload.barcodes).toHaveLength(0);
  });

  it('sets autoGenerateUnitBarcodes only for manual unit entries when allowAutoGenerateUnit is enabled', () => {
    const entries = upsertManualEntry([], {
      materialId: '401',
      materialCode: 'MAT-UNIT-401',
      materialName: '单品电机',
      controlType: 'unit',
      qty: 3,
      sourceLineId: '991',
      produceDate: '2026-12-01',
    });

    const inboundPayload = buildSubmitPayloadFromEntries(entries, {
      warehouseId: '1',
      locationId: '2',
      allowAutoGenerateUnit: true,
    });
    expect(inboundPayload.lines).toHaveLength(1);
    expect(inboundPayload.lines[0].autoGenerateUnitBarcodes).toBe(true);
    expect(inboundPayload.lines[0].produceDate).toBe('2026-12-01');
    expect(inboundPayload.barcodes).toHaveLength(0);

    const outboundPayload = buildSubmitPayloadFromEntries(entries, {
      warehouseId: '1',
      locationId: '2',
    });
    expect(outboundPayload.lines[0].autoGenerateUnitBarcodes).toBeUndefined();
  });

  it('intercepts HID barcode scan inside number qty input without polluting qty and restores focus (#103/#115)', async () => {
    const onScan = vi.fn();

    function QtyAndRemarkHarness() {
      const [entries, setEntries] = useState<ScannedEntry[]>([
        {
          key: 'manual::101::::',
          entryMode: 'manual',
          controlType: 'item',
          barcodeCode: '',
          materialId: '101',
          materialCode: 'M-001',
          materialName: '紧固螺栓',
          qty: 10,
        },
      ]);
      const [remark, setRemark] = useState('');
      const scanner = usePdaScanner({ onScan, debounceMs: 0 });
      return (
        <div>
          <PdaScanBar
            value={scanner.inputValue}
            onChange={scanner.setInputValue}
            onKeyDown={scanner.handleInputKeyDown}
            onScanClick={scanner.submitManual}
            onCameraScan={scanner.submitCameraScan}
            inputRef={scanner.inputRef}
            scanning={scanner.scanning}
            feedback={scanner.feedback}
            errorOverlay={scanner.errorOverlay}
            onDismissErrorOverlay={scanner.dismissErrorOverlay}
          />
          <PdaScannedItemsList
            entries={entries}
            onFocusScan={scanner.focusInput}
            onBlurQtyInput={scanner.focusInputIfNotEditing}
            onQtyChange={(key, nextQty) =>
              setEntries((prev) =>
                prev.map((item) => (item.key === key ? { ...item, qty: nextQty } : item)),
              )
            }
          />
          <input
            type="text"
            aria-label="作业备注"
            value={remark}
            onChange={(e) => setRemark(e.target.value)}
          />
        </div>
      );
    }

    const user = userEvent.setup({ delay: null });
    render(<QtyAndRemarkHarness />);

    const scanInput = screen.getByLabelText(/扫码输入/);
    const qtyInput = screen.getByLabelText('修改数量 M-001') as HTMLInputElement;
    const remarkInput = screen.getByLabelText('作业备注') as HTMLInputElement;

    // 1. Focus qty input, scan alphanumeric barcode 'BC-101' + Enter -> qty stays 10, scan fires, focus returns
    qtyInput.focus();
    expect(document.activeElement).toBe(qtyInput);
    await user.keyboard('BC-101{Enter}');

    expect(qtyInput.value).toBe('10');
    expect(onScan).toHaveBeenNthCalledWith(1, 'BC-101', 'hid');
    expect(document.activeElement).toBe(scanInput);

    // 2. Focus qty input, scan numeric-only high-speed burst '690123' + Enter -> preBurstValue '10' restored
    qtyInput.focus();
    await user.keyboard('690123{Enter}');

    expect(qtyInput.value).toBe('10');
    expect(onScan).toHaveBeenNthCalledWith(2, '690123', 'hid');
    expect(document.activeElement).toBe(scanInput);

    // 3. Slow manual qty edit + Enter -> updates qty and returns focus to scan bar
    qtyInput.focus();
    fireEvent.change(qtyInput, { target: { value: '25' } });
    fireEvent.keyDown(qtyInput, { key: 'Enter' });
    await act(async () => {
      await new Promise((r) => setTimeout(r, 10));
    });

    expect(qtyInput.value).toBe('25');
    expect(onScan).toHaveBeenCalledTimes(2);
    expect(document.activeElement).toBe(scanInput);

    // 4. Blur from qty input into remark text input -> does NOT steal focus from remark text input
    qtyInput.focus();
    await user.click(remarkInput);
    await act(async () => {
      await new Promise((r) => setTimeout(r, 10));
    });
    expect(document.activeElement).toBe(remarkInput);
  });
});
