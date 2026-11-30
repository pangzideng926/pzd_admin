import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import OrgsPage from './index';

const mocks = vi.hoisted(() => ({
  orgTree: vi.fn(),
  orgCreate: vi.fn(),
  orgUpdate: vi.fn(),
  orgRemove: vi.fn(),
  dictItemsByCode: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  orgApi: {
    tree: mocks.orgTree,
    create: mocks.orgCreate,
    update: mocks.orgUpdate,
    remove: mocks.orgRemove,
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

describe('OrgsPage', () => {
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
            sort: 2,
            status: 1,
          },
        ],
      },
    ]);
    mocks.orgCreate.mockResolvedValue({
      id: 'org-3',
      parentId: 'org-1',
      name: '市场部',
      code: 'MKT',
      type: 2,
      sort: 0,
      status: 1,
    });
    mocks.orgRemove.mockResolvedValue(undefined);
  });

  it('hides action buttons without permissions', async () => {
    useAuthStore.setState({
      permissions: ['system:org:select'],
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

    renderWithProviders(<OrgsPage />);

    expect(await screen.findByText('总公司')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新建机构/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新增下级/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
  });

  it('renders org tree rows, supports collapse/expand, creating child org, disabling self/descendants on edit, and delete confirmation', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: [
        'system:org:select',
        'system:org:create',
        'system:org:update',
        'system:org:delete',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<OrgsPage />);

    expect(await screen.findByText('总公司')).toBeInTheDocument();
    expect(screen.getByText('研发部')).toBeInTheDocument();

    // Collapse & expand tree row
    await user.click(screen.getByRole('button', { name: '折叠子行' }));
    expect(screen.queryByText('研发部')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '展开子行' }));
    expect(screen.getByText('研发部')).toBeInTheDocument();

    // Create child org via 新增下级
    const addChildButtons = screen.getAllByRole('button', { name: /新增下级/ });
    await user.click(addChildButtons[0]);

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('新建机构')).toBeInTheDocument();
    await user.type(screen.getByPlaceholderText('请输入机构名称'), '市场部');
    await user.type(screen.getByPlaceholderText('请输入机构编码'), 'MKT');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.orgCreate).toHaveBeenCalledWith(
        expect.objectContaining({
          parentId: 'org-1',
          name: '市场部',
          code: 'MKT',
          type: 2,
          status: 1,
        }),
      );
    });

    // Edit 总公司 and verify self/descendant disabled in TreeSelect
    const editButtons = screen.getAllByRole('button', { name: /编\s*辑/ });
    await user.click(editButtons[0]);
    const editDialog = await screen.findByRole('dialog');
    expect(within(editDialog).getByText('编辑机构')).toBeInTheDocument();

    await user.click(within(editDialog).getByText('不选则为顶级机构'));
    const tree = await screen.findByRole('tree');
    expect(within(tree).getByRole('button', { name: '总公司' })).toBeDisabled();
    expect(within(tree).getByRole('button', { name: '研发部' })).toBeDisabled();

    await user.click(within(editDialog).getByRole('button', { name: '取消' }));

    // Delete via ConfirmDialog
    const deleteButtons = screen.getAllByRole('button', { name: /删\s*除/ });
    await user.click(deleteButtons[1]);
    expect(await screen.findByText('确认删除该机构？')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.orgRemove).toHaveBeenCalledWith('org-2');
    });
  });
});
