import { describe, expect, it } from 'vitest';
import { MenuClient, MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  BUILTIN_PERMISSION_ACTIONS,
  filterMenusByClient,
  hasAllPermissions,
  hasAnyPermission,
  hasPermission,
  parsePermissionAction,
} from './permissions';

describe('permissions helpers', () => {
  it('exposes the 9 builtin standard permission actions in order', () => {
    expect(BUILTIN_PERMISSION_ACTIONS).toHaveLength(9);
    expect(BUILTIN_PERMISSION_ACTIONS.map((a) => a.code)).toEqual([
      'select',
      'create',
      'update',
      'delete',
      'import',
      'export',
      'audit',
      'unaudit',
      'other',
    ]);
    expect(BUILTIN_PERMISSION_ACTIONS.map((a) => a.name)).toEqual([
      '查询',
      '新增',
      '修改',
      '删除',
      '导入',
      '导出',
      '审核',
      '反审核',
      '更多功能',
    ]);
    expect(BUILTIN_PERMISSION_ACTIONS.map((a) => a.sort)).toEqual([
      1, 2, 3, 4, 5, 6, 7, 8, 9,
    ]);
  });

  it('parses standard 9 actions, standalone actions, legacy codes, and invalid inputs', () => {
    expect(parsePermissionAction('system:user:select')).toEqual({
      scope: 'system:user',
      action: 'select',
    });
    expect(parsePermissionAction('system:user:create')).toEqual({
      scope: 'system:user',
      action: 'create',
    });
    expect(parsePermissionAction('lc:sales_order:audit')).toEqual({
      scope: 'lc:sales_order',
      action: 'audit',
    });
    expect(parsePermissionAction('lc:sales_order:unaudit')).toEqual({
      scope: 'lc:sales_order',
      action: 'unaudit',
    });
    expect(parsePermissionAction('lc:sales_order:other')).toEqual({
      scope: 'lc:sales_order',
      action: 'other',
    });

    // Standalone action codes (*:action:*)
    expect(parsePermissionAction('lc:sales_order:action:close_order')).toEqual({
      scope: 'lc:sales_order',
      action: 'standalone',
      standaloneCode: 'close_order',
    });
    expect(parsePermissionAction('system:user:action:custom_sync')).toEqual({
      scope: 'system:user',
      action: 'standalone',
      standaloneCode: 'custom_sync',
    });

    // Legacy fallback recognition
    expect(parsePermissionAction('system:user:view')).toEqual({
      scope: 'system:user',
      action: 'select',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:user:list')).toEqual({
      scope: 'system:user',
      action: 'select',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:user:add')).toEqual({
      scope: 'system:user',
      action: 'create',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:user:edit')).toEqual({
      scope: 'system:user',
      action: 'update',
      isLegacy: true,
    });
    expect(parsePermissionAction('lc:po:confirm')).toEqual({
      scope: 'lc:po',
      action: 'audit',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:user:resetPwd')).toEqual({
      scope: 'system:user',
      action: 'other',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:tenant:menu')).toEqual({
      scope: 'system:tenant',
      action: 'other',
      isLegacy: true,
    });
    expect(parsePermissionAction('system:log:clean')).toEqual({
      scope: 'system:log',
      action: 'other',
      isLegacy: true,
    });
    expect(parsePermissionAction('lowcode:page:publish')).toEqual({
      scope: 'lowcode:page',
      action: 'other',
      isLegacy: true,
    });
    expect(parsePermissionAction('lc:po:print')).toEqual({
      scope: 'lc:po',
      action: 'other',
      isLegacy: true,
    });

    // Empty or invalid inputs
    expect(parsePermissionAction(undefined)).toBeNull();
    expect(parsePermissionAction(null)).toBeNull();
    expect(parsePermissionAction('')).toBeNull();
    expect(parsePermissionAction('invalid')).toBeNull();
    expect(parsePermissionAction('system:user:unknown_action')).toBeNull();
  });

  it('checks single permission including empty and wildcard', () => {
    expect(hasPermission([], undefined)).toBe(true);
    expect(hasPermission([], null)).toBe(true);
    expect(hasPermission(['system:user:select'], 'system:user:select')).toBe(true);
    expect(hasPermission(['system:user:select'], 'system:user:create')).toBe(false);
    expect(hasPermission(['*'], 'system:user:create')).toBe(true);
    expect(hasPermission(['*:*:*'], 'system:role:delete')).toBe(true);
  });

  it('checks hasAnyPermission and hasAllPermissions', () => {
    const perms = ['system:user:select', 'system:user:update'];

    expect(hasAnyPermission(perms, [])).toBe(true);
    expect(hasAnyPermission(perms, ['system:user:create', 'system:user:update'])).toBe(true);
    expect(hasAnyPermission(perms, ['system:user:create', 'system:user:delete'])).toBe(false);

    expect(hasAllPermissions(perms, ['system:user:select', 'system:user:update'])).toBe(true);
    expect(hasAllPermissions(perms, ['system:user:select', 'system:user:create'])).toBe(false);
  });

  it('filters menu tree recursively by client', () => {
    const menus: MenuTreeNode[] = [
      {
        id: '1',
        type: MenuType.Directory,
        title: '系统管理',
        sort: 1,
        visible: true,
        client: MenuClient.All,
        children: [
          {
            id: '11',
            parentId: '1',
            type: MenuType.Menu,
            title: '用户管理',
            path: '/system/users',
            component: 'system/users',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
          },
          {
            id: '12',
            parentId: '1',
            type: MenuType.Menu,
            title: '移动审批',
            path: '/m/approve',
            sort: 2,
            visible: true,
            client: MenuClient.Mobile,
          },
        ],
      },
      {
        id: '2',
        type: MenuType.Menu,
        title: '移动首页',
        path: '/m/home',
        sort: 2,
        visible: true,
        client: MenuClient.Mobile,
      },
    ];

    const webMenus = filterMenusByClient(menus, 'web');
    expect(webMenus).toHaveLength(1);
    expect(webMenus[0].children).toHaveLength(1);
    expect(webMenus[0].children?.[0].id).toBe('11');

    const mobileMenus = filterMenusByClient(menus, 'mobile');
    expect(mobileMenus).toHaveLength(2);
    expect(mobileMenus[0].children).toHaveLength(1);
    expect(mobileMenus[0].children?.[0].id).toBe('12');
  });
});
