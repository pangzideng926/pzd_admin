import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Lock, Plus, Sparkles, Trash2 } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import { lowcodeDatasourcesApi } from '../api';
import {
  CONTROL_DATATYPE_COMPATIBILITY,
  SELECTION_CONTROLS,
  suggestFieldCode,
  toPhysicalColumnName,
  type DataSourcePickerMode,
  type DataSourceRef,
  type Field,
  type FieldControlType,
  type FieldDataType,
  type FieldDefaultType,
  type FieldListSummary,
  type FillMap,
  type HeaderGroup,
  type JsonLogic,
  type PageConfig,
  type RuleScope,
  type SystemFieldDescriptor,
} from '@/shared/lowcode';
import { JsonLogicEditor, type FieldRefOption } from './JsonLogicEditor';
import {
  FIELD_CONTROL_OPTIONS,
  FIELD_DATATYPE_OPTIONS,
  FIELD_DEFAULT_TYPE_OPTIONS,
  FIELD_SLOT_OPTIONS,
  isControlCompatible,
} from './defaults';
import {
  extractTargetPageFields,
  useDictTypesForConfig,
  usePublishedPagesForConfig,
  useRuleRefAndParamOptions,
  type TargetPageFieldMeta,
} from './useConfigReferenceData';

export interface FieldEditorProps {
  field: Field;
  scope: 'header' | 'detail';
  groups?: readonly HeaderGroup[];
  pageConfig?: PageConfig;
  currentDetailCode?: string;
  isSystemStorage?: boolean;
  systemField?: SystemFieldDescriptor | null;
  onChange: (nextField: Field) => void;
}

type SourceType = DataSourceRef['type'];

function createDefaultSource(type: SourceType): DataSourceRef {
  switch (type) {
    case 'dict':
      return { type: 'dict', dictCode: '' };
    case 'options':
      return { type: 'options', options: [{ value: '1', label: '选项1' }] };
    case 'page':
      return {
        type: 'page',
        pageCode: '',
        valueField: 'id',
        labelField: 'name',
      };
    case 'entity':
      return { type: 'entity', entity: 'user' };
    case 'sql':
      return { type: 'sql', datasourceCode: '' };
  }
}

function KeyValueMapEditor({
  title,
  keyPlaceholder,
  valuePlaceholder,
  keyOptions,
  valueOptions,
  value,
  onChange,
}: {
  title: string;
  keyPlaceholder: string;
  valuePlaceholder: string;
  keyOptions?: ReadonlyArray<{ label: string; value: string }>;
  valueOptions?: ReadonlyArray<{ label: string; value: string }>;
  value?: Record<string, string>;
  onChange: (next: Record<string, string> | undefined) => void;
}) {
  const [manualInput, setManualInput] = useState(false);
  const entries = Object.entries(value ?? {});
  const hasDropdowns =
    !manualInput &&
    ((keyOptions?.length ?? 0) > 0 || (valueOptions?.length ?? 0) > 0);

  const updateEntries = (nextPairs: Array<[string, string]>) => {
    if (nextPairs.length === 0) {
      onChange(undefined);
      return;
    }
    const nextObj: Record<string, string> = {};
    for (const [k, v] of nextPairs) {
      nextObj[k] = v;
    }
    onChange(nextObj);
  };

  return (
    <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-2.5">
      <div className="flex items-center justify-between gap-2">
        <span className="text-xs font-medium text-foreground">{title}</span>
        <div className="flex items-center gap-2">
          {(keyOptions?.length ?? 0) > 0 || (valueOptions?.length ?? 0) > 0 ? (
            <button
              type="button"
              className="cursor-pointer text-[11px] text-primary hover:underline"
              onClick={() => setManualInput((v) => !v)}
            >
              {manualInput ? '切换下拉' : '手输'}
            </button>
          ) : null}
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-6 px-2 text-xs"
            onClick={() => updateEntries([...entries, ['', '']])}
          >
            <Plus className="h-3 w-3" />
            添加映射
          </Button>
        </div>
      </div>
      {entries.length === 0 ? (
        <p className="text-xs text-muted-foreground">暂无映射</p>
      ) : (
        <div className="space-y-1.5">
          {entries.map(([k, v], idx) => {
            const useKeySelect = hasDropdowns && (keyOptions?.length ?? 0) > 0;
            const useValSelect = hasDropdowns && (valueOptions?.length ?? 0) > 0;
            return (
              <div key={idx} className="flex items-center gap-1.5">
                {useKeySelect ? (
                  <SimpleSelect
                    aria-label={`${title}-键-${idx + 1}`}
                    value={k}
                    placeholder={keyPlaceholder}
                    className="h-7 flex-1 text-xs"
                    onValueChange={(nextK) => {
                      const next = [...entries];
                      next[idx] = [nextK, v];
                      updateEntries(next);
                    }}
                    options={[
                      ...(k && !keyOptions!.some((o) => o.value === k)
                        ? [{ label: k, value: k }]
                        : []),
                      ...keyOptions!,
                    ]}
                  />
                ) : (
                  <Input
                    value={k}
                    placeholder={keyPlaceholder}
                    className="h-7 flex-1 text-xs"
                    onChange={(e) => {
                      const next = [...entries];
                      next[idx] = [e.target.value, v];
                      updateEntries(next);
                    }}
                  />
                )}
                {useValSelect ? (
                  <SimpleSelect
                    aria-label={`${title}-值-${idx + 1}`}
                    value={v}
                    placeholder={valuePlaceholder}
                    className="h-7 flex-1 text-xs"
                    onValueChange={(nextV) => {
                      const next = [...entries];
                      next[idx] = [k, nextV];
                      updateEntries(next);
                    }}
                    options={[
                      ...(v && !valueOptions!.some((o) => o.value === v)
                        ? [{ label: v, value: v }]
                        : []),
                      ...valueOptions!,
                    ]}
                  />
                ) : (
                  <Input
                    value={v}
                    placeholder={valuePlaceholder}
                    className="h-7 flex-1 text-xs"
                    onChange={(e) => {
                      const next = [...entries];
                      next[idx] = [k, e.target.value];
                      updateEntries(next);
                    }}
                  />
                )}
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  className="h-7 w-7 shrink-0 text-destructive"
                  aria-label="删除映射"
                  onClick={() => {
                    const next = entries.filter((_, i) => i !== idx);
                    updateEntries(next);
                  }}
                >
                  <Trash2 className="h-3 w-3" />
                </Button>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

function ParamsBindingEditor({
  title,
  keyPlaceholder,
  targetFieldOptions,
  contextBindOptions,
  value,
  onChange,
}: {
  title: string;
  keyPlaceholder: string;
  targetFieldOptions?: ReadonlyArray<{ label: string; value: string }>;
  contextBindOptions: ReadonlyArray<{ label: string; value: string }>;
  value?: Record<string, string>;
  onChange: (next: Record<string, string> | undefined) => void;
}) {
  const [manualKey, setManualKey] = useState(false);
  const entries = Object.entries(value ?? {});

  const updateEntries = (nextPairs: Array<[string, string]>) => {
    if (nextPairs.length === 0) {
      onChange(undefined);
      return;
    }
    const nextObj: Record<string, string> = {};
    for (const [k, v] of nextPairs) {
      nextObj[k] = v;
    }
    onChange(nextObj);
  };

  return (
    <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-2.5">
      <div className="flex items-center justify-between gap-2">
        <span className="text-xs font-medium text-foreground">{title}</span>
        <div className="flex items-center gap-2">
          {(targetFieldOptions?.length ?? 0) > 0 ? (
            <button
              type="button"
              className="cursor-pointer text-[11px] text-primary hover:underline"
              onClick={() => setManualKey((v) => !v)}
            >
              {manualKey ? '目标字段下拉' : '手输参数名'}
            </button>
          ) : null}
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-6 px-2 text-xs"
            onClick={() => updateEntries([...entries, ['', '']])}
          >
            <Plus className="h-3 w-3" />
            添加过滤条件
          </Button>
        </div>
      </div>
      {entries.length === 0 ? (
        <p className="text-xs text-muted-foreground">
          暂无过滤参数（可绑定如 warehouse_id → &#123;&#123;warehouse_id&#125;&#125; 或 partner_type → const:supplier）
        </p>
      ) : (
        <div className="space-y-2">
          {entries.map(([k, v], idx) => (
            <div key={idx} className="space-y-1 rounded border border-border/60 bg-background/60 p-1.5">
              <div className="flex items-center gap-1.5">
                {!manualKey && (targetFieldOptions?.length ?? 0) > 0 ? (
                  <SimpleSelect
                    aria-label={`${title}-目标字段-${idx + 1}`}
                    value={k}
                    placeholder={keyPlaceholder}
                    className="h-7 flex-1 text-xs"
                    onValueChange={(nextK) => {
                      const next = [...entries];
                      next[idx] = [nextK, v];
                      updateEntries(next);
                    }}
                    options={[
                      ...(k && !targetFieldOptions!.some((o) => o.value === k)
                        ? [{ label: k, value: k }]
                        : []),
                      ...targetFieldOptions!,
                    ]}
                  />
                ) : (
                  <Input
                    value={k}
                    placeholder={keyPlaceholder}
                    className="h-7 flex-1 text-xs"
                    onChange={(e) => {
                      const next = [...entries];
                      next[idx] = [e.target.value, v];
                      updateEntries(next);
                    }}
                  />
                )}
                {contextBindOptions.length > 0 ? (
                  <SimpleSelect
                    aria-label={`${title}-来源字段-${idx + 1}`}
                    value=""
                    placeholder="选本页字段..."
                    className="h-7 w-36 shrink-0 text-xs"
                    onValueChange={(tpl) => {
                      if (!tpl) return;
                      const next = [...entries];
                      next[idx] = [k, tpl];
                      updateEntries(next);
                    }}
                    options={[...contextBindOptions]}
                  />
                ) : null}
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  className="h-7 w-7 shrink-0 text-destructive"
                  aria-label="删除过滤条件"
                  onClick={() => {
                    const next = entries.filter((_, i) => i !== idx);
                    updateEntries(next);
                  }}
                >
                  <Trash2 className="h-3 w-3" />
                </Button>
              </div>
              <Input
                aria-label={`${title}-表达式-${idx + 1}`}
                value={v}
                placeholder="输入 {{字段编码}} 或 const:固定值"
                className="h-7 font-mono text-xs"
                onChange={(e) => {
                  const next = [...entries];
                  next[idx] = [k, e.target.value];
                  updateEntries(next);
                }}
              />
            </div>
          ))}
        </div>
      )}
    </div>
  );
}

function DisplayAndPickerSettings({
  idPrefix,
  displayColumns,
  pickerMode,
  requireParams,
  availableColumns,
  onChange,
}: {
  idPrefix: string;
  displayColumns?: string[];
  pickerMode?: DataSourcePickerMode;
  requireParams?: boolean;
  availableColumns?: readonly TargetPageFieldMeta[];
  onChange: (patch: {
    displayColumns?: string[];
    pickerMode?: DataSourcePickerMode;
    requireParams?: boolean;
  }) => void;
}) {
  const currentCols = displayColumns ?? [];
  const selectableCols = (availableColumns ?? []).filter((c) => c.code !== 'id');

  const toggleColumn = (colCode: string) => {
    const exists = currentCols.includes(colCode);
    const next = exists
      ? currentCols.filter((c) => c !== colCode)
      : [...currentCols, colCode];
    onChange({ displayColumns: next.length > 0 ? next : undefined });
  };

  return (
    <div className="space-y-2.5 rounded-lg border border-border bg-muted/20 p-2.5">
      <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
        <div className="space-y-1">
          <Label htmlFor={`${idPrefix}-picker-mode`} className="text-xs">
            选择交互方式 (pickerMode)
          </Label>
          <SimpleSelect
            id={`${idPrefix}-picker-mode`}
            aria-label="选择交互方式"
            value={pickerMode ?? 'dropdown'}
            onValueChange={(val) =>
              onChange({ pickerMode: val as DataSourcePickerMode })
            }
            options={[
              { label: '下拉搜索 (dropdown)', value: 'dropdown' },
              { label: '表格弹窗 (modal)', value: 'modal' },
              { label: '下拉 + 弹窗 (both)', value: 'both' },
            ]}
          />
        </div>
        <div className="flex items-center justify-between rounded border border-border/70 bg-background/60 px-2.5 py-1.5">
          <div className="space-y-0.5 pr-2">
            <span className="block text-xs font-medium">前置参数锁定</span>
            <span className="block text-[10px] text-muted-foreground">
              前置条件未填时禁选
            </span>
          </div>
          <Switch
            aria-label="前置参数未填时锁定"
            checked={Boolean(requireParams)}
            onCheckedChange={(checked) => onChange({ requireParams: checked })}
          />
        </div>
      </div>

      <div className="space-y-1.5">
        <Label htmlFor={`${idPrefix}-display-cols`} className="text-xs">
          弹窗/下拉附加展示列 (displayColumns)
        </Label>
        {selectableCols.length > 0 ? (
          <div className="flex flex-wrap gap-1">
            {selectableCols.map((col) => {
              const active = currentCols.includes(col.code);
              return (
                <button
                  key={col.code}
                  type="button"
                  onClick={() => toggleColumn(col.code)}
                  className={cn(
                    'cursor-pointer rounded border px-1.5 py-0.5 text-[11px] transition-colors',
                    active
                      ? 'border-primary bg-primary text-primary-foreground'
                      : 'border-border bg-background text-foreground hover:bg-muted',
                  )}
                >
                  {col.label}
                </button>
              );
            })}
          </div>
        ) : null}
        <Input
          id={`${idPrefix}-display-cols`}
          aria-label="附加展示列"
          value={currentCols.join(', ')}
          placeholder="逗号分隔列名，如 code, spec, unit"
          className="h-7 font-mono text-xs"
          onChange={(e) => {
            const parsed = e.target.value
              .split(/[,，]/)
              .map((s) => s.trim())
              .filter(Boolean);
            onChange({ displayColumns: parsed.length > 0 ? parsed : undefined });
          }}
        />
      </div>
    </div>
  );
}

function JsonLogicInput({
  id,
  label,
  value,
  scope,
  pageConfig,
  extraRefOptions,
  extraParamOptions,
  onChange,
}: {
  id: string;
  label: string;
  value?: JsonLogic;
  scope: RuleScope;
  pageConfig?: PageConfig;
  extraRefOptions?: readonly FieldRefOption[];
  extraParamOptions?: readonly FieldRefOption[];
  onChange: (next: JsonLogic | undefined) => void;
}) {
  const [text, setText] = useState(() =>
    value !== undefined ? JSON.stringify(value, null, 2) : '',
  );
  const [parseError, setParseError] = useState<string | null>(null);
  const [showVisual, setShowVisual] = useState(false);

  const handleBlur = () => {
    const trimmed = text.trim();
    if (!trimmed) {
      setParseError(null);
      onChange(undefined);
      return;
    }
    try {
      const parsed = JSON.parse(trimmed) as JsonLogic;
      setParseError(null);
      onChange(parsed);
    } catch {
      setParseError('JSON 格式无效，请检查语法');
    }
  };

  return (
    <div className="space-y-1.5">
      <div className="flex items-center justify-between gap-2">
        <Label htmlFor={id} className="text-xs">
          {label}
        </Label>
        {pageConfig ? (
          <button
            type="button"
            className="cursor-pointer text-[11px] text-primary hover:underline"
            onClick={() => setShowVisual((v) => !v)}
          >
            {showVisual ? '收起可视化' : '可视化编辑'}
          </button>
        ) : null}
      </div>
      {showVisual && pageConfig ? (
        <JsonLogicEditor
          idPrefix={`${id}-visual`}
          mode="condition"
          allowClear
          value={value}
          scope={scope}
          headerFields={pageConfig.header.fields}
          details={pageConfig.details}
          statusFields={pageConfig.statusFields}
          extraRefOptions={extraRefOptions}
          extraParamOptions={extraParamOptions}
          onChange={(nextLogic) => {
            setParseError(null);
            setText(
              nextLogic !== undefined ? JSON.stringify(nextLogic, null, 2) : '',
            );
            onChange(nextLogic);
          }}
        />
      ) : (
        <Textarea
          id={id}
          rows={3}
          value={text}
          placeholder='例如：{"==": [{"var": "doc_status"}, 1]}'
          className="font-mono text-xs"
          onChange={(e) => setText(e.target.value)}
          onBlur={handleBlur}
        />
      )}
      {parseError ? (
        <p className="text-xs text-destructive">{parseError}</p>
      ) : null}
    </div>
  );
}

/** 字段属性编辑器（分为数据 / 表单 / 列表三组） */
export function FieldEditor({
  field,
  scope,
  groups = [],
  pageConfig,
  currentDetailCode,
  isSystemStorage = false,
  systemField = null,
  onChange,
}: FieldEditorProps) {
  const [dsSearch, setDsSearch] = useState('');
  const [manualSqlInput, setManualSqlInput] = useState(false);
  const [manualDictInput, setManualDictInput] = useState(false);
  const [manualPageInput, setManualPageInput] = useState(false);

  const isSystemField = Boolean(isSystemStorage && systemField);
  const isExtensionField = Boolean(isSystemStorage && !systemField);
  const isRequiredLocked = Boolean(isSystemField && systemField?.required);
  const physicalColumnName = useMemo(
    () => (isExtensionField ? toPhysicalColumnName(field.code, true) : field.code),
    [isExtensionField, field.code],
  );

  const datasourcesQuery = useQuery({
    queryKey: ['lowcode-datasources', 'all'],
    queryFn: () => lowcodeDatasourcesApi.all(),
    enabled: field.source?.type === 'sql',
    staleTime: 60 * 1000,
  });

  const dictTypesQuery = useDictTypesForConfig(field.source?.type === 'dict');
  const dictTypes = useMemo(() => dictTypesQuery.data ?? [], [dictTypesQuery.data]);

  const publishedPagesQuery = usePublishedPagesForConfig(
    field.source?.type === 'page' || Boolean(pageConfig),
  );
  const publishedPages = useMemo(
    () => publishedPagesQuery.data ?? [],
    [publishedPagesQuery.data],
  );

  const ruleScope = useMemo<RuleScope>(
    () =>
      scope === 'detail' && currentDetailCode
        ? { detail: currentDetailCode }
        : 'header',
    [scope, currentDetailCode],
  );

  const { refOptions, paramOptions } = useRuleRefAndParamOptions({
    headerFields: pageConfig?.header?.fields ?? [],
    details: pageConfig?.details ?? [],
    scope: ruleScope,
    enabled: Boolean(pageConfig),
  });

  const currentPageFieldOptions = useMemo(() => {
    const out: Array<{ label: string; value: string }> = [];
    const seen = new Set<string>();
    const detailFields =
      scope === 'detail' && currentDetailCode
        ? (pageConfig?.details.find((d) => d.code === currentDetailCode)
            ?.fields ?? [])
        : [];
    const headerFields = pageConfig?.header?.fields ?? [];
    for (const f of [...detailFields, ...headerFields]) {
      if (!f.code || seen.has(f.code) || f.code === field.code) continue;
      seen.add(f.code);
      out.push({
        label: f.label ? `${f.label} (${f.code})` : f.code,
        value: f.code,
      });
    }
    return out;
  }, [pageConfig, scope, currentDetailCode, field.code]);

  const contextBindOptions = useMemo(() => {
    const out: Array<{ label: string; value: string }> = [];
    const detailFields =
      scope === 'detail' && currentDetailCode
        ? (pageConfig?.details.find((d) => d.code === currentDetailCode)
            ?.fields ?? [])
        : [];
    for (const f of detailFields) {
      if (!f.code || f.code === field.code) continue;
      out.push({
        label: `明细 · ${f.label || f.code}`,
        value: `{{${f.code}}}`,
      });
    }
    for (const f of pageConfig?.header?.fields ?? []) {
      if (!f.code || f.code === field.code) continue;
      out.push({
        label: `单头 · ${f.label || f.code}`,
        value: `{{${f.code}}}`,
      });
    }
    return out;
  }, [pageConfig, scope, currentDetailCode, field.code]);

  const currentTargetPageCode =
    field.source?.type === 'page' ? field.source.pageCode : '';
  const matchedTargetPage = useMemo(
    () => publishedPages.find((p) => p.code === currentTargetPageCode),
    [publishedPages, currentTargetPageCode],
  );
  const targetPageFields = useMemo(
    () => extractTargetPageFields(matchedTargetPage),
    [matchedTargetPage],
  );
  const targetPageFieldOptions = useMemo(
    () => targetPageFields.map((tf) => ({ label: tf.label, value: tf.code })),
    [targetPageFields],
  );

  const sqlDatasources = useMemo(
    () => datasourcesQuery.data ?? [],
    [datasourcesQuery.data],
  );

  const filteredSqlDatasources = useMemo(() => {
    const kw = dsSearch.trim().toLowerCase();
    if (!kw) return sqlDatasources;
    return sqlDatasources.filter(
      (ds) =>
        ds.code.toLowerCase().includes(kw) ||
        ds.name.toLowerCase().includes(kw),
    );
  }, [sqlDatasources, dsSearch]);

  const currentSqlCode =
    field.source?.type === 'sql' ? field.source.datasourceCode : '';

  const selectedSqlDatasource = useMemo(() => {
    if (!currentSqlCode) {
      return null;
    }
    return sqlDatasources.find((ds) => ds.code === currentSqlCode) ?? null;
  }, [currentSqlCode, sqlDatasources]);

  const compatible = isControlCompatible(field.dataType, field.control);
  const needsSource = SELECTION_CONTROLS.has(field.control);

  const handleLabelChange = (nextLabel: string) => {
    const prevSuggested = suggestFieldCode(field.label);
    const shouldAutoUpdateCode =
      !isSystemField &&
      (!field.code || field.code === prevSuggested || field.code === 'field');
    const nextCode = shouldAutoUpdateCode
      ? suggestFieldCode(nextLabel)
      : field.code;

    onChange({
      ...field,
      label: nextLabel,
      code: nextCode,
    });
  };

  const handleControlChange = (nextControl: FieldControlType) => {
    const controlMeta = FIELD_CONTROL_OPTIONS.find((o) => o.value === nextControl);
    const nextDataType =
      isSystemField || isControlCompatible(field.dataType, nextControl)
        ? field.dataType
        : (controlMeta?.defaultDataType ?? field.dataType);

    let nextSource = nextControl === 'attachment' ? undefined : field.source;
    if (SELECTION_CONTROLS.has(nextControl) && !nextSource) {
      nextSource = createDefaultSource('options');
    }

    const nextField: Field = {
      ...field,
      control: nextControl,
      dataType: nextDataType,
      ...(nextDataType === 'string' && !field.length ? { length: 100 } : {}),
      ...(nextDataType === 'decimal' && field.precision === undefined
        ? { precision: 18, scale: 2 }
        : {}),
      source: nextSource,
    };
    if (!nextSource) {
      delete nextField.source;
    }

    onChange(nextField);
  };

  const updateSource = (nextSource: DataSourceRef | undefined) => {
    onChange({
      ...field,
      source: nextSource,
    });
  };

  return (
    <Tabs defaultValue="data" className="w-full">
      {isSystemStorage ? (
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-3 py-2 text-xs">
          <div className="flex items-center gap-2">
            {isSystemField ? (
              <>
                <Badge variant="info">
                  <Lock className="mr-1 inline h-3 w-3" />
                  系统字段
                </Badge>
                <span className="text-muted-foreground">
                  系统内置字段已锁定，不可删除（编码、类型、长度、精度与系统必填约束受保护）
                </span>
              </>
            ) : (
              <>
                <Badge variant="purple">扩展列 (ext_)</Badge>
                <span className="text-muted-foreground">
                  扩展字段将自动映射为 <code className="font-mono">ext_</code> 物理列
                </span>
              </>
            )}
          </div>
          {isExtensionField ? (
            <div className="flex items-center gap-1.5">
              <span className="text-[11px] text-muted-foreground">物理列名：</span>
              <Input
                aria-label="物理列名"
                readOnly
                disabled
                value={physicalColumnName}
                className="h-6 w-36 font-mono text-[11px]"
              />
            </div>
          ) : null}
        </div>
      ) : null}

      <TabsList className="grid w-full grid-cols-3">
        <TabsTrigger value="data">数据</TabsTrigger>
        <TabsTrigger value="form">表单</TabsTrigger>
        <TabsTrigger value="list">列表</TabsTrigger>
      </TabsList>

      {/* 数据属性 */}
      <TabsContent value="data" className="space-y-3 pt-1">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="field-prop-label" className="text-xs">
              字段名称 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="field-prop-label"
              aria-label="字段名称"
              value={field.label}
              placeholder="例如：采购单号"
              onChange={(e) => handleLabelChange(e.target.value)}
            />
          </div>

          <div className="space-y-1.5">
            <div className="flex items-center justify-between">
              <Label htmlFor="field-prop-code" className="text-xs">
                字段编码 <span className="text-destructive">*</span>
              </Label>
              {!isSystemField ? (
                <button
                  type="button"
                  onClick={() =>
                    onChange({
                      ...field,
                      code: suggestFieldCode(field.label),
                    })
                  }
                  className="inline-flex cursor-pointer items-center gap-1 text-[11px] text-primary hover:underline"
                >
                  <Sparkles className="h-3 w-3" />
                  生成编码
                </button>
              ) : null}
            </div>
            <Input
              id="field-prop-code"
              aria-label="字段编码"
              value={field.code}
              readOnly={isSystemField}
              disabled={isSystemField}
              placeholder="小写字母+数字+下划线"
              onChange={(e) => onChange({ ...field, code: e.target.value })}
            />
          </div>
        </div>

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="field-prop-control" className="text-xs">
              控件类型
            </Label>
            <SimpleSelect
              id="field-prop-control"
              aria-label="控件类型"
              value={field.control}
              onValueChange={(val) =>
                handleControlChange(val as FieldControlType)
              }
              options={FIELD_CONTROL_OPTIONS.map((opt) => ({
                label: opt.label,
                value: opt.value,
                disabled:
                  isSystemField &&
                  !CONTROL_DATATYPE_COMPATIBILITY[field.dataType]?.has(opt.value),
              }))}
            />
          </div>

          <div className="space-y-1.5">
            <div className="flex items-center justify-between">
              <Label htmlFor="field-prop-datatype" className="text-xs">
                数据类型
              </Label>
              {!compatible ? (
                <Badge variant="warning" className="px-1.5 py-0 text-[10px]">
                  类型与控件不匹配
                </Badge>
              ) : null}
            </div>
            <SimpleSelect
              id="field-prop-datatype"
              aria-label="数据类型"
              disabled={isSystemField}
              value={field.dataType}
              onValueChange={(val) =>
                onChange({ ...field, dataType: val as FieldDataType })
              }
              options={FIELD_DATATYPE_OPTIONS.map((opt) => ({
                label: opt.label,
                value: opt.value,
              }))}
            />
          </div>
        </div>

        {field.dataType === 'string' ? (
          <div className="space-y-1.5">
            <Label htmlFor="field-prop-length" className="text-xs">
              最大长度 (1-4000)
            </Label>
            <Input
              id="field-prop-length"
              aria-label="最大长度"
              type="number"
              min={1}
              max={4000}
              disabled={isSystemField}
              value={field.length ?? ''}
              onChange={(e) =>
                onChange({
                  ...field,
                  length: e.target.value ? Number(e.target.value) : undefined,
                })
              }
            />
          </div>
        ) : null}

        {field.dataType === 'decimal' ? (
          <div className="grid grid-cols-2 gap-3">
            <div className="space-y-1.5">
              <Label htmlFor="field-prop-precision" className="text-xs">
                总精度 (1-38)
              </Label>
              <Input
                id="field-prop-precision"
                aria-label="总精度"
                type="number"
                min={1}
                max={38}
                disabled={isSystemField}
                value={field.precision ?? 18}
                onChange={(e) =>
                  onChange({
                    ...field,
                    precision: e.target.value ? Number(e.target.value) : undefined,
                  })
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="field-prop-scale" className="text-xs">
                小数位数
              </Label>
              <Input
                id="field-prop-scale"
                aria-label="小数位数"
                type="number"
                min={0}
                max={38}
                disabled={isSystemField}
                value={field.scale ?? 2}
                onChange={(e) =>
                  onChange({
                    ...field,
                    scale: e.target.value !== '' ? Number(e.target.value) : undefined,
                  })
                }
              />
            </div>
          </div>
        ) : null}

        <div className="flex flex-wrap items-center gap-6 rounded-lg border border-border bg-muted/20 px-3 py-2">
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              aria-label="必填"
              disabled={isRequiredLocked}
              checked={Boolean(field.required)}
              onCheckedChange={(checked) =>
                onChange({ ...field, required: checked })
              }
            />
            <span>
              必填
              {isRequiredLocked ? (
                <span className="ml-1 text-[11px] text-muted-foreground">（系统必选）</span>
              ) : null}
            </span>
          </label>
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              aria-label="租户内唯一"
              checked={Boolean(field.unique)}
              onCheckedChange={(checked) =>
                onChange({ ...field, unique: checked })
              }
            />
            <span>租户内唯一</span>
          </label>
        </div>

        <div className="space-y-1.5">
          <div className="flex items-center justify-between gap-2">
            <Label htmlFor="field-prop-slot" className="text-xs">
              数量槽标识 (slot)
            </Label>
            {field.slot ? (
              <button
                type="button"
                className="cursor-pointer text-[11px] text-muted-foreground hover:text-foreground"
                onClick={() => onChange({ ...field, slot: undefined })}
              >
                清除
              </button>
            ) : null}
          </div>
          <Input
            id="field-prop-slot"
            aria-label="数量槽"
            value={field.slot ?? ''}
            placeholder="选填，如：plan / done / ok / ng / scrap / returned"
            className="font-mono text-xs"
            onChange={(e) =>
              onChange({
                ...field,
                slot: e.target.value.trim() || undefined,
              })
            }
          />
          <div className="flex flex-wrap gap-1">
            {FIELD_SLOT_OPTIONS.map((opt) => (
              <Button
                key={opt.value}
                type="button"
                size="sm"
                variant={field.slot === opt.value ? 'default' : 'outline'}
                className="h-6 px-2 font-mono text-[10px]"
                onClick={() =>
                  onChange({
                    ...field,
                    slot: field.slot === opt.value ? undefined : opt.value,
                  })
                }
              >
                {opt.value}
              </Button>
            ))}
          </div>
        </div>

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="field-prop-default-type" className="text-xs">
              默认值策略
            </Label>
            <SimpleSelect
              id="field-prop-default-type"
              aria-label="默认值策略"
              value={field.default?.type ?? 'none'}
              onValueChange={(val) => {
                if (val === 'none') {
                  onChange({ ...field, default: undefined });
                  return;
                }
                onChange({
                  ...field,
                  default: {
                    type: val as FieldDefaultType,
                    value: field.default?.value,
                  },
                });
              }}
              options={FIELD_DEFAULT_TYPE_OPTIONS.map((o) => ({
                label: o.label,
                value: o.value,
              }))}
            />
          </div>

          {field.default?.type === 'const' || field.default?.type === 'serial' ? (
            <div className="space-y-1.5">
              <Label htmlFor="field-prop-default-value" className="text-xs">
                {field.default.type === 'serial' ? '流水号模板' : '常量默认值'}
              </Label>
              <Input
                id="field-prop-default-value"
                value={
                  field.default.value !== undefined && field.default.value !== null
                    ? String(field.default.value)
                    : ''
                }
                placeholder={
                  field.default.type === 'serial'
                    ? '例如：PO{yyMMdd}{seq:4}'
                    : '请输入默认值'
                }
                onChange={(e) =>
                  onChange({
                    ...field,
                    default: {
                      type: field.default!.type,
                      value: e.target.value,
                    },
                  })
                }
              />
            </div>
          ) : null}
        </div>

        <div className="space-y-1.5">
          <Label htmlFor="field-prop-help" className="text-xs">
            填写说明 (help)
          </Label>
          <Input
            id="field-prop-help"
            value={field.help ?? ''}
            placeholder="展示在表单控件下方的提示文字"
            onChange={(e) =>
              onChange({ ...field, help: e.target.value || undefined })
            }
          />
        </div>

        {field.control === 'attachment' ? (
          <div className="rounded-lg border border-border bg-muted/20 px-3 py-2 text-xs text-muted-foreground">
            附件控件支持单/多文件上传、文件名与大小展示及带鉴权下载，物理字段类型兼容字符串 (string) 或长文本 (text)。
          </div>
        ) : (
        /* 数据源配置（选择类控件必填，其余可选） */
        <div className="space-y-2.5 rounded-lg border border-border p-3">
          <div className="flex items-center justify-between">
            <Label htmlFor="field-prop-source-type" className="text-xs font-semibold">
              数据源配置
              {needsSource ? <span className="ml-1 text-destructive">*</span> : null}
            </Label>
            {field.source ? (
              <Badge variant="outline" className="text-[10px]">
                {field.source.type}
              </Badge>
            ) : null}
          </div>

          <SimpleSelect
            id="field-prop-source-type"
            aria-label="数据源类型"
            value={field.source?.type ?? 'none'}
            onValueChange={(val) => {
              if (val === 'none') {
                updateSource(undefined);
                return;
              }
              updateSource(createDefaultSource(val as SourceType));
            }}
            options={[
              ...(needsSource ? [] : [{ label: '不配置数据源', value: 'none' }]),
              { label: '数据字典 (dict)', value: 'dict' },
              { label: '静态选项 (options)', value: 'options' },
              { label: '低代码页面 (page)', value: 'page' },
              { label: '系统实体 (entity)', value: 'entity' },
              { label: 'SQL 数据源 (sql)', value: 'sql' },
            ]}
          />

          {field.source?.type === 'dict' ? (
            <div className="space-y-1.5">
              <div className="flex items-center justify-between">
                <Label htmlFor="field-source-dict" className="text-xs">
                  字典编码 (dictCode)
                </Label>
                {dictTypes.length > 0 ? (
                  <button
                    type="button"
                    className="cursor-pointer text-[11px] text-primary hover:underline"
                    onClick={() => setManualDictInput((v) => !v)}
                  >
                    {manualDictInput ? '切换下拉选择' : '手动输入编码'}
                  </button>
                ) : null}
              </div>
              {dictTypes.length > 0 && !manualDictInput ? (
                <SimpleSelect
                  id="field-source-dict"
                  aria-label="字典编码"
                  value={field.source.dictCode}
                  placeholder="请选择数据字典"
                  onValueChange={(val) =>
                    updateSource({ type: 'dict', dictCode: val })
                  }
                  options={[
                    ...(field.source.dictCode &&
                    !dictTypes.some((d) => d.code === (field.source as { dictCode: string }).dictCode)
                      ? [
                          {
                            label: field.source.dictCode,
                            value: field.source.dictCode,
                          },
                        ]
                      : []),
                    ...dictTypes.map((d) => ({
                      label: `${d.name} (${d.code})`,
                      value: d.code,
                    })),
                  ]}
                />
              ) : (
                <Input
                  id="field-source-dict"
                  aria-label="字典编码"
                  value={field.source.dictCode}
                  placeholder="例如：po_status"
                  onChange={(e) =>
                    updateSource({ type: 'dict', dictCode: e.target.value })
                  }
                />
              )}
            </div>
          ) : null}

          {field.source?.type === 'options' ? (
            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <span className="text-xs text-muted-foreground">静态选项列表</span>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-6 px-2 text-xs"
                  onClick={() => {
                    const current = field.source?.type === 'options' ? field.source.options : [];
                    updateSource({
                      type: 'options',
                      options: [
                        ...current,
                        {
                          value: `opt_${current.length + 1}`,
                          label: `选项${current.length + 1}`,
                        },
                      ],
                    });
                  }}
                >
                  <Plus className="h-3 w-3" />
                  添加选项
                </Button>
              </div>
              {field.source.options.map((opt, idx) => (
                <div key={idx} className="flex items-center gap-1.5">
                  <Input
                    value={opt.value}
                    placeholder="值 (value)"
                    className="h-7 text-xs"
                    onChange={(e) => {
                      const opts =
                        field.source?.type === 'options'
                          ? [...field.source.options]
                          : [];
                      opts[idx] = { ...opts[idx], value: e.target.value };
                      updateSource({ type: 'options', options: opts });
                    }}
                  />
                  <Input
                    value={opt.label}
                    placeholder="标签 (label)"
                    className="h-7 text-xs"
                    onChange={(e) => {
                      const opts =
                        field.source?.type === 'options'
                          ? [...field.source.options]
                          : [];
                      opts[idx] = { ...opts[idx], label: e.target.value };
                      updateSource({ type: 'options', options: opts });
                    }}
                  />
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-sm"
                    className="h-7 w-7 shrink-0 text-destructive"
                    aria-label="删除选项"
                    onClick={() => {
                      const opts =
                        field.source?.type === 'options'
                          ? field.source.options.filter((_, i) => i !== idx)
                          : [];
                      updateSource({ type: 'options', options: opts });
                    }}
                  >
                    <Trash2 className="h-3 w-3" />
                  </Button>
                </div>
              ))}
            </div>
          ) : null}

          {field.source?.type === 'page' ? (
            <div className="space-y-2">
              <div className="space-y-1">
                <div className="flex items-center justify-between">
                  <Label htmlFor="field-source-page-code" className="text-xs">
                    目标页面编码 (pageCode)
                  </Label>
                  {publishedPages.length > 0 ? (
                    <button
                      type="button"
                      className="cursor-pointer text-[11px] text-primary hover:underline"
                      onClick={() => setManualPageInput((v) => !v)}
                    >
                      {manualPageInput ? '切换下拉选择' : '手动输入编码'}
                    </button>
                  ) : null}
                </div>
                {publishedPages.length > 0 && !manualPageInput ? (
                  <SimpleSelect
                    id="field-source-page-code"
                    aria-label="目标页面编码"
                    value={field.source.pageCode}
                    placeholder="请选择已发布的低代码页面"
                    onValueChange={(val) => {
                      if (field.source?.type !== 'page') return;
                      updateSource({
                        ...field.source,
                        pageCode: val,
                        valueField: field.source.valueField || 'id',
                        labelField: field.source.labelField || 'name',
                      });
                    }}
                    options={[
                      ...(field.source.pageCode &&
                      !publishedPages.some((p) => p.code === (field.source as { pageCode: string }).pageCode)
                        ? [
                            {
                              label: field.source.pageCode,
                              value: field.source.pageCode,
                            },
                          ]
                        : []),
                      ...publishedPages.map((p) => ({
                        label: `${p.name} (${p.code})`,
                        value: p.code,
                      })),
                    ]}
                  />
                ) : (
                  <Input
                    id="field-source-page-code"
                    value={field.source.pageCode}
                    placeholder="例如：md_material"
                    onChange={(e) => {
                      if (field.source?.type !== 'page') return;
                      updateSource({ ...field.source, pageCode: e.target.value });
                    }}
                  />
                )}
              </div>

              <div className="grid grid-cols-2 gap-2">
                <div className="space-y-1">
                  <Label htmlFor="field-source-page-val" className="text-xs">
                    值字段 (valueField)
                  </Label>
                  {targetPageFieldOptions.length > 0 && !manualPageInput ? (
                    <SimpleSelect
                      id="field-source-page-val"
                      aria-label="值字段"
                      value={field.source.valueField}
                      onValueChange={(val) => {
                        if (field.source?.type !== 'page') return;
                        updateSource({ ...field.source, valueField: val });
                      }}
                      options={[
                        ...(field.source.valueField &&
                        !targetPageFieldOptions.some(
                          (o) => o.value === (field.source as { valueField: string }).valueField,
                        )
                          ? [
                              {
                                label: field.source.valueField,
                                value: field.source.valueField,
                              },
                            ]
                          : []),
                        ...targetPageFieldOptions,
                      ]}
                    />
                  ) : (
                    <Input
                      id="field-source-page-val"
                      value={field.source.valueField}
                      onChange={(e) => {
                        if (field.source?.type !== 'page') return;
                        updateSource({ ...field.source, valueField: e.target.value });
                      }}
                    />
                  )}
                </div>
                <div className="space-y-1">
                  <Label htmlFor="field-source-page-lbl" className="text-xs">
                    显示字段 (labelField)
                  </Label>
                  {targetPageFieldOptions.length > 0 && !manualPageInput ? (
                    <SimpleSelect
                      id="field-source-page-lbl"
                      aria-label="显示字段"
                      value={field.source.labelField}
                      onValueChange={(val) => {
                        if (field.source?.type !== 'page') return;
                        updateSource({ ...field.source, labelField: val });
                      }}
                      options={[
                        ...(field.source.labelField &&
                        !targetPageFieldOptions.some(
                          (o) => o.value === (field.source as { labelField: string }).labelField,
                        )
                          ? [
                              {
                                label: field.source.labelField,
                                value: field.source.labelField,
                              },
                            ]
                          : []),
                        ...targetPageFieldOptions,
                      ]}
                    />
                  ) : (
                    <Input
                      id="field-source-page-lbl"
                      value={field.source.labelField}
                      onChange={(e) => {
                        if (field.source?.type !== 'page') return;
                        updateSource({ ...field.source, labelField: e.target.value });
                      }}
                    />
                  )}
                </div>
              </div>

              <DisplayAndPickerSettings
                idPrefix="field-source-page"
                displayColumns={field.source.displayColumns}
                pickerMode={field.source.pickerMode}
                requireParams={field.source.requireParams}
                availableColumns={targetPageFields}
                onChange={(patch) => {
                  if (field.source?.type !== 'page') return;
                  updateSource({ ...field.source, ...patch });
                }}
              />

              <ParamsBindingEditor
                title="级联过滤条件 (params)"
                keyPlaceholder="目标页过滤字段"
                targetFieldOptions={targetPageFieldOptions}
                contextBindOptions={contextBindOptions}
                value={field.source.params}
                onChange={(params) => {
                  if (field.source?.type !== 'page') return;
                  updateSource({ ...field.source, params });
                }}
              />

              <KeyValueMapEditor
                title="自动带出映射 (fill)"
                keyPlaceholder="本表字段编码"
                valuePlaceholder="来源字段编码"
                keyOptions={currentPageFieldOptions}
                valueOptions={targetPageFieldOptions}
                value={field.source.fill}
                onChange={(fill: FillMap | undefined) => {
                  if (field.source?.type !== 'page') return;
                  updateSource({ ...field.source, fill });
                }}
              />
            </div>
          ) : null}

          {field.source?.type === 'entity' ? (
            <div className="space-y-2">
              <div className="space-y-1">
                <Label htmlFor="field-source-entity" className="text-xs">
                  系统实体 (entity)
                </Label>
                <SimpleSelect
                  id="field-source-entity"
                  aria-label="系统实体"
                  value={field.source.entity}
                  onValueChange={(val) => {
                    if (field.source?.type !== 'entity') return;
                    updateSource({
                      ...field.source,
                      entity: val as 'user' | 'org' | 'post',
                    });
                  }}
                  options={[
                    { label: '用户 (user)', value: 'user' },
                    { label: '机构 (org)', value: 'org' },
                    { label: '岗位 (post)', value: 'post' },
                  ]}
                />
              </div>
              <KeyValueMapEditor
                title="自动带出映射 (fill)"
                keyPlaceholder="本表字段编码"
                valuePlaceholder="实体字段编码"
                value={field.source.fill}
                onChange={(fill) => {
                  if (field.source?.type !== 'entity') return;
                  updateSource({ ...field.source, fill });
                }}
              />
            </div>
          ) : null}

          {field.source?.type === 'sql' ? (
            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <Label htmlFor="field-source-sql-code" className="text-xs">
                  选择 SQL 数据源 (datasourceCode)
                </Label>
                <button
                  type="button"
                  className="cursor-pointer text-[11px] text-primary hover:underline"
                  onClick={() => setManualSqlInput((v) => !v)}
                >
                  {manualSqlInput ? '切换下拉选择' : '手动输入编码'}
                </button>
              </div>

              {manualSqlInput ? (
                <Input
                  id="field-source-sql-code"
                  aria-label="数据源编码"
                  value={field.source.datasourceCode}
                  placeholder="例如：active_suppliers"
                  onChange={(e) => {
                    if (field.source?.type !== 'sql') return;
                    updateSource({
                      ...field.source,
                      datasourceCode: e.target.value,
                    });
                  }}
                />
              ) : (
                <div className="space-y-1.5">
                  {sqlDatasources.length > 5 ? (
                    <Input
                      aria-label="筛选 SQL 数据源"
                      placeholder="按名称或编码筛选..."
                      className="h-7 text-xs"
                      value={dsSearch}
                      onChange={(e) => setDsSearch(e.target.value)}
                    />
                  ) : null}
                  <SimpleSelect
                    id="field-source-sql-code"
                    aria-label="SQL 数据源"
                    value={field.source.datasourceCode}
                    placeholder={
                      datasourcesQuery.isLoading
                        ? '正在加载 SQL 数据源...'
                        : '请选择平台 SQL 数据源'
                    }
                    onValueChange={(val) => {
                      if (field.source?.type !== 'sql') return;
                      updateSource({
                        ...field.source,
                        datasourceCode: val,
                      });
                    }}
                    options={[
                      ...(currentSqlCode &&
                      !filteredSqlDatasources.some(
                        (d) => d.code === currentSqlCode,
                      )
                        ? [
                            {
                              label: currentSqlCode,
                              value: currentSqlCode,
                            },
                          ]
                        : []),
                      ...filteredSqlDatasources.map((ds) => ({
                        label: `${ds.name} (${ds.code})`,
                        value: ds.code,
                      })),
                    ]}
                  />
                </div>
              )}

              {selectedSqlDatasource ? (
                <div className="space-y-1.5 rounded-md border border-border bg-muted/30 p-2 text-[11px]">
                  <div className="flex flex-wrap items-center justify-between gap-1">
                    <span className="font-medium text-foreground">
                      值字段：<code className="font-mono">{selectedSqlDatasource.valueField}</code>
                      {' · '}
                      显示字段：<code className="font-mono">{selectedSqlDatasource.labelField}</code>
                      {' · '}
                      上限 {selectedSqlDatasource.maxRows} 行
                    </span>
                    {selectedSqlDatasource.params.length > 0 ? (
                      <button
                        type="button"
                        className="cursor-pointer text-primary hover:underline"
                        onClick={() => {
                          if (field.source?.type !== 'sql') return;
                          const nextParams = { ...(field.source.params ?? {}) };
                          for (const p of selectedSqlDatasource.params) {
                            if (!(p in nextParams)) {
                              nextParams[p] = '';
                            }
                          }
                          updateSource({ ...field.source, params: nextParams });
                        }}
                      >
                        填充声明参数
                      </button>
                    ) : null}
                  </div>
                  <div className="flex flex-wrap items-center gap-1">
                    <span className="text-muted-foreground">声明参数：</span>
                    {selectedSqlDatasource.params.length === 0 ? (
                      <span className="text-muted-foreground">无自定义参数（仅系统参数）</span>
                    ) : (
                      selectedSqlDatasource.params.map((p) => (
                        <Badge key={p} variant="outline" className="px-1.5 py-0 font-mono text-[10px]">
                          @{p}
                        </Badge>
                      ))
                    )}
                  </div>
                </div>
              ) : null}

              <DisplayAndPickerSettings
                idPrefix="field-source-sql"
                displayColumns={field.source.displayColumns}
                pickerMode={field.source.pickerMode}
                requireParams={field.source.requireParams}
                onChange={(patch) => {
                  if (field.source?.type !== 'sql') return;
                  updateSource({ ...field.source, ...patch });
                }}
              />

              <KeyValueMapEditor
                title="查询参数绑定 (params)"
                keyPlaceholder="SQL 参数名"
                valuePlaceholder="页面字段路径"
                valueOptions={contextBindOptions}
                value={field.source.params}
                onChange={(params) => {
                  if (field.source?.type !== 'sql') return;
                  updateSource({ ...field.source, params });
                }}
              />
              <KeyValueMapEditor
                title="自动带出映射 (fill)"
                keyPlaceholder="本表字段编码"
                valuePlaceholder="SQL 返回列名"
                keyOptions={currentPageFieldOptions}
                value={field.source.fill}
                onChange={(fill) => {
                  if (field.source?.type !== 'sql') return;
                  updateSource({ ...field.source, fill });
                }}
              />
            </div>
          ) : null}
        </div>
        )}
      </TabsContent>

      {/* 表单属性 */}
      <TabsContent value="form" className="space-y-3 pt-1">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="field-form-span" className="text-xs">
              栅格列跨度 (span)
            </Label>
            <SimpleSelect
              id="field-form-span"
              aria-label="栅格列跨度"
              value={String(field.form?.span ?? 1)}
              onValueChange={(val) =>
                onChange({
                  ...field,
                  form: { ...field.form, span: Number(val) },
                })
              }
              options={[
                { label: '1 栏', value: '1' },
                { label: '2 栏', value: '2' },
                { label: '3 栏', value: '3' },
                { label: '4 栏', value: '4' },
              ]}
            />
          </div>

          {scope === 'header' ? (
            <div className="space-y-1.5">
              <Label htmlFor="field-form-group" className="text-xs">
                所属分组 (group)
              </Label>
              <SimpleSelect
                id="field-form-group"
                aria-label="所属分组"
                allowClear
                clearLabel="默认分组"
                value={field.form?.group ?? ''}
                onValueChange={(val) =>
                  onChange({
                    ...field,
                    form: { ...field.form, group: val || undefined },
                  })
                }
                options={groups.map((g) => ({
                  label: `${g.title} (${g.code})`,
                  value: g.code,
                }))}
              />
            </div>
          ) : null}
        </div>

        <div className="flex items-center justify-between rounded-lg border border-border bg-muted/20 px-3 py-2">
          <div className="space-y-0.5">
            <span className="text-xs font-medium text-foreground">
              配置只读 (form.readonly)
            </span>
            <p className="text-[11px] text-muted-foreground">
              开启后该字段在新增/编辑表单中始终为只读展示
            </p>
          </div>
          <Switch
            id="field-form-readonly"
            aria-label="配置只读"
            checked={Boolean(field.form?.readonly)}
            onCheckedChange={(readonly) =>
              onChange({
                ...field,
                form: { ...field.form, readonly },
              })
            }
          />
        </div>

        <JsonLogicInput
          key={`${field.code}-readonly`}
          id="field-form-readonly-when"
          label="只读条件 (readonlyWhen JSON Logic)"
          value={field.form?.readonlyWhen}
          scope={ruleScope}
          pageConfig={pageConfig}
          extraRefOptions={refOptions}
          extraParamOptions={paramOptions}
          onChange={(readonlyWhen) =>
            onChange({
              ...field,
              form: { ...field.form, readonlyWhen },
            })
          }
        />

        <JsonLogicInput
          key={`${field.code}-hidden`}
          id="field-form-hidden-when"
          label="隐藏条件 (hiddenWhen JSON Logic)"
          value={field.form?.hiddenWhen}
          scope={ruleScope}
          pageConfig={pageConfig}
          extraRefOptions={refOptions}
          extraParamOptions={paramOptions}
          onChange={(hiddenWhen) =>
            onChange({
              ...field,
              form: { ...field.form, hiddenWhen },
            })
          }
        />
      </TabsContent>

      {/* 列表属性 */}
      <TabsContent value="list" className="space-y-3 pt-1">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="field-list-width" className="text-xs">
              列宽 (px)
            </Label>
            <Input
              id="field-list-width"
              type="number"
              min={60}
              max={600}
              value={field.list?.width ?? ''}
              placeholder="自适应"
              onChange={(e) =>
                onChange({
                  ...field,
                  list: {
                    show: field.list?.show ?? true,
                    ...field.list,
                    width: e.target.value ? Number(e.target.value) : undefined,
                  },
                })
              }
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="field-list-summary" className="text-xs">
              汇总方式 (summary)
            </Label>
            <SimpleSelect
              id="field-list-summary"
              aria-label="汇总方式"
              allowClear
              clearLabel="不汇总"
              value={field.list?.summary ?? ''}
              onValueChange={(val) =>
                onChange({
                  ...field,
                  list: {
                    show: field.list?.show ?? true,
                    ...field.list,
                    summary: (val || undefined) as FieldListSummary | undefined,
                  },
                })
              }
              options={[
                { label: '求和 (sum)', value: 'sum' },
                { label: '均值 (avg)', value: 'avg' },
                { label: '计数 (count)', value: 'count' },
              ]}
            />
          </div>
        </div>

        <div className="grid grid-cols-2 gap-2.5 rounded-lg border border-border bg-muted/20 p-3">
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              checked={field.list?.show ?? false}
              onCheckedChange={(show) =>
                onChange({
                  ...field,
                  list: { ...field.list, show },
                })
              }
            />
            <span>列表展示</span>
          </label>
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              checked={Boolean(field.list?.sortable)}
              onCheckedChange={(sortable) =>
                onChange({
                  ...field,
                  list: { show: field.list?.show ?? true, ...field.list, sortable },
                })
              }
            />
            <span>允许排序</span>
          </label>
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              checked={Boolean(field.list?.quickFilter)}
              onCheckedChange={(quickFilter) =>
                onChange({
                  ...field,
                  list: {
                    show: field.list?.show ?? true,
                    ...field.list,
                    quickFilter,
                  },
                })
              }
            />
            <span>快捷筛选</span>
          </label>
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              checked={Boolean(field.list?.condition)}
              onCheckedChange={(condition) =>
                onChange({
                  ...field,
                  list: {
                    show: field.list?.show ?? true,
                    ...field.list,
                    condition,
                  },
                })
              }
            />
            <span>高级条件</span>
          </label>
          <label className="flex items-center gap-2 text-xs font-medium">
            <Switch
              checked={Boolean(field.list?.columnFilter)}
              onCheckedChange={(columnFilter) =>
                onChange({
                  ...field,
                  list: {
                    show: field.list?.show ?? true,
                    ...field.list,
                    columnFilter,
                  },
                })
              }
            />
            <span>表头过滤</span>
          </label>
        </div>
      </TabsContent>
    </Tabs>
  );
}
