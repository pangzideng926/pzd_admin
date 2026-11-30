import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import { convertLegacyActionsToPageActions, type PageConfig } from '@/shared/lowcode';
import type { RuntimeMetaDto } from '../api';
import LowCodeRuntimePage from './index';

const mocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  getRecord: vi.fn(),
  createRecord: vi.fn(),
  updateRecord: vi.fn(),
  deleteRecords: vi.fn(),
  queryOptions: vi.fn(),
  pageWithSummary: vi.fn(),
  changeStatus: vi.fn(),
  executeAction: vi.fn(),
  exportCsv: vi.fn(),
  exportExcel: vi.fn(),
  getPrintData: vi.fn(),
  triggerBlobDownload: vi.fn(),
  schemesList: vi.fn(),
  columnsGet: vi.fn(),
  downloadTemplate: vi.fn(),
  previewImport: vi.fn(),
  executeImport: vi.fn(),
  listMappings: vi.fn(),
  createMapping: vi.fn(),
  updateMapping: vi.fn(),
  deleteMapping: vi.fn(),
  listLogs: vi.fn(),
  getLog: vi.fn(),
  downloadErrorExcel: vi.fn(),
  listChangeLogsByRecord: vi.fn(),
  listChangeLogsByPage: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    getMeta: mocks.getMeta,
    page: mocks.pageWithSummary,
    getRecord: mocks.getRecord,
    createRecord: mocks.createRecord,
    updateRecord: mocks.updateRecord,
    deleteRecords: mocks.deleteRecords,
    queryOptions: mocks.queryOptions,
  },
}));

vi.mock('./runtimeApi', () => ({
  runtimeStep2Api: {
    pageWithSummary: mocks.pageWithSummary,
    changeStatus: mocks.changeStatus,
    executeAction: mocks.executeAction,
    exportCsv: mocks.exportCsv,
    exportExcel: mocks.exportExcel,
    getPrintData: mocks.getPrintData,
  },
  createIdempotencyKey: () => 'test-idem-key',
  createRecordWithPipeline: mocks.createRecord,
  updateRecordWithPipeline: mocks.updateRecord,
  deleteRecordsWithPipeline: mocks.deleteRecords,
  executeSingleAction: vi.fn().mockResolvedValue(null),
  executeBatchAction: mocks.executeAction,
  schemesApi: {
    list: mocks.schemesList,
    create: vi.fn(),
    update: vi.fn(),
    remove: vi.fn(),
  },
  columnsApi: {
    get: mocks.columnsGet,
    save: vi.fn(),
  },
  triggerBlobDownload: mocks.triggerBlobDownload,
}));

vi.mock('./importAuditApi', () => ({
  importApi: {
    downloadTemplate: mocks.downloadTemplate,
    preview: mocks.previewImport,
    execute: mocks.executeImport,
    listMappings: mocks.listMappings,
    createMapping: mocks.createMapping,
    updateMapping: mocks.updateMapping,
    deleteMapping: mocks.deleteMapping,
    listLogs: mocks.listLogs,
    getLog: mocks.getLog,
    downloadErrorExcel: mocks.downloadErrorExcel,
  },
  changeLogsApi: {
    listByRecord: mocks.listChangeLogsByRecord,
    listByPage: mocks.listChangeLogsByPage,
  },
}));

vi.mock('@/features/print/api', () => ({
  printTemplatesApi: {
    byForm: vi.fn().mockResolvedValue([]),
    getByCode: vi.fn(),
  },
}));

beforeAll(() => {
  Object.defineProperty(window, 'matchMedia', {
    writable: true,
    value: vi.fn().mockImplementation((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn(),
    })),
  });

  if (typeof globalThis.ResizeObserver === 'undefined') {
    globalThis.ResizeObserver = class ResizeObserver {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  }

  window.HTMLElement.prototype.scrollIntoView = vi.fn();
  window.HTMLElement.prototype.hasPointerCapture = vi.fn().mockReturnValue(false);
  window.HTMLElement.prototype.setPointerCapture = vi.fn();
  window.HTMLElement.prototype.releasePointerCapture = vi.fn();
});

function buildSampleConfig(): PageConfig {
  return {
    basic: {
      code: 'sales_order',
      name: '销售订单',
      layout: 'masterDetail',
      audit: 'confirmAudit',
      openMode: 'drawer',
      drawer: { placement: 'right', size: 70 },
    },
    header: {
      columns: 2,
      fields: [
        {
          code: 'order_no',
          label: '订单号',
          dataType: 'string',
          length: 64,
          control: 'input',
          required: true,
          list: { show: true, width: 140 },
        },
        {
          code: 'customer_name',
          label: '客户名称',
          dataType: 'string',
          length: 100,
          control: 'input',
          required: true,
          list: { show: true, width: 160 },
        },
      ],
    },
    details: [
      {
        code: 'items',
        title: '订单明细',
        allowAdd: true,
        allowDelete: true,
        fields: [
          {
            code: 'sku',
            label: '商品编码',
            dataType: 'string',
            length: 64,
            control: 'input',
            required: true,
            list: { show: true },
          },
          {
            code: 'qty',
            label: '数量',
            dataType: 'int',
            control: 'int',
            list: { show: true },
          },
        ],
      },
    ],
    actions: convertLegacyActionsToPageActions(
      {
        builtin: {
          add: true,
          edit: true,
          delete: true,
          export: true,
          import: true,
          print: true,
          confirm: true,
          audit: true,
        },
        custom: [],
      },
      'confirmAudit',
    ),
    prints: [],
    rules: [],
    menu: { parentId: '0', sort: 10, client: 'Web' },
  };
}

function renderRuntime(initialEntry = '/lc/sales_order', ui?: ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  const element = ui ?? <LowCodeRuntimePage />;
  return render(
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>
        <MemoryRouter initialEntries={[initialEntry]}>
          <Routes>
            <Route path="/lc/:code" element={element} />
            <Route path="/lc/:code/new" element={element} />
            <Route path="/lc/:code/:id" element={element} />
          </Routes>
        </MemoryRouter>
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('LowCodeRuntimePage Export/Import & ChangeLog Audit', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:create',
        'lc:sales_order:update',
        'lc:sales_order:delete',
        'lc:sales_order:export',
        'lc:sales_order:import',
      ],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'auditor',
        name: '审计员',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });

    const meta: RuntimeMetaDto = {
      pageId: 'page-sales-1',
      code: 'sales_order',
      name: '销售订单',
      version: 1,
      config: buildSampleConfig(),
      fieldPermissions: {},
      permissions: [
        'lc:sales_order:select',
        'lc:sales_order:create',
        'lc:sales_order:update',
        'lc:sales_order:delete',
        'lc:sales_order:export',
        'lc:sales_order:import',
      ],
    };

    mocks.getMeta.mockResolvedValue(meta);
    mocks.schemesList.mockResolvedValue([]);
    mocks.columnsGet.mockResolvedValue({
      pageId: 'page-sales-1',
      pageCode: 'sales_order',
      columns: [],
      showSystemFields: false,
    });
    mocks.queryOptions.mockResolvedValue({ items: [], total: 0 });
    mocks.pageWithSummary.mockResolvedValue({
      items: [
        {
          id: '1001',
          rowVersion: 1,
          docStatus: 0,
          order_no: 'SO-2026-001',
          customer_name: '华东科技',
          createdAt: '2026-11-30T08:00:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
      summary: {},
    });
    mocks.getRecord.mockResolvedValue({
      id: '1001',
      rowVersion: 1,
      docStatus: 0,
      order_no: 'SO-2026-001',
      customer_name: '华东科技',
      items: [{ id: 'item-1', sku: 'SKU-A', qty: 5 }],
    });

    mocks.exportExcel.mockResolvedValue(
      new Blob(['xlsx-bytes'], {
        type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      }),
    );
    mocks.exportCsv.mockResolvedValue(new Blob(['csv-bytes'], { type: 'text/csv' }));

    mocks.downloadTemplate.mockResolvedValue(
      new Blob(['template-xlsx'], {
        type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
      }),
    );

    mocks.previewImport.mockResolvedValue({
      fileName: 'orders.csv',
      columns: ['单号列', '客户列', '客户别名列', '物料编码', '数量'],
      sampleRows: [
        {
          单号列: 'SO-901',
          客户列: '华东科技',
          客户别名列: '华东科技集团',
          物料编码: 'SKU-01',
          数量: 10,
        },
      ],
      totalRows: 2,
      headerFields: [
        {
          code: 'order_no',
          label: '订单号',
          dataType: 'string',
          control: 'input',
          required: true,
          unique: true,
          isSerial: false,
        },
        {
          code: 'customer_name',
          label: '客户名称',
          dataType: 'string',
          control: 'input',
          required: true,
          unique: false,
          isSerial: false,
        },
      ],
      details: [
        {
          code: 'items',
          title: '订单明细',
          fields: [
            {
              code: 'sku',
              label: '商品编码',
              dataType: 'string',
              control: 'input',
              required: true,
              unique: false,
              isSerial: false,
            },
            {
              code: 'qty',
              label: '数量',
              dataType: 'int',
              control: 'int',
              required: false,
              unique: false,
              isSerial: false,
            },
          ],
        },
      ],
      suggestedMapping: {
        headerMapping: {
          order_no: '单号列',
          customer_name: '客户列',
        },
        detailCode: 'items',
        detailMapping: {
          sku: '物料编码',
          qty: '数量',
        },
        groupByColumn: '单号列',
      },
    });

    mocks.listMappings.mockResolvedValue([]);
    mocks.createMapping.mockImplementation(async (_code, req) => ({
      id: 'map-1',
      name: req.name,
      headerMapping: req.headerMapping,
      detailCode: req.detailCode,
      detailMapping: req.detailMapping,
      groupByColumn: req.groupByColumn,
      isDefault: false,
      updatedAt: '2026-11-30T08:30:00Z',
    }));

    mocks.executeImport.mockResolvedValue({
      logId: 'log-101',
      status: 'Partial',
      mode: 'rollback',
      totalRows: 2,
      successRows: 1,
      failedRows: 1,
      errors: [
        {
          rowNumber: 3,
          reason: '客户名称不能为空',
          rawRow: { 单号列: 'SO-902', 客户别名列: '' },
        },
      ],
    });

    mocks.listLogs.mockResolvedValue({
      items: [
        {
          id: 'log-101',
          fileName: 'orders.csv',
          mappingName: '华东标准映射',
          mode: 'rollback',
          totalRows: 2,
          successRows: 1,
          failedRows: 1,
          status: 'Partial',
          operatorAccount: 'auditor',
          operatorName: '审计员',
          createdAt: '2026-11-30T08:40:00Z',
        },
      ],
      total: 1,
      page: 1,
      pageSize: 15,
    });
    mocks.getLog.mockResolvedValue({
      id: 'log-101',
      fileName: 'orders.csv',
      mappingName: '华东标准映射',
      mode: 'rollback',
      totalRows: 2,
      successRows: 1,
      failedRows: 1,
      status: 'Partial',
      operatorAccount: 'auditor',
      operatorName: '审计员',
      createdAt: '2026-11-30T08:40:00Z',
      errors: [
        {
          rowNumber: 3,
          reason: '客户名称不能为空',
          rawRow: { 单号列: 'SO-902', 客户别名列: '' },
        },
      ],
    });
    mocks.downloadErrorExcel.mockResolvedValue(new Blob(['err-xlsx']));

    mocks.listChangeLogsByRecord.mockResolvedValue({
      items: [
        {
          batchId: 'batch-1',
          recordId: '1001',
          action: '编辑',
          operatorId: 'u1',
          operatorAccount: 'zhangsan',
          operatorName: '张三',
          createdAt: '2026-11-30T09:15:30Z',
          entries: [
            {
              id: 'cl-1',
              recordId: '1001',
              batchId: 'batch-1',
              action: '编辑',
              diffType: 'Update',
              tableCode: 'header',
              tableTitle: '单头',
              rowKey: null,
              operatorId: 'u1',
              operatorAccount: 'zhangsan',
              operatorName: '张三',
              createdAt: '2026-11-30T09:15:30Z',
              changes: [
                {
                  fieldCode: 'customer_name',
                  fieldLabel: '客户名称',
                  fieldPath: 'header.customer_name',
                  oldValue: '旧科技',
                  newValue: '华东科技',
                  oldDisplay: '旧科技',
                  newDisplay: '华东科技',
                },
              ],
            },
          ],
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });

    mocks.listChangeLogsByPage.mockResolvedValue({
      items: [
        {
          batchId: 'batch-page-1',
          recordId: '1001',
          action: '确认',
          operatorId: 'u2',
          operatorAccount: 'lisi',
          operatorName: '李四',
          createdAt: '2026-11-30T10:00:00Z',
          entries: [
            {
              id: 'cl-2',
              recordId: '1001',
              batchId: 'batch-page-1',
              action: '确认',
              diffType: 'Status',
              tableCode: 'header',
              tableTitle: '单头',
              rowKey: null,
              operatorId: 'u2',
              operatorAccount: 'lisi',
              operatorName: '李四',
              createdAt: '2026-11-30T10:00:00Z',
              changes: [],
            },
          ],
        },
      ],
      total: 1,
      page: 1,
      pageSize: 20,
    });
  });

  it('exports Excel (.xlsx) and CSV (.csv) from the Export dropdown menu', async () => {
    const user = userEvent.setup();
    renderRuntime();

    expect(await screen.findByText('SO-2026-001')).toBeInTheDocument();

    // 1. 导出 Excel (.xlsx)
    await user.click(screen.getByRole('button', { name: /^导出$/ }));
    await user.click(
      await screen.findByRole('menuitem', { name: /导出 Excel \(\.xlsx\)/ }),
    );
    await waitFor(() => {
      expect(mocks.exportExcel).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({ format: 'xlsx' }),
      );
      expect(mocks.triggerBlobDownload).toHaveBeenCalledWith(
        expect.any(Blob),
        expect.stringMatching(/^sales_order-.*\.xlsx$/),
      );
    });

    // 2. 导出 CSV (.csv)
    await user.click(screen.getByRole('button', { name: /^导出$/ }));
    await user.click(
      await screen.findByRole('menuitem', { name: /导出 CSV \(\.csv\)/ }),
    );
    await waitFor(() => {
      expect(mocks.exportCsv).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({ format: 'csv' }),
      );
      expect(mocks.triggerBlobDownload).toHaveBeenCalledWith(
        expect.any(Blob),
        expect.stringMatching(/^sales_order-.*\.csv$/),
      );
    });
  }, 15000);

  it('runs the 3-step import wizard (preview -> edit mapping & save scheme -> rollback mode -> execute -> logs drawer)', async () => {
    const user = userEvent.setup();
    renderRuntime();

    expect(await screen.findByText('SO-2026-001')).toBeInTheDocument();

    // 打开“导入 -> 导入数据 (Excel / CSV)”
    await user.click(screen.getByRole('button', { name: /^导入$/ }));
    await user.click(
      await screen.findByRole('menuitem', { name: /导入数据/ }),
    );

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/导入数据 · 销售订单/)).toBeInTheDocument();

    // 步骤 1：上传 CSV 文件触发 preview
    const fileInput = within(dialog).getByLabelText(
      '选择导入文件',
    ) as HTMLInputElement;
    const csvFile = new File(['单号列,客户列\nSO-901,华东科技'], 'orders.csv', {
      type: 'text/csv',
    });
    await user.upload(fileInput, csvFile);

    await waitFor(() => {
      expect(mocks.previewImport).toHaveBeenCalledWith('sales_order', csvFile);
    });

    // 步骤 2：展示自动建议映射并修改“客户名称”映射为“客户别名列”
    expect(
      await within(dialog).findByText(/已解析文件：orders\.csv/),
    ).toBeInTheDocument();
    expect(within(dialog).getByText('单头字段映射')).toBeInTheDocument();
    expect(
      within(dialog).getByText(/明细字段映射 · 订单明细/),
    ).toBeInTheDocument();

    const customerSelect = within(dialog).getByRole('combobox', {
      name: '映射-客户名称',
    });
    await user.click(customerSelect);
    await user.click(await screen.findByRole('option', { name: '客户别名列' }));

    // 保存映射方案
    await user.type(
      within(dialog).getByLabelText('映射方案名称'),
      '华东标准映射',
    );
    await user.click(
      within(dialog).getByRole('button', { name: /保存映射方案/ }),
    );

    await waitFor(() => {
      expect(mocks.createMapping).toHaveBeenCalledWith(
        'sales_order',
        expect.objectContaining({
          name: '华东标准映射',
          headerMapping: {
            order_no: '单号列',
            customer_name: '客户别名列',
          },
          detailCode: 'items',
          detailMapping: {
            sku: '物料编码',
            qty: '数量',
          },
          groupByColumn: '单号列',
        }),
      );
    });

    // 切换错误处理模式为 rollback
    await user.click(
      within(dialog).getByLabelText(/严格校验（任一行失败整体回滚）/),
    );

    // 执行导入
    await user.click(within(dialog).getByRole('button', { name: /开始导入/ }));
    await waitFor(() => {
      expect(mocks.executeImport).toHaveBeenCalledWith(
        'sales_order',
        csvFile,
        expect.objectContaining({
          mode: 'rollback',
          headerMapping: {
            order_no: '单号列',
            customer_name: '客户别名列',
          },
          detailCode: 'items',
          groupByColumn: '单号列',
        }),
      );
    });

    // 步骤 3：展示汇总与失败明细，并支持跳转到导入记录抽屉
    expect(await within(dialog).findByText('部分成功')).toBeInTheDocument();
    expect(within(dialog).getByText('第 3 行')).toBeInTheDocument();
    expect(within(dialog).getByText('客户名称不能为空')).toBeInTheDocument();

    await user.click(
      within(dialog).getByRole('button', { name: /下载失败行 Excel/ }),
    );
    await waitFor(() => {
      expect(mocks.downloadErrorExcel).toHaveBeenCalledWith(
        'sales_order',
        'log-101',
      );
    });

    // 点击“查看导入记录”打开 ImportLogsDrawer
    await user.click(
      within(dialog).getByRole('button', { name: /查看导入记录/ }),
    );
    const logsDrawer = await screen.findByRole('dialog');
    expect(
      await within(logsDrawer).findByText('orders.csv'),
    ).toBeInTheDocument();
    expect(within(logsDrawer).getByText('华东标准映射')).toBeInTheDocument();

    // 点击“详情”加载单条记录错误详情
    await user.click(within(logsDrawer).getByRole('button', { name: /详情/ }));
    await waitFor(() => {
      expect(mocks.getLog).toHaveBeenCalledWith('sales_order', 'log-101');
    });
    expect(
      await within(logsDrawer).findByText('客户名称不能为空'),
    ).toBeInTheDocument();
  }, 15000);

  it('opens record change logs from both list row action and detail view toolbar, and page-level audit logs from toolbar', async () => {
    const user = userEvent.setup();
    renderRuntime();

    expect(await screen.findByText('SO-2026-001')).toBeInTheDocument();

    // 1. 列表行点击“变更记录”
    const row = screen.getByText('SO-2026-001').closest('tr')!;
    await user.click(within(row).getByRole('button', { name: /变更记录/ }));

    const rowLogDrawer = await screen.findByRole('dialog');
    expect(
      await within(rowLogDrawer).findByText('张三 (zhangsan)'),
    ).toBeInTheDocument();
    expect(within(rowLogDrawer).getByText('客户名称')).toBeInTheDocument();
    expect(within(rowLogDrawer).getByText('旧科技')).toBeInTheDocument();
    expect(within(rowLogDrawer).getByText('华东科技')).toBeInTheDocument();

    await user.click(within(rowLogDrawer).getByRole('button', { name: '关闭抽屉' }));

    // 2. 点击工具栏“异动日志”打开页面级时间线
    await user.click(screen.getByRole('button', { name: /异动日志/ }));
    const pageLogDrawer = await screen.findByRole('dialog');
    expect(
      await within(pageLogDrawer).findByText('李四 (lisi)'),
    ).toBeInTheDocument();
    expect(within(pageLogDrawer).getByText('单据 #1001')).toBeInTheDocument();
    expect(
      within(pageLogDrawer).getByText(/无可见字段值变更/),
    ).toBeInTheDocument();

    await user.click(within(pageLogDrawer).getByRole('button', { name: '关闭抽屉' }));

    // 3. 打开详情视图并点击详情工具栏“变更记录”
    await user.click(within(row).getByRole('button', { name: /编辑/ }));
    const detailDrawer = await screen.findByRole('dialog');
    expect(
      await within(detailDrawer).findByDisplayValue('SO-2026-001'),
    ).toBeInTheDocument();

    await user.click(
      within(detailDrawer).getByRole('button', { name: /变更记录/ }),
    );
    await waitFor(() => {
      expect(mocks.listChangeLogsByRecord).toHaveBeenCalledWith(
        'sales_order',
        '1001',
        expect.any(Object),
      );
    });
    const dialogs = await screen.findAllByRole('dialog');
    const detailLogDrawer = dialogs[dialogs.length - 1];
    expect(
      await within(detailLogDrawer).findByText('旧科技'),
    ).toBeInTheDocument();
    expect(within(detailLogDrawer).getByText('华东科技')).toBeInTheDocument();
  }, 15000);
});
