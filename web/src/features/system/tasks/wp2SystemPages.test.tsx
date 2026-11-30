import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { Toaster } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import AdminLayout from '@/app/layouts/AdminLayout';
import { ROUTE_COMPONENTS } from '@/app/routeRegistry';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import LogsPage from '@/features/system/logs';
import OutboxPage from '@/features/system/outbox';
import ParamsPage from '@/features/system/params';
import SerialRulesPage from '@/features/system/serials';
import TasksPage from './index';

const mocks = vi.hoisted(() => ({
  httpGet: vi.fn(),
  httpPost: vi.fn(),
  httpPut: vi.fn(),
  httpDelete: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  http: {
    get: mocks.httpGet,
    post: mocks.httpPost,
    put: mocks.httpPut,
    delete: mocks.httpDelete,
  },
  authApi: {
    me: vi.fn(),
    logout: vi.fn(),
    changePassword: vi.fn(),
  },
  tenantApi: {
    list: vi.fn().mockResolvedValue([]),
  },
  userApi: {
    page: vi.fn().mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100 }),
  },
  roleApi: {
    list: vi.fn().mockResolvedValue([]),
  },
}));

function LocationEcho() {
  const location = useLocation();
  return (
    <div data-testid="current-location">
      {location.pathname}
      {location.search}
    </div>
  );
}

function renderWithRouter(ui: ReactNode, initialEntry = '/') {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[initialEntry]}>
        {ui}
        <LocationEcho />
        <Toaster />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

function setPermissions(permissions: string[], isSuperAdmin = false) {
  useAuthStore.setState({
    accessToken: 'test-token',
    refreshToken: 'test-refresh',
    meLoaded: true,
    menus: [],
    permissions,
    user: {
      id: '101',
      tenantId: '1',
      account: 'tester',
      name: '测试员',
      status: 1,
      isSuperAdmin,
      isTenantAdmin: false,
    },
  });
}

describe('WP2 System Pages & TraceId/Task Integration', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
  });

  it('registers system/outbox, system/params, system/serials, system/tasks in ROUTE_COMPONENTS', () => {
    expect(ROUTE_COMPONENTS['system/outbox']).toBeDefined();
    expect(ROUTE_COMPONENTS['system/params']).toBeDefined();
    expect(ROUTE_COMPONENTS['system/serials']).toBeDefined();
    expect(ROUTE_COMPONENTS['system/tasks']).toBeDefined();
  });

  it('OutboxPage filters, opens detail drawer, navigates to logs by traceId, and retries failed record', async () => {
    const user = userEvent.setup();
    setPermissions(['system:outbox:select', 'system:outbox:other']);

    const failedRow = {
      id: '9001',
      tenantId: '1',
      type: 'task.timeout.notify',
      payloadJson: '{"taskId":"501","level":1}',
      status: 'Failed',
      attempts: 3,
      nextRetryAt: '2026-11-30T13:00:00Z',
      error: 'SMTP timeout',
      traceId: 'trace-outbox-001',
      processedAt: null,
      bizKey: 'TASK-501',
      createdAt: '2026-11-30T12:00:00Z',
      updatedAt: '2026-11-30T12:05:00Z',
    };

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/outbox') {
        return { items: [failedRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/outbox/9001') {
        return failedRow;
      }
      return { items: [], total: 0, page: 1, pageSize: 10 };
    });
    mocks.httpPost.mockResolvedValue({ ...failedRow, status: 'Processed', error: null });

    renderWithRouter(<OutboxPage />);

    expect(await screen.findByText('task.timeout.notify')).toBeInTheDocument();
    expect(screen.getByText('TASK-501')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /详\s*情/ }));
    const payloadPre = await screen.findByTestId('outbox-payload-json');
    expect(payloadPre).toHaveTextContent('"taskId": "501"');
    expect(screen.getByTestId('outbox-error-detail')).toHaveTextContent('SMTP timeout');

    await user.click(screen.getByRole('button', { name: /手动重试/ }));
    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/outbox/9001/retry');
    });

    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));
    await user.click(screen.getByRole('button', { name: 'trace-outbox-001' }));
    expect(screen.getByTestId('current-location')).toHaveTextContent(
      '/system/logs?traceId=trace-outbox-001',
    );
  });

  it('ParamsPage displays module groups and edits/deletes scope overrides by valueType', async () => {
    const user = userEvent.setup();
    setPermissions(['system:param:select', 'system:param:update']);

    const enumParam = {
      id: '10',
      key: 'wms.pick.mode',
      name: '拣货策略',
      module: '仓储管理',
      valueType: 'enum',
      defaultValue: 'fifo',
      scopes: ['global', 'warehouse'],
      enumOptions: [
        { value: 'fifo', label: '先进先出' },
        { value: 'fefo', label: '先过期先出' },
      ],
      description: '仓库拣货规则',
      globalValue: 'fifo',
      effectiveGlobalValue: 'fifo',
      overrideCount: 1,
      values: [
        {
          id: '5001',
          key: 'wms.pick.mode',
          scopeType: 'warehouse',
          scopeId: '88',
          value: 'fefo',
          updatedBy: '1',
          updatedAt: '2026-11-30T10:00:00Z',
        },
      ],
    };

    const boolParam = {
      id: '11',
      key: 'sys.audit.enabled',
      name: '启用审计',
      module: '系统基础',
      valueType: 'bool',
      defaultValue: 'true',
      scopes: ['global'],
      enumOptions: null,
      description: null,
      globalValue: null,
      effectiveGlobalValue: 'true',
      overrideCount: 0,
      values: [],
    };

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/params') {
        return [
          { module: '仓储管理', items: [enumParam] },
          { module: '系统基础', items: [boolParam] },
        ];
      }
      if (url === '/params/wms.pick.mode/values') {
        return enumParam.values;
      }
      if (url === '/params/sys.audit.enabled/values') {
        return [];
      }
      return [];
    });
    mocks.httpPut.mockResolvedValue({
      id: '5002',
      key: 'wms.pick.mode',
      scopeType: 'warehouse',
      scopeId: '99',
      value: 'fefo',
      updatedBy: '1',
      updatedAt: '2026-11-30T12:00:00Z',
    });
    mocks.httpDelete.mockResolvedValue(undefined);

    renderWithRouter(<ParamsPage />);

    expect(await screen.findByText('wms.pick.mode')).toBeInTheDocument();
    expect(screen.getByText('sys.audit.enabled')).toBeInTheDocument();

    const configButtons = screen.getAllByRole('button', { name: /配\s*置/ });
    await user.click(configButtons[0]);

    expect(await screen.findByText('参数配置：拣货策略')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '仓库 (Warehouse)' }));

    await user.type(screen.getByLabelText(/维度对象 ID/), '99');
    await user.click(screen.getByRole('button', { name: /保存覆盖值/ }));

    await waitFor(() => {
      expect(mocks.httpPut).toHaveBeenCalledWith(
        '/params/wms.pick.mode/values',
        { scopeType: 'warehouse', scopeId: 99, value: 'fifo' },
      );
    });

    await user.click(screen.getByRole('button', { name: '删除覆盖值 5001' }));
    await waitFor(() => {
      expect(mocks.httpDelete).toHaveBeenCalledWith('/params/values/5001');
    });

    // Switch to bool param to verify Switch control renders
    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));
    await user.click(screen.getAllByRole('button', { name: /配\s*置/ })[1]);
    expect(await screen.findByRole('switch', { name: '参数开关' })).toBeInTheDocument();
  });

  it('SerialRulesPage supports CRUD and preview calculation', async () => {
    const user = userEvent.setup();
    setPermissions([
      'system:serial:select',
      'system:serial:create',
      'system:serial:update',
      'system:serial:delete',
    ]);

    const ruleRow = {
      id: '3001',
      code: 'PO_NO',
      name: '采购单号',
      pattern: 'PO-{yyyyMMdd}-{seq:4}',
      resetBy: 'Day',
      createdAt: '2026-11-30T08:00:00Z',
      updatedAt: '2026-11-30T08:00:00Z',
    };

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/serial-rules') {
        return { items: [ruleRow], total: 1, page: 1, pageSize: 10 };
      }
      return { items: [], total: 0, page: 1, pageSize: 10 };
    });
    mocks.httpPost.mockImplementation(async (url: string) => {
      if (url.endsWith('/preview')) {
        return {
          code: 'PO_NO',
          pattern: 'PO-{yyyyMMdd}-{seq:4}',
          resetBy: 'Day',
          period: '20261130',
          nextSeq: 5,
          preview: 'PO-20261130-0005',
        };
      }
      return ruleRow;
    });
    mocks.httpDelete.mockResolvedValue(undefined);

    renderWithRouter(<SerialRulesPage />);

    expect(await screen.findByText('PO_NO')).toBeInTheDocument();

    // Preview modal
    await user.click(screen.getByRole('button', { name: /试\s*算/ }));
    expect(await screen.findByTestId('serial-modal-preview')).toHaveTextContent(
      'PO-20261130-0005',
    );
    await user.click(screen.getAllByRole('button', { name: '关闭' })[0]);

    // Create rule modal
    await user.click(screen.getByRole('button', { name: /新增规则/ }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText(/规则编码/), 'SO_NO');
    await user.type(within(dialog).getByLabelText(/规则名称/), '销售单号');
    await user.click(within(dialog).getByRole('button', { name: '保存' }));

    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/serial-rules', {
        code: 'SO_NO',
        name: '销售单号',
        pattern: 'ORD-{yyyyMMdd}-{seq:4}',
        resetBy: 'Day',
      });
    });

    // Delete rule with ConfirmDialog
    await user.click(screen.getByRole('button', { name: /删\s*除/ }));
    const alert = await screen.findByRole('alertdialog');
    await user.click(within(alert).getByRole('button', { name: '确认删除' }));
    await waitFor(() => {
      expect(mocks.httpDelete).toHaveBeenCalledWith('/serial-rules/3001');
    });
  });

  it('TasksPage supports scope switching, lifecycle actions, detail logs & lowcode link jump, groups and escalations tabs', async () => {
    const user = userEvent.setup();
    setPermissions([
      'system:task:select',
      'system:task:create',
      'system:task:update',
      'system:task:delete',
      'system:task:other',
    ]);

    const openTask = {
      id: '7001',
      type: 'purchase_review',
      title: '审核采购单 PO-001',
      content: '请核对金额',
      linkPage: 'purchase_order',
      linkId: '8801',
      assigneeType: 'User',
      assigneeId: '101',
      claimedBy: null,
      status: 'Open',
      dueAt: '2026-12-01T00:00:00Z',
      escalationLevel: 0,
      lastRemindedAt: null,
      sourceType: null,
      sourceId: null,
      reporterId: '101',
      requireReporterConfirm: true,
      createdAt: '2026-11-30T09:00:00Z',
      updatedAt: '2026-11-30T09:00:00Z',
    };

    const doneTask = {
      ...openTask,
      id: '7002',
      title: '确认收货单 GRN-002',
      status: 'Done',
      claimedBy: '102',
    };

    const groupRow = {
      id: '6001',
      code: 'qa_team',
      name: '质检组',
      leaderUserId: '101',
      status: 1,
      memberCount: 1,
      createdAt: '2026-11-30T08:00:00Z',
    };

    const escalationRow = {
      id: '8001',
      taskType: 'purchase_review',
      level: 1,
      afterMinutes: 30,
      toGroupId: '6001',
      createdAt: '2026-11-30T08:00:00Z',
    };

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/tasks') {
        return { items: [openTask, doneTask], total: 2, page: 1, pageSize: 10 };
      }
      if (url === '/tasks/7001') {
        return {
          ...openTask,
          logs: [
            {
              id: '1',
              taskId: '7001',
              action: 'Create',
              note: '创建任务',
              operatorId: '101',
              at: '2026-11-30T09:00:00Z',
            },
          ],
        };
      }
      if (url === '/task-groups/all') {
        return [groupRow];
      }
      if (url === '/task-groups') {
        return { items: [groupRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/task-groups/6001') {
        return {
          ...groupRow,
          members: [{ id: '1', groupId: '6001', userId: '101', isLeader: true }],
        };
      }
      if (url === '/task-escalations') {
        return { items: [escalationRow], total: 1, page: 1, pageSize: 10 };
      }
      return { items: [], total: 0, page: 1, pageSize: 10 };
    });

    mocks.httpPost.mockImplementation(async (url: string) => {
      if (url === '/tasks/scan-timeouts') {
        return { remindedCount: 2, escalatedCount: 1 };
      }
      return openTask;
    });
    mocks.httpPut.mockResolvedValue({ ...groupRow, members: [] });

    renderWithRouter(<TasksPage />);

    expect(await screen.findByText('审核采购单 PO-001')).toBeInTheDocument();

    // Switch scope to reported
    await user.click(screen.getByRole('tab', { name: '我发起的' }));
    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/tasks', {
        params: expect.objectContaining({ scope: 'reported' }),
      });
    });

    // Scan timeouts
    await user.click(screen.getByRole('button', { name: /扫描超时任务/ }));
    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/tasks/scan-timeouts');
    });

    // Claim task
    await user.click(screen.getByRole('button', { name: /^认\s*领$/ }));
    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/tasks/7001/claim', {});
    });

    // Reject Done task -> requires note
    await user.click(screen.getByRole('button', { name: /^驳\s*回$/ }));
    const rejectDialog = await screen.findByRole('dialog');
    await user.click(within(rejectDialog).getByRole('button', { name: '确认驳回' }));
    expect(within(rejectDialog).getByText('驳回原因不能为空')).toBeInTheDocument();
    await user.type(within(rejectDialog).getByLabelText(/驳回原因/), '单据信息有误');
    await user.click(within(rejectDialog).getByRole('button', { name: '确认驳回' }));
    await waitFor(() => {
      expect(mocks.httpPost).toHaveBeenCalledWith('/tasks/7002/reject', {
        note: '单据信息有误',
      });
    });

    // Detail drawer -> logs timeline & linkPage/linkId navigation
    await user.click(screen.getAllByRole('button', { name: /详\s*情/ })[0]);
    const timeline = await screen.findByTestId('task-logs-timeline');
    expect(timeline).toHaveTextContent('创建任务');

    await user.click(screen.getByRole('button', { name: /跳转关联页面/ }));
    expect(screen.getByTestId('current-location')).toHaveTextContent(
      '/lc/purchase_order/8801',
    );
    await user.click(screen.getByRole('button', { name: '关闭抽屉' }));

    // Switch to TaskGroups tab
    await user.click(screen.getByRole('tab', { name: '任务组管理' }));
    expect(await screen.findByText('qa_team')).toBeInTheDocument();

    // Switch to Escalations tab
    await user.click(screen.getByRole('tab', { name: '升级策略' }));
    expect(await screen.findByText('30 分钟')).toBeInTheDocument();
  });

  it('LogsPage reads ?traceId=... from URL and filters across OpLog/ExLog/DiffLog tabs', async () => {
    const user = userEvent.setup();
    setPermissions(['system:log:select']);

    const opRow = {
      id: 'op-1',
      tenantId: '1',
      module: '任务中心',
      action: '创建任务',
      method: 'POST',
      url: '/api/v1/tasks',
      requestParams: '{}',
      resultCode: 200,
      elapsedMs: 12,
      operatorId: '101',
      operatorAccount: 'tester',
      ip: '127.0.0.1',
      userAgent: 'Vitest',
      traceId: 'trace-xyz-999',
      createdAt: '2026-11-30T10:00:00Z',
    };

    const diffRow = {
      id: 'diff-1',
      tenantId: '1',
      tableName: 'sys_task',
      primaryKey: '7001',
      diffType: 'Insert',
      beforeJson: null,
      afterJson: '{"title":"test"}',
      operatorId: '101',
      operatorAccount: 'tester',
      traceId: 'trace-xyz-999',
      createdAt: '2026-11-30T10:00:00Z',
    };

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/logs/op') {
        return { items: [opRow], total: 1, page: 1, pageSize: 10 };
      }
      if (url === '/logs/diff') {
        return { items: [diffRow], total: 1, page: 1, pageSize: 10 };
      }
      return { items: [], total: 0, page: 1, pageSize: 10 };
    });

    renderWithRouter(<LogsPage />, '/system/logs?traceId=trace-xyz-999');

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/logs/op', {
        params: { page: 1, pageSize: 10, traceId: 'trace-xyz-999' },
      });
    });
    expect(await screen.findByText('trace-xyz-999')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: '数据变更日志' }));
    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/logs/diff', {
        params: { page: 1, pageSize: 10, traceId: 'trace-xyz-999' },
      });
    });
  });

  it('AdminLayout polls /tasks/my-count, displays task badge, and navigates to /system/tasks', async () => {
    const user = userEvent.setup();
    setPermissions(['system:task:select']);

    mocks.httpGet.mockImplementation(async (url: string) => {
      if (url === '/tasks/my-count') {
        return {
          count: 7,
          openCount: 5,
          inProgressCount: 2,
          pendingConfirmCount: 1,
        };
      }
      return [];
    });

    const queryClient = new QueryClient({
      defaultOptions: {
        queries: { retry: false },
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <TooltipProvider>
          <MemoryRouter initialEntries={['/dashboard']}>
            <Routes>
              <Route path="/" element={<AdminLayout />}>
                <Route path="dashboard" element={<div>Dashboard</div>} />
                <Route path="system/tasks" element={<div>TasksRoute</div>} />
              </Route>
            </Routes>
            <LocationEcho />
          </MemoryRouter>
        </TooltipProvider>
      </QueryClientProvider>,
    );

    const badge = await screen.findByTestId('my-task-count-badge');
    expect(badge).toHaveTextContent('7');
    expect(mocks.httpGet).toHaveBeenCalledWith('/tasks/my-count');

    await user.click(screen.getByRole('button', { name: '我的任务' }));
    expect(await screen.findByText('TasksRoute')).toBeInTheDocument();
  });
});
