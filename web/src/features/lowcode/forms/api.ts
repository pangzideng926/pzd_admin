import { http } from '@/app/http';
import type { PageQuery, PagedResult } from '@/shared/api/types';

export interface LowCodeFormDto {
  id: string;
  code: string;
  name: string;
  status: number;
  version: number;
  designJson: string;
  schemaJson?: string | null;
  listJson?: string | null;
  publishedAt?: string | null;
  menuId?: string | null;
  createdAt?: string;
  updatedAt?: string;
}

export interface LowCodeFormSaveRequest {
  code?: string;
  name: string;
  designJson: string;
  schemaJson?: string;
  listJson?: string;
}

export interface PublishChangeItem {
  kind?: string;
  type?: string;
  target?: string;
  table?: string;
  column?: string;
  description?: string;
  message?: string;
  destructive?: boolean;
  isDestructive?: boolean;
}

export interface PublishPreviewResponse {
  hasDestructiveChanges: boolean;
  changes: Array<PublishChangeItem | string>;
}

export interface PublishFormRequest {
  parentMenuId?: string | null;
  confirmDestructive: boolean;
}

export const lowcodeFormsApi = {
  page(query?: PageQuery & { status?: number }): Promise<PagedResult<LowCodeFormDto>> {
    return http.get<PagedResult<LowCodeFormDto>>('/lowcode/forms', { params: query });
  },
  all(): Promise<LowCodeFormDto[]> {
    return http.get<LowCodeFormDto[]>('/lowcode/forms/all');
  },
  get(id: string): Promise<LowCodeFormDto> {
    return http.get<LowCodeFormDto>(`/lowcode/forms/${id}`);
  },
  create(data: LowCodeFormSaveRequest): Promise<LowCodeFormDto> {
    return http.post<LowCodeFormDto>('/lowcode/forms', data);
  },
  update(id: string, data: LowCodeFormSaveRequest): Promise<LowCodeFormDto> {
    return http.put<LowCodeFormDto>(`/lowcode/forms/${id}`, data);
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/lowcode/forms/${id}`);
  },
  publishPreview(id: string): Promise<PublishPreviewResponse> {
    return http.post<PublishPreviewResponse>(`/lowcode/forms/${id}/publish-preview`);
  },
  publish(id: string, data: PublishFormRequest): Promise<unknown> {
    return http.post<unknown>(`/lowcode/forms/${id}/publish`, data);
  },
};
