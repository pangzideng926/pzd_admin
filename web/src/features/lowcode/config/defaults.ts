import {
  CONTROL_DATATYPE_COMPATIBILITY,
  suggestFieldCode,
  type DetailTable,
  type Field,
  type FieldControlType,
  type FieldDataType,
  type PageConfig,
  type PageDto,
} from '@/shared/lowcode';

/** 全部 15 种字段控件类型及中文标签与默认物理数据类型 */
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
    minRows: 0,
    allowAdd: true,
    allowDelete: true,
    uniqueBy: [],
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
    actions: {
      builtin: {
        add: true,
        edit: true,
        delete: true,
        export: true,
        import: true,
        print: true,
        confirm: false,
        audit: false,
      },
      custom: [],
    },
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

/** 规范化解析页面配置 JSON，补全缺失子节点 */
export function normalizePageConfig(
  rawConfig: Partial<PageConfig> | null | undefined,
  fallbackCode = '',
  fallbackName = '',
): PageConfig {
  const base = createDefaultPageConfig();
  if (!rawConfig || typeof rawConfig !== 'object') {
    base.basic.code = fallbackCode;
    base.basic.name = fallbackName;
    return base;
  }

  return {
    basic: {
      code: rawConfig.basic?.code ?? fallbackCode,
      name: rawConfig.basic?.name ?? fallbackName,
      layout: rawConfig.basic?.layout === 'masterDetail' ? 'masterDetail' : 'single',
      audit: rawConfig.basic?.audit === 'confirmAudit' ? 'confirmAudit' : 'none',
      openMode: rawConfig.basic?.openMode === 'tab' ? 'tab' : 'drawer',
      drawer: rawConfig.basic?.drawer
        ? {
            placement: rawConfig.basic.drawer.placement ?? 'right',
            size: rawConfig.basic.drawer.size ?? 60,
          }
        : { placement: 'right', size: 60 },
      description: rawConfig.basic?.description ?? '',
      showPageSummary: rawConfig.basic?.showPageSummary ?? true,
      showTotalSummary: rawConfig.basic?.showTotalSummary ?? true,
    },
    header: {
      columns:
        rawConfig.header?.columns === 1 ||
        rawConfig.header?.columns === 2 ||
        rawConfig.header?.columns === 3 ||
        rawConfig.header?.columns === 4
          ? rawConfig.header.columns
          : 2,
      groups: Array.isArray(rawConfig.header?.groups) ? rawConfig.header.groups : [],
      fields: Array.isArray(rawConfig.header?.fields) ? rawConfig.header.fields : [],
    },
    details: Array.isArray(rawConfig.details) ? rawConfig.details : [],
    actions: {
      builtin: {
        add: rawConfig.actions?.builtin?.add ?? true,
        edit: rawConfig.actions?.builtin?.edit ?? true,
        delete: rawConfig.actions?.builtin?.delete ?? true,
        export: rawConfig.actions?.builtin?.export ?? true,
        import: rawConfig.actions?.builtin?.import ?? true,
        print: rawConfig.actions?.builtin?.print ?? true,
        confirm: rawConfig.actions?.builtin?.confirm ?? false,
        audit: rawConfig.actions?.builtin?.audit ?? false,
      },
      custom: Array.isArray(rawConfig.actions?.custom) ? rawConfig.actions.custom : [],
    },
    prints: Array.isArray(rawConfig.prints) ? rawConfig.prints : [],
    rules: Array.isArray(rawConfig.rules) ? rawConfig.rules : [],
    menu: {
      parentId: rawConfig.menu?.parentId ?? '0',
      icon: rawConfig.menu?.icon ?? 'TableOutlined',
      sort: typeof rawConfig.menu?.sort === 'number' ? rawConfig.menu.sort : 10,
      client:
        rawConfig.menu?.client === 'Mobile' || rawConfig.menu?.client === 'All'
          ? rawConfig.menu.client
          : 'Web',
    },
  };
}

/** 从 PageDto 解析草稿配置 */
export function parseDraftConfig(page: PageDto): PageConfig {
  const dtoWithConfig = page as PageDto & { config?: Partial<PageConfig> | null };
  if (dtoWithConfig.config && typeof dtoWithConfig.config === 'object') {
    return normalizePageConfig(dtoWithConfig.config, page.code, page.name);
  }
  if (page.draftJson) {
    try {
      const parsed = JSON.parse(page.draftJson) as Partial<PageConfig>;
      return normalizePageConfig(parsed, page.code, page.name);
    } catch {
      // 解析失败时使用默认配置回退
    }
  }
  return normalizePageConfig(null, page.code, page.name);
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
  const auditEnabled = config.basic.audit === 'confirmAudit';
  const builtin = config.actions.builtin;

  const list: Array<{ code: string; label: string }> = [
    { code: `lc:${pageCode}:view`, label: '查看列表与详情' },
  ];

  if (builtin.add) list.push({ code: `lc:${pageCode}:add`, label: '新增' });
  if (builtin.edit) list.push({ code: `lc:${pageCode}:edit`, label: '编辑' });
  if (builtin.delete) list.push({ code: `lc:${pageCode}:delete`, label: '删除' });
  if (builtin.export) list.push({ code: `lc:${pageCode}:export`, label: '导出' });
  if (builtin.import !== false) list.push({ code: `lc:${pageCode}:import`, label: '导入' });
  if (builtin.print) list.push({ code: `lc:${pageCode}:print`, label: '打印' });
  if (auditEnabled && builtin.confirm) {
    list.push({ code: `lc:${pageCode}:confirm`, label: '确认' });
  }
  if (auditEnabled && builtin.audit) {
    list.push({ code: `lc:${pageCode}:audit`, label: '审核' });
  }

  for (const custom of config.actions.custom) {
    if (custom.code?.trim()) {
      list.push({
        code: `lc:${pageCode}:action:${custom.code.trim()}`,
        label: custom.label?.trim() || custom.code.trim(),
      });
    }
  }

  return list;
}
