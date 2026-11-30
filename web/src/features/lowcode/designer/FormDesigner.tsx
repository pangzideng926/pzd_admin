import { useMemo, useState } from 'react';
import {
  DndContext,
  PointerSensor,
  closestCenter,
  useSensor,
  useSensors,
  type DragEndEvent,
} from '@dnd-kit/core';
import { arrayMove } from '@dnd-kit/sortable';
import {
  ExclamationCircleOutlined,
  EyeOutlined,
  RedoOutlined,
  RocketOutlined,
  SaveOutlined,
  UndoOutlined,
} from '@ant-design/icons';
import type { ISchema } from '@formily/react';
import { App, Button, Popover, Space, Tag, Typography } from 'antd';
import {
  compileListConfig,
  validateDesign,
  type FieldNode,
  type FormDesign,
  type ListConfig,
  type SectionNode,
  type SubTableNode,
  type WidgetType,
} from '@/shared/lowcode';
import { compileSchema } from '../compiler/compileSchema';
import { DesignerCanvas } from './DesignerCanvas';
import { PalettePanel, type PaletteDragData } from './PalettePanel';
import { PropertyPanel } from './PropertyPanel';
import { PreviewModal } from './PreviewModal';
import {
  createFieldNode,
  createSectionNode,
  createSubTableNode,
  type SelectedTarget,
} from './palette';
import { useDesignHistory } from './useDesignHistory';

export interface FormDesignerSavePayload {
  design: FormDesign;
  schema: ISchema;
  listConfig: ListConfig;
}

export interface FormDesignerProps {
  initialDesign: FormDesign;
  saving?: boolean;
  onSave?: (payload: FormDesignerSavePayload) => void | Promise<void>;
  onPublish?: (payload: FormDesignerSavePayload) => void | Promise<void>;
}

export function FormDesigner({
  initialDesign,
  saving = false,
  onSave,
  onPublish,
}: FormDesignerProps) {
  const { message } = App.useApp();
  const {
    design,
    updateDesign,
    undo,
    redo,
    canUndo,
    canRedo,
  } = useDesignHistory(initialDesign);

  const [selectedTarget, setSelectedTarget] = useState<SelectedTarget>({ type: 'form' });
  const [previewOpen, setPreviewOpen] = useState(false);

  const sensors = useSensors(
    useSensor(PointerSensor, {
      activationConstraint: { distance: 5 },
    }),
  );

  const validationErrors = useMemo(() => validateDesign(design), [design]);

  const handleAddMainField = (widget: WidgetType, sectionId?: string) => {
    const newField = createFieldNode(
      widget,
      design.main.fields.map((f) => f.code),
      sectionId,
    );
    updateDesign((prev) => ({
      ...prev,
      main: {
        ...prev.main,
        fields: [...prev.main.fields, newField],
      },
    }));
    setSelectedTarget({ type: 'field', fieldId: newField.id });
  };

  const handleAddSection = () => {
    const existing = design.sections ?? [];
    const newSec = createSectionNode(existing.length);
    updateDesign((prev) => ({
      ...prev,
      sections: [...(prev.sections ?? []), newSec],
    }));
    setSelectedTarget({ type: 'section', sectionId: newSec.id });
  };

  const handleAddSubTable = () => {
    const newSub = createSubTableNode(design.details.map((d) => d.code));
    updateDesign((prev) => ({
      ...prev,
      details: [...prev.details, newSub],
    }));
    setSelectedTarget({ type: 'subtable', subTableId: newSub.id });
  };

  const handleAddSubTableColumn = (subTableId: string, widget: WidgetType = 'input') => {
    const targetSub = design.details.find((d) => d.id === subTableId);
    if (!targetSub) return;
    const newCol = createFieldNode(
      widget,
      targetSub.columns.map((c) => c.code),
    );
    updateDesign((prev) => ({
      ...prev,
      details: prev.details.map((d) =>
        d.id === subTableId ? { ...d, columns: [...d.columns, newCol] } : d,
      ),
    }));
    setSelectedTarget({ type: 'column', subTableId, fieldId: newCol.id });
  };

  const handleDragEnd = (event: DragEndEvent) => {
    const { active, over } = event;
    if (!over) return;

    const activeData = active.data.current as
      | PaletteDragData
      | { source: 'main-field'; fieldId: string; sectionId?: string }
      | { source: 'subtable-column'; subTableId: string; fieldId: string }
      | undefined;

    if (!activeData) return;

    const overId = String(over.id);

    if (activeData.source === 'palette') {
      if (activeData.kind === 'section') {
        handleAddSection();
        return;
      }
      if (activeData.kind === 'subtable') {
        handleAddSubTable();
        return;
      }
      if (activeData.kind === 'widget' && activeData.widget) {
        if (overId.startsWith('subtable:')) {
          handleAddSubTableColumn(overId.slice('subtable:'.length), activeData.widget);
          return;
        }
        const overSectionId = overId.startsWith('section:')
          ? overId.slice('section:'.length)
          : undefined;
        handleAddMainField(activeData.widget, overSectionId);
      }
      return;
    }

    if (activeData.source === 'main-field') {
      const overFieldIndex = design.main.fields.findIndex((f) => f.id === overId);
      const activeFieldIndex = design.main.fields.findIndex(
        (f) => f.id === activeData.fieldId,
      );
      if (activeFieldIndex === -1) return;

      if (overFieldIndex !== -1 && overFieldIndex !== activeFieldIndex) {
        const targetSectionId = design.main.fields[overFieldIndex].sectionId;
        updateDesign((prev) => {
          const moved = arrayMove(prev.main.fields, activeFieldIndex, overFieldIndex);
          return {
            ...prev,
            main: {
              ...prev.main,
              fields: moved.map((f) =>
                f.id === activeData.fieldId ? { ...f, sectionId: targetSectionId } : f,
              ),
            },
          };
        });
      } else if (overId.startsWith('section:')) {
        const targetSectionId = overId.slice('section:'.length);
        updateDesign((prev) => ({
          ...prev,
          main: {
            ...prev.main,
            fields: prev.main.fields.map((f) =>
              f.id === activeData.fieldId ? { ...f, sectionId: targetSectionId } : f,
            ),
          },
        }));
      }
      return;
    }

    if (activeData.source === 'subtable-column') {
      const sub = design.details.find((d) => d.id === activeData.subTableId);
      if (!sub) return;
      const oldIdx = sub.columns.findIndex((c) => c.id === activeData.fieldId);
      const newIdx = sub.columns.findIndex((c) => c.id === overId);
      if (oldIdx !== -1 && newIdx !== -1 && oldIdx !== newIdx) {
        updateDesign((prev) => ({
          ...prev,
          details: prev.details.map((d) =>
            d.id === activeData.subTableId
              ? { ...d, columns: arrayMove(d.columns, oldIdx, newIdx) }
              : d,
          ),
        }));
      }
    }
  };

  const handleToggleFieldSpan = (fieldId: string) => {
    const maxCols = design.layout.columns;
    updateDesign((prev) => ({
      ...prev,
      main: {
        ...prev.main,
        fields: prev.main.fields.map((f) => {
          if (f.id !== fieldId) return f;
          const current = Math.max(1, Math.min(f.span ?? 1, maxCols));
          const next = current >= maxCols ? 1 : current + 1;
          return { ...f, span: next };
        }),
      },
    }));
  };

  const handleDeleteField = (fieldId: string) => {
    updateDesign((prev) => ({
      ...prev,
      main: {
        ...prev.main,
        fields: prev.main.fields.filter((f) => f.id !== fieldId),
      },
    }));
    if (selectedTarget.type === 'field' && selectedTarget.fieldId === fieldId) {
      setSelectedTarget({ type: 'form' });
    }
  };

  const handleDeleteSection = (sectionId: string) => {
    updateDesign((prev) => ({
      ...prev,
      sections: (prev.sections ?? []).filter((s) => s.id !== sectionId),
      main: {
        ...prev.main,
        fields: prev.main.fields.map((f) =>
          f.sectionId === sectionId ? { ...f, sectionId: undefined } : f,
        ),
      },
    }));
    if (selectedTarget.type === 'section' && selectedTarget.sectionId === sectionId) {
      setSelectedTarget({ type: 'form' });
    }
  };

  const handleDeleteSubTable = (subTableId: string) => {
    updateDesign((prev) => ({
      ...prev,
      details: prev.details.filter((d) => d.id !== subTableId),
    }));
    if (
      (selectedTarget.type === 'subtable' || selectedTarget.type === 'column') &&
      selectedTarget.subTableId === subTableId
    ) {
      setSelectedTarget({ type: 'form' });
    }
  };

  const handleDeleteSubTableColumn = (subTableId: string, fieldId: string) => {
    updateDesign((prev) => ({
      ...prev,
      details: prev.details.map((d) =>
        d.id === subTableId
          ? { ...d, columns: d.columns.filter((c) => c.id !== fieldId) }
          : d,
      ),
    }));
    if (
      selectedTarget.type === 'column' &&
      selectedTarget.subTableId === subTableId &&
      selectedTarget.fieldId === fieldId
    ) {
      setSelectedTarget({ type: 'subtable', subTableId });
    }
  };

  const handleChangeFormMeta = (patch: {
    name?: string;
    code?: string;
    columns?: 1 | 2 | 3 | 4;
    labelWidth?: number;
  }) => {
    updateDesign((prev) => ({
      ...prev,
      layout: {
        columns: patch.columns ?? prev.layout.columns,
        labelWidth: patch.labelWidth ?? prev.layout.labelWidth,
      },
      main: {
        ...prev.main,
        name: patch.name !== undefined ? patch.name : prev.main.name,
        code: patch.code !== undefined ? patch.code : prev.main.code,
      },
    }));
  };

  const handleChangeField = (
    fieldId: string,
    patch: Partial<FieldNode>,
    subTableId?: string,
  ) => {
    updateDesign((prev) => {
      if (subTableId) {
        return {
          ...prev,
          details: prev.details.map((d) =>
            d.id === subTableId
              ? {
                  ...d,
                  columns: d.columns.map((c) =>
                    c.id === fieldId ? { ...c, ...patch } : c,
                  ),
                }
              : d,
          ),
        };
      }
      return {
        ...prev,
        main: {
          ...prev.main,
          fields: prev.main.fields.map((f) =>
            f.id === fieldId ? { ...f, ...patch } : f,
          ),
        },
      };
    });
  };

  const handleChangeSubTable = (subTableId: string, patch: Partial<SubTableNode>) => {
    updateDesign((prev) => ({
      ...prev,
      details: prev.details.map((d) =>
        d.id === subTableId ? { ...d, ...patch } : d,
      ),
    }));
  };

  const handleChangeSection = (sectionId: string, patch: Partial<SectionNode>) => {
    updateDesign((prev) => ({
      ...prev,
      sections: (prev.sections ?? []).map((s) =>
        s.id === sectionId ? { ...s, ...patch } : s,
      ),
    }));
  };

  const buildValidatedPayload = (): FormDesignerSavePayload | null => {
    const errors = validateDesign(design);
    if (errors.length > 0) {
      message.error(errors[0].message);
      return null;
    }
    return {
      design,
      schema: compileSchema(design),
      listConfig: compileListConfig(design),
    };
  };

  const handleSave = async () => {
    const payload = buildValidatedPayload();
    if (!payload || !onSave) return;
    await onSave(payload);
  };

  const handlePublish = async () => {
    const payload = buildValidatedPayload();
    if (!payload || !onPublish) return;
    await onPublish(payload);
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100%', gap: 12 }}>
      <div
        style={{
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          padding: '8px 12px',
          background: '#fafafa',
          border: '1px solid #f0f0f0',
          borderRadius: 8,
        }}
      >
        <Space>
          <Button
            icon={<UndoOutlined />}
            disabled={!canUndo}
            onClick={undo}
          >
            撤销
          </Button>
          <Button
            icon={<RedoOutlined />}
            disabled={!canRedo}
            onClick={redo}
          >
            重做
          </Button>
          {validationErrors.length > 0 ? (
            <Popover
              title="设计校验问题"
              content={
                <ul style={{ margin: 0, paddingLeft: 18, maxWidth: 340 }}>
                  {validationErrors.slice(0, 6).map((err, idx) => (
                    <li key={`${err.path}-${idx}`}>
                      <Typography.Text type="danger">{err.message}</Typography.Text>
                    </li>
                  ))}
                </ul>
              }
            >
              <Tag color="warning" icon={<ExclamationCircleOutlined />}>
                {validationErrors.length} 项待完善
              </Tag>
            </Popover>
          ) : (
            <Tag color="success">校验通过</Tag>
          )}
        </Space>

        <Space>
          <Button icon={<EyeOutlined />} onClick={() => setPreviewOpen(true)}>
            预览
          </Button>
          {onSave && (
            <Button
              type="primary"
              icon={<SaveOutlined />}
              loading={saving}
              onClick={handleSave}
            >
              保存
            </Button>
          )}
          {onPublish && (
            <Button
              type="primary"
              ghost
              icon={<RocketOutlined />}
              loading={saving}
              onClick={handlePublish}
            >
              发布
            </Button>
          )}
        </Space>
      </div>

      <DndContext
        sensors={sensors}
        collisionDetection={closestCenter}
        onDragEnd={handleDragEnd}
      >
        <div style={{ display: 'flex', gap: 12, flex: 1, minHeight: 520 }}>
          <PalettePanel
            onAddWidget={(widget) => handleAddMainField(widget)}
            onAddSection={handleAddSection}
            onAddSubTable={handleAddSubTable}
          />

          <DesignerCanvas
            design={design}
            selectedTarget={selectedTarget}
            onSelectTarget={setSelectedTarget}
            onToggleFieldSpan={handleToggleFieldSpan}
            onDeleteField={handleDeleteField}
            onDeleteSection={handleDeleteSection}
            onAddSubTableColumn={(subId) => handleAddSubTableColumn(subId)}
            onDeleteSubTable={handleDeleteSubTable}
            onDeleteSubTableColumn={handleDeleteSubTableColumn}
          />

          <PropertyPanel
            design={design}
            selectedTarget={selectedTarget}
            onSelectTarget={setSelectedTarget}
            onChangeFormMeta={handleChangeFormMeta}
            onChangeField={handleChangeField}
            onChangeSubTable={handleChangeSubTable}
            onChangeSection={handleChangeSection}
          />
        </div>
      </DndContext>

      <PreviewModal
        open={previewOpen}
        design={design}
        onClose={() => setPreviewOpen(false)}
      />
    </div>
  );
}
