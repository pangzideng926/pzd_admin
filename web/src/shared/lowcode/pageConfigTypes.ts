/**
 * 低代码通用页面配置与接口契约类型定义
 * 纯 TypeScript 类型与常量，禁止引入 UI 框架或浏览器全局对象
 */

/** 编码格式正则：以小写字母开头，仅含小写字母、数字和下划线，长度 1-30 */
export const PAGE_CODE_REGEX = /^[a-z][a-z0-9_]{0,29}$/;

/** 系统保留列名集合，禁止作为业务字段编码 */
export const RESERVED_PAGE_COLUMN_NAMES: ReadonlySet<string> = new Set([
  'id',
  'tenant_id',
  'org_id',
  'created_by',
  'created_at',
  'updated_by',
  'updated_at',
  'is_deleted',
  'row_version',
  'doc_status',
  'confirmed_by',
  'confirmed_at',
  'audited_by',
  'audited_at',
  'header_id',
  'sort',
]);

/** 单头系统可用字段集合（供规则表达式引用校验） */
export const HEADER_SYSTEM_COLUMN_NAMES: ReadonlySet<string> = new Set([
  'id',
  'tenant_id',
  'org_id',
  'created_by',
  'created_at',
  'updated_by',
  'updated_at',
  'is_deleted',
  'row_version',
  'doc_status',
  'confirmed_by',
  'confirmed_at',
  'audited_by',
  'audited_at',
]);

/** 明细表系统可用字段集合（供规则表达式引用校验） */
export const DETAIL_SYSTEM_COLUMN_NAMES: ReadonlySet<string> = new Set([
  'id',
  'tenant_id',
  'org_id',
  'created_by',
  'created_at',
  'updated_by',
  'updated_at',
  'is_deleted',
  'header_id',
  'sort',
]);

/** 页面布局模式 */
export type PageLayout = 'single' | 'masterDetail';

/** 审核模式 */
export type AuditMode = 'none' | 'confirmAudit';

/** 详情页打开方式 */
export type OpenMode = 'drawer' | 'tab';

/** 抽屉弹出方向 */
export type DrawerPlacement = 'right' | 'left' | 'top' | 'bottom';

/** 抽屉配置 */
export interface DrawerConfig {
  placement: DrawerPlacement;
  /** 百分比尺寸（10-100） */
  size: number;
}

/** 页面基本信息配置 */
export interface PageBasicConfig {
  code: string;
  name: string;
  layout: PageLayout;
  audit: AuditMode;
  openMode: OpenMode;
  drawer?: DrawerConfig;
  description?: string;
  /** 是否默认显示列表“本页合计”（未设置视为 true） */
  showPageSummary?: boolean;
  /** 是否默认显示列表“全部合计”（未设置视为 true） */
  showTotalSummary?: boolean;
}

/** 单头分组配置 */
export interface HeaderGroup {
  code: string;
  title: string;
}

/** 字段物理数据类型 */
export type FieldDataType =
  | 'string'
  | 'text'
  | 'int'
  | 'decimal'
  | 'date'
  | 'datetime'
  | 'bool';

/** 字段控件类型 */
export type FieldControlType =
  | 'input'
  | 'textarea'
  | 'int'
  | 'decimal'
  | 'money'
  | 'date'
  | 'datetime'
  | 'switch'
  | 'select'
  | 'multiSelect'
  | 'radio'
  | 'lookup'
  | 'serial'
  | 'currentUser'
  | 'currentOrg'
  | 'attachment';

/** 数据类型与允许控件的兼容性映射 */
export const CONTROL_DATATYPE_COMPATIBILITY: Record<
  FieldDataType,
  ReadonlySet<FieldControlType>
> = {
  string: new Set<FieldControlType>([
    'input',
    'textarea',
    'select',
    'multiSelect',
    'radio',
    'lookup',
    'serial',
    'currentUser',
    'currentOrg',
    'attachment',
  ]),
  text: new Set<FieldControlType>(['input', 'textarea', 'multiSelect', 'attachment']),
  int: new Set<FieldControlType>([
    'int',
    'select',
    'radio',
    'lookup',
    'currentUser',
    'currentOrg',
  ]),
  decimal: new Set<FieldControlType>(['decimal', 'money']),
  date: new Set<FieldControlType>(['date']),
  datetime: new Set<FieldControlType>(['datetime']),
  bool: new Set<FieldControlType>(['switch']),
};

/** 必须配置数据源的选择类控件集合 */
export const SELECTION_CONTROLS: ReadonlySet<FieldControlType> = new Set([
  'select',
  'multiSelect',
  'radio',
  'lookup',
]);

/** JSON Logic 表达式类型 */
export type JsonLogic =
  | Record<string, unknown>
  | boolean
  | number
  | string
  | null
  | unknown[];

/** 字段默认值类型 */
export type FieldDefaultType =
  | 'const'
  | 'today'
  | 'now'
  | 'currentUser'
  | 'currentOrg'
  | 'serial';

/** 字段默认值配置 */
export interface FieldDefaultConfig {
  type: FieldDefaultType;
  value?: unknown;
}

/** 带出字段映射：键为本页字段编码，值为来源字段编码 */
export type FillMap = Record<string, string>;

/** 数据源引用配置 */
export type DataSourceRef =
  | { type: 'dict'; dictCode: string }
  | { type: 'options'; options: { value: string; label: string }[] }
  | {
      type: 'page';
      pageCode: string;
      valueField: string;
      labelField: string;
      fill?: FillMap;
    }
  | { type: 'entity'; entity: 'user' | 'org' | 'post'; fill?: FillMap }
  | {
      type: 'sql';
      datasourceCode: string;
      params?: Record<string, string>;
      fill?: FillMap;
    };

/** 字段表单展示配置 */
export interface FieldFormConfig {
  span?: number;
  group?: string;
  readonlyWhen?: JsonLogic;
  hiddenWhen?: JsonLogic;
}

/** 列表汇总方式 */
export type FieldListSummary = 'sum' | 'avg' | 'count';

/** 字段列表展示配置 */
export interface FieldListConfig {
  show: boolean;
  width?: number;
  sortable?: boolean;
  quickFilter?: boolean;
  condition?: boolean;
  columnFilter?: boolean;
  summary?: FieldListSummary;
}

/** 字段定义 */
export interface Field {
  code: string;
  label: string;
  dataType: FieldDataType;
  length?: number;
  precision?: number;
  scale?: number;
  control: FieldControlType;
  required?: boolean;
  unique?: boolean;
  help?: string;
  default?: FieldDefaultConfig;
  source?: DataSourceRef;
  form?: FieldFormConfig;
  list?: FieldListConfig;
}

/** 单头配置 */
export interface PageHeaderConfig {
  columns: 1 | 2 | 3 | 4;
  groups?: HeaderGroup[];
  fields: Field[];
}

/** 明细表配置 */
export interface DetailTable {
  code: string;
  title: string;
  fields: Field[];
  minRows?: number;
  allowAdd: boolean;
  allowDelete: boolean;
  uniqueBy?: string[];
}

/** 内置操作开关 */
export interface BuiltinActions {
  add: boolean;
  edit: boolean;
  delete: boolean;
  export: boolean;
  import?: boolean;
  print: boolean;
  confirm: boolean;
  audit: boolean;
}

/** 自定义操作展示位置 */
export type ActionPosition = 'listToolbar' | 'row' | 'detailToolbar';

/** 自定义业务操作配置 */
export interface CustomAction {
  code: string;
  label: string;
  position: ActionPosition[];
  confirmText?: string;
  visibleWhen?: JsonLogic;
  handler?: string;
  multiple?: boolean;
  standalone?: boolean;
}

/** 页面操作集合配置 */
export interface PageActionsConfig {
  builtin: BuiltinActions;
  custom: CustomAction[];
}

/** 打印模板绑定配置 */
export interface PrintBinding {
  templateCode: string;
  isDefault: boolean;
}

/** 规则类型 */
export type RuleType = 'compute' | 'validate';

/** 规则作用域 */
export type RuleScope = 'header' | { detail: string };

/** 规则触发时机 */
export type RuleTrigger = 'save' | 'change';

/** 计算与校验规则配置 */
export interface Rule {
  id: string;
  type: RuleType;
  scope: RuleScope;
  target?: string;
  logic: JsonLogic;
  message?: string;
  trigger?: RuleTrigger;
}

/** 菜单适用终端 */
export type MenuClientType = 'Web' | 'Mobile' | 'All';

/** 菜单发布配置（parentId 使用字符串承载雪花 ID） */
export interface MenuConfig {
  parentId: string;
  icon?: string;
  sort: number;
  client: MenuClientType;
}

/** 通用页面完整配置模型 */
export interface PageConfig {
  basic: PageBasicConfig;
  header: PageHeaderConfig;
  details: DetailTable[];
  actions: PageActionsConfig;
  prints: PrintBinding[];
  rules: Rule[];
  menu: MenuConfig;
}

/** 配置校验标准错误码 */
export type PageValidationErrorCode =
  | 'INVALID_CODE'
  | 'DUPLICATE_CODE'
  | 'RESERVED_COLUMN'
  | 'CONTROL_DATATYPE_MISMATCH'
  | 'MISSING_SOURCE'
  | 'INVALID_DECIMAL'
  | 'INVALID_LENGTH'
  | 'MISSING_DETAIL_TABLE'
  | 'INVALID_DRAWER_SIZE'
  | 'INVALID_RULE_TARGET'
  | 'UNKNOWN_FIELD_REF'
  | 'CIRCULAR_RULE_DEPENDENCY'
  | 'INVALID_UNIQUE_BY';

/** 配置校验错误条目 */
export interface PageValidationError {
  code: PageValidationErrorCode;
  path: string;
  message: string;
}

/** 字段权限模式 */
export type FieldPermissionMode = 'Hidden' | 'ReadOnly' | 'Editable';

/** 页面发布状态（0=草稿，1=已发布） */
export const PageStatus = {
  Draft: 0,
  Published: 1,
} as const;

export type PageStatus = (typeof PageStatus)[keyof typeof PageStatus];

/** 单据审核状态（0=待确认，1=已确认，2=已审核） */
export const DocStatus = {
  Pending: 0,
  Confirmed: 1,
  Audited: 2,
} as const;

export type DocStatus = (typeof DocStatus)[keyof typeof DocStatus];

/** 低代码页面列表与详情 DTO */
export interface PageDto {
  id: string;
  code: string;
  name: string;
  status: PageStatus;
  draftJson: string;
  publishedVersion: number;
  publishedAt?: string | null;
  menuId?: string | null;
  createdAt?: string;
  updatedAt?: string;
}

/** 低代码页面发布版本 DTO */
export interface PageVersionDto {
  id: string;
  pageId: string;
  version: number;
  configJson: string;
  ddlJson?: string | null;
  publishedBy: string;
  publishedByName?: string | null;
  publishedAt: string;
}

/** DDL 变更明细项 */
export interface DdlChangeItem {
  tableCode: string;
  tableName: string;
  physicalName: string;
  columnCode?: string | null;
  columnName?: string | null;
  changeType: string;
  isDestructive: boolean;
  description: string;
  oldValue?: string | null;
  newValue?: string | null;
}

/** 发布预览 DTO */
export interface PublishPreviewDto {
  hasDestructiveChanges: boolean;
  changes: DdlChangeItem[];
}
