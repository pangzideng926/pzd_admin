import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
  PrinterOutlined,
} from '@ant-design/icons';
import {
  ProTable,
  type ActionType,
  type ProColumns,
} from '@ant-design/pro-components';
import { createForm, type Form as FormilyForm } from '@formily/core';
import { FormProvider } from '@formily/react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Alert,
  App,
  Button,
  Card,
  Drawer,
  Modal,
  Radio,
  Result,
  Space,
  Spin,
  Tag,
} from 'antd';
import dayjs from 'dayjs';
import { useLocation, useParams } from 'react-router-dom';
import { dictApi } from '@/app/http';
import { Auth } from '@/components/Auth';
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
            fields: Array.isArray(parsed.main.fields) ? parsed.main.fields : [],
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

function collectDictCodes(design: FormDesign, listConfig: ListConfig): string[] {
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
    return '-';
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
    return '-';
  }

  return (
    <Space size={4} wrap>
      {values.map((val) => {
        const matched = options?.find((opt) => String(opt.value) === val);
        if (!matched) {
          return <Tag key={val}>{val}</Tag>;
        }
        return (
          <Tag key={val} color={matched.color || undefined}>
            {matched.label}
          </Tag>
        );
      })}
    </Space>
  );
}

function renderTableCell(
  col: ListColumnConfig,
  value: unknown,
  dictOptionsMap: DictOptionsMap,
): ReactNode {
  if (value === null || value === undefined || value === '') {
    return '-';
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
      <Tag color={boolVal ? 'success' : 'default'}>
        {boolVal ? '是' : '否'}
      </Tag>
    );
  }

  if (col.dataType === 'date' || col.widget === 'date') {
    if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
      return value;
    }
    const parsed = dayjs(String(value));
    return parsed.isValid() ? parsed.format('YYYY-MM-DD') : String(value);
  }

  if (col.dataType === 'datetime' || col.widget === 'datetime') {
    const parsed = dayjs(String(value));
    return parsed.isValid()
      ? parsed.format('YYYY-MM-DD HH:mm:ss')
      : String(value);
  }

  return String(value);
}

function buildSearchFieldConfig(
  field: Pick<ListSearchFieldConfig, 'label' | 'dataType' | 'widget' | 'dictCode'>,
  dictOptionsMap: DictOptionsMap,
): Partial<ProColumns<Record<string, unknown>>> {
  if (
    field.dataType === 'dict' ||
    (field.dictCode &&
      (field.widget === 'select' ||
        field.widget === 'radio' ||
        field.widget === 'checkbox'))
  ) {
    const options = field.dictCode ? (dictOptionsMap[field.dictCode] ?? []) : [];
    return {
      valueType: 'select',
      fieldProps: {
        placeholder: `请选择${field.label}`,
        allowClear: true,
        options: options.map((opt) => ({
          label: opt.label,
          value: opt.value,
        })),
      },
    };
  }

  if (field.dataType === 'bool' || field.widget === 'switch') {
    return {
      valueType: 'select',
      fieldProps: {
        placeholder: `请选择${field.label}`,
        allowClear: true,
        options: [
          { label: '是', value: true },
          { label: '否', value: false },
        ],
      },
    };
  }

  if (field.dataType === 'date' || field.widget === 'date') {
    return {
      valueType: 'date',
      fieldProps: {
        placeholder: `请选择${field.label}`,
        allowClear: true,
      },
    };
  }

  if (field.dataType === 'datetime' || field.widget === 'datetime') {
    return {
      valueType: 'dateTime',
      fieldProps: {
        placeholder: `请选择${field.label}`,
        allowClear: true,
      },
    };
  }

  if (
    field.dataType === 'int' ||
    field.dataType === 'decimal' ||
    field.widget === 'number'
  ) {
    return {
      valueType: 'digit',
      fieldProps: {
        placeholder: `请输入${field.label}`,
        style: { width: '100%' },
      },
    };
  }

  return {
    valueType: 'text',
    fieldProps: {
      placeholder: `请输入${field.label}`,
      allowClear: true,
    },
  };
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
    const message =
      typeof rec.message === 'string' && rec.message.trim()
        ? rec.message
        : errors && errors.length > 0
          ? errors.map((item) => item.message).join('; ')
          : '提交失败';
    return { message, errors };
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
      <Result
        status="warning"
        title="未指定低代码表单编码"
        subTitle="请从左侧菜单或 /lowcode/runtime/:code 访问低代码表单页面。"
      />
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
  const { message, modal } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType | undefined>(undefined);

  const [selectedRowKeys, setSelectedRowKeys] = useState<string[]>([]);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [drawerSession, setDrawerSession] = useState(0);
  const [submitError, setSubmitError] = useState<SubmitErrorState | null>(null);

  const [printingLoading, setPrintingLoading] = useState(false);
  const [templatePickerOpen, setTemplatePickerOpen] = useState(false);
  const [availableTemplates, setAvailableTemplates] = useState<PrintTemplateDto[]>([]);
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
      message.success(editingId ? '更新成功' : '新增成功');
      setDrawerOpen(false);
      setEditingId(null);
      setSubmitError(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      actionRef.current?.reload();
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
      message.success('删除成功');
      const deletedSet = new Set(ids);
      setSelectedRowKeys((prev) =>
        prev.filter((key) => !deletedSet.has(String(key))),
      );
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      actionRef.current?.reload();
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
    const id = record.id !== undefined && record.id !== null ? String(record.id) : '';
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
    const isBatch = ids.length > 1;
    modal.confirm({
      title: isBatch ? '确认批量删除' : '确认删除',
      content: isBatch
        ? `确认删除选中的 ${ids.length} 条记录吗？删除后主从数据将一并软删除。`
        : '确认删除该记录吗？删除后主从数据将一并软删除。',
      okText: '确认删除',
      okButtonProps: { danger: true },
      cancelText: '取消',
      onOk: async () => {
        await deleteMutation.mutateAsync(ids);
      },
    });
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
      message.warning('请先选择至少一条要打印的记录');
      return;
    }

    if (!meta?.formId) {
      message.warning('当前表单元数据缺失，无法加载打印模板');
      return;
    }

    setPrintingLoading(true);
    try {
      const allTemplates = await printTemplatesApi.byForm(meta.formId);
      const activeTemplates = allTemplates.filter((tpl) => tpl.status !== 0);
      const templates =
        activeTemplates.length > 0 ? activeTemplates : allTemplates;

      if (templates.length === 0) {
        modal.info({
          title: '打印提示',
          content: `表单「${meta?.name || code}」暂未绑定打印模板，请在打印模板管理中绑定该表单后再执行打印预览。`,
          okText: '知道了',
        });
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

  const columns = useMemo<ProColumns<Record<string, unknown>>[]>(() => {
    const searchFieldByCode = new Map(
      visibleSearchFields.map((sf) => [sf.code, sf]),
    );
    const renderedColumnCodes = new Set<string>();

    const result: ProColumns<Record<string, unknown>>[] = [
      {
        title: '关键字',
        dataIndex: 'keyword',
        hideInTable: true,
        fieldProps: {
          placeholder: '请输入关键字',
          allowClear: true,
        },
      },
    ];

    for (const col of listConfig.columns) {
      if (
        getMainFieldPermission(col.code, meta?.fieldPermissions) === 'Hidden'
      ) {
        continue;
      }
      renderedColumnCodes.add(col.code);
      const isSearchable = searchFieldByCode.has(col.code);
      const searchProps = isSearchable
        ? buildSearchFieldConfig(col, dictOptionsMap)
        : { search: false as const };

      result.push({
        title: col.label,
        dataIndex: col.code,
        width: col.width,
        sorter: col.sortable,
        ellipsis: col.dataType === 'string' || col.dataType === 'text',
        ...searchProps,
        render: (_, record) =>
          renderTableCell(col, record[col.code], dictOptionsMap),
      });
    }

    for (const sf of visibleSearchFields) {
      if (renderedColumnCodes.has(sf.code)) {
        continue;
      }
      result.push({
        title: sf.label,
        dataIndex: sf.code,
        hideInTable: true,
        ...buildSearchFieldConfig(sf, dictOptionsMap),
      });
    }

    result.push({
      title: '操作',
      valueType: 'option',
      fixed: 'right',
      width: 210,
      render: (_, record) => {
        const rowId =
          record.id !== undefined && record.id !== null
            ? String(record.id)
            : '';
        return (
          <Space size={4}>
            <Auth code={`lc:${code}:edit`}>
              <Button
                type="link"
                size="small"
                icon={<EditOutlined />}
                onClick={() => openEditDrawer(record)}
              >
                编辑
              </Button>
            </Auth>
            <Auth code={`lc:${code}:print`}>
              <Button
                type="link"
                size="small"
                icon={<PrinterOutlined />}
                loading={printingLoading}
                onClick={() => void handlePrint(rowId ? [rowId] : [])}
              >
                打印
              </Button>
            </Auth>
            <Auth code={`lc:${code}:delete`}>
              <Button
                type="link"
                size="small"
                danger
                icon={<DeleteOutlined />}
                onClick={() => {
                  if (rowId) {
                    confirmDelete([rowId]);
                  }
                }}
              >
                删除
              </Button>
            </Auth>
          </Space>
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
    visibleSearchFields,
  ]);

  if (metaQuery.isLoading) {
    return (
      <Card>
        <div
          style={{
            display: 'flex',
            justifyContent: 'center',
            padding: 48,
          }}
        >
          <Spin size="large" />
        </div>
      </Card>
    );
  }

  if (metaQuery.isError || !meta) {
    const errMsg =
      metaQuery.error instanceof Error
        ? metaQuery.error.message
        : '加载表单元数据失败';
    return (
      <Result
        status="error"
        title="表单加载失败"
        subTitle={errMsg}
        extra={
          <Button type="primary" onClick={() => void metaQuery.refetch()}>
            重试
          </Button>
        }
      />
    );
  }

  return (
    <>
      <ProTable<Record<string, unknown>>
        key={code}
        headerTitle={meta.name || code}
        rowKey="id"
        actionRef={actionRef}
        columns={columns}
        search={{ labelWidth: 'auto' }}
        pagination={{ defaultPageSize: 10, showSizeChanger: true }}
        scroll={{ x: 'max-content' }}
        rowSelection={{
          selectedRowKeys,
          onChange: (keys) => setSelectedRowKeys(keys.map(String)),
        }}
        request={async (params, sort) => {
          try {
            const searchFieldByCode = new Map(
              visibleSearchFields.map((sf) => [sf.code, sf]),
            );
            const filters: Record<string, unknown> = {};

            for (const [key, rawVal] of Object.entries(params)) {
              const sf = searchFieldByCode.get(key);
              if (!sf) {
                continue;
              }
              if (rawVal === undefined || rawVal === null || rawVal === '') {
                continue;
              }
              if (typeof rawVal === 'string') {
                const trimmed = rawVal.trim();
                if (trimmed) {
                  filters[key] = trimmed;
                }
              } else if (dayjs.isDayjs(rawVal)) {
                filters[key] = rawVal.format(
                  sf.dataType === 'datetime'
                    ? 'YYYY-MM-DD HH:mm:ss'
                    : 'YYYY-MM-DD',
                );
              } else {
                filters[key] = rawVal;
              }
            }

            let sortBy: string | undefined;
            let sortDesc: boolean | undefined;
            if (sort) {
              for (const [field, order] of Object.entries(sort)) {
                if (order === 'ascend' || order === 'descend') {
                  sortBy = field;
                  sortDesc = order === 'descend';
                  break;
                }
              }
            }

            const keyword =
              typeof params.keyword === 'string' && params.keyword.trim()
                ? params.keyword.trim()
                : undefined;

            const result = await lowcodeRuntimeApi.page(code, {
              page: params.current ?? 1,
              pageSize: params.pageSize ?? 10,
              ...(keyword ? { keyword } : {}),
              ...(Object.keys(filters).length > 0 ? { filters } : {}),
              ...(sortBy ? { sortBy, sortDesc } : {}),
            });

            return {
              data: result.items,
              total: result.total,
              success: true,
            };
          } catch {
            return {
              data: [],
              total: 0,
              success: false,
            };
          }
        }}
        toolBarRender={() => [
          <Auth key="add" code={`lc:${code}:add`}>
            <Button
              type="primary"
              icon={<PlusOutlined />}
              onClick={openCreateDrawer}
            >
              新增
            </Button>
          </Auth>,
          <Auth key="batchDelete" code={`lc:${code}:delete`}>
            <Button
              danger
              icon={<DeleteOutlined />}
              disabled={selectedRowKeys.length === 0}
              onClick={() => confirmDelete(selectedRowKeys)}
            >
              批量删除
              {selectedRowKeys.length > 0 ? ` (${selectedRowKeys.length})` : ''}
            </Button>
          </Auth>,
          <Auth key="print" code={`lc:${code}:print`}>
            <Button
              icon={<PrinterOutlined />}
              loading={printingLoading}
              onClick={() => void handlePrint(selectedRowKeys)}
            >
              打印
              {selectedRowKeys.length > 0 ? ` (${selectedRowKeys.length})` : ''}
            </Button>
          </Auth>,
        ]}
      />

      <Drawer
        title={
          editingId
            ? `编辑${meta.name || code}`
            : `新增${meta.name || code}`
        }
        open={drawerOpen}
        width={900}
        destroyOnHidden
        onClose={closeDrawer}
        extra={
          <Space>
            <Button onClick={closeDrawer}>取消</Button>
            <Button
              type="primary"
              loading={saveMutation.isPending}
              disabled={Boolean(editingId) && recordQuery.isFetching}
              onClick={() => void handleDrawerSubmit()}
            >
              保存
            </Button>
          </Space>
        }
      >
        {submitError && (
          <Alert
            type="error"
            showIcon
            closable
            onClose={() => setSubmitError(null)}
            style={{ marginBottom: 16 }}
            message={submitError.message}
            description={
              submitError.errors && submitError.errors.length > 0 ? (
                <ul style={{ margin: '4px 0 0', paddingLeft: 18 }}>
                  {submitError.errors.map((item, idx) => (
                    <li key={`${item.field}-${idx}`}>
                      {item.field ? `${item.field}: ` : ''}
                      {item.message}
                    </li>
                  ))}
                </ul>
              ) : undefined
            }
          />
        )}

        {Boolean(editingId) && recordQuery.isError ? (
          <Alert
            type="error"
            showIcon
            message="加载记录详情失败"
            description={
              recordQuery.error instanceof Error
                ? recordQuery.error.message
                : '请关闭后重试'
            }
          />
        ) : (
          <Spin spinning={Boolean(editingId) && recordQuery.isFetching}>
            <FormProvider form={form}>
              <LowCodeSchemaField schema={schema} />
            </FormProvider>
          </Spin>
        )}
      </Drawer>

      <Modal
        title="选择打印模板"
        open={templatePickerOpen}
        destroyOnHidden
        confirmLoading={printingLoading}
        okText="确认预览"
        cancelText="取消"
        onCancel={() => {
          setTemplatePickerOpen(false);
          setPendingPrintIds([]);
        }}
        onOk={() => {
          const picked =
            availableTemplates.find((item) => item.id === selectedTemplateId) ??
            availableTemplates[0];
          if (!picked) {
            return;
          }
          setTemplatePickerOpen(false);
          void openPrintPreviewWithTemplate(picked, pendingPrintIds);
        }}
      >
        <Radio.Group
          value={selectedTemplateId}
          onChange={(e) => setSelectedTemplateId(String(e.target.value))}
          style={{ width: '100%' }}
        >
          <Space direction="vertical" style={{ width: '100%' }}>
            {availableTemplates.map((tpl) => (
              <Radio key={tpl.id} value={tpl.id}>
                <Space>
                  <span>{tpl.name}</span>
                  <Tag>{tpl.paperType || 'A4'}</Tag>
                </Space>
              </Radio>
            ))}
          </Space>
        </Radio.Group>
      </Modal>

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
    </>
  );
}
