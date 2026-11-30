import '@ant-design/v5-patch-for-react-19';
import { StrictMode, useEffect } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App as AntdApp, ConfigProvider, theme as antdTheme } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { createRoot } from 'react-dom/client';
import { registerHttpHandlers } from '@/app/http';
import { AppRouter } from '@/app/router';
import { useAuthStore } from '@/app/stores/authStore';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 1,
      refetchOnWindowFocus: false,
    },
  },
});

function AppBridge() {
  const { message } = AntdApp.useApp();

  useEffect(() => {
    registerHttpHandlers({ message });
  }, [message]);

  return <AppRouter />;
}

export function RootApp() {
  const themeMode = useAuthStore((s) => s.theme);

  return (
    <QueryClientProvider client={queryClient}>
      <ConfigProvider
        locale={zhCN}
        theme={{
          algorithm:
            themeMode === 'dark'
              ? antdTheme.darkAlgorithm
              : antdTheme.defaultAlgorithm,
        }}
      >
        <AntdApp>
          <AppBridge />
        </AntdApp>
      </ConfigProvider>
    </QueryClientProvider>
  );
}

const rootElement = document.getElementById('root');
if (rootElement) {
  createRoot(rootElement).render(
    <StrictMode>
      <RootApp />
    </StrictMode>,
  );
}
