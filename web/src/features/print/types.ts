export type PrintPaperType = 'A4' | 'A5' | 'Custom';

export type PrintOrientation = 'portrait' | 'landscape';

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
  status?: number;
  lowCodeFormId?: string;
}

export type PrintDataRecord = Record<string, unknown>;
export type PrintDataInput = PrintDataRecord | PrintDataRecord[] | null | undefined;
