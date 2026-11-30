import { useCallback, useState } from 'react';
import type { FormDesign } from '@/shared/lowcode';

const MAX_HISTORY_STEPS = 50;

interface HistoryState {
  past: FormDesign[];
  present: FormDesign;
  future: FormDesign[];
}

function cloneDesign(design: FormDesign): FormDesign {
  return JSON.parse(JSON.stringify(design)) as FormDesign;
}

export function useDesignHistory(initialDesign: FormDesign) {
  const [history, setHistory] = useState<HistoryState>(() => ({
    past: [],
    present: cloneDesign(initialDesign),
    future: [],
  }));

  const updateDesign = useCallback(
    (updater: FormDesign | ((prev: FormDesign) => FormDesign)) => {
      setHistory((prev) => {
        const next =
          typeof updater === 'function' ? updater(prev.present) : updater;
        const nextPast = [...prev.past, prev.present].slice(-MAX_HISTORY_STEPS);
        return {
          past: nextPast,
          present: cloneDesign(next),
          future: [],
        };
      });
    },
    [],
  );

  const undo = useCallback(() => {
    setHistory((prev) => {
      if (prev.past.length === 0) return prev;
      const previous = prev.past[prev.past.length - 1];
      const nextPast = prev.past.slice(0, -1);
      return {
        past: nextPast,
        present: previous,
        future: [prev.present, ...prev.future].slice(0, MAX_HISTORY_STEPS),
      };
    });
  }, []);

  const redo = useCallback(() => {
    setHistory((prev) => {
      if (prev.future.length === 0) return prev;
      const next = prev.future[0];
      const nextFuture = prev.future.slice(1);
      return {
        past: [...prev.past, prev.present].slice(-MAX_HISTORY_STEPS),
        present: next,
        future: nextFuture,
      };
    });
  }, []);

  const reset = useCallback((nextDesign: FormDesign) => {
    setHistory({
      past: [],
      present: cloneDesign(nextDesign),
      future: [],
    });
  }, []);

  return {
    design: history.present,
    updateDesign,
    undo,
    redo,
    reset,
    canUndo: history.past.length > 0,
    canRedo: history.future.length > 0,
    historyLength: history.past.length,
  };
}
