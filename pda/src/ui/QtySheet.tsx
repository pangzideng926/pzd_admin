import { useState } from 'react';
import { BottomSheet } from './BottomSheet';
import { Btn } from './ActionBar';

function QtyEditor({
  qty,
  max,
  precision,
  unit,
  title,
  onClose,
  onConfirm,
}: {
  qty: number;
  max?: number | null;
  precision: number;
  unit?: string;
  title: string;
  onClose: () => void;
  onConfirm: (qty: number) => void;
}) {
  const [value, setValue] = useState(qty);
  const step = precision > 0 ? 1 / 10 ** precision : 1;
  const over = typeof max === 'number' && value > max + 1e-9;
  const rounded = Number(value.toFixed(Math.min(precision, 6)));

  return (
    <BottomSheet
      open
      title={title}
      onClose={onClose}
      testId="qty-sheet"
      footer={
        <div className="flex gap-2.5">
          <Btn onClick={onClose}>关闭</Btn>
          <Btn tone="primary" disabled={over || rounded <= 0} onClick={() => onConfirm(rounded)}>
            确定
          </Btn>
        </div>
      }
    >
      <div className="flex items-center justify-center px-3.5 py-2">
        <button
          type="button"
          className="flex h-[52px] w-14 items-center justify-center border border-pda-border text-[22px] text-pda-body"
          onClick={() => setValue((prev) => Math.max(0, Number((prev - step).toFixed(6))))}
        >
          −
        </button>
        <div
          className={
            over
              ? 'flex h-[52px] w-[150px] items-center justify-center border-y border-pda-border text-[28px] font-bold text-pda-danger'
              : 'flex h-[52px] w-[150px] items-center justify-center border-y border-pda-border text-[28px] font-bold'
          }
        >
          {rounded}
          {unit ? <span className="ml-1 text-sm font-normal text-pda-muted">{unit}</span> : null}
        </div>
        <button
          type="button"
          className="flex h-[52px] w-14 items-center justify-center border border-pda-border text-[22px] text-pda-body"
          onClick={() => setValue((prev) => Number((prev + step).toFixed(6)))}
        >
          +
        </button>
      </div>
      <div className="flex gap-2 px-3.5 pb-2">
        {[
          { label: '全部', apply: () => setValue(typeof max === 'number' ? max : rounded) },
          { label: '剩余', apply: () => setValue(typeof max === 'number' ? max : rounded) },
          { label: '清零', apply: () => setValue(0) },
        ].map((item) => (
          <button
            key={item.label}
            type="button"
            onClick={item.apply}
            className="h-[34px] flex-1 rounded-pda border border-pda-border text-sm text-pda-body"
          >
            {item.label}
          </button>
        ))}
      </div>
      {over ? <div className="px-3.5 pb-3 text-center text-sm text-pda-danger">超出剩余 {max}</div> : null}
    </BottomSheet>
  );
}

export function QtySheet({
  open,
  title = '数量',
  qty,
  max,
  precision = 0,
  unit,
  onClose,
  onConfirm,
}: {
  open: boolean;
  title?: string;
  qty: number;
  max?: number | null;
  precision?: number;
  unit?: string;
  onClose: () => void;
  onConfirm: (qty: number) => void;
}) {
  if (!open) {
    return null;
  }
  return (
    <QtyEditor
      key={`${qty}-${max ?? ''}`}
      qty={qty}
      max={max}
      precision={precision}
      unit={unit}
      title={title}
      onClose={onClose}
      onConfirm={onConfirm}
    />
  );
}
