import { http } from '@/app/http';
import type { PageQuery, PagedResult } from '@/shared/api/types';
import type {
  DataSourceRef,
  FieldPermissionMode,
  PageConfig,
  PageDto,
  PageVersionDto,
  PublishPreviewDto,
} from '@/shared/lowcode';

/** 页面配置保存请求 */
export interface PageSaveRequest {
  config?: PageConfig;
  draftJson?: string;
}

/** 页面发布请求 */
export interface PublishPageRequest {
  confirmDestructive: boolean;
}

/** 运行时页面元数据 */
export interface RuntimeMetaDto {
  pageId: string;
  code: string;
  name: string;
  version: number;
  config: PageConfig;
  fieldPermissions?: Record<string, FieldPermissionMode>;
  permissions?: string[];
}

/** 运行时条件筛选操作符 */
export type RuntimeConditionOp =
  | 'contains'
  | 'eq'
  | 'neq'
  | 'gt'
  | 'lt'
  | 'between'
  | 'isEmpty';

/** 运行时查询条件 */
export interface RuntimeCondition {
  field: string;
  op: RuntimeConditionOp;
  value?: unknown;
  valueEnd?: unknown;
}

/** 运行时分页查询请求 */
export interface RuntimePageRequest {
  page: number;
  pageSize: number;
  keyword?: string;
  conditions?: RuntimeCondition[];
  sortBy?: string;
  sortDesc?: boolean;
}

/** 运行时数据记录 */
export type RuntimeRecord = Record<string, unknown>;

/** 运行时选项项 */
export interface RuntimeOptionItem {
  value: string;
  label: string;
  raw?: Record<string, unknown>;
}

/** 运行时选项查询请求 */
export interface RuntimeOptionsRequest {
  source: DataSourceRef;
  keyword?: string;
  page?: number;
  pageSize?: number;
  values?: string[];
}

/** 运行时选项查询响应 */
export interface RuntimeOptionsResponse {
  items: RuntimeOptionItem[];
  total: number;
}

/** 低代码页面配置与发布接口 */
export const lowcodePagesApi = {
  page(query?: PageQuery & { status?: number }): Promise<PagedResult<PageDto>> {
    return http.get<PagedResult<PageDto>>('/lc/pages', { params: query });
  },
  all(status?: number): Promise<PageDto[]> {
    return http.get<PageDto[]>('/lc/pages/all', {
      params: status !== undefined ? { status } : undefined,
    });
  },
  get(id: string): Promise<PageDto> {
    return http.get<PageDto>(`/lc/pages/${encodeURIComponent(id)}`);
  },
  versions(id: string): Promise<PageVersionDto[]> {
    return http.get<PageVersionDto[]>(`/lc/pages/${encodeURIComponent(id)}/versions`);
  },
  create(data: PageSaveRequest): Promise<PageDto> {
    return http.post<PageDto>('/lc/pages', data);
  },
  update(id: string, data: PageSaveRequest): Promise<PageDto> {
    return http.put<PageDto>(`/lc/pages/${encodeURIComponent(id)}`, data);
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/lc/pages/${encodeURIComponent(id)}`);
  },
  publishPreview(id: string): Promise<PublishPreviewDto> {
    return http.post<PublishPreviewDto>(`/lc/pages/${encodeURIComponent(id)}/publish-preview`);
  },
  publish(id: string, data: PublishPageRequest): Promise<PageDto> {
    return http.post<PageDto>(`/lc/pages/${encodeURIComponent(id)}/publish`, data);
  },
};

/** 低代码运行时业务数据接口 */
export const lowcodeRuntimeApi = {
  getMeta(code: string): Promise<RuntimeMetaDto> {
    return http.get<RuntimeMetaDto>(`/lc/${encodeURIComponent(code)}/meta`);
  },
  page(code: string, body: RuntimePageRequest): Promise<PagedResult<RuntimeRecord>> {
    return http.post<PagedResult<RuntimeRecord>>(
      `/lc/${encodeURIComponent(code)}/page`,
      body,
    );
  },
  getRecord(code: string, id: string): Promise<RuntimeRecord> {
    return http.get<RuntimeRecord>(
      `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
    );
  },
  createRecord(
    code: string,
    payload: Record<string, unknown>,
  ): Promise<{ id: string }> {
    return http.post<{ id: string }>(`/lc/${encodeURIComponent(code)}`, payload);
  },
  updateRecord(
    code: string,
    id: string,
    payload: Record<string, unknown>,
  ): Promise<void> {
    return http.put<void>(
      `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
      payload,
    );
  },
  deleteRecords(code: string, ids: string[]): Promise<void> {
    return http.delete<void>(`/lc/${encodeURIComponent(code)}`, {
      data: { ids },
    });
  },
  queryOptions(req: RuntimeOptionsRequest): Promise<RuntimeOptionsResponse> {
    return http.post<RuntimeOptionsResponse>('/lc/options', req);
  },
};
