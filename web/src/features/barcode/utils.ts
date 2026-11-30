import dayjs from 'dayjs';
import type { BadgeProps } from '@/components/ui/badge';
import type { PrintDataRecord } from '@/features/print/types';
import type { RuntimeRecord } from '@/features/lowcode/api';
import type {
  BcBarcodeDto,
  BcContainerDto,
  ContainerTypeOptionItem,
  LocationOptionItem,
  MaterialOptionItem,
  PackageSpecItem,
  UomItem,
  WarehouseOptionItem,
} from './types';

export const BARCODE_PERMISSIONS = {
  GenerateCreate: 'barcode:generate:create',
  BarcodeSelect: 'barcode:barcode:select',
  BarcodeReprint: 'barcode:barcode:other',
  BarcodeVoid: 'lc:barcode:action:void',
  BarcodeSplit: 'lc:barcode:action:split',
  BarcodeMerge: 'lc:barcode:action:merge',
  BarcodeReplace: 'lc:barcode:action:replace',
  ContainerUpdate: 'barcode:container:update',
} as const;

export const DEFAULT_LABEL_TEMPLATES = {
  unit: 'bc_unit_label',
  lot: 'bc_lot_label',
  container: 'bc_container_label',
} as const;

export const BARCODE_KIND_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  unit: { label: '单品码', variant: 'info' },
  lot: { label: '批号码', variant: 'indigo' },
  container: { label: '容器码', variant: 'purple' },
};

export const BARCODE_FLOW_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  created: { label: '创建', variant: 'secondary' },
  received: { label: '暂收', variant: 'warning' },
  in_stock: { label: '在库', variant: 'success' },
  in_transit: { label: '在途', variant: 'info' },
  issued: { label: '已出库', variant: 'outline' },
};

export const BARCODE_VALID_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  normal: { label: '正常', variant: 'success' },
  void: { label: '已作废', variant: 'destructive' },
};

export const BARCODE_QUALITY_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  uninspected: { label: '未检', variant: 'warning' },
  qualified: { label: '合格', variant: 'success' },
  unqualified: { label: '不合格', variant: 'destructive' },
  scrapped: { label: '报废', variant: 'destructive' },
};

export const BARCODE_ACTION_LABELS: Record<string, string> = {
  generate: '生成',
  print: '打印',
  reprint: '补打',
  receive: '暂收',
  inspect: '检验',
  putaway: '入库',
  move: '移库',
  transfer_out: '调出',
  transfer_in: '调入',
  issue: '出库',
  return: '退回',
  split: '拆分',
  merge: '合并',
  replace: '换码',
  void: '作废',
  pack: '装箱',
  unpack: '拆箱',
};

export const BARCODE_RELATION_LABELS: Record<string, string> = {
  split: '拆分',
  merge: '合并',
  replace: '换码',
};

export const CONTAINER_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  empty: { label: '空', variant: 'secondary' },
  in_use: { label: '使用中', variant: 'success' },
  disabled: { label: '停用', variant: 'destructive' },
};

export const CONTAINER_KIND_LABELS: Record<string, string> = {
  pallet: '托盘',
  tote: '周转箱',
  carton: '纸箱',
  other: '其他',
};

export const CONTAINER_CAPACITY_MODE_LABELS: Record<string, string> = {
  barcode_count: '按条码个数',
  qty: '按数量',
};

export const CONTAINER_LOG_ACTION_LABELS: Record<string, string> = {
  pack: '装箱',
  unpack: '拆箱',
  transfer_out: '转出',
  transfer_in: '转入',
};

export const MATERIAL_CONTROL_TYPE_META: Record<
  string,
  { label: string; variant: BadgeProps['variant']; description: string }
> = {
  unit: { label: '单品管控', variant: 'info', description: '一物一码，每码固定数量 1' },
  lot: { label: '批号管控', variant: 'indigo', description: '按批次与包装规格生成批号码' },
  item: { label: '品号管控', variant: 'secondary', description: '无条码管控，不可生成条码' },
};

export const MATERIAL_INSPECT_MODE_META: Record<
  string,
  { label: string; initialQuality: 'qualified' | 'uninspected' }
> = {
  exempt: { label: '免检', initialQuality: 'qualified' },
  required: { label: '需检', initialQuality: 'uninspected' },
  strict: { label: '严控', initialQuality: 'uninspected' },
};

export function createIdempotencyKey(prefix = 'bc'): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return `${prefix}-${crypto.randomUUID()}`;
  }
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
}

export function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

export function formatDate(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD') : value;
}

export function formatQty(value?: number | null, maxDecimals = 6): string {
  if (value === null || value === undefined || Number.isNaN(value)) {
    return '-';
  }
  const fixed = Number(value.toFixed(maxDecimals));
  return String(fixed);
}

export function calculateExpireDate(
  produceDate?: string | null,
  shelfLifeDays?: number | null,
): string | null {
  if (!produceDate || !shelfLifeDays || shelfLifeDays <= 0) {
    return null;
  }
  const parsed = dayjs(produceDate);
  if (!parsed.isValid()) {
    return null;
  }
  return parsed.add(shelfLifeDays, 'day').format('YYYY-MM-DD');
}

export interface PackBreakdownInput {
  kind: 'unit' | 'lot';
  totalQty: number;
  perPackQty?: number | null;
}

export interface PackBreakdownResult {
  valid: boolean;
  error?: string;
  effectivePerPackQty: number;
  fullPackCount: number;
  remainderQty: number;
  packCount: number;
  summaryText: string;
}

const QTY_SCALE = 1_000_000;
const MAX_BATCH_PACK_COUNT = 5000;

function toScaledInt(val: number): number {
  return Math.round(val * QTY_SCALE);
}

function fromScaledInt(scaled: number): number {
  return Number((scaled / QTY_SCALE).toFixed(6));
}

export function hasExcessPrecision(value: number, precision: number): boolean {
  if (!Number.isFinite(value)) {
    return true;
  }
  const p = Math.max(0, Math.min(6, Math.trunc(precision)));
  const factor = Math.pow(10, p);
  return Math.abs(value * factor - Math.round(value * factor)) > 1e-6;
}

/**
 * 实时计算条码生成张数与尾数拆解结果（精确缩放运算避免浮点误差）
 */
export function calculateBarcodePackBreakdown(
  input: PackBreakdownInput,
): PackBreakdownResult {
  const { kind, totalQty, perPackQty } = input;
  if (!Number.isFinite(totalQty) || totalQty <= 0) {
    return {
      valid: false,
      error: '总数量必须大于 0',
      effectivePerPackQty: kind === 'unit' ? 1 : (perPackQty ?? 0),
      fullPackCount: 0,
      remainderQty: 0,
      packCount: 0,
      summaryText: '请输入大于 0 的总数量',
    };
  }

  if (kind === 'unit') {
    if (!Number.isInteger(totalQty)) {
      return {
        valid: false,
        error: '单品码总数量必须为正整数',
        effectivePerPackQty: 1,
        fullPackCount: 0,
        remainderQty: 0,
        packCount: 0,
        summaryText: '单品码总数量必须为正整数',
      };
    }
    if (totalQty > MAX_BATCH_PACK_COUNT) {
      return {
        valid: false,
        error: `单次生成条码张数不能超过 ${MAX_BATCH_PACK_COUNT} 张`,
        effectivePerPackQty: 1,
        fullPackCount: totalQty,
        remainderQty: 0,
        packCount: totalQty,
        summaryText: `${totalQty} / 1 = ${totalQty} 张（超出单次上限 ${MAX_BATCH_PACK_COUNT} 张）`,
      };
    }
    return {
      valid: true,
      effectivePerPackQty: 1,
      fullPackCount: totalQty,
      remainderQty: 0,
      packCount: totalQty,
      summaryText: `${totalQty} / 1 = ${totalQty} 张`,
    };
  }

  const effectivePerPack =
    perPackQty !== undefined && perPackQty !== null && perPackQty > 0
      ? perPackQty
      : totalQty;

  if (!Number.isFinite(effectivePerPack) || effectivePerPack <= 0) {
    return {
      valid: false,
      error: '每码数量必须大于 0',
      effectivePerPackQty: 0,
      fullPackCount: 0,
      remainderQty: 0,
      packCount: 0,
      summaryText: '每码数量必须大于 0',
    };
  }

  const scaledTotal = toScaledInt(totalQty);
  const scaledPack = toScaledInt(effectivePerPack);
  const fullPackCount = Math.floor(scaledTotal / scaledPack);
  const scaledRemainder = scaledTotal - fullPackCount * scaledPack;
  const remainderQty = fromScaledInt(scaledRemainder);
  const packCount = fullPackCount + (scaledRemainder > 0 ? 1 : 0);

  if (packCount < 1 || packCount > MAX_BATCH_PACK_COUNT) {
    return {
      valid: false,
      error: `单次生成条码张数必须在 1 到 ${MAX_BATCH_PACK_COUNT} 之间（当前 ${packCount} 张）`,
      effectivePerPackQty: effectivePerPack,
      fullPackCount,
      remainderQty,
      packCount,
      summaryText: `${formatQty(totalQty)} / ${formatQty(effectivePerPack)} = ${packCount} 张（超出单次上限 ${MAX_BATCH_PACK_COUNT} 张）`,
    };
  }

  const summaryText =
    remainderQty > 0
      ? fullPackCount > 0
        ? `${formatQty(totalQty)} / ${formatQty(effectivePerPack)} = ${fullPackCount} 张×${formatQty(effectivePerPack)} + 1 张尾数×${formatQty(remainderQty)}`
        : `${formatQty(totalQty)} / ${formatQty(effectivePerPack)} = 1 张尾数×${formatQty(remainderQty)}`
      : `${formatQty(totalQty)} / ${formatQty(effectivePerPack)} = ${packCount} 张`;

  return {
    valid: true,
    effectivePerPackQty: effectivePerPack,
    fullPackCount,
    remainderQty,
    packCount,
    summaryText,
  };
}

export interface BarcodeActionGuard {
  allowed: boolean;
  reason?: string;
}

export interface BarcodeActionGuardMap {
  reprint: BarcodeActionGuard;
  void: BarcodeActionGuard;
  split: BarcodeActionGuard;
  merge: BarcodeActionGuard;
  replace: BarcodeActionGuard;
}

export interface BarcodeActionPermissions {
  canReprint: boolean;
  canVoid: boolean;
  canSplit: boolean;
  canMerge: boolean;
  canReplace: boolean;
}

/**
 * 计算单个条码各项操作权限与状态守卫（Spec §10.4）
 */
export function evaluateBarcodeActionGuards(
  barcode: BcBarcodeDto,
  perms: BarcodeActionPermissions,
): BarcodeActionGuardMap {
  const isNormal = barcode.validStatus === 'normal';
  const isHeld = Boolean(barcode.isHeld);
  const isLot = barcode.kind === 'lot';
  const isContainer = barcode.kind === 'container';
  const isVoidableFlow =
    barcode.flowStatus === 'created' || barcode.flowStatus === 'issued';

  const reprint: BarcodeActionGuard = !perms.canReprint
    ? { allowed: false, reason: '缺少补打权限' }
    : !isNormal
      ? { allowed: false, reason: '已作废条码不能补打' }
      : { allowed: true };

  const voidGuard: BarcodeActionGuard = !perms.canVoid
    ? { allowed: false, reason: '缺少作废权限' }
    : isHeld
      ? { allowed: false, reason: '条码已挂起，仅允许补打' }
      : !isNormal
        ? { allowed: false, reason: '条码已作废' }
        : !isVoidableFlow
          ? {
              allowed: false,
              reason: '在库、暂收或途中的条码不能直接作废，请先出库或改用换码',
            }
          : { allowed: true };

  const split: BarcodeActionGuard = !perms.canSplit
    ? { allowed: false, reason: '缺少拆分权限' }
    : isHeld
      ? { allowed: false, reason: '条码已挂起，仅允许补打' }
      : !isNormal
        ? { allowed: false, reason: '已作废条码不能拆分' }
        : !isLot
          ? { allowed: false, reason: '仅批号码支持拆分' }
          : { allowed: true };

  const merge: BarcodeActionGuard = !perms.canMerge
    ? { allowed: false, reason: '缺少合并权限' }
    : isHeld
      ? { allowed: false, reason: '条码已挂起，仅允许补打' }
      : !isNormal
        ? { allowed: false, reason: '已作废条码不能合并' }
        : !isLot
          ? { allowed: false, reason: '仅批号码支持合并' }
          : { allowed: true };

  const replace: BarcodeActionGuard = !perms.canReplace
    ? { allowed: false, reason: '缺少换码权限' }
    : isHeld
      ? { allowed: false, reason: '条码已挂起，仅允许补打' }
      : !isNormal
        ? { allowed: false, reason: '已作废条码不能换码' }
        : isContainer
          ? { allowed: false, reason: '容器码不支持换码' }
          : { allowed: true };

  return {
    reprint,
    void: voidGuard,
    split,
    merge,
    replace,
  };
}

export function parseCodeLines(raw: string): string[] {
  const tokens = raw
    .split(/[\s,，;；\n\r]+/)
    .map((item) => item.trim())
    .filter(Boolean);
  return Array.from(new Set(tokens));
}

export function readRecordField<T = unknown>(
  record: RuntimeRecord,
  snakeKey: string,
  camelKey?: string,
): T | undefined {
  if (snakeKey in record && record[snakeKey] !== undefined) {
    return record[snakeKey] as T;
  }
  if (camelKey && camelKey in record && record[camelKey] !== undefined) {
    return record[camelKey] as T;
  }
  return undefined;
}

function toStringVal(val: unknown): string {
  if (val === null || val === undefined) {
    return '';
  }
  return String(val);
}

function toNullableStringVal(val: unknown): string | null {
  if (val === null || val === undefined || val === '') {
    return null;
  }
  return String(val);
}

function toNumberVal(val: unknown, fallback = 0): number {
  if (typeof val === 'number' && Number.isFinite(val)) {
    return val;
  }
  if (typeof val === 'string' && val.trim() !== '') {
    const num = Number(val);
    return Number.isFinite(num) ? num : fallback;
  }
  return fallback;
}

function toBoolVal(val: unknown, fallback = false): boolean {
  if (typeof val === 'boolean') {
    return val;
  }
  if (typeof val === 'number') {
    return val !== 0;
  }
  if (typeof val === 'string') {
    const s = val.trim().toLowerCase();
    if (s === 'true' || s === '1') return true;
    if (s === 'false' || s === '0') return false;
  }
  return fallback;
}

export function normalizeMaterialRecord(rec: RuntimeRecord): MaterialOptionItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    spec: toNullableStringVal(readRecordField(rec, 'spec')),
    controlType:
      toStringVal(readRecordField(rec, 'control_type', 'controlType')).toLowerCase() ||
      'lot',
    stockUomId: toStringVal(readRecordField(rec, 'stock_uom_id', 'stockUomId')),
    shelfLifeDays:
      readRecordField(rec, 'shelf_life_days', 'shelfLifeDays') != null
        ? toNumberVal(readRecordField(rec, 'shelf_life_days', 'shelfLifeDays'))
        : null,
    inspectMode:
      toStringVal(readRecordField(rec, 'inspect_mode', 'inspectMode')).toLowerCase() ||
      'exempt',
    defaultPackageSpecId: toNullableStringVal(
      readRecordField(rec, 'default_package_spec_id', 'defaultPackageSpecId'),
    ),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function normalizePackageSpecRecord(rec: RuntimeRecord): PackageSpecItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    materialId: toNullableStringVal(readRecordField(rec, 'material_id', 'materialId')),
    qtyPerPack: toNumberVal(readRecordField(rec, 'qty_per_pack', 'qtyPerPack'), 1),
    uomId: toStringVal(readRecordField(rec, 'uom_id', 'uomId')),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function normalizeUomRecord(rec: RuntimeRecord): UomItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    precision: toNumberVal(readRecordField(rec, 'precision'), 2),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function normalizeContainerTypeRecord(
  rec: RuntimeRecord,
): ContainerTypeOptionItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    kind: toStringVal(readRecordField(rec, 'kind')) || 'pallet',
    capacityMode:
      toStringVal(readRecordField(rec, 'capacity_mode', 'capacityMode')) ||
      'barcode_count',
    capacity: toNumberVal(readRecordField(rec, 'capacity'), 1),
    allowNested: toBoolVal(
      readRecordField(rec, 'allow_nested', 'allowNested') ??
        readRecordField(rec, 'allow_nest', 'allowNest'),
      false,
    ),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function normalizeWarehouseRecord(rec: RuntimeRecord): WarehouseOptionItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function normalizeLocationRecord(rec: RuntimeRecord): LocationOptionItem {
  return {
    id: toStringVal(readRecordField(rec, 'id')),
    warehouseId: toStringVal(readRecordField(rec, 'warehouse_id', 'warehouseId')),
    code: toStringVal(readRecordField(rec, 'code')),
    name: toStringVal(readRecordField(rec, 'name')),
    status: toNumberVal(readRecordField(rec, 'status'), 1),
  };
}

export function buildBarcodeLabelPrintData(
  barcodes: readonly BcBarcodeDto[],
): PrintDataRecord[] {
  return barcodes.map((b) => ({
    id: b.id,
    code: b.code,
    barcode: b.code,
    kind: BARCODE_KIND_META[b.kind]?.label ?? b.kind,
    materialCode: b.materialCode ?? '',
    materialName: b.materialName ?? '',
    materialSpec: b.materialSpec ?? '',
    lotNo: b.lotNo ?? '',
    qty: b.qty,
    uomName: b.uomName ?? b.uomCode ?? '',
    produceDate: formatDate(b.produceDate),
    expireDate: formatDate(b.expireDate),
    batchNo: b.generateBatchNo ?? '',
    warehouseName: b.warehouseName ?? '',
    locationName: b.locationName ?? '',
  }));
}

export function buildContainerLabelPrintData(
  containers: readonly BcContainerDto[],
): PrintDataRecord[] {
  return containers.map((c) => ({
    id: c.barcodeId || c.id,
    code: c.code,
    barcode: c.code,
    containerTypeCode: c.containerTypeCode ?? '',
    containerTypeName: c.containerTypeName ?? '',
    kind: CONTAINER_KIND_LABELS[c.kind ?? ''] ?? c.kind ?? '',
    capacity: c.capacity ?? '',
    capacityMode:
      CONTAINER_CAPACITY_MODE_LABELS[c.capacityMode ?? ''] ??
      c.capacityMode ??
      '',
    warehouseName: c.warehouseName ?? '',
    locationName: c.locationName ?? '',
  }));
}

export function getContainerAllowNest(container: BcContainerDto): boolean {
  return Boolean(container.allowNest ?? container.allowNested);
}
