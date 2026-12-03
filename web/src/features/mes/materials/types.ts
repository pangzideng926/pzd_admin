import type { PageQuery } from '@/shared/api/types';

// ==================== 生产领料 / 补料 ====================

export interface ProdIssueQuery extends PageQuery {
  issueType?: 'issue' | 'supplement' | string;
  docStatus?: number;
  workOrderId?: string;
  warehouseId?: string;
}

export interface SaveProdIssueLineRequest {
  woMaterialId?: string;
  materialId: string;
  uomId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  qty: number;
  reservationId?: string;
  remark?: string;
}

export interface CreateProdIssueRequest {
  issueNo?: string;
  issueType: 'issue' | 'supplement' | string;
  workOrderId: string;
  warehouseId: string;
  lineSideWarehouseId?: string;
  isOverIssue?: boolean;
  overIssueAuthorizedBy?: string;
  overIssueReason?: string;
  reserveOnCreate?: boolean;
  remark?: string;
  lines: SaveProdIssueLineRequest[];
}

export interface AuditProdIssueRequest {
  overIssueAuthorizedBy?: string;
  overIssueReason?: string;
  remark?: string;
}

export interface ProdIssueLineDto {
  id: string;
  issueId: string;
  lineNo: number;
  woMaterialId?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  qty: number;
  requiredQty: number;
  alreadyIssuedNetQty: number;
  reservationId?: string | null;
  remark?: string | null;
}

export interface ProdIssueDto {
  id: string;
  orgId: string;
  issueNo: string;
  issueType: 'issue' | 'supplement' | string;
  workOrderId: string;
  woNo: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  lineSideWarehouseId?: string | null;
  lineSideWarehouseCode?: string | null;
  lineSideWarehouseName?: string | null;
  docStatus: number;
  isOverIssue: boolean;
  overIssueAuthorizedBy?: string | null;
  overIssueReason?: string | null;
  postingId?: string | null;
  reversedPostingId?: string | null;
  auditedBy?: string | null;
  auditedAt?: string | null;
  remark?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
  lines: ProdIssueLineDto[];
}

export interface IssuePullCandidateLineDto {
  woMaterialId: string;
  lineNo: number;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomName: string;
  issueMode: string;
  requiredQty: number;
  issuedQty: number;
  returnedQty: number;
  backflushQty: number;
  stillRequiredQty: number;
  netIssuedQty: number;
  defaultWarehouseId?: string | null;
  defaultLocationId?: string | null;
}

// ==================== 生产退料 ====================

export interface ProdReturnQuery extends PageQuery {
  docStatus?: number;
  workOrderId?: string;
  warehouseId?: string;
  needInspect?: boolean;
}

export interface SaveProdReturnLineRequest {
  woMaterialId?: string;
  materialId: string;
  uomId?: string;
  warehouseId?: string;
  locationId?: string;
  lotNo?: string;
  qty: number;
  remark?: string;
}

export interface CreateProdReturnRequest {
  returnNo?: string;
  workOrderId: string;
  warehouseId: string;
  lineSideWarehouseId?: string;
  needInspect: boolean;
  remark?: string;
  lines: SaveProdReturnLineRequest[];
}

export interface InspectProdReturnRequest {
  passed: boolean;
  remark?: string;
}

export interface ProdReturnLineDto {
  id: string;
  returnId: string;
  lineNo: number;
  woMaterialId?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  locationName: string;
  lotNo: string;
  qty: number;
  remark?: string | null;
}

export interface ProdReturnDto {
  id: string;
  orgId: string;
  returnNo: string;
  workOrderId: string;
  woNo: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  lineSideWarehouseId?: string | null;
  lineSideWarehouseCode?: string | null;
  lineSideWarehouseName?: string | null;
  needInspect: boolean;
  inspectPassed?: boolean | null;
  inspectedBy?: string | null;
  inspectedAt?: string | null;
  inspectRemark?: string | null;
  docStatus: number;
  postingId?: string | null;
  reversedPostingId?: string | null;
  auditedBy?: string | null;
  auditedAt?: string | null;
  remark?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
  lines: ProdReturnLineDto[];
}

// ==================== 倒扣料日志 ====================

export interface BackflushLogQuery extends PageQuery {
  workOrderId?: string;
  operationId?: string;
  reportId?: string;
  materialId?: string;
  triggerType?: string;
  status?: string;
}

export interface BackflushRequest {
  workOrderId: string;
  operationId?: string;
  reportId?: string;
  triggerType: 'report' | 'completion' | string;
  producedQty: number;
  warehouseId?: string;
  remark?: string;
}

export interface BackflushLogDto {
  id: string;
  backflushNo: string;
  workOrderId: string;
  woNo: string;
  operationId?: string | null;
  reportId?: string | null;
  triggerType: string;
  producedQty: number;
  woMaterialId?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  locationId: string;
  locationCode: string;
  lotNo: string;
  expectedQty: number;
  deductedQty: number;
  shortageQty: number;
  postingId?: string | null;
  varianceStocktakePlanId?: string | null;
  varianceStocktakePlanNo?: string | null;
  status: string;
  isReversed: boolean;
  reversalOfId?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface BackflushExecutionResultDto {
  workOrderId: string;
  woNo: string;
  reportId?: string | null;
  triggerType: string;
  producedQty: number;
  totalExpectedQty: number;
  totalDeductedQty: number;
  totalShortageQty: number;
  varianceStocktakePlanId?: string | null;
  logs: BackflushLogDto[];
}

// ==================== WIP 在制余额 ====================

export interface WipQuery extends PageQuery {
  workOrderId?: string;
  materialId?: string;
  lineSideWarehouseId?: string;
  onlyNonZero?: boolean;
}

export interface WipLedgerQuery extends PageQuery {
  workOrderId?: string;
  materialId?: string;
  lineSideWarehouseId?: string;
  moveType?: string;
}

export interface WipBalanceDto {
  id: string;
  workOrderId: string;
  woNo: string;
  workOrderStatus: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  lineSideWarehouseId: string;
  lineSideWarehouseCode?: string | null;
  lineSideWarehouseName?: string | null;
  issuedQty: number;
  returnedQty: number;
  backflushQty: number;
  consumedByCompletionQty: number;
  scrapQty: number;
  wipQty: number;
  isEquationBalanced: boolean;
  updatedAt: string;
}

export interface WipLedgerDto {
  id: string;
  wipBalanceId: string;
  workOrderId: string;
  woNo: string;
  operationId?: string | null;
  stepSeq?: number | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  lineSideWarehouseId: string;
  lineSideWarehouseName?: string | null;
  moveType: string;
  qtyDelta: number;
  wipAfter: number;
  sourcePage: string;
  sourceId: string;
  sourceNo?: string | null;
  postingId?: string | null;
  operatorId: string;
  occurredAt: string;
  traceId?: string | null;
  remark?: string | null;
}

export interface LineSideWipSummaryDto {
  lineSideWarehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  issuedQty: number;
  returnedQty: number;
  backflushQty: number;
  consumedByCompletionQty: number;
  scrapQty: number;
  wipQty: number;
}

export interface OperationWipSummaryDto {
  workOrderOperationId: string;
  stepSeq: number;
  operationId: string;
  operationCode: string;
  operationName: string;
  planQty: number;
  inQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  operationWipQty: number;
  status: string;
}

export interface WorkOrderWipSummaryDto {
  workOrderId: string;
  woNo: string;
  workOrderStatus: string;
  planQty: number;
  completedQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  totalIssuedQty: number;
  totalReturnedQty: number;
  totalBackflushQty: number;
  totalConsumedByCompletionQty: number;
  totalScrapQty: number;
  totalWipQty: number;
  isBalanced: boolean;
  balanceCheckMessage?: string | null;
  lineSideSummary: LineSideWipSummaryDto[];
  operationWip: OperationWipSummaryDto[];
  materialBalances: WipBalanceDto[];
}

export interface LocationOptionItem {
  id: string;
  warehouseId: string;
  code: string;
  name: string;
}
