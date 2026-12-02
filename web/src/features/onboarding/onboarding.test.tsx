import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import OnboardingWizardPage from './OnboardingWizardPage';
import type { OnboardingStatusDto } from './types';

const mockOnboarding = vi.hoisted(() => ({
  getStatus: vi.fn(),
  complete: vi.fn(),
  dismiss: vi.fn(),
  reopen: vi.fn(),
}));

const mockImportApi = vi.hoisted(() => ({
  downloadTemplate: vi.fn(),
  listMappings: vi.fn(),
  listLogs: vi.fn(),
}));

vi.mock('./api', () => ({
  onboardingApi: mockOnboarding,
}));

vi.mock('@/features/lowcode/runtime/importAuditApi', () => ({
  importApi: mockImportApi,
}));

vi.mock('@/features/lowcode/runtime/ImportWizardDialog', () => ({
  ImportWizardDialog: (props: { open: boolean; code: string; pageName: string }) =>
    props.open ? (
      <div data-testid="mock-import-wizard">{`${props.pageName}(${props.code})`}</div>
    ) : null,
}));

vi.mock('@/features/lowcode/runtime/ImportLogsDrawer', () => ({
  ImportLogsDrawer: () => null,
}));

function LocationProbe() {
  const loc = useLocation();
  return <div data-testid="onboarding-nav">{loc.pathname}</div>;
}

const SAMPLE_STATUS: OnboardingStatusDto = {
  isCompleted: false,
  dismissed: false,
  completedStepCount: 1,
  totalStepCount: 5,
  steps: [
    {
      key: 'org',
      order: 1,
      title: '组织架构设置',
      description: '配置公司与部门结构',
      completed: true,
      count: 2,
      summary: '已配置 2 个启用组织/部门',
      metrics: [{ label: '启用组织数', value: 2 }],
      managePath: '/system/orgs',
      manageLabel: '管理组织架构',
      importPages: [],
    },
    {
      key: 'warehouse',
      order: 2,
      title: '仓库与库位档案',
      description: '维护计量单位、仓库与库位',
      completed: false,
      count: 0,
      summary: '单位 0 项 · 仓库 0 个 · 库位 0 个',
      metrics: [
        { label: '计量单位', value: 0 },
        { label: '仓库数', value: 0 },
        { label: '库位数', value: 0 },
      ],
      managePath: '/lc/md_warehouse',
      manageLabel: '前往仓库档案',
      importPages: [
        { pageCode: 'md_warehouse', pageName: '仓库档案', permissionCode: 'lc:md_warehouse:import' },
      ],
    },
    {
      key: 'material',
      order: 3,
      title: '物料主数据',
      description: '导入物料档案',
      completed: false,
      count: 0,
      summary: '暂未导入物料',
      metrics: [{ label: '启用物料', value: 0 }],
      managePath: '/lc/md_material',
      importPages: [{ pageCode: 'md_material', pageName: '物料档案' }],
    },
    {
      key: 'partner',
      order: 4,
      title: '供应商与客户',
      description: '维护往来单位',
      completed: false,
      count: 0,
      summary: '供应商 0 家 · 客户 0 家',
      metrics: [{ label: '供应商', value: 0 }],
      managePath: '/lc/md_partner',
      importPages: [{ pageCode: 'md_partner', pageName: '往来单位' }],
    },
    {
      key: 'opening_stock',
      order: 5,
      title: '期初库存导入',
      description: '使用专用期初库存单导入建账',
      completed: false,
      count: 0,
      summary: '待导入',
      metrics: [{ label: '期初单总数', value: 0 }],
      managePath: '/lc/inv_opening',
      manageLabel: '前往期初库存单',
      importPages: [{ pageCode: 'inv_opening', pageName: '期初库存单' }],
    },
  ],
};

function renderWizard() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <MemoryRouter initialEntries={['/onboarding']}>
          <Routes>
            <Route path="/onboarding" element={<OnboardingWizardPage />} />
            <Route path="/dashboard" element={<LocationProbe />} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('OnboardingWizardPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.setState({
      user: {
        id: '1',
        tenantId: '1',
        account: 'admin',
        name: '管理员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: true,
      },
      permissions: [],
      menus: [],
      meLoaded: true,
    });
    mockOnboarding.getStatus.mockResolvedValue(SAMPLE_STATUS);
    mockOnboarding.complete.mockResolvedValue({ ...SAMPLE_STATUS, isCompleted: true });
    mockOnboarding.dismiss.mockResolvedValue({ ...SAMPLE_STATUS, dismissed: true });
  });

  it('defaults to first incomplete step, opens embedded import wizard, explains inv_opening, and completes', async () => {
    const user = userEvent.setup();
    renderWizard();

    expect(await screen.findByText('新客户初始化向导')).toBeInTheDocument();
    expect(await screen.findByText(/已完成 1 \/ 5 步/)).toBeInTheDocument();
    // 默认定位到第 2 步（第一个未完成步骤：仓库与库位档案）
    expect(await screen.findByRole('button', { name: '前往仓库档案' })).toBeInTheDocument();

    // 打开批量导入向导
    await user.click(screen.getByRole('button', { name: '上传导入' }));
    expect(await screen.findByTestId('mock-import-wizard')).toHaveTextContent('仓库档案(md_warehouse)');

    // 切换到第 5 步（期初库存导入）
    await user.click(screen.getByText('期初库存导入'));
    expect(
      await screen.findByText('使用专用「期初库存单（inv_opening）」建账'),
    ).toBeInTheDocument();

    // 完成初始化跳转工作台
    await user.click(screen.getByRole('button', { name: '完成初始化' }));
    await waitFor(() => {
      expect(mockOnboarding.complete).toHaveBeenCalled();
    });
    expect(await screen.findByTestId('onboarding-nav')).toHaveTextContent('/dashboard');
  });
});
