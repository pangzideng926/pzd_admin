import type { HttpClient } from './client';
import type {
  ActionDictDto,
  ChangePasswordRequest,
  DictDataDto,
  DictDataSaveRequest,
  DictTypeDto,
  DictTypeSaveRequest,
  LoginRequest,
  MeResponse,
  MenuSaveRequest,
  MenuTreeNode,
  OrgSaveRequest,
  OrgTreeNode,
  PageQuery,
  PagedResult,
  PostDto,
  PostSaveRequest,
  RefreshTokenRequest,
  RoleDto,
  RoleSaveRequest,
  TenantDto,
  TenantSaveRequest,
  TokenPair,
  UserDto,
  UserSaveRequest,
} from './types';

export function createAuthApi(client: HttpClient) {
  return {
    login(data: LoginRequest): Promise<TokenPair> {
      return client.post<TokenPair>('/auth/login', {
        ...data,
        client: data.client ?? 'web',
      });
    },
    refresh(data: RefreshTokenRequest): Promise<TokenPair> {
      return client.post<TokenPair>('/auth/refresh', data);
    },
    logout(refreshToken?: string | null): Promise<void> {
      return client.post<void>('/auth/logout', refreshToken ? { refreshToken } : {});
    },
    me(): Promise<MeResponse> {
      return client.get<MeResponse>('/auth/me');
    },
    changePassword(data: ChangePasswordRequest): Promise<void> {
      return client.post<void>('/auth/change-password', data);
    },
  };
}

export function createTenantApi(client: HttpClient) {
  return {
    page(query?: PageQuery): Promise<PagedResult<TenantDto>> {
      return client.get<PagedResult<TenantDto>>('/tenants', { params: query });
    },
    list(): Promise<TenantDto[]> {
      return client.get<TenantDto[]>('/tenants/all');
    },
    get(id: string): Promise<TenantDto> {
      return client.get<TenantDto>(`/tenants/${id}`);
    },
    create(data: TenantSaveRequest): Promise<TenantDto> {
      return client.post<TenantDto>('/tenants', data);
    },
    update(id: string, data: TenantSaveRequest): Promise<TenantDto> {
      return client.put<TenantDto>(`/tenants/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/tenants/${id}`);
    },
    getMenuIds(id: string): Promise<string[]> {
      return client.get<string[]>(`/tenants/${id}/menus`);
    },
    setMenus(id: string, menuIds: string[]): Promise<void> {
      return client.put<void>(`/tenants/${id}/menus`, { menuIds });
    },
  };
}

export function createOrgApi(client: HttpClient) {
  return {
    tree(query?: { keyword?: string; status?: number }): Promise<OrgTreeNode[]> {
      return client.get<OrgTreeNode[]>('/orgs/tree', { params: query });
    },
    get(id: string): Promise<OrgTreeNode> {
      return client.get<OrgTreeNode>(`/orgs/${id}`);
    },
    create(data: OrgSaveRequest): Promise<OrgTreeNode> {
      return client.post<OrgTreeNode>('/orgs', data);
    },
    update(id: string, data: OrgSaveRequest): Promise<OrgTreeNode> {
      return client.put<OrgTreeNode>(`/orgs/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/orgs/${id}`);
    },
  };
}

export function createPostApi(client: HttpClient) {
  return {
    page(query?: PageQuery): Promise<PagedResult<PostDto>> {
      return client.get<PagedResult<PostDto>>('/posts', { params: query });
    },
    list(): Promise<PostDto[]> {
      return client.get<PostDto[]>('/posts/all');
    },
    get(id: string): Promise<PostDto> {
      return client.get<PostDto>(`/posts/${id}`);
    },
    create(data: PostSaveRequest): Promise<PostDto> {
      return client.post<PostDto>('/posts', data);
    },
    update(id: string, data: PostSaveRequest): Promise<PostDto> {
      return client.put<PostDto>(`/posts/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/posts/${id}`);
    },
  };
}

export function createUserApi(client: HttpClient) {
  return {
    page(query?: PageQuery & { orgId?: string; status?: number }): Promise<PagedResult<UserDto>> {
      return client.get<PagedResult<UserDto>>('/users', { params: query });
    },
    get(id: string): Promise<UserDto> {
      return client.get<UserDto>(`/users/${id}`);
    },
    create(data: UserSaveRequest): Promise<UserDto> {
      return client.post<UserDto>('/users', data);
    },
    update(id: string, data: UserSaveRequest): Promise<UserDto> {
      return client.put<UserDto>(`/users/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/users/${id}`);
    },
    resetPassword(id: string, password: string): Promise<void> {
      return client.post<void>(`/users/${id}/reset-password`, { password });
    },
  };
}

export function createRoleApi(client: HttpClient) {
  return {
    page(query?: PageQuery): Promise<PagedResult<RoleDto>> {
      return client.get<PagedResult<RoleDto>>('/roles', { params: query });
    },
    list(): Promise<RoleDto[]> {
      return client.get<RoleDto[]>('/roles/all');
    },
    get(id: string): Promise<RoleDto> {
      return client.get<RoleDto>(`/roles/${id}`);
    },
    create(data: RoleSaveRequest): Promise<RoleDto> {
      return client.post<RoleDto>('/roles', data);
    },
    update(id: string, data: RoleSaveRequest): Promise<RoleDto> {
      return client.put<RoleDto>(`/roles/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/roles/${id}`);
    },
  };
}

export function createMenuApi(client: HttpClient) {
  return {
    tree(query?: { client?: string }): Promise<MenuTreeNode[]> {
      return client.get<MenuTreeNode[]>('/menus/tree', { params: query });
    },
    get(id: string): Promise<MenuTreeNode> {
      return client.get<MenuTreeNode>(`/menus/${id}`);
    },
    create(data: MenuSaveRequest): Promise<MenuTreeNode> {
      return client.post<MenuTreeNode>('/menus', data);
    },
    update(id: string, data: MenuSaveRequest): Promise<MenuTreeNode> {
      return client.put<MenuTreeNode>(`/menus/${id}`, data);
    },
    remove(id: string): Promise<void> {
      return client.delete<void>(`/menus/${id}`);
    },
  };
}

export function createDictApi(client: HttpClient) {
  return {
    pageTypes(query?: PageQuery): Promise<PagedResult<DictTypeDto>> {
      return client.get<PagedResult<DictTypeDto>>('/dicts/types', { params: query });
    },
    createType(data: DictTypeSaveRequest): Promise<DictTypeDto> {
      return client.post<DictTypeDto>('/dicts/types', data);
    },
    updateType(id: string, data: DictTypeSaveRequest): Promise<DictTypeDto> {
      return client.put<DictTypeDto>(`/dicts/types/${id}`, data);
    },
    removeType(id: string): Promise<void> {
      return client.delete<void>(`/dicts/types/${id}`);
    },
    itemsByCode(dictCode: string): Promise<DictDataDto[]> {
      return client.get<DictDataDto[]>(`/dicts/items/${encodeURIComponent(dictCode)}`);
    },
    pageItems(dictTypeId: string, query?: PageQuery): Promise<PagedResult<DictDataDto>> {
      return client.get<PagedResult<DictDataDto>>(`/dicts/types/${dictTypeId}/items`, {
        params: query,
      });
    },
    createItem(data: DictDataSaveRequest): Promise<DictDataDto> {
      return client.post<DictDataDto>('/dicts/items', data);
    },
    updateItem(id: string, data: DictDataSaveRequest): Promise<DictDataDto> {
      return client.put<DictDataDto>(`/dicts/items/${id}`, data);
    },
    removeItem(id: string): Promise<void> {
      return client.delete<void>(`/dicts/items/${id}`);
    },
  };
}

export function createActionApi(client: HttpClient) {
  return {
    list(): Promise<ActionDictDto[]> {
      return client.get<ActionDictDto[]>('/actions');
    },
  };
}

export function createEndpoints(client: HttpClient) {
  return {
    authApi: createAuthApi(client),
    tenantApi: createTenantApi(client),
    orgApi: createOrgApi(client),
    postApi: createPostApi(client),
    userApi: createUserApi(client),
    roleApi: createRoleApi(client),
    menuApi: createMenuApi(client),
    dictApi: createDictApi(client),
    actionApi: createActionApi(client),
  };
}

export const authApi = createAuthApi;
export const tenantApi = createTenantApi;
export const orgApi = createOrgApi;
export const postApi = createPostApi;
export const userApi = createUserApi;
export const roleApi = createRoleApi;
export const menuApi = createMenuApi;
export const dictApi = createDictApi;
export const actionApi = createActionApi;
