import { useCallback, useState } from 'react';
import { createIdempotencyKey } from '@/core/pdaSubmitGuard';

export type DocFlowStep = 'orders' | 'scan' | 'manual' | 'result';

export interface DocFlowResult {
  docNo: string;
  title?: string;
  summary?: string;
  rows?: Array<{ label: string; value: string }>;
}

/**
 * 选单 → 扫码或填写 → 结果。失败停在当前步，已录数据由调用方保留。
 */
export function useDocFlow(initial: DocFlowStep = 'orders') {
  const [step, setStep] = useState<DocFlowStep>(initial);
  const [selectedDocNos, setSelectedDocNos] = useState<string[]>([]);
  const [result, setResult] = useState<DocFlowResult | null>(null);
  const [submitKey, setSubmitKey] = useState(() => createIdempotencyKey());

  const goOrders = useCallback(() => {
    setStep('orders');
  }, []);

  const goScan = useCallback(() => {
    if (selectedDocNos.length === 0) {
      return false;
    }
    setStep('scan');
    return true;
  }, [selectedDocNos.length]);

  const goManual = useCallback(() => {
    if (selectedDocNos.length === 0) {
      return false;
    }
    setStep('manual');
    return true;
  }, [selectedDocNos.length]);

  const finish = useCallback((next: DocFlowResult) => {
    setResult(next);
    setStep('result');
  }, []);

  const reset = useCallback(() => {
    setStep('orders');
    setSelectedDocNos([]);
    setResult(null);
    setSubmitKey(createIdempotencyKey());
  }, []);

  const continueWork = useCallback(() => {
    setResult(null);
    setSelectedDocNos([]);
    setSubmitKey(createIdempotencyKey());
    setStep('orders');
  }, []);

  return {
    step,
    setStep,
    selectedDocNos,
    setSelectedDocNos,
    result,
    submitKey,
    goOrders,
    goScan,
    goManual,
    finish,
    reset,
    continueWork,
    canEnter: selectedDocNos.length > 0,
  };
}
