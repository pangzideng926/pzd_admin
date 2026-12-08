import { useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { flushSync } from 'react-dom';
import {
  inferErrorFeedbackCategory,
  playScanFeedback,
  resolveScanErrorGuidance,
  type ErrorFeedbackCategory,
} from './pdaFeedback';

export type ScanSource = 'hid' | 'broadcast' | 'manual' | 'camera';

export interface ScanFeedback {
  type: 'success' | 'error' | 'info';
  message: string;
  detail?: string;
  guidance?: string;
  errorCode?: string;
  rawValue?: string;
  category?: ErrorFeedbackCategory;
  timestamp?: number;
}

export interface ErrorFeedbackOptions {
  detail?: string;
  guidance?: string;
  errorCode?: string;
  rawValue?: string;
  showOverlay?: boolean;
  category?: ErrorFeedbackCategory;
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

function isFormInputOrTextarea(
  target: EventTarget | null,
): target is HTMLInputElement | HTMLTextAreaElement {
  return target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement;
}

function isNumberInput(target: HTMLInputElement | HTMLTextAreaElement): boolean {
  return target instanceof HTMLInputElement && target.type.toLowerCase() === 'number';
}

function isLegalNumberChar(
  key: string,
  currentValue: string,
  withinBurst: boolean,
): boolean {
  if (/^[0-9]$/.test(key)) {
    return true;
  }
  if (key === '.') {
    return !withinBurst && !currentValue.includes('.');
  }
  if (key === '-') {
    return !withinBurst && currentValue === '';
  }
  return false;
}

function restoreInputValue(
  el: HTMLInputElement | HTMLTextAreaElement,
  preBurstValue: string,
) {
  const proto =
    el instanceof HTMLTextAreaElement
      ? HTMLTextAreaElement.prototype
      : HTMLInputElement.prototype;
  const nativeSetter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
  if (nativeSetter) {
    nativeSetter.call(el, preBurstValue);
  } else {
    el.value = preBurstValue;
  }
  el.dispatchEvent(new Event('input', { bubbles: true }));
}

const MODIFIER_ONLY_KEYS = new Set([
  'Shift',
  'Control',
  'Alt',
  'Meta',
  'CapsLock',
  'NumLock',
  'ScrollLock',
]);

interface InputBurstState {
  target: HTMLInputElement | HTMLTextAreaElement | null;
  preBurstValue: string;
  chars: string;
  lastKeyAt: number;
  interceptedNonNumeric: boolean;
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
    debounceMs = 20,
    enabled = true,
    autoFocus = true,
    refocusKey,
  } = options;
  const [inputValue, setInputValueState] = useState('');
  const [scanning, setScanning] = useState(false);
  const [feedback, setFeedback] = useState<ScanFeedback | null>(null);
  const [errorOverlay, setErrorOverlay] = useState<ScanFeedback | null>(null);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const setInputValue = useCallback((next: string) => {
    setInputValueState(next);
    const el = inputRef.current;
    if (el && el.value !== next) {
      el.value = next;
    }
  }, []);

  const onScanRef = useRef(onScan);
  useLayoutEffect(() => {
    onScanRef.current = onScan;
  });
  const scanQueueRef = useRef(Promise.resolve());

  const lastScanRef = useRef<{ value: string; time: number }>({ value: '', time: 0 });
  const hidBufferRef = useRef<{ chars: string; lastKeyAt: number }>({ chars: '', lastKeyAt: 0 });
  const inputBurstRef = useRef<InputBurstState>({
    target: null,
    preBurstValue: '',
    chars: '',
    lastKeyAt: 0,
    interceptedNonNumeric: false,
  });

  const focusInput = useCallback(() => {
    if (!enabled || !autoFocus) {
      return;
    }
    const focusNow = () => {
      if (document.querySelector('[role="dialog"]')) {
        return;
      }
      const el = inputRef.current;
      if (el && !el.disabled && el.isConnected) {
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

  const focusInputIfNotEditing = useCallback(() => {
    if (!enabled || !autoFocus || typeof window === 'undefined') {
      return;
    }
    window.setTimeout(() => {
      if (document.querySelector('[role="dialog"]')) {
        return;
      }
      const active = document.activeElement;
      if (active && active !== inputRef.current && isEditableTarget(active)) {
        return;
      }
      const el = inputRef.current;
      if (el && !el.disabled && el.isConnected) {
        try {
          el.focus({ preventScroll: true });
        } catch {
          el.focus();
        }
      }
    }, 0);
  }, [autoFocus, enabled]);

  useEffect(() => {
    if (!enabled || !autoFocus) {
      return;
    }
    focusInput();
  }, [enabled, autoFocus, refocusKey, focusInput]);

  const triggerScan = useCallback(
    (rawValue: string, source: ScanSource = 'manual') => {
      const requestedAt = Date.now();
      const run = async () => {
        const normalized = rawValue.trim();
        if (!normalized || !enabled) {
          return;
        }

        if (
          debounceMs > 0 &&
          lastScanRef.current.value === normalized &&
          requestedAt - lastScanRef.current.time < debounceMs
        ) {
          return;
        }

        lastScanRef.current = { value: normalized, time: requestedAt };
        setErrorOverlay(null);
        setScanning(true);
        try {
          await onScanRef.current(normalized, source);
          // 等这一笔写入列表后再收下一条，避免 30ms 连扫互相覆盖。
          flushSync(() => {
            setScanning((current) => current);
          });
        } finally {
          setScanning(false);
          focusInput();
        }
      };
      const queued = scanQueueRef.current.then(run, run);
      scanQueueRef.current = queued.then(
        () => undefined,
        () => undefined,
      );
      return queued;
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

      if (MODIFIER_ONLY_KEYS.has(evt.key)) {
        return;
      }

      // 弹层打开时扫码枪应打进弹层里的输入框，不能落到背后的扫码框。
      if (document.querySelector('[role="dialog"]')) {
        return;
      }

      if (evt.target === inputRef.current) {
        return;
      }

      const now = Date.now();

      if (isFormInputOrTextarea(evt.target)) {
        const target = evt.target;
        if (target.readOnly || target.disabled) {
          return;
        }
        const state = inputBurstRef.current;

        if (evt.key === 'Enter') {
          const withinEnterWindow =
            state.target === target &&
            state.chars.length > 0 &&
            now - state.lastKeyAt <= 80;
          const isHidBurst =
            withinEnterWindow &&
            (state.chars.length >= 4 ||
              (state.interceptedNonNumeric && state.chars.length >= 2));
          const code = state.chars.trim();
          const preBurstValue = state.preBurstValue;
          inputBurstRef.current = {
            target: null,
            preBurstValue: '',
            chars: '',
            lastKeyAt: 0,
            interceptedNonNumeric: false,
          };

          if (isHidBurst && code) {
            evt.preventDefault();
            evt.stopPropagation();
            restoreInputValue(target, preBurstValue);
            target.blur();
            void triggerScan(code, 'hid');
            return;
          }

          if (isNumberInput(target)) {
            evt.preventDefault();
            target.blur();
            focusInput();
          }
          return;
        }

        if (evt.key.length === 1) {
          const isFreshStart =
            state.target !== target ||
            state.chars.length === 0 ||
            now - state.lastKeyAt > 80 ||
            now - state.lastKeyAt > 55;
          if (isFreshStart) {
            state.target = target;
            state.preBurstValue = target.value;
            state.chars = '';
            state.interceptedNonNumeric = false;
          }
          const withinBurst = !isFreshStart;

          if (isNumberInput(target)) {
            if (
              state.interceptedNonNumeric ||
              !isLegalNumberChar(evt.key, target.value, withinBurst)
            ) {
              evt.preventDefault();
              state.interceptedNonNumeric = true;
            }
          }

          state.chars += evt.key;
          state.lastKeyAt = now;
          return;
        }

        inputBurstRef.current = {
          target: null,
          preBurstValue: '',
          chars: '',
          lastKeyAt: 0,
          interceptedNonNumeric: false,
        };
        return;
      }

      if (isEditableTarget(evt.target)) {
        return;
      }

      if (evt.key === 'Enter') {
        const buffered = hidBufferRef.current.chars.trim();
        hidBufferRef.current = { chars: '', lastKeyAt: 0 };
        if (buffered.length >= 2) {
          evt.preventDefault();
          evt.stopPropagation();
          void triggerScan(buffered, 'hid');
        }
        return;
      }

      if (evt.key.length === 1) {
        const withinWedgeWindow = now - hidBufferRef.current.lastKeyAt <= 80;
        hidBufferRef.current = {
          chars: withinWedgeWindow ? hidBufferRef.current.chars + evt.key : evt.key,
          lastKeyAt: now,
        };
      }
    };

    window.addEventListener('pda-scan', handleCustomEvent);
    window.addEventListener('keydown', handleWindowKeyDown, true);

    return () => {
      activeScanListeners.delete(broadcastHandler);
      window.removeEventListener('pda-scan', handleCustomEvent);
      window.removeEventListener('keydown', handleWindowKeyDown, true);
      if (activeScanListeners.size === 0) {
        delete window.__pdaTriggerScan;
      } else {
        installGlobalBridge();
      }
    };
  }, [enabled, focusInput, triggerScan]);

  const handleInputKeyDown = useCallback(
    (evt: KeyboardEvent<HTMLInputElement>) => {
      if (evt.key === 'Enter') {
        evt.preventDefault();
        const el = evt.currentTarget;
        const val = (el.value || inputValue).replace(/[\r\n]/g, '').trim();
        el.value = '';
        setInputValue('');
        if (val) {
          void triggerScan(val, 'hid');
        }
      }
    },
    [inputValue, setInputValue, triggerScan],
  );

  const submitManual = useCallback(() => {
    const val = inputValue.trim();
    if (!val) {
      return;
    }
    setInputValue('');
    void triggerScan(val, 'manual');
  }, [inputValue, setInputValue, triggerScan]);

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
      const hasRawValue = Boolean(opts.rawValue?.trim());
      const resolvedCategory = inferErrorFeedbackCategory(
        opts.errorCode,
        message,
        opts.category,
        hasRawValue,
        Boolean(opts.guidance?.trim()),
      );
      const guidance =
        opts.guidance?.trim() ||
        resolveScanErrorGuidance(
          opts.errorCode,
          message,
          resolvedCategory,
          hasRawValue,
        );
      const payload: ScanFeedback = {
        type: 'error',
        message,
        detail: opts.detail,
        guidance,
        errorCode: opts.errorCode,
        rawValue: opts.rawValue,
        category: resolvedCategory,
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
    focusInputIfNotEditing,
    handleInputKeyDown,
    submitManual,
    submitCameraScan,
    triggerScan,
  };
}
