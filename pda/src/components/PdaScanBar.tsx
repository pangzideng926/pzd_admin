import { AlertCircle, CheckCircle2, Loader2, ScanBarcode } from 'lucide-react';
import type { KeyboardEvent, RefObject } from 'react';
import type { ScanFeedback } from '@/core/pdaScanner';

interface PdaScanBarProps {
  value: string;
  onChange: (val: string) => void;
  onKeyDown: (evt: KeyboardEvent<HTMLInputElement>) => void;
  onScanClick: () => void;
  inputRef?: RefObject<HTMLInputElement | null>;
  placeholder?: string;
  label?: string;
  scanning?: boolean;
  disabled?: boolean;
  feedback?: ScanFeedback | null;
}

export function PdaScanBar({
  value,
  onChange,
  onKeyDown,
  onScanClick,
  inputRef,
  placeholder = '请扫描条码 / 箱码 / 库位码 / 单号',
  label = '扫码输入（支持扫码枪回车 / DataWedge / 手输）',
  scanning = false,
  disabled = false,
  feedback,
}: PdaScanBarProps) {
  return (
    <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
      <label className="block text-xs font-semibold text-slate-600">{label}</label>
      <div className="flex gap-2">
        <div className="relative flex-1">
          <ScanBarcode className="pointer-events-none absolute top-1/2 left-3 h-5 w-5 -translate-y-1/2 text-slate-400" />
          <input
            ref={inputRef}
            type="text"
            value={value}
            onChange={(e) => onChange(e.target.value)}
            onKeyDown={onKeyDown}
            disabled={disabled || scanning}
            placeholder={placeholder}
            aria-label={label}
            className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 pr-3 pl-10 text-sm font-medium text-slate-900 placeholder:text-slate-400 focus:border-blue-600 focus:bg-white focus:outline-none"
          />
        </div>
        <button
          type="button"
          disabled={disabled || scanning || !value.trim()}
          onClick={onScanClick}
          className="inline-flex h-11 shrink-0 items-center justify-center gap-1.5 rounded-lg bg-blue-600 px-4 text-sm font-bold text-white active:bg-blue-700 disabled:bg-slate-300 disabled:text-slate-500"
        >
          {scanning ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
          扫码
        </button>
      </div>

      {feedback ? (
        <div
          role={feedback.type === 'error' ? 'alert' : 'status'}
          data-testid="pda-scan-feedback"
          className={`flex items-start gap-2 rounded-lg border px-3 py-2 text-xs font-semibold ${
            feedback.type === 'error'
              ? 'border-red-400 bg-red-600 text-white'
              : feedback.type === 'success'
                ? 'border-emerald-300 bg-emerald-50 text-emerald-900'
                : 'border-blue-300 bg-blue-50 text-blue-900'
          }`}
        >
          {feedback.type === 'error' ? (
            <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
          ) : (
            <CheckCircle2 className="mt-0.5 h-4 w-4 shrink-0 text-emerald-600" />
          )}
          <div className="min-w-0 flex-1">
            <div>{feedback.message}</div>
            {feedback.detail ? (
              <div className="mt-0.5 text-[11px] opacity-90">{feedback.detail}</div>
            ) : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
