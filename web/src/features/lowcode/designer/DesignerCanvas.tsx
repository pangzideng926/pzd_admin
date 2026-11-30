import { useDroppable } from '@dnd-kit/core';
import {
  SortableContext,
  horizontalListSortingStrategy,
  rectSortingStrategy,
  useSortable,
} from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import {
  ColumnWidthOutlined,
  DeleteOutlined,
  HolderOutlined,
  PlusOutlined,
} from '@ant-design/icons';
import { Button, Card, Empty, Space, Tag, Tooltip, Typography } from 'antd';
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
        opacity: isDragging ? 0.45 : 1,
        border: selected ? '2px solid #1677ff' : '1px solid #d9d9d9',
        borderRadius: 6,
        padding: '10px 12px',
        background: selected ? 'rgba(22, 119, 255, 0.04)' : '#fff',
        cursor: 'pointer',
      }}
    >
      <div
        style={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 8,
          marginBottom: 6,
        }}
      >
        <Space size={6} style={{ minWidth: 0 }}>
          <span
            {...attributes}
            {...listeners}
            style={{ cursor: 'grab', color: '#8c8c8c' }}
            onClick={(e) => e.stopPropagation()}
            aria-label={`拖拽字段 ${field.label}`}
          >
            <HolderOutlined />
          </span>
          {field.required && <span style={{ color: '#ff4d4f' }}>*</span>}
          <Typography.Text strong ellipsis>
            {field.label}
          </Typography.Text>
        </Space>

        <Space size={2} onClick={(e) => e.stopPropagation()}>
          <Tooltip title={`切换跨列 (当前 ${span}/${maxColumns})`}>
            <Button
              type="text"
              size="small"
              icon={<ColumnWidthOutlined />}
              aria-label={`切换跨列 ${field.label}`}
              onClick={onToggleSpan}
            >
              {span}
            </Button>
          </Tooltip>
          <Button
            type="text"
            size="small"
            danger
            icon={<DeleteOutlined />}
            aria-label={`删除字段 ${field.label}`}
            onClick={onDelete}
          />
        </Space>
      </div>

      <Space size={4} wrap>
        <Tag>{WIDGET_LABEL_MAP[field.widget] ?? field.widget}</Tag>
        <Tag color="blue">{field.dataType}</Tag>
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          {field.code}
        </Typography.Text>
      </Space>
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
        minWidth: 160,
        transform: CSS.Transform.toString(transform),
        transition,
        opacity: isDragging ? 0.45 : 1,
        border: selected ? '2px solid #1677ff' : '1px solid #d9d9d9',
        borderRadius: 6,
        padding: '8px 10px',
        background: selected ? 'rgba(22, 119, 255, 0.04)' : '#fafafa',
        cursor: 'pointer',
      }}
    >
      <div
        style={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 4,
          marginBottom: 4,
        }}
      >
        <Space size={4}>
          <span
            {...attributes}
            {...listeners}
            style={{ cursor: 'grab', color: '#8c8c8c' }}
            onClick={(e) => e.stopPropagation()}
          >
            <HolderOutlined />
          </span>
          {column.required && <span style={{ color: '#ff4d4f' }}>*</span>}
          <Typography.Text strong style={{ fontSize: 13 }}>
            {column.label}
          </Typography.Text>
        </Space>
        <Button
          type="text"
          size="small"
          danger
          icon={<DeleteOutlined />}
          aria-label={`删除子表列 ${column.label}`}
          onClick={(e) => {
            e.stopPropagation();
            onDelete();
          }}
        />
      </div>
      <Space size={4}>
        <Tag style={{ marginRight: 0 }}>{WIDGET_LABEL_MAP[column.widget] ?? column.widget}</Tag>
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          {column.code}
        </Typography.Text>
      </Space>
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
      size="small"
      data-testid={`canvas-subtable-${subTable.code}`}
      onClick={(e) => {
        e.stopPropagation();
        onSelectTarget({ type: 'subtable', subTableId: subTable.id });
      }}
      style={{
        marginTop: 12,
        borderColor: isOver ? '#52c41a' : isSelected ? '#1677ff' : undefined,
        borderWidth: isSelected || isOver ? 2 : 1,
        cursor: 'pointer',
      }}
      title={
        <Space>
          <span>子表：{subTable.name}</span>
          <Tag color="purple">{subTable.code}</Tag>
        </Space>
      }
      extra={
        <Space size={4} onClick={(e) => e.stopPropagation()}>
          <Button
            size="small"
            icon={<PlusOutlined />}
            onClick={() => onAddColumn(subTable.id)}
          >
            添加列
          </Button>
          <Button
            size="small"
            danger
            icon={<DeleteOutlined />}
            aria-label={`删除子表 ${subTable.name}`}
            onClick={() => onDeleteSubTable(subTable.id)}
          />
        </Space>
      }
    >
      <SortableContext
        items={subTable.columns.map((c) => c.id)}
        strategy={horizontalListSortingStrategy}
      >
        {subTable.columns.length === 0 ? (
          <Empty
            image={Empty.PRESENTED_IMAGE_SIMPLE}
            description="点击“添加列”或从左侧拖入控件到此处"
          />
        ) : (
          <div style={{ display: 'flex', gap: 8, overflowX: 'auto', paddingBottom: 4 }}>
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
      size="small"
      style={{
        marginTop: 12,
        borderColor: isOver ? '#52c41a' : isSelected ? '#1677ff' : undefined,
        borderWidth: isSelected || isOver ? 2 : 1,
        cursor: 'pointer',
      }}
      onClick={(e) => {
        e.stopPropagation();
        onSelectTarget({ type: 'section', sectionId: section.id });
      }}
      title={`分组：${section.title}`}
      extra={
        <Button
          size="small"
          danger
          type="text"
          icon={<DeleteOutlined />}
          aria-label={`删除分组 ${section.title}`}
          onClick={(e) => {
            e.stopPropagation();
            onDeleteSection(section.id);
          }}
        />
      }
    >
      {fields.length === 0 ? (
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          拖入控件或将字段所属分组设为“{section.title}”
        </Typography.Text>
      ) : (
        <div
          style={{
            display: 'grid',
            gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))`,
            gap: 10,
          }}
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
      style={{
        flex: 1,
        minWidth: 0,
        height: '100%',
        overflowY: 'auto',
        padding: 16,
        background: isOver ? 'rgba(22, 119, 255, 0.04)' : '#f5f5f5',
        borderRadius: 8,
        border: isOver ? '2px dashed #1677ff' : '1px solid #f0f0f0',
      }}
    >
      <Card
        size="small"
        title={
          <Space>
            <span>主表：{design.main.name || '未命名表单'}</span>
            {design.main.code && <Tag color="blue">{design.main.code}</Tag>}
            <Tag>{columns} 列栅格</Tag>
          </Space>
        }
      >
        <SortableContext
          items={design.main.fields.map((f) => f.id)}
          strategy={rectSortingStrategy}
        >
          {ungroupedFields.length === 0 && sections.length === 0 ? (
            <Empty
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description="从左侧点击或拖拽控件添加到主表画布"
            />
          ) : (
            ungroupedFields.length > 0 && (
              <div
                style={{
                  display: 'grid',
                  gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))`,
                  gap: 10,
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
                    onSelect={() => onSelectTarget({ type: 'field', fieldId: field.id })}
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
