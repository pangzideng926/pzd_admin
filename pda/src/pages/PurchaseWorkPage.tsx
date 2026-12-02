import { useCallback, useEffect, useState } from 'react';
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

type PurchaseMode = 'pur_receive' | 'pur_receipt' | 'pur_temp_receipt' | 'pur_iqc';

const MODE_OPTIONS: Array<{
  mode: PurchaseMode;
  label: string;
  todoDocTypes: string[];
}> = [
  { mode: 'pur_receive', label: '采购暂收', todoDocTypes: ['pur_order', 'pur_delivery'] },
  { mode: 'pur_receipt', label: '采购入库', todoDocTypes: ['pur_receive', 'pur_iqc', 'pur_order'] },
  { mode: 'pur_temp_receipt', label: '暂收入库', todoDocTypes: ['pur_receive'] },
  { mode: 'pur_iqc', label: '来料检验', todoDocTypes: ['pur_iqc'] },
];

export default function PurchaseWorkPage() {
  const [mode, setMode] = useState<PurchaseMode>('pur_receipt');
  const [sourceDocType, setSourceDocType] = useState<string>('pur_receive');
  const [todos, setTodos] = useState<PdaTodoDocDto[]>([]);
  const [selectedDoc, setSelectedDoc] = useState<PdaDocumentDetailDto | null>(null);
  const [scannedEntries, setScannedEntries] = useState<ScannedEntry[]>([]);
  const [warehouseId, setWarehouseId] = useState<string | undefined>();
  const [locationId, setLocationId] = useState<string | undefined>();

  // IQC fields
  const [iqcQualifiedQty, setIqcQualifiedQty] = useState<string>('');
  const [iqcUnqualifiedQty, setIqcUnqualifiedQty] = useState<string>('0');
  const [iqcConclusion, setIqcConclusion] = useState<'qualified' | 'partial_qualified' | 'unqualified'>('qualified');

  const submitState = usePdaSubmit({ actionLabel: '采购作业提交' });

  const loadTodos = useCallback(async (docType: string): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos(docType);
      const items = Array.isArray(list) ? list : [];
      setTodos(items);
      return items;
    } catch {
      setTodos([]);
      return [];
    }
  }, []);

  const refreshActiveSelection = useCallback(
    async (activeDoc: PdaDocumentDetailDto | null, docType: string) => {
      const nextTodos = await loadTodos(docType);
      if (!activeDoc) return;
      if (!nextTodos.some((t) => t.id === activeDoc.id)) {
        setSelectedDoc(null);
        return;
      }
      try {
        const refreshed = await pdaApi.getDocument(activeDoc.docType || docType, activeDoc.id);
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
      .getTodos(sourceDocType)
      .then((list) => {
        if (!cancelled) setTodos(Array.isArray(list) ? list : []);
      })
      .catch(() => {
        if (!cancelled) setTodos([]);
      });
    return () => {
      cancelled = true;
    };
  }, [sourceDocType]);

  const handleModeSwitch = (nextMode: PurchaseMode) => {
    const cfg = MODE_OPTIONS.find((m) => m.mode === nextMode)!;
    setMode(nextMode);
    setSourceDocType(cfg.todoDocTypes[0]);
    setSelectedDoc(null);
    setScannedEntries([]);
  };

  const handleSelectTodo = async (todo: PdaTodoDocDto) => {
    try {
      const detail = await pdaApi.getDocument(todo.docType || sourceDocType, todo.id);
      setSelectedDoc(detail);
      setScannedEntries([]);
      if (detail.warehouseId) {
        setWarehouseId(detail.warehouseId);
      }
      const firstLine = detail.lines?.[0];
      if (mode === 'pur_iqc' && firstLine) {
        setIqcQualifiedQty(String(firstLine.qty ?? 0));
        setIqcUnqualifiedQty('0');
      }
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '加载单据详情失败');
    }
  };

  const scanner = usePdaScanner({
    onScan: async (value) => {
      if (!selectedDoc) {
        scanner.setErrorFeedback('请先选择待作业单据');
        return;
      }

      if (mode === 'pur_iqc') {
        scanner.setSuccessFeedback(`已定位检验单 ${selectedDoc.docNo}`, value);
        return;
      }

      try {
        const res = await pdaApi.checkScan({
          scanValue: value,
          docType: mode,
          documentId:
            selectedDoc.docType === mode ? selectedDoc.id : undefined,
          sourceDocType: selectedDoc.docType || sourceDocType,
          sourceDocId: selectedDoc.id,
          alreadyScannedContainers: getScannedContainers(scannedEntries),
          alreadyScannedBarcodes: scannedEntries.map((e) => e.barcodeCode),
        });

        const merged = mergeScanResultIntoEntries(scannedEntries, res, selectedDoc.lines);
        if (!merged.ok) {
          scanner.setErrorFeedback(merged.error || '扫码校验失败');
          return;
        }
        setScannedEntries(merged.entries);
        scanner.setSuccessFeedback(`已加入 ${merged.addedCount} 条明细`, value);
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验失败');
      }
    },
  });

  const handleSubmit = () => {
    if (!selectedDoc) return;

    if (mode === 'pur_iqc') {
      const activeDoc = selectedDoc;
      const firstLine = activeDoc.lines[0];
      void submitState.submit(async (key) => {
        const res = await pdaApi.executeDocumentAction(
          'pur_iqc',
          activeDoc.id,
          'Execute',
          {
            expectedVersion: activeDoc.version,
            lineId: firstLine?.id,
            payload: {
              conclusion: iqcConclusion,
              qualifiedQty: Number(iqcQualifiedQty || 0),
              unqualifiedQty: Number(iqcUnqualifiedQty || 0),
            },
          },
          key,
        );
        await refreshActiveSelection(activeDoc, sourceDocType);
        return res;
      }, `来料检验提交 (${activeDoc.docNo})`);
      return;
    }

    if (scannedEntries.length === 0) {
      scanner.setErrorFeedback('请先扫描有效条码或容器');
      return;
    }

    const activeDoc = selectedDoc;
    const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
      warehouseId,
      locationId,
      sourcePage: activeDoc.docType || sourceDocType,
      sourceId: activeDoc.id,
    });

    void submitState.submit(async (key) => {
      const res = await pdaApi.submitDocument(
        mode,
        {
          sourceDocNo: activeDoc.docNo,
          partnerId: activeDoc.partnerId,
          warehouseId: warehouseId ?? activeDoc.warehouseId,
          submitAndExecute: true,
          lines,
          barcodes,
        },
        key,
      );
      setScannedEntries([]);
      await refreshActiveSelection(activeDoc, sourceDocType);
      return res;
    }, `${MODE_OPTIONS.find((m) => m.mode === mode)?.label} (${activeDoc.docNo})`);
  };

  const activeModeMeta = MODE_OPTIONS.find((m) => m.mode === mode)!;

  return (
    <PdaShell title="采购收货与入库">
      <div className="grid grid-cols-4 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {MODE_OPTIONS.map((item) => (
          <button
            key={item.mode}
            type="button"
            onClick={() => handleModeSwitch(item.mode)}
            className={`h-10 rounded-lg text-xs font-bold ${
              mode === item.mode
                ? 'bg-blue-600 text-white'
                : 'bg-slate-100 text-slate-700'
            }`}
          >
            {item.label}
          </button>
        ))}
      </div>

      {activeModeMeta.todoDocTypes.length > 1 ? (
        <div className="flex items-center gap-2 rounded-xl border border-slate-200 bg-white p-2.5">
          <span className="text-xs font-semibold text-slate-600">来源单据：</span>
          {activeModeMeta.todoDocTypes.map((dt) => (
            <button
              key={dt}
              type="button"
              onClick={() => {
                setSourceDocType(dt);
                setSelectedDoc(null);
                void loadTodos(dt);
              }}
              className={`rounded-lg px-2.5 py-1 text-xs font-bold ${
                sourceDocType === dt
                  ? 'bg-slate-900 text-white'
                  : 'bg-slate-100 text-slate-700'
              }`}
            >
              {dt}
            </button>
          ))}
        </div>
      ) : null}

      <div className="space-y-1.5 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between">
          <span className="text-xs font-bold text-slate-700">
            待作业单据（{todos.length}）
          </span>
          <button
            type="button"
            onClick={() => void loadTodos(sourceDocType)}
            className="text-xs font-semibold text-blue-700"
          >
            刷新
          </button>
        </div>

        {todos.length === 0 ? (
          <div className="py-3 text-center text-xs text-slate-400">暂无待处理单据</div>
        ) : (
          <div className="max-h-44 space-y-1.5 overflow-y-auto">
            {todos.map((doc) => {
              const active = selectedDoc?.id === doc.id;
              return (
                <button
                  key={doc.id}
                  type="button"
                  onClick={() => void handleSelectTodo(doc)}
                  className={`flex w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
                    active
                      ? 'border-blue-600 bg-blue-50 text-blue-950'
                      : 'border-slate-200 bg-slate-50 text-slate-800'
                  }`}
                >
                  <div>
                    <div className="font-mono font-bold">{doc.docNo}</div>
                    <div className="text-[11px] text-slate-500">
                      {doc.partnerName || '供应商'} · 余量 {doc.remainingQty ?? doc.totalQty ?? '-'}
                    </div>
                  </div>
                  <span className="rounded bg-white px-2 py-0.5 text-[11px] font-semibold">
                    {active ? '已选' : '选择'}
                  </span>
                </button>
              );
            })}
          </div>
        )}
      </div>

      {selectedDoc ? (
        <>
          <div className="rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <div className="font-bold text-slate-900">
              当前单据：{selectedDoc.docNo}（{selectedDoc.lines.length} 行）
            </div>
            <div className="mt-1.5 space-y-1">
              {selectedDoc.lines.map((line) => (
                <div
                  key={line.id}
                  className="flex items-center justify-between rounded bg-slate-50 px-2 py-1"
                >
                  <span className="truncate font-medium">
                    {line.materialCode || `#${line.materialId}`} · {line.materialName || '物料'}
                  </span>
                  <span className="shrink-0 font-mono font-bold tabular-nums">
                    待办 {line.remainingQty ?? line.qty - line.executedQty}
                  </span>
                </div>
              ))}
            </div>
          </div>

          <PdaScanBar
            value={scanner.inputValue}
            onChange={scanner.setInputValue}
            onKeyDown={scanner.handleInputKeyDown}
            onScanClick={scanner.submitManual}
            inputRef={scanner.inputRef}
            scanning={scanner.scanning}
            feedback={scanner.feedback}
          />

          {mode === 'pur_iqc' ? (
            <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
              <div className="font-bold text-slate-800">检验结论录入</div>
              <div className="grid grid-cols-3 gap-2">
                {(
                  [
                    ['qualified', '全检合格'],
                    ['partial_qualified', '部分合格'],
                    ['unqualified', '不合格'],
                  ] as const
                ).map(([val, lbl]) => (
                  <button
                    key={val}
                    type="button"
                    onClick={() => setIqcConclusion(val)}
                    className={`h-10 rounded-lg font-bold ${
                      iqcConclusion === val
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-100 text-slate-700'
                    }`}
                  >
                    {lbl}
                  </button>
                ))}
              </div>
              <div className="grid grid-cols-2 gap-2">
                <div>
                  <label className="mb-1 block font-semibold text-slate-600">合格数量</label>
                  <input
                    type="number"
                    value={iqcQualifiedQty}
                    onChange={(e) => setIqcQualifiedQty(e.target.value)}
                    className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-600">不合格数量</label>
                  <input
                    type="number"
                    value={iqcUnqualifiedQty}
                    onChange={(e) => setIqcUnqualifiedQty(e.target.value)}
                    className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
                  />
                </div>
              </div>
            </div>
          ) : (
            <>
              <div className="rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
                <PdaWarehouseLocationPicker
                  warehouseId={warehouseId}
                  locationId={locationId}
                  onWarehouseChange={setWarehouseId}
                  onLocationChange={setLocationId}
                  warehouseLabel="入库/收货仓库"
                  locationLabel="目标库位"
                />
              </div>

              <PdaScannedItemsList
                entries={scannedEntries}
                onRemove={(key) =>
                  setScannedEntries((prev) => prev.filter((item) => item.key !== key))
                }
              />
            </>
          )}

          <PdaSubmitFooter
            label={mode === 'pur_iqc' ? '提交来料检验结果' : '一次性提交作业'}
            status={submitState.status}
            isLocked={submitState.isLocked}
            error={submitState.error}
            queryMessage={submitState.queryMessage}
            notFoundConfirmed={submitState.notFoundConfirmed}
            confirmedFromQuery={submitState.confirmedFromQuery}
            onSubmit={handleSubmit}
            onQueryResult={() => void submitState.queryResult()}
            onConfirmReset={submitState.confirmReset}
          />
        </>
      ) : null}
    </PdaShell>
  );
}
