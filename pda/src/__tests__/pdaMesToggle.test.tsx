import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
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
      expect(screen.getByText('作业首页')).toBeInTheDocument();
    });

    expect(screen.queryByTestId('pda-mes-entry-section')).not.toBeInTheDocument();
    expect(screen.queryByText('工位报工')).not.toBeInTheDocument();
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
      permissions: ['lc:pur_receipt:select', 'mes:report:select'],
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

    expect(screen.getByTestId('pda-mes-workstation-btn')).toBeInTheDocument();
  });

  it('navigates to /work/mes from HomePage MES workstation card when enableMes is true and mes:report:select is granted', async () => {
    vi.spyOn(pdaApi, 'bootstrap').mockResolvedValue({
      user: {
        id: '3',
        tenantId: '20',
        account: 'mes_worker',
        name: 'MES工位员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
      permissions: ['mes:report:select', 'mes:report:create'],
      menus: [],
      enableMes: true,
    });

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<HomePage />} />
          <Route path="/mes/station" element={<div data-testid="mes-workstation-route">MES工位路由已打开</div>} />
        </Routes>
      </MemoryRouter>,
    );

    const btn = await screen.findByTestId('pda-mes-workstation-btn');
    expect(btn).toHaveTextContent('工位报工');
    fireEvent.click(btn);

    expect(await screen.findByTestId('mes-workstation-route')).toBeInTheDocument();
  });
});
