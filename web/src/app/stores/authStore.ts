import { create } from 'zustand';
import { createJSONStorage, persist } from 'zustand/middleware';
import type { MeResponse, MenuTreeNode, TokenPair, UserProfile } from '@/shared/api/types';

export type ThemeMode = 'light' | 'dark';

export interface OpenTab {
  key: string;
  label: string;
  closable: boolean;
}

const DEFAULT_TAB: OpenTab = {
  key: '/dashboard',
  label: '工作台',
  closable: false,
};

export interface AuthState {
  accessToken: string | null;
  refreshToken: string | null;
  user: UserProfile | null;
  menus: MenuTreeNode[];
  permissions: string[];
  enableMes: boolean;
  activeTenantId: string | null;
  meLoaded: boolean;
  theme: ThemeMode;
  openTabs: OpenTab[];

  setTokens: (tokens: TokenPair) => void;
  setMe: (me: MeResponse) => void;
  setActiveTenantId: (tenantId: string | null) => void;
  setTheme: (theme: ThemeMode) => void;
  toggleTheme: () => void;
  addTab: (tab: OpenTab) => void;
  removeTab: (key: string) => void;
  clearTabs: () => void;
  clearAuth: () => void;
}

export const useAuthStore = create<AuthState>()(
  persist(
    (set) => ({
      accessToken: null,
      refreshToken: null,
      user: null,
      menus: [],
      permissions: [],
      enableMes: false,
      activeTenantId: null,
      meLoaded: false,
      theme: 'light',
      openTabs: [DEFAULT_TAB],

      setTokens: (tokens) =>
        set({
          accessToken: tokens.accessToken,
          refreshToken: tokens.refreshToken,
        }),

      setMe: (me) =>
        set((state) => ({
          user: me.user,
          menus: me.menus ?? [],
          permissions: me.permissions ?? [],
          enableMes: Boolean(me.enableMes),
          activeTenantId: state.activeTenantId ?? me.user?.tenantId ?? null,
          meLoaded: true,
        })),

      setActiveTenantId: (tenantId) =>
        set({
          activeTenantId: tenantId,
          enableMes: false,
          meLoaded: false,
        }),

      setTheme: (theme) => set({ theme }),

      toggleTheme: () =>
        set((state) => ({
          theme: state.theme === 'light' ? 'dark' : 'light',
        })),

      addTab: (tab) =>
        set((state) => {
          if (state.openTabs.some((t) => t.key === tab.key)) {
            return state;
          }
          return { openTabs: [...state.openTabs, tab] };
        }),

      removeTab: (key) =>
        set((state) => ({
          openTabs: state.openTabs.filter((t) => !t.closable || t.key !== key),
        })),

      clearTabs: () => set({ openTabs: [DEFAULT_TAB] }),

      clearAuth: () =>
        set({
          accessToken: null,
          refreshToken: null,
          user: null,
          menus: [],
          permissions: [],
          enableMes: false,
          activeTenantId: null,
          meLoaded: false,
          openTabs: [DEFAULT_TAB],
        }),
    }),
    {
      name: 'pzd-admin-auth',
      storage: createJSONStorage(() => localStorage),
      partialize: (state) => ({
        accessToken: state.accessToken,
        refreshToken: state.refreshToken,
        theme: state.theme,
        activeTenantId: state.activeTenantId,
      }),
    },
  ),
);
