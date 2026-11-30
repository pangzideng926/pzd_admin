import { useState } from 'react';
import {
  Building2,
  Eye,
  EyeOff,
  FileCode2,
  KeyRound,
  Loader2,
  Printer,
  ShieldCheck,
  Sparkles,
  User,
} from 'lucide-react';
import { useLocation, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { authApi } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import type { LoginRequest } from '@/shared/api/types';

const CAPABILITIES = [
  {
    icon: ShieldCheck,
    title: '多租户 RBAC 隔离',
    desc: '细粒度菜单、按钮、数据范围与字段级权限管控。',
  },
  {
    icon: FileCode2,
    title: '低代码表单引擎',
    desc: '可视化拖拽设计与动态表结构发布，即时生成业务台账。',
  },
  {
    icon: Printer,
    title: '企业级打印中心',
    desc: '所见即所得模板编排，支持单据与批量分页套打。',
  },
  {
    icon: Building2,
    title: '组织架构与审计',
    desc: '树形机构岗位体系与全链路操作日志追踪。',
  },
];

const DEMO_ACCOUNTS = [
  { label: 'superadmin', tenantCode: 'default', account: 'superadmin' },
  { label: 'admin', tenantCode: 'default', account: 'admin' },
  { label: 'demo_admin', tenantCode: 'demo', account: 'demo_admin' },
];

export default function LoginPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const setTokens = useAuthStore((s) => s.setTokens);
  const setMe = useAuthStore((s) => s.setMe);

  const [tenantCode, setTenantCode] = useState('default');
  const [account, setAccount] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  const from =
    (location.state as { from?: { pathname?: string } } | null)?.from?.pathname ||
    '/dashboard';

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMsg(null);

    if (!tenantCode.trim()) {
      setErrorMsg('请输入租户编码');
      return;
    }
    if (!account.trim()) {
      setErrorMsg('请输入账号');
      return;
    }
    if (!password) {
      setErrorMsg('请输入密码');
      return;
    }

    setSubmitting(true);
    try {
      const payload: LoginRequest = {
        tenantCode: tenantCode.trim() || 'default',
        account: account.trim(),
        password,
        client: 'web',
      };
      const tokens = await authApi.login(payload);
      setTokens(tokens);
      const me = await authApi.me();
      setMe(me);
      toast.success('登录成功');
      navigate(from, { replace: true });
    } catch {
      // Errors are surfaced via http client onError handler
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="grid min-h-screen lg:grid-cols-12">
      {/* Left dark indigo-slate showcase panel */}
      <div className="relative hidden flex-col justify-between overflow-hidden bg-slate-950 p-10 text-slate-50 lg:col-span-7 lg:flex">
        {/* Subtle radial glow & grid */}
        <div
          aria-hidden="true"
          className="pointer-events-none absolute inset-0 bg-[radial-gradient(circle_at_20%_20%,rgba(99,102,241,0.28),transparent_48%),radial-gradient(circle_at_80%_75%,rgba(59,130,246,0.18),transparent_45%)]"
        />
        <div
          aria-hidden="true"
          className="pointer-events-none absolute inset-0 bg-[linear-gradient(to_right,rgba(148,163,184,0.08)_1px,transparent_1px),linear-gradient(to_bottom,rgba(148,163,184,0.08)_1px,transparent_1px)] bg-[size:36px_36px]"
        />

        <div className="relative z-10 flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-gradient-to-br from-indigo-500 to-violet-600 shadow-lg shadow-indigo-500/25">
            <Sparkles className="h-5 w-5 text-white" />
          </div>
          <div>
            <div className="text-lg font-bold tracking-tight">pzd-admin</div>
            <div className="text-xs text-slate-400">Enterprise Management Platform</div>
          </div>
        </div>

        <div className="relative z-10 max-w-xl space-y-6">
          <div className="space-y-3">
            <span className="inline-flex items-center rounded-full border border-indigo-400/30 bg-indigo-500/15 px-3 py-1 text-xs font-medium text-indigo-300">
              企业级多租户中后台底座
            </span>
            <h1 className="text-3xl leading-tight font-bold tracking-tight text-white xl:text-4xl">
              构建清晰、敏捷、可审计的企业业务系统
            </h1>
            <p className="text-sm leading-relaxed text-slate-300">
              统一租户权限模型、可视化低代码表单与套打打印工作流，开箱即用支撑多团队协同交付。
            </p>
          </div>

          <div className="grid grid-cols-2 gap-3.5">
            {CAPABILITIES.map((cap) => {
              const Icon = cap.icon;
              return (
                <div
                  key={cap.title}
                  className="rounded-xl border border-slate-800/90 bg-slate-900/65 p-4 backdrop-blur-sm"
                >
                  <div className="mb-2 flex h-8 w-8 items-center justify-center rounded-lg bg-indigo-500/15 text-indigo-400">
                    <Icon className="h-4 w-4" />
                  </div>
                  <div className="text-sm font-semibold text-slate-100">
                    {cap.title}
                  </div>
                  <p className="mt-1 text-xs leading-relaxed text-slate-400">
                    {cap.desc}
                  </p>
                </div>
              );
            })}
          </div>
        </div>

        <div className="relative z-10 text-xs text-slate-500">
          pzd-admin · Multi-Tenant RBAC & Low-Code Engine
        </div>
      </div>

      {/* Right sign-in card */}
      <div className="flex items-center justify-center bg-background p-6 sm:p-10 lg:col-span-5">
        <div className="w-full max-w-md space-y-6">
          <div className="flex items-center gap-2.5 lg:hidden">
            <div className="flex h-9 w-9 items-center justify-center rounded-xl bg-gradient-to-br from-indigo-500 to-violet-600 text-white">
              <Sparkles className="h-4 w-4" />
            </div>
            <span className="text-lg font-bold tracking-tight">pzd-admin</span>
          </div>

          <Card className="border-border/80 shadow-md">
            <CardHeader className="space-y-1">
              <CardTitle className="text-xl font-bold">欢迎登录</CardTitle>
              <CardDescription>输入您的租户编码与账号信息以进入控制台</CardDescription>
            </CardHeader>
            <CardContent>
              <form onSubmit={handleSubmit} className="space-y-4" noValidate>
                <div className="space-y-1.5">
                  <Label htmlFor="login-tenant-code">租户编码</Label>
                  <div className="relative">
                    <ShieldCheck className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      id="login-tenant-code"
                      value={tenantCode}
                      onChange={(e) => setTenantCode(e.target.value)}
                      placeholder="请输入租户编码"
                      className="h-10 pl-9"
                      autoComplete="organization"
                    />
                  </div>
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="login-account">账号</Label>
                  <div className="relative">
                    <User className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      id="login-account"
                      value={account}
                      onChange={(e) => setAccount(e.target.value)}
                      placeholder="请输入账号"
                      className="h-10 pl-9"
                      autoComplete="username"
                    />
                  </div>
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="login-password">密码</Label>
                  <div className="relative">
                    <KeyRound className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      id="login-password"
                      type={showPassword ? 'text' : 'password'}
                      value={password}
                      onChange={(e) => setPassword(e.target.value)}
                      placeholder="请输入密码"
                      className="h-10 pr-10 pl-9"
                      autoComplete="current-password"
                    />
                    <button
                      type="button"
                      aria-label={showPassword ? '隐藏密码' : '显示密码'}
                      onClick={() => setShowPassword((v) => !v)}
                      className="absolute top-1/2 right-2.5 -translate-y-1/2 rounded p-1 text-muted-foreground hover:text-foreground cursor-pointer"
                    >
                      {showPassword ? (
                        <EyeOff className="h-4 w-4" />
                      ) : (
                        <Eye className="h-4 w-4" />
                      )}
                    </button>
                  </div>
                </div>

                {errorMsg ? (
                  <p role="alert" className="text-xs font-medium text-destructive">
                    {errorMsg}
                  </p>
                ) : null}

                <Button
                  type="submit"
                  size="lg"
                  className="w-full"
                  disabled={submitting}
                >
                  {submitting ? (
                    <>
                      <Loader2 className="h-4 w-4 animate-spin" />
                      登录中...
                    </>
                  ) : (
                    '登录'
                  )}
                </Button>
              </form>

              <div className="mt-5 border-t border-border pt-4">
                <div className="mb-2 text-xs text-muted-foreground">快速填充示例账号</div>
                <div className="flex flex-wrap gap-2">
                  {DEMO_ACCOUNTS.map((demo) => (
                    <button
                      key={demo.label}
                      type="button"
                      onClick={() => {
                        setTenantCode(demo.tenantCode);
                        setAccount(demo.account);
                      }}
                      className="rounded-md border border-border bg-muted/50 px-2.5 py-1 text-xs font-medium text-foreground transition-colors hover:border-primary/40 hover:bg-accent hover:text-accent-foreground cursor-pointer"
                    >
                      {demo.label}
                    </button>
                  ))}
                </div>
              </div>
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  );
}
