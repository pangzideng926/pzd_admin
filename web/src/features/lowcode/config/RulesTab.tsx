import { useMemo, useState } from 'react';
import { AlertTriangle, Calculator, Plus, ShieldCheck, Trash2 } from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { cn } from '@/lib/utils';
import {
  detectRuleCycles,
  type PageConfig,
  type Rule,
  type RuleScope,
  type RuleTrigger,
  type RuleType,
} from '@/shared/lowcode';
import { JsonLogicEditor } from './JsonLogicEditor';
import { SortableList } from './SortableList';
import { makeUniqueCode } from './defaults';

export interface RulesTabProps {
  config: PageConfig;
  onChange: (updater: (prev: PageConfig) => PageConfig) => void;
}

function formatScopeLabel(scope: RuleScope, config: PageConfig): string {
  if (scope === 'header') {
    return '单头';
  }
  const detail = config.details.find((d) => d.code === scope.detail);
  return detail ? `明细 · ${detail.title}` : `明细 · ${scope.detail}`;
}

function scopeToSelectValue(scope: RuleScope): string {
  return scope === 'header' ? 'header' : `detail:${scope.detail}`;
}

function selectValueToScope(val: string): RuleScope {
  if (val.startsWith('detail:')) {
    return { detail: val.slice('detail:'.length) };
  }
  return 'header';
}

/**
 * Tab 6: 计算与校验规则配置（支持拖拽排序、可视化公式/条件、JSON源码与循环依赖实时预警）
 */
export function RulesTab({ config, onChange }: RulesTabProps) {
  const [selectedRuleIdx, setSelectedRuleIdx] = useState(0);

  const rules = config.rules;
  const activeRule = rules[selectedRuleIdx] ?? null;

  const detectedCycles = useMemo(() => detectRuleCycles(rules), [rules]);

  const scopeOptions = useMemo(
    () => [
      { label: '单头 (header)', value: 'header' },
      ...config.details.map((d) => ({
        label: `明细表：${d.title} (${d.code})`,
        value: `detail:${d.code}`,
      })),
    ],
    [config.details],
  );

  const targetFieldOptions = useMemo(() => {
    if (!activeRule) return [];
    const fields =
      activeRule.scope === 'header'
        ? config.header.fields
        : (config.details.find(
            (d) =>
              typeof activeRule.scope === 'object' && d.code === activeRule.scope.detail,
          )?.fields ?? []);
    return fields.map((f) => ({
      label: `${f.label || f.code} (${f.code})`,
      value: f.code,
    }));
  }, [activeRule, config.header.fields, config.details]);

  const handleAddRule = (type: RuleType) => {
    const existingIds = new Set(rules.map((r) => r.id));
    const prefix = type === 'compute' ? 'calc' : 'val';
    const id = makeUniqueCode(`${prefix}_${rules.length + 1}`, existingIds);
    const defaultTarget =
      config.header.fields.find((f) => f.dataType === 'decimal' || f.dataType === 'int')?.code ??
      config.header.fields[0]?.code;

    const nextRule: Rule =
      type === 'compute'
        ? {
            id,
            type: 'compute',
            scope: 'header',
            target: defaultTarget,
            logic: { '+': [{ var: defaultTarget || 'total_amount' }, 0] },
          }
        : {
            id,
            type: 'validate',
            scope: 'header',
            trigger: 'save',
            message: '校验条件未满足',
            logic: { '>=': [{ var: 'doc_status' }, 0] },
          };

    onChange((prev) => ({
      ...prev,
      rules: [...prev.rules, nextRule],
    }));
    setSelectedRuleIdx(rules.length);
  };

  const handleUpdateRule = (idx: number, nextRule: Rule) => {
    onChange((prev) => ({
      ...prev,
      rules: prev.rules.map((r, i) => (i === idx ? nextRule : r)),
    }));
  };

  const handleRemoveRule = (idx: number) => {
    onChange((prev) => ({
      ...prev,
      rules: prev.rules.filter((_, i) => i !== idx),
    }));
    setSelectedRuleIdx((prev) => Math.max(0, Math.min(prev, rules.length - 2)));
  };

  return (
    <div className="space-y-4">
      {detectedCycles.length > 0 ? (
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle className="text-sm font-semibold">
            检测到计算规则存在循环依赖 ({detectedCycles.length})
          </AlertTitle>
          <AlertDescription className="text-xs">
            <p>存在循环依赖的规则将阻止页面发布，请调整相关计算公式：</p>
            <ul className="mt-1 list-disc space-y-0.5 pl-4 font-mono">
              {detectedCycles.map((cycle, idx) => (
                <li key={idx}>{cycle.join(' -> ')}</li>
              ))}
            </ul>
          </AlertDescription>
        </Alert>
      ) : null}

      <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
        {/* 左侧规则列表 */}
        <div className="space-y-2.5 xl:col-span-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <span className="text-sm font-semibold text-foreground">
              规则列表 ({rules.length})
            </span>
            <div className="flex items-center gap-1.5">
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => handleAddRule('compute')}
              >
                <Plus className="h-3 w-3" />
                添加计算规则
              </Button>
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => handleAddRule('validate')}
              >
                <Plus className="h-3 w-3" />
                添加校验规则
              </Button>
            </div>
          </div>

          {rules.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-12 text-center text-xs text-muted-foreground">
              暂无规则，点击上方按钮添加自动计算公式或保存校验规则。
            </div>
          ) : (
            <SortableList
              items={rules.map((r, idx) => ({
                id: `${idx}:${r.id}`,
                rule: r,
                idx,
              }))}
              onReorder={(reordered) => {
                onChange((prev) => ({
                  ...prev,
                  rules: reordered.map((r) => r.rule),
                }));
                setSelectedRuleIdx(0);
              }}
              renderItem={(item, idx, dragHandle) => {
                const selected = selectedRuleIdx === idx;
                const isCompute = item.rule.type === 'compute';
                return (
                  <div
                    className={cn(
                      'flex items-center gap-1.5 rounded-lg border px-2 py-2 transition-colors',
                      selected
                        ? 'border-primary bg-primary/5'
                        : 'border-border bg-card hover:bg-muted/40',
                    )}
                  >
                    {dragHandle}
                    <button
                      type="button"
                      className="min-w-0 flex-1 cursor-pointer text-left"
                      onClick={() => setSelectedRuleIdx(idx)}
                    >
                      <div className="flex items-center gap-1.5">
                        {isCompute ? (
                          <Calculator className="h-3.5 w-3.5 shrink-0 text-primary" />
                        ) : (
                          <ShieldCheck className="h-3.5 w-3.5 shrink-0 text-amber-600" />
                        )}
                        <span className="truncate text-xs font-medium text-foreground">
                          {isCompute
                            ? `计算 → ${item.rule.target || '(未选目标)'}`
                            : item.rule.message || '保存校验规则'}
                        </span>
                        <Badge
                          variant={isCompute ? 'info' : 'warning'}
                          className="shrink-0 px-1.5 py-0 text-[10px]"
                        >
                          {isCompute ? '计算' : '校验'}
                        </Badge>
                      </div>
                      <div className="truncate font-mono text-[11px] text-muted-foreground">
                        {item.rule.id} · {formatScopeLabel(item.rule.scope, config)}
                      </div>
                    </button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="h-6 w-6 shrink-0 text-destructive"
                      aria-label={`删除规则 ${item.rule.id}`}
                      onClick={() => handleRemoveRule(idx)}
                    >
                      <Trash2 className="h-3 w-3" />
                    </Button>
                  </div>
                );
              }}
            />
          )}
        </div>

        {/* 右侧规则编辑面板 */}
        <div className="rounded-xl border border-border bg-card p-4 xl:col-span-7">
          {!activeRule ? (
            <div className="py-14 text-center text-xs text-muted-foreground">
              请先添加或选择一条规则，配置作用范围、触发时机与 JSON Logic 表达式
            </div>
          ) : (
            <div className="space-y-4">
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                <div className="space-y-1.5">
                  <Label htmlFor="rule-id" className="text-xs">
                    规则标识 (id)
                  </Label>
                  <Input
                    id="rule-id"
                    aria-label="规则标识"
                    value={activeRule.id}
                    onChange={(e) =>
                      handleUpdateRule(selectedRuleIdx, {
                        ...activeRule,
                        id: e.target.value,
                      })
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="rule-type" className="text-xs">
                    规则类型
                  </Label>
                  <SimpleSelect
                    id="rule-type"
                    aria-label="规则类型"
                    value={activeRule.type}
                    onValueChange={(val) => {
                      const nextType = val as RuleType;
                      handleUpdateRule(selectedRuleIdx, {
                        ...activeRule,
                        type: nextType,
                        target:
                          nextType === 'compute'
                            ? activeRule.target ?? targetFieldOptions[0]?.value
                            : undefined,
                        trigger:
                          nextType === 'validate' ? activeRule.trigger ?? 'save' : undefined,
                        message:
                          nextType === 'validate'
                            ? activeRule.message ?? '校验条件未满足'
                            : undefined,
                      });
                    }}
                    options={[
                      { label: '自动计算 (compute)', value: 'compute' },
                      { label: '条件校验 (validate)', value: 'validate' },
                    ]}
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="rule-scope" className="text-xs">
                    作用范围 (scope)
                  </Label>
                  <SimpleSelect
                    id="rule-scope"
                    aria-label="规则作用范围"
                    value={scopeToSelectValue(activeRule.scope)}
                    onValueChange={(val) => {
                      const nextScope = selectValueToScope(val);
                      const nextFields =
                        nextScope === 'header'
                          ? config.header.fields
                          : (config.details.find(
                              (d) => typeof nextScope === 'object' && d.code === nextScope.detail,
                            )?.fields ?? []);
                      handleUpdateRule(selectedRuleIdx, {
                        ...activeRule,
                        scope: nextScope,
                        target:
                          activeRule.type === 'compute'
                            ? nextFields[0]?.code
                            : activeRule.target,
                      });
                    }}
                    options={scopeOptions}
                  />
                </div>
              </div>

              {activeRule.type === 'compute' ? (
                <div className="space-y-1.5">
                  <Label htmlFor="rule-target" className="text-xs">
                    赋值目标字段 (target) <span className="text-destructive">*</span>
                  </Label>
                  <SimpleSelect
                    id="rule-target"
                    aria-label="目标字段"
                    value={activeRule.target ?? ''}
                    placeholder="请选择要写入计算结果的字段"
                    onValueChange={(val) =>
                      handleUpdateRule(selectedRuleIdx, {
                        ...activeRule,
                        target: val,
                      })
                    }
                    options={
                      activeRule.target &&
                      !targetFieldOptions.some((o) => o.value === activeRule.target)
                        ? [
                            { label: activeRule.target, value: activeRule.target },
                            ...targetFieldOptions,
                          ]
                        : targetFieldOptions
                    }
                  />
                </div>
              ) : (
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                  <div className="space-y-1.5">
                    <Label htmlFor="rule-trigger" className="text-xs">
                      触发时机 (trigger)
                    </Label>
                    <SimpleSelect
                      id="rule-trigger"
                      aria-label="校验触发时机"
                      value={activeRule.trigger ?? 'save'}
                      onValueChange={(val) =>
                        handleUpdateRule(selectedRuleIdx, {
                          ...activeRule,
                          trigger: val as RuleTrigger,
                        })
                      }
                      options={[
                        { label: '仅保存时校验 (save)', value: 'save' },
                        { label: '值变更及保存时 (change)', value: 'change' },
                      ]}
                    />
                  </div>
                  <div className="space-y-1.5 sm:col-span-2">
                    <Label htmlFor="rule-message" className="text-xs">
                      校验失败提示文案 (message)
                    </Label>
                    <Input
                      id="rule-message"
                      aria-label="校验提示文案"
                      value={activeRule.message ?? ''}
                      placeholder="例如：交货日期不能早于订单日期"
                      onChange={(e) =>
                        handleUpdateRule(selectedRuleIdx, {
                          ...activeRule,
                          message: e.target.value,
                        })
                      }
                    />
                  </div>
                </div>
              )}

              <JsonLogicEditor
                key={`rule-${selectedRuleIdx}-${activeRule.type}`}
                idPrefix={`rule-${selectedRuleIdx}`}
                mode={activeRule.type === 'compute' ? 'compute' : 'condition'}
                value={activeRule.logic}
                scope={activeRule.scope}
                headerFields={config.header.fields}
                details={config.details}
                onChange={(logic) =>
                  handleUpdateRule(selectedRuleIdx, {
                    ...activeRule,
                    logic: logic ?? null,
                  })
                }
              />
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
