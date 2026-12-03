import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import type { PdaDocumentDetailDto, PdaStocktakeCountItem, PdaTodoDocDto } from '@/core/pdaTypes';

interface StocktakeDraftState {
  selectedPlan: PdaDocumentDetailDto | null;
  isRecount: boolean;
  counts: Record<string, string>;
  activeLineId: string | null;
}

export default function StocktakeWorkPage() {
  const draft = usePdaDraft<StocktakeDraftState>({
    pagePath: '/work/stocktake',
    isEmpty: (d) =>
      !d.selectedPlan &&
      Object.keys(d.counts).length === 0 &&
      !d.isRecount &&
      !d.activeLineId,
  });

  const [plans, setPlans] = useState<PdaTodoDocDto[]>([]);
  const [selectedPlan, setSelectedPlan] = useState<PdaDocumentDetailDto | null>(
    () => draft.initialDraft?.selectedPlan ?? null,
  );
  const [isRecount, setIsRecount] = useState(() => draft.initialDraft?.isRecount ?? false);
  const [counts, setCounts] = useState<Record<string, string>>(
    () => draft.initialDraft?.counts ?? {},
  );
  const [activeLineId, setActiveLineId] = useState<string | null>(
    () => draft.initialDraft?.activeLineId ?? null,
  );

  const submitState = usePdaSubmit({ actionLabel: '盘点录入提交' });

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      selectedPlan,
      isRecount,
      counts,
      activeLineId,
    });
  }, [activeLineId, counts, saveDraft, isRecount, selectedPlan]);

  const loadPlans = useCallback(async (): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos('stk_plan');
      const items = Array.isArray(list) ? list : [];
      setPlans(items);
      return items;
    } catch {
      setPlans([]);
      return [];
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .getTodos('stk_plan')
      .then((list) => {
        if (!cancelled) setPlans(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setPlans([]);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${isRecount}:${selectedPlan?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleClearDraft = () => {
    draft.clearDraft();
    setSelectedPlan(null);
    setIsRecount(false);
    setCounts({});
    setActiveLineId(null);
    scanner.focusInput();
  };

  const handleSelectPlan = useCallback(
    async (plan: PdaTodoDocDto) => {
      try {
        const detail = await pdaApi.getDocument('stk_plan', plan.id);
        setSelectedPlan(detail);
        const nextCounts: Record<string, string> = {};
        for (const line of detail.lines) {
          const existing = isRecount ? line.recountQty : line.firstCountQty;
          if (existing !== undefined && existing !== null) {
            nextCounts[line.id] = String(existing);
          }
        }
        setCounts(nextCounts);
        setActiveLineId(detail.lines[0]?.id ?? null);
        scanner.focusInput();
      } catch (err) {
        scanner.setErrorFeedback(
          err instanceof Error ? err.message : '加载盘点计划失败',
        );
      }
    },
    [isRecount, scanner],
  );

  const handleScanValue = async (value: string) => {
    if (!selectedPlan) {
      const matchedPlan = plans.find(
        (p) => p.docNo.toLowerCase() === value.trim().toLowerCase(),
      );
      if (matchedPlan) {
        await handleSelectPlan(matchedPlan);
        scanner.setSuccessFeedback(`已打开盘点计划 ${matchedPlan.docNo}`);
        return;
      }
      scanner.setErrorFeedback('请先选择已审核盘点计划单（或扫入盘点单号）', {
        rawValue: value,
      });
      return;
    }
    try {
      const res = await pdaApi.resolveScanGet(value);
      if (!res.matched) {
        scanner.setErrorFeedback(res.reason || `未识别盘点编码「${value}」`, {
          errorCode: res.errorCode ?? 'unknown',
          guidance: res.guidance ?? undefined,
          rawValue: value,
        });
        return;
      }
      const matId = res.barcode?.materialId ?? res.material?.id;
      const locId = res.location?.id ?? res.barcode?.locationId;
      const lotNo = res.barcode?.lotNo;

      const matchedLine = selectedPlan.lines.find((line) => {
        if (matId && line.materialId !== matId) return false;
        if (locId && line.locationId && line.locationId !== locId) return false;
        if (lotNo && line.lotNo && line.lotNo !== lotNo) return false;
        return true;
      });

      if (!matchedLine) {
        scanner.setErrorFeedback('未在当前盘点计划单中找到匹配物料/库位行', {
          errorCode: 'material_mismatch',
          rawValue: value,
        });
        return;
      }

      setActiveLineId(matchedLine.id);
      scanner.setSuccessFeedback(
        `已定位行 #${matchedLine.sort}：${matchedLine.materialCode || matchedLine.materialId}`,
        `账面数量 ${matchedLine.bookQty ?? matchedLine.qty}`,
      );
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '盘点扫码定位失败', {
        rawValue: value,
      });
    }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });

  const handleSubmit = () => {
    if (!selectedPlan) return;

    const items: PdaStocktakeCountItem[] = selectedPlan.lines
      .filter((line) => counts[line.id] !== undefined && counts[line.id] !== '')
      .map((line) => {
        const val = Number(counts[line.id]);
        return {
          lineId: line.id,
          firstCountQty: isRecount ? undefined : val,
          recountQty: isRecount ? val : undefined,
        };
      });

    if (items.length === 0) {
      scanner.setErrorFeedback('请至少录入一行的盘点实盘数量');
      return;
    }

    const submittedPlanDocNo = selectedPlan.docNo;
    void submitState.submit(async (key) => {
      const submittedPlanId = selectedPlan.id;
      const res = await pdaApi.submitStocktakeCount(
        submittedPlanId,
        {
          ...(selectedPlan.version !== undefined ? { expectedVersion: selectedPlan.version } : {}),
          lines: items,
          submit: true,
        },
        key,
      );
      draft.clearDraft();
      const nextPlans = await loadPlans();
      if (!nextPlans.some((p) => p.id === submittedPlanId)) {
        setSelectedPlan(null);
        setCounts({});
        setActiveLineId(null);
      }
      scanner.focusInput();
      return res;
    }, `盘点提交 (${submittedPlanDocNo})`);
  };

  return (
    <PdaShell title="盘点扫码录入">
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning}
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
        placeholder={
          selectedPlan
            ? '扫条码 / 物料 / 库位快速定位盘点行'
            : '扫描盘点计划单号快速打开'
        }
      />

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between text-xs font-bold text-slate-700">
          <span>已审核盘点计划单（{plans.length}）</span>
          <button
            type="button"
            onClick={() => void loadPlans()}
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-amber-700 hover:bg-amber-50"
          >
            刷新
          </button>
        </div>

        {plans.length === 0 ? (
          <div className="py-2 text-center text-xs text-slate-400">暂无待盘点计划单</div>
        ) : (
          <div className="max-h-36 space-y-1.5 overflow-y-auto">
            {plans.map((p) => (
              <button
                key={p.id}
                type="button"
                onClick={() => void handleSelectPlan(p)}
                className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                  selectedPlan?.id === p.id
                    ? 'border-amber-600 bg-amber-50'
                    : 'border-slate-200 bg-slate-50'
                }`}
              >
                <div>
                  <div className="font-mono font-bold">{p.docNo}</div>
                  <div className="text-[11px] text-slate-500">
                    仓库 {p.warehouseName || p.warehouseId || '-'} · {p.linesCount ?? '-'} 行
                  </div>
                </div>
                <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold">
                  {selectedPlan?.id === p.id ? '已选' : '选择'}
                </span>
              </button>
            ))}
          </div>
        )}
      </div>

      {selectedPlan ? (
        <>
          <div className="grid grid-cols-2 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
            <button
              type="button"
              onClick={() => {
                setIsRecount(false);
                scanner.focusInput();
              }}
              className={`h-10 rounded-lg text-xs font-bold ${
                !isRecount ? 'bg-amber-600 text-white' : 'bg-slate-100 text-slate-700'
              }`}
            >
              初盘录入
            </button>
            <button
              type="button"
              onClick={() => {
                setIsRecount(true);
                scanner.focusInput();
              }}
              className={`h-10 rounded-lg text-xs font-bold ${
                isRecount ? 'bg-amber-600 text-white' : 'bg-slate-100 text-slate-700'
              }`}
            >
              复盘录入
            </button>
          </div>

          <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="text-xs font-bold text-slate-700">
              盘点明细（{selectedPlan.lines.length} 行）
            </div>
            <div className="space-y-2">
              {selectedPlan.lines.map((line) => {
                const isFocused = activeLineId === line.id;
                return (
                  <div
                    key={line.id}
                    className={`rounded-lg border p-2.5 text-xs ${
                      isFocused
                        ? 'border-amber-500 bg-amber-50/70'
                        : 'border-slate-200 bg-slate-50'
                    }`}
                  >
                    <div className="flex items-center justify-between font-bold text-slate-900">
                      <span>
                        #{line.sort} {line.materialCode || line.materialId} · {line.materialName || '物料'}
                      </span>
                      <span className="font-mono tabular-nums text-slate-600">
                        账面：{line.bookQty ?? line.qty}
                      </span>
                    </div>
                    <div className="mt-1 text-[11px] text-slate-500">
                      库位：{line.locationCode || line.locationId || '-'} · 批次：{line.lotNo || '无'}
                    </div>
                    <div className="mt-2 flex items-center gap-2">
                      <label className="shrink-0 font-semibold text-slate-700">
                        {isRecount ? '复盘数' : '初盘数'}：
                      </label>
                      <input
                        type="number"
                        aria-label={`行 ${line.sort} ${isRecount ? '复盘数' : '初盘数'}`}
                        value={counts[line.id] ?? ''}
                        onChange={(e) =>
                          setCounts((prev) => ({ ...prev, [line.id]: e.target.value }))
                        }
                        onBlur={scanner.focusInputIfNotEditing}
                        placeholder="请输入实盘数量"
                        className="h-10 flex-1 rounded-lg border border-slate-300 bg-white px-2.5 font-mono text-sm font-bold"
                      />
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        </>
      ) : null}

      <PdaSubmitFooter
        label="提交盘点并生成差异单"
        status={submitState.status}
        isLocked={submitState.isLocked}
        error={submitState.error}
        queryMessage={submitState.queryMessage}
        notFoundConfirmed={submitState.notFoundConfirmed}
        confirmedFromQuery={submitState.confirmedFromQuery}
        disabled={!selectedPlan}
        onSubmit={handleSubmit}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
        docNo={submitState.docNo}
      />
    </PdaShell>
  );
}
