export type StageInspectStage = 'IPQC' | 'FQC' | 'OQC';
export type StageInspectSubType = 'first' | 'patrol' | 'final' | 'fqc' | 'oqc';
export type StageInspectResult = 'pending' | 'pass' | 'fail';

export const STAGE_INSPECT_OPTIONS: Array<{
  value: StageInspectStage;
  label: string;
}> = [
  { value: 'IPQC', label: 'IPQC 过程检验' },
  { value: 'FQC', label: 'FQC 完工检验' },
  { value: 'OQC', label: 'OQC 出货检验' },
];

export const IPQC_SUBTYPE_OPTIONS: Array<{
  value: StageInspectSubType;
  label: string;
}> = [
  { value: 'first', label: '首检 (First)' },
  { value: 'patrol', label: '巡检 (Patrol)' },
  { value: 'final', label: '末检 (Final)' },
];

export const STAGE_RESULT_OPTIONS: Array<{
  value: StageInspectResult;
  label: string;
}> = [
  { value: 'pending', label: '待检' },
  { value: 'pass', label: '合格' },
  { value: 'fail', label: '不合格' },
];

export const WIP_RELEASE_DISPOSITION_OPTIONS = [
  { value: 'rework', label: '返工/返修 (Rework)' },
  { value: 'concession', label: '让步放行 (Concession)' },
  { value: 'sort', label: '挑选放行 (Sort)' },
  { value: 'scrap', label: '报废隔离 (Scrap)' },
];

export interface StageInspectionItemDto {
  id: string;
  inspectionId: string;
  seq: number;
  planItemId?: string | null;
  inspectItemId?: string | null;
  itemCode: string;
  itemName: string;
  inspectType: 'quantitative' | 'qualitative' | string;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  defectLevel: string;
  isMandatory: boolean;
  sampleQty: number;
  measuredValue?: string | null;
  defectQty: number;
  itemResult: StageInspectResult;
  remark?: string | null;
}

export interface StageInspectionDto {
  id: string;
  inspectNo: string;
  stage: StageInspectStage;
  subType: StageInspectSubType;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  workOrderId?: string | null;
  woNo?: string | null;
  woOperationId?: string | null;
  stepSeq?: number | null;
  operationName?: string | null;
  reportId?: string | null;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerName?: string | null;
  lotNo?: string | null;
  planId?: string | null;
  planCode?: string | null;
  planName?: string | null;
  lotQty: number;
  sampleQty: number;
  ac?: number | null;
  re?: number | null;
  codeLetter?: string | null;
  severity: string;
  qualifiedQty: number;
  unqualifiedQty: number;
  result: StageInspectResult;
  isWipFrozen: boolean;
  wipFreezeReleased: boolean;
  wipReleasedBy?: string | null;
  wipReleasedByName?: string | null;
  wipReleasedAt?: string | null;
  wipReleaseNote?: string | null;
  ncId?: string | null;
  ncNo?: string | null;
  reviewId?: string | null;
  taskId?: string | null;
  inspectorId?: string | null;
  inspectorName?: string | null;
  inspectedAt?: string | null;
  remark?: string | null;
  createdAt: string;
  updatedAt: string;
  items: StageInspectionItemDto[];
}

export interface StageInspectionPageQuery {
  page?: number;
  pageSize?: number;
  stage?: string;
  subType?: string;
  result?: string;
  isWipFrozen?: boolean;
  workOrderId?: string;
  materialId?: string;
  partnerId?: string;
  keyword?: string;
}

export interface StageInspectionPreviewRequest {
  stage: StageInspectStage;
  materialId: string;
  partnerId?: string | null;
  lotQty: number;
}

export interface StageInspectionItemDraftDto {
  seq: number;
  planItemId?: string | null;
  inspectItemId?: string | null;
  itemCode: string;
  itemName: string;
  inspectType: string;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  defectLevel: string;
  isMandatory: boolean;
}

export interface StageInspectionPreviewDto {
  planId?: string | null;
  planCode?: string | null;
  planName?: string | null;
  samplingMode?: string | null;
  sampleQty: number;
  ac?: number | null;
  re?: number | null;
  codeLetter?: string | null;
  severity: string;
  description: string;
  items: StageInspectionItemDraftDto[];
}

export interface CreateStageInspectionRequest {
  stage: StageInspectStage;
  subType?: string | null;
  sourcePage?: string | null;
  sourceId?: string | null;
  sourceNo?: string | null;
  workOrderId?: string | null;
  woOperationId?: string | null;
  materialId?: string | null;
  partnerId?: string | null;
  lotNo?: string | null;
  lotQty?: number | null;
  remark?: string | null;
}

export interface JudgeStageInspectionItemRequest {
  itemId?: string;
  seq?: number;
  measuredValue?: string | null;
  defectQty: number;
  itemResult?: StageInspectResult;
  remark?: string | null;
}

export interface JudgeStageInspectionRequest {
  result: 'pass' | 'fail';
  qualifiedQty?: number | null;
  unqualifiedQty?: number | null;
  defectCode?: string | null;
  defectName?: string | null;
  defectDescription?: string | null;
  severity?: string | null;
  remark?: string | null;
  items?: JudgeStageInspectionItemRequest[];
}

export interface ReleaseWipFreezeRequest {
  disposition?: string | null;
  reason: string;
}

export interface StageWorkOrderOption {
  id: string;
  woNo: string;
  materialId: string;
  materialCode?: string;
  materialName?: string;
  planQty: number;
}

export interface StageDeliveryOption {
  id: string;
  docNo: string;
  partnerId?: string | null;
}
