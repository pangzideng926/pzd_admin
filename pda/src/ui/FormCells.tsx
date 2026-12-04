import type { ReactNode, RefObject } from 'react';
import { ScanBarcode } from 'lucide-react';

export function FormCell({
  label,
  required,
  children,
}: {
  label: string;
  required?: boolean;
  children: ReactNode;
}) {
  return (
    <div className="flex min-h-12 items-center border-b border-[#f0f0f0] px-3.5 text-sm">
      <div className="w-[92px] shrink-0 text-pda-title">
        {required ? <span className="mr-0.5 text-pda-danger">*</span> : null}
        {label}
      </div>
      <div className="min-w-0 flex-1">{children}</div>
    </div>
  );
}

export function SelectCell({
  label,
  required,
  value,
  placeholder,
  hint,
  onClick,
}: {
  label: string;
  required?: boolean;
  value?: string | null;
  placeholder?: string;
  hint?: string;
  onClick?: () => void;
}) {
  return (
    <FormCell label={label} required={required}>
      <button type="button" onClick={onClick} className="flex w-full items-center gap-2 text-left">
        <span className={value ? 'truncate text-pda-title' : 'truncate text-pda-muted'}>{value || placeholder}</span>
        {hint ? <span className="ml-auto shrink-0 text-xs text-pda-primary">{hint}</span> : null}
        <span className="text-[#bbb]">▾</span>
      </button>
    </FormCell>
  );
}

export function ScanCell({
  label,
  required,
  value,
  onChange,
  inputRef,
  placeholder,
}: {
  label: string;
  required?: boolean;
  value: string;
  onChange: (value: string) => void;
  inputRef?: RefObject<HTMLInputElement | null>;
  placeholder?: string;
}) {
  return (
    <FormCell label={label} required={required}>
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate">{value || <span className="text-pda-muted">{placeholder}</span>}</span>
        <ScanBarcode className="h-4 w-4 text-pda-muted" />
        <input
          ref={inputRef}
          value={value}
          onChange={(event) => onChange(event.target.value)}
          aria-label={label}
          className="sr-only"
        />
      </div>
    </FormCell>
  );
}
