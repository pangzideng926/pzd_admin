import { BUILTIN_PERMISSION_ACTIONS } from '@/shared/auth/permissions';
import {
  CONTROL_DATATYPE_COMPATIBILITY,
  SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS,
  VALID_PAGE_CATEGORIES,
  normalizePageConfig as sharedNormalizePageConfig,
  suggestFieldCode,
  type AuditMode,
  type DetailTable,
  type DetailTableKind,
  type Field,
  type FieldControlType,
  type FieldDataType,
  type PageAction,
  type PageCategory,
  type PageConfig,
  type PageDto,
  type PageStorageMode,
  type StandardPermissionAction,
  type SystemFieldDescriptor,
  type SystemPageSourceDescriptor,
} from '@/shared/lowcode';

/** 单据身份选项 */
export const PAGE_CATEGORY_OPTIONS: ReadonlyArray<{
  value: PageCategory;
  label: string;
}> = [
  { value: 'business', label: '业务单 (business)' },
  { value: 'master', label: '主数据 (master)' },
  { value: 'source', label: '来源单 (source)' },
  { value: 'quality', label: '质检单 (quality)' },
];

/** 页面存储方式选项 */
export const PAGE_STORAGE_OPTIONS: ReadonlyArray<{
  value: PageStorageMode;
  label: string;
}> = [
  { value: 'auto', label: '自动建表 (auto)' },
  { value: 'system', label: '绑定系统表 (system)' },
];

/** 明细表类型选项 */
export const DETAIL_KIND_OPTIONS: ReadonlyArray<{
  value: DetailTableKind;
  label: string;
}> = [
  { value: 'edit', label: '普通编辑表 (edit)' },
  { value: 'record', label: '执行记录表 (record)' },
];

/** 明细数量槽预设选项 */
export const FIELD_SLOT_OPTIONS: ReadonlyArray<{
  value: string;
  label: string;
}> = [
  { value: 'plan', label: '计划数量 (plan)' },
  { value: 'done', label: '完成数量 (done)' },
  { value: 'ok', label: '合格数量 (ok)' },
  { value: 'ng', label: '不合格数量 (ng)' },
  { value: 'scrap', label: '报废数量 (scrap)' },
  { value: 'returned', label: '退货数量 (returned)' },
];

/** 9 动作标准权限选项 */
export const STANDARD_PERMISSION_OPTIONS: ReadonlyArray<{
  value: StandardPermissionAction;
  label: string;
}> = BUILTIN_PERMISSION_ACTIONS.map((a) => ({
  value: a.code as StandardPermissionAction,
  label: `${a.name} (${a.code})`,
}));

/** 全部 16 种字段控件类型及中文标签与默认物理数据类型 */
export const FIELD_CONTROL_OPTIONS: ReadonlyArray<{
  value: FieldControlType;
  label: string;
  defaultDataType: FieldDataType;
}> = [
  { value: 'input', label: '单行文本 (input)', defaultDataType: 'string' },
  { value: 'textarea', label: '多行文本 (textarea)', defaultDataType: 'text' },
  { value: 'int', label: '整数 (int)', defaultDataType: 'int' },
  { value: 'decimal', label: '小数 (decimal)', defaultDataType: 'decimal' },
  { value: 'money', label: '金额 (money)', defaultDataType: 'decimal' },
  { value: 'date', label: '日期 (date)', defaultDataType: 'date' },
  { value: 'datetime', label: '日期时间 (datetime)', defaultDataType: 'datetime' },
  { value: 'switch', label: '开关 (switch)', defaultDataType: 'bool' },
  { value: 'select', label: '下拉选择 (select)', defaultDataType: 'string' },
  { value: 'multiSelect', label: '多选 (multiSelect)', defaultDataType: 'string' },
  { value: 'radio', label: '单选框 (radio)', defaultDataType: 'string' },
  { value: 'lookup', label: '弹出参照 (lookup)', defaultDataType: 'string' },
  { value: 'serial', label: '流水号 (serial)', defaultDataType: 'string' },
  { value: 'currentUser', label: '当前用户 (currentUser)', defaultDataType: 'int' },
  { value: 'currentOrg', label: '当前机构 (currentOrg)', defaultDataType: 'int' },
  { value: 'attachment', label: '附件 (attachment)', defaultDataType: 'text' },
];

/** 物理数据类型选项 */
export const FIELD_DATATYPE_OPTIONS: ReadonlyArray<{
  value: FieldDataType;
  label: string;
}> = [
  { value: 'string', label: '字符串 (string)' },
  { value: 'text', label: '长文本 (text)' },
  { value: 'int', label: '整数 (int)' },
  { value: 'decimal', label: '小数 (decimal)' },
  { value: 'date', label: '日期 (date)' },
  { value: 'datetime', label: '日期时间 (datetime)' },
  { value: 'bool', label: '布尔 (bool)' },
];

/** 默认值生成方式选项 */
export const FIELD_DEFAULT_TYPE_OPTIONS: ReadonlyArray<{
  value: 'none' | 'const' | 'today' | 'now' | 'currentUser' | 'currentOrg' | 'serial';
  label: string;
}> = [
  { value: 'none', label: '无默认值' },
  { value: 'const', label: '固定常量 (const)' },
  { value: 'today', label: '当前日期 (today)' },
  { value: 'now', label: '当前时间 (now)' },
  { value: 'currentUser', label: '当前用户 (currentUser)' },
  { value: 'currentOrg', label: '当前机构 (currentOrg)' },
  { value: 'serial', label: '流水号规则 (serial)' },
];

export interface BuiltinActionTemplate {
  code: string;
  label: string;
  scope: PageAction['scope'];
  handler: string;
  permission: StandardPermissionAction;
  blockedWhenHeld?: boolean;
  requiresAudit?: boolean;
  includeByDefaultInNone?: boolean;
}

/** 规范内置操作模板表 */
export const BUILTIN_ACTION_TEMPLATES: ReadonlyArray<BuiltinActionTemplate> = [
  {
    code: 'new',
    label: '新增',
    scope: 'toolbar',
    handler: 'builtin.new',
    permission: 'create',
    includeByDefaultInNone: true,
  },
  {
    code: 'edit',
    label: '编辑',
    scope: 'row',
    handler: 'builtin.edit',
    permission: 'update',
    includeByDefaultInNone: true,
  },
  {
    code: 'view',
    label: '查看',
    scope: 'row',
    handler: 'builtin.view',
    permission: 'select',
    includeByDefaultInNone: true,
  },
  {
    code: 'delete',
    label: '删除',
    scope: 'batch',
    handler: 'builtin.delete',
    permission: 'delete',
    blockedWhenHeld: true,
    includeByDefaultInNone: true,
  },
  {
    code: 'import',
    label: '导入',
    scope: 'toolbar',
    handler: 'builtin.import',
    permission: 'import',
    includeByDefaultInNone: true,
  },
  {
    code: 'export',
    label: '导出',
    scope: 'toolbar',
    handler: 'builtin.export',
    permission: 'export',
    includeByDefaultInNone: true,
  },
  {
    code: 'print',
    label: '打印',
    scope: 'detailToolbar',
    handler: 'builtin.print',
    permission: 'other',
    includeByDefaultInNone: true,
  },
  {
    code: 'trace',
    label: '上下游追溯',
    scope: 'detailToolbar',
    handler: 'builtin.trace',
    permission: 'select',
    includeByDefaultInNone: false,
  },
  {
    code: 'confirm',
    label: '确认',
    scope: 'batch',
    handler: 'builtin.flow.confirm',
    permission: 'audit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'unconfirm',
    label: '取消确认',
    scope: 'batch',
    handler: 'builtin.flow.unconfirm',
    permission: 'unaudit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'audit',
    label: '审核',
    scope: 'batch',
    handler: 'builtin.flow.audit',
    permission: 'audit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'unaudit',
    label: '反审核',
    scope: 'batch',
    handler: 'builtin.flow.unaudit',
    permission: 'unaudit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'reject',
    label: '驳回',
    scope: 'detailToolbar',
    handler: 'builtin.flow.reject',
    permission: 'audit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'close',
    label: '关闭',
    scope: 'detailToolbar',
    handler: 'builtin.flow.close',
    permission: 'audit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'reopen',
    label: '重新打开',
    scope: 'detailToolbar',
    handler: 'builtin.flow.reopen',
    permission: 'audit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'revoke_line',
    label: '撤销明细',
    scope: 'row',
    handler: 'builtin.revokeLine',
    permission: 'unaudit',
    blockedWhenHeld: true,
    requiresAudit: true,
  },
  {
    code: 'hold',
    label: '挂起',
    scope: 'detailToolbar',
    handler: 'builtin.hold',
    permission: 'other',
    blockedWhenHeld: false,
    includeByDefaultInNone: true,
  },
  {
    code: 'release',
    label: '解除挂起',
    scope: 'detailToolbar',
    handler: 'builtin.release',
    permission: 'other',
    blockedWhenHeld: false,
    includeByDefaultInNone: true,
  },
];

const AUDIT_DEPENDENT_HANDLERS = new Set(
  BUILTIN_ACTION_TEMPLATES.filter((t) => t.requiresAudit).map((t) => t.handler),
);

/** 根据动作处理器推导标准 9 权限动作（与后端 PagePublishService.ResolveActionPermission 对齐） */
export function deriveActionPermission(handler: string): StandardPermissionAction {
  switch (handler.trim()) {
    case 'builtin.new':
      return 'create';
    case 'builtin.edit':
      return 'update';
    case 'builtin.view':
    case 'builtin.trace':
      return 'select';
    case 'builtin.delete':
      return 'delete';
    case 'builtin.import':
      return 'import';
    case 'builtin.export':
      return 'export';
    case 'builtin.flow.confirm':
    case 'builtin.flow.audit':
    case 'builtin.flow.reject':
    case 'builtin.flow.close':
    case 'builtin.flow.reopen':
      return 'audit';
    case 'builtin.flow.unconfirm':
    case 'builtin.flow.unaudit':
    case 'builtin.revokeLine':
      return 'unaudit';
    default:
      return 'other';
  }
}

function templateToPageAction(tpl: BuiltinActionTemplate, sort: number, enabled = true): PageAction {
  return {
    code: tpl.code,
    label: tpl.label,
    sort,
    scope: tpl.scope,
    handler: tpl.handler,
    permission: tpl.permission,
    enabled,
    ...(tpl.blockedWhenHeld !== undefined ? { blockedWhenHeld: tpl.blockedWhenHeld } : {}),
  };
}

/** 创建规范内置 PageAction[] 列表 */
export function createDefaultBuiltinActions(audit: AuditMode = 'none'): PageAction[] {
  const isConfirmAudit = audit === 'confirmAudit';
  const templates = BUILTIN_ACTION_TEMPLATES.filter((t) =>
    isConfirmAudit ? t.includeByDefaultInNone || t.requiresAudit : t.includeByDefaultInNone,
  );
  return templates.map((tpl, idx) => templateToPageAction(tpl, idx + 1, true));
}

/** 切换审核模式时同步内置流转操作 */
export function syncBuiltinActionsForAudit(
  actions: readonly PageAction[],
  audit: AuditMode,
): PageAction[] {
  if (audit === 'none') {
    return actions.map((act) =>
      AUDIT_DEPENDENT_HANDLERS.has(act.handler) ? { ...act, enabled: false } : act,
    );
  }

  const next = actions.map((act) =>
    AUDIT_DEPENDENT_HANDLERS.has(act.handler) ? { ...act, enabled: true } : { ...act },
  );
  const existingHandlers = new Set(next.map((a) => a.handler));
  const existingCodes = new Set(next.map((a) => a.code));

  for (const tpl of BUILTIN_ACTION_TEMPLATES) {
    if (!tpl.requiresAudit || existingHandlers.has(tpl.handler)) {
      continue;
    }
    const code = makeUniqueCode(tpl.code, existingCodes);
    existingCodes.add(code);
    next.push({
      ...templateToPageAction(tpl, next.length + 1, true),
      code,
    });
  }

  return next.map((item, idx) => ({ ...item, sort: idx + 1 }));
}

/** 生成唯一的合法编码 */
export function makeUniqueCode(base: string, existing: ReadonlySet<string>): string {
  const clean = base || 'field';
  if (!existing.has(clean)) {
    return clean;
  }
  for (let i = 1; i <= 999; i++) {
    const suffix = `_${i}`;
    const candidate = `${clean.slice(0, 30 - suffix.length)}${suffix}`;
    if (!existing.has(candidate)) {
      return candidate;
    }
  }
  return `${clean.slice(0, 24)}_${Date.now().toString(36).slice(-5)}`;
}

/** 创建默认字段（根据中文名称自动建议合法编码） */
export function createDefaultField(
  label = '新字段',
  existingCodes: ReadonlySet<string> = new Set(),
): Field {
  const suggested = suggestFieldCode(label);
  return {
    code: makeUniqueCode(suggested, existingCodes),
    label,
    dataType: 'string',
    length: 100,
    control: 'input',
    required: false,
    unique: false,
    form: { span: 1 },
    list: { show: true, sortable: false },
  };
}

/** 创建默认明细表 */
export function createDefaultDetailTable(
  index: number,
  existingCodes: ReadonlySet<string> = new Set(),
): DetailTable {
  const title = `明细表${index}`;
  const baseCode = index === 1 ? 'items' : `detail_${index}`;
  return {
    code: makeUniqueCode(baseCode, existingCodes),
    title,
    kind: 'edit',
    minRows: 0,
    allowAdd: true,
    allowDelete: true,
    uniqueBy: [],
    blankRow: true,
    fields: [
      {
        code: 'item_name',
        label: '名称',
        dataType: 'string',
        length: 100,
        control: 'input',
        required: true,
        list: { show: true },
      },
    ],
  };
}

/** 创建新建页面的默认配置 */
export function createDefaultPageConfig(): PageConfig {
  return {
    basic: {
      code: '',
      name: '',
      category: 'business',
      storage: 'auto',
      layout: 'single',
      audit: 'none',
      openMode: 'drawer',
      drawer: {
        placement: 'right',
        size: 60,
      },
      description: '',
      showPageSummary: true,
      showTotalSummary: true,
    },
    header: {
      columns: 2,
      groups: [],
      fields: [
        {
          code: 'title',
          label: '名称',
          dataType: 'string',
          length: 100,
          control: 'input',
          required: true,
          form: { span: 1 },
          list: { show: true, quickFilter: true, sortable: true },
        },
      ],
    },
    details: [],
    actions: createDefaultBuiltinActions('none'),
    prints: [],
    rules: [],
    menu: {
      parentId: '0',
      icon: 'TableOutlined',
      sort: 10,
      client: 'Web',
    },
  };
}

/** 将系统字段描述转换为字段配置，若已存在则合并并锁定不可变物理属性 */
function mergeSystemField(
  sysField: SystemFieldDescriptor,
  existing?: Field,
): Field {
  const dataType = sysField.dataType as FieldDataType;
  const control = (sysField.control || 'input') as FieldControlType;

  return {
    ...(existing ?? {}),
    code: sysField.code,
    label: existing?.label || sysField.label,
    dataType,
    ...(sysField.length !== undefined && sysField.length !== null
      ? { length: sysField.length }
      : existing?.length !== undefined
        ? { length: existing.length }
        : {}),
    ...(sysField.precision !== undefined && sysField.precision !== null
      ? { precision: sysField.precision }
      : existing?.precision !== undefined
        ? { precision: existing.precision }
        : {}),
    ...(sysField.scale !== undefined && sysField.scale !== null
      ? { scale: sysField.scale }
      : existing?.scale !== undefined
        ? { scale: existing.scale }
        : {}),
    control: existing?.control && isControlCompatible(dataType, existing.control)
      ? existing.control
      : control,
    required: sysField.required ? true : Boolean(existing?.required ?? false),
    unique: existing?.unique ?? sysField.unique,
    form: {
      span: existing?.form?.span ?? 1,
      ...(existing?.form ?? {}),
      ...(sysField.editable === false && existing?.form?.readonly === undefined
        ? { readonly: true }
        : {}),
    },
    list: {
      show: existing?.list?.show ?? true,
      sortable: existing?.list?.sortable ?? sysField.sortable,
      quickFilter: existing?.list?.quickFilter ?? sysField.filterable,
      ...existing?.list,
    },
  };
}

/** 选定系统数据源后自动带出并合并单头字段、明细表字段及允许的操作 */
export function applySystemSourceToConfig(
  prev: PageConfig,
  source: SystemPageSourceDescriptor,
): PageConfig {
  const nextCategory: PageCategory = VALID_PAGE_CATEGORIES.has(source.category as PageCategory)
    ? (source.category as PageCategory)
    : (prev.basic.category ?? 'business');
  const nextAudit: AuditMode =
    source.auditMode === 'confirmAudit'
      ? 'confirmAudit'
      : source.auditMode === 'none'
        ? 'none'
        : prev.basic.audit === 'confirmAudit'
          ? 'confirmAudit'
          : 'none';

  const sysHeaderMap = new Map(
    (source.headerFields ?? []).map((f) => [f.code.toLowerCase(), f]),
  );
  const existingHeaderMap = new Map(
    prev.header.fields.map((f) => [f.code.toLowerCase(), f]),
  );

  const mergedSysHeaderFields = (source.headerFields ?? []).map((sys) =>
    mergeSystemField(sys, existingHeaderMap.get(sys.code.toLowerCase())),
  );

  const isUntouchedDefaultHeader =
    !prev.basic.systemSource &&
    prev.header.fields.length === 1 &&
    prev.header.fields[0].code === 'title' &&
    prev.header.fields[0].label === '名称';

  const headerExtensionFields = isUntouchedDefaultHeader
    ? []
    : prev.header.fields.filter((f) => !sysHeaderMap.has(f.code.toLowerCase()));

  const existingDetailsMap = new Map(
    prev.details.map((d) => [d.code.toLowerCase(), d]),
  );

  const mergedDetails: DetailTable[] = (source.detailTables ?? []).map((sysDetail) => {
    const existingDetail = existingDetailsMap.get(sysDetail.code.toLowerCase());
    const declaredFields =
      source.detailFieldsByTable?.[sysDetail.code] ?? sysDetail.fields ?? [];
    const sysDetailFieldMap = new Map(
      declaredFields.map((f) => [f.code.toLowerCase(), f]),
    );
    const existingFieldMap = new Map(
      (existingDetail?.fields ?? []).map((f) => [f.code.toLowerCase(), f]),
    );

    const mergedSysFields = declaredFields.map((sys) =>
      mergeSystemField(sys, existingFieldMap.get(sys.code.toLowerCase())),
    );
    const extFields = (existingDetail?.fields ?? []).filter(
      (f) => !sysDetailFieldMap.has(f.code.toLowerCase()),
    );

    return {
      code: sysDetail.code,
      title: existingDetail?.title || sysDetail.title,
      kind: existingDetail?.kind ?? 'edit',
      minRows: existingDetail?.minRows ?? 0,
      allowAdd: existingDetail?.allowAdd ?? true,
      allowDelete: existingDetail?.allowDelete ?? true,
      uniqueBy: existingDetail?.uniqueBy ?? [],
      blankRow: existingDetail?.blankRow ?? true,
      fields: [...mergedSysFields, ...extFields],
    };
  });

  // 根据 systemSource.allowedActions 与通用只读视图动作构建规范操作列表
  const allowedLower = new Set(
    (source.allowedActions ?? []).map((a) => a.toLowerCase()),
  );
  const existingActionByHandler = new Map(
    prev.actions.map((a) => [a.handler.toLowerCase(), a]),
  );

  const nextActions: PageAction[] = [];
  const usedHandlers = new Set<string>();

  for (const tpl of BUILTIN_ACTION_TEMPLATES) {
    const lowerHandler = tpl.handler.toLowerCase();
    const isAllowed =
      allowedLower.has(lowerHandler) || SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS.has(tpl.handler);
    if (!isAllowed) {
      continue;
    }
    const existing = existingActionByHandler.get(lowerHandler);
    usedHandlers.add(lowerHandler);
    nextActions.push(
      existing
        ? { ...existing, enabled: true }
        : templateToPageAction(tpl, nextActions.length + 1, true),
    );
  }

  for (const act of prev.actions) {
    const lowerHandler = act.handler.toLowerCase();
    if (usedHandlers.has(lowerHandler)) {
      continue;
    }
    const isAllowed =
      allowedLower.has(lowerHandler) || SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS.has(act.handler);
    if (isAllowed) {
      usedHandlers.add(lowerHandler);
      nextActions.push({ ...act });
    }
  }

  const normalizedActions = nextActions.map((act, idx) => ({
    ...act,
    sort: idx + 1,
  }));

  const allowedStatusSet = new Set(
    (source.statusFields ?? []).map((s) => s.toLowerCase()),
  );
  const filteredStatusFields = prev.statusFields?.filter((sf) =>
    allowedStatusSet.has(sf.code.toLowerCase()),
  );

  return {
    ...prev,
    basic: {
      ...prev.basic,
      storage: 'system',
      systemSource: source.code,
      category: nextCategory,
      audit: nextAudit,
      layout: mergedDetails.length > 0 ? 'masterDetail' : 'single',
    },
    header: {
      ...prev.header,
      fields: [...mergedSysHeaderFields, ...headerExtensionFields],
    },
    details: mergedDetails,
    actions: normalizedActions,
    ...(filteredStatusFields && filteredStatusFields.length > 0
      ? { statusFields: filteredStatusFields }
      : { statusFields: undefined }),
  };
}

/** 统一规范化页面配置（委托共享 normalizePageConfig 并补齐编辑面板默认值） */
export function normalizePageConfig(
  rawConfig: Partial<PageConfig> | Record<string, unknown> | null | undefined,
  fallbackCode = '',
  fallbackName = '',
): PageConfig {
  if (!rawConfig || typeof rawConfig !== 'object') {
    const base = createDefaultPageConfig();
    base.basic.code = fallbackCode;
    base.basic.name = fallbackName;
    return base;
  }

  const rawObj = rawConfig as Record<string, unknown>;
  const normalized = sharedNormalizePageConfig(rawObj);
  const hasExplicitActions = rawObj.actions !== undefined && rawObj.actions !== null;

  return {
    ...normalized,
    basic: {
      ...normalized.basic,
      code: normalized.basic.code || fallbackCode,
      name: normalized.basic.name || fallbackName,
      drawer: normalized.basic.drawer
        ? {
            placement: normalized.basic.drawer.placement ?? 'right',
            size: normalized.basic.drawer.size ?? 60,
          }
        : { placement: 'right', size: 60 },
      description: normalized.basic.description ?? '',
      showPageSummary: normalized.basic.showPageSummary ?? true,
      showTotalSummary: normalized.basic.showTotalSummary ?? true,
    },
    header: {
      ...normalized.header,
      groups: normalized.header.groups ?? [],
    },
    actions: hasExplicitActions
      ? normalized.actions.map((act, idx) => ({
          ...act,
          sort: typeof act.sort === 'number' && act.sort > 0 ? act.sort : idx + 1,
          enabled: act.enabled !== false,
        }))
      : createDefaultBuiltinActions(normalized.basic.audit),
  };
}

/** 从 PageDto 解析草稿配置 */
export function parseDraftConfig(page: PageDto): PageConfig {
  const dtoWithConfig = page as PageDto & { config?: Partial<PageConfig> | null };
  let parsedConfig: PageConfig;

  if (dtoWithConfig.config && typeof dtoWithConfig.config === 'object') {
    parsedConfig = normalizePageConfig(dtoWithConfig.config, page.code, page.name);
  } else if (page.draftJson) {
    try {
      const parsed = JSON.parse(page.draftJson) as Record<string, unknown>;
      parsedConfig = normalizePageConfig(parsed, page.code, page.name);
    } catch {
      parsedConfig = normalizePageConfig(null, page.code, page.name);
    }
  } else {
    parsedConfig = normalizePageConfig(null, page.code, page.name);
  }

  return {
    ...parsedConfig,
    basic: {
      ...parsedConfig.basic,
      category: parsedConfig.basic.category ?? page.category ?? 'business',
      storage: parsedConfig.basic.storage ?? page.storage ?? 'auto',
      ...(parsedConfig.basic.systemSource || page.systemSource
        ? { systemSource: parsedConfig.basic.systemSource ?? page.systemSource ?? undefined }
        : {}),
    },
  };
}

/** 判断控件与数据类型是否兼容 */
export function isControlCompatible(
  dataType: FieldDataType,
  control: FieldControlType,
): boolean {
  const allowed = CONTROL_DATATYPE_COMPATIBILITY[dataType];
  return Boolean(allowed && allowed.has(control));
}

/** 计算发布后自动生成的菜单与按钮权限标识列表 */
export function buildPreviewPermissionCodes(
  config: PageConfig,
): Array<{ code: string; label: string }> {
  const pageCode = config.basic.code?.trim() || '{code}';

  const list: Array<{ code: string; label: string }> =
    BUILTIN_PERMISSION_ACTIONS.map((action) => ({
      code: `lc:${pageCode}:${action.code}`,
      label: action.name,
    }));

  for (const act of config.actions) {
    if (act.enabled !== false && act.standalone && act.code?.trim()) {
      list.push({
        code: `lc:${pageCode}:action:${act.code.trim()}`,
        label: `${act.label?.trim() || act.code.trim()}（独立权限）`,
      });
    }
  }

  return list;
}
