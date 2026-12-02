import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import UsersPage from './index';

const mocks = vi.hoisted(() => ({
  orgTree: vi.fn(),
  userPage: vi.fn(),
  userGet: vi.fn(),
  userCreate: vi.fn(),
  userUpdate: vi.fn(),
  userRemove: vi.fn(),
  userResetPassword: vi.fn(),
  roleList: vi.fn(),
  postList: vi.fn(),
  httpPost: vi.fn(),
  dictItemsByCode: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  orgApi: {
    tree: mocks.orgTree,
  },
  userApi: {
    page: mocks.userPage,
    get: mocks.userGet,
    create: mocks.userCreate,
    update: mocks.userUpdate,
    remove: mocks.userRemove,
    resetPassword: mocks.userResetPassword,
  },
  roleApi: {
    list: mocks.roleList,
  },
  postApi: {
    list: mocks.postList,
  },
  dictApi: {
    itemsByCode: mocks.dictItemsByCode,
  },
  http: {
    post: mocks.httpPost,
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

describe('UsersPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    mocks.dictItemsByCode.mockResolvedValue([]);
    mocks.orgTree.mockResolvedValue([
      {
        id: 'org-1',
        parentId: null,
        name: '总公司',
        code: 'HQ',
        type: 1,
        sort: 1,
        status: 1,
        children: [
          {
            id: 'org-2',
            parentId: 'org-1',
            name: '研发部',
            code: 'RD',
            type: 2,
            sort: 1,
            status: 1,
          },
        ],
      },
    ]);
    mocks.userPage.mockResolvedValue({
      items: [
        {
          id: 'u-10',
          tenantId: 't-1',
          orgId: 'org-2',
          orgName: '研发部',
          account: 'zhangsan',
          name: '张三',
          phone: '13800138000',
          email: 'zhangsan@example.com',
          status: 1,
          isTenantAdmin: false,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    mocks.userGet.mockResolvedValue({
      id: 'u-10',
      tenantId: 't-1',
      orgId: 'org-2',
      orgName: '研发部',
      account: 'zhangsan',
      name: '张三',
      status: 1,
      isTenantAdmin: false,
      roleIds: ['r-1'],
      postIds: ['p-1'],
    });
    mocks.roleList.mockResolvedValue([
      {
        id: 'r-1',
        name: '普通用户',
        code: 'user',
        dataScope: 4,
        sort: 1,
        status: 1,
      },
    ]);
    mocks.postList.mockResolvedValue([
      { id: 'p-1', name: '工程师', code: 'eng', sort: 1, status: 1 },
    ]);
    mocks.userCreate.mockResolvedValue({
      id: 'u-11',
      tenantId: 't-1',
      account: 'lisi',
      name: '李四',
      status: 1,
      isTenantAdmin: false,
    });
    mocks.userRemove.mockResolvedValue(undefined);
    mocks.userResetPassword.mockResolvedValue(undefined);
    mocks.httpPost.mockImplementation(async (url: string) => {
      if (url === '/lc/options') {
        return {
          items: [{ value: 'wh-1', label: '主仓库' }],
          total: 1,
        };
      }
      return undefined;
    });
  });

  it('hides user action buttons when permission codes are missing', async () => {
    useAuthStore.setState({
      permissions: ['system:user:select'],
      user: {
        id: 'u-1',
        tenantId: 't-1',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<UsersPage />);

    expect(await screen.findByText('张三')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新建用户/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /重置密码/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /强\s*退/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
  });

  it('filters table by clicking org tree and supports create, reset-password, force-logout, and delete', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: [
        'system:user:select',
        'system:user:create',
        'system:user:update',
        'system:user:other',
        'system:user:delete',
      ],
      user: {
        id: 'u-admin',
        tenantId: 't-1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<UsersPage />);

    // Initial query without orgId
    await waitFor(() => {
      expect(mocks.userPage).toHaveBeenCalledWith(
        expect.objectContaining({ page: 1, pageSize: 10, orgId: undefined }),
      );
    });

    // Click org node "研发部" in left tree
    const orgTree = await screen.findByRole('tree');
    await user.click(within(orgTree).getByRole('button', { name: '研发部' }));

    await waitFor(() => {
      expect(mocks.userPage).toHaveBeenCalledWith(
        expect.objectContaining({ page: 1, pageSize: 10, orgId: 'org-2' }),
      );
    });

    // Open create user sheet and submit
    await user.click(screen.getByRole('button', { name: /新建用户/ }));
    const sheet = await screen.findByRole('dialog');
    expect(within(sheet).getByText('新建用户')).toBeInTheDocument();

    await user.type(screen.getByPlaceholderText('请输入登录账号'), 'lisi');
    await user.type(screen.getByPlaceholderText('请输入初始密码（至少 6 位）'), 'Secret123');
    await user.type(screen.getByPlaceholderText('请输入用户姓名'), '李四');

    // Select a role and warehouse from multi-select popovers
    await user.click(within(sheet).getByLabelText('角色'));
    await user.click(await screen.findByText('普通用户'));
    await user.keyboard('{Escape}');

    await user.click(within(sheet).getByLabelText('负责仓库'));
    await user.click(await screen.findByText('主仓库'));
    await user.keyboard('{Escape}');

    await user.click(within(sheet).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.userCreate).toHaveBeenCalledWith(
        expect.objectContaining({
          orgId: 'org-2',
          account: 'lisi',
          password: 'Secret123',
          name: '李四',
          status: 1,
          roleIds: ['r-1'],
          warehouseIds: ['wh-1'],
        }),
      );
    });

    // Open reset-password dialog and submit
    await user.click(screen.getByRole('button', { name: /重置密码/ }));
    expect(await screen.findByText('重置密码 - 张三')).toBeInTheDocument();

    await user.type(screen.getByPlaceholderText('请输入新密码（至少 6 位）'), 'NewPass123');
    await user.type(screen.getByPlaceholderText('请再次输入新密码'), 'NewPass123');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.userResetPassword).toHaveBeenCalledWith('u-10', 'NewPass123');
    });

    // Open force-logout dialog, select web client, and submit
    await user.click(screen.getByRole('button', { name: /强\s*退/ }));
    expect(await screen.findByText('强制下线 - 张三')).toBeInTheDocument();

    await user.click(screen.getByLabelText('仅 Web 端 (web)'));
    await user.click(screen.getByRole('button', { name: /确认强退/ }));

    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/users/u-10/force-logout', {
        client: 'web',
      });
    });

    // Delete via ConfirmDialog
    await user.click(screen.getByRole('button', { name: /删\s*除/ }));
    expect(await screen.findByText('确认删除该用户？')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.userRemove).toHaveBeenCalledWith('u-10');
    });
  });
});
