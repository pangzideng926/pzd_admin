import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import LogsPage from './index';

const mocks = vi.hoisted(() => ({
  httpGet: vi.fn(),
  httpPost: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  http: {
    get: mocks.httpGet,
    post: mocks.httpPost,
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

  if (typeof URL.createObjectURL !== 'function') {
    Object.defineProperty(URL, 'createObjectURL', {
      writable: true,
      value: vi.fn(() => 'blob:mock-csv'),
    });
  }
  if (typeof URL.revokeObjectURL !== 'function') {
    Object.defineProperty(URL, 'revokeObjectURL', {
      writable: true,
      value: vi.fn(),
    });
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

const loginLogRow = {
  id: 'login-1',
  tenantId: 't1',
  tenantCode: 'default',
  account: 'alice',
  client: 'web',
  success: true,
  failReason: null,
  ip: '127.0.0.1',
  userAgent: 'Mozilla/5.0',
  createdAt: '2026-11-30T01:00:00Z',
};

const opLogRow = {
  id: 'op-1',
  tenantId: 't1',
  module: '用户管理',
  action: '新增用户',
  method: 'POST',
  url: '/api/v1/users',
  requestParams: '{"account":"bob","password":"***","token":"***"}',
  resultCode: 200,
  elapsedMs: 42,
  operatorId: 'u1',
  operatorAccount: 'admin',
  ip: '10.0.0.1',
  userAgent: 'Chrome/130',
  createdAt: '2026-11-30T02:00:00Z',
};

const exLogRow = {
  id: 'ex-1',
  tenantId: 't1',
  exceptionType: 'InvalidOperationException',
  message: 'Unexpected failure',
  stackTrace: 'at Admin.Server.Controllers.DemoController.Run()\n  at Microsoft.AspNetCore...',
  method: 'GET',
  url: '/api/v1/demo/fail',
  requestParams: 'secret=***&page=1',
  traceId: '00-abc123def456-987654-01',
  userId: 'u1',
  ip: '10.0.0.2',
  createdAt: '2026-11-30T03:00:00Z',
};

const diffLogRow = {
  id: 'diff-1',
  tenantId: 't1',
  tableName: 'sys_post',
  primaryKey: '1001',
  diffType: 'Update',
  beforeJson: '{"name":"研发工程师","status":1}',
  afterJson: '{"name":"高级研发工程师","status":1}',
  operatorId: 'u1',
  operatorAccount: 'admin',
  createdAt: '2026-11-30T04:00:00Z',
};

describe('LogsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/logs/login') {
        return { items: [loginLogRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/logs/login/login-1') {
        return loginLogRow;
      }
      if (url === '/logs/op') {
        return { items: [opLogRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/logs/op/op-1') {
        return opLogRow;
      }
      if (url === '/logs/ex') {
        return { items: [exLogRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/logs/ex/ex-1') {
        return exLogRow;
      }
      if (url === '/logs/diff') {
        return { items: [diffLogRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/logs/diff/diff-1') {
        return diffLogRow;
      }
      if (url.endsWith('/export')) {
        return new Blob(['id\n1'], { type: 'text/csv;charset=utf-8' });
      }
      return { items: [], total: 0, page: 1, pageSize: 10 };
    });

    mocks.httpPost.mockResolvedValue({ deletedCount: 12 });
  });

  it('switches tabs and queries corresponding log endpoints', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: ['system:log:view', 'system:log:export'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'auditor',
        name: 'Auditor',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<LogsPage />);

    expect(await screen.findByText('alice')).toBeInTheDocument();
    expect(mocks.httpGet).toHaveBeenCalledWith('/logs/login', {
      params: { page: 1, pageSize: 10 },
    });

    await user.click(screen.getByRole('tab', { name: '操作日志' }));
    expect(await screen.findByText('新增用户')).toBeInTheDocument();
    expect(mocks.httpGet).toHaveBeenCalledWith('/logs/op', {
      params: { page: 1, pageSize: 10 },
    });

    await user.click(screen.getByRole('tab', { name: '异常日志' }));
    expect(await screen.findByText('InvalidOperationException')).toBeInTheDocument();
    expect(mocks.httpGet).toHaveBeenCalledWith('/logs/ex', {
      params: { page: 1, pageSize: 10 },
    });

    await user.click(screen.getByRole('tab', { name: '数据变更日志' }));
    expect(await screen.findByText('sys_post')).toBeInTheDocument();
    expect(mocks.httpGet).toHaveBeenCalledWith('/logs/diff', {
      params: { page: 1, pageSize: 10 },
    });
  });

  it('renders detail drawer with masked requestParams, stackTrace/traceId pre blocks, and diff before/after', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: ['system:log:view'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'auditor',
        name: 'Auditor',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<LogsPage />);

    // 1. Operation log detail: masked *** requestParams
    await user.click(screen.getByRole('tab', { name: '操作日志' }));
    expect(await screen.findByText('新增用户')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /详\s*情/ }));

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/logs/op/op-1');
    });
    const opParamsPre = await screen.findByTestId('log-request-params');
    expect(opParamsPre).toHaveTextContent('"password": "***"');
    expect(opParamsPre).toHaveTextContent('"token": "***"');

    // Close drawer
    await user.click(screen.getByRole('button', { name: '关闭' }));

    // 2. Exception log detail: traceId and stackTrace in monospace <pre>
    await user.click(screen.getByRole('tab', { name: '异常日志' }));
    expect(await screen.findByText('InvalidOperationException')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /详\s*情/ }));

    const traceIdPre = await screen.findByTestId('ex-trace-id');
    expect(traceIdPre.tagName).toBe('PRE');
    expect(traceIdPre).toHaveTextContent('00-abc123def456-987654-01');

    const stackPre = screen.getByTestId('ex-stack-trace');
    expect(stackPre.tagName).toBe('PRE');
    expect(stackPre).toHaveTextContent('at Admin.Server.Controllers.DemoController.Run()');

    await user.click(screen.getByRole('button', { name: '关闭' }));

    // 3. Diff log detail: before/after JSON comparison
    await user.click(screen.getByRole('tab', { name: '数据变更日志' }));
    expect(await screen.findByText('sys_post')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /详\s*情/ }));

    const beforePre = await screen.findByTestId('diff-before-json');
    const afterPre = screen.getByTestId('diff-after-json');
    expect(beforePre).toHaveTextContent('"name": "研发工程师"');
    expect(afterPre).toHaveTextContent('"name": "高级研发工程师"');
    expect(screen.getByText('字段变更对比')).toBeInTheDocument();
    expect(screen.getByText('已变更')).toBeInTheDocument();
  });

  it('hides clean button for non-superadmin even if system:log:clean permission is present', async () => {
    useAuthStore.setState({
      permissions: ['system:log:view', 'system:log:export', 'system:log:clean'],
      user: {
        id: 'u2',
        tenantId: 't1',
        account: 'tenantadmin',
        name: 'TenantAdmin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<LogsPage />);

    expect(await screen.findByText('alice')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /导出 CSV/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /清理日志/ })).not.toBeInTheDocument();
  });

  it('requires secondary confirmation before calling POST /logs/clean for superadmin', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: ['system:log:view', 'system:log:export', 'system:log:clean'],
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

    renderWithProviders(<LogsPage />);

    expect(await screen.findByText('alice')).toBeInTheDocument();
    const cleanBtn = screen.getByRole('button', { name: /清理日志/ });
    await user.click(cleanBtn);

    const firstDialog = await screen.findByRole('dialog');
    expect(within(firstDialog).getByText('清理历史日志')).toBeInTheDocument();

    const retainInput = within(firstDialog).getByRole('spinbutton');
    await user.clear(retainInput);
    await user.type(retainInput, '15');

    // Submit first modal -> opens secondary Modal.confirm, does NOT call API yet
    await user.click(within(firstDialog).getByRole('button', { name: /下一步/ }));

    const confirmTitles = await screen.findAllByText('确认清理历史日志？');
    expect(confirmTitles.length).toBeGreaterThan(0);
    expect(
      screen.getByText(/即将清理「登录日志」中保留 15 天以前的日志/),
    ).toBeInTheDocument();
    expect(mocks.httpPost).not.toHaveBeenCalled();

    // Confirm secondary dialog -> calls POST /logs/clean
    await user.click(screen.getByRole('button', { name: /确认清理/ }));

    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/logs/clean', {
        logType: 'login',
        retainDays: 15,
      });
    });

    expect(await screen.findByText('清理完成，共删除 12 条日志')).toBeInTheDocument();
  });

  it('exports CSV with active tab and current query filters when authorized', async () => {
    const user = userEvent.setup();

    useAuthStore.setState({
      permissions: ['system:log:view', 'system:log:export'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'auditor',
        name: 'Auditor',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<LogsPage />);

    expect(await screen.findByText('alice')).toBeInTheDocument();

    const keywordInput = screen.getByPlaceholderText('账号 / IP / 租户编码');
    await user.type(keywordInput, 'alice');
    await user.click(screen.getByRole('button', { name: /查\s*询/ }));

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/logs/login', {
        params: expect.objectContaining({ keyword: 'alice' }),
      });
    });

    await user.click(screen.getByRole('button', { name: /导出 CSV/ }));

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/logs/login/export', {
        params: { keyword: 'alice' },
        responseType: 'blob',
      });
    });
  });
});
