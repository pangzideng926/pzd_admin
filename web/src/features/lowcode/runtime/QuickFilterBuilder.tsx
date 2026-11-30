import { BookmarkPlus, Plus, RotateCcw, Search, Trash2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { SimpleSelect } from '@/components/ui/select';
import { SELECTION_CONTROLS } from '@/shared/lowcode';
import type {
  RuntimeConditionOp,
  RuntimeOptionItem,
} from '../api';
import {
  CONDITION_OPERATORS,
  nextQuickFilterRowId,
  type QuickFilterDraftRow,
  type QuickFilterOptionField,
} from './runtimeUtils';

export type { QuickFilterDraftRow, QuickFilterOptionField };

export interface QuickFilterBuilderProps {
  keyword: string;
  onKeywordChange: (keyword: string) => void;
  rows: QuickFilterDraftRow[];
  onRowsChange: (rows: QuickFilterDraftRow[]) => void;
  filterableFields: QuickFilterOptionField[];
  fieldOptionMap: ReadonlyMap<string, RuntimeOptionItem[]>;
  onSearch: () => void;
  onReset: () => void;
  onOpenSaveScheme: () => void;
}

/** 快速条件筛选器：支持关键字、多条件 AND 组合与 7 种操作符 */
export function QuickFilterBuilder({
  keyword,
  onKeywordChange,
  rows,
  onRowsChange,
  filterableFields,
  fieldOptionMap,
  onSearch,
  onReset,
  onOpenSaveScheme,
}: QuickFilterBuilderProps) {
  const fieldMap = new Map(filterableFields.map((f) => [f.code, f]));

  const handleAddRow = () => {
    const firstField = filterableFields[0];
    if (!firstField) {
      return;
    }
    const defaultOp: RuntimeConditionOp =
      firstField.dataType === 'string' || firstField.dataType === 'text'
        ? 'contains'
        : firstField.dataType === 'date' || firstField.dataType === 'datetime'
          ? 'between'
          : 'eq';
    onRowsChange([
      ...rows,
      {
        id: nextQuickFilterRowId(),
        field: firstField.code,
        op: defaultOp,
        value: '',
        valueEnd: '',
      },
    ]);
  };

  const updateRow = (
    id: string,
    patch: Partial<QuickFilterDraftRow>,
  ) => {
    onRowsChange(
      rows.map((r) => (r.id === id ? { ...r, ...patch } : r)),
    );
  };

  const removeRow = (id: string) => {
    onRowsChange(rows.filter((r) => r.id !== id));
  };

  const renderValueInput = (
    row: QuickFilterDraftRow,
    fieldDef: QuickFilterOptionField | undefined,
    isRangeEnd = false,
  ) => {
    const currentVal = isRangeEnd ? row.valueEnd : row.value;
    const setVal = (next: string) =>
      updateRow(row.id, isRangeEnd ? { valueEnd: next } : { value: next });

    if (!isRangeEnd && fieldDef?.isDocStatus) {
      return (
        <SimpleSelect
          aria-label="条件值"
          placeholder="选择单据状态"
          value={currentVal}
          onValueChange={setVal}
          className="h-8 w-36 text-xs"
          options={[
            { label: '待确认', value: '0' },
            { label: '已确认', value: '1' },
            { label: '已审核', value: '2' },
          ]}
        />
      );
    }

    if (
      !isRangeEnd &&
      fieldDef &&
      SELECTION_CONTROLS.has(fieldDef.control)
    ) {
      const opts = fieldOptionMap.get(fieldDef.code) ?? [];
      return (
        <SimpleSelect
          aria-label="条件值"
          placeholder={`请选择${fieldDef.label}`}
          value={currentVal}
          onValueChange={setVal}
          className="h-8 w-40 text-xs"
          options={opts.map((o) => ({ label: o.label, value: o.value }))}
        />
      );
    }

    if (
      !isRangeEnd &&
      fieldDef &&
      (fieldDef.dataType === 'bool' || fieldDef.control === 'switch')
    ) {
      return (
        <SimpleSelect
          aria-label="条件值"
          placeholder="请选择"
          value={currentVal}
          onValueChange={setVal}
          className="h-8 w-28 text-xs"
          options={[
            { label: '是', value: 'true' },
            { label: '否', value: 'false' },
          ]}
        />
      );
    }

    const inputType =
      fieldDef?.dataType === 'date' || fieldDef?.dataType === 'datetime'
        ? 'date'
        : fieldDef?.dataType === 'int' || fieldDef?.dataType === 'decimal'
          ? 'number'
          : 'text';

    return (
      <Input
        type={inputType}
        aria-label={isRangeEnd ? '结束值' : '条件值'}
        placeholder={isRangeEnd ? '结束值' : '请输入值'}
        value={currentVal}
        onChange={(e) => setVal(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') {
            onSearch();
          }
        }}
        className="h-8 w-36 text-xs"
      />
    );
  };

  return (
    <div className="space-y-2.5">
      <div className="flex flex-wrap items-center gap-2">
        <Input
          aria-label="关键字"
          placeholder="请输入关键字"
          value={keyword}
          onChange={(e) => onKeywordChange(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') {
              onSearch();
            }
          }}
          className="h-8 w-48 text-xs"
        />

        {filterableFields.length > 0 ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            className="h-8 px-2.5 text-xs"
            onClick={handleAddRow}
          >
            <Plus className="h-3.5 w-3.5" />
            添加条件
          </Button>
        ) : null}

        <Button
          type="button"
          size="sm"
          variant="secondary"
          className="h-8 text-xs"
          onClick={onSearch}
        >
          <Search className="h-3.5 w-3.5" />
          查询
        </Button>

        <Button
          type="button"
          size="sm"
          variant="ghost"
          className="h-8 text-xs"
          onClick={onReset}
        >
          <RotateCcw className="h-3.5 w-3.5" />
          重置
        </Button>

        <Button
          type="button"
          size="sm"
          variant="outline"
          className="h-8 text-xs"
          onClick={onOpenSaveScheme}
        >
          <BookmarkPlus className="h-3.5 w-3.5" />
          保存为方案
        </Button>
      </div>

      {rows.length > 0 ? (
        <div className="space-y-1.5 rounded-lg border border-border/70 bg-muted/20 p-2.5">
          {rows.map((row, idx) => {
            const fieldDef = fieldMap.get(row.field);
            return (
              <div
                key={row.id}
                data-testid={`quick-filter-row-${idx}`}
                className="flex flex-wrap items-center gap-2"
              >
                <span className="w-8 text-center text-[11px] font-medium text-muted-foreground">
                  {idx === 0 ? '条件' : '且'}
                </span>

                <SimpleSelect
                  aria-label={`筛选字段-${idx + 1}`}
                  value={row.field}
                  onValueChange={(nextField) =>
                    updateRow(row.id, {
                      field: nextField,
                      value: '',
                      valueEnd: '',
                    })
                  }
                  className="h-8 w-36 text-xs"
                  options={filterableFields.map((f) => ({
                    label: f.label,
                    value: f.code,
                  }))}
                />

                <SimpleSelect
                  aria-label={`筛选操作符-${idx + 1}`}
                  value={row.op}
                  onValueChange={(nextOp) =>
                    updateRow(row.id, {
                      op: nextOp as RuntimeConditionOp,
                      ...(nextOp === 'isEmpty' ? { value: '', valueEnd: '' } : {}),
                    })
                  }
                  className="h-8 w-28 text-xs"
                  options={CONDITION_OPERATORS}
                />

                {row.op === 'isEmpty' ? (
                  <span className="px-2 text-xs text-muted-foreground">
                    无需输入值
                  </span>
                ) : row.op === 'between' ? (
                  <div className="flex items-center gap-1.5">
                    {renderValueInput(row, fieldDef, false)}
                    <span className="text-xs text-muted-foreground">至</span>
                    {renderValueInput(row, fieldDef, true)}
                  </div>
                ) : (
                  renderValueInput(row, fieldDef, false)
                )}

                <Button
                  type="button"
                  size="icon-sm"
                  variant="ghost"
                  aria-label={`删除条件-${idx + 1}`}
                  onClick={() => removeRow(row.id)}
                  className="h-7 w-7 text-muted-foreground hover:text-destructive"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </Button>
              </div>
            );
          })}
        </div>
      ) : null}
    </div>
  );
}
