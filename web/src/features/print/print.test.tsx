import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { PrintDesigner } from './designer/PrintDesigner';
import { PrintPreviewModal } from './preview/PrintPreviewModal';
import {
  buildPrintData,
  buildSampleDataFromFields,
} from './printDataBuilder';
import { printService, registerPrintPreviewHandler } from './printService';
import PrintTemplatesPage from './templates';
import type { PrintFormFieldsDto, PrintTemplateDto } from './types';

const apiMocks = vi.hoisted(() => ({
  page: vi.fn(),
  get: vi.fn(),
  getByCode: vi.fn(),
  byForm: vi.fn(),
  formFields: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  lowcodeFormsAll: vi.fn(),
}));

const hiprintSpies = vi.hoisted(() => ({
  design: vi.fn(),
  print: vi.fn(),
  toPdf: vi.fn(),
  setPaper: vi.fn(),
  zoom: vi.fn(),
  setFields: vi.fn(),
  update: vi.fn(),
  clear: vi.fn(),
  buildByHtml: vi.fn(),
  disAutoConnect: vi.fn(),
  lastTemplateJson: { panels: [{ index: 0, width: 210, height: 297, printElements: [] }] } as Record<string, unknown>,
}));

vi.mock('./api', () => ({
  printTemplatesApi: {
    page: apiMocks.page,
    get: apiMocks.get,
    getByCode: apiMocks.getByCode,
    byForm: apiMocks.byForm,
    formFields: apiMocks.formFields,
    create: apiMocks.create,
    update: apiMocks.update,
    remove: apiMocks.remove,
  },
}));

vi.mock('@/features/lowcode/forms/api', () => ({
  lowcodeFormsApi: {
    all: apiMocks.lowcodeFormsAll,
  },
}));

vi.mock('./hiprintLoader', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./hiprintLoader')>();

  class MockPrintTemplate {
    private tplJson: Record<string, unknown>;

    constructor(opts?: { template?: Record<string, unknown> }) {
      this.tplJson = opts?.template ?? {
        panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
      };
      hiprintSpies.lastTemplateJson = this.tplJson;
    }

    design(container: HTMLElement | string) {
      hiprintSpies.design(container);
      const el =
        typeof container === 'string'
          ? document.querySelector<HTMLElement>(container)
          : container;
      if (el) {
        const paper = document.createElement('div');
        paper.className = 'hiprint-printPaper design';
        paper.textContent = 'hiprint-design-paper';
        el.appendChild(paper);
      }
    }

    getHtml(data?: unknown) {
      const list = Array.isArray(data) ? data : [data ?? {}];
      const root = document.createElement('div');
      root.className = 'hiprint-printTemplate';

      for (const item of list) {
        const rec = (item && typeof item === 'object' ? item : {}) as Record<string, unknown>;
        const rows = Array.isArray(rec.items)
          ? (rec.items as Array<Record<string, unknown>>)
          : [];
        // Simulate pagination when detail rows exceed 5 per page, repeating <thead> on each page
        const pageChunks: Array<Array<Record<string, unknown>>> = [];
        if (rows.length > 5) {
          for (let i = 0; i < rows.length; i += 5) {
            pageChunks.push(rows.slice(i, i + 5));
          }
        } else {
          pageChunks.push(rows);
        }

        pageChunks.forEach((chunk, pageIndex) => {
          const paper = document.createElement('div');
          paper.className = 'hiprint-printPaper';
          paper.setAttribute('data-doc-order', String(rec.order_no ?? ''));
          paper.setAttribute('data-page', String(pageIndex + 1));

          const header = document.createElement('div');
          header.textContent = `${String(rec.order_no ?? '')} ${String(rec.status ?? '')}`.trim();
          paper.appendChild(header);

          if (chunk.length > 0) {
            const table = document.createElement('table');
            table.className = 'hiprint-printElement-tableTarget';
            const thead = document.createElement('thead');
            thead.innerHTML = '<tr><th>物料名称</th><th>数量</th></tr>';
            const tbody = document.createElement('tbody');
            for (const row of chunk) {
              const tr = document.createElement('tr');
              tr.innerHTML = `<td>${String(row.item_name ?? '')}</td><td>${String(row.qty ?? '')}</td>`;
              tbody.appendChild(tr);
            }
            table.appendChild(thead);
            table.appendChild(tbody);
            paper.appendChild(table);
          }

          root.appendChild(paper);
        });
      }

      return {
        length: 1,
        0: root,
        get: () => root,
      };
    }

    getJson() {
      return this.tplJson;
    }

    update(nextJson: Record<string, unknown>) {
      this.tplJson = nextJson;
      hiprintSpies.lastTemplateJson = nextJson;
      hiprintSpies.update(nextJson);
    }

    setPaper(paperTypeOrWidth: string | number, height?: number) {
      hiprintSpies.setPaper(paperTypeOrWidth, height);
    }

    zoom(scale: number) {
      hiprintSpies.zoom(scale);
    }

    setFields(fields: Array<{ text: string; field: string }>) {
      hiprintSpies.setFields(fields);
    }

    print(
      data?: unknown,
      options?: Record<string, unknown>,
      callbacks?: { callback?: () => void },
    ) {
      hiprintSpies.print(data, options, callbacks);
      callbacks?.callback?.();
    }

    toPdf(data?: unknown, fileName?: string, options?: Record<string, unknown>) {
      hiprintSpies.toPdf(data, fileName, options);
      return Promise.resolve();
    }

    clear() {
      hiprintSpies.clear();
    }
  }

  return {
    ...actual,
    loadHiprint: vi.fn(async () => ({
      hiprint: {
        init: vi.fn(),
        PrintTemplate: MockPrintTemplate,
        PrintElementTypeManager: {
          buildByHtml: hiprintSpies.buildByHtml,
        },
      },
      defaultElementTypeProvider: class {},
      disAutoConnect: hiprintSpies.disAutoConnect,
      $: (sel: unknown) => sel,
    })),
  };
});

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

function renderWithProviders(ui: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>{ui}</TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('printDataBuilder', () => {
  it('normalizes a single record into a one-element array and preserves detail arrays', () => {
    const record = {
      id: 'po-1',
      order_no: 'PO-2026-001',
      supplier: '远景供应',
      items: [
        { id: 'd-1', item_name: '工业传感器', qty: 3, unit_price: 120 },
        { id: 'd-2', item_name: '控制模块', qty: 2, unit_price: 450 },
      ],
    };

    const result = buildPrintData(record);

    expect(result).toHaveLength(1);
    expect(result[0]).toEqual(record);
    expect(result[0]).not.toBe(record);
    expect(result[0].items).not.toBe(record.items);
  });

  it('supports batch arrays and resolves dict codes on both main and detail fields', () => {
    const formFields: PrintFormFieldsDto = {
      formId: 'form-1',
      formCode: 'purchase_order',
      formName: '采购订单',
      mainFields: [
        { field: 'order_no', text: '采购单号', dataType: 'string' },
        { field: 'status', text: '订单状态', dataType: 'dict', dictCode: 'po_status' },
      ],
      detailTables: [
        {
          code: 'items',
          name: '采购明细',
          columns: [
            { field: 'item_name', text: '物料名称', dataType: 'string' },
            { field: 'unit', text: '单位', dataType: 'dict', dictCode: 'unit_type' },
          ],
        },
      ],
    };

    const dictMaps = {
      po_status: [
        { label: '草稿', value: 'draft' },
        { label: '已审批', value: 'approved' },
      ],
      unit_type: {
        pcs: '件',
        box: '箱',
      },
    };

    const records = [
      {
        order_no: 'PO-1',
        status: 'draft',
        items: [{ item_name: '传感器', unit: 'pcs' }],
      },
      {
        order_no: 'PO-2',
        status: 'approved',
        items: [{ item_name: '电源', unit: 'box' }],
      },
    ];

    const result = buildPrintData(records, dictMaps, { formFields });

    expect(result).toEqual([
      {
        order_no: 'PO-1',
        status: '草稿',
        items: [{ item_name: '传感器', unit: '件' }],
      },
      {
        order_no: 'PO-2',
        status: '已审批',
        items: [{ item_name: '电源', unit: '箱' }],
      },
    ]);
  });

  it('also resolves dict maps keyed directly by field name and multi-value dicts', () => {
    const result = buildPrintData(
      {
        status: 'draft',
        tags: ['urgent', 'vip'],
        items: [{ grade: 'A' }],
      },
      {
        status: { draft: '草稿' },
        tags: { urgent: '加急', vip: '重要' },
        'items.grade': { A: '优等品' },
      },
    );

    expect(result).toEqual([
      {
        status: '草稿',
        tags: '加急, 重要',
        items: [{ grade: '优等品' }],
      },
    ]);
  });

  it('returns empty array for null or undefined input', () => {
    expect(buildPrintData(null)).toEqual([]);
    expect(buildPrintData(undefined)).toEqual([]);
  });

  it('generates realistic sample data with multi-row detail arrays for pagination testing', () => {
    const formFields: PrintFormFieldsDto = {
      formId: 'form-1',
      formCode: 'purchase_order',
      formName: '采购订单',
      mainFields: [
        { field: 'order_no', text: '采购单号', dataType: 'string' },
        { field: 'order_date', text: '采购日期', dataType: 'date' },
        { field: 'total_amount', text: '总金额', dataType: 'decimal' },
        { field: 'status', text: '状态', dataType: 'dict', dictCode: 'po_status' },
      ],
      detailTables: [
        {
          code: 'items',
          name: '采购明细',
          columns: [
            { field: 'item_name', text: '物料名称', dataType: 'string' },
            { field: 'qty', text: '数量', dataType: 'int' },
            { field: 'unit_price', text: '单价', dataType: 'decimal' },
          ],
        },
      ],
    };

    const sample = buildSampleDataFromFields(null, formFields);

    expect(typeof sample.order_no).toBe('string');
    expect(sample.order_date).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(typeof sample.total_amount).toBe('number');
    expect(typeof sample.status).toBe('string');
    expect(Array.isArray(sample.items)).toBe(true);
    const items = sample.items as Array<Record<string, unknown>>;
    expect(items.length).toBeGreaterThanOrEqual(8);
    expect(items[0]).toHaveProperty('item_name');
    expect(typeof items[0].qty).toBe('number');
    expect(typeof items[0].unit_price).toBe('number');
  });
});

describe('PrintPreviewModal & printService', () => {
  const sampleTemplate: PrintTemplateDto = {
    id: 'tpl-1',
    code: 'po_print',
    name: '采购订单模板',
    paperType: 'A4',
    width: 210,
    height: 297,
    orientation: 'portrait',
    templateJson: JSON.stringify({
      panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
    }),
    status: 1,
  };

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders batch preview with repeating table headers across paginated pages and supports print / PDF actions', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();

    const batchRecords = [
      {
        order_no: 'PO-BATCH-1',
        status: 'draft',
        items: Array.from({ length: 7 }, (_, i) => ({
          item_name: `物料-${i + 1}`,
          qty: i + 1,
        })),
      },
      {
        order_no: 'PO-BATCH-2',
        status: 'approved',
        items: [{ item_name: '单行物料', qty: 10 }],
      },
    ];

    const { unmount } = renderWithProviders(
      <PrintPreviewModal
        open
        template={sampleTemplate}
        data={batchRecords}
        dictMaps={{ status: { draft: '草稿', approved: '已审批' } }}
        onClose={onClose}
      />,
    );

    expect(await screen.findByText('共 2 份')).toBeInTheDocument();
    const canvas = screen.getByTestId('print-preview-canvas');

    await waitFor(() => {
      expect(canvas.querySelectorAll('.hiprint-printPaper').length).toBe(3);
    });

    // Repeating <thead> across all 3 pages (2 pages for PO-BATCH-1 + 1 page for PO-BATCH-2)
    expect(canvas.querySelectorAll('thead').length).toBe(3);
    expect(canvas.textContent).toContain('PO-BATCH-1 草稿');
    expect(canvas.textContent).toContain('PO-BATCH-2 已审批');

    // Trigger Print and Export PDF
    await user.click(screen.getByRole('button', { name: /打\s*印/ }));
    expect(hiprintSpies.print).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: /导出 PDF/ }));
    await waitFor(() => {
      expect(hiprintSpies.toPdf).toHaveBeenCalledTimes(1);
    });

    // Unmount cleans up hiprint instance
    unmount();
    expect(hiprintSpies.clear).toHaveBeenCalled();
  });

  it('supports printService.preview and printService.print by templateCode', async () => {
    apiMocks.getByCode.mockResolvedValue(sampleTemplate);
    const handler = vi.fn();
    const unregister = registerPrintPreviewHandler(handler);

    try {
      await printService.preview('po_print', { order_no: 'PO-SVC-1' });
      expect(apiMocks.getByCode).toHaveBeenCalledWith('po_print');
      expect(handler).toHaveBeenCalledWith(
        expect.objectContaining({
          template: sampleTemplate,
          data: [{ order_no: 'PO-SVC-1' }],
        }),
      );

      await printService.print('po_print', [{ order_no: 'PO-SVC-2' }]);
      expect(hiprintSpies.print).toHaveBeenCalledWith(
        [{ order_no: 'PO-SVC-2' }],
        {},
        expect.any(Object),
      );
    } finally {
      unregister();
    }
  });
});

describe('PrintDesigner', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('mounts hiprint, renders palette & form fields, supports paper/zoom/add/save/import, and cleans up on unmount', async () => {
    const user = userEvent.setup();
    const onSave = vi.fn();

    const formFields: PrintFormFieldsDto = {
      formId: 'form-1',
      formCode: 'purchase_order',
      formName: '采购订单',
      mainFields: [
        { field: 'order_no', text: '采购单号', dataType: 'string' },
      ],
      detailTables: [
        {
          code: 'items',
          name: '采购明细',
          columns: [
            { field: 'item_name', text: '物料名称', dataType: 'string' },
            { field: 'qty', text: '数量', dataType: 'int' },
          ],
        },
      ],
    };

    const { unmount } = renderWithProviders(
      <PrintDesigner
        template={{
          id: 'tpl-1',
          code: 'po_print',
          name: '采购订单模板',
          paperType: 'A4',
          width: 210,
          height: 297,
          orientation: 'portrait',
          templateJson: JSON.stringify({
            panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
          }),
          status: 1,
        }}
        formFields={formFields}
        onSave={onSave}
      />,
    );

    await waitFor(() => {
      expect(hiprintSpies.design).toHaveBeenCalledTimes(1);
    });

    // Basic palette items (Ant Design inserts a space inside 2-character Chinese buttons)
    for (const pattern of [
      /^文\s*本$/,
      /^长文本$/,
      /^图\s*片$/,
      /^条形码$/,
      /^二维码$/,
      /^表\s*格$/,
      /^横\s*线$/,
      /^竖\s*线$/,
      /^矩\s*形$/,
    ]) {
      expect(screen.getByRole('button', { name: pattern })).toBeInTheDocument();
    }

    // Main fields and detail table
    expect(screen.getByText('采购单号')).toBeInTheDocument();
    expect(screen.getByText('采购明细')).toBeInTheDocument();

    // Add main field + detail table onto canvas
    await user.click(screen.getByRole('button', { name: /采购单号/ }));
    await user.click(screen.getByRole('button', { name: /插入明细表格/ }));
    expect(hiprintSpies.update).toHaveBeenCalledTimes(2);

    // Switch orientation to landscape and verify setPaper
    await user.click(screen.getByRole('tab', { name: '横向' }));
    expect(hiprintSpies.setPaper).toHaveBeenCalledWith(297, 210);

    // Zoom & Save
    await user.click(screen.getByRole('button', { name: '放大' }));
    expect(hiprintSpies.zoom).toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: /保\s*存/ }));
    expect(onSave).toHaveBeenCalledWith(
      expect.objectContaining({
        paperType: 'A4',
        width: 297,
        height: 210,
        orientation: 'landscape',
      }),
    );

    // Import JSON modal
    await user.click(screen.getByRole('button', { name: /导入 JSON/ }));
    const dialog = await screen.findByRole('dialog');
    const textarea = within(dialog).getByPlaceholderText(/粘贴 hiprint 模板 JSON/);
    await user.click(textarea);
    await user.paste('{"panels":[{"index":0,"width":148,"height":210,"paperType":"A5","printElements":[]}]}');
    await user.click(within(dialog).getByRole('button', { name: /导\s*入/ }));
    expect(hiprintSpies.update).toHaveBeenCalled();

    // Unmount cleans up hiprint instance and DOM
    const canvas = screen.getByTestId('hiprint-designer-canvas');
    expect(canvas.querySelector('.hiprint-printPaper')).not.toBeNull();
    unmount();
    expect(hiprintSpies.clear).toHaveBeenCalled();
  });
});

describe('PrintTemplatesPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();

    apiMocks.page.mockResolvedValue({
      items: [
        {
          id: 'tpl-1',
          code: 'po_print',
          name: '采购订单打印模板',
          paperType: 'A4',
          width: 210,
          height: 297,
          orientation: 'portrait',
          templateJson: JSON.stringify({
            panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
          }),
          sampleDataJson: JSON.stringify({
            order_no: 'PO-SAMPLE-001',
            items: [{ item_name: '工业传感器', qty: 2 }],
          }),
          fieldsJson: JSON.stringify({
            mainFields: [{ field: 'order_no', text: '采购单号', dataType: 'string' }],
            detailTables: [],
          }),
          lowCodeFormId: 'form-1',
          lowCodeFormName: '采购订单',
          status: 1,
          updatedAt: '2026-11-30 10:00:00',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    apiMocks.get.mockImplementation(async (id: string) => ({
      id,
      code: 'po_print',
      name: '采购订单打印模板',
      paperType: 'A4',
      width: 210,
      height: 297,
      orientation: 'portrait',
      templateJson: JSON.stringify({
        panels: [{ index: 0, width: 210, height: 297, printElements: [] }],
      }),
      sampleDataJson: JSON.stringify({
        order_no: 'PO-SAMPLE-001',
        items: [{ item_name: '工业传感器', qty: 2 }],
      }),
      lowCodeFormId: 'form-1',
      lowCodeFormName: '采购订单',
      status: 1,
    }));

    apiMocks.lowcodeFormsAll.mockResolvedValue([
      {
        id: 'form-1',
        code: 'purchase_order',
        name: '采购订单',
        status: 1,
        version: 1,
        designJson: '{}',
      },
    ]);

    apiMocks.formFields.mockResolvedValue({
      formId: 'form-1',
      formCode: 'purchase_order',
      formName: '采购订单',
      mainFields: [
        { field: 'order_no', text: '采购单号', dataType: 'string' },
      ],
      detailTables: [
        {
          code: 'items',
          name: '采购明细',
          columns: [
            { field: 'item_name', text: '物料名称', dataType: 'string' },
            { field: 'qty', text: '数量', dataType: 'int' },
          ],
        },
      ],
    });

    apiMocks.create.mockResolvedValue({
      id: 'tpl-2',
      code: 'po_new',
      name: '新模板',
      paperType: 'A4',
      width: 210,
      height: 297,
      orientation: 'portrait',
      templateJson: '{}',
      status: 1,
    });
  });

  it('gates add/edit/delete buttons by Auth permissions', async () => {
    useAuthStore.setState({
      permissions: ['print:template:view'],
      user: {
        id: 'u-1',
        tenantId: 't-1',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderWithProviders(<PrintTemplatesPage />);

    expect(await screen.findByText('采购订单打印模板')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新增模板/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /设\s*计/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /编\s*辑/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删\s*除/ })).not.toBeInTheDocument();
    // Preview and Export remain accessible
    expect(screen.getByRole('button', { name: /预\s*览/ })).toBeInTheDocument();
  });

  it('creates template bound to LowCode form (auto-populating fieldsJson) and opens Designer & Preview', async () => {
    const user = userEvent.setup();
    useAuthStore.setState({
      permissions: [
        'print:template:view',
        'print:template:add',
        'print:template:edit',
        'print:template:delete',
      ],
      user: {
        id: 'u-admin',
        tenantId: 't-1',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    renderWithProviders(<PrintTemplatesPage />);

    expect(await screen.findByText('采购订单打印模板')).toBeInTheDocument();

    // 1. Open Create Modal, bind LowCode form -> auto-populates fieldsJson & sampleDataJson
    await user.click(screen.getByRole('button', { name: /新增模板/ }));
    const createModal = await screen.findByRole('dialog');
    await user.type(within(createModal).getByPlaceholderText('例如：采购订单打印模板'), '采购单A5');
    await user.type(within(createModal).getByPlaceholderText('例如：purchase_order_print'), 'po_a5_tpl');

    const formCombo = within(createModal).getByRole('combobox', {
      name: /关联低代码表单/,
    });
    await user.click(formCombo);
    const formOption = await screen.findByText('采购订单 (purchase_order)');
    await user.click(formOption);

    await waitFor(() => {
      expect(apiMocks.formFields).toHaveBeenCalledWith('form-1');
    });

    await user.click(within(createModal).getByRole('button', { name: /确\s*定/ }));
    await waitFor(() => {
      expect(apiMocks.create).toHaveBeenCalledWith(
        expect.objectContaining({
          code: 'po_a5_tpl',
          name: '采购单A5',
          lowCodeFormId: 'form-1',
          fieldsJson: expect.stringContaining('order_no'),
          sampleDataJson: expect.stringContaining('items'),
        }),
      );
    });

    // 2. Open Preview Modal from row
    await user.click(screen.getByRole('button', { name: /预\s*览/ }));
    expect(await screen.findByText(/打印预览 - 采购订单打印模板/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '关闭预览' }));

    // 3. Open Designer Drawer from row
    await user.click(screen.getByRole('button', { name: /设\s*计/ }));
    expect(await screen.findByText(/设计打印模板：采购订单打印模板/)).toBeInTheDocument();
    expect(await screen.findByTestId('print-designer')).toBeInTheDocument();
  }, 15000);
});
