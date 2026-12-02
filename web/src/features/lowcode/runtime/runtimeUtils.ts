import type { CSSProperties } from 'react';
import dayjs from 'dayjs';
import { ApiClientError } from '@/shared/api/client';
import { fromDateTimeLocalInput, toDateTimeLocalInput } from '@/shared/utils/dateTime';
import type { ValidationErrorItem } from '@/shared/api/types';
import {
  applyComputeRules,
  buildEvalData,
  evaluateCondition,
  type BatchActionResult,
  type CustomAction,
  type DataSourceRef,
  type DetailTable,
  type Field,
  type FieldPermissionMode,
  type PageAction,
  type PageConfig,
  type RuleEvalContextOptions,
  type RuleWarningAckItem,
  type StandardPermissionAction,
  type StatusField,
} from '@/shared/lowcode';
import type {
  RuntimeCondition,
  RuntimeConditionOp,
  RuntimeOptionItem,
  RuntimeRecord,
} from '../api';
import type {
  PullCandidateItemDto,
  RuntimeActionExecuteRequest,
  SourceLineLinkInput,
  SourceLinkInput,
  TransitionConvertResponse,
  TransitionRuleConfig,
  TransitionRuleDto,
} from './runtimeApi';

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
    return toDateTimeLocalInput(value);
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
    return fromDateTimeLocalInput(value);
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

/** 收集明细表中作为 compute 规则目标的字段集合 */
export function getDetailComputeTargetFields(
  config: PageConfig,
): Map<string, Set<string>> {
  const result = new Map<string, Set<string>>();
  for (const rule of config.rules ?? []) {
    if (
      rule.type === 'compute' &&
      rule.target &&
      rule.scope &&
      typeof rule.scope === 'object' &&
      typeof rule.scope.detail === 'string'
    ) {
      const set = result.get(rule.scope.detail) ?? new Set<string>();
      set.add(rule.target);
      result.set(rule.scope.detail, set);
    }
  }
  if (config.basic?.storage === 'system') {
    const lines = config.details?.find((d) => d.code === 'lines');
    const hasQty = lines?.fields.some((f) => f.code === 'qty');
    const hasPrice = lines?.fields.some((f) => f.code === 'unit_price');
    const hasAmount = lines?.fields.some((f) => f.code === 'amount');
    if (lines && hasQty && hasPrice && hasAmount) {
      const set = result.get(lines.code) ?? new Set<string>();
      set.add('amount');
      result.set(lines.code, set);
    }
  }
  return result;
}

function isEmptyCellValue(value: unknown): boolean {
  if (value === undefined || value === null) {
    return true;
  }
  if (typeof value === 'string') {
    return value.trim().length === 0;
  }
  if (Array.isArray(value)) {
    return value.length === 0;
  }
  return false;
}

/** 判断明细行是否为空白行（无已有 id 且所有非计算业务字段均为空） */
export function isBlankDetailRow(
  row: RuntimeRecord,
  detail: DetailTable,
  computeTargets?: ReadonlySet<string>,
): boolean {
  if (row.id !== undefined && row.id !== null && String(row.id).trim() !== '') {
    return false;
  }
  const fieldsToCheck =
    computeTargets && computeTargets.size > 0
      ? detail.fields.filter((f) => !computeTargets.has(f.code))
      : detail.fields;
  const effectiveFields = fieldsToCheck.length > 0 ? fieldsToCheck : detail.fields;

  for (const field of effectiveFields) {
    if (!isEmptyCellValue(row[field.code])) {
      return false;
    }
  }
  return true;
}

/** 剔除明细中的全空行（提交与保存校验前调用） */
export function stripBlankDetailRows(
  config: PageConfig,
  detailsMap: Record<string, RuntimeRecord[]>,
): Record<string, RuntimeRecord[]> {
  const computeTargetsMap = getDetailComputeTargetFields(config);
  const next: Record<string, RuntimeRecord[]> = {};
  for (const detail of config.details) {
    const rows = detailsMap[detail.code] ?? [];
    if (detail.kind === 'record') {
      next[detail.code] = rows;
      continue;
    }
    const computeTargets = computeTargetsMap.get(detail.code);
    next[detail.code] = rows.filter(
      (row) => !isBlankDetailRow(row, detail, computeTargets),
    );
  }
  return next;
}

/** 读取单据乐观锁版本号（兼容 version 与旧版 rowVersion） */
export function getRecordVersion(record?: RuntimeRecord | null): number {
  if (!record) {
    return 0;
  }
  const raw = record.version ?? record.rowVersion;
  const num = Number(raw);
  return Number.isFinite(num) ? num : 0;
}

/** 读取单据审核状态（兼容 docStatus 与 doc_status） */
export function getRecordDocStatus(record?: RuntimeRecord | null): number {
  if (!record) {
    return 0;
  }
  const num = Number(record.docStatus ?? record.doc_status ?? 0);
  return Number.isFinite(num) ? num : 0;
}

/** 初始化表单的单头与单身状态（支持 blankRow 自动补 1 空行、record 只读保护与版本兼容） */
export function prepareRecordState(
  config: PageConfig,
  record?: RuntimeRecord | null,
  options?: { readOnly?: boolean },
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

  const readOnly = Boolean(options?.readOnly);

  for (const detail of config.details) {
    const rawRows = record && Array.isArray(record[detail.code])
      ? (record[detail.code] as unknown[])
      : [];
    const mappedRows = rawRows.map((raw) => {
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

    if (
      mappedRows.length === 0 &&
      detail.kind !== 'record' &&
      detail.blankRow !== false &&
      !readOnly
    ) {
      mappedRows.push({});
    }

    details[detail.code] = mappedRows;
  }

  const rowVersion = getRecordVersion(record);

  return { header, details, rowVersion };
}

export interface BuildSubmitPayloadOptions {
  acknowledgedWarnings?: string[];
  sourceLink?: SourceLinkInput | null;
  overrideReason?: string | null;
  writebackProtectedPaths?: ReadonlySet<string>;
}

/** 构造提交到后端的请求体，并返回非空明细行到 UI 行索引的映射（供 400 错误精准定位） */
export function buildSubmitPayloadWithMeta(
  config: PageConfig,
  headerValues: Record<string, unknown>,
  detailsMap: Record<string, RuntimeRecord[]>,
  fieldPermissions: Record<string, FieldPermissionMode> | undefined,
  isNew: boolean,
  rowVersion?: number,
  options?: BuildSubmitPayloadOptions,
): {
  payload: Record<string, unknown>;
  detailRowIndexMap: Record<string, number[]>;
} {
  const payload: Record<string, unknown> = {};
  const detailRowIndexMap: Record<string, number[]> = {};
  const computeTargetsMap = getDetailComputeTargetFields(config);
  const protectedPaths = options?.writebackProtectedPaths;

  if (!isNew && rowVersion !== undefined) {
    payload.version = rowVersion;
    payload.rowVersion = rowVersion;
  }

  if (options?.acknowledgedWarnings && options.acknowledgedWarnings.length > 0) {
    payload.acknowledgedWarnings = options.acknowledgedWarnings;
  }

  if (isNew && options?.sourceLink) {
    payload.sourceLink = options.sourceLink;
  }

  if (options?.overrideReason && options.overrideReason.trim()) {
    payload.overrideReason = options.overrideReason.trim();
  }

  for (const field of config.header.fields) {
    const perm = getHeaderFieldPermission(field.code, fieldPermissions);
    if (
      perm === 'Hidden' ||
      perm === 'ReadOnly' ||
      isHeaderFieldWritebackProtected(field, protectedPaths)
    ) {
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
    if (detail.kind === 'record') {
      // record 执行记录表不允许手工提交修改，由业务操作追加
      continue;
    }
    const rows = detailsMap[detail.code] ?? [];
    const computeTargets = computeTargetsMap.get(detail.code);
    const submittedRows: Record<string, unknown>[] = [];
    const indexMap: number[] = [];

    rows.forEach((row, uiIdx) => {
      if (isBlankDetailRow(row, detail, computeTargets)) {
        return;
      }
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
        if (
          colPerm === 'Hidden' ||
          colPerm === 'ReadOnly' ||
          isDetailFieldWritebackProtected(detail.code, col, protectedPaths)
        ) {
          continue;
        }
        if (col.control === 'serial' && !nextRow.id) {
          continue;
        }
        if (row[col.code] !== undefined) {
          nextRow[col.code] = normalizeFieldOutputValue(col, row[col.code]);
        }
      }
      indexMap.push(uiIdx);
      submittedRows.push(nextRow);
    });

    payload[detail.code] = submittedRows;
    detailRowIndexMap[detail.code] = indexMap;
  }

  return { payload, detailRowIndexMap };
}

/** 构造提交到后端的请求体（兼容旧版调用签名） */
export function buildSubmitPayload(
  config: PageConfig,
  headerValues: Record<string, unknown>,
  detailsMap: Record<string, RuntimeRecord[]>,
  fieldPermissions: Record<string, FieldPermissionMode> | undefined,
  isNew: boolean,
  rowVersion?: number,
  options?: BuildSubmitPayloadOptions,
): Record<string, unknown> {
  return buildSubmitPayloadWithMeta(
    config,
    headerValues,
    detailsMap,
    fieldPermissions,
    isNew,
    rowVersion,
    options,
  ).payload;
}

/** 应用数据源 source.fill 自动带出映射（当 isCleared 为 true 时清空衍生字段为 null） */
export function applySourceFill(
  currentValues: Record<string, unknown>,
  source: DataSourceRef | undefined,
  option: RuntimeOptionItem | undefined,
  isCleared = false,
): Record<string, unknown> {
  if (!source || !('fill' in source) || !source.fill) {
    return currentValues;
  }
  if (isCleared) {
    const next = { ...currentValues };
    let changed = false;
    for (const targetField of Object.keys(source.fill)) {
      if (!targetField) continue;
      if (targetField in next && next[targetField] !== null && next[targetField] !== undefined) {
        next[targetField] = null;
        changed = true;
      }
    }
    return changed ? next : currentValues;
  }
  if (!option) {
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

/** 格式化小数字段列表/汇总展示文本：金额保留至少 2 位小数、高精度小数（如 4 位税率 / 6 位数量）去除多余尾零 */
export function formatDecimalDisplay(
  num: number,
  field: Pick<Field, 'code' | 'control' | 'dataType' | 'scale'>,
): string {
  const maxScale = Math.min(
    8,
    Math.max(0, field.scale ?? (field.dataType === 'decimal' ? 2 : 0)),
  );
  const normalized = Math.abs(num) < 1e-12 ? 0 : num;
  if (maxScale === 0) {
    return String(Math.round(normalized));
  }
  const fixed = normalized.toFixed(maxScale);
  const dotIdx = fixed.indexOf('.');
  if (dotIdx < 0) {
    return fixed;
  }
  const isMoneyLike =
    field.control === 'money' || /(?:^|_)amount$/i.test(field.code);
  const minFraction = isMoneyLike
    ? Math.min(2, maxScale)
    : maxScale > 2
      ? 0
      : maxScale;
  const intPart = fixed.slice(0, dotIdx);
  let fracPart = fixed.slice(dotIdx + 1);
  while (fracPart.length > minFraction && fracPart.endsWith('0')) {
    fracPart = fracPart.slice(0, -1);
  }
  return fracPart.length > 0 ? `${intPart}.${fracPart}` : intPart;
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
    .map((r) => {
      const raw = r[field.code];
      if (raw === undefined || raw === null || raw === '') {
        return Number.NaN;
      }
      return Number(raw);
    })
    .filter((n) => Number.isFinite(n));
  if (numbers.length === 0) {
    return '0';
  }
  const total = numbers.reduce((acc, n) => acc + n, 0);
  const result = summary === 'avg' ? total / numbers.length : total;
  if (field.dataType === 'decimal' || field.control === 'money') {
    return formatDecimalDisplay(result, field);
  }
  const scale = field.scale ?? 0;
  return scale > 0
    ? result.toFixed(scale)
    : String(Math.round(result * 100) / 100);
}

export interface ExtractedSubmitError {
  message: string;
  httpStatus?: number;
  errors?: ValidationErrorItem[];
  requireWarningAck?: boolean;
  warnings?: RuleWarningAckItem[];
  requiresOverrideReason?: boolean;
}

function readNestedErrors(raw: unknown): ValidationErrorItem[] | undefined {
  if (!raw || typeof raw !== 'object') {
    return undefined;
  }
  const rec = raw as Record<string, unknown>;
  if (Array.isArray(rec.errors)) {
    return rec.errors as ValidationErrorItem[];
  }
  if (rec.data && typeof rec.data === 'object') {
    const dataRec = rec.data as Record<string, unknown>;
    if (Array.isArray(dataRec.errors)) {
      return dataRec.errors as ValidationErrorItem[];
    }
  }
  return undefined;
}

function readWarningAckPayload(raw: unknown): {
  requireWarningAck: boolean;
  warnings: RuleWarningAckItem[];
} | null {
  if (!raw || typeof raw !== 'object') {
    return null;
  }
  const rec = raw as Record<string, unknown>;
  const candidates = [
    rec.data && typeof rec.data === 'object'
      ? (rec.data as Record<string, unknown>)
      : null,
    rec,
  ].filter((c): c is Record<string, unknown> => Boolean(c));

  for (const cand of candidates) {
    if (cand.requireWarningAck === true) {
      const warnings = Array.isArray(cand.warnings)
        ? (cand.warnings as RuleWarningAckItem[])
        : [];
      return { requireWarningAck: true, warnings };
    }
  }
  return null;
}

function isOverrideReasonMessage(message: string, raw?: unknown): boolean {
  if (raw && typeof raw === 'object') {
    const rec = raw as Record<string, unknown>;
    const dataRec =
      rec.data && typeof rec.data === 'object'
        ? (rec.data as Record<string, unknown>)
        : null;
    if (
      rec.requiresOverrideReason === true ||
      dataRec?.requiresOverrideReason === true
    ) {
      return true;
    }
  }
  return /超额放行请填写原因|超额放行.*原因|overrideReason/i.test(message);
}

/** 提取接口提交错误详情（兼容 400 errors[]、422 requireWarningAck 与超额放行原因提示） */
export function extractSubmitError(error: unknown): ExtractedSubmitError {
  if (error instanceof ApiClientError) {
    const errors = error.errors ?? readNestedErrors(error.raw);
    const warningAck =
      error.httpStatus === 422 || error.code === 422
        ? readWarningAckPayload(error.raw)
        : null;
    const message = error.message || '保存失败';
    const requiresOverrideReason =
      (error.httpStatus === 422 || error.code === 422 || !error.httpStatus) &&
      !warningAck &&
      isOverrideReasonMessage(message, error.raw);
    return {
      message,
      httpStatus: error.httpStatus ?? error.code,
      errors,
      ...(warningAck
        ? {
            requireWarningAck: warningAck.requireWarningAck,
            warnings: warningAck.warnings,
          }
        : {}),
      ...(requiresOverrideReason ? { requiresOverrideReason: true } : {}),
    };
  }
  if (error && typeof error === 'object') {
    const rec = error as Record<string, unknown>;
    const errors = readNestedErrors(rec);
    const httpStatus =
      typeof rec.httpStatus === 'number'
        ? rec.httpStatus
        : typeof rec.status === 'number'
          ? rec.status
          : typeof rec.code === 'number'
            ? rec.code
            : undefined;
    const warningAck = readWarningAckPayload(rec);
    const message =
      typeof rec.message === 'string' && rec.message.trim()
        ? rec.message
        : '保存失败';
    const requiresOverrideReason =
      !warningAck && isOverrideReasonMessage(message, rec);
    return {
      message,
      httpStatus,
      errors,
      ...(warningAck
        ? {
            requireWarningAck: warningAck.requireWarningAck,
            warnings: warningAck.warnings,
          }
        : {}),
      ...(requiresOverrideReason ? { requiresOverrideReason: true } : {}),
    };
  }
  return { message: '保存失败' };
}

export interface MappedValidationErrors {
  headerErrors: Record<string, string>;
  detailCellErrors: Record<string, Record<string, string>>;
  unmappedErrors: ValidationErrorItem[];
  totalCount: number;
}

function findHeaderFieldCode(
  rawCode: string,
  config: PageConfig,
): string | null {
  const exact = config.header.fields.find((f) => f.code === rawCode);
  if (exact) {
    return exact.code;
  }
  const lower = rawCode.toLowerCase();
  const ci = config.header.fields.find((f) => f.code.toLowerCase() === lower);
  return ci ? ci.code : null;
}

function findDetailAndFieldCode(
  rawDetailCode: string,
  rawFieldCode: string,
  config: PageConfig,
): { detailCode: string; fieldCode: string } | null {
  const detail =
    config.details.find((d) => d.code === rawDetailCode) ??
    config.details.find(
      (d) => d.code.toLowerCase() === rawDetailCode.toLowerCase(),
    );
  if (!detail) {
    return null;
  }
  const field =
    detail.fields.find((f) => f.code === rawFieldCode) ??
    detail.fields.find(
      (f) => f.code.toLowerCase() === rawFieldCode.toLowerCase(),
    );
  if (!field) {
    return null;
  }
  return { detailCode: detail.code, fieldCode: field.code };
}

/** 按 Spec §7.10 错误契约精准映射 400 errors[] 到单头控件、明细单元格与顶部未定位汇总 */
export function mapValidationErrors(
  errors: readonly ValidationErrorItem[] | undefined,
  config: PageConfig,
  detailRowIndexMap?: Record<string, number[]>,
): MappedValidationErrors {
  const headerErrors: Record<string, string> = {};
  const detailCellErrors: Record<string, Record<string, string>> = {};
  const unmappedErrors: ValidationErrorItem[] = [];

  for (const item of errors ?? []) {
    const path = (item.field ?? '').trim();
    const message = item.message || '校验未通过';

    if (!path) {
      unmappedErrors.push({ field: '', message });
      continue;
    }

    // 1. head.{field} 或 header.{field}
    const headMatch = path.match(/^(?:head|header)\.([^.[\]]+)$/i);
    if (headMatch) {
      const matched = findHeaderFieldCode(headMatch[1], config);
      if (matched) {
        if (!headerErrors[matched]) {
          headerErrors[matched] = message;
        }
        continue;
      }
    }

    // 2. details.{detailCode}[{rowIndex}].{field} 或 {detailCode}[{rowIndex}].{field}
    const detailMatch = path.match(
      /^(?:details\.)?([^.[\]]+)\[(\d+)\]\.([^.[\]]+)$/i,
    );
    if (detailMatch) {
      const rawDetailCode = detailMatch[1];
      const submittedIdx = Number.parseInt(detailMatch[2], 10);
      const rawFieldCode = detailMatch[3];
      const matched = findDetailAndFieldCode(
        rawDetailCode,
        rawFieldCode,
        config,
      );
      if (matched && Number.isFinite(submittedIdx) && submittedIdx >= 0) {
        const mappedRowIdx =
          detailRowIndexMap?.[matched.detailCode]?.[submittedIdx] ??
          submittedIdx;
        if (!detailCellErrors[matched.detailCode]) {
          detailCellErrors[matched.detailCode] = {};
        }
        const cellKey = `${mappedRowIdx}.${matched.fieldCode}`;
        if (!detailCellErrors[matched.detailCode][cellKey]) {
          detailCellErrors[matched.detailCode][cellKey] = message;
        }
        continue;
      }
    }

    // 3. 旧版 {field} 裸字段名
    if (!path.includes('.') && !path.includes('[')) {
      const matched = findHeaderFieldCode(path, config);
      if (matched) {
        if (!headerErrors[matched]) {
          headerErrors[matched] = message;
        }
        continue;
      }
    }

    // 4. 无法定位到具体控件的错误收归顶部汇总条
    unmappedErrors.push({ field: path, message });
  }

  const detailCount = Object.values(detailCellErrors).reduce(
    (sum, map) => sum + Object.keys(map).length,
    0,
  );
  const totalCount =
    Object.keys(headerErrors).length + detailCount + unmappedErrors.length;

  return {
    headerErrors,
    detailCellErrors,
    unmappedErrors,
    totalCount,
  };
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

/** 解析单据状态展示标签与样式变体（0 待确认 / 1 已确认 / 2 已审核 / 3 已关闭） */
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
    case 3:
      return { value: 3, label: '已关闭', variant: 'secondary' };
    case 0:
    default:
      return { value: 0, label: '待确认', variant: 'warning' };
  }
}

/** 判断计划数量是否为空或小于等于 0 */
export function isInvalidPlanQty(planQty: unknown): boolean {
  if (planQty === null || planQty === undefined || planQty === '') {
    return true;
  }
  const num = Number(planQty);
  return !Number.isFinite(num) || num <= 0;
}

export interface ProgressMetaResult {
  value: number | null;
  label: string;
  variant: 'secondary' | 'warning' | 'success';
  isEmptyPlan?: boolean;
}

/** 解析单据执行进度展示标签与样式变体（计划为空或 <= 0 显示 "—"，其余 0 未执行 / 1 部分执行 / 2 已执行） */
export function getProgressMeta(
  progress: unknown,
  planQty?: unknown,
): ProgressMetaResult {
  if (arguments.length >= 2 && isInvalidPlanQty(planQty)) {
    return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
  }
  const num = Number(progress ?? 0);
  switch (num) {
    case 1:
      return { value: 1, label: '部分执行', variant: 'warning' };
    case 2:
      return { value: 2, label: '已执行', variant: 'success' };
    case 0:
    default:
      return { value: 0, label: '未执行', variant: 'secondary' };
  }
}

/** 解析明细行执行进度（若存在 slot === 'plan' 且计划数量为空或 <= 0 则显示 "—"） */
export function resolveDetailRowProgressMeta(
  row: RuntimeRecord,
  detail: DetailTable,
): ProgressMetaResult {
  const planFields = detail.fields.filter((f) => f.slot === 'plan');
  if (planFields.length > 0) {
    const totalPlan = planFields.reduce((sum, f) => {
      const val = Number(row[f.code]);
      return Number.isFinite(val) ? sum + val : sum;
    }, 0);
    if (totalPlan <= 0) {
      return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
    }
  } else if ('plan' in row && isInvalidPlanQty(row.plan)) {
    return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
  }
  return getProgressMeta(row.progress ?? 0);
}

/** 解析单据整单执行进度（结合单头/明细 slot === 'plan' 判空与 <= 0 显示 "—"） */
export function resolveRecordProgressMeta(
  record: RuntimeRecord | undefined | null,
  config?: PageConfig | null,
  detailsMap?: Record<string, RuntimeRecord[]>,
): ProgressMetaResult {
  if (!record) {
    return getProgressMeta(0);
  }
  const headerPlanFields =
    config?.header.fields.filter((f) => f.slot === 'plan') ?? [];
  if (headerPlanFields.length > 0) {
    const totalHeaderPlan = headerPlanFields.reduce((sum, f) => {
      const val = Number(record[f.code]);
      return Number.isFinite(val) ? sum + val : sum;
    }, 0);
    if (totalHeaderPlan <= 0) {
      return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
    }
  }

  const editDetailsWithPlan = (config?.details ?? []).filter(
    (d) =>
      d.kind !== 'record' && d.fields.some((f) => f.slot === 'plan'),
  );
  if (editDetailsWithPlan.length > 0) {
    let checkedAnyRows = false;
    let totalDetailPlan = 0;
    for (const d of editDetailsWithPlan) {
      const rows =
        detailsMap?.[d.code] ??
        (Array.isArray(record[d.code])
          ? (record[d.code] as RuntimeRecord[])
          : null);
      if (rows) {
        checkedAnyRows = true;
        const planFields = d.fields.filter((f) => f.slot === 'plan');
        for (const r of rows) {
          for (const pf of planFields) {
            const val = Number(r[pf.code]);
            if (Number.isFinite(val)) {
              totalDetailPlan += val;
            }
          }
        }
      }
    }
    if (checkedAnyRows && totalDetailPlan <= 0) {
      return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
    }
  }

  if (
    headerPlanFields.length === 0 &&
    ('plan' in record || 'planQty' in record || 'plan_qty' in record)
  ) {
    const explicitPlan =
      'plan' in record
        ? record.plan
        : 'planQty' in record
          ? record.planQty
          : record.plan_qty;
    if (isInvalidPlanQty(explicitPlan)) {
      return { value: null, label: '—', variant: 'secondary', isEmptyPlan: true };
    }
  }

  return getProgressMeta(record.progress ?? 0);
}

export type BadgeVariantType =
  | 'default'
  | 'secondary'
  | 'destructive'
  | 'outline'
  | 'success'
  | 'warning'
  | 'info'
  | 'indigo'
  | 'purple';

const NAMED_COLOR_TO_VARIANT: Record<string, BadgeVariantType> = {
  default: 'default',
  primary: 'default',
  secondary: 'secondary',
  gray: 'secondary',
  slate: 'secondary',
  destructive: 'destructive',
  danger: 'destructive',
  red: 'destructive',
  error: 'destructive',
  outline: 'outline',
  success: 'success',
  green: 'success',
  emerald: 'success',
  warning: 'warning',
  amber: 'warning',
  yellow: 'warning',
  orange: 'warning',
  info: 'info',
  blue: 'info',
  sky: 'info',
  indigo: 'indigo',
  purple: 'purple',
};

/** 解析自定义业务状态字段的展示标签与颜色 */
export function getStatusFieldBadgeProps(
  statusField: StatusField,
  rawValue: unknown,
): {
  label: string;
  variant: BadgeVariantType;
  style?: CSSProperties;
} {
  const code =
    rawValue !== undefined && rawValue !== null && String(rawValue) !== ''
      ? String(rawValue)
      : statusField.initial;
  const matched = statusField.values.find((v) => v.code === code);
  const label = matched?.label ?? (code || '-');
  const rawColor = matched?.color?.trim();
  if (!rawColor) {
    return { label, variant: 'secondary' };
  }
  const namedVariant = NAMED_COLOR_TO_VARIANT[rawColor.toLowerCase()];
  if (namedVariant) {
    return { label, variant: namedVariant };
  }
  return {
    label,
    variant: 'outline',
    style: {
      borderColor: rawColor,
      color: rawColor,
      backgroundColor: `${rawColor}18`,
    },
  };
}

/** 为 JSON Logic 条件求值补充统一的 docStatus / doc_status 字段别名 */
function withNormalizedDocStatus(
  rec: RuntimeRecord,
  explicitStatus?: number,
): RuntimeRecord {
  const docStatus =
    explicitStatus !== undefined ? explicitStatus : getRecordDocStatus(rec);
  return {
    ...rec,
    docStatus,
    doc_status: docStatus,
  };
}

/** 判断记录是否处于审核或关闭锁定状态（支持按 builtin.edit.enabledWhen 在特定已审核流程放行编辑） */
export function isRecordAuditLocked(
  config: PageConfig,
  docStatus: unknown,
  record?: RuntimeRecord,
): boolean {
  const num = Number(docStatus ?? 0);
  if (!Number.isFinite(num)) {
    return false;
  }
  if (num === 3) {
    return true;
  }
  if (config.basic.audit !== 'confirmAudit') {
    return false;
  }
  const editAction = config.actions?.find((a) => a.handler === 'builtin.edit');
  if (editAction?.enabledWhen) {
    const allowed = evaluateCondition(
      editAction.enabledWhen,
      buildEvalData(withNormalizedDocStatus(record ?? {}, num)),
    );
    return !allowed;
  }
  return num >= 1;
}

/** 解析 PageAction 映射的 9 标准权限动作 */
export function resolveActionPermission(
  action: PageAction,
): StandardPermissionAction {
  if (action.permission) {
    return action.permission;
  }
  switch (action.handler) {
    case 'builtin.view':
    case 'builtin.trace':
      return 'select';
    case 'builtin.new':
    case 'openPage':
    case 'convert':
      return 'create';
    case 'builtin.edit':
      return 'update';
    case 'builtin.delete':
      return 'delete';
    case 'builtin.import':
      return 'import';
    case 'builtin.export':
      return 'export';
    case 'builtin.flow.confirm':
    case 'builtin.flow.audit':
    case 'builtin.flow.reject':
    case 'builtin.flow.close':
    case 'builtin.flow.reopen':
      return 'audit';
    case 'builtin.flow.unconfirm':
    case 'builtin.flow.unaudit':
    case 'builtin.revokeLine':
      return 'unaudit';
    default:
      return 'other';
  }
}

/** 校验 PageAction 权限（包含标准权限码与 standalone 独立权限码） */
export function hasPageActionPermission(
  pageCode: string,
  action: PageAction,
  canPerm: (perm: string) => boolean,
): boolean {
  const permAction = resolveActionPermission(action);
  const hasBasePerm =
    action.handler === 'builtin.import'
      ? canPerm(`lc:${pageCode}:import`) || canPerm(`lc:${pageCode}:create`)
      : canPerm(`lc:${pageCode}:${permAction}`);
  if (!hasBasePerm) {
    return false;
  }
  if (action.standalone) {
    return canPerm(`lc:${pageCode}:action:${action.code}`);
  }
  return true;
}

export interface ActionGateResult {
  visible: boolean;
  enabled: boolean;
  disabledReason?: string;
}

const READONLY_OR_HOLD_EXEMPT_HANDLERS: ReadonlySet<string> = new Set([
  'builtin.view',
  'builtin.trace',
  'builtin.new',
  'builtin.import',
  'builtin.export',
  'builtin.hold',
  'builtin.release',
]);

/** 三道判断求值：1 权限（不显示）-> 2 enabled & visibleWhen（不显示）-> 3 enabledWhen & 挂起拦截（置灰 + disabledReason） */
export function evaluateActionGate(
  pageCode: string,
  action: PageAction,
  canPerm: (perm: string) => boolean,
  records: readonly RuntimeRecord[],
  config?: PageConfig,
): ActionGateResult {
  // 第一道判断：权限校验
  if (!hasPageActionPermission(pageCode, action, canPerm)) {
    return { visible: false, enabled: false };
  }

  // 第二道判断：enabled 开关与 visibleWhen 条件
  if (action.enabled === false) {
    return { visible: false, enabled: false };
  }
  if (action.visibleWhen) {
    const visible =
      records.length === 0
        ? evaluateCondition(action.visibleWhen, buildEvalData({}))
        : records.every((rec) =>
            evaluateCondition(
              action.visibleWhen,
              buildEvalData(withNormalizedDocStatus(rec)),
            ),
          );
    if (!visible) {
      return { visible: false, enabled: false };
    }
  }

  // 第三道判断：挂起拦截与 enabledWhen 条件
  if (records.length > 0) {
    const blockedByHoldConfig =
      action.blockedWhenHeld === true ||
      (action.blockedWhenHeld !== false &&
        !READONLY_OR_HOLD_EXEMPT_HANDLERS.has(action.handler));
    if (blockedByHoldConfig) {
      const heldRecord = records.find((rec) => Boolean(rec.isHeld));
      if (heldRecord) {
        const holdReason =
          typeof heldRecord.holdReason === 'string' &&
          heldRecord.holdReason.trim()
            ? `单据已挂起：${heldRecord.holdReason.trim()}`
            : '单据已挂起';
        return {
          visible: true,
          enabled: false,
          disabledReason: holdReason,
        };
      }
    }
  }

  if (action.enabledWhen) {
    const enabled =
      records.length === 0
        ? evaluateCondition(action.enabledWhen, buildEvalData({}))
        : records.every((rec) =>
            evaluateCondition(
              action.enabledWhen,
              buildEvalData(withNormalizedDocStatus(rec)),
            ),
          );
    if (!enabled) {
      return {
        visible: true,
        enabled: false,
        disabledReason: action.disabledReason || '当前状态不允许执行该操作',
      };
    }
  }

  if (config && records.length > 0) {
    if (action.handler === 'builtin.delete') {
      const deleteLocked = records.some((rec) => {
        const status = getRecordDocStatus(rec);
        return config.basic.audit === 'confirmAudit'
          ? status >= 1
          : status === 3;
      });
      if (deleteLocked) {
        return {
          visible: true,
          enabled: false,
          disabledReason: '已确认或已审核单据禁止删除',
        };
      }
    } else if (action.handler === 'builtin.edit') {
      const editLocked = records.some((rec) =>
        isRecordAuditLocked(config, getRecordDocStatus(rec), rec),
      );
      if (editLocked) {
        return {
          visible: true,
          enabled: false,
          disabledReason: action.disabledReason || '已确认或已审核单据禁止编辑',
        };
      }
    }
  }

  return { visible: true, enabled: true };
}

/** 判断响应数据是否为批量操作结果 BatchActionResult */
export function isBatchActionResult(data: unknown): data is BatchActionResult {
  if (!data || typeof data !== 'object') {
    return false;
  }
  const rec = data as Record<string, unknown>;
  return Array.isArray(rec.succeeded) && Array.isArray(rec.failed);
}

function isPlainObj(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function resolveFieldMapExpr(
  expr: unknown,
  sourceHeader: Record<string, unknown>,
  sourceRow?: Record<string, unknown>,
): unknown {
  if (isPlainObj(expr)) {
    if ('const' in expr) {
      return expr.const;
    }
    if ('value' in expr && Object.keys(expr).length === 1) {
      return expr.value;
    }
    if ('var' in expr && typeof expr.var === 'string') {
      return resolveFieldMapExpr(expr.var, sourceHeader, sourceRow);
    }
    return expr;
  }

  if (typeof expr !== 'string') {
    return expr;
  }

  if (expr.startsWith('const:')) {
    return expr.slice('const:'.length);
  }

  const trimmed = expr.trim();
  const unwrapped =
    trimmed.startsWith('{{') && trimmed.endsWith('}}')
      ? trimmed.slice(2, -2).trim()
      : trimmed;

  if (unwrapped.startsWith('head.') || unwrapped.startsWith('header.')) {
    const key = unwrapped.replace(/^(?:head|header)\./, '');
    return sourceHeader[key];
  }
  if (unwrapped.startsWith('line.') && sourceRow) {
    const key = unwrapped.slice('line.'.length);
    return sourceRow[key];
  }
  if (sourceRow && unwrapped in sourceRow) {
    return sourceRow[unwrapped];
  }
  if (unwrapped in sourceHeader) {
    return sourceHeader[unwrapped];
  }
  return expr;
}

/** 根据 openPage 的 fieldMap 构建目标页面新建表单预填数据与 sourceLink 关联参数 */
export function buildOpenPagePrefill(
  action: PageAction,
  fromPageCode: string,
  sourceRecord: RuntimeRecord,
  targetConfig: PageConfig,
): {
  initialData: {
    header: Record<string, unknown>;
    details: Record<string, RuntimeRecord[]>;
  };
  sourceLink: SourceLinkInput;
} {
  const header: Record<string, unknown> = {};
  const details: Record<string, RuntimeRecord[]> = {};
  const lineLinks: SourceLineLinkInput[] = [];
  const fieldMap = action.fieldMap ?? {};
  const targetDetailCodes = new Set(targetConfig.details.map((d) => d.code));

  for (const [rawTargetKey, mappingVal] of Object.entries(fieldMap)) {
    if (rawTargetKey.startsWith('details.') || targetDetailCodes.has(rawTargetKey)) {
      const targetDetailCode = rawTargetKey.startsWith('details.')
        ? rawTargetKey.slice('details.'.length)
        : rawTargetKey;

      if (Array.isArray(mappingVal)) {
        details[targetDetailCode] = mappingVal.map((item) =>
          isPlainObj(item) ? { ...item } : {},
        );
        continue;
      }

      if (isPlainObj(mappingVal)) {
        const srcDetailCode =
          typeof mappingVal.fromDetail === 'string'
            ? mappingVal.fromDetail
            : typeof mappingVal.sourceDetail === 'string'
              ? mappingVal.sourceDetail
              : targetDetailCode;
        const fieldPairs = isPlainObj(mappingVal.fields)
          ? mappingVal.fields
          : isPlainObj(mappingVal.map)
            ? mappingVal.map
            : mappingVal;

        const srcRows = Array.isArray(sourceRecord[srcDetailCode])
          ? (sourceRecord[srcDetailCode] as RuntimeRecord[])
          : (() => {
              const firstArrayKey = Object.keys(sourceRecord).find((k) =>
                Array.isArray(sourceRecord[k]),
              );
              return firstArrayKey
                ? (sourceRecord[firstArrayKey] as RuntimeRecord[])
                : [];
            })();

        const mappedRows = srcRows.map((srcRow, rowIndex) => {
          const targetRow: RuntimeRecord = {};
          for (const [tCol, sExpr] of Object.entries(fieldPairs)) {
            if (
              tCol === 'fromDetail' ||
              tCol === 'sourceDetail' ||
              tCol === 'fields' ||
              tCol === 'map'
            ) {
              continue;
            }
            const val = resolveFieldMapExpr(sExpr, sourceRecord, srcRow);
            if (val !== undefined) {
              targetRow[tCol] = val;
            }
          }
          if (srcRow.id !== undefined && srcRow.id !== null) {
            lineLinks.push({
              fromId: String(sourceRecord.id ?? ''),
              fromLineId: String(srcRow.id),
              targetRowIndex: rowIndex,
              qty: Number(targetRow.qty ?? srcRow.qty ?? 0) || 0,
            });
          }
          return targetRow;
        });

        details[targetDetailCode] = mappedRows;
      }
      continue;
    }

    const headerKey = rawTargetKey.startsWith('header.')
      ? rawTargetKey.slice('header.'.length)
      : rawTargetKey.startsWith('head.')
        ? rawTargetKey.slice('head.'.length)
        : rawTargetKey;
    const val = resolveFieldMapExpr(mappingVal, sourceRecord);
    if (val !== undefined) {
      header[headerKey] = val;
    }
  }

  const sourceLink: SourceLinkInput = {
    fromPage: fromPageCode,
    fromId: String(sourceRecord.id ?? ''),
    ruleCode: action.transitionRule ?? null,
    action: 'openPage',
    ...(lineLinks.length > 0 ? { lineLinks } : {}),
  };

  return {
    initialData: { header, details },
    sourceLink,
  };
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

export interface ResolvedDataSourceParamsResult {
  params: Record<string, unknown> | undefined;
  sanitizedSource: DataSourceRef | undefined;
  dependencyFields: string[];
  missingRequiredParams: string[];
}

function isEmptyParamVal(val: unknown): boolean {
  if (val === undefined || val === null) return true;
  if (typeof val === 'string') return val.trim().length === 0;
  if (Array.isArray(val)) return val.length === 0;
  return false;
}

function readContextFieldValue(
  path: string,
  formValues: Record<string, unknown> | undefined,
  headerValues?: Record<string, unknown>,
): { foundKey: boolean; value: unknown } {
  if (path.startsWith('header.') || path.startsWith('head.')) {
    const k = path.replace(/^(?:header|head)\./, '');
    if (headerValues && k in headerValues) {
      return { foundKey: true, value: headerValues[k] };
    }
    if (formValues && k in formValues) {
      return { foundKey: true, value: formValues[k] };
    }
    return { foundKey: false, value: undefined };
  }

  const cleanKey = path.startsWith('line.') ? path.slice('line.'.length) : path;
  const inRow = Boolean(formValues && cleanKey in formValues);
  const inHeader = Boolean(headerValues && cleanKey in headerValues);
  const rowVal = inRow ? formValues![cleanKey] : undefined;
  const headerVal = inHeader ? headerValues![cleanKey] : undefined;

  if (!isEmptyParamVal(rowVal)) {
    return { foundKey: true, value: rowVal };
  }
  if (!isEmptyParamVal(headerVal)) {
    return { foundKey: true, value: headerVal };
  }
  if (inRow) {
    return { foundKey: true, value: rowVal };
  }
  if (inHeader) {
    return { foundKey: true, value: headerVal };
  }
  if (formValues && path in formValues) {
    return { foundKey: true, value: formValues[path] };
  }
  return { foundKey: false, value: undefined };
}

function extractBindingDepField(rawExpr: string): string | null {
  const trimmed = (rawExpr ?? '').trim();
  if (!trimmed || trimmed.startsWith('const:')) {
    return null;
  }
  const clean =
    trimmed.startsWith('{{') && trimmed.endsWith('}}')
      ? trimmed.slice(2, -2).trim()
      : trimmed;
  if (!clean) return null;
  return clean.replace(/^(?:header|head|line)\./, '');
}

/**
 * 解析 page / sql 数据源动态参数绑定：
 * - const:字面量 作为静态过滤常量保留在 source.params 中；
 * - {{field}} / header.field / line.field 按动态字段解析；
 * - page 裸字符串仅当命中表单字段键时按动态绑定解析，否则按静态过滤常量保留；
 * - 发送给后端的 sanitizedSource 会剥离 {{...}} 模板串，仅由 request.params 传递实值。
 */
export function resolveDataSourceParams(
  source: DataSourceRef | undefined,
  formValues: Record<string, unknown> | undefined,
  headerValues?: Record<string, unknown>,
  knownFieldCodes?: ReadonlySet<string>,
): ResolvedDataSourceParamsResult {
  if (!source || (source.type !== 'sql' && source.type !== 'page') || !source.params) {
    return {
      params: undefined,
      sanitizedSource: source,
      dependencyFields: [],
      missingRequiredParams: [],
    };
  }

  const entries = Object.entries(source.params).filter(([key]) => Boolean(key.trim()));
  if (entries.length === 0) {
    return {
      params: undefined,
      sanitizedSource: source,
      dependencyFields: [],
      missingRequiredParams: [],
    };
  }

  const resolved: Record<string, unknown> = {};
  const staticSourceParams: Record<string, string> = {};
  const dependencyFields: string[] = [];
  const missingRequiredParams: string[] = [];

  for (const [paramKey, rawExpr] of entries) {
    const trimmed = (rawExpr ?? '').trim();
    if (trimmed.startsWith('const:')) {
      const lit = trimmed.slice('const:'.length);
      resolved[paramKey] = lit;
      staticSourceParams[paramKey] = lit;
      continue;
    }

    const isExplicitTemplate =
      (trimmed.startsWith('{{') && trimmed.endsWith('}}')) ||
      trimmed.startsWith('header.') ||
      trimmed.startsWith('head.') ||
      trimmed.startsWith('line.');

    const cleanPath = trimmed.startsWith('{{') && trimmed.endsWith('}}')
      ? trimmed.slice(2, -2).trim()
      : trimmed;

    const depField = extractBindingDepField(trimmed);
    const { foundKey, value } = readContextFieldValue(cleanPath, formValues, headerValues);

    if (source.type === 'page' && !isExplicitTemplate) {
      const isKnownField =
        foundKey || (Boolean(depField) && Boolean(knownFieldCodes?.has(depField!)));
      if (!isKnownField) {
        resolved[paramKey] = rawExpr;
        staticSourceParams[paramKey] = rawExpr;
        continue;
      }
    }

    if (depField && !dependencyFields.includes(depField)) {
      dependencyFields.push(depField);
    }

    if (isEmptyParamVal(value)) {
      missingRequiredParams.push(depField || paramKey);
      if (source.type === 'sql') {
        resolved[paramKey] = null;
      }
    } else {
      resolved[paramKey] = value;
    }
  }

  const hasResolvedKeys = Object.keys(resolved).length > 0;
  const hasStaticKeys = Object.keys(staticSourceParams).length > 0;
  const sanitizedSource: DataSourceRef =
    source.type === 'page'
      ? {
          ...source,
          ...(hasStaticKeys ? { params: staticSourceParams } : {}),
        }
      : source;
  if (source.type === 'page' && !hasStaticKeys && 'params' in sanitizedSource) {
    delete (sanitizedSource as { params?: Record<string, string> }).params;
  }

  return {
    params: hasResolvedKeys ? resolved : undefined,
    sanitizedSource,
    dependencyFields,
    missingRequiredParams,
  };
}

/** 解析 SQL 数据源动态参数绑定（兼容旧签名：支持字段编码、header.字段编码 与 {{字段}} 模板写法） */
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
    if (cleanPath.startsWith('const:')) {
      resolved[paramKey] = cleanPath.slice('const:'.length);
      continue;
    }
    if (cleanPath.startsWith('{{') && cleanPath.endsWith('}}')) {
      cleanPath = cleanPath.slice(2, -2).trim();
    }
    if (cleanPath.startsWith('header.') || cleanPath.startsWith('head.')) {
      cleanPath = cleanPath.replace(/^(?:header|head)\./, '');
    } else if (cleanPath.startsWith('line.')) {
      cleanPath = cleanPath.slice('line.'.length);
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

/** 收集字段组内“上游字段 -> 依赖它的下游字段列表”映射 */
export function collectCascadeDependents(
  fields: readonly Field[],
  extraContextCodes?: ReadonlySet<string>,
): Map<string, string[]> {
  const knownCodes = new Set<string>(fields.map((f) => f.code));
  if (extraContextCodes) {
    for (const c of extraContextCodes) {
      knownCodes.add(c);
    }
  }

  const depsMap = new Map<string, string[]>();
  for (const field of fields) {
    const src = field.source;
    if (!src || (src.type !== 'page' && src.type !== 'sql') || !src.params) {
      continue;
    }
    for (const rawExpr of Object.values(src.params)) {
      const trimmed = (rawExpr ?? '').trim();
      if (!trimmed || trimmed.startsWith('const:')) continue;
      const isTemplate =
        (trimmed.startsWith('{{') && trimmed.endsWith('}}')) ||
        trimmed.startsWith('header.') ||
        trimmed.startsWith('head.') ||
        trimmed.startsWith('line.');
      const depField = extractBindingDepField(trimmed);
      if (!depField) continue;
      if (!isTemplate && !knownCodes.has(depField)) continue;

      const list = depsMap.get(depField) ?? [];
      if (!list.includes(field.code)) {
        list.push(field.code);
      }
      depsMap.set(depField, list);
    }
  }
  return depsMap;
}

/** 上游字段变更时递归清空依赖它的下游字段及其 source.fill 派生字段 */
export function clearDependentFields(
  values: Record<string, unknown>,
  changedFieldCode: string,
  fields: readonly Field[],
  extraContextCodes?: ReadonlySet<string>,
): Record<string, unknown> {
  const depsMap = collectCascadeDependents(fields, extraContextCodes);
  const fieldByCode = new Map(fields.map((f) => [f.code, f]));
  const direct = depsMap.get(changedFieldCode);
  if (!direct || direct.length === 0) {
    return values;
  }

  let next = values;
  const visited = new Set<string>([changedFieldCode]);
  const queue = [...direct];

  while (queue.length > 0) {
    const depCode = queue.shift()!;
    if (visited.has(depCode)) continue;
    visited.add(depCode);

    if (depCode in next && next[depCode] !== null && next[depCode] !== undefined) {
      if (next === values) {
        next = { ...values };
      }
      next[depCode] = null;
    }

    const depField = fieldByCode.get(depCode);
    if (depField?.source) {
      next = applySourceFill(next, depField.source, undefined, true);
    }

    const transitive = depsMap.get(depCode);
    if (transitive) {
      for (const t of transitive) {
        if (!visited.has(t)) {
          queue.push(t);
        }
      }
    }
  }

  return next;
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
  if (field.dataType === 'decimal' || field.control === 'money') {
    return formatDecimalDisplay(num, field);
  }
  const scale = field.scale ?? 0;
  return scale > 0 ? num.toFixed(scale) : String(Math.round(num * 100) / 100);
}

/** 系统绑定单据元数据驱动计算（金额 = 数量 × 单价、订单总额 = 合计行金额） */
export function applySystemDerivedAmounts(
  config: PageConfig,
  header: Record<string, unknown>,
  details: Record<string, RuntimeRecord[]>,
): { header: Record<string, unknown>; details: Record<string, RuntimeRecord[]> } {
  if (config.basic?.storage !== 'system') {
    return { header, details };
  }

  const linesDetail = config.details?.find((d) => d.code === 'lines');
  if (!linesDetail) {
    return { header, details };
  }

  const qtyField = linesDetail.fields.find((f) => f.code === 'qty');
  const priceField = linesDetail.fields.find((f) => f.code === 'unit_price');
  const amountField = linesDetail.fields.find((f) => f.code === 'amount');
  const totalField = config.header?.fields.find((f) => f.code === 'total_amount');

  const rawRows = details.lines;
  if (!Array.isArray(rawRows)) {
    return { header, details };
  }

  let nextDetails = details;
  let totalAmount = 0;

  if (qtyField && priceField && amountField) {
    const amountScale = Math.min(8, Math.max(0, amountField.scale ?? 4));
    const factor = 10 ** amountScale;
    let rowsChanged = false;
    const nextRows = rawRows.map((row) => {
      const qtyEmpty = isEmptyCellValue(row.qty);
      const priceEmpty = isEmptyCellValue(row.unit_price);
      if (qtyEmpty && priceEmpty && isEmptyCellValue(row.amount)) {
        return row;
      }
      const qty = Number(row.qty ?? 0);
      const price = Number(row.unit_price ?? 0);
      const safeQty = Number.isFinite(qty) ? qty : 0;
      const safePrice = Number.isFinite(price) ? price : 0;
      const computed = Math.round(safeQty * safePrice * factor) / factor;
      totalAmount += computed;
      if (Number(row.amount ?? 0) !== computed || row.amount === undefined || row.amount === null) {
        rowsChanged = true;
        return { ...row, amount: computed };
      }
      return row;
    });
    if (rowsChanged) {
      nextDetails = { ...details, lines: nextRows };
    }
  } else if (amountField) {
    for (const row of rawRows) {
      const amt = Number(row.amount ?? 0);
      if (Number.isFinite(amt)) {
        totalAmount += amt;
      }
    }
  } else {
    return { header, details };
  }

  let nextHeader = header;
  if (totalField) {
    const totalScale = Math.min(8, Math.max(0, totalField.scale ?? 4));
    const factor = 10 ** totalScale;
    const roundedTotal = Math.round(totalAmount * factor) / factor;
    if (Number(header.total_amount ?? 0) !== roundedTotal || header.total_amount === undefined || header.total_amount === null) {
      nextHeader = { ...header, total_amount: roundedTotal };
    }
  }

  return { header: nextHeader, details: nextDetails };
}

/** 安全执行页面计算规则（捕获循环依赖等异常避免崩溃，支持注入 ref/param/user 上下文） */
export function applyComputeRulesSafe(
  config: PageConfig,
  header: Record<string, unknown>,
  details: Record<string, RuntimeRecord[]>,
  context?: RuleEvalContextOptions,
): { header: Record<string, unknown>; details: Record<string, RuntimeRecord[]> } {
  try {
    const res = applyComputeRules(config, header, details, context);
    return applySystemDerivedAmounts(
      config,
      res.header,
      res.details as Record<string, RuntimeRecord[]>,
    );
  } catch {
    return applySystemDerivedAmounts(config, header, details);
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

export interface ActionPromptSpec {
  title: string;
  fieldLabel: string;
  placeholder: string;
  requiredMessage: string;
  buildRequest: (
    inputValue: string,
    extra?: { detailCode?: string; lineId?: string },
  ) => Partial<RuntimeActionExecuteRequest>;
}

/** 根据处理器解析是否需要弹出必填原因/意见/处理结果弹窗 */
export function resolveActionPromptSpec(
  handler: string,
  actionLabel?: string,
): ActionPromptSpec | null {
  switch (handler) {
    case 'builtin.flow.reject':
      return {
        title: actionLabel || '驳回单据',
        fieldLabel: '驳回意见',
        placeholder: '请输入驳回意见...',
        requiredMessage: '请填写驳回意见',
        buildRequest: (val) => ({ opinion: val.trim() }),
      };
    case 'builtin.flow.close':
      return {
        title: actionLabel || '关闭单据',
        fieldLabel: '关闭原因',
        placeholder: '请输入关闭原因...',
        requiredMessage: '请填写关闭原因',
        buildRequest: (val) => ({ opinion: val.trim(), reason: val.trim() }),
      };
    case 'builtin.flow.reopen':
      return {
        title: actionLabel || '重新打开单据',
        fieldLabel: '重开原因',
        placeholder: '请输入重新打开原因...',
        requiredMessage: '请填写重新打开原因',
        buildRequest: (val) => ({ opinion: val.trim(), reason: val.trim() }),
      };
    case 'builtin.hold':
      return {
        title: actionLabel || '挂起单据',
        fieldLabel: '挂起原因',
        placeholder: '请输入挂起原因...',
        requiredMessage: '请填写挂起原因',
        buildRequest: (val) => ({ reason: val.trim() }),
      };
    case 'builtin.release':
      return {
        title: actionLabel || '解除挂起',
        fieldLabel: '处理结果',
        placeholder: '请输入处理结果说明...',
        requiredMessage: '请填写处理结果说明',
        buildRequest: (val) => ({ resultNote: val.trim() }),
      };
    case 'builtin.revokeLine':
      return {
        title: actionLabel || '撤销明细',
        fieldLabel: '撤销原因',
        placeholder: '请输入撤销明细原因...',
        requiredMessage: '请填写撤销原因',
        buildRequest: (val, extra) => ({
          reason: val.trim(),
          ...(extra?.detailCode ? { detailCode: extra.detailCode } : {}),
          ...(extra?.lineId ? { lineId: extra.lineId } : {}),
        }),
      };
    default:
      return null;
  }
}

/** 安全解析流转规则 DTO 的配置对象 */
export function parseTransitionRuleConfig(
  dto: TransitionRuleDto,
): TransitionRuleConfig | null {
  if (dto.config && typeof dto.config === 'object') {
    return {
      ...dto.config,
      enabled: dto.enabled !== false && dto.config.enabled !== false,
    };
  }
  if (dto.configJson && dto.configJson.trim()) {
    try {
      const parsed = JSON.parse(dto.configJson) as TransitionRuleConfig;
      if (parsed && typeof parsed === 'object') {
        return {
          ...parsed,
          enabled: dto.enabled !== false && parsed.enabled !== false,
        };
      }
    } catch {
      return null;
    }
  }
  return null;
}

/** 从页面流转规则列表中筛选目标为当前页面的启用 manualPull 规则 */
export function extractManualPullRules(
  rules: readonly TransitionRuleDto[] | undefined,
  targetPageCode: string,
): TransitionRuleConfig[] {
  if (!rules || !targetPageCode) {
    return [];
  }
  const lowerTarget = targetPageCode.trim().toLowerCase();
  const result: TransitionRuleConfig[] = [];
  for (const dto of rules) {
    const cfg = parseTransitionRuleConfig(dto);
    if (!cfg || !cfg.enabled) {
      continue;
    }
    const cfgTarget = cfg.target?.page?.trim().toLowerCase();
    const triggerMode = cfg.trigger?.mode?.trim();
    if (cfgTarget === lowerTarget && triggerMode === 'manualPull') {
      result.push(cfg);
    }
  }
  return result;
}

/** 收集流转回写声明为唯一写入方的字段路径（小写 key：header.{field} / details.{detail}.{field}） */
export function collectWritebackProtectedPaths(
  rules: readonly TransitionRuleDto[] | undefined,
  pageCode: string,
): Set<string> {
  const protectedPaths = new Set<string>();
  if (!rules || !pageCode) {
    return protectedPaths;
  }
  const lowerPage = pageCode.trim().toLowerCase();
  for (const dto of rules) {
    const cfg = parseTransitionRuleConfig(dto);
    if (!cfg || !cfg.enabled) {
      continue;
    }
    for (const wb of cfg.writebacks ?? []) {
      if (wb.page?.trim().toLowerCase() !== lowerPage) {
        continue;
      }
      const detail = wb.detail?.trim().toLowerCase();
      const field = wb.field?.trim().toLowerCase();
      if (!field) {
        continue;
      }
      if (detail === 'header') {
        protectedPaths.add(`header.${field}`);
      } else if (detail) {
        protectedPaths.add(`details.${detail}.${field}`);
      }
    }
  }
  return protectedPaths;
}

/** 判断单头字段是否受流转唯一写入方回写保护 */
export function isHeaderFieldWritebackProtected(
  field: Field,
  protectedPaths?: ReadonlySet<string>,
): boolean {
  if (!protectedPaths || protectedPaths.size === 0) {
    return false;
  }
  if (protectedPaths.has(`header.${field.code.toLowerCase()}`)) {
    return true;
  }
  if (
    field.slot &&
    protectedPaths.has(`header.${field.slot.toLowerCase()}`)
  ) {
    return true;
  }
  return false;
}

/** 判断明细字段是否受流转唯一写入方回写保护 */
export function isDetailFieldWritebackProtected(
  detailCode: string,
  field: Field,
  protectedPaths?: ReadonlySet<string>,
): boolean {
  if (!protectedPaths || protectedPaths.size === 0) {
    return false;
  }
  const dLower = detailCode.toLowerCase();
  if (protectedPaths.has(`details.${dLower}.${field.code.toLowerCase()}`)) {
    return true;
  }
  if (
    field.slot &&
    protectedPaths.has(`details.${dLower}.${field.slot.toLowerCase()}`)
  ) {
    return true;
  }
  return false;
}

/** 读取候选来源行的剩余可用数量（兼容 effectiveRemaining 与 remainingQty） */
export function getCandidateRemainingQty(item: PullCandidateItemDto): number {
  const raw =
    item.effectiveRemaining ?? item.remainingQty ?? item.baseRemaining ?? 0;
  const num = Number(raw);
  return Number.isFinite(num) ? Math.max(0, num) : 0;
}

/** 推导候选来源行的总计划数量与已用数量 */
export function getCandidatePlanAndUsed(
  item: PullCandidateItemDto,
  rule?: TransitionRuleConfig | null,
): { planQty: number | null; usedQty: number | null; remainingQty: number } {
  const remainingQty = getCandidateRemainingQty(item);
  const line = item.sourceLine ?? {};

  let planQty: number | null = null;
  if (rule?.remaining?.plus && rule.remaining.plus.length > 0) {
    let sum = 0;
    let found = false;
    for (const term of rule.remaining.plus) {
      if (term in line && line[term] !== null && line[term] !== undefined) {
        const val = Number(line[term]);
        if (Number.isFinite(val)) {
          sum += val;
          found = true;
        }
      }
    }
    if (found) {
      planQty = sum;
    }
  }

  if (planQty === null) {
    for (const fallbackKey of ['plan_qty', 'planQty', 'qty', 'plan']) {
      if (
        fallbackKey in line &&
        line[fallbackKey] !== null &&
        line[fallbackKey] !== undefined
      ) {
        const val = Number(line[fallbackKey]);
        if (Number.isFinite(val)) {
          planQty = val;
          break;
        }
      }
    }
  }

  let usedQty: number | null = null;
  if (planQty !== null) {
    const baseRem = Number(item.baseRemaining ?? remainingQty);
    usedQty = Number.isFinite(baseRem)
      ? Math.max(0, Math.round((planQty - baseRem) * 10000) / 10000)
      : Math.max(0, Math.round((planQty - remainingQty) * 10000) / 10000);
  }

  return { planQty, usedQty, remainingQty };
}

/** 按选择顺序依次从上到下分摊本次总数量到各选中候选行 */
export function allocatePullQuantitiesSequentially(
  orderedItems: readonly PullCandidateItemDto[],
  totalQty: number,
  getKey: (item: PullCandidateItemDto) => string,
): {
  allocations: Record<string, number>;
  totalAvailable: number;
  unallocatedQty: number;
} {
  let remainingToAllocate = Math.max(0, totalQty);
  const allocations: Record<string, number> = {};
  let totalAvailable = 0;

  orderedItems.forEach((item, idx) => {
    const available = getCandidateRemainingQty(item);
    totalAvailable += available;
    const take =
      remainingToAllocate > 0
        ? Math.min(available, remainingToAllocate)
        : 0;
    remainingToAllocate =
      Math.round((remainingToAllocate - take) * 1000000) / 1000000;
    let finalQty = take;
    if (idx === orderedItems.length - 1 && remainingToAllocate > 0) {
      finalQty =
        Math.round((finalQty + remainingToAllocate) * 1000000) / 1000000;
    }
    allocations[getKey(item)] = finalQty;
  });

  return {
    allocations,
    totalAvailable,
    unallocatedQty: remainingToAllocate,
  };
}

/** 根据选单结果与流转规则生成目标表单预填数据及 sourceLink（action: 'pull'） */
export function buildPullTargetPrefill(
  rule: TransitionRuleConfig,
  targetConfig: PageConfig,
  selectedEntries: ReadonlyArray<{ item: PullCandidateItemDto; qty: number }>,
  existingRowOffset = 0,
): {
  headerPatch: Record<string, unknown>;
  detailsPatch: Record<string, RuntimeRecord[]>;
  sourceLink: SourceLinkInput;
  targetDetailCode: string;
} {
  const first = selectedEntries[0]?.item;
  const headerPatch: Record<string, unknown> = first?.previewHead
    ? { ...first.previewHead }
    : {};

  if (first && rule.fieldMap?.head) {
    for (const [targetKey, expr] of Object.entries(rule.fieldMap.head)) {
      if (headerPatch[targetKey] !== undefined && headerPatch[targetKey] !== null) {
        continue;
      }
      const resolved = resolveFieldMapExpr(
        expr,
        first.sourceHeader ?? {},
        first.sourceLine ?? {},
      );
      if (resolved !== undefined) {
        headerPatch[targetKey] = resolved;
      }
    }
  }

  const targetDetailCode = rule.target.detail?.trim() || 'header';
  const targetDetail = targetConfig.details.find(
    (d) => d.code.toLowerCase() === targetDetailCode.toLowerCase(),
  );
  const targetSlot = rule.target.slot?.trim();
  const targetQtyField = targetDetail?.fields.find(
    (f) =>
      (targetSlot && f.slot?.toLowerCase() === targetSlot.toLowerCase()) ||
      (targetSlot && f.code.toLowerCase() === targetSlot.toLowerCase()),
  );

  const detailsPatch: Record<string, RuntimeRecord[]> = {};
  const lineLinks: SourceLineLinkInput[] = [];

  if (targetDetailCode.toLowerCase() === 'header') {
    const totalQty = selectedEntries.reduce((s, e) => s + e.qty, 0);
    const headerQtyField = targetConfig.header.fields.find(
      (f) =>
        (targetSlot && f.slot?.toLowerCase() === targetSlot.toLowerCase()) ||
        (targetSlot && f.code.toLowerCase() === targetSlot.toLowerCase()),
    );
    if (headerQtyField) {
      headerPatch[headerQtyField.code] = totalQty;
    } else if (targetSlot) {
      headerPatch[targetSlot] = totalQty;
    }
    selectedEntries.forEach((entry) => {
      lineLinks.push({
        fromId: String(entry.item.sourceId),
        fromLineId:
          entry.item.sourceLineId !== undefined &&
          entry.item.sourceLineId !== null
            ? String(entry.item.sourceLineId)
            : null,
        targetRowIndex: null,
        qty: entry.qty,
      });
    });
  } else {
    const mappedRows: RuntimeRecord[] = selectedEntries.map((entry, idx) => {
      const { item, qty } = entry;
      const row: RuntimeRecord = item.previewLine ? { ...item.previewLine } : {};
      if (rule.fieldMap?.line) {
        for (const [targetKey, expr] of Object.entries(rule.fieldMap.line)) {
          if (row[targetKey] !== undefined && row[targetKey] !== null) {
            continue;
          }
          const resolved = resolveFieldMapExpr(
            expr,
            item.sourceHeader ?? {},
            item.sourceLine ?? {},
          );
          if (resolved !== undefined) {
            row[targetKey] = resolved;
          }
        }
      }
      if (targetQtyField) {
        row[targetQtyField.code] = qty;
      } else if (targetSlot) {
        row[targetSlot] = qty;
      }

      lineLinks.push({
        fromId: String(item.sourceId),
        fromLineId:
          item.sourceLineId !== undefined && item.sourceLineId !== null
            ? String(item.sourceLineId)
            : null,
        targetRowIndex: existingRowOffset + idx,
        qty,
      });

      return row;
    });
    detailsPatch[targetDetail?.code ?? targetDetailCode] = mappedRows;
  }

  const totalQty = lineLinks.reduce((s, l) => s + (l.qty ?? 0), 0);
  const sourceLink: SourceLinkInput = {
    fromPage: first?.sourcePage ?? '',
    fromId: first ? String(first.sourceId) : '',
    fromLineId: lineLinks.length === 1 ? (lineLinks[0].fromLineId ?? null) : null,
    qty: totalQty,
    ruleCode: rule.code,
    action: 'pull',
    lineLinks,
  };

  return {
    headerPatch,
    detailsPatch,
    sourceLink,
    targetDetailCode: targetDetail?.code ?? targetDetailCode,
  };
}

/** 判断响应数据是否为服务端下推结果 TransitionConvertResponse */
export function isConvertResponse(
  data: unknown,
): data is TransitionConvertResponse {
  if (!data || typeof data !== 'object') {
    return false;
  }
  const rec = data as Record<string, unknown>;
  return (
    typeof rec.targetPage === 'string' &&
    rec.targetPage.trim().length > 0 &&
    (typeof rec.targetId === 'string' || typeof rec.targetId === 'number') &&
    String(rec.targetId).trim().length > 0
  );
}

const DEFAULT_LOOKUP_SUMMARY_KEYS = [
  'code',
  'material_code',
  'sku',
  'spec',
  'model',
  'uom_name',
  'unit',
  'category_name',
  'barcode',
  'contact',
  'phone',
  'remark',
];

/** 判断是否为长雪花主键 ID，避免把 17+ 位纯数字 ID 裸露给业务用户 */
export function isSnowflakeLikeId(value: unknown): boolean {
  const s = String(value ?? '').trim();
  return /^\d{16,22}$/.test(s);
}

/** 格式化弹窗/下拉选项的附加展示列摘要，用于主标签下方辅助辨识 */
export function formatDisplayColumnSummary(
  opt: RuntimeOptionItem,
  source: DataSourceRef | undefined,
): string {
  const raw = opt.raw;
  if (!raw || typeof raw !== 'object') {
    return '';
  }
  const configured =
    source && (source.type === 'page' || source.type === 'sql')
      ? (source.displayColumns ?? [])
      : [];
  const labelField =
    source && source.type === 'page' ? source.labelField : undefined;

  const keys =
    configured.length > 0
      ? configured.filter((k) => k !== labelField && k !== 'id')
      : DEFAULT_LOOKUP_SUMMARY_KEYS.filter(
          (k) =>
            k !== labelField &&
            raw[k] !== undefined &&
            raw[k] !== null &&
            raw[k] !== '',
        ).slice(0, 3);

  const parts: string[] = [];
  for (const key of keys) {
    const val = raw[key];
    if (val === undefined || val === null || val === '') continue;
    if (isSnowflakeLikeId(val)) continue;
    const text = String(val).trim();
    if (!text || text === opt.label) continue;
    parts.push(text);
  }
  return parts.join(' · ');
}
