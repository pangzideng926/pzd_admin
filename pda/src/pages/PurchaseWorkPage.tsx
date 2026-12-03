import { Edit3, Printer, QrCode } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaGeneratedUnitBarcodesCard } from '@/components/PdaGeneratedUnitBarcodesCard';
import { PdaLabelPrintSheet, type PrintableLabelItem } from '@/components/PdaLabelPrintSheet';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { pdaApi } from '@/core/pdaHttp';
import { formatControlTypeLabel, formatDocTypeLabel } from '@/core/pdaLabels';
import {
  buildSubmitPayloadFromEntries,
  getScannedContainers,
  mergeScanResultIntoEntries,
  upsertManualEntry,
  type ScannedEntry,
} from '@/core/pdaScanHelpers';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type {
  BcBarcodeDto,
  PdaDocLineDto,
  PdaDocumentDetailDto,
  PdaTodoDocDto,
} from '@/core/pdaTypes';

type PurchaseMode = 'pur_receive' | 'pur_receipt' | 'pur_temp_receipt' | 'pur_iqc';

const MAX_MANUAL_UNIT_QTY = 500;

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

  // 无码手工数量录入行
  const [manualLine, setManualLine] = useState<PdaDocLineDto | null>(null);
  const [manualQty, setManualQty] = useState<string>('');
  const [manualLotNo, setManualLotNo] = useState<string>('');
  const [manualProduceDate, setManualProduceDate] = useState<string>('');

  // 单品手填自动生成的单品码清单（入库完成后供展示与一键补打）
  const [generatedUnitResult, setGeneratedUnitResult] = useState<{
    docNo?: string | null;
    barcodes: BcBarcodeDto[];
  } | null>(null);
  const [batchPrinting, setBatchPrinting] = useState(false);

  // 收货口现场补打/打标弹窗
  const [printSheetOpen, setPrintSheetOpen] = useState(false);
  const [printSheetConfig, setPrintSheetConfig] = useState<{
    tab: 'reprint' | 'generate' | 'item';
    code?: string;
    materialId?: string;
    materialCode?: string;
    materialName?: string;
    materialSpec?: string;
    uomName?: string;
    lotNo?: string;
    qty?: number;
    genKind?: 'unit' | 'lot';
    initialLabels?: PrintableLabelItem[];
  }>({ tab: 'reprint' });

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
    setManualLine(null);
    setGeneratedUnitResult(null);
  };

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${sourceDocType}:${selectedDoc?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleSelectTodo = useCallback(
    async (todo: PdaTodoDocDto) => {
      try {
        const detail = await pdaApi.getDocument(todo.docType || sourceDocType, todo.id);
        setSelectedDoc(detail);
        setScannedEntries([]);
        setManualLine(null);
        if (detail.warehouseId) {
          setWarehouseId(detail.warehouseId);
        }
        const firstLine = detail.lines?.[0];
        if (mode === 'pur_iqc' && firstLine) {
          setIqcQualifiedQty(String(firstLine.qty ?? 0));
          setIqcUnqualifiedQty('0');
        }
      } catch (err) {
        scanner.setErrorFeedback(
          err instanceof Error ? err.message : '加载单据详情失败',
        );
      }
    },
    [mode, scanner, sourceDocType],
  );

  const handleScanValue = async (value: string) => {
    // 未选定单据时：支持直接扫单据号快速打开待办单据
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
          const docDto: PdaTodoDocDto = {
            id: resolveRes.document.recordId,
            docNo: resolveRes.document.docNo,
            docType: resolveRes.document.pageCode,
            docStatus: resolveRes.document.docStatus ?? 2,
            progress: resolveRes.document.progress ?? 0,
          };
          await handleSelectTodo(docDto);
          scanner.setSuccessFeedback(`已扫描打开单据 ${resolveRes.document.docNo}`);
          return;
        }
        if (resolveRes.kind === 'warehouse' && resolveRes.warehouse) {
          setWarehouseId(resolveRes.warehouse.id);
          setLocationId(resolveRes.warehouse.defaultLocationId ?? undefined);
          scanner.setSuccessFeedback(
            `已预设仓库：${resolveRes.warehouse.code} - ${resolveRes.warehouse.name}`,
            resolveRes.warehouse.defaultLocationCode
              ? `默认库位：${resolveRes.warehouse.defaultLocationCode}`
              : undefined,
          );
          return;
        }
        if (resolveRes.kind === 'location' && resolveRes.location) {
          if (resolveRes.location.isFrozen) {
            scanner.setErrorFeedback(
              `库位「${resolveRes.location.code}」已冻结，不允许收发作业`,
              { errorCode: 'location_frozen', rawValue: value },
            );
            return;
          }
          setWarehouseId(resolveRes.location.warehouseId);
          setLocationId(resolveRes.location.id);
          scanner.setSuccessFeedback(
            `已预设库位：${resolveRes.location.code}`,
            resolveRes.location.warehouseName ?? undefined,
          );
          return;
        }
      } catch {
        // 走下方标准错误引导
      }
      scanner.setErrorFeedback('请先选择待作业单据（或直接扫描单据号）', {
        rawValue: value,
      });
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

      // 支持直接扫仓库编码切换收货仓库与默认库位
      if (res.kind === 'warehouse' && res.warehouse) {
        setWarehouseId(res.warehouse.id);
        setLocationId(res.warehouse.defaultLocationId ?? undefined);
        scanner.setSuccessFeedback(
          `已切换仓库：${res.warehouse.code} - ${res.warehouse.name}`,
          res.warehouse.defaultLocationCode
            ? `默认库位：${res.warehouse.defaultLocationCode}`
            : '请继续扫描库位或物料条码',
        );
        return;
      }

      // 支持直接扫库位编码同步切换所属仓库与目标库位
      if (res.kind === 'location' && res.location) {
        setWarehouseId(res.location.warehouseId);
        setLocationId(res.location.id);
        scanner.setSuccessFeedback(
          `已切换库位：${res.location.code} (${res.location.name})`,
          res.location.warehouseName
            ? `所属仓库：${res.location.warehouseName}`
            : undefined,
        );
        return;
      }

      const merged = mergeScanResultIntoEntries(scannedEntries, res, selectedDoc.lines);
      if (!merged.ok) {
        scanner.setErrorFeedback(merged.error || '扫码校验失败', {
          errorCode: res.errorCode ?? undefined,
          guidance: res.guidance ?? undefined,
          rawValue: value,
        });
        return;
      }
      setScannedEntries(merged.entries);
      scanner.setSuccessFeedback(
        res.kind === 'material'
          ? `已加入无码物料 ${res.material?.code ?? value}（可调整数量）`
          : `已加入 ${merged.addedCount} 条明细`,
        value,
      );
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码校验失败', {
        rawValue: value,
      });
    }
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });

  const openManualQtyEditor = (line: PdaDocLineDto) => {
    const remaining = line.remainingQty ?? Math.max(0, line.qty - line.executedQty);
    setManualLine(line);
    const defaultQty = remaining > 0 ? remaining : 1;
    setManualQty(
      line.controlType?.toLowerCase() === 'unit'
        ? String(Math.max(1, Math.floor(defaultQty)))
        : String(defaultQty),
    );
    setManualLotNo(line.lotNo ?? '');
    setManualProduceDate('');
  };

  const confirmManualLineAdd = () => {
    if (!manualLine) return;
    const isUnitCtrl = manualLine.controlType?.toLowerCase() === 'unit';
    const qtyNum = Number(manualQty);
    if (!Number.isFinite(qtyNum) || qtyNum <= 0) {
      scanner.setErrorFeedback('手工收货数量必须大于 0', { showOverlay: false });
      return;
    }
    if (isUnitCtrl && (!Number.isInteger(qtyNum) || qtyNum > MAX_MANUAL_UNIT_QTY)) {
      scanner.setErrorFeedback(
        `单品管理物料手填数量必须为 1 至 ${MAX_MANUAL_UNIT_QTY} 的正整数`,
        { showOverlay: false },
      );
      return;
    }
    const next = upsertManualEntry(scannedEntries, {
      materialId: manualLine.materialId,
      materialCode: manualLine.materialCode,
      materialName: manualLine.materialName,
      controlType: manualLine.controlType ?? 'item',
      lotNo: manualLotNo.trim() || manualLine.lotNo || null,
      qty: qtyNum,
      warehouseId,
      locationId,
      sourceLineId: manualLine.id,
      produceDate: manualProduceDate.trim() || null,
      mode: 'add',
    });
    setScannedEntries(next);
    scanner.setSuccessFeedback(
      isUnitCtrl
        ? `已加入单品手填明细：${manualLine.materialCode || manualLine.materialName} ×${qtyNum}（提交时将自动生成 ${qtyNum} 个单品码并入库）`
        : `已加入无码收货：${manualLine.materialCode || manualLine.materialName} ×${qtyNum}`,
    );
    setManualLine(null);
    scanner.focusInput();
  };

  const openDockPrintForLine = (line?: PdaDocLineDto) => {
    if (!line) {
      const lastEntry = [...scannedEntries].reverse().find((e) => Boolean(e.barcodeCode));
      setPrintSheetConfig({
        tab: lastEntry ? 'reprint' : 'generate',
        code: lastEntry?.barcodeCode ?? '',
        materialId: selectedDoc?.lines[0]?.materialId ?? '',
        materialCode: selectedDoc?.lines[0]?.materialCode ?? '',
        materialName: selectedDoc?.lines[0]?.materialName ?? '',
        materialSpec: selectedDoc?.lines[0]?.materialSpec ?? '',
        uomName: selectedDoc?.lines[0]?.uomName ?? '',
        lotNo: selectedDoc?.lines[0]?.lotNo ?? '',
        qty: selectedDoc?.lines[0]?.remainingQty ?? selectedDoc?.lines[0]?.qty ?? 1,
      });
      setPrintSheetOpen(true);
      return;
    }

    const isItemCtrl = line.controlType?.toLowerCase() === 'item';
    const rem = line.remainingQty ?? Math.max(1, line.qty - line.executedQty);
    setPrintSheetConfig({
      tab: isItemCtrl ? 'item' : 'generate',
      materialId: line.materialId,
      materialCode: line.materialCode ?? '',
      materialName: line.materialName ?? '',
      materialSpec: line.materialSpec ?? '',
      uomName: line.uomName ?? '',
      lotNo: line.lotNo ?? '',
      qty: rem,
      genKind: line.controlType?.toLowerCase() === 'unit' ? 'unit' : 'lot',
    });
    setPrintSheetOpen(true);
  };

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
      scanner.setErrorFeedback('请先扫描条码/容器，或点击明细行「无码手填」录入收货数量');
      return;
    }

    const activeDoc = selectedDoc;
    const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
      warehouseId,
      locationId,
      sourcePage: activeDoc.docType || sourceDocType,
      sourceId: activeDoc.id,
      allowAutoGenerateUnit: true,
    });

    setGeneratedUnitResult(null);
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
      const generated = res.generatedBarcodes ?? [];
      if (generated.length > 0) {
        setGeneratedUnitResult({
          docNo: res.data?.docNo ?? activeDoc.docNo,
          barcodes: generated,
        });
      }
      setScannedEntries([]);
      await refreshActiveSelection(activeDoc, sourceDocType);
      return res;
    }, `${MODE_OPTIONS.find((m) => m.mode === mode)?.label} (${activeDoc.docNo})`);
  };

  const handleReprintAllGenerated = async () => {
    if (!generatedUnitResult || generatedUnitResult.barcodes.length === 0) return;
    const list = generatedUnitResult.barcodes;
    setBatchPrinting(true);
    try {
      await pdaApi.submitPrintRequest({
        requestId: `pda-unit-reprint-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`,
        templateCode: 'bc_unit_label',
        bizType: 'bc_barcode',
        bizIds: list.map((b) => b.code),
        copies: 1,
        terminal: 'Pda',
        isReprint: true,
        records: list.map((b) => ({
          code: b.code,
          materialCode: b.materialCode ?? '',
          materialName: b.materialName ?? '',
          materialSpec: b.materialSpec ?? '',
          lotNo: b.lotNo ?? '',
          qty: b.qty,
          uomName: b.uomName ?? '',
        })),
      });
      const printable: PrintableLabelItem[] = list.map((b) => ({
        code: b.code,
        kind: 'unit',
        materialCode: b.materialCode,
        materialName: b.materialName,
        materialSpec: b.materialSpec,
        lotNo: b.lotNo,
        qty: b.qty,
        uomName: b.uomName,
      }));
      setPrintSheetConfig({
        tab: 'reprint',
        code: list[0].code,
        materialId: list[0].materialId ?? '',
        materialCode: list[0].materialCode ?? '',
        materialName: list[0].materialName ?? '',
        materialSpec: list[0].materialSpec ?? '',
        uomName: list[0].uomName ?? '',
        lotNo: list[0].lotNo ?? '',
        qty: 1,
        initialLabels: printable,
      });
      setPrintSheetOpen(true);
      if (typeof window !== 'undefined' && typeof window.print === 'function') {
        try {
          window.print();
        } catch {
          // Ignore print errors in headless environments
        }
      }
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '批量补打请求失败');
    } finally {
      setBatchPrinting(false);
    }
  };

  const manualUnitQtyTotal = scannedEntries
    .filter((e) => e.entryMode === 'manual' && e.controlType?.toLowerCase() === 'unit')
    .reduce((sum, e) => sum + e.qty, 0);
  const manualPanelQtyNum = Number(manualQty);
  const manualPanelIsUnit = manualLine?.controlType?.toLowerCase() === 'unit';
  const manualPanelUnitValid =
    Number.isInteger(manualPanelQtyNum) &&
    manualPanelQtyNum >= 1 &&
    manualPanelQtyNum <= MAX_MANUAL_UNIT_QTY;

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
            ? '请扫描条码 / 箱码 / 库位码 / 单号'
            : '请扫描待办单据号 / 仓库 / 库位编码'
        }
      />

      {activeModeMeta.todoDocTypes.length > 1 ? (
        <div className="flex flex-wrap items-center gap-2 rounded-xl border border-slate-200 bg-white p-2.5">
          <span className="text-xs font-semibold text-slate-600">来源单据：</span>
          {activeModeMeta.todoDocTypes.map((dt) => (
            <button
              key={dt}
              type="button"
              onClick={() => {
                setSourceDocType(dt);
                setSelectedDoc(null);
                setManualLine(null);
                void loadTodos(dt);
              }}
              className={`min-h-10 rounded-lg px-3 py-2 text-xs font-bold ${
                sourceDocType === dt
                  ? 'bg-slate-900 text-white'
                  : 'bg-slate-100 text-slate-700'
              }`}
            >
              {formatDocTypeLabel(dt)}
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
            className="inline-flex min-h-10 items-center rounded-lg px-3 py-2 text-xs font-semibold text-blue-700 hover:bg-blue-50"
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
                  className={`flex min-h-11 w-full items-center justify-between rounded-lg border px-3 py-2 text-left text-xs ${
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
            <div className="flex items-center justify-between gap-2">
              <div className="font-bold text-slate-900">
                当前单据：{selectedDoc.docNo}（{selectedDoc.lines.length} 行）
              </div>
              {mode !== 'pur_iqc' ? (
                <button
                  type="button"
                  onClick={() => openDockPrintForLine()}
                  className="inline-flex min-h-10 items-center gap-1 rounded-lg bg-blue-50 px-3 py-2 text-xs font-bold text-blue-700 hover:bg-blue-100"
                >
                  <Printer className="h-3.5 w-3.5" />
                  收货口打标/补打
                </button>
              ) : null}
            </div>

            <div className="mt-2 space-y-1.5">
              {selectedDoc.lines.map((line) => (
                <div
                  key={line.id}
                  className="space-y-1.5 rounded-lg border border-slate-200 bg-slate-50 p-2"
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="min-w-0 flex-1">
                      <div className="truncate font-semibold text-slate-900">
                        {line.materialCode || `#${line.materialId}`} ·{' '}
                        {line.materialName || '物料'}
                      </div>
                      <div className="mt-0.5 flex flex-wrap items-center gap-1.5 text-[11px] text-slate-500">
                        <span className="rounded bg-white px-1.5 py-0.5 font-semibold text-slate-700">
                          {formatControlTypeLabel(line.controlType)}
                        </span>
                        {line.lotNo ? <span>批号 {line.lotNo}</span> : null}
                      </div>
                    </div>
                    <span className="shrink-0 font-mono font-bold tabular-nums text-blue-700">
                      待办 {line.remainingQty ?? line.qty - line.executedQty}
                    </span>
                  </div>

                  {mode !== 'pur_iqc' ? (
                    <div className="flex flex-wrap gap-2 pt-0.5">
                      <button
                        type="button"
                        onClick={() => openManualQtyEditor(line)}
                        className="inline-flex min-h-10 items-center gap-1.5 rounded-lg border border-amber-300 bg-amber-50 px-3 py-2 text-xs font-bold text-amber-900"
                      >
                        <Edit3 className="h-3.5 w-3.5" />
                        无码手填数量
                      </button>
                      <button
                        type="button"
                        onClick={() => openDockPrintForLine(line)}
                        className="inline-flex min-h-10 items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 py-2 text-xs font-semibold text-slate-700"
                      >
                        <QrCode className="h-3.5 w-3.5" />
                        现场打标/补打
                      </button>
                    </div>
                  ) : null}
                </div>
              ))}
            </div>

            {manualLine ? (
              <div
                data-testid="pda-manual-qty-panel"
                className="mt-2.5 space-y-2 rounded-xl border border-amber-300 bg-amber-50/70 p-3"
              >
                <div className="flex items-center justify-between gap-2 font-bold text-amber-950">
                  <span>
                    {manualPanelIsUnit ? '单品手填生码收货：' : '无码手工收货：'}
                    {manualLine.materialCode || manualLine.materialId} ·{' '}
                    {manualLine.materialName}
                  </span>
                  <button
                    type="button"
                    onClick={() => setManualLine(null)}
                    className="inline-flex min-h-9 items-center rounded-md px-2.5 text-xs font-semibold text-slate-600 hover:bg-amber-100"
                  >
                    取消
                  </button>
                </div>

                {manualPanelIsUnit ? (
                  <div className="rounded-lg border border-blue-200 bg-blue-50 px-2.5 py-2 text-xs font-semibold text-blue-900">
                    {manualPanelUnitValid
                      ? `单品管理物料：提交后将自动生成 ${manualPanelQtyNum} 个单品码并入库（一物一码，支持现场一键补打）`
                      : `单品管理物料：请输入正整数数量（1~${MAX_MANUAL_UNIT_QTY}），提交后将自动生成对应数量单品码并入库`}
                  </div>
                ) : null}

                <div className="grid grid-cols-2 gap-2">
                  <div>
                    <label className="mb-1 block text-[11px] font-semibold text-slate-700">
                      本次实收数量{manualPanelIsUnit ? '（正整数）' : ''}
                    </label>
                    <input
                      type="number"
                      min={manualPanelIsUnit ? 1 : 0.0001}
                      step={manualPanelIsUnit ? 1 : 'any'}
                      inputMode={manualPanelIsUnit ? 'numeric' : 'decimal'}
                      aria-label="无码手填数量"
                      value={manualQty}
                      onChange={(e) => setManualQty(e.target.value)}
                      className="h-10 w-full rounded-lg border border-amber-300 bg-white px-2.5 font-mono text-sm"
                    />
                  </div>
                  <div>
                    <label className="mb-1 block text-[11px] font-semibold text-slate-700">
                      批次号（可选）
                    </label>
                    <input
                      type="text"
                      aria-label="无码手填批次"
                      value={manualLotNo}
                      onChange={(e) => setManualLotNo(e.target.value)}
                      placeholder="无批次可留空"
                      className="h-10 w-full rounded-lg border border-amber-300 bg-white px-2.5 text-xs"
                    />
                  </div>
                </div>
                {manualPanelIsUnit ? (
                  <div>
                    <label className="mb-1 block text-[11px] font-semibold text-slate-700">
                      生产日期（可选，用于自动计算有效期）
                    </label>
                    <input
                      type="date"
                      aria-label="无码手填生产日期"
                      value={manualProduceDate}
                      onChange={(e) => setManualProduceDate(e.target.value)}
                      className="h-10 w-full rounded-lg border border-amber-300 bg-white px-2.5 text-xs"
                    />
                  </div>
                ) : null}
                <button
                  type="button"
                  onClick={confirmManualLineAdd}
                  className="h-11 w-full rounded-lg bg-amber-600 font-bold text-white active:bg-amber-700"
                >
                  {manualPanelIsUnit && manualPanelUnitValid
                    ? `确认加入（将自动生成 ${manualPanelQtyNum} 个单品码）`
                    : '加入无码收货明细'}
                </button>
              </div>
            ) : null}
          </div>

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
                onQtyChange={(key, nextQty) =>
                  setScannedEntries((prev) =>
                    prev.map((item) => (item.key === key ? { ...item, qty: nextQty } : item)),
                  )
                }
                onReprintEntry={(entry) => {
                  setPrintSheetConfig({
                    tab: 'reprint',
                    code: entry.barcodeCode,
                    materialId: entry.materialId,
                    materialCode: entry.materialCode ?? '',
                    materialName: entry.materialName ?? '',
                    lotNo: entry.lotNo ?? '',
                    qty: entry.qty,
                  });
                  setPrintSheetOpen(true);
                }}
                onRemove={(key) =>
                  setScannedEntries((prev) => prev.filter((item) => item.key !== key))
                }
              />
            </>
          )}
        </>
      ) : null}

      {manualUnitQtyTotal > 0 ? (
        <div
          role="status"
          className="rounded-xl border border-blue-300 bg-blue-50 px-3 py-2 text-xs font-semibold text-blue-900"
        >
          提示：本次单品物料手填数量合计 {manualUnitQtyTotal}，提交后将自动生成{' '}
          {manualUnitQtyTotal} 个单品码并入库。
        </div>
      ) : null}

      {generatedUnitResult && generatedUnitResult.barcodes.length > 0 ? (
        <PdaGeneratedUnitBarcodesCard
          docNo={generatedUnitResult.docNo}
          barcodes={generatedUnitResult.barcodes}
          printing={batchPrinting}
          onReprintAll={() => void handleReprintAllGenerated()}
          onReprintSingle={(bc) => {
            setPrintSheetConfig({
              tab: 'reprint',
              code: bc.code,
              materialId: bc.materialId ?? '',
              materialCode: bc.materialCode ?? '',
              materialName: bc.materialName ?? '',
              materialSpec: bc.materialSpec ?? '',
              uomName: bc.uomName ?? '',
              lotNo: bc.lotNo ?? '',
              qty: bc.qty,
            });
            setPrintSheetOpen(true);
          }}
          onDismiss={() => setGeneratedUnitResult(null)}
        />
      ) : null}

      <PdaSubmitFooter
        label={mode === 'pur_iqc' ? '提交来料检验结果' : '一次性提交作业'}
        status={submitState.status}
        isLocked={submitState.isLocked}
        error={submitState.error}
        queryMessage={submitState.queryMessage}
        notFoundConfirmed={submitState.notFoundConfirmed}
        confirmedFromQuery={submitState.confirmedFromQuery}
        disabled={!selectedDoc}
        onSubmit={handleSubmit}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
      />

      <PdaLabelPrintSheet
        open={printSheetOpen}
        onClose={() => {
          setPrintSheetOpen(false);
          scanner.focusInput();
        }}
        initialTab={printSheetConfig.tab}
        initialCode={printSheetConfig.code}
        initialMaterialId={printSheetConfig.materialId}
        initialMaterialCode={printSheetConfig.materialCode}
        initialMaterialName={printSheetConfig.materialName}
        initialMaterialSpec={printSheetConfig.materialSpec}
        initialUomName={printSheetConfig.uomName}
        initialLotNo={printSheetConfig.lotNo}
        initialQty={printSheetConfig.qty}
        initialLabels={printSheetConfig.initialLabels}
        defaultGenerateKind={printSheetConfig.genKind}
        onPrinted={(items: PrintableLabelItem[]) => {
          scanner.setSuccessFeedback(`已提交打印任务（${items.length} 张标签）`);
        }}
        onGeneratedBarcodes={(created) => {
          if (!selectedDoc) return;
          setScannedEntries((prev) => {
            let next = [...prev];
            for (const bc of created) {
              const matched = selectedDoc.lines.find((l) => l.materialId === bc.materialId);
              if (next.some((e) => e.barcodeCode === bc.code)) continue;
              next = [
                ...next,
                {
                  key: `${bc.code}::`,
                  entryMode: 'barcode',
                  barcodeId: bc.id,
                  barcodeCode: bc.code,
                  materialId: bc.materialId ?? '',
                  materialCode: bc.materialCode ?? null,
                  materialName: bc.materialName ?? null,
                  lotNo: bc.lotNo ?? null,
                  qty: bc.qty,
                  warehouseId,
                  locationId,
                  lineId: matched?.id ?? null,
                  sourceLineId: matched?.id ?? null,
                },
              ];
            }
            return next;
          });
        }}
      />
    </PdaShell>
  );
}
