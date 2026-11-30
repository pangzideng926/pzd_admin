import { useRef, useState, type KeyboardEvent } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Table,
  TableBody,
  TableCell,
  TableFooter,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import {
  buildEvalData,
  evaluateCondition,
  type DetailTable,
  type FieldPermissionMode,
} from '@/shared/lowcode';
import type { RuntimeOptionItem, RuntimeRecord } from '../api';
import { FieldControl } from './FieldControl';
import {
  applySourceFill,
  buildDefaultFieldValue,
  computeDetailSummary,
  getDetailFieldPermission,
} from './runtimeUtils';

export interface DetailTableEditorProps {
  detail: DetailTable;
  rows: RuntimeRecord[];
  headerValues?: Record<string, unknown>;
  detailsMap?: Record<string, RuntimeRecord[]>;
  fieldPermissions?: Record<string, FieldPermissionMode>;
  readOnly?: boolean;
  onChange: (nextRows: RuntimeRecord[]) => void;
}

/** 明细表行内编辑组件（支持增行、勾选删行、Arrow 方向键导航、汇总行、动态显隐/只读、source.fill 自动带出） */
export function DetailTableEditor({
  detail,
  rows,
  headerValues,
  detailsMap,
  fieldPermissions,
  readOnly = false,
  onChange,
}: DetailTableEditorProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const [selectedIndices, setSelectedIndices] = useState<Set<number>>(new Set());

  const headerEvalData = buildEvalData(headerValues ?? {}, detailsMap ?? {});
  const visibleFields = detail.fields.filter(
    (f) =>
      getDetailFieldPermission(detail.code, f.code, fieldPermissions) !== 'Hidden' &&
      !evaluateCondition(f.form?.hiddenWhen, headerEvalData),
  );

  const hasSummary = visibleFields.some((f) => Boolean(f.list?.summary));

  const focusCell = (rowIndex: number, colIndex: number) => {
    const cell = containerRef.current?.querySelector<HTMLElement>(
      `[data-grid-cell="${detail.code}-${rowIndex}-${colIndex}"]`,
    );
    if (!cell) {
      return;
    }
    const focusable = cell.querySelector<HTMLElement>(
      'input:not([disabled]), textarea:not([disabled]), button:not([disabled]), [role="combobox"]:not([disabled]), [role="switch"]:not([disabled])',
    );
    focusable?.focus();
  };

  const handleCellKeyDown = (
    e: KeyboardEvent<HTMLElement>,
    rowIndex: number,
    colIndex: number,
  ) => {
    if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (rowIndex > 0) {
        focusCell(rowIndex - 1, colIndex);
      }
      return;
    }
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (rowIndex < rows.length - 1) {
        focusCell(rowIndex + 1, colIndex);
      }
      return;
    }
    if (e.key === 'ArrowLeft') {
      const target = e.target as HTMLInputElement | HTMLTextAreaElement;
      if (
        (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA') &&
        target.type !== 'number' &&
        target.type !== 'date' &&
        typeof target.selectionStart === 'number' &&
        target.selectionStart > 0
      ) {
        return;
      }
      e.preventDefault();
      if (colIndex > 0) {
        focusCell(rowIndex, colIndex - 1);
      }
      return;
    }
    if (e.key === 'ArrowRight') {
      const target = e.target as HTMLInputElement | HTMLTextAreaElement;
      if (
        (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA') &&
        target.type !== 'number' &&
        target.type !== 'date' &&
        typeof target.selectionStart === 'number' &&
        typeof target.value === 'string' &&
        target.selectionStart < target.value.length
      ) {
        return;
      }
      e.preventDefault();
      if (colIndex < visibleFields.length - 1) {
        focusCell(rowIndex, colIndex + 1);
      }
    }
  };

  const handleAddRow = () => {
    const newRow: RuntimeRecord = {};
    for (const f of detail.fields) {
      const def = buildDefaultFieldValue(f);
      if (def !== undefined) {
        newRow[f.code] = def;
      }
    }
    onChange([...rows, newRow]);
  };

  const handleDeleteSelected = () => {
    if (selectedIndices.size === 0) {
      return;
    }
    onChange(rows.filter((_, idx) => !selectedIndices.has(idx)));
    setSelectedIndices(new Set());
  };

  const handleCellChange = (
    rowIndex: number,
    fieldCode: string,
    nextVal: unknown,
    matchedOption?: RuntimeOptionItem,
  ) => {
    const fieldDef = detail.fields.find((f) => f.code === fieldCode);
    const updatedRows = rows.map((row, idx) => {
      if (idx !== rowIndex) {
        return row;
      }
      let nextRow: RuntimeRecord = { ...row, [fieldCode]: nextVal };
      if (fieldDef?.source && matchedOption) {
        nextRow = applySourceFill(nextRow, fieldDef.source, matchedOption);
      }
      return nextRow;
    });
    onChange(updatedRows);
  };

  const allSelected = rows.length > 0 && selectedIndices.size === rows.length;

  return (
    <div ref={containerRef} className="space-y-2.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2 text-xs text-muted-foreground">
          <span>共 {rows.length} 行</span>
          {detail.minRows && detail.minRows > 0 ? (
            <Badge variant="outline">最少 {detail.minRows} 行</Badge>
          ) : null}
          {selectedIndices.size > 0 ? (
            <span className="text-primary">已选 {selectedIndices.size} 行</span>
          ) : null}
        </div>

        {!readOnly ? (
          <div className="flex items-center gap-2">
            {detail.allowAdd ? (
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={handleAddRow}
              >
                <Plus className="h-3.5 w-3.5" />
                添加{detail.title}
              </Button>
            ) : null}
            {detail.allowDelete ? (
              <Button
                type="button"
                size="sm"
                variant="destructive"
                disabled={selectedIndices.size === 0}
                onClick={handleDeleteSelected}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除选中
              </Button>
            ) : null}
          </div>
        ) : null}
      </div>

      <div className="overflow-x-auto rounded-lg border border-border bg-card">
        <Table>
          <TableHeader>
            <TableRow className="hover:bg-transparent">
              {!readOnly && detail.allowDelete ? (
                <TableHead className="w-10">
                  <Checkbox
                    checked={allSelected}
                    aria-label={`全选${detail.title}`}
                    onCheckedChange={(checked) => {
                      if (checked === true) {
                        setSelectedIndices(new Set(rows.map((_, i) => i)));
                      } else {
                        setSelectedIndices(new Set());
                      }
                    }}
                  />
                </TableHead>
              ) : null}
              <TableHead className="w-12 text-center">序号</TableHead>
              {visibleFields.map((col) => (
                <TableHead
                  key={col.code}
                  style={{ minWidth: col.list?.width ?? 130 }}
                >
                  <span>{col.label}</span>
                  {col.required ? (
                    <span className="ml-0.5 text-destructive">*</span>
                  ) : null}
                </TableHead>
              ))}
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.length === 0 ? (
              <TableRow className="hover:bg-transparent">
                <TableCell
                  colSpan={visibleFields.length + (!readOnly && detail.allowDelete ? 2 : 1)}
                  className="py-8 text-center text-xs text-muted-foreground"
                >
                  暂无明细行，{detail.allowAdd && !readOnly ? '点击上方“添加”新增明细。' : '无数据。'}
                </TableCell>
              </TableRow>
            ) : (
              rows.map((row, rowIdx) => (
                <TableRow key={(row.id as string | undefined) ?? `row-${rowIdx}`}>
                  {!readOnly && detail.allowDelete ? (
                    <TableCell>
                      <Checkbox
                        checked={selectedIndices.has(rowIdx)}
                        aria-label={`选择${detail.title}第 ${rowIdx + 1} 行`}
                        onCheckedChange={(checked) => {
                          setSelectedIndices((prev) => {
                            const next = new Set(prev);
                            if (checked === true) {
                              next.add(rowIdx);
                            } else {
                              next.delete(rowIdx);
                            }
                            return next;
                          });
                        }}
                      />
                    </TableCell>
                  ) : null}
                  <TableCell className="text-center text-xs text-muted-foreground tabular-nums">
                    {rowIdx + 1}
                  </TableCell>
                  {visibleFields.map((col, colIdx) => {
                    const perm = getDetailFieldPermission(
                      detail.code,
                      col.code,
                      fieldPermissions,
                    );
                    const rowEvalData = buildEvalData(
                      headerValues ?? {},
                      detailsMap ?? {},
                      row,
                    );
                    const cellHidden = evaluateCondition(
                      col.form?.hiddenWhen,
                      rowEvalData,
                    );
                    const cellReadOnly =
                      readOnly ||
                      perm === 'ReadOnly' ||
                      evaluateCondition(col.form?.readonlyWhen, rowEvalData);
                    return (
                      <TableCell
                        key={col.code}
                        data-grid-cell={`${detail.code}-${rowIdx}-${colIdx}`}
                        className="p-1.5"
                      >
                        {cellHidden ? null : (
                          <FieldControl
                            field={col}
                            compact
                            isNew={!row.id}
                            readOnly={cellReadOnly}
                            formValues={{ ...(headerValues ?? {}), ...row }}
                            ariaLabel={`${detail.title}-${col.label}-第${rowIdx + 1}行`}
                            value={row[col.code]}
                            onChange={(val, opt) =>
                              handleCellChange(rowIdx, col.code, val, opt)
                            }
                            onKeyDown={(e) => handleCellKeyDown(e, rowIdx, colIdx)}
                          />
                        )}
                      </TableCell>
                    );
                  })}
                </TableRow>
              ))
            )}
          </TableBody>
          {hasSummary && rows.length > 0 ? (
            <TableFooter>
              <TableRow>
                {!readOnly && detail.allowDelete ? <TableCell /> : null}
                <TableCell className="text-center text-xs font-semibold">
                  汇总
                </TableCell>
                {visibleFields.map((col) => (
                  <TableCell
                    key={col.code}
                    className="text-xs font-semibold tabular-nums"
                  >
                    {col.list?.summary ? computeDetailSummary(rows, col) : ''}
                  </TableCell>
                ))}
              </TableRow>
            </TableFooter>
          ) : null}
        </Table>
      </div>
    </div>
  );
}
