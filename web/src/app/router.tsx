import { Suspense, useMemo, type ReactNode } from 'react';
import { FileQuestion, Loader2, ShieldAlert } from 'lucide-react';
import {
  BrowserRouter,
  Navigate,
  Route,
  Routes,
  useLocation,
  useNavigate,
} from 'react-router-dom';
import AdminLayout from '@/app/layouts/AdminLayout';
import {
  KNOWN_STATIC_ROUTES,
  ROUTE_COMPONENTS,
  buildDynamicRoutes,
} from '@/app/routeRegistry';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import { Button } from '@/components/ui/button';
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

export function PermissionGuard({
  permissionCode,
  children,
}: {
  permissionCode?: string | null;
  children: ReactNode;
}) {
  const { hasPermission } = useAuth();
  const accessToken = useAuthStore((s) => s.accessToken);
  const meLoaded = useAuthStore((s) => s.meLoaded);
  if (accessToken && !meLoaded) {
    return <PageLoading />;
  }
  if (permissionCode && !hasPermission(permissionCode)) {
    return <Navigate to="/403" replace />;
  }
  return <>{children}</>;
}

function PageLoading() {
  return (
    <div className="flex min-h-[240px] items-center justify-center">
      <Loader2 className="h-7 w-7 animate-spin text-primary" />
    </div>
  );
}

function ForbiddenPage() {
  const navigate = useNavigate();
  return (
    <div className="flex min-h-[380px] flex-col items-center justify-center gap-4 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-2xl bg-destructive/10 text-destructive">
        <ShieldAlert className="h-7 w-7" />
      </div>
      <div className="space-y-1">
        <h2 className="text-2xl font-bold tracking-tight">403</h2>
        <p className="text-sm text-muted-foreground">抱歉，您没有权限访问该页面。</p>
      </div>
      <Button onClick={() => navigate('/dashboard')}>返回工作台</Button>
    </div>
  );
}

function NotFoundPage() {
  const navigate = useNavigate();
  return (
    <div className="flex min-h-[380px] flex-col items-center justify-center gap-4 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-2xl bg-muted text-muted-foreground">
        <FileQuestion className="h-7 w-7" />
      </div>
      <div className="space-y-1">
        <h2 className="text-2xl font-bold tracking-tight">404</h2>
        <p className="text-sm text-muted-foreground">抱歉，您访问的页面不存在。</p>
      </div>
      <Button onClick={() => navigate('/dashboard')}>返回工作台</Button>
    </div>
  );
}

function UnknownOrLoadingRoute() {
  const accessToken = useAuthStore((s) => s.accessToken);
  const meLoaded = useAuthStore((s) => s.meLoaded);
  if (accessToken && !meLoaded) {
    return <PageLoading />;
  }
  return <NotFoundPage />;
}

export function AppRoutes() {
  const menus = useAuthStore((s) => s.menus);
  const dynamicRoutes = useMemo(
    () => buildDynamicRoutes(filterMenusByClient(menus, 'web')),
    [menus],
  );
  const fallbackStaticRoutes = useMemo(() => {
    const dynamicPaths = new Set(dynamicRoutes.map((r) => r.path));
    return KNOWN_STATIC_ROUTES.filter(
      (sr) =>
        sr.path !== '/lc/pages' &&
        sr.path !== '/lc/datasources' &&
        sr.path !== '/lc/transitions' &&
        !dynamicPaths.has(sr.path),
    );
  }, [dynamicRoutes]);
  const LowCodeConfig = ROUTE_COMPONENTS['lowcode/config'];
  const LowCodeDataSources = ROUTE_COMPONENTS['lowcode/datasources'];
  const LowCodeTransitions = ROUTE_COMPONENTS['lowcode/transitions'];
  const LowCodeRuntime = ROUTE_COMPONENTS['lowcode/runtime'];
  const OnboardingWizard = ROUTE_COMPONENTS.onboarding;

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
          path="onboarding"
          element={
            <Suspense fallback={<PageLoading />}>
              <OnboardingWizard />
            </Suspense>
          }
        />
        <Route
          path="lc/pages"
          element={
            <PermissionGuard permissionCode="lowcode:page:select">
              <Suspense fallback={<PageLoading />}>
                <LowCodeConfig />
              </Suspense>
            </PermissionGuard>
          }
        />
        <Route
          path="lc/datasources"
          element={
            <PermissionGuard permissionCode="lowcode:datasource:select">
              <Suspense fallback={<PageLoading />}>
                <LowCodeDataSources />
              </Suspense>
            </PermissionGuard>
          }
        />
        <Route
          path="lc/transitions"
          element={
            <PermissionGuard permissionCode="lowcode:transition:select">
              <Suspense fallback={<PageLoading />}>
                <LowCodeTransitions />
              </Suspense>
            </PermissionGuard>
          }
        />
        <Route
          path="lc/:code"
          element={
            <Suspense fallback={<PageLoading />}>
              <LowCodeRuntime />
            </Suspense>
          }
        />
        <Route
          path="lc/:code/new"
          element={
            <Suspense fallback={<PageLoading />}>
              <LowCodeRuntime />
            </Suspense>
          }
        />
        <Route
          path="lc/:code/:id"
          element={
            <Suspense fallback={<PageLoading />}>
              <LowCodeRuntime />
            </Suspense>
          }
        />
        {dynamicRoutes
          .filter(
            (r) =>
              r.path !== '/lc/pages' &&
              r.path !== '/lc/datasources' &&
              r.path !== '/lc/transitions',
          )
          .map((route) => {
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
        {fallbackStaticRoutes.map((route) => {
          const Page = ROUTE_COMPONENTS[route.componentKey];
          const normalizedPath = route.path.replace(/^\/+/, '');
          return (
            <Route
              key={`known-${route.path}`}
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
        <Route path="*" element={<UnknownOrLoadingRoute />} />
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
