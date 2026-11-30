import {
  CONTROL_DATATYPE_COMPATIBILITY,
  DETAIL_SYSTEM_COLUMN_NAMES,
  HEADER_SYSTEM_COLUMN_NAMES,
  PAGE_CODE_REGEX,
  RESERVED_PAGE_COLUMN_NAMES,
  SELECTION_CONTROLS,
  type DataSourceRef,
  type DetailTable,
  type Field,
  type PageConfig,
  type PageValidationError,
  type Rule,
} from './pageConfigTypes';
import {
  detectRuleCycles,
  extractTypedVarRefsFromLogic,
  type LogicVarRef,
} from './rules';

function isValidCode(code: unknown): code is string {
  return typeof code === 'string' && PAGE_CODE_REGEX.test(code);
}

function hasValidDataSource(source: DataSourceRef | undefined | null): boolean {
  if (!source || typeof source !== 'object') {
    return false;
  }
  switch (source.type) {
    case 'dict':
      return typeof source.dictCode === 'string' && source.dictCode.trim().length > 0;
    case 'options':
      return Array.isArray(source.options);
    case 'page':
      return typeof source.pageCode === 'string' && source.pageCode.trim().length > 0;
    case 'entity':
      return source.entity === 'user' || source.entity === 'org' || source.entity === 'post';
    case 'sql':
      return (
        typeof source.datasourceCode === 'string' && source.datasourceCode.trim().length > 0
      );
    default:
      return false;
  }
}

function validateField(
  field: Field,
  pathPrefix: string,
  seenCodes: Set<string>,
  errors: PageValidationError[],
): void {
  const code = field?.code ?? '';
  const fieldLabel = field?.label || code || pathPrefix;

  if (!isValidCode(code)) {
    errors.push({
      code: 'INVALID_CODE',
      path: `${pathPrefix}.code`,
      message: `字段编码 "${code}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
    });
  } else {
    if (RESERVED_PAGE_COLUMN_NAMES.has(code)) {
      errors.push({
        code: 'RESERVED_COLUMN',
        path: `${pathPrefix}.code`,
        message: `字段编码 "${code}" 为系统保留字段名，不可使用`,
      });
    }
    if (seenCodes.has(code)) {
      errors.push({
        code: 'DUPLICATE_CODE',
        path: `${pathPrefix}.code`,
        message: `同表内字段编码 "${code}" 重复`,
      });
    } else {
      seenCodes.add(code);
    }
  }

  const allowedControls = CONTROL_DATATYPE_COMPATIBILITY[field.dataType];
  if (!allowedControls || !allowedControls.has(field.control)) {
    errors.push({
      code: 'CONTROL_DATATYPE_MISMATCH',
      path: `${pathPrefix}.control`,
      message: `字段 "${fieldLabel}" 的控件 "${String(field.control)}" 与数据类型 "${String(field.dataType)}" 不兼容`,
    });
  }

  if (SELECTION_CONTROLS.has(field.control) && !hasValidDataSource(field.source)) {
    errors.push({
      code: 'MISSING_SOURCE',
      path: `${pathPrefix}.source`,
      message: `选择类控件字段 "${fieldLabel}" 必须配置有效数据源`,
    });
  }

  if (field.dataType === 'string' && field.length !== undefined && field.length !== null) {
    if (!Number.isInteger(field.length) || field.length < 1 || field.length > 4000) {
      errors.push({
        code: 'INVALID_LENGTH',
        path: `${pathPrefix}.length`,
        message: `字符串字段 "${fieldLabel}" 长度必须在 1 到 4000 之间`,
      });
    }
  }

  if (field.dataType === 'decimal') {
    const { precision, scale } = field;
    if (precision !== undefined && precision !== null) {
      if (!Number.isInteger(precision) || precision < 1 || precision > 38) {
        errors.push({
          code: 'INVALID_DECIMAL',
          path: `${pathPrefix}.precision`,
          message: `小数类型字段 "${fieldLabel}" 精度 (precision) 必须在 1 到 38 之间`,
        });
      }
    }
    if (scale !== undefined && scale !== null) {
      const effectivePrecision =
        precision !== undefined && precision !== null && Number.isInteger(precision) && precision >= 1 && precision <= 38
          ? precision
          : 18;
      if (!Number.isInteger(scale) || scale < 0 || scale > effectivePrecision) {
        errors.push({
          code: 'INVALID_DECIMAL',
          path: `${pathPrefix}.scale`,
          message: `小数类型字段 "${fieldLabel}" 小数位 (scale) 必须在 0 到 ${effectivePrecision} 之间`,
        });
      }
    }
  }
}

function isKnownDetailField(
  detailCode: string,
  fieldCode: string,
  detailFieldMap: Map<string, Set<string>>,
): boolean {
  const detailFields = detailFieldMap.get(detailCode);
  if (!detailFields) {
    return false;
  }
  return detailFields.has(fieldCode) || DETAIL_SYSTEM_COLUMN_NAMES.has(fieldCode);
}

function isKnownLogicRef(
  refItem: LogicVarRef,
  ruleScope: Rule['scope'],
  headerFieldCodes: Set<string>,
  detailFieldMap: Map<string, Set<string>>,
): boolean {
  const { ref: varRef, kind } = refItem;

  if (kind === 'sum') {
    const parts = varRef.split('.');
    if (parts.length === 2) {
      return isKnownDetailField(parts[0], parts[1], detailFieldMap);
    }
    if (parts.length === 3 && parts[0] === 'details') {
      return isKnownDetailField(parts[1], parts[2], detailFieldMap);
    }
    return false;
  }

  if (kind === 'count') {
    if (varRef.startsWith('details.')) {
      const parts = varRef.split('.');
      return parts.length === 2 && detailFieldMap.has(parts[1]);
    }
    return !varRef.includes('.') && detailFieldMap.has(varRef);
  }

  if (varRef.startsWith('header.')) {
    const fieldName = varRef.slice('header.'.length);
    return (
      fieldName.length > 0 &&
      !fieldName.includes('.') &&
      (headerFieldCodes.has(fieldName) || HEADER_SYSTEM_COLUMN_NAMES.has(fieldName))
    );
  }

  if (varRef.startsWith('details.')) {
    const parts = varRef.split('.');
    if (parts.length === 2) {
      return detailFieldMap.has(parts[1]);
    }
    if (parts.length === 3) {
      return isKnownDetailField(parts[1], parts[2], detailFieldMap);
    }
    return false;
  }

  if (varRef.includes('.')) {
    return false;
  }

  if (ruleScope === 'header') {
    return headerFieldCodes.has(varRef) || HEADER_SYSTEM_COLUMN_NAMES.has(varRef);
  }

  if (ruleScope && typeof ruleScope === 'object' && typeof ruleScope.detail === 'string') {
    return isKnownDetailField(ruleScope.detail, varRef, detailFieldMap);
  }

  return false;
}

function validateRules(
  rules: Rule[],
  headerFieldCodes: Set<string>,
  detailFieldMap: Map<string, Set<string>>,
  errors: PageValidationError[],
): void {
  rules.forEach((rule, index) => {
    const rulePath = `rules[${index}]`;
    const isHeaderScope = rule.scope === 'header';
    const detailCode =
      !isHeaderScope && rule.scope && typeof rule.scope === 'object'
        ? rule.scope.detail
        : undefined;

    const scopeExists =
      isHeaderScope || (typeof detailCode === 'string' && detailFieldMap.has(detailCode));

    if (!scopeExists) {
      errors.push({
        code: 'UNKNOWN_FIELD_REF',
        path: `${rulePath}.scope`,
        message: `规则引用的明细表 "${detailCode ?? ''}" 不存在`,
      });
    }

    if (rule.type === 'compute') {
      const target = rule.target;
      const scopeFields = isHeaderScope
        ? headerFieldCodes
        : typeof detailCode === 'string'
          ? detailFieldMap.get(detailCode)
          : undefined;

      if (
        typeof target !== 'string' ||
        target.length === 0 ||
        (scopeExists && (!scopeFields || !scopeFields.has(target)))
      ) {
        errors.push({
          code: 'INVALID_RULE_TARGET',
          path: `${rulePath}.target`,
          message: `计算规则目标字段 "${target ?? ''}" 在当前作用域中不存在`,
        });
      }
    }

    if (scopeExists) {
      const varRefs = extractTypedVarRefsFromLogic(rule.logic);
      for (const refItem of varRefs) {
        if (!isKnownLogicRef(refItem, rule.scope, headerFieldCodes, detailFieldMap)) {
          errors.push({
            code: 'UNKNOWN_FIELD_REF',
            path: `${rulePath}.logic`,
            message: `规则表达式引用了不存在的字段 "${refItem.ref}"`,
          });
        }
      }
    }
  });

  const cycles = detectRuleCycles(rules);
  for (const cycle of cycles) {
    errors.push({
      code: 'CIRCULAR_RULE_DEPENDENCY',
      path: 'rules',
      message: `计算规则存在循环依赖：${cycle.join(' -> ')}`,
    });
  }
}

/**
 * 校验低代码页面配置模型的合法性（纯函数，前后端规则对齐）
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

  // 1. 基本信息编码与抽屉尺寸校验
  if (!isValidCode(config.basic.code)) {
    errors.push({
      code: 'INVALID_CODE',
      path: 'basic.code',
      message: `页面编码 "${config.basic.code ?? ''}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
    });
  }

  if (config.basic.drawer !== undefined && config.basic.drawer !== null) {
    const size = config.basic.drawer.size;
    if (typeof size !== 'number' || !Number.isFinite(size) || size < 10 || size > 100) {
      errors.push({
        code: 'INVALID_DRAWER_SIZE',
        path: 'basic.drawer.size',
        message: '抽屉尺寸 (drawer.size) 必须在 10 到 100 之间',
      });
    }
  }

  // 2. 单头分组与单头字段校验
  const groupCodes = new Set<string>();
  const groups = Array.isArray(config.header?.groups) ? config.header.groups : [];
  groups.forEach((group, gIndex) => {
    const groupCode = group?.code ?? '';
    if (!isValidCode(groupCode)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `header.groups[${gIndex}].code`,
        message: `分组编码 "${groupCode}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else if (groupCodes.has(groupCode)) {
      errors.push({
        code: 'DUPLICATE_CODE',
        path: `header.groups[${gIndex}].code`,
        message: `分组编码 "${groupCode}" 重复`,
      });
    } else {
      groupCodes.add(groupCode);
    }
  });

  const headerFieldCodes = new Set<string>();
  const headerFields = Array.isArray(config.header?.fields) ? config.header.fields : [];
  headerFields.forEach((field, fIndex) => {
    validateField(field, `header.fields[${fIndex}]`, headerFieldCodes, errors);
  });

  // 3. 主从布局与明细表校验
  const details: DetailTable[] = Array.isArray(config.details) ? config.details : [];
  if (config.basic.layout === 'masterDetail' && details.length === 0) {
    errors.push({
      code: 'MISSING_DETAIL_TABLE',
      path: 'details',
      message: '主从布局 (masterDetail) 至少需要配置一张明细表',
    });
  }

  const detailCodes = new Set<string>();
  const detailFieldMap = new Map<string, Set<string>>();

  details.forEach((detail, dIndex) => {
    const detailPath = `details[${dIndex}]`;
    const detailCode = detail?.code ?? '';

    if (!isValidCode(detailCode)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `${detailPath}.code`,
        message: `明细表编码 "${detailCode}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else if (detailCodes.has(detailCode)) {
      errors.push({
        code: 'DUPLICATE_CODE',
        path: `${detailPath}.code`,
        message: `明细表编码 "${detailCode}" 重复`,
      });
    } else {
      detailCodes.add(detailCode);
    }

    const detailFieldCodes = new Set<string>();
    const detailFields = Array.isArray(detail?.fields) ? detail.fields : [];
    detailFields.forEach((field, fIndex) => {
      validateField(field, `${detailPath}.fields[${fIndex}]`, detailFieldCodes, errors);
    });

    if (isValidCode(detailCode) && !detailFieldMap.has(detailCode)) {
      detailFieldMap.set(detailCode, detailFieldCodes);
    }

    if (Array.isArray(detail?.uniqueBy)) {
      detail.uniqueBy.forEach((col, uIndex) => {
        if (typeof col !== 'string' || !detailFieldCodes.has(col)) {
          errors.push({
            code: 'INVALID_UNIQUE_BY',
            path: `${detailPath}.uniqueBy[${uIndex}]`,
            message: `明细表 "${detailCode}" 的唯一键字段 "${String(col ?? '')}" 不存在`,
          });
        }
      });
    }
  });

  // 4. 自定义操作编码校验
  const actionCodes = new Set<string>();
  const customActions = Array.isArray(config.actions?.custom) ? config.actions.custom : [];
  customActions.forEach((action, aIndex) => {
    const actionCode = action?.code ?? '';
    if (!isValidCode(actionCode)) {
      errors.push({
        code: 'INVALID_CODE',
        path: `actions.custom[${aIndex}].code`,
        message: `自定义操作编码 "${actionCode}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else if (actionCodes.has(actionCode)) {
      errors.push({
        code: 'DUPLICATE_CODE',
        path: `actions.custom[${aIndex}].code`,
        message: `自定义操作编码 "${actionCode}" 重复`,
      });
    } else {
      actionCodes.add(actionCode);
    }
  });

  // 5. 计算与校验规则引用检查
  const rules = Array.isArray(config.rules) ? config.rules : [];
  validateRules(rules, headerFieldCodes, detailFieldMap, errors);

  return errors;
}
