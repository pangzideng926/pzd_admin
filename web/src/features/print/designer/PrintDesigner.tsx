import {
  useCallback,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  type ComponentType,
} from 'react';
import {
  AlertCircle,
  AlignLeft,
  Barcode,
  Download,
  Eye,
  Image as ImageIcon,
  Loader2,
  Lock,
  Minus,
  Plus,
  QrCode,
  Save,
  SeparatorVertical,
  Square,
  Table2,
  Type,
  Upload,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import { Separator } from '@/components/ui/separator';
import { Textarea } from '@/components/ui/textarea';
import {
  cleanupHiprintGlobalDom,
  createDefaultHiprintTemplate,
  loadHiprint,
  parseTemplateJson,
  type HiprintPrintElementJson,
  type HiprintTemplateInstance,
  type HiprintTemplateJson,
} from '../hiprintLoader';
import {
  buildSampleDataFromFields,
  flattenHiprintFields,
  parseFieldsConfig,
} from '../printDataBuilder';
import { PrintPreviewModal } from '../preview/PrintPreviewModal';
import {
  isLabelTemplateType,
  LABEL_PAPER_LOCKED_NOTICE,
  normalizePrintTemplateType,
  PAPER_PRESETS,
  PRINT_TEMPLATE_TYPE_OPTIONS,
  type PrintDataRecord,
  type PrintDetailTableField,
  type PrintFieldItem,
  type PrintFormFieldsDto,
  type PrintOrientation,
  type PrintPaperType,
  type PrintTemplateDto,
  type PrintTemplateType,
} from '../types';

export interface PrintDesignerSavePayload {
  templateJson: string;
  sampleDataJson: string;
  fieldsJson: string;
  paperType: PrintPaperType;
  width: number;
  height: number;
  orientation: PrintOrientation;
  templateType: PrintTemplateType;
  requiredFields: string[];
}

export interface PrintDesignerProps {
  template?: PrintTemplateDto | null;
  formFields?: PrintFormFieldsDto | null;
  saving?: boolean;
  onSave?: (payload: PrintDesignerSavePayload) => void | Promise<void>;
  onPreview?: (
    payload: PrintDesignerSavePayload & { sampleData: PrintDataRecord },
  ) => void;
}

interface PaletteElementItem {
  tid: string;
  label: string;
  type: string;
  icon: ComponentType<{ className?: string }>;
}

const BASIC_PALETTE_ELEMENTS: PaletteElementItem[] = [
  { tid: 'defaultModule.text', label: '文本', type: 'text', icon: Type },
  { tid: 'defaultModule.longText', label: '长文本', type: 'longText', icon: AlignLeft },
  { tid: 'defaultModule.image', label: '图片', type: 'image', icon: ImageIcon },
  { tid: 'defaultModule.barcode', label: '条形码', type: 'barcode', icon: Barcode },
  { tid: 'defaultModule.qrcode', label: '二维码', type: 'qrcode', icon: QrCode },
  { tid: 'defaultModule.table', label: '表格', type: 'table', icon: Table2 },
  { tid: 'defaultModule.hline', label: '横线', type: 'hline', icon: Minus },
  { tid: 'defaultModule.vline', label: '竖线', type: 'vline', icon: SeparatorVertical },
  { tid: 'defaultModule.rect', label: '矩形', type: 'rect', icon: Square },
];

const ZOOM_PRESETS = [0.5, 0.75, 1, 1.25, 1.5];

function resolvePaperSize(
  paperType: PrintPaperType,
  orientation: PrintOrientation,
  currentWidth: number,
  currentHeight: number,
): { width: number; height: number } {
  if (paperType === 'Custom') {
    return orientation === 'landscape' && currentWidth < currentHeight
      ? { width: currentHeight, height: currentWidth }
      : orientation === 'portrait' && currentWidth > currentHeight
        ? { width: currentHeight, height: currentWidth }
        : { width: currentWidth, height: currentHeight };
  }
  const preset = PAPER_PRESETS[paperType];
  return orientation === 'landscape'
    ? { width: preset.height, height: preset.width }
    : { width: preset.width, height: preset.height };
}

function normalizePaperType(raw?: string | null): PrintPaperType {
  if (raw === 'A4' || raw === 'A5' || raw === 'Custom') {
    return raw;
  }
  return 'A4';
}

function normalizeOrientation(raw?: string | null): PrintOrientation {
  return raw === 'landscape' ? 'landscape' : 'portrait';
}

function createBasicElementConfig(
  item: PaletteElementItem,
  offsetIndex: number,
): HiprintPrintElementJson {
  const top = 24 + (offsetIndex % 6) * 28;
  const left = 24 + (offsetIndex % 3) * 32;

  switch (item.type) {
    case 'longText':
      return {
        options: { left, top, width: 200, height: 48, title: '长文本内容' },
        printElementType: { type: 'longText', title: '长文本' },
      };
    case 'image':
      return {
        options: { left, top, width: 80, height: 80, src: '' },
        printElementType: { type: 'image', title: '图片' },
      };
    case 'barcode':
      return {
        options: {
          left,
          top,
          width: 140,
          height: 40,
          title: '1234567890',
          textType: 'barcode',
        },
        printElementType: { type: 'text', title: '条形码' },
      };
    case 'qrcode':
      return {
        options: {
          left,
          top,
          width: 60,
          height: 60,
          title: 'https://pzd.admin',
          textType: 'qrcode',
        },
        printElementType: { type: 'text', title: '二维码' },
      };
    case 'table':
      return {
        options: {
          left,
          top,
          width: 500,
          height: 90,
          field: 'items',
          tableHeaderRepeat: 'each',
          tableBorder: 'border',
        },
        printElementType: {
          type: 'table',
          title: '表格',
          columns: [
            [
              { title: '名称', field: 'name', width: 180, align: 'left' },
              { title: '数量', field: 'qty', width: 100, align: 'right' },
              { title: '单价', field: 'price', width: 120, align: 'right' },
            ],
          ],
        },
      };
    case 'hline':
      return {
        options: { left, top, width: 220, height: 9 },
        printElementType: { type: 'hline', title: '横线' },
      };
    case 'vline':
      return {
        options: { left, top, width: 9, height: 100 },
        printElementType: { type: 'vline', title: '竖线' },
      };
    case 'rect':
      return {
        options: { left, top, width: 120, height: 60 },
        printElementType: { type: 'rect', title: '矩形' },
      };
    default:
      return {
        options: { left, top, width: 140, height: 24, title: '文本' },
        printElementType: { type: 'text', title: '文本' },
      };
  }
}

export function PrintDesigner({
  template,
  formFields,
  saving = false,
  onSave,
  onPreview,
}: PrintDesignerProps) {
  const reactId = useId().replace(/:/g, '');
  const settingContainerId = `hiprint-setting-${reactId}`;

  const paletteRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLDivElement | null>(null);
  const settingRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const templateInstanceRef = useRef<HiprintTemplateInstance | null>(null);

  const initialPaperType = normalizePaperType(template?.paperType);
  const initialOrientation = normalizeOrientation(template?.orientation);
  const initialSize = resolvePaperSize(
    initialPaperType,
    initialOrientation,
    template?.width || PAPER_PRESETS.A4.width,
    template?.height || PAPER_PRESETS.A4.height,
  );

  const [paperType, setPaperType] = useState<PrintPaperType>(initialPaperType);
  const [orientation, setOrientation] =
    useState<PrintOrientation>(initialOrientation);
  const [paperWidth, setPaperWidth] = useState<number>(initialSize.width);
  const [paperHeight, setPaperHeight] = useState<number>(initialSize.height);
  const [templateType, setTemplateType] = useState<PrintTemplateType>(() =>
    normalizePrintTemplateType(template?.templateType),
  );
  const [zoom, setZoom] = useState<number>(1);
  const [loading, setLoading] = useState<boolean>(true);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [importModalOpen, setImportModalOpen] = useState(false);
  const [importJsonText, setImportJsonText] = useState('');

  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewTemplateJson, setPreviewTemplateJson] = useState('');
  const [previewSampleData, setPreviewSampleData] = useState<PrintDataRecord>(
    {},
  );

  const fieldsConfig = useMemo(
    () => parseFieldsConfig(template?.fieldsJson, formFields),
    [template?.fieldsJson, formFields],
  );

  const [requiredFields, setRequiredFields] = useState<string[]>(() => {
    const initialSet = new Set<string>();
    for (const code of template?.requiredFields ?? []) {
      const trimmed = code.trim();
      if (trimmed) {
        initialSet.add(trimmed);
      }
    }
    const parsedInitialFields = parseFieldsConfig(
      template?.fieldsJson,
      formFields,
    );
    for (const item of parsedInitialFields.mainFields) {
      if (item.required) {
        initialSet.add(item.field);
      }
    }
    return Array.from(initialSet);
  });
  const [customRequiredCode, setCustomRequiredCode] = useState('');

  const requiredFieldSet = useMemo(
    () => new Set(requiredFields),
    [requiredFields],
  );

  const toggleRequiredField = (fieldCode: string, checked: boolean) => {
    const code = fieldCode.trim();
    if (!code) {
      return;
    }
    setRequiredFields((prev) => {
      if (checked) {
        return prev.includes(code) ? prev : [...prev, code];
      }
      return prev.filter((item) => item !== code);
    });
  };

  const handleAddCustomRequiredField = () => {
    const code = customRequiredCode.trim();
    if (!code) {
      return;
    }
    toggleRequiredField(code, true);
    setCustomRequiredCode('');
  };

  const hiprintFields = useMemo(
    () => flattenHiprintFields(fieldsConfig),
    [fieldsConfig],
  );

  const sampleDataJsonRaw = template?.sampleDataJson;
  const resolvedSampleData = useMemo((): PrintDataRecord => {
    if (sampleDataJsonRaw) {
      try {
        const parsed = JSON.parse(sampleDataJsonRaw);
        if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
          return parsed as PrintDataRecord;
        }
      } catch {
        // Fallback to generated sample
      }
    }
    return buildSampleDataFromFields(fieldsConfig, formFields);
  }, [sampleDataJsonRaw, fieldsConfig, formFields]);

  const zoomOptions = useMemo(() => {
    const values = new Set<number>(ZOOM_PRESETS);
    values.add(zoom);
    return Array.from(values)
      .sort((a, b) => a - b)
      .map((val) => ({
        label: `${Math.round(val * 100)}%`,
        value: String(val),
      }));
  }, [zoom]);

  useEffect(() => {
    let cancelled = false;
    const canvasEl = canvasRef.current;
    const settingEl = settingRef.current;
    const paletteEl = paletteRef.current;

    const mountDesigner = async () => {
      setLoading(true);
      setLoadError(null);
      try {
        const { hiprint, $ } = await loadHiprint();
        if (cancelled) {
          return;
        }

        const initialTplJson = parseTemplateJson(
          template?.templateJson,
          initialPaperType,
          initialSize.width,
          initialSize.height,
        );

        const instance = new hiprint.PrintTemplate({
          template: initialTplJson,
          settingContainer: `#${settingContainerId}`,
        });
        templateInstanceRef.current = instance;

        if (
          hiprintFields.length > 0 &&
          typeof instance.setFields === 'function'
        ) {
          instance.setFields(hiprintFields);
        }

        if (canvasEl) {
          canvasEl.innerHTML = '';
          instance.design(canvasEl);
        }

        if (paletteEl) {
          const draggableEls = $(
            paletteEl.querySelectorAll('.ep-draggable-item'),
          );
          hiprint.PrintElementTypeManager.buildByHtml(draggableEls);
        }
      } catch (err) {
        if (!cancelled) {
          setLoadError(
            err instanceof Error ? err.message : '初始化打印设计器失败',
          );
        }
      } finally {
        if (!cancelled) {
          setLoading(false);
        }
      }
    };

    void mountDesigner();

    return () => {
      cancelled = true;
      try {
        templateInstanceRef.current?.clear?.();
      } catch {
        // Ignore cleanup errors
      }
      templateInstanceRef.current = null;
      if (canvasEl) {
        canvasEl.innerHTML = '';
      }
      if (settingEl) {
        settingEl.innerHTML = '';
      }
      cleanupHiprintGlobalDom();
    };
    // Mount per template identity; paper/fields updates are synced via instance methods below
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [template?.id, template?.templateJson, settingContainerId]);

  useEffect(() => {
    const instance = templateInstanceRef.current;
    if (instance && typeof instance.setFields === 'function') {
      instance.setFields(hiprintFields);
    }
  }, [hiprintFields]);

  const applyPaperDimensions = useCallback(
    (
      nextType: PrintPaperType,
      nextOrientation: PrintOrientation,
      w: number,
      h: number,
    ) => {
      const instance = templateInstanceRef.current;
      if (!instance) {
        return;
      }
      try {
        if (nextType !== 'Custom' && nextOrientation === 'portrait') {
          instance.setPaper(nextType);
        } else {
          instance.setPaper(w, h);
        }
      } catch {
        // Ignore if paper resize not ready in non-DOM test
      }
    },
    [],
  );

  const handlePaperTypeChange = (nextType: PrintPaperType) => {
    const nextSize = resolvePaperSize(
      nextType,
      orientation,
      paperWidth,
      paperHeight,
    );
    setPaperType(nextType);
    setPaperWidth(nextSize.width);
    setPaperHeight(nextSize.height);
    applyPaperDimensions(nextType, orientation, nextSize.width, nextSize.height);
  };

  const handleOrientationChange = (nextOrientation: PrintOrientation) => {
    const nextSize = resolvePaperSize(
      paperType,
      nextOrientation,
      paperWidth,
      paperHeight,
    );
    setOrientation(nextOrientation);
    setPaperWidth(nextSize.width);
    setPaperHeight(nextSize.height);
    applyPaperDimensions(
      paperType,
      nextOrientation,
      nextSize.width,
      nextSize.height,
    );
  };

  const handleCustomSizeChange = (nextW: number, nextH: number) => {
    const w = Math.min(1000, Math.max(20, Math.round(nextW)));
    const h = Math.min(1000, Math.max(20, Math.round(nextH)));
    setPaperType('Custom');
    setPaperWidth(w);
    setPaperHeight(h);
    applyPaperDimensions('Custom', orientation, w, h);
  };

  const handleZoomChange = (nextZoom: number) => {
    const clamped = Math.min(2, Math.max(0.25, Number(nextZoom.toFixed(2))));
    setZoom(clamped);
    try {
      templateInstanceRef.current?.zoom(clamped);
    } catch {
      // Ignore zoom error
    }
  };

  const appendElementToCanvas = (element: HiprintPrintElementJson) => {
    const instance = templateInstanceRef.current;
    if (!instance) {
      return;
    }
    const current = instance.getJson();
    const panels = current?.panels?.length
      ? current.panels
      : createDefaultHiprintTemplate(paperType, paperWidth, paperHeight).panels;
    const firstPanel = panels[0];
    const nextJson: HiprintTemplateJson = {
      panels: [
        {
          ...firstPanel,
          printElements: [...(firstPanel.printElements ?? []), element],
        },
        ...panels.slice(1),
      ],
    };
    instance.update(nextJson);
  };

  const handleAddBasicElement = (item: PaletteElementItem) => {
    const current = templateInstanceRef.current?.getJson();
    const existingCount = current?.panels?.[0]?.printElements?.length ?? 0;
    appendElementToCanvas(createBasicElementConfig(item, existingCount));
  };

  const handleAddMainField = (field: PrintFieldItem) => {
    const current = templateInstanceRef.current?.getJson();
    const existingCount = current?.panels?.[0]?.printElements?.length ?? 0;
    const top = 28 + (existingCount % 8) * 26;
    const left = 24 + Math.floor(existingCount / 8) * 160;
    const sampleVal = resolvedSampleData[field.field];

    appendElementToCanvas({
      options: {
        left,
        top,
        width: 150,
        height: 22,
        field: field.field,
        title: field.text,
        testData:
          sampleVal !== undefined && sampleVal !== null
            ? String(sampleVal)
            : field.text,
      },
      printElementType: {
        type: field.dataType === 'text' ? 'longText' : 'text',
        title: field.text,
      },
    });
  };

  const handleAddDetailTable = (table: PrintDetailTableField) => {
    const current = templateInstanceRef.current?.getJson();
    const existingCount = current?.panels?.[0]?.printElements?.length ?? 0;
    const top = 120 + (existingCount % 3) * 40;
    const columns = table.columns.map((col) => ({
      title: col.text,
      field: col.field,
      width: col.dataType === 'int' || col.dataType === 'decimal' ? 80 : 120,
      align:
        col.dataType === 'int' || col.dataType === 'decimal' ? 'right' : 'left',
    }));

    const totalWidth = Math.min(
      540,
      Math.max(
        240,
        columns.reduce((sum, c) => sum + c.width, 0),
      ),
    );

    appendElementToCanvas({
      options: {
        left: 20,
        top,
        width: totalWidth,
        height: 96,
        field: table.code,
        tableHeaderRepeat: 'each',
        tableBorder: 'border',
      },
      printElementType: {
        type: 'table',
        title: table.name,
        columns: [columns],
      },
    });
  };

  const collectSavePayload = (): PrintDesignerSavePayload => {
    const rawJson = templateInstanceRef.current?.getJson();
    const templateJsonObj =
      rawJson && Array.isArray(rawJson.panels) && rawJson.panels.length > 0
        ? rawJson
        : parseTemplateJson(
            template?.templateJson,
            paperType,
            paperWidth,
            paperHeight,
          );

    const syncedFieldsConfig = {
      ...fieldsConfig,
      mainFields: fieldsConfig.mainFields.map((item) => ({
        ...item,
        ...(requiredFieldSet.has(item.field) ? { required: true } : { required: false }),
      })),
    };
    const fieldsJsonStr = JSON.stringify(syncedFieldsConfig);
    const sampleDataJsonStr = JSON.stringify(resolvedSampleData, null, 2);

    return {
      templateJson: JSON.stringify(templateJsonObj),
      sampleDataJson: sampleDataJsonStr,
      fieldsJson: fieldsJsonStr,
      paperType,
      width: paperWidth,
      height: paperHeight,
      orientation,
      templateType,
      requiredFields,
    };
  };

  const handleSave = async () => {
    const payload = collectSavePayload();
    await onSave?.(payload);
  };

  const handlePreview = () => {
    const payload = collectSavePayload();
    if (onPreview) {
      onPreview({ ...payload, sampleData: resolvedSampleData });
      return;
    }
    setPreviewTemplateJson(payload.templateJson);
    setPreviewSampleData(resolvedSampleData);
    setPreviewOpen(true);
  };

  const handleExportJson = () => {
    const payload = collectSavePayload();
    const formatted = JSON.stringify(JSON.parse(payload.templateJson), null, 2);
    const blob = new Blob([formatted], {
      type: 'application/json;charset=utf-8',
    });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${template?.code || 'print-template'}.json`;
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    URL.revokeObjectURL(url);
    toast.success('模板 JSON 已导出');
  };

  const applyImportedJson = (rawText: string) => {
    try {
      const parsed = JSON.parse(rawText) as Partial<HiprintTemplateJson>;
      if (
        !parsed ||
        !Array.isArray(parsed.panels) ||
        parsed.panels.length === 0
      ) {
        toast.error('模板 JSON 格式无效：缺少 panels 数组');
        return;
      }
      const normalized = parseTemplateJson(parsed as HiprintTemplateJson);
      templateInstanceRef.current?.update(normalized);
      const firstPanel = normalized.panels[0];
      if (firstPanel.width && firstPanel.height) {
        setPaperWidth(firstPanel.width);
        setPaperHeight(firstPanel.height);
        setPaperType(normalizePaperType(firstPanel.paperType));
        setOrientation(
          firstPanel.width > firstPanel.height ? 'landscape' : 'portrait',
        );
      }
      setImportModalOpen(false);
      setImportJsonText('');
      toast.success('模板 JSON 导入成功');
    } catch {
      toast.error('解析 JSON 失败，请检查内容格式');
    }
  };

  return (
    <div
      data-testid="print-designer"
      className="flex h-full flex-col gap-3"
    >
      {/* Studio Toolbar */}
      <Card>
        <CardContent className="flex flex-wrap items-center justify-between gap-3 px-4 py-3">
          <div className="flex flex-wrap items-center gap-2.5">
            <span className="text-xs font-medium text-muted-foreground">
              类型
            </span>
            <SimpleSelect
              aria-label="模板类型"
              className="h-8 w-32 text-xs"
              value={templateType}
              onValueChange={(val) =>
                setTemplateType(normalizePrintTemplateType(val))
              }
              options={PRINT_TEMPLATE_TYPE_OPTIONS}
            />

            <Separator orientation="vertical" className="hidden h-5 sm:block" />

            <span className="text-xs font-medium text-muted-foreground">
              纸张
            </span>
            <SimpleSelect
              aria-label="纸张规格"
              className="h-8 w-24 text-xs"
              value={paperType}
              onValueChange={(val) =>
                handlePaperTypeChange(normalizePaperType(val))
              }
              options={[
                { label: 'A4', value: 'A4' },
                { label: 'A5', value: 'A5' },
                { label: '自定义', value: 'Custom' },
              ]}
            />

            <Segmented<PrintOrientation>
              size="sm"
              value={orientation}
              onChange={handleOrientationChange}
              options={[
                { label: '纵向', value: 'portrait' },
                { label: '横向', value: 'landscape' },
              ]}
            />

            <div className="flex items-center gap-1.5 text-xs text-muted-foreground">
              <Input
                type="number"
                aria-label="纸张宽度"
                min={20}
                max={1000}
                value={paperWidth}
                disabled={paperType !== 'Custom'}
                onChange={(e) => {
                  const val = Number(e.target.value);
                  if (!Number.isNaN(val) && val > 0) {
                    handleCustomSizeChange(val, paperHeight);
                  }
                }}
                className="h-8 w-20 px-2 text-xs tabular-nums"
              />
              <span>×</span>
              <Input
                type="number"
                aria-label="纸张高度"
                min={20}
                max={1000}
                value={paperHeight}
                disabled={paperType !== 'Custom'}
                onChange={(e) => {
                  const val = Number(e.target.value);
                  if (!Number.isNaN(val) && val > 0) {
                    handleCustomSizeChange(paperWidth, val);
                  }
                }}
                className="h-8 w-20 px-2 text-xs tabular-nums"
              />
              <span>mm</span>
            </div>

            <Separator orientation="vertical" className="hidden h-5 sm:block" />

            <div className="flex items-center gap-1">
              <Button
                variant="outline"
                size="icon-sm"
                aria-label="缩小"
                onClick={() => handleZoomChange(zoom - 0.1)}
              >
                <ZoomOut className="h-3.5 w-3.5" />
              </Button>
              <SimpleSelect
                aria-label="缩放比例"
                className="h-8 w-[84px] text-xs tabular-nums"
                value={String(zoom)}
                onValueChange={(val) => handleZoomChange(Number(val) || 1)}
                options={zoomOptions}
              />
              <Button
                variant="outline"
                size="icon-sm"
                aria-label="放大"
                onClick={() => handleZoomChange(zoom + 0.1)}
              >
                <ZoomIn className="h-3.5 w-3.5" />
              </Button>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => setImportModalOpen(true)}
            >
              <Upload className="h-3.5 w-3.5" />
              导入 JSON
            </Button>
            <Button
              variant="outline"
              size="sm"
              onClick={handleExportJson}
            >
              <Download className="h-3.5 w-3.5" />
              导出 JSON
            </Button>
            <Button
              variant="outline"
              size="sm"
              onClick={handlePreview}
            >
              <Eye className="h-3.5 w-3.5" />
              预览
            </Button>
            <Button
              size="sm"
              disabled={saving}
              onClick={() => void handleSave()}
            >
              {saving ? (
                <Loader2 className="h-3.5 w-3.5 animate-spin" />
              ) : (
                <Save className="h-3.5 w-3.5" />
              )}
              保存
            </Button>
          </div>
        </CardContent>
      </Card>

      {isLabelTemplateType(templateType) ? (
        <Alert variant="info" data-testid="designer-label-paper-notice">
          <Lock className="h-4 w-4" />
          <AlertDescription>{LABEL_PAPER_LOCKED_NOTICE}</AlertDescription>
        </Alert>
      ) : null}

      {loadError ? (
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertDescription>{loadError}</AlertDescription>
        </Alert>
      ) : null}

      {/* Main 3-Column Studio Area */}
      <div className="grid min-h-[540px] flex-1 grid-cols-1 gap-3 lg:grid-cols-[260px_minmax(0,1fr)_300px]">
        {/* Left Palette */}
        <Card className="flex max-h-[74vh] flex-col overflow-hidden">
          <CardHeader className="border-b border-border px-4 py-3">
            <CardTitle className="text-sm">组件与字段</CardTitle>
          </CardHeader>
          <CardContent className="flex-1 overflow-y-auto p-3.5">
            <div ref={paletteRef} className="space-y-4">
              <div>
                <p className="mb-2 text-xs font-semibold text-muted-foreground">
                  基础元素
                </p>
                <div className="grid grid-cols-2 gap-2">
                  {BASIC_PALETTE_ELEMENTS.map((item) => {
                    const Icon = item.icon;
                    const tidAttr = { tid: item.tid } as Record<string, string>;
                    return (
                      <Button
                        key={item.tid}
                        variant="outline"
                        size="sm"
                        className="ep-draggable-item justify-start gap-1.5 px-2.5 font-normal"
                        {...tidAttr}
                        onClick={() => handleAddBasicElement(item)}
                      >
                        <Icon className="h-3.5 w-3.5 text-muted-foreground" />
                        <span>{item.label}</span>
                      </Button>
                    );
                  })}
                </div>
              </div>

              {fieldsConfig.mainFields.length > 0 ? (
                <>
                  <Separator />
                  <div>
                    <p className="mb-2 text-xs font-semibold text-muted-foreground">
                      主表字段
                    </p>
                    <div className="space-y-1.5">
                      {fieldsConfig.mainFields.map((field) => (
                        <div
                          key={field.field}
                          className="flex items-center gap-1.5"
                        >
                          <Checkbox
                            aria-label={`必填 ${field.field}`}
                            title="勾选设为打印必填字段"
                            checked={requiredFieldSet.has(field.field)}
                            onCheckedChange={(checked) =>
                              toggleRequiredField(field.field, checked === true)
                            }
                          />
                          <Button
                            variant="outline"
                            size="sm"
                            className="min-w-0 flex-1 justify-between px-2.5 font-normal"
                            onClick={() => handleAddMainField(field)}
                          >
                            <span className="truncate">{field.text}</span>
                            <Badge
                              variant="secondary"
                              className="ml-2 max-w-[100px] truncate font-mono text-[10px]"
                            >
                              {field.field}
                            </Badge>
                          </Button>
                        </div>
                      ))}
                    </div>
                  </div>
                </>
              ) : null}

              {fieldsConfig.detailTables.length > 0 ? (
                <>
                  <Separator />
                  <div>
                    <p className="mb-2 text-xs font-semibold text-muted-foreground">
                      明细子表
                    </p>
                    <div className="space-y-2">
                      {fieldsConfig.detailTables.map((table) => (
                        <div
                          key={table.code}
                          className="rounded-lg border border-border bg-muted/30 p-2.5 space-y-2"
                        >
                          <div className="flex items-center justify-between gap-2">
                            <span className="truncate text-xs font-medium text-foreground">
                              {table.name}
                            </span>
                            <Badge variant="info" className="font-mono text-[10px]">
                              {table.code}
                            </Badge>
                          </div>
                          <Button
                            variant="outline"
                            size="sm"
                            className="w-full border-dashed text-xs"
                            onClick={() => handleAddDetailTable(table)}
                          >
                            插入明细表格
                          </Button>
                        </div>
                      ))}
                    </div>
                  </div>
                </>
              ) : null}
              <Separator />
              <div className="space-y-2">
                <p className="text-xs font-semibold text-muted-foreground">
                  必填字段（打印阻断校验）
                </p>
                <div className="flex items-center gap-1.5">
                  <Input
                    aria-label="输入必填字段编码"
                    placeholder="手工输入字段编码"
                    value={customRequiredCode}
                    onChange={(e) => setCustomRequiredCode(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        e.preventDefault();
                        handleAddCustomRequiredField();
                      }
                    }}
                    className="h-7 text-xs"
                  />
                  <Button
                    type="button"
                    variant="outline"
                    size="icon-sm"
                    aria-label="添加必填字段"
                    onClick={handleAddCustomRequiredField}
                  >
                    <Plus className="h-3.5 w-3.5" />
                  </Button>
                </div>
                {requiredFields.length > 0 ? (
                  <div className="flex flex-wrap gap-1.5">
                    {requiredFields.map((code) => (
                      <Badge
                        key={code}
                        variant="secondary"
                        className="gap-1 font-mono text-[11px]"
                      >
                        <span>{code}</span>
                        <button
                          type="button"
                          aria-label={`移除必填 ${code}`}
                          onClick={() => toggleRequiredField(code, false)}
                          className="cursor-pointer rounded-full hover:text-destructive"
                        >
                          <X className="h-3 w-3" />
                        </button>
                      </Badge>
                    ))}
                  </div>
                ) : (
                  <p className="text-[11px] text-muted-foreground">
                    暂无必填字段，勾选上方字段或手工添加
                  </p>
                )}
              </div>
            </div>
          </CardContent>
        </Card>

        {/* Center Canvas */}
        <Card className="flex max-h-[74vh] flex-col overflow-hidden">
          <CardHeader className="flex-row items-center justify-between border-b border-border px-4 py-3">
            <CardTitle className="text-sm">画布设计区</CardTitle>
            <span className="text-xs text-muted-foreground tabular-nums">
              {paperType === 'Custom' ? '自定义' : paperType} · {paperWidth}×
              {paperHeight}mm · {Math.round(zoom * 100)}%
            </span>
          </CardHeader>
          <CardContent className="relative flex-1 overflow-auto bg-muted/40 p-5">
            {loading ? (
              <div className="absolute inset-0 z-10 flex items-center justify-center bg-background/60 backdrop-blur-[1px]">
                <div className="flex items-center gap-2 rounded-lg border border-border bg-card px-4 py-2.5 text-sm text-muted-foreground shadow-sm">
                  <Loader2 className="h-4 w-4 animate-spin text-primary" />
                  <span>正在加载打印设计器...</span>
                </div>
              </div>
            ) : null}
            <div
              ref={canvasRef}
              data-testid="hiprint-designer-canvas"
              className="min-h-[480px]"
            />
          </CardContent>
        </Card>

        {/* Right Property Panel */}
        <Card className="flex max-h-[74vh] flex-col overflow-hidden">
          <CardHeader className="border-b border-border px-4 py-3">
            <CardTitle className="text-sm">元素属性</CardTitle>
          </CardHeader>
          <CardContent className="flex-1 overflow-y-auto p-3.5">
            <div
              ref={settingRef}
              id={settingContainerId}
              data-testid="hiprint-designer-settings"
              className="text-xs"
            />
          </CardContent>
        </Card>
      </div>

      {/* Import JSON Dialog */}
      <Dialog open={importModalOpen} onOpenChange={setImportModalOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>导入模板 JSON</DialogTitle>
            <DialogDescription>
              选择本地 JSON 文件或直接粘贴 hiprint 模板 JSON 内容。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3">
            <div>
              <input
                ref={fileInputRef}
                type="file"
                accept=".json,application/json"
                className="hidden"
                onChange={(e) => {
                  const file = e.target.files?.[0];
                  if (!file) {
                    return;
                  }
                  const reader = new FileReader();
                  reader.onload = () => {
                    if (typeof reader.result === 'string') {
                      setImportJsonText(reader.result);
                    }
                  };
                  reader.readAsText(file);
                }}
              />
              <Button
                variant="outline"
                size="sm"
                onClick={() => fileInputRef.current?.click()}
              >
                <Upload className="h-3.5 w-3.5" />
                选择本地 JSON 文件
              </Button>
            </div>
            <Textarea
              rows={10}
              value={importJsonText}
              onChange={(e) => setImportJsonText(e.target.value)}
              placeholder='粘贴 hiprint 模板 JSON，例如 {"panels":[...]}'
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
            <Button onClick={() => applyImportedJson(importJsonText)}>
              导入
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Built-in Preview Dialog (when onPreview prop is not provided) */}
      <PrintPreviewModal
        open={previewOpen}
        template={
          template
            ? {
                ...template,
                templateJson: previewTemplateJson,
                paperType,
                width: paperWidth,
                height: paperHeight,
                orientation,
                templateType,
                requiredFields,
              }
            : {
                code: 'preview',
                name: '模板预览',
                templateJson: previewTemplateJson,
                paperType,
                width: paperWidth,
                height: paperHeight,
                orientation,
                templateType,
                requiredFields,
              }
        }
        data={previewSampleData}
        onClose={() => setPreviewOpen(false)}
      />
    </div>
  );
}
