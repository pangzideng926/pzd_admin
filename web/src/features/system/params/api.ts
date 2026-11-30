import { http } from '@/app/http';
import type {
  ParamModuleGroupDto,
  ParamQuery,
  ParamValueDto,
  ParamValueSaveRequest,
} from './types';

export const paramsApi = {
  getGrouped(query?: ParamQuery): Promise<ParamModuleGroupDto[]> {
    return http.get<ParamModuleGroupDto[]>('/params', { params: query });
  },
  getValues(key: string): Promise<ParamValueDto[]> {
    return http.get<ParamValueDto[]>(`/params/${encodeURIComponent(key)}/values`);
  },
  upsertValue(key: string, data: ParamValueSaveRequest): Promise<ParamValueDto> {
    return http.put<ParamValueDto>(
      `/params/${encodeURIComponent(key)}/values`,
      data,
    );
  },
  deleteValue(id: string): Promise<void> {
    return http.delete<void>(`/params/values/${id}`);
  },
};
