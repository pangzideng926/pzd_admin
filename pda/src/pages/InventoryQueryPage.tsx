import { useCallback, useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaWarehouseLocationPicker } from '@/components/PdaWarehouseLocationPicker';
import { formatDateTime } from '@/core/dateTime';
import { pdaApi } from '@/core/pdaHttp';
import {
  formatBarcodeActionLabel,
  formatDocTypeLabel,
  formatFlowStatusLabel,
  formatValidStatusLabel,
} from '@/core/pdaLabels';
import { usePdaScanner } from '@/core/pdaScanner';
import type { BarcodeDetailDto, InvBalanceDto } from '@/core/pdaTypes';

type QueryTab = 'balances' | 'barcode';

export default function InventoryQueryPage() {
  const [searchParams] = useSearchParams();
  const initialBarcode = searchParams.get('barcode') ?? '';

  const [tab, setTab] = useState<QueryTab>(initialBarcode ? 'barcode' : 'balances');
  const [keyword, setKeyword] = useState('');
  const [warehouseId, setWarehouseId] = useState<string | undefined>();
  const [balances, setBalances] = useState<InvBalanceDto[]>([]);
  const [barcodeDetail, setBarcodeDetail] = useState<BarcodeDetailDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [scanFeedback, setScanFeedback] = useState<{
    type: 'success' | 'error' | 'info';
    message: string;
    detail?: string;
  } | null>(null);

  const searchBalances = useCallback(
    async (kw?: string) => {
      setLoading(true);
      try {
        const res = await pdaApi.getInventoryBalances({
          keyword: (kw ?? keyword).trim() || undefined,
          warehouseId,
          page: 1,
          pageSize: 30,
        });
        const list = Array.isArray(res) ? res : (res.items ?? []);
        setBalances(list);
      } catch {
        setBalances([]);
      } finally {
        setLoading(false);
      }
    },
    [keyword, warehouseId],
  );

  const loadBarcode = useCallback(async (code: string) => {
    setLoading(true);
    try {
      const detail = await pdaApi.getBarcodeDetail(code);
      setBarcodeDetail(detail);
      setScanFeedback({ type: 'success', message: `已查询条码 ${detail.barcode.code}` });
    } catch (err) {
      setBarcodeDetail(null);
      setScanFeedback({
        type: 'error',
        message: err instanceof Error ? err.message : '未查询到该条码',
      });
    } finally {
      setLoading(false);
    }
  }, []);

  const scanner = usePdaScanner({
    onScan: async (value) => {
      if (tab === 'balances') {
        setKeyword(value);
        await searchBalances(value);
      } else {
        await loadBarcode(value);
      }
    },
  });

  useEffect(() => {
    let cancelled = false;
    if (initialBarcode.trim()) {
      pdaApi
        .getBarcodeDetail(initialBarcode)
        .then((detail) => {
          if (cancelled) return;
          setBarcodeDetail(detail);
          setScanFeedback({ type: 'success', message: `已查询条码 ${detail.barcode.code}` });
        })
        .catch((err) => {
          if (cancelled) return;
          setBarcodeDetail(null);
          setScanFeedback({
            type: 'error',
            message: err instanceof Error ? err.message : '未查询到该条码',
          });
        });
    } else if (tab === 'balances') {
      pdaApi
        .getInventoryBalances({ warehouseId, page: 1, pageSize: 30 })
        .then((res) => {
          if (cancelled) return;
          setBalances(Array.isArray(res) ? res : (res.items ?? []));
        })
        .catch(() => {
          if (!cancelled) setBalances([]);
        });
    }
    return () => {
      cancelled = true;
    };
  }, [initialBarcode, tab, warehouseId]);

  return (
    <PdaShell title="现存量与条码履历">
      <div className="grid grid-cols-2 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        <button
          type="button"
          onClick={() => setTab('balances')}
          className={`h-10 rounded-lg text-xs font-bold ${
            tab === 'balances' ? 'bg-emerald-700 text-white' : 'bg-slate-100 text-slate-700'
          }`}
        >
          现存量检索
        </button>
        <button
          type="button"
          onClick={() => setTab('barcode')}
          className={`h-10 rounded-lg text-xs font-bold ${
            tab === 'barcode' ? 'bg-emerald-700 text-white' : 'bg-slate-100 text-slate-700'
          }`}
        >
          条码履历追溯
        </button>
      </div>

      <PdaScanBar
        value={scanner.inputValue}
        onChange={scanner.setInputValue}
        onKeyDown={scanner.handleInputKeyDown}
        onScanClick={scanner.submitManual}
        onCameraScan={scanner.submitCameraScan}
        inputRef={scanner.inputRef}
        scanning={scanner.scanning || loading}
        feedback={scanFeedback ?? scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
        placeholder={tab === 'balances' ? '扫描物料码 / 批次过滤现存量' : '扫描条码查询全生命周期履历'}
      />

      {tab === 'balances' ? (
        <div className="space-y-2.5">
          <div className="space-y-2 rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <PdaWarehouseLocationPicker
              warehouseId={warehouseId}
              onWarehouseChange={setWarehouseId}
              onLocationChange={() => {}}
              warehouseLabel="仓库筛选"
              hideLocation
            />
            <div className="flex gap-2">
              <input
                type="text"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                placeholder="物料编码 / 名称 / 批次"
                className="h-10 flex-1 rounded-lg border border-slate-300 px-2.5 text-xs"
              />
              <button
                type="button"
                onClick={() => void searchBalances()}
                className="h-10 rounded-lg bg-emerald-700 px-4 text-xs font-bold text-white"
              >
                查询
              </button>
            </div>
          </div>

          <div className="space-y-2">
            {balances.length === 0 ? (
              <div className="rounded-xl border border-dashed border-slate-300 bg-white p-4 text-center text-xs text-slate-400">
                {loading ? '查询中...' : '暂无匹配现存量'}
              </div>
            ) : (
              balances.map((b) => (
                <div
                  key={b.id}
                  className="rounded-xl border border-slate-200 bg-white p-3 text-xs shadow-xs"
                >
                  <div className="flex items-center justify-between font-bold text-slate-900">
                    <span>
                      {b.materialCode} · {b.materialName}
                    </span>
                    {b.needsCheck ? (
                      <span className="rounded bg-amber-100 px-1.5 py-0.5 font-mono text-xs font-semibold text-amber-800 tabular-nums">
                        可用 0（待核）
                      </span>
                    ) : (
                      <span className="font-mono text-sm text-emerald-700 tabular-nums">
                        可用 {b.available}
                      </span>
                    )}
                  </div>
                  <div className="mt-1 text-[11px] text-slate-600">
                    {b.warehouseName} / {b.locationCode} · 批次 {b.lotNo || '无'}
                  </div>
                  <div className="mt-1 flex gap-3 font-mono text-[11px] text-slate-500 tabular-nums">
                    <span>现存 {b.onHand}</span>
                    <span>锁定 {b.locked}</span>
                    <span>在途 {b.inTransitQty}</span>
                  </div>
                </div>
              ))
            )}
          </div>
        </div>
      ) : barcodeDetail ? (
        <div className="space-y-2.5">
          <div className="rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <div className="flex items-center justify-between border-b border-slate-200 pb-2">
              <span className="font-mono text-sm font-extrabold text-slate-900">
                {barcodeDetail.barcode.code}
              </span>
              <span className="rounded bg-emerald-100 px-2 py-0.5 font-semibold text-emerald-800">
                {formatFlowStatusLabel(barcodeDetail.barcode.flowStatus)} ·{' '}
                {formatValidStatusLabel(barcodeDetail.barcode.validStatus)}
              </span>
            </div>
            <div className="mt-2 space-y-1 text-slate-700">
              <div>
                物料：{barcodeDetail.barcode.materialCode} · {barcodeDetail.barcode.materialName}
              </div>
              <div>
                数量：<strong className="tabular-nums">{barcodeDetail.barcode.qty}</strong> · 批次：
                {barcodeDetail.barcode.lotNo || '无'}
              </div>
              <div>
                位置：{barcodeDetail.barcode.warehouseName || '-'} /{' '}
                {barcodeDetail.barcode.locationCode || '-'}
                {barcodeDetail.barcode.containerCode
                  ? `（容器 ${barcodeDetail.barcode.containerCode}）`
                  : ''}
              </div>
            </div>
          </div>

          <div className="rounded-xl border border-slate-300 bg-white p-3 text-xs shadow-xs">
            <div className="mb-2 font-bold text-slate-800">
              操作履历明细（{barcodeDetail.logs.length} 条）
            </div>
            {barcodeDetail.logs.length === 0 ? (
              <div className="text-slate-400">暂无操作履历</div>
            ) : (
              <div className="divide-y divide-slate-200">
                {barcodeDetail.logs.map((log) => (
                  <div key={log.id} className="py-2">
                    <div className="flex items-center justify-between font-bold text-slate-900">
                      <span>{formatBarcodeActionLabel(log.action)}</span>
                      <span className="font-mono text-[11px] text-slate-500">
                        {log.docNo || formatDocTypeLabel(log.docPage)}
                      </span>
                    </div>
                    <div className="mt-0.5 text-[11px] text-slate-600">
                      数量变化：{log.qtyBefore ?? '-'} → {log.qtyAfter ?? '-'} · 操作人：
                      {log.operatorName || log.operatorId}
                    </div>
                    <div className="text-[10px] text-slate-400">
                      {formatDateTime(log.occurredAt)}
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        </div>
      ) : (
        <div className="rounded-xl border border-dashed border-slate-300 bg-white p-4 text-center text-xs text-slate-400">
          请扫描条码查看状态与履历明细
        </div>
      )}
    </PdaShell>
  );
}
