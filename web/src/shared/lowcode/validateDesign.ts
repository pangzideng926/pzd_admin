import {
  CODE_REGEX,
  RESERVED_COLUMN_NAMES,
  type DesignValidationError,
  type FieldNode,
  type FormDesign,
} from './types';

function validateFieldNode(
  field: FieldNode,
  pathPrefix: string,
  seenCodes: Set<string>,
  errors: DesignValidationError[],
): void {
  const code = (field.code ?? '').trim();

  if (!field.label || !field.label.trim()) {
    errors.push({
      path: `${pathPrefix}.label`,
      code,
      message: '字段标签不能为空',
    });
  }

  if (!CODE_REGEX.test(code)) {
    errors.push({
      path: `${pathPrefix}.code`,
      code,
      message: `字段编码 "${field.code ?? ''}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
    });
  } else {
    if (RESERVED_COLUMN_NAMES.has(code)) {
      errors.push({
        path: `${pathPrefix}.code`,
        code,
        message: `字段编码 "${code}" 为系统保留字段名`,
      });
    }
    if (seenCodes.has(code)) {
      errors.push({
        path: `${pathPrefix}.code`,
        code,
        message: `同表内字段编码 "${code}" 重复`,
      });
    } else {
      seenCodes.add(code);
    }
  }

  if (field.dataType === 'dict') {
    if (!field.dictCode || !field.dictCode.trim()) {
      errors.push({
        path: `${pathPrefix}.dictCode`,
        code,
        message: `字典类型字段 "${field.label || code}" 必须指定字典编码 (dictCode)`,
      });
    }
  }

  if (field.dataType === 'string' && field.length !== undefined) {
    if (!Number.isInteger(field.length) || field.length < 1 || field.length > 4000) {
      errors.push({
        path: `${pathPrefix}.length`,
        code,
        message: `字符串字段 "${field.label || code}" 长度必须在 1 到 4000 之间`,
      });
    }
  }

  if (field.dataType === 'decimal') {
    const precision = field.precision;
    const scale = field.scale;
    if (precision !== undefined) {
      if (!Number.isInteger(precision) || precision < 1 || precision > 38) {
        errors.push({
          path: `${pathPrefix}.precision`,
          code,
          message: `数值字段 "${field.label || code}" 精度 (precision) 必须在 1 到 38 之间`,
        });
      }
    }
    if (scale !== undefined) {
      const maxPrecision = precision ?? 18;
      if (!Number.isInteger(scale) || scale < 0 || scale > maxPrecision) {
        errors.push({
          path: `${pathPrefix}.scale`,
          code,
          message: `数值字段 "${field.label || code}" 小数位 (scale) 必须在 0 到 ${maxPrecision} 之间`,
        });
      }
    }
  }
}

export function validateDesign(design: FormDesign): DesignValidationError[] {
  const errors: DesignValidationError[] = [];

  if (!design || !design.main) {
    errors.push({
      path: 'main',
      message: '表单主表配置不能为空',
    });
    return errors;
  }

  if (!design.layout || ![1, 2, 3, 4].includes(design.layout.columns)) {
    errors.push({
      path: 'layout.columns',
      message: '布局列数必须为 1、2、3 或 4',
    });
  }

  if (!design.layout || typeof design.layout.labelWidth !== 'number' || design.layout.labelWidth <= 0) {
    errors.push({
      path: 'layout.labelWidth',
      message: '标签宽度必须大于 0',
    });
  }

  const mainCode = (design.main.code ?? '').trim();
  if (!CODE_REGEX.test(mainCode)) {
    errors.push({
      path: 'main.code',
      code: mainCode,
      message: `表单编码 "${design.main.code ?? ''}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
    });
  }

  if (!design.main.name || !design.main.name.trim()) {
    errors.push({
      path: 'main.name',
      code: mainCode,
      message: '表单名称不能为空',
    });
  }

  const mainFieldCodes = new Set<string>();
  const mainFields = Array.isArray(design.main.fields) ? design.main.fields : [];
  mainFields.forEach((field, index) => {
    validateFieldNode(field, `main.fields[${index}]`, mainFieldCodes, errors);
  });

  const subTableCodes = new Set<string>();
  const details = Array.isArray(design.details) ? design.details : [];
  details.forEach((subTable, subIndex) => {
    const subCode = (subTable.code ?? '').trim();
    const subPath = `details[${subIndex}]`;

    if (!subTable.name || !subTable.name.trim()) {
      errors.push({
        path: `${subPath}.name`,
        code: subCode,
        message: '子表名称不能为空',
      });
    }

    if (!CODE_REGEX.test(subCode)) {
      errors.push({
        path: `${subPath}.code`,
        code: subCode,
        message: `子表编码 "${subTable.code ?? ''}" 格式不正确，需以小写字母开头，仅含小写字母、数字和下划线，长度 1-30`,
      });
    } else if (subCode === mainCode) {
      errors.push({
        path: `${subPath}.code`,
        code: subCode,
        message: `子表编码 "${subCode}" 不能与主表编码相同`,
      });
    } else if (subTableCodes.has(subCode)) {
      errors.push({
        path: `${subPath}.code`,
        code: subCode,
        message: `子表编码 "${subCode}" 重复`,
      });
    } else {
      subTableCodes.add(subCode);
    }

    const colCodes = new Set<string>();
    const columns = Array.isArray(subTable.columns) ? subTable.columns : [];
    columns.forEach((col, colIndex) => {
      validateFieldNode(col, `${subPath}.columns[${colIndex}]`, colCodes, errors);
    });
  });

  return errors;
}
