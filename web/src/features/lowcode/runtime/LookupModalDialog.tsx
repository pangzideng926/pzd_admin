import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Check, ChevronLeft, ChevronRight, Search } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { cn } from '@/lib/utils';
import type { DataSourceRef } from '@/shared/lowcode';
import { lowcodeRuntimeApi, type RuntimeOptionItem } from '../api';
import { isSnowflakeLikeId, resolveDataSourceParams } from './runtimeUtils';

export interface LookupModalDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  source: DataSourceRef;
  params?: Record<string, unknown>;
  multiSelect?: boolean;
  selectedValues?: readonly string[];
  onSelectSingle?: (option: RuntimeOptionItem) => void;
  onConfirmMulti?: (options: RuntimeOptionItem[]) => void;
}

const COLUMN_LABEL_HINTS: Record<string, string> = {
  code: '编码',
  material_code: '品号编码',
  material_name: '品名',
  sku: '编码',
  name: '名称',
  spec: '规格',
  model: '型号',
  uom_name: '单位',
  unit: '单位',
  control_type: '管控方式',
  controltype: '管控方式',
  inspect_mode: '质检方式',
  category_name: '分类',
  barcode: '条码',
  warehouse_name: '仓库',
  location_name: '库位',
  contact: '联系人',
  phone: '电话',
  price: '单价',
  status: '状态',
  remark: '备注',
};

const ENUM_CELL_LABELS: Record<string, Record<string, string>> = {
  control_type: {
    unit: '单品管控',
    lot: '批号管控',
    item: '品号管控',
    serial: '序列号管控',
    none: '不管控',
  },
  controltype: {
    unit: '单品管控',
    lot: '批号管控',
    item: '品号管控',
    serial: '序列号管控',
    none: '不管控',
  },
  inspect_mode: {
    exempt: '免检',
    required: '需检',
    strict: '严控',
  },
};

function formatLookupCellValue(colKey: string, val: unknown): string {
  if (val === null || val === undefined || val === '') {
    return '-';
  }
  const str = String(val);
  const dict = ENUM_CELL_LABELS[colKey.trim().toLowerCase()];
  if (dict) {
    return dict[str.trim().toLowerCase()] ?? str;
  }
  return str;
}

const DEFAULT_CANDIDATE_KEYS = [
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

const IGNORED_RAW_KEYS = new Set([
  'id',
  'tenantid',
  'tenant_id',
  'isdeleted',
  'is_deleted',
  'rowversion',
  'row_version',
  'createdat',
  'created_at',
  'updatedat',
  'updated_at',
  'createdby',
  'created_by',
  'updatedby',
  'updated_by',
]);

function resolveModalColumns(
  source: DataSourceRef,
  items: readonly RuntimeOptionItem[],
): Array<{ key: string; label: string }> {
  const configured =
    source.type === 'page' || source.type === 'sql'
      ? (source.displayColumns ?? [])
      : [];
  const labelField = source.type === 'page' ? source.labelField : '';

  if (configured.length > 0) {
    const cols: Array<{ key: string; label: string }> = [];
    const seen = new Set<string>();
    for (const key of configured) {
      const clean = key.trim();
      const lower = clean.toLowerCase();
      if (!clean || lower === 'id' || seen.has(lower)) continue;
      seen.add(lower);
      cols.push({
        key: clean,
        label: COLUMN_LABEL_HINTS[lower] ?? clean,
      });
    }
    if (source.type === 'page') {
      const lf = labelField?.trim();
      if (lf && !seen.has(lf.toLowerCase())) {
        const lfLower = lf.toLowerCase();
        const labelCol = {
          key: lf,
          label: COLUMN_LABEL_HINTS[lfLower] ?? '名称',
        };
        const codeIdx = cols.findIndex((c) => {
          const k = c.key.toLowerCase();
          return k === 'code' || k === 'material_code' || k === 'sku';
        });
        cols.splice(codeIdx >= 0 ? codeIdx + 1 : 0, 0, labelCol);
      }
    }
    if (cols.length > 0) {
      return cols;
    }
  }

  const extraKeys: string[] = [];
  const sampleRaw = items.find((i) => i.raw && typeof i.raw === 'object')?.raw;
  if (sampleRaw) {
    for (const candidate of DEFAULT_CANDIDATE_KEYS) {
      if (
        candidate !== labelField &&
        sampleRaw[candidate] !== undefined &&
        sampleRaw[candidate] !== null &&
        !isSnowflakeLikeId(sampleRaw[candidate])
      ) {
        extraKeys.push(candidate);
      }
      if (extraKeys.length >= 3) break;
    }
    if (extraKeys.length === 0) {
      for (const [k, v] of Object.entries(sampleRaw)) {
        const lower = k.toLowerCase();
        if (
          IGNORED_RAW_KEYS.has(lower) ||
          k === labelField ||
          lower.endsWith('_id') ||
          isSnowflakeLikeId(v) ||
          typeof v === 'object'
        ) {
          continue;
        }
        extraKeys.push(k);
        if (extraKeys.length >= 3) break;
      }
    }
  }

  return [
    { key: '__label__', label: '名称 / 标题' },
    ...extraKeys.map((k) => ({
      key: k,
      label: COLUMN_LABEL_HINTS[k.toLowerCase()] ?? k,
    })),
  ];
}

/**
 * 通用主数据/业务单据多列选择弹窗（支持关键字检索、分页、单选点击与多选批量确认）
 */
export function LookupModalDialog({
  open,
  onOpenChange,
  title,
  source,
  params,
  multiSelect = false,
  selectedValues = [],
  onSelectSingle,
  onConfirmMulti,
}: LookupModalDialogProps) {
  const [keyword, setKeyword] = useState('');
  const [debouncedKeyword, setDebouncedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  const [selectedMap, setSelectedMap] = useState<Map<string, RuntimeOptionItem>>(
    () => new Map(),
  );

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setDebouncedKeyword(keyword.trim());
      setPage(1);
    }, 200);
    return () => window.clearTimeout(timer);
  }, [keyword]);

  const sanitizedSource = useMemo(
    () => resolveDataSourceParams(source, undefined).sanitizedSource ?? source,
    [source],
  );

  const query = useQuery({
    queryKey: [
      'lowcode-runtime',
      'lookup-modal',
      JSON.stringify(sanitizedSource),
      JSON.stringify(params ?? {}),
      debouncedKeyword,
      page,
      pageSize,
    ],
    enabled: open,
    staleTime: 30 * 1000,
    queryFn: () =>
      lowcodeRuntimeApi.queryOptions({
        source: sanitizedSource,
        keyword: debouncedKeyword || undefined,
        page,
        pageSize,
        ...(params ? { params } : {}),
      }),
  });

  const items = useMemo(() => query.data?.items ?? [], [query.data?.items]);
  const total = query.data?.total ?? items.length;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));
  const columns = useMemo(
    () => resolveModalColumns(source, items),
    [source, items],
  );

  const toggleItem = (item: RuntimeOptionItem) => {
    const key = String(item.value);
    setSelectedMap((prev) => {
      const next = new Map(prev);
      if (next.has(key)) {
        next.delete(key);
      } else {
        next.set(key, item);
      }
      return next;
    });
  };

  const allPageSelected =
    items.length > 0 &&
    items.every((it) => selectedMap.has(String(it.value)));

  const toggleAllPage = (checked: boolean) => {
    setSelectedMap((prev) => {
      const next = new Map(prev);
      for (const it of items) {
        const key = String(it.value);
        if (checked) {
          next.set(key, it);
        } else {
          next.delete(key);
        }
      }
      return next;
    });
  };

  const initialValueSet = useMemo(
    () => new Set(selectedValues.map(String)),
    [selectedValues],
  );

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-3xl">
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>
            {multiSelect
              ? '勾选所需记录后点击确认，批量添加至当前明细表'
              : '点击行即可选中并自动填充关联字段'}
          </DialogDescription>
        </DialogHeader>

        <div className="flex items-center justify-between gap-2">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label="弹窗关键字搜索"
              placeholder="输入编码或名称快速过滤..."
              value={keyword}
              onChange={(e) => setKeyword(e.target.value)}
              className="h-8 pl-8 text-xs"
            />
          </div>
          {multiSelect ? (
            <Badge variant="secondary" className="tabular-nums">
              已选 {selectedMap.size} 项
            </Badge>
          ) : null}
        </div>

        <div className="max-h-80 overflow-auto rounded-lg border border-border">
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/40 hover:bg-muted/40">
                {multiSelect ? (
                  <TableHead className="w-10">
                    <Checkbox
                      aria-label="全选当前页"
                      checked={allPageSelected}
                      onCheckedChange={(c) => toggleAllPage(c === true)}
                    />
                  </TableHead>
                ) : null}
                {columns.map((col) => (
                  <TableHead key={col.key} className="text-xs whitespace-nowrap normal-case">
                    {col.label}
                  </TableHead>
                ))}
                {!multiSelect ? (
                  <TableHead className="w-16 text-right text-xs">操作</TableHead>
                ) : null}
              </TableRow>
            </TableHeader>
            <TableBody>
              {query.isLoading ? (
                <TableRow>
                  <TableCell
                    colSpan={columns.length + 1}
                    className="h-24 text-center text-xs text-muted-foreground"
                  >
                    正在查询数据...
                  </TableCell>
                </TableRow>
              ) : items.length === 0 ? (
                <TableRow>
                  <TableCell
                    colSpan={columns.length + 1}
                    className="h-24 text-center text-xs text-muted-foreground"
                  >
                    暂无匹配记录
                  </TableCell>
                </TableRow>
              ) : (
                items.map((opt) => {
                  const key = String(opt.value);
                  const isChecked = multiSelect
                    ? selectedMap.has(key)
                    : initialValueSet.has(key);
                  return (
                    <TableRow
                      key={key}
                      data-state={isChecked ? 'selected' : undefined}
                      className={cn(
                        'cursor-pointer text-xs',
                        isChecked && 'bg-primary/5',
                      )}
                      onClick={() => {
                        if (multiSelect) {
                          toggleItem(opt);
                        } else {
                          onSelectSingle?.(opt);
                          onOpenChange(false);
                        }
                      }}
                    >
                      {multiSelect ? (
                        <TableCell onClick={(e) => e.stopPropagation()}>
                          <Checkbox
                            aria-label={`选择 ${opt.label}`}
                            checked={isChecked}
                            onCheckedChange={() => toggleItem(opt)}
                          />
                        </TableCell>
                      ) : null}
                      {columns.map((col) => {
                        const cellVal =
                          col.key === '__label__'
                            ? opt.label
                            : (opt.raw?.[col.key] ??
                              (col.key === (source.type === 'page' ? source.labelField : '')
                                ? opt.label
                                : ''));
                        const display = formatLookupCellValue(col.key, cellVal);
                        return (
                          <TableCell key={col.key} className="max-w-48 truncate">
                            {display}
                          </TableCell>
                        );
                      })}
                      {!multiSelect ? (
                        <TableCell className="text-right">
                          <Button
                            type="button"
                            size="sm"
                            variant={isChecked ? 'default' : 'ghost'}
                            className="h-6 px-2 text-xs"
                          >
                            {isChecked ? <Check className="h-3 w-3" /> : '选用'}
                          </Button>
                        </TableCell>
                      ) : null}
                    </TableRow>
                  );
                })
              )}
            </TableBody>
          </Table>
        </div>

        <DialogFooter className="flex-row items-center justify-between sm:justify-between">
          <div className="flex items-center gap-1.5 text-xs text-muted-foreground">
            <span className="tabular-nums">
              共 {total} 条 · 第 {page}/{totalPages} 页
            </span>
            <Button
              type="button"
              variant="outline"
              size="icon-sm"
              className="h-7 w-7"
              aria-label="弹窗上一页"
              disabled={page <= 1}
              onClick={() => setPage((p) => Math.max(1, p - 1))}
            >
              <ChevronLeft className="h-3.5 w-3.5" />
            </Button>
            <Button
              type="button"
              variant="outline"
              size="icon-sm"
              className="h-7 w-7"
              aria-label="弹窗下一页"
              disabled={page >= totalPages}
              onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
            >
              <ChevronRight className="h-3.5 w-3.5" />
            </Button>
          </div>
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => onOpenChange(false)}
            >
              取消
            </Button>
            {multiSelect ? (
              <Button
                type="button"
                size="sm"
                disabled={selectedMap.size === 0}
                onClick={() => {
                  const chosen = Array.from(selectedMap.values());
                  onConfirmMulti?.(chosen);
                  setSelectedMap(new Map());
                  onOpenChange(false);
                }}
              >
                确认选择（{selectedMap.size}）
              </Button>
            ) : null}
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
