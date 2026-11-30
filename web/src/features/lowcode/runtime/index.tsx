import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { createForm, type Form as FormilyForm } from '@formily/core';
import { FormProvider } from '@formily/react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlertCircle,
  FileWarning,
  Loader2,
  Pencil,
  Plus,
  Printer,
  RotateCcw,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { useLocation, useParams } from 'react-router-dom';
import { toast } from 'sonner';
import { dictApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import { buildPrintData } from '@/features/print/printDataBuilder';
import type {
  PrintDataRecord,
  PrintTemplateDto,
} from '@/features/print/types';
import { ApiClientError } from '@/shared/api/client';
import type { ValidationErrorItem } from '@/shared/api/types';
import {
  compileListConfig,
  type FieldNode,
  type FieldPermissionMode,
  type FormDesign,
  type ListColumnConfig,
  type ListConfig,
  type ListSearchFieldConfig,
} from '@/shared/lowcode';
import {
  compileSchema,
  type DictOption,
  type DictOptionsMap,
} from '../compiler/compileSchema';
import { LowCodeSchemaField } from '../compiler/SchemaField';
import { lowcodeRuntimeApi } from './api';

export interface LowCodeRuntimePageProps {
  onPrint?: (context: { code: string; ids: string[] }) => void;
}

interface SubmitErrorState {
  message: string;
  errors?: ValidationErrorItem[];
}

const COLOR_TO_VARIANT: Record<string, BadgeProps['variant']> = {
  green: 'success',
  success: 'success',
  cyan: 'info',
  blue: 'info',
  processing: 'info',
  orange: 'warning',
  gold: 'warning',
  warning: 'warning',
  red: 'destructive',
  error: 'destructive',
  purple: 'purple',
  indigo: 'indigo',
  default: 'secondary',
};

function resolveFormCode(
  paramCode: string | undefined,
  pathname: string,
): string {
  const trimmed = paramCode?.trim();
  if (trimmed) {
    return trimmed;
  }
  const match = pathname.match(/^\/lowcode\/runtime\/([^/?#]+)/)?.[1];
  if (!match) {
    return '';
  }
  try {
    return decodeURIComponent(match);
  } catch {
    return match;
  }
}

function createFallbackDesign(code: string, name: string): FormDesign {
  return {
    layout: { columns: 2, labelWidth: 100 },
    main: {
      code,
      name,
      fields: [],
    },
    details: [],
    sections: [],
  };
}

function parseDesignJson(
  raw: string | null | undefined,
  fallbackCode: string,
  fallbackName: string,
): FormDesign {
  if (raw) {
    try {
      const parsed = JSON.parse(raw) as Partial<FormDesign>;
      if (parsed && parsed.main && parsed.layout) {
        return {
          layout: {
            columns: parsed.layout.columns ?? 2,
            labelWidth: parsed.layout.labelWidth ?? 100,
          },
          main: {
            code: parsed.main.code ?? fallbackCode,
            name: parsed.main.name ?? fallbackName,
            fields: Array.isArray(parsed.main.fields)
              ? parsed.main.fields
              : [],
          },
          details: Array.isArray(parsed.details) ? parsed.details : [],
          sections: Array.isArray(parsed.sections) ? parsed.sections : [],
        };
      }
    } catch {
      // Fallback below
    }
  }
  return createFallbackDesign(fallbackCode, fallbackName);
}

function parseListConfig(
  raw: string | null | undefined,
  design: FormDesign,
): ListConfig {
  if (raw) {
    try {
      const parsed = JSON.parse(raw) as Partial<ListConfig>;
      if (parsed && Array.isArray(parsed.columns)) {
        return {
          formCode: parsed.formCode ?? design.main.code,
          formName: parsed.formName ?? design.main.name,
          columns: parsed.columns,
          searchFields: Array.isArray(parsed.searchFields)
            ? parsed.searchFields
            : [],
        };
      }
    } catch {
      // Fallback below
    }
  }
  return compileListConfig(design);
}

function getMainFieldPermission(
  fieldCode: string,
  fieldPermissions?: Record<string, FieldPermissionMode>,
): FieldPermissionMode | undefined {
  if (!fieldPermissions) {
    return undefined;
  }
  return fieldPermissions[fieldCode] ?? fieldPermissions[`main.${fieldCode}`];
}

function getDetailFieldPermission(
  subTableCode: string,
  colCode: string,
  fieldPermissions?: Record<string, FieldPermissionMode>,
): FieldPermissionMode | undefined {
  if (!fieldPermissions) {
    return undefined;
  }
  return fieldPermissions[`${subTableCode}.${colCode}`];
}

function collectDictCodes(
  design: FormDesign,
  listConfig: ListConfig,
): string[] {
  const codes = new Set<string>();
  for (const field of design.main.fields) {
    if (field.dictCode) {
      codes.add(field.dictCode);
    }
  }
  for (const sub of design.details ?? []) {
    for (const col of sub.columns ?? []) {
      if (col.dictCode) {
        codes.add(col.dictCode);
      }
    }
  }
  for (const col of listConfig.columns) {
    if (col.dictCode) {
      codes.add(col.dictCode);
    }
  }
  for (const sf of listConfig.searchFields) {
    if (sf.dictCode) {
      codes.add(sf.dictCode);
    }
  }
  return Array.from(codes).sort();
}

function renderDictValue(
  value: unknown,
  options: DictOption[] | undefined,
): ReactNode {
  if (value === null || value === undefined || value === '') {
    return <span className="text-muted-foreground">-</span>;
  }

  const values = Array.isArray(value)
    ? value.map((item) => String(item))
    : typeof value === 'string' && value.includes(',')
      ? value
          .split(',')
          .map((item) => item.trim())
          .filter(Boolean)
      : [String(value)];

  if (values.length === 0) {
    return <span className="text-muted-foreground">-</span>;
  }

  return (
    <div className="flex flex-wrap items-center gap-1">
      {values.map((val) => {
        const matched = options?.find((opt) => String(opt.value) === val);
        if (!matched) {
          return (
            <Badge key={val} variant="secondary">
              {val}
            </Badge>
          );
        }
        const colorKey = (matched.color || '').trim().toLowerCase();
        const variant = COLOR_TO_VARIANT[colorKey] ?? 'secondary';
        return (
          <Badge key={val} variant={variant}>
            {matched.label}
          </Badge>
        );
      })}
    </div>
  );
}

function renderTableCell(
  col: ListColumnConfig,
  value: unknown,
  dictOptionsMap: DictOptionsMap,
): ReactNode {
  if (value === null || value === undefined || value === '') {
    return <span className="text-muted-foreground">-</span>;
  }

  if (col.dataType === 'dict' && col.dictCode) {
    return renderDictValue(value, dictOptionsMap[col.dictCode]);
  }

  if (col.dataType === 'bool' || col.widget === 'switch') {
    const boolVal =
      typeof value === 'boolean'
        ? value
        : value === 1 || value === '1' || value === 'true';
    return (
      <Badge variant={boolVal ? 'success' : 'secondary'}>
        {boolVal ? '是' : '否'}
      </Badge>
    );
  }

  if (col.dataType === 'date' || col.widget === 'date') {
    if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
      return <span className="tabular-nums">{value}</span>;
    }
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid() ? parsed.format('YYYY-MM-DD') : String(value)}
      </span>
    );
  }

  if (col.dataType === 'datetime' || col.widget === 'datetime') {
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid()
          ? parsed.format('YYYY-MM-DD HH:mm:ss')
          : String(value)}
      </span>
    );
  }

  const text = String(value);
  if (col.dataType === 'string' || col.dataType === 'text') {
    return (
      <span className="line-clamp-2" title={text}>
        {text}
      </span>
    );
  }

  return text;
}

function normalizeFieldInputValue(field: FieldNode, value: unknown): unknown {
  if (value === null || value === undefined) {
    return undefined;
  }

  if (field.widget === 'checkbox' && field.dataType === 'dict') {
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
          // Fall through to comma split
        }
      }
      return trimmed
        .split(',')
        .map((item) => item.trim())
        .filter(Boolean);
    }
    return [String(value)];
  }

  if (field.dataType === 'bool' || field.widget === 'switch') {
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
    if (/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/.test(value)) {
      return value;
    }
    const parsed = dayjs(value);
    return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
  }

  return value;
}

function normalizeFieldOutputValue(field: FieldNode, value: unknown): unknown {
  if (value === undefined) {
    return undefined;
  }
  if (
    field.widget === 'checkbox' &&
    field.dataType === 'dict' &&
    Array.isArray(value)
  ) {
    return value.join(',');
  }
  if (dayjs.isDayjs(value)) {
    return value.format(
      field.dataType === 'datetime' ? 'YYYY-MM-DD HH:mm:ss' : 'YYYY-MM-DD',
    );
  }
  return value;
}

function prepareFormValues(
  record: Record<string, unknown>,
  design: FormDesign,
): Record<string, unknown> {
  const initial: Record<string, unknown> = {};

  for (const field of design.main.fields) {
    if (record[field.code] !== undefined) {
      initial[field.code] = normalizeFieldInputValue(field, record[field.code]);
    }
  }

  for (const sub of design.details ?? []) {
    const rawValue = record[sub.code];
    const rawRows: unknown[] = Array.isArray(rawValue) ? rawValue : [];
    initial[sub.code] = rawRows.map((row) => {
      const rowObj = (
        typeof row === 'object' && row !== null ? row : {}
      ) as Record<string, unknown>;
      const nextRow: Record<string, unknown> = {};
      if (rowObj.id !== undefined && rowObj.id !== null && rowObj.id !== '') {
        nextRow.id = String(rowObj.id);
      }
      for (const col of sub.columns) {
        if (rowObj[col.code] !== undefined) {
          nextRow[col.code] = normalizeFieldInputValue(col, rowObj[col.code]);
        }
      }
      return nextRow;
    });
  }

  return initial;
}

function buildSubmitPayload(
  values: Record<string, unknown>,
  design: FormDesign,
  fieldPermissions?: Record<string, FieldPermissionMode>,
): Record<string, unknown> {
  const payload: Record<string, unknown> = {};

  for (const field of design.main.fields) {
    const perm = getMainFieldPermission(field.code, fieldPermissions);
    if (perm === 'Hidden' || perm === 'ReadOnly') {
      continue;
    }
    if (values[field.code] !== undefined) {
      payload[field.code] = normalizeFieldOutputValue(
        field,
        values[field.code],
      );
    }
  }

  for (const sub of design.details ?? []) {
    const subPerm = fieldPermissions?.[sub.code];
    if (subPerm === 'Hidden' || subPerm === 'ReadOnly') {
      continue;
    }
    const rawValue = values[sub.code];
    const rawRows: unknown[] = Array.isArray(rawValue) ? rawValue : [];
    payload[sub.code] = rawRows.map((row) => {
      const rowObj = (
        typeof row === 'object' && row !== null ? row : {}
      ) as Record<string, unknown>;
      const nextRow: Record<string, unknown> = {};
      if (rowObj.id !== undefined && rowObj.id !== null && rowObj.id !== '') {
        nextRow.id = String(rowObj.id);
      }
      for (const col of sub.columns) {
        const colPerm = getDetailFieldPermission(
          sub.code,
          col.code,
          fieldPermissions,
        );
        if (colPerm === 'Hidden' || colPerm === 'ReadOnly') {
          continue;
        }
        if (rowObj[col.code] !== undefined) {
          nextRow[col.code] = normalizeFieldOutputValue(col, rowObj[col.code]);
        }
      }
      return nextRow;
    });
  }

  return payload;
}

function extractSubmitError(error: unknown): SubmitErrorState {
  if (error instanceof ApiClientError) {
    return {
      message: error.message || '提交失败',
      errors: error.errors,
    };
  }
  if (typeof error === 'object' && error !== null) {
    const rec = error as Record<string, unknown>;
    const errors = Array.isArray(rec.errors)
      ? (rec.errors as ValidationErrorItem[])
      : undefined;
    const msg =
      typeof rec.message === 'string' && rec.message.trim()
        ? rec.message
        : errors && errors.length > 0
          ? errors.map((item) => item.message).join('; ')
          : '提交失败';
    return { message: msg, errors };
  }
  return { message: '提交失败' };
}

function applyServerErrorsToForm(
  form: FormilyForm,
  errors?: ValidationErrorItem[],
): void {
  if (!errors || errors.length === 0) {
    return;
  }
  for (const item of errors) {
    if (!item.field) {
      continue;
    }
    const normalizedPath = item.field.replace(/\[(\d+)\]/g, '.$1');
    form.setFieldState(normalizedPath, (state) => {
      state.selfErrors = [item.message];
    });
  }
}

function convertFilterValues(
  draftFilters: Record<string, string>,
  visibleSearchFields: ListSearchFieldConfig[],
): Record<string, unknown> {
  const searchFieldByCode = new Map(
    visibleSearchFields.map((sf) => [sf.code, sf]),
  );
  const filters: Record<string, unknown> = {};

  for (const [key, rawVal] of Object.entries(draftFilters)) {
    const sf = searchFieldByCode.get(key);
    if (!sf || rawVal === undefined || rawVal === '') {
      continue;
    }
    if (sf.dataType === 'bool' || sf.widget === 'switch') {
      filters[key] = rawVal === 'true';
      continue;
    }
    if (
      sf.dataType === 'int' ||
      sf.dataType === 'decimal' ||
      sf.widget === 'number'
    ) {
      const num = Number(rawVal);
      if (!Number.isNaN(num)) {
        filters[key] = num;
      }
      continue;
    }
    if (sf.dataType === 'datetime' || sf.widget === 'datetime') {
      const parsed = dayjs(rawVal);
      filters[key] = parsed.isValid()
        ? parsed.format('YYYY-MM-DD HH:mm:ss')
        : rawVal;
      continue;
    }
    const trimmed = rawVal.trim();
    if (trimmed) {
      filters[key] = trimmed;
    }
  }

  return filters;
}

export default function LowCodeRuntimePage({
  onPrint,
}: LowCodeRuntimePageProps) {
  const { code: paramCode } = useParams<{ code: string }>();
  const location = useLocation();
  const code = useMemo(
    () => resolveFormCode(paramCode, location.pathname),
    [paramCode, location.pathname],
  );

  if (!code) {
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-2 py-16 text-center">
          <FileWarning className="h-10 w-10 text-amber-500" />
          <h2 className="text-base font-semibold text-foreground">
            未指定低代码表单编码
          </h2>
          <p className="text-sm text-muted-foreground">
            请从左侧菜单或 /lowcode/runtime/:code 访问低代码表单页面。
          </p>
        </CardContent>
      </Card>
    );
  }

  return <LowCodeRuntimeView key={code} code={code} onPrint={onPrint} />;
}

function LowCodeRuntimeView({
  code,
  onPrint,
}: {
  code: string;
  onPrint?: (context: { code: string; ids: string[] }) => void;
}) {
  const queryClient = useQueryClient();

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [sortBy, setSortBy] = useState<string | undefined>(undefined);
  const [sortDesc, setSortDesc] = useState<boolean>(false);
  const [draftKeyword, setDraftKeyword] = useState('');
  const [draftFilters, setDraftFilters] = useState<Record<string, string>>({});
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [appliedFilters, setAppliedFilters] = useState<Record<string, unknown>>({});

  const [selectedRowKeys, setSelectedRowKeys] = useState<string[]>([]);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [drawerSession, setDrawerSession] = useState(0);
  const [submitError, setSubmitError] = useState<SubmitErrorState | null>(null);
  const [deleteIds, setDeleteIds] = useState<string[] | null>(null);

  const [printingLoading, setPrintingLoading] = useState(false);
  const [templatePickerOpen, setTemplatePickerOpen] = useState(false);
  const [availableTemplates, setAvailableTemplates] = useState<
    PrintTemplateDto[]
  >([]);
  const [selectedTemplateId, setSelectedTemplateId] = useState<string>('');
  const [pendingPrintIds, setPendingPrintIds] = useState<string[]>([]);
  const [printPreviewOpen, setPrintPreviewOpen] = useState(false);
  const [activePrintTemplate, setActivePrintTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [printRecords, setPrintRecords] = useState<PrintDataRecord[]>([]);

  const metaQuery = useQuery({
    queryKey: ['lowcode-runtime', 'meta', code],
    queryFn: () => lowcodeRuntimeApi.getMeta(code),
    enabled: Boolean(code),
  });

  const meta = metaQuery.data;

  const design = useMemo(
    () => parseDesignJson(meta?.designJson, code, meta?.name ?? code),
    [meta?.designJson, meta?.name, code],
  );

  const listConfig = useMemo(
    () => parseListConfig(meta?.listJson, design),
    [meta?.listJson, design],
  );

  const dictCodes = useMemo(
    () => collectDictCodes(design, listConfig),
    [design, listConfig],
  );

  const dictQuery = useQuery({
    queryKey: ['lowcode-runtime', 'dicts', code, dictCodes],
    enabled: Boolean(code) && Boolean(meta) && dictCodes.length > 0,
    staleTime: 5 * 60 * 1000,
    queryFn: async () => {
      const entries = await Promise.all(
        dictCodes.map(async (dictCode) => {
          try {
            const items = await dictApi.itemsByCode(dictCode);
            const options: DictOption[] = items.map((item) => ({
              label: item.label,
              value: item.value,
              color: item.color,
            }));
            return [dictCode, options] as const;
          } catch {
            return [dictCode, []] as const;
          }
        }),
      );
      return Object.fromEntries(entries) as DictOptionsMap;
    },
  });

  const dictOptionsMap = useMemo(
    () => dictQuery.data ?? {},
    [dictQuery.data],
  );

  const pageQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'page',
      code,
      page,
      pageSize,
      appliedKeyword,
      appliedFilters,
      sortBy,
      sortDesc,
    ],
    enabled: Boolean(meta),
    queryFn: () =>
      lowcodeRuntimeApi.page(code, {
        page,
        pageSize,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(Object.keys(appliedFilters).length > 0
          ? { filters: appliedFilters }
          : {}),
        ...(sortBy ? { sortBy, sortDesc } : {}),
      }),
  });

  const schema = useMemo(
    () => compileSchema(design, meta?.fieldPermissions, dictOptionsMap),
    [design, meta?.fieldPermissions, dictOptionsMap],
  );

  const form = useMemo(
    () => createForm({ validateFirst: false }),
    // Re-create form per drawer open session
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [drawerSession, code],
  );

  const recordQuery = useQuery({
    queryKey: ['lowcode-runtime', 'record', code, editingId],
    queryFn: () => lowcodeRuntimeApi.getRecord(code, editingId!),
    enabled: drawerOpen && Boolean(code) && Boolean(editingId),
    staleTime: 0,
  });

  useEffect(() => {
    if (drawerOpen && editingId && recordQuery.data) {
      form.setValues(prepareFormValues(recordQuery.data, design), 'overwrite');
    }
  }, [drawerOpen, editingId, recordQuery.data, design, form]);

  const saveMutation = useMutation({
    mutationFn: async (payload: Record<string, unknown>) => {
      if (editingId) {
        await lowcodeRuntimeApi.updateRecord(code, editingId, payload);
        return;
      }
      await lowcodeRuntimeApi.createRecord(code, payload);
    },
    onSuccess: async () => {
      toast.success(editingId ? '更新成功' : '新增成功');
      setDrawerOpen(false);
      setEditingId(null);
      setSubmitError(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
    },
    onError: (error) => {
      const parsed = extractSubmitError(error);
      setSubmitError(parsed);
      applyServerErrorsToForm(form, parsed.errors);
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (ids: string[]) => lowcodeRuntimeApi.deleteRecords(code, ids),
    onSuccess: async (_data, ids) => {
      toast.success('删除成功');
      const deletedSet = new Set(ids);
      setSelectedRowKeys((prev) =>
        prev.filter((key) => !deletedSet.has(String(key))),
      );
      setDeleteIds(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
    },
  });

  const visibleSearchFields = useMemo(
    () =>
      listConfig.searchFields.filter(
        (sf) =>
          getMainFieldPermission(sf.code, meta?.fieldPermissions) !== 'Hidden',
      ),
    [listConfig.searchFields, meta?.fieldPermissions],
  );

  const openCreateDrawer = () => {
    setEditingId(null);
    setSubmitError(null);
    setDrawerSession((prev) => prev + 1);
    setDrawerOpen(true);
  };

  const openEditDrawer = (record: Record<string, unknown>) => {
    const id =
      record.id !== undefined && record.id !== null ? String(record.id) : '';
    if (!id) {
      return;
    }
    setEditingId(id);
    setSubmitError(null);
    setDrawerSession((prev) => prev + 1);
    setDrawerOpen(true);
  };

  const closeDrawer = () => {
    setDrawerOpen(false);
    setEditingId(null);
    setSubmitError(null);
  };

  const confirmDelete = (ids: string[]) => {
    if (ids.length === 0) {
      return;
    }
    setDeleteIds(ids);
  };

  const fieldDictCodes = useMemo(() => {
    const mapping: Record<string, string> = {};
    for (const field of design.main.fields) {
      if (field.dictCode) {
        mapping[field.code] = field.dictCode;
      }
    }
    for (const sub of design.details ?? []) {
      for (const col of sub.columns ?? []) {
        if (col.dictCode) {
          mapping[`${sub.code}.${col.code}`] = col.dictCode;
        }
      }
    }
    return mapping;
  }, [design]);

  const openPrintPreviewWithTemplate = async (
    template: PrintTemplateDto,
    ids: string[],
  ) => {
    setPrintingLoading(true);
    try {
      const records = await Promise.all(
        ids.map((id) => lowcodeRuntimeApi.getRecord(code, id)),
      );
      const assembled = buildPrintData(records, dictOptionsMap, {
        fieldDictCodes,
      });
      setActivePrintTemplate(template);
      setPrintRecords(assembled);
      setPrintPreviewOpen(true);
    } catch {
      // Error surfaced by http interceptor
    } finally {
      setPrintingLoading(false);
    }
  };

  const handlePrint = async (ids: string[]) => {
    if (onPrint) {
      onPrint({ code, ids });
      return;
    }

    if (ids.length === 0) {
      toast.warning('请先选择至少一条要打印的记录');
      return;
    }

    if (!meta?.formId) {
      toast.warning('当前表单元数据缺失，无法加载打印模板');
      return;
    }

    setPrintingLoading(true);
    try {
      const allTemplates = await printTemplatesApi.byForm(meta.formId);
      const activeTemplates = allTemplates.filter((tpl) => tpl.status !== 0);
      const templates =
        activeTemplates.length > 0 ? activeTemplates : allTemplates;

      if (templates.length === 0) {
        toast.info(
          `表单「${meta?.name || code}」暂未绑定打印模板，请在打印模板管理中绑定该表单后再执行打印预览。`,
        );
        return;
      }

      if (templates.length === 1) {
        await openPrintPreviewWithTemplate(templates[0], ids);
        return;
      }

      setAvailableTemplates(templates);
      setSelectedTemplateId(templates[0].id);
      setPendingPrintIds(ids);
      setTemplatePickerOpen(true);
    } catch {
      // Error surfaced by http interceptor
    } finally {
      setPrintingLoading(false);
    }
  };

  const handleDrawerSubmit = async () => {
    setSubmitError(null);
    form.clearErrors();
    try {
      await form.submit(async (values) => {
        const payload = buildSubmitPayload(
          values as Record<string, unknown>,
          design,
          meta?.fieldPermissions,
        );
        await saveMutation.mutateAsync(payload);
      });
    } catch {
      // Formily validation errors or API errors are handled inline
    }
  };

  const handleSearch = () => {
    setPage(1);
    setAppliedKeyword(draftKeyword.trim());
    setAppliedFilters(convertFilterValues(draftFilters, visibleSearchFields));
  };

  const handleResetFilters = () => {
    setDraftKeyword('');
    setDraftFilters({});
    setAppliedKeyword('');
    setAppliedFilters({});
    setPage(1);
  };

  const columns = useMemo<ColumnDef<Record<string, unknown>>[]>(() => {
    const result: ColumnDef<Record<string, unknown>>[] = [];

    for (const col of listConfig.columns) {
      if (
        getMainFieldPermission(col.code, meta?.fieldPermissions) === 'Hidden'
      ) {
        continue;
      }

      result.push({
        id: col.code,
        accessorKey: col.code,
        header: col.label,
        size: col.width,
        enableSorting: Boolean(col.sortable),
        cell: ({ row }) =>
          renderTableCell(col, row.original[col.code], dictOptionsMap),
      });
    }

    result.push({
      id: '__actions__',
      header: '操作',
      size: 210,
      enableHiding: false,
      enableSorting: false,
      cell: ({ row }) => {
        const record = row.original;
        const rowId =
          record.id !== undefined && record.id !== null
            ? String(record.id)
            : '';
        return (
          <div className="flex items-center gap-1">
            <Auth code={`lc:${code}:edit`}>
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditDrawer(record)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code={`lc:${code}:print`}>
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                disabled={printingLoading}
                onClick={() => void handlePrint(rowId ? [rowId] : [])}
              >
                <Printer className="h-3.5 w-3.5" />
                打印
              </Button>
            </Auth>
            <Auth code={`lc:${code}:delete`}>
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => {
                  if (rowId) {
                    confirmDelete([rowId]);
                  }
                }}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            </Auth>
          </div>
        );
      },
    });

    return result;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    code,
    dictOptionsMap,
    listConfig.columns,
    meta?.fieldPermissions,
    printingLoading,
  ]);

  if (metaQuery.isLoading) {
    return (
      <Card>
        <CardContent className="flex items-center justify-center py-16">
          <div className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="h-5 w-5 animate-spin text-primary" />
            <span>正在加载表单配置...</span>
          </div>
        </CardContent>
      </Card>
    );
  }

  if (metaQuery.isError || !meta) {
    const errMsg =
      metaQuery.error instanceof Error
        ? metaQuery.error.message
        : '加载表单元数据失败';
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-3 py-14 text-center">
          <AlertCircle className="h-10 w-10 text-destructive" />
          <div className="space-y-1">
            <h2 className="text-base font-semibold text-foreground">
              表单加载失败
            </h2>
            <p className="text-sm text-muted-foreground">{errMsg}</p>
          </div>
          <Button onClick={() => void metaQuery.refetch()}>重试</Button>
        </CardContent>
      </Card>
    );
  }

  const isBatchDelete = (deleteIds?.length ?? 0) > 1;

  return (
    <div className="space-y-4">
      <PageHeader
        title={meta.name || code}
        subtitle={`表单编码：${meta.code} · 版本 v${meta.version}`}
        actions={
          <>
            <Auth code={`lc:${code}:add`}>
              <Button onClick={openCreateDrawer}>
                <Plus className="h-4 w-4" />
                新增
              </Button>
            </Auth>
            <Auth code={`lc:${code}:delete`}>
              <Button
                variant="destructive"
                disabled={selectedRowKeys.length === 0}
                onClick={() => confirmDelete(selectedRowKeys)}
              >
                <Trash2 className="h-4 w-4" />
                批量删除
                {selectedRowKeys.length > 0
                  ? ` (${selectedRowKeys.length})`
                  : ''}
              </Button>
            </Auth>
            <Auth code={`lc:${code}:print`}>
              <Button
                variant="outline"
                disabled={printingLoading}
                onClick={() => void handlePrint(selectedRowKeys)}
              >
                {printingLoading ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Printer className="h-4 w-4" />
                )}
                打印
                {selectedRowKeys.length > 0
                  ? ` (${selectedRowKeys.length})`
                  : ''}
              </Button>
            </Auth>
          </>
        }
      />

      <DataTable<Record<string, unknown>>
        data={pageQuery.data?.items ?? []}
        columns={columns}
        getRowId={(row, idx) =>
          row.id !== undefined && row.id !== null ? String(row.id) : String(idx)
        }
        loading={pageQuery.isLoading || pageQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={pageQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextPageSize) => {
          setPage(nextPage);
          setPageSize(nextPageSize);
        }}
        onSortChange={(nextSortBy, nextSortDesc) => {
          setSortBy(nextSortBy);
          setSortDesc(nextSortDesc);
          setPage(1);
        }}
        enableRowSelection
        selectedRowKeys={selectedRowKeys}
        onSelectionChange={(keys) => setSelectedRowKeys(keys)}
        searchSlot={
          <>
            <Input
              aria-label="关键字"
              placeholder="请输入关键字"
              value={draftKeyword}
              onChange={(e) => setDraftKeyword(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleSearch();
                }
              }}
              className="h-8 w-44 text-xs"
            />
            {visibleSearchFields.map((sf) => {
              const val = draftFilters[sf.code] ?? '';
              const setVal = (next: string) =>
                setDraftFilters((prev) => ({ ...prev, [sf.code]: next }));

              if (
                sf.dataType === 'dict' ||
                (sf.dictCode &&
                  (sf.widget === 'select' ||
                    sf.widget === 'radio' ||
                    sf.widget === 'checkbox'))
              ) {
                const options = sf.dictCode
                  ? (dictOptionsMap[sf.dictCode] ?? [])
                  : [];
                return (
                  <SimpleSelect
                    key={sf.code}
                    aria-label={sf.label}
                    placeholder={`请选择${sf.label}`}
                    allowClear
                    clearLabel={`全部${sf.label}`}
                    value={val}
                    onValueChange={setVal}
                    className="h-8 w-36 text-xs"
                    options={options.map((opt) => ({
                      label: opt.label,
                      value: String(opt.value),
                    }))}
                  />
                );
              }

              if (sf.dataType === 'bool' || sf.widget === 'switch') {
                return (
                  <SimpleSelect
                    key={sf.code}
                    aria-label={sf.label}
                    placeholder={`请选择${sf.label}`}
                    allowClear
                    clearLabel={`全部${sf.label}`}
                    value={val}
                    onValueChange={setVal}
                    className="h-8 w-32 text-xs"
                    options={[
                      { label: '是', value: 'true' },
                      { label: '否', value: 'false' },
                    ]}
                  />
                );
              }

              if (sf.dataType === 'date' || sf.widget === 'date') {
                return (
                  <Input
                    key={sf.code}
                    type="date"
                    aria-label={sf.label}
                    placeholder={`请选择${sf.label}`}
                    value={val}
                    onChange={(e) => setVal(e.target.value)}
                    className="h-8 w-36 text-xs"
                  />
                );
              }

              if (sf.dataType === 'datetime' || sf.widget === 'datetime') {
                return (
                  <Input
                    key={sf.code}
                    type="datetime-local"
                    aria-label={sf.label}
                    placeholder={`请选择${sf.label}`}
                    value={val}
                    onChange={(e) => setVal(e.target.value)}
                    className="h-8 w-44 text-xs"
                  />
                );
              }

              if (
                sf.dataType === 'int' ||
                sf.dataType === 'decimal' ||
                sf.widget === 'number'
              ) {
                return (
                  <Input
                    key={sf.code}
                    type="number"
                    aria-label={sf.label}
                    placeholder={`请输入${sf.label}`}
                    value={val}
                    onChange={(e) => setVal(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        handleSearch();
                      }
                    }}
                    className="h-8 w-36 text-xs"
                  />
                );
              }

              return (
                <Input
                  key={sf.code}
                  aria-label={sf.label}
                  placeholder={`请输入${sf.label}`}
                  value={val}
                  onChange={(e) => setVal(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      handleSearch();
                    }
                  }}
                  className="h-8 w-40 text-xs"
                />
              );
            })}
            <Button size="sm" variant="secondary" onClick={handleSearch}>
              <Search className="h-3.5 w-3.5" />
              查询
            </Button>
            <Button size="sm" variant="ghost" onClick={handleResetFilters}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </>
        }
      />

      {/* Master-Detail Formily Sheet */}
      <Sheet
        open={drawerOpen}
        onOpenChange={(next) => {
          if (!next) {
            closeDrawer();
          }
        }}
      >
        <SheetContent
          side="right"
          className="flex h-full w-full flex-col gap-0 p-0 sm:max-w-4xl"
        >
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>
              {editingId
                ? `编辑${meta.name || code}`
                : `新增${meta.name || code}`}
            </SheetTitle>
            <SheetDescription className="sr-only">
              填写主表与明细子表字段并保存业务数据
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 space-y-4 overflow-y-auto px-6 py-4">
            {submitError ? (
              <Alert variant="destructive" className="relative pr-9">
                <AlertCircle className="h-4 w-4" />
                <AlertTitle>{submitError.message}</AlertTitle>
                {submitError.errors && submitError.errors.length > 0 ? (
                  <AlertDescription>
                    <ul className="mt-1 list-disc space-y-0.5 pl-4">
                      {submitError.errors.map((item, idx) => (
                        <li key={`${item.field}-${idx}`}>
                          {item.field ? `${item.field}: ` : ''}
                          {item.message}
                        </li>
                      ))}
                    </ul>
                  </AlertDescription>
                ) : null}
                <button
                  type="button"
                  aria-label="关闭错误提示"
                  onClick={() => setSubmitError(null)}
                  className="absolute top-3 right-3 rounded p-0.5 text-destructive/80 hover:bg-destructive/15 hover:text-destructive cursor-pointer"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
              </Alert>
            ) : null}

            {Boolean(editingId) && recordQuery.isError ? (
              <Alert variant="destructive">
                <AlertCircle className="h-4 w-4" />
                <AlertTitle>加载记录详情失败</AlertTitle>
                <AlertDescription>
                  {recordQuery.error instanceof Error
                    ? recordQuery.error.message
                    : '请关闭后重试'}
                </AlertDescription>
              </Alert>
            ) : (
              <div className="relative">
                {Boolean(editingId) && recordQuery.isFetching ? (
                  <div className="mb-3 flex items-center gap-2 rounded-lg border border-border bg-muted/40 px-3 py-2 text-xs text-muted-foreground">
                    <Loader2 className="h-3.5 w-3.5 animate-spin text-primary" />
                    <span>正在加载记录详情...</span>
                  </div>
                ) : null}
                <FormProvider form={form}>
                  <LowCodeSchemaField schema={schema} />
                </FormProvider>
              </div>
            )}
          </div>

          <SheetFooter className="border-t border-border bg-muted/20 px-6 py-3.5">
            <Button variant="outline" onClick={closeDrawer}>
              取消
            </Button>
            <Button
              disabled={
                saveMutation.isPending ||
                (Boolean(editingId) && recordQuery.isFetching)
              }
              onClick={() => void handleDrawerSubmit()}
            >
              {saveMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              保存
            </Button>
          </SheetFooter>
        </SheetContent>
      </Sheet>

      {/* Delete / Batch Delete Confirmation */}
      <ConfirmDialog
        open={Boolean(deleteIds && deleteIds.length > 0)}
        onOpenChange={(next) => {
          if (!next) {
            setDeleteIds(null);
          }
        }}
        title={isBatchDelete ? '确认批量删除' : '确认删除'}
        description={
          isBatchDelete
            ? `确认删除选中的 ${deleteIds?.length ?? 0} 条记录吗？删除后主从数据将一并软删除。`
            : '确认删除该记录吗？删除后主从数据将一并软删除。'
        }
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deleteIds && deleteIds.length > 0) {
            await deleteMutation.mutateAsync(deleteIds);
          }
        }}
      />

      {/* Print Template Picker Dialog */}
      <Dialog
        open={templatePickerOpen}
        onOpenChange={(next) => {
          setTemplatePickerOpen(next);
          if (!next) {
            setPendingPrintIds([]);
          }
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>选择打印模板</DialogTitle>
            <DialogDescription>
              该表单绑定了多个打印模板，请选择一个模板用于本次打印预览。
            </DialogDescription>
          </DialogHeader>

          <RadioGroup
            value={selectedTemplateId}
            onValueChange={setSelectedTemplateId}
            className="gap-2.5 py-1"
          >
            {availableTemplates.map((tpl) => {
              const radioId = `print-tpl-${tpl.id}`;
              return (
                <div
                  key={tpl.id}
                  className="flex items-center gap-3 rounded-lg border border-border px-3.5 py-2.5 hover:bg-muted/40"
                >
                  <RadioGroupItem id={radioId} value={tpl.id} />
                  <Label
                    htmlFor={radioId}
                    className="flex flex-1 cursor-pointer items-center justify-between gap-2 font-normal"
                  >
                    <span className="font-medium text-foreground">
                      {tpl.name}
                    </span>
                    <Badge variant="outline">{tpl.paperType || 'A4'}</Badge>
                  </Label>
                </div>
              );
            })}
          </RadioGroup>

          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => {
                setTemplatePickerOpen(false);
                setPendingPrintIds([]);
              }}
            >
              取消
            </Button>
            <Button
              disabled={printingLoading}
              onClick={() => {
                const picked =
                  availableTemplates.find(
                    (item) => item.id === selectedTemplateId,
                  ) ?? availableTemplates[0];
                if (!picked) {
                  return;
                }
                setTemplatePickerOpen(false);
                void openPrintPreviewWithTemplate(picked, pendingPrintIds);
              }}
            >
              {printingLoading ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确认预览
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Print Preview Modal */}
      <PrintPreviewModal
        open={printPreviewOpen}
        template={activePrintTemplate}
        data={printRecords}
        onClose={() => {
          setPrintPreviewOpen(false);
          setActivePrintTemplate(null);
          setPrintRecords([]);
        }}
      />
    </div>
  );
}
