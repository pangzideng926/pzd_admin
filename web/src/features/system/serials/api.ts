import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  SerialRuleDto,
  SerialRulePageQuery,
  SerialRulePreviewDto,
  SerialRulePreviewRequest,
  SerialRuleSaveRequest,
} from './types';

export const serialRulesApi = {
  page(query?: SerialRulePageQuery): Promise<PagedResult<SerialRuleDto>> {
    return http.get<PagedResult<SerialRuleDto>>('/serial-rules', {
      params: query,
    });
  },
  get(id: string): Promise<SerialRuleDto> {
    return http.get<SerialRuleDto>(`/serial-rules/${id}`);
  },
  create(data: SerialRuleSaveRequest): Promise<SerialRuleDto> {
    return http.post<SerialRuleDto>('/serial-rules', data);
  },
  update(id: string, data: SerialRuleSaveRequest): Promise<SerialRuleDto> {
    return http.put<SerialRuleDto>(`/serial-rules/${id}`, data);
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/serial-rules/${id}`);
  },
  preview(
    code: string,
    data?: SerialRulePreviewRequest,
  ): Promise<SerialRulePreviewDto> {
    return http.post<SerialRulePreviewDto>(
      `/serial-rules/${encodeURIComponent(code)}/preview`,
      data ?? {},
    );
  },
};
