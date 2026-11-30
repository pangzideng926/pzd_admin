import { useRef, useState } from 'react';
import {
  BgColorsOutlined,
  DeleteOutlined,
  DownloadOutlined,
  EditOutlined,
  EyeOutlined,
  PlusOutlined,
  UploadOutlined,
} from '@ant-design/icons';
import {
  ProTable,
  type ActionType,
  type ProColumns,
} from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Drawer,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Select,
  Space,
  Tag,
} from 'antd';
import { Auth } from '@/components/Auth';
import { lowcodeFormsApi, type LowCodeFormDto } from '@/features/lowcode/forms/api';
import { printTemplatesApi } from '../api';
import {
  PrintDesigner,
  type PrintDesignerSavePayload,
} from '../designer/PrintDesigner';
import {
  createDefaultHiprintTemplate,
  parseTemplateJson,
} from '../hiprintLoader';
import { buildSampleDataFromFields } from '../printDataBuilder';
import { PrintPreviewModal } from '../preview/PrintPreviewModal';
import {
  PAPER_PRESETS,
  type PrintDataRecord,
  type PrintFormFieldsDto,
  type PrintOrientation,
  type PrintPaperType,
  type PrintTemplateDto,
  type PrintTemplateSaveRequest,
} from '../types';

interface TemplateFormValues {
  code: string;
  name: string;
  paperType: PrintPaperType;
  orientation: PrintOrientation;
  width: number;
  height: number;
  lowCodeFormId?: string | null;
  status: number;
  fieldsJson?: string;
  sampleDataJson?: string;
  templateJson?: string;
}

function parseSampleData(
  sampleDataJson: string | null | undefined,
  fieldsJson: string | null | undefined,
  formFields?: PrintFormFieldsDto | null,
): PrintDataRecord {
  if (sampleDataJson) {
    try {
      const parsed = JSON.parse(sampleDataJson);
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        return parsed as PrintDataRecord;
      }
    } catch {
      // Fallback to generated sample
    }
  }
  return buildSampleDataFromFields(fieldsJson, formFields);
}

function computeSize(
  paperType: PrintPaperType,
  orientation: PrintOrientation,
  currentWidth?: number,
  currentHeight?: number,
): { width: number; height: number } {
  if (paperType === 'Custom') {
    return {
      width: currentWidth || 210,
      height: currentHeight || 297,
    };
  }
  const preset = PAPER_PRESETS[paperType];
  return orientation === 'landscape'
    ? { width: preset.height, height: preset.width }
    : { width: preset.width, height: preset.height };
}

export default function PrintTemplatesPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType | undefined>(undefined);
  const [form] = Form.useForm<TemplateFormValues>();

  const [modalOpen, setModalOpen] = useState(false);
  const [editingTemplate, setEditingTemplate] = useState<PrintTemplateDto | null>(null);
  const [loadingFormFields, setLoadingFormFields] = useState(false);

  const [designerOpen, setDesignerOpen] = useState(false);
  const [designingTemplate, setDesigningTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [designingFormFields, setDesigningFormFields] =
    useState<PrintFormFieldsDto | null>(null);

  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewTemplate, setPreviewTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [previewData, setPreviewData] = useState<PrintDataRecord>({});

  const [importModalOpen, setImportModalOpen] = useState(false);
  const [importText, setImportText] = useState('');
  const [importName, setImportName] = useState('');
  const [importCode, setImportCode] = useState('');

  const formsQuery = useQuery({
    queryKey: ['lowcode-forms', 'all'],
    queryFn: () => lowcodeFormsApi.all(),
    staleTime: 60 * 1000,
  });

  const publishedForms = (formsQuery.data ?? []).filter(
    (item: LowCodeFormDto) => item.status === 1,
  );
  const selectableForms =
    publishedForms.length > 0 ? publishedForms : (formsQuery.data ?? []);

  const saveMutation = useMutation({
    mutationFn: async (values: TemplateFormValues) => {
      const payload: PrintTemplateSaveRequest = {
        code: values.code.trim(),
        name: values.name.trim(),
        paperType: values.paperType,
        width: values.width,
        height: values.height,
        orientation: values.orientation,
        templateJson:
          values.templateJson?.trim() ||
          editingTemplate?.templateJson ||
          JSON.stringify(
            createDefaultHiprintTemplate(
              values.paperType,
              values.width,
              values.height,
            ),
          ),
        sampleDataJson: values.sampleDataJson?.trim() || null,
        fieldsJson: values.fieldsJson?.trim() || null,
        lowCodeFormId: values.lowCodeFormId || null,
        status: values.status,
      };

      if (editingTemplate) {
        return printTemplatesApi.update(editingTemplate.id, payload);
      }
      return printTemplatesApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingTemplate ? '打印模板更新成功' : '打印模板创建成功');
      setModalOpen(false);
      setEditingTemplate(null);
      form.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
      actionRef.current?.reload();
    },
  });

  const designerSaveMutation = useMutation({
    mutationFn: async (payload: PrintDesignerSavePayload) => {
      if (!designingTemplate) {
        return null;
      }
      return printTemplatesApi.update(designingTemplate.id, {
        code: designingTemplate.code,
        name: designingTemplate.name,
        paperType: payload.paperType,
        width: payload.width,
        height: payload.height,
        orientation: payload.orientation,
        templateJson: payload.templateJson,
        sampleDataJson: payload.sampleDataJson,
        fieldsJson: payload.fieldsJson,
        lowCodeFormId: designingTemplate.lowCodeFormId ?? null,
        status: designingTemplate.status,
      });
    },
    onSuccess: async (updated) => {
      if (updated) {
        setDesigningTemplate(updated);
      }
      message.success('模板设计保存成功');
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
      actionRef.current?.reload();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => printTemplatesApi.remove(id),
    onSuccess: async () => {
      message.success('打印模板删除成功');
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
      actionRef.current?.reload();
    },
  });

  const openCreateModal = () => {
    setEditingTemplate(null);
    form.setFieldsValue({
      code: '',
      name: '',
      paperType: 'A4',
      orientation: 'portrait',
      width: PAPER_PRESETS.A4.width,
      height: PAPER_PRESETS.A4.height,
      lowCodeFormId: undefined,
      status: 1,
      fieldsJson: '',
      sampleDataJson: '',
    });
    setModalOpen(true);
  };

  const openEditModal = async (record: PrintTemplateDto) => {
    try {
      const detail = await printTemplatesApi.get(record.id);
      setEditingTemplate(detail);
      form.setFieldsValue({
        code: detail.code,
        name: detail.name,
        paperType:
          detail.paperType === 'A5' || detail.paperType === 'Custom'
            ? detail.paperType
            : 'A4',
        orientation:
          detail.orientation === 'landscape' ? 'landscape' : 'portrait',
        width: detail.width || PAPER_PRESETS.A4.width,
        height: detail.height || PAPER_PRESETS.A4.height,
        lowCodeFormId: detail.lowCodeFormId || undefined,
        status: detail.status,
        fieldsJson: detail.fieldsJson ?? '',
        sampleDataJson: detail.sampleDataJson ?? '',
        templateJson: detail.templateJson,
      });
      setModalOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleFormSelectChange = async (formId?: string) => {
    if (!formId) {
      return;
    }
    setLoadingFormFields(true);
    try {
      const fields = await printTemplatesApi.formFields(formId);
      const fieldsConfig = {
        mainFields: fields.mainFields,
        detailTables: fields.detailTables,
      };
      const sampleData = buildSampleDataFromFields(fieldsConfig, fields);
      form.setFieldsValue({
        fieldsJson: JSON.stringify(fieldsConfig, null, 2),
        sampleDataJson: JSON.stringify(sampleData, null, 2),
      });
      message.success(`已从表单「${fields.formName}」同步字段清单`);
    } catch {
      // Handled by http interceptor
    } finally {
      setLoadingFormFields(false);
    }
  };

  const openDesignerDrawer = async (record: PrintTemplateDto) => {
    try {
      const detail = await printTemplatesApi.get(record.id);
      let fields: PrintFormFieldsDto | null = null;
      if (detail.lowCodeFormId) {
        try {
          fields = await printTemplatesApi.formFields(detail.lowCodeFormId);
        } catch {
          fields = null;
        }
      }
      setDesigningTemplate(detail);
      setDesigningFormFields(fields);
      setDesignerOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const openPreview = async (record: PrintTemplateDto) => {
    try {
      const detail = await printTemplatesApi.get(record.id);
      let fields: PrintFormFieldsDto | null = null;
      if (detail.lowCodeFormId && !detail.sampleDataJson) {
        try {
          fields = await printTemplatesApi.formFields(detail.lowCodeFormId);
        } catch {
          fields = null;
        }
      }
      setPreviewTemplate(detail);
      setPreviewData(
        parseSampleData(detail.sampleDataJson, detail.fieldsJson, fields),
      );
      setPreviewOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleExportRowJson = (record: PrintTemplateDto) => {
    const parsed = parseTemplateJson(
      record.templateJson,
      record.paperType || 'A4',
      record.width || 210,
      record.height || 297,
    );
    const formatted = JSON.stringify(parsed, null, 2);
    const blob = new Blob([formatted], { type: 'application/json;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${record.code}.json`;
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    URL.revokeObjectURL(url);
    message.success(`已导出模板 ${record.code}.json`);
  };

  const handleCreateFromImport = async () => {
    const code = importCode.trim();
    const name = importName.trim();
    if (!code || !name) {
      message.warning('请输入模板编码和名称');
      return;
    }
    try {
      const parsed = JSON.parse(importText);
      const normalized = parseTemplateJson(parsed);
      const firstPanel = normalized.panels[0];
      const width = firstPanel?.width || PAPER_PRESETS.A4.width;
      const height = firstPanel?.height || PAPER_PRESETS.A4.height;
      const paperType: PrintPaperType =
        firstPanel?.paperType === 'A5'
          ? 'A5'
          : firstPanel?.paperType === 'A4'
            ? 'A4'
            : 'Custom';
      const orientation: PrintOrientation =
        width > height ? 'landscape' : 'portrait';

      await printTemplatesApi.create({
        code,
        name,
        paperType,
        width,
        height,
        orientation,
        templateJson: JSON.stringify(normalized),
        status: 1,
      });

      message.success('模板 JSON 导入并创建成功');
      setImportModalOpen(false);
      setImportText('');
      setImportCode('');
      setImportName('');
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
      actionRef.current?.reload();
    } catch {
      message.error('模板 JSON 格式无效');
    }
  };

  const columns: ProColumns<PrintTemplateDto>[] = [
    {
      title: '模板名称',
      dataIndex: 'name',
      ellipsis: true,
    },
    {
      title: '模板编码',
      dataIndex: 'code',
      copyable: true,
      width: 170,
    },
    {
      title: '纸张规格',
      dataIndex: 'paperType',
      search: false,
      width: 190,
      render: (_, record) => (
        <Space size={4}>
          <Tag>{record.paperType || 'A4'}</Tag>
          <span>
            {record.width}×{record.height}mm (
            {record.orientation === 'landscape' ? '横向' : '纵向'})
          </span>
        </Space>
      ),
    },
    {
      title: '关联表单',
      dataIndex: 'lowCodeFormName',
      search: false,
      width: 160,
      render: (_, record) =>
        record.lowCodeFormName ? (
          <Tag color="blue">{record.lowCodeFormName}</Tag>
        ) : (
          '-'
        ),
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 100,
      valueType: 'select',
      valueEnum: {
        1: { text: '启用', status: 'Success' },
        0: { text: '禁用', status: 'Default' },
      },
      render: (_, record) =>
        record.status === 1 ? (
          <Tag color="success">启用</Tag>
        ) : (
          <Tag color="default">禁用</Tag>
        ),
    },
    {
      title: '更新时间',
      dataIndex: 'updatedAt',
      search: false,
      width: 180,
      render: (_, record) => record.updatedAt || record.createdAt || '-',
    },
    {
      title: '操作',
      valueType: 'option',
      width: 280,
      render: (_, record) => (
        <Space size={4}>
          <Auth code="print:template:edit">
            <Button
              type="link"
              size="small"
              icon={<BgColorsOutlined />}
              onClick={() => void openDesignerDrawer(record)}
            >
              设计
            </Button>
          </Auth>
          <Button
            type="link"
            size="small"
            icon={<EyeOutlined />}
            onClick={() => void openPreview(record)}
          >
            预览
          </Button>
          <Auth code="print:template:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => void openEditModal(record)}
            >
              编辑
            </Button>
          </Auth>
          <Button
            type="link"
            size="small"
            icon={<DownloadOutlined />}
            onClick={() => handleExportRowJson(record)}
          >
            导出
          </Button>
          <Auth code="print:template:delete">
            <Popconfirm
              title={`确认删除打印模板“${record.name}”吗？`}
              onConfirm={() => deleteMutation.mutateAsync(record.id)}
              okText="确认"
              cancelText="取消"
            >
              <Button
                type="link"
                size="small"
                danger
                icon={<DeleteOutlined />}
              >
                删除
              </Button>
            </Popconfirm>
          </Auth>
        </Space>
      ),
    },
  ];

  return (
    <>
      <ProTable<PrintTemplateDto, { keyword?: string; status?: number }>
        headerTitle="打印模板管理"
        rowKey="id"
        actionRef={actionRef}
        columns={columns}
        search={{ labelWidth: 'auto' }}
        request={async (params) => {
          const rawParams = params as Record<string, unknown>;
          const keyword =
            (rawParams.name as string | undefined) ??
            (rawParams.code as string | undefined) ??
            params.keyword;
          const result = await printTemplatesApi.page({
            page: params.current ?? 1,
            pageSize: params.pageSize ?? 10,
            keyword:
              typeof keyword === 'string' && keyword.trim()
                ? keyword.trim()
                : undefined,
            status:
              params.status !== undefined ? Number(params.status) : undefined,
          });
          return {
            data: result.items,
            total: result.total,
            success: true,
          };
        }}
        toolBarRender={() => [
          <Auth key="import" code="print:template:add">
            <Button
              icon={<UploadOutlined />}
              onClick={() => setImportModalOpen(true)}
            >
              导入 JSON
            </Button>
          </Auth>,
          <Auth key="add" code="print:template:add">
            <Button
              type="primary"
              icon={<PlusOutlined />}
              onClick={openCreateModal}
            >
              新增模板
            </Button>
          </Auth>,
        ]}
      />

      {/* Create / Edit Modal */}
      <Modal
        title={editingTemplate ? '编辑打印模板' : '新增打印模板'}
        open={modalOpen}
        width={680}
        destroyOnHidden
        confirmLoading={saveMutation.isPending}
        onCancel={() => {
          setModalOpen(false);
          setEditingTemplate(null);
        }}
        onOk={() => {
          void form.validateFields().then((values) => saveMutation.mutateAsync(values));
        }}
      >
        <Form<TemplateFormValues>
          form={form}
          layout="vertical"
          initialValues={{
            paperType: 'A4',
            orientation: 'portrait',
            width: PAPER_PRESETS.A4.width,
            height: PAPER_PRESETS.A4.height,
            status: 1,
          }}
        >
          <Space style={{ display: 'flex' }} align="start">
            <Form.Item
              name="name"
              label="模板名称"
              rules={[{ required: true, message: '请输入模板名称' }]}
              style={{ flex: 1, minWidth: 280 }}
            >
              <Input placeholder="例如：采购订单打印模板" />
            </Form.Item>
            <Form.Item
              name="code"
              label="模板编码"
              rules={[
                { required: true, message: '请输入模板编码' },
                {
                  pattern: /^[a-zA-Z][a-zA-Z0-9_-]{1,49}$/,
                  message: '编码以字母开头，仅含字母、数字、下划线或短横线',
                },
              ]}
              style={{ flex: 1, minWidth: 280 }}
            >
              <Input
                placeholder="例如：purchase_order_print"
                disabled={Boolean(editingTemplate)}
              />
            </Form.Item>
          </Space>

          <Form.Item name="lowCodeFormId" label="关联低代码表单（自动同步字段）">
            <Select
              allowClear
              showSearch
              loading={formsQuery.isLoading || loadingFormFields}
              placeholder="可选：绑定已发布的低代码表单"
              optionFilterProp="label"
              onChange={(val) => void handleFormSelectChange(val)}
              options={selectableForms.map((item) => ({
                label: `${item.name} (${item.code})`,
                value: item.id,
              }))}
            />
          </Form.Item>

          <Space wrap style={{ width: '100%' }}>
            <Form.Item name="paperType" label="纸张类型">
              <Select<PrintPaperType>
                style={{ width: 120 }}
                onChange={(nextPaper) => {
                  const orientation = form.getFieldValue('orientation') || 'portrait';
                  const size = computeSize(
                    nextPaper,
                    orientation,
                    form.getFieldValue('width'),
                    form.getFieldValue('height'),
                  );
                  form.setFieldsValue(size);
                }}
                options={[
                  { label: 'A4', value: 'A4' },
                  { label: 'A5', value: 'A5' },
                  { label: '自定义', value: 'Custom' },
                ]}
              />
            </Form.Item>
            <Form.Item name="orientation" label="方向">
              <Select<PrintOrientation>
                style={{ width: 110 }}
                onChange={(nextOrientation) => {
                  const paper = form.getFieldValue('paperType') || 'A4';
                  const size = computeSize(
                    paper,
                    nextOrientation,
                    form.getFieldValue('width'),
                    form.getFieldValue('height'),
                  );
                  form.setFieldsValue(size);
                }}
                options={[
                  { label: '纵向', value: 'portrait' },
                  { label: '横向', value: 'landscape' },
                ]}
              />
            </Form.Item>
            <Form.Item
              name="width"
              label="宽 (mm)"
              rules={[{ required: true, message: '请输入宽度' }]}
            >
              <InputNumber min={20} max={1000} style={{ width: 110 }} />
            </Form.Item>
            <Form.Item
              name="height"
              label="高 (mm)"
              rules={[{ required: true, message: '请输入高度' }]}
            >
              <InputNumber min={20} max={1000} style={{ width: 110 }} />
            </Form.Item>
            <Form.Item name="status" label="状态">
              <Select
                style={{ width: 100 }}
                options={[
                  { label: '启用', value: 1 },
                  { label: '禁用', value: 0 },
                ]}
              />
            </Form.Item>
          </Space>

          <Form.Item name="fieldsJson" label="可选字段清单 (FieldsJson)">
            <Input.TextArea
              rows={4}
              placeholder='{"mainFields":[{"field":"order_no","text":"采购单号"}],"detailTables":[]}'
            />
          </Form.Item>

          <Form.Item name="sampleDataJson" label="示例数据 (SampleDataJson)">
            <Input.TextArea
              rows={4}
              placeholder='{"order_no":"PO-2026-001","items":[]}'
            />
          </Form.Item>
        </Form>
      </Modal>

      {/* Import Template JSON Modal */}
      <Modal
        title="从 JSON 导入打印模板"
        open={importModalOpen}
        onCancel={() => setImportModalOpen(false)}
        onOk={() => void handleCreateFromImport()}
        okText="创建模板"
        cancelText="取消"
        destroyOnHidden
      >
        <Space direction="vertical" size={12} style={{ width: '100%' }}>
          <Input
            placeholder="模板名称"
            value={importName}
            onChange={(e) => setImportName(e.target.value)}
          />
          <Input
            placeholder="模板编码（如 po_import_tpl）"
            value={importCode}
            onChange={(e) => setImportCode(e.target.value)}
          />
          <Input.TextArea
            rows={8}
            placeholder='粘贴模板 JSON，例如 {"panels":[...]}'
            value={importText}
            onChange={(e) => setImportText(e.target.value)}
          />
        </Space>
      </Modal>

      {/* Design Drawer */}
      <Drawer
        title={
          designingTemplate
            ? `设计打印模板：${designingTemplate.name} (${designingTemplate.code})`
            : '打印模板设计'
        }
        open={designerOpen}
        width="100%"
        destroyOnHidden
        onClose={() => {
          setDesignerOpen(false);
          setDesigningTemplate(null);
          setDesigningFormFields(null);
        }}
        styles={{ body: { padding: 16 } }}
      >
        {designingTemplate && (
          <PrintDesigner
            key={designingTemplate.id}
            template={designingTemplate}
            formFields={designingFormFields}
            saving={designerSaveMutation.isPending}
            onSave={async (payload) => {
              await designerSaveMutation.mutateAsync(payload);
            }}
          />
        )}
      </Drawer>

      {/* Preview Modal */}
      <PrintPreviewModal
        open={previewOpen}
        template={previewTemplate}
        data={previewData}
        onClose={() => {
          setPreviewOpen(false);
          setPreviewTemplate(null);
        }}
      />
    </>
  );
}
