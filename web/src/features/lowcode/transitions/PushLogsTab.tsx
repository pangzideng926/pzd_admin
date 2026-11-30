import { useMemo, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  ExternalLink,
  Loader2,
  Play,
  RefreshCw,
  RotateCcw,
  Search,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { SimpleSelect } from '@/components/ui/select';
import type { PushLogDto, PushLogListQuery } from '@/shared/lowcode';
import { lowcodeTransitionsApi } from './api';

const PUSH_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Success: { label: 'Success · 成功', variant: 'success' },
  Draft: { label: 'Draft · 草稿待补', variant: 'warning' },
  Failed: { label: 'Failed · 失败', variant: 'destructive' },
};

function InnerRouterLink({
  to,
  className,
  children,
  title,
}: {
  to: string;
  className?: string;
  children: ReactNode;
  title?: string;
}) {
  const navigate = useNavigate();
  return (
    <button
      type="button"
      title={title}
      className={className}
      onClick={() => navigate(to)}
    >
      {children}
    </button>
  );
}

function SafeNavigateLink({
  to,
  className,
  children,
  title,
}: {
  to: string;
  className?: string;
  children: ReactNode;
  title?: string;
}) {
  const inRouter = useInRouterContext();
  if (inRouter) {
    return (
      <InnerRouterLink to={to} className={className} title={title}>
        {children}
      </InnerRouterLink>
    );
  }
  return (
    <a href={to} className={className} title={title}>
      {children}
    </a>
  );
}

/**
 * 自动推单与定时执行记录页签
 */
export function PushLogsTab() {
  const queryClient = useQueryClient();

  const [ruleCodeInput, setRuleCodeInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [sourcePageInput, setSourcePageInput] = useState('');
  const [targetPageInput, setTargetPageInput] = useState('');

  const [appliedFilters, setAppliedFilters] = useState<
    Omit<PushLogListQuery, 'page' | 'pageSize'>
  >({});
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [retryingId, setRetryingId] = useState<string | null>(null);

  const logsQuery = useQuery({
    queryKey: ['lowcode-transitions', 'push-logs', page, pageSize, appliedFilters],
    queryFn: () =>
      lowcodeTransitionsApi.pushLogs({
        page,
        pageSize,
        ...appliedFilters,
      }),
  });

  const retryMutation = useMutation({
    mutationFn: (id: string) => lowcodeTransitionsApi.retryPushLog(id),
    onMutate: (id) => {
      setRetryingId(id);
    },
    onSuccess: async (res) => {
      toast.success(res?.message || '已触发手工重试');
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-transitions', 'push-logs'],
      });
    },
    onSettled: () => {
      setRetryingId(null);
    },
  });

  const scanMutation = useMutation({
    mutationFn: () => lowcodeTransitionsApi.scanSchedules(),
    onSuccess: async (res) => {
      const msg =
        res?.message ||
        `定时规则扫描完成（扫描 ${res?.rulesScanned ?? 0} 条，触发 ${res?.triggered ?? 0} 次）`;
      toast.success(msg);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-transitions', 'push-logs'],
      });
    },
  });

  const handleSearch = (e: React.FormEvent) => {
    e.preventDefault();
    setPage(1);
    setAppliedFilters({
      ruleCode: ruleCodeInput.trim() || undefined,
      status: statusInput || undefined,
      sourcePage: sourcePageInput.trim() || undefined,
      targetPage: targetPageInput.trim() || undefined,
    });
  };

  const handleReset = () => {
    setRuleCodeInput('');
    setStatusInput('');
    setSourcePageInput('');
    setTargetPageInput('');
    setPage(1);
    setAppliedFilters({});
  };

  const columns = useMemo<ColumnDef<PushLogDto>[]>(
    () => [
      {
        accessorKey: 'ruleCode',
        header: '规则编码',
        cell: ({ row }) => (
          <div className="space-y-0.5">
            <span className="font-mono text-xs font-medium text-foreground">
              {row.original.ruleCode}
            </span>
            <div className="text-[11px] text-muted-foreground">
              事件: {row.original.event}
            </div>
          </div>
        ),
      },
      {
        id: 'sourceDoc',
        header: '来源单据',
        cell: ({ row }) => (
          <div className="space-y-0.5 font-mono text-xs">
            <SafeNavigateLink
              to={`/lc/${encodeURIComponent(row.original.sourcePage)}/${encodeURIComponent(row.original.sourceId)}`}
              className="inline-flex items-center gap-1 text-primary hover:underline cursor-pointer"
              title="打开来源单据"
            >
              <span>
                {row.original.sourcePage}/{row.original.sourceId}
              </span>
              <ExternalLink className="h-3 w-3" />
            </SafeNavigateLink>
            {row.original.sourceLineId ? (
              <div className="text-[11px] text-muted-foreground">
                行: {row.original.sourceLineId}
              </div>
            ) : null}
          </div>
        ),
      },
      {
        id: 'targetDoc',
        header: '目标单据',
        cell: ({ row }) =>
          row.original.targetId ? (
            <SafeNavigateLink
              to={`/lc/${encodeURIComponent(row.original.targetPage)}/${encodeURIComponent(row.original.targetId)}`}
              className="inline-flex items-center gap-1 font-mono text-xs text-primary hover:underline cursor-pointer"
              title="查看生成的目标单据"
            >
              <span>
                {row.original.targetPage}/{row.original.targetId}
              </span>
              <ExternalLink className="h-3 w-3" />
            </SafeNavigateLink>
          ) : (
            <span className="font-mono text-xs text-muted-foreground">
              {row.original.targetPage} (未生成)
            </span>
          ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        cell: ({ row }) => {
          const meta = PUSH_STATUS_META[row.original.status] ?? {
            label: row.original.status,
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'depth',
        header: '深度 / 次数',
        cell: ({ row }) => (
          <span className="font-mono text-xs tabular-nums text-muted-foreground">
            depth={row.original.depth} · {row.original.attempts}次
          </span>
        ),
      },
      {
        accessorKey: 'error',
        header: '错误信息',
        cell: ({ row }) =>
          row.original.error ? (
            <span
              className="line-clamp-2 max-w-[240px] text-xs text-destructive"
              title={row.original.error}
            >
              {row.original.error}
            </span>
          ) : (
            <span className="text-xs text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'traceId',
        header: 'Trace ID',
        cell: ({ row }) =>
          row.original.traceId ? (
            <SafeNavigateLink
              to={`/system/logs?traceId=${encodeURIComponent(row.original.traceId)}`}
              className="inline-flex items-center gap-1 font-mono text-xs text-sky-600 hover:underline dark:text-sky-400 cursor-pointer"
              title="跳转到系统日志按 TraceId 排查"
            >
              <span>{row.original.traceId}</span>
              <ExternalLink className="h-3 w-3" />
            </SafeNavigateLink>
          ) : (
            <span className="text-xs text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'createdAt',
        header: '触发时间',
        cell: ({ row }) => (
          <span className="text-xs tabular-nums text-muted-foreground">
            {row.original.createdAt
              ? dayjs(row.original.createdAt).format('YYYY-MM-DD HH:mm:ss')
              : '-'}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        cell: ({ row }) => {
          const canRetry =
            row.original.status === 'Failed' || row.original.status === 'Draft';
          if (!canRetry) {
            return <span className="text-xs text-muted-foreground">-</span>;
          }
          const isRetrying = retryingId === row.original.id;
          return (
            <Auth code="lowcode:transition:other">
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-7 px-2 text-xs"
                disabled={isRetrying}
                aria-label={`重试 ${row.original.id}`}
                onClick={() => retryMutation.mutate(row.original.id)}
              >
                {isRetrying ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <RefreshCw className="h-3.5 w-3.5" />
                )}
                重试
              </Button>
            </Auth>
          );
        },
      },
    ],
    [retryingId, retryMutation],
  );

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3 rounded-xl border border-border bg-card p-3.5">
        <form
          onSubmit={handleSearch}
          className="flex flex-wrap items-center gap-2"
        >
          <Input
            aria-label="按规则编码筛选日志"
            className="h-9 w-40 text-xs font-mono"
            placeholder="规则编码"
            value={ruleCodeInput}
            onChange={(e) => setRuleCodeInput(e.target.value)}
          />
          <SimpleSelect
            aria-label="按推单状态筛选"
            className="h-9 w-36 text-xs"
            allowClear
            clearLabel="全部状态"
            value={statusInput}
            options={[
              { label: 'Success (成功)', value: 'Success' },
              { label: 'Draft (草稿待补)', value: 'Draft' },
              { label: 'Failed (失败)', value: 'Failed' },
            ]}
            onValueChange={setStatusInput}
          />
          <Input
            aria-label="按来源页筛选日志"
            className="h-9 w-36 text-xs font-mono"
            placeholder="来源页编码"
            value={sourcePageInput}
            onChange={(e) => setSourcePageInput(e.target.value)}
          />
          <Input
            aria-label="按目标页筛选日志"
            className="h-9 w-36 text-xs font-mono"
            placeholder="目标页编码"
            value={targetPageInput}
            onChange={(e) => setTargetPageInput(e.target.value)}
          />
          <Button type="submit" size="sm" variant="secondary">
            <Search className="h-3.5 w-3.5" />
            查询
          </Button>
          <Button type="button" size="sm" variant="ghost" onClick={handleReset}>
            <RotateCcw className="h-3.5 w-3.5" />
            重置
          </Button>
        </form>

        <Auth code="lowcode:transition:other">
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={scanMutation.isPending}
            onClick={() => scanMutation.mutate()}
          >
            {scanMutation.isPending ? (
              <Loader2 className="h-3.5 w-3.5 animate-spin" />
            ) : (
              <Play className="h-3.5 w-3.5" />
            )}
            立即扫描定时规则
          </Button>
        </Auth>
      </div>

      <DataTable
        data={logsQuery.data?.items ?? []}
        columns={columns}
        loading={logsQuery.isLoading}
        page={page}
        pageSize={pageSize}
        total={logsQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextSize) => {
          setPage(nextPage);
          setPageSize(nextSize);
        }}
        emptyText="暂无自动推单或定时触发执行记录"
      />
    </div>
  );
}
