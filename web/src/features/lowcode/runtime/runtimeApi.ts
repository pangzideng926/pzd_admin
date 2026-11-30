import { http } from '@/app/http';
import type { PrintDataRecord } from '@/features/print/types';
import type {
  RuntimeCondition,
  RuntimeOptionItem,
  RuntimeOptionsRequest,
  RuntimeOptionsResponse,
  RuntimePageRequest,
  RuntimeRecord,
} from '../api';

/** 带后端全量汇总的运行时分页查询响应 */
export interface RuntimePageWithSummaryResult {
  items: RuntimeRecord[];
  total: number;
  page: number;
  pageSize: number;
  summary: Record<string, number | null>;
}

/** 运行时导出请求（支持 Excel / CSV） */
export interface RuntimeExportRequest {
  keyword?: string;
  conditions?: RuntimeCondition[];
  sortBy?: string;
  sortDesc?: boolean;
  ids?: string[];
  format?: 'csv' | 'xlsx';
}

/** 用户查询方案 DTO */
export interface UserSchemeDto {
  id: string;
  pageId: string;
  pageCode: string;
  name: string;
  queryJson: string;
  isDefault: boolean;
  sort: number;
  createdAt?: string;
  updatedAt?: string;
}

/** 新增/更新查询方案请求 */
export interface SaveUserSchemeRequest {
  name: string;
  queryJson?: string;
  query?: unknown;
  isDefault?: boolean;
  sort?: number;
}

/** 用户单列展示偏好 DTO */
export interface UserColumnItemDto {
  code: string;
  visible: boolean;
  width?: number | null;
  pin?: 'left' | 'right' | null;
}

/** 用户列展示偏好响应 DTO */
export interface UserColumnsDto {
  pageId: string;
  pageCode: string;
  columns: UserColumnItemDto[];
  showSystemFields: boolean;
  showPageSummary?: boolean | null;
  showTotalSummary?: boolean | null;
}

/** 保存用户列展示偏好请求 */
export interface SaveUserColumnsRequest {
  columns?: UserColumnItemDto[];
  columnsJson?: string;
  showSystemFields: boolean;
  showPageSummary?: boolean | null;
  showTotalSummary?: boolean | null;
}

/** 运行时带汇总分页请求参数 */
export interface RuntimePageWithSummaryRequest extends RuntimePageRequest {
  includeSummary?: boolean;
}

/** 支持动态 SQL 参数的数据源选项查询请求 */
export interface RuntimeOptionsWithParamsRequest extends RuntimeOptionsRequest {
  params?: Record<string, unknown>;
}

/** 触发浏览器 Blob 文件下载 */
export function triggerBlobDownload(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  try {
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** 用户查询方案接口 */
export const schemesApi = {
  list(code: string): Promise<UserSchemeDto[]> {
    return http.get<UserSchemeDto[]>(`/lc/${encodeURIComponent(code)}/schemes`);
  },
  create(code: string, req: SaveUserSchemeRequest): Promise<UserSchemeDto> {
    return http.post<UserSchemeDto>(
      `/lc/${encodeURIComponent(code)}/schemes`,
      req,
    );
  },
  update(
    code: string,
    id: string,
    req: SaveUserSchemeRequest,
  ): Promise<UserSchemeDto> {
    return http.put<UserSchemeDto>(
      `/lc/${encodeURIComponent(code)}/schemes/${encodeURIComponent(id)}`,
      req,
    );
  },
  remove(code: string, id: string): Promise<void> {
    return http.delete<void>(
      `/lc/${encodeURIComponent(code)}/schemes/${encodeURIComponent(id)}`,
    );
  },
};

/** 用户列展示偏好接口 */
export const columnsApi = {
  get(code: string): Promise<UserColumnsDto> {
    return http.get<UserColumnsDto>(`/lc/${encodeURIComponent(code)}/columns`);
  },
  save(code: string, req: SaveUserColumnsRequest): Promise<UserColumnsDto> {
    return http.put<UserColumnsDto>(
      `/lc/${encodeURIComponent(code)}/columns`,
      req,
    );
  },
};

/** 低代码运行时 Step 2 扩展接口客户端（不修改 ../api.ts） */
export const runtimeStep2Api = {
  pageWithSummary(
    code: string,
    body: RuntimePageWithSummaryRequest,
  ): Promise<RuntimePageWithSummaryResult> {
    return http.post<RuntimePageWithSummaryResult>(
      `/lc/${encodeURIComponent(code)}/page`,
      body,
    );
  },
  changeStatus(code: string, ids: string[], to: number): Promise<void> {
    return http.post<void>(`/lc/${encodeURIComponent(code)}/status`, {
      ids,
      to,
    });
  },
  executeAction(
    code: string,
    actionCode: string,
    ids: string[],
    payload?: Record<string, unknown>,
  ): Promise<unknown> {
    return http.post<unknown>(
      `/lc/${encodeURIComponent(code)}/actions/${encodeURIComponent(actionCode)}`,
      {
        ids,
        ...(payload !== undefined ? { payload } : {}),
      },
    );
  },
  exportCsv(code: string, body: RuntimeExportRequest): Promise<Blob> {
    return http.post<Blob>(
      `/lc/${encodeURIComponent(code)}/export`,
      { ...body, format: body.format ?? 'csv' },
      { responseType: 'blob' },
    );
  },
  exportExcel(code: string, body: RuntimeExportRequest): Promise<Blob> {
    return http.post<Blob>(
      `/lc/${encodeURIComponent(code)}/export`,
      { ...body, format: 'xlsx' },
      { responseType: 'blob' },
    );
  },
  getPrintData(code: string, ids: string[]): Promise<PrintDataRecord[]> {
    return http.post<PrintDataRecord[]>(
      `/lc/${encodeURIComponent(code)}/print-data`,
      { ids },
    );
  },
  queryOptionsWithParams(
    req: RuntimeOptionsWithParamsRequest,
  ): Promise<RuntimeOptionsResponse> {
    return http.post<RuntimeOptionsResponse>('/lc/options', req);
  },
  schemesApi,
  columnsApi,
};

export type { RuntimeOptionItem };
