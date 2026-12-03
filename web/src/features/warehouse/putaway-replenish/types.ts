export interface PutawayRuleDto {
  id: string;
  ruleCode: string;
  ruleName: string;
  priority: number;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialCategoryId?: string | null;
  materialCategoryName?: string | null;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  containerTypeId?: string | null;
  containerTypeName?: string | null;
  targetZone?: string | null;
  targetLocationId?: string | null;
  targetLocationCode?: string | null;
  targetLocationName?: string | null;
  allowMixedMaterial: boolean;
  allowMixedLot: boolean;
  maxCapacityQty?: number | null;
  enabled: boolean;
  remark?: string | null;
  updatedAt: string;
}

export interface SavePutawayRuleRequest {
  ruleCode: string;
  ruleName: string;
  priority: number;
  warehouseId: string;
  materialCategoryId?: string | null;
  materialId?: string | null;
  containerTypeId?: string | null;
  targetZone?: string | null;
  targetLocationId?: string | null;
  allowMixedMaterial: boolean;
  allowMixedLot: boolean;
  maxCapacityQty?: number | null;
  enabled: boolean;
  remark?: string | null;
}

export interface PutawayRuleQuery {
  warehouseId?: string;
  enabled?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface PutawayRecommendRequest {
  warehouseId: string;
  materialId: string;
  lotNo?: string;
  qty?: number;
  containerTypeId?: string;
  excludeLocationId?: string;
}

export interface PutawayCandidateLocationDto {
  locationId: string;
  locationCode: string;
  locationName: string;
  zone?: string | null;
  currentQty: number;
  isEmpty: boolean;
}

export interface PutawayRecommendResultDto {
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  qty: number;
  matchedRuleId?: string | null;
  matchedRuleCode?: string | null;
  matchedRuleName?: string | null;
  matchType: string;
  recommendedLocationId: string;
  recommendedLocationCode: string;
  recommendedLocationName: string;
  recommendedZone?: string | null;
  candidates: PutawayCandidateLocationDto[];
}

export interface PutawayLogDto {
  id: string;
  warehouseId: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  lotNo: string;
  qty: number;
  matchedRuleId?: string | null;
  matchedRuleCode?: string | null;
  recommendedLocationId?: string | null;
  recommendedLocationCode?: string | null;
  actualLocationId: string;
  actualLocationCode: string;
  actualLocationName: string;
  isOverridden: boolean;
  overrideReason?: string | null;
  sourcePage?: string | null;
  sourceNo?: string | null;
  operatorId: string;
  operatorName?: string | null;
  occurredAt: string;
}

export interface PutawayLogQuery {
  warehouseId?: string;
  materialId?: string;
  isOverridden?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface ReplenishRuleDto {
  id: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  pickLocationId: string;
  pickLocationCode: string;
  pickLocationName: string;
  sourceLocationId?: string | null;
  sourceLocationCode?: string | null;
  sourceLocationName?: string | null;
  minQty: number;
  maxQty: number;
  replenishUnitQty?: number | null;
  currentPickAvailable: number;
  enabled: boolean;
  remark?: string | null;
  updatedAt: string;
}

export interface SaveReplenishRuleRequest {
  warehouseId: string;
  materialId: string;
  pickLocationId: string;
  sourceLocationId?: string | null;
  minQty: number;
  maxQty: number;
  replenishUnitQty?: number | null;
  enabled: boolean;
  remark?: string | null;
}

export interface ReplenishRuleQuery {
  warehouseId?: string;
  enabled?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export type ReplenishTaskStatus = 'Open' | 'InProgress' | 'Completed' | 'Cancelled';

export interface ReplenishTaskDto {
  id: string;
  taskNo: string;
  ruleId: string;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  fromLocationId: string;
  fromLocationCode: string;
  fromLocationName: string;
  toLocationId: string;
  toLocationCode: string;
  toLocationName: string;
  lotNo: string;
  planQty: number;
  actualQty: number;
  status: ReplenishTaskStatus | string;
  movePostingId?: string | null;
  completedBy?: string | null;
  completedByName?: string | null;
  completedAt?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface ReplenishTaskQuery {
  warehouseId?: string;
  status?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface ScanReplenishRequest {
  warehouseId?: string | null;
  ruleId?: string | null;
}

export interface ScanReplenishResultDto {
  evaluatedRules: number;
  generatedCount: number;
  skippedExistingTaskCount: number;
  skippedSufficientStockCount: number;
  skippedNoSourceStockCount: number;
  tasks: ReplenishTaskDto[];
}

export interface ExecuteReplenishTaskRequest {
  qty?: number;
  remark?: string;
}

export interface MaterialCategoryOptionItem {
  id: string;
  code: string;
  name: string;
}
