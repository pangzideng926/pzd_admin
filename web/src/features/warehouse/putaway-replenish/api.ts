import { http } from '@/app/http';
import { barcodeMasterDataApi } from '@/features/barcode/api';
import { lowcodeRuntimeApi } from '@/features/lowcode/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  MaterialCategoryOptionItem,
  PutawayLogDto,
  PutawayLogQuery,
  PutawayRecommendRequest,
  PutawayRecommendResultDto,
  PutawayRuleDto,
  PutawayRuleQuery,
  ReplenishRuleDto,
  ReplenishRuleQuery,
  ReplenishTaskDto,
  ReplenishTaskQuery,
  SavePutawayRuleRequest,
  SaveReplenishRuleRequest,
  ScanReplenishRequest,
  ScanReplenishResultDto,
  ExecuteReplenishTaskRequest,
} from './types';

export const PUTAWAY_PERMISSIONS = {
  Select: 'wms:putaway:select',
  Create: 'wms:putaway:create',
  Update: 'wms:putaway:update',
  Delete: 'wms:putaway:delete',
} as const;

export const REPLENISH_PERMISSIONS = {
  Select: 'wms:replenish:select',
  Create: 'wms:replenish:create',
  Update: 'wms:replenish:update',
  Delete: 'wms:replenish:delete',
  Other: 'wms:replenish:other',
} as const;

export const putawayApi = {
  listRules(query?: PutawayRuleQuery): Promise<PagedResult<PutawayRuleDto>> {
    return http.get<PagedResult<PutawayRuleDto>>('/wms/putaway/rules', {
      params: query,
    });
  },

  createRule(payload: SavePutawayRuleRequest): Promise<PutawayRuleDto> {
    return http.post<PutawayRuleDto>('/wms/putaway/rules', payload);
  },

  updateRule(id: string, payload: SavePutawayRuleRequest): Promise<PutawayRuleDto> {
    return http.put<PutawayRuleDto>(
      `/wms/putaway/rules/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deleteRule(id: string): Promise<void> {
    return http.delete<void>(`/wms/putaway/rules/${encodeURIComponent(id)}`);
  },

  recommend(payload: PutawayRecommendRequest): Promise<PutawayRecommendResultDto> {
    return http.post<PutawayRecommendResultDto>('/wms/putaway/recommend', payload);
  },

  listLogs(query?: PutawayLogQuery): Promise<PagedResult<PutawayLogDto>> {
    return http.get<PagedResult<PutawayLogDto>>('/wms/putaway/logs', {
      params: query,
    });
  },
};

export const replenishmentApi = {
  listRules(query?: ReplenishRuleQuery): Promise<PagedResult<ReplenishRuleDto>> {
    return http.get<PagedResult<ReplenishRuleDto>>('/wms/replenishment/rules', {
      params: query,
    });
  },

  createRule(payload: SaveReplenishRuleRequest): Promise<ReplenishRuleDto> {
    return http.post<ReplenishRuleDto>('/wms/replenishment/rules', payload);
  },

  updateRule(
    id: string,
    payload: SaveReplenishRuleRequest,
  ): Promise<ReplenishRuleDto> {
    return http.put<ReplenishRuleDto>(
      `/wms/replenishment/rules/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deleteRule(id: string): Promise<void> {
    return http.delete<void>(`/wms/replenishment/rules/${encodeURIComponent(id)}`);
  },

  scan(payload?: ScanReplenishRequest): Promise<ScanReplenishResultDto> {
    return http.post<ScanReplenishResultDto>(
      '/wms/replenishment/scan',
      payload ?? {},
    );
  },

  listTasks(query?: ReplenishTaskQuery): Promise<PagedResult<ReplenishTaskDto>> {
    return http.get<PagedResult<ReplenishTaskDto>>('/wms/replenishment/tasks', {
      params: query,
    });
  },

  executeTask(
    id: string,
    payload?: ExecuteReplenishTaskRequest,
  ): Promise<ReplenishTaskDto> {
    return http.post<ReplenishTaskDto>(
      `/wms/replenishment/tasks/${encodeURIComponent(id)}/execute`,
      payload ?? {},
    );
  },

  cancelTask(id: string, reason?: string): Promise<ReplenishTaskDto> {
    return http.post<ReplenishTaskDto>(
      `/wms/replenishment/tasks/${encodeURIComponent(id)}/cancel`,
      { reason },
    );
  },
};

export const putawayReplenishMasterDataApi = {
  listWarehouses: barcodeMasterDataApi.listWarehouses,
  listLocations: barcodeMasterDataApi.listLocations,
  listMaterials: barcodeMasterDataApi.listMaterials,
  listContainerTypes: barcodeMasterDataApi.listContainerTypes,
  async listMaterialCategories(): Promise<MaterialCategoryOptionItem[]> {
    try {
      const res = await lowcodeRuntimeApi.page('md_material_category', {
        page: 1,
        pageSize: 200,
      });
      return (res.items ?? []).map((item) => ({
        id: String(item.id ?? ''),
        code: String(item.code ?? ''),
        name: String(item.name ?? ''),
      }));
    } catch {
      return [];
    }
  },
};
