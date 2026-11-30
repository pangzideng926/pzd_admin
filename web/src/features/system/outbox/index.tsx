import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Eye,
  Loader2,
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
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { outboxApi } from './api';
import { OutboxStatus, type OutboxDto, type OutboxQuery } from './types';

const STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  [OutboxStatus.Pending]: { label: '待处理', variant: 'warning' },
  [OutboxStatus.Processed]: { label: '已处理', variant: 'success' },
  [OutboxStatus.Failed]: { label: '失败', variant: 'destructive' },
};

interface FilterDraft {
  status: string;
  type: string;
  traceId: string;
  bizKey: string;
  keyword: string;
}

const EMPTY_DRAFT: FilterDraft = {
  status: '',
  type: '',
  traceId: '',
  bizKey: '',
  keyword: '',
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function formatJsonSafely(value?: string | null): string {
  if (!value || !value.trim()) {
    return '-';
  }
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
}

function OutboxPageContent({
  onNavigate,
}: {
  onNavigate?: (path: string) => void;
}) {
  const queryClient = useQueryClient();

  const [draft, setDraft] = useState<FilterDraft>(EMPTY_DRAFT);
  const [query, setQuery] = useState<OutboxQuery>({ page: 1, pageSize: 10 });
  const [detailRecord, setDetailRecord] = useState<OutboxDto | null>(null);

  const pageQuery = useQuery({
    queryKey: ['outbox', query],
    queryFn: () => outboxApi.page(query),
  });

  const detailQuery = useQuery({
    queryKey: ['outbox', 'detail', detailRecord?.id],
    queryFn: () => outboxApi.get(detailRecord!.id),
    enabled: Boolean(detailRecord),
  });

  const retryMutation = useMutation({
    mutationFn: (id: string) => outboxApi.retry(id),
    onSuccess: async (updated) => {
      toast.success('已触发消息重试');
      if (detailRecord && detailRecord.id === updated.id) {
        setDetailRecord(updated);
      }
      await queryClient.invalidateQueries({ queryKey: ['outbox'] });
    },
  });

  const goToLogsByTraceId = (traceId: string) => {
    const target = `/system/logs?traceId=${encodeURIComponent(traceId)}`;
    if (onNavigate) {
      onNavigate(target);
    } else {
      window.location.assign(target);
    }
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      ...(draft.status ? { status: draft.status } : {}),
      ...(draft.type.trim() ? { type: draft.type.trim() } : {}),
      ...(draft.traceId.trim() ? { traceId: draft.traceId.trim() } : {}),
      ...(draft.bizKey.trim() ? { bizKey: draft.bizKey.trim() } : {}),
      ...(draft.keyword.trim() ? { keyword: draft.keyword.trim() } : {}),
    }));
  };

  const handleReset = () => {
    setDraft(EMPTY_DRAFT);
    setQuery((prev) => ({ page: 1, pageSize: prev.pageSize ?? 10 }));
  };

  const columns = useMemo<ColumnDef<OutboxDto>[]>(
    () => [
      {
        accessorKey: 'status',
        header: '状态',
        size: 100,
        cell: ({ row }) => {
          const meta = STATUS_META[row.original.status] ?? {
            label: row.original.status,
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'type',
        header: '消息类型',
        size: 180,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
            {row.original.type}
          </code>
        ),
      },
      {
        accessorKey: 'traceId',
        header: 'TraceId',
        size: 180,
        cell: ({ row }) =>
          row.original.traceId ? (
            <button
              type="button"
              onClick={() => goToLogsByTraceId(row.original.traceId!)}
              className="cursor-pointer rounded bg-sky-50 px-1.5 py-0.5 font-mono text-xs text-sky-700 underline-offset-2 hover:underline dark:bg-sky-950/60 dark:text-sky-300"
              title="点击跳转到审计日志按 TraceId 排查"
            >
              {row.original.traceId}
            </button>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'bizKey',
        header: '业务键',
        size: 150,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.bizKey || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'attempts',
        header: '重试次数',
        size: 95,
        cell: ({ row }) => (
          <span className="tabular-nums">{row.original.attempts}</span>
        ),
      },
      {
        accessorKey: 'nextRetryAt',
        header: '下次重试时间',
        size: 170,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs text-muted-foreground">
            {formatDateTime(row.original.nextRetryAt)}
          </span>
        ),
      },
      {
        accessorKey: 'error',
        header: '错误摘要',
        size: 220,
        cell: ({ row }) => (
          <span
            className="line-clamp-1 text-xs text-destructive"
            title={row.original.error ?? undefined}
          >
            {row.original.error || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'createdAt',
        header: '创建时间',
        size: 170,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 145,
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            <Button
              variant="ghost"
              size="sm"
              className="h-7 px-2 text-xs text-primary hover:text-primary"
              onClick={() => setDetailRecord(row.original)}
            >
              <Eye className="h-3.5 w-3.5" />
              详情
            </Button>
            {row.original.status === OutboxStatus.Failed ? (
              <Auth code="system:outbox:other">
                <Button
                  variant="ghost"
                  size="sm"
                  className="h-7 px-2 text-xs text-amber-600 hover:text-amber-700"
                  disabled={retryMutation.isPending}
                  onClick={() => retryMutation.mutate(row.original.id)}
                >
                  <RefreshCw className="h-3.5 w-3.5" />
                  重试
                </Button>
              </Auth>
            ) : null}
          </div>
        ),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [retryMutation.isPending],
  );

  const resolvedDetail = detailQuery.data ?? detailRecord;

  return (
    <div className="space-y-4">
      <PageHeader
        title="Outbox 后台消息"
        subtitle="查看异步可靠消息投递状态、关联 TraceId 追踪及失败消息手动重试"
      />

      <DataTable<OutboxDto>
        data={pageQuery.data?.items ?? []}
        columns={columns}
        loading={pageQuery.isLoading || pageQuery.isFetching}
        page={query.page ?? 1}
        pageSize={query.pageSize ?? 10}
        total={pageQuery.data?.total ?? 0}
        onPageChange={(page, pageSize) =>
          setQuery((prev) => ({ ...prev, page, pageSize }))
        }
        searchSlot={
          <form className="flex flex-wrap items-center gap-2" onSubmit={handleSearch}>
            <SimpleSelect
              aria-label="状态筛选"
              className="h-8 w-32 text-xs"
              allowClear
              clearLabel="全部状态"
              placeholder="状态"
              value={draft.status}
              options={[
                { value: OutboxStatus.Pending, label: '待处理 (Pending)' },
                { value: OutboxStatus.Processed, label: '已处理 (Processed)' },
                { value: OutboxStatus.Failed, label: '失败 (Failed)' },
              ]}
              onValueChange={(val) => setDraft((prev) => ({ ...prev, status: val }))}
            />

            <Input
              aria-label="消息类型"
              value={draft.type}
              onChange={(e) => setDraft((prev) => ({ ...prev, type: e.target.value }))}
              placeholder="消息类型 type"
              className="h-8 w-40 text-xs"
            />

            <Input
              aria-label="TraceId 筛选"
              value={draft.traceId}
              onChange={(e) => setDraft((prev) => ({ ...prev, traceId: e.target.value }))}
              placeholder="TraceId"
              className="h-8 w-44 text-xs"
            />

            <Input
              aria-label="业务键筛选"
              value={draft.bizKey}
              onChange={(e) => setDraft((prev) => ({ ...prev, bizKey: e.target.value }))}
              placeholder="业务键 bizKey"
              className="h-8 w-36 text-xs"
            />

            <div className="relative w-44">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="关键字"
                value={draft.keyword}
                onChange={(e) => setDraft((prev) => ({ ...prev, keyword: e.target.value }))}
                placeholder="关键字搜索"
                className="h-8 pl-8 text-xs"
              />
            </div>

            <Button type="submit" variant="secondary" size="sm">
              查询
            </Button>
            <Button type="button" variant="ghost" size="sm" onClick={handleReset}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </form>
        }
      />

      <Sheet
        open={Boolean(detailRecord)}
        onOpenChange={(open) => {
          if (!open) {
            setDetailRecord(null);
          }
        }}
      >
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>Outbox 消息详情</SheetTitle>
            <SheetDescription>查看完整 Payload、执行异常与投递状态</SheetDescription>
          </SheetHeader>

          <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
            {detailQuery.isLoading && !resolvedDetail ? (
              <div className="flex h-40 items-center justify-center gap-2 text-sm text-muted-foreground">
                <Loader2 className="h-4 w-4 animate-spin" />
                <span>正在加载消息详情...</span>
              </div>
            ) : resolvedDetail ? (
              <>
                <dl className="grid grid-cols-1 divide-y divide-border overflow-hidden rounded-lg border border-border sm:grid-cols-2 sm:divide-x">
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">消息 ID</dt>
                    <dd className="font-mono text-xs">{resolvedDetail.id}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">状态</dt>
                    <dd>
                      <Badge
                        variant={
                          STATUS_META[resolvedDetail.status]?.variant ?? 'secondary'
                        }
                      >
                        {STATUS_META[resolvedDetail.status]?.label ?? resolvedDetail.status}
                      </Badge>
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">消息类型</dt>
                    <dd className="font-mono text-xs break-all">{resolvedDetail.type}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">业务键</dt>
                    <dd className="font-mono text-xs">{resolvedDetail.bizKey || '-'}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm sm:col-span-2">
                    <dt className="text-xs font-medium text-muted-foreground">TraceId</dt>
                    <dd>
                      {resolvedDetail.traceId ? (
                        <button
                          type="button"
                          onClick={() => goToLogsByTraceId(resolvedDetail.traceId!)}
                          className="cursor-pointer font-mono text-xs text-sky-700 underline-offset-2 hover:underline dark:text-sky-300"
                        >
                          {resolvedDetail.traceId}
                        </button>
                      ) : (
                        '-'
                      )}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">重试次数</dt>
                    <dd className="tabular-nums">{resolvedDetail.attempts}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">下次重试时间</dt>
                    <dd className="tabular-nums text-xs">
                      {formatDateTime(resolvedDetail.nextRetryAt)}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">处理时间</dt>
                    <dd className="tabular-nums text-xs">
                      {formatDateTime(resolvedDetail.processedAt)}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">创建时间</dt>
                    <dd className="tabular-nums text-xs">
                      {formatDateTime(resolvedDetail.createdAt)}
                    </dd>
                  </div>
                </dl>

                <div className="space-y-1.5">
                  <h4 className="text-sm font-semibold text-foreground">Payload JSON</h4>
                  <pre
                    data-testid="outbox-payload-json"
                    className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
                  >
                    {formatJsonSafely(resolvedDetail.payloadJson)}
                  </pre>
                </div>

                <div className="space-y-1.5">
                  <h4 className="text-sm font-semibold text-foreground">错误信息</h4>
                  <pre
                    data-testid="outbox-error-detail"
                    className="max-h-56 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-destructive"
                  >
                    {resolvedDetail.error || '-'}
                  </pre>
                </div>

                {resolvedDetail.status === OutboxStatus.Failed ? (
                  <Auth code="system:outbox:other">
                    <div className="flex justify-end pt-2">
                      <Button
                        variant="default"
                        disabled={retryMutation.isPending}
                        onClick={() => retryMutation.mutate(resolvedDetail.id)}
                      >
                        <RefreshCw className="h-4 w-4" />
                        {retryMutation.isPending ? '重试中...' : '手动重试'}
                      </Button>
                    </div>
                  </Auth>
                ) : null}
              </>
            ) : null}
          </div>
        </SheetContent>
      </Sheet>
    </div>
  );
}

function OutboxPageWithRouter() {
  const navigate = useNavigate();
  return <OutboxPageContent onNavigate={(path) => navigate(path)} />;
}

export default function OutboxPage() {
  const inRouter = useInRouterContext();
  return inRouter ? <OutboxPageWithRouter /> : <OutboxPageContent />;
}
