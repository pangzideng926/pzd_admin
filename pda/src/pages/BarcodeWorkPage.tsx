import { Printer } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { PdaLabelPrintSheet, type PrintableLabelItem } from '@/components/PdaLabelPrintSheet';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { BcBarcodeDto, InvBalanceDto, LookupMaterialDto } from '@/core/pdaTypes';

type BarcodeTab = 'generate' | 'reprint' | 'split' | 'merge' | 'bindInStock';

export default function BarcodeWorkPage({
  lockedTab,
  title = '条码现场作业',
  pageKey = 'work-barcode',
}: {
  lockedTab?: BarcodeTab;
  title?: string;
  pageKey?: string;
} = {}) {
  const [tab, setTab] = useState<BarcodeTab>(lockedTab ?? 'generate');
  const [materials, setMaterials] = useState<LookupMaterialDto[]>([]);

  // Generate state
  const [materialId, setMaterialId] = useState<string>('');
  const [kind, setKind] = useState<'unit' | 'lot'>('lot');
  const [lotNo, setLotNo] = useState('');
  const [totalQty, setTotalQty] = useState('10');
  const [perPackQty, setPerPackQty] = useState('5');

  // Target barcode state for reprint / split / merge
  const [targetCode, setTargetCode] = useState('');
  const [copies, setCopies] = useState('1');
  const [splitQty, setSplitQty] = useState('1');
  const [mergeCodes, setMergeCodes] = useState<string[]>([]);
  const [remark, setRemark] = useState('');
  const [generatedBarcodes, setGeneratedBarcodes] = useState<BcBarcodeDto[]>([]);

  // Bind-in-stock (#130) state
  const [bindWarehouseId, setBindWarehouseId] = useState<string | undefined>(undefined);
  const [bindLocationId, setBindLocationId] = useState<string | undefined>(undefined);
  const [bindMaterialId, setBindMaterialId] = useState<string>('');
  const [bindLotNo, setBindLotNo] = useState<string>('');
  const [bindKind, setBindKind] = useState<'lot' | 'unit'>('lot');
  const [bindTotalQty, setBindTotalQty] = useState<string>('1');
  const [bindPerPackQty, setBindPerPackQty] = useState<string>('1');
  const [bindProduceDate, setBindProduceDate] = useState<string>('');
  const [bindBalances, setBindBalances] = useState<InvBalanceDto[]>([]);
  const [loadingBalances, setLoadingBalances] = useState(false);
  const [selectedBalanceId, setSelectedBalanceId] = useState<string | null>(null);
  const [bindSelectedAvailable, setBindSelectedAvailable] = useState<number | null>(null);
  const [boundBarcodes, setBoundBarcodes] = useState<BcBarcodeDto[]>([]);

  const [printSheetOpen, setPrintSheetOpen] = useState(false);
  const [printSheetSource, setPrintSheetSource] = useState<'default' | 'bindInStock'>('default');

  const submitState = usePdaSubmit({ actionLabel: '条码现场作业' });

  useEffect(() => {
    pdaApi
      .lookupMaterials()
      .then((list) => {
        if (Array.isArray(list)) setMaterials(list);
      })
      .catch(() => setMaterials([]));
  }, []);

  const loadBalances = useCallback(
    async (whId?: string, locId?: string, matId?: string) => {
      setLoadingBalances(true);
      try {
        const res = await pdaApi.getInventoryBalances({
          ...(whId ? { warehouseId: whId } : {}),
          ...(locId ? { locationId: locId } : {}),
          ...(matId ? { materialId: matId } : {}),
          pageSize: 20,
        });
        const items = Array.isArray(res) ? res : (res.items ?? []);
        setBindBalances(items.filter((b) => b.onHand > 0 || b.available > 0));
      } catch {
        setBindBalances([]);
      } finally {
        setLoadingBalances(false);
      }
    },
    [],
  );

  useEffect(() => {
    if (tab !== 'bindInStock') {
      return;
    }
    let cancelled = false;
    pdaApi
      .getInventoryBalances({
        ...(bindWarehouseId ? { warehouseId: bindWarehouseId } : {}),
        ...(bindLocationId ? { locationId: bindLocationId } : {}),
        ...(bindMaterialId ? { materialId: bindMaterialId } : {}),
        pageSize: 20,
      })
      .then((res) => {
        if (cancelled) return;
        const items = Array.isArray(res) ? res : (res.items ?? []);
        setBindBalances(items.filter((b) => b.onHand > 0 || b.available > 0));
      })
      .catch(() => {
        if (!cancelled) setBindBalances([]);
      });
    return () => {
      cancelled = true;
    };
  }, [bindLocationId, bindMaterialId, bindWarehouseId, tab]);

  const scanHandlerRef = useRef<(value: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: tab,
    onScan: (value) => scanHandlerRef.current(value),
  });

  const handleScanValue = async (value: string) => {
    if (tab === 'bindInStock') {
      try {
        const res = await pdaApi.resolveScanGet(value);
        if (!res.matched) {
          scanner.setErrorFeedback(res.reason || `未识别编码「${value}」`, {
            errorCode: res.errorCode ?? 'unknown',
            guidance: res.guidance ?? undefined,
            rawValue: value,
          });
          return;
        }
        if (res.kind === 'location' && res.location) {
          setBindWarehouseId(res.location.warehouseId);
          setBindLocationId(res.location.id);
          setSelectedBalanceId(null);
          scanner.setSuccessFeedback(
            `已定位库位：${res.location.code} (${res.location.name})`,
          );
          return;
        }
        if (res.kind === 'warehouse' && res.warehouse) {
          setBindWarehouseId(res.warehouse.id);
          setBindLocationId(res.warehouse.defaultLocationId ?? undefined);
          setSelectedBalanceId(null);
          scanner.setSuccessFeedback(
            `已切换仓库：${res.warehouse.code} - ${res.warehouse.name}`,
          );
          return;
        }
        if (res.kind === 'material' && res.material) {
          setBindMaterialId(res.material.id);
          setSelectedBalanceId(null);
          scanner.setSuccessFeedback(
            `已选中物料：${res.material.code} - ${res.material.name}`,
          );
          return;
        }
        if (res.lot) {
          setBindMaterialId(res.lot.materialId);
          setBindWarehouseId(res.lot.warehouseId);
          setBindLocationId(res.lot.locationId);
          setBindLotNo(res.lot.lotNo);
          setBindSelectedAvailable(res.lot.available);
          setBindTotalQty(String(res.lot.available > 0 ? res.lot.available : 1));
          scanner.setSuccessFeedback(
            `已定位批次：${res.lot.lotNo}`,
            `可用量 ${res.lot.available}`,
          );
          return;
        }
        if (res.barcode) {
          if (res.barcode.materialId) setBindMaterialId(res.barcode.materialId);
          if (res.barcode.warehouseId) setBindWarehouseId(res.barcode.warehouseId);
          if (res.barcode.locationId) setBindLocationId(res.barcode.locationId);
          if (res.barcode.lotNo) setBindLotNo(res.barcode.lotNo);
          scanner.setSuccessFeedback(`已带出条码物料信息 ${res.barcode.code}`);
          return;
        }
        scanner.setErrorFeedback(`未能在库补码中使用该编码「${value}」`, {
          rawValue: value,
        });
      } catch (err) {
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码解析失败', {
          rawValue: value,
        });
      }
      return;
    }

    if (tab === 'merge') {
      if (!targetCode) {
        setTargetCode(value);
        scanner.setSuccessFeedback(`已锁定主条码 ${value}`);
        return;
      }
      if (value === targetCode || mergeCodes.includes(value)) {
        scanner.setErrorFeedback(`条码「${value}」已在合并清单中`);
        return;
      }
      setMergeCodes((prev) => [...prev, value]);
      scanner.setSuccessFeedback(`已加入待合并条码 ${value}`);
      return;
    }
    setTargetCode(value);
    scanner.setSuccessFeedback(`已扫描条码 ${value}`);
  };

  useEffect(() => {
    scanHandlerRef.current = handleScanValue;
  });

  const handleSelectBalance = (bal: InvBalanceDto) => {
    setSelectedBalanceId(bal.id);
    setBindMaterialId(bal.materialId);
    setBindWarehouseId(bal.warehouseId);
    setBindLocationId(bal.locationId);
    setBindLotNo(bal.lotNo || '');
    setBindSelectedAvailable(bal.available);
    const defaultQty = bal.available > 0 ? bal.available : bal.onHand;
    if (defaultQty > 0) {
      const qtyStr =
        bindKind === 'unit' ? String(Math.max(1, Math.floor(defaultQty))) : String(defaultQty);
      setBindTotalQty(qtyStr);
      if (bindKind === 'lot') {
        setBindPerPackQty(qtyStr);
      }
    }
    scanner.setSuccessFeedback(
      `已选中在库明细：${bal.materialCode} (${bal.locationCode})`,
      `在库 ${bal.onHand} · 可用 ${bal.available}`,
    );
  };

  const handleSubmit = () => {
    if (tab === 'generate') {
      if (!materialId) {
        scanner.setErrorFeedback('请选择物料', { category: 'validation' });
        return;
      }
      void submitState.submit(
        async (key) => {
          const res = await pdaApi.generateBarcodes(
            {
              kind,
              materialId,
              lotNo: lotNo.trim() || undefined,
              totalQty: Number(totalQty || 0),
              perPackQty: perPackQty ? Number(perPackQty) : undefined,
              remark: remark || undefined,
            },
            key,
          );
          const created = res.data?.barcodes ?? [];
          if (created.length > 0) {
            setGeneratedBarcodes(created);
            setTargetCode(created[0].code);
          }
          return res;
        },
        '现场生成条码',
      );
      return;
    }

    if (tab === 'bindInStock') {
      if (!bindWarehouseId || !bindLocationId) {
        scanner.setErrorFeedback('请选择补码仓库与库位', { category: 'validation' });
        return;
      }
      if (!bindMaterialId) {
        scanner.setErrorFeedback('请选择补码物料或在下方点选在库明细', { category: 'validation' });
        return;
      }
      const qtyNum = Number(bindTotalQty || 0);
      if (!Number.isFinite(qtyNum) || qtyNum <= 0) {
        scanner.setErrorFeedback('补码数量必须大于 0', { category: 'validation' });
        return;
      }
      if (bindKind === 'unit' && (!Number.isInteger(qtyNum) || qtyNum < 1 || qtyNum > 500)) {
        scanner.setErrorFeedback('单品码补码数量必须为 1~500 的正整数', { category: 'validation' });
        return;
      }

      void submitState.submit(async (key) => {
        const res = await pdaApi.bindInStockBarcode(
          {
            materialId: bindMaterialId,
            warehouseId: bindWarehouseId,
            locationId: bindLocationId,
            ...(bindLotNo.trim() ? { lotNo: bindLotNo.trim() } : {}),
            kind: bindKind,
            totalQty: qtyNum,
            ...(bindKind === 'lot' && bindPerPackQty && Number(bindPerPackQty) > 0
              ? { perPackQty: Number(bindPerPackQty) }
              : {}),
            ...(bindProduceDate ? { produceDate: bindProduceDate } : {}),
            ...(remark.trim() ? { remark: remark.trim() } : {}),
          },
          key,
        );
        const created = res.data?.barcodes ?? res.generatedBarcodes ?? [];
        setBoundBarcodes(created);
        if (created.length > 0) {
          setTargetCode(created[0].code);
        }
        scanner.setSuccessFeedback(
          `已生成并绑定 ${created.length} 个在库可用条码，可直接用于出库扫码`,
        );
        await loadBalances(bindWarehouseId, bindLocationId, bindMaterialId);
        return res;
      }, '在库补码绑定');
      return;
    }

    if (!targetCode.trim()) {
      scanner.setErrorFeedback('请先扫描或输入目标条码', { category: 'validation' });
      return;
    }

    if (tab === 'reprint') {
      void submitState.submit(
        (key) =>
          pdaApi.reprintBarcode(
            targetCode.trim(),
            { copies: Number(copies || 1), terminal: 'Pda', remark: remark || undefined },
            key,
          ),
        `补打条码 (${targetCode.trim()})`,
      );
      return;
    }

    if (tab === 'split') {
      void submitState.submit(
        (key) =>
          pdaApi.splitBarcode(
            targetCode.trim(),
            { splitQty: Number(splitQty || 0), remark: remark || undefined },
            key,
          ),
        `拆分条码 (${targetCode.trim()})`,
      );
      return;
    }

    if (mergeCodes.length === 0) {
      scanner.setErrorFeedback('请至少再扫描 1 个待合并源条码', { category: 'validation' });
      return;
    }
    void submitState.submit(
      (key) =>
        pdaApi.mergeBarcodes(
          targetCode.trim(),
          { codes: [targetCode.trim(), ...mergeCodes], remark: remark || undefined },
          key,
        ),
      `合并条码 (${targetCode.trim()})`,
    );
  };

  const boundPrintableLabels: PrintableLabelItem[] = useMemo(
    () =>
      boundBarcodes.map((b) => ({
        code: b.code,
        kind: b.kind === 'unit' ? 'unit' : 'lot',
        materialCode: b.materialCode,
        materialName: b.materialName,
        materialSpec: b.materialSpec,
        lotNo: b.lotNo,
        qty: b.qty,
        uomName: b.uomName,
      })),
    [boundBarcodes],
  );

  return (
    <PdaShell title={title} pageKey={pageKey}>
      {lockedTab ? null : (
      <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['generate', '现场生成'],
            ['reprint', '补打'],
            ['split', '拆分'],
            ['merge', '合并'],
            ['bindInStock', '在库补码'],
          ] as const
        ).map(([t, label]) => (
          <button
            key={t}
            type="button"
            onClick={() => {
              setTab(t);
              scanner.clearFeedback();
            }}
            className={`min-h-10 rounded-lg px-2 py-1.5 text-xs font-bold ${
              tab === t ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
            }`}
          >
            {label}
          </button>
        ))}
      </div>
      )}

      {tab === 'generate' ? (
        <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
          <div>
            <label className="mb-1 block font-semibold text-slate-600">选择物料</label>
            <select
              aria-label="选择物料"
              value={materialId}
              onChange={(e) => setMaterialId(e.target.value)}
              className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm"
            >
              <option value="">-- 请选择物料 --</option>
              {materials.map((m) => (
                <option key={m.id} value={m.id}>
                  {m.code} - {m.name}
                </option>
              ))}
            </select>
          </div>

          <div className="grid grid-cols-2 gap-2">
            <button
              type="button"
              onClick={() => setKind('lot')}
              className={`h-10 rounded-lg font-bold ${
                kind === 'lot' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
              }`}
            >
              批号码
            </button>
            <button
              type="button"
              onClick={() => setKind('unit')}
              className={`h-10 rounded-lg font-bold ${
                kind === 'unit' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
              }`}
            >
              单品码
            </button>
          </div>

          <div className="grid grid-cols-3 gap-2">
            <div>
              <label className="mb-1 block font-semibold text-slate-600">批次号</label>
              <input
                type="text"
                value={lotNo}
                onChange={(e) => setLotNo(e.target.value)}
                placeholder="LOT-01"
                className="h-10 w-full rounded-lg border border-slate-300 px-2 text-xs"
              />
            </div>
            <div>
              <label className="mb-1 block font-semibold text-slate-600">总数量</label>
              <input
                type="number"
                value={totalQty}
                onChange={(e) => setTotalQty(e.target.value)}
                className="h-10 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs"
              />
            </div>
            <div>
              <label className="mb-1 block font-semibold text-slate-600">每包数量</label>
              <input
                type="number"
                value={perPackQty}
                onChange={(e) => setPerPackQty(e.target.value)}
                disabled={kind === 'unit'}
                className="h-10 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs disabled:bg-slate-100"
              />
            </div>
          </div>

          {generatedBarcodes.length > 0 ? (
            <div className="space-y-1.5 rounded-lg border border-violet-200 bg-violet-50 p-2">
              <div className="flex items-center justify-between font-bold text-violet-900">
                <span>已生成 {generatedBarcodes.length} 个条码</span>
                <button
                  type="button"
                  onClick={() => {
                    setPrintSheetSource('default');
                    setPrintSheetOpen(true);
                  }}
                  className="inline-flex min-h-10 items-center gap-1 rounded-lg bg-violet-600 px-3 py-2 text-xs font-bold text-white"
                >
                  <Printer className="h-3.5 w-3.5" />
                  预览并打印
                </button>
              </div>
              <div className="flex flex-wrap gap-1 font-mono text-[11px] text-violet-900">
                {generatedBarcodes.map((b) => (
                  <span key={b.code} className="rounded bg-white px-1.5 py-0.5">
                    {b.code} (×{b.qty})
                  </span>
                ))}
              </div>
            </div>
          ) : null}
        </div>
      ) : tab === 'bindInStock' ? (
        <>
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
            placeholder="扫库位码 / 仓库码 / 物料码或批次定位在库库存"
          />

          <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <PdaWarehouseLocationPicker
              warehouseId={bindWarehouseId}
              locationId={bindLocationId}
              onWarehouseChange={(id) => {
                setBindWarehouseId(id);
                setSelectedBalanceId(null);
              }}
              onLocationChange={(id) => {
                setBindLocationId(id);
                setSelectedBalanceId(null);
              }}
              warehouseLabel="补码仓库"
              locationLabel="补码库位"
            />

            <div className="space-y-1.5 rounded-lg border border-slate-200 bg-slate-50 p-2">
              <div className="flex items-center justify-between font-bold text-slate-700">
                <span>在库余额明细（点击自动带入）</span>
                <button
                  type="button"
                  disabled={loadingBalances}
                  onClick={() => void loadBalances(bindWarehouseId, bindLocationId, bindMaterialId)}
                  className="min-h-10 rounded-lg px-2.5 py-1 text-xs font-semibold text-violet-700 hover:bg-violet-50 disabled:opacity-50"
                >
                  {loadingBalances ? '查询中...' : '刷新余额'}
                </button>
              </div>
              {bindBalances.length === 0 ? (
                <div className="py-2 text-center text-[11px] text-slate-400">
                  暂无符合条件的在库余额，可切换仓位或直接选择物料补码
                </div>
              ) : (
                <div className="max-h-40 space-y-1.5 overflow-y-auto">
                  {bindBalances.map((bal) => (
                    <button
                      key={bal.id}
                      type="button"
                      data-testid={`bind-balance-row-${bal.id}`}
                      onClick={() => handleSelectBalance(bal)}
                      className={`flex min-h-11 w-full items-center justify-between gap-2 rounded-lg border px-2.5 py-2 text-left text-xs ${
                        selectedBalanceId === bal.id
                          ? 'border-violet-600 bg-violet-50'
                          : 'border-slate-200 bg-white'
                      }`}
                    >
                      <div className="min-w-0">
                        <div className="truncate font-bold text-slate-900">
                          {bal.materialCode} · {bal.materialName}
                        </div>
                        <div className="text-[11px] text-slate-500">
                          {bal.warehouseName}/{bal.locationCode || bal.locationName} · 批次：
                          {bal.lotNo || '无'}
                        </div>
                      </div>
                      <div className="shrink-0 text-right font-mono text-[11px]">
                        <div className="font-bold text-emerald-700">可用 {bal.available}</div>
                        <div className="text-slate-500">在库 {bal.onHand}</div>
                      </div>
                    </button>
                  ))}
                </div>
              )}
            </div>

            <div>
              <label className="mb-1 block font-semibold text-slate-600">补码物料</label>
              <select
                aria-label="补码物料"
                value={bindMaterialId}
                onChange={(e) => {
                  setBindMaterialId(e.target.value);
                  setSelectedBalanceId(null);
                }}
                className="h-11 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-sm"
              >
                <option value="">-- 请选择物料 --</option>
                {materials.map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.code} - {m.name}
                  </option>
                ))}
              </select>
            </div>

            {bindSelectedAvailable !== null ? (
              <div className="rounded-lg bg-emerald-50 px-2.5 py-1.5 text-[11px] font-semibold text-emerald-800">
                当前选中仓位批次可用量：<span className="font-mono">{bindSelectedAvailable}</span>
              </div>
            ) : null}

            <div className="grid grid-cols-2 gap-2">
              <button
                type="button"
                onClick={() => setBindKind('lot')}
                className={`min-h-10 rounded-lg font-bold ${
                  bindKind === 'lot' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
                }`}
              >
                批次码 (lot)
              </button>
              <button
                type="button"
                onClick={() => setBindKind('unit')}
                className={`min-h-10 rounded-lg font-bold ${
                  bindKind === 'unit' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
                }`}
              >
                单品码 (unit)
              </button>
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div>
                <label className="mb-1 block font-semibold text-slate-600">批次号</label>
                <input
                  type="text"
                  aria-label="补码批次号"
                  value={bindLotNo}
                  onChange={(e) => setBindLotNo(e.target.value)}
                  onBlur={scanner.focusInputIfNotEditing}
                  placeholder="无批次可留空"
                  className="h-10 w-full rounded-lg border border-slate-300 px-2 text-xs"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-slate-600">生产日期</label>
                <input
                  type="date"
                  aria-label="补码生产日期"
                  value={bindProduceDate}
                  onChange={(e) => setBindProduceDate(e.target.value)}
                  className="h-10 w-full rounded-lg border border-slate-300 px-2 text-xs"
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div>
                <label className="mb-1 block font-semibold text-slate-600">补码数量</label>
                <input
                  type="number"
                  aria-label="补码数量"
                  value={bindTotalQty}
                  onChange={(e) => setBindTotalQty(e.target.value)}
                  onBlur={scanner.focusInputIfNotEditing}
                  className="h-10 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-slate-600">每包数量</label>
                <input
                  type="number"
                  aria-label="补码每包数量"
                  value={bindPerPackQty}
                  onChange={(e) => setBindPerPackQty(e.target.value)}
                  onBlur={scanner.focusInputIfNotEditing}
                  disabled={bindKind === 'unit'}
                  className="h-10 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs disabled:bg-slate-100"
                />
              </div>
            </div>

            {boundBarcodes.length > 0 ? (
              <div
                data-testid="bind-instock-result"
                className="space-y-2 rounded-xl border-2 border-emerald-300 bg-emerald-50 p-3"
              >
                <div className="flex items-center justify-between gap-2">
                  <div className="flex items-center gap-1.5 font-bold text-emerald-950">
                    <span>已绑定 {boundBarcodes.length} 个条码</span>
                    <span className="rounded-full bg-emerald-600 px-2 py-0.5 text-[10px] font-bold text-white">
                      在库可用（InStock）
                    </span>
                  </div>
                  <button
                    type="button"
                    onClick={() => {
                      setPrintSheetSource('bindInStock');
                      setPrintSheetOpen(true);
                    }}
                    className="inline-flex min-h-10 items-center gap-1 rounded-lg bg-violet-600 px-3 py-1.5 text-xs font-bold text-white"
                  >
                    <Printer className="h-3.5 w-3.5" />
                    现场补打标签
                  </button>
                </div>
                <div className="text-[11px] font-medium text-emerald-800">
                  已生成在库条码，可直接用于出库扫码！
                </div>
                <div className="flex flex-wrap gap-1.5 font-mono text-[11px] text-emerald-950">
                  {boundBarcodes.map((b) => (
                    <span
                      key={b.code}
                      className="inline-flex items-center gap-1 rounded border border-emerald-200 bg-white px-2 py-0.5"
                    >
                      <span>{b.code}</span>
                      <span>(×{b.qty})</span>
                      <span className="rounded bg-emerald-100 px-1 text-[10px] font-bold text-emerald-800">
                        {b.flowStatus || 'InStock'}
                      </span>
                    </span>
                  ))}
                </div>
              </div>
            ) : null}
          </div>
        </>
      ) : (
        <>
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
              tab === 'merge'
                ? '先扫主条码，再依次扫描待并入条码'
                : '扫描或输入目标条码编码'
            }
          />

          <div className="space-y-2.5 rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <div>
              <label className="mb-1 block font-semibold text-slate-600">目标条码</label>
              <input
                type="text"
                value={targetCode}
                onChange={(e) => setTargetCode(e.target.value)}
                placeholder="BC-..."
                className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
              />
            </div>

            {tab === 'reprint' ? (
              <div className="space-y-2">
                <div>
                  <label className="mb-1 block font-semibold text-slate-600">补打份数</label>
                  <input
                    type="number"
                    min={1}
                    value={copies}
                    onChange={(e) => setCopies(e.target.value)}
                    className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
                  />
                </div>
                <button
                  type="button"
                  onClick={() => {
                    setPrintSheetSource('default');
                    setPrintSheetOpen(true);
                  }}
                  className="inline-flex h-10 w-full items-center justify-center gap-1.5 rounded-lg border border-violet-300 bg-violet-50 font-bold text-violet-800"
                >
                  <Printer className="h-4 w-4" />
                  打开标签预览并现场补打
                </button>
              </div>
            ) : null}

            {tab === 'split' ? (
              <div>
                <label className="mb-1 block font-semibold text-slate-600">拆出新条码数量</label>
                <input
                  type="number"
                  value={splitQty}
                  onChange={(e) => setSplitQty(e.target.value)}
                  className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
                />
              </div>
            ) : null}

            {tab === 'merge' ? (
              <div className="space-y-1">
                <div className="font-semibold text-slate-600">
                  待并入条码（{mergeCodes.length}）
                </div>
                <div className="flex flex-wrap gap-1.5">
                  {mergeCodes.map((c) => (
                    <button
                      key={c}
                      type="button"
                      onClick={() => setMergeCodes((prev) => prev.filter((x) => x !== c))}
                      className="min-h-9 rounded-md bg-violet-100 px-2.5 py-1.5 font-mono text-xs font-semibold text-violet-900"
                    >
                      {c} ×
                    </button>
                  ))}
                </div>
              </div>
            ) : null}
          </div>
        </>
      )}

      <div className="rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
        <input
          type="text"
          value={remark}
          onChange={(e) => setRemark(e.target.value)}
          placeholder="操作备注（可选）"
          className="h-10 w-full rounded-lg border border-slate-300 px-2.5 text-xs"
        />
      </div>

      <PdaSubmitFooter
        label={
          tab === 'generate'
            ? '确认生成条码'
            : tab === 'reprint'
              ? '确认补打标签'
              : tab === 'split'
                ? '确认拆分条码'
                : tab === 'bindInStock'
                  ? '生成并绑定在库条码'
                  : '确认合并条码'
        }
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

      <PdaLabelPrintSheet
        open={printSheetOpen}
        onClose={() => {
          setPrintSheetOpen(false);
          scanner.focusInput();
        }}
        initialTab={
          printSheetSource === 'bindInStock'
            ? 'reprint'
            : tab === 'generate'
              ? 'generate'
              : 'reprint'
        }
        initialCode={
          printSheetSource === 'bindInStock'
            ? (boundBarcodes[0]?.code ?? targetCode)
            : targetCode
        }
        initialLabels={
          printSheetSource === 'bindInStock' && boundPrintableLabels.length > 0
            ? boundPrintableLabels
            : undefined
        }
        initialMaterialId={printSheetSource === 'bindInStock' ? bindMaterialId : materialId}
        initialLotNo={printSheetSource === 'bindInStock' ? bindLotNo : lotNo}
        initialQty={
          printSheetSource === 'bindInStock'
            ? Number(bindTotalQty || 1)
            : Number(totalQty || 1)
        }
        defaultGenerateKind={printSheetSource === 'bindInStock' ? bindKind : kind}
        materials={materials}
        onPrinted={(items) =>
          scanner.setSuccessFeedback(`已提交打印任务（${items.length} 张标签）`)
        }
      />
    </PdaShell>
  );
}
