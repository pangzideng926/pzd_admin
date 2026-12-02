import * as React from 'react';
import {
  flexRender,
  getCoreRowModel,
  getExpandedRowModel,
  getPaginationRowModel,
  getSortedRowModel,
  useReactTable,
  type Column,
  type ColumnDef,
  type ColumnOrderState,
  type ColumnPinningState,
  type ColumnSizingState,
  type ExpandedState,
  type Row,
  type RowSelectionState,
  type SortingState,
  type Table as TanStackTable,
  type VisibilityState,
} from '@tanstack/react-table';
import {
  ArrowDown,
  ArrowUp,
  ArrowUpDown,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Columns3,
  Inbox,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { SimpleSelect } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { cn } from '@/lib/utils';

export type { ColumnDef };

export interface DataTableProps<TData> {
  data: TData[];
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  columns: ColumnDef<TData, any>[];
  getRowId?: (row: TData, index: number) => string;
  loading?: boolean;
  emptyText?: React.ReactNode;
  // Pagination (server-side when onPageChange is provided; client-side otherwise)
  page?: number;
  pageSize?: number;
  total?: number;
  pageSizeOptions?: number[];
  showPagination?: boolean;
  onPageChange?: (page: number, pageSize: number) => void;
  // Sorting (server-side when onSortChange is provided; client-side otherwise)
  onSortChange?: (sortBy: string | undefined, sortDesc: boolean) => void;
  // Row selection
  enableRowSelection?: boolean;
  selectedRowKeys?: string[];
  onSelectionChange?: (keys: string[], rows: TData[]) => void;
  // Tree rows & custom expandable detail rows
  getSubRows?: (row: TData) => TData[] | undefined;
  renderExpandedRow?: (row: TData) => React.ReactNode;
  getRowCanExpand?: (row: TData) => boolean;
  defaultExpanded?: boolean;
  // Toolbars & column state
  searchSlot?: React.ReactNode;
  actionsSlot?: React.ReactNode;
  enableColumnVisibility?: boolean;
  footerSlot?: React.ReactNode | ((table: TanStackTable<TData>) => React.ReactNode);
  columnPinning?: ColumnPinningState;
  onColumnPinningChange?: (next: ColumnPinningState) => void;
  columnOrder?: ColumnOrderState;
  onColumnOrderChange?: (next: ColumnOrderState) => void;
  columnVisibility?: VisibilityState;
  onColumnVisibilityChange?: (next: VisibilityState) => void;
  columnSizing?: ColumnSizingState;
  onColumnSizingChange?: (next: ColumnSizingState) => void;
  enableColumnResizing?: boolean;
  renderHeaderExtra?: (column: Column<TData, unknown>) => React.ReactNode;
  className?: string;
}

function getPinningCellStyle<TData>(
  column: Column<TData, unknown>,
  isHeader = false,
): React.CSSProperties {
  const pinned = column.getIsPinned();
  if (!pinned) {
    return {};
  }
  return {
    position: 'sticky',
    left: pinned === 'left' ? `${column.getStart('left')}px` : undefined,
    right: pinned === 'right' ? `${column.getAfter('right')}px` : undefined,
    zIndex: isHeader ? 20 : 10,
  };
}

function defaultGetRowId<TData>(row: TData, index: number): string {
  if (row && typeof row === 'object' && 'id' in row) {
    const id = (row as { id?: string | number }).id;
    if (id !== undefined && id !== null) {
      return String(id);
    }
  }
  return String(index);
}

function flattenRows<TData>(
  rows: readonly TData[],
  getSubRows?: (row: TData) => TData[] | undefined,
): TData[] {
  if (!getSubRows) {
    return [...rows];
  }
  const all: TData[] = [];
  const walk = (list: readonly TData[]) => {
    for (const item of list) {
      all.push(item);
      const subs = getSubRows(item);
      if (subs?.length) {
        walk(subs);
      }
    }
  };
  walk(rows);
  return all;
}

export function DataTable<TData>({
  data,
  columns,
  getRowId = defaultGetRowId,
  loading = false,
  emptyText = '暂无数据',
  page,
  pageSize = 10,
  total,
  pageSizeOptions = [10, 20, 50, 100],
  showPagination = true,
  onPageChange,
  onSortChange,
  enableRowSelection,
  selectedRowKeys,
  onSelectionChange,
  getSubRows,
  renderExpandedRow,
  getRowCanExpand,
  defaultExpanded = false,
  searchSlot,
  actionsSlot,
  enableColumnVisibility = true,
  footerSlot,
  columnPinning,
  onColumnPinningChange,
  columnOrder,
  onColumnOrderChange,
  columnVisibility,
  onColumnVisibilityChange,
  columnSizing,
  onColumnSizingChange,
  enableColumnResizing = false,
  renderHeaderExtra,
  className,
}: DataTableProps<TData>) {
  const isManualPagination = Boolean(onPageChange);
  const isManualSorting = Boolean(onSortChange);
  const selectable = Boolean(
    enableRowSelection || selectedRowKeys !== undefined || onSelectionChange,
  );

  const [sorting, setSorting] = React.useState<SortingState>([]);
  const [internalColumnVisibility, setInternalColumnVisibility] =
    React.useState<VisibilityState>({});
  const [internalColumnPinning, setInternalColumnPinning] =
    React.useState<ColumnPinningState>({});
  const [internalColumnOrder, setInternalColumnOrder] =
    React.useState<ColumnOrderState>([]);
  const [internalColumnSizing, setInternalColumnSizing] =
    React.useState<ColumnSizingState>({});
  const [internalPagination, setInternalPagination] = React.useState({
    pageIndex: Math.max(0, (page ?? 1) - 1),
    pageSize,
  });
  const [internalSelection, setInternalSelection] = React.useState<RowSelectionState>({});
  const [expanded, setExpanded] = React.useState<ExpandedState>(
    defaultExpanded ? true : {},
  );

  const effectiveColumnVisibility = columnVisibility ?? internalColumnVisibility;
  const effectiveColumnPinning = columnPinning ?? internalColumnPinning;
  const effectiveColumnOrder = columnOrder ?? internalColumnOrder;
  const effectiveColumnSizing = columnSizing ?? internalColumnSizing;

  const controlledSelection = React.useMemo<RowSelectionState | undefined>(() => {
    if (!selectedRowKeys) {
      return undefined;
    }
    const map: RowSelectionState = {};
    for (const key of selectedRowKeys) {
      map[key] = true;
    }
    return map;
  }, [selectedRowKeys]);

  const rowSelectionState = controlledSelection ?? internalSelection;

  const currentPageIndex = isManualPagination
    ? Math.max(0, (page ?? 1) - 1)
    : internalPagination.pageIndex;
  const currentPageSize = isManualPagination ? pageSize : internalPagination.pageSize;

  const totalCount = isManualPagination ? (total ?? data.length) : data.length;
  const pageCount = Math.max(1, Math.ceil(totalCount / Math.max(1, currentPageSize)));

  const allFlatRows = React.useMemo(
    () => flattenRows(data, getSubRows),
    [data, getSubRows],
  );

  const resolvedColumns = React.useMemo(() => {
    const baseCols = [...columns];
    if (renderExpandedRow) {
      const expandCol: ColumnDef<TData, unknown> = {
        id: '__expand__',
        enableHiding: false,
        enableSorting: false,
        enableResizing: false,
        size: 38,
        header: () => null,
        cell: ({ row }) =>
          row.getCanExpand() ? (
            <button
              type="button"
              aria-label={row.getIsExpanded() ? '收起明细' : '展开明细'}
              onClick={row.getToggleExpandedHandler()}
              className="inline-flex h-6 w-6 cursor-pointer items-center justify-center rounded hover:bg-muted"
            >
              {row.getIsExpanded() ? (
                <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
              ) : (
                <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
              )}
            </button>
          ) : null,
      };
      baseCols.unshift(expandCol);
    }
    if (!selectable) {
      return baseCols;
    }
    const selectCol: ColumnDef<TData, unknown> = {
      id: '__select__',
      enableHiding: false,
      enableSorting: false,
      enableResizing: false,
      size: 40,
      header: ({ table }) => (
        <Checkbox
          checked={
            table.getIsAllPageRowsSelected()
              ? true
              : table.getIsSomePageRowsSelected()
                ? 'indeterminate'
                : false
          }
          onCheckedChange={(checked) =>
            table.toggleAllPageRowsSelected(checked === true)
          }
          aria-label="全选"
        />
      ),
      cell: ({ row }) => (
        <Checkbox
          checked={row.getIsSelected()}
          disabled={!row.getCanSelect()}
          onCheckedChange={(checked) => row.toggleSelected(checked === true)}
          aria-label={`选择行 ${row.id}`}
        />
      ),
    };
    return [selectCol, ...baseCols];
  }, [columns, renderExpandedRow, selectable]);

  const normalizedColumnOrder = React.useMemo(() => {
    if (!effectiveColumnOrder || effectiveColumnOrder.length === 0) {
      return effectiveColumnOrder;
    }
    const prefix: string[] = [];
    if (selectable && !effectiveColumnOrder.includes('__select__')) {
      prefix.push('__select__');
    }
    if (renderExpandedRow && !effectiveColumnOrder.includes('__expand__')) {
      prefix.push('__expand__');
    }
    return prefix.length > 0 ? [...prefix, ...effectiveColumnOrder] : effectiveColumnOrder;
  }, [effectiveColumnOrder, selectable, renderExpandedRow]);

  // eslint-disable-next-line react-hooks/incompatible-library
  const table = useReactTable({
    data,
    columns: resolvedColumns,
    getRowId,
    getSubRows,
    getRowCanExpand: renderExpandedRow
      ? (row) => (getRowCanExpand ? getRowCanExpand(row.original) : true)
      : undefined,
    enableColumnResizing,
    columnResizeMode: 'onChange',
    state: {
      sorting,
      columnVisibility: effectiveColumnVisibility,
      columnPinning: effectiveColumnPinning,
      columnOrder: normalizedColumnOrder,
      columnSizing: effectiveColumnSizing,
      rowSelection: rowSelectionState,
      expanded,
      pagination: {
        pageIndex: currentPageIndex,
        pageSize: currentPageSize,
      },
    },
    manualPagination: isManualPagination,
    pageCount: isManualPagination ? pageCount : undefined,
    manualSorting: isManualSorting,
    sortDescFirst: false,
    enableRowSelection: selectable,
    onSortingChange: (updater) => {
      const next = typeof updater === 'function' ? updater(sorting) : updater;
      setSorting(next);
      if (onSortChange) {
        const first = next[0];
        onSortChange(first?.id, Boolean(first?.desc));
      }
    },
    onColumnVisibilityChange: (updater) => {
      const next =
        typeof updater === 'function'
          ? updater(effectiveColumnVisibility)
          : updater;
      if (columnVisibility === undefined) {
        setInternalColumnVisibility(next);
      }
      onColumnVisibilityChange?.(next);
    },
    onColumnPinningChange: (updater) => {
      const next =
        typeof updater === 'function'
          ? updater(effectiveColumnPinning)
          : updater;
      if (columnPinning === undefined) {
        setInternalColumnPinning(next);
      }
      onColumnPinningChange?.(next);
    },
    onColumnOrderChange: (updater) => {
      const next =
        typeof updater === 'function'
          ? updater(effectiveColumnOrder)
          : updater;
      if (columnOrder === undefined) {
        setInternalColumnOrder(next);
      }
      onColumnOrderChange?.(next);
    },
    onColumnSizingChange: (updater) => {
      const next =
        typeof updater === 'function'
          ? updater(effectiveColumnSizing)
          : updater;
      if (columnSizing === undefined) {
        setInternalColumnSizing(next);
      }
      onColumnSizingChange?.(next);
    },
    onExpandedChange: setExpanded,
    onRowSelectionChange: (updater) => {
      const next =
        typeof updater === 'function' ? updater(rowSelectionState) : updater;
      if (!controlledSelection) {
        setInternalSelection(next);
      }
      if (onSelectionChange) {
        const keys = Object.keys(next).filter((k) => next[k]);
        const keySet = new Set(keys);
        const selectedRows = allFlatRows.filter((item, idx) =>
          keySet.has(getRowId(item, idx)),
        );
        onSelectionChange(keys, selectedRows);
      }
    },
    onPaginationChange: (updater) => {
      const current = { pageIndex: currentPageIndex, pageSize: currentPageSize };
      const next = typeof updater === 'function' ? updater(current) : updater;
      if (isManualPagination) {
        onPageChange?.(next.pageIndex + 1, next.pageSize);
      } else {
        setInternalPagination(next);
      }
    },
    getCoreRowModel: getCoreRowModel(),
    getSortedRowModel: isManualSorting ? undefined : getSortedRowModel(),
    getPaginationRowModel:
      showPagination && !isManualPagination ? getPaginationRowModel() : undefined,
    getExpandedRowModel:
      getSubRows || renderExpandedRow ? getExpandedRowModel() : undefined,
  });

  const rows = table.getRowModel().rows;
  const hideableColumns = table
    .getAllColumns()
    .filter((column) => column.getCanHide());

  const firstDataColumnId = resolvedColumns.find((c) => c.id !== '__select__')?.id ??
    (resolvedColumns.find((c) => c.id !== '__select__') as { accessorKey?: string } | undefined)
      ?.accessorKey;

  const renderTreeCellPrefix = (row: Row<TData>, columnId: string) => {
    if (!getSubRows || columnId !== firstDataColumnId) {
      return null;
    }
    const canExpand = row.getCanExpand();
    return (
      <span
        className="inline-flex items-center"
        style={{ paddingLeft: `${row.depth * 20}px` }}
      >
        {canExpand ? (
          <button
            type="button"
            aria-label={row.getIsExpanded() ? '折叠子行' : '展开子行'}
            onClick={row.getToggleExpandedHandler()}
            className="mr-1.5 inline-flex h-5 w-5 items-center justify-center rounded hover:bg-muted cursor-pointer"
          >
            {row.getIsExpanded() ? (
              <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
            ) : (
              <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
            )}
          </button>
        ) : (
          <span className="mr-1.5 inline-block h-5 w-5" />
        )}
      </span>
    );
  };

  const hasToolbar = Boolean(searchSlot || actionsSlot || enableColumnVisibility);
  const currentPage = currentPageIndex + 1;

  return (
    <div className={cn('space-y-3', className)}>
      {hasToolbar ? (
        <div className="flex flex-col gap-3 rounded-xl border border-border bg-card p-3.5 shadow-xs sm:flex-row sm:items-center sm:justify-between">
          <div className="flex flex-1 flex-wrap items-center gap-2">{searchSlot}</div>
          <div className="flex flex-wrap items-center gap-2">
            {actionsSlot}
            {enableColumnVisibility && hideableColumns.length > 0 ? (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button variant="outline" size="sm" className="gap-1.5">
                    <Columns3 className="h-3.5 w-3.5" />
                    列设置
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-44">
                  <DropdownMenuLabel>显示列</DropdownMenuLabel>
                  <DropdownMenuSeparator />
                  {hideableColumns.map((column) => {
                    const headerText =
                      typeof column.columnDef.header === 'string'
                        ? column.columnDef.header
                        : column.id;
                    return (
                      <DropdownMenuCheckboxItem
                        key={column.id}
                        checked={column.getIsVisible()}
                        onCheckedChange={(checked) =>
                          column.toggleVisibility(Boolean(checked))
                        }
                      >
                        {headerText}
                      </DropdownMenuCheckboxItem>
                    );
                  })}
                </DropdownMenuContent>
              </DropdownMenu>
            ) : null}
          </div>
        </div>
      ) : null}

      <div className="overflow-hidden rounded-xl border border-border bg-card shadow-xs">
        <Table
          style={
            enableColumnResizing
              ? { minWidth: '100%', width: table.getTotalSize() }
              : undefined
          }
        >
          <TableHeader>
            {table.getHeaderGroups().map((headerGroup) => (
              <TableRow key={headerGroup.id} className="hover:bg-transparent">
                {headerGroup.headers.map((header) => {
                  const canSort = header.column.getCanSort();
                  const sorted = header.column.getIsSorted();
                  const pinned = header.column.getIsPinned();
                  const pinningStyle = getPinningCellStyle(header.column, true);
                  const canResize = enableColumnResizing && header.column.getCanResize();
                  const widthStyle = enableColumnResizing
                    ? { width: header.getSize() }
                    : header.column.columnDef.size !== undefined
                      ? { width: header.column.columnDef.size }
                      : {};
                  return (
                    <TableHead
                      key={header.id}
                      data-pinned={pinned || undefined}
                      className={cn(
                        'relative whitespace-nowrap',
                        pinned && 'bg-muted/95 backdrop-blur-xs',
                        pinned === 'left' && 'shadow-[2px_0_4px_-2px_rgba(0,0,0,0.08)]',
                        pinned === 'right' && 'shadow-[-2px_0_4px_-2px_rgba(0,0,0,0.08)]',
                      )}
                      style={{
                        ...widthStyle,
                        ...pinningStyle,
                      }}
                    >
                      {header.isPlaceholder ? null : (
                        <div className="flex items-center gap-1">
                          {canSort ? (
                            <button
                              type="button"
                              onClick={header.column.getToggleSortingHandler()}
                              className="inline-flex items-center gap-1 font-semibold uppercase hover:text-foreground cursor-pointer"
                            >
                              {flexRender(
                                header.column.columnDef.header,
                                header.getContext(),
                              )}
                              {sorted === 'asc' ? (
                                <ArrowUp className="h-3.5 w-3.5 text-primary" />
                              ) : sorted === 'desc' ? (
                                <ArrowDown className="h-3.5 w-3.5 text-primary" />
                              ) : (
                                <ArrowUpDown className="h-3.5 w-3.5 opacity-45" />
                              )}
                            </button>
                          ) : (
                            flexRender(
                              header.column.columnDef.header,
                              header.getContext(),
                            )
                          )}
                          {renderHeaderExtra ? renderHeaderExtra(header.column) : null}
                        </div>
                      )}
                      {canResize ? (
                        <div
                          role="separator"
                          aria-orientation="vertical"
                          aria-label="调整列宽"
                          onMouseDown={header.getResizeHandler()}
                          onTouchStart={header.getResizeHandler()}
                          onClick={(e) => e.stopPropagation()}
                          className={cn(
                            'absolute top-1.5 right-0 bottom-1.5 w-1.5 cursor-col-resize select-none touch-none rounded hover:bg-primary/50',
                            header.column.getIsResizing() && 'bg-primary',
                          )}
                        />
                      ) : null}
                    </TableHead>
                  );
                })}
              </TableRow>
            ))}
          </TableHeader>
          {loading || rows.length > 0 ? (
            <TableBody>
              {loading
                ? Array.from({ length: Math.min(currentPageSize, 5) }).map((_, rowIdx) => (
                    <TableRow key={`skeleton-${rowIdx}`} className="hover:bg-transparent">
                      {table.getVisibleLeafColumns().map((col) => (
                        <TableCell key={col.id}>
                          <Skeleton className="h-5 w-full max-w-[180px]" />
                        </TableCell>
                      ))}
                    </TableRow>
                  ))
                : rows.map((row) => (
                    <React.Fragment key={row.id}>
                      <TableRow data-state={row.getIsSelected() ? 'selected' : undefined}>
                        {row.getVisibleCells().map((cell) => {
                          const pinned = cell.column.getIsPinned();
                          const pinningStyle = getPinningCellStyle(cell.column, false);
                          return (
                            <TableCell
                              key={cell.id}
                              data-pinned={pinned || undefined}
                              className={cn(
                                pinned && 'bg-card',
                                pinned === 'left' && 'shadow-[2px_0_4px_-2px_rgba(0,0,0,0.06)]',
                                pinned === 'right' && 'shadow-[-2px_0_4px_-2px_rgba(0,0,0,0.06)]',
                              )}
                              style={{
                                ...(enableColumnResizing ? { width: cell.column.getSize() } : {}),
                                ...pinningStyle,
                              }}
                            >
                              <div className="flex items-center">
                                {renderTreeCellPrefix(row, cell.column.id)}
                                <div className="min-w-0 flex-1">
                                  {flexRender(
                                    cell.column.columnDef.cell,
                                    cell.getContext(),
                                  )}
                                </div>
                              </div>
                            </TableCell>
                          );
                        })}
                      </TableRow>
                      {renderExpandedRow && row.getIsExpanded() ? (
                        <TableRow className="bg-muted/20 hover:bg-muted/20">
                          <TableCell
                            colSpan={Math.max(1, table.getVisibleLeafColumns().length)}
                            className="p-3"
                          >
                            {renderExpandedRow(row.original)}
                          </TableCell>
                        </TableRow>
                      ) : null}
                    </React.Fragment>
                  ))}
            </TableBody>
          ) : null}
          {footerSlot
            ? typeof footerSlot === 'function'
              ? footerSlot(table)
              : footerSlot
            : null}
        </Table>

        {!loading && rows.length === 0 ? (
          <div
            data-testid="datatable-empty-state"
            className="flex h-36 w-full flex-col items-center justify-center gap-2 text-center text-muted-foreground"
          >
            <Inbox className="h-8 w-8 opacity-40" />
            <span className="text-sm">{emptyText}</span>
          </div>
        ) : null}

        {showPagination ? (
          <div className="flex flex-col gap-2 border-t border-border bg-muted/20 px-4 py-2.5 text-xs text-muted-foreground sm:flex-row sm:items-center sm:justify-between">
            <div className="tabular-nums">
              共 <span className="font-medium text-foreground">{totalCount}</span> 条记录
              {selectable && Object.keys(rowSelectionState).filter((k) => rowSelectionState[k]).length > 0 ? (
                <span className="ml-2 text-primary">
                  已选{' '}
                  {
                    Object.keys(rowSelectionState).filter((k) => rowSelectionState[k])
                      .length
                  }{' '}
                  项
                </span>
              ) : null}
            </div>

            <div className="flex flex-wrap items-center gap-3">
              <div className="flex items-center gap-1.5">
                <span>每页</span>
                <SimpleSelect
                  aria-label="每页条数"
                  className="h-7 w-[92px] text-xs"
                  value={String(currentPageSize)}
                  onValueChange={(next) => {
                    const size = Number(next) || 10;
                    if (isManualPagination) {
                      onPageChange?.(1, size);
                    } else {
                      setInternalPagination({ pageIndex: 0, pageSize: size });
                    }
                  }}
                  options={pageSizeOptions.map((s) => ({
                    label: `${s} 条`,
                    value: String(s),
                  }))}
                />
              </div>

              <div className="flex items-center gap-1.5 tabular-nums">
                <Button
                  variant="outline"
                  size="icon-sm"
                  className="h-7 w-7"
                  aria-label="上一页"
                  disabled={currentPage <= 1}
                  onClick={() => {
                    if (isManualPagination) {
                      onPageChange?.(currentPage - 1, currentPageSize);
                    } else {
                      table.previousPage();
                    }
                  }}
                >
                  <ChevronLeft className="h-3.5 w-3.5" />
                </Button>
                <span className="px-1.5 text-foreground">
                  {currentPage} / {pageCount}
                </span>
                <Button
                  variant="outline"
                  size="icon-sm"
                  className="h-7 w-7"
                  aria-label="下一页"
                  disabled={currentPage >= pageCount}
                  onClick={() => {
                    if (isManualPagination) {
                      onPageChange?.(currentPage + 1, currentPageSize);
                    } else {
                      table.nextPage();
                    }
                  }}
                >
                  <ChevronRight className="h-3.5 w-3.5" />
                </Button>
              </div>
            </div>
          </div>
        ) : null}
      </div>
    </div>
  );
}
