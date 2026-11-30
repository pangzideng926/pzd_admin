import { http } from '@/app/http';

/** 导入预览可映射字段描述 */
export interface ImportFieldOptionDto {
  code: string;
  label: string;
  dataType: string;
  control: string;
  required: boolean;
  unique: boolean;
  isSerial: boolean;
}

/** 导入预览明细表结构 */
export interface ImportDetailSchemaDto {
  code: string;
  title: string;
  fields: ImportFieldOptionDto[];
}

/** 导入字段映射配置（headerMapping/detailMapping 键为字段编码 fieldCode，值为上传文件列名 excelColumnName） */
export interface ImportMappingConfig {
  headerMapping: Record<string, string>;
  detailCode?: string | null;
  detailMapping?: Record<string, string> | null;
  groupByColumn?: string | null;
}

/** 导入文件预览响应 */
export interface ImportPreviewResponse {
  fileName: string;
  columns: string[];
  sampleRows: Record<string, unknown>[];
  totalRows: number;
  headerFields: ImportFieldOptionDto[];
  details: ImportDetailSchemaDto[];
  suggestedMapping: ImportMappingConfig;
}

/** 导入事务模式 */
export type ImportMode = 'partial' | 'rollback';

/** 导入结果状态 */
export type ImportStatus = 'Succeeded' | 'Partial' | 'Failed';

/** 执行导入参数 */
export interface ImportExecuteOptions {
  headerMapping: Record<string, string>;
  detailCode?: string | null;
  detailMapping?: Record<string, string> | null;
  groupByColumn?: string | null;
  mode: ImportMode;
  mappingName?: string | null;
  saveMappingAs?: string | null;
}

/** 导入失败行明细 */
export interface ImportRowErrorDto {
  rowNumber: number;
  reason: string;
  rawRow: Record<string, unknown>;
}

/** 导入执行结果 */
export interface ImportExecuteResult {
  logId: string;
  status: ImportStatus;
  mode: string;
  totalRows: number;
  successRows: number;
  failedRows: number;
  errors: ImportRowErrorDto[];
}

/** 导入映射方案 DTO */
export interface ImportMappingDto {
  id: string;
  pageId?: string;
  pageCode?: string;
  name: string;
  headerMapping: Record<string, string>;
  detailCode?: string | null;
  detailMapping?: Record<string, string> | null;
  groupByColumn?: string | null;
  isDefault: boolean;
  createdAt?: string;
  updatedAt: string;
}

/** 新增/更新导入映射方案请求 */
export interface SaveImportMappingRequest {
  name: string;
  headerMapping: Record<string, string>;
  detailCode?: string | null;
  detailMapping?: Record<string, string> | null;
  groupByColumn?: string | null;
  isDefault?: boolean;
}

/** 导入历史记录列表项 */
export interface ImportLogListItemDto {
  id: string;
  pageId?: string;
  pageCode?: string;
  fileName: string;
  mappingName?: string | null;
  mode: string;
  totalRows: number;
  successRows: number;
  failedRows: number;
  status: ImportStatus;
  operatorId?: string;
  operatorAccount: string;
  operatorName: string;
  createdAt: string;
}

/** 导入历史记录详情 */
export interface ImportLogDetailDto extends ImportLogListItemDto {
  errorsJson?: string | null;
  errors: ImportRowErrorDto[];
}

/** 导入历史分页响应 */
export interface ImportLogPageResult {
  items: ImportLogListItemDto[];
  total: number;
  page: number;
  pageSize: number;
}

/** 导入历史分页查询参数 */
export interface ImportLogListParams {
  page?: number;
  pageSize?: number;
  status?: string;
}

/** 单个字段变更条目 */
export interface FieldChangeItem {
  fieldCode: string;
  fieldLabel: string;
  fieldPath: string;
  oldValue?: string | null;
  newValue?: string | null;
  oldDisplay?: string | null;
  newDisplay?: string | null;
}

/** 单条异动日志条目 */
export interface RecordChangeLogEntryDto {
  id: string;
  recordId: string;
  batchId: string;
  action: string;
  diffType: string;
  tableCode: string;
  tableTitle: string;
  rowKey?: string | null;
  operatorId: string;
  operatorAccount: string;
  operatorName: string;
  createdAt: string;
  changes: FieldChangeItem[];
}

/** 按操作批次分组的异动记录 */
export interface RecordChangeLogBatchDto {
  batchId: string;
  recordId: string;
  action: string;
  operatorId: string;
  operatorAccount: string;
  operatorName: string;
  createdAt: string;
  entries: RecordChangeLogEntryDto[];
}

/** 变更异动日志分页响应 */
export interface ChangeLogPageResult {
  items: RecordChangeLogBatchDto[];
  total: number;
  page: number;
  pageSize: number;
}

/** 变更异动日志查询参数 */
export interface ChangeLogQueryParams {
  page?: number;
  pageSize?: number;
  recordId?: string;
  action?: string;
  keyword?: string;
}

/** 通用导入接口客户端 */
export const importApi = {
  downloadTemplate(code: string): Promise<Blob> {
    return http.get<Blob>(`/lc/${encodeURIComponent(code)}/import/template`, {
      responseType: 'blob',
    });
  },
  preview(code: string, file: File): Promise<ImportPreviewResponse> {
    const formData = new FormData();
    formData.append('file', file);
    return http.post<ImportPreviewResponse>(
      `/lc/${encodeURIComponent(code)}/import/preview`,
      formData,
    );
  },
  execute(
    code: string,
    file: File,
    options: ImportExecuteOptions,
  ): Promise<ImportExecuteResult> {
    const formData = new FormData();
    formData.append('file', file);
    formData.append('options', JSON.stringify(options));
    return http.post<ImportExecuteResult>(
      `/lc/${encodeURIComponent(code)}/import/execute`,
      formData,
    );
  },
  listMappings(code: string): Promise<ImportMappingDto[]> {
    return http.get<ImportMappingDto[]>(
      `/lc/${encodeURIComponent(code)}/import/mappings`,
    );
  },
  createMapping(
    code: string,
    req: SaveImportMappingRequest,
  ): Promise<ImportMappingDto> {
    return http.post<ImportMappingDto>(
      `/lc/${encodeURIComponent(code)}/import/mappings`,
      req,
    );
  },
  updateMapping(
    code: string,
    id: string,
    req: SaveImportMappingRequest,
  ): Promise<ImportMappingDto> {
    return http.put<ImportMappingDto>(
      `/lc/${encodeURIComponent(code)}/import/mappings/${encodeURIComponent(id)}`,
      req,
    );
  },
  deleteMapping(code: string, id: string): Promise<void> {
    return http.delete<void>(
      `/lc/${encodeURIComponent(code)}/import/mappings/${encodeURIComponent(id)}`,
    );
  },
  listLogs(
    code: string,
    params?: ImportLogListParams,
  ): Promise<ImportLogPageResult> {
    return http.get<ImportLogPageResult>(
      `/lc/${encodeURIComponent(code)}/import/logs`,
      { params },
    );
  },
  getLog(code: string, id: string): Promise<ImportLogDetailDto> {
    return http.get<ImportLogDetailDto>(
      `/lc/${encodeURIComponent(code)}/import/logs/${encodeURIComponent(id)}`,
    );
  },
  downloadErrorExcel(code: string, id: string): Promise<Blob> {
    return http.get<Blob>(
      `/lc/${encodeURIComponent(code)}/import/logs/${encodeURIComponent(id)}/errors-excel`,
      { responseType: 'blob' },
    );
  },
};

/** 单据字段级变更异动日志接口客户端 */
export const changeLogsApi = {
  listByRecord(
    code: string,
    id: string,
    params?: Omit<ChangeLogQueryParams, 'recordId'>,
  ): Promise<ChangeLogPageResult> {
    return http.get<ChangeLogPageResult>(
      `/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}/change-logs`,
      { params },
    );
  },
  listByPage(
    code: string,
    params?: ChangeLogQueryParams,
  ): Promise<ChangeLogPageResult> {
    return http.get<ChangeLogPageResult>(
      `/lc/${encodeURIComponent(code)}/change-logs`,
      { params },
    );
  },
};
