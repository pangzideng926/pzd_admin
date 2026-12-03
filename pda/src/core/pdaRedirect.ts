export function buildLoginRedirectUrl(currentPath?: string | null): string {
  const raw = currentPath?.trim() || '';
  if (!raw || raw === '/login' || raw.startsWith('/login?')) {
    return '/login';
  }
  if (!raw.startsWith('/') || raw.startsWith('//')) {
    return '/login';
  }
  return `/login?redirect=${encodeURIComponent(raw)}`;
}

export function resolveSafeRedirectPath(rawRedirect?: string | null): string {
  const candidate = rawRedirect?.trim() || '';
  if (
    !candidate ||
    !candidate.startsWith('/') ||
    candidate.startsWith('//') ||
    candidate.includes('://') ||
    candidate === '/login' ||
    candidate.startsWith('/login?')
  ) {
    return '/';
  }
  return candidate;
}
