import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { ApiClientError } from '@/shared/api/client';
import { compileListConfig, type FormDesign } from '@/shared/lowcode';
import LowCodeRuntimePage from './index';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  page: vi.fn(),
  getRecord: vi.fn(),
  createRecord: vi.fn(),
  updateRecord: vi.fn(),
  deleteRecords: vi.fn(),
  dictItemsByCode: vi.fn(),
  printTemplatesByForm: vi.fn(),
}));

vi.mock('./api', () => ({
  lowcodeRuntimeApi: {
    getMeta: mocks.getMeta,
    page: mocks.page,
    getRecord: mocks.getRecord,
    createRecord: mocks.createRecord,
    updateRecord: mocks.updateRecord,
    deleteRecords: mocks.deleteRecords,
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    byForm: mocks.printTemplatesByForm,
  },
}));

vi.mock('@/features/print/hiprintLoader', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/features/print/hiprintLoader')>();
  class MockPrintTemplate {
    getHtml(data?: unknown) {
      const list = Array.isArray(data) ? data : [data ?? {}];
      const root = document.createElement('div');
      root.className = 'hiprint-printTemplate';
      for (const item of list) {
        const rec = (item && typeof item === 'object' ? item : {}) as Record<string, unknown>;
        const paper = document.createElement('div');
        paper.className = 'hiprint-printPaper';
        paper.textContent = `${String(rec.order_no ?? '')} ${String(rec.status ?? '')}`.trim();
        root.appendChild(paper);
      }
      return { length: 1, 0: root, get: () => root };
    }
    print = vi.fn();
    toPdf = vi.fn(() => Promise.resolve());
    clear = vi.fn();
  }
  return {
    ...actual,
    loadHiprint: vi.fn(async () => ({
      hiprint: {
        init: vi.fn(),
        PrintTemplate: MockPrintTemplate,
        PrintElementTypeManager: { buildByHtml: vi.fn() },
      },
      defaultElementTypeProvider: class {},
      disAutoConnect: vi.fn(),
      $: (sel: unknown) => sel,
    })),
  };
});

vi.mock('@/app/http', () => ({
  dictApi: {
    itemsByCode: mocks.dictItemsByCode,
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

function buildPurchaseOrderDesign(): FormDesign {
  return {
    layout: { columns: 2, labelWidth: 100 },
    main: {
      code: 'purchase_order',
      name: '采购订单',
      fields: [
        {
          id: 'f-order-no',
          code: 'order_no',
          label: '采购单号',
          widget: 'input',
          dataType: 'string',
          length: 50,
          required: true,
          unique: true,
          list: { show: true, search: true, sortable: true, width: 150 },
        },
        {
          id: 'f-supplier',
          code: 'supplier',
          label: '供应商',
          widget: 'input',
          dataType: 'string',
          length: 100,
          required: true,
          list: { show: true, search: true, sortable: false, width: 160 },
        },
        {
          id: 'f-status',
          code: 'status',
          label: '订单状态',
          widget: 'select',
          dataType: 'dict',
          dictCode: 'po_status',
          list: { show: true, search: true, sortable: false, width: 120 },
        },
        {
          id: 'f-secret-cost',
          code: 'secret_cost',
          label: '内部成本',
          widget: 'number',
          dataType: 'decimal',
          precision: 12,
          scale: 2,
          list: { show: true, search: true, sortable: false, width: 120 },
        },
        {
          id: 'f-remark',
          code: 'remark',
          label: '备注说明',
          widget: 'textarea',
          dataType: 'text',
          list: { show: false, search: false, sortable: false },
        },
      ],
    },
    details: [
      {
        id: 'd-items',
        code: 'items',
        name: '采购明细',
        columns: [
          {
            id: 'c-item-name',
            code: 'item_name',
            label: '物料名称',
            widget: 'input',
            dataType: 'string',
            length: 100,
            required: true,
          },
          {
            id: 'c-qty',
            code: 'qty',
            label: '数量',
            widget: 'number',
            dataType: 'int',
            required: true,
          },
          {
            id: 'c-unit-price',
            code: 'unit_price',
            label: '单价',
            widget: 'number',
            dataType: 'decimal',
            precision: 10,
            scale: 2,
          },
        ],
      },
    ],
  };
}

function renderRuntimePage(
  ui: ReactNode,
  {
    initialEntry = '/lowcode/runtime/purchase_order',
    routePath = '/lowcode/runtime/:code',
  }: { initialEntry?: string; routePath?: string } = {},
) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <ConfigProvider locale={zhCN}>
        <AntdApp>
          <MemoryRouter initialEntries={[initialEntry]}>
            <Routes>
              <Route path={routePath} element={ui} />
            </Routes>
          </MemoryRouter>
        </AntdApp>
      </ConfigProvider>
    </QueryClientProvider>,
  );
}

describe('LowCodeRuntimePage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    const design = buildPurchaseOrderDesign();
    const listConfig = compileListConfig(design);

    mocks.getMeta.mockResolvedValue({
      formId: 'form-po-1',
      code: 'purchase_order',
      name: '采购订单',
      version: 1,
      designJson: JSON.stringify(design),
      listJson: JSON.stringify(listConfig),
      fieldPermissions: {
        secret_cost: 'Hidden',
      },
    });

    mocks.dictItemsByCode.mockImplementation(async (dictCode: string) => {
      if (dictCode === 'po_status') {
        return [
          {
            id: 'd-1',
            dictTypeId: 'dt-1',
            dictCode: 'po_status',
            label: '草稿',
            value: 'draft',
            color: 'default',
            sort: 1,
            status: 1,
          },
          {
            id: 'd-2',
            dictTypeId: 'dt-1',
            dictCode: 'po_status',
            label: '已审批',
            value: 'approved',
            color: 'success',
            sort: 2,
            status: 1,
          },
        ];
      }
      return [];
    });

    mocks.page.mockResolvedValue({
      items: [
        {
          id: 'po-1',
          order_no: 'PO-2026-001',
          supplier: '远景供应',
          status: 'draft',
          secret_cost: 999,
        },
        {
          id: 'po-2',
          order_no: 'PO-2026-002',
          supplier: '华星电子',
          status: 'approved',
          secret_cost: 888,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 10,
    });

    mocks.getRecord.mockResolvedValue({
      id: 'po-1',
      order_no: 'PO-2026-001',
      supplier: '远景供应',
      status: 'draft',
      items: [
        {
          id: 'item-1',
          item_name: '工业传感器',
          qty: 3,
          unit_price: 120,
        },
      ],
    });

    mocks.createRecord.mockResolvedValue({ id: 'po-3' });
    mocks.updateRecord.mockResolvedValue(undefined);
    mocks.deleteRecords.mockResolvedValue(undefined);
  });

  it('generates dynamic columns/search, hides Hidden fields, and gates action buttons by Auth permissions', async () => {
    useAuthStore.setState({
      permissions: ['lc:purchase_order:view'],
      user: {
        id: 'u-viewer',
        tenantId: 't-1',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderRuntimePage(<LowCodeRuntimePage />);

    // Wait for meta, dicts, and list rows to render
    expect(
      await screen.findByText('PO-2026-001', {}, { timeout: 4000 }),
    ).toBeInTheDocument();
    expect(await screen.findByText('草稿')).toBeInTheDocument();
    expect(await screen.findByText('已审批')).toBeInTheDocument();

    // Visible columns and search items exist
    expect(screen.getAllByText('采购单号').length).toBeGreaterThan(0);
    expect(screen.getAllByText('供应商').length).toBeGreaterThan(0);
    expect(screen.getAllByText('订单状态').length).toBeGreaterThan(0);

    // Hidden field must NOT appear in table columns or search form
    expect(screen.queryByText('内部成本')).not.toBeInTheDocument();

    // Auth-gated buttons must NOT render with only view permission
    expect(screen.queryByRole('button', { name: /新\s*增/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /批量删除/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /打\s*印/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
  });

  it('supports search filters, sorting, and print placeholder when lc:{code}:print is granted', async () => {
    const user = userEvent.setup();
    const onPrint = vi.fn();
    useAuthStore.setState({
      permissions: [
        'lc:purchase_order:view',
        'lc:purchase_order:add',
        'lc:purchase_order:edit',
        'lc:purchase_order:delete',
        'lc:purchase_order:print',
      ],
      user: {
        id: 'u-op',
        tenantId: 't-1',
        account: 'operator',
        name: 'Operator',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderRuntimePage(<LowCodeRuntimePage onPrint={onPrint} />);

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();

    // Submit search filter
    const orderNoSearchInput = screen.getByPlaceholderText('请输入采购单号');
    await user.type(orderNoSearchInput, 'PO-2026');
    await user.click(screen.getByRole('button', { name: /查\s*询/ }));

    await waitFor(() => {
      expect(mocks.page).toHaveBeenCalledWith(
        'purchase_order',
        expect.objectContaining({
          page: 1,
          pageSize: 10,
          filters: { order_no: 'PO-2026' },
        }),
      );
    });

    // Click sortable column header "采购单号"
    const columnHeaders = screen.getAllByRole('columnheader');
    const orderNoHeader = columnHeaders.find((el) =>
      el.textContent?.includes('采购单号'),
    );
    expect(orderNoHeader).toBeDefined();
    await user.click(orderNoHeader!);

    await waitFor(() => {
      expect(mocks.page).toHaveBeenCalledWith(
        'purchase_order',
        expect.objectContaining({
          sortBy: 'order_no',
          sortDesc: false,
        }),
      );
    });

    // Click toolbar print button
    const printButtons = screen.getAllByRole('button', { name: /打\s*印/ });
    await user.click(printButtons[0]);
    expect(onPrint).toHaveBeenCalledWith({ code: 'purchase_order', ids: [] });
  });

  it('creates and edits a master-detail purchase_order record via Formily drawer and surfaces 400 errors', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: [
        'lc:purchase_order:view',
        'lc:purchase_order:add',
        'lc:purchase_order:edit',
      ],
      user: {
        id: 'u-editor',
        tenantId: 't-1',
        account: 'editor',
        name: 'Editor',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderRuntimePage(<LowCodeRuntimePage />);

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();

    // 1. Open Create Drawer
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));
    const drawer = await screen.findByRole('dialog');
    expect(within(drawer).getByText('新增采购订单')).toBeInTheDocument();

    // Fill main fields inside Formily FormGrid
    const orderNoInput = within(drawer).getByPlaceholderText('请输入采购单号');
    const supplierInput = within(drawer).getByPlaceholderText('请输入供应商');
    await user.type(orderNoInput, 'PO-2026-003');
    await user.type(supplierInput, '星辰科技');

    // Add detail row in ArrayTable
    await user.click(within(drawer).getByRole('button', { name: /添加采购明细/ }));
    const itemNameInput = await within(drawer).findByPlaceholderText('请输入物料名称');
    const qtyInput = within(drawer).getByPlaceholderText('请输入数量');
    const unitPriceInput = within(drawer).getByPlaceholderText('请输入单价');

    await user.type(itemNameInput, '工业主板');
    await user.type(qtyInput, '5');
    await user.type(unitPriceInput, '200');

    // First submit triggers server 400 validation error
    mocks.createRecord.mockRejectedValueOnce(
      new ApiClientError('字段校验失败', 400, 400, null, [
        { field: 'order_no', message: '单号已存在' },
      ]),
    );

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    expect(await within(drawer).findByText('字段校验失败')).toBeInTheDocument();
    expect(within(drawer).getAllByText(/单号已存在/).length).toBeGreaterThan(0);

    // Fix order_no and submit again -> succeeds
    await user.clear(orderNoInput);
    await user.type(orderNoInput, 'PO-2026-099');
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.createRecord).toHaveBeenLastCalledWith('purchase_order', {
        order_no: 'PO-2026-099',
        supplier: '星辰科技',
        items: [
          {
            item_name: '工业主板',
            qty: 5,
            unit_price: 200,
          },
        ],
      });
    });

    // 2. Edit existing master-detail record
    const editButtons = await screen.findAllByRole('button', { name: /编\s*辑/ });
    await user.click(editButtons[0]);

    const editDrawer = await screen.findByRole('dialog');
    expect(within(editDrawer).getByText('编辑采购订单')).toBeInTheDocument();

    await waitFor(() => {
      expect(mocks.getRecord).toHaveBeenCalledWith('purchase_order', 'po-1');
    });

    const editSupplierInput = await within(editDrawer).findByDisplayValue('远景供应');
    expect(await within(editDrawer).findByDisplayValue('工业传感器')).toBeInTheDocument();

    await user.clear(editSupplierInput);
    await user.type(editSupplierInput, '远景供应链集团');

    await user.click(within(editDrawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.updateRecord).toHaveBeenCalledWith('purchase_order', 'po-1', {
        order_no: 'PO-2026-001',
        supplier: '远景供应链集团',
        status: 'draft',
        items: [
          {
            id: 'item-1',
            item_name: '工业传感器',
            qty: 3,
            unit_price: 120,
          },
        ],
      });
    });
  });

  it('supports batch delete confirmation and pathname fallback form code resolution', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: ['lc:purchase_order:view', 'lc:purchase_order:delete'],
      user: {
        id: 'u-deleter',
        tenantId: 't-1',
        account: 'deleter',
        name: 'Deleter',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    // Render on a static dynamic route without :code URL param to verify pathname fallback
    renderRuntimePage(<LowCodeRuntimePage />, {
      initialEntry: '/lowcode/runtime/purchase_order',
      routePath: '/lowcode/runtime/purchase_order',
    });

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();
    expect(mocks.getMeta).toHaveBeenCalledWith('purchase_order');

    // Select both rows via row checkboxes
    const checkboxes = screen.getAllByRole('checkbox');
    await user.click(checkboxes[1]);
    await user.click(checkboxes[2]);

    const batchDeleteBtn = screen.getByRole('button', { name: /批量删除 \(2\)/ });
    expect(batchDeleteBtn).toBeEnabled();
    await user.click(batchDeleteBtn);

    const confirmModal = await screen.findByRole('dialog');
    expect(
      within(confirmModal).getByText('确认批量删除', {
        selector: '.ant-modal-confirm-title',
      }),
    ).toBeInTheDocument();
    await user.click(within(confirmModal).getByRole('button', { name: /确认删除/ }));

    await waitFor(() => {
      expect(mocks.deleteRecords).toHaveBeenCalledWith('purchase_order', [
        'po-1',
        'po-2',
      ]);
    });
  });

  it('selects multiple records, picks from bound print templates, fetches details, and opens batch PrintPreviewModal', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: ['lc:purchase_order:view', 'lc:purchase_order:print'],
      user: {
        id: 'u-printer',
        tenantId: 't-1',
        account: 'printer',
        name: 'Printer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    mocks.printTemplatesByForm.mockResolvedValue([
      {
        id: 'tpl-po-a4',
        code: 'po_a4',
        name: '采购单 A4 标准版',
        paperType: 'A4',
        width: 210,
        height: 297,
        orientation: 'portrait',
        templateJson: JSON.stringify({
          panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
        }),
        status: 1,
      },
      {
        id: 'tpl-po-a5',
        code: 'po_a5',
        name: '采购单 A5 简版',
        paperType: 'A5',
        width: 148,
        height: 210,
        orientation: 'portrait',
        templateJson: JSON.stringify({
          panels: [{ index: 0, width: 148, height: 210, printElements: [] }],
        }),
        status: 1,
      },
    ]);

    mocks.getRecord.mockImplementation(async (_code: string, id: string) => {
      if (id === 'po-2') {
        return {
          id: 'po-2',
          order_no: 'PO-2026-002',
          supplier: '华星电子',
          status: 'approved',
          items: [{ id: 'item-2', item_name: '电源模块', qty: 5, unit_price: 200 }],
        };
      }
      return {
        id: 'po-1',
        order_no: 'PO-2026-001',
        supplier: '远景供应',
        status: 'draft',
        items: [{ id: 'item-1', item_name: '工业传感器', qty: 3, unit_price: 120 }],
      };
    });

    renderRuntimePage(<LowCodeRuntimePage />);

    expect(await screen.findByText('PO-2026-001')).toBeInTheDocument();

    // Select both rows
    const checkboxes = screen.getAllByRole('checkbox');
    await user.click(checkboxes[1]);
    await user.click(checkboxes[2]);

    const batchPrintBtn = screen.getByRole('button', { name: /打\s*印 \(2\)/ });
    await user.click(batchPrintBtn);

    await waitFor(() => {
      expect(mocks.printTemplatesByForm).toHaveBeenCalledWith('form-po-1');
    });

    // Multiple bound templates -> template picker modal opens
    const pickerDialog = await screen.findByRole('dialog');
    expect(within(pickerDialog).getByText('选择打印模板')).toBeInTheDocument();
    await user.click(within(pickerDialog).getByLabelText(/采购单 A5 简版/));
    await user.click(within(pickerDialog).getByRole('button', { name: /确认预览/ }));

    await waitFor(() => {
      expect(mocks.getRecord).toHaveBeenCalledWith('purchase_order', 'po-1');
      expect(mocks.getRecord).toHaveBeenCalledWith('purchase_order', 'po-2');
    });

    expect(await screen.findByText(/打印预览 - 采购单 A5 简版/)).toBeInTheDocument();
    expect(screen.getByText('共 2 份')).toBeInTheDocument();

    const previewCanvas = screen.getByTestId('print-preview-canvas');
    await waitFor(() => {
      expect(previewCanvas.textContent).toContain('PO-2026-001 草稿');
      expect(previewCanvas.textContent).toContain('PO-2026-002 已审批');
    });
  });
});
