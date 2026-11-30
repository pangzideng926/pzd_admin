import type { ISchema } from '@formily/react';
import type {
  FieldNode,
  FieldPermissionMode,
  FormDesign,
} from '@/shared/lowcode';

export interface DictOption {
  label: string;
  value: string | number | boolean;
  color?: string | null;
}

export type DictOptionsMap = Record<string, DictOption[]>;

function buildValidators(field: FieldNode): Array<Record<string, unknown>> | undefined {
  const rules: Array<Record<string, unknown>> = [];

  if (
    (field.widget === 'input' || field.widget === 'textarea') &&
    field.dataType === 'string' &&
    field.length &&
    field.length > 0
  ) {
    rules.push({
      max: field.length,
      message: `${field.label}长度不能超过 ${field.length}`,
    });
  }

  if (field.widget === 'number') {
    if (field.dataType === 'int') {
      rules.push({
        pattern: '^-?\\d+$',
        message: `${field.label}必须为整数`,
      });
    } else if (field.dataType === 'decimal' && field.precision !== undefined) {
      const scale = field.scale ?? 0;
      const intDigits = Math.max(1, field.precision - scale);
      const pattern =
        scale > 0
          ? `^-?\\d{1,${intDigits}}(\\.\\d{1,${scale}})?$`
          : `^-?\\d{1,${intDigits}}$`;
      rules.push({
        pattern,
        message: `${field.label}格式需满足总位数不超过 ${field.precision}、小数位不超过 ${scale}`,
      });
    }
  }

  return rules.length > 0 ? rules : undefined;
}

function getWidgetMapping(
  field: FieldNode,
  dictOptionsMap?: DictOptionsMap,
): {
  type: ISchema['type'];
  component: string;
  componentProps: Record<string, unknown>;
  enumOptions?: Array<{ label: string; value: string | number | boolean }>;
} {
  const options = field.dictCode
    ? (dictOptionsMap?.[field.dictCode] ?? []).map((o) => ({
        label: o.label,
        value: o.value,
      }))
    : undefined;

  switch (field.widget) {
    case 'input':
      return {
        type: 'string',
        component: 'Input',
        componentProps: {
          placeholder: field.placeholder || `请输入${field.label}`,
          ...(field.length ? { maxLength: field.length } : {}),
        },
      };
    case 'textarea':
      return {
        type: 'string',
        component: 'Input.TextArea',
        componentProps: {
          placeholder: field.placeholder || `请输入${field.label}`,
          rows: 3,
          ...(field.length ? { maxLength: field.length } : {}),
        },
      };
    case 'number':
      return {
        type: 'number',
        component: 'NumberPicker',
        componentProps: {
          placeholder: field.placeholder || `请输入${field.label}`,
          style: { width: '100%' },
          ...(field.dataType === 'int'
            ? { precision: 0 }
            : field.scale !== undefined
              ? { precision: field.scale }
              : {}),
        },
      };
    case 'date':
      return {
        type: 'string',
        component: 'DatePicker',
        componentProps: {
          placeholder: field.placeholder || `请选择${field.label}`,
          format: 'YYYY-MM-DD',
          style: { width: '100%' },
        },
      };
    case 'datetime':
      return {
        type: 'string',
        component: 'DatePicker',
        componentProps: {
          placeholder: field.placeholder || `请选择${field.label}`,
          showTime: true,
          format: 'YYYY-MM-DD HH:mm:ss',
          style: { width: '100%' },
        },
      };
    case 'select':
      return {
        type: 'string',
        component: 'Select',
        componentProps: {
          placeholder: field.placeholder || `请选择${field.label}`,
          allowClear: true,
          style: { width: '100%' },
        },
        enumOptions: options,
      };
    case 'radio':
      return {
        type: 'string',
        component: 'Radio.Group',
        componentProps: {},
        enumOptions: options,
      };
    case 'checkbox':
      if (field.dataType === 'bool') {
        return {
          type: 'boolean',
          component: 'Checkbox',
          componentProps: {},
        };
      }
      return {
        type: 'array',
        component: 'Checkbox.Group',
        componentProps: {},
        enumOptions: options,
      };
    case 'switch':
      return {
        type: 'boolean',
        component: 'Switch',
        componentProps: {},
      };
  }
}

function applyPermission(
  schema: ISchema,
  mode?: FieldPermissionMode,
): void {
  if (mode === 'Hidden') {
    schema['x-display'] = 'none';
  } else if (mode === 'ReadOnly') {
    schema['x-pattern'] = 'readOnly';
  }
}

function compileFieldSchema(
  field: FieldNode,
  permission: FieldPermissionMode | undefined,
  dictOptionsMap: DictOptionsMap | undefined,
  includeTitleAndSpan: boolean,
): ISchema {
  const { type, component, componentProps, enumOptions } = getWidgetMapping(
    field,
    dictOptionsMap,
  );
  const validators = buildValidators(field);

  const decoratorProps: Record<string, unknown> = {};
  if (includeTitleAndSpan && field.span && field.span > 1) {
    decoratorProps.gridSpan = field.span;
  }

  const schema: ISchema = {
    type,
    ...(includeTitleAndSpan ? { title: field.label } : {}),
    ...(field.required ? { required: true } : {}),
    ...(field.defaultValue !== undefined ? { default: field.defaultValue } : {}),
    ...(enumOptions ? { enum: enumOptions } : {}),
    'x-decorator': 'FormItem',
    ...(Object.keys(decoratorProps).length > 0
      ? { 'x-decorator-props': decoratorProps }
      : {}),
    'x-component': component,
    ...(Object.keys(componentProps).length > 0
      ? { 'x-component-props': componentProps }
      : {}),
    ...(validators ? { 'x-validator': validators } : {}),
  };

  applyPermission(schema, permission);
  return schema;
}

function buildGridProperties(
  fields: FieldNode[],
  fieldPermissions?: Record<string, FieldPermissionMode>,
  dictOptionsMap?: DictOptionsMap,
): Record<string, ISchema> {
  const properties: Record<string, ISchema> = {};
  for (const field of fields) {
    const perm =
      fieldPermissions?.[field.code] ?? fieldPermissions?.[`main.${field.code}`];
    properties[field.code] = compileFieldSchema(field, perm, dictOptionsMap, true);
  }
  return properties;
}

export function compileSchema(
  design: FormDesign,
  fieldPermissions?: Record<string, FieldPermissionMode>,
  dictOptionsMap?: DictOptionsMap,
): ISchema {
  const columns = design.layout?.columns ?? 2;
  const labelWidth = design.layout?.labelWidth ?? 100;
  const sections = design.sections ?? [];
  const mainFields = design.main?.fields ?? [];

  const rootProperties: Record<string, ISchema> = {};

  if (sections.length > 0) {
    const sectionIds = new Set(sections.map((s) => s.id));
    const ungroupedFields = mainFields.filter(
      (f) => !f.sectionId || !sectionIds.has(f.sectionId),
    );

    if (ungroupedFields.length > 0) {
      rootProperties.__main_grid__ = {
        type: 'void',
        'x-component': 'FormGrid',
        'x-component-props': {
          maxColumns: columns,
          labelWidth,
        },
        properties: buildGridProperties(
          ungroupedFields,
          fieldPermissions,
          dictOptionsMap,
        ),
      };
    }

    sections.forEach((section, index) => {
      const sectionFields = mainFields.filter((f) => f.sectionId === section.id);
      rootProperties[`__section_${section.id || index}__`] = {
        type: 'void',
        'x-component': 'Card',
        'x-component-props': {
          title: section.title,
          size: 'small',
          style: { marginBottom: 16 },
        },
        properties: {
          grid: {
            type: 'void',
            'x-component': 'FormGrid',
            'x-component-props': {
              maxColumns: section.columns ?? columns,
              labelWidth,
            },
            properties: buildGridProperties(
              sectionFields,
              fieldPermissions,
              dictOptionsMap,
            ),
          },
        },
      };
    });
  } else {
    rootProperties.__main_grid__ = {
      type: 'void',
      'x-component': 'FormGrid',
      'x-component-props': {
        maxColumns: columns,
        labelWidth,
      },
      properties: buildGridProperties(mainFields, fieldPermissions, dictOptionsMap),
    };
  }

  for (const subTable of design.details ?? []) {
    const subPerm = fieldPermissions?.[subTable.code];
    const itemProperties: Record<string, ISchema> = {
      __index__: {
        type: 'void',
        'x-component': 'ArrayTable.Column',
        'x-component-props': {
          width: 60,
          title: '序号',
          align: 'center',
          dataIndex: '__index__',
        },
        properties: {
          index: {
            type: 'void',
            'x-component': 'ArrayTable.Index',
          },
        },
      },
    };

    for (const col of subTable.columns ?? []) {
      const colPerm = fieldPermissions?.[`${subTable.code}.${col.code}`];
      itemProperties[`__col_${col.code}__`] = {
        type: 'void',
        'x-component': 'ArrayTable.Column',
        'x-component-props': {
          title: col.label,
          dataIndex: col.code,
          ...(col.list?.width ? { width: col.list.width } : {}),
        },
        ...(colPerm === 'Hidden' ? { 'x-display': 'none' } : {}),
        properties: {
          [col.code]: compileFieldSchema(col, colPerm, dictOptionsMap, false),
        },
      };
    }

    itemProperties.__operations__ = {
      type: 'void',
      'x-component': 'ArrayTable.Column',
      'x-component-props': {
        title: '操作',
        dataIndex: '__operations__',
        width: 72,
        fixed: 'right',
      },
      ...(subPerm === 'ReadOnly' ? { 'x-display': 'none' } : {}),
      properties: {
        remove: {
          type: 'void',
          'x-component': 'ArrayTable.Remove',
        },
      },
    };

    const arraySchema: ISchema = {
      type: 'array',
      title: subTable.name,
      default: [],
      'x-decorator': 'FormItem',
      'x-component': 'ArrayTable',
      'x-component-props': {
        pagination: false,
        scroll: { x: 'max-content' },
      },
      items: {
        type: 'object',
        properties: itemProperties,
      },
      properties: {
        add: {
          type: 'void',
          title: `添加${subTable.name}`,
          'x-component': 'ArrayTable.Addition',
          ...(subPerm === 'ReadOnly' ? { 'x-display': 'none' } : {}),
        },
      },
    };

    applyPermission(arraySchema, subPerm);
    rootProperties[subTable.code] = arraySchema;
  }

  return {
    type: 'object',
    properties: {
      __layout__: {
        type: 'void',
        'x-component': 'FormLayout',
        'x-component-props': {
          labelWidth,
        },
        properties: rootProperties,
      },
    },
  };
}
