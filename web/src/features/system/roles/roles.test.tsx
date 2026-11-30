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
  actionList: vi.fn(),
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
  actionApi: {
    list: mocks.actionList,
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
        'system:role:select',
        'system:role:create',
        'system:role:update',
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

    mocks.actionList.mockResolvedValue([
      { code: 'select', name: '查询', sort: 1 },
      { code: 'create', name: '新增', sort: 2 },
      { code: 'update', name: '修改', sort: 3 },
      { code: 'delete', name: '删除', sort: 4 },
      { code: 'import', name: '导入', sort: 5 },
      { code: 'export', name: '导出', sort: 6 },
      { code: 'audit', name: '审核', sort: 7 },
      { code: 'unaudit', name: '反审核', sort: 8 },
      { code: 'other', name: '更多功能', sort: 9 },
    ]);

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

    mocks.roleGet.mockResolvedValue({
      id: 'r1',
      name: '普通员工',
      code: 'staff',
      dataScope: DataScopeType.Self,
      sort: 1,
      status: 1,
      menuIds: ['m-dir', 'm-role', 'm-role-update', 'm-lc-dir', 'm-so', 'm-so-close'],
      orgIds: [],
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
            permissionCode: 'system:role:select',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: 'm-role-create',
                parentId: 'm-role',
                type: MenuType.Button,
                title: '新增角色',
                permissionCode: 'system:role:create',
                sort: 1,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-role-update',
                parentId: 'm-role',
                type: MenuType.Button,
                title: '修改角色',
                permissionCode: 'system:role:update',
                sort: 2,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-role-delete',
                parentId: 'm-role',
                type: MenuType.Button,
                title: '删除角色',
                permissionCode: 'system:role:delete',
                sort: 3,
                visible: false,
                client: MenuClient.Web,
              },
            ],
          },
          {
            id: 'm-user',
            parentId: 'm-dir',
            type: MenuType.Menu,
            title: '用户管理',
            permissionCode: 'system:user:select',
            sort: 2,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: 'm-user-create',
                parentId: 'm-user',
                type: MenuType.Button,
                title: '新增用户',
                permissionCode: 'system:user:create',
                sort: 1,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-user-other',
                parentId: 'm-user',
                type: MenuType.Button,
                title: '重置密码',
                permissionCode: 'system:user:other',
                sort: 2,
                visible: false,
                client: MenuClient.Web,
              },
            ],
          },
        ],
      },
      {
        id: 'm-lc-dir',
        type: MenuType.Directory,
        title: '低代码平台',
        sort: 2,
        visible: true,
        client: MenuClient.Web,
        children: [
          {
            id: 'm-so',
            parentId: 'm-lc-dir',
            type: MenuType.Menu,
            title: '销售订单',
            permissionCode: 'lc:sales_order:select',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: 'm-so-audit',
                parentId: 'm-so',
                type: MenuType.Button,
                title: '审核',
                permissionCode: 'lc:sales_order:audit',
                sort: 1,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-so-unaudit',
                parentId: 'm-so',
                type: MenuType.Button,
                title: '反审核',
                permissionCode: 'lc:sales_order:unaudit',
                sort: 2,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-so-other',
                parentId: 'm-so',
                type: MenuType.Button,
                title: '更多功能',
                permissionCode: 'lc:sales_order:other',
                sort: 3,
                visible: false,
                client: MenuClient.Web,
              },
              {
                id: 'm-so-close',
                parentId: 'm-so',
                type: MenuType.Button,
                title: '关单',
                permissionCode: 'lc:sales_order:action:close_order',
                sort: 4,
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
    mocks.roleUpdate.mockResolvedValue({
      id: 'r1',
      name: '普通员工',
      code: 'staff',
      dataScope: DataScopeType.Self,
      sort: 1,
      status: 1,
    });
    mocks.roleRemove.mockResolvedValue(undefined);
  });

  it('renders 9-action + standalone permission matrix, handles auto-select/cascade-unselect, row/column select-all, filter, and submits flattened menuIds + orgIds', async () => {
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

    // Renders 9 action headers + 独立权限 column
    const matrixTable = await within(drawer).findByRole('table', {
      name: '角色权限矩阵',
    });
    for (const label of [
      '查询',
      '新增',
      '修改',
      '删除',
      '导入',
      '导出',
      '审核',
      '反审核',
      '更多功能',
      '独立权限',
    ]) {
      expect(within(matrixTable).getByText(label)).toBeInTheDocument();
    }

    // Checking an action auto-checks its menu's select checkbox
    const roleCreateBox = within(matrixTable).getByRole('checkbox', {
      name: '角色管理-新增',
    });
    const roleSelectBox = within(matrixTable).getByRole('checkbox', {
      name: '角色管理-查询',
    });
    expect(roleSelectBox).not.toBeChecked();
    await user.click(roleCreateBox);
    expect(roleCreateBox).toBeChecked();
    expect(roleSelectBox).toBeChecked();

    // Unchecking select synchronously unchecks all actions on that row
    await user.click(roleSelectBox);
    expect(roleSelectBox).not.toBeChecked();
    expect(roleCreateBox).not.toBeChecked();

    // Row select-all toggles all actions for 角色管理
    await user.click(
      within(matrixTable).getByRole('checkbox', { name: '全选行-角色管理' }),
    );
    expect(roleSelectBox).toBeChecked();
    expect(roleCreateBox).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '角色管理-修改' }),
    ).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '角色管理-删除' }),
    ).toBeChecked();

    // Uncheck row select-all to reset 角色管理, then test column select-all for 新增
    await user.click(
      within(matrixTable).getByRole('checkbox', { name: '全选行-角色管理' }),
    );
    expect(roleSelectBox).not.toBeChecked();

    await user.click(
      within(matrixTable).getByRole('checkbox', { name: '全选列-新增' }),
    );
    expect(
      within(matrixTable).getByRole('checkbox', { name: '角色管理-新增' }),
    ).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '角色管理-查询' }),
    ).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '用户管理-新增' }),
    ).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '用户管理-查询' }),
    ).toBeChecked();

    // Keyword filtering + standalone permission checkbox
    const filterInput = within(drawer).getByLabelText('过滤菜单权限');
    await user.type(filterInput, '销售订单');
    expect(within(matrixTable).getByText('销售订单')).toBeInTheDocument();
    expect(within(matrixTable).queryByText('角色管理')).not.toBeInTheDocument();

    const closeOrderBox = within(matrixTable).getByRole('checkbox', {
      name: '销售订单-独立权限-关单',
    });
    await user.click(closeOrderBox);
    expect(closeOrderBox).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', { name: '销售订单-查询' }),
    ).toBeChecked();

    await user.clear(filterInput);

    // Fill basic role fields + Custom org scope
    await user.type(within(drawer).getByLabelText('角色名称'), '部门主管');
    await user.type(within(drawer).getByLabelText('角色编码'), 'dept_mgr');

    const dataScopeSelect = within(drawer).getByLabelText('数据范围');
    await user.click(dataScopeSelect);
    const customOption = await screen.findByRole('option', { name: '自定义' });
    await user.click(customOption);

    expect(await within(drawer).findByText('自定义机构权限')).toBeInTheDocument();
    await user.click(within(drawer).getByRole('checkbox', { name: '研发部' }));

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
      expect.arrayContaining([
        'm-dir',
        'm-role',
        'm-role-create',
        'm-user',
        'm-user-create',
        'm-lc-dir',
        'm-so',
        'm-so-close',
      ]),
    );
    expect(submitted.menuIds).not.toContain('m-role-update');
  }, 15000);

  it('hydrates matrix selection from role.menuIds when editing and submits updated menuIds', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /编\s*辑/ }));

    const drawer = await screen.findByRole('dialog');
    const matrixTable = await within(drawer).findByRole('table', {
      name: '角色权限矩阵',
    });

    await waitFor(() => {
      expect(
        within(matrixTable).getByRole('checkbox', { name: '角色管理-修改' }),
      ).toBeChecked();
    });
    expect(
      within(matrixTable).getByRole('checkbox', { name: '角色管理-查询' }),
    ).toBeChecked();
    expect(
      within(matrixTable).getByRole('checkbox', {
        name: '销售订单-独立权限-关单',
      }),
    ).toBeChecked();

    await user.click(
      within(matrixTable).getByRole('checkbox', { name: '销售订单-审核' }),
    );
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.roleUpdate).toHaveBeenCalledTimes(1);
    });
    const updated = mocks.roleUpdate.mock.calls[0][1];
    expect(updated.menuIds).toEqual(
      expect.arrayContaining([
        'm-dir',
        'm-role',
        'm-role-update',
        'm-lc-dir',
        'm-so',
        'm-so-close',
        'm-so-audit',
      ]),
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
      permissions: ['system:role:select'],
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
