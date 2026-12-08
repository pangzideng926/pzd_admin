import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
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

type MoveTransferMode = 'inv_move' | 'transfer_out' | 'transfer_in';

interface MoveTransferDraftState {
  mode: MoveTransferMode;
  fromWarehouseId?: string;
  fromLocationId?: string;
  toWarehouseId?: string;
  toLocationId?: string;
  selectedTransfer: PdaDocumentDetailDto | null;
  scannedEntries: ScannedEntry[];
  shortReason: string;
  scanWhTarget: 'to' | 'from';
}

export default function MoveTransferWorkPage({
  lockedMode,
  title = '移库与仓间调拨',
  pageKey = 'work-move',
}: {
  lockedMode?: MoveTransferMode;
  title?: string;
  pageKey?: string;
} = {}) {
  const draftPath =
    lockedMode === 'transfer_out'
      ? '/inv/transfer-out'
      : lockedMode === 'transfer_in'
        ? '/inv/transfer-in'
        : lockedMode === 'inv_move'
          ? '/inv/move'
          : '/work/move';
  const draft = usePdaDraft<MoveTransferDraftState>({
    pagePath: draftPath,
    isEmpty: (d) =>
      !d.selectedTransfer &&
      d.scannedEntries.length === 0 &&
      !d.fromWarehouseId &&
      !d.fromLocationId &&
      !d.toWarehouseId &&
      !d.toLocationId &&
      d.mode === 'inv_move' &&
      !d.shortReason,
  });

  const [mode, setMode] = useState<MoveTransferMode>(
    () => lockedMode ?? draft.initialDraft?.mode ?? 'inv_move',
  );
  const [fromWarehouseId, setFromWarehouseId] = useState<string | undefined>(
    () => draft.initialDraft?.fromWarehouseId,
  );
  const [fromLocationId, setFromLocationId] = useState<string | undefined>(
    () => draft.initialDraft?.fromLocationId,
  );
  const [toWarehouseId, setToWarehouseId] = useState<string | undefined>(
    () => draft.initialDraft?.toWarehouseId,
  );
  const [toLocationId, setToLocationId] = useState<string | undefined>(
    () => draft.initialDraft?.toLocationId,
  );

  const [inTransitDocs, setInTransitDocs] = useState<PdaTodoDocDto[]>([]);
  const [selectedTransfer, setSelectedTransfer] = useState<PdaDocumentDetailDto | null>(
    () => draft.initialDraft?.selectedTransfer ?? null,
  );
  const [scannedEntries, setScannedEntries] = useState<ScannedEntry[]>(
    () => draft.initialDraft?.scannedEntries ?? [],
  );
  const [shortReason, setShortReason] = useState(() => draft.initialDraft?.shortReason ?? '');
  const [scanWhTarget, setScanWhTarget] = useState<'to' | 'from'>(
    () => draft.initialDraft?.scanWhTarget ?? 'from',
  );

  const submitState = usePdaSubmit({ actionLabel: '移库调拨作业提交' });
  const enqueueOffline = usePdaOfflineQueueStore((s) => s.enqueue);

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      fromWarehouseId,
      fromLocationId,
      toWarehouseId,
      toLocationId,
      selectedTransfer,
      scannedEntries,
      shortReason,
      scanWhTarget,
    });
  }, [
    saveDraft,
    fromLocationId,
    fromWarehouseId,
    mode,
    scanWhTarget,
    scannedEntries,
    selectedTransfer,
    shortReason,
    toLocationId,
    toWarehouseId,
  ]);

  const loadTransferTodos = useCallback(async (): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos('inv_transfer', { mode: 'in_transit' });
      const items = Array.isArray(list) ? list : [];
      setInTransitDocs(items);
      return items;
    } catch {
      setInTransitDocs([]);
      return [];
    }
  }, []);

  useEffect(() => {
    if (mode !== 'transfer_in') return;
    let cancelled = false;
    pdaApi
      .getTodos('inv_transfer', { mode: 'in_transit' })
      .then((list) => {
        if (!cancelled) setInTransitDocs(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setInTransitDocs([]);
      });
    return () => {
      cancelled = true;
    };
  }, [mode]);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedTransfer?.id ?? 'none'}:${scanWhTarget}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleModeSwitch = (nextMode: MoveTransferMode) => {
    setMode(nextMode);
    setScannedEntries([]);
    setSelectedTransfer(null);
    setScanWhTarget(nextMode === 'transfer_in' ? 'to' : 'from');
    scanner.focusInput();
  };

  const handleClearDraft = () => {
    draft.clearDraft();
    setMode(lockedMode ?? 'inv_move');
    setFromWarehouseId(undefined);
    setFromLocationId(undefined);
    setToWarehouseId(undefined);
    setToLocationId(undefined);
    setSelectedTransfer(null);
    setScannedEntries([]);
    setShortReason('');
    setScanWhTarget('from');
    scanner.focusInput();
  };

  const handleSelectTransfer = async (id: string) => {
    try {
      const detail = await pdaApi.getDocument('inv_transfer', id);
      setSelectedTransfer(detail);
      if (detail.toWarehouseId) {
        setToWarehouseId(detail.toWarehouseId);
      }
      scanner.setSuccessFeedback(`已锁定调拨单 ${detail.docNo}`);
      scanner.focusInput();
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载调拨单失败', {
        category: 'submit',
        showOverlay: false,
      });
    }
  };

  const handleScanValue = async (value: string) => {
    try {
      const res = await pdaApi.checkScan({
        scanValue: value,
        docType: mode === 'inv_move' ? 'inv_move' : 'inv_transfer',
        documentId:
          mode === 'transfer_in' && selectedTransfer
            ? selectedTransfer.id
            : undefined,
        scene: mode,
        warehouseId: scanWhTarget === 'from' ? fromWarehouseId : toWarehouseId,
        alreadyScannedContainers: getScannedContainers(scannedEntries),
        alreadyScannedBarcodes: scannedEntries
          .filter((e) => Boolean(e.barcodeCode))
          .map((e) => e.barcodeCode),
      });

      const isLotMaterialOutbound =
        (mode === 'inv_move' || mode === 'transfer_out') &&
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
              '移库/调出作业不允许空批号提交批次管控物料，请扫描批次条码（L-...）或批号。',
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

      if (mode === 'transfer_in' && res.kind === 'document' && res.document) {
        await handleSelectTransfer(res.document.recordId);
        return;
      }

      if (res.kind === 'warehouse' && res.warehouse) {
        if (scanWhTarget === 'from' && mode !== 'transfer_in') {
          setFromWarehouseId(res.warehouse.id);
          setFromLocationId(res.warehouse.defaultLocationId ?? undefined);
          if (mode === 'inv_move') setToWarehouseId(res.warehouse.id);
          scanner.setSuccessFeedback(`已设定移出仓库：${res.warehouse.code}`);
        } else {
          setToWarehouseId(res.warehouse.id);
          setToLocationId(res.warehouse.defaultLocationId ?? undefined);
          scanner.setSuccessFeedback(`已设定目标仓库：${res.warehouse.code}`);
        }
        return;
      }

      if (res.kind === 'location' && res.location) {
        if (scanWhTarget === 'from' && mode !== 'transfer_in') {
          setFromWarehouseId(res.location.warehouseId);
          setFromLocationId(res.location.id);
          if (mode === 'inv_move') setToWarehouseId(res.location.warehouseId);
          setScanWhTarget('to');
          scanner.setSuccessFeedback(
            `已设置移出库位：${res.location.code}`,
            `${res.location.name} · 已自动切换为【移入/调入目标】`,
          );
        } else {
          setToWarehouseId(res.location.warehouseId);
          setToLocationId(res.location.id);
          scanner.setSuccessFeedback(
            `已设置目标库位：${res.location.code}`,
            res.location.name,
          );
        }
        return;
      }

      const merged = mergeScanResultIntoEntries(
        scannedEntries,
        res,
        selectedTransfer?.lines,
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

  const handleSubmit = () => {
    if (mode === 'transfer_in') {
      if (!selectedTransfer) {
        scanner.setErrorFeedback('请先选择或扫描在途调拨单', {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }
      const activeTransfer = selectedTransfer;
      void submitState.submit(async (key) => {
        const res = await pdaApi.executeDocumentAction(
          'inv_transfer',
          activeTransfer.id,
          'confirm_in',
          {
            expectedVersion: activeTransfer.version,
            reason: shortReason || undefined,
            payload: {
              toLocationId,
              barcodes: scannedEntries.map((e) => ({
                barcodeId: e.barcodeId,
                barcodeCode: e.barcodeCode,
                qty: e.qty,
              })),
            },
          },
          key,
        );
        const docNo = extractSubmitDocNo(res) ?? activeTransfer.docNo;
        setScannedEntries([]);
        draft.clearDraft();
        scanner.setSuccessFeedback(`调入确认成功：${docNo}`);
        const nextList = await loadTransferTodos();
        if (!nextList.some((d) => d.id === activeTransfer.id)) {
          setSelectedTransfer(null);
        } else {
          try {
            const refreshed = await pdaApi.getDocument('inv_transfer', activeTransfer.id);
            setSelectedTransfer(refreshed.progress === 2 ? null : refreshed);
          } catch {
            setSelectedTransfer(null);
          }
        }
        scanner.focusInput();
        return res;
      }, `调拨调入确认 (${activeTransfer.docNo})`);
      return;
    }

    if (scannedEntries.length === 0) {
      scanner.setErrorFeedback('请先扫描移库/调出条码', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }

    if (mode === 'inv_move') {
      if (!toLocationId) {
        scanner.setErrorFeedback('请选择目标库位', {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId: fromWarehouseId,
        locationId: fromLocationId,
        toWarehouseId: fromWarehouseId,
        toLocationId,
      });
      void submitState.submit(async (key) => {
        const res = await pdaApi.submitDocument(
          'inv_move',
          {
            warehouseId: fromWarehouseId,
            toWarehouseId: fromWarehouseId,
            submitAndExecute: true,
            lines,
            barcodes,
          },
          key,
        );
        const docNo = extractSubmitDocNo(res);
        setScannedEntries([]);
        draft.clearDraft();
        scanner.setSuccessFeedback(`同仓移库提交成功${docNo ? `：${docNo}` : ''}`);
        scanner.focusInput();
        return res;
      }, '同仓移库提交');
      return;
    }

    if (!toWarehouseId) {
      scanner.setErrorFeedback('请选择调入仓库', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
      warehouseId: fromWarehouseId,
      locationId: fromLocationId,
      toWarehouseId,
      toLocationId,
    });
    void submitState.submit(async (key) => {
      const res = await pdaApi.submitDocument(
        'inv_transfer',
        {
          warehouseId: fromWarehouseId,
          toWarehouseId,
          submitAndExecute: true,
          lines,
          barcodes,
        },
        key,
      );
      const docNo = extractSubmitDocNo(res);
      setScannedEntries([]);
      draft.clearDraft();
      scanner.setSuccessFeedback(`调拨调出提交成功${docNo ? `：${docNo}` : ''}`);
      scanner.focusInput();
      return res;
    }, '仓间调拨调出');
  };

  const handleOfflineEnqueue = () => {
    if (mode === 'transfer_in') {
      if (!selectedTransfer) {
        scanner.setErrorFeedback('请先选择或扫描在途调拨单', {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }
      const activeTransfer = selectedTransfer;
      enqueueOffline({
        actionLabel: `调拨调入确认 (${activeTransfer.docNo})`,
        summary: `${activeTransfer.docNo} · ${scannedEntries.length} 条明细`,
        method: 'POST',
        endpoint: `/pda/documents/inv_transfer/${encodeURIComponent(activeTransfer.id)}/actions/confirm_in`,
        body: {
          expectedVersion: activeTransfer.version,
          reason: shortReason || undefined,
          payload: {
            toLocationId,
            barcodes: scannedEntries.map((e) => ({
              barcodeId: e.barcodeId,
              barcodeCode: e.barcodeCode,
              qty: e.qty,
            })),
          },
        },
        lineMeta: scannedEntries.map((e) => ({
          materialId: e.materialId,
          materialCode: e.materialCode ?? undefined,
          materialName: e.materialName ?? undefined,
          lotNo: e.lotNo ?? undefined,
          qty: e.qty,
          barcodeCode: e.barcodeCode,
        })),
      });
    } else {
      if (scannedEntries.length === 0) {
        scanner.setErrorFeedback('请先扫描移库/调出条码', {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }
      if (mode === 'inv_move') {
        if (!toLocationId) {
          scanner.setErrorFeedback('请选择目标库位', {
            category: 'validation',
            showOverlay: false,
          });
          return;
        }
        const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
          warehouseId: fromWarehouseId,
          locationId: fromLocationId,
          toWarehouseId: fromWarehouseId,
          toLocationId,
        });
        enqueueOffline({
          actionLabel: '同仓移库提交',
          summary: `${scannedEntries.length} 条明细`,
          method: 'POST',
          endpoint: '/pda/documents/inv_move/submit',
          body: {
            warehouseId: fromWarehouseId,
            toWarehouseId: fromWarehouseId,
            submitAndExecute: true,
            lines,
            barcodes,
          },
          lineMeta: buildOfflineLineMetaFromEntries(lines, scannedEntries),
        });
      } else {
        if (!toWarehouseId) {
          scanner.setErrorFeedback('请选择调入仓库', {
            category: 'validation',
            showOverlay: false,
          });
          return;
        }
        const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
          warehouseId: fromWarehouseId,
          locationId: fromLocationId,
          toWarehouseId,
          toLocationId,
        });
        enqueueOffline({
          actionLabel: '仓间调拨调出',
          summary: `${scannedEntries.length} 条明细`,
          method: 'POST',
          endpoint: '/pda/documents/inv_transfer/submit',
          body: {
            warehouseId: fromWarehouseId,
            toWarehouseId,
            submitAndExecute: true,
            lines,
            barcodes,
          },
          lineMeta: buildOfflineLineMetaFromEntries(lines, scannedEntries),
        });
      }
    }

    setScannedEntries([]);
    setSelectedTransfer(null);
    setShortReason('');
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
            ['inv_move', '同仓移库'],
            ['transfer_out', '调拨调出'],
            ['transfer_in', '调入确认'],
          ] as const
        ).map(([m, label]) => (
          <button
            key={m}
            type="button"
            onClick={() => handleModeSwitch(m)}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === m ? 'bg-teal-600 text-white' : 'bg-slate-100 text-slate-700'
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
          mode === 'transfer_in'
            ? '扫描调拨单号、收货库位码或条码'
            : scanWhTarget === 'from'
              ? '请先扫描移出/源库位码，或待移条码'
              : '请扫描移入/目标库位码，或待移条码'
        }
      />

      {mode === 'transfer_in' ? (
        <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
          <div className="flex items-center justify-between text-xs font-bold text-slate-700">
            <span>在途待调入调拨单（{inTransitDocs.length}）</span>
            <button
              type="button"
              onClick={() => void loadTransferTodos()}
              className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-teal-700 hover:bg-teal-50"
            >
              刷新
            </button>
          </div>
          {inTransitDocs.length === 0 ? (
            <div className="py-2 text-center text-xs text-slate-400">暂无在途调拨单</div>
          ) : (
            <div className="max-h-36 space-y-1.5 overflow-y-auto">
              {inTransitDocs.map((doc) => (
                <button
                  key={doc.id}
                  type="button"
                  onClick={() => void handleSelectTransfer(doc.id)}
                  className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                    selectedTransfer?.id === doc.id
                      ? 'border-teal-600 bg-teal-50'
                      : 'border-slate-200 bg-slate-50'
                  }`}
                >
                  <div>
                    <div className="font-mono font-bold">{doc.docNo}</div>
                    <div className="text-[11px] text-slate-500">
                      调出 {doc.warehouseName || doc.warehouseId} → 调入 {doc.toWarehouseName || doc.toWarehouseId}
                    </div>
                  </div>
                  <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold">
                    {selectedTransfer?.id === doc.id ? '已选' : '选择'}
                  </span>
                </button>
              ))}
            </div>
          )}
        </div>
      ) : null}

      <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        {mode !== 'transfer_in' ? (
          <div className="flex items-center justify-between rounded-lg bg-slate-50 px-2.5 py-1.5 text-[11px]">
            <span className="font-semibold text-slate-600">扫仓库/库位码写入：</span>
            <div className="flex gap-1.5">
              <button
                type="button"
                onClick={() => {
                  setScanWhTarget('from');
                  scanner.focusInput();
                }}
                className={`min-h-9 rounded-md px-3 py-1.5 font-bold ${
                  scanWhTarget === 'from'
                    ? 'bg-teal-600 text-white'
                    : 'bg-white text-slate-600'
                }`}
              >
                移出/调出方
              </button>
              <button
                type="button"
                onClick={() => {
                  setScanWhTarget('to');
                  scanner.focusInput();
                }}
                className={`min-h-9 rounded-md px-3 py-1.5 font-bold ${
                  scanWhTarget === 'to'
                    ? 'bg-teal-600 text-white'
                    : 'bg-white text-slate-600'
                }`}
              >
                移入/调入目标
              </button>
            </div>
          </div>
        ) : null}
        {mode !== 'transfer_in' ? (
          <PdaWarehouseLocationPicker
            warehouseId={fromWarehouseId}
            locationId={fromLocationId}
            onWarehouseChange={(id) => {
              setFromWarehouseId(id);
              if (mode === 'inv_move') setToWarehouseId(id);
            }}
            onLocationChange={setFromLocationId}
            warehouseLabel={mode === 'inv_move' ? '所属仓库' : '调出仓库'}
            locationLabel={mode === 'inv_move' ? '移出库位' : '调出库位'}
          />
        ) : null}

        <PdaWarehouseLocationPicker
          warehouseId={mode === 'inv_move' ? fromWarehouseId : toWarehouseId}
          locationId={toLocationId}
          onWarehouseChange={setToWarehouseId}
          onLocationChange={setToLocationId}
          warehouseLabel={mode === 'inv_move' ? '目标仓库（同仓）' : '调入仓库'}
          locationLabel={mode === 'inv_move' ? '移入库位' : '调入库位'}
          hideLocation={mode === 'transfer_out'}
        />

        {mode === 'transfer_in' ? (
          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-600">
              短少/差异说明（如有短收填写）
            </label>
            <input
              type="text"
              value={shortReason}
              onChange={(e) => setShortReason(e.target.value)}
              placeholder="正常全额调入可留空"
              className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
            />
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
          mode === 'inv_move'
            ? '确认同仓移库'
            : mode === 'transfer_out'
              ? '确认调拨调出'
              : '调入方确认收货'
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
          mode === 'inv_move'
            ? '同仓移库提交成功'
            : mode === 'transfer_out'
              ? '调拨调出提交成功'
              : '调拨调入提交成功'
        }
      />
    </PdaShell>
  );
}
