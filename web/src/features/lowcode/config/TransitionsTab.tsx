import { useMemo } from 'react';
import { ArrowRight, ExternalLink, GitBranch, Info, Link2 } from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import type { PageConfig } from '@/shared/lowcode';

export interface TransitionsTabProps {
  config: PageConfig;
  onNavigateTab?: (tab: 'actions' | 'rules') => void;
}

/**
 * 只读“流转”页签：汇总展示以当前页为来源/目标的操作下推与关联单据约束预览，并提供跳转入口
 */
export function TransitionsTab({ config, onNavigateTab }: TransitionsTabProps) {
  const currentCode = config.basic.code?.trim() || '(未命名编码)';

  const transitionActions = useMemo(
    () =>
      config.actions.filter(
        (act) => act.handler === 'openPage' || act.handler === 'convert',
      ),
    [config.actions],
  );

  const linkedRules = useMemo(
    () => config.rules.filter((rule) => rule.type === 'requireLinked'),
    [config.rules],
  );

  return (
    <div className="space-y-4">
      <Alert variant="info">
        <Info className="h-4 w-4" />
        <AlertTitle className="text-xs font-semibold">
          单据流转与关联视图（只读预览）
        </AlertTitle>
        <AlertDescription className="text-xs">
          此处汇总展示当前页面（<code className="font-mono">{currentCode}</code>
          ）关联的下推/拉单操作与上下游状态校验约束；完整的单据转换规则、字段映射与反写回写配置将在单据流转配置中心统一维护。
        </AlertDescription>
      </Alert>

      <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-muted/20 px-4 py-3">
        <div className="space-y-0.5">
          <div className="text-xs font-semibold text-foreground">
            快捷配置入口
          </div>
          <p className="text-[11px] text-muted-foreground">
            可在“操作”页签配置下推/打开页面按钮，或在“校验规则”页签添加关联单据状态要求
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => onNavigateTab?.('actions')}
          >
            <ExternalLink className="h-3.5 w-3.5" />
            前往操作页签 ({transitionActions.length})
          </Button>
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => onNavigateTab?.('rules')}
          >
            <Link2 className="h-3.5 w-3.5" />
            前往校验规则 ({linkedRules.length})
          </Button>
        </div>
      </div>

      {/* 下推 / 打开页面流转动作预览 */}
      <div className="space-y-2.5 rounded-xl border border-border bg-card p-4">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <GitBranch className="h-4 w-4 text-primary" />
            <h3 className="text-sm font-semibold text-foreground">
              下推与页面流转操作 ({transitionActions.length})
            </h3>
          </div>
          <Badge variant="outline" className="text-[10px]">
            来源：{currentCode}
          </Badge>
        </div>

        {transitionActions.length === 0 ? (
          <div className="rounded-lg border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
            当前页面尚未配置 <code className="font-mono">convert</code> 或{' '}
            <code className="font-mono">openPage</code> 类型的流转操作。
          </div>
        ) : (
          <div className="space-y-2">
            {transitionActions.map((act) => (
              <div
                key={act.code}
                className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-3 py-2.5 text-xs"
              >
                <div className="space-y-1">
                  <div className="flex flex-wrap items-center gap-1.5">
                    <span className="font-medium text-foreground">{act.label}</span>
                    <Badge variant="info" className="font-mono text-[10px]">
                      {act.handler}
                    </Badge>
                    {act.enabled === false ? (
                      <Badge variant="secondary" className="text-[10px]">
                        已停用
                      </Badge>
                    ) : null}
                  </div>
                  <div className="flex flex-wrap items-center gap-1.5 font-mono text-[11px] text-muted-foreground">
                    <span>{currentCode}</span>
                    <ArrowRight className="h-3 w-3" />
                    <span className="text-foreground">
                      {act.targetPage || '(未指定目标页)'}
                    </span>
                    {act.transitionRule ? (
                      <span>· 规则: {act.transitionRule}</span>
                    ) : null}
                  </div>
                </div>
                <Badge variant="outline" className="font-mono text-[10px]">
                  {act.scope}
                </Badge>
              </div>
            ))}
          </div>
        )}
      </div>

      {/* 关联单据约束预览 */}
      <div className="space-y-2.5 rounded-xl border border-border bg-card p-4">
        <div className="flex items-center gap-2">
          <Link2 className="h-4 w-4 text-primary" />
          <h3 className="text-sm font-semibold text-foreground">
            上下游关联状态约束 ({linkedRules.length})
          </h3>
        </div>

        {linkedRules.length === 0 ? (
          <div className="rounded-lg border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
            暂无 <code className="font-mono">requireLinked</code> 类型的关联单据前置约束。
          </div>
        ) : (
          <div className="space-y-2">
            {linkedRules.map((rule) => {
              const isUp = rule.linked?.direction !== 'down';
              return (
                <div
                  key={rule.id}
                  className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/20 px-3 py-2.5 text-xs"
                >
                  <div className="space-y-1">
                    <div className="flex flex-wrap items-center gap-1.5">
                      <Badge variant={isUp ? 'info' : 'purple'} className="text-[10px]">
                        {isUp ? '依赖上游' : '要求下游'}
                      </Badge>
                      <span className="font-mono text-foreground">
                        {isUp
                          ? `${rule.linked?.page || '?'} → ${currentCode}`
                          : `${currentCode} → ${rule.linked?.page || '?'}`}
                      </span>
                      <Badge variant="outline" className="text-[10px]">
                        要求状态：{rule.linked?.status === 'confirmed' ? '已确认' : '已审核'}
                      </Badge>
                    </div>
                    {rule.message ? (
                      <p className="text-[11px] text-muted-foreground">{rule.message}</p>
                    ) : null}
                  </div>
                  <code className="font-mono text-[11px] text-muted-foreground">
                    {rule.id}
                  </code>
                </div>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
}
