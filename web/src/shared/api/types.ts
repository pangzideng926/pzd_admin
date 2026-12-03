export interface ApiResult<T = unknown> {
  code: number;
  message: string;
  data: T;
}

export interface ValidationErrorItem {
  field: string;
  message: string;
}

export interface PagedResult<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}

export interface PageQuery {
  page?: number;
  pageSize?: number;
  keyword?: string;
  sortBy?: string;
  sortDesc?: boolean;
}

export const DataScopeType = {
  All: 1,
  OrgAndChildren: 2,
  Org: 3,
  Self: 4,
  Custom: 5,
} as const;

export type DataScopeType = (typeof DataScopeType)[keyof typeof DataScopeType];

export const MenuType = {
  Directory: 1,
  Menu: 2,
  Button: 3,
} as const;

export type MenuType = (typeof MenuType)[keyof typeof MenuType];

export const MenuClient = {
  Web: 'web',
  Mobile: 'mobile',
  All: 'all',
} as const;

export type MenuClient = (typeof MenuClient)[keyof typeof MenuClient];

export interface LoginRequest {
  tenantCode: string;
  account: string;
  password: string;
  client?: 'web' | 'app';
}

export interface RefreshTokenRequest {
  refreshToken: string;
}

export interface ChangePasswordRequest {
  oldPassword: string;
  newPassword: string;
}

export interface TokenPair {
  accessToken: string;
  refreshToken: string;
  expiresIn?: number;
}

export interface UserProfile {
  id: string;
  tenantId: string;
  orgId?: string | null;
  account: string;
  name: string;
  phone?: string | null;
  email?: string | null;
  status: number;
  isSuperAdmin: boolean;
  isTenantAdmin: boolean;
  tenantName?: string | null;
  tenantCode?: string | null;
}

export interface MenuTreeNode {
  id: string;
  parentId?: string | null;
  type: MenuType;
  title: string;
  path?: string | null;
  component?: string | null;
  icon?: string | null;
  permissionCode?: string | null;
  sort: number;
  visible: boolean;
  keepAlive?: boolean;
  lowCodeFormId?: string | null;
  lowCodeFormCode?: string | null;
  client: MenuClient;
  children?: MenuTreeNode[];
}

export interface MeResponse {
  user: UserProfile;
  menus: MenuTreeNode[];
  permissions: string[];
  enableMes?: boolean;
  tenantName?: string | null;
  tenantCode?: string | null;
}

export interface TenantDto {
  id: string;
  name: string;
  code: string;
  status: number;
  enableMes?: boolean;
  expireAt?: string | null;
  adminUserId?: string | null;
  createdAt?: string;
}

export interface TenantSaveRequest {
  name: string;
  code: string;
  status: number;
  enableMes?: boolean;
  expireAt?: string | null;
  adminAccount?: string;
  adminPassword?: string;
  adminName?: string;
}

export interface OrgTreeNode {
  id: string;
  parentId?: string | null;
  name: string;
  code: string;
  type: number;
  sort: number;
  treePath?: string;
  status: number;
  children?: OrgTreeNode[];
}

export interface OrgSaveRequest {
  parentId?: string | null;
  name: string;
  code: string;
  type: number;
  sort: number;
  status: number;
}

export interface PostDto {
  id: string;
  name: string;
  code: string;
  sort: number;
  status: number;
  createdAt?: string;
}

export interface PostSaveRequest {
  name: string;
  code: string;
  sort: number;
  status: number;
}

export interface UserDto {
  id: string;
  tenantId: string;
  orgId?: string | null;
  orgName?: string | null;
  account: string;
  name: string;
  phone?: string | null;
  email?: string | null;
  status: number;
  isSuperAdmin?: boolean;
  isTenantAdmin: boolean;
  roleIds?: string[];
  postIds?: string[];
  warehouseIds?: string[];
  warehouseNames?: string[];
  createdAt?: string;
}

export interface UserSaveRequest {
  orgId?: string | null;
  account: string;
  password?: string;
  name: string;
  phone?: string | null;
  email?: string | null;
  status: number;
  roleIds?: string[];
  postIds?: string[];
  warehouseIds?: string[];
}

export interface RoleDto {
  id: string;
  name: string;
  code: string;
  dataScope: DataScopeType;
  sort: number;
  status: number;
  menuIds?: string[];
  orgIds?: string[];
  createdAt?: string;
}

export interface RoleSaveRequest {
  name: string;
  code: string;
  dataScope: DataScopeType;
  sort: number;
  status: number;
  menuIds?: string[];
  orgIds?: string[];
}

export interface MenuSaveRequest {
  parentId?: string | null;
  type: MenuType;
  title: string;
  path?: string | null;
  component?: string | null;
  icon?: string | null;
  permissionCode?: string | null;
  sort: number;
  visible: boolean;
  keepAlive?: boolean;
  lowCodeFormId?: string | null;
  client: MenuClient;
}

export interface DictTypeDto {
  id: string;
  name: string;
  code: string;
  status: number;
  remark?: string | null;
  createdAt?: string;
}

export interface DictTypeSaveRequest {
  name: string;
  code: string;
  status: number;
  remark?: string | null;
}

export interface DictDataDto {
  id: string;
  dictTypeId: string;
  dictCode: string;
  label: string;
  value: string;
  color?: string | null;
  sort: number;
  status: number;
  remark?: string | null;
}

export interface DictDataSaveRequest {
  dictTypeId: string;
  label: string;
  value: string;
  color?: string | null;
  sort: number;
  status: number;
  remark?: string | null;
}

export interface ActionDictDto {
  id?: string;
  code: string;
  name: string;
  sort: number;
  description?: string | null;
  isBuiltin?: boolean;
}
