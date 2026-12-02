import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { toast } from 'sonner';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { ApiClientError } from '@/shared/api/client';
import type { PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import LowCodeRuntimePage from './index';
import * as runtimeApiActual from './runtimeApi';
import type {
  PullCandidatesResponse,
  TraceResponse,
  TransitionConvertResponse,
  TransitionRuleDto,
} from './runtimeApi';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  pageWithSummary: vi.fn(),
  getRecord: vi.fn(),
  queryOptions: vi.fn(),
  createRecordWithPipeline: vi.fn(),
  updateRecordWithPipeline: vi.fn(),
  deleteRecordsWithPipeline: vi.fn(),
  executeSingleAction: vi.fn(),
  executeBatchAction: vi.fn(),
  getPageTransitions: vi.fn(),
  pullCandidates: vi.fn(),
  convertDocument: vi.fn(),
  getDocTrace: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    getMeta: mocks.getMeta,
    page: mocks.pageWithSummary,
    getRecord: mocks.getRecord,
    createRecord: mocks.createRecordWithPipeline,
    updateRecord: mocks.updateRecordWithPipeline,
    deleteRecords: mocks.deleteRecordsWithPipeline,
    queryOptions: mocks.queryOptions,
  },
}));

vi.mock('./runtimeApi', async () => {
  const actual = await vi.importActual<typeof runtimeApiActual>('./runtimeApi');
  return {
    ...actual,
    runtimeStep2Api: {
      ...actual.runtimeStep2Api,
      pageWithSummary: mocks.pageWithSummary,
      executeAction: mocks.executeBatchAction,
      exportCsv: vi.fn().mockResolvedValue(new Blob()),
      exportExcel: vi.fn().mockResolvedValue(new Blob()),
      getPrintData: vi.fn().mockResolvedValue([]),
      getPageTransitions: mocks.getPageTransitions,
      pullCandidates: mocks.pullCandidates,
      convertDocument: mocks.convertDocument,
      getDocTrace: mocks.getDocTrace,
    },
    createRecordWithPipeline: mocks.createRecordWithPipeline,
    updateRecordWithPipeline: mocks.updateRecordWithPipeline,
    deleteRecordsWithPipeline: mocks.deleteRecordsWithPipeline,
    executeSingleAction: mocks.executeSingleAction,
    executeBatchAction: mocks.executeBatchAction,
    getPageTransitions: mocks.getPageTransitions,
    pullCandidates: mocks.pullCandidates,
    convertDocument: mocks.convertDocument,
    getDocTrace: mocks.getDocTrace,
    schemesApi: {
      list: vi.fn().mockResolvedValue([]),
      create: vi.fn(),
      update: vi.fn(),
      remove: vi.fn(),
    },
    columnsApi: {
      get: vi.fn().mockResolvedValue({
        pageId: 'p-wp5',
        pageCode: 'delivery_order',
        columns: [],
        showSystemFields: false,
      }),
      save: vi.fn(),
    },
    triggerBlobDownload: vi.fn(),
  };
});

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
  window.HTMLElement.prototype.hasPointerCapture = vi.fn().mockReturnValue(false);
  window.HTMLElement.prototype.setPointerCapture = vi.fn();
  window.HTMLElement.prototype.releasePointerCapture = vi.fn();
});

function LocationSpy() {
  const location = useLocation();
  return <div data-testid="current-pathname">{location.pathname}</div>;
}

function buildDeliveryConfig(): PageConfig {
  return {
    basic: {
      code: 'delivery_order',
      name: '发货单',
      category: 'business',
      storage: 'auto',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 80 },
      progress: { done: { '>=': [{ var: 'done' }, { var: 'plan' }] } },
    },
    header: {
      columns: 2,
      fields: [
        {
          code: 'doc_no',
          label: '发货单号',
          dataType: 'string',
          length: 64,
          control: 'serial',
          list: { show: true },
        },
        {
          code: 'customer_name',
          label: '客户名称',
          dataType: 'string',
          length: 100,
          control: 'input',
          required: true,
          list: { show: true },
        },
        {
          code: 'plan_total',
          label: '计划总量',
          dataType: 'decimal',
          control: 'decimal',
          slot: 'plan',
          list: { show: true },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '发货明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        blankRow: true,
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
          {
            code: 'plan_qty',
            label: '计划发货数',
            dataType: 'decimal',
            control: 'decimal',
            slot: 'plan',
            required: true,
            list: { show: true },
          },
          {
            code: 'done_qty',
            label: '已回写数',
            dataType: 'decimal',
            control: 'decimal',
            slot: 'done',
            list: { show: true },
          },
        ],
      },
    ],
    actions: [
      { code: 'new', label: '新增', sort: 1, scope: 'toolbar', handler: 'builtin.new', permission: 'create', enabled: true },
      { code: 'edit', label: '编辑', sort: 2, scope: 'row', handler: 'builtin.edit', permission: 'update', enabled: true },
      { code: 'view', label: '查看', sort: 3, scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true },
      {
        code: 'convert_wo',
        label: '下推工单',
        sort: 4,
        scope: 'row',
        handler: 'convert',
        permission: 'create',
        targetPage: 'work_order',
        transitionRule: 'del_to_wo',
        enabled: true,
      },
    ],
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 10, client: 'Web' },
  };
}

function buildWorkOrderConfig(): PageConfig {
  return {
    basic: {
      code: 'work_order',
      name: '生产工单',
      category: 'business',
      storage: 'auto',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'tab',
    },
    header: {
      columns: 2,
      fields: [
        { code: 'wo_no', label: '工单号', dataType: 'string', control: 'serial', list: { show: true } },
        { code: 'customer_name', label: '客户名称', dataType: 'string', control: 'input', list: { show: true } },
      ],
    },
    details: [
      {
        code: 'items',
        title: '工单明细',
        kind: 'edit',
        allowAdd: true,
        allowDelete: true,
        fields: [
          { code: 'sku', label: '物料编码', dataType: 'string', control: 'input' },
          { code: 'qty', label: '数量', dataType: 'decimal', control: 'decimal', slot: 'plan' },
        ],
      },
    ],
    actions: [],
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 20, client: 'Web' },
  };
}

function renderApp(initialEntry = '/lc/delivery_order', ui?: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  const element = ui ?? <LowCodeRuntimePage />;
  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={100}>
        <MemoryRouter initialEntries={[initialEntry]}>
          <LocationSpy />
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

describe('WP5 Wave 5B Runtime Flow (Pull / Convert / Trace / Override / NoSource / Progress)', () => {
  const pullTransitionRules: TransitionRuleDto[] = [
    {
      id: 'tr-1',
      code: 'so_to_delivery',
      name: '销售订单拉单发货',
      sourcePage: 'sales_order',
      targetPage: 'delivery_order',
      enabled: true,
      sort: 1,
      configJson: '',
      config: {
        code: 'so_to_delivery',
        name: '销售订单拉单发货',
        enabled: true,
        sources: [{ page: 'sales_order', detail: 'items' }],
        target: { page: 'delivery_order', detail: 'items', slot: 'plan' },
        remaining: { plus: ['order_qty'], minus: ['delivered_qty'] },
        trigger: { mode: 'manualPull' },
        requireSourceStatus: 'audited',
        fieldMap: {
          head: { customer_name: 'head.customer_name' },
          line: { sku: 'line.sku' },
        },
        targetStatus: 'draft',
        onIncomplete: 'fail',
        overLimit: { mode: 'forbid' },
        overrideWithReason: true,
        sourceRequired: true,
        supersede: false,
        writebacks: [],
      },
    },
    {
      id: 'tr-2',
      code: 'del_to_wo_wb',
      name: '发货回写保护',
      sourcePage: 'delivery_order',
      targetPage: 'work_order',
      enabled: true,
      sort: 2,
      configJson: '',
      config: {
        code: 'del_to_wo_wb',
        name: '发货回写保护',
        enabled: true,
        sources: [{ page: 'delivery_order', detail: 'items' }],
        target: { page: 'work_order', detail: 'items', slot: 'plan' },
        remaining: { plus: ['plan_qty'], minus: ['done_qty'] },
        trigger: { mode: 'convert' },
        requireSourceStatus: 'audited',
        fieldMap: { head: {}, line: {} },
        targetStatus: 'draft',
        onIncomplete: 'fail',
        overLimit: { mode: 'forbid' },
        overrideWithReason: false,
        sourceRequired: false,
        supersede: false,
        writebacks: [
          {
            page: 'delivery_order',
            detail: 'items',
            field: 'done_qty',
            via: 'source',
            op: 'add',
            from: 'plan',
            on: 'saved',
          },
        ],
      },
    },
  ];

  const candidateResponse: PullCandidatesResponse = {
    items: [
      {
        ruleCode: 'so_to_delivery',
        ruleName: '销售订单拉单发货',
        sourcePage: 'sales_order',
        sourceDetail: 'items',
        sourceId: 'so-1',
        sourceLineId: 'sol-1',
        sourceDocNo: 'SO-2026-001',
        docStatus: 2,
        sourceHeader: { customer_name: '华科精密' },
        sourceLine: { id: 'sol-1', sku: 'MAT-A', material_id: '1990011223344556601', order_qty: 10, delivered_qty: 4 },
        sourceFieldTitles: { sku: '料号', material_id: '品号', order_qty: '订单数量', delivered_qty: '已发数量' },
        sourceLineLabels: { material_id: '磷酸铁锂电芯' },
        baseRemaining: 6,
        limitValues: [6],
        effectiveRemaining: 6,
        limitSummary: '来源余量 6，叠加 limits[] 约束最小值 6',
        previewHead: {},
        previewLine: {},
      },
      {
        ruleCode: 'so_to_delivery',
        ruleName: '销售订单拉单发货',
        sourcePage: 'sales_order',
        sourceDetail: 'items',
        sourceId: 'so-2',
        sourceLineId: 'sol-2',
        sourceDocNo: 'SO-2026-002',
        docStatus: 2,
        sourceHeader: { customer_name: '华科精密' },
        sourceLine: { id: 'sol-2', sku: 'MAT-B', order_qty: 12, delivered_qty: 2 },
        baseRemaining: 10,
        limitValues: [],
        effectiveRemaining: 10,
        limitSummary: null,
        previewHead: {},
        previewLine: {},
      },
    ],
    total: 2,
    page: 1,
    pageSize: 100,
  };

  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lc:delivery_order:select',
        'lc:delivery_order:create',
        'lc:delivery_order:update',
        'lc:delivery_order:action:override',
        'lc:work_order:select',
        'lc:work_order:create',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'planner',
        name: '计划员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    const deliveryMeta: RuntimeMetaDto = {
      pageId: 'p-del',
      code: 'delivery_order',
      name: '发货单',
      version: 1,
      config: buildDeliveryConfig(),
      fieldPermissions: {},
      permissions: [
        'lc:delivery_order:select',
        'lc:delivery_order:create',
        'lc:delivery_order:update',
        'lc:delivery_order:action:override',
      ],
    };

    const woMeta: RuntimeMetaDto = {
      pageId: 'p-wo',
      code: 'work_order',
      name: '生产工单',
      version: 1,
      config: buildWorkOrderConfig(),
      fieldPermissions: {},
      permissions: ['lc:work_order:select', 'lc:work_order:create'],
    };

    mocks.getMeta.mockImplementation(async (pageCode: string) =>
      pageCode === 'work_order' ? woMeta : deliveryMeta,
    );

    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: 'del-1',
          version: 1,
          docStatus: 0,
          progress: 0,
          noSource: true,
          doc_no: 'DEL-001',
          customer_name: '华科精密',
          plan_total: 0,
        },
        {
          id: 'del-2',
          version: 2,
          docStatus: 2,
          progress: 1,
          noSource: false,
          doc_no: 'DEL-002',
          customer_name: '天工制造',
          plan_total: 20,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 15,
      summary: {},
    });

    mocks.getRecord.mockImplementation(async (pageCode: string, id: string) => {
      if (pageCode === 'work_order') {
        return {
          id,
          version: 1,
          docStatus: 1,
          progress: 0,
          wo_no: 'WO-088',
          customer_name: '天工制造',
          items: [{ id: 'wl-1', sku: 'MAT-B', qty: 10 }],
        };
      }
      return {
        id,
        version: 1,
        docStatus: 0,
        progress: 0,
        noSource: id === 'del-1',
        doc_no: id === 'del-1' ? 'DEL-001' : 'DEL-002',
        customer_name: id === 'del-1' ? '华科精密' : '天工制造',
        plan_total: id === 'del-1' ? 0 : 20,
        items: [
          {
            id: 'dl-1',
            sku: 'MAT-A',
            plan_qty: id === 'del-1' ? 0 : 20,
            done_qty: 4,
          },
        ],
      };
    });

    mocks.queryOptions.mockResolvedValue({ items: [], total: 0 });
    mocks.getPageTransitions.mockResolvedValue(pullTransitionRules);
    mocks.pullCandidates.mockResolvedValue(candidateResponse);
    mocks.createRecordWithPipeline.mockResolvedValue({ id: 'del-new' });
    mocks.updateRecordWithPipeline.mockResolvedValue({ id: 'del-1' });
  });

  it('supports manualPull multi-source sequential allocation, fieldMap prefill, sourceLink.lineLinks, and overrideReason submission', async () => {
    const user = userEvent.setup();
    renderApp('/lc/delivery_order');

    expect(await screen.findByText('DEL-001')).toBeInTheDocument();

    // 打开新增抽屉，工具栏与明细表上方均应出现“选单”按钮
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));
    const detailDrawer = await screen.findByRole('dialog');
    const pullBtns = await within(detailDrawer).findAllByRole('button', {
      name: /选单/,
    });
    expect(pullBtns.length).toBeGreaterThanOrEqual(2);

    // 1. 打开选单弹窗，跨两张来源单勾选并按选择顺序分摊 11
    await user.click(pullBtns[0]);
    const pullDialog = await screen.findByRole('dialog', { name: '选单带入' });
    expect(within(pullDialog).getByRole('columnheader', { name: '瓶颈说明' })).toBeInTheDocument();
    expect(within(pullDialog).queryByRole('columnheader', { name: /limits\s*瓶颈说明/i })).not.toBeInTheDocument();
    expect(await within(pullDialog).findByText('SO-2026-001')).toBeInTheDocument();
    expect(within(pullDialog).getByText('品号: 磷酸铁锂电芯')).toBeInTheDocument();
    expect(within(pullDialog).queryByText(/1990011223344556601/)).not.toBeInTheDocument();
    expect(within(pullDialog).getByText('SO-2026-002')).toBeInTheDocument();
    expect(
      within(pullDialog).getByText(/来源余量 6，叠加 limits\[\] 约束最小值 6/),
    ).toBeInTheDocument();

    await user.click(
      within(pullDialog).getByRole('checkbox', {
        name: /选择来源行 SO-2026-001/,
      }),
    );
    await user.click(
      within(pullDialog).getByRole('checkbox', {
        name: /选择来源行 SO-2026-002/,
      }),
    );

    const totalInput = within(pullDialog).getByLabelText('本次总数量');
    await user.clear(totalInput);
    await user.type(totalInput, '11');
    await user.click(
      within(pullDialog).getByRole('button', { name: '按选择顺序分摊' }),
    );

    const qtyInput1 = within(pullDialog).getByLabelText(
      /拉取数量 SO-2026-001/,
    ) as HTMLInputElement;
    const qtyInput2 = within(pullDialog).getByLabelText(
      /拉取数量 SO-2026-002/,
    ) as HTMLInputElement;
    expect(qtyInput1.value).toBe('6');
    expect(qtyInput2.value).toBe('5');

    // 再测试超额输入高亮提示
    await user.clear(qtyInput2);
    await user.type(qtyInput2, '14');
    expect(
      within(pullDialog).getByText('拉取数量超出可用余量'),
    ).toBeInTheDocument();
    expect(within(pullDialog).getByText('超出可用余量 (10)')).toBeInTheDocument();

    // 确定带入：按 fieldMap 预填客户名称、物料编码与数量
    await user.click(within(pullDialog).getByRole('button', { name: '确定带入' }));
    expect(
      await within(detailDrawer).findByDisplayValue('华科精密'),
    ).toBeInTheDocument();
    expect(within(detailDrawer).getByDisplayValue('MAT-A')).toBeInTheDocument();
    expect(within(detailDrawer).getByDisplayValue('MAT-B')).toBeInTheDocument();

    // 2. 点击保存：先触发服务端 422 超额放行原因弹窗 -> 填写 overrideReason 后重试成功
    mocks.createRecordWithPipeline
      .mockRejectedValueOnce(
        new ApiClientError(
          '第 2 行剩余可转 10，申请数量 14 超出上限（超额放行请填写原因）',
          422,
          422,
        ),
      )
      .mockResolvedValueOnce({ id: 'del-new' });

    await user.click(within(detailDrawer).getByRole('button', { name: /保\s*存/ }));

    const overrideDialog = await screen.findByRole('dialog', {
      name: /超额放行确认/,
    });
    await user.type(
      within(overrideDialog).getByLabelText('超额原因'),
      '客户加急追加排产',
    );
    await user.click(
      within(overrideDialog).getByRole('button', { name: '确认放行' }),
    );

    await waitFor(() => {
      expect(mocks.createRecordWithPipeline).toHaveBeenLastCalledWith(
        'delivery_order',
        expect.objectContaining({
          customer_name: '华科精密',
          overrideReason: '客户加急追加排产',
          sourceLink: {
            fromPage: 'sales_order',
            fromId: 'so-1',
            fromLineId: null,
            qty: 20,
            ruleCode: 'so_to_delivery',
            action: 'pull',
            lineLinks: [
              { fromId: 'so-1', fromLineId: 'sol-1', targetRowIndex: 0, qty: 6 },
              { fromId: 'so-2', fromLineId: 'sol-2', targetRowIndex: 1, qty: 14 },
            ],
          },
        }),
      );
    });
  }, 15000);

  it('supports convert action with splitTargetId toast & auto-navigation, and DocTraceDrawer direction/depth/node navigation', async () => {
    const user = userEvent.setup();
    const toastSpy = vi.spyOn(toast, 'success');
    const convertRes: TransitionConvertResponse = {
      ruleCode: 'del_to_wo',
      targetPage: 'work_order',
      targetId: 'wo-88',
      targetDocNo: 'WO-088',
      targetDocStatus: 1,
      splitTargetPage: 'split_order',
      splitTargetId: 'sp-99',
      splitTargetDocNo: 'SP-099',
    };
    mocks.convertDocument.mockResolvedValueOnce(convertRes);

    const traceBoth: TraceResponse = {
      root: {
        nodeKey: 'delivery_order:del-1',
        pageCode: 'delivery_order',
        pageName: '发货单',
        recordId: 'del-1',
        docNo: 'DEL-001',
        title: '发货单 DEL-001',
        docStatus: 0,
        progress: 0,
        noSource: true,
        isSuperseded: false,
        qty: 0,
        depth: 0,
        direction: 'root',
      },
      isNoSource: true,
      nodes: [],
      edges: [],
      groupsByPage: {
        delivery_order: {
          pageCode: 'delivery_order',
          pageName: '发货单',
          count: 1,
          items: [
            {
              nodeKey: 'delivery_order:del-1',
              pageCode: 'delivery_order',
              pageName: '发货单',
              recordId: 'del-1',
              docNo: 'DEL-001',
              title: '发货单 DEL-001',
              docStatus: 0,
              progress: 0,
              noSource: true,
              isSuperseded: false,
              qty: 0,
              depth: 0,
              direction: 'root',
            },
          ],
        },
        work_order: {
          pageCode: 'work_order',
          pageName: '生产工单',
          count: 1,
          items: [
            {
              nodeKey: 'work_order:wo-88',
              pageCode: 'work_order',
              pageName: '生产工单',
              recordId: 'wo-88',
              docNo: 'WO-088',
              title: '生产工单 WO-088',
              docStatus: 2,
              progress: 1,
              noSource: false,
              isSuperseded: true,
              qty: 12,
              depth: 1,
              direction: 'down',
            },
          ],
        },
      },
    };
    mocks.getDocTrace.mockResolvedValue(traceBoth);

    renderApp('/lc/delivery_order');
    expect(await screen.findByText('DEL-001')).toBeInTheDocument();

    // 1. 打开追溯抽屉：展示根节点无源徽标、按页分组、已被替代徽标与关联数量，支持方向/深度切换与节点跳转
    const row1 = screen.getByText('DEL-001').closest('tr')!;
    await user.click(within(row1).getByRole('button', { name: '上下游追溯' }));

    await waitFor(() => {
      expect(mocks.getDocTrace).toHaveBeenCalledWith(
        'delivery_order',
        'del-1',
        'both',
        3,
      );
    });

    const traceDrawer = await screen.findByRole('dialog');
    expect(within(traceDrawer).getByText('生产工单')).toBeInTheDocument();
    expect(within(traceDrawer).getByText('WO-088')).toBeInTheDocument();
    expect(within(traceDrawer).getByText('已被替代')).toBeInTheDocument();
    expect(within(traceDrawer).getByText('关联数量：12')).toBeInTheDocument();

    // 切换方向为上查 & 深度为 5
    await user.click(within(traceDrawer).getByRole('button', { name: '仅上查' }));
    await waitFor(() => {
      expect(mocks.getDocTrace).toHaveBeenCalledWith(
        'delivery_order',
        'del-1',
        'up',
        3,
      );
    });

    await user.click(within(traceDrawer).getByLabelText('追溯深度'));
    await user.click(await screen.findByRole('option', { name: '5 层' }));
    await waitFor(() => {
      expect(mocks.getDocTrace).toHaveBeenCalledWith(
        'delivery_order',
        'del-1',
        'up',
        5,
      );
    });

    // 点击节点跳转 /lc/work_order/wo-88
    await user.click(within(traceDrawer).getByText('WO-088'));
    await waitFor(() => {
      expect(screen.getByTestId('current-pathname').textContent).toBe(
        '/lc/work_order/wo-88',
      );
    });

    // 2. 回到列表测试 convert 下推：提示目标单 + 拆分单并跳转
    renderApp('/lc/delivery_order');
    const del2Row = (await screen.findByText('DEL-002')).closest('tr')!;
    await user.click(within(del2Row).getByRole('button', { name: '下推工单' }));

    await waitFor(() => {
      expect(mocks.convertDocument).toHaveBeenCalledWith(
        'delivery_order',
        'del-2',
        { transitionRule: 'del_to_wo', targetPage: 'work_order' },
      );
    });
    expect(toastSpy).toHaveBeenCalledWith(
      expect.stringMatching(/WO-088.*SP-099/),
    );
    await waitFor(() => {
      expect(screen.getAllByTestId('current-pathname').some((el) => el.textContent === '/lc/work_order/wo-88')).toBe(true);
    });
  }, 15000);

  it('displays noSource badge & filter, shows "—" progress when plan <= 0, and locks writeback-only-writer slot fields in form', async () => {
    const user = userEvent.setup();
    renderApp('/lc/delivery_order');

    expect(await screen.findByText('DEL-001')).toBeInTheDocument();

    // 1. DEL-001 (noSource=true, plan_total=0) -> 列表展示“无源”徽标与“—”进度；DEL-002 (plan_total=20, progress=1) -> “部分执行”
    const row1 = screen.getByText('DEL-001').closest('tr')!;
    const row2 = screen.getByText('DEL-002').closest('tr')!;
    expect(within(row1).getByText('无源')).toBeInTheDocument();
    expect(within(row1).getByText('—')).toBeInTheDocument();
    expect(within(row2).getByText('部分执行')).toBeInTheDocument();

    // 2. 列表按 noSource 快速筛选传参
    await user.click(screen.getByLabelText('来源筛选'));
    await user.click(await screen.findByRole('option', { name: '仅无源' }));
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'delivery_order',
        expect.objectContaining({
          conditions: expect.arrayContaining([
            { field: 'noSource', op: 'eq', value: true },
          ]),
        }),
      );
    });

    // 3. 打开 DEL-001 详情：展示“无源”徽标与“—”进度，且被流转 writeback 声明为唯一写入方的 done_qty 字段只读
    const refreshedRow1 = (await screen.findByText('DEL-001')).closest('tr')!;
    await user.click(within(refreshedRow1).getByRole('button', { name: '编辑' }));
    const drawer = await screen.findByRole('dialog');
    expect(await within(drawer).findByDisplayValue('DEL-001')).toBeInTheDocument();
    expect(within(drawer).getByText('无源')).toBeInTheDocument();
    expect(within(drawer).getByText('—')).toBeInTheDocument();

    const writebackCellInput = within(drawer).getByLabelText(
      '发货明细-已回写数-第1行',
    );
    expect(writebackCellInput).toBeDisabled();
  }, 15000);

  it('shows noSource badge & filter for system-storage document pages', async () => {
    const user = userEvent.setup();
    const systemConfig = buildDeliveryConfig();
    systemConfig.basic.storage = 'system';
    systemConfig.basic.systemSource = 'delivery_order';
    mocks.getMeta.mockImplementation(async () => ({
      pageId: 'p-del',
      code: 'delivery_order',
      name: '发货单',
      version: 1,
      config: systemConfig,
      fieldPermissions: {},
      permissions: [
        'lc:delivery_order:select',
        'lc:delivery_order:create',
        'lc:delivery_order:update',
        'lc:delivery_order:action:override',
      ],
    }));

    renderApp('/lc/delivery_order');

    expect(await screen.findByText('DEL-001')).toBeInTheDocument();

    // 系统存储（单据系统绑定）页面同样展示“无源”徽标
    const row1 = screen.getByText('DEL-001').closest('tr')!;
    expect(within(row1).getByText('无源')).toBeInTheDocument();

    // 来源筛选下拉在系统存储页面同样可用，且按 noSource 传参
    await user.click(screen.getByLabelText('来源筛选'));
    await user.click(await screen.findByRole('option', { name: '仅无源' }));
    await waitFor(() => {
      expect(mocks.pageWithSummary).toHaveBeenLastCalledWith(
        'delivery_order',
        expect.objectContaining({
          conditions: expect.arrayContaining([
            { field: 'noSource', op: 'eq', value: true },
          ]),
        }),
      );
    });
  }, 15000);

  it('shows noSource create hint when sourceRequired rule exists and hides it after pulling', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderApp('/lc/delivery_order');

    expect(await screen.findByText('DEL-001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '新增' }));

    const drawer = await screen.findByRole('dialog');
    const hint = await within(drawer).findByTestId('nosource-create-hint');
    expect(hint).toHaveTextContent('当前未关联来源单据');

    // 点击快捷按钮“从来源单据选单”弹出选单带入对话框
    await user.click(within(hint).getByRole('button', { name: '从来源单据选单' }));
    const pullDialog = await screen.findByRole('dialog', { name: '选单带入' });
    await user.click(
      within(pullDialog).getByRole('checkbox', { name: /SO-2026-001/ }),
    );
    await user.click(within(pullDialog).getByRole('button', { name: '确定带入' }));

    // 带入来源后无源提示自动消失
    await waitFor(() => {
      expect(within(drawer).queryByTestId('nosource-create-hint')).not.toBeInTheDocument();
    });
  }, 15000);

  it('exposes transfer-in confirm action inside inv_transfer detail view and opens line entry dialog', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const transferConfig: PageConfig = {
      basic: {
        code: 'inv_transfer',
        name: '仓间调拨单',
        category: 'business',
        storage: 'system',
        systemSource: 'inv_transfer',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
        drawer: { placement: 'right', size: 75 },
      },
      header: {
        columns: 2,
        fields: [
          { code: 'doc_no', label: '单号', dataType: 'string', control: 'serial', list: { show: true } },
          {
            code: 'to_warehouse_id',
            label: '调入仓库',
            dataType: 'string',
            control: 'lookup',
            source: { type: 'page', pageCode: 'md_warehouse', valueField: 'id', labelField: 'name' },
            list: { show: true },
          },
        ],
      },
      details: [
        {
          code: 'lines',
          title: '单据明细',
          kind: 'edit',
          allowAdd: true,
          allowDelete: true,
          fields: [
            { code: 'material_id', label: '物料', dataType: 'string', control: 'input' },
            { code: 'qty', label: '调拨数量', dataType: 'decimal', control: 'decimal', slot: 'plan' },
            { code: 'executed_qty', label: '已执行数量', dataType: 'decimal', control: 'decimal', slot: 'done' },
            {
              code: 'to_location_id',
              label: '目标库位',
              dataType: 'string',
              control: 'lookup',
              source: { type: 'page', pageCode: 'md_location', valueField: 'id', labelField: 'name' },
            },
          ],
        },
      ],
      actions: [
        { code: 'view', label: '查看', sort: 1, scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true },
        { code: 'execute', label: '调入确认', sort: 2, scope: 'batch', handler: 'execute', permission: 'other', enabled: true },
      ],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 10, client: 'All' },
    };

    mocks.getMeta.mockImplementation(async () => ({
      pageId: 'p-tr',
      code: 'inv_transfer',
      name: '仓间调拨单',
      version: 1,
      config: transferConfig,
      fieldPermissions: {},
      permissions: ['lc:inv_transfer:select', 'lc:inv_transfer:other'],
    }));
    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: 'tr-101',
          doc_no: 'TR-2026-101',
          to_warehouse_id: 'wh-2',
          docStatus: 2,
          progress: 0,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
      summary: {},
    });
    mocks.getRecord.mockResolvedValue({
      id: 'tr-101',
      doc_no: 'TR-2026-101',
      to_warehouse_id: 'wh-2',
      docStatus: 2,
      progress: 0,
      version: 1,
      lines: [
        {
          id: 'trl-1',
          material_id: 'mat-1',
          material_id_label: '免检单品料',
          qty: 10,
          out_qty: 10,
          in_qty: 0,
          executed_qty: 0,
          to_location_id: 'loc-2',
          to_location_id_label: '二仓-01位',
        },
      ],
    });
    mocks.queryOptions.mockResolvedValue([]);

    renderApp('/lc/inv_transfer');
    const row = (await screen.findByText('TR-2026-101')).closest('tr')!;
    await user.click(within(row).getByRole('button', { name: '查看' }));

    const drawer = await screen.findByRole('dialog');
    const confirmInBtn = await within(drawer).findByRole('button', { name: '调入确认' });
    await user.click(confirmInBtn);

    const confirmDialog = await screen.findByRole('dialog', { name: /调入确认/ });
    expect(confirmDialog).toBeInTheDocument();
    expect(within(confirmDialog).getByRole('button', { name: '确认调入' })).toBeInTheDocument();
  }, 15000);
});
