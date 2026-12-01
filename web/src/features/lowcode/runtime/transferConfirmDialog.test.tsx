import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { PageConfig } from '@/shared/lowcode';
import { TransferConfirmForm } from './TransferConfirmDialog';

const apiMocks = vi.hoisted(() => ({
  queryOptions: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    queryOptions: apiMocks.queryOptions,
  },
}));

const line1Id = '2127599838081191937';
const line2Id = '2127599838081191938';

const config = {
  details: [
    {
      code: 'lines',
      title: '单据明细',
      kind: 'edit',
      fields: [
        {
          code: 'material_id',
          label: '物料',
          source: {
            type: 'page',
            pageCode: 'md_material',
            valueField: 'id',
            labelField: 'name',
          },
        },
        {
          code: 'uom_id',
          label: '单位',
          source: {
            type: 'page',
            pageCode: 'md_uom',
            valueField: 'id',
            labelField: 'name',
          },
        },
        {
          code: 'to_warehouse_id',
          label: '目标仓库',
          source: {
            type: 'page',
            pageCode: 'md_warehouse',
            valueField: 'id',
            labelField: 'name',
          },
        },
        {
          code: 'to_location_id',
          label: '目标库位',
          source: {
            type: 'page',
            pageCode: 'md_location',
            valueField: 'id',
            labelField: 'name',
          },
        },
      ],
    },
  ],
} as unknown as PageConfig;

const record = {
  id: '2127599838081191936',
  rowVersion: 3,
  doc_no: 'TRF-TEST-0001',
  to_warehouse_id: 'wh2',
  lines: [
    {
      id: line1Id,
      sort: 1,
      material_id: 'mat-1',
      uom_id: 'uom-1',
      qty: 10,
      out_qty: 10,
      in_qty: 4,
      warehouse_id: 'wh1',
      to_warehouse_id: 'wh2',
      to_location_id: 'loc-2a',
    },
    {
      id: line2Id,
      sort: 2,
      material_id: 'mat-2',
      uom_id: 'uom-1',
      qty: 4,
      out_qty: 4,
      in_qty: 0,
      warehouse_id: 'wh1',
      to_warehouse_id: 'wh2',
      to_location_id: 'loc-2a',
    },
  ],
};

function renderForm(onSubmit = vi.fn()) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <TransferConfirmForm record={record} config={config} onSubmit={onSubmit} />
    </QueryClientProvider>,
  );
  return { onSubmit, queryClient };
}

describe('TransferConfirmForm', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    apiMocks.queryOptions.mockImplementation(async (req: {
      source?: { pageCode?: string };
      values?: string[];
    }) => {
      const pageCode = req.source?.pageCode;
      const names: Record<string, string> = {
        'mat-1': '钢板',
        'mat-2': '螺栓',
        'uom-1': '件',
        wh2: '二仓',
        'loc-2a': '二仓-01位',
      };
      return {
        items: (req.values ?? [])
          .filter((value) => names[value])
          .map((value) => ({
            value,
            label: names[value],
            raw: { id: value, warehouse_id: pageCode === 'md_location' ? 'wh2' : undefined },
          })),
        total: req.values?.length ?? 0,
      };
    });
  });

  it('默认把每行本次调入数量填满剩余在途，并构造 lineQtys 字符串行 ID payload', async () => {
    const user = userEvent.setup();
    const { onSubmit } = renderForm();

    expect(await screen.findByText('钢板')).toBeInTheDocument();
    expect(screen.getByLabelText('第1行本次调入数量')).toHaveValue(6);
    expect(screen.getByLabelText('第2行本次调入数量')).toHaveValue(4);

    await user.click(screen.getByRole('button', { name: '确认调入' }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit).toHaveBeenCalledWith({
      payload: {
        lineQtys: {
          [line1Id]: 6,
          [line2Id]: 4,
        },
      },
    });
    const payload = onSubmit.mock.calls[0][0].payload as Record<string, unknown>;
    expect(Object.keys(payload.lineQtys as Record<string, number>)).toEqual([
      line1Id,
      line2Id,
    ]);
    expect(payload).not.toHaveProperty('reason');
  });

  it('部分调入时先要求少收原因，填写后随 payload 提交', async () => {
    const user = userEvent.setup();
    const { onSubmit } = renderForm();

    const qtyInput = await screen.findByLabelText('第1行本次调入数量');
    await user.clear(qtyInput);
    await user.type(qtyInput, '3');
    await user.click(screen.getByRole('button', { name: '确认调入' }));

    expect(
      await screen.findByText('调入数量小于可调数量时必须填写少收原因'),
    ).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();

    await user.type(screen.getByLabelText('少收原因'), '运输破损少收');
    await user.click(screen.getByRole('button', { name: '确认调入' }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit).toHaveBeenCalledWith({
      payload: {
        lineQtys: {
          [line1Id]: 3,
          [line2Id]: 4,
        },
        reason: '运输破损少收',
      },
    });
  });

  it('超调在前端拦截，数量填 0 的行会从 lineQtys 中省略以支持逐行确认', async () => {
    const user = userEvent.setup();
    const { onSubmit } = renderForm();

    const qtyInput = await screen.findByLabelText('第1行本次调入数量');
    await user.clear(qtyInput);
    await user.type(qtyInput, '99');
    await user.click(screen.getByRole('button', { name: '确认调入' }));

    expect(
      await screen.findAllByText('调入数量不能超过可调数量 6'),
    ).not.toHaveLength(0);
    expect(onSubmit).not.toHaveBeenCalled();

    await user.clear(qtyInput);
    await user.type(qtyInput, '0');
    await user.click(screen.getByRole('button', { name: '确认调入' }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit).toHaveBeenCalledWith({
      payload: {
        lineQtys: {
          [line2Id]: 4,
        },
      },
    });
  });
});
