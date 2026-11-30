import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Info, Lock, Plus, Puzzle, RotateCcw, Trash2 } from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import {
  SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS,
  suggestFieldCode,
  type ActionFieldMap,
  type ActionScope,
  type PageAction,
  type PageActionStyle,
  type PageConfig,
  type StandardPermissionAction,
  type SystemPageSourceDescriptor,
} from '@/shared/lowcode';
import { lowcodeExtensibilityApi } from '../api';
import { JsonLogicEditor } from './JsonLogicEditor';
import { SortableList } from './SortableList';
import {
  BUILTIN_ACTION_TEMPLATES,
  STANDARD_PERMISSION_OPTIONS,
  createDefaultBuiltinActions,
  deriveActionPermission,
  makeUniqueCode,
} from './defaults';

export interface ActionsTabProps {
  config: PageConfig;
  systemSource?: SystemPageSourceDescriptor | null;
  onChange: (updater: (prev: PageConfig) => PageConfig) => void;
}

const SCOPE_OPTIONS: ReadonlyArray<{ value: ActionScope; label: string }> = [
  { value: 'toolbar', label: '列表工具栏 (toolbar)' },
  { value: 'row', label: '列表行操作 (row)' },
  { value: 'batch', label: '批量勾选操作 (batch)' },
  { value: 'detailToolbar', label: '详情工具栏 (detailToolbar)' },
];

const STYLE_OPTIONS: ReadonlyArray<{ value: PageActionStyle; label: string }> = [
  { value: 'default', label: '默认按钮 (default)' },
  { value: 'primary', label: '主按钮 (primary)' },
  { value: 'danger', label: '危险按钮 (danger)' },
];

function formatPluginHandler(rawCode: string): string {
  const trimmed = rawCode.trim();
  if (
    trimmed.startsWith('plugin.') ||
    trimmed.startsWith('builtin.') ||
    trimmed === 'openPage' ||
    trimmed === 'convert'
  ) {
    return trimmed;
  }
  return `plugin.${trimmed}`;
}

function ActionFieldMapInput({
  value,
  onChange,
}: {
  value?: ActionFieldMap;
  onChange: (next: ActionFieldMap | undefined) => void;
}) {
  const [text, setText] = useState(() =>
    value !== undefined ? JSON.stringify(value, null, 2) : '',
  );
  const [parseError, setParseError] = useState<string | null>(null);

  const handleBlur = () => {
    const trimmed = text.trim();
    if (!trimmed) {
      setParseError(null);
      onChange(undefined);
      return;
    }
    try {
      const parsed = JSON.parse(trimmed) as unknown;
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
        setParseError('fieldMap 必须是 JSON 对象，例如 {"supplier_id": "header.supplier_id"}');
        return;
      }
      setParseError(null);
      onChange(parsed as ActionFieldMap);
    } catch {
      setParseError('JSON 格式无效，请检查语法');
    }
  };

  return (
    <div className="space-y-1.5">
      <Label htmlFor="action-field-map" className="text-xs">
        预填字段映射 (fieldMap JSON)
      </Label>
      <Textarea
        id="action-field-map"
        aria-label="预填字段映射"
        rows={3}
        value={text}
        placeholder='例如：{"supplier_id": "head.supplier_id", "source_id": "head.id"}'
        className="font-mono text-xs"
        onChange={(e) => setText(e.target.value)}
        onBlur={handleBlur}
      />
      {parseError ? <p className="text-xs text-destructive">{parseError}</p> : null}
    </div>
  );
}

/**
 * Tab 4: 统一页面操作配置（可拖拽 PageAction[] 列表 + 完整属性编辑 + 系统源动作约束）
 */
export function ActionsTab({ config, systemSource, onChange }: ActionsTabProps) {
  const [selectedActionIdx, setSelectedActionIdx] = useState(0);
  const [newActionLabel, setNewActionLabel] = useState('');

  const extensibilityQuery = useQuery({
    queryKey: ['lowcode', 'extensibility'],
    queryFn: () => lowcodeExtensibilityApi.list(),
    staleTime: 60 * 1000,
  });

  const auditEnabled = config.basic.audit === 'confirmAudit';
  const isSystemStorage = config.basic.storage === 'system';
  const actions = config.actions;
  const activeAction = actions[selectedActionIdx] ?? null;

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

  const allowedSystemHandlerSet = useMemo(() => {
    if (!isSystemStorage || !systemSource) {
      return null;
    }
    const set = new Set(
      (systemSource.allowedActions ?? []).map((a) => a.toLowerCase()),
    );
    for (const generic of SYSTEM_SOURCE_GENERIC_VIEW_HANDLERS) {
      set.add(generic.toLowerCase());
    }
    return set;
  }, [isSystemStorage, systemSource]);

  const isHandlerAllowed = useMemo(() => {
    return (handler: string): boolean => {
      if (!allowedSystemHandlerSet) {
        return true;
      }
      return allowedSystemHandlerSet.has(handler.toLowerCase());
    };
  }, [allowedSystemHandlerSet]);

  const handlerSelectOptions = useMemo(() => {
    const allOptions: Array<{ value: string; label: string }> = [
      ...BUILTIN_ACTION_TEMPLATES.map((tpl) => ({
        value: tpl.handler,
        label: `内置 · ${tpl.label} (${tpl.handler})`,
      })),
      { value: 'openPage', label: '打开页面 / 拉单弹窗 (openPage)' },
      { value: 'convert', label: '单据下推 / 转换 (convert)' },
      ...registeredActions.map((act) => {
        const handlerVal = formatPluginHandler(act.code);
        return {
          value: handlerVal,
          label: `插件 · ${act.label} (${handlerVal} · ${act.pageCode === '*' ? '全局' : act.pageCode})`,
        };
      }),
    ];

    const seen = new Set<string>();
    const deduped = allOptions.filter((opt) => {
      const key = opt.value.toLowerCase();
      if (seen.has(key)) return false;
      seen.add(key);
      return isHandlerAllowed(opt.value);
    });

    if (
      activeAction?.handler &&
      !deduped.some((o) => o.value.toLowerCase() === activeAction.handler.toLowerCase())
    ) {
      deduped.unshift({
        value: activeAction.handler,
        label: isHandlerAllowed(activeAction.handler)
          ? `自定义处理器: ${activeAction.handler}`
          : `系统源未允许: ${activeAction.handler}`,
      });
    }

    return deduped;
  }, [registeredActions, activeAction, isHandlerAllowed]);

  const updateActions = (updater: (prev: PageAction[]) => PageAction[]) => {
    onChange((prev) => {
      const next = updater(prev.actions).map((act, idx) => ({
        ...act,
        sort: idx + 1,
      }));
      return {
        ...prev,
        actions: next,
      };
    });
  };

  const handleAddAction = (presetHandler?: string, presetLabel?: string) => {
    const label =
      newActionLabel.trim() ||
      presetLabel ||
      `业务操作${actions.length + 1}`;
    const existingCodes = new Set(actions.map((a) => a.code));
    const code = makeUniqueCode(
      suggestFieldCode(label) || 'custom_action',
      existingCodes,
    );

    const firstPluginHandler = registeredActions[0]
      ? formatPluginHandler(registeredActions[0].code)
      : `plugin.${code}`;

    let handler = presetHandler ?? firstPluginHandler;
    if (allowedSystemHandlerSet && !allowedSystemHandlerSet.has(handler.toLowerCase())) {
      const firstAllowed = handlerSelectOptions[0]?.value;
      handler = firstAllowed ?? 'builtin.view';
    }

    const nextAction: PageAction = {
      code,
      label,
      sort: actions.length + 1,
      scope: handler === 'convert' || handler === 'openPage' ? 'row' : 'toolbar',
      handler,
      permission: deriveActionPermission(handler),
      standalone: false,
      enabled: true,
      style: 'default',
    };

    updateActions((prev) => [...prev, nextAction]);
    setSelectedActionIdx(actions.length);
    setNewActionLabel('');
  };

  const handleUpdateAction = (idx: number, nextAction: PageAction) => {
    updateActions((prev) => prev.map((a, i) => (i === idx ? nextAction : a)));
  };

  const handleRemoveAction = (idx: number) => {
    updateActions((prev) => prev.filter((_, i) => i !== idx));
    setSelectedActionIdx((prev) => Math.max(0, Math.min(prev, actions.length - 2)));
  };

  const handleRestoreDefaults = () => {
    const defaults = createDefaultBuiltinActions(config.basic.audit).filter((act) =>
      isHandlerAllowed(act.handler),
    );
    updateActions((prev) => {
      const existingHandlers = new Set(prev.map((a) => a.handler.toLowerCase()));
      const existingCodes = new Set(prev.map((a) => a.code));
      const missing = defaults
        .filter((d) => !existingHandlers.has(d.handler.toLowerCase()))
        .map((d) => ({
          ...d,
          code: makeUniqueCode(d.code, existingCodes),
        }));
      return [...prev, ...missing];
    });
  };

  const isFlowActionDisabled = (act: PageAction): boolean =>
    !auditEnabled &&
    (act.handler.startsWith('builtin.flow.') || act.handler === 'builtin.revokeLine');

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-muted/20 px-4 py-3">
        <div className="space-y-0.5">
          <div className="flex flex-wrap items-center gap-2">
            <h3 className="text-sm font-semibold text-foreground">
              统一页面操作 ({actions.length})
            </h3>
            <Badge variant={auditEnabled ? 'info' : 'secondary'}>
              审核模式：{auditEnabled ? '确认与审核 (confirmAudit)' : '无审核 (none)'}
            </Badge>
            {isSystemStorage && systemSource ? (
              <Badge variant="purple" className="gap-1">
                <Lock className="h-3 w-3" />
                受限于系统源 {systemSource.code}
              </Badge>
            ) : null}
          </div>
          <p className="text-xs text-muted-foreground">
            统一拖拽排序内置操作、打开页面 (openPage)、单据下推 (convert) 及后端插件操作 (plugin.*)
          </p>
        </div>

        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={handleRestoreDefaults}
        >
          <RotateCcw className="h-3.5 w-3.5" />
          补齐内置操作
        </Button>
      </div>

      {!auditEnabled ? (
        <Alert>
          <Info className="h-4 w-4" />
          <AlertTitle className="text-xs font-semibold">
            “确认”与“审核”等流转动作依赖审核模式
          </AlertTitle>
          <AlertDescription className="text-xs">
            当前“基本信息 → 审核模式”为无审核流程 (none)，流转动作已自动停用；如需启用请在基本信息中切换为“确认与审核 (confirmAudit)”。
          </AlertDescription>
        </Alert>
      ) : null}

      {isSystemStorage && systemSource ? (
        <Alert variant="info">
          <Lock className="h-4 w-4" />
          <AlertDescription className="text-xs">
            绑定系统数据源（<code className="font-mono">{systemSource.code}</code>
            ）时，操作处理器仅允许从数据源声明的 <code className="font-mono">allowedActions</code> 与通用视图动作中选择。
          </AlertDescription>
        </Alert>
      ) : null}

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

      <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
        {/* 左侧统一操作拖拽列表 */}
        <div className="space-y-2.5 xl:col-span-5">
          <div className="flex items-center gap-1.5">
            <Input
              aria-label="新增自定义操作名称"
              placeholder="输入操作名称，如：下推入库"
              className="h-8 text-xs"
              value={newActionLabel}
              onChange={(e) => setNewActionLabel(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleAddAction();
                }
              }}
            />
            <Button
              type="button"
              size="sm"
              className="shrink-0"
              onClick={() => handleAddAction()}
            >
              <Plus className="h-3.5 w-3.5" />
              添加操作
            </Button>
          </div>

          <div className="flex flex-wrap gap-1.5">
            {isHandlerAllowed('openPage') ? (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-7 px-2 text-[11px]"
                onClick={() => handleAddAction('openPage', '打开关联页面')}
              >
                + openPage
              </Button>
            ) : null}
            {isHandlerAllowed('convert') ? (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-7 px-2 text-[11px]"
                onClick={() => handleAddAction('convert', '下推单据')}
              >
                + convert 下推
              </Button>
            ) : null}
          </div>

          {actions.length === 0 ? (
            <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
              暂无操作，点击上方“添加操作”或“补齐内置操作”。
            </div>
          ) : (
            <SortableList
              items={actions.map((act, idx) => ({
                id: `${idx}:${act.code}`,
                act,
                idx,
              }))}
              onReorder={(reordered) => {
                updateActions(() => reordered.map((r) => r.act));
                setSelectedActionIdx(0);
              }}
              renderItem={(item, idx, dragHandle) => {
                const selected = selectedActionIdx === idx;
                const enabled = item.act.enabled !== false && !isFlowActionDisabled(item.act);
                return (
                  <div
                    className={cn(
                      'flex items-center gap-1.5 rounded-lg border px-2 py-2 transition-colors',
                      selected
                        ? 'border-primary bg-primary/5'
                        : 'border-border bg-card hover:bg-muted/40',
                      !enabled && 'opacity-65',
                    )}
                  >
                    {dragHandle}
                    <button
                      type="button"
                      className="min-w-0 flex-1 cursor-pointer text-left"
                      onClick={() => setSelectedActionIdx(idx)}
                    >
                      <div className="flex flex-wrap items-center gap-1">
                        <span className="truncate text-xs font-medium text-foreground">
                          {item.act.label || '未命名操作'}
                        </span>
                        <Badge
                          variant={enabled ? 'success' : 'secondary'}
                          className="px-1 py-0 text-[10px]"
                        >
                          {enabled ? '启用' : '停用'}
                        </Badge>
                        {item.act.standalone ? (
                          <Badge variant="info" className="px-1 py-0 text-[10px]">
                            独立权限
                          </Badge>
                        ) : null}
                      </div>
                      <div className="truncate font-mono text-[11px] text-muted-foreground">
                        {item.act.code} · {item.act.scope} · {item.act.handler}
                      </div>
                    </button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="h-6 w-6 shrink-0 text-destructive"
                      aria-label={`删除操作 ${item.act.label}`}
                      onClick={() => handleRemoveAction(idx)}
                    >
                      <Trash2 className="h-3 w-3" />
                    </Button>
                  </div>
                );
              }}
            />
          )}
        </div>

        {/* 右侧选中操作详情编辑 */}
        <div className="rounded-xl border border-border bg-card p-4 xl:col-span-7">
          {!activeAction ? (
            <div className="py-14 text-center text-xs text-muted-foreground">
              请先添加或选择一个操作以配置范围、权限、处理器与显示条件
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
                      handleUpdateAction(selectedActionIdx, {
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
                    placeholder="例如：push_inbound"
                    onChange={(e) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        code: e.target.value,
                      })
                    }
                  />
                </div>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="action-scope" className="text-xs">
                    作用范围 (scope)
                  </Label>
                  <SimpleSelect
                    id="action-scope"
                    aria-label="作用范围"
                    value={activeAction.scope}
                    onValueChange={(val) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        scope: val as ActionScope,
                      })
                    }
                    options={SCOPE_OPTIONS.map((o) => ({
                      label: o.label,
                      value: o.value,
                    }))}
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="action-style" className="text-xs">
                    按钮风格 (style)
                  </Label>
                  <SimpleSelect
                    id="action-style"
                    aria-label="按钮风格"
                    value={activeAction.style ?? 'default'}
                    onValueChange={(val) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        style: val as PageActionStyle,
                      })
                    }
                    options={STYLE_OPTIONS.map((o) => ({
                      label: o.label,
                      value: o.value,
                    }))}
                  />
                </div>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="action-handler" className="text-xs">
                    动作处理器 (handler) <span className="text-destructive">*</span>
                  </Label>
                  <SimpleSelect
                    id="action-handler"
                    aria-label="后端动作处理器"
                    placeholder={
                      extensibilityQuery.isLoading
                        ? '正在加载已注册动作...'
                        : '请选择动作处理器'
                    }
                    value={activeAction.handler}
                    onValueChange={(val) => {
                      const prevDerived = deriveActionPermission(activeAction.handler);
                      const nextDerived = deriveActionPermission(val);
                      const shouldSyncPerm =
                        !activeAction.permission || activeAction.permission === prevDerived;
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        handler: val,
                        permission: shouldSyncPerm ? nextDerived : activeAction.permission,
                      });
                    }}
                    options={handlerSelectOptions}
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="action-permission" className="text-xs">
                    映射权限动作 (permission)
                  </Label>
                  <SimpleSelect
                    id="action-permission"
                    aria-label="映射权限动作"
                    value={
                      activeAction.permission ??
                      deriveActionPermission(activeAction.handler)
                    }
                    onValueChange={(val) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        permission: val as StandardPermissionAction,
                      })
                    }
                    options={STANDARD_PERMISSION_OPTIONS}
                  />
                </div>
              </div>

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="flex items-center justify-between rounded-lg border border-border bg-muted/20 px-3 py-2">
                  <div className="space-y-0.5">
                    <span className="text-xs font-medium text-foreground">
                      启用操作 (enabled)
                    </span>
                    <p className="text-[11px] text-muted-foreground">
                      关闭后不在页面生成此按钮
                    </p>
                  </div>
                  <Switch
                    aria-label="启用操作"
                    disabled={isFlowActionDisabled(activeAction)}
                    checked={
                      activeAction.enabled !== false && !isFlowActionDisabled(activeAction)
                    }
                    onCheckedChange={(enabled) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        enabled,
                      })
                    }
                  />
                </div>

                <div className="flex items-center justify-between rounded-lg border border-border bg-muted/20 px-3 py-2">
                  <div className="space-y-0.5">
                    <span className="text-xs font-medium text-foreground">
                      挂起时禁用 (blockedWhenHeld)
                    </span>
                    <p className="text-[11px] text-muted-foreground">
                      单据处于挂起态时禁止执行
                    </p>
                  </div>
                  <Switch
                    aria-label="挂起时禁用"
                    checked={Boolean(activeAction.blockedWhenHeld)}
                    onCheckedChange={(blockedWhenHeld) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        blockedWhenHeld,
                      })
                    }
                  />
                </div>
              </div>

              {(activeAction.handler === 'openPage' ||
                activeAction.handler === 'convert') ? (
                <div className="space-y-3 rounded-lg border border-border bg-muted/20 p-3">
                  <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                    <div className="space-y-1.5">
                      <Label htmlFor="action-target-page" className="text-xs">
                        目标页面编码 (targetPage)
                      </Label>
                      <Input
                        id="action-target-page"
                        aria-label="目标页面编码"
                        value={activeAction.targetPage ?? ''}
                        placeholder="例如：inbound_order"
                        onChange={(e) =>
                          handleUpdateAction(selectedActionIdx, {
                            ...activeAction,
                            targetPage: e.target.value || undefined,
                          })
                        }
                      />
                    </div>
                    {activeAction.handler === 'convert' ? (
                      <div className="space-y-1.5">
                        <Label htmlFor="action-transition-rule" className="text-xs">
                          流转规则编码 (transitionRule)
                        </Label>
                        <Input
                          id="action-transition-rule"
                          aria-label="流转规则编码"
                          value={activeAction.transitionRule ?? ''}
                          placeholder="例如：po_to_inbound"
                          onChange={(e) =>
                            handleUpdateAction(selectedActionIdx, {
                              ...activeAction,
                              transitionRule: e.target.value || undefined,
                            })
                          }
                        />
                      </div>
                    ) : null}
                  </div>
                  <ActionFieldMapInput
                    key={`field-map-${selectedActionIdx}-${activeAction.code}`}
                    value={activeAction.fieldMap}
                    onChange={(fieldMap) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        fieldMap,
                      })
                    }
                  />
                </div>
              ) : null}

              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="action-confirm-text" className="text-xs">
                    二次确认提示文案 (confirmText)
                  </Label>
                  <Input
                    id="action-confirm-text"
                    aria-label="二次确认提示文案"
                    placeholder="留空则直接执行，如：确认执行此操作吗？"
                    value={activeAction.confirmText ?? ''}
                    onChange={(e) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        confirmText: e.target.value || undefined,
                      })
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="action-disabled-reason" className="text-xs">
                    禁用原因提示 (disabledReason)
                  </Label>
                  <Input
                    id="action-disabled-reason"
                    aria-label="禁用原因提示"
                    placeholder="当 enabledWhen 不满足时悬浮提示"
                    value={activeAction.disabledReason ?? ''}
                    onChange={(e) =>
                      handleUpdateAction(selectedActionIdx, {
                        ...activeAction,
                        disabledReason: e.target.value || undefined,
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
                        ? `开启后将额外生成独立权限码 lc:${config.basic.code?.trim() || '{code}'}:action:${activeAction.code?.trim() || '{actionCode}'}`
                        : '关闭时仅受所属标准权限动作总开关控制，不单独生成独立权限列'}
                    </p>
                  </div>
                  <Switch
                    aria-label="独立授权"
                    checked={Boolean(activeAction.standalone)}
                    onCheckedChange={(standalone) =>
                      handleUpdateAction(selectedActionIdx, {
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
                  statusFields={config.statusFields}
                  onChange={(visibleWhen) =>
                    handleUpdateAction(selectedActionIdx, {
                      ...activeAction,
                      visibleWhen,
                    })
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">按钮可用条件 (enabledWhen)</Label>
                <JsonLogicEditor
                  key={`action-en-${selectedActionIdx}`}
                  idPrefix={`action-en-${selectedActionIdx}`}
                  mode="condition"
                  allowClear
                  value={activeAction.enabledWhen}
                  headerFields={config.header.fields}
                  details={config.details}
                  statusFields={config.statusFields}
                  onChange={(enabledWhen) =>
                    handleUpdateAction(selectedActionIdx, {
                      ...activeAction,
                      enabledWhen,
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
