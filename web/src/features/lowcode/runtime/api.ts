import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type { FieldPermissionMode } from '@/shared/lowcode';

export interface LowCodeRuntimeColumnMeta {
  code: string;
  name: string;
  dataType: string;
  length?: number | null;
  precision?: number | null;
  scale?: number | null;
  required?: boolean;
  unique?: boolean;
  defaultValue?: string | null;
  dictCode?: string | null;
  sort?: number;
}

export interface LowCodeRuntimeTableMeta {
  id?: string;
  role: number | 'Main' | 'Detail';
  code: string;
  physicalName?: string;
  name: string;
  sort?: number;
  columns: LowCodeRuntimeColumnMeta[];
}

export interface LowCodeRuntimeMeta {
  formId: string;
  code: string;
  name: string;
  version: number;
  designJson: string;
  schemaJson?: string | null;
  listJson?: string | null;
  tables?: LowCodeRuntimeTableMeta[];
  fieldPermissions?: Record<string, FieldPermissionMode>;
}

export interface LowCodeRuntimePageRequest {
  page: number;
  pageSize: number;
  keyword?: string;
  filters?: Record<string, unknown>;
  sortBy?: string;
  sortDesc?: boolean;
}

export interface LowCodeRuntimeCreateResult {
  id: string;
}

export const lowcodeRuntimeApi = {
  getMeta(code: string): Promise<LowCodeRuntimeMeta> {
    return http.get<LowCodeRuntimeMeta>(
      `/lowcode/${encodeURIComponent(code)}/meta`,
    );
  },

  page(
    code: string,
    body: LowCodeRuntimePageRequest,
  ): Promise<PagedResult<Record<string, unknown>>> {
    return http.post<PagedResult<Record<string, unknown>>>(
      `/lowcode/${encodeURIComponent(code)}/page`,
      body,
    );
  },

  getRecord(code: string, id: string): Promise<Record<string, unknown>> {
    return http.get<Record<string, unknown>>(
      `/lowcode/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
    );
  },

  createRecord(
    code: string,
    payload: Record<string, unknown>,
  ): Promise<LowCodeRuntimeCreateResult> {
    return http.post<LowCodeRuntimeCreateResult>(
      `/lowcode/${encodeURIComponent(code)}`,
      payload,
    );
  },

  updateRecord(
    code: string,
    id: string,
    payload: Record<string, unknown>,
  ): Promise<void> {
    return http.put<void>(
      `/lowcode/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
      payload,
    );
  },

  deleteRecords(code: string, ids: string[]): Promise<void> {
    return http.delete<void>(`/lowcode/${encodeURIComponent(code)}`, {
      data: { ids },
    });
  },
};
