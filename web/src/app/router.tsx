import { Suspense, useMemo, type ReactNode } from 'react';
import { Button, Result, Spin } from 'antd';
import {
  BrowserRouter,
  Navigate,
  Route,
  Routes,
  useLocation,
  useNavigate,
} from 'react-router-dom';
import AdminLayout from '@/app/layouts/AdminLayout';
import { ROUTE_COMPONENTS, buildDynamicRoutes } from '@/app/routeRegistry';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import LoginPage from '@/features/auth/LoginPage';
import DashboardPage from '@/features/dashboard/DashboardPage';
import { filterMenusByClient } from '@/shared/auth/permissions';

function RequireAuth({ children }: { children: ReactNode }) {
  const accessToken = useAuthStore((s) => s.accessToken);
  const location = useLocation();

  if (!accessToken) {
    return <Navigate to="/login" replace state={{ from: location }} />;
  }

  return <>{children}</>;
}

function PermissionGuard({
  permissionCode,
  children,
}: {
  permissionCode?: string | null;
  children: ReactNode;
}) {
  const { hasPermission } = useAuth();
  if (permissionCode && !hasPermission(permissionCode)) {
    return <Navigate to="/403" replace />;
  }
  return <>{children}</>;
}

function PageLoading() {
  return (
    <div style={{ display: 'flex', justifyContent: 'center', padding: 48 }}>
      <Spin size="large" />
    </div>
  );
}

function ForbiddenPage() {
  const navigate = useNavigate();
  return (
    <Result
      status="403"
      title="403"
      subTitle="抱歉，您没有权限访问该页面。"
      extra={
        <Button type="primary" onClick={() => navigate('/dashboard')}>
          返回工作台
        </Button>
      }
    />
  );
}

function NotFoundPage() {
  const navigate = useNavigate();
  return (
    <Result
      status="404"
      title="404"
      subTitle="抱歉，您访问的页面不存在。"
      extra={
        <Button type="primary" onClick={() => navigate('/dashboard')}>
          返回工作台
        </Button>
      }
    />
  );
}

function AppRoutes() {
  const menus = useAuthStore((s) => s.menus);
  const dynamicRoutes = useMemo(
    () => buildDynamicRoutes(filterMenusByClient(menus, 'web')),
    [menus],
  );
  const LowCodeRuntime = ROUTE_COMPONENTS['lowcode/runtime'];

  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route
        path="/"
        element={
          <RequireAuth>
            <AdminLayout />
          </RequireAuth>
        }
      >
        <Route index element={<Navigate to="/dashboard" replace />} />
        <Route path="dashboard" element={<DashboardPage />} />
        <Route
          path="lowcode/runtime/:code"
          element={
            <Suspense fallback={<PageLoading />}>
              <LowCodeRuntime />
            </Suspense>
          }
        />
        {dynamicRoutes.map((route) => {
          const Page = route.Component;
          const normalizedPath = route.path.replace(/^\/+/, '');
          return (
            <Route
              key={route.id}
              path={normalizedPath}
              element={
                <PermissionGuard permissionCode={route.permissionCode}>
                  <Suspense fallback={<PageLoading />}>
                    <Page />
                  </Suspense>
                </PermissionGuard>
              }
            />
          );
        })}
        <Route path="403" element={<ForbiddenPage />} />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

export function AppRouter() {
  return (
    <BrowserRouter>
      <AppRoutes />
    </BrowserRouter>
  );
}
