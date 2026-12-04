import {
  AlertCircle,
  AlertTriangle,
  Camera,
  CheckCircle2,
  Keyboard,
  Loader2,
  ScanBarcode,
} from 'lucide-react';
import { useState, type KeyboardEvent, type RefObject } from 'react';
import { resolveErrorOverlayMeta } from '@/core/pdaFeedback';
import type { ScanFeedback } from '@/core/pdaScanner';
import { PdaCameraScannerModal } from './PdaCameraScannerModal';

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
  label = '扫码输入（自动聚焦 · 支持扫码枪 / 摄像头 / 手输）',
  scanning = false,
  disabled = false,
  feedback,
  errorOverlay,
  onDismissErrorOverlay,
}: PdaScanBarProps) {
  const [cameraOpen, setCameraOpen] = useState(false);
  const [hardwareKeyMode, setHardwareKeyMode] = useState(false);
  const overlayMeta = errorOverlay
    ? resolveErrorOverlayMeta(errorOverlay.category)
    : null;

  return (
    <>
      <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between gap-2">
          <label className="block text-xs font-semibold text-slate-600">{label}</label>
          <button
            type="button"
            aria-label="切换扫码枪防弹软键盘模式"
            title={hardwareKeyMode ? '当前已抑制软键盘（仅扫码枪输入）' : '点击抑制手机软键盘弹出'}
            onClick={() => setHardwareKeyMode((prev) => !prev)}
            className={`inline-flex min-h-9 items-center gap-1 rounded-md px-2.5 py-1 text-[11px] font-semibold ${
              hardwareKeyMode
                ? 'bg-blue-100 text-blue-800'
                : 'bg-slate-100 text-slate-600'
            }`}
          >
            <Keyboard className="h-3 w-3" />
            {hardwareKeyMode ? '仅扫码枪' : '软键盘开'}
          </button>
        </div>

        <div className="flex gap-1.5">
          <div className="relative flex-1">
            <ScanBarcode className="pointer-events-none absolute top-1/2 left-3 h-5 w-5 -translate-y-1/2 text-slate-400" />
            <input
              ref={inputRef}
              type="text"
              autoFocus
              inputMode={hardwareKeyMode ? 'none' : 'text'}
              value={value}
              onChange={(e) => onChange(e.target.value)}
              onKeyDown={onKeyDown}
              disabled={disabled}
              placeholder={placeholder}
              aria-label={label}
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 pr-3 pl-10 text-sm font-medium text-slate-900 placeholder:text-slate-400 focus:border-blue-600 focus:bg-white focus:outline-none"
            />
          </div>
          <button
            type="button"
            aria-label="摄像头扫码"
            title="调用后置摄像头识别条码/二维码"
            disabled={disabled}
            onClick={() => setCameraOpen(true)}
            className="inline-flex h-11 shrink-0 items-center justify-center rounded-lg border border-slate-300 bg-slate-100 px-3 text-slate-700 active:bg-slate-200 disabled:opacity-50"
          >
            <Camera className="h-5 w-5" />
          </button>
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
              {feedback.type === 'error' && feedback.guidance ? (
                <div className="mt-1 rounded bg-red-700/70 px-2 py-1 text-[11px] font-normal text-red-50">
                  建议：{feedback.guidance}
                </div>
              ) : null}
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

      {errorOverlay && overlayMeta ? (
        <div
          role="alertdialog"
          aria-modal="true"
          aria-label={overlayMeta.ariaLabel}
          data-testid="pda-scan-error-overlay"
          className="fixed inset-0 z-50 flex flex-col justify-between bg-red-700/95 p-5 text-white backdrop-blur-xs"
        >
          <div className="flex items-center justify-between">
            <span className="inline-flex items-center gap-1.5 rounded-full bg-red-900/70 px-3 py-1 text-xs font-bold tracking-wide">
              <AlertTriangle className="h-4 w-4 text-amber-300" />
              {overlayMeta.title}
            </span>
            {errorOverlay.errorCode ? (
              <span className="font-mono text-xs text-red-200">{errorOverlay.errorCode}</span>
            ) : null}
          </div>

          <div className="my-auto space-y-4">
            <div className="flex flex-col items-center text-center">
              <div className="mb-3 flex h-16 w-16 items-center justify-center rounded-full bg-white/15">
                <AlertCircle className="h-10 w-10 text-white" />
              </div>
              <h2 className="text-xl font-extrabold leading-snug">{errorOverlay.message}</h2>
              {errorOverlay.rawValue ? (
                <div className="mt-2 rounded-lg bg-red-900/60 px-3 py-1 font-mono text-xs text-red-100">
                  扫码内容：{errorOverlay.rawValue}
                </div>
              ) : null}
              {errorOverlay.detail ? (
                <p className="mt-2 text-xs text-red-100">{errorOverlay.detail}</p>
              ) : null}
            </div>

            {errorOverlay.guidance ? (
              <div className="rounded-2xl border border-red-400/50 bg-red-950/55 p-4 text-left">
                <div className="text-xs font-bold text-amber-200">现场处理建议</div>
                <p className="mt-1.5 text-sm leading-relaxed text-white">
                  {errorOverlay.guidance}
                </p>
              </div>
            ) : null}
          </div>

          <button
            type="button"
            autoFocus
            onClick={() => onDismissErrorOverlay?.()}
            className="h-13 w-full rounded-2xl bg-white text-base font-extrabold text-red-700 shadow-lg active:bg-red-50"
          >
            {overlayMeta.buttonText}
          </button>
        </div>
      ) : null}
    </>
  );
}
