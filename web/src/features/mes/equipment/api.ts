import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  AndonActionRequest,
  AndonCallQuery,
  AndonStatsDto,
  ChangeEquipmentStatusRequest,
  CompleteMaintenanceRecordRequest,
  CreateAndonCallRequest,
  DowntimeLogQuery,
  EquipmentOptionDto,
  EquipmentQuery,
  GenerateDueMaintenanceResultDto,
  MaintenancePlanQuery,
  MaintenanceRecordQuery,
  MesAndonCallDto,
  MesDowntimeLogDto,
  MesEquipmentDto,
  MesMaintenancePlanDto,
  MesMaintenanceRecordDto,
  MesOeeOverviewDto,
  MesOeeQuery,
  SaveEquipmentRequest,
  SaveMaintenancePlanRequest,
  ScanAndonEscalationsResultDto,
} from './types';

export const mesEquipmentApi = {
  getPage(query: EquipmentQuery): Promise<PagedResult<MesEquipmentDto>> {
    return http.get<PagedResult<MesEquipmentDto>>('/mes/equipment', { params: query });
  },

  getOptions(): Promise<EquipmentOptionDto[]> {
    return http.get<EquipmentOptionDto[]>('/mes/equipment/options');
  },

  create(payload: SaveEquipmentRequest): Promise<MesEquipmentDto> {
    return http.post<MesEquipmentDto>('/mes/equipment', payload);
  },

  update(id: string, payload: SaveEquipmentRequest): Promise<MesEquipmentDto> {
    return http.put<MesEquipmentDto>(`/mes/equipment/${encodeURIComponent(id)}`, payload);
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(`/mes/equipment/${encodeURIComponent(id)}`);
  },

  bindWorkCenter(id: string, workCenterId?: string | null): Promise<MesEquipmentDto> {
    return http.post<MesEquipmentDto>(
      `/mes/equipment/${encodeURIComponent(id)}/bind-work-center`,
      { workCenterId: workCenterId || null },
    );
  },

  changeStatus(id: string, payload: ChangeEquipmentStatusRequest): Promise<MesEquipmentDto> {
    return http.post<MesEquipmentDto>(
      `/mes/equipment/${encodeURIComponent(id)}/status`,
      payload,
    );
  },

  getDowntimes(query: DowntimeLogQuery): Promise<PagedResult<MesDowntimeLogDto>> {
    return http.get<PagedResult<MesDowntimeLogDto>>('/mes/equipment/downtimes', {
      params: query,
    });
  },

  getMaintenancePlans(
    query: MaintenancePlanQuery,
  ): Promise<PagedResult<MesMaintenancePlanDto>> {
    return http.get<PagedResult<MesMaintenancePlanDto>>('/mes/equipment/maintenance/plans', {
      params: query,
    });
  },

  createMaintenancePlan(
    payload: SaveMaintenancePlanRequest,
  ): Promise<MesMaintenancePlanDto> {
    return http.post<MesMaintenancePlanDto>('/mes/equipment/maintenance/plans', payload);
  },

  updateMaintenancePlan(
    id: string,
    payload: SaveMaintenancePlanRequest,
  ): Promise<MesMaintenancePlanDto> {
    return http.put<MesMaintenancePlanDto>(
      `/mes/equipment/maintenance/plans/${encodeURIComponent(id)}`,
      payload,
    );
  },

  removeMaintenancePlan(id: string): Promise<void> {
    return http.delete<void>(
      `/mes/equipment/maintenance/plans/${encodeURIComponent(id)}`,
    );
  },

  generateDueMaintenance(asOfDate?: string): Promise<GenerateDueMaintenanceResultDto> {
    return http.post<GenerateDueMaintenanceResultDto>(
      '/mes/equipment/maintenance/generate-due',
      asOfDate ? { asOfDate } : {},
    );
  },

  getMaintenanceRecords(
    query: MaintenanceRecordQuery,
  ): Promise<PagedResult<MesMaintenanceRecordDto>> {
    return http.get<PagedResult<MesMaintenanceRecordDto>>(
      '/mes/equipment/maintenance/records',
      { params: query },
    );
  },

  completeMaintenanceRecord(
    id: string,
    payload: CompleteMaintenanceRecordRequest,
  ): Promise<MesMaintenanceRecordDto> {
    return http.post<MesMaintenanceRecordDto>(
      `/mes/equipment/maintenance/records/${encodeURIComponent(id)}/complete`,
      payload,
    );
  },

  getOee(query: MesOeeQuery): Promise<MesOeeOverviewDto> {
    return http.get<MesOeeOverviewDto>('/mes/equipment/oee', { params: query });
  },
};

export const mesAndonApi = {
  getCalls(query: AndonCallQuery): Promise<PagedResult<MesAndonCallDto>> {
    return http.get<PagedResult<MesAndonCallDto>>('/mes/andon/calls', { params: query });
  },

  createCall(payload: CreateAndonCallRequest): Promise<MesAndonCallDto> {
    return http.post<MesAndonCallDto>('/mes/andon/calls', payload);
  },

  acknowledge(id: string, payload?: AndonActionRequest): Promise<MesAndonCallDto> {
    return http.post<MesAndonCallDto>(
      `/mes/andon/calls/${encodeURIComponent(id)}/acknowledge`,
      payload ?? {},
    );
  },

  resolve(id: string, payload?: AndonActionRequest): Promise<MesAndonCallDto> {
    return http.post<MesAndonCallDto>(
      `/mes/andon/calls/${encodeURIComponent(id)}/resolve`,
      payload ?? {},
    );
  },

  close(id: string, payload?: AndonActionRequest): Promise<MesAndonCallDto> {
    return http.post<MesAndonCallDto>(
      `/mes/andon/calls/${encodeURIComponent(id)}/close`,
      payload ?? {},
    );
  },

  scanEscalations(): Promise<ScanAndonEscalationsResultDto> {
    return http.post<ScanAndonEscalationsResultDto>('/mes/andon/scan-escalations', {});
  },

  getStats(query?: {
    startDate?: string;
    endDate?: string;
    workCenterId?: string;
    callType?: string;
  }): Promise<AndonStatsDto> {
    return http.get<AndonStatsDto>('/mes/andon/stats', { params: query });
  },
};
