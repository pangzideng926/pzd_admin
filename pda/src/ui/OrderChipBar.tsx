export function OrderChipBar({
  docNos,
  onRemove,
}: {
  docNos: string[];
  onRemove?: (docNo: string) => void;
}) {
  if (docNos.length === 0) {
    return null;
  }
  return (
    <div className="flex flex-wrap gap-2 px-3.5 pb-2">
      {docNos.map((docNo) => (
        <span
          key={docNo}
          className="inline-flex items-center gap-1.5 rounded-2xl border border-[#bcd5f6] bg-[#eef4fd] py-0.5 pr-1.5 pl-3 text-[13px] font-semibold text-pda-primary"
        >
          {docNo}
          {onRemove ? (
            <button
              type="button"
              aria-label={`移除 ${docNo}`}
              onClick={() => onRemove(docNo)}
              className="inline-flex h-[18px] w-[18px] items-center justify-center rounded-full bg-[#d6e4f8] text-xs"
            >
              ×
            </button>
          ) : null}
        </span>
      ))}
    </div>
  );
}
