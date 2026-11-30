import { describe, expect, it } from 'vitest';
import { compileListConfig, compileMeta } from './compileMeta';
import type { FormDesign } from './types';

const sampleDesign: FormDesign = {
  layout: { columns: 2, labelWidth: 110 },
  main: {
    code: 'purchase',
    name: '采购单',
    fields: [
      {
        id: 'f1',
        code: 'order_no',
        label: '采购单号',
        widget: 'input',
        dataType: 'string',
        required: true,
        unique: true,
        list: { show: true, search: true, sortable: true, width: 160 },
      },
      {
        id: 'f2',
        code: 'total_amount',
        label: '总金额',
        widget: 'number',
        dataType: 'decimal',
        list: { show: true, search: false, sortable: true, width: 120 },
      },
      {
        id: 'f3',
        code: 'remark',
        label: '备注',
        widget: 'textarea',
        dataType: 'text',
        list: { show: false, search: false, sortable: false },
      },
      {
        id: 'f4',
        code: 'status',
        label: '状态',
        widget: 'select',
        dataType: 'dict',
        dictCode: 'order_status',
        list: { show: true, search: true, sortable: false },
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
          length: 80,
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

describe('compileMeta & compileListConfig', () => {
  it('compiles main and detail tables with physical names and column defaults', () => {
    const meta = compileMeta(sampleDesign);

    expect(meta.formCode).toBe('purchase');
    expect(meta.formName).toBe('采购单');
    expect(meta.tables).toHaveLength(2);

    expect(meta.tables[0]).toMatchObject({
      role: 'Main',
      code: 'purchase',
      physicalName: 'lc_purchase_purchase',
      name: '采购单',
      sort: 0,
    });
    expect(meta.tables[0].columns).toHaveLength(4);
    expect(meta.tables[0].columns[0]).toMatchObject({
      tableCode: 'purchase',
      code: 'order_no',
      dataType: 'string',
      length: 200,
      required: true,
      unique: true,
      sort: 1,
    });
    expect(meta.tables[0].columns[1]).toMatchObject({
      tableCode: 'purchase',
      code: 'total_amount',
      dataType: 'decimal',
      precision: 18,
      scale: 2,
      sort: 2,
    });
    expect(meta.tables[0].columns[3]).toMatchObject({
      tableCode: 'purchase',
      code: 'status',
      dataType: 'dict',
      dictCode: 'order_status',
      length: 64,
    });

    expect(meta.tables[1]).toMatchObject({
      role: 'Detail',
      code: 'items',
      physicalName: 'lc_purchase_items',
      name: '采购明细',
      sort: 1,
    });
    expect(meta.tables[1].columns).toHaveLength(2);
    expect(meta.columns).toHaveLength(6);
  });

  it('compiles list configuration with visible columns and searchable fields', () => {
    const listConfig = compileListConfig(sampleDesign);

    expect(listConfig.formCode).toBe('purchase');
    expect(listConfig.columns.map((c) => c.code)).toEqual([
      'order_no',
      'total_amount',
      'status',
    ]);
    expect(listConfig.columns[0]).toMatchObject({
      code: 'order_no',
      label: '采购单号',
      width: 160,
      sortable: true,
      search: true,
    });
    expect(listConfig.searchFields.map((s) => s.code)).toEqual([
      'order_no',
      'status',
    ]);
  });
});
