import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  AqlSwitchStateDto,
  GateLogDto,
  GateLogQuery,
  GateOverrideDto,
  GateOverrideQuery,
  InspectPlanDto,
  InspectPlanQuery,
  QualityGateCheckRequest,
  QualityGateResult,
  SamplingCalculateRequest,
  SamplingCalculateResult,
  SaveGateOverrideRequest,
  SaveInspectPlanRequest,
} from './types';

export const qmsEngineApi = {
  // B6-01 检验方案
  getPlans(query?: InspectPlanQuery): Promise<PagedResult<InspectPlanDto>> {
    return http.get<PagedResult<InspectPlanDto>>('/qms/inspect-plans', {
      params: query,
    });
  },

  getPlanById(id: string): Promise<InspectPlanDto> {
    return http.get<InspectPlanDto>(
      `/qms/inspect-plans/${encodeURIComponent(id)}`,
    );
  },

  createPlan(payload: SaveInspectPlanRequest): Promise<InspectPlanDto> {
    return http.post<InspectPlanDto>('/qms/inspect-plans', payload);
  },

  updatePlan(
    id: string,
    payload: SaveInspectPlanRequest,
  ): Promise<InspectPlanDto> {
    return http.put<InspectPlanDto>(
      `/qms/inspect-plans/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deletePlan(id: string): Promise<void> {
    return http.delete<void>(`/qms/inspect-plans/${encodeURIComponent(id)}`);
  },

  auditPlan(id: string): Promise<InspectPlanDto> {
    return http.post<InspectPlanDto>(
      `/qms/inspect-plans/${encodeURIComponent(id)}/audit`,
      {},
    );
  },

  invalidatePlan(id: string): Promise<InspectPlanDto> {
    return http.post<InspectPlanDto>(
      `/qms/inspect-plans/${encodeURIComponent(id)}/invalidate`,
      {},
    );
  },

  createNewVersion(id: string): Promise<InspectPlanDto> {
    return http.post<InspectPlanDto>(
      `/qms/inspect-plans/${encodeURIComponent(id)}/new-version`,
      {},
    );
  },

  // B6-02 GB/T 2828.1 抽样试算与严宽状态
  calculateSampling(
    payload: SamplingCalculateRequest,
  ): Promise<SamplingCalculateResult> {
    return http.post<SamplingCalculateResult>(
      '/qms/sampling/calculate',
      payload,
    );
  },

  getSwitchState(params: {
    stage: string;
    materialId: string;
    partnerId?: string;
  }): Promise<AqlSwitchStateDto> {
    return http.get<AqlSwitchStateDto>('/qms/sampling/switch-state', {
      params,
    });
  },

  // B6-05 统一质量门禁豁免与审计日志
  getOverrides(
    query?: GateOverrideQuery,
  ): Promise<PagedResult<GateOverrideDto>> {
    return http.get<PagedResult<GateOverrideDto>>('/qms/gates/overrides', {
      params: query,
    });
  },

  createOverride(payload: SaveGateOverrideRequest): Promise<GateOverrideDto> {
    return http.post<GateOverrideDto>('/qms/gates/overrides', payload);
  },

  updateOverride(
    id: string,
    payload: SaveGateOverrideRequest,
  ): Promise<GateOverrideDto> {
    return http.put<GateOverrideDto>(
      `/qms/gates/overrides/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deleteOverride(id: string): Promise<void> {
    return http.delete<void>(
      `/qms/gates/overrides/${encodeURIComponent(id)}`,
    );
  },

  getLogs(query?: GateLogQuery): Promise<PagedResult<GateLogDto>> {
    return http.get<PagedResult<GateLogDto>>('/qms/gates/logs', {
      params: query,
    });
  },

  checkGate(payload: QualityGateCheckRequest): Promise<QualityGateResult> {
    return http.post<QualityGateResult>('/qms/gates/check', payload);
  },
};
