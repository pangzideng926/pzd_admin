import { Printer } from 'lucide-react';
import { useEffect, useState } from 'react';
import { PdaLabelPrintSheet } from '@/components/PdaLabelPrintSheet';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { BcBarcodeDto, LookupMaterialDto } from '@/core/pdaTypes';

type BarcodeTab = 'generate' | 'reprint' | 'split' | 'merge';

export default function BarcodeWorkPage() {
  const [tab, setTab] = useState<BarcodeTab>('generate');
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
  const [printSheetOpen, setPrintSheetOpen] = useState(false);

  const submitState = usePdaSubmit({ actionLabel: '条码现场作业' });

  useEffect(() => {
    pdaApi
      .lookupMaterials()
      .then((list) => {
        if (Array.isArray(list)) setMaterials(list);
      })
      .catch(() => setMaterials([]));
  }, []);

  const scanner = usePdaScanner({
    refocusKey: tab,
    onScan: (value) => {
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
    },
  });

  const handleSubmit = () => {
    if (tab === 'generate') {
      if (!materialId) {
        scanner.setErrorFeedback('请选择物料');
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

    if (!targetCode.trim()) {
      scanner.setErrorFeedback('请先扫描或输入目标条码');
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
      scanner.setErrorFeedback('请至少再扫描 1 个待合并源条码');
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

  return (
    <PdaShell title="条码现场作业">
      <div className="grid grid-cols-4 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['generate', '现场生成'],
            ['reprint', '补打'],
            ['split', '拆分'],
            ['merge', '合并'],
          ] as const
        ).map(([t, label]) => (
          <button
            key={t}
            type="button"
            onClick={() => {
              setTab(t);
              scanner.clearFeedback();
            }}
            className={`h-10 rounded-lg text-xs font-bold ${
              tab === t ? 'bg-violet-600 text-white' : 'bg-slate-100 text-slate-700'
            }`}
          >
            {label}
          </button>
        ))}
      </div>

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
                  onClick={() => setPrintSheetOpen(true)}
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
                  onClick={() => setPrintSheetOpen(true)}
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
        initialTab={tab === 'generate' ? 'generate' : 'reprint'}
        initialCode={targetCode}
        initialMaterialId={materialId}
        initialLotNo={lotNo}
        initialQty={Number(totalQty || 1)}
        defaultGenerateKind={kind}
        materials={materials}
        onPrinted={(items) =>
          scanner.setSuccessFeedback(`已提交打印任务（${items.length} 张标签）`)
        }
      />
    </PdaShell>
  );
}
