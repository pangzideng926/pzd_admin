import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { TooltipProvider } from '@/components/ui/tooltip';
import type { DetailTable, Field } from '@/shared/lowcode';
import { DetailTableEditor } from './DetailTableEditor';
import { FieldControl } from './FieldControl';

const mocks = vi.hoisted(() => ({
  queryOptions: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    queryOptions: mocks.queryOptions,
  },
}));

vi.mock('@/features/system/files/fileApi', () => ({
  uploadFile: vi.fn(),
  downloadFile: vi.fn(),
}));

const materialOptions = [
  {
    value: '1990011223344556601',
    label: '磷酸铁锂电芯',
    raw: {
      id: '1990011223344556601',
      code: 'MAT-001',
      spec: '3.2V 100Ah',
      name: '磷酸铁锂电芯',
      stock_uom_id: 'uom-pcs',
    },
  },
  {
    value: '1990011223344556602',
    label: '铝合金外壳',
    raw: {
      id: '1990011223344556602',
      code: 'MAT-002',
      spec: 'CNC-200',
      name: '铝合金外壳',
      stock_uom_id: 'uom-set',
    },
  },
  {
    value: '1990011223344556603',
    label: '绝缘隔膜',
    raw: {
      id: '1990011223344556603',
      code: 'MAT-003',
      spec: '0.15mm',
      name: '绝缘隔膜',
      stock_uom_id: 'uom-roll',
    },
  },
];

function renderWithQuery(ui: React.ReactElement) {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={qc}>
      <TooltipProvider>{ui}</TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('P1 多列选品号弹窗与明细表批量加行', () => {
  beforeAll(() => {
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
    mocks.queryOptions.mockImplementation(async (req: { keyword?: string }) => {
      const kw = (req.keyword ?? '').trim().toLowerCase();
      const filtered = kw
        ? materialOptions.filter(
            (o) =>
              o.label.toLowerCase().includes(kw) ||
              String(o.raw.code).toLowerCase().includes(kw),
          )
        : materialOptions;
      return { items: filtered, total: filtered.length };
    });
  });

  it('LookupControl 应隐藏长雪花ID并展示多列副标题，且 pickerMode=both 时支持打开多列弹窗单选回填', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const field: Field = {
      code: 'material_id',
      label: '品号',
      dataType: 'string',
      control: 'lookup',
      source: {
        type: 'page',
        pageCode: 'md_material',
        valueField: 'id',
        labelField: 'name',
        displayColumns: ['code', 'name', 'spec'],
        pickerMode: 'both',
      },
    };
    const onChange = vi.fn();

    renderWithQuery(
      <FieldControl field={field} value={null} onChange={onChange} />,
    );

    // 下拉选项展示品号编码与规格且不把 19 位雪花 ID 暴露给用户
    await user.click(screen.getByRole('combobox', { name: '品号' }));
    const opt = await screen.findByRole('option', { name: /磷酸铁锂电芯/ });
    expect(opt).toHaveTextContent('MAT-001 · 3.2V 100Ah');
    expect(opt).not.toHaveTextContent('1990011223344556601');

    // 点击「打开品号选择弹窗」按多列表格挑选物料并单选回填
    await user.click(screen.getByRole('button', { name: '打开品号选择弹窗' }));
    const modal = await screen.findByRole('dialog');
    expect(within(modal).getByText('磷酸铁锂电芯')).toBeInTheDocument();
    expect(within(modal).getByText('MAT-002')).toBeInTheDocument();
    expect(within(modal).getByText('CNC-200')).toBeInTheDocument();

    await user.click(within(modal).getByText('铝合金外壳'));
    expect(onChange).toHaveBeenCalledWith(
      '1990011223344556602',
      expect.objectContaining({
        value: '1990011223344556602',
        label: '铝合金外壳',
      }),
    );
  });

  it('DetailTableEditor 支持「批量选择品号」一次勾选 3 条自动生成 3 行并带出 fill 与注册 raw', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const detail: DetailTable = {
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
            displayColumns: ['code', 'name', 'spec'],
            pickerMode: 'both',
            fill: { uom_id: 'stock_uom_id' },
          },
        },
        { code: 'uom_id', label: '单位', dataType: 'string', control: 'input' },
        { code: 'qty', label: '数量', dataType: 'decimal', scale: 2, control: 'decimal', default: { type: 'const', value: 1 } },
      ],
    };

    const onChange = vi.fn();
    const onOptionRawSelected = vi.fn();

    renderWithQuery(
      <DetailTableEditor
        detail={detail}
        rows={[{ material_id: null, uom_id: '', qty: null }]}
        onOptionRawSelected={onOptionRawSelected}
        onChange={onChange}
      />,
    );

    // 点击「批量选择品号」打开多选弹窗
    await user.click(screen.getByRole('button', { name: '批量选择品号' }));
    const modal = await screen.findByRole('dialog');

    await user.click(within(modal).getByRole('checkbox', { name: '选择 磷酸铁锂电芯' }));
    await user.click(within(modal).getByRole('checkbox', { name: '选择 铝合金外壳' }));
    await user.click(within(modal).getByRole('checkbox', { name: '选择 绝缘隔膜' }));
    await user.click(within(modal).getByRole('button', { name: '确认选择（3）' }));

    await waitFor(() => {
      expect(onChange).toHaveBeenCalledWith([
        { material_id: '1990011223344556601', uom_id: 'uom-pcs', qty: 1 },
        { material_id: '1990011223344556602', uom_id: 'uom-set', qty: 1 },
        { material_id: '1990011223344556603', uom_id: 'uom-roll', qty: 1 },
      ]);
    });
    expect(onOptionRawSelected).toHaveBeenCalledTimes(3);
  });

  it('将 control_type 列标题显示为「管控方式」并映射中文枚举值 (#39)', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    mocks.queryOptions.mockResolvedValue({
      items: [
        {
          value: '1990011223344556601',
          label: '磷酸铁锂电芯',
          raw: {
            id: '1990011223344556601',
            code: 'MAT-001',
            name: '磷酸铁锂电芯',
            control_type: 'lot',
          },
        },
        {
          value: '1990011223344556602',
          label: '伺服电机',
          raw: {
            id: '1990011223344556602',
            code: 'MAT-002',
            name: '伺服电机',
            control_type: 'unit',
          },
        },
      ],
      total: 2,
      page: 1,
      pageSize: 10,
    });

    const detail: DetailTable = {
      code: 'lines',
      title: '明细',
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
            displayColumns: ['code', 'name', 'control_type'],
            pickerMode: 'modal',
          },
        },
      ],
    };

    renderWithQuery(
      <DetailTableEditor
        detail={detail}
        rows={[{ material_id: null }]}
        onChange={vi.fn()}
      />,
    );

    await user.click(screen.getByRole('button', { name: '打开品号选择弹窗' }));
    const modal = await screen.findByRole('dialog');

    expect(within(modal).getByText('管控方式')).toHaveClass('normal-case');
    expect(within(modal).queryByText('control_type')).not.toBeInTheDocument();
    expect(within(modal).getByText('批号管控')).toBeInTheDocument();
    expect(within(modal).getByText('单品管控')).toBeInTheDocument();
  });

  it('displayColumns 未显式包含 labelField 时自动在编码列后补齐「名称」列且不重复 (#69)', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    mocks.queryOptions.mockResolvedValue({
      items: [
        {
          value: '1990011223344556601',
          label: '磷酸铁锂电芯',
          raw: {
            id: '1990011223344556601',
            code: 'MAT-001',
            name: '磷酸铁锂电芯',
            spec: '3.2V 100Ah',
            control_type: 'lot',
          },
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
    });

    const detail: DetailTable = {
      code: 'lines',
      title: '明细',
      kind: 'edit',
      allowAdd: true,
      allowDelete: true,
      fields: [
        {
          code: 'material_id',
          label: '物料',
          dataType: 'string',
          control: 'lookup',
          source: {
            type: 'page',
            pageCode: 'md_material',
            valueField: 'id',
            labelField: 'name',
            displayColumns: ['code', 'spec', 'control_type'],
            pickerMode: 'both',
          },
        },
      ],
    };

    renderWithQuery(
      <DetailTableEditor
        detail={detail}
        rows={[{ material_id: null }]}
        onChange={vi.fn()}
      />,
    );

    await user.click(screen.getByRole('button', { name: '批量选择物料' }));
    const modal = await screen.findByRole('dialog');

    const headers = within(modal).getAllByRole('columnheader');
    const headerTexts = headers.map((h) => h.textContent?.trim());
    expect(headerTexts).toContain('编码');
    expect(headerTexts).toContain('名称');
    expect(headerTexts).toContain('规格');
    expect(headerTexts).toContain('管控方式');
    expect(headerTexts.filter((t) => t === '名称')).toHaveLength(1);
    expect(headerTexts.indexOf('名称')).toBe(headerTexts.indexOf('编码') + 1);
    expect(within(modal).getByText('磷酸铁锂电芯')).toBeInTheDocument();
  });
});
