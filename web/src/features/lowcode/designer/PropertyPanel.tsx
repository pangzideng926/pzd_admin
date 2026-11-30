import { useEffect, useState } from 'react';
import {
  AutoComplete,
  Card,
  Divider,
  Form,
  Input,
  InputNumber,
  Select,
  Switch,
  Tabs,
  Typography,
} from 'antd';
import { dictApi } from '@/app/http';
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
      <Form layout="vertical" size="small">
        <Form.Item label="字段标签">
          <Input
            aria-label="字段标签"
            value={field.label}
            onChange={(e) =>
              onChangeField(field.id, { label: e.target.value }, subTableId)
            }
          />
        </Form.Item>

        <Form.Item label="字段编码">
          <Input
            aria-label="字段编码"
            value={field.code}
            onChange={(e) =>
              onChangeField(field.id, { code: e.target.value }, subTableId)
            }
          />
        </Form.Item>

        <Form.Item label="控件类型">
          <Select
            aria-label="控件类型"
            value={field.widget}
            onChange={handleWidgetChange}
            options={PALETTE_WIDGETS.map((w) => ({
              value: w.widget,
              label: w.label,
            }))}
          />
        </Form.Item>

        <Form.Item label="数据类型">
          <Select
            aria-label="数据类型"
            value={field.dataType}
            onChange={handleDataTypeChange}
            options={DATA_TYPE_OPTIONS}
          />
        </Form.Item>

        {field.dataType === 'string' && (
          <Form.Item label="最大长度">
            <InputNumber
              aria-label="最大长度"
              min={1}
              max={4000}
              style={{ width: '100%' }}
              value={field.length ?? 200}
              onChange={(val) =>
                onChangeField(
                  field.id,
                  { length: val ?? undefined },
                  subTableId,
                )
              }
            />
          </Form.Item>
        )}

        {field.dataType === 'decimal' && (
          <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
            <Form.Item label="总位数 (precision)">
              <InputNumber
                aria-label="总位数"
                min={1}
                max={38}
                style={{ width: '100%' }}
                value={field.precision ?? 18}
                onChange={(val) =>
                  onChangeField(
                    field.id,
                    { precision: val ?? undefined },
                    subTableId,
                  )
                }
              />
            </Form.Item>
            <Form.Item label="小数位 (scale)">
              <InputNumber
                aria-label="小数位"
                min={0}
                max={field.precision ?? 18}
                style={{ width: '100%' }}
                value={field.scale ?? 2}
                onChange={(val) =>
                  onChangeField(
                    field.id,
                    { scale: val ?? undefined },
                    subTableId,
                  )
                }
              />
            </Form.Item>
          </div>
        )}

        {field.dataType === 'dict' && (
          <Form.Item label="字典编码 (dictCode)">
            <AutoComplete
              aria-label="字典编码"
              placeholder="输入或选择字典编码"
              value={field.dictCode ?? ''}
              options={dictTypes.map((d) => ({
                value: d.code,
                label: `${d.name} (${d.code})`,
              }))}
              onChange={(val) =>
                onChangeField(field.id, { dictCode: val }, subTableId)
              }
            />
          </Form.Item>
        )}

        <Form.Item label="占位提示">
          <Input
            aria-label="占位提示"
            value={field.placeholder ?? ''}
            onChange={(e) =>
              onChangeField(field.id, { placeholder: e.target.value }, subTableId)
            }
          />
        </Form.Item>

        <Form.Item label="默认值">
          <Input
            aria-label="默认值"
            value={field.defaultValue === undefined ? '' : String(field.defaultValue)}
            onChange={(e) =>
              onChangeField(
                field.id,
                { defaultValue: e.target.value === '' ? undefined : e.target.value },
                subTableId,
              )
            }
          />
        </Form.Item>

        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
          <Form.Item label="必填">
            <Switch
              aria-label="必填"
              checked={Boolean(field.required)}
              onChange={(checked) =>
                onChangeField(field.id, { required: checked }, subTableId)
              }
            />
          </Form.Item>
          <Form.Item label="唯一">
            <Switch
              aria-label="唯一"
              checked={Boolean(field.unique)}
              onChange={(checked) =>
                onChangeField(field.id, { unique: checked }, subTableId)
              }
            />
          </Form.Item>
        </div>

        {isMainField && (
          <>
            <Form.Item label="跨列数 (Span)">
              <Select
                aria-label="跨列数"
                value={field.span ?? 1}
                onChange={(val) => onChangeField(field.id, { span: val })}
                options={Array.from({ length: design.layout.columns }, (_, i) => ({
                  value: i + 1,
                  label: `${i + 1} 列`,
                }))}
              />
            </Form.Item>

            {(design.sections ?? []).length > 0 && (
              <Form.Item label="所属分组">
                <Select
                  aria-label="所属分组"
                  allowClear
                  placeholder="无分组（顶部主区域）"
                  value={field.sectionId}
                  onChange={(val) => onChangeField(field.id, { sectionId: val })}
                  options={(design.sections ?? []).map((s) => ({
                    value: s.id,
                    label: s.title,
                  }))}
                />
              </Form.Item>
            )}

            <Divider style={{ margin: '10px 0' }}>列表显示配置</Divider>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: 8 }}>
              <Form.Item label="列表显示">
                <Switch
                  aria-label="列表显示"
                  checked={listConfig.show}
                  onChange={(checked) =>
                    onChangeField(field.id, {
                      list: { ...listConfig, show: checked },
                    })
                  }
                />
              </Form.Item>
              <Form.Item label="可搜索">
                <Switch
                  aria-label="可搜索"
                  checked={listConfig.search}
                  onChange={(checked) =>
                    onChangeField(field.id, {
                      list: { ...listConfig, search: checked },
                    })
                  }
                />
              </Form.Item>
              <Form.Item label="可排序">
                <Switch
                  aria-label="可排序"
                  checked={listConfig.sortable}
                  onChange={(checked) =>
                    onChangeField(field.id, {
                      list: { ...listConfig, sortable: checked },
                    })
                  }
                />
              </Form.Item>
            </div>

            <Form.Item label="列表列宽 (px)">
              <InputNumber
                aria-label="列表列宽"
                min={60}
                max={600}
                style={{ width: '100%' }}
                value={listConfig.width}
                onChange={(val) =>
                  onChangeField(field.id, {
                    list: { ...listConfig, width: val ?? undefined },
                  })
                }
              />
            </Form.Item>
          </>
        )}
      </Form>
    );
  };

  return (
    <Card
      size="small"
      style={{ width: 320, flexShrink: 0, height: '100%', overflowY: 'auto' }}
    >
      <Tabs
        size="small"
        activeKey={activeTab}
        onChange={(key) => {
          if (key === 'form') {
            onSelectTarget({ type: 'form' });
          } else if (selectedTarget.type === 'form' && design.main.fields.length > 0) {
            onSelectTarget({ type: 'field', fieldId: design.main.fields[0].id });
          }
        }}
        items={[
          {
            key: 'item',
            label: '组件属性',
            children: selectedField ? (
              renderFieldEditor(selectedField.field, selectedField.subTableId)
            ) : selectedSubTable ? (
              <Form layout="vertical" size="small">
                <Form.Item label="子表名称">
                  <Input
                    aria-label="子表名称"
                    value={selectedSubTable.name}
                    onChange={(e) =>
                      onChangeSubTable(selectedSubTable.id, { name: e.target.value })
                    }
                  />
                </Form.Item>
                <Form.Item label="子表编码">
                  <Input
                    aria-label="子表编码"
                    value={selectedSubTable.code}
                    onChange={(e) =>
                      onChangeSubTable(selectedSubTable.id, { code: e.target.value })
                    }
                  />
                </Form.Item>
              </Form>
            ) : selectedSection ? (
              <Form layout="vertical" size="small">
                <Form.Item label="分组标题">
                  <Input
                    aria-label="分组标题"
                    value={selectedSection.title}
                    onChange={(e) =>
                      onChangeSection(selectedSection.id, { title: e.target.value })
                    }
                  />
                </Form.Item>
                <Form.Item label="分组列数">
                  <Select
                    aria-label="分组列数"
                    allowClear
                    placeholder="跟随表单默认列数"
                    value={selectedSection.columns}
                    onChange={(val) =>
                      onChangeSection(selectedSection.id, { columns: val })
                    }
                    options={[1, 2, 3, 4].map((c) => ({ value: c, label: `${c} 列` }))}
                  />
                </Form.Item>
              </Form>
            ) : (
              <Typography.Text type="secondary">
                在画布中点击任意字段、分组或子表进行属性配置
              </Typography.Text>
            ),
          },
          {
            key: 'form',
            label: '表单属性',
            children: (
              <Form layout="vertical" size="small">
                <Form.Item label="表单名称">
                  <Input
                    aria-label="表单名称"
                    placeholder="例如：采购单"
                    value={design.main.name}
                    onChange={(e) => onChangeFormMeta({ name: e.target.value })}
                  />
                </Form.Item>
                <Form.Item label="表单编码">
                  <Input
                    aria-label="表单编码"
                    placeholder="例如：purchase_order"
                    value={design.main.code}
                    onChange={(e) => onChangeFormMeta({ code: e.target.value })}
                  />
                </Form.Item>
                <Form.Item label="布局列数">
                  <Select
                    aria-label="布局列数"
                    value={design.layout.columns}
                    onChange={(val) =>
                      onChangeFormMeta({ columns: val as 1 | 2 | 3 | 4 })
                    }
                    options={[1, 2, 3, 4].map((c) => ({
                      value: c,
                      label: `${c} 列`,
                    }))}
                  />
                </Form.Item>
                <Form.Item label="标签宽度 (px)">
                  <InputNumber
                    aria-label="标签宽度"
                    min={60}
                    max={300}
                    style={{ width: '100%' }}
                    value={design.layout.labelWidth}
                    onChange={(val) =>
                      onChangeFormMeta({ labelWidth: val ?? 100 })
                    }
                  />
                </Form.Item>
              </Form>
            ),
          },
        ]}
      />
    </Card>
  );
}
