import { message as antdMessage } from 'antd';
import type { MessageInstance } from 'antd/es/message/interface';
import { createHttpClient } from '@/shared/api/client';
import { createEndpoints } from '@/shared/api/endpoints';
import { useAuthStore } from './stores/authStore';

let messageApi: MessageInstance | null = null;
let navigateToLogin: (() => void) | null = null;

export function registerHttpHandlers(handlers: {
  message?: MessageInstance;
  onLoginRedirect?: () => void;
}) {
  if (handlers.message) {
    messageApi = handlers.message;
  }
  if (handlers.onLoginRedirect) {
    navigateToLogin = handlers.onLoginRedirect;
  }
}

function notifyError(text: string) {
  if (messageApi) {
    messageApi.error(text);
    return;
  }
  antdMessage.error(text);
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
    notifyError(error.message || '请求失败');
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
} = createEndpoints(http);
