import type { PageAction } from '@/shared/lowcode';
import type { RuntimeRecord } from '../api';
import type { RuntimeActionExecuteRequest } from './runtimeApi';

export const QTY_EPSILON = 1e-9;

/** 仓间调拨「调入确认」专用操作识别（inv_transfer 的 execute 业务动作） */
export function isTransferConfirmAction(
  pageCode: string,
  action: Pick<PageAction, 'code' | 'handler'>,
): boolean {
  return (
    pageCode === 'inv_transfer' &&
    action.code === 'execute' &&
    action.handler === 'execute'
  );
}

export interface TransferConfirmLine {
  id: string;
  rowNo: number;
  materialId: string;
  uomId: string;
  qty: number;
  outQty: number;
  inQty: number;
  remainingQty: number;
  toWarehouseId: string;
  defaultToLocationId: string;
  lotNo: string;
  remark: string;
}

export interface TransferConfirmLineDraft {
  qty: string;
  /** 空字符串表示不覆盖，仍按行目标库位/调入仓默认库位入库 */
  locationId: string;
  locationLabel?: string;
}

export type TransferConfirmLineDrafts = Record<
  string,
  TransferConfirmLineDraft
>;

export interface TransferConfirmValidation {
  request: RuntimeActionExecuteRequest | null;
  formError: string | null;
  lineErrors: Record<string, string>;
  requiresReason: boolean;
  confirmLineCount: number;
  totalConfirmQty: number;
  totalRemainingQty: number;
  remainingAfterQty: number;
}

function readQty(value: unknown): number {
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === 'string' && value.trim()) {
    const parsed = Number(value.trim());
    return Number.isFinite(parsed) ? parsed : 0;
  }
  return 0;
}

/** 雪花/长整型 ID 只允许字符串化，禁止经 Number 中转造成精度丢失。 */
export function readId(value: unknown): string {
  if (value === null || value === undefined) {
    return '';
  }
  return String(value);
}

export function readText(value: unknown): string {
  return typeof value === 'string' ? value : '';
}

export function formatQty(value: number): string {
  if (!Number.isFinite(value)) {
    return '0';
  }
  return Number(value.toFixed(6)).toString();
}

/** 从 GET /lc/inv_transfer/{id} 的 lines 提取可调（在途）行信息。 */
export function extractTransferConfirmLines(
  record: RuntimeRecord,
): TransferConfirmLine[] {
  const headerToWarehouseId = readId(record.to_warehouse_id);
  const rawLines = Array.isArray(record.lines) ? record.lines : [];

  return rawLines
    .filter((row): row is RuntimeRecord =>
      Boolean(row && typeof row === 'object' && !Array.isArray(row)),
    )
    .map((row, index) => {
      const outQty = readQty(row.out_qty);
      const inQty = readQty(row.in_qty);
      return {
        id: readId(row.id),
        rowNo: Math.trunc(readQty(row.sort)) || index + 1,
        materialId: readId(row.material_id),
        uomId: readId(row.uom_id),
        qty: readQty(row.qty),
        outQty,
        inQty,
        remainingQty: Math.max(0, outQty - inQty),
        toWarehouseId: readId(row.to_warehouse_id) || headerToWarehouseId,
        defaultToLocationId: readId(row.to_location_id),
        lotNo: readText(row.lot_no),
        remark: readText(row.remark),
      } satisfies TransferConfirmLine;
    })
    .filter((line) => line.id);
}

/** 默认把每行本次调入数量填满为当前剩余在途；库位留空表示按行目标库位/默认库位。 */
export function createDefaultTransferConfirmDrafts(
  lines: readonly TransferConfirmLine[],
): TransferConfirmLineDrafts {
  const result: TransferConfirmLineDrafts = {};
  for (const line of lines) {
    result[line.id] = {
      qty: line.remainingQty > 0 ? formatQty(line.remainingQty) : '0',
      locationId: '',
    };
  }
  return result;
}

/**
 * 校验并构造调入确认请求。
 * lineQtys/lineLocations 均以字符串行 ID 作为对象键，避免雪花 ID 精度损失。
 */
export function validateTransferConfirmInput(
  lines: readonly TransferConfirmLine[],
  drafts: TransferConfirmLineDrafts,
  reason: string,
): TransferConfirmValidation {
  const lineErrors: Record<string, string> = {};
  const lineQtys: Record<string, number> = {};
  const lineLocations: Record<string, string> = {};
  let requiresReason = false;
  let confirmLineCount = 0;
  let totalConfirmQty = 0;
  let totalRemainingQty = 0;
  let remainingAfterQty = 0;

  for (const line of lines) {
    if (line.remainingQty <= QTY_EPSILON) {
      continue;
    }

    totalRemainingQty += line.remainingQty;
    const rawQty = drafts[line.id]?.qty ?? formatQty(line.remainingQty);
    const trimmedQty = rawQty.trim();
    let qty = 0;

    if (trimmedQty) {
      qty = Number(trimmedQty);
      if (!Number.isFinite(qty)) {
        lineErrors[line.id] = '调入数量必须是有效数字';
        continue;
      }
    }

    if (qty < 0) {
      lineErrors[line.id] = '调入数量不能小于 0';
      continue;
    }
    if (qty - line.remainingQty > QTY_EPSILON) {
      lineErrors[line.id] = `调入数量不能超过可调数量 ${formatQty(line.remainingQty)}`;
      continue;
    }
    if (qty > line.remainingQty && qty - line.remainingQty <= QTY_EPSILON) {
      qty = line.remainingQty;
    }

    remainingAfterQty += Math.max(0, line.remainingQty - qty);
    if (qty <= 0) {
      continue;
    }

    confirmLineCount += 1;
    totalConfirmQty += qty;
    lineQtys[line.id] = qty;

    const locationId = drafts[line.id]?.locationId?.trim() ?? '';
    if (locationId) {
      lineLocations[line.id] = locationId;
    }

    // 与后端 HasShortageOrShortClose 对齐：只有实际纳入本次计划的确认行
    // 出现 inQty + confirmQty < outQty 才强制少收原因；填 0 的行不进入计划，视为本次跳过。
    if (line.remainingQty - qty > QTY_EPSILON) {
      requiresReason = true;
    }
  }

  const trimmedReason = reason.trim();
  const firstLineError = Object.values(lineErrors)[0];
  let formError: string | null = null;
  let request: RuntimeActionExecuteRequest | null = null;

  if (firstLineError) {
    formError = firstLineError;
  } else if (confirmLineCount === 0) {
    formError = '至少一行的本次调入数量需要大于 0（填 0 表示本行本次不确认）';
  } else if (requiresReason && !trimmedReason) {
    formError = '调入数量小于可调数量时必须填写少收原因';
  } else {
    request = {
      payload: {
        lineQtys,
        ...(Object.keys(lineLocations).length > 0 ? { lineLocations } : {}),
        ...(trimmedReason ? { reason: trimmedReason } : {}),
      },
    };
  }

  return {
    request,
    formError,
    lineErrors,
    requiresReason,
    confirmLineCount,
    totalConfirmQty,
    totalRemainingQty,
    remainingAfterQty,
  };
}
