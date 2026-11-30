import { afterEach, describe, expect, it } from 'vitest';
import jsonLogicCasesFixture from '../../../../docs/test-fixtures/lowcode-jsonlogic-cases.json';
import type { JsonLogic, PageConfig, Rule } from './pageConfigTypes';
import {
  applyComputeRules,
  buildEvalData,
  detectRuleCycles,
  evaluateCondition,
  evaluateJsonLogic,
  evaluateValidateRules,
  extractVarRefsFromLogic,
  setTodayProvider,
} from './rules';
import { validateConfig } from './validateConfig';

function makeBasePageConfig(): PageConfig {
  return {
    basic: {
      code: 'purchase_order',
      name: '采购订单',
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
          control: 'input',
        },
        {
          code: 'order_date',
          label: '订单日期',
          dataType: 'date',
          control: 'date',
        },
        {
          code: 'delivery_date',
          label: '交货日期',
          dataType: 'date',
          control: 'date',
        },
        {
          code: 'discount_rate',
          label: '折扣率',
          dataType: 'decimal',
          precision: 6,
          scale: 4,
          control: 'decimal',
        },
        {
          code: 'total_amount',
          label: '订单总额',
          dataType: 'decimal',
          precision: 18,
          scale: 2,
          control: 'money',
        },
        {
          code: 'net_amount',
          label: '折后总额',
          dataType: 'decimal',
          precision: 18,
          control: 'money',
        },
        {
          code: 'total_qty',
          label: '总数量',
          dataType: 'int',
          control: 'int',
        },
        {
          code: 'line_count',
          label: '明细行数',
          dataType: 'int',
          control: 'int',
        },
        {
          code: 'remark',
          label: '备注',
          dataType: 'string',
          length: 200,
          control: 'input',
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '采购明细',
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'qty',
            label: '数量',
            dataType: 'decimal',
            precision: 12,
            scale: 2,
            control: 'decimal',
          },
          {
            code: 'price',
            label: '单价',
            dataType: 'decimal',
            precision: 12,
            scale: 4,
            control: 'money',
          },
          {
            code: 'amount',
            label: '金额',
            dataType: 'decimal',
            precision: 18,
            scale: 2,
            control: 'money',
          },
          {
            code: 'tax_amount',
            label: '含税金额',
            dataType: 'decimal',
            precision: 18,
            scale: 2,
            control: 'money',
          },
          {
            code: 'remark',
            label: '行备注',
            dataType: 'string',
            length: 100,
            control: 'input',
          },
        ],
      },
    ],
    actions: {
      builtin: {
        add: true,
        edit: true,
        delete: true,
        export: true,
        print: true,
        confirm: true,
        audit: true,
      },
      custom: [],
    },
    prints: [],
    rules: [],
    menu: {
      parentId: '0',
      sort: 1,
      client: 'Web',
    },
  };
}

describe('JSON Logic 规则引擎 (rules)', () => {
  afterEach(() => {
    setTodayProvider(null);
  });

  describe('自定义运算符 round', () => {
    it('按远离零的半值舍入规则对齐 .NET MidpointRounding.AwayFromZero', () => {
      expect(evaluateJsonLogic({ round: [1.005, 2] }, {})).toBe(1.01);
      expect(evaluateJsonLogic({ round: [-2.345, 2] }, {})).toBe(-2.35);
      expect(evaluateJsonLogic({ round: [2.5] }, {})).toBe(3);
      expect(evaluateJsonLogic({ round: [-2.5] }, {})).toBe(-3);
      expect(evaluateJsonLogic({ round: [1.234, 2] }, {})).toBe(1.23);
      expect(evaluateJsonLogic({ round: [1.999, 2] }, {})).toBe(2);
      expect(evaluateJsonLogic({ round: [9.995, 2] }, {})).toBe(10);
      expect(evaluateJsonLogic({ round: [0.005, 2] }, {})).toBe(0.01);
      expect(evaluateJsonLogic({ round: [-0.004, 2] }, {})).toBe(0);
      expect(Object.is(evaluateJsonLogic({ round: [-0.004, 2] }, {}), -0)).toBe(false);
    });

    it('支持科学计数法、字符串数字与空值/NaN 兜底', () => {
      expect(evaluateJsonLogic({ round: [1e-7, 2] }, {})).toBe(0);
      expect(evaluateJsonLogic({ round: [1.005e-2, 4] }, {})).toBe(0.0101);
      expect(evaluateJsonLogic({ round: ['1.005', 2] }, {})).toBe(1.01);
      expect(evaluateJsonLogic({ round: [null, 2] }, {})).toBe(0);
      expect(evaluateJsonLogic({ round: [undefined, 2] }, {})).toBe(0);
      expect(evaluateJsonLogic({ round: [Number.NaN, 2] }, {})).toBe(0);
      expect(evaluateJsonLogic({ round: ['not-a-number', 2] }, {})).toBe(0);
    });
  });

  describe('自定义运算符 sum 与 count', () => {
    const data = buildEvalData(
      { order_no: 'PO-001' },
      {
        items: [
          { amount: 0.1 },
          { amount: 0.2 },
          { amount: null },
          { amount: undefined },
          { amount: Number.NaN },
          { amount: '0.3' },
        ],
        empty_items: [],
      },
    );

    it('sum 支持 lines.amount 与 details.lines.amount，且消除浮点精度误差', () => {
      expect(evaluateJsonLogic({ sum: 'items.amount' }, data)).toBe(0.6);
      expect(evaluateJsonLogic({ sum: ['items.amount'] }, data)).toBe(0.6);
      expect(evaluateJsonLogic({ sum: 'details.items.amount' }, data)).toBe(0.6);
      expect(evaluateJsonLogic({ sum: [{ var: 'details.items.amount' }] }, data)).toBe(0.6);
      expect(evaluateJsonLogic({ sum: { var: 'items.amount' } }, data)).toBe(0.6);
    });

    it('sum 在扁平数据结构和空/缺失明细时返回正确结果', () => {
      const flatData = { items: [{ amount: 0.1 }, { amount: 0.2 }] };
      expect(evaluateJsonLogic({ sum: 'items.amount' }, flatData)).toBe(0.3);
      expect(evaluateJsonLogic({ sum: 'empty_items.amount' }, data)).toBe(0);
      expect(evaluateJsonLogic({ sum: 'missing_table.amount' }, data)).toBe(0);
    });

    it('count 支持 lines、details.lines 与 var 引用', () => {
      expect(evaluateJsonLogic({ count: 'items' }, data)).toBe(6);
      expect(evaluateJsonLogic({ count: ['details.items'] }, data)).toBe(6);
      expect(evaluateJsonLogic({ count: [{ var: 'details.items' }] }, data)).toBe(6);
      expect(evaluateJsonLogic({ count: 'empty_items' }, data)).toBe(0);
      expect(evaluateJsonLogic({ count: 'missing_table' }, data)).toBe(0);
    });
  });

  describe('自定义运算符 today', () => {
    it('默认返回 YYYY-MM-DD 格式的 UTC 日期字符串并支持注入 provider', () => {
      const defaultVal = evaluateJsonLogic({ today: [] }, {});
      expect(typeof defaultVal).toBe('string');
      expect(defaultVal).toMatch(/^\d{4}-\d{2}-\d{2}$/);

      setTodayProvider(() => '2026-11-30');
      expect(evaluateJsonLogic({ today: [] }, {})).toBe('2026-11-30');
      expect(
        evaluateCondition(
          { '>=': [{ var: 'order_date' }, { today: [] }] },
          { order_date: '2026-12-01' },
        ),
      ).toBe(true);

      setTodayProvider(null);
      expect(evaluateJsonLogic({ today: [] }, {})).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    });
  });

  describe('buildEvalData 与 evaluateCondition', () => {
    it('支持扁平与作用域数据解析，明细行字段优先于主表字段', () => {
      const header = { order_no: 'PO-1', remark: '主表备注' };
      const details = { items: [{ qty: 2, remark: '行备注' }] };

      const headerEval = buildEvalData(header, details);
      expect(evaluateJsonLogic({ var: 'order_no' }, headerEval)).toBe('PO-1');
      expect(evaluateJsonLogic({ var: 'header.order_no' }, headerEval)).toBe('PO-1');
      expect(evaluateJsonLogic({ var: 'details.items' }, headerEval)).toEqual(details.items);

      const rowEval = buildEvalData(header, details, details.items[0]);
      expect(evaluateJsonLogic({ var: 'qty' }, rowEval)).toBe(2);
      expect(evaluateJsonLogic({ var: 'remark' }, rowEval)).toBe('行备注');
      expect(evaluateJsonLogic({ var: 'header.remark' }, rowEval)).toBe('主表备注');
      expect(evaluateJsonLogic({ var: 'header.order_no' }, rowEval)).toBe('PO-1');
    });

    it('evaluateCondition 对空值/空对象返回 false，对逻辑表达式按 JSON Logic 真值求值', () => {
      expect(evaluateCondition(undefined, {})).toBe(false);
      expect(evaluateCondition(null, {})).toBe(false);
      expect(evaluateCondition('', {})).toBe(false);
      expect(evaluateCondition({}, {})).toBe(false);
      expect(evaluateCondition([], {})).toBe(false);
      expect(evaluateCondition({ '>=': [{ var: 'doc_status' }, 1] }, { doc_status: 1 })).toBe(true);
      expect(evaluateCondition({ '>=': [{ var: 'doc_status' }, 1] }, { doc_status: 0 })).toBe(false);
    });
  });

  describe('extractVarRefsFromLogic', () => {
    it('提取 var、sum、count 中的字段引用并去重', () => {
      const logic = {
        '+': [
          { '*': [{ var: 'qty' }, { var: ['price', 0] }] },
          { var: 'header.discount_rate' },
          { sum: 'items.amount' },
          { sum: [{ var: 'details.items.amount' }] },
          { count: 'items' },
          { count: [{ var: 'details.items' }] },
          { var: '' },
        ],
      };
      expect(extractVarRefsFromLogic(logic)).toEqual([
        'qty',
        'price',
        'header.discount_rate',
        'items.amount',
        'details.items.amount',
        'items',
        'details.items',
      ]);
    });
  });

  describe('detectRuleCycles 与拓扑计算 applyComputeRules', () => {
    it('无循环时 detectRuleCycles 返回空数组，存在自环/互环/跨表环时检出循环', () => {
      const acyclic: Rule[] = [
        {
          id: 'r1',
          type: 'compute',
          scope: { detail: 'items' },
          target: 'amount',
          logic: { '*': [{ var: 'qty' }, { var: 'price' }] },
        },
        {
          id: 'r2',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { sum: ['details.items.amount'] },
        },
      ];
      expect(detectRuleCycles(acyclic)).toEqual([]);

      const selfLoop: Rule[] = [
        {
          id: 's1',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { '+': [{ var: 'total_amount' }, 1] },
        },
      ];
      expect(detectRuleCycles(selfLoop).length).toBeGreaterThan(0);

      const mutualCycle: Rule[] = [
        {
          id: 'm1',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { '+': [{ var: 'net_amount' }, 1] },
        },
        {
          id: 'm2',
          type: 'compute',
          scope: 'header',
          target: 'net_amount',
          logic: { '+': [{ var: 'total_amount' }, 1] },
        },
      ];
      expect(detectRuleCycles(mutualCycle).length).toBeGreaterThan(0);

      const crossScopeCycle: Rule[] = [
        {
          id: 'c1',
          type: 'compute',
          scope: { detail: 'items' },
          target: 'amount',
          logic: { '+': [{ var: 'header.total_amount' }, 1] },
        },
        {
          id: 'c2',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { sum: ['items.amount'] },
        },
      ];
      expect(detectRuleCycles(crossScopeCycle).length).toBeGreaterThan(0);
    });

    it('applyComputeRules 按拓扑依赖顺序不可变求值并按目标字段 scale 舍入', () => {
      const config = makeBasePageConfig();
      // 故意倒序排列规则：先主表汇总，再行含税金额，再行金额
      config.rules = [
        {
          id: 'r_header_net',
          type: 'compute',
          scope: 'header',
          target: 'net_amount',
          logic: { '*': [{ var: 'total_amount' }, { var: 'discount_rate' }] },
        },
        {
          id: 'r_header_total',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { sum: [{ var: 'details.items.tax_amount' }] },
        },
        {
          id: 'r_header_qty',
          type: 'compute',
          scope: 'header',
          target: 'total_qty',
          logic: { sum: ['items.qty'] },
        },
        {
          id: 'r_line_count',
          type: 'compute',
          scope: 'header',
          target: 'line_count',
          logic: { count: 'items' },
        },
        {
          id: 'r_line_tax',
          type: 'compute',
          scope: { detail: 'items' },
          target: 'tax_amount',
          logic: { '*': [{ var: 'amount' }, 1.13] },
        },
        {
          id: 'r_line_amount',
          type: 'compute',
          scope: { detail: 'items' },
          target: 'amount',
          logic: { '*': [{ var: 'qty' }, { var: 'price' }] },
        },
      ];

      const origHeader = { discount_rate: 0.9, total_amount: 0 };
      const origDetails = {
        items: [
          { qty: 1.5, price: 10.005 },
          { qty: 2, price: 3.335 },
        ],
      };

      const result = applyComputeRules(config, origHeader, origDetails);

      // 行1: 1.5 * 10.005 = 15.0075 -> scale 2 = 15.01; 15.01 * 1.13 = 16.9613 -> 16.96
      // 行2: 2 * 3.335 = 6.67; 6.67 * 1.13 = 7.5371 -> 7.54
      // total_amount: 16.96 + 7.54 = 24.5
      // net_amount (decimal 无 scale 默认 2): 24.5 * 0.9 = 22.05
      // total_qty (int 默认 scale 0): 1.5 + 2 = 3.5 -> 4
      // line_count: 2
      expect(result.details.items[0].amount).toBe(15.01);
      expect(result.details.items[0].tax_amount).toBe(16.96);
      expect(result.details.items[1].amount).toBe(6.67);
      expect(result.details.items[1].tax_amount).toBe(7.54);
      expect(result.header.total_amount).toBe(24.5);
      expect(result.header.net_amount).toBe(22.05);
      expect(result.header.total_qty).toBe(4);
      expect(result.header.line_count).toBe(2);

      // 确认不可变性：原入参未被修改
      expect(origHeader.total_amount).toBe(0);
      expect(origDetails.items[0]).not.toHaveProperty('amount');
    });

    it('存在循环依赖时 applyComputeRules 抛出错误', () => {
      const config = makeBasePageConfig();
      config.rules = [
        {
          id: 'loop1',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { '+': [{ var: 'total_amount' }, 1] },
        },
      ];
      expect(() => applyComputeRules(config, { total_amount: 1 }, { items: [] })).toThrow();
    });
  });

  describe('evaluateValidateRules', () => {
    it('按真值通过、假值报错语义执行校验，并支持 trigger 过滤与明细行号', () => {
      const config = makeBasePageConfig();
      config.rules = [
        {
          id: 'v_dates',
          type: 'validate',
          scope: 'header',
          logic: { '>=': [{ var: 'delivery_date' }, { var: 'order_date' }] },
          message: '交货日期不能早于订单日期',
          trigger: 'save',
        },
        {
          id: 'v_qty',
          type: 'validate',
          scope: { detail: 'items' },
          logic: { '>': [{ var: 'qty' }, 0] },
          message: '数量必须大于 0',
          trigger: 'change',
        },
        {
          id: 'v_default_msg',
          type: 'validate',
          scope: 'header',
          logic: { '>=': [{ var: 'total_amount' }, 0] },
        },
      ];

      const header = { order_date: '2026-11-30', delivery_date: '2026-11-20', total_amount: -1 };
      const details = { items: [{ qty: 2 }, { qty: 0 }] };

      const allViolations = evaluateValidateRules(config, header, details);
      expect(allViolations).toEqual([
        {
          ruleId: 'v_dates',
          scope: 'header',
          message: '交货日期不能早于订单日期',
          trigger: 'save',
        },
        {
          ruleId: 'v_qty',
          scope: { detail: 'items' },
          rowIndex: 1,
          message: '数量必须大于 0',
          trigger: 'change',
        },
        {
          ruleId: 'v_default_msg',
          scope: 'header',
          message: '规则校验未通过',
          trigger: 'save',
        },
      ]);

      expect(evaluateValidateRules(config, header, details, 'change')).toEqual([
        {
          ruleId: 'v_qty',
          scope: { detail: 'items' },
          rowIndex: 1,
          message: '数量必须大于 0',
          trigger: 'change',
        },
      ]);

      expect(evaluateValidateRules(config, header, details, 'save')).toHaveLength(2);
    });
  });

  describe('validateConfig 集成校验（sum/count 引用与循环依赖）', () => {
    it('校验 sum 与 count 内部的明细表与字段引用', () => {
      const config = makeBasePageConfig();
      config.rules = [
        {
          id: 'ok_sum_short',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { sum: 'items.amount' },
        },
        {
          id: 'ok_count_short',
          type: 'compute',
          scope: 'header',
          target: 'line_count',
          logic: { count: 'items' },
        },
        {
          id: 'bad_sum_field',
          type: 'compute',
          scope: 'header',
          target: 'net_amount',
          logic: { sum: 'items.non_existent' },
        },
        {
          id: 'bad_count_table',
          type: 'validate',
          scope: 'header',
          logic: { '>': [{ count: 'ghost_detail' }, 0] },
        },
      ];

      const errors = validateConfig(config);
      expect(errors).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[2].logic' }),
          expect.objectContaining({ code: 'UNKNOWN_FIELD_REF', path: 'rules[3].logic' }),
        ]),
      );
      expect(errors.some((e) => e.path.startsWith('rules[0]'))).toBe(false);
      expect(errors.some((e) => e.path.startsWith('rules[1]'))).toBe(false);
    });

    it('检测计算规则自环与互环并返回 CIRCULAR_RULE_DEPENDENCY', () => {
      const selfLoopConfig = makeBasePageConfig();
      selfLoopConfig.rules = [
        {
          id: 'self',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { '+': [{ var: 'total_amount' }, 1] },
        },
      ];
      expect(validateConfig(selfLoopConfig)).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'CIRCULAR_RULE_DEPENDENCY' }),
        ]),
      );

      const mutualConfig = makeBasePageConfig();
      mutualConfig.rules = [
        {
          id: 'r1',
          type: 'compute',
          scope: 'header',
          target: 'total_amount',
          logic: { '+': [{ var: 'net_amount' }, 1] },
        },
        {
          id: 'r2',
          type: 'compute',
          scope: 'header',
          target: 'net_amount',
          logic: { '+': [{ var: 'total_amount' }, 1] },
        },
      ];
      expect(validateConfig(mutualConfig)).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ code: 'CIRCULAR_RULE_DEPENDENCY' }),
        ]),
      );
    });
  });

  describe('前后端共享夹具一致性校验 (lowcode-jsonlogic-cases.json)', () => {
    interface JsonLogicFixtureCase {
      name: string;
      logic: JsonLogic;
      data: Record<string, unknown>;
      today?: string;
      expected: unknown;
    }

    const fixture = jsonLogicCasesFixture as {
      todayOverride: string;
      cases: JsonLogicFixtureCase[];
    };

    it('包含不少于 22 条前后端对齐测试夹具', () => {
      expect(fixture.cases.length).toBeGreaterThanOrEqual(22);
    });

    it.each(fixture.cases)(
      '共享夹具用例: $name',
      ({ logic, data, today, expected }) => {
        setTodayProvider(() => today ?? fixture.todayOverride);
        const actual = evaluateJsonLogic(logic, data);
        expect(actual).toEqual(expected);
      },
    );
  });
});
