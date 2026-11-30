import type { PageQuery } from '@/shared/api/types';

export const OutboxStatus = {
  Pending: 'Pending',
  Processed: 'Processed',
  Failed: 'Failed',
} as const;

export type OutboxStatus = (typeof OutboxStatus)[keyof typeof OutboxStatus];

export interface OutboxQuery extends PageQuery {
  status?: string;
  type?: string;
  traceId?: string;
  bizKey?: string;
  startTime?: string;
  endTime?: string;
}

export interface OutboxDto {
  id: string;
  tenantId: string;
  type: string;
  payloadJson: string;
  status: string;
  attempts: number;
  nextRetryAt?: string | null;
  error?: string | null;
  traceId?: string | null;
  processedAt?: string | null;
  bizKey?: string | null;
  createdAt: string;
  updatedAt: string;
}
