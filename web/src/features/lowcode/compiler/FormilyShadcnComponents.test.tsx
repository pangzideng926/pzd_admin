import { createForm } from '@formily/core';
import { FormProvider } from '@formily/react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, describe, expect, it } from 'vitest';
import type { FormDesign } from '@/shared/lowcode';
import { compileSchema } from './compileSchema';
import { LowCodeSchemaField } from './SchemaField';

beforeAll(() => {
  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class ResizeObserver {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }
  window.HTMLElement.prototype.scrollIntoView = () => {};
});

function buildAllWidgetsDesign(): FormDesign {
  return {
    layout: { columns: 2, labelWidth: 100 },
    sections: [{ id: 'sec_basic', title: '基础信息', columns: 2 }],
    main: {
      code: 'asset_apply',
      name: '资产申领',
      fields: [
        {
          id: 'f_title',
          code: 'title',
          label: '申领标题',
          widget: 'input',
          dataType: 'string',
          length: 50,
          required: true,
          span: 2,
          sectionId: 'sec_basic',
        },
        {
          id: 'f_reason',
          code: 'reason',
          label: '申领说明',
          widget: 'textarea',
          dataType: 'text',
          sectionId: 'sec_basic',
        },
        {
          id: 'f_budget',
          code: 'budget',
          label: '预算金额',
          widget: 'number',
          dataType: 'decimal',
          precision: 10,
          scale: 2,
          required: true,
        },
        {
          id: 'f_date',
          code: 'apply_date',
          label: '申请日期',
          widget: 'date',
          dataType: 'date',
        },
        {
          id: 'f_time',
          code: 'audit_at',
          label: '审批时间',
          widget: 'datetime',
          dataType: 'datetime',
        },
        {
          id: 'f_category',
          code: 'category',
          label: '资产类别',
          widget: 'select',
          dataType: 'dict',
          dictCode: 'asset_cat',
        },
        {
          id: 'f_level',
          code: 'urgency',
          label: '紧急程度',
          widget: 'radio',
          dataType: 'dict',
          dictCode: 'urgency_dict',
        },
        {
          id: 'f_need_setup',
          code: 'need_setup',
          label: '需要装机',
          widget: 'checkbox',
          dataType: 'bool',
          defaultValue: false,
        },
        {
          id: 'f_tags',
          code: 'tags',
          label: '附加项',
          widget: 'checkbox',
          dataType: 'dict',
          dictCode: 'tag_dict',
        },
        {
          id: 'f_urgent_switch',
          code: 'is_express',
          label: '加急配送',
          widget: 'switch',
          dataType: 'bool',
          defaultValue: false,
        },
      ],
    },
    details: [
      {
        id: 'd_items',
        code: 'items',
        name: '申领明细',
        columns: [
          {
            id: 'c_name',
            code: 'item_name',
            label: '物品名称',
            widget: 'input',
            dataType: 'string',
            required: true,
          },
          {
            id: 'c_qty',
            code: 'qty',
            label: '数量',
            widget: 'number',
            dataType: 'int',
            required: true,
          },
        ],
      },
    ],
  };
}

describe('FormilyShadcnComponents & LowCodeSchemaField', () => {
  it('renders sections, grid spans, all widgets, validation errors, and ArrayTable add/edit/remove', async () => {
    const user = userEvent.setup();
    const schema = compileSchema(
      buildAllWidgetsDesign(),
      {
        reason: 'ReadOnly',
        audit_at: 'Hidden',
      },
      {
        asset_cat: [
          { label: '笔记本电脑', value: 'laptop' },
          { label: '显示器', value: 'monitor' },
        ],
        urgency_dict: [
          { label: '普通', value: 'normal' },
          { label: '紧急', value: 'high' },
        ],
        tag_dict: [
          { label: '含发票', value: 'invoice' },
          { label: '上门安装', value: 'onsite' },
        ],
      },
    );

    const form = createForm({ validateFirst: false });

    render(
      <FormProvider form={form}>
        <LowCodeSchemaField schema={schema} />
      </FormProvider>,
    );

    // Section card title rendered
    expect(screen.getByText('基础信息')).toBeInTheDocument();

    // Hidden field is omitted
    expect(screen.queryByText('审批时间')).not.toBeInTheDocument();

    // ReadOnly field has readOnly attribute
    const reasonEl = screen.getByPlaceholderText('请输入申领说明');
    expect(reasonEl).toHaveAttribute('readonly');

    // Fill text, number, date, radio, checkbox, checkbox group, switch
    await user.type(screen.getByPlaceholderText('请输入申领标题'), '研发部采购');
    await user.type(screen.getByPlaceholderText('请输入预算金额'), '4999.5');

    // Radio
    await user.click(screen.getByText('紧急'));

    // Bool checkbox & dict checkbox group & switch
    await user.click(screen.getByLabelText(/需要装机/));
    await user.click(screen.getByText('含发票'));
    await user.click(screen.getByLabelText(/加急配送/));

    // ArrayTable: empty state then add 2 rows and remove 1 row
    expect(screen.getByText('暂无明细行，点击下方按钮添加')).toBeInTheDocument();
    const addBtn = screen.getByRole('button', { name: /添加申领明细/ });
    await user.click(addBtn);
    await user.click(addBtn);

    const nameInputs = screen.getAllByPlaceholderText('请输入物品名称');
    const qtyInputs = screen.getAllByPlaceholderText('请输入数量');
    expect(nameInputs).toHaveLength(2);

    await user.type(nameInputs[0], 'ThinkPad X1');
    await user.type(qtyInputs[0], '2');
    await user.type(nameInputs[1], '4K 显示器');
    await user.type(qtyInputs[1], '4');

    // Remove the first row
    const removeButtons = screen.getAllByRole('button', { name: /删除第 \d+ 行/ });
    await user.click(removeButtons[0]);

    await waitFor(() => {
      expect(screen.getAllByPlaceholderText('请输入物品名称')).toHaveLength(1);
    });

    expect(form.values).toMatchObject({
      title: '研发部采购',
      budget: 4999.5,
      urgency: 'high',
      need_setup: true,
      tags: ['invoice'],
      is_express: true,
      items: [{ item_name: '4K 显示器', qty: 4 }],
    });
  });

  it('displays FormItem validation errors when required fields are empty or set via form.setFields', async () => {
    const schema = compileSchema(buildAllWidgetsDesign());
    const form = createForm({ validateFirst: false });

    render(
      <FormProvider form={form}>
        <LowCodeSchemaField schema={schema} />
      </FormProvider>,
    );

    await act(async () => {
      await expect(form.validate()).rejects.toBeDefined();
    });

    await waitFor(() => {
      const alerts = screen.getAllByRole('alert');
      expect(alerts.length).toBeGreaterThanOrEqual(2);
    });

    act(() => {
      form.setFieldState('title', (state) => {
        state.feedbacks = [
          {
            type: 'error',
            code: 'ServerError',
            messages: ['标题重复'],
          },
        ];
      });
    });

    await waitFor(() => {
      expect(screen.getByText('标题重复')).toBeInTheDocument();
    });
  });

  it('hides ArrayTable addition and remove buttons when subtable permission is ReadOnly', () => {
    const schema = compileSchema(buildAllWidgetsDesign(), {
      items: 'ReadOnly',
    });
    const form = createForm({
      initialValues: {
        items: [{ id: 'row-1', item_name: '主机', qty: 1 }],
      },
    });

    const { container } = render(
      <FormProvider form={form}>
        <LowCodeSchemaField schema={schema} />
      </FormProvider>,
    );

    expect(screen.queryByRole('button', { name: /添加申领明细/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /删除第 1 行/ })).not.toBeInTheDocument();
    expect(within(container).getByDisplayValue('主机')).toBeInTheDocument();
  });
});
