import { act, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it } from 'vitest';
import { PermissionGuard } from './router';
import { useAuthStore } from './stores/authStore';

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
});
