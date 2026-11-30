import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { Toaster } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { ApiClientError } from '@/shared/api/client';
import {
  PageStatus,
  type PageConfig,
  type PageDto,
  type PushLogDto,
  type TransitionRuleDto,
} from '@/shared/lowcode';
import { TransitionsTab } from '../config/TransitionsTab';
import LowCodeTransitionsPage from './index';

const mocks = vi.hoisted(() => ({
  list: vi.fn(),
  all: vi.fn(),
  byPage: vi.fn(),
  get: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  pushLogs: vi.fn(),
  retryPushLog: vi.fn(),
  scanSchedules: vi.fn(),
  pagesAll: vi.fn(),
  rolesList: vi.fn(),
  usersPage: vi.fn(),
}));

vi.mock('./api', () => ({
  lowcodeTransitionsApi: {
    list: mocks.list,
    all: mocks.all,
    byPage: mocks.byPage,
    get: mocks.get,
    create: mocks.create,
    update: mocks.update,
    remove: mocks.remove,
    pushLogs: mocks.pushLogs,
    retryPushLog: mocks.retryPushLog,
    scanSchedules: mocks.scanSchedules,
  },
}));

vi.mock('../api', () => ({
  lowcodePagesApi: {
    all: mocks.pagesAll,
  },
}));

vi.mock('@/app/http', () => ({
  roleApi: {
    list: mocks.rolesList,
  },
  userApi: {
    page: mocks.usersPage,
  },
}));

function LocationEcho() {
  const loc = useLocation();
  return (
    <div data-testid="current-location">
      {loc.pathname}
      {loc.search}
    </div>
  );
}

function renderWithRouter(ui: ReactNode, initialEntry = '/lc/transitions') {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>
        <MemoryRouter initialEntries={[initialEntry]}>
          <Routes>
            <Route
              path="*"
              element={
                <>
                  {ui}
                  <LocationEcho />
                </>
              }
            />
          </Routes>
        </MemoryRouter>
        <Toaster />
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

function makePublishedPage(
  code: string,
  name: string,
  detailCode: string,
  slotName: string,
): PageDto {
  const config: PageConfig = {
    basic: {
      code,
      name,
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
    },
    header: {
      columns: 2,
      fields: [
        {
          code: 'customer_id',
          label: '客户',
          dataType: 'string',
          control: 'input',
        },
        {
          code: 'order_date',
          label: '单据日期',
          dataType: 'date',
          control: 'date',
        },
      ],
    },
    details: [
      {
        code: detailCode,
        title: `${name}明细`,
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'material_id',
            label: '物料',
            dataType: 'string',
            control: 'input',
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'decimal',
            control: 'decimal',
            slot: slotName,
          },
          {
            code: 'shipped_qty',
            label: '已发货数量',
            dataType: 'decimal',
            control: 'decimal',
            slot: 'done',
          },
        ],
      },
    ],
    actions: [],
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 1, client: 'Web' },
  };

  return {
    id: `page-${code}`,
    code,
    name,
    status: PageStatus.Published,
    draftJson: JSON.stringify(config),
    config,
    publishedVersion: 1,
  };
}

const sampleRule: TransitionRuleDto = {
  id: 'tr-100',
  code: 'so_to_delivery',
  name: '销售订单下推发货单',
  sourcePage: 'sales_order',
  targetPage: 'delivery_order',
  enabled: true,
  sort: 10,
  description: '销售订单审核后下推发货单',
  configJson: '{}',
  config: {
    code: 'so_to_delivery',
    name: '销售订单下推发货单',
    enabled: true,
    sources: [{ page: 'sales_order', detail: 'so_items' }],
    target: { page: 'delivery_order', detail: 'do_items', slot: 'plan' },
    remaining: { plus: ['plan'], minus: ['done'] },
    limits: null,
    pool: 'so_delivery_pool',
    trigger: { mode: 'autoPush', on: 'audited' },
    requireSourceStatus: 'audited',
    condition: null,
    fieldMap: {
      head: { customer_id: 'head.customer_id' },
      line: { material_id: 'material_id' },
    },
    fill: null,
    targetStatus: 'draft',
    onIncomplete: 'draftWithTask',
    overLimit: { mode: 'allowPercent', percent: 5, toPage: null },
    overrideWithReason: true,
    sourceRequired: true,
    maxTimes: null,
    supersede: false,
    taskAssigneeRoleId: null,
    taskAssigneeUserId: null,
    writebacks: [
      {
        page: 'sales_order',
        detail: 'so_items',
        field: 'shipped_qty',
        via: 'source',
        op: 'add',
        from: 'plan',
        on: 'audited',
      },
    ],
  },
  createdAt: '2026-11-30T10:00:00Z',
  updatedAt: '2026-11-30T10:00:00Z',
};

const samplePushLogs: PushLogDto[] = [
  {
    id: 'pl-1',
    ruleCode: 'so_to_delivery',
    sourcePage: 'sales_order',
    sourceId: '10001',
    sourceLineId: '10002',
    event: 'audited',
    depth: 1,
    status: 'Failed',
    targetPage: 'delivery_order',
    targetId: null,
    taskId: null,
    error: '目标物料库存不足',
    traceId: 'trace-err-001',
    attempts: 2,
    createdAt: '2026-11-30T11:00:00Z',
    updatedAt: '2026-11-30T11:01:00Z',
  },
  {
    id: 'pl-2',
    ruleCode: 'so_to_delivery',
    sourcePage: 'sales_order',
    sourceId: '10003',
    sourceLineId: null,
    event: 'audited',
    depth: 1,
    status: 'Success',
    targetPage: 'delivery_order',
    targetId: '20001',
    taskId: null,
    error: null,
    traceId: 'trace-ok-002',
    attempts: 1,
    createdAt: '2026-11-30T12:00:00Z',
    updatedAt: '2026-11-30T12:00:00Z',
  },
];

describe('WP5 单据流转配置与 TransitionsTab', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lowcode:transition:select',
        'lowcode:transition:create',
        'lowcode:transition:update',
        'lowcode:transition:delete',
        'lowcode:transition:other',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    mocks.pagesAll.mockResolvedValue([
      makePublishedPage('sales_order', '销售订单', 'so_items', 'plan'),
      makePublishedPage('delivery_order', '发货单', 'do_items', 'plan'),
    ]);
    mocks.rolesList.mockResolvedValue([
      { id: 'r1', name: '仓库主管', code: 'wh_mgr', dataScope: 1, sort: 1, status: 1 },
    ]);
    mocks.usersPage.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 100 });

    mocks.list.mockResolvedValue({
      items: [sampleRule],
      total: 1,
      page: 1,
      pageSize: 20,
    });
    mocks.all.mockResolvedValue([sampleRule]);
    mocks.byPage.mockResolvedValue([sampleRule]);
    mocks.create.mockResolvedValue({ ...sampleRule, id: 'tr-101', code: 'new_rule' });
    mocks.update.mockResolvedValue(sampleRule);
    mocks.remove.mockResolvedValue(undefined);
    mocks.pushLogs.mockResolvedValue({
      items: samplePushLogs,
      total: 2,
      page: 1,
      pageSize: 20,
    });
    mocks.retryPushLog.mockResolvedValue({
      retried: true,
      message: '重试成功',
    });
    mocks.scanSchedules.mockResolvedValue({
      triggered: 3,
      rulesScanned: 1,
      message: '已触发 3 条定时推单',
    });
  });

  it('渲染流转规则列表并按权限控制新建/编辑/删除按钮', async () => {
    renderWithRouter(<LowCodeTransitionsPage />);

    expect(await screen.findByText('销售订单下推发货单')).toBeInTheDocument();
    const table = screen.getByRole('table');
    expect(within(table).getByText('so_to_delivery')).toBeInTheDocument();
    expect(within(table).getByText('sales_order.so_items')).toBeInTheDocument();
    expect(within(table).getByText('delivery_order.do_items (plan)')).toBeInTheDocument();
    expect(within(table).getByText('自动推单')).toBeInTheDocument();
    expect(within(table).getByText('允许比例超额')).toBeInTheDocument();
    expect(within(table).getByText('已启用')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /新建流转规则/ })).toBeInTheDocument();

    // 仅 select 权限时隐藏写操作按钮
    act(() => {
      useAuthStore.setState({
        permissions: ['lowcode:transition:select'],
      });
    });
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: /新建流转规则/ })).not.toBeInTheDocument();
    });
    expect(screen.queryByRole('button', { name: /编辑 销售订单下推发货单/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删除 销售订单下推发货单/ })).not.toBeInTheDocument();
  });

  it('支持新建流转规则联动已发布页面明细/数量槽提交，并展示 422 环路/冲突错误', async () => {
    const user = userEvent.setup();
    renderWithRouter(<LowCodeTransitionsPage />);
    expect(await screen.findByText('销售订单下推发货单')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /新建流转规则/ }));
    const dialog = await screen.findByRole('dialog');
    expect(mocks.pagesAll).toHaveBeenCalledWith(PageStatus.Published);

    await user.type(within(dialog).getByLabelText('规则名称'), '销售直发');
    expect(within(dialog).getByLabelText('规则编码')).toHaveValue('xszf');

    // 选择来源页与目标页，联动明细与数量槽
    await user.click(within(dialog).getByLabelText('来源页面 1'));
    const srcListbox = await screen.findByRole('listbox');
    await user.click(
      within(srcListbox).getByRole('option', { name: '销售订单 (sales_order)' }),
    );

    await user.click(within(dialog).getByLabelText('目标页面'));
    const tgtListbox = await screen.findByRole('listbox');
    await user.click(
      within(tgtListbox).getByRole('option', { name: '发货单 (delivery_order)' }),
    );

    expect(within(dialog).getByLabelText('目标数量槽')).toHaveValue('plan');

    // 切换到“触发与条件”设置为自动推单
    await user.click(within(dialog).getByRole('tab', { name: '触发与条件' }));
    await user.click(within(dialog).getByLabelText('触发模式'));
    const modeListbox = await screen.findByRole('listbox');
    await user.click(
      within(modeListbox).getByRole('option', { name: '自动推单 (autoPush)' }),
    );

    // 先模拟 422 环路检测冲突错误
    mocks.create.mockRejectedValueOnce(
      new ApiClientError(
        '流转规则存在循环触发链路：sales_order -> delivery_order -> sales_order',
        422,
        422,
      ),
    );
    await user.click(within(dialog).getByRole('button', { name: '确认创建' }));

    expect(
      await within(dialog).findByText(/流转规则存在循环触发链路/),
    ).toBeInTheDocument();
    expect(
      within(dialog).getByText('规则环路或唯一写入方冲突'),
    ).toBeInTheDocument();

    // 修复后再次提交成功
    mocks.create.mockResolvedValueOnce({
      ...sampleRule,
      id: 'tr-102',
      code: 'xszf',
      name: '销售直发',
    });
    await user.click(within(dialog).getByRole('button', { name: '确认创建' }));

    await waitFor(() => {
      expect(mocks.create).toHaveBeenLastCalledWith(
        expect.objectContaining({
          enabled: true,
          config: expect.objectContaining({
            code: 'xszf',
            name: '销售直发',
            sources: [{ page: 'sales_order', detail: 'so_items' }],
            target: { page: 'delivery_order', detail: 'do_items', slot: 'plan' },
            trigger: expect.objectContaining({ mode: 'autoPush', on: 'audited' }),
          }),
        }),
      );
    });
  });

  it('支持推单执行记录展示、手工重试、立即扫描定时规则及单据/日志跳转', async () => {
    const user = userEvent.setup();
    renderWithRouter(<LowCodeTransitionsPage />);

    await user.click(screen.getByRole('tab', { name: /推单执行记录/ }));
    expect(await screen.findByText('目标物料库存不足')).toBeInTheDocument();
    expect(screen.getByText('delivery_order/20001')).toBeInTheDocument();
    expect(screen.getByText('trace-err-001')).toBeInTheDocument();

    // 重试失败记录
    await user.click(screen.getByRole('button', { name: '重试 pl-1' }));
    await waitFor(() => {
      expect(mocks.retryPushLog).toHaveBeenCalledWith('pl-1');
    });

    // 扫描定时规则
    await user.click(screen.getByRole('button', { name: /立即扫描定时规则/ }));
    await waitFor(() => {
      expect(mocks.scanSchedules).toHaveBeenCalledTimes(1);
    });

    // 点击 traceId 跳转到系统日志
    await user.click(screen.getByText('trace-err-001'));
    expect(screen.getByTestId('current-location')).toHaveTextContent(
      '/system/logs?traceId=trace-err-001',
    );

    // 点击目标单据跳转
    await user.click(screen.getByText('delivery_order/20001'));
    expect(screen.getByTestId('current-location')).toHaveTextContent(
      '/lc/delivery_order/20001',
    );
  });

  it('配置面板 TransitionsTab 加载真实流转规则卡片并支持一键跳转 /lc/transitions', async () => {
    const user = userEvent.setup();
    const pageConfig = makePublishedPage(
      'sales_order',
      '销售订单',
      'so_items',
      'plan',
    ).config!;

    renderWithRouter(<TransitionsTab config={pageConfig} />, '/lc/pages');

    await waitFor(() => {
      expect(mocks.byPage).toHaveBeenCalledWith('sales_order');
    });

    expect(await screen.findByText('销售订单下推发货单')).toBeInTheDocument();
    expect(screen.getByText('作为来源')).toBeInTheDocument();
    expect(screen.getByText('触发：自动推单')).toBeInTheDocument();
    expect(screen.getByText(/超额策略：允许比例超额 \(5%\)/)).toBeInTheDocument();
    expect(
      screen.getByText(/sales_order\.so_items\.shipped_qty/),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /前往流转配置中心/ }));
    expect(screen.getByTestId('current-location')).toHaveTextContent(
      '/lc/transitions',
    );
  });
});
