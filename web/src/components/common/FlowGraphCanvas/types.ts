import type { ReactNode } from 'react';
import type { BadgeProps } from '@/components/ui/badge';

export type FlowGraphDirection = 'LR' | 'TB';

export interface FlowGraphNode<TMeta = unknown> {
  id: string;
  label: string;
  subtitle?: string;
  badge?: string;
  badgeVariant?: BadgeProps['variant'];
  category?: string;
  highlight?: boolean;
  dimmed?: boolean;
  meta?: TMeta;
}

export interface FlowGraphEdge<TMeta = unknown> {
  id: string;
  source: string;
  target: string;
  label?: string;
  subLabel?: string;
  color?: string;
  dashed?: boolean;
  disabled?: boolean;
  selected?: boolean;
  meta?: TMeta;
}

export interface FlowGraphNodeLayout<TMeta = unknown> {
  node: FlowGraphNode<TMeta>;
  layer: number;
  order: number;
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface FlowGraphEdgeLayout<TMeta = unknown> {
  edge: FlowGraphEdge<TMeta>;
  pathD: string;
  startX: number;
  startY: number;
  endX: number;
  endY: number;
  labelX: number;
  labelY: number;
  strokeColor: string;
}

export interface FlowGraphLayoutResult<TNodeMeta = unknown, TEdgeMeta = unknown> {
  nodes: Array<FlowGraphNodeLayout<TNodeMeta>>;
  edges: Array<FlowGraphEdgeLayout<TEdgeMeta>>;
  width: number;
  height: number;
}

export interface FlowGraphCanvasProps<TNodeMeta = unknown, TEdgeMeta = unknown> {
  nodes: ReadonlyArray<FlowGraphNode<TNodeMeta>>;
  edges: ReadonlyArray<FlowGraphEdge<TEdgeMeta>>;
  direction?: FlowGraphDirection;
  interactive?: boolean;
  connectable?: boolean;
  compact?: boolean;
  autoFit?: boolean;
  selectedNodeId?: string | null;
  selectedEdgeId?: string | null;
  onNodeClick?: (node: FlowGraphNode<TNodeMeta>) => void;
  onEdgeClick?: (edge: FlowGraphEdge<TEdgeMeta>) => void;
  onConnect?: (sourceId: string, targetId: string) => void;
  height?: number | string;
  emptyText?: string;
  toolbarExtra?: ReactNode;
  className?: string;
}
