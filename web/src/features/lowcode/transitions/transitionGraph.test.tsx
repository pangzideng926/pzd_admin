import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import {
  PageStatus,
  type PageDto,
  type TransitionRuleDto,
} from '@/shared/lowcode';
import { DocTraceDrawer } from '../runtime/DocTraceDrawer';
import type { TraceResponse } from '../runtime/runtimeApi';
import LowCodeTransitionsPage from './index';

const mocks = vi.hoisted(() => ({
  list: vi.fn(),
  pagesAll: vi.fn(),
  rolesList: vi.fn(),
  usersPage: vi.fn(),
  pushLogs: vi.fn(),
  getDocTrace: vi.fn(),
}));

vi.mock('./api', () => ({
  lowcodeTransitionsApi: {
    list: mocks.list,
    all: vi.fn().mockResolvedValue([]),
    byPage: vi.fn().mockResolvedValue([]),
    get: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    remove: vi.fn(),
    pushLogs: mocks.pushLogs,
    retryPushLog: vi.fn(),
    scanSchedules: vi.fn(),
  },
}));

vi.mock('../api', () => ({
  lowcodePagesApi: {
    all: mocks.pagesAll,
  },
}));

vi.mock('@/app/http', () => ({
  roleApi: { list: mocks.rolesList },
  userApi: { page: mocks.usersPage },
}));

vi.mock('../runtime/runtimeApi', async () => {
  const actual = await vi.importActual<typeof import('../runtime/runtimeApi')>(
    '../runtime/runtimeApi',
  );
  return {
    ...actual,
    getDocTrace: mocks.getDocTrace,
  };
});

const publishedPages: PageDto[] = [
  {
    id: 'p-po',
    code: 'pur_order',
    name: '采购订单',
    category: 'source',
    status: PageStatus.Published,
    draftJson: '',
    publishedVersion: 1,
    config: {
      basic: {
        code: 'pur_order',
        name: '采购订单',
        category: 'source',
        storage: 'auto',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: { columns: 2, fields: [] },
      details: [
        {
          code: 'po_lines',
          title: '采购明细',
          kind: 'edit',
          allowAdd: true,
          allowDelete: true,
          fields: [{ code: 'qty', label: '数量', dataType: 'decimal', control: 'decimal' }],
        },
      ],
      actions: [],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 10, client: 'All' },
    },
  },
  {
    id: 'p-rec',
    code: 'pur_receipt',
    name: '采购入库单',
    category: 'business',
    status: PageStatus.Published,
    draftJson: '',
    publishedVersion: 1,
    config: {
      basic: {
        code: 'pur_receipt',
        name: '采购入库单',
        category: 'business',
        storage: 'auto',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: { columns: 2, fields: [] },
      details: [
        {
          code: 'rec_lines',
          title: '入库明细',
          kind: 'edit',
          allowAdd: true,
          allowDelete: true,
          fields: [{ code: 'qty', label: '数量', dataType: 'decimal', control: 'decimal', slot: 'plan' }],
        },
      ],
      actions: [],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 20, client: 'All' },
    },
  },
  {
    id: 'p-inv',
    code: 'inv_other',
    name: '其他入库单',
    category: 'business',
    status: PageStatus.Published,
    draftJson: '',
    publishedVersion: 1,
    config: {
      basic: {
        code: 'inv_other',
        name: '其他入库单',
        category: 'business',
        storage: 'auto',
        layout: 'masterDetail',
        audit: 'confirmAudit',
        openMode: 'drawer',
      },
      header: { columns: 2, fields: [] },
      details: [],
      actions: [],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 30, client: 'All' },
    },
  },
];

const sampleRules: TransitionRuleDto[] = [
  {
    id: 'tr-po-rec',
    code: 'pur_order_to_pur_receipt',
    name: '采购订单入库',
    sourcePage: 'pur_order',
    targetPage: 'pur_receipt',
    enabled: true,
    sort: 1,
    createdAt: '2026-12-01T00:00:00Z',
    updatedAt: '2026-12-01T00:00:00Z',
    configJson: JSON.stringify({
      code: 'pur_order_to_pur_receipt',
      name: '采购订单入库',
      enabled: true,
      sources: [{ page: 'pur_order', detail: 'po_lines' }],
      target: { page: 'pur_receipt', detail: 'rec_lines', slot: 'plan' },
      remaining: { plus: ['qty'], minus: ['done_qty'] },
      trigger: { mode: 'manualPull' },
      overLimit: { mode: 'forbid' },
      fieldMap: { head: {}, line: {} },
      writebacks: [],
    }),
  },
];

function renderWithQuery(ui: React.ReactElement) {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={qc}>
      <TooltipProvider>
        <MemoryRouter>{ui}</MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('P2 单据流转流程图视图与单据追溯拓扑图', () => {
  beforeAll(() => {
    window.HTMLElement.prototype.scrollIntoView = vi.fn();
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

    mocks.list.mockResolvedValue({
      items: sampleRules,
      total: 1,
      page: 1,
      pageSize: 20,
    });
    mocks.pagesAll.mockResolvedValue(publishedPages);
    mocks.rolesList.mockResolvedValue([]);
    mocks.usersPage.mockResolvedValue({ items: [], total: 0 });
    mocks.pushLogs.mockResolvedValue({ items: [], total: 0 });
  });

  it('流转中心支持切到流程图视图、点击连线打开编辑抽屉，以及拖拽连线预填来源/目标新建规则', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    renderWithQuery(<LowCodeTransitionsPage />);

    expect(await screen.findByText('采购订单入库')).toBeInTheDocument();

    // 切换到「流程图视图」
    await user.click(screen.getByRole('button', { name: '流程图视图' }));

    // 拓扑图中展示节点与带标签的连线
    expect(await screen.findByRole('button', { name: '采购订单入库' })).toBeInTheDocument();
    expect(document.querySelector('[data-graph-node="pur_order"]')).toBeInTheDocument();
    expect(document.querySelector('[data-graph-node="pur_receipt"]')).toBeInTheDocument();

    // 开启「显示未连线单据」后，库存单据 inv_other 也出现在画布上
    await user.click(screen.getByRole('checkbox', { name: '显示未连线单据' }));
    expect(document.querySelector('[data-graph-node="inv_other"]')).toBeInTheDocument();

    // 点击已有连线 Pill -> 打开编辑抽屉
    await user.click(screen.getByRole('button', { name: '采购订单入库' }));
    const editDrawer = await screen.findByRole('dialog');
    expect(within(editDrawer).getByText('编辑流转规则 · 采购订单入库')).toBeInTheDocument();
    await user.click(within(editDrawer).getByRole('button', { name: '取消' }));

    // 从采购订单输出端口拖线至其他入库单节点 -> 打开预填好的新建流转规则抽屉
    const outPort = document.querySelector('[data-port-out="pur_order"]')!;
    const targetNode = document.querySelector('[data-graph-node="inv_other"]')!;
    fireEvent.pointerDown(outPort, { clientX: 200, clientY: 80 });
    fireEvent.pointerUp(targetNode, { clientX: 400, clientY: 220 });

    const newDrawer = await screen.findByRole('dialog');
    expect(within(newDrawer).getByText('新建单据流转规则')).toBeInTheDocument();
    await waitFor(() => {
      expect(within(newDrawer).getByLabelText('规则名称')).toHaveValue(
        '采购订单 → 其他入库单',
      );
      expect(within(newDrawer).getByLabelText('规则编码')).toHaveValue(
        'pur_order_to_inv_other',
      );
    });
  });

  it('DocTraceDrawer 支持切换「拓扑图」视图并点击节点跳转对应单据', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const upstreamNode = {
      nodeKey: 'pur_order:10',
      pageCode: 'pur_order',
      pageName: '采购订单',
      recordId: '10',
      docNo: 'PO-2026-010',
      title: '采购订单',
      docStatus: 2,
      progress: 1,
      noSource: false,
      isSuperseded: false,
      qty: 10,
      depth: 1,
      direction: 'up' as const,
    };
    const tracePayload: TraceResponse = {
      root: {
        nodeKey: 'pur_receipt:100',
        pageCode: 'pur_receipt',
        pageName: '采购入库单',
        recordId: '100',
        docNo: 'REC-2026-100',
        title: '采购入库单',
        docStatus: 2,
        progress: 2,
        noSource: false,
        isSuperseded: false,
        qty: 10,
        depth: 0,
        direction: 'root',
      },
      isNoSource: false,
      nodes: [upstreamNode],
      edges: [
        {
          fromPage: 'pur_order',
          fromId: '10',
          toPage: 'pur_receipt',
          toId: '100',
          qty: 10,
          ruleCode: '采购订单入库',
          action: 'manualPull',
          isActive: true,
          isSuperseded: false,
        },
      ],
      groupsByPage: {
        pur_order: {
          pageCode: 'pur_order',
          pageName: '采购订单',
          count: 1,
          items: [upstreamNode],
        },
      },
    };
    mocks.getDocTrace.mockResolvedValue(tracePayload);

    const onNavigateNode = vi.fn();
    renderWithQuery(
      <DocTraceDrawer
        open
        onOpenChange={vi.fn()}
        pageCode="pur_receipt"
        recordId="100"
        docNo="REC-2026-100"
        onNavigateNode={onNavigateNode}
      />,
    );

    expect(await screen.findByText('PO-2026-010')).toBeInTheDocument();

    // 切换到「拓扑图」并点击上游采购订单节点跳转
    await user.click(screen.getByRole('button', { name: '拓扑图' }));
    expect(document.querySelector('[data-graph-node="pur_order:10"]')).toBeInTheDocument();
    expect(document.querySelector('[data-graph-node="pur_receipt:100"]')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'PO-2026-010' }));
    expect(onNavigateNode).toHaveBeenCalledWith(
      expect.objectContaining({
        pageCode: 'pur_order',
        recordId: '10',
      }),
    );
  });
});
