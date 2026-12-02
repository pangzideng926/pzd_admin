import { act, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Outlet, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AppRoutes, PermissionGuard } from './router';
import { useAuthStore } from './stores/authStore';

vi.mock('@/app/layouts/AdminLayout', () => ({
  default: () => <Outlet />,
}));

vi.mock('@/features/lowcode/transitions', () => ({
  default: () => <div>单据流转设计器Stub</div>,
}));

vi.mock('@/features/lowcode/runtime', () => ({
  default: () => <div>低代码运行时Stub</div>,
}));

vi.mock('@/features/system/users', () => ({
  default: () => <div>用户管理Stub</div>,
}));

describe('PermissionGuard', () => {
  beforeEach(() => {
    useAuthStore.getState().clearAuth();
  });

  it(' waits for auth/me bootstrap before deciding protected route access', async () => {
    useAuthStore.setState({
      accessToken: 'token',
      meLoaded: false,
      permissions: [],
    });

    render(
      <MemoryRouter initialEntries={['/lc/pages']}>
        <Routes>
          <Route
            path="/lc/pages"
            element={
              <PermissionGuard permissionCode="lowcode:page:select">
                <div>低代码配置页</div>
              </PermissionGuard>
            }
          />
          <Route path="/403" element={<div>无权访问</div>} />
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.queryByText('无权访问')).not.toBeInTheDocument();

    act(() => useAuthStore.getState().setMe({
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: ['lowcode:page:select'],
    }));

    await waitFor(() => {
      expect(screen.getByText('低代码配置页')).toBeInTheDocument();
    });
    expect(screen.queryByText('无权访问')).not.toBeInTheDocument();
  });

  it('matches /lc/transitions before /lc/:code and returns 403 for ungranted known routes (#64)', async () => {
    useAuthStore.setState({
      accessToken: 'token',
      meLoaded: true,
      user: {
        id: 'u2',
        tenantId: 't1',
        account: 'staff',
        name: 'Staff',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      menus: [],
      permissions: ['lowcode:transition:select'],
    });

    // 1. /lc/transitions must match transitions designer rather than lc/:code runtime
    const { unmount } = render(
      <MemoryRouter initialEntries={['/lc/transitions']}>
        <AppRoutes />
      </MemoryRouter>,
    );
    expect(await screen.findByText('单据流转设计器Stub')).toBeInTheDocument();
    expect(screen.queryByText('低代码运行时Stub')).not.toBeInTheDocument();
    unmount();

    // 2. Known static route without permission renders 403 instead of 404
    const { unmount: unmount403 } = render(
      <MemoryRouter initialEntries={['/system/users']}>
        <AppRoutes />
      </MemoryRouter>,
    );
    expect(await screen.findByText('403')).toBeInTheDocument();
    expect(screen.getByText('抱歉，您没有权限访问该页面。')).toBeInTheDocument();
    unmount403();

    // 3. Unknown route still renders 404 after meLoaded=true
    render(
      <MemoryRouter initialEntries={['/unknown-route-xyz']}>
        <AppRoutes />
      </MemoryRouter>,
    );
    expect(await screen.findByText('404')).toBeInTheDocument();
  });
});
