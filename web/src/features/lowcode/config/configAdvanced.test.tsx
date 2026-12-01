import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { MenuClient, MenuType } from '@/shared/api/types';
import { convertLegacyActionsToPageActions, PageStatus, type PageConfig, type PageDto } from '@/shared/lowcode';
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
  dsAll: vi.fn(),
  extList: vi.fn(),
  systemSourcesList: vi.fn(),
  permMatrixGet: vi.fn(),
  permMatrixSave: vi.fn(),
  printPage: vi.fn(),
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
    all: mocks.dsAll,
  },
  lowcodeExtensibilityApi: {
    list: mocks.extList,
  },
  lowcodeSystemSourcesApi: {
    list: mocks.systemSourcesList,
  },
  lowcodeFieldPermMatrixApi: {
    get: mocks.permMatrixGet,
    save: mocks.permMatrixSave,
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    page: mocks.printPage,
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

function renderConfig(ui: ReactNode) {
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

function makeOrderConfig(): PageConfig {
  return {
    basic: {
      code: 'purchase_order',
      name: '采购订单',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'tab',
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
          default: { type: 'serial' },
          list: { show: true },
        },
        {
          code: 'supplier_id',
          label: '供应商',
          dataType: 'string',
          length: 64,
          control: 'select',
          source: { type: 'sql', datasourceCode: '' },
          list: { show: true },
        },
        {
          code: 'total_amount',
          label: '总金额',
          dataType: 'decimal',
          precision: 18,
          scale: 2,
          control: 'money',
          list: { show: true, summary: 'sum' },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '采购明细',
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'qty',
            label: '数量',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
            control: 'decimal',
          },
          {
            code: 'price',
            label: '单价',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
            control: 'money',
          },
          {
            code: 'amount',
            label: '金额',
            dataType: 'decimal',
            precision: 18,
            scale: 2,
            control: 'money',
          },
        ],
      },
    ],
    actions: convertLegacyActionsToPageActions(
      {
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
      'confirmAudit',
    ),
    prints: [],
    rules: [
      {
        id: 'calc_line_amount',
        type: 'compute',
        scope: { detail: 'items' },
        target: 'amount',
        logic: { '*': [{ var: 'qty' }, { var: 'price' }] },
      },
      {
        id: 'calc_total_amount',
        type: 'compute',
        scope: 'header',
        target: 'total_amount',
        logic: { sum: 'items.amount' },
      },
    ],
    menu: {
      parentId: '10',
      icon: 'TableOutlined',
      sort: 10,
      client: 'Web',
    },
  };
}

describe('LowCodeConfigPage Tabs 4-8 高级配置', () => {
  const poPage: PageDto = {
    id: 'p-po',
    code: 'purchase_order',
    name: '采购订单',
    status: PageStatus.Published,
    publishedVersion: 1,
    draftJson: JSON.stringify(makeOrderConfig()),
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
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    mocks.page.mockResolvedValue({
      items: [poPage],
      total: 1,
      page: 1,
      pageSize: 100,
    });

    mocks.menuTree.mockResolvedValue([
      {
        id: '10',
        type: MenuType.Directory,
        title: '低代码平台',
        path: '/lc',
        sort: 10,
        visible: true,
        client: MenuClient.Web,
      },
    ]);

    mocks.extList.mockResolvedValue({
      handlers: [{ pageCode: 'purchase_order', description: '采购订单生命周期处理器' }],
      actions: [
        {
          code: 'recalculate',
          label: '重算金额',
          pageCode: '*',
          description: '重算当前单据明细与总金额',
        },
        {
          code: 'mark_urgent',
          label: '标记加急',
          pageCode: '*',
          description: '标记订单为加急处理',
        },
      ],
    });

    mocks.systemSourcesList.mockResolvedValue([
      {
        code: 'demo_order',
        name: '示例销售订单',
        category: 'business',
        auditMode: 'confirmAudit',
        headerTable: 'sys_demo_order',
        detailTables: [],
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
        ],
        detailFieldsByTable: {},
        allowedActions: ['builtin.new', 'builtin.view'],
        statusFields: ['doc_status'],
        filterableFields: ['order_no'],
        sortableFields: ['order_no'],
      },
    ]);

    mocks.printPage.mockResolvedValue({
      items: [
        {
          id: 'tpl-1',
          code: 'po_default',
          name: '采购订单标准模板',
          paperType: 'A4',
          width: 210,
          height: 297,
          orientation: 'portrait',
          templateJson: '{}',
          lowCodeFormId: 'p-po',
          status: 1,
        },
        {
          id: 'tpl-2',
          code: 'po_compact',
          name: '采购订单简洁模板',
          paperType: 'A5',
          width: 148,
          height: 210,
          orientation: 'landscape',
          templateJson: '{}',
          status: 1,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 200,
    });

    mocks.dsAll.mockResolvedValue([
      {
        id: 'ds-1',
        code: 'active_suppliers',
        name: '启用供应商列表',
        sqlText: 'SELECT id, name FROM lc_supplier WHERE tenant_id = @tenant_id AND region = @region',
        params: ['region'],
        valueField: 'id',
        labelField: 'name',
        maxRows: 100,
      },
    ]);

    mocks.permMatrixGet.mockResolvedValue({
      pageId: 'p-po',
      pageCode: 'purchase_order',
      pageName: '采购订单',
      roles: [
        { roleId: 'r-buyer', roleCode: 'buyer', roleName: '采购员' },
        { roleId: 'r-viewer', roleCode: 'viewer', roleName: '财务审计' },
      ],
      groups: [
        {
          tableCode: 'purchase_order',
          tableName: '采购订单',
          role: 1,
          fields: [
            {
              fieldPath: 'header.order_no',
              code: 'order_no',
              label: '订单号',
              dataType: 'string',
              mode: 'Editable',
            },
            {
              fieldPath: 'header.total_amount',
              code: 'total_amount',
              label: '总金额',
              dataType: 'decimal',
              mode: 'Editable',
            },
          ],
        },
      ],
      matrix: {
        'r-buyer': {
          'header.order_no': 'Editable',
          'header.total_amount': 'ReadOnly',
        },
        'r-viewer': {
          'header.order_no': 'ReadOnly',
          'header.total_amount': 'Hidden',
        },
      },
    });
    mocks.permMatrixSave.mockResolvedValue(undefined);
  });

  it('按规格顺序展示全部 9 个主 Tab 并支持 SQL 数据源下拉选择', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));

    const mainTabList = screen.getAllByRole('tablist')[0];
    const tabs = within(mainTabList).getAllByRole('tab');
    const tabLabels = tabs.map((t) => t.textContent?.trim());
    expect(tabLabels).toEqual([
      '基本信息',
      '单头 (3)',
      '单身 (1)',
      '操作 (16)',
      '打印 (0)',
      '校验规则 (2)',
      '流转',
      '菜单与权限',
      '预览',
    ]);

    // 进入单头，选择供应商 SQL 字段并从平台数据源下拉中选择
    await user.click(screen.getByRole('tab', { name: '单头 (3)' }));
    await user.click(screen.getByText('供应商'));

    const dsTrigger = await screen.findByLabelText('SQL 数据源');
    await user.click(dsTrigger);
    await user.click(await screen.findByText('启用供应商列表 (active_suppliers)'));

    expect(await screen.findByText('@region')).toBeInTheDocument();
  });

  it('支持 Tab 4 统一 PageAction[] 配置：审核依赖提示、插件/下推动作与独立权限', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));
    await user.click(screen.getByRole('tab', { name: /操作 \(16\)/ }));

    expect(
      screen.getByText(/purchase_order · 采购订单生命周期处理器/),
    ).toBeInTheDocument();

    // 添加自定义操作并从 /lc/extensibility 下拉选择 handler
    await user.type(screen.getByLabelText('新增自定义操作名称'), '重算金额');
    await user.click(screen.getByRole('button', { name: /添加操作/ }));

    expect(screen.getByRole('tab', { name: /操作 \(17\)/ })).toBeInTheDocument();
    const handlerSelect = screen.getByLabelText('后端动作处理器');
    await user.click(handlerSelect);
    await user.click(
      await screen.findByText('插件 · 标记加急 (plugin.mark_urgent · 全局)'),
    );

    // 默认未开启独立授权，只读权限预览不生成 action:*；开启独立授权后提示并生成独立权限码
    const actionCode = (
      screen.getByLabelText('自定义操作编码') as HTMLInputElement
    ).value;
    expect(actionCode).toBeTruthy();

    await user.click(screen.getByRole('tab', { name: '菜单与权限' }));
    expect(
      screen.queryByText(`lc:purchase_order:action:${actionCode}`),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /操作 \(17\)/ }));
    await user.click(screen.getByText('重算金额'));
    const standaloneSwitch = screen.getByRole('switch', { name: '独立授权' });
    expect(standaloneSwitch).not.toBeChecked();
    await user.click(standaloneSwitch);
    expect(standaloneSwitch).toBeChecked();
    expect(
      screen.getByText(new RegExp(`lc:purchase_order:action:${actionCode}`)),
    ).toBeInTheDocument();

    // 添加 convert 下推操作并填写目标页面编码
    await user.click(screen.getByRole('button', { name: /\+ convert 下推/ }));
    expect(screen.getByRole('tab', { name: /操作 \(18\)/ })).toBeInTheDocument();
    await user.type(screen.getByLabelText('目标页面编码'), 'inbound_order');

    await user.click(screen.getByRole('tab', { name: '菜单与权限' }));
    expect(
      screen.getByText(`lc:purchase_order:action:${actionCode}`),
    ).toBeInTheDocument();

    // 切换到无审核模式后，流转操作禁用并显示依赖提示
    await user.click(screen.getByRole('tab', { name: '基本信息' }));
    await user.click(screen.getByLabelText('审核模式'));
    await user.click(await screen.findByText('无审核流程 (none)'));

    await user.click(screen.getByRole('tab', { name: /操作 \(18\)/ }));
    expect(screen.getByText('“确认”与“审核”等流转动作依赖审核模式')).toBeInTheDocument();
    await user.click(screen.getByText('确认'));
    expect(screen.getByRole('switch', { name: '启用操作' })).toBeDisabled();
  });

  it('支持 Tab 5 打印绑定与唯一默认模板切换', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));
    await user.click(screen.getByRole('tab', { name: /打印 \(0\)/ }));

    expect(await screen.findByText('采购订单标准模板')).toBeInTheDocument();
    const bindButtons = screen.getAllByRole('button', { name: /绑定/ });
    await user.click(bindButtons[0]);
    expect(screen.getByRole('tab', { name: /打印 \(1\)/ })).toBeInTheDocument();
    expect(screen.getByText('默认模板')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /绑定/ }));
    expect(screen.getByRole('tab', { name: /打印 \(2\)/ })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /设为默认/ }));
    expect(screen.getAllByText('默认模板')).toHaveLength(1);
  });

  it('支持 Tab 6 规则编排、JSON源码切换及循环依赖实时预警', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));
    await user.click(screen.getByRole('tab', { name: /校验规则 \(2\)/ }));

    expect(screen.getByText('规则列表 (2)')).toBeInTheDocument();

    // 添加一条自环计算规则，验证 detectRuleCycles 实时弹窗报警
    await user.click(screen.getByRole('button', { name: /添加计算规则/ }));
    expect(screen.getByRole('tab', { name: /校验规则 \(3\)/ })).toBeInTheDocument();

    expect(
      await screen.findByText(/检测到计算规则存在循环依赖/),
    ).toBeInTheDocument();

    // 切换到 JSON 源码模式修改表达式
    await user.click(screen.getByRole('tab', { name: /JSON源码/ }));
    const rawJson = screen.getByLabelText('规则 JSON 源码');
    await user.clear(rawJson);
    await user.type(rawJson, '100');
    await user.tab();

    await waitFor(() => {
      expect(
        screen.queryByText(/检测到计算规则存在循环依赖/),
      ).not.toBeInTheDocument();
    });
  });

  it('支持 Tab 7 角色×字段权限矩阵保存，并在 Tab 8 实时联动预览计算与权限隐藏', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));

    // Tab 7: 加载并修改矩阵后保存
    await user.click(screen.getByRole('tab', { name: '菜单与权限' }));
    const matrixTable = await screen.findByRole('table', { name: '角色字段权限矩阵' });
    expect(within(matrixTable).getByText('采购员')).toBeInTheDocument();
    expect(within(matrixTable).getByText('财务审计')).toBeInTheDocument();

    // 将“采购员 - 订单号”修改为只读（未保存草稿态），验证 Tab 8 立即反映
    const cellSelect = screen.getByLabelText('采购员-订单号-权限');
    await user.click(cellSelect);
    await user.click(await screen.findByRole('option', { name: '只读' }));

    // 保存权限矩阵
    await user.click(screen.getByRole('button', { name: /保存权限矩阵/ }));
    await waitFor(() => {
      expect(mocks.permMatrixSave).toHaveBeenCalledWith(
        'p-po',
        expect.objectContaining({
          items: expect.arrayContaining([
            expect.objectContaining({
              roleId: 'r-buyer',
              fieldPath: 'header.order_no',
              mode: 'ReadOnly',
            }),
          ]),
        }),
      );
    });

    // Tab 8: 实时预览自动计算 qty * price -> amount, sum -> total_amount
    await user.click(screen.getByRole('tab', { name: '预览' }));
    const totalInput = screen.getByLabelText('预览-总金额') as HTMLInputElement;
    // 默认生成 2 行：行1 qty=2,price=50 => 100；行2 qty=3,price=75 => 225；合计 325
    expect(Number(totalInput.value)).toBe(325);

    // 修改第一行数量 2 -> 4，金额变为 200，总金额联动变为 425
    const row0Qty = screen.getByLabelText('预览-items-0-数量') as HTMLInputElement;
    await user.clear(row0Qty);
    await user.type(row0Qty, '4');
    await waitFor(() => {
      expect(Number((screen.getByLabelText('预览-总金额') as HTMLInputElement).value)).toBe(425);
    });

    // 切换模拟角色为“财务审计 (viewer)”，其中 total_amount 为 Hidden
    await user.click(screen.getByLabelText('模拟角色'));
    await user.click(await screen.findByText('角色：财务审计 (viewer)'));

    await waitFor(() => {
      expect(screen.queryByLabelText('预览-总金额')).not.toBeInTheDocument();
    });
    expect(screen.getByLabelText('预览-订单号')).toBeDisabled();

    // 切换到列表预览，确认 Hidden 字段在列表中也被隐藏
    await user.click(screen.getByRole('tab', { name: /列表预览/ }));
    const listPreviewTable = screen.getByRole('table', { name: '列表预览表格' });
    expect(within(listPreviewTable).queryByText('总金额')).not.toBeInTheDocument();
    expect(within(listPreviewTable).getByText('订单号')).toBeInTheDocument();
  });

  it('支持 Tab 1 配置默认“本页合计 / 全部合计”开关并在保存草稿时携带', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const validCfg = makeOrderConfig();
    validCfg.header.fields[1].source = { type: 'sql', datasourceCode: 'active_suppliers' };
    mocks.page.mockResolvedValueOnce({
      items: [{ ...poPage, draftJson: JSON.stringify(validCfg) }],
      total: 1,
      page: 1,
      pageSize: 100,
    });
    mocks.update.mockImplementation(async (_id: string, req: { config: PageConfig }) => ({
      ...poPage,
      draftJson: JSON.stringify(req.config),
    }));

    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));

    const pageSummarySwitch = screen.getByRole('switch', { name: '默认显示本页合计' });
    const totalSummarySwitch = screen.getByRole('switch', { name: '默认显示全部合计' });
    expect(pageSummarySwitch).toBeChecked();
    expect(totalSummarySwitch).toBeChecked();

    await user.click(totalSummarySwitch);
    await user.click(pageSummarySwitch);
    expect(pageSummarySwitch).not.toBeChecked();
    expect(totalSummarySwitch).not.toBeChecked();

    await user.click(screen.getByRole('button', { name: /保存草稿/ }));
    await waitFor(() => {
      expect(mocks.update).toHaveBeenCalledWith(
        'p-po',
        expect.objectContaining({
          config: expect.objectContaining({
            basic: expect.objectContaining({
              showPageSummary: false,
              showTotalSummary: false,
            }),
          }),
        }),
      );
    });
  });

  it('支持 Tab 6 warn 级校验、requireLinked 规则、流转预览及系统表限制提示', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderConfig(<LowCodeConfigPage />);

    await user.click(await screen.findByText('采购订单'));
    await user.click(screen.getByRole('tab', { name: /校验规则 \(2\)/ }));

    // 1. 添加 warn 级别校验规则并设置定位字段与生效阶段
    await user.click(screen.getByRole('button', { name: /添加校验规则/ }));
    expect(screen.getByRole('tab', { name: /校验规则 \(3\)/ })).toBeInTheDocument();

    await user.click(screen.getByLabelText('告警级别'));
    await user.click(await screen.findByText('提示确认放行 (warn)'));

    await user.click(screen.getByLabelText('定位字段'));
    await user.click(await screen.findByText('总金额 (total_amount)'));

    // 2. 添加 requireLinked 规则
    await user.click(screen.getByRole('button', { name: /关联单据规则/ }));
    expect(screen.getByRole('tab', { name: /校验规则 \(4\)/ })).toBeInTheDocument();
    await user.type(screen.getByLabelText('关联单据页面编码'), 'sales_quote');

    // 3. 在只读“流转”页签查看关联单据规则预览
    await user.click(screen.getByRole('tab', { name: '流转' }));
    expect(screen.getByText('单据流转与关联视图（只读预览）')).toBeInTheDocument();
    expect(screen.getByText('sales_quote → purchase_order')).toBeInTheDocument();

    // 4. 切换到新建系统绑定页面，验证规则页签提示与操作处理器受限
    await user.click(screen.getByRole('button', { name: /新建页面/ }));
    await user.click(screen.getByLabelText('存储方式'));
    await user.click(await screen.findByText('绑定系统表 (system)'));
    await user.click(await screen.findByLabelText('系统数据源'));
    await user.click(
      await screen.findByText('示例销售订单 (demo_order · sys_demo_order)'),
    );

    await user.click(screen.getByRole('tab', { name: /校验规则/ }));
    expect(
      screen.getByText(
        '绑定系统表时页面校验与计算规则仅 Web 界面生效；全终端硬约束写在领域门禁中',
      ),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /操作/ }));
    expect(screen.getByText(/受限于系统源 demo_order/)).toBeInTheDocument();
    await user.click(screen.getByLabelText('后端动作处理器'));
    expect(
      screen.queryByText(/单据下推 \/ 转换 \(convert\)/),
    ).not.toBeInTheDocument();
  });
});
