import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import type { SqlDatasourceDto } from '../api';
import LowCodeDataSourcesPage from './index';

const mocks = vi.hoisted(() => ({
  page: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  testAdhoc: vi.fn(),
  testById: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeDatasourcesApi: {
    page: mocks.page,
    create: mocks.create,
    update: mocks.update,
    remove: mocks.remove,
    testAdhoc: mocks.testAdhoc,
    testById: mocks.testById,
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

function renderPage(ui: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>
        {ui}
        <Toaster />
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('LowCodeDataSourcesPage', () => {
  const sampleDs: SqlDatasourceDto = {
    id: 'ds-100',
    code: 'active_suppliers',
    name: '启用供应商',
    sqlText: 'SELECT id, name FROM lc_supplier WHERE tenant_id = @tenant_id AND region = @region',
    params: ['region'],
    valueField: 'id',
    labelField: 'name',
    maxRows: 100,
    description: '按大区查询启用供应商',
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    mocks.page.mockResolvedValue({
      items: [sampleDs],
      total: 1,
      page: 1,
      pageSize: 20,
    });
    mocks.create.mockResolvedValue({
      ...sampleDs,
      id: 'ds-101',
      code: 'active_orgs',
      name: '有效部门',
    });
    mocks.update.mockResolvedValue(sampleDs);
    mocks.remove.mockResolvedValue(undefined);
    mocks.testAdhoc.mockResolvedValue({
      items: [{ value: '1', label: '华东供应商A', raw: { id: 1, name: '华东供应商A' } }],
      total: 1,
      columns: ['id', 'name'],
    });
    mocks.testById.mockResolvedValue({
      items: [{ value: '2', label: '华南供应商B', raw: { id: 2, name: '华南供应商B' } }],
      total: 1,
      columns: ['id', 'name'],
    });
  });

  it('非超级管理员进入时显示只读提示并隐藏新增、编辑、删除与试运行操作', async () => {
    useAuthStore.setState({
      permissions: ['lowcode:datasource:select'],
      user: {
        id: 'u2',
        tenantId: 't1',
        account: 'tenant_admin',
        name: '租户管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderPage(<LowCodeDataSourcesPage />);

    expect(await screen.findByText('启用供应商')).toBeInTheDocument();
    expect(screen.getByText('只读浏览模式')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新建数据源/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /试运行/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删除/ })).not.toBeInTheDocument();
    expect(screen.getByText('仅查看')).toBeInTheDocument();
  });

  it('超级管理员支持搜索、校验 @tenant_id、临时试运行与创建 SQL 数据源', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    useAuthStore.setState({
      permissions: ['*'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'superadmin',
        name: '超级管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: false,
      },
    });

    renderPage(<LowCodeDataSourcesPage />);
    expect(await screen.findByText('启用供应商')).toBeInTheDocument();

    // 关键字查询
    await user.type(screen.getByLabelText('搜索 SQL 数据源'), 'supplier');
    await user.click(screen.getByRole('button', { name: '查询' }));
    await waitFor(() => {
      expect(mocks.page).toHaveBeenCalledWith(
        expect.objectContaining({ keyword: 'supplier' }),
      );
    });

    // 打开新建抽屉
    await user.click(screen.getByRole('button', { name: /新建数据源/ }));
    expect(screen.getByText('SQL 安全白名单约束')).toBeInTheDocument();

    await user.type(screen.getByLabelText('数据源名称'), '有效部门');
    expect(screen.getByLabelText('数据源编码')).toHaveValue('yxbm');

    // 验证缺少 @tenant_id 时前端拦截
    const sqlInput = screen.getByLabelText('SQL 查询语句');
    await user.clear(sqlInput);
    await user.type(sqlInput, 'SELECT id, name FROM sys_org WHERE status = 1');
    await user.click(screen.getByRole('button', { name: '确认创建' }));
    expect(
      await screen.findByText(/必须包含 @tenant_id 租户隔离条件/),
    ).toBeInTheDocument();

    // 填入带自定义参数的合法 SQL 并提取参数 + 临时试运行
    await user.clear(sqlInput);
    await user.type(
      sqlInput,
      'SELECT id, name FROM sys_org WHERE tenant_id = @tenant_id AND org_type = @org_type',
    );
    await user.click(screen.getByRole('button', { name: /自动提取 @参数/ }));
    expect(await screen.findByText('@org_type')).toBeInTheDocument();

    await user.type(screen.getByLabelText('临时试运行参数 org_type'), 'dept');
    await user.click(screen.getByRole('button', { name: /执行试运行/ }));

    await waitFor(() => {
      expect(mocks.testAdhoc).toHaveBeenCalledWith(
        expect.objectContaining({
          params: ['org_type'],
          paramValues: { org_type: 'dept' },
        }),
      );
    });
    const adhocCells = await screen.findAllByText('华东供应商A');
    expect(adhocCells.length).toBeGreaterThanOrEqual(1);

    // 提交创建
    await user.click(screen.getByRole('button', { name: '确认创建' }));
    await waitFor(() => {
      expect(mocks.create).toHaveBeenCalledWith(
        expect.objectContaining({
          code: 'yxbm',
          name: '有效部门',
          params: ['org_type'],
        }),
      );
    });
  });

  it('超级管理员支持对已保存数据源执行试运行并删除', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    useAuthStore.setState({
      permissions: ['*'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'superadmin',
        name: '超级管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: false,
      },
    });

    renderPage(<LowCodeDataSourcesPage />);
    expect(await screen.findByText('启用供应商')).toBeInTheDocument();

    // 行内试运行弹窗
    await user.click(screen.getByRole('button', { name: '试运行 启用供应商' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('已保存试运行参数 region'), 'south');
    await user.click(within(dialog).getByRole('button', { name: /运行测试/ }));

    await waitFor(() => {
      expect(mocks.testById).toHaveBeenCalledWith('ds-100', {
        keyword: undefined,
        page: 1,
        pageSize: 20,
        params: { region: 'south' },
      });
    });
    const savedCells = await within(dialog).findAllByText('华南供应商B');
    expect(savedCells.length).toBeGreaterThanOrEqual(1);

    // 关闭试运行弹窗并触发删除确认
    await user.click(within(dialog).getByRole('button', { name: '关闭' }));
    await user.click(screen.getByRole('button', { name: '删除 启用供应商' }));
    const confirmDialog = await screen.findByRole('alertdialog');
    await user.click(within(confirmDialog).getByRole('button', { name: '确认删除' }));

    await waitFor(() => {
      expect(mocks.remove).toHaveBeenCalledWith('ds-100');
    });
  });
});
