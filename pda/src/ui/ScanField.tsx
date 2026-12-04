import { ScanBarcode } from 'lucide-react';
import { useState, type KeyboardEvent, type RefObject } from 'react';
import { cn } from './cn';

const KEYBOARD_PREF_KEY = 'pzd-pda-scan-keyboard';

export function ScanField({
  value,
  onChange,
  onSubmit,
  inputRef,
  placeholder = '请扫描或输入',
  disabled,
  error,
  label = '扫码',
}: {
  value: string;
  onChange: (value: string) => void;
  onSubmit?: (value: string) => void;
  inputRef?: RefObject<HTMLInputElement | null>;
  placeholder?: string;
  disabled?: boolean;
  error?: string | null;
  label?: string;
}) {
  const [softKeyboard, setSoftKeyboard] = useState(() => {
    try {
      return window.localStorage.getItem(KEYBOARD_PREF_KEY) === 'text';
    } catch {
      return false;
    }
  });

  const toggleKeyboard = () => {
    setSoftKeyboard((prev) => {
      const next = !prev;
      try {
        window.localStorage.setItem(KEYBOARD_PREF_KEY, next ? 'text' : 'none');
      } catch {
        // Ignore private mode
      }
      return next;
    });
    inputRef?.current?.focus();
  };

  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') {
      return;
    }
    event.preventDefault();
    const next = value.replace(/[\r\n]/g, '').trim();
    if (!next) {
      return;
    }
    onSubmit?.(next);
    onChange('');
    window.setTimeout(() => {
      const el = inputRef?.current;
      el?.focus();
    }, 0);
  };

  return (
    <div className="px-3.5 pt-2.5">
      <div
        className={cn(
          'flex h-11 items-center gap-2.5 rounded-lg bg-pda-card px-3',
          error ? 'bg-white shadow-[inset_0_0_0_2px_#ff3b00]' : 'focus-within:bg-white focus-within:shadow-[inset_0_0_0_2px_#3a84eb]',
        )}
      >
        <ScanBarcode className="h-4 w-4 shrink-0 text-pda-muted" />
        <input
          ref={inputRef}
          value={value}
          disabled={disabled}
          inputMode={softKeyboard ? 'text' : 'none'}
          aria-label={label}
          placeholder={placeholder}
          onChange={(event) => onChange(event.target.value.replace(/[\r\n]/g, ''))}
          onKeyDown={handleKeyDown}
          className="h-full min-w-0 flex-1 bg-transparent text-sm text-pda-title outline-none placeholder:text-pda-muted"
        />
        <button
          type="button"
          aria-label="切换软键盘"
          onClick={toggleKeyboard}
          className="shrink-0 rounded border border-pda-border px-1.5 text-[11px] leading-5 text-pda-muted"
        >
          键盘
        </button>
      </div>
      {error ? (
        <div role="alert" data-testid="scan-inline-error" className="pt-1 text-[13px] text-pda-danger">
          {error}
        </div>
      ) : null}
    </div>
  );
}
