import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  CleanLogsRequest,
  CleanLogsResponse,
  DiffLogDto,
  DiffLogQuery,
  ExLogDto,
  ExLogQuery,
  LoginLogDto,
  LoginLogQuery,
  LogType,
  OpLogDto,
  OpLogQuery,
} from './types';

export const logsApi = {
  pageLogin(query?: LoginLogQuery): Promise<PagedResult<LoginLogDto>> {
    return http.get<PagedResult<LoginLogDto>>('/logs/login', { params: query });
  },
  getLogin(id: string): Promise<LoginLogDto> {
    return http.get<LoginLogDto>(`/logs/login/${id}`);
  },

  pageOp(query?: OpLogQuery): Promise<PagedResult<OpLogDto>> {
    return http.get<PagedResult<OpLogDto>>('/logs/op', { params: query });
  },
  getOp(id: string): Promise<OpLogDto> {
    return http.get<OpLogDto>(`/logs/op/${id}`);
  },

  pageEx(query?: ExLogQuery): Promise<PagedResult<ExLogDto>> {
    return http.get<PagedResult<ExLogDto>>('/logs/ex', { params: query });
  },
  getEx(id: string): Promise<ExLogDto> {
    return http.get<ExLogDto>(`/logs/ex/${id}`);
  },

  pageDiff(query?: DiffLogQuery): Promise<PagedResult<DiffLogDto>> {
    return http.get<PagedResult<DiffLogDto>>('/logs/diff', { params: query });
  },
  getDiff(id: string): Promise<DiffLogDto> {
    return http.get<DiffLogDto>(`/logs/diff/${id}`);
  },

  exportLogs(type: LogType, query?: Record<string, unknown>): Promise<Blob> {
    return http.get<Blob>(`/logs/${type}/export`, {
      params: query,
      responseType: 'blob',
    });
  },

  cleanLogs(data: CleanLogsRequest): Promise<CleanLogsResponse> {
    return http.post<CleanLogsResponse>('/logs/clean', data);
  },
};
