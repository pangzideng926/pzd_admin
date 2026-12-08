import { useEffect, useMemo, useRef, useState } from 'react';
import { Menu, Search } from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { hasAnyPermission, hasPermission } from '@shared/auth/permissions';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import { usePdaOfflineQueueStore } from '@/core/pdaOfflineQueue';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import { FEATURE_CATALOG, FEATURE_GROUPS, routeForDocType, type FeatureItem } from '@/menu/featureCatalog';
import { PdaShell } from '@/components/PdaShell';
import { MenuGrid } from '@/ui/MenuGrid';
import { Notice } from '@/ui/Notice';
import { SectionHeader } from '@/ui/SectionHeader';
import { toast } from '@/ui/feedbackApi';

function todoBadge(todoCounts: Record<string, number>, keys?: string[]) {
  if (!keys || keys.length === 0) {
    return 0;
  }
  return keys.reduce((sum, key) => {
    const value = todoCounts[key];
    return sum + (typeof value === 'number' && value > 0 ? value : 0);
  }, 0);
}

function canSee(item: FeatureItem, permissions: string[], enableMes: boolean) {
  if (item.requiresMes && !enableMes) {
    return false;
  }
  if (permissions.length === 0) {
    return true;
  }
  if (item.anyPermissions && item.anyPermissions.length > 0) {
    return hasAnyPermission(permissions, item.anyPermissions);
  }
  return hasPermission(permissions, item.permission);
}

export default function HomePage() {
  const navigate = useNavigate();
  const permissions = usePdaAuthStore((s) => s.permissions);
  const enableMes = usePdaAuthStore((s) => s.enableMes);
  const todoCounts = usePdaAuthStore((s) => s.todoCounts);
  const setBootstrap = usePdaAuthStore((s) => s.setBootstrap);
  const pendingItems = usePdaOfflineQueueStore((s) => s.items.length);
  const pendingSubmit = usePdaPendingSubmitStore((s) => s.pending);
  const [keyword, setKeyword] = useState('');
  const searchRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let cancelled = false;
    pdaApi
      .bootstrap()
      .then((boot) => {
        if (!cancelled) {
          setBootstrap(boot);
        }
      })
      .catch(() => {
        // 查询失败留在页内，不弹窗打断首页
      });
    return () => {
      cancelled = true;
    };
  }, [setBootstrap]);

  useEffect(() => {
    searchRef.current?.focus();
  }, []);

  const visible = useMemo(
    () => FEATURE_CATALOG.filter((item) => canSee(item, permissions, enableMes)),
    [permissions, enableMes],
  );

  const filtered = useMemo(() => {
    const q = keyword.trim().toLowerCase();
    if (!q) {
      return visible;
    }
    return visible.filter((item) => item.title.toLowerCase().includes(q) || item.group.includes(keyword.trim()));
  }, [keyword, visible]);

  const pendingCount = pendingItems + (pendingSubmit ? 1 : 0);
  const productionVisible = visible.some((item) => item.group === '生产');

  const jumpByCode = async (raw: string) => {
    const code = raw.trim();
    if (!code) {
      return;
    }
    const menuHit = visible.find((item) => item.title === code);
    if (menuHit) {
      navigate(menuHit.path);
      return;
    }
    try {
      const resolved = await pdaApi.resolveScanGet(code);
      const docType = resolved.document?.pageCode;
      const route = routeForDocType(docType);
      if (route) {
        navigate(`${route}?docNo=${encodeURIComponent(resolved.document?.docNo || code)}`);
        return;
      }
      if (resolved.kind && resolved.kind !== 'unknown' && resolved.kind !== 'document') {
        navigate(`/q/scan?code=${encodeURIComponent(code)}`);
        return;
      }
      toast('未识别单据');
    } catch {
      toast('未识别单据');
    }
  };

  return (
    <PdaShell variant="home" title="作业首页" pageKey="foundation-workbench" hideBackHome>
      <div className="px-3.5 pt-2.5">
        <label className="flex h-[38px] items-center gap-2 rounded-[19px] bg-pda-card px-3.5 text-pda-muted">
          <Search className="h-4 w-4 shrink-0" />
          <input
            ref={searchRef}
            autoFocus
            value={keyword}
            onChange={(event) => setKeyword(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') {
                event.preventDefault();
                const next = event.currentTarget.value.replace(/[\r\n]/g, '').trim();
                setKeyword('');
                if (next) {
                  void jumpByCode(next);
                }
              }
            }}
            placeholder="搜索功能菜单 / 扫单号直达"
            aria-label="搜索功能菜单"
            className="h-full min-w-0 flex-1 bg-transparent text-sm text-pda-title outline-none placeholder:text-pda-muted"
          />
        </label>
      </div>

      {pendingCount > 0 ? (
        <Notice tone="warn" actionLabel="去处理" onAction={() => navigate('/pending')}>
          {pendingCount} 笔提交待确认
        </Notice>
      ) : null}

      {FEATURE_GROUPS.map((group) => {
        const tiles = filtered.filter((item) => item.group === group);
        if (tiles.length === 0) {
          return null;
        }
        return (
          <section
            key={group}
            data-testid={group === '生产' && productionVisible ? 'pda-mes-entry-section' : undefined}
          >
            <SectionHeader title={group} />
            <MenuGrid
              tiles={tiles.map((item) => ({
                code: item.code,
                title: item.title,
                icon: item.icon,
                badge: todoBadge(todoCounts, item.todoKeys),
                badgeTestId: item.badgeTestId,
                testId: item.testId,
                onClick: () => navigate(item.path),
              }))}
            />
          </section>
        );
      })}

      {keyword.trim() && filtered.length === 0 ? (
        <button
          type="button"
          onClick={() => void jumpByCode(keyword)}
          className="mx-3.5 mt-3 flex h-11 w-[calc(100%-28px)] items-center justify-center gap-2 rounded-pda bg-pda-primary text-white"
        >
          <Menu className="h-4 w-4" />
          按单号打开
        </button>
      ) : null}
    </PdaShell>
  );
}
