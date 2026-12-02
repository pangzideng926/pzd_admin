import { useMemo, useRef, useState, type ChangeEvent, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  ChevronDown,
  Download,
  Loader2,
  Paperclip,
  Search,
  TableProperties,
  Trash2,
  Upload,
} from 'lucide-react';
import { toast } from 'sonner';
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
import { downloadFile, uploadFile } from '@/features/system/files/fileApi';
import { cn } from '@/lib/utils';
import {
  formatAttachmentSize,
  parseAttachmentValue,
  serializeAttachmentValue,
  type AttachmentItem,
  type DataSourceRef,
  type Field,
} from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeOptionItem,
  type RuntimeOptionsRequest,
} from '../api';
import { LookupModalDialog } from './LookupModalDialog';
import {
  formatDisplayColumnSummary,
  isSnowflakeLikeId,
  resolveDataSourceParams,
} from './runtimeUtils';

export interface FieldControlProps {
  field: Field;
  value: unknown;
  readOnly?: boolean;
  isNew?: boolean;
  compact?: boolean;
  invalid?: boolean;
  id?: string;
  ariaLabel?: string;
  /** 当前表单值上下文（用于 SQL 与 page 数据源动态参数解析） */
  formValues?: Record<string, unknown>;
  /** 单头表单值上下文（明细行编辑时提供单头兜底） */
  headerValues?: Record<string, unknown>;
  onChange: (value: unknown, matchedOption?: RuntimeOptionItem) => void;
  onKeyDown?: (e: KeyboardEvent<HTMLElement>) => void;
}

/** 查询数据源选项（统一调用 POST /lc/options，支持 sql 与 page 动态参数级联过滤） */
function useSourceOptions(
  source: DataSourceRef | undefined,
  keyword = '',
  enabled = true,
  formValues?: Record<string, unknown>,
  headerValues?: Record<string, unknown>,
) {
  const paramMeta = useMemo(
    () => resolveDataSourceParams(source, formValues, headerValues),
    [source, formValues, headerValues],
  );
  const serialized = useMemo(
    () => (paramMeta.sanitizedSource ? JSON.stringify(paramMeta.sanitizedSource) : ''),
    [paramMeta.sanitizedSource],
  );
  const serializedParams = useMemo(
    () => (paramMeta.params ? JSON.stringify(paramMeta.params) : ''),
    [paramMeta.params],
  );

  const isBlockedByParams = Boolean(
    source &&
      (source.type === 'page' || source.type === 'sql') &&
      source.requireParams &&
      paramMeta.missingRequiredParams.length > 0,
  );

  const query = useQuery({
    queryKey: ['lowcode-runtime', 'options', serialized, keyword, serializedParams],
    enabled: Boolean(paramMeta.sanitizedSource) && enabled && !isBlockedByParams,
    staleTime: 60 * 1000,
    queryFn: () => {
      const req: RuntimeOptionsRequest = {
        source: paramMeta.sanitizedSource!,
        keyword: keyword.trim() || undefined,
        page: 1,
        pageSize: 50,
        ...(paramMeta.params ? { params: paramMeta.params } : {}),
      };
      return lowcodeRuntimeApi.queryOptions(req);
    },
  });

  return {
    ...query,
    isBlockedByParams,
    missingRequiredParams: paramMeta.missingRequiredParams,
    sanitizedSource: paramMeta.sanitizedSource,
    resolvedParams: paramMeta.params,
  };
}

/** 当前选中值不在前 50 条分页列表中时，按 values 精准解析展示名称，防止超分页/停用记录裸露雪花 ID */
function useResolvedSelectedOption(
  source: DataSourceRef | undefined,
  strValue: string,
  loadedItems: readonly RuntimeOptionItem[],
): RuntimeOptionItem | undefined {
  const directMatch = useMemo(
    () => loadedItems.find((item) => String(item.value) === strValue),
    [loadedItems, strValue],
  );

  const baseSource = useMemo(
    () => resolveDataSourceParams(source, undefined).sanitizedSource ?? source,
    [source],
  );
  const serializedSource = useMemo(
    () => (baseSource ? JSON.stringify(baseSource) : ''),
    [baseSource],
  );

  const needsResolve = Boolean(
    baseSource &&
      baseSource.type !== 'options' &&
      strValue.length > 0 &&
      !directMatch,
  );

  const resolveQuery = useQuery({
    queryKey: ['lowcode-runtime', 'option-by-val', serializedSource, strValue],
    enabled: needsResolve,
    staleTime: 5 * 60 * 1000,
    queryFn: async () => {
      try {
        const res = await lowcodeRuntimeApi.queryOptions({
          source: baseSource!,
          values: [strValue],
          page: 1,
          pageSize: 20,
        });
        return (
          res?.items?.find((it) => String(it.value) === strValue) ??
          res?.items?.[0] ??
          null
        );
      } catch {
        return null;
      }
    },
  });

  return directMatch ?? resolveQuery.data ?? undefined;
}

function LookupControl({
  field,
  value,
  readOnly,
  compact,
  id,
  ariaLabel,
  formValues,
  headerValues,
  onChange,
  onKeyDown,
}: FieldControlProps) {
  const [open, setOpen] = useState(false);
  const [modalOpen, setModalOpen] = useState(false);
  const [search, setSearch] = useState('');
  const optionsQuery = useSourceOptions(
    field.source,
    search,
    Boolean(field.source),
    formValues,
    headerValues,
  );
  const items = useMemo(
    () => optionsQuery.data?.items ?? [],
    [optionsQuery.data?.items],
  );

  const strValue =
    value !== undefined && value !== null ? String(value) : '';
  const selectedItem = useResolvedSelectedOption(field.source, strValue, items);
  const isDisabled = Boolean(readOnly || optionsQuery.isBlockedByParams);

  const pickerMode =
    field.source && (field.source.type === 'page' || field.source.type === 'sql')
      ? (field.source.pickerMode ?? 'dropdown')
      : 'dropdown';
  const showModalButton =
    Boolean(field.source) &&
    (pickerMode === 'modal' || pickerMode === 'both');

  const selectOptionItem = (opt: RuntimeOptionItem) => {
    const nextVal =
      field.dataType === 'int' && /^\d+$/.test(String(opt.value))
        ? Number(opt.value)
        : opt.value;
    onChange(nextVal, opt);
  };

  const comboboxTrigger = (
    <button
      id={id}
      type="button"
      role="combobox"
      aria-expanded={pickerMode === 'modal' ? modalOpen : open}
      aria-label={ariaLabel ?? field.label}
      disabled={isDisabled}
      onKeyDown={onKeyDown}
      onClick={
        pickerMode === 'modal'
          ? () => {
              if (!isDisabled) setModalOpen(true);
            }
          : undefined
      }
      className={cn(
        'flex w-full min-w-0 flex-1 cursor-pointer items-center justify-between gap-2 rounded-md border border-input bg-background px-2.5 text-left text-sm shadow-xs transition-colors hover:bg-muted/30 focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50',
        compact ? 'h-8 text-xs' : 'h-9',
      )}
    >
      <span className={cn('truncate', !strValue && 'text-muted-foreground')}>
        {selectedItem
          ? selectedItem.label
          : (strValue && !isSnowflakeLikeId(strValue) ? strValue : '') ||
            (optionsQuery.isBlockedByParams
              ? '请先选择前置条件'
              : `请选择${field.label}`)}
      </span>
      <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
    </button>
  );

  return (
    <div className="flex w-full min-w-0 items-center gap-1">
      {pickerMode === 'modal' ? (
        comboboxTrigger
      ) : (
        <Popover
          open={isDisabled ? false : open}
          onOpenChange={(next) => !isDisabled && setOpen(next)}
        >
          <PopoverTrigger asChild>{comboboxTrigger}</PopoverTrigger>
          <PopoverContent align="start" className="w-80 p-2">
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
              <div className="max-h-56 space-y-0.5 overflow-y-auto">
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
                    const selected = String(opt.value) === strValue;
                    const extraSummary = formatDisplayColumnSummary(
                      opt,
                      field.source,
                    );
                    const showShortVal =
                      !extraSummary && !isSnowflakeLikeId(opt.value);
                    return (
                      <button
                        key={String(opt.value)}
                        type="button"
                        role="option"
                        aria-selected={selected}
                        onClick={() => {
                          selectOptionItem(opt);
                          setOpen(false);
                        }}
                        className={cn(
                          'flex w-full cursor-pointer items-center justify-between gap-2 rounded px-2 py-1.5 text-left text-xs transition-colors',
                          selected
                            ? 'bg-primary/10 font-medium text-primary'
                            : 'hover:bg-muted',
                        )}
                      >
                        <div className="min-w-0 flex-1">
                          <div className="truncate">{opt.label}</div>
                          {extraSummary ? (
                            <div className="truncate text-[10px] font-normal text-muted-foreground">
                              {extraSummary}
                            </div>
                          ) : null}
                        </div>
                        {showShortVal ? (
                          <span className="ml-2 shrink-0 font-mono text-[10px] text-muted-foreground">
                            {opt.value}
                          </span>
                        ) : null}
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
                    onChange(null, undefined);
                    setOpen(false);
                  }}
                >
                  清空选择
                </Button>
              ) : null}
            </div>
          </PopoverContent>
        </Popover>
      )}

      {showModalButton ? (
        <Button
          type="button"
          variant="outline"
          size="icon-sm"
          disabled={isDisabled}
          aria-label={`打开${field.label}选择弹窗`}
          title="表格多列选择"
          className={cn('shrink-0', compact ? 'h-8 w-8' : 'h-9 w-9')}
          onClick={() => setModalOpen(true)}
        >
          <TableProperties className="h-3.5 w-3.5" />
        </Button>
      ) : null}

      {field.source && showModalButton ? (
        <LookupModalDialog
          open={modalOpen}
          onOpenChange={setModalOpen}
          title={`选择${field.label}`}
          source={field.source}
          params={optionsQuery.resolvedParams}
          selectedValues={strValue ? [strValue] : []}
          onSelectSingle={(opt) => selectOptionItem(opt)}
        />
      ) : null}
    </div>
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
  headerValues,
  onChange,
  onKeyDown,
}: FieldControlProps) {
  const [open, setOpen] = useState(false);
  const optionsQuery = useSourceOptions(
    field.source,
    '',
    Boolean(field.source),
    formValues,
    headerValues,
  );
  const items = useMemo(
    () => optionsQuery.data?.items ?? [],
    [optionsQuery.data?.items],
  );

  const selectedValues = Array.isArray(value)
    ? value.map((v) => String(v))
    : [];
  const selectedLabels = selectedValues.map(
    (v) => items.find((opt) => String(opt.value) === v)?.label ?? v,
  );

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          id={id}
          type="button"
          aria-label={ariaLabel ?? field.label}
          disabled={readOnly || optionsQuery.isBlockedByParams}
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
              : optionsQuery.isBlockedByParams
                ? '请先选择前置条件'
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
              const checked = selectedValues.includes(String(opt.value));
              return (
                <label
                  key={String(opt.value)}
                  className="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-xs hover:bg-muted"
                >
                  <Checkbox
                    checked={checked}
                    onCheckedChange={(nextChecked) => {
                      const nextSet = new Set(selectedValues);
                      if (nextChecked === true) {
                        nextSet.add(String(opt.value));
                      } else {
                        nextSet.delete(String(opt.value));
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
    headerValues,
    onChange,
    onKeyDown,
  } = props;
  const optionsQuery = useSourceOptions(
    field.source,
    '',
    Boolean(field.source),
    formValues,
    headerValues,
  );
  const items = useMemo(
    () => optionsQuery.data?.items ?? [],
    [optionsQuery.data?.items],
  );
  const strValue =
    value !== undefined && value !== null ? String(value) : '';
  const resolvedSelected = useResolvedSelectedOption(field.source, strValue, items);
  const effectiveItems = useMemo(() => {
    if (resolvedSelected && !items.some((i) => String(i.value) === String(resolvedSelected.value))) {
      return [resolvedSelected, ...items];
    }
    return items;
  }, [items, resolvedSelected]);
  const isDisabled = Boolean(readOnly || optionsQuery.isBlockedByParams);

  if (field.control === 'radio' && !compact) {
    return (
      <RadioGroup
        value={strValue}
        disabled={isDisabled}
        onValueChange={(nextVal) => {
          const matched = effectiveItems.find((i) => String(i.value) === nextVal);
          const typedVal =
            field.dataType === 'int' && /^\d+$/.test(nextVal)
              ? Number(nextVal)
              : nextVal;
          onChange(typedVal, matched);
        }}
        className="flex flex-wrap gap-3 pt-1"
      >
        {effectiveItems.map((opt) => {
          const itemId = `${id ?? field.code}-${opt.value}`;
          return (
            <label
              key={String(opt.value)}
              htmlFor={itemId}
              className="inline-flex cursor-pointer items-center gap-1.5 text-sm"
            >
              <RadioGroupItem id={itemId} value={String(opt.value)} />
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
        disabled={isDisabled}
        allowClear
        clearLabel={
          optionsQuery.isBlockedByParams
            ? '请先选择前置条件'
            : `请选择${field.label}`
        }
        placeholder={
          optionsQuery.isBlockedByParams
            ? '请先选择前置条件'
            : `请选择${field.label}`
        }
        value={strValue}
        className={compact ? 'h-8 text-xs' : undefined}
        onValueChange={(nextVal) => {
          if (!nextVal) {
            onChange(null, undefined);
            return;
          }
          const matched = effectiveItems.find((i) => String(i.value) === nextVal);
          const typedVal =
            field.dataType === 'int' && /^\d+$/.test(nextVal)
              ? Number(nextVal)
              : nextVal;
          onChange(typedVal, matched);
        }}
        options={effectiveItems.map((opt) => ({
          label: opt.label,
          value: String(opt.value),
        }))}
      />
    </div>
  );
}

function AttachmentControl({
  field,
  value,
  readOnly = false,
  compact = false,
  id,
  ariaLabel,
  onChange,
  onKeyDown,
}: FieldControlProps) {
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const [uploading, setUploading] = useState(false);
  const [downloadingId, setDownloadingId] = useState<string | null>(null);

  const items = useMemo(() => parseAttachmentValue(value), [value]);
  const maxLen = field.dataType === 'string' ? (field.length ?? 200) : undefined;

  const handleFileChange = async (e: ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files ?? []);
    e.target.value = '';
    if (files.length === 0 || readOnly) {
      return;
    }

    setUploading(true);
    const uploaded: AttachmentItem[] = [];
    try {
      for (const file of files) {
        const dto = await uploadFile(file);
        const parsedSize = Number(dto.size);
        uploaded.push({
          id: String(dto.id),
          name: dto.name,
          size: Number.isFinite(parsedSize) ? parsedSize : file.size,
        });
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '附件上传失败');
    } finally {
      if (uploaded.length > 0) {
        const existingIds = new Set(items.map((item) => item.id));
        const nextItems = [
          ...items,
          ...uploaded.filter((u) => !existingIds.has(u.id)),
        ];
        onChange(serializeAttachmentValue(nextItems, maxLen));
      }
      setUploading(false);
    }
  };

  const handleDownload = async (item: AttachmentItem) => {
    setDownloadingId(item.id);
    try {
      await downloadFile(item.id, item.name);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '附件下载失败');
    } finally {
      setDownloadingId(null);
    }
  };

  const handleRemove = (targetId: string) => {
    if (readOnly) {
      return;
    }
    const nextItems = items.filter((item) => item.id !== targetId);
    onChange(serializeAttachmentValue(nextItems, maxLen));
  };

  return (
    <div className={cn('space-y-1.5', compact && 'space-y-1')}>
      <div className="flex items-center gap-2">
        <input
          ref={fileInputRef}
          type="file"
          multiple
          className="hidden"
          aria-label={`选择${field.label}`}
          disabled={readOnly || uploading}
          onChange={(e) => void handleFileChange(e)}
        />
        <Button
          id={id}
          type="button"
          variant="outline"
          size={compact ? 'sm' : 'default'}
          disabled={readOnly || uploading}
          aria-label={ariaLabel}
          className={cn(compact ? 'h-8 px-2.5 text-xs' : 'h-9 text-xs')}
          onClick={() => fileInputRef.current?.click()}
          onKeyDown={onKeyDown}
        >
          {uploading ? (
            <Loader2 className="h-3.5 w-3.5 animate-spin" />
          ) : (
            <Upload className="h-3.5 w-3.5" />
          )}
          {uploading ? '上传中...' : '上传附件'}
        </Button>
        {!compact && items.length === 0 ? (
          <span className="text-xs text-muted-foreground">暂无附件</span>
        ) : null}
      </div>

      {items.length > 0 ? (
        <ul className={cn('space-y-1', compact && 'space-y-0.5')}>
          {items.map((item) => {
            const sizeLabel = formatAttachmentSize(item.size);
            const isDownloading = downloadingId === item.id;
            return (
              <li
                key={item.id}
                className={cn(
                  'flex items-center justify-between gap-2 rounded-md border border-border bg-muted/20 px-2.5 py-1 text-xs',
                  compact && 'px-2 py-0.5',
                )}
              >
                <button
                  type="button"
                  disabled={isDownloading}
                  aria-label={`下载附件 ${item.name}`}
                  title={`点击下载 ${item.name}`}
                  onClick={() => void handleDownload(item)}
                  className="flex min-w-0 flex-1 cursor-pointer items-center gap-1.5 text-left text-primary hover:underline disabled:cursor-wait disabled:opacity-60"
                >
                  {isDownloading ? (
                    <Loader2 className="h-3.5 w-3.5 shrink-0 animate-spin" />
                  ) : (
                    <Paperclip className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
                  )}
                  <span className="truncate font-medium">{item.name}</span>
                  {sizeLabel ? (
                    <span className="shrink-0 text-[11px] text-muted-foreground tabular-nums">
                      ({sizeLabel})
                    </span>
                  ) : null}
                  <Download className="h-3 w-3 shrink-0 opacity-70" />
                </button>
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  disabled={readOnly}
                  aria-label={`删除附件 ${item.name}`}
                  title="删除附件"
                  className="h-6 w-6 shrink-0 text-destructive hover:bg-destructive/10 hover:text-destructive disabled:opacity-40"
                  onClick={() => handleRemove(item.id)}
                >
                  <Trash2 className="h-3 w-3" />
                </Button>
              </li>
            );
          })}
        </ul>
      ) : null}
    </div>
  );
}

/** 通用字段运行时控件（支持全部 16 种控件与数据源自动带出） */
export function FieldControl(props: FieldControlProps) {
  const {
    field,
    value,
    readOnly = false,
    isNew = false,
    compact = false,
    invalid = false,
    id,
    ariaLabel,
    onChange,
    onKeyDown,
  } = props;

  const invalidClass = invalid
    ? 'border-destructive focus-visible:border-destructive focus-visible:ring-destructive/20'
    : undefined;
  const commonClass = cn(compact ? 'h-8 text-xs' : undefined, invalidClass);
  const ariaInvalid = invalid ? true : undefined;

  switch (field.control) {
    case 'serial':
      return (
        <Input
          id={id}
          aria-label={ariaLabel ?? field.label}
          aria-invalid={ariaInvalid}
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
          aria-invalid={ariaInvalid}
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
          aria-invalid={ariaInvalid}
          rows={compact ? 1 : 3}
          disabled={readOnly}
          placeholder={`请输入${field.label}`}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={cn(compact ? 'min-h-8 py-1 text-xs' : undefined, invalidClass)}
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
          aria-invalid={ariaInvalid}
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
          aria-invalid={ariaInvalid}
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
          aria-invalid={ariaInvalid}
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
          aria-invalid={ariaInvalid}
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          className={commonClass}
          onChange={(e) => onChange(e.target.value || null)}
          onKeyDown={onKeyDown}
        />
      );

    case 'switch':
      return (
        <div className={cn('flex h-8 items-center', invalid && 'rounded-md ring-1 ring-destructive/80 px-1')}>
          <Switch
            id={id}
            aria-label={ariaLabel ?? field.label}
            aria-invalid={ariaInvalid}
            disabled={readOnly}
            checked={Boolean(value)}
            onCheckedChange={(checked) => onChange(checked)}
            onKeyDown={onKeyDown}
          />
        </div>
      );

    case 'select':
    case 'radio':
      return (
        <div
          aria-invalid={ariaInvalid}
          className={invalid ? 'rounded-md ring-1 ring-destructive/80' : undefined}
        >
          <SelectOrRadioControl {...props} />
        </div>
      );

    case 'multiSelect':
      return (
        <div
          aria-invalid={ariaInvalid}
          className={invalid ? 'rounded-md ring-1 ring-destructive/80' : undefined}
        >
          <MultiSelectControl {...props} />
        </div>
      );

    case 'lookup':
      return (
        <div
          aria-invalid={ariaInvalid}
          className={invalid ? 'rounded-md ring-1 ring-destructive/80' : undefined}
        >
          <LookupControl {...props} />
        </div>
      );

    case 'attachment':
      return (
        <div
          aria-invalid={ariaInvalid}
          className={invalid ? 'rounded-md ring-1 ring-destructive/80 p-1' : undefined}
        >
          <AttachmentControl {...props} />
        </div>
      );

    case 'input':
    default:
      return (
        <Input
          id={id}
          aria-label={ariaLabel ?? field.label}
          aria-invalid={ariaInvalid}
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
