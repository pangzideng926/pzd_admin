/**
 * 低代码单据流转规则配置与自动推单日志契约类型定义
 * 与后端 Admin.Server.Features.LowCode.Transitions (TransitionModels.cs / TransitionDtos.cs) 100% 对齐
 */
import type { PageQuery } from '@/shared/api/types';
import type { JsonLogic } from './pageConfigTypes';

/** 流转触发模式 */
export type TransitionTriggerMode =
  | 'manualPull'
  | 'convert'
  | 'autoPush'
  | 'schedule';

/** 自动推单触发时机 */
export type TransitionTriggerOn = 'confirmed' | 'audited';

/** 要求来源单据达到的状态 */
export type TransitionSourceStatus = 'confirmed' | 'audited';

/** 目标单据生成后的初始状态 */
export type TransitionTargetStatus = 'draft' | 'confirmed' | 'audited';

/** 字段不齐或校验不通过时的处理策略 */
export type TransitionOnIncomplete = 'fail' | 'draftWithTask';

/** 超额流转控制模式 */
export type TransitionOverLimitMode = 'forbid' | 'allowPercent' | 'split';

/** 允许超额百分比（数字或参数表引用） */
export type TransitionPercentValue = number | { param: string };

/** 缺失补齐优先级来源 */
export type TransitionFillSource =
  | 'source'
  | 'sceneDefault'
  | 'targetDefault'
  | 'const';

/** 追溯路径：直接来源或沿关联链回溯至指定起源单据 */
export type TransitionVia = 'source' | `origin:${string}`;

/** 回写操作类型 */
export type TransitionWritebackOp = 'add' | 'subtract' | 'set';

/** 触发回写（及反向冲回）的目标单状态 */
export type TransitionWritebackOn = 'saved' | 'confirmed' | 'audited';

/** 字段映射值（来源字段名/路径、常量、或显式映射描述对象） */
export type TransitionFieldMapValue =
  | string
  | number
  | boolean
  | null
  | { const: string | number | boolean | null }
  | { source: string }
  | { field: string }
  | Record<string, unknown>;

/** 流转来源端点引用（页面编码与明细编码，单头时可为 "header"） */
export interface TransitionEndpointRef {
  page: string;
  detail: string;
}

/** 流转目标端点引用（目标页面、明细表与数量槽） */
export interface TransitionTargetRef {
  page: string;
  detail: string;
  slot: string;
}

/** 来源行剩余数量加减公式（引用数量槽或字段名） */
export interface TransitionRemainingFormula {
  plus: string[];
  minus: string[];
}

/** 额外上限约束配置（支持当前来源行或沿关联链回溯至指定起源单据） */
export interface TransitionLimitSpec {
  page: string;
  detail: string;
  plus: string[];
  minus: string[];
  via: TransitionVia | (string & {});
}

/** 流转触发器配置 */
export interface TransitionTriggerSpec {
  mode: TransitionTriggerMode;
  on?: TransitionTriggerOn | null;
  dateField?: string | null;
  afterDays?: number | null;
}

/** 单头与明细字段映射表 */
export interface TransitionFieldMap {
  head: Record<string, TransitionFieldMapValue>;
  line: Record<string, TransitionFieldMapValue>;
}

/** 超额流转控制策略 */
export interface TransitionOverLimitSpec {
  mode: TransitionOverLimitMode;
  percent?: TransitionPercentValue | null;
  toPage?: string | null;
}

/** 上游回写规则声明 */
export interface TransitionWritebackSpec {
  page: string;
  detail: string;
  field: string;
  via: TransitionVia | (string & {});
  op: TransitionWritebackOp;
  from: string;
  on: TransitionWritebackOn;
}

/** 单据流转规则完整声明契约（Spec §7.12，camelCase JSON） */
export interface TransitionRuleConfig {
  code: string;
  name: string;
  enabled: boolean;
  sources: TransitionEndpointRef[];
  target: TransitionTargetRef;
  remaining: TransitionRemainingFormula;
  limits?: TransitionLimitSpec[] | null;
  pool?: string | null;
  trigger: TransitionTriggerSpec;
  requireSourceStatus: TransitionSourceStatus;
  condition?: JsonLogic | null;
  fieldMap: TransitionFieldMap;
  fill?: Record<string, string[]> | null;
  targetStatus: TransitionTargetStatus;
  onIncomplete: TransitionOnIncomplete;
  overLimit: TransitionOverLimitSpec;
  overrideWithReason: boolean;
  sourceRequired: boolean;
  maxTimes?: number | null;
  supersede: boolean;
  taskAssigneeRoleId?: string | null;
  taskAssigneeUserId?: string | null;
  writebacks: TransitionWritebackSpec[];
}

/** 新增/更新单据流转规则请求 */
export interface TransitionSaveRequest {
  config?: TransitionRuleConfig;
  configJson?: string;
  enabled?: boolean;
  sort?: number;
  description?: string | null;
}

/** 流转规则详情与列表 DTO */
export interface TransitionRuleDto {
  id: string;
  code: string;
  name: string;
  sourcePage: string;
  targetPage: string;
  enabled: boolean;
  sort: number;
  description?: string | null;
  configJson: string;
  config?: TransitionRuleConfig | null;
  createdAt: string;
  updatedAt: string;
}

/** 自动推单执行状态 */
export type PushLogStatus = 'Success' | 'Draft' | 'Failed' | (string & {});

/** 自动推单执行日志 DTO */
export interface PushLogDto {
  id: string;
  ruleCode: string;
  sourcePage: string;
  sourceId: string;
  sourceLineId?: string | null;
  event: string;
  depth: number;
  status: PushLogStatus;
  targetPage: string;
  targetId?: string | null;
  taskId?: string | null;
  error?: string | null;
  traceId?: string | null;
  attempts: number;
  createdAt: string;
  updatedAt: string;
}

/** 流转规则分页查询参数 */
export interface TransitionListQuery extends PageQuery {
  keyword?: string;
  sourcePage?: string;
  targetPage?: string;
  enabled?: boolean;
}

/** 自动推单执行日志分页查询参数 */
export interface PushLogListQuery extends PageQuery {
  ruleCode?: string;
  status?: string;
  sourcePage?: string;
  targetPage?: string;
}

/** 触发模式中文标签 */
export const TRANSITION_TRIGGER_MODE_LABELS: Record<TransitionTriggerMode, string> = {
  manualPull: '选单拉取',
  convert: '按钮下推',
  autoPush: '自动推单',
  schedule: '定时触发',
};

/** 超额策略中文标签 */
export const TRANSITION_OVER_LIMIT_LABELS: Record<TransitionOverLimitMode, string> = {
  forbid: '禁止超额',
  allowPercent: '允许比例超额',
  split: '超额自动拆单',
};

/** 回写操作中文标签 */
export const TRANSITION_WRITEBACK_OP_LABELS: Record<TransitionWritebackOp, string> = {
  add: '累加 (+)',
  subtract: '扣减 (-)',
  set: '覆盖 (=)',
};

/** 回写时机中文标签 */
export const TRANSITION_WRITEBACK_ON_LABELS: Record<TransitionWritebackOn, string> = {
  saved: '保存时',
  confirmed: '确认时',
  audited: '审核时',
};

/** 补齐优先级中文标签 */
export const TRANSITION_FILL_SOURCE_LABELS: Record<TransitionFillSource, string> = {
  source: '来源单字段 (source)',
  sceneDefault: '场景默认货位 (sceneDefault)',
  targetDefault: '目标字段默认 (targetDefault)',
  const: '常量默认值 (const)',
};
