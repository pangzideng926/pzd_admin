import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type PointerEvent as ReactPointerEvent,
} from 'react';
import {
  ArrowDownUp,
  ArrowLeftRight,
  Maximize2,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';
import { computeFlowGraphLayout } from './layout';
import type { FlowGraphCanvasProps, FlowGraphDirection } from './types';

function markerIdForColor(color: string): string {
  return `flow-arrow-${color.replace(/[^a-zA-Z0-9]/g, '') || 'default'}`;
}

/**
 * 零依赖 SVG + HTML DAG 有向图画布组件：
 * - 自动分层布局，支持横向 LR / 纵向 TB、缩放平移与自适应 Fit；
 * - 支持连线点击（编辑规则）、节点点击（追溯跳转）与从输出端口拖拽画线创建新连接。
 */
export function FlowGraphCanvas<TNodeMeta = unknown, TEdgeMeta = unknown>({
  nodes,
  edges,
  direction: initialDirection = 'LR',
  interactive = true,
  connectable = false,
  compact = false,
  autoFit = true,
  selectedNodeId,
  selectedEdgeId,
  onNodeClick,
  onEdgeClick,
  onConnect,
  height = 480,
  emptyText = '暂无拓扑节点或流转关系',
  toolbarExtra,
  className,
}: FlowGraphCanvasProps<TNodeMeta, TEdgeMeta>) {
  const viewportRef = useRef<HTMLDivElement | null>(null);
  const [direction, setDirection] = useState<FlowGraphDirection>(initialDirection);
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [hoveredEdgeId, setHoveredEdgeId] = useState<string | null>(null);
  const hasUserInteractedRef = useRef(false);

  const [panDrag, setPanDrag] = useState<{
    startClientX: number;
    startClientY: number;
    origPanX: number;
    origPanY: number;
  } | null>(null);

  const [connectDrag, setConnectDrag] = useState<{
    sourceId: string;
    startX: number;
    startY: number;
    currentX: number;
    currentY: number;
    hoverTargetId: string | null;
  } | null>(null);

  const layout = useMemo(
    () => computeFlowGraphLayout(nodes, edges, { direction, compact }),
    [nodes, edges, direction, compact],
  );

  const uniqueMarkerColors = useMemo(() => {
    const set = new Set<string>(['#2563eb']);
    for (const e of layout.edges) {
      set.add(e.strokeColor);
    }
    return Array.from(set);
  }, [layout.edges]);

  const toWorldPoint = (clientX: number, clientY: number) => {
    const rect = viewportRef.current?.getBoundingClientRect();
    if (!rect || (rect.width === 0 && rect.height === 0)) {
      return { x: clientX, y: clientY };
    }
    return {
      x: (clientX - rect.left - pan.x) / zoom,
      y: (clientY - rect.top - pan.y) / zoom,
    };
  };

  useEffect(() => {
    if (!panDrag) return;
    const handleMove = (e: PointerEvent) => {
      setPan({
        x: panDrag.origPanX + (e.clientX - panDrag.startClientX),
        y: panDrag.origPanY + (e.clientY - panDrag.startClientY),
      });
    };
    const handleUp = () => setPanDrag(null);
    window.addEventListener('pointermove', handleMove);
    window.addEventListener('pointerup', handleUp);
    return () => {
      window.removeEventListener('pointermove', handleMove);
      window.removeEventListener('pointerup', handleUp);
    };
  }, [panDrag]);

  useEffect(() => {
    if (!connectDrag) return;
    const handleMove = (e: PointerEvent) => {
      const pt = toWorldPoint(e.clientX, e.clientY);
      const rect = viewportRef.current?.getBoundingClientRect();
      const hitTargetId =
        rect && (rect.width > 0 || rect.height > 0)
          ? (() => {
              const target = layout.nodes.find(
                (nl) =>
                  nl.node.id !== connectDrag.sourceId &&
                  pt.x >= nl.x - 16 &&
                  pt.x <= nl.x + nl.width + 16 &&
                  pt.y >= nl.y - 16 &&
                  pt.y <= nl.y + nl.height + 16,
              );
              return target?.node.id ?? null;
            })()
          : null;
      setConnectDrag((prev) =>
        prev
          ? {
              ...prev,
              currentX: pt.x,
              currentY: pt.y,
              hoverTargetId: hitTargetId,
            }
          : null,
      );
    };
    const handleUp = (e: PointerEvent) => {
      let targetId: string | null = null;
      if (typeof document.elementsFromPoint === 'function') {
        const els = document.elementsFromPoint(e.clientX, e.clientY);
        for (const el of els) {
          const hit = (el as HTMLElement)
            .closest?.('[data-graph-node]')
            ?.getAttribute('data-graph-node');
          if (hit && hit !== connectDrag.sourceId) {
            targetId = hit;
            break;
          }
        }
      }
      if (!targetId) {
        const target = e.target as HTMLElement | null;
        const directHit = target
          ?.closest?.('[data-graph-node]')
          ?.getAttribute('data-graph-node');
        if (directHit && directHit !== connectDrag.sourceId) {
          targetId = directHit;
        }
      }
      if (!targetId) {
        const pt = toWorldPoint(e.clientX, e.clientY);
        const boxHit = layout.nodes.find(
          (nl) =>
            nl.node.id !== connectDrag.sourceId &&
            pt.x >= nl.x - 16 &&
            pt.x <= nl.x + nl.width + 16 &&
            pt.y >= nl.y - 16 &&
            pt.y <= nl.y + nl.height + 16,
        );
        targetId = boxHit?.node.id ?? null;
      }
      const sourceId = connectDrag.sourceId;
      setConnectDrag(null);
      if (targetId && targetId !== sourceId) {
        onConnect?.(sourceId, targetId);
      }
    };
    window.addEventListener('pointermove', handleMove);
    window.addEventListener('pointerup', handleUp);
    return () => {
      window.removeEventListener('pointermove', handleMove);
      window.removeEventListener('pointerup', handleUp);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [connectDrag?.sourceId, layout.nodes, pan, zoom, onConnect]);

  const applyFitToDimensions = useCallback(
    (vpWidth: number, vpHeight: number) => {
      if (vpWidth <= 0 || vpHeight <= 0 || layout.width <= 0 || layout.height <= 0) {
        return false;
      }
      const nextZoom = Math.min(
        1.1,
        Math.max(
          0.45,
          Math.min((vpWidth - 24) / layout.width, (vpHeight - 24) / layout.height),
        ),
      );
      const rounded = Math.round(nextZoom * 100) / 100;
      setZoom(rounded);
      setPan({
        x: Math.max(0, Math.round((vpWidth - layout.width * rounded) / 2)),
        y: Math.max(0, Math.round((vpHeight - layout.height * rounded) / 2)),
      });
      return true;
    },
    [layout.width, layout.height],
  );

  const graphSignature = useMemo(
    () =>
      `${direction}:${nodes.map((n) => n.id).join(',')}|${edges.map((e) => e.id).join(',')}`,
    [direction, nodes, edges],
  );

  useEffect(() => {
    hasUserInteractedRef.current = false;
  }, [graphSignature]);

  useEffect(() => {
    if (!autoFit || nodes.length === 0) return;
    const el = viewportRef.current;
    if (!el) return;

    const tryAutoFit = (w: number, h: number) => {
      if (!hasUserInteractedRef.current) {
        applyFitToDimensions(w, h);
      }
    };

    const rect = el.getBoundingClientRect();
    tryAutoFit(rect.width, rect.height);

    if (typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver((entries) => {
      for (const entry of entries) {
        const { width: ew, height: eh } = entry.contentRect;
        if (ew > 0 && eh > 0) {
          tryAutoFit(ew, eh);
        }
      }
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, [autoFit, nodes.length, applyFitToDimensions, graphSignature]);

  const handleFitView = () => {
    hasUserInteractedRef.current = false;
    const rect = viewportRef.current?.getBoundingClientRect();
    if (!rect || !applyFitToDimensions(rect.width, rect.height)) {
      setZoom(1);
      setPan({ x: 0, y: 0 });
    }
  };

  const handleStartConnect = (
    e: ReactPointerEvent<HTMLButtonElement>,
    sourceId: string,
    portX: number,
    portY: number,
  ) => {
    if (!connectable) return;
    e.stopPropagation();
    e.preventDefault();
    setConnectDrag({
      sourceId,
      startX: portX,
      startY: portY,
      currentX: portX,
      currentY: portY,
      hoverTargetId: null,
    });
  };

  return (
    <div
      className={cn(
        'flex flex-col overflow-hidden rounded-xl border border-border bg-card',
        className,
      )}
    >
      {/* 顶部画布控制栏 */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border bg-muted/25 px-3 py-2">
        <div className="flex flex-wrap items-center gap-1.5">
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 px-2 text-xs"
            aria-label="切换布局方向"
            onClick={() => setDirection((d) => (d === 'LR' ? 'TB' : 'LR'))}
          >
            {direction === 'LR' ? (
              <ArrowLeftRight className="h-3.5 w-3.5" />
            ) : (
              <ArrowDownUp className="h-3.5 w-3.5" />
            )}
            {direction === 'LR' ? '横向布局' : '纵向布局'}
          </Button>
          {connectable ? (
            <span className="text-[11px] text-muted-foreground">
              提示：从节点右侧蓝点拖线到目标节点即可新建流转规则
            </span>
          ) : null}
          {toolbarExtra}
        </div>

        <div className="flex items-center gap-1">
          <Button
            type="button"
            variant="outline"
            size="icon-sm"
            className="h-7 w-7"
            aria-label="缩小画布"
            onClick={() => {
              hasUserInteractedRef.current = true;
              setZoom((z) => Math.max(0.4, Math.round((z - 0.15) * 100) / 100));
            }}
          >
            <ZoomOut className="h-3.5 w-3.5" />
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-7 px-2 font-mono text-xs tabular-nums"
            aria-label="重置缩放"
            onClick={() => {
              hasUserInteractedRef.current = true;
              setZoom(1);
              setPan({ x: 0, y: 0 });
            }}
          >
            {Math.round(zoom * 100)}%
          </Button>
          <Button
            type="button"
            variant="outline"
            size="icon-sm"
            className="h-7 w-7"
            aria-label="放大画布"
            onClick={() => {
              hasUserInteractedRef.current = true;
              setZoom((z) => Math.min(2, Math.round((z + 0.15) * 100) / 100));
            }}
          >
            <ZoomIn className="h-3.5 w-3.5" />
          </Button>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 px-2 text-xs"
            aria-label="适应画布"
            onClick={handleFitView}
          >
            <Maximize2 className="h-3.5 w-3.5" />
            适应画布
          </Button>
        </div>
      </div>

      {/* 主视口区域 */}
      <div
        ref={viewportRef}
        data-testid="flow-graph-viewport"
        className={cn(
          'relative w-full overflow-auto bg-[radial-gradient(#cbd5e1_1px,transparent_1px)] [background-size:18px_18px] select-none dark:bg-[radial-gradient(#334155_1px,transparent_1px)]',
          interactive && 'cursor-grab active:cursor-grabbing',
        )}
        style={{ height }}
        onPointerDown={(e) => {
          if (!interactive) return;
          if ((e.target as HTMLElement).closest('[data-graph-node],[data-graph-edge],[data-port-out]')) {
            return;
          }
          hasUserInteractedRef.current = true;
          setPanDrag({
            startClientX: e.clientX,
            startClientY: e.clientY,
            origPanX: pan.x,
            origPanY: pan.y,
          });
        }}
      >
        {nodes.length === 0 ? (
          <div className="flex h-full items-center justify-center p-6 text-xs text-muted-foreground">
            {emptyText}
          </div>
        ) : (
          <div
            className="relative origin-top-left"
            style={{
              width: layout.width,
              height: layout.height,
              transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom})`,
            }}
          >
            {/* SVG 底层连线与箭头 */}
            <svg
              width={layout.width}
              height={layout.height}
              className="pointer-events-none absolute inset-0 overflow-visible"
            >
              <defs>
                {uniqueMarkerColors.map((color) => (
                  <marker
                    key={color}
                    id={markerIdForColor(color)}
                    viewBox="0 0 10 10"
                    refX="9"
                    refY="5"
                    markerWidth="7"
                    markerHeight="7"
                    orient="auto-start-reverse"
                  >
                    <path d="M 0 1 L 10 5 L 0 9 z" fill={color} />
                  </marker>
                ))}
              </defs>

              {layout.edges.map((edgeGeo) => {
                const { edge } = edgeGeo;
                const active =
                  edge.selected ||
                  edge.id === selectedEdgeId ||
                  edge.id === hoveredEdgeId;
                return (
                  <g key={edge.id} className="pointer-events-auto">
                    {/* 透明加粗命中热区 */}
                    <path
                      d={edgeGeo.pathD}
                      fill="none"
                      stroke="transparent"
                      strokeWidth={14}
                      className={onEdgeClick ? 'cursor-pointer' : undefined}
                      onMouseEnter={() => setHoveredEdgeId(edge.id)}
                      onMouseLeave={() => setHoveredEdgeId(null)}
                      onClick={(e) => {
                        e.stopPropagation();
                        onEdgeClick?.(edge);
                      }}
                    />
                    <path
                      d={edgeGeo.pathD}
                      fill="none"
                      stroke={edgeGeo.strokeColor}
                      strokeWidth={active ? 2.6 : 1.8}
                      strokeDasharray={edge.dashed || edge.disabled ? '6 4' : undefined}
                      strokeOpacity={edge.disabled ? 0.55 : active ? 1 : 0.85}
                      markerEnd={`url(#${markerIdForColor(edgeGeo.strokeColor)})`}
                      className={cn(
                        'transition-all',
                        onEdgeClick && 'cursor-pointer',
                      )}
                      onMouseEnter={() => setHoveredEdgeId(edge.id)}
                      onMouseLeave={() => setHoveredEdgeId(null)}
                      onClick={(e) => {
                        e.stopPropagation();
                        onEdgeClick?.(edge);
                      }}
                    />
                  </g>
                );
              })}

              {/* 拖拽画线临时预览线 */}
              {connectDrag ? (
                <path
                  d={`M ${connectDrag.startX} ${connectDrag.startY} L ${connectDrag.currentX} ${connectDrag.currentY}`}
                  fill="none"
                  stroke="#2563eb"
                  strokeWidth={2.2}
                  strokeDasharray="5 4"
                  markerEnd={`url(#${markerIdForColor('#2563eb')})`}
                />
              ) : null}
            </svg>

            {/* HTML 节点卡片层 */}
            {layout.nodes.map((nl) => {
              const { node } = nl;
              const isSelected = node.id === selectedNodeId;
              const isDropTarget = connectDrag?.hoverTargetId === node.id;
              const outPortX = direction === 'LR' ? nl.x + nl.width : nl.x + nl.width / 2;
              const outPortY = direction === 'LR' ? nl.y + nl.height / 2 : nl.y + nl.height;

              return (
                <div
                  key={node.id}
                  data-graph-node={node.id}
                  role={onNodeClick ? 'button' : undefined}
                  tabIndex={onNodeClick ? 0 : undefined}
                  aria-label={node.label}
                  onMouseEnter={() => {
                    if (connectDrag && connectDrag.sourceId !== node.id) {
                      setConnectDrag((prev) =>
                        prev ? { ...prev, hoverTargetId: node.id } : null,
                      );
                    }
                  }}
                  onClick={(e) => {
                    e.stopPropagation();
                    onNodeClick?.(node);
                  }}
                  onKeyDown={(e) => {
                    if (onNodeClick && (e.key === 'Enter' || e.key === ' ')) {
                      e.preventDefault();
                      onNodeClick(node);
                    }
                  }}
                  style={{
                    left: nl.x,
                    top: nl.y,
                    width: nl.width,
                    height: nl.height,
                  }}
                  className={cn(
                    'group absolute z-10 flex flex-col justify-between rounded-xl border bg-background px-3 py-2 shadow-xs transition-all',
                    onNodeClick && 'cursor-pointer hover:border-primary hover:shadow-md',
                    node.highlight && 'border-primary bg-primary/5 ring-2 ring-primary/20',
                    isSelected && 'border-primary ring-2 ring-primary/35',
                    isDropTarget && 'border-primary ring-2 ring-primary/50 bg-primary/10',
                    node.dimmed && 'opacity-65',
                  )}
                >
                  {/* 输入端口视觉锚点 */}
                  <span
                    data-port-in={node.id}
                    className={cn(
                      'pointer-events-none absolute h-2.5 w-2.5 rounded-full border border-border bg-background',
                      direction === 'LR'
                        ? 'top-1/2 -left-1.5 -translate-y-1/2'
                        : '-top-1.5 left-1/2 -translate-x-1/2',
                      isDropTarget && 'border-primary bg-primary',
                    )}
                  />

                  <div className="flex items-start justify-between gap-1.5">
                    <span
                      className={cn(
                        'truncate font-semibold text-foreground',
                        compact ? 'text-xs' : 'text-sm',
                      )}
                      title={node.label}
                    >
                      {node.label}
                    </span>
                    {node.badge ? (
                      <Badge
                        variant={node.badgeVariant ?? 'secondary'}
                        className="shrink-0 px-1.5 py-0 text-[10px]"
                      >
                        {node.badge}
                      </Badge>
                    ) : null}
                  </div>
                  {node.subtitle ? (
                    <div
                      className="truncate font-mono text-[11px] text-muted-foreground"
                      title={node.subtitle}
                    >
                      {node.subtitle}
                    </div>
                  ) : null}

                  {/* 输出拖拽连接端口 */}
                  {connectable ? (
                    <button
                      type="button"
                      data-port-out={node.id}
                      aria-label={`从 ${node.label} 拖线连接`}
                      title="按住拖线到目标单据节点"
                      onPointerDown={(e) =>
                        handleStartConnect(e, node.id, outPortX, outPortY)
                      }
                      onClick={(e) => e.stopPropagation()}
                      className={cn(
                        'absolute flex h-3.5 w-3.5 cursor-crosshair items-center justify-center rounded-full border-2 border-primary bg-background shadow-xs transition-transform hover:scale-125',
                        direction === 'LR'
                          ? 'top-1/2 -right-2 -translate-y-1/2'
                          : '-bottom-2 left-1/2 -translate-x-1/2',
                      )}
                    >
                      <span className="h-1.5 w-1.5 rounded-full bg-primary" />
                    </button>
                  ) : null}
                </div>
              );
            })}

            {/* 连线中间标签 Pill 层 */}
            {layout.edges.map((edgeGeo) => {
              const { edge } = edgeGeo;
              if (!edge.label && !edge.subLabel) return null;
              const active =
                edge.selected ||
                edge.id === selectedEdgeId ||
                edge.id === hoveredEdgeId;
              return (
                <button
                  key={`label-${edge.id}`}
                  type="button"
                  data-graph-edge={edge.id}
                  aria-label={edge.label || edge.id}
                  onMouseEnter={() => setHoveredEdgeId(edge.id)}
                  onMouseLeave={() => setHoveredEdgeId(null)}
                  onClick={(e) => {
                    e.stopPropagation();
                    onEdgeClick?.(edge);
                  }}
                  style={{
                    left: edgeGeo.labelX,
                    top: edgeGeo.labelY,
                    transform: 'translate(-50%, -50%)',
                    borderColor: active ? edgeGeo.strokeColor : undefined,
                  }}
                  className={cn(
                    'absolute z-20 flex max-w-44 items-center gap-1 rounded-full border border-border bg-background/95 px-2 py-0.5 text-[11px] shadow-xs transition-all',
                    onEdgeClick ? 'cursor-pointer hover:shadow-sm' : 'cursor-default',
                    edge.disabled && 'text-muted-foreground opacity-75',
                    active && 'z-30 ring-1 ring-primary/40',
                  )}
                >
                  <span
                    className="h-1.5 w-1.5 shrink-0 rounded-full"
                    style={{ backgroundColor: edgeGeo.strokeColor }}
                  />
                  <span className="truncate font-medium text-foreground">
                    {edge.label}
                  </span>
                  {edge.subLabel ? (
                    <span className="shrink-0 text-[10px] text-muted-foreground">
                      · {edge.subLabel}
                    </span>
                  ) : null}
                </button>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
}
