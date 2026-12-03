import { lazy, type ComponentType, type LazyExoticComponent } from 'react';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';

export type LazyPageComponent = LazyExoticComponent<ComponentType>;

export const ROUTE_COMPONENTS: Record<string, LazyPageComponent> = {
  onboarding: lazy(() => import('@/features/onboarding/OnboardingWizardPage')),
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
  'inventory/reports': lazy(() => import('@/features/inventory/reports')),
  'warehouse/picking/pick-lists': lazy(() => import('@/features/warehouse/picking/PickListsPage')),
  'warehouse/picking/waves': lazy(() => import('@/features/warehouse/picking/WavesPage')),
  'warehouse/cycle-count': lazy(() => import('@/features/warehouse/cycle-count')),
  'warehouse/putaway-replenish/putaway-rules': lazy(() => import('@/features/warehouse/putaway-replenish/PutawayRulesPage')),
  'warehouse/putaway-replenish/replenishment': lazy(() => import('@/features/warehouse/putaway-replenish/ReplenishmentPage')),
  'mes/work-centers': lazy(() => import('@/features/mes/WorkCentersPage')),
  'mes/shifts': lazy(() => import('@/features/mes/WorkCentersPage')),
  'mes/work-orders': lazy(() => import('@/features/mes/WorkOrdersPage')),
  'mes/bom-explode': lazy(() => import('@/features/mes/BomExplodePage')),
  'mes/materials': lazy(() =>
    import('@/features/mes/materials').then((m) => ({ default: m.MesMaterialsPage })),
  ),
  'mes/wip': lazy(() =>
    import('@/features/mes/materials').then((m) => ({ default: m.MesWipPage })),
  ),
  'mes/execution/DispatchPage': lazy(() =>
    import('@/features/mes/execution/DispatchPage').then((m) => ({ default: m.DispatchPage })),
  ),
  'mes/execution/ReportsPage': lazy(() =>
    import('@/features/mes/execution/ReportsPage').then((m) => ({ default: m.ReportsPage })),
  ),
  'mes/execution/ProductionBoardPage': lazy(() =>
    import('@/features/mes/execution/ProductionBoardPage').then((m) => ({
      default: m.ProductionBoardPage,
    })),
  ),
  'mes/completion-trace/CompletionReceiptsPage': lazy(
    () => import('@/features/mes/completion-trace/CompletionReceiptsPage'),
  ),
  'mes/completion-trace/GenealogyTracePage': lazy(
    () => import('@/features/mes/completion-trace/GenealogyTracePage'),
  ),
  'mes/equipment/EquipmentPage': lazy(() => import('@/features/mes/equipment/EquipmentPage')),
  'mes/equipment/AndonOeePage': lazy(() => import('@/features/mes/equipment/AndonOeePage')),
  'quality/nonconforming': lazy(() => import('@/features/quality/nonconforming')),
  'quality/plans/InspectPlansPage': lazy(() => import('@/features/quality/plans/InspectPlansPage')),
  'quality/plans/GateLogsPage': lazy(() => import('@/features/quality/plans/GateLogsPage')),
  'quality/closed-loop/NcCapaPage': lazy(() => import('@/features/quality/closed-loop/NcCapaPage')),
  'quality/closed-loop/SupplierQualityPage': lazy(
    () => import('@/features/quality/closed-loop/SupplierQualityPage'),
  ),
  'quality/closed-loop/QualityReportsPage': lazy(
    () => import('@/features/quality/closed-loop/QualityReportsPage'),
  ),
  'quality/stage-inspections/StageInspectionsPage': lazy(
    () => import('@/features/quality/stage-inspections/StageInspectionsPage'),
  ),
};

export interface KnownStaticRoute {
  path: string;
  componentKey: keyof typeof ROUTE_COMPONENTS;
  permissionCode: string;
}

/** 平台已播种的全部静态 Web 路由及其权限编码（供无权限访问已知路由时判定 403 而非 404） */
export const KNOWN_STATIC_ROUTES: ReadonlyArray<KnownStaticRoute> = [
  { path: '/system/tenants', componentKey: 'system/tenants', permissionCode: 'system:tenant:select' },
  { path: '/system/orgs', componentKey: 'system/orgs', permissionCode: 'system:org:select' },
  { path: '/system/posts', componentKey: 'system/posts', permissionCode: 'system:post:select' },
  { path: '/system/users', componentKey: 'system/users', permissionCode: 'system:user:select' },
  { path: '/system/roles', componentKey: 'system/roles', permissionCode: 'system:role:select' },
  { path: '/system/menus', componentKey: 'system/menus', permissionCode: 'system:menu:select' },
  { path: '/system/dicts', componentKey: 'system/dicts', permissionCode: 'system:dict:select' },
  { path: '/system/logs', componentKey: 'system/logs', permissionCode: 'system:log:select' },
  { path: '/system/outbox', componentKey: 'system/outbox', permissionCode: 'system:outbox:select' },
  { path: '/system/params', componentKey: 'system/params', permissionCode: 'system:param:select' },
  { path: '/system/serials', componentKey: 'system/serials', permissionCode: 'system:serial:select' },
  { path: '/system/tasks', componentKey: 'system/tasks', permissionCode: 'system:task:select' },
  { path: '/lc/pages', componentKey: 'lowcode/config', permissionCode: 'lowcode:page:select' },
  { path: '/lc/datasources', componentKey: 'lowcode/datasources', permissionCode: 'lowcode:datasource:select' },
  { path: '/lc/transitions', componentKey: 'lowcode/transitions', permissionCode: 'lowcode:transition:select' },
  { path: '/print/templates', componentKey: 'print/templates', permissionCode: 'print:template:select' },
  { path: '/print/requests', componentKey: 'print/requests', permissionCode: 'print:request:select' },
  { path: '/barcode/generate', componentKey: 'barcode/generate', permissionCode: 'barcode:generate:create' },
  { path: '/barcode/records', componentKey: 'barcode/records', permissionCode: 'barcode:barcode:select' },
  { path: '/barcode/containers', componentKey: 'barcode/containers', permissionCode: 'barcode:container:select' },
  { path: '/inventory/balances', componentKey: 'inventory/balances', permissionCode: 'inv:balance:select' },
  { path: '/inventory/ledger', componentKey: 'inventory/ledger', permissionCode: 'inv:ledger:select' },
  { path: '/inventory/locks', componentKey: 'inventory/locks', permissionCode: 'inv:lock:select' },
  { path: '/inventory/fifo-violations', componentKey: 'inventory/fifo-violations', permissionCode: 'inv:fifo:select' },
  { path: '/inventory/checks', componentKey: 'inventory/checks', permissionCode: 'inv:check:select' },
  { path: '/inventory/trace', componentKey: 'inventory/trace', permissionCode: 'inv:trace:select' },
  { path: '/inventory/reports', componentKey: 'inventory/reports', permissionCode: 'inv:report:select' },
  { path: '/wms/pick-lists', componentKey: 'warehouse/picking/pick-lists', permissionCode: 'wms:pick:select' },
  { path: '/wms/waves', componentKey: 'warehouse/picking/waves', permissionCode: 'wms:wave:select' },
  { path: '/wms/cycle-count', componentKey: 'warehouse/cycle-count', permissionCode: 'wms:cycle_count:select' },
  { path: '/wms/putaway-rules', componentKey: 'warehouse/putaway-replenish/putaway-rules', permissionCode: 'wms:putaway:select' },
  { path: '/wms/replenishment', componentKey: 'warehouse/putaway-replenish/replenishment', permissionCode: 'wms:replenish:select' },
  { path: '/mes/work-centers', componentKey: 'mes/work-centers', permissionCode: 'mes:work_center:select' },
  { path: '/mes/shifts', componentKey: 'mes/shifts', permissionCode: 'mes:shift:select' },
  { path: '/mes/work-orders', componentKey: 'mes/work-orders', permissionCode: 'mes:work_order:select' },
  { path: '/mes/materials', componentKey: 'mes/materials', permissionCode: 'mes:issue:select' },
  { path: '/mes/wip', componentKey: 'mes/wip', permissionCode: 'mes:wip:select' },
  { path: '/mes/dispatch', componentKey: 'mes/execution/DispatchPage', permissionCode: 'mes:dispatch:select' },
  { path: '/mes/reports', componentKey: 'mes/execution/ReportsPage', permissionCode: 'mes:report:select' },
  { path: '/mes/board', componentKey: 'mes/execution/ProductionBoardPage', permissionCode: 'mes:board:select' },
  { path: '/mes/completions', componentKey: 'mes/completion-trace/CompletionReceiptsPage', permissionCode: 'mes:completion:select' },
  { path: '/mes/genealogy', componentKey: 'mes/completion-trace/GenealogyTracePage', permissionCode: 'mes:genealogy:select' },
  { path: '/mes/equipment', componentKey: 'mes/equipment/EquipmentPage', permissionCode: 'mes:equipment:select' },
  { path: '/mes/andon-oee', componentKey: 'mes/equipment/AndonOeePage', permissionCode: 'mes:andon:select' },
  { path: '/quality/nonconforming', componentKey: 'quality/nonconforming', permissionCode: 'qm:review:select' },
  { path: '/qms/inspect-plans', componentKey: 'quality/plans/InspectPlansPage', permissionCode: 'qm:plan:select' },
  { path: '/qms/gate-logs', componentKey: 'quality/plans/GateLogsPage', permissionCode: 'qm:gate:select' },
  { path: '/qms/nc-capa', componentKey: 'quality/closed-loop/NcCapaPage', permissionCode: 'qm:nc:select' },
  { path: '/qms/supplier-quality', componentKey: 'quality/closed-loop/SupplierQualityPage', permissionCode: 'qm:supplier_quality:select' },
  { path: '/qms/reports', componentKey: 'quality/closed-loop/QualityReportsPage', permissionCode: 'qm:report:select' },
  { path: '/qms/stage-inspections', componentKey: 'quality/stage-inspections/StageInspectionsPage', permissionCode: 'qm:stage_inspect:select' },
];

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
      normalized !== '/lc/datasources' &&
      normalized !== '/lc/transitions'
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
