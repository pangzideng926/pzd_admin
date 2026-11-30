import { describe, expect, it } from 'vitest';
import type { FormDesign } from '@/shared/lowcode';
import { compileSchema } from './compileSchema';

function buildFullWidgetDesign(): FormDesign {
  return {
    layout: { columns: 3, labelWidth: 120 },
    sections: [
      { id: 'sec1', title: '基本信息', columns: 2 },
    ],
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
          length: 50,
          required: true,
          span: 2,
          sectionId: 'sec1',
        },
        {
          id: 'f2',
          code: 'remark',
          label: '备注',
          widget: 'textarea',
          dataType: 'text',
          length: 500,
          sectionId: 'sec1',
        },
        {
          id: 'f3',
          code: 'amount',
          label: '金额',
          widget: 'number',
          dataType: 'decimal',
          precision: 12,
          scale: 2,
          required: true,
        },
        {
          id: 'f4',
          code: 'order_date',
          label: '下单日期',
          widget: 'date',
          dataType: 'date',
        },
        {
          id: 'f5',
          code: 'audit_time',
          label: '审核时间',
          widget: 'datetime',
          dataType: 'datetime',
        },
        {
          id: 'f6',
          code: 'status',
          label: '状态',
          widget: 'select',
          dataType: 'dict',
          dictCode: 'order_status',
        },
        {
          id: 'f7',
          code: 'priority',
          label: '优先级',
          widget: 'radio',
          dataType: 'dict',
          dictCode: 'priority_level',
        },
        {
          id: 'f8',
          code: 'tags',
          label: '标签',
          widget: 'checkbox',
          dataType: 'dict',
          dictCode: 'order_tags',
        },
        {
          id: 'f9',
          code: 'is_urgent',
          label: '是否加急',
          widget: 'switch',
          dataType: 'bool',
          defaultValue: false,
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
            length: 40,
            required: true,
          },
          {
            id: 'c2',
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

interface SchemaNodeShape {
  type?: string;
  title?: string;
  required?: boolean;
  default?: unknown;
  enum?: unknown[];
  'x-component'?: string;
  'x-component-props'?: Record<string, unknown>;
  'x-decorator-props'?: Record<string, unknown>;
  'x-validator'?: unknown[];
  'x-display'?: string;
  'x-pattern'?: string;
  items?: SchemaNodeShape;
  properties?: Record<string, SchemaNodeShape>;
}

describe('compileSchema', () => {
  it('compiles FormGrid, Card sections, all 9 widgets, validation rules, and dict options', () => {
    const schema = compileSchema(buildFullWidgetDesign(), undefined, {
      order_status: [
        { label: '草稿', value: 'draft' },
        { label: '已审核', value: 'approved' },
      ],
      priority_level: [{ label: '高', value: 'high' }],
      order_tags: [{ label: '重点', value: 'key' }],
    }) as SchemaNodeShape;

    const layoutNode = schema.properties?.__layout__ as SchemaNodeShape;
    expect(layoutNode['x-component']).toBe('FormLayout');
    expect(layoutNode['x-component-props']).toEqual({ labelWidth: 120 });

    const rootProps = layoutNode.properties as Record<string, SchemaNodeShape>;
    // Ungrouped fields grid
    expect(rootProps.__main_grid__['x-component']).toBe('FormGrid');
    expect(rootProps.__main_grid__['x-component-props']).toEqual({
      maxColumns: 3,
      labelWidth: 120,
    });

    // Section Card
    const secCard = rootProps.__section_sec1__;
    expect(secCard['x-component']).toBe('Card');
    expect(secCard['x-component-props']?.title).toBe('基本信息');
    const secGrid = secCard.properties!.grid;
    expect(secGrid['x-component']).toBe('FormGrid');
    expect(secGrid['x-component-props']?.maxColumns).toBe(2);

    // Check widgets
    expect(secGrid.properties!.order_no['x-component']).toBe('Input');
    expect(secGrid.properties!.order_no.required).toBe(true);
    expect(secGrid.properties!.order_no['x-decorator-props']).toEqual({ gridSpan: 2 });
    expect(secGrid.properties!.order_no['x-validator']).toEqual([
      expect.objectContaining({ max: 50 }),
    ]);

    expect(secGrid.properties!.remark['x-component']).toBe('Input.TextArea');

    const mainProps = rootProps.__main_grid__.properties!;
    expect(mainProps.amount['x-component']).toBe('NumberPicker');
    expect(mainProps.amount['x-component-props']?.precision).toBe(2);
    expect(mainProps.amount['x-validator']).toHaveLength(1);

    expect(mainProps.order_date['x-component']).toBe('DatePicker');
    expect(mainProps.order_date['x-component-props']?.format).toBe('YYYY-MM-DD');

    expect(mainProps.audit_time['x-component']).toBe('DatePicker');
    expect(mainProps.audit_time['x-component-props']?.showTime).toBe(true);
    expect(mainProps.audit_time['x-component-props']?.format).toBe('YYYY-MM-DD HH:mm:ss');

    expect(mainProps.status['x-component']).toBe('Select');
    expect(mainProps.status.enum).toEqual([
      { label: '草稿', value: 'draft' },
      { label: '已审核', value: 'approved' },
    ]);

    expect(mainProps.priority['x-component']).toBe('Radio.Group');
    expect(mainProps.tags['x-component']).toBe('Checkbox.Group');
    expect(mainProps.is_urgent['x-component']).toBe('Switch');
    expect(mainProps.is_urgent.default).toBe(false);
  });

  it('compiles sub-tables to ArrayTable with Index, columns, Remove, and Addition', () => {
    const schema = compileSchema(buildFullWidgetDesign()) as SchemaNodeShape;
    const layoutProps = schema.properties!.__layout__.properties!;
    const subSchema = layoutProps.items;

    expect(subSchema.type).toBe('array');
    expect(subSchema['x-component']).toBe('ArrayTable');
    expect(subSchema.default).toEqual([]);
    expect(subSchema.properties!.add['x-component']).toBe('ArrayTable.Addition');

    const itemProps = subSchema.items!.properties!;
    expect(itemProps.__index__.properties!.index['x-component']).toBe('ArrayTable.Index');
    expect(itemProps.__col_sku__['x-component']).toBe('ArrayTable.Column');
    expect(itemProps.__col_sku__.properties!.sku['x-component']).toBe('Input');
    expect(itemProps.__col_sku__.properties!.sku.required).toBe(true);
    expect(itemProps.__col_qty__.properties!.qty['x-component']).toBe('NumberPicker');
    expect(itemProps.__operations__.properties!.remove['x-component']).toBe('ArrayTable.Remove');
  });

  it('applies Hidden and ReadOnly field permissions to main fields and sub-table columns', () => {
    const schema = compileSchema(buildFullWidgetDesign(), {
      order_no: 'ReadOnly',
      amount: 'Hidden',
      'items.sku': 'Hidden',
      'items.qty': 'ReadOnly',
    }) as SchemaNodeShape;

    const layoutProps = schema.properties!.__layout__.properties!;
    const secGridProps = layoutProps.__section_sec1__.properties!.grid.properties!;
    const mainGridProps = layoutProps.__main_grid__.properties!;
    const itemProps = layoutProps.items.items!.properties!;

    expect(secGridProps.order_no['x-pattern']).toBe('readOnly');
    expect(mainGridProps.amount['x-display']).toBe('none');
    expect(itemProps.__col_sku__['x-display']).toBe('none');
    expect(itemProps.__col_sku__.properties!.sku['x-display']).toBe('none');
    expect(itemProps.__col_qty__.properties!.qty['x-pattern']).toBe('readOnly');
  });

  it('produces JSON-serializable schema with no functions', () => {
    const schema = compileSchema(buildFullWidgetDesign());
    const roundTrip = JSON.parse(JSON.stringify(schema));
    expect(roundTrip).toEqual(schema);
  });
});
