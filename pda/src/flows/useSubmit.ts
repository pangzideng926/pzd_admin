import { usePdaSubmit, type PdaSubmitPhase } from '@/core/pdaSubmitGuard';

export type { PdaSubmitPhase };

/**
 * 写操作提交：幂等键、按钮锁定、超时不自动重发。
 * 实现复用已验收的 usePdaSubmit。
 */
export function useSubmit<T = unknown>(actionLabel: string) {
  return usePdaSubmit<T>({ actionLabel });
}
