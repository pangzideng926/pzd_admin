import { useEffect } from 'react';
import { create } from 'zustand';
import { createJSONStorage, persist } from 'zustand/middleware';
import type { MenuTreeNode, TokenPair, UserProfile } from '@shared/api/types';
import { MenuClient } from '@shared/api/types';
import { filterMenusByClient, hasPermission } from '@shared/auth/permissions';
import type { PdaBootstrapDto, PdaMeResponse, PdaSystemParamsDto } from './pdaTypes';

export interface PdaAuthState {
  accessToken: string | null;
  refreshToken: string | null;
  user: UserProfile | null;
  menus: MenuTreeNode[];
  permissions: string[];
  enableMes: boolean;
  activeTenantId: string | null;
  tenantCode: string;
  todoCounts: Record<string, number>;
  params: PdaSystemParamsDto;
  meLoaded: boolean;
  isOnline: boolean;

  setTokens: (tokens: TokenPair) => void;
  setTenantCode: (tenantCode: string) => void;
  setMe: (me: PdaMeResponse) => void;
  setBootstrap: (bootstrap: PdaBootstrapDto) => void;
  setOnline: (online: boolean) => void;
  clearAuth: () => void;
  can: (permissionCode?: string | null) => boolean;
}

function getInitialOnline(): boolean {
  if (typeof navigator === 'undefined') {
    return true;
  }
  return navigator.onLine !== false;
}

export function filterMobileMenus(menus: readonly MenuTreeNode[]): MenuTreeNode[] {
  return filterMenusByClient(menus, MenuClient.Mobile);
}

export const usePdaAuthStore = create<PdaAuthState>()(
  persist(
    (set, get) => ({
      accessToken: null,
      refreshToken: null,
      user: null,
      menus: [],
      permissions: [],
      enableMes: false,
      activeTenantId: null,
      tenantCode: 'default',
      todoCounts: {},
      params: {},
      meLoaded: false,
      isOnline: getInitialOnline(),

      setTokens: (tokens) =>
        set({
          accessToken: tokens.accessToken,
          refreshToken: tokens.refreshToken,
        }),

      setTenantCode: (tenantCode) =>
        set({
          tenantCode: tenantCode.trim() || 'default',
        }),

      setMe: (me) =>
        set((state) => ({
          user: me.user,
          menus: filterMobileMenus(me.menus ?? []),
          permissions: me.permissions ?? [],
          enableMes: Boolean(me.enableMes),
          activeTenantId: state.activeTenantId ?? me.user?.tenantId ?? null,
          meLoaded: true,
        })),

      setBootstrap: (bootstrap) =>
        set((state) => ({
          user: bootstrap.user,
          menus: filterMobileMenus(bootstrap.menus ?? []),
          permissions: bootstrap.permissions ?? [],
          enableMes: bootstrap.enableMes ?? state.enableMes,
          todoCounts: bootstrap.todoCounts ?? {},
          params: bootstrap.params ?? {},
          activeTenantId: state.activeTenantId ?? bootstrap.user?.tenantId ?? null,
          meLoaded: true,
        })),

      setOnline: (online) => set({ isOnline: online }),

      clearAuth: () =>
        set({
          accessToken: null,
          refreshToken: null,
          user: null,
          menus: [],
          permissions: [],
          enableMes: false,
          activeTenantId: null,
          todoCounts: {},
          params: {},
          meLoaded: false,
        }),

      can: (permissionCode) => hasPermission(get().permissions, permissionCode),
    }),
    {
      name: 'pzd-pda-auth',
      storage: createJSONStorage(() => localStorage),
      partialize: (state) => ({
        accessToken: state.accessToken,
        refreshToken: state.refreshToken,
        activeTenantId: state.activeTenantId,
        tenantCode: state.tenantCode,
        user: state.user,
        params: state.params,
      }),
    },
  ),
);

/**
 * 监听浏览器/WebView `navigator.onLine` 与 `online`/`offline` 事件，实时同步离线状态。
 */
export function useOnlineStatus(): boolean {
  const isOnline = usePdaAuthStore((s) => s.isOnline);
  const setOnline = usePdaAuthStore((s) => s.setOnline);

  useEffect(() => {
    const sync = () => {
      const next = typeof navigator === 'undefined' ? true : navigator.onLine !== false;
      setOnline(next);
    };

    sync();
    window.addEventListener('online', sync);
    window.addEventListener('offline', sync);
    return () => {
      window.removeEventListener('online', sync);
      window.removeEventListener('offline', sync);
    };
  }, [setOnline]);

  return isOnline;
}
