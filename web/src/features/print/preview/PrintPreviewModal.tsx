import { useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertCircle,
  FileDown,
  FileX2,
  Loader2,
  Lock,
  Printer,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Label } from '@/components/ui/label';
import * as printApi from '../api';
import {
  cleanupHiprintGlobalDom,
  getPrintLockStyleTag,
  loadHiprint,
  parseTemplateJson,
  type HiprintTemplateInstance,
} from '../hiprintLoader';
import {
  buildPrintData,
  generatePrintRequestId,
  resolvePrintBizIds,
  validatePrintRequiredFields,
  type BuildPrintDataOptions,
  type PrintDictMaps,
} from '../printDataBuilder';
import {
  getPrintTemplateTypeLabel,
  isLabelTemplateType,
  LABEL_PAPER_LOCKED_NOTICE,
  type PrintDataInput,
  type PrintRequestDto,
  type PrintTemplateDto,
} from '../types';

export interface PrintPreviewModalProps {
  open: boolean;
  title?: string;
  template: Pick<
    PrintTemplateDto,
    | 'code'
    | 'name'
    | 'templateJson'
    | 'paperType'
    | 'width'
    | 'height'
    | 'orientation'
    | 'templateType'
    | 'requiredFields'
    | 'fieldsJson'
  > | null;
  data: PrintDataInput;
  dictMaps?: PrintDictMaps;
  buildOptions?: BuildPrintDataOptions;
  bizType?: string;
  bizIds?: string[];
  copies?: number;
  isReprint?: boolean;
  printer?: string | null;
  onPrinted?: (request?: PrintRequestDto) => void;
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
  bizType,
  bizIds,
  copies = 1,
  isReprint = false,
  printer,
  onPrinted,
  onClose,
}: PrintPreviewModalProps) {
  const [containerEl, setContainerEl] = useState<HTMLDivElement | null>(null);
  const templateInstanceRef = useRef<HiprintTemplateInstance | null>(null);

  const [loading, setLoading] = useState(false);
  const [printing, setPrinting] = useState(false);
  const [exportingPdf, setExportingPdf] = useState(false);
  const [renderError, setRenderError] = useState<string | null>(null);
  const [pageCount, setPageCount] = useState(0);
  const [reprintMode, setReprintMode] = useState(isReprint);
  const [prevOpen, setPrevOpen] = useState(open);
  const [prevIsReprint, setPrevIsReprint] = useState(isReprint);

  if (open !== prevOpen || isReprint !== prevIsReprint) {
    setPrevOpen(open);
    setPrevIsReprint(isReprint);
    if (open) {
      setReprintMode(isReprint);
      setRenderError(null);
    }
  }

  const normalizedData = useMemo(
    () => buildPrintData(data, dictMaps, buildOptions),
    [data, dictMaps, buildOptions],
  );

  const requiredValidation = useMemo(() => {
    if (!open || !template) {
      return { valid: true, message: null as string | null, missing: [] };
    }
    return validatePrintRequiredFields(
      template,
      normalizedData.length > 0 ? normalizedData : data,
    );
  }, [open, template, normalizedData, data]);

  const isLabelTemplate = isLabelTemplateType(template?.templateType);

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
    if (!open || !template || !containerEl || !requiredValidation.valid) {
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
  }, [
    open,
    template,
    containerEl,
    parsedTemplate,
    normalizedData,
    requiredValidation.valid,
  ]);

  const handlePrint = async () => {
    if (!template) {
      return;
    }
    if (!requiredValidation.valid) {
      toast.error(requiredValidation.message || '缺少必填字段，无法渲染打印');
      return;
    }

    const payload = normalizedData.length > 0 ? normalizedData : [{}];
    const requestApi = printApi.printRequestsApi;
    let submittedRequest: PrintRequestDto | undefined;

    setPrinting(true);
    setRenderError(null);

    try {
      if (requestApi?.submit) {
        submittedRequest = await requestApi.submit({
          requestId: generatePrintRequestId(),
          templateCode: template.code,
          bizType: bizType || template.code || 'Document',
          bizIds: resolvePrintBizIds(bizIds, normalizedData),
          copies: Math.max(1, copies),
          terminal: 'Browser',
          printer: printer ?? null,
          isReprint: reprintMode,
          records: payload,
        });
      }
    } catch (error) {
      const message =
        error instanceof Error ? error.message : '创建打印请求失败，已阻止打印';
      setRenderError(message);
      toast.error(message);
      setPrinting(false);
      return;
    }

    let statusReported = false;
    const reportStatus = async (
      status: 'Printed' | 'Failed',
      errorMessage?: string,
    ) => {
      if (statusReported || !submittedRequest?.id || !requestApi?.updateStatus) {
        return;
      }
      statusReported = true;
      try {
        const updated = await requestApi.updateStatus(submittedRequest.id, {
          status,
          ...(errorMessage ? { errorMessage } : {}),
        });
        if (status === 'Printed') {
          onPrinted?.(updated);
        }
      } catch {
        if (status === 'Printed') {
          onPrinted?.(submittedRequest);
        }
      }
    };

    try {
      const instance = templateInstanceRef.current;
      if (instance && typeof instance.print === 'function') {
        instance.print(
          payload,
          {},
          {
            styleHandler: getPrintLockStyleTag,
            callback: () => {
              void reportStatus('Printed');
            },
          },
        );
        if (!submittedRequest?.id) {
          onPrinted?.();
        }
        return;
      }

      window.print();
      await reportStatus('Printed');
      if (!submittedRequest?.id) {
        onPrinted?.();
      }
    } catch (error) {
      const message = error instanceof Error ? error.message : '执行打印失败';
      setRenderError(message);
      toast.error(message);
      await reportStatus('Failed', message);
    } finally {
      setPrinting(false);
    }
  };

  const handleExportPdf = async () => {
    if (!requiredValidation.valid) {
      toast.error(requiredValidation.message || '缺少必填字段，无法渲染打印');
      return;
    }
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
            {requiredValidation.valid && pageCount > 0 ? (
              <Badge variant="secondary" className="tabular-nums">
                {pageCount} 页
              </Badge>
            ) : null}
            {template?.templateType ? (
              <Badge variant={isLabelTemplate ? 'indigo' : 'outline'}>
                {getPrintTemplateTypeLabel(template.templateType)}
              </Badge>
            ) : null}
            {template ? (
              <Badge variant="outline" className="tabular-nums">
                {template.paperType || 'A4'} ({template.width}×{template.height}mm ·{' '}
                {template.orientation === 'landscape' ? '横向' : '纵向'})
              </Badge>
            ) : null}
            {isLabelTemplate && template ? (
              <Badge
                variant="warning"
                data-testid="label-paper-locked"
                title={LABEL_PAPER_LOCKED_NOTICE}
              >
                <Lock className="h-3 w-3" />
                纸张已锁定 {template.width}×{template.height}mm（不可修改）
              </Badge>
            ) : null}
          </div>
          <DialogDescription className="sr-only">
            打印模板分页与排版预览弹窗，支持直接打印或导出 PDF。
          </DialogDescription>
        </DialogHeader>

        <div className="p-5 space-y-3">
          {!requiredValidation.valid && requiredValidation.message ? (
            <Alert variant="destructive" data-testid="print-required-error">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{requiredValidation.message}</AlertDescription>
            </Alert>
          ) : null}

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
                .print-preview-hiprint-root .hiprint-printElement-content:has(> svg.hibarcode_imgcode),
                .print-preview-hiprint-root .hiprint-printElement-barcode .hiprint-printElement-content {
                  display: flex !important;
                  flex-direction: column;
                  align-items: center;
                  justify-content: space-between;
                  height: 100%;
                  overflow: hidden;
                  gap: 1pt;
                }
                .print-preview-hiprint-root .hiprint-printElement-content:has(> svg.hibarcode_imgcode) > svg.hibarcode_imgcode,
                .print-preview-hiprint-root .hiprint-printElement-barcode svg.hibarcode_imgcode {
                  flex: 1 1 0%;
                  min-height: 0;
                  width: 100%;
                  height: auto !important;
                }
                .print-preview-hiprint-root .hiprint-printElement-content:has(> .hibarcode_displayValue:not(:empty)) > svg.hibarcode_imgcode,
                .print-preview-hiprint-root .hiprint-printElement-barcode svg.hibarcode_imgcode {
                  max-height: calc(100% - 11pt);
                }
                .print-preview-hiprint-root .hiprint-printElement-content:has(> svg.hibarcode_imgcode) > .hibarcode_displayValue,
                .print-preview-hiprint-root .hiprint-printElement-barcode .hibarcode_displayValue {
                  flex: 0 0 auto;
                  line-height: 1.1;
                  font-size: 8pt;
                  white-space: nowrap;
                  text-align: center;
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

              <div
                ref={setContainerEl}
                className="print-preview-hiprint-root"
              />
            </div>
          )}
        </div>

        <DialogFooter className="flex-wrap items-center justify-between gap-3 border-t border-border bg-muted/20 px-6 py-3.5 sm:justify-between">
          <div className="flex items-center gap-2">
            <Checkbox
              id="print-preview-reprint"
              checked={reprintMode}
              onCheckedChange={(checked) => setReprintMode(checked === true)}
            />
            <Label
              htmlFor="print-preview-reprint"
              className="cursor-pointer text-xs font-medium text-muted-foreground"
            >
              标记为补打
            </Label>
          </div>

          <div className="flex items-center gap-2">
            <Button variant="outline" onClick={onClose}>
              关闭预览
            </Button>
            <Button
              variant="outline"
              disabled={
                !template ||
                loading ||
                exportingPdf ||
                !requiredValidation.valid
              }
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
              disabled={
                !template ||
                loading ||
                printing ||
                !requiredValidation.valid
              }
              onClick={() => void handlePrint()}
            >
              {printing ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <Printer className="h-4 w-4" />
              )}
              {reprintMode ? '补打打印' : '打印'}
            </Button>
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
