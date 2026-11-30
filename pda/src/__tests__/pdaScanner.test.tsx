import { act, fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PdaScanBar } from '@/components/PdaScanBar';
import { mergeScanResultIntoEntries, type ScannedEntry } from '@/core/pdaScanHelpers';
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
      inputRef={scanner.inputRef}
      scanning={scanner.scanning}
      feedback={scanner.feedback}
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
});
