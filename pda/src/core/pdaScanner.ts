import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { playScanFeedback, resolveScanErrorGuidance } from './pdaFeedback';

export type ScanSource = 'hid' | 'broadcast' | 'manual' | 'camera';

export interface ScanFeedback {
  type: 'success' | 'error' | 'info';
  message: string;
  detail?: string;
  guidance?: string;
  errorCode?: string;
  rawValue?: string;
  timestamp?: number;
}

export interface ErrorFeedbackOptions {
  detail?: string;
  guidance?: string;
  errorCode?: string;
  rawValue?: string;
  showOverlay?: boolean;
}

export interface UsePdaScannerOptions {
  onScan: (value: string, source: ScanSource) => void | Promise<void>;
  debounceMs?: number;
  enabled?: boolean;
  autoFocus?: boolean;
  refocusKey?: string | number | boolean;
}

declare global {
  interface Window {
    __pdaTriggerScan?: (value: string) => void;
  }
}

const activeScanListeners = new Set<(value: string) => void>();

function installGlobalBridge() {
  if (typeof window === 'undefined') {
    return;
  }
  window.__pdaTriggerScan = (value: string) => {
    const listeners = Array.from(activeScanListeners);
    const latest = listeners[listeners.length - 1];
    if (latest) {
      latest(value);
    }
  };
}

function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) {
    return false;
  }
  const tag = target.tagName.toLowerCase();
  return (
    tag === 'input' ||
    tag === 'textarea' ||
    tag === 'select' ||
    target.isContentEditable
  );
}

/**
 * 统一 PDA 扫码 Hook：
 * 1) 作业页挂载与交互后自动聚焦扫码框，保持扫码枪随时录入；
 * 2) HID 键盘楔快速连扫（Enter 提交 + 去抖）；
 * 3) Android DataWedge Broadcast / Capacitor Bridge & 摄像头备用扫码；
 * 4) 成功/失败差异化声光震动与全屏错误引导。
 */
export function usePdaScanner(options: UsePdaScannerOptions) {
  const {
    onScan,
    debounceMs = 150,
    enabled = true,
    autoFocus = true,
    refocusKey,
  } = options;
  const [inputValue, setInputValue] = useState('');
  const [scanning, setScanning] = useState(false);
  const [feedback, setFeedback] = useState<ScanFeedback | null>(null);
  const [errorOverlay, setErrorOverlay] = useState<ScanFeedback | null>(null);
  const inputRef = useRef<HTMLInputElement | null>(null);

  const onScanRef = useRef(onScan);
  useEffect(() => {
    onScanRef.current = onScan;
  }, [onScan]);

  const lastScanRef = useRef<{ value: string; time: number }>({ value: '', time: 0 });
  const hidBufferRef = useRef<{ chars: string; lastKeyAt: number }>({ chars: '', lastKeyAt: 0 });

  const focusInput = useCallback(() => {
    if (!enabled || !autoFocus) {
      return;
    }
    const focusNow = () => {
      const el = inputRef.current;
      if (el && !el.disabled) {
        try {
          el.focus({ preventScroll: true });
        } catch {
          el.focus();
        }
      }
    };
    focusNow();
    if (typeof window !== 'undefined') {
      window.setTimeout(focusNow, 0);
    }
  }, [autoFocus, enabled]);

  useEffect(() => {
    if (!enabled || !autoFocus) {
      return;
    }
    focusInput();
  }, [enabled, autoFocus, refocusKey, focusInput]);

  const triggerScan = useCallback(
    async (rawValue: string, source: ScanSource = 'manual') => {
      const normalized = rawValue.trim();
      if (!normalized || !enabled) {
        return;
      }

      const now = Date.now();
      if (
        debounceMs > 0 &&
        lastScanRef.current.value === normalized &&
        now - lastScanRef.current.time < debounceMs
      ) {
        return;
      }

      lastScanRef.current = { value: normalized, time: now };
      setErrorOverlay(null);
      setScanning(true);
      try {
        await onScanRef.current(normalized, source);
      } finally {
        setScanning(false);
        focusInput();
      }
    },
    [debounceMs, enabled, focusInput],
  );

  useEffect(() => {
    if (!enabled || typeof window === 'undefined') {
      return;
    }

    const broadcastHandler = (val: string) => {
      void triggerScan(val, 'broadcast');
    };

    activeScanListeners.add(broadcastHandler);
    installGlobalBridge();

    const handleCustomEvent = (evt: Event) => {
      const customEvt = evt as CustomEvent<
        string | { value?: string; code?: string; barcode?: string }
      >;
      const detail = customEvt.detail;
      let extracted = '';
      if (typeof detail === 'string') {
        extracted = detail;
      } else if (detail && typeof detail === 'object') {
        extracted = detail.value ?? detail.code ?? detail.barcode ?? '';
      }
      if (extracted.trim()) {
        void triggerScan(extracted, 'broadcast');
      }
    };

    const handleWindowKeyDown = (evt: globalThis.KeyboardEvent) => {
      if (evt.ctrlKey || evt.altKey || evt.metaKey) {
        return;
      }
      if (isEditableTarget(evt.target)) {
        return;
      }

      const now = Date.now();
      if (evt.key === 'Enter') {
        const buffered = hidBufferRef.current.chars.trim();
        hidBufferRef.current = { chars: '', lastKeyAt: 0 };
        if (buffered.length >= 2) {
          evt.preventDefault();
          void triggerScan(buffered, 'hid');
        }
        return;
      }

      if (evt.key.length === 1) {
        const withinWedgeWindow = now - hidBufferRef.current.lastKeyAt <= 120;
        hidBufferRef.current = {
          chars: withinWedgeWindow ? hidBufferRef.current.chars + evt.key : evt.key,
          lastKeyAt: now,
        };
      }
    };

    window.addEventListener('pda-scan', handleCustomEvent);
    window.addEventListener('keydown', handleWindowKeyDown);

    return () => {
      activeScanListeners.delete(broadcastHandler);
      window.removeEventListener('pda-scan', handleCustomEvent);
      window.removeEventListener('keydown', handleWindowKeyDown);
      if (activeScanListeners.size === 0) {
        delete window.__pdaTriggerScan;
      } else {
        installGlobalBridge();
      }
    };
  }, [enabled, triggerScan]);

  const handleInputKeyDown = useCallback(
    (evt: KeyboardEvent<HTMLInputElement>) => {
      if (evt.key === 'Enter') {
        evt.preventDefault();
        const val = inputValue.trim();
        if (val) {
          setInputValue('');
          void triggerScan(val, 'hid');
        }
      }
    },
    [inputValue, triggerScan],
  );

  const submitManual = useCallback(() => {
    const val = inputValue.trim();
    if (!val) {
      return;
    }
    setInputValue('');
    void triggerScan(val, 'manual');
  }, [inputValue, triggerScan]);

  const submitCameraScan = useCallback(
    (val: string) => {
      const trimmed = val.trim();
      if (!trimmed) {
        return;
      }
      void triggerScan(trimmed, 'camera');
    },
    [triggerScan],
  );

  const setSuccessFeedback = useCallback((message: string, detail?: string) => {
    const payload: ScanFeedback = {
      type: 'success',
      message,
      detail,
      timestamp: Date.now(),
    };
    setErrorOverlay(null);
    setFeedback(payload);
    playScanFeedback('success');
  }, []);

  const setErrorFeedback = useCallback(
    (message: string, detailOrOpts?: string | ErrorFeedbackOptions) => {
      const opts: ErrorFeedbackOptions =
        typeof detailOrOpts === 'string'
          ? { detail: detailOrOpts }
          : (detailOrOpts ?? {});
      const guidance =
        opts.guidance?.trim() || resolveScanErrorGuidance(opts.errorCode, message);
      const payload: ScanFeedback = {
        type: 'error',
        message,
        detail: opts.detail,
        guidance,
        errorCode: opts.errorCode,
        rawValue: opts.rawValue,
        timestamp: Date.now(),
      };
      setFeedback(payload);
      if (opts.showOverlay !== false) {
        setErrorOverlay(payload);
      }
      playScanFeedback('error');
    },
    [],
  );

  const dismissErrorOverlay = useCallback(() => {
    setErrorOverlay(null);
    focusInput();
  }, [focusInput]);

  const clearFeedback = useCallback(() => {
    setFeedback(null);
    setErrorOverlay(null);
  }, []);

  return {
    inputRef,
    inputValue,
    setInputValue,
    scanning,
    feedback,
    errorOverlay,
    setFeedback,
    setSuccessFeedback,
    setErrorFeedback,
    dismissErrorOverlay,
    clearFeedback,
    focusInput,
    handleInputKeyDown,
    submitManual,
    submitCameraScan,
    triggerScan,
  };
}
