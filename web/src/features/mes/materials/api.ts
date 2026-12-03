import { http } from '@/app/http';
import { lowcodeRuntimeApi } from '@/features/lowcode/runtime/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  AuditProdIssueRequest,
  BackflushExecutionResultDto,
  BackflushLogDto,
  BackflushLogQuery,
  BackflushRequest,
  CreateProdIssueRequest,
  CreateProdReturnRequest,
  InspectProdReturnRequest,
  IssuePullCandidateLineDto,
  LocationOptionItem,
  ProdIssueDto,
  ProdIssueQuery,
  ProdReturnDto,
  ProdReturnQuery,
  WipBalanceDto,
  WipLedgerDto,
  WipLedgerQuery,
  WipQuery,
  WorkOrderWipSummaryDto,
} from './types';

function readStr(rec: Record<string, unknown>, ...keys: string[]): string {
  for (const key of keys) {
    const val = rec[key];
    if (val !== undefined && val !== null) {
      return String(val);
    }
  }
  return '';
}

export const mesMaterialApi = {
  // 领料 / 补料
  getIssues(query: ProdIssueQuery): Promise<PagedResult<ProdIssueDto>> {
    return http.get<PagedResult<ProdIssueDto>>('/mes/materials/issues', {
      params: query,
    });
  },

  getIssueById(id: string): Promise<ProdIssueDto> {
    return http.get<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(id)}`,
    );
  },

  getIssuePullCandidates(
    workOrderId: string,
  ): Promise<IssuePullCandidateLineDto[]> {
    return http.get<IssuePullCandidateLineDto[]>(
      '/mes/materials/issues/pull-candidates',
      { params: { workOrderId } },
    );
  },

  createIssue(payload: CreateProdIssueRequest): Promise<ProdIssueDto> {
    return http.post<ProdIssueDto>('/mes/materials/issues', payload);
  },

  deleteIssue(id: string): Promise<void> {
    return http.delete<void>(
      `/mes/materials/issues/${encodeURIComponent(id)}`,
    );
  },

  reserveIssue(id: string): Promise<ProdIssueDto> {
    return http.post<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(id)}/reserve`,
      {},
    );
  },

  auditIssue(
    id: string,
    payload?: AuditProdIssueRequest,
  ): Promise<ProdIssueDto> {
    return http.post<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(id)}/audit`,
      payload ?? {},
    );
  },

  unauditIssue(id: string): Promise<ProdIssueDto> {
    return http.post<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(id)}/unaudit`,
      {},
    );
  },

  cancelIssue(id: string): Promise<ProdIssueDto> {
    return http.post<ProdIssueDto>(
      `/mes/materials/issues/${encodeURIComponent(id)}/cancel`,
      {},
    );
  },

  // 退料
  getReturns(query: ProdReturnQuery): Promise<PagedResult<ProdReturnDto>> {
    return http.get<PagedResult<ProdReturnDto>>('/mes/materials/returns', {
      params: query,
    });
  },

  getReturnById(id: string): Promise<ProdReturnDto> {
    return http.get<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(id)}`,
    );
  },

  createReturn(payload: CreateProdReturnRequest): Promise<ProdReturnDto> {
    return http.post<ProdReturnDto>('/mes/materials/returns', payload);
  },

  deleteReturn(id: string): Promise<void> {
    return http.delete<void>(
      `/mes/materials/returns/${encodeURIComponent(id)}`,
    );
  },

  inspectReturn(
    id: string,
    payload: InspectProdReturnRequest,
  ): Promise<ProdReturnDto> {
    return http.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(id)}/inspect`,
      payload,
    );
  },

  auditReturn(id: string): Promise<ProdReturnDto> {
    return http.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(id)}/audit`,
      {},
    );
  },

  unauditReturn(id: string): Promise<ProdReturnDto> {
    return http.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(id)}/unaudit`,
      {},
    );
  },

  cancelReturn(id: string): Promise<ProdReturnDto> {
    return http.post<ProdReturnDto>(
      `/mes/materials/returns/${encodeURIComponent(id)}/cancel`,
      {},
    );
  },

  // 倒扣料
  getBackflushLogs(
    query: BackflushLogQuery,
  ): Promise<PagedResult<BackflushLogDto>> {
    return http.get<PagedResult<BackflushLogDto>>('/mes/backflush/logs', {
      params: query,
    });
  },

  executeBackflush(
    payload: BackflushRequest,
  ): Promise<BackflushExecutionResultDto> {
    return http.post<BackflushExecutionResultDto>(
      '/mes/backflush/execute',
      payload,
    );
  },

  reverseBackflush(reportOrCompletionId: string): Promise<BackflushLogDto[]> {
    return http.post<BackflushLogDto[]>(
      `/mes/backflush/reverse/${encodeURIComponent(reportOrCompletionId)}`,
      {},
    );
  },

  // WIP 在制余额与对账
  getWipPage(query: WipQuery): Promise<PagedResult<WipBalanceDto>> {
    return http.get<PagedResult<WipBalanceDto>>('/mes/wip', {
      params: query,
    });
  },

  getWipLedgers(query: WipLedgerQuery): Promise<PagedResult<WipLedgerDto>> {
    return http.get<PagedResult<WipLedgerDto>>('/mes/wip/ledgers', {
      params: query,
    });
  },

  getWorkOrderWipSummary(workOrderId: string): Promise<WorkOrderWipSummaryDto> {
    return http.get<WorkOrderWipSummaryDto>(
      `/mes/wip/work-orders/${encodeURIComponent(workOrderId)}/summary`,
    );
  },

  async listLocations(warehouseId?: string): Promise<LocationOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_location', {
      page: 1,
      pageSize: 200,
    });
    return (res.items ?? [])
      .map((r) => ({
        id: readStr(r, 'id'),
        warehouseId: readStr(r, 'warehouse_id', 'warehouseId'),
        code: readStr(r, 'code'),
        name: readStr(r, 'name'),
      }))
      .filter((loc) => !warehouseId || loc.warehouseId === warehouseId);
  },
};
