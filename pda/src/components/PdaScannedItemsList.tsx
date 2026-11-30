import { Box, Trash2 } from 'lucide-react';
import type { ScannedEntry } from '@/core/pdaScanHelpers';

interface PdaScannedItemsListProps {
  entries: ScannedEntry[];
  onRemove?: (key: string) => void;
  emptyText?: string;
}

export function PdaScannedItemsList({
  entries,
  onRemove,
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
        {entries.map((entry) => (
          <div key={entry.key} className="flex items-center justify-between gap-2 py-2">
            <div className="min-w-0 flex-1 space-y-0.5">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="font-mono text-sm font-bold text-slate-900">
                  {entry.barcodeCode}
                </span>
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
            </div>

            <div className="flex shrink-0 items-center gap-2">
              <span className="rounded-md bg-slate-100 px-2 py-1 font-mono text-xs font-bold tabular-nums text-slate-900">
                ×{entry.qty}
              </span>
              {onRemove ? (
                <button
                  type="button"
                  aria-label={`移除 ${entry.barcodeCode}`}
                  onClick={() => onRemove(entry.key)}
                  className="flex h-8 w-8 items-center justify-center rounded-lg text-slate-400 hover:bg-red-50 hover:text-red-600"
                >
                  <Trash2 className="h-4 w-4" />
                </button>
              ) : null}
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}
