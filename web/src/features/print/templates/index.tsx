import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Copy,
  Download,
  Eye,
  Loader2,
  Lock,
  Paintbrush,
  Pencil,
  Plus,
  RotateCcw,
  Search,
  Trash2,
  Upload,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { formatDateTime } from '@/shared/utils/dateTime';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Textarea } from '@/components/ui/textarea';
import { lowcodePagesApi } from '@/features/lowcode/api';
import type { PageDto } from '@/shared/lowcode';
import { printTemplatesApi } from '../api';
import {
  PrintDesigner,
  type PrintDesignerSavePayload,
} from '../designer/PrintDesigner';
import {
  createDefaultHiprintTemplate,
  parseTemplateJson,
} from '../hiprintLoader';
import {
  buildSampleDataFromFields,
  collectTemplateRequiredFields,
  parseFieldsConfig,
} from '../printDataBuilder';
import { PrintPreviewModal } from '../preview/PrintPreviewModal';
import {
  getPrintTemplateTypeLabel,
  isLabelTemplateType,
  LABEL_PAPER_LOCKED_NOTICE,
  normalizePrintTemplateType,
  PAPER_PRESETS,
  PRINT_TEMPLATE_TYPE_OPTIONS,
  type PrintDataRecord,
  type PrintFormFieldsDto,
  type PrintOrientation,
  type PrintPaperType,
  type PrintTemplateDto,
  type PrintTemplateSaveRequest,
  type PrintTemplateType,
} from '../types';

interface TemplateFormValues {
  code: string;
  name: string;
  templateType: PrintTemplateType;
  requiredFields: string[];
  paperType: PrintPaperType;
  orientation: PrintOrientation;
  width: number;
  height: number;
  lowCodeFormId?: string;
  status: number;
  fieldsJson: string;
  sampleDataJson: string;
  templateJson: string;
}

const DEFAULT_FORM_VALUES: TemplateFormValues = {
  code: '',
  name: '',
  templateType: 'Document',
  requiredFields: [],
  paperType: 'A4',
  orientation: 'portrait',
  width: PAPER_PRESETS.A4.width,
  height: PAPER_PRESETS.A4.height,
  lowCodeFormId: undefined,
  status: 1,
  fieldsJson: '',
  sampleDataJson: '',
  templateJson: '',
};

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
  const queryClient = useQueryClient();

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draftKeyword, setDraftKeyword] = useState('');
  const [draftStatus, setDraftStatus] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [appliedStatus, setAppliedStatus] = useState<number | undefined>(undefined);

  const [modalOpen, setModalOpen] = useState(false);
  const [editingTemplate, setEditingTemplate] = useState<PrintTemplateDto | null>(null);
  const [formValues, setFormValues] = useState<TemplateFormValues>(DEFAULT_FORM_VALUES);
  const [formErrors, setFormErrors] = useState<Partial<Record<keyof TemplateFormValues, string>>>({});
  const [loadingFormFields, setLoadingFormFields] = useState(false);
  const [customRequiredInput, setCustomRequiredInput] = useState('');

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

  const [deletingTemplate, setDeletingTemplate] = useState<PrintTemplateDto | null>(null);

  const templatesQuery = useQuery({
    queryKey: ['print-templates', page, pageSize, appliedKeyword, appliedStatus],
    queryFn: () =>
      printTemplatesApi.page({
        page,
        pageSize,
        keyword: appliedKeyword || undefined,
        status: appliedStatus,
      }),
  });

  const formsQuery = useQuery({
    queryKey: ['lowcode-pages', 'all'],
    queryFn: () => lowcodePagesApi.all(),
    staleTime: 60 * 1000,
  });

  const publishedForms = (formsQuery.data ?? []).filter(
    (item: PageDto) => item.status === 1,
  );
  const selectableForms =
    publishedForms.length > 0 ? publishedForms : (formsQuery.data ?? []);

  const saveMutation = useMutation({
    mutationFn: async (values: TemplateFormValues) => {
      const payload: PrintTemplateSaveRequest = {
        code: values.code.trim(),
        name: values.name.trim(),
        templateType: values.templateType,
        requiredFields: values.requiredFields,
        paperType: values.paperType,
        width: values.width,
        height: values.height,
        orientation: values.orientation,
        templateJson:
          values.templateJson.trim() ||
          editingTemplate?.templateJson ||
          JSON.stringify(
            createDefaultHiprintTemplate(
              values.paperType,
              values.width,
              values.height,
            ),
          ),
        sampleDataJson: values.sampleDataJson.trim() || null,
        fieldsJson: values.fieldsJson.trim() || null,
        lowCodeFormId: values.lowCodeFormId || null,
        status: values.status,
      };

      if (editingTemplate) {
        return printTemplatesApi.update(editingTemplate.id, payload);
      }
      return printTemplatesApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingTemplate ? '打印模板更新成功' : '打印模板创建成功');
      setModalOpen(false);
      setEditingTemplate(null);
      setFormValues(DEFAULT_FORM_VALUES);
      setFormErrors({});
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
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
        templateType: payload.templateType,
        requiredFields: payload.requiredFields,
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
      toast.success('模板设计保存成功');
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => printTemplatesApi.remove(id),
    onSuccess: async () => {
      toast.success('打印模板删除成功');
      setDeletingTemplate(null);
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
    },
  });

  const openCreateModal = () => {
    setEditingTemplate(null);
    setFormValues({ ...DEFAULT_FORM_VALUES });
    setFormErrors({});
    setCustomRequiredInput('');
    setModalOpen(true);
  };

  const openEditModal = async (record: PrintTemplateDto) => {
    try {
      const detail = await printTemplatesApi.get(record.id);
      setEditingTemplate(detail);
      setFormValues({
        code: detail.code,
        name: detail.name,
        templateType: normalizePrintTemplateType(detail.templateType),
        requiredFields: collectTemplateRequiredFields(detail).map(
          (item) => item.field,
        ),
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
        templateJson: detail.templateJson ?? '',
      });
      setFormErrors({});
      setCustomRequiredInput('');
      setModalOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleFormSelectChange = async (formId?: string) => {
    setFormValues((prev) => ({ ...prev, lowCodeFormId: formId || undefined }));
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
      const formRequired = (fields.mainFields ?? [])
        .filter((f) => f.required)
        .map((f) => f.field);
      setFormValues((prev) => ({
        ...prev,
        lowCodeFormId: formId,
        fieldsJson: JSON.stringify(fieldsConfig, null, 2),
        sampleDataJson: JSON.stringify(sampleData, null, 2),
        requiredFields: Array.from(
          new Set([...prev.requiredFields, ...formRequired]),
        ),
      }));
      toast.success(`已从表单「${fields.formName}」同步字段清单`);
    } catch {
      // Handled by http interceptor
    } finally {
      setLoadingFormFields(false);
    }
  };

  const candidateFields = useMemo(
    () => parseFieldsConfig(formValues.fieldsJson).mainFields,
    [formValues.fieldsJson],
  );

  const toggleFormRequiredField = (fieldCode: string, checked: boolean) => {
    const code = fieldCode.trim();
    if (!code) {
      return;
    }
    setFormValues((prev) => ({
      ...prev,
      requiredFields: checked
        ? prev.requiredFields.includes(code)
          ? prev.requiredFields
          : [...prev.requiredFields, code]
        : prev.requiredFields.filter((item) => item !== code),
    }));
  };

  const handleAddCustomRequiredField = () => {
    const code = customRequiredInput.trim();
    if (!code) {
      return;
    }
    toggleFormRequiredField(code, true);
    setCustomRequiredInput('');
  };

  const handleSubmitForm = async () => {
    const errors: Partial<Record<keyof TemplateFormValues, string>> = {};
    if (!formValues.name.trim()) {
      errors.name = '请输入模板名称';
    }
    if (!formValues.code.trim()) {
      errors.code = '请输入模板编码';
    } else if (!/^[a-zA-Z][a-zA-Z0-9_-]{1,49}$/.test(formValues.code.trim())) {
      errors.code = '编码以字母开头，仅含字母、数字、下划线或短横线';
    }
    if (!formValues.width || formValues.width < 20 || formValues.width > 1000) {
      errors.width = '宽度需在 20~1000mm 之间';
    }
    if (!formValues.height || formValues.height < 20 || formValues.height > 1000) {
      errors.height = '高度需在 20~1000mm 之间';
    }

    if (Object.keys(errors).length > 0) {
      setFormErrors(errors);
      return;
    }

    setFormErrors({});
    await saveMutation.mutateAsync(formValues);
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
    const blob = new Blob([formatted], {
      type: 'application/json;charset=utf-8',
    });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${record.code}.json`;
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    URL.revokeObjectURL(url);
    toast.success(`已导出模板 ${record.code}.json`);
  };

  const handleCopyCode = async (code: string) => {
    try {
      await navigator.clipboard?.writeText(code);
      toast.success(`已复制模板编码 ${code}`);
    } catch {
      toast.info(`模板编码：${code}`);
    }
  };

  const handleCreateFromImport = async () => {
    const code = importCode.trim();
    const name = importName.trim();
    if (!code || !name) {
      toast.warning('请输入模板编码和名称');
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
        templateType: 'Document',
        requiredFields: [],
        paperType,
        width,
        height,
        orientation,
        templateJson: JSON.stringify(normalized),
        status: 1,
      });

      toast.success('模板 JSON 导入并创建成功');
      setImportModalOpen(false);
      setImportText('');
      setImportCode('');
      setImportName('');
      await queryClient.invalidateQueries({ queryKey: ['print-templates'] });
    } catch {
      toast.error('模板 JSON 格式无效');
    }
  };

  const handleSearch = () => {
    setPage(1);
    setAppliedKeyword(draftKeyword.trim());
    setAppliedStatus(draftStatus === '' ? undefined : Number(draftStatus));
  };

  const handleResetSearch = () => {
    setDraftKeyword('');
    setDraftStatus('');
    setAppliedKeyword('');
    setAppliedStatus(undefined);
    setPage(1);
  };

  const columns = useMemo<ColumnDef<PrintTemplateDto>[]>(
    () => [
      {
        accessorKey: 'name',
        header: '模板名称',
        cell: ({ row }) => (
          <span className="font-medium text-foreground">{row.original.name}</span>
        ),
      },
      {
        accessorKey: 'code',
        header: '模板编码',
        size: 180,
        cell: ({ row }) => (
          <div className="inline-flex items-center gap-1.5">
            <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
              {row.original.code}
            </code>
            <button
              type="button"
              aria-label={`复制编码 ${row.original.code}`}
              onClick={() => void handleCopyCode(row.original.code)}
              className="rounded p-1 text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
            >
              <Copy className="h-3 w-3" />
            </button>
          </div>
        ),
      },
      {
        accessorKey: 'templateType',
        header: '模板类型',
        size: 130,
        cell: ({ row }) => {
          const tplType = row.original.templateType;
          return (
            <Badge variant={isLabelTemplateType(tplType) ? 'indigo' : 'outline'}>
              {getPrintTemplateTypeLabel(tplType)}
            </Badge>
          );
        },
      },
      {
        accessorKey: 'paperType',
        header: '纸张规格',
        size: 200,
        cell: ({ row }) => {
          const record = row.original;
          return (
            <div className="flex items-center gap-1.5 text-xs">
              <Badge variant="outline">{record.paperType || 'A4'}</Badge>
              <span className="text-muted-foreground tabular-nums">
                {record.width}×{record.height}mm (
                {record.orientation === 'landscape' ? '横向' : '纵向'})
              </span>
            </div>
          );
        },
      },
      {
        accessorKey: 'lowCodeFormName',
        header: '关联表单',
        size: 160,
        cell: ({ row }) =>
          row.original.lowCodeFormName ? (
            <Badge variant="info">{row.original.lowCodeFormName}</Badge>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 96,
        cell: ({ row }) =>
          row.original.status === 1 ? (
            <Badge variant="success">启用</Badge>
          ) : (
            <Badge variant="secondary">禁用</Badge>
          ),
      },
      {
        accessorKey: 'updatedAt',
        header: '更新时间',
        size: 175,
        cell: ({ row }) => (
          <span className="text-xs text-muted-foreground tabular-nums">
            {formatDateTime(row.original.updatedAt || row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        size: 290,
        enableHiding: false,
        cell: ({ row }) => {
          const record = row.original;
          return (
            <div className="flex items-center gap-1">
              <Auth code="print:template:update">
                <Button
                  variant="ghost"
                  size="sm"
                  className="h-7 px-2 text-xs text-primary hover:text-primary"
                  onClick={() => void openDesignerDrawer(record)}
                >
                  <Paintbrush className="h-3.5 w-3.5" />
                  设计
                </Button>
              </Auth>
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => void openPreview(record)}
              >
                <Eye className="h-3.5 w-3.5" />
                预览
              </Button>
              <Auth code="print:template:update">
                <Button
                  variant="ghost"
                  size="sm"
                  className="h-7 px-2 text-xs"
                  onClick={() => void openEditModal(record)}
                >
                  <Pencil className="h-3.5 w-3.5" />
                  编辑
                </Button>
              </Auth>
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => handleExportRowJson(record)}
              >
                <Download className="h-3.5 w-3.5" />
                导出
              </Button>
              <Auth code="print:template:delete">
                <Button
                  variant="ghost"
                  size="sm"
                  className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                  onClick={() => setDeletingTemplate(record)}
                >
                  <Trash2 className="h-3.5 w-3.5" />
                  删除
                </Button>
              </Auth>
            </div>
          );
        },
      },
    ],
    [],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="打印模板管理"
        subtitle="设计可视化套打模板，绑定低代码表单字段并支持批量预览与 PDF 导出"
        actions={
          <>
            <Auth code="print:template:create">
              <Button
                variant="outline"
                onClick={() => setImportModalOpen(true)}
              >
                <Upload className="h-4 w-4" />
                导入 JSON
              </Button>
            </Auth>
            <Auth code="print:template:create">
              <Button onClick={openCreateModal}>
                <Plus className="h-4 w-4" />
                新增模板
              </Button>
            </Auth>
          </>
        }
      />

      <DataTable<PrintTemplateDto>
        data={templatesQuery.data?.items ?? []}
        columns={columns}
        loading={templatesQuery.isLoading || templatesQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={templatesQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextPageSize) => {
          setPage(nextPage);
          setPageSize(nextPageSize);
        }}
        searchSlot={
          <>
            <Input
              aria-label="模板关键字"
              placeholder="搜索模板名称或编码..."
              value={draftKeyword}
              onChange={(e) => setDraftKeyword(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleSearch();
                }
              }}
              className="h-8 w-56 text-xs"
            />
            <SimpleSelect
              aria-label="模板状态筛选"
              className="h-8 w-32 text-xs"
              value={draftStatus}
              onValueChange={setDraftStatus}
              allowClear
              clearLabel="全部状态"
              options={[
                { label: '启用', value: '1' },
                { label: '禁用', value: '0' },
              ]}
            />
            <Button size="sm" variant="secondary" onClick={handleSearch}>
              <Search className="h-3.5 w-3.5" />
              查询
            </Button>
            <Button size="sm" variant="ghost" onClick={handleResetSearch}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </>
        }
      />

      {/* Create / Edit Dialog */}
      <Dialog
        open={modalOpen}
        onOpenChange={(next) => {
          setModalOpen(next);
          if (!next) {
            setEditingTemplate(null);
            setFormErrors({});
          }
        }}
      >
        <DialogContent className="max-h-[90vh] w-[95vw] max-w-2xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle>
              {editingTemplate ? '编辑打印模板' : '新增打印模板'}
            </DialogTitle>
            <DialogDescription>
              配置纸张规格与关联低代码表单字段，保存后可进入可视化设计器排版。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="tpl-name">
                  模板名称 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="tpl-name"
                  placeholder="例如：采购订单打印模板"
                  value={formValues.name}
                  onChange={(e) =>
                    setFormValues((prev) => ({ ...prev, name: e.target.value }))
                  }
                />
                {formErrors.name ? (
                  <p className="text-xs text-destructive">{formErrors.name}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-code">
                  模板编码 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="tpl-code"
                  placeholder="例如：purchase_order_print"
                  disabled={Boolean(editingTemplate)}
                  value={formValues.code}
                  onChange={(e) =>
                    setFormValues((prev) => ({ ...prev, code: e.target.value }))
                  }
                />
                {formErrors.code ? (
                  <p className="text-xs text-destructive">{formErrors.code}</p>
                ) : null}
              </div>
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="tpl-type">模板类型</Label>
                <SimpleSelect
                  id="tpl-type"
                  aria-label="模板类型"
                  value={formValues.templateType}
                  onValueChange={(val) =>
                    setFormValues((prev) => ({
                      ...prev,
                      templateType: normalizePrintTemplateType(val),
                    }))
                  }
                  options={PRINT_TEMPLATE_TYPE_OPTIONS}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-lowcode-form">
                  关联低代码表单（自动同步字段）
                </Label>
                <SimpleSelect
                  id="tpl-lowcode-form"
                  aria-label="关联低代码表单（自动同步字段）"
                  allowClear
                  clearLabel="不关联表单"
                  disabled={formsQuery.isLoading || loadingFormFields}
                  placeholder="可选：绑定已发布的低代码表单"
                  value={formValues.lowCodeFormId ?? ''}
                  onValueChange={(val) => void handleFormSelectChange(val)}
                  options={selectableForms.map((item) => ({
                    label: `${item.name} (${item.code})`,
                    value: item.id,
                  }))}
                />
              </div>
            </div>

            {isLabelTemplateType(formValues.templateType) ? (
              <Alert variant="info" data-testid="template-label-paper-notice">
                <Lock className="h-4 w-4" />
                <AlertDescription>{LABEL_PAPER_LOCKED_NOTICE}</AlertDescription>
              </Alert>
            ) : null}

            <div className="grid grid-cols-2 gap-3 sm:grid-cols-5">
              <div className="space-y-1.5">
                <Label htmlFor="tpl-paper">纸张类型</Label>
                <SimpleSelect
                  id="tpl-paper"
                  aria-label="纸张类型"
                  value={formValues.paperType}
                  onValueChange={(nextPaper) => {
                    const paper = (
                      nextPaper === 'A5' || nextPaper === 'Custom'
                        ? nextPaper
                        : 'A4'
                    ) as PrintPaperType;
                    const size = computeSize(
                      paper,
                      formValues.orientation,
                      formValues.width,
                      formValues.height,
                    );
                    setFormValues((prev) => ({
                      ...prev,
                      paperType: paper,
                      ...size,
                    }));
                  }}
                  options={[
                    { label: 'A4', value: 'A4' },
                    { label: 'A5', value: 'A5' },
                    { label: '自定义', value: 'Custom' },
                  ]}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-orientation">方向</Label>
                <SimpleSelect
                  id="tpl-orientation"
                  aria-label="方向"
                  value={formValues.orientation}
                  onValueChange={(nextOrientation) => {
                    const orientation = (
                      nextOrientation === 'landscape' ? 'landscape' : 'portrait'
                    ) as PrintOrientation;
                    const size = computeSize(
                      formValues.paperType,
                      orientation,
                      formValues.width,
                      formValues.height,
                    );
                    setFormValues((prev) => ({
                      ...prev,
                      orientation,
                      ...size,
                    }));
                  }}
                  options={[
                    { label: '纵向', value: 'portrait' },
                    { label: '横向', value: 'landscape' },
                  ]}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-width">宽 (mm)</Label>
                <Input
                  id="tpl-width"
                  type="number"
                  min={20}
                  max={1000}
                  value={formValues.width}
                  onChange={(e) =>
                    setFormValues((prev) => ({
                      ...prev,
                      width: Number(e.target.value) || 0,
                    }))
                  }
                />
                {formErrors.width ? (
                  <p className="text-xs text-destructive">{formErrors.width}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-height">高 (mm)</Label>
                <Input
                  id="tpl-height"
                  type="number"
                  min={20}
                  max={1000}
                  value={formValues.height}
                  onChange={(e) =>
                    setFormValues((prev) => ({
                      ...prev,
                      height: Number(e.target.value) || 0,
                    }))
                  }
                />
                {formErrors.height ? (
                  <p className="text-xs text-destructive">{formErrors.height}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tpl-status">状态</Label>
                <SimpleSelect
                  id="tpl-status"
                  aria-label="模板状态"
                  value={String(formValues.status)}
                  onValueChange={(val) =>
                    setFormValues((prev) => ({
                      ...prev,
                      status: Number(val),
                    }))
                  }
                  options={[
                    { label: '启用', value: '1' },
                    { label: '禁用', value: '0' },
                  ]}
                />
              </div>
            </div>

            <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-3">
              <div className="flex items-center justify-between gap-2">
                <Label>必填字段（缺失时阻断渲染与打印）</Label>
                <span className="text-xs text-muted-foreground">
                  已选 {formValues.requiredFields.length} 项
                </span>
              </div>

              {candidateFields.length > 0 ? (
                <div className="flex flex-wrap gap-x-4 gap-y-2">
                  {candidateFields.map((field) => {
                    const checked = formValues.requiredFields.includes(
                      field.field,
                    );
                    const checkboxId = `tpl-req-${field.field}`;
                    return (
                      <label
                        key={field.field}
                        htmlFor={checkboxId}
                        className="flex cursor-pointer items-center gap-1.5 text-xs"
                      >
                        <Checkbox
                          id={checkboxId}
                          checked={checked}
                          onCheckedChange={(next) =>
                            toggleFormRequiredField(field.field, next === true)
                          }
                        />
                        <span>{field.text}</span>
                        <code className="rounded bg-muted px-1 text-[10px] text-muted-foreground">
                          {field.field}
                        </code>
                      </label>
                    );
                  })}
                </div>
              ) : null}

              <div className="flex items-center gap-2">
                <Input
                  aria-label="手工添加必填字段"
                  placeholder="手工输入字段编码，如 barcode_no"
                  value={customRequiredInput}
                  onChange={(e) => setCustomRequiredInput(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      e.preventDefault();
                      handleAddCustomRequiredField();
                    }
                  }}
                  className="h-8 text-xs"
                />
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  aria-label="添加必填字段"
                  onClick={handleAddCustomRequiredField}
                >
                  <Plus className="h-3.5 w-3.5" />
                  添加
                </Button>
              </div>

              {formValues.requiredFields.length > 0 ? (
                <div className="flex flex-wrap gap-1.5 pt-1">
                  {formValues.requiredFields.map((code) => (
                    <Badge
                      key={code}
                      variant="secondary"
                      className="gap-1 font-mono text-xs"
                    >
                      <span>{code}</span>
                      <button
                        type="button"
                        aria-label={`移除必填字段 ${code}`}
                        onClick={() => toggleFormRequiredField(code, false)}
                        className="cursor-pointer rounded-full hover:text-destructive"
                      >
                        <X className="h-3 w-3" />
                      </button>
                    </Badge>
                  ))}
                </div>
              ) : null}
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="tpl-fields-json">可选字段清单 (FieldsJson)</Label>
              <Textarea
                id="tpl-fields-json"
                rows={4}
                value={formValues.fieldsJson}
                onChange={(e) =>
                  setFormValues((prev) => ({
                    ...prev,
                    fieldsJson: e.target.value,
                  }))
                }
                placeholder='{"mainFields":[{"field":"order_no","text":"采购单号"}],"detailTables":[]}'
                className="font-mono text-xs"
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="tpl-sample-json">示例数据 (SampleDataJson)</Label>
              <Textarea
                id="tpl-sample-json"
                rows={4}
                value={formValues.sampleDataJson}
                onChange={(e) =>
                  setFormValues((prev) => ({
                    ...prev,
                    sampleDataJson: e.target.value,
                  }))
                }
                placeholder='{"order_no":"PO-2026-001","items":[]}'
                className="font-mono text-xs"
              />
            </div>
          </div>

          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => {
                setModalOpen(false);
                setEditingTemplate(null);
              }}
            >
              取消
            </Button>
            <Button
              disabled={saveMutation.isPending}
              onClick={() => void handleSubmitForm()}
            >
              {saveMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确定
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Import Template JSON Dialog */}
      <Dialog open={importModalOpen} onOpenChange={setImportModalOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>从 JSON 导入打印模板</DialogTitle>
            <DialogDescription>
              填写模板基础信息并粘贴导出的 hiprint JSON，自动识别纸张规格。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3">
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
            <Textarea
              rows={8}
              placeholder='粘贴模板 JSON，例如 {"panels":[...]}'
              value={importText}
              onChange={(e) => setImportText(e.target.value)}
              className="font-mono text-xs"
            />
          </div>

          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => setImportModalOpen(false)}
            >
              取消
            </Button>
            <Button onClick={() => void handleCreateFromImport()}>
              创建模板
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Full-screen Design Sheet */}
      <Sheet
        open={designerOpen}
        onOpenChange={(next) => {
          setDesignerOpen(next);
          if (!next) {
            setDesigningTemplate(null);
            setDesigningFormFields(null);
          }
        }}
      >
        <SheetContent
          side="right"
          className="flex h-screen w-screen max-w-none flex-col gap-0 p-0 sm:max-w-none"
        >
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>
              {designingTemplate
                ? `设计打印模板：${designingTemplate.name} (${designingTemplate.code})`
                : '打印模板设计'}
            </SheetTitle>
            <SheetDescription className="sr-only">
              可视化拖拽设计打印模板与字段绑定
            </SheetDescription>
          </SheetHeader>
          <div className="flex-1 overflow-auto p-4">
            {designingTemplate ? (
              <PrintDesigner
                key={designingTemplate.id}
                template={designingTemplate}
                formFields={designingFormFields}
                saving={designerSaveMutation.isPending}
                onSave={async (payload) => {
                  await designerSaveMutation.mutateAsync(payload);
                }}
              />
            ) : null}
          </div>
        </SheetContent>
      </Sheet>

      {/* Delete Confirmation */}
      <ConfirmDialog
        open={Boolean(deletingTemplate)}
        onOpenChange={(next) => {
          if (!next) {
            setDeletingTemplate(null);
          }
        }}
        title="确认删除打印模板"
        description={
          deletingTemplate
            ? `确认删除打印模板“${deletingTemplate.name}”吗？`
            : undefined
        }
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deletingTemplate) {
            await deleteMutation.mutateAsync(deletingTemplate.id);
          }
        }}
      />

      {/* Preview Dialog */}
      <PrintPreviewModal
        open={previewOpen}
        template={previewTemplate}
        data={previewData}
        onClose={() => {
          setPreviewOpen(false);
          setPreviewTemplate(null);
        }}
      />
    </div>
  );
}
