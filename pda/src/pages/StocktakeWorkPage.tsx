import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import { useOpenQueriedDoc } from '@/flows/useOpenQueriedDoc';
import type {
  PdaCommandResponseDto,
  PdaDocLineDto,
  PdaDocumentDetailDto,
  PdaStocktakeCountItem,
  PdaStocktakeCountRequest,
  PdaStocktakeCountResultDto,
  PdaTodoDocDto,
} from '@/core/pdaTypes';

const DIFF_REASON_PRESETS = ['账实不符', '损耗/破损', '漏记单据', '库位串货'] as const;

interface PendingDiffDocState {
  id: string;
  docNo: string;
  sourceDocNo?: string | null;
  version?: number;
  diffReason: string;
  auditedDocNo?: string | null;
}

interface StocktakeDraftState {
  selectedPlan: PdaDocumentDetailDto | null;
  isRecount: boolean;
  counts: Record<string, string>;
  activeLineId: string | null;
  manualBlindMode?: boolean;
  headerDiffReason?: string;
  lineDiffReasons?: Record<string, string>;
}

function readExtraFieldString(
  extra: Record<string, unknown> | undefined,
  keys: readonly string[],
): string | null {
  if (!extra) return null;
  for (const key of keys) {
    const val = extra[key];
    if (typeof val === 'string' && val.trim()) {
      return val.trim();
    }
    if (typeof val === 'number' && Number.isFinite(val)) {
      return String(val);
    }
  }
  return null;
}

function extractStocktakeDiffInfo(
  res: PdaCommandResponseDto<PdaStocktakeCountResultDto>,
): { diffDocId: string; diffDocNo: string } | null {
  const dataObj = res.data as Record<string, unknown> | undefined;
  const resultObj = res.result as Record<string, unknown> | undefined;
  const dataDoc = (dataObj?.document ?? res.document) as PdaDocumentDetailDto | undefined;

  const rawId =
    res.diffDocId ??
    (dataObj?.diffDocId as string | number | null | undefined) ??
    (resultObj?.diffDocId as string | number | null | undefined) ??
    readExtraFieldString(dataDoc?.extraFields, ['diff_doc_id', 'diffDocId']);

  if (rawId === undefined || rawId === null || String(rawId).trim() === '') {
    return null;
  }

  const diffDocId = String(rawId).trim();
  const rawNo =
    res.diffDocNo ??
    (dataObj?.diffDocNo as string | null | undefined) ??
    (resultObj?.diffDocNo as string | null | undefined) ??
    readExtraFieldString(dataDoc?.extraFields, ['diff_doc_no', 'diffDocNo']) ??
    res.docNo ??
    `STK-DIFF-${diffDocId}`;

  return {
    diffDocId,
    diffDocNo: String(rawNo).trim(),
  };
}

function findMatchingPlanLine(
  lines: readonly PdaDocLineDto[],
  matId?: string | null,
  locId?: string | null,
  lotNo?: string | null,
): PdaDocLineDto | undefined {
  const candidates = lines.filter((line) => {
    if (matId && line.materialId !== matId) return false;
    if (locId && line.locationId && line.locationId !== locId) return false;
    if (lotNo && line.lotNo && line.lotNo !== lotNo) return false;
    return true;
  });
  if (candidates.length === 0) return undefined;

  return (
    candidates.find(
      (line) =>
        (!locId || line.locationId === locId) && (!lotNo || line.lotNo === lotNo),
    ) ??
    candidates.find((line) => !locId || line.locationId === locId) ??
    candidates[0]
  );
}

export default function StocktakeWorkPage() {
  const params = usePdaAuthStore((s) => s.params);
  const systemBlindCount = Boolean(params?.stocktakeBlindCount);

  const draft = usePdaDraft<StocktakeDraftState>({
    pagePath: '/work/stocktake',
    isEmpty: (d) =>
      !d.selectedPlan &&
      Object.keys(d.counts).length === 0 &&
      !d.isRecount &&
      !d.activeLineId &&
      !d.manualBlindMode &&
      !d.headerDiffReason &&
      Object.keys(d.lineDiffReasons ?? {}).length === 0,
  });

  const [plans, setPlans] = useState<PdaTodoDocDto[]>([]);
  const [diffDocs, setDiffDocs] = useState<PdaTodoDocDto[]>([]);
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
  const [manualBlindMode, setManualBlindMode] = useState<boolean>(
    () => draft.initialDraft?.manualBlindMode ?? false,
  );
  const [headerDiffReason, setHeaderDiffReason] = useState<string>(
    () => draft.initialDraft?.headerDiffReason ?? '',
  );
  const [lineDiffReasons, setLineDiffReasons] = useState<Record<string, string>>(
    () => draft.initialDraft?.lineDiffReasons ?? {},
  );
  const [pendingDiffDoc, setPendingDiffDoc] = useState<PendingDiffDocState | null>(null);
  const [auditDiffReason, setAuditDiffReason] = useState<string>('');

  const isBlindMode = systemBlindCount || manualBlindMode;
  const countsRef = useRef<Record<string, string>>(counts);

  useEffect(() => {
    countsRef.current = counts;
  }, [counts]);

  const submitState = usePdaSubmit({ actionLabel: '盘点录入提交' });
  const auditSubmitState = usePdaSubmit({ actionLabel: '盘点差异单审核' });
  const enqueueOffline = usePdaOfflineQueueStore((s) => s.enqueue);

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      selectedPlan,
      isRecount,
      counts,
      activeLineId,
      manualBlindMode,
      headerDiffReason,
      lineDiffReasons,
    });
  }, [
    activeLineId,
    counts,
    headerDiffReason,
    isRecount,
    lineDiffReasons,
    manualBlindMode,
    saveDraft,
    selectedPlan,
  ]);

  const loadPlansAndDiffs = useCallback(async (): Promise<{
    plans: PdaTodoDocDto[];
    diffs: PdaTodoDocDto[];
  }> => {
    const [planList, diffList] = await Promise.all([
      pdaApi.getTodos('stk_plan').catch(() => []),
      pdaApi.getTodos('stk_diff').catch(() => []),
    ]);
    const nextPlans = (Array.isArray(planList) ? planList : []).filter(
      (p) => !p.docType || p.docType === 'stk_plan',
    );
    const nextDiffs = (Array.isArray(diffList) ? diffList : []).filter(
      (d) => !d.docType || d.docType === 'stk_diff',
    );
    setPlans(nextPlans);
    setDiffDocs(nextDiffs);
    return { plans: nextPlans, diffs: nextDiffs };
  }, []);

  useEffect(() => {
    let cancelled = false;
    Promise.all([
      pdaApi.getTodos('stk_plan').catch(() => []),
      pdaApi.getTodos('stk_diff').catch(() => []),
    ]).then(([planList, diffList]) => {
      if (!cancelled) {
        setPlans(
          (Array.isArray(planList) ? planList : []).filter(
            (p) => !p.docType || p.docType === 'stk_plan',
          ),
        );
        setDiffDocs(
          (Array.isArray(diffList) ? diffList : []).filter(
            (d) => !d.docType || d.docType === 'stk_diff',
          ),
        );
      }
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
    countsRef.current = {};
    setActiveLineId(null);
    setManualBlindMode(false);
    setHeaderDiffReason('');
    setLineDiffReasons({});
    scanner.focusInput();
  };

  const handleSelectPlan = useCallback(
    async (plan: PdaTodoDocDto) => {
      try {
        const detail = await pdaApi.getDocument('stk_plan', plan.id);
        setSelectedPlan(detail);
        setPendingDiffDoc(null);
        auditSubmitState.clearFeedback();
        const nextCounts: Record<string, string> = {};
        const nextLineReasons: Record<string, string> = {};
        for (const line of detail.lines) {
          const existing = isRecount ? line.recountQty : line.firstCountQty;
          if (existing !== undefined && existing !== null) {
            nextCounts[line.id] = String(existing);
          }
          const existingReason = readExtraFieldString(line.extraFields, ['diff_reason', 'diffReason']);
          if (existingReason) {
            nextLineReasons[line.id] = existingReason;
          }
        }
        setCounts(nextCounts);
        countsRef.current = nextCounts;
        setLineDiffReasons(nextLineReasons);
        setActiveLineId(detail.lines[0]?.id ?? null);
        scanner.focusInput();
      } catch (err) {
        scanner.setErrorFeedback(
          err instanceof Error ? err.message : '加载盘点计划失败',
          { category: 'submit', showOverlay: false },
        );
      }
    },
    [auditSubmitState, isRecount, scanner],
  );

  const handleSelectDiffDoc = useCallback(
    async (diff: PdaTodoDocDto) => {
      let detail: PdaDocumentDetailDto | null = null;
      try {
        detail = await pdaApi.getDocument('stk_diff', diff.id);
      } catch {
        detail = null;
      }
      const existingReason =
        readExtraFieldString(detail?.extraFields, ['diff_reason', 'diffReason']) ??
        readExtraFieldString(diff.extraFields, ['diff_reason', 'diffReason']) ??
        detail?.remark ??
        diff.remark ??
        '';
      setPendingDiffDoc({
        id: diff.id,
        docNo: detail?.docNo || diff.docNo,
        sourceDocNo: detail?.sourceDocNo ?? diff.sourceDocNo ?? null,
        version: detail?.version ?? diff.version,
        diffReason: existingReason,
      });
      setAuditDiffReason(existingReason);
      auditSubmitState.clearFeedback();
      scanner.focusInput();
    },
    [auditSubmitState, scanner],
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

      if (res.kind === 'container' && res.expandedBarcodes.length > 0) {
        const nextCounts = { ...countsRef.current };
        let lastMatchedLine: PdaDocLineDto | undefined;
        let totalDelta = 0;

        for (const bc of res.expandedBarcodes) {
          const line = findMatchingPlanLine(
            selectedPlan.lines,
            bc.materialId,
            bc.locationId ?? res.container?.locationId,
            bc.lotNo,
          );
          if (!line) continue;
          const delta = bc.qty > 0 ? bc.qty : 1;
          const prevVal = Number(nextCounts[line.id] || 0);
          const baseQty = Number.isFinite(prevVal) ? prevVal : 0;
          const updatedQty = Number((baseQty + delta).toFixed(6));
          nextCounts[line.id] = String(updatedQty);
          lastMatchedLine = line;
          totalDelta += delta;
        }

        if (!lastMatchedLine) {
          scanner.setErrorFeedback('容器内物料未匹配到当前盘点计划行', {
            errorCode: 'material_mismatch',
            rawValue: value,
          });
          return;
        }

        countsRef.current = nextCounts;
        setCounts(nextCounts);
        setActiveLineId(lastMatchedLine.id);
        const latestQty = nextCounts[lastMatchedLine.id];
        scanner.setSuccessFeedback(
          `已累加容器盘点 #${lastMatchedLine.sort}（+${totalDelta}）`,
          isBlindMode
            ? `累计实盘：${latestQty}`
            : `累计实盘：${latestQty} · 账面数量 ${lastMatchedLine.bookQty ?? lastMatchedLine.qty}`,
        );
        return;
      }

      const matId = res.barcode?.materialId ?? res.material?.id ?? res.lot?.materialId;
      const locId = res.location?.id ?? res.barcode?.locationId ?? res.lot?.locationId;
      const lotNo = res.barcode?.lotNo ?? res.lot?.lotNo;

      const matchedLine = findMatchingPlanLine(selectedPlan.lines, matId, locId, lotNo);
      if (!matchedLine) {
        scanner.setErrorFeedback('未在当前盘点计划单中找到匹配物料/库位行', {
          errorCode: 'material_mismatch',
          rawValue: value,
        });
        return;
      }

      setActiveLineId(matchedLine.id);

      const isCountableScan =
        Boolean(res.barcode) ||
        res.kind === 'material' ||
        res.kind === 'lot' ||
        res.kind === 'unit';

      if (!isCountableScan) {
        scanner.setSuccessFeedback(
          `已定位行 #${matchedLine.sort}：${matchedLine.materialCode || matchedLine.materialId}`,
          isBlindMode
            ? `库位 ${matchedLine.locationCode || matchedLine.locationId || '-'}`
            : `账面数量 ${matchedLine.bookQty ?? matchedLine.qty}`,
        );
        return;
      }

      const deltaQty =
        res.barcode && res.barcode.qty > 0
          ? res.barcode.qty
          : 1;
      const prevVal = Number(countsRef.current[matchedLine.id] || 0);
      const baseQty = Number.isFinite(prevVal) ? prevVal : 0;
      const nextQty = Number((baseQty + deltaQty).toFixed(6));

      const nextCounts = { ...countsRef.current, [matchedLine.id]: String(nextQty) };
      countsRef.current = nextCounts;
      setCounts(nextCounts);

      scanner.setSuccessFeedback(
        `已定位行 #${matchedLine.sort}：${matchedLine.materialCode || matchedLine.materialId}（+${deltaQty}）`,
        isBlindMode
          ? `累计实盘：${nextQty}`
          : `累计实盘：${nextQty} · 账面数量 ${matchedLine.bookQty ?? matchedLine.qty}`,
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
  useOpenQueriedDoc(scanHandlerRef);

  const buildStocktakeCountRequest = (): PdaStocktakeCountRequest | null => {
    if (!selectedPlan) return null;

    const items: PdaStocktakeCountItem[] = selectedPlan.lines
      .filter((line) => counts[line.id] !== undefined && counts[line.id] !== '')
      .map((line) => {
        const val = Number(counts[line.id]);
        const lineReason = (lineDiffReasons[line.id] ?? '').trim();
        return {
          lineId: line.id,
          firstCountQty: isRecount ? undefined : val,
          recountQty: isRecount ? val : undefined,
          ...(lineReason ? { diffReason: lineReason } : {}),
        };
      });

    if (items.length === 0) {
      scanner.setErrorFeedback('请至少录入一行的盘点实盘数量', {
        category: 'validation',
        showOverlay: false,
      });
      return null;
    }

    const trimmedHeaderReason = headerDiffReason.trim();
    return {
      ...(selectedPlan.version !== undefined ? { expectedVersion: selectedPlan.version } : {}),
      ...(trimmedHeaderReason ? { diffReason: trimmedHeaderReason } : {}),
      lines: items,
      submit: true,
    };
  };

  const handleSubmit = () => {
    if (!selectedPlan) return;
    const requestPayload = buildStocktakeCountRequest();
    if (!requestPayload) return;

    const trimmedHeaderReason = headerDiffReason.trim();
    const submittedPlanDocNo = selectedPlan.docNo;
    void submitState.submit(async (key) => {
      const submittedPlanId = selectedPlan.id;
      const res = await pdaApi.submitStocktakeCount(submittedPlanId, requestPayload, key);
      const diffInfo = extractStocktakeDiffInfo(res);
      if (diffInfo) {
        setPendingDiffDoc({
          id: diffInfo.diffDocId,
          docNo: diffInfo.diffDocNo,
          sourceDocNo: submittedPlanDocNo,
          diffReason: trimmedHeaderReason,
        });
        setAuditDiffReason(trimmedHeaderReason);
        auditSubmitState.clearFeedback();
      } else {
        setPendingDiffDoc(null);
      }

      draft.clearDraft();
      const { plans: nextPlans } = await loadPlansAndDiffs();
      if (!nextPlans.some((p) => p.id === submittedPlanId)) {
        setSelectedPlan(null);
        setCounts({});
        countsRef.current = {};
        setActiveLineId(null);
        setHeaderDiffReason('');
        setLineDiffReasons({});
      }
      scanner.focusInput();
      return res;
    }, `盘点提交 (${submittedPlanDocNo})`);
  };

  const handleOfflineEnqueue = () => {
    if (!selectedPlan) return;
    const requestPayload = buildStocktakeCountRequest();
    if (!requestPayload) return;

    enqueueOffline({
      actionLabel: `盘点提交 (${selectedPlan.docNo})`,
      summary: `${selectedPlan.docNo} · ${requestPayload.lines.length} 行实盘`,
      method: 'POST',
      endpoint: `/pda/stocktake/${encodeURIComponent(selectedPlan.id)}/count`,
      body: requestPayload,
      lineMeta: requestPayload.lines.map((lineReq) => {
        const planLine = selectedPlan.lines.find((l) => l.id === lineReq.lineId);
        return {
          materialId: planLine?.materialId,
          materialCode: planLine?.materialCode ?? undefined,
          materialName: planLine?.materialName ?? undefined,
          lotNo: planLine?.lotNo ?? undefined,
          qty: (lineReq.firstCountQty ?? lineReq.recountQty) ?? undefined,
        };
      }),
    });
    setSelectedPlan(null);
    setCounts({});
    countsRef.current = {};
    setActiveLineId(null);
    setHeaderDiffReason('');
    setLineDiffReasons({});
    draft.clearDraft();
    scanner.setSuccessFeedback('已加入待确认，恢复网络后逐笔确认');
    scanner.focusInput();
  };

  const handleAuditDiff = () => {
    if (!pendingDiffDoc) return;
    const trimmedReason = auditDiffReason.trim();

    void auditSubmitState.submit(async (key) => {
      const res = await pdaApi.auditStocktakeDiff(
        pendingDiffDoc.id,
        {
          ...(pendingDiffDoc.version !== undefined
            ? { expectedVersion: pendingDiffDoc.version }
            : {}),
          ...(trimmedReason ? { diffReason: trimmedReason } : {}),
        },
        key,
      );
      const auditedDocNo = extractSubmitDocNo(res) ?? pendingDiffDoc.docNo;
      setPendingDiffDoc((prev) =>
        prev ? { ...prev, diffReason: trimmedReason, auditedDocNo } : prev,
      );
      scanner.setSuccessFeedback(`差异单审核成功：${auditedDocNo}`);
      await loadPlansAndDiffs();
      scanner.focusInput();
      return res;
    }, `审核差异单 (${pendingDiffDoc.docNo})`);
  };

  return (
    <PdaShell title="盘点" pageKey="inv-count">
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      <div className="flex items-center justify-between gap-2 rounded-xl border border-slate-300 bg-white px-3 py-2 text-xs shadow-xs">
        <div className="flex items-center gap-2">
          <span
            data-testid="stocktake-blind-badge"
            className={`inline-flex items-center rounded-full px-2.5 py-0.5 font-bold ${
              isBlindMode
                ? 'bg-amber-100 text-amber-900'
                : 'bg-slate-100 text-slate-600'
            }`}
          >
            {isBlindMode ? '盲盘模式已启用' : '明盘模式'}
          </span>
          <span className="text-[11px] text-slate-500">
            {systemBlindCount
              ? '系统参数已开启盲盘，隐藏账面数'
              : isBlindMode
                ? '已隐藏所有账面数量'
                : '当前显示账面数量'}
          </span>
        </div>

        {!systemBlindCount ? (
          <button
            type="button"
            aria-pressed={isBlindMode}
            onClick={() => {
              setManualBlindMode((prev) => !prev);
              scanner.focusInput();
            }}
            className={`min-h-10 shrink-0 rounded-lg px-3 py-1.5 text-xs font-bold ${
              isBlindMode
                ? 'bg-amber-600 text-white'
                : 'border border-slate-300 bg-slate-50 text-slate-700'
            }`}
          >
            {isBlindMode ? '关闭盲盘模式' : '切换盲盘模式'}
          </button>
        ) : null}
      </div>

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
            ? '扫条码 / 物料 / 库位自动定位并累加实盘'
            : '扫描盘点计划单号快速打开'
        }
      />

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between text-xs font-bold text-slate-700">
          <span>已审核盘点计划单（{plans.length}）</span>
          <button
            type="button"
            onClick={() => void loadPlansAndDiffs()}
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-amber-700 hover:bg-amber-50"
          >
            刷新
          </button>
        </div>

        {plans.length === 0 ? (
          <div className="py-2 text-center text-xs text-slate-400">暂无待盘点计划单</div>
        ) : (
          <div className="max-h-36 space-y-1.5 overflow-y-auto">
            {plans.map((p) => {
              const planDiffNo =
                p.diffDocNo ?? readExtraFieldString(p.extraFields, ['diff_doc_no', 'diffDocNo']);
              return (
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
                    {planDiffNo ? (
                      <div className="mt-0.5 text-[11px] font-semibold text-amber-700">
                        已生成差异单 {planDiffNo}（
                        {p.diffDocStatus === 2 ? '已审核' : '待审核'}）
                      </div>
                    ) : null}
                  </div>
                  <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold">
                    {selectedPlan?.id === p.id ? '已选' : '选择'}
                  </span>
                </button>
              );
            })}
          </div>
        )}
      </div>

      <div
        data-testid="stocktake-pending-diff-list"
        className="space-y-1.5 rounded-xl border border-amber-300 bg-white p-3 shadow-xs"
      >
        <div className="flex items-center justify-between text-xs font-bold text-amber-950">
          <span>待审核盘点差异单（{diffDocs.length} 条）</span>
          <button
            type="button"
            onClick={() => void loadPlansAndDiffs()}
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-amber-700 hover:bg-amber-50"
          >
            刷新差异单
          </button>
        </div>

        {diffDocs.length === 0 ? (
          <div className="py-2 text-center text-xs text-slate-400">暂无待审核盘点差异单</div>
        ) : (
          <div className="max-h-36 space-y-1.5 overflow-y-auto">
            {diffDocs.map((diff) => {
              const active = pendingDiffDoc?.id === diff.id;
              const statusLabel = diff.docStatus === 2 ? '已审核' : '待审核';
              return (
                <button
                  key={diff.id}
                  type="button"
                  data-testid={`stocktake-diff-todo-${diff.id}`}
                  onClick={() => void handleSelectDiffDoc(diff)}
                  className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                    active
                      ? 'border-amber-600 bg-amber-50'
                      : 'border-amber-200 bg-amber-50/40'
                  }`}
                >
                  <div>
                    <div className="font-mono font-bold text-amber-950">{diff.docNo}</div>
                    <div className="text-[11px] text-slate-600">
                      来源盘点计划：{diff.sourceDocNo || '-'} · 状态：{statusLabel}
                    </div>
                  </div>
                  <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold text-amber-900">
                    {active ? '已展开' : '去审核'}
                  </span>
                </button>
              );
            })}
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

          <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <div className="font-bold text-slate-700">整单差异原因（可选，若各行未单独填写则沿用）</div>
            <div className="flex flex-wrap gap-1.5">
              {DIFF_REASON_PRESETS.map((preset) => (
                <button
                  key={preset}
                  type="button"
                  onClick={() => setHeaderDiffReason(preset)}
                  className={`min-h-10 rounded-lg border px-2.5 py-1.5 text-xs font-semibold ${
                    headerDiffReason === preset
                      ? 'border-amber-600 bg-amber-100 text-amber-900'
                      : 'border-slate-200 bg-slate-50 text-slate-700'
                  }`}
                >
                  {preset}
                </button>
              ))}
            </div>
            <input
              type="text"
              aria-label="整单差异原因"
              value={headerDiffReason}
              onChange={(e) => setHeaderDiffReason(e.target.value)}
              onBlur={scanner.focusInputIfNotEditing}
              placeholder="请输入或点击上方快捷选项填写差异原因"
              className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
            />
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
                      {!isBlindMode ? (
                        <span className="font-mono tabular-nums text-slate-600">
                          账面：{line.bookQty ?? line.qty}
                        </span>
                      ) : (
                        <span className="rounded bg-amber-100 px-1.5 py-0.5 text-[10px] font-semibold text-amber-800">
                          盲盘中
                        </span>
                      )}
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
                        onChange={(e) => {
                          const nextCounts = { ...counts, [line.id]: e.target.value };
                          countsRef.current = nextCounts;
                          setCounts(nextCounts);
                        }}
                        onBlur={scanner.focusInputIfNotEditing}
                        placeholder="请输入实盘数量"
                        className="h-10 flex-1 rounded-lg border border-slate-300 bg-white px-2.5 font-mono text-sm font-bold"
                      />
                    </div>
                    <div className="mt-2">
                      <input
                        type="text"
                        aria-label={`行 ${line.sort} 差异原因`}
                        value={lineDiffReasons[line.id] ?? ''}
                        onChange={(e) =>
                          setLineDiffReasons((prev) => ({ ...prev, [line.id]: e.target.value }))
                        }
                        onBlur={scanner.focusInputIfNotEditing}
                        placeholder="该行差异原因（可选）"
                        className="h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-xs"
                      />
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        </>
      ) : null}

      {pendingDiffDoc ? (
        <div
          data-testid="stocktake-diff-audit-card"
          className="space-y-2.5 rounded-xl border-2 border-amber-400 bg-amber-50 p-3 text-xs shadow-xs"
        >
          <div className="flex items-center justify-between gap-2">
            <div>
              <span className="font-bold text-amber-950">
                已生成盘点差异单：{pendingDiffDoc.docNo}
              </span>
              {pendingDiffDoc.sourceDocNo ? (
                <div className="mt-0.5 text-[11px] text-amber-800">
                  来源盘点计划：{pendingDiffDoc.sourceDocNo}
                </div>
              ) : null}
            </div>
            <span
              className={`rounded-full px-2 py-0.5 text-[11px] font-bold ${
                pendingDiffDoc.auditedDocNo
                  ? 'bg-emerald-100 text-emerald-800'
                  : 'bg-amber-200 text-amber-900'
              }`}
            >
              {pendingDiffDoc.auditedDocNo ? '已审核' : '待审核'}
            </span>
          </div>

          {!pendingDiffDoc.auditedDocNo ? (
            <>
              <div className="flex flex-wrap gap-1.5">
                {DIFF_REASON_PRESETS.map((preset) => (
                  <button
                    key={preset}
                    type="button"
                    onClick={() => setAuditDiffReason(preset)}
                    className={`min-h-10 rounded-lg border px-2.5 py-1 text-xs font-semibold ${
                      auditDiffReason === preset
                        ? 'border-amber-700 bg-amber-200 text-amber-950'
                        : 'border-amber-200 bg-white text-slate-700'
                    }`}
                  >
                    {preset}
                  </button>
                ))}
              </div>
              <input
                type="text"
                aria-label="差异单审核原因"
                value={auditDiffReason}
                onChange={(e) => setAuditDiffReason(e.target.value)}
                onBlur={scanner.focusInputIfNotEditing}
                placeholder="补填或确认差异原因后一键审核差异单"
                className="h-10 w-full rounded-lg border border-amber-300 bg-white px-2.5 text-xs"
              />
              {auditSubmitState.error ? (
                <div role="alert" className="rounded-lg bg-red-100 px-2.5 py-1.5 font-semibold text-red-800">
                  {auditSubmitState.error}
                </div>
              ) : null}
              <button
                type="button"
                disabled={auditSubmitState.isLocked}
                onClick={handleAuditDiff}
                className="flex h-11 w-full items-center justify-center rounded-xl bg-amber-600 text-sm font-bold text-white active:bg-amber-700 disabled:bg-slate-300"
              >
                {auditSubmitState.status === 'submitting' ? '正在审核差异单...' : '审核差异单'}
              </button>
            </>
          ) : (
            <div
              data-testid="stocktake-diff-audited-banner"
              className="rounded-lg border border-emerald-300 bg-emerald-50 px-3 py-2 font-semibold text-emerald-900"
            >
              差异单审核完成：{pendingDiffDoc.auditedDocNo}
            </div>
          )}
        </div>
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
        onOfflineEnqueue={handleOfflineEnqueue}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
        docNo={submitState.docNo}
      />
    </PdaShell>
  );
}
