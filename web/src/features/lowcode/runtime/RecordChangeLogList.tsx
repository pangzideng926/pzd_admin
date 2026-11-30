import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlertCircle,
  Clock,
  History,
  Loader2,
  RefreshCw,
  Search,
  User,
} from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { SimpleSelect } from '@/components/ui/select';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import {
  changeLogsApi,
  type FieldChangeItem,
  type RecordChangeLogBatchDto,
  type RecordChangeLogEntryDto,
} from './importAuditApi';

export interface RecordChangeLogListProps {
  code: string;
  recordId?: string | null;
  enabled?: boolean;
}

const ACTION_FILTER_OPTIONS = [
  { value: '新增', label: '新增' },
  { value: '编辑', label: '编辑' },
  { value: '导入', label: '导入' },
  { value: '确认', label: '确认' },
  { value: '取消确认', label: '取消确认' },
  { value: '审核', label: '审核' },
  { value: '反审核', label: '反审核' },
  { value: '删除', label: '删除' },
];

function getActionBadgeVariant(action: string): BadgeProps['variant'] {
  switch (action) {
    case '新增':
    case '导入':
      return 'success';
    case '编辑':
      return 'info';
    case '确认':
      return 'indigo';
    case '审核':
      return 'purple';
    case '取消确认':
    case '反审核':
      return 'warning';
    case '删除':
      return 'destructive';
    default:
      return 'secondary';
  }
}

function formatDateTime(value: string): string {
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function formatTableCellLabel(entry: RecordChangeLogEntryDto): string {
  if (entry.tableCode === 'header') {
    return entry.tableTitle || '单头';
  }
  const title = entry.tableTitle || entry.tableCode;
  return entry.rowKey ? `${title} (#${entry.rowKey})` : title;
}

function pickDisplayValue(
  display: string | null | undefined,
  raw: string | null | undefined,
): string | null {
  if (display !== null && display !== undefined && display !== '') {
    return display;
  }
  if (raw !== null && raw !== undefined && raw !== '') {
    return raw;
  }
  return null;
}

interface FlattenedChangeRow {
  key: string;
  entry: RecordChangeLogEntryDto;
  change: FieldChangeItem;
}

function flattenBatchChanges(
  batch: RecordChangeLogBatchDto,
): FlattenedChangeRow[] {
  const rows: FlattenedChangeRow[] = [];
  batch.entries.forEach((entry, eIdx) => {
    entry.changes.forEach((change, cIdx) => {
      rows.push({
        key: `${entry.id || eIdx}-${change.fieldPath || change.fieldCode}-${cIdx}`,
        entry,
        change,
      });
    });
  });
  return rows;
}

/** 单据字段级变更异动时间线列表（支持单条记录维度或页面总览维度） */
export function RecordChangeLogList({
  code,
  recordId,
  enabled = true,
}: RecordChangeLogListProps) {
  const [page, setPage] = useState(1);
  const pageSize = 20;
  const [actionFilter, setActionFilter] = useState<string>('');
  const [keywordDraft, setKeywordDraft] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');

  const query = useQuery({
    queryKey: [
      'lowcode-runtime',
      'change-logs',
      code,
      recordId ?? 'all',
      page,
      pageSize,
      actionFilter,
      appliedKeyword,
    ],
    enabled: enabled && Boolean(code),
    queryFn: () => {
      const params = {
        page,
        pageSize,
        ...(actionFilter ? { action: actionFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      };
      if (recordId) {
        return changeLogsApi.listByRecord(code, recordId, params);
      }
      return changeLogsApi.listByPage(code, params);
    },
  });

  const items = query.data?.items ?? [];
  const total = query.data?.total ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  return (
    <div className="space-y-4">
      {/* 顶部过滤工具栏 */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-2">
          <div className="w-40">
            <SimpleSelect
              aria-label="筛选操作动作"
              allowClear
              clearLabel="全部动作"
              value={actionFilter}
              onValueChange={(val) => {
                setActionFilter(val);
                setPage(1);
              }}
              options={ACTION_FILTER_OPTIONS}
              className="h-8 text-xs"
            />
          </div>

          <div className="flex items-center gap-1.5">
            <Input
              aria-label="搜索变更日志"
              placeholder="搜索操作人 / 字段 / 内容..."
              value={keywordDraft}
              onChange={(e) => setKeywordDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  setAppliedKeyword(keywordDraft.trim());
                  setPage(1);
                }
              }}
              className="h-8 w-52 text-xs"
            />
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-8"
              onClick={() => {
                setAppliedKeyword(keywordDraft.trim());
                setPage(1);
              }}
            >
              <Search className="h-3.5 w-3.5" />
              查询
            </Button>
          </div>
        </div>

        <div className="flex items-center gap-2">
          <Badge variant="outline" className="tabular-nums">
            共 {total} 批
          </Badge>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-8"
            onClick={() => void query.refetch()}
          >
            <RefreshCw className="h-3.5 w-3.5" />
            刷新
          </Button>
        </div>
      </div>

      {query.isError ? (
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>加载变更记录失败</AlertTitle>
          <AlertDescription>
            {query.error instanceof Error ? query.error.message : '请稍后重试'}
          </AlertDescription>
        </Alert>
      ) : null}

      {query.isLoading ? (
        <div className="flex items-center justify-center gap-2 py-12 text-sm text-muted-foreground">
          <Loader2 className="h-4 w-4 animate-spin text-primary" />
          <span>正在加载变更时间线...</span>
        </div>
      ) : items.length === 0 ? (
        <div className="flex flex-col items-center justify-center gap-2 rounded-xl border border-dashed border-border py-12 text-center text-sm text-muted-foreground">
          <History className="h-8 w-8 opacity-40" />
          <span>暂无字段级变更异动记录</span>
        </div>
      ) : (
        <div className="relative space-y-4 pl-5 before:absolute before:top-2 before:bottom-2 before:left-2 before:w-px before:bg-border">
          {items.map((batch) => {
            const rows = flattenBatchChanges(batch);
            const operatorLabel = batch.operatorName
              ? batch.operatorAccount
                ? `${batch.operatorName} (${batch.operatorAccount})`
                : batch.operatorName
              : batch.operatorAccount || '-';

            return (
              <div
                key={batch.batchId}
                className="relative rounded-xl border border-border bg-card p-4 shadow-2xs"
              >
                <span
                  aria-hidden="true"
                  className="absolute top-5 -left-[17px] h-2.5 w-2.5 rounded-full border-2 border-background bg-primary"
                />

                {/* 批次头部信息 */}
                <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border/60 pb-2.5">
                  <div className="flex flex-wrap items-center gap-2">
                    <Badge variant={getActionBadgeVariant(batch.action)}>
                      {batch.action}
                    </Badge>
                    {!recordId ? (
                      <Badge variant="outline" className="font-mono text-[11px]">
                        单据 #{batch.recordId}
                      </Badge>
                    ) : null}
                    <span className="inline-flex items-center gap-1 text-xs font-medium text-foreground">
                      <User className="h-3.5 w-3.5 text-muted-foreground" />
                      {operatorLabel}
                    </span>
                  </div>

                  <span className="inline-flex items-center gap-1 text-xs text-muted-foreground tabular-nums">
                    <Clock className="h-3.5 w-3.5" />
                    {formatDateTime(batch.createdAt)}
                  </span>
                </div>

                {/* 字段级 diff 表格 */}
                {rows.length > 0 ? (
                  <div className="mt-3 overflow-x-auto">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead className="w-[24%]">所属表</TableHead>
                          <TableHead className="w-[22%]">字段</TableHead>
                          <TableHead className="w-[27%]">原值</TableHead>
                          <TableHead className="w-[27%]">新值</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {rows.map(({ key, entry, change }) => {
                          const oldText = pickDisplayValue(
                            change.oldDisplay,
                            change.oldValue,
                          );
                          const newText = pickDisplayValue(
                            change.newDisplay,
                            change.newValue,
                          );

                          return (
                            <TableRow key={key}>
                              <TableCell className="text-xs text-muted-foreground">
                                <div className="flex flex-wrap items-center gap-1">
                                  <span>{formatTableCellLabel(entry)}</span>
                                  {entry.tableCode !== 'header' &&
                                  entry.diffType === 'Insert' ? (
                                    <Badge
                                      variant="success"
                                      className="px-1 py-0 text-[10px]"
                                    >
                                      新增行
                                    </Badge>
                                  ) : entry.tableCode !== 'header' &&
                                    entry.diffType === 'Delete' ? (
                                    <Badge
                                      variant="destructive"
                                      className="px-1 py-0 text-[10px]"
                                    >
                                      删除行
                                    </Badge>
                                  ) : null}
                                </div>
                              </TableCell>
                              <TableCell className="text-xs font-medium text-foreground">
                                {change.fieldLabel || change.fieldCode}
                              </TableCell>
                              <TableCell className="text-xs">
                                {oldText !== null ? (
                                  <span className="inline-block rounded bg-destructive/10 px-1.5 py-0.5 text-destructive line-through">
                                    {oldText}
                                  </span>
                                ) : (
                                  <span className="text-muted-foreground">-</span>
                                )}
                              </TableCell>
                              <TableCell className="text-xs">
                                {newText !== null ? (
                                  <span className="inline-block rounded bg-emerald-50 px-1.5 py-0.5 font-medium text-emerald-700 dark:bg-emerald-950/60 dark:text-emerald-300">
                                    {newText}
                                  </span>
                                ) : (
                                  <span className="text-muted-foreground">-</span>
                                )}
                              </TableCell>
                            </TableRow>
                          );
                        })}
                      </TableBody>
                    </Table>
                  </div>
                ) : (
                  <p className="mt-3 text-xs text-muted-foreground">
                    该次「{batch.action}」操作无可见字段值变更（可能是纯粹操作或变更字段受权限策略隐藏）。
                  </p>
                )}
              </div>
            );
          })}
        </div>
      )}

      {totalPages > 1 ? (
        <div className="flex items-center justify-between text-xs text-muted-foreground">
          <span>
            第 {page} / {totalPages} 页
          </span>
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={page <= 1}
              onClick={() => setPage((p) => Math.max(1, p - 1))}
            >
              上一页
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={page >= totalPages}
              onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
            >
              下一页
            </Button>
          </div>
        </div>
      ) : null}
    </div>
  );
}
