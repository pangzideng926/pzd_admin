import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  Eye,
  FileCode2,
  List,
  Plus,
  RefreshCw,
  ShieldAlert,
  Trash2,
} from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableFooter,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import {
  applyComputeRules,
  buildEvalData,
  evaluateCondition,
  evaluateValidateRules,
  type Field,
  type FieldPermissionMode,
  type PageConfig,
} from '@/shared/lowcode';
import { lowcodeFieldPermMatrixApi } from '../api';

export interface PreviewTabProps {
  selectedPageId: string | null;
  isCreatingNew: boolean;
  config: PageConfig;
  draftMatrix: Record<string, Record<string, FieldPermissionMode>>;
}

type PreviewSampleState = {
  header: Record<string, unknown>;
  details: Record<string, Record<string, unknown>[]>;
};

function generateFieldSampleValue(field: Field, rowIdx = 0): unknown {
  if (field.default?.type === 'const' && field.default.value !== undefined) {
    return field.default.value;
  }
  if (field.control === 'serial') {
    return `PO20261130000${rowIdx + 1}`;
  }
  if (field.control === 'switch' || field.dataType === 'bool') {
    return rowIdx % 2 === 0;
  }
  if (field.source?.type === 'options' && field.source.options.length > 0) {
    return field.source.options[0].value;
  }
  if (field.dataType === 'date') {
    if (field.code.includes('delivery')) return '2026-12-05';
    return '2026-11-30';
  }
  if (field.dataType === 'datetime') {
    return '2026-11-30T10:30';
  }
  if (field.dataType === 'int') {
    if (field.code.includes('qty') || field.code.includes('count')) {
      return rowIdx + 2;
    }
    return rowIdx + 1;
  }
  if (field.dataType === 'decimal') {
    if (field.code.includes('qty')) return rowIdx + 2;
    if (field.code.includes('price')) return 50 + rowIdx * 25;
    if (field.code.includes('rate')) return 0.9;
    if (field.code.includes('amount')) return 0;
    return 100;
  }
  if (field.code.includes('sku') || field.code.includes('code')) {
    return `MAT-00${rowIdx + 1}`;
  }
  if (field.code.includes('name')) {
    return rowIdx === 0 ? '示例名称' : `示例名称 ${rowIdx + 1}`;
  }
  return `${field.label || field.code}示例`;
}

function buildInitialSampleData(config: PageConfig): PreviewSampleState {
  const header: Record<string, unknown> = {
    doc_status: 0,
  };
  for (const field of config.header.fields) {
    header[field.code] = generateFieldSampleValue(field, 0);
  }

  const details: Record<string, Record<string, unknown>[]> = {};
  for (const detail of config.details) {
    const rowCount = Math.max(detail.minRows ?? 0, 2);
    const rows: Record<string, unknown>[] = [];
    for (let i = 0; i < rowCount; i++) {
      const row: Record<string, unknown> = {};
      for (const field of detail.fields) {
        row[field.code] = generateFieldSampleValue(field, i);
      }
      rows.push(row);
    }
    details[detail.code] = rows;
  }

  return { header, details };
}

function safeApplyCompute(
  config: PageConfig,
  sample: PreviewSampleState,
): { data: PreviewSampleState; error: string | null } {
  try {
    const computed = applyComputeRules(config, sample.header, sample.details);
    return { data: computed, error: null };
  } catch (err) {
    return {
      data: sample,
      error: err instanceof Error ? err.message : '计算规则执行失败',
    };
  }
}

/**
 * Tab 8: 交互式实时预览（支持示例数据自动计算、列表/详情切换与角色字段权限模拟）
 */
export function PreviewTab({
  selectedPageId,
  isCreatingNew,
  config,
  draftMatrix,
}: PreviewTabProps) {
  const [viewMode, setViewMode] = useState<'detail' | 'list'>('detail');
  const [selectedRoleKey, setSelectedRoleKey] = useState<string>('__ALL_EDITABLE__');
  const [showJsonSnapshot, setShowJsonSnapshot] = useState(false);

  const [sampleState, setSampleState] = useState<PreviewSampleState>(() =>
    buildInitialSampleData(config),
  );

  const matrixQuery = useQuery({
    queryKey: ['lowcode', 'page-field-perms', selectedPageId],
    queryFn: () => lowcodeFieldPermMatrixApi.get(selectedPageId!),
    enabled: !isCreatingNew && Boolean(selectedPageId),
  });

  const { data: computedSample, error: computeError } = useMemo(
    () => safeApplyCompute(config, sampleState),
    [config, sampleState],
  );

  const validateViolations = useMemo(
    () => evaluateValidateRules(config, computedSample.header, computedSample.details),
    [config, computedSample],
  );

  const roleOptions = useMemo(() => {
    const opts = [
      { label: '默认视图（全部可编辑）', value: '__ALL_EDITABLE__' },
      { label: '预设：只读审阅角色（全部只读）', value: '__PRESET_READONLY__' },
    ];
    for (const role of matrixQuery.data?.roles ?? []) {
      opts.push({
        label: `角色：${role.roleName} (${role.roleCode})`,
        value: `role:${role.roleId}`,
      });
    }
    return opts;
  }, [matrixQuery.data]);

  const activeRolePermissions = useMemo<Record<string, FieldPermissionMode>>(() => {
    if (selectedRoleKey === '__ALL_EDITABLE__') {
      return {};
    }
    if (selectedRoleKey === '__PRESET_READONLY__') {
      const map: Record<string, FieldPermissionMode> = {};
      for (const f of config.header.fields) {
        map[`header.${f.code}`] = 'ReadOnly';
      }
      for (const d of config.details) {
        for (const f of d.fields) {
          map[`details.${d.code}.${f.code}`] = 'ReadOnly';
        }
      }
      return map;
    }
    if (selectedRoleKey.startsWith('role:')) {
      const roleId = selectedRoleKey.slice('role:'.length);
      return {
        ...(matrixQuery.data?.matrix?.[roleId] ?? {}),
        ...(draftMatrix[roleId] ?? {}),
      };
    }
    return {};
  }, [selectedRoleKey, config, matrixQuery.data, draftMatrix]);

  const resolveFieldAccess = (
    fieldPath: string,
    field: Field,
    evalContext: Record<string, unknown>,
  ): { hidden: boolean; readOnly: boolean; permMode: FieldPermissionMode } => {
    const permMode = activeRolePermissions[fieldPath] ?? 'Editable';
    const dynamicHidden = evaluateCondition(field.form?.hiddenWhen, evalContext);
    const dynamicReadOnly = evaluateCondition(field.form?.readonlyWhen, evalContext);
    return {
      hidden: permMode === 'Hidden' || dynamicHidden,
      readOnly: permMode === 'ReadOnly' || dynamicReadOnly,
      permMode,
    };
  };

  const handleResetSample = () => {
    setSampleState(buildInitialSampleData(config));
  };

  const handleHeaderFieldChange = (fieldCode: string, nextVal: unknown) => {
    setSampleState((prev) => ({
      ...prev,
      header: {
        ...prev.header,
        [fieldCode]: nextVal,
      },
    }));
  };

  const handleDetailCellChange = (
    detailCode: string,
    rowIdx: number,
    fieldCode: string,
    nextVal: unknown,
  ) => {
    setSampleState((prev) => {
      const rows = [...(prev.details[detailCode] ?? [])];
      rows[rowIdx] = {
        ...(rows[rowIdx] ?? {}),
        [fieldCode]: nextVal,
      };
      return {
        ...prev,
        details: {
          ...prev.details,
          [detailCode]: rows,
        },
      };
    });
  };

  const handleAddDetailRow = (detailCode: string) => {
    const detail = config.details.find((d) => d.code === detailCode);
    if (!detail) return;
    setSampleState((prev) => {
      const existing = prev.details[detailCode] ?? [];
      const nextRow: Record<string, unknown> = {};
      for (const f of detail.fields) {
        nextRow[f.code] = generateFieldSampleValue(f, existing.length);
      }
      return {
        ...prev,
        details: {
          ...prev.details,
          [detailCode]: [...existing, nextRow],
        },
      };
    });
  };

  const handleRemoveDetailRow = (detailCode: string, rowIdx: number) => {
    setSampleState((prev) => ({
      ...prev,
      details: {
        ...prev.details,
        [detailCode]: (prev.details[detailCode] ?? []).filter((_, i) => i !== rowIdx),
      },
    }));
  };

  const headerEvalContext = useMemo(
    () => buildEvalData(computedSample.header, computedSample.details),
    [computedSample],
  );

  const visibleListColumns = useMemo(
    () =>
      config.header.fields.filter((f) => {
        if (!f.list?.show) return false;
        const perm = activeRolePermissions[`header.${f.code}`];
        return perm !== 'Hidden';
      }),
    [config.header.fields, activeRolePermissions],
  );

  const renderControlInput = (
    field: Field,
    value: unknown,
    readOnly: boolean,
    onValueChange: (val: unknown) => void,
    inputAriaLabel: string,
  ) => {
    if (field.control === 'switch' || field.dataType === 'bool') {
      return (
        <div className="flex h-8 items-center">
          <Switch
            aria-label={inputAriaLabel}
            checked={Boolean(value)}
            disabled={readOnly}
            onCheckedChange={onValueChange}
          />
        </div>
      );
    }

    if (field.control === 'textarea') {
      return (
        <Textarea
          aria-label={inputAriaLabel}
          rows={2}
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          onChange={(e) => onValueChange(e.target.value)}
        />
      );
    }

    if (field.source?.type === 'options' && field.source.options.length > 0) {
      return (
        <SimpleSelect
          aria-label={inputAriaLabel}
          className="h-8 text-xs"
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          onValueChange={onValueChange}
          options={field.source.options.map((o) => ({
            label: o.label,
            value: o.value,
          }))}
        />
      );
    }

    if (
      field.dataType === 'int' ||
      field.dataType === 'decimal' ||
      field.control === 'int' ||
      field.control === 'decimal' ||
      field.control === 'money'
    ) {
      return (
        <Input
          aria-label={inputAriaLabel}
          type="number"
          step={field.dataType === 'int' ? '1' : '0.01'}
          className="h-8 text-xs tabular-nums"
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          onChange={(e) => {
            const raw = e.target.value;
            onValueChange(raw === '' ? '' : Number(raw));
          }}
        />
      );
    }

    if (field.dataType === 'date' || field.control === 'date') {
      return (
        <Input
          aria-label={inputAriaLabel}
          type="date"
          className="h-8 text-xs"
          disabled={readOnly}
          value={value !== undefined && value !== null ? String(value) : ''}
          onChange={(e) => onValueChange(e.target.value)}
        />
      );
    }

    return (
      <Input
        aria-label={inputAriaLabel}
        className="h-8 text-xs"
        disabled={readOnly}
        value={value !== undefined && value !== null ? String(value) : ''}
        onChange={(e) => onValueChange(e.target.value)}
      />
    );
  };

  return (
    <div className="space-y-4">
      {/* 顶部控制栏：视图切换 + 模拟角色 + 重置示例数据 */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border bg-muted/20 p-3">
        <div className="flex flex-wrap items-center gap-3">
          <Segmented<'detail' | 'list'>
            size="sm"
            value={viewMode}
            onChange={setViewMode}
            options={[
              {
                label: (
                  <span className="inline-flex items-center gap-1">
                    <Eye className="h-3.5 w-3.5" />
                    详情预览
                  </span>
                ),
                value: 'detail',
              },
              {
                label: (
                  <span className="inline-flex items-center gap-1">
                    <List className="h-3.5 w-3.5" />
                    列表预览
                  </span>
                ),
                value: 'list',
              },
            ]}
          />

          <div className="flex items-center gap-2">
            <Label htmlFor="preview-role-select" className="shrink-0 text-xs">
              模拟角色权限
            </Label>
            <SimpleSelect
              id="preview-role-select"
              aria-label="模拟角色"
              className="h-8 w-56 text-xs"
              value={selectedRoleKey}
              onValueChange={setSelectedRoleKey}
              options={roleOptions}
            />
          </div>
        </div>

        <div className="flex items-center gap-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-8 text-xs"
            onClick={handleResetSample}
          >
            <RefreshCw className="h-3.5 w-3.5" />
            重新生成示例数据
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-8 text-xs"
            onClick={() => setShowJsonSnapshot((v) => !v)}
          >
            <FileCode2 className="h-3.5 w-3.5" />
            {showJsonSnapshot ? '隐藏 JSON' : '配置 JSON'}
          </Button>
        </div>
      </div>

      {computeError ? (
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle className="text-xs font-semibold">计算规则执行异常</AlertTitle>
          <AlertDescription className="text-xs">{computeError}</AlertDescription>
        </Alert>
      ) : null}

      {validateViolations.length > 0 ? (
        <Alert variant="destructive">
          <ShieldAlert className="h-4 w-4" />
          <AlertTitle className="text-xs font-semibold">
            当前示例数据触发 {validateViolations.length} 条校验规则提示
          </AlertTitle>
          <AlertDescription className="text-xs">
            <ul className="mt-1 list-disc space-y-0.5 pl-4">
              {validateViolations.map((v, idx) => (
                <li key={`${v.ruleId}-${idx}`}>
                  {v.rowIndex !== undefined ? `第 ${v.rowIndex + 1} 行：` : ''}
                  {v.message}
                </li>
              ))}
            </ul>
          </AlertDescription>
        </Alert>
      ) : null}

      {viewMode === 'detail' ? (
        <div className="space-y-4 rounded-xl border border-border bg-card p-4">
          <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border pb-3">
            <div className="flex items-center gap-2">
              <h3 className="text-sm font-semibold text-foreground">
                {config.basic.name || '未命名页面'}（详情预览）
              </h3>
              {config.basic.audit === 'confirmAudit' ? (
                <div className="flex items-center gap-1.5">
                  <span className="text-[11px] text-muted-foreground">模拟单据状态：</span>
                  <SimpleSelect
                    aria-label="模拟单据状态"
                    className="h-7 w-28 text-xs"
                    value={String(computedSample.header.doc_status ?? 0)}
                    onValueChange={(val) =>
                      handleHeaderFieldChange('doc_status', Number(val))
                    }
                    options={[
                      { label: '待确认 (0)', value: '0' },
                      { label: '已确认 (1)', value: '1' },
                      { label: '已审核 (2)', value: '2' },
                    ]}
                  />
                </div>
              ) : null}
            </div>
            <Badge variant="outline" className="text-[11px]">
              {config.header.columns} 列布局
            </Badge>
          </div>

          {/* 单头字段实时渲染与编辑 */}
          <div
            className={cn(
              'grid grid-cols-1 gap-3',
              config.header.columns === 1 && 'md:grid-cols-1',
              config.header.columns === 2 && 'md:grid-cols-2',
              config.header.columns === 3 && 'md:grid-cols-3',
              config.header.columns === 4 && 'md:grid-cols-4',
            )}
          >
            {config.header.fields.map((field) => {
              const access = resolveFieldAccess(
                `header.${field.code}`,
                field,
                headerEvalContext,
              );
              if (access.hidden) {
                return null;
              }
              const span = Math.min(field.form?.span ?? 1, config.header.columns);
              return (
                <div
                  key={field.code}
                  style={{ gridColumn: `span ${span} / span ${span}` }}
                  className="space-y-1"
                >
                  <div className="flex items-center justify-between gap-1">
                    <Label className="text-xs">
                      {field.label}
                      {field.required ? (
                        <span className="ml-0.5 text-destructive">*</span>
                      ) : null}
                    </Label>
                    {access.readOnly ? (
                      <Badge variant="secondary" className="px-1 py-0 text-[10px]">
                        只读
                      </Badge>
                    ) : null}
                  </div>
                  {renderControlInput(
                    field,
                    computedSample.header[field.code],
                    access.readOnly,
                    (val) => handleHeaderFieldChange(field.code, val),
                    `预览-${field.label}`,
                  )}
                </div>
              );
            })}
          </div>

          {/* 明细表实时渲染与计算 */}
          {config.details.map((detail) => {
            const rows = computedSample.details[detail.code] ?? [];
            return (
              <div
                key={detail.code}
                className="space-y-2 rounded-lg border border-border bg-muted/10 p-3"
              >
                <div className="flex items-center justify-between">
                  <div className="flex items-center gap-2">
                    <span className="text-xs font-semibold text-foreground">
                      {detail.title}
                    </span>
                    <Badge variant="outline" className="text-[10px]">
                      {rows.length} 行
                    </Badge>
                  </div>
                  {detail.allowAdd ? (
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="h-7 px-2 text-xs"
                      onClick={() => handleAddDetailRow(detail.code)}
                    >
                      <Plus className="h-3 w-3" />
                      添加示例行
                    </Button>
                  ) : null}
                </div>

                <div className="overflow-x-auto rounded border border-border bg-background">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead className="w-10 text-center">#</TableHead>
                        {detail.fields.map((col) => {
                          const perm =
                            activeRolePermissions[`details.${detail.code}.${col.code}`];
                          if (perm === 'Hidden') return null;
                          return (
                            <TableHead key={col.code} className="min-w-28">
                              {col.label}
                            </TableHead>
                          );
                        })}
                        {detail.allowDelete ? (
                          <TableHead className="w-16 text-center">操作</TableHead>
                        ) : null}
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {rows.map((row, rowIdx) => {
                        const rowCtx = buildEvalData(
                          computedSample.header,
                          computedSample.details,
                          row,
                        );
                        return (
                          <TableRow key={rowIdx}>
                            <TableCell className="text-center text-xs text-muted-foreground">
                              {rowIdx + 1}
                            </TableCell>
                            {detail.fields.map((col) => {
                              const access = resolveFieldAccess(
                                `details.${detail.code}.${col.code}`,
                                col,
                                rowCtx,
                              );
                              if (access.hidden) return null;
                              return (
                                <TableCell key={col.code} className="py-1.5">
                                  {renderControlInput(
                                    col,
                                    row[col.code],
                                    access.readOnly,
                                    (val) =>
                                      handleDetailCellChange(
                                        detail.code,
                                        rowIdx,
                                        col.code,
                                        val,
                                      ),
                                    `预览-${detail.code}-${rowIdx}-${col.label}`,
                                  )}
                                </TableCell>
                              );
                            })}
                            {detail.allowDelete ? (
                              <TableCell className="text-center">
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="icon-sm"
                                  className="h-7 w-7 text-destructive"
                                  aria-label={`删除预览行 ${rowIdx + 1}`}
                                  onClick={() => handleRemoveDetailRow(detail.code, rowIdx)}
                                >
                                  <Trash2 className="h-3.5 w-3.5" />
                                </Button>
                              </TableCell>
                            ) : null}
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                </div>
              </div>
            );
          })}
        </div>
      ) : (
        /* 列表视图预览 */
        <div className="space-y-3 rounded-xl border border-border bg-card p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-sm font-semibold text-foreground">
              {config.basic.name || '未命名页面'}（列表预览）
            </h3>
            <div className="flex flex-wrap items-center gap-1.5">
              {config.actions.builtin.add ? (
                <Badge variant="outline">新增</Badge>
              ) : null}
              {config.actions.builtin.export ? (
                <Badge variant="outline">导出</Badge>
              ) : null}
              {config.actions.builtin.print ? (
                <Badge variant="outline">打印</Badge>
              ) : null}
              {config.actions.custom
                .filter((a) => a.position.includes('listToolbar'))
                .map((a) => (
                  <Badge key={a.code} variant="info">
                    {a.label}
                  </Badge>
                ))}
            </div>
          </div>

          {visibleListColumns.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
              当前角色下没有可展示的列表列（请检查字段“列表展示”开关或角色隐藏权限）。
            </div>
          ) : (
            <div className="overflow-x-auto rounded-lg border border-border">
              <Table aria-label="列表预览表格">
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-10">
                      <Checkbox disabled aria-label="选择示例行" />
                    </TableHead>
                    <TableHead className="w-12">#</TableHead>
                    {visibleListColumns.map((col) => (
                      <TableHead key={col.code}>{col.label}</TableHead>
                    ))}
                    {config.basic.audit === 'confirmAudit' ? (
                      <TableHead>单据状态</TableHead>
                    ) : null}
                  </TableRow>
                </TableHeader>
                <TableBody>
                  <TableRow>
                    <TableCell>
                      <Checkbox disabled />
                    </TableCell>
                    <TableCell className="text-xs text-muted-foreground">1</TableCell>
                    {visibleListColumns.map((col) => {
                      const val = computedSample.header[col.code];
                      return (
                        <TableCell key={col.code} className="text-xs">
                          {typeof val === 'boolean'
                            ? val
                              ? '是'
                              : '否'
                            : val !== undefined && val !== null
                              ? String(val)
                              : '-'}
                        </TableCell>
                      );
                    })}
                    {config.basic.audit === 'confirmAudit' ? (
                      <TableCell>
                        <Badge variant="secondary">待确认</Badge>
                      </TableCell>
                    ) : null}
                  </TableRow>
                </TableBody>
                {visibleListColumns.some((col) => Boolean(col.list?.summary)) &&
                (config.basic.showPageSummary !== false ||
                  config.basic.showTotalSummary !== false) ? (
                  <TableFooter>
                    {config.basic.showPageSummary !== false ? (
                      <TableRow className="bg-muted/30">
                        <TableCell />
                        <TableCell className="text-xs font-semibold whitespace-nowrap">
                          本页合计
                        </TableCell>
                        {visibleListColumns.map((col) => (
                          <TableCell key={col.code} className="text-xs font-semibold tabular-nums">
                            {col.list?.summary
                              ? String(computedSample.header[col.code] ?? 0)
                              : ''}
                          </TableCell>
                        ))}
                        {config.basic.audit === 'confirmAudit' ? <TableCell /> : null}
                      </TableRow>
                    ) : null}
                    {config.basic.showTotalSummary !== false ? (
                      <TableRow className="bg-muted/50">
                        <TableCell />
                        <TableCell className="text-xs font-semibold text-primary whitespace-nowrap">
                          全部合计
                        </TableCell>
                        {visibleListColumns.map((col) => (
                          <TableCell
                            key={col.code}
                            className="text-xs font-semibold text-primary tabular-nums"
                          >
                            {col.list?.summary
                              ? String(computedSample.header[col.code] ?? 0)
                              : ''}
                          </TableCell>
                        ))}
                        {config.basic.audit === 'confirmAudit' ? <TableCell /> : null}
                      </TableRow>
                    ) : null}
                  </TableFooter>
                ) : null}
              </Table>
            </div>
          )}
        </div>
      )}

      {showJsonSnapshot ? (
        <div className="space-y-1.5">
          <div className="flex items-center gap-1.5 text-xs font-medium text-muted-foreground">
            <FileCode2 className="h-3.5 w-3.5" />
            <span>当前配置 JSON 快照（只读）</span>
          </div>
          <pre className="max-h-64 overflow-auto rounded-lg border border-border bg-muted/30 p-3 font-mono text-xs text-foreground">
            {JSON.stringify(config, null, 2)}
          </pre>
        </div>
      ) : null}
    </div>
  );
}
