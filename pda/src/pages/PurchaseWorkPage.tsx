import { Edit3, Printer, QrCode } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaGeneratedUnitBarcodesCard } from '@/components/PdaGeneratedUnitBarcodesCard';
import { PdaLabelPrintSheet, type PrintableLabelItem } from '@/components/PdaLabelPrintSheet';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaScannedItemsList } from '@/components/PdaScannedItemsList';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { ApiClientError } from '@shared/api/client';
import { pdaApi } from '@/core/pdaHttp';
import { formatControlTypeLabel, formatDocTypeLabel } from '@/core/pdaLabels';
import { formatServerRemaining, serverRemainingQty } from '@/core/remainingQty';
import { Btn } from '@/ui/ActionBar';
import { BottomSheet } from '@/ui/BottomSheet';
import { DocCard } from '@/ui/DocCard';
import { OrderChipBar } from '@/ui/OrderChipBar';
import { useOpenQueriedDoc } from '@/flows/useOpenQueriedDoc';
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
import type {
  BcBarcodeDto,
  PdaDocLineDto,
  PdaDocumentDetailDto,
  PdaTodoDocDto,
} from '@/core/pdaTypes';

type PurchaseMode = 'pur_receive' | 'pur_receipt' | 'pur_temp_receipt' | 'pur_iqc';
type IqcConclusion = 'qualified' | 'partial_qualified' | 'unqualified';

interface IqcLineInputState {
  qualifiedQty: string;
  unqualifiedQty: string;
  defectDesc: string;
}

interface PurchaseDraftState {
  mode: PurchaseMode;
  sourceDocType: string;
  selectedDoc: PdaDocumentDetailDto | null;
  scannedEntries: ScannedEntry[];
  warehouseId?: string;
  locationId?: string;
  iqcLineInputs?: Record<string, IqcLineInputState>;
  iqcConclusion?: IqcConclusion;
  iqcDefectDesc?: string;
  iqcRemark?: string;
}

const MAX_MANUAL_UNIT_QTY = 500;

const SAMPLING_MODE_LABELS: Record<string, string> = {
  aql: 'AQL 抽样',
  full: '全检',
  skip: '免检',
  random: '随机抽样',
};

const AQL_SEVERITY_LABELS: Record<string, string> = {
  normal: '正常检验',
  tightened: '加严检验',
  reduced: '放宽检验',
};

function readStr(val: unknown): string | null {
  if (typeof val === 'string' && val.trim() !== '') return val.trim();
  return null;
}

function readNum(val: unknown): number | null {
  if (typeof val === 'number' && Number.isFinite(val)) return val;
  if (typeof val === 'string' && val.trim() !== '') {
    const n = Number(val);
    return Number.isFinite(n) ? n : null;
  }
  return null;
}

function extractIqcHeaderMeta(doc: PdaDocumentDetailDto) {
  const extra = doc.extraFields ?? {};
  return {
    inspectPlanCode:
      doc.inspectPlanCode ?? readStr(extra.inspect_plan_code ?? extra.inspectPlanCode),
    samplingMode: doc.samplingMode ?? readStr(extra.sampling_mode ?? extra.samplingMode),
    sampleQty: doc.sampleQty ?? readNum(extra.sample_qty ?? extra.sampleQty),
    aqlCodeLetter:
      doc.aqlCodeLetter ?? readStr(extra.aql_code_letter ?? extra.aqlCodeLetter),
    aqlAc: doc.aqlAc ?? readNum(extra.aql_ac ?? extra.aqlAc),
    aqlRe: doc.aqlRe ?? readNum(extra.aql_re ?? extra.aqlRe),
    aqlSeverity: doc.aqlSeverity ?? readStr(extra.aql_severity ?? extra.aqlSeverity),
    conclusion: doc.conclusion ?? readStr(extra.conclusion),
    defectDesc: doc.defectDesc ?? readStr(extra.defect_desc ?? extra.defectDesc),
  };
}

function buildInitialIqcLineInputs(lines: readonly PdaDocLineDto[]): Record<string, IqcLineInputState> {
  const map: Record<string, IqcLineInputState> = {};
  for (const line of lines) {
    const inspectMax = line.inspectQty ?? line.qty ?? 0;
    const hasSavedCounts =
      (line.qualifiedQty !== undefined && line.qualifiedQty > 0) ||
      (line.unqualifiedQty !== undefined && line.unqualifiedQty > 0);
    map[line.id] = {
      qualifiedQty: String(hasSavedCounts ? (line.qualifiedQty ?? 0) : inspectMax),
      unqualifiedQty: String(hasSavedCounts ? (line.unqualifiedQty ?? 0) : 0),
      defectDesc: line.defectDesc ?? '',
    };
  }
  return map;
}

function deriveIqcConclusion(
  lines: readonly PdaDocLineDto[],
  inputs: Record<string, IqcLineInputState>,
): IqcConclusion {
  let totalQualified = 0;
  let totalUnqualified = 0;
  for (const line of lines) {
    const entry = inputs[line.id];
    totalQualified += Math.max(0, Number(entry?.qualifiedQty ?? 0) || 0);
    totalUnqualified += Math.max(0, Number(entry?.unqualifiedQty ?? 0) || 0);
  }
  if (totalUnqualified <= 0) {
    return 'qualified';
  }
  if (totalQualified <= 0) {
    return 'unqualified';
  }
  return 'partial_qualified';
}

const MODE_OPTIONS: Array<{
  mode: PurchaseMode;
  label: string;
  todoDocTypes: string[];
}> = [
  { mode: 'pur_receive', label: '采购暂收', todoDocTypes: ['pur_order', 'pur_delivery'] },
  { mode: 'pur_receipt', label: '采购入库', todoDocTypes: ['pur_receipt'] },
  { mode: 'pur_temp_receipt', label: '暂收入库', todoDocTypes: ['pur_receive'] },
  { mode: 'pur_iqc', label: '来料检验', todoDocTypes: ['pur_iqc'] },
];

export interface PurchaseWorkPageProps {
  lockedModes?: PurchaseMode[];
  title?: string;
  pageKey?: string;
}

const LOCKED_PURCHASE_LABELS: Partial<Record<PurchaseMode, string>> = {
  pur_receipt: '收货入库',
  pur_receive: '仅暂收',
};

export default function PurchaseWorkPage({
  lockedModes,
  title = '采购收货与入库',
  pageKey = 'work-purchase',
}: PurchaseWorkPageProps = {}) {
  const draftPath =
    lockedModes?.length === 1 && lockedModes[0] === 'pur_iqc'
      ? '/qc/iqc'
      : lockedModes?.length === 1 && lockedModes[0] === 'pur_temp_receipt'
        ? '/in/temp-putin'
        : lockedModes
          ? '/in/receive'
          : '/work/purchase';
  const draft = usePdaDraft<PurchaseDraftState>({
    pagePath: draftPath,
    isEmpty: (d) =>
      !d.selectedDoc &&
      d.scannedEntries.length === 0 &&
      !d.warehouseId &&
      !d.locationId &&
      d.mode === 'pur_receipt' &&
      d.sourceDocType === 'pur_receive',
  });

  const usableDraft =
    draft.initialDraft &&
    (!lockedModes || !draft.initialDraft.mode || lockedModes.includes(draft.initialDraft.mode))
      ? draft.initialDraft
      : null;
  const [mode, setMode] = useState<PurchaseMode>(() => {
    const draftMode = usableDraft?.mode;
    if (lockedModes && lockedModes.length > 0) {
      if (draftMode && lockedModes.includes(draftMode)) {
        return draftMode;
      }
      return lockedModes[0];
    }
    return draftMode ?? 'pur_receipt';
  });
  const [sourceDocType, setSourceDocType] = useState<string>(() => {
    const active =
      lockedModes && lockedModes.length > 0
        ? lockedModes.includes(usableDraft?.mode as PurchaseMode)
          ? (usableDraft?.mode as PurchaseMode)
          : lockedModes[0]
        : (usableDraft?.mode ?? 'pur_receipt');
    const allowed = MODE_OPTIONS.find((item) => item.mode === active)?.todoDocTypes ?? ['pur_receive'];
    const fromDraft = usableDraft?.sourceDocType;
    return fromDraft && allowed.includes(fromDraft) ? fromDraft : allowed[0];
  });
  const [todos, setTodos] = useState<PdaTodoDocDto[]>([]);
  const [listError, setListError] = useState<string | null>(null);
  const [selectedDoc, setSelectedDoc] = useState<PdaDocumentDetailDto | null>(
    () => usableDraft?.selectedDoc ?? null,
  );
  const [scannedEntries, setScannedEntries] = useState<ScannedEntry[]>(
    () => usableDraft?.scannedEntries ?? [],
  );
  const [warehouseId, setWarehouseId] = useState<string | undefined>(
    () => usableDraft?.warehouseId,
  );
  const [locationId, setLocationId] = useState<string | undefined>(
    () => usableDraft?.locationId,
  );

  // 无码手工数量录入行
  const [manualLine, setManualLine] = useState<PdaDocLineDto | null>(null);
  const [manualQty, setManualQty] = useState<string>('');
  const [manualLotNo, setManualLotNo] = useState<string>('');
  const [manualProduceDate, setManualProduceDate] = useState<string>('');
  const [lotPrompt, setLotPrompt] = useState<{
    materialId: string;
    materialCode: string;
    materialName: string;
    sourceLineId?: string | null;
    warehouseId?: string | null;
    locationId?: string | null;
  } | null>(null);
  const [lotInput, setLotInput] = useState('');
  const [resultLink, setResultLink] = useState<{ label: string; to: string } | null>(null);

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

  // IQC 多行检验状态
  const [iqcLineInputs, setIqcLineInputs] = useState<Record<string, IqcLineInputState>>(
    () => draft.initialDraft?.iqcLineInputs ?? {},
  );
  const [iqcConclusion, setIqcConclusion] = useState<IqcConclusion>(
    () => draft.initialDraft?.iqcConclusion ?? 'qualified',
  );
  const [iqcDefectDesc, setIqcDefectDesc] = useState<string>(
    () => draft.initialDraft?.iqcDefectDesc ?? '',
  );
  const [iqcRemark, setIqcRemark] = useState<string>(
    () => draft.initialDraft?.iqcRemark ?? '',
  );

  const submitState = usePdaSubmit({ actionLabel: '采购作业提交' });
  const enqueueOffline = usePdaOfflineQueueStore((s) => s.enqueue);

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      mode,
      sourceDocType,
      selectedDoc,
      scannedEntries,
      warehouseId,
      locationId,
      iqcLineInputs,
      iqcConclusion,
      iqcDefectDesc,
      iqcRemark,
    });
  }, [
    saveDraft,
    iqcConclusion,
    iqcDefectDesc,
    iqcLineInputs,
    iqcRemark,
    locationId,
    mode,
    scannedEntries,
    selectedDoc,
    sourceDocType,
    warehouseId,
  ]);

  const loadTodos = useCallback(async (docType: string): Promise<PdaTodoDocDto[]> => {
    try {
      const list = await pdaApi.getTodos(docType);
      const items = Array.isArray(list) ? list : [];
      setListError(null);
      setTodos(items);
      return items;
    } catch (err) {
      setTodos([]);
      setListError(
        err instanceof ApiClientError && (err.httpStatus === 403 || err.code === 403)
          ? '没有权限查看这些单据'
          : null,
      );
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
        if (!cancelled) {
          setListError(null);
          setTodos(Array.isArray(list) ? list : []);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setTodos([]);
          setListError(
            err instanceof ApiClientError && (err.httpStatus === 403 || err.code === 403)
              ? '没有权限查看这些单据'
              : null,
          );
        }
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
    setIqcLineInputs({});
    setIqcConclusion('qualified');
    setIqcDefectDesc('');
    setIqcRemark('');
    scanner.focusInput();
  };

  const handleClearDraft = () => {
    draft.clearDraft();
    const nextMode = lockedModes?.[0] ?? 'pur_receipt';
    setMode(nextMode);
    setSourceDocType(MODE_OPTIONS.find((item) => item.mode === nextMode)?.todoDocTypes[0] ?? 'pur_receive');
    setSelectedDoc(null);
    setScannedEntries([]);
    setWarehouseId(undefined);
    setLocationId(undefined);
    setManualLine(null);
    setIqcLineInputs({});
    setIqcConclusion('qualified');
    setIqcDefectDesc('');
    setIqcRemark('');
    scanner.focusInput();
  };

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: `${mode}:${sourceDocType}:${selectedDoc?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleSelectTodo = async (todo: PdaTodoDocDto) => {
    try {
      const detail = await pdaApi.getDocument(todo.docType || sourceDocType, todo.id);
      setSelectedDoc(detail);
      setScannedEntries([]);
      setManualLine(null);
      if (detail.warehouseId) {
        setWarehouseId(detail.warehouseId);
      }
      if (mode === 'pur_iqc' || detail.docType === 'pur_iqc') {
        const initialLines = buildInitialIqcLineInputs(detail.lines ?? []);
        setIqcLineInputs(initialLines);
        const meta = extractIqcHeaderMeta(detail);
        const derived = deriveIqcConclusion(detail.lines ?? [], initialLines);
        if (
          meta.conclusion === 'qualified' ||
          meta.conclusion === 'partial_qualified' ||
          meta.conclusion === 'unqualified'
        ) {
          setIqcConclusion(meta.conclusion);
        } else {
          setIqcConclusion(derived);
        }
        setIqcDefectDesc(meta.defectDesc ?? '');
        setIqcRemark(detail.remark ?? '');
      }
      scanner.focusInput();
    } catch (err) {
      scanner.setErrorFeedback(
        err instanceof Error ? err.message : '加载单据详情失败',
        { category: 'submit', showOverlay: false },
      );
    }
  };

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

      const materialControl = (res.material?.controlType ?? '').toLowerCase();
      if (
        res.kind === 'material' &&
        res.material &&
        (materialControl === 'lot' || materialControl === 'batch')
      ) {
        const matched = selectedDoc.lines.find((line) => line.materialId === res.material?.id);
        setLotPrompt({
          materialId: res.material.id,
          materialCode: res.material.code,
          materialName: res.material.name,
          sourceLineId: matched?.id,
          warehouseId: matched?.warehouseId,
          locationId: matched?.locationId,
        });
        setLotInput('');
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
  useOpenQueriedDoc(scanHandlerRef);

  const confirmLotPrompt = () => {
    if (!lotPrompt) return;
    const lotNo = lotInput.trim();
    if (!lotNo) {
      scanner.setErrorFeedback('请填写批号', { category: 'validation', showOverlay: false });
      return;
    }
    const line = selectedDoc?.lines.find((item) => item.id === lotPrompt.sourceLineId);
    const rem = serverRemainingQty(line);
    setScannedEntries((prev) =>
      upsertManualEntry(prev, {
        materialId: lotPrompt.materialId,
        materialCode: lotPrompt.materialCode,
        materialName: lotPrompt.materialName,
        controlType: 'lot',
        lotNo,
        qty: rem !== null && rem > 0 ? rem : 1,
        warehouseId: lotPrompt.warehouseId,
        locationId: lotPrompt.locationId,
        sourceLineId: lotPrompt.sourceLineId,
        mode: 'add',
      }),
    );
    setLotPrompt(null);
    setLotInput('');
    scanner.setSuccessFeedback(`已加入 ${lotPrompt.materialCode} 批号 ${lotNo}`);
    scanner.focusInput();
  };

  const openManualQtyEditor = (line: PdaDocLineDto) => {
    const remaining = serverRemainingQty(line) ?? Math.max(0, line.qty - line.executedQty);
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
      scanner.setErrorFeedback('手工收货数量必须大于 0', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    const manualRemaining = serverRemainingQty(manualLine);
    if (manualRemaining !== null && qtyNum > manualRemaining + 1e-9) {
      scanner.setErrorFeedback(`超出未收 ${manualRemaining}`, {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    if (isUnitCtrl && (!Number.isInteger(qtyNum) || qtyNum > MAX_MANUAL_UNIT_QTY)) {
      scanner.setErrorFeedback(
        `单品管理物料手填数量必须为 1 至 ${MAX_MANUAL_UNIT_QTY} 的正整数`,
        { category: 'validation', showOverlay: false },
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
    const rem = serverRemainingQty(line) ?? Math.max(1, line.qty - line.executedQty);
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

  const validateIqcLines = (activeDoc: PdaDocumentDetailDto) => {
    if (activeDoc.lines.length === 0) {
      scanner.setErrorFeedback('当前检验单没有明细行', {
        category: 'validation',
        showOverlay: false,
      });
      return null;
    }

    const payloadLines: Array<{
      lineId: string;
      qualifiedQty: number;
      unqualifiedQty: number;
      defectDesc?: string | null;
    }> = [];

    for (const line of activeDoc.lines) {
      const draftLine = iqcLineInputs[line.id] ?? {
        qualifiedQty: String(line.inspectQty ?? line.qty ?? 0),
        unqualifiedQty: '0',
        defectDesc: '',
      };
      const qualifiedQty = Number(draftLine.qualifiedQty);
      const unqualifiedQty = Number(draftLine.unqualifiedQty);
      const inspectLimit = line.inspectQty ?? line.qty ?? 0;

      if (
        !Number.isFinite(qualifiedQty) ||
        !Number.isFinite(unqualifiedQty) ||
        qualifiedQty < 0 ||
        unqualifiedQty < 0
      ) {
        scanner.setErrorFeedback(`第 ${line.sort} 行合格/不合格数量不能为负数`, {
          category: 'validation',
          showOverlay: false,
        });
        return null;
      }
      if (qualifiedQty + unqualifiedQty <= 0) {
        scanner.setErrorFeedback(`第 ${line.sort} 行合格与不合格数量之和必须大于 0`, {
          category: 'validation',
          showOverlay: false,
        });
        return null;
      }
      if (qualifiedQty + unqualifiedQty > inspectLimit) {
        scanner.setErrorFeedback(
          `第 ${line.sort} 行合格与不合格数量之和（${qualifiedQty + unqualifiedQty}）不能超过待检数（${inspectLimit}）`,
          { category: 'validation', showOverlay: false },
        );
        return null;
      }
      const lineDefect = draftLine.defectDesc.trim();
      if (unqualifiedQty > 0 && !lineDefect && !iqcDefectDesc.trim()) {
        scanner.setErrorFeedback(
          `第 ${line.sort} 行存在不合格数量，请填写该行不良原因或整单不良说明`,
          { category: 'validation', showOverlay: false },
        );
        return null;
      }

      payloadLines.push({
        lineId: line.id,
        qualifiedQty,
        unqualifiedQty,
        defectDesc: lineDefect || undefined,
      });
    }

    return payloadLines;
  };

  const handleSubmit = () => {
    if (!selectedDoc) return;

    if (mode === 'pur_iqc') {
      const activeDoc = selectedDoc;
      const payloadLines = validateIqcLines(activeDoc);
      if (!payloadLines) return;

      void submitState.submit(async (key) => {
        const res = await pdaApi.submitIqcInspection(
          activeDoc.id,
          {
            expectedVersion: activeDoc.version,
            conclusion: iqcConclusion,
            defectDesc: iqcDefectDesc.trim() || undefined,
            remark: iqcRemark.trim() || undefined,
            lines: payloadLines,
          },
          key,
        );
        draft.clearDraft();
        setIqcLineInputs({});
        setIqcDefectDesc('');
        setIqcRemark('');
        setSelectedDoc(null);
        setScannedEntries([]);
        await loadTodos(sourceDocType);
        scanner.focusInput();
        return res;
      }, `来料检验提交 (${activeDoc.docNo})`);
      return;
    }

    if (scannedEntries.length === 0) {
      scanner.setErrorFeedback('请先扫描条码或填写数量', {
        category: 'validation',
        showOverlay: false,
      });
      return;
    }
    for (const line of selectedDoc.lines) {
      const rem = serverRemainingQty(line);
      if (rem === null) continue;
      const qty = scannedEntries
        .filter((entry) => entry.sourceLineId === line.id)
        .reduce((sum, entry) => sum + Number(entry.qty || 0), 0);
      if (qty > rem + 1e-9) {
        scanner.setErrorFeedback(`${line.materialCode ?? ''} 超出未收 ${rem}`, {
          category: 'validation',
          showOverlay: false,
        });
        return;
      }
    }

    const activeDoc = selectedDoc;
    const modeLabel = MODE_OPTIONS.find((m) => m.mode === mode)?.label ?? '采购作业';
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
      const docNo = extractSubmitDocNo(res);
      if (res.relatedDocType === 'pur_iqc' && res.relatedDocNo) {
        setResultLink({
          label: '去检验',
          to: `/qc/iqc?docNo=${encodeURIComponent(res.relatedDocNo)}`,
        });
      } else {
        setResultLink(null);
      }
      const generated = res.generatedBarcodes ?? [];
      if (generated.length > 0) {
        setGeneratedUnitResult({
          docNo: docNo ?? activeDoc.docNo,
          barcodes: generated,
        });
      }
      setScannedEntries([]);
      draft.clearDraft();
      await refreshActiveSelection(activeDoc, sourceDocType);
      scanner.focusInput();
      return res;
    }, `${modeLabel} (${activeDoc.docNo})`);
  };

  const handleOfflineEnqueue = () => {
    if (!selectedDoc) return;

    if (mode === 'pur_iqc') {
      const activeDoc = selectedDoc;
      const payloadLines = validateIqcLines(activeDoc);
      if (!payloadLines) return;

      enqueueOffline({
        actionLabel: `来料检验提交 (${activeDoc.docNo})`,
        summary: `${activeDoc.docNo} · ${payloadLines.length} 行 (${iqcConclusion})`,
        method: 'POST',
        endpoint: `/pda/documents/pur_iqc/${encodeURIComponent(activeDoc.id)}/inspect`,
        body: {
          expectedVersion: activeDoc.version,
          conclusion: iqcConclusion,
          defectDesc: iqcDefectDesc.trim() || undefined,
          remark: iqcRemark.trim() || undefined,
          lines: payloadLines,
        },
        lineMeta: payloadLines.map((pl) => {
          const docLine = activeDoc.lines.find((l) => l.id === pl.lineId);
          return {
            materialId: docLine?.materialId,
            materialCode: docLine?.materialCode ?? undefined,
            materialName: docLine?.materialName ?? undefined,
            lotNo: docLine?.lotNo ?? undefined,
            qty: pl.qualifiedQty + pl.unqualifiedQty,
          };
        }),
      });
      setIqcLineInputs({});
      setIqcDefectDesc('');
      setIqcRemark('');
    } else {
      if (scannedEntries.length === 0) {
        scanner.setErrorFeedback(
          '请先扫描条码/容器，或点击明细行「无码手填」录入收货数量',
          { category: 'validation', showOverlay: false },
        );
        return;
      }

      const activeDoc = selectedDoc;
      const modeLabel = MODE_OPTIONS.find((m) => m.mode === mode)?.label ?? '采购作业';
      const { lines, barcodes } = buildSubmitPayloadFromEntries(scannedEntries, {
        warehouseId,
        locationId,
        sourcePage: activeDoc.docType || sourceDocType,
        sourceId: activeDoc.id,
        allowAutoGenerateUnit: true,
      });

      enqueueOffline({
        actionLabel: `${modeLabel} (${activeDoc.docNo})`,
        summary: `${activeDoc.docNo} · ${scannedEntries.length} 条明细`,
        method: 'POST',
        endpoint: `/pda/documents/${encodeURIComponent(mode)}/submit`,
        body: {
          sourceDocNo: activeDoc.docNo,
          partnerId: activeDoc.partnerId,
          warehouseId: warehouseId ?? activeDoc.warehouseId,
          submitAndExecute: true,
          lines,
          barcodes,
        },
        lineMeta: buildOfflineLineMetaFromEntries(lines, scannedEntries),
      });
      setScannedEntries([]);
      setManualLine(null);
    }

    setSelectedDoc(null);
    draft.clearDraft();
    scanner.setSuccessFeedback('已加入待确认，恢复网络后逐笔确认');
    scanner.focusInput();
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
      scanner.setErrorFeedback(err instanceof Error ? err.message : '批量补打请求失败', {
        category: 'submit',
        showOverlay: false,
      });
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
  const iqcMeta = selectedDoc && mode === 'pur_iqc' ? extractIqcHeaderMeta(selectedDoc) : null;

  const handleIqcLineChange = (
    lineId: string,
    patch: Partial<IqcLineInputState>,
    recomputeConclusion: boolean,
  ) => {
    setIqcLineInputs((prev) => {
      const existing = prev[lineId] ?? { qualifiedQty: '0', unqualifiedQty: '0', defectDesc: '' };
      const next = {
        ...prev,
        [lineId]: { ...existing, ...patch },
      };
      if (recomputeConclusion && selectedDoc) {
        setIqcConclusion(deriveIqcConclusion(selectedDoc.lines, next));
      }
      return next;
    });
  };

  const visibleModes = (lockedModes
    ? MODE_OPTIONS.filter((item) => lockedModes.includes(item.mode))
    : MODE_OPTIONS
  ).map((item) => ({
    ...item,
    label: lockedModes ? (LOCKED_PURCHASE_LABELS[item.mode] ?? item.label) : item.label,
  }));

  return (
    <PdaShell title={title} pageKey={pageKey}>
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      {visibleModes.length > 1 ? (
      <div className={`grid gap-1.5 rounded-xl bg-white p-1.5 shadow-xs ${visibleModes.length === 2 ? 'grid-cols-2' : 'grid-cols-4'}`}>
        {visibleModes.map((item) => (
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
      ) : null}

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

      {lockedModes && selectedDoc ? (
        <OrderChipBar
          docNos={[selectedDoc.docNo]}
          onRemove={() => {
            setSelectedDoc(null);
            setScannedEntries([]);
            scanner.focusInput();
          }}
        />
      ) : null}

      {!lockedModes && activeModeMeta.todoDocTypes.length > 1 ? (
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
                scanner.focusInput();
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
          <div className="py-3 text-center text-xs text-slate-400">
            {listError ?? '暂无待处理单据'}
          </div>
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
                <DocCard
                  key={line.id}
                  className="mx-0 mb-2"
                  title={`${line.materialCode || `#${line.materialId}`} ${line.materialName || ''}`.trim()}
                  itemNo={`项次 ${line.sort}`}
                  meta={
                    <span>
                      {formatControlTypeLabel(line.controlType)}
                      {line.lotNo ? ` 批号 ${line.lotNo}` : ''}
                    </span>
                  }
                  stats={[
                    { label: '订单', value: String(line.qty) },
                    {
                      label: '已收',
                      value: String(
                        serverRemainingQty(line) === null
                          ? (line.receivedQty ?? line.executedQty)
                          : Math.max(0, line.qty - (serverRemainingQty(line) ?? 0)),
                      ),
                    },
                    { label: '未收', value: formatServerRemaining(line), tone: 'highlight' },
                  ]}
                >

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
                </DocCard>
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
                    onClick={() => {
                      setManualLine(null);
                      scanner.focusInput();
                    }}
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
                      onBlur={scanner.focusInputIfNotEditing}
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
            <div className="space-y-3">
              <div
                data-testid="iqc-aql-info-card"
                className="space-y-2 rounded-xl border border-blue-200 bg-blue-50/70 p-3 text-xs shadow-xs"
              >
                <div className="flex items-center justify-between">
                  <span className="font-bold text-blue-950">AQL 抽样检验方案</span>
                  <span className="rounded bg-white px-2 py-0.5 font-mono text-[11px] font-bold text-blue-800">
                    {iqcMeta?.inspectPlanCode || '标准检验'}
                  </span>
                </div>
                <div className="grid grid-cols-2 gap-2 text-[11px] text-slate-700">
                  <div className="rounded-lg bg-white/80 px-2.5 py-1.5">
                    抽样模式：
                    <span className="font-bold text-slate-900">
                      {iqcMeta?.samplingMode
                        ? (SAMPLING_MODE_LABELS[iqcMeta.samplingMode] ?? iqcMeta.samplingMode)
                        : '-'}
                    </span>
                  </div>
                  <div className="rounded-lg bg-white/80 px-2.5 py-1.5">
                    应抽样数：
                    <span className="font-mono font-bold text-blue-800">
                      {iqcMeta?.sampleQty ?? '-'}
                    </span>
                  </div>
                  <div className="rounded-lg bg-white/80 px-2.5 py-1.5">
                    样本字码 / Ac-Re：
                    <span className="font-mono font-bold text-slate-900">
                      {iqcMeta?.aqlCodeLetter ?? '-'} · {iqcMeta?.aqlAc ?? '-'} /{' '}
                      {iqcMeta?.aqlRe ?? '-'}
                    </span>
                  </div>
                  <div className="rounded-lg bg-white/80 px-2.5 py-1.5">
                    严格度：
                    <span className="font-bold text-slate-900">
                      {iqcMeta?.aqlSeverity
                        ? (AQL_SEVERITY_LABELS[iqcMeta.aqlSeverity] ?? iqcMeta.aqlSeverity)
                        : '-'}
                    </span>
                  </div>
                </div>
              </div>

              <div
                data-testid="iqc-lines-panel"
                className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs"
              >
                <div className="font-bold text-slate-800">
                  分项检验明细录入（共 {selectedDoc.lines.length} 行）
                </div>
                <div className="space-y-2.5">
                  {selectedDoc.lines.map((line) => {
                    const lineDraft = iqcLineInputs[line.id] ?? {
                      qualifiedQty: String(line.inspectQty ?? line.qty ?? 0),
                      unqualifiedQty: '0',
                      defectDesc: '',
                    };
                    const inspectLimit = line.inspectQty ?? line.qty ?? 0;
                    const qNum = Number(lineDraft.qualifiedQty || 0);
                    const uqNum = Number(lineDraft.unqualifiedQty || 0);
                    const totalInput = (Number.isFinite(qNum) ? qNum : 0) + (Number.isFinite(uqNum) ? uqNum : 0);
                    const exceedsLimit = totalInput > inspectLimit;
                    const needsDefectReason = uqNum > 0;

                    return (
                      <div
                        key={line.id}
                        data-testid={`iqc-line-card-${line.sort}`}
                        className="space-y-2 rounded-lg border border-slate-200 bg-slate-50 p-2.5"
                      >
                        <div className="flex items-center justify-between gap-2">
                          <div className="min-w-0 flex-1 font-bold text-slate-900">
                            #{line.sort} {line.materialCode || `#${line.materialId}`} ·{' '}
                            {line.materialName || '物料'}
                          </div>
                          <span className="shrink-0 font-mono text-[11px] font-bold text-blue-700">
                            待检 {inspectLimit}
                          </span>
                        </div>

                        <div className="grid grid-cols-2 gap-2">
                          <div>
                            <label
                              htmlFor={`iqc-qualified-${line.id}`}
                              className="mb-1 block text-[11px] font-semibold text-slate-600"
                            >
                              行 {line.sort} 合格数
                            </label>
                            <input
                              id={`iqc-qualified-${line.id}`}
                              aria-label={`行 ${line.sort} 合格数`}
                              type="number"
                              min={0}
                              step="any"
                              value={lineDraft.qualifiedQty}
                              onChange={(e) =>
                                handleIqcLineChange(line.id, { qualifiedQty: e.target.value }, true)
                              }
                              onBlur={scanner.focusInputIfNotEditing}
                              className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 font-mono text-sm"
                            />
                          </div>
                          <div>
                            <label
                              htmlFor={`iqc-unqualified-${line.id}`}
                              className="mb-1 block text-[11px] font-semibold text-slate-600"
                            >
                              行 {line.sort} 不合格数
                            </label>
                            <input
                              id={`iqc-unqualified-${line.id}`}
                              aria-label={`行 ${line.sort} 不合格数`}
                              type="number"
                              min={0}
                              step="any"
                              value={lineDraft.unqualifiedQty}
                              onChange={(e) =>
                                handleIqcLineChange(
                                  line.id,
                                  { unqualifiedQty: e.target.value },
                                  true,
                                )
                              }
                              onBlur={scanner.focusInputIfNotEditing}
                              className={`h-10 w-full rounded-lg border bg-white px-2.5 font-mono text-sm ${
                                needsDefectReason ? 'border-amber-500' : 'border-slate-300'
                              }`}
                            />
                          </div>
                        </div>

                        {exceedsLimit ? (
                          <div className="rounded bg-red-50 px-2 py-1 text-[11px] font-semibold text-red-700">
                            合格数 + 不合格数（{totalInput}）超过待检数（{inspectLimit}）
                          </div>
                        ) : null}

                        <div>
                          <label
                            htmlFor={`iqc-defect-${line.id}`}
                            className={`mb-1 block text-[11px] font-semibold ${
                              needsDefectReason ? 'text-red-700' : 'text-slate-600'
                            }`}
                          >
                            行 {line.sort} 不良原因
                            {needsDefectReason ? '（不合格 > 0 必填）' : '（可选）'}
                          </label>
                          <input
                            id={`iqc-defect-${line.id}`}
                            aria-label={`行 ${line.sort} 不良原因`}
                            type="text"
                            value={lineDraft.defectDesc}
                            onChange={(e) =>
                              handleIqcLineChange(line.id, { defectDesc: e.target.value }, false)
                            }
                            placeholder={
                              needsDefectReason
                                ? '请填写该行不良原因（必填）'
                                : '无不良可留空'
                            }
                            className={`h-10 w-full rounded-lg border bg-white px-2.5 text-xs ${
                              needsDefectReason && !lineDraft.defectDesc.trim()
                                ? 'border-red-400 ring-1 ring-red-300'
                                : 'border-slate-300'
                            }`}
                          />
                        </div>
                      </div>
                    );
                  })}
                </div>
              </div>

              <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
                <div className="font-bold text-slate-800">整单检验结论（可按各行自动联动或手工调整）</div>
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
                <div>
                  <label htmlFor="iqc-header-defect" className="mb-1 block font-semibold text-slate-600">
                    整单不良说明（可选）
                  </label>
                  <input
                    id="iqc-header-defect"
                    aria-label="整单不良说明"
                    type="text"
                    value={iqcDefectDesc}
                    onChange={(e) => setIqcDefectDesc(e.target.value)}
                    placeholder="汇总不良现象或处置说明"
                    className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
                  />
                </div>
                <div>
                  <label htmlFor="iqc-header-remark" className="mb-1 block font-semibold text-slate-600">
                    检验备注（可选）
                  </label>
                  <input
                    id="iqc-header-remark"
                    aria-label="检验备注"
                    type="text"
                    value={iqcRemark}
                    onChange={(e) => setIqcRemark(e.target.value)}
                    placeholder="IQC 现场检验备注"
                    className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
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
                onFocusScan={scanner.focusInput}
                onBlurQtyInput={scanner.focusInputIfNotEditing}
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
        label={
          mode === 'pur_iqc'
            ? '提交来料检验结果'
            : lockedModes
              ? `提交 (${scannedEntries.length})`
              : '一次性提交作业'
        }
        links={resultLink ? [resultLink] : undefined}
        onContinue={() => {
          setResultLink(null);
          submitState.confirmReset();
        }}
        status={submitState.status}
        isLocked={submitState.isLocked}
        error={submitState.error}
        queryMessage={submitState.queryMessage}
        notFoundConfirmed={submitState.notFoundConfirmed}
        confirmedFromQuery={submitState.confirmedFromQuery}
        disabled={!selectedDoc}
        onSubmit={handleSubmit}
        onOfflineEnqueue={handleOfflineEnqueue}
        onQueryResult={() => void submitState.queryResult()}
        onConfirmReset={submitState.confirmReset}
        docNo={submitState.docNo}
        successText={`${activeModeMeta.label}提交成功`}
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
      <BottomSheet
        open={Boolean(lotPrompt)}
        title="批号"
        testId="receive-lot-sheet"
        onClose={() => {
          setLotPrompt(null);
          scanner.focusInput();
        }}
        footer={
          <div className="flex gap-2.5">
            <Btn
              onClick={() => {
                setLotPrompt(null);
                scanner.focusInput();
              }}
            >
              关闭
            </Btn>
            <Btn tone="primary" onClick={confirmLotPrompt}>
              确定
            </Btn>
          </div>
        }
      >
        <div className="px-3.5 pb-4">
          <div className="mb-2 text-sm font-semibold">
            {lotPrompt?.materialCode} {lotPrompt?.materialName}
          </div>
          <input
            value={lotInput}
            aria-label="批号"
            placeholder="扫描或输入批号"
            autoFocus
            onChange={(event) => setLotInput(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') {
                event.preventDefault();
                confirmLotPrompt();
              }
            }}
            className="h-11 w-full rounded-lg bg-pda-card px-3 text-sm outline-none"
          />
        </div>
      </BottomSheet>
    </PdaShell>
  );
}
