import '@ant-design/v5-patch-for-react-19';
import './index.css';
import { StrictMode, useEffect } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App as AntdApp, ConfigProvider, theme as antdTheme } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { createRoot } from 'react-dom/client';
import { Toaster } from 'sonner';
import { AppRouter } from '@/app/router';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 1,
      refetchOnWindowFocus: false,
    },
  },
});

export function RootApp() {
  const themeMode = useAuthStore((s) => s.theme);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', themeMode === 'dark');
  }, [themeMode]);

  return (
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>
        {/* Minimal Ant Design wrapper kept temporarily for unmigrated Wave 2 features */}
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
            <AppRouter />
          </AntdApp>
        </ConfigProvider>
        <Toaster
          richColors
          position="top-right"
          theme={themeMode === 'dark' ? 'dark' : 'light'}
        />
      </TooltipProvider>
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
