import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import type { PrintTemplateDto } from '@/features/print/types';
import type { PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import LowCodeRuntimePage from './index';
import {
  computeDetailSummary,
  formatDecimalDisplay,
  formatSummaryValue,
} from './runtimeUtils';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  getRecord: vi.fn(),
  createRecord: vi.fn(),
  updateRecord: vi.fn(),
  deleteRecords: vi.fn(),
  queryOptions: vi.fn(),
  pageWithSummary: vi.fn(),
  changeStatus: vi.fn(),
  executeAction: vi.fn(),
  exportCsv: vi.fn(),
  exportExcel: vi.fn(),
  getPrintData: vi.fn(),
  triggerBlobDownload: vi.fn(),
  schemesList: vi.fn(),
  schemesCreate: vi.fn(),
  schemesUpdate: vi.fn(),
  schemesRemove: vi.fn(),
  columnsGet: vi.fn(),
  columnsSave: vi.fn(),
  printByForm: vi.fn(),
  printGetByCode: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    getMeta: mocks.getMeta,
    page: mocks.pageWithSummary,
    getRecord: mocks.getRecord,
    createRecord: mocks.createRecord,
    updateRecord: mocks.updateRecord,
    deleteRecords: mocks.deleteRecords,
    queryOptions: mocks.queryOptions,
  },
}));

vi.mock('./runtimeApi', () => ({
  runtimeStep2Api: {
    pageWithSummary: mocks.pageWithSummary,
    changeStatus: mocks.changeStatus,
    executeAction: mocks.executeAction,
    exportCsv: mocks.exportCsv,
    exportExcel: mocks.exportExcel,
    getPrintData: mocks.getPrintData,
  },
  createIdempotencyKey: () => 'test-idem-key',
  createRecordWithPipeline: mocks.createRecord,
  updateRecordWithPipeline: mocks.updateRecord,
  deleteRecordsWithPipeline: mocks.deleteRecords,
  executeSingleAction: mocks.executeAction,
  executeBatchAction: mocks.executeAction,
  schemesApi: {
    list: mocks.schemesList,
    create: mocks.schemesCreate,
    update: mocks.schemesUpdate,
    remove: mocks.schemesRemove,
  },
  columnsApi: {
    get: mocks.columnsGet,
    save: mocks.columnsSave,
  },
  triggerBlobDownload: mocks.triggerBlobDownload,
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    byForm: mocks.printByForm,
    getByCode: mocks.printGetByCode,
  },
}));

vi.mock('@/features/print/preview/PrintPreviewModal', () => ({
  PrintPreviewModal: ({
    open,
    template,
    data,
    onClose,
  }: {
    open: boolean;
    template: { name?: string; code?: string } | null;
    data: unknown[];
    onClose: () => void;
  }) =>
    open ? (
      <div data-testid="mock-print-preview-modal" role="dialog">
        <div>模板：{template?.name ?? template?.code}</div>
        <div data-testid="mock-print-data">{JSON.stringify(data)}</div>
        <button type="button" onClick={onClose}>
          关闭预览
        </button>
      </div>
    ) : null,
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
  window.HTMLElement.prototype.hasPointerCapture = vi.fn().mockReturnValue(false);
  window.HTMLElement.prototype.setPointerCapture = vi.fn();
  window.HTMLElement.prototype.releasePointerCapture = vi.fn();
});

function buildAdvancedConfig(overrides?: Partial<PageConfig>): PageConfig {
  return {
    basic: {
      code: 'sales_order',
      name: '销售订单',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 80 },
    },
    header: {
      columns: 2,
      fields: [
        {
          code: 'order_no',
          label: '订单号',
          dataType: 'string',
          length: 64,
          control: 'serial',
          required: true,
          list: {
            show: true,
            width: 140,
            sortable: true,
            quickFilter: true,
            columnFilter: true,
          },
        },
        {
          code: 'order_type',
          label: '订单类型',
          dataType: 'string',
          length: 32,
          control: 'select',
          source: {
            type: 'options',
            options: [
              { value: 'normal', label: '普通单' },
              { value: 'urgent', label: '加急单' },
            ],
          },
          list: { show: true, quickFilter: true },
        },
        {
          code: 'urgent_reason',
          label: '加急说明',
          dataType: 'string',
          length: 200,
          control: 'input',
          form: {
            hiddenWhen: { '!=': [{ var: 'order_type' }, 'urgent'] },
          },
          list: { show: false },
        },
        {
          code: 'customer_name',
          label: '客户名称',
          dataType: 'string',
          length: 100,
          control: 'input',
          form: {
            readonlyWhen: { '==': [{ var: 'order_type' }, 'urgent'] },
          },
          list: { show: true, quickFilter: true, columnFilter: true },
        },
        {
          code: 'warehouse_id',
          label: '发货仓库',
          dataType: 'string',
          length: 64,
          control: 'select',
          source: {
            type: 'sql',
            datasourceCode: 'warehouse_by_type',
            params: { orderType: 'order_type' },
          },
          list: { show: false },
        },
        {
          code: 'total_amount',
          label: '订单总额',
          dataType: 'decimal',
          precision: 14,
          scale: 2,
          control: 'money',
          list: { show: true, width: 130, summary: 'sum', sortable: true, condition: true },
        },
        {
          code: 'cost_margin',
          label: '利润率',
          dataType: 'decimal',
          precision: 8,
          scale: 2,
          control: 'decimal',
          list: { show: true, summary: 'sum' },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '订单明细',
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'sku',
            label: '商品编码',
            dataType: 'string',
            length: 64,
            control: 'input',
            list: { show: true },
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'int',
            control: 'int',
            list: { show: true, summary: 'sum' },
          },
          {
            code: 'price',
            label: '单价',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
            control: 'money',
            list: { show: true },
          },
          {
            code: 'amount',
            label: '小计',
            dataType: 'decimal',
            precision: 14,
            scale: 2,
            control: 'money',
            list: { show: true, summary: 'sum' },
          },
        ],
      },
    ],
    actions: [
      { code: 'new', label: '新增', sort: 1, scope: 'toolbar', handler: 'builtin.new', permission: 'create', enabled: true },
      { code: 'edit', label: '编辑', sort: 2, scope: 'row', handler: 'builtin.edit', permission: 'update', enabled: true },
      { code: 'view', label: '查看', sort: 3, scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true },
      { code: 'delete', label: '删除', sort: 4, scope: 'batch', handler: 'builtin.delete', permission: 'delete', enabled: true, blockedWhenHeld: true },
      { code: 'import', label: '导入', sort: 5, scope: 'toolbar', handler: 'builtin.import', permission: 'import', enabled: true },
      { code: 'export', label: '导出', sort: 6, scope: 'toolbar', handler: 'builtin.export', permission: 'export', enabled: true },
      { code: 'print', label: '打印', sort: 7, scope: 'detailToolbar', handler: 'builtin.print', permission: 'other', enabled: true },
      { code: 'confirm', label: '确认', sort: 8, scope: 'batch', handler: 'builtin.flow.confirm', permission: 'audit', enabled: true, blockedWhenHeld: true },
      { code: 'unconfirm', label: '取消确认', sort: 9, scope: 'batch', handler: 'builtin.flow.unconfirm', permission: 'unaudit', enabled: true, blockedWhenHeld: true },
      { code: 'audit', label: '审核', sort: 10, scope: 'batch', handler: 'builtin.flow.audit', permission: 'audit', enabled: true, blockedWhenHeld: true },
      { code: 'unaudit', label: '反审核', sort: 11, scope: 'batch', handler: 'builtin.flow.unaudit', permission: 'unaudit', enabled: true, blockedWhenHeld: true },
      {
        code: 'sync_erp',
        label: '同步ERP',
        sort: 12,
        scope: 'batch',
        handler: 'plugin.sync_erp',
        permission: 'other',
        standalone: false,
        enabled: true,
        confirmText: '确认将所选单据同步到 ERP 吗？',
        visibleWhen: { '==': [{ var: 'docStatus' }, 2] },
      },
      {
        code: 'close_order',
        label: '关单',
        sort: 13,
        scope: 'row',
        handler: 'plugin.close_order',
        permission: 'other',
        standalone: true,
        enabled: true,
        visibleWhen: { '==': [{ var: 'docStatus' }, 2] },
      },
    ],
    prints: [
      { templateCode: 'tpl_sales_default', isDefault: true },
      { templateCode: 'tpl_sales_compact', isDefault: false },
    ],
    rules: [
      {
        id: 'calc_row_amount',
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
        logic: { sum: ['items.amount'] },
      },
      {
        id: 'val_positive_total',
        type: 'validate',
        scope: 'header',
        trigger: 'save',
        logic: { '>': [{ var: 'total_amount' }, 0] },
        message: '订单总额必须大于 0',
      },
    ],
    menu: { parentId: '0', sort: 10, client: 'Web' },
    ...overrides,
  };
}

function renderAdvancedRuntime(initialEntry = '/lc/sales_order', ui?: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  const element = ui ?? <LowCodeRuntimePage />;
  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>
        <MemoryRouter initialEntries={[initialEntry]}>
          <Routes>
            <Route path="/lc/:code" element={element} />
            <Route path="/lc/:code/new" element={element} />
            <Route path="/lc/:code/:id" element={element} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('LowCodeRuntimePage Step 2 Wave 2B', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:create',
        'lc:sales_order:update',
        'lc:sales_order:delete',
        'lc:sales_order:audit',
        'lc:sales_order:unaudit',
        'lc:sales_order:export',
        'lc:sales_order:other',
        'lc:sales_order:action:close_order',
      ],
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

    const meta: RuntimeMetaDto = {
      pageId: 'page-sales-1',
      code: 'sales_order',
      name: '销售订单',
      version: 2,
      config: buildAdvancedConfig(),
      fieldPermissions: {
        'header.cost_margin': 'Hidden',
      },
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:create',
        'lc:sales_order:update',
        'lc:sales_order:delete',
        'lc:sales_order:audit',
        'lc:sales_order:unaudit',
        'lc:sales_order:export',
        'lc:sales_order:other',
        'lc:sales_order:action:close_order',
      ],
    };

    mocks.getMeta.mockResolvedValue(meta);

    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: 'so-1',
          rowVersion: 1,
          docStatus: 0,
          order_no: 'SO-001',
          order_type: 'normal',
          customer_name: '华东科技',
          total_amount: 100.5,
          createdAt: '2026-11-30T08:00:00Z',
          updatedAt: '2026-11-30T09:00:00Z',
          updatedByName: '张三',
        },
        {
          id: 'so-2',
          rowVersion: 2,
          docStatus: 2,
          order_no: 'SO-002',
          order_type: 'urgent',
          customer_name: '远航电子',
          total_amount: 250,
          createdAt: '2026-11-30T08:30:00Z',
          updatedAt: '2026-11-30T10:15:00Z',
          updatedByName: '李四',
        },
      ],
      total: 2,
      page: 1,
      pageSize: 15,
      summary: {
        total_amount: 1280.75,
        cost_margin: 9999,
      },
    });

    mocks.getRecord.mockImplementation(async (_code: string, id: string) => ({
      id,
      rowVersion: 2,
      docStatus: id === 'so-2' ? 2 : 0,
      order_no: id === 'so-2' ? 'SO-002' : 'SO-001',
      order_type: 'normal',
      customer_name: id === 'so-2' ? '远航电子' : '华东科技',
      total_amount: 100.5,
      updatedByName: '李四',
      updatedAt: '2026-11-30T10:15:00Z',
      items: [
        { id: 'item-1', sku: 'SKU-A', qty: 2, price: 50.25, amount: 100.5 },
      ],
    }));

    mocks.schemesList.mockResolvedValue([
      {
        id: 'sch-1',
        pageId: 'page-sales-1',
        pageCode: 'sales_order',
        name: '华东客户订单',
        queryJson: JSON.stringify({
          keyword: '华东',
          conditions: [{ field: 'order_type', op: 'eq', value: 'normal' }],
        }),
        isDefault: false,
        sort: 1,
      },
    ]);
    mocks.schemesCreate.mockImplementation(async (_code, req) => ({
      id: 'sch-new',
      pageId: 'page-sales-1',
      pageCode: 'sales_order',
      name: req.name,
      queryJson: req.queryJson ?? '{}',
      isDefault: Boolean(req.isDefault),
      sort: 2,
    }));
    mocks.schemesUpdate.mockResolvedValue({});
    mocks.schemesRemove.mockResolvedValue(undefined);

    mocks.columnsGet.mockResolvedValue({
      pageId: 'page-sales-1',
      pageCode: 'sales_order',
      columns: [],
      showSystemFields: false,
    });
    mocks.columnsSave.mockImplementation(async (_code, req) => ({
      pageId: 'page-sales-1',
      pageCode: 'sales_order',
      columns: req.columns ?? [],
      showSystemFields: Boolean(req.showSystemFields),
      showPageSummary: req.showPageSummary ?? null,
      showTotalSummary: req.showTotalSummary ?? null,
    }));

    mocks.queryOptions.mockImplementation(async (req) => {
      if (req?.source?.type === 'options' && Array.isArray(req.source.options)) {
        return {
          items: req.source.options.map((o: { value: string; label: string }) => ({
            value: o.value,
            label: o.label,
          })),
          total: req.source.options.length,
        };
      }
      return {
        items: [{ value: 'wh-1', label: '一号仓' }],
        total: 1,
      };
    });

    mocks.changeStatus.mockResolvedValue(undefined);
    mocks.executeAction.mockResolvedValue({ ok: true });
    mocks.createRecord.mockResolvedValue({ id: 'so-3' });
    mocks.updateRecord.mockResolvedValue(undefined);
    mocks.deleteRecords.mockResolvedValue(undefined);
    mocks.exportCsv.mockResolvedValue(new Blob(['csv-data'], { type: 'text/csv' }));
    mocks.exportExcel.mockResolvedValue(
      new Blob(['xlsx-data'], {
        type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      }),
    );
    mocks.getPrintData.mockResolvedValue([
      {
        id: 'so-1',
        order_no: 'SO-001',
        customer_name: '华东科技',
        items: [{ sku: 'SKU-A', qty: 2, amount: 100.5 }],
      },
    ]);

    const tplDefault: PrintTemplateDto = {
      id: 'pt-1',
      code: 'tpl_sales_default',
      name: '标准销售单模板',
      paperType: 'A4',
      width: 210,
      height: 297,
      orientation: 'portrait',
      templateJson: '{"panels":[]}',
      status: 1,
    };
    const tplCompact: PrintTemplateDto = {
      id: 'pt-2',
      code: 'tpl_sales_compact',
      name: '精简销售单模板',
      paperType: 'A5',
      width: 148,
      height: 210,
      orientation: 'portrait',
      templateJson: '{"panels":[]}',
      status: 1,
    };
    mocks.printGetByCode.mockImplementation(async (tplCode: string) =>
      tplCode === 'tpl_sales_compact' ? tplCompact : tplDefault,
    );
    mocks.printByForm.mockResolvedValue([tplDefault]);
  });

  it('executes live compute rules (qty*price & sum), dynamic hiddenWhen/readonlyWhen, SQL params, and client-side validate rules on save', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    // 打开新增抽屉
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));
    const drawer = await screen.findByRole('dialog');

    // Hidden 角色字段不显示，hiddenWhen 字段初始隐藏
    expect(within(drawer).queryByLabelText('利润率')).not.toBeInTheDocument();
    expect(within(drawer).queryByLabelText('加急说明')).not.toBeInTheDocument();

    // 切换订单类型为加急单：加急说明显示，客户名称变只读，SQL 数据源携带 orderType=urgent 参数
    const orderTypeTrigger = within(drawer).getByRole('combobox', {
      name: '订单类型',
    });
    await user.click(orderTypeTrigger);
    await user.click(await screen.findByRole('option', { name: '加急单' }));

    expect(within(drawer).getByLabelText('加急说明')).toBeInTheDocument();
    expect(within(drawer).getByLabelText('客户名称')).toBeDisabled();

    await waitFor(() => {
      expect(mocks.queryOptions).toHaveBeenCalledWith(
        expect.objectContaining({
          source: expect.objectContaining({
            type: 'sql',
            datasourceCode: 'warehouse_by_type',
          }),
          params: { orderType: 'urgent' },
        }),
      );
    });

    // 金额为 0 时直接保存触发客户端 validate 规则提示，不请求 createRecord
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));
    expect(await within(drawer).findByText('表单规则校验未通过')).toBeInTheDocument();
    expect(within(drawer).getByText('订单总额必须大于 0')).toBeInTheDocument();
    expect(mocks.createRecord).not.toHaveBeenCalled();

    // 添加明细并输入 qty=3, price=12.5 -> 实时计算 amount=37.5, header total_amount=37.5
    await user.click(
      within(drawer).getByRole('button', { name: /添加订单明细/ }),
    );
    const qtyInput = within(drawer).getByLabelText('订单明细-数量-第1行');
    const priceInput = within(drawer).getByLabelText('订单明细-单价-第1行');

    await user.type(qtyInput, '3');
    await user.type(priceInput, '12.5');

    await waitFor(() => {
      expect(within(drawer).getByLabelText('订单明细-小计-第1行')).toHaveValue(37.5);
      expect(within(drawer).getByLabelText('订单总额')).toHaveValue(37.5);
    });

    // 修复后保存成功
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));
    await waitFor(() => {
      expect(mocks.createRecord).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({
          order_type: 'urgent',
          total_amount: 37.5,
          items: [
            expect.objectContaining({
              qty: 3,
              price: 12.5,
              amount: 37.5,
            }),
          ],
        }),
      );
    });
  }, 15000);

  it('enforces audit lock on docStatus>=1, triggers status transitions, and filters custom actions by visibleWhen + confirmText', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();
    expect(screen.getByText('待确认')).toBeInTheDocument();
    expect(screen.getByText('已审核')).toBeInTheDocument();

    // 验证行级按钮：SO-001 (待确认) 可编辑/删除、无“关单”；SO-002 (已审核) 编辑/删除禁用且显示“查看”和“关单”
    const row1 = screen.getByText('SO-001').closest('tr')!;
    const row2 = screen.getByText('SO-002').closest('tr')!;

    expect(within(row1).getByRole('button', { name: /编辑/ })).toBeEnabled();
    expect(within(row1).getByRole('button', { name: /删除/ })).toBeEnabled();
    expect(within(row1).queryByRole('button', { name: '关单' })).not.toBeInTheDocument();

    expect(within(row2).getByRole('button', { name: /编辑/ })).toBeDisabled();
    expect(within(row2).getByRole('button', { name: /删除/ })).toBeDisabled();
    expect(within(row2).getByRole('button', { name: /查看/ })).toBeInTheDocument();
    expect(within(row2).getByRole('button', { name: '关单' })).toBeInTheDocument();

    // 选中 SO-001 触发 0->1 确认流转
    await user.click(within(row1).getByRole('checkbox'));
    expect(screen.getAllByText('已选 1 项').length).toBeGreaterThanOrEqual(1);

    await user.click(screen.getByRole('button', { name: /确认\/审核/ }));
    await user.click(await screen.findByRole('menuitem', { name: '确认' }));
    await waitFor(() => {
      expect(mocks.executeAction).toHaveBeenCalledWith(
        'sales_order',
        'confirm',
        { ids: ['so-1'] },
      );
    });

    // 取消 SO-001，选中 SO-002（已审核）验证工具栏业务操作（visibleWhen + confirmText）
    await user.click(within(row1).getByRole('checkbox'));
    await user.click(within(row2).getByRole('checkbox'));

    await user.click(screen.getByRole('button', { name: /业务操作/ }));
    await user.click(await screen.findByRole('menuitem', { name: /同步ERP/ }));
    const confirmDialog = await screen.findByRole('alertdialog');
    expect(
      within(confirmDialog).getByText('确认将所选单据同步到 ERP 吗？'),
    ).toBeInTheDocument();
    await user.click(within(confirmDialog).getByRole('button', { name: '确认执行' }));
    await waitFor(() => {
      expect(mocks.executeAction).toHaveBeenCalledWith(
        'sales_order',
        'sync_erp',
        { ids: ['so-2'] },
      );
    });

    // 点击“查看”打开已审核单据详情：保存禁用、显示已锁定只读及最后修改人/时间
    await user.click(within(row2).getByRole('button', { name: /查看/ }));
    const drawer = await screen.findByRole('dialog');
    expect(within(drawer).getByText('已锁定只读')).toBeInTheDocument();
    expect(within(drawer).getByText(/最后修改人：李四/)).toBeInTheDocument();
    expect(within(drawer).getByRole('button', { name: /保\s*存/ })).toBeDisabled();
  }, 15000);

  it('supports query schemes (today/week/month + saved schemes) and multi-condition quick filter builder', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    // 点击“今天”快捷方案触发 createdAt between 查询
    await user.click(screen.getByRole('button', { name: '今天' }));
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          conditions: expect.arrayContaining([
            expect.objectContaining({
              field: 'createdAt',
              op: 'between',
            }),
          ]),
        }),
      );
    });

    // 点击用户自定义方案“华东客户订单”
    await user.click(screen.getByRole('button', { name: '华东客户订单' }));
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          keyword: '华东',
          conditions: [{ field: 'order_type', op: 'eq', value: 'normal' }],
        }),
      );
    });

    // 重置并添加多条件 AND 筛选（包含 + 大于）
    await user.click(screen.getByRole('button', { name: /重\s*置/ }));
    await user.click(screen.getByRole('button', { name: /添加条件/ }));
    await user.click(screen.getByRole('button', { name: /添加条件/ }));

    const row0 = screen.getByTestId('quick-filter-row-0');
    const row1 = screen.getByTestId('quick-filter-row-1');
    expect(within(row1).getByText('且')).toBeInTheDocument();

    await user.type(within(row0).getByLabelText('条件值'), 'SO-');
    // 第二行选择订单总额 + 大于 + 200
    await user.click(within(row1).getByRole('combobox', { name: '筛选字段-2' }));
    await user.click(await screen.findByRole('option', { name: '订单总额' }));
    await user.click(within(row1).getByRole('combobox', { name: '筛选操作符-2' }));
    await user.click(await screen.findByRole('option', { name: '大于' }));
    await user.type(within(row1).getByLabelText('条件值'), '200');

    await user.click(screen.getByRole('button', { name: /查\s*询/ }));
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          conditions: [
            { field: 'order_no', op: 'contains', value: 'SO-' },
            { field: 'total_amount', op: 'gt', value: 200 },
          ],
        }),
      );
    });

    // 保存为方案
    await user.click(screen.getByRole('button', { name: /保存为方案/ }));
    const schemeDialog = await screen.findByRole('dialog');
    await user.type(within(schemeDialog).getByLabelText('方案名称'), '大额订单');
    await user.click(within(schemeDialog).getByRole('button', { name: '保存方案' }));

    await waitFor(() => {
      expect(mocks.schemesCreate).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({
          name: '大额订单',
        }),
      );
    });
  }, 15000);

  it('persists column settings (visibility, reorder, pin) and system fields toggle, renders page/total summary footer and 15/30/50/100 page sizes', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    // 验证初始 pageSize=15 且汇总行渲染本页合计 (100.5 + 250 = 350.50) 与全部合计 (1280.75)
    expect(mocks.pageWithSummary).toHaveBeenCalledWith(
      'sales_order',
      expect.objectContaining({ page: 1, pageSize: 15 }),
    );
    expect(screen.getByText('本页合计')).toBeInTheDocument();
    expect(screen.getByText('350.50')).toBeInTheDocument();
    expect(screen.getByText('全部合计')).toBeInTheDocument();
    expect(screen.getByText('1280.75')).toBeInTheDocument();

    // 分页大小切换为 50
    const pageSizeSelect = screen.getByRole('combobox', { name: '每页条数' });
    await user.click(pageSizeSelect);
    expect(await screen.findByRole('option', { name: '15 条' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: '30 条' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: '100 条' })).toBeInTheDocument();
    await user.click(screen.getByRole('option', { name: '50 条' }));

    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({ page: 1, pageSize: 50 }),
      );
    });

    // 切换“显示系统字段”开关并验证调用 PUT /columns
    await user.click(screen.getByRole('switch', { name: '显示系统字段' }));
    await waitFor(() => {
      expect(mocks.columnsSave).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({ showSystemFields: true }),
      );
    });
    expect(await screen.findByText('最后修改人')).toBeInTheDocument();
    expect(screen.getByText('张三')).toBeInTheDocument();

    // 打开列设置：左固定订单号，上移客户名称，保存并验证 sticky data-pinned="left"
    await user.click(screen.getByRole('button', { name: '列设置' }));
    await user.click(screen.getByRole('button', { name: '订单号固定左' }));
    await user.click(screen.getByRole('button', { name: '上移 客户名称' }));
    await user.click(screen.getByRole('button', { name: /保存列设置/ }));

    await waitFor(() => {
      expect(mocks.columnsSave).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          columns: expect.arrayContaining([
            expect.objectContaining({ code: 'order_no', pin: 'left' }),
          ]),
        }),
      );
    });

    const pinnedHeader = screen.getByText('订单号').closest('th');
    expect(pinnedHeader).toHaveAttribute('data-pinned', 'left');
  }, 15000);

  it('exports CSV and opens PrintPreviewModal via bound config.prints + getPrintData, and falls back to byForm when config.prints is empty', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    // 导出 CSV（通过导出下拉菜单）
    await user.click(screen.getByRole('button', { name: /^导出$/ }));
    await user.click(await screen.findByRole('menuitem', { name: /导出 CSV/ }));
    await waitFor(() => {
      expect(mocks.exportCsv).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({ format: 'csv' }),
      );
      expect(mocks.triggerBlobDownload).toHaveBeenCalled();
    });

    // 选中 SO-001 并点击打印下拉：应列出 config.prints 中带“默认”徽标的模板，且不调用 byForm
    const row1 = screen.getByText('SO-001').closest('tr')!;
    await user.click(within(row1).getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: /打印 \(1\)/ }));

    const defaultItem = await screen.findByRole('menuitem', {
      name: /标准销售单模板/,
    });
    expect(within(defaultItem).getByText('默认')).toBeInTheDocument();
    expect(mocks.printByForm).not.toHaveBeenCalled();

    await user.click(defaultItem);
    await waitFor(() => {
      expect(mocks.getPrintData).toHaveBeenCalledWith('sales_order', ['so-1']);
    });

    const previewModal = await screen.findByTestId('mock-print-preview-modal');
    expect(within(previewModal).getByText('模板：标准销售单模板')).toBeInTheDocument();
    expect(within(previewModal).getByTestId('mock-print-data')).toHaveTextContent(
      'SO-001',
    );
    await user.click(within(previewModal).getByRole('button', { name: '关闭预览' }));

    // 验证当 config.prints 为空时回退调用 printTemplatesApi.byForm
    const noPrintsMeta: RuntimeMetaDto = {
      pageId: 'page-sales-empty',
      code: 'sales_order',
      name: '销售订单',
      version: 2,
      config: buildAdvancedConfig({ prints: [] }),
      fieldPermissions: {},
      permissions: ['lc:sales_order:select', 'lc:sales_order:other'],
    };
    mocks.getMeta.mockResolvedValueOnce(noPrintsMeta);
    renderAdvancedRuntime('/lc/sales_order');
    await waitFor(() => {
      expect(mocks.printByForm).toHaveBeenCalledWith('page-sales-empty');
    });
  }, 15000);

  it('supports column quick filter popover on list.columnFilter fields', async () => {
    const user = userEvent.setup();
    renderAdvancedRuntime();

    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    const colFilterBtn = screen.getByRole('button', { name: '列筛选 客户名称' });
    fireEvent.click(colFilterBtn);

    const filterInput = await screen.findByLabelText('列筛选值 客户名称');
    await user.type(filterInput, '华东');
    await user.click(screen.getByRole('button', { name: '确定' }));

    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          conditions: expect.arrayContaining([
            { field: 'customer_name', op: 'contains', value: '华东' },
          ]),
        }),
      );
    });
  });

  it('respects PageConfig summary defaults and lets user toggle page/total summary in ColumnSettingsPopover', async () => {
    const user = userEvent.setup();

    // 1. 页面配置默认关闭“全部合计”，保留“本页合计”
    const noTotalMeta: RuntimeMetaDto = {
      pageId: 'page-sales-nosum',
      code: 'sales_order',
      name: '销售订单',
      version: 2,
      config: buildAdvancedConfig({
        basic: {
          code: 'sales_order',
          name: '销售订单',
          layout: 'masterDetail',
          audit: 'confirmAudit',
          openMode: 'drawer',
          drawer: { placement: 'right', size: 65 },
          showPageSummary: true,
          showTotalSummary: false,
        },
      }),
      fieldPermissions: {
        'header.margin_rate': 'Hidden',
        'details.items.cost': 'ReadOnly',
      },
      permissions: ['lc:sales_order:select'],
    };
    mocks.getMeta.mockResolvedValueOnce(noTotalMeta);

    renderAdvancedRuntime('/lc/sales_order');
    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    expect(mocks.pageWithSummary).toHaveBeenCalledWith(
      'sales_order',
      expect.objectContaining({ includeSummary: false }),
    );
    expect(screen.getByText('本页合计')).toBeInTheDocument();
    expect(screen.queryByText('全部合计')).not.toBeInTheDocument();

    // 2. 用户在列设置中开启“全部合计”、关闭“本页合计”并保存
    await user.click(screen.getByRole('button', { name: '列设置' }));
    await user.click(screen.getByRole('switch', { name: '显示全部合计' }));
    await user.click(screen.getByRole('switch', { name: '显示本页合计' }));
    await user.click(screen.getByRole('button', { name: /保存列设置/ }));

    await waitFor(() => {
      expect(mocks.columnsSave).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          showPageSummary: false,
          showTotalSummary: true,
        }),
      );
    });
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({ includeSummary: true }),
      );
    });
    expect(screen.queryByText('本页合计')).not.toBeInTheDocument();
    expect(screen.getByText('全部合计')).toBeInTheDocument();

    // 3. 重置恢复页面配置默认（null 覆盖）
    await user.click(screen.getByRole('button', { name: '列设置' }));
    const popoverPanel = (await screen.findByText('列表列配置')).closest('div')!.parentElement!;
    await user.click(within(popoverPanel).getByRole('button', { name: '重置' }));
    await waitFor(() => {
      expect(mocks.columnsSave).toHaveBeenLastCalledWith(
        'sales_order',
        expect.objectContaining({
          showPageSummary: null,
          showTotalSummary: null,
        }),
      );
    });
    await waitFor(() => {
      const table = screen.getByRole('table');
      expect(within(table).getByText('本页合计')).toBeInTheDocument();
      expect(within(table).queryByText('全部合计')).not.toBeInTheDocument();
    });
  }, 15000);

  it('enforces audit vs unaudit separation and dual other + action:* check for standalone custom actions', async () => {
    const user = userEvent.setup();

    // Case 1: Only other + unaudit (no audit, no action:close_order)
    useAuthStore.setState({
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:unaudit',
        'lc:sales_order:other',
      ],
    });
    mocks.getMeta.mockResolvedValueOnce({
      pageId: 'page-sales-1',
      code: 'sales_order',
      name: '销售订单',
      version: 2,
      config: buildAdvancedConfig(),
      fieldPermissions: {},
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:unaudit',
        'lc:sales_order:other',
      ],
    });

    const firstView = renderAdvancedRuntime('/lc/sales_order');
    expect(await screen.findByText('SO-001')).toBeInTheDocument();

    const row2 = screen.getByText('SO-002').closest('tr')!;
    // Non-standalone sync_erp is allowed via other; standalone close_order is hidden without action:close_order
    expect(within(row2).queryByRole('button', { name: '关单' })).not.toBeInTheDocument();
    await user.click(within(row2).getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: /业务操作/ }));
    expect(await screen.findByRole('menuitem', { name: /同步ERP/ })).toBeInTheDocument();
    await user.keyboard('{Escape}');

    // AuditStatusDropdownButton shows only 取消确认 / 反审核 when only unaudit is granted
    await user.click(screen.getByRole('button', { name: /确认\/审核/ }));
    expect(await screen.findByRole('menuitem', { name: '取消确认' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: '反审核' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: '确认' })).not.toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: '审核' })).not.toBeInTheDocument();
    firstView.unmount();

    // Case 2: Only action:close_order without other -> both sync_erp and close_order are hidden
    useAuthStore.setState({
      permissions: ['lc:sales_order:select', 'lc:sales_order:action:close_order'],
    });
    mocks.getMeta.mockResolvedValueOnce({
      pageId: 'page-sales-1',
      code: 'sales_order',
      name: '销售订单',
      version: 2,
      config: buildAdvancedConfig(),
      fieldPermissions: {},
      permissions: ['lc:sales_order:select', 'lc:sales_order:action:close_order'],
    });

    renderAdvancedRuntime('/lc/sales_order');
    expect(await screen.findByText('SO-002')).toBeInTheDocument();
    const row2Second = screen.getByText('SO-002').closest('tr')!;
    expect(within(row2Second).queryByRole('button', { name: '关单' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /业务操作/ })).not.toBeInTheDocument();
  }, 15000);

  it('formats 4-scale amount as 2 decimals (50.00) and high-scale tax_rate/qty without trailing zeros (#71)', async () => {
    const totalAmountField = {
      code: 'total_amount',
      label: '订单总额',
      dataType: 'decimal' as const,
      control: 'decimal' as const,
      scale: 4,
      list: { show: true, summary: 'sum' as const },
    };
    const taxRateField = {
      code: 'tax_rate',
      label: '税率(%)',
      dataType: 'decimal' as const,
      control: 'decimal' as const,
      scale: 4,
      list: { show: true },
    };
    const qtyField = {
      code: 'qty',
      label: '数量',
      dataType: 'decimal' as const,
      control: 'decimal' as const,
      scale: 6,
    };
    const moneyField = {
      code: 'price',
      label: '单价',
      dataType: 'decimal' as const,
      control: 'money' as const,
      scale: 2,
    };

    expect(formatDecimalDisplay(50, totalAmountField)).toBe('50.00');
    expect(formatDecimalDisplay(0, totalAmountField)).toBe('0.00');
    expect(formatDecimalDisplay(-0, totalAmountField)).toBe('0.00');
    expect(formatDecimalDisplay(50.5, totalAmountField)).toBe('50.50');
    expect(formatDecimalDisplay(50.125, totalAmountField)).toBe('50.125');
    expect(formatDecimalDisplay(50.1234, totalAmountField)).toBe('50.1234');

    expect(formatDecimalDisplay(0, taxRateField)).toBe('0');
    expect(formatDecimalDisplay(-0, taxRateField)).toBe('0');
    expect(formatDecimalDisplay(13, taxRateField)).toBe('13');
    expect(formatDecimalDisplay(13.5, taxRateField)).toBe('13.5');
    expect(formatDecimalDisplay(0.13, taxRateField)).toBe('0.13');

    expect(formatDecimalDisplay(10, qtyField)).toBe('10');
    expect(formatDecimalDisplay(10.25, qtyField)).toBe('10.25');
    expect(formatDecimalDisplay(12, moneyField)).toBe('12.00');

    expect(formatSummaryValue(50, totalAmountField)).toBe('50.00');
    expect(
      computeDetailSummary([{ total_amount: 50 }, { total_amount: 0 }], totalAmountField),
    ).toBe('50.00');

    const poConfig: PageConfig = {
      basic: {
        code: 'pur_order',
        name: '采购订单',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        fields: [
          {
            code: 'order_no',
            label: '采购单号',
            dataType: 'string',
            control: 'input',
            list: { show: true },
          },
          totalAmountField,
          taxRateField,
        ],
      },
      details: [],
      actions: [],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 10, client: 'Web' },
    };
    useAuthStore.setState({ permissions: ['lc:pur_order:select'] });
    mocks.getMeta.mockResolvedValueOnce({
      pageId: 'page-po-71',
      code: 'pur_order',
      name: '采购订单',
      version: 1,
      config: poConfig,
      fieldPermissions: {},
      permissions: ['lc:pur_order:select'],
    });
    mocks.pageWithSummary.mockResolvedValueOnce({
      items: [
        {
          id: 'po-71',
          rowVersion: 1,
          docStatus: 0,
          order_no: 'PO-20261202-0005',
          total_amount: 50,
          tax_rate: 0,
        },
        {
          id: 'po-72',
          rowVersion: 1,
          docStatus: 0,
          order_no: 'PO-20261202-0006',
          total_amount: 12.345,
          tax_rate: 13.5,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 15,
      summary: { total_amount: 162.345 },
    });

    renderAdvancedRuntime('/lc/pur_order');
    const row1 = (await screen.findByText('PO-20261202-0005')).closest('tr')!;
    expect(within(row1).getByText('50.00')).toBeInTheDocument();
    expect(within(row1).queryByText('50.0000')).not.toBeInTheDocument();
    expect(within(row1).getByText('0')).toBeInTheDocument();
    expect(within(row1).queryByText('0.0000')).not.toBeInTheDocument();

    const row2 = screen.getByText('PO-20261202-0006').closest('tr')!;
    expect(within(row2).getByText('12.345')).toBeInTheDocument();
    expect(within(row2).getByText('13.5')).toBeInTheDocument();
    expect(screen.getByText('62.345')).toBeInTheDocument();
    expect(screen.getByText('162.345')).toBeInTheDocument();
  });
});
