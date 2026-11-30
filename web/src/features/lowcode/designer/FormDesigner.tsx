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
import type { ISchema } from '@formily/react';
import {
  AlertCircle,
  CheckCircle2,
  Eye,
  Redo2,
  Rocket,
  Save,
  Undo2,
} from 'lucide-react';
import { toast } from 'sonner';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from '@/components/ui/popover';
import { TooltipProvider } from '@/components/ui/tooltip';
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
import { PreviewModal } from './PreviewModal';
import { PropertyPanel } from './PropertyPanel';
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
  const { design, updateDesign, undo, redo, canUndo, canRedo } =
    useDesignHistory(initialDesign);

  const [selectedTarget, setSelectedTarget] = useState<SelectedTarget>({
    type: 'form',
  });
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

  const handleAddSubTableColumn = (
    subTableId: string,
    widget: WidgetType = 'input',
  ) => {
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
          handleAddSubTableColumn(
            overId.slice('subtable:'.length),
            activeData.widget,
          );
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

  const handleChangeSubTable = (
    subTableId: string,
    patch: Partial<SubTableNode>,
  ) => {
    updateDesign((prev) => ({
      ...prev,
      details: prev.details.map((d) =>
        d.id === subTableId ? { ...d, ...patch } : d,
      ),
    }));
  };

  const handleChangeSection = (
    sectionId: string,
    patch: Partial<SectionNode>,
  ) => {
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
      toast.error(errors[0].message);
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
    <TooltipProvider delayDuration={250}>
      <div className="flex h-full flex-col gap-3">
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-card px-3.5 py-2.5 shadow-xs">
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={!canUndo}
              onClick={undo}
            >
              <Undo2 className="h-3.5 w-3.5" />
              撤销
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={!canRedo}
              onClick={redo}
            >
              <Redo2 className="h-3.5 w-3.5" />
              重做
            </Button>

            {validationErrors.length > 0 ? (
              <Popover>
                <PopoverTrigger asChild>
                  <button type="button" className="cursor-pointer">
                    <Badge variant="warning" className="gap-1">
                      <AlertCircle className="h-3 w-3" />
                      {validationErrors.length} 项待完善
                    </Badge>
                  </button>
                </PopoverTrigger>
                <PopoverContent align="start" className="w-80 p-3">
                  <div className="mb-2 text-xs font-semibold text-foreground">
                    设计校验问题
                  </div>
                  <ul className="list-disc space-y-1 pl-4 text-xs text-destructive">
                    {validationErrors.slice(0, 6).map((err, idx) => (
                      <li key={`${err.path}-${idx}`}>{err.message}</li>
                    ))}
                  </ul>
                </PopoverContent>
              </Popover>
            ) : (
              <Badge variant="success" className="gap-1">
                <CheckCircle2 className="h-3 w-3" />
                校验通过
              </Badge>
            )}
          </div>

          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => setPreviewOpen(true)}
            >
              <Eye className="h-3.5 w-3.5" />
              预览
            </Button>

            {onSave ? (
              <Button
                type="button"
                size="sm"
                disabled={saving}
                onClick={() => void handleSave()}
              >
                <Save className="h-3.5 w-3.5" />
                {saving ? '保存中...' : '保存'}
              </Button>
            ) : null}

            {onPublish ? (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="border-primary/40 text-primary hover:bg-primary/10 hover:text-primary"
                disabled={saving}
                onClick={() => void handlePublish()}
              >
                <Rocket className="h-3.5 w-3.5" />
                发布
              </Button>
            ) : null}
          </div>
        </div>

        <DndContext
          sensors={sensors}
          collisionDetection={closestCenter}
          onDragEnd={handleDragEnd}
        >
          <div className="flex min-h-[540px] flex-1 gap-3 overflow-hidden">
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
    </TooltipProvider>
  );
}
