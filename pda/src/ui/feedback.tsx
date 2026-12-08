import { useEffect } from 'react';
import { useFeedbackStore } from './feedbackApi';

function focusScanInput() {
  window.setTimeout(() => {
    const scan = document.querySelector<HTMLInputElement>('[data-pda-scan-input]');
    if (scan && !scan.disabled && scan.isConnected) {
      scan.focus();
    }
  }, 0);
}

export function FeedbackHost() {
  const toastText = useFeedbackStore((s) => s.toast);
  const dialog = useFeedbackStore((s) => s.dialog);
  const closeDialog = useFeedbackStore((s) => s.closeDialog);
  useEffect(() => {
    if (!dialog) {
      return;
    }
    return () => {
      focusScanInput();
    };
  }, [dialog]);
  return (
    <>
      {toastText ? (
        <div className="pointer-events-none fixed top-16 left-1/2 z-[70] -translate-x-1/2 rounded-pda bg-[rgba(37,45,58,0.94)] px-4 py-2 text-sm whitespace-nowrap text-white">
          {toastText}
        </div>
      ) : null}
      {dialog ? (
        <div className="fixed inset-0 z-[80] flex items-center justify-center bg-black/45 px-7">
          <div role="dialog" aria-modal="true" aria-label={dialog.title} data-testid="pda-feedback-dialog" className="w-full max-w-[360px] overflow-hidden rounded-xl bg-white text-center">
            <h3 className="px-4 pt-5 pb-2 text-[17px]">{dialog.title}</h3>
            <p className="px-5 pb-4 text-left text-sm leading-relaxed whitespace-pre-wrap text-pda-body">{dialog.body}</p>
            <div className="flex border-t border-[#eee]">
              {dialog.cancelText ? (
                <button type="button" className="h-[50px] flex-1 text-base" onClick={closeDialog}>
                  {dialog.cancelText}
                </button>
              ) : null}
              <button
                type="button"
                className="h-[50px] flex-1 border-l border-[#eee] text-base font-semibold text-pda-primary"
                onClick={() => {
                  dialog.onConfirm?.();
                  closeDialog();
                }}
              >
                {dialog.confirmText}
              </button>
            </div>
          </div>
        </div>
      ) : null}
    </>
  );
}
