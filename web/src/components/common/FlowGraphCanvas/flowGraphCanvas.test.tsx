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
});
