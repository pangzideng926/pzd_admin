export const ParamValueTypes = {
  Int: 'int',
  Decimal: 'decimal',
  Bool: 'bool',
  String: 'string',
  Enum: 'enum',
} as const;

export const ParamScopeTypes = {
  Global: 'global',
  Warehouse: 'warehouse',
  Category: 'category',
  Partner: 'partner',
  Material: 'material',
} as const;

export interface ParamQuery {
  module?: string;
  keyword?: string;
}

export interface ParamEnumOption {
  value: string;
  label: string;
}

export interface ParamValueDto {
  id: string;
  key: string;
  scopeType: string;
  scopeId: string;
  value: string;
  updatedBy: string;
  updatedAt: string;
}

export interface ParamDefWithValuesDto {
  id: string;
  key: string;
  name: string;
  module: string;
  valueType: string;
  defaultValue: string;
  scopes: string[];
  enumOptions?: ParamEnumOption[] | null;
  description?: string | null;
  globalValue?: string | null;
  effectiveGlobalValue: string;
  overrideCount: number;
  values: ParamValueDto[];
}

export interface ParamModuleGroupDto {
  module: string;
  items: ParamDefWithValuesDto[];
}

export interface ParamValueSaveRequest {
  scopeType: string;
  scopeId: string | number;
  value: string;
}
