import type { PageQuery } from '@/shared/api/types';

export const TaskScope = {
  My: 'my',
  Reported: 'reported',
  All: 'all',
} as const;

export type TaskScope = (typeof TaskScope)[keyof typeof TaskScope];

export const TaskStatuses = {
  Open: 'Open',
  InProgress: 'InProgress',
  Done: 'Done',
  Closed: 'Closed',
  Cancelled: 'Cancelled',
} as const;

export type TaskStatus = (typeof TaskStatuses)[keyof typeof TaskStatuses];

export const TaskAssigneeTypes = {
  User: 'User',
  Role: 'Role',
  Group: 'Group',
} as const;

export type TaskAssigneeType =
  (typeof TaskAssigneeTypes)[keyof typeof TaskAssigneeTypes];

export const TaskLogActions = {
  Create: 'Create',
  Assign: 'Assign',
  Start: 'Start',
  Complete: 'Complete',
  Confirm: 'Confirm',
  Reject: 'Reject',
  Escalate: 'Escalate',
  Remind: 'Remind',
  Cancel: 'Cancel',
} as const;

export interface TaskPageQuery extends PageQuery {
  scope?: TaskScope;
  status?: string;
  type?: string;
}

export interface TaskCountDto {
  count: number;
  openCount: number;
  inProgressCount: number;
  pendingConfirmCount: number;
}

export interface TaskDto {
  id: string;
  type: string;
  title: string;
  content?: string | null;
  linkPage?: string | null;
  linkId?: string | null;
  assigneeType: string;
  assigneeId: string;
  claimedBy?: string | null;
  status: string;
  dueAt?: string | null;
  escalationLevel: number;
  lastRemindedAt?: string | null;
  sourceType?: string | null;
  sourceId?: string | null;
  reporterId: string;
  requireReporterConfirm: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface TaskLogDto {
  id: string;
  taskId: string;
  action: string;
  note?: string | null;
  operatorId?: string | null;
  at: string;
}

export interface TaskDetailDto extends TaskDto {
  logs: TaskLogDto[];
}

export interface TaskCreateRequest {
  type: string;
  title: string;
  content?: string;
  linkPage?: string;
  linkId?: string | number;
  assigneeType: string;
  assigneeId: string | number;
  dueAt?: string;
  sourceType?: string;
  sourceId?: string | number;
  reporterId?: string | number;
  requireReporterConfirm: boolean;
}

export interface TaskNoteRequest {
  note?: string;
}

export interface TaskRejectRequest {
  note: string;
}

export interface TaskAssignRequest {
  assigneeType: string;
  assigneeId: string | number;
  note?: string;
}

export interface TaskTimeoutScanResult {
  remindedCount: number;
  escalatedCount: number;
}

export interface TaskGroupQuery extends PageQuery {
  status?: number;
}

export interface TaskGroupMemberItem {
  userId: string | number;
  isLeader: boolean;
}

export interface TaskGroupSaveRequest {
  code: string;
  name: string;
  leaderUserId?: string | number | null;
  status: number;
  members?: TaskGroupMemberItem[];
}

export interface TaskGroupMembersSaveRequest {
  members: TaskGroupMemberItem[];
}

export interface TaskGroupMemberDto {
  id: string;
  groupId: string;
  userId: string;
  isLeader: boolean;
}

export interface TaskGroupDto {
  id: string;
  code: string;
  name: string;
  leaderUserId?: string | null;
  status: number;
  memberCount: number;
  createdAt: string;
}

export interface TaskGroupDetailDto extends TaskGroupDto {
  members: TaskGroupMemberDto[];
}

export interface TaskEscalationQuery extends PageQuery {
  taskType?: string;
}

export interface TaskEscalationSaveRequest {
  taskType: string;
  level: number;
  afterMinutes: number;
  toGroupId: string | number;
}

export interface TaskEscalationDto {
  id: string;
  taskType: string;
  level: number;
  afterMinutes: number;
  toGroupId: string;
  createdAt: string;
}

/**
 * 解析任务关联业务页面跳转路由（低代码运行时格式为 /lc/:code 或 /lc/:code/:id）
 */
export function resolveTaskLinkPath(
  linkPage?: string | null,
  linkId?: string | null,
): string | null {
  const page = linkPage?.trim();
  if (!page) {
    return null;
  }
  const base = page.startsWith('/')
    ? page.replace(/\/+$/, '')
    : `/lc/${encodeURIComponent(page)}`;
  const normalizedId = linkId !== undefined && linkId !== null ? String(linkId).trim() : '';
  if (normalizedId && normalizedId !== '0') {
    return `${base}/${encodeURIComponent(normalizedId)}`;
  }
  return base;
}
