import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import TenantsPage from './index';

const mocks = vi.hoisted(() => ({
  tenantPage: vi.fn(),
  tenantCreate: vi.fn(),
  tenantUpdate: vi.fn(),
  tenantRemove: vi.fn(),
  tenantGetMenuIds: vi.fn(),
  tenantSetMenus: vi.fn(),
  menuTree: vi.fn(),
  dictItemsByCode: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  tenantApi: {
    page: mocks.tenantPage,
    create: mocks.tenantCreate,
    update: mocks.tenantUpdate,
    remove: mocks.tenantRemove,
    getMenuIds: mocks.tenantGetMenuIds,
    setMenus: mocks.tenantSetMenus,
  },
  menuApi: {
    tree: mocks.menuTree,
  },
  dictApi: {
    itemsByCode: mocks.dictItemsByCode,
  },
}));

function renderWithProviders(ui: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>{ui}</QueryClientProvider>,
  );
}

describe('TenantsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    mocks.dictItemsByCode.mockResolvedValue([
      {
        id: 'd1',
        dictTypeId: 'dt1',
        dictCode: 'sys_common_status',
        label: '正常',
        value: '1',
        color: 'success',
        sort: 1,
        status: 1,
      },
    ]);

    mocks.tenantPage.mockResolvedValue({
      items: [
        {
          id: 't1',
          name: '默认租户',
          code: 'default',
          status: 1,
          expireAt: null,
          createdAt: '2026-11-30T00:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.menuTree.mockResolvedValue([
      {
        id: 'm-sys',
        parentId: null,
        type: 1,
        title: '系统管理',
        sort: 1,
        visible: true,
        client: 'web',
        children: [
          {
            id: 'm-user',
            parentId: 'm-sys',
            type: 2,
            title: '用户管理',
            sort: 1,
            visible: true,
            client: 'web',
          },
          {
            id: 'm-role',
            parentId: 'm-sys',
            type: 2,
            title: '角色管理',
            sort: 2,
            visible: true,
            client: 'web',
          },
        ],
      },
    ]);

    mocks.tenantCreate.mockResolvedValue({
      id: 't2',
      name: '测试租户',
      code: 'acme',
      status: 1,
    });
    mocks.tenantRemove.mockResolvedValue(undefined);
    mocks.tenantGetMenuIds.mockResolvedValue(['m-sys', 'm-user']);
    mocks.tenantSetMenus.mockResolvedValue(undefined);
  });

  it('hides create/edit/menu/delete buttons when permission codes are absent', async () => {
    useAuthStore.setState({
      permissions: ['system:tenant:select'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<TenantsPage />);

    expect(await screen.findByText('默认租户')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新建租户/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /可用菜单授权/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
  });

  it('supports keyword search, creating tenant, menu authorization sheet, and delete confirmation', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: [
        'system:tenant:select',
        'system:tenant:create',
        'system:tenant:update',
        'system:tenant:delete',
        'system:tenant:other',
      ],
      user: {
        id: 'u0',
        tenantId: 't1',
        account: 'superadmin',
        name: 'SuperAdmin',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<TenantsPage />);

    expect(await screen.findByText('默认租户')).toBeInTheDocument();

    // Filter by keyword
    await user.type(screen.getByPlaceholderText('租户名称 / 编码'), 'default');
    await user.click(screen.getByRole('button', { name: '查询' }));

    await waitFor(() => {
      expect(mocks.tenantPage).toHaveBeenCalledWith(
        expect.objectContaining({
          page: 1,
          pageSize: 10,
          keyword: 'default',
        }),
      );
    });

    // Create tenant via Dialog
    await user.click(screen.getByRole('button', { name: /新建租户/ }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();

    await user.type(screen.getByPlaceholderText('请输入租户名称'), '测试租户');
    await user.type(screen.getByPlaceholderText('请输入租户编码'), 'acme');
    await user.click(screen.getByRole('switch', { name: 'MES 生产制造模块' }));
    await user.type(screen.getByPlaceholderText('请输入管理员登录账号'), 'acme_admin');
    await user.type(screen.getByPlaceholderText('请输入管理员初始密码'), 'Pass1234');
    await user.type(screen.getByPlaceholderText('请输入管理员姓名'), '张管理');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.tenantCreate).toHaveBeenCalledWith(
        expect.objectContaining({
          name: '测试租户',
          code: 'acme',
          status: 1,
          enableMes: true,
          expireAt: null,
          adminAccount: 'acme_admin',
          adminPassword: 'Pass1234',
          adminName: '张管理',
        }),
      );
    });

    // Open menu authorization Sheet
    const authBtn = await screen.findByRole('button', { name: /可用菜单授权/ });
    await user.click(authBtn);

    await waitFor(() => {
      expect(mocks.menuTree).toHaveBeenCalledTimes(1);
      expect(mocks.tenantGetMenuIds).toHaveBeenCalledWith('t1');
    });

    expect(await screen.findByText('系统管理')).toBeInTheDocument();
    expect(screen.getByText('用户管理')).toBeInTheDocument();
    expect(screen.getByText('角色管理')).toBeInTheDocument();

    const roleCheckbox = screen.getByRole('checkbox', { name: '角色管理' });
    await user.click(roleCheckbox);

    await user.click(screen.getByRole('button', { name: /保存授权/ }));

    await waitFor(() => {
      expect(mocks.tenantSetMenus).toHaveBeenCalledTimes(1);
    });

    const [calledTenantId, calledMenuIds] = mocks.tenantSetMenus.mock.calls[0];
    expect(calledTenantId).toBe('t1');
    expect(calledMenuIds).toEqual(
      expect.arrayContaining(['m-sys', 'm-user', 'm-role']),
    );

    // Delete via ConfirmDialog
    await user.click(screen.getByRole('button', { name: /删\s*除/ }));
    expect(await screen.findByText('确认删除该租户？')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.tenantRemove).toHaveBeenCalledWith('t1');
    });
  });
});
