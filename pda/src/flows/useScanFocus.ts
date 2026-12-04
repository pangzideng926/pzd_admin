import { useCallback, useEffect, type RefObject } from 'react';

/** 主扫码框焦点：挂载、步骤切换后回到输入框，有内容时全选以便下一枪覆盖。 */
export function useScanFocus(
  ref: RefObject<HTMLInputElement | null>,
  active = true,
) {
  const focusScan = useCallback(() => {
    const el = ref.current;
    if (!el || el.disabled || !el.isConnected) {
      return;
    }
    try {
      el.focus({ preventScroll: true });
    } catch {
      el.focus();
    }
    if (el.value) {
      el.select();
    }
  }, [ref]);

  useEffect(() => {
    if (!active) {
      return;
    }
    focusScan();
    const timer = window.setTimeout(focusScan, 0);
    return () => window.clearTimeout(timer);
  }, [active, focusScan]);

  return focusScan;
}
