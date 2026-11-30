import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  PrintFormFieldsDto,
  PrintRequestDto,
  PrintRequestPageQuery,
  PrintRequestStatusUpdateRequest,
  PrintRequestSubmitRequest,
  PrintSummaryItem,
  PrintTemplateDto,
  PrintTemplateQuery,
  PrintTemplateSaveRequest,
} from './types';

export const printTemplatesApi = {
  page(query?: PrintTemplateQuery): Promise<PagedResult<PrintTemplateDto>> {
    return http.get<PagedResult<PrintTemplateDto>>('/print/templates', {
      params: query,
    });
  },

  get(id: string): Promise<PrintTemplateDto> {
    return http.get<PrintTemplateDto>(
      `/print/templates/${encodeURIComponent(id)}`,
    );
  },

  getByCode(code: string): Promise<PrintTemplateDto> {
    return http.get<PrintTemplateDto>(
      `/print/templates/code/${encodeURIComponent(code)}`,
    );
  },

  byForm(formId: string): Promise<PrintTemplateDto[]> {
    return http.get<PrintTemplateDto[]>(
      `/print/templates/by-form/${encodeURIComponent(formId)}`,
    );
  },

  formFields(formId: string): Promise<PrintFormFieldsDto> {
    return http.get<PrintFormFieldsDto>(
      `/print/templates/form-fields/${encodeURIComponent(formId)}`,
    );
  },

  create(data: PrintTemplateSaveRequest): Promise<PrintTemplateDto> {
    return http.post<PrintTemplateDto>('/print/templates', data);
  },

  update(id: string, data: PrintTemplateSaveRequest): Promise<PrintTemplateDto> {
    return http.put<PrintTemplateDto>(
      `/print/templates/${encodeURIComponent(id)}`,
      data,
    );
  },

  remove(id: string): Promise<void> {
    return http.delete<void>(`/print/templates/${encodeURIComponent(id)}`);
  },
};

export const printRequestsApi = {
  submit(
    data: PrintRequestSubmitRequest,
  ): Promise<PrintRequestDto & { duplicated?: boolean }> {
    return http.post<PrintRequestDto & { duplicated?: boolean }>(
      '/print/requests',
      data,
    );
  },

  updateStatus(
    id: string,
    data: PrintRequestStatusUpdateRequest,
  ): Promise<PrintRequestDto> {
    return http.put<PrintRequestDto>(
      `/print/requests/${encodeURIComponent(id)}/status`,
      data,
    );
  },

  page(query?: PrintRequestPageQuery): Promise<PagedResult<PrintRequestDto>> {
    return http.get<PagedResult<PrintRequestDto>>('/print/requests', {
      params: query,
    });
  },

  summary(query: {
    bizType: string;
    bizIds: string[] | string;
  }): Promise<PrintSummaryItem[]> {
    return http.get<PrintSummaryItem[]>('/print/requests/summary', {
      params: {
        bizType: query.bizType,
        bizIds: Array.isArray(query.bizIds)
          ? query.bizIds.join(',')
          : query.bizIds,
      },
    });
  },
};
