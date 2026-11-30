import { useEffect, useId, useState } from 'react';
import { dictApi } from '@/app/http';
import { Card, CardContent } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Separator } from '@/components/ui/separator';
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import type { DictTypeDto } from '@/shared/api/types';
import {
  WIDGET_DEFAULT_DATA_TYPE,
  type DataType,
  type FieldNode,
  type FormDesign,
  type SectionNode,
  type SubTableNode,
  type WidgetType,
} from '@/shared/lowcode';
import { DATA_TYPE_OPTIONS, PALETTE_WIDGETS, type SelectedTarget } from './palette';

export interface PropertyPanelProps {
  design: FormDesign;
  selectedTarget: SelectedTarget;
  onSelectTarget: (target: SelectedTarget) => void;
  onChangeFormMeta: (patch: {
    name?: string;
    code?: string;
    columns?: 1 | 2 | 3 | 4;
    labelWidth?: number;
  }) => void;
  onChangeField: (
    fieldId: string,
    patch: Partial<FieldNode>,
    subTableId?: string,
  ) => void;
  onChangeSubTable: (subTableId: string, patch: Partial<SubTableNode>) => void;
  onChangeSection: (sectionId: string, patch: Partial<SectionNode>) => void;
}

export function PropertyPanel({
  design,
  selectedTarget,
  onSelectTarget,
  onChangeFormMeta,
  onChangeField,
  onChangeSubTable,
  onChangeSection,
}: PropertyPanelProps) {
  const [dictTypes, setDictTypes] = useState<DictTypeDto[]>([]);
  const dictDatalistId = useId();

  useEffect(() => {
    let cancelled = false;
    dictApi
      .pageTypes({ page: 1, pageSize: 100 })
      .then((res) => {
        if (!cancelled && Array.isArray(res?.items)) {
          setDictTypes(res.items);
        }
      })
      .catch(() => {
        // Ignore if dicts cannot be fetched (e.g. unit test without dict mock)
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const selectedField: { field: FieldNode; subTableId?: string } | null = (() => {
    if (selectedTarget.type === 'field') {
      const f = design.main.fields.find((item) => item.id === selectedTarget.fieldId);
      return f ? { field: f } : null;
    }
    if (selectedTarget.type === 'column') {
      const sub = design.details.find((d) => d.id === selectedTarget.subTableId);
      const col = sub?.columns.find((c) => c.id === selectedTarget.fieldId);
      return col ? { field: col, subTableId: selectedTarget.subTableId } : null;
    }
    return null;
  })();

  const selectedSubTable =
    selectedTarget.type === 'subtable'
      ? design.details.find((d) => d.id === selectedTarget.subTableId) ?? null
      : null;

  const selectedSection =
    selectedTarget.type === 'section'
      ? (design.sections ?? []).find((s) => s.id === selectedTarget.sectionId) ?? null
      : null;

  const activeTab = selectedTarget.type === 'form' ? 'form' : 'item';

  const renderFieldEditor = (field: FieldNode, subTableId?: string) => {
    const isMainField = !subTableId;
    const listConfig = field.list ?? {
      show: true,
      search: false,
      sortable: false,
    };

    const handleWidgetChange = (widget: WidgetType) => {
      const nextType = WIDGET_DEFAULT_DATA_TYPE[widget];
      const patch: Partial<FieldNode> = {
        widget,
        dataType: nextType,
      };
      if (nextType === 'string' && !field.length) patch.length = 200;
      if (nextType === 'decimal') {
        patch.precision = field.precision ?? 18;
        patch.scale = field.scale ?? 2;
      }
      onChangeField(field.id, patch, subTableId);
    };

    const handleDataTypeChange = (dataType: DataType) => {
      const patch: Partial<FieldNode> = { dataType };
      if (dataType === 'string' && !field.length) patch.length = 200;
      if (dataType === 'decimal') {
        patch.precision = field.precision ?? 18;
        patch.scale = field.scale ?? 2;
      }
      onChangeField(field.id, patch, subTableId);
    };

    return (
      <div className="space-y-3.5">
        <div className="space-y-1.5">
          <Label className="text-xs">字段标签</Label>
          <Input
            aria-label="字段标签"
            className="h-8 text-sm"
            value={field.label}
            onChange={(e) =>
              onChangeField(field.id, { label: e.target.value }, subTableId)
            }
          />
        </div>

        <div className="space-y-1.5">
          <Label className="text-xs">字段编码</Label>
          <Input
            aria-label="字段编码"
            className="h-8 font-mono text-sm"
            value={field.code}
            onChange={(e) =>
              onChangeField(field.id, { code: e.target.value }, subTableId)
            }
          />
        </div>

        <div className="grid grid-cols-2 gap-2.5">
          <div className="space-y-1.5">
            <Label className="text-xs">控件类型</Label>
            <SimpleSelect
              aria-label="控件类型"
              className="h-8 text-xs"
              value={field.widget}
              onValueChange={(val) => handleWidgetChange(val as WidgetType)}
              options={PALETTE_WIDGETS.map((w) => ({
                value: w.widget,
                label: w.label,
              }))}
            />
          </div>

          <div className="space-y-1.5">
            <Label className="text-xs">数据类型</Label>
            <SimpleSelect
              aria-label="数据类型"
              className="h-8 text-xs"
              value={field.dataType}
              onValueChange={(val) => handleDataTypeChange(val as DataType)}
              options={DATA_TYPE_OPTIONS}
            />
          </div>
        </div>

        {field.dataType === 'string' && (
          <div className="space-y-1.5">
            <Label className="text-xs">最大长度</Label>
            <Input
              type="number"
              aria-label="最大长度"
              className="h-8 text-sm tabular-nums"
              min={1}
              max={4000}
              value={field.length ?? 200}
              onChange={(e) => {
                const val = e.target.value === '' ? undefined : Number(e.target.value);
                onChangeField(
                  field.id,
                  { length: val !== undefined && !Number.isNaN(val) ? val : undefined },
                  subTableId,
                );
              }}
            />
          </div>
        )}

        {field.dataType === 'decimal' && (
          <div className="grid grid-cols-2 gap-2.5">
            <div className="space-y-1.5">
              <Label className="text-xs">总位数 (precision)</Label>
              <Input
                type="number"
                aria-label="总位数"
                className="h-8 text-sm tabular-nums"
                min={1}
                max={38}
                value={field.precision ?? 18}
                onChange={(e) => {
                  const val = e.target.value === '' ? undefined : Number(e.target.value);
                  onChangeField(
                    field.id,
                    { precision: val !== undefined && !Number.isNaN(val) ? val : undefined },
                    subTableId,
                  );
                }}
              />
            </div>
            <div className="space-y-1.5">
              <Label className="text-xs">小数位 (scale)</Label>
              <Input
                type="number"
                aria-label="小数位"
                className="h-8 text-sm tabular-nums"
                min={0}
                max={field.precision ?? 18}
                value={field.scale ?? 2}
                onChange={(e) => {
                  const val = e.target.value === '' ? undefined : Number(e.target.value);
                  onChangeField(
                    field.id,
                    { scale: val !== undefined && !Number.isNaN(val) ? val : undefined },
                    subTableId,
                  );
                }}
              />
            </div>
          </div>
        )}

        {field.dataType === 'dict' && (
          <div className="space-y-1.5">
            <Label className="text-xs">字典编码 (dictCode)</Label>
            <Input
              aria-label="字典编码"
              list={dictDatalistId}
              className="h-8 font-mono text-sm"
              placeholder="输入或选择字典编码"
              value={field.dictCode ?? ''}
              onChange={(e) =>
                onChangeField(field.id, { dictCode: e.target.value }, subTableId)
              }
            />
            {dictTypes.length > 0 ? (
              <datalist id={dictDatalistId}>
                {dictTypes.map((d) => (
                  <option key={d.id} value={d.code}>
                    {d.name} ({d.code})
                  </option>
                ))}
              </datalist>
            ) : null}
          </div>
        )}

        <div className="space-y-1.5">
          <Label className="text-xs">占位提示</Label>
          <Input
            aria-label="占位提示"
            className="h-8 text-sm"
            value={field.placeholder ?? ''}
            onChange={(e) =>
              onChangeField(field.id, { placeholder: e.target.value }, subTableId)
            }
          />
        </div>

        <div className="space-y-1.5">
          <Label className="text-xs">默认值</Label>
          <Input
            aria-label="默认值"
            className="h-8 text-sm"
            value={field.defaultValue === undefined ? '' : String(field.defaultValue)}
            onChange={(e) =>
              onChangeField(
                field.id,
                { defaultValue: e.target.value === '' ? undefined : e.target.value },
                subTableId,
              )
            }
          />
        </div>

        <div className="grid grid-cols-2 gap-2.5 rounded-lg border border-border/70 bg-muted/25 p-2.5">
          <div className="flex items-center justify-between gap-2">
            <Label className="text-xs">必填</Label>
            <Switch
              aria-label="必填"
              checked={Boolean(field.required)}
              onCheckedChange={(checked) =>
                onChangeField(field.id, { required: checked }, subTableId)
              }
            />
          </div>
          <div className="flex items-center justify-between gap-2">
            <Label className="text-xs">唯一</Label>
            <Switch
              aria-label="唯一"
              checked={Boolean(field.unique)}
              onCheckedChange={(checked) =>
                onChangeField(field.id, { unique: checked }, subTableId)
              }
            />
          </div>
        </div>

        {isMainField && (
          <>
            <div className="space-y-1.5">
              <Label className="text-xs">跨列数 (Span)</Label>
              <SimpleSelect
                aria-label="跨列数"
                className="h-8 text-xs"
                value={field.span ?? 1}
                onValueChange={(val) =>
                  onChangeField(field.id, { span: Number(val) || 1 })
                }
                options={Array.from({ length: design.layout.columns }, (_, i) => ({
                  value: i + 1,
                  label: `${i + 1} 列`,
                }))}
              />
            </div>

            {(design.sections ?? []).length > 0 && (
              <div className="space-y-1.5">
                <Label className="text-xs">所属分组</Label>
                <SimpleSelect
                  aria-label="所属分组"
                  className="h-8 text-xs"
                  allowClear
                  clearLabel="无分组（顶部主区域）"
                  placeholder="无分组（顶部主区域）"
                  value={field.sectionId ?? ''}
                  onValueChange={(val) =>
                    onChangeField(field.id, { sectionId: val || undefined })
                  }
                  options={(design.sections ?? []).map((s) => ({
                    value: s.id,
                    label: s.title,
                  }))}
                />
              </div>
            )}

            <Separator />

            <div className="space-y-2.5">
              <div className="text-xs font-medium text-muted-foreground">
                列表显示配置
              </div>

              <div className="grid grid-cols-3 gap-2 rounded-lg border border-border/70 bg-muted/25 p-2.5">
                <div className="flex flex-col items-start gap-1.5">
                  <Label className="text-[11px]">列表显示</Label>
                  <Switch
                    aria-label="列表显示"
                    checked={listConfig.show}
                    onCheckedChange={(checked) =>
                      onChangeField(field.id, {
                        list: { ...listConfig, show: checked },
                      })
                    }
                  />
                </div>
                <div className="flex flex-col items-start gap-1.5">
                  <Label className="text-[11px]">可搜索</Label>
                  <Switch
                    aria-label="可搜索"
                    checked={listConfig.search}
                    onCheckedChange={(checked) =>
                      onChangeField(field.id, {
                        list: { ...listConfig, search: checked },
                      })
                    }
                  />
                </div>
                <div className="flex flex-col items-start gap-1.5">
                  <Label className="text-[11px]">可排序</Label>
                  <Switch
                    aria-label="可排序"
                    checked={listConfig.sortable}
                    onCheckedChange={(checked) =>
                      onChangeField(field.id, {
                        list: { ...listConfig, sortable: checked },
                      })
                    }
                  />
                </div>
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">列表列宽 (px)</Label>
                <Input
                  type="number"
                  aria-label="列表列宽"
                  className="h-8 text-sm tabular-nums"
                  min={60}
                  max={600}
                  value={listConfig.width ?? ''}
                  onChange={(e) => {
                    const val =
                      e.target.value === '' ? undefined : Number(e.target.value);
                    onChangeField(field.id, {
                      list: {
                        ...listConfig,
                        width: val !== undefined && !Number.isNaN(val) ? val : undefined,
                      },
                    });
                  }}
                />
              </div>
            </div>
          </>
        )}
      </div>
    );
  };

  return (
    <Card className="flex h-full w-80 shrink-0 flex-col overflow-hidden">
      <CardContent className="flex-1 overflow-y-auto p-3.5">
        <Tabs
          value={activeTab}
          onValueChange={(key) => {
            if (key === 'form') {
              onSelectTarget({ type: 'form' });
            } else if (selectedTarget.type === 'form' && design.main.fields.length > 0) {
              onSelectTarget({ type: 'field', fieldId: design.main.fields[0].id });
            }
          }}
        >
          <TabsList className="grid w-full grid-cols-2">
            <TabsTrigger value="item" className="text-xs">
              组件属性
            </TabsTrigger>
            <TabsTrigger value="form" className="text-xs">
              表单属性
            </TabsTrigger>
          </TabsList>

          <TabsContent value="item" className="mt-3.5">
            {selectedField ? (
              renderFieldEditor(selectedField.field, selectedField.subTableId)
            ) : selectedSubTable ? (
              <div className="space-y-3.5">
                <div className="space-y-1.5">
                  <Label className="text-xs">子表名称</Label>
                  <Input
                    aria-label="子表名称"
                    className="h-8 text-sm"
                    value={selectedSubTable.name}
                    onChange={(e) =>
                      onChangeSubTable(selectedSubTable.id, { name: e.target.value })
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label className="text-xs">子表编码</Label>
                  <Input
                    aria-label="子表编码"
                    className="h-8 font-mono text-sm"
                    value={selectedSubTable.code}
                    onChange={(e) =>
                      onChangeSubTable(selectedSubTable.id, { code: e.target.value })
                    }
                  />
                </div>
              </div>
            ) : selectedSection ? (
              <div className="space-y-3.5">
                <div className="space-y-1.5">
                  <Label className="text-xs">分组标题</Label>
                  <Input
                    aria-label="分组标题"
                    className="h-8 text-sm"
                    value={selectedSection.title}
                    onChange={(e) =>
                      onChangeSection(selectedSection.id, { title: e.target.value })
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label className="text-xs">分组列数</Label>
                  <SimpleSelect
                    aria-label="分组列数"
                    className="h-8 text-xs"
                    allowClear
                    clearLabel="跟随表单默认列数"
                    placeholder="跟随表单默认列数"
                    value={selectedSection.columns ?? ''}
                    onValueChange={(val) =>
                      onChangeSection(selectedSection.id, {
                        columns: val ? (Number(val) as 1 | 2 | 3 | 4) : undefined,
                      })
                    }
                    options={[1, 2, 3, 4].map((c) => ({
                      value: c,
                      label: `${c} 列`,
                    }))}
                  />
                </div>
              </div>
            ) : (
              <p className="py-6 text-center text-xs text-muted-foreground">
                在画布中点击任意字段、分组或子表进行属性配置
              </p>
            )}
          </TabsContent>

          <TabsContent value="form" className="mt-3.5">
            <div className="space-y-3.5">
              <div className="space-y-1.5">
                <Label className="text-xs">表单名称</Label>
                <Input
                  aria-label="表单名称"
                  className="h-8 text-sm"
                  placeholder="例如：采购单"
                  value={design.main.name}
                  onChange={(e) => onChangeFormMeta({ name: e.target.value })}
                />
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">表单编码</Label>
                <Input
                  aria-label="表单编码"
                  className="h-8 font-mono text-sm"
                  placeholder="例如：purchase_order"
                  value={design.main.code}
                  onChange={(e) => onChangeFormMeta({ code: e.target.value })}
                />
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">布局列数</Label>
                <SimpleSelect
                  aria-label="布局列数"
                  className="h-8 text-xs"
                  value={design.layout.columns}
                  onValueChange={(val) =>
                    onChangeFormMeta({
                      columns: (Number(val) || 2) as 1 | 2 | 3 | 4,
                    })
                  }
                  options={[1, 2, 3, 4].map((c) => ({
                    value: c,
                    label: `${c} 列`,
                  }))}
                />
              </div>

              <div className="space-y-1.5">
                <Label className="text-xs">标签宽度 (px)</Label>
                <Input
                  type="number"
                  aria-label="标签宽度"
                  className="h-8 text-sm tabular-nums"
                  min={60}
                  max={300}
                  value={design.layout.labelWidth}
                  onChange={(e) => {
                    const val = Number(e.target.value);
                    onChangeFormMeta({
                      labelWidth: !Number.isNaN(val) && val > 0 ? val : 100,
                    });
                  }}
                />
              </div>
            </div>
          </TabsContent>
        </Tabs>
      </CardContent>
    </Card>
  );
}
