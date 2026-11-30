export type PrintPaperType = 'A4' | 'A5' | 'Custom';

export type PrintOrientation = 'portrait' | 'landscape';

export const PrintTemplateType = {
  Document: 'Document',
  UnitLabel: 'UnitLabel',
  LotLabel: 'LotLabel',
  ContainerLabel: 'ContainerLabel',
  ItemLabel: 'ItemLabel',
} as const;

export type PrintTemplateType =
  (typeof PrintTemplateType)[keyof typeof PrintTemplateType];

export const PRINT_TEMPLATE_TYPE_LABELS: Record<PrintTemplateType, string> = {
  Document: '单据模板',
  UnitLabel: '单品码标签',
  LotLabel: '批号码标签',
  ContainerLabel: '容器码标签',
  ItemLabel: '品号标签',
};

export const PRINT_TEMPLATE_TYPE_OPTIONS: Array<{
  value: PrintTemplateType;
  label: string;
}> = [
  { value: 'Document', label: '单据模板' },
  { value: 'UnitLabel', label: '单品码标签' },
  { value: 'LotLabel', label: '批号码标签' },
  { value: 'ContainerLabel', label: '容器码标签' },
  { value: 'ItemLabel', label: '品号标签' },
];

export const LABEL_PAPER_LOCKED_NOTICE =
  '标签模板的纸张尺寸由模板锁定，运行时不可修改';

export function normalizePrintTemplateType(
  raw?: string | null,
): PrintTemplateType {
  if (
    raw === PrintTemplateType.UnitLabel ||
    raw === PrintTemplateType.LotLabel ||
    raw === PrintTemplateType.ContainerLabel ||
    raw === PrintTemplateType.ItemLabel
  ) {
    return raw;
  }
  return PrintTemplateType.Document;
}

export function isLabelTemplateType(templateType?: string | null): boolean {
  return Boolean(templateType && templateType !== PrintTemplateType.Document);
}

export function getPrintTemplateTypeLabel(templateType?: string | null): string {
  if (!templateType) {
    return PRINT_TEMPLATE_TYPE_LABELS.Document;
  }
  return (
    PRINT_TEMPLATE_TYPE_LABELS[templateType as PrintTemplateType] ?? templateType
  );
}

export interface PrintPaperSize {
  width: number;
  height: number;
}

export const PAPER_PRESETS: Record<'A4' | 'A5', PrintPaperSize> = {
  A4: { width: 210, height: 297 },
  A5: { width: 148, height: 210 },
};

export interface PrintFieldItem {
  field: string;
  text: string;
  dataType?: string;
  dictCode?: string | null;
  required?: boolean;
}

export interface PrintDetailTableField {
  code: string;
  name: string;
  columns: PrintFieldItem[];
}

export interface PrintFormFieldsDto {
  formId: string;
  formCode: string;
  formName: string;
  mainFields: PrintFieldItem[];
  detailTables: PrintDetailTableField[];
}

export interface PrintFieldsConfig {
  mainFields: PrintFieldItem[];
  detailTables: PrintDetailTableField[];
}

export interface PrintTemplateDto {
  id: string;
  code: string;
  name: string;
  templateType?: PrintTemplateType | string;
  requiredFields?: string[];
  paperType: PrintPaperType | string;
  width: number;
  height: number;
  orientation: PrintOrientation | string;
  templateJson: string;
  sampleDataJson?: string | null;
  fieldsJson?: string | null;
  lowCodeFormId?: string | null;
  lowCodeFormName?: string | null;
  status: number;
  createdAt?: string;
  updatedAt?: string;
}

export interface PrintTemplateSaveRequest {
  code: string;
  name: string;
  templateType?: PrintTemplateType | string;
  requiredFields?: string[];
  paperType: string;
  width: number;
  height: number;
  orientation: string;
  templateJson: string;
  sampleDataJson?: string | null;
  fieldsJson?: string | null;
  lowCodeFormId?: string | null;
  status: number;
}

export interface PrintTemplateQuery {
  page?: number;
  pageSize?: number;
  keyword?: string;
  templateType?: PrintTemplateType | string;
  status?: number;
  lowCodeFormId?: string;
}

export type PrintDataRecord = Record<string, unknown>;
export type PrintDataInput = PrintDataRecord | PrintDataRecord[] | null | undefined;

export type PrintTerminalType = 'Browser' | 'Pda' | 'Service';
export type PrintRequestStatus = 'Submitted' | 'Printed' | 'Failed';

export interface PrintRequestDto {
  id: string;
  requestId: string;
  traceId?: string | null;
  templateCode: string;
  templateName?: string | null;
  templateType?: PrintTemplateType | string | null;
  bizType: string;
  bizIds?: string[];
  bizIdsJson?: string | null;
  copies: number;
  terminal: PrintTerminalType | string;
  printer?: string | null;
  isReprint: boolean;
  status: PrintRequestStatus | string;
  errorMessage?: string | null;
  submittedBy?: string | null;
  submittedByName?: string | null;
  submittedAt: string;
  printedAt?: string | null;
  duplicated?: boolean;
}

export interface PrintRequestSubmitRequest {
  requestId: string;
  templateCode: string;
  bizType: string;
  bizIds: string[];
  copies: number;
  terminal: PrintTerminalType | string;
  printer?: string | null;
  isReprint: boolean;
  records?: PrintDataRecord[];
}

export interface PrintRequestStatusUpdateRequest {
  status: 'Printed' | 'Failed';
  errorMessage?: string | null;
}

export interface PrintRequestPageQuery {
  page?: number;
  pageSize?: number;
  keyword?: string;
  templateCode?: string;
  bizType?: string;
  bizId?: string;
  submittedBy?: string;
  isReprint?: boolean;
  status?: PrintRequestStatus | string;
  startTime?: string;
  endTime?: string;
}

export interface PrintSummaryItem {
  bizId: string;
  printCount: number;
  lastPrintedAt?: string | null;
}
