import { act, render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { Auth, useAuth } from './Auth';

function HookProbe({ targetCode }: { targetCode: string }) {
  const { hasPermission } = useAuth();
  return <span>{hasPermission(targetCode) ? 'allowed' : 'denied'}</span>;
}

describe('Auth component and useAuth hook', () => {
  beforeEach(() => {
    useAuthStore.getState().clearAuth();
  });

  it('renders children when user has required permission and fallback otherwise', () => {
    useAuthStore.setState({
      permissions: ['system:user:select', 'system:user:create'],
      user: {
        id: '1',
        tenantId: '10',
        account: 'alice',
        name: 'Alice',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    render(
      <div>
        <Auth code="system:user:create">
          <button type="button">新增用户</button>
        </Auth>
        <Auth code="system:user:delete" fallback={<span>无删除权限</span>}>
          <button type="button">删除用户</button>
        </Auth>
        <Auth code="system:role:create">
          <button type="button">隐藏按钮</button>
        </Auth>
      </div>,
    );

    expect(screen.getByText('新增用户')).toBeInTheDocument();
    expect(screen.getByText('无删除权限')).toBeInTheDocument();
    expect(screen.queryByText('删除用户')).not.toBeInTheDocument();
    expect(screen.queryByText('隐藏按钮')).not.toBeInTheDocument();
  });

  it('supports multiple codes with any/all modes and super admin bypass', () => {
    useAuthStore.setState({
      permissions: ['system:user:select'],
      user: null,
    });

    const { rerender } = render(
      <div>
        <Auth codes={['system:user:select', 'system:user:update']} mode="any">
          <span>任意命中</span>
        </Auth>
        <Auth codes={['system:user:select', 'system:user:update']} mode="all">
          <span>全部命中</span>
        </Auth>
        <HookProbe targetCode="system:user:update" />
      </div>,
    );

    expect(screen.getByText('任意命中')).toBeInTheDocument();
    expect(screen.queryByText('全部命中')).not.toBeInTheDocument();
    expect(screen.getByText('denied')).toBeInTheDocument();

    act(() => {
      useAuthStore.setState({
        permissions: [],
        user: {
          id: '9',
          tenantId: '1',
          account: 'root',
          name: 'SuperAdmin',
          status: 1,
          isSuperAdmin: true,
          isTenantAdmin: false,
        },
      });
    });

    rerender(
      <div>
        <Auth codes={['system:user:select', 'system:user:update']} mode="all">
          <span>全部命中</span>
        </Auth>
        <HookProbe targetCode="system:user:update" />
      </div>,
    );

    expect(screen.getByText('全部命中')).toBeInTheDocument();
    expect(screen.getByText('allowed')).toBeInTheDocument();
  });
});
