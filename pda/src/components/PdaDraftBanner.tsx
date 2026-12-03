import { History, Trash2, X } from 'lucide-react';

interface PdaDraftBannerProps {
  visible: boolean;
  onClear: () => void;
  onDismiss?: () => void;
}

export function PdaDraftBanner({ visible, onClear, onDismiss }: PdaDraftBannerProps) {
  if (!visible) {
    return null;
  }

  return (
    <div
      role="status"
      data-testid="pda-draft-restored-banner"
      className="flex items-center justify-between gap-2 rounded-xl border border-amber-300 bg-amber-50 px-3 py-2 text-xs text-amber-950"
    >
      <div className="flex min-w-0 items-center gap-1.5 font-medium">
        <History className="h-4 w-4 shrink-0 text-amber-600" />
        <span className="truncate">已恢复上次未提交的作业草稿</span>
      </div>
      <div className="flex shrink-0 items-center gap-1.5">
        <button
          type="button"
          onClick={onClear}
          className="inline-flex min-h-8 items-center gap-1 rounded-md border border-amber-400 bg-white px-2.5 py-1 text-[11px] font-bold text-amber-900 active:bg-amber-100"
        >
          <Trash2 className="h-3 w-3" />
          清空草稿
        </button>
        {onDismiss ? (
          <button
            type="button"
            aria-label="关闭草稿提示"
            onClick={onDismiss}
            className="inline-flex h-8 w-8 items-center justify-center rounded-md text-amber-700 hover:bg-amber-100"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        ) : null}
      </div>
    </div>
  );
}
