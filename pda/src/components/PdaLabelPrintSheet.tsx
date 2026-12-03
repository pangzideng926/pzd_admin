import { Printer, QrCode, RefreshCw, X } from 'lucide-react';
import { useMemo, useState } from 'react';
import { pdaApi } from '@/core/pdaHttp';
import type { BcBarcodeDto } from '@/core/pdaTypes';

export interface PrintableLabelItem {
  code: string;
  kind: 'unit' | 'lot' | 'container' | 'item';
  materialCode?: string | null;
  materialName?: string | null;
  materialSpec?: string | null;
  lotNo?: string | null;
  qty?: number | null;
  uomName?: string | null;
}

export interface PdaLabelPrintSheetProps {
  open: boolean;
  onClose: () => void;
  initialTab?: 'reprint' | 'generate' | 'item';
  initialCode?: string;
  initialMaterialId?: string;
  initialMaterialCode?: string;
  initialMaterialName?: string;
  initialMaterialSpec?: string;
  initialUomName?: string;
  initialLotNo?: string;
  initialQty?: number;
  initialLabels?: PrintableLabelItem[];
  defaultGenerateKind?: 'unit' | 'lot';
  materials?: Array<{
    id: string;
    code: string;
    name: string;
    spec?: string | null;
    controlType?: string;
    stockUomName?: string | null;
  }>;
  onPrinted?: (items: PrintableLabelItem[], mode: 'reprint' | 'generate' | 'item') => void;
  onGeneratedBarcodes?: (barcodes: BcBarcodeDto[]) => void;
}

// 标准 Code 128 模块宽度表（索引 0..106）
const CODE128_PATTERNS: readonly string[] = [
  '212222', '222122', '222221', '121223', '121322', '131222', '122213', '122312',
  '132212', '221213', '221312', '231212', '112232', '122132', '122231', '113222',
  '123122', '123221', '223211', '221132', '221231', '213212', '223112', '312131',
  '311222', '321122', '321221', '312212', '322112', '322211', '212123', '212321',
  '232121', '111323', '131123', '131321', '112313', '132113', '132311', '211313',
  '231113', '231311', '112133', '112331', '132131', '113123', '113321', '133121',
  '313121', '211331', '231131', '213113', '213311', '213131', '311123', '311321',
  '331121', '312113', '312311', '332111', '314111', '221411', '431111', '111224',
  '111422', '121124', '121421', '141122', '141221', '112214', '112412', '122114',
  '122411', '142112', '142211', '241211', '221114', '413111', '241112', '134111',
  '111242', '121142', '121241', '114212', '124112', '124211', '411212', '421112',
  '421211', '212141', '214121', '412121', '111143', '111341', '131141', '114113',
  '114311', '411113', '411311', '113141', '114131', '311141', '411131', '211412',
  '211214', '211232', '2331112',
];

function encodeCode128B(text: string): { bars: Array<{ x: number; w: number }>; width: number } {
  const sanitized = Array.from(text)
    .map((ch) => {
      const code = ch.charCodeAt(0);
      return code >= 32 && code <= 126 ? ch : '-';
    })
    .join('') || '0000';

  const codes = [104]; // Start Code B
  for (let i = 0; i < sanitized.length; i++) {
    codes.push(sanitized.charCodeAt(i) - 32);
  }
  let checksum = 104;
  for (let i = 1; i < codes.length; i++) {
    checksum += codes[i] * i;
  }
  codes.push(checksum % 103);
  codes.push(106); // Stop

  const bars: Array<{ x: number; w: number }> = [];
  let cursor = 0;
  for (const val of codes) {
    const pat = CODE128_PATTERNS[val] ?? CODE128_PATTERNS[0];
    for (let i = 0; i < pat.length; i++) {
      const width = Number(pat[i]);
      if (i % 2 === 0) {
        bars.push({ x: cursor, w: width });
      }
      cursor += width;
    }
  }
  return { bars, width: Math.max(cursor, 1) };
}

function SvgBarcode({ value }: { value: string }) {
  const encoded = useMemo(() => encodeCode128B(value), [value]);
  return (
    <div className="flex flex-col items-center">
      <svg
        viewBox={`0 0 ${encoded.width} 36`}
        preserveAspectRatio="none"
        className="h-9 w-full"
        aria-label={`条码图形 ${value}`}
      >
        {encoded.bars.map((bar, idx) => (
          <rect
            key={`${bar.x}-${idx}`}
            x={bar.x}
            y={0}
            width={bar.w}
            height={36}
            fill="#0f172a"
          />
        ))}
      </svg>
      <div className="mt-0.5 font-mono text-[10px] font-bold tracking-wider text-slate-900">
        {value}
      </div>
    </div>
  );
}

function resolveTemplateCodeByKind(kind: PrintableLabelItem['kind']): string {
  switch (kind) {
    case 'lot':
      return 'bc_lot_label';
    case 'container':
      return 'bc_container_label';
    case 'item':
      return 'bc_item_label';
    default:
      return 'bc_unit_label';
  }
}

function buildIdemKey(prefix: string): string {
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
}

/**
 * PDA 现场标签补打与打标面板：
 * - 支持补打已有条码（写入 /pda/barcodes/{code}/reprint + print_request(terminal='Pda')）
 * - 支持收货口现场生码并打印（写入 /pda/barcodes/generate + /print/requests(terminal='Pda')）
 * - 支持无码品号物料标签打印（bc_item_label）
 */
export function PdaLabelPrintSheet(props: PdaLabelPrintSheetProps) {
  if (!props.open) {
    return null;
  }
  const labelsKey = props.initialLabels?.map((l) => l.code).join(',') ?? '';
  return (
    <PdaLabelPrintSheetBody
      key={`${props.initialTab ?? 'reprint'}:${props.initialCode ?? ''}:${props.initialMaterialId ?? ''}:${labelsKey}`}
      {...props}
    />
  );
}

function PdaLabelPrintSheetBody({
  onClose,
  initialTab = 'reprint',
  initialCode = '',
  initialMaterialId = '',
  initialMaterialCode = '',
  initialMaterialName = '',
  initialMaterialSpec = '',
  initialUomName = '',
  initialLotNo = '',
  initialQty = 1,
  initialLabels,
  defaultGenerateKind = 'lot',
  materials = [],
  onPrinted,
  onGeneratedBarcodes,
}: PdaLabelPrintSheetProps) {
  const [tab, setTab] = useState<'reprint' | 'generate' | 'item'>(initialTab);
  const [targetCode, setTargetCode] = useState(initialCode);
  const [copies, setCopies] = useState('1');
  const [materialId, setMaterialId] = useState(initialMaterialId);
  const [genKind, setGenKind] = useState<'unit' | 'lot'>(defaultGenerateKind);
  const [lotNo, setLotNo] = useState(initialLotNo);
  const [totalQty, setTotalQty] = useState(String(initialQty > 0 ? initialQty : 1));
  const [perPackQty, setPerPackQty] = useState(String(initialQty > 0 ? initialQty : 1));
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [statusMessage, setStatusMessage] = useState<string | null>(
    initialLabels && initialLabels.length > 0
      ? `已加载 ${initialLabels.length} 张单品码标签，可直接调起打印`
      : null,
  );
  const [labels, setLabels] = useState<PrintableLabelItem[]>(() => initialLabels ?? []);

  const selectedMaterial = useMemo(
    () => materials.find((m) => m.id === materialId) ?? null,
    [materials, materialId],
  );

  const effectiveMaterialCode = selectedMaterial?.code ?? initialMaterialCode;
  const effectiveMaterialName = selectedMaterial?.name ?? initialMaterialName;
  const effectiveMaterialSpec = selectedMaterial?.spec ?? initialMaterialSpec;
  const effectiveUomName = selectedMaterial?.stockUomName ?? initialUomName;

  const triggerSystemPrint = () => {
    if (typeof window !== 'undefined' && typeof window.print === 'function') {
      try {
        window.print();
      } catch {
        // 测试环境或部分嵌入式设备无打印管理器时忽略
      }
    }
  };

  const handleReprint = async () => {
    const cleanCode = targetCode.trim();
    if (!cleanCode) {
      setError('请输入或扫描需要补打的条码编码');
      return;
    }
    const copyCount = Math.max(1, Math.floor(Number(copies) || 1));
    setSubmitting(true);
    setError(null);
    try {
      const resp = await pdaApi.reprintBarcode(
        cleanCode,
        {
          copies: copyCount,
          terminal: 'Pda',
          remark: 'PDA 收货口现场补打',
        },
        buildIdemKey('pda-reprint'),
      );
      const bc = resp.data?.barcode;
      const item: PrintableLabelItem = {
        code: bc?.code || cleanCode,
        kind: bc?.kind === 'lot' ? 'lot' : bc?.kind === 'container' ? 'container' : 'unit',
        materialCode: bc?.materialCode || effectiveMaterialCode,
        materialName: bc?.materialName || effectiveMaterialName,
        materialSpec: bc?.materialSpec || effectiveMaterialSpec,
        lotNo: bc?.lotNo ?? (lotNo || undefined),
        qty: bc?.qty ?? undefined,
        uomName: bc?.uomName || effectiveUomName,
      };
      setLabels([item]);
      setStatusMessage(`已登记补打任务（${copyCount} 份），请确认打印预览`);
      onPrinted?.([item], 'reprint');
      triggerSystemPrint();
    } catch (err) {
      setError(err instanceof Error ? err.message : '补打请求提交失败');
    } finally {
      setSubmitting(false);
    }
  };

  const handleGenerateAndPrint = async () => {
    const targetMatId = materialId || initialMaterialId;
    if (!targetMatId) {
      setError('请先选择需要现场生码打印的物料');
      return;
    }
    const qtyNum = Number(totalQty);
    const packNum = genKind === 'unit' ? 1 : Number(perPackQty || qtyNum);
    if (!Number.isFinite(qtyNum) || qtyNum <= 0) {
      setError('生码总数量必须大于 0');
      return;
    }
    setSubmitting(true);
    setError(null);
    try {
      const genRes = await pdaApi.generateBarcodes(
        {
          kind: genKind,
          materialId: targetMatId,
          lotNo: lotNo.trim() || undefined,
          totalQty: qtyNum,
          perPackQty: packNum,
          remark: 'PDA 收货口现场生码打标',
        },
        buildIdemKey('pda-gen'),
      );
      const created = genRes.data?.barcodes ?? [];
      if (created.length === 0) {
        setError('未生成有效条码，请确认物料不是「品号管控(无码)」物料');
        return;
      }

      const codes = created.map((b) => b.code);
      const tplCode = resolveTemplateCodeByKind(genKind);
      await pdaApi.submitPrintRequest({
        requestId: buildIdemKey('pda-pr-gen'),
        templateCode: tplCode,
        bizType: 'bc_barcode',
        bizIds: codes,
        copies: Math.max(1, Math.floor(Number(copies) || 1)),
        terminal: 'Pda',
        isReprint: false,
        records: created.map((b) => ({
          code: b.code,
          materialCode: b.materialCode || effectiveMaterialCode,
          materialName: b.materialName || effectiveMaterialName,
          materialSpec: b.materialSpec || effectiveMaterialSpec || '',
          lotNo: b.lotNo || '',
          qty: b.qty,
          uomName: b.uomName || effectiveUomName || '',
        })),
      });

      const previewItems: PrintableLabelItem[] = created.map((b) => ({
        code: b.code,
        kind: genKind,
        materialCode: b.materialCode || effectiveMaterialCode,
        materialName: b.materialName || effectiveMaterialName,
        materialSpec: b.materialSpec || effectiveMaterialSpec,
        lotNo: b.lotNo,
        qty: b.qty,
        uomName: b.uomName || effectiveUomName,
      }));
      setLabels(previewItems);
      setStatusMessage(`已现场生成 ${created.length} 张${genKind === 'lot' ? '批号码' : '单品码'}并记录打印`);
      onGeneratedBarcodes?.(created);
      onPrinted?.(previewItems, 'generate');
      triggerSystemPrint();
    } catch (err) {
      setError(err instanceof Error ? err.message : '现场生码打标失败');
    } finally {
      setSubmitting(false);
    }
  };

  const handleItemLabelPrint = async () => {
    const code = (effectiveMaterialCode || '').trim();
    if (!code) {
      setError('缺少品号编码，无法打印品号标签');
      return;
    }
    const copyCount = Math.max(1, Math.floor(Number(copies) || 1));
    const qtyVal = Number(totalQty || 1);
    setSubmitting(true);
    setError(null);
    try {
      await pdaApi.submitPrintRequest({
        requestId: buildIdemKey('pda-item-lbl'),
        templateCode: 'bc_item_label',
        bizType: 'md_material',
        bizIds: [code],
        copies: copyCount,
        terminal: 'Pda',
        isReprint: true,
        records: [
          {
            materialCode: code,
            materialName: effectiveMaterialName || code,
            materialSpec: effectiveMaterialSpec || '',
            uomName: effectiveUomName || '',
            qty: Number.isFinite(qtyVal) ? qtyVal : 1,
            lotNo: lotNo.trim() || '无码品号',
          },
        ],
      });

      const item: PrintableLabelItem = {
        code,
        kind: 'item',
        materialCode: code,
        materialName: effectiveMaterialName,
        materialSpec: effectiveMaterialSpec,
        uomName: effectiveUomName,
        qty: Number.isFinite(qtyVal) ? qtyVal : 1,
        lotNo: lotNo.trim() || '无码品号',
      };
      setLabels([item]);
      setStatusMessage(`已登记品号标签打印任务（${copyCount} 份）`);
      onPrinted?.([item], 'item');
      triggerSystemPrint();
    } catch (err) {
      setError(err instanceof Error ? err.message : '品号标签打印请求失败');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label="现场补打标签"
      data-testid="pda-label-print-sheet"
      className="fixed inset-0 z-50 flex flex-col bg-slate-900/75 backdrop-blur-[1px]"
    >
      <style>{`
        @media print {
          body * { visibility: hidden !important; }
          [data-testid="pda-label-print-area"],
          [data-testid="pda-label-print-area"] * { visibility: visible !important; }
          [data-testid="pda-label-print-area"] {
            position: fixed !important;
            inset: 0 !important;
            background: #fff !important;
            padding: 4mm !important;
          }
          .pda-print-label-card {
            page-break-after: always;
            border: 1px solid #0f172a !important;
            width: 80mm !important;
            min-height: 48mm !important;
          }
        }
      `}</style>

      <div className="mt-auto flex max-h-[92vh] w-full flex-col rounded-t-2xl bg-slate-50 shadow-2xl">
        <div className="flex items-center justify-between border-b border-slate-200 bg-white px-4 py-3 rounded-t-2xl">
          <div className="flex items-center gap-2 text-sm font-bold text-slate-900">
            <Printer className="h-4 w-4 text-blue-600" />
            <span>收货口现场补打与打标</span>
          </div>
          <button
            type="button"
            aria-label="关闭打标弹窗"
            onClick={onClose}
            className="flex h-10 w-10 items-center justify-center rounded-lg text-slate-500 hover:bg-slate-100"
          >
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="flex-1 space-y-3 overflow-y-auto p-3.5 text-xs">
          <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1 shadow-xs">
            {(
              [
                ['reprint', '补打已有条码'],
                ['generate', '现场生码打标'],
                ['item', '品号标签打印'],
              ] as const
            ).map(([k, lbl]) => (
              <button
                key={k}
                type="button"
                onClick={() => {
                  setTab(k);
                  setError(null);
                  setStatusMessage(null);
                }}
                className={`h-10 rounded-lg font-bold ${
                  tab === k ? 'bg-blue-600 text-white' : 'bg-slate-100 text-slate-700'
                }`}
              >
                {lbl}
              </button>
            ))}
          </div>

          {tab === 'reprint' ? (
            <div className="space-y-2.5 rounded-xl border border-slate-200 bg-white p-3">
              <div>
                <label className="mb-1 block font-semibold text-slate-700">目标条码编码</label>
                <input
                  type="text"
                  value={targetCode}
                  onChange={(e) => setTargetCode(e.target.value)}
                  placeholder="输入或粘贴 U-/L-/C- 条码号"
                  className="h-10 w-full rounded-lg border border-slate-300 px-2.5 font-mono text-sm"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-slate-700">补打份数</label>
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
                disabled={submitting}
                onClick={() => void handleReprint()}
                className="inline-flex h-11 w-full items-center justify-center gap-1.5 rounded-xl bg-blue-600 font-bold text-white disabled:bg-slate-400"
              >
                <Printer className="h-4 w-4" />
                {submitting ? '正在提交补打...' : '确认补打并预览打印'}
              </button>
            </div>
          ) : null}

          {tab === 'generate' ? (
            <div className="space-y-2.5 rounded-xl border border-slate-200 bg-white p-3">
              {materials.length > 0 ? (
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">物料</label>
                  <select
                    aria-label="生码物料"
                    value={materialId}
                    onChange={(e) => setMaterialId(e.target.value)}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-xs"
                  >
                    <option value="">-- 选择物料 --</option>
                    {materials
                      .filter((m) => m.controlType !== 'item')
                      .map((m) => (
                        <option key={m.id} value={m.id}>
                          {m.code} · {m.name}
                        </option>
                      ))}
                  </select>
                </div>
              ) : effectiveMaterialCode ? (
                <div className="rounded-lg bg-slate-50 p-2 font-semibold text-slate-800">
                  物料：{effectiveMaterialCode} · {effectiveMaterialName}
                </div>
              ) : null}

              <div className="grid grid-cols-2 gap-2">
                <button
                  type="button"
                  onClick={() => setGenKind('lot')}
                  className={`h-10 rounded-lg font-bold ${
                    genKind === 'lot' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
                  }`}
                >
                  批号码
                </button>
                <button
                  type="button"
                  onClick={() => setGenKind('unit')}
                  className={`h-10 rounded-lg font-bold ${
                    genKind === 'unit' ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
                  }`}
                >
                  单品码
                </button>
              </div>

              <div className="grid grid-cols-3 gap-2">
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">批次号</label>
                  <input
                    type="text"
                    value={lotNo}
                    onChange={(e) => setLotNo(e.target.value)}
                    placeholder="LOT-..."
                    className="h-9 w-full rounded-lg border border-slate-300 px-2 text-xs"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">总数量</label>
                  <input
                    type="number"
                    value={totalQty}
                    onChange={(e) => setTotalQty(e.target.value)}
                    className="h-9 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">每包数量</label>
                  <input
                    type="number"
                    value={perPackQty}
                    disabled={genKind === 'unit'}
                    onChange={(e) => setPerPackQty(e.target.value)}
                    className="h-9 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs disabled:bg-slate-100"
                  />
                </div>
              </div>

              <button
                type="button"
                disabled={submitting}
                onClick={() => void handleGenerateAndPrint()}
                className="inline-flex h-11 w-full items-center justify-center gap-1.5 rounded-xl bg-violet-600 font-bold text-white disabled:bg-slate-400"
              >
                <QrCode className="h-4 w-4" />
                {submitting ? '正在生码打标...' : '现场生成条码并打印'}
              </button>
            </div>
          ) : null}

          {tab === 'item' ? (
            <div className="space-y-2.5 rounded-xl border border-slate-200 bg-white p-3">
              {materials.length > 0 ? (
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">选择品号物料</label>
                  <select
                    aria-label="品号物料"
                    value={materialId}
                    onChange={(e) => setMaterialId(e.target.value)}
                    className="h-10 w-full rounded-lg border border-slate-300 bg-white px-2.5 text-xs"
                  >
                    <option value="">-- 选择物料 --</option>
                    {materials.map((m) => (
                      <option key={m.id} value={m.id}>
                        {m.code} · {m.name}
                      </option>
                    ))}
                  </select>
                </div>
              ) : null}
              <div className="grid grid-cols-2 gap-2">
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">标识数量</label>
                  <input
                    type="number"
                    value={totalQty}
                    onChange={(e) => setTotalQty(e.target.value)}
                    className="h-9 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs"
                  />
                </div>
                <div>
                  <label className="mb-1 block font-semibold text-slate-700">打印份数</label>
                  <input
                    type="number"
                    min={1}
                    value={copies}
                    onChange={(e) => setCopies(e.target.value)}
                    className="h-9 w-full rounded-lg border border-slate-300 px-2 font-mono text-xs"
                  />
                </div>
              </div>
              <button
                type="button"
                disabled={submitting}
                onClick={() => void handleItemLabelPrint()}
                className="inline-flex h-11 w-full items-center justify-center gap-1.5 rounded-xl bg-emerald-600 font-bold text-white disabled:bg-slate-400"
              >
                <Printer className="h-4 w-4" />
                {submitting ? '正在提交打印...' : '打印品号物料标签'}
              </button>
            </div>
          ) : null}

          {error ? (
            <div
              role="alert"
              className="rounded-xl border border-red-300 bg-red-50 px-3 py-2 font-semibold text-red-800"
            >
              {error}
            </div>
          ) : null}

          {statusMessage ? (
            <div
              role="status"
              className="rounded-xl border border-emerald-300 bg-emerald-50 px-3 py-2 font-semibold text-emerald-900"
            >
              {statusMessage}
            </div>
          ) : null}

          {labels.length > 0 ? (
            <div data-testid="pda-label-print-area" className="space-y-2.5">
              <div className="flex items-center justify-between">
                <span className="font-bold text-slate-700">
                  标签预览 80×50mm（共 {labels.length} 张）
                </span>
                <button
                  type="button"
                  onClick={triggerSystemPrint}
                  className="inline-flex min-h-10 items-center gap-1 rounded-lg bg-slate-900 px-3.5 py-2 text-xs font-bold text-white"
                >
                  <RefreshCw className="h-3.5 w-3.5" />
                  再次调起打印
                </button>
              </div>
              {labels.map((lbl, idx) => (
                <div
                  key={`${lbl.code}-${idx}`}
                  className="pda-print-label-card space-y-1.5 rounded-xl border border-slate-400 bg-white p-3 text-slate-900 shadow-xs"
                >
                  <div className="flex items-start justify-between gap-2">
                    <div className="min-w-0">
                      <div className="truncate text-sm font-extrabold">
                        {lbl.materialName || lbl.materialCode || '物料标签'}
                      </div>
                      <div className="text-[11px] text-slate-600">
                        品号：{lbl.materialCode || '-'}
                        {lbl.materialSpec ? ` · ${lbl.materialSpec}` : ''}
                      </div>
                    </div>
                    <span className="shrink-0 rounded bg-slate-900 px-1.5 py-0.5 text-[10px] font-bold text-white">
                      {lbl.kind === 'lot'
                        ? '批号码'
                        : lbl.kind === 'item'
                          ? '品号标'
                          : '单品码'}
                    </span>
                  </div>
                  <div className="flex items-center justify-between text-[11px] text-slate-700">
                    <span>批号：{lbl.lotNo || '无'}</span>
                    <span>
                      数量：<strong className="tabular-nums">{lbl.qty ?? '-'}</strong>{' '}
                      {lbl.uomName || ''}
                    </span>
                  </div>
                  <SvgBarcode value={lbl.code} />
                </div>
              ))}
            </div>
          ) : null}
        </div>
      </div>
    </div>
  );
}
