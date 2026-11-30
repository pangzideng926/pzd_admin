import { createElement } from 'react';
import { App as AntdApp, ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import { createRoot } from 'react-dom/client';
import { printTemplatesApi } from './api';
import {
  cleanupHiprintGlobalDom,
  getPrintLockStyleTag,
  loadHiprint,
  parseTemplateJson,
} from './hiprintLoader';
import {
  buildPrintData,
  type BuildPrintDataOptions,
  type PrintDictMaps,
} from './printDataBuilder';
import { PrintPreviewModal } from './preview/PrintPreviewModal';
import type {
  PrintDataInput,
  PrintDataRecord,
  PrintTemplateDto,
} from './types';

export interface PrintServiceOptions {
  title?: string;
  dictMaps?: PrintDictMaps;
  buildOptions?: BuildPrintDataOptions;
  template?: PrintTemplateDto;
  onPrinted?: () => void;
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
    createElement(
      ConfigProvider,
      { locale: zhCN },
      createElement(
        AntdApp,
        null,
        createElement(PrintPreviewModal, {
          open: true,
          title: payload.options?.title,
          template: payload.template,
          data: payload.data,
          dictMaps: payload.options?.dictMaps,
          buildOptions: payload.options?.buildOptions,
          onClose: handleClose,
        }),
      ),
    ),
  );
}

export const printService = {
  async preview(
    templateCode: string,
    data: PrintDataInput,
    options?: PrintServiceOptions,
  ): Promise<PrintPreviewPayload> {
    const template =
      options?.template ?? (await printTemplatesApi.getByCode(templateCode));
    const normalizedData = buildPrintData(
      data,
      options?.dictMaps,
      options?.buildOptions,
    );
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
  ): Promise<{ template: PrintTemplateDto; data: PrintDataRecord[] }> {
    const template =
      options?.template ?? (await printTemplatesApi.getByCode(templateCode));
    const normalizedData = buildPrintData(
      data,
      options?.dictMaps,
      options?.buildOptions,
    );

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

    const payload = normalizedData.length > 0 ? normalizedData : [{}];
    try {
      instance.print(
        payload,
        {},
        {
          styleHandler: getPrintLockStyleTag,
          callback: () => {
            options?.onPrinted?.();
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

    return { template, data: normalizedData };
  },
};
