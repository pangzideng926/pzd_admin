import { cn } from './cn';

export interface ScanEntryView {
  id: string;
  title: string;
  subtitle?: string;
  qty: number;
  unit?: string;
  fresh?: boolean;
}

export function ScanEntryList({
  entries,
  onQty,
  onRemove,
}: {
  entries: ScanEntryView[];
  onQty?: (id: string) => void;
  onRemove?: (id: string) => void;
}) {
  return (
    <div>
      {entries.map((entry) => (
        <div key={entry.id} className={cn('flex gap-2.5 border-b border-[#f0f0f0] px-3.5 py-2.5', entry.fresh && 'bg-[#f3f8ff]')}>
          <div className="min-w-0 flex-1">
            <b className="text-sm">{entry.title}</b>
            {entry.subtitle ? <div className="text-xs leading-5 text-pda-muted">{entry.subtitle}</div> : null}
            {onRemove ? (
              <button type="button" className="text-xs text-pda-danger" onClick={() => onRemove(entry.id)}>
                删除
              </button>
            ) : null}
          </div>
          <button type="button" className="text-right" onClick={() => onQty?.(entry.id)}>
            <b className="block text-lg text-pda-primary tabular-nums">{entry.qty}</b>
            <small className="text-xs text-pda-muted">{entry.unit}</small>
          </button>
        </div>
      ))}
    </div>
  );
}
