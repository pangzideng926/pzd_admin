import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertCircle,
  ArrowDown,
  ArrowUp,
  ArrowUpDown,
  ExternalLink,
  GitBranch,
  List,
  Loader2,
  RefreshCw,
  Workflow,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import {
  FlowGraphCanvas,
  type FlowGraphEdge,
  type FlowGraphNode,
} from '@/components/common/FlowGraphCanvas';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import {
  getDocTrace,
  type TraceDirection,
  type TraceNodeDto,
  type TracePageGroupDto,
} from './runtimeApi';
import { getDocStatusMeta, getProgressMeta } from './runtimeUtils';

export interface DocTraceDrawerProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  pageCode: string;
  recordId: string | null;
  docNo?: string;
  onNavigateNode?: (node: TraceNodeDto) => void;
}

const DEPTH_OPTIONS = Array.from({ length: 10 }, (_, idx) => ({
  label: `${idx + 1} 层`,
  value: String(idx + 1),
}));

const DIRECTION_OPTIONS: Array<{
  value: TraceDirection;
  label: string;
}> = [
  { value: 'both', label: '双向追溯' },
  { value: 'up', label: '仅上查' },
  { value: 'down', label: '仅下查' },
];

function getDirectionBadge(direction: string, depth: number) {
  if (direction === 'root' || depth === 0) {
    return { label: '当前根单据', variant: 'info' as const };
  }
  if (direction === 'up') {
    return { label: `上游 L${depth}`, variant: 'indigo' as const };
  }
  return { label: `下游 L${depth}`, variant: 'purple' as const };
}

/** 上下游单据追溯抽屉：支持双向/上查/下查与深度 1-10 切换、按页面分组展示与跳转详情 */
export function DocTraceDrawer({
  open,
  onOpenChange,
  pageCode,
  recordId,
  docNo,
  onNavigateNode,
}: DocTraceDrawerProps) {
  const navigate = useNavigate();
  const [direction, setDirection] = useState<TraceDirection>('both');
  const [depth, setDepth] = useState<number>(3);
  const [viewMode, setViewMode] = useState<'list' | 'graph'>('list');

  const traceQuery = useQuery({
    queryKey: ['lowcode-runtime', 'trace', pageCode, recordId, direction, depth],
    enabled: open && Boolean(pageCode) && Boolean(recordId),
    staleTime: 0,
    queryFn: () => getDocTrace(pageCode, recordId!, direction, depth),
  });

  const data = traceQuery.data;

  const pageGroups = useMemo<TracePageGroupDto[]>(() => {
    if (!data) return [];
    const rawGroups = data.groupsByPage
      ? Object.values(data.groupsByPage)
      : [];
    if (rawGroups.length > 0) {
      return rawGroups;
    }
    const grouped = new Map<string, TracePageGroupDto>();
    for (const node of data.nodes ?? []) {
      const existing = grouped.get(node.pageCode);
      if (existing) {
        existing.items.push(node);
        existing.count = existing.items.length;
      } else {
        grouped.set(node.pageCode, {
          pageCode: node.pageCode,
          pageName: node.pageName || node.pageCode,
          count: 1,
          items: [node],
        });
      }
    }
    return Array.from(grouped.values());
  }, [data]);

  const traceGraph = useMemo(() => {
    if (!data) {
      return {
        nodes: [] as Array<FlowGraphNode<TraceNodeDto>>,
        edges: [] as FlowGraphEdge[],
      };
    }
    const keyOf = (page: string, id: string | number) => `${page}:${String(id)}`;
    const nodeMap = new Map<string, FlowGraphNode<TraceNodeDto>>();
    const allNodes: TraceNodeDto[] = [data.root, ...(data.nodes ?? [])];
    for (const node of allNodes) {
      const k = keyOf(node.pageCode, node.recordId);
      if (nodeMap.has(k)) continue;
      const isRoot =
        k === keyOf(data.root.pageCode, data.root.recordId) ||
        node.direction === 'root';
      const dirBadge = getDirectionBadge(node.direction, node.depth);
      const statusMeta = getDocStatusMeta(node.docStatus);
      nodeMap.set(k, {
        id: k,
        label: node.docNo || `#${node.recordId}`,
        subtitle: `${node.pageName || node.pageCode} · ${statusMeta.label}`,
        badge: isRoot ? '当前单据' : dirBadge.label,
        badgeVariant: isRoot ? 'info' : dirBadge.variant,
        highlight: isRoot,
        dimmed: node.isSuperseded,
        meta: node,
      });
    }

    const edgeBuckets = new Map<
      string,
      {
        srcKey: string;
        dstKey: string;
        label: string;
        qty: number;
        lineCount: number;
        inactive: boolean;
      }
    >();
    for (const e of data.edges ?? []) {
      const srcKey = keyOf(e.fromPage, e.fromId);
      const dstKey = keyOf(e.toPage, e.toId);
      if (!nodeMap.has(srcKey)) {
        nodeMap.set(srcKey, {
          id: srcKey,
          label: `#${e.fromId}`,
          subtitle: e.fromPage,
        });
      }
      if (!nodeMap.has(dstKey)) {
        nodeMap.set(dstKey, {
          id: dstKey,
          label: `#${e.toId}`,
          subtitle: e.toPage,
        });
      }
      const inactive = e.isSuperseded || !e.isActive;
      const edgeLabel = e.ruleCode || e.action || '关联';
      const bucketKey = `${srcKey}->${dstKey}:${edgeLabel}:${inactive ? 'inactive' : 'active'}`;
      const existing = edgeBuckets.get(bucketKey);
      if (existing) {
        existing.qty += e.qty;
        existing.lineCount += 1;
      } else {
        edgeBuckets.set(bucketKey, {
          srcKey,
          dstKey,
          label: edgeLabel,
          qty: e.qty,
          lineCount: 1,
          inactive,
        });
      }
    }

    const edges: FlowGraphEdge[] = Array.from(edgeBuckets.entries()).map(
      ([bucketKey, item], idx) => ({
        id: `trace-edge-${idx}-${bucketKey}`,
        source: item.srcKey,
        target: item.dstKey,
        label: item.label,
        subLabel:
          item.lineCount > 1
            ? `×${item.qty} (${item.lineCount}行)`
            : item.qty > 0
              ? `×${item.qty}`
              : undefined,
        color: item.inactive ? '#9ca3af' : '#4f46e5',
        dashed: item.inactive,
        disabled: item.inactive,
      }),
    );

    return {
      nodes: Array.from(nodeMap.values()),
      edges,
    };
  }, [data]);

  const handleClickNode = (node: TraceNodeDto) => {
    if (onNavigateNode) {
      onNavigateNode(node);
    } else {
      navigate(
        `/lc/${encodeURIComponent(node.pageCode)}/${encodeURIComponent(String(node.recordId))}`,
      );
    }
    onOpenChange(false);
  };

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent
        side="right"
        className="flex w-full flex-col gap-0 p-0 sm:max-w-3xl"
      >
        <SheetHeader className="border-b border-border px-6 py-4">
          <SheetTitle className="flex items-center gap-2">
            <GitBranch className="h-4 w-4 text-primary" />
            <span>上下游单据追溯</span>
            {docNo ? (
              <Badge variant="outline" className="font-mono text-xs">
                {docNo}
              </Badge>
            ) : null}
          </SheetTitle>
          <SheetDescription>
            查看单据上下游流转关系、进度状态与关联数量，点击节点可跳转对应单据详情。
          </SheetDescription>
        </SheetHeader>

        {/* 方向与深度控制栏 */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-border bg-muted/20 px-6 py-3">
          <div className="flex flex-wrap items-center gap-1.5" role="group" aria-label="追溯方向">
            {DIRECTION_OPTIONS.map((opt) => {
              const active = direction === opt.value;
              return (
                <Button
                  key={opt.value}
                  type="button"
                  size="sm"
                  variant={active ? 'default' : 'outline'}
                  className="h-8 text-xs"
                  onClick={() => setDirection(opt.value)}
                >
                  {opt.value === 'both' ? (
                    <ArrowUpDown className="h-3.5 w-3.5" />
                  ) : opt.value === 'up' ? (
                    <ArrowUp className="h-3.5 w-3.5" />
                  ) : (
                    <ArrowDown className="h-3.5 w-3.5" />
                  )}
                  {opt.label}
                </Button>
              );
            })}
          </div>

          <div className="flex items-center gap-2">
            <Label htmlFor="trace-depth-select" className="text-xs text-muted-foreground">
              追溯深度
            </Label>
            <SimpleSelect
              id="trace-depth-select"
              aria-label="追溯深度"
              value={String(depth)}
              onValueChange={(val) => {
                const parsed = Number(val);
                if (Number.isFinite(parsed)) {
                  setDepth(Math.min(10, Math.max(1, parsed)));
                }
              }}
              className="h-8 w-24 text-xs"
              options={DEPTH_OPTIONS}
            />
            <Button
              type="button"
              size="icon-sm"
              variant="outline"
              aria-label="刷新追溯"
              onClick={() => void traceQuery.refetch()}
              disabled={traceQuery.isFetching}
            >
              <RefreshCw
                className={`h-3.5 w-3.5 ${traceQuery.isFetching ? 'animate-spin' : ''}`}
              />
            </Button>
            <div className="flex items-center rounded-md border border-border bg-background p-0.5">
              <Button
                type="button"
                size="sm"
                variant={viewMode === 'list' ? 'default' : 'ghost'}
                className="h-7 px-2 text-xs"
                onClick={() => setViewMode('list')}
              >
                <List className="h-3.5 w-3.5" />
                列表
              </Button>
              <Button
                type="button"
                size="sm"
                variant={viewMode === 'graph' ? 'default' : 'ghost'}
                className="h-7 px-2 text-xs"
                onClick={() => setViewMode('graph')}
              >
                <Workflow className="h-3.5 w-3.5" />
                拓扑图
              </Button>
            </div>
          </div>
        </div>

        <div className="flex-1 space-y-4 overflow-y-auto px-6 py-4">
          {traceQuery.isLoading ? (
            <div className="flex items-center justify-center gap-2 py-12 text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 animate-spin text-primary" />
              <span>正在加载追溯图谱...</span>
            </div>
          ) : traceQuery.isError ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>追溯查询失败</AlertTitle>
              <AlertDescription>
                {traceQuery.error instanceof Error
                  ? traceQuery.error.message
                  : '请稍后重试'}
              </AlertDescription>
            </Alert>
          ) : !data ? (
            <div className="py-12 text-center text-xs text-muted-foreground">
              暂无追溯数据
            </div>
          ) : (
            <>
              {/* 根节点摘要 */}
              <div className="rounded-xl border border-primary/30 bg-primary/5 p-3.5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="space-y-1">
                    <div className="flex flex-wrap items-center gap-1.5">
                      <Badge variant="info">当前单据</Badge>
                      <span className="text-xs font-medium text-muted-foreground">
                        {data.root.pageName || data.root.pageCode}
                      </span>
                      <span className="font-mono text-sm font-semibold text-foreground">
                        {data.root.docNo || `#${data.root.recordId}`}
                      </span>
                      {data.isNoSource || data.root.noSource ? (
                        <Badge variant="warning">无源</Badge>
                      ) : null}
                      {data.root.isSuperseded ? (
                        <Badge variant="destructive">已被替代</Badge>
                      ) : null}
                    </div>
                  </div>
                  <div className="flex items-center gap-1.5">
                    <Badge variant={getDocStatusMeta(data.root.docStatus).variant}>
                      {getDocStatusMeta(data.root.docStatus).label}
                    </Badge>
                    <Badge variant={getProgressMeta(data.root.progress).variant}>
                      {getProgressMeta(data.root.progress).label}
                    </Badge>
                  </div>
                </div>
              </div>

              {/* 拓扑图或按页面分组列表 */}
              {viewMode === 'graph' ? (
                <FlowGraphCanvas<TraceNodeDto>
                  height={400}
                  compact
                  nodes={traceGraph.nodes}
                  edges={traceGraph.edges}
                  emptyText="当前单据暂无关联上下游节点"
                  onNodeClick={(node) => {
                    if (node.meta) {
                      handleClickNode(node.meta);
                    }
                  }}
                />
              ) : pageGroups.length === 0 ? (
                <div className="rounded-lg border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
                  当前单据暂无关联上下游单据
                </div>
              ) : (
                <div className="space-y-3">
                  {pageGroups.map((group) => (
                    <div
                      key={group.pageCode}
                      className="space-y-2 rounded-xl border border-border bg-card p-3.5"
                    >
                      <div className="flex items-center justify-between border-b border-border/60 pb-2">
                        <div className="flex items-center gap-2">
                          <span className="text-sm font-semibold text-foreground">
                            {group.pageName || group.pageCode}
                          </span>
                          <span className="font-mono text-[11px] text-muted-foreground">
                            ({group.pageCode})
                          </span>
                        </div>
                        <Badge variant="secondary" className="tabular-nums">
                          {group.count} 张
                        </Badge>
                      </div>

                      <div className="space-y-1.5">
                        {group.items.map((node) => {
                          const docStatusMeta = getDocStatusMeta(node.docStatus);
                          const progressMeta = getProgressMeta(node.progress);
                          const dirMeta = getDirectionBadge(
                            node.direction,
                            node.depth,
                          );
                          return (
                            <button
                              key={node.nodeKey || `${node.pageCode}:${node.recordId}`}
                              type="button"
                              onClick={() => handleClickNode(node)}
                              className="flex w-full cursor-pointer flex-wrap items-center justify-between gap-2 rounded-lg border border-border/70 bg-background px-3 py-2 text-left transition-colors hover:border-primary/50 hover:bg-muted/40"
                            >
                              <div className="flex flex-wrap items-center gap-2">
                                <Badge variant={dirMeta.variant} className="text-[10px]">
                                  {dirMeta.label}
                                </Badge>
                                <span className="font-mono text-xs font-semibold text-foreground">
                                  {node.docNo || `#${node.recordId}`}
                                </span>
                                <Badge variant={docStatusMeta.variant}>
                                  {docStatusMeta.label}
                                </Badge>
                                <Badge variant={progressMeta.variant}>
                                  {progressMeta.label}
                                </Badge>
                                {node.noSource ? (
                                  <Badge variant="warning">无源</Badge>
                                ) : null}
                                {node.isSuperseded ? (
                                  <Badge variant="destructive">已被替代</Badge>
                                ) : null}
                              </div>

                              <div className="flex items-center gap-2 text-xs text-muted-foreground">
                                {node.depth > 0 || node.qty > 0 ? (
                                  <span className="tabular-nums">
                                    关联数量：{node.qty}
                                  </span>
                                ) : null}
                                <ExternalLink className="h-3.5 w-3.5 text-primary" />
                              </div>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </>
          )}
        </div>
      </SheetContent>
    </Sheet>
  );
}
