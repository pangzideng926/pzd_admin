import { Printer, QrCode } from 'lucide-react';
import { formatFlowStatusLabel } from '@/core/pdaLabels';
import type { BcBarcodeDto } from '@/core/pdaTypes';

interface PdaGeneratedUnitBarcodesCardProps {
  docNo?: string | null;
  barcodes: BcBarcodeDto[];
  printing?: boolean;
  onReprintAll: () => void;
  onReprintSingle: (barcode: BcBarcodeDto) => void;
  onDismiss?: () => void;
}

export function PdaGeneratedUnitBarcodesCard({
  docNo,
  barcodes,
  printing = false,
  onReprintAll,
  onReprintSingle,
  onDismiss,
}: PdaGeneratedUnitBarcodesCardProps) {
  if (barcodes.length === 0) {
    return null;
  }

  return (
    <div
      data-testid="pda-generated-unit-barcodes"
      className="space-y-2.5 rounded-xl border-2 border-emerald-400 bg-emerald-50/70 p-3 text-xs shadow-xs"
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-1.5 font-bold text-emerald-950">
          <QrCode className="h-4 w-4 text-emerald-700" />
          <span>
            已自动生成 {barcodes.length} 个单品码{docNo ? `（${docNo}）` : ''}
          </span>
        </div>
        <div className="flex items-center gap-1.5">
          <button
            type="button"
            disabled={printing}
            onClick={onReprintAll}
            className="inline-flex min-h-10 items-center gap-1.5 rounded-lg bg-emerald-700 px-3 py-2 text-xs font-bold text-white active:bg-emerald-800 disabled:bg-slate-400"
          >
            <Printer className="h-4 w-4" />
            {printing ? '正在调起打印...' : '一键全部补打标签'}
          </button>
          {onDismiss ? (
            <button
              type="button"
              onClick={onDismiss}
              className="inline-flex min-h-10 items-center rounded-lg border border-emerald-300 bg-white px-2.5 py-2 text-xs font-semibold text-emerald-900"
            >
              收起
            </button>
          ) : null}
        </div>
      </div>

      <div className="max-h-56 divide-y divide-emerald-200 overflow-y-auto rounded-lg border border-emerald-200 bg-white">
        {barcodes.map((bc) => (
          <div
            key={bc.id || bc.code}
            className="flex items-center justify-between gap-2 px-2.5 py-2"
          >
            <div className="min-w-0 flex-1">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="font-mono text-xs font-extrabold text-slate-900">
                  {bc.code}
                </span>
                <span className="rounded bg-emerald-100 px-1.5 py-0.5 text-[10px] font-bold text-emerald-800">
                  {formatFlowStatusLabel(bc.flowStatus)}
                </span>
              </div>
              <div className="mt-0.5 truncate text-[11px] text-slate-600">
                {bc.materialCode || ''} {bc.materialName ? `· ${bc.materialName}` : ''}
                {bc.lotNo ? ` · 批次 ${bc.lotNo}` : ''}
                {bc.warehouseName ? ` · ${bc.warehouseName}` : ''}
                {bc.locationCode ? ` / ${bc.locationCode}` : ''}
              </div>
            </div>
            <button
              type="button"
              onClick={() => onReprintSingle(bc)}
              className="inline-flex min-h-10 shrink-0 items-center gap-1 rounded-lg border border-blue-300 bg-blue-50 px-3 py-2 text-xs font-bold text-blue-700 hover:bg-blue-100"
            >
              <Printer className="h-3.5 w-3.5" />
              补打
            </button>
          </div>
        ))}
      </div>
    </div>
  );
}
