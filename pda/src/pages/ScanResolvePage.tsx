import { useCallback, useEffect, useRef, useState } from 'react';
import { Box, Building2, FileText, MapPin, Package, QrCode } from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { pdaApi } from '@/core/pdaHttp';
import {
  formatContainerStatusLabel,
  formatControlTypeLabel,
  formatDocProgressLabel,
  formatDocStatusLabel,
  formatDocTypeLabel,
  formatFlowStatusLabel,
  formatInspectModeLabel,
  formatQualityStatusLabel,
  formatValidStatusLabel,
  formatWarehouseTypeLabel,
} from '@/core/pdaLabels';
import { usePdaScanner } from '@/core/pdaScanner';
import type { PdaScanCheckResultDto } from '@/core/pdaTypes';

const KIND_LABELS: Record<string, string> = {
  unit: '单品码',
  lot: '批号码',
  container: '容器码',
  material: '物料编码',
  warehouse: '仓库编码',
  location: '库位编码',
  document: '业务单据',
  unknown: '未识别',
};

export default function ScanResolvePage() {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const initialCode = searchParams.get('code') ?? '';
  const [result, setResult] = useState<PdaScanCheckResultDto | null>(null);

  const scanHandlerRef = useRef<(raw: string) => Promise<void> | void>(() => {});
  const scanner = usePdaScanner({
    refocusKey: initialCode,
    onScan: (raw: string) => scanHandlerRef.current(raw),
  });

  const handleResolve = useCallback(
    async (raw: string) => {
      try {
        const res = await pdaApi.resolveScanGet(raw);
        setResult(res);
        if (!res.matched || res.kind === 'unknown') {
          scanner.setErrorFeedback(res.reason || `未识别编码「${raw}」`, {
            errorCode: res.errorCode ?? 'unknown',
            guidance: res.guidance ?? undefined,
            rawValue: raw,
          });
        } else {
          scanner.setSuccessFeedback(
            `识别成功：${KIND_LABELS[res.kind] || res.kind}`,
            res.rawValue || raw,
          );
        }
      } catch (err) {
        setResult(null);
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码解析失败', {
          rawValue: raw,
        });
      }
    },
    [scanner],
  );

  useEffect(() => {
    scanHandlerRef.current = handleResolve;
  });

  useEffect(() => {
    if (!initialCode.trim()) return;
    let cancelled = false;
    pdaApi
      .resolveScanGet(initialCode)
      .then((res) => {
        if (cancelled) return;
        setResult(res);
        if (!res.matched || res.kind === 'unknown') {
          scanner.setErrorFeedback(res.reason || `未识别编码「${initialCode}」`, {
            errorCode: res.errorCode ?? 'unknown',
            guidance: res.guidance ?? undefined,
            rawValue: initialCode,
          });
        } else {
          scanner.setSuccessFeedback(
            `识别成功：${KIND_LABELS[res.kind] || res.kind}`,
            res.rawValue || initialCode,
          );
        }
      })
      .catch((err) => {
        if (cancelled) return;
        setResult(null);
        scanner.setErrorFeedback(err instanceof Error ? err.message : '扫码解析失败', {
          rawValue: initialCode,
        });
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [initialCode]);

  return (
    <PdaShell title="万能扫码解析">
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

      {result && result.matched ? (
        <div className="space-y-3">
          <div className="rounded-xl border border-slate-300 bg-white p-3 shadow-xs">
            <div className="flex items-center justify-between border-b border-slate-200 pb-2">
              <span className="font-mono text-base font-extrabold text-slate-900">
                {result.rawValue}
              </span>
              <span className="rounded-full bg-blue-100 px-2.5 py-0.5 text-xs font-bold text-blue-800">
                {KIND_LABELS[result.kind] || result.kind}
              </span>
            </div>

            {result.barcode ? (
              <div className="mt-2.5 space-y-1.5 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <QrCode className="h-4 w-4 text-blue-600" />
                  <span>条码信息</span>
                </div>
                <div>物料：{result.barcode.materialCode} · {result.barcode.materialName}</div>
                <div>数量：<strong className="tabular-nums">{result.barcode.qty}</strong> {result.barcode.uomName || ''}</div>
                <div>
                  批次：{result.barcode.lotNo || '无'} · 质量：
                  {formatQualityStatusLabel(result.barcode.qualityStatus)}
                </div>
                <div>
                  状态：{formatFlowStatusLabel(result.barcode.flowStatus)} /{' '}
                  {formatValidStatusLabel(result.barcode.validStatus)}
                </div>
                <div>
                  位置：{result.barcode.warehouseName || '-'} / {result.barcode.locationCode || '-'}
                  {result.barcode.containerCode ? `（容器 ${result.barcode.containerCode}）` : ''}
                </div>
                <div className="pt-2">
                  <button
                    type="button"
                    onClick={() =>
                      navigate(`/query/inventory?barcode=${encodeURIComponent(result.barcode!.code)}`)
                    }
                    className="min-h-10 rounded-lg bg-slate-900 px-3.5 py-2 text-xs font-semibold text-white"
                  >
                    查看条码履历
                  </button>
                </div>
              </div>
            ) : null}

            {result.container ? (
              <div className="mt-2.5 space-y-2 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <Box className="h-4 w-4 text-indigo-600" />
                  <span>容器信息（{result.container.containerTypeName || result.container.kind}）</span>
                </div>
                <div>
                  状态：{formatContainerStatusLabel(result.container.status)} · 容量：
                  {result.container.totalQty}/{result.container.capacity}
                </div>
                <div>
                  位置：{result.container.warehouseName || '-'} / {result.container.locationCode || '-'}
                </div>
                <div className="rounded-lg border border-indigo-200 bg-indigo-50 p-2">
                  <div className="mb-1 font-bold text-indigo-900">
                    全部展开内容物（{result.expandedBarcodes.length} 条）
                  </div>
                  {result.expandedBarcodes.length === 0 ? (
                    <div className="text-indigo-700">空容器</div>
                  ) : (
                    <div className="divide-y divide-indigo-200">
                      {result.expandedBarcodes.map((bc) => (
                        <div key={bc.code} className="flex items-center justify-between py-1">
                          <div>
                            <div className="font-mono font-bold text-slate-900">{bc.code}</div>
                            <div className="text-[11px] text-slate-600">
                              {bc.materialCode} · {bc.materialName} {bc.lotNo ? `· ${bc.lotNo}` : ''}
                            </div>
                          </div>
                          <span className="font-mono font-bold tabular-nums text-indigo-900">
                            ×{bc.qty}
                          </span>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            ) : null}

            {result.material ? (
              <div className="mt-2.5 space-y-1 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <Package className="h-4 w-4 text-emerald-600" />
                  <span>物料档案</span>
                </div>
                <div>编码：{result.material.code} · 名称：{result.material.name}</div>
                <div>
                  规格：{result.material.spec || '-'} · 管控：
                  {formatControlTypeLabel(result.material.controlType)}
                </div>
                <div>
                  质检：{formatInspectModeLabel(result.material.inspectMode)} · 单位：
                  {result.material.stockUomName || '-'}
                </div>
              </div>
            ) : null}

            {result.warehouse ? (
              <div className="mt-2.5 space-y-1 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <Building2 className="h-4 w-4 text-blue-600" />
                  <span>仓库档案</span>
                </div>
                <div>
                  仓库：{result.warehouse.code} · {result.warehouse.name}
                </div>
                <div>
                  类型：{formatWarehouseTypeLabel(result.warehouse.type)} · 库位管控：
                  {result.warehouse.locationRequired ? '启用' : '不强制'}
                </div>
                {result.warehouse.defaultLocationCode ? (
                  <div>
                    默认库位：{result.warehouse.defaultLocationCode} ·{' '}
                    {result.warehouse.defaultLocationName}
                  </div>
                ) : null}
              </div>
            ) : null}

            {result.location ? (
              <div className="mt-2.5 space-y-1 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <MapPin className="h-4 w-4 text-teal-600" />
                  <span>库位信息</span>
                </div>
                <div>库位：{result.location.code} · {result.location.name}</div>
                <div>仓库：{result.location.warehouseName || result.location.warehouseId}</div>
                <div>冻结状态：{result.location.isFrozen ? '已冻结' : '正常'}</div>
              </div>
            ) : null}

            {result.document ? (
              <div className="mt-2.5 space-y-1 text-xs text-slate-700">
                <div className="flex items-center gap-1.5 font-bold text-slate-900">
                  <FileText className="h-4 w-4 text-amber-600" />
                  <span>业务单据</span>
                </div>
                <div>单号：{result.document.docNo}</div>
                <div>
                  类型：
                  {result.document.pageName || formatDocTypeLabel(result.document.pageCode)}
                </div>
                <div>
                  状态：{formatDocStatusLabel(result.document.docStatus)} · 进度：
                  {formatDocProgressLabel(result.document.progress)}
                </div>
              </div>
            ) : null}
          </div>
        </div>
      ) : null}
    </PdaShell>
  );
}
