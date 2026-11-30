import {
  useCallback,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
} from 'react';
import {
  DownloadOutlined,
  EyeOutlined,
  SaveOutlined,
  UploadOutlined,
  ZoomInOutlined,
  ZoomOutOutlined,
} from '@ant-design/icons';
import {
  Alert,
  App,
  Button,
  Card,
  Divider,
  Input,
  InputNumber,
  Modal,
  Segmented,
  Select,
  Space,
  Spin,
  Tag,
  Typography,
} from 'antd';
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
  PAPER_PRESETS,
  type PrintDataRecord,
  type PrintDetailTableField,
  type PrintFieldItem,
  type PrintFormFieldsDto,
  type PrintOrientation,
  type PrintPaperType,
  type PrintTemplateDto,
} from '../types';

export interface PrintDesignerSavePayload {
  templateJson: string;
  sampleDataJson: string;
  fieldsJson: string;
  paperType: PrintPaperType;
  width: number;
  height: number;
  orientation: PrintOrientation;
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
}

const BASIC_PALETTE_ELEMENTS: PaletteElementItem[] = [
  { tid: 'defaultModule.text', label: '文本', type: 'text' },
  { tid: 'defaultModule.longText', label: '长文本', type: 'longText' },
  { tid: 'defaultModule.image', label: '图片', type: 'image' },
  { tid: 'defaultModule.barcode', label: '条形码', type: 'barcode' },
  { tid: 'defaultModule.qrcode', label: '二维码', type: 'qrcode' },
  { tid: 'defaultModule.table', label: '表格', type: 'table' },
  { tid: 'defaultModule.hline', label: '横线', type: 'hline' },
  { tid: 'defaultModule.vline', label: '竖线', type: 'vline' },
  { tid: 'defaultModule.rect', label: '矩形', type: 'rect' },
];

const ZOOM_OPTIONS = [
  { label: '50%', value: 0.5 },
  { label: '75%', value: 0.75 },
  { label: '100%', value: 1 },
  { label: '125%', value: 1.25 },
  { label: '150%', value: 1.5 },
];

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
  const { message } = App.useApp();
  const reactId = useId().replace(/:/g, '');
  const settingContainerId = `hiprint-setting-${reactId}`;

  const paletteRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLDivElement | null>(null);
  const settingRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const templateInstanceRef = useRef<HiprintTemplateInstance | null>(null);
  const loadedDollarRef = useRef<((selector: unknown) => unknown) | null>(null);

  const initialPaperType = normalizePaperType(template?.paperType);
  const initialOrientation = normalizeOrientation(template?.orientation);
  const initialSize = resolvePaperSize(
    initialPaperType,
    initialOrientation,
    template?.width || PAPER_PRESETS.A4.width,
    template?.height || PAPER_PRESETS.A4.height,
  );

  const [paperType, setPaperType] = useState<PrintPaperType>(initialPaperType);
  const [orientation, setOrientation] = useState<PrintOrientation>(initialOrientation);
  const [paperWidth, setPaperWidth] = useState<number>(initialSize.width);
  const [paperHeight, setPaperHeight] = useState<number>(initialSize.height);
  const [zoom, setZoom] = useState<number>(1);
  const [loading, setLoading] = useState<boolean>(true);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [importModalOpen, setImportModalOpen] = useState(false);
  const [importJsonText, setImportJsonText] = useState('');

  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewTemplateJson, setPreviewTemplateJson] = useState('');
  const [previewSampleData, setPreviewSampleData] = useState<PrintDataRecord>({});

  const fieldsConfig = useMemo(
    () => parseFieldsConfig(template?.fieldsJson, formFields),
    [template?.fieldsJson, formFields],
  );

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
        loadedDollarRef.current = $;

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

        if (hiprintFields.length > 0 && typeof instance.setFields === 'function') {
          instance.setFields(hiprintFields);
        }

        if (canvasEl) {
          canvasEl.innerHTML = '';
          instance.design(canvasEl);
        }

        if (paletteEl) {
          const draggableEls = $(paletteEl.querySelectorAll('.ep-draggable-item'));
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
      loadedDollarRef.current = null;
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
    (nextType: PrintPaperType, nextOrientation: PrintOrientation, w: number, h: number) => {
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
    const nextSize = resolvePaperSize(nextType, orientation, paperWidth, paperHeight);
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
    applyPaperDimensions(paperType, nextOrientation, nextSize.width, nextSize.height);
  };

  const handleCustomSizeChange = (nextW: number | null, nextH: number | null) => {
    const w = Math.max(20, Number(nextW ?? paperWidth));
    const h = Math.max(20, Number(nextH ?? paperHeight));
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
      align: col.dataType === 'int' || col.dataType === 'decimal' ? 'right' : 'left',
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

    const fieldsJsonStr = JSON.stringify(fieldsConfig);
    const sampleDataJsonStr = JSON.stringify(resolvedSampleData, null, 2);

    return {
      templateJson: JSON.stringify(templateJsonObj),
      sampleDataJson: sampleDataJsonStr,
      fieldsJson: fieldsJsonStr,
      paperType,
      width: paperWidth,
      height: paperHeight,
      orientation,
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
    const blob = new Blob([formatted], { type: 'application/json;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${template?.code || 'print-template'}.json`;
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    URL.revokeObjectURL(url);
    message.success('模板 JSON 已导出');
  };

  const applyImportedJson = (rawText: string) => {
    try {
      const parsed = JSON.parse(rawText) as Partial<HiprintTemplateJson>;
      if (!parsed || !Array.isArray(parsed.panels) || parsed.panels.length === 0) {
        message.error('模板 JSON 格式无效：缺少 panels 数组');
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
      message.success('模板 JSON 导入成功');
    } catch {
      message.error('解析 JSON 失败，请检查内容格式');
    }
  };

  return (
    <div
      data-testid="print-designer"
      style={{ display: 'flex', flexDirection: 'column', height: '100%', gap: 12 }}
    >
      {/* Toolbar */}
      <Card size="small" styles={{ body: { padding: '8px 12px' } }}>
        <Space wrap style={{ width: '100%', justifyContent: 'space-between' }}>
          <Space wrap>
            <span>纸张：</span>
            <Select<PrintPaperType>
              aria-label="纸张规格"
              value={paperType}
              style={{ width: 100 }}
              onChange={handlePaperTypeChange}
              options={[
                { label: 'A4', value: 'A4' },
                { label: 'A5', value: 'A5' },
                { label: '自定义', value: 'Custom' },
              ]}
            />
            <Segmented<PrintOrientation>
              value={orientation}
              onChange={handleOrientationChange}
              options={[
                { label: '纵向', value: 'portrait' },
                { label: '横向', value: 'landscape' },
              ]}
            />
            <Space size={4}>
              <InputNumber
                aria-label="纸张宽度"
                size="small"
                min={20}
                max={1000}
                value={paperWidth}
                disabled={paperType !== 'Custom'}
                onChange={(val) => handleCustomSizeChange(val, paperHeight)}
                style={{ width: 78 }}
              />
              <span>×</span>
              <InputNumber
                aria-label="纸张高度"
                size="small"
                min={20}
                max={1000}
                value={paperHeight}
                disabled={paperType !== 'Custom'}
                onChange={(val) => handleCustomSizeChange(paperWidth, val)}
                style={{ width: 78 }}
              />
              <span>mm</span>
            </Space>
            <Space size={4}>
              <Button
                size="small"
                aria-label="缩小"
                icon={<ZoomOutOutlined />}
                onClick={() => handleZoomChange(zoom - 0.1)}
              />
              <Select<number>
                aria-label="缩放比例"
                size="small"
                value={zoom}
                style={{ width: 84 }}
                onChange={handleZoomChange}
                options={ZOOM_OPTIONS}
              />
              <Button
                size="small"
                aria-label="放大"
                icon={<ZoomInOutlined />}
                onClick={() => handleZoomChange(zoom + 0.1)}
              />
            </Space>
          </Space>

          <Space wrap>
            <Button
              icon={<UploadOutlined />}
              onClick={() => setImportModalOpen(true)}
            >
              导入 JSON
            </Button>
            <Button icon={<DownloadOutlined />} onClick={handleExportJson}>
              导出 JSON
            </Button>
            <Button icon={<EyeOutlined />} onClick={handlePreview}>
              预览
            </Button>
            <Button
              type="primary"
              icon={<SaveOutlined />}
              loading={saving}
              onClick={() => void handleSave()}
            >
              保存
            </Button>
          </Space>
        </Space>
      </Card>

      {loadError && (
        <Alert type="error" showIcon message={loadError} />
      )}

      {/* Main 3-Column Designer Area */}
      <div
        style={{
          display: 'grid',
          gridTemplateColumns: '240px 1fr 280px',
          gap: 12,
          flex: 1,
          minHeight: 540,
        }}
      >
        {/* Left Palette */}
        <Card
          size="small"
          title="组件与字段"
          style={{ overflow: 'auto', maxHeight: '72vh' }}
          styles={{ body: { padding: 12 } }}
        >
          <div ref={paletteRef}>
            <Typography.Text strong style={{ display: 'block', marginBottom: 8 }}>
              基础元素
            </Typography.Text>
            <div
              style={{
                display: 'grid',
                gridTemplateColumns: '1fr 1fr',
                gap: 8,
              }}
            >
              {BASIC_PALETTE_ELEMENTS.map((item) => {
                const tidAttr = { tid: item.tid } as Record<string, string>;
                return (
                  <Button
                    key={item.tid}
                    size="small"
                    className="ep-draggable-item"
                    {...tidAttr}
                    onClick={() => handleAddBasicElement(item)}
                  >
                    {item.label}
                  </Button>
                );
              })}
            </div>

            {fieldsConfig.mainFields.length > 0 && (
              <>
                <Divider style={{ margin: '12px 0' }} />
                <Typography.Text strong style={{ display: 'block', marginBottom: 8 }}>
                  主表字段
                </Typography.Text>
                <Space direction="vertical" size={6} style={{ width: '100%' }}>
                  {fieldsConfig.mainFields.map((field) => (
                    <Button
                      key={field.field}
                      size="small"
                      block
                      style={{
                        display: 'flex',
                        justifyContent: 'space-between',
                        alignItems: 'center',
                      }}
                      onClick={() => handleAddMainField(field)}
                    >
                      <span>{field.text}</span>
                      <Tag style={{ marginInlineEnd: 0 }}>{field.field}</Tag>
                    </Button>
                  ))}
                </Space>
              </>
            )}

            {fieldsConfig.detailTables.length > 0 && (
              <>
                <Divider style={{ margin: '12px 0' }} />
                <Typography.Text strong style={{ display: 'block', marginBottom: 8 }}>
                  明细子表
                </Typography.Text>
                <Space direction="vertical" size={8} style={{ width: '100%' }}>
                  {fieldsConfig.detailTables.map((table) => (
                    <Card
                      key={table.code}
                      size="small"
                      styles={{ body: { padding: 8 } }}
                    >
                      <Space
                        direction="vertical"
                        size={4}
                        style={{ width: '100%' }}
                      >
                        <Space style={{ justifyContent: 'space-between', width: '100%' }}>
                          <Typography.Text strong>{table.name}</Typography.Text>
                          <Tag color="blue">{table.code}</Tag>
                        </Space>
                        <Button
                          size="small"
                          type="dashed"
                          block
                          onClick={() => handleAddDetailTable(table)}
                        >
                          插入明细表格
                        </Button>
                      </Space>
                    </Card>
                  ))}
                </Space>
              </>
            )}
          </div>
        </Card>

        {/* Center Canvas */}
        <Card
          size="small"
          title="画布设计区"
          style={{ overflow: 'auto', maxHeight: '72vh', background: '#fafafa' }}
          styles={{ body: { padding: 16, minHeight: 500 } }}
        >
          <Spin spinning={loading}>
            <div
              ref={canvasRef}
              data-testid="hiprint-designer-canvas"
              style={{ minHeight: 460 }}
            />
          </Spin>
        </Card>

        {/* Right Property Panel */}
        <Card
          size="small"
          title="元素属性"
          style={{ overflow: 'auto', maxHeight: '72vh' }}
          styles={{ body: { padding: 12 } }}
        >
          <div
            ref={settingRef}
            id={settingContainerId}
            data-testid="hiprint-designer-settings"
          />
        </Card>
      </div>

      {/* Import JSON Modal */}
      <Modal
        title="导入模板 JSON"
        open={importModalOpen}
        onCancel={() => setImportModalOpen(false)}
        onOk={() => applyImportedJson(importJsonText)}
        okText="导入"
        cancelText="取消"
        destroyOnHidden
      >
        <Space direction="vertical" size={12} style={{ width: '100%' }}>
          <div>
            <input
              ref={fileInputRef}
              type="file"
              accept=".json,application/json"
              style={{ display: 'none' }}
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
              icon={<UploadOutlined />}
              onClick={() => fileInputRef.current?.click()}
            >
              选择本地 JSON 文件
            </Button>
          </div>
          <Input.TextArea
            rows={10}
            value={importJsonText}
            onChange={(e) => setImportJsonText(e.target.value)}
            placeholder='粘贴 hiprint 模板 JSON，例如 {"panels":[...]}'
          />
        </Space>
      </Modal>

      {/* Built-in Preview Modal (when onPreview prop is not provided) */}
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
              }
            : {
                code: 'preview',
                name: '模板预览',
                templateJson: previewTemplateJson,
                paperType,
                width: paperWidth,
                height: paperHeight,
                orientation,
              }
        }
        data={previewSampleData}
        onClose={() => setPreviewOpen(false)}
      />
    </div>
  );
}
