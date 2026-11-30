import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { MenuClient, MenuType } from '@/shared/api/types';
import MenusPage from './index';

const mocks = vi.hoisted(() => ({
  menuTree: vi.fn(),
  menuCreate: vi.fn(),
  menuUpdate: vi.fn(),
  menuRemove: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  menuApi: {
    tree: mocks.menuTree,
    create: mocks.menuCreate,
    update: mocks.menuUpdate,
    remove: mocks.menuRemove,
  },
}));

function renderMenusPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MenusPage />
      <Toaster />
    </QueryClientProvider>,
  );
}

describe('MenusPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'system:menu:select',
        'system:menu:create',
        'system:menu:update',
        'system:menu:delete',
      ],
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: false,
      },
    });

    mocks.menuTree.mockResolvedValue([
      {
        id: 'm1',
        type: MenuType.Directory,
        title: '系统管理',
        path: '/system',
        sort: 1,
        visible: true,
        client: MenuClient.Web,
        children: [
          {
            id: 'm2',
            parentId: 'm1',
            type: MenuType.Menu,
            title: '菜单管理',
            path: '/system/menus',
            component: 'system/menus',
            sort: 2,
            visible: true,
            client: MenuClient.Web,
          },
        ],
      },
    ]);

    mocks.menuCreate.mockResolvedValue({
      id: 'm3',
      parentId: 'm2',
      type: MenuType.Button,
      title: '新增菜单按钮',
      permissionCode: 'system:menu:create',
      sort: 1,
      visible: false,
      client: MenuClient.Web,
    });
    mocks.menuRemove.mockResolvedValue(undefined);
  });

  it('enforces permissionCode required when type is Button (3) and allows submit when provided', async () => {
    const user = userEvent.setup();
    renderMenusPage();

    expect(await screen.findByText('/system/menus')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /新增菜单/ }));
    const modal = await screen.findByRole('dialog');

    // Select type = Button (3)
    await user.click(within(modal).getByRole('radio', { name: '按钮' }));
    await user.type(within(modal).getByLabelText('菜单标题'), '新增按钮');

    // Try submitting without permissionCode
    await user.click(within(modal).getByRole('button', { name: /保\s*存/ }));

    expect(
      await within(modal).findByText('按钮类型必须填写权限码'),
    ).toBeInTheDocument();
    expect(mocks.menuCreate).not.toHaveBeenCalled();

    // Fill permissionCode and submit again
    await user.type(within(modal).getByLabelText('权限码'), 'system:menu:create');
    await user.click(within(modal).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.menuCreate).toHaveBeenCalledTimes(1);
    });

    expect(mocks.menuCreate.mock.calls[0][0]).toMatchObject({
      type: MenuType.Button,
      title: '新增按钮',
      permissionCode: 'system:menu:create',
    });
  });

  it('filters menu tree by client tab/segmented', async () => {
    const user = userEvent.setup();
    renderMenusPage();

    expect(await screen.findByText('系统管理')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'Mobile' }));

    await waitFor(() => {
      expect(mocks.menuTree).toHaveBeenCalledWith({ client: 'mobile' });
    });
  });

  it('supports 新增下级 and ConfirmDialog deletion', async () => {
    const user = userEvent.setup();
    renderMenusPage();

    expect(await screen.findByText('/system/menus')).toBeInTheDocument();

    const addChildButtons = screen.getAllByRole('button', { name: /新增下级/ });
    await user.click(addChildButtons[1]!);

    const modal = await screen.findByRole('dialog');
    expect(within(modal).getByLabelText('菜单标题')).toHaveValue('');
    await user.click(within(modal).getByRole('button', { name: '取消' }));

    const deleteButtons = screen.getAllByRole('button', { name: /删\s*除/ });
    await user.click(deleteButtons[1]!);

    const confirmDialog = await screen.findByRole('alertdialog');
    expect(
      within(confirmDialog).getByText('确认删除“菜单管理”吗？'),
    ).toBeInTheDocument();
    await user.click(within(confirmDialog).getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.menuRemove).toHaveBeenCalledWith('m2');
    });
  });
});
