import { http } from '@/app/http';
import type { PageQuery, PagedResult } from '@/shared/api/types';
import type {
  DataSourceRef,
  FieldPermissionMode,
  PageConfig,
  PageDto,
  PageVersionDto,
  PublishPreviewDto,
  SystemPageSourceDescriptor,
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
  params?: Record<string, unknown>;
}

/** 运行时规则上下文参数按需解析请求 */
export interface RuntimeResolveParamsRequest {
  materialId?: string;
  partnerId?: string;
  categoryId?: string;
  warehouseId?: string;
  keys?: string[];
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
  resolveParams(
    code: string,
    req: RuntimeResolveParamsRequest,
  ): Promise<Record<string, unknown>> {
    return http.post<Record<string, unknown>>(
      `/lc/${encodeURIComponent(code)}/resolve-params`,
      req,
    );
  },
};

/** SQL 数据源详情 DTO */
export interface SqlDatasourceDto {
  id: string;
  code: string;
  name: string;
  sqlText: string;
  params: string[];
  valueField: string;
  labelField: string;
  maxRows: number;
  description?: string | null;
  createdAt?: string;
  updatedAt?: string;
}

/** 新增或更新 SQL 数据源请求 */
export interface SaveSqlDatasourceRequest {
  code: string;
  name: string;
  sqlText: string;
  params?: string[];
  valueField: string;
  labelField: string;
  maxRows: number;
  description?: string;
}

/** 临时 SQL 数据源试运行请求 */
export interface TestSqlDatasourceRequest {
  sqlText: string;
  params?: string[];
  valueField: string;
  labelField: string;
  maxRows: number;
  keyword?: string;
  page?: number;
  pageSize?: number;
  paramValues?: Record<string, unknown>;
}

/** 已保存 SQL 数据源试运行请求 */
export interface TestSavedSqlDatasourceRequest {
  keyword?: string;
  page?: number;
  pageSize?: number;
  params?: Record<string, unknown>;
}

/** SQL 数据源试运行响应 */
export interface SqlDatasourceTestResult {
  items: RuntimeOptionItem[];
  total: number;
  columns: string[];
}

/** 低代码平台级 SQL 数据源管理接口 */
export const lowcodeDatasourcesApi = {
  page(query?: PageQuery): Promise<PagedResult<SqlDatasourceDto>> {
    return http.get<PagedResult<SqlDatasourceDto>>('/lc/datasources', {
      params: query,
    });
  },
  all(): Promise<SqlDatasourceDto[]> {
    return http.get<SqlDatasourceDto[]>('/lc/datasources/all');
  },
  get(id: string): Promise<SqlDatasourceDto> {
    return http.get<SqlDatasourceDto>(
      `/lc/datasources/${encodeURIComponent(id)}`,
    );
  },
  create(data: SaveSqlDatasourceRequest): Promise<SqlDatasourceDto> {
    return http.post<SqlDatasourceDto>('/lc/datasources', data);
  },
  update(id: string, data: SaveSqlDatasourceRequest): Promise<SqlDatasourceDto> {
    return http.put<SqlDatasourceDto>(
      `/lc/datasources/${encodeURIComponent(id)}`,
      data,
    );
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/lc/datasources/${encodeURIComponent(id)}`);
  },
  testAdhoc(data: TestSqlDatasourceRequest): Promise<SqlDatasourceTestResult> {
    return http.post<SqlDatasourceTestResult>('/lc/datasources/test', data);
  },
  testById(
    id: string,
    data?: TestSavedSqlDatasourceRequest,
  ): Promise<SqlDatasourceTestResult> {
    return http.post<SqlDatasourceTestResult>(
      `/lc/datasources/${encodeURIComponent(id)}/test`,
      data ?? {},
    );
  },
};

/** 已注册页面生命周期处理器元信息 */
export interface PageHandlerDescriptor {
  pageCode: string;
  description: string;
}

/** 已注册自定义操作处理器元信息 */
export interface PageActionDescriptor {
  code: string;
  label: string;
  pageCode: string;
  description: string;
}

/** 低代码扩展点元数据响应 DTO */
export interface ExtensibilityCatalogDto {
  handlers: PageHandlerDescriptor[];
  actions: PageActionDescriptor[];
}

/** 低代码扩展点目录查询接口 */
export const lowcodeExtensibilityApi = {
  list(): Promise<ExtensibilityCatalogDto> {
    return http.get<ExtensibilityCatalogDto>('/lc/extensibility');
  },
};

/** 页面角色×字段权限矩阵中的角色摘要 DTO */
export interface PageFieldPermRoleDto {
  roleId: string;
  roleCode: string;
  roleName: string;
}

/** 页面字段权限单项 DTO */
export interface PageFieldPermItemDto {
  fieldPath: string;
  code: string;
  label: string;
  dataType: string;
  mode: FieldPermissionMode;
}

/** 页面字段权限分组 DTO */
export interface PageFieldPermGroupDto {
  tableCode: string;
  tableName: string;
  role: number;
  fields: PageFieldPermItemDto[];
}

/** 页面维度“角色 × 字段”权限矩阵 DTO */
export interface PageFieldPermMatrixDto {
  pageId: string;
  pageCode: string;
  pageName: string;
  roles: PageFieldPermRoleDto[];
  groups: PageFieldPermGroupDto[];
  matrix: Record<string, Record<string, FieldPermissionMode>>;
}

/** 保存页面字段权限矩阵的单项配置 */
export interface SavePageFieldPermItem {
  roleId: string;
  fieldPath: string;
  mode: FieldPermissionMode;
}

/** 保存页面“角色 × 字段”权限矩阵请求 */
export interface SavePageFieldPermsRequest {
  items: SavePageFieldPermItem[];
}

/** 页面维度“角色 × 字段”权限矩阵接口 */
export const lowcodeFieldPermMatrixApi = {
  get(pageId: string): Promise<PageFieldPermMatrixDto> {
    return http.get<PageFieldPermMatrixDto>(
      `/lc/pages/${encodeURIComponent(pageId)}/field-perms`,
    );
  },
  save(pageId: string, data: SavePageFieldPermsRequest): Promise<void> {
    return http.put<void>(
      `/lc/pages/${encodeURIComponent(pageId)}/field-perms`,
      data,
    );
  },
};

/** 低代码系统数据源元信息查询接口 */
export const lowcodeSystemSourcesApi = {
  list(): Promise<SystemPageSourceDescriptor[]> {
    return http.get<SystemPageSourceDescriptor[]>('/lowcode/system-sources');
  },
};
