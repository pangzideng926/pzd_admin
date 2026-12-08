import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  ArrowRightLeft,
  CheckCircle2,
  MapPin,
  RefreshCw,
  Sparkles,
} from 'lucide-react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import type {
  LookupLocationDto,
  LookupMaterialDto,
  PutawayRecommendResultDto,
  ReplenishTaskDto,
} from '@/core/pdaTypes';

type WorkTabMode = 'putaway' | 'replenishment';

interface PutawayReplenishDraftState {
  mode: WorkTabMode;
  warehouseId?: string;
  fromLocationId?: string;
  materialId: string;
  lotNo: string;
  putawayQty: string;
  recommend: PutawayRecommendResultDto | null;
  actualLocationId: string;
  actualLocationCode: string;
  overrideReason: string;
  selectedTask: ReplenishTaskDto | null;
  fromConfirmed: boolean;
  toConfirmed: boolean;
  replenishQtyInput: string;
}

function formatQty(qty: number): string {
  if (!Number.isFinite(qty)) return '0';
  return Number.isInteger(qty) ? String(qty) : qty.toFixed(4).replace(/\.?0+$/, '');
}

const REPLENISH_STATUS_LABELS: Record<string, string> = {
  Open: '待补货',
  InProgress: '补货中',
  Completed: '已完成',
  Cancelled: '已取消',
};

const MATCH_TYPE_LABELS: Record<string, string> = {
  rule: '策略规则命中',
  material_default: '物料默认仓位回退',
  empty_location: '空库位回退',
  warehouse_fallback: '仓内可用库位回退',
};

export default function PutawayReplenishWorkPage({
  lockedMode,
  title = '上架与补货作业',
  pageKey = 'work-putaway-replenish',
}: {
  lockedMode?: WorkTabMode;
  title?: string;
  pageKey?: string;
} = {}) {
  const draft = usePdaDraft<PutawayReplenishDraftState>({
    pagePath:
      lockedMode === 'replenishment'
        ? '/inv/replenish'
        : lockedMode === 'putaway'
          ? '/in/putaway'
          : '/work/putaway-replenish',
    isEmpty: (d) =>
      !d.warehouseId &&
      !d.fromLocationId &&
      !d.materialId &&
      !d.lotNo &&
      !d.recommend &&
      !d.actualLocationId &&
      !d.selectedTask &&
      d.mode === 'putaway',
  });

  const [mode, setMode] = useState<WorkTabMode>(
    () => lockedMode ?? draft.initialDraft?.mode ?? 'putaway',
  );

  // ==================== 上架推荐与确认状态 ====================
  const [materials, setMaterials] = useState<LookupMaterialDto[]>([]);
  const [locations, setLocations] = useState<LookupLocationDto[]>([]);
  const [warehouseId, setWarehouseId] = useState<string | undefined>(
    () => draft.initialDraft?.warehouseId,
  );
  const [fromLocationId, setFromLocationId] = useState<string | undefined>(
    () => draft.initialDraft?.fromLocationId,
  );
  const [materialId, setMaterialId] = useState<string>(
    () => draft.initialDraft?.materialId ?? '',
  );
  const [lotNo, setLotNo] = useState(() => draft.initialDraft?.lotNo ?? '');
  const [putawayQty, setPutawayQty] = useState(() => draft.initialDraft?.putawayQty ?? '1');
  const [recommend, setRecommend] = useState<PutawayRecommendResultDto | null>(
    () => draft.initialDraft?.recommend ?? null,
  );
  const [recommending, setRecommending] = useState(false);

  const [actualLocationId, setActualLocationId] = useState<string>(
    () => draft.initialDraft?.actualLocationId ?? '',
  );
  const [actualLocationCode, setActualLocationCode] = useState<string>(
    () => draft.initialDraft?.actualLocationCode ?? '',
  );
  const [overrideReason, setOverrideReason] = useState(
    () => draft.initialDraft?.overrideReason ?? '',
  );

  // ==================== 补货移库状态 ====================
  const [tasks, setTasks] = useState<ReplenishTaskDto[]>([]);
  const [selectedTask, setSelectedTask] = useState<ReplenishTaskDto | null>(
    () => draft.initialDraft?.selectedTask ?? null,
  );
  const [fromConfirmed, setFromConfirmed] = useState(
    () => draft.initialDraft?.fromConfirmed ?? false,
  );
  const [toConfirmed, setToConfirmed] = useState(
    () => draft.initialDraft?.toConfirmed ?? false,
  );
  const [replenishQtyInput, setReplenishQtyInput] = useState(
    () => draft.initialDraft?.replenishQtyInput ?? '',
  );

  const submitState = usePdaSubmit<unknown>({
    actionLabel: mode === 'putaway' ? '上架确认提交' : '补货移库过账',
  });

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      warehouseId,
      fromLocationId,
      materialId,
      lotNo,
      putawayQty,
      recommend,
      actualLocationId,
      actualLocationCode,
      overrideReason,
      selectedTask,
      fromConfirmed,
      toConfirmed,
      replenishQtyInput,
    });
  }, [
    actualLocationCode,
    actualLocationId,
    saveDraft,
    fromConfirmed,
    fromLocationId,
    lotNo,
    materialId,
    mode,
    overrideReason,
    putawayQty,
    recommend,
    replenishQtyInput,
    selectedTask,
    toConfirmed,
    warehouseId,
  ]);

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .lookupMaterials()
      .then((list) => {
        if (!cancelled && Array.isArray(list)) {
          setMaterials(list);
        }
      })
      .catch(() => {
        if (!cancelled) setMaterials([]);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (!warehouseId) {
      return;
    }
    let cancelled = false;
    pdaApi
      .lookupLocations(warehouseId)
      .then((list) => {
        if (!cancelled && Array.isArray(list)) {
          setLocations(list);
        }
      })
      .catch(() => {
        if (!cancelled) setLocations([]);
      });
    return () => {
      cancelled = true;
    };
  }, [warehouseId]);

  const effectiveLocations = useMemo(
    () => (warehouseId ? locations : []),
    [warehouseId, locations],
  );

  const loadReplenishTasks = useCallback(async () => {
    try {
      const items = await pdaApi.getReplenishmentTodos({
        warehouseId: warehouseId || undefined,
      });
      setTasks(Array.isArray(items) ? items : []);
    } catch {
      setTasks([]);
    }
  }, [warehouseId]);

  useEffect(() => {
    if (mode !== 'replenishment') {
      return;
    }
    let cancelled = false;
    pdaApi
      .getReplenishmentTodos({
        warehouseId: warehouseId || undefined,
      })
      .then((items) => {
        if (!cancelled) {
          setTasks(Array.isArray(items) ? items : []);
        }
      })
      .catch(() => {
        if (!cancelled) setTasks([]);
      });
    return () => {
      cancelled = true;
    };
  }, [mode, warehouseId]);

  const isOverridden = useMemo(() => {
    if (!recommend || !actualLocationId) return false;
    return actualLocationId !== recommend.recommendedLocationId;
  }, [recommend, actualLocationId]);

  const resetTaskSteps = useCallback((task: ReplenishTaskDto | null) => {
    setFromConfirmed(false);
    setToConfirmed(false);
    setReplenishQtyInput(task ? formatQty(task.planQty) : '');
  }, []);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${warehouseId ?? ''}:${selectedTask?.id ?? ''}:${fromConfirmed ? '1' : '0'}:${toConfirmed ? '1' : '0'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleClearDraft = () => {
    draft.clearDraft();
    setMode(lockedMode ?? 'putaway');
    setWarehouseId(undefined);
    setFromLocationId(undefined);
    setMaterialId('');
    setLotNo('');
    setPutawayQty('1');
    setRecommend(null);
    setActualLocationId('');
    setActualLocationCode('');
    setOverrideReason('');
    setSelectedTask(null);
    setFromConfirmed(false);
    setToConfirmed(false);
    setReplenishQtyInput('');
    scanner.focusInput();
  };

  const handleScanValue = async (value: string) => {
      if (mode === 'putaway') {
        try {
          const res = await pdaApi.checkScan({
            scanValue: value,
            warehouseId,
            scene: 'query',
          });

          if (!res.valid && !res.matched) {
            scanner.setErrorFeedback(res.reason || `未识别的条码或库位：${value}`, {
              errorCode: res.errorCode ?? 'unknown',
              guidance: res.guidance ?? undefined,
              rawValue: value,
            });
            return;
          }

          if (res.kind === 'warehouse' && res.warehouse) {
            setWarehouseId(res.warehouse.id);
            setFromLocationId(undefined);
            setRecommend(null);
            scanner.setSuccessFeedback(`已切换仓库：${res.warehouse.code} - ${res.warehouse.name}`);
            return;
          }

          if (res.kind === 'location' && res.location) {
            if (res.location.isFrozen) {
              scanner.setErrorFeedback(`库位「${res.location.code}」已冻结，禁止上架`, {
                errorCode: 'location_frozen',
                rawValue: value,
              });
              return;
            }
            if (!warehouseId) {
              setWarehouseId(res.location.warehouseId);
            }
            setActualLocationId(res.location.id);
            setActualLocationCode(res.location.code);
            if (recommend && res.location.id !== recommend.recommendedLocationId) {
              scanner.setSuccessFeedback(
                `已扫描覆盖库位：${res.location.code}`,
                `推荐库位为 ${recommend.recommendedLocationCode}，请填写覆盖原因`,
              );
            } else {
              scanner.setSuccessFeedback(`已确认目标上架库位：${res.location.code}`);
            }
            return;
          }

          if (res.kind === 'material' && res.material) {
            setMaterialId(res.material.id);
            scanner.setSuccessFeedback(`已识别物料：${res.material.code} - ${res.material.name}`);
            return;
          }

          if (res.barcode) {
            if (res.barcode.materialId) setMaterialId(res.barcode.materialId);
            if (res.barcode.lotNo) setLotNo(res.barcode.lotNo);
            if (res.barcode.qty > 0) setPutawayQty(formatQty(res.barcode.qty));
            if (res.barcode.warehouseId && !warehouseId) setWarehouseId(res.barcode.warehouseId);
            if (res.barcode.locationId && !fromLocationId) setFromLocationId(res.barcode.locationId);
            scanner.setSuccessFeedback(
              `已识别条码：${res.barcode.code}`,
              `${res.barcode.materialCode ?? ''} · 数量 ${formatQty(res.barcode.qty)}`,
            );
            return;
          }

          scanner.setErrorFeedback(`无法用于上架作业的扫码类型：${res.kind}`, { rawValue: value });
        } catch (err) {
          scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码解析异常', {
            rawValue: value,
          });
        }
        return;
      }

      // 补货移库扫码核验
      if (!selectedTask) {
        scanner.setErrorFeedback('请先选择待执行的补货任务');
        return;
      }

      try {
        const res = await pdaApi.checkScan({
          scanValue: value,
          warehouseId: selectedTask.warehouseId,
          scene: 'move',
        });

        if (!res.valid || res.kind !== 'location' || !res.location) {
          scanner.setErrorFeedback(
            res.valid
              ? `请扫描库位条码（${!fromConfirmed ? selectedTask.fromLocationCode : selectedTask.toLocationCode}）`
              : res.reason || '未识别的库位编码',
            {
              errorCode: res.errorCode ?? 'location_mismatch',
              guidance: res.guidance ?? undefined,
              rawValue: value,
            },
          );
          return;
        }

        if (!fromConfirmed) {
          if (
            res.location.id !== selectedTask.fromLocationId &&
            res.location.code.toLowerCase() !== selectedTask.fromLocationCode.toLowerCase()
          ) {
            scanner.setErrorFeedback(
              `源存储位不匹配：应扫「${selectedTask.fromLocationCode}」，实扫「${res.location.code}」`,
              { errorCode: 'location_mismatch', rawValue: value },
            );
            return;
          }
          setFromConfirmed(true);
          scanner.setSuccessFeedback(
            `源存储位已确认：${selectedTask.fromLocationCode}`,
            `请继续扫描目标拣货位「${selectedTask.toLocationCode}」`,
          );
          return;
        }

        if (!toConfirmed) {
          if (
            res.location.id !== selectedTask.toLocationId &&
            res.location.code.toLowerCase() !== selectedTask.toLocationCode.toLowerCase()
          ) {
            scanner.setErrorFeedback(
              `目标拣货位不匹配：应扫「${selectedTask.toLocationCode}」，实扫「${res.location.code}」`,
              { errorCode: 'location_mismatch', rawValue: value },
            );
            return;
          }
          setToConfirmed(true);
          scanner.setSuccessFeedback(
            `目标拣货位已确认：${selectedTask.toLocationCode}`,
            `核对补货数量 ${replenishQtyInput} 后提交移库过账`,
          );
        }
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验异常', {
          rawValue: value,
        });
      }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });

  const handleRecommend = async () => {
    if (!warehouseId) {
      scanner.setErrorFeedback('请先选择目标仓库', { category: 'validation' });
      return;
    }
    if (!materialId) {
      scanner.setErrorFeedback('请先选择或扫描物料', { category: 'validation' });
      return;
    }
    const qty = Number(putawayQty);
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('上架数量必须大于 0', { category: 'validation' });
      return;
    }

    setRecommending(true);
    try {
      const res = await pdaApi.recommendPutaway({
        warehouseId,
        materialId,
        lotNo: lotNo.trim() || undefined,
        qty,
        excludeLocationId: fromLocationId || undefined,
      });
      setRecommend(res);
      setActualLocationId(res.recommendedLocationId);
      setActualLocationCode(res.recommendedLocationCode);
      setOverrideReason('');
      scanner.setSuccessFeedback(
        `推荐上架库位：${res.recommendedLocationCode}`,
        res.matchedRuleCode ? `命中规则 ${res.matchedRuleCode}` : MATCH_TYPE_LABELS[res.matchType] ?? res.matchType,
      );
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '获取推荐库位失败', {
        category: 'submit',
      });
    } finally {
      setRecommending(false);
    }
  };

  const handleConfirmPutaway = () => {
    if (!warehouseId || !materialId) {
      scanner.setErrorFeedback('请先选择仓库和物料', { category: 'validation' });
      return;
    }
    if (!actualLocationId && !actualLocationCode.trim()) {
      scanner.setErrorFeedback('请先获取推荐库位或扫描实际目标上架库位', { category: 'validation' });
      return;
    }
    const qty = Number(putawayQty);
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('上架数量必须大于 0', { category: 'validation' });
      return;
    }
    if (isOverridden && !overrideReason.trim()) {
      scanner.setErrorFeedback('覆盖推荐库位时请填写覆盖原因', { category: 'validation' });
      return;
    }

    void submitState.submit(async (key) => {
      const res = await pdaApi.confirmPutaway(
        {
          warehouseId,
          materialId,
          lotNo: lotNo.trim() || undefined,
          qty,
          fromLocationId: fromLocationId || undefined,
          matchedRuleId: recommend?.matchedRuleId ?? undefined,
          recommendedLocationId: recommend?.recommendedLocationId ?? undefined,
          recommendedLocationCode: recommend?.recommendedLocationCode ?? undefined,
          actualLocationId: actualLocationId || undefined,
          actualLocationCode: actualLocationCode || undefined,
          overrideReason: overrideReason.trim() || undefined,
          sourcePage: 'pda_putaway',
        },
        key,
      );
      scanner.setSuccessFeedback(
        `上架确认成功：${res.data?.log.actualLocationCode ?? actualLocationCode}`,
        res.data?.log.isOverridden ? '已记录库位覆盖留痕' : '已按推荐库位完成上架',
      );
      setRecommend(null);
      setOverrideReason('');
      draft.clearDraft();
      scanner.focusInput();
      return res;
    }, '上架确认');
  };

  const handleExecuteReplenish = () => {
    if (!selectedTask) {
      scanner.setErrorFeedback('请先选择补货任务单', { category: 'validation' });
      return;
    }
    if (!fromConfirmed) {
      scanner.setErrorFeedback(`请先扫描源存储位「${selectedTask.fromLocationCode}」`, {
        errorCode: 'location_mismatch',
      });
      return;
    }
    if (!toConfirmed) {
      scanner.setErrorFeedback(`请先扫描目标拣货位「${selectedTask.toLocationCode}」`, {
        errorCode: 'location_mismatch',
      });
      return;
    }
    const qty = Number(replenishQtyInput);
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('补货数量必须大于 0', { category: 'validation' });
      return;
    }

    const currentTask = selectedTask;
    void submitState.submit(async (key) => {
      const res = await pdaApi.executeReplenishmentTask(
        currentTask.id,
        {
          fromLocationId: currentTask.fromLocationId,
          fromLocationCode: currentTask.fromLocationCode,
          toLocationId: currentTask.toLocationId,
          toLocationCode: currentTask.toLocationCode,
          qty,
          lotNo: currentTask.lotNo || undefined,
        },
        key,
      );
      const docNo = extractSubmitDocNo(res) ?? currentTask.taskNo;
      scanner.setSuccessFeedback(
        `补货任务 ${docNo} 已过账完成`,
        `${currentTask.fromLocationCode} → ${currentTask.toLocationCode} (${formatQty(qty)})`,
      );
      setSelectedTask(null);
      resetTaskSteps(null);
      draft.clearDraft();
      await loadReplenishTasks();
      scanner.focusInput();
      return res;
    }, `补货过账 (${currentTask.taskNo})`);
  };

  return (
    <PdaShell title={title} pageKey={pageKey}>
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      {lockedMode ? null : (
      <div className="grid grid-cols-2 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['putaway', '策略推荐上架'],
            ['replenishment', '补货移库任务'],
          ] as const
        ).map(([tab, label]) => (
          <button
            key={tab}
            type="button"
            onClick={() => {
              setMode(tab);
              submitState.confirmReset();
              scanner.focusInput();
            }}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === tab ? 'bg-cyan-600 text-white' : 'bg-slate-100 text-slate-700'
            }`}
          >
            {label}
          </button>
        ))}
      </div>
      )}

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
          mode === 'putaway'
            ? '扫描物料条码 / 仓库码 / 实际目标库位码'
            : !selectedTask
              ? '请先从下方选择补货任务'
              : !fromConfirmed
                ? `第 1 步：扫描源存储位 ${selectedTask.fromLocationCode}`
                : `第 2 步：扫描目标拣货位 ${selectedTask.toLocationCode}`
        }
      />

      {mode === 'putaway' ? (
        <div className="space-y-3">
          <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <PdaWarehouseLocationPicker
              warehouseId={warehouseId}
              locationId={fromLocationId}
              onWarehouseChange={(id) => {
                setWarehouseId(id);
                setRecommend(null);
              }}
              onLocationChange={setFromLocationId}
              warehouseLabel="上架仓库"
              locationLabel="源暂存位（可选，填则自动移库）"
            />

            <div className="grid grid-cols-2 gap-2">
              <div>
                <label
                  htmlFor="putaway-material-select"
                  className="mb-1 block text-xs font-semibold text-slate-600"
                >
                  上架物料
                </label>
                <select
                  id="putaway-material-select"
                  aria-label="上架物料"
                  value={materialId}
                  onChange={(e) => {
                    setMaterialId(e.target.value);
                    setRecommend(null);
                  }}
                  className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm"
                >
                  <option value="">-- 选择物料 --</option>
                  {materials.map((m) => (
                    <option key={m.id} value={m.id}>
                      {m.code} - {m.name}
                    </option>
                  ))}
                </select>
              </div>
              <div>
                <label
                  htmlFor="putaway-qty-input"
                  className="mb-1 block text-xs font-semibold text-slate-600"
                >
                  上架数量
                </label>
                <input
                  id="putaway-qty-input"
                  aria-label="上架数量"
                  type="number"
                  step="any"
                  min="0"
                  value={putawayQty}
                  onChange={(e) => setPutawayQty(e.target.value)}
                  onBlur={scanner.focusInputIfNotEditing}
                  className="h-11 w-full rounded-lg border border-slate-300 px-3 font-mono text-sm"
                />
              </div>
            </div>

            <div className="flex items-end gap-2">
              <div className="flex-1">
                <label
                  htmlFor="putaway-lot-input"
                  className="mb-1 block text-xs font-semibold text-slate-600"
                >
                  批号（可选）
                </label>
                <input
                  id="putaway-lot-input"
                  aria-label="批号"
                  type="text"
                  value={lotNo}
                  onChange={(e) => setLotNo(e.target.value)}
                  placeholder="批号管控物料填写"
                  className="h-10 w-full rounded-lg border border-slate-300 px-3 text-sm"
                />
              </div>
              <button
                type="button"
                onClick={() => void handleRecommend()}
                disabled={recommending}
                className="inline-flex h-10 items-center gap-1.5 rounded-lg bg-cyan-600 px-3.5 text-xs font-bold text-white active:bg-cyan-700 disabled:bg-slate-300"
              >
                <Sparkles className="h-4 w-4" />
                获取推荐库位
              </button>
            </div>
          </div>

          {recommend ? (
            <div
              data-testid="putaway-recommend-card"
              className="space-y-2 rounded-xl border-2 border-cyan-500 bg-cyan-50/40 p-3 shadow-xs"
            >
              <div className="flex items-center justify-between">
                <span className="inline-flex items-center gap-1 text-xs font-bold text-cyan-800">
                  <MapPin className="h-4 w-4" />
                  推荐库位：{recommend.recommendedLocationCode}（{recommend.recommendedLocationName}）
                </span>
                <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold text-cyan-800">
                  {recommend.matchedRuleCode
                    ? `规则 ${recommend.matchedRuleCode}`
                    : MATCH_TYPE_LABELS[recommend.matchType] ?? recommend.matchType}
                </span>
              </div>

              {recommend.candidates.length > 1 ? (
                <div className="flex flex-wrap gap-1.5">
                  {recommend.candidates.slice(0, 5).map((c) => (
                    <button
                      key={c.locationId}
                      type="button"
                      onClick={() => {
                        setActualLocationId(c.locationId);
                        setActualLocationCode(c.locationCode);
                        scanner.focusInput();
                      }}
                      className={`min-h-10 rounded-md border px-3 py-1.5 font-mono text-[11px] font-semibold ${
                        actualLocationId === c.locationId
                          ? 'border-cyan-600 bg-cyan-600 text-white'
                          : 'border-slate-300 bg-white text-slate-700'
                      }`}
                    >
                      {c.locationCode}
                      {c.isEmpty ? '(空)' : ''}
                    </button>
                  ))}
                </div>
              ) : null}
            </div>
          ) : null}

          <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <label
              htmlFor="putaway-actual-loc-select"
              className="block text-xs font-bold text-slate-700"
            >
              实际目标上架库位（可扫码或下拉覆盖）
            </label>
            <select
              id="putaway-actual-loc-select"
              aria-label="实际目标上架库位"
              value={actualLocationId}
              onChange={(e) => {
                const loc = effectiveLocations.find((l) => l.id === e.target.value);
                setActualLocationId(e.target.value);
                setActualLocationCode(loc?.code ?? '');
              }}
              className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm"
            >
              <option value="">-- 选择或扫码确认库位 --</option>
              {effectiveLocations.map((loc) => (
                <option key={loc.id} value={loc.id} disabled={loc.isFrozen}>
                  {loc.code} - {loc.name}
                </option>
              ))}
            </select>

            {isOverridden ? (
              <div
                data-testid="putaway-override-box"
                className="space-y-1.5 rounded-lg border border-amber-300 bg-amber-50 p-2.5"
              >
                <div className="flex items-center gap-1 text-xs font-bold text-amber-800">
                  <AlertTriangle className="h-3.5 w-3.5" />
                  已覆盖推荐库位（{recommend?.recommendedLocationCode} → {actualLocationCode}）
                </div>
                <input
                  type="text"
                  aria-label="覆盖原因"
                  value={overrideReason}
                  onChange={(e) => setOverrideReason(e.target.value)}
                  placeholder="请输入覆盖原因（如：推荐库位通道拥堵）"
                  className="h-10 w-full rounded border border-amber-300 bg-white px-2.5 text-xs"
                />
              </div>
            ) : null}
          </div>

          <PdaSubmitFooter
            label="确认上架并留痕"
            status={submitState.status}
            isLocked={submitState.isLocked}
            error={submitState.error}
            queryMessage={submitState.queryMessage}
            notFoundConfirmed={submitState.notFoundConfirmed}
            confirmedFromQuery={submitState.confirmedFromQuery}
            onSubmit={handleConfirmPutaway}
            onQueryResult={() => void submitState.queryResult()}
            onConfirmReset={submitState.confirmReset}
            docNo={submitState.docNo}
            successText="上架确认已完成"
          />
        </div>
      ) : (
        <div className="space-y-3">
          <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between text-xs font-bold text-slate-700">
              <span>待执行补货任务（{tasks.length} 条）</span>
              <button
                type="button"
                onClick={() => void loadReplenishTasks()}
                className="inline-flex min-h-10 items-center gap-1 rounded-lg px-3 py-2 text-cyan-700 hover:bg-cyan-50"
              >
                <RefreshCw className="h-3.5 w-3.5" />
                刷新
              </button>
            </div>

            <div className="max-h-44 space-y-1.5 overflow-y-auto">
              {tasks.length === 0 ? (
                <div className="py-3 text-center text-xs text-slate-400">暂无待执行补货任务</div>
              ) : (
                tasks.map((t) => (
                  <button
                    key={t.id}
                    type="button"
                    onClick={() => {
                      setSelectedTask(t);
                      resetTaskSteps(t);
                      submitState.confirmReset();
                      scanner.focusInput();
                    }}
                    className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                      selectedTask?.id === t.id
                        ? 'border-cyan-600 bg-cyan-50'
                        : 'border-slate-200 bg-slate-50'
                    }`}
                  >
                    <div>
                      <div className="font-mono font-bold text-slate-900">{t.taskNo}</div>
                      <div className="text-[11px] text-slate-600">
                        {t.materialCode} · {t.fromLocationCode} → {t.toLocationCode} · 计划{' '}
                        {formatQty(t.planQty)}
                      </div>
                    </div>
                    <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold text-cyan-800">
                      {REPLENISH_STATUS_LABELS[t.status] ?? t.status}
                    </span>
                  </button>
                ))
              )}
            </div>
          </div>

          {selectedTask ? (
            <div
              data-testid="active-replenish-task-card"
              className="space-y-2.5 rounded-xl border-2 border-cyan-500 bg-white p-3 shadow-xs"
            >
              <div className="flex items-center justify-between">
                <span className="inline-flex items-center gap-1 text-xs font-bold text-cyan-800">
                  <ArrowRightLeft className="h-4 w-4" />
                  {selectedTask.taskNo} · {selectedTask.warehouseName}
                </span>
                <span className="font-mono text-xs font-bold text-slate-700">
                  计划 {formatQty(selectedTask.planQty)}
                </span>
              </div>

              <div className="text-sm font-bold text-slate-900">
                {selectedTask.materialCode} · {selectedTask.materialName}
              </div>

              <div className="grid grid-cols-2 gap-2 text-xs">
                <div
                  className={`rounded-lg border px-2.5 py-2 ${
                    fromConfirmed
                      ? 'border-emerald-300 bg-emerald-50 text-emerald-800'
                      : 'border-amber-300 bg-amber-50 text-amber-900'
                  }`}
                >
                  1. 源存储位 {selectedTask.fromLocationCode}：
                  {fromConfirmed ? '已扫描确认' : '待扫存储位'}
                </div>
                <div
                  className={`rounded-lg border px-2.5 py-2 ${
                    toConfirmed
                      ? 'border-emerald-300 bg-emerald-50 text-emerald-800'
                      : 'border-slate-200 bg-slate-50 text-slate-600'
                  }`}
                >
                  2. 目标拣货位 {selectedTask.toLocationCode}：
                  {toConfirmed ? '已扫描确认' : '待扫拣货位'}
                </div>
              </div>

              <div className="flex items-center gap-2">
                <label
                  htmlFor="replenish-qty-input"
                  className="shrink-0 text-xs font-bold text-slate-700"
                >
                  实际补货数量
                </label>
                <input
                  id="replenish-qty-input"
                  aria-label="实际补货数量"
                  type="number"
                  step="any"
                  min="0"
                  value={replenishQtyInput}
                  onChange={(e) => setReplenishQtyInput(e.target.value)}
                  onBlur={scanner.focusInputIfNotEditing}
                  className="h-10 flex-1 rounded-lg border border-slate-300 px-3 font-mono text-sm"
                />
                {fromConfirmed && toConfirmed ? (
                  <span className="inline-flex items-center gap-1 text-xs font-bold text-emerald-700">
                    <CheckCircle2 className="h-4 w-4" />
                    双库位已核验
                  </span>
                ) : null}
              </div>

              <PdaSubmitFooter
                label="确认补货移库过账"
                status={submitState.status}
                isLocked={submitState.isLocked}
                error={submitState.error}
                queryMessage={submitState.queryMessage}
                notFoundConfirmed={submitState.notFoundConfirmed}
                confirmedFromQuery={submitState.confirmedFromQuery}
                onSubmit={handleExecuteReplenish}
                onQueryResult={() => void submitState.queryResult()}
                onConfirmReset={submitState.confirmReset}
                docNo={submitState.docNo}
                successText="补货移库已过账"
              />
            </div>
          ) : null}
        </div>
      )}
    </PdaShell>
  );
}
