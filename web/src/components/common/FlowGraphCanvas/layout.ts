import type {
  FlowGraphDirection,
  FlowGraphEdge,
  FlowGraphEdgeLayout,
  FlowGraphLayoutResult,
  FlowGraphNode,
  FlowGraphNodeLayout,
} from './types';

interface LayoutMetrics {
  nodeWidth: number;
  nodeHeight: number;
  gapX: number;
  gapY: number;
  padding: number;
}

const DEFAULT_METRICS: LayoutMetrics = {
  nodeWidth: 184,
  nodeHeight: 74,
  gapX: 112,
  gapY: 36,
  padding: 40,
};

const COMPACT_METRICS: LayoutMetrics = {
  nodeWidth: 152,
  nodeHeight: 60,
  gapX: 84,
  gapY: 26,
  padding: 24,
};

/**
 * 纯 TypeScript DAG 分层拓扑布局算法：
 * - DFS 识别回边破环，保证存在环路时仍可稳定分层；
 * - 多连通分量垂直分块排布，单节点（孤立点）独立置于下方行避免挤压主链路；
 * - 支持横向（LR）与纵向（TB）两种方向，并为平行/双向边分配对称法向弯弧偏移避免标签遮挡。
 */
export function computeFlowGraphLayout<
  TNodeMeta = unknown,
  TEdgeMeta = unknown,
>(
  rawNodes: ReadonlyArray<FlowGraphNode<TNodeMeta>>,
  rawEdges: ReadonlyArray<FlowGraphEdge<TEdgeMeta>>,
  options: {
    direction?: FlowGraphDirection;
    compact?: boolean;
  } = {},
): FlowGraphLayoutResult<TNodeMeta, TEdgeMeta> {
  const direction = options.direction ?? 'LR';
  const metrics = options.compact ? COMPACT_METRICS : DEFAULT_METRICS;

  if (rawNodes.length === 0) {
    return { nodes: [], edges: [], width: 0, height: 0 };
  }

  const nodeMap = new Map<string, FlowGraphNode<TNodeMeta>>();
  const orderedNodes: Array<FlowGraphNode<TNodeMeta>> = [];
  for (const n of rawNodes) {
    if (!nodeMap.has(n.id)) {
      nodeMap.set(n.id, n);
      orderedNodes.push(n);
    }
  }

  const validEdges = rawEdges.filter(
    (e) => nodeMap.has(e.source) && nodeMap.has(e.target),
  );

  // 计算连通分量（无向邻接）
  const undirected = new Map<string, Set<string>>();
  for (const n of orderedNodes) undirected.set(n.id, new Set());
  for (const e of validEdges) {
    undirected.get(e.source)!.add(e.target);
    undirected.get(e.target)!.add(e.source);
  }

  const compVisited = new Set<string>();
  const connectedComps: string[][] = [];
  const isolatedNodes: string[] = [];

  for (const n of orderedNodes) {
    if (compVisited.has(n.id)) continue;
    const queue = [n.id];
    compVisited.add(n.id);
    const comp: string[] = [];
    while (queue.length > 0) {
      const cur = queue.shift()!;
      comp.push(cur);
      for (const next of undirected.get(cur) ?? []) {
        if (!compVisited.has(next)) {
          compVisited.add(next);
          queue.push(next);
        }
      }
    }
    if (comp.length === 1 && (undirected.get(comp[0])?.size ?? 0) === 0) {
      isolatedNodes.push(comp[0]);
    } else {
      connectedComps.push(comp);
    }
  }

  const nodeLayoutsMap = new Map<string, FlowGraphNodeLayout<TNodeMeta>>();
  let blockOffset = metrics.padding;

  const placeComponent = (compIds: string[], isIsolatedGrid: boolean) => {
    if (compIds.length === 0) return;

    if (isIsolatedGrid) {
      const cols = Math.max(1, Math.min(4, Math.ceil(Math.sqrt(compIds.length))));
      compIds.forEach((id, idx) => {
        const col = idx % cols;
        const row = Math.floor(idx / cols);
        const primaryPos =
          metrics.padding +
          col *
            ((direction === 'LR' ? metrics.nodeWidth : metrics.nodeHeight) +
              Math.round(metrics.gapX * 0.55));
        const crossPos =
          blockOffset +
          row *
            ((direction === 'LR' ? metrics.nodeHeight : metrics.nodeWidth) +
              metrics.gapY);
        const x = direction === 'LR' ? primaryPos : crossPos;
        const y = direction === 'LR' ? crossPos : primaryPos;
        nodeLayoutsMap.set(id, {
          node: nodeMap.get(id)!,
          layer: col,
          order: row,
          x,
          y,
          width: metrics.nodeWidth,
          height: metrics.nodeHeight,
        });
      });
      const totalRows = Math.ceil(compIds.length / cols);
      const cellCross =
        (direction === 'LR' ? metrics.nodeHeight : metrics.nodeWidth) + metrics.gapY;
      blockOffset += totalRows * cellCross;
      return;
    }

    const compSet = new Set(compIds);
    const compEdges = validEdges.filter(
      (e) => e.source !== e.target && compSet.has(e.source) && compSet.has(e.target),
    );

    // DFS 破环：剔除回边以构建 DAG
    const outgoing = new Map<string, string[]>();
    for (const id of compIds) outgoing.set(id, []);
    for (const e of compEdges) {
      outgoing.get(e.source)!.push(e.target);
    }

    const color = new Map<string, 0 | 1 | 2>(); // 0=unvisited, 1=visiting, 2=done
    const dagEdges: Array<{ source: string; target: string }> = [];
    const dfsVisit = (u: string) => {
      color.set(u, 1);
      for (const v of outgoing.get(u) ?? []) {
        const c = color.get(v) ?? 0;
        if (c === 0) {
          dagEdges.push({ source: u, target: v });
          dfsVisit(v);
        } else if (c === 2) {
          dagEdges.push({ source: u, target: v });
        }
        // c === 1 为回边，破环跳过
      }
      color.set(u, 2);
    };
    for (const id of compIds) {
      if ((color.get(id) ?? 0) === 0) {
        dfsVisit(id);
      }
    }

    // 拓扑层级分配（最长路径分层）
    const inDeg = new Map<string, number>();
    const dagOut = new Map<string, string[]>();
    const dagIn = new Map<string, string[]>();
    for (const id of compIds) {
      inDeg.set(id, 0);
      dagOut.set(id, []);
      dagIn.set(id, []);
    }
    for (const e of dagEdges) {
      dagOut.get(e.source)!.push(e.target);
      dagIn.get(e.target)!.push(e.source);
      inDeg.set(e.target, (inDeg.get(e.target) ?? 0) + 1);
    }

    const layerMap = new Map<string, number>();
    const topoOrder: string[] = [];
    const queue = compIds.filter((id) => (inDeg.get(id) ?? 0) === 0);
    for (const id of queue) {
      layerMap.set(id, 0);
    }
    while (queue.length > 0) {
      const u = queue.shift()!;
      topoOrder.push(u);
      const uLayer = layerMap.get(u) ?? 0;
      for (const v of dagOut.get(u) ?? []) {
        layerMap.set(v, Math.max(layerMap.get(v) ?? 0, uLayer + 1));
        const nextDeg = (inDeg.get(v) ?? 1) - 1;
        inDeg.set(v, nextDeg);
        if (nextDeg === 0) {
          queue.push(v);
        }
      }
    }

    const maxLayer = Math.max(0, ...Array.from(layerMap.values()));
    const layers: string[][] = Array.from({ length: maxLayer + 1 }, () => []);
    for (const id of topoOrder) {
      layers[layerMap.get(id) ?? 0].push(id);
    }

    // Barycenter 层内排序以减少交叉
    const orderInLayer = new Map<string, number>();
    for (let l = 0; l < layers.length; l++) {
      if (l > 0) {
        layers[l].sort((a, b) => {
          const parentsA = dagIn.get(a) ?? [];
          const parentsB = dagIn.get(b) ?? [];
          const avgA =
            parentsA.length > 0
              ? parentsA.reduce((s, p) => s + (orderInLayer.get(p) ?? 0), 0) /
                parentsA.length
              : 0;
          const avgB =
            parentsB.length > 0
              ? parentsB.reduce((s, p) => s + (orderInLayer.get(p) ?? 0), 0) /
                parentsB.length
              : 0;
          return avgA - avgB;
        });
      }
      layers[l].forEach((id, idx) => orderInLayer.set(id, idx));
    }

    const maxNodesInAnyLayer = Math.max(1, ...layers.map((l) => l.length));
    const nodeCrossSize =
      direction === 'LR' ? metrics.nodeHeight : metrics.nodeWidth;
    const nodeMainSize =
      direction === 'LR' ? metrics.nodeWidth : metrics.nodeHeight;
    const blockCrossSpan =
      maxNodesInAnyLayer * nodeCrossSize +
      Math.max(0, maxNodesInAnyLayer - 1) * metrics.gapY;

    layers.forEach((layerIds, layerIdx) => {
      const layerCrossSpan =
        layerIds.length * nodeCrossSize +
        Math.max(0, layerIds.length - 1) * metrics.gapY;
      const centerOffset = (blockCrossSpan - layerCrossSpan) / 2;
      const mainPos = metrics.padding + layerIdx * (nodeMainSize + metrics.gapX);

      layerIds.forEach((id, orderIdx) => {
        const crossPos =
          blockOffset + centerOffset + orderIdx * (nodeCrossSize + metrics.gapY);
        const x = direction === 'LR' ? mainPos : crossPos;
        const y = direction === 'LR' ? crossPos : mainPos;
        nodeLayoutsMap.set(id, {
          node: nodeMap.get(id)!,
          layer: layerIdx,
          order: orderIdx,
          x,
          y,
          width: metrics.nodeWidth,
          height: metrics.nodeHeight,
        });
      });
    });

    blockOffset += blockCrossSpan + metrics.gapY * 1.3;
  };

  for (const comp of connectedComps) {
    placeComponent(comp, false);
  }
  if (isolatedNodes.length > 0) {
    placeComponent(isolatedNodes, true);
  }

  const nodeLayouts = orderedNodes
    .map((n) => nodeLayoutsMap.get(n.id)!)
    .filter(Boolean);

  // 为同对节点间的平行/双向边分组，分配法向错开量避免文字与箭头叠在一起
  const pairGroups = new Map<string, string[]>();
  for (const e of validEdges) {
    const pairKey =
      e.source <= e.target ? `${e.source}__${e.target}` : `${e.target}__${e.source}`;
    const list = pairGroups.get(pairKey) ?? [];
    list.push(e.id);
    pairGroups.set(pairKey, list);
  }

  const edgeLayouts: Array<FlowGraphEdgeLayout<TEdgeMeta>> = validEdges.map(
    (edge) => {
      const src = nodeLayoutsMap.get(edge.source)!;
      const dst = nodeLayoutsMap.get(edge.target)!;
      const strokeColor = edge.disabled
        ? '#9ca3af'
        : (edge.color ?? '#2563eb');

      if (edge.source === edge.target) {
        // 自环弧线
        const sx = src.x + src.width - 20;
        const sy = src.y;
        const pathD = `M ${sx} ${sy} C ${sx + 34} ${sy - 46}, ${sx - 56} ${sy - 46}, ${src.x + src.width - 48} ${sy}`;
        return {
          edge,
          pathD,
          startX: sx,
          startY: sy,
          endX: src.x + src.width - 48,
          endY: sy,
          labelX: sx - 10,
          labelY: sy - 38,
          strokeColor,
        };
      }

      const pairKey =
        edge.source <= edge.target
          ? `${edge.source}__${edge.target}`
          : `${edge.target}__${edge.source}`;
      const group = pairGroups.get(pairKey) ?? [edge.id];
      const idxInGroup = group.indexOf(edge.id);
      const offsetIndex = idxInGroup - (group.length - 1) / 2;
      const laneOffset = offsetIndex * 34;

      const isBackward =
        direction === 'LR' ? dst.x < src.x : dst.y < src.y;

      let startX: number;
      let startY: number;
      let endX: number;
      let endY: number;
      let c1x: number;
      let c1y: number;
      let c2x: number;
      let c2y: number;

      if (direction === 'LR') {
        startX = src.x + src.width;
        startY = src.y + src.height / 2;
        endX = dst.x;
        endY = dst.y + dst.height / 2;

        if (isBackward) {
          // 反向边绕行上方或下方
          const arcY =
            Math.min(src.y, dst.y) - 44 - Math.abs(offsetIndex) * 28;
          c1x = startX + 36;
          c1y = arcY;
          c2x = endX - 36;
          c2y = arcY;
        } else {
          const dx = Math.max(44, Math.abs(endX - startX) * 0.45);
          c1x = startX + dx;
          c1y = startY + laneOffset;
          c2x = endX - dx;
          c2y = endY + laneOffset;
        }
      } else {
        startX = src.x + src.width / 2;
        startY = src.y + src.height;
        endX = dst.x + dst.width / 2;
        endY = dst.y;

        if (isBackward) {
          const arcX =
            Math.max(src.x + src.width, dst.x + dst.width) +
            44 +
            Math.abs(offsetIndex) * 28;
          c1x = arcX;
          c1y = startY + 32;
          c2x = arcX;
          c2y = endY - 32;
        } else {
          const dy = Math.max(38, Math.abs(endY - startY) * 0.45);
          c1x = startX + laneOffset;
          c1y = startY + dy;
          c2x = endX + laneOffset;
          c2y = endY - dy;
        }
      }

      const pathD = `M ${startX} ${startY} C ${c1x} ${c1y}, ${c2x} ${c2y}, ${endX} ${endY}`;
      // 三次贝塞尔 t=0.5 中点坐标
      const labelX = 0.125 * startX + 0.375 * c1x + 0.375 * c2x + 0.125 * endX;
      const labelY = 0.125 * startY + 0.375 * c1y + 0.375 * c2y + 0.125 * endY;

      return {
        edge,
        pathD,
        startX,
        startY,
        endX,
        endY,
        labelX,
        labelY,
        strokeColor,
      };
    },
  );

  const maxX = Math.max(
    400,
    ...nodeLayouts.map((n) => n.x + n.width + metrics.padding),
    ...edgeLayouts.map((e) => Math.max(e.startX, e.endX, e.labelX + 70)),
  );
  const maxY = Math.max(
    220,
    ...nodeLayouts.map((n) => n.y + n.height + metrics.padding),
    ...edgeLayouts.map((e) => Math.max(e.startY, e.endY, e.labelY + 36)),
  );

  return {
    nodes: nodeLayouts,
    edges: edgeLayouts,
    width: Math.ceil(maxX),
    height: Math.ceil(maxY),
  };
}
