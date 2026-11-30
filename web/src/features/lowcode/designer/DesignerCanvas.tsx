import { useDroppable } from '@dnd-kit/core';
import {
  SortableContext,
  horizontalListSortingStrategy,
  rectSortingStrategy,
  useSortable,
} from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import {
  Columns2,
  GripVertical,
  Inbox,
  Plus,
  Trash2,
} from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from '@/components/ui/tooltip';
import { cn } from '@/lib/utils';
import type {
  FieldNode,
  FormDesign,
  SectionNode,
  SubTableNode,
} from '@/shared/lowcode';
import { WIDGET_LABEL_MAP, type SelectedTarget } from './palette';

export interface SortableFieldCardProps {
  field: FieldNode;
  maxColumns: number;
  selected: boolean;
  onSelect: () => void;
  onToggleSpan: () => void;
  onDelete: () => void;
}

function SortableFieldCard({
  field,
  maxColumns,
  selected,
  onSelect,
  onToggleSpan,
  onDelete,
}: SortableFieldCardProps) {
  const {
    attributes,
    listeners,
    setNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({
    id: field.id,
    data: {
      source: 'main-field',
      fieldId: field.id,
      sectionId: field.sectionId,
    },
  });

  const span = Math.max(1, Math.min(field.span ?? 1, maxColumns));

  return (
    <div
      ref={setNodeRef}
      data-testid={`canvas-field-${field.code}`}
      onClick={(e) => {
        e.stopPropagation();
        onSelect();
      }}
      style={{
        gridColumn: `span ${span} / span ${span}`,
        transform: CSS.Transform.toString(transform),
        transition,
      }}
      className={cn(
        'group cursor-pointer rounded-lg border bg-card p-3 transition-all',
        isDragging && 'opacity-45',
        selected
          ? 'border-primary bg-primary/5 ring-2 ring-primary/20'
          : 'border-border hover:border-primary/40 hover:shadow-xs',
      )}
    >
      <div className="mb-2 flex items-center justify-between gap-2">
        <div className="flex min-w-0 items-center gap-1.5">
          <span
            {...attributes}
            {...listeners}
            onClick={(e) => e.stopPropagation()}
            aria-label={`拖拽字段 ${field.label}`}
            className="cursor-grab text-muted-foreground/70 hover:text-foreground"
          >
            <GripVertical className="h-4 w-4" />
          </span>
          {field.required ? (
            <span className="text-sm font-bold text-destructive">*</span>
          ) : null}
          <span className="truncate text-sm font-semibold text-foreground">
            {field.label}
          </span>
        </div>

        <div
          className="flex shrink-0 items-center gap-0.5"
          onClick={(e) => e.stopPropagation()}
        >
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 gap-1 px-1.5 text-xs text-muted-foreground hover:text-foreground"
                aria-label={`切换跨列 ${field.label}`}
                onClick={onToggleSpan}
              >
                <Columns2 className="h-3.5 w-3.5" />
                <span>{span}</span>
              </Button>
            </TooltipTrigger>
            <TooltipContent>
              切换跨列 (当前 {span}/{maxColumns})
            </TooltipContent>
          </Tooltip>

          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            className="h-7 w-7 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
            aria-label={`删除字段 ${field.label}`}
            onClick={onDelete}
          >
            <Trash2 className="h-3.5 w-3.5" />
          </Button>
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-1.5">
        <Badge variant="secondary" className="text-[11px]">
          {WIDGET_LABEL_MAP[field.widget] ?? field.widget}
        </Badge>
        <Badge variant="info" className="text-[11px]">
          {field.dataType}
        </Badge>
        <span className="truncate font-mono text-[11px] text-muted-foreground">
          {field.code}
        </span>
      </div>
    </div>
  );
}

interface SortableColumnCardProps {
  subTableId: string;
  column: FieldNode;
  selected: boolean;
  onSelect: () => void;
  onDelete: () => void;
}

function SortableColumnCard({
  subTableId,
  column,
  selected,
  onSelect,
  onDelete,
}: SortableColumnCardProps) {
  const {
    attributes,
    listeners,
    setNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({
    id: column.id,
    data: {
      source: 'subtable-column',
      subTableId,
      fieldId: column.id,
    },
  });

  return (
    <div
      ref={setNodeRef}
      data-testid={`subtable-col-${column.code}`}
      onClick={(e) => {
        e.stopPropagation();
        onSelect();
      }}
      style={{
        transform: CSS.Transform.toString(transform),
        transition,
      }}
      className={cn(
        'min-w-[168px] shrink-0 cursor-pointer rounded-lg border px-2.5 py-2 transition-all',
        isDragging && 'opacity-45',
        selected
          ? 'border-primary bg-primary/5 ring-2 ring-primary/20'
          : 'border-border bg-muted/40 hover:border-primary/40',
      )}
    >
      <div className="mb-1.5 flex items-center justify-between gap-1">
        <div className="flex min-w-0 items-center gap-1">
          <span
            {...attributes}
            {...listeners}
            onClick={(e) => e.stopPropagation()}
            className="cursor-grab text-muted-foreground/70 hover:text-foreground"
          >
            <GripVertical className="h-3.5 w-3.5" />
          </span>
          {column.required ? (
            <span className="text-xs font-bold text-destructive">*</span>
          ) : null}
          <span className="truncate text-xs font-semibold text-foreground">
            {column.label}
          </span>
        </div>

        <Button
          type="button"
          variant="ghost"
          size="icon-sm"
          className="h-6 w-6 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
          aria-label={`删除子表列 ${column.label}`}
          onClick={(e) => {
            e.stopPropagation();
            onDelete();
          }}
        >
          <Trash2 className="h-3 w-3" />
        </Button>
      </div>

      <div className="flex items-center gap-1.5">
        <Badge variant="secondary" className="text-[11px]">
          {WIDGET_LABEL_MAP[column.widget] ?? column.widget}
        </Badge>
        <span className="truncate font-mono text-[11px] text-muted-foreground">
          {column.code}
        </span>
      </div>
    </div>
  );
}

interface SubTableCardProps {
  subTable: SubTableNode;
  selectedTarget: SelectedTarget;
  onSelectTarget: (target: SelectedTarget) => void;
  onAddColumn: (subTableId: string) => void;
  onDeleteSubTable: (subTableId: string) => void;
  onDeleteColumn: (subTableId: string, fieldId: string) => void;
}

function SubTableCard({
  subTable,
  selectedTarget,
  onSelectTarget,
  onAddColumn,
  onDeleteSubTable,
  onDeleteColumn,
}: SubTableCardProps) {
  const { setNodeRef, isOver } = useDroppable({
    id: `subtable:${subTable.id}`,
    data: { targetType: 'subtable', subTableId: subTable.id },
  });

  const isSelected =
    selectedTarget.type === 'subtable' && selectedTarget.subTableId === subTable.id;

  return (
    <Card
      ref={setNodeRef}
      data-testid={`canvas-subtable-${subTable.code}`}
      onClick={(e) => {
        e.stopPropagation();
        onSelectTarget({ type: 'subtable', subTableId: subTable.id });
      }}
      className={cn(
        'mt-3 cursor-pointer transition-all',
        isOver
          ? 'border-2 border-emerald-500 ring-2 ring-emerald-500/20'
          : isSelected
            ? 'border-2 border-primary ring-2 ring-primary/15'
            : 'border-border hover:border-primary/40',
      )}
    >
      <CardHeader className="flex-row items-center justify-between space-y-0 border-b border-border/70 px-4 py-2.5">
        <div className="flex items-center gap-2">
          <CardTitle className="text-sm font-semibold">
            子表：{subTable.name}
          </CardTitle>
          <Badge variant="purple" className="font-mono text-[11px]">
            {subTable.code}
          </Badge>
        </div>

        <div
          className="flex items-center gap-1"
          onClick={(e) => e.stopPropagation()}
        >
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 gap-1 px-2.5 text-xs"
            onClick={() => onAddColumn(subTable.id)}
          >
            <Plus className="h-3.5 w-3.5" />
            添加列
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            className="h-7 w-7 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
            aria-label={`删除子表 ${subTable.name}`}
            onClick={() => onDeleteSubTable(subTable.id)}
          >
            <Trash2 className="h-3.5 w-3.5" />
          </Button>
        </div>
      </CardHeader>

      <CardContent className="p-3.5">
        <SortableContext
          items={subTable.columns.map((c) => c.id)}
          strategy={horizontalListSortingStrategy}
        >
          {subTable.columns.length === 0 ? (
            <div className="flex flex-col items-center justify-center gap-1.5 rounded-lg border border-dashed border-border py-6 text-xs text-muted-foreground">
              <Inbox className="h-6 w-6 opacity-40" />
              <span>点击“添加列”或从左侧拖入控件到此处</span>
            </div>
          ) : (
            <div className="flex gap-2 overflow-x-auto pb-1">
              {subTable.columns.map((col) => (
                <SortableColumnCard
                  key={col.id}
                  subTableId={subTable.id}
                  column={col}
                  selected={
                    selectedTarget.type === 'column' &&
                    selectedTarget.subTableId === subTable.id &&
                    selectedTarget.fieldId === col.id
                  }
                  onSelect={() =>
                    onSelectTarget({
                      type: 'column',
                      subTableId: subTable.id,
                      fieldId: col.id,
                    })
                  }
                  onDelete={() => onDeleteColumn(subTable.id, col.id)}
                />
              ))}
            </div>
          )}
        </SortableContext>
      </CardContent>
    </Card>
  );
}

interface SectionDroppableCardProps {
  section: SectionNode;
  fields: FieldNode[];
  maxColumns: number;
  selectedTarget: SelectedTarget;
  onSelectTarget: (target: SelectedTarget) => void;
  onToggleSpan: (fieldId: string) => void;
  onDeleteField: (fieldId: string) => void;
  onDeleteSection: (sectionId: string) => void;
}

function SectionDroppableCard({
  section,
  fields,
  maxColumns,
  selectedTarget,
  onSelectTarget,
  onToggleSpan,
  onDeleteField,
  onDeleteSection,
}: SectionDroppableCardProps) {
  const { setNodeRef, isOver } = useDroppable({
    id: `section:${section.id}`,
    data: { targetType: 'section', sectionId: section.id },
  });

  const isSelected =
    selectedTarget.type === 'section' && selectedTarget.sectionId === section.id;
  const cols = section.columns ?? maxColumns;

  return (
    <Card
      ref={setNodeRef}
      onClick={(e) => {
        e.stopPropagation();
        onSelectTarget({ type: 'section', sectionId: section.id });
      }}
      className={cn(
        'mt-3 cursor-pointer transition-all',
        isOver
          ? 'border-2 border-emerald-500 ring-2 ring-emerald-500/20'
          : isSelected
            ? 'border-2 border-primary ring-2 ring-primary/15'
            : 'border-border hover:border-primary/40',
      )}
    >
      <CardHeader className="flex-row items-center justify-between space-y-0 border-b border-border/70 px-4 py-2.5">
        <CardTitle className="text-sm font-semibold">
          分组：{section.title}
        </CardTitle>
        <Button
          type="button"
          variant="ghost"
          size="icon-sm"
          className="h-7 w-7 text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
          aria-label={`删除分组 ${section.title}`}
          onClick={(e) => {
            e.stopPropagation();
            onDeleteSection(section.id);
          }}
        >
          <Trash2 className="h-3.5 w-3.5" />
        </Button>
      </CardHeader>

      <CardContent className="p-3.5">
        {fields.length === 0 ? (
          <p className="py-2 text-xs text-muted-foreground">
            拖入控件或将字段所属分组设为“{section.title}”
          </p>
        ) : (
          <div
            className="grid gap-2.5"
            style={{ gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))` }}
          >
            {fields.map((field) => (
              <SortableFieldCard
                key={field.id}
                field={field}
                maxColumns={cols}
                selected={
                  selectedTarget.type === 'field' && selectedTarget.fieldId === field.id
                }
                onSelect={() => onSelectTarget({ type: 'field', fieldId: field.id })}
                onToggleSpan={() => onToggleSpan(field.id)}
                onDelete={() => onDeleteField(field.id)}
              />
            ))}
          </div>
        )}
      </CardContent>
    </Card>
  );
}

export interface DesignerCanvasProps {
  design: FormDesign;
  selectedTarget: SelectedTarget;
  onSelectTarget: (target: SelectedTarget) => void;
  onToggleFieldSpan: (fieldId: string) => void;
  onDeleteField: (fieldId: string) => void;
  onDeleteSection: (sectionId: string) => void;
  onAddSubTableColumn: (subTableId: string) => void;
  onDeleteSubTable: (subTableId: string) => void;
  onDeleteSubTableColumn: (subTableId: string, fieldId: string) => void;
}

export function DesignerCanvas({
  design,
  selectedTarget,
  onSelectTarget,
  onToggleFieldSpan,
  onDeleteField,
  onDeleteSection,
  onAddSubTableColumn,
  onDeleteSubTable,
  onDeleteSubTableColumn,
}: DesignerCanvasProps) {
  const { setNodeRef, isOver } = useDroppable({
    id: 'canvas-main',
    data: { targetType: 'main' },
  });

  const sections = design.sections ?? [];
  const sectionIds = new Set(sections.map((s) => s.id));
  const ungroupedFields = design.main.fields.filter(
    (f) => !f.sectionId || !sectionIds.has(f.sectionId),
  );
  const columns = design.layout.columns;

  return (
    <div
      ref={setNodeRef}
      data-testid="designer-canvas"
      onClick={() => onSelectTarget({ type: 'form' })}
      className={cn(
        'h-full min-w-0 flex-1 overflow-y-auto rounded-xl border p-4 transition-colors',
        isOver
          ? 'border-2 border-dashed border-primary bg-primary/5'
          : 'border-border bg-muted/35',
      )}
    >
      <Card>
        <CardHeader className="flex-row items-center justify-between space-y-0 border-b border-border/70 px-4 py-3">
          <div className="flex flex-wrap items-center gap-2">
            <CardTitle className="text-sm font-semibold">
              主表：{design.main.name || '未命名表单'}
            </CardTitle>
            {design.main.code ? (
              <Badge variant="indigo" className="font-mono text-[11px]">
                {design.main.code}
              </Badge>
            ) : null}
            <Badge variant="outline" className="text-[11px]">
              {columns} 列栅格
            </Badge>
          </div>
        </CardHeader>

        <CardContent className="p-4">
          <SortableContext
            items={design.main.fields.map((f) => f.id)}
            strategy={rectSortingStrategy}
          >
            {ungroupedFields.length === 0 && sections.length === 0 ? (
              <div className="flex flex-col items-center justify-center gap-2 rounded-lg border border-dashed border-border py-12 text-sm text-muted-foreground">
                <Inbox className="h-8 w-8 opacity-40" />
                <span>从左侧点击或拖拽控件添加到主表画布</span>
              </div>
            ) : (
              ungroupedFields.length > 0 && (
                <div
                  className="grid gap-2.5"
                  style={{
                    gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`,
                  }}
                >
                  {ungroupedFields.map((field) => (
                    <SortableFieldCard
                      key={field.id}
                      field={field}
                      maxColumns={columns}
                      selected={
                        selectedTarget.type === 'field' &&
                        selectedTarget.fieldId === field.id
                      }
                      onSelect={() =>
                        onSelectTarget({ type: 'field', fieldId: field.id })
                      }
                      onToggleSpan={() => onToggleFieldSpan(field.id)}
                      onDelete={() => onDeleteField(field.id)}
                    />
                  ))}
                </div>
              )
            )}

            {sections.map((section) => (
              <SectionDroppableCard
                key={section.id}
                section={section}
                fields={design.main.fields.filter((f) => f.sectionId === section.id)}
                maxColumns={columns}
                selectedTarget={selectedTarget}
                onSelectTarget={onSelectTarget}
                onToggleSpan={onToggleFieldSpan}
                onDeleteField={onDeleteField}
                onDeleteSection={onDeleteSection}
              />
            ))}
          </SortableContext>
        </CardContent>
      </Card>

      {design.details.map((sub) => (
        <SubTableCard
          key={sub.id}
          subTable={sub}
          selectedTarget={selectedTarget}
          onSelectTarget={onSelectTarget}
          onAddColumn={onAddSubTableColumn}
          onDeleteSubTable={onDeleteSubTable}
          onDeleteColumn={onDeleteSubTableColumn}
        />
      ))}
    </div>
  );
}
