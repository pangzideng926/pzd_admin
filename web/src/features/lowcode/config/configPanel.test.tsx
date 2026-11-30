import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { MenuClient, MenuType } from '@/shared/api/types';
import { PageStatus, type PageConfig, type PageDto } from '@/shared/lowcode';
import LowCodeConfigPage from './index';

const mocks = vi.hoisted(() => ({
  page: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  publishPreview: vi.fn(),
  publish: vi.fn(),
  menuTree: vi.fn(),
  authMe: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodePagesApi: {
    page: mocks.page,
    create: mocks.create,
    update: mocks.update,
    remove: mocks.remove,
    publishPreview: mocks.publishPreview,
    publish: mocks.publish,
  },
  lowcodeDatasourcesApi: {
    all: vi.fn().mockResolvedValue([]),
  },
  lowcodeExtensibilityApi: {
    list: vi.fn().mockResolvedValue({ handlers: [], actions: [] }),
  },
  lowcodeFieldPermMatrixApi: {
    get: vi.fn().mockResolvedValue({
      pageId: 'p-pub',
      pageCode: 'purchase_order',
      pageName: '采购订单',
      roles: [],
      groups: [],
      matrix: {},
    }),
    save: vi.fn().mockResolvedValue(undefined),
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    page: vi.fn().mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 200 }),
  },
}));

vi.mock('@/app/http', () => ({
  menuApi: {
    tree: mocks.menuTree,
  },
  authApi: {
    me: mocks.authMe,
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

  window.HTMLElement.prototype.scrollIntoView = vi.fn();
  window.getComputedStyle = ((elt: Element) => {
    void elt;
    return {
      getPropertyValue: () => '',
    } as unknown as CSSStyleDeclaration;
  }) as typeof window.getComputedStyle;
});

function renderConfigPage(ui: ReactNode) {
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

function makeSampleConfig(overrides?: Partial<PageConfig>): PageConfig {
  return {
    basic: {
      code: 'purchase_order',
      name: '采购订单',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 70 },
      description: '采购订单配置',
    },
    header: {
      columns: 2,
      groups: [{ code: 'base', title: '基础信息' }],
      fields: [
        {
          code: 'order_no',
          label: '采购单号',
          dataType: 'string',
          length: 64,
          control: 'serial',
          required: true,
          unique: true,
          default: { type: 'serial' },
          form: { group: 'base', span: 1 },
          list: { show: true, sortable: true, quickFilter: true },
        },
        {
          code: 'supplier_name',
          label: '供应商',
          dataType: 'string',
          length: 100,
          control: 'input',
          required: true,
          form: { group: 'base', span: 1 },
          list: { show: true },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '采购明细',
        minRows: 1,
        allowAdd: true,
        allowDelete: true,
        uniqueBy: ['sku'],
        fields: [
          {
            code: 'sku',
            label: '物料编码',
            dataType: 'string',
            length: 64,
            control: 'input',
            required: true,
            list: { show: true },
          },
        ],
      },
    ],
    actions: {
      builtin: {
        add: true,
        edit: true,
        delete: true,
        export: true,
        print: true,
        confirm: true,
        audit: true,
      },
      custom: [],
    },
    prints: [],
    rules: [],
    menu: {
      parentId: '10',
      icon: 'TableOutlined',
      sort: 10,
      client: 'Web',
    },
    ...overrides,
  };
}

describe('LowCodeConfigPage', () => {
  const draftPage: PageDto = {
    id: 'p-draft',
    code: 'customer_info',
    name: '客户档案',
    status: PageStatus.Draft,
    publishedVersion: 0,
    draftJson: JSON.stringify(
      makeSampleConfig({
        basic: {
          code: 'customer_info',
          name: '客户档案',
          layout: 'single',
          audit: 'none',
          openMode: 'drawer',
          drawer: { placement: 'right', size: 60 },
        },
        details: [],
      }),
    ),
  };

  const publishedPage: PageDto = {
    id: 'p-pub',
    code: 'purchase_order',
    name: '采购订单',
    status: PageStatus.Published,
    publishedVersion: 2,
    draftJson: JSON.stringify(makeSampleConfig()),
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lowcode:page:select',
        'lowcode:page:create',
        'lowcode:page:update',
        'lowcode:page:delete',
        'lowcode:page:other',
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

    mocks.page.mockResolvedValue({
      items: [draftPage, publishedPage],
      total: 2,
      page: 1,
      pageSize: 100,
    });

    mocks.menuTree.mockResolvedValue([
      {
        id: '10',
        type: MenuType.Directory,
        title: '低代码平台',
        path: '/lc',
        sort: 20,
        visible: true,
        client: MenuClient.Web,
      },
    ]);

    mocks.create.mockImplementation(async ({ config }: { config: PageConfig }) => ({
      id: 'p-new',
      code: config.basic.code,
      name: config.basic.name,
      status: PageStatus.Draft,
      publishedVersion: 0,
      draftJson: JSON.stringify(config),
    }));

    mocks.update.mockImplementation(
      async (id: string, { config }: { config: PageConfig }) => ({
        id,
        code: config.basic.code,
        name: config.basic.name,
        status: id === 'p-pub' ? PageStatus.Published : PageStatus.Draft,
        publishedVersion: id === 'p-pub' ? 2 : 0,
        draftJson: JSON.stringify(config),
      }),
    );
  });

  it('filters pages, creates a new page with auto-suggested field code, and saves draft', async () => {
    const user = userEvent.setup();
    renderConfigPage(<LowCodeConfigPage />);

    expect(await screen.findByText('客户档案')).toBeInTheDocument();
    expect(screen.getByText('采购订单')).toBeInTheDocument();

    // 搜索过滤触发查询
    const searchInput = screen.getByLabelText('搜索页面');
    await user.type(searchInput, 'purchase');
    await waitFor(() => {
      expect(mocks.page).toHaveBeenCalledWith(
        expect.objectContaining({ keyword: 'purchase' }),
      );
    });

    // 点击新建页面
    await user.click(screen.getByRole('button', { name: /新建页面/ }));
    const nameInput = screen.getByLabelText('页面名称');
    await user.type(nameInput, '销售出库');
    expect(screen.getByLabelText('页面编码')).toHaveValue('xsck');

    // 切换到单头 Tab，输入字段名称添加字段并验证 suggestFieldCode 自动建议编码
    await user.click(screen.getByRole('tab', { name: /单头 \(1\)/ }));
    await user.type(screen.getByLabelText('新增单头字段名称'), '物料名称');
    await user.click(screen.getByRole('button', { name: /添加字段/ }));

    expect(screen.getByRole('tab', { name: /单头 \(2\)/ })).toBeInTheDocument();
    expect(screen.getByLabelText('字段编码')).toHaveValue('wlmc');

    // 编辑属性面板的 表单 与 列表 分组
    await user.click(screen.getByRole('tab', { name: '表单' }));
    expect(screen.getByLabelText('栅格列跨度')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: '列表' }));
    expect(screen.getByLabelText('汇总方式')).toBeInTheDocument();

    // 切换到菜单与权限 Tab，检查只读权限码生成（9 动作）
    await user.click(screen.getByRole('tab', { name: '菜单与权限' }));
    expect(screen.getByText('lc:xsck:select')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:create')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:update')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:delete')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:import')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:export')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:audit')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:unaudit')).toBeInTheDocument();
    expect(screen.getByText('lc:xsck:other')).toBeInTheDocument();

    // 校验已实现的操作与规则 Tab
    await user.click(screen.getByRole('tab', { name: /操作 \(0\)/ }));
    expect(screen.getByText('内置标准操作')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /校验规则 \(0\)/ }));
    expect(screen.getByText('规则列表 (0)')).toBeInTheDocument();

    // 保存草稿
    await user.click(screen.getByRole('button', { name: /保存草稿/ }));
    await waitFor(() => {
      expect(mocks.create).toHaveBeenCalledWith(
        expect.objectContaining({
          config: expect.objectContaining({
            basic: expect.objectContaining({
              code: 'xsck',
              name: '销售出库',
            }),
          }),
        }),
      );
    });
  });

  it('locks code on published page, handles destructive publish preview confirmation, and refreshes authApi.me()', async () => {
    const user = userEvent.setup();
    renderConfigPage(<LowCodeConfigPage />);

    expect(await screen.findByText('采购订单')).toBeInTheDocument();
    await user.click(screen.getByText('采购订单'));

    // 已发布页面编码只读且展示明细数量 Tab
    const codeInput = screen.getByLabelText('页面编码');
    expect(codeInput).toBeDisabled();
    expect(screen.getByRole('tab', { name: /单头 \(2\)/ })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /单身 \(1\)/ })).toBeInTheDocument();

    // 预览有损变更 -> 二次确认 -> 发布并刷新 authApi.me()
    mocks.publishPreview.mockResolvedValue({
      hasDestructiveChanges: true,
      changes: [
        {
          tableCode: 'purchase_order',
          tableName: '采购订单',
          physicalName: 'lc_purchase_order',
          columnCode: 'remark',
          columnName: '备注',
          changeType: 'DropColumn',
          isDestructive: true,
          description: '停用字段 remark',
        },
      ],
    });

    mocks.publish.mockResolvedValue({
      ...publishedPage,
      publishedVersion: 3,
    });

    mocks.authMe.mockResolvedValue({
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: ['lowcode:page:select', 'lc:purchase_order:select'],
    });

    await user.click(screen.getByRole('button', { name: /^发布$/ }));

    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('停用字段 remark')).toBeInTheDocument();
    expect(within(dialog).getByText('有损变更')).toBeInTheDocument();

    // 第一步：点击进入二次确认
    await user.click(
      within(dialog).getByRole('button', { name: /下一步：确认有损变更/ }),
    );
    const confirmBtn = within(dialog).getByRole('button', {
      name: /确认执行有损发布/,
    });
    expect(confirmBtn).toBeDisabled();

    // 勾选知晓风险后提交
    await user.click(
      within(dialog).getByRole('checkbox', {
        name: /我已知晓有损变更风险/,
      }),
    );
    expect(confirmBtn).toBeEnabled();
    await user.click(confirmBtn);

    await waitFor(() => {
      expect(mocks.publish).toHaveBeenCalledWith('p-pub', {
        confirmDestructive: true,
      });
    });
    await waitFor(() => {
      expect(mocks.authMe).toHaveBeenCalledTimes(1);
    });
    expect(useAuthStore.getState().permissions).toContain('lc:purchase_order:select');
  });
});
