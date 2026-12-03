import type { BadgeProps } from '@/components/ui/badge';
import {
  createIdempotencyKey,
  formatDate,
  formatDateTime,
  formatQty,
} from '@/features/barcode/utils';

export { createIdempotencyKey, formatDate, formatDateTime, formatQty };

export const INVENTORY_PERMISSIONS = {
  BalanceSelect: 'inv:balance:select',
  LedgerSelect: 'inv:ledger:select',
  LockSelect: 'inv:lock:select',
  LockUpdate: 'inv:lock:update',
  FifoSelect: 'inv:fifo:select',
  FifoExport: 'inv:fifo:export',
  CheckSelect: 'inv:check:select',
  CheckRun: 'inv:check:other',
  TraceSelect: 'inv:trace:select',
} as const;

export const INVENTORY_DIRECTION_META: Record<
  string,
  { label: string; sign: '+' | '-'; variant: BadgeProps['variant']; textClass: string }
> = {
  in: {
    label: '入库',
    sign: '+',
    variant: 'success',
    textClass: 'text-emerald-600 dark:text-emerald-400',
  },
  out: {
    label: '出库',
    sign: '-',
    variant: 'warning',
    textClass: 'text-amber-600 dark:text-amber-400',
  },
};

export const INVENTORY_CHANGE_TYPE_OPTIONS: Array<{
  value: string;
  label: string;
  direction: 'in' | 'out';
}> = [
  { value: 'purchase_inbound', label: '采购入库', direction: 'in' },
  { value: 'temp_receive_inbound', label: '暂收入库', direction: 'in' },
  { value: 'inspect_inbound', label: '检验入库', direction: 'in' },
  { value: 'purchase_return_outbound', label: '采购退货出库', direction: 'out' },
  { value: 'sales_outbound', label: '销售出库', direction: 'out' },
  { value: 'sales_return_inbound', label: '销售退货入库', direction: 'in' },
  { value: 'other_inbound', label: '其他入库', direction: 'in' },
  { value: 'other_outbound', label: '其他出库', direction: 'out' },
  { value: 'scrap_outbound', label: '报废出库', direction: 'out' },
  { value: 'scrap_transfer_in', label: '报废转入', direction: 'in' },
  { value: 'move_out', label: '移库移出', direction: 'out' },
  { value: 'move_in', label: '移库移入', direction: 'in' },
  { value: 'transfer_out', label: '调拨出库', direction: 'out' },
  { value: 'transfer_in', label: '调拨入库', direction: 'in' },
  { value: 'stocktake_gain', label: '盘盈', direction: 'in' },
  { value: 'stocktake_loss', label: '盘亏', direction: 'out' },
];

export const INVENTORY_CHANGE_TYPE_LABELS: Record<string, string> =
  Object.fromEntries(
    INVENTORY_CHANGE_TYPE_OPTIONS.map((item) => [item.value, item.label]),
  );

export const INVENTORY_LOCK_REASON_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  qc_pending: { label: '质量待检', variant: 'warning' },
  qc_unqualified: { label: '质量不合格', variant: 'destructive' },
  admin_freeze: { label: '管理冻结', variant: 'indigo' },
  other: { label: '其他原因', variant: 'secondary' },
};

export const INVENTORY_LOCK_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  active: { label: '生效中', variant: 'warning' },
  partial: { label: '部分释放', variant: 'info' },
  released: { label: '已释放', variant: 'success' },
};

export const INVENTORY_RESERVATION_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  active: { label: '生效中', variant: 'warning' },
  consumed: { label: '已消耗', variant: 'success' },
  released: { label: '已释放', variant: 'secondary' },
  expired: { label: '已过期', variant: 'destructive' },
};

export const INVENTORY_FIFO_LEVEL_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  none: { label: '不管控', variant: 'secondary' },
  warn: { label: '提醒级', variant: 'warning' },
  strict: { label: '管控级', variant: 'destructive' },
  strict_by_day: { label: '管控按天', variant: 'indigo' },
};

export const INVENTORY_CHECK_RULE_META: Record<
  string,
  { code: string; title: string; description: string }
> = {
  'C-01': {
    code: 'C-01',
    title: '条码与在库核对',
    description: '单品/批号物料“正常且在库”条码汇总 = inv_balance.OnHand',
  },
  'C-02': {
    code: 'C-02',
    title: '流水累计核对',
    description: '按维度累计入库流水 − 出库流水 = inv_balance.OnHand',
  },
  'C-03': {
    code: 'C-03',
    title: '账面非负与锁定/预留约束',
    description: 'OnHand ≥ 0、Locked ≥ 0、Reserved ≥ 0 且 Locked + Reserved ≤ OnHand',
  },
  'C-04': {
    code: 'C-04',
    title: '在途与调拨核对',
    description: '在途记录合计 = 未确认的调拨出库数量合计',
  },
  'C-05': {
    code: 'C-05',
    title: '库存预留守恒核对',
    description: 'inv_balance.reserved = 有效预留剩余量之和',
  },
};

export const INVENTORY_CHECK_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  pass: { label: '一致', variant: 'success' },
  mismatch: { label: '不一致', variant: 'destructive' },
};

export const INVENTORY_TRACE_NODE_TYPE_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  material: { label: '物料', variant: 'info' },
  lot: { label: '批次', variant: 'indigo' },
  barcode: { label: '条码', variant: 'purple' },
  inbound: { label: '入库单', variant: 'success' },
  outbound: { label: '出库/发货单', variant: 'warning' },
  document: { label: '业务单据', variant: 'secondary' },
  source: { label: '来源单据', variant: 'secondary' },
  supplier: { label: '供应商', variant: 'outline' },
  customer: { label: '客户', variant: 'outline' },
  ledger: { label: '库存流水', variant: 'info' },
};

export interface SkippedLotItem {
  lotNo?: string;
  locationCode?: string;
  warehouseName?: string;
  availableQty?: number;
  qty?: number;
  firstInDate?: string;
}

export function parseSkippedLots(raw?: string | null): SkippedLotItem[] {
  if (!raw || !raw.trim()) {
    return [];
  }
  try {
    const parsed = JSON.parse(raw);
    if (Array.isArray(parsed)) {
      return parsed.map((item) => {
        if (typeof item === 'string') {
          return { lotNo: item };
        }
        if (item && typeof item === 'object') {
          const rec = item as Record<string, unknown>;
          return {
            lotNo:
              typeof rec.lotNo === 'string'
                ? rec.lotNo
                : typeof rec.LotNo === 'string'
                  ? rec.LotNo
                  : undefined,
            locationCode:
              typeof rec.locationCode === 'string'
                ? rec.locationCode
                : typeof rec.LocationCode === 'string'
                  ? rec.LocationCode
                  : undefined,
            availableQty:
              typeof rec.availableQty === 'number'
                ? rec.availableQty
                : typeof rec.AvailableQty === 'number'
                  ? rec.AvailableQty
                  : undefined,
            qty:
              typeof rec.qty === 'number'
                ? rec.qty
                : typeof rec.Qty === 'number'
                  ? rec.Qty
                  : undefined,
            firstInDate:
              typeof rec.firstInDate === 'string'
                ? rec.firstInDate
                : typeof rec.FirstInDate === 'string'
                  ? rec.FirstInDate
                  : undefined,
          };
        }
        return {};
      });
    }
    return [];
  } catch {
    return [{ lotNo: raw }];
  }
}

export function triggerInventoryFileDownload(blob: Blob, filename: string): void {
  const url = URL.createObjectURL(blob);
  try {
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = filename;
    anchor.style.display = 'none';
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
  } finally {
    URL.revokeObjectURL(url);
  }
}
