import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import {
  computeFlowGraphLayout,
  FlowGraphCanvas,
  type FlowGraphEdge,
  type FlowGraphNode,
} from './index';

describe('FlowGraphCanvas 零依赖 DAG 画布与布局算法', () => {
  it('computeFlowGraphLayout 能完成 DAG 分层、环路破环、双向平行边错开与孤立节点排布', () => {
    const nodes: FlowGraphNode[] = [
      { id: 'po', label: '采购订单' },
      { id: 'inb', label: '采购入库' },
      { id: 'ret', label: '采购退货' },
      { id: 'iso', label: '孤立单据' },
    ];
    const edges: FlowGraphEdge[] = [
      { id: 'e1', source: 'po', target: 'inb', label: '入库' },
      { id: 'e2', source: 'inb', target: 'ret', label: '退货' },
      { id: 'e3', source: 'ret', target: 'po', label: '反向回边' },
      { id: 'e4', source: 'po', target: 'inb', label: '平行加急单' },
    ];

    const lr = computeFlowGraphLayout(nodes, edges, { direction: 'LR' });
    expect(lr.nodes).toHaveLength(4);
    expect(lr.edges).toHaveLength(4);

    const po = lr.nodes.find((n) => n.node.id === 'po')!;
    const inb = lr.nodes.find((n) => n.node.id === 'inb')!;
    const ret = lr.nodes.find((n) => n.node.id === 'ret')!;
    expect(po.layer).toBe(0);
    expect(inb.layer).toBe(1);
    expect(ret.layer).toBe(2);
    expect(po.x).toBeLessThan(inb.x);
    expect(inb.x).toBeLessThan(ret.x);

    // 平行边 e1 与 e4 拥有错开的中点纵坐标，互不重叠
    const geo1 = lr.edges.find((e) => e.edge.id === 'e1')!;
    const geo4 = lr.edges.find((e) => e.edge.id === 'e4')!;
    expect(Math.abs(geo1.labelY - geo4.labelY)).toBeGreaterThan(5);

    // TB 方向改为纵轴层级递进
    const tb = computeFlowGraphLayout(nodes, edges, { direction: 'TB' });
    const poTb = tb.nodes.find((n) => n.node.id === 'po')!;
    const inbTb = tb.nodes.find((n) => n.node.id === 'inb')!;
    expect(poTb.y).toBeLessThan(inbTb.y);
  });

  it('支持渲染节点/连线、点击边与节点、缩放/方向切换及从输出端口拖线建立新连接', async () => {
    const user = userEvent.setup({ delay: null, skipHover: true });
    const nodes: FlowGraphNode[] = [
      { id: 'po', label: '采购订单', subtitle: 'pur_order', badge: '1出' },
      { id: 'inb', label: '采购入库单', subtitle: 'pur_inbound', badge: '1入' },
    ];
    const edges: FlowGraphEdge[] = [
      { id: 'r1', source: 'po', target: 'inb', label: '入库拉单', subLabel: '手工选单' },
    ];
    const onNodeClick = vi.fn();
    const onEdgeClick = vi.fn();
    const onConnect = vi.fn();

    const { container } = render(
      <FlowGraphCanvas
        nodes={nodes}
        edges={edges}
        connectable
        onNodeClick={onNodeClick}
        onEdgeClick={onEdgeClick}
        onConnect={onConnect}
      />,
    );

    expect(screen.getByText('采购订单')).toBeInTheDocument();
    expect(screen.getByText('采购入库单')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '入库拉单' }));
    expect(onEdgeClick).toHaveBeenCalledWith(expect.objectContaining({ id: 'r1' }));

    await user.click(screen.getByRole('button', { name: '采购入库单' }));
    expect(onNodeClick).toHaveBeenCalledWith(expect.objectContaining({ id: 'inb' }));

    // 缩放与切换方向
    await user.click(screen.getByRole('button', { name: '放大画布' }));
    expect(screen.getByRole('button', { name: '重置缩放' })).toHaveTextContent('115%');
    await user.click(screen.getByRole('button', { name: '切换布局方向' }));
    expect(screen.getByRole('button', { name: '切换布局方向' })).toHaveTextContent('纵向布局');

    // 从 po 输出端口拖线落到 inb 节点卡片上 -> 触发一次 onConnect('po', 'inb')
    const outPort = container.querySelector('[data-port-out="po"]')!;
    const targetNode = container.querySelector('[data-graph-node="inb"]')!;
    fireEvent.pointerDown(outPort, { clientX: 224, clientY: 77 });
    fireEvent.pointerMove(window, { clientX: 340, clientY: 77 });
    fireEvent.pointerUp(targetNode, { clientX: 340, clientY: 77 });

    expect(onConnect).toHaveBeenCalledTimes(1);
    expect(onConnect).toHaveBeenCalledWith('po', 'inb');

    // 拖回自身节点（自环）应被屏蔽
    onConnect.mockClear();
    const selfNode = container.querySelector('[data-graph-node="po"]')!;
    fireEvent.pointerDown(outPort, { clientX: 224, clientY: 77 });
    fireEvent.pointerUp(selfNode, { clientX: 100, clientY: 77 });
    expect(onConnect).not.toHaveBeenCalled();
  });

  it('跨层连线与多条平行边的标签不与任何节点重叠，且标签之间互不碰撞 (#40/#54)', () => {
    const nodes: FlowGraphNode[] = [
      { id: 'n1', label: '请购单' },
      { id: 'n2', label: '采购订单' },
      { id: 'n3', label: '采购收货' },
      { id: 'n4', label: '采购退货' },
    ];
    const edges: FlowGraphEdge[] = [
      { id: 'e12', source: 'n1', target: 'n2', label: '转采购订单' },
      { id: 'e23', source: 'n2', target: 'n3', label: '下推收货单' },
      { id: 'e34', source: 'n3', target: 'n4', label: '收货退货' },
      { id: 'e13', source: 'n1', target: 'n3', label: '跨层直收规则' },
      { id: 'e24', source: 'n2', target: 'n4', label: '跨层直退规则' },
    ];

    const res = computeFlowGraphLayout(nodes, edges, { direction: 'LR' });
    // 所有节点与边均留在画布正坐标区域内
    for (const nl of res.nodes) {
      expect(nl.x).toBeGreaterThanOrEqual(0);
      expect(nl.y).toBeGreaterThanOrEqual(0);
    }
    for (const el of res.edges) {
      expect(el.labelX).toBeGreaterThan(0);
      expect(el.labelY).toBeGreaterThan(0);
      // 标签中心不应落入任何节点的包围盒内
      for (const nl of res.nodes) {
        const insideX = el.labelX >= nl.x - 10 && el.labelX <= nl.x + nl.width + 10;
        const insideY = el.labelY >= nl.y - 10 && el.labelY <= nl.y + nl.height + 10;
        expect(insideX && insideY).toBe(false);
      }
    }
    // 任意两条边的标签中心不能高度重合
    for (let i = 0; i < res.edges.length; i++) {
      for (let j = i + 1; j < res.edges.length; j++) {
        const a = res.edges[i];
        const b = res.edges[j];
        const closeX = Math.abs(a.labelX - b.labelX) < 60;
        const closeY = Math.abs(a.labelY - b.labelY) < 22;
        expect(closeX && closeY).toBe(false);
      }
    }
  });

  it('容器具备非零尺寸时自动触发 autoFit 适应视口 (#54)', () => {
    const origGetBCR = Element.prototype.getBoundingClientRect;
    Element.prototype.getBoundingClientRect = function () {
      if ((this as HTMLElement).getAttribute?.('data-testid') === 'flow-graph-viewport') {
        return {
          width: 420,
          height: 300,
          top: 0,
          left: 0,
          bottom: 300,
          right: 420,
          x: 0,
          y: 0,
          toJSON: () => ({}),
        } as DOMRect;
      }
      return origGetBCR.call(this);
    };

    try {
      render(
        <FlowGraphCanvas
          nodes={[
            { id: 'a', label: 'A' },
            { id: 'b', label: 'B' },
            { id: 'c', label: 'C' },
          ]}
          edges={[
            { id: 'ab', source: 'a', target: 'b', label: '一步' },
            { id: 'bc', source: 'b', target: 'c', label: '二步' },
          ]}
        />,
      );
      const resetBtn = screen.getByRole('button', { name: '重置缩放' });
      expect(resetBtn.textContent).not.toBe('100%');
    } finally {
      Element.prototype.getBoundingClientRect = origGetBCR;
    }
  });
});
