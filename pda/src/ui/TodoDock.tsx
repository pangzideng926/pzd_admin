import { useState } from 'react';
import { DocPickerSheet, type PickerDoc } from './DocPickerSheet';

/** 选单入口：标题留在页面上，单据列表放进底部弹层。 */
export function TodoDock({
  title,
  docs,
  selectedId,
  onSelect,
  onRefresh,
  emptyText = '暂无单据',
}: {
  title: string;
  docs: PickerDoc[];
  selectedId?: string | null;
  onSelect: (id: string) => void;
  onRefresh?: () => void;
  emptyText?: string;
}) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <div className="mx-3.5 flex h-11 items-center justify-between gap-2 text-sm">
        <span className="min-w-0 truncate font-semibold">{title}</span>
        <div className="flex shrink-0 items-center gap-1">
          {onRefresh ? (
            <button type="button" className="h-8 px-2 text-pda-primary" onClick={onRefresh}>
              刷新
            </button>
          ) : null}
          <button
            type="button"
            className="h-8 rounded-pda bg-pda-card px-3 text-pda-primary"
            onClick={() => setOpen(true)}
          >
            选择单据
          </button>
        </div>
      </div>
      {docs.length === 0 ? <div className="sr-only">{emptyText}</div> : null}
      <DocPickerSheet
        open={open}
        docs={docs}
        selectedIds={selectedId ? [selectedId] : []}
        onClose={() => setOpen(false)}
        onConfirm={(ids) => {
          const id = ids[0];
          if (id) onSelect(id);
        }}
      />
    </>
  );
}
