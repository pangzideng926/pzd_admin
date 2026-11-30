import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  CheckCircle2,
  Loader2,
  Play,
  RotateCcw,
  Search,
  ShieldAlert,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { inventoryApi } from '../api';
import type {
  InvCheckQuery,
  InvCheckResultDto,
  InvCheckRunSummaryDto,
} from '../types';
import {
  INVENTORY_CHECK_RULE_META,
  INVENTORY_CHECK_STATUS_META,
  INVENTORY_PERMISSIONS,
  formatDateTime,
  formatQty,
} from '../utils';

interface CheckFilterDraft {
  runId: string;
  ruleCode: string;
  status: string;
  dateFrom: string;
  dateTo: string;
}

const EMPTY_FILTER: CheckFilterDraft = {
  runId: '',
  ruleCode: '',
  status: '',
  dateFrom: '',
  dateTo: '',
};

export default function InventoryChecksPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.CheckSelect);
  const canRun = auth.hasPermission(INVENTORY_PERMISSIONS.CheckRun);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<CheckFilterDraft>(EMPTY_FILTER);
  const [applied, setApplied] = useState<CheckFilterDraft>(EMPTY_FILTER);
  const [lastRunSummary, setLastRunSummary] =
    useState<InvCheckRunSummaryDto | null>(null);

  const queryParams = useMemo<InvCheckQuery>(
    () => ({
      page,
      pageSize,
      ...(applied.runId.trim() ? { runId: applied.runId.trim() } : {}),
      ...(applied.ruleCode ? { ruleCode: applied.ruleCode } : {}),
      ...(applied.status ? { status: applied.status } : {}),
      ...(applied.dateFrom ? { dateFrom: applied.dateFrom } : {}),
      ...(applied.dateTo ? { dateTo: applied.dateTo } : {}),
    }),
    [page, pageSize, applied],
  );

  const checksQuery = useQuery({
    queryKey: ['inv-checks', queryParams],
    queryFn: () => inventoryApi.listChecks(queryParams),
    enabled: canSelect,
  });

  const runMutation = useMutation({
    mutationFn: () => inventoryApi.runChecks(),
    onSuccess: (summary) => {
      setLastRunSummary(summary);
      setPage(1);
      setDraft((d) => ({ ...d, runId: summary.runId }));
      setApplied((d) => ({ ...d, runId: summary.runId }));
      queryClient.invalidateQueries({ queryKey: ['inv-checks'] });
      queryClient.invalidateQueries({ queryKey: ['inv-balances'] });
      if (summary.mismatchCount > 0) {
        toast.warning(
          `核对完成：共核对 ${summary.totalChecked} 项，发现 ${summary.mismatchCount} 项差异，已标为待核 ${summary.needsCheckMarkedCount} 项`,
        );
      } else {
        toast.success(
          `核对完成：共核对 ${summary.totalChecked} 项，账实与分层完全一致`,
        );
      }
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '执行一致性核对失败');
    },
  });

  const items = useMemo(
    () => checksQuery.data?.items ?? [],
    [checksQuery.data?.items],
  );

  const summaryDisplay = useMemo(() => {
    if (lastRunSummary) {
      return lastRunSummary;
    }
    const mismatchCount = items.filter((r) => r.status === 'mismatch').length;
    const needsCheckMarkedCount = items.filter((r) => r.markedNeedsCheck).length;
    const latest = items[0];
    return {
      runId: latest?.runId ?? '-',
      checkedAt: latest?.checkedAt ?? '',
      totalChecked: checksQuery.data?.total ?? items.length,
      mismatchCount,
      needsCheckMarkedCount,
    };
  }, [lastRunSummary, items, checksQuery.data?.total]);

  const handleSearch = () => {
    setPage(1);
    setApplied(draft);
  };

  const handleReset = () => {
    setPage(1);
    setDraft(EMPTY_FILTER);
    setApplied(EMPTY_FILTER);
    setLastRunSummary(null);
  };

  const columns: ColumnDef<InvCheckResultDto>[] = [
    {
      accessorKey: 'ruleCode',
      header: '核对规则',
      cell: ({ row }) => {
        const meta = INVENTORY_CHECK_RULE_META[row.original.ruleCode];
        return (
          <div className="text-xs space-y-0.5">
            <Badge variant="indigo" className="font-mono">
              {row.original.ruleCode}
            </Badge>
            {meta ? (
              <div className="text-muted-foreground">{meta.title}</div>
            ) : null}
          </div>
        );
      },
    },
    {
      id: 'status',
      header: '核对状态',
      cell: ({ row }) => {
        const r = row.original;
        const meta = INVENTORY_CHECK_STATUS_META[r.status];
        return (
          <div className="flex flex-wrap items-center gap-1">
            <Badge variant={meta?.variant ?? 'outline'}>
              {r.status === 'pass' ? (
                <CheckCircle2 className="h-3 w-3" />
              ) : (
                <AlertTriangle className="h-3 w-3" />
              )}
              {meta?.label ?? r.status}
            </Badge>
            {r.markedNeedsCheck ? (
              <Badge variant="destructive">
                <ShieldAlert className="h-3 w-3" />
                待核
              </Badge>
            ) : null}
          </div>
        );
      },
    },
    {
      id: 'dimension',
      header: '物料 / 仓位 / 批号',
      cell: ({ row }) => {
        const r = row.original;
        return (
          <div className="text-xs">
            <div className="font-medium">
              <span className="font-mono">{r.materialCode || '-'}</span>{' '}
              {r.materialName || ''}
            </div>
            <div className="text-muted-foreground">
              {r.warehouseName || '-'} / {r.locationCode || '-'} · 批号：
              <span className="font-mono">{r.lotNo || '-'}</span>
            </div>
          </div>
        );
      },
    },
    {
      accessorKey: 'balanceQty',
      header: '账面值 (inv_balance)',
      cell: ({ row }) => (
        <span className="tabular-nums text-xs">
          {formatQty(row.original.balanceQty)}
        </span>
      ),
    },
    {
      accessorKey: 'actualQty',
      header: '实算值',
      cell: ({ row }) => (
        <span className="font-semibold tabular-nums text-xs">
          {formatQty(row.original.actualQty)}
        </span>
      ),
    },
    {
      id: 'diff',
      header: '差额 / 方向',
      cell: ({ row }) => {
        const r = row.original;
        const hasDiff = r.diffQty !== 0 || r.status === 'mismatch';
        return (
          <div className="text-xs tabular-nums">
            <span
              className={
                hasDiff
                  ? 'font-bold text-destructive'
                  : 'text-muted-foreground'
              }
            >
              {r.diffQty > 0 ? `+${formatQty(r.diffQty)}` : formatQty(r.diffQty)}
            </span>
            {r.direction ? (
              <span className="ml-1.5 text-muted-foreground">
                ({r.direction})
              </span>
            ) : null}
          </div>
        );
      },
    },
    {
      accessorKey: 'detailMessage',
      header: '核对说明',
      cell: ({ row }) => (
        <span className="text-xs text-muted-foreground">
          {row.original.detailMessage || '-'}
        </span>
      ),
    },
    {
      id: 'meta',
      header: '批次 / 时间 / TraceId',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono text-[11px]">{row.original.runId}</div>
          <div className="text-muted-foreground">
            {formatDateTime(row.original.checkedAt)}
          </div>
          {row.original.traceId ? (
            <div className="font-mono text-[11px] text-muted-foreground">
              {row.original.traceId}
            </div>
          ) : null}
        </div>
      ),
    },
  ];

  return (
    <div className="space-y-4">
      <PageHeader
        title="库存一致性核对"
        subtitle="每日自动及手动执行 C-01～C-04 分层与账实核对，异常维度自动标为“待核”且不静默修正。"
        actions={
          canRun ? (
            <Button
              type="button"
              disabled={runMutation.isPending}
              onClick={() => runMutation.mutate()}
            >
              {runMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <Play className="h-4 w-4" />
              )}
              手动执行核对
            </Button>
          ) : null
        }
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无查询权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:check:select</code> 权限，无法查看核对结果。
          </AlertDescription>
        </Alert>
      ) : (
        <>
          <div
            className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4"
            data-testid="check-summary-cards"
          >
            <Card>
              <CardContent className="p-4">
                <div className="text-xs text-muted-foreground">
                  {lastRunSummary ? '本次执行批次' : '最近核对批次'}
                </div>
                <div className="mt-1 truncate font-mono text-sm font-semibold">
                  {summaryDisplay.runId || '-'}
                </div>
                <div className="mt-1 text-xs text-muted-foreground">
                  {summaryDisplay.checkedAt
                    ? formatDateTime(summaryDisplay.checkedAt)
                    : '暂无执行记录'}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="p-4">
                <div className="text-xs text-muted-foreground">核对总项数</div>
                <div className="mt-1 text-2xl font-bold tabular-nums">
                  {summaryDisplay.totalChecked}
                </div>
                <div className="mt-1 text-xs text-muted-foreground">
                  覆盖 C-01 ～ C-04 规则
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="p-4">
                <div className="text-xs text-muted-foreground">不一致差异项</div>
                <div
                  className={`mt-1 text-2xl font-bold tabular-nums ${
                    summaryDisplay.mismatchCount > 0
                      ? 'text-destructive'
                      : 'text-emerald-600 dark:text-emerald-400'
                  }`}
                >
                  {summaryDisplay.mismatchCount}
                </div>
                <div className="mt-1 text-xs text-muted-foreground">
                  {summaryDisplay.mismatchCount > 0
                    ? '请检查差额并安排盘点调整'
                    : '当前无账实/分层差异'}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="p-4">
                <div className="text-xs text-muted-foreground">标记“待核”数</div>
                <div
                  className={`mt-1 text-2xl font-bold tabular-nums ${
                    summaryDisplay.needsCheckMarkedCount > 0
                      ? 'text-amber-600 dark:text-amber-400'
                      : 'text-muted-foreground'
                  }`}
                >
                  {summaryDisplay.needsCheckMarkedCount}
                </div>
                <div className="mt-1 text-xs text-muted-foreground">
                  待核行出库分配可用量按 0 计算
                </div>
              </CardContent>
            </Card>
          </div>

          <DataTable
            data={items}
            columns={columns}
            loading={checksQuery.isLoading}
            page={page}
            pageSize={pageSize}
            total={checksQuery.data?.total ?? 0}
            onPageChange={(nextPage, nextSize) => {
              setPage(nextPage);
              setPageSize(nextSize);
            }}
            emptyText="暂无符合条件的一致性核对结果"
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <SimpleSelect
                  aria-label="筛选核对规则"
                  className="w-48"
                  allowClear
                  clearLabel="全部规则"
                  value={draft.ruleCode}
                  onValueChange={(v) =>
                    setDraft((d) => ({ ...d, ruleCode: v }))
                  }
                  placeholder="全部规则"
                  options={Object.values(INVENTORY_CHECK_RULE_META).map(
                    (rule) => ({
                      value: rule.code,
                      label: `${rule.code} · ${rule.title}`,
                    }),
                  )}
                />
                <SimpleSelect
                  aria-label="筛选核对状态"
                  className="w-32"
                  allowClear
                  clearLabel="全部状态"
                  value={draft.status}
                  onValueChange={(v) => setDraft((d) => ({ ...d, status: v }))}
                  placeholder="全部状态"
                  options={[
                    { value: 'pass', label: '一致' },
                    { value: 'mismatch', label: '不一致' },
                  ]}
                />
                <Input
                  aria-label="执行批次 ID"
                  className="w-44 font-mono"
                  placeholder="执行批次 RunId..."
                  value={draft.runId}
                  onChange={(e) =>
                    setDraft((d) => ({ ...d, runId: e.target.value }))
                  }
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') handleSearch();
                  }}
                />
                <Input
                  aria-label="开始日期"
                  type="date"
                  className="w-36"
                  value={draft.dateFrom}
                  onChange={(e) =>
                    setDraft((d) => ({ ...d, dateFrom: e.target.value }))
                  }
                />
                <Input
                  aria-label="结束日期"
                  type="date"
                  className="w-36"
                  value={draft.dateTo}
                  onChange={(e) =>
                    setDraft((d) => ({ ...d, dateTo: e.target.value }))
                  }
                />
                <Button type="button" size="sm" onClick={handleSearch}>
                  <Search className="h-3.5 w-3.5" />
                  查询
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  onClick={handleReset}
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  重置
                </Button>
              </div>
            }
          />
        </>
      )}
    </div>
  );
}
