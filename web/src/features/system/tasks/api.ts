import { http } from '@/app/http';
import type { PagedResult } from '@/shared/api/types';
import type {
  TaskAssignRequest,
  TaskCountDto,
  TaskCreateRequest,
  TaskDetailDto,
  TaskDto,
  TaskEscalationDto,
  TaskEscalationQuery,
  TaskEscalationSaveRequest,
  TaskGroupDetailDto,
  TaskGroupDto,
  TaskGroupMembersSaveRequest,
  TaskGroupQuery,
  TaskGroupSaveRequest,
  TaskNoteRequest,
  TaskPageQuery,
  TaskRejectRequest,
  TaskTimeoutScanResult,
} from './types';

export const tasksApi = {
  getMyCount(): Promise<TaskCountDto> {
    return http.get<TaskCountDto>('/tasks/my-count');
  },
  page(query?: TaskPageQuery): Promise<PagedResult<TaskDto>> {
    return http.get<PagedResult<TaskDto>>('/tasks', { params: query });
  },
  get(id: string): Promise<TaskDetailDto> {
    return http.get<TaskDetailDto>(`/tasks/${id}`);
  },
  create(data: TaskCreateRequest): Promise<TaskDto> {
    return http.post<TaskDto>('/tasks', data);
  },
  claim(id: string, data?: TaskNoteRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/claim`, data ?? {});
  },
  start(id: string, data?: TaskNoteRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/start`, data ?? {});
  },
  complete(id: string, data?: TaskNoteRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/complete`, data ?? {});
  },
  confirm(id: string, data?: TaskNoteRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/confirm`, data ?? {});
  },
  reject(id: string, data: TaskRejectRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/reject`, data);
  },
  assign(id: string, data: TaskAssignRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/assign`, data);
  },
  cancel(id: string, data?: TaskNoteRequest): Promise<TaskDto> {
    return http.post<TaskDto>(`/tasks/${id}/cancel`, data ?? {});
  },
  scanTimeouts(): Promise<TaskTimeoutScanResult> {
    return http.post<TaskTimeoutScanResult>('/tasks/scan-timeouts');
  },
};

export const taskGroupsApi = {
  page(query?: TaskGroupQuery): Promise<PagedResult<TaskGroupDto>> {
    return http.get<PagedResult<TaskGroupDto>>('/task-groups', { params: query });
  },
  getAll(): Promise<TaskGroupDto[]> {
    return http.get<TaskGroupDto[]>('/task-groups/all');
  },
  get(id: string): Promise<TaskGroupDetailDto> {
    return http.get<TaskGroupDetailDto>(`/task-groups/${id}`);
  },
  create(data: TaskGroupSaveRequest): Promise<TaskGroupDetailDto> {
    return http.post<TaskGroupDetailDto>('/task-groups', data);
  },
  update(id: string, data: TaskGroupSaveRequest): Promise<TaskGroupDetailDto> {
    return http.put<TaskGroupDetailDto>(`/task-groups/${id}`, data);
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/task-groups/${id}`);
  },
  setMembers(
    id: string,
    data: TaskGroupMembersSaveRequest,
  ): Promise<TaskGroupDetailDto> {
    return http.put<TaskGroupDetailDto>(`/task-groups/${id}/members`, data);
  },
};

export const taskEscalationsApi = {
  page(query?: TaskEscalationQuery): Promise<PagedResult<TaskEscalationDto>> {
    return http.get<PagedResult<TaskEscalationDto>>('/task-escalations', {
      params: query,
    });
  },
  create(data: TaskEscalationSaveRequest): Promise<TaskEscalationDto> {
    return http.post<TaskEscalationDto>('/task-escalations', data);
  },
  update(
    id: string,
    data: TaskEscalationSaveRequest,
  ): Promise<TaskEscalationDto> {
    return http.put<TaskEscalationDto>(`/task-escalations/${id}`, data);
  },
  remove(id: string): Promise<void> {
    return http.delete<void>(`/task-escalations/${id}`);
  },
};
