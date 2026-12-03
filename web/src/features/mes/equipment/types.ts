import type { PageQuery } from '@/shared/api/types';

export type EquipmentStatus = 'Running' | 'Idle' | 'Maintenance' | 'Down' | 'Retired';
export type MaintenancePlanType = 'inspect' | 'maintain';
export type MaintenanceResult = 'normal' | 'abnormal';
export type AndonCallType = 'equipment' | 'material' | 'quality' | 'safety' | 'other';
export type AndonStatus = 'Open' | 'Acknowledged' | 'Escalated' | 'Resolved' | 'Closed';

export interface EquipmentQuery extends PageQuery {
  category?: string;
  status?: string;
  workCenterId?: string;
}

export interface SaveEquipmentRequest {
  equipmentCode: string;
  equipmentName: string;
  category?: string;
  model?: string;
  serialNo?: string;
  workCenterId?: string;
  status?: EquipmentStatus | string;
  purchaseDate?: string;
  warrantyUntil?: string;
  remark?: string;
}

export interface ChangeEquipmentStatusRequest {
  status: EquipmentStatus | string;
  reasonCode?: string;
  reasonName?: string;
  remark?: string;
}

export interface MesEquipmentDto {
  id: string;
  orgId: string;
  equipmentCode: string;
  equipmentName: string;
  category?: string | null;
  model?: string | null;
  serialNo?: string | null;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  status: EquipmentStatus | string;
  purchaseDate?: string | null;
  warrantyUntil?: string | null;
  remark?: string | null;
  activeDowntimeId?: string | null;
  activeDowntimeStartAt?: string | null;
  activeDowntimeReasonName?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface EquipmentOptionDto {
  id: string;
  equipmentCode: string;
  equipmentName: string;
  workCenterId?: string | null;
  workCenterName?: string | null;
  status: string;
}

export interface DowntimeLogQuery extends PageQuery {
  equipmentId?: string;
  workCenterId?: string;
  reasonCode?: string;
  startDate?: string;
  endDate?: string;
  onlyOpen?: boolean;
}

export interface MesDowntimeLogDto {
  id: string;
  equipmentId: string;
  equipmentCode: string;
  equipmentName: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  reasonCode: string;
  reasonName: string;
  startAt: string;
  endAt?: string | null;
  durationMinutes: number;
  andonCallId?: string | null;
  operatorId?: string | null;
  operatorName?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface MaintenancePlanQuery extends PageQuery {
  equipmentId?: string;
  planType?: string;
  enabled?: boolean;
}

export interface SaveMaintenancePlanRequest {
  planCode?: string;
  planName: string;
  equipmentId: string;
  planType: MaintenancePlanType | string;
  cycleDays: number;
  checklistJson?: string;
  nextDueDate?: string;
  assigneeUserId?: string;
  enabled?: boolean;
  remark?: string;
}

export interface MesMaintenancePlanDto {
  id: string;
  planCode: string;
  planName: string;
  equipmentId: string;
  equipmentCode: string;
  equipmentName: string;
  planType: MaintenancePlanType | string;
  cycleDays: number;
  checklistJson?: string | null;
  nextDueDate: string;
  lastExecutedAt?: string | null;
  assigneeUserId?: string | null;
  assigneeUserName?: string | null;
  enabled: boolean;
  remark?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface MaintenanceRecordQuery extends PageQuery {
  planId?: string;
  equipmentId?: string;
  planType?: string;
  status?: string;
  result?: string;
}

export interface CompleteMaintenanceRecordRequest {
  result: MaintenanceResult | string;
  checklistResultJson?: string;
  remark?: string;
  triggerEquipmentDown?: boolean;
}

export interface MesMaintenanceRecordDto {
  id: string;
  planId: string;
  planCode: string;
  planName: string;
  equipmentId: string;
  equipmentCode: string;
  equipmentName: string;
  planType: string;
  taskId?: string | null;
  dueDate: string;
  status: 'Pending' | 'Completed' | string;
  result?: string | null;
  checklistResultJson?: string | null;
  executedBy?: string | null;
  executedByName?: string | null;
  executedAt?: string | null;
  remark?: string | null;
  createdAt: string;
}

export interface GenerateDueMaintenanceResultDto {
  asOfDate: string;
  generatedCount: number;
  skippedCount: number;
  records: MesMaintenanceRecordDto[];
}

export interface AndonCallQuery extends PageQuery {
  callType?: string;
  status?: string;
  workCenterId?: string;
  equipmentId?: string;
  onlyActive?: boolean;
}

export interface CreateAndonCallRequest {
  callType: AndonCallType | string;
  workCenterId: string;
  equipmentId?: string;
  workOrderId?: string;
  description?: string;
  escalationTimeoutMinutes?: number;
  escalationUserIds?: string[];
  markEquipmentDown?: boolean;
}

export interface AndonActionRequest {
  note?: string;
  resumeEquipment?: boolean;
}

export interface MesAndonCallDto {
  id: string;
  callNo: string;
  callType: AndonCallType | string;
  callTypeName: string;
  workCenterId: string;
  workCenterCode: string;
  workCenterName: string;
  equipmentId?: string | null;
  equipmentCode?: string | null;
  equipmentName?: string | null;
  workOrderId?: string | null;
  woNo?: string | null;
  description?: string | null;
  status: AndonStatus | string;
  currentLevel: number;
  escalationTimeoutMinutes: number;
  escalationUserIds: string[];
  taskId?: string | null;
  reportedBy: string;
  reportedByName: string;
  reportedAt: string;
  acknowledgedBy?: string | null;
  acknowledgedByName?: string | null;
  acknowledgedAt?: string | null;
  resolvedBy?: string | null;
  resolvedByName?: string | null;
  resolvedAt?: string | null;
  closedBy?: string | null;
  closedByName?: string | null;
  closedAt?: string | null;
  responseSeconds?: number | null;
  resolveSeconds?: number | null;
  lastEscalatedAt?: string | null;
}

export interface ScanAndonEscalationsResultDto {
  asOfTime: string;
  scannedCount: number;
  escalatedCount: number;
  escalatedCalls: MesAndonCallDto[];
}

export interface AndonTypeStatDto {
  callType: string;
  callTypeName: string;
  count: number;
  activeCount: number;
  resolvedOrClosedCount: number;
  avgResponseSeconds: number;
  avgResolveSeconds: number;
}

export interface AndonStatsDto {
  totalCalls: number;
  openCalls: number;
  acknowledgedCalls: number;
  escalatedCalls: number;
  resolvedCalls: number;
  closedCalls: number;
  avgResponseSeconds: number;
  avgResolveSeconds: number;
  byType: AndonTypeStatDto[];
}

export interface MesOeeQuery {
  startDate?: string;
  endDate?: string;
  equipmentId?: string;
  workCenterId?: string;
}

export interface OeeDowntimeReasonDto {
  reasonCode: string;
  reasonName: string;
  minutes: number;
  count: number;
  ratio: number;
}

export interface EquipmentOeeItemDto {
  equipmentId: string;
  equipmentCode: string;
  equipmentName: string;
  status: string;
  workCenterId?: string | null;
  workCenterCode?: string | null;
  workCenterName?: string | null;
  plannedMinutes: number;
  downtimeMinutes: number;
  operatingMinutes: number;
  reportedWorkMinutes: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  totalOutputQty: number;
  availability: number;
  performanceRate: number;
  qualityRate: number;
  oee: number;
  availabilityPct: number;
  performanceRatePct: number;
  qualityRatePct: number;
  oeePct: number;
  downtimeByReason: OeeDowntimeReasonDto[];
}

export interface MesOeeOverviewDto {
  startDate: string;
  endDate: string;
  equipmentCount: number;
  plannedMinutes: number;
  downtimeMinutes: number;
  operatingMinutes: number;
  reportedWorkMinutes: number;
  goodQty: number;
  ngQty: number;
  scrapQty: number;
  totalOutputQty: number;
  availability: number;
  performanceRate: number;
  qualityRate: number;
  oee: number;
  availabilityPct: number;
  performanceRatePct: number;
  qualityRatePct: number;
  oeePct: number;
  downtimeByReason: OeeDowntimeReasonDto[];
  items: EquipmentOeeItemDto[];
}
