import type { ButtonHTMLAttributes, ReactNode } from 'react';
import { Loader2 } from 'lucide-react';
import { cn } from './cn';

export type BtnTone = 'primary' | 'default' | 'danger';

interface BtnProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  tone?: BtnTone;
  loading?: boolean;
}

export function Btn({
  tone = 'default',
  loading = false,
  className,
  children,
  disabled,
  type = 'button',
  ...rest
}: BtnProps) {
  return (
    <button
      type={type}
      disabled={disabled || loading}
      className={cn(
        'inline-flex h-11 min-h-11 flex-1 items-center justify-center gap-1.5 rounded-pda px-3 text-base font-medium active:opacity-90 disabled:opacity-50',
        tone === 'primary' && 'border border-pda-primary bg-pda-primary text-white active:bg-pda-primary-press',
        tone === 'default' && 'border border-pda-border bg-white text-pda-title',
        tone === 'danger' && 'border border-[#ffc2b0] bg-white text-pda-danger',
        className,
      )}
      {...rest}
    >
      {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
      {children}
    </button>
  );
}

export interface ActionItem {
  key: string;
  label: ReactNode;
  tone?: BtnTone;
  disabled?: boolean;
  loading?: boolean;
  onClick?: () => void;
  hidden?: boolean;
}

/** 1 个通栏，2–3 个并排，更多则两列网格。 */
export function ActionBar({ actions }: { actions: ActionItem[] }) {
  const visible = actions.filter((item) => !item.hidden);
  if (visible.length === 0) {
    return null;
  }
  return (
    <div
      className={cn(
        'sticky bottom-0 z-20 grid gap-2.5 border-t border-[#eee] bg-white px-3.5 pt-2 pb-2.5',
        visible.length <= 1 && 'grid-cols-1',
        visible.length === 2 && 'grid-cols-2',
        visible.length === 3 && 'grid-cols-3',
        visible.length >= 4 && 'grid-cols-2',
      )}
    >
      {visible.map((item) => (
        <Btn
          key={item.key}
          tone={item.tone ?? 'default'}
          disabled={item.disabled}
          loading={item.loading}
          onClick={item.onClick}
        >
          {item.label}
        </Btn>
      ))}
    </div>
  );
}
