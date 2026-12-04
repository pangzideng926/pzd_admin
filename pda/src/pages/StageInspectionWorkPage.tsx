import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  CheckCircle2,
  ClipboardCheck,
  Lock,
  RefreshCw,
  ShieldAlert,
  Unlock,
} from 'lucide-react';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import {
  pdaClosureApi,
  type StageInspectStage,
  type StageInspectionDto,
} from '@/core/pdaClosureApi';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';

type StageTab = 'ALL' | StageInspectStage;
type ResultFilter = 'pending' | 'frozen' | 'ALL';

const RESULT_LABELS: Record<string, { label: string; cls: string }> = {
  pending: { label: '待检', cls: 'bg-amber-100 text-amber-900' },
  pass: { label: '合格', cls: 'bg-emerald-100 text-emerald-800' },
  fail: { label: '不合格', cls: 'bg-red-100 text-red-800' },
};

const SUBTYPE_LABELS: Record<string, string> = {
  first: '首检',
  patrol: '巡检',
  final: '末检',
  fqc: '终检',
  oqc: '出货检',
};

const WIP_RELEASE_DISPOSITIONS: Array<{ value: string; label: string }> = [
  { value: 'rework', label: '返工放行' },
  { value: 'concession', label: '让步接收' },
  { value: 'sort', label: '筛选放行' },
  { value: 'scrap', label: '报废处理' },
];

interface ItemInputDraft {
  itemId: string;
  seq: number;
  itemName: string;
  targetText: string;
  measuredValue: string;
  defectQty: string;
  itemResult: 'pass' | 'fail';
  remark: string;
}

function formatQty(val?: number | null): string {
  if (typeof val !== 'number' || !Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

function buildTargetText(item: StageInspectionDto['items'][number]): string {
  const parts: string[] = [];
  if (item.targetValue) {
    parts.push(`标准 ${item.targetValue}`);
  }
  if (item.lowerLimit !== null && item.lowerLimit !== undefined) {
    parts.push(`下限 ${item.lowerLimit}`);
  }
  if (item.upperLimit !== null && item.upperLimit !== undefined) {
    parts.push(`上限 ${item.upperLimit}`);
  }
  const base = parts.join(' · ') || '目视/常规核验';
  return item.unit ? `${base} (${item.unit})` : base;
}

export default function StageInspectionWorkPage({
  lockedStage,
  title,
  pageKey = 'work-stage-inspections',
}: {
  lockedStage?: StageInspectStage;
  title?: string;
  pageKey?: string;
} = {}) {
  const isOnline = useOnlineStatus();
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const canJudge = usePdaAuthStore((s) => s.can('qm:stage_inspect:judge'));
  const canRelease = usePdaAuthStore((s) => s.can('qm:stage_inspect:release'));

  const [stageTab, setStageTab] = useState<StageTab>('ALL');
  const [resultFilter, setResultFilter] = useState<ResultFilter>('pending');
  const [keyword, setKeyword] = useState('');
  const [items, setItems] = useState<StageInspectionDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [listError, setListError] = useState<string | null>(null);

  const [selectedDetail, setSelectedDetail] = useState<StageInspectionDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  const [itemDrafts, setItemDrafts] = useState<ItemInputDraft[]>([]);
  const [judgeResult, setJudgeResult] = useState<'pass' | 'fail'>('pass');
  const [qualifiedQtyInput, setQualifiedQtyInput] = useState('');
  const [unqualifiedQtyInput, setUnqualifiedQtyInput] = useState('0');
  const [defectName, setDefectName] = useState('');
  const [remark, setRemark] = useState('');

  const [releaseDisposition, setReleaseDisposition] = useState('rework');
  const [releaseReason, setReleaseReason] = useState('');
  const [releasing, setReleasing] = useState(false);

  const [lastBanner, setLastBanner] = useState<string | null>(null);

  const effectiveStageFilter: StageTab = !enableMes ? 'OQC' : (lockedStage ?? stageTab);
  const stageTabs: Array<{ key: StageTab; label: string }> = !enableMes
    ? [{ key: 'OQC', label: 'OQC 出货检验' }]
    : lockedStage
      ? [
          {
            key: lockedStage,
            label: lockedStage === 'IPQC' ? '过程检验' : lockedStage === 'FQC' ? '完工检验' : '出货检验',
          },
        ]
      : [
          { key: 'ALL', label: '全部' },
          { key: 'IPQC', label: 'IPQC' },
          { key: 'FQC', label: 'FQC' },
          { key: 'OQC', label: 'OQC' },
        ];

  const submitState = usePdaSubmit<StageInspectionDto>({
    actionLabel: '阶段检验判定',
  });

  const applySelectedDetail = useCallback((detail: StageInspectionDto) => {
    setSelectedDetail(detail);
    const defaultSample = detail.sampleQty > 0 ? detail.sampleQty : detail.lotQty;
    setJudgeResult('pass');
    setQualifiedQtyInput(formatQty(defaultSample));
    setUnqualifiedQtyInput('0');
    setDefectName('');
    setRemark(detail.remark ?? '');
    setReleaseReason('');
    setItemDrafts(
      (detail.items ?? []).map((it) => ({
        itemId: String(it.id),
        seq: it.seq,
        itemName: it.itemName,
        targetText: buildTargetText(it),
        measuredValue: it.measuredValue ?? '',
        defectQty: formatQty(it.defectQty ?? 0),
        itemResult: it.itemResult === 'fail' ? 'fail' : 'pass',
        remark: it.remark ?? '',
      })),
    );
  }, []);

  const loadList = useCallback(
    async (overrideKeyword?: string) => {
      setLoading(true);
      setListError(null);
      try {
        const kw = overrideKeyword !== undefined ? overrideKeyword : keyword;
        const pageData = await pdaClosureApi.getStageInspections({
          stage: effectiveStageFilter === 'ALL' ? undefined : effectiveStageFilter,
          result: resultFilter === 'pending' ? 'pending' : undefined,
          isWipFrozen: resultFilter === 'frozen' ? true : undefined,
          keyword: kw.trim() || undefined,
          page: 1,
          pageSize: 30,
        });
        setItems(pageData.items);
        return pageData.items;
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载阶段检验单失败';
        setListError(msg);
        return [] as StageInspectionDto[];
      } finally {
        setLoading(false);
      }
    },
    [effectiveStageFilter, keyword, resultFilter],
  );

  useEffect(() => {
    let cancelled = false;
    pdaClosureApi
      .getStageInspections({
        stage: effectiveStageFilter === 'ALL' ? undefined : effectiveStageFilter,
        result: resultFilter === 'pending' ? 'pending' : undefined,
        isWipFrozen: resultFilter === 'frozen' ? true : undefined,
        keyword: keyword.trim() || undefined,
        page: 1,
        pageSize: 30,
      })
      .then((pageData) => {
        if (!cancelled) {
          setItems(pageData.items);
          setListError(null);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setListError(err instanceof Error ? err.message : '加载阶段检验单失败');
        }
      });
    return () => {
      cancelled = true;
    };
  }, [effectiveStageFilter, keyword, resultFilter]);

  const loadDetailById = useCallback(
    async (id: string) => {
      setDetailLoading(true);
      try {
        const detail = await pdaClosureApi.getStageInspectionById(id);
        applySelectedDetail(detail);
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载检验项明细失败';
        setListError(msg);
      } finally {
        setDetailLoading(false);
      }
    },
    [applySelectedDetail],
  );

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${selectedDetail?.id ?? 'none'}:${effectiveStageFilter}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  useEffect(() => {
    scanHandlerRef.current = async (value: string) => {
      const normalized = value.trim();
      setKeyword(normalized);
      try {
        const pageData = await pdaClosureApi.getStageInspections({
          stage: effectiveStageFilter === 'ALL' ? undefined : effectiveStageFilter,
          keyword: normalized,
          page: 1,
          pageSize: 30,
        });
        setItems(pageData.items);
        if (pageData.items.length === 0) {
          scanner.setErrorFeedback('未找到匹配的阶段检验单', {
            errorCode: 'not_found',
            rawValue: normalized,
            guidance: '请确认检验单号（SI-...）、工单号（WO-...）、发货单号（SD-...）或批号是否正确。',
            showOverlay: true,
          });
          return;
        }

        const exact =
          pageData.items.find(
            (x) => x.inspectNo.toLowerCase() === normalized.toLowerCase(),
          ) ??
          (pageData.items.length === 1
            ? pageData.items[0]
            : pageData.items.find((x) => x.result === 'pending') ?? pageData.items[0]);

        if (exact) {
          await loadDetailById(String(exact.id));
          scanner.setSuccessFeedback(
            `已定位检验单 ${exact.inspectNo}`,
            `${exact.stage} · ${exact.materialName || '-'}`,
          );
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : '检索阶段检验单失败';
        scanner.setErrorFeedback(msg, { rawValue: normalized, showOverlay: true });
      }
    };
  }, [effectiveStageFilter, loadDetailById, scanner]);

  const totalItemDefects = useMemo(
    () =>
      itemDrafts.reduce((sum, it) => {
        const n = Number(it.defectQty);
        return sum + (Number.isFinite(n) && n > 0 ? n : 0);
      }, 0),
    [itemDrafts],
  );

  const handleToggleConclusion = (next: 'pass' | 'fail') => {
    setJudgeResult(next);
    if (!selectedDetail) return;
    const baseSample =
      selectedDetail.sampleQty > 0 ? selectedDetail.sampleQty : selectedDetail.lotQty;
    if (next === 'pass') {
      setQualifiedQtyInput(formatQty(baseSample));
      setUnqualifiedQtyInput('0');
    } else {
      setQualifiedQtyInput('0');
      setUnqualifiedQtyInput(formatQty(Math.max(1, totalItemDefects)));
    }
  };

  const handleJudgeSubmit = async () => {
    if (!selectedDetail) return;
    const qualifiedQty = Number(qualifiedQtyInput);
    const unqualifiedQty = Number(unqualifiedQtyInput);

    if (
      Number.isNaN(qualifiedQty) ||
      qualifiedQty < 0 ||
      Number.isNaN(unqualifiedQty) ||
      unqualifiedQty < 0
    ) {
      scanner.setErrorFeedback('合格数量与不合格数量不能为负数', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    const outcome = await submitState.submit(
      () =>
        pdaClosureApi.judgeStageInspection(String(selectedDetail.id), {
          result: judgeResult,
          qualifiedQty,
          unqualifiedQty,
          defectName: defectName.trim() || undefined,
          remark: remark.trim() || undefined,
          items:
            itemDrafts.length > 0
              ? itemDrafts.map((it) => ({
                  itemId: it.itemId,
                  seq: it.seq,
                  measuredValue: it.measuredValue.trim() || undefined,
                  defectQty: Math.max(0, Number(it.defectQty) || 0),
                  itemResult: it.itemResult,
                  remark: it.remark.trim() || undefined,
                }))
              : undefined,
        }),
      `阶段检验判定-${selectedDetail.inspectNo}`,
    );

    if (outcome.ok && outcome.data) {
      const updated = outcome.data;
      setSelectedDetail(updated);
      setLastBanner(
        `检验单 ${updated.inspectNo} 已判定为「${updated.result === 'pass' ? '合格' : '不合格'}」${updated.isWipFrozen ? '（已触发在制冻结）' : ''}`,
      );
      scanner.setSuccessFeedback(
        `检验单 ${updated.inspectNo} 判定提交成功`,
        updated.ncNo ? `已生成异常单 ${updated.ncNo}` : undefined,
      );
      await loadList();
      scanner.focusInput();
    } else if (outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        showOverlay: true,
      });
    }
  };

  const handleReleaseWipFreeze = async () => {
    if (!selectedDetail) return;
    const reason = releaseReason.trim();
    if (!reason) {
      scanner.setErrorFeedback('评审解冻放行必须填写放行原因', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    setReleasing(true);
    try {
      const updated = await pdaClosureApi.releaseStageWipFreeze(String(selectedDetail.id), {
        disposition: releaseDisposition,
        reason,
      });
      setSelectedDetail(updated);
      setReleaseReason('');
      setLastBanner(`检验单 ${updated.inspectNo} 已完成在制冻结评审放行解冻`);
      scanner.setSuccessFeedback(`检验单 ${updated.inspectNo} 已解冻放行`);
      await loadList();
      scanner.focusInput();
    } catch (err) {
      const msg = err instanceof Error ? err.message : '在制冻结放行失败';
      scanner.setErrorFeedback(msg, {
        category: 'submit',
        showOverlay: true,
      });
    } finally {
      setReleasing(false);
    }
  };

  const canSubmitJudge = canJudge && selectedDetail?.result === 'pending';
  const showWipReleaseCard =
    enableMes &&
    selectedDetail &&
    selectedDetail.stage === 'IPQC' &&
    selectedDetail.isWipFrozen &&
    !selectedDetail.wipFreezeReleased;

  return (
    <PdaShell title={title ?? (enableMes ? '阶段检验判定' : 'OQC 出货检验判定')} pageKey={pageKey}>
      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning}
        disabled={!isOnline}
        label={
          enableMes
            ? '扫描检验单 / 工单 / 发货单 / 批号'
            : '扫描 OQC 检验单 / 发货单 / 批号'
        }
        placeholder={
          enableMes
            ? '扫入 SI-... / WO-... / SD-... 或批号'
            : '扫入 SI-... / SD-... 或批号'
        }
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />

      {lastBanner ? (
        <div
          role="status"
          data-testid="stage-inspect-success-banner"
          className="flex items-center gap-2 rounded-xl border border-emerald-300 bg-emerald-50 p-3 text-xs font-semibold text-emerald-900"
        >
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
          <span>{lastBanner}</span>
        </div>
      ) : null}

      {/* 阶段筛选与状态过滤 */}
      <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
        <div className="flex flex-wrap gap-1.5" role="tablist" aria-label="检验阶段筛选">
          {stageTabs.map((tab) => {
            const active = effectiveStageFilter === tab.key;
            return (
              <button
                key={tab.key}
                type="button"
                role="tab"
                aria-selected={active}
                data-testid={`stage-tab-${tab.key}`}
                onClick={() => {
                  if (enableMes) {
                    setStageTab(tab.key);
                  }
                }}
                className={`min-h-10 flex-1 rounded-lg px-2.5 text-xs font-bold transition ${
                  active
                    ? 'bg-slate-900 text-white'
                    : 'bg-slate-100 text-slate-700 active:bg-slate-200'
                }`}
              >
                {tab.label}
              </button>
            );
          })}
        </div>

        <div className="flex items-center justify-between gap-2">
          <div className="flex flex-wrap gap-1.5">
            {(
              [
                { key: 'pending', label: '待检' },
                ...(enableMes ? [{ key: 'frozen' as const, label: '在制冻结' }] : []),
                { key: 'ALL', label: '全部状态' },
              ] as Array<{ key: ResultFilter; label: string }>
            ).map((pill) => {
              const active = resultFilter === pill.key;
              return (
                <button
                  key={pill.key}
                  type="button"
                  onClick={() => setResultFilter(pill.key)}
                  className={`min-h-10 rounded-full border px-3 text-xs font-semibold ${
                    active
                      ? 'border-blue-600 bg-blue-50 text-blue-800'
                      : 'border-slate-200 bg-slate-50 text-slate-600'
                  }`}
                >
                  {pill.label}
                </button>
              );
            })}
          </div>
          <button
            type="button"
            aria-label="刷新检验单列表"
            onClick={() => void loadList()}
            disabled={loading}
            className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-3 text-xs font-semibold text-slate-700 active:bg-slate-100"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
            刷新
          </button>
        </div>

        {keyword ? (
          <div className="flex items-center justify-between rounded-lg bg-blue-50 px-2.5 py-1.5 text-xs text-blue-800">
            <span>检索词：{keyword}</span>
            <button
              type="button"
              onClick={() => {
                setKeyword('');
                void loadList('');
              }}
              className="min-h-10 px-2 font-bold text-blue-700"
            >
              清除
            </button>
          </div>
        ) : null}
      </section>

      {listError ? (
        <div
          role="alert"
          className="rounded-xl border border-red-300 bg-red-50 p-3 text-xs font-semibold text-red-800"
        >
          {listError}
        </div>
      ) : null}

      {/* 检验单列表 */}
      <section className="space-y-2">
        <div className="flex items-center justify-between px-1 text-xs font-bold text-slate-600">
          <span className="inline-flex items-center gap-1.5">
            <ClipboardCheck className="h-4 w-4 text-blue-600" />
            检验单列表（{items.length}）
          </span>
        </div>

        {items.length === 0 ? (
          <div className="rounded-xl border border-dashed border-slate-300 bg-white p-6 text-center text-xs text-slate-500">
            {loading ? '正在加载阶段检验单...' : '暂无符合条件的阶段检验单'}
          </div>
        ) : (
          <div className="space-y-2">
            {items.map((row) => {
              const active = selectedDetail?.id === row.id;
              const badge = RESULT_LABELS[row.result] ?? {
                label: row.result,
                cls: 'bg-slate-100 text-slate-700',
              };
              const subLabel = SUBTYPE_LABELS[row.subType] ?? row.subType;
              const sourceLabel = row.woNo || row.sourceNo || '-';
              return (
                <button
                  key={row.id}
                  type="button"
                  data-testid={`stage-card-${row.inspectNo}`}
                  onClick={() => void loadDetailById(String(row.id))}
                  className={`min-h-11 w-full rounded-xl border p-3 text-left transition ${
                    active
                      ? 'border-blue-600 bg-blue-50/70 ring-1 ring-blue-600'
                      : 'border-slate-200 bg-white active:bg-slate-50'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="flex min-w-0 items-center gap-1.5">
                      <span className="rounded bg-slate-900 px-1.5 py-0.5 text-[10px] font-bold text-white">
                        {row.stage}
                      </span>
                      <span className="truncate text-sm font-extrabold text-slate-900">
                        {row.inspectNo}
                      </span>
                    </div>
                    <div className="flex shrink-0 items-center gap-1">
                      {row.isWipFrozen && !row.wipFreezeReleased ? (
                        <span className="inline-flex items-center gap-0.5 rounded-full bg-red-600 px-2 py-0.5 text-[10px] font-bold text-white">
                          <Lock className="h-3 w-3" />
                          在制冻结
                        </span>
                      ) : null}
                      <span
                        className={`rounded-full px-2 py-0.5 text-[11px] font-bold ${badge.cls}`}
                      >
                        {badge.label}
                      </span>
                    </div>
                  </div>

                  <div className="mt-1 text-xs font-semibold text-slate-800">
                    {row.materialCode ? `${row.materialCode} · ` : ''}
                    {row.materialName || '未命名物料'}
                  </div>

                  <div className="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[11px] text-slate-600">
                    <span>类型：{subLabel}</span>
                    <span>来源：{sourceLabel}</span>
                    {row.lotNo ? <span>批次：{row.lotNo}</span> : null}
                  </div>

                  <div className="mt-1.5 rounded-lg bg-slate-50 px-2.5 py-1.5 text-[11px] font-medium text-slate-700">
                    批量 {formatQty(row.lotQty)} / 应抽样 {formatQty(row.sampleQty)} / Ac{' '}
                    {row.ac ?? '-'} / Re {row.re ?? '-'}
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </section>

      {/* 选中检验单详情与判定录入 */}
      {detailLoading ? (
        <div className="rounded-xl border border-slate-200 bg-white p-4 text-center text-xs text-slate-500">
          正在加载检验项明细...
        </div>
      ) : selectedDetail ? (
        <div className="space-y-3">
          <section className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-start justify-between gap-2 border-b border-slate-100 pb-2">
              <div>
                <div className="text-xs font-semibold text-slate-500">
                  {selectedDetail.stage} ·{' '}
                  {SUBTYPE_LABELS[selectedDetail.subType] ?? selectedDetail.subType}
                </div>
                <div className="text-base font-extrabold text-slate-900">
                  {selectedDetail.inspectNo}
                </div>
                <div className="text-xs text-slate-700">
                  {selectedDetail.materialCode ? `${selectedDetail.materialCode} · ` : ''}
                  {selectedDetail.materialName || '-'}
                </div>
              </div>
              <span
                className={`rounded-full px-2.5 py-1 text-xs font-bold ${
                  (RESULT_LABELS[selectedDetail.result] ?? RESULT_LABELS.pending).cls
                }`}
              >
                {(RESULT_LABELS[selectedDetail.result] ?? { label: selectedDetail.result }).label}
              </span>
            </div>

            {selectedDetail.result === 'pending' ? (
              <>
                {itemDrafts.length > 0 ? (
                  <div className="space-y-2">
                    <div className="text-xs font-bold text-slate-700">
                      检验项目明细（{itemDrafts.length} 项）
                    </div>
                    {itemDrafts.map((it, idx) => (
                      <div
                        key={it.itemId || it.seq}
                        className="space-y-2 rounded-lg border border-slate-200 bg-slate-50 p-2.5"
                      >
                        <div className="flex items-center justify-between gap-2">
                          <span className="text-xs font-bold text-slate-900">
                            {it.seq}. {it.itemName}
                          </span>
                          <div className="flex gap-1">
                            <button
                              type="button"
                              onClick={() =>
                                setItemDrafts((prev) =>
                                  prev.map((row, i) =>
                                    i === idx ? { ...row, itemResult: 'pass' } : row,
                                  ),
                                )
                              }
                              className={`min-h-10 rounded-md px-2.5 text-xs font-bold ${
                                it.itemResult === 'pass'
                                  ? 'bg-emerald-600 text-white'
                                  : 'bg-white text-slate-600 border border-slate-300'
                              }`}
                            >
                              合格
                            </button>
                            <button
                              type="button"
                              onClick={() =>
                                setItemDrafts((prev) =>
                                  prev.map((row, i) =>
                                    i === idx ? { ...row, itemResult: 'fail' } : row,
                                  ),
                                )
                              }
                              className={`min-h-10 rounded-md px-2.5 text-xs font-bold ${
                                it.itemResult === 'fail'
                                  ? 'bg-red-600 text-white'
                                  : 'bg-white text-slate-600 border border-slate-300'
                              }`}
                            >
                              不合格
                            </button>
                          </div>
                        </div>

                        <div className="text-[11px] text-slate-500">{it.targetText}</div>

                        <div className="grid grid-cols-2 gap-2">
                          <div>
                            <label
                              className="mb-1 block text-[11px] font-semibold text-slate-600"
                              htmlFor={`si-measured-${idx}`}
                            >
                              实测值
                            </label>
                            <input
                              id={`si-measured-${idx}`}
                              type="text"
                              value={it.measuredValue}
                              onChange={(e) =>
                                setItemDrafts((prev) =>
                                  prev.map((row, i) =>
                                    i === idx ? { ...row, measuredValue: e.target.value } : row,
                                  ),
                                )
                              }
                              placeholder="录入实测读数"
                              className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm text-slate-900"
                            />
                          </div>
                          <div>
                            <label
                              className="mb-1 block text-[11px] font-semibold text-slate-600"
                              htmlFor={`si-defect-qty-${idx}`}
                            >
                              不良数
                            </label>
                            <input
                              id={`si-defect-qty-${idx}`}
                              type="number"
                              min="0"
                              step="1"
                              value={it.defectQty}
                              onChange={(e) =>
                                setItemDrafts((prev) =>
                                  prev.map((row, i) =>
                                    i === idx ? { ...row, defectQty: e.target.value } : row,
                                  ),
                                )
                              }
                              className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm font-bold text-slate-900"
                            />
                          </div>
                        </div>
                      </div>
                    ))}
                  </div>
                ) : (
                  <div className="rounded-lg bg-slate-50 p-2.5 text-xs text-slate-500">
                    该检验单无预设明细检验项，请直接录入整批检验结论与数量。
                  </div>
                )}

                <div className="space-y-2">
                  <div className="text-xs font-bold text-slate-700">整批检验结论</div>
                  <div className="grid grid-cols-2 gap-2">
                    <button
                      type="button"
                      data-testid="stage-conclusion-pass"
                      onClick={() => handleToggleConclusion('pass')}
                      className={`min-h-11 rounded-xl border text-sm font-bold transition ${
                        judgeResult === 'pass'
                          ? 'border-emerald-600 bg-emerald-600 text-white'
                          : 'border-slate-300 bg-slate-50 text-slate-700'
                      }`}
                    >
                      合格放行
                    </button>
                    <button
                      type="button"
                      data-testid="stage-conclusion-fail"
                      onClick={() => handleToggleConclusion('fail')}
                      className={`min-h-11 rounded-xl border text-sm font-bold transition ${
                        judgeResult === 'fail'
                          ? 'border-red-600 bg-red-600 text-white'
                          : 'border-slate-300 bg-slate-50 text-slate-700'
                      }`}
                    >
                      判定不合格
                    </button>
                  </div>
                </div>

                <div className="grid grid-cols-2 gap-2.5">
                  <div>
                    <label
                      className="mb-1 block text-xs font-semibold text-slate-700"
                      htmlFor="si-qualified-qty"
                    >
                      合格数量
                    </label>
                    <input
                      id="si-qualified-qty"
                      type="number"
                      min="0"
                      step="1"
                      value={qualifiedQtyInput}
                      onChange={(e) => setQualifiedQtyInput(e.target.value)}
                      className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                    />
                  </div>
                  <div>
                    <label
                      className="mb-1 block text-xs font-semibold text-slate-700"
                      htmlFor="si-unqualified-qty"
                    >
                      不合格数量
                    </label>
                    <input
                      id="si-unqualified-qty"
                      type="number"
                      min="0"
                      step="1"
                      value={unqualifiedQtyInput}
                      onChange={(e) => setUnqualifiedQtyInput(e.target.value)}
                      className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                    />
                  </div>
                </div>

                <div>
                  <label
                    className="mb-1 block text-xs font-semibold text-slate-700"
                    htmlFor="si-defect-name"
                  >
                    不良现象名称{judgeResult === 'fail' ? '（建议填写）' : '（可选）'}
                  </label>
                  <input
                    id="si-defect-name"
                    type="text"
                    value={defectName}
                    onChange={(e) => setDefectName(e.target.value)}
                    placeholder="例如：焊点虚焊 / 外观划伤"
                    className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                  />
                </div>

                <div>
                  <label
                    className="mb-1 block text-xs font-semibold text-slate-700"
                    htmlFor="si-remark"
                  >
                    检验备注（可选）
                  </label>
                  <input
                    id="si-remark"
                    type="text"
                    value={remark}
                    onChange={(e) => setRemark(e.target.value)}
                    placeholder="补充检验记录说明"
                    className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                  />
                </div>
              </>
            ) : (
              <div className="space-y-1.5 rounded-lg bg-slate-50 p-3 text-xs text-slate-700">
                <div>
                  合格数：{formatQty(selectedDetail.qualifiedQty)} · 不合格数：
                  {formatQty(selectedDetail.unqualifiedQty)}
                </div>
                {selectedDetail.ncNo ? (
                  <div>已关联质量异常单：{selectedDetail.ncNo}</div>
                ) : null}
                {selectedDetail.wipFreezeReleased ? (
                  <div className="font-semibold text-emerald-700">
                    在制冻结已评审解冻：{selectedDetail.wipReleaseNote || '已放行'}
                  </div>
                ) : null}
              </div>
            )}
          </section>

          {selectedDetail.result === 'pending' ? (
            <PdaSubmitFooter
              label="提交检验判定"
              status={submitState.status}
              isLocked={submitState.isLocked}
              error={submitState.error}
              queryMessage={submitState.queryMessage}
              notFoundConfirmed={submitState.notFoundConfirmed}
              confirmedFromQuery={submitState.confirmedFromQuery}
              disabled={!canSubmitJudge}
              onSubmit={() => void handleJudgeSubmit()}
              onQueryResult={() => void submitState.queryResult()}
              onConfirmReset={submitState.confirmReset}
              docNo={selectedDetail.inspectNo}
              successText="阶段检验判定已提交"
            />
          ) : null}

          {showWipReleaseCard ? (
            <section
              data-testid="stage-wip-freeze-card"
              className="space-y-3 rounded-xl border-2 border-red-300 bg-red-50/70 p-3"
            >
              <div className="flex items-center gap-2 text-sm font-extrabold text-red-900">
                <ShieldAlert className="h-4 w-4 text-red-600" />
                IPQC 在制冻结评审放行
              </div>

              <div className="grid grid-cols-2 gap-1.5">
                {WIP_RELEASE_DISPOSITIONS.map((opt) => (
                  <button
                    key={opt.value}
                    type="button"
                    onClick={() => setReleaseDisposition(opt.value)}
                    className={`min-h-10 rounded-lg border px-2 text-xs font-bold ${
                      releaseDisposition === opt.value
                        ? 'border-red-700 bg-red-700 text-white'
                        : 'border-red-200 bg-white text-red-900'
                    }`}
                  >
                    {opt.label}
                  </button>
                ))}
              </div>

              <div>
                <label
                  className="mb-1 block text-xs font-semibold text-red-900"
                  htmlFor="si-release-reason"
                >
                  评审解冻放行原因（必填）
                </label>
                <input
                  id="si-release-reason"
                  type="text"
                  value={releaseReason}
                  onChange={(e) => setReleaseReason(e.target.value)}
                  placeholder="填写评审处置意见或返工验证结果"
                  className="h-11 w-full rounded-lg border border-red-300 bg-white px-3 text-sm text-slate-900"
                />
              </div>

              <button
                type="button"
                data-testid="stage-release-wip-btn"
                disabled={!isOnline || !canRelease || releasing}
                onClick={() => void handleReleaseWipFreeze()}
                className="flex min-h-11 w-full items-center justify-center gap-2 rounded-xl bg-red-700 px-4 text-sm font-bold text-white active:bg-red-800 disabled:bg-slate-300 disabled:text-slate-500"
              >
                <Unlock className="h-4 w-4" />
                {releasing ? '解冻提交中...' : '评审解冻放行'}
              </button>
            </section>
          ) : null}
        </div>
      ) : null}
    </PdaShell>
  );
}
