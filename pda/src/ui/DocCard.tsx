import type { ReactNode } from 'react';
import { cn } from './cn';

export interface DocStat {
  label: string;
  value: ReactNode;
  tone?: 'default' | 'highlight' | 'ok' | 'danger';
}

export function StatStrip({ stats }: { stats: DocStat[] }) {
  return (
    <div className="mt-1.5 flex rounded-pda bg-[#f6f8fb] py-1.5">
      {stats.map((stat) => (
        <div key={stat.label} className="flex-1 border-r border-[#e3e8ef] text-center text-xs text-pda-body last:border-r-0">
          <span>{stat.label}</span>
          <b
            className={cn(
              'block text-[15px] font-semibold text-pda-title tabular-nums',
              stat.tone === 'highlight' && 'text-pda-primary',
              stat.tone === 'ok' && 'text-pda-ok',
              stat.tone === 'danger' && 'text-pda-danger',
            )}
          >
            {stat.value}
          </b>
        </div>
      ))}
    </div>
  );
}

export function ProgressBar({ value }: { value: number }) {
  const width = Math.max(0, Math.min(100, value));
  return (
    <div className="mt-2 h-1 overflow-hidden rounded-sm bg-[#e8edf3]">
      <i className="block h-full bg-pda-primary" style={{ width: `${width}%` }} />
    </div>
  );
}

export function DocCard({
  title,
  itemNo,
  meta,
  stats,
  progress,
  children,
  className,
}: {
  title: string;
  itemNo?: ReactNode;
  meta?: ReactNode;
  stats?: DocStat[];
  progress?: number;
  children?: ReactNode;
  className?: string;
}) {
  return (
    <article className={cn('mx-3.5 mb-2.5 rounded-lg border border-[#e3e8ef] bg-white px-3 py-2.5', className)}>
      <div className="mb-1 flex items-center justify-between gap-2">
        <b className="min-w-0 truncate text-[15px]">{title}</b>
        {itemNo ? (
          <span className="shrink-0 rounded bg-pda-card px-2 text-xs leading-[22px] text-pda-body">{itemNo}</span>
        ) : null}
      </div>
      {meta ? <div className="text-[13px] leading-6 text-pda-body">{meta}</div> : null}
      {stats && stats.length > 0 ? <StatStrip stats={stats} /> : null}
      {typeof progress === 'number' ? <ProgressBar value={progress} /> : null}
      {children}
    </article>
  );
}
