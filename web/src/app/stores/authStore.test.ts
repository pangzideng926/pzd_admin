import { beforeEach, describe, expect, it } from 'vitest';
import { useAuthStore } from './authStore';

describe('useAuthStore enableMes state', () => {
  beforeEach(() => {
    useAuthStore.getState().clearAuth();
  });

  it('defaults enableMes to false, stores enableMes from setMe, and resets on clearAuth', () => {
    expect(useAuthStore.getState().enableMes).toBe(false);

    useAuthStore.getState().setMe({
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: ['qm:stage_inspect:select'],
      enableMes: true,
    });
    expect(useAuthStore.getState().enableMes).toBe(true);

    useAuthStore.getState().setMe({
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: ['qm:stage_inspect:select'],
    });
    expect(useAuthStore.getState().enableMes).toBe(false);

    useAuthStore.getState().setMe({
      user: {
        id: '1',
        tenantId: '10',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      menus: [],
      permissions: [],
      enableMes: true,
    });
    expect(useAuthStore.getState().enableMes).toBe(true);

    useAuthStore.getState().clearAuth();
    expect(useAuthStore.getState().enableMes).toBe(false);
  });
});
