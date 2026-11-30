import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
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
  });

  it('renders org tree rows and supports creating a child org via 新增下级', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: ['system:org:view', 'system:org:add', 'system:org:edit', 'system:org:delete'],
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

    const addChildButtons = screen.getAllByRole('button', { name: /新增下级/ });
    await user.click(addChildButtons[0]);

    expect(
      await screen.findByText('新建机构', { selector: '.ant-modal-title' }),
    ).toBeInTheDocument();
    await user.type(screen.getByPlaceholderText('请输入机构名称'), '市场部');
    await user.type(screen.getByPlaceholderText('请输入机构编码'), 'MKT');
    await user.click(screen.getByRole('button', { name: /确\s*定/ }));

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
  });
});
