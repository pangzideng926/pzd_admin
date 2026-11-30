import type {
  CompiledColumnMeta,
  CompiledMeta,
  CompiledTableMeta,
  FieldNode,
  FormDesign,
  ListColumnConfig,
  ListConfig,
  ListSearchFieldConfig,
} from './types';

function toPhysicalName(formCode: string, tableCode: string): string {
  return `lc_${formCode}_${tableCode}`;
}

function compileColumn(tableCode: string, field: FieldNode, sort: number): CompiledColumnMeta {
  const length =
    field.dataType === 'string'
      ? (field.length ?? 200)
      : field.dataType === 'dict'
        ? (field.length ?? 64)
        : field.length;

  const precision = field.dataType === 'decimal' ? (field.precision ?? 18) : field.precision;
  const scale = field.dataType === 'decimal' ? (field.scale ?? 2) : field.scale;

  return {
    tableCode,
    code: field.code,
    name: field.label,
    dataType: field.dataType,
    length,
    precision,
    scale,
    required: Boolean(field.required),
    unique: Boolean(field.unique),
    defaultValue: field.defaultValue,
    dictCode: field.dataType === 'dict' ? field.dictCode : undefined,
    sort,
  };
}

export function compileMeta(design: FormDesign): CompiledMeta {
  const formCode = design.main.code;
  const formName = design.main.name;

  const mainColumns = design.main.fields.map((field, index) =>
    compileColumn(formCode, field, index + 1),
  );

  const mainTable: CompiledTableMeta = {
    role: 'Main',
    code: formCode,
    physicalName: toPhysicalName(formCode, formCode),
    name: formName,
    sort: 0,
    columns: mainColumns,
  };

  const detailTables: CompiledTableMeta[] = (design.details ?? []).map((sub, subIndex) => {
    const subColumns = sub.columns.map((col, colIndex) =>
      compileColumn(sub.code, col, colIndex + 1),
    );
    return {
      role: 'Detail',
      code: sub.code,
      physicalName: toPhysicalName(formCode, sub.code),
      name: sub.name,
      sort: subIndex + 1,
      columns: subColumns,
    };
  });

  const tables = [mainTable, ...detailTables];
  const columns = tables.flatMap((t) => t.columns);

  return {
    formCode,
    formName,
    tables,
    columns,
  };
}

export function compileListConfig(design: FormDesign): ListConfig {
  const columns: ListColumnConfig[] = [];
  const searchFields: ListSearchFieldConfig[] = [];

  for (const field of design.main.fields) {
    const list = field.list;
    const show = list ? list.show : true;
    const search = list ? list.search : false;
    const sortable = list ? list.sortable : false;

    if (show) {
      columns.push({
        code: field.code,
        label: field.label,
        dataType: field.dataType,
        widget: field.widget,
        dictCode: field.dictCode,
        width: list?.width,
        sortable,
        search,
      });
    }

    if (search) {
      searchFields.push({
        code: field.code,
        label: field.label,
        dataType: field.dataType,
        widget: field.widget,
        dictCode: field.dictCode,
      });
    }
  }

  return {
    formCode: design.main.code,
    formName: design.main.name,
    columns,
    searchFields,
  };
}
