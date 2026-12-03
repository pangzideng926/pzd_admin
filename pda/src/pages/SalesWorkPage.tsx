import { useCallback, useEffect, useState } from 'react';
import { Check } from 'lucide-react';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { pdaApi } from '@/core/pdaHttp';
import {
  buildSubmitPayloadFromEntries,
  getScannedContainers,
  mergeScanResultIntoEntries,
  type ScannedEntry,
} from '@/core/pdaScanHelpers';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { PdaDocumentDetailDto, PdaTodoDocDto } from '@/core/pdaTypes';

type SalesMode = 'order_ship' | 'delivery_exec' | 'sal_return';

export default function SalesWorkPage() {
  const [mode, setMode] = useState<SalesMode>('order_ship');
  const [todos, setTodos] = useState<PdaTodoDocDto[]>([]);
  const [selectedDoc, setSelectedDoc] = useState<PdaDocumentDetailDto | null>(null);
  const [scannedEntries, setScannedEntries] = useState<ScannedEntry[]>([]);
  const [warehouseId, setWarehouseId] = useState<string | undefined>();
  const [locationId, setLocationId] = useState<string | undefined>();
  const [allowFifoOverride, setAllowFifoOverride] = useState(false);
  const [overrideReason, setOverrideReason] = useState('');

  const submitState = usePdaSubmit({ actionLabel: '销售仓储作业提交' });

  const todoDocType =
    mode === 'order_ship'
      ? 'sal_order'
      : mode === 'delivery_exec'
        ? 'sal_delivery'
        : 'sal_delivery';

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
    pdaApi
      .getTodos(todoDocType)
      .then((list) => {
        if (!cancelled) setTodos(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setTodos([]);
      });
    return () => {
      cancelled = true;
    };
  }, [todoDocType]);

  const handleModeSwitch = (nextMode: SalesMode) => {
    setMode(nextMode);
    setSelectedDoc(null);
    setScannedEntries([]);
  };

  const handleSelectTodo = async (todo: PdaTodoDocDto) => {
    try {
      const detail = await pdaApi.getDocument(todo.docType || todoDocType, todo.id);
      setSelectedDoc(detail);
      setScannedEntries([]);
      if (detail.warehouseId) setWarehouseId(detail.warehouseId);
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载单据失败');
    }
  };

  const scanner = usePdaScanner({
    refocusKey: `${mode}:${selectedDoc?.id ?? 'none'}`,
    onScan: async (value) => {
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
        setScannedEntries(merged.entries);
        scanner.setSuccessFeedback(`已加入 ${merged.addedCount} 条明细`, value);
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验失败', {
          rawValue: value,
        });
      }
    },
  });

  const handleSubmit = () => {
    if (scannedEntries.length === 0 && mode !== 'delivery_exec') {
      scanner.setErrorFeedback('请先扫描出库/退货条码');
      return;
    }

    if (mode === 'delivery_exec' && selectedDoc) {
      const activeDoc = selectedDoc;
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
                    barcodes: scannedEntries.map((e) => ({
                      barcodeId: e.barcodeId,
                      barcodeCode: e.barcodeCode,
                      qty: e.qty,
                    })),
                  }
                : undefined,
          },
          key,
        );
        setScannedEntries([]);
        await refreshActiveSelection(activeDoc, todoDocType);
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
      setScannedEntries([]);
      await refreshActiveSelection(activeDoc, todoDocType);
      return res;
    }, mode === 'sal_return' ? '销售退货入库' : '按单直接发货');
  };

  return (
    <PdaShell title="销售发货与退货">
      <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['order_ship', '订单直发'],
            ['delivery_exec', '发货单出库'],
            ['sal_return', '销售退货'],
          ] as const
        ).map(([m, label]) => (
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
                    {doc.partnerName || '客户'} · 余量 {doc.remainingQty ?? doc.totalQty ?? '-'}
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
              onClick={() => setAllowFifoOverride((prev) => !prev)}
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
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
      />
    </PdaShell>
  );
}
