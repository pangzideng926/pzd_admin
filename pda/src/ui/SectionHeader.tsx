import type { ReactNode } from 'react';
import { cn } from './cn';

export function SectionHeader({
  title,
  extra,
  className,
}: {
  title: string;
  extra?: ReactNode;
  className?: string;
}) {
  return (
    <div className={cn('flex items-center gap-2 bg-pda-section px-3.5 py-2 text-[15px] font-bold text-pda-title', className)}>
      <span className="h-[15px] w-[3px] rounded-sm bg-pda-primary" aria-hidden />
      <span>{title}</span>
      {extra ? <span className="ml-auto text-[13px] font-normal text-pda-body">{extra}</span> : null}
    </div>
  );
}
