import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import {
  buildOfflineLineMetaFromEntries,
  buildSubmitPayloadFromEntries,
  getScannedContainers,
  mergeScanResultIntoEntries,
  type ScannedEntry,
} from '@/core/pdaScanHelpers';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import { useOpenQueriedDoc } from '@/flows/useOpenQueriedDoc';
import type { PdaDocumentDetailDto, PdaTodoDocDto } from '@/core/pdaTypes';

type OtherScrapMode = 'oth_in' | 'oth_out' | 'inv_scrap';

const SCRAP_REASON_PRESETS = [
  { label: '质量不良', scrapType: 'quality_defect' },
  { label: '生产损耗', scrapType: 'other' },
  { label: '过期报废', scrapType: 'expired' },
  { label: '破损报废', scrapType: 'damaged' },
  { label: '呆滞报废', scrapType: 'obsolete' },
  { label: '其他', scrapType: 'other' },
] as const;

const PRESET_LABELS = new Set<string>(SCRAP_REASON_PRESETS.map((p) => p.label));

interface OtherScrapDraftState {
  mode: OtherScrapMode;
  selectedApply: PdaDocumentDetailDto | null;
  scannedEntries: ScannedEntry[];
  warehouseId?: string;
  locationId?: string;
  toWarehouseId?: string;
  toLocationId?: string;
  disposalMode: 'scrap_out' | 'scrap_transfer_in';
  scrapType: string;
  selectedReasonPreset?: string;
  reason: string;
}

export default function OtherScrapWorkPage({
  lockedMode,
  title = '其他出入库与报废',
  pageKey = 'work-other',
}: {
  lockedMode?: OtherScrapMode;
  title?: string;
  pageKey?: string;
} = {}) {
  const params = usePdaAuthStore((s) => s.params);
  const scrapRequireApproval = Boolean(params?.scrapPdaRequireApproval);

  const draftPath =
    lockedMode === 'oth_out'
      ? '/out/other'
      : lockedMode === 'inv_scrap'
        ? '/out/scrap'
        : lockedMode === 'oth_in'
          ? '/in/other'
          : '/work/other';
  const draft = usePdaDraft<OtherScrapDraftState>({
    pagePath: draftPath,
    isEmpty: (d) =>
      !d.selectedApply &&
      d.scannedEntries.length === 0 &&
      !d.warehouseId &&
      !d.locationId &&
      !d.toWarehouseId &&
      !d.toLocationId &&
      d.mode === 'oth_in' &&
      !d.selectedReasonPreset &&
      !d.reason,
  });

  const [mode, setMode] = useState<OtherScrapMode>(
    () => lockedMode ?? draft.initialDraft?.mode ?? 'oth_in',
  );
  const [todos, setTodos] = useState<PdaTodoDocDto[]>([]);
  const [selectedApply, setSelectedApply] = useState<PdaDocumentDetailDto | null>(
    () => draft.initialDraft?.selectedApply ?? null,
  );
  const [scannedEntries, setScannedEntries] = useState<ScannedEntry[]>(
    () => draft.initialDraft?.scannedEntries ?? [],
  );
  const [warehouseId, setWarehouseId] = useState<string | undefined>(
    () => draft.initialDraft?.warehouseId,
  );
  const [locationId, setLocationId] = useState<string | undefined>(
    () => draft.initialDraft?.locationId,
  );
  const [toWarehouseId, setToWarehouseId] = useState<string | undefined>(
    () => draft.initialDraft?.toWarehouseId,
  );
  const [toLocationId, setToLocationId] = useState<string | undefined>(
    () => draft.initialDraft?.toLocationId,
  );

  // Scrap fields
  const [disposalMode, setDisposalMode] = useState<'scrap_out' | 'scrap_transfer_in'>(
    () => draft.initialDraft?.disposalMode ?? 'scrap_out',
  );
  const [scrapType, setScrapType] = useState(
    () => draft.initialDraft?.scrapType ?? 'quality_defect',
  );
  const [selectedReasonPreset, setSelectedReasonPreset] = useState<string>(
    () => draft.initialDraft?.selectedReasonPreset ?? '',
  );
  const [reason, setReason] = useState(() => draft.initialDraft?.reason ?? '');

  const submitState = usePdaSubmit({ actionLabel: '其他出入与报废提交' });
  const enqueueOffline = usePdaOfflineQueueStore((s) => s.enqueue);

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      selectedApply,
      scannedEntries,
      warehouseId,
      locationId,
      toWarehouseId,
      toLocationId,
      disposalMode,
      scrapType,
      selectedReasonPreset,
      reason,
    });
  }, [
    disposalMode,
    saveDraft,
    locationId,
    mode,
    reason,
    scannedEntries,
    scrapType,
    selectedApply,
    selectedReasonPreset,
    toLocationId,
    toWarehouseId,
    warehouseId,
  ]);

  const applyDocType =
    mode === 'oth_in' ? 'oth_in_apply' : mode === 'oth_out' ? 'oth_out_apply' : 'inv_scrap';

  const loadTodos = useCallback(async (dt: string): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos(dt);
      const items = Array.isArray(list) ? list : [];
      setTodos(items);
      return items;
    } catch {
      setTodos([]);
      return [];
    }
  }, []);

  const refreshActiveSelection = useCallback(
    async (activeDoc: PdaDocumentDetailDto | null, dt: string) => {
      const nextTodos = await loadTodos(dt);
      if (!activeDoc) return;
      if (!nextTodos.some((t) => t.id === activeDoc.id)) {
        setSelectedApply(null);
        return;
      }
      try {
        const refreshed = await pdaApi.getDocument(activeDoc.docType || dt, activeDoc.id);
        setSelectedApply(refreshed.progress === 2 ? null : refreshed);
      } catch {
        setSelectedApply(null);
      }
    },
    [loadTodos],
  );

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .getTodos(applyDocType)
      .then((list) => {
        if (!cancelled) setTodos(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setTodos([]);
      });
    return () => {
      cancelled = true;
    };
  }, [applyDocType]);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedApply?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleModeSwitch = (nextMode: OtherScrapMode) => {
    setMode(nextMode);
    setSelectedApply(null);
    setScannedEntries([]);
    scanner.focusInput();
  };

  const handleClearDraft = () => {
    draft.clearDraft();
    setMode(lockedMode ?? 'oth_in');
    setSelectedApply(null);
    setScannedEntries([]);
    setWarehouseId(undefined);
    setLocationId(undefined);
    setToWarehouseId(undefined);
    setToLocationId(undefined);
    setDisposalMode('scrap_out');
    setScrapType('quality_defect');
    setSelectedReasonPreset('');
    setReason('');
    scanner.focusInput();
  };

  const handleSelectTodo = async (todo: PdaTodoDocDto) => {
    try {
      const detail = await pdaApi.getDocument(todo.docType || applyDocType, todo.id);
      setSelectedApply(detail);
      if (detail.warehouseId) setWarehouseId(detail.warehouseId);
      if (mode === 'inv_scrap') {
        const existingType = detail.extraFields?.scrap_type;
        if (typeof existingType === 'string' && existingType.trim()) {
          setScrapType(existingType.trim());
        }
        const existingReason =
          (typeof detail.extraFields?.scrap_reason === 'string'
            ? detail.extraFields.scrap_reason
            : undefined) ?? detail.remark;
        if (existingReason && existingReason.trim() && !reason.trim()) {
          setReason(existingReason.trim());
        }
      }
      scanner.focusInput();
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载单据失败', {
        category: 'submit',
        showOverlay: false,
      });
    }
  };

  const handleSelectReasonPreset = (presetLabel: string, presetType: string) => {
    setScrapType(presetType);
    setSelectedReasonPreset(presetLabel);
    if (presetLabel === '其他') {
      if (PRESET_LABELS.has(reason.trim())) {
        setReason('');
      }
    } else if (!reason.trim() || PRESET_LABELS.has(reason.trim())) {
      setReason(presetLabel);
    }
  };

  const handleScanValue = async (value: string) => {
    try {
      const isExistingDoc = selectedApply?.docType === mode;
      const res = await pdaApi.checkScan({
        scanValue: value,
        docType: mode,
        documentId: isExistingDoc ? selectedApply?.id : undefined,
        sourceDocType: isExistingDoc ? undefined : selectedApply?.docType,
        sourceDocId: isExistingDoc ? undefined : selectedApply?.id,
        warehouseId,
        alreadyScannedContainers: getScannedContainers(scannedEntries),
        alreadyScannedBarcodes: scannedEntries
          .filter((e) => Boolean(e.barcodeCode))
          .map((e) => e.barcodeCode),
      });

      const isLotMaterialOutbound =
        (mode === 'oth_out' || mode === 'inv_scrap') &&
        ((res.kind === 'material' &&
          res.material?.controlType?.toLowerCase() === 'lot') ||
          res.errorCode === 'lot_required');

      if (isLotMaterialOutbound) {
        const matLabel = res.material?.code || res.material?.name || value;
        scanner.setErrorFeedback(
          `物料 ${matLabel} 为批次管控，请直接扫描批次条码或批号`,
          {
            errorCode: 'lot_required',
            guidance:
              '出库/报废作业不允许空批号提交批次管控物料，请扫描批次条码（L-...）或批号。',
            rawValue: value,
            showOverlay: false,
          },
        );
        return;
      }

      if (!res.valid) {
        scanner.setErrorFeedback(res.reason || '扫码校验失败', {
          errorCode: res.errorCode ?? undefined,
          guidance: res.guidance ?? undefined,
          rawValue: value,
        });
        return;
      }

      if (res.kind === 'warehouse' && res.warehouse) {
        setWarehouseId(res.warehouse.id);
        setLocationId(res.warehouse.defaultLocationId ?? undefined);
        scanner.setSuccessFeedback(
          `已切换仓库：${res.warehouse.code} - ${res.warehouse.name}`,
        );
        return;
      }

      if (res.kind === 'location' && res.location) {
        setWarehouseId(res.location.warehouseId);
        setLocationId(res.location.id);
        scanner.setSuccessFeedback(
          `已切换库位：${res.location.code} (${res.location.name})`,
        );
        return;
      }

      const merged = mergeScanResultIntoEntries(
        scannedEntries,
        res,
        selectedApply?.lines,
      );
      if (!merged.ok) {
        scanner.setErrorFeedback(merged.error || '扫码校验失败', {
          errorCode: res.errorCode ?? undefined,
          guidance: res.guidance ?? undefined,
          rawValue: value,
        });
        return;
      }
      setScannedEntries(merged.entries);
      scanner.setSuccessFeedback(`已加入 ${merged.addedCount} 条明细`, value);
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码失败', {
        rawValue: value,
      });
    }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });
  useOpenQueriedDoc(scanHandlerRef);

  const effectiveScrapReason =
    reason.trim() ||
    (selectedReasonPreset && selectedReasonPreset !== '其他' ? selectedReasonPreset : '');

  const validateScrapReason = (): boolean => {
    if (mode !== 'inv_scrap') return true;
    if (selectedReasonPreset === '其他' && !reason.trim()) {
      scanner.setErrorFeedback('已选择「其他」，请填写具体报废原因说明', {
        category: 'validation',
        showOverlay: false,
      });
      return false;
    }
    if (!effectiveScrapReason) {
      scanner.setErrorFeedback('请选择报废原因预设或填写具体报废原因说明', {
        category: 'validation',
        showOverlay: false,
      });
      return false;
    }
    return true;
  };

  const handleSubmit = () => {
    if (!validateScrapReason()) {
      return;
    }

    if (mode === 'inv_scrap' && selectedApply && selectedApply.docType === 'inv_scrap') {
      const activeDoc = selectedApply;
      void submitState.submit(async (key) => {
        const res = await pdaApi.executeDocumentAction(
          'inv_scrap',
          activeDoc.id,
          'Audit',
          {
            expectedVersion: activeDoc.version,
            reason: effectiveScrapReason,
            payload: {
              disposalMode,
              toWarehouseId,
              toLocationId,
              scrapType,
              scrapReason: effectiveScrapReason,
            },
          },
          key,
        );
        const docNo = extractSubmitDocNo(res) ?? activeDoc.docNo;
        draft.clearDraft();
        scanner.setSuccessFeedback(`报废审核成功：${docNo}`);
        await refreshActiveSelection(activeDoc, applyDocType);
        scanner.focusInput();
        return res;
      }, `审核报废 (${activeDoc.docNo})`);
      return;
    }

    if (scannedEntries.length === 0) {
      scanner.setErrorFeedback('请先扫描条码或容器', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }

    const activeDoc = selectedApply;
    const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
      warehouseId,
      locationId,
      toWarehouseId: mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in' ? toWarehouseId : undefined,
      toLocationId: mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in' ? toLocationId : undefined,
      sourcePage: activeDoc?.docType,
      sourceId: activeDoc?.id,
      allowAutoGenerateUnit: mode === 'oth_in',
    });

    const isScrapPendingApproval = mode === 'inv_scrap' && scrapRequireApproval;
    const modeLabel =
      mode === 'oth_in'
        ? '其他入库'
        : mode === 'oth_out'
          ? '其他出库'
          : isScrapPendingApproval
            ? '报废草稿提交'
            : '报废执行';

    void submitState.submit(async (key) => {
      const res = await pdaApi.submitDocument(
        mode,
        {
          sourceDocType: activeDoc?.docType,
          sourceDocId: activeDoc?.id,
          warehouseId: warehouseId ?? activeDoc?.warehouseId,
          toWarehouseId:
            mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in'
              ? toWarehouseId
              : undefined,
          noSource: !activeDoc,
          submitAndExecute: mode === 'inv_scrap' ? !scrapRequireApproval : true,
          remark: mode === 'inv_scrap' ? effectiveScrapReason : reason.trim() || undefined,
          extraFields:
            mode === 'inv_scrap'
              ? {
                  disposal_mode: disposalMode,
                  scrap_type: scrapType,
                  scrap_reason: effectiveScrapReason,
                }
              : { biz_reason: reason.trim() || 'PDA 现场作业' },
          lines,
          barcodes,
        },
        key,
      );
      const docNo = extractSubmitDocNo(res);
      setScannedEntries([]);
      draft.clearDraft();
      scanner.setSuccessFeedback(
        isScrapPendingApproval
          ? `已提交报废草稿待审核${docNo ? `：${docNo}` : ''}`
          : `${modeLabel}提交成功${docNo ? `：${docNo}` : ''}`,
      );
      await refreshActiveSelection(activeDoc, applyDocType);
      scanner.focusInput();
      return res;
    }, modeLabel);
  };

  const handleOfflineEnqueue = () => {
    if (!validateScrapReason()) {
      return;
    }

    if (mode === 'inv_scrap' && selectedApply && selectedApply.docType === 'inv_scrap') {
      const activeDoc = selectedApply;
      enqueueOffline({
        actionLabel: `审核报废 (${activeDoc.docNo})`,
        summary: `${activeDoc.docNo} · ${effectiveScrapReason}`,
        method: 'POST',
        endpoint: `/pda/documents/inv_scrap/${encodeURIComponent(activeDoc.id)}/actions/Audit`,
        body: {
          expectedVersion: activeDoc.version,
          reason: effectiveScrapReason,
          payload: {
            disposalMode,
            toWarehouseId,
            toLocationId,
            scrapType,
            scrapReason: effectiveScrapReason,
          },
        },
        lineMeta: activeDoc.lines.map((l) => ({
          materialId: l.materialId,
          materialCode: l.materialCode ?? undefined,
          materialName: l.materialName ?? undefined,
          lotNo: l.lotNo ?? undefined,
          qty: l.qty,
        })),
      });
    } else {
      if (scannedEntries.length === 0) {
        scanner.setErrorFeedback('请先扫描条码或容器', {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }

      const activeDoc = selectedApply;
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId,
        locationId,
        toWarehouseId:
          mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in'
            ? toWarehouseId
            : undefined,
        toLocationId:
          mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in'
            ? toLocationId
            : undefined,
        sourcePage: activeDoc?.docType,
        sourceId: activeDoc?.id,
        allowAutoGenerateUnit: mode === 'oth_in',
      });

      const isScrapPendingApproval = mode === 'inv_scrap' && scrapRequireApproval;
      const modeLabel =
        mode === 'oth_in'
          ? '其他入库'
          : mode === 'oth_out'
            ? '其他出库'
            : isScrapPendingApproval
              ? '报废草稿提交'
              : '报废执行';

      enqueueOffline({
        actionLabel: activeDoc ? `${modeLabel} (${activeDoc.docNo})` : modeLabel,
        summary: `${activeDoc?.docNo ?? '无源作业'} · ${scannedEntries.length} 条明细`,
        method: 'POST',
        endpoint: `/pda/documents/${encodeURIComponent(mode)}/submit`,
        body: {
          sourceDocType: activeDoc?.docType,
          sourceDocId: activeDoc?.id,
          warehouseId: warehouseId ?? activeDoc?.warehouseId,
          toWarehouseId:
            mode === 'inv_scrap' && disposalMode === 'scrap_transfer_in'
              ? toWarehouseId
              : undefined,
          noSource: !activeDoc,
          submitAndExecute: mode === 'inv_scrap' ? !scrapRequireApproval : true,
          remark: mode === 'inv_scrap' ? effectiveScrapReason : reason.trim() || undefined,
          extraFields:
            mode === 'inv_scrap'
              ? {
                  disposal_mode: disposalMode,
                  scrap_type: scrapType,
                  scrap_reason: effectiveScrapReason,
                }
              : { biz_reason: reason.trim() || 'PDA 现场作业' },
          lines,
          barcodes,
        },
        lineMeta: buildOfflineLineMetaFromEntries(lines, scannedEntries),
      });
    }

    setScannedEntries([]);
    setSelectedApply(null);
    setSelectedReasonPreset('');
    setReason('');
    draft.clearDraft();
    scanner.setSuccessFeedback('已加入待确认，恢复网络后逐笔确认');
    scanner.focusInput();
  };

  return (
    <PdaShell title={title} pageKey={pageKey}>
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      {lockedMode ? null : (
      <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['oth_in', '其他入库'],
            ['oth_out', '其他出库'],
            ['inv_scrap', '报废执行'],
          ] as const
        ).map(([m, label]) => (
          <button
            key={m}
            type="button"
            onClick={() => handleModeSwitch(m)}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === m ? 'bg-orange-600 text-white' : 'bg-slate-100 text-slate-700'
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
      />

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between text-xs font-bold text-slate-700">
          <span>
            {mode === 'inv_scrap' ? '待执行报废单（或直接扫码新建）' : '可选申请单据（可无源直接作业）'}
          </span>
          <button
            type="button"
            onClick={() => void loadTodos(applyDocType)}
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-orange-700 hover:bg-orange-50"
          >
            刷新
          </button>
        </div>
        {todos.length > 0 ? (
          <div className="max-h-32 space-y-1 overflow-y-auto">
            {todos.map((doc) => (
              <button
                key={doc.id}
                type="button"
                onClick={() => void handleSelectTodo(doc)}
                className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                  selectedApply?.id === doc.id
                    ? 'border-orange-600 bg-orange-50'
                    : 'border-slate-200 bg-slate-50'
                }`}
              >
                <span className="font-mono font-bold">{doc.docNo}</span>
                <span>{selectedApply?.id === doc.id ? '已关联' : '选择'}</span>
              </button>
            ))}
          </div>
        ) : (
          <div className="text-xs text-slate-400">暂无待办单据，可直接扫码作业</div>
        )}
      </div>

      <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <PdaWarehouseLocationPicker
          warehouseId={warehouseId}
          locationId={locationId}
          onWarehouseChange={setWarehouseId}
          onLocationChange={setLocationId}
          warehouseLabel={mode === 'oth_in' ? '入库仓库' : '作业仓库'}
          locationLabel={mode === 'oth_in' ? '入库库位' : '作业库位'}
        />

        {mode === 'inv_scrap' ? (
          <>
            {scrapRequireApproval ? (
              <div
                data-testid="scrap-approval-notice"
                className="rounded-lg border border-amber-300 bg-amber-50 px-3 py-2 text-xs font-semibold text-amber-900"
              >
                当前需审批：提交后生成报废草稿单待审核
              </div>
            ) : (
              <div
                data-testid="scrap-direct-notice"
                className="rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-1.5 text-[11px] font-semibold text-emerald-800"
              >
                当前为直过账模式：提交后立即审核扣减库存
              </div>
            )}

            <div className="grid grid-cols-2 gap-2 pt-1 text-xs">
              <button
                type="button"
                onClick={() => {
                  setDisposalMode('scrap_out');
                  scanner.focusInput();
                }}
                className={`h-10 rounded-lg font-bold ${
                  disposalMode === 'scrap_out'
                    ? 'bg-red-600 text-white'
                    : 'bg-slate-100 text-slate-700'
                }`}
              >
                报废核销
              </button>
              <button
                type="button"
                onClick={() => {
                  setDisposalMode('scrap_transfer_in');
                  scanner.focusInput();
                }}
                className={`h-10 rounded-lg font-bold ${
                  disposalMode === 'scrap_transfer_in'
                    ? 'bg-red-600 text-white'
                    : 'bg-slate-100 text-slate-700'
                }`}
              >
                转废品仓
              </button>
            </div>

            {disposalMode === 'scrap_transfer_in' ? (
              <PdaWarehouseLocationPicker
                warehouseId={toWarehouseId}
                locationId={toLocationId}
                onWarehouseChange={setToWarehouseId}
                onLocationChange={setToLocationId}
                warehouseLabel="目标废品仓"
                locationLabel="目标废品库位"
              />
            ) : null}

            <div
              data-testid="scrap-reason-section"
              className="space-y-2 rounded-lg border border-red-200 bg-red-50/40 p-2.5"
            >
              <div className="text-xs font-bold text-red-900">
                报废类型与原因（请选择预设原因，选「其他」须补充说明）
              </div>

              <div className="grid grid-cols-3 gap-1.5">
                {SCRAP_REASON_PRESETS.map((preset) => (
                  <button
                    key={preset.label}
                    type="button"
                    onClick={() => handleSelectReasonPreset(preset.label, preset.scrapType)}
                    className={`min-h-10 rounded-lg border px-2 py-1.5 text-xs font-semibold ${
                      selectedReasonPreset === preset.label
                        ? 'border-red-600 bg-red-600 text-white'
                        : 'border-slate-200 bg-white text-slate-700'
                    }`}
                  >
                    {preset.label}
                  </button>
                ))}
              </div>

              <select
                aria-label="报废类型"
                value={scrapType}
                onChange={(e) => setScrapType(e.target.value)}
                className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-xs font-medium"
              >
                <option value="quality_defect">质量缺陷</option>
                <option value="expired">过期报废</option>
                <option value="damaged">损坏</option>
                <option value="obsolete">呆滞淘汰</option>
                <option value="other">其他原因</option>
              </select>

              <input
                type="text"
                aria-label="报废原因说明"
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                onBlur={scanner.focusInputIfNotEditing}
                placeholder={
                  selectedReasonPreset === '其他'
                    ? '已选「其他」，请填写具体报废原因说明（必填）'
                    : '请选择预设原因（选「其他」须补充说明）'
                }
                className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-xs"
              />
              <div className="text-[11px] text-slate-600">
                请选择预设原因（选「其他」须补充说明）
              </div>
            </div>
          </>
        ) : (
          <input
            type="text"
            aria-label="业务原因说明"
            value={reason}
            onChange={(e) => setReason(e.target.value)}
            onBlur={scanner.focusInputIfNotEditing}
            placeholder="业务原因 / 备注"
            className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
          />
        )}
      </div>

      <PdaScannedItemsList
        entries={scannedEntries}
        onFocusScan={scanner.focusInput}
        onBlurQtyInput={scanner.focusInputIfNotEditing}
        onQtyChange={(key, nextQty) =>
          setScannedEntries((prev) =>
            prev.map((item) => (item.key === key ? { ...item, qty: nextQty } : item)),
          )
        }
        onRemove={(key) =>
          setScannedEntries((prev) => prev.filter((item) => item.key !== key))
        }
      />

      <PdaSubmitFooter
        label={
          mode === 'oth_in'
            ? '提交其他入库'
            : mode === 'oth_out'
              ? '提交其他出库'
              : scrapRequireApproval
                ? '提交报废草稿（待审核）'
                : '确认执行报废'
        }
        status={submitState.status}
        isLocked={submitState.isLocked}
        error={submitState.error}
        queryMessage={submitState.queryMessage}
        notFoundConfirmed={submitState.notFoundConfirmed}
        confirmedFromQuery={submitState.confirmedFromQuery}
        onSubmit={handleSubmit}
        onOfflineEnqueue={handleOfflineEnqueue}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
        docNo={submitState.docNo}
        successText={
          mode === 'oth_in'
            ? '其他入库提交成功'
            : mode === 'oth_out'
              ? '其他出库提交成功'
              : scrapRequireApproval
                ? '报废草稿单已提交待审核'
                : '报废执行提交成功'
        }
      />
    </PdaShell>
  );
}
