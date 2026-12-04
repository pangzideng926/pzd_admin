import { useCallback, useEffect, useRef, useState } from 'react';
import {
  AlertOctagon,
  CheckCircle2,
  Gavel,
  RefreshCw,
  ShieldAlert,
} from 'lucide-react';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import {
  pdaClosureApi,
  type NcDisposition,
  type NcDto,
  type NonconformingDisposition,
  type NonconformingReviewDto,
} from '@/core/pdaClosureApi';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';

type QualityMode = 'mrb' | 'nc';

const MRB_DISPOSITIONS: Array<{
  value: NonconformingDisposition;
  label: string;
  desc: string;
}> = [
  { value: 'return', label: '退货', desc: '生成采购退货单' },
  { value: 'concession', label: '让步接收', desc: '生成让步入库并解冻' },
  { value: 'scrap', label: '报废', desc: '生成库存报废单' },
];

const NC_DISPOSITIONS: Array<{ value: NcDisposition; label: string }> = [
  { value: 'return', label: '退货' },
  { value: 'concession', label: '让步接收' },
  { value: 'scrap', label: '报废' },
  { value: 'rework', label: '返工' },
  { value: 'sort', label: '挑选' },
];

const NC_STATUS_META: Record<string, { label: string; cls: string }> = {
  Open: { label: '待处理', cls: 'bg-red-100 text-red-800' },
  UnderReview: { label: '评审中', cls: 'bg-amber-100 text-amber-900' },
  Disposed: { label: '已处置', cls: 'bg-blue-100 text-blue-800' },
  Closed: { label: '已关闭', cls: 'bg-emerald-100 text-emerald-800' },
};

const SEVERITY_META: Record<string, { label: string; cls: string }> = {
  critical: { label: '严重', cls: 'bg-red-600 text-white' },
  major: { label: '一般', cls: 'bg-amber-100 text-amber-900' },
  minor: { label: '轻微', cls: 'bg-slate-200 text-slate-700' },
};

const LOCK_STATUS_LABELS: Record<string, string> = {
  locked: '冻结中',
  active: '冻结中',
  released: '已解冻',
};

function formatQty(val?: number | null): string {
  if (typeof val !== 'number' || !Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export default function QualityNcWorkPage() {
  const isOnline = useOnlineStatus();
  const canMrbDispose = usePdaAuthStore((s) => s.can('qm:review:dispose'));
  const canNcDispose = usePdaAuthStore((s) => s.can('qm:nc:dispose'));
  const canNcClose = usePdaAuthStore((s) => s.can('qm:nc:close'));

  const [mode, setMode] = useState<QualityMode>('mrb');
  const [keyword, setKeyword] = useState('');

  // MRB state
  const [mrbStatusFilter, setMrbStatusFilter] = useState<'pending' | 'disposed' | 'ALL'>('pending');
  const [mrbList, setMrbList] = useState<NonconformingReviewDto[]>([]);
  const [selectedMrb, setSelectedMrb] = useState<NonconformingReviewDto | null>(null);
  const [mrbDisposition, setMrbDisposition] = useState<NonconformingDisposition>('return');
  const [mrbReason, setMrbReason] = useState('');
  const [targetWarehouseId, setTargetWarehouseId] = useState<string | undefined>(undefined);
  const [targetLocationId, setTargetLocationId] = useState<string | undefined>(undefined);

  // NC state
  const [ncStatusFilter, setNcStatusFilter] = useState<string>('ALL');
  const [ncList, setNcList] = useState<NcDto[]>([]);
  const [selectedNc, setSelectedNc] = useState<NcDto | null>(null);
  const [ncDisposition, setNcDisposition] = useState<NcDisposition>('rework');
  const [ncReason, setNcReason] = useState('');
  const [ncCloseRemark, setNcCloseRemark] = useState('');
  const [ncReviewing, setNcReviewing] = useState(false);

  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [lastBanner, setLastBanner] = useState<string | null>(null);
  const [lastDocNo, setLastDocNo] = useState<string | null>(null);

  const submitState = usePdaSubmit<{ docNo: string }>({
    actionLabel: mode === 'mrb' ? 'MRB 不合格品处置' : 'NC 质量异常处置',
  });

  const loadMrbList = useCallback(
    async (kwOverride?: string) => {
      setLoading(true);
      setLoadError(null);
      try {
        const kw = kwOverride !== undefined ? kwOverride : keyword;
        const pageData = await pdaClosureApi.getNonconformingReviews({
          status: mrbStatusFilter === 'ALL' ? undefined : mrbStatusFilter,
          keyword: kw.trim() || undefined,
          page: 1,
          pageSize: 30,
        });
        setMrbList(pageData.items);
        return pageData.items;
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载 MRB 不合格品评审单失败';
        setLoadError(msg);
        return [] as NonconformingReviewDto[];
      } finally {
        setLoading(false);
      }
    },
    [keyword, mrbStatusFilter],
  );

  const loadNcList = useCallback(
    async (kwOverride?: string) => {
      setLoading(true);
      setLoadError(null);
      try {
        const kw = kwOverride !== undefined ? kwOverride : keyword;
        const pageData = await pdaClosureApi.getNcList({
          status: ncStatusFilter === 'ALL' ? undefined : ncStatusFilter,
          keyword: kw.trim() || undefined,
          page: 1,
          pageSize: 30,
        });
        setNcList(pageData.items);
        return pageData.items;
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载 NC 质量异常单失败';
        setLoadError(msg);
        return [] as NcDto[];
      } finally {
        setLoading(false);
      }
    },
    [keyword, ncStatusFilter],
  );

  useEffect(() => {
    let cancelled = false;
    if (mode === 'mrb') {
      pdaClosureApi
        .getNonconformingReviews({
          status: mrbStatusFilter === 'ALL' ? undefined : mrbStatusFilter,
          keyword: keyword.trim() || undefined,
          page: 1,
          pageSize: 30,
        })
        .then((pageData) => {
          if (!cancelled) {
            setMrbList(pageData.items);
            setLoadError(null);
          }
        })
        .catch((err: unknown) => {
          if (!cancelled) {
            setLoadError(
              err instanceof Error ? err.message : '加载 MRB 不合格品评审单失败',
            );
          }
        });
    } else {
      pdaClosureApi
        .getNcList({
          status: ncStatusFilter === 'ALL' ? undefined : ncStatusFilter,
          keyword: keyword.trim() || undefined,
          page: 1,
          pageSize: 30,
        })
        .then((pageData) => {
          if (!cancelled) {
            setNcList(pageData.items);
            setLoadError(null);
          }
        })
        .catch((err: unknown) => {
          if (!cancelled) {
            setLoadError(err instanceof Error ? err.message : '加载 NC 质量异常单失败');
          }
        });
    }
    return () => {
      cancelled = true;
    };
  }, [keyword, mode, mrbStatusFilter, ncStatusFilter]);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedMrb?.id ?? 'none'}:${selectedNc?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  useEffect(() => {
    scanHandlerRef.current = async (value: string) => {
      const code = value.trim();
      setKeyword(code);
      if (mode === 'mrb') {
        const items = await loadMrbList(code);
        if (items.length === 0) {
          scanner.setErrorFeedback('未找到匹配的 MRB 不合格品评审单', {
            rawValue: code,
            showOverlay: true,
          });
          return;
        }
        const matched =
          items.find(
            (r) =>
              r.reviewNo.toLowerCase() === code.toLowerCase() ||
              r.iqcDocNo.toLowerCase() === code.toLowerCase(),
          ) ?? items[0];
        setSelectedMrb(matched);
        scanner.setSuccessFeedback(`已定位评审单 ${matched.reviewNo}`, matched.materialName);
        return;
      }

      const items = await loadNcList(code);
      if (items.length === 0) {
        scanner.setErrorFeedback('未找到匹配的 NC 质量异常单', {
          rawValue: code,
          showOverlay: true,
        });
        return;
      }
      const matched =
        items.find((n) => n.ncNo.toLowerCase() === code.toLowerCase()) ?? items[0];
      setSelectedNc(matched);
      scanner.setSuccessFeedback(`已定位异常单 ${matched.ncNo}`, matched.materialName || '-');
    };
  }, [loadMrbList, loadNcList, mode, scanner]);

  const handleMrbDispose = async () => {
    if (!selectedMrb) return;
    const reason = mrbReason.trim();
    if (!reason) {
      scanner.setErrorFeedback('评审处置必须填写处理意见', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    const outcome = await submitState.submit(async () => {
      const disposed = await pdaClosureApi.disposeNonconformingReview(String(selectedMrb.id), {
        disposition: mrbDisposition,
        reason,
        targetWarehouseId:
          mrbDisposition === 'concession' ? targetWarehouseId : undefined,
        targetLocationId:
          mrbDisposition === 'concession' ? targetLocationId : undefined,
      });
      return { docNo: disposed.resultDocNo || disposed.reviewNo, disposed };
    }, `MRB处置-${selectedMrb.reviewNo}`);

    if (outcome.ok && outcome.data) {
      const res = outcome.data as unknown as {
        docNo: string;
        disposed: NonconformingReviewDto;
      };
      const disposed = res.disposed;
      setSelectedMrb(disposed);
      setLastDocNo(disposed.resultDocNo || disposed.reviewNo);
      const downstream = disposed.resultDocNo
        ? `已生成 ${disposed.resultDocTypeName || '下游单据'}：${disposed.resultDocNo}`
        : `评审单 ${disposed.reviewNo} 已处置完成`;
      setLastBanner(downstream);
      scanner.setSuccessFeedback(`MRB 处置完成：${disposed.reviewNo}`, downstream);
      setMrbReason('');
      await loadMrbList();
      scanner.focusInput();
    } else if (outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        showOverlay: true,
      });
    }
  };

  const handleStartNcReview = async () => {
    if (!selectedNc) return;
    setNcReviewing(true);
    try {
      const updated = await pdaClosureApi.startNcReview(String(selectedNc.id));
      setSelectedNc(updated);
      setLastBanner(`异常单 ${updated.ncNo} 已进入评审中`);
      scanner.setSuccessFeedback(`异常单 ${updated.ncNo} 已进入评审`);
      await loadNcList();
      scanner.focusInput();
    } catch (err) {
      const msg = err instanceof Error ? err.message : '进入评审失败';
      scanner.setErrorFeedback(msg, {
        category: 'submit',
        showOverlay: true,
      });
    } finally {
      setNcReviewing(false);
    }
  };

  const handleNcSubmit = async () => {
    if (!selectedNc) return;

    if (selectedNc.status === 'Disposed') {
      const outcome = await submitState.submit(async () => {
        const closed = await pdaClosureApi.closeNc(String(selectedNc.id), {
          remark: ncCloseRemark.trim() || undefined,
        });
        return { docNo: closed.ncNo };
      }, `关闭NC-${selectedNc.ncNo}`);

      if (outcome.ok && outcome.data) {
        setLastDocNo(outcome.data.docNo);
        setLastBanner(`异常单 ${outcome.data.docNo} 已闭环关闭`);
        scanner.setSuccessFeedback(`异常单 ${outcome.data.docNo} 已关闭`);
        setNcCloseRemark('');
        const list = await loadNcList();
        setSelectedNc(list.find((x) => x.id === selectedNc.id) ?? null);
        scanner.focusInput();
      } else if (outcome.error) {
        scanner.setErrorFeedback(outcome.error, {
          category: 'submit',
          showOverlay: true,
        });
      }
      return;
    }

    const outcome = await submitState.submit(async () => {
      const disposed = await pdaClosureApi.disposeNc(String(selectedNc.id), {
        disposition: ncDisposition,
        reason: ncReason.trim() || undefined,
      });
      return { docNo: disposed.ncNo, disposed };
    }, `处置NC-${selectedNc.ncNo}`);

    if (outcome.ok && outcome.data) {
      const res = outcome.data as unknown as { docNo: string; disposed: NcDto };
      setSelectedNc(res.disposed);
      setLastDocNo(res.docNo);
      setLastBanner(`异常单 ${res.docNo} 已完成处置`);
      scanner.setSuccessFeedback(`异常单 ${res.docNo} 处置成功`);
      setNcReason('');
      await loadNcList();
      scanner.focusInput();
    } else if (outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        showOverlay: true,
      });
    }
  };

  return (
    <PdaShell title="不合格品评审与异常处置">
      {/* 双模式切换 */}
      <div className="grid grid-cols-2 gap-2 rounded-xl border border-slate-200 bg-white p-1.5 shadow-xs">
        <button
          type="button"
          data-testid="quality-mode-mrb"
          onClick={() => {
            setMode('mrb');
            setSelectedNc(null);
            setLastBanner(null);
          }}
          className={`inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg text-xs font-bold transition ${
            mode === 'mrb'
              ? 'bg-slate-900 text-white'
              : 'bg-slate-50 text-slate-700 active:bg-slate-100'
          }`}
        >
          <Gavel className="h-4 w-4" />
          MRB 不合格品评审
        </button>
        <button
          type="button"
          data-testid="quality-mode-nc"
          onClick={() => {
            setMode('nc');
            setSelectedMrb(null);
            setLastBanner(null);
          }}
          className={`inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg text-xs font-bold transition ${
            mode === 'nc'
              ? 'bg-slate-900 text-white'
              : 'bg-slate-50 text-slate-700 active:bg-slate-100'
          }`}
        >
          <AlertOctagon className="h-4 w-4" />
          NC 质量异常单
        </button>
      </div>

      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning}
        disabled={!isOnline}
        label="扫评审单号 / 异常单号 / IQC单号 / 批号"
        placeholder="扫入 MRB-... / NC-... / IQC-... 或批号"
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />

      {lastBanner ? (
        <div
          role="status"
          data-testid="quality-nc-success-banner"
          className="flex items-center gap-2 rounded-xl border border-emerald-300 bg-emerald-50 p-3 text-xs font-semibold text-emerald-900"
        >
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
          <span>{lastBanner}</span>
        </div>
      ) : null}

      {loadError ? (
        <div
          role="alert"
          className="rounded-xl border border-red-300 bg-red-50 p-3 text-xs font-semibold text-red-800"
        >
          {loadError}
        </div>
      ) : null}

      {mode === 'mrb' ? (
        <>
          <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between gap-2">
              <div className="flex flex-wrap gap-1.5">
                {(
                  [
                    { key: 'pending', label: '待处置' },
                    { key: 'disposed', label: '已处置' },
                    { key: 'ALL', label: '全部' },
                  ] as const
                ).map((pill) => (
                  <button
                    key={pill.key}
                    type="button"
                    onClick={() => setMrbStatusFilter(pill.key)}
                    className={`min-h-10 rounded-full border px-3 text-xs font-semibold ${
                      mrbStatusFilter === pill.key
                        ? 'border-blue-600 bg-blue-50 text-blue-800'
                        : 'border-slate-200 bg-slate-50 text-slate-600'
                    }`}
                  >
                    {pill.label}
                  </button>
                ))}
              </div>
              <button
                type="button"
                onClick={() => void loadMrbList()}
                disabled={loading}
                className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-3 text-xs font-semibold text-slate-700"
              >
                <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
                刷新
              </button>
            </div>

            {mrbList.length === 0 ? (
              <div className="rounded-lg border border-dashed border-slate-200 p-4 text-center text-xs text-slate-500">
                {loading ? '正在加载 MRB 评审单...' : '暂无符合条件的 MRB 评审单'}
              </div>
            ) : (
              <div className="space-y-2">
                {mrbList.map((row) => {
                  const active = selectedMrb?.id === row.id;
                  const isPending = row.status === 'pending';
                  return (
                    <button
                      key={row.id}
                      type="button"
                      data-testid={`mrb-card-${row.reviewNo}`}
                      onClick={() => {
                        setSelectedMrb(row);
                        setMrbDisposition('return');
                        setMrbReason('');
                        setTargetWarehouseId(undefined);
                        setTargetLocationId(undefined);
                      }}
                      className={`min-h-11 w-full rounded-xl border p-3 text-left transition ${
                        active
                          ? 'border-blue-600 bg-blue-50/70 ring-1 ring-blue-600'
                          : 'border-slate-200 bg-slate-50 active:bg-slate-100'
                      }`}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="text-sm font-extrabold text-slate-900">
                          {row.reviewNo}
                        </span>
                        <span
                          className={`rounded-full px-2 py-0.5 text-[11px] font-bold ${
                            isPending
                              ? 'bg-amber-100 text-amber-900'
                              : 'bg-emerald-100 text-emerald-800'
                          }`}
                        >
                          {isPending ? '待处置' : '已处置'}
                        </span>
                      </div>
                      <div className="mt-1 text-xs font-semibold text-slate-800">
                        {row.materialCode} · {row.materialName}
                      </div>
                      <div className="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[11px] text-slate-600">
                        <span>冻结数量：{formatQty(row.qty)}</span>
                        <span>来源 IQC：{row.iqcDocNo}</span>
                        {row.lotNo ? <span>批次：{row.lotNo}</span> : null}
                      </div>
                      {row.resultDocNo ? (
                        <div className="mt-1 text-[11px] font-semibold text-emerald-700">
                          已生成 {row.resultDocTypeName || '下游单据'}：{row.resultDocNo}
                        </div>
                      ) : null}
                    </button>
                  );
                })}
              </div>
            )}
          </section>

          {selectedMrb && selectedMrb.status === 'pending' ? (
            <div className="space-y-3">
              <section className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
                <div className="border-b border-slate-100 pb-2">
                  <div className="text-sm font-extrabold text-slate-900">
                    评审处置：{selectedMrb.reviewNo}
                  </div>
                  <div className="text-xs text-slate-600">
                    {selectedMrb.materialCode} · {selectedMrb.materialName} · 冻结量{' '}
                    {formatQty(selectedMrb.qty)}
                  </div>
                </div>

                <div className="space-y-1.5">
                  <div className="text-xs font-bold text-slate-700">处置方式（三选一）</div>
                  <div className="grid grid-cols-3 gap-1.5">
                    {MRB_DISPOSITIONS.map((opt) => (
                      <button
                        key={opt.value}
                        type="button"
                        data-testid={`mrb-disp-${opt.value}`}
                        onClick={() => setMrbDisposition(opt.value)}
                        className={`min-h-11 rounded-xl border px-2 py-2 text-center transition ${
                          mrbDisposition === opt.value
                            ? 'border-slate-900 bg-slate-900 text-white'
                            : 'border-slate-300 bg-slate-50 text-slate-800'
                        }`}
                      >
                        <div className="text-xs font-extrabold">{opt.label}</div>
                        <div className="text-[10px] opacity-80">{opt.desc}</div>
                      </button>
                    ))}
                  </div>
                </div>

                {mrbDisposition === 'concession' ? (
                  <PdaWarehouseLocationPicker
                    warehouseId={targetWarehouseId}
                    locationId={targetLocationId}
                    onWarehouseChange={setTargetWarehouseId}
                    onLocationChange={setTargetLocationId}
                    warehouseLabel="让步接收目标仓库（可选）"
                    locationLabel="让步接收目标库位（可选）"
                    scanHint="留空默认原冻结仓位"
                  />
                ) : null}

                <div>
                  <label
                    className="mb-1 block text-xs font-semibold text-slate-700"
                    htmlFor="mrb-reason-input"
                  >
                    处理意见（必填）
                  </label>
                  <textarea
                    id="mrb-reason-input"
                    rows={2}
                    value={mrbReason}
                    onChange={(e) => setMrbReason(e.target.value)}
                    placeholder="填写评审处理结论与依据"
                    className="w-full rounded-lg border border-slate-300 bg-slate-50 p-2.5 text-sm text-slate-900"
                  />
                </div>
              </section>

              <PdaSubmitFooter
                label="提交 MRB 评审处置"
                status={submitState.status}
                isLocked={submitState.isLocked}
                error={submitState.error}
                queryMessage={submitState.queryMessage}
                notFoundConfirmed={submitState.notFoundConfirmed}
                confirmedFromQuery={submitState.confirmedFromQuery}
                disabled={!canMrbDispose}
                onSubmit={() => void handleMrbDispose()}
                onQueryResult={() => void submitState.queryResult()}
                onConfirmReset={submitState.confirmReset}
                docNo={lastDocNo}
                successText="MRB 评审处置已完成"
              />
            </div>
          ) : null}
        </>
      ) : (
        <>
          <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between gap-2">
              <div className="flex flex-wrap gap-1.5">
                {[
                  { key: 'ALL', label: '全部' },
                  { key: 'Open', label: '待处理' },
                  { key: 'UnderReview', label: '评审中' },
                  { key: 'Disposed', label: '已处置' },
                ].map((pill) => (
                  <button
                    key={pill.key}
                    type="button"
                    onClick={() => setNcStatusFilter(pill.key)}
                    className={`min-h-10 rounded-full border px-2.5 text-xs font-semibold ${
                      ncStatusFilter === pill.key
                        ? 'border-blue-600 bg-blue-50 text-blue-800'
                        : 'border-slate-200 bg-slate-50 text-slate-600'
                    }`}
                  >
                    {pill.label}
                  </button>
                ))}
              </div>
              <button
                type="button"
                onClick={() => void loadNcList()}
                disabled={loading}
                className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-3 text-xs font-semibold text-slate-700"
              >
                <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
                刷新
              </button>
            </div>

            {ncList.length === 0 ? (
              <div className="rounded-lg border border-dashed border-slate-200 p-4 text-center text-xs text-slate-500">
                {loading ? '正在加载 NC 质量异常单...' : '暂无符合条件的 NC 质量异常单'}
              </div>
            ) : (
              <div className="space-y-2">
                {ncList.map((nc) => {
                  const active = selectedNc?.id === nc.id;
                  const st = NC_STATUS_META[nc.status] ?? {
                    label: nc.status,
                    cls: 'bg-slate-100 text-slate-700',
                  };
                  const sev = SEVERITY_META[nc.severity] ?? {
                    label: nc.severity,
                    cls: 'bg-slate-200 text-slate-700',
                  };
                  return (
                    <button
                      key={nc.id}
                      type="button"
                      data-testid={`nc-card-${nc.ncNo}`}
                      onClick={() => {
                        setSelectedNc(nc);
                        setNcDisposition(
                          (nc.disposition as NcDisposition) || 'rework',
                        );
                        setNcReason(nc.dispositionReason || '');
                        setNcCloseRemark('');
                      }}
                      className={`min-h-11 w-full rounded-xl border p-3 text-left transition ${
                        active
                          ? 'border-blue-600 bg-blue-50/70 ring-1 ring-blue-600'
                          : 'border-slate-200 bg-slate-50 active:bg-slate-100'
                      }`}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <div className="flex items-center gap-1.5">
                          <span className="rounded bg-slate-900 px-1.5 py-0.5 text-[10px] font-bold text-white">
                            {nc.sourceStage}
                          </span>
                          <span className="text-sm font-extrabold text-slate-900">
                            {nc.ncNo}
                          </span>
                        </div>
                        <div className="flex items-center gap-1">
                          <span
                            className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${sev.cls}`}
                          >
                            {sev.label}
                          </span>
                          <span
                            className={`rounded-full px-2 py-0.5 text-[11px] font-bold ${st.cls}`}
                          >
                            {st.label}
                          </span>
                        </div>
                      </div>

                      <div className="mt-1 text-xs font-semibold text-slate-800">
                        {nc.materialCode ? `${nc.materialCode} · ` : ''}
                        {nc.materialName || '-'} · 不良 {formatQty(nc.defectQty)}
                      </div>

                      <div className="mt-1 flex flex-wrap gap-x-3 gap-y-0.5 text-[11px] text-slate-600">
                        {nc.defectName ? <span>缺陷：{nc.defectName}</span> : null}
                        {nc.reviewNo ? <span>关联评审：{nc.reviewNo}</span> : null}
                        {nc.freezeLockStatus ? (
                          <span className="font-semibold text-red-700">
                            库存：
                            {LOCK_STATUS_LABELS[nc.freezeLockStatus.toLowerCase()] ??
                              nc.freezeLockStatus}
                          </span>
                        ) : null}
                      </div>
                    </button>
                  );
                })}
              </div>
            )}
          </section>

          {selectedNc && selectedNc.status !== 'Closed' ? (
            <div className="space-y-3">
              <section className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
                <div className="flex items-start justify-between gap-2 border-b border-slate-100 pb-2">
                  <div>
                    <div className="text-sm font-extrabold text-slate-900">
                      {selectedNc.ncNo}
                    </div>
                    <div className="text-xs text-slate-600">
                      {selectedNc.sourceStage} · {selectedNc.materialName || '-'} · 不良{' '}
                      {formatQty(selectedNc.defectQty)}
                    </div>
                  </div>
                  <span
                    className={`rounded-full px-2.5 py-0.5 text-xs font-bold ${
                      (NC_STATUS_META[selectedNc.status] ?? NC_STATUS_META.Open).cls
                    }`}
                  >
                    {(NC_STATUS_META[selectedNc.status] ?? { label: selectedNc.status }).label}
                  </span>
                </div>

                {selectedNc.description ? (
                  <div className="rounded-lg bg-slate-50 p-2.5 text-xs text-slate-700">
                    {selectedNc.description}
                  </div>
                ) : null}

                {selectedNc.status === 'Open' ? (
                  <button
                    type="button"
                    data-testid="nc-start-review-btn"
                    disabled={!isOnline || !canNcDispose || ncReviewing}
                    onClick={() => void handleStartNcReview()}
                    className="flex min-h-11 w-full items-center justify-center gap-1.5 rounded-xl border border-amber-500 bg-amber-50 px-4 text-sm font-bold text-amber-900 active:bg-amber-100 disabled:opacity-50"
                  >
                    <ShieldAlert className="h-4 w-4" />
                    {ncReviewing ? '处理中...' : '进入评审'}
                  </button>
                ) : null}

                {selectedNc.status === 'Open' || selectedNc.status === 'UnderReview' ? (
                  <>
                    <div className="space-y-1.5">
                      <div className="text-xs font-bold text-slate-700">处置方式</div>
                      <div className="flex flex-wrap gap-1.5">
                        {NC_DISPOSITIONS.map((opt) => (
                          <button
                            key={opt.value}
                            type="button"
                            data-testid={`nc-disp-${opt.value}`}
                            onClick={() => setNcDisposition(opt.value)}
                            className={`min-h-10 rounded-lg border px-3 text-xs font-bold ${
                              ncDisposition === opt.value
                                ? 'border-slate-900 bg-slate-900 text-white'
                                : 'border-slate-300 bg-slate-50 text-slate-800'
                            }`}
                          >
                            {opt.label}
                          </button>
                        ))}
                      </div>
                    </div>

                    <div>
                      <label
                        className="mb-1 block text-xs font-semibold text-slate-700"
                        htmlFor="nc-dispose-reason"
                      >
                        处置说明
                      </label>
                      <textarea
                        id="nc-dispose-reason"
                        rows={2}
                        value={ncReason}
                        onChange={(e) => setNcReason(e.target.value)}
                        placeholder="填写异常处置方案与原因"
                        className="w-full rounded-lg border border-slate-300 bg-slate-50 p-2.5 text-sm text-slate-900"
                      />
                    </div>
                  </>
                ) : (
                  <div>
                    <label
                      className="mb-1 block text-xs font-semibold text-slate-700"
                      htmlFor="nc-close-remark"
                    >
                      关闭备注（可选）
                    </label>
                    <input
                      id="nc-close-remark"
                      type="text"
                      value={ncCloseRemark}
                      onChange={(e) => setNcCloseRemark(e.target.value)}
                      placeholder="填写闭环验证说明"
                      className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                    />
                  </div>
                )}
              </section>

              <PdaSubmitFooter
                label={selectedNc.status === 'Disposed' ? '关闭异常单' : '提交 NC 处置'}
                status={submitState.status}
                isLocked={submitState.isLocked}
                error={submitState.error}
                queryMessage={submitState.queryMessage}
                notFoundConfirmed={submitState.notFoundConfirmed}
                confirmedFromQuery={submitState.confirmedFromQuery}
                disabled={
                  selectedNc.status === 'Disposed' ? !canNcClose : !canNcDispose
                }
                onSubmit={() => void handleNcSubmit()}
                onQueryResult={() => void submitState.queryResult()}
                onConfirmReset={submitState.confirmReset}
                docNo={lastDocNo}
                successText={
                  selectedNc.status === 'Disposed' ? '质量异常单已关闭' : '质量异常单已处置'
                }
              />
            </div>
          ) : null}
        </>
      )}
    </PdaShell>
  );
}
