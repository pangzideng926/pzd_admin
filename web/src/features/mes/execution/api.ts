import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  BatchDispatchRequest,
  BatchDispatchResultDto,
  CompleteReportRequest,
  DispatchQuery,
  MesBoardOverviewDto,
  MesBoardOverviewQuery,
  MesDispatchDto,
  MesExceptionTaskResultDto,
  MesOperatorOptionDto,
  MesReportDto,
  MesReportQuery,
  PendingDispatchOperationDto,
  PendingDispatchQuery,
  ReportMesExceptionRequest,
  StartOperationRequest,
  UpdateDispatchRequest,
} from './types';

export const mesDispatchApi = {
  getPage(query: DispatchQuery): Promise<PagedResult<MesDispatchDto>> {
    return http.get<PagedResult<MesDispatchDto>>('/mes/dispatch', { params: query });
  },

  getPending(
    query: PendingDispatchQuery,
  ): Promise<PagedResult<PendingDispatchOperationDto>> {
    return http.get<PagedResult<PendingDispatchOperationDto>>('/mes/dispatch/pending', {
      params: query,
    });
  },

  getOperators(): Promise<MesOperatorOptionDto[]> {
    return http.get<MesOperatorOptionDto[]>('/mes/dispatch/operators');
  },

  batchDispatch(payload: BatchDispatchRequest): Promise<BatchDispatchResultDto> {
    return http.post<BatchDispatchResultDto>('/mes/dispatch/batch', payload);
  },

  update(id: string, payload: UpdateDispatchRequest): Promise<MesDispatchDto> {
    return http.put<MesDispatchDto>(
      `/mes/dispatch/${encodeURIComponent(id)}`,
      payload,
    );
  },

  cancel(id: string, reason?: string): Promise<MesDispatchDto> {
    return http.post<MesDispatchDto>(
      `/mes/dispatch/${encodeURIComponent(id)}/cancel`,
      reason ? { reason } : {},
    );
  },
};

export const mesReportApi = {
  getPage(query: MesReportQuery): Promise<PagedResult<MesReportDto>> {
    return http.get<PagedResult<MesReportDto>>('/mes/reports', { params: query });
  },

  start(payload: StartOperationRequest): Promise<MesReportDto> {
    return http.post<MesReportDto>('/mes/reports/start', payload);
  },

  complete(payload: CompleteReportRequest): Promise<MesReportDto> {
    return http.post<MesReportDto>('/mes/reports/complete', payload);
  },

  reverse(id: string, reason?: string): Promise<MesReportDto> {
    return http.post<MesReportDto>(
      `/mes/reports/${encodeURIComponent(id)}/reverse`,
      reason ? { reason } : {},
    );
  },
};

export const mesBoardApi = {
  getOverview(query: MesBoardOverviewQuery): Promise<MesBoardOverviewDto> {
    return http.get<MesBoardOverviewDto>('/mes/board/overview', { params: query });
  },

  reportException(
    payload: ReportMesExceptionRequest,
  ): Promise<MesExceptionTaskResultDto> {
    return http.post<MesExceptionTaskResultDto>('/mes/board/exceptions', payload);
  },
};
