import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { DataScopeType, MenuClient, MenuType } from '@/shared/api/types';
import RolesPage from './index';

const mocks = vi.hoisted(() => ({
  rolePage: vi.fn(),
  roleGet: vi.fn(),
  roleCreate: vi.fn(),
  roleUpdate: vi.fn(),
  roleRemove: vi.fn(),
  orgTree: vi.fn(),
  menuTree: vi.fn(),
  httpGet: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  http: {
    get: mocks.httpGet,
  },
  roleApi: {
    page: mocks.rolePage,
    get: mocks.roleGet,
    create: mocks.roleCreate,
    update: mocks.roleUpdate,
    remove: mocks.roleRemove,
  },
  orgApi: {
    tree: mocks.orgTree,
  },
  menuApi: {
    tree: mocks.menuTree,
  },
}));

function renderRolesPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <RolesPage />
      <Toaster />
    </QueryClientProvider>,
  );
}

describe('RolesPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'system:role:list',
        'system:role:add',
        'system:role:edit',
        'system:role:delete',
      ],
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    mocks.rolePage.mockResolvedValue({
      items: [
        {
          id: 'r1',
          name: '普通员工',
          code: 'staff',
          dataScope: DataScopeType.Self,
          sort: 1,
          status: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });

    mocks.httpGet.mockResolvedValue([
      {
        id: 'm-dir',
        type: MenuType.Directory,
        title: '系统管理',
        sort: 1,
        visible: true,
        client: MenuClient.Web,
        children: [
          {
            id: 'm-role',
            parentId: 'm-dir',
            type: MenuType.Menu,
            title: '角色管理',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: 'm-role-add',
                parentId: 'm-role',
                type: MenuType.Button,
                title: '新增角色权限',
                permissionCode: 'system:role:add',
                sort: 1,
                visible: false,
                client: MenuClient.Web,
              },
            ],
          },
        ],
      },
    ]);

    mocks.orgTree.mockResolvedValue([
      {
        id: 'org-1',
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

    mocks.roleCreate.mockResolvedValue({
      id: 'r2',
      name: '部门主管',
      code: 'dept_mgr',
      dataScope: DataScopeType.Custom,
      sort: 2,
      status: 1,
    });
    mocks.roleRemove.mockResolvedValue(undefined);
  });

  it('shows custom org tree only when dataScope is Custom (5) and submits menuIds + orgIds', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /新增角色/ }));

    const drawer = await screen.findByRole('dialog');
    expect(within(drawer).queryByText('自定义机构权限')).not.toBeInTheDocument();

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/menus/tree', {
        params: { tenantAvailable: true },
      });
    });

    expect(await within(drawer).findByText('新增角色权限')).toBeInTheDocument();

    await user.type(within(drawer).getByLabelText('角色名称'), '部门主管');
    await user.type(within(drawer).getByLabelText('角色编码'), 'dept_mgr');

    // Switch dataScope to Custom (5)
    const dataScopeSelect = within(drawer).getByLabelText('数据范围');
    await user.click(dataScopeSelect);
    const customOption = await screen.findByRole('option', { name: '自定义' });
    await user.click(customOption);

    expect(await within(drawer).findByText('自定义机构权限')).toBeInTheDocument();
    expect(await within(drawer).findByText('研发部')).toBeInTheDocument();

    // Check org node "研发部"
    await user.click(within(drawer).getByRole('checkbox', { name: '研发部' }));

    // Check menu button node "新增角色权限" (half-checked ancestors should also be included)
    await user.click(within(drawer).getByRole('checkbox', { name: '新增角色权限' }));

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.roleCreate).toHaveBeenCalledTimes(1);
    });

    const submitted = mocks.roleCreate.mock.calls[0][0];
    expect(submitted.name).toBe('部门主管');
    expect(submitted.code).toBe('dept_mgr');
    expect(submitted.dataScope).toBe(DataScopeType.Custom);
    expect(submitted.orgIds).toEqual(['org-2']);
    expect(submitted.menuIds).toEqual(
      expect.arrayContaining(['m-role-add', 'm-role', 'm-dir']),
    );
  });

  it('confirms deletion via ConfirmDialog before calling roleApi.remove', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /删\s*除/ }));

    const confirmDialog = await screen.findByRole('alertdialog');
    expect(
      within(confirmDialog).getByText('确认删除角色“普通员工”吗？'),
    ).toBeInTheDocument();
    expect(mocks.roleRemove).not.toHaveBeenCalled();

    await user.click(within(confirmDialog).getByRole('button', { name: '确认删除' }));
    await waitFor(() => {
      expect(mocks.roleRemove).toHaveBeenCalledWith('r1');
    });
  });

  it('hides action buttons when permissions are missing', async () => {
    useAuthStore.setState({
      permissions: ['system:role:list'],
      user: {
        id: '2',
        tenantId: '10',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新增角色/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
  });
});
