import type { DataType, FieldNode, FormDesign, SectionNode, SubTableNode, WidgetType } from '@/shared/lowcode';
import { WIDGET_DEFAULT_DATA_TYPE } from '@/shared/lowcode';

export interface PaletteWidgetItem {
  widget: WidgetType;
  label: string;
  defaultDataType: DataType;
  description: string;
}

export const PALETTE_WIDGETS: PaletteWidgetItem[] = [
  { widget: 'input', label: '单行文本', defaultDataType: 'string', description: '短文本输入框' },
  { widget: 'textarea', label: '多行文本', defaultDataType: 'text', description: '长文本域' },
  { widget: 'number', label: '数字', defaultDataType: 'decimal', description: '整数或小数' },
  { widget: 'date', label: '日期', defaultDataType: 'date', description: '年月日选择' },
  { widget: 'datetime', label: '日期时间', defaultDataType: 'datetime', description: '年月日时分秒' },
  { widget: 'select', label: '下拉选择', defaultDataType: 'dict', description: '字典下拉框' },
  { widget: 'radio', label: '单选框', defaultDataType: 'dict', description: '字典单选组' },
  { widget: 'checkbox', label: '多选框', defaultDataType: 'dict', description: '字典多选组' },
  { widget: 'switch', label: '开关', defaultDataType: 'bool', description: '布尔开关' },
];

export const DATA_TYPE_OPTIONS: Array<{ value: DataType; label: string }> = [
  { value: 'string', label: 'string (字符串)' },
  { value: 'text', label: 'text (长文本)' },
  { value: 'int', label: 'int (整数)' },
  { value: 'decimal', label: 'decimal (小数)' },
  { value: 'date', label: 'date (日期)' },
  { value: 'datetime', label: 'datetime (日期时间)' },
  { value: 'bool', label: 'bool (布尔)' },
  { value: 'dict', label: 'dict (数据字典)' },
];

export const WIDGET_LABEL_MAP: Record<WidgetType, string> = Object.fromEntries(
  PALETTE_WIDGETS.map((w) => [w.widget, w.label]),
) as Record<WidgetType, string>;

let idCounter = 1;

export function nextDesignerId(prefix: string): string {
  idCounter += 1;
  return `${prefix}_${Date.now().toString(36)}_${idCounter}`;
}

export function generateUniqueCode(prefix: string, existingCodes: Iterable<string>): string {
  const used = new Set(existingCodes);
  let index = 1;
  while (used.has(`${prefix}_${index}`)) {
    index += 1;
  }
  return `${prefix}_${index}`;
}

export function createFieldNode(
  widget: WidgetType,
  existingCodes: Iterable<string>,
  sectionId?: string,
): FieldNode {
  const dataType = WIDGET_DEFAULT_DATA_TYPE[widget];
  const label = WIDGET_LABEL_MAP[widget] || widget;
  const code = generateUniqueCode(widget === 'textarea' ? 'remark' : widget, existingCodes);

  return {
    id: nextDesignerId('fld'),
    code,
    label,
    widget,
    dataType,
    ...(dataType === 'string' ? { length: 200 } : {}),
    ...(dataType === 'decimal' ? { precision: 18, scale: 2 } : {}),
    ...(dataType === 'dict' ? { dictCode: '' } : {}),
    required: false,
    unique: false,
    span: 1,
    ...(sectionId ? { sectionId } : {}),
    list: {
      show: true,
      search: false,
      sortable: false,
    },
  };
}

export function createSectionNode(existingCount: number): SectionNode {
  return {
    id: nextDesignerId('sec'),
    title: `分组 ${existingCount + 1}`,
  };
}

export function createSubTableNode(existingCodes: Iterable<string>): SubTableNode {
  const code = generateUniqueCode('detail', existingCodes);
  return {
    id: nextDesignerId('sub'),
    code,
    name: '明细表',
    columns: [
      createFieldNode('input', []),
    ],
  };
}

export function createDefaultFormDesign(): FormDesign {
  return {
    layout: {
      columns: 2,
      labelWidth: 100,
    },
    main: {
      code: '',
      name: '',
      fields: [],
    },
    details: [],
    sections: [],
  };
}

export type SelectedTarget =
  | { type: 'form' }
  | { type: 'field'; fieldId: string }
  | { type: 'section'; sectionId: string }
  | { type: 'subtable'; subTableId: string }
  | { type: 'column'; subTableId: string; fieldId: string };
