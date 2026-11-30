import {
  ArrowRight,
  Building2,
  FilePenLine,
  FileText,
  KeyRound,
  LayoutGrid,
  Printer,
  ShieldCheck,
  UserCheck,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { useAuthStore } from '@/app/stores/authStore';
import { Badge } from '@/components/ui/badge';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';

const QUICK_ACTIONS = [
  {
    title: '低代码表单设计',
    desc: '可视化编排字段、校验规则并发布为动态业务菜单。',
    path: '/lowcode/forms',
    icon: FilePenLine,
    tone: 'bg-indigo-500/10 text-indigo-600 dark:text-indigo-400',
  },
  {
    title: '角色与权限配置',
    desc: '管理角色菜单权限、数据范围以及表字段级可见性。',
    path: '/system/roles',
    icon: ShieldCheck,
    tone: 'bg-emerald-500/10 text-emerald-600 dark:text-emerald-400',
  },
  {
    title: '系统审计日志',
    desc: '追踪接口访问、耗时与业务变更记录，保障合规可审计。',
    path: '/system/logs',
    icon: FileText,
    tone: 'bg-amber-500/10 text-amber-600 dark:text-amber-400',
  },
  {
    title: '打印模板中心',
    desc: '设计 A4/A5 套打模板并绑定低代码单据实现批量打印。',
    path: '/print/templates',
    icon: Printer,
    tone: 'bg-sky-500/10 text-sky-600 dark:text-sky-400',
  },
];

export default function DashboardPage() {
  const navigate = useNavigate();
  const user = useAuthStore((s) => s.user);
  const activeTenantId = useAuthStore((s) => s.activeTenantId);
  const permissions = useAuthStore((s) => s.permissions);
  const menus = useAuthStore((s) => s.menus);

  const roleLabel = user?.isSuperAdmin
    ? '平台超级管理员'
    : user?.isTenantAdmin
      ? '租户管理员'
      : '普通用户';

  const metrics = [
    {
      label: '当前账号',
      value: user?.account || '-',
      icon: UserCheck,
      tone: 'bg-indigo-500/10 text-indigo-600 dark:text-indigo-400',
    },
    {
      label: '可见菜单节点',
      value: String(menus.length),
      icon: LayoutGrid,
      tone: 'bg-sky-500/10 text-sky-600 dark:text-sky-400',
    },
    {
      label: '权限码数量',
      value: String(permissions.length),
      icon: KeyRound,
      tone: 'bg-emerald-500/10 text-emerald-600 dark:text-emerald-400',
    },
    {
      label: '当前租户 ID',
      value: activeTenantId || user?.tenantId || '-',
      icon: Building2,
      tone: 'bg-violet-500/10 text-violet-600 dark:text-violet-400',
    },
  ];

  return (
    <div className="space-y-6">
      {/* Welcome hero banner */}
      <div className="relative overflow-hidden rounded-2xl border border-indigo-500/20 bg-gradient-to-r from-indigo-600 via-indigo-600 to-violet-600 p-6 text-white shadow-sm">
        <div
          aria-hidden="true"
          className="pointer-events-none absolute -top-12 -right-12 h-48 w-48 rounded-full bg-white/10 blur-2xl"
        />
        <div className="relative z-10 flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
          <div className="space-y-1.5">
            <div className="flex items-center gap-2">
              <span className="rounded-full bg-white/15 px-2.5 py-0.5 text-xs font-medium text-indigo-50">
                {roleLabel}
              </span>
            </div>
            <h1 className="text-2xl font-bold tracking-tight">
              欢迎回来，{user?.name || user?.account || '管理员'}
            </h1>
            <p className="text-sm text-indigo-100/90">
              系统运行稳定，您可以从下方快捷入口直接管理低代码应用、角色权限与打印模板。
            </p>
          </div>
        </div>
      </div>

      {/* 4 KPI metric cards */}
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        {metrics.map((metric) => {
          const Icon = metric.icon;
          return (
            <Card key={metric.label} className="transition-shadow hover:shadow-sm">
              <CardContent className="flex items-center justify-between pt-5">
                <div className="min-w-0 space-y-1">
                  <p className="text-xs font-medium text-muted-foreground">
                    {metric.label}
                  </p>
                  <p className="truncate text-2xl font-bold tracking-tight tabular-nums">
                    {metric.value}
                  </p>
                </div>
                <div
                  className={`flex h-11 w-11 shrink-0 items-center justify-center rounded-xl ${metric.tone}`}
                >
                  <Icon className="h-5 w-5" />
                </div>
              </CardContent>
            </Card>
          );
        })}
      </div>

      {/* Quick actions */}
      <div className="space-y-3">
        <h2 className="text-sm font-semibold tracking-tight text-foreground">
          快捷功能入口
        </h2>
        <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
          {QUICK_ACTIONS.map((action) => {
            const Icon = action.icon;
            return (
              <button
                key={action.path}
                type="button"
                onClick={() => navigate(action.path)}
                className="group flex flex-col justify-between rounded-xl border border-border bg-card p-5 text-left shadow-xs transition-all hover:border-primary/40 hover:shadow-md cursor-pointer"
              >
                <div className="space-y-3">
                  <div
                    className={`flex h-10 w-10 items-center justify-center rounded-lg ${action.tone}`}
                  >
                    <Icon className="h-5 w-5" />
                  </div>
                  <div className="space-y-1">
                    <div className="font-semibold text-foreground transition-colors group-hover:text-primary">
                      {action.title}
                    </div>
                    <p className="text-xs leading-relaxed text-muted-foreground">
                      {action.desc}
                    </p>
                  </div>
                </div>
                <div className="mt-4 flex items-center gap-1 text-xs font-medium text-primary">
                  立即前往
                  <ArrowRight className="h-3.5 w-3.5 transition-transform group-hover:translate-x-0.5" />
                </div>
              </button>
            );
          })}
        </div>
      </div>

      {/* Session & tenant info */}
      <Card>
        <CardHeader>
          <CardTitle>当前会话信息</CardTitle>
          <CardDescription>当前登录凭证、所属租户及权限等级概览</CardDescription>
        </CardHeader>
        <CardContent>
          <dl className="grid gap-4 rounded-lg border border-border bg-muted/20 p-4 sm:grid-cols-2">
            <div className="space-y-1">
              <dt className="text-xs text-muted-foreground">用户名</dt>
              <dd className="text-sm font-medium text-foreground">
                {user?.name || '-'}
              </dd>
            </div>
            <div className="space-y-1">
              <dt className="text-xs text-muted-foreground">账号</dt>
              <dd className="text-sm font-medium text-foreground">
                {user?.account || '-'}
              </dd>
            </div>
            <div className="space-y-1">
              <dt className="text-xs text-muted-foreground">当前租户 ID</dt>
              <dd className="text-sm font-medium text-foreground tabular-nums">
                {activeTenantId || user?.tenantId || '-'}
              </dd>
            </div>
            <div className="space-y-1">
              <dt className="text-xs text-muted-foreground">身份</dt>
              <dd>
                {user?.isSuperAdmin ? (
                  <Badge variant="warning">平台超级管理员</Badge>
                ) : user?.isTenantAdmin ? (
                  <Badge variant="info">租户管理员</Badge>
                ) : (
                  <Badge variant="secondary">普通用户</Badge>
                )}
              </dd>
            </div>
          </dl>
        </CardContent>
      </Card>
    </div>
  );
}
