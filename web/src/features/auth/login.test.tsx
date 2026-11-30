import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import LoginPage from './LoginPage';

const loginMock = vi.fn();
const meMock = vi.fn();

vi.mock('@/app/http', () => ({
  authApi: {
    login: (...args: unknown[]) => loginMock(...args),
    me: (...args: unknown[]) => meMock(...args),
  },
}));

describe('LoginPage', () => {
  beforeEach(() => {
    loginMock.mockReset();
    meMock.mockReset();
    useAuthStore.getState().clearAuth();
  });

  it('fills demo credentials, toggles password visibility, and submits login', async () => {
    loginMock.mockResolvedValue({ accessToken: 'tok-1', refreshToken: 'ref-1' });
    meMock.mockResolvedValue({
      user: {
        id: '1',
        tenantId: 'default',
        account: 'superadmin',
        name: '超级管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: false,
      },
      menus: [],
      permissions: ['*'],
    });

    render(
      <MemoryRouter>
        <LoginPage />
      </MemoryRouter>,
    );

    const tenantInput = screen.getByLabelText('租户编码') as HTMLInputElement;
    const accountInput = screen.getByLabelText('账号') as HTMLInputElement;
    const passwordInput = screen.getByLabelText('密码') as HTMLInputElement;

    expect(tenantInput.value).toBe('default');
    expect(passwordInput.type).toBe('password');

    fireEvent.click(screen.getByRole('button', { name: 'demo_admin' }));
    expect(tenantInput.value).toBe('demo');
    expect(accountInput.value).toBe('demo_admin');

    fireEvent.click(screen.getByRole('button', { name: 'superadmin' }));
    expect(tenantInput.value).toBe('default');
    expect(accountInput.value).toBe('superadmin');

    fireEvent.click(screen.getByRole('button', { name: '显示密码' }));
    expect(passwordInput.type).toBe('text');

    fireEvent.change(passwordInput, { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: '登录' }));

    await waitFor(() => {
      expect(loginMock).toHaveBeenCalledWith({
        tenantCode: 'default',
        account: 'superadmin',
        password: '123456',
        client: 'web',
      });
    });

    expect(useAuthStore.getState().accessToken).toBe('tok-1');
    expect(useAuthStore.getState().user?.account).toBe('superadmin');
  });
});
