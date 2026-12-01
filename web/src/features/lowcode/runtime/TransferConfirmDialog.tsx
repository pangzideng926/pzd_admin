import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ChevronDown, Loader2, Search } from 'lucide-react';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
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
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from '@/components/ui/popover';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import type { DataSourceRef, PageConfig } from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeOptionsRequest,
  type RuntimeRecord,
} from '../api';
import type { RuntimeActionExecuteRequest } from './runtimeApi';
import {
  createDefaultTransferConfirmDrafts,
  extractTransferConfirmLines,
  formatQty,
  QTY_EPSILON,
  readId,
  readText,
  validateTransferConfirmInput,
  type TransferConfirmLineDraft,
  type TransferConfirmLineDrafts,
} from './transferConfirmUtils';

function uniqueIds(values: readonly string[]): string[] {
  return Array.from(new Set(values.filter(Boolean))).sort();
}

function useOptionLabels(
  source: DataSourceRef | undefined,
  values: readonly string[],
): ReadonlyMap<string, string> {
  const sortedValues = useMemo(() => uniqueIds(values), [values]);
  const sourceKey = useMemo(() => (source ? JSON.stringify(source) : ''), [source]);
  const query = useQuery({
    queryKey: [
      'lowcode-runtime',
      'transfer-confirm-option-values',
      sourceKey,
      sortedValues,
    ],
    enabled: Boolean(source) && sortedValues.length > 0,
    staleTime: 60 * 1000,
    queryFn: () =>
      lowcodeRuntimeApi.queryOptions({
        source: source!,
        values: sortedValues,
        page: 1,
        pageSize: Math.max(50, sortedValues.length),
      }),
  });

  return useMemo(
    () =>
      new Map(
        (query.data?.items ?? []).map((item) => [String(item.value), item.label]),
      ),
    [query.data?.items],
  );
}

function findLineField(config: PageConfig, fieldCode: string) {
  return config.details
    .find((detail) => detail.code === 'lines')
    ?.fields.find((field) => field.code === fieldCode);
}

interface TransferLocationSelectProps {
  source?: DataSourceRef;
  warehouseId: string;
  value: string;
  selectedLabel?: string;
  disabled?: boolean;
  ariaLabel: string;
  placeholder: string;
  onChange: (value: string, label?: string) => void;
}

/** 调入库位选择器：按目标仓库过滤，支持远程搜索；留空则不覆盖行目标库位。 */
function TransferLocationSelect({
  source,
  warehouseId,
  value,
  selectedLabel,
  disabled = false,
  ariaLabel,
  placeholder,
  onChange,
}: TransferLocationSelectProps) {
  const [open, setOpen] = useState(false);
  const [keyword, setKeyword] = useState('');
  const sourceKey = useMemo(() => (source ? JSON.stringify(source) : ''), [source]);

  const optionsQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'transfer-confirm-location-options',
      sourceKey,
      warehouseId,
      keyword,
    ],
    enabled: open && Boolean(source),
    staleTime: 30 * 1000,
    queryFn: () => {
      const request: RuntimeOptionsRequest & {
        params?: Record<string, unknown>;
      } = {
        source: source!,
        keyword: keyword.trim() || undefined,
        page: 1,
        pageSize: 50,
        ...(warehouseId
          ? {
              params: {
                warehouse_id: warehouseId,
              },
            }
          : {}),
      };
      return lowcodeRuntimeApi.queryOptions(request);
    },
  });

  const items = useMemo(() => {
    const remoteItems = optionsQuery.data?.items ?? [];
    if (!warehouseId) {
      return remoteItems;
    }
    return remoteItems.filter((item) => {
      const itemWarehouseId = item.raw?.warehouse_id;
      return itemWarehouseId === null ||
        itemWarehouseId === undefined ||
        String(itemWarehouseId) === warehouseId;
    });
  }, [optionsQuery.data?.items, warehouseId]);

  const selectedText = value
    ? (selectedLabel ??
      items.find((item) => String(item.value) === value)?.label ??
      value)
    : placeholder;

  if (!source) {
    return (
      <Input
        aria-label={ariaLabel}
        value={value ? selectedText : ''}
        placeholder={placeholder}
        disabled
        className="h-8 text-xs"
      />
    );
  }

  return (
    <Popover
      open={open}
      onOpenChange={(next) => {
        setOpen(next);
        if (!next) setKeyword('');
      }}
    >
      <PopoverTrigger asChild>
        <button
          type="button"
          role="combobox"
          aria-expanded={open}
          aria-label={ariaLabel}
          disabled={disabled}
          className={cn(
            'flex h-8 w-full cursor-pointer items-center justify-between gap-2 rounded-md border border-input bg-background px-2 text-left text-xs shadow-xs transition-colors hover:bg-muted/30 focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none disabled:cursor-not-allowed disabled:opacity-50',
            !value && 'text-muted-foreground',
          )}
        >
          <span className="truncate">{selectedText}</span>
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72 p-2">
        <div className="space-y-2">
          <div className="relative">
            <Search className="pointer-events-none absolute top-1/2 left-2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label={`${ariaLabel}搜索`}
              placeholder="输入库位名称/编码搜索..."
              value={keyword}
              onChange={(event) => setKeyword(event.target.value)}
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
                当前调入仓库暂无匹配库位
              </div>
            ) : (
              items.map((opt) => {
                const selected = String(opt.value) === value;
                return (
                  <button
                    key={opt.value}
                    type="button"
                    role="option"
                    aria-selected={selected}
                    onClick={() => {
                      onChange(String(opt.value), opt.label);
                      setOpen(false);
                      setKeyword('');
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
                      {opt.raw?.code ? String(opt.raw.code) : opt.value}
                    </span>
                  </button>
                );
              })
            )}
          </div>
          {value ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-6 w-full text-xs"
              onClick={() => {
                onChange('', undefined);
                setOpen(false);
                setKeyword('');
              }}
            >
              清除改库位，按行目标库位/默认库位
            </Button>
          ) : null}
        </div>
      </PopoverContent>
    </Popover>
  );
}

export interface TransferConfirmFormProps {
  record: RuntimeRecord;
  config: PageConfig;
  loading?: boolean;
  onCancel?: () => void;
  onSubmit: (request: RuntimeActionExecuteRequest) => Promise<void> | void;
}

/** 调入确认逐行录入表单（对话框内容，独立导出便于组件测试）。 */
export function TransferConfirmForm({
  record,
  config,
  loading = false,
  onCancel,
  onSubmit,
}: TransferConfirmFormProps) {
  const lines = useMemo(() => extractTransferConfirmLines(record), [record]);
  const [drafts, setDrafts] = useState<TransferConfirmLineDrafts>(() =>
    createDefaultTransferConfirmDrafts(lines),
  );
  const [reason, setReason] = useState('');
  const [submitAttempted, setSubmitAttempted] = useState(false);

  const materialField = findLineField(config, 'material_id');
  const uomField = findLineField(config, 'uom_id');
  const warehouseField = findLineField(config, 'to_warehouse_id');
  const locationField = findLineField(config, 'to_location_id');

  const materialIds = useMemo(
    () => uniqueIds(lines.map((line) => line.materialId)),
    [lines],
  );
  const uomIds = useMemo(
    () => uniqueIds(lines.map((line) => line.uomId)),
    [lines],
  );
  const warehouseIds = useMemo(
    () => uniqueIds(lines.map((line) => line.toWarehouseId)),
    [lines],
  );
  const defaultLocationIds = useMemo(
    () => uniqueIds(lines.map((line) => line.defaultToLocationId)),
    [lines],
  );

  const materialLabels = useOptionLabels(materialField?.source, materialIds);
  const uomLabels = useOptionLabels(uomField?.source, uomIds);
  const warehouseLabels = useOptionLabels(warehouseField?.source, warehouseIds);
  const defaultLocationLabels = useOptionLabels(
    locationField?.source,
    defaultLocationIds,
  );

  const validation = useMemo(
    () => validateTransferConfirmInput(lines, drafts, reason),
    [lines, drafts, reason],
  );
  const actionableLineCount = lines.filter((line) => line.remainingQty > 0).length;

  const updateDraft = (
    lineId: string,
    patch: Partial<TransferConfirmLineDraft>,
  ) => {
    setDrafts((prev) => ({
      ...prev,
      [lineId]: {
        qty: prev[lineId]?.qty ?? '',
        locationId: prev[lineId]?.locationId ?? '',
        locationLabel: prev[lineId]?.locationLabel,
        ...patch,
      },
    }));
  };

  const handleSubmit = async () => {
    setSubmitAttempted(true);
    if (!validation.request) {
      return;
    }
    await onSubmit(validation.request);
  };

  return (
    <div className="space-y-4 py-1">
      <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
        <span>
          单据 <span className="font-mono text-foreground">{readText(record.doc_no) || readId(record.id)}</span>
        </span>
        <Badge variant="secondary" className="tabular-nums">
          可调合计 {formatQty(validation.totalRemainingQty)}
        </Badge>
        <Badge variant="info" className="tabular-nums">
          本次调入 {formatQty(validation.totalConfirmQty)}
        </Badge>
        <Badge
          variant={validation.remainingAfterQty > QTY_EPSILON ? 'warning' : 'success'}
          className="tabular-nums"
        >
          确认后剩余在途 {formatQty(validation.remainingAfterQty)}
        </Badge>
      </div>

      {actionableLineCount === 0 ? (
        <Alert>
          <AlertDescription>
            当前调拨单没有剩余在途数量，不能继续执行调入确认。
          </AlertDescription>
        </Alert>
      ) : (
        <div className="overflow-x-auto rounded-lg border border-border">
          <table className="w-full min-w-[980px] text-sm">
            <thead className="bg-muted/50 text-xs text-muted-foreground">
              <tr>
                <th className="px-3 py-2 text-left font-medium">行 / 物料</th>
                <th className="px-3 py-2 text-right font-medium">调出 / 已入 / 可调</th>
                <th className="px-3 py-2 text-left font-medium">本次调入数量</th>
                <th className="px-3 py-2 text-left font-medium">目标仓库 / 默认库位</th>
                <th className="px-3 py-2 text-left font-medium">调入库位（可改）</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-border">
              {lines.map((line) => {
                const draft = drafts[line.id] ?? {
                  qty: '0',
                  locationId: '',
                };
                const actionable = line.remainingQty > QTY_EPSILON;
                const materialText = materialLabels.get(line.materialId) ?? line.materialId ?? '-';
                const uomText = line.uomId
                  ? (uomLabels.get(line.uomId) ?? line.uomId)
                  : '';
                const warehouseText = warehouseLabels.get(line.toWarehouseId) ?? line.toWarehouseId ?? '-';
                const defaultLocationText = line.defaultToLocationId
                  ? (defaultLocationLabels.get(line.defaultToLocationId) ?? line.defaultToLocationId)
                  : '调入仓默认库位';
                const locationPlaceholder = line.defaultToLocationId
                  ? `按行目标库位：${defaultLocationText}`
                  : '按调入仓默认库位';
                const lineError = validation.lineErrors[line.id];

                return (
                  <tr key={line.id} className={cn(!actionable && 'bg-muted/25 text-muted-foreground')}>
                    <td className="px-3 py-2.5 align-top">
                      <div className="space-y-1">
                        <div className="flex flex-wrap items-center gap-1.5">
                          <Badge variant="outline" className="tabular-nums">
                            #{line.rowNo}
                          </Badge>
                          <span className="font-medium text-foreground" title={materialText}>
                            {materialText}
                          </span>
                          {!actionable ? <Badge variant="secondary">已调完</Badge> : null}
                        </div>
                        <div className="flex flex-wrap gap-x-2 text-xs text-muted-foreground">
                          {uomText ? <span>单位：{uomText}</span> : null}
                          {line.lotNo ? <span>批次：{line.lotNo}</span> : null}
                          {line.remark ? <span title={line.remark}>备注：{line.remark}</span> : null}
                        </div>
                      </div>
                    </td>
                    <td className="px-3 py-2.5 text-right align-top tabular-nums">
                      <div>{formatQty(line.outQty)} / {formatQty(line.inQty)}</div>
                      <div className="font-semibold text-primary">
                        {formatQty(line.remainingQty)}
                      </div>
                    </td>
                    <td className="px-3 py-2.5 align-top">
                      <Input
                        type="number"
                        min={0}
                        max={line.remainingQty}
                        step="any"
                        aria-label={`第${line.rowNo}行本次调入数量`}
                        value={draft.qty}
                        disabled={!actionable || loading}
                        onChange={(event) =>
                          updateDraft(line.id, { qty: event.target.value })
                        }
                        className={cn(
                          'h-8 w-28 text-right tabular-nums',
                          lineError && 'border-destructive focus-visible:ring-destructive/25',
                        )}
                      />
                      {lineError ? (
                        <p className="mt-1 max-w-44 text-xs text-destructive">{lineError}</p>
                      ) : actionable ? (
                        <p className="mt-1 text-xs text-muted-foreground">填 0 表示本行本次不确认</p>
                      ) : null}
                    </td>
                    <td className="px-3 py-2.5 align-top text-xs">
                      <div className="text-foreground">{warehouseText}</div>
                      <div className="mt-1 text-muted-foreground">{defaultLocationText}</div>
                    </td>
                    <td className="px-3 py-2.5 align-top">
                      <TransferLocationSelect
                        source={locationField?.source}
                        warehouseId={line.toWarehouseId}
                        value={draft.locationId}
                        selectedLabel={draft.locationLabel}
                        disabled={!actionable || loading}
                        ariaLabel={`第${line.rowNo}行调入库位`}
                        placeholder={locationPlaceholder}
                        onChange={(nextValue, nextLabel) =>
                          updateDraft(line.id, {
                            locationId: nextValue,
                            locationLabel: nextLabel,
                          })
                        }
                      />
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      <div className="space-y-1.5">
        <Label htmlFor="transfer-confirm-short-reason" className="text-xs">
          少收原因{' '}
          {validation.requiresReason ? <span className="text-destructive">*</span> : null}
        </Label>
        <Textarea
          id="transfer-confirm-short-reason"
          aria-label="少收原因"
          rows={3}
          placeholder="运输破损、短缺、质量拒收等原因；仅在实际调入少于可调数量时必填"
          value={reason}
          disabled={loading || actionableLineCount === 0}
          onChange={(event) => setReason(event.target.value)}
        />
        <p className="text-xs text-muted-foreground">
          只要任一本次确认行的调入数量小于可调数量，就必须填写少收原因；剩余在途可再次执行调入确认。
        </p>
      </div>

      {submitAttempted && validation.formError ? (
        <Alert variant="destructive">
          <AlertDescription role="alert">{validation.formError}</AlertDescription>
        </Alert>
      ) : null}

      <DialogFooter>
        <Button
          type="button"
          variant="outline"
          disabled={loading}
          onClick={() => onCancel?.()}
        >
          取消
        </Button>
        <Button
          type="button"
          disabled={loading || actionableLineCount === 0}
          onClick={() => void handleSubmit()}
        >
          {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
          确认调入
        </Button>
      </DialogFooter>
    </div>
  );
}

export interface TransferConfirmActionDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  pageCode: string;
  recordId: string;
  actionLabel?: string;
  config: PageConfig;
  loading?: boolean;
  onSubmit: (request: RuntimeActionExecuteRequest) => Promise<void> | void;
}

/** 仓间调拨调入确认对话框：加载最新单据明细后逐行录入数量/库位/少收原因。 */
export function TransferConfirmActionDialog({
  open,
  onOpenChange,
  pageCode,
  recordId,
  actionLabel = '调入确认',
  config,
  loading = false,
  onSubmit,
}: TransferConfirmActionDialogProps) {
  const recordQuery = useQuery({
    queryKey: ['lowcode-runtime', 'record', pageCode, recordId],
    queryFn: () => lowcodeRuntimeApi.getRecord(pageCode, recordId),
    enabled: open && Boolean(recordId),
    staleTime: 0,
    refetchOnMount: 'always',
  });

  const record = recordQuery.data;
  const recordKey = record
    ? `${readId(record.id)}:${readId(record.rowVersion ?? record.version ?? record.updatedAt)}`
    : 'empty';

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[92vh] max-w-6xl overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{actionLabel}</DialogTitle>
          <DialogDescription>
            逐行录入本次实际调入数量；默认填满剩余在途，填 0 表示该行本次不确认。库位留空时按行目标库位或调入仓默认库位入库。
          </DialogDescription>
        </DialogHeader>

        {recordQuery.isLoading ? (
          <div className="flex items-center justify-center gap-2 py-12 text-sm text-muted-foreground">
            <Loader2 className="h-4 w-4 animate-spin" />
            正在加载调拨单明细...
          </div>
        ) : recordQuery.isError ? (
          <Alert variant="destructive">
            <AlertDescription>
              {recordQuery.error instanceof Error
                ? recordQuery.error.message
                : '加载调拨单明细失败'}
            </AlertDescription>
          </Alert>
        ) : record ? (
          <TransferConfirmForm
            key={recordKey}
            record={record}
            config={config}
            loading={loading}
            onCancel={() => onOpenChange(false)}
            onSubmit={onSubmit}
          />
        ) : (
          <Alert>
            <AlertDescription>未找到调拨单明细数据</AlertDescription>
          </Alert>
        )}
      </DialogContent>
    </Dialog>
  );
}
