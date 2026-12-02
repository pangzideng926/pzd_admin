import { useMemo, useState } from 'react';
import { ListPlus, RotateCcw } from 'lucide-react';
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
  extractVarRefsFromLogic,
  type DetailTable,
  type FieldPermissionMode,
  type PageAction,
  type RuleEvalContextOptions,
} from '@/shared/lowcode';
import type { RuntimeOptionItem, RuntimeRecord } from '../api';
import { FieldControl } from './FieldControl';
import { LookupModalDialog } from './LookupModalDialog';
import {
  applySourceFill,
  buildDefaultFieldValue,
  clearDependentFields,
  computeDetailSummary,
  evaluateActionGate,
  getDetailFieldPermission,
  isBlankDetailRow,
  isDetailFieldWritebackProtected,
  resolveDataSourceParams,
} from './runtimeUtils';

export interface DetailTableEditorProps {
  detail: DetailTable;
  rows: RuntimeRecord[];
  headerValues?: Record<string, unknown>;
  headerFieldCodes?: ReadonlySet<string>;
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
  headerEvalContext?: RuleEvalContextOptions;
  getRowEvalContext?: (row: RuntimeRecord) => RuleEvalContextOptions;
  onOptionRawSelected?: (
    fieldCode: string,
    value: unknown,
    raw: Record<string, unknown> | undefined,
  ) => void;
  onChange: (nextRows: RuntimeRecord[]) => void;
}

/** 明细表行内编辑组件（基于 EditableGrid，支持空行/记录表/单元格错误高亮/撤销明细行） */
export function DetailTableEditor({
  detail,
  rows,
  headerValues,
  headerFieldCodes,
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
  headerEvalContext,
  getRowEvalContext,
  onOptionRawSelected,
  onChange,
}: DetailTableEditorProps) {
  const isRecordTable = detail.kind === 'record';
  const effectiveReadOnly = readOnly || isRecordTable;
  const [batchModalOpen, setBatchModalOpen] = useState(false);

  const primaryLookupField = useMemo(() => {
    const isEditableField = (f: DetailTable['fields'][number]) => {
      const perm = getDetailFieldPermission(
        detail.code,
        f.code,
        fieldPermissions,
      );
      return perm !== 'Hidden' && perm !== 'ReadOnly' && !f.form?.readonly;
    };
    return (
      detail.fields.find(
        (f) =>
          f.control === 'lookup' &&
          f.source?.type === 'page' &&
          isEditableField(f),
      ) ??
      detail.fields.find(
        (f) =>
          f.control === 'lookup' &&
          f.source?.type === 'sql' &&
          isEditableField(f),
      )
    );
  }, [detail.fields, detail.code, fieldPermissions]);

  const batchModalParamMeta = useMemo(
    () =>
      resolveDataSourceParams(
        primaryLookupField?.source,
        headerValues,
        headerValues,
      ),
    [primaryLookupField, headerValues],
  );
  const canBatchSelect = Boolean(
    !effectiveReadOnly &&
      detail.allowAdd !== false &&
      primaryLookupField?.source,
  );
  const batchBlockedByParams = Boolean(
    primaryLookupField?.source &&
      (primaryLookupField.source.type === 'page' ||
        primaryLookupField.source.type === 'sql') &&
      primaryLookupField.source.requireParams &&
      batchModalParamMeta.missingRequiredParams.length > 0,
  );

  const handleConfirmBatchSelect = (selectedOptions: RuntimeOptionItem[]) => {
    if (!primaryLookupField?.source || selectedOptions.length === 0) {
      return;
    }
    const baseNonBlankRows = rows.filter((r) => !isBlankDetailRow(r, detail));
    const appendedRows: RuntimeRecord[] = selectedOptions.map((opt) => {
      const nextRow: RuntimeRecord = {};
      for (const f of detail.fields) {
        const defVal = buildDefaultFieldValue(f);
        if (defVal !== undefined) {
          nextRow[f.code] = defVal;
        }
      }
      const typedVal =
        primaryLookupField.dataType === 'int' &&
        /^\d+$/.test(String(opt.value))
          ? Number(opt.value)
          : opt.value;
      nextRow[primaryLookupField.code] = typedVal;
      onOptionRawSelected?.(primaryLookupField.code, typedVal, opt.raw);
      return applySourceFill(nextRow, primaryLookupField.source!, opt);
    });
    onChange([...baseNonBlankRows, ...appendedRows]);
  };

  const headerEvalData = buildEvalData(
    headerValues ?? {},
    detailsMap ?? {},
    undefined,
    headerEvalContext,
  );
  const detailFieldCodeSet = new Set(detail.fields.map((df) => df.code));
  const visibleFields = detail.fields.filter((f) => {
    if (
      getDetailFieldPermission(detail.code, f.code, fieldPermissions) ===
      'Hidden'
    ) {
      return false;
    }
    const hiddenLogic = f.form?.hiddenWhen;
    if (!hiddenLogic) {
      return true;
    }
    const usesRowContext = extractVarRefsFromLogic(hiddenLogic).some((ref) => {
      if (ref === 'line' || ref.startsWith('line.')) {
        return true;
      }
      if (ref.startsWith('ref.')) {
        const refField = ref.slice('ref.'.length).split('.')[0];
        return Boolean(
          refField &&
            detailFieldCodeSet.has(refField) &&
            !headerFieldCodes?.has(refField),
        );
      }
      return false;
    });
    if (usesRowContext) {
      return rows.some((row) => {
        const rowEvalData = buildEvalData(
          headerValues ?? {},
          detailsMap ?? {},
          row,
          getRowEvalContext?.(row),
        );
        return !evaluateCondition(hiddenLogic, rowEvalData);
      });
    }
    return !evaluateCondition(hiddenLogic, headerEvalData);
  });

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
    onOptionRawSelected?.(fieldCode, nextVal, matchedOption?.raw);
    const fieldDef = detail.fields.find((f) => f.code === fieldCode);
    const updatedRows = rows.map((row, idx) => {
      if (idx !== rowIndex) {
        return row;
      }
      let nextRow: RuntimeRecord = { ...row, [fieldCode]: nextVal };
      nextRow = clearDependentFields(
        nextRow,
        fieldCode,
        detail.fields,
        headerFieldCodes,
      );
      if (fieldDef?.source) {
        nextRow = applySourceFill(
          nextRow,
          fieldDef.source,
          matchedOption,
          nextVal === null,
        );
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
          getRowEvalContext?.(row),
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
          getRowEvalContext?.(row),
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
            headerValues={headerValues}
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
    <>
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
        toolbarExtra={
          canBatchSelect && primaryLookupField ? (
            <Button
              type="button"
              size="sm"
              variant="outline"
              disabled={batchBlockedByParams}
              onClick={() => setBatchModalOpen(true)}
            >
              <ListPlus className="h-3.5 w-3.5" />
              批量选择{primaryLookupField.label}
            </Button>
          ) : null
        }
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

      {canBatchSelect && primaryLookupField?.source ? (
        <LookupModalDialog
          open={batchModalOpen}
          onOpenChange={setBatchModalOpen}
          title={`批量选择${primaryLookupField.label}`}
          source={primaryLookupField.source}
          params={batchModalParamMeta.params}
          multiSelect
          onConfirmMulti={handleConfirmBatchSelect}
        />
      ) : null}
    </>
  );
}
