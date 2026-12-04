import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  CheckCircle2,
  ClipboardList,
  Play,
  RefreshCw,
  WifiOff,
  Wrench,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { PdaDraftBanner } from '@/components/PdaDraftBanner';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaHttpClient } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { extractSubmitDocNo, usePdaSubmit } from '@/core/pdaSubmitGuard';
import { usePdaDraft } from '@/core/usePdaDraft';
import type { PdaCommandResponseDto } from '@/core/pdaTypes';

export interface PdaMesDefectOptionDto {
  id: string;
  code: string;
  name: string;
  level: string;
}

export interface PdaMesOperationTaskDto {
  woOperationId: string;
  stepSeq: number;
  operationCode: string;
  operationName: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  needReport: boolean;
  needQc: boolean;
  qcCheckpointType: string;
  predecessorStepSeq?: number | null;
  planQty: number;
  inQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  remainingQty: number;
  status: string;
  activeDispatchId?: string | null;
  activeDispatchNo?: string | null;
  assigneeUserId?: string | null;
  assigneeUserName?: string | null;
}

export interface PdaMesWorkOrderSummaryDto {
  id: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomName: string;
  planQty: number;
  completedQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  status: string;
  workCenterId?: string | null;
  workCenterName?: string | null;
}

export interface PdaMesMatchedBarcodeDto {
  code: string;
  kind: string;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  lotNo?: string | null;
  qty: number;
}

export interface PdaMesScanWorkOrderDto {
  matchedBy: string;
  scannedCode: string;
  workOrder: PdaMesWorkOrderSummaryDto;
  selectedOperationId?: string | null;
  selectedDispatchId?: string | null;
  operations: PdaMesOperationTaskDto[];
  matchedBarcode?: PdaMesMatchedBarcodeDto | null;
}

export interface PdaMesReportDto {
  id: string;
  reportNo: string;
  workOrderId: string;
  woNo: string;
  woOperationId: string;
  stepSeq: number;
  operationName: string;
  actionType: string;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  workMinutes: number;
  barcodeCode?: string | null;
  defectReason?: string | null;
  occurredAt: string;
}

export interface PdaMesExceptionResultDto {
  id: string;
  title: string;
  status: string;
}

const pdaMesApi = {
  scanWorkOrder(code: string): Promise<PdaMesScanWorkOrderDto> {
    return pdaHttpClient.get<PdaMesScanWorkOrderDto>('/pda/mes/work-orders/scan', {
      params: { code: code.trim() },
    });
  },

  getDefects(): Promise<PdaMesDefectOptionDto[]> {
    return pdaHttpClient.get<PdaMesDefectOptionDto[]>('/pda/mes/defects');
  },

  start(
    payload: {
      workOrderId: string;
      woOperationId: string;
      dispatchId?: string | null;
      workCenterId?: string | null;
      startQty?: number;
      remark?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaMesReportDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaMesReportDto>>(
      '/pda/mes/start',
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },

  complete(
    payload: {
      workOrderId: string;
      woOperationId: string;
      dispatchId?: string | null;
      workCenterId?: string | null;
      goodQty: number;
      ngQty: number;
      scrapQty: number;
      workMinutes: number;
      barcodeCode?: string;
      defectReason?: string;
      remark?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaMesReportDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaMesReportDto>>(
      '/pda/mes/complete',
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },

  reportException(
    payload: {
      workOrderId?: string;
      woOperationId?: string;
      workCenterId?: string | null;
      exceptionType: string;
      title: string;
      content?: string;
    },
    idempotencyKey: string,
  ): Promise<PdaCommandResponseDto<PdaMesExceptionResultDto>> {
    return pdaHttpClient.post<PdaCommandResponseDto<PdaMesExceptionResultDto>>(
      '/pda/mes/exception',
      payload,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  },
};

const OP_STATUS_LABELS: Record<string, string> = {
  Pending: '待派工',
  Dispatched: '已派工',
  InProgress: '加工中',
  Paused: '已暂停',
  Completed: '已完工',
};

const WO_STATUS_LABELS: Record<string, string> = {
  Draft: '草稿',
  Released: '已下达',
  InProgress: '生产中',
  Paused: '已暂停',
  Completed: '已完工',
  Closed: '已关闭',
  Cancelled: '已取消',
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

function isBrowserOffline(): boolean {
  return typeof navigator !== 'undefined' && navigator.onLine === false;
}

interface MesWorkstationDraftState {
  scanResult: PdaMesScanWorkOrderDto | null;
  selectedOpId: string;
  goodQtyInput: string;
  ngQtyInput: string;
  scrapQtyInput: string;
  workMinutesInput: string;
  defectReason: string;
  barcodeCode: string;
  remark: string;
}

export default function MesWorkstationPage() {
  const navigate = useNavigate();
  const storeOnline = useOnlineStatus();
  const isOnline = storeOnline && !isBrowserOffline();
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const canCreateReport = usePdaAuthStore((s) => s.can('mes:report:create'));

  const draft = usePdaDraft<MesWorkstationDraftState>({
    pagePath: '/work/mes',
    isEmpty: (d) =>
      !d.scanResult &&
      !d.selectedOpId &&
      !d.defectReason &&
      !d.barcodeCode &&
      !d.remark,
  });

  const [scanResult, setScanResult] = useState<PdaMesScanWorkOrderDto | null>(
    () => draft.initialDraft?.scanResult ?? null,
  );
  const [selectedOpId, setSelectedOpId] = useState<string>(
    () => draft.initialDraft?.selectedOpId ?? '',
  );
  const [defects, setDefects] = useState<PdaMesDefectOptionDto[]>([]);

  const [goodQtyInput, setGoodQtyInput] = useState(
    () => draft.initialDraft?.goodQtyInput ?? '1',
  );
  const [ngQtyInput, setNgQtyInput] = useState(
    () => draft.initialDraft?.ngQtyInput ?? '0',
  );
  const [scrapQtyInput, setScrapQtyInput] = useState(
    () => draft.initialDraft?.scrapQtyInput ?? '0',
  );
  const [workMinutesInput, setWorkMinutesInput] = useState(
    () => draft.initialDraft?.workMinutesInput ?? '15',
  );
  const [defectReason, setDefectReason] = useState(
    () => draft.initialDraft?.defectReason ?? '',
  );
  const [barcodeCode, setBarcodeCode] = useState(
    () => draft.initialDraft?.barcodeCode ?? '',
  );
  const [remark, setRemark] = useState(() => draft.initialDraft?.remark ?? '');

  const [exceptionOpen, setExceptionOpen] = useState(false);
  const [exceptionType, setExceptionType] = useState('process');
  const [exceptionTitle, setExceptionTitle] = useState('');
  const [exceptionContent, setExceptionContent] = useState('');
  const [lastReportMessage, setLastReportMessage] = useState<string | null>(null);

  const submitState = usePdaSubmit<unknown>({
    actionLabel: '工位作业提交',
  });

  const saveDraft = draft.saveDraft;
  useEffect(() => {
    saveDraft({
      scanResult,
      selectedOpId,
      goodQtyInput,
      ngQtyInput,
      scrapQtyInput,
      workMinutesInput,
      defectReason,
      barcodeCode,
      remark,
    });
  }, [
    barcodeCode,
    defectReason,
    saveDraft,
    goodQtyInput,
    ngQtyInput,
    remark,
    scanResult,
    scrapQtyInput,
    selectedOpId,
    workMinutesInput,
  ]);

  useEffect(() => {
    if (!enableMes) return;
    let cancelled = false;
    pdaMesApi
      .getDefects()
      .then((list) => {
        if (!cancelled) {
          setDefects(Array.isArray(list) ? list : []);
        }
      })
      .catch(() => {
        if (!cancelled) {
          setDefects([]);
        }
      });
    return () => {
      cancelled = true;
    };
  }, [enableMes]);

  const selectedOp = useMemo<PdaMesOperationTaskDto | null>(() => {
    if (!scanResult || scanResult.operations.length === 0) return null;
    if (selectedOpId) {
      const matched = scanResult.operations.find((o) => o.woOperationId === selectedOpId);
      if (matched) return matched;
    }
    if (scanResult.selectedOperationId) {
      const preferred = scanResult.operations.find(
        (o) => o.woOperationId === scanResult.selectedOperationId,
      );
      if (preferred) return preferred;
    }
    return scanResult.operations[0];
  }, [scanResult, selectedOpId]);

  const applyScanResult = useCallback((res: PdaMesScanWorkOrderDto) => {
    setScanResult(res);
    const nextOpId =
      res.selectedOperationId ??
      res.operations.find((o) => o.status !== 'Completed')?.woOperationId ??
      res.operations[0]?.woOperationId ??
      '';
    setSelectedOpId(nextOpId);
    const targetOp = res.operations.find((o) => o.woOperationId === nextOpId) ?? res.operations[0];
    if (targetOp && targetOp.remainingQty > 0) {
      setGoodQtyInput(formatQty(targetOp.remainingQty));
    }
    if (res.matchedBarcode?.code) {
      setBarcodeCode(res.matchedBarcode.code);
    }
  }, []);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    enabled: enableMes,
    refocusKey: `${scanResult?.workOrder.id ?? 'none'}:${selectedOp?.woOperationId ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleClearDraft = () => {
    draft.clearDraft();
    setScanResult(null);
    setSelectedOpId('');
    setGoodQtyInput('1');
    setNgQtyInput('0');
    setScrapQtyInput('0');
    setWorkMinutesInput('15');
    setDefectReason('');
    setBarcodeCode('');
    setRemark('');
    setLastReportMessage(null);
    scanner.focusInput();
  };

  useEffect(() => {
    scanHandlerRef.current = async (value: string) => {
      if (isBrowserOffline() || !isOnline) {
        scanner.setErrorFeedback('当前处于离线状态，无法联网校验工单或条码', {
          errorCode: 'offline',
          rawValue: value,
          showOverlay: true,
        });
        return;
      }

      try {
        const res = await pdaMesApi.scanWorkOrder(value);
        applyScanResult(res);
        scanner.setSuccessFeedback(
          `已定位工单 ${res.workOrder.woNo}（${res.workOrder.materialName}）`,
          res.matchedBarcode
            ? `已带入条码 ${res.matchedBarcode.code}`
            : `当前工序：${res.operations.find((o) => o.woOperationId === (res.selectedOperationId ?? ''))?.operationName ?? res.operations[0]?.operationName ?? '-'}`,
        );
      } catch (err) {
        const msg = err instanceof Error ? err.message : '未找到匹配的工单、派工单或条码';
        scanner.setErrorFeedback(msg, {
          errorCode: 'scan_not_found',
          guidance: '请确认所扫工单号（WO-...）、派工单号（DP-...）或条码是否有效且工单已下达。',
          rawValue: value,
          showOverlay: true,
        });
      }
    };
  });

  const refreshCurrentWorkOrder = async () => {
    if (!scanResult?.workOrder.woNo || isBrowserOffline()) return;
    try {
      const updated = await pdaMesApi.scanWorkOrder(scanResult.workOrder.woNo);
      setScanResult(updated);
      if (selectedOpId) {
        const nextOp = updated.operations.find((o) => o.woOperationId === selectedOpId);
        if (nextOp && nextOp.remainingQty > 0) {
          setGoodQtyInput(formatQty(nextOp.remainingQty));
        }
      }
    } catch {
      // Ignore silent refresh errors after action
    }
  };

  const handleStart = async () => {
    if (!isOnline || isBrowserOffline()) {
      scanner.setErrorFeedback('当前处于离线状态，禁止提交开工', {
        errorCode: 'offline',
        showOverlay: true,
      });
      return;
    }
    if (!scanResult || !selectedOp) {
      scanner.setErrorFeedback('请先扫描工单或派工单', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) =>
        pdaMesApi.start(
          {
            workOrderId: scanResult.workOrder.id,
            woOperationId: selectedOp.woOperationId,
            dispatchId: selectedOp.activeDispatchId ?? scanResult.selectedDispatchId ?? undefined,
            workCenterId: selectedOp.workCenterId ?? scanResult.workOrder.workCenterId ?? undefined,
          },
          key,
        ),
      `开工-${scanResult.workOrder.woNo}-${selectedOp.stepSeq}`,
    );

    if (outcome.ok) {
      const cmdRes = outcome.data as PdaCommandResponseDto<PdaMesReportDto> | undefined;
      const reportNo = extractSubmitDocNo(cmdRes) ?? cmdRes?.data?.reportNo ?? '';
      setLastReportMessage(`开工成功（流水号：${reportNo}）`);
      scanner.setSuccessFeedback(
        `工序 [${selectedOp.stepSeq} ${selectedOp.operationName}] 开工成功`,
        reportNo ? `报工流水 ${reportNo}` : undefined,
      );
      await refreshCurrentWorkOrder();
      scanner.focusInput();
    } else if (!outcome.pendingConfirm && outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        errorCode: 'gate_rejected',
        guidance: '请核对工单状态及前道工序是否已有完工良品。',
        showOverlay: true,
      });
    }
  };

  const handleComplete = async () => {
    if (!isOnline || isBrowserOffline()) {
      scanner.setErrorFeedback('当前处于离线状态，禁止提交报工', {
        errorCode: 'offline',
        showOverlay: true,
      });
      return;
    }
    if (!scanResult || !selectedOp) {
      scanner.setErrorFeedback('请先扫描工单或派工单', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    const goodQty = Number(goodQtyInput) || 0;
    const ngQty = Number(ngQtyInput) || 0;
    const scrapQty = Number(scrapQtyInput) || 0;
    const workMinutes = Number(workMinutesInput) || 0;

    if (goodQty < 0 || ngQty < 0 || scrapQty < 0 || workMinutes < 0) {
      scanner.setErrorFeedback('良品、不良、报废数量与工时均不能为负数', {
        category: 'validation',
        errorCode: 'invalid_qty',
        showOverlay: true,
      });
      return;
    }

    if (goodQty + ngQty + scrapQty <= 0) {
      scanner.setErrorFeedback('良品、不良与报废数量之和必须大于 0', {
        category: 'validation',
        errorCode: 'invalid_qty',
        showOverlay: true,
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) =>
        pdaMesApi.complete(
          {
            workOrderId: scanResult.workOrder.id,
            woOperationId: selectedOp.woOperationId,
            dispatchId: selectedOp.activeDispatchId ?? scanResult.selectedDispatchId ?? undefined,
            workCenterId: selectedOp.workCenterId ?? scanResult.workOrder.workCenterId ?? undefined,
            goodQty,
            ngQty,
            scrapQty,
            workMinutes,
            barcodeCode: barcodeCode.trim() || undefined,
            defectReason: defectReason.trim() || undefined,
            remark: remark.trim() || undefined,
          },
          key,
        ),
      `报工-${scanResult.workOrder.woNo}-${selectedOp.stepSeq}`,
    );

    if (outcome.ok) {
      const cmdRes = outcome.data as PdaCommandResponseDto<PdaMesReportDto> | undefined;
      const reportNo = extractSubmitDocNo(cmdRes) ?? cmdRes?.data?.reportNo ?? '';
      setLastReportMessage(
        `报工成功：良品 ${formatQty(goodQty)} / 不良 ${formatQty(ngQty)} / 报废 ${formatQty(scrapQty)}（${reportNo}）`,
      );
      scanner.setSuccessFeedback(
        `工序 [${selectedOp.stepSeq} ${selectedOp.operationName}] 完工报工成功`,
        `良品 ${formatQty(goodQty)} · 不良 ${formatQty(ngQty)} · 报废 ${formatQty(scrapQty)}`,
      );
      setNgQtyInput('0');
      setScrapQtyInput('0');
      setDefectReason('');
      setRemark('');
      draft.clearDraft();
      await refreshCurrentWorkOrder();
      scanner.focusInput();
    } else if (!outcome.pendingConfirm && outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        errorCode: 'over_report',
        guidance: '请核对报工数量是否超出工序计划量或前道完工良品数。',
        showOverlay: true,
      });
    }
  };

  const handleSubmitException = async () => {
    if (!isOnline || isBrowserOffline()) {
      scanner.setErrorFeedback('当前处于离线状态，禁止提报异常', {
        errorCode: 'offline',
        showOverlay: true,
      });
      return;
    }
    const title = exceptionTitle.trim();
    if (!title) {
      scanner.setErrorFeedback('请输入异常标题', {
        category: 'validation',
        showOverlay: true,
      });
      return;
    }

    const outcome = await submitState.submit(
      (key) =>
        pdaMesApi.reportException(
          {
            workOrderId: scanResult?.workOrder.id,
            woOperationId: selectedOp?.woOperationId,
            workCenterId: selectedOp?.workCenterId ?? scanResult?.workOrder.workCenterId ?? undefined,
            exceptionType,
            title,
            content: exceptionContent.trim() || undefined,
          },
          key,
        ),
      `异常提报-${title}`,
    );

    if (outcome.ok) {
      setLastReportMessage(`异常任务已提报至任务中心：${title}`);
      scanner.setSuccessFeedback('生产异常提报成功', title);
      setExceptionTitle('');
      setExceptionContent('');
      setExceptionOpen(false);
      scanner.focusInput();
    } else if (!outcome.pendingConfirm && outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        showOverlay: true,
      });
    }
  };

  const disabledSubmit = !isOnline || submitState.isLocked || !canCreateReport;

  if (!enableMes) {
    return (
      <PdaShell title="MES 工位作业">
        <div
          role="alert"
          data-testid="mes-disabled-notice"
          className="space-y-3 rounded-xl border border-amber-300 bg-amber-50 p-5 text-center shadow-xs"
        >
          <Wrench className="mx-auto h-8 w-8 text-amber-600" />
          <div className="text-sm font-bold text-amber-900">
            当前租户未开启 MES 生产制造功能
          </div>
          <p className="text-xs text-amber-800">
            如需使用工位扫码、开工与完工报工，请联系管理员在租户配置中开启 MES 模块。
          </p>
          <button
            type="button"
            data-testid="mes-disabled-back-home"
            onClick={() => navigate('/')}
            className="inline-flex min-h-10 items-center justify-center rounded-lg bg-slate-900 px-4 text-xs font-bold text-white active:bg-slate-800"
          >
            返回首页
          </button>
        </div>
      </PdaShell>
    );
  }

  return (
    <PdaShell title="MES 工位作业">
      <PdaDraftBanner
        visible={draft.restoredNotice}
        onClear={handleClearDraft}
        onDismiss={draft.dismissNotice}
      />

      {!isOnline ? (
        <div
          role="alert"
          data-testid="mes-offline-warning"
          className="flex items-center gap-2 rounded-xl border border-red-300 bg-red-50 p-3 text-xs font-bold text-red-800"
        >
          <WifiOff className="h-4 w-4 shrink-0 text-red-600" />
          <span>当前网络离线，禁止提交开工、报工或异常任务</span>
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
        disabled={!isOnline}
        label="工位扫码（自动聚焦 · 支持工单号 / 派工单号 / 工序 / 条码）"
        placeholder="请扫描工单号（WO-...）、派工单号（DP-...）或条码"
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />

      {lastReportMessage ? (
        <div
          role="status"
          data-testid="mes-last-report-banner"
          className="flex items-center gap-2 rounded-xl border border-emerald-300 bg-emerald-50 p-3 text-xs font-semibold text-emerald-900"
        >
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
          <span>{lastReportMessage}</span>
        </div>
      ) : null}

      {scanResult ? (
        <div className="space-y-3">
          {/* 工单摘要 */}
          <section className="rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-start justify-between gap-2">
              <div>
                <div className="text-xs font-semibold text-slate-500">
                  当前工单 · {WO_STATUS_LABELS[scanResult.workOrder.status] ?? scanResult.workOrder.status}
                </div>
                <div className="text-base font-extrabold text-slate-900">
                  {scanResult.workOrder.woNo}
                </div>
                <div className="text-xs text-slate-700">
                  {scanResult.workOrder.materialCode} · {scanResult.workOrder.materialName}
                </div>
              </div>
              <button
                type="button"
                aria-label="刷新工单状态"
                onClick={() => void refreshCurrentWorkOrder()}
                disabled={!isOnline}
                className="inline-flex h-10 items-center gap-1 rounded-lg border border-slate-300 bg-slate-50 px-3 text-xs font-semibold text-slate-700 active:bg-slate-100 disabled:opacity-50"
              >
                <RefreshCw className="h-3.5 w-3.5" />
                刷新
              </button>
            </div>

            <div className="mt-2.5 grid grid-cols-4 gap-2 rounded-lg bg-slate-50 p-2 text-center text-xs">
              <div>
                <div className="text-[11px] text-slate-500">计划</div>
                <div className="font-bold text-slate-900">{formatQty(scanResult.workOrder.planQty)}</div>
              </div>
              <div>
                <div className="text-[11px] text-slate-500">良品</div>
                <div className="font-bold text-emerald-700">{formatQty(scanResult.workOrder.goodQty)}</div>
              </div>
              <div>
                <div className="text-[11px] text-slate-500">不良</div>
                <div className="font-bold text-amber-700">{formatQty(scanResult.workOrder.ngQty)}</div>
              </div>
              <div>
                <div className="text-[11px] text-slate-500">报废</div>
                <div className="font-bold text-red-700">{formatQty(scanResult.workOrder.scrapQty)}</div>
              </div>
            </div>
          </section>

          {/* 工序选择 */}
          <section className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between">
              <span className="inline-flex items-center gap-1.5 text-xs font-bold text-slate-700">
                <ClipboardList className="h-4 w-4 text-blue-600" />
                工单工序列表（点击切换当前作业工序）
              </span>
            </div>

            <div className="space-y-1.5">
              {scanResult.operations.map((op) => {
                const active = selectedOp?.woOperationId === op.woOperationId;
                return (
                  <button
                    key={op.woOperationId}
                    type="button"
                    data-testid={`mes-op-card-${op.stepSeq}`}
                    onClick={() => {
                      setSelectedOpId(op.woOperationId);
                      if (op.remainingQty > 0) {
                        setGoodQtyInput(formatQty(op.remainingQty));
                      }
                      scanner.focusInput();
                    }}
                    className={`w-full rounded-lg border p-2.5 text-left transition ${
                      active
                        ? 'border-blue-600 bg-blue-50/70 ring-1 ring-blue-600'
                        : 'border-slate-200 bg-slate-50 active:bg-slate-100'
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-bold text-slate-900">
                        [{op.stepSeq}] {op.operationName}
                      </span>
                      <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[11px] font-semibold text-slate-700">
                        {OP_STATUS_LABELS[op.status] ?? op.status}
                      </span>
                    </div>
                    <div className="mt-1 flex flex-wrap items-center gap-x-3 gap-y-0.5 text-[11px] text-slate-600">
                      <span>工作中心：{op.workCenterName || '-'}</span>
                      {op.activeDispatchNo ? <span>派工：{op.activeDispatchNo}</span> : null}
                      <span>
                        良 {formatQty(op.goodQty)} / 残余 {formatQty(op.remainingQty)} / 计划 {formatQty(op.planQty)}
                      </span>
                    </div>
                  </button>
                );
              })}
            </div>
          </section>

          {/* 开工与完工报工 */}
          {selectedOp ? (
            <section className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
              <div className="flex items-center justify-between gap-2">
                <div>
                  <div className="text-xs font-bold text-slate-800">
                    当前作业工序：[{selectedOp.stepSeq}] {selectedOp.operationName}
                  </div>
                  <div className="text-[11px] text-slate-500">
                    待报工余量：{formatQty(selectedOp.remainingQty)}
                  </div>
                </div>
                <button
                  type="button"
                  data-testid="mes-start-btn"
                  disabled={disabledSubmit || selectedOp.status === 'Completed'}
                  onClick={() => void handleStart()}
                  className="inline-flex h-10 items-center gap-1.5 rounded-lg bg-indigo-600 px-3.5 text-xs font-bold text-white active:bg-indigo-700 disabled:bg-slate-300 disabled:text-slate-500"
                >
                  <Play className="h-3.5 w-3.5" />
                  一键开工
                </button>
              </div>

              <div className="grid grid-cols-2 gap-2.5">
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-good-qty">
                    良品数量
                  </label>
                  <input
                    id="mes-good-qty"
                    type="number"
                    min="0"
                    step="1"
                    value={goodQtyInput}
                    onChange={(e) => setGoodQtyInput(e.target.value)}
                    onBlur={scanner.focusInputIfNotEditing}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                  />
                </div>
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-ng-qty">
                    不良数量
                  </label>
                  <input
                    id="mes-ng-qty"
                    type="number"
                    min="0"
                    step="1"
                    value={ngQtyInput}
                    onChange={(e) => setNgQtyInput(e.target.value)}
                    onBlur={scanner.focusInputIfNotEditing}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                  />
                </div>
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-scrap-qty">
                    报废数量
                  </label>
                  <input
                    id="mes-scrap-qty"
                    type="number"
                    min="0"
                    step="1"
                    value={scrapQtyInput}
                    onChange={(e) => setScrapQtyInput(e.target.value)}
                    onBlur={scanner.focusInputIfNotEditing}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                  />
                </div>
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-work-minutes">
                    工时（分钟）
                  </label>
                  <input
                    id="mes-work-minutes"
                    type="number"
                    min="0"
                    step="1"
                    value={workMinutesInput}
                    onChange={(e) => setWorkMinutesInput(e.target.value)}
                    onBlur={scanner.focusInputIfNotEditing}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                  />
                </div>
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-barcode-code">
                  关联条码 / 流转码（可选）
                </label>
                <input
                  id="mes-barcode-code"
                  type="text"
                  value={barcodeCode}
                  onChange={(e) => setBarcodeCode(e.target.value)}
                  placeholder="可扫入或输入产品/流转条码"
                  className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                />
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-defect-reason">
                  不良 / 报废原因
                </label>
                {defects.length > 0 ? (
                  <div className="mb-1.5 flex flex-wrap gap-1.5">
                    {defects.slice(0, 8).map((d) => (
                      <button
                        key={d.id}
                        type="button"
                        onClick={() => setDefectReason(`${d.code} ${d.name}`)}
                        className={`min-h-10 rounded-full border px-3 py-1.5 text-xs font-semibold ${
                          defectReason.includes(d.code)
                            ? 'border-amber-600 bg-amber-100 text-amber-900'
                            : 'border-slate-300 bg-slate-100 text-slate-700'
                        }`}
                      >
                        {d.name}
                      </button>
                    ))}
                  </div>
                ) : null}
                <input
                  id="mes-defect-reason"
                  type="text"
                  value={defectReason}
                  onChange={(e) => setDefectReason(e.target.value)}
                  placeholder="如有不良/报废，请填写或点选不良原因"
                  className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                />
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-report-remark">
                  报工备注（可选）
                </label>
                <input
                  id="mes-report-remark"
                  type="text"
                  value={remark}
                  onChange={(e) => setRemark(e.target.value)}
                  placeholder="备注信息"
                  className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                />
              </div>
            </section>
          ) : null}

          <PdaSubmitFooter
            label="提交完工报工"
            status={submitState.status}
            isLocked={submitState.isLocked}
            error={submitState.error}
            queryMessage={submitState.queryMessage}
            notFoundConfirmed={submitState.notFoundConfirmed}
            confirmedFromQuery={submitState.confirmedFromQuery}
            disabled={!selectedOp || !canCreateReport || selectedOp.status === 'Completed'}
            onSubmit={() => void handleComplete()}
            onQueryResult={() => void submitState.queryResult()}
            onConfirmReset={submitState.confirmReset}
            docNo={submitState.docNo}
            successText="工位作业已提交成功"
          />
        </div>
      ) : (
        <div className="rounded-xl border border-dashed border-slate-300 bg-white p-6 text-center text-xs text-slate-500">
          <Wrench className="mx-auto mb-2 h-8 w-8 text-slate-400" />
          请扫描工单号（WO-...）、派工单号（DP-...）或工作中心编码加载工位任务
        </div>
      )}

      {/* 异常提报快速入口 */}
      <section className="rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <button
          type="button"
          data-testid="mes-toggle-exception-btn"
          onClick={() => setExceptionOpen((prev) => !prev)}
          className="flex min-h-10 w-full items-center justify-between rounded-lg px-2 py-2 text-xs font-bold text-amber-800 active:bg-amber-50"
        >
          <span className="inline-flex items-center gap-1.5">
            <AlertTriangle className="h-4 w-4 text-amber-600" />
            现场生产异常快速提报（同步至任务中心）
          </span>
          <span>{exceptionOpen ? '收起' : '展开'}</span>
        </button>

        {exceptionOpen ? (
          <div className="mt-3 space-y-2.5 border-t border-slate-200 pt-3">
            <div>
              <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-ex-type">
                异常分类
              </label>
              <select
                id="mes-ex-type"
                value={exceptionType}
                onChange={(e) => setExceptionType(e.target.value)}
                className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
              >
                <option value="process">工艺异常</option>
                <option value="equipment">设备故障</option>
                <option value="material">缺料/物料异常</option>
                <option value="quality">质量异常</option>
              </select>
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-ex-title">
                异常标题
              </label>
              <input
                id="mes-ex-title"
                type="text"
                value={exceptionTitle}
                onChange={(e) => setExceptionTitle(e.target.value)}
                placeholder="例如：贴片机供料器卡料"
                className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
              />
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-slate-700" htmlFor="mes-ex-content">
                详细说明（可选）
              </label>
              <textarea
                id="mes-ex-content"
                rows={2}
                value={exceptionContent}
                onChange={(e) => setExceptionContent(e.target.value)}
                placeholder="补充异常描述或现场影响"
                className="w-full rounded-lg border border-slate-300 bg-slate-50 p-2.5 text-sm text-slate-900"
              />
            </div>
            <button
              type="button"
              data-testid="mes-submit-exception-btn"
              disabled={disabledSubmit}
              onClick={() => void handleSubmitException()}
              className="flex h-10 w-full items-center justify-center rounded-lg bg-amber-600 px-4 text-sm font-bold text-white active:bg-amber-700 disabled:bg-slate-300 disabled:text-slate-500"
            >
              提交生产异常
            </button>
          </div>
        ) : null}
      </section>
    </PdaShell>
  );
}
