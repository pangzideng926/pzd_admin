export type AbcClass = 'A' | 'B' | 'C';

export interface MaterialAbcDto {
  id: string;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  materialId: string;
  materialCode: string;
  materialName: string;
  materialSpec?: string | null;
  abcClass: AbcClass;
  cycleDays: number;
  varianceThresholdQty: number;
  varianceThresholdPct: number;
  lastCountedAt?: string | null;
  nextCountDate?: string | null;
  isDue: boolean;
  autoClassified: boolean;
  remark?: string | null;
  updatedAt: string;
}

export interface CycleCountAbcQuery {
  warehouseId?: string;
  abcClass?: string;
  dueOnly?: boolean;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

export interface UpsertMaterialAbcRequest {
  materialId: string;
  warehouseId?: string | null;
  abcClass: AbcClass;
  cycleDays?: number;
  varianceThresholdQty?: number;
  varianceThresholdPct?: number;
  nextCountDate?: string;
  remark?: string;
}

export interface RecalculateAbcRequest {
  warehouseId?: string | null;
  lookbackDays?: number;
  metric?: 'qty' | 'frequency';
  classAThresholdPct?: number;
  classBThresholdPct?: number;
  overwriteManual?: boolean;
}

export interface RecalculateAbcResultDto {
  totalEvaluated: number;
  classACount: number;
  classBCount: number;
  classCCount: number;
  skippedManualCount: number;
  calculatedAt: string;
}

export interface CycleCountRuleDto {
  id: string;
  ruleName: string;
  warehouseId?: string | null;
  warehouseCode?: string | null;
  warehouseName?: string | null;
  abcClass: AbcClass;
  cycleDays: number;
  maxItemsPerPlan: number;
  varianceThresholdQty: number;
  varianceThresholdPct: number;
  enabled: boolean;
  lastRunAt?: string | null;
  updatedAt: string;
}

export interface SaveCycleCountRuleRequest {
  id?: string;
  ruleName: string;
  warehouseId?: string | null;
  abcClass: AbcClass;
  cycleDays: number;
  maxItemsPerPlan: number;
  varianceThresholdQty: number;
  varianceThresholdPct: number;
  enabled: boolean;
}

export interface GenerateDueCycleCountRequest {
  warehouseId?: string | null;
  abcClass?: AbcClass;
  ruleId?: string;
  asOfDate?: string;
  maxItemsPerPlan?: number;
  freezeEnabled?: boolean;
  autoAudit?: boolean;
}

export interface GeneratedCyclePlanInfoDto {
  warehouseId: string;
  warehouseName: string;
  planId: string;
  planNo: string;
  abcClass?: string | null;
  itemCount: number;
  alreadyGeneratedToday: boolean;
}

export interface GenerateDueCycleCountResultDto {
  runDate: string;
  generatedCount: number;
  skippedIdempotentCount: number;
  totalItemCount: number;
  plans: GeneratedCyclePlanInfoDto[];
}

export interface CycleCountRunLogDto {
  id: string;
  ruleId?: string | null;
  warehouseId: string;
  warehouseCode: string;
  warehouseName: string;
  abcClass?: string | null;
  generatedPlanId: string;
  generatedPlanNo: string;
  itemCount: number;
  runAt: string;
  runDate: string;
  triggeredBy: string;
  triggeredByName?: string | null;
  remark?: string | null;
}

export interface CycleCountVarianceLineEvalDto {
  lineId: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  locationId?: string | null;
  locationCode?: string | null;
  lotNo: string;
  abcClass: AbcClass;
  bookQty: number;
  countedQty: number;
  diffQty: number;
  diffPct: number;
  varianceThresholdQty: number;
  varianceThresholdPct: number;
  needsRecount: boolean;
  reason?: string | null;
}

export interface CycleCountVarianceEvalResultDto {
  planId: string;
  planNo: string;
  warehouseId: string;
  totalLines: number;
  exceededCount: number;
  recountRequired: boolean;
  createdTaskId?: string | null;
  lines: CycleCountVarianceLineEvalDto[];
}
