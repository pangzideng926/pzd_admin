import type { BcBarcodeDto } from '@/features/barcode/types';

export type InventoryDirection = 'in' | 'out';

export type InventoryLockReason =
  | 'qc_pending'
  | 'qc_unqualified'
  | 'admin_freeze'
  | 'other';

export type InventoryLockStatus = 'active' | 'partial' | 'released';

export type InventoryFifoLevel = 'none' | 'warn' | 'strict' | 'strict_by_day';

export type InventoryCheckRuleCode = 'C-01' | 'C-02' | 'C-03' | 'C-04' | 'C-05';

export type InventoryReservationStatus =
  | 'active'
  | 'consumed'
  | 'released'
  | 'expired';

export type InventoryCheckStatus = 'pass' | 'mismatch';

export type InventoryTraceDirection = 'forward' | 'backward';

export interface InvBalanceQuery {
  materialId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  belowSafetyOnly?: boolean;
  needsCheckOnly?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InvBalanceDto {
  id: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  controlType: string;
  uomId?: string | null;
  uomName?: string | null;
  safetyStock?: number | null;
  isBelowSafety: boolean;
  warehouseId: string;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId: string;
  locationCode?: string | null;
  locationName?: string | null;
  lotNo?: string | null;
  onHand: number;
  locked: number;
  reserved?: number;
  available: number;
  inTransitQty: number;
  needsCheck: boolean;
  firstInDate?: string | null;
  updatedAt?: string | null;
}

export interface InvLockDto {
  id: string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseId: string;
  warehouseName?: string | null;
  locationId: string;
  locationCode?: string | null;
  locationName?: string | null;
  lotNo?: string | null;
  qty: number;
  releasedQty: number;
  remainingQty: number;
  reason: InventoryLockReason | string;
  detailReason?: string | null;
  sourcePage?: string | null;
  sourceNo?: string | null;
  lockedByName?: string | null;
  lockedAt: string;
  releasedByName?: string | null;
  releasedAt?: string | null;
  status: InventoryLockStatus | string;
}

export interface InvBalanceDrilldownDto {
  balance: InvBalanceDto;
  barcodes: BcBarcodeDto[];
  locks: InvLockDto[];
  reservations?: InvReservationDto[];
}

export interface InvReservationQuery {
  materialId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  status?: string;
  sourcePage?: string;
  sourceNo?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InvReservationDto {
  id: string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseId: string;
  warehouseName?: string | null;
  locationId: string;
  locationCode?: string | null;
  lotNo?: string | null;
  reservedQty: number;
  consumedQty: number;
  releasedQty: number;
  remainingQty: number;
  status: InventoryReservationStatus | string;
  sourcePage: string;
  sourceId: string;
  sourceLineId?: string | null;
  sourceNo?: string | null;
  expiresAt?: string | null;
  reservedByName?: string | null;
  reservedAt: string;
  releasedByName?: string | null;
  releasedAt?: string | null;
  remark?: string | null;
}

export interface InvReservationReleaseRequest {
  qty?: number;
  remark?: string;
}

export interface InvReservationExpireResultDto {
  expiredCount: number;
}

export interface InvLedgerQuery {
  materialId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  changeType?: string;
  direction?: string;
  sourcePage?: string;
  sourceNo?: string;
  dateFrom?: string;
  dateTo?: string;
  page?: number;
  pageSize?: number;
}

export interface InvLedgerBarcodeDto {
  id?: string;
  barcodeId?: string | null;
  barcodeCode?: string | null;
  code?: string | null;
  lotNo?: string | null;
  qty: number;
  containerId?: string | null;
  containerCode?: string | null;
  flowStatus?: string | null;
  qualityStatus?: string | null;
}

export interface InvLedgerDto {
  id: string;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseId: string;
  warehouseName?: string | null;
  locationId: string;
  locationCode?: string | null;
  lotNo?: string | null;
  changeType: string;
  changeTypeName?: string | null;
  direction: InventoryDirection | string;
  qty: number;
  balanceAfter: number;
  lockedAfter: number;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  postingId?: string | null;
  reversalOfId?: string | null;
  reversedByLedgerIds?: string[] | null;
  operatorName?: string | null;
  occurredAt: string;
  traceId?: string | null;
  remark?: string | null;
  barcodes?: InvLedgerBarcodeDto[] | null;
}

export interface InvLockQuery {
  materialId?: string;
  warehouseId?: string;
  status?: string;
  reason?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InvLockCreateRequest {
  materialId: string;
  warehouseId: string;
  locationId: string;
  lotNo?: string;
  qty: number;
  reason: string;
  detailReason: string;
  idempotencyKey: string;
}

export interface InvLockUnlockRequest {
  qty: number;
  reason: string;
  idempotencyKey: string;
}

export interface InvFifoViolationQuery {
  materialId?: string;
  warehouseId?: string;
  docNo?: string;
  fifoLevel?: string;
  dateFrom?: string;
  dateTo?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface InvFifoViolationDto {
  id: string;
  docPage?: string | null;
  docNo?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseName?: string | null;
  locationCode?: string | null;
  skippedLotsJson?: string | null;
  actualLotNo?: string | null;
  actualQty: number;
  fifoLevel: InventoryFifoLevel | string;
  reason?: string | null;
  operatorName?: string | null;
  authorizedByName?: string | null;
  occurredAt: string;
  traceId?: string | null;
}

export interface InvCheckQuery {
  runId?: string;
  ruleCode?: string;
  status?: string;
  dateFrom?: string;
  dateTo?: string;
  page?: number;
  pageSize?: number;
}

export interface InvCheckResultDto {
  id: string;
  runId: string;
  checkDate: string;
  ruleCode: InventoryCheckRuleCode | string;
  status: InventoryCheckStatus | string;
  materialCode?: string | null;
  materialName?: string | null;
  warehouseName?: string | null;
  locationCode?: string | null;
  lotNo?: string | null;
  balanceQty: number;
  actualQty: number;
  diffQty: number;
  diffType?: string | null;
  markedNeedsCheck: boolean;
  checkedAt: string;
  traceId?: string | null;
  detailMessage?: string | null;
}

export interface InvCheckRunSummaryDto {
  runId: string;
  checkedAt: string;
  totalChecked: number;
  mismatchCount: number;
  needsCheckMarkedCount: number;
  results?: InvCheckResultDto[] | null;
}

export interface InvTraceQuery {
  direction: InventoryTraceDirection;
  materialId?: string;
  lotNo?: string;
  barcodeCode?: string;
  docPage?: string;
  docNo?: string;
}

export interface InvTraceNodeDto {
  nodeId: string;
  nodeType: string;
  title: string;
  subtitle?: string | null;
  docPage?: string | null;
  docId?: string | null;
  docNo?: string | null;
  status?: string | null;
  timestamp?: string | null;
  traceId?: string | null;
  brokenReason?: string | null;
}

export interface InvTraceEdgeDto {
  fromNodeId: string;
  toNodeId: string;
  label?: string | null;
}

export interface InvTraceResultDto {
  direction: InventoryTraceDirection | string;
  hasBrokenLink: boolean;
  brokenSummary?: string | null;
  nodes: InvTraceNodeDto[];
  edges: InvTraceEdgeDto[];
}
