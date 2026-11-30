import { describe, expect, it } from 'vitest';
import { MenuClient, MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  filterMenusByClient,
  hasAllPermissions,
  hasAnyPermission,
  hasPermission,
} from './permissions';

describe('permissions helpers', () => {
  it('checks single permission including empty and wildcard', () => {
    expect(hasPermission([], undefined)).toBe(true);
    expect(hasPermission([], null)).toBe(true);
    expect(hasPermission(['system:user:list'], 'system:user:list')).toBe(true);
    expect(hasPermission(['system:user:list'], 'system:user:add')).toBe(false);
    expect(hasPermission(['*'], 'system:user:add')).toBe(true);
    expect(hasPermission(['*:*:*'], 'system:role:delete')).toBe(true);
  });

  it('checks hasAnyPermission and hasAllPermissions', () => {
    const perms = ['system:user:list', 'system:user:edit'];

    expect(hasAnyPermission(perms, [])).toBe(true);
    expect(hasAnyPermission(perms, ['system:user:add', 'system:user:edit'])).toBe(true);
    expect(hasAnyPermission(perms, ['system:user:add', 'system:user:delete'])).toBe(false);

    expect(hasAllPermissions(perms, ['system:user:list', 'system:user:edit'])).toBe(true);
    expect(hasAllPermissions(perms, ['system:user:list', 'system:user:add'])).toBe(false);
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
