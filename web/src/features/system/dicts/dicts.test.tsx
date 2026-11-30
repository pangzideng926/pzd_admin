import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import DictsPage from './index';

const mocks = vi.hoisted(() => ({
  pageTypes: vi.fn(),
  createType: vi.fn(),
  updateType: vi.fn(),
  removeType: vi.fn(),
  pageItems: vi.fn(),
  createItem: vi.fn(),
  updateItem: vi.fn(),
  removeItem: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  dictApi: {
    pageTypes: mocks.pageTypes,
    createType: mocks.createType,
    updateType: mocks.updateType,
    removeType: mocks.removeType,
    pageItems: mocks.pageItems,
    createItem: mocks.createItem,
    updateItem: mocks.updateItem,
    removeItem: mocks.removeItem,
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

  if (!globalThis.ResizeObserver) {
    globalThis.ResizeObserver = class ResizeObserver {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }
});

function renderDictsPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <ConfigProvider>
        <AntdApp>
          <DictsPage />
        </AntdApp>
      </ConfigProvider>
    </QueryClientProvider>,
  );
}

describe('DictsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: ['system:dict:list', 'system:dict:add', 'system:dict:edit', 'system:dict:delete'],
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

    mocks.pageTypes.mockResolvedValue({
      items: [
        {
          id: 'dt-1',
          name: '订单状态',
          code: 'order_status',
          status: 1,
        },
        {
          id: 'dt-2',
          name: '性别',
          code: 'sys_gender',
          status: 1,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 10,
    });

    mocks.pageItems.mockImplementation(async (dictTypeId: string) => {
      if (dictTypeId === 'dt-1') {
        return {
          items: [
            {
              id: 'dd-1',
              dictTypeId: 'dt-1',
              dictCode: 'order_status',
              label: '已审核',
              value: 'approved',
              color: 'green',
              sort: 1,
              status: 1,
              remark: '审批通过',
            },
          ],
          total: 1,
          page: 1,
          pageSize: 10,
        };
      }
      return {
        items: [
          {
            id: 'dd-2',
            dictTypeId: 'dt-2',
            dictCode: 'sys_gender',
            label: '男',
            value: '1',
            color: 'blue',
            sort: 1,
            status: 1,
          },
        ],
        total: 1,
        page: 1,
        pageSize: 10,
      };
    });

    mocks.createItem.mockResolvedValue({
      id: 'dd-3',
      dictTypeId: 'dt-1',
      dictCode: 'order_status',
      label: '已驳回',
      value: 'rejected',
      color: 'red',
      sort: 2,
      status: 1,
    });
  });

  it('loads and displays dict items when selecting a dict type, and creates a new dict item', async () => {
    const user = userEvent.setup();
    renderDictsPage();

    expect(await screen.findByText('订单状态')).toBeInTheDocument();
    expect(screen.getByText('请在左侧选择一个字典类型查看字典数据')).toBeInTheDocument();
    expect(mocks.pageItems).not.toHaveBeenCalled();

    // Click first dict type
    await user.click(screen.getByText('订单状态'));

    await waitFor(() => {
      expect(mocks.pageItems).toHaveBeenCalledWith(
        'dt-1',
        expect.objectContaining({ page: 1, pageSize: 10 }),
      );
    });

    expect(await screen.findByText('已审核')).toBeInTheDocument();
    expect(screen.getByText('approved')).toBeInTheDocument();

    // Open create item modal and submit
    await user.click(screen.getByRole('button', { name: /新增字典项/ }));
    const modal = await screen.findByRole('dialog');

    await user.type(within(modal).getByLabelText('标签名称'), '已驳回');
    await user.type(within(modal).getByLabelText('字典键值'), 'rejected');
    await user.click(within(modal).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.createItem).toHaveBeenCalledWith(
        expect.objectContaining({
          dictTypeId: 'dt-1',
          label: '已驳回',
          value: 'rejected',
          status: 1,
        }),
      );
    });
  });
});
