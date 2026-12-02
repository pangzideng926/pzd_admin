import { PAPER_PRESETS } from './types';

export interface HiprintElementTypeItem {
  tid: string;
  title?: string;
  field?: string;
  type?: string;
  options?: Record<string, unknown>;
}

export interface HiprintPrintElementJson {
  options: Record<string, unknown>;
  printElementType: {
    type: string;
    title?: string;
    columns?: Array<Array<Record<string, unknown>>>;
  };
}

export interface HiprintPanelJson {
  index: number;
  name?: string;
  paperType?: string;
  width: number;
  height: number;
  paperHeader?: number;
  paperFooter?: number;
  paperNumberDisabled?: boolean;
  printElements: HiprintPrintElementJson[];
}

export interface HiprintTemplateJson {
  panels: HiprintPanelJson[];
}

export interface HiprintTemplateInstance {
  design: (container: HTMLElement | string, options?: Record<string, unknown>) => void;
  getHtml: (data?: unknown, options?: Record<string, unknown>) => unknown;
  getJson: () => HiprintTemplateJson;
  update: (templateJson: HiprintTemplateJson) => void;
  setPaper: (paperTypeOrWidth: string | number, height?: number) => void;
  zoom: (scale: number, autoSize?: boolean) => void;
  setFields: (fields: Array<{ text: string; field: string }>) => void;
  print: (
    data?: unknown,
    options?: Record<string, unknown>,
    callbacks?: { callback?: () => void; styleHandler?: () => string },
  ) => void;
  toPdf: (
    data?: unknown,
    fileName?: string,
    options?: Record<string, unknown>,
  ) => Promise<unknown> | { done?: (cb: () => void) => unknown; fail?: (cb: (err: unknown) => void) => unknown };
  clear?: () => void;
}

export interface HiprintNamespace {
  init: (options?: { providers?: unknown[] }) => void;
  PrintTemplate: new (options?: {
    template?: HiprintTemplateJson | Record<string, unknown>;
    settingContainer?: string | HTMLElement;
    paginationContainer?: string | HTMLElement;
    fontList?: Array<{ title: string; value: string }>;
  }) => HiprintTemplateInstance;
  PrintElementTypeManager: {
    buildByHtml: (elements: unknown) => void;
  };
}

export interface LoadedHiprint {
  hiprint: HiprintNamespace;
  defaultElementTypeProvider: new () => unknown;
  disAutoConnect: () => void;
  $: ((selector: unknown) => unknown) & { fn?: unknown };
}

let initialized = false;

export function createDefaultHiprintTemplate(
  paperType = 'A4',
  width = PAPER_PRESETS.A4.width,
  height = PAPER_PRESETS.A4.height,
): HiprintTemplateJson {
  const ptHeight = Math.round(height * 2.83464567);
  return {
    panels: [
      {
        index: 0,
        name: '主面板',
        paperType: paperType === 'Custom' ? undefined : paperType,
        width,
        height,
        paperHeader: 20,
        paperFooter: Math.max(100, ptHeight - 20),
        paperNumberDisabled: false,
        printElements: [],
      },
    ],
  };
}

export function parseTemplateJson(
  raw?: string | HiprintTemplateJson | null,
  fallbackPaperType = 'A4',
  fallbackWidth = PAPER_PRESETS.A4.width,
  fallbackHeight = PAPER_PRESETS.A4.height,
): HiprintTemplateJson {
  if (raw && typeof raw === 'object' && Array.isArray(raw.panels)) {
    return raw.panels.length > 0
      ? raw
      : createDefaultHiprintTemplate(fallbackPaperType, fallbackWidth, fallbackHeight);
  }

  if (typeof raw === 'string') {
    const trimmed = raw.trim();
    if (trimmed) {
      try {
        const parsed = JSON.parse(trimmed) as Partial<HiprintTemplateJson>;
        if (parsed && Array.isArray(parsed.panels) && parsed.panels.length > 0) {
          return {
            panels: parsed.panels.map((panel, index) => ({
              index: typeof panel.index === 'number' ? panel.index : index,
              name: panel.name ?? '主面板',
              paperType: panel.paperType,
              width: typeof panel.width === 'number' ? panel.width : fallbackWidth,
              height: typeof panel.height === 'number' ? panel.height : fallbackHeight,
              paperHeader: typeof panel.paperHeader === 'number' ? panel.paperHeader : 20,
              paperFooter:
                typeof panel.paperFooter === 'number'
                  ? panel.paperFooter
                  : Math.round((typeof panel.height === 'number' ? panel.height : fallbackHeight) * 2.83464567) - 20,
              paperNumberDisabled: panel.paperNumberDisabled ?? false,
              printElements: Array.isArray(panel.printElements) ? panel.printElements : [],
            })),
          };
        }
      } catch {
        // Fallback below
      }
    }
  }

  return createDefaultHiprintTemplate(fallbackPaperType, fallbackWidth, fallbackHeight);
}

export async function loadHiprint(): Promise<LoadedHiprint> {
  await import('hiprint/dist/print-lock.css');

  const jqModule = await import('jquery');
  const jq = ((jqModule as { default?: unknown }).default ?? jqModule) as LoadedHiprint['$'];
  if (typeof window !== 'undefined') {
    const win = window as unknown as Record<string, unknown>;
    if (!win.jQuery) {
      win.jQuery = jq;
    }
    if (!win.$) {
      win.$ = jq;
    }
  }

  const mod = (await import('hiprint')) as unknown as {
    hiprint?: HiprintNamespace;
    defaultElementTypeProvider?: new () => unknown;
    disAutoConnect?: () => void;
    default?: {
      hiprint?: HiprintNamespace;
      defaultElementTypeProvider?: new () => unknown;
      disAutoConnect?: () => void;
    };
  };

  const resolved = mod.hiprint ? mod : (mod.default ?? mod);
  const hiprint = resolved.hiprint!;
  const defaultElementTypeProvider = resolved.defaultElementTypeProvider!;
  const disAutoConnect = resolved.disAutoConnect ?? (() => {});

  disAutoConnect();

  if (!initialized && hiprint && defaultElementTypeProvider) {
    hiprint.init({
      providers: [new defaultElementTypeProvider()],
    });
    initialized = true;
  }

  return {
    hiprint,
    defaultElementTypeProvider,
    disAutoConnect,
    $: jq,
  };
}

export function cleanupHiprintGlobalDom(): void {
  if (typeof document === 'undefined') {
    return;
  }
  const selectors = [
    '.minicolors-panel',
    '.hiprint-printElement-contextmenu',
    '.hi-dragging-proxy',
    '#hiwprint_iframe',
  ];
  for (const selector of selectors) {
    const nodes = document.body.querySelectorAll(selector);
    nodes.forEach((node) => node.remove());
  }
}

export function getPrintLockStyleTag(): string {
  return `<style>
    @media print { body { margin: 0; padding: 0; } }
    @page { margin: 0; }
    .hiprint-printPaper { position: relative; page-break-after: always; overflow: hidden; }
    .hiprint-printPaper:last-child { page-break-after: avoid; }
    .hiprint-printElement-table thead { background: #e8e8e8; font-weight: 700; display: table-header-group; }
    .hiprint-printElement-tableTarget { border-collapse: collapse; width: 100%; }
    .hiprint-printElement-tableTarget th, .hiprint-printElement-tableTarget td { border: 1px solid #000; padding: 2pt 4pt; }
    .hiprint-printElement-content:has(> svg.hibarcode_imgcode),
    .hiprint-printElement-barcode .hiprint-printElement-content { display: flex !important; flex-direction: column; align-items: center; justify-content: space-between; height: 100%; overflow: hidden; gap: 1pt; }
    .hiprint-printElement-content:has(> svg.hibarcode_imgcode) > svg.hibarcode_imgcode,
    .hiprint-printElement-barcode svg.hibarcode_imgcode { flex: 1 1 0%; min-height: 0; width: 100%; height: auto !important; }
    .hiprint-printElement-content:has(> .hibarcode_displayValue:not(:empty)) > svg.hibarcode_imgcode,
    .hiprint-printElement-barcode svg.hibarcode_imgcode { max-height: calc(100% - 11pt); }
    .hiprint-printElement-content:has(> svg.hibarcode_imgcode) > .hibarcode_displayValue,
    .hiprint-printElement-barcode .hibarcode_displayValue { flex: 0 0 auto; line-height: 1.1; font-size: 8pt; white-space: nowrap; text-align: center; }
  </style>`;
}
