import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { MenuClient, MenuType } from '@shared/api/types';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import { pdaApi } from '@/core/pdaHttp';
import HomePage from '@/pages/HomePage';

describe('PDA MES tenant toggle gating', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    vi.restoreAllMocks();
  });

  it('defaults enableMes to false and stores enableMes from setMe / setBootstrap and resets on clearAuth', () => {
    expect(usePdaAuthStore.getState().enableMes).toBe(false);

    usePdaAuthStore.getState().setMe({
      user: {
        id: '1',
        tenantId: '10',
        account: 'op1',
        name: '操作员1',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      menus: [],
      permissions: ['lc:pur_receipt:select'],
      enableMes: true,
    });
    expect(usePdaAuthStore.getState().enableMes).toBe(true);

    usePdaAuthStore.getState().setMe({
      user: {
        id: '1',
        tenantId: '10',
        account: 'op1',
        name: '操作员1',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      menus: [],
      permissions: ['lc:pur_receipt:select'],
      enableMes: false,
    });
    expect(usePdaAuthStore.getState().enableMes).toBe(false);

    usePdaAuthStore.getState().setBootstrap({
      user: {
        id: '1',
        tenantId: '10',
        account: 'op1',
        name: '操作员1',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      menus: [
        {
          id: 'm1',
          type: MenuType.Menu,
          title: '采购入库',
          path: '/work/purchase',
          sort: 1,
          visible: true,
          client: MenuClient.Mobile,
        },
      ],
      permissions: ['lc:pur_receipt:select'],
      enableMes: true,
    });
    expect(usePdaAuthStore.getState().enableMes).toBe(true);

    usePdaAuthStore.getState().clearAuth();
    expect(usePdaAuthStore.getState().enableMes).toBe(false);
  });

  it('hides MES workstation entry container on HomePage when enableMes is false', async () => {
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '1',
        tenantId: '10',
        account: 'wms_op',
        name: '纯WMS操作员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['lc:pur_receipt:select'],
      menus: [],
      enableMes: false,
    });

    render(
      <MemoryRouter>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByText('WMS 作业工作台')).toBeInTheDocument();
    });

    expect(screen.queryByTestId('pda-mes-entry-section')).not.toBeInTheDocument();
    expect(screen.queryByText('MES 工位作业入口')).not.toBeInTheDocument();
  });

  it('renders MES workstation entry container on HomePage when enableMes is true', async () => {
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '2',
        tenantId: '20',
        account: 'mes_op',
        name: 'MES操作员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['lc:pur_receipt:select'],
      menus: [],
      enableMes: true,
    });

    render(
      <MemoryRouter>
        <HomePage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByTestId('pda-mes-entry-section')).toBeInTheDocument();
    });

    expect(screen.getByText('MES 工位作业入口')).toBeInTheDocument();
  });
});
