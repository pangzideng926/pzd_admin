import { useMemo, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ChevronDown, Search } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from '@/components/ui/popover';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import type { DataSourceRef, Field } from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeOptionItem,
  type RuntimeOptionsRequest,
} from '../api';
import { resolveSqlSourceParams } from './runtimeUtils';

export interface FieldControlProps {
  field: Field;
  value: unknown;
  readOnly?: boolean;
  isNew?: boolean;
  compact?: boolean;
  id?: string;
  ariaLabel?: string;
  /** 当前表单值上下文（用于 SQL 数据源动态参数解析） */
  formValues?: Record<string, unknown>;
  onChange: (value: unknown, matchedOption?: RuntimeOptionItem) => void;
  onKeyDown?: (e: KeyboardEvent<HTMLElement>) => void;
}

/** 查询数据源选项（统一调用 POST /lc/options，SQL 数据源自动解析动态参数） */
function useSourceOptions(
  source: DataSourceRef | undefined,
  keyword = '',
  enabled = true,
  formValues?: Record<string, unknown>,
) {
  const serialized = useMemo(() => (source ? JSON.stringify(source) : ''), [source]);
  const sqlParams = useMemo(() => {
    if (source?.type !== 'sql' || !source.params) {
      return undefined;
    }
    return resolveSqlSourceParams(source.params, formValues);
  }, [source, formValues]);
  const serializedParams = useMemo(
    () => (sqlParams ? JSON.stringify(sqlParams) : ''),
    [sqlParams],
  );

  return useQuery({
    queryKey: ['lowcode-runtime', 'options', serialized, keyword, serializedParams],
    enabled: Boolean(source) && enabled,
    staleTime: 60 * 1000,
    queryFn: () => {
      const req: RuntimeOptionsRequest & { params?: Record<string, unknown> } = {
        source: source!,
        keyword: keyword.trim() || undefined,
        page: 1,
        pageSize: 50,
        ...(sqlParams ? { params: sqlParams } : {}),
      };
      return lowcodeRuntimeApi.queryOptions(req as RuntimeOptionsRequest);
    },
  });
}

function LookupControl({
  field,
  value,
  readOnly,
  compact,
  id,
  ariaLabel,
  formValues,
  onChange,
  onKeyDown,
}: FieldControlProps) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState('');
  const optionsQuery = useSourceOptions(
    field.source,
    search,
    Boolean(field.source),
    formValues,
  );
  const items = optionsQuery.data?.items ?? [];

  const strValue =
    value !== undefined && value !== null ? String(value) : '';
  const selectedItem = items.find((item) => item.value === strValue);

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          id={id}
          type="button"
          role="combobox"
          aria-expanded={open}
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          onKeyDown={onKeyDown}
          className={cn(
            'flex w-full cursor-pointer items-center justify-between gap-2 rounded-md border border-input bg-background px-2.5 text-left text-sm shadow-xs transition-colors hover:bg-muted/30 focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50',
            compact ? 'h-8 text-xs' : 'h-9',
          )}
        >
          <span className={cn('truncate', !strValue && 'text-muted-foreground')}>
            {selectedItem ? selectedItem.label : strValue || `请选择${field.label}`}
          </span>
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72 p-2">
        <div className="space-y-2">
          <div className="relative">
            <Search className="pointer-events-none absolute top-1/2 left-2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label={`搜索${field.label}`}
              placeholder="输入关键字搜索..."
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              className="h-7 pl-7 text-xs"
            />
          </div>
          <div className="max-h-52 space-y-0.5 overflow-y-auto">
            {optionsQuery.isLoading ? (
              <div className="py-4 text-center text-xs text-muted-foreground">
                正在查询...
              </div>
            ) : items.length === 0 ? (
              <div className="py-4 text-center text-xs text-muted-foreground">
                暂无匹配选项
              </div>
            ) : (
              items.map((opt) => {
                const selected = opt.value === strValue;
                return (
                  <button
                    key={opt.value}
                    type="button"
                    role="option"
                    aria-selected={selected}
                    onClick={() => {
                      const nextVal =
                        field.dataType === 'int' && /^\d+$/.test(opt.value)
                          ? Number(opt.value)
                          : opt.value;
                      onChange(nextVal, opt);
                      setOpen(false);
                    }}
                    className={cn(
                      'flex w-full cursor-pointer items-center justify-between rounded px-2 py-1.5 text-left text-xs transition-colors',
                      selected
                        ? 'bg-primary/10 font-medium text-primary'
                        : 'hover:bg-muted',
                    )}
                  >
                    <span className="truncate">{opt.label}</span>
                    <span className="ml-2 font-mono text-[10px] text-muted-foreground">
                      {opt.value}
                    </span>
                  </button>
                );
              })
            )}
          </div>
          {strValue ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-6 w-full text-xs"
              onClick={() => {
                onChange(null);
                setOpen(false);
              }}
            >
              清空选择
            </Button>
          ) : null}
        </div>
      </PopoverContent>
    </Popover>
  );
}

function MultiSelectControl({
  field,
  value,
  readOnly,
  compact,
  id,
  ariaLabel,
  formValues,
  onChange,
  onKeyDown,
}: FieldControlProps) {
  const [open, setOpen] = useState(false);
  const optionsQuery = useSourceOptions(
    field.source,
    '',
    Boolean(field.source),
    formValues,
  );
  const items = optionsQuery.data?.items ?? [];

  const selectedValues = Array.isArray(value)
    ? value.map((v) => String(v))
    : [];
  const selectedLabels = selectedValues.map(
    (v) => items.find((opt) => opt.value === v)?.label ?? v,
  );

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          id={id}
          type="button"
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          onKeyDown={onKeyDown}
          className={cn(
            'flex w-full cursor-pointer items-center justify-between gap-2 rounded-md border border-input bg-background px-2.5 text-left text-sm shadow-xs transition-colors hover:bg-muted/30 focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50',
            compact ? 'h-8 text-xs' : 'h-9',
          )}
        >
          <span
            className={cn(
              'truncate',
              selectedLabels.length === 0 && 'text-muted-foreground',
            )}
          >
            {selectedLabels.length > 0
              ? selectedLabels.join('、')
              : `请选择${field.label}`}
          </span>
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-64 p-2">
        <div className="max-h-52 space-y-1 overflow-y-auto">
          {items.length === 0 ? (
            <div className="py-4 text-center text-xs text-muted-foreground">
              暂无可选项
            </div>
          ) : (
            items.map((opt) => {
              const checked = selectedValues.includes(opt.value);
              return (
                <label
                  key={opt.value}
                  className="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-xs hover:bg-muted"
                >
                  <Checkbox
                    checked={checked}
                    onCheckedChange={(nextChecked) => {
                      const nextSet = new Set(selectedValues);
                      if (nextChecked === true) {
                        nextSet.add(opt.value);
                      } else {
                        nextSet.delete(opt.value);
                      }
                      onChange(Array.from(nextSet), opt);
                    }}
                  />
                  <span>{opt.label}</span>
                </label>
              );
            })
          )}
        </div>
      </PopoverContent>
    </Popover>
  );
}

function SelectOrRadioControl(props: FieldControlProps) {
  const {
    field,
    value,
    readOnly,
    compact,
    id,
    ariaLabel,
    formValues,
    onChange,
    onKeyDown,
  } = props;
  const optionsQuery = useSourceOptions(
    field.source,
    '',
    Boolean(field.source),
    formValues,
  );
  const items = optionsQuery.data?.items ?? [];
  const strValue =
    value !== undefined && value !== null ? String(value) : '';

  if (field.control === 'radio' && !compact) {
    return (
      <RadioGroup
        value={strValue}
        disabled={readOnly}
        onValueChange={(nextVal) => {
          const matched = items.find((i) => i.value === nextVal);
          const typedVal =
            field.dataType === 'int' && /^\d+$/.test(nextVal)
              ? Number(nextVal)
              : nextVal;
          onChange(typedVal, matched);
        }}
        className="flex flex-wrap gap-3 pt-1"
      >
        {items.map((opt) => {
          const itemId = `${id ?? field.code}-${opt.value}`;
          return (
            <label
              key={opt.value}
              htmlFor={itemId}
              className="inline-flex cursor-pointer items-center gap-1.5 text-sm"
            >
              <RadioGroupItem id={itemId} value={opt.value} />
              <span>{opt.label}</span>
            </label>
          );
        })}
      </RadioGroup>
    );
  }

  return (
    <div onKeyDown={onKeyDown}>
      <SimpleSelect
        id={id}
        aria-label={ariaLabel ?? field.label}
        disabled={readOnly}
        allowClear
        clearLabel={`请选择${field.label}`}
        placeholder={`请选择${field.label}`}
        value={strValue}
        className={compact ? 'h-8 text-xs' : undefined}
        onValueChange={(nextVal) => {
          if (!nextVal) {
            onChange(null);
            return;
          }
          const matched = items.find((i) => i.value === nextVal);
          const typedVal =
            field.dataType === 'int' && /^\d+$/.test(nextVal)
              ? Number(nextVal)
              : nextVal;
          onChange(typedVal, matched);
        }}
        options={items.map((opt) => ({
          label: opt.label,
          value: opt.value,
        }))}
      />
    </div>
  );
}

/** 通用字段运行时控件（支持全部 15 种控件与数据源自动带出） */
export function FieldControl(props: FieldControlProps) {
  const {
    field,
    value,
    readOnly = false,
    isNew = false,
    compact = false,
    id,
    ariaLabel,
    onChange,
    onKeyDown,
  } = props;

  const commonClass = compact ? 'h-8 text-xs' : undefined;

  switch (field.control) {
    case 'serial':
      return (
        <Input
          id={id}
          aria-label={ariaLabel ?? field.label}
          readOnly
          disabled
          value={
            isNew || value === undefined || value === null || value === ''
              ? '保存后自动生成'
              : String(value)
          }
          className={cn(commonClass, 'bg-muted/40 text-muted-foreground')}
          onKeyDown={onKeyDown}
        />
      );

    case 'currentUser':
    case 'currentOrg':
      return (
        <Input
          id={id}
          aria-label={ariaLabel ?? field.label}
          readOnly
          disabled
          value={
            value !== undefined && value !== null && value !== ''
              ? String(value)
              : isNew
                ? '保存时自动填充'
                : '-'
          }
          className={cn(commonClass, 'bg-muted/40 text-muted-foreground')}
          onKeyDown={onKeyDown}
        />
      );

    case 'textarea':
      return (
        <Textarea
          id={id}
          aria-label={ariaLabel ?? field.label}
          rows={compact ? 1 : 3}
          disabled={readOnly}
          placeholder={`请输入${field.label}`}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={compact ? 'min-h-8 py-1 text-xs' : undefined}
          onChange={(e) => onChange(e.target.value)}
          onKeyDown={onKeyDown}
        />
      );

    case 'int':
      return (
        <Input
          id={id}
          type="number"
          step="1"
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          placeholder={`请输入${field.label}`}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={commonClass}
          onChange={(e) =>
            onChange(e.target.value === '' ? null : Number.parseInt(e.target.value, 10))
          }
          onKeyDown={onKeyDown}
        />
      );

    case 'decimal':
    case 'money': {
      const step =
        field.scale && field.scale > 0
          ? `0.${'0'.repeat(Math.max(0, field.scale - 1))}1`
          : '0.01';
      return (
        <Input
          id={id}
          type="number"
          step={step}
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          placeholder={`请输入${field.label}`}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={cn(commonClass, 'tabular-nums')}
          onChange={(e) =>
            onChange(e.target.value === '' ? null : Number(e.target.value))
          }
          onKeyDown={onKeyDown}
        />
      );
    }

    case 'date':
      return (
        <Input
          id={id}
          type="date"
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={commonClass}
          onChange={(e) => onChange(e.target.value || null)}
          onKeyDown={onKeyDown}
        />
      );

    case 'datetime':
      return (
        <Input
          id={id}
          type="datetime-local"
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={commonClass}
          onChange={(e) => onChange(e.target.value || null)}
          onKeyDown={onKeyDown}
        />
      );

    case 'switch':
      return (
        <div className="flex h-8 items-center">
          <Switch
            id={id}
            aria-label={ariaLabel ?? field.label}
            disabled={readOnly}
            checked={Boolean(value)}
            onCheckedChange={(checked) => onChange(checked)}
            onKeyDown={onKeyDown}
          />
        </div>
      );

    case 'select':
    case 'radio':
      return <SelectOrRadioControl {...props} />;

    case 'multiSelect':
      return <MultiSelectControl {...props} />;

    case 'lookup':
      return <LookupControl {...props} />;

    case 'input':
    default:
      return (
        <Input
          id={id}
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly}
          maxLength={field.length}
          placeholder={`请输入${field.label}`}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={commonClass}
          onChange={(e) => onChange(e.target.value)}
          onKeyDown={onKeyDown}
        />
      );
  }
}
