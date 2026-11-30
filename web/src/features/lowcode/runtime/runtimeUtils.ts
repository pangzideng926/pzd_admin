import dayjs from 'dayjs';
import { ApiClientError } from '@/shared/api/client';
import type { ValidationErrorItem } from '@/shared/api/types';
import type {
  DataSourceRef,
  Field,
  FieldPermissionMode,
  PageConfig,
} from '@/shared/lowcode';
import type {
  RuntimeCondition,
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
