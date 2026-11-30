import dayjs from 'dayjs';
import { ApiClientError } from '@/shared/api/client';
import type { ValidationErrorItem } from '@/shared/api/types';
import {
  applyComputeRules,
  type CustomAction,
  type DataSourceRef,
  type Field,
  type FieldPermissionMode,
  type PageConfig,
} from '@/shared/lowcode';
import type {
  RuntimeCondition,
  RuntimeConditionOp,
  RuntimeOptionItem,
  RuntimeRecord,
} from '../api';

export interface ResolvedRuntimeRoute {
  code: string;
  mode: 'list' | 'new' | 'edit';
  recordId: string | null;
}

/** 从路由参数与 pathname 解析页面编码与当前视图模式（列表 / 新增 / 编辑） */
export function resolveRuntimeRoute(
  params: { code?: string; id?: string },
  pathname: string,
): ResolvedRuntimeRoute {
  const paramCode = params.code?.trim();
  const paramId = params.id?.trim();

  if (paramCode) {
    if (paramId) {
      return { code: paramCode, mode: 'edit', recordId: paramId };
    }
    if (pathname.endsWith(`/${paramCode}/new`)) {
      return { code: paramCode, mode: 'new', recordId: null };
    }
    return { code: paramCode, mode: 'list', recordId: null };
  }

  const match = pathname.match(/^\/(?:lc|lowcode\/runtime)\/([^/?#]+)(?:\/([^/?#]+))?/);
  if (!match) {
    return { code: '', mode: 'list', recordId: null };
  }

  const decode = (val: string): string => {
    try {
      return decodeURIComponent(val);
    } catch {
      return val;
    }
  };

  const code = decode(match[1]);
  const second = match[2] ? decode(match[2]) : '';
  if (second === 'new') {
    return { code, mode: 'new', recordId: null };
  }
  if (second) {
    return { code, mode: 'edit', recordId: second };
  }
  return { code, mode: 'list', recordId: null };
}

/** 解析单头字段权限 */
export function getHeaderFieldPermission(
  fieldCode: string,
  fieldPermissions?: Record<string, FieldPermissionMode>,
): FieldPermissionMode | undefined {
  if (!fieldPermissions) {
    return undefined;
  }
  return (
    fieldPermissions[`header.${fieldCode}`] ??
    fieldPermissions[fieldCode]
  );
}

/** 解析明细字段权限 */
export function getDetailFieldPermission(
  detailCode: string,
  fieldCode: string,
  fieldPermissions?: Record<string, FieldPermissionMode>,
): FieldPermissionMode | undefined {
  if (!fieldPermissions) {
    return undefined;
  }
  return (
    fieldPermissions[`details.${detailCode}.${fieldCode}`] ??
    fieldPermissions[`${detailCode}.${fieldCode}`]
  );
}

/** 将服务端返回的值规范化为前端表单控件值 */
export function normalizeFieldInputValue(field: Field, value: unknown): unknown {
  if (value === null || value === undefined) {
    return undefined;
  }

  if (field.control === 'multiSelect') {
    if (Array.isArray(value)) {
      return value.map((item) => String(item));
    }
    if (typeof value === 'string') {
      const trimmed = value.trim();
      if (!trimmed) {
        return [];
      }
      if (trimmed.startsWith('[')) {
        try {
          const parsed = JSON.parse(trimmed);
          if (Array.isArray(parsed)) {
            return parsed.map((item) => String(item));
          }
        } catch {
          // 回退到逗号分割
        }
      }
      return trimmed
        .split(',')
        .map((item) => item.trim())
        .filter(Boolean);
    }
    return [String(value)];
  }

  if (field.dataType === 'bool' || field.control === 'switch') {
    if (typeof value === 'boolean') {
      return value;
    }
    return value === 1 || value === '1' || value === 'true';
  }

  if (field.dataType === 'date' && typeof value === 'string') {
    if (/^\d{4}-\d{2}-\d{2}$/.test(value)) {
      return value;
    }
    const parsed = dayjs(value);
    return parsed.isValid() ? parsed.format('YYYY-MM-DD') : value;
  }

  if (field.dataType === 'datetime' && typeof value === 'string') {
    if (/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(value)) {
      return value.slice(0, 16);
    }
    const parsed = dayjs(value);
    return parsed.isValid() ? parsed.format('YYYY-MM-DDTHH:mm') : value;
  }

  return value;
}

/** 将表单控件值转换为后端提交格式 */
export function normalizeFieldOutputValue(field: Field, value: unknown): unknown {
  if (value === undefined) {
    return undefined;
  }

  if (field.control === 'multiSelect') {
    if (Array.isArray(value)) {
      return value.map((item) => String(item));
    }
    return value ? [String(value)] : [];
  }

  if (field.dataType === 'int' || field.dataType === 'decimal') {
    if (value === '' || value === null) {
      return null;
    }
    const num = Number(value);
    return Number.isFinite(num) ? num : value;
  }

  if (field.dataType === 'datetime' && typeof value === 'string' && value.trim()) {
    const parsed = dayjs(value);
    return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
  }

  return value;
}

/** 计算新记录的本地初始默认值 */
export function buildDefaultFieldValue(field: Field): unknown {
  if (!field.default) {
    if (field.control === 'switch' || field.dataType === 'bool') {
      return false;
    }
    return undefined;
  }
  switch (field.default.type) {
    case 'const':
      return field.default.value;
    case 'today':
      return dayjs().format('YYYY-MM-DD');
    case 'now':
      return dayjs().format('YYYY-MM-DDTHH:mm');
    default:
      return undefined;
  }
}

/** 初始化表单的单头与单身状态 */
export function prepareRecordState(
  config: PageConfig,
  record?: RuntimeRecord | null,
): {
  header: Record<string, unknown>;
  details: Record<string, RuntimeRecord[]>;
  rowVersion: number;
} {
  const header: Record<string, unknown> = {};
  const details: Record<string, RuntimeRecord[]> = {};

  for (const field of config.header.fields) {
    if (record && record[field.code] !== undefined) {
      header[field.code] = normalizeFieldInputValue(field, record[field.code]);
    } else if (!record) {
      const def = buildDefaultFieldValue(field);
      if (def !== undefined) {
        header[field.code] = def;
      }
    }
  }

  for (const detail of config.details) {
    const rawRows = record && Array.isArray(record[detail.code])
      ? (record[detail.code] as unknown[])
      : [];
    details[detail.code] = rawRows.map((raw) => {
      const rowObj = (
        raw && typeof raw === 'object' ? raw : {}
      ) as Record<string, unknown>;
      const nextRow: RuntimeRecord = {};
      if (rowObj.id !== undefined && rowObj.id !== null && rowObj.id !== '') {
        nextRow.id = String(rowObj.id);
      }
      for (const col of detail.fields) {
        if (rowObj[col.code] !== undefined) {
          nextRow[col.code] = normalizeFieldInputValue(col, rowObj[col.code]);
        }
      }
      return nextRow;
    });
  }

  const rowVersion =
    record && typeof record.rowVersion === 'number' ? record.rowVersion : 0;

  return { header, details, rowVersion };
}

/** 构造提交到后端的请求体 */
export function buildSubmitPayload(
  config: PageConfig,
  headerValues: Record<string, unknown>,
  detailsMap: Record<string, RuntimeRecord[]>,
  fieldPermissions: Record<string, FieldPermissionMode> | undefined,
  isNew: boolean,
  rowVersion?: number,
): Record<string, unknown> {
  const payload: Record<string, unknown> = {};
  if (!isNew && rowVersion !== undefined) {
    payload.rowVersion = rowVersion;
  }

  for (const field of config.header.fields) {
    const perm = getHeaderFieldPermission(field.code, fieldPermissions);
    if (perm === 'Hidden' || perm === 'ReadOnly') {
      continue;
    }
    if (field.control === 'serial' && isNew) {
      continue;
    }
    if (headerValues[field.code] !== undefined) {
      payload[field.code] = normalizeFieldOutputValue(
        field,
        headerValues[field.code],
      );
    }
  }

  for (const detail of config.details) {
    const rows = detailsMap[detail.code] ?? [];
    payload[detail.code] = rows.map((row) => {
      const nextRow: Record<string, unknown> = {};
      if (row.id !== undefined && row.id !== null && row.id !== '') {
        nextRow.id = String(row.id);
      }
      for (const col of detail.fields) {
        const colPerm = getDetailFieldPermission(
          detail.code,
          col.code,
          fieldPermissions,
        );
        if (colPerm === 'Hidden' || colPerm === 'ReadOnly') {
          continue;
        }
        if (col.control === 'serial' && !nextRow.id) {
          continue;
        }
        if (row[col.code] !== undefined) {
          nextRow[col.code] = normalizeFieldOutputValue(col, row[col.code]);
        }
      }
      return nextRow;
    });
  }

  return payload;
}

/** 应用数据源 source.fill 自动带出映射 */
export function applySourceFill(
  currentValues: Record<string, unknown>,
  source: DataSourceRef | undefined,
  option: RuntimeOptionItem | undefined,
): Record<string, unknown> {
  if (!source || !option || !('fill' in source) || !source.fill) {
    return currentValues;
  }
  const rawRecord = option.raw ?? {};
  const next = { ...currentValues };
  for (const [targetField, sourceField] of Object.entries(source.fill)) {
    if (!targetField || !sourceField) {
      continue;
    }
    if (sourceField in rawRecord) {
      next[targetField] = rawRecord[sourceField];
    } else if (sourceField === 'value') {
      next[targetField] = option.value;
    } else if (sourceField === 'label') {
      next[targetField] = option.label;
    }
  }
  return next;
}

/** 将筛选输入转为后端 RuntimeCondition[] */
export function buildFilterConditions(
  draftFilters: Record<string, string>,
  filterFields: readonly Field[],
): RuntimeCondition[] {
  const conditions: RuntimeCondition[] = [];
  for (const field of filterFields) {
    const raw = draftFilters[field.code];
    if (raw === undefined || raw === '') {
      continue;
    }
    if (field.dataType === 'bool' || field.control === 'switch') {
      conditions.push({
        field: field.code,
        op: 'eq',
        value: raw === 'true',
      });
      continue;
    }
    if (field.dataType === 'int' || field.dataType === 'decimal') {
      const num = Number(raw);
      if (Number.isFinite(num)) {
        conditions.push({ field: field.code, op: 'eq', value: num });
      }
      continue;
    }
    if (
      field.control === 'select' ||
      field.control === 'radio' ||
      field.control === 'lookup' ||
      field.dataType === 'date'
    ) {
      conditions.push({ field: field.code, op: 'eq', value: raw.trim() });
      continue;
    }
    conditions.push({ field: field.code, op: 'contains', value: raw.trim() });
  }
  return conditions;
}

/** 计算明细列汇总值 */
export function computeDetailSummary(
  rows: readonly RuntimeRecord[],
  field: Field,
): string {
  const summary = field.list?.summary;
  if (!summary) {
    return '';
  }
  if (summary === 'count') {
    return String(rows.length);
  }
  const numbers = rows
    .map((r) => Number(r[field.code]))
    .filter((n) => Number.isFinite(n));
  if (numbers.length === 0) {
    return '0';
  }
  const total = numbers.reduce((acc, n) => acc + n, 0);
  const result = summary === 'avg' ? total / numbers.length : total;
  const scale = field.scale ?? (field.dataType === 'decimal' ? 2 : 0);
  return scale > 0 ? result.toFixed(scale) : String(Math.round(result * 100) / 100);
}

/** 提取接口提交错误详情 */
export function extractSubmitError(error: unknown): {
  message: string;
  errors?: ValidationErrorItem[];
} {
  if (error instanceof ApiClientError) {
    return {
      message: error.message || '保存失败',
      errors: error.errors,
    };
  }
  if (error && typeof error === 'object') {
    const rec = error as Record<string, unknown>;
    const errors = Array.isArray(rec.errors)
      ? (rec.errors as ValidationErrorItem[])
      : undefined;
    const message =
      typeof rec.message === 'string' && rec.message.trim()
        ? rec.message
        : '保存失败';
    return { message, errors };
  }
  return { message: '保存失败' };
}

/** 运行时系统字段元数据 */
export interface SystemFieldColumnDef {
  code: 'id' | 'createdAt' | 'updatedAt' | 'updatedByName' | 'rowVersion';
  label: string;
  sortable: boolean;
  width: number;
}

/** 列表可选展示的系统字段列表 */
export const SYSTEM_LIST_COLUMNS: readonly SystemFieldColumnDef[] = [
  { code: 'id', label: '单据 ID', sortable: true, width: 150 },
  { code: 'createdAt', label: '创建时间', sortable: true, width: 170 },
  { code: 'updatedAt', label: '更新时间', sortable: true, width: 170 },
  { code: 'updatedByName', label: '最后修改人', sortable: false, width: 120 },
  { code: 'rowVersion', label: '版本号', sortable: false, width: 90 },
];

/** 解析单据状态展示标签与样式变体 */
export function getDocStatusMeta(status: unknown): {
  value: number;
  label: string;
  variant: 'warning' | 'info' | 'success' | 'secondary';
} {
  const num = Number(status ?? 0);
  switch (num) {
    case 1:
      return { value: 1, label: '已确认', variant: 'info' };
    case 2:
      return { value: 2, label: '已审核', variant: 'success' };
    case 0:
    default:
      return { value: 0, label: '待确认', variant: 'warning' };
  }
}

/** 判断记录是否处于审核锁定状态（仅 confirmAudit 且 docStatus >= 1 时锁定） */
export function isRecordAuditLocked(
  config: PageConfig,
  docStatus: unknown,
): boolean {
  if (config.basic.audit !== 'confirmAudit') {
    return false;
  }
  const num = Number(docStatus ?? 0);
  return Number.isFinite(num) && num >= 1;
}

/** 生成今天 / 本周 / 本月日期区间（YYYY-MM-DD） */
export function buildQuickDateRange(
  preset: 'today' | 'week' | 'month',
): { start: string; end: string } {
  const now = dayjs();
  const end = now.format('YYYY-MM-DD');
  if (preset === 'today') {
    return { start: end, end };
  }
  if (preset === 'week') {
    // 以周一作为本周第一天
    const dayOfWeek = now.day();
    const diffToMonday = dayOfWeek === 0 ? 6 : dayOfWeek - 1;
    const start = now.subtract(diffToMonday, 'day').format('YYYY-MM-DD');
    return { start, end };
  }
  return {
    start: now.startOf('month').format('YYYY-MM-DD'),
    end,
  };
}

/** 解析用户查询方案 JSON */
export function parseSchemeQueryJson(queryJson: string | undefined | null): {
  keyword: string;
  conditions: RuntimeCondition[];
} {
  if (!queryJson || !queryJson.trim()) {
    return { keyword: '', conditions: [] };
  }
  try {
    const parsed = JSON.parse(queryJson) as {
      keyword?: unknown;
      conditions?: unknown;
    };
    const keyword = typeof parsed.keyword === 'string' ? parsed.keyword : '';
    const conditions = Array.isArray(parsed.conditions)
      ? parsed.conditions
          .filter(
            (c): c is RuntimeCondition =>
              Boolean(c) &&
              typeof c === 'object' &&
              typeof (c as RuntimeCondition).field === 'string' &&
              typeof (c as RuntimeCondition).op === 'string',
          )
          .map((c) => ({
            field: c.field,
            op: c.op as RuntimeConditionOp,
            value: c.value,
            valueEnd: c.valueEnd,
          }))
      : [];
    return { keyword, conditions };
  } catch {
    return { keyword: '', conditions: [] };
  }
}

/** 解析 SQL 数据源动态参数绑定（支持字段编码、header.字段编码 与 {{字段}} 模板写法） */
export function resolveSqlSourceParams(
  paramBindings: Record<string, string> | undefined,
  formValues: Record<string, unknown> | undefined,
): Record<string, unknown> | undefined {
  if (!paramBindings) {
    return undefined;
  }
  const entries = Object.entries(paramBindings).filter(([key]) => Boolean(key.trim()));
  if (entries.length === 0) {
    return undefined;
  }
  const resolved: Record<string, unknown> = {};
  for (const [paramKey, rawPath] of entries) {
    let cleanPath = (rawPath ?? '').trim();
    if (cleanPath.startsWith('{{') && cleanPath.endsWith('}}')) {
      cleanPath = cleanPath.slice(2, -2).trim();
    }
    if (cleanPath.startsWith('header.')) {
      cleanPath = cleanPath.slice('header.'.length);
    }
    if (formValues && cleanPath in formValues) {
      resolved[paramKey] = formValues[cleanPath] ?? null;
    } else if (formValues && rawPath in formValues) {
      resolved[paramKey] = formValues[rawPath] ?? null;
    } else {
      resolved[paramKey] = null;
    }
  }
  return resolved;
}

/** 格式化后端返回的全量汇总数值 */
export function formatSummaryValue(
  value: number | null | undefined,
  field: Field,
): string {
  if (value === null || value === undefined || !Number.isFinite(Number(value))) {
    return '-';
  }
  const num = Number(value);
  if (field.list?.summary === 'count') {
    return String(Math.round(num));
  }
  const scale = field.scale ?? (field.dataType === 'decimal' ? 2 : 0);
  return scale > 0 ? num.toFixed(scale) : String(Math.round(num * 100) / 100);
}

/** 安全执行页面计算规则（捕获循环依赖等异常避免崩溃） */
export function applyComputeRulesSafe(
  config: PageConfig,
  header: Record<string, unknown>,
  details: Record<string, RuntimeRecord[]>,
): { header: Record<string, unknown>; details: Record<string, RuntimeRecord[]> } {
  try {
    const res = applyComputeRules(config, header, details);
    return {
      header: res.header,
      details: res.details as Record<string, RuntimeRecord[]>,
    };
  } catch {
    return { header, details };
  }
}

export interface QuickFilterDraftRow {
  id: string;
  field: string;
  op: RuntimeConditionOp;
  value: string;
  valueEnd: string;
}

export interface QuickFilterOptionField {
  code: string;
  label: string;
  dataType: Field['dataType'];
  control: Field['control'];
  isDocStatus?: boolean;
}

export const CONDITION_OPERATORS: Array<{
  value: RuntimeConditionOp;
  label: string;
}> = [
  { value: 'contains', label: '包含' },
  { value: 'eq', label: '等于' },
  { value: 'neq', label: '不等于' },
  { value: 'between', label: '区间' },
  { value: 'gt', label: '大于' },
  { value: 'lt', label: '小于' },
  { value: 'isEmpty', label: '为空' },
];

let quickFilterRowSeq = 1;
export function nextQuickFilterRowId(): string {
  quickFilterRowSeq += 1;
  return `qf-${quickFilterRowSeq}`;
}

function convertFilterScalarValue(
  raw: string,
  field: QuickFilterOptionField | undefined,
): unknown {
  if (!field) {
    return raw;
  }
  if (
    field.isDocStatus ||
    field.dataType === 'int' ||
    field.dataType === 'decimal'
  ) {
    const num = Number(raw);
    return Number.isFinite(num) ? num : raw;
  }
  if (field.dataType === 'bool' || field.control === 'switch') {
    return raw === 'true';
  }
  return raw;
}

/** 将草稿条件行转换为后端 RuntimeCondition[] */
export function serializeQuickFilterRows(
  rows: readonly QuickFilterDraftRow[],
  filterableFields: readonly QuickFilterOptionField[],
): RuntimeCondition[] {
  const fieldMap = new Map(filterableFields.map((f) => [f.code, f]));
  const result: RuntimeCondition[] = [];

  for (const row of rows) {
    if (!row.field) {
      continue;
    }
    const def = fieldMap.get(row.field);
    if (row.op === 'isEmpty') {
      result.push({ field: row.field, op: 'isEmpty' });
      continue;
    }
    if (row.op === 'between') {
      const start = row.value.trim();
      const end = row.valueEnd.trim();
      if (!start && !end) {
        continue;
      }
      result.push({
        field: row.field,
        op: 'between',
        ...(start ? { value: convertFilterScalarValue(start, def) } : {}),
        ...(end ? { valueEnd: convertFilterScalarValue(end, def) } : {}),
      });
      continue;
    }

    const rawVal = row.value.trim();
    if (!rawVal) {
      continue;
    }
    result.push({
      field: row.field,
      op: row.op,
      value: convertFilterScalarValue(rawVal, def),
    });
  }

  return result;
}

/** 将 RuntimeCondition[] 还原为可编辑的条件草稿行 */
export function deserializeConditionsToRows(
  conditions: readonly RuntimeCondition[],
): QuickFilterDraftRow[] {
  return conditions.map((c) => ({
    id: nextQuickFilterRowId(),
    field: c.field,
    op: c.op,
    value: c.value !== undefined && c.value !== null ? String(c.value) : '',
    valueEnd:
      c.valueEnd !== undefined && c.valueEnd !== null ? String(c.valueEnd) : '',
  }));
}

export interface ColumnSettingMeta {
  code: string;
  label: string;
  defaultVisible: boolean;
  defaultWidth?: number;
}

/** 将服务端已保存的列偏好与当前配置列元数据合并，补全新增列并保持已有顺序 */
export function mergeColumnSettings(
  metas: readonly ColumnSettingMeta[],
  saved: readonly {
    code: string;
    visible: boolean;
    width?: number | null;
    pin?: 'left' | 'right' | null;
  }[] | undefined,
): Array<{
  code: string;
  visible: boolean;
  width?: number | null;
  pin?: 'left' | 'right' | null;
}> {
  const metaMap = new Map(metas.map((m) => [m.code, m]));
  const result: Array<{
    code: string;
    visible: boolean;
    width?: number | null;
    pin?: 'left' | 'right' | null;
  }> = [];
  const seen = new Set<string>();

  for (const item of saved ?? []) {
    const meta = metaMap.get(item.code);
    if (!meta || seen.has(item.code)) {
      continue;
    }
    seen.add(item.code);
    result.push({
      code: item.code,
      visible: item.visible,
      width: item.width ?? meta.defaultWidth ?? null,
      pin: item.pin === 'left' || item.pin === 'right' ? item.pin : null,
    });
  }

  for (const meta of metas) {
    if (seen.has(meta.code)) {
      continue;
    }
    result.push({
      code: meta.code,
      visible: meta.defaultVisible,
      width: meta.defaultWidth ?? null,
      pin: null,
    });
  }

  return result;
}

/** 自定义操作权限判定：普通自定义操作校验 other，独立权限额外校验 action:{code} */
export function hasCustomActionPermission(
  pageCode: string,
  action: CustomAction,
  canPerm: (perm: string) => boolean,
): boolean {
  if (!canPerm(`lc:${pageCode}:other`)) {
    return false;
  }
  if (action.standalone) {
    return canPerm(`lc:${pageCode}:action:${action.code}`);
  }
  return true;
}
