import { useState } from 'react';
import { Check } from 'lucide-react';
import { PdaScanBar } from '@/components/PdaScanBar';
import { PdaShell } from '@/components/PdaShell';
import { PdaSubmitFooter } from '@/components/PdaSubmitFooter';
import { DocCard } from '@/ui/DocCard';
import { FormCell } from '@/ui/FormCells';
import { pdaApi } from '@/core/pdaHttp';
import { formatContainerStatusLabel } from '@/core/pdaLabels';
import { usePdaScanner } from '@/core/pdaScanner';
import { usePdaSubmit } from '@/core/pdaSubmitGuard';
import type { ContainerDetailDto } from '@/core/pdaTypes';

type ContainerTab = 'pack' | 'unpack' | 'transfer';

export default function ContainerWorkPage({
  lockedTab,
  title = '容器装拆转箱',
  pageKey = 'work-container',
}: {
  lockedTab?: ContainerTab;
  title?: string;
  pageKey?: string;
} = {}) {
  const [tab, setTab] = useState<ContainerTab>(lockedTab ?? 'pack');
  const [containerCode, setContainerCode] = useState('');
  const [containerDetail, setContainerDetail] = useState<ContainerDetailDto | null>(null);
  const [toContainerCode, setToContainerCode] = useState('');
  const [targetCodes, setTargetCodes] = useState<string[]>([]);
  const [allFlag, setAllFlag] = useState(false);

  const submitState = usePdaSubmit({ actionLabel: '容器作业提交' });

  const loadContainer = async (code: string) => {
    try {
      const detail = await pdaApi.getContainerDetail(code);
      setContainerDetail(detail);
      setContainerCode(detail.container.code);
      scanner.setSuccessFeedback(
        `已锁定容器 ${detail.container.code}`,
        `当前条码数：${detail.container.totalBarcodeCount}，总数量：${detail.container.totalQty}`,
      );
    } catch (err) {
      scanner.setErrorFeedback(err instanceof Error ? err.message : '查询容器失败', {
        category: 'submit',
      });
    }
  };

  const scanner = usePdaScanner({
    refocusKey: tab,
    onScan: async (value) => {
      if (!containerCode) {
        await loadContainer(value);
        return;
      }

      if (tab === 'transfer' && !toContainerCode && value !== containerCode) {
        setToContainerCode(value);
        scanner.setSuccessFeedback(`已设定目标容器 ${value}`);
        return;
      }

      if (targetCodes.includes(value)) {
        scanner.setErrorFeedback(`编码「${value}」已在待操作列表中`);
        return;
      }
      setTargetCodes((prev) => [...prev, value]);
      scanner.setSuccessFeedback(`已加入对象 ${value}`);
    },
  });

  const handleSubmit = () => {
    if (!containerCode.trim()) {
      scanner.setErrorFeedback('请先扫描源容器码', { category: 'validation' });
      return;
    }

    if (tab === 'pack') {
      if (targetCodes.length === 0) {
        scanner.setErrorFeedback('请扫描要装入的条码或子容器', { category: 'validation' });
        return;
      }
      void submitState.submit(async (key) => {
        const res = await pdaApi.packContainer(
          containerCode.trim(),
          { targetCodes },
          key,
        );
        setTargetCodes([]);
        await loadContainer(containerCode.trim());
        return res;
      }, `容器装箱 (${containerCode})`);
      return;
    }

    if (tab === 'unpack') {
      if (!allFlag && targetCodes.length === 0) {
        scanner.setErrorFeedback('请选择或扫描待拆出明细，或勾选整箱拆出', { category: 'validation' });
        return;
      }
      void submitState.submit(async (key) => {
        const res = await pdaApi.unpackContainer(
          containerCode.trim(),
          { targetCodes: allFlag ? undefined : targetCodes, unpackAll: allFlag },
          key,
        );
        setTargetCodes([]);
        await loadContainer(containerCode.trim());
        return res;
      }, `容器拆箱 (${containerCode})`);
      return;
    }

    if (!toContainerCode.trim()) {
      scanner.setErrorFeedback('请扫描或输入目标容器码', { category: 'validation' });
      return;
    }
    if (!allFlag && targetCodes.length === 0) {
      scanner.setErrorFeedback('请扫描待转移明细，或勾选整箱转移', { category: 'validation' });
      return;
    }
    void submitState.submit(async (key) => {
      const res = await pdaApi.transferContainer(
        containerCode.trim(),
        {
          toContainerCode: toContainerCode.trim(),
          targetCodes: allFlag ? undefined : targetCodes,
          transferAll: allFlag,
        },
        key,
      );
      setTargetCodes([]);
      await loadContainer(containerCode.trim());
      return res;
    }, `容器转箱 (${containerCode} → ${toContainerCode})`);
  };

  return (
    <PdaShell title={title} pageKey={pageKey}>
      {lockedTab ? null : (
      <div className="grid grid-cols-3 gap-1.5 rounded-xl bg-white p-1.5 shadow-xs">
        {(
          [
            ['pack', '容器装箱'],
            ['unpack', '容器拆箱'],
            ['transfer', '容器转箱'],
          ] as const
        ).map(([t, label]) => (
          <button
            key={t}
            type="button"
            onClick={() => {
              setTab(t);
              setTargetCodes([]);
              setAllFlag(false);
            }}
            className={`h-10 rounded-lg text-xs font-bold ${
              tab === t ? 'bg-cyan-700 text-white' : 'bg-slate-100 text-slate-700'
            }`}
          >
            {label}
          </button>
        ))}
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
        feedback={scanner.feedback}
        errorOverlay={scanner.errorOverlay}
        onDismissErrorOverlay={scanner.dismissErrorOverlay}
        placeholder={
          !containerCode
            ? '先扫描源容器码'
            : tab === 'transfer' && !toContainerCode
              ? '扫描目标容器码，或直接扫待转条码'
              : '扫描条码或子容器码'
        }
      />

      <div>
        <FormCell label="源容器" required>
          <div className="flex items-center gap-2">
            <input
              type="text"
              aria-label="源容器码"
              value={containerCode}
              onChange={(e) => setContainerCode(e.target.value)}
              className="h-10 min-w-0 flex-1 bg-transparent font-mono text-sm outline-none"
            />
            <button
              type="button"
              onClick={() => containerCode.trim() && void loadContainer(containerCode.trim())}
              className="h-8 rounded-pda bg-pda-primary px-3 text-sm text-white"
            >
              加载
            </button>
          </div>
        </FormCell>

        {tab === 'transfer' ? (
          <FormCell label="目标容器" required>
            <input
              type="text"
              aria-label="目标容器码"
              value={toContainerCode}
              onChange={(e) => setToContainerCode(e.target.value)}
              className="h-10 w-full bg-transparent font-mono text-sm outline-none"
            />
          </FormCell>
        ) : null}

        {tab !== 'pack' ? (
          <button
            type="button"
            role="checkbox"
            aria-checked={allFlag}
            onClick={() => setAllFlag((prev) => !prev)}
            className={`flex min-h-11 w-full cursor-pointer items-center gap-2.5 rounded-lg border px-3 py-2 text-left font-semibold transition ${
              allFlag
                ? 'border-cyan-600 bg-cyan-50 text-cyan-950'
                : 'border-slate-200 bg-slate-50 text-slate-700'
            }`}
          >
            <span
              aria-hidden="true"
              className={`inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md border ${
                allFlag
                  ? 'border-cyan-600 bg-cyan-600 text-white'
                  : 'border-slate-300 bg-white text-transparent'
              }`}
            >
              <Check className="h-4 w-4 stroke-[3]" />
            </span>
            <span>{tab === 'unpack' ? '整箱全部拆出' : '整箱全部转移'}</span>
          </button>
        ) : null}

        {containerDetail ? (
          <>
            <span className="sr-only">容器：{containerDetail.container.code}</span>
            <DocCard
              title={containerDetail.container.code}
              itemNo={formatContainerStatusLabel(containerDetail.container.status)}
              stats={[
                { label: '内容', value: String(containerDetail.items.length) },
                { label: '条码', value: String(containerDetail.expandedBarcodes.length), tone: 'highlight' },
              ]}
            />
          </>
        ) : null}

        {targetCodes.length > 0 ? (
          <div className="flex flex-wrap gap-1.5">
            {targetCodes.map((c) => (
              <button
                key={c}
                type="button"
                onClick={() => setTargetCodes((prev) => prev.filter((x) => x !== c))}
                className="min-h-9 rounded-md bg-cyan-100 px-2.5 py-1.5 font-mono text-xs font-semibold text-cyan-900"
              >
                {c} ×
              </button>
            ))}
          </div>
        ) : null}
      </div>

      <PdaSubmitFooter
        label={tab === 'pack' ? '确认装箱' : tab === 'unpack' ? '确认拆箱' : '确认转箱'}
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
    </PdaShell>
  );
}
