import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePdaAuthStore } from './pdaAuthStore';

export const DEFAULT_PDA_DRAFT_TTL_MS = 12 * 60 * 60 * 1000;

interface StoredDraftEnvelope<T> {
  version: 1;
  savedAt: number;
  expiresAt: number;
  data: T;
}

export function buildPdaDraftKey(
  pagePath: string,
  tenantKey?: string | null,
  userKey?: string | null,
): string {
  const t = tenantKey?.trim() || 'default';
  const u = userKey?.trim() || 'anon';
  return `pzd-pda-draft::${t}::${u}::${pagePath}`;
}

export function readPdaDraft<T>(key: string, now = Date.now()): T | null {
  if (typeof window === 'undefined' || !window.localStorage) {
    return null;
  }
  try {
    const raw = window.localStorage.getItem(key);
    if (!raw) {
      return null;
    }
    const parsed = JSON.parse(raw) as Partial<StoredDraftEnvelope<T>>;
    if (!parsed || typeof parsed !== 'object' || !('data' in parsed)) {
      window.localStorage.removeItem(key);
      return null;
    }
    if (typeof parsed.expiresAt === 'number' && parsed.expiresAt <= now) {
      window.localStorage.removeItem(key);
      return null;
    }
    return parsed.data as T;
  } catch {
    try {
      window.localStorage.removeItem(key);
    } catch {
      // Ignore storage removal failures
    }
    return null;
  }
}

export function writePdaDraft<T>(
  key: string,
  data: T,
  ttlMs = DEFAULT_PDA_DRAFT_TTL_MS,
  now = Date.now(),
): void {
  if (typeof window === 'undefined' || !window.localStorage) {
    return;
  }
  try {
    const envelope: StoredDraftEnvelope<T> = {
      version: 1,
      savedAt: now,
      expiresAt: now + ttlMs,
      data,
    };
    window.localStorage.setItem(key, JSON.stringify(envelope));
  } catch {
    // Ignore quota / private mode storage errors
  }
}

export function removePdaDraft(key: string): void {
  if (typeof window === 'undefined' || !window.localStorage) {
    return;
  }
  try {
    window.localStorage.removeItem(key);
  } catch {
    // Ignore storage removal failures
  }
}

export interface UsePdaDraftOptions<T> {
  pagePath: string;
  ttlMs?: number;
  isEmpty?: (data: T) => boolean;
}

export function usePdaDraft<T>(options: UsePdaDraftOptions<T>) {
  const { pagePath, ttlMs = DEFAULT_PDA_DRAFT_TTL_MS, isEmpty } = options;

  const activeTenantId = usePdaAuthStore((s) => s.activeTenantId);
  const tenantCode = usePdaAuthStore((s) => s.tenantCode);
  const userId = usePdaAuthStore((s) => s.user?.id);
  const userTenantId = usePdaAuthStore((s) => s.user?.tenantId);
  const userAccount = usePdaAuthStore((s) => s.user?.account);

  const storageKey = useMemo(
    () =>
      buildPdaDraftKey(
        pagePath,
        activeTenantId ?? userTenantId ?? tenantCode,
        userId ?? userAccount,
      ),
    [activeTenantId, pagePath, tenantCode, userAccount, userId, userTenantId],
  );

  const isEmptyRef = useRef(isEmpty);
  useEffect(() => {
    isEmptyRef.current = isEmpty;
  }, [isEmpty]);

  const skipNextSaveRef = useRef(false);

  const [initialState] = useState<{ draft: T | null; restored: boolean }>(() => {
    const loaded = readPdaDraft<T>(storageKey);
    const hasContent = loaded !== null && !(isEmpty?.(loaded) ?? false);
    return {
      draft: hasContent ? loaded : null,
      restored: hasContent,
    };
  });

  const [restoredNotice, setRestoredNotice] = useState<boolean>(initialState.restored);

  const saveDraft = useCallback(
    (data: T) => {
      if (skipNextSaveRef.current) {
        skipNextSaveRef.current = false;
        return;
      }
      if (isEmptyRef.current?.(data)) {
        removePdaDraft(storageKey);
        return;
      }
      writePdaDraft(storageKey, data, ttlMs);
    },
    [storageKey, ttlMs],
  );

  const clearDraft = useCallback(() => {
    skipNextSaveRef.current = true;
    removePdaDraft(storageKey);
    setRestoredNotice(false);
  }, [storageKey]);

  const dismissNotice = useCallback(() => {
    setRestoredNotice(false);
  }, []);

  return {
    storageKey,
    initialDraft: initialState.draft,
    restoredNotice,
    saveDraft,
    clearDraft,
    dismissNotice,
  };
}
