import type { PageQuery } from '@/shared/api/types';

export type DispatchStatus = 'Dispatched' | 'InProgress' | 'Completed' | 'Cancelled';
export type ReportActionType = 'start' | 'complete' | 'reverse';

export interface DispatchQuery extends PageQuery {
  workCenterId?: string;
  workOrderId?: string;
  assigneeUserId?: string;
  scheduledDate?: string;
  status?: string;
}

export interface PendingDispatchQuery extends PageQuery {
  workCenterId?: string;
  workOrderId?: string;
  includeDispatched?: boolean;
}

export interface PendingDispatchOperationDto {
  workOrderId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  woPriority: number;
  woStatus: string;
  planStartDate?: string | null;
  planEndDate?: string | null;
  woOperationId: string;
  stepSeq: number;
  operationCode: string;
  operationName: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  setupMinutes: number;
  runMinutes: number;
  planQty: number;
  dispatchedQty: number;
  remainingDispatchQty: number;
  opStatus: string;
}

export interface DispatchItemInput {
  woOperationId?: string;
  workOrderId?: string;
  stepSeq?: number;
  workCenterId?: string;
  assigneeUserId?: string;
  scheduledDate?: string;
  shiftId?: string;
  priority?: number;
  planQty?: number;
  remark?: string;
}

export interface BatchDispatchRequest {
  items: DispatchItemInput[];
  defaultWorkCenterId?: string;
  defaultAssigneeUserId?: string;
  defaultScheduledDate?: string;
  defaultShiftId?: string;
}

export interface UpdateDispatchRequest {
  workCenterId?: string;
  assigneeUserId?: string;
  scheduledDate?: string;
  shiftId?: string;
  priority?: number;
  planQty?: number;
  remark?: string;
}

export interface MesDispatchDto {
  id: string;
  dispatchNo: string;
  workOrderId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  woOperationId: string;
  stepSeq: number;
  operationName: string;
  workCenterId: string;
  workCenterCode: string;
  workCenterName: string;
  dailyCapacityHours: number;
  assigneeUserId?: string | null;
  assigneeUserName?: string | null;
  scheduledDate: string;
  shiftId?: string | null;
  shiftName?: string | null;
  priority: number;
  planQty: number;
  estimatedHours: number;
  status: DispatchStatus | string;
  overCapacityWarning: boolean;
  capacityWarningMessage?: string | null;
  opGoodQty: number;
  opNgQty: number;
  opScrapQty: number;
  opStatus: string;
  remark?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface WorkCenterCapacityWarningDto {
  workCenterId: string;
  workCenterCode: string;
  workCenterName: string;
  scheduledDate: string;
  dailyCapacityHours: number;
  totalScheduledHours: number;
  exceededHours: number;
  message: string;
}

export interface BatchDispatchResultDto {
  dispatches: MesDispatchDto[];
  hasCapacityWarning: boolean;
  capacityWarnings: WorkCenterCapacityWarningDto[];
}

export interface MesOperatorOptionDto {
  id: string;
  account: string;
  name: string;
}

// ==================== 报工记录 ====================

export interface MesReportQuery extends PageQuery {
  workOrderId?: string;
  woOperationId?: string;
  workCenterId?: string;
  operatorId?: string;
  actionType?: string;
  isReversed?: boolean;
  dateFrom?: string;
  dateTo?: string;
}

export interface StartOperationRequest {
  workOrderId?: string;
  woNo?: string;
  woOperationId?: string;
  stepSeq?: number;
  dispatchId?: string;
  workCenterId?: string;
  operatorId?: string;
  startQty?: number;
  allowParallel?: boolean;
  remark?: string;
}

export interface CompleteReportRequest {
  workOrderId?: string;
  woNo?: string;
  woOperationId?: string;
  stepSeq?: number;
  dispatchId?: string;
  workCenterId?: string;
  operatorId?: string;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  workMinutes: number;
  barcodeCode?: string;
  defectReason?: string;
  allowParallel?: boolean;
  remark?: string;
}

export interface MesReportDto {
  id: string;
  reportNo: string;
  workOrderId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  woOperationId: string;
  stepSeq: number;
  operationCode: string;
  operationName: string;
  dispatchId?: string | null;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  operatorId: string;
  operatorName: string;
  actionType: ReportActionType | string;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  workMinutes: number;
  barcodeCode?: string | null;
  defectReason?: string | null;
  isReversed: boolean;
  reversalOfId?: string | null;
  occurredAt: string;
  idempotencyKey?: string | null;
  remark?: string | null;
  createdAt: string;
}

// ==================== 生产看板与异常 ====================

export interface MesBoardOverviewQuery {
  date?: string;
  workCenterId?: string;
  workOrderId?: string;
  status?: string;
}

export interface MesBoardSummaryDto {
  statDate: string;
  totalWorkOrders: number;
  releasedWorkOrders: number;
  inProgressWorkOrders: number;
  completedWorkOrders: number;
  pausedWorkOrders: number;
  totalPlanQty: number;
  totalCompletedQty: number;
  totalGoodQty: number;
  totalNgQty: number;
  totalScrapQty: number;
  overallAchievementRate: number;
  totalWipQty: number;
  openExceptionCount: number;
}

export interface MesBoardOperationProgressDto {
  woOperationId: string;
  stepSeq: number;
  operationCode: string;
  operationName: string;
  workCenterId?: string | null;
  workCenterName?: string | null;
  predecessorStepSeq?: number | null;
  planQty: number;
  inQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  wipQty: number;
  status: string;
}

export interface MesBoardWorkOrderProgressDto {
  workOrderId: string;
  woNo: string;
  materialId: string;
  materialCode: string;
  materialName: string;
  workCenterId?: string | null;
  workCenterName?: string | null;
  priority: number;
  status: string;
  planQty: number;
  completedQty: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  achievementRate: number;
  wipQty: number;
  planStartDate?: string | null;
  planEndDate?: string | null;
  operations: MesBoardOperationProgressDto[];
}

export interface MesBoardWorkCenterLoadDto {
  workCenterId: string;
  workCenterCode: string;
  workCenterName: string;
  centerType: string;
  dailyCapacityHours: number;
  dispatchedHours: number;
  remainingCapacityHours: number;
  loadRate: number;
  isOverloaded: boolean;
  activeDispatchCount: number;
  todayGoodQty: number;
  todayNgQty: number;
  todayScrapQty: number;
  todayWorkMinutes: number;
}

export interface MesBoardTodayReportStatsDto {
  statDate: string;
  startCount: number;
  completeCount: number;
  activeCompleteCount: number;
  reverseCount: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  workMinutes: number;
  yieldRate: number;
}

export interface MesBoardExceptionItemDto {
  id: string;
  title: string;
  content?: string | null;
  status: string;
  sourceId?: string | null;
  assigneeId: string;
  reporterId: string;
  dueAt?: string | null;
  createdAt: string;
}

export interface MesBoardOverviewDto {
  summary: MesBoardSummaryDto;
  todayReports: MesBoardTodayReportStatsDto;
  workOrders: MesBoardWorkOrderProgressDto[];
  workCenterLoads: MesBoardWorkCenterLoadDto[];
  recentExceptions: MesBoardExceptionItemDto[];
}

export interface ReportMesExceptionRequest {
  workOrderId?: string;
  woNo?: string;
  woOperationId?: string;
  stepSeq?: number;
  workCenterId?: string;
  exceptionType?: string;
  title: string;
  content?: string;
  assigneeId?: string;
  requireReporterConfirm?: boolean;
}

export interface MesExceptionTaskResultDto {
  id: string;
  title: string;
  status: string;
}
