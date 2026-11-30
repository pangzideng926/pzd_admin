import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Copy,
  Pencil,
  Plus,
  Rocket,
  RotateCcw,
  Search,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import type { FormDesign } from '@/shared/lowcode';
import {
  FormDesigner,
  type FormDesignerSavePayload,
} from '../designer/FormDesigner';
import { createDefaultFormDesign } from '../designer/palette';
import { lowcodeFormsApi, type LowCodeFormDto } from './api';
import { PublishModal } from './PublishModal';

function parseDesignJson(
  raw?: string | null,
  fallbackName?: string,
  fallbackCode?: string,
): FormDesign {
  if (raw) {
    try {
      const parsed = JSON.parse(raw) as Partial<FormDesign>;
      if (parsed && parsed.main && parsed.layout) {
        return {
          layout: {
            columns: parsed.layout.columns ?? 2,
            labelWidth: parsed.layout.labelWidth ?? 100,
          },
          main: {
            code: parsed.main.code ?? fallbackCode ?? '',
            name: parsed.main.name ?? fallbackName ?? '',
            fields: Array.isArray(parsed.main.fields) ? parsed.main.fields : [],
          },
          details: Array.isArray(parsed.details) ? parsed.details : [],
          sections: Array.isArray(parsed.sections) ? parsed.sections : [],
        };
      }
    } catch {
      // Fallback below
    }
  }
  const base = createDefaultFormDesign();
  base.main.name = fallbackName ?? '';
  base.main.code = fallbackCode ?? '';
  return base;
}

export default function LowCodeFormsPage() {
  const queryClient = useQueryClient();

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [keywordInput, setKeywordInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [appliedFilter, setAppliedFilter] = useState<{
    keyword?: string;
    status?: number;
  }>({});

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingForm, setEditingForm] = useState<LowCodeFormDto | null>(null);
  const [designerInitialDesign, setDesignerInitialDesign] = useState<FormDesign>(
    () => createDefaultFormDesign(),
  );
  const [publishTarget, setPublishTarget] = useState<LowCodeFormDto | null>(null);

  const listQuery = useQuery({
    queryKey: [
      'lowcode-forms',
      page,
      pageSize,
      appliedFilter.keyword ?? '',
      appliedFilter.status ?? '',
    ],
    queryFn: () =>
      lowcodeFormsApi.page({
        page,
        pageSize,
        keyword: appliedFilter.keyword,
        status: appliedFilter.status,
      }),
  });

  const saveMutation = useMutation({
    mutationFn: async (payload: FormDesignerSavePayload) => {
      const body = {
        code: payload.design.main.code,
        name: payload.design.main.name,
        designJson: JSON.stringify(payload.design),
        schemaJson: JSON.stringify(payload.schema),
        listJson: JSON.stringify(payload.listConfig),
      };
      if (editingForm) {
        return lowcodeFormsApi.update(editingForm.id, body);
      }
      return lowcodeFormsApi.create(body);
    },
    onSuccess: async (saved) => {
      setEditingForm(saved);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => lowcodeFormsApi.remove(id),
    onSuccess: async () => {
      toast.success('表单删除成功');
      await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
    },
  });

  const openCreateDesigner = () => {
    setEditingForm(null);
    setDesignerInitialDesign(createDefaultFormDesign());
    setDrawerOpen(true);
  };

  const openEditDesigner = async (record: LowCodeFormDto) => {
    try {
      const detail = await lowcodeFormsApi.get(record.id);
      setEditingForm(detail);
      setDesignerInitialDesign(
        parseDesignJson(detail.designJson, detail.name, detail.code),
      );
      setDrawerOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleDesignerSave = async (payload: FormDesignerSavePayload) => {
    try {
      await saveMutation.mutateAsync(payload);
      toast.success('表单设计保存成功');
    } catch {
      // Handled by http interceptor
    }
  };

  const handleDesignerPublish = async (payload: FormDesignerSavePayload) => {
    try {
      const saved = await saveMutation.mutateAsync(payload);
      setPublishTarget(saved);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleSearch = () => {
    setPage(1);
    setAppliedFilter({
      keyword: keywordInput.trim() || undefined,
      status: statusInput !== '' ? Number(statusInput) : undefined,
    });
  };

  const handleReset = () => {
    setKeywordInput('');
    setStatusInput('');
    setPage(1);
    setAppliedFilter({});
  };

  const copyCode = async (code: string) => {
    try {
      await navigator.clipboard?.writeText(code);
      toast.success(`已复制编码 ${code}`);
    } catch {
      toast.info(code);
    }
  };

  const columns = useMemo<ColumnDef<LowCodeFormDto>[]>(
    () => [
      {
        accessorKey: 'name',
        header: '表单名称',
        enableSorting: false,
        cell: ({ row }) => (
          <span className="font-medium text-foreground">{row.original.name}</span>
        ),
      },
      {
        accessorKey: 'code',
        header: '表单编码',
        size: 190,
        enableSorting: false,
        cell: ({ row }) => (
          <div className="inline-flex items-center gap-1.5">
            <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
              {row.original.code}
            </code>
            <button
              type="button"
              aria-label={`复制编码 ${row.original.code}`}
              onClick={() => void copyCode(row.original.code)}
              className="rounded p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
            >
              <Copy className="h-3 w-3" />
            </button>
          </div>
        ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 110,
        enableSorting: false,
        cell: ({ row }) =>
          row.original.status === 1 ? (
            <Badge variant="success">已发布</Badge>
          ) : (
            <Badge variant="secondary">草稿</Badge>
          ),
      },
      {
        accessorKey: 'version',
        header: '版本',
        size: 90,
        enableSorting: false,
        cell: ({ row }) => (
          <Badge variant="info" className="tabular-nums">
            v{row.original.version}
          </Badge>
        ),
      },
      {
        accessorKey: 'publishedAt',
        header: '发布时间',
        size: 180,
        enableSorting: false,
        cell: ({ row }) => (
          <span className="text-xs text-muted-foreground tabular-nums">
            {row.original.publishedAt || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'updatedAt',
        header: '更新时间',
        size: 180,
        enableSorting: false,
        cell: ({ row }) => (
          <span className="text-xs text-muted-foreground tabular-nums">
            {row.original.updatedAt || '-'}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        size: 220,
        enableHiding: false,
        cell: ({ row }) => {
          const record = row.original;
          return (
            <div className="flex items-center gap-1">
              <Auth code="lowcode:form:edit">
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  className="h-7 gap-1 px-2 text-xs text-primary hover:text-primary"
                  onClick={() => void openEditDesigner(record)}
                >
                  <Pencil className="h-3.5 w-3.5" />
                  设计
                </Button>
              </Auth>
              <Auth code="lowcode:form:publish">
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  className="h-7 gap-1 px-2 text-xs text-primary hover:text-primary"
                  onClick={() => setPublishTarget(record)}
                >
                  <Rocket className="h-3.5 w-3.5" />
                  发布
                </Button>
              </Auth>
              <Auth code="lowcode:form:delete">
                <ConfirmDialog
                  title={`确认删除表单“${record.name}”吗？`}
                  description="删除后将无法恢复该表单设计与配置。"
                  confirmText="确认删除"
                  onConfirm={async () => {
                    await deleteMutation.mutateAsync(record.id);
                  }}
                  trigger={
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      className="h-7 gap-1 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                      删除
                    </Button>
                  }
                />
              </Auth>
            </div>
          );
        },
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="低代码表单管理"
        subtitle="可视化设计主子表模型、栅格布局与权限发布"
        actions={
          <Auth code="lowcode:form:add">
            <Button type="button" size="sm" onClick={openCreateDesigner}>
              <Plus className="h-4 w-4" />
              新增表单
            </Button>
          </Auth>
        }
      />

      <DataTable
        data={listQuery.data?.items ?? []}
        columns={columns}
        loading={listQuery.isLoading || listQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={listQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextSize) => {
          setPage(nextPage);
          setPageSize(nextSize);
        }}
        searchSlot={
          <>
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="搜索表单"
                placeholder="表单名称 / 编码"
                className="h-8 pl-8 text-xs"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') handleSearch();
                }}
              />
            </div>
            <SimpleSelect
              aria-label="状态筛选"
              className="h-8 w-32 text-xs"
              allowClear
              clearLabel="全部状态"
              placeholder="全部状态"
              value={statusInput}
              onValueChange={setStatusInput}
              options={[
                { label: '草稿', value: '0' },
                { label: '已发布', value: '1' },
              ]}
            />
            <Button type="button" size="sm" onClick={handleSearch}>
              查询
            </Button>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={handleReset}
            >
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </>
        }
      />

      <Sheet open={drawerOpen} onOpenChange={setDrawerOpen}>
        <SheetContent
          side="right"
          className="flex h-full w-screen max-w-none flex-col gap-3 p-4 sm:max-w-none"
        >
          <SheetHeader className="border-b border-border pb-3">
            <SheetTitle>
              {editingForm ? `设计表单：${editingForm.name}` : '新建低代码表单'}
            </SheetTitle>
          </SheetHeader>
          <div className="min-h-0 flex-1 overflow-hidden">
            {drawerOpen ? (
              <FormDesigner
                key={editingForm?.id ?? 'new'}
                initialDesign={designerInitialDesign}
                saving={saveMutation.isPending}
                onSave={handleDesignerSave}
                onPublish={handleDesignerPublish}
              />
            ) : null}
          </div>
        </SheetContent>
      </Sheet>

      <PublishModal
        key={publishTarget?.id ?? 'closed'}
        open={Boolean(publishTarget)}
        form={publishTarget}
        onClose={() => setPublishTarget(null)}
        onPublished={async () => {
          toast.success('表单发布成功');
          setPublishTarget(null);
          await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
        }}
      />
    </div>
  );
}
