import { toast } from 'sonner';
import { createHttpClient } from '@/shared/api/client';
import { createEndpoints } from '@/shared/api/endpoints';
import { useAuthStore } from './stores/authStore';

let navigateToLogin: (() => void) | null = null;

export function registerHttpHandlers(handlers: {
  onLoginRedirect?: () => void;
}) {
  if (handlers.onLoginRedirect) {
    navigateToLogin = handlers.onLoginRedirect;
  }
}

export const http = createHttpClient({
  baseURL: '/api/v1',
  getAccessToken: () => useAuthStore.getState().accessToken,
  getRefreshToken: () => useAuthStore.getState().refreshToken,
  getTenantId: () => useAuthStore.getState().activeTenantId,
  onTokensRefreshed: (tokens) => {
    useAuthStore.getState().setTokens(tokens);
  },
  onAuthFailed: () => {
    useAuthStore.getState().clearAuth();
    if (navigateToLogin) {
      navigateToLogin();
      return;
    }
    if (window.location.pathname !== '/login') {
      window.location.replace('/login');
    }
  },
  onError: (error) => {
    toast.error(error.message || '请求失败');
  },
});

export const {
  authApi,
  tenantApi,
  orgApi,
  postApi,
  userApi,
  roleApi,
  menuApi,
  dictApi,
  actionApi,
} = createEndpoints(http);
