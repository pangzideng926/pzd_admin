import * as React from 'react';
import { cn } from '@/lib/utils';

export interface SegmentedOption<T extends string = string> {
  label: React.ReactNode;
  value: T;
  disabled?: boolean;
}

export interface SegmentedProps<T extends string = string> {
  options: readonly SegmentedOption<T>[];
  value?: T;
  defaultValue?: T;
  onChange?: (value: T) => void;
  size?: 'sm' | 'md';
  className?: string;
}

export function Segmented<T extends string = string>({
  options,
  value,
  defaultValue,
  onChange,
  size = 'md',
  className,
}: SegmentedProps<T>) {
  const [internal, setInternal] = React.useState<T | undefined>(
    defaultValue ?? options[0]?.value,
  );
  const activeValue = value !== undefined ? value : internal;

  const handleSelect = (next: T) => {
    if (value === undefined) {
      setInternal(next);
    }
    onChange?.(next);
  };

  return (
    <div
      role="tablist"
      data-slot="segmented"
      className={cn(
        'inline-flex items-center rounded-lg border border-border bg-muted p-0.5 text-muted-foreground',
        className,
      )}
    >
      {options.map((opt) => {
        const active = opt.value === activeValue;
        return (
          <button
            key={opt.value}
            type="button"
            role="tab"
            aria-selected={active}
            disabled={opt.disabled}
            onClick={() => handleSelect(opt.value)}
            className={cn(
              'inline-flex items-center justify-center gap-1.5 rounded-md font-medium whitespace-nowrap transition-all cursor-pointer disabled:pointer-events-none disabled:opacity-50',
              size === 'sm' ? 'h-7 px-2.5 text-xs' : 'h-8 px-3 text-sm',
              active
                ? 'bg-background text-foreground shadow-xs'
                : 'hover:text-foreground',
            )}
          >
            {opt.label}
          </button>
        );
      })}
    </div>
  );
}
