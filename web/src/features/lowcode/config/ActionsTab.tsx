import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Info, Plus, Puzzle, Trash2 } from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';
import {
  suggestFieldCode,
  type ActionPosition,
  type BuiltinActions,
  type CustomAction,
  type PageConfig,
} from '@/shared/lowcode';
import { lowcodeExtensibilityApi } from '../api';
import { JsonLogicEditor } from './JsonLogicEditor';
import { SortableList } from './SortableList';
import { makeUniqueCode } from './defaults';

export interface ActionsTabProps {
  config: PageConfig;
  onChange: (updater: (prev: PageConfig) => PageConfig) => void;
}

const BUILTIN_ACTION_ITEMS: ReadonlyArray<{
  key: keyof BuiltinActions;
  label: string;
  description: string;
  requiresAudit?: boolean;
}> = [
  { key: 'add', label: '新增', description: '工具栏新增按钮及新建表单入口' },
  { key: 'edit', label: '编辑', description: '列表行编辑操作及详情保存' },
  { key: 'delete', label: '删除', description: '工具栏批量删除与行内删除' },
  { key: 'export', label: '导出', description: '按当前条件导出 Excel (.xlsx) 或 CSV 文件' },
  { key: 'import', label: '导入', description: '从 Excel/CSV 批量导入数据并配置字段映射' },
  { key: 'print', label: '打印', description: '套打预览及打印数据接口调用' },
  {
    key: 'confirm',
    label: '确认 / 取消确认',
    description: '单据 0 ↔ 1 确认状态流转',
    requiresAudit: true,
  },
  {
    key: 'audit',
    label: '审核 / 反审核',
    description: '单据 1 ↔ 2 终审状态流转',
    requiresAudit: true,
  },
];

const POSITION_OPTIONS: ReadonlyArray<{ value: ActionPosition; label: string }> = [
  { value: 'listToolbar', label: '列表工具栏' },
  { value: 'row', label: '列表行操作' },
  { value: 'detailToolbar', label: '详情工具栏' },
];

/**
 * Tab 4: 操作配置（内置操作开关 + 可拖拽自定义操作 + 后端扩展点下拉选择）
 */
export function ActionsTab({ config, onChange }: ActionsTabProps) {
  const [selectedActionIdx, setSelectedActionIdx] = useState(0);
  const [newActionLabel, setNewActionLabel] = useState('');

  const extensibilityQuery = useQuery({
    queryKey: ['lowcode', 'extensibility'],
    queryFn: () => lowcodeExtensibilityApi.list(),
    staleTime: 60 * 1000,
  });

  const auditEnabled = config.basic.audit === 'confirmAudit';
  const customActions = config.actions.custom;
  const activeAction = customActions[selectedActionIdx] ?? null;

  const registeredActions = useMemo(
    () => extensibilityQuery.data?.actions ?? [],
    [extensibilityQuery.data],
  );

  const matchingHandlers = useMemo(() => {
    const handlers = extensibilityQuery.data?.handlers ?? [];
    const pageCode = config.basic.code?.trim().toLowerCase();
    return handlers.filter(
      (h) => h.pageCode === '*' || (pageCode && h.pageCode.toLowerCase() === pageCode),
    );
  }, [extensibilityQuery.data, config.basic.code]);

  const handlerSelectOptions = useMemo(() => {
    const opts = registeredActions.map((act) => ({
      value: act.code,
      label: `${act.label} (${act.code} · ${act.pageCode === '*' ? '全局' : act.pageCode})`,
    }));
    if (
      activeAction?.handler &&
      !registeredActions.some((a) => a.code === activeAction.handler)
    ) {
      opts.unshift({
        value: activeAction.handler,
        label: `未在注册表找到: ${activeAction.handler}`,
      });
    }
    return opts;
  }, [registeredActions, activeAction]);

  const handleToggleBuiltin = (key: keyof BuiltinActions, checked: boolean) => {
    onChange((prev) => ({
      ...prev,
      actions: {
        ...prev.actions,
        builtin: {
          ...prev.actions.builtin,
          [key]: checked,
        },
      },
    }));
  };

  const handleAddCustomAction = () => {
    const label = newActionLabel.trim() || `业务操作${customActions.length + 1}`;
    const existingCodes = new Set(customActions.map((a) => a.code));
    const code = makeUniqueCode(suggestFieldCode(label) || 'custom_action', existingCodes);
    const defaultHandler = registeredActions[0]?.code;

    const nextAction: CustomAction = {
      code,
      label,
      position: ['listToolbar'],
      multiple: true,
      ...(defaultHandler ? { handler: defaultHandler } : {}),
    };

    onChange((prev) => ({
      ...prev,
      actions: {
        ...prev.actions,
        custom: [...prev.actions.custom, nextAction],
      },
    }));
    setSelectedActionIdx(customActions.length);
    setNewActionLabel('');
  };

  const handleUpdateCustomAction = (idx: number, nextAction: CustomAction) => {
    onChange((prev) => ({
      ...prev,
      actions: {
        ...prev.actions,
        custom: prev.actions.custom.map((a, i) => (i === idx ? nextAction : a)),
      },
    }));
  };

  const handleRemoveCustomAction = (idx: number) => {
    onChange((prev) => ({
      ...prev,
      actions: {
        ...prev.actions,
        custom: prev.actions.custom.filter((_, i) => i !== idx),
      },
    }));
    setSelectedActionIdx((prev) => Math.max(0, Math.min(prev, customActions.length - 2)));
  };

  return (
    <div className="space-y-5">
      {/* 内置操作开关 */}
      <div className="space-y-3 rounded-xl border border-border bg-muted/20 p-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-semibold text-foreground">内置标准操作</h3>
            <p className="text-xs text-muted-foreground">
              控制列表页与详情页生成哪些默认按钮及对应的菜单权限标识
            </p>
          </div>
          <Badge variant={auditEnabled ? 'info' : 'secondary'}>
            审核模式：{auditEnabled ? '确认与审核 (confirmAudit)' : '无审核 (none)'}
          </Badge>
        </div>

        {!auditEnabled ? (
          <Alert>
            <Info className="h-4 w-4" />
            <AlertTitle className="text-xs font-semibold">
              “确认”与“审核”按钮依赖审核模式
            </AlertTitle>
            <AlertDescription className="text-xs">
              当前“基本信息 → 审核模式”为无审核流程 (none)，确认与审核开关已自动置灰；如需启用请先在基本信息中选择“确认与审核 (confirmAudit)”。
            </AlertDescription>
          </Alert>
        ) : null}

        <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2 lg:grid-cols-3">
          {BUILTIN_ACTION_ITEMS.map((item) => {
            const disabled = Boolean(item.requiresAudit && !auditEnabled);
            const checked =
              item.key === 'import'
                ? config.actions.builtin.import !== false
                : Boolean(config.actions.builtin[item.key]);
            return (
              <label
                key={item.key}
                className={cn(
                  'flex items-start justify-between gap-3 rounded-lg border border-border bg-background p-3 transition-colors',
                  disabled ? 'opacity-60' : 'cursor-pointer hover:bg-muted/30',
                )}
              >
                <div className="space-y-0.5">
                  <div className="flex items-center gap-1.5 text-xs font-medium text-foreground">
                    <span>{item.label}</span>
                    {item.requiresAudit ? (
                      <Badge variant="outline" className="px-1 py-0 text-[10px]">
                        需审核模式
                      </Badge>
                    ) : null}
                  </div>
                  <p className="text-[11px] text-muted-foreground">{item.description}</p>
                </div>
                <Switch
                  aria-label={`内置操作-${item.label}`}
                  checked={checked}
                  disabled={disabled}
                  onCheckedChange={(val) => handleToggleBuiltin(item.key, val)}
                />
              </label>
            );
          })}
        </div>
      </div>

      {/* 生命周期扩展点提示 */}
      {matchingHandlers.length > 0 ? (
        <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-card px-3.5 py-2.5 text-xs">
          <Puzzle className="h-4 w-4 text-primary" />
          <span className="font-medium text-foreground">已挂载后端生命周期处理器：</span>
          {matchingHandlers.map((h) => (
            <Badge key={`${h.pageCode}-${h.description}`} variant="info">
              {h.pageCode === '*' ? '全局' : h.pageCode} · {h.description}
            </Badge>
          ))}
        </div>
      ) : null}

      {/* 自定义业务操作（拖拽排序 + 详情编辑） */}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
        <div className="space-y-2.5 xl:col-span-5">
          <div className="flex items-center justify-between">
            <span className="text-sm font-semibold text-foreground">
              自定义业务操作 ({customActions.length})
            </span>
          </div>

          <div className="flex items-center gap-1.5">
            <Input
              aria-label="新增自定义操作名称"
              placeholder="输入按钮名称，如：重算金额"
              className="h-8 text-xs"
              value={newActionLabel}
              onChange={(e) => setNewActionLabel(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleAddCustomAction();
                }
              }}
            />
            <Button
              type="button"
              size="sm"
              className="shrink-0"
              onClick={handleAddCustomAction}
            >
              <Plus className="h-3.5 w-3.5" />
              添加操作
            </Button>
          </div>

          {customActions.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
              暂无自定义操作，点击上方“添加操作”绑定后端扩展动作。
            </div>
          ) : (
            <SortableList
              items={customActions.map((act, idx) => ({
                id: `${idx}:${act.code}`,
                act,
                idx,
              }))}
              onReorder={(reordered) => {
                onChange((prev) => ({
                  ...prev,
                  actions: {
                    ...prev.actions,
                    custom: reordered.map((r) => r.act),
                  },
                }));
                setSelectedActionIdx(0);
              }}
              renderItem={(item, idx, dragHandle) => {
                const selected = selectedActionIdx === idx;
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
                      onClick={() => setSelectedActionIdx(idx)}
                    >
                      <div className="flex items-center gap-1.5">
                        <span className="truncate text-xs font-medium text-foreground">
                          {item.act.label || '未命名操作'}
                        </span>
                        {item.act.standalone ? (
                          <Badge variant="info" className="px-1 py-0 text-[10px]">
                            独立权限
                          </Badge>
                        ) : null}
                        {item.act.handler ? (
                          <Badge variant="outline" className="px-1 py-0 font-mono text-[10px]">
                            {item.act.handler}
                          </Badge>
                        ) : null}
                      </div>
                      <div className="truncate font-mono text-[11px] text-muted-foreground">
                        {item.act.code} · {item.act.position.join(', ') || '未选择展示位置'}
                      </div>
                    </button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="h-6 w-6 shrink-0 text-destructive"
                      aria-label={`删除操作 ${item.act.label}`}
                      onClick={() => handleRemoveCustomAction(idx)}
                    >
                      <Trash2 className="h-3 w-3" />
                    </Button>
                  </div>
                );
              }}
            />
          )}
        </div>

        <div className="rounded-xl border border-border bg-card p-4 xl:col-span-7">
          {!activeAction ? (
            <div className="py-14 text-center text-xs text-muted-foreground">
              请先添加或选择一个自定义操作以配置展示位置、权限与后端处理器
            </div>
          ) : (
            <div className="space-y-4">
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="action-label" className="text-xs">
                    操作名称 <span className="text-destructive">*</span>
                  </Label>
                  <Input
                    id="action-label"
                    aria-label="自定义操作名称"
                    value={activeAction.label}
                    onChange={(e) => {
                      const nextLabel = e.target.value;
                      const prevSuggested = suggestFieldCode(activeAction.label);
                      const autoCode =
                        !activeAction.code || activeAction.code === prevSuggested;
                      handleUpdateCustomAction(selectedActionIdx, {
                        ...activeAction,
                        label: nextLabel,
                        code: autoCode
                          ? suggestFieldCode(nextLabel) || activeAction.code
                          : activeAction.code,
                      });
                    }}
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="action-code" className="text-xs">
                    操作编码 <span className="text-destructive">*</span>
                  </Label>
                  <Input
                    id="action-code"
                    aria-label="自定义操作编码"
                    value={activeAction.code}
                    placeholder="例如：recalculate"
                    onChange={(e) =>
                      handleUpdateCustomAction(selectedActionIdx, {
                        ...activeAction,
                        code: e.target.value,
                      })
                    }
                  />
                </div>
              </div>

              {/* 严格从 /api/v1/lc/extensibility 下拉选择 handler */}
              <div className="space-y-1.5">
                <Label htmlFor="action-handler" className="text-xs">
                  后端动作处理器 (handler)
                </Label>
                <SimpleSelect
                  id="action-handler"
                  aria-label="后端动作处理器"
                  allowClear
                  clearLabel="按操作编码自动匹配"
                  placeholder={
                    extensibilityQuery.isLoading
                      ? '正在加载已注册动作...'
                      : '请选择后端已注册的 IPageAction'
                  }
                  value={activeAction.handler ?? ''}
                  onValueChange={(val) =>
                    handleUpdateCustomAction(selectedActionIdx, {
                      ...activeAction,
                      handler: val || undefined,
                    })
                  }
                  options={handlerSelectOptions}
                />
                <p className="text-[11px] text-muted-foreground">
                  仅允许从后端 <code className="font-mono">/api/v1/lc/extensibility</code> 已注册动作中选择，严禁输入自由代码。
                </p>
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">展示位置</Label>
                <div className="flex flex-wrap gap-4 rounded-lg border border-border bg-muted/20 px-3 py-2">
                  {POSITION_OPTIONS.map((pos) => {
                    const checked = activeAction.position.includes(pos.value);
                    return (
                      <label
                        key={pos.value}
                        className="inline-flex cursor-pointer items-center gap-2 text-xs"
                      >
                        <Checkbox
                          checked={checked}
                          onCheckedChange={(isChecked) => {
                            const nextSet = new Set(activeAction.position);
                            if (isChecked === true) nextSet.add(pos.value);
                            else nextSet.delete(pos.value);
                            handleUpdateCustomAction(selectedActionIdx, {
                              ...activeAction,
                              position: Array.from(nextSet),
                            });
                          }}
                        />
                        <span>{pos.label}</span>
                      </label>
                    );
                  })}
                </div>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="flex items-center justify-between rounded-lg border border-border bg-muted/20 px-3 py-2">
                  <div className="space-y-0.5">
                    <span className="text-xs font-medium text-foreground">
                      允许批量多选执行
                    </span>
                    <p className="text-[11px] text-muted-foreground">
                      关闭后仅能勾选单条记录触发
                    </p>
                  </div>
                  <Switch
                    aria-label="允许批量多选执行"
                    checked={activeAction.multiple !== false}
                    onCheckedChange={(multiple) =>
                      handleUpdateCustomAction(selectedActionIdx, {
                        ...activeAction,
                        multiple,
                      })
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="action-confirm-text" className="text-xs">
                    二次确认提示文案
                  </Label>
                  <Input
                    id="action-confirm-text"
                    aria-label="二次确认提示文案"
                    placeholder="留空则直接执行，如：确认重算选中单据吗？"
                    value={activeAction.confirmText ?? ''}
                    onChange={(e) =>
                      handleUpdateCustomAction(selectedActionIdx, {
                        ...activeAction,
                        confirmText: e.target.value || undefined,
                      })
                    }
                  />
                </div>
              </div>

              <div className="space-y-1.5 rounded-lg border border-border bg-muted/20 px-3 py-2.5">
                <div className="flex items-center justify-between gap-3">
                  <div className="space-y-0.5">
                    <span className="text-xs font-medium text-foreground">
                      独立授权 (standalone)
                    </span>
                    <p className="text-[11px] text-muted-foreground">
                      {activeAction.standalone
                        ? `开启后将额外生成独立权限码 lc:${config.basic.code?.trim() || '{code}'}:action:${activeAction.code?.trim() || '{actionCode}'}，需同时拥有“更多功能 (other)”与该独立权限码方可执行`
                        : '关闭时仅受页面“更多功能 (other)”总开关控制，不单独生成独立权限列'}
                    </p>
                  </div>
                  <Switch
                    aria-label="独立授权"
                    checked={Boolean(activeAction.standalone)}
                    onCheckedChange={(standalone) =>
                      handleUpdateCustomAction(selectedActionIdx, {
                        ...activeAction,
                        standalone,
                      })
                    }
                  />
                </div>
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">按钮可见条件 (visibleWhen)</Label>
                <JsonLogicEditor
                  key={`action-vis-${selectedActionIdx}`}
                  idPrefix={`action-vis-${selectedActionIdx}`}
                  mode="condition"
                  allowClear
                  value={activeAction.visibleWhen}
                  headerFields={config.header.fields}
                  details={config.details}
                  onChange={(visibleWhen) =>
                    handleUpdateCustomAction(selectedActionIdx, {
                      ...activeAction,
                      visibleWhen,
                    })
                  }
                />
              </div>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
