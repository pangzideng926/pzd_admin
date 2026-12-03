export type QmsStage = 'IQC' | 'IPQC' | 'FQC' | 'OQC';
export type QmsGateStage = QmsStage | 'ALL';
export type QmsSamplingMode = 'fixed' | 'percent' | 'aql';
export type QmsInspectionLevel = 'I' | 'II' | 'III';
export type QmsAqlSeverity = 'Normal' | 'Tightened' | 'Reduced';
export type QmsInspectType = 'quantitative' | 'qualitative';
export type QmsDefectLevel = 'critical' | 'major' | 'minor';
export type QmsGateDecision = 'Pass' | 'Blocked' | 'Bypassed';

export const QMS_STAGE_OPTIONS: Array<{ value: QmsStage; label: string }> = [
  { value: 'IQC', label: 'IQC 来料检验' },
  { value: 'IPQC', label: 'IPQC 过程检验' },
  { value: 'FQC', label: 'FQC 成品检验' },
  { value: 'OQC', label: 'OQC 出货检验' },
];

export const QMS_SAMPLING_MODE_OPTIONS: Array<{ value: QmsSamplingMode; label: string }> = [
  { value: 'aql', label: 'GB/T 2828.1 AQL' },
  { value: 'fixed', label: '固定数量抽样' },
  { value: 'percent', label: '百分比抽样' },
];

export const QMS_LEVEL_OPTIONS: Array<{ value: QmsInspectionLevel; label: string }> = [
  { value: 'I', label: '一般检验水平 I' },
  { value: 'II', label: '一般检验水平 II' },
  { value: 'III', label: '一般检验水平 III' },
];

export const QMS_SEVERITY_OPTIONS: Array<{ value: QmsAqlSeverity; label: string }> = [
  { value: 'Normal', label: '正常检验 (Normal)' },
  { value: 'Tightened', label: '加严检验 (Tightened)' },
  { value: 'Reduced', label: '放宽检验 (Reduced)' },
];

export const QMS_AQL_VALUES = [
  0.065, 0.1, 0.15, 0.25, 0.4, 0.65, 1.0, 1.5, 2.5, 4.0, 6.5,
] as const;

export interface InspectPlanItemDto {
  id: string;
  planId: string;
  seq: number;
  inspectItemId?: string | null;
  itemCode: string;
  itemName: string;
  inspectType: QmsInspectType;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  samplingMode?: QmsSamplingMode | null;
  aql?: number | null;
  defectLevel: QmsDefectLevel;
  isMandatory: boolean;
}

export interface InspectPlanDto {
  id: string;
  planCode: string;
  planName: string;
  stage: QmsStage;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  materialCategoryId?: string | null;
  materialCategoryName?: string | null;
  partnerId?: string | null;
  partnerCode?: string | null;
  partnerName?: string | null;
  version: string;
  docStatus: number;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
  samplingMode: QmsSamplingMode;
  inspectionLevel: QmsInspectionLevel;
  defaultAql: number;
  fixedSampleQty?: number | null;
  samplePercent?: number | null;
  remark?: string | null;
  auditedBy?: string | null;
  auditedAt?: string | null;
  createdAt: string;
  updatedAt: string;
  items: InspectPlanItemDto[];
}

export interface InspectPlanQuery {
  page?: number;
  pageSize?: number;
  stage?: string;
  docStatus?: number;
  materialId?: string;
  materialCategoryId?: string;
  partnerId?: string;
  keyword?: string;
}

export interface SaveInspectPlanItemRequest {
  seq: number;
  inspectItemId?: string | null;
  itemCode: string;
  itemName: string;
  inspectType: QmsInspectType;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  samplingMode?: QmsSamplingMode | null;
  aql?: number | null;
  defectLevel: QmsDefectLevel;
  isMandatory: boolean;
}

export interface SaveInspectPlanRequest {
  planCode: string;
  planName: string;
  stage: QmsStage;
  materialId?: string | null;
  materialCategoryId?: string | null;
  partnerId?: string | null;
  version?: string;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
  samplingMode: QmsSamplingMode;
  inspectionLevel: QmsInspectionLevel;
  defaultAql: number;
  fixedSampleQty?: number | null;
  samplePercent?: number | null;
  remark?: string | null;
  items: SaveInspectPlanItemRequest[];
}

export interface SamplingCalculateRequest {
  samplingMode: QmsSamplingMode;
  lotSize: number;
  inspectionLevel?: QmsInspectionLevel;
  aql?: number;
  severity?: QmsAqlSeverity;
  fixedSampleQty?: number;
  samplePercent?: number;
  planId?: string;
  stage?: QmsStage;
  materialId?: string;
  partnerId?: string;
}

export interface SamplingCalculateResult {
  samplingMode: QmsSamplingMode;
  lotSize: number;
  sampleQty: number;
  isFullInspection: boolean;
  codeLetter?: string | null;
  redirectedCodeLetter?: string | null;
  inspectionLevel?: QmsInspectionLevel | null;
  severity?: QmsAqlSeverity | null;
  aql?: number | null;
  ac?: number | null;
  re?: number | null;
  description: string;
}

export interface AqlRecentResultItem {
  accepted: boolean;
  docNo?: string | null;
  evaluatedAt: string;
}

export interface AqlSwitchStateDto {
  id: string;
  stage: QmsStage;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerCode?: string | null;
  partnerName?: string | null;
  currentSeverity: QmsAqlSeverity;
  consecutiveAccepted: number;
  consecutiveTightenedRejected: number;
  discontinueSuggested: boolean;
  lastEvaluatedAt?: string | null;
  recentResults: AqlRecentResultItem[];
}

export interface GateOverrideQuery {
  page?: number;
  pageSize?: number;
  stage?: string;
  materialId?: string;
  partnerId?: string;
  status?: number;
}

export interface GateOverrideDto {
  id: string;
  stage: QmsGateStage;
  materialId?: string | null;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerCode?: string | null;
  partnerName?: string | null;
  isBypassed: boolean;
  reason?: string | null;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
  status: number;
  createdAt: string;
  updatedAt: string;
}

export interface SaveGateOverrideRequest {
  stage: QmsGateStage;
  materialId?: string | null;
  partnerId?: string | null;
  isBypassed: boolean;
  reason?: string | null;
  effectiveFrom?: string | null;
  effectiveTo?: string | null;
  status: number;
}

export interface GateLogQuery {
  page?: number;
  pageSize?: number;
  stage?: string;
  decision?: string;
  materialId?: string;
  partnerId?: string;
  keyword?: string;
}

export interface GateLogDto {
  id: string;
  stage: QmsStage;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerCode?: string | null;
  partnerName?: string | null;
  decision: QmsGateDecision;
  bypassReason?: string | null;
  planId?: string | null;
  planCode?: string | null;
  inspectionId?: string | null;
  operatorId?: string | null;
  operatorName?: string | null;
  evaluatedAt: string;
  detailMessage?: string | null;
}

export interface QualityGateCheckRequest {
  stage: QmsStage;
  materialId: string;
  partnerId?: string | null;
  sourcePage?: string;
  sourceNo?: string;
  inspectionConclusion?: string;
  requirePlan?: boolean;
}

export interface QualityGateResult {
  allowed: boolean;
  decision: QmsGateDecision;
  planId?: string | null;
  inspectionId?: string | null;
  logId?: string | null;
  message: string;
}
