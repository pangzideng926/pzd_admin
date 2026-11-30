import { describe, expect, it } from 'vitest';
import { getChineseInitial, suggestFieldCode } from './pinyin';

const CODE_REGEX = /^[a-z][a-z0-9_]{0,29}$/;

describe('pinyin & suggestFieldCode', () => {
  it('converts common Chinese phrases to pinyin initials', () => {
    expect(suggestFieldCode('采购单号')).toBe('cgdh');
    expect(suggestFieldCode('供应商')).toBe('gys');
    expect(suggestFieldCode('单据编号')).toBe('djbh');
    expect(suggestFieldCode('总金额')).toBe('zje');
    expect(suggestFieldCode('物料编码')).toBe('wlbm');
    expect(suggestFieldCode('付款计划')).toBe('fkjh');
  });

  it('converts English labels and camelCase to snake_case', () => {
    expect(suggestFieldCode('Order No 1')).toBe('order_no_1');
    expect(suggestFieldCode('orderNo')).toBe('order_no');
    expect(suggestFieldCode('purchaseOrderId')).toBe('purchase_order_id');
    expect(suggestFieldCode('HTTPStatus')).toBe('http_status');
  });

  it('handles mixed Chinese, English, digits, and punctuation', () => {
    expect(suggestFieldCode('采购Order金额')).toBe('cg_order_je');
    expect(suggestFieldCode('物料ID')).toBe('wl_id');
    expect(suggestFieldCode('单价（元）')).toBe('dj_y');
    expect(suggestFieldCode('  采购单号  ')).toBe('cgdh');
  });

  it('prefixes digit-leading codes and falls back to "field" on empty or non-alphanumeric labels', () => {
    expect(suggestFieldCode('123')).toBe('f_123');
    expect(suggestFieldCode('1号仓库')).toBe('f_1_hck');
    expect(suggestFieldCode('')).toBe('field');
    expect(suggestFieldCode('   ')).toBe('field');
    expect(suggestFieldCode('!@#$%^&*()')).toBe('field');
    expect(suggestFieldCode('（）【】')).toBe('field');
  });

  it('truncates long labels to at most 30 characters without trailing underscores', () => {
    const longResult = suggestFieldCode('very_long_english_field_name_exceeding_thirty_characters');
    expect(longResult.length).toBeLessThanOrEqual(30);
    expect(CODE_REGEX.test(longResult)).toBe(true);

    const boundaryUnderscore = suggestFieldCode('aaaaaaaaaaaaaaaaaaaaaaaaaaaaa_bbb');
    expect(boundaryUnderscore.length).toBe(29);
    expect(boundaryUnderscore.endsWith('_')).toBe(false);
    expect(CODE_REGEX.test(boundaryUnderscore)).toBe(true);
  });

  it('always produces a code matching ^[a-z][a-z0-9_]{0,29}$', () => {
    const samples = [
      '采购单号',
      'Order No 1',
      '123',
      '___test___',
      'a',
      '鑫淼森焱',
      'Ｏｒｄｅｒ１',
      '😀测试字段',
      '',
    ];
    for (const sample of samples) {
      const code = suggestFieldCode(sample);
      expect(CODE_REGEX.test(code)).toBe(true);
    }
  });

  it('exposes getChineseInitial for single character lookup', () => {
    expect(getChineseInitial('采')).toBe('c');
    expect(getChineseInitial('购')).toBe('g');
    expect(getChineseInitial('鑫')).toBe('x');
    expect(getChineseInitial('A')).toBeUndefined();
  });
});
