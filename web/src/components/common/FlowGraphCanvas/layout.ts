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
  gapX: 224,
  gapY: 48,
  padding: 48,
};

const COMPACT_METRICS: LayoutMetrics = {
  nodeWidth: 156,
  nodeHeight: 62,
  gapX: 196,
  gapY: 36,
  padding: 36,
};

interface RectBox {
  cx: number;
  cy: number;
  w: number;
  h: number;
}

function estimateLabelSize<TMeta>(edge: FlowGraphEdge<TMeta>): { w: number; h: number } {
  if (!edge.label && !edge.subLabel) {
    return { w: 0, h: 0 };
  }
  const textLen = (edge.label?.length ?? 0) + (edge.subLabel?.length ?? 0);
  return {
    w: Math.min(176, Math.max(92, textLen * 9 + 36)),
    h: 26,
  };
}

function boxesOverlap(a: RectBox, b: RectBox, padX = 0, padY = 0): boolean {
  return (
    Math.abs(a.cx - b.cx) < (a.w + b.w) / 2 + padX &&
    Math.abs(a.cy - b.cy) < (a.h + b.h) / 2 + padY
  );
}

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

  interface EdgeGeometryDraft {
    edge: FlowGraphEdge<TEdgeMeta>;
    isSelfLoop: boolean;
    startX: number;
    startY: number;
    c1x: number;
    c1y: number;
    c2x: number;
    c2y: number;
    endX: number;
    endY: number;
    labelX: number;
    labelY: number;
    labelW: number;
    labelH: number;
    strokeColor: string;
  }

  const edgeDrafts: EdgeGeometryDraft[] = validEdges.map((edge) => {
    const src = nodeLayoutsMap.get(edge.source)!;
    const dst = nodeLayoutsMap.get(edge.target)!;
    const strokeColor = edge.disabled
      ? '#9ca3af'
      : (edge.color ?? '#2563eb');
    const labelSize = estimateLabelSize(edge);

    if (edge.source === edge.target) {
      // 自环弧线
      const sx = src.x + src.width - 20;
      const sy = src.y;
      const ex = src.x + src.width - 48;
      return {
        edge,
        isSelfLoop: true,
        startX: sx,
        startY: sy,
        c1x: sx + 34,
        c1y: sy - 46,
        c2x: sx - 56,
        c2y: sy - 46,
        endX: ex,
        endY: sy,
        labelX: sx - 10,
        labelY: sy - 42,
        labelW: labelSize.w,
        labelH: labelSize.h,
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
    const laneOffset = offsetIndex * 38;

    const isBackward =
      direction === 'LR' ? dst.x < src.x : dst.y < src.y;
    const layerSpan = Math.abs(dst.layer - src.layer);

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
        const minBandY = Math.min(src.y, dst.y);
        const arcY = minBandY - 56 - Math.abs(offsetIndex) * 32;
        c1x = startX + 42;
        c1y = arcY;
        c2x = endX - 42;
        c2y = arcY;
      } else if (layerSpan > 1) {
        // 跨层连线：检测中间 X 区间是否存在阻挡节点，绕行其上方或下方车道
        const interNodes = nodeLayouts.filter(
          (nl) =>
            nl.node.id !== edge.source &&
            nl.node.id !== edge.target &&
            nl.x + nl.width > startX &&
            nl.x < endX &&
            nl.y + nl.height + 14 >= Math.min(startY, endY) - 24 &&
            nl.y - 14 <= Math.max(startY, endY) + 24,
        );
        if (interNodes.length > 0) {
          const minInterY = Math.min(...interNodes.map((n) => n.y));
          const maxInterY = Math.max(...interNodes.map((n) => n.y + n.height));
          const avgY = (startY + endY) / 2;
          const goAbove =
            Math.abs(avgY - minInterY) <= Math.abs(maxInterY - avgY);
          const bypassY = goAbove
            ? minInterY - 46 - Math.abs(offsetIndex) * 30
            : maxInterY + 46 + Math.abs(offsetIndex) * 30;
          const spanDx = Math.max(64, (endX - startX) * 0.28);
          c1x = startX + spanDx;
          c1y = bypassY;
          c2x = endX - spanDx;
          c2y = bypassY;
        } else {
          const dx = Math.max(48, Math.abs(endX - startX) * 0.45);
          c1x = startX + dx;
          c1y = startY + laneOffset;
          c2x = endX - dx;
          c2y = endY + laneOffset;
        }
      } else {
        const dx = Math.max(48, Math.abs(endX - startX) * 0.45);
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
        const maxBandX = Math.max(src.x + src.width, dst.x + dst.width);
        const arcX = maxBandX + 56 + Math.abs(offsetIndex) * 32;
        c1x = arcX;
        c1y = startY + 38;
        c2x = arcX;
        c2y = endY - 38;
      } else if (layerSpan > 1) {
        const interNodes = nodeLayouts.filter(
          (nl) =>
            nl.node.id !== edge.source &&
            nl.node.id !== edge.target &&
            nl.y + nl.height > startY &&
            nl.y < endY &&
            nl.x + nl.width + 14 >= Math.min(startX, endX) - 48 &&
            nl.x - 14 <= Math.max(startX, endX) + 48,
        );
        if (interNodes.length > 0) {
          const minInterX = Math.min(...interNodes.map((n) => n.x));
          const maxInterX = Math.max(...interNodes.map((n) => n.x + n.width));
          const bypassX = maxInterX + 64 + Math.abs(offsetIndex) * 32;
          const altX = minInterX - 64 - Math.abs(offsetIndex) * 32;
          const chosenX =
            Math.abs((startX + endX) / 2 - altX) <
            Math.abs(bypassX - (startX + endX) / 2)
              ? altX
              : bypassX;
          const spanDy = Math.max(52, (endY - startY) * 0.28);
          c1x = chosenX;
          c1y = startY + spanDy;
          c2x = chosenX;
          c2y = endY - spanDy;
        } else {
          const dy = Math.max(42, Math.abs(endY - startY) * 0.45);
          c1x = startX + laneOffset;
          c1y = startY + dy;
          c2x = endX + laneOffset;
          c2y = endY - dy;
        }
      } else {
        const dy = Math.max(42, Math.abs(endY - startY) * 0.45);
        c1x = startX + laneOffset;
        c1y = startY + dy;
        c2x = endX + laneOffset;
        c2y = endY - dy;
      }
    }

    // 三次贝塞尔 t=0.5 中点坐标
    const labelX = 0.125 * startX + 0.375 * c1x + 0.375 * c2x + 0.125 * endX;
    const labelY = 0.125 * startY + 0.375 * c1y + 0.375 * c2y + 0.125 * endY;

    return {
      edge,
      isSelfLoop: false,
      startX,
      startY,
      c1x,
      c1y,
      c2x,
      c2y,
      endX,
      endY,
      labelX,
      labelY,
      labelW: labelSize.w,
      labelH: labelSize.h,
      strokeColor,
    };
  });

  // 迭代消除连线标签与节点卡片 / 其他标签的碰撞重叠
  const nodeBoxes: RectBox[] = nodeLayouts.map((n) => ({
    cx: n.x + n.width / 2,
    cy: n.y + n.height / 2,
    w: n.width,
    h: n.height,
  }));
  const placedLabels: RectBox[] = [];
  for (const draft of edgeDrafts) {
    if (draft.labelW <= 0 || draft.labelH <= 0) continue;
    const box: RectBox = {
      cx: draft.labelX,
      cy: draft.labelY,
      w: draft.labelW,
      h: draft.labelH,
    };
    const origY = box.cy;
    const origX = box.cx;

    for (let iter = 0; iter < 18; iter++) {
      let collided = false;
      for (const nb of nodeBoxes) {
        if (boxesOverlap(box, nb, 10, 10)) {
          collided = true;
          if (direction === 'LR') {
            const upTarget = nb.cy - (nb.h + box.h) / 2 - 12;
            const downTarget = nb.cy + (nb.h + box.h) / 2 + 12;
            box.cy =
              Math.abs(origY - upTarget) <= Math.abs(downTarget - origY)
                ? upTarget
                : downTarget;
          } else {
            const leftTarget = nb.cx - (nb.w + box.w) / 2 - 12;
            const rightTarget = nb.cx + (nb.w + box.w) / 2 + 12;
            box.cx =
              Math.abs(origX - leftTarget) <= Math.abs(rightTarget - origX)
                ? leftTarget
                : rightTarget;
          }
        }
      }
      for (const lb of placedLabels) {
        if (boxesOverlap(box, lb, 8, 8)) {
          collided = true;
          if (direction === 'LR') {
            const dy = box.cy >= lb.cy ? 1 : -1;
            box.cy = lb.cy + dy * ((lb.h + box.h) / 2 + 10);
          } else {
            const dx = box.cx >= lb.cx ? 1 : -1;
            box.cx = lb.cx + dx * ((lb.w + box.w) / 2 + 10);
          }
        }
      }
      if (!collided) break;
    }

    draft.labelX = box.cx;
    draft.labelY = box.cy;
    placedLabels.push(box);
  }

  // 若绕行弧线或标签越出左/上边距，整体平移至正坐标安全区域
  const allMinX = Math.min(
    metrics.padding,
    ...nodeLayouts.map((n) => n.x),
    ...edgeDrafts.map((e) =>
      Math.min(
        e.startX,
        e.c1x,
        e.c2x,
        e.endX,
        e.labelX - e.labelW / 2,
      ),
    ),
  );
  const allMinY = Math.min(
    metrics.padding,
    ...nodeLayouts.map((n) => n.y),
    ...edgeDrafts.map((e) =>
      Math.min(
        e.startY,
        e.c1y,
        e.c2y,
        e.endY,
        e.labelY - e.labelH / 2,
      ),
    ),
  );

  const shiftX = allMinX < metrics.padding ? metrics.padding - allMinX : 0;
  const shiftY = allMinY < metrics.padding ? metrics.padding - allMinY : 0;

  if (shiftX !== 0 || shiftY !== 0) {
    for (const n of nodeLayouts) {
      n.x += shiftX;
      n.y += shiftY;
    }
    for (const e of edgeDrafts) {
      e.startX += shiftX;
      e.startY += shiftY;
      e.c1x += shiftX;
      e.c1y += shiftY;
      e.c2x += shiftX;
      e.c2y += shiftY;
      e.endX += shiftX;
      e.endY += shiftY;
      e.labelX += shiftX;
      e.labelY += shiftY;
    }
  }

  const edgeLayouts: Array<FlowGraphEdgeLayout<TEdgeMeta>> = edgeDrafts.map(
    (e) => ({
      edge: e.edge,
      pathD: `M ${e.startX} ${e.startY} C ${e.c1x} ${e.c1y}, ${e.c2x} ${e.c2y}, ${e.endX} ${e.endY}`,
      startX: e.startX,
      startY: e.startY,
      endX: e.endX,
      endY: e.endY,
      labelX: e.labelX,
      labelY: e.labelY,
      strokeColor: e.strokeColor,
    }),
  );

  const maxX = Math.max(
    400,
    ...nodeLayouts.map((n) => n.x + n.width + metrics.padding),
    ...edgeDrafts.map(
      (e) =>
        Math.max(e.startX, e.c1x, e.c2x, e.endX, e.labelX + e.labelW / 2) +
        metrics.padding,
    ),
  );
  const maxY = Math.max(
    220,
    ...nodeLayouts.map((n) => n.y + n.height + metrics.padding),
    ...edgeDrafts.map(
      (e) =>
        Math.max(e.startY, e.c1y, e.c2y, e.endY, e.labelY + e.labelH / 2) +
        metrics.padding,
    ),
  );

  return {
    nodes: nodeLayouts,
    edges: edgeLayouts,
    width: Math.ceil(maxX),
    height: Math.ceil(maxY),
  };
}
