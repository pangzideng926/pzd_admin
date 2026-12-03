import { Box, Edit3, Printer, Trash2 } from 'lucide-react';
import type { ScannedEntry } from '@/core/pdaScanHelpers';

interface PdaScannedItemsListProps {
  entries: ScannedEntry[];
  onRemove?: (key: string) => void;
  onQtyChange?: (key: string, nextQty: number) => void;
  onReprintEntry?: (entry: ScannedEntry) => void;
  onFocusScan?: () => void;
  onBlurQtyInput?: () => void;
  emptyText?: string;
}

export function PdaScannedItemsList({
  entries,
  onRemove,
  onQtyChange,
  onReprintEntry,
  onFocusScan,
  onBlurQtyInput,
  emptyText = '尚未扫描条码或容器',
}: PdaScannedItemsListProps) {
  if (entries.length === 0) {
    return (
      <div className="rounded-xl border border-dashed border-slate-300 bg-white p-4 text-center text-xs text-slate-500">
        {emptyText}
      </div>
    );
  }

  const totalQty = entries.reduce((sum, item) => sum + item.qty, 0);

  return (
    <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
      <div className="flex items-center justify-between text-xs font-bold text-slate-700">
        <span>已扫明细（{entries.length} 条）</span>
        <span className="tabular-nums text-blue-700">合计数量：{totalQty}</span>
      </div>

      <div className="divide-y divide-slate-200">
        {entries.map((entry) => {
          const isManual = entry.entryMode === 'manual' || !entry.barcodeCode;
          const isManualUnit = isManual && entry.controlType?.toLowerCase() === 'unit';
          return (
            <div key={entry.key} className="flex items-center justify-between gap-2 py-2">
              <div className="min-w-0 flex-1 space-y-0.5">
                <div className="flex flex-wrap items-center gap-1.5">
                  {isManual ? (
                    <span className="inline-flex items-center gap-1 rounded bg-amber-100 px-1.5 py-0.5 text-[11px] font-bold text-amber-900">
                      <Edit3 className="h-3 w-3" />
                      {isManualUnit ? '单品手填生码' : '无码手工'}
                    </span>
                  ) : (
                    <span className="font-mono text-sm font-bold text-slate-900">
                      {entry.barcodeCode}
                    </span>
                  )}
                  {entry.containerCode ? (
                    <span className="inline-flex items-center gap-1 rounded bg-indigo-100 px-1.5 py-0.5 text-[10px] font-semibold text-indigo-800">
                      <Box className="h-3 w-3" />
                      {entry.containerCode}
                    </span>
                  ) : null}
                </div>
                <div className="truncate text-xs text-slate-600">
                  {entry.materialCode || `#${entry.materialId}`} ·{' '}
                  {entry.materialName || '未知物料'}
                  {entry.lotNo ? ` · 批次 ${entry.lotNo}` : ''}
                </div>
                {isManualUnit ? (
                  <div className="text-[11px] font-semibold text-blue-700">
                    提交时将自动生成 {entry.qty} 个单品码并入库
                  </div>
                ) : null}
              </div>

              <div className="flex shrink-0 items-center gap-1.5">
                {isManual && onQtyChange ? (
                  <input
                    type="number"
                    min={isManualUnit ? 1 : 0.0001}
                    step={isManualUnit ? 1 : 'any'}
                    aria-label={`修改数量 ${entry.materialCode || entry.materialId}`}
                    value={entry.qty}
                    onChange={(e) => {
                      const val = Number(e.target.value);
                      if (
                        Number.isFinite(val) &&
                        val > 0 &&
                        (!isManualUnit || Number.isInteger(val))
                      ) {
                        onQtyChange(entry.key, val);
                      }
                    }}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        e.preventDefault();
                        e.currentTarget.blur();
                        onFocusScan?.();
                      }
                    }}
                    onBlur={() => {
                      if (onBlurQtyInput) {
                        onBlurQtyInput();
                      }
                    }}
                    className="h-10 w-20 rounded-md border border-amber-300 bg-amber-50 px-2 text-right font-mono text-xs font-bold tabular-nums text-slate-900"
                  />
                ) : (
                  <span className="rounded-md bg-slate-100 px-2.5 py-1.5 font-mono text-xs font-bold tabular-nums text-slate-900">
                    ×{entry.qty}
                  </span>
                )}

                {!isManual && onReprintEntry ? (
                  <button
                    type="button"
                    aria-label={`补打 ${entry.barcodeCode}`}
                    title="现场补打该条码标签"
                    onClick={() => onReprintEntry(entry)}
                    className="flex h-10 w-10 items-center justify-center rounded-lg text-blue-600 hover:bg-blue-50"
                  >
                    <Printer className="h-4 w-4" />
                  </button>
                ) : null}

                {onRemove ? (
                  <button
                    type="button"
                    aria-label={`移除 ${entry.barcodeCode || entry.materialCode || entry.materialId}`}
                    onClick={() => {
                      onRemove(entry.key);
                      onFocusScan?.();
                    }}
                    className="flex h-10 w-10 items-center justify-center rounded-lg text-slate-400 hover:bg-red-50 hover:text-red-600"
                  >
                    <Trash2 className="h-4 w-4" />
                  </button>
                ) : null}
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
