import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlertCircle,
  FileWarning,
  Loader2,
  Pencil,
  Plus,
  Printer,
  RefreshCw,
  RotateCcw,
  Search,
  Trash2,
} from 'lucide-react';
import { useLocation, useNavigate, useParams } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import { buildPrintData } from '@/features/print/printDataBuilder';
import type {
  PrintDataRecord,
  PrintTemplateDto,
} from '@/features/print/types';
import {
  SELECTION_CONTROLS,
  type Field,
  type PageConfig,
} from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeCondition,
  type RuntimeOptionItem,
  type RuntimeRecord,
} from '../api';
import { ExpandedDetailTabs } from './ExpandedDetailTabs';
import { RuntimeDetailView } from './RuntimeDetailView';
import {
  buildFilterConditions,
  getHeaderFieldPermission,
  resolveRuntimeRoute,
} from './runtimeUtils';

export interface LowCodeRuntimePageProps {
  onPrint?: (context: { code: string; ids: string[] }) => void;
}

function renderListCell(
  field: Field,
  value: unknown,
  optionLabelMap: ReadonlyMap<string, string>,
): ReactNode {
  if (value === null || value === undefined || value === '') {
    return <span className="text-muted-foreground">-</span>;
  }

  if (field.control === 'switch' || field.dataType === 'bool') {
    const boolVal =
      typeof value === 'boolean'
        ? value
        : value === 1 || value === '1' || value === 'true';
    return (
      <Badge variant={boolVal ? 'success' : 'secondary'}>
        {boolVal ? '是' : '否'}
      </Badge>
    );
  }

  if (SELECTION_CONTROLS.has(field.control) && field.source) {
    const values = Array.isArray(value)
      ? value.map(String)
      : typeof value === 'string' && value.startsWith('[')
        ? (() => {
            try {
              const parsed = JSON.parse(value);
              return Array.isArray(parsed) ? parsed.map(String) : [value];
            } catch {
              return [value];
            }
          })()
        : [String(value)];

    return (
      <div className="flex flex-wrap items-center gap-1">
        {values.map((val) => (
          <Badge key={val} variant="secondary">
            {optionLabelMap.get(val) ?? val}
          </Badge>
        ))}
      </div>
    );
  }

  if (field.control === 'date' || field.dataType === 'date') {
    if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
      return <span className="tabular-nums">{value}</span>;
    }
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid() ? parsed.format('YYYY-MM-DD') : String(value)}
      </span>
    );
  }

  if (field.control === 'datetime' || field.dataType === 'datetime') {
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : String(value)}
      </span>
    );
  }

  if (field.control === 'money' || field.dataType === 'decimal') {
    const num = Number(value);
    if (Number.isFinite(num)) {
      const scale = field.scale ?? 2;
      return <span className="tabular-nums">{num.toFixed(scale)}</span>;
    }
  }

  return (
    <span className="line-clamp-2" title={String(value)}>
      {String(value)}
    </span>
  );
}

/** 低代码通用运行时页面（支持列表查看、行展开明细、抽屉/标签页双模式编辑） */
export default function LowCodeRuntimePage({
  onPrint,
}: LowCodeRuntimePageProps) {
  const params = useParams<{ code?: string; id?: string }>();
  const location = useLocation();
  const route = useMemo(
    () => resolveRuntimeRoute(params, location.pathname),
    [params, location.pathname],
  );

  if (!route.code) {
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-2 py-16 text-center">
          <FileWarning className="h-10 w-10 text-amber-500" />
          <h2 className="text-base font-semibold text-foreground">
            未指定低代码页面编码
          </h2>
          <p className="text-sm text-muted-foreground">
            请从左侧菜单或 /lc/:code 访问低代码业务页面。
          </p>
        </CardContent>
      </Card>
    );
  }

  return (
    <LowCodeRuntimeView
      key={route.code}
      code={route.code}
      routeMode={route.mode}
      routeRecordId={route.recordId}
      onPrint={onPrint}
    />
  );
}

function LowCodeRuntimeView({
  code,
  routeMode,
  routeRecordId,
  onPrint,
}: {
  code: string;
  routeMode: 'list' | 'new' | 'edit';
  routeRecordId: string | null;
  onPrint?: (context: { code: string; ids: string[] }) => void;
}) {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  const { hasPermission, isSuperAdmin } = useAuth();
  const addTab = useAuthStore((s) => s.addTab);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [sortBy, setSortBy] = useState<string | undefined>(undefined);
  const [sortDesc, setSortDesc] = useState(false);
  const [draftKeyword, setDraftKeyword] = useState('');
  const [draftFilters, setDraftFilters] = useState<Record<string, string>>({});
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [appliedConditions, setAppliedConditions] = useState<RuntimeCondition[]>([]);

  const [selectedRowKeys, setSelectedRowKeys] = useState<string[]>([]);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [drawerRecordId, setDrawerRecordId] = useState<string | null>(null);
  const [deleteIds, setDeleteIds] = useState<string[] | null>(null);

  const [printingLoading, setPrintingLoading] = useState(false);
  const [templatePickerOpen, setTemplatePickerOpen] = useState(false);
  const [availableTemplates, setAvailableTemplates] = useState<PrintTemplateDto[]>(
    [],
  );
  const [selectedTemplateId, setSelectedTemplateId] = useState('');
  const [pendingPrintIds, setPendingPrintIds] = useState<string[]>([]);
  const [printPreviewOpen, setPrintPreviewOpen] = useState(false);
  const [activePrintTemplate, setActivePrintTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [printRecords, setPrintRecords] = useState<PrintDataRecord[]>([]);

  const metaQuery = useQuery({
    queryKey: ['lowcode-runtime', 'meta', code],
    queryFn: () => lowcodeRuntimeApi.getMeta(code),
    enabled: Boolean(code),
  });

  const meta = metaQuery.data;
  const config: PageConfig | undefined = meta?.config;

  const canPerm = (perm: string): boolean =>
    isSuperAdmin ||
    hasPermission(perm) ||
    Boolean(meta?.permissions?.includes(perm));

  const isTabRouteActive =
    routeMode === 'new' || routeMode === 'edit';

  useEffect(() => {
    if (isTabRouteActive && meta) {
      addTab({
        key: location.pathname,
        label:
          routeMode === 'new'
            ? `新增${meta.name || code}`
            : `${meta.name || code} #${routeRecordId ?? ''}`,
        closable: true,
      });
    }
  }, [isTabRouteActive, meta, code, routeMode, routeRecordId, location.pathname, addTab]);

  const pageQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'page',
      code,
      page,
      pageSize,
      appliedKeyword,
      appliedConditions,
      sortBy,
      sortDesc,
    ],
    enabled: Boolean(meta) && !isTabRouteActive,
    queryFn: () =>
      lowcodeRuntimeApi.page(code, {
        page,
        pageSize,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(appliedConditions.length > 0 ? { conditions: appliedConditions } : {}),
        ...(sortBy ? { sortBy, sortDesc } : {}),
      }),
  });

  const visibleListFields = useMemo(() => {
    if (!config) return [];
    return config.header.fields.filter(
      (f) =>
        f.list?.show !== false &&
        getHeaderFieldPermission(f.code, meta?.fieldPermissions) !== 'Hidden',
    );
  }, [config, meta?.fieldPermissions]);

  const filterFields = useMemo(() => {
    if (!config) return [];
    return config.header.fields.filter(
      (f) =>
        Boolean(f.list?.quickFilter || f.list?.condition) &&
        getHeaderFieldPermission(f.code, meta?.fieldPermissions) !== 'Hidden',
    );
  }, [config, meta?.fieldPermissions]);

  const sourceFields = useMemo(() => {
    const map = new Map<string, Field>();
    for (const f of [...visibleListFields, ...filterFields]) {
      if (SELECTION_CONTROLS.has(f.control) && f.source) {
        map.set(f.code, f);
      }
    }
    return Array.from(map.values());
  }, [visibleListFields, filterFields]);

  const optionQueries = useQueries({
    queries: sourceFields.map((field) => ({
      queryKey: [
        'lowcode-runtime',
        'list-options',
        code,
        field.code,
        JSON.stringify(field.source),
      ],
      enabled: Boolean(meta) && Boolean(field.source),
      staleTime: 60 * 1000,
      queryFn: async () => {
        try {
          return await lowcodeRuntimeApi.queryOptions({
            source: field.source!,
            page: 1,
            pageSize: 100,
          });
        } catch {
          return { items: [] as RuntimeOptionItem[], total: 0 };
        }
      },
    })),
  });

  const fieldOptionMap = useMemo(() => {
    const result = new Map<string, RuntimeOptionItem[]>();
    sourceFields.forEach((field, idx) => {
      const remoteItems = optionQueries[idx]?.data?.items ?? [];
      if (remoteItems.length > 0) {
        result.set(field.code, remoteItems);
      } else if (field.source?.type === 'options') {
        result.set(
          field.code,
          field.source.options.map((o) => ({ value: o.value, label: o.label })),
        );
      } else {
        result.set(field.code, []);
      }
    });
    return result;
  }, [sourceFields, optionQueries]);

  const deleteMutation = useMutation({
    mutationFn: (ids: string[]) => lowcodeRuntimeApi.deleteRecords(code, ids),
    onSuccess: async (_data, ids) => {
      toast.success('删除成功');
      const deletedSet = new Set(ids);
      setSelectedRowKeys((prev) => prev.filter((k) => !deletedSet.has(k)));
      setDeleteIds(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
    },
  });

  const handleOpenAdd = () => {
    if (config?.basic.openMode === 'tab') {
      navigate(`/lc/${encodeURIComponent(code)}/new`);
      return;
    }
    setDrawerRecordId(null);
    setDrawerOpen(true);
  };

  const handleOpenEdit = (id: string) => {
    if (!id) return;
    if (config?.basic.openMode === 'tab') {
      navigate(`/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`);
      return;
    }
    setDrawerRecordId(id);
    setDrawerOpen(true);
  };

  const handleSearch = () => {
    setPage(1);
    setAppliedKeyword(draftKeyword.trim());
    setAppliedConditions(buildFilterConditions(draftFilters, filterFields));
  };

  const handleResetFilters = () => {
    setDraftKeyword('');
    setDraftFilters({});
    setAppliedKeyword('');
    setAppliedConditions([]);
    setPage(1);
  };

  const openPrintPreviewWithTemplate = async (
    template: PrintTemplateDto,
    ids: string[],
  ) => {
    setPrintingLoading(true);
    try {
      const records = await Promise.all(
        ids.map((id) => lowcodeRuntimeApi.getRecord(code, id)),
      );
      const assembled = buildPrintData(records);
      setActivePrintTemplate(template);
      setPrintRecords(assembled);
      setPrintPreviewOpen(true);
    } catch {
      // 拦截器已弹出提示
    } finally {
      setPrintingLoading(false);
    }
  };

  const handlePrint = async (ids: string[]) => {
    if (onPrint) {
      onPrint({ code, ids });
      return;
    }
    if (ids.length === 0) {
      toast.warning('请先选择至少一条要打印的记录');
      return;
    }
    if (!meta?.pageId) {
      toast.warning('当前页面元数据缺失，无法加载打印模板');
      return;
    }
    setPrintingLoading(true);
    try {
      const allTemplates = await printTemplatesApi.byForm(meta.pageId);
      const activeTemplates = allTemplates.filter((tpl) => tpl.status !== 0);
      const templates = activeTemplates.length > 0 ? activeTemplates : allTemplates;
      if (templates.length === 0) {
        toast.info(`页面「${meta.name || code}」暂未绑定打印模板`);
        return;
      }
      if (templates.length === 1) {
        await openPrintPreviewWithTemplate(templates[0], ids);
        return;
      }
      setAvailableTemplates(templates);
      setSelectedTemplateId(templates[0].id);
      setPendingPrintIds(ids);
      setTemplatePickerOpen(true);
    } catch {
      // 拦截器已处理
    } finally {
      setPrintingLoading(false);
    }
  };

  const columns = useMemo<ColumnDef<RuntimeRecord>[]>(() => {
    const result: ColumnDef<RuntimeRecord>[] = [
      {
        id: '__index__',
        header: '序号',
        size: 64,
        enableSorting: false,
        enableHiding: false,
        cell: ({ row }) => (
          <span className="text-xs text-muted-foreground tabular-nums">
            {(page - 1) * pageSize + row.index + 1}
          </span>
        ),
      },
    ];

    for (const field of visibleListFields) {
      const opts = fieldOptionMap.get(field.code) ?? [];
      const labelMap = new Map(opts.map((o) => [o.value, o.label]));
      result.push({
        id: field.code,
        accessorKey: field.code,
        header: field.label,
        size: field.list?.width,
        enableSorting: Boolean(field.list?.sortable),
        cell: ({ row }) =>
          renderListCell(field, row.original[field.code], labelMap),
      });
    }

    result.push({
      id: '__actions__',
      header: '操作',
      size: 200,
      enableHiding: false,
      enableSorting: false,
      cell: ({ row }) => {
        const record = row.original;
        const rowId =
          record.id !== undefined && record.id !== null ? String(record.id) : '';
        return (
          <div className="flex items-center gap-1">
            {canPerm(`lc:${code}:edit`) ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => handleOpenEdit(rowId)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            ) : null}
            {canPerm(`lc:${code}:print`) ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                disabled={printingLoading}
                onClick={() => void handlePrint(rowId ? [rowId] : [])}
              >
                <Printer className="h-3.5 w-3.5" />
                打印
              </Button>
            ) : null}
            {canPerm(`lc:${code}:delete`) ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => {
                  if (rowId) {
                    setDeleteIds([rowId]);
                  }
                }}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            ) : null}
          </div>
        );
      },
    });

    return result;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    code,
    page,
    pageSize,
    visibleListFields,
    fieldOptionMap,
    printingLoading,
    meta?.permissions,
  ]);

  if (metaQuery.isLoading) {
    return (
      <Card>
        <CardContent className="flex items-center justify-center py-16">
          <div className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="h-5 w-5 animate-spin text-primary" />
            <span>正在加载页面配置...</span>
          </div>
        </CardContent>
      </Card>
    );
  }

  if (metaQuery.isError || !meta || !config) {
    const errMsg =
      metaQuery.error instanceof Error
        ? metaQuery.error.message
        : '加载页面元数据失败';
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-3 py-14 text-center">
          <AlertCircle className="h-10 w-10 text-destructive" />
          <div className="space-y-1">
            <h2 className="text-base font-semibold text-foreground">
              页面加载失败
            </h2>
            <p className="text-sm text-muted-foreground">{errMsg}</p>
          </div>
          <Button onClick={() => void metaQuery.refetch()}>重试</Button>
        </CardContent>
      </Card>
    );
  }

  // 路由标签页详情模式（/lc/:code/new 与 /lc/:code/:id）
  if (isTabRouteActive) {
    return (
      <RuntimeDetailView
        open
        mode="tab"
        code={code}
        pageName={meta.name || config.basic.name || code}
        config={config}
        recordId={routeMode === 'edit' ? routeRecordId : null}
        fieldPermissions={meta.fieldPermissions}
        onClose={() => navigate(`/lc/${encodeURIComponent(code)}`)}
        onSaved={() => navigate(`/lc/${encodeURIComponent(code)}`)}
      />
    );
  }

  const total = pageQuery.data?.total ?? 0;
  const isBatchDelete = (deleteIds?.length ?? 0) > 1;

  return (
    <div className="space-y-4">
      <PageHeader
        title={meta.name || config.basic.name || code}
        subtitle={
          <span className="flex flex-wrap items-center gap-2">
            <span>
              页面编码：{meta.code} · 版本 v{meta.version}
            </span>
            <Badge variant="outline" className="tabular-nums">
              共 {total} 条
            </Badge>
            {selectedRowKeys.length > 0 ? (
              <Badge variant="info" className="tabular-nums">
                已选 {selectedRowKeys.length} 项
              </Badge>
            ) : null}
          </span>
        }
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              onClick={() => void pageQuery.refetch()}
            >
              <RefreshCw className="h-4 w-4" />
              刷新
            </Button>
            {canPerm(`lc:${code}:add`) ? (
              <Button type="button" onClick={handleOpenAdd}>
                <Plus className="h-4 w-4" />
                新增
              </Button>
            ) : null}
            {canPerm(`lc:${code}:edit`) ? (
              <Button
                type="button"
                variant="outline"
                disabled={selectedRowKeys.length !== 1}
                onClick={() => handleOpenEdit(selectedRowKeys[0])}
              >
                <Pencil className="h-4 w-4" />
                编辑
              </Button>
            ) : null}
            {canPerm(`lc:${code}:delete`) ? (
              <Button
                type="button"
                variant="destructive"
                disabled={selectedRowKeys.length === 0}
                onClick={() => setDeleteIds(selectedRowKeys)}
              >
                <Trash2 className="h-4 w-4" />
                删除
                {selectedRowKeys.length > 0
                  ? ` (${selectedRowKeys.length})`
                  : ''}
              </Button>
            ) : null}
            {canPerm(`lc:${code}:print`) ? (
              <Button
                type="button"
                variant="outline"
                disabled={printingLoading}
                onClick={() => void handlePrint(selectedRowKeys)}
              >
                {printingLoading ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Printer className="h-4 w-4" />
                )}
                打印
                {selectedRowKeys.length > 0
                  ? ` (${selectedRowKeys.length})`
                  : ''}
              </Button>
            ) : null}
          </>
        }
      />

      {pageQuery.isError ? (
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>列表查询失败</AlertTitle>
          <AlertDescription>
            {pageQuery.error instanceof Error
              ? pageQuery.error.message
              : '请检查筛选条件后重试'}
          </AlertDescription>
        </Alert>
      ) : null}

      <DataTable<RuntimeRecord>
        data={pageQuery.data?.items ?? []}
        columns={columns}
        getRowId={(row, idx) =>
          row.id !== undefined && row.id !== null ? String(row.id) : String(idx)
        }
        loading={pageQuery.isLoading || pageQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={total}
        onPageChange={(nextPage, nextPageSize) => {
          setPage(nextPage);
          setPageSize(nextPageSize);
        }}
        onSortChange={(nextSortBy, nextSortDesc) => {
          setSortBy(nextSortBy);
          setSortDesc(nextSortDesc);
          setPage(1);
        }}
        enableRowSelection
        selectedRowKeys={selectedRowKeys}
        onSelectionChange={(keys) => setSelectedRowKeys(keys)}
        renderExpandedRow={
          config.details.length > 0
            ? (row) => (
                <ExpandedDetailTabs
                  pageCode={code}
                  record={row}
                  details={config.details}
                  fieldPermissions={meta.fieldPermissions}
                />
              )
            : undefined
        }
        searchSlot={
          <>
            <Input
              aria-label="关键字"
              placeholder="请输入关键字"
              value={draftKeyword}
              onChange={(e) => setDraftKeyword(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  handleSearch();
                }
              }}
              className="h-8 w-44 text-xs"
            />
            {filterFields.map((ff) => {
              const val = draftFilters[ff.code] ?? '';
              const setVal = (next: string) =>
                setDraftFilters((prev) => ({ ...prev, [ff.code]: next }));

              if (SELECTION_CONTROLS.has(ff.control)) {
                const opts = fieldOptionMap.get(ff.code) ?? [];
                return (
                  <SimpleSelect
                    key={ff.code}
                    aria-label={ff.label}
                    placeholder={`请选择${ff.label}`}
                    allowClear
                    clearLabel={`全部${ff.label}`}
                    value={val}
                    onValueChange={setVal}
                    className="h-8 w-36 text-xs"
                    options={opts.map((o) => ({
                      label: o.label,
                      value: o.value,
                    }))}
                  />
                );
              }

              if (ff.dataType === 'bool' || ff.control === 'switch') {
                return (
                  <SimpleSelect
                    key={ff.code}
                    aria-label={ff.label}
                    placeholder={`请选择${ff.label}`}
                    allowClear
                    clearLabel={`全部${ff.label}`}
                    value={val}
                    onValueChange={setVal}
                    className="h-8 w-32 text-xs"
                    options={[
                      { label: '是', value: 'true' },
                      { label: '否', value: 'false' },
                    ]}
                  />
                );
              }

              return (
                <Input
                  key={ff.code}
                  type={
                    ff.dataType === 'date'
                      ? 'date'
                      : ff.dataType === 'int' || ff.dataType === 'decimal'
                        ? 'number'
                        : 'text'
                  }
                  aria-label={ff.label}
                  placeholder={`请输入${ff.label}`}
                  value={val}
                  onChange={(e) => setVal(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      handleSearch();
                    }
                  }}
                  className="h-8 w-36 text-xs"
                />
              );
            })}
            <Button type="button" size="sm" variant="secondary" onClick={handleSearch}>
              <Search className="h-3.5 w-3.5" />
              查询
            </Button>
            <Button type="button" size="sm" variant="ghost" onClick={handleResetFilters}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </>
        }
      />

      {/* 抽屉模式详情编辑器 */}
      <RuntimeDetailView
        open={drawerOpen}
        mode="drawer"
        code={code}
        pageName={meta.name || config.basic.name || code}
        config={config}
        recordId={drawerRecordId}
        fieldPermissions={meta.fieldPermissions}
        onClose={() => {
          setDrawerOpen(false);
          setDrawerRecordId(null);
        }}
        onSaved={() => {
          setDrawerOpen(false);
          setDrawerRecordId(null);
        }}
      />

      {/* 删除 / 批量删除确认弹窗 */}
      <ConfirmDialog
        open={Boolean(deleteIds && deleteIds.length > 0)}
        onOpenChange={(next) => {
          if (!next) {
            setDeleteIds(null);
          }
        }}
        title={isBatchDelete ? '确认批量删除' : '确认删除'}
        description={
          isBatchDelete
            ? `确认删除选中的 ${deleteIds?.length ?? 0} 条记录吗？删除后主从数据将一并软删除。`
            : '确认删除该记录吗？删除后主从数据将一并软删除。'
        }
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deleteIds && deleteIds.length > 0) {
            await deleteMutation.mutateAsync(deleteIds);
          }
        }}
      />

      {/* 打印模板选择弹窗 */}
      <Dialog
        open={templatePickerOpen}
        onOpenChange={(next) => {
          setTemplatePickerOpen(next);
          if (!next) {
            setPendingPrintIds([]);
          }
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>选择打印模板</DialogTitle>
            <DialogDescription>
              该页面绑定了多个打印模板，请选择一个模板进行打印预览。
            </DialogDescription>
          </DialogHeader>
          <RadioGroup
            value={selectedTemplateId}
            onValueChange={setSelectedTemplateId}
            className="gap-2.5 py-1"
          >
            {availableTemplates.map((tpl) => {
              const radioId = `print-tpl-${tpl.id}`;
              return (
                <div
                  key={tpl.id}
                  className="flex items-center gap-3 rounded-lg border border-border px-3.5 py-2.5 hover:bg-muted/40"
                >
                  <RadioGroupItem id={radioId} value={tpl.id} />
                  <Label
                    htmlFor={radioId}
                    className="flex flex-1 cursor-pointer items-center justify-between gap-2 font-normal"
                  >
                    <span className="font-medium text-foreground">{tpl.name}</span>
                    <Badge variant="outline">{tpl.paperType || 'A4'}</Badge>
                  </Label>
                </div>
              );
            })}
          </RadioGroup>
          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => {
                setTemplatePickerOpen(false);
                setPendingPrintIds([]);
              }}
            >
              取消
            </Button>
            <Button
              disabled={printingLoading}
              onClick={() => {
                const picked =
                  availableTemplates.find((t) => t.id === selectedTemplateId) ??
                  availableTemplates[0];
                if (!picked) return;
                setTemplatePickerOpen(false);
                void openPrintPreviewWithTemplate(picked, pendingPrintIds);
              }}
            >
              确认预览
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <PrintPreviewModal
        open={printPreviewOpen}
        template={activePrintTemplate}
        data={printRecords}
        onClose={() => {
          setPrintPreviewOpen(false);
          setActivePrintTemplate(null);
          setPrintRecords([]);
        }}
      />
    </div>
  );
}
