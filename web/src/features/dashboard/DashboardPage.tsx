import { useMemo, useState, type ComponentType } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowDownToLine,
  ArrowLeftRight,
  ArrowRight,
  ArrowUpFromLine,
  BarChart3,
  CheckCircle2,
  ClipboardCheck,
  Clock,
  FileCheck2,
  FilePenLine,
  KeyRound,
  Layers,
  ListTodo,
  PackageCheck,
  PackageSearch,
  Printer,
  RefreshCw,
  Rocket,
  ShieldAlert,
  ShieldCheck,
  SlidersHorizontal,
  TrendingUp,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { onboardingApi } from '@/features/onboarding/api';
import { dashboardApi } from './api';
import {
  formatChangeTypeLabel,
  formatDirectionLabel,
  formatDocTypeLabel,
  formatStatusLabel,
  formatSummaryText,
  formatTodoCardTitle,
} from './labels';
import type {
  DashboardDailyInOutDto,
  DashboardTodoCardDto,
} from './types';

interface QuickActionDef {
  title: string;
  desc: string;
  path: string;
  permission?: string;
  icon: ComponentType<{ className?: string }>;
  tone: string;
}

const ALL_QUICK_ACTIONS: QuickActionDef[] = [
  {
    title: '新客户初始化向导',
    desc: '按步骤设置组织、仓位、物料、客商与期初库存（专用期初单建账）。',
    path: '/onboarding',
    icon: Rocket,
    tone: 'bg-indigo-500/10 text-indigo-600 dark:text-indigo-400',
  },
  {
    title: '库存余额查询',
    desc: '按仓库、库位、批号实时检索库存余量并下钻追溯流水与锁定。',
    path: '/inventory/balances',
    permission: 'inv:balance:select',
    icon: PackageSearch,
    tone: 'bg-sky-500/10 text-sky-600 dark:text-sky-400',
  },
  {
    title: '出入库流水',
    desc: '核对每日各单据类型的库存变动明细、操作员及追溯号。',
    path: '/inventory/ledger',
    permission: 'inv:ledger:select',
    icon: ArrowLeftRight,
    tone: 'bg-emerald-500/10 text-emerald-600 dark:text-emerald-400',
  },
  {
    title: '不合格品评审',
    desc: '处理质量冻结区不合格品，三选一生成退货、让步接收或报废单据。',
    path: '/quality/nonconforming',
    permission: 'qm:review:select',
    icon: ShieldAlert,
    tone: 'bg-rose-500/10 text-rose-600 dark:text-rose-400',
  },
  {
    title: '协作与待办任务',
    desc: '查看、认领并处理指派给本人或本角色的业务协作任务。',
    path: '/system/tasks',
    icon: ListTodo,
    tone: 'bg-violet-500/10 text-violet-600 dark:text-violet-400',
  },
  {
    title: '系统参数配置',
    desc: '调整超收比例、FIFO 管控、自动审核与临期预警天数等参数。',
    path: '/system/params',
    permission: 'system:param:select',
    icon: SlidersHorizontal,
    tone: 'bg-amber-500/10 text-amber-600 dark:text-amber-400',
  },
  {
    title: '低代码页面配置',
    desc: '维护业务表单字段、工作流流转与列表查询方案配置。',
    path: '/lc/pages',
    permission: 'lowcode:page:select',
    icon: FilePenLine,
    tone: 'bg-indigo-500/10 text-indigo-600 dark:text-indigo-400',
  },
  {
    title: '角色与权限配置',
    desc: '管理角色菜单权限、数据范围以及表字段级可见性。',
    path: '/system/roles',
    permission: 'system:role:select',
    icon: ShieldCheck,
    tone: 'bg-teal-500/10 text-teal-600 dark:text-teal-400',
  },
  {
    title: '打印模板中心',
    desc: '设计 A4/A5 套打模板与条码标签模板并绑定单据打印。',
    path: '/print/templates',
    permission: 'print:template:select',
    icon: Printer,
    tone: 'bg-rose-500/10 text-rose-600 dark:text-rose-400',
  },
];

const TODO_VISUAL_META: Record<
  string,
  { icon: ComponentType<{ className?: string }>; tone: string }
> = {
  pending_receive: {
    icon: PackageCheck,
    tone: 'bg-indigo-500/10 text-indigo-600 dark:text-indigo-400',
  },
  pending_audit: {
    icon: FileCheck2,
    tone: 'bg-amber-500/10 text-amber-600 dark:text-amber-400',
  },
  pending_transfer_in: {
    icon: ArrowLeftRight,
    tone: 'bg-cyan-500/10 text-cyan-600 dark:text-cyan-400',
  },
  pending_iqc: {
    icon: ClipboardCheck,
    tone: 'bg-rose-500/10 text-rose-600 dark:text-rose-400',
  },
  pending_mrb: {
    icon: ShieldAlert,
    tone: 'bg-rose-500/10 text-rose-600 dark:text-rose-400',
  },
  my_tasks: {
    icon: ListTodo,
    tone: 'bg-emerald-500/10 text-emerald-600 dark:text-emerald-400',
  },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(2).replace(/\.?0+$/, '');
}

function formatDateOnly(iso: string): string {
  if (!iso) return '-';
  return iso.slice(0, 10);
}

function InOutTrendChart({ series }: { series: DashboardDailyInOutDto[] }) {
  const maxVal = Math.max(
    1,
    ...series.map((d) => Math.max(d.inQty, d.outQty)),
  );
  const width = 640;
  const height = 210;
  const padLeft = 36;
  const padRight = 14;
  const padTop = 18;
  const padBottom = 34;
  const plotW = width - padLeft - padRight;
  const plotH = height - padTop - padBottom;
  const count = Math.max(series.length, 1);
  const slotW = plotW / count;
  const barW = Math.max(4, Math.min(18, slotW * 0.34));
  const labelEvery = count > 14 ? Math.ceil(count / 7) : count > 7 ? 2 : 1;

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-muted-foreground">
        <span>每日出入库数量趋势</span>
        <div className="flex items-center gap-4">
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-xs bg-emerald-500" />
            入库总量
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-xs bg-amber-500" />
            出库总量
          </span>
        </div>
      </div>

      <svg
        role="img"
        aria-label="每日出入库趋势图"
        viewBox={`0 0 ${width} ${height}`}
        className="h-52 w-full overflow-visible rounded-lg border border-border/60 bg-muted/15 p-1"
      >
        {[0, 0.5, 1].map((ratio) => {
          const y = padTop + plotH * (1 - ratio);
          const tick = formatQty(maxVal * ratio);
          return (
            <g key={ratio}>
              <line
                x1={padLeft}
                x2={width - padRight}
                y1={y}
                y2={y}
                stroke="currentColor"
                strokeOpacity={0.12}
                strokeDasharray={ratio === 0 ? undefined : '3 3'}
              />
              <text
                x={padLeft - 6}
                y={y + 3}
                textAnchor="end"
                fontSize={10}
                className="fill-muted-foreground"
              >
                {tick}
              </text>
            </g>
          );
        })}

        {series.map((d, idx) => {
          const cx = padLeft + idx * slotW + slotW / 2;
          const inH = (d.inQty / maxVal) * plotH;
          const outH = (d.outQty / maxVal) * plotH;
          const inY = padTop + plotH - inH;
          const outY = padTop + plotH - outH;
          const showLabel = idx % labelEvery === 0 || idx === series.length - 1;

          return (
            <g key={d.date}>
              <rect
                x={cx - barW - 1}
                y={inY}
                width={barW}
                height={Math.max(inH, d.inQty > 0 ? 2 : 0)}
                rx={2}
                className="fill-emerald-500/85 transition-opacity hover:opacity-80"
              >
                <title>{`${d.date} 入库: ${formatQty(d.inQty)}（其他入库 ${formatQty(d.otherInQty)}）`}</title>
              </rect>
              <rect
                x={cx + 1}
                y={outY}
                width={barW}
                height={Math.max(outH, d.outQty > 0 ? 2 : 0)}
                rx={2}
                className="fill-amber-500/85 transition-opacity hover:opacity-80"
              >
                <title>{`${d.date} 出库: ${formatQty(d.outQty)}（其他出库 ${formatQty(d.otherOutQty)}）`}</title>
              </rect>
              {showLabel ? (
                <text
                  x={cx}
                  y={height - 12}
                  textAnchor="middle"
                  fontSize={10}
                  className="fill-muted-foreground"
                >
                  {d.date.slice(5)}
                </text>
              ) : null}
            </g>
          );
        })}
      </svg>
    </div>
  );
}

export default function DashboardPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const user = useAuthStore((s) => s.user);
  const activeTenantId = useAuthStore((s) => s.activeTenantId);
  const menus = useAuthStore((s) => s.menus);

  const [reportDays, setReportDays] = useState<7 | 30>(7);
  const [selectedAlertTab, setSelectedAlertTab] = useState<string | null>(null);

  const overviewQuery = useQuery({
    queryKey: ['dashboard-overview', reportDays],
    queryFn: () => dashboardApi.getOverview(reportDays),
  });

  const onboardingQuery = useQuery({
    queryKey: ['onboarding-status'],
    queryFn: () => onboardingApi.getStatus(),
  });

  const dismissOnboardingMutation = useMutation({
    mutationFn: () => onboardingApi.dismiss(),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['onboarding-status'] });
    },
  });

  const overview = overviewQuery.data;

  const fallbackRoleLabel = user?.isSuperAdmin
    ? '平台超级管理员'
    : user?.isTenantAdmin
      ? '租户管理员'
      : '普通用户';

  const displayRoleSummary = overview?.roleSummary || fallbackRoleLabel;
  const todos: DashboardTodoCardDto[] = overview?.todos ?? [];
  const totalTodoCount = todos.reduce((sum, t) => sum + t.count, 0);
  const totalAlertCount =
    (overview?.lowStockTotal ?? 0) +
    (overview?.expiringTotal ?? 0) +
    (overview?.overdueDocTotal ?? 0);

  const canViewInvAlerts = overview?.canViewInventoryAlerts ?? false;
  const activeAlertTab =
    selectedAlertTab &&
    (canViewInvAlerts || selectedAlertTab === 'overdue')
      ? selectedAlertTab
      : canViewInvAlerts
        ? 'lowStock'
        : 'overdue';

  const visibleQuickActions = useMemo(
    () =>
      ALL_QUICK_ACTIONS.filter(
        (action) => !action.permission || hasPermission(action.permission),
      ),
    [hasPermission],
  );

  const reports = overview?.reports ?? null;

  return (
    <div className="space-y-6">
      {/* 顶部工作台横幅 */}
      <div className="relative overflow-hidden rounded-2xl border border-indigo-500/20 bg-gradient-to-r from-indigo-600 via-indigo-600 to-violet-600 p-6 text-white shadow-sm">
        <div
          aria-hidden="true"
          className="pointer-events-none absolute -top-12 -right-12 h-48 w-48 rounded-full bg-white/10 blur-2xl"
        />
        <div className="relative z-10 flex flex-col gap-4 md:flex-row md:items-center md:justify-between">
          <div className="space-y-1.5">
            <div className="flex flex-wrap items-center gap-2">
              <span className="rounded-full bg-white/15 px-2.5 py-0.5 text-xs font-medium text-indigo-50">
                {displayRoleSummary}
              </span>
              <span
                data-testid="dashboard-tenant-badge"
                className="rounded-full bg-white/10 px-2.5 py-0.5 text-xs text-indigo-100"
              >
                {user?.tenantName ||
                  (user?.tenantCode
                    ? `租户 ${user.tenantCode}`
                    : `租户 #${activeTenantId || user?.tenantId || '-'}`)}
              </span>
            </div>
            <h1 className="text-2xl font-bold tracking-tight">
              欢迎回来，{user?.name || user?.account || '管理员'}
            </h1>
            <p className="text-sm text-indigo-100/90">
              当前有 <span className="font-semibold text-white">{totalTodoCount}</span> 项角色待办与{' '}
              <span className="font-semibold text-white">{totalAlertCount}</span> 项预警需要关注。
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => overviewQuery.refetch()}
              disabled={overviewQuery.isFetching}
              className="bg-white/15 text-white hover:bg-white/25 border-0"
            >
              <RefreshCw
                className={`mr-1.5 h-3.5 w-3.5 ${overviewQuery.isFetching ? 'animate-spin' : ''}`}
              />
              刷新工作台
            </Button>
          </div>
        </div>
      </div>

      {overviewQuery.isError ? (
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>工作台数据加载失败</AlertTitle>
          <AlertDescription>
            {overviewQuery.error instanceof Error
              ? overviewQuery.error.message
              : '请稍后重试或联系管理员检查服务状态。'}
          </AlertDescription>
        </Alert>
      ) : null}

      {onboardingQuery.data &&
      !onboardingQuery.data.isCompleted &&
      !onboardingQuery.data.dismissed ? (
        <Card className="border-indigo-500/30 bg-indigo-50/50 dark:bg-indigo-950/20">
          <CardContent className="flex flex-col gap-3 pt-4 sm:flex-row sm:items-center sm:justify-between">
            <div className="flex items-start gap-3">
              <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg bg-indigo-600 text-white">
                <Rocket className="h-4.5 w-4.5" />
              </div>
              <div className="space-y-0.5">
                <div className="flex items-center gap-2">
                  <span className="text-sm font-semibold text-foreground">
                    新客户初始化向导（已完成 {onboardingQuery.data.completedStepCount} /{' '}
                    {onboardingQuery.data.totalStepCount} 步）
                  </span>
                  <Badge variant="outline" className="text-[11px]">
                    推荐完成建账
                  </Badge>
                </div>
                <p className="text-xs text-muted-foreground">
                  按步骤配置组织、仓库与库位、物料、供应商客户，并通过专用期初库存单导入期初库存。
                </p>
              </div>
            </div>
            <div className="flex items-center gap-2 shrink-0">
              <Button
                type="button"
                size="sm"
                onClick={() => navigate('/onboarding')}
              >
                继续初始化向导
                <ArrowRight className="ml-1 h-3.5 w-3.5" />
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                disabled={dismissOnboardingMutation.isPending}
                onClick={() => dismissOnboardingMutation.mutate()}
              >
                暂不提醒
              </Button>
            </div>
          </CardContent>
        </Card>
      ) : null}

      {/* 一、今日待办（按角色/权限展示） */}
      <section className="space-y-3" aria-label="今日待办">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <h2 className="text-base font-semibold tracking-tight text-foreground">
              今日待办
            </h2>
            <Badge variant={totalTodoCount > 0 ? 'warning' : 'secondary'}>
              {totalTodoCount} 项
            </Badge>
          </div>
          <span className="text-xs text-muted-foreground">
            已按当前角色（{displayRoleSummary}）自动筛选工作台任务
          </span>
        </div>

        {overviewQuery.isLoading ? (
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            {Array.from({ length: 4 }).map((_, idx) => (
              <Skeleton key={idx} className="h-40 w-full rounded-xl" />
            ))}
          </div>
        ) : (
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
            {todos.map((card) => {
              const meta = TODO_VISUAL_META[card.key] ?? {
                icon: Layers,
                tone: 'bg-primary/10 text-primary',
              };
              const Icon = meta.icon;
              const cardTitle = formatTodoCardTitle(card.key, card.title);
              return (
                <Card
                  key={card.key}
                  className="flex flex-col justify-between transition-shadow hover:shadow-sm"
                >
                  <CardHeader className="pb-3">
                    <div className="flex items-start justify-between gap-3">
                      <div className="flex items-center gap-2.5">
                        <div
                          className={`flex h-9 w-9 shrink-0 items-center justify-center rounded-lg ${meta.tone}`}
                        >
                          <Icon className="h-4.5 w-4.5" />
                        </div>
                        <div>
                          <CardTitle className="text-sm font-semibold">
                            {cardTitle}
                          </CardTitle>
                          <CardDescription className="text-xs line-clamp-1">
                            {card.description}
                          </CardDescription>
                        </div>
                      </div>
                      <button
                        type="button"
                        onClick={() => navigate(card.targetPath)}
                        className="text-right cursor-pointer group"
                        title={`查看全部${cardTitle}`}
                      >
                        <div className="text-2xl font-bold tabular-nums tracking-tight text-foreground group-hover:text-primary">
                          {card.count}
                        </div>
                        <div className="flex items-center justify-end gap-0.5 text-[11px] text-primary">
                          处理
                          <ArrowRight className="h-3 w-3" />
                        </div>
                      </button>
                    </div>
                  </CardHeader>
                  <CardContent className="pt-0">
                    {card.items.length === 0 ? (
                      <div className="flex items-center gap-1.5 rounded-lg bg-muted/40 px-3 py-2 text-xs text-muted-foreground">
                        <CheckCircle2 className="h-3.5 w-3.5 text-emerald-500" />
                        暂无{cardTitle}单据
                      </div>
                    ) : (
                      <ul className="space-y-1.5">
                        {card.items.slice(0, 3).map((item) => (
                          <li key={`${item.docType}-${item.id}`}>
                            <button
                              type="button"
                              onClick={() => navigate(item.targetPath)}
                              className="flex w-full items-center justify-between gap-2 rounded-lg border border-transparent bg-muted/35 px-2.5 py-1.5 text-left text-xs transition-colors hover:border-primary/30 hover:bg-muted/60 cursor-pointer"
                            >
                              <div className="min-w-0">
                                <div className="truncate font-medium text-foreground">
                                  {item.docNo}
                                </div>
                                <div className="truncate text-[11px] text-muted-foreground">
                                  {formatSummaryText(item.summary)}
                                </div>
                              </div>
                              <Badge variant="outline" className="shrink-0 text-[10px]">
                                {formatStatusLabel(item.statusLabel)}
                              </Badge>
                            </button>
                          </li>
                        ))}
                      </ul>
                    )}
                  </CardContent>
                </Card>
              );
            })}
          </div>
        )}
      </section>

      {/* 二、库存与单据预警 */}
      <section className="space-y-3" aria-label="库存与单据预警">
        <Card>
          <CardHeader className="pb-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <AlertTriangle className="h-4.5 w-4.5 text-amber-500" />
                <div>
                  <CardTitle className="text-base">库存与单据预警</CardTitle>
                  <CardDescription className="text-xs">
                    监控安全库存缺口、效期临期（阈值 {overview?.expiryWarnDays ?? 30} 天）及超期未完成业务单据
                  </CardDescription>
                </div>
              </div>
              {canViewInvAlerts ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={() =>
                    navigate('/inventory/balances?belowSafetyOnly=true')
                  }
                >
                  查看全部低库存
                  <ArrowRight className="ml-1 h-3.5 w-3.5" />
                </Button>
              ) : null}
            </div>
          </CardHeader>
          <CardContent>
            <Tabs value={activeAlertTab} onValueChange={setSelectedAlertTab}>
              <TabsList className="mb-3 flex-wrap">
                {canViewInvAlerts ? (
                  <TabsTrigger value="lowStock" className="gap-1.5">
                    低库存预警
                    <Badge
                      variant={(overview?.lowStockTotal ?? 0) > 0 ? 'destructive' : 'secondary'}
                    >
                      {overview?.lowStockTotal ?? 0}
                    </Badge>
                  </TabsTrigger>
                ) : null}
                {canViewInvAlerts ? (
                  <TabsTrigger value="expiring" className="gap-1.5">
                    临期/过期预警
                    <Badge
                      variant={(overview?.expiringTotal ?? 0) > 0 ? 'warning' : 'secondary'}
                    >
                      {overview?.expiringTotal ?? 0}
                    </Badge>
                  </TabsTrigger>
                ) : null}
                <TabsTrigger value="overdue" className="gap-1.5">
                  超期未完成单据
                  <Badge
                    variant={(overview?.overdueDocTotal ?? 0) > 0 ? 'warning' : 'secondary'}
                  >
                    {overview?.overdueDocTotal ?? 0}
                  </Badge>
                </TabsTrigger>
              </TabsList>

              {canViewInvAlerts ? (
                <TabsContent value="lowStock" className="mt-0">
                  {overviewQuery.isLoading ? (
                    <Skeleton className="h-32 w-full" />
                  ) : (overview?.lowStockAlerts.length ?? 0) === 0 ? (
                    <div className="flex items-center justify-center gap-2 rounded-lg border border-dashed py-8 text-sm text-muted-foreground">
                      <CheckCircle2 className="h-4 w-4 text-emerald-500" />
                      所有启用安全库存的物料当前可用库存充足
                    </div>
                  ) : (
                    <div className="divide-y rounded-lg border">
                      {overview?.lowStockAlerts.map((item) => {
                        const pct =
                          item.safetyStock > 0
                            ? Math.min(
                                100,
                                Math.max(
                                  0,
                                  Math.round((item.availableQty / item.safetyStock) * 100),
                                ),
                              )
                            : 0;
                        return (
                          <button
                            key={item.materialId}
                            type="button"
                            onClick={() => navigate(item.targetPath)}
                            className="flex w-full flex-col gap-2 p-3 text-left transition-colors hover:bg-muted/40 sm:flex-row sm:items-center sm:justify-between cursor-pointer"
                          >
                            <div className="min-w-0 space-y-0.5">
                              <div className="flex items-center gap-2">
                                <span className="font-medium text-sm text-foreground">
                                  {item.materialName}
                                </span>
                                <Badge variant="outline" className="font-mono text-[11px]">
                                  {item.materialCode}
                                </Badge>
                                {item.spec ? (
                                  <span className="text-xs text-muted-foreground">
                                    {item.spec}
                                  </span>
                                ) : null}
                              </div>
                              <div className="flex items-center gap-2 text-xs text-muted-foreground">
                                <span>
                                  可用 {formatQty(item.availableQty)} / 现存{' '}
                                  {formatQty(item.onHandQty)} / 安全库存{' '}
                                  {formatQty(item.safetyStock)}
                                </span>
                              </div>
                            </div>
                            <div className="flex items-center gap-3 shrink-0">
                              <div className="w-28 space-y-1">
                                <div className="h-1.5 w-full overflow-hidden rounded-full bg-muted">
                                  <div
                                    className={`h-full rounded-full ${
                                      pct === 0 ? 'bg-destructive' : 'bg-amber-500'
                                    }`}
                                    style={{ width: `${pct}%` }}
                                  />
                                </div>
                                <div className="text-right text-[11px] text-destructive font-medium tabular-nums">
                                  缺口 {formatQty(item.shortageQty)}
                                </div>
                              </div>
                              <ArrowRight className="h-4 w-4 text-muted-foreground" />
                            </div>
                          </button>
                        );
                      })}
                    </div>
                  )}
                </TabsContent>
              ) : null}

              {canViewInvAlerts ? (
                <TabsContent value="expiring" className="mt-0">
                  {overviewQuery.isLoading ? (
                    <Skeleton className="h-32 w-full" />
                  ) : (overview?.expiringAlerts.length ?? 0) === 0 ? (
                    <div className="flex items-center justify-center gap-2 rounded-lg border border-dashed py-8 text-sm text-muted-foreground">
                      <CheckCircle2 className="h-4 w-4 text-emerald-500" />
                      未来 {overview?.expiryWarnDays ?? 30} 天内暂无临期或过期库存
                    </div>
                  ) : (
                    <div className="space-y-2">
                      {(overview?.expiredTotal ?? 0) > 0 ? (
                        <div className="rounded-md bg-destructive/10 px-3 py-1.5 text-xs font-medium text-destructive">
                          注意：共有 {overview?.expiredTotal} 项库存已过有效期，请及时复检或隔离处理。
                        </div>
                      ) : null}
                      <div className="divide-y rounded-lg border">
                        {overview?.expiringAlerts.map((item, idx) => (
                          <button
                            key={`${item.sourceKind}-${item.barcodeCode ?? item.materialId}-${idx}`}
                            type="button"
                            onClick={() => navigate(item.targetPath)}
                            className="flex w-full flex-col gap-1.5 p-3 text-left transition-colors hover:bg-muted/40 sm:flex-row sm:items-center sm:justify-between cursor-pointer"
                          >
                            <div className="min-w-0 space-y-0.5">
                              <div className="flex flex-wrap items-center gap-2">
                                <Badge variant={item.isExpired ? 'destructive' : 'warning'}>
                                  {item.isExpired
                                    ? `已过期 ${Math.abs(item.daysRemaining)} 天`
                                    : item.daysRemaining === 0
                                      ? '今日到期'
                                      : `剩 ${item.daysRemaining} 天`}
                                </Badge>
                                <span className="font-medium text-sm text-foreground">
                                  {item.materialName}
                                </span>
                                <span className="font-mono text-xs text-muted-foreground">
                                  {item.barcodeCode || item.materialCode}
                                </span>
                              </div>
                              <div className="text-xs text-muted-foreground">
                                {item.warehouseName}
                                {item.locationName ? ` · ${item.locationName}` : ''}
                                {item.lotNo ? ` · 批号 ${item.lotNo}` : ''}
                                {` · 数量 ${formatQty(item.qty)}`}
                              </div>
                            </div>
                            <div className="flex items-center gap-2 text-xs text-muted-foreground shrink-0">
                              <Clock className="h-3.5 w-3.5" />
                              <span>到期 {formatDateOnly(item.expireDate)}</span>
                              <ArrowRight className="h-4 w-4" />
                            </div>
                          </button>
                        ))}
                      </div>
                    </div>
                  )}
                </TabsContent>
              ) : null}

              <TabsContent value="overdue" className="mt-0">
                {overviewQuery.isLoading ? (
                  <Skeleton className="h-32 w-full" />
                ) : (overview?.overdueDocAlerts.length ?? 0) === 0 ? (
                  <div className="flex items-center justify-center gap-2 rounded-lg border border-dashed py-8 text-sm text-muted-foreground">
                    <CheckCircle2 className="h-4 w-4 text-emerald-500" />
                    当前暂无超期未完成的单据或任务
                  </div>
                ) : (
                  <div className="divide-y rounded-lg border">
                    {overview?.overdueDocAlerts.map((doc) => (
                      <button
                        key={`${doc.docType}-${doc.docId}`}
                        type="button"
                        onClick={() => navigate(doc.targetPath)}
                        className="flex w-full flex-col gap-1.5 p-3 text-left transition-colors hover:bg-muted/40 sm:flex-row sm:items-center sm:justify-between cursor-pointer"
                      >
                        <div className="min-w-0 space-y-0.5">
                          <div className="flex flex-wrap items-center gap-2">
                            <Badge variant="destructive">超期 {doc.overdueDays} 天</Badge>
                            <Badge variant="outline">
                              {formatDocTypeLabel(doc.docTypeName, doc.docType)}
                            </Badge>
                            <span className="font-medium text-sm text-foreground">
                              {doc.docNo}
                            </span>
                          </div>
                          <div className="text-xs text-muted-foreground">
                            {formatSummaryText(doc.summary)} · 状态：
                            {formatStatusLabel(doc.statusLabel)}
                          </div>
                        </div>
                        <div className="flex items-center gap-2 text-xs text-muted-foreground shrink-0">
                          <span>计划 {formatDateOnly(doc.dueDate)}</span>
                          <ArrowRight className="h-4 w-4" />
                        </div>
                      </button>
                    ))}
                  </div>
                )}
              </TabsContent>
            </Tabs>
          </CardContent>
        </Card>
      </section>

      {/* 三、基础仓储报表（出入库汇总 & 其他出入库占比） */}
      {overview?.canViewReports && reports ? (
        <section className="space-y-3" aria-label="基础仓储报表">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <BarChart3 className="h-4.5 w-4.5 text-indigo-500" />
                  <div>
                    <CardTitle className="text-base">基础仓储报表</CardTitle>
                    <CardDescription className="text-xs">
                      近 {reports.days} 天出入库汇总与非常规（其他入库/其他出库）单据占比分析（已剔除冲销流水）
                    </CardDescription>
                  </div>
                </div>
                <div className="inline-flex rounded-lg border bg-muted/40 p-0.5">
                  <Button
                    type="button"
                    size="sm"
                    variant={reportDays === 7 ? 'default' : 'ghost'}
                    className="h-7 px-3 text-xs"
                    onClick={() => setReportDays(7)}
                  >
                    近 7 天
                  </Button>
                  <Button
                    type="button"
                    size="sm"
                    variant={reportDays === 30 ? 'default' : 'ghost'}
                    className="h-7 px-3 text-xs"
                    onClick={() => setReportDays(30)}
                  >
                    近 30 天
                  </Button>
                </div>
              </div>
            </CardHeader>
            <CardContent className="space-y-5">
              {/* 核心统计卡 */}
              <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
                <div className="rounded-xl border bg-card p-4">
                  <div className="flex items-center justify-between text-xs text-muted-foreground">
                    <span>累计入库总量</span>
                    <ArrowDownToLine className="h-4 w-4 text-emerald-500" />
                  </div>
                  <div className="mt-1.5 text-2xl font-bold tabular-nums text-foreground">
                    {formatQty(reports.totalInQty)}
                  </div>
                  <div className="mt-0.5 text-[11px] text-muted-foreground">
                    共 {reports.inCount} 笔入库流水
                  </div>
                </div>

                <div className="rounded-xl border bg-card p-4">
                  <div className="flex items-center justify-between text-xs text-muted-foreground">
                    <span>累计出库总量</span>
                    <ArrowUpFromLine className="h-4 w-4 text-amber-500" />
                  </div>
                  <div className="mt-1.5 text-2xl font-bold tabular-nums text-foreground">
                    {formatQty(reports.totalOutQty)}
                  </div>
                  <div className="mt-0.5 text-[11px] text-muted-foreground">
                    共 {reports.outCount} 笔出库流水
                  </div>
                </div>

                <div className="rounded-xl border bg-card p-4">
                  <div className="flex items-center justify-between text-xs text-muted-foreground">
                    <span>其他入库占比</span>
                    {reports.otherInRatioPercent >= 30 ? (
                      <Badge variant="warning" className="text-[10px]">
                        偏高
                      </Badge>
                    ) : (
                      <TrendingUp className="h-4 w-4 text-sky-500" />
                    )}
                  </div>
                  <div className="mt-1.5 text-2xl font-bold tabular-nums text-foreground">
                    {reports.otherInRatioPercent}%
                  </div>
                  <div className="mt-0.5 text-[11px] text-muted-foreground">
                    其他入库 {formatQty(reports.otherInQty)} / 总入库{' '}
                    {formatQty(reports.totalInQty)}
                  </div>
                </div>

                <div className="rounded-xl border bg-card p-4">
                  <div className="flex items-center justify-between text-xs text-muted-foreground">
                    <span>其他出库占比</span>
                    {reports.otherOutRatioPercent >= 30 ? (
                      <Badge variant="warning" className="text-[10px]">
                        偏高
                      </Badge>
                    ) : (
                      <TrendingUp className="h-4 w-4 text-violet-500" />
                    )}
                  </div>
                  <div className="mt-1.5 text-2xl font-bold tabular-nums text-foreground">
                    {reports.otherOutRatioPercent}%
                  </div>
                  <div className="mt-0.5 text-[11px] text-muted-foreground">
                    其他出库 {formatQty(reports.otherOutQty)} / 总出库{' '}
                    {formatQty(reports.totalOutQty)}
                  </div>
                </div>
              </div>

              {/* 趋势图 */}
              <InOutTrendChart series={reports.dailySeries} />

              {/* 变动类型分布 & 仓库吞吐排行 */}
              <div className="grid gap-4 lg:grid-cols-2">
                <div className="rounded-xl border p-4 space-y-3">
                  <div className="flex items-center justify-between">
                    <h3 className="text-sm font-medium text-foreground">
                      变动类型占比明细
                    </h3>
                    <span className="text-xs text-muted-foreground">
                      净变动 {reports.netQty >= 0 ? `+${formatQty(reports.netQty)}` : formatQty(reports.netQty)}
                    </span>
                  </div>
                  {reports.changeTypeBreakdown.length === 0 ? (
                    <div className="py-6 text-center text-xs text-muted-foreground">
                      统计周期内暂无出入库流水
                    </div>
                  ) : (
                    <div className="space-y-2.5">
                      {reports.changeTypeBreakdown.map((item) => {
                        const isOther =
                          item.changeType === 'other_inbound' ||
                          item.changeType === 'other_outbound';
                        return (
                          <div
                            key={`${item.direction}-${item.changeType}`}
                            className="space-y-1"
                          >
                            <div className="flex items-center justify-between text-xs">
                              <div className="flex items-center gap-1.5">
                                <Badge
                                  variant={
                                    item.direction === 'in' ? 'secondary' : 'outline'
                                  }
                                  className="text-[10px]"
                                >
                                  {formatDirectionLabel(item.direction)}
                                </Badge>
                                <span
                                  className={
                                    isOther ? 'font-semibold text-amber-600 dark:text-amber-400' : 'font-medium text-foreground'
                                  }
                                >
                                  {formatChangeTypeLabel(item.changeTypeName, item.changeType)}
                                </span>
                                <span className="text-muted-foreground">
                                  ({item.count} 笔)
                                </span>
                              </div>
                              <span className="font-mono tabular-nums text-foreground">
                                {formatQty(item.qty)}（{item.ratioPercent}%）
                              </span>
                            </div>
                            <div className="h-1.5 w-full overflow-hidden rounded-full bg-muted">
                              <div
                                className={`h-full rounded-full ${
                                  isOther
                                    ? 'bg-amber-500'
                                    : item.direction === 'in'
                                      ? 'bg-emerald-500'
                                      : 'bg-indigo-500'
                                }`}
                                style={{
                                  width: `${Math.min(100, Math.max(2, item.ratioPercent))}%`,
                                }}
                              />
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  )}
                </div>

                <div className="rounded-xl border p-4 space-y-3">
                  <div className="flex items-center justify-between">
                    <h3 className="text-sm font-medium text-foreground">
                      仓库出入库吞吐对比
                    </h3>
                    <span className="text-xs text-muted-foreground">
                      前 {reports.warehouseBreakdown.length} 仓库
                    </span>
                  </div>
                  {reports.warehouseBreakdown.length === 0 ? (
                    <div className="py-6 text-center text-xs text-muted-foreground">
                      统计周期内暂无仓库吞吐记录
                    </div>
                  ) : (
                    <div className="space-y-2.5">
                      {reports.warehouseBreakdown.map((wh) => (
                        <div
                          key={wh.warehouseId}
                          className="flex items-center justify-between rounded-lg bg-muted/35 px-3 py-2 text-xs"
                        >
                          <span className="font-medium text-foreground truncate">
                            {wh.warehouseName}
                          </span>
                          <div className="flex items-center gap-3 shrink-0 tabular-nums">
                            <span className="text-emerald-600 dark:text-emerald-400">
                              入 {formatQty(wh.inQty)}
                            </span>
                            <span className="text-amber-600 dark:text-amber-400">
                              出 {formatQty(wh.outQty)}
                            </span>
                          </div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            </CardContent>
          </Card>
        </section>
      ) : null}

      {/* 四、按权限过滤的快捷功能入口 */}
      {visibleQuickActions.length > 0 ? (
        <section className="space-y-3" aria-label="快捷功能入口">
          <div className="flex items-center justify-between">
            <h2 className="text-sm font-semibold tracking-tight text-foreground">
              快捷功能入口
            </h2>
            <span className="inline-flex items-center gap-1 text-xs text-muted-foreground">
              <KeyRound className="h-3.5 w-3.5" />
              可见菜单节点 {menus.length} 个
            </span>
          </div>
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            {visibleQuickActions.map((action) => {
              const Icon = action.icon;
              return (
                <button
                  key={action.path}
                  type="button"
                  onClick={() => navigate(action.path)}
                  className="group flex flex-col justify-between rounded-xl border border-border bg-card p-4 text-left shadow-xs transition-all hover:border-primary/40 hover:shadow-md cursor-pointer"
                >
                  <div className="space-y-2.5">
                    <div
                      className={`flex h-9 w-9 items-center justify-center rounded-lg ${action.tone}`}
                    >
                      <Icon className="h-4.5 w-4.5" />
                    </div>
                    <div className="space-y-1">
                      <div className="font-semibold text-sm text-foreground transition-colors group-hover:text-primary">
                        {action.title}
                      </div>
                      <p className="text-xs leading-relaxed text-muted-foreground">
                        {action.desc}
                      </p>
                    </div>
                  </div>
                  <div className="mt-3 flex items-center gap-1 text-xs font-medium text-primary">
                    立即前往
                    <ArrowRight className="h-3.5 w-3.5 transition-transform group-hover:translate-x-0.5" />
                  </div>
                </button>
              );
            })}
          </div>
        </section>
      ) : null}
    </div>
  );
}
