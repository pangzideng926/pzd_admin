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

/** 上游单据关联参数（如 openPage / pull 下推创建时同事务写入 lc_doc_link） */
export interface SourceLinkInput {
  fromPage: string;
  fromId: string;
  fromLineId?: string | null;
  qty?: number;
  ruleCode?: string | null;
  action?: string;
  lineLinks?: SourceLineLinkInput[];
}

/** 流转来源端点引用 */
export interface TransitionEndpointRef {
  page: string;
  detail: string;
}

/** 流转目标端点引用 */
export interface TransitionTargetRef {
  page: string;
  detail: string;
  slot: string;
}

/** 来源行剩余数量公式 */
export interface TransitionRemainingFormula {
  plus: string[];
  minus: string[];
}

/** 流转上限约束配置 */
export interface TransitionLimitSpec {
  page: string;
  detail: string;
  plus: string[];
  minus: string[];
  via: string;
}

/** 流转触发器配置 */
export interface TransitionTriggerSpec {
  mode: 'manualPull' | 'convert' | 'autoPush' | 'schedule' | (string & {});
  on?: string | null;
  dateField?: string | null;
  afterDays?: number | null;
}

/** 单头与明细字段映射表 */
export interface TransitionFieldMap {
  head: Record<string, unknown>;
  line: Record<string, unknown>;
}

/** 超额流转控制策略 */
export interface TransitionOverLimitSpec {
  mode: 'forbid' | 'allowPercent' | 'split' | (string & {});
  percent?: unknown;
  toPage?: string | null;
}

/** 上游回写规则声明 */
export interface TransitionWritebackSpec {
  page: string;
  detail: string;
  field: string;
  via: string;
  op: 'add' | 'subtract' | 'set' | (string & {});
  from: string;
  on: 'saved' | 'confirmed' | 'audited' | (string & {});
}

/** 单据流转规则完整声明契约 */
export interface TransitionRuleConfig {
  code: string;
  name: string;
  enabled: boolean;
  sources: TransitionEndpointRef[];
  target: TransitionTargetRef;
  remaining: TransitionRemainingFormula;
  limits?: TransitionLimitSpec[] | null;
  pool?: string | null;
  trigger: TransitionTriggerSpec;
  requireSourceStatus: string;
  condition?: unknown;
  fieldMap: TransitionFieldMap;
  fill?: Record<string, string[]> | null;
  targetStatus: string;
  onIncomplete: string;
  overLimit: TransitionOverLimitSpec;
  overrideWithReason: boolean;
  sourceRequired: boolean;
  maxTimes?: number | null;
  supersede: boolean;
  writebacks: TransitionWritebackSpec[];
}

/** 流转规则详情 DTO */
export interface TransitionRuleDto {
  id: string;
  code: string;
  name: string;
  sourcePage: string;
  targetPage: string;
  enabled: boolean;
  sort: number;
  description?: string | null;
  configJson: string;
  config?: TransitionRuleConfig | null;
  createdAt?: string;
  updatedAt?: string;
}

/** 拉单候选查询请求（POST /lc/{code}/pull-candidates） */
export interface PullCandidatesRequest {
  ruleCode?: string;
  sourcePage?: string;
  keyword?: string;
  page?: number;
  pageSize?: number;
}

/** 单条拉单候选来源行结果 */
export interface PullCandidateItemDto {
  ruleCode: string;
  ruleName: string;
  pool?: string | null;
  sourcePage: string;
  sourceDetail: string;
  sourceId: string;
  sourceLineId?: string | null;
  sourceDocNo: string;
  docStatus: number;
  sourceHeader: Record<string, unknown>;
  sourceLine: Record<string, unknown>;
  sourceLineLabels?: Record<string, string>;
  sourceFieldTitles?: Record<string, string>;
  baseRemaining: number;
  limitValues: number[];
  effectiveRemaining: number;
  /** 兼容别名（部分场景或测试可能使用 remainingQty） */
  remainingQty?: number;
  limitSummary?: string | null;
  previewHead: Record<string, unknown>;
  previewLine: Record<string, unknown>;
}

/** 拉单候选清单响应 */
export interface PullCandidatesResponse {
  items: PullCandidateItemDto[];
  total: number;
  page: number;
  pageSize: number;
}

/** 下推选行明细项 */
export interface ConvertLineSelection {
  sourceId?: string | number | null;
  sourceLineId?: string | number | null;
  qty?: number | null;
}

/** 下推生成目标单据请求（POST /lc/{code}/{id}/convert） */
export interface TransitionConvertRequest {
  transitionRule?: string;
  targetPage?: string;
  selectedLines?: ConvertLineSelection[];
  totalQty?: number;
  headOverrides?: Record<string, unknown>;
  lineOverrides?: Array<Record<string, unknown>>;
  overrideReason?: string;
  idempotencyKey?: string;
}

/** 下推生成目标单据响应 */
export interface TransitionConvertResponse {
  ruleCode: string;
  targetPage: string;
  targetId: string;
  targetDocNo?: string | null;
  targetDocStatus: number;
  splitTargetPage?: string | null;
  splitTargetId?: string | null;
  splitTargetDocNo?: string | null;
}

/** 单据追溯方向 */
export type TraceDirection = 'both' | 'up' | 'down';

/** 单据上查下查追溯节点 */
export interface TraceNodeDto {
  nodeKey: string;
  pageCode: string;
  pageName: string;
  recordId: string;
  docNo: string;
  title: string;
  docStatus: number;
  progress: number;
  noSource: boolean;
  isSuperseded: boolean;
  qty: number;
  depth: number;
  direction: 'root' | 'up' | 'down' | (string & {});
}

/** 单据上查下查追溯连线 */
export interface TraceEdgeDto {
  fromPage: string;
  fromId: string;
  fromLineId?: string | null;
  toPage: string;
  toId: string;
  toLineId?: string | null;
  qty: number;
  ruleCode?: string | null;
  action: string;
  isActive: boolean;
  isSuperseded: boolean;
}

/** 按页面分组的追溯结果组 */
export interface TracePageGroupDto {
  pageCode: string;
  pageName: string;
  count: number;
  items: TraceNodeDto[];
}

/** 单据上查下查完整响应（GET /lc/{code}/{id}/trace） */
export interface TraceResponse {
  root: TraceNodeDto;
  isNoSource: boolean;
  nodes: TraceNodeDto[];
  edges: TraceEdgeDto[];
  groupsByPage: Record<string, TracePageGroupDto>;
}

/** 单张单据执行操作请求（POST /lc/{code}/{id}/actions/{actionCode}） */
export interface RuntimeActionExecuteRequest {
  idempotencyKey?: string;
  bizDedupKey?: string;
  acknowledgedWarnings?: string[];
  opinion?: string;
  reason?: string;
  overrideReason?: string;
  depth?: number;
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
  overrideReason?: string;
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

/** 经过 13 步管线的新增单据请求（透传 Idempotency-Key、sourceLink 与 overrideReason） */
export function createRecordWithPipeline(
  code: string,
  payload: Record<string, unknown>,
  options?: PipelineRequestOptions,
): Promise<RuntimeRecord> {
  const idempotencyKey = options?.idempotencyKey ?? createIdempotencyKey();
  const body =
    options?.overrideReason && payload.overrideReason === undefined
      ? { ...payload, overrideReason: options.overrideReason }
      : payload;
  return http.post<RuntimeRecord>(`/lc/${encodeURIComponent(code)}`, body, {
    headers: { 'Idempotency-Key': idempotencyKey },
  });
}

/** 经过 13 步管线的编辑单据请求（透传 Idempotency-Key、version/rowVersion 与 overrideReason） */
export function updateRecordWithPipeline(
  code: string,
  id: string,
  payload: Record<string, unknown>,
  options?: PipelineRequestOptions,
): Promise<RuntimeRecord> {
  const idempotencyKey = options?.idempotencyKey ?? createIdempotencyKey();
  const body =
    options?.overrideReason && payload.overrideReason === undefined
      ? { ...payload, overrideReason: options.overrideReason }
      : payload;
  return http.put<RuntimeRecord>(
    `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`,
    body,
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
  const body =
    options?.overrideReason && req.overrideReason === undefined
      ? { ...req, overrideReason: options.overrideReason }
      : req;
  return http.post<unknown>(
    `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}/actions/${encodeURIComponent(actionCode)}`,
    body,
    {
      headers: { 'Idempotency-Key': idempotencyKey },
    },
  );
}

/** 获取以指定页面为来源或目标的已启用流转规则（GET /lc/transitions/by-page/{pageCode}） */
export function getPageTransitions(
  pageCode: string,
): Promise<TransitionRuleDto[]> {
  return http.get<TransitionRuleDto[]>(
    `/lc/transitions/by-page/${encodeURIComponent(pageCode)}`,
  );
}

/** 拉单时查询满足条件与余量大于 0 的上游单据行候选清单（POST /lc/{code}/pull-candidates） */
export function pullCandidates(
  targetPageCode: string,
  req: PullCandidatesRequest = {},
): Promise<PullCandidatesResponse> {
  return http.post<PullCandidatesResponse>(
    `/lc/${encodeURIComponent(targetPageCode)}/pull-candidates`,
    req,
  );
}

/** 从来源单据按流转规则下推生成目标单据（POST /lc/{code}/{id}/convert） */
export function convertDocument(
  sourcePageCode: string,
  sourceId: string,
  req: TransitionConvertRequest = {},
  options?: PipelineRequestOptions,
): Promise<TransitionConvertResponse> {
  const idempotencyKey =
    options?.idempotencyKey ?? req.idempotencyKey ?? createIdempotencyKey();
  const body =
    options?.overrideReason && req.overrideReason === undefined
      ? { ...req, overrideReason: options.overrideReason }
      : req;
  return http.post<TransitionConvertResponse>(
    `/lc/${encodeURIComponent(sourcePageCode)}/${encodeURIComponent(sourceId)}/convert`,
    body,
    {
      headers: { 'Idempotency-Key': idempotencyKey },
    },
  );
}

/** 单据上查下查追溯（GET /lc/{code}/{id}/trace） */
export function getDocTrace(
  pageCode: string,
  id: string,
  direction: TraceDirection = 'both',
  depth = 3,
): Promise<TraceResponse> {
  return http.get<TraceResponse>(
    `/lc/${encodeURIComponent(pageCode)}/${encodeURIComponent(id)}/trace`,
    {
      params: { direction, depth },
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
  getPageTransitions,
  pullCandidates,
  convertDocument,
  getDocTrace,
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
