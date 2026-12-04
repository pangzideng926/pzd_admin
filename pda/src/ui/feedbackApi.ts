import { create } from 'zustand';

type DialogKind = 'error' | 'confirm' | 'uncertain';

interface FeedbackDialog {
  kind: DialogKind;
  title: string;
  body: string;
  confirmText: string;
  cancelText?: string;
  onConfirm?: () => void;
}

interface FeedbackState {
  toast: string | null;
  dialog: FeedbackDialog | null;
  showToast: (message: string) => void;
  showDialog: (dialog: FeedbackDialog) => void;
  closeDialog: () => void;
  clearToast: () => void;
}

export const useFeedbackStore = create<FeedbackState>((set) => ({
  toast: null,
  dialog: null,
  showToast: (message) => {
    set({ toast: message });
    window.setTimeout(() => {
      set((state) => (state.toast === message ? { toast: null } : state));
    }, 2200);
  },
  showDialog: (dialog) => set({ dialog }),
  closeDialog: () => set({ dialog: null }),
  clearToast: () => set({ toast: null }),
}));

export function toast(message: string) {
  useFeedbackStore.getState().showToast(message);
}

export function toastError(message: string) {
  useFeedbackStore.getState().showToast(message);
}

export function errorDialog(message: string, docNo?: string | null) {
  const body = [message, docNo ? `单号 ${docNo}` : '', '本次未过账'].filter(Boolean).join('\n');
  useFeedbackStore.getState().showDialog({
    kind: 'error',
    title: '提交失败',
    body,
    confirmText: '知道了',
  });
}

export function confirmDialog(body: string, onConfirm: () => void) {
  useFeedbackStore.getState().showDialog({
    kind: 'confirm',
    title: '确认',
    body,
    confirmText: '确定',
    cancelText: '取消',
    onConfirm,
  });
}

export function uncertainDialog(docNo?: string | null) {
  useFeedbackStore.getState().showDialog({
    kind: 'uncertain',
    title: '提交结果待确认',
    body: `网络异常，提交结果待确认，请先返回核实单据状态避免重复过账${docNo ? `\n单号 ${docNo}` : ''}`,
    confirmText: '知道了',
  });
}
