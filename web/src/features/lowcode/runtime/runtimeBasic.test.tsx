import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { convertLegacyActionsToPageActions, type PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import LowCodeRuntimePage from './index';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  page: vi.fn(),
  getRecord: vi.fn(),
  createRecord: vi.fn(),
  updateRecord: vi.fn(),
  deleteRecords: vi.fn(),
  queryOptions: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    getMeta: mocks.getMeta,
    page: mocks.page,
    getRecord: mocks.getRecord,
    createRecord: mocks.createRecord,
    updateRecord: mocks.updateRecord,
    deleteRecords: mocks.deleteRecords,
    queryOptions: mocks.queryOptions,
  },
}));

vi.mock('./runtimeApi', () => ({
  runtimeStep2Api: {
    pageWithSummary: mocks.page,
    changeStatus: vi.fn().mockResolvedValue(undefined),
    executeAction: vi.fn().mockResolvedValue(null),
    exportCsv: vi.fn().mockResolvedValue(new Blob()),
    getPrintData: vi.fn().mockResolvedValue([]),
  },
  createIdempotencyKey: () => 'test-idem-key',
  createRecordWithPipeline: mocks.createRecord,
  updateRecordWithPipeline: mocks.updateRecord,
  deleteRecordsWithPipeline: mocks.deleteRecords,
  executeSingleAction: vi.fn().mockResolvedValue(null),
  executeBatchAction: vi.fn().mockResolvedValue(null),
  schemesApi: {
    list: vi.fn().mockResolvedValue([]),
    create: vi.fn(),
    update: vi.fn(),
    remove: vi.fn(),
  },
  columnsApi: {
    get: vi.fn().mockResolvedValue({
      pageId: 'p1',
      pageCode: 'purchase_order',
      columns: [],
      showSystemFields: false,
    }),
    save: vi.fn(),
  },
  triggerBlobDownload: vi.fn(),
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    byForm: vi.fn().mockResolvedValue([]),
    getByCode: vi.fn(),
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
});

function buildMasterDetailConfig(
  openMode: 'drawer' | 'tab' = 'drawer',
): PageConfig {
  return {
    basic: {
      code: 'purchase_order',
      name: '采购订单',
      layout: 'masterDetail',
      audit: 'none',
      openMode,
      drawer: { placement: 'right', size: 75 },
    },
    header: {
      columns: 2,
      groups: [
        { code: 'base', title: '基础信息' },
        { code: 'supplier_grp', title: '供应商信息' },
      ],
      fields: [
        {
          code: 'order_no',
          label: '采购单号',
          dataType: 'string',
          length: 64,
          control: 'serial',
          required: true,
          form: { group: 'base', span: 1 },
          list: { show: true, sortable: true, quickFilter: true },
        },
        {
          code: 'supplier_id',
          label: '供应商',
          dataType: 'string',
          length: 64,
          control: 'lookup',
          required: true,
          source: {
            type: 'page',
            pageCode: 'supplier',
            valueField: 'id',
            labelField: 'name',
            fill: { supplier_phone: 'phone' },
          },
          form: { group: 'supplier_grp', span: 1 },
          list: { show: true },
        },
        {
          code: 'supplier_phone',
          label: '联系电话',
          dataType: 'string',
          length: 32,
          control: 'input',
          form: { group: 'supplier_grp', span: 1 },
          list: { show: true },
        },
        {
          code: 'secret_cost',
          label: '内部成本',
          dataType: 'decimal',
          precision: 12,
          scale: 2,
          control: 'money',
          list: { show: true },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '采购明细',
        allowAdd: true,
        allowDelete: true,
        minRows: 1,
        fields: [
          {
            code: 'item_name',
            label: '物料名称',
            dataType: 'string',
            length: 100,
            control: 'input',
            required: true,
            list: { show: true },
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'int',
            control: 'int',
            required: true,
            list: { show: true, summary: 'sum' },
          },
        ],
      },
      {
        code: 'payments',
        title: '付款计划',
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'stage',
            label: '付款阶段',
            dataType: 'string',
            length: 64,
            control: 'input',
            list: { show: true },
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
          confirm: false,
          audit: false,
        },
        custom: [],
      },
      'none',
    ),
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 10, client: 'Web' },
  };
}

function renderRuntime(initialEntry = '/lc/purchase_order', ui?: ReactNode) {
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

describe('LowCodeRuntimePage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lc:purchase_order:select',
        'lc:purchase_order:create',
        'lc:purchase_order:update',
        'lc:purchase_order:delete',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'operator',
        name: 'Operator',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    const meta: RuntimeMetaDto = {
      pageId: 'p1',
      code: 'purchase_order',
      name: '采购订单',
      version: 1,
      config: buildMasterDetailConfig('drawer'),
      fieldPermissions: {
        'header.secret_cost': 'Hidden',
      },
      permissions: [
        'lc:purchase_order:select',
        'lc:purchase_order:create',
        'lc:purchase_order:update',
        'lc:purchase_order:delete',
      ],
    };

    mocks.getMeta.mockResolvedValue(meta);

    mocks.page.mockResolvedValue({
      items: [
        {
          id: 'po-1',
          rowVersion: 1,
          order_no: 'PO-2026-001',
          supplier_id: 'sup-1',
          supplier_phone: '13800001111',
          secret_cost: 999,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.getRecord.mockResolvedValue({
      id: 'po-1',
      rowVersion: 1,
      order_no: 'PO-2026-001',
      supplier_id: 'sup-1',
      supplier_phone: '13800001111',
      items: [
        { id: 'i1', item_name: '工业传感器', qty: 3 },
        { id: 'i2', item_name: '控制模块', qty: 2 },
      ],
      payments: [{ id: 'pay1', stage: '预付款 30%' }],
    });

    mocks.queryOptions.mockResolvedValue({
      items: [
        {
          value: 'sup-1',
          label: '远景供应',
          raw: { id: 'sup-1', name: '远景供应', phone: '13800001111' },
        },
        {
          value: 'sup-2',
          label: '星辰科技',
          raw: { id: 'sup-2', name: '星辰科技', phone: '13900002222' },
        },
      ],
      total: 2,
    });

    mocks.createRecord.mockResolvedValue({ id: 'po-2' });
    mocks.updateRecord.mockResolvedValue(undefined);
    mocks.deleteRecords.mockResolvedValue(undefined);
  });

  it('renders list with index column, hidden field omitted, and expandable detail tabs', async () => {
    const user = userEvent.setup();
    renderRuntime('/lc/purchase_order');

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();
    expect(screen.getByText('共 1 条')).toBeInTheDocument();
    expect(screen.getByText('序号')).toBeInTheDocument();
    expect(screen.queryByText('内部成本')).not.toBeInTheDocument();

    // 展开明细行并用 Tabs 展示两个子表
    await user.click(screen.getByRole('button', { name: '展开明细' }));
    await waitFor(() => {
      expect(mocks.getRecord).toHaveBeenCalledWith('purchase_order', 'po-1');
    });

    expect(await screen.findByText('工业传感器')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /付款计划/ }));
    expect(await screen.findByText('预付款 30%')).toBeInTheDocument();
  });

  it('opens drawer honoring size%, displays serial placeholder, applies source.fill, supports Arrow key detail navigation, and confirms unsaved close', async () => {
    const user = userEvent.setup();
    renderRuntime('/lc/purchase_order');

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));

    const drawer = await screen.findByRole('dialog');
    expect(drawer).toHaveStyle({ width: '75%' });

    // serial 新增显示保存后自动生成
    expect(
      within(drawer).getByDisplayValue('保存后自动生成'),
    ).toBeInTheDocument();

    // 分组标题存在
    expect(within(drawer).getByText('基础信息')).toBeInTheDocument();
    expect(within(drawer).getByText('供应商信息')).toBeInTheDocument();

    // lookup 调用 POST /lc/options 并执行 source.fill 自动带出联系电话
    const lookupBtn = within(drawer).getByRole('combobox', { name: '供应商' });
    await user.click(lookupBtn);
    const opt = await screen.findByRole('option', { name: /星辰科技/ });
    await user.click(opt);

    expect(within(drawer).getByDisplayValue('13900002222')).toBeInTheDocument();

    // 添加 2 行明细并测试 ArrowDown / ArrowRight 键盘网格导航与汇总行
    await user.click(within(drawer).getByRole('button', { name: /添加采购明细/ }));
    await user.click(within(drawer).getByRole('button', { name: /添加采购明细/ }));

    const row1Name = within(drawer).getByLabelText('采购明细-物料名称-第1行');
    const row2Name = within(drawer).getByLabelText('采购明细-物料名称-第2行');
    const row2Qty = within(drawer).getByLabelText('采购明细-数量-第2行');

    await user.click(row1Name);
    fireEvent.keyDown(row1Name, { key: 'ArrowDown' });
    expect(row2Name).toHaveFocus();

    fireEvent.keyDown(row2Name, { key: 'ArrowRight' });
    expect(row2Qty).toHaveFocus();

    fireEvent.keyDown(row2Qty, { key: 'ArrowLeft' });
    expect(row2Name).toHaveFocus();

    fireEvent.keyDown(row2Name, { key: 'ArrowUp' });
    expect(row1Name).toHaveFocus();

    fireEvent.keyDown(row1Name, { key: 'ArrowDown' });
    fireEvent.keyDown(row2Name, { key: 'ArrowRight' });
    await user.type(row2Qty, '8');
    expect(within(drawer).getByText('汇总')).toBeInTheDocument();
    expect(within(drawer).getByText('8')).toBeInTheDocument();

    // 点击取消触发未保存离开二次确认
    await user.click(within(drawer).getByRole('button', { name: '取消' }));
    const confirmModal = await screen.findByRole('alertdialog');
    expect(
      within(confirmModal).getByText('确认放弃未保存的更改？'),
    ).toBeInTheDocument();
    await user.click(within(confirmModal).getByRole('button', { name: '继续编辑' }));

    // 提交保存
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));
    await waitFor(() => {
      expect(mocks.createRecord).toHaveBeenCalledWith(
        'purchase_order',
        expect.objectContaining({
          supplier_id: 'sup-2',
          supplier_phone: '13900002222',
          items: expect.arrayContaining([
            expect.objectContaining({ qty: 8 }),
          ]),
        }),
      );
    });
  }, 15000);

  it('supports route tab mode (/lc/:code/new and /lc/:code/:id) and submits rowVersion on edit', async () => {
    const user = userEvent.setup();
    mocks.getMeta.mockResolvedValue({
      pageId: 'p1',
      code: 'purchase_order',
      name: '采购订单',
      version: 1,
      config: buildMasterDetailConfig('tab'),
      fieldPermissions: {},
      permissions: ['lc:purchase_order:select', 'lc:purchase_order:update'],
    });

    renderRuntime('/lc/purchase_order/po-1');

    expect(await screen.findByText('编辑采购订单')).toBeInTheDocument();
    expect(await screen.findByDisplayValue('PO-2026-001')).toBeInTheDocument();
    expect(await screen.findByDisplayValue('工业传感器')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /保\s*存/ }));
    await waitFor(() => {
      expect(mocks.updateRecord).toHaveBeenCalledWith(
        'purchase_order',
        'po-1',
        expect.objectContaining({
          rowVersion: 1,
          order_no: 'PO-2026-001',
        }),
      );
    });
  });
});
