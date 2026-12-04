import type { ReactNode } from 'react';
import { cn } from './cn';

export type NoticeTone = 'error' | 'info' | 'warn';

const TONE: Record<NoticeTone, string> = {
  error: 'bg-[#feece9] text-[#a02f22]',
  info: 'bg-pda-primary-soft text-[#2b5f9e]',
  warn: 'bg-[#fff4e5] text-[#9a5b00]',
};

export function Notice({
  tone = 'info',
  children,
  actionLabel,
  onAction,
  className,
}: {
  tone?: NoticeTone;
  children: ReactNode;
  actionLabel?: string;
  onAction?: () => void;
  className?: string;
}) {
  return (
    <div className={cn('mx-3.5 my-2.5 flex items-center gap-2 rounded-pda px-2.5 py-2 text-[13px]', TONE[tone], className)} role={tone === 'error' ? 'alert' : 'status'}>
      <div className="min-w-0 flex-1">{children}</div>
      {actionLabel ? (
        <button
          type="button"
          onClick={onAction}
          className="ml-auto shrink-0 rounded border border-current px-2 text-xs leading-[22px]"
        >
          {actionLabel}
        </button>
      ) : null}
    </div>
  );
}
