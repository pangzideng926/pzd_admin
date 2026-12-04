import type { ReactNode } from 'react';

export function BottomSheet({
  open,
  title,
  onClose,
  children,
  footer,
  testId,
}: {
  open: boolean;
  title: string;
  onClose: () => void;
  children: ReactNode;
  footer?: ReactNode;
  testId?: string;
}) {
  if (!open) {
    return null;
  }
  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/45" role="presentation">
      <div
        role="dialog"
        aria-modal="true"
        aria-label={title}
        data-testid={testId}
        className="flex max-h-[82dvh] w-full max-w-[440px] flex-col rounded-t-[14px] bg-white"
      >
        <div className="relative py-3.5 text-center text-[17px] font-medium">
          {title}
          <button
            type="button"
            aria-label="关闭"
            onClick={onClose}
            className="absolute top-2.5 right-4 text-xl text-pda-muted"
          >
            ×
          </button>
        </div>
        <div className="min-h-0 flex-1 overflow-y-auto">{children}</div>
        {footer ? <div className="border-t border-[#eee] p-3">{footer}</div> : null}
      </div>
    </div>
  );
}

export function SheetSearch({
  value,
  onChange,
  placeholder,
  onSearch,
}: {
  value: string;
  onChange: (value: string) => void;
  placeholder: string;
  onSearch?: () => void;
}) {
  return (
    <div className="flex gap-2 px-3.5 pb-2.5">
      <input
        value={value}
        onChange={(event) => onChange(event.target.value)}
        placeholder={placeholder}
        className="h-[38px] flex-1 rounded-[19px] bg-pda-card px-3 text-sm outline-none"
      />
      {onSearch ? (
        <button type="button" onClick={onSearch} className="h-[38px] rounded-pda bg-pda-primary px-3.5 text-white">
          搜索
        </button>
      ) : null}
    </div>
  );
}

