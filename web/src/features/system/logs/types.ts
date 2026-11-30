import type { PageQuery } from '@/shared/api/types';

export type LogType = 'login' | 'op' | 'ex' | 'diff';
export type CleanLogType = LogType | 'all';

export interface LoginLogDto {
  id: string;
  tenantId: string;
  tenantCode?: string | null;
  account: string;
  client?: string | null;
  success: boolean;
  failReason?: string | null;
  ip?: string | null;
  userAgent?: string | null;
  createdAt: string;
}

export interface OpLogDto {
  id: string;
  tenantId: string;
  module: string;
  action: string;
  method: string;
  url: string;
  requestParams?: string | null;
  resultCode: number;
  elapsedMs: number;
  operatorId?: string | null;
  operatorAccount?: string | null;
  ip?: string | null;
  userAgent?: string | null;
  traceId?: string | null;
  createdAt: string;
}

export interface ExLogDto {
  id: string;
  tenantId: string;
  exceptionType: string;
  message: string;
  stackTrace?: string | null;
  method: string;
  url: string;
  requestParams?: string | null;
  traceId?: string | null;
  userId?: string | null;
  ip?: string | null;
  createdAt: string;
}

export interface DiffLogDto {
  id: string;
  tenantId: string;
  tableName: string;
  primaryKey: string;
  diffType: string;
  beforeJson?: string | null;
  afterJson?: string | null;
  operatorId?: string | null;
  operatorAccount?: string | null;
  traceId?: string | null;
  createdAt: string;
}

export interface LogRecordMap {
  login: LoginLogDto;
  op: OpLogDto;
  ex: ExLogDto;
  diff: DiffLogDto;
}

export type AnyLogDto = LoginLogDto | OpLogDto | ExLogDto | DiffLogDto;

export interface BaseLogQuery extends PageQuery {
  startTime?: string;
  endTime?: string;
}

export interface LoginLogQuery extends BaseLogQuery {
  account?: string;
  success?: boolean;
}

export interface OpLogQuery extends BaseLogQuery {
  module?: string;
  action?: string;
  operatorAccount?: string;
  resultCode?: number;
  traceId?: string;
}

export interface ExLogQuery extends BaseLogQuery {
  exceptionType?: string;
  traceId?: string;
}

export interface DiffLogQuery extends BaseLogQuery {
  tableName?: string;
  primaryKey?: string;
  diffType?: string;
  traceId?: string;
}

export interface LogQueryMap {
  login: LoginLogQuery;
  op: OpLogQuery;
  ex: ExLogQuery;
  diff: DiffLogQuery;
}

export interface CleanLogsRequest {
  logType: CleanLogType;
  retainDays: number;
}

export interface CleanLogsResponse {
  deletedCount: number;
}
