import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  PushLogDto,
  PushLogListQuery,
  TransitionListQuery,
  TransitionRuleDto,
  TransitionSaveRequest,
} from '@/shared/lowcode';

export interface RetryPushLogResult {
  retried?: boolean;
  status?: string;
  targetId?: string | null;
  taskId?: string | null;
  message?: string;
  [key: string]: unknown;
}

export interface ScanSchedulesResult {
  triggered?: number;
  rulesScanned?: number;
  message?: string;
  [key: string]: unknown;
}

/** 低代码单据流转规则与自动推单日志接口（对应 /api/v1/lc/transitions/*） */
export const lowcodeTransitionsApi = {
  list(query?: TransitionListQuery): Promise<PagedResult<TransitionRuleDto>> {
    return http.get<PagedResult<TransitionRuleDto>>('/lc/transitions', {
      params: query,
    });
  },
  all(): Promise<TransitionRuleDto[]> {
    return http.get<TransitionRuleDto[]>('/lc/transitions/all');
  },
  byPage(pageCode: string): Promise<TransitionRuleDto[]> {
    if (typeof http?.get !== 'function') {
      return Promise.resolve([]);
    }
    return http.get<TransitionRuleDto[]>(
      `/lc/transitions/by-page/${encodeURIComponent(pageCode)}`,
    );
  },
  get(id: string): Promise<TransitionRuleDto> {
    return http.get<TransitionRuleDto>(
      `/lc/transitions/${encodeURIComponent(id)}`,
    );
  },
  create(data: TransitionSaveRequest): Promise<TransitionRuleDto> {
    return http.post<TransitionRuleDto>('/lc/transitions', data);
  },
  update(id: string, data: TransitionSaveRequest): Promise<TransitionRuleDto> {
    return http.put<TransitionRuleDto>(
      `/lc/transitions/${encodeURIComponent(id)}`,
      data,
    );
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/lc/transitions/${encodeURIComponent(id)}`);
  },
  pushLogs(query?: PushLogListQuery): Promise<PagedResult<PushLogDto>> {
    return http.get<PagedResult<PushLogDto>>('/lc/transitions/push-logs', {
      params: query,
    });
  },
  retryPushLog(id: string): Promise<RetryPushLogResult> {
    return http.post<RetryPushLogResult>(
      `/lc/transitions/push-logs/${encodeURIComponent(id)}/retry`,
    );
  },
  scanSchedules(): Promise<ScanSchedulesResult> {
    return http.post<ScanSchedulesResult>('/lc/transitions/scan-schedules');
  },
};
