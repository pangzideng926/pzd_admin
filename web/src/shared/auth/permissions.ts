import { MenuClient, type MenuTreeNode } from '../api/types';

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
