import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  CheckCircle2,
  PackageMinus,
  PackagePlus,
  Plus,
  RefreshCw,
  Trash2,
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
  type MesWorkOrderDetailDto,
  type MesWorkOrderListItemDto,
  type MesWorkOrderMaterialDto,
} from '@/core/pdaClosureApi';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { LookupWarehouseDto, PdaAvailableLotDto } from '@/core/pdaTypes';

type MaterialMode = 'issue' | 'return';

const FORM_VALIDATION_GUIDANCE = '请补全表单必填项后重新提交。';
const SUBMIT_ERROR_GUIDANCE = '请根据错误原因核对库存余量、FQC 检验单或工单状态后重试。';

function pickDefaultRawWarehouse(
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
    pool.find(
      (w) =>
        w.name.includes('原料') ||
        w.name.includes('主仓') ||
        w.code.toUpperCase().includes('RM'),
    ) ?? pool[0]
  );
}

interface PendingMaterialLine {
  localKey: string;
  woMaterialId: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomName: string;
  warehouseId?: string;
  warehouseName?: string;
  locationId?: string;
  locationName?: string;
  lotNo: string;
  qty: number;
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

export default function MesMaterialWorkPage({
  lockedMode,
  title = '生产领料与退料',
  pageKey = 'work-mes-materials',
}: {
  lockedMode?: MaterialMode;
  title?: string;
  pageKey?: string;
} = {}) {
  const navigate = useNavigate();
  const isOnline = useOnlineStatus();
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const canIssue = usePdaAuthStore(
    (s) => s.can('mes:issue:create') || s.can('mes:issue:audit'),
  );
  const canReturn = usePdaAuthStore(
    (s) => s.can('mes:return:create') || s.can('mes:return:audit'),
  );

  const [mode, setMode] = useState<MaterialMode>(lockedMode ?? 'issue');
  const [workOrders, setWorkOrders] = useState<MesWorkOrderListItemDto[]>([]);
  const [woLoading, setWoLoading] = useState(false);
  const [selectedWo, setSelectedWo] = useState<MesWorkOrderDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [warehouseId, setWarehouseId] = useState<string | undefined>(undefined);
  const [locationId, setLocationId] = useState<string | undefined>(undefined);

  const [activeBomId, setActiveBomId] = useState<string | null>(null);
  const [availableLots, setAvailableLots] = useState<PdaAvailableLotDto[]>([]);
  const [lotsLoading, setLotsLoading] = useState(false);
  const [lotsAllWarehouseFallback, setLotsAllWarehouseFallback] = useState(false);
  const [lotQtyInputs, setLotQtyInputs] = useState<Record<string, string>>({});

  const [returnLotInput, setReturnLotInput] = useState('');
  const [returnQtyInput, setReturnQtyInput] = useState('1');
  const [needInspect, setNeedInspect] = useState(false);
  const [autoPassInspect, setAutoPassInspect] = useState(true);

  const [pendingLines, setPendingLines] = useState<PendingMaterialLine[]>([]);
  const [overIssueReason, setOverIssueReason] = useState('');
  const [remark, setRemark] = useState('');
  const [lastSuccessMsg, setLastSuccessMsg] = useState<string | null>(null);
  const [submittedDocNo, setSubmittedDocNo] = useState<string | null>(null);

  const submitState = usePdaSubmit<{ docNo: string; docStatus?: number }>({
    actionLabel: mode === 'issue' ? '生产领料过账' : '生产退料过账',
  });

  const loadWorkOrders = useCallback(
    async (kw?: string) => {
      if (!enableMes) return [] as MesWorkOrderListItemDto[];
      setWoLoading(true);
      setLoadError(null);
      try {
        const res = await pdaClosureApi.getMesWorkOrders({
          keyword: kw?.trim() || undefined,
          page: 1,
          pageSize: 50,
        });
        setWorkOrders(res.items);
        return res.items;
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载工单列表失败';
        setLoadError(msg);
        return [] as MesWorkOrderListItemDto[];
      } finally {
        setWoLoading(false);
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
          setWorkOrders(res.items);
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

  const applyDefaultRawWarehouse = useCallback(
    async (lineSideWarehouseId?: string | null, resetOnMissing = false) => {
      try {
        const warehouses = await pdaApi.lookupWarehouses();
        const defaultWh = pickDefaultRawWarehouse(
          Array.isArray(warehouses) ? warehouses : [],
          lineSideWarehouseId,
        );
        if (defaultWh) {
          setWarehouseId(String(defaultWh.id));
          setLocationId(undefined);
        } else if (resetOnMissing) {
          setWarehouseId(undefined);
          setLocationId(undefined);
        }
      } catch {
        if (resetOnMissing) {
          setWarehouseId(undefined);
          setLocationId(undefined);
        }
      }
    },
    [],
  );

  const selectWorkOrder = useCallback(
    async (woId: string) => {
      if (!enableMes) return;
      setDetailLoading(true);
      setLoadError(null);
      try {
        const detail = await pdaClosureApi.getMesWorkOrderById(woId);
        const isDifferentWo = !selectedWo || String(selectedWo.id) !== String(detail.id);
        setSelectedWo(detail);
        setPendingLines([]);
        setActiveBomId(null);
        setAvailableLots([]);
        if (!warehouseId || isDifferentWo) {
          await applyDefaultRawWarehouse(detail.lineSideWarehouseId, isDifferentWo);
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : '加载工单用料明细失败';
        setLoadError(msg);
      } finally {
        setDetailLoading(false);
      }
    },
    [applyDefaultRawWarehouse, enableMes, selectedWo, warehouseId],
  );

  const visibleWorkOrders = useMemo(() => {
    const allowed =
      mode === 'issue'
        ? new Set(['Released', 'InProgress', 'Paused'])
        : new Set(['Released', 'InProgress', 'Paused', 'Completed']);
    return workOrders.filter((w) => allowed.has(w.status));
  }, [mode, workOrders]);

  const handleOpenBomPicker = useCallback(
    async (bom: MesWorkOrderMaterialDto) => {
      setActiveBomId(String(bom.id));
      if (mode === 'return') {
        setReturnQtyInput(
          bom.issuedQty > 0 ? formatQty(Math.max(1, bom.issuedQty - bom.returnedQty)) : '1',
        );
        setReturnLotInput('');
        return;
      }

      setLotsLoading(true);
      setLotsAllWarehouseFallback(false);
      try {
        let lots = await pdaApi.getAvailableLots(
          String(bom.materialId),
          warehouseId || undefined,
        );
        let list = Array.isArray(lots) ? lots : [];
        if (list.length === 0 && warehouseId) {
          lots = await pdaApi.getAvailableLots(String(bom.materialId), undefined);
          list = Array.isArray(lots) ? lots : [];
          if (list.length > 0) {
            setLotsAllWarehouseFallback(true);
          }
        }
        setAvailableLots(list);
        const nextInputs: Record<string, string> = {};
        for (const lot of list) {
          const key = `${lot.warehouseId}:${lot.locationId}:${lot.lotNo}`;
          const suggest =
            bom.stillRequiredQty > 0
              ? Math.min(lot.available, bom.stillRequiredQty)
              : lot.available;
          nextInputs[key] = formatQty(suggest > 0 ? suggest : 1);
        }
        setLotQtyInputs(nextInputs);
      } catch (err) {
        const msg = err instanceof Error ? err.message : '查询可用库存批次失败';
        setLoadError(msg);
        setAvailableLots([]);
      } finally {
        setLotsLoading(false);
      }
    },
    [mode, warehouseId],
  );

  const appendIssueLotLine = (
    bom: MesWorkOrderMaterialDto,
    lot: PdaAvailableLotDto,
    qty: number,
  ) => {
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('领料数量必须大于 0', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }
    const localKey = `${bom.id}:${lot.warehouseId}:${lot.locationId}:${lot.lotNo}`;
    setPendingLines((prev) => {
      const idx = prev.findIndex((x) => x.localKey === localKey);
      if (idx >= 0) {
        return prev.map((x, i) => (i === idx ? { ...x, qty: x.qty + qty } : x));
      }
      return [
        ...prev,
        {
          localKey,
          woMaterialId: String(bom.id),
          materialId: String(bom.materialId),
          materialCode: bom.materialCode,
          materialName: bom.materialName,
          uomId: String(bom.uomId),
          uomName: bom.uomName,
          warehouseId: String(lot.warehouseId),
          warehouseName: lot.warehouseName || lot.warehouseCode || '-',
          locationId: String(lot.locationId),
          locationName: lot.locationName || lot.locationCode || '-',
          lotNo: lot.lotNo || '',
          qty,
        },
      ];
    });
  };

  const appendReturnLine = (bom: MesWorkOrderMaterialDto) => {
    const qty = Number(returnQtyInput);
    if (!Number.isFinite(qty) || qty <= 0) {
      scanner.setErrorFeedback('退料数量必须大于 0', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }
    const lotNo = returnLotInput.trim();
    const localKey = `${bom.id}:${warehouseId || 'default'}:${locationId || 'default'}:${lotNo}`;
    setPendingLines((prev) => [
      ...prev,
      {
        localKey: `${localKey}:${prev.length}`,
        woMaterialId: String(bom.id),
        materialId: String(bom.materialId),
        materialCode: bom.materialCode,
        materialName: bom.materialName,
        uomId: String(bom.uomId),
        uomName: bom.uomName,
        warehouseId,
        locationId,
        lotNo,
        qty,
      },
    ]);
  };

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    enabled: enableMes,
    refocusKey: `${mode}:${selectedWo?.id ?? 'none'}:${pendingLines.length}`,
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
          scanner.setErrorFeedback('未找到匹配的生产工单', {
            rawValue: code,
            showOverlay: true,
          });
          return;
        }
        await selectWorkOrder(String(matched.id));
        scanner.setSuccessFeedback(`已定位工单 ${matched.woNo}`, matched.materialName);
        return;
      }

      if (!selectedWo) {
        const list = await loadWorkOrders(code);
        const matched =
          list.find((w) => w.woNo.toLowerCase() === code.toLowerCase()) ?? list[0];
        if (matched) {
          await selectWorkOrder(String(matched.id));
          scanner.setSuccessFeedback(`已定位工单 ${matched.woNo}`, matched.materialName);
          return;
        }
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
          scanner.setSuccessFeedback(`已切换仓库：${resolved.warehouse.name}`);
          return;
        }
        if (resolved.kind === 'location' && resolved.location) {
          setWarehouseId(String(resolved.location.warehouseId));
          setLocationId(String(resolved.location.id));
          scanner.setSuccessFeedback(
            `已定位库位：${resolved.location.warehouseName ?? ''} / ${resolved.location.name}`,
          );
          return;
        }
        if (resolved.kind === 'document' && resolved.document) {
          const list = await loadWorkOrders(resolved.document.docNo);
          const matched = list[0];
          if (matched) {
            await selectWorkOrder(String(matched.id));
            scanner.setSuccessFeedback(`已定位工单 ${matched.woNo}`);
            return;
          }
        }

        if (selectedWo) {
          const matId =
            resolved.barcode?.materialId ??
            resolved.lot?.materialId ??
            resolved.material?.id;
          const bom = selectedWo.materials.find((m) => String(m.materialId) === String(matId));
          if (bom) {
            if (mode === 'issue' && resolved.kind === 'material') {
              const controlType = (resolved.material?.controlType ?? bom.controlType ?? '')
                .trim()
                .toLowerCase();
              if (controlType !== 'item') {
                await handleOpenBomPicker(bom);
                const controlLabel = controlType === 'unit' ? '单品' : '批次';
                scanner.setFeedback({
                  type: 'info',
                  message: `物料「${bom.materialName}」为${controlLabel}管控，请在下方选择在库批次或扫描批次条码`,
                  detail: `已展开 ${bom.materialCode} 可用批次列表`,
                  timestamp: Date.now(),
                });
                return;
              }
            }

            const qty =
              resolved.barcode?.qty && resolved.barcode.qty > 0
                ? resolved.barcode.qty
                : bom.stillRequiredQty > 0
                  ? bom.stillRequiredQty
                  : 1;
            const lotNo = resolved.barcode?.lotNo ?? resolved.lot?.lotNo ?? '';
            const whId = resolved.barcode?.warehouseId ?? resolved.lot?.warehouseId ?? warehouseId;
            const locId = resolved.barcode?.locationId ?? resolved.lot?.locationId ?? locationId;
            setPendingLines((prev) => [
              ...prev,
              {
                localKey: `${bom.id}:scan:${prev.length}`,
                woMaterialId: String(bom.id),
                materialId: String(bom.materialId),
                materialCode: bom.materialCode,
                materialName: bom.materialName,
                uomId: String(bom.uomId),
                uomName: bom.uomName,
                warehouseId: whId ? String(whId) : undefined,
                warehouseName:
                  resolved.barcode?.warehouseName ?? resolved.lot?.warehouseName ?? undefined,
                locationId: locId ? String(locId) : undefined,
                locationName:
                  resolved.barcode?.locationName ?? resolved.lot?.locationName ?? undefined,
                lotNo,
                qty,
              },
            ]);
            scanner.setSuccessFeedback(
              `已加入物料 ${bom.materialName}`,
              `数量 ${formatQty(qty)} ${bom.uomName}${lotNo ? ` · 批次 ${lotNo}` : ''}`,
            );
            return;
          }
        }

        scanner.setErrorFeedback('扫码内容未匹配当前工单用料或库位', {
          rawValue: code,
          guidance: '请先选择工单，或扫描工单号（WO-...）、物料条码及仓库/库位码。',
          showOverlay: true,
        });
      } catch (err) {
        const msg = err instanceof Error ? err.message : '扫码解析失败';
        scanner.setErrorFeedback(msg, { rawValue: code, showOverlay: true });
      }
    };
  }, [
    enableMes,
    handleOpenBomPicker,
    loadWorkOrders,
    locationId,
    mode,
    scanner,
    selectWorkOrder,
    selectedWo,
    warehouseId,
  ]);

  const isOverIssue = useMemo(() => {
    if (mode !== 'issue' || !selectedWo) return false;
    const qtyByBom = new Map<string, number>();
    for (const line of pendingLines) {
      qtyByBom.set(line.woMaterialId, (qtyByBom.get(line.woMaterialId) ?? 0) + line.qty);
    }
    for (const [bomId, qty] of qtyByBom.entries()) {
      const bom = selectedWo.materials.find((m) => String(m.id) === bomId);
      if (bom && qty > bom.stillRequiredQty) {
        return true;
      }
    }
    return false;
  }, [mode, pendingLines, selectedWo]);

  const handleSubmit = async () => {
    if (!enableMes || !selectedWo) return;
    if (pendingLines.length === 0) {
      scanner.setErrorFeedback('请先添加领料或退料明细', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }

    const effectiveWarehouseId =
      warehouseId || pendingLines.find((l) => l.warehouseId)?.warehouseId || '';
    if (!effectiveWarehouseId) {
      scanner.setErrorFeedback('请选择作业仓库（或选择带仓库信息的库存批次）', {
        category: 'validation',
        guidance: FORM_VALIDATION_GUIDANCE,
        showOverlay: true,
      });
      return;
    }

    if (mode === 'issue') {
      const outcome = await submitState.submit(async () => {
        const audited = await pdaClosureApi.createAndAuditMesIssue({
          issueType: 'issue',
          workOrderId: String(selectedWo.id),
          warehouseId: effectiveWarehouseId,
          lineSideWarehouseId: selectedWo.lineSideWarehouseId
            ? String(selectedWo.lineSideWarehouseId)
            : undefined,
          isOverIssue,
          overIssueReason: overIssueReason.trim() || undefined,
          remark: remark.trim() || undefined,
          lines: pendingLines.map((l) => ({
            woMaterialId: l.woMaterialId,
            materialId: l.materialId,
            uomId: l.uomId,
            warehouseId: l.warehouseId || effectiveWarehouseId,
            locationId: l.locationId,
            lotNo: l.lotNo || undefined,
            qty: l.qty,
          })),
        });
        return { docNo: audited.issueNo };
      }, `生产领料-${selectedWo.woNo}`);

      if (outcome.ok && outcome.data) {
        setSubmittedDocNo(outcome.data.docNo);
        setLastSuccessMsg(`生产领料过账成功，领料单号：${outcome.data.docNo}`);
        scanner.setSuccessFeedback(`领料过账成功 ${outcome.data.docNo}`);
        setPendingLines([]);
        setOverIssueReason('');
        setRemark('');
        await selectWorkOrder(String(selectedWo.id));
        scanner.focusInput();
      } else if (outcome.error) {
        scanner.setErrorFeedback(outcome.error, {
          category: 'submit',
          guidance: SUBMIT_ERROR_GUIDANCE,
          showOverlay: true,
        });
      }
      return;
    }

    // 退料流程：单事务原子创建并按需质检审核过账
    const outcome = await submitState.submit(async () => {
      const result = await pdaClosureApi.createAndAuditMesReturn({
        workOrderId: String(selectedWo.id),
        warehouseId: effectiveWarehouseId,
        lineSideWarehouseId: selectedWo.lineSideWarehouseId
          ? String(selectedWo.lineSideWarehouseId)
          : undefined,
        needInspect,
        autoPassInspect: needInspect ? autoPassInspect : undefined,
        remark: remark.trim() || undefined,
        lines: pendingLines.map((l) => ({
          woMaterialId: l.woMaterialId,
          materialId: l.materialId,
          uomId: l.uomId,
          warehouseId: l.warehouseId || effectiveWarehouseId,
          locationId: l.locationId,
          lotNo: l.lotNo || undefined,
          qty: l.qty,
        })),
      });
      return { docNo: result.returnNo, docStatus: result.docStatus };
    }, `生产退料-${selectedWo.woNo}`);

    if (outcome.ok && outcome.data) {
      setSubmittedDocNo(outcome.data.docNo);
      const pendingQcText =
        needInspect && !autoPassInspect ? '（已创建，待退料质检）' : '并已审核入库';
      setLastSuccessMsg(`生产退料提交成功${pendingQcText}，退料单号：${outcome.data.docNo}`);
      scanner.setSuccessFeedback(`退料单 ${outcome.data.docNo} 提交成功`);
      setPendingLines([]);
      setRemark('');
      await selectWorkOrder(String(selectedWo.id));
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
      <PdaShell title={title} pageKey={pageKey}>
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
            如需使用生产领料与退料作业，请联系管理员在租户配置中开启 MES 模块。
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
    <PdaShell title={title} pageKey={pageKey}>
      {lockedMode ? null : (
      <div className="grid grid-cols-2 gap-2 rounded-xl border border-slate-200 bg-white p-1.5 shadow-xs">
        <button
          type="button"
          data-testid="mes-mat-mode-issue"
          onClick={() => {
            setMode('issue');
            setPendingLines([]);
            setActiveBomId(null);
            if (selectedWo && !warehouseId) {
              void applyDefaultRawWarehouse(selectedWo.lineSideWarehouseId);
            }
          }}
          className={`inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg text-sm font-bold transition ${
            mode === 'issue'
              ? 'bg-slate-900 text-white'
              : 'bg-slate-50 text-slate-700 active:bg-slate-100'
          }`}
        >
          <PackageMinus className="h-4 w-4" />
          生产领料
        </button>
        <button
          type="button"
          data-testid="mes-mat-mode-return"
          onClick={() => {
            setMode('return');
            setPendingLines([]);
            setActiveBomId(null);
            if (selectedWo && !warehouseId) {
              void applyDefaultRawWarehouse(selectedWo.lineSideWarehouseId);
            }
          }}
          className={`inline-flex min-h-11 items-center justify-center gap-1.5 rounded-lg text-sm font-bold transition ${
            mode === 'return'
              ? 'bg-slate-900 text-white'
              : 'bg-slate-50 text-slate-700 active:bg-slate-100'
          }`}
        >
          <PackagePlus className="h-4 w-4" />
          生产退料
        </button>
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
        disabled={!isOnline}
        label="扫码定位工单 / 物料条码 / 库位"
        placeholder="扫工单号（WO-...）、条码、批号或库位码"
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
      />

      {lastSuccessMsg ? (
        <div
          role="status"
          data-testid="mes-material-success-banner"
          className="flex items-center gap-2 rounded-xl border border-emerald-300 bg-emerald-50 p-3 text-xs font-semibold text-emerald-900"
        >
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-600" />
          <span>{lastSuccessMsg}</span>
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

      {/* 工单选择列表 */}
      <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
        <div className="flex items-center justify-between">
          <span className="text-xs font-bold text-slate-700">
            生产工单列表（{visibleWorkOrders.length}）
          </span>
          <button
            type="button"
            onClick={() => void loadWorkOrders()}
            disabled={woLoading}
            className="inline-flex min-h-10 items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-3 text-xs font-semibold text-slate-700"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${woLoading ? 'animate-spin' : ''}`} />
            刷新
          </button>
        </div>

        {visibleWorkOrders.length === 0 ? (
          <div className="rounded-lg border border-dashed border-slate-200 p-4 text-center text-xs text-slate-500">
            {woLoading ? '正在加载工单...' : '暂无可作业的生产工单'}
          </div>
        ) : (
          <div className="space-y-1.5">
            {visibleWorkOrders.map((wo) => {
              const active = selectedWo?.id === wo.id;
              return (
                <button
                  key={wo.id}
                  type="button"
                  data-testid={`wo-card-${wo.woNo}`}
                  onClick={() => void selectWorkOrder(String(wo.id))}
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
                  <div className="mt-0.5 text-xs text-slate-700">
                    {wo.materialCode} · {wo.materialName}
                  </div>
                  <div className="mt-0.5 text-[11px] text-slate-500">
                    计划 {formatQty(wo.planQty)} {wo.uomName} · 良品 {formatQty(wo.goodQty)}
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </section>

      {detailLoading ? (
        <div className="rounded-xl border border-slate-200 bg-white p-4 text-center text-xs text-slate-500">
          正在加载工单用料 BOM...
        </div>
      ) : selectedWo ? (
        <div className="space-y-3">
          {/* 仓库选择器 */}
          <section className="rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
            <PdaWarehouseLocationPicker
              warehouseId={warehouseId}
              locationId={locationId}
              onWarehouseChange={setWarehouseId}
              onLocationChange={setLocationId}
              warehouseLabel={mode === 'issue' ? '默认发料仓库' : '退入仓库'}
              locationLabel={mode === 'issue' ? '默认发料库位' : '退入库位'}
              hideLocation={mode === 'issue'}
            />
          </section>

          {/* BOM 子件明细 */}
          <section className="space-y-2 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
            <div className="text-xs font-bold text-slate-700">
              BOM 用料明细（{selectedWo.materials.length} 项）
            </div>

            {selectedWo.materials.map((bom) => {
              const expanded = activeBomId === String(bom.id);
              return (
                <div
                  key={bom.id}
                  className="space-y-2 rounded-xl border border-slate-200 bg-slate-50 p-2.5"
                >
                  <div className="flex items-start justify-between gap-2">
                    <div className="min-w-0 flex-1">
                      <div className="text-sm font-bold text-slate-900">
                        {bom.materialCode} · {bom.materialName}
                      </div>
                      <div className="mt-0.5 text-[11px] text-slate-600">
                        需求 {formatQty(bom.requiredQty)} {bom.uomName} · 已领{' '}
                        {formatQty(bom.issuedQty)} · 已退 {formatQty(bom.returnedQty)} · 待领{' '}
                        <span className="font-bold text-blue-700">
                          {formatQty(bom.stillRequiredQty)}
                        </span>
                      </div>
                    </div>
                    <button
                      type="button"
                      data-testid={`bom-pick-btn-${bom.materialCode}`}
                      onClick={() => void handleOpenBomPicker(bom)}
                      className="inline-flex min-h-10 shrink-0 items-center gap-1 rounded-lg bg-blue-600 px-3 text-xs font-bold text-white active:bg-blue-700"
                    >
                      <Plus className="h-3.5 w-3.5" />
                      {mode === 'issue' ? '选批领料' : '录入退料'}
                    </button>
                  </div>

                  {expanded && mode === 'issue' ? (
                    <div className="space-y-2 border-t border-slate-200 pt-2">
                      {lotsAllWarehouseFallback ? (
                        <div className="rounded-md bg-blue-50 px-2 py-1 text-[11px] text-blue-800">
                          当前所选仓库暂无可用库存，已自动展示其他仓库可用库存
                        </div>
                      ) : null}
                      {lotsLoading ? (
                        <div className="text-xs text-slate-500">查询在库可用批次/库存中...</div>
                      ) : availableLots.length === 0 ? (
                        <div className="text-xs text-amber-700">
                          当前物料暂无可用库存，可切换仓库后重试
                        </div>
                      ) : (
                        availableLots.map((lot) => {
                          const lotKey = `${lot.warehouseId}:${lot.locationId}:${lot.lotNo}`;
                          return (
                            <div
                              key={lotKey}
                              className="flex flex-col gap-2 rounded-lg border border-slate-200 bg-white p-2"
                            >
                              <div className="flex items-center justify-between text-xs">
                                <span className="font-bold text-slate-800">
                                  {lot.lotNo ? `批次 ${lot.lotNo}` : '无批次库存（普通物料）'}
                                </span>
                                <span className="font-semibold text-emerald-700">
                                  可用 {formatQty(lot.available)}
                                </span>
                              </div>
                              <div className="text-[11px] text-slate-500">
                                {lot.warehouseName || lot.warehouseCode} /{' '}
                                {lot.locationName || lot.locationCode}
                              </div>
                              <div className="flex items-center gap-2">
                                <input
                                  type="number"
                                  min="0"
                                  step="1"
                                  aria-label={`批次 ${lot.lotNo || '无'} 领料数量`}
                                  value={lotQtyInputs[lotKey] ?? '1'}
                                  onChange={(e) =>
                                    setLotQtyInputs((prev) => ({
                                      ...prev,
                                      [lotKey]: e.target.value,
                                    }))
                                  }
                                  className="h-10 flex-1 rounded-lg border border-slate-300 bg-slate-50 px-2.5 text-sm font-bold text-slate-900"
                                />
                                <button
                                  type="button"
                                  data-testid={`add-lot-${lot.lotNo || 'none'}`}
                                  onClick={() =>
                                    appendIssueLotLine(
                                      bom,
                                      lot,
                                      Number(lotQtyInputs[lotKey] ?? '0'),
                                    )
                                  }
                                  className="inline-flex min-h-10 items-center justify-center rounded-lg bg-slate-900 px-3 text-xs font-bold text-white active:bg-slate-800"
                                >
                                  加入清单
                                </button>
                              </div>
                            </div>
                          );
                        })
                      )}
                    </div>
                  ) : null}

                  {expanded && mode === 'return' ? (
                    <div className="space-y-2 border-t border-slate-200 pt-2">
                      <div className="grid grid-cols-2 gap-2">
                        <div>
                          <label
                            className="mb-1 block text-[11px] font-semibold text-slate-600"
                            htmlFor={`ret-lot-${bom.id}`}
                          >
                            退料批号（可选）
                          </label>
                          <input
                            id={`ret-lot-${bom.id}`}
                            type="text"
                            value={returnLotInput}
                            onChange={(e) => setReturnLotInput(e.target.value)}
                            placeholder="批号"
                            className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm text-slate-900"
                          />
                        </div>
                        <div>
                          <label
                            className="mb-1 block text-[11px] font-semibold text-slate-600"
                            htmlFor={`ret-qty-${bom.id}`}
                          >
                            退料数量
                          </label>
                          <input
                            id={`ret-qty-${bom.id}`}
                            type="number"
                            min="0"
                            step="1"
                            value={returnQtyInput}
                            onChange={(e) => setReturnQtyInput(e.target.value)}
                            className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm font-bold text-slate-900"
                          />
                        </div>
                      </div>
                      <button
                        type="button"
                        data-testid={`confirm-add-return-${bom.materialCode}`}
                        onClick={() => appendReturnLine(bom)}
                        className="flex min-h-10 w-full items-center justify-center rounded-lg bg-slate-900 px-3 text-xs font-bold text-white"
                      >
                        加入退料清单
                      </button>
                    </div>
                  ) : null}
                </div>
              );
            })}
          </section>

          {/* 待提交清单 */}
          <section className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="text-xs font-bold text-slate-800">
              待提交{mode === 'issue' ? '领料' : '退料'}清单（{pendingLines.length} 条）
            </div>

            {pendingLines.length === 0 ? (
              <div className="rounded-lg bg-slate-50 p-3 text-center text-xs text-slate-500">
                请从上方 BOM 点击「{mode === 'issue' ? '选批领料' : '录入退料'}」或直接扫码加入
              </div>
            ) : (
              <div className="space-y-2">
                {pendingLines.map((line, idx) => (
                  <div
                    key={line.localKey}
                    className="flex items-center justify-between gap-2 rounded-lg border border-slate-200 bg-slate-50 p-2.5"
                  >
                    <div className="min-w-0 flex-1">
                      <div className="text-xs font-bold text-slate-900">
                        {line.materialCode} · {line.materialName}
                      </div>
                      <div className="text-[11px] text-slate-600">
                        {line.lotNo ? `批次 ${line.lotNo} · ` : ''}
                        {line.warehouseName ? `${line.warehouseName} ` : ''}
                        {line.locationName ? `/ ${line.locationName}` : ''}
                      </div>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <span className="font-mono text-sm font-extrabold text-blue-700">
                        {formatQty(line.qty)} {line.uomName}
                      </span>
                      <button
                        type="button"
                        aria-label={`移除 ${line.materialName}`}
                        onClick={() =>
                          setPendingLines((prev) => prev.filter((_, i) => i !== idx))
                        }
                        className="flex h-10 w-10 items-center justify-center rounded-lg border border-red-200 bg-white text-red-600 active:bg-red-50"
                      >
                        <Trash2 className="h-4 w-4" />
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            )}

            {mode === 'issue' && isOverIssue ? (
              <div>
                <label
                  className="mb-1 block text-xs font-semibold text-amber-800"
                  htmlFor="mes-over-issue-reason"
                >
                  超领原因（超出待领数量，建议填写）
                </label>
                <input
                  id="mes-over-issue-reason"
                  type="text"
                  value={overIssueReason}
                  onChange={(e) => setOverIssueReason(e.target.value)}
                  placeholder="填写超领原因"
                  className="h-10 w-full rounded-lg border border-amber-300 bg-amber-50 px-3 text-sm text-slate-900"
                />
              </div>
            ) : null}

            {mode === 'return' ? (
              <div className="space-y-2">
                <button
                  type="button"
                  role="checkbox"
                  aria-checked={needInspect}
                  onClick={() => setNeedInspect((prev) => !prev)}
                  className="flex min-h-11 w-full items-center justify-between rounded-lg border border-slate-300 bg-slate-50 px-3 text-xs font-bold text-slate-800"
                >
                  <span>退料需质量检验</span>
                  <span
                    className={`rounded-full px-2.5 py-0.5 text-[11px] ${
                      needInspect
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-200 text-slate-600'
                    }`}
                  >
                    {needInspect ? '需质检' : '免检直接入库'}
                  </span>
                </button>

                {needInspect ? (
                  <button
                    type="button"
                    role="checkbox"
                    aria-checked={autoPassInspect}
                    onClick={() => setAutoPassInspect((prev) => !prev)}
                    className="flex min-h-11 w-full items-center justify-between rounded-lg border border-blue-200 bg-blue-50 px-3 text-xs font-bold text-blue-900"
                  >
                    <span>现场检验合格并立即过账</span>
                    <span
                      className={`rounded-full px-2.5 py-0.5 text-[11px] ${
                        autoPassInspect
                          ? 'bg-emerald-600 text-white'
                          : 'bg-slate-200 text-slate-600'
                      }`}
                    >
                      {autoPassInspect ? '是' : '否（仅建草稿）'}
                    </span>
                  </button>
                ) : null}
              </div>
            ) : null}

            <div>
              <label
                className="mb-1 block text-xs font-semibold text-slate-700"
                htmlFor="mes-mat-remark"
              >
                作业备注（可选）
              </label>
              <input
                id="mes-mat-remark"
                type="text"
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
                placeholder="备注信息"
                className="h-10 w-full rounded-lg border border-slate-300 bg-slate-50 px-3 text-sm text-slate-900"
              />
            </div>
          </section>

          <PdaSubmitFooter
            label={mode === 'issue' ? '确认领料并过账' : '确认退料提交'}
            status={submitState.status}
            isLocked={submitState.isLocked}
            error={submitState.error}
            queryMessage={submitState.queryMessage}
            notFoundConfirmed={submitState.notFoundConfirmed}
            confirmedFromQuery={submitState.confirmedFromQuery}
            disabled={
              pendingLines.length === 0 ||
              (mode === 'issue' ? !canIssue : !canReturn)
            }
            onSubmit={() => void handleSubmit()}
            onQueryResult={() => void submitState.queryResult()}
            onConfirmReset={submitState.confirmReset}
            docNo={submittedDocNo}
            successText={mode === 'issue' ? '生产领料已过账' : '生产退料已提交'}
          />
        </div>
      ) : null}
    </PdaShell>
  );
}
