import { useEffect, useMemo, useRef, useState } from 'react';
import { AlertCircle, FileDown, FileX2, Loader2, Printer } from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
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
  const [containerEl, setContainerEl] = useState<HTMLDivElement | null>(null);
  const templateInstanceRef = useRef<HiprintTemplateInstance | null>(null);

  const [loading, setLoading] = useState(false);
  const [exportingPdf, setExportingPdf] = useState(false);
  const [renderError, setRenderError] = useState<string | null>(null);
  const [pageCount, setPageCount] = useState(0);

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
      setPageCount(0);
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
        setPageCount(containerEl.querySelectorAll('.hiprint-printPaper').length);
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
      setPageCount(0);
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
      toast.success('已触发 PDF 导出');
    } catch {
      toast.info('已打开浏览器打印，可选择“另存为 PDF”');
      window.print();
    } finally {
      setExportingPdf(false);
    }
  };

  const docCount = normalizedData.length > 0 ? normalizedData.length : 1;

  return (
    <Dialog open={open} onOpenChange={(next) => !next && onClose()}>
      <DialogContent className="w-[95vw] max-w-5xl gap-0 p-0 overflow-hidden">
        <DialogHeader className="border-b border-border px-6 py-4 pr-12">
          <div className="flex flex-wrap items-center gap-2">
            <DialogTitle>
              {title || `打印预览${template?.name ? ` - ${template.name}` : ''}`}
            </DialogTitle>
            <Badge variant="info">共 {docCount} 份</Badge>
            {pageCount > 0 ? (
              <Badge variant="secondary" className="tabular-nums">
                {pageCount} 页
              </Badge>
            ) : null}
            {template ? (
              <Badge variant="outline" className="tabular-nums">
                {template.paperType || 'A4'} ({template.width}×{template.height}mm ·{' '}
                {template.orientation === 'landscape' ? '横向' : '纵向'})
              </Badge>
            ) : null}
          </div>
          <DialogDescription className="sr-only">
            打印模板分页与排版预览弹窗，支持直接打印或导出 PDF。
          </DialogDescription>
        </DialogHeader>

        <div className="p-5 space-y-3">
          {renderError ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{renderError}</AlertDescription>
            </Alert>
          ) : null}

          {!template ? (
            <div className="flex flex-col items-center justify-center gap-2 rounded-lg border border-dashed border-border bg-muted/30 py-16 text-muted-foreground">
              <FileX2 className="h-10 w-10 opacity-45" />
              <p className="text-sm">未选择打印模板</p>
            </div>
          ) : (
            <div
              data-testid="print-preview-canvas"
              className="relative max-h-[68vh] min-h-[260px] overflow-auto rounded-lg border border-border bg-muted/60 p-6"
            >
              <style>{`
                .print-preview-hiprint-root {
                  display: flex;
                  flex-direction: column;
                  align-items: center;
                  gap: 20px;
                }
                .print-preview-hiprint-root .hiprint-printPaper {
                  background: #ffffff;
                  color: #0f172a;
                  border: 1px solid rgb(226 232 240);
                  border-radius: 6px;
                  box-shadow: 0 10px 25px -5px rgb(15 23 42 / 0.1), 0 4px 10px -6px rgb(15 23 42 / 0.08);
                  position: relative;
                  overflow: hidden;
                }
                .print-preview-hiprint-root .hiprint-printElement-table thead {
                  display: table-header-group;
                  background: #f1f5f9;
                  font-weight: 600;
                }
                .print-preview-hiprint-root .hiprint-printElement-tableTarget {
                  width: 100%;
                  border-collapse: collapse;
                }
                .print-preview-hiprint-root .hiprint-printElement-tableTarget th,
                .print-preview-hiprint-root .hiprint-printElement-tableTarget td {
                  border: 1px solid #cbd5e1;
                  padding: 4px 6px;
                }
              `}</style>

              {loading ? (
                <div className="absolute inset-0 z-10 flex items-center justify-center bg-background/60 backdrop-blur-[1px]">
                  <div className="flex items-center gap-2 rounded-lg border border-border bg-card px-4 py-2.5 text-sm text-muted-foreground shadow-sm">
                    <Loader2 className="h-4 w-4 animate-spin text-primary" />
                    <span>正在生成打印预览...</span>
                  </div>
                </div>
              ) : null}

              <div ref={setContainerEl} className="print-preview-hiprint-root" />
            </div>
          )}
        </div>

        <DialogFooter className="border-t border-border bg-muted/20 px-6 py-3.5">
          <Button variant="outline" onClick={onClose}>
            关闭预览
          </Button>
          <Button
            variant="outline"
            disabled={!template || loading || exportingPdf}
            onClick={() => void handleExportPdf()}
          >
            {exportingPdf ? (
              <Loader2 className="h-4 w-4 animate-spin" />
            ) : (
              <FileDown className="h-4 w-4" />
            )}
            导出 PDF
          </Button>
          <Button
            disabled={!template || loading}
            onClick={handlePrint}
          >
            <Printer className="h-4 w-4" />
            打印
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
