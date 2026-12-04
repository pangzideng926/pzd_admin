import { create } from 'zustand';
import { usePdaAuthStore } from './pdaAuthStore';
import { pdaHttpClient } from './pdaHttp';
import { createIdempotencyKey, extractSubmitDocNo } from './pdaSubmitGuard';

export type OfflineQueueItemStatus = 'pending' | 'syncing' | 'failed';

export interface PdaOfflineQueueItem {
  id: string;
  idempotencyKey: string;
  actionLabel: string;
  summary: string;
  method: 'POST' | 'PUT';
  endpoint: string;
  body: unknown;
  createdAt: string;
  status: OfflineQueueItemStatus;
  errorMessage?: string;
}

export interface PdaOfflineEnqueueInput {
  id?: string;
  idempotencyKey?: string;
  actionLabel: string;
  summary: string;
  method: 'POST' | 'PUT';
  endpoint: string;
  body: unknown;
  createdAt?: string;
}

export interface PdaOfflineSyncSummary {
  succeeded: number;
  failed: number;
  syncedAt: string;
  lastDocNo?: string | null;
  message: string;
}

interface PdaOfflineQueueStoreState {
  scopeKey: string;
  items: PdaOfflineQueueItem[];
  syncing: boolean;
  lastSyncSummary: PdaOfflineSyncSummary | null;
  refreshScope: () => void;
  enqueue: (input: PdaOfflineEnqueueInput) => PdaOfflineQueueItem;
  syncAll: () => Promise<{ succeeded: number; failed: number }>;
  retryItem: (id: string) => Promise<boolean>;
  removeItem: (id: string) => void;
  clearAll: () => void;
}

export function buildOfflineQueueKey(
  tenantKey?: string | null,
  userKey?: string | null,
): string {
  const t = tenantKey?.trim() || 'default';
  const u = userKey?.trim() || 'anon';
  return `pzd-pda-offline-queue::${t}::${u}`;
}

export function getActiveOfflineQueueScopeKey(): string {
  const auth = usePdaAuthStore.getState();
  return buildOfflineQueueKey(
    auth.activeTenantId ?? auth.user?.tenantId ?? auth.tenantCode,
    auth.user?.id ?? auth.user?.account,
  );
}

function readQueueFromStorage(scopeKey: string): PdaOfflineQueueItem[] {
  if (typeof window === 'undefined' || !window.localStorage) {
    return [];
  }
  try {
    const raw = window.localStorage.getItem(scopeKey);
    if (!raw) {
      return [];
    }
    const parsed = JSON.parse(raw) as unknown;
    if (!Array.isArray(parsed)) {
      return [];
    }
    return parsed
      .filter((item): item is PdaOfflineQueueItem => Boolean(item && typeof item === 'object'))
      .map((item) => ({
        ...item,
        status: item.status === 'failed' ? 'failed' : 'pending',
      }));
  } catch {
    return [];
  }
}

function writeQueueToStorage(scopeKey: string, items: PdaOfflineQueueItem[]): void {
  if (typeof window === 'undefined' || !window.localStorage) {
    return;
  }
  try {
    if (items.length === 0) {
      window.localStorage.removeItem(scopeKey);
    } else {
      window.localStorage.setItem(scopeKey, JSON.stringify(items));
    }
  } catch {
    // Ignore storage quota or private mode failures
  }
}

function extractQueueErrorMessage(err: unknown): string {
  if (err instanceof Error && err.message.trim()) {
    return err.message.trim();
  }
  if (typeof err === 'string' && err.trim()) {
    return err.trim();
  }
  return '离线同步失败，请稍后重试';
}

async function replayQueueItem(item: PdaOfflineQueueItem): Promise<unknown> {
  const headers = { 'Idempotency-Key': item.idempotencyKey };
  if (item.method === 'PUT') {
    return pdaHttpClient.put(item.endpoint, item.body, { headers });
  }
  return pdaHttpClient.post(item.endpoint, item.body, { headers });
}

let activeSyncPromise: Promise<{ succeeded: number; failed: number }> | null = null;
const initialScopeKey = getActiveOfflineQueueScopeKey();

export const usePdaOfflineQueueStore = create<PdaOfflineQueueStoreState>((set, get) => {
  const syncScopeState = () => {
    const scopeKey = getActiveOfflineQueueScopeKey();
    const current = get();
    const stored = readQueueFromStorage(scopeKey);
    const sameScope = current.scopeKey === scopeKey;
    const sameData =
      sameScope && JSON.stringify(current.items) === JSON.stringify(stored);
    if (!sameData) {
      set({
        scopeKey,
        items: stored,
        ...(sameScope ? {} : { lastSyncSummary: null }),
      });
    }
    return scopeKey;
  };

  const commitItems = (scopeKey: string, nextItems: PdaOfflineQueueItem[]) => {
    writeQueueToStorage(scopeKey, nextItems);
    set({ scopeKey, items: nextItems });
  };

  return {
    scopeKey: initialScopeKey,
    items: readQueueFromStorage(initialScopeKey),
    syncing: false,
    lastSyncSummary: null,

    refreshScope: () => {
      syncScopeState();
    },

    enqueue: (input) => {
      const scopeKey = syncScopeState();
      const item: PdaOfflineQueueItem = {
        id: input.id ?? createIdempotencyKey(),
        idempotencyKey: input.idempotencyKey ?? createIdempotencyKey(),
        actionLabel: input.actionLabel,
        summary: input.summary,
        method: input.method,
        endpoint: input.endpoint,
        body: input.body,
        createdAt: input.createdAt ?? new Date().toISOString(),
        status: 'pending',
      };
      const nextItems = [...get().items, item];
      commitItems(scopeKey, nextItems);
      return item;
    },

    removeItem: (id) => {
      const scopeKey = syncScopeState();
      const nextItems = get().items.filter((item) => item.id !== id);
      commitItems(scopeKey, nextItems);
    },

    clearAll: () => {
      const scopeKey = syncScopeState();
      writeQueueToStorage(scopeKey, []);
      set({ scopeKey, items: [], lastSyncSummary: null });
    },

    retryItem: async (id) => {
      const scopeKey = syncScopeState();
      const target = get().items.find((item) => item.id === id);
      if (!target || target.status === 'syncing') {
        return false;
      }

      commitItems(
        scopeKey,
        get().items.map((item) =>
          item.id === id ? { ...item, status: 'syncing', errorMessage: undefined } : item,
        ),
      );
      set({ syncing: true });

      try {
        const res = await replayQueueItem(target);
        const docNo = extractSubmitDocNo(res);
        commitItems(
          scopeKey,
          get().items.filter((item) => item.id !== id),
        );
        set({
          syncing: false,
          lastSyncSummary: {
            succeeded: 1,
            failed: 0,
            syncedAt: new Date().toISOString(),
            lastDocNo: docNo,
            message: docNo
              ? `已同步「${target.actionLabel}」：${docNo}`
              : `已同步「${target.actionLabel}」`,
          },
        });
        return true;
      } catch (err) {
        const errorMessage = extractQueueErrorMessage(err);
        commitItems(
          scopeKey,
          get().items.map((item) =>
            item.id === id ? { ...item, status: 'failed', errorMessage } : item,
          ),
        );
        set({
          syncing: false,
          lastSyncSummary: {
            succeeded: 0,
            failed: 1,
            syncedAt: new Date().toISOString(),
            message: `重试「${target.actionLabel}」失败：${errorMessage}`,
          },
        });
        return false;
      }
    },

    syncAll: async () => {
      if (activeSyncPromise) {
        return activeSyncPromise;
      }

      const run = async (): Promise<{ succeeded: number; failed: number }> => {
        const scopeKey = syncScopeState();
        const fifoIds = get()
          .items.filter((item) => item.status !== 'syncing')
          .map((item) => item.id);

        if (fifoIds.length === 0) {
          return { succeeded: 0, failed: 0 };
        }

        set({ syncing: true });
        let succeeded = 0;
        let failed = 0;
        let lastDocNo: string | null = null;

        try {
          for (const id of fifoIds) {
            const current = get().items.find((item) => item.id === id);
            if (!current) {
              continue;
            }

            commitItems(
              scopeKey,
              get().items.map((item) =>
                item.id === id
                  ? { ...item, status: 'syncing', errorMessage: undefined }
                  : item,
              ),
            );

            try {
              const res = await replayQueueItem(current);
              lastDocNo = extractSubmitDocNo(res) ?? lastDocNo;
              commitItems(
                scopeKey,
                get().items.filter((item) => item.id !== id),
              );
              succeeded += 1;
            } catch (err) {
              const errorMessage = extractQueueErrorMessage(err);
              commitItems(
                scopeKey,
                get().items.map((item) =>
                  item.id === id ? { ...item, status: 'failed', errorMessage } : item,
                ),
              );
              failed += 1;
            }
          }

          if (succeeded > 0 || failed > 0) {
            set({
              lastSyncSummary: {
                succeeded,
                failed,
                syncedAt: new Date().toISOString(),
                lastDocNo,
                message:
                  failed === 0
                    ? `离线队列已同步完成（${succeeded} 条成功）`
                    : `离线队列同步完成：${succeeded} 条成功，${failed} 条失败`,
              },
            });
          }

          return { succeeded, failed };
        } finally {
          set({ syncing: false });
          activeSyncPromise = null;
        }
      };

      activeSyncPromise = run();
      return activeSyncPromise;
    },
  };
});

usePdaAuthStore.subscribe(() => {
  const nextScope = getActiveOfflineQueueScopeKey();
  const state = usePdaOfflineQueueStore.getState();
  if (state.scopeKey !== nextScope) {
    usePdaOfflineQueueStore.setState({
      scopeKey: nextScope,
      items: readQueueFromStorage(nextScope),
      lastSyncSummary: null,
    });
  }
});

if (typeof window !== 'undefined') {
  const w = window as Window & { __pdaOfflineQueueOnlineInstalled?: boolean };
  if (!w.__pdaOfflineQueueOnlineInstalled) {
    w.__pdaOfflineQueueOnlineInstalled = true;
    window.addEventListener('online', () => {
      usePdaAuthStore.getState().setOnline(true);
      const state = usePdaOfflineQueueStore.getState();
      state.refreshScope();
      if (usePdaOfflineQueueStore.getState().items.length > 0) {
        void usePdaOfflineQueueStore.getState().syncAll();
      }
    });
  }
}
