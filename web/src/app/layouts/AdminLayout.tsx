import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ChevronDown,
  ChevronRight,
  ClipboardList,
  KeyRound,
  LogOut,
  Moon,
  PanelLeftClose,
  PanelLeftOpen,
  Sparkles,
  Sun,
  User,
  X,
} from 'lucide-react';
import { Outlet, useLocation, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { authApi, tenantApi } from '@/app/http';
import { buildDynamicRoutes, resolveMenuRoutePath } from '@/app/routeRegistry';
import { useAuthStore } from '@/app/stores/authStore';
import { tasksApi } from '@/features/system/tasks/api';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Tooltip, TooltipContent, TooltipTrigger } from '@/components/ui/tooltip';
import { MenuIcon } from '@/lib/icons';
import { cn } from '@/lib/utils';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';
import { filterMenusByClient } from '@/shared/auth/permissions';

interface NavMenuItem {
  key: string;
  title: string;
  path?: string;
  icon?: string | null;
  children?: NavMenuItem[];
}

function buildNavItems(nodes: readonly MenuTreeNode[]): NavMenuItem[] {
  const result: NavMenuItem[] = [];
  for (const node of nodes) {
    if (node.type === MenuType.Button || !node.visible) {
      continue;
    }
    const children = node.children ? buildNavItems(node.children) : undefined;
    const resolvedPath =
      node.type === MenuType.Directory ? undefined : resolveMenuRoutePath(node) || `/${node.id}`;
    result.push({
      key: node.id,
      title: node.title,
      path: resolvedPath,
      icon: node.icon,
      children: children && children.length > 0 ? children : undefined,
    });
  }
  return result;
}

function findBreadcrumbTrail(
  items: readonly NavMenuItem[],
  pathname: string,
  trail: string[] = [],
): string[] | null {
  for (const item of items) {
    const nextTrail = [...trail, item.title];
    if (item.path === pathname) {
      return nextTrail;
    }
    if (item.children?.length) {
      const matched = findBreadcrumbTrail(item.children, pathname, nextTrail);
      if (matched) {
        return matched;
      }
    }
  }
  return null;
}

function collectAncestorKeys(
  items: readonly NavMenuItem[],
  pathname: string,
): string[] {
  const keys: string[] = [];
  const walk = (list: readonly NavMenuItem[], ancestors: string[]): boolean => {
    for (const item of list) {
      if (item.path === pathname) {
        keys.push(...ancestors);
        return true;
      }
      if (item.children?.length && walk(item.children, [...ancestors, item.key])) {
        return true;
      }
    }
    return false;
  };
  walk(items, []);
  return keys;
}

export default function AdminLayout() {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();

  const accessToken = useAuthStore((s) => s.accessToken);
  const refreshToken = useAuthStore((s) => s.refreshToken);
  const user = useAuthStore((s) => s.user);
  const menus = useAuthStore((s) => s.menus);
  const activeTenantId = useAuthStore((s) => s.activeTenantId);
  const meLoaded = useAuthStore((s) => s.meLoaded);
  const theme = useAuthStore((s) => s.theme);
  const openTabs = useAuthStore((s) => s.openTabs);

  const setMe = useAuthStore((s) => s.setMe);
  const setActiveTenantId = useAuthStore((s) => s.setActiveTenantId);
  const toggleTheme = useAuthStore((s) => s.toggleTheme);
  const addTab = useAuthStore((s) => s.addTab);
  const removeTab = useAuthStore((s) => s.removeTab);
  const clearAuth = useAuthStore((s) => s.clearAuth);

  const [collapsed, setCollapsed] = useState(false);
  const [expandedKeys, setExpandedKeys] = useState<Record<string, boolean>>({});
  const [pwdModalOpen, setPwdModalOpen] = useState(false);
  const [pwdSubmitting, setPwdSubmitting] = useState(false);
  const [oldPassword, setOldPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [pwdError, setPwdError] = useState<string | null>(null);

  useEffect(() => {
    document.documentElement.classList.toggle('dark', theme === 'dark');
  }, [theme]);

  const meQuery = useQuery({
    queryKey: ['auth', 'me', activeTenantId],
    queryFn: () => authApi.me(),
    enabled: Boolean(accessToken) && !meLoaded,
    staleTime: 60 * 1000,
  });

  useEffect(() => {
    if (meQuery.data) {
      setMe(meQuery.data);
    }
  }, [meQuery.data, setMe]);

  const tenantsQuery = useQuery({
    queryKey: ['tenants', 'all'],
    queryFn: () => tenantApi.list(),
    enabled: Boolean(user?.isSuperAdmin),
    staleTime: 5 * 60 * 1000,
  });

  const myTaskCountQuery = useQuery({
    queryKey: ['tasks', 'my-count', activeTenantId],
    queryFn: () => tasksApi.getMyCount(),
    enabled: Boolean(accessToken),
    refetchInterval: 30 * 1000,
    staleTime: 15 * 1000,
  });

  const myTaskCount = myTaskCountQuery.data?.count ?? 0;

  const webMenus = useMemo(() => filterMenusByClient(menus, 'web'), [menus]);
  const navItems = useMemo<NavMenuItem[]>(
    () => [
      {
        key: 'dashboard',
        title: '工作台',
        path: '/dashboard',
        icon: 'DashboardOutlined',
      },
      ...buildNavItems(webMenus),
    ],
    [webMenus],
  );

  const dynamicRoutes = useMemo(() => buildDynamicRoutes(webMenus), [webMenus]);

  const activeAncestors = useMemo(
    () => new Set(collectAncestorKeys(navItems, location.pathname)),
    [navItems, location.pathname],
  );

  useEffect(() => {
    const pathname = location.pathname;
    if (pathname === '/403' || pathname === '/login') {
      return;
    }
    if (pathname === '/dashboard') {
      addTab({ key: '/dashboard', label: '工作台', closable: false });
      return;
    }
    const matched = dynamicRoutes.find((r) => r.path === pathname);
    if (matched) {
      addTab({ key: pathname, label: matched.title, closable: true });
    }
  }, [location.pathname, dynamicRoutes, addTab]);

  const breadcrumbs = useMemo(() => {
    if (location.pathname === '/dashboard') {
      return ['工作台'];
    }
    const found = findBreadcrumbTrail(navItems, location.pathname);
    if (found) {
      return found;
    }
    const matched = dynamicRoutes.find((r) => r.path === location.pathname);
    if (matched) {
      return [matched.title];
    }
    if (location.pathname === '/403') {
      return ['无权访问'];
    }
    return ['工作台'];
  }, [navItems, dynamicRoutes, location.pathname]);

  const handleLogout = async () => {
    try {
      await authApi.logout(refreshToken);
    } catch {
      // Best-effort logout
    } finally {
      clearAuth();
      queryClient.clear();
      navigate('/login', { replace: true });
    }
  };

  const handleTenantSwitch = async (tenantId: string) => {
    setActiveTenantId(tenantId);
    await queryClient.invalidateQueries();
  };

  const resetPasswordForm = () => {
    setOldPassword('');
    setNewPassword('');
    setConfirmPassword('');
    setPwdError(null);
  };

  const handlePasswordSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setPwdError(null);

    if (!oldPassword) {
      setPwdError('请输入原密码');
      return;
    }
    if (newPassword.length < 6) {
      setPwdError('新密码长度至少 6 位');
      return;
    }
    if (newPassword !== confirmPassword) {
      setPwdError('两次输入的密码不一致');
      return;
    }

    setPwdSubmitting(true);
    try {
      await authApi.changePassword({
        oldPassword,
        newPassword,
      });
      toast.success('密码修改成功，请重新登录');
      setPwdModalOpen(false);
      resetPasswordForm();
      clearAuth();
      queryClient.clear();
      navigate('/login', { replace: true });
    } catch {
      // Handled by http interceptor
    } finally {
      setPwdSubmitting(false);
    }
  };

  const handleCloseTab = (targetKey: string) => {
    const currentIndex = openTabs.findIndex((t) => t.key === targetKey);
    removeTab(targetKey);
    if (location.pathname === targetKey) {
      const remaining = openTabs.filter((t) => !t.closable || t.key !== targetKey);
      const fallbackTab =
        remaining[Math.min(currentIndex, remaining.length - 1)] || remaining[0];
      navigate(fallbackTab?.key || '/dashboard');
    }
  };

  const toggleGroup = (key: string) => {
    setExpandedKeys((prev) => {
      const current = prev[key] ?? activeAncestors.has(key);
      return { ...prev, [key]: !current };
    });
  };

  const renderSidebarItem = (item: NavMenuItem, depth = 0) => {
    const hasChildren = Boolean(item.children && item.children.length > 0);
    const isExpanded = expandedKeys[item.key] ?? activeAncestors.has(item.key);
    const isActive = item.path === location.pathname;

    if (collapsed && depth === 0) {
      if (hasChildren) {
        return (
          <DropdownMenu key={item.key}>
            <Tooltip>
              <TooltipTrigger asChild>
                <DropdownMenuTrigger asChild>
                  <button
                    type="button"
                    className="flex h-10 w-full items-center justify-center rounded-lg text-sidebar-foreground/80 transition-colors hover:bg-sidebar-accent hover:text-sidebar-accent-foreground cursor-pointer"
                  >
                    <MenuIcon name={item.icon} className="h-4.5 w-4.5" />
                  </button>
                </DropdownMenuTrigger>
              </TooltipTrigger>
              <TooltipContent side="right">{item.title}</TooltipContent>
            </Tooltip>
            <DropdownMenuContent side="right" align="start" className="w-44">
              <DropdownMenuLabel>{item.title}</DropdownMenuLabel>
              <DropdownMenuSeparator />
              {item.children!.map((child) => (
                <DropdownMenuItem
                  key={child.key}
                  onClick={() => child.path && navigate(child.path)}
                >
                  <MenuIcon name={child.icon} className="h-4 w-4" />
                  <span>{child.title}</span>
                </DropdownMenuItem>
              ))}
            </DropdownMenuContent>
          </DropdownMenu>
        );
      }

      return (
        <Tooltip key={item.key}>
          <TooltipTrigger asChild>
            <button
              type="button"
              onClick={() => item.path && navigate(item.path)}
              className={cn(
                'relative flex h-10 w-full items-center justify-center rounded-lg transition-colors cursor-pointer',
                isActive
                  ? 'bg-sidebar-accent text-sidebar-accent-foreground font-medium'
                  : 'text-sidebar-foreground/80 hover:bg-sidebar-accent/70 hover:text-sidebar-accent-foreground',
              )}
            >
              {isActive ? (
                <span className="absolute left-0 top-2 bottom-2 w-1 rounded-r-full bg-primary" />
              ) : null}
              <MenuIcon name={item.icon} className="h-4.5 w-4.5" />
            </button>
          </TooltipTrigger>
          <TooltipContent side="right">{item.title}</TooltipContent>
        </Tooltip>
      );
    }

    if (hasChildren) {
      return (
        <div key={item.key} className="space-y-0.5">
          <button
            type="button"
            onClick={() => toggleGroup(item.key)}
            style={{ paddingLeft: `${depth * 14 + 12}px` }}
            className="flex w-full items-center justify-between rounded-lg py-2 pr-2.5 text-sm font-medium text-sidebar-foreground/85 transition-colors hover:bg-muted/70 hover:text-foreground cursor-pointer"
          >
            <span className="flex items-center gap-2.5 truncate">
              <MenuIcon name={item.icon} className="h-4 w-4 text-muted-foreground" />
              <span className="truncate">{item.title}</span>
            </span>
            {isExpanded ? (
              <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
            ) : (
              <ChevronRight className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
            )}
          </button>
          {isExpanded ? (
            <div className="space-y-0.5">
              {item.children!.map((child) => renderSidebarItem(child, depth + 1))}
            </div>
          ) : null}
        </div>
      );
    }

    return (
      <button
        key={item.key}
        type="button"
        onClick={() => item.path && navigate(item.path)}
        style={{ paddingLeft: `${depth * 14 + 12}px` }}
        className={cn(
          'relative flex w-full items-center gap-2.5 rounded-lg py-2 pr-3 text-sm transition-colors cursor-pointer',
          isActive
            ? 'bg-sidebar-accent font-medium text-sidebar-accent-foreground'
            : 'text-sidebar-foreground/80 hover:bg-muted/70 hover:text-foreground',
        )}
      >
        {isActive ? (
          <span className="absolute left-0 top-1.5 bottom-1.5 w-1 rounded-r-full bg-primary" />
        ) : null}
        <MenuIcon
          name={item.icon}
          className={cn(
            'h-4 w-4',
            isActive ? 'text-primary' : 'text-muted-foreground',
          )}
        />
        <span className="truncate">{item.title}</span>
      </button>
    );
  };

  return (
    <div className="flex min-h-screen bg-background text-foreground">
      {/* Sidebar */}
      <aside
        className={cn(
          'sticky top-0 flex h-screen shrink-0 flex-col border-r border-sidebar-border bg-sidebar transition-[width] duration-200',
          collapsed ? 'w-16' : 'w-60',
        )}
      >
        <div
          role="button"
          tabIndex={0}
          onClick={() => navigate('/dashboard')}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              navigate('/dashboard');
            }
          }}
          className={cn(
            'flex h-14 shrink-0 items-center border-b border-sidebar-border px-3 cursor-pointer',
            collapsed ? 'justify-center' : 'gap-2.5 px-4',
          )}
        >
          <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-lg bg-gradient-to-br from-indigo-500 via-indigo-600 to-violet-600 text-white shadow-sm">
            <Sparkles className="h-4 w-4" />
          </div>
          {!collapsed ? (
            <div className="min-w-0">
              <div className="truncate text-sm font-bold tracking-tight text-sidebar-foreground">
                pzd-admin
              </div>
              <div className="truncate text-[10px] font-medium text-muted-foreground">
                Enterprise Console
              </div>
            </div>
          ) : null}
        </div>

        <nav
          aria-label="主导航"
          className="flex-1 space-y-1 overflow-y-auto px-2.5 py-3"
        >
          {navItems.map((item) => renderSidebarItem(item))}
        </nav>
      </aside>

      {/* Main content area */}
      <div className="flex min-w-0 flex-1 flex-col">
        {/* Frosted sticky top bar */}
        <header className="sticky top-0 z-30 flex h-14 items-center justify-between gap-3 border-b border-border bg-background/80 px-4 backdrop-blur-md">
          <div className="flex min-w-0 items-center gap-3">
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label={collapsed ? '展开侧边栏' : '收起侧边栏'}
              onClick={() => setCollapsed((v) => !v)}
            >
              {collapsed ? (
                <PanelLeftOpen className="h-4 w-4" />
              ) : (
                <PanelLeftClose className="h-4 w-4" />
              )}
            </Button>

            <nav aria-label="面包屑" className="hidden items-center gap-1.5 text-sm sm:flex">
              {breadcrumbs.map((crumb, index) => (
                <span key={`${crumb}-${index}`} className="flex items-center gap-1.5">
                  {index > 0 ? (
                    <span className="text-muted-foreground/60">/</span>
                  ) : null}
                  <span
                    className={cn(
                      index === breadcrumbs.length - 1
                        ? 'font-medium text-foreground'
                        : 'text-muted-foreground',
                    )}
                  >
                    {crumb}
                  </span>
                </span>
              ))}
            </nav>
          </div>

          <div className="flex items-center gap-2.5">
            {user?.isSuperAdmin ? (
              <SimpleSelect
                aria-label="切换租户"
                placeholder="切换租户"
                className="h-8 w-44 text-xs"
                value={activeTenantId ?? user.tenantId}
                disabled={tenantsQuery.isLoading}
                onValueChange={handleTenantSwitch}
                options={(tenantsQuery.data ?? []).map((t) => ({
                  label: `${t.name} (${t.code})`,
                  value: t.id,
                }))}
              />
            ) : null}

            <Tooltip>
              <TooltipTrigger asChild>
                <Button
                  variant="ghost"
                  size="icon-sm"
                  aria-label="我的任务"
                  className="relative"
                  onClick={() => navigate('/system/tasks')}
                >
                  <ClipboardList className="h-4 w-4" />
                  {myTaskCount > 0 ? (
                    <Badge
                      data-testid="my-task-count-badge"
                      variant="destructive"
                      className="absolute -top-1 -right-1 h-4 min-w-4 justify-center rounded-full px-1 py-0 text-[10px] leading-none"
                    >
                      {myTaskCount > 99 ? '99+' : myTaskCount}
                    </Badge>
                  ) : null}
                </Button>
              </TooltipTrigger>
              <TooltipContent>
                我的任务（待办 {myTaskCount}）
              </TooltipContent>
            </Tooltip>

            <Button
              variant="ghost"
              size="icon-sm"
              aria-label={theme === 'dark' ? '切换亮色主题' : '切换暗色主题'}
              title={theme === 'dark' ? '切换亮色主题' : '切换暗色主题'}
              onClick={toggleTheme}
            >
              {theme === 'dark' ? (
                <Sun className="h-4 w-4 text-amber-400" />
              ) : (
                <Moon className="h-4 w-4 text-slate-600" />
              )}
            </Button>

            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <button
                  type="button"
                  className="flex items-center gap-2 rounded-lg border border-border bg-card px-2.5 py-1.5 text-sm transition-colors hover:bg-muted/60 cursor-pointer"
                >
                  <span className="flex h-6 w-6 items-center justify-center rounded-full bg-primary/10 text-primary">
                    <User className="h-3.5 w-3.5" />
                  </span>
                  <span className="max-w-28 truncate font-medium">
                    {user?.name || user?.account || '用户'}
                  </span>
                  {user?.isSuperAdmin ? (
                    <Badge variant="warning" className="px-1.5 py-0 text-[10px]">
                      超管
                    </Badge>
                  ) : null}
                  <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
                </button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end" className="w-44">
                <DropdownMenuLabel className="font-normal">
                  <div className="text-xs font-medium text-foreground">
                    {user?.name || user?.account}
                  </div>
                  <div className="truncate text-[11px] text-muted-foreground">
                    @{user?.account}
                  </div>
                </DropdownMenuLabel>
                <DropdownMenuSeparator />
                <DropdownMenuItem onClick={() => setPwdModalOpen(true)}>
                  <KeyRound className="h-4 w-4" />
                  修改密码
                </DropdownMenuItem>
                <DropdownMenuSeparator />
                <DropdownMenuItem
                  onClick={handleLogout}
                  className="text-destructive focus:text-destructive"
                >
                  <LogOut className="h-4 w-4" />
                  退出登录
                </DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
          </div>
        </header>

        {/* Multi-tab bar synced with active route */}
        <div
          role="tablist"
          aria-label="页面标签栏"
          className="flex items-center gap-1.5 overflow-x-auto border-b border-border bg-card/60 px-4 py-1.5"
        >
          {openTabs.map((tab) => {
            const active = tab.key === location.pathname;
            return (
              <div
                key={tab.key}
                role="tab"
                aria-selected={active}
                onMouseDown={(e) => {
                  if (e.button === 1 && tab.closable) {
                    e.preventDefault();
                    handleCloseTab(tab.key);
                  }
                }}
                className={cn(
                  'group inline-flex shrink-0 items-center gap-1.5 rounded-md border px-2.5 py-1 text-xs font-medium transition-all',
                  active
                    ? 'border-primary/30 bg-primary/10 text-primary shadow-2xs'
                    : 'border-transparent bg-transparent text-muted-foreground hover:bg-muted hover:text-foreground',
                )}
              >
                <button
                  type="button"
                  onClick={() => navigate(tab.key)}
                  className="cursor-pointer whitespace-nowrap"
                >
                  {tab.label}
                </button>
                {tab.closable ? (
                  <button
                    type="button"
                    aria-label={`关闭 ${tab.label}`}
                    onClick={(e) => {
                      e.stopPropagation();
                      handleCloseTab(tab.key);
                    }}
                    className="rounded p-0.5 opacity-60 transition-opacity hover:bg-background/80 hover:opacity-100 cursor-pointer"
                  >
                    <X className="h-3 w-3" />
                  </button>
                ) : null}
              </div>
            );
          })}
        </div>

        {/* Page canvas */}
        <main className="flex-1 p-4 sm:p-6">
          <Outlet />
        </main>
      </div>

      {/* Change Password Dialog */}
      <Dialog
        open={pwdModalOpen}
        onOpenChange={(open) => {
          setPwdModalOpen(open);
          if (!open) {
            resetPasswordForm();
          }
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>修改密码</DialogTitle>
            <DialogDescription>
              修改密码后当前登录会话将失效，需要使用新密码重新登录。
            </DialogDescription>
          </DialogHeader>
          <form onSubmit={handlePasswordSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="old-password">原密码</Label>
              <Input
                id="old-password"
                type="password"
                value={oldPassword}
                onChange={(e) => setOldPassword(e.target.value)}
                placeholder="请输入原密码"
                autoComplete="current-password"
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="new-password">新密码</Label>
              <Input
                id="new-password"
                type="password"
                value={newPassword}
                onChange={(e) => setNewPassword(e.target.value)}
                placeholder="请输入新密码（至少 6 位）"
                autoComplete="new-password"
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="confirm-password">确认新密码</Label>
              <Input
                id="confirm-password"
                type="password"
                value={confirmPassword}
                onChange={(e) => setConfirmPassword(e.target.value)}
                placeholder="请再次输入新密码"
                autoComplete="new-password"
              />
            </div>

            {pwdError ? (
              <p className="text-xs font-medium text-destructive">{pwdError}</p>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setPwdModalOpen(false);
                  resetPasswordForm();
                }}
              >
                取消
              </Button>
              <Button type="submit" disabled={pwdSubmitting}>
                {pwdSubmitting ? '提交中...' : '确认修改'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </div>
  );
}
