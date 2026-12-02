import { useState, type KeyboardEvent, type ReactNode } from 'react';
import { Lock, Plus, Trash2 } from 'lucide-react';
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
import { cn } from '@/lib/utils';

export interface EditableGridCellRenderHelpers {
  cellError?: string;
  clearCellError: () => void;
  onKeyDown: (e: KeyboardEvent<HTMLElement>) => void;
}

export interface EditableGridColumn<TRow extends Record<string, unknown>> {
  key: string;
  title: string;
  required?: boolean;
  minWidth?: number;
  summary?: (rows: readonly TRow[]) => ReactNode;
  isCellHidden?: (row: TRow, rowIndex: number) => boolean;
  renderCell: (
    row: TRow,
    rowIndex: number,
    helpers: EditableGridCellRenderHelpers,
  ) => ReactNode;
}

export interface EditableGridProps<TRow extends Record<string, unknown>> {
  gridId: string;
  columns: readonly EditableGridColumn<TRow>[];
  rows: readonly TRow[];
  getRowKey?: (row: TRow, rowIndex: number) => string;
  kind?: 'edit' | 'record';
  readOnly?: boolean;
  allowAdd?: boolean;
  allowDelete?: boolean;
  minRows?: number;
  addLabel?: string;
  deleteLabel?: string;
  selectAllLabel?: string;
  selectRowLabel?: (rowIndex: number) => string;
  emptyText?: ReactNode;
  cellErrors?: Record<string, string>;
  onClearCellError?: (rowIndex: number, fieldCode: string) => void;
  onAddRow?: () => void;
  onDeleteRows?: (indices: number[]) => void;
  toolbarExtra?: ReactNode;
  renderRowActions?: (row: TRow, rowIndex: number) => ReactNode;
  rowActionsHeader?: string;
  summaryLabel?: string;
  className?: string;
}

/** 通用可编辑网格组件（基于 shadcn Table，支持方向键导航、复选框删行、汇总行、单元格错误高亮与记录表只读模式） */
export function EditableGrid<TRow extends Record<string, unknown>>({
  gridId,
  columns,
  rows,
  getRowKey,
  kind = 'edit',
  readOnly = false,
  allowAdd = true,
  allowDelete = true,
  minRows,
  addLabel = '添加行',
  deleteLabel = '删除选中',
  selectAllLabel = '全选',
  selectRowLabel,
  emptyText,
  cellErrors,
  onClearCellError,
  onAddRow,
  onDeleteRows,
  toolbarExtra,
  renderRowActions,
  rowActionsHeader = '操作',
  summaryLabel = '汇总',
  className,
}: EditableGridProps<TRow>) {
  const [selectedIndices, setSelectedIndices] = useState<Set<number>>(new Set());

  const isRecordTable = kind === 'record';
  const effectiveReadOnly = readOnly || isRecordTable;
  const canAdd = !effectiveReadOnly && allowAdd && Boolean(onAddRow);
  const canDelete = !effectiveReadOnly && allowDelete && Boolean(onDeleteRows);
  const hasRowActions = Boolean(renderRowActions);
  const hasSummary = columns.some((col) => Boolean(col.summary));

  const validSelectedIndices = new Set(
    Array.from(selectedIndices).filter((idx) => idx >= 0 && idx < rows.length),
  );

  const focusCell = (
    rootEl: HTMLElement | null,
    rowIndex: number,
    colIndex: number,
  ) => {
    const cell = rootEl?.querySelector<HTMLElement>(
      `[data-grid-cell="${gridId}-${rowIndex}-${colIndex}"]`,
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
    const rootEl = e.currentTarget.closest<HTMLElement>('[data-editable-grid]');
    if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (rowIndex > 0) {
        focusCell(rootEl, rowIndex - 1, colIndex);
      }
      return;
    }
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (rowIndex < rows.length - 1) {
        focusCell(rootEl, rowIndex + 1, colIndex);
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
        focusCell(rootEl, rowIndex, colIndex - 1);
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
      if (colIndex < columns.length - 1) {
        focusCell(rootEl, rowIndex, colIndex + 1);
      }
    }
  };

  const handleDeleteSelected = () => {
    if (validSelectedIndices.size === 0 || !onDeleteRows) {
      return;
    }
    onDeleteRows(Array.from(validSelectedIndices).sort((a, b) => a - b));
    setSelectedIndices(new Set());
  };

  const allSelected =
    rows.length > 0 && validSelectedIndices.size === rows.length;
  const colSpanCount =
    columns.length + (canDelete ? 2 : 1) + (hasRowActions ? 1 : 0);

  return (
    <div data-editable-grid={gridId} className={cn('space-y-2.5', className)}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
          <span>共 {rows.length} 行</span>
          {isRecordTable ? (
            <Badge variant="info" className="gap-1">
              <Lock className="h-3 w-3" />
              记录表（仅操作追加）
            </Badge>
          ) : null}
          {minRows && minRows > 0 ? (
            <Badge variant="outline">最少 {minRows} 行</Badge>
          ) : null}
          {validSelectedIndices.size > 0 ? (
            <span className="text-primary">已选 {validSelectedIndices.size} 行</span>
          ) : null}
        </div>

        {!effectiveReadOnly ? (
          <div className="flex items-center gap-2">
            {canAdd ? (
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={onAddRow}
              >
                <Plus className="h-3.5 w-3.5" />
                {addLabel}
              </Button>
            ) : null}
            {toolbarExtra}
            {canDelete ? (
              <Button
                type="button"
                size="sm"
                variant="destructive"
                disabled={validSelectedIndices.size === 0}
                onClick={handleDeleteSelected}
              >
                <Trash2 className="h-3.5 w-3.5" />
                {deleteLabel}
              </Button>
            ) : null}
          </div>
        ) : null}
      </div>

      <div className="overflow-x-auto rounded-lg border border-border bg-card">
        <Table>
          <TableHeader>
            <TableRow className="hover:bg-transparent">
              {canDelete ? (
                <TableHead className="w-10">
                  <Checkbox
                    checked={allSelected}
                    aria-label={selectAllLabel}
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
              {columns.map((col) => (
                <TableHead
                  key={col.key}
                  style={{ minWidth: col.minWidth ?? 130 }}
                >
                  <span>{col.title}</span>
                  {col.required ? (
                    <span className="ml-0.5 text-destructive">*</span>
                  ) : null}
                </TableHead>
              ))}
              {hasRowActions ? (
                <TableHead className="w-24 text-center">
                  {rowActionsHeader}
                </TableHead>
              ) : null}
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.length === 0 ? (
              <TableRow className="hover:bg-transparent">
                <TableCell
                  colSpan={colSpanCount}
                  className="py-8 text-center text-xs text-muted-foreground"
                >
                  {emptyText ??
                    (isRecordTable
                      ? '暂无执行记录，请通过业务操作追加。'
                      : canAdd
                        ? '暂无明细行，点击上方添加按钮新增明细。'
                        : '暂无数据。')}
                </TableCell>
              </TableRow>
            ) : (
              rows.map((row, rowIdx) => {
                const key = getRowKey
                  ? getRowKey(row, rowIdx)
                  : ((row.id as string | undefined) ?? `row-${rowIdx}`);
                return (
                  <TableRow key={key}>
                    {canDelete ? (
                      <TableCell>
                        <Checkbox
                          checked={validSelectedIndices.has(rowIdx)}
                          aria-label={
                            selectRowLabel
                              ? selectRowLabel(rowIdx)
                              : `选择第 ${rowIdx + 1} 行`
                          }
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
                    {columns.map((col, colIdx) => {
                      const errorKey = `${rowIdx}.${col.key}`;
                      const cellError = cellErrors?.[errorKey];
                      const hidden = col.isCellHidden?.(row, rowIdx) ?? false;
                      return (
                        <TableCell
                          key={col.key}
                          data-grid-cell={`${gridId}-${rowIdx}-${colIdx}`}
                          data-cell-error={cellError ? 'true' : undefined}
                          className={cn(
                            'p-1.5 align-top',
                            cellError && 'bg-destructive/5',
                          )}
                        >
                          {hidden ? null : (
                            <div
                              className={cn(
                                cellError &&
                                  'rounded-md ring-1 ring-destructive/80',
                              )}
                            >
                              {col.renderCell(row, rowIdx, {
                                cellError,
                                clearCellError: () =>
                                  onClearCellError?.(rowIdx, col.key),
                                onKeyDown: (e) =>
                                  handleCellKeyDown(e, rowIdx, colIdx),
                              })}
                            </div>
                          )}
                          {cellError ? (
                            <p
                              role="alert"
                              className="mt-0.5 text-[11px] leading-tight text-destructive"
                            >
                              {cellError}
                            </p>
                          ) : null}
                        </TableCell>
                      );
                    })}
                    {hasRowActions ? (
                      <TableCell className="text-center">
                        {renderRowActions?.(row, rowIdx)}
                      </TableCell>
                    ) : null}
                  </TableRow>
                );
              })
            )}
          </TableBody>
          {hasSummary && rows.length > 0 ? (
            <TableFooter>
              <TableRow>
                {canDelete ? <TableCell /> : null}
                <TableCell className="text-center text-xs font-semibold">
                  {summaryLabel}
                </TableCell>
                {columns.map((col) => (
                  <TableCell
                    key={col.key}
                    className="text-xs font-semibold tabular-nums"
                  >
                    {col.summary ? col.summary(rows) : ''}
                  </TableCell>
                ))}
                {hasRowActions ? <TableCell /> : null}
              </TableRow>
            </TableFooter>
          ) : null}
        </Table>
      </div>
    </div>
  );
}
