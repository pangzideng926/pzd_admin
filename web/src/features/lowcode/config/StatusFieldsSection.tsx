import { useState } from 'react';
import { ArrowRight, Plus, Tag, Trash2 } from 'lucide-react';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { cn } from '@/lib/utils';
import {
  suggestFieldCode,
  type PageConfig,
  type StatusField,
  type StatusTransition,
  type StatusValue,
  type SystemPageSourceDescriptor,
} from '@/shared/lowcode';
import { JsonLogicEditor } from './JsonLogicEditor';
import { makeUniqueCode } from './defaults';

export interface StatusFieldsSectionProps {
  config: PageConfig;
  systemSource?: SystemPageSourceDescriptor | null;
  onChange: (updater: (prev: PageConfig) => PageConfig) => void;
}

const STATUS_COLOR_OPTIONS: ReadonlyArray<{
  value: string;
  label: string;
  badgeVariant: BadgeProps['variant'];
}> = [
  { value: 'secondary', label: '默认灰 (secondary)', badgeVariant: 'secondary' },
  { value: 'info', label: '信息蓝 (info)', badgeVariant: 'info' },
  { value: 'success', label: '成功绿 (success)', badgeVariant: 'success' },
  { value: 'warning', label: '预警黄 (warning)', badgeVariant: 'warning' },
  { value: 'destructive', label: '危险红 (destructive)', badgeVariant: 'destructive' },
  { value: 'purple', label: '高雅紫 (purple)', badgeVariant: 'purple' },
];

function resolveBadgeVariant(color?: string): BadgeProps['variant'] {
  const matched = STATUS_COLOR_OPTIONS.find((c) => c.value === color);
  return matched?.badgeVariant ?? 'outline';
}

/**
 * 自定义业务状态维护区块（Spec §7.16）
 * 挂载在基本信息页签，维护 statusFields[]（编码、标签、候选值+颜色、初始值、from->to 触发转换）
 */
export function StatusFieldsSection({
  config,
  systemSource,
  onChange,
}: StatusFieldsSectionProps) {
  const statusFields = config.statusFields ?? [];
  const [selectedIdx, setSelectedIdx] = useState(0);

  const activeStatus = statusFields[selectedIdx] ?? null;
  const isSystemStorage = config.basic.storage === 'system';
  const declaredSystemStatuses = systemSource?.statusFields ?? [];

  const updateStatusFields = (next: StatusField[]) => {
    onChange((prev) => ({
      ...prev,
      statusFields: next.length > 0 ? next : undefined,
    }));
  };

  const handleAddStatusField = (presetCode?: string) => {
    const existing = new Set(statusFields.map((s) => s.code));
    const code = presetCode
      ? makeUniqueCode(presetCode, existing)
      : makeUniqueCode('biz_status', existing);
    const nextItem: StatusField = {
      code,
      label: presetCode ? `状态 (${presetCode})` : `业务状态${statusFields.length + 1}`,
      values: [
        { code: 'pending', label: '待处理', color: 'secondary' },
        { code: 'done', label: '已完成', color: 'success' },
      ],
      initial: 'pending',
      transitions: [
        {
          from: ['pending'],
          to: 'done',
          by: { action: config.actions[0]?.code || 'confirm' },
        },
      ],
    };
    const nextList = [...statusFields, nextItem];
    updateStatusFields(nextList);
    setSelectedIdx(nextList.length - 1);
  };

  const handleUpdateAt = (idx: number, nextField: StatusField) => {
    updateStatusFields(statusFields.map((s, i) => (i === idx ? nextField : s)));
  };

  const handleRemoveAt = (idx: number) => {
    const next = statusFields.filter((_, i) => i !== idx);
    updateStatusFields(next);
    setSelectedIdx((prev) => Math.max(0, Math.min(prev, next.length - 1)));
  };

  const updateValues = (nextValues: StatusValue[]) => {
    if (!activeStatus) return;
    const validCodes = new Set(nextValues.map((v) => v.code));
    const nextInitial = validCodes.has(activeStatus.initial)
      ? activeStatus.initial
      : (nextValues[0]?.code ?? '');
    handleUpdateAt(selectedIdx, {
      ...activeStatus,
      values: nextValues,
      initial: nextInitial,
    });
  };

  const updateTransitions = (nextTransitions: StatusTransition[]) => {
    if (!activeStatus) return;
    handleUpdateAt(selectedIdx, {
      ...activeStatus,
      transitions: nextTransitions,
    });
  };

  return (
    <div className="space-y-3 rounded-xl border border-border bg-muted/20 p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="space-y-0.5">
          <div className="flex items-center gap-2">
            <Tag className="h-4 w-4 text-primary" />
            <h3 className="text-sm font-semibold text-foreground">
              自定义业务状态字段 ({statusFields.length})
            </h3>
          </div>
          <p className="text-xs text-muted-foreground">
            定义独立于单据审核状态 (doc_status) 的业务状态，支持候选值颜色、初始值与动作/条件触发流转
          </p>
        </div>
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={() => handleAddStatusField()}
        >
          <Plus className="h-3.5 w-3.5" />
          添加业务状态
        </Button>
      </div>

      {isSystemStorage && systemSource ? (
        <Alert variant="info">
          <AlertDescription className="flex flex-wrap items-center gap-2 text-xs">
            <span>
              当前系统数据源（<code className="font-mono">{systemSource.code}</code>）声明的状态字段：
            </span>
            {declaredSystemStatuses.length === 0 ? (
              <span className="text-muted-foreground">无可用系统状态字段</span>
            ) : (
              declaredSystemStatuses.map((sfCode) => {
                const exists = statusFields.some(
                  (s) => s.code.toLowerCase() === sfCode.toLowerCase(),
                );
                return (
                  <Button
                    key={sfCode}
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={exists}
                    className="h-6 px-2 font-mono text-[11px]"
                    onClick={() => handleAddStatusField(sfCode)}
                  >
                    + {sfCode}
                  </Button>
                );
              })
            )}
          </AlertDescription>
        </Alert>
      ) : null}

      {statusFields.length === 0 ? (
        <div className="rounded-lg border border-dashed border-border bg-background py-6 text-center text-xs text-muted-foreground">
          暂未配置自定义业务状态字段，点击右上角“添加业务状态”即可创建。
        </div>
      ) : (
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
          {/* 左侧状态列表 */}
          <div className="space-y-1.5 xl:col-span-4">
            {statusFields.map((sf, idx) => {
              const selected = idx === selectedIdx;
              return (
                <div
                  key={`${idx}-${sf.code}`}
                  className={cn(
                    'flex items-center gap-1.5 rounded-lg border px-2.5 py-2 transition-colors',
                    selected
                      ? 'border-primary bg-primary/5'
                      : 'border-border bg-card hover:bg-muted/40',
                  )}
                >
                  <button
                    type="button"
                    className="min-w-0 flex-1 cursor-pointer text-left"
                    onClick={() => setSelectedIdx(idx)}
                  >
                    <div className="flex items-center gap-1.5">
                      <span className="truncate text-xs font-medium text-foreground">
                        {sf.label || '未命名状态'}
                      </span>
                      <Badge variant="outline" className="px-1 py-0 text-[10px]">
                        {sf.values.length} 值
                      </Badge>
                    </div>
                    <div className="truncate font-mono text-[11px] text-muted-foreground">
                      {sf.code} · 初始: {sf.initial || '-'}
                    </div>
                  </button>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-sm"
                    className="h-6 w-6 shrink-0 text-destructive"
                    aria-label={`删除业务状态 ${sf.label || sf.code}`}
                    onClick={() => handleRemoveAt(idx)}
                  >
                    <Trash2 className="h-3 w-3" />
                  </Button>
                </div>
              );
            })}
          </div>

          {/* 右侧选中状态编辑器 */}
          {activeStatus ? (
            <div className="space-y-4 rounded-xl border border-border bg-card p-3.5 xl:col-span-8">
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                <div className="space-y-1">
                  <Label htmlFor="status-field-label" className="text-xs">
                    状态名称 <span className="text-destructive">*</span>
                  </Label>
                  <Input
                    id="status-field-label"
                    aria-label="状态名称"
                    value={activeStatus.label}
                    onChange={(e) => {
                      const nextLabel = e.target.value;
                      const prevSuggested = suggestFieldCode(activeStatus.label);
                      const autoCode =
                        !isSystemStorage &&
                        (!activeStatus.code || activeStatus.code === prevSuggested);
                      handleUpdateAt(selectedIdx, {
                        ...activeStatus,
                        label: nextLabel,
                        code: autoCode
                          ? suggestFieldCode(nextLabel) || activeStatus.code
                          : activeStatus.code,
                      });
                    }}
                  />
                </div>

                <div className="space-y-1">
                  <Label htmlFor="status-field-code" className="text-xs">
                    状态编码 <span className="text-destructive">*</span>
                  </Label>
                  <Input
                    id="status-field-code"
                    aria-label="状态编码"
                    value={activeStatus.code}
                    placeholder="例如：qc_status"
                    onChange={(e) =>
                      handleUpdateAt(selectedIdx, {
                        ...activeStatus,
                        code: e.target.value,
                      })
                    }
                  />
                </div>

                <div className="space-y-1">
                  <Label htmlFor="status-field-initial" className="text-xs">
                    初始状态值 <span className="text-destructive">*</span>
                  </Label>
                  <SimpleSelect
                    id="status-field-initial"
                    aria-label="初始状态值"
                    value={activeStatus.initial}
                    onValueChange={(val) =>
                      handleUpdateAt(selectedIdx, {
                        ...activeStatus,
                        initial: val,
                      })
                    }
                    options={activeStatus.values.map((v) => ({
                      label: `${v.label || v.code} (${v.code})`,
                      value: v.code,
                    }))}
                  />
                </div>
              </div>

              {/* 候选枚举值列表 */}
              <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-3">
                <div className="flex items-center justify-between">
                  <span className="text-xs font-semibold text-foreground">
                    候选状态值 ({activeStatus.values.length})
                  </span>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-7 px-2 text-xs"
                    onClick={() => {
                      const existingVals = new Set(activeStatus.values.map((v) => v.code));
                      const nextCode = makeUniqueCode(
                        `state_${activeStatus.values.length + 1}`,
                        existingVals,
                      );
                      updateValues([
                        ...activeStatus.values,
                        {
                          code: nextCode,
                          label: `状态${activeStatus.values.length + 1}`,
                          color: 'info',
                        },
                      ]);
                    }}
                  >
                    <Plus className="h-3 w-3" />
                    添加状态值
                  </Button>
                </div>

                <div className="space-y-1.5">
                  {activeStatus.values.map((val, vIdx) => (
                    <div key={vIdx} className="flex flex-wrap items-center gap-1.5">
                      <Input
                        aria-label={`状态值编码-${vIdx}`}
                        value={val.code}
                        placeholder="值编码"
                        className="h-7 w-28 font-mono text-xs"
                        onChange={(e) => {
                          const next = [...activeStatus.values];
                          next[vIdx] = { ...next[vIdx], code: e.target.value };
                          updateValues(next);
                        }}
                      />
                      <Input
                        aria-label={`状态值标签-${vIdx}`}
                        value={val.label}
                        placeholder="显示标签"
                        className="h-7 min-w-28 flex-1 text-xs"
                        onChange={(e) => {
                          const next = [...activeStatus.values];
                          next[vIdx] = { ...next[vIdx], label: e.target.value };
                          updateValues(next);
                        }}
                      />
                      <SimpleSelect
                        aria-label={`状态值颜色-${vIdx}`}
                        className="h-7 w-36 text-xs"
                        value={val.color || 'secondary'}
                        onValueChange={(color) => {
                          const next = [...activeStatus.values];
                          next[vIdx] = { ...next[vIdx], color };
                          updateValues(next);
                        }}
                        options={STATUS_COLOR_OPTIONS.map((c) => ({
                          label: c.label,
                          value: c.value,
                        }))}
                      />
                      <Badge variant={resolveBadgeVariant(val.color)} className="text-[10px]">
                        {val.label || val.code || '预览'}
                      </Badge>
                      <Button
                        type="button"
                        variant="ghost"
                        size="icon-sm"
                        className="h-7 w-7 shrink-0 text-destructive"
                        aria-label={`删除状态值 ${val.label || val.code}`}
                        onClick={() =>
                          updateValues(activeStatus.values.filter((_, i) => i !== vIdx))
                        }
                      >
                        <Trash2 className="h-3 w-3" />
                      </Button>
                    </div>
                  ))}
                </div>
              </div>

              {/* 状态流转规则 */}
              <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-3">
                <div className="flex items-center justify-between">
                  <span className="text-xs font-semibold text-foreground">
                    状态转换规则 ({activeStatus.transitions.length})
                  </span>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-7 px-2 text-xs"
                    onClick={() => {
                      const firstCode = activeStatus.values[0]?.code ?? '';
                      const lastCode =
                        activeStatus.values[activeStatus.values.length - 1]?.code ?? firstCode;
                      updateTransitions([
                        ...activeStatus.transitions,
                        {
                          from: firstCode ? [firstCode] : [],
                          to: lastCode,
                          by: { action: config.actions[0]?.code || 'confirm' },
                        },
                      ]);
                    }}
                  >
                    <Plus className="h-3 w-3" />
                    添加转换
                  </Button>
                </div>

                {activeStatus.transitions.length === 0 ? (
                  <p className="text-xs text-muted-foreground">
                    暂无状态转换规则，可点击“添加转换”定义 from → to 触发操作或条件。
                  </p>
                ) : (
                  <div className="space-y-2.5">
                    {activeStatus.transitions.map((tr, tIdx) => (
                      <div
                        key={tIdx}
                        className="space-y-2 rounded-lg border border-border bg-background p-2.5"
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div className="flex items-center gap-1.5 text-xs font-medium text-foreground">
                            <span>规则 #{tIdx + 1}</span>
                            <Badge variant="outline" className="font-mono text-[10px]">
                              {tr.from.join(',') || '?'}
                            </Badge>
                            <ArrowRight className="h-3 w-3 text-muted-foreground" />
                            <Badge variant="info" className="font-mono text-[10px]">
                              {tr.to || '?'}
                            </Badge>
                          </div>
                          <Button
                            type="button"
                            variant="ghost"
                            size="icon-sm"
                            className="h-6 w-6 text-destructive"
                            aria-label={`删除状态转换 ${tIdx + 1}`}
                            onClick={() =>
                              updateTransitions(
                                activeStatus.transitions.filter((_, i) => i !== tIdx),
                              )
                            }
                          >
                            <Trash2 className="h-3 w-3" />
                          </Button>
                        </div>

                        <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                          <div className="space-y-1 sm:col-span-2">
                            <span className="text-[11px] text-muted-foreground">
                              来源状态 (from，可多选)
                            </span>
                            <div className="flex flex-wrap gap-2.5 rounded-md border border-border px-2.5 py-1.5">
                              {activeStatus.values.map((v) => {
                                const checked = tr.from.includes(v.code);
                                return (
                                  <label
                                    key={v.code}
                                    className="inline-flex cursor-pointer items-center gap-1 text-xs"
                                  >
                                    <Checkbox
                                      checked={checked}
                                      onCheckedChange={(isChecked) => {
                                        const nextSet = new Set(tr.from);
                                        if (isChecked === true) nextSet.add(v.code);
                                        else nextSet.delete(v.code);
                                        const nextTransitions = [...activeStatus.transitions];
                                        nextTransitions[tIdx] = {
                                          ...tr,
                                          from: Array.from(nextSet),
                                        };
                                        updateTransitions(nextTransitions);
                                      }}
                                    />
                                    <span>{v.label || v.code}</span>
                                  </label>
                                );
                              })}
                            </div>
                          </div>

                          <div className="space-y-1">
                            <Label className="text-[11px]">目标状态 (to)</Label>
                            <SimpleSelect
                              aria-label={`转换目标状态-${tIdx}`}
                              className="h-8 text-xs"
                              value={tr.to}
                              onValueChange={(val) => {
                                const nextTransitions = [...activeStatus.transitions];
                                nextTransitions[tIdx] = { ...tr, to: val };
                                updateTransitions(nextTransitions);
                              }}
                              options={activeStatus.values.map((v) => ({
                                label: `${v.label || v.code} (${v.code})`,
                                value: v.code,
                              }))}
                            />
                          </div>
                        </div>

                        <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                          <div className="space-y-1">
                            <Label className="text-[11px]">触发操作编码 (by.action)</Label>
                            <Input
                              aria-label={`转换触发操作-${tIdx}`}
                              className="h-8 font-mono text-xs"
                              value={tr.by?.action ?? ''}
                              placeholder="例如：confirm 或 inspect_pass"
                              onChange={(e) => {
                                const nextTransitions = [...activeStatus.transitions];
                                nextTransitions[tIdx] = {
                                  ...tr,
                                  by: {
                                    ...tr.by,
                                    action: e.target.value || undefined,
                                  },
                                };
                                updateTransitions(nextTransitions);
                              }}
                            />
                          </div>
                          {config.actions.length > 0 ? (
                            <div className="space-y-1">
                              <Label className="text-[11px]">快速选择页面操作</Label>
                              <SimpleSelect
                                aria-label={`快速选择转换操作-${tIdx}`}
                                className="h-8 text-xs"
                                allowClear
                                clearLabel="清空选择"
                                value={
                                  config.actions.some((a) => a.code === tr.by?.action)
                                    ? (tr.by?.action ?? '')
                                    : ''
                                }
                                onValueChange={(val) => {
                                  const nextTransitions = [...activeStatus.transitions];
                                  nextTransitions[tIdx] = {
                                    ...tr,
                                    by: {
                                      ...tr.by,
                                      action: val || undefined,
                                    },
                                  };
                                  updateTransitions(nextTransitions);
                                }}
                                options={config.actions.map((a) => ({
                                  label: `${a.label} (${a.code})`,
                                  value: a.code,
                                }))}
                              />
                            </div>
                          ) : null}
                        </div>

                        <JsonLogicEditor
                          key={`status-tr-${selectedIdx}-${tIdx}`}
                          idPrefix={`status-tr-${selectedIdx}-${tIdx}`}
                          mode="condition"
                          allowClear
                          value={tr.by?.when}
                          headerFields={config.header.fields}
                          details={config.details}
                          statusFields={config.statusFields}
                          onChange={(when) => {
                            const nextTransitions = [...activeStatus.transitions];
                            nextTransitions[tIdx] = {
                              ...tr,
                              by: {
                                ...tr.by,
                                when,
                              },
                            };
                            updateTransitions(nextTransitions);
                          }}
                        />
                      </div>
                    ))}
                  </div>
                )}
              </div>
            </div>
          ) : null}
        </div>
      )}
    </div>
  );
}
