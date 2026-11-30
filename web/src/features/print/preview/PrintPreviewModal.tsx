import { useEffect, useMemo, useRef, useState } from 'react';
import { FilePdfOutlined, PrinterOutlined } from '@ant-design/icons';
import { Alert, App, Button, Empty, Modal, Space, Spin, Tag } from 'antd';
import {
  cleanupHiprintGlobalDom,
  getPrintLockStyleTag,
  loadHiprint,
  parseTemplateJson,
  type HiprintTemplateInstance,
} from '../hiprintLoader';
import {
  buildPrintData,
  type BuildPrintDataOptions,
  type PrintDictMaps,
} from '../printDataBuilder';
import type { PrintDataInput, PrintTemplateDto } from '../types';

export interface PrintPreviewModalProps {
  open: boolean;
  title?: string;
  template: Pick<
    PrintTemplateDto,
    'code' | 'name' | 'templateJson' | 'paperType' | 'width' | 'height' | 'orientation'
  > | null;
  data: PrintDataInput;
  dictMaps?: PrintDictMaps;
  buildOptions?: BuildPrintDataOptions;
  onClose: () => void;
}

function appendHiprintHtmlToContainer(
  container: HTMLElement,
  htmlOutput: unknown,
): void {
  container.innerHTML = '';
  if (!htmlOutput) {
    return;
  }
  if (typeof htmlOutput === 'string') {
    container.innerHTML = htmlOutput;
    return;
  }
  if (htmlOutput instanceof HTMLElement) {
    container.appendChild(htmlOutput);
    return;
  }
  const jqObj = htmlOutput as {
    length?: number;
    get?: (idx: number) => HTMLElement | undefined;
    [index: number]: HTMLElement | undefined;
  };
  if (typeof jqObj.length === 'number') {
    for (let i = 0; i < jqObj.length; i += 1) {
      const node = jqObj.get ? jqObj.get(i) : jqObj[i];
      if (node instanceof HTMLElement) {
        container.appendChild(node);
      }
    }
  }
}

export function PrintPreviewModal({
  open,
  title,
  template,
  data,
  dictMaps,
  buildOptions,
  onClose,
}: PrintPreviewModalProps) {
  const { message } = App.useApp();
  const [containerEl, setContainerEl] = useState<HTMLDivElement | null>(null);
  const templateInstanceRef = useRef<HiprintTemplateInstance | null>(null);

  const [loading, setLoading] = useState(false);
  const [exportingPdf, setExportingPdf] = useState(false);
  const [renderError, setRenderError] = useState<string | null>(null);

  const normalizedData = useMemo(
    () => buildPrintData(data, dictMaps, buildOptions),
    [data, dictMaps, buildOptions],
  );

  const paperType = template?.paperType || 'A4';
  const paperWidth = template?.width || 210;
  const paperHeight = template?.height || 297;
  const rawTemplateJson = template?.templateJson;

  const parsedTemplate = useMemo(
    () =>
      parseTemplateJson(
        rawTemplateJson,
        paperType,
        paperWidth,
        paperHeight,
      ),
    [rawTemplateJson, paperType, paperWidth, paperHeight],
  );

  useEffect(() => {
    if (!open || !template || !containerEl) {
      return;
    }

    let cancelled = false;

    const renderPreview = async () => {
      setLoading(true);
      setRenderError(null);
      try {
        const { hiprint } = await loadHiprint();
        if (cancelled) {
          return;
        }
        const instance = new hiprint.PrintTemplate({
          template: parsedTemplate,
        });
        templateInstanceRef.current = instance;

        const payload = normalizedData.length > 0 ? normalizedData : [{}];
        const htmlOutput = instance.getHtml(payload);
        if (cancelled) {
          return;
        }
        appendHiprintHtmlToContainer(containerEl, htmlOutput);
      } catch (error) {
        if (!cancelled) {
          setRenderError(
            error instanceof Error ? error.message : '加载打印预览失败',
          );
        }
      } finally {
        if (!cancelled) {
          setLoading(false);
        }
      }
    };

    void renderPreview();

    return () => {
      cancelled = true;
      try {
        templateInstanceRef.current?.clear?.();
      } catch {
        // Ignore cleanup errors
      }
      templateInstanceRef.current = null;
      containerEl.innerHTML = '';
      cleanupHiprintGlobalDom();
    };
  }, [open, template, containerEl, parsedTemplate, normalizedData]);

  const handlePrint = () => {
    const payload = normalizedData.length > 0 ? normalizedData : [{}];
    const instance = templateInstanceRef.current;
    if (instance && typeof instance.print === 'function') {
      try {
        instance.print(
          payload,
          {},
          {
            styleHandler: getPrintLockStyleTag,
          },
        );
        return;
      } catch {
        // Fallback to window.print below
      }
    }
    window.print();
  };

  const handleExportPdf = async () => {
    const payload = normalizedData.length > 0 ? normalizedData : [{}];
    const fileName = `${template?.name || template?.code || 'print-document'}`;
    const instance = templateInstanceRef.current;
    if (!instance || typeof instance.toPdf !== 'function') {
      window.print();
      return;
    }

    setExportingPdf(true);
    try {
      const deferred = instance.toPdf(payload, fileName, { isDownload: true });
      if (deferred && typeof (deferred as Promise<unknown>).then === 'function') {
        await (deferred as Promise<unknown>);
      }
      message.success('已触发 PDF 导出');
    } catch {
      message.info('已打开浏览器打印，可选择“另存为 PDF”');
      window.print();
    } finally {
      setExportingPdf(false);
    }
  };

  return (
    <Modal
      open={open}
      onCancel={onClose}
      width={980}
      destroyOnHidden
      title={
        <Space>
          <span>{title || `打印预览${template?.name ? ` - ${template.name}` : ''}`}</span>
          <Tag color="blue">
            共 {normalizedData.length > 0 ? normalizedData.length : 1} 份
          </Tag>
          {template && (
            <Tag>
              {template.paperType || 'A4'} ({template.width}×{template.height}mm)
            </Tag>
          )}
        </Space>
      }
      footer={[
        <Button key="close" onClick={onClose}>
          关闭
        </Button>,
        <Button
          key="pdf"
          icon={<FilePdfOutlined />}
          loading={exportingPdf}
          disabled={!template || loading}
          onClick={() => void handleExportPdf()}
        >
          导出 PDF
        </Button>,
        <Button
          key="print"
          type="primary"
          icon={<PrinterOutlined />}
          disabled={!template || loading}
          onClick={handlePrint}
        >
          打印
        </Button>,
      ]}
    >
      {renderError && (
        <Alert
          type="error"
          showIcon
          message={renderError}
          style={{ marginBottom: 12 }}
        />
      )}

      {!template ? (
        <Empty description="未选择打印模板" />
      ) : (
        <Spin spinning={loading}>
          <div
            data-testid="print-preview-canvas"
            style={{
              maxHeight: '70vh',
              overflow: 'auto',
              background: '#f5f5f5',
              padding: 16,
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              gap: 16,
            }}
          >
            <div ref={setContainerEl} className="print-preview-hiprint-root" />
          </div>
        </Spin>
      )}
    </Modal>
  );
}
