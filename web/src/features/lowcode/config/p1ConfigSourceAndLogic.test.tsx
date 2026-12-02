import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { PageStatus, type Field, type PageConfig, type PageDto } from '@/shared/lowcode';
import { FieldEditor } from './FieldEditor';
import { RulesTab } from './RulesTab';

const mocks = vi.hoisted(() => ({
  dictPageTypes: vi.fn(),
  paramsGetGrouped: vi.fn(),
  pagesAll: vi.fn(),
  dsAll: vi.fn(),
}));

vi.mock('@/app/http', () => ({
  dictApi: {
    pageTypes: mocks.dictPageTypes,
  },
}));

vi.mock('@/features/system/params/api', () => ({
  paramsApi: {
    getGrouped: mocks.paramsGetGrouped,
  },
}));

vi.mock('../api', () => ({
  lowcodePagesApi: {
    all: mocks.pagesAll,
  },
  lowcodeDatasourcesApi: {
    all: mocks.dsAll,
  },
}));

vi.mock('../transitions/api', () => ({
  lowcodeTransitionsApi: {
    byPage: vi.fn().mockResolvedValue([]),
  },
}));

const materialPageDto: PageDto = {
  id: 'p-mat',
  code: 'md_material',
  name: '物料档案',
  status: PageStatus.Published,
  draftJson: '',
  publishedVersion: 1,
  config: {
    basic: {
      code: 'md_material',
      name: '物料档案',
      category: 'master',
      storage: 'auto',
      layout: 'single',
      audit: 'none',
      openMode: 'drawer',
    },
    header: {
      columns: 2,
      fields: [
        { code: 'code', label: '品号编码', dataType: 'string', control: 'input' },
        { code: 'name', label: '物料名称', dataType: 'string', control: 'input' },
        { code: 'spec', label: '规格型号', dataType: 'string', control: 'input' },
        { code: 'stock_uom_id', label: '库存单位', dataType: 'string', control: 'input' },
        { code: 'is_lot_managed', label: '启用批次', dataType: 'bool', control: 'switch' },
      ],
    },
    details: [],
    actions: [],
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 10, client: 'All' },
  },
};

function renderWithQuery(ui: React.ReactElement) {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(<QueryClientProvider client={qc}>{ui}</QueryClientProvider>);
}

function StatefulFieldEditor({
  initialField,
  pageConfig,
  onLatest,
}: {
  initialField: Field;
  pageConfig: PageConfig;
  onLatest: (f: Field) => void;
}) {
  const [field, setField] = useState(initialField);
  return (
    <FieldEditor
      field={field}
      scope="header"
      pageConfig={pageConfig}
      onChange={(next) => {
        setField(next);
        onLatest(next);
      }}
    />
  );
}

describe('P1 配置器数据源全下拉与 ref.*/param.* 自动补全', () => {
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
    mocks.dictPageTypes.mockResolvedValue({
      items: [
        { id: 'd1', code: 'unit_type', name: '计量单位类型', status: 1 },
        { id: 'd2', code: 'disabled_dict', name: '停用字典', status: 0 },
      ],
    });
    mocks.paramsGetGrouped.mockResolvedValue([
      {
        module: '采购',
        items: [
          {
            id: 'prm1',
            key: 'po.max_discount',
            name: '采购最大折扣率',
            module: '采购',
            valueType: 'decimal',
            defaultValue: '0.1',
            scopes: ['global'],
            effectiveGlobalValue: '0.1',
            overrideCount: 0,
            values: [],
          },
        ],
      },
    ]);
    mocks.pagesAll.mockResolvedValue([materialPageDto]);
    mocks.dsAll.mockResolvedValue([]);
  });

  it('FieldEditor 支持 dict 与 page 数据源全下拉选择、displayColumns/pickerMode/requireParams/params/fill 配置', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    let latestField: Field = {
      code: 'material_id',
      label: '品号',
      dataType: 'string',
      control: 'lookup',
      source: {
        type: 'page',
        pageCode: '',
        valueField: 'id',
        labelField: 'name',
      },
    };
    const hostConfig: PageConfig = {
      basic: {
        code: 'pur_order',
        name: '采购订单',
        category: 'business',
        storage: 'auto',
        layout: 'single',
        audit: 'none',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        fields: [
          latestField,
          { code: 'warehouse_id', label: '仓库', dataType: 'string', control: 'lookup' },
          { code: 'uom_id', label: '计量单位', dataType: 'string', control: 'input' },
        ],
      },
      details: [],
      actions: [],
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 10, client: 'All' },
    };

    renderWithQuery(
      <StatefulFieldEditor
        initialField={latestField}
        pageConfig={hostConfig}
        onLatest={(f) => {
          latestField = f;
        }}
      />,
    );

    // 选择目标页面 md_material
    const targetPageTrigger = await screen.findByRole('combobox', {
      name: '目标页面编码',
    });
    await user.click(targetPageTrigger);
    await user.click(await screen.findByRole('option', { name: /物料档案 \(md_material\)/ }));

    // 选中后可点击附加展示列标签（如 品号编码 (code)、规格型号 (spec)）
    await user.click(await screen.findByRole('button', { name: '品号编码 (code)' }));
    await user.click(screen.getByRole('button', { name: '规格型号 (spec)' }));

    // 切换 pickerMode 为 both、开启前置参数锁定 requireParams
    await user.click(screen.getByRole('combobox', { name: '选择交互方式' }));
    await user.click(await screen.findByRole('option', { name: /下拉 \+ 弹窗 \(both\)/ }));
    await user.click(screen.getByRole('switch', { name: '前置参数未填时锁定' }));

    // 添加自动带出映射 uom_id <- stock_uom_id（均通过下拉完成）
    await user.click(screen.getByRole('button', { name: '添加映射' }));
    await user.click(screen.getByRole('combobox', { name: /自动带出映射 \(fill\)-键-1/ }));
    await user.click(await screen.findByRole('option', { name: /计量单位 \(uom_id\)/ }));
    await user.click(screen.getByRole('combobox', { name: /自动带出映射 \(fill\)-值-1/ }));
    await user.click(await screen.findByRole('option', { name: /库存单位 \(stock_uom_id\)/ }));

    await waitFor(() => {
      expect(latestField.source).toEqual(
        expect.objectContaining({
          type: 'page',
          pageCode: 'md_material',
          valueField: 'id',
          labelField: 'name',
          displayColumns: ['code', 'spec'],
          pickerMode: 'both',
          requireParams: true,
          fill: { uom_id: 'stock_uom_id' },
        }),
      );
    });

    // 切到 dict 数据源：仅显示启用状态的字典下拉（停用字典不出现在下拉里）
    await user.click(screen.getByRole('combobox', { name: '数据源类型' }));
    await user.click(await screen.findByRole('option', { name: /数据字典 \(dict\)/ }));

    const dictCombo = await screen.findByRole('combobox', { name: '字典编码' });
    await user.click(dictCombo);
    expect(await screen.findByRole('option', { name: /计量单位类型 \(unit_type\)/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /停用字典/ })).not.toBeInTheDocument();
    await user.click(screen.getByRole('option', { name: /计量单位类型 \(unit_type\)/ }));

    await waitFor(() => {
      expect(latestField.source).toEqual({ type: 'dict', dictCode: 'unit_type' });
    });
  });

  it('RulesTab 中的 JsonLogicEditor 应自动加载并供点选 ref.* 与 param.* 变量', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    let currentConfig: PageConfig = {
      basic: {
        code: 'pur_order',
        name: '采购订单',
        category: 'business',
        storage: 'auto',
        layout: 'masterDetail',
        audit: 'none',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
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
        ],
      },
      details: [],
      actions: [],
      prints: [],
      rules: [
        {
          id: 'r-check',
          type: 'validate',
          scope: 'header',
          trigger: 'save',
          level: 'error',
          message: '测试校验',
          logic: { '==': [{ var: 'head.material_id' }, '1'] },
        },
      ],
      menu: { parentId: '0', sort: 10, client: 'All' },
    };

    const { rerender } = renderWithQuery(
      <RulesTab
        config={currentConfig}
        onChange={(updater) => {
          currentConfig = updater(currentConfig);
        }}
      />,
    );

    // 应渲染 ref.* 下拉与 param.* 下拉，并可点击填入当前规则左/右值
    const refSelect = await screen.findByRole('combobox', {
      name: '选择引用字段 ref.*',
    });
    await user.click(refSelect);
    await user.click(
      await screen.findByRole('option', {
        name: /ref\.material_id\.is_lot_managed/,
      }),
    );

    expect(currentConfig.rules[0].logic).toEqual({
      '==': [{ var: 'ref.material_id.is_lot_managed' }, 1],
    });

    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    rerender(
      <QueryClientProvider client={qc}>
        <RulesTab
          config={currentConfig}
          onChange={(updater) => {
            currentConfig = updater(currentConfig);
          }}
        />
      </QueryClientProvider>,
    );

    const paramSelect = await screen.findByRole('combobox', {
      name: '选择系统参数 param.*',
    });
    await user.click(paramSelect);
    await user.click(
      await screen.findByRole('option', {
        name: /param\.po\.max_discount/,
      }),
    );

    expect(currentConfig.rules[0].logic).toEqual({
      '==': [{ var: 'param.po.max_discount' }, 1],
    });
  });
});
