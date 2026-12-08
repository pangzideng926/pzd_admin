import { BottomSheet } from './BottomSheet';
import { Btn } from './ActionBar';

export interface LotOption {
  id: string;
  lotNo: string;
  qtyLabel: string;
  locationLabel?: string;
  reserved?: boolean;
  defaultWarehouse?: boolean;
}

export function LotSheet({
  open,
  title = '批号',
  lots,
  selectedId,
  onSelect,
  onClose,
  onConfirm,
  testId = 'lot-sheet',
}: {
  open: boolean;
  title?: string;
  lots: LotOption[];
  selectedId?: string | null;
  onSelect: (id: string) => void;
  onClose: () => void;
  onConfirm: () => void;
  testId?: string;
}) {
  return (
    <BottomSheet
      open={open}
      title={title}
      onClose={onClose}
      testId={testId}
      footer={
        <div className="flex gap-2.5">
          <Btn onClick={onClose}>关闭</Btn>
          <Btn tone="primary" disabled={!selectedId} onClick={onConfirm}>
            确定
          </Btn>
        </div>
      }
    >
      <div>
        {lots.length === 0 ? <div className="px-3.5 py-6 text-center text-sm text-pda-muted">无可用批号</div> : null}
        {lots.map((lot) => {
          const active = lot.id === selectedId;
          return (
            <button
              key={lot.id}
              type="button"
              onClick={() => onSelect(lot.id)}
              className={`flex w-full items-start justify-between gap-2 border-t border-[#f0f0f0] px-3.5 py-2.5 text-left ${active ? 'bg-pda-primary-soft' : 'bg-white'}`}
            >
              <div>
                <div className="text-[15px] font-semibold">{lot.lotNo}</div>
                {lot.locationLabel ? <div className="text-[13px] text-pda-muted">{lot.locationLabel}</div> : null}
                <div className="mt-1 flex gap-1">
                  {lot.reserved ? (
                    <span className="rounded bg-[#fff4e5] px-1.5 text-xs leading-5 text-[#9a5b00]">预留</span>
                  ) : null}
                  {lot.defaultWarehouse ? (
                    <span className="rounded bg-pda-primary-soft px-1.5 text-xs leading-5 text-pda-primary">默认</span>
                  ) : null}
                </div>
              </div>
              <span className="text-[13px] text-pda-body">{lot.qtyLabel}</span>
            </button>
          );
        })}
      </div>
    </BottomSheet>
  );
}
