import { describe, expect, it } from 'vitest';
import { MenuClient, MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  ROUTE_COMPONENTS,
  buildDynamicRoutes,
  normalizeComponentKey,
} from './routeRegistry';

describe('routeRegistry', () => {
  it('registers all expected Phase 1..5 component keys', () => {
    const expectedKeys = [
      'system/tenants',
      'system/orgs',
      'system/posts',
      'system/users',
      'system/roles',
      'system/menus',
      'system/dicts',
      'system/logs',
      'lowcode/forms',
      'lowcode/runtime',
      'print/templates',
    ];

    for (const key of expectedKeys) {
      expect(ROUTE_COMPONENTS[key]).toBeDefined();
    }
  });

  it('normalizes component keys and builds dynamic routes including lowCodeFormId menus', () => {
    expect(normalizeComponentKey('/features/system/users/index.tsx')).toBe('system/users');
    expect(normalizeComponentKey('system/roles')).toBe('system/roles');

    const menus: MenuTreeNode[] = [
      {
        id: '1',
        type: MenuType.Directory,
        title: '系统管理',
        path: '/system',
        sort: 1,
        visible: true,
        client: MenuClient.Web,
        children: [
          {
            id: '2',
            parentId: '1',
            type: MenuType.Menu,
            title: '用户管理',
            path: '/system/users',
            component: 'system/users',
            permissionCode: 'system:user:list',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: '3',
                parentId: '2',
                type: MenuType.Button,
                title: '新增用户',
                permissionCode: 'system:user:add',
                sort: 1,
                visible: true,
                client: MenuClient.Web,
              },
            ],
          },
          {
            id: '4',
            parentId: '1',
            type: MenuType.Menu,
            title: '未知页面',
            path: '/system/unknown',
            component: 'system/does-not-exist',
            sort: 2,
            visible: true,
            client: MenuClient.Web,
          },
        ],
      },
      {
        id: '5',
        type: MenuType.Menu,
        title: '采购单',
        path: '/purchase-order',
        lowCodeFormId: '1001',
        lowCodeFormCode: 'purchase_order',
        permissionCode: 'lc:purchase_order:view',
        sort: 2,
        visible: true,
        client: MenuClient.Web,
      },
    ];

    const routes = buildDynamicRoutes(menus);
    expect(routes).toHaveLength(2);
    expect(routes[0]).toMatchObject({
      id: '2',
      path: '/system/users',
      componentKey: 'system/users',
      permissionCode: 'system:user:list',
      Component: ROUTE_COMPONENTS['system/users'],
    });
    expect(routes[1]).toMatchObject({
      id: '5',
      path: '/lowcode/runtime/purchase_order',
      componentKey: 'lowcode/runtime',
      lowCodeFormId: '1001',
      lowCodeFormCode: 'purchase_order',
      Component: ROUTE_COMPONENTS['lowcode/runtime'],
    });
  });
});
