import { describe, expect, it } from 'vitest';
import validateCasesFixture from '../../../../docs/test-fixtures/lowcode-validate-cases.json';
import {
  CONTROL_DATATYPE_COMPATIBILITY,
  DocStatus,
  RESERVED_PAGE_COLUMN_NAMES,
  convertLegacyActionsToPageActions,
  normalizePageConfig,
  type FieldControlType,
  type FieldDataType,
  type PageConfig,
  type SystemPageSourceDescriptor,
} from './pageConfigTypes';
import {
  toPhysicalColumnName,
  validateConfig,
  validateConfigAgainstSystemSource,
} from './validateConfig';

function makeValidConfig(): PageConfig {
  return {
    basic: {
      code: 'purchase_order',
      name: '采购订单',
      category: 'business',
      storage: 'auto',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 70 },
      description: '采购订单主从表',
    },
    header: {
      columns: 2,
      groups: [
        { code: 'base_info', title: '基本信息' },
        { code: 'amount_info', title: '金额信息' },
      ],
      fields: [
        {
          code: 'order_no',
          label: '采购单号',
          dataType: 'string',
          length: 64,
          control: 'serial',
          required: true,
          unique: true,
          default: { type: 'serial' },
          form: { group: 'base_info', span: 1, readonly: true },
          list: { show: true, width: 160, sortable: true, quickFilter: true },
        },
        {
          code: 'supplier_id',
          label: '供应商',
          dataType: 'int',
          control: 'lookup',
          required: true,
          source: {
            type: 'page',
            pageCode: 'supplier',
            valueField: 'id',
            labelField: 'name',
            fill: { supplier_name: 'name' },
          },
          form: { group: 'base_info' },
          list: { show: true },
        },
        {
          code: 'supplier_name',
          label: '供应商名称',
          dataType: 'string',
          length: 100,
          control: 'input',
        },
        {
          code: 'order_date',
          label: '单据日期',
          dataType: 'date',
          control: 'date',
          default: { type: 'today' },
        },
        {
          code: 'delivery_date',
          label: '交货日期',
          dataType: 'date',
          control: 'date',
        },
        {
          code: 'total_amount',
          label: '总金额',
          dataType: 'decimal',
          precision: 18,
          scale: 2,
          control: 'money',
          form: {
            group: 'amount_info',
            readonlyWhen: { '>=': [{ var: 'doc_status' }, 1] },
          },
          list: { show: true, summary: 'sum' },
        },
        {
          code: 'is_urgent',
          label: '加急',
          dataType: 'bool',
          control: 'switch',
        },
        {
          code: 'order_type',
          label: '订单类型',
          dataType: 'string',
          length: 32,
          control: 'select',
          source: { type: 'dict', dictCode: 'po_type' },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '采购明细',
        kind: 'edit',
        blankRow: true,
        allowAdd: true,
        allowDelete: true,
        minRows: 1,
        uniqueBy: ['material_code'],
        fields: [
          {
            code: 'material_code',
            label: '物料编码',
            dataType: 'string',
            length: 64,
            control: 'input',
            required: true,
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
            control: 'decimal',
            required: true,
            slot: 'plan',
          },
          {
            code: 'price',
            label: '单价',
            dataType: 'decimal',
            precision: 12,
            scale: 4,
            control: 'money',
            required: true,
          },
          {
            code: 'amount',
            label: '金额',
            dataType: 'decimal',
            precision: 18,
            scale: 2,
            control: 'money',
          },
        ],
      },
    ],
    actions: [
      {
        code: 'new',
        label: '新增',
        sort: 1,
        scope: 'toolbar',
        handler: 'builtin.new',
        permission: 'create',
        enabled: true,
      },
      {
        code: 'edit',
        label: '编辑',
        sort: 2,
        scope: 'row',
        handler: 'builtin.edit',
        permission: 'update',
        enabled: true,
      },
      {
        code: 'delete',
        label: '删除',
        sort: 3,
        scope: 'batch',
        handler: 'builtin.delete',
        permission: 'delete',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'confirm',
        label: '确认',
        sort: 4,
        scope: 'batch',
        handler: 'builtin.flow.confirm',
        permission: 'audit',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'audit',
        label: '审核',
        sort: 5,
        scope: 'batch',
        handler: 'builtin.flow.audit',
        permission: 'audit',
        enabled: true,
        blockedWhenHeld: true,
      },
      {
        code: 'close_order',
        label: '结案',
        sort: 6,
        scope: 'detailToolbar',
        handler: 'plugin.close',
        permission: 'other',
        confirmText: '确认结案所选采购订单？',
        visibleWhen: { '==': [{ var: 'doc_status' }, DocStatus.Audited] },
        enabled: true,
      },
    ],
    prints: [{ templateCode: 'po_default', isDefault: true }],
    rules: [
      {
        id: 'r1',
        type: 'compute',
        scope: { detail: 'items' },
        target: 'amount',
        logic: { '*': [{ var: 'qty' }, { var: 'price' }] },
        trigger: 'change',
      },
      {
        id: 'r2',
        type: 'compute',
        scope: 'header',
        target: 'total_amount',
        logic: { sum: [{ var: 'details.items.amount' }] },
        trigger: 'change',
      },
      {
        id: 'r3',
        type: 'validate',
        scope: 'header',
        logic: { '>=': [{ var: 'header.delivery_date' }, { var: 'order_date' }] },
        message: '交货日期不能早于单据日期',
        trigger: 'save',
      },
    ],
    menu: {
      parentId: '100000000000000001',
      icon: 'ShoppingCart',
      sort: 10,
      client: 'Web',
    },
  };
}

function makeDemoSystemSource(): SystemPageSourceDescriptor {
  return {
    code: 'demo_order',
    name: '示例业务订单',
    category: 'business',
    auditMode: 'confirmAudit',
    headerTable: 'sys_demo_order',
    detailTables: [
      {
        code: 'lines',
        title: '订单明细',
        physicalTable: 'sys_demo_order_line',
        fields: [
          {
            code: 'item_name',
            label: '品名',
            dataType: 'string',
            length: 120,
            control: 'input',
            editable: true,
            required: true,
            unique: false,
            filterable: true,
            sortable: false,
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'decimal',
            precision: 18,
            scale: 4,
            control: 'decimal',
            editable: true,
            required: true,
            unique: false,
            filterable: false,
            sortable: true,
          },
        ],
      },
    ],
    headerFields: [
      {
        code: 'order_no',
        label: '订单号',
        dataType: 'string',
        length: 64,
        control: 'serial',
        editable: false,
        required: true,
        unique: true,
        filterable: true,
        sortable: true,
      },
      {
        code: 'customer_name',
        label: '客户名称',
        dataType: 'string',
        length: 120,
        control: 'input',
        editable: true,
        required: true,
        unique: false,
        filterable: true,
        sortable: false,
      },
    ],
    detailFieldsByTable: {
      lines: [
        {
          code: 'item_name',
          label: '品名',
          dataType: 'string',
          length: 120,
          control: 'input',
          editable: true,
          required: true,
          unique: false,
          filterable: true,
          sortable: false,
        },
        {
          code: 'qty',
          label: '数量',
          dataType: 'decimal',
          precision: 18,
          scale: 4,
          control: 'decimal',
          editable: true,
          required: true,
          unique: false,
          filterable: false,
          sortable: true,
        },
      ],
    },
    allowedActions: ['builtin.new', 'builtin.edit', 'builtin.delete', 'builtin.flow.confirm'],
    statusFields: ['prod_status'],
    filterableFields: ['order_no', 'customer_name'],
    sortableFields: ['order_no'],
  };
}

describe('validateConfig', () => {
  it('accepts a complete valid masterDetail config', () => {
    expect(validateConfig(makeValidConfig())).toEqual([]);
  });

  it('accepts a valid single-layout config with no detail tables', () => {
    const config = makeValidConfig();
    config.basic.layout = 'single';
    config.basic.openMode = 'tab';
    delete config.basic.drawer;
    config.details = [];
    config.rules = [];
    expect(validateConfig(config)).toEqual([]);
  });

  it('validates code regex on page, detail, field, group, and action codes', () => {
    const config = makeValidConfig();
    config.basic.code = '1Invalid';
    config.header.groups![0].code = 'BadGroup';
    config.header.fields[0].code = 'order-no';
    config.details[0].code = 'Items';
    config.details[0].fields[0].code = 'a'.repeat(31);
    config.actions[5].code = '_leading_underscore';

    const errors = validateConfig(config);
    expect(errors).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ code: 'INVALID_CODE', path: 'basic.code' }),
        expect.objectContaining({ code: 'INVALID_CODE', path: 'header.groups[0].code' }),
        expect.objectContaining({ code: 'INVALID_CODE', path: 'header.fields[0].code' }),
        expect.objectContaining({ code: 'INVALID_CODE', path: 'details[0].code' }),
        expect.objectContaining({ code: 'INVALID_CODE', path: 'details[0].fields[0].code' }),
        expect.objectContaining({ code: 'INVALID_CODE', path: 'actions[5].code' }),
      ]),
    );
  });

  it('enforces uniqueness per table for fields, and globally for detail tables, groups, and actions', () => {
    const config = makeValidConfig();
    // Same field code in header and detail IS allowed
    config.details[0].fields.push({
      code: 'order_no',
      label: '单据号副本',
      dataType: 'string',
      control: 'input',
    });
    // Duplicate in header
    config.header.fields.push({
      code: 'order_no',
      label: '重复单号',
      dataType: 'string',
      control: 'input',
    });
    // Duplicate in detail
    config.details[0].fields.push({
      code: 'qty',
      label: '重复数量',
      dataType: 'int',
      control: 'int',
    });
    // Duplicate group
    config.header.groups!.push({ code: 'base_info', title: '重复分组' });
    // Duplicate action
    config.actions.push({
      code: 'close_order',
      label: '重复操作',
      sort: 7,
      scope: 'row',
      handler: 'plugin.close',
    });
    // Duplicate detail table
    config.details.push({
      code: 'items',
      title: '重复明细',
      allowAdd: true,
      allowDelete: true,
      fields: [],
    });

    const errors = validateConfig(config);
    expect(
      errors.some((e) => e.code === 'DUPLICATE_CODE' && e.path === 'header.fields[8].code'),
    ).toBe(true);
    expect(
      errors.some((e) => e.code === 'DUPLICATE_CODE' && e.path === 'details[0].fields[5].code'),
    ).toBe(true);
    expect(
      errors.some((e) => e.code === 'DUPLICATE_CODE' && e.path === 'header.groups[2].code'),
    ).toBe(true);
    expect(
      errors.some((e) => e.code === 'DUPLICATE_CODE' && e.path === 'actions[6].code'),
    ).toBe(true);
    expect(
      errors.some((e) => e.code === 'DUPLICATE_CODE' && e.path === 'details[1].code'),
    ).toBe(true);
    // Cross-table reuse of order_no is valid
    expect(errors.some((e) => e.path === 'details[0].fields[4].code')).toBe(false);
  });

  it('rejects all 21 reserved column names (including WP3 system columns) on header and detail fields', () => {
    const reservedList = Array.from(RESERVED_PAGE_COLUMN_NAMES);
    expect(reservedList).toHaveLength(21);
    expect(reservedList).toEqual(
      expect.arrayContaining([
        'version',
        'row_version',
        'closed_by',
        'closed_at',
        'progress',
        'no_source',
      ]),
    );

    const config = makeValidConfig();
    config.header.fields = reservedList.map((col) => ({
      code: col,
      label: col,
      dataType: 'string',
      control: 'input',
    }));
    config.details[0].fields = [
      { code: 'header_id', label: '头ID', dataType: 'int', control: 'int' },
      { code: 'sort', label: '排序', dataType: 'int', control: 'int' },
    ];
    config.details[0].uniqueBy = undefined;
    config.rules = [];

    const errors = validateConfig(config);
    const headerReserved = errors.filter(
      (e) => e.code === 'RESERVED_COLUMN' && e.path.startsWith('header.fields'),
    );
    const detailReserved = errors.filter(
      (e) => e.code === 'RESERVED_COLUMN' && e.path.startsWith('details[0].fields'),
    );
    expect(headerReserved).toHaveLength(21);
    expect(detailReserved).toHaveLength(2);
  });

  it('checks dataType and control compatibility across all types', () => {
    const allControls: FieldControlType[] = [
      'input',
      'textarea',
      'int',
      'decimal',
      'money',
      'date',
      'datetime',
      'switch',
      'select',
      'multiSelect',
      'radio',
      'lookup',
      'serial',
      'currentUser',
      'currentOrg',
      'attachment',
    ];
    const dataTypes: FieldDataType[] = [
      'string',
      'text',
      'int',
      'decimal',
      'date',
      'datetime',
      'bool',
    ];

    for (const dataType of dataTypes) {
      for (const control of allControls) {
        const config = makeValidConfig();
        config.basic.layout = 'single';
        config.details = [];
        config.rules = [];
        config.header.fields = [
          {
            code: 'test_field',
            label: '测试字段',
            dataType,
            control,
            source: { type: 'dict', dictCode: 'd1' },
          },
        ];

        const errors = validateConfig(config);
        const hasMismatch = errors.some((e) => e.code === 'CONTROL_DATATYPE_MISMATCH');
        const expectedCompatible = CONTROL_DATATYPE_COMPATIBILITY[dataType].has(control);
        expect(hasMismatch).toBe(!expectedCompatible);
      }
    }
  });

  it('requires valid source for selection controls (select, multiSelect, radio, lookup)', () => {
    const selectionControls: FieldControlType[] = ['select', 'multiSelect', 'radio', 'lookup'];
    for (const control of selectionControls) {
      const config = makeValidConfig();
      config.basic.layout = 'single';
      config.details = [];
      config.rules = [];
      config.header.fields = [
        {
          code: 'sel_field',
          label: '选择字段',
          dataType: 'string',
          control,
        },
      ];
      const missingErrors = validateConfig(config);
      expect(missingErrors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'MISSING_SOURCE', path: 'header.fields[0].source' }),
        ]),
      );

      config.header.fields[0].source = { type: 'dict', dictCode: '  ' };
      expect(validateConfig(config).some((e) => e.code === 'MISSING_SOURCE')).toBe(true);

      config.header.fields[0].source = {
        type: 'options',
        options: [{ value: 'a', label: 'A' }],
      };
      expect(validateConfig(config)).toEqual([]);
    }
  });

  it('validates decimal precision (1..38) and scale (0..precision), and string length (1..4000)', () => {
    const config = makeValidConfig();
    config.rules = [];
    config.header.fields = [
      { code: 's_zero', label: 's0', dataType: 'string', length: 0, control: 'input' },
      { code: 's_over', label: 's4001', dataType: 'string', length: 4001, control: 'input' },
      { code: 's_float', label: 'sf', dataType: 'string', length: 10.5, control: 'input' },
      {
        code: 'd_prec_low',
        label: 'dp0',
        dataType: 'decimal',
        precision: 0,
        scale: 0,
        control: 'decimal',
      },
      {
        code: 'd_prec_high',
        label: 'dp39',
        dataType: 'decimal',
        precision: 39,
        scale: 2,
        control: 'decimal',
      },
      {
        code: 'd_scale_neg',
        label: 'dsn',
        dataType: 'decimal',
        precision: 10,
        scale: -1,
        control: 'money',
      },
      {
        code: 'd_scale_gt',
        label: 'dsg',
        dataType: 'decimal',
        precision: 5,
        scale: 6,
        control: 'money',
      },
    ];

    const errors = validateConfig(config);
    expect(errors).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ code: 'INVALID_LENGTH', path: 'header.fields[0].length' }),
        expect.objectContaining({ code: 'INVALID_LENGTH', path: 'header.fields[1].length' }),
        expect.objectContaining({ code: 'INVALID_LENGTH', path: 'header.fields[2].length' }),
        expect.objectContaining({ code: 'INVALID_DECIMAL', path: 'header.fields[3].precision' }),
        expect.objectContaining({ code: 'INVALID_DECIMAL', path: 'header.fields[4].precision' }),
        expect.objectContaining({ code: 'INVALID_DECIMAL', path: 'header.fields[5].scale' }),
        expect.objectContaining({ code: 'INVALID_DECIMAL', path: 'header.fields[6].scale' }),
      ]),
    );
  });

  it('requires at least one detail table for masterDetail layout and drawer.size in 10..100', () => {
    const config = makeValidConfig();
    config.details = [];
    config.rules = [];
    config.basic.drawer = { placement: 'right', size: 5 };

    let errors = validateConfig(config);
    expect(errors).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ code: 'MISSING_DETAIL_TABLE', path: 'details' }),
        expect.objectContaining({ code: 'INVALID_DRAWER_SIZE', path: 'basic.drawer.size' }),
      ]),
    );

    config.basic.drawer = { placement: 'left', size: 101 };
    errors = validateConfig(config);
    expect(errors.some((e) => e.code === 'INVALID_DRAWER_SIZE')).toBe(true);

    config.basic.layout = 'single';
    config.basic.drawer = { placement: 'right', size: 10 };
    expect(validateConfig(config)).toEqual([]);

    config.basic.drawer = { placement: 'bottom', size: 100 };
    expect(validateConfig(config)).toEqual([]);
  });

  it('validates compute rule target, var field references, and detail uniqueBy columns', () => {
    const config = makeValidConfig();
    config.details[0].uniqueBy = ['material_code', 'missing_col'];
    config.rules = [
      {
        id: 'bad_target_missing',
        type: 'compute',
        scope: 'header',
        logic: 100,
      },
      {
        id: 'bad_target_unknown',
        type: 'compute',
        scope: { detail: 'items' },
        target: 'non_existent',
        logic: { '+': [1, 2] },
      },
      {
        id: 'bad_var_header',
        type: 'validate',
        scope: 'header',
        logic: { '>': [{ var: 'unknown_header_field' }, 0] },
      },
      {
        id: 'bad_var_detail_path',
        type: 'compute',
        scope: 'header',
        target: 'total_amount',
        logic: { sum: [{ var: 'details.items.missing_field' }] },
      },
      {
        id: 'bad_var_detail_row',
        type: 'validate',
        scope: { detail: 'items' },
        logic: { '>': [{ var: ['missing_row_field', 0] }, 0] },
      },
      {
        id: 'bad_scope_detail',
        type: 'validate',
        scope: { detail: 'unknown_table' },
        logic: { '==': [{ var: 'qty' }, 1] },
      },
      {
        id: 'valid_detail_cross_ref',
        type: 'validate',
        scope: { detail: 'items' },
        logic: {
          and: [
            { '>': [{ var: 'qty' }, 0] },
            { '!=': [{ var: 'header.order_no' }, ''] },
            { '!=': [{ var: '' }, null] },
          ],
        },
      },
    ];

    const errors = validateConfig(config);
    expect(errors).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ code: 'INVALID_UNIQUE_BY', path: 'details[0].uniqueBy[1]' }),
        expect.objectContaining({ code: 'INVALID_RULE_TARGET', path: 'rules[0].target' }),
        expect.objectContaining({ code: 'INVALID_RULE_TARGET', path: 'rules[1].target' }),
        expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[2].logic' }),
        expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[3].logic' }),
        expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[4].logic' }),
        expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[5].scope' }),
      ]),
    );
    expect(errors.some((e) => e.path.startsWith('rules[6]'))).toBe(false);
  });

  describe('WP3 扩展契约与校验对齐', () => {
    it('校验 category、storage/systemSource、details[].kind、field.slot 与 statusFields', () => {
      const config = makeValidConfig();
      config.basic.category = 'unknown' as never;
      config.basic.storage = 'bad_storage' as never;
      config.details[0].kind = 'invalid_kind' as never;
      config.details[0].fields[1].slot = 'bad-slot!';
      config.statusFields = [
        {
          code: 'order_no',
          label: '',
          initial: 'missing_init',
          values: [
            { code: 'draft', label: '草稿' },
            { code: 'draft', label: '重复' },
          ],
          transitions: [{ from: ['unknown'], to: 'bad_to', by: {} }],
        },
      ];

      const errors = validateConfig(config);
      expect(errors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'basic.category' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'basic.storage' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'details[0].kind' }),
          expect.objectContaining({ code: 'INVALID_SLOT', path: 'details[0].fields[1].slot' }),
          expect.objectContaining({ code: 'DUPLICATE_CODE', path: 'statusFields[0].code' }),
          expect.objectContaining({ code: 'REQUIRED_VALUE', path: 'statusFields[0].label' }),
          expect.objectContaining({
            code: 'DUPLICATE_CODE',
            path: 'statusFields[0].values[1].code',
          }),
          expect.objectContaining({
            code: 'INVALID_STATUS_INITIAL',
            path: 'statusFields[0].initial',
          }),
          expect.objectContaining({
            code: 'INVALID_STATUS_TRANSITION',
            path: 'statusFields[0].transitions[0].from',
          }),
          expect.objectContaining({
            code: 'INVALID_STATUS_TRANSITION',
            path: 'statusFields[0].transitions[0].to',
          }),
          expect.objectContaining({
            code: 'INVALID_STATUS_TRANSITION',
            path: 'statusFields[0].transitions[0].by',
          }),
        ]),
      );
    });

    it('校验 PageAction scope、permission、handler 及 rules level/stages/requireLinked/ref', () => {
      const config = makeValidConfig();
      config.actions.push({
        code: 'bad_act',
        label: '异常动作',
        sort: 99,
        scope: 'unknown_scope' as never,
        handler: 'builtin.unknown',
        permission: 'invalid_perm' as never,
      });
      config.rules = [
        {
          id: 'bad_rule_enums',
          type: 'validate',
          scope: 'header',
          field: 'missing_field',
          level: 'fatal' as never,
          stages: ['unknown_stage' as never],
          logic: { '==': [{ var: 'ref.order_no.name' }, 'x'] },
        },
        {
          id: 'bad_linked',
          type: 'requireLinked',
          scope: 'header',
          linked: {
            page: 'Bad-Page',
            status: 'pending' as never,
            direction: 'sideways' as never,
          },
        },
      ];

      const errors = validateConfig(config);
      expect(errors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'actions[6].scope' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'actions[6].permission' }),
          expect.objectContaining({
            code: 'INVALID_ACTION_HANDLER',
            path: 'actions[6].handler',
          }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'rules[0].level' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'rules[0].stages[0]' }),
          expect.objectContaining({ code: 'INVALID_RULE_TARGET', path: 'rules[0].field' }),
          expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[0].logic' }),
          expect.objectContaining({ code: 'INVALID_CODE', path: 'rules[1].linked.page' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'rules[1].linked.status' }),
          expect.objectContaining({ code: 'INVALID_ENUM', path: 'rules[1].linked.direction' }),
        ]),
      );
    });

    it('convertLegacyActionsToPageActions 与 normalizePageConfig 幂等迁移旧配置', () => {
      const canonical = convertLegacyActionsToPageActions(
        {
          builtin: {
            add: true,
            edit: false,
            delete: true,
            import: true,
            export: true,
            print: false,
            confirm: true,
            audit: false,
          },
          custom: [
            {
              code: 'sync_erp',
              label: '同步ERP',
              handler: 'SyncErp',
              multiple: true,
              standalone: true,
            },
          ],
        },
        'confirmAudit',
      );

      expect(canonical.map((a) => a.code)).toEqual([
        'new',
        'edit',
        'view',
        'delete',
        'import',
        'export',
        'print',
        'confirm',
        'unconfirm',
        'audit',
        'unaudit',
        'reject',
        'close',
        'reopen',
        'hold',
        'release',
        'sync_erp',
      ]);
      expect(canonical.find((a) => a.code === 'edit')?.enabled).toBe(false);
      expect(canonical.find((a) => a.code === 'confirm')?.enabled).toBe(true);
      expect(canonical.find((a) => a.code === 'audit')?.enabled).toBe(false);
      expect(canonical.find((a) => a.code === 'close')?.handler).toBe('builtin.flow.close');
      expect(canonical.find((a) => a.code === 'sync_erp')).toMatchObject({
        scope: 'batch',
        handler: 'plugin.SyncErp',
        standalone: true,
        sort: 17,
      });

      const legacyRaw = {
        basic: {
          code: 'legacy_po',
          name: '旧版采购单',
          layout: 'masterDetail',
          audit: 'confirmAudit',
          openMode: 'tab',
        },
        header: {
          columns: 2,
          fields: [{ code: 'title', label: '标题', dataType: 'string', control: 'input' }],
        },
        details: [
          {
            code: 'items',
            title: '明细',
            allowAdd: true,
            allowDelete: true,
            fields: [{ code: 'qty', label: '数量', dataType: 'int', control: 'int' }],
          },
        ],
        actions: {
          builtin: { add: true, edit: true, delete: true, export: false, print: false, confirm: true, audit: true },
          custom: [],
        },
        prints: [],
        rules: [],
        menu: { parentId: 0, sort: 1, client: 'Web' },
      };

      const normalizedOnce = normalizePageConfig(legacyRaw);
      const normalizedTwice = normalizePageConfig(normalizedOnce);
      expect(normalizedOnce.basic.category).toBe('business');
      expect(normalizedOnce.basic.storage).toBe('auto');
      expect(normalizedOnce.details[0].kind).toBe('edit');
      expect(normalizedOnce.details[0].blankRow).toBe(true);
      expect(Array.isArray(normalizedOnce.actions)).toBe(true);
      expect(normalizedOnce.menu.parentId).toBe('0');
      expect(normalizedTwice).toEqual(normalizedOnce);
      expect(validateConfig(normalizedOnce)).toEqual([]);
      expect(DocStatus.Closed).toBe(3);
    });

    it('validateConfigAgainstSystemSource 拦截系统字段篡改、计算目标、非法动作与未声明状态', () => {
      const source = makeDemoSystemSource();
      expect(toPhysicalColumnName('remark_ext', true)).toBe('ext_remark_ext');
      expect(toPhysicalColumnName('ext_remark_ext', true)).toBe('ext_remark_ext');

      const validSysConfig: PageConfig = {
        basic: {
          code: 'demo_order_view',
          name: '示例订单绑定页',
          category: 'business',
          storage: 'system',
          systemSource: 'demo_order',
          layout: 'masterDetail',
          audit: 'confirmAudit',
          openMode: 'tab',
        },
        header: {
          columns: 2,
          fields: [
            {
              code: 'order_no',
              label: '订单号',
              dataType: 'string',
              length: 64,
              control: 'serial',
              required: true,
            },
            {
              code: 'customer_name',
              label: '客户名称',
              dataType: 'string',
              length: 120,
              control: 'input',
              required: true,
            },
            {
              code: 'ext_note',
              label: '扩展备注',
              dataType: 'string',
              length: 200,
              control: 'input',
            },
          ],
        },
        details: [
          {
            code: 'lines',
            title: '订单明细',
            kind: 'edit',
            allowAdd: true,
            allowDelete: true,
            fields: [
              {
                code: 'item_name',
                label: '品名',
                dataType: 'string',
                length: 120,
                control: 'input',
                required: true,
              },
              {
                code: 'qty',
                label: '数量',
                dataType: 'decimal',
                precision: 18,
                scale: 4,
                control: 'decimal',
                required: true,
              },
              {
                code: 'ext_tag',
                label: '扩展标签',
                dataType: 'string',
                length: 64,
                control: 'input',
              },
            ],
          },
        ],
        statusFields: [
          {
            code: 'prod_status',
            label: '生产状态',
            initial: 'pending',
            values: [{ code: 'pending', label: '待处理' }],
            transitions: [],
          },
        ],
        actions: [
          {
            code: 'view',
            label: '查看',
            sort: 1,
            scope: 'row',
            handler: 'builtin.view',
            permission: 'select',
            enabled: true,
          },
          {
            code: 'confirm',
            label: '确认',
            sort: 2,
            scope: 'batch',
            handler: 'builtin.flow.confirm',
            permission: 'audit',
            enabled: true,
          },
        ],
        prints: [],
        rules: [
          {
            id: 'r_ext_compute',
            type: 'compute',
            scope: 'header',
            target: 'ext_note',
            logic: { var: 'customer_name' },
          },
        ],
        menu: { parentId: '0', sort: 1, client: 'Web' },
      };

      expect(validateConfig(validSysConfig)).toEqual([]);
      expect(validateConfigAgainstSystemSource(validSysConfig, source)).toEqual([]);

      const badSysConfig = structuredClone(validSysConfig);
      // 篡改系统字段长度、必填、精度
      badSysConfig.header.fields[0].length = 32;
      badSysConfig.header.fields[1].required = false;
      badSysConfig.details[0].fields[1].scale = 2;
      // 计算规则指向系统字段
      badSysConfig.rules.push({
        id: 'r_bad_compute',
        type: 'compute',
        scope: 'header',
        target: 'customer_name',
        logic: 'x',
      });
      // 不在 AllowedActions 内的启用操作
      badSysConfig.actions.push({
        code: 'audit',
        label: '审核',
        sort: 3,
        scope: 'batch',
        handler: 'builtin.flow.audit',
        enabled: true,
      });
      // 未声明的状态字段 & 不存在的明细表
      badSysConfig.statusFields!.push({
        code: 'unknown_status',
        label: '未知状态',
        initial: 'a',
        values: [{ code: 'a', label: 'A' }],
        transitions: [],
      });
      badSysConfig.details.push({
        code: 'ghost_detail',
        title: '不存在的明细',
        allowAdd: true,
        allowDelete: true,
        fields: [],
      });

      const sysErrors = validateConfigAgainstSystemSource(badSysConfig, source);
      expect(sysErrors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({
            code: 'SYSTEM_FIELD_IMMUTABLE',
            path: 'header.fields[0].length',
          }),
          expect.objectContaining({
            code: 'SYSTEM_FIELD_IMMUTABLE',
            path: 'header.fields[1].required',
          }),
          expect.objectContaining({
            code: 'SYSTEM_FIELD_IMMUTABLE',
            path: 'details[0].fields[1].scale',
          }),
          expect.objectContaining({
            code: 'SYSTEM_FIELD_COMPUTE_FORBIDDEN',
            path: 'rules[1].target',
          }),
          expect.objectContaining({
            code: 'SYSTEM_ACTION_NOT_ALLOWED',
            path: 'actions[2].handler',
          }),
          expect.objectContaining({
            code: 'SYSTEM_STATUS_FIELD_NOT_ALLOWED',
            path: 'statusFields[1].code',
          }),
          expect.objectContaining({
            code: 'SYSTEM_DETAIL_NOT_FOUND',
            path: 'details[1].code',
          }),
        ]),
      );

      // 缺少必填单头字段 / 必填明细字段 / 系统明细表时也应被拦截
      const missingSysConfig = structuredClone(validSysConfig);
      missingSysConfig.header.fields = missingSysConfig.header.fields.filter(
        (f) => f.code !== 'order_no',
      );
      missingSysConfig.details[0].fields = missingSysConfig.details[0].fields.filter(
        (f) => f.code !== 'qty',
      );
      const missingFieldErrors = validateConfigAgainstSystemSource(missingSysConfig, source);
      expect(missingFieldErrors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({
            code: 'SYSTEM_REQUIRED_FIELD_MISSING',
            path: 'header.fields',
          }),
          expect.objectContaining({
            code: 'SYSTEM_REQUIRED_FIELD_MISSING',
            path: 'details[0].fields',
          }),
        ]),
      );

      const missingDetailConfig = structuredClone(validSysConfig);
      missingDetailConfig.details = [];
      expect(validateConfigAgainstSystemSource(missingDetailConfig, source)).toEqual(
        expect.arrayContaining([
          expect.objectContaining({
            code: 'SYSTEM_DETAIL_MISSING',
            path: 'details',
          }),
        ]),
      );
    });
  });

  describe('attachment control validation', () => {
    it('allows attachment on string and text in header and detail tables without requiring source', () => {
      const config = makeValidConfig();
      config.header.fields.push(
        {
          code: 'contract_file',
          label: '合同附件',
          dataType: 'string',
          length: 200,
          control: 'attachment',
        },
        {
          code: 'extra_files',
          label: '补充附件',
          dataType: 'text',
          control: 'attachment',
        },
      );
      config.details[0].fields.push({
        code: 'line_files',
        label: '行附件',
        dataType: 'text',
        control: 'attachment',
      });

      expect(validateConfig(config)).toEqual([]);
    });

    it('rejects attachment on int, decimal, date, datetime, and bool', () => {
      const incompatibleTypes: FieldDataType[] = ['int', 'decimal', 'date', 'datetime', 'bool'];
      for (const dataType of incompatibleTypes) {
        const config = makeValidConfig();
        config.basic.layout = 'single';
        config.details = [];
        config.rules = [];
        config.header.fields = [
          {
            code: 'bad_attach',
            label: '非法附件',
            dataType,
            control: 'attachment',
          },
        ];

        const errors = validateConfig(config);
        expect(errors).toEqual(
          expect.arrayContaining([
            expect.objectContaining({
              code: 'CONTROL_DATATYPE_MISMATCH',
              path: 'header.fields[0].control',
            }),
          ]),
        );
      }
    });
  });

  describe('docs/test-fixtures/lowcode-validate-cases.json 对齐校验', () => {
    it.each(validateCasesFixture.cases)(
      'fixture case: $name',
      ({ config, expectedValid, expectedErrorCodes }) => {
        const errors = validateConfig(config as unknown as PageConfig);
        if (expectedValid) {
          expect(errors).toEqual([]);
        } else {
          expect(errors.length).toBeGreaterThan(0);
          const actualCodes = new Set(errors.map((e) => e.code));
          for (const expectedCode of expectedErrorCodes) {
            expect(actualCodes.has(expectedCode as never)).toBe(true);
          }
        }
      },
    );
  });
});
