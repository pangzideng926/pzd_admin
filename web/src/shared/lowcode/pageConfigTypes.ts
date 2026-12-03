/**
 * 低代码通用页面配置与接口契约类型定义
 * 纯 TypeScript 类型与常量，禁止引入 UI 框架或浏览器全局对象
 */

/** 编码格式正则：以小写字母开头，仅含小写字母、数字和下划线，长度 1-30 */
export const PAGE_CODE_REGEX = /^[a-z][a-z0-9_]{0,29}$/;

/** 明细数量槽编码正则：仅允许字母、数字或下划线，长度 1-30 */
export const FIELD_SLOT_REGEX = /^[a-zA-Z0-9_]{1,30}$/;

/** 自定义操作处理器编码正则 */
export const CUSTOM_ACTION_HANDLER_REGEX = /^[a-zA-Z][a-zA-Z0-9_.-]{0,63}$/;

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
  'version',
  'row_version',
  'doc_status',
  'confirmed_by',
  'confirmed_at',
  'audited_by',
  'audited_at',
  'closed_by',
  'closed_at',
  'progress',
  'no_source',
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
  'version',
  'row_version',
  'doc_status',
  'confirmed_by',
  'confirmed_at',
  'audited_by',
  'audited_at',
  'closed_by',
  'closed_at',
  'progress',
  'no_source',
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
  'version',
  'row_version',
  'progress',
  'header_id',
  'sort',
]);

/** 单据身份分类 */
export type PageCategory = 'master' | 'source' | 'business' | 'quality';

/** 有效单据身份集合 */
export const VALID_PAGE_CATEGORIES: ReadonlySet<PageCategory> = new Set([
  'master',
  'source',
  'business',
  'quality',
]);

/** 页面存储方式 */
export type PageStorageMode = 'auto' | 'system';

/** 有效页面存储方式集合 */
export const VALID_PAGE_STORAGE_MODES: ReadonlySet<PageStorageMode> = new Set([
  'auto',
  'system',
]);

/** 页面布局模式 */
export type PageLayout = 'single' | 'masterDetail';

/** 审核模式 */
export type AuditMode = 'none' | 'confirmAudit';

/** 详情页打开方式 */
export type OpenMode = 'drawer' | 'tab';

/** 抽屉弹出方向 */
export type DrawerPlacement = 'right' | 'left' | 'top' | 'bottom';

/** 保存即审核配置 */
export type AutoAuditConfig = boolean | { param: string };

/** 执行进度完工判定配置 */
export interface PageProgressConfig {
  done?: JsonLogic;
}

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
  /** 单据身份：master | source | business | quality（默认 business） */
  category?: PageCategory;
  /** 存储方式：auto | system（默认 auto） */
  storage?: PageStorageMode;
  /** 当 storage 为 system 时绑定的系统数据源编码 */
  systemSource?: string;
  layout: PageLayout;
  audit: AuditMode;
  /** 保存即审核配置 */
  autoAudit?: AutoAuditConfig;
  openMode: OpenMode;
  drawer?: DrawerConfig;
  /** 执行进度完工判定配置 */
  progress?: PageProgressConfig;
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

/** 查找数据源交互方式 */
export type DataSourcePickerMode = 'dropdown' | 'modal' | 'both';

/** 数据源引用配置 */
export type DataSourceRef =
  | { type: 'dict'; dictCode: string }
  | { type: 'options'; options: { value: string; label: string }[] }
  | {
      type: 'page';
      pageCode: string;
      valueField: string;
      labelField: string;
      params?: Record<string, string>;
      requireParams?: boolean;
      fill?: FillMap;
      displayColumns?: string[];
      pickerMode?: DataSourcePickerMode;
    }
  | { type: 'entity'; entity: 'user' | 'org' | 'post'; fill?: FillMap }
  | {
      type: 'sql';
      datasourceCode: string;
      params?: Record<string, string>;
      requireParams?: boolean;
      fill?: FillMap;
      displayColumns?: string[];
      pickerMode?: DataSourcePickerMode;
    };

/** 字段表单展示配置 */
export interface FieldFormConfig {
  span?: number;
  group?: string;
  readonly?: boolean;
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
  /** 明细数值字段数量槽标识（如 plan / done / ok / ng / scrap / returned） */
  slot?: string;
  list?: FieldListConfig;
}

/** 单头配置 */
export interface PageHeaderConfig {
  columns: 1 | 2 | 3 | 4;
  groups?: HeaderGroup[];
  fields: Field[];
}

/** 明细表类型：edit（可编辑明细）| record（只追加执行记录表） */
export type DetailTableKind = 'edit' | 'record';

/** 有效明细表类型集合 */
export const VALID_DETAIL_KINDS: ReadonlySet<DetailTableKind> = new Set(['edit', 'record']);

/** 明细表配置 */
export interface DetailTable {
  code: string;
  title: string;
  fields: Field[];
  kind?: DetailTableKind;
  minRows?: number;
  allowAdd: boolean;
  allowDelete: boolean;
  uniqueBy?: string[];
  /** 新增时默认保留一行空行（默认 true） */
  blankRow?: boolean;
}

/** 自定义业务状态枚举值配置 */
export interface StatusValue {
  code: string;
  label: string;
  color?: string;
}

/** 自定义业务状态流转触发条件 */
export interface StatusTransitionTrigger {
  action?: string;
  when?: JsonLogic;
}

/** 自定义业务状态流转规则 */
export interface StatusTransition {
  from: string[];
  to: string;
  by: StatusTransitionTrigger;
}

/** 自定义业务状态字段配置（Spec §7.16） */
export interface StatusField {
  code: string;
  label: string;
  values: StatusValue[];
  initial: string;
  transitions: StatusTransition[];
}

/** 页面操作作用范围 */
export type ActionScope = 'toolbar' | 'row' | 'batch' | 'detailToolbar';

/** 有效操作作用范围集合 */
export const VALID_ACTION_SCOPES: ReadonlySet<ActionScope> = new Set([
  'toolbar',
  'row',
  'batch',
  'detailToolbar',
]);

/** 系统统一 9 标准权限动作 */
export type StandardPermissionAction =
  | 'select'
  | 'create'
  | 'update'
  | 'delete'
  | 'import'
  | 'export'
  | 'audit'
  | 'unaudit'
  | 'other';

/** 有效标准权限动作集合 */
export const STANDARD_PERMISSION_ACTIONS: ReadonlySet<StandardPermissionAction> = new Set([
  'select',
  'create',
  'update',
  'delete',
  'import',
  'export',
  'audit',
  'unaudit',
  'other',
]);

/** 内置操作处理器标识 */
export type BuiltinActionHandler =
  | 'builtin.new'
  | 'builtin.edit'
  | 'builtin.view'
  | 'builtin.delete'
  | 'builtin.export'
  | 'builtin.import'
  | 'builtin.print'
  | 'builtin.trace'
  | 'builtin.flow.confirm'
  | 'builtin.flow.unconfirm'
  | 'builtin.flow.audit'
  | 'builtin.flow.unaudit'
  | 'builtin.flow.reject'
  | 'builtin.flow.close'
  | 'builtin.flow.reopen'
  | 'builtin.revokeLine'
  | 'builtin.hold'
  | 'builtin.release';

/** 已知内置操作处理器集合 */
export const KNOWN_BUILTIN_ACTION_HANDLERS: ReadonlySet<string> = new Set([
  'builtin.new',
  'builtin.edit',
  'builtin.view',
  'builtin.delete',
  'builtin.export',
  'builtin.import',
  'builtin.print',
  'builtin.trace',
  'builtin.flow.confirm',
  'builtin.flow.unconfirm',
  'builtin.flow.audit',
  'builtin.flow.unaudit',
  'builtin.flow.reject',
  'builtin.flow.close',
  'builtin.flow.reopen',
  'builtin.revokeLine',
  'builtin.hold',
  'builtin.release',
]);

/** 绑定系统数据源时允许的通用只读/视图处理器 */
export const SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS: ReadonlySet<string> = new Set([
  'builtin.view',
  'builtin.export',
  'builtin.print',
  'builtin.trace',
]);

/** 操作处理器类型 */
export type PageActionHandler =
  | BuiltinActionHandler
  | 'openPage'
  | 'convert'
  | `plugin.${string}`
  | (string & {});

/** 操作按钮风格 */
export type PageActionStyle = 'primary' | 'default' | 'danger';

/** openPage 预填字段映射（支持常量与明细映射） */
export type ActionFieldMap = Record<string, unknown>;

/** 统一页面操作配置模型（Spec §7.7） */
export interface PageAction {
  code: string;
  label: string;
  sort: number;
  scope: ActionScope;
  handler: PageActionHandler;
  permission?: StandardPermissionAction;
  standalone?: boolean;
  enabled?: boolean;
  blockedWhenHeld?: boolean;
  targetPage?: string;
  transitionRule?: string;
  fieldMap?: ActionFieldMap;
  params?: Record<string, unknown>;
  visibleWhen?: JsonLogic;
  enabledWhen?: JsonLogic;
  disabledReason?: string;
  confirmText?: string;
  icon?: string;
  style?: PageActionStyle;
}

/** @deprecated 旧版内置操作开关（仅用于兼容迁移） */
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

/** @deprecated 旧版自定义操作展示位置（仅用于兼容迁移） */
export type ActionPosition = 'listToolbar' | 'row' | 'detailToolbar' | 'toolbar' | 'batch';

/** @deprecated 旧版自定义业务操作配置（仅用于兼容迁移） */
export interface CustomAction {
  code: string;
  label: string;
  position?: ActionPosition | ActionPosition[];
  confirmText?: string;
  visibleWhen?: JsonLogic;
  handler?: string;
  multiple?: boolean;
  standalone?: boolean;
}

/** @deprecated 旧版页面操作集合配置（仅用于兼容迁移） */
export interface PageActionsConfig {
  builtin?: Partial<BuiltinActions>;
  custom?: CustomAction[];
}

/** 打印模板绑定配置 */
export interface PrintBinding {
  templateCode: string;
  isDefault: boolean;
}

/** 规则类型 */
export type RuleType = 'compute' | 'validate' | 'requireLinked';

/** 有效规则类型集合 */
export const VALID_RULE_TYPES: ReadonlySet<RuleType> = new Set([
  'compute',
  'validate',
  'requireLinked',
]);

/** 规则校验级别 */
export type RuleLevel = 'error' | 'warn';

/** 有效规则校验级别集合 */
export const VALID_RULE_LEVELS: ReadonlySet<RuleLevel> = new Set(['error', 'warn']);

/** 规则生效阶段 */
export type RuleStage = 'save' | 'confirm' | 'audit' | 'unaudit' | 'delete' | 'action';

/** 有效规则生效阶段集合 */
export const VALID_RULE_STAGES: ReadonlySet<RuleStage> = new Set([
  'save',
  'confirm',
  'audit',
  'unaudit',
  'delete',
  'action',
]);

/** requireLinked 要求关联单据达到的状态 */
export type RequireLinkedStatus = 'confirmed' | 'audited';

/** 有效关联单据状态集合 */
export const VALID_LINKED_STATUSES: ReadonlySet<RequireLinkedStatus> = new Set([
  'confirmed',
  'audited',
]);

/** requireLinked 关联方向 */
export type RequireLinkedDirection = 'up' | 'down';

/** 有效关联方向集合 */
export const VALID_LINKED_DIRECTIONS: ReadonlySet<RequireLinkedDirection> = new Set([
  'up',
  'down',
]);

/** requireLinked 关联单据约束配置（Spec §7.5） */
export interface RequireLinkedConfig {
  page: string;
  status: RequireLinkedStatus;
  direction: RequireLinkedDirection;
}

/** 规则作用域 */
export type RuleScope = 'header' | { detail: string };

/** 规则触发时机 */
export type RuleTrigger = 'save' | 'change';

/** 计算、校验与关联单据规则配置 */
export interface Rule {
  id: string;
  type: RuleType;
  scope: RuleScope;
  target?: string;
  /** 校验失败时定位的字段编码 */
  field?: string;
  logic?: JsonLogic;
  /** 校验级别：error | warn */
  level?: RuleLevel;
  message?: string;
  trigger?: RuleTrigger;
  /** 生效阶段：默认 ['save'] */
  stages?: RuleStage[];
  /** requireLinked 规则关联单据约束 */
  linked?: RequireLinkedConfig;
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
  statusFields?: StatusField[];
  actions: PageAction[];
  prints: PrintBinding[];
  rules: Rule[];
  menu: MenuConfig;
}

/** 配置校验标准错误码 */
export type PageValidationErrorCode =
  | 'INVALID_CODE'
  | 'REQUIRED_VALUE'
  | 'INVALID_ENUM'
  | 'MISSING_SYSTEM_SOURCE'
  | 'INVALID_COLUMNS'
  | 'DUPLICATE_CODE'
  | 'RESERVED_COLUMN'
  | 'INVALID_SLOT'
  | 'CONTROL_DATATYPE_MISMATCH'
  | 'MISSING_SOURCE'
  | 'INVALID_LENGTH'
  | 'INVALID_DECIMAL'
  | 'MISSING_DETAIL_TABLE'
  | 'INVALID_DRAWER_SIZE'
  | 'INVALID_UNIQUE_BY'
  | 'INVALID_STATUS_INITIAL'
  | 'INVALID_STATUS_TRANSITION'
  | 'INVALID_ACTION_HANDLER'
  | 'INVALID_RULE_TARGET'
  | 'INVALID_REQUIRE_LINKED'
  | 'UNKNOWN_FIELD_REF'
  | 'CIRCULAR_RULE_DEPENDENCY'
  | 'SYSTEM_DETAIL_NOT_FOUND'
  | 'SYSTEM_DETAIL_MISSING'
  | 'SYSTEM_REQUIRED_FIELD_MISSING'
  | 'SYSTEM_FIELD_IMMUTABLE'
  | 'SYSTEM_FIELD_COMPUTE_FORBIDDEN'
  | 'SYSTEM_ACTION_NOT_ALLOWED'
  | 'SYSTEM_STATUS_FIELD_NOT_ALLOWED';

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

/** 单据审核状态（0=待确认，1=已确认，2=已审核，3=已关闭） */
export const DocStatus = {
  Pending: 0,
  Confirmed: 1,
  Audited: 2,
  Closed: 3,
} as const;

export type DocStatus = (typeof DocStatus)[keyof typeof DocStatus];

/** 低代码页面列表与详情 DTO */
export interface PageDto {
  id: string;
  code: string;
  name: string;
  category?: PageCategory;
  storage?: PageStorageMode;
  systemSource?: string | null;
  status: PageStatus;
  draftJson: string;
  config?: PageConfig | null;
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
  config?: PageConfig | null;
  ddlJson?: string | null;
  changes?: DdlChangeItem[];
  publishedBy: string;
  publishedByName?: string | null;
  publishedAt: string;
  createdAt?: string;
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

/** 配置级/字段级变更明细项 */
export interface ConfigChangeItem {
  scope: 'basic' | 'header' | 'detail' | 'action' | 'rule' | (string & {});
  targetCode: string;
  targetLabel: string;
  changeType: 'Add' | 'Remove' | 'Modify' | (string & {});
  fieldLabel: string;
  before?: string | null;
  after?: string | null;
  description: string;
}

/** 发布预览 DTO */
export interface PublishPreviewDto {
  hasDestructiveChanges: boolean;
  changes: DdlChangeItem[];
  hasConfigChanges?: boolean;
  configChanges?: ConfigChangeItem[];
}

/** 系统表绑定字段元数据描述 */
export interface SystemFieldDescriptor {
  code: string;
  label: string;
  dataType: FieldDataType | (string & {});
  length?: number | null;
  precision?: number | null;
  scale?: number | null;
  control: FieldControlType | (string & {});
  editable: boolean;
  required: boolean;
  unique: boolean;
  filterable: boolean;
  sortable: boolean;
}

/** 系统表绑定明细表元数据描述 */
export interface SystemDetailDescriptor {
  code: string;
  title: string;
  physicalTable: string;
  fields: SystemFieldDescriptor[];
}

/** 系统数据源对外描述 DTO */
export interface SystemPageSourceDescriptor {
  code: string;
  name: string;
  category: PageCategory | (string & {});
  auditMode: AuditMode | (string & {});
  headerTable: string;
  detailTables: SystemDetailDescriptor[];
  headerFields: SystemFieldDescriptor[];
  detailFieldsByTable: Record<string, SystemFieldDescriptor[]>;
  allowedActions: string[];
  statusFields: string[];
  filterableFields: string[];
  sortableFields: string[];
}

/** 批量操作成功条目 */
export interface BatchActionSucceededItem {
  id: string;
  docNo?: string | null;
}

/** 批量操作失败条目 */
export interface BatchActionFailedItem {
  id: string;
  docNo?: string | null;
  reason: string;
}

/** 批量操作逐单执行结果（Spec §7.7） */
export interface BatchActionResult {
  succeeded: BatchActionSucceededItem[];
  failed: BatchActionFailedItem[];
}

/** 提示级校验（level = 'warn'）二次确认项 */
export interface RuleWarningAckItem {
  ruleId: string;
  message: string;
  scopeKind?: 'header' | 'detail' | (string & {});
  detailCode?: string | null;
  rowIndex?: number | null;
  field?: string | null;
}

/** 运行时操作执行结果契约（覆盖单张、下推/转换、幂等重放、warn 确认与批量汇总） */
export interface ActionExecutionOutcome {
  succeeded?: boolean;
  duplicated?: boolean;
  id?: string;
  targetPage?: string;
  targetRecordId?: string;
  message?: string;
  data?: unknown;
  requireWarningAck?: boolean;
  warnings?: RuleWarningAckItem[];
  batch?: BatchActionResult;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function resolveLegacyCustomScope(custom: CustomAction): ActionScope {
  if (custom.multiple === false) {
    return 'row';
  }
  if (custom.multiple === true) {
    return 'batch';
  }
  if (
    typeof custom.position === 'string' &&
    VALID_ACTION_SCOPES.has(custom.position as ActionScope)
  ) {
    return custom.position as ActionScope;
  }
  return 'toolbar';
}

function resolveLegacyCustomHandler(custom: CustomAction): PageActionHandler {
  if (typeof custom.handler !== 'string' || custom.handler.trim().length === 0) {
    return `plugin.${custom.code}`;
  }
  const trimmed = custom.handler.trim();
  if (
    trimmed.startsWith('plugin.') ||
    trimmed.startsWith('builtin.') ||
    trimmed === 'openPage' ||
    trimmed === 'convert'
  ) {
    return trimmed;
  }
  return `plugin.${trimmed}`;
}

/**
 * 将旧版 `{ builtin, custom }` 页面操作配置转换为规范 `PageAction[]` 数组
 * 与后端 `PageActionMigrator.ConvertLegacyToCanonical` 逻辑保持 100% 一致
 */
export function convertLegacyActionsToPageActions(
  legacy?: PageActionsConfig | null,
  audit: AuditMode | string = 'none',
): PageAction[] {
  const isConfirmAudit = audit === 'confirmAudit';
  const rawBuiltin = legacy?.builtin;
  const b: BuiltinActions = {
    add: rawBuiltin?.add ?? true,
    edit: rawBuiltin?.edit ?? true,
    delete: rawBuiltin?.delete ?? true,
    import: rawBuiltin?.import ?? true,
    export: rawBuiltin?.export ?? false,
    print: rawBuiltin?.print ?? false,
    confirm: rawBuiltin ? (rawBuiltin.confirm ?? false) : isConfirmAudit,
    audit: rawBuiltin ? (rawBuiltin.audit ?? false) : isConfirmAudit,
  };

  const builtins: PageAction[] = [
    {
      code: 'new',
      label: '新增',
      sort: 1,
      scope: 'toolbar',
      handler: 'builtin.new',
      permission: 'create',
      enabled: b.add,
    },
    {
      code: 'edit',
      label: '编辑',
      sort: 2,
      scope: 'row',
      handler: 'builtin.edit',
      permission: 'update',
      enabled: b.edit,
    },
    {
      code: 'view',
      label: '查看',
      sort: 3,
      scope: 'row',
      handler: 'builtin.view',
      permission: 'select',
      enabled: true,
    },
    {
      code: 'delete',
      label: '删除',
      sort: 4,
      scope: 'batch',
      handler: 'builtin.delete',
      permission: 'delete',
      enabled: b.delete,
      blockedWhenHeld: true,
    },
    {
      code: 'import',
      label: '导入',
      sort: 5,
      scope: 'toolbar',
      handler: 'builtin.import',
      permission: 'import',
      enabled: b.import ?? true,
    },
    {
      code: 'export',
      label: '导出',
      sort: 6,
      scope: 'toolbar',
      handler: 'builtin.export',
      permission: 'export',
      enabled: b.export,
    },
    {
      code: 'print',
      label: '打印',
      sort: 7,
      scope: 'detailToolbar',
      handler: 'builtin.print',
      permission: 'other',
      enabled: b.print,
    },
  ];

  if (isConfirmAudit || b.confirm || b.audit) {
    builtins.push(
      {
        code: 'confirm',
        label: '确认',
        sort: 0,
        scope: 'batch',
        handler: 'builtin.flow.confirm',
        permission: 'audit',
        enabled: b.confirm,
        blockedWhenHeld: true,
      },
      {
        code: 'unconfirm',
        label: '取消确认',
        sort: 0,
        scope: 'batch',
        handler: 'builtin.flow.unconfirm',
        permission: 'unaudit',
        enabled: b.confirm,
        blockedWhenHeld: true,
      },
      {
        code: 'audit',
        label: '审核',
        sort: 0,
        scope: 'batch',
        handler: 'builtin.flow.audit',
        permission: 'audit',
        enabled: b.audit,
        blockedWhenHeld: true,
      },
      {
        code: 'unaudit',
        label: '反审核',
        sort: 0,
        scope: 'batch',
        handler: 'builtin.flow.unaudit',
        permission: 'unaudit',
        enabled: b.audit,
        blockedWhenHeld: true,
      },
      {
        code: 'reject',
        label: '驳回',
        sort: 0,
        scope: 'detailToolbar',
        handler: 'builtin.flow.reject',
        permission: 'audit',
        enabled: b.confirm || b.audit,
        blockedWhenHeld: true,
      },
    );
  }

  builtins.push(
    {
      code: 'close',
      label: '关闭',
      sort: 0,
      scope: 'detailToolbar',
      handler: 'builtin.flow.close',
      permission: 'audit',
      enabled: true,
      blockedWhenHeld: true,
    },
    {
      code: 'reopen',
      label: '重新打开',
      sort: 0,
      scope: 'detailToolbar',
      handler: 'builtin.flow.reopen',
      permission: 'audit',
      enabled: true,
      blockedWhenHeld: true,
    },
    {
      code: 'hold',
      label: '挂起',
      sort: 0,
      scope: 'detailToolbar',
      handler: 'builtin.hold',
      permission: 'other',
      enabled: true,
      blockedWhenHeld: false,
    },
    {
      code: 'release',
      label: '解除挂起',
      sort: 0,
      scope: 'detailToolbar',
      handler: 'builtin.release',
      permission: 'other',
      enabled: true,
      blockedWhenHeld: false,
    },
  );

  const customList: PageAction[] = (legacy?.custom ?? []).map((custom) => ({
    code: custom.code,
    label: custom.label,
    sort: 0,
    scope: resolveLegacyCustomScope(custom),
    handler: resolveLegacyCustomHandler(custom),
    permission: 'other',
    standalone: Boolean(custom.standalone),
    enabled: true,
    ...(custom.confirmText !== undefined ? { confirmText: custom.confirmText } : {}),
    ...(custom.visibleWhen !== undefined ? { visibleWhen: custom.visibleWhen } : {}),
  }));

  const canonical = [...builtins, ...customList];
  canonical.forEach((item, idx) => {
    item.sort = idx + 1;
  });
  return canonical;
}

/**
 * 幂等规范化页面配置（补齐 category / storage / details[].kind / details[].blankRow，
 * 并将旧版 `{ builtin, custom }` actions 转换为规范 `PageAction[]` 数组）
 */
export function normalizePageConfig(raw: unknown): PageConfig {
  const root = isPlainObject(raw) ? raw : {};
  const rawBasic = isPlainObject(root.basic) ? root.basic : {};
  const audit =
    typeof rawBasic.audit === 'string' && rawBasic.audit.length > 0
      ? (rawBasic.audit as AuditMode)
      : 'none';

  const basic: PageBasicConfig = {
    code: typeof rawBasic.code === 'string' ? rawBasic.code : '',
    name: typeof rawBasic.name === 'string' ? rawBasic.name : '',
    layout:
      rawBasic.layout === 'single' || rawBasic.layout === 'masterDetail'
        ? rawBasic.layout
        : 'single',
    audit,
    openMode:
      rawBasic.openMode === 'drawer' || rawBasic.openMode === 'tab'
        ? rawBasic.openMode
        : 'drawer',
    category:
      typeof rawBasic.category === 'string' && rawBasic.category.length > 0
        ? (rawBasic.category as PageCategory)
        : 'business',
    storage:
      typeof rawBasic.storage === 'string' && rawBasic.storage.length > 0
        ? (rawBasic.storage as PageStorageMode)
        : 'auto',
    ...(rawBasic.systemSource !== undefined
      ? { systemSource: rawBasic.systemSource as string | undefined }
      : {}),
    ...(rawBasic.autoAudit !== undefined
      ? { autoAudit: rawBasic.autoAudit as AutoAuditConfig }
      : {}),
    ...(rawBasic.drawer !== undefined ? { drawer: rawBasic.drawer as DrawerConfig } : {}),
    ...(rawBasic.progress !== undefined
      ? { progress: rawBasic.progress as PageProgressConfig }
      : {}),
    ...(rawBasic.description !== undefined
      ? { description: rawBasic.description as string | undefined }
      : {}),
    ...(rawBasic.showPageSummary !== undefined
      ? { showPageSummary: rawBasic.showPageSummary as boolean }
      : {}),
    ...(rawBasic.showTotalSummary !== undefined
      ? { showTotalSummary: rawBasic.showTotalSummary as boolean }
      : {}),
  };

  const rawHeader = isPlainObject(root.header) ? root.header : {};
  const header: PageHeaderConfig = {
    columns:
      rawHeader.columns === 1 ||
      rawHeader.columns === 2 ||
      rawHeader.columns === 3 ||
      rawHeader.columns === 4
        ? rawHeader.columns
        : 2,
    ...(Array.isArray(rawHeader.groups) ? { groups: rawHeader.groups as HeaderGroup[] } : {}),
    fields: Array.isArray(rawHeader.fields) ? (rawHeader.fields as Field[]) : [],
  };

  const rawDetails = Array.isArray(root.details) ? root.details : [];
  const details: DetailTable[] = rawDetails.map((item) => {
    const d = isPlainObject(item) ? item : {};
    return {
      code: typeof d.code === 'string' ? d.code : '',
      title: typeof d.title === 'string' ? d.title : '',
      fields: Array.isArray(d.fields) ? (d.fields as Field[]) : [],
      kind:
        typeof d.kind === 'string' && d.kind.length > 0
          ? (d.kind as DetailTableKind)
          : 'edit',
      ...(d.minRows !== undefined ? { minRows: d.minRows as number } : {}),
      allowAdd: typeof d.allowAdd === 'boolean' ? d.allowAdd : true,
      allowDelete: typeof d.allowDelete === 'boolean' ? d.allowDelete : true,
      ...(Array.isArray(d.uniqueBy) ? { uniqueBy: d.uniqueBy as string[] } : {}),
      blankRow: typeof d.blankRow === 'boolean' ? d.blankRow : true,
    };
  });

  let actions: PageAction[] = [];
  if (Array.isArray(root.actions)) {
    actions = root.actions as PageAction[];
  } else if (isPlainObject(root.actions)) {
    actions = convertLegacyActionsToPageActions(root.actions as PageActionsConfig, audit);
  }

  const rawMenu = isPlainObject(root.menu) ? root.menu : {};
  const menu: MenuConfig = {
    parentId:
      rawMenu.parentId !== undefined && rawMenu.parentId !== null
        ? String(rawMenu.parentId)
        : '0',
    ...(rawMenu.icon !== undefined ? { icon: rawMenu.icon as string } : {}),
    sort: typeof rawMenu.sort === 'number' ? rawMenu.sort : 1,
    client:
      rawMenu.client === 'Web' || rawMenu.client === 'Mobile' || rawMenu.client === 'All'
        ? rawMenu.client
        : 'All',
  };

  return {
    basic,
    header,
    details,
    ...(Array.isArray(root.statusFields)
      ? { statusFields: root.statusFields as StatusField[] }
      : {}),
    actions,
    prints: Array.isArray(root.prints) ? (root.prints as PrintBinding[]) : [],
    rules: Array.isArray(root.rules) ? (root.rules as Rule[]) : [],
    menu,
  };
}
