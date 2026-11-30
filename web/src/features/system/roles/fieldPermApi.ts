import { http } from '@/app/http';
import type { FieldPermissionMode } from '@/shared/lowcode';

export interface LowCodeFormOption {
  id: string;
  code: string;
  name: string;
  status: number;
}

export interface RoleFieldPermFieldDto {
  fieldPath: string;
  code: string;
  label: string;
  dataType: string;
  mode: FieldPermissionMode;
}

export interface RoleFieldPermGroupDto {
  tableCode: string;
  tableName: string;
  role: number;
  fields: RoleFieldPermFieldDto[];
}

export interface RoleFieldPermFormDto {
  formId: string;
  formCode: string;
  formName: string;
  groups: RoleFieldPermGroupDto[];
}

export interface FieldPermSaveItem {
  fieldPath: string;
  mode: FieldPermissionMode;
}

export interface SaveRoleFieldPermsRequest {
  items: FieldPermSaveItem[];
}

export const fieldPermApi = {
  listForms(): Promise<LowCodeFormOption[]> {
    return http.get<LowCodeFormOption[]>('/lowcode/forms/all');
  },
  get(roleId: string, formId: string): Promise<RoleFieldPermFormDto> {
    return http.get<RoleFieldPermFormDto>(`/roles/${roleId}/field-perms/${formId}`);
  },
  save(roleId: string, formId: string, data: SaveRoleFieldPermsRequest): Promise<void> {
    return http.put<void>(`/roles/${roleId}/field-perms/${formId}`, data);
  },
};
