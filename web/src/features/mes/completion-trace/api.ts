import { http } from '@/app/http';
import { lowcodeRuntimeApi } from '@/features/lowcode/runtime/api';
import type { PagedResult } from '@/shared/api/types';
import type {
  AuditCompletionReceiptRequest,
  CompletionLocationOptionItem,
  CompletionReceiptDto,
  CompletionReceiptQuery,
  CreateCompletionReceiptRequest,
  GenealogyBackwardTraceResultDto,
  GenealogyForwardTraceResultDto,
  GenealogyTraceQuery,
  RecallFreezeRequest,
  RecallFreezeResultDto,
  RecallReportDto,
  UpdateCompletionReceiptRequest,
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

export const mesCompletionApi = {
  getPage(
    query: CompletionReceiptQuery,
  ): Promise<PagedResult<CompletionReceiptDto>> {
    return http.get<PagedResult<CompletionReceiptDto>>('/mes/completions', {
      params: query,
    });
  },

  getById(id: string): Promise<CompletionReceiptDto> {
    return http.get<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(id)}`,
    );
  },

  create(
    payload: CreateCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return http.post<CompletionReceiptDto>('/mes/completions', payload);
  },

  update(
    id: string,
    payload: UpdateCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return http.put<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(id)}`,
      payload,
    );
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(`/mes/completions/${encodeURIComponent(id)}`);
  },

  audit(
    id: string,
    payload?: AuditCompletionReceiptRequest,
  ): Promise<CompletionReceiptDto> {
    return http.post<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(id)}/audit`,
      payload ?? {},
    );
  },

  unaudit(id: string): Promise<CompletionReceiptDto> {
    return http.post<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(id)}/unaudit`,
      {},
    );
  },

  cancel(id: string): Promise<CompletionReceiptDto> {
    return http.post<CompletionReceiptDto>(
      `/mes/completions/${encodeURIComponent(id)}/cancel`,
      {},
    );
  },

  async listLocations(
    warehouseId?: string,
  ): Promise<CompletionLocationOptionItem[]> {
    const res = await lowcodeRuntimeApi.page('md_location', {
      page: 1,
      pageSize: 200,
    });
    const list = res.items.map((item) => ({
      id: readStr(item, 'id'),
      code: readStr(item, 'code'),
      name: readStr(item, 'name'),
      warehouseId: readStr(item, 'warehouseId', 'warehouse_id'),
    }));
    return warehouseId
      ? list.filter((loc) => loc.warehouseId === warehouseId)
      : list;
  },
};

export const mesGenealogyApi = {
  forwardTrace(
    query: GenealogyTraceQuery,
  ): Promise<GenealogyForwardTraceResultDto> {
    return http.get<GenealogyForwardTraceResultDto>('/mes/genealogy/forward', {
      params: query,
    });
  },

  backwardTrace(
    query: GenealogyTraceQuery,
  ): Promise<GenealogyBackwardTraceResultDto> {
    return http.get<GenealogyBackwardTraceResultDto>(
      '/mes/genealogy/backward',
      {
        params: query,
      },
    );
  },

  getRecallReport(query: GenealogyTraceQuery): Promise<RecallReportDto> {
    return http.get<RecallReportDto>('/mes/genealogy/recall-report', {
      params: query,
    });
  },

  exportRecallReport(query: GenealogyTraceQuery): Promise<Blob> {
    return http.get<Blob>('/mes/genealogy/recall-report/export', {
      params: query,
      responseType: 'blob',
    });
  },

  freezeAffectedInventory(
    payload: RecallFreezeRequest,
  ): Promise<RecallFreezeResultDto> {
    return http.post<RecallFreezeResultDto>(
      '/mes/genealogy/recall-freeze',
      payload,
    );
  },
};
