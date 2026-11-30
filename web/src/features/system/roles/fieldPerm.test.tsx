import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App as AntdApp, ConfigProvider } from 'antd';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { compileSchema } from '@/features/lowcode/compiler/compileSchema';
import { DataScopeType } from '@/shared/api/types';
import type { FormDesign } from '@/shared/lowcode';
import RolesPage from './index';

const mocks = vi.hoisted(() => ({
  rolePage: vi.fn(),
  roleGet: vi.fn(),
  roleCreate: vi.fn(),
  roleUpdate: vi.fn(),
  roleRemove: vi.fn(),
  orgTree: vi.fn(),
  menuTree: vi.fn(),
  httpGet: vi.fn(),
  httpPut: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  http: {
    get: mocks.httpGet,
    put: mocks.httpPut,
  },
  roleApi: {
    page: mocks.rolePage,
    get: mocks.roleGet,
    create: mocks.roleCreate,
    update: mocks.roleUpdate,
    remove: mocks.roleRemove,
  },
  orgApi: {
    tree: mocks.orgTree,
  },
  menuApi: {
    tree: mocks.menuTree,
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
});

function renderRolesPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <ConfigProvider>
        <AntdApp>
          <RolesPage />
        </AntdApp>
      </ConfigProvider>
    </QueryClientProvider>,
  );
}

describe('Role Field Permissions', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'system:role:list',
        'system:role:add',
        'system:role:edit',
        'system:role:delete',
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

    mocks.rolePage.mockResolvedValue({
      items: [
        {
          id: 'r1',
          name: '普通员工',
          code: 'staff',
          dataScope: DataScopeType.Self,
          sort: 1,
          status: 1,
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });

    mocks.httpGet.mockImplementation((url: string) => {
      if (url === '/lowcode/forms/all') {
        return Promise.resolve([
          {
            id: 'f1',
            code: 'purchase_order',
            name: '采购订单',
            status: 1,
          },
        ]);
      }
      if (url === '/roles/r1/field-perms/f1') {
        return Promise.resolve({
          formId: 'f1',
          formCode: 'purchase_order',
          formName: '采购订单',
          groups: [
            {
              tableCode: 'purchase_order',
              tableName: '采购订单',
              role: 1,
              fields: [
                {
                  fieldPath: 'order_no',
                  code: 'order_no',
                  label: '单号',
                  dataType: 'string',
                  mode: 'Editable',
                },
                {
                  fieldPath: 'amount',
                  code: 'amount',
                  label: '金额',
                  dataType: 'decimal',
                  mode: 'ReadOnly',
                },
              ],
            },
            {
              tableCode: 'items',
              tableName: '采购明细',
              role: 2,
              fields: [
                {
                  fieldPath: 'items.sku',
                  code: 'sku',
                  label: '物料编码',
                  dataType: 'string',
                  mode: 'Editable',
                },
                {
                  fieldPath: 'items.qty',
                  code: 'qty',
                  label: '数量',
                  dataType: 'int',
                  mode: 'Hidden',
                },
              ],
            },
          ],
        });
      }
      return Promise.resolve([]);
    });

    mocks.httpPut.mockResolvedValue(undefined);
  });

  it('hides 字段权限 button when system:role:edit permission is missing', async () => {
    useAuthStore.setState({
      permissions: ['system:role:list'],
      user: {
        id: '2',
        tenantId: '10',
        account: 'viewer',
        name: 'Viewer',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /字段权限/ })).not.toBeInTheDocument();
  });

  it('opens FieldPermDrawer, loads main and detail fields, switches modes, applies batch action, and saves payload', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /字段权限/ }));

    const drawer = await screen.findByRole('dialog');
    expect(within(drawer).getByText('字段权限配置 - 普通员工')).toBeInTheDocument();

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/lowcode/forms/all');
    });

    const formSelect = within(drawer).getByLabelText('选择低代码表单');
    fireEvent.mouseDown(formSelect);
    const formOption = await screen.findByText('采购订单 (purchase_order)');
    await user.click(formOption);

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/roles/r1/field-perms/f1');
    });

    expect(await within(drawer).findByText('主表')).toBeInTheDocument();
    expect(within(drawer).getByText('子表')).toBeInTheDocument();
    expect(within(drawer).getByText('order_no')).toBeInTheDocument();
    expect(within(drawer).getByText('items.sku')).toBeInTheDocument();
    expect(within(drawer).getByText('items.qty')).toBeInTheDocument();

    // Switch individual field modes
    const orderNoRow = within(drawer).getByTestId('field-perm-row-order_no');
    await user.click(within(orderNoRow).getByText('只读'));

    const amountRow = within(drawer).getByTestId('field-perm-row-amount');
    await user.click(within(amountRow).getByText('隐藏'));

    const qtyRow = within(drawer).getByTestId('field-perm-row-items.qty');
    await user.click(within(qtyRow).getByText('可编辑'));

    // Batch quick-set followed by an override
    await user.click(within(drawer).getByRole('button', { name: '全部只读' }));
    await user.click(within(amountRow).getByText('隐藏'));
    await user.click(within(orderNoRow).getByText('可编辑'));

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.httpPut).toHaveBeenCalledWith('/roles/r1/field-perms/f1', {
        items: [
          { fieldPath: 'order_no', mode: 'Editable' },
          { fieldPath: 'amount', mode: 'Hidden' },
          { fieldPath: 'items.sku', mode: 'ReadOnly' },
          { fieldPath: 'items.qty', mode: 'ReadOnly' },
        ],
      });
    });
  });

  it('supports 全部可编辑 and 全部隐藏 batch actions', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /字段权限/ }));

    const drawer = await screen.findByRole('dialog');
    const formSelect = within(drawer).getByLabelText('选择低代码表单');
    fireEvent.mouseDown(formSelect);
    await user.click(await screen.findByText('采购订单 (purchase_order)'));

    expect(await within(drawer).findByTestId('field-perm-row-items.sku')).toBeInTheDocument();

    await user.click(within(drawer).getByRole('button', { name: '全部隐藏' }));
    await user.click(within(drawer).getByRole('button', { name: '全部可编辑' }));
    const skuRow = within(drawer).getByTestId('field-perm-row-items.sku');
    await user.click(within(skuRow).getByText('隐藏'));

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.httpPut).toHaveBeenCalledWith('/roles/r1/field-perms/f1', {
        items: [
          { fieldPath: 'order_no', mode: 'Editable' },
          { fieldPath: 'amount', mode: 'Editable' },
          { fieldPath: 'items.sku', mode: 'Hidden' },
          { fieldPath: 'items.qty', mode: 'Editable' },
        ],
      });
    });
  });

  it('compileSchema applies Hidden and ReadOnly field permissions on main and detail fields', () => {
    const design: FormDesign = {
      layout: { columns: 2, labelWidth: 100 },
      main: {
        code: 'purchase_order',
        name: '采购订单',
        fields: [
          {
            id: 'f1',
            code: 'order_no',
            label: '单号',
            widget: 'input',
            dataType: 'string',
            required: true,
          },
          {
            id: 'f2',
            code: 'amount',
            label: '金额',
            widget: 'number',
            dataType: 'decimal',
          },
          {
            id: 'f3',
            code: 'remark',
            label: '备注',
            widget: 'textarea',
            dataType: 'text',
          },
        ],
      },
      details: [
        {
          id: 'd1',
          code: 'items',
          name: '采购明细',
          columns: [
            {
              id: 'c1',
              code: 'sku',
              label: '物料编码',
              widget: 'input',
              dataType: 'string',
            },
            {
              id: 'c2',
              code: 'qty',
              label: '数量',
              widget: 'number',
              dataType: 'int',
            },
          ],
        },
      ],
    };

    const schema = compileSchema(design, {
      order_no: 'ReadOnly',
      amount: 'Hidden',
      remark: 'Editable',
      'items.sku': 'Hidden',
      'items.qty': 'ReadOnly',
    }) as {
      properties: {
        __layout__: {
          properties: {
            __main_grid__: {
              properties: Record<string, Record<string, unknown>>;
            };
            items: {
              items: {
                properties: Record<
                  string,
                  Record<string, unknown> & {
                    properties?: Record<string, Record<string, unknown>>;
                  }
                >;
              };
            };
          };
        };
      };
    };

    const layoutProps = schema.properties.__layout__.properties;
    const mainProps = layoutProps.__main_grid__.properties;
    expect(mainProps.order_no['x-pattern']).toBe('readOnly');
    expect(mainProps.amount['x-display']).toBe('none');
    expect(mainProps.remark['x-display']).toBeUndefined();
    expect(mainProps.remark['x-pattern']).toBeUndefined();

    const detailProps = layoutProps.items.items.properties;
    expect(detailProps.__col_sku__['x-display']).toBe('none');
    expect(detailProps.__col_sku__.properties?.sku['x-display']).toBe('none');
    expect(detailProps.__col_qty__['x-display']).toBeUndefined();
    expect(detailProps.__col_qty__.properties?.qty['x-pattern']).toBe('readOnly');
  });
});
