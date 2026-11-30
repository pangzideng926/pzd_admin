import { describe, expect, it } from 'vitest';
import type { FormDesign } from './types';
import { validateDesign } from './validateDesign';

function makeValidDesign(): FormDesign {
  return {
    layout: { columns: 2, labelWidth: 100 },
    main: {
      code: 'purchase_order',
      name: '采购单',
      fields: [
        {
          id: 'f1',
          code: 'order_no',
          label: '单据编号',
          widget: 'input',
          dataType: 'string',
          length: 64,
          required: true,
        },
        {
          id: 'f2',
          code: 'amount',
          label: '总金额',
          widget: 'number',
          dataType: 'decimal',
          precision: 18,
          scale: 2,
        },
        {
          id: 'f3',
          code: 'status',
          label: '单据状态',
          widget: 'select',
          dataType: 'dict',
          dictCode: 'order_status',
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
            code: 'material_name',
            label: '物料名称',
            widget: 'input',
            dataType: 'string',
            length: 120,
            required: true,
          },
          {
            id: 'c2',
            code: 'qty',
            label: '数量',
            widget: 'number',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
          },
        ],
      },
    ],
  };
}

describe('validateDesign', () => {
  it('returns no errors for a valid master-detail design', () => {
    const errors = validateDesign(makeValidDesign());
    expect(errors).toEqual([]);
  });

  it('rejects invalid form, sub-table, and field codes', () => {
    const design = makeValidDesign();
    design.main.code = '1Invalid-Code';
    design.main.fields[0].code = 'BadCode';
    design.details[0].code = 'Sub_Table';

    const errors = validateDesign(design);
    const paths = errors.map((e) => e.path);
    expect(paths).toContain('main.code');
    expect(paths).toContain('main.fields[0].code');
    expect(paths).toContain('details[0].code');
  });

  it('rejects reserved column names on main fields and sub-table columns', () => {
    const design = makeValidDesign();
    design.main.fields[0].code = 'tenant_id';
    design.details[0].columns[0].code = 'main_id';
    design.details[0].columns[1].code = 'sort';

    const errors = validateDesign(design);
    expect(errors.some((e) => e.path === 'main.fields[0].code' && e.code === 'tenant_id')).toBe(true);
    expect(errors.some((e) => e.path === 'details[0].columns[0].code' && e.code === 'main_id')).toBe(true);
    expect(errors.some((e) => e.path === 'details[0].columns[1].code' && e.code === 'sort')).toBe(true);
  });

  it('requires unique field codes within each table, while allowing same column code across different tables', () => {
    const design = makeValidDesign();
    // Duplicate in main table
    design.main.fields.push({
      id: 'f4',
      code: 'order_no',
      label: '重复编号',
      widget: 'input',
      dataType: 'string',
    });
    // Same code in detail table as main table is allowed
    design.details[0].columns.push({
      id: 'c3',
      code: 'amount',
      label: '明细金额',
      widget: 'number',
      dataType: 'decimal',
      precision: 12,
      scale: 2,
    });
    // Duplicate inside the same detail table
    design.details[0].columns.push({
      id: 'c4',
      code: 'qty',
      label: '重复数量',
      widget: 'number',
      dataType: 'int',
    });

    const errors = validateDesign(design);
    expect(errors.some((e) => e.path === 'main.fields[3].code')).toBe(true);
    expect(errors.some((e) => e.path === 'details[0].columns[3].code')).toBe(true);
    expect(errors.some((e) => e.path === 'details[0].columns[2].code')).toBe(false);
  });

  it('requires dictCode when dataType is dict', () => {
    const design = makeValidDesign();
    design.main.fields[2].dictCode = '';

    const errors = validateDesign(design);
    expect(errors).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ path: 'main.fields[2].dictCode' }),
      ]),
    );
  });

  it('validates string length (1..4000) and decimal precision (1..38) / scale (0..precision)', () => {
    const design = makeValidDesign();
    design.main.fields[0].length = 4001;
    design.main.fields[1].precision = 39;
    design.main.fields[1].scale = 40;
    design.details[0].columns[0].length = 0;

    const errors = validateDesign(design);
    const paths = errors.map((e) => e.path);
    expect(paths).toContain('main.fields[0].length');
    expect(paths).toContain('main.fields[1].precision');
    expect(paths).toContain('main.fields[1].scale');
    expect(paths).toContain('details[0].columns[0].length');
  });

  it('rejects duplicate sub-table codes or sub-table code colliding with main code', () => {
    const design = makeValidDesign();
    design.details.push({
      id: 'd2',
      code: 'items',
      name: '重复子表',
      columns: [],
    });
    design.details.push({
      id: 'd3',
      code: 'purchase_order',
      name: '与主表重名',
      columns: [],
    });

    const errors = validateDesign(design);
    expect(errors.some((e) => e.path === 'details[1].code')).toBe(true);
    expect(errors.some((e) => e.path === 'details[2].code')).toBe(true);
  });
});
