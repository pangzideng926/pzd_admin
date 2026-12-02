import {
  CONTROL_DATATYPE_COMPATIBILITY,
  CUSTOM_ACTION_HANDLER_REGEX,
  DETAIL_SYSTEM_COLUMN_NAMES,
  FIELD_SLOT_REGEX,
  HEADER_SYSTEM_COLUMN_NAMES,
  KNOWN_BUILTIN_ACTION_HANDLERS,
  PAGE_CODE_REGEX,
  RESERVED_PAGE_COLUMN_NAMES,
  SELECTION_CONTROLS,
  STANDARD_PERMISSION_ACTIONS,
  SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS,
  VALID_ACTION_SCOPES,
  VALID_DETAIL_KINDS,
  VALID_LINKED_DIRECTIONS,
  VALID_LINKED_STATUSES,
  VALID_PAGE_CATEGORIES,
  VALID_PAGE_STORAGE_MODES,
  VALID_RULE_LEVELS,
  VALID_RULE_STAGES,
  VALID_RULE_TYPES,
  convertLegacyActionsToPageActions,
  type DataSourceRef,
  type DetailTable,
  type Field,
  type PageAction,
  type PageActionsConfig,
  type PageBasicConfig,
  type PageConfig,
  type PageValidationError,
  type Rule,
  type StatusField,
  type SystemFieldDescriptor,
  type SystemPageSourceDescriptor,
} from './pageConfigTypes';
import {
  detectRuleCycles,
  extractTypedVarRefsFromLogic,
  type LogicVarRef,
} from './rules';

function isBlank(value: unknown): boolean {
  return typeof value !== 'string' || value.trim().length === 0;
}

function isValidCode(code: unknown): code is string {
  return typeof code === 'string' && PAGE_CODE_REGEX.test(code);
}

function isReservedColumnName(code: unknown): boolean {
  return typeof code === 'string' && RESERVED_PAGE_COLUMN_NAMES.has(code.toLowerCase());
}

/**
 * 解析字段对应的物理列名：扩展字段固定加上 `ext_` 前缀（若已带 `ext_` 前缀则不重复拼接）
 */
export function toPhysicalColumnName(code: string, isExtension: boolean): string {
  const trimmed = code?.trim() ?? '';
  if (!isExtension || trimmed.length === 0) {
    return trimmed;
  }
  return trimmed.toLowerCase().startsWith('ext_') ? trimmed : `ext_${trimmed}`;
}

function hasValidDataSource(source: DataSourceRef | undefined | null): boolean {
  if (!source || typeof source !== 'object') {
    return false;
  }
  const raw = source as unknown as Record<string, unknown>;
  const type = typeof raw.type === 'string' ? raw.type : '';
  switch (type) {
    case 'dict':
      return typeof raw.dictCode === 'string' && raw.dictCode.trim().length > 0;
    case 'options':
      return Array.isArray(raw.options) && raw.options.length > 0;
    case 'page':
      return (
        typeof raw.pageCode === 'string' &&
        raw.pageCode.trim().length > 0 &&
        typeof raw.valueField === 'string' &&
        raw.valueField.trim().length > 0 &&
        typeof raw.labelField === 'string' &&
        raw.labelField.trim().length > 0
      );
    case 'entity':
      return raw.entity === 'user' || raw.entity === 'org' || raw.entity === 'post';
    case 'sql':
      return typeof raw.datasourceCode === 'string' && raw.datasourceCode.trim().length > 0;
    case '':
      return (
        (typeof raw.dictCode === 'string' && raw.dictCode.trim().length > 0) ||
        (Array.isArray(raw.options) && raw.options.length > 0) ||
        (typeof raw.pageCode === 'string' && raw.pageCode.trim().length > 0) ||
        (typeof raw.entity === 'string' && raw.entity.trim().length > 0) ||
        (typeof raw.datasourceCode === 'string' && raw.datasourceCode.trim().length > 0)
      );
    default:
      return false;
  }
}

function validateFields(
  basePath: string,
  fields: Field[],
  errors: PageValidationError[],
): Map<string, Field> {
  const seenFields = new Map<string, Field>();

  for (let i = 0; i < fields.length; i++) {
    const field = fields[i];
    const prefix = `${basePath}[${i}]`;
    const code = field?.code ?? '';
    const fieldLabel = field?.label || code || prefix;

    if (!isValidCode(code)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `${prefix}.code`,
        message: `字段编码 "${code}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else {
      if (isReservedColumnName(code)) {
        errors.push({
          code: 'RESERVED_COLUMN',
          path: `${prefix}.code`,
          message: `字段编码 "${code}" 为系统保留字段名，不可使用`,
        });
      }
      const lower = code.toLowerCase();
      if (seenFields.has(lower)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `${prefix}.code`,
          message: `同表内字段编码 "${code}" 重复`,
        });
      } else {
        seenFields.set(lower, field);
      }
    }

    if (isBlank(field?.label)) {
      errors.push({
        code: 'REQUIRED_VALUE',
        path: `${prefix}.label`,
        message: '字段标签不能为空',
      });
    }

    if (!isBlank(field?.slot) && !FIELD_SLOT_REGEX.test(field.slot!.trim())) {
      errors.push({
        code: 'INVALID_SLOT',
        path: `${prefix}.slot`,
        message: `字段数量槽 "${field.slot}" 格式无效，仅允许字母、数字或下划线（1-30位）`,
      });
    }

    const allowedControls = CONTROL_DATATYPE_COMPATIBILITY[field?.dataType];
    if (!allowedControls) {
      errors.push({
        code: 'CONTROL_DATATYPE_MISMATCH',
        path: `${prefix}.dataType`,
        message: `不支持的数据类型 "${String(field?.dataType ?? '')}"`,
      });
      continue;
    }

    if (isBlank(field?.control) || !allowedControls.has(field.control)) {
      errors.push({
        code: 'CONTROL_DATATYPE_MISMATCH',
        path: `${prefix}.control`,
        message: `字段 "${fieldLabel}" 的控件 "${String(field?.control ?? '')}" 与数据类型 "${String(field.dataType)}" 不兼容`,
      });
    }

    if (SELECTION_CONTROLS.has(field.control) && !hasValidDataSource(field.source)) {
      errors.push({
        code: 'MISSING_SOURCE',
        path: `${prefix}.source`,
        message: `选择类控件字段 "${fieldLabel}" 必须配置有效数据源`,
      });
    }

    if (field.dataType === 'string') {
      const length = field.length ?? 200;
      if (!Number.isInteger(length) || length < 1 || length > 4000) {
        errors.push({
          code: 'INVALID_LENGTH',
          path: `${prefix}.length`,
          message: `字符串字段 "${fieldLabel}" 长度必须在 1 到 4000 之间`,
        });
      }
    } else if (field.dataType === 'decimal') {
      const { precision, scale } = field;
      if (precision !== undefined && precision !== null) {
        if (!Number.isInteger(precision) || precision < 1 || precision > 38) {
          errors.push({
            code: 'INVALID_DECIMAL',
            path: `${prefix}.precision`,
            message: `小数类型字段 "${fieldLabel}" 精度 (precision) 必须在 1 到 38 之间`,
          });
        }
      }
      if (scale !== undefined && scale !== null) {
        const effectivePrecision =
          precision !== undefined &&
          precision !== null &&
          Number.isInteger(precision) &&
          precision >= 1 &&
          precision <= 38
            ? precision
            : 18;
        if (!Number.isInteger(scale) || scale < 0 || scale > effectivePrecision) {
          errors.push({
            code: 'INVALID_DECIMAL',
            path: `${prefix}.scale`,
            message: `小数类型字段 "${fieldLabel}" 小数位 (scale) 必须在 0 到 ${effectivePrecision} 之间`,
          });
        }
      }
    }
  }

  return seenFields;
}

function validateStatusFields(
  statusFields: StatusField[] | undefined,
  headerFieldMap: Map<string, Field>,
  errors: PageValidationError[],
): Set<string> {
  const seenStatusCodes = new Set<string>();
  if (!Array.isArray(statusFields) || statusFields.length === 0) {
    return seenStatusCodes;
  }

  for (let i = 0; i < statusFields.length; i++) {
    const sf = statusFields[i];
    const prefix = `statusFields[${i}]`;

    if (!isValidCode(sf?.code)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `${prefix}.code`,
        message: `业务状态编码 "${sf?.code ?? ''}" 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30`,
      });
    } else {
      if (isReservedColumnName(sf.code)) {
        errors.push({
          code: 'RESERVED_COLUMN',
          path: `${prefix}.code`,
          message: `业务状态编码 "${sf.code}" 为系统保留字段名，不允许使用`,
        });
      }
      const lower = sf.code.toLowerCase();
      if (headerFieldMap.has(lower) || seenStatusCodes.has(lower)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `${prefix}.code`,
          message: `业务状态编码 "${sf.code}" 与单头字段或已有状态重复`,
        });
      } else {
        seenStatusCodes.add(lower);
      }
    }

    if (isBlank(sf?.label)) {
      errors.push({
        code: 'REQUIRED_VALUE',
        path: `${prefix}.label`,
        message: '业务状态名称不能为空',
      });
    }

    const valueCodes = new Set<string>();
    const values = Array.isArray(sf?.values) ? sf.values : [];
    if (values.length === 0) {
      errors.push({
        code: 'REQUIRED_VALUE',
        path: `${prefix}.values`,
        message: '业务状态至少需要配置一个枚举值',
      });
    } else {
      for (let vIdx = 0; vIdx < values.length; vIdx++) {
        const val = values[vIdx];
        const valPath = `${prefix}.values[${vIdx}]`;
        if (isBlank(val?.code)) {
          errors.push({
            code: 'REQUIRED_VALUE',
            path: `${valPath}.code`,
            message: '状态值编码不能为空',
          });
        } else if (valueCodes.has(val.code)) {
          errors.push({
            code: 'DUPLICATE_CODE',
            path: `${valPath}.code`,
            message: `业务状态 "${sf?.code ?? ''}" 的状态值 "${val.code}" 重复`,
          });
        } else {
          valueCodes.add(val.code);
        }
      }
    }

    if (isBlank(sf?.initial) || !valueCodes.has(sf.initial)) {
      errors.push({
        code: 'INVALID_STATUS_INITIAL',
        path: `${prefix}.initial`,
        message: `业务状态 "${sf?.code ?? ''}" 的初始值 "${sf?.initial ?? ''}" 必须存在于 values 中`,
      });
    }

    const transitions = Array.isArray(sf?.transitions) ? sf.transitions : [];
    for (let tIdx = 0; tIdx < transitions.length; tIdx++) {
      const tr = transitions[tIdx];
      const trPath = `${prefix}.transitions[${tIdx}]`;

      if (
        !Array.isArray(tr?.from) ||
        tr.from.length === 0 ||
        tr.from.some((f) => isBlank(f) || !valueCodes.has(f))
      ) {
        errors.push({
          code: 'INVALID_STATUS_TRANSITION',
          path: `${trPath}.from`,
          message: `业务状态 "${sf?.code ?? ''}" 的流转源状态必须存在于 values 中`,
        });
      }

      if (isBlank(tr?.to) || !valueCodes.has(tr.to)) {
        errors.push({
          code: 'INVALID_STATUS_TRANSITION',
          path: `${trPath}.to`,
          message: `业务状态 "${sf?.code ?? ''}" 的流转目标状态 "${tr?.to ?? ''}" 必须存在于 values 中`,
        });
      }

      const hasAction = !isBlank(tr?.by?.action);
      const hasWhen = tr?.by?.when !== undefined && tr?.by?.when !== null;
      if (!hasAction && !hasWhen) {
        errors.push({
          code: 'INVALID_STATUS_TRANSITION',
          path: `${trPath}.by`,
          message: `业务状态 "${sf?.code ?? ''}" 的流转触发条件必须包含 action 或 when`,
        });
      }
    }
  }

  return seenStatusCodes;
}

function isValidActionHandler(handler: unknown): boolean {
  if (typeof handler !== 'string' || handler.trim().length === 0) {
    return false;
  }

  const trimmed = handler.trim();
  if (KNOWN_BUILTIN_ACTION_HANDLERS.has(trimmed)) {
    return true;
  }

  if (trimmed === 'openPage' || trimmed === 'convert') {
    return true;
  }

  if (trimmed.startsWith('builtin.')) {
    return false;
  }

  if (trimmed.startsWith('plugin.')) {
    const suffix = trimmed.slice('plugin.'.length);
    return suffix.trim().length > 0 && CUSTOM_ACTION_HANDLER_REGEX.test(suffix);
  }

  return CUSTOM_ACTION_HANDLER_REGEX.test(trimmed);
}

function validateActions(
  actions: PageAction[],
  errors: PageValidationError[],
): void {
  if (actions.length === 0) {
    return;
  }

  const actionCodes = new Set<string>();
  for (let i = 0; i < actions.length; i++) {
    const action = actions[i];
    const path = `actions[${i}]`;

    if (!isValidCode(action?.code)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `${path}.code`,
        message: `操作编码 "${action?.code ?? ''}" 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30`,
      });
    } else {
      const lower = action.code.toLowerCase();
      if (actionCodes.has(lower)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `${path}.code`,
          message: `操作编码 "${action.code}" 重复`,
        });
      } else {
        actionCodes.add(lower);
      }
    }

    if (isBlank(action?.scope) || !VALID_ACTION_SCOPES.has(action.scope)) {
      errors.push({
        code: 'INVALID_ENUM',
        path: `${path}.scope`,
        message: `操作作用范围 "${String(action?.scope ?? '')}" 必须为 toolbar、row、batch 或 detailToolbar`,
      });
    }

    if (
      !isBlank(action?.permission) &&
      !STANDARD_PERMISSION_ACTIONS.has(action.permission!.trim() as never)
    ) {
      errors.push({
        code: 'INVALID_ENUM',
        path: `${path}.permission`,
        message: `操作权限动作 "${action.permission}" 必须是标准 9 权限动作之一`,
      });
    }

    if (!isValidActionHandler(action?.handler)) {
      errors.push({
        code: 'INVALID_ACTION_HANDLER',
        path: `${path}.handler`,
        message: `操作处理器 "${String(action?.handler ?? '')}" 不合法`,
      });
    }
  }
}

function isKnownDetailField(
  detailCode: string,
  fieldCode: string,
  detailFieldMap: Map<string, Map<string, Field>>,
): boolean {
  const detailFields = detailFieldMap.get(detailCode.toLowerCase());
  if (!detailFields) {
    return false;
  }
  return (
    detailFields.has(fieldCode.toLowerCase()) || DETAIL_SYSTEM_COLUMN_NAMES.has(fieldCode)
  );
}

function isKnownLogicRef(
  refItem: LogicVarRef,
  isHeaderScope: boolean,
  detailScopeCode: string | null,
  scopedDetailFields: Map<string, Field> | undefined,
  headerFieldMap: Map<string, Field>,
  statusFieldCodes: Set<string>,
  detailFieldMap: Map<string, Map<string, Field>>,
): boolean {
  const { ref: varRef, kind } = refItem;
  const parts = varRef.split('.').filter(Boolean);
  if (parts.length === 0) {
    return true;
  }

  if (kind === 'sum') {
    if (parts.length === 2) {
      return isKnownDetailField(parts[0], parts[1], detailFieldMap);
    }
    if (parts.length === 3 && parts[0] === 'details') {
      return isKnownDetailField(parts[1], parts[2], detailFieldMap);
    }
    return false;
  }

  if (kind === 'count') {
    if (parts.length === 2 && parts[0] === 'details') {
      return detailFieldMap.has(parts[1].toLowerCase());
    }
    return parts.length === 1 && detailFieldMap.has(parts[0].toLowerCase());
  }

  const prefix = parts[0];

  if (prefix === 'header' || prefix === 'head') {
    return (
      parts.length === 2 &&
      (headerFieldMap.has(parts[1].toLowerCase()) ||
        statusFieldCodes.has(parts[1].toLowerCase()) ||
        HEADER_SYSTEM_COLUMN_NAMES.has(parts[1]))
    );
  }

  if (prefix === 'line') {
    return (
      detailScopeCode !== null &&
      parts.length === 2 &&
      ((scopedDetailFields !== undefined && scopedDetailFields.has(parts[1].toLowerCase())) ||
        DETAIL_SYSTEM_COLUMN_NAMES.has(parts[1]))
    );
  }

  if (prefix === 'details') {
    if (parts.length === 2) {
      return detailFieldMap.has(parts[1].toLowerCase());
    }
    if (parts.length === 3) {
      return isKnownDetailField(parts[1], parts[2], detailFieldMap);
    }
    return false;
  }

  if (prefix === 'ref') {
    if (parts.length < 3) {
      return false;
    }
    const refFieldCode = parts[1].toLowerCase();
    let refField: Field | undefined;
    if (isHeaderScope) {
      refField = headerFieldMap.get(refFieldCode);
    } else if (detailScopeCode !== null) {
      refField = scopedDetailFields?.get(refFieldCode) ?? headerFieldMap.get(refFieldCode);
    }
    return refField !== undefined && hasValidDataSource(refField.source);
  }

  if (prefix === 'param') {
    return parts.length >= 2;
  }

  if (prefix === 'user') {
    return parts.length >= 2;
  }

  if (prefix === 'today') {
    return parts.length === 1;
  }

  if (parts.length === 2 && detailFieldMap.has(prefix.toLowerCase())) {
    return isKnownDetailField(prefix, parts[1], detailFieldMap);
  }

  if (parts.length === 1) {
    const lower = prefix.toLowerCase();
    if (isHeaderScope) {
      return (
        HEADER_SYSTEM_COLUMN_NAMES.has(prefix) ||
        headerFieldMap.has(lower) ||
        statusFieldCodes.has(lower) ||
        detailFieldMap.has(lower)
      );
    }
    if (detailScopeCode !== null) {
      return (
        DETAIL_SYSTEM_COLUMN_NAMES.has(prefix) ||
        (scopedDetailFields !== undefined && scopedDetailFields.has(lower))
      );
    }
  }

  return false;
}

function validateRules(
  rules: Rule[],
  headerFieldMap: Map<string, Field>,
  statusFieldCodes: Set<string>,
  detailFieldMap: Map<string, Map<string, Field>>,
  errors: PageValidationError[],
): void {
  for (let index = 0; index < rules.length; index++) {
    const rule = rules[index];
    const prefix = `rules[${index}]`;

    if (isBlank(rule?.type) || !VALID_RULE_TYPES.has(rule.type)) {
      errors.push({
        code: 'INVALID_ENUM',
        path: `${prefix}.type`,
        message: `规则 "${rule?.id ?? ''}" 的类型 "${String(rule?.type ?? '')}" 必须为 compute、validate 或 requireLinked`,
      });
    }

    if (!isBlank(rule?.level) && !VALID_RULE_LEVELS.has(rule.level!)) {
      errors.push({
        code: 'INVALID_ENUM',
        path: `${prefix}.level`,
        message: `规则 "${rule?.id ?? ''}" 的校验级别 "${rule.level}" 必须为 error 或 warn`,
      });
    }

    if (Array.isArray(rule?.stages)) {
      for (let sIdx = 0; sIdx < rule.stages.length; sIdx++) {
        const stage = rule.stages[sIdx];
        if (isBlank(stage) || !VALID_RULE_STAGES.has(stage)) {
          errors.push({
            code: 'INVALID_ENUM',
            path: `${prefix}.stages[${sIdx}]`,
            message: `规则 "${rule?.id ?? ''}" 的生效阶段 "${String(stage ?? '')}" 无效`,
          });
        }
      }
    }

    const isHeaderScope = rule?.scope === undefined || rule?.scope === null || rule.scope === 'header';
    const detailScopeCode =
      !isHeaderScope && typeof rule.scope === 'object' && typeof rule.scope.detail === 'string'
        ? rule.scope.detail
        : null;

    let scopedDetailFields: Map<string, Field> | undefined;
    let invalidScope =
      rule?.scope !== undefined && rule?.scope !== null && !isHeaderScope && detailScopeCode === null;

    if (detailScopeCode !== null) {
      scopedDetailFields = detailFieldMap.get(detailScopeCode.toLowerCase());
      if (!scopedDetailFields) {
        invalidScope = true;
      }
    }

    if (invalidScope) {
      errors.push({
        code: 'UNKNOWN_FIELD_REF',
        path: `${prefix}.scope`,
        message: `规则引用的明细表 "${detailScopeCode ?? ''}" 不存在`,
      });
    }

    const existsInCurrentScope = (fieldCode: string): boolean => {
      if (invalidScope) {
        return false;
      }
      const lower = fieldCode.toLowerCase();
      if (isHeaderScope) {
        return headerFieldMap.has(lower) || statusFieldCodes.has(lower);
      }
      return scopedDetailFields !== undefined && scopedDetailFields.has(lower);
    };

    if (rule?.type === 'compute') {
      if (isBlank(rule.target) || !existsInCurrentScope(rule.target!)) {
        errors.push({
          code: 'INVALID_RULE_TARGET',
          path: `${prefix}.target`,
          message: `计算规则 "${rule?.id ?? ''}" 的目标字段 "${rule?.target ?? ''}" 在当前作用域中不存在`,
        });
      }
    } else {
      if (!isBlank(rule?.target) && !existsInCurrentScope(rule.target!)) {
        errors.push({
          code: 'INVALID_RULE_TARGET',
          path: `${prefix}.target`,
          message: `规则 "${rule?.id ?? ''}" 的目标字段 "${rule.target}" 在当前作用域中不存在`,
        });
      }

      if (!isBlank(rule?.field) && !existsInCurrentScope(rule.field!)) {
        errors.push({
          code: 'INVALID_RULE_TARGET',
          path: `${prefix}.field`,
          message: `规则 "${rule?.id ?? ''}" 指定的字段 "${rule.field}" 在当前作用域中不存在`,
        });
      }
    }

    if (rule?.type === 'requireLinked') {
      if (!rule.linked || isBlank(rule.linked.page)) {
        errors.push({
          code: 'INVALID_REQUIRE_LINKED',
          path: `${prefix}.linked.page`,
          message: `关联单据规则 "${rule.id}" 必须配置有效的 linked.page`,
        });
      } else if (!isValidCode(rule.linked.page)) {
        errors.push({
          code: 'INVALID_CODE',
          path: `${prefix}.linked.page`,
          message: `关联单据规则 "${rule.id}" 的 linked.page "${rule.linked.page}" 格式无效`,
        });
      }

      if (rule.linked) {
        if (isBlank(rule.linked.status) || !VALID_LINKED_STATUSES.has(rule.linked.status)) {
          errors.push({
            code: 'INVALID_ENUM',
            path: `${prefix}.linked.status`,
            message: `关联单据规则 "${rule.id}" 的 linked.status 必须为 confirmed 或 audited`,
          });
        }
        if (
          isBlank(rule.linked.direction) ||
          !VALID_LINKED_DIRECTIONS.has(rule.linked.direction)
        ) {
          errors.push({
            code: 'INVALID_ENUM',
            path: `${prefix}.linked.direction`,
            message: `关联单据规则 "${rule.id}" 的 linked.direction 必须为 up 或 down`,
          });
        }
      }
    }

    if (!invalidScope && rule?.logic !== undefined && rule.logic !== null) {
      const varRefs = extractTypedVarRefsFromLogic(rule.logic);
      for (const refItem of varRefs) {
        if (
          !isKnownLogicRef(
            refItem,
            isHeaderScope,
            detailScopeCode,
            scopedDetailFields,
            headerFieldMap,
            statusFieldCodes,
            detailFieldMap,
          )
        ) {
          errors.push({
            code: 'UNKNOWN_FIELD_REF',
            path: `${prefix}.logic`,
            message: `规则表达式引用了不存在或未配置数据源的字段 "${refItem.ref}"`,
          });
        }
      }
    }
  }

  const cycles = detectRuleCycles(rules);
  for (const cycle of cycles) {
    errors.push({
      code: 'CIRCULAR_RULE_DEPENDENCY',
      path: 'rules',
      message: `计算规则存在循环依赖：${cycle.join(' -> ')}`,
    });
  }
}

function validateSystemFieldConstraint(
  path: string,
  field: Field,
  sysField: SystemFieldDescriptor,
  errors: PageValidationError[],
): void {
  if (field.dataType !== sysField.dataType) {
    errors.push({
      code: 'SYSTEM_FIELD_IMMUTABLE',
      path: `${path}.dataType`,
      message: `系统字段 "${field.code}" 的数据类型必须保持为 "${sysField.dataType}"`,
    });
  }

  if (sysField.dataType === 'string') {
    const expectedLen = sysField.length ?? 200;
    if (field.length !== undefined && field.length !== null && field.length !== expectedLen) {
      errors.push({
        code: 'SYSTEM_FIELD_IMMUTABLE',
        path: `${path}.length`,
        message: `系统字段 "${field.code}" 的长度必须保持为 ${expectedLen}`,
      });
    }
  } else if (
    field.length !== undefined &&
    field.length !== null &&
    sysField.length !== undefined &&
    sysField.length !== null &&
    field.length !== sysField.length
  ) {
    errors.push({
      code: 'SYSTEM_FIELD_IMMUTABLE',
      path: `${path}.length`,
      message: `系统字段 "${field.code}" 的长度必须保持为 ${sysField.length}`,
    });
  }

  if (sysField.dataType === 'decimal') {
    const expectedPrecision = sysField.precision ?? 18;
    const expectedScale = sysField.scale ?? 2;
    if (
      field.precision !== undefined &&
      field.precision !== null &&
      field.precision !== expectedPrecision
    ) {
      errors.push({
        code: 'SYSTEM_FIELD_IMMUTABLE',
        path: `${path}.precision`,
        message: `系统字段 "${field.code}" 的精度 precision 必须保持为 ${expectedPrecision}`,
      });
    }
    if (field.scale !== undefined && field.scale !== null && field.scale !== expectedScale) {
      errors.push({
        code: 'SYSTEM_FIELD_IMMUTABLE',
        path: `${path}.scale`,
        message: `系统字段 "${field.code}" 的小数位 scale 必须保持为 ${expectedScale}`,
      });
    }
  }

  if (sysField.required && !field.required) {
    errors.push({
      code: 'SYSTEM_FIELD_IMMUTABLE',
      path: `${path}.required`,
      message: `系统必填字段 "${field.code}" 不允许修改为非必填`,
    });
  }
}

/**
 * 校验低代码页面配置模型的合法性（纯函数，前后端规则 100% 对齐）
 * 支持新版 `PageAction[]` 与旧版 `{ builtin, custom }` 输入
 */
export function validateConfig(config: PageConfig): PageValidationError[] {
  const errors: PageValidationError[] = [];

  if (!config || !config.basic) {
    errors.push({
      code: 'INVALID_CODE',
      path: 'basic.code',
      message: '页面基本信息配置不能为空',
    });
    return errors;
  }

  const basic: PageBasicConfig = config.basic;

  // 1. 基本信息校验
  if (!isValidCode(basic.code)) {
    errors.push({
      code: 'INVALID_CODE',
      path: 'basic.code',
      message: `页面编码 "${basic.code ?? ''}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
    });
  }

  if (isBlank(basic.name)) {
    errors.push({
      code: 'REQUIRED_VALUE',
      path: 'basic.name',
      message: '页面名称不能为空',
    });
  }

  const category = isBlank(basic.category) ? 'business' : basic.category!;
  if (!VALID_PAGE_CATEGORIES.has(category)) {
    errors.push({
      code: 'INVALID_ENUM',
      path: 'basic.category',
      message: '单据身份 category 必须为 master、source、business 或 quality',
    });
  }

  const storage = isBlank(basic.storage) ? 'auto' : basic.storage!;
  if (!VALID_PAGE_STORAGE_MODES.has(storage)) {
    errors.push({
      code: 'INVALID_ENUM',
      path: 'basic.storage',
      message: '存储方式 storage 必须为 auto 或 system',
    });
  }

  if (storage === 'system' && isBlank(basic.systemSource)) {
    errors.push({
      code: 'MISSING_SYSTEM_SOURCE',
      path: 'basic.systemSource',
      message: '存储方式为 system 时必须指定 systemSource',
    });
  }

  if (basic.layout !== 'single' && basic.layout !== 'masterDetail') {
    errors.push({
      code: 'INVALID_ENUM',
      path: 'basic.layout',
      message: '页面布局必须为 single 或 masterDetail',
    });
  }

  if (basic.audit !== 'none' && basic.audit !== 'confirmAudit') {
    errors.push({
      code: 'INVALID_ENUM',
      path: 'basic.audit',
      message: '审核模式必须为 none 或 confirmAudit',
    });
  }

  if (basic.openMode !== 'drawer' && basic.openMode !== 'tab') {
    errors.push({
      code: 'INVALID_ENUM',
      path: 'basic.openMode',
      message: '打开方式必须为 drawer 或 tab',
    });
  }

  if (basic.drawer !== undefined && basic.drawer !== null) {
    const size = basic.drawer.size;
    if (typeof size !== 'number' || !Number.isFinite(size) || size < 10 || size > 100) {
      errors.push({
        code: 'INVALID_DRAWER_SIZE',
        path: 'basic.drawer.size',
        message: '抽屉尺寸 (drawer.size) 必须在 10 到 100 之间',
      });
    }
  }

  // 2. 单头配置与字段校验
  const columns = config.header?.columns;
  if (
    columns !== undefined &&
    columns !== null &&
    (typeof columns !== 'number' || !Number.isInteger(columns) || columns < 1 || columns > 4)
  ) {
    errors.push({
      code: 'INVALID_COLUMNS',
      path: 'header.columns',
      message: '单头栅格列数必须为 1 到 4',
    });
  }

  const groupCodes = new Set<string>();
  const groups = Array.isArray(config.header?.groups) ? config.header.groups : [];
  for (let gIndex = 0; gIndex < groups.length; gIndex++) {
    const groupCode = groups[gIndex]?.code ?? '';
    if (!isValidCode(groupCode)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `header.groups[${gIndex}].code`,
        message: `分组编码 "${groupCode}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else {
      const lower = groupCode.toLowerCase();
      if (groupCodes.has(lower)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `header.groups[${gIndex}].code`,
          message: `分组编码 "${groupCode}" 重复`,
        });
      } else {
        groupCodes.add(lower);
      }
    }
  }

  const headerFields = Array.isArray(config.header?.fields) ? config.header.fields : [];
  const headerFieldMap = validateFields('header.fields', headerFields, errors);

  // 3. 主从布局与明细表校验
  const details: DetailTable[] = Array.isArray(config.details) ? config.details : [];
  if (basic.layout === 'masterDetail' && details.length === 0) {
    errors.push({
      code: 'MISSING_DETAIL_TABLE',
      path: 'details',
      message: '主从布局 (masterDetail) 至少需要配置一张明细表',
    });
  }

  const detailCodes = new Set<string>();
  const detailFieldMap = new Map<string, Map<string, Field>>();

  for (let dIndex = 0; dIndex < details.length; dIndex++) {
    const detail = details[dIndex];
    const detailPath = `details[${dIndex}]`;
    const detailCode = detail?.code ?? '';

    if (!isValidCode(detailCode)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `${detailPath}.code`,
        message: `明细表编码 "${detailCode}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else {
      const lower = detailCode.toLowerCase();
      if (detailCodes.has(lower)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `${detailPath}.code`,
          message: `明细表编码 "${detailCode}" 重复`,
        });
      } else {
        detailCodes.add(lower);
      }
    }

    if (isBlank(detail?.title)) {
      errors.push({
        code: 'REQUIRED_VALUE',
        path: `${detailPath}.title`,
        message: '明细表标题不能为空',
      });
    }

    const detailKind = isBlank(detail?.kind) ? 'edit' : detail.kind!;
    if (!VALID_DETAIL_KINDS.has(detailKind)) {
      errors.push({
        code: 'INVALID_ENUM',
        path: `${detailPath}.kind`,
        message: `明细表类型 "${String(detail?.kind ?? '')}" 必须为 edit 或 record`,
      });
    }

    const detailFields = Array.isArray(detail?.fields) ? detail.fields : [];
    const currentDetailFieldMap = validateFields(`${detailPath}.fields`, detailFields, errors);

    if (!isBlank(detailCode) && !detailFieldMap.has(detailCode.toLowerCase())) {
      detailFieldMap.set(detailCode.toLowerCase(), currentDetailFieldMap);
    }

    if (Array.isArray(detail?.uniqueBy) && detail.uniqueBy.length > 0) {
      for (let uIndex = 0; uIndex < detail.uniqueBy.length; uIndex++) {
        const col = detail.uniqueBy[uIndex];
        if (
          typeof col !== 'string' ||
          isBlank(col) ||
          !currentDetailFieldMap.has(col.toLowerCase())
        ) {
          errors.push({
            code: 'INVALID_UNIQUE_BY',
            path: `${detailPath}.uniqueBy[${uIndex}]`,
            message: `明细表 "${detailCode}" 的唯一键字段 "${String(col ?? '')}" 不存在`,
          });
        }
      }
    }
  }

  // 4. 自定义业务状态字段校验（Spec §7.16）
  const statusFieldCodes = validateStatusFields(config.statusFields, headerFieldMap, errors);

  // 5. 统一操作列表校验（兼容新版 PageAction[] 与旧版 { builtin, custom }）
  const rawActions = config.actions as PageAction[] | PageActionsConfig | undefined | null;
  const canonicalActions: PageAction[] = Array.isArray(rawActions)
    ? rawActions
    : rawActions && typeof rawActions === 'object'
      ? convertLegacyActionsToPageActions(rawActions, basic.audit)
      : [];
  validateActions(canonicalActions, errors);

  // 6. 规则目标字段、关联约束、表达式引用及循环依赖校验
  const rules = Array.isArray(config.rules) ? config.rules : [];
  validateRules(rules, headerFieldMap, statusFieldCodes, detailFieldMap, errors);

  return errors;
}

/**
 * 校验绑定系统表页面配置（`storage == "system"`）是否符合系统数据源约束（Spec §7.1）
 * 对应后端 `PageConfigValidator.ValidateAgainstSystemSource`
 */
export function validateConfigAgainstSystemSource(
  config: PageConfig,
  source: SystemPageSourceDescriptor,
): PageValidationError[] {
  const errors: PageValidationError[] = [];

  const sysHeaderFields = new Map<string, SystemFieldDescriptor>();
  for (const f of source.headerFields ?? []) {
    sysHeaderFields.set(f.code.toLowerCase(), f);
  }

  const headerPhysicalNames = new Set<string>();
  const configuredHeaderCodes = new Set<string>();
  const headerFields = config.header?.fields ?? [];
  for (let i = 0; i < headerFields.length; i++) {
    const field = headerFields[i];
    const path = `header.fields[${i}]`;
    const lowerCode = field.code?.toLowerCase() ?? '';
    if (lowerCode) {
      configuredHeaderCodes.add(lowerCode);
    }
    const sysField = sysHeaderFields.get(lowerCode);

    if (sysField) {
      validateSystemFieldConstraint(path, field, sysField, errors);
      headerPhysicalNames.add(sysField.code.toLowerCase());
    } else if (!isBlank(field.code)) {
      const physicalName = toPhysicalColumnName(field.code, true);
      const lowerPhys = physicalName.toLowerCase();
      if (headerPhysicalNames.has(lowerPhys)) {
        errors.push({
          code: 'DUPLICATE_CODE',
          path: `${path}.code`,
          message: `扩展字段 "${field.code}" 对应的物理列名 "${physicalName}" 与其他字段重复`,
        });
      } else {
        headerPhysicalNames.add(lowerPhys);
      }
    }
  }

  for (const sysField of source.headerFields ?? []) {
    if (sysField.required && !configuredHeaderCodes.has(sysField.code.toLowerCase())) {
      errors.push({
        code: 'SYSTEM_REQUIRED_FIELD_MISSING',
        path: 'header.fields',
        message: `系统内置页面缺少必填单头字段 "${sysField.label}" (${sysField.code})`,
      });
    }
  }

  const sysDetailsByCode = new Set(
    (source.detailTables ?? []).map((d) => d.code.toLowerCase()),
  );
  const detailSysFieldsByCode = new Map<string, Map<string, SystemFieldDescriptor>>();

  for (const [dKey, fields] of Object.entries(source.detailFieldsByTable ?? {})) {
    const map = new Map<string, SystemFieldDescriptor>();
    for (const f of fields ?? []) {
      map.set(f.code.toLowerCase(), f);
    }
    detailSysFieldsByCode.set(dKey.toLowerCase(), map);
  }

  const details = config.details ?? [];
  const configuredDetailTableCodes = new Set<string>();
  for (let dIdx = 0; dIdx < details.length; dIdx++) {
    const detail = details[dIdx];
    const detailPath = `details[${dIdx}]`;
    const lowerDetailCode = detail.code?.toLowerCase() ?? '';

    if (!sysDetailsByCode.has(lowerDetailCode)) {
      errors.push({
        code: 'SYSTEM_DETAIL_NOT_FOUND',
        path: `${detailPath}.code`,
        message: `绑定系统数据源 "${source.code}" 中不存在明细表 "${detail.code}"`,
      });
      continue;
    }

    configuredDetailTableCodes.add(lowerDetailCode);

    const sysDetailFields =
      detailSysFieldsByCode.get(lowerDetailCode) ?? new Map<string, SystemFieldDescriptor>();
    const detailPhysicalNames = new Set<string>();
    const configuredDetailFieldCodes = new Set<string>();
    const detailFields = detail.fields ?? [];

    for (let fIdx = 0; fIdx < detailFields.length; fIdx++) {
      const field = detailFields[fIdx];
      const fieldPath = `${detailPath}.fields[${fIdx}]`;
      const lowerFieldCode = field.code?.toLowerCase() ?? '';
      if (lowerFieldCode) {
        configuredDetailFieldCodes.add(lowerFieldCode);
      }
      const sysField = sysDetailFields.get(lowerFieldCode);

      if (sysField) {
        validateSystemFieldConstraint(fieldPath, field, sysField, errors);
        detailPhysicalNames.add(sysField.code.toLowerCase());
      } else if (!isBlank(field.code)) {
        const physicalName = toPhysicalColumnName(field.code, true);
        const lowerPhys = physicalName.toLowerCase();
        if (detailPhysicalNames.has(lowerPhys)) {
          errors.push({
            code: 'DUPLICATE_CODE',
            path: `${fieldPath}.code`,
            message: `明细扩展字段 "${field.code}" 对应的物理列名 "${physicalName}" 与其他字段重复`,
          });
        } else {
          detailPhysicalNames.add(lowerPhys);
        }
      }
    }

    for (const sysField of sysDetailFields.values()) {
      if (sysField.required && !configuredDetailFieldCodes.has(sysField.code.toLowerCase())) {
        errors.push({
          code: 'SYSTEM_REQUIRED_FIELD_MISSING',
          path: `${detailPath}.fields`,
          message: `系统明细表 "${detail.title}" (${detail.code}) 缺少必填字段 "${sysField.label}" (${sysField.code})`,
        });
      }
    }
  }

  for (const sysDetail of source.detailTables ?? []) {
    if (!configuredDetailTableCodes.has(sysDetail.code.toLowerCase())) {
      errors.push({
        code: 'SYSTEM_DETAIL_MISSING',
        path: 'details',
        message: `系统内置页面缺少系统明细表 "${sysDetail.title}" (${sysDetail.code})`,
      });
    }
  }

  // 计算规则只能写到扩展字段，禁止指向系统字段
  const rules = config.rules ?? [];
  for (let i = 0; i < rules.length; i++) {
    const rule = rules[i];
    if (rule.type !== 'compute' || isBlank(rule.target)) {
      continue;
    }
    const targetLower = rule.target!.toLowerCase();
    let isSystemTarget = false;

    if (!rule.scope || rule.scope === 'header') {
      isSystemTarget = sysHeaderFields.has(targetLower) || isReservedColumnName(rule.target);
    } else if (typeof rule.scope === 'object' && !isBlank(rule.scope.detail)) {
      const dSys = detailSysFieldsByCode.get(rule.scope.detail.toLowerCase());
      isSystemTarget =
        (dSys !== undefined && dSys.has(targetLower)) || isReservedColumnName(rule.target);
    }

    if (isSystemTarget) {
      errors.push({
        code: 'SYSTEM_FIELD_COMPUTE_FORBIDDEN',
        path: `rules[${i}].target`,
        message: `绑定系统表时计算规则 "${rule.id}" 只能写入扩展字段，不允许指向系统字段 "${rule.target}"`,
      });
    }
  }

  // 操作必须在 source.allowedActions 或常规视图通用动作范围内
  const allowedActions = new Set(
    (source.allowedActions ?? []).map((a) => a.toLowerCase()),
  );
  const rawActions = config.actions as PageAction[] | PageActionsConfig | undefined | null;
  const actions: PageAction[] = Array.isArray(rawActions)
    ? rawActions
    : rawActions && typeof rawActions === 'object'
      ? convertLegacyActionsToPageActions(rawActions, config.basic?.audit)
      : [];

  for (let i = 0; i < actions.length; i++) {
    const action = actions[i];
    if (action.enabled === false || isBlank(action.handler)) {
      continue;
    }
    const handler = action.handler.trim();
    if (
      !allowedActions.has(handler.toLowerCase()) &&
      !SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS.has(handler)
    ) {
      errors.push({
        code: 'SYSTEM_ACTION_NOT_ALLOWED',
        path: `actions[${i}].handler`,
        message: `绑定系统数据源 "${source.code}" 不允许启用操作处理器 "${handler}"`,
      });
    }
  }

  // 自定义业务状态引用必须在 source.statusFields 范围内
  const allowedStatusFields = new Set(
    (source.statusFields ?? []).map((s) => s.toLowerCase()),
  );
  const statusFields = config.statusFields ?? [];
  for (let i = 0; i < statusFields.length; i++) {
    const sf = statusFields[i];
    if (!isBlank(sf.code) && !allowedStatusFields.has(sf.code.toLowerCase())) {
      errors.push({
        code: 'SYSTEM_STATUS_FIELD_NOT_ALLOWED',
        path: `statusFields[${i}].code`,
        message: `绑定系统数据源 "${source.code}" 未声明业务状态字段 "${sf.code}"`,
      });
    }
  }

  return errors;
}
