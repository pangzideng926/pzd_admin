import { useEffect, useState, type ReactNode } from 'react';
import { CheckCircle2, ChevronLeft, Menu, Settings, WifiOff, X } from 'lucide-react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useOnlineStatus, usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import { PdaOfflineQueueDrawer } from './PdaOfflineQueueDrawer';
import { PdaSubmitStatusBanner } from './PdaSubmitStatusBanner';

interface PdaShellProps {
  title: string;
  children: ReactNode;
  hideBackHome?: boolean;
  pageKey?: string;
  variant?: 'home' | 'work';
  hideOfflineButton?: boolean;
}

export function PdaShell({
  title,
  children,
  hideBackHome = false,
  pageKey,
  variant = 'work',
  hideOfflineButton = false,
}: PdaShellProps) {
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
  const offlineCount = usePdaOfflineQueueStore((s) => s.items.length);
  const pendingSubmit = usePdaPendingSubmitStore((s) => s.pending);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [logoutBlock, setLogoutBlock] = useState<string | null>(null);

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

  const isHome = variant === 'home' || location.pathname === '/' || hideBackHome;

  const handleLogout = async () => {
    if (offlineCount > 0 || pendingSubmit) {
      setLogoutBlock('有待确认记录，不能退出');
      return;
    }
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
    <div
      data-page-key={pageKey}
      className="mx-auto flex min-h-dvh w-full max-w-[440px] flex-col overflow-x-hidden bg-pda-bg text-pda-title shadow-sm"
    >
      <header className="sticky top-0 z-30 grid h-12 grid-cols-[40px_minmax(0,1fr)_auto] items-center border-b border-[#f0f0f0] bg-white px-1">
        <div className="flex items-center justify-center">
          {isHome ? (
            <button
              type="button"
              aria-label="打开菜单"
              onClick={() => setDrawerOpen(true)}
              className="flex h-8 w-8 items-center justify-center text-pda-title"
            >
              <Menu className="h-5 w-5" />
            </button>
          ) : (
            <button
              type="button"
              aria-label="返回主页"
              onClick={() => navigate('/')}
              className="flex h-8 w-8 items-center justify-center text-pda-title"
            >
              <ChevronLeft className="h-5 w-5" />
            </button>
          )}
        </div>
        <h1 className="flex min-w-0 items-center justify-center gap-1 truncate px-1 text-base font-bold">
          {isHome ? (
            <span className="flex h-6 w-6 shrink-0 items-center justify-center rounded-md bg-pda-primary text-xs font-extrabold text-white">
              P
            </span>
          ) : null}
          <span className="truncate">{title}</span>
        </h1>
        <div className="flex items-center justify-end gap-0.5 pr-0.5">
          <span
            data-testid="pda-online-indicator"
            aria-label={isOnline ? '在线' : '离线'}
            className={`inline-flex h-8 w-8 items-center justify-center ${isOnline ? 'text-pda-ok' : 'text-pda-danger'}`}
          >
            <span className={`h-2 w-2 rounded-full ${isOnline ? 'bg-pda-ok' : 'bg-pda-danger'}`} />
            <span className="sr-only">{isOnline ? '在线' : '离线'}</span>
          </span>
          {hideOfflineButton ? null : <PdaOfflineQueueDrawer />}
          <button
            type="button"
            aria-label="设置"
            onClick={() => setDrawerOpen(true)}
            className="flex h-8 w-8 items-center justify-center rounded-md border border-[#d6e4f8] bg-[#eef4fd] text-pda-primary"
          >
            <Settings className="h-4 w-4" />
          </button>
        </div>
      </header>

      {!isOnline ? (
        <div
          role="alert"
          data-testid="pda-offline-banner"
          className="flex items-center gap-2 bg-[#fff4e5] px-3.5 py-2 text-xs font-semibold text-[#9a5b00]"
        >
          <WifiOff className="h-4 w-4 shrink-0" />
          <span>当前离线 · 恢复网络后逐笔确认，不会自动过账</span>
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

      <main className="flex-1 space-y-3 overflow-x-hidden pb-4">{children}</main>

      {drawerOpen ? (
        <div className="fixed inset-0 z-50 flex justify-start bg-black/45" role="presentation">
          <div role="dialog" aria-label="作业菜单" className="flex h-full w-[78%] max-w-[320px] flex-col bg-white">
            <div className="flex items-center justify-between border-b border-[#f0f0f0] px-4 py-4">
              <div>
                <div className="text-base font-bold">作业员：{user?.name || user?.account || '未加载'}</div>
                <div className="text-xs text-pda-muted">租户：{tenantCode}</div>
              </div>
              <button type="button" aria-label="关闭菜单" onClick={() => setDrawerOpen(false)} className="text-pda-muted">
                <X className="h-5 w-5" />
              </button>
            </div>
            {logoutBlock ? <div className="px-4 py-3 text-sm text-pda-danger">{logoutBlock}</div> : null}
            <div className="mt-auto p-4">
              <button
                type="button"
                aria-label="退出登录"
                onClick={() => void handleLogout()}
                className="flex h-11 w-full items-center justify-center rounded-pda border border-pda-border text-base"
              >
                退出登录
              </button>
            </div>
          </div>
        </div>
      ) : null}
    </div>
  );
}
