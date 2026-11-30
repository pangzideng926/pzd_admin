import { useDraggable } from '@dnd-kit/core';
import { AppstoreAddOutlined, TableOutlined } from '@ant-design/icons';
import { Button, Card, Divider, Space, Typography } from 'antd';
import type { WidgetType } from '@/shared/lowcode';
import { PALETTE_WIDGETS, type PaletteWidgetItem } from './palette';

export interface PaletteDragData {
  source: 'palette';
  kind: 'widget' | 'section' | 'subtable';
  widget?: WidgetType;
}

interface DraggableWidgetButtonProps {
  item: PaletteWidgetItem;
  onAdd: (widget: WidgetType) => void;
}

function DraggableWidgetButton({ item, onAdd }: DraggableWidgetButtonProps) {
  const dragData: PaletteDragData = {
    source: 'palette',
    kind: 'widget',
    widget: item.widget,
  };

  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({
    id: `palette-widget-${item.widget}`,
    data: dragData,
  });

  return (
    <Button
      ref={setNodeRef}
      size="small"
      block
      onClick={() => onAdd(item.widget)}
      style={{
        textAlign: 'left',
        opacity: isDragging ? 0.5 : 1,
        cursor: 'grab',
      }}
      {...attributes}
      {...listeners}
    >
      {item.label}
    </Button>
  );
}

function DraggableContainerButton({
  id,
  kind,
  label,
  icon,
  onClick,
}: {
  id: string;
  kind: 'section' | 'subtable';
  label: string;
  icon: React.ReactNode;
  onClick: () => void;
}) {
  const dragData: PaletteDragData = {
    source: 'palette',
    kind,
  };

  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({
    id,
    data: dragData,
  });

  return (
    <Button
      ref={setNodeRef}
      size="small"
      block
      icon={icon}
      onClick={onClick}
      style={{
        textAlign: 'left',
        opacity: isDragging ? 0.5 : 1,
        cursor: 'grab',
      }}
      {...attributes}
      {...listeners}
    >
      {label}
    </Button>
  );
}

export interface PalettePanelProps {
  onAddWidget: (widget: WidgetType) => void;
  onAddSection: () => void;
  onAddSubTable: () => void;
}

export function PalettePanel({
  onAddWidget,
  onAddSection,
  onAddSubTable,
}: PalettePanelProps) {
  return (
    <Card
      title="控件面板"
      size="small"
      style={{ width: 230, flexShrink: 0, height: '100%', overflowY: 'auto' }}
    >
      <Typography.Text type="secondary" style={{ fontSize: 12, display: 'block', marginBottom: 8 }}>
        点击或拖拽到画布添加
      </Typography.Text>

      <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
        {PALETTE_WIDGETS.map((item) => (
          <DraggableWidgetButton key={item.widget} item={item} onAdd={onAddWidget} />
        ))}
      </div>

      <Divider style={{ margin: '12px 0' }} />

      <Typography.Text type="secondary" style={{ fontSize: 12, display: 'block', marginBottom: 8 }}>
        容器与子表
      </Typography.Text>

      <Space direction="vertical" style={{ width: '100%' }} size={8}>
        <DraggableContainerButton
          id="palette-section"
          kind="section"
          label="分组卡片"
          icon={<AppstoreAddOutlined />}
          onClick={onAddSection}
        />
        <DraggableContainerButton
          id="palette-subtable"
          kind="subtable"
          label="子表 (明细)"
          icon={<TableOutlined />}
          onClick={onAddSubTable}
        />
      </Space>
    </Card>
  );
}
