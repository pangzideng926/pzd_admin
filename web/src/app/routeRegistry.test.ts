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
      'lowcode/config',
      'lowcode/datasources',
      'lowcode/runtime',
      'print/templates',
      'print/requests',
      'barcode/generate',
      'barcode/records',
      'barcode/containers',
      'inventory/balances',
      'inventory/ledger',
      'inventory/locks',
      'inventory/fifo-violations',
      'inventory/checks',
      'inventory/trace',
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
            permissionCode: 'system:user:select',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            children: [
              {
                id: '3',
                parentId: '2',
                type: MenuType.Button,
                title: '新增用户',
                permissionCode: 'system:user:create',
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
        id: '6',
        type: MenuType.Directory,
        title: '低代码平台',
        path: '/lc',
        sort: 2,
        visible: true,
        client: MenuClient.Web,
        children: [
          {
            id: '7',
            parentId: '6',
            type: MenuType.Menu,
            title: '页面配置',
            path: '/lc/pages',
            component: 'lowcode/config',
            permissionCode: 'lowcode:page:select',
            sort: 1,
            visible: true,
            client: MenuClient.Web,
          },
          {
            id: '8',
            parentId: '6',
            type: MenuType.Menu,
            title: 'SQL 数据源',
            path: '/lc/datasources',
            component: 'lowcode/datasources',
            permissionCode: 'lowcode:datasource:select',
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
        path: '/lc/purchase_order',
        lowCodeFormId: '1001',
        lowCodeFormCode: 'purchase_order',
        permissionCode: 'lc:purchase_order:select',
        sort: 3,
        visible: true,
        client: MenuClient.Web,
      },
    ];

    const routes = buildDynamicRoutes(menus);
    expect(routes).toHaveLength(4);
    expect(routes[0]).toMatchObject({
      id: '2',
      path: '/system/users',
      componentKey: 'system/users',
      permissionCode: 'system:user:select',
      Component: ROUTE_COMPONENTS['system/users'],
    });
    expect(routes[1]).toMatchObject({
      id: '7',
      path: '/lc/pages',
      componentKey: 'lowcode/config',
      permissionCode: 'lowcode:page:select',
      Component: ROUTE_COMPONENTS['lowcode/config'],
    });
    expect(routes[2]).toMatchObject({
      id: '8',
      path: '/lc/datasources',
      componentKey: 'lowcode/datasources',
      permissionCode: 'lowcode:datasource:select',
      Component: ROUTE_COMPONENTS['lowcode/datasources'],
    });
    expect(routes[3]).toMatchObject({
      id: '5',
      path: '/lc/purchase_order',
      componentKey: 'lowcode/runtime',
      lowCodeFormId: '1001',
      lowCodeFormCode: 'purchase_order',
      Component: ROUTE_COMPONENTS['lowcode/runtime'],
    });
  });
});
