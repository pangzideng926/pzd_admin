import { useCallback, useEffect, useRef, useState } from 'react';
import { Check, Layers, Search, X } from 'lucide-react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { pdaApi } from '@/core/pdaHttp';
import { formatControlTypeLabel } from '@/core/pdaLabels';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import {
  buildOfflineLineMetaFromEntries,
  buildSubmitPayloadFromEntries,
  getScannedContainers,
  mergeScanResultIntoEntries,
  upsertManualEntry,
  type ScannedEntry,
} from '@/core/pdaScanHelpers';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import { useOpenQueriedDoc } from '@/flows/useOpenQueriedDoc';
import { DocCard } from '@/ui/DocCard';
import { OrderChipBar } from '@/ui/OrderChipBar';
import type {
  PdaAvailableLotDto,
  PdaDocLineDto,
  PdaDocumentDetailDto,
  PdaTodoDocDto,
} from '@/core/pdaTypes';

type SalesMode = 'order_ship' | 'delivery_exec' | 'sal_return';

interface SalesDraftState {
  mode: SalesMode;
  selectedDoc: PdaDocumentDetailDto | null;
  scannedEntries: ScannedEntry[];
  warehouseId?: string;
  locationId?: string;
  allowFifoOverride: boolean;
  overrideReason: string;
}

export default function SalesWorkPage({
  lockedModes,
  title = '销售发货与退货',
  pageKey = 'work-sales',
}: {
  lockedModes?: SalesMode[];
  title?: string;
  pageKey?: string;
} = {}) {
  const draftPath =
    lockedModes?.length === 1 && lockedModes[0] === 'sal_return'
      ? '/in/sales-return'
      : lockedModes
        ? '/out/ship'
        : '/work/sales';
  const draft = usePdaDraft<SalesDraftState>({
    pagePath: draftPath,
    isEmpty: (d) =>
      !d.selectedDoc &&
      d.scannedEntries.length === 0 &&
      !d.warehouseId &&
      !d.locationId &&
      d.mode === 'order_ship' &&
      !d.allowFifoOverride &&
      !d.overrideReason,
  });

  const [mode, setMode] = useState<SalesMode>(() => {
    const draftMode = draft.initialDraft?.mode;
    if (lockedModes && lockedModes.length > 0) {
      return draftMode && lockedModes.includes(draftMode) ? draftMode : lockedModes[0];
    }
    return draftMode ?? 'order_ship';
  });
  const [todos, setTodos] = useState<PdaTodoDocDto[]>([]);
  const [selectedDoc, setSelectedDoc] = useState<PdaDocumentDetailDto | null>(
    () => draft.initialDraft?.selectedDoc ?? null,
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
  const [allowFifoOverride, setAllowFifoOverride] = useState(
    () => draft.initialDraft?.allowFifoOverride ?? false,
  );
  const [overrideReason, setOverrideReason] = useState(
    () => draft.initialDraft?.overrideReason ?? '',
  );

  // 批号管控物料无码选批出库弹窗/展开状态
  const [lotPickerLine, setLotPickerLine] = useState<PdaDocLineDto | null>(null);
  const [availableLots, setAvailableLots] = useState<PdaAvailableLotDto[]>([]);
  const [loadingLots, setLoadingLots] = useState(false);
  const [lotKeyword, setLotKeyword] = useState('');
  const [selectedLot, setSelectedLot] = useState<PdaAvailableLotDto | null>(null);
  const [lotPickQty, setLotPickQty] = useState('');

  const submitState = usePdaSubmit({ actionLabel: '销售仓储作业提交' });
  const enqueueOffline = usePdaOfflineQueueStore((s) => s.enqueue);

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      selectedDoc,
      scannedEntries,
      warehouseId,
      locationId,
      allowFifoOverride,
      overrideReason,
    });
  }, [
    allowFifoOverride,
    saveDraft,
    locationId,
    mode,
    overrideReason,
    scannedEntries,
    selectedDoc,
    warehouseId,
  ]);

  const todoDocType =
    mode === 'order_ship'
      ? 'sal_order'
      : mode === 'delivery_exec'
        ? 'sal_delivery'
        : 'sal_delivery';

  const loadTodos = useCallback(async (dt: string): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos(
        dt,
        mode === 'sal_return' ? { includePull: false, mode: 'returnable' } : undefined,
      );
      const items = (Array.isArray(list) ? list : []).filter((doc) =>
        mode === 'sal_return' ? doc.docType === 'sal_delivery' || doc.docType === 'sal_return' : true,
      );
      setTodos(items);
      return items;
    } catch {
      setTodos([]);
      return [];
    }
  }, [mode]);

  const refreshActiveSelection = useCallback(
    async (activeDoc: PdaDocumentDetailDto | null, dt: string) => {
      const nextTodos = await loadTodos(dt);
      if (!activeDoc) return;
      if (!nextTodos.some((t) => t.id === activeDoc.id)) {
        setSelectedDoc(null);
        return;
      }
      try {
        const refreshed = await pdaApi.getDocument(activeDoc.docType || dt, activeDoc.id);
        setSelectedDoc(refreshed.progress === 2 ? null : refreshed);
      } catch {
        setSelectedDoc(null);
      }
    },
    [loadTodos],
  );

  useEffect(() => {
    let cancelled = false;
    const params = mode === 'sal_return' ? { includePull: false as const, mode: 'returnable' } : undefined;
    pdaApi
      .getTodos(todoDocType, params)
      .then((list) => {
        if (cancelled) return;
        const items = (Array.isArray(list) ? list : []).filter((doc) =>
          mode === 'sal_return' ? doc.docType === 'sal_delivery' : true,
        );
        setTodos(items);
      })
      .catch(() => {
        if (!cancelled) setTodos([]);
      });
    return () => {
      cancelled = true;
    };
  }, [mode, todoDocType]);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedDoc?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleModeSwitch = (nextMode: SalesMode) => {
    setMode(nextMode);
    setSelectedDoc(null);
    setScannedEntries([]);
    setLotPickerLine(null);
    setSelectedLot(null);
    scanner.focusInput();
  };

  const handleClearDraft = () => {
    draft.clearDraft();
    setMode(lockedModes?.[0] ?? 'order_ship');
    setSelectedDoc(null);
    setScannedEntries([]);
    setWarehouseId(undefined);
    setLocationId(undefined);
    setAllowFifoOverride(false);
    setOverrideReason('');
    setLotPickerLine(null);
    setSelectedLot(null);
    scanner.focusInput();
  };

  const handleSelectTodo = useCallback(
    async (todo: PdaTodoDocDto) => {
      try {
        const detail = await pdaApi.getDocument(todo.docType || todoDocType, todo.id);
        setSelectedDoc(detail);
        setScannedEntries([]);
        setLotPickerLine(null);
        setSelectedLot(null);
        if (detail.warehouseId) setWarehouseId(detail.warehouseId);
        scanner.focusInput();
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '加载单据失败', {
          category: 'submit',
          showOverlay: false,
        });
      }
    },
    [scanner, todoDocType],
  );

  const loadLotsForLine = async (line: PdaDocLineDto, keyword?: string) => {
    setLoadingLots(true);
    try {
      const list = await pdaApi.getAvailableLots(
        line.materialId,
        warehouseId ?? selectedDoc?.warehouseId ?? undefined,
        keyword?.trim() || undefined,
        selectedDoc?.docType || todoDocType,
        selectedDoc?.id,
      );
      const items = Array.isArray(list) ? list : [];
      setAvailableLots(items);
      if (items.length > 0) {
        const first = items[0];
        setSelectedLot(first);
        const rem = line.remainingQty ?? line.qty - line.executedQty;
        const initQty = rem > 0 ? Math.min(rem, first.available) : first.available;
        setLotPickQty(initQty > 0 ? String(initQty) : '');
      } else {
        setSelectedLot(null);
        setLotPickQty('');
      }
    } catch (err) {
      setAvailableLots([]);
      setSelectedLot(null);
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载可用批次失败', {
        category: 'submit',
        showOverlay: false,
      });
    } finally {
      setLoadingLots(false);
    }
  };

  const openLotPicker = (line: PdaDocLineDto) => {
    setLotPickerLine(line);
    setLotKeyword('');
    setSelectedLot(null);
    setLotPickQty('');
    void loadLotsForLine(line);
  };

  const confirmLotPick = () => {
    if (!lotPickerLine || !selectedLot) {
      scanner.setErrorFeedback('请先选择可用批次', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    const qtyNum = Number(lotPickQty);
    if (!Number.isFinite(qtyNum) || qtyNum <= 0) {
      scanner.setErrorFeedback('出库数量必须大于 0', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    if (qtyNum > selectedLot.available) {
      scanner.setErrorFeedback(
        `出库数量 ${qtyNum} 不能超过批次「${selectedLot.lotNo}」可用量 ${selectedLot.available}`,
        { category: 'validation', showOverlay: false },
      );
      return;
    }

    const next = upsertManualEntry(scannedEntries, {
      materialId: lotPickerLine.materialId,
      materialCode: lotPickerLine.materialCode ?? selectedLot.materialCode,
      materialName: lotPickerLine.materialName ?? selectedLot.materialName,
      controlType: 'lot',
      lotNo: selectedLot.lotNo,
      qty: qtyNum,
      warehouseId: selectedLot.warehouseId,
      locationId: selectedLot.locationId,
      sourceLineId: lotPickerLine.id,
      mode: 'add',
    });
    setScannedEntries(next);
    setWarehouseId(selectedLot.warehouseId);
    setLocationId(selectedLot.locationId);
    scanner.setSuccessFeedback(
      `已加入批号出库：${selectedLot.lotNo} ×${qtyNum}`,
      `${selectedLot.warehouseName || selectedLot.warehouseCode || ''} ${selectedLot.locationCode || ''}`.trim() ||
        undefined,
    );
    setLotPickerLine(null);
    setSelectedLot(null);
    scanner.focusInput();
  };

  const handleScanValue = async (value: string) => {
    // 未选定单据时：支持直接匹配待办或调用 resolveScanGet 识别 SO-/SD- 单据号
    if (!selectedDoc) {
      const matchedTodo = todos.find(
        (t) => t.docNo.toLowerCase() === value.trim().toLowerCase(),
      );
      if (matchedTodo) {
        await handleSelectTodo(matchedTodo);
        scanner.setSuccessFeedback(`已打开单据 ${matchedTodo.docNo}`);
        return;
      }

      try {
        const resolveRes = await pdaApi.resolveScanGet(value);
        if (resolveRes.kind === 'document' && resolveRes.document) {
          const pageCode = resolveRes.document.pageCode;
          if (pageCode === 'sal_order' && mode === 'delivery_exec') {
            setMode('order_ship');
          } else if (pageCode === 'sal_delivery' && mode === 'order_ship') {
            setMode('delivery_exec');
          }
          await handleSelectTodo({
            id: resolveRes.document.recordId,
            docNo: resolveRes.document.docNo,
            docType: pageCode,
            docStatus: resolveRes.document.docStatus ?? 2,
            progress: resolveRes.document.progress ?? 0,
          });
          scanner.setSuccessFeedback(`已扫描打开单据 ${resolveRes.document.docNo}`);
          return;
        }
        if (resolveRes.kind === 'warehouse' && resolveRes.warehouse) {
          setWarehouseId(resolveRes.warehouse.id);
          setLocationId(resolveRes.warehouse.defaultLocationId ?? undefined);
          scanner.setSuccessFeedback(
            `已预设仓库：${resolveRes.warehouse.code} - ${resolveRes.warehouse.name}`,
          );
          return;
        }
        if (resolveRes.kind === 'location' && resolveRes.location) {
          setWarehouseId(resolveRes.location.warehouseId);
          setLocationId(resolveRes.location.id);
          scanner.setSuccessFeedback(
            `已预设库位：${resolveRes.location.code} (${resolveRes.location.name})`,
          );
          return;
        }
      } catch {
        // 走下方处理
      }

      if (mode !== 'sal_return') {
        scanner.setErrorFeedback(`未识别 ${value.trim()}`, {
          errorCode: 'unknown',
          rawValue: value,
        });
        return;
      }
    }

    try {
      const targetType = mode === 'sal_return' ? 'sal_return' : 'sal_delivery';
      const res = await pdaApi.checkScan({
        scanValue: value,
        docType: targetType,
        documentId:
          mode === 'delivery_exec' && selectedDoc ? selectedDoc.id : undefined,
        sourceDocType:
          mode === 'delivery_exec'
            ? undefined
            : (selectedDoc?.docType ?? todoDocType),
        sourceDocId: mode === 'delivery_exec' ? undefined : selectedDoc?.id,
        warehouseId,
        alreadyScannedContainers: getScannedContainers(scannedEntries),
        alreadyScannedBarcodes: scannedEntries
          .filter((e) => Boolean(e.barcodeCode))
          .map((e) => e.barcodeCode),
      });

      const isLotMaterialScan =
        mode !== 'sal_return' &&
        ((res.kind === 'material' &&
          res.material?.controlType?.toLowerCase() === 'lot') ||
          res.errorCode === 'lot_required');

      if (isLotMaterialScan) {
        const matchedLine = selectedDoc?.lines.find(
          (l) =>
            (res.material?.id && l.materialId === res.material.id) ||
            (l.materialCode &&
              l.materialCode.toLowerCase() === value.trim().toLowerCase()),
        );
        if (matchedLine) {
          openLotPicker(matchedLine);
        }
        const matLabel =
          res.material?.code ||
          res.material?.name ||
          matchedLine?.materialCode ||
          value;
        scanner.setErrorFeedback(
          `物料 ${matLabel} 为批次管控，请在下方选择在库批次或扫描批次标签`,
          {
            errorCode: 'lot_required',
            guidance:
              '请在下方「选批出库」选择在库批次，或直接扫描批次条码/批号。',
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
          res.warehouse.defaultLocationCode
            ? `默认库位：${res.warehouse.defaultLocationCode}`
            : undefined,
        );
        return;
      }

      if (res.kind === 'location' && res.location) {
        setWarehouseId(res.location.warehouseId);
        setLocationId(res.location.id);
        scanner.setSuccessFeedback(
          `已切换库位：${res.location.code} (${res.location.name})`,
          res.location.warehouseName ?? undefined,
        );
        return;
      }

      const merged = mergeScanResultIntoEntries(
        scannedEntries,
        res,
        selectedDoc?.lines,
      );
      if (!merged.ok) {
        scanner.setErrorFeedback(merged.error || '扫码校验失败', {
          errorCode: res.errorCode ?? undefined,
          guidance: res.guidance ?? undefined,
          rawValue: value,
        });
        return;
      }

      if (res.kind === 'lot' && res.lot) {
        setWarehouseId(res.lot.warehouseId);
        setLocationId(res.lot.locationId);
        setScannedEntries(merged.entries);
        scanner.setSuccessFeedback(
          `已加入批号 ${res.lot.lotNo}（${res.lot.locationCode || res.lot.warehouseName || ''}）`,
          `可用量 ${res.lot.available}`,
        );
        return;
      }

      setScannedEntries(merged.entries);
      scanner.setSuccessFeedback(`已加入 ${merged.addedCount} 条明细`, value);
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验失败', {
        rawValue: value,
      });
    }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });
  useOpenQueriedDoc(scanHandlerRef);

  const handleSubmit = () => {
    if (scannedEntries.length === 0 && mode !== 'delivery_exec') {
      scanner.setErrorFeedback('请先扫描出库/退货条码或批号', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }

    if (mode === 'delivery_exec' && selectedDoc) {
      const activeDoc = selectedDoc;
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId,
        locationId,
        sourcePage: activeDoc.docType,
        sourceId: activeDoc.id,
        preferItemLocation: true,
      });
      void submitState.submit(async (key) => {
        const res = await pdaApi.executeDocumentAction(
          'sal_delivery',
          activeDoc.id,
          'Audit',
          {
            expectedVersion: activeDoc.version,
            allowFifoOverride,
            overrideReason: allowFifoOverride ? overrideReason : undefined,
            payload:
              scannedEntries.length > 0
                ? {
                    barcodes: barcodes.length > 0 ? barcodes : undefined,
                    lines: lines.length > 0 ? lines : undefined,
                  }
                : undefined,
          },
          key,
        );
        const docNo = extractSubmitDocNo(res) ?? activeDoc.docNo;
        setScannedEntries([]);
        draft.clearDraft();
        scanner.setSuccessFeedback(`发货单审核出库成功：${docNo}`);
        await refreshActiveSelection(activeDoc, todoDocType);
        scanner.focusInput();
        return res;
      }, `发货单审核出库 (${activeDoc.docNo})`);
      return;
    }

    const activeDoc = selectedDoc;
    const targetDocType = mode === 'sal_return' ? 'sal_return' : 'sal_delivery';
    const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
      warehouseId,
      locationId,
      sourcePage: activeDoc?.docType ?? undefined,
      sourceId: activeDoc?.id,
      allowAutoGenerateUnit: mode === 'sal_return',
      preferItemLocation: mode !== 'sal_return',
    });

    void submitState.submit(async (key) => {
      const res = await pdaApi.submitDocument(
        targetDocType,
        {
          sourceDocNo: activeDoc?.docNo,
          partnerId: activeDoc?.partnerId,
          warehouseId: warehouseId ?? activeDoc?.warehouseId,
          noSource: mode === 'sal_return' && !activeDoc,
          submitAndExecute: true,
          extraFields: allowFifoOverride
            ? { allowFifoOverride: true, overrideReason }
            : undefined,
          lines,
          barcodes,
        },
        key,
      );
      const docNo = extractSubmitDocNo(res);
      setScannedEntries([]);
      draft.clearDraft();
      scanner.setSuccessFeedback(
        `${mode === 'sal_return' ? '销售退货' : '销售出库'}提交成功${docNo ? `：${docNo}` : ''}`,
      );
      await refreshActiveSelection(activeDoc, todoDocType);
      scanner.focusInput();
      return res;
    }, mode === 'sal_return' ? '销售退货入库' : '按单直接发货');
  };

  const handleOfflineEnqueue = () => {
    if (scannedEntries.length === 0 && mode !== 'delivery_exec') {
      scanner.setErrorFeedback('请先扫描出库/退货条码或批号', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }

    if (mode === 'delivery_exec' && selectedDoc) {
      const activeDoc = selectedDoc;
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId,
        locationId,
        sourcePage: activeDoc.docType,
        sourceId: activeDoc.id,
        preferItemLocation: true,
      });
      enqueueOffline({
        actionLabel: `发货单审核出库 (${activeDoc.docNo})`,
        summary: `${activeDoc.docNo} · ${scannedEntries.length} 条已扫明细`,
        method: 'POST',
        endpoint: `/pda/documents/sal_delivery/${encodeURIComponent(activeDoc.id)}/actions/Audit`,
        body: {
          expectedVersion: activeDoc.version,
          allowFifoOverride,
          overrideReason: allowFifoOverride ? overrideReason : undefined,
          payload:
            scannedEntries.length > 0
              ? {
                  barcodes: barcodes.length > 0 ? barcodes : undefined,
                  lines: lines.length > 0 ? lines : undefined,
                }
              : undefined,
        },
        lineMeta:
          lines.length > 0
            ? buildOfflineLineMetaFromEntries(lines, scannedEntries)
            : activeDoc.lines.map((l) => ({
                materialId: l.materialId,
                materialCode: l.materialCode ?? undefined,
                materialName: l.materialName ?? undefined,
                lotNo: l.lotNo ?? undefined,
                qty: l.remainingQty ?? l.qty,
              })),
      });
    } else {
      const activeDoc = selectedDoc;
      const targetDocType = mode === 'sal_return' ? 'sal_return' : 'sal_delivery';
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId,
        locationId,
        sourcePage: activeDoc?.docType ?? undefined,
        sourceId: activeDoc?.id,
        allowAutoGenerateUnit: mode === 'sal_return',
        preferItemLocation: mode !== 'sal_return',
      });
      const label = mode === 'sal_return' ? '销售退货入库' : '按单直接发货';
      enqueueOffline({
        actionLabel: activeDoc ? `${label} (${activeDoc.docNo})` : label,
        summary: `${activeDoc?.docNo ?? '无源退货'} · ${scannedEntries.length} 条明细`,
        method: 'POST',
        endpoint: `/pda/documents/${encodeURIComponent(targetDocType)}/submit`,
        body: {
          sourceDocNo: activeDoc?.docNo,
          partnerId: activeDoc?.partnerId,
          warehouseId: warehouseId ?? activeDoc?.warehouseId,
          noSource: mode === 'sal_return' && !activeDoc,
          submitAndExecute: true,
          extraFields: allowFifoOverride
            ? { allowFifoOverride: true, overrideReason }
            : undefined,
          lines,
          barcodes,
        },
        lineMeta: buildOfflineLineMetaFromEntries(lines, scannedEntries),
      });
    }

    setScannedEntries([]);
    setSelectedDoc(null);
    setLotPickerLine(null);
    setSelectedLot(null);
    setAllowFifoOverride(false);
    setOverrideReason('');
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

      {(lockedModes && lockedModes.length <= 1) ? null : (
      <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['order_ship', '订单直发'],
            ['delivery_exec', '发货单出库'],
            ['sal_return', '销售退货'],
          ] as const
        ).filter(([m]) => !lockedModes || lockedModes.includes(m)).map(([m, label]) => (
          <button
            key={m}
            type="button"
            onClick={() => handleModeSwitch(m)}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === m ? 'bg-indigo-600 text-white' : 'bg-slate-100 text-slate-700'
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
          selectedDoc
            ? '请扫描条码 / 批号 / 箱码 / 库位码'
            : '请扫描销售单号（SO-...）或条码 / 库位码'
        }
      />

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between text-xs font-bold text-slate-700">
          <span>
            {mode === 'order_ship'
              ? '待发货销售订单'
              : mode === 'delivery_exec'
                ? '已审核发货单'
                : '可退货发货单（或直接无源退货）'}
          </span>
          <button
            type="button"
            onClick={() => void loadTodos(todoDocType)}
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-indigo-700 hover:bg-indigo-50"
          >
            刷新
          </button>
        </div>

        <div className="max-h-40 space-y-1.5 overflow-y-auto">
          {todos.length === 0 ? (
            <div className="py-2 text-center text-xs text-slate-400">暂无待办单据</div>
          ) : (
            todos.map((doc) => (
              <button
                key={doc.id}
                type="button"
                onClick={() => void handleSelectTodo(doc)}
                className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2.5 text-left text-xs ${
                  selectedDoc?.id === doc.id
                    ? 'border-indigo-600 bg-indigo-50'
                    : 'border-slate-200 bg-slate-50'
                }`}
              >
                <div>
                  <div className="font-mono font-bold">{doc.docNo}</div>
                  <div className="text-[11px] text-slate-500">
                    {doc.partnerName || '客户'} · {mode === 'sal_return' ? '可退' : '余量'} {doc.remainingQty ?? doc.totalQty ?? '-'}
                  </div>
                </div>
                <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold">
                  {selectedDoc?.id === doc.id ? '已选' : '选择'}
                </span>
              </button>
            ))
          )}
        </div>
      </div>

      {selectedDoc ? (
        <OrderChipBar
          docNos={[selectedDoc.docNo]}
          onRemove={() => {
            setSelectedDoc(null);
            setScannedEntries([]);
            scanner.focusInput();
          }}
        />
      ) : null}

      {selectedDoc && selectedDoc.lines.length > 0 ? (
        <div className="space-y-2 text-xs">
          <div className="sr-only">
            当前单据：{selectedDoc.docNo}（{selectedDoc.lines.length} 行）
          </div>
          <div className="space-y-1.5">
            {selectedDoc.lines.map((line) => {
              const shipped = Number(line.executedQty || 0);
              const returned = Number(line.returnedQty || 0);
              const returnable = Math.max(0, shipped - returned);
              const remaining =
                mode === 'sal_return'
                  ? returnable
                  : typeof line.remainingQty === 'number'
                    ? line.remainingQty
                    : Math.max(0, line.qty - line.executedQty);
              const isLotCtrl = line.controlType?.toLowerCase() === 'lot';
              return (
                <DocCard
                  key={line.id}
                  className="mx-0"
                  title={`${line.materialCode || `#${line.materialId}`} ${line.materialName || ''}`.trim()}
                  itemNo={`项次 ${line.sort}`}
                  meta={
                    <span>
                      {formatControlTypeLabel(line.controlType)}
                      {line.lotNo ? ` 指定批号 ${line.lotNo}` : ''}
                    </span>
                  }
                  stats={
                    mode === 'sal_return'
                      ? [
                          { label: '发货', value: String(shipped) },
                          { label: '已退', value: String(returned) },
                          { label: '可退', value: String(returnable), tone: 'highlight' },
                        ]
                      : [
                          { label: '订单', value: String(line.qty) },
                          { label: '已发', value: String(line.executedQty ?? 0) },
                          { label: '未发', value: String(remaining), tone: 'highlight' },
                        ]
                  }
                >

                  {isLotCtrl && mode !== 'sal_return' && remaining > 0 ? (
                    <div className="pt-0.5">
                      <button
                        type="button"
                        data-testid={`sales-pick-lot-btn-${line.id}`}
                        onClick={() => openLotPicker(line)}
                        className="inline-flex min-h-10 items-center gap-1.5 rounded-lg border border-indigo-300 bg-indigo-50 px-3 py-2 text-xs font-bold text-indigo-900 active:bg-indigo-100"
                      >
                        <Layers className="h-3.5 w-3.5" />
                        选批出库
                      </button>
                    </div>
                  ) : null}
                </DocCard>
              );
            })}
          </div>

          {lotPickerLine ? (
            <div
              data-testid="sales-lot-picker-panel"
              className="space-y-2.5 rounded-xl border-2 border-indigo-500 bg-indigo-50/60 p-3"
            >
              <div className="flex items-center justify-between gap-2">
                <div className="font-bold text-indigo-950">
                  选批出库：{lotPickerLine.materialCode || lotPickerLine.materialId} ·{' '}
                  {lotPickerLine.materialName}
                </div>
                <button
                  type="button"
                  aria-label="关闭选批面板"
                  onClick={() => {
                    setLotPickerLine(null);
                    setSelectedLot(null);
                    scanner.focusInput();
                  }}
                  className="inline-flex h-8 w-8 items-center justify-center rounded-md text-slate-600 hover:bg-indigo-100"
                >
                  <X className="h-4 w-4" />
                </button>
              </div>

              <div className="flex gap-1.5">
                <input
                  type="text"
                  value={lotKeyword}
                  onChange={(e) => setLotKeyword(e.target.value)}
                  placeholder="筛选批号/库位关键字"
                  className="h-9 flex-1 rounded-lg border border-indigo-200 bg-white px-2.5 text-xs"
                />
                <button
                  type="button"
                  onClick={() => void loadLotsForLine(lotPickerLine, lotKeyword)}
                  className="inline-flex h-9 items-center gap-1 rounded-lg bg-indigo-600 px-3 text-xs font-bold text-white"
                >
                  <Search className="h-3.5 w-3.5" />
                  查询
                </button>
              </div>

              {loadingLots ? (
                <div className="py-3 text-center text-xs text-slate-500">加载可用批次中...</div>
              ) : availableLots.length === 0 ? (
                <div className="py-3 text-center text-xs text-slate-500">暂无在库可用批次</div>
              ) : (
                <div className="max-h-48 space-y-1.5 overflow-y-auto">
                  {availableLots.map((lot) => {
                    const active =
                      selectedLot?.lotNo === lot.lotNo &&
                      selectedLot?.locationId === lot.locationId;
                    return (
                      <button
                        key={`${lot.warehouseId}::${lot.locationId}::${lot.lotNo}`}
                        type="button"
                        onClick={() => {
                          setSelectedLot(lot);
                          const rem =
                            lotPickerLine.remainingQty ??
                            Math.max(0, lotPickerLine.qty - lotPickerLine.executedQty);
                          const q = rem > 0 ? Math.min(rem, lot.available) : lot.available;
                          setLotPickQty(q > 0 ? String(q) : '');
                        }}
                        className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-2.5 py-2 text-left text-xs ${
                          active
                            ? 'border-indigo-600 bg-white ring-1 ring-indigo-600'
                            : 'border-indigo-200 bg-white/80'
                        }`}
                      >
                        <div className="min-w-0 flex-1">
                          <div className="flex flex-wrap items-center gap-1.5">
                            <span className="font-mono font-bold text-slate-900">
                              {lot.lotNo}
                            </span>
                            {(lot.reservedForSourceQty ?? 0) > 0 ? (
                              <span
                                data-testid={`sales-lot-reserved-${lot.lotNo}`}
                                className="inline-flex items-center rounded-full bg-emerald-100 px-2 py-0.5 text-[11px] font-bold text-emerald-800"
                              >
                                预留 本单预留 {lot.reservedForSourceQty}
                              </span>
                            ) : null}
                          </div>
                          <div className="text-[11px] text-slate-600">
                            {lot.warehouseName || lot.warehouseCode || '-'} /{' '}
                            {lot.locationCode || lot.locationName || '-'}
                            {lot.expireDate ? ` · 效期 ${lot.expireDate.slice(0, 10)}` : ''}
                          </div>
                        </div>
                        <div className="shrink-0 text-right font-mono">
                          <div className="font-bold text-emerald-700">可用 {lot.available}</div>
                          <div className="text-[10px] text-slate-500">在库 {lot.onHand}</div>
                        </div>
                      </button>
                    );
                  })}
                </div>
              )}

              {selectedLot ? (
                <div className="space-y-2 border-t border-indigo-200 pt-2">
                  <div className="flex items-center gap-2">
                    <label
                      htmlFor="sales-lot-pick-qty"
                      className="shrink-0 text-xs font-bold text-slate-700"
                    >
                      发货数量
                    </label>
                    <input
                      id="sales-lot-pick-qty"
                      aria-label="选批出库数量"
                      type="number"
                      min={0.0001}
                      max={selectedLot.available}
                      step="any"
                      value={lotPickQty}
                      onChange={(e) => setLotPickQty(e.target.value)}
                      onBlur={scanner.focusInputIfNotEditing}
                      className="h-10 flex-1 rounded-lg border border-indigo-300 bg-white px-2.5 font-mono text-sm font-bold"
                    />
                  </div>
                  <button
                    type="button"
                    onClick={confirmLotPick}
                    className="h-10 w-full rounded-lg bg-indigo-600 font-bold text-white active:bg-indigo-700"
                  >
                    确认加入批号明细
                  </button>
                </div>
              ) : null}
            </div>
          ) : null}
        </div>
      ) : null}

      <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <PdaWarehouseLocationPicker
          warehouseId={warehouseId}
          locationId={locationId}
          onWarehouseChange={setWarehouseId}
          onLocationChange={setLocationId}
          warehouseLabel={mode === 'sal_return' ? '退入仓库' : '发货仓库'}
          locationLabel={mode === 'sal_return' ? '退入库位' : '发货库位'}
        />

        {mode !== 'sal_return' ? (
          <div className="space-y-2 pt-1 text-xs">
            <button
              type="button"
              role="checkbox"
              aria-checked={allowFifoOverride}
              data-testid="sales-fifo-override-label"
              onClick={() => {
                setAllowFifoOverride((prev) => !prev);
                scanner.focusInput();
              }}
              className={`flex min-h-11 w-full cursor-pointer items-center gap-2.5 rounded-lg border px-3 py-2 text-left font-semibold transition ${
                allowFifoOverride
                  ? 'border-indigo-600 bg-indigo-50 text-indigo-900'
                  : 'border-slate-200 bg-slate-50 text-slate-700'
              }`}
            >
              <span
                aria-hidden="true"
                className={`inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md border ${
                  allowFifoOverride
                    ? 'border-indigo-600 bg-indigo-600 text-white'
                    : 'border-slate-300 bg-white text-transparent'
                }`}
              >
                <Check className="h-4 w-4 stroke-[3]" />
              </span>
              <span>允许先进先出越序出库</span>
            </button>
            {allowFifoOverride ? (
              <input
                type="text"
                value={overrideReason}
                onChange={(e) => setOverrideReason(e.target.value)}
                placeholder="请输入越序原因（FIFO 警告/授权必填）"
                className="h-10 w-full rounded-lg border border-slate-300 px-3 text-sm"
              />
            ) : null}
          </div>
        ) : null}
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
          mode === 'delivery_exec'
            ? '执行发货出库'
            : mode === 'sal_return'
              ? '提交销售退货'
              : '一次性提交发货'
        }
        status={submitState.status}
        isLocked={submitState.isLocked}
        error={submitState.error}
        queryMessage={submitState.queryMessage}
        notFoundConfirmed={submitState.notFoundConfirmed}
        confirmedFromQuery={submitState.confirmedFromQuery}
        disabled={mode === 'delivery_exec' && !selectedDoc}
        onSubmit={handleSubmit}
        onOfflineEnqueue={handleOfflineEnqueue}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
        docNo={submitState.docNo}
        successText={mode === 'sal_return' ? '销售退货提交成功' : '销售出库提交成功'}
      />
    </PdaShell>
  );
}
