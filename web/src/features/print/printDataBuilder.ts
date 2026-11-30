import type {
  PrintDataInput,
  PrintDataRecord,
  PrintDetailTableField,
  PrintFieldItem,
  PrintFieldsConfig,
  PrintFormFieldsDto,
} from './types';

export interface DictOptionLike {
  label: string;
  value: string | number | boolean;
}

export type PrintDictEntry = Record<string, string> | readonly DictOptionLike[];
export type PrintDictMaps = Record<string, PrintDictEntry>;

export interface BuildPrintDataOptions {
  fieldDictCodes?: Record<string, string>;
  formFields?: PrintFormFieldsDto | PrintFieldsConfig | null;
}

export interface BuildSampleDataOptions {
  detailRows?: number;
}

const DEFAULT_SAMPLE_DETAIL_ROWS = 12;

function toLabelMap(entry: PrintDictEntry | undefined): Map<string, string> | null {
  if (!entry) {
    return null;
  }
  const map = new Map<string, string>();
  if (Array.isArray(entry)) {
    for (const item of entry) {
      map.set(String(item.value), item.label);
    }
    return map;
  }
  for (const [k, v] of Object.entries(entry)) {
    map.set(k, v);
  }
  return map;
}

function findDictLabelMap(
  dictMaps: PrintDictMaps | undefined,
  candidateKeys: Array<string | null | undefined>,
): Map<string, string> | null {
  if (!dictMaps) {
    return null;
  }
  for (const key of candidateKeys) {
    if (!key) {
      continue;
    }
    const entry = dictMaps[key];
    if (entry) {
      return toLabelMap(entry);
    }
  }
  return null;
}

function resolveDictValue(
  value: unknown,
  labelMap: Map<string, string> | null,
): unknown {
  if (!labelMap || value === null || value === undefined || value === '') {
    return value;
  }

  if (Array.isArray(value)) {
    return value
      .map((item) => {
        const key = String(item);
        return labelMap.get(key) ?? key;
      })
      .join(', ');
  }

  const rawKey = String(value);
  const direct = labelMap.get(rawKey);
  if (direct !== undefined) {
    return direct;
  }

  if (typeof value === 'string' && value.includes(',')) {
    const parts = value
      .split(',')
      .map((part) => part.trim())
      .filter(Boolean);
    if (parts.length > 1 && parts.some((part) => labelMap.has(part))) {
      return parts.map((part) => labelMap.get(part) ?? part).join(', ');
    }
  }

  return value;
}

function extractFieldDictMappings(
  formFields?: PrintFormFieldsDto | PrintFieldsConfig | null,
  fieldDictCodes?: Record<string, string>,
): {
  mainDictCodes: Record<string, string>;
  detailDictCodes: Record<string, Record<string, string>>;
} {
  const mainDictCodes: Record<string, string> = {};
  const detailDictCodes: Record<string, Record<string, string>> = {};

  if (formFields) {
    for (const field of formFields.mainFields ?? []) {
      if (field.dictCode) {
        mainDictCodes[field.field] = field.dictCode;
      }
    }
    for (const table of formFields.detailTables ?? []) {
      const colMap: Record<string, string> = {};
      for (const col of table.columns ?? []) {
        if (col.dictCode) {
          colMap[col.field] = col.dictCode;
        }
      }
      detailDictCodes[table.code] = colMap;
    }
  }

  if (fieldDictCodes) {
    for (const [path, dictCode] of Object.entries(fieldDictCodes)) {
      if (!dictCode) {
        continue;
      }
      const dotIdx = path.indexOf('.');
      if (dotIdx > 0) {
        const tableCode = path.slice(0, dotIdx);
        const colField = path.slice(dotIdx + 1);
        detailDictCodes[tableCode] ??= {};
        detailDictCodes[tableCode][colField] = dictCode;
      } else {
        mainDictCodes[path] = dictCode;
      }
    }
  }

  return { mainDictCodes, detailDictCodes };
}

/**
 * Normalizes single record or batch array records into hiprint-ready data array,
 * resolving dict codes to display labels while preserving detail arrays for table elements.
 */
export function buildPrintData(
  records: PrintDataInput,
  dictMaps?: PrintDictMaps,
  options?: BuildPrintDataOptions,
): PrintDataRecord[] {
  if (!records) {
    return [];
  }

  const list = Array.isArray(records) ? records : [records];
  const { mainDictCodes, detailDictCodes } = extractFieldDictMappings(
    options?.formFields,
    options?.fieldDictCodes,
  );

  return list
    .filter((item): item is PrintDataRecord => Boolean(item) && typeof item === 'object')
    .map((record) => {
      const normalized: PrintDataRecord = {};

      for (const [key, value] of Object.entries(record)) {
        if (Array.isArray(value)) {
          const isPrimitiveArray =
            value.length > 0 &&
            value.every(
              (item) => item === null || item === undefined || typeof item !== 'object',
            );
          const mainLabelMap = findDictLabelMap(dictMaps, [
            mainDictCodes[key],
            key,
          ]);
          if (isPrimitiveArray && mainLabelMap) {
            normalized[key] = resolveDictValue(value, mainLabelMap);
            continue;
          }

          const tableColDicts = detailDictCodes[key] ?? {};
          normalized[key] = value.map((row) => {
            if (!row || typeof row !== 'object') {
              return row;
            }
            const nextRow: PrintDataRecord = {};
            for (const [colKey, colVal] of Object.entries(row as PrintDataRecord)) {
              const colLabelMap = findDictLabelMap(dictMaps, [
                tableColDicts[colKey],
                `${key}.${colKey}`,
                colKey,
              ]);
              nextRow[colKey] = resolveDictValue(colVal, colLabelMap);
            }
            return nextRow;
          });
        } else {
          const mainLabelMap = findDictLabelMap(dictMaps, [
            mainDictCodes[key],
            key,
          ]);
          normalized[key] = resolveDictValue(value, mainLabelMap);
        }
      }

      return normalized;
    });
}

function normalizeFieldItem(raw: unknown): PrintFieldItem | null {
  if (!raw || typeof raw !== 'object') {
    return null;
  }
  const obj = raw as Record<string, unknown>;
  const field = typeof obj.field === 'string'
    ? obj.field.trim()
    : typeof obj.code === 'string'
      ? obj.code.trim()
      : '';
  if (!field) {
    return null;
  }
  const text = typeof obj.text === 'string' && obj.text.trim()
    ? obj.text.trim()
    : typeof obj.label === 'string' && obj.label.trim()
      ? obj.label.trim()
      : field;

  return {
    field,
    text,
    dataType: typeof obj.dataType === 'string' ? obj.dataType : undefined,
    dictCode: typeof obj.dictCode === 'string' ? obj.dictCode : null,
  };
}

function normalizeDetailTable(raw: unknown): PrintDetailTableField | null {
  if (!raw || typeof raw !== 'object') {
    return null;
  }
  const obj = raw as Record<string, unknown>;
  const code = typeof obj.code === 'string' ? obj.code.trim() : '';
  if (!code) {
    return null;
  }
  const name = typeof obj.name === 'string' && obj.name.trim() ? obj.name.trim() : code;
  const rawCols = Array.isArray(obj.columns) ? obj.columns : [];
  const columns = rawCols
    .map(normalizeFieldItem)
    .filter((item): item is PrintFieldItem => item !== null);

  return { code, name, columns };
}

export function parseFieldsConfig(
  fieldsJson?: string | PrintFieldsConfig | PrintFieldItem[] | null,
  formFields?: PrintFormFieldsDto | null,
): PrintFieldsConfig {
  let parsed: unknown = fieldsJson;

  if (typeof fieldsJson === 'string') {
    const trimmed = fieldsJson.trim();
    if (!trimmed) {
      parsed = null;
    } else {
      try {
        parsed = JSON.parse(trimmed);
      } catch {
        parsed = null;
      }
    }
  }

  let mainFields: PrintFieldItem[] = [];
  let detailTables: PrintDetailTableField[] = [];

  if (Array.isArray(parsed)) {
    mainFields = parsed
      .map(normalizeFieldItem)
      .filter((item): item is PrintFieldItem => item !== null);
  } else if (parsed && typeof parsed === 'object') {
    const obj = parsed as Record<string, unknown>;
    if (Array.isArray(obj.mainFields)) {
      mainFields = obj.mainFields
        .map(normalizeFieldItem)
        .filter((item): item is PrintFieldItem => item !== null);
    }
    if (Array.isArray(obj.detailTables)) {
      detailTables = obj.detailTables
        .map(normalizeDetailTable)
        .filter((item): item is PrintDetailTableField => item !== null);
    }
  }

  if (mainFields.length === 0 && detailTables.length === 0 && formFields) {
    return {
      mainFields: formFields.mainFields ?? [],
      detailTables: formFields.detailTables ?? [],
    };
  }

  return { mainFields, detailTables };
}

export function flattenHiprintFields(
  config: PrintFieldsConfig,
): Array<{ text: string; field: string }> {
  const result: Array<{ text: string; field: string }> = [];
  for (const field of config.mainFields) {
    result.push({ text: field.text, field: field.field });
  }
  for (const table of config.detailTables) {
    result.push({ text: `${table.name}（明细表）`, field: table.code });
  }
  return result;
}

function generateSampleFieldValue(field: PrintFieldItem, rowIndex?: number): unknown {
  const suffix = rowIndex !== undefined ? `-${rowIndex + 1}` : '';
  const dataType = (field.dataType ?? '').toLowerCase();
  const key = field.field.toLowerCase();
  const label = field.text || field.field;

  if (dataType === 'date') {
    return '2026-11-30';
  }
  if (dataType === 'datetime') {
    return '2026-11-30 10:30:00';
  }
  if (dataType === 'int') {
    return rowIndex !== undefined ? (rowIndex + 1) * 2 : 10;
  }
  if (dataType === 'decimal' || dataType === 'number') {
    return rowIndex !== undefined
      ? Number(((rowIndex + 1) * 45.5).toFixed(2))
      : 1280.5;
  }
  if (dataType === 'bool') {
    return '是';
  }
  if (dataType === 'dict') {
    if (key.includes('status')) {
      return '已审批';
    }
    if (key.includes('unit')) {
      return '件';
    }
    return `示例${label}`;
  }
  if (key.includes('order_no') || key.endsWith('_no') || key === 'code') {
    return `PO-2026-00${rowIndex !== undefined ? rowIndex + 1 : 1}`;
  }
  if (key.includes('supplier')) {
    return '远景供应链有限公司';
  }
  if (key.includes('remark') || dataType === 'text') {
    return `示例${label}：用于验证打印长文本换行与排版效果${suffix}`;
  }

  return `${label}示例${suffix}`;
}

/**
 * Generates realistic sample data JSON from FieldsJson and/or LowCode form fields,
 * including multi-row detail arrays to test table pagination and repeating headers.
 */
export function buildSampleDataFromFields(
  fieldsJson?: string | PrintFieldsConfig | PrintFieldItem[] | null,
  formFields?: PrintFormFieldsDto | null,
  options?: BuildSampleDataOptions,
): PrintDataRecord {
  const config = parseFieldsConfig(fieldsJson, formFields);
  const detailRows = Math.max(1, options?.detailRows ?? DEFAULT_SAMPLE_DETAIL_ROWS);
  const sample: PrintDataRecord = {};

  for (const field of config.mainFields) {
    sample[field.field] = generateSampleFieldValue(field);
  }

  for (const table of config.detailTables) {
    const rows: PrintDataRecord[] = [];
    for (let i = 0; i < detailRows; i += 1) {
      const row: PrintDataRecord = { id: `sample-${table.code}-${i + 1}` };
      for (const col of table.columns) {
        row[col.field] = generateSampleFieldValue(col, i);
      }
      rows.push(row);
    }
    sample[table.code] = rows;
  }

  return sample;
}
