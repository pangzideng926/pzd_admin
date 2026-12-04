import { useEffect, type ReactNode } from 'react';
import { CheckCircle2, Home, LogOut, WifiOff, X } from 'lucide-react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { PdaOfflineQueueDrawer } from './PdaOfflineQueueDrawer';
import { PdaSubmitStatusBanner } from './PdaSubmitStatusBanner';

interface PdaShellProps {
  title: string;
  children: ReactNode;
  hideBackHome?: boolean;
}

export function PdaShell({ title, children, hideBackHome = false }: PdaShellProps) {
  const navigate = useNavigate();
  const location = useLocation();
  const isOnline = useOnlineStatus();
  const accessToken = usePdaAuthStore((s) => s.accessToken);
  const meLoaded = usePdaAuthStore((s) => s.meLoaded);
  const user = usePdaAuthStore((s) => s.user);
  const tenantCode = usePdaAuthStore((s) => s.tenantCode);
  const refreshToken = usePdaAuthStore((s) => s.refreshToken);
  const setBootstrap = usePdaAuthStore((s) => s.setBootstrap);
  const clearAuth = usePdaAuthStore((s) => s.clearAuth);
  const lastSyncSummary = usePdaOfflineQueueStore((s) => s.lastSyncSummary);
  const dismissSyncSummary = usePdaOfflineQueueStore((s) => s.dismissSyncSummary);

  useEffect(() => {
    if (!accessToken || meLoaded) {
      return;
    }
    let cancelled = false;
    void pdaApi
      .bootstrap()
      .then((boot) => {
        if (!cancelled) {
          setBootstrap(boot);
        }
      })
      .catch(() => {
        // Ignore silent bootstrap error on shell mount
      });
    return () => {
      cancelled = true;
    };
  }, [accessToken, meLoaded, setBootstrap]);

  const isHome = location.pathname === '/' || hideBackHome;

  const handleLogout = async () => {
    try {
      await pdaApi.logout(refreshToken);
    } catch {
      // Ignore logout transport failure
    } finally {
      clearAuth();
      navigate('/login', { replace: true });
    }
  };

  return (
    <div className="mx-auto flex min-h-dvh w-full max-w-[430px] flex-col bg-slate-100 shadow-sm">
      <header className="sticky top-0 z-30 flex h-14 items-center justify-between gap-2 bg-slate-900 px-3 text-white shadow">
        <div className="flex min-w-0 items-center gap-2">
          {!isHome ? (
            <button
              type="button"
              aria-label="返回主页"
              onClick={() => navigate('/')}
              className="flex h-9 w-9 shrink-0 items-center justify-center rounded-lg bg-slate-800 text-slate-100 active:bg-slate-700"
            >
              <Home className="h-4 w-4" />
            </button>
          ) : null}
          <h1 className="truncate text-base font-bold tracking-tight">{title}</h1>
        </div>

        <div className="flex shrink-0 items-center gap-1.5">
          <PdaOfflineQueueDrawer />

          <span
            data-testid="pda-online-indicator"
            className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-semibold ${
              isOnline
                ? 'bg-emerald-500/20 text-emerald-300'
                : 'bg-red-500/25 text-red-200'
            }`}
          >
            <span
              className={`h-2 w-2 rounded-full ${
                isOnline ? 'bg-emerald-400' : 'animate-pulse bg-red-400'
              }`}
            />
            {isOnline ? '在线' : '离线'}
          </span>

          <span className="hidden max-w-[110px] truncate rounded bg-slate-800 px-2 py-0.5 text-[11px] text-slate-200 sm:inline-block">
            {tenantCode}·{user?.name || user?.account || '操作员'}
          </span>

          <button
            type="button"
            aria-label="退出登录"
            onClick={() => void handleLogout()}
            className="flex h-9 w-9 items-center justify-center rounded-lg bg-slate-800 text-slate-200 active:bg-slate-700"
          >
            <LogOut className="h-4 w-4" />
          </button>
        </div>
      </header>

      <div className="flex items-center justify-between bg-slate-800 px-3 py-1 text-[11px] text-slate-300">
        <span>租户：{tenantCode}</span>
        <span>作业员：{user?.name || user?.account || '未加载'}</span>
      </div>

      {!isOnline ? (
        <div
          role="alert"
          data-testid="pda-offline-banner"
          className="flex items-center gap-2 border-b border-red-300 bg-red-600 px-3 py-2 text-xs font-semibold text-white"
        >
          <WifiOff className="h-4 w-4 shrink-0" />
          <span>当前处于离线状态，支持暂存离线队列（联网自动同步）</span>
        </div>
      ) : null}

      <PdaSubmitStatusBanner />

      {lastSyncSummary ? (
        <div
          role="status"
          data-testid="pda-offline-sync-banner"
          className={`flex items-start justify-between gap-2 border-b px-3 py-2 text-xs font-semibold ${
            lastSyncSummary.failed > 0
              ? 'border-amber-200 bg-amber-50 text-amber-900'
              : 'border-emerald-200 bg-emerald-50 text-emerald-900'
          }`}
        >
          <div className="flex items-start gap-1.5">
            <CheckCircle2 className="mt-0.5 h-3.5 w-3.5 shrink-0" />
            <span>{lastSyncSummary.message}</span>
          </div>
          <button
            type="button"
            aria-label="关闭同步提示"
            onClick={() => dismissSyncSummary()}
            className="shrink-0 rounded p-0.5 text-current opacity-70 hover:opacity-100"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      ) : null}

      <main className="flex-1 space-y-3 p-3 pb-8">{children}</main>
    </div>
  );
}
