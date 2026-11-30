import type { PageQuery } from '@/shared/api/types';

export const SerialResetBy = {
  Never: 'Never',
  Day: 'Day',
  Month: 'Month',
  Year: 'Year',
} as const;

export type SerialResetBy = (typeof SerialResetBy)[keyof typeof SerialResetBy];

export interface SerialRulePageQuery extends PageQuery {
  resetBy?: string;
}

export interface SerialRuleDto {
  id: string;
  code: string;
  name: string;
  pattern: string;
  resetBy: string;
  createdAt: string;
  updatedAt: string;
}

export interface SerialRuleSaveRequest {
  code: string;
  name: string;
  pattern: string;
  resetBy: string;
}

export interface SerialRulePreviewRequest {
  pattern?: string;
  seq?: number;
}

export interface SerialRulePreviewDto {
  code: string;
  pattern: string;
  resetBy: string;
  period: string;
  nextSeq: number;
  preview: string;
}
