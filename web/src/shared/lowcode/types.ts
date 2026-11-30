export type DataType =
  | 'string'
  | 'text'
  | 'int'
  | 'decimal'
  | 'date'
  | 'datetime'
  | 'bool'
  | 'dict';

export type WidgetType =
  | 'input'
  | 'textarea'
  | 'number'
  | 'date'
  | 'datetime'
  | 'select'
  | 'radio'
  | 'checkbox'
  | 'switch';

export type FieldPermissionMode = 'Hidden' | 'ReadOnly' | 'Editable';

export interface FieldListConfig {
  show: boolean;
  search: boolean;
  sortable: boolean;
  width?: number;
}

export interface FieldNode {
  id: string;
  code: string;
  label: string;
  widget: WidgetType;
  dataType: DataType;
  length?: number;
  precision?: number;
  scale?: number;
  required?: boolean;
  unique?: boolean;
  defaultValue?: unknown;
  dictCode?: string;
  placeholder?: string;
  span?: number;
  sectionId?: string;
  list?: FieldListConfig;
}

export interface SubTableNode {
  id: string;
  code: string;
  name: string;
  columns: FieldNode[];
}

export interface SectionNode {
  id: string;
  title: string;
  columns?: 1 | 2 | 3 | 4;
  collapsed?: boolean;
}

export interface FormLayoutConfig {
  columns: 1 | 2 | 3 | 4;
  labelWidth: number;
}

export interface FormDesign {
  layout: FormLayoutConfig;
  main: {
    code: string;
    name: string;
    fields: FieldNode[];
  };
  details: SubTableNode[];
  sections?: SectionNode[];
}

export interface ListColumnConfig {
  code: string;
  label: string;
  dataType: DataType;
  widget: WidgetType;
  dictCode?: string;
  width?: number;
  sortable: boolean;
  search: boolean;
}

export interface ListSearchFieldConfig {
  code: string;
  label: string;
  dataType: DataType;
  widget: WidgetType;
  dictCode?: string;
}

export interface ListConfig {
  formCode: string;
  formName: string;
  columns: ListColumnConfig[];
  searchFields: ListSearchFieldConfig[];
}

export type TableRole = 'Main' | 'Detail';

export interface CompiledColumnMeta {
  tableCode: string;
  code: string;
  name: string;
  dataType: DataType;
  length?: number;
  precision?: number;
  scale?: number;
  required: boolean;
  unique: boolean;
  defaultValue?: unknown;
  dictCode?: string;
  sort: number;
}

export interface CompiledTableMeta {
  role: TableRole;
  code: string;
  physicalName: string;
  name: string;
  sort: number;
  columns: CompiledColumnMeta[];
}

export interface CompiledMeta {
  formCode: string;
  formName: string;
  tables: CompiledTableMeta[];
  columns: CompiledColumnMeta[];
}

export interface DesignValidationError {
  path: string;
  code?: string;
  message: string;
}

export const CODE_REGEX = /^[a-z][a-z0-9_]{0,29}$/;

export const RESERVED_COLUMN_NAMES: ReadonlySet<string> = new Set([
  'id',
  'tenant_id',
  'org_id',
  'created_by',
  'created_at',
  'updated_by',
  'updated_at',
  'is_deleted',
  'main_id',
  'sort',
]);

export const WIDGET_DEFAULT_DATA_TYPE: Record<WidgetType, DataType> = {
  input: 'string',
  textarea: 'text',
  number: 'decimal',
  date: 'date',
  datetime: 'datetime',
  select: 'dict',
  radio: 'dict',
  checkbox: 'dict',
  switch: 'bool',
};
