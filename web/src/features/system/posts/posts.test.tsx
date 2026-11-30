import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import PostsPage from './index';

const mocks = vi.hoisted(() => ({
  postPage: vi.fn(),
  postCreate: vi.fn(),
  postUpdate: vi.fn(),
  postRemove: vi.fn(),
  dictItemsByCode: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  postApi: {
    page: mocks.postPage,
    create: mocks.postCreate,
    update: mocks.postUpdate,
    remove: mocks.postRemove,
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

describe('PostsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    mocks.dictItemsByCode.mockResolvedValue([]);
    mocks.postPage.mockResolvedValue({
      items: [
        {
          id: 'p-1',
          name: '后端工程师',
          code: 'backend',
          sort: 1,
          status: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });
    mocks.postCreate.mockResolvedValue({
      id: 'p-2',
      name: '产品经理',
      code: 'pm',
      sort: 0,
      status: 1,
    });
    mocks.postUpdate.mockResolvedValue({
      id: 'p-1',
      name: '高级后端工程师',
      code: 'backend',
      sort: 1,
      status: 1,
    });
    mocks.postRemove.mockResolvedValue(undefined);
  });

  it('creates a post and hides buttons without permissions', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: ['system:post:select', 'system:post:create'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<PostsPage />);

    expect(await screen.findByText('后端工程师')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /新建岗位/ }));
    await user.type(screen.getByPlaceholderText('请输入岗位名称'), '产品经理');
    await user.type(screen.getByPlaceholderText('请输入岗位编码'), 'pm');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.postCreate).toHaveBeenCalledWith(
        expect.objectContaining({
          name: '产品经理',
          code: 'pm',
          sort: 0,
          status: 1,
        }),
      );
    });
  });

  it('supports keyword search, edit, and delete confirmation', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: [
        'system:post:select',
        'system:post:update',
        'system:post:delete',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<PostsPage />);
    expect(await screen.findByText('后端工程师')).toBeInTheDocument();

    // Search
    await user.type(screen.getByPlaceholderText('岗位名称 / 编码'), 'backend');
    await user.click(screen.getByRole('button', { name: '查询' }));

    await waitFor(() => {
      expect(mocks.postPage).toHaveBeenCalledWith(
        expect.objectContaining({ page: 1, pageSize: 10, keyword: 'backend' }),
      );
    });

    // Edit
    await user.click(screen.getByRole('button', { name: /编\s*辑/ }));
    const nameInput = await screen.findByPlaceholderText('请输入岗位名称');
    await user.clear(nameInput);
    await user.type(nameInput, '高级后端工程师');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.postUpdate).toHaveBeenCalledWith(
        'p-1',
        expect.objectContaining({
          name: '高级后端工程师',
          code: 'backend',
          sort: 1,
          status: 1,
        }),
      );
    });

    // Delete
    await user.click(screen.getByRole('button', { name: /删\s*除/ }));
    expect(await screen.findByText('确认删除该岗位？')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.postRemove).toHaveBeenCalledWith('p-1');
    });
  });
});
