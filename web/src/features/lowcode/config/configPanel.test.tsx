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
  systemSourcesList: vi.fn(),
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
  lowcodeSystemSourcesApi: {
    list: mocks.systemSourcesList,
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
    actions: [
      {
        code: 'new',
        label: '新增',
        sort: 1,
        scope: 'toolbar',
        handler: 'builtin.new',
        permission: 'create',
        enabled: true,
      },
      {
        code: 'edit',
        label: '编辑',
        sort: 2,
        scope: 'row',
        handler: 'builtin.edit',
        permission: 'update',
        enabled: true,
      },
      {
        code: 'view',
        label: '查看',
        sort: 3,
        scope: 'row',
        handler: 'builtin.view',
        permission: 'select',
        enabled: true,
      },
      {
        code: 'delete',
        label: '删除',
        sort: 4,
        scope: 'batch',
        handler: 'builtin.delete',
        permission: 'delete',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'confirm',
        label: '确认',
        sort: 5,
        scope: 'batch',
        handler: 'builtin.flow.confirm',
        permission: 'audit',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'audit',
        label: '审核',
        sort: 6,
        scope: 'batch',
        handler: 'builtin.flow.audit',
        permission: 'audit',
        enabled: true,
        blockedWhenHeld: true,
      },
    ],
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

    mocks.systemSourcesList.mockResolvedValue([
      {
        code: 'demo_order',
        name: '示例销售订单',
        category: 'business',
        auditMode: 'confirmAudit',
        headerTable: 'sys_demo_order',
        detailTables: [
          {
            code: 'lines',
            title: '订单明细',
            physicalTable: 'sys_demo_order_line',
            fields: [
              {
                code: 'item_name',
                label: '品名',
                dataType: 'string',
                length: 120,
                control: 'input',
                editable: true,
                required: true,
                unique: false,
                filterable: false,
                sortable: false,
              },
              {
                code: 'qty',
                label: '数量',
                dataType: 'decimal',
                precision: 18,
                scale: 4,
                control: 'decimal',
                editable: true,
                required: true,
                unique: false,
                filterable: false,
                sortable: false,
              },
            ],
          },
        ],
        headerFields: [
          {
            code: 'order_no',
            label: '订单号',
            dataType: 'string',
            length: 64,
            control: 'serial',
            editable: true,
            required: true,
            unique: true,
            filterable: true,
            sortable: true,
          },
          {
            code: 'customer_name',
            label: '客户名称',
            dataType: 'string',
            length: 120,
            control: 'input',
            editable: true,
            required: true,
            unique: false,
            filterable: true,
            sortable: true,
          },
        ],
        detailFieldsByTable: {
          lines: [
            {
              code: 'item_name',
              label: '品名',
              dataType: 'string',
              length: 120,
              control: 'input',
              editable: true,
              required: true,
              unique: false,
              filterable: false,
              sortable: false,
            },
            {
              code: 'qty',
              label: '数量',
              dataType: 'decimal',
              precision: 18,
              scale: 4,
              control: 'decimal',
              editable: true,
              required: true,
              unique: false,
              filterable: false,
              sortable: false,
            },
          ],
        },
        allowedActions: [
          'builtin.new',
          'builtin.edit',
          'builtin.view',
          'builtin.delete',
          'builtin.flow.confirm',
          'builtin.flow.audit',
        ],
        statusFields: ['doc_status'],
        filterableFields: ['order_no', 'customer_name'],
        sortableFields: ['order_no'],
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
    const user = userEvent.setup({ delay: null, skipHover: true });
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

    // 校验 WP3 基本信息新字段：autoAudit 绑定参数 + 添加自定义业务状态
    await user.click(screen.getByLabelText('保存即审核'));
    await user.click(await screen.findByText('绑定系统参数 ({ param })'));
    await user.type(screen.getByLabelText('自动审核参数键'), 'so.auto_audit');

    await user.click(screen.getByRole('button', { name: /添加业务状态/ }));
    expect(screen.getByLabelText('状态名称')).toHaveValue('业务状态1');
    expect(screen.getByLabelText('状态编码')).toHaveValue('biz_status');

    // 切换到单头 Tab，输入字段名称添加字段并验证 suggestFieldCode 自动建议编码、数量槽与只读配置
    await user.click(screen.getByRole('tab', { name: /单头 \(1\)/ }));
    await user.type(screen.getByLabelText('新增单头字段名称'), '物料名称');
    await user.click(screen.getByRole('button', { name: /添加字段/ }));

    expect(screen.getByRole('tab', { name: /单头 \(2\)/ })).toBeInTheDocument();
    expect(screen.getByLabelText('字段编码')).toHaveValue('wlmc');
    await user.type(screen.getByLabelText('数量槽'), 'plan');

    // 编辑属性面板的 表单 与 列表 分组
    await user.click(screen.getByRole('tab', { name: '表单' }));
    expect(screen.getByLabelText('栅格列跨度')).toBeInTheDocument();
    const readonlySwitch = screen.getByRole('switch', { name: '配置只读' });
    await user.click(readonlySwitch);
    expect(readonlySwitch).toBeChecked();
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
    await user.click(screen.getByRole('tab', { name: /操作 \(9\)/ }));
    expect(screen.getByText('统一页面操作 (9)')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /校验规则 \(0\)/ }));
    expect(screen.getByText('规则列表 (0)')).toBeInTheDocument();

    // 保存草稿，验证携带 WP3 category / storage / autoAudit / statusFields 与 PageAction[]
    await user.click(screen.getByRole('button', { name: /保存草稿/ }));
    await waitFor(() => {
      expect(mocks.create).toHaveBeenCalledWith(
        expect.objectContaining({
          config: expect.objectContaining({
            basic: expect.objectContaining({
              code: 'xsck',
              name: '销售出库',
              category: 'business',
              storage: 'auto',
              autoAudit: { param: 'so.auto_audit' },
            }),
            statusFields: expect.arrayContaining([
              expect.objectContaining({ code: 'biz_status' }),
            ]),
            actions: expect.arrayContaining([
              expect.objectContaining({ code: 'new', handler: 'builtin.new' }),
              expect.objectContaining({ code: 'hold', handler: 'builtin.hold' }),
            ]),
          }),
        }),
      );
    });
  });

  it('locks code on published page, handles destructive publish preview confirmation, and refreshes authApi.me()', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfigPage(<LowCodeConfigPage />);

    expect(await screen.findByText('采购订单')).toBeInTheDocument();
    await user.click(screen.getByText('采购订单'));

    // 已发布页面编码与存储方式只读且展示明细数量 Tab
    const codeInput = screen.getByLabelText('页面编码');
    expect(codeInput).toBeDisabled();
    expect(screen.getByLabelText('存储方式')).toBeDisabled();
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

  it('supports system source binding, locks system fields, marks ext_ columns, and configures detail kind/blankRow', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfigPage(<LowCodeConfigPage />);

    expect(await screen.findByText('采购订单')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /新建页面/ }));
    await user.type(screen.getByLabelText('页面名称'), '系统销售订单');

    // 切换存储方式为 system 并选择 demo_order
    await user.click(screen.getByLabelText('存储方式'));
    await user.click(await screen.findByText('绑定系统表 (system)'));

    const sysSourceTrigger = await screen.findByLabelText('系统数据源');
    await user.click(sysSourceTrigger);
    await user.click(
      await screen.findByText('示例销售订单 (demo_order · sys_demo_order)'),
    );

    // 验证自动带出单头与单身字段及主从布局
    expect(screen.getByRole('tab', { name: /单头 \(2\)/ })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /单身 \(1\)/ })).toBeInTheDocument();

    // 进入单头 Tab 验证系统字段锁定与扩展列 ext_ 标识
    await user.click(screen.getByRole('tab', { name: /单头 \(2\)/ }));
    expect(screen.getAllByText('系统字段').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByLabelText('字段编码')).toBeDisabled();
    expect(screen.getByLabelText('数据类型')).toBeDisabled();
    expect(screen.getByLabelText('最大长度')).toBeDisabled();
    expect(screen.getByRole('switch', { name: '必填' })).toBeDisabled();

    // 新增扩展字段
    await user.type(screen.getByLabelText('新增单头字段名称'), '紧急程度');
    await user.click(screen.getByRole('button', { name: /添加字段/ }));
    expect(screen.getAllByText('扩展列 (ext_)').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByLabelText('物理列名')).toHaveValue('ext_jjcd');

    // 进入单身 Tab 配置明细表类型与默认空行开关
    await user.click(screen.getByRole('tab', { name: /单身 \(1\)/ }));
    const blankRowSwitch = screen.getByRole('switch', { name: '默认保留空行' });
    expect(blankRowSwitch).toBeChecked();
    await user.click(blankRowSwitch);
    expect(blankRowSwitch).not.toBeChecked();

    await user.click(screen.getByLabelText('明细表类型'));
    await user.click(await screen.findByText('执行记录表 (record)'));

    // 保存草稿并校验提交结果
    await user.click(screen.getByRole('button', { name: /保存草稿/ }));
    await waitFor(() => {
      expect(mocks.create).toHaveBeenCalledWith(
        expect.objectContaining({
          config: expect.objectContaining({
            basic: expect.objectContaining({
              storage: 'system',
              systemSource: 'demo_order',
            }),
            details: expect.arrayContaining([
              expect.objectContaining({
                code: 'lines',
                kind: 'record',
                blankRow: false,
              }),
            ]),
          }),
        }),
      );
    });
  });

  it('locks system page key fields/deletes and requires preview before publish', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const sysConfig: PageConfig = makeSampleConfig({
      basic: {
        code: 'sys_demo_order',
        name: '系统示例订单',
        category: 'business',
        storage: 'system',
        systemSource: 'demo_order',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        groups: [],
        fields: [
          {
            code: 'order_no',
            label: '订单号',
            dataType: 'string',
            length: 64,
            control: 'serial',
            required: true,
          },
          {
            code: 'customer_name',
            label: '客户名称',
            dataType: 'string',
            length: 120,
            control: 'input',
            required: true,
          },
        ],
      },
      details: [
        {
          code: 'lines',
          title: '订单明细',
          kind: 'edit',
          blankRow: true,
          allowAdd: true,
          allowDelete: true,
          fields: [
            {
              code: 'item_name',
              label: '品名',
              dataType: 'string',
              length: 120,
              control: 'input',
              required: true,
            },
            {
              code: 'qty',
              label: '数量',
              dataType: 'decimal',
              precision: 18,
              scale: 4,
              control: 'decimal',
              required: true,
            },
          ],
        },
      ],
      actions: [
        {
          code: 'view',
          label: '查看',
          sort: 1,
          scope: 'row',
          handler: 'builtin.view',
          permission: 'select',
          enabled: true,
        },
      ],
    });
    const sysPage: PageDto = {
      id: 'p-sys',
      code: 'sys_demo_order',
      name: '系统示例订单',
      category: 'business',
      storage: 'system',
      systemSource: 'demo_order',
      status: PageStatus.Draft,
      publishedVersion: 0,
      draftJson: JSON.stringify(sysConfig),
      config: sysConfig,
    };

    mocks.page.mockResolvedValue({
      items: [draftPage, sysPage],
      total: 2,
      page: 1,
      pageSize: 100,
    });
    mocks.update.mockResolvedValue(sysPage);
    mocks.publishPreview.mockResolvedValue({
      pageId: 'p-sys',
      targetVersion: 1,
      hasDestructiveChanges: false,
      changes: [],
    });
    mocks.publish.mockResolvedValue({
      ...sysPage,
      status: PageStatus.Published,
      publishedVersion: 1,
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
      permissions: [
        'lowcode:page:select',
        'lowcode:page:create',
        'lowcode:page:update',
        'lowcode:page:delete',
        'lowcode:page:other',
      ],
    });

    renderConfigPage(<LowCodeConfigPage />);

    const sysBtn = await screen.findByText('系统示例订单');
    await user.click(sysBtn);

    // 删除系统页按钮禁用，基础关键项锁定
    expect(screen.getByRole('button', { name: '删除' })).toBeDisabled();
    expect(screen.getByLabelText('页面编码')).toBeDisabled();
    expect(screen.getByLabelText('单据身份')).toBeDisabled();
    expect(screen.getByLabelText('存储方式')).toBeDisabled();
    expect(await screen.findByLabelText('系统数据源')).toBeDisabled();
    expect(screen.getByLabelText('布局模式')).toBeDisabled();
    expect(screen.getByLabelText('审核模式')).toBeDisabled();

    // 必填单头字段、系统明细表、必填明细字段删除按钮均禁用
    await user.click(screen.getByRole('tab', { name: /单头 \(2\)/ }));
    expect(screen.getByRole('button', { name: '删除单头字段 订单号' })).toBeDisabled();

    await user.click(screen.getByRole('tab', { name: /单身 \(1\)/ }));
    expect(screen.getByRole('button', { name: '删除明细表 订单明细' })).toBeDisabled();
    expect(screen.getByRole('button', { name: '删除明细字段 品名' })).toBeDisabled();

    // 未预览直接点发布 -> 跳转“预览”页签且不打开弹窗
    await user.click(screen.getByRole('button', { name: /^发布$/ }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /^预览$/ })).toHaveAttribute('aria-selected', 'true');

    // 已在预览页签后点击发布 -> 允许打开发布弹窗并完成发布
    await user.click(screen.getByRole('button', { name: /^发布$/ }));
    const dialog = await screen.findByRole('dialog');
    const confirmPublishBtn = await within(dialog).findByRole('button', {
      name: /确认发布/,
    });
    expect(confirmPublishBtn).toBeEnabled();
    await user.click(confirmPublishBtn);
    await waitFor(() => {
      expect(mocks.publish).toHaveBeenCalledWith('p-sys', {
        confirmDestructive: false,
      });
    });

    // 修改配置后预览标记失效，需重新预览才能再次发布
    await user.click(screen.getByRole('tab', { name: /单头 \(2\)/ }));
    await user.type(screen.getByLabelText('新增单头字段名称'), '备注扩展');
    await user.click(screen.getByRole('button', { name: /添加字段/ }));

    await user.click(screen.getByRole('button', { name: /^发布$/ }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /^预览$/ })).toHaveAttribute('aria-selected', 'true');
  });

  it('locks all optional system fields against deletion and renders field-level configChanges in publish dialog', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });

    mocks.systemSourcesList.mockResolvedValue([
      {
        code: 'oth_in_src',
        name: '其他入库单数据源',
        category: 'business',
        auditMode: 'confirmAudit',
        headerTable: 'wh_oth_in',
        detailTables: [
          {
            code: 'lines',
            title: '入库明细',
            physicalTable: 'wh_oth_in_line',
            fields: [
              {
                code: 'material_id',
                label: '物料',
                dataType: 'int',
                control: 'lookup',
                editable: true,
                required: true,
                unique: false,
                filterable: false,
                sortable: false,
              },
              {
                code: 'lot_no',
                label: '批次号',
                dataType: 'string',
                length: 64,
                control: 'input',
                editable: true,
                required: false,
                unique: false,
                filterable: true,
                sortable: false,
              },
            ],
          },
        ],
        headerFields: [
          {
            code: 'doc_no',
            label: '单据编号',
            dataType: 'string',
            length: 64,
            control: 'serial',
            editable: true,
            required: true,
            unique: true,
            filterable: true,
            sortable: true,
          },
          {
            code: 'warehouse_id',
            label: '仓库',
            dataType: 'int',
            control: 'lookup',
            editable: true,
            required: false,
            unique: false,
            filterable: true,
            sortable: false,
          },
        ],
        detailFieldsByTable: {
          lines: [
            {
              code: 'material_id',
              label: '物料',
              dataType: 'int',
              control: 'lookup',
              editable: true,
              required: true,
              unique: false,
              filterable: false,
              sortable: false,
            },
            {
              code: 'lot_no',
              label: '批次号',
              dataType: 'string',
              length: 64,
              control: 'input',
              editable: true,
              required: false,
              unique: false,
              filterable: true,
              sortable: false,
            },
          ],
        },
        allowedActions: ['builtin.new', 'builtin.edit', 'builtin.view'],
        statusFields: ['doc_status'],
        filterableFields: ['doc_no', 'warehouse_id'],
        sortableFields: ['doc_no'],
      },
    ]);

    const othInConfig: PageConfig = makeSampleConfig({
      basic: {
        code: 'oth_in',
        name: '其他入库单',
        category: 'business',
        storage: 'system',
        systemSource: 'oth_in_src',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        groups: [],
        fields: [
          {
            code: 'doc_no',
            label: '单据编号',
            dataType: 'string',
            length: 64,
            control: 'serial',
            required: true,
          },
          {
            code: 'warehouse_id',
            label: '仓库',
            dataType: 'int',
            control: 'lookup',
            required: false,
            source: { type: 'page', pageCode: 'md_warehouse', valueField: 'id', labelField: 'name' },
          },
          {
            code: 'ext_tag',
            label: '扩展标签',
            dataType: 'string',
            length: 64,
            control: 'input',
            required: false,
          },
        ],
      },
      details: [
        {
          code: 'lines',
          title: '入库明细',
          kind: 'edit',
          blankRow: true,
          allowAdd: true,
          allowDelete: true,
          fields: [
            {
              code: 'material_id',
              label: '物料',
              dataType: 'int',
              control: 'lookup',
              required: true,
              source: { type: 'page', pageCode: 'md_material', valueField: 'id', labelField: 'name' },
            },
            {
              code: 'lot_no',
              label: '批次号',
              dataType: 'string',
              length: 64,
              control: 'input',
              required: false,
            },
          ],
        },
      ],
      actions: [
        {
          code: 'view',
          label: '查看',
          sort: 1,
          scope: 'row',
          handler: 'builtin.view',
          permission: 'select',
          enabled: true,
        },
      ],
    });

    const othInPage: PageDto = {
      id: 'p-oth-in',
      code: 'oth_in',
      name: '其他入库单',
      category: 'business',
      storage: 'system',
      systemSource: 'oth_in_src',
      status: PageStatus.Published,
      publishedVersion: 1,
      draftJson: JSON.stringify(othInConfig),
      config: othInConfig,
    };

    mocks.page.mockResolvedValue({
      items: [othInPage],
      total: 1,
      page: 1,
      pageSize: 100,
    });
    mocks.publishPreview.mockResolvedValue({
      hasDestructiveChanges: false,
      changes: [],
      hasConfigChanges: true,
      configChanges: [
        {
          scope: 'header',
          targetCode: 'warehouse_id',
          targetLabel: '入库仓库',
          changeType: 'Modify',
          fieldLabel: '标签',
          before: '仓库',
          after: '入库仓库',
          description: "单头字段 'warehouse_id' 标签：'仓库' → '入库仓库'",
        },
      ],
    });

    renderConfigPage(<LowCodeConfigPage />);
    await user.click(await screen.findByText('其他入库单'));

    // 顶部展示系统内置页面锁定说明横幅
    expect(
      screen.getByText(/关键基础配置、系统明细表及全部系统字段已锁定不可删除/),
    ).toBeInTheDocument();

    // 单头非必填系统字段 warehouse_id 删除按钮必须禁用且有锁定提示；扩展字段仍可删除
    await user.click(screen.getByRole('tab', { name: /单头 \(3\)/ }));
    const deleteWarehouseBtn = await screen.findByRole('button', {
      name: '删除单头字段 仓库',
    });
    expect(deleteWarehouseBtn).toBeDisabled();
    expect(deleteWarehouseBtn).toHaveAttribute('title', '系统内置字段已锁定，不可删除');

    const deleteExtBtn = screen.getByRole('button', {
      name: '删除单头字段 扩展标签',
    });
    expect(deleteExtBtn).toBeEnabled();

    // 单身非必填系统字段 lot_no 删除按钮同样禁用
    await user.click(screen.getByRole('tab', { name: /单身 \(1\)/ }));
    const deleteLotBtn = await screen.findByRole('button', {
      name: '删除明细字段 批次号',
    });
    expect(deleteLotBtn).toBeDisabled();
    expect(deleteLotBtn).toHaveAttribute('title', '系统内置字段已锁定，不可删除');

    // 预览后打开发布弹窗：应展示配置/字段级变更，不误报无任何变更
    await user.click(screen.getByRole('tab', { name: /^预览$/ }));
    await user.click(screen.getByRole('button', { name: /^发布$/ }));

    const dialog = await screen.findByRole('dialog');
    expect(
      await within(dialog).findByText('配置/字段级变更（1 项）'),
    ).toBeInTheDocument();
    expect(
      within(dialog).getByText("单头字段 'warehouse_id' 标签：'仓库' → '入库仓库'"),
    ).toBeInTheDocument();
  });
});
