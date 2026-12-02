import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import type { PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import { applyComputeRulesSafe } from './runtimeUtils';
import LowCodeRuntimePage from './index';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  getRecord: vi.fn(),
  createRecord: vi.fn(),
  updateRecord: vi.fn(),
  deleteRecords: vi.fn(),
  queryOptions: vi.fn(),
  resolveParams: vi.fn(),
  pageWithSummary: vi.fn(),
  changeStatus: vi.fn(),
  executeAction: vi.fn(),
  exportCsv: vi.fn(),
  exportExcel: vi.fn(),
  getPrintData: vi.fn(),
  schemesList: vi.fn(),
  columnsGet: vi.fn(),
  printByForm: vi.fn(),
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
    resolveParams: mocks.resolveParams,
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
  createIdempotencyKey: () => 'test-p0-idem',
  createRecordWithPipeline: mocks.createRecord,
  updateRecordWithPipeline: mocks.updateRecord,
  deleteRecordsWithPipeline: mocks.deleteRecords,
  executeSingleAction: mocks.executeAction,
  executeBatchAction: mocks.executeAction,
  schemesApi: {
    list: mocks.schemesList,
    create: vi.fn(),
    update: vi.fn(),
    remove: vi.fn(),
  },
  columnsApi: {
    get: mocks.columnsGet,
    save: vi.fn(),
  },
  triggerBlobDownload: vi.fn(),
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    byForm: mocks.printByForm,
    getByCode: vi.fn(),
  },
}));

vi.mock('@/features/print/preview/PrintPreviewModal', () => ({
  PrintPreviewModal: () => null,
}));

vi.mock('sonner', () => ({
  toast: {
    success: vi.fn(),
    error: vi.fn(),
    info: vi.fn(),
    warning: vi.fn(),
  },
}));

const p0Config: PageConfig = {
  basic: {
    name: '采购入库单',
    code: 'pur_receipt_p0',
    category: 'business',
    storage: 'auto',
    layout: 'masterDetail',
    audit: 'none',
    openMode: 'drawer',
    drawer: { placement: 'right', size: 80 },
  },
  header: {
    columns: 2,
    fields: [
      {
        code: 'bill_no',
        label: '单据号',
        dataType: 'string',
        control: 'input',
        list: { show: true },
      },
      {
        code: 'warehouse_id',
        label: '仓库',
        dataType: 'string',
        control: 'lookup',
        list: { show: true },
        source: {
          type: 'page',
          pageCode: 'md_warehouse',
          valueField: 'id',
          labelField: 'name',
        },
      },
      {
        code: 'location_id',
        label: '库位',
        dataType: 'string',
        control: 'lookup',
        list: { show: true },
        source: {
          type: 'page',
          pageCode: 'md_location',
          valueField: 'id',
          labelField: 'name',
          requireParams: true,
          params: {
            warehouse_id: '{{warehouse_id}}',
            zone_type: 'const:normal',
          },
          fill: {
            location_code: 'code',
          },
        },
      },
      {
        code: 'location_code',
        label: '库位编码',
        dataType: 'string',
        control: 'input',
      },
      {
        code: 'supplier_id',
        label: '供应商',
        dataType: 'string',
        control: 'lookup',
        source: {
          type: 'page',
          pageCode: 'md_partner',
          valueField: 'id',
          labelField: 'name',
          fill: {
            supplier_level: 'credit_level',
          },
        },
      },
      {
        code: 'supplier_level',
        label: '供应商等级',
        dataType: 'string',
        control: 'input',
      },
      {
        code: 'vip_remark',
        label: 'VIP 备忘',
        dataType: 'string',
        control: 'input',
        form: {
          hiddenWhen: { '!=': [{ var: 'ref.supplier_id.is_vip' }, true] },
        },
      },
      {
        code: 'max_discount_note',
        label: '特批折扣说明',
        dataType: 'string',
        control: 'input',
        form: {
          readonlyWhen: { '<=': [{ var: 'param.po.max_discount' }, 0.1] },
        },
      },
    ],
  },
  details: [
    {
      code: 'items',
      title: '入库明细',
      kind: 'edit',
      allowAdd: true,
      allowDelete: true,
      fields: [
        {
          code: 'material_id',
          label: '品号',
          dataType: 'string',
          control: 'lookup',
          source: {
            type: 'page',
            pageCode: 'md_material',
            valueField: 'id',
            labelField: 'name',
          },
        },
        {
          code: 'lot_no',
          label: '批次号',
          dataType: 'string',
          control: 'input',
          form: {
            hiddenWhen: { '!=': [{ var: 'ref.material_id.is_lot_managed' }, true] },
          },
        },
        {
          code: 'qty',
          label: '数量',
          dataType: 'decimal',
          scale: 2,
          control: 'decimal',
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
      code: 'view',
      label: '查看',
      sort: 2,
      scope: 'row',
      handler: 'builtin.view',
      permission: 'select',
      enabled: true,
    },
  ],
  prints: [],
  menu: { parentId: '0', sort: 10, client: 'All' },
  rules: [
    {
      id: 'val-max-qty',
      type: 'validate',
      scope: { detail: 'items' },
      trigger: 'save',
      level: 'error',
      field: 'qty',
      message: '批次管控物料单行数量不能超过 100',
      logic: {
        or: [
          { '!=': [{ var: 'ref.material_id.is_lot_managed' }, true] },
          { '<=': [{ var: 'line.qty' }, 100] },
        ],
      },
    },
  ],
};

function renderPage() {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={qc}>
      <TooltipProvider>
        <MemoryRouter initialEntries={['/lc/pur_receipt_p0']}>
          <Routes>
            <Route path="/lc/:code" element={<LowCodeRuntimePage />} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('P0-B 运行时数据回显、page 级联过滤清空与 ref/param 实时联动', () => {
  beforeAll(() => {
    if (typeof globalThis.ResizeObserver === 'undefined') {
      globalThis.ResizeObserver = class ResizeObserver {
        observe() {}
        unobserve() {}
        disconnect() {}
      };
    }
    window.HTMLElement.prototype.scrollIntoView = vi.fn();
    if (!Element.prototype.hasPointerCapture) {
      Element.prototype.hasPointerCapture = () => false;
    }
    if (!Element.prototype.setPointerCapture) {
      Element.prototype.setPointerCapture = () => {};
    }
    if (!Element.prototype.releasePointerCapture) {
      Element.prototype.releasePointerCapture = () => {};
    }
  });

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      permissions: ['*'],
      user: {
        id: '1',
        tenantId: 'default',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: true,
        isTenantAdmin: false,
      },
    });

    const meta: RuntimeMetaDto = {
      pageId: '1',
      code: 'pur_receipt_p0',
      name: '采购入库单',
      version: 1,
      config: p0Config,
      fieldPermissions: {},
      permissions: [
        'lc:pur_receipt_p0:select',
        'lc:pur_receipt_p0:create',
        'lc:pur_receipt_p0:update',
      ],
    };
    mocks.getMeta.mockResolvedValue(meta);
    mocks.schemesList.mockResolvedValue([]);
    mocks.columnsGet.mockResolvedValue([]);
    mocks.printByForm.mockResolvedValue([]);

    // 列表返回超前50/100之外的雪花ID '999001' 和 '999002'，第一页 options 不包含它们
    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: 'rec-1',
          bill_no: 'PR-2026-001',
          warehouse_id: '999001',
          location_id: '999002',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
      summaries: {},
    });

    mocks.getRecord.mockResolvedValue({
      id: 'rec-1',
      bill_no: 'PR-2026-001',
      warehouse_id: '999001',
      location_id: '999002',
      location_code: 'L-OLD',
      supplier_id: 'sup-vip',
      supplier_level: 'A',
      items: [
        { id: 'row-1', material_id: 'mat-lot', lot_no: 'LOT-01', qty: 10 },
      ],
    });

    mocks.resolveParams.mockResolvedValue({
      'po.max_discount': 0.08,
    });

    mocks.queryOptions.mockImplementation(async (req: {
      source?: { pageCode?: string };
      values?: string[];
      params?: Record<string, unknown>;
    }) => {
      const target = req.source?.pageCode;
      const values = req.values;
      if (target === 'md_warehouse') {
        if (values?.includes('999001')) {
          return {
            items: [{ value: '999001', label: '冷链一号仓', raw: { id: '999001', name: '冷链一号仓' } }],
            total: 1,
          };
        }
        return {
          items: [
            { value: 'wh-1', label: '主仓库', raw: { id: 'wh-1', name: '主仓库' } },
            { value: 'wh-2', label: '备品仓', raw: { id: 'wh-2', name: '备品仓' } },
          ],
          total: 2,
        };
      }

      if (target === 'md_location') {
        if (values?.includes('999002')) {
          return {
            items: [
              {
                value: '999002',
                label: '冷链A区-01',
                raw: { id: '999002', name: '冷链A区-01', code: 'L-OLD' },
              },
            ],
            total: 1,
          };
        }
        const wh = String(req.params?.warehouse_id ?? '');
        if (wh === 'wh-1') {
          return {
            items: [
              { value: 'loc-1a', label: '主仓A01', raw: { id: 'loc-1a', name: '主仓A01', code: 'A01' } },
            ],
            total: 1,
          };
        }
        if (wh === 'wh-2') {
          return {
            items: [
              { value: 'loc-2a', label: '备品B01', raw: { id: 'loc-2a', name: '备品B01', code: 'B01' } },
            ],
            total: 1,
          };
        }
        return { items: [], total: 0 };
      }

      if (target === 'md_partner') {
        return {
          items: [
            {
              value: 'sup-vip',
              label: '华东核心供应商',
              raw: { id: 'sup-vip', name: '华东核心供应商', is_vip: true, credit_level: 'S' },
            },
            {
              value: 'sup-std',
              label: '普通供应商',
              raw: { id: 'sup-std', name: '普通供应商', is_vip: false, credit_level: 'B' },
            },
          ],
          total: 2,
        };
      }

      if (target === 'md_material') {
        if (values?.includes('mat-lot')) {
          return {
            items: [
              {
                value: 'mat-lot',
                label: '锂电池电芯',
                raw: { id: 'mat-lot', name: '锂电池电芯', is_lot_managed: true },
              },
            ],
            total: 1,
          };
        }
        return {
          items: [
            {
              value: 'mat-lot',
              label: '锂电池电芯',
              raw: { id: 'mat-lot', name: '锂电池电芯', is_lot_managed: true },
            },
            {
              value: 'mat-plain',
              label: '包装纸箱',
              raw: { id: 'mat-plain', name: '包装纸箱', is_lot_managed: false },
            },
          ],
          total: 2,
        };
      }

      return { items: [], total: 0 };
    });
  });

  it('列表与编辑弹窗应通过 values 回补超前50/100的引用名称，并解析 ref/param 联动规则', async () => {
    const user = userEvent.setup();
    renderPage();

    // 列表通过 values 回补解析雪花 ID 为中文名称，而非显示裸 ID
    expect(await screen.findByText('冷链一号仓')).toBeInTheDocument();
    expect(await screen.findByText('冷链A区-01')).toBeInTheDocument();
    expect(screen.queryByText('999001')).not.toBeInTheDocument();

    expect(mocks.queryOptions).toHaveBeenCalledWith(
      expect.objectContaining({
        source: expect.objectContaining({ pageCode: 'md_warehouse' }),
        values: ['999001'],
      }),
    );

    // 打开详情抽屉
    await user.click(screen.getByRole('button', { name: '查看' }));
    const dialog = await screen.findByRole('dialog');

    // 编辑抽屉中回显仓库、库位中文标签
    await waitFor(() => {
      expect(within(dialog).getByRole('combobox', { name: '仓库' })).toHaveTextContent(
        '冷链一号仓',
      );
      expect(within(dialog).getByRole('combobox', { name: '库位' })).toHaveTextContent(
        '冷链A区-01',
      );
    });

    // param.po.max_discount = 0.08 <= 0.1 -> readonlyWhen 生效，特批折扣说明变只读
    await waitFor(() => {
      expect(mocks.resolveParams).toHaveBeenCalledWith(
        'pur_receipt_p0',
        expect.objectContaining({ keys: ['po.max_discount'] }),
      );
      expect(within(dialog).getByLabelText('特批折扣说明')).toBeDisabled();
    });

    // ref.supplier_id.is_vip === true -> VIP 备忘显示；明细 ref.material_id.is_lot_managed === true -> 批次号显示
    await waitFor(() => {
      expect(within(dialog).getByLabelText('VIP 备忘')).toBeInTheDocument();
      expect(within(dialog).getByLabelText('入库明细-批次号-第1行')).toBeInTheDocument();
    });

    // 触发保存校验：qty 改为 150 > 100 且物料开启了批次管控 -> 客户端 ref.* validate 拦截
    const qtyInput = within(dialog).getByLabelText('入库明细-数量-第1行');
    await user.clear(qtyInput);
    await user.type(qtyInput, '150');
    await user.click(within(dialog).getByRole('button', { name: /保\s*存/ }));

    expect(
      await within(dialog).findByText('批次管控物料单行数量不能超过 100'),
    ).toBeInTheDocument();
    expect(mocks.updateRecord).not.toHaveBeenCalled();
  });

  it('page 数据源应按 requireParams 锁定与传参，且上游切换/清空时自动联动清空下游及 fill 派生字段', async () => {
    const user = userEvent.setup();
    renderPage();
    expect(await screen.findByText('PR-2026-001')).toBeInTheDocument();

    // 打开新增抽屉
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));
    const dialog = await screen.findByRole('dialog');

    // 上游仓库未选且 requireParams=true -> 库位处于禁用锁定状态
    const locCombo = within(dialog).getByRole('combobox', { name: '库位' });
    expect(locCombo).toBeDisabled();

    // 先选仓库 wh-1
    await user.click(within(dialog).getByRole('combobox', { name: '仓库' }));
    await user.click(await screen.findByRole('option', { name: /主仓库/ }));

    // 库位解锁并携带着 warehouse_id=wh-1 与解析后的 const 参数 zone_type='normal' 查询选项
    await waitFor(() => {
      expect(within(dialog).getByRole('combobox', { name: '库位' })).toBeEnabled();
      expect(mocks.queryOptions).toHaveBeenCalledWith(
        expect.objectContaining({
          source: expect.objectContaining({ pageCode: 'md_location' }),
          params: { warehouse_id: 'wh-1', zone_type: 'normal' },
        }),
      );
    });

    // 选库位 loc-1a -> 自动回填 location_code = 'A01'
    await user.click(within(dialog).getByRole('combobox', { name: '库位' }));
    await user.click(await screen.findByRole('option', { name: /主仓A01/ }));
    await waitFor(() => {
      expect(within(dialog).getByLabelText('库位编码')).toHaveValue('A01');
    });

    // 切换仓库为 wh-2 -> 下游库位与派生字段 location_code 自动清空！
    await user.click(within(dialog).getByRole('combobox', { name: '仓库' }));
    await user.click(await screen.findByRole('option', { name: /备品仓/ }));

    await waitFor(() => {
      expect(within(dialog).getByRole('combobox', { name: '库位' })).toHaveTextContent(
        '请选择库位',
      );
      expect(within(dialog).getByLabelText('库位编码')).toHaveValue('');
    });

    // 选择供应商 sup-std (is_vip=false) 后再清空或直接切为 VIP
    await user.click(within(dialog).getByRole('combobox', { name: '供应商' }));
    await user.click(await screen.findByRole('option', { name: /华东核心供应商/ }));
    await waitFor(() => {
      expect(within(dialog).getByLabelText('供应商等级')).toHaveValue('S');
      expect(within(dialog).getByLabelText('VIP 备忘')).toBeInTheDocument();
    });

    // 点开供应商下拉点击「清空选择」-> supplier_level 派生字段随之清空且 VIP 备忘隐藏
    await user.click(within(dialog).getByRole('combobox', { name: '供应商' }));
    await user.click(await screen.findByText('清空选择'));

    await waitFor(() => {
      expect(within(dialog).getByLabelText('供应商等级')).toHaveValue('');
      expect(within(dialog).queryByLabelText('VIP 备忘')).not.toBeInTheDocument();
    });
  });

  it('系统绑定订单表单修改数量与单价后自动计算明细金额与订单总额 (#55)', () => {
    const orderConfig: PageConfig = {
      basic: {
        code: 'pur_order',
        name: '采购订单',
        category: 'source',
        storage: 'system',
        systemSource: 'pur_order',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        fields: [
          {
            code: 'total_amount',
            label: '订单总额',
            dataType: 'decimal',
            precision: 18,
            scale: 4,
            control: 'decimal',
            form: { readonly: true },
          },
        ],
      },
      details: [
        {
          code: 'lines',
          title: '单据明细',
          kind: 'edit',
          minRows: 1,
          allowAdd: true,
          allowDelete: true,
          blankRow: true,
          fields: [
            { code: 'qty', label: '数量', dataType: 'decimal', precision: 18, scale: 6, control: 'decimal' },
            { code: 'unit_price', label: '单价', dataType: 'decimal', precision: 18, scale: 6, control: 'decimal' },
            { code: 'amount', label: '金额', dataType: 'decimal', precision: 18, scale: 4, control: 'decimal' },
          ],
        },
      ],
      actions: [],
      prints: [],
      rules: [],
      menu: {
        parentId: '0',
        sort: 1,
        client: 'Web',
      },
    };

    const result = applyComputeRulesSafe(
      orderConfig,
      { total_amount: 0 },
      {
        lines: [
          { qty: 4, unit_price: 50, amount: 0 },
          { qty: 2.5, unit_price: 20, amount: 0 },
        ],
      },
    );

    expect(result.details.lines[0].amount).toBe(200);
    expect(result.details.lines[1].amount).toBe(50);
    expect(result.header.total_amount).toBe(250);

    // 空白明细行在 qty/unit_price 均为空时不被写入 amount: 0，避免选单拉单误保留空白首行
    const blankRes = applyComputeRulesSafe(
      orderConfig,
      { total_amount: 0 },
      { lines: [{ qty: null, unit_price: null }] },
    );
    expect(blankRes.details.lines[0].amount).toBeUndefined();
  });
});
