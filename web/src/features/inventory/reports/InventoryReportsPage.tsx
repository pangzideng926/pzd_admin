import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowLeftRight,
  Clock,
  Download,
  Loader2,
  RotateCcw,
  Search,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import {
  formatDate,
  formatDateTime,
  formatQty,
  triggerInventoryFileDownload,
} from '../utils';
import {
  INVENTORY_REPORT_PERMISSIONS,
  inventoryReportMasterDataApi,
  inventoryReportsApi,
} from './api';
import type {
  InventoryAgingItemDto,
  InventoryInOutBalanceItemDto,
  InventorySluggishItemDto,
} from './types';

function toDateInputValue(d: Date): string {
  return d.toISOString().slice(0, 10);
}

const BUCKET_OPTIONS = [
  { value: '0-30', label: '0~30天' },
  { value: '31-60', label: '31~60天' },
  { value: '61-90', label: '61~90天' },
  { value: '90+', label: '90天以上' },
];

export function InventoryReportsPage() {
  const auth = useAuth();
  const canSelect = auth.hasPermission(INVENTORY_REPORT_PERMISSIONS.Select);
  const canExport = auth.hasPermission(INVENTORY_REPORT_PERMISSIONS.Export);

  const [activeTab, setActiveTab] = useState<'aging' | 'sluggish' | 'inOutBalance'>('aging');

  // Shared master data
  const warehousesQuery = useQuery({
    queryKey: ['inv-report-warehouses'],
    queryFn: () => inventoryReportMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const materialsQuery = useQuery({
    queryKey: ['inv-report-materials'],
    queryFn: () => inventoryReportMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const warehouseOptions = useMemo(
    () =>
      (warehousesQuery.data ?? []).map((w) => ({
        value: w.id,
        label: `${w.code} · ${w.name}`,
      })),
    [warehousesQuery.data],
  );

  const materialOptions = useMemo(
    () =>
      (materialsQuery.data ?? []).map((m) => ({
        value: m.id,
        label: `${m.code} · ${m.name}`,
      })),
    [materialsQuery.data],
  );

  // -------------------- 1. 库龄分析 --------------------
  const [agingPage, setAgingPage] = useState(1);
  const [agingPageSize, setAgingPageSize] = useState(10);
  const [agingDraft, setAgingDraft] = useState({
    warehouseId: '',
    materialId: '',
    ageBucket: '',
    keyword: '',
  });
  const [agingApplied, setAgingApplied] = useState(agingDraft);

  const agingQueryParams = useMemo(
    () => ({
      ...(agingApplied.warehouseId ? { warehouseId: agingApplied.warehouseId } : {}),
      ...(agingApplied.materialId ? { materialId: agingApplied.materialId } : {}),
      ...(agingApplied.ageBucket ? { ageBucket: agingApplied.ageBucket } : {}),
      ...(agingApplied.keyword.trim() ? { keyword: agingApplied.keyword.trim() } : {}),
      page: agingPage,
      pageSize: agingPageSize,
    }),
    [agingApplied, agingPage, agingPageSize],
  );

  const agingQuery = useQuery({
    queryKey: ['inv-report-aging', agingQueryParams],
    queryFn: () => inventoryReportsApi.getAging(agingQueryParams),
    enabled: canSelect && activeTab === 'aging',
  });

  const exportAgingMutation = useMutation({
    mutationFn: () =>
      inventoryReportsApi.exportAging({
        ...(agingApplied.warehouseId ? { warehouseId: agingApplied.warehouseId } : {}),
        ...(agingApplied.materialId ? { materialId: agingApplied.materialId } : {}),
        ...(agingApplied.ageBucket ? { ageBucket: agingApplied.ageBucket } : {}),
        ...(agingApplied.keyword.trim() ? { keyword: agingApplied.keyword.trim() } : {}),
      }),
    onSuccess: (blob) => {
      const stamp = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      triggerInventoryFileDownload(blob, `inv-aging-report-${stamp}.xlsx`);
      toast.success('已导出库龄分析报表');
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '导出库龄分析报表失败');
    },
  });

  // -------------------- 2. 呆滞库存 --------------------
  const [sluggishPage, setSluggishPage] = useState(1);
  const [sluggishPageSize, setSluggishPageSize] = useState(10);
  const [sluggishDraft, setSluggishDraft] = useState({
    inactiveDays: '90',
    warehouseId: '',
    materialId: '',
    keyword: '',
  });
  const [sluggishApplied, setSluggishApplied] = useState(sluggishDraft);

  const sluggishQueryParams = useMemo(() => {
    const parsedDays = Number(sluggishApplied.inactiveDays);
    return {
      inactiveDays: Number.isFinite(parsedDays) && parsedDays > 0 ? Math.floor(parsedDays) : 90,
      ...(sluggishApplied.warehouseId ? { warehouseId: sluggishApplied.warehouseId } : {}),
      ...(sluggishApplied.materialId ? { materialId: sluggishApplied.materialId } : {}),
      ...(sluggishApplied.keyword.trim() ? { keyword: sluggishApplied.keyword.trim() } : {}),
      page: sluggishPage,
      pageSize: sluggishPageSize,
    };
  }, [sluggishApplied, sluggishPage, sluggishPageSize]);

  const sluggishQuery = useQuery({
    queryKey: ['inv-report-sluggish', sluggishQueryParams],
    queryFn: () => inventoryReportsApi.getSluggish(sluggishQueryParams),
    enabled: canSelect && activeTab === 'sluggish',
  });

  const exportSluggishMutation = useMutation({
    mutationFn: () => {
      const parsedDays = Number(sluggishApplied.inactiveDays);
      return inventoryReportsApi.exportSluggish({
        inactiveDays: Number.isFinite(parsedDays) && parsedDays > 0 ? Math.floor(parsedDays) : 90,
        ...(sluggishApplied.warehouseId ? { warehouseId: sluggishApplied.warehouseId } : {}),
        ...(sluggishApplied.materialId ? { materialId: sluggishApplied.materialId } : {}),
        ...(sluggishApplied.keyword.trim() ? { keyword: sluggishApplied.keyword.trim() } : {}),
      });
    },
    onSuccess: (blob) => {
      const stamp = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      triggerInventoryFileDownload(blob, `inv-sluggish-report-${stamp}.xlsx`);
      toast.success('已导出呆滞库存报表');
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '导出呆滞库存报表失败');
    },
  });

  // -------------------- 3. 收发存汇总 --------------------
  const defaultEnd = useMemo(() => new Date(), []);
  const defaultStart = useMemo(() => {
    const d = new Date();
    d.setDate(d.getDate() - 30);
    return d;
  }, []);

  const [iobPage, setIobPage] = useState(1);
  const [iobPageSize, setIobPageSize] = useState(10);
  const [iobDraft, setIobDraft] = useState({
    startDate: toDateInputValue(defaultStart),
    endDate: toDateInputValue(defaultEnd),
    warehouseId: '',
    materialId: '',
    keyword: '',
  });
  const [iobApplied, setIobApplied] = useState(iobDraft);

  const iobQueryParams = useMemo(
    () => ({
      ...(iobApplied.startDate ? { startDate: iobApplied.startDate } : {}),
      ...(iobApplied.endDate ? { endDate: iobApplied.endDate } : {}),
      ...(iobApplied.warehouseId ? { warehouseId: iobApplied.warehouseId } : {}),
      ...(iobApplied.materialId ? { materialId: iobApplied.materialId } : {}),
      ...(iobApplied.keyword.trim() ? { keyword: iobApplied.keyword.trim() } : {}),
      page: iobPage,
      pageSize: iobPageSize,
    }),
    [iobApplied, iobPage, iobPageSize],
  );

  const iobQuery = useQuery({
    queryKey: ['inv-report-in-out-balance', iobQueryParams],
    queryFn: () => inventoryReportsApi.getInOutBalance(iobQueryParams),
    enabled: canSelect && activeTab === 'inOutBalance',
  });

  const exportIobMutation = useMutation({
    mutationFn: () =>
      inventoryReportsApi.exportInOutBalance({
        ...(iobApplied.startDate ? { startDate: iobApplied.startDate } : {}),
        ...(iobApplied.endDate ? { endDate: iobApplied.endDate } : {}),
        ...(iobApplied.warehouseId ? { warehouseId: iobApplied.warehouseId } : {}),
        ...(iobApplied.materialId ? { materialId: iobApplied.materialId } : {}),
        ...(iobApplied.keyword.trim() ? { keyword: iobApplied.keyword.trim() } : {}),
      }),
    onSuccess: (blob) => {
      const stamp = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      triggerInventoryFileDownload(blob, `inv-in-out-balance-${stamp}.xlsx`);
      toast.success('已导出收发存汇总报表');
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '导出收发存汇总报表失败');
    },
  });

  // -------------------- Columns --------------------
  const agingColumns = useMemo<ColumnDef<InventoryAgingItemDto>[]>(
    () => [
      {
        accessorKey: 'warehouseName',
        header: '仓库 / 库位',
        cell: ({ row }) => (
          <div>
            <div className="font-medium">{row.original.warehouseName}</div>
            <div className="text-xs text-muted-foreground">{row.original.locationCode}</div>
          </div>
        ),
      },
      {
        accessorKey: 'materialCode',
        header: '物料',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.materialCode}</div>
            <div className="font-medium">{row.original.materialName}</div>
          </div>
        ),
      },
      {
        accessorKey: 'lotNo',
        header: '批次号',
        cell: ({ row }) => (
          <span className="font-mono text-xs">{row.original.lotNo || '-'}</span>
        ),
      },
      {
        accessorKey: 'onHand',
        header: '在库 / 可用',
        cell: ({ row }) => (
          <div className="text-right font-mono">
            <div>{formatQty(row.original.onHand)}</div>
            <div className="text-xs text-muted-foreground">
              可用 {formatQty(row.original.available)}
            </div>
          </div>
        ),
      },
      {
        accessorKey: 'firstInDate',
        header: '首次入库日期',
        cell: ({ row }) => formatDate(row.original.firstInDate),
      },
      {
        accessorKey: 'agingDays',
        header: '库龄天数',
        cell: ({ row }) => (
          <div className="flex items-center gap-2">
            <span className="font-mono font-medium">{row.original.agingDays} 天</span>
            <Badge
              variant={
                row.original.bucketCode === '90+'
                  ? 'destructive'
                  : row.original.bucketCode === '61-90'
                    ? 'warning'
                    : 'secondary'
              }
            >
              {row.original.bucketLabel}
            </Badge>
          </div>
        ),
      },
      {
        accessorKey: 'remainingShelfLifeDays',
        header: '剩余效期',
        cell: ({ row }) =>
          row.original.remainingShelfLifeDays !== null &&
          row.original.remainingShelfLifeDays !== undefined ? (
            <Badge
              variant={
                row.original.remainingShelfLifeDays <= 0
                  ? 'destructive'
                  : row.original.remainingShelfLifeDays <= 30
                    ? 'warning'
                    : 'success'
              }
            >
              {row.original.remainingShelfLifeDays} 天
            </Badge>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
    ],
    [],
  );

  const sluggishColumns = useMemo<ColumnDef<InventorySluggishItemDto>[]>(
    () => [
      {
        accessorKey: 'warehouseName',
        header: '仓库 / 库位',
        cell: ({ row }) => (
          <div>
            <div className="font-medium">{row.original.warehouseName}</div>
            <div className="text-xs text-muted-foreground">{row.original.locationCode}</div>
          </div>
        ),
      },
      {
        accessorKey: 'materialCode',
        header: '物料',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.materialCode}</div>
            <div className="font-medium">{row.original.materialName}</div>
          </div>
        ),
      },
      {
        accessorKey: 'lotNo',
        header: '批次号',
        cell: ({ row }) => (
          <span className="font-mono text-xs">{row.original.lotNo || '-'}</span>
        ),
      },
      {
        accessorKey: 'onHand',
        header: '在库数量',
        cell: ({ row }) => (
          <span className="font-mono font-medium">
            {formatQty(row.original.onHand)}
          </span>
        ),
      },
      {
        accessorKey: 'firstInDate',
        header: '首次入库日期',
        cell: ({ row }) => formatDate(row.original.firstInDate),
      },
      {
        accessorKey: 'lastOutboundAt',
        header: '最后出库时间',
        cell: ({ row }) =>
          row.original.lastOutboundAt ? (
            formatDateTime(row.original.lastOutboundAt)
          ) : (
            <Badge variant="outline">从未出库</Badge>
          ),
      },
      {
        accessorKey: 'sluggishDays',
        header: '呆滞天数',
        cell: ({ row }) => (
          <Badge variant="destructive">{row.original.sluggishDays} 天</Badge>
        ),
      },
    ],
    [],
  );

  const iobColumns = useMemo<ColumnDef<InventoryInOutBalanceItemDto>[]>(
    () => [
      {
        accessorKey: 'warehouseName',
        header: '仓库',
        cell: ({ row }) => (
          <div>
            <div className="font-medium">{row.original.warehouseName}</div>
            <div className="font-mono text-xs text-muted-foreground">
              {row.original.warehouseCode}
            </div>
          </div>
        ),
      },
      {
        accessorKey: 'materialCode',
        header: '物料',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.materialCode}</div>
            <div className="font-medium">{row.original.materialName}</div>
          </div>
        ),
      },
      {
        accessorKey: 'uomName',
        header: '单位',
        cell: ({ row }) => row.original.uomName || '-',
      },
      {
        accessorKey: 'openingQty',
        header: '期初结存',
        cell: ({ row }) => (
          <span className="font-mono">{formatQty(row.original.openingQty)}</span>
        ),
      },
      {
        accessorKey: 'inQty',
        header: '期间入库',
        cell: ({ row }) => (
          <span className="font-mono text-emerald-600 dark:text-emerald-400">
            +{formatQty(row.original.inQty)}
          </span>
        ),
      },
      {
        accessorKey: 'outQty',
        header: '期间出库',
        cell: ({ row }) => (
          <span className="font-mono text-amber-600 dark:text-amber-400">
            -{formatQty(row.original.outQty)}
          </span>
        ),
      },
      {
        accessorKey: 'closingQty',
        header: '期末结存',
        cell: ({ row }) => (
          <span className="font-mono font-semibold">
            {formatQty(row.original.closingQty)}
          </span>
        ),
      },
    ],
    [],
  );

  if (!canSelect) {
    return (
      <div className="space-y-4">
        <PageHeader title="库存分析报表" subtitle="库龄分析、呆滞预警与收发存数量汇总" />
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无权访问</AlertTitle>
          <AlertDescription>
            当前账号缺少库存报表查询权限（inv:report:select）。
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <PageHeader
        title="库存分析报表"
        subtitle="按分仓权限实时统计库龄分布、呆滞库存与区间收发存数量台账，支持导出 Excel。"
      />

      <Tabs
        value={activeTab}
        onValueChange={(val) =>
          setActiveTab(val as 'aging' | 'sluggish' | 'inOutBalance')
        }
      >
        <TabsList>
          <TabsTrigger value="aging" className="gap-1.5">
            <Clock className="h-4 w-4" />
            库龄分析
          </TabsTrigger>
          <TabsTrigger value="sluggish" className="gap-1.5">
            <AlertTriangle className="h-4 w-4" />
            呆滞库存
          </TabsTrigger>
          <TabsTrigger value="inOutBalance" className="gap-1.5">
            <ArrowLeftRight className="h-4 w-4" />
            收发存汇总
          </TabsTrigger>
        </TabsList>

        {/* Tab 1: 库龄分析 */}
        <TabsContent value="aging" className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            {(agingQuery.data?.summary.buckets ?? []).map((b) => (
              <Card key={b.bucketCode}>
                <CardHeader className="pb-1">
                  <CardTitle className="text-sm text-muted-foreground">
                    {b.label}
                  </CardTitle>
                </CardHeader>
                <CardContent className="flex items-baseline justify-between">
                  <span className="font-mono text-2xl font-bold">
                    {formatQty(b.onHandQty)}
                  </span>
                  <span className="text-xs text-muted-foreground">
                    {b.itemCount} 批 · {b.ratioPct}%
                  </span>
                </CardContent>
              </Card>
            ))}
          </div>

          <DataTable
            data={agingQuery.data?.items ?? []}
            columns={agingColumns}
            getRowId={(r) => r.balanceId}
            loading={agingQuery.isLoading}
            page={agingPage}
            pageSize={agingPageSize}
            total={agingQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setAgingPage(p);
              setAgingPageSize(ps);
            }}
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={agingDraft.warehouseId}
                  onValueChange={(v) => setAgingDraft((d) => ({ ...d, warehouseId: v }))}
                />
                <SimpleSelect
                  className="w-44"
                  placeholder="全部物料"
                  allowClear
                  options={materialOptions}
                  value={agingDraft.materialId}
                  onValueChange={(v) => setAgingDraft((d) => ({ ...d, materialId: v }))}
                />
                <SimpleSelect
                  className="w-36"
                  placeholder="库龄分桶"
                  allowClear
                  options={BUCKET_OPTIONS}
                  value={agingDraft.ageBucket}
                  onValueChange={(v) => setAgingDraft((d) => ({ ...d, ageBucket: v }))}
                />
                <Input
                  className="w-48"
                  placeholder="物料编码/名称/批次号"
                  value={agingDraft.keyword}
                  onChange={(e) => setAgingDraft((d) => ({ ...d, keyword: e.target.value }))}
                />
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setAgingPage(1);
                    setAgingApplied(agingDraft);
                  }}
                >
                  <Search className="mr-1.5 h-4 w-4" />
                  查询
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={() => {
                    const empty = { warehouseId: '', materialId: '', ageBucket: '', keyword: '' };
                    setAgingDraft(empty);
                    setAgingApplied(empty);
                    setAgingPage(1);
                  }}
                >
                  <RotateCcw className="mr-1.5 h-4 w-4" />
                  重置
                </Button>
              </div>
            }
            actionsSlot={
              canExport ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={exportAgingMutation.isPending}
                  onClick={() => exportAgingMutation.mutate()}
                >
                  {exportAgingMutation.isPending ? (
                    <Loader2 className="mr-1.5 h-4 w-4 animate-spin" />
                  ) : (
                    <Download className="mr-1.5 h-4 w-4" />
                  )}
                  导出库龄 Excel
                </Button>
              ) : null
            }
          />
        </TabsContent>

        {/* Tab 2: 呆滞库存 */}
        <TabsContent value="sluggish" className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-3">
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">呆滞阈值天数</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold">
                {sluggishQuery.data?.summary.inactiveDays ?? Number(sluggishApplied.inactiveDays || 90)} 天
              </CardContent>
            </Card>
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">呆滞库存批次数</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold">
                {sluggishQuery.data?.summary.totalItemCount ?? 0}
              </CardContent>
            </Card>
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">呆滞总在库量</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold">
                {formatQty(sluggishQuery.data?.summary.totalOnHand ?? 0)}
              </CardContent>
            </Card>
          </div>

          <DataTable
            data={sluggishQuery.data?.items ?? []}
            columns={sluggishColumns}
            getRowId={(r) => r.balanceId}
            loading={sluggishQuery.isLoading}
            page={sluggishPage}
            pageSize={sluggishPageSize}
            total={sluggishQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setSluggishPage(p);
              setSluggishPageSize(ps);
            }}
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <Input
                  type="number"
                  min={1}
                  className="w-32"
                  aria-label="呆滞天数"
                  placeholder="呆滞天数"
                  value={sluggishDraft.inactiveDays}
                  onChange={(e) =>
                    setSluggishDraft((d) => ({ ...d, inactiveDays: e.target.value }))
                  }
                />
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={sluggishDraft.warehouseId}
                  onValueChange={(v) => setSluggishDraft((d) => ({ ...d, warehouseId: v }))}
                />
                <SimpleSelect
                  className="w-44"
                  placeholder="全部物料"
                  allowClear
                  options={materialOptions}
                  value={sluggishDraft.materialId}
                  onValueChange={(v) => setSluggishDraft((d) => ({ ...d, materialId: v }))}
                />
                <Input
                  className="w-44"
                  placeholder="关键词"
                  value={sluggishDraft.keyword}
                  onChange={(e) => setSluggishDraft((d) => ({ ...d, keyword: e.target.value }))}
                />
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setSluggishPage(1);
                    setSluggishApplied(sluggishDraft);
                  }}
                >
                  <Search className="mr-1.5 h-4 w-4" />
                  查询
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={() => {
                    const reset = { inactiveDays: '90', warehouseId: '', materialId: '', keyword: '' };
                    setSluggishDraft(reset);
                    setSluggishApplied(reset);
                    setSluggishPage(1);
                  }}
                >
                  <RotateCcw className="mr-1.5 h-4 w-4" />
                  重置
                </Button>
              </div>
            }
            actionsSlot={
              canExport ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={exportSluggishMutation.isPending}
                  onClick={() => exportSluggishMutation.mutate()}
                >
                  {exportSluggishMutation.isPending ? (
                    <Loader2 className="mr-1.5 h-4 w-4 animate-spin" />
                  ) : (
                    <Download className="mr-1.5 h-4 w-4" />
                  )}
                  导出呆滞 Excel
                </Button>
              ) : null
            }
          />
        </TabsContent>

        {/* Tab 3: 收发存汇总 */}
        <TabsContent value="inOutBalance" className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-4">
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">期初结存合计</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold">
                {formatQty(iobQuery.data?.summary.totalOpeningQty ?? 0)}
              </CardContent>
            </Card>
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">期间入库合计</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold text-emerald-600">
                +{formatQty(iobQuery.data?.summary.totalInQty ?? 0)}
              </CardContent>
            </Card>
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">期间出库合计</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold text-amber-600">
                -{formatQty(iobQuery.data?.summary.totalOutQty ?? 0)}
              </CardContent>
            </Card>
            <Card>
              <CardHeader className="pb-1">
                <CardTitle className="text-sm text-muted-foreground">期末结存合计</CardTitle>
              </CardHeader>
              <CardContent className="font-mono text-2xl font-bold">
                {formatQty(iobQuery.data?.summary.totalClosingQty ?? 0)}
              </CardContent>
            </Card>
          </div>

          <DataTable
            data={iobQuery.data?.items ?? []}
            columns={iobColumns}
            getRowId={(r) => `${r.warehouseId}-${r.materialId}`}
            loading={iobQuery.isLoading}
            page={iobPage}
            pageSize={iobPageSize}
            total={iobQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setIobPage(p);
              setIobPageSize(ps);
            }}
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <Input
                  type="date"
                  className="w-40"
                  aria-label="开始日期"
                  value={iobDraft.startDate}
                  onChange={(e) => setIobDraft((d) => ({ ...d, startDate: e.target.value }))}
                />
                <span className="text-sm text-muted-foreground">至</span>
                <Input
                  type="date"
                  className="w-40"
                  aria-label="结束日期"
                  value={iobDraft.endDate}
                  onChange={(e) => setIobDraft((d) => ({ ...d, endDate: e.target.value }))}
                />
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={iobDraft.warehouseId}
                  onValueChange={(v) => setIobDraft((d) => ({ ...d, warehouseId: v }))}
                />
                <Input
                  className="w-44"
                  placeholder="物料编码/名称"
                  value={iobDraft.keyword}
                  onChange={(e) => setIobDraft((d) => ({ ...d, keyword: e.target.value }))}
                />
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setIobPage(1);
                    setIobApplied(iobDraft);
                  }}
                >
                  <Search className="mr-1.5 h-4 w-4" />
                  查询
                </Button>
              </div>
            }
            actionsSlot={
              canExport ? (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={exportIobMutation.isPending}
                  onClick={() => exportIobMutation.mutate()}
                >
                  {exportIobMutation.isPending ? (
                    <Loader2 className="mr-1.5 h-4 w-4 animate-spin" />
                  ) : (
                    <Download className="mr-1.5 h-4 w-4" />
                  )}
                  导出收发存 Excel
                </Button>
              ) : null
            }
          />
        </TabsContent>
      </Tabs>
    </div>
  );
}

export default InventoryReportsPage;
