import * as React from 'react';
import { useDraggable } from '@dnd-kit/core';
import {
  AlignLeft,
  Calendar,
  CheckSquare,
  ChevronDownSquare,
  CircleDot,
  Clock,
  Hash,
  LayoutGrid,
  Table2,
  ToggleRight,
  Type,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Separator } from '@/components/ui/separator';
import { cn } from '@/lib/utils';
import type { WidgetType } from '@/shared/lowcode';
import { PALETTE_WIDGETS, type PaletteWidgetItem } from './palette';

export interface PaletteDragData {
  source: 'palette';
  kind: 'widget' | 'section' | 'subtable';
  widget?: WidgetType;
}

const WIDGET_ICON_MAP: Record<WidgetType, React.ReactNode> = {
  input: <Type className="h-3.5 w-3.5 text-primary/80" />,
  textarea: <AlignLeft className="h-3.5 w-3.5 text-primary/80" />,
  number: <Hash className="h-3.5 w-3.5 text-primary/80" />,
  date: <Calendar className="h-3.5 w-3.5 text-primary/80" />,
  datetime: <Clock className="h-3.5 w-3.5 text-primary/80" />,
  select: <ChevronDownSquare className="h-3.5 w-3.5 text-primary/80" />,
  radio: <CircleDot className="h-3.5 w-3.5 text-primary/80" />,
  checkbox: <CheckSquare className="h-3.5 w-3.5 text-primary/80" />,
  switch: <ToggleRight className="h-3.5 w-3.5 text-primary/80" />,
};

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
      type="button"
      variant="outline"
      size="sm"
      onClick={() => onAdd(item.widget)}
      title={item.description}
      className={cn(
        'h-8 w-full cursor-grab justify-start gap-1.5 px-2.5 text-xs font-normal hover:border-primary/50 hover:bg-accent/60',
        isDragging && 'opacity-50',
      )}
      {...attributes}
      {...listeners}
    >
      {WIDGET_ICON_MAP[item.widget]}
      <span className="truncate">{item.label}</span>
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
      type="button"
      variant="outline"
      size="sm"
      onClick={onClick}
      className={cn(
        'h-8.5 w-full cursor-grab justify-start gap-2 px-2.5 text-xs font-medium hover:border-primary/50 hover:bg-accent/60',
        isDragging && 'opacity-50',
      )}
      {...attributes}
      {...listeners}
    >
      {icon}
      <span>{label}</span>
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
    <Card className="flex h-full w-60 shrink-0 flex-col overflow-hidden">
      <CardHeader className="border-b border-border/70 px-4 py-3">
        <CardTitle className="text-sm font-semibold">控件面板</CardTitle>
        <CardDescription className="text-xs">
          点击或拖拽到画布添加
        </CardDescription>
      </CardHeader>

      <CardContent className="flex-1 space-y-4 overflow-y-auto p-3.5">
        <div className="space-y-2">
          <div className="text-xs font-medium text-muted-foreground">基础控件</div>
          <div className="grid grid-cols-2 gap-2">
            {PALETTE_WIDGETS.map((item) => (
              <DraggableWidgetButton
                key={item.widget}
                item={item}
                onAdd={onAddWidget}
              />
            ))}
          </div>
        </div>

        <Separator />

        <div className="space-y-2">
          <div className="text-xs font-medium text-muted-foreground">容器与子表</div>
          <div className="flex flex-col gap-2">
            <DraggableContainerButton
              id="palette-section"
              kind="section"
              label="分组卡片"
              icon={<LayoutGrid className="h-3.5 w-3.5 text-primary" />}
              onClick={onAddSection}
            />
            <DraggableContainerButton
              id="palette-subtable"
              kind="subtable"
              label="子表 (明细)"
              icon={<Table2 className="h-3.5 w-3.5 text-purple-600 dark:text-purple-400" />}
              onClick={onAddSubTable}
            />
          </div>
        </div>
      </CardContent>
    </Card>
  );
}
