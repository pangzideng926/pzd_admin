import type { PageQuery } from '@/shared/api/types';

export type WorkOrderStatus =
  | 'Draft'
  | 'Released'
  | 'InProgress'
  | 'Paused'
  | 'Completed'
  | 'Closed'
  | 'Cancelled';

export type WorkOrderOperationStatus =
  | 'Pending'
  | 'Dispatched'
  | 'InProgress'
  | 'Completed'
  | 'Paused';

export interface WorkOrderQuery extends PageQuery {
  status?: string;
  materialId?: string;
  workCenterId?: string;
  sourcePage?: string;
  sourceId?: string;
}

export interface CreateWorkOrderRequest {
  woNo?: string;
  materialId: string;
  uomId?: string;
  planQty: number;
  bomId?: string;
  routingId?: string;
  workCenterId?: string;
  lineSideWarehouseId?: string;
  priority?: number;
  planStartDate?: string;
  planEndDate?: string;
  remark?: string;
  releaseImmediately?: boolean;
}

export interface UpdateWorkOrderRequest {
  planQty: number;
  bomId?: string;
  routingId?: string;
  workCenterId?: string;
  lineSideWarehouseId?: string;
  priority?: number;
  planStartDate?: string;
  planEndDate?: string;
  remark?: string;
}

export interface CreateWorkOrderFromSalesOrderRequest {
  salesOrderId: string;
  salesOrderLineId: string;
  planQty?: number;
  bomId?: string;
  routingId?: string;
  workCenterId?: string;
  lineSideWarehouseId?: string;
  priority?: number;
  planStartDate?: string;
  planEndDate?: string;
  remark?: string;
}

export interface WorkOrderSubstituteSnapshotDto {
  substituteMaterialId: string;
  substituteMaterialCode: string;
  substituteMaterialName: string;
  priority: number;
  ratio: number;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
}

export interface WorkOrderMaterialDto {
  id: string;
  workOrderId: string;
  lineNo: number;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  unitQty: number;
  scrapRate: number;
  requiredQty: number;
  issuedQty: number;
  returnedQty: number;
  backflushQty: number;
  stillRequiredQty: number;
  issueMode: 'pick' | 'backflush' | string;
  substitutesJson?: string | null;
  substitutes: WorkOrderSubstituteSnapshotDto[];
  snapshotBomLineId?: string | null;
  remark?: string | null;
}

export interface WorkOrderOperationDto {
  id: string;
  workOrderId: string;
  stepSeq: number;
  operationId: string;
  operationCode: string;
  operationName: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  needReport: boolean;
  needQc: boolean;
  qcCheckpointType: 'none' | 'first' | 'patrol' | 'final' | string;
  predecessorStepSeq?: number | null;
  successorStepSeq?: number | null;
  setupMinutes: number;
  runMinutes: number;
  planQty: number;
  inQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  status: WorkOrderOperationStatus | string;
  remark?: string | null;
}

export interface WorkOrderListItemDto {
  id: string;
  orgId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  planQty: number;
  completedQty: number;
  receiptedQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  bomId?: string | null;
  bomVersion?: string | null;
  routingId?: string | null;
  routingVersion?: string | null;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  lineSideWarehouseId?: string | null;
  lineSideWarehouseCode?: string | null;
  lineSideWarehouseName?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceLineId?: string | null;
  sourceNo?: string | null;
  priority: number;
  planStartDate?: string | null;
  planEndDate?: string | null;
  actualStartAt?: string | null;
  actualEndAt?: string | null;
  status: WorkOrderStatus | string;
  releasedBy?: string | null;
  releasedAt?: string | null;
  closedBy?: string | null;
  closedAt?: string | null;
  remark?: string | null;
  materialCount: number;
  operationCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface WorkOrderDetailDto extends Omit<WorkOrderListItemDto, 'materialCount' | 'operationCount'> {
  version: number;
  materials: WorkOrderMaterialDto[];
  operations: WorkOrderOperationDto[];
}

export interface KitCheckLineDto {
  workOrderMaterialId: string;
  lineNo: number;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  requiredQty: number;
  issuedQty: number;
  returnedQty: number;
  stillRequiredQty: number;
  availableQty: number;
  shortageQty: number;
  isKitted: boolean;
  kitRate: number;
  issueMode: string;
}

export interface WorkOrderKitCheckDto {
  workOrderId: string;
  woNo: string;
  warehouseId?: string | null;
  isAllKitted: boolean;
  overallKitRate: number;
  totalLines: number;
  kittedLines: number;
  shortageLines: number;
  checkedAt: string;
  lines: KitCheckLineDto[];
}

export interface SalesOrderPushCandidateDto {
  salesOrderId: string;
  docNo: string;
  salesOrderLineId: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomName: string;
  orderQty: number;
  plannedQty: number;
  remainingQty: number;
  deliveryDate?: string | null;
}

// ==================== 工作中心与班次 ====================

export interface WorkCenterQuery extends PageQuery {
  centerType?: string;
  status?: number;
  warehouseId?: string;
}

export interface WorkCenterOperationDto {
  id: string;
  workCenterId: string;
  operationId: string;
  operationCode: string;
  operationName: string;
  isPrimary: boolean;
  priority: number;
  remark?: string | null;
}

export interface WorkCenterDto {
  id: string;
  orgId: string;
  code: string;
  name: string;
  centerType: 'workshop' | 'line' | 'cell' | 'station' | string;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationCode?: string | null;
  locationName?: string | null;
  dailyCapacityHours: number;
  hourlyRate?: number | null;
  equipmentId?: string | null;
  status: number;
  remark?: string | null;
  operations: WorkCenterOperationDto[];
  createdAt: string;
  updatedAt: string;
}

export interface WorkCenterOptionDto {
  id: string;
  code: string;
  name: string;
  centerType: string;
  warehouseId?: string | null;
  locationId?: string | null;
  equipmentId?: string | null;
}

export interface SaveWorkCenterRequest {
  code: string;
  name: string;
  centerType: string;
  warehouseId?: string;
  locationId?: string;
  dailyCapacityHours: number;
  hourlyRate?: number;
  status: number;
  remark?: string;
}

export interface ShiftCalendarQuery extends PageQuery {
  workCenterId?: string;
  globalOnly?: boolean;
  status?: number;
}

export interface ShiftCalendarDto {
  id: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  shiftCode: string;
  shiftName: string;
  startTime: string;
  endTime: string;
  workMinutes: number;
  workDays: string;
  status: number;
  remark?: string | null;
  createdAt: string;
  updatedAt: string;
}

// ==================== BOM 展开与反查 ====================

export interface BomExplodeSubstituteDto {
  id: string;
  substituteMaterialId: string;
  substituteMaterialCode: string;
  substituteMaterialName: string;
  priority: number;
  ratio: number;
  substituteQty: number;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
}

export interface BomExplodeItemDto {
  level: number;
  path: string;
  bomId: string;
  lineId: string;
  parentMaterialId: string;
  parentMaterialCode: string;
  parentMaterialName: string;
  childMaterialId: string;
  childMaterialCode: string;
  childMaterialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  unitQty: number;
  scrapRate: number;
  issueMode: string;
  netQty: number;
  grossQty: number;
  hasChildBom: boolean;
  childBomId?: string | null;
  substitutes: BomExplodeSubstituteDto[];
}

export interface BomExplodeSummaryDto {
  materialId: string;
  materialCode: string;
  materialName: string;
  uomId: string;
  uomCode: string;
  uomName: string;
  totalNetQty: number;
  totalGrossQty: number;
}

export interface BomExplodeResultDto {
  bomId: string;
  bomVersion: string;
  docStatus: number;
  parentMaterialId: string;
  parentMaterialCode: string;
  parentMaterialName: string;
  requestQty: number;
  asOfDate: string;
  items: BomExplodeItemDto[];
  summary: BomExplodeSummaryDto[];
}

export interface BomWhereUsedItemDto {
  level: number;
  bomId: string;
  bomVersion: string;
  docStatus: number;
  status: number;
  parentMaterialId: string;
  parentMaterialCode: string;
  parentMaterialName: string;
  bomLineId: string;
  usageType: 'primary' | 'substitute' | string;
  childMaterialId: string;
  childMaterialCode: string;
  childMaterialName: string;
  qty: number;
  scrapRate: number;
  issueMode: string;
  substitutePriority?: number | null;
  substituteRatio?: number | null;
}

export interface MaterialOptionItem {
  id: string;
  code: string;
  name: string;
  stockUomId?: string;
}

export interface WarehouseOptionItem {
  id: string;
  code: string;
  name: string;
  type?: string;
}

export interface BomOptionItem {
  id: string;
  parentMaterialId: string;
  bomVersion: string;
  docStatus: number;
  status: number;
}
