import type { ReactNode } from 'react';
import { useAuthStore } from '@/app/stores/authStore';
import {
  hasAllPermissions,
  hasAnyPermission,
  hasPermission,
} from '@/shared/auth/permissions';

export function useAuth() {
  const permissions = useAuthStore((s) => s.permissions);
  const user = useAuthStore((s) => s.user);
  const isSuperAdmin = Boolean(user?.isSuperAdmin);

  return {
    permissions,
    isSuperAdmin,
    isTenantAdmin: Boolean(user?.isTenantAdmin),
    hasPermission: (code?: string | null) =>
      isSuperAdmin || hasPermission(permissions, code),
    hasAnyPermission: (codes: readonly string[]) =>
      isSuperAdmin || hasAnyPermission(permissions, codes),
    hasAllPermissions: (codes: readonly string[]) =>
      isSuperAdmin || hasAllPermissions(permissions, codes),
  };
}

export interface AuthProps {
  code?: string;
  codes?: readonly string[];
  mode?: 'all' | 'any';
  fallback?: ReactNode;
  children: ReactNode;
}

export function Auth({
  code,
  codes,
  mode = 'all',
  fallback = null,
  children,
}: AuthProps) {
  const auth = useAuth();

  let allowed = true;
  if (code) {
    allowed = auth.hasPermission(code);
  } else if (codes && codes.length > 0) {
    allowed =
      mode === 'any'
        ? auth.hasAnyPermission(codes)
        : auth.hasAllPermissions(codes);
  }

  return allowed ? <>{children}</> : <>{fallback}</>;
}
