export type QmsNcSourceStage =
  | 'IQC'
  | 'IPQC'
  | 'FQC'
  | 'OQC'
  | 'CustomerComplaint';

export type QmsNcSeverity = 'critical' | 'major' | 'minor';
export type QmsNcStatus = 'Open' | 'UnderReview' | 'Disposed' | 'Closed';
export type QmsNcDisposition =
  | 'return'
  | 'concession'
  | 'scrap'
  | 'rework'
  | 'sort';

export type QmsCapaStatus =
  | 'Open'
  | 'Investigating'
  | 'Actioning'
  | 'Verifying'
  | 'Closed';
export type QmsCapaActionType = 'containment' | 'corrective' | 'preventive';
export type QmsCapaActionStatus = 'Pending' | 'Done' | 'Verified';
export type QmsSupplierGrade = 'A' | 'B' | 'C' | 'D';
export type QmsTrendGranularity = 'day' | 'week' | 'month';

export const NC_STAGE_OPTIONS: Array<{ value: QmsNcSourceStage; label: string }> = [
  { value: 'IQC', label: 'IQC 来料检验' },
  { value: 'IPQC', label: 'IPQC 过程检验' },
  { value: 'FQC', label: 'FQC 成品检验' },
  { value: 'OQC', label: 'OQC 出货检验' },
  { value: 'CustomerComplaint', label: '客户投诉' },
];

export const NC_SEVERITY_OPTIONS: Array<{ value: QmsNcSeverity; label: string }> = [
  { value: 'critical', label: '严重 (Critical)' },
  { value: 'major', label: '一般 (Major)' },
  { value: 'minor', label: '轻微 (Minor)' },
];

export const NC_DISPOSITION_OPTIONS: Array<{ value: QmsNcDisposition; label: string }> = [
  { value: 'return', label: '退货 (Return)' },
  { value: 'concession', label: '让步接收 (Concession)' },
  { value: 'scrap', label: '报废 (Scrap)' },
  { value: 'rework', label: '返工 (Rework)' },
  { value: 'sort', label: '挑选 (Sort)' },
];

export const CAPA_ACTION_TYPE_OPTIONS: Array<{ value: QmsCapaActionType; label: string }> = [
  { value: 'containment', label: '围堵措施 (D3)' },
  { value: 'corrective', label: '纠正措施 (D5)' },
  { value: 'preventive', label: '预防措施 (D7)' },
];

export interface QmsAttachmentItem {
  name: string;
  url: string;
  fileId?: string | null;
  contentType?: string | null;
  size?: number | null;
}

export interface NcQuery {
  page?: number;
  pageSize?: number;
  sourceStage?: string;
  severity?: string;
  status?: string;
  materialId?: string;
  partnerId?: string;
  startDate?: string;
  endDate?: string;
  keyword?: string;
}

export interface NcDto {
  id: string;
  ncNo: string;
  sourceStage: QmsNcSourceStage;
  sourceDocPage?: string | null;
  sourceDocId?: string | null;
  sourceDocNo?: string | null;
  severity: QmsNcSeverity;
  materialId: string;
  materialCode?: string | null;
  materialName?: string | null;
  partnerId?: string | null;
  partnerName?: string | null;
  lotNo?: string | null;
  warehouseId?: string | null;
  warehouseName?: string | null;
  locationId?: string | null;
  locationName?: string | null;
  defectQty: number;
  defectCode?: string | null;
  defectName?: string | null;
  description?: string | null;
  status: QmsNcStatus;
  disposition?: QmsNcDisposition | null;
  dispositionReason?: string | null;
  freezeLockId?: string | null;
  freezeLockStatus?: string | null;
  reviewId?: string | null;
  reviewNo?: string | null;
  capaId?: string | null;
  capaNo?: string | null;
  ownerUserId?: string | null;
  ownerUserName?: string | null;
  dueDate?: string | null;
  closedBy?: string | null;
  closedAt?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface CreateNcRequest {
  ncNo?: string;
  sourceStage: QmsNcSourceStage;
  sourceDocPage?: string;
  sourceDocId?: string;
  sourceDocNo?: string;
  severity: QmsNcSeverity;
  materialId: string;
  partnerId?: string | null;
  lotNo?: string | null;
  warehouseId?: string | null;
  locationId?: string | null;
  defectQty: number;
  defectCode?: string | null;
  defectName?: string | null;
  description?: string | null;
  freezeLockId?: string | null;
  reviewId?: string | null;
  ownerUserId?: string | null;
  dueDate?: string | null;
  createInventoryFreeze?: boolean;
}

export interface CreateNcFromSourceRequest {
  sourceDocPage: 'qm_nonconforming_review' | 'pur_iqc' | 'inv_lock';
  sourceDocId?: string;
  sourceLineId?: string;
  reviewId?: string;
  freezeLockId?: string;
  sourceStage?: QmsNcSourceStage;
  severity?: QmsNcSeverity;
  defectCode?: string;
  defectName?: string;
  description?: string;
  createInventoryFreeze?: boolean;
}

export interface DisposeNcRequest {
  disposition: QmsNcDisposition;
  reason?: string;
}

export interface EscalateNcToCapaRequest {
  title?: string;
  problemDesc?: string;
  containmentAction?: string;
  ownerUserId?: string | null;
  dueDate?: string | null;
}

export interface CapaQuery {
  page?: number;
  pageSize?: number;
  status?: string;
  ncId?: string;
  ownerUserId?: string;
  escalated?: boolean;
  overdueOnly?: boolean;
  keyword?: string;
}

export interface CapaActionDto {
  id: string;
  capaId: string;
  actionType: QmsCapaActionType;
  description: string;
  assigneeUserId?: string | null;
  assigneeUserName?: string | null;
  dueDate?: string | null;
  status: QmsCapaActionStatus;
  evidenceAttachments: QmsAttachmentItem[];
  taskId?: string | null;
  completedAt?: string | null;
  createdAt: string;
}

export interface CapaDto {
  id: string;
  capaNo: string;
  ncId?: string | null;
  ncNo?: string | null;
  title: string;
  problemDesc?: string | null;
  containmentAction?: string | null;
  rootCause?: string | null;
  correctivePlan?: string | null;
  preventivePlan?: string | null;
  verificationResult?: string | null;
  attachments: QmsAttachmentItem[];
  status: QmsCapaStatus;
  ownerUserId?: string | null;
  ownerUserName?: string | null;
  dueDate?: string | null;
  escalated: boolean;
  taskId?: string | null;
  verifiedBy?: string | null;
  verifiedAt?: string | null;
  closedBy?: string | null;
  closedAt?: string | null;
  createdAt: string;
  updatedAt: string;
  actions: CapaActionDto[];
}

export interface CreateCapaActionRequest {
  actionType: QmsCapaActionType;
  description: string;
  assigneeUserId?: string | null;
  dueDate?: string | null;
  evidenceAttachments?: QmsAttachmentItem[];
}

export interface CreateCapaRequest {
  capaNo?: string;
  ncId?: string | null;
  title: string;
  problemDesc?: string | null;
  containmentAction?: string | null;
  rootCause?: string | null;
  correctivePlan?: string | null;
  preventivePlan?: string | null;
  verificationResult?: string | null;
  attachments?: QmsAttachmentItem[];
  ownerUserId?: string | null;
  dueDate?: string | null;
  actions?: CreateCapaActionRequest[];
}

export interface UpdateCapaRequest {
  title?: string;
  problemDesc?: string | null;
  containmentAction?: string | null;
  rootCause?: string | null;
  correctivePlan?: string | null;
  preventivePlan?: string | null;
  verificationResult?: string | null;
  attachments?: QmsAttachmentItem[];
  ownerUserId?: string | null;
  dueDate?: string | null;
}

export interface AdvanceCapaStageRequest {
  problemDesc?: string | null;
  containmentAction?: string | null;
  rootCause?: string | null;
  correctivePlan?: string | null;
  preventivePlan?: string | null;
  verificationResult?: string | null;
  attachments?: QmsAttachmentItem[];
}

export interface CompleteCapaActionRequest {
  evidenceAttachments?: QmsAttachmentItem[];
  note?: string;
}

export interface CapaOverdueScanResult {
  scannedAt: string;
  escalatedCapaCount: number;
  escalatedActionCount: number;
  createdWarningTaskCount: number;
  escalatedCapaIds: string[];
  escalatedActionIds: string[];
}

export interface SupplierQualityQuery {
  page?: number;
  pageSize?: number;
  period?: string;
  partnerId?: string;
  grade?: string;
  warningOnly?: boolean;
  suspendedOnly?: boolean;
  keyword?: string;
}

export interface SupplierQualityDto {
  id: string;
  partnerId: string;
  partnerCode?: string | null;
  partnerName?: string | null;
  period: string;
  periodStart: string;
  periodEnd: string;
  totalLots: number;
  passedLots: number;
  rejectedLots: number;
  totalInspectQty: number;
  qualifiedQty: number;
  unqualifiedQty: number;
  lotPassRate: number;
  lotRejectRate: number;
  ncCount: number;
  criticalNcCount: number;
  score: number;
  grade: QmsSupplierGrade;
  warningFlag: boolean;
  qualificationSuspended: boolean;
  suspendReason?: string | null;
  calculatedAt: string;
}

export interface CalculateSupplierQualityRequest {
  period?: string;
  periodStart: string;
  periodEnd: string;
  partnerId?: string | null;
}

export interface ToggleSupplierSuspensionRequest {
  suspended: boolean;
  reason?: string;
}

export interface SupplierSuspensionStatusDto {
  partnerId: string;
  qualificationSuspended: boolean;
  suspendReason?: string | null;
  latestPeriod?: string | null;
  latestGrade?: string | null;
  latestScore?: number | null;
}

export interface QualityReportQuery {
  startDate?: string;
  endDate?: string;
  stage?: string;
  materialId?: string;
  partnerId?: string;
  granularity?: QmsTrendGranularity;
}

export interface QualityStageSummaryItem {
  stage: QmsNcSourceStage;
  inspectionLots: number;
  passedLots: number;
  failedLots: number;
  lotPassRate: number;
  inspectQty: number;
  qualifiedQty: number;
  unqualifiedQty: number;
  qtyPassRate: number;
  ncCount: number;
  ncDefectQty: number;
  openNcCount: number;
  closedNcCount: number;
}

export interface QualityReportSummaryDto {
  startDate: string;
  endDate: string;
  totalInspectionLots: number;
  totalPassedLots: number;
  totalFailedLots: number;
  overallLotPassRate: number;
  totalInspectQty: number;
  totalQualifiedQty: number;
  totalUnqualifiedQty: number;
  overallQtyPassRate: number;
  totalNcCount: number;
  totalNcDefectQty: number;
  openNcCount: number;
  closedNcCount: number;
  stages: QualityStageSummaryItem[];
}

export interface QualityParetoItemDto {
  defectCode: string;
  defectName: string;
  ncCount: number;
  defectQty: number;
  sharePercent: number;
  cumulativeQty: number;
  cumulativePercent: number;
}

export interface QualityParetoDto {
  startDate: string;
  endDate: string;
  stage?: string | null;
  totalNcCount: number;
  totalDefectQty: number;
  items: QualityParetoItemDto[];
}

export interface QualityTrendPointDto {
  periodKey: string;
  inspectionLots: number;
  passedLots: number;
  failedLots: number;
  lotPassRate: number;
  inspectQty: number;
  qualifiedQty: number;
  unqualifiedQty: number;
  ncCount: number;
  ncDefectQty: number;
}

export interface QualityTrendDto {
  startDate: string;
  endDate: string;
  granularity: QmsTrendGranularity;
  stage?: string | null;
  points: QualityTrendPointDto[];
}

export interface PartnerOptionItem {
  id: string;
  code: string;
  name: string;
  isSupplier?: boolean;
  isCustomer?: boolean;
}
