import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertCircle,
  ArrowRight,
  Layers,
  Loader2,
  Plus,
  Trash2,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { roleApi, userApi } from '@/app/http';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import {
  PAGE_CODE_REGEX,
  PageStatus,
  suggestFieldCode,
  TRANSITION_FILL_SOURCE_LABELS,
  TRANSITION_OVER_LIMIT_LABELS,
  TRANSITION_TRIGGER_MODE_LABELS,
  TRANSITION_WRITEBACK_ON_LABELS,
  TRANSITION_WRITEBACK_OP_LABELS,
  type PageConfig,
  type PageDto,
  type TransitionFieldMapValue,
  type TransitionFillSource,
  type TransitionLimitSpec,
  type TransitionOnIncomplete,
  type TransitionOverLimitMode,
  type TransitionRuleConfig,
  type TransitionRuleDto,
  type TransitionSaveRequest,
  type TransitionSourceStatus,
  type TransitionTargetStatus,
  type TransitionTriggerMode,
  type TransitionTriggerOn,
  type TransitionWritebackOn,
  type TransitionWritebackOp,
  type TransitionWritebackSpec,
} from '@/shared/lowcode';
import { lowcodePagesApi } from '../api';
import { JsonLogicEditor } from '../config/JsonLogicEditor';
import { lowcodeTransitionsApi } from './api';
import type { TransitionConnectionDraft } from './TransitionGraphView';
import {
  createDefaultTransitionRuleConfig,
  extractPageConfig,
  formatTransitionSaveError,
  getEndpointFields,
  getEndpointNumericTokenOptions,
  getEndpointSlotOptions,
  getPageEndpointOptions,
  parseRuleConfig,
} from './utils';

export interface TransitionRuleDrawerProps {
  open: boolean;
  editingRule: TransitionRuleDto | null;
  initialConnection?: TransitionConnectionDraft | null;
  onOpenChange: (open: boolean) => void;
  onSaved: () => void;
}

const FILL_SOURCE_OPTIONS: TransitionFillSource[] = [
  'source',
  'sceneDefault',
  'targetDefault',
  'const',
];

function parseScalarConst(raw: string): string | number | boolean | null {
  const trimmed = raw.trim();
  if (trimmed === 'null') return null;
  if (trimmed === 'true') return true;
  if (trimmed === 'false') return false;
  if (trimmed !== '' && !Number.isNaN(Number(trimmed))) {
    return Number(trimmed);
  }
  return raw;
}

function decomposeFieldMapValue(value: TransitionFieldMapValue | undefined): {
  kind: 'source' | 'const';
  text: string;
} {
  if (value === undefined) return { kind: 'source', text: '' };
  if (value === null || typeof value === 'number' || typeof value === 'boolean') {
    return { kind: 'const', text: String(value) };
  }
  if (typeof value === 'string') {
    if (value.startsWith('const:')) {
      return { kind: 'const', text: value.slice('const:'.length) };
    }
    return { kind: 'source', text: value };
  }
  if (typeof value === 'object') {
    if ('const' in value) {
      return { kind: 'const', text: String(value.const ?? '') };
    }
    if ('source' in value && typeof value.source === 'string') {
      return { kind: 'source', text: value.source };
    }
    if ('field' in value && typeof value.field === 'string') {
      return { kind: 'source', text: value.field };
    }
  }
  return { kind: 'const', text: JSON.stringify(value) };
}

function TokenTagEditor({
  idPrefix,
  label,
  values,
  suggestions,
  placeholder,
  onChange,
}: {
  idPrefix: string;
  label: string;
  values: string[];
  suggestions: Array<{ label: string; value: string }>;
  placeholder: string;
  onChange: (next: string[]) => void;
}) {
  const [draft, setDraft] = useState('');

  const addToken = (raw: string) => {
    const token = raw.trim();
    if (!token || values.includes(token)) return;
    onChange([...values, token]);
  };

  return (
    <div className="space-y-1.5">
      <Label htmlFor={`${idPrefix}-input`} className="text-xs">
        {label}
      </Label>
      <div className="flex flex-wrap gap-1.5 rounded-md border border-input bg-background p-2 min-h-[38px]">
        {values.length === 0 ? (
          <span className="text-xs text-muted-foreground">暂无字段/槽位</span>
        ) : (
          values.map((item) => (
            <Badge key={item} variant="secondary" className="gap-1 font-mono text-xs">
              {item}
              <button
                type="button"
                aria-label={`移除 ${item}`}
                className="ml-0.5 cursor-pointer rounded hover:text-destructive"
                onClick={() => onChange(values.filter((v) => v !== item))}
              >
                <X className="h-3 w-3" />
              </button>
            </Badge>
          ))
        )}
      </div>
      <div className="flex flex-wrap items-center gap-1.5">
        {suggestions.length > 0 ? (
          <SimpleSelect
            aria-label={`${label} 快捷选择`}
            className="h-8 w-52 text-xs"
            value=""
            placeholder="从字段/槽位选择添加"
            options={suggestions.filter((s) => !values.includes(s.value))}
            onValueChange={(val) => {
              if (val) addToken(val);
            }}
          />
        ) : null}
        <div className="flex flex-1 items-center gap-1 min-w-[160px]">
          <Input
            id={`${idPrefix}-input`}
            aria-label={`${label} 自定义输入`}
            className="h-8 text-xs font-mono"
            value={draft}
            placeholder={placeholder}
            onChange={(e) => setDraft(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') {
                e.preventDefault();
                addToken(draft);
                setDraft('');
              }
            }}
          />
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-8 shrink-0"
            onClick={() => {
              addToken(draft);
              setDraft('');
            }}
          >
            <Plus className="h-3.5 w-3.5" />
            添加
          </Button>
        </div>
      </div>
    </div>
  );
}

function ViaSelector({
  ariaLabel,
  value,
  publishedPages,
  onChange,
}: {
  ariaLabel: string;
  value: string;
  publishedPages: PageDto[];
  onChange: (next: string) => void;
}) {
  const isOrigin = value.startsWith('origin:');
  const originPage = isOrigin ? value.slice('origin:'.length) : publishedPages[0]?.code ?? '';

  return (
    <div className="flex items-center gap-1.5">
      <SimpleSelect
        aria-label={`${ariaLabel} 路径类型`}
        className="h-8 w-28 text-xs"
        value={isOrigin ? 'origin' : 'source'}
        onValueChange={(mode) => {
          if (mode === 'source') {
            onChange('source');
          } else {
            onChange(`origin:${originPage || 'sales_order'}`);
          }
        }}
        options={[
          { label: '直接来源 (source)', value: 'source' },
          { label: '追溯起源 (origin)', value: 'origin' },
        ]}
      />
      {isOrigin ? (
        publishedPages.length > 0 ? (
          <SimpleSelect
            aria-label={`${ariaLabel} 起源页面`}
            className="h-8 flex-1 text-xs"
            value={originPage}
            placeholder="选择起源页"
            options={publishedPages.map((p) => ({
              label: `${p.name} (${p.code})`,
              value: p.code,
            }))}
            onValueChange={(code) => onChange(`origin:${code}`)}
          />
        ) : (
          <Input
            aria-label={`${ariaLabel} 起源页面编码`}
            className="h-8 flex-1 text-xs font-mono"
            value={originPage}
            placeholder="输入起源页面编码"
            onChange={(e) => onChange(`origin:${e.target.value.trim()}`)}
          />
        )
      ) : null}
    </div>
  );
}

function FieldMapEditor({
  title,
  idPrefix,
  map,
  targetFields,
  sourceFields,
  onChange,
}: {
  title: string;
  idPrefix: string;
  map: Record<string, TransitionFieldMapValue>;
  targetFields: Array<{ label: string; value: string }>;
  sourceFields: Array<{ label: string; value: string }>;
  onChange: (next: Record<string, TransitionFieldMapValue>) => void;
}) {
  const entries = Object.entries(map);
  const [newTarget, setNewTarget] = useState('');

  const handleAddRow = () => {
    const key = newTarget.trim();
    if (!key || key in map) return;
    const matchedSource = sourceFields.find((s) => s.value === key)?.value ?? '';
    onChange({
      ...map,
      [key]: matchedSource,
    });
    setNewTarget('');
  };

  return (
    <div className="space-y-2 rounded-lg border border-border bg-muted/15 p-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="text-xs font-semibold text-foreground">{title}</span>
        <div className="flex items-center gap-1.5">
          {targetFields.length > 0 ? (
            <SimpleSelect
              aria-label={`${title} 选择目标字段`}
              className="h-7 w-44 text-xs"
              value=""
              placeholder="选择目标字段添加"
              options={targetFields.filter((t) => !(t.value in map))}
              onValueChange={(val) => {
                if (!val || val in map) return;
                const matched = sourceFields.find((s) => s.value === val)?.value ?? '';
                onChange({ ...map, [val]: matched });
              }}
            />
          ) : null}
          <Input
            aria-label={`${title} 目标字段编码`}
            className="h-7 w-32 text-xs font-mono"
            value={newTarget}
            placeholder="目标字段编码"
            onChange={(e) => setNewTarget(e.target.value)}
          />
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 px-2 text-xs"
            onClick={handleAddRow}
          >
            <Plus className="h-3 w-3" />
            添加映射
          </Button>
        </div>
      </div>

      {entries.length === 0 ? (
        <div className="py-3 text-center text-xs text-muted-foreground">
          暂无显式字段映射，可通过上方选择目标字段或输入编码添加。
        </div>
      ) : (
        <div className="space-y-1.5">
          {entries.map(([targetKey, rawVal], idx) => {
            const parsed = decomposeFieldMapValue(rawVal);
            return (
              <div
                key={targetKey}
                className="grid grid-cols-1 gap-1.5 rounded-md border border-border/70 bg-background p-2 sm:grid-cols-12 sm:items-center"
              >
                <div className="sm:col-span-3 flex items-center gap-1 font-mono text-xs font-medium">
                  <span className="truncate" title={targetKey}>
                    {targetKey}
                  </span>
                  <ArrowRight className="h-3 w-3 shrink-0 text-muted-foreground" />
                </div>
                <div className="sm:col-span-3">
                  <SimpleSelect
                    aria-label={`${idPrefix}-${idx}-类型`}
                    className="h-8 text-xs"
                    value={parsed.kind}
                    options={[
                      { label: '来源字段', value: 'source' },
                      { label: '常量值', value: 'const' },
                    ]}
                    onValueChange={(nextKind) => {
                      if (nextKind === 'const') {
                        onChange({
                          ...map,
                          [targetKey]: { const: parsed.text },
                        });
                      } else {
                        onChange({
                          ...map,
                          [targetKey]: parsed.text,
                        });
                      }
                    }}
                  />
                </div>
                <div className="sm:col-span-5 flex items-center gap-1">
                  {parsed.kind === 'source' && sourceFields.length > 0 ? (
                    <SimpleSelect
                      aria-label={`${idPrefix}-${idx}-来源字段`}
                      className="h-8 w-36 shrink-0 text-xs"
                      value={
                        sourceFields.some((s) => s.value === parsed.text)
                          ? parsed.text
                          : ''
                      }
                      placeholder="选字段"
                      options={sourceFields}
                      onValueChange={(val) =>
                        onChange({ ...map, [targetKey]: val })
                      }
                    />
                  ) : null}
                  <Input
                    aria-label={`${idPrefix}-${idx}-映射值`}
                    className="h-8 flex-1 text-xs font-mono"
                    value={parsed.text}
                    placeholder={
                      parsed.kind === 'const' ? '输入常量值' : 'head.xxx 或 字段编码'
                    }
                    onChange={(e) => {
                      const nextText = e.target.value;
                      onChange({
                        ...map,
                        [targetKey]:
                          parsed.kind === 'const'
                            ? { const: parseScalarConst(nextText) }
                            : nextText,
                      });
                    }}
                  />
                </div>
                <div className="sm:col-span-1 flex justify-end">
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    className="h-7 w-7 text-muted-foreground hover:text-destructive"
                    aria-label={`删除映射 ${targetKey}`}
                    onClick={() => {
                      const next = { ...map };
                      delete next[targetKey];
                      onChange(next);
                    }}
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </Button>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

function buildInitialConfig(
  editingRule: TransitionRuleDto | null,
  initialConnection?: TransitionConnectionDraft | null,
): TransitionRuleConfig {
  if (!editingRule) {
    const base = createDefaultTransitionRuleConfig();
    if (!initialConnection) {
      return base;
    }
    const rawCode = `${initialConnection.sourcePage}_to_${initialConnection.targetPage}`
      .toLowerCase()
      .replace(/[^a-z0-9_]/g, '_')
      .slice(0, 48);
    const srcName = initialConnection.sourceName || initialConnection.sourcePage;
    const tgtName = initialConnection.targetName || initialConnection.targetPage;
    return {
      ...base,
      code: rawCode,
      name: `${srcName} → ${tgtName}`,
      sources: [
        {
          page: initialConnection.sourcePage,
          detail: initialConnection.sourceDetail || 'items',
        },
      ],
      target: {
        page: initialConnection.targetPage,
        detail: initialConnection.targetDetail || 'items',
        slot: 'plan',
      },
    };
  }
  const parsed = parseRuleConfig(editingRule) ?? createDefaultTransitionRuleConfig();
  return {
    ...createDefaultTransitionRuleConfig(),
    ...parsed,
    code: parsed.code || editingRule.code,
    name: parsed.name || editingRule.name,
    enabled: editingRule.enabled,
    sources:
      parsed.sources && parsed.sources.length > 0
        ? parsed.sources
        : [{ page: editingRule.sourcePage, detail: 'items' }],
    target: parsed.target ?? {
      page: editingRule.targetPage,
      detail: 'items',
      slot: 'plan',
    },
    remaining: parsed.remaining ?? { plus: [], minus: [] },
    trigger: parsed.trigger ?? { mode: 'manualPull' },
    fieldMap: parsed.fieldMap ?? { head: {}, line: {} },
    overLimit: parsed.overLimit ?? { mode: 'forbid' },
    writebacks: parsed.writebacks ?? [],
  };
}

/**
 * 单据流转规则新建/编辑抽屉
 */
export function TransitionRuleDrawer({
  open,
  editingRule,
  initialConnection = null,
  onOpenChange,
  onSaved,
}: TransitionRuleDrawerProps) {
  const formKey = editingRule
    ? `edit-${editingRule.id}`
    : initialConnection
      ? `conn-${initialConnection.sourcePage}-${initialConnection.targetPage}`
      : 'new-rule';

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent side="right" className="w-full sm:max-w-4xl overflow-y-auto">
        <SheetHeader>
          <SheetTitle className="flex items-center gap-2">
            <Layers className="h-4 w-4 text-primary" />
            {editingRule
              ? `编辑流转规则 · ${editingRule.name}`
              : '新建单据流转规则'}
          </SheetTitle>
          <SheetDescription>
            配置来源单据与目标单据的流转端点、剩余数量公式、触发条件、字段映射与上游回写策略。
          </SheetDescription>
        </SheetHeader>

        {open ? (
          <TransitionRuleDrawerForm
            key={formKey}
            editingRule={editingRule}
            initialConnection={initialConnection}
            onOpenChange={onOpenChange}
            onSaved={onSaved}
          />
        ) : null}
      </SheetContent>
    </Sheet>
  );
}

function TransitionRuleDrawerForm({
  editingRule,
  initialConnection,
  onOpenChange,
  onSaved,
}: Omit<TransitionRuleDrawerProps, 'open'>) {
  const isEditing = Boolean(editingRule);
  const [sectionTab, setSectionTab] = useState('basic');
  const [config, setConfig] = useState<TransitionRuleConfig>(() =>
    buildInitialConfig(editingRule, initialConnection),
  );
  const [sort, setSort] = useState(() => editingRule?.sort ?? 0);
  const [description, setDescription] = useState(
    () => editingRule?.description ?? '',
  );
  const [codeManuallyEdited, setCodeManuallyEdited] = useState(() =>
    Boolean(editingRule || initialConnection),
  );
  const [submitError, setSubmitError] = useState<{
    title: string;
    details: string[];
    isConflict422: boolean;
  } | null>(null);
  const [newFillField, setNewFillField] = useState('');

  // 读取已发布低代码页面列表
  const publishedPagesQuery = useQuery({
    queryKey: ['lowcode-pages', 'published-all'],
    queryFn: () => lowcodePagesApi.all(PageStatus.Published),
  });

  const rolesQuery = useQuery({
    queryKey: ['roles', 'all-for-transition'],
    queryFn: () => (typeof roleApi?.list === 'function' ? roleApi.list() : Promise.resolve([])),
    retry: false,
  });

  const usersQuery = useQuery({
    queryKey: ['users', 'page-for-transition'],
    queryFn: () =>
      typeof userApi?.page === 'function'
        ? userApi.page({ page: 1, pageSize: 100 })
        : Promise.resolve({ items: [], total: 0, page: 1, pageSize: 100 }),
    retry: false,
  });

  const publishedPages = useMemo(
    () => publishedPagesQuery.data ?? [],
    [publishedPagesQuery.data],
  );

  const pageConfigByCode = useMemo(() => {
    const map = new Map<string, PageConfig>();
    for (const p of publishedPages) {
      const cfg = extractPageConfig(p);
      if (cfg) map.set(p.code, cfg);
    }
    return map;
  }, [publishedPages]);

  const pageSelectOptions = useMemo(
    () =>
      publishedPages.map((p) => ({
        label: `${p.name} (${p.code})`,
        value: p.code,
      })),
    [publishedPages],
  );

  const updateConfig = (patch: Partial<TransitionRuleConfig>) => {
    setConfig((prev) => ({ ...prev, ...patch }));
  };

  // 主来源页面 & 目标页面配置联动
  const primarySource = config.sources[0] ?? { page: '', detail: 'header' };
  const primarySourceConfig = pageConfigByCode.get(primarySource.page);
  const targetPageConfig = pageConfigByCode.get(config.target.page);

  const targetEndpointOptions = useMemo(
    () => getPageEndpointOptions(targetPageConfig),
    [targetPageConfig],
  );

  const targetSlotOptions = useMemo(
    () => getEndpointSlotOptions(targetPageConfig, config.target.detail),
    [targetPageConfig, config.target.detail],
  );

  const remainingSuggestions = useMemo(
    () => getEndpointNumericTokenOptions(primarySourceConfig, primarySource.detail),
    [primarySourceConfig, primarySource.detail],
  );

  const sourceHeaderFieldOptions = useMemo(
    () =>
      (primarySourceConfig?.header?.fields ?? []).map((f) => ({
        label: `单头 · ${f.label || f.code} (head.${f.code})`,
        value: `head.${f.code}`,
      })),
    [primarySourceConfig],
  );

  const sourceLineFieldOptions = useMemo(
    () => [
      ...getEndpointFields(primarySourceConfig, primarySource.detail).map((f) => ({
        label: `明细 · ${f.label || f.code} (${f.code})`,
        value: f.code,
      })),
      ...sourceHeaderFieldOptions,
    ],
    [primarySourceConfig, primarySource.detail, sourceHeaderFieldOptions],
  );

  const targetHeaderFieldOptions = useMemo(
    () =>
      (targetPageConfig?.header?.fields ?? []).map((f) => ({
        label: `${f.label || f.code} (${f.code})`,
        value: f.code,
      })),
    [targetPageConfig],
  );

  const targetLineFieldOptions = useMemo(
    () =>
      getEndpointFields(targetPageConfig, config.target.detail).map((f) => ({
        label: `${f.label || f.code} (${f.code})`,
        value: f.code,
      })),
    [targetPageConfig, config.target.detail],
  );

  const scheduleDateFieldOptions = useMemo(
    () =>
      (primarySourceConfig?.header?.fields ?? [])
        .filter((f) => f.dataType === 'date' || f.dataType === 'datetime')
        .map((f) => ({
          label: `${f.label || f.code} (${f.code})`,
          value: f.code,
        })),
    [primarySourceConfig],
  );

  const saveMutation = useMutation({
    mutationFn: async (payload: TransitionSaveRequest) => {
      if (editingRule) {
        return lowcodeTransitionsApi.update(editingRule.id, payload);
      }
      return lowcodeTransitionsApi.create(payload);
    },
    onSuccess: () => {
      toast.success(editingRule ? '流转规则已更新' : '流转规则已创建');
      onSaved();
      onOpenChange(false);
    },
    onError: (err) => {
      setSubmitError(formatTransitionSaveError(err));
    },
  });

  const validateClientSide = (): string | null => {
    const code = config.code.trim();
    if (!PAGE_CODE_REGEX.test(code)) {
      return '规则编码必须以小写字母开头，仅含小写字母、数字或下划线，长度 1-30';
    }
    if (!config.name.trim()) {
      return '规则名称不能为空';
    }
    if (
      config.sources.length === 0 ||
      config.sources.some((s) => !s.page.trim() || !s.detail.trim())
    ) {
      return '请完整配置至少一个来源页面与来源明细端点';
    }
    if (!config.target.page.trim() || !config.target.detail.trim()) {
      return '请选择目标页面与目标明细端点';
    }
    if (!config.target.slot.trim()) {
      return '请指定目标数量槽（slot）';
    }
    if (config.trigger.mode === 'autoPush' && !config.trigger.on) {
      return '自动推单模式必须选择触发时机（confirmed / audited）';
    }
    if (
      config.trigger.mode === 'schedule' &&
      (!config.trigger.dateField?.trim() ||
        config.trigger.afterDays === undefined ||
        config.trigger.afterDays === null ||
        config.trigger.afterDays < 0)
    ) {
      return '定时触发模式必须指定日期字段与大于等于 0 的经过天数';
    }
    if (
      config.overLimit.mode === 'split' &&
      !config.overLimit.toPage?.trim()
    ) {
      return '超额拆单模式必须选择拆单目标页面';
    }
    return null;
  };

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    setSubmitError(null);
    const localErr = validateClientSide();
    if (localErr) {
      setSubmitError({ title: localErr, details: [], isConflict422: false });
      return;
    }

    const cleanConfig: TransitionRuleConfig = {
      ...config,
      code: config.code.trim(),
      name: config.name.trim(),
      pool: config.pool?.trim() || null,
      sources: config.sources.map((s) => ({
        page: s.page.trim(),
        detail: s.detail.trim(),
      })),
      target: {
        page: config.target.page.trim(),
        detail: config.target.detail.trim(),
        slot: config.target.slot.trim(),
      },
      limits:
        config.limits && config.limits.length > 0
          ? config.limits.map((l) => ({
              ...l,
              page: l.page.trim(),
              detail: l.detail.trim(),
              via: l.via.trim() || 'source',
            }))
          : null,
      fill:
        config.fill && Object.keys(config.fill).length > 0 ? config.fill : null,
      taskAssigneeRoleId: config.taskAssigneeRoleId?.trim() || null,
      taskAssigneeUserId: config.taskAssigneeUserId?.trim() || null,
      writebacks: config.writebacks.map((wb) => ({
        ...wb,
        page: wb.page.trim(),
        detail: wb.detail.trim(),
        field: wb.field.trim(),
        via: wb.via.trim() || 'source',
        from: wb.from.trim(),
      })),
    };

    saveMutation.mutate({
      config: cleanConfig,
      enabled: cleanConfig.enabled,
      sort,
      description: description.trim() || null,
    });
  };

  const handleAddLimit = () => {
    const defaultPage = primarySource.page || publishedPages[0]?.code || '';
    const nextLimit: TransitionLimitSpec = {
      page: defaultPage,
      detail: primarySource.detail || 'items',
      plus: ['plan'],
      minus: [],
      via: 'source',
    };
    updateConfig({ limits: [...(config.limits ?? []), nextLimit] });
  };

  const handleAddWriteback = () => {
    const defaultPage = primarySource.page || publishedPages[0]?.code || '';
    const defaultDetail = primarySource.detail || 'items';
    const fields = getEndpointFields(pageConfigByCode.get(defaultPage), defaultDetail);
    const nextWb: TransitionWritebackSpec = {
      page: defaultPage,
      detail: defaultDetail,
      field: fields[0]?.code ?? '',
      via: 'source',
      op: 'add',
      from: config.target.slot || 'plan',
      on: 'audited',
    };
    updateConfig({ writebacks: [...config.writebacks, nextWb] });
  };

  const overLimitPercentMode: 'number' | 'param' =
    config.overLimit.percent &&
    typeof config.overLimit.percent === 'object' &&
    'param' in config.overLimit.percent
      ? 'param'
      : 'number';

  return (
    <form onSubmit={handleSubmit} className="mt-4 flex flex-1 flex-col gap-4">
          {submitError ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle className="text-xs font-semibold">
                {submitError.isConflict422 ? '规则环路或唯一写入方冲突' : '保存失败'}
              </AlertTitle>
              <AlertDescription className="space-y-1 text-xs">
                <p>{submitError.title}</p>
                {submitError.details.length > 0 ? (
                  <ul className="list-disc pl-4">
                    {submitError.details.map((detail, idx) => (
                      <li key={idx}>{detail}</li>
                    ))}
                  </ul>
                ) : null}
              </AlertDescription>
            </Alert>
          ) : null}

          <Tabs value={sectionTab} onValueChange={setSectionTab}>
            <TabsList className="grid w-full grid-cols-5">
              <TabsTrigger value="basic">基础与端点</TabsTrigger>
              <TabsTrigger value="remaining">余量与上限</TabsTrigger>
              <TabsTrigger value="trigger">触发与条件</TabsTrigger>
              <TabsTrigger value="mapping">映射与策略</TabsTrigger>
              <TabsTrigger value="writebacks">
                回写规则 ({config.writebacks.length})
              </TabsTrigger>
            </TabsList>

            {/* 1. 基础与端点 */}
            <TabsContent value="basic" className="space-y-4">
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="tr-name">规则名称 *</Label>
                  <Input
                    id="tr-name"
                    aria-label="规则名称"
                    value={config.name}
                    placeholder="例如：销售订单下推发货单"
                    onChange={(e) => {
                      const name = e.target.value;
                      updateConfig({
                        name,
                        ...(!isEditing && !codeManuallyEdited
                          ? { code: suggestFieldCode(name) }
                          : {}),
                      });
                    }}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="tr-code">规则编码 *</Label>
                  <Input
                    id="tr-code"
                    aria-label="规则编码"
                    className="font-mono"
                    value={config.code}
                    placeholder="例如：so_to_delivery"
                    onChange={(e) => {
                      setCodeManuallyEdited(true);
                      updateConfig({ code: e.target.value });
                    }}
                  />
                </div>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                <div className="flex items-center justify-between rounded-lg border border-border px-3 py-2">
                  <div>
                    <div className="text-xs font-medium">启用规则</div>
                    <div className="text-[11px] text-muted-foreground">
                      停用后不参与流转与自动推单
                    </div>
                  </div>
                  <Switch
                    aria-label="启用规则"
                    checked={config.enabled}
                    onCheckedChange={(enabled) => updateConfig({ enabled })}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="tr-sort">排序权重</Label>
                  <Input
                    id="tr-sort"
                    aria-label="排序权重"
                    type="number"
                    value={sort}
                    onChange={(e) => setSort(Number(e.target.value) || 0)}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="tr-desc">规则说明</Label>
                  <Input
                    id="tr-desc"
                    aria-label="规则说明"
                    value={description}
                    placeholder="可选备注"
                    onChange={(e) => setDescription(e.target.value)}
                  />
                </div>
              </div>

              {/* 来源端点列表（支持多来源） */}
              <div className="space-y-2 rounded-lg border border-border bg-muted/15 p-3">
                <div className="flex items-center justify-between">
                  <span className="text-xs font-semibold">
                    来源端点 (sources) · 支持多来源合并流转
                  </span>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-7 text-xs"
                    onClick={() =>
                      updateConfig({
                        sources: [
                          ...config.sources,
                          { page: publishedPages[0]?.code ?? '', detail: 'items' },
                        ],
                      })
                    }
                  >
                    <Plus className="h-3.5 w-3.5" />
                    添加来源
                  </Button>
                </div>

                <div className="space-y-2">
                  {config.sources.map((src, idx) => {
                    const srcCfg = pageConfigByCode.get(src.page);
                    const detailOptions = getPageEndpointOptions(srcCfg);
                    return (
                      <div
                        key={idx}
                        className="grid grid-cols-1 gap-2 rounded-md border border-border bg-background p-2.5 sm:grid-cols-12 sm:items-end"
                      >
                        <div className="sm:col-span-6 space-y-1">
                          <Label className="text-[11px]">来源页面 #{idx + 1}</Label>
                          {pageSelectOptions.length > 0 ? (
                            <SimpleSelect
                              aria-label={`来源页面 ${idx + 1}`}
                              className="h-8 text-xs"
                              value={src.page}
                              placeholder="选择已发布页面"
                              options={pageSelectOptions}
                              onValueChange={(pageCode) => {
                                const nextCfg = pageConfigByCode.get(pageCode);
                                const nextDetail =
                                  nextCfg?.details?.[0]?.code ?? 'header';
                                const nextSources = [...config.sources];
                                nextSources[idx] = {
                                  page: pageCode,
                                  detail: nextDetail,
                                };
                                updateConfig({ sources: nextSources });
                              }}
                            />
                          ) : (
                            <Input
                              aria-label={`来源页面 ${idx + 1}`}
                              className="h-8 text-xs font-mono"
                              value={src.page}
                              placeholder="来源页面编码"
                              onChange={(e) => {
                                const nextSources = [...config.sources];
                                nextSources[idx] = {
                                  ...src,
                                  page: e.target.value,
                                };
                                updateConfig({ sources: nextSources });
                              }}
                            />
                          )}
                        </div>
                        <div className="sm:col-span-5 space-y-1">
                          <Label className="text-[11px]">来源明细/端点</Label>
                          <SimpleSelect
                            aria-label={`来源明细 ${idx + 1}`}
                            className="h-8 text-xs"
                            value={src.detail}
                            placeholder="选择明细"
                            options={
                              detailOptions.some((d) => d.value === src.detail)
                                ? detailOptions
                                : [
                                    ...detailOptions,
                                    ...(src.detail
                                      ? [{ label: src.detail, value: src.detail }]
                                      : []),
                                  ]
                            }
                            onValueChange={(detail) => {
                              const nextSources = [...config.sources];
                              nextSources[idx] = { ...src, detail };
                              updateConfig({ sources: nextSources });
                            }}
                          />
                        </div>
                        <div className="sm:col-span-1 flex justify-end">
                          <Button
                            type="button"
                            variant="ghost"
                            size="icon"
                            className="h-8 w-8 text-muted-foreground hover:text-destructive"
                            disabled={config.sources.length <= 1}
                            aria-label={`移除来源 ${idx + 1}`}
                            onClick={() =>
                              updateConfig({
                                sources: config.sources.filter((_, i) => i !== idx),
                              })
                            }
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                          </Button>
                        </div>
                      </div>
                    );
                  })}
                </div>
              </div>

              {/* 目标端点 */}
              <div className="space-y-2 rounded-lg border border-border bg-muted/15 p-3">
                <div className="text-xs font-semibold">目标端点 (target)</div>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                  <div className="space-y-1">
                    <Label className="text-[11px]">目标页面 *</Label>
                    {pageSelectOptions.length > 0 ? (
                      <SimpleSelect
                        aria-label="目标页面"
                        className="h-8 text-xs"
                        value={config.target.page}
                        placeholder="选择已发布目标页面"
                        options={pageSelectOptions}
                        onValueChange={(pageCode) => {
                          const nextCfg = pageConfigByCode.get(pageCode);
                          const nextDetail =
                            nextCfg?.details?.[0]?.code ?? 'header';
                          const slots = getEndpointSlotOptions(nextCfg, nextDetail);
                          updateConfig({
                            target: {
                              page: pageCode,
                              detail: nextDetail,
                              slot: slots[0]?.value ?? config.target.slot ?? 'plan',
                            },
                          });
                        }}
                      />
                    ) : (
                      <Input
                        aria-label="目标页面"
                        className="h-8 text-xs font-mono"
                        value={config.target.page}
                        placeholder="目标页面编码"
                        onChange={(e) =>
                          updateConfig({
                            target: { ...config.target, page: e.target.value },
                          })
                        }
                      />
                    )}
                  </div>

                  <div className="space-y-1">
                    <Label className="text-[11px]">目标明细/端点 *</Label>
                    <SimpleSelect
                      aria-label="目标明细"
                      className="h-8 text-xs"
                      value={config.target.detail}
                      placeholder="选择目标明细"
                      options={
                        targetEndpointOptions.some(
                          (d) => d.value === config.target.detail,
                        )
                          ? targetEndpointOptions
                          : [
                              ...targetEndpointOptions,
                              ...(config.target.detail
                                ? [
                                    {
                                      label: config.target.detail,
                                      value: config.target.detail,
                                    },
                                  ]
                                : []),
                            ]
                      }
                      onValueChange={(detail) => {
                        const slots = getEndpointSlotOptions(
                          targetPageConfig,
                          detail,
                        );
                        updateConfig({
                          target: {
                            ...config.target,
                            detail,
                            slot: slots[0]?.value ?? config.target.slot,
                          },
                        });
                      }}
                    />
                  </div>

                  <div className="space-y-1">
                    <Label className="text-[11px]">目标数量槽 (slot) *</Label>
                    <div className="flex gap-1">
                      {targetSlotOptions.length > 0 ? (
                        <SimpleSelect
                          aria-label="目标数量槽选择"
                          className="h-8 flex-1 text-xs"
                          value={
                            targetSlotOptions.some(
                              (s) => s.value === config.target.slot,
                            )
                              ? config.target.slot
                              : ''
                          }
                          placeholder="选择数量槽"
                          options={targetSlotOptions}
                          onValueChange={(slot) =>
                            updateConfig({
                              target: { ...config.target, slot },
                            })
                          }
                        />
                      ) : null}
                      <Input
                        aria-label="目标数量槽"
                        className="h-8 flex-1 text-xs font-mono"
                        value={config.target.slot}
                        placeholder="如 plan"
                        onChange={(e) =>
                          updateConfig({
                            target: { ...config.target, slot: e.target.value },
                          })
                        }
                      />
                    </div>
                  </div>
                </div>
              </div>
            </TabsContent>

            {/* 2. 余量与上限 */}
            <TabsContent value="remaining" className="space-y-4">
              <div className="space-y-3 rounded-lg border border-border bg-muted/15 p-3">
                <div className="text-xs font-semibold">
                  来源行剩余数量公式：Sum(plus) - Sum(minus) - 未回写关联占用
                </div>
                <TokenTagEditor
                  idPrefix="rem-plus"
                  label="正向来源槽/字段 (remaining.plus)"
                  values={config.remaining.plus}
                  suggestions={remainingSuggestions}
                  placeholder="输入数量槽或字段名后回车，如 plan"
                  onChange={(plus) =>
                    updateConfig({
                      remaining: { ...config.remaining, plus },
                    })
                  }
                />
                <TokenTagEditor
                  idPrefix="rem-minus"
                  label="扣减来源槽/字段 (remaining.minus)"
                  values={config.remaining.minus}
                  suggestions={remainingSuggestions}
                  placeholder="输入扣减槽/字段名后回车，如 done"
                  onChange={(minus) =>
                    updateConfig({
                      remaining: { ...config.remaining, minus },
                    })
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tr-pool">共享余量池标识 (pool)</Label>
                <Input
                  id="tr-pool"
                  aria-label="共享余量池标识"
                  className="font-mono text-xs"
                  value={config.pool ?? ''}
                  placeholder="可选，例如 so_shipment_pool；同池规则合并计算未回写占用并可共用 add 回写"
                  onChange={(e) =>
                    updateConfig({ pool: e.target.value || null })
                  }
                />
              </div>

              <div className="space-y-2 rounded-lg border border-border bg-muted/15 p-3">
                <div className="flex items-center justify-between">
                  <span className="text-xs font-semibold">
                    额外上限约束 (limits) · 取全部上限的最小值
                  </span>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-7 text-xs"
                    onClick={handleAddLimit}
                  >
                    <Plus className="h-3.5 w-3.5" />
                    添加上限约束
                  </Button>
                </div>

                {(config.limits ?? []).length === 0 ? (
                  <div className="py-4 text-center text-xs text-muted-foreground">
                    暂无额外上限约束。
                  </div>
                ) : (
                  <div className="space-y-2.5">
                    {(config.limits ?? []).map((lim, idx) => {
                      const limPageCfg = pageConfigByCode.get(lim.page);
                      const limDetails = getPageEndpointOptions(limPageCfg);
                      const limTokens = getEndpointNumericTokenOptions(
                        limPageCfg,
                        lim.detail,
                      );
                      return (
                        <div
                          key={idx}
                          className="space-y-2 rounded-md border border-border bg-background p-3"
                        >
                          <div className="flex items-center justify-between">
                            <span className="text-xs font-medium">
                              上限约束 #{idx + 1}
                            </span>
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 px-2 text-xs text-destructive"
                              onClick={() =>
                                updateConfig({
                                  limits: (config.limits ?? []).filter(
                                    (_, i) => i !== idx,
                                  ),
                                })
                              }
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                              移除
                            </Button>
                          </div>
                          <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                            <div className="space-y-1">
                              <Label className="text-[11px]">约束页面</Label>
                              <SimpleSelect
                                aria-label={`上限页面 ${idx + 1}`}
                                className="h-8 text-xs"
                                value={lim.page}
                                options={pageSelectOptions}
                                onValueChange={(pageCode) => {
                                  const next = [...(config.limits ?? [])];
                                  const nextCfg = pageConfigByCode.get(pageCode);
                                  next[idx] = {
                                    ...lim,
                                    page: pageCode,
                                    detail:
                                      nextCfg?.details?.[0]?.code ?? 'header',
                                  };
                                  updateConfig({ limits: next });
                                }}
                              />
                            </div>
                            <div className="space-y-1">
                              <Label className="text-[11px]">约束明细</Label>
                              <SimpleSelect
                                aria-label={`上限明细 ${idx + 1}`}
                                className="h-8 text-xs"
                                value={lim.detail}
                                options={
                                  limDetails.some((d) => d.value === lim.detail)
                                    ? limDetails
                                    : [
                                        ...limDetails,
                                        ...(lim.detail
                                          ? [{ label: lim.detail, value: lim.detail }]
                                          : []),
                                      ]
                                }
                                onValueChange={(detail) => {
                                  const next = [...(config.limits ?? [])];
                                  next[idx] = { ...lim, detail };
                                  updateConfig({ limits: next });
                                }}
                              />
                            </div>
                            <div className="space-y-1">
                              <Label className="text-[11px]">追溯路径 (via)</Label>
                              <ViaSelector
                                ariaLabel={`上限 ${idx + 1}`}
                                value={lim.via}
                                publishedPages={publishedPages}
                                onChange={(via) => {
                                  const next = [...(config.limits ?? [])];
                                  next[idx] = { ...lim, via };
                                  updateConfig({ limits: next });
                                }}
                              />
                            </div>
                          </div>
                          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                            <TokenTagEditor
                              idPrefix={`lim-${idx}-plus`}
                              label="上限加项 (plus)"
                              values={lim.plus}
                              suggestions={limTokens}
                              placeholder="槽位或字段"
                              onChange={(plus) => {
                                const next = [...(config.limits ?? [])];
                                next[idx] = { ...lim, plus };
                                updateConfig({ limits: next });
                              }}
                            />
                            <TokenTagEditor
                              idPrefix={`lim-${idx}-minus`}
                              label="上限减项 (minus)"
                              values={lim.minus}
                              suggestions={limTokens}
                              placeholder="槽位或字段"
                              onChange={(minus) => {
                                const next = [...(config.limits ?? [])];
                                next[idx] = { ...lim, minus };
                                updateConfig({ limits: next });
                              }}
                            />
                          </div>
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>
            </TabsContent>

            {/* 3. 触发与条件 */}
            <TabsContent value="trigger" className="space-y-4">
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label className="text-xs">触发模式 (trigger.mode)</Label>
                  <SimpleSelect
                    aria-label="触发模式"
                    className="h-9 text-xs"
                    value={config.trigger.mode}
                    options={Object.entries(TRANSITION_TRIGGER_MODE_LABELS).map(
                      ([value, label]) => ({
                        value,
                        label: `${label} (${value})`,
                      }),
                    )}
                    onValueChange={(val) => {
                      const mode = val as TransitionTriggerMode;
                      updateConfig({
                        trigger: {
                          mode,
                          ...(mode === 'autoPush'
                            ? { on: config.trigger.on ?? 'audited' }
                            : {}),
                          ...(mode === 'schedule'
                            ? {
                                dateField: config.trigger.dateField ?? '',
                                afterDays: config.trigger.afterDays ?? 0,
                              }
                            : {}),
                        },
                      });
                    }}
                  />
                </div>

                <div className="space-y-1.5">
                  <Label className="text-xs">来源要求状态 (requireSourceStatus)</Label>
                  <SimpleSelect
                    aria-label="来源要求状态"
                    className="h-9 text-xs"
                    value={config.requireSourceStatus}
                    options={[
                      { label: '已确认 (confirmed)', value: 'confirmed' },
                      { label: '已审核 (audited)', value: 'audited' },
                    ]}
                    onValueChange={(val) =>
                      updateConfig({
                        requireSourceStatus: val as TransitionSourceStatus,
                      })
                    }
                  />
                </div>
              </div>

              {config.trigger.mode === 'autoPush' ? (
                <div className="space-y-1.5 rounded-lg border border-border bg-muted/15 p-3">
                  <Label className="text-xs">自动推单时机 (trigger.on)</Label>
                  <SimpleSelect
                    aria-label="自动推单时机"
                    className="h-8 w-64 text-xs"
                    value={config.trigger.on ?? 'audited'}
                    options={[
                      { label: '确认时触发 (confirmed)', value: 'confirmed' },
                      { label: '审核时触发 (audited)', value: 'audited' },
                    ]}
                    onValueChange={(val) =>
                      updateConfig({
                        trigger: {
                          ...config.trigger,
                          on: val as TransitionTriggerOn,
                        },
                      })
                    }
                  />
                </div>
              ) : null}

              {config.trigger.mode === 'schedule' ? (
                <div className="grid grid-cols-1 gap-3 rounded-lg border border-border bg-muted/15 p-3 sm:grid-cols-2">
                  <div className="space-y-1">
                    <Label className="text-xs">计时日期字段 (dateField)</Label>
                    <div className="flex gap-1.5">
                      {scheduleDateFieldOptions.length > 0 ? (
                        <SimpleSelect
                          aria-label="计时日期字段选择"
                          className="h-8 flex-1 text-xs"
                          value={
                            scheduleDateFieldOptions.some(
                              (o) => o.value === config.trigger.dateField,
                            )
                              ? (config.trigger.dateField ?? '')
                              : ''
                          }
                          placeholder="选日期字段"
                          options={scheduleDateFieldOptions}
                          onValueChange={(dateField) =>
                            updateConfig({
                              trigger: { ...config.trigger, dateField },
                            })
                          }
                        />
                      ) : null}
                      <Input
                        aria-label="计时日期字段"
                        className="h-8 flex-1 text-xs font-mono"
                        value={config.trigger.dateField ?? ''}
                        placeholder="如 due_date"
                        onChange={(e) =>
                          updateConfig({
                            trigger: {
                              ...config.trigger,
                              dateField: e.target.value,
                            },
                          })
                        }
                      />
                    </div>
                  </div>
                  <div className="space-y-1">
                    <Label htmlFor="tr-after-days" className="text-xs">
                      延迟天数阈值 (afterDays)
                    </Label>
                    <Input
                      id="tr-after-days"
                      aria-label="延迟天数阈值"
                      type="number"
                      min={0}
                      className="h-8 text-xs"
                      value={config.trigger.afterDays ?? 0}
                      onChange={(e) =>
                        updateConfig({
                          trigger: {
                            ...config.trigger,
                            afterDays: Math.max(0, Number(e.target.value) || 0),
                          },
                        })
                      }
                    />
                  </div>
                </div>
              ) : null}

              <div className="space-y-1.5">
                <Label className="text-xs">
                  触发/可选来源过滤条件 (condition · JSON Logic)
                </Label>
                <JsonLogicEditor
                  idPrefix="transition-cond"
                  mode="condition"
                  value={config.condition ?? undefined}
                  scope={
                    primarySource.detail && primarySource.detail !== 'header'
                      ? { detail: primarySource.detail }
                      : 'header'
                  }
                  headerFields={primarySourceConfig?.header?.fields ?? []}
                  details={primarySourceConfig?.details ?? []}
                  statusFields={primarySourceConfig?.statusFields ?? []}
                  allowClear
                  onChange={(next) => updateConfig({ condition: next ?? null })}
                />
              </div>
            </TabsContent>

            {/* 4. 映射与策略 */}
            <TabsContent value="mapping" className="space-y-4">
              <FieldMapEditor
                title="单头字段映射 (fieldMap.head)"
                idPrefix="fm-head"
                map={config.fieldMap.head}
                targetFields={targetHeaderFieldOptions}
                sourceFields={sourceHeaderFieldOptions}
                onChange={(head) =>
                  updateConfig({
                    fieldMap: { ...config.fieldMap, head },
                  })
                }
              />

              <FieldMapEditor
                title="明细行字段映射 (fieldMap.line)"
                idPrefix="fm-line"
                map={config.fieldMap.line}
                targetFields={targetLineFieldOptions}
                sourceFields={sourceLineFieldOptions}
                onChange={(line) =>
                  updateConfig({
                    fieldMap: { ...config.fieldMap, line },
                  })
                }
              />

              {/* 缺失补齐优先级链 */}
              <div className="space-y-2 rounded-lg border border-border bg-muted/15 p-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="text-xs font-semibold">
                    缺失字段自动补齐链 (fill)
                  </span>
                  <div className="flex items-center gap-1.5">
                    <Input
                      aria-label="新增补齐字段编码"
                      className="h-7 w-40 text-xs font-mono"
                      value={newFillField}
                      placeholder="字段编码，如 warehouse_id"
                      onChange={(e) => setNewFillField(e.target.value)}
                    />
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-7 px-2 text-xs"
                      onClick={() => {
                        const key = newFillField.trim();
                        if (!key) return;
                        const current = config.fill ?? {};
                        if (key in current) return;
                        updateConfig({
                          fill: {
                            ...current,
                            [key]: ['source', 'sceneDefault', 'targetDefault'],
                          },
                        });
                        setNewFillField('');
                      }}
                    >
                      <Plus className="h-3 w-3" />
                      添加字段
                    </Button>
                  </div>
                </div>
                {!config.fill || Object.keys(config.fill).length === 0 ? (
                  <div className="py-2 text-center text-xs text-muted-foreground">
                    未配置补齐优先级链。
                  </div>
                ) : (
                  <div className="space-y-2">
                    {Object.entries(config.fill).map(([fieldKey, chain]) => (
                      <div
                        key={fieldKey}
                        className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-background p-2"
                      >
                        <div className="flex flex-wrap items-center gap-1.5">
                          <span className="font-mono text-xs font-semibold">
                            {fieldKey}
                          </span>
                          <span className="text-xs text-muted-foreground">:</span>
                          {chain.map((src, idx) => (
                            <Badge
                              key={`${src}-${idx}`}
                              variant="outline"
                              className="gap-1 text-[11px]"
                            >
                              {idx + 1}. {TRANSITION_FILL_SOURCE_LABELS[src as TransitionFillSource] ?? src}
                              <button
                                type="button"
                                className="cursor-pointer hover:text-destructive"
                                onClick={() => {
                                  const nextChain = chain.filter((_, i) => i !== idx);
                                  const nextFill = { ...(config.fill ?? {}) };
                                  if (nextChain.length === 0) {
                                    delete nextFill[fieldKey];
                                  } else {
                                    nextFill[fieldKey] = nextChain;
                                  }
                                  updateConfig({ fill: nextFill });
                                }}
                              >
                                <X className="h-3 w-3" />
                              </button>
                            </Badge>
                          ))}
                          <SimpleSelect
                            aria-label={`为 ${fieldKey} 追加补齐来源`}
                            className="h-7 w-40 text-xs"
                            value=""
                            placeholder="+ 追加优先级"
                            options={FILL_SOURCE_OPTIONS.filter(
                              (opt) => !chain.includes(opt),
                            ).map((opt) => ({
                              value: opt,
                              label: TRANSITION_FILL_SOURCE_LABELS[opt],
                            }))}
                            onValueChange={(val) => {
                              if (!val) return;
                              updateConfig({
                                fill: {
                                  ...(config.fill ?? {}),
                                  [fieldKey]: [...chain, val],
                                },
                              });
                            }}
                          />
                        </div>
                        <Button
                          type="button"
                          variant="ghost"
                          size="icon"
                          className="h-7 w-7 text-muted-foreground hover:text-destructive"
                          onClick={() => {
                            const nextFill = { ...(config.fill ?? {}) };
                            delete nextFill[fieldKey];
                            updateConfig({ fill: nextFill });
                          }}
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                        </Button>
                      </div>
                    ))}
                  </div>
                )}
              </div>

              {/* 生单状态、失败策略、超额策略 */}
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                <div className="space-y-1.5">
                  <Label className="text-xs">目标单初始状态 (targetStatus)</Label>
                  <SimpleSelect
                    aria-label="目标单初始状态"
                    className="h-9 text-xs"
                    value={config.targetStatus}
                    options={[
                      { label: '草稿 / 待确认 (draft)', value: 'draft' },
                      { label: '已确认 (confirmed)', value: 'confirmed' },
                      { label: '已审核 (audited)', value: 'audited' },
                    ]}
                    onValueChange={(val) =>
                      updateConfig({
                        targetStatus: val as TransitionTargetStatus,
                      })
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label className="text-xs">信息不齐处理策略 (onIncomplete)</Label>
                  <SimpleSelect
                    aria-label="信息不齐处理策略"
                    className="h-9 text-xs"
                    value={config.onIncomplete}
                    options={[
                      { label: '直接阻断失败 (fail)', value: 'fail' },
                      {
                        label: '存为草稿并派发待办 (draftWithTask)',
                        value: 'draftWithTask',
                      },
                    ]}
                    onValueChange={(val) =>
                      updateConfig({
                        onIncomplete: val as TransitionOnIncomplete,
                      })
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label className="text-xs">超额控制策略 (overLimit.mode)</Label>
                  <SimpleSelect
                    aria-label="超额控制策略"
                    className="h-9 text-xs"
                    value={config.overLimit.mode}
                    options={Object.entries(TRANSITION_OVER_LIMIT_LABELS).map(
                      ([value, label]) => ({
                        value,
                        label: `${label} (${value})`,
                      }),
                    )}
                    onValueChange={(val) => {
                      const mode = val as TransitionOverLimitMode;
                      updateConfig({
                        overLimit: {
                          mode,
                          percent:
                            mode === 'allowPercent'
                              ? (config.overLimit.percent ?? 10)
                              : null,
                          toPage:
                            mode === 'split'
                              ? (config.overLimit.toPage ??
                                publishedPages[0]?.code ??
                                '')
                              : null,
                        },
                      });
                    }}
                  />
                </div>
              </div>

              {config.onIncomplete === 'draftWithTask' ? (
                <div className="grid grid-cols-1 gap-3 rounded-lg border border-border bg-muted/15 p-3 sm:grid-cols-2">
                  <div className="space-y-1">
                    <Label className="text-xs">待办默认指派角色</Label>
                    {(rolesQuery.data ?? []).length > 0 ? (
                      <SimpleSelect
                        aria-label="待办指派角色"
                        className="h-8 text-xs"
                        allowClear
                        clearLabel="不指定角色"
                        value={config.taskAssigneeRoleId ?? ''}
                        options={(rolesQuery.data ?? []).map((r) => ({
                          label: `${r.name} (${r.code})`,
                          value: r.id,
                        }))}
                        onValueChange={(val) =>
                          updateConfig({ taskAssigneeRoleId: val || null })
                        }
                      />
                    ) : (
                      <Input
                        aria-label="待办指派角色ID"
                        className="h-8 text-xs font-mono"
                        value={config.taskAssigneeRoleId ?? ''}
                        placeholder="输入角色雪花 ID"
                        onChange={(e) =>
                          updateConfig({
                            taskAssigneeRoleId: e.target.value || null,
                          })
                        }
                      />
                    )}
                  </div>
                  <div className="space-y-1">
                    <Label className="text-xs">待办默认指派用户</Label>
                    {(usersQuery.data?.items ?? []).length > 0 ? (
                      <SimpleSelect
                        aria-label="待办指派用户"
                        className="h-8 text-xs"
                        allowClear
                        clearLabel="不指定用户"
                        value={config.taskAssigneeUserId ?? ''}
                        options={(usersQuery.data?.items ?? []).map((u) => ({
                          label: `${u.name} (${u.account})`,
                          value: u.id,
                        }))}
                        onValueChange={(val) =>
                          updateConfig({ taskAssigneeUserId: val || null })
                        }
                      />
                    ) : (
                      <Input
                        aria-label="待办指派用户ID"
                        className="h-8 text-xs font-mono"
                        value={config.taskAssigneeUserId ?? ''}
                        placeholder="输入用户雪花 ID"
                        onChange={(e) =>
                          updateConfig({
                            taskAssigneeUserId: e.target.value || null,
                          })
                        }
                      />
                    )}
                  </div>
                </div>
              ) : null}

              {config.overLimit.mode === 'allowPercent' ? (
                <div className="grid grid-cols-1 gap-3 rounded-lg border border-border bg-muted/15 p-3 sm:grid-cols-2">
                  <div className="space-y-1">
                    <Label className="text-xs">超额百分比来源</Label>
                    <SimpleSelect
                      aria-label="超额百分比来源"
                      className="h-8 text-xs"
                      value={overLimitPercentMode}
                      options={[
                        { label: '固定百分比 (%)', value: 'number' },
                        { label: '系统参数引用 ({ param })', value: 'param' },
                      ]}
                      onValueChange={(mode) =>
                        updateConfig({
                          overLimit: {
                            ...config.overLimit,
                            percent: mode === 'param' ? { param: '' } : 10,
                          },
                        })
                      }
                    />
                  </div>
                  <div className="space-y-1">
                    <Label className="text-xs">
                      {overLimitPercentMode === 'param' ? '参数键名' : '允许超额 (%)'}
                    </Label>
                    {overLimitPercentMode === 'param' ? (
                      <Input
                        aria-label="超额参数键名"
                        className="h-8 text-xs font-mono"
                        value={
                          typeof config.overLimit.percent === 'object' &&
                          config.overLimit.percent
                            ? config.overLimit.percent.param
                            : ''
                        }
                        placeholder="如 lc.over_limit_percent"
                        onChange={(e) =>
                          updateConfig({
                            overLimit: {
                              ...config.overLimit,
                              percent: { param: e.target.value },
                            },
                          })
                        }
                      />
                    ) : (
                      <Input
                        aria-label="允许超额百分比"
                        type="number"
                        min={0}
                        step="0.1"
                        className="h-8 text-xs"
                        value={
                          typeof config.overLimit.percent === 'number'
                            ? config.overLimit.percent
                            : 0
                        }
                        onChange={(e) =>
                          updateConfig({
                            overLimit: {
                              ...config.overLimit,
                              percent: Number(e.target.value) || 0,
                            },
                          })
                        }
                      />
                    )}
                  </div>
                </div>
              ) : null}

              {config.overLimit.mode === 'split' ? (
                <div className="space-y-1 rounded-lg border border-border bg-muted/15 p-3">
                  <Label className="text-xs">超额拆单目标页面 (overLimit.toPage)</Label>
                  {pageSelectOptions.length > 0 ? (
                    <SimpleSelect
                      aria-label="超额拆单目标页面"
                      className="h-8 text-xs"
                      value={config.overLimit.toPage ?? ''}
                      options={pageSelectOptions}
                      onValueChange={(toPage) =>
                        updateConfig({
                          overLimit: { ...config.overLimit, toPage },
                        })
                      }
                    />
                  ) : (
                    <Input
                      aria-label="超额拆单目标页面"
                      className="h-8 text-xs font-mono"
                      value={config.overLimit.toPage ?? ''}
                      onChange={(e) =>
                        updateConfig({
                          overLimit: { ...config.overLimit, toPage: e.target.value },
                        })
                      }
                    />
                  )}
                </div>
              ) : null}

              {/* 控制开关 */}
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="flex items-center justify-between rounded-lg border border-border px-3 py-2">
                  <div>
                    <div className="text-xs font-medium">允许特批超额放行</div>
                    <div className="text-[11px] text-muted-foreground">
                      overrideWithReason：需填写超额原因
                    </div>
                  </div>
                  <Switch
                    aria-label="允许特批超额放行"
                    checked={config.overrideWithReason}
                    onCheckedChange={(overrideWithReason) =>
                      updateConfig({ overrideWithReason })
                    }
                  />
                </div>
                <div className="flex items-center justify-between rounded-lg border border-border px-3 py-2">
                  <div>
                    <div className="text-xs font-medium">目标单必须关联来源</div>
                    <div className="text-[11px] text-muted-foreground">
                      sourceRequired：无来源时标记 no_source=1
                    </div>
                  </div>
                  <Switch
                    aria-label="目标单必须关联来源"
                    checked={config.sourceRequired}
                    onCheckedChange={(sourceRequired) =>
                      updateConfig({ sourceRequired })
                    }
                  />
                </div>
                <div className="flex items-center justify-between rounded-lg border border-border px-3 py-2">
                  <div>
                    <div className="text-xs font-medium">重复触发替代旧目标单</div>
                    <div className="text-[11px] text-muted-foreground">
                      supersede：再次生成时标记旧单据被替代
                    </div>
                  </div>
                  <Switch
                    aria-label="重复触发替代旧目标单"
                    checked={config.supersede}
                    onCheckedChange={(supersede) => updateConfig({ supersede })}
                  />
                </div>
                <div className="space-y-1 rounded-lg border border-border px-3 py-2">
                  <Label htmlFor="tr-max-times" className="text-xs">
                    单行最大触发次数 (maxTimes · 自环必填)
                  </Label>
                  <Input
                    id="tr-max-times"
                    aria-label="最大触发次数"
                    type="number"
                    min={1}
                    className="h-7 text-xs"
                    value={config.maxTimes ?? ''}
                    placeholder="留空表示不限制"
                    onChange={(e) => {
                      const raw = e.target.value.trim();
                      updateConfig({
                        maxTimes: raw === '' ? null : Math.max(1, Number(raw) || 1),
                      });
                    }}
                  />
                </div>
              </div>
            </TabsContent>

            {/* 5. 回写规则 */}
            <TabsContent value="writebacks" className="space-y-4">
              <div className="flex items-center justify-between">
                <p className="text-xs text-muted-foreground">
                  目标单到达指定状态时自动回写上游字段（反审核/关闭时自动反向冲回）。同字段仅允许唯一写入方（同 Pool + add 除外）。
                </p>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={handleAddWriteback}
                >
                  <Plus className="h-3.5 w-3.5" />
                  添加回写规则
                </Button>
              </div>

              {config.writebacks.length === 0 ? (
                <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
                  暂无回写规则。
                </div>
              ) : (
                <div className="space-y-3">
                  {config.writebacks.map((wb, idx) => {
                    const wbPageCfg = pageConfigByCode.get(wb.page);
                    const wbDetailOpts = getPageEndpointOptions(wbPageCfg);
                    const wbFieldOpts = getEndpointFields(wbPageCfg, wb.detail).map(
                      (f) => ({
                        label: `${f.label || f.code} (${f.code})`,
                        value: f.code,
                      }),
                    );
                    const updateWb = (patch: Partial<TransitionWritebackSpec>) => {
                      const next = [...config.writebacks];
                      next[idx] = { ...wb, ...patch };
                      updateConfig({ writebacks: next });
                    };
                    return (
                      <div
                        key={idx}
                        className="space-y-2.5 rounded-lg border border-border bg-muted/15 p-3"
                      >
                        <div className="flex items-center justify-between">
                          <span className="text-xs font-semibold">
                            回写 #{idx + 1}
                          </span>
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            className="h-7 px-2 text-xs text-destructive"
                            onClick={() =>
                              updateConfig({
                                writebacks: config.writebacks.filter(
                                  (_, i) => i !== idx,
                                ),
                              })
                            }
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                            删除
                          </Button>
                        </div>

                        <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                          <div className="space-y-1">
                            <Label className="text-[11px]">回写页面 (page)</Label>
                            <SimpleSelect
                              aria-label={`回写页面 ${idx + 1}`}
                              className="h-8 text-xs"
                              value={wb.page}
                              options={pageSelectOptions}
                              onValueChange={(pageCode) => {
                                const nextCfg = pageConfigByCode.get(pageCode);
                                const nextDetail =
                                  nextCfg?.details?.[0]?.code ?? 'header';
                                const nextFields = getEndpointFields(
                                  nextCfg,
                                  nextDetail,
                                );
                                updateWb({
                                  page: pageCode,
                                  detail: nextDetail,
                                  field: nextFields[0]?.code ?? '',
                                });
                              }}
                            />
                          </div>

                          <div className="space-y-1">
                            <Label className="text-[11px]">回写明细 (detail)</Label>
                            <SimpleSelect
                              aria-label={`回写明细 ${idx + 1}`}
                              className="h-8 text-xs"
                              value={wb.detail}
                              options={
                                wbDetailOpts.some((d) => d.value === wb.detail)
                                  ? wbDetailOpts
                                  : [
                                      ...wbDetailOpts,
                                      ...(wb.detail
                                        ? [{ label: wb.detail, value: wb.detail }]
                                        : []),
                                    ]
                              }
                              onValueChange={(detail) => {
                                const nextFields = getEndpointFields(
                                  wbPageCfg,
                                  detail,
                                );
                                updateWb({
                                  detail,
                                  field: nextFields[0]?.code ?? '',
                                });
                              }}
                            />
                          </div>

                          <div className="space-y-1">
                            <Label className="text-[11px]">目标字段 (field)</Label>
                            {wbFieldOpts.length > 0 ? (
                              <SimpleSelect
                                aria-label={`回写字段 ${idx + 1}`}
                                className="h-8 text-xs"
                                value={
                                  wbFieldOpts.some((f) => f.value === wb.field)
                                    ? wb.field
                                    : ''
                                }
                                placeholder="选择字段"
                                options={wbFieldOpts}
                                onValueChange={(field) => updateWb({ field })}
                              />
                            ) : (
                              <Input
                                aria-label={`回写字段 ${idx + 1}`}
                                className="h-8 text-xs font-mono"
                                value={wb.field}
                                placeholder="字段编码"
                                onChange={(e) => updateWb({ field: e.target.value })}
                              />
                            )}
                          </div>
                        </div>

                        <div className="grid grid-cols-1 gap-2 sm:grid-cols-4">
                          <div className="sm:col-span-2 space-y-1">
                            <Label className="text-[11px]">追溯路径 (via)</Label>
                            <ViaSelector
                              ariaLabel={`回写 ${idx + 1}`}
                              value={wb.via}
                              publishedPages={publishedPages}
                              onChange={(via) => updateWb({ via })}
                            />
                          </div>

                          <div className="space-y-1">
                            <Label className="text-[11px]">回写操作 (op)</Label>
                            <SimpleSelect
                              aria-label={`回写操作 ${idx + 1}`}
                              className="h-8 text-xs"
                              value={wb.op}
                              options={Object.entries(
                                TRANSITION_WRITEBACK_OP_LABELS,
                              ).map(([value, label]) => ({ value, label }))}
                              onValueChange={(val) =>
                                updateWb({ op: val as TransitionWritebackOp })
                              }
                            />
                          </div>

                          <div className="space-y-1">
                            <Label className="text-[11px]">触发时机 (on)</Label>
                            <SimpleSelect
                              aria-label={`回写时机 ${idx + 1}`}
                              className="h-8 text-xs"
                              value={wb.on}
                              options={Object.entries(
                                TRANSITION_WRITEBACK_ON_LABELS,
                              ).map(([value, label]) => ({ value, label }))}
                              onValueChange={(val) =>
                                updateWb({ on: val as TransitionWritebackOn })
                              }
                            />
                          </div>
                        </div>

                        <div className="space-y-1">
                          <Label className="text-[11px]">
                            来源目标单数量槽/字段 (from)
                          </Label>
                          <Input
                            aria-label={`回写来源槽 ${idx + 1}`}
                            className="h-8 text-xs font-mono"
                            value={wb.from}
                            placeholder="例如 plan 或 ok"
                            onChange={(e) => updateWb({ from: e.target.value })}
                          />
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}

              {/* 高级 JSON 实时预览 */}
              <div className="space-y-1">
                <Label className="text-xs text-muted-foreground">
                  规则配置 JSON 预览（只读）
                </Label>
                <Textarea
                  readOnly
                  rows={5}
                  className="font-mono text-[11px] bg-muted/30"
                  value={JSON.stringify(config, null, 2)}
                />
              </div>
            </TabsContent>
          </Tabs>

          <SheetFooter className="border-t border-border pt-4">
            <Button
              type="button"
              variant="outline"
              onClick={() => onOpenChange(false)}
            >
              取消
            </Button>
            <Button type="submit" disabled={saveMutation.isPending}>
              {saveMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              {editingRule ? '保存修改' : '确认创建'}
            </Button>
          </SheetFooter>
        </form>
  );
}
