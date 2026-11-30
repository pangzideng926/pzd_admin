import { createElement } from 'react';
import { createRoot } from 'react-dom/client';
import * as printApi from './api';
import {
  cleanupHiprintGlobalDom,
  getPrintLockStyleTag,
  loadHiprint,
  parseTemplateJson,
} from './hiprintLoader';
import {
  buildPrintData,
  generatePrintRequestId,
  resolvePrintBizIds,
  validatePrintRequiredFields,
  type BuildPrintDataOptions,
  type PrintDictMaps,
} from './printDataBuilder';
import { PrintPreviewModal } from './preview/PrintPreviewModal';
import type {
  PrintDataInput,
  PrintDataRecord,
  PrintRequestDto,
  PrintTemplateDto,
} from './types';

export { validatePrintRequiredFields };

export interface PrintServiceOptions {
  title?: string;
  dictMaps?: PrintDictMaps;
  buildOptions?: BuildPrintDataOptions;
  template?: PrintTemplateDto;
  bizType?: string;
  bizIds?: string[];
  copies?: number;
  isReprint?: boolean;
  printer?: string | null;
  skipRequestLog?: boolean;
  onPrinted?: (request?: PrintRequestDto) => void;
}

export interface PrintPreviewPayload {
  template: PrintTemplateDto;
  data: PrintDataRecord[];
  options?: PrintServiceOptions;
}

type PreviewHandler = (payload: PrintPreviewPayload) => void;

let registeredPreviewHandler: PreviewHandler | null = null;

export function registerPrintPreviewHandler(
  handler: PreviewHandler | null,
): () => void {
  registeredPreviewHandler = handler;
  return () => {
    if (registeredPreviewHandler === handler) {
      registeredPreviewHandler = null;
    }
  };
}

function mountDetachedPreviewModal(payload: PrintPreviewPayload): void {
  if (typeof document === 'undefined') {
    return;
  }

  const host = document.createElement('div');
  host.setAttribute('data-print-preview-host', 'true');
  document.body.appendChild(host);
  const root = createRoot(host);

  const handleClose = () => {
    root.unmount();
    host.remove();
  };

  root.render(
    createElement(PrintPreviewModal, {
      open: true,
      title: payload.options?.title,
      template: payload.template,
      data: payload.data,
      dictMaps: payload.options?.dictMaps,
      buildOptions: payload.options?.buildOptions,
      bizType: payload.options?.bizType,
      bizIds: payload.options?.bizIds,
      copies: payload.options?.copies,
      isReprint: payload.options?.isReprint,
      printer: payload.options?.printer,
      onPrinted: payload.options?.onPrinted,
      onClose: handleClose,
    }),
  );
}

export const printService = {
  async preview(
    templateCode: string,
    data: PrintDataInput,
    options?: PrintServiceOptions,
  ): Promise<PrintPreviewPayload> {
    const template =
      options?.template ??
      (await printApi.printTemplatesApi.getByCode(templateCode));
    const normalizedData = buildPrintData(
      data,
      options?.dictMaps,
      options?.buildOptions,
    );

    const validation = validatePrintRequiredFields(
      template,
      normalizedData.length > 0 ? normalizedData : data,
    );
    if (!validation.valid) {
      throw new Error(validation.message || '缺少必填字段，无法渲染打印');
    }

    const payload: PrintPreviewPayload = {
      template,
      data: normalizedData,
      options,
    };

    if (registeredPreviewHandler) {
      registeredPreviewHandler(payload);
    } else {
      mountDetachedPreviewModal(payload);
    }

    return payload;
  },

  async print(
    templateCode: string,
    data: PrintDataInput,
    options?: PrintServiceOptions,
  ): Promise<{
    template: PrintTemplateDto;
    data: PrintDataRecord[];
    request?: PrintRequestDto;
  }> {
    const template =
      options?.template ??
      (await printApi.printTemplatesApi.getByCode(templateCode));
    const normalizedData = buildPrintData(
      data,
      options?.dictMaps,
      options?.buildOptions,
    );

    const validation = validatePrintRequiredFields(
      template,
      normalizedData.length > 0 ? normalizedData : data,
    );
    if (!validation.valid) {
      throw new Error(validation.message || '缺少必填字段，无法渲染打印');
    }

    const payload = normalizedData.length > 0 ? normalizedData : [{}];

    let submittedRequest: PrintRequestDto | undefined;
    if (!options?.skipRequestLog && printApi.printRequestsApi?.submit) {
      submittedRequest = await printApi.printRequestsApi.submit({
        requestId: generatePrintRequestId(),
        templateCode: template.code,
        bizType: options?.bizType || template.code || 'Document',
        bizIds: resolvePrintBizIds(options?.bizIds, normalizedData),
        copies: Math.max(1, options?.copies ?? 1),
        terminal: 'Browser',
        printer: options?.printer ?? null,
        isReprint: Boolean(options?.isReprint),
        records: payload,
      });
    }

    let statusReported = false;
    const reportStatus = (
      status: 'Printed' | 'Failed',
      errorMessage?: string,
    ) => {
      if (
        statusReported ||
        !submittedRequest?.id ||
        !printApi.printRequestsApi?.updateStatus
      ) {
        return;
      }
      statusReported = true;
      void printApi.printRequestsApi
        .updateStatus(submittedRequest.id, {
          status,
          ...(errorMessage ? { errorMessage } : {}),
        })
        .catch(() => {
          // ignore secondary status update errors
        });
    };

    try {
      const { hiprint } = await loadHiprint();
      const parsedTemplate = parseTemplateJson(
        template.templateJson,
        template.paperType || 'A4',
        template.width || 210,
        template.height || 297,
      );

      const instance = new hiprint.PrintTemplate({
        template: parsedTemplate,
      });

      try {
        instance.print(
          payload,
          {},
          {
            styleHandler: getPrintLockStyleTag,
            callback: () => {
              reportStatus('Printed');
              options?.onPrinted?.(submittedRequest);
            },
          },
        );
      } finally {
        try {
          instance.clear?.();
        } catch {
          // ignore cleanup error
        }
        cleanupHiprintGlobalDom();
      }
    } catch (error) {
      const errorMessage =
        error instanceof Error ? error.message : '打印调用失败';
      reportStatus('Failed', errorMessage);
      throw error;
    }

    return { template, data: normalizedData, request: submittedRequest };
  },
};
