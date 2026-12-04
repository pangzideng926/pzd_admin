import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  Check,
  CheckCircle2,
  PackageCheck,
  QrCode,
  RefreshCw,
  Wrench,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import {
  pdaClosureApi,
  type CompletionReceiptDto,
  type MesWorkOrderListItemDto,
  type StageInspectionDto,
} from '@/core/pdaClosureApi';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { LookupWarehouseDto } from '@/core/pdaTypes';

const FORM_VALIDATION_GUIDANCE = '请补全表单必填项后重新提交。';
const SUBMIT_ERROR_GUIDANCE = '请根据错误原因核对库存余量、FQC 检验单或工单状态后重试。';

function pickDefaultFinishedWarehouse(
  warehouses: LookupWarehouseDto[],
  lineSideWarehouseId?: string | null,
): LookupWarehouseDto | undefined {
  const candidates = warehouses.filter(
    (w) =>
      (w.status === undefined || w.status === 1) &&
      w.type?.toLowerCase() !== 'lineside' &&
      String(w.id) !== String(lineSideWarehouseId ?? ''),
  );
  const normal = candidates.filter((w) => !w.type || w.type.toLowerCase() === 'normal');
  const pool = normal.length > 0 ? normal : candidates;
  return (
    pool.find((w) => w.name.includes('成品') || w.code.toUpperCase().includes('FG')) ?? pool[0]
  );
}

const WO_STATUS_LABELS: Record<string, string> = {
  Released: '已下达',
  InProgress: '生产中',
  Paused: '已暂停',
  Completed: '已完工',
};

function formatQty(val?: number | null): string {
  if (typeof val !== 'number' || !Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export default function MesCompletionWorkPage() {
  const navigate = useNavigate();
  const isOnline = useOnlineStatus();
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const canSubmit = usePdaAuthStore(
    (s) => s.can('mes:completion:create') || s.can('mes:completion:audit'),
  );

  const [workOrders, setWorkOrders] = useState<MesWorkOrderListItemDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [selectedWo, setSelectedWo] = useState<MesWorkOrderListItemDto | null>(null);

  const [fqcList, setFqcList] = useState<StageInspectionDto[]>([]);
  const [selectedFqcId, setSelectedFqcId] = useState<string>('');

  const [warehouseId, setWarehouseId] = useState<string | undefined>(undefined);
  const [locationId, setLocationId] = useState<string | undefined>(undefined);
  const [qtyInput, setQtyInput] = useState('1');
  const [lotNoInput, setLotNoInput] = useState('');
  const [autoGenerateBarcodes, setAutoGenerateBarcodes] = useState(true);
  const [overProduceReason, setOverProduceReason] = useState('');
  const [remark, setRemark] = useState('');

  const [lastReceipt, setLastReceipt] = useState<CompletionReceiptDto | null>(null);

  const submitState = usePdaSubmit<CompletionReceiptDto>({
    actionLabel: '生产完工入库',
  });

  const loadWorkOrders = useCallback(
    async (kw?: string) => {
      if (!enableMes) return [] as MesWorkOrderListItemDto[];
      setLoading(true);
      setLoadError(null);
      try {
        const res = await pdaClosureApi.getMesWorkOrders({
          keyword: kw?.trim() || undefined,
          page: 1,
          pageSize: 50,
        });
        const candidates = res.items.filter((w) =>
          ['Released', 'InProgress', 'Completed'].includes(w.status),
        );
        setWorkOrders(candidates);
        return candidates;
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载工单列表失败';
        setLoadError(msg);
        return [] as MesWorkOrderListItemDto[];
      } finally {
        setLoading(false);
      }
    },
    [enableMes],
  );

  useEffect(() => {
    if (!enableMes) return;
    let cancelled = false;
    pdaClosureApi
      .getMesWorkOrders({ page: 1, pageSize: 50 })
      .then((res) => {
        if (!cancelled) {
          setWorkOrders(
            res.items.filter((w) =>
              ['Released', 'InProgress', 'Completed'].includes(w.status),
            ),
          );
          setLoadError(null);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setLoadError(err instanceof Error ? err.message : '加载工单列表失败');
        }
      });
    return () => {
      cancelled = true;
    };
  }, [enableMes]);

  const selectWorkOrder = useCallback(
    async (wo: MesWorkOrderListItemDto) => {
      if (!enableMes) return;
      const isDifferentWo = !selectedWo || String(selectedWo.id) !== String(wo.id);
      setSelectedWo(wo);

      const normalCap = wo.goodQty > 0 ? Math.min(wo.planQty, wo.goodQty) : wo.planQty;
      const remaining = Math.max(0, normalCap - wo.receiptedQty);
      setQtyInput(remaining > 0 ? formatQty(remaining) : '1');

      if (!warehouseId || isDifferentWo) {
        if (wo.materialDefaultWarehouseId) {
          setWarehouseId(String(wo.materialDefaultWarehouseId));
          setLocationId(
            wo.materialDefaultLocationId ? String(wo.materialDefaultLocationId) : undefined,
          );
        } else {
          try {
            const warehouses = await pdaApi.lookupWarehouses();
            const defaultWh = pickDefaultFinishedWarehouse(
              Array.isArray(warehouses) ? warehouses : [],
              wo.lineSideWarehouseId,
            );
            setWarehouseId(defaultWh ? String(defaultWh.id) : undefined);
            setLocationId(undefined);
          } catch {
            if (isDifferentWo) {
              setWarehouseId(undefined);
              setLocationId(undefined);
            }
          }
        }
      }

      try {
        const fqcRes = await pdaClosureApi.getStageInspections({
          stage: 'FQC',
          workOrderId: String(wo.id),
          result: 'pass',
          page: 1,
          pageSize: 20,
        });
        const firstFqc = fqcRes.items[0];
        setFqcList(fqcRes.items);
        setSelectedFqcId(firstFqc ? String(firstFqc.id) : '');
        setLotNoInput(firstFqc?.lotNo?.trim() ? firstFqc.lotNo.trim() : '');
      } catch {
        setFqcList([]);
        setSelectedFqcId('');
        setLotNoInput('');
      }
    },
    [enableMes, selectedWo, warehouseId],
  );

  const remainingNormalQty = useMemo(() => {
    if (!selectedWo) return 0;
    const cap =
      selectedWo.goodQty > 0
        ? Math.min(selectedWo.planQty, selectedWo.goodQty)
        : selectedWo.planQty;
    return Math.max(0, cap - selectedWo.receiptedQty);
  }, [selectedWo]);

  const numericQty = Number(qtyInput) || 0;
  const isOverProduce = Boolean(selectedWo && numericQty > remainingNormalQty);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    enabled: enableMes,
    refocusKey: `${selectedWo?.id ?? 'none'}:${lastReceipt?.id ?? 'none'}`,
    onScan: (value) => scanHandlerRef.current(value),
  });

  useEffect(() => {
    scanHandlerRef.current = async (value: string) => {
      if (!enableMes) return;
      const code = value.trim();
      const upper = code.toUpperCase();

      if (upper.startsWith('WO-')) {
        const list = await loadWorkOrders(code);
        const matched =
          list.find((w) => w.woNo.toLowerCase() === code.toLowerCase()) ?? list[0];
        if (!matched) {
          scanner.setErrorFeedback('未找到可完工入库的生产工单', {
            rawValue: code,
            showOverlay: true,
          });
          return;
        }
        await selectWorkOrder(matched);
        scanner.setSuccessFeedback(`已定位工单 ${matched.woNo}`, matched.materialName);
        return;
      }

      try {
        const resolved = await pdaApi.resolveScanGet(code);
        if (resolved.kind === 'warehouse' && resolved.warehouse) {
          setWarehouseId(String(resolved.warehouse.id));
          setLocationId(
            resolved.warehouse.defaultLocationId
              ? String(resolved.warehouse.defaultLocationId)
              : undefined,
          );
          scanner.setSuccessFeedback(`已切换入库仓库：${resolved.warehouse.name}`);
          return;
        }
        if (resolved.kind === 'location' && resolved.location) {
          setWarehouseId(String(resolved.location.warehouseId));
          setLocationId(String(resolved.location.id));
          scanner.setSuccessFeedback(
            `已定位入库库位：${resolved.location.warehouseName ?? ''} / ${resolved.location.name}`,
          );
          return;
        }
        if (resolved.kind === 'document' && resolved.document) {
          const list = await loadWorkOrders(resolved.document.docNo);
          if (list[0]) {
            await selectWorkOrder(list[0]);
            scanner.setSuccessFeedback(`已定位工单 ${list[0].woNo}`);
            return;
          }
        }
      } catch {
        // Fallback to lot number fill when a work order is selected
      }

      if (selectedWo) {
        setLotNoInput(code);
        scanner.setSuccessFeedback(`已带入成品批号：${code}`);
        return;
      }

      const list = await loadWorkOrders(code);
      if (list[0]) {
        await selectWorkOrder(list[0]);
        scanner.setSuccessFeedback(`已定位工单 ${list[0].woNo}`);
        return;
      }

      scanner.setErrorFeedback('未识别的工单号或仓库/库位码', {
        rawValue: code,
        showOverlay: true,
      });
    };
  }, [enableMes, loadWorkOrders, scanner, selectWorkOrder, selectedWo]);

  const handleSubmit = async () => {
    if (!enableMes || !selectedWo) return;
    if (!warehouseId) {
      scanner.setErrorFeedback('请选择成品入库仓库', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }
    if (!Number.isFinite(numericQty) || numericQty <= 0) {
      scanner.setErrorFeedback('完工入库数量必须大于 0', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }
    if (isOverProduce && !overProduceReason.trim()) {
      scanner.setErrorFeedback('超出可正常入库上限，必须填写超产原因', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }

    const selectedFqc = fqcList.find((f) => String(f.id) === selectedFqcId);

    const outcome = await submitState.submit(async () => {
      return pdaClosureApi.createAndAuditMesCompletion({
        workOrderId: String(selectedWo.id),
        warehouseId,
        locationId: locationId || undefined,
        lotNo: lotNoInput.trim() || undefined,
        qty: numericQty,
        autoGenerateBarcodes,
        isOverProduce,
        overProduceReason: overProduceReason.trim() || undefined,
        fqcInspectionId: selectedFqc ? String(selectedFqc.id) : undefined,
        fqcConclusion: selectedFqc ? 'pass' : undefined,
        fqcPassed: selectedFqc ? true : undefined,
        remark: remark.trim() || undefined,
      });
    }, `完工入库-${selectedWo.woNo}`);

    if (outcome.ok && outcome.data) {
      const receipt = outcome.data;
      setLastReceipt(receipt);
      setOverProduceReason('');
      setRemark('');
      scanner.setSuccessFeedback(
        `完工入库成功：${receipt.receiptNo}`,
        receipt.generatedBarcodes.length > 0
          ? `已生成 ${receipt.generatedBarcodes.length} 个条码`
          : undefined,
      );
      const updatedList = await loadWorkOrders();
      const refreshed = updatedList.find((w) => w.id === selectedWo.id);
      if (refreshed) {
        await selectWorkOrder(refreshed);
      }
      scanner.focusInput();
    } else if (outcome.error) {
      scanner.setErrorFeedback(outcome.error, {
        category: 'submit',
        guidance: SUBMIT_ERROR_GUIDANCE,
        showOverlay: true,
      });
    }
  };

  if (!enableMes) {
    return (
      <PdaShell title="生产完工入库">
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
            如需使用生产完工入库作业，请联系管理员在租户配置中开启 MES 模块。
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
    <PdaShell title="生产完工入库">
      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning}
        disabled={!isOnline}
        label="扫工单号 / 仓库库位码 / 成品批号"
        placeholder="扫入 WO-...、仓库/库位码或批号"
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />

      {lastReceipt ? (
        <div
          role="status"
          data-testid="completion-success-banner"
          className="space-y-2 rounded-xl border border-emerald-300 bg-emerald-50 p-3 text-xs text-emerald-950"
        >
          <div className="flex items-center gap-2 font-bold">
            <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
            <span>
              完工入库单 {lastReceipt.receiptNo} 已审核入库（{formatQty(lastReceipt.qty)}{' '}
              {lastReceipt.uomName}）
            </span>
          </div>
          {lastReceipt.generatedBarcodes.length > 0 ? (
            <div
              data-testid="completion-generated-barcodes"
              className="rounded-lg border border-emerald-200 bg-white p-2"
            >
              <div className="mb-1 flex items-center gap-1 font-bold text-emerald-800">
                <QrCode className="h-3.5 w-3.5" />
                已生成成品条码（{lastReceipt.generatedBarcodes.length}）：
              </div>
              <div className="flex flex-wrap gap-1.5">
                {lastReceipt.generatedBarcodes.map((bc) => (
                  <span
                    key={bc.code}
                    className="rounded bg-emerald-100 px-2 py-0.5 font-mono text-[11px] font-bold text-emerald-900"
                  >
                    {bc.code}
                  </span>
                ))}
              </div>
            </div>
          ) : null}
        </div>
      ) : null}

      {loadError ? (
        <div
          role="alert"
          className="rounded-xl border border-red-300 bg-red-50 p-3 text-xs font-semibold text-red-800"
        >
          {loadError}
        </div>
      ) : null}

      {/* 可完工工单列表 */}
      <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between">
          <span className="inline-flex items-center gap-1.5 text-xs font-bold text-slate-700">
            <PackageCheck className="h-4 w-4 text-blue-600" />
            可完工工单列表（{workOrders.length}）
          </span>
          <button
            type="button"
            onClick={() => void loadWorkOrders()}
            disabled={loading}
            className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-3 text-xs font-semibold text-slate-700"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
            刷新
          </button>
        </div>

        {workOrders.length === 0 ? (
          <div className="rounded-lg border border-dashed border-slate-200 p-4 text-center text-xs text-slate-500">
            {loading ? '正在加载工单...' : '暂无可执行完工入库的工单'}
          </div>
        ) : (
          <div className="space-y-1.5">
            {workOrders.map((wo) => {
              const active = selectedWo?.id === wo.id;
              return (
                <button
                  key={wo.id}
                  type="button"
                  data-testid={`completion-wo-${wo.woNo}`}
                  onClick={() => void selectWorkOrder(wo)}
                  className={`min-h-11 w-full rounded-xl border p-2.5 text-left transition ${
                    active
                      ? 'border-blue-600 bg-blue-50/70 ring-1 ring-blue-600'
                      : 'border-slate-200 bg-slate-50 active:bg-slate-100'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <span className="text-sm font-extrabold text-slate-900">{wo.woNo}</span>
                    <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[11px] font-semibold text-slate-700">
                      {WO_STATUS_LABELS[wo.status] ?? wo.status}
                    </span>
                  </div>
                  <div className="mt-0.5 text-xs font-medium text-slate-800">
                    {wo.materialCode} · {wo.materialName}
                  </div>
                  <div className="mt-1 grid grid-cols-3 gap-1 rounded bg-white/80 px-2 py-1 text-[11px] text-slate-600">
                    <span>计划：{formatQty(wo.planQty)}</span>
                    <span className="text-emerald-700">良品：{formatQty(wo.goodQty)}</span>
                    <span className="text-blue-700">已入库：{formatQty(wo.receiptedQty)}</span>
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </section>

      {selectedWo ? (
        <div className="space-y-3">
          <section className="space-y-3 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between border-b border-slate-100 pb-2">
              <div>
                <div className="text-sm font-extrabold text-slate-900">
                  {selectedWo.woNo} · {selectedWo.materialName}
                </div>
                <div className="text-xs text-slate-500">
                  剩余可正常入库量：{formatQty(remainingNormalQty)} {selectedWo.uomName}
                </div>
              </div>
            </div>

            <PdaWarehouseLocationPicker
              warehouseId={warehouseId}
              locationId={locationId}
              onWarehouseChange={setWarehouseId}
              onLocationChange={setLocationId}
              warehouseLabel="成品入库仓库"
              locationLabel="成品入库库位"
            />

            <div>
              <label
                className="mb-1 block text-xs font-semibold text-slate-700"
                htmlFor="completion-fqc-select"
              >
                关联 FQC 合格检验单
              </label>
              <select
                id="completion-fqc-select"
                aria-label="关联 FQC 合格检验单"
                value={selectedFqcId}
                onChange={(e) => {
                  const nextId = e.target.value;
                  setSelectedFqcId(nextId);
                  const matched = fqcList.find((f) => String(f.id) === nextId);
                  if (matched?.lotNo?.trim()) {
                    setLotNoInput(matched.lotNo.trim());
                  }
                }}
                className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm font-medium text-slate-900"
              >
                <option value="">-- 不指定（由服务端门禁自动匹配） --</option>
                {fqcList.map((fqc) => (
                  <option key={fqc.id} value={fqc.id}>
                    {fqc.inspectNo} · 批号 {fqc.lotNo || '无'} · 合格{' '}
                    {formatQty(fqc.qualifiedQty)}
                  </option>
                ))}
              </select>
            </div>

            <div className="grid grid-cols-2 gap-2.5">
              <div>
                <label
                  className="mb-1 block text-xs font-semibold text-slate-700"
                  htmlFor="completion-qty"
                >
                  完工入库数量
                </label>
                <input
                  id="completion-qty"
                  type="number"
                  min="0"
                  step="1"
                  value={qtyInput}
                  onChange={(e) => setQtyInput(e.target.value)}
                  className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm font-bold text-slate-900"
                />
              </div>
              <div>
                <label
                  className="mb-1 block text-xs font-semibold text-slate-700"
                  htmlFor="completion-lot-no"
                >
                  成品批号（留空自动生成）
                </label>
                <input
                  id="completion-lot-no"
                  type="text"
                  value={lotNoInput}
                  onChange={(e) => setLotNoInput(e.target.value)}
                  placeholder="可选批号"
                  className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
                />
              </div>
            </div>

            <button
              type="button"
              role="checkbox"
              aria-checked={autoGenerateBarcodes}
              data-testid="completion-auto-barcode-checkbox"
              onClick={() => setAutoGenerateBarcodes((prev) => !prev)}
              className={`flex min-h-11 w-full items-center justify-between rounded-xl border px-3 text-left text-xs font-bold transition ${
                autoGenerateBarcodes
                  ? 'border-blue-600 bg-blue-50 text-blue-900'
                  : 'border-slate-300 bg-slate-50 text-slate-700'
              }`}
            >
              <span>审核时自动生成条码</span>
              <span
                className={`flex h-6 w-6 items-center justify-center rounded-md border ${
                  autoGenerateBarcodes
                    ? 'border-blue-600 bg-blue-600 text-white'
                    : 'border-slate-400 bg-white'
                }`}
              >
                {autoGenerateBarcodes ? <Check className="h-4 w-4" /> : null}
              </span>
            </button>

            {isOverProduce ? (
              <div className="space-y-2 rounded-xl border border-amber-300 bg-amber-50 p-3">
                <div className="flex items-center gap-1.5 text-xs font-bold text-amber-900">
                  <AlertTriangle className="h-4 w-4 text-amber-600" />
                  当前入库数量超出正常上限（{formatQty(remainingNormalQty)}），需填写超产原因
                </div>
                <div>
                  <label
                    className="mb-1 block text-xs font-semibold text-amber-900"
                    htmlFor="completion-over-reason"
                  >
                    超产原因（必填）
                  </label>
                  <input
                    id="completion-over-reason"
                    type="text"
                    value={overProduceReason}
                    onChange={(e) => setOverProduceReason(e.target.value)}
                    placeholder="填写超产说明"
                    className="h-11 w-full rounded-lg border border-amber-300 bg-white px-3 text-sm text-slate-900"
                  />
                </div>
              </div>
            ) : null}

            <div>
              <label
                className="mb-1 block text-xs font-semibold text-slate-700"
                htmlFor="completion-remark"
              >
                入库备注（可选）
              </label>
              <input
                id="completion-remark"
                type="text"
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
                placeholder="备注信息"
                className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
              />
            </div>
          </section>

          <PdaSubmitFooter
            label="创建并审核完工入库"
            status={submitState.status}
            isLocked={submitState.isLocked}
            error={submitState.error}
            queryMessage={submitState.queryMessage}
            notFoundConfirmed={submitState.notFoundConfirmed}
            confirmedFromQuery={submitState.confirmedFromQuery}
            disabled={!canSubmit}
            onSubmit={() => void handleSubmit()}
            onQueryResult={() => void submitState.queryResult()}
            onConfirmReset={submitState.confirmReset}
            docNo={lastReceipt?.receiptNo}
            successText="生产完工入库已过账"
          />
        </div>
      ) : null}
    </PdaShell>
  );
}
