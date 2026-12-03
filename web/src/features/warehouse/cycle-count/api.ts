import { http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  CycleCountAbcQuery,
  CycleCountRuleDto,
  CycleCountRunLogDto,
  CycleCountVarianceEvalResultDto,
  GenerateDueCycleCountRequest,
  GenerateDueCycleCountResultDto,
  MaterialAbcDto,
  RecalculateAbcRequest,
  RecalculateAbcResultDto,
  SaveCycleCountRuleRequest,
  UpsertMaterialAbcRequest,
} from './types';

export const CYCLE_COUNT_PERMISSIONS = {
  Select: 'wms:cycle_count:select',
  Update: 'wms:cycle_count:update',
  Generate: 'wms:cycle_count:generate',
} as const;

export const cycleCountApi = {
  listAbc(query?: CycleCountAbcQuery): Promise<PagedResult<MaterialAbcDto>> {
    return http.get<PagedResult<MaterialAbcDto>>('/wms/cycle-count/abc', {
      params: query,
    });
  },

  upsertAbc(payload: UpsertMaterialAbcRequest): Promise<MaterialAbcDto> {
    return http.put<MaterialAbcDto>('/wms/cycle-count/abc', payload);
  },

  recalculateAbc(
    payload?: RecalculateAbcRequest,
  ): Promise<RecalculateAbcResultDto> {
    return http.post<RecalculateAbcResultDto>(
      '/wms/cycle-count/abc/recalculate',
      payload ?? {},
    );
  },

  listRules(warehouseId?: string): Promise<CycleCountRuleDto[]> {
    return http.get<CycleCountRuleDto[]>('/wms/cycle-count/rules', {
      params: warehouseId ? { warehouseId } : undefined,
    });
  },

  createRule(payload: SaveCycleCountRuleRequest): Promise<CycleCountRuleDto> {
    return http.post<CycleCountRuleDto>('/wms/cycle-count/rules', payload);
  },

  updateRule(
    id: string,
    payload: SaveCycleCountRuleRequest,
  ): Promise<CycleCountRuleDto> {
    return http.put<CycleCountRuleDto>(
      `/wms/cycle-count/rules/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deleteRule(id: string): Promise<void> {
    return http.delete<void>(`/wms/cycle-count/rules/${encodeURIComponent(id)}`);
  },

  generateDuePlans(
    payload?: GenerateDueCycleCountRequest,
  ): Promise<GenerateDueCycleCountResultDto> {
    return http.post<GenerateDueCycleCountResultDto>(
      '/wms/cycle-count/generate-due',
      payload ?? {},
    );
  },

  listRunLogs(query?: {
    warehouseId?: string;
    abcClass?: string;
    page?: number;
    pageSize?: number;
  }): Promise<PagedResult<CycleCountRunLogDto>> {
    return http.get<PagedResult<CycleCountRunLogDto>>(
      '/wms/cycle-count/run-logs',
      { params: query },
    );
  },

  evaluateVariance(
    planId: string,
    assigneeUserId?: string,
  ): Promise<CycleCountVarianceEvalResultDto> {
    return http.post<CycleCountVarianceEvalResultDto>(
      `/wms/cycle-count/evaluate-variance/${encodeURIComponent(planId)}`,
      assigneeUserId ? { assigneeUserId } : {},
    );
  },
};

export const cycleCountMasterDataApi = {
  listMaterials: barcodeMasterDataApi.listMaterials,
  listWarehouses: barcodeMasterDataApi.listWarehouses,
};
