import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type { OutboxDto, OutboxQuery } from './types';

export const outboxApi = {
  page(query?: OutboxQuery): Promise<PagedResult<OutboxDto>> {
    return http.get<PagedResult<OutboxDto>>('/outbox', { params: query });
  },
  get(id: string): Promise<OutboxDto> {
    return http.get<OutboxDto>(`/outbox/${id}`);
  },
  retry(id: string): Promise<OutboxDto> {
    return http.post<OutboxDto>(`/outbox/${id}/retry`);
  },
};
