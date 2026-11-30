import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { http } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { ApiClientError } from '@/shared/api/client';
import type { PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import LowCodeRuntimePage from './index';
import * as runtimeApiActual from './runtimeApi';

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
    },
    createRecordWithPipeline: mocks.createRecordWithPipeline,
    updateRecordWithPipeline: mocks.updateRecordWithPipeline,
    deleteRecordsWithPipeline: mocks.deleteRecordsWithPipeline,
    executeSingleAction: mocks.executeSingleAction,
    executeBatchAction: mocks.executeBatchAction,
    schemesApi: {
      list: vi.fn().mockResolvedValue([]),
      create: vi.fn(),
      update: vi.fn(),
      remove: vi.fn(),
    },
    columnsApi: {
      get: vi.fn().mockResolvedValue({
        pageId: 'p-wp3',
        pageCode: 'work_order',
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

function buildWorkOrderConfig(overrides?: Partial<PageConfig>): PageConfig {
  return {
    basic: {
      code: 'work_order',
      name: '生产工单',
      category: 'business',
      storage: 'auto',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 80 },
      progress: { done: { '>=': [{ var: 'progress' }, 2] } },
    },
    header: {
      columns: 2,
      fields: [
        {
          code: 'wo_no',
          label: '工单号',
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
          code: 'remark',
          label: '备注',
          dataType: 'string',
          length: 200,
          control: 'input',
          list: { show: true },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '工单物料',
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
        code: 'exec_logs',
        title: '报工记录',
        kind: 'record',
        allowAdd: false,
        allowDelete: false,
        fields: [
          {
            code: 'report_qty',
            label: '报工数量',
            dataType: 'int',
            control: 'int',
            list: { show: true },
          },
        ],
      },
    ],
    statusFields: [
      {
        code: 'priority',
        label: '优先级',
        initial: 'normal',
        values: [
          { code: 'normal', label: '普通', color: 'info' },
          { code: 'urgent', label: '加急', color: 'destructive' },
        ],
        transitions: [],
      },
    ],
    actions: [
      { code: 'new', label: '新增', sort: 1, scope: 'toolbar', handler: 'builtin.new', permission: 'create', enabled: true },
      { code: 'edit', label: '编辑', sort: 2, scope: 'row', handler: 'builtin.edit', permission: 'update', enabled: true },
      { code: 'view', label: '查看', sort: 3, scope: 'row', handler: 'builtin.view', permission: 'select', enabled: true },
      { code: 'delete', label: '删除', sort: 4, scope: 'batch', handler: 'builtin.delete', permission: 'delete', enabled: true, blockedWhenHeld: true },
      { code: 'confirm', label: '确认', sort: 5, scope: 'batch', handler: 'builtin.flow.confirm', permission: 'audit', enabled: true, blockedWhenHeld: true },
      { code: 'audit', label: '审核', sort: 6, scope: 'batch', handler: 'builtin.flow.audit', permission: 'audit', enabled: true, blockedWhenHeld: true },
      {
        code: 'reject',
        label: '驳回',
        sort: 7,
        scope: 'detailToolbar',
        handler: 'builtin.flow.reject',
        permission: 'audit',
        enabled: true,
        blockedWhenHeld: true,
        enabledWhen: { '==': [{ var: 'docStatus' }, 1] },
        disabledReason: '仅已确认状态可驳回',
      },
      {
        code: 'hold',
        label: '挂起',
        sort: 8,
        scope: 'detailToolbar',
        handler: 'builtin.hold',
        permission: 'other',
        enabled: true,
        blockedWhenHeld: false,
        visibleWhen: { '!=': [{ var: 'isHeld' }, true] },
      },
      {
        code: 'release',
        label: '解除挂起',
        sort: 9,
        scope: 'detailToolbar',
        handler: 'builtin.release',
        permission: 'other',
        enabled: true,
        blockedWhenHeld: false,
        visibleWhen: { '==': [{ var: 'isHeld' }, true] },
      },
      {
        code: 'revoke_line',
        label: '撤销',
        sort: 10,
        scope: 'detailToolbar',
        handler: 'builtin.revokeLine',
        permission: 'unaudit',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'push_inspect',
        label: '生成质检单',
        sort: 11,
        scope: 'row',
        handler: 'openPage',
        permission: 'create',
        targetPage: 'iqc_order',
        transitionRule: 'wo_to_iqc',
        blockedWhenHeld: true,
        enabledWhen: { '==': [{ var: 'docStatus' }, 2] },
        disabledReason: '仅已审核工单可下推质检',
        fieldMap: {
          source_wo_no: 'wo_no',
          remark: 'const:工单下推质检',
          'details.check_items': {
            fromDetail: 'items',
            fields: {
              sku: 'sku',
              check_qty: 'qty',
            },
          },
        },
      },
      {
        code: 'disabled_op',
        label: '已停用操作',
        sort: 12,
        scope: 'row',
        handler: 'plugin.disabled_op',
        permission: 'other',
        enabled: false,
      },
      {
        code: 'hidden_by_cond',
        label: '条件隐藏操作',
        sort: 13,
        scope: 'row',
        handler: 'plugin.hidden_by_cond',
        permission: 'other',
        enabled: true,
        visibleWhen: { '==': [{ var: 'docStatus' }, 99] },
      },
      {
        code: 'standalone_secret',
        label: '独立权限操作',
        sort: 14,
        scope: 'row',
        handler: 'plugin.standalone_secret',
        permission: 'other',
        standalone: true,
        enabled: true,
      },
      {
        code: 'batch_close',
        label: '批量结案',
        sort: 15,
        scope: 'batch',
        handler: 'plugin.batch_close',
        permission: 'other',
        enabled: true,
      },
    ],
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 10, client: 'Web' },
    ...overrides,
  };
}

function renderPage(initialEntry = '/lc/work_order', ui?: ReactNode) {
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

describe('WP3 Wave 3B-2 Runtime Align', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lc:work_order:select',
        'lc:work_order:create',
        'lc:work_order:update',
        'lc:work_order:delete',
        'lc:work_order:audit',
        'lc:work_order:unaudit',
        'lc:work_order:other',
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

    const meta: RuntimeMetaDto = {
      pageId: 'p-wp3',
      code: 'work_order',
      name: '生产工单',
      version: 3,
      config: buildWorkOrderConfig(),
      fieldPermissions: {},
      permissions: [
        'lc:work_order:select',
        'lc:work_order:create',
        'lc:work_order:update',
        'lc:work_order:delete',
        'lc:work_order:audit',
        'lc:work_order:unaudit',
        'lc:work_order:other',
      ],
    };

    mocks.getMeta.mockImplementation(async (pageCode: string) => {
      if (pageCode === 'iqc_order') {
        return {
          pageId: 'p-iqc',
          code: 'iqc_order',
          name: '来料质检单',
          version: 1,
          permissions: ['lc:iqc_order:select', 'lc:iqc_order:create'],
          fieldPermissions: {},
          config: {
            basic: {
              code: 'iqc_order',
              name: '来料质检单',
              layout: 'masterDetail',
              audit: 'none',
              openMode: 'drawer',
            },
            header: {
              columns: 2,
              fields: [
                { code: 'source_wo_no', label: '来源工单', dataType: 'string', control: 'input' },
                { code: 'remark', label: '质检备注', dataType: 'string', control: 'input' },
              ],
            },
            details: [
              {
                code: 'check_items',
                title: '质检明细',
                kind: 'edit',
                allowAdd: true,
                allowDelete: true,
                fields: [
                  { code: 'sku', label: '物料编码', dataType: 'string', control: 'input' },
                  { code: 'check_qty', label: '检验数量', dataType: 'int', control: 'int' },
                ],
              },
            ],
            actions: [],
            prints: [],
            rules: [],
            menu: { parentId: '0', sort: 20, client: 'Web' },
          },
        };
      }
      return meta;
    });

    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: 'wo-1',
          version: 2,
          docStatus: 1,
          progress: 1,
          isHeld: true,
          holdReason: '缺料等待',
          priority: 'urgent',
          wo_no: 'WO-001',
          customer_name: '华科精密',
          remark: '加急生产',
        },
        {
          id: 'wo-2',
          version: 5,
          docStatus: 2,
          progress: 2,
          isHeld: false,
          priority: 'normal',
          wo_no: 'WO-002',
          customer_name: '天工制造',
          remark: '正常批次',
        },
        {
          id: 'wo-3',
          version: 3,
          docStatus: 3,
          progress: 0,
          isHeld: false,
          priority: 'normal',
          wo_no: 'WO-003',
          customer_name: '远大机电',
          remark: '已归档',
        },
      ],
      total: 3,
      page: 1,
      pageSize: 15,
      summary: {},
    });

    mocks.getRecord.mockImplementation(async (_code: string, id: string) => {
      if (id === 'wo-1') {
        return {
          id: 'wo-1',
          version: 2,
          docStatus: 1,
          progress: 1,
          isHeld: true,
          holdReason: '缺料等待',
          priority: 'urgent',
          wo_no: 'WO-001',
          customer_name: '华科精密',
          remark: '加急生产',
          items: [{ id: 'line-101', sku: 'MAT-01', qty: 10 }],
          exec_logs: [{ id: 'log-1', report_qty: 4 }],
        };
      }
      if (id === 'wo-2') {
        return {
          id: 'wo-2',
          version: 5,
          docStatus: 2,
          progress: 2,
          isHeld: false,
          priority: 'normal',
          wo_no: 'WO-002',
          customer_name: '天工制造',
          remark: '正常批次',
          items: [{ id: 'line-201', sku: 'MAT-02', qty: 20 }],
          exec_logs: [],
        };
      }
      return {
        id: 'wo-draft',
        version: 1,
        docStatus: 0,
        progress: 0,
        isHeld: false,
        wo_no: 'WO-DRAFT',
        customer_name: '初始客户',
        items: [],
        exec_logs: [],
      };
    });

    mocks.queryOptions.mockResolvedValue({ items: [], total: 0 });
    mocks.createRecordWithPipeline.mockResolvedValue({ id: 'new-1' });
    mocks.updateRecordWithPipeline.mockResolvedValue({ id: 'wo-draft' });
    mocks.deleteRecordsWithPipeline.mockResolvedValue(undefined);
    mocks.executeSingleAction.mockResolvedValue({ ok: true });
    mocks.executeBatchAction.mockResolvedValue({ succeeded: [], failed: [] });
  });

  it('sends Idempotency-Key UUID header in runtimeApi pipeline functions', async () => {
    const actualApi = await vi.importActual<typeof runtimeApiActual>('./runtimeApi');
    const postSpy = vi.spyOn(http, 'post').mockResolvedValue({ id: '1' });
    const putSpy = vi.spyOn(http, 'put').mockResolvedValue({ id: '1' });
    const deleteSpy = vi.spyOn(http, 'delete').mockResolvedValue(undefined);

    await actualApi.createRecordWithPipeline('work_order', { a: 1 });
    expect(postSpy).toHaveBeenLastCalledWith(
      '/lc/work_order',
      { a: 1 },
      expect.objectContaining({
        headers: expect.objectContaining({
          'Idempotency-Key': expect.stringMatching(/^[0-9a-f-]{36}$/i),
        }),
      }),
    );

    await actualApi.updateRecordWithPipeline('work_order', '1', { version: 1 });
    expect(putSpy).toHaveBeenLastCalledWith(
      '/lc/work_order/1',
      { version: 1 },
      expect.objectContaining({
        headers: expect.objectContaining({
          'Idempotency-Key': expect.stringMatching(/^[0-9a-f-]{36}$/i),
        }),
      }),
    );

    await actualApi.deleteRecordsWithPipeline('work_order', ['1']);
    expect(deleteSpy).toHaveBeenLastCalledWith(
      '/lc/work_order',
      expect.objectContaining({
        data: { ids: ['1'] },
        headers: expect.objectContaining({
          'Idempotency-Key': expect.stringMatching(/^[0-9a-f-]{36}$/i),
        }),
      }),
    );

    await actualApi.executeSingleAction('work_order', '1', 'reject', { opinion: '不合格' });
    expect(postSpy).toHaveBeenLastCalledWith(
      '/lc/work_order/1/actions/reject',
      { opinion: '不合格' },
      expect.objectContaining({
        headers: expect.objectContaining({
          'Idempotency-Key': expect.stringMatching(/^[0-9a-f-]{36}$/i),
        }),
      }),
    );

    await actualApi.executeBatchAction('work_order', 'confirm', { ids: ['1', '2'] });
    expect(postSpy).toHaveBeenLastCalledWith(
      '/lc/work_order/actions/confirm',
      { ids: ['1', '2'] },
      expect.objectContaining({
        headers: expect.objectContaining({
          'Idempotency-Key': expect.stringMatching(/^[0-9a-f-]{36}$/i),
        }),
      }),
    );

    postSpy.mockRestore();
    putSpy.mockRestore();
    deleteSpy.mockRestore();
  });

  it('renders status badges (docStatus 0-3, progress 0-2, isHeld, statusFields) and enforces 3-gate action bar with hold tooltip', async () => {
    renderPage();

    expect(await screen.findByText('WO-001')).toBeInTheDocument();

    // 状态徽章
    expect(screen.getByText('已确认')).toBeInTheDocument();
    expect(screen.getByText('已审核')).toBeInTheDocument();
    expect(screen.getByText('已关闭')).toBeInTheDocument();
    expect(screen.getByText('部分执行')).toBeInTheDocument();
    expect(screen.getByText('已执行')).toBeInTheDocument();
    expect(screen.getByText('未执行')).toBeInTheDocument();
    expect(screen.getByText('已挂起')).toBeInTheDocument();
    expect(screen.getByText('加急')).toBeInTheDocument();

    const row1 = screen.getByText('WO-001').closest('tr')!;
    const row2 = screen.getByText('WO-002').closest('tr')!;

    // 第一道判断：无 standalone action 权限不显示；第二道判断：enabled=false 或 !visibleWhen 不显示
    expect(within(row1).queryByRole('button', { name: '独立权限操作' })).not.toBeInTheDocument();
    expect(within(row1).queryByRole('button', { name: '已停用操作' })).not.toBeInTheDocument();
    expect(within(row1).queryByRole('button', { name: '条件隐藏操作' })).not.toBeInTheDocument();

    // 第三道判断：WO-001 已挂起 -> 生成质检单 置灰且 title/Tooltip 展示单据已挂起
    const pushBtnRow1 = within(row1).getByRole('button', { name: '生成质检单' });
    expect(pushBtnRow1).toBeDisabled();
    expect(pushBtnRow1).toHaveAttribute('title', '单据已挂起：缺料等待');

    // WO-002 (docStatus=2, isHeld=false) -> 生成质检单 启用
    const pushBtnRow2 = within(row2).getByRole('button', { name: '生成质检单' });
    expect(pushBtnRow2).toBeEnabled();
  });

  it('supports reject opinion, release resultNote, revokeLine dialog, and openPage fieldMap + sourceLink', async () => {
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('WO-001')).toBeInTheDocument();

    // 1. 打开已挂起的 WO-001 详情：驳回因挂起被禁用(title=单据已挂起)，解除挂起(blockedWhenHeld=false)可用
    const row1 = screen.getByText('WO-001').closest('tr')!;
    await user.click(within(row1).getByRole('button', { name: '查看' }));

    const drawer1 = await screen.findByRole('dialog');
    expect(await within(drawer1).findByDisplayValue('WO-001')).toBeInTheDocument();

    const rejectBtn = within(drawer1).getByRole('button', { name: '驳回' });
    expect(rejectBtn).toBeDisabled();
    expect(rejectBtn).toHaveAttribute('title', '单据已挂起：缺料等待');

    // 解除挂起弹窗必填 resultNote
    await user.click(within(drawer1).getByRole('button', { name: '解除挂起' }));
    const dialogsAfterRelease = await screen.findAllByRole('dialog');
    const releaseDialog = dialogsAfterRelease[dialogsAfterRelease.length - 1];
    await user.click(within(releaseDialog).getByRole('button', { name: '确认提交' }));
    expect(within(releaseDialog).getByText('请填写处理结果说明')).toBeInTheDocument();

    await user.type(within(releaseDialog).getByLabelText('处理结果'), '物料已到齐');
    await user.click(within(releaseDialog).getByRole('button', { name: '确认提交' }));
    await waitFor(() => {
      expect(mocks.executeSingleAction).toHaveBeenCalledWith(
        'work_order',
        'wo-1',
        'release',
        { resultNote: '物料已到齐' },
      );
    });

    // 关闭 WO-001 详情
    await user.click(within(drawer1).getByRole('button', { name: '取消' }));

    // 2. 打开未挂起但已审核的 WO-002：驳回因 !enabledWhen 置灰且提示 disabledReason；撤销明细可用并提交 detailCode+lineId
    const row2 = screen.getByText('WO-002').closest('tr')!;
    await user.click(within(row2).getByRole('button', { name: '查看' }));

    const drawer2 = await screen.findByRole('dialog');
    expect(await within(drawer2).findByDisplayValue('WO-002')).toBeInTheDocument();

    const rejectBtn2 = within(drawer2).getByRole('button', { name: '驳回' });
    expect(rejectBtn2).toBeDisabled();
    expect(rejectBtn2).toHaveAttribute('title', '仅已确认状态可驳回');

    // record 模式明细表检查
    await user.click(within(drawer2).getByRole('tab', { name: /报工记录/ }));
    expect(within(drawer2).getByText('记录表（仅操作追加）')).toBeInTheDocument();
    expect(within(drawer2).queryByRole('button', { name: /添加报工记录/ })).not.toBeInTheDocument();

    // 切回可编辑明细表并触发行级撤销明细
    await user.click(within(drawer2).getByRole('tab', { name: /工单物料/ }));
    const detailTable = drawer2.querySelector('table')!;
    await user.click(within(detailTable).getByRole('button', { name: '撤销' }));
    const dialogsAfterRevoke = await screen.findAllByRole('dialog');
    const revokeDialog = dialogsAfterRevoke[dialogsAfterRevoke.length - 1];
    await user.type(within(revokeDialog).getByLabelText('撤销原因'), '发错规格');
    await user.click(within(revokeDialog).getByRole('button', { name: '确认提交' }));

    await waitFor(() => {
      expect(mocks.executeSingleAction).toHaveBeenCalledWith(
        'work_order',
        'wo-2',
        'revoke_line',
        {
          reason: '发错规格',
          detailCode: 'items',
          lineId: 'line-201',
        },
      );
    });
    await user.click(within(drawer2).getByRole('button', { name: '取消' }));

    // 3. 测试 openPage 按 fieldMap 预填目标页面抽屉并在提交时附带 sourceLink
    await user.click(within(row2).getByRole('button', { name: '生成质检单' }));
    const iqcDrawer = await screen.findByRole('dialog');
    expect(await within(iqcDrawer).findByDisplayValue('WO-002')).toBeInTheDocument();
    expect(within(iqcDrawer).getByDisplayValue('工单下推质检')).toBeInTheDocument();
    expect(within(iqcDrawer).getByDisplayValue('MAT-02')).toBeInTheDocument();

    await user.click(within(iqcDrawer).getByRole('button', { name: /保\s*存/ }));
    await waitFor(() => {
      expect(mocks.createRecordWithPipeline).toHaveBeenCalledWith(
        'iqc_order',
        expect.objectContaining({
          source_wo_no: 'WO-002',
          remark: '工单下推质检',
          sourceLink: expect.objectContaining({
            fromPage: 'work_order',
            fromId: 'wo-2',
            ruleCode: 'wo_to_iqc',
            action: 'openPage',
          }),
        }),
      );
    });
  }, 15000);

  it('handles reject dialog on confirmed record and batch action result dialog { succeeded, failed }', async () => {
    const user = userEvent.setup();
    mocks.getRecord.mockResolvedValueOnce({
      id: 'wo-conf',
      version: 2,
      docStatus: 1,
      progress: 0,
      isHeld: false,
      wo_no: 'WO-CONF',
      customer_name: '启明电子',
      items: [],
      exec_logs: [],
    });

    // 1. 已确认且未挂起单据触发驳回必填意见弹窗
    const tabView = renderPage('/lc/work_order/wo-conf');
    expect(await screen.findByDisplayValue('WO-CONF')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '驳回' }));
    const rejectDialog = await screen.findByRole('dialog');
    await user.click(within(rejectDialog).getByRole('button', { name: '确认提交' }));
    expect(within(rejectDialog).getByText('请填写驳回意见')).toBeInTheDocument();
    await user.type(within(rejectDialog).getByLabelText('驳回意见'), '交期不匹配');
    await user.click(within(rejectDialog).getByRole('button', { name: '确认提交' }));
    await waitFor(() => {
      expect(mocks.executeSingleAction).toHaveBeenCalledWith(
        'work_order',
        'wo-conf',
        'reject',
        { opinion: '交期不匹配' },
      );
    });
    tabView.unmount();

    // 2. 批量操作返回 { succeeded, failed } -> 展示摘要弹窗
    renderPage('/lc/work_order');
    expect(await screen.findByText('WO-002')).toBeInTheDocument();

    mocks.executeBatchAction.mockResolvedValueOnce({
      succeeded: [{ id: 'wo-2', docNo: 'WO-002' }],
      failed: [{ id: 'wo-3', docNo: 'WO-003', reason: '单据已关闭，不允许执行' }],
    });

    const row2 = screen.getByText('WO-002').closest('tr')!;
    const row3 = screen.getByText('WO-003').closest('tr')!;
    await user.click(within(row2).getByRole('checkbox'));
    await user.click(within(row3).getByRole('checkbox'));

    await user.click(screen.getByRole('button', { name: /业务操作/ }));
    await user.click(await screen.findByRole('menuitem', { name: '批量结案' }));

    const resultDialog = await screen.findByRole('dialog');
    expect(within(resultDialog).getByText('成功 1 条 / 失败 1 条')).toBeInTheDocument();
    expect(within(resultDialog).getByText('WO-003')).toBeInTheDocument();
    expect(within(resultDialog).getByText('单据已关闭，不允许执行')).toBeInTheDocument();
    await user.click(within(resultDialog).getByRole('button', { name: '知道了' }));
  }, 15000);

  it('handles blankRow non-dirty cancel, blank row stripping on submit, 400 §7.10 field/cell errors with auto-clear, and 422 warn confirmation retry', async () => {
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('WO-001')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));

    const drawer = await screen.findByRole('dialog');
    // blankRow 自动补 1 空行，且可直接点取消不弹放弃确认
    expect(within(drawer).getByLabelText('工单物料-物料编码-第1行')).toBeInTheDocument();
    await user.click(within(drawer).getByRole('button', { name: '取消' }));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();

    // 重新打开新增，填写 1 行并保留第 2 行为全空行
    await user.click(screen.getByRole('button', { name: /新\s*增/ }));
    const drawer2 = await screen.findByRole('dialog');
    await user.click(within(drawer2).getByRole('button', { name: /添加工单物料/ }));

    await user.type(within(drawer2).getByLabelText('客户名称'), '宏图精密');
    await user.type(within(drawer2).getByLabelText('工单物料-物料编码-第1行'), 'SKU-1');
    await user.type(within(drawer2).getByLabelText('工单物料-数量-第1行'), '5');

    // 模拟 400 §7.10 错误（单头 head.customer_name、旧版 remark、明细单元格 details.items[0].qty、及无法定位错误 details.items）
    mocks.createRecordWithPipeline.mockRejectedValueOnce(
      new ApiClientError('参数校验失败', 400, 400, {
        code: 400,
        message: '参数校验失败',
        data: {
          errors: [
            { field: 'head.customer_name', message: '客户名称不能重复' },
            { field: 'remark', message: '备注长度不足' },
            { field: 'details.items[0].qty', message: '数量必须大于10' },
            { field: 'details.items', message: '明细表汇总超限' },
          ],
        },
      }),
    );

    await user.click(within(drawer2).getByRole('button', { name: /保\s*存/ }));

    // 验证空行已剔除（仅提交第 1 行）
    await waitFor(() => {
      expect(mocks.createRecordWithPipeline).toHaveBeenCalledWith(
        'work_order',
        expect.objectContaining({
          customer_name: '宏图精密',
          items: [{ sku: 'SKU-1', qty: 5 }],
        }),
      );
    });

    // 验证单头红框提示、明细单元格错误高亮及顶部“有 1 处需要修正”
    expect(await within(drawer2).findByText('客户名称不能重复')).toBeInTheDocument();
    expect(within(drawer2).getByLabelText('客户名称')).toHaveAttribute('aria-invalid', 'true');
    expect(within(drawer2).getByText('备注长度不足')).toBeInTheDocument();
    expect(within(drawer2).getByText('数量必须大于10')).toBeInTheDocument();
    expect(within(drawer2).getByText('有 1 处需要修正')).toBeInTheDocument();
    expect(within(drawer2).getByText(/明细表汇总超限/)).toBeInTheDocument();

    // 修改对应出错字段，错误高亮立即清除
    await user.type(within(drawer2).getByLabelText('客户名称'), 'A');
    expect(within(drawer2).queryByText('客户名称不能重复')).not.toBeInTheDocument();
    expect(within(drawer2).getByLabelText('客户名称')).not.toHaveAttribute('aria-invalid');

    await user.type(within(drawer2).getByLabelText('工单物料-数量-第1行'), '0');
    expect(within(drawer2).queryByText('数量必须大于10')).not.toBeInTheDocument();

    // 模拟服务端返回 HTTP 422 requireWarningAck=true -> 弹窗确认 -> 带 acknowledgedWarnings 重试成功
    mocks.createRecordWithPipeline.mockRejectedValueOnce(
      new ApiClientError('存在需要确认的风险提示规则', 422, 422, {
        code: 422,
        message: '存在需要确认的风险提示规则',
        data: {
          requireWarningAck: true,
          warnings: [
            { ruleId: 'warn_credit', message: '客户信用额度接近上限' },
          ],
        },
      }),
    );
    mocks.createRecordWithPipeline.mockResolvedValueOnce({ id: 'wo-created' });

    await user.click(within(drawer2).getByRole('button', { name: /保\s*存/ }));

    const warnDialog = await screen.findByRole('alertdialog');
    expect(within(warnDialog).getByText('客户信用额度接近上限')).toBeInTheDocument();

    await user.click(within(warnDialog).getByRole('button', { name: '确认继续' }));
    await waitFor(() => {
      expect(mocks.createRecordWithPipeline).toHaveBeenLastCalledWith(
        'work_order',
        expect.objectContaining({
          acknowledgedWarnings: ['warn_credit'],
        }),
      );
    });
  }, 15000);

  it('allows builtin.edit when edit.enabledWhen permits audited docStatus while keeping delete locked and header readonlyWhen reactive', async () => {
    const user = userEvent.setup();
    const cfg = buildWorkOrderConfig();
    const actions = cfg.actions.map((a) =>
      a.handler === 'builtin.edit'
        ? {
            ...a,
            enabledWhen: { in: [{ var: 'doc_status' }, [0, 2]] },
            disabledReason: '已确认或已关闭单据禁止编辑',
          }
        : a,
    );
    const headerFields = cfg.header.fields.map((f) =>
      f.code === 'customer_name'
        ? {
            ...f,
            form: {
              ...f.form,
              readonlyWhen: { '==': [{ var: 'doc_status' }, 2] },
            },
          }
        : f,
    );
    const customConfig: PageConfig = {
      ...cfg,
      header: { ...cfg.header, fields: headerFields },
      actions,
    };

    const meta: RuntimeMetaDto = {
      pageId: 'p-stk',
      code: 'work_order',
      name: '生产工单',
      version: 1,
      config: customConfig,
      fieldPermissions: {},
      permissions: [
        'lc:work_order:select',
        'lc:work_order:create',
        'lc:work_order:update',
        'lc:work_order:delete',
        'lc:work_order:audit',
      ],
    };
    mocks.getMeta.mockResolvedValue(meta);

    mocks.pageWithSummary.mockResolvedValue({
      items: [
        { id: 'wo-confirmed', version: 1, docStatus: 1, wo_no: 'WO-001', customer_name: '甲客户' },
        { id: 'wo-audited', version: 2, docStatus: 2, wo_no: 'WO-002', customer_name: '乙客户' },
        { id: 'wo-closed', version: 3, docStatus: 3, wo_no: 'WO-003', customer_name: '丙客户' },
      ],
      total: 3,
      page: 1,
      pageSize: 15,
      summary: {},
    });
    mocks.getRecord.mockResolvedValue({
      id: 'wo-audited',
      version: 2,
      docStatus: 2,
      wo_no: 'WO-002',
      customer_name: '乙客户',
      remark: '旧备注',
      items: [{ id: 'line-1', sku: 'SKU-1', qty: 10 }],
    });
    mocks.updateRecordWithPipeline.mockResolvedValue({ id: 'wo-audited' });

    renderPage();

    const rowConfirmed = (await screen.findByText('WO-001')).closest('tr')!;
    const rowAudited = (await screen.findByText('WO-002')).closest('tr')!;
    const rowClosed = (await screen.findByText('WO-003')).closest('tr')!;

    // 已确认(1)与已关闭(3)的编辑按钮禁用；已审核(2)放行编辑但删除仍禁用
    expect(within(rowConfirmed).getByRole('button', { name: '编辑' })).toBeDisabled();
    expect(within(rowClosed).getByRole('button', { name: '编辑' })).toBeDisabled();
    const auditedEditBtn = within(rowAudited).getByRole('button', { name: '编辑' });
    expect(auditedEditBtn).toBeEnabled();
    expect(within(rowAudited).getByRole('button', { name: '删除' })).toBeDisabled();

    await user.click(auditedEditBtn);

    const drawer = await screen.findByRole('dialog');
    // 单头 readonlyWhen(doc_status==2) 生效，而普通字段备注与明细数量仍可编辑保存
    await waitFor(() => {
      expect(within(drawer).getByLabelText('客户名称')).toBeDisabled();
    });
    const remarkInput = within(drawer).getByLabelText('备注');
    expect(remarkInput).toBeEnabled();
    await user.clear(remarkInput);
    await user.type(remarkInput, '盘点录入更新');
    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.updateRecordWithPipeline).toHaveBeenCalledWith(
        'work_order',
        'wo-audited',
        expect.objectContaining({
          remark: '盘点录入更新',
          version: 2,
        }),
      );
    });
  }, 15000);
});
