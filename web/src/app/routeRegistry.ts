import { lazy, type ComponentType, type LazyExoticComponent } from 'react';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';

export type LazyPageComponent = LazyExoticComponent<ComponentType>;

export const ROUTE_COMPONENTS: Record<string, LazyPageComponent> = {
  'system/tenants': lazy(() => import('@/features/system/tenants')),
  'system/orgs': lazy(() => import('@/features/system/orgs')),
  'system/posts': lazy(() => import('@/features/system/posts')),
  'system/users': lazy(() => import('@/features/system/users')),
  'system/roles': lazy(() => import('@/features/system/roles')),
  'system/menus': lazy(() => import('@/features/system/menus')),
  'system/dicts': lazy(() => import('@/features/system/dicts')),
  'system/logs': lazy(() => import('@/features/system/logs')),
  'system/outbox': lazy(() => import('@/features/system/outbox')),
  'system/params': lazy(() => import('@/features/system/params')),
  'system/serials': lazy(() => import('@/features/system/serials')),
  'system/tasks': lazy(() => import('@/features/system/tasks')),
  'lowcode/config': lazy(() => import('@/features/lowcode/config')),
  'lowcode/datasources': lazy(() => import('@/features/lowcode/datasources')),
  'lowcode/transitions': lazy(() => import('@/features/lowcode/transitions')),
  'lowcode/runtime': lazy(() => import('@/features/lowcode/runtime')),
  'print/templates': lazy(() => import('@/features/print/templates')),
  'print/requests': lazy(() => import('@/features/print/requests')),
  'barcode/generate': lazy(() => import('@/features/barcode/generate')),
  'barcode/records': lazy(() => import('@/features/barcode/records')),
  'barcode/containers': lazy(() => import('@/features/barcode/containers')),
  'inventory/balances': lazy(() => import('@/features/inventory/balances')),
  'inventory/ledger': lazy(() => import('@/features/inventory/ledger')),
  'inventory/locks': lazy(() => import('@/features/inventory/locks')),
  'inventory/fifo-violations': lazy(() => import('@/features/inventory/fifo-violations')),
  'inventory/checks': lazy(() => import('@/features/inventory/checks')),
  'inventory/trace': lazy(() => import('@/features/inventory/trace')),
};

export interface DynamicRouteItem {
  id: string;
  path: string;
  title: string;
  componentKey: string;
  Component: LazyPageComponent;
  permissionCode?: string | null;
  keepAlive?: boolean;
  lowCodeFormId?: string | null;
  lowCodeFormCode?: string | null;
}

export function normalizeComponentKey(component?: string | null): string | null {
  if (!component) {
    return null;
  }
  const cleaned = component
    .trim()
    .replace(/^\/+/, '')
    .replace(/^features\//, '')
    .replace(/\/index(\.tsx?)?$/, '')
    .replace(/\.tsx?$/, '');
  return cleaned || null;
}

export function normalizeRoutePath(path?: string | null): string | null {
  if (!path) {
    return null;
  }
  const trimmed = path.trim();
  if (!trimmed) {
    return null;
  }
  return trimmed.startsWith('/') ? trimmed : `/${trimmed}`;
}

/** 解析菜单对应的前端路由路径（低代码页面统一指向 /lc/:code） */
export function resolveMenuRoutePath(menu: MenuTreeNode): string | null {
  if (menu.lowCodeFormId) {
    const normalized = normalizeRoutePath(menu.path);
    if (
      normalized &&
      normalized.startsWith('/lc/') &&
      normalized !== '/lc/pages' &&
      normalized !== '/lc/datasources'
    ) {
      return normalized;
    }
    const code = menu.lowCodeFormCode || menu.lowCodeFormId;
    return `/lc/${code}`;
  }
  return normalizeRoutePath(menu.path);
}

export function buildDynamicRoutes(menus: readonly MenuTreeNode[]): DynamicRouteItem[] {
  const routes: DynamicRouteItem[] = [];
  const seenPaths = new Set<string>();

  const walk = (nodes: readonly MenuTreeNode[]) => {
    for (const node of nodes) {
      if (node.type === MenuType.Button) {
        continue;
      }

      if (node.lowCodeFormId) {
        const path = resolveMenuRoutePath(node);
        const Component = ROUTE_COMPONENTS['lowcode/runtime'];
        if (path && !seenPaths.has(path)) {
          seenPaths.add(path);
          routes.push({
            id: node.id,
            path,
            title: node.title,
            componentKey: 'lowcode/runtime',
            Component,
            permissionCode: node.permissionCode,
            keepAlive: node.keepAlive,
            lowCodeFormId: node.lowCodeFormId,
            lowCodeFormCode: node.lowCodeFormCode,
          });
        }
      } else {
        const componentKey = normalizeComponentKey(node.component);
        const path = normalizeRoutePath(node.path);
        const Component: LazyPageComponent | undefined = componentKey
          ? ROUTE_COMPONENTS[componentKey]
          : undefined;

        if (componentKey && path && Component && !seenPaths.has(path)) {
          seenPaths.add(path);
          routes.push({
            id: node.id,
            path,
            title: node.title,
            componentKey,
            Component,
            permissionCode: node.permissionCode,
            keepAlive: node.keepAlive,
          });
        }
      }

      if (node.children && node.children.length > 0) {
        walk(node.children);
      }
    }
  };

  walk(menus);
  return routes;
}
