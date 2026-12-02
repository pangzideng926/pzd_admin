import { useMemo, useState } from 'react';
import { Loader2 } from 'lucide-react';
import {
  FlowGraphCanvas,
  type FlowGraphEdge,
  type FlowGraphNode,
} from '@/components/common/FlowGraphCanvas';
import { Checkbox } from '@/components/ui/checkbox';
import { cn } from '@/lib/utils';
import {
  TRANSITION_TRIGGER_MODE_LABELS,
  type PageDto,
  type TransitionRuleDto,
  type TransitionTriggerMode,
} from '@/shared/lowcode';
import { parseRuleConfig } from './utils';

export type TransitionDomainFilter = 'all' | 'pur' | 'sal' | 'inv' | 'connected';

export interface TransitionConnectionDraft {
  sourcePage: string;
  targetPage: string;
  sourceName?: string;
  targetName?: string;
  sourceDetail?: string;
  targetDetail?: string;
}

export interface TransitionGraphViewProps {
  rules: readonly TransitionRuleDto[];
  pages: readonly PageDto[];
  loading?: boolean;
  canManage: boolean;
  onEditRule: (rule: TransitionRuleDto) => void;
  onCreateConnection: (connection: TransitionConnectionDraft) => void;
}

const MODE_COLORS: Record<TransitionTriggerMode, string> = {
  manualPull: '#2563eb',
  convert: '#4f46e5',
  autoPush: '#9333ea',
  schedule: '#d97706',
};

const DOMAIN_OPTIONS: Array<{ value: TransitionDomainFilter; label: string }> = [
  { value: 'all', label: '全部单据' },
  { value: 'pur', label: '采购域' },
  { value: 'sal', label: '销售域' },
  { value: 'inv', label: '库存域' },
  { value: 'connected', label: '仅已连线' },
];

function matchDomain(code: string, domain: TransitionDomainFilter): boolean {
  if (domain === 'all' || domain === 'connected') return true;
  const lower = code.toLowerCase();
  if (domain === 'pur') return lower.startsWith('pur_') || lower.includes('purchase');
  if (domain === 'sal') return lower.startsWith('sal_') || lower.includes('sales') || lower.includes('delivery');
  if (domain === 'inv') return lower.startsWith('inv_') || lower.includes('stock') || lower.includes('transfer');
  return true;
}

function getFirstDetailCode(page: PageDto | undefined): string {
  if (!page) return 'items';
  let cfg = page.config ?? null;
  if (!cfg && page.draftJson) {
    try {
      cfg = JSON.parse(page.draftJson);
    } catch {
      cfg = null;
    }
  }
  return cfg?.details?.[0]?.code || 'items';
}

/**
 * 单据流转全局可视化画线流程图视图（基于零依赖 FlowGraphCanvas）
 * - 支持业务域过滤、触发模式颜色区分、点击连线打开编辑抽屉、端口拖拽新建流转规则
 */
export function TransitionGraphView({
  rules,
  pages,
  loading = false,
  canManage,
  onEditRule,
  onCreateConnection,
}: TransitionGraphViewProps) {
  const [domain, setDomain] = useState<TransitionDomainFilter>('all');
  const [showIsolated, setShowIsolated] = useState(false);

  const pageMap = useMemo(() => {
    const map = new Map<string, PageDto>();
    for (const p of pages) {
      map.set(p.code, p);
    }
    return map;
  }, [pages]);

  const { nodes, edges } = useMemo(() => {
    const graphEdges: Array<FlowGraphEdge<TransitionRuleDto>> = [];
    const connectedCodes = new Set<string>();
    const edgeSeen = new Set<string>();

    for (const rule of rules) {
      const cfg = parseRuleConfig(rule);
      const mode: TransitionTriggerMode = cfg?.trigger?.mode ?? 'manualPull';
      const sourcePages =
        cfg?.sources && cfg.sources.length > 0
          ? Array.from(new Set(cfg.sources.map((s) => s.page).filter(Boolean)))
          : [rule.sourcePage];

      for (const srcCode of sourcePages) {
        const dstCode = cfg?.target?.page || rule.targetPage;
        if (!srcCode || !dstCode) continue;

        const includeEdge =
          domain === 'all' ||
          domain === 'connected' ||
          matchDomain(srcCode, domain) ||
          matchDomain(dstCode, domain);
        if (!includeEdge) continue;

        const edgeId = `${rule.id}__${srcCode}__${dstCode}`;
        if (edgeSeen.has(edgeId)) continue;
        edgeSeen.add(edgeId);

        connectedCodes.add(srcCode);
        connectedCodes.add(dstCode);

        graphEdges.push({
          id: edgeId,
          source: srcCode,
          target: dstCode,
          label: rule.name || rule.code,
          subLabel: TRANSITION_TRIGGER_MODE_LABELS[mode] ?? mode,
          color: MODE_COLORS[mode] ?? '#2563eb',
          dashed: mode === 'schedule' || !rule.enabled,
          disabled: !rule.enabled,
          meta: rule,
        });
      }
    }

    const candidateCodes = new Set<string>(connectedCodes);
    if (showIsolated && domain !== 'connected') {
      for (const p of pages) {
        if (p.category === 'master') continue;
        if (matchDomain(p.code, domain)) {
          candidateCodes.add(p.code);
        }
      }
    }

    const graphNodes: Array<FlowGraphNode<PageDto | undefined>> = Array.from(
      candidateCodes,
    )
      .sort()
      .map((pageCode) => {
        const p = pageMap.get(pageCode);
        const outCount = graphEdges.filter((e) => e.source === pageCode).length;
        const inCount = graphEdges.filter((e) => e.target === pageCode).length;
        return {
          id: pageCode,
          label: p?.name || pageCode,
          subtitle: pageCode,
          badge:
            outCount + inCount > 0 ? `${inCount}入 / ${outCount}出` : '未连线',
          badgeVariant: outCount + inCount > 0 ? 'secondary' : 'outline',
          dimmed: outCount + inCount === 0,
          meta: p,
        };
      });

    return { nodes: graphNodes, edges: graphEdges };
  }, [rules, pages, pageMap, domain, showIsolated]);

  if (loading) {
    return (
      <div className="flex h-80 items-center justify-center gap-2 rounded-xl border border-border bg-card text-sm text-muted-foreground">
        <Loader2 className="h-4 w-4 animate-spin text-primary" />
        <span>正在加载单据流转拓扑...</span>
      </div>
    );
  }

  return (
    <div className="space-y-3">
      {/* 域筛选与图例 */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border bg-card px-3.5 py-2.5">
        <div className="flex flex-wrap items-center gap-1.5" role="group" aria-label="业务域筛选">
          {DOMAIN_OPTIONS.map((opt) => (
            <button
              key={opt.value}
              type="button"
              onClick={() => setDomain(opt.value)}
              className={cn(
                'cursor-pointer rounded-md px-2.5 py-1 text-xs font-medium transition-colors',
                domain === opt.value
                  ? 'bg-primary text-primary-foreground'
                  : 'bg-muted/60 text-muted-foreground hover:bg-muted hover:text-foreground',
              )}
            >
              {opt.label}
            </button>
          ))}
        </div>

        <label className="flex cursor-pointer items-center gap-1.5 text-xs text-foreground">
          <Checkbox
            aria-label="显示未连线单据"
            checked={showIsolated}
            onCheckedChange={(checked) => setShowIsolated(checked === true)}
          />
          <span>显示未连线单据</span>
        </label>
      </div>

      <FlowGraphCanvas<PageDto | undefined, TransitionRuleDto>
        nodes={nodes}
        edges={edges}
        height={520}
        connectable={canManage}
        emptyText="当前筛选下暂无流转拓扑节点，可开启“显示未连线单据”后从节点拖线新建流转规则"
        onEdgeClick={(edge) => {
          if (edge.meta) {
            onEditRule(edge.meta);
          }
        }}
        onConnect={(sourcePage, targetPage) => {
          if (!canManage) return;
          const srcPage = pageMap.get(sourcePage);
          const tgtPage = pageMap.get(targetPage);
          onCreateConnection({
            sourcePage,
            targetPage,
            sourceName: srcPage?.name || sourcePage,
            targetName: tgtPage?.name || targetPage,
            sourceDetail: getFirstDetailCode(srcPage),
            targetDetail: getFirstDetailCode(tgtPage),
          });
        }}
        toolbarExtra={
          <div className="hidden flex-wrap items-center gap-2 pl-2 text-[11px] text-muted-foreground xl:flex">
            <span className="inline-flex items-center gap-1">
              <span className="h-2 w-2 rounded-full bg-[#2563eb]" />
              手工选单
            </span>
            <span className="inline-flex items-center gap-1">
              <span className="h-2 w-2 rounded-full bg-[#4f46e5]" />
              下推生成
            </span>
            <span className="inline-flex items-center gap-1">
              <span className="h-2 w-2 rounded-full bg-[#9333ea]" />
              自动推单
            </span>
            <span className="inline-flex items-center gap-1">
              <span className="h-2 w-2 rounded-full bg-[#d97706]" />
              定时虚线
            </span>
            <span className="inline-flex items-center gap-1">
              <span className="h-2 w-2 rounded-full bg-[#9ca3af]" />
              已停用
            </span>
          </div>
        }
      />
    </div>
  );
}
