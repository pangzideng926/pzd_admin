import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import type { FormDesign } from '@/shared/lowcode';
import LowCodeFormsPage from '../forms';
import { FormDesigner } from './FormDesigner';
import { createDefaultFormDesign } from './palette';

const mocks = vi.hoisted(() => ({
  pageForms: vi.fn(),
  getForm: vi.fn(),
  createForm: vi.fn(),
  updateForm: vi.fn(),
  removeForm: vi.fn(),
  publishPreview: vi.fn(),
  publishForm: vi.fn(),
  menuTree: vi.fn(),
  authMe: vi.fn(),
  dictPageTypes: vi.fn(),
  dictItemsByCode: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  authApi: {
    me: mocks.authMe,
  },
  menuApi: {
    tree: mocks.menuTree,
  },
  dictApi: {
    pageTypes: mocks.dictPageTypes,
    itemsByCode: mocks.dictItemsByCode,
  },
}));

vi.mock('../forms/api', () => ({
  lowcodeFormsApi: {
    page: mocks.pageForms,
    all: vi.fn().mockResolvedValue([]),
    get: mocks.getForm,
    create: mocks.createForm,
    update: mocks.updateForm,
    remove: mocks.removeForm,
    publishPreview: mocks.publishPreview,
    publish: mocks.publishForm,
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

  if (!globalThis.ResizeObserver) {
    globalThis.ResizeObserver = class ResizeObserver {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }

  window.HTMLElement.prototype.scrollIntoView = () => {};
});

function wrapUi(node: React.ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>{node}</QueryClientProvider>,
  );
}

describe('FormDesigner & LowCodeFormsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lowcode:form:view',
        'lowcode:form:add',
        'lowcode:form:edit',
        'lowcode:form:delete',
        'lowcode:form:publish',
      ],
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
    });

    mocks.dictPageTypes.mockResolvedValue({
      items: [],
      total: 0,
      page: 1,
      pageSize: 100,
    });
    mocks.dictItemsByCode.mockResolvedValue([]);
    mocks.menuTree.mockResolvedValue([
      {
        id: 'm-lowcode',
        title: '低代码平台',
        type: 1,
        sort: 1,
        visible: true,
        client: 'all',
        children: [],
      },
    ]);
  });

  it('adds fields from palette, edits properties, and supports undo/redo', async () => {
    const user = userEvent.setup();
    const initial = createDefaultFormDesign();
    initial.main.code = 'purchase';
    initial.main.name = '采购单';

    wrapUi(<FormDesigner initialDesign={initial} />);

    // Initially undo & redo are disabled
    const undoBtn = screen.getByRole('button', { name: /撤\s*销/ });
    const redoBtn = screen.getByRole('button', { name: /重\s*做/ });
    expect(undoBtn).toBeDisabled();
    expect(redoBtn).toBeDisabled();

    // Add a single-line input from palette
    await user.click(screen.getByRole('button', { name: '单行文本' }));
    expect(screen.getByTestId('canvas-field-input_1')).toBeInTheDocument();
    expect(undoBtn).toBeEnabled();

    // Edit label and code in PropertyPanel
    const labelInput = screen.getByLabelText('字段标签');
    await user.clear(labelInput);
    await user.type(labelInput, '采购单号');

    const codeInput = screen.getByLabelText('字段编码');
    await user.clear(codeInput);
    await user.type(codeInput, 'order_no');

    expect(screen.getByTestId('canvas-field-order_no')).toBeInTheDocument();
    expect(
      within(screen.getByTestId('canvas-field-order_no')).getByText('采购单号'),
    ).toBeInTheDocument();

    // Undo multiple steps back to before field addition
    await user.click(undoBtn);
    await user.click(undoBtn);
    // Redo restores latest edit
    await user.click(redoBtn);
    await user.click(redoBtn);
    expect(screen.getByTestId('canvas-field-order_no')).toBeInTheDocument();

    // Undo all the way back to empty canvas
    while (!undoBtn.hasAttribute('disabled')) {
      await user.click(undoBtn);
    }
    expect(screen.queryByTestId('canvas-field-order_no')).not.toBeInTheDocument();
    expect(redoBtn).toBeEnabled();

    // Add sub-table from palette
    await user.click(screen.getByRole('button', { name: /子表/ }));
    expect(screen.getByTestId('canvas-subtable-detail_1')).toBeInTheDocument();
  });

  it('renders live Formily preview modal and shows submitted JSON', async () => {
    const user = userEvent.setup();
    const design: FormDesign = {
      layout: { columns: 2, labelWidth: 100 },
      main: {
        code: 'demo_order',
        name: '示例单据',
        fields: [
          {
            id: 'f1',
            code: 'title',
            label: '单据标题',
            widget: 'input',
            dataType: 'string',
            length: 100,
            required: true,
          },
        ],
      },
      details: [],
    };

    wrapUi(<FormDesigner initialDesign={design} />);

    await user.click(screen.getByRole('button', { name: /预\s*览/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/表单预览：示例单据/)).toBeInTheDocument();

    const titleInput = within(dialog).getByPlaceholderText('请输入单据标题');
    await user.type(titleInput, '测试采购单');

    await user.click(within(dialog).getByRole('button', { name: /提交预览/ }));

    const jsonOutput = await within(dialog).findByTestId('preview-submitted-json');
    expect(jsonOutput.textContent).toContain('"title": "测试采购单"');
  });

  it('requires explicit second confirmation for destructive publish and refreshes authStore me()', async () => {
    const user = userEvent.setup();

    mocks.pageForms.mockResolvedValue({
      items: [
        {
          id: 'form-1',
          code: 'purchase',
          name: '采购单',
          status: 1,
          version: 1,
          designJson: JSON.stringify(createDefaultFormDesign()),
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    mocks.publishPreview.mockResolvedValue({
      hasDestructiveChanges: true,
      changes: [
        {
          kind: 'DropColumn',
          table: 'lc_purchase_purchase',
          column: 'old_col',
          description: '禁用字段 old_col（有损变更）',
          destructive: true,
        },
      ],
    });

    mocks.publishForm.mockResolvedValue({ ok: true });
    mocks.authMe.mockResolvedValue({
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: 'Admin',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [
        {
          id: 'm-new',
          title: '采购单',
          path: '/lowcode/runtime/purchase',
          type: 2,
          sort: 1,
          visible: true,
          client: 'all',
        },
      ],
      permissions: ['lowcode:form:view', 'lc:purchase:view', 'lc:purchase:add'],
    });

    wrapUi(<LowCodeFormsPage />);

    expect(await screen.findByText('采购单')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /新增表单/ })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /^发\s*布$/ }));

    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText(/禁用字段 old_col/)).toBeInTheDocument();
    expect(within(dialog).getByText('检测到有损变更')).toBeInTheDocument();

    // First click moves to second confirmation step without calling publish
    await user.click(within(dialog).getByRole('button', { name: /下一步：确认有损变更/ }));
    expect(mocks.publishForm).not.toHaveBeenCalled();
    expect(within(dialog).getByText(/二次确认：/)).toBeInTheDocument();

    // Destructive confirm button stays disabled until explicit checkbox acknowledgement
    const confirmDestructiveBtn = within(dialog).getByRole('button', {
      name: /确认执行有损发布/,
    });
    expect(confirmDestructiveBtn).toBeDisabled();

    await user.click(
      within(dialog).getByRole('checkbox', {
        name: /我已知晓有损变更风险/,
      }),
    );
    expect(confirmDestructiveBtn).toBeEnabled();

    // Second click executes publish with confirmDestructive: true and refreshes authStore
    await user.click(confirmDestructiveBtn);

    await waitFor(() => {
      expect(mocks.publishForm).toHaveBeenCalledWith('form-1', {
        parentMenuId: null,
        confirmDestructive: true,
      });
    });

    await waitFor(() => {
      expect(mocks.authMe).toHaveBeenCalled();
      expect(useAuthStore.getState().permissions).toContain('lc:purchase:view');
    });
  });

  it('hides action buttons when user lacks lowcode:form:* permissions', async () => {
    useAuthStore.setState({
      permissions: ['lowcode:form:view'],
    });

    mocks.pageForms.mockResolvedValue({
      items: [
        {
          id: 'form-1',
          code: 'purchase',
          name: '采购单',
          status: 0,
          version: 0,
          designJson: JSON.stringify(createDefaultFormDesign()),
        },
      ],
      total: 1,
      page: 1,
      pageSize: 10,
    });

    wrapUi(<LowCodeFormsPage />);

    expect(await screen.findByText('采购单')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /新增表单/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^设\s*计$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^发\s*布$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^删\s*除$/ })).not.toBeInTheDocument();
  });
});
