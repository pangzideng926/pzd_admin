import {
  AlertCircle,
  Camera,
  CheckCircle2,
  Loader2,
  ScanBarcode,
} from 'lucide-react';
import { useState, type KeyboardEvent, type RefObject } from 'react';
import { resolveErrorOverlayMeta } from '@/core/pdaFeedback';
import type { ScanFeedback } from '@/core/pdaScanner';
import { PdaCameraScannerModal } from './PdaCameraScannerModal';

const KEYBOARD_PREF_KEY = 'pzd-pda-scan-keyboard';

interface PdaScanBarProps {
  value: string;
  onChange: (val: string) => void;
  onKeyDown: (evt: KeyboardEvent<HTMLInputElement>) => void;
  onScanClick: () => void;
  onCameraScan?: (val: string) => void;
  inputRef?: RefObject<HTMLInputElement | null>;
  placeholder?: string;
  label?: string;
  scanning?: boolean;
  disabled?: boolean;
  feedback?: ScanFeedback | null;
  errorOverlay?: ScanFeedback | null;
  onDismissErrorOverlay?: () => void;
}

export function PdaScanBar({
  value,
  onChange,
  onKeyDown,
  onScanClick,
  onCameraScan,
  inputRef,
  placeholder = '请扫描条码 / 箱码 / 库位码 / 单号',
  label = '扫码输入',
  scanning = false,
  disabled = false,
  feedback,
  errorOverlay,
  onDismissErrorOverlay,
}: PdaScanBarProps) {
  const [cameraOpen, setCameraOpen] = useState(false);
  const [softKeyboard, setSoftKeyboard] = useState(() => {
    try {
      return window.localStorage.getItem(KEYBOARD_PREF_KEY) === 'text';
    } catch {
      return false;
    }
  });
  const overlayMeta = errorOverlay ? resolveErrorOverlayMeta(errorOverlay.category) : null;
  const scanInline = errorOverlay?.category === 'scan';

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

  return (
    <>
      <div className="space-y-2">
        <div className="flex gap-1.5 px-3.5">
          <div
            className={`flex h-11 min-w-0 flex-1 items-center gap-2 rounded-lg px-3 ${
              scanInline
                ? 'bg-white shadow-[inset_0_0_0_2px_#ff3b00]'
                : 'bg-pda-card focus-within:bg-white focus-within:shadow-[inset_0_0_0_2px_#3a84eb]'
            }`}
          >
            <ScanBarcode className="h-4 w-4 shrink-0 text-pda-muted" />
            <input
              ref={inputRef}
              type="text"
              autoFocus
              inputMode={softKeyboard ? 'text' : 'none'}
              value={value}
              onChange={(e) => onChange(e.target.value)}
              onKeyDown={onKeyDown}
              disabled={disabled}
              placeholder={placeholder}
              aria-label={label}
              className="h-full min-w-0 flex-1 bg-transparent text-sm font-medium text-pda-title outline-none placeholder:text-pda-muted"
            />
            <button
              type="button"
              aria-label="切换扫码枪防弹软键盘模式"
              onClick={toggleKeyboard}
              className="shrink-0 rounded border border-pda-border px-1.5 text-[11px] leading-5 text-pda-muted"
            >
              键盘
            </button>
          </div>
          <button
            type="button"
            aria-label="摄像头扫码"
            disabled={disabled}
            onClick={() => setCameraOpen(true)}
            className="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-lg border border-pda-border bg-white text-pda-body disabled:opacity-50"
          >
            <Camera className="h-5 w-5" />
          </button>
          <button
            type="button"
            disabled={disabled || scanning || !value.trim()}
            onClick={onScanClick}
            className="inline-flex h-11 shrink-0 items-center justify-center rounded-pda bg-pda-primary px-3 text-sm font-bold text-white disabled:bg-pda-card disabled:text-pda-muted"
          >
            {scanning ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            扫码
          </button>
        </div>

        {scanInline && errorOverlay && overlayMeta ? (
          <div role="alert" data-testid="pda-scan-error-overlay" className="px-3.5 text-[13px] text-pda-danger">
            <div>
              {overlayMeta.title} {errorOverlay.rawValue ? `${errorOverlay.rawValue} : ` : ''}
              {errorOverlay.message}
            </div>
            {errorOverlay.guidance ? <div>现场处理建议 {errorOverlay.guidance}</div> : null}
            <button type="button" className="mt-1 underline" onClick={() => onDismissErrorOverlay?.()}>
              {overlayMeta.buttonText}
            </button>
          </div>
        ) : null}

        {feedback ? (
          <div
            role={feedback.type === 'error' ? 'alert' : 'status'}
            data-testid="pda-scan-feedback"
            className={`mx-3.5 flex items-start gap-2 rounded-pda px-3 py-2 text-xs font-semibold ${
              feedback.type === 'error'
                ? 'bg-[rgba(37,45,58,0.94)] text-white'
                : feedback.type === 'success'
                  ? 'bg-[#e8f6ee] text-[#166534]'
                  : 'bg-pda-primary-soft text-[#2b5f9e]'
            }`}
          >
            {feedback.type === 'error' ? (
              <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
            ) : (
              <CheckCircle2 className="mt-0.5 h-4 w-4 shrink-0" />
            )}
            <div className="min-w-0 flex-1">
              <div>{feedback.message}</div>
              {feedback.detail ? <div className="mt-0.5 text-[11px] opacity-90">{feedback.detail}</div> : null}
            </div>
          </div>
        ) : null}
      </div>

      <PdaCameraScannerModal
        open={cameraOpen}
        onClose={() => {
          setCameraOpen(false);
          inputRef?.current?.focus();
        }}
        onDetected={(detected) => {
          if (onCameraScan) {
            onCameraScan(detected);
          } else {
            onChange(detected);
          }
        }}
      />

      {errorOverlay && overlayMeta && !scanInline ? (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/45 px-7">
          <div
            role="alertdialog"
            aria-modal="true"
            aria-label={overlayMeta.ariaLabel}
            data-testid="pda-scan-error-overlay"
            className="w-full max-w-[360px] overflow-hidden rounded-xl bg-white text-center"
          >
            <h3 className="px-4 pt-5 text-[17px]">{overlayMeta.title}</h3>
            <p className="px-5 py-3 text-left text-sm text-pda-body">{errorOverlay.message}</p>
            {errorOverlay.guidance ? (
              <p className="px-5 pb-3 text-left text-xs text-pda-muted">{errorOverlay.guidance}</p>
            ) : null}
            <button
              type="button"
              onClick={() => onDismissErrorOverlay?.()}
              className="h-[50px] w-full border-t border-[#eee] text-base font-semibold text-pda-primary"
            >
              {overlayMeta.buttonText}
            </button>
          </div>
        </div>
      ) : null}
    </>
  );
}
