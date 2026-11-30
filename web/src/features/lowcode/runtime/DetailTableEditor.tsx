import { RotateCcw } from 'lucide-react';
import {
  EditableGrid,
  type EditableGridColumn,
} from '@/components/common/EditableGrid';
import { Button } from '@/components/ui/button';
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from '@/components/ui/tooltip';
import {
  buildEvalData,
  evaluateCondition,
  type DetailTable,
  type FieldPermissionMode,
  type PageAction,
} from '@/shared/lowcode';
import type { RuntimeOptionItem, RuntimeRecord } from '../api';
import { FieldControl } from './FieldControl';
import {
  applySourceFill,
  buildDefaultFieldValue,
  computeDetailSummary,
  evaluateActionGate,
  getDetailFieldPermission,
  isDetailFieldWritebackProtected,
} from './runtimeUtils';

export interface DetailTableEditorProps {
  detail: DetailTable;
  rows: RuntimeRecord[];
  headerValues?: Record<string, unknown>;
  detailsMap?: Record<string, RuntimeRecord[]>;
  fieldPermissions?: Record<string, FieldPermissionMode>;
  writebackProtectedPaths?: ReadonlySet<string>;
  readOnly?: boolean;
  cellErrors?: Record<string, string>;
  onClearCellError?: (rowIndex: number, fieldCode: string) => void;
  revokeLineAction?: PageAction | null;
  pageCode?: string;
  canPerm?: (perm: string) => boolean;
  onRevokeLine?: (detailCode: string, lineId: string, rowIndex: number) => void;
  onChange: (nextRows: RuntimeRecord[]) => void;
}

/** 明细表行内编辑组件（基于 EditableGrid，支持空行/记录表/单元格错误高亮/撤销明细行） */
export function DetailTableEditor({
  detail,
  rows,
  headerValues,
  detailsMap,
  fieldPermissions,
  writebackProtectedPaths,
  readOnly = false,
  cellErrors,
  onClearCellError,
  revokeLineAction,
  pageCode,
  canPerm,
  onRevokeLine,
  onChange,
}: DetailTableEditorProps) {
  const isRecordTable = detail.kind === 'record';
  const effectiveReadOnly = readOnly || isRecordTable;

  const headerEvalData = buildEvalData(headerValues ?? {}, detailsMap ?? {});
  const visibleFields = detail.fields.filter(
    (f) =>
      getDetailFieldPermission(detail.code, f.code, fieldPermissions) !== 'Hidden' &&
      !evaluateCondition(f.form?.hiddenWhen, headerEvalData),
  );

  const handleAddRow = () => {
    if (effectiveReadOnly) {
      return;
    }
    const newRow: RuntimeRecord = {};
    for (const f of detail.fields) {
      const def = buildDefaultFieldValue(f);
      if (def !== undefined) {
        newRow[f.code] = def;
      }
    }
    onChange([...rows, newRow]);
  };

  const handleDeleteRows = (indices: number[]) => {
    if (effectiveReadOnly || indices.length === 0) {
      return;
    }
    const idxSet = new Set(indices);
    onChange(rows.filter((_, idx) => !idxSet.has(idx)));
  };

  const handleCellChange = (
    rowIndex: number,
    fieldCode: string,
    nextVal: unknown,
    matchedOption?: RuntimeOptionItem,
  ) => {
    if (effectiveReadOnly) {
      return;
    }
    onClearCellError?.(rowIndex, fieldCode);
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

  const columns: EditableGridColumn<RuntimeRecord>[] = visibleFields.map(
    (col) => ({
      key: col.code,
      title: col.label,
      required: col.required,
      minWidth: col.list?.width ?? 130,
      summary: col.list?.summary
        ? (gridRows) => computeDetailSummary(gridRows, col)
        : undefined,
      isCellHidden: (row) => {
        const rowEvalData = buildEvalData(
          headerValues ?? {},
          detailsMap ?? {},
          row,
        );
        return evaluateCondition(col.form?.hiddenWhen, rowEvalData);
      },
      renderCell: (row, rowIdx, { cellError, onKeyDown }) => {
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
        const cellReadOnly =
          effectiveReadOnly ||
          perm === 'ReadOnly' ||
          Boolean(col.form?.readonly) ||
          isDetailFieldWritebackProtected(
            detail.code,
            col,
            writebackProtectedPaths,
          ) ||
          evaluateCondition(col.form?.readonlyWhen, rowEvalData);
        return (
          <FieldControl
            field={col}
            compact
            invalid={Boolean(cellError)}
            isNew={!row.id}
            readOnly={cellReadOnly}
            formValues={{ ...(headerValues ?? {}), ...row }}
            ariaLabel={`${detail.title}-${col.label}-第${rowIdx + 1}行`}
            value={row[col.code]}
            onChange={(val, opt) =>
              handleCellChange(rowIdx, col.code, val, opt)
            }
            onKeyDown={onKeyDown}
          />
        );
      },
    }),
  );

  const showRevokeColumn =
    Boolean(revokeLineAction && onRevokeLine && pageCode && canPerm) &&
    rows.some((r) => r.id !== undefined && r.id !== null && String(r.id) !== '');

  return (
    <EditableGrid<RuntimeRecord>
      gridId={detail.code}
      columns={columns}
      rows={rows}
      kind={detail.kind ?? 'edit'}
      readOnly={effectiveReadOnly}
      allowAdd={detail.allowAdd}
      allowDelete={detail.allowDelete}
      minRows={detail.minRows}
      addLabel={`添加${detail.title}`}
      deleteLabel="删除选中"
      selectAllLabel={`全选${detail.title}`}
      selectRowLabel={(rowIdx) => `选择${detail.title}第 ${rowIdx + 1} 行`}
      cellErrors={cellErrors}
      onClearCellError={onClearCellError}
      onAddRow={handleAddRow}
      onDeleteRows={handleDeleteRows}
      renderRowActions={
        showRevokeColumn && revokeLineAction && onRevokeLine && pageCode && canPerm
          ? (row, rowIdx) => {
              const lineId =
                row.id !== undefined && row.id !== null ? String(row.id) : '';
              if (!lineId) {
                return null;
              }
              const gate = evaluateActionGate(
                pageCode,
                revokeLineAction,
                canPerm,
                [{ ...(headerValues ?? {}), ...row }],
              );
              if (!gate.visible) {
                return null;
              }
              const btn = (
                <Button
                  type="button"
                  size="sm"
                  variant="ghost"
                  disabled={!gate.enabled}
                  title={gate.disabledReason}
                  className="h-7 px-2 text-xs text-amber-700 hover:bg-amber-50"
                  onClick={() => onRevokeLine(detail.code, lineId, rowIdx)}
                >
                  <RotateCcw className="h-3 w-3" />
                  {revokeLineAction.label || '撤销'}
                </Button>
              );
              if (!gate.enabled && gate.disabledReason) {
                return (
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <span className="inline-flex" title={gate.disabledReason}>
                        {btn}
                      </span>
                    </TooltipTrigger>
                    <TooltipContent>{gate.disabledReason}</TooltipContent>
                  </Tooltip>
                );
              }
              return btn;
            }
          : undefined
      }
      emptyText={
        isRecordTable
          ? '暂无执行记录，请通过业务操作追加。'
          : `暂无明细行，${detail.allowAdd && !effectiveReadOnly ? '点击上方“添加”新增明细。' : '无数据。'}`
      }
    />
  );
}
