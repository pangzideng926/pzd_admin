import { useState, type FormEvent } from 'react';
import { Building2, KeyRound, Loader2, ShieldCheck, Smartphone, User } from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { resolveSafeRedirectPath } from '@/core/pdaRedirect';

export default function LoginPage() {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const isOnline = useOnlineStatus();
  const storedTenant = usePdaAuthStore((s) => s.tenantCode);
  const setTokens = usePdaAuthStore((s) => s.setTokens);
  const setTenantCode = usePdaAuthStore((s) => s.setTenantCode);
  const setBootstrap = usePdaAuthStore((s) => s.setBootstrap);
  const setMe = usePdaAuthStore((s) => s.setMe);

  const [tenantInput, setTenantInput] = useState(storedTenant || 'default');
  const [account, setAccount] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setErrorMsg(null);

    if (!isOnline) {
      setErrorMsg('当前处于离线状态，无法连接服务端登录');
      return;
    }

    const tenant = tenantInput.trim() || 'default';
    if (!account.trim()) {
      setErrorMsg('请输入作业账号');
      return;
    }
    if (!password) {
      setErrorMsg('请输入登录密码');
      return;
    }

    setSubmitting(true);
    try {
      setTenantCode(tenant);
      const tokens = await pdaApi.login({
        tenantCode: tenant,
        account: account.trim(),
        password,
      });
      setTokens(tokens);

      try {
        const boot = await pdaApi.bootstrap();
        setBootstrap(boot);
      } catch {
        const me = await pdaApi.me();
        setMe(me);
      }

      const nextPath = resolveSafeRedirectPath(searchParams.get('redirect'));
      navigate(nextPath, { replace: true });
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : '登录失败，请检查账号或密码');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="mx-auto flex min-h-dvh w-full max-w-[430px] flex-col justify-between bg-slate-900 px-5 py-8 text-white">
      <div className="space-y-2 pt-4">
        <div className="inline-flex items-center gap-2 rounded-full border border-blue-400/40 bg-blue-500/20 px-3 py-1 text-xs font-semibold text-blue-200">
          <Smartphone className="h-3.5 w-3.5" />
          <span>移动端 PDA 作业终端 · client: app</span>
        </div>
        <h1 className="text-2xl font-extrabold tracking-tight">PZD WMS PDA</h1>
        <p className="text-xs text-slate-300">
          高对比工业扫码端 · 支持弱网幂等保护与离线禁提校验
        </p>
      </div>

      <form
        onSubmit={(e) => void handleSubmit(e)}
        noValidate
        className="my-6 space-y-4 rounded-2xl bg-white p-5 text-slate-900 shadow-xl"
      >
        <div className="flex items-center justify-between border-b border-slate-200 pb-3">
          <span className="text-base font-bold">作业员登录</span>
          <span
            className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-semibold ${
              isOnline ? 'bg-emerald-100 text-emerald-800' : 'bg-red-100 text-red-700'
            }`}
          >
            <span
              className={`h-2 w-2 rounded-full ${isOnline ? 'bg-emerald-500' : 'bg-red-500'}`}
            />
            {isOnline ? '网络在线' : '当前离线'}
          </span>
        </div>

        <div className="space-y-1">
          <label htmlFor="pda-tenant" className="block text-xs font-semibold text-slate-600">
            租户编码
          </label>
          <div className="relative">
            <Building2 className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input
              id="pda-tenant"
              type="text"
              value={tenantInput}
              onChange={(e) => setTenantInput(e.target.value)}
              placeholder="default"
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 pr-3 pl-9 text-sm font-medium focus:border-blue-600 focus:bg-white focus:outline-none"
            />
          </div>
        </div>

        <div className="space-y-1">
          <label htmlFor="pda-account" className="block text-xs font-semibold text-slate-600">
            账号
          </label>
          <div className="relative">
            <User className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input
              id="pda-account"
              type="text"
              value={account}
              onChange={(e) => setAccount(e.target.value)}
              placeholder="请输入账号（如 admin）"
              autoComplete="username"
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 pr-3 pl-9 text-sm font-medium focus:border-blue-600 focus:bg-white focus:outline-none"
            />
          </div>
        </div>

        <div className="space-y-1">
          <label htmlFor="pda-password" className="block text-xs font-semibold text-slate-600">
            密码
          </label>
          <div className="relative">
            <KeyRound className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input
              id="pda-password"
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              placeholder="请输入密码"
              autoComplete="current-password"
              className="h-11 w-full rounded-lg border border-slate-300 bg-slate-50 pr-3 pl-9 text-sm font-medium focus:border-blue-600 focus:bg-white focus:outline-none"
            />
          </div>
        </div>

        {errorMsg ? (
          <div
            role="alert"
            className="rounded-lg border border-red-300 bg-red-50 px-3 py-2 text-xs font-semibold text-red-700"
          >
            {errorMsg}
          </div>
        ) : null}

        <button
          type="submit"
          disabled={submitting}
          className="flex h-12 w-full items-center justify-center gap-2 rounded-xl bg-blue-600 text-base font-bold text-white active:bg-blue-700 disabled:bg-slate-400"
        >
          {submitting ? <Loader2 className="h-5 w-5 animate-spin" /> : <ShieldCheck className="h-5 w-5" />}
          {submitting ? '登录中...' : '登录 PDA 终端'}
        </button>
      </form>

      <div className="text-center text-[11px] text-slate-400">
        PZD Admin WMS · Capacitor + React Mobile Terminal
      </div>
    </div>
  );
}
