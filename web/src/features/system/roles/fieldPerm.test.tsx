import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Toaster } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { DataScopeType } from '@/shared/api/types';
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

function renderRolesPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <RolesPage />
      <Toaster />
    </QueryClientProvider>,
  );
}

describe('Role Field Permissions', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'system:role:select',
        'system:role:create',
        'system:role:update',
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
      if (url === '/lc/pages/all') {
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
          pageId: 'f1',
          pageCode: 'purchase_order',
          pageName: '采购订单',
          groups: [
            {
              tableCode: 'purchase_order',
              tableName: '采购订单',
              role: 1,
              fields: [
                {
                  fieldPath: 'header.order_no',
                  code: 'order_no',
                  label: '单号',
                  dataType: 'string',
                  mode: 'Editable',
                },
                {
                  fieldPath: 'header.amount',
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
                  fieldPath: 'details.items.sku',
                  code: 'sku',
                  label: '物料编码',
                  dataType: 'string',
                  mode: 'Editable',
                },
                {
                  fieldPath: 'details.items.qty',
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

  it('hides 字段权限 button when system:role:update permission is missing', async () => {
    useAuthStore.setState({
      permissions: ['system:role:select'],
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
    expect(
      screen.queryByRole('button', { name: /字段权限/ }),
    ).not.toBeInTheDocument();
  });

  it('opens FieldPermDrawer, loads header.* and details.*.* fields, switches modes, applies batch action, and saves payload', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /字段权限/ }));

    const drawer = await screen.findByRole('dialog');
    expect(within(drawer).getByText('字段权限配置 - 普通员工')).toBeInTheDocument();

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/lc/pages/all');
    });

    const formSelect = within(drawer).getByLabelText('选择低代码表单');
    await user.click(formSelect);
    const formOption = await screen.findByRole('option', {
      name: '采购订单 (purchase_order)',
    });
    await user.click(formOption);

    await waitFor(() => {
      expect(mocks.httpGet).toHaveBeenCalledWith('/roles/r1/field-perms/f1');
    });

    expect(await within(drawer).findByText('主表')).toBeInTheDocument();
    expect(within(drawer).getByText('子表')).toBeInTheDocument();
    expect(within(drawer).getByText('header.order_no')).toBeInTheDocument();
    expect(within(drawer).getByText('details.items.sku')).toBeInTheDocument();
    expect(within(drawer).getByText('details.items.qty')).toBeInTheDocument();

    // Switch individual field modes
    const orderNoRow = within(drawer).getByTestId('field-perm-row-header.order_no');
    await user.click(within(orderNoRow).getByRole('tab', { name: '只读' }));

    const amountRow = within(drawer).getByTestId('field-perm-row-header.amount');
    await user.click(within(amountRow).getByRole('tab', { name: '隐藏' }));

    const qtyRow = within(drawer).getByTestId('field-perm-row-details.items.qty');
    await user.click(within(qtyRow).getByRole('tab', { name: '可编辑' }));

    // Batch quick-set followed by an override
    await user.click(within(drawer).getByRole('button', { name: '全部只读' }));
    await user.click(within(amountRow).getByRole('tab', { name: '隐藏' }));
    await user.click(within(orderNoRow).getByRole('tab', { name: '可编辑' }));

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.httpPut).toHaveBeenCalledWith('/roles/r1/field-perms/f1', {
        items: [
          { fieldPath: 'header.order_no', mode: 'Editable' },
          { fieldPath: 'header.amount', mode: 'Hidden' },
          { fieldPath: 'details.items.sku', mode: 'ReadOnly' },
          { fieldPath: 'details.items.qty', mode: 'ReadOnly' },
        ],
      });
    });
  });

  it('supports 全部可编辑 and 全部隐藏 batch actions with header.* / details.*.* paths', async () => {
    const user = userEvent.setup();
    renderRolesPage();

    expect(await screen.findByText('普通员工')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /字段权限/ }));

    const drawer = await screen.findByRole('dialog');
    const formSelect = within(drawer).getByLabelText('选择低代码表单');
    await user.click(formSelect);
    await user.click(
      await screen.findByRole('option', { name: '采购订单 (purchase_order)' }),
    );

    expect(
      await within(drawer).findByTestId('field-perm-row-details.items.sku'),
    ).toBeInTheDocument();

    await user.click(within(drawer).getByRole('button', { name: '全部隐藏' }));
    await user.click(within(drawer).getByRole('button', { name: '全部可编辑' }));
    const skuRow = within(drawer).getByTestId('field-perm-row-details.items.sku');
    await user.click(within(skuRow).getByRole('tab', { name: '隐藏' }));

    await user.click(within(drawer).getByRole('button', { name: /保\s*存/ }));

    await waitFor(() => {
      expect(mocks.httpPut).toHaveBeenCalledWith('/roles/r1/field-perms/f1', {
        items: [
          { fieldPath: 'header.order_no', mode: 'Editable' },
          { fieldPath: 'header.amount', mode: 'Editable' },
          { fieldPath: 'details.items.sku', mode: 'Hidden' },
          { fieldPath: 'details.items.qty', mode: 'Editable' },
        ],
      });
    });
  });
});
