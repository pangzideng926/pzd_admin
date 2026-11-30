import { MenuClient, type MenuTreeNode } from '../api/types';

export type PermissionActionCode =
  | 'select'
  | 'create'
  | 'update'
  | 'delete'
  | 'import'
  | 'export'
  | 'audit'
  | 'unaudit'
  | 'other';

export interface PermissionActionMeta {
  code: PermissionActionCode;
  name: string;
  sort: number;
  description: string;
}

export const BUILTIN_PERMISSION_ACTIONS: readonly PermissionActionMeta[] = [
  { code: 'select', name: '查询', sort: 1, description: '菜单可见、可打开列表和详情' },
  { code: 'create', name: '新增', sort: 2, description: '新增与拉单新增' },
  { code: 'update', name: '修改', sort: 3, description: '编辑与保存' },
  { code: 'delete', name: '删除', sort: 4, description: '单条或批量软删除' },
  { code: 'import', name: '导入', sort: 5, description: 'Excel / CSV 批量导入' },
  { code: 'export', name: '导出', sort: 6, description: '导出文件' },
  { code: 'audit', name: '审核', sort: 7, description: '确认与审核共用' },
  { code: 'unaudit', name: '反审核', sort: 8, description: '取消确认与反审核共用' },
  {
    code: 'other',
    name: '更多功能',
    sort: 9,
    description: '打印、重置密码、租户菜单、日志清理、页面发布、下推、挂起及普通自定义操作总开关',
  },
];

const STANDARD_ACTION_SET = new Set<string>(
  BUILTIN_PERMISSION_ACTIONS.map((item) => item.code),
);

const LEGACY_ACTION_MAP: Readonly<Record<string, PermissionActionCode>> = {
  view: 'select',
  list: 'select',
  add: 'create',
  edit: 'update',
  confirm: 'audit',
  unconfirm: 'unaudit',
  resetPwd: 'other',
  resetpwd: 'other',
  menu: 'other',
  clean: 'other',
  publish: 'other',
  print: 'other',
};

export interface ParsedPermissionAction {
  scope: string;
  action: PermissionActionCode | 'standalone';
  standaloneCode?: string;
  isLegacy?: boolean;
}

/**
 * 解析权限码为标准动作或独立权限。
 * 支持标准 9 动作（`{scope}:{action}`）、独立权限（`{scope}:action:{code}`）以及遗留旧码兜底识别。
 */
export function parsePermissionAction(
  permissionCode?: string | null,
): ParsedPermissionAction | null {
  const trimmed = permissionCode?.trim();
  if (!trimmed) {
    return null;
  }

  const standaloneMatch = /^(.+):action:([^:]+)$/.exec(trimmed);
  if (standaloneMatch) {
    return {
      scope: standaloneMatch[1],
      action: 'standalone',
      standaloneCode: standaloneMatch[2],
    };
  }

  const lastColon = trimmed.lastIndexOf(':');
  if (lastColon <= 0 || lastColon === trimmed.length - 1) {
    return null;
  }

  const scope = trimmed.slice(0, lastColon);
  const rawAction = trimmed.slice(lastColon + 1);

  if (STANDARD_ACTION_SET.has(rawAction)) {
    return {
      scope,
      action: rawAction as PermissionActionCode,
    };
  }

  const legacyMapped =
    LEGACY_ACTION_MAP[rawAction] ?? LEGACY_ACTION_MAP[rawAction.toLowerCase()];
  if (legacyMapped) {
    return {
      scope,
      action: legacyMapped,
      isLegacy: true,
    };
  }

  return null;
}

export function hasPermission(
  permissions: readonly string[],
  code?: string | null,
): boolean {
  if (!code) {
    return true;
  }
  if (permissions.includes('*') || permissions.includes('*:*:*')) {
    return true;
  }
  return permissions.includes(code);
}

export function hasAnyPermission(
  permissions: readonly string[],
  codes: readonly string[],
): boolean {
  if (codes.length === 0) {
    return true;
  }
  return codes.some((code) => hasPermission(permissions, code));
}

export function hasAllPermissions(
  permissions: readonly string[],
  codes: readonly string[],
): boolean {
  return codes.every((code) => hasPermission(permissions, code));
}

export function filterMenusByClient(
  menus: readonly MenuTreeNode[],
  client: 'web' | 'mobile' = MenuClient.Web,
): MenuTreeNode[] {
  const target = client.toLowerCase();

  return menus.reduce<MenuTreeNode[]>((acc, node) => {
    const nodeClient = String(node.client ?? MenuClient.Web).toLowerCase();
    if (nodeClient !== MenuClient.All && nodeClient !== target) {
      return acc;
    }

    const filteredChildren = node.children
      ? filterMenusByClient(node.children, client)
      : undefined;

    acc.push({
      ...node,
      children: filteredChildren,
    });
    return acc;
  }, []);
}
