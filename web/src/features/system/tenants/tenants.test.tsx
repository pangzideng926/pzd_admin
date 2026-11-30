import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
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

beforeAll(() => {
  Object.defineProperty(window, 'matchMedia', {
    writable: true,
    value: vi.fn().mockImplementation((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn(),
    })),
  });

  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class ResizeObserver {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }
});

function renderWithProviders(ui: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <ConfigProvider locale={zhCN}>
        <AntdApp>{ui}</AntdApp>
      </ConfigProvider>
    </QueryClientProvider>,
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

    mocks.tenantGetMenuIds.mockResolvedValue(['m-sys', 'm-user']);
    mocks.tenantSetMenus.mockResolvedValue(undefined);
  });

  it('hides create/edit/menu/delete buttons when permission codes are absent', async () => {
    useAuthStore.setState({
      permissions: ['system:tenant:view'],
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

  it('loads tenant menu drawer and submits updated selected menuIds', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: [
        'system:tenant:view',
        'system:tenant:add',
        'system:tenant:edit',
        'system:tenant:delete',
        'system:tenant:menu',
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

    const authBtn = await screen.findByRole('button', { name: /可用菜单授权/ });
    await user.click(authBtn);

    await waitFor(() => {
      expect(mocks.menuTree).toHaveBeenCalledTimes(1);
      expect(mocks.tenantGetMenuIds).toHaveBeenCalledWith('t1');
    });

    expect(await screen.findByText('系统管理')).toBeInTheDocument();
    expect(screen.getByText('用户管理')).toBeInTheDocument();
    expect(screen.getByText('角色管理')).toBeInTheDocument();

    // Check "角色管理" so both children and parent are checked
    const roleTitle = screen.getByText('角色管理');
    const roleNode = roleTitle.closest('.ant-tree-treenode');
    const roleCheckbox = roleNode?.querySelector('.ant-tree-checkbox');
    expect(roleCheckbox).not.toBeNull();
    await user.click(roleCheckbox!);

    const saveBtn = screen.getByRole('button', { name: /保存授权/ });
    await user.click(saveBtn);

    await waitFor(() => {
      expect(mocks.tenantSetMenus).toHaveBeenCalledTimes(1);
    });

    const [calledTenantId, calledMenuIds] = mocks.tenantSetMenus.mock.calls[0];
    expect(calledTenantId).toBe('t1');
    expect(calledMenuIds).toEqual(expect.arrayContaining(['m-sys', 'm-user', 'm-role']));
  });
});
