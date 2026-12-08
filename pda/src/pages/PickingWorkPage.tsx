import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  Check,
  CheckCircle2,
  MapPin,
  Package,
  PackageCheck,
  RefreshCw,
} from 'lucide-react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import { useOpenQueriedDoc } from '@/flows/useOpenQueriedDoc';
import type {
  PickListDetailDto,
  PickListLineDto,
  PickListSummaryDto,
} from '@/core/pdaTypes';

type PickingTabMode = 'pick' | 'pack';

interface ScannedPickTarget {
  barcodeId?: string;
  barcodeCode?: string;
  materialId?: string;
  scanValue: string;
  label: string;
}

interface PickingDraftState {
  mode: PickingTabMode;
  selectedPick: PickListDetailDto | null;
  selectedLineId: string | null;
  locationConfirmed: boolean;
  scannedTarget: ScannedPickTarget | null;
  pickQtyInput: string;
  verifiedLineIds: Record<string, boolean>;
  packageNo: string;
  carrier: string;
  trackingNo: string;
  boxCountInput: string;
  weightKgInput: string;
  packRemark: string;
}

const PICK_STATUS_LABELS: Record<string, string> = {
  Draft: '草稿',
  Released: '已下达',
  Picking: '拣货中',
  Picked: '已拣完',
  Packed: '已打包',
  Cancelled: '已取消',
};

function formatQty(qty: number): string {
  if (!Number.isFinite(qty)) return '0';
  return Number.isInteger(qty) ? String(qty) : qty.toFixed(4).replace(/\.?0+$/, '');
}

export default function PickingWorkPage({
  lockedMode,
  title = '拣货与复核打包',
  pageKey = 'work-picking',
}: {
  lockedMode?: PickingTabMode;
  title?: string;
  pageKey?: string;
} = {}) {
  const draft = usePdaDraft<PickingDraftState>({
    pagePath:
      lockedMode === 'pack' ? '/out/pack-check' : lockedMode === 'pick' ? '/out/pick' : '/work/picking',
    isEmpty: (d) =>
      !d.selectedPick &&
      !d.locationConfirmed &&
      !d.scannedTarget &&
      d.mode === 'pick' &&
      !d.packageNo &&
      !d.carrier &&
      !d.trackingNo,
  });

  const [mode, setMode] = useState<PickingTabMode>(
    () => lockedMode ?? draft.initialDraft?.mode ?? 'pick',
  );
  const [todos, setTodos] = useState<PickListSummaryDto[]>([]);
  const [selectedPick, setSelectedPick] = useState<PickListDetailDto | null>(
    () => draft.initialDraft?.selectedPick ?? null,
  );
  const [selectedLineId, setSelectedLineId] = useState<string | null>(
    () => draft.initialDraft?.selectedLineId ?? null,
  );

  const [locationConfirmed, setLocationConfirmed] = useState(
    () => draft.initialDraft?.locationConfirmed ?? false,
  );
  const [scannedTarget, setScannedTarget] = useState<ScannedPickTarget | null>(
    () => draft.initialDraft?.scannedTarget ?? null,
  );
  const [pickQtyInput, setPickQtyInput] = useState(
    () => draft.initialDraft?.pickQtyInput ?? '',
  );

  const [shortageOpen, setShortageOpen] = useState(false);
  const [shortQtyInput, setShortQtyInput] = useState('');
  const [shortReason, setShortReason] = useState('');

  const [verifiedLineIds, setVerifiedLineIds] = useState<Record<string, boolean>>(
    () => draft.initialDraft?.verifiedLineIds ?? {},
  );
  const [packageNo, setPackageNo] = useState(() => draft.initialDraft?.packageNo ?? '');
  const [carrier, setCarrier] = useState(() => draft.initialDraft?.carrier ?? '');
  const [trackingNo, setTrackingNo] = useState(() => draft.initialDraft?.trackingNo ?? '');
  const [boxCountInput, setBoxCountInput] = useState(
    () => draft.initialDraft?.boxCountInput ?? '1',
  );
  const [weightKgInput, setWeightKgInput] = useState(
    () => draft.initialDraft?.weightKgInput ?? '',
  );
  const [packRemark, setPackRemark] = useState(() => draft.initialDraft?.packRemark ?? '');

  const submitState = usePdaSubmit<unknown>({
    actionLabel: mode === 'pack' ? '复核打包提交' : '拣货作业提交',
  });

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      selectedPick,
      selectedLineId,
      locationConfirmed,
      scannedTarget,
      pickQtyInput,
      verifiedLineIds,
      packageNo,
      carrier,
      trackingNo,
      boxCountInput,
      weightKgInput,
      packRemark,
    });
  }, [
    boxCountInput,
    carrier,
    saveDraft,
    locationConfirmed,
    mode,
    packRemark,
    packageNo,
    pickQtyInput,
    scannedTarget,
    selectedLineId,
    selectedPick,
    trackingNo,
    verifiedLineIds,
    weightKgInput,
  ]);

  const loadTodos = useCallback(async (tab: PickingTabMode): Promise<PickListSummaryDto[]> => {
    try {
      const list = await pdaApi.getPickingTodos({ mode: tab });
      const items = Array.isArray(list) ? list : [];
      setTodos(items);
      return items;
    } catch {
      setTodos([]);
      return [];
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .getPickingTodos({ mode })
      .then((list) => {
        if (!cancelled) setTodos(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setTodos([]);
      });
    return () => {
      cancelled = true;
    };
  }, [mode]);

  const sortedLines = useMemo<PickListLineDto[]>(() => {
    if (!selectedPick) return [];
    return [...selectedPick.lines].sort((a, b) => a.pickSeq - b.pickSeq);
  }, [selectedPick]);

  const activeLine = useMemo<PickListLineDto | null>(() => {
    if (sortedLines.length === 0) return null;
    if (selectedLineId) {
      const explicit = sortedLines.find(
        (l) => l.id === selectedLineId && l.remainingQty > 0,
      );
      if (explicit) return explicit;
    }
    return sortedLines.find((l) => l.remainingQty > 0) ?? sortedLines[0];
  }, [sortedLines, selectedLineId]);

  const resetLineScanState = useCallback(() => {
    setLocationConfirmed(false);
    setScannedTarget(null);
    setPickQtyInput('');
    setShortageOpen(false);
    setShortQtyInput('');
    setShortReason('');
  }, []);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedPick?.id ?? 'none'}:${activeLine?.id ?? 'none'}:${locationConfirmed ? 'loc' : 'noloc'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleSelectPick = async (summary: PickListSummaryDto) => {
    try {
      const detail = await pdaApi.getPickingDetail(summary.id);
      setSelectedPick(detail);
      setSelectedLineId(null);
      resetLineScanState();
      const verified: Record<string, boolean> = {};
      for (const l of detail.lines) {
        if (l.pickedQty > 0) {
          verified[l.id] = true;
        }
      }
      setVerifiedLineIds(verified);
      scanner.focusInput();
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载拣货单详情失败', {
        category: 'submit',
      });
    }
  };

  const handleModeSwitch = (next: PickingTabMode) => {
    setMode(next);
    setSelectedPick(null);
    setSelectedLineId(null);
    resetLineScanState();
    scanner.focusInput();
  };

  const handleClearDraft = () => {
    draft.clearDraft();
    setMode(lockedMode ?? 'pick');
    setSelectedPick(null);
    setSelectedLineId(null);
    resetLineScanState();
    setVerifiedLineIds({});
    setPackageNo('');
    setCarrier('');
    setTrackingNo('');
    setBoxCountInput('1');
    setWeightKgInput('');
    setPackRemark('');
    scanner.focusInput();
  };

  const handleScanValue = async (value: string) => {
      if (!selectedPick || !activeLine) {
        scanner.setErrorFeedback('请先选择待作业拣货单');
        return;
      }

      if (mode === 'pack') {
        const matched = sortedLines.find(
          (l) =>
            l.materialCode.toLowerCase() === value.toLowerCase() ||
            l.pickedBarcodes.some(
              (b) => b.barcodeCode.toLowerCase() === value.toLowerCase(),
            ),
        );
        if (!matched) {
          scanner.setErrorFeedback(`复核未匹配到本单物料或已拣条码：${value}`, {
            errorCode: 'material_mismatch',
            rawValue: value,
          });
          return;
        }
        setVerifiedLineIds((prev) => ({ ...prev, [matched.id]: true }));
        scanner.setSuccessFeedback(
          `复核通过：${matched.materialCode} (${matched.materialName})`,
          `已拣数量 ${formatQty(matched.pickedQty)}`,
        );
        return;
      }

      try {
        if (!locationConfirmed) {
          const res = await pdaApi.checkScan({
            scanValue: value,
            warehouseId: selectedPick.warehouseId,
            scene: 'pick',
          });

          if (!res.valid || res.kind !== 'location' || !res.location) {
            scanner.setErrorFeedback(
              res.valid
                ? `请先扫描应拣库位「${activeLine.locationCode}」，而非物料/条码`
                : res.reason || '未识别的库位编码',
              {
                errorCode: res.errorCode ?? 'location_mismatch',
                guidance: res.guidance ?? undefined,
                rawValue: value,
              },
            );
            return;
          }

          if (
            res.location.code.toLowerCase() !== activeLine.locationCode.toLowerCase() &&
            res.location.id !== activeLine.locationId
          ) {
            scanner.setErrorFeedback(
              `库位不匹配：应拣库位「${activeLine.locationCode}」，实扫「${res.location.code}」`,
              {
                errorCode: 'location_mismatch',
                rawValue: value,
              },
            );
            return;
          }

          setLocationConfirmed(true);
          scanner.setSuccessFeedback(
            `库位确认成功：${activeLine.locationCode}`,
            `请扫描物料 ${activeLine.materialCode} 或条码标签`,
          );
          return;
        }

        // Step 2: 扫物料或条码
        const res = await pdaApi.checkScan({
          scanValue: value,
          docType: 'sal_delivery',
          expectedMaterialId: activeLine.materialId,
          warehouseId: selectedPick.warehouseId,
          alreadyScannedBarcodes: activeLine.pickedBarcodes.map((b) => b.barcodeCode),
        });

        if (!res.valid) {
          scanner.setErrorFeedback(res.reason || '条码/物料校验失败', {
            errorCode: res.errorCode ?? undefined,
            guidance: res.guidance ?? undefined,
            rawValue: value,
          });
          return;
        }

        if (res.kind === 'location' && res.location) {
          if (
            res.location.code.toLowerCase() !== activeLine.locationCode.toLowerCase() &&
            res.location.id !== activeLine.locationId
          ) {
            scanner.setErrorFeedback(
              `库位不匹配：应拣库位「${activeLine.locationCode}」，实扫「${res.location.code}」`,
              { errorCode: 'location_mismatch', rawValue: value },
            );
            return;
          }
          scanner.setSuccessFeedback(
            `已确认库位：${res.location.code}`,
            `请继续扫描物料 ${activeLine.materialCode} 或条码`,
          );
          return;
        }

        if (res.barcode) {
          if (
            res.barcode.locationId &&
            res.barcode.locationId !== activeLine.locationId
          ) {
            scanner.setErrorFeedback(
              `条码「${res.barcode.code}」所在库位与应拣库位「${activeLine.locationCode}」不一致`,
              { errorCode: 'location_mismatch', rawValue: value },
            );
            return;
          }
          if (
            activeLine.lotNo &&
            (res.barcode.lotNo ?? '') !== activeLine.lotNo
          ) {
            scanner.setErrorFeedback(
              `批号不匹配：应拣「${activeLine.lotNo}」，实扫「${res.barcode.lotNo || '空'}」`,
              { errorCode: 'lot_mismatch', rawValue: value },
            );
            return;
          }
        }

        const defaultQty = Math.min(
          activeLine.remainingQty,
          res.barcode?.qty && res.barcode.qty > 0 ? res.barcode.qty : activeLine.remainingQty,
        );

        setScannedTarget({
          barcodeId: res.barcode?.id,
          barcodeCode: res.barcode?.code,
          materialId: res.material?.id ?? res.barcode?.materialId ?? activeLine.materialId,
          scanValue: value,
          label: res.barcode?.code ?? res.material?.code ?? value,
        });
        setPickQtyInput(formatQty(defaultQty));
        scanner.setSuccessFeedback(
          `条码/物料校验通过：${res.barcode?.code ?? res.material?.code ?? value}`,
          `待拣 ${formatQty(activeLine.remainingQty)}，请确认拣货数量`,
        );
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验异常', {
          rawValue: value,
        });
      }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });
  useOpenQueriedDoc(scanHandlerRef);

  const handleConfirmPick = () => {
    if (!selectedPick || !activeLine) {
      scanner.setErrorFeedback('请先选择待拣货单据', { category: 'validation' });
      return;
    }
    if (!locationConfirmed) {
      scanner.setErrorFeedback(`请先扫描库位「${activeLine.locationCode}」确认位置`, {
        errorCode: 'location_mismatch',
      });
      return;
    }
    if (!scannedTarget) {
      scanner.setErrorFeedback('请先扫描物料或条码标签', { category: 'validation' });
      return;
    }

    const qty = Number(pickQtyInput);
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('请输入大于 0 的拣货数量', { category: 'validation' });
      return;
    }
    if (qty > activeLine.remainingQty) {
      scanner.setErrorFeedback(
        `超拣拦截：确认数量 ${formatQty(qty)} 超过剩余待拣数量 ${formatQty(activeLine.remainingQty)}`,
        { errorCode: 'over_pick' },
      );
      return;
    }

    const currentPick = selectedPick;
    const currentLine = activeLine;
    const target = scannedTarget;

    void submitState.submit(async (key) => {
      const res = await pdaApi.pickLine(
        currentPick.id,
        {
          lineId: currentLine.id,
          qty,
          locationId: currentLine.locationId,
          locationCode: currentLine.locationCode,
          materialId: target.materialId,
          barcodeId: target.barcodeId,
          barcodeCode: target.barcodeCode,
          scanValue: target.scanValue,
          lotNo: currentLine.lotNo || undefined,
        },
        key,
      );
      const updated = res.data;
      if (updated) {
        setSelectedPick(updated);
      }
      resetLineScanState();
      draft.clearDraft();
      scanner.setSuccessFeedback(
        `第 ${currentLine.pickSeq} 行拣货成功 (+${formatQty(qty)})`,
        updated?.status === 'Picked' ? '全部明细已拣货完成，可切换至「复核打包」页签' : undefined,
      );
      await loadTodos(mode);
      scanner.focusInput();
      return res;
    }, `拣货确认 (${currentPick.pickNo})`);
  };

  const handleSubmitShortage = () => {
    if (!selectedPick || !activeLine) return;
    const shortQty = Number(shortQtyInput);
    if (!Number.isFinite(shortQty) || shortQty <= 0) {
      scanner.setErrorFeedback('缺货数量必须大于 0', { category: 'validation' });
      return;
    }
    if (shortQty > activeLine.remainingQty) {
      scanner.setErrorFeedback(
        `缺货数量 ${formatQty(shortQty)} 不能超过剩余待拣数量 ${formatQty(activeLine.remainingQty)}`,
        { category: 'validation' },
      );
      return;
    }
    const reason = shortReason.trim();
    if (!reason) {
      scanner.setErrorFeedback('请填写缺货原因', { category: 'validation' });
      return;
    }

    const currentPick = selectedPick;
    const currentLine = activeLine;

    void submitState.submit(async (key) => {
      const res = await pdaApi.reportPickShortage(
        currentPick.id,
        {
          lineId: currentLine.id,
          shortQty,
          reason,
          createTask: true,
        },
        key,
      );
      if (res.data) {
        setSelectedPick(res.data);
      }
      resetLineScanState();
      draft.clearDraft();
      scanner.setSuccessFeedback(
        `已上报缺货 ${formatQty(shortQty)}`,
        `原因：${reason}`,
      );
      await loadTodos(mode);
      scanner.focusInput();
      return res;
    }, `缺货上报 (${currentPick.pickNo})`);
  };

  const handlePackSubmit = () => {
    if (!selectedPick) {
      scanner.setErrorFeedback('请先选择待打包拣货单', { category: 'validation' });
      return;
    }
    const boxCount = Number(boxCountInput);
    if (!Number.isInteger(boxCount) || boxCount <= 0) {
      scanner.setErrorFeedback('箱数必须为正整数', { category: 'validation' });
      return;
    }
    const weightVal = weightKgInput.trim() ? Number(weightKgInput) : undefined;
    if (weightVal !== undefined && (!Number.isFinite(weightVal) || weightVal < 0)) {
      scanner.setErrorFeedback('重量格式不正确', { category: 'validation' });
      return;
    }

    const pickedLines = sortedLines.filter((l) => l.pickedQty > 0);
    if (pickedLines.length === 0) {
      scanner.setErrorFeedback('已拣数量为 0，无法打包', { category: 'validation' });
      return;
    }

    const unverified = pickedLines.filter((l) => !verifiedLineIds[l.id]);
    if (unverified.length > 0) {
      scanner.setErrorFeedback(`尚有 ${unverified.length} 行已拣明细未完成件数复核`, {
        category: 'validation',
      });
      return;
    }

    const currentPick = selectedPick;
    void submitState.submit(async (key) => {
      const res = await pdaApi.packPickList(
        currentPick.id,
        {
          packageNo: packageNo.trim() || undefined,
          carrier: carrier.trim() || undefined,
          trackingNo: trackingNo.trim() || undefined,
          boxCount,
          weightKg: weightVal,
          remark: packRemark.trim() || undefined,
          packedItems: pickedLines.map((l) => ({
            pickListLineId: l.id,
            materialId: l.materialId,
            materialCode: l.materialCode,
            materialName: l.materialName,
            qty: l.pickedQty,
          })),
        },
        key,
      );
      const docNo = extractSubmitDocNo(res) ?? res.data?.packRecords?.[0]?.packageNo ?? currentPick.pickNo;
      if (res.data) {
        setSelectedPick(res.data);
      }
      setPackageNo('');
      setCarrier('');
      setTrackingNo('');
      setWeightKgInput('');
      setPackRemark('');
      draft.clearDraft();
      scanner.setSuccessFeedback(`复核打包完成：${docNo}`);
      await loadTodos(mode);
      scanner.focusInput();
      return res;
    }, `复核打包 (${currentPick.pickNo})`);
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
            ['pick', '按库位拣货'],
            ['pack', '复核打包'],
          ] as const
        ).map(([m, label]) => (
          <button
            key={m}
            type="button"
            onClick={() => handleModeSwitch(m)}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === m ? 'bg-sky-600 text-white' : 'bg-slate-100 text-slate-700'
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
          mode === 'pack'
            ? '扫描已拣条码或物料码快速复核'
            : !locationConfirmed
              ? `第 1 步：请扫描库位 ${activeLine?.locationCode ?? ''}`
              : `第 2 步：请扫描物料 ${activeLine?.materialCode ?? ''} 或条码`
        }
      />

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between text-xs font-bold text-slate-700">
          <span>{mode === 'pick' ? '待拣货单列表' : '待复核打包拣货单'}</span>
          <button
            type="button"
            onClick={() => void loadTodos(mode)}
            className="inline-flex min-h-10 items-center gap-1 rounded-lg px-3 py-2 text-sky-700 hover:bg-sky-50"
          >
            <RefreshCw className="h-3.5 w-3.5" />
            刷新
          </button>
        </div>

        <div className="max-h-40 space-y-1.5 overflow-y-auto">
          {todos.length === 0 ? (
            <div className="py-2 text-center text-xs text-slate-400">
              暂无{mode === 'pick' ? '待拣货' : '待打包'}单据
            </div>
          ) : (
            todos.map((item) => (
              <button
                key={item.id}
                type="button"
                onClick={() => void handleSelectPick(item)}
                className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                  selectedPick?.id === item.id
                    ? 'border-sky-600 bg-sky-50'
                    : 'border-slate-200 bg-slate-50'
                }`}
              >
                <div>
                  <div className="font-mono font-bold text-slate-900">{item.pickNo}</div>
                  <div className="text-[11px] text-slate-500">
                    {item.warehouseName} · 进度 {formatQty(item.totalPickedQty)} /{' '}
                    {formatQty(item.totalPlanQty)}
                    {item.sourceNo ? ` · 来源 ${item.sourceNo}` : ''}
                  </div>
                </div>
                <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold text-slate-700">
                  {PICK_STATUS_LABELS[item.status] ?? item.status}
                </span>
              </button>
            ))
          )}
        </div>
      </div>

      {selectedPick ? (
        mode === 'pick' ? (
          <div className="space-y-3">
            {activeLine ? (
              <div
                data-testid="active-pick-line-card"
                className="space-y-2.5 rounded-xl border-2 border-sky-500 bg-white p-3 shadow-xs"
              >
                <div className="flex items-center justify-between">
                  <span className="inline-flex items-center gap-1 rounded-md bg-sky-100 px-2 py-0.5 text-xs font-bold text-sky-800">
                    <MapPin className="h-3.5 w-3.5" />
                    序 #{activeLine.pickSeq} · 库位 {activeLine.locationCode}
                  </span>
                  <span className="font-mono text-xs font-bold text-slate-600">
                    待拣 {formatQty(activeLine.remainingQty)} / 计划{' '}
                    {formatQty(activeLine.planQty)}
                  </span>
                </div>

                <div>
                  <div className="text-sm font-bold text-slate-900">
                    {activeLine.materialCode} · {activeLine.materialName}
                  </div>
                  <div className="text-xs text-slate-500">
                    批次：{activeLine.lotNo || '无批号'}
                    {activeLine.expireDate
                      ? ` · 效期 ${activeLine.expireDate.slice(0, 10)}`
                      : ''}
                  </div>
                </div>

                <div className="grid grid-cols-2 gap-2 text-xs">
                  <div
                    className={`rounded-lg border px-2.5 py-2 ${
                      locationConfirmed
                        ? 'border-emerald-300 bg-emerald-50 text-emerald-800'
                        : 'border-amber-300 bg-amber-50 text-amber-900'
                    }`}
                  >
                    1. 库位校验：{locationConfirmed ? '已确认' : '待扫库位'}
                  </div>
                  <div
                    className={`rounded-lg border px-2.5 py-2 ${
                      scannedTarget
                        ? 'border-emerald-300 bg-emerald-50 text-emerald-800'
                        : 'border-slate-200 bg-slate-50 text-slate-600'
                    }`}
                  >
                    2. 物料/条码：{scannedTarget ? scannedTarget.label : '待扫描'}
                  </div>
                </div>

                {activeLine.remainingQty > 0 ? (
                  <div className="space-y-2 pt-1">
                    <div className="flex items-center gap-2">
                      <label
                        htmlFor="pick-qty-input"
                        className="shrink-0 text-xs font-bold text-slate-700"
                      >
                        拣货数量
                      </label>
                      <input
                        id="pick-qty-input"
                        type="number"
                        step="any"
                        min="0"
                        value={pickQtyInput}
                        onChange={(e) => setPickQtyInput(e.target.value)}
                        onBlur={scanner.focusInputIfNotEditing}
                        placeholder={`最大 ${formatQty(activeLine.remainingQty)}`}
                        className="h-10 flex-1 rounded-lg border border-slate-300 px-3 font-mono text-sm"
                      />
                      <button
                        type="button"
                        onClick={handleConfirmPick}
                        disabled={submitState.isLocked}
                        className="inline-flex h-10 items-center justify-center rounded-lg bg-sky-600 px-4 text-xs font-bold text-white active:bg-sky-700 disabled:bg-slate-300"
                      >
                        确认拣货
                      </button>
                    </div>

                    <div className="flex items-center justify-between">
                      <button
                        type="button"
                        onClick={() => {
                          setShortageOpen((prev) => !prev);
                          setShortQtyInput(formatQty(activeLine.remainingQty));
                        }}
                        className="inline-flex min-h-9 items-center gap-1 rounded-lg border border-amber-300 bg-amber-50 px-3 py-1.5 text-xs font-bold text-amber-800"
                      >
                        <AlertTriangle className="h-3.5 w-3.5" />
                        缺货上报
                      </button>
                      {locationConfirmed ? (
                        <button
                          type="button"
                          onClick={resetLineScanState}
                          className="inline-flex min-h-10 items-center px-2 text-xs font-semibold text-slate-500 underline"
                        >
                          重置当前扫码
                        </button>
                      ) : null}
                    </div>

                    {shortageOpen ? (
                      <div
                        data-testid="shortage-report-panel"
                        className="space-y-2 rounded-lg border border-amber-300 bg-amber-50/70 p-2.5 text-xs"
                      >
                        <div className="flex items-center gap-2">
                          <label htmlFor="short-qty-input" className="shrink-0 font-bold">
                            缺货数量
                          </label>
                          <input
                            id="short-qty-input"
                            type="number"
                            step="any"
                            min="0"
                            value={shortQtyInput}
                            onChange={(e) => setShortQtyInput(e.target.value)}
                            className="h-9 flex-1 rounded border border-amber-300 bg-white px-2.5 font-mono"
                          />
                        </div>
                        <div className="flex flex-wrap gap-1.5">
                          {['货位无货', '实物破损', '批号不符'].map((preset) => (
                            <button
                              key={preset}
                              type="button"
                              onClick={() => setShortReason(preset)}
                              className="min-h-10 rounded border border-amber-300 bg-white px-3 py-1.5 text-[11px] font-semibold text-amber-900"
                            >
                              {preset}
                            </button>
                          ))}
                        </div>
                        <input
                          type="text"
                          value={shortReason}
                          onChange={(e) => setShortReason(e.target.value)}
                          placeholder="请输入缺货原因"
                          aria-label="缺货原因"
                          className="h-9 w-full rounded border border-amber-300 bg-white px-2.5"
                        />
                        <div className="flex justify-end gap-2">
                          <button
                            type="button"
                            onClick={() => setShortageOpen(false)}
                            className="h-9 rounded border border-slate-300 bg-white px-3 font-semibold"
                          >
                            取消
                          </button>
                          <button
                            type="button"
                            onClick={handleSubmitShortage}
                            disabled={submitState.isLocked}
                            className="h-9 rounded bg-amber-600 px-3 font-bold text-white"
                          >
                            提交缺货记录
                          </button>
                        </div>
                      </div>
                    ) : null}
                  </div>
                ) : (
                  <div className="flex items-center justify-between rounded-lg bg-emerald-50 px-3 py-2 text-xs font-bold text-emerald-800">
                    <span className="inline-flex items-center gap-1">
                      <CheckCircle2 className="h-4 w-4" />
                      本行已拣货/结清
                    </span>
                    {selectedPick.status === 'Picked' ? (
                      <button
                        type="button"
                        onClick={() => setMode('pack')}
                        className="min-h-10 rounded bg-emerald-600 px-3 py-1.5 text-white"
                      >
                        去复核打包
                      </button>
                    ) : null}
                  </div>
                )}
              </div>
            ) : null}

            <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
              <div className="text-xs font-bold text-slate-700">
                动线库位拣货明细（按库位编码升序，共 {sortedLines.length} 行）
              </div>
              <div className="space-y-1.5">
                {sortedLines.map((line) => (
                  <button
                    key={line.id}
                    type="button"
                    onClick={() => {
                      setSelectedLineId(line.id);
                      resetLineScanState();
                    }}
                    className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                      activeLine?.id === line.id
                        ? 'border-sky-600 bg-sky-50'
                        : 'border-slate-200 bg-slate-50'
                    }`}
                  >
                    <div>
                      <div className="font-bold text-slate-900">
                        #{line.pickSeq} [{line.locationCode}] {line.materialCode}
                      </div>
                      <div className="text-[11px] text-slate-500">
                        {line.materialName}
                        {line.lotNo ? ` · 批号 ${line.lotNo}` : ''}
                      </div>
                    </div>
                    <div className="text-right font-mono">
                      <div className="font-bold text-slate-900">
                        {formatQty(line.pickedQty)} / {formatQty(line.planQty)}
                      </div>
                      {line.shortQty > 0 ? (
                        <div className="text-[11px] text-amber-700">
                          缺 {formatQty(line.shortQty)}
                        </div>
                      ) : null}
                    </div>
                  </button>
                ))}
              </div>
            </div>
          </div>
        ) : (
          <div className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between">
              <div className="flex items-center gap-1.5 text-sm font-bold text-slate-900">
                <Package className="h-4 w-4 text-sky-600" />
                复核打包 · {selectedPick.pickNo}
              </div>
              <span className="font-mono text-xs font-bold text-emerald-700">
                已拣总计 {formatQty(selectedPick.totalPickedQty)}
              </span>
            </div>

            <div className="space-y-1.5">
              {sortedLines
                .filter((l) => l.pickedQty > 0)
                .map((line) => {
                  const checked = Boolean(verifiedLineIds[line.id]);
                  return (
                    <button
                      key={line.id}
                      type="button"
                      role="checkbox"
                      aria-checked={checked}
                      onClick={() =>
                        setVerifiedLineIds((prev) => ({
                          ...prev,
                          [line.id]: !prev[line.id],
                        }))
                      }
                      className={`flex min-h-11 w-full cursor-pointer items-center justify-between rounded-lg border px-3 py-2 text-left text-xs transition ${
                        checked
                          ? 'border-sky-600 bg-sky-50'
                          : 'border-slate-200 bg-slate-50'
                      }`}
                    >
                      <div className="flex items-center gap-2.5">
                        <span
                          aria-hidden="true"
                          className={`inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md border ${
                            checked
                              ? 'border-sky-600 bg-sky-600 text-white'
                              : 'border-slate-300 bg-white text-transparent'
                          }`}
                        >
                          <Check className="h-4 w-4 stroke-[3]" />
                        </span>
                        <div>
                          <div className="font-bold text-slate-900">
                            {line.materialCode} · {line.materialName}
                          </div>
                          <div className="text-[11px] text-slate-500">
                            库位 {line.locationCode}
                            {line.lotNo ? ` · 批号 ${line.lotNo}` : ''}
                          </div>
                        </div>
                      </div>
                      <span className="font-mono font-bold text-slate-900">
                        {formatQty(line.pickedQty)} 件
                      </span>
                    </button>
                  );
                })}
            </div>

            <div className="grid grid-cols-2 gap-2 text-xs">
              <div className="space-y-1">
                <label htmlFor="pack-package-no" className="font-semibold text-slate-700">
                  箱号 / 包裹号
                </label>
                <input
                  id="pack-package-no"
                  type="text"
                  value={packageNo}
                  onChange={(e) => setPackageNo(e.target.value)}
                  placeholder="留空自动发号"
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5"
                />
              </div>
              <div className="space-y-1">
                <label htmlFor="pack-carrier" className="font-semibold text-slate-700">
                  承运商
                </label>
                <input
                  id="pack-carrier"
                  type="text"
                  value={carrier}
                  onChange={(e) => setCarrier(e.target.value)}
                  placeholder="如：顺丰速运"
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5"
                />
              </div>
              <div className="space-y-1">
                <label htmlFor="pack-tracking-no" className="font-semibold text-slate-700">
                  运单号
                </label>
                <input
                  id="pack-tracking-no"
                  type="text"
                  value={trackingNo}
                  onChange={(e) => setTrackingNo(e.target.value)}
                  placeholder="扫描或输入运单号"
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5"
                />
              </div>
              <div className="space-y-1">
                <label htmlFor="pack-box-count" className="font-semibold text-slate-700">
                  打包箱数
                </label>
                <input
                  id="pack-box-count"
                  type="number"
                  min="1"
                  value={boxCountInput}
                  onChange={(e) => setBoxCountInput(e.target.value)}
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5 font-mono"
                />
              </div>
              <div className="space-y-1">
                <label htmlFor="pack-weight-kg" className="font-semibold text-slate-700">
                  重量 (kg)
                </label>
                <input
                  id="pack-weight-kg"
                  type="number"
                  step="any"
                  min="0"
                  value={weightKgInput}
                  onChange={(e) => setWeightKgInput(e.target.value)}
                  placeholder="选填"
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5 font-mono"
                />
              </div>
              <div className="space-y-1">
                <label htmlFor="pack-remark" className="font-semibold text-slate-700">
                  打包备注
                </label>
                <input
                  id="pack-remark"
                  type="text"
                  value={packRemark}
                  onChange={(e) => setPackRemark(e.target.value)}
                  placeholder="选填"
                  className="h-9 w-full rounded-lg border border-slate-300 px-2.5"
                />
              </div>
            </div>

            {selectedPick.packRecords.length > 0 ? (
              <div className="space-y-1 rounded-lg border border-emerald-200 bg-emerald-50 p-2.5 text-xs text-emerald-900">
                <div className="flex items-center gap-1 font-bold">
                  <PackageCheck className="h-4 w-4" />
                  已打包记录
                </div>
                {selectedPick.packRecords.map((rec) => (
                  <div key={rec.id} className="font-mono text-[11px]">
                    {rec.packageNo} · {rec.carrier || '-'} · {rec.trackingNo || '-'} ·{' '}
                    {rec.boxCount} 箱
                  </div>
                ))}
              </div>
            ) : null}

            <PdaSubmitFooter
              label="提交复核打包"
              status={submitState.status}
              isLocked={submitState.isLocked}
              error={submitState.error}
              queryMessage={submitState.queryMessage}
              notFoundConfirmed={submitState.notFoundConfirmed}
              confirmedFromQuery={submitState.confirmedFromQuery}
              disabled={selectedPick.status === 'Packed'}
              onSubmit={handlePackSubmit}
              onQueryResult={() => void submitState.queryResult()}
              onConfirmReset={submitState.confirmReset}
              docNo={submitState.docNo}
              successText="复核打包提交成功"
            />
          </div>
        )
      ) : null}
    </PdaShell>
  );
}
