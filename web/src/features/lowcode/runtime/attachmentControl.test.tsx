import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { http } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { TooltipProvider } from '@/components/ui/tooltip';
import {
  bindFiles,
  deleteFile,
  downloadFile,
  getFilesByBiz,
  uploadFile,
  type FileDto,
} from '@/features/system/files/fileApi';
import type { Field, PageConfig } from '@/shared/lowcode';
import { FieldEditor } from '../config/FieldEditor';
import type { RuntimeMetaDto } from '../api';
import { FieldControl } from './FieldControl';
import LowCodeRuntimePage from './index';

const runtimeMocks = vi.hoisted(() => ({
  getMeta: vi.fn(),
  page: vi.fn(),
}));

vi.mock('../api', () => ({
  lowcodeRuntimeApi: {
    getMeta: runtimeMocks.getMeta,
    page: runtimeMocks.page,
    getRecord: vi.fn(),
    createRecord: vi.fn(),
    updateRecord: vi.fn(),
    deleteRecords: vi.fn(),
    queryOptions: vi.fn().mockResolvedValue({ items: [], total: 0 }),
  },
  lowcodeDatasourcesApi: {
    all: vi.fn().mockResolvedValue([]),
  },
}));

vi.mock('./runtimeApi', () => ({
  runtimeStep2Api: {
    pageWithSummary: runtimeMocks.page,
    changeStatus: vi.fn().mockResolvedValue(undefined),
    executeAction: vi.fn().mockResolvedValue(null),
    exportCsv: vi.fn().mockResolvedValue(new Blob()),
    exportExcel: vi.fn().mockResolvedValue(new Blob()),
    getPrintData: vi.fn().mockResolvedValue([]),
  },
  createIdempotencyKey: () => 'test-idem-key',
  createRecordWithPipeline: vi.fn(),
  updateRecordWithPipeline: vi.fn(),
  deleteRecordsWithPipeline: vi.fn(),
  executeSingleAction: vi.fn().mockResolvedValue(null),
  executeBatchAction: vi.fn().mockResolvedValue(null),
  schemesApi: {
    list: vi.fn().mockResolvedValue([]),
    create: vi.fn(),
    update: vi.fn(),
    remove: vi.fn(),
  },
  columnsApi: {
    get: vi.fn().mockResolvedValue({
      pageId: 'p-attach',
      pageCode: 'contract_doc',
      columns: [],
      showSystemFields: false,
    }),
    save: vi.fn(),
  },
  triggerBlobDownload: vi.fn(),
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
});

function createQueryWrapper(children: React.ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  return (
    <QueryClientProvider client={queryClient}>
      <TooltipProvider delayDuration={200}>{children}</TooltipProvider>
    </QueryClientProvider>
  );
}

function makeAttachmentField(overrides?: Partial<Field>): Field {
  return {
    code: 'contract_files',
    label: '合同附件',
    dataType: 'text',
    control: 'attachment',
    list: { show: true },
    ...overrides,
  };
}

describe('fileApi', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('uploads via FormData without manual Content-Type, binds, queries by biz, downloads blob, and deletes', async () => {
    const mockFileDto: FileDto = {
      id: '1001',
      name: 'contract.pdf',
      ext: '.pdf',
      size: '2048',
      sha256: 'abc',
      storageKey: 'tenant/1/2026/11/abc.pdf',
      contentType: 'application/pdf',
      uploadedBy: '1',
      createdAt: '2026-11-30T10:00:00Z',
    };

    const postSpy = vi.spyOn(http, 'post').mockResolvedValue(mockFileDto);
    const getSpy = vi.spyOn(http, 'get').mockResolvedValue([mockFileDto]);
    const deleteSpy = vi.spyOn(http, 'delete').mockResolvedValue(undefined);

    const file = new File(['hello pdf'], 'contract.pdf', {
      type: 'application/pdf',
    });
    const uploaded = await uploadFile(file);
    expect(uploaded).toEqual(mockFileDto);
    expect(postSpy).toHaveBeenCalledTimes(1);
    const [uploadUrl, uploadBody, uploadConfig] = postSpy.mock.calls[0];
    expect(uploadUrl).toBe('/files/upload');
    expect(uploadBody).toBeInstanceOf(FormData);
    expect((uploadBody as FormData).get('file')).toBe(file);
    expect(uploadConfig).toBeUndefined();

    postSpy.mockResolvedValueOnce([
      {
        id: 'b1',
        fileId: '1001',
        bizType: 'lc:contract_doc',
        bizId: '500',
        fieldCode: 'contract_files',
      },
    ]);
    await bindFiles({
      fileIds: ['1001'],
      bizType: 'lc:contract_doc',
      bizId: '500',
      fieldCode: 'contract_files',
    });
    expect(postSpy).toHaveBeenLastCalledWith('/files/bind', {
      fileIds: ['1001'],
      bizType: 'lc:contract_doc',
      bizId: '500',
      fieldCode: 'contract_files',
    });

    const bizFiles = await getFilesByBiz('lc:contract_doc', '500', 'contract_files');
    expect(bizFiles).toHaveLength(1);
    expect(getSpy).toHaveBeenCalledWith('/files/by-biz', {
      params: {
        bizType: 'lc:contract_doc',
        bizId: '500',
        fieldCode: 'contract_files',
      },
    });

    const blob = new Blob(['pdf-bytes'], { type: 'application/pdf' });
    getSpy.mockResolvedValueOnce(blob);
    const createObjectUrlSpy = vi
      .spyOn(URL, 'createObjectURL')
      .mockReturnValue('blob:http://localhost/file-1001');
    const revokeObjectUrlSpy = vi
      .spyOn(URL, 'revokeObjectURL')
      .mockImplementation(() => {});
    const anchorClickSpy = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => {});

    const downloaded = await downloadFile('1001', 'contract.pdf');
    expect(downloaded).toBe(blob);
    expect(getSpy).toHaveBeenLastCalledWith('/files/1001/download', {
      responseType: 'blob',
    });
    expect(createObjectUrlSpy).toHaveBeenCalledWith(blob);
    expect(anchorClickSpy).toHaveBeenCalledTimes(1);
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:http://localhost/file-1001');

    await deleteFile('1001');
    expect(deleteSpy).toHaveBeenCalledWith('/files/1001');
  });
});

describe('FieldControl attachment', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('supports uploading multiple/single files, showing filename & size, downloading, and deleting items', async () => {
    const user = userEvent.setup();
    const onChangeSpy = vi.fn();

    const postSpy = vi
      .spyOn(http, 'post')
      .mockResolvedValueOnce({
        id: '101',
        name: '合同正文.pdf',
        ext: '.pdf',
        size: '2048',
        sha256: 's1',
        storageKey: 'k1',
        contentType: 'application/pdf',
        uploadedBy: '1',
        createdAt: '2026-11-30T10:00:00Z',
      })
      .mockResolvedValueOnce({
        id: '102',
        name: '报价单.xlsx',
        ext: '.xlsx',
        size: 512,
        sha256: 's2',
        storageKey: 'k2',
        contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
        uploadedBy: '1',
        createdAt: '2026-11-30T10:01:00Z',
      });

    const getSpy = vi
      .spyOn(http, 'get')
      .mockResolvedValue(new Blob(['file-content']));
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    function Harness() {
      const [val, setVal] = useState<unknown>(null);
      return (
        <FieldControl
          id="rt-attach"
          field={makeAttachmentField()}
          value={val}
          onChange={(next) => {
            setVal(next);
            onChangeSpy(next);
          }}
        />
      );
    }

    render(createQueryWrapper(<Harness />));

    expect(screen.getByText('暂无附件')).toBeInTheDocument();
    const input = screen.getByLabelText('选择合同附件') as HTMLInputElement;
    const f1 = new File(['a'.repeat(2048)], '合同正文.pdf', {
      type: 'application/pdf',
    });
    const f2 = new File(['b'.repeat(512)], '报价单.xlsx', {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });

    await user.upload(input, [f1, f2]);

    await waitFor(() => {
      expect(postSpy).toHaveBeenCalledTimes(2);
    });
    expect(await screen.findByText('合同正文.pdf')).toBeInTheDocument();
    expect(screen.getByText('(2.0 KB)')).toBeInTheDocument();
    expect(screen.getByText('报价单.xlsx')).toBeInTheDocument();
    expect(screen.getByText('(512 B)')).toBeInTheDocument();

    expect(onChangeSpy).toHaveBeenLastCalledWith(
      JSON.stringify([
        { id: '101', name: '合同正文.pdf', size: 2048 },
        { id: '102', name: '报价单.xlsx', size: 512 },
      ]),
    );

    await user.click(screen.getByRole('button', { name: '下载附件 合同正文.pdf' }));
    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/files/101/download', {
        responseType: 'blob',
      });
    });

    await user.click(screen.getByRole('button', { name: '删除附件 合同正文.pdf' }));
    expect(screen.queryByText('合同正文.pdf')).not.toBeInTheDocument();
    expect(screen.getByText('报价单.xlsx')).toBeInTheDocument();
    expect(onChangeSpy).toHaveBeenLastCalledWith(
      JSON.stringify([{ id: '102', name: '报价单.xlsx', size: 512 }]),
    );

    await user.click(screen.getByRole('button', { name: '删除附件 报价单.xlsx' }));
    expect(onChangeSpy).toHaveBeenLastCalledWith(null);
    expect(screen.getByText('暂无附件')).toBeInTheDocument();
  });

  it('disables upload and delete buttons in readOnly mode while still allowing download', async () => {
    const user = userEvent.setup();
    const getSpy = vi.spyOn(http, 'get').mockResolvedValue(new Blob(['ok']));
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    render(
      createQueryWrapper(
        <FieldControl
          field={makeAttachmentField()}
          readOnly
          value={JSON.stringify([{ id: '201', name: '已归档.pdf', size: 1024 }])}
          onChange={vi.fn()}
        />,
      ),
    );

    expect(screen.getByRole('button', { name: /上传附件/ })).toBeDisabled();
    expect(screen.getByLabelText('选择合同附件')).toBeDisabled();
    expect(screen.getByRole('button', { name: '删除附件 已归档.pdf' })).toBeDisabled();

    const dlBtn = screen.getByRole('button', { name: '下载附件 已归档.pdf' });
    expect(dlBtn).toBeEnabled();
    await user.click(dlBtn);
    await waitFor(() => {
      expect(getSpy).toHaveBeenCalledWith('/files/201/download', {
        responseType: 'blob',
      });
    });
  });

  it('handles string field maxLength fallback cleanly and parses plain ID values', () => {
    render(
      createQueryWrapper(
        <FieldControl
          field={makeAttachmentField({ dataType: 'string', length: 200 })}
          value="1001"
          onChange={vi.fn()}
        />,
      ),
    );

    expect(screen.getByText('附件 #1001')).toBeInTheDocument();
  });
});

describe('LowCodeRuntimePage attachment list column & FieldEditor integration', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAuthStore.getState().clearAuth();
    useAuthStore.setState({
      permissions: ['lc:contract_doc:select'],
      user: {
        id: 'u1',
        tenantId: 't1',
        account: 'operator',
        name: 'Operator',
        status: 1,
        isSuperAdmin: false,
        isTenantAdmin: false,
      },
    });
  });

  it('renders attachment count badge and filename hint in runtime table list', async () => {
    const config: PageConfig = {
      basic: {
        code: 'contract_doc',
        name: '合同管理',
        layout: 'single',
        audit: 'none',
        openMode: 'drawer',
      },
      header: {
        columns: 2,
        fields: [
          {
            code: 'title',
            label: '合同名称',
            dataType: 'string',
            length: 100,
            control: 'input',
            list: { show: true },
          },
          makeAttachmentField(),
        ],
      },
      details: [],
      actions: {
        builtin: {
          add: false,
          edit: false,
          delete: false,
          export: false,
          print: false,
          confirm: false,
          audit: false,
        },
        custom: [],
      },
      prints: [],
      rules: [],
      menu: { parentId: '0', sort: 1, client: 'Web' },
    };

    const meta: RuntimeMetaDto = {
      pageId: 'p-attach',
      code: 'contract_doc',
      name: '合同管理',
      version: 1,
      config,
      permissions: ['lc:contract_doc:select'],
    };
    runtimeMocks.getMeta.mockResolvedValue(meta);
    runtimeMocks.page.mockResolvedValue({
      items: [
        {
          id: 'row-1',
          title: '年度采购合同',
          contract_files: JSON.stringify([
            { id: '1', name: '合同正文.pdf', size: 2048 },
            { id: '2', name: '附件清单.xlsx', size: 1024 },
          ]),
        },
        {
          id: 'row-2',
          title: '无附件合同',
          contract_files: null,
        },
      ],
      total: 2,
      page: 1,
      pageSize: 15,
    });

    render(
      createQueryWrapper(
        <MemoryRouter initialEntries={['/lc/contract_doc']}>
          <Routes>
            <Route path="/lc/:code" element={<LowCodeRuntimePage />} />
          </Routes>
        </MemoryRouter>,
      ),
    );

    expect(await screen.findByText('年度采购合同')).toBeInTheDocument();
    expect(screen.getByText('2 个附件')).toBeInTheDocument();
    const hint = screen.getByText('合同正文.pdf、附件清单.xlsx');
    expect(hint).toBeInTheDocument();
    expect(hint.parentElement).toHaveAttribute(
      'title',
      '合同正文.pdf、附件清单.xlsx',
    );
  });

  it('includes attachment option in FieldEditor and switches incompatible dataType to text', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const initialField: Field = {
      code: 'attach_col',
      label: '附件列',
      dataType: 'int',
      control: 'int',
      source: { type: 'dict', dictCode: 'unused' },
      list: { show: true },
    };

    render(
      createQueryWrapper(
        <FieldEditor field={initialField} scope="header" onChange={onChange} />,
      ),
    );

    const controlSelect = screen.getByRole('combobox', { name: '控件类型' });
    await user.click(controlSelect);
    const attachmentOption = await screen.findByRole('option', {
      name: '附件 (attachment)',
    });
    expect(attachmentOption).toBeInTheDocument();

    await user.click(attachmentOption);
    expect(onChange).toHaveBeenCalledWith(
      expect.objectContaining({
        control: 'attachment',
        dataType: 'text',
      }),
    );
    const updatedArg = onChange.mock.calls[0][0] as Field;
    expect(updatedArg.source).toBeUndefined();
  });
});
