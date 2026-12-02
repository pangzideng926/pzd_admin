import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  ArrowRight,
  ExternalLink,
  GitBranch,
  Info,
  Link2,
  Loader2,
  Repeat,
  Workflow,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import {
  FlowGraphCanvas,
  type FlowGraphEdge,
  type FlowGraphNode,
} from '@/components/common/FlowGraphCanvas';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  TRANSITION_OVER_LIMIT_LABELS,
  TRANSITION_TRIGGER_MODE_LABELS,
  TRANSITION_WRITEBACK_ON_LABELS,
  TRANSITION_WRITEBACK_OP_LABELS,
  type PageConfig,
} from '@/shared/lowcode';
import { lowcodeTransitionsApi } from '../transitions/api';
import { parseRuleConfig } from '../transitions/utils';

export interface TransitionsTabProps {
  config: PageConfig;
  onNavigateTab?: (tab: 'actions' | 'rules') => void;
}

function RouterTransitionCenterButton() {
  const navigate = useNavigate();
  return (
    <Button
      type="button"
      size="sm"
      onClick={() => navigate('/lc/transitions')}
    >
      <ExternalLink className="h-3.5 w-3.5" />
      前往流转配置中心
    </Button>
  );
}

function GoToTransitionsCenterButton() {
  const inRouter = useInRouterContext();
  if (inRouter) {
    return <RouterTransitionCenterButton />;
  }
  return (
    <Button
      type="button"
      size="sm"
      onClick={() => {
        window.location.assign('/lc/transitions');
      }}
    >
      <ExternalLink className="h-3.5 w-3.5" />
      前往流转配置中心
    </Button>
  );
}

/**
 * 只读“流转”页签：加载并展示与当前页相关的流转规则卡片、操作下推与关联单据约束预览，并提供跳转入口
 */
export function TransitionsTab({ config, onNavigateTab }: TransitionsTabProps) {
  const rawCode = config.basic.code?.trim() ?? '';
  const currentCode = rawCode || '(未命名编码)';

  const rulesQuery = useQuery({
    queryKey: ['lowcode-transitions', 'by-page', rawCode],
    queryFn: () => lowcodeTransitionsApi.byPage(rawCode),
    enabled: Boolean(rawCode),
    retry: false,
  });

  const transitionRules = useMemo(
    () => rulesQuery.data ?? [],
    [rulesQuery.data],
  );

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

  const previewGraph = useMemo(() => {
    const nodesMap = new Map<string, FlowGraphNode>();
    const edges: FlowGraphEdge[] = [];
    if (!rawCode) {
      return { nodes: [] as FlowGraphNode[], edges: [] as FlowGraphEdge[] };
    }
    const selfLabel = config.basic.name?.trim() || rawCode;
    nodesMap.set(rawCode, {
      id: rawCode,
      label: selfLabel,
      subtitle: rawCode,
      badge: '当前页',
      badgeVariant: 'info',
      highlight: true,
    });

    const ensureNode = (code: string, roleBadge: string) => {
      if (!code || nodesMap.has(code)) return;
      nodesMap.set(code, {
        id: code,
        label: code,
        subtitle: roleBadge,
      });
    };

    for (const rule of transitionRules) {
      const parsed = parseRuleConfig(rule);
      const mode = parsed?.trigger?.mode ?? 'manualPull';
      const sources = parsed?.sources?.length
        ? parsed.sources.map((s) => s.page)
        : [rule.sourcePage];
      const dst = parsed?.target?.page || rule.targetPage;
      for (const src of sources) {
        if (!src || !dst) continue;
        ensureNode(src, src === rawCode ? '来源' : '上游单据');
        ensureNode(dst, dst === rawCode ? '目标' : '下游单据');
        const modeLabel = TRANSITION_TRIGGER_MODE_LABELS[mode] ?? mode;
        edges.push({
          id: `rule-${rule.id}-${src}-${dst}`,
          source: src,
          target: dst,
          label: rule.name ? `${rule.name} · ${modeLabel}` : rule.code,
          dashed: mode === 'schedule' || !rule.enabled,
          disabled: !rule.enabled,
        });
      }
    }

    for (const act of transitionActions) {
      const tgt = act.targetPage?.trim();
      if (!tgt) continue;
      ensureNode(tgt, '操作目标');
      edges.push({
        id: `act-${act.code}-${tgt}`,
        source: rawCode,
        target: tgt,
        label: act.label || act.code,
        subLabel: act.handler === 'convert' ? '下推转换' : '打开新增',
        color: '#4f46e5',
      });
    }

    return { nodes: Array.from(nodesMap.values()), edges };
  }, [rawCode, config.basic.name, transitionRules, transitionActions]);

  return (
    <div className="space-y-4">
      <Alert variant="info">
        <Info className="h-4 w-4" />
        <AlertTitle className="text-xs font-semibold">
          单据流转与关联视图（只读预览）
        </AlertTitle>
        <AlertDescription className="text-xs">
          此处汇总展示当前页面（<code className="font-mono">{currentCode}</code>
          ）关联的流转规则、下推/拉单操作与上下游状态校验约束；完整的单据流转规则、字段映射与反写回写配置请在单据流转配置中心统一维护。
        </AlertDescription>
      </Alert>

      <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-muted/20 px-4 py-3">
        <div className="space-y-0.5">
          <div className="text-xs font-semibold text-foreground">
            快捷配置入口
          </div>
          <p className="text-[11px] text-muted-foreground">
            前往流转配置中心维护跨单据转换规则与推单日志，或在“操作 / 校验规则”页签配置按钮与前置约束
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <GoToTransitionsCenterButton />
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

      {/* 局部只读流转拓扑预览 */}
      {rawCode && previewGraph.edges.length > 0 ? (
        <div className="space-y-2 rounded-xl border border-border bg-card p-4">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <Workflow className="h-4 w-4 text-primary" />
              <h3 className="text-sm font-semibold text-foreground">
                关联流转拓扑图
              </h3>
            </div>
            <span className="text-[11px] text-muted-foreground">
              展示与 {currentCode} 直接相连的上下游单据与推单路径
            </span>
          </div>
          <FlowGraphCanvas
            compact
            interactive={false}
            height={240}
            nodes={previewGraph.nodes}
            edges={previewGraph.edges}
          />
        </div>
      ) : null}

      {/* 关联流转规则卡片（来自 /api/v1/lc/transitions/by-page/{code}） */}
      <div className="space-y-2.5 rounded-xl border border-border bg-card p-4">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2">
            <Repeat className="h-4 w-4 text-primary" />
            <h3 className="text-sm font-semibold text-foreground">
              单据流转规则 ({transitionRules.length})
            </h3>
          </div>
          <Badge variant="outline" className="font-mono text-[10px]">
            {currentCode}
          </Badge>
        </div>

        {!rawCode ? (
          <div className="rounded-lg border border-dashed border-border py-6 text-center text-xs text-muted-foreground">
            请先设置当前页面编码后查看关联流转规则。
          </div>
        ) : rulesQuery.isLoading ? (
          <div className="flex items-center justify-center gap-2 py-8 text-xs text-muted-foreground">
            <Loader2 className="h-4 w-4 animate-spin" />
            正在加载流转规则...
          </div>
        ) : transitionRules.length === 0 ? (
          <div className="rounded-lg border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
            暂无与 <code className="font-mono">{currentCode}</code> 相关的已启用流转规则。
          </div>
        ) : (
          <div className="grid grid-cols-1 gap-2.5 lg:grid-cols-2">
            {transitionRules.map((rule) => {
              const parsed = parseRuleConfig(rule);
              const isSource =
                rule.sourcePage.toLowerCase() === rawCode.toLowerCase() ||
                Boolean(
                  parsed?.sources?.some(
                    (s) => s.page.toLowerCase() === rawCode.toLowerCase(),
                  ),
                );
              const isTarget =
                rule.targetPage.toLowerCase() === rawCode.toLowerCase();
              const roleLabel =
                isSource && isTarget
                  ? '自环流转'
                  : isSource
                    ? '作为来源'
                    : '作为目标';
              const triggerMode = parsed?.trigger?.mode ?? 'manualPull';
              const triggerLabel =
                TRANSITION_TRIGGER_MODE_LABELS[triggerMode] ?? triggerMode;
              const overMode = parsed?.overLimit?.mode ?? 'forbid';
              const overLabel =
                TRANSITION_OVER_LIMIT_LABELS[overMode] ?? overMode;
              const writebacks = parsed?.writebacks ?? [];

              return (
                <div
                  key={rule.id}
                  className="space-y-2 rounded-lg border border-border bg-muted/20 p-3 text-xs"
                >
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="flex flex-wrap items-center gap-1.5">
                      <Badge variant={isSource ? 'info' : 'purple'}>
                        {roleLabel}
                      </Badge>
                      <span className="font-semibold text-foreground">
                        {rule.name}
                      </span>
                      <code className="font-mono text-[11px] text-muted-foreground">
                        {rule.code}
                      </code>
                    </div>
                    <Badge variant="outline" className="text-[10px]">
                      触发：{triggerLabel}
                    </Badge>
                  </div>

                  <div className="flex flex-wrap items-center gap-1.5 font-mono text-[11px] text-muted-foreground">
                    <span>
                      {parsed?.sources?.length
                        ? parsed.sources
                            .map((s) => `${s.page}.${s.detail}`)
                            .join(' / ')
                        : rule.sourcePage}
                    </span>
                    <ArrowRight className="h-3 w-3" />
                    <span className="text-foreground">
                      {parsed?.target
                        ? `${parsed.target.page}.${parsed.target.detail} (${parsed.target.slot})`
                        : rule.targetPage}
                    </span>
                  </div>

                  <div className="flex flex-wrap items-center gap-1.5">
                    <Badge variant="secondary" className="text-[10px]">
                      超额策略：{overLabel}
                      {overMode === 'allowPercent' &&
                      parsed?.overLimit?.percent !== undefined &&
                      parsed?.overLimit?.percent !== null
                        ? typeof parsed.overLimit.percent === 'number'
                          ? ` (${parsed.overLimit.percent}%)`
                          : ` (参数: ${parsed.overLimit.percent.param})`
                        : ''}
                      {overMode === 'split' && parsed?.overLimit?.toPage
                        ? ` → ${parsed.overLimit.toPage}`
                        : ''}
                    </Badge>
                    {parsed?.pool ? (
                      <Badge variant="outline" className="font-mono text-[10px]">
                        pool: {parsed.pool}
                      </Badge>
                    ) : null}
                  </div>

                  {writebacks.length > 0 ? (
                    <div className="space-y-1 border-t border-border/60 pt-1.5">
                      <div className="text-[11px] font-medium text-muted-foreground">
                        回写字段 ({writebacks.length})
                      </div>
                      <div className="flex flex-wrap gap-1">
                        {writebacks.map((wb, idx) => (
                          <Badge
                            key={`${wb.page}-${wb.detail}-${wb.field}-${idx}`}
                            variant="outline"
                            className="font-mono text-[10px]"
                          >
                            {wb.page}.{wb.detail}.{wb.field}{' '}
                            {TRANSITION_WRITEBACK_OP_LABELS[wb.op] ?? wb.op} ←{' '}
                            {wb.from} (
                            {TRANSITION_WRITEBACK_ON_LABELS[wb.on] ?? wb.on})
                          </Badge>
                        ))}
                      </div>
                    </div>
                  ) : (
                    <div className="text-[11px] text-muted-foreground">
                      回写字段：无
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        )}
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
