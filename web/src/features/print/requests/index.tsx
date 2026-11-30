import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import dayjs from 'dayjs';
import { RotateCcw, Search } from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { printRequestsApi } from '../api';
import {
  getPrintTemplateTypeLabel,
  isLabelTemplateType,
  type PrintRequestDto,
  type PrintRequestPageQuery,
} from '../types';

interface FilterDraft {
  keyword: string;
  templateCode: string;
  bizType: string;
  bizId: string;
  status: string;
  isReprint: string;
  startTime: string;
  endTime: string;
}

const EMPTY_DRAFT: FilterDraft = {
  keyword: '',
  templateCode: '',
  bizType: '',
  bizId: '',
  status: '',
  isReprint: '',
  startTime: '',
  endTime: '',
};

const STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Submitted: { label: '已提交', variant: 'info' },
  Printed: { label: '已打印', variant: 'success' },
  Failed: { label: '打印失败', variant: 'destructive' },
};

function parseIsoBoundary(input: string): string | undefined {
  const trimmed = input.trim();
  if (!trimmed) {
    return undefined;
  }
  const parsed = dayjs(trimmed);
  return parsed.isValid() ? parsed.toISOString() : trimmed;
}

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function resolvePrintRequestBizIds(row: PrintRequestDto): string[] {
  if (Array.isArray(row.bizIds) && row.bizIds.length > 0) {
    return row.bizIds;
  }
  if (row.bizIdsJson) {
    try {
      const parsed = JSON.parse(row.bizIdsJson);
      if (Array.isArray(parsed)) {
        return parsed.map((item) => String(item)).filter(Boolean);
      }
    } catch {
      // Ignore malformed bizIdsJson
    }
  }
  return [];
}

export interface PrintRequestsPageProps {
  onNavigate?: (path: string) => void;
}

function PrintRequestsPageContent({ onNavigate }: PrintRequestsPageProps) {
  const inRouter = useInRouterContext();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<FilterDraft>(EMPTY_DRAFT);
  const [applied, setApplied] = useState<FilterDraft>(EMPTY_DRAFT);

  const queryParams = useMemo<PrintRequestPageQuery>(() => {
    const startTime = parseIsoBoundary(applied.startTime);
    const endTime = parseIsoBoundary(applied.endTime);
    return {
      page,
      pageSize,
      ...(applied.keyword.trim() ? { keyword: applied.keyword.trim() } : {}),
      ...(applied.templateCode.trim()
        ? { templateCode: applied.templateCode.trim() }
        : {}),
      ...(applied.bizType.trim() ? { bizType: applied.bizType.trim() } : {}),
      ...(applied.bizId.trim() ? { bizId: applied.bizId.trim() } : {}),
      ...(applied.status ? { status: applied.status } : {}),
      ...(applied.isReprint === 'true'
        ? { isReprint: true }
        : applied.isReprint === 'false'
          ? { isReprint: false }
          : {}),
      ...(startTime ? { startTime } : {}),
      ...(endTime ? { endTime } : {}),
    };
  }, [page, pageSize, applied]);

  const requestsQuery = useQuery({
    queryKey: ['print-requests', queryParams],
    queryFn: () => printRequestsApi.page(queryParams),
  });

  const handleSearch = () => {
    setPage(1);
    setApplied({ ...draft });
  };

  const handleReset = () => {
    setDraft(EMPTY_DRAFT);
    setApplied(EMPTY_DRAFT);
    setPage(1);
  };

  const goToLogsByTraceId = (traceId: string) => {
    const target = `/system/logs?traceId=${encodeURIComponent(traceId)}`;
    if (onNavigate) {
      onNavigate(target);
      return;
    }
    window.location.assign(target);
  };

  const columns = useMemo<ColumnDef<PrintRequestDto>[]>(
    () => [
      {
        accessorKey: 'requestId',
        header: '请求 ID / TraceId',
        size: 240,
        cell: ({ row }) => {
          const item = row.original;
          return (
            <div className="space-y-1">
              <code className="block max-w-[220px] truncate rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
                {item.requestId}
              </code>
              {item.traceId ? (
                <a
                  href={`/system/logs?traceId=${encodeURIComponent(item.traceId)}`}
                  onClick={(e) => {
                    if (inRouter || onNavigate) {
                      e.preventDefault();
                      goToLogsByTraceId(item.traceId!);
                    }
                  }}
                  title="点击跳转到审计日志按 TraceId 排查"
                  className="inline-flex items-center"
                >
                  <Badge
                    variant="info"
                    className="cursor-pointer font-mono text-[11px] hover:underline"
                  >
                    TraceId: {item.traceId}
                  </Badge>
                </a>
              ) : null}
            </div>
          );
        },
      },
      {
        accessorKey: 'templateCode',
        header: '打印模板',
        size: 210,
        cell: ({ row }) => {
          const item = row.original;
          return (
            <div className="space-y-1">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="font-medium text-foreground">
                  {item.templateName || item.templateCode}
                </span>
                <Badge
                  variant={
                    isLabelTemplateType(item.templateType)
                      ? 'indigo'
                      : 'outline'
                  }
                >
                  {getPrintTemplateTypeLabel(item.templateType)}
                </Badge>
              </div>
              <code className="block font-mono text-[11px] text-muted-foreground">
                {item.templateCode}
              </code>
            </div>
          );
        },
      },
      {
        accessorKey: 'bizType',
        header: '业务对象与单据/条码 ID',
        size: 230,
        cell: ({ row }) => {
          const item = row.original;
          const ids = resolvePrintRequestBizIds(item);
          return (
            <div className="space-y-1">
              <div className="text-xs font-medium text-foreground">
                {item.bizType || '-'}
              </div>
              {ids.length > 0 ? (
                <div
                  className="flex flex-wrap gap-1"
                  title={ids.join(', ')}
                >
                  {ids.slice(0, 3).map((bizId) => (
                    <Badge
                      key={bizId}
                      variant="secondary"
                      className="max-w-[140px] truncate font-mono text-[11px]"
                    >
                      {bizId}
                    </Badge>
                  ))}
                  {ids.length > 3 ? (
                    <Badge variant="outline" className="text-[11px]">
                      +{ids.length - 3}
                    </Badge>
                  ) : null}
                </div>
              ) : (
                <span className="text-xs text-muted-foreground">-</span>
              )}
            </div>
          );
        },
      },
      {
        accessorKey: 'copies',
        header: '份数 / 终端',
        size: 140,
        cell: ({ row }) => {
          const item = row.original;
          return (
            <div className="space-y-1 text-xs">
              <div className="font-medium tabular-nums">
                {item.copies} 份
              </div>
              <div className="flex items-center gap-1 text-muted-foreground">
                <Badge variant="outline" className="text-[11px]">
                  {item.terminal || 'Browser'}
                </Badge>
                {item.printer ? (
                  <span className="truncate">{item.printer}</span>
                ) : null}
              </div>
            </div>
          );
        },
      },
      {
        accessorKey: 'isReprint',
        header: '打印类型',
        size: 100,
        cell: ({ row }) =>
          row.original.isReprint ? (
            <Badge variant="warning">补打</Badge>
          ) : (
            <Badge variant="outline">普通打印</Badge>
          ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 105,
        cell: ({ row }) => {
          const meta = STATUS_META[row.original.status] ?? {
            label: row.original.status || '未知',
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'submittedBy',
        header: '提交人 / 时间',
        size: 175,
        cell: ({ row }) => {
          const item = row.original;
          return (
            <div className="space-y-0.5 text-xs">
              <div className="text-foreground">
                {item.submittedByName || item.submittedBy || '-'}
              </div>
              <div className="text-muted-foreground tabular-nums">
                {formatDateTime(item.submittedAt)}
              </div>
            </div>
          );
        },
      },
      {
        accessorKey: 'errorMessage',
        header: '错误信息',
        size: 200,
        cell: ({ row }) =>
          row.original.errorMessage ? (
            <span
              className="line-clamp-2 text-xs text-destructive"
              title={row.original.errorMessage}
            >
              {row.original.errorMessage}
            </span>
          ) : (
            <span className="text-xs text-muted-foreground">-</span>
          ),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [inRouter, onNavigate],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="打印记录查询"
        subtitle="审计追溯每次单据与条码标签打印请求、补打标记、状态流转及关联 TraceId"
      />

      <DataTable<PrintRequestDto>
        data={requestsQuery.data?.items ?? []}
        columns={columns}
        loading={requestsQuery.isLoading || requestsQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={requestsQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextPageSize) => {
          setPage(nextPage);
          setPageSize(nextPageSize);
        }}
        searchSlot={
          <div className="flex flex-wrap items-center gap-2">
            <Input
              aria-label="关键字筛选"
              placeholder="关键字（请求ID/模板/提交人）"
              value={draft.keyword}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, keyword: e.target.value }))
              }
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleSearch();
                }
              }}
              className="h-8 w-48 text-xs"
            />
            <Input
              aria-label="模板编码筛选"
              placeholder="模板编码"
              value={draft.templateCode}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, templateCode: e.target.value }))
              }
              className="h-8 w-36 text-xs"
            />
            <Input
              aria-label="业务类型筛选"
              placeholder="业务类型"
              value={draft.bizType}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, bizType: e.target.value }))
              }
              className="h-8 w-32 text-xs"
            />
            <Input
              aria-label="业务ID筛选"
              placeholder="单据/条码 ID"
              value={draft.bizId}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, bizId: e.target.value }))
              }
              className="h-8 w-36 text-xs"
            />
            <SimpleSelect
              aria-label="打印状态筛选"
              className="h-8 w-28 text-xs"
              value={draft.status}
              onValueChange={(val) =>
                setDraft((prev) => ({ ...prev, status: val }))
              }
              allowClear
              clearLabel="全部状态"
              options={[
                { label: '已提交', value: 'Submitted' },
                { label: '已打印', value: 'Printed' },
                { label: '打印失败', value: 'Failed' },
              ]}
            />
            <SimpleSelect
              aria-label="补打类型筛选"
              className="h-8 w-28 text-xs"
              value={draft.isReprint}
              onValueChange={(val) =>
                setDraft((prev) => ({ ...prev, isReprint: val }))
              }
              allowClear
              clearLabel="全部类型"
              options={[
                { label: '普通打印', value: 'false' },
                { label: '补打', value: 'true' },
              ]}
            />
            <Input
              aria-label="开始时间"
              type="datetime-local"
              value={draft.startTime}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, startTime: e.target.value }))
              }
              className="h-8 w-44 text-xs"
            />
            <Input
              aria-label="结束时间"
              type="datetime-local"
              value={draft.endTime}
              onChange={(e) =>
                setDraft((prev) => ({ ...prev, endTime: e.target.value }))
              }
              className="h-8 w-44 text-xs"
            />
            <Button size="sm" variant="secondary" onClick={handleSearch}>
              <Search className="h-3.5 w-3.5" />
              查询
            </Button>
            <Button size="sm" variant="ghost" onClick={handleReset}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </div>
        }
      />
    </div>
  );
}

function PrintRequestsPageWithRouter() {
  const navigate = useNavigate();
  return <PrintRequestsPageContent onNavigate={(path) => navigate(path)} />;
}

export default function PrintRequestsPage(props: PrintRequestsPageProps) {
  const inRouter = useInRouterContext();
  if (inRouter && !props.onNavigate) {
    return <PrintRequestsPageWithRouter />;
  }
  return <PrintRequestsPageContent {...props} />;
}
