import { useMemo, useState } from 'react';
import { BottomSheet, SheetSearch } from './BottomSheet';
import { Btn } from './ActionBar';

export interface PickerDoc {
  id: string;
  docNo: string;
  subtitle?: string;
  extra?: string;
}

export function DocPickerSheet({
  open,
  docs,
  selectedIds,
  onClose,
  onConfirm,
  sources,
  source,
  onSource,
}: {
  open: boolean;
  docs: PickerDoc[];
  selectedIds: string[];
  onClose: () => void;
  onConfirm: (ids: string[]) => void;
  sources?: Array<{ key: string; label: string }>;
  source?: string;
  onSource?: (key: string) => void;
}) {
  const [keyword, setKeyword] = useState('');
  const [picked, setPicked] = useState<string[]>(selectedIds);

  const filtered = useMemo(() => {
    const q = keyword.trim().toLowerCase();
    const list = q
      ? docs.filter((doc) => `${doc.docNo} ${doc.subtitle ?? ''}`.toLowerCase().includes(q))
      : docs;
    return [...list].reverse();
  }, [docs, keyword]);

  return (
    <BottomSheet
      open={open}
      title="选择单据"
      onClose={onClose}
      testId="doc-picker-sheet"
      footer={
        <div className="flex gap-2.5">
          <Btn onClick={onClose}>关闭</Btn>
          <Btn
            tone="primary"
            onClick={() => {
              onConfirm(picked);
              onClose();
            }}
          >
            确定{picked.length > 0 ? ` (${picked.length})` : ''}
          </Btn>
        </div>
      }
    >
      <SheetSearch value={keyword} onChange={setKeyword} placeholder="单号" />
      {sources && sources.length > 0 ? (
        <div className="mx-3.5 mb-2 flex rounded-pda bg-pda-card p-[3px]">
          {sources.map((item) => (
            <button
              key={item.key}
              type="button"
              onClick={() => onSource?.(item.key)}
              className={`h-[30px] flex-1 rounded-[5px] text-sm ${source === item.key ? 'bg-white font-bold text-pda-primary shadow-sm' : 'text-pda-body'}`}
            >
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
      {filtered.map((doc) => {
        const on = picked.includes(doc.id);
        return (
          <button
            key={doc.id}
            type="button"
            onClick={() =>
              setPicked((prev) => (prev.includes(doc.id) ? prev.filter((id) => id !== doc.id) : [...prev, doc.id]))
            }
            className="w-full border-t border-[#f0f0f0] px-3.5 py-2.5 text-left"
          >
            <div className="flex items-center justify-between">
              <b className="text-[15px]">{doc.docNo}</b>
              <span className="text-[13px] text-pda-primary">{on ? '已选' : '选择'}</span>
            </div>
            <div className="flex justify-between text-[13px] text-pda-muted">
              <span>{doc.subtitle}</span>
              <span>{doc.extra}</span>
            </div>
          </button>
        );
      })}
    </BottomSheet>
  );
}
