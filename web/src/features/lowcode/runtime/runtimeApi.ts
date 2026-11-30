import { http } from '@/app/http';
import type { PrintDataRecord } from '@/features/print/types';
import type { BatchActionResult, RuleWarningAckItem } from '@/shared/lowcode';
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

/** 上游明细行关联参数 */
export interface SourceLineLinkInput {
  fromId: string;
  fromLineId?: string | null;
  targetRowIndex?: number | null;
  qty?: number;
}

/** 上游单据关联参数（如 openPage 下推创建时同事务写入 lc_doc_link） */
export interface SourceLinkInput {
  fromPage: string;
  fromId: string;
  fromLineId?: string | null;
  qty?: number;
  ruleCode?: string | null;
  action?: string;
  lineLinks?: SourceLineLinkInput[];
}

/** 单张单据执行操作请求（POST /lc/{code}/{id}/actions/{actionCode}） */
export interface RuntimeActionExecuteRequest {
  idempotencyKey?: string;
  bizDedupKey?: string;
  acknowledgedWarnings?: string[];
  opinion?: string;
  reason?: string;
  resultNote?: string;
  detailCode?: string;
  lineId?: string | number;
  payload?: Record<string, unknown>;
}

/** 批量或自定义操作执行请求（POST /lc/{code}/actions/{actionCode}） */
export interface RuntimeBatchActionRequest extends RuntimeActionExecuteRequest {
  ids: string[];
}

/** 写命令可选配置 */
export interface PipelineRequestOptions {
  idempotencyKey?: string;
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

/** 生成用于命令管线重放保护的 UUID 幂等键 */
export function createIdempotencyKey(): string {
  if (
    typeof globalThis.crypto !== 'undefined' &&
    typeof globalThis.crypto.randomUUID === 'function'
  ) {
    return globalThis.crypto.randomUUID();
  }
  const rand = () => Math.floor(Math.random() * 0x10000).toString(16).padStart(4, '0');
  return `${rand()}${rand()}-${rand()}-4${rand().slice(1)}-${((8 + Math.floor(Math.random() * 4)).toString(16))}${rand().slice(1)}-${rand()}${rand()}${rand()}`;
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

/** 经过 13 步管线的新增单据请求（透传 Idempotency-Key） */
export function createRecordWithPipeline(
  code: string,
  payload: Record<string, unknown>,
  options?: PipelineRequestOptions,
): Promise<RuntimeRecord> {
  const idempotencyKey = options?.idempotencyKey ?? createIdempotencyKey();
  return http.post<RuntimeRecord>(`/lc/${encodeURIComponent(code)}`, payload, {
    headers: { 'Idempotency-Key': idempotencyKey },
  });
}

/** 经过 13 步管线的编辑单据请求（透传 Idempotency-Key 与 version/rowVersion） */
export function updateRecordWithPipeline(
  code: string,
  id: string,
  payload: Record<string, unknown>,
  options?: PipelineRequestOptions,
): Promise<RuntimeRecord> {
  const idempotencyKey = options?.idempotencyKey ?? createIdempotencyKey();
  return http.put<RuntimeRecord>(
    `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
    payload,
    {
      headers: { 'Idempotency-Key': idempotencyKey },
    },
  );
}

/** 经过 13 步管线的批量删除单据请求（透传 Idempotency-Key） */
export function deleteRecordsWithPipeline(
  code: string,
  ids: string[],
  options?: PipelineRequestOptions,
): Promise<void> {
  const idempotencyKey = options?.idempotencyKey ?? createIdempotencyKey();
  return http.delete<void>(`/lc/${encodeURIComponent(code)}`, {
    data: { ids },
    headers: { 'Idempotency-Key': idempotencyKey },
  });
}

/** 单张单据执行已配置操作（POST /lc/{code}/{id}/actions/{actionCode}） */
export function executeSingleAction(
  code: string,
  id: string,
  actionCode: string,
  req: RuntimeActionExecuteRequest = {},
  options?: PipelineRequestOptions,
): Promise<unknown> {
  const idempotencyKey =
    options?.idempotencyKey ?? req.idempotencyKey ?? createIdempotencyKey();
  return http.post<unknown>(
    `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}/actions/${encodeURIComponent(actionCode)}`,
    req,
    {
      headers: { 'Idempotency-Key': idempotencyKey },
    },
  );
}

/** 批量执行已配置操作（POST /lc/{code}/actions/{actionCode}，返回 BatchActionResult） */
export function executeBatchAction(
  code: string,
  actionCode: string,
  req: RuntimeBatchActionRequest,
  options?: PipelineRequestOptions,
): Promise<BatchActionResult | unknown> {
  const idempotencyKey =
    options?.idempotencyKey ?? req.idempotencyKey ?? createIdempotencyKey();
  return http.post<BatchActionResult | unknown>(
    `/lc/${encodeURIComponent(code)}/actions/${encodeURIComponent(actionCode)}`,
    req,
    {
      headers: { 'Idempotency-Key': idempotencyKey },
    },
  );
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

/** 低代码运行时 Step 2 & Wave 3B-2 扩展接口客户端（不修改 ../api.ts） */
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
  changeStatus(
    code: string,
    ids: string[],
    to: number,
    extra?: {
      opinion?: string;
      reason?: string;
      acknowledgedWarnings?: string[];
      idempotencyKey?: string;
    },
  ): Promise<void> {
    const idempotencyKey = extra?.idempotencyKey ?? createIdempotencyKey();
    return http.post<void>(
      `/lc/${encodeURIComponent(code)}/status`,
      {
        ids,
        to,
        ...(extra?.opinion !== undefined ? { opinion: extra.opinion } : {}),
        ...(extra?.reason !== undefined ? { reason: extra.reason } : {}),
        ...(extra?.acknowledgedWarnings !== undefined
          ? { acknowledgedWarnings: extra.acknowledgedWarnings }
          : {}),
      },
      {
        headers: { 'Idempotency-Key': idempotencyKey },
      },
    );
  },
  executeAction(
    code: string,
    actionCode: string,
    ids: string[],
    payload?: Record<string, unknown>,
  ): Promise<unknown> {
    return executeBatchAction(code, actionCode, {
      ids,
      ...(payload !== undefined ? { payload } : {}),
    });
  },
  createRecordWithPipeline,
  updateRecordWithPipeline,
  deleteRecordsWithPipeline,
  executeSingleAction,
  executeBatchAction,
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

export type { BatchActionResult, RuleWarningAckItem, RuntimeOptionItem };
