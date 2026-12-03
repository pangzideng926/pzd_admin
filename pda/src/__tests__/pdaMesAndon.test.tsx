import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { usePdaAuthStore } from '@/core/pdaAuthStore';
import * as pdaFeedback from '@/core/pdaFeedback';
import { pdaHttpClient } from '@/core/pdaHttp';
import { usePdaPendingSubmitStore } from '@/core/pdaSubmitGuard';
import MesAndonPage, { type PdaAndonCallDto } from '@/pages/MesAndonPage';

function setAndonAuth() {
  usePdaAuthStore.setState({
    accessToken: 'mes-andon-token',
    user: {
      id: '10',
      tenantId: '1',
      account: 'andon_op',
      name: '产线班长',
      status: 1,
      isSuperAdmin: false,
      isTenantAdmin: false,
    },
    permissions: [
      'mes:andon:select',
      'mes:andon:create',
      'mes:andon:acknowledge',
      'mes:andon:resolve',
    ],
    enableMes: true,
    tenantCode: 'default',
    meLoaded: true,
    isOnline: true,
  });
}

function makeCall(overrides?: Partial<PdaAndonCallDto>): PdaAndonCallDto {
  return {
    id: '9001',
    callNo: 'AD-20261203-0001',
    callType: 'equipment',
    callTypeName: '设备故障',
    workCenterId: '601',
    workCenterCode: 'WC-01',
    workCenterName: '一号CNC产线',
    equipmentId: '701',
    equipmentCode: 'CNC-01',
    equipmentName: '五轴加工中心',
    description: '主轴过载报警',
    status: 'Open',
    currentLevel: 1,
    reportedByName: '产线班长',
    reportedAt: '2026-12-03T08:00:00Z',
    ...overrides,
  };
}

describe('PDA MesAndonPage', () => {
  beforeEach(() => {
    localStorage.clear();
    usePdaAuthStore.getState().clearAuth();
    usePdaPendingSubmitStore.getState().clearPending();
    vi.restoreAllMocks();
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: true,
    });
    setAndonAuth();
  });

  it('triggers one-click Andon call, plays feedback, and supports acknowledge and resolve', async () => {
    const feedbackSpy = vi.spyOn(pdaFeedback, 'playScanFeedback');
    const createdCall = makeCall();
    const ackedCall = makeCall({ status: 'Acknowledged', responseSeconds: 30 });
    let activeList: PdaAndonCallDto[] = [];

    vi.spyOn(pdaHttpClient, 'get').mockImplementation(async (url: string) => {
      if (url === '/pda/mes/andon/options') {
        return {
          workCenters: [
            { id: '601', code: 'WC-01', name: '一号CNC产线', equipmentId: '701' },
          ],
          equipments: [
            {
              id: '701',
              equipmentCode: 'CNC-01',
              equipmentName: '五轴加工中心',
              workCenterId: '601',
              workCenterName: '一号CNC产线',
              status: 'Running',
            },
          ],
          activeCalls: [],
        };
      }
      if (url === '/pda/mes/andon/calls') {
        return { items: activeList, total: activeList.length };
      }
      return {};
    });

    const postSpy = vi
      .spyOn(pdaHttpClient, 'post')
      .mockImplementation(async (url: string) => {
        if (url === '/pda/mes/andon/call') {
          activeList = [createdCall];
          return {
            duplicated: false,
            idempotencyKey: 'k1',
            data: createdCall,
          };
        }
        if (url === '/pda/mes/andon/calls/9001/acknowledge') {
          activeList = [ackedCall];
          return {
            duplicated: false,
            idempotencyKey: 'k2',
            data: ackedCall,
          };
        }
        if (url === '/pda/mes/andon/calls/9001/resolve') {
          activeList = [];
          return {
            duplicated: false,
            idempotencyKey: 'k3',
            data: makeCall({ status: 'Resolved', resolveSeconds: 120 }),
          };
        }
        return {};
      });

    render(
      <MemoryRouter>
        <MesAndonPage />
      </MemoryRouter>,
    );

    await waitFor(() => {
      expect(screen.getByLabelText(/工作中心/)).toHaveValue('601');
    });

    fireEvent.click(screen.getByTestId('andon-type-btn-material'));
    fireEvent.change(screen.getByLabelText('异常描述（可选）'), {
      target: { value: '主轴过载报警' },
    });
    fireEvent.click(screen.getByRole('button', { name: '一键发起安灯呼叫' }));

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/pda/mes/andon/call',
        expect.objectContaining({
          callType: 'material',
          workCenterId: '601',
          equipmentId: '701',
          description: '主轴过载报警',
        }),
        expect.objectContaining({
          headers: expect.objectContaining({ 'Idempotency-Key': expect.any(String) }),
        }),
      );
      expect(screen.getByTestId('andon-call-card-AD-20261203-0001')).toBeInTheDocument();
    });
    expect(feedbackSpy).toHaveBeenCalledWith('success');

    // 一键响应
    fireEvent.click(screen.getByTestId('andon-ack-btn-AD-20261203-0001'));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/pda/mes/andon/calls/9001/acknowledge',
        expect.any(Object),
        expect.objectContaining({
          headers: expect.objectContaining({ 'Idempotency-Key': expect.any(String) }),
        }),
      );
      expect(screen.getByText('处理中')).toBeInTheDocument();
    });

    // 一键解决
    fireEvent.click(screen.getByTestId('andon-resolve-btn-AD-20261203-0001'));
    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledWith(
        '/pda/mes/andon/calls/9001/resolve',
        expect.objectContaining({ resumeEquipment: true }),
        expect.objectContaining({
          headers: expect.objectContaining({ 'Idempotency-Key': expect.any(String) }),
        }),
      );
      expect(screen.getByText('当前产线无进行中安灯呼叫')).toBeInTheDocument();
    });
  });

  it('blocks submission and shows offline warning when offline', async () => {
    Object.defineProperty(navigator, 'onLine', {
      configurable: true,
      value: false,
    });
    usePdaAuthStore.setState({ isOnline: false });

    const postSpy = vi.spyOn(pdaHttpClient, 'post');
    vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({
      workCenters: [],
      equipments: [],
      activeCalls: [],
    });

    render(
      <MemoryRouter>
        <MesAndonPage />
      </MemoryRouter>,
    );

    expect(screen.getByTestId('andon-offline-warning')).toHaveTextContent(
      '当前网络离线，禁止发起或处置安灯呼叫',
    );
    expect(screen.getByRole('button', { name: '离线状态禁止提交' })).toBeDisabled();
    expect(postSpy).not.toHaveBeenCalled();
  });

  it('shows friendly Chinese notice without calling MES APIs when enableMes is false and supports returning home (#101)', async () => {
    usePdaAuthStore.setState({ enableMes: false, meLoaded: true });
    const getSpy = vi.spyOn(pdaHttpClient, 'get').mockResolvedValue({});
    const postSpy = vi.spyOn(pdaHttpClient, 'post').mockResolvedValue({});

    render(
      <MemoryRouter initialEntries={['/work/andon']}>
        <Routes>
          <Route path="/work/andon" element={<MesAndonPage />} />
          <Route path="/" element={<div data-testid="pda-home-route">PDA首页</div>} />
        </Routes>
      </MemoryRouter>,
    );

    const notice = await screen.findByTestId('mes-disabled-notice');
    expect(notice).toHaveTextContent('当前租户未开启 MES 生产制造功能');
    expect(getSpy).not.toHaveBeenCalled();
    expect(postSpy).not.toHaveBeenCalled();

    const backBtn = screen.getByTestId('mes-disabled-back-home');
    expect(backBtn).toHaveClass('min-h-10');
    fireEvent.click(backBtn);

    expect(await screen.findByTestId('pda-home-route')).toBeInTheDocument();
  });
});
