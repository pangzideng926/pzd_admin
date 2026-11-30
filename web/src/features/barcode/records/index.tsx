import { useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Ban,
  Eye,
  GitMerge,
  Layers,
  Printer,
  QrCode,
  RefreshCw,
  RotateCcw,
  Scissors,
  Search,
  X,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { barcodeApi, barcodeMasterDataApi } from '../api';
import {
  BarcodeMergeDialog,
  BarcodeReplaceDialog,
  BarcodeReprintDialog,
  BarcodeSplitDialog,
  BarcodeVoidDialog,
} from '../components/BarcodeActionDialogs';
import {
  BarcodeDetailDrawer,
  type BarcodeDrawerActionType,
} from '../components/BarcodeDetailDrawer';
import { ScanResolveDialog } from '../components/ScanResolveDialog';
import type {
  BarcodeBatchPageQuery,
  BarcodePageQuery,
  BcBarcodeDto,
  BcGenerateBatchDto,
} from '../types';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_PERMISSIONS,
  BARCODE_QUALITY_STATUS_META,
  BARCODE_VALID_STATUS_META,
  evaluateBarcodeActionGuards,
  formatDateTime,
  formatQty,
} from '../utils';

interface BatchFilterDraft {
  keyword: string;
  kind: string;
  dateFrom: string;
  dateTo: string;
}

const EMPTY_BATCH_FILTER: BatchFilterDraft = {
  keyword: '',
  kind: '',
  dateFrom: '',
  dateTo: '',
};

interface BarcodeFilterDraft {
  code: string;
  materialId: string;
  lotNo: string;
  kind: string;
  flowStatus: string;
  validStatus: string;
  qualityStatus: string;
  warehouseId: string;
  locationId: string;
  containerCodeOrId: string;
  dateFrom: string;
  dateTo: string;
}

const EMPTY_BARCODE_FILTER: BarcodeFilterDraft = {
  code: '',
  materialId: '',
  lotNo: '',
  kind: '',
  flowStatus: '',
  validStatus: '',
  qualityStatus: '',
  warehouseId: '',
  locationId: '',
  containerCodeOrId: '',
  dateFrom: '',
  dateTo: '',
};

export default function BarcodeRecordsPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const inRouter = useInRouterContext();
  const navigate = useNavigate();

  const [activeTab, setActiveTab] = useState<'batches' | 'barcodes'>('batches');

  // Batch tab state
  const [batchPage, setBatchPage] = useState(1);
  const [batchPageSize, setBatchPageSize] = useState(10);
  const [batchDraft, setBatchDraft] =
    useState<BatchFilterDraft>(EMPTY_BATCH_FILTER);
  const [batchApplied, setBatchApplied] =
    useState<BatchFilterDraft>(EMPTY_BATCH_FILTER);

  // Barcode tab state
  const [barcodePage, setBarcodePage] = useState(1);
  const [barcodePageSize, setBarcodePageSize] = useState(10);
  const [barcodeDraft, setBarcodeDraft] =
    useState<BarcodeFilterDraft>(EMPTY_BARCODE_FILTER);
  const [barcodeApplied, setBarcodeApplied] =
    useState<BarcodeFilterDraft>(EMPTY_BARCODE_FILTER);
  const [selectedBatchFilter, setSelectedBatchFilter] = useState<{
    id: string;
    batchNo: string;
  } | null>(null);

  const [selectedRowKeys, setSelectedRowKeys] = useState<string[]>([]);
  const [selectedRows, setSelectedRows] = useState<BcBarcodeDto[]>([]);

  // Detail & action modals
  const [detailCode, setDetailCode] = useState<string | null>(null);
  const [detailOpen, setDetailOpen] = useState(false);
  const [scanOpen, setScanOpen] = useState(false);

  const [reprintTarget, setReprintTarget] = useState<BcBarcodeDto | null>(null);
  const [voidTarget, setVoidTarget] = useState<BcBarcodeDto | null>(null);
  const [splitTarget, setSplitTarget] = useState<BcBarcodeDto | null>(null);
  const [replaceTarget, setReplaceTarget] = useState<BcBarcodeDto | null>(null);
  const [mergeCodes, setMergeCodes] = useState<string[] | null>(null);

  const materialsQuery = useQuery({
    queryKey: ['barcode-rec-materials'],
    queryFn: () => barcodeMasterDataApi.listMaterials(),
  });

  const warehousesQuery = useQuery({
    queryKey: ['barcode-rec-warehouses'],
    queryFn: () => barcodeMasterDataApi.listWarehouses(),
  });

  const locationsQuery = useQuery({
    queryKey: ['barcode-rec-locations'],
    queryFn: () => barcodeMasterDataApi.listLocations(),
  });

  const batchQueryParams = useMemo<BarcodeBatchPageQuery>(
    () => ({
      page: batchPage,
      pageSize: batchPageSize,
      ...(batchApplied.keyword.trim()
        ? { keyword: batchApplied.keyword.trim() }
        : {}),
      ...(batchApplied.kind ? { kind: batchApplied.kind } : {}),
      ...(batchApplied.dateFrom ? { dateFrom: batchApplied.dateFrom } : {}),
      ...(batchApplied.dateTo ? { dateTo: batchApplied.dateTo } : {}),
    }),
    [batchPage, batchPageSize, batchApplied],
  );

  const batchesQuery = useQuery({
    queryKey: ['barcode-batches', batchQueryParams],
    queryFn: () => barcodeApi.batches(batchQueryParams),
  });

  const barcodeQueryParams = useMemo<BarcodePageQuery>(
    () => ({
      page: barcodePage,
      pageSize: barcodePageSize,
      ...(barcodeApplied.code.trim()
        ? { code: barcodeApplied.code.trim() }
        : {}),
      ...(barcodeApplied.materialId
        ? { materialId: barcodeApplied.materialId }
        : {}),
      ...(barcodeApplied.lotNo.trim()
        ? { lotNo: barcodeApplied.lotNo.trim() }
        : {}),
      ...(barcodeApplied.kind ? { kind: barcodeApplied.kind } : {}),
      ...(barcodeApplied.flowStatus
        ? { flowStatus: barcodeApplied.flowStatus }
        : {}),
      ...(barcodeApplied.validStatus
        ? { validStatus: barcodeApplied.validStatus }
        : {}),
      ...(barcodeApplied.qualityStatus
        ? { qualityStatus: barcodeApplied.qualityStatus }
        : {}),
      ...(barcodeApplied.warehouseId
        ? { warehouseId: barcodeApplied.warehouseId }
        : {}),
      ...(barcodeApplied.locationId
        ? { locationId: barcodeApplied.locationId }
        : {}),
      ...(barcodeApplied.containerCodeOrId.trim()
        ? { containerId: barcodeApplied.containerCodeOrId.trim() }
        : {}),
      ...(selectedBatchFilter ? { batchId: selectedBatchFilter.id } : {}),
      ...(barcodeApplied.dateFrom ? { dateFrom: barcodeApplied.dateFrom } : {}),
      ...(barcodeApplied.dateTo ? { dateTo: barcodeApplied.dateTo } : {}),
    }),
    [barcodePage, barcodePageSize, barcodeApplied, selectedBatchFilter],
  );

  const barcodesQuery = useQuery({
    queryKey: ['barcode-list', barcodeQueryParams],
    queryFn: () => barcodeApi.page(barcodeQueryParams),
  });

  const actionPermissions = useMemo(
    () => ({
      canReprint: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeReprint),
      canVoid: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeVoid),
      canSplit: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeSplit),
      canMerge: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeMerge),
      canReplace: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeReplace),
    }),
    [auth],
  );

  const refreshAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['barcode-batches'] });
    void queryClient.invalidateQueries({ queryKey: ['barcode-list'] });
    if (detailCode) {
      void queryClient.invalidateQueries({
        queryKey: ['barcode-detail', detailCode],
      });
    }
  };

  const openDetail = (code: string) => {
    setDetailCode(code);
    setDetailOpen(true);
  };

  const handleActionTrigger = (
    action: BarcodeDrawerActionType,
    row: BcBarcodeDto,
  ) => {
    if (action === 'reprint') setReprintTarget(row);
    else if (action === 'void') setVoidTarget(row);
    else if (action === 'split') setSplitTarget(row);
    else if (action === 'replace') setReplaceTarget(row);
    else if (action === 'merge') setMergeCodes([row.code]);
  };

  const filteredLocations = useMemo(() => {
    const list = locationsQuery.data ?? [];
    if (!barcodeDraft.warehouseId) return list;
    return list.filter((l) => l.warehouseId === barcodeDraft.warehouseId);
  }, [locationsQuery.data, barcodeDraft.warehouseId]);

  const batchColumns = useMemo<ColumnDef<BcGenerateBatchDto>[]>(
    () => [
      {
        accessorKey: 'batchNo',
        header: '生成批次号',
        size: 180,
        cell: ({ row }) => (
          <code className="font-mono text-xs font-medium">
            {row.original.batchNo}
          </code>
        ),
      },
      {
        accessorKey: 'kind',
        header: '类型',
        size: 90,
        cell: ({ row }) => (
          <Badge
            variant={BARCODE_KIND_META[row.original.kind]?.variant ?? 'outline'}
          >
            {BARCODE_KIND_META[row.original.kind]?.label ?? row.original.kind}
          </Badge>
        ),
      },
      {
        accessorKey: 'materialName',
        header: '物料',
        size: 200,
        cell: ({ row }) => (
          <div className="text-xs">
            <div className="font-medium">{row.original.materialName || '-'}</div>
            <div className="font-mono text-muted-foreground">
              {row.original.materialCode || '-'}
            </div>
          </div>
        ),
      },
      {
        accessorKey: 'lotNo',
        header: '批号',
        size: 140,
        cell: ({ row }) => (
          <span className="font-mono text-xs">{row.original.lotNo || '-'}</span>
        ),
      },
      {
        accessorKey: 'packCount',
        header: '张数 / 总量',
        size: 160,
        cell: ({ row }) => (
          <div className="text-xs tabular-nums">
            <span className="font-semibold">{row.original.packCount} 张</span>
            <span className="text-muted-foreground">
              {' '}
              · 总量 {formatQty(row.original.totalQty)}{' '}
              {row.original.uomName || ''}
            </span>
          </div>
        ),
      },
      {
        accessorKey: 'printedCount',
        header: '已打印张数',
        size: 110,
        cell: ({ row }) => (
          <Badge
            variant={
              row.original.printedCount >= row.original.packCount
                ? 'success'
                : 'secondary'
            }
            className="tabular-nums"
          >
            {row.original.printedCount} / {row.original.packCount}
          </Badge>
        ),
      },
      {
        accessorKey: 'generatedAt',
        header: '生成时间 / TraceId',
        size: 210,
        cell: ({ row }) => (
          <div className="space-y-0.5 text-xs">
            <div className="tabular-nums">
              {formatDateTime(row.original.generatedAt)}
            </div>
            <div className="text-muted-foreground">
              {row.original.generatedByName || row.original.generatedBy}
              {row.original.traceId ? ` · ${row.original.traceId}` : ''}
            </div>
          </div>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        size: 120,
        cell: ({ row }) => (
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => {
              setSelectedBatchFilter({
                id: row.original.id,
                batchNo: row.original.batchNo,
              });
              setBarcodePage(1);
              setActiveTab('barcodes');
            }}
          >
            <Layers className="h-3.5 w-3.5" />
            下钻明细
          </Button>
        ),
      },
    ],
    [],
  );

  const barcodeColumns = useMemo<ColumnDef<BcBarcodeDto>[]>(
    () => [
      {
        accessorKey: 'code',
        header: '条码号',
        size: 190,
        cell: ({ row }) => (
          <div className="space-y-1">
            <button
              type="button"
              className="font-mono text-xs font-semibold text-primary hover:underline cursor-pointer"
              onClick={() => openDetail(row.original.code)}
            >
              {row.original.code}
            </button>
            {row.original.isHeld ? (
              <div>
                <Badge variant="warning" className="text-[10px]">
                  已挂起
                </Badge>
              </div>
            ) : null}
          </div>
        ),
      },
      {
        accessorKey: 'kind',
        header: '类型',
        size: 85,
        cell: ({ row }) => (
          <Badge
            variant={BARCODE_KIND_META[row.original.kind]?.variant ?? 'outline'}
          >
            {BARCODE_KIND_META[row.original.kind]?.label ?? row.original.kind}
          </Badge>
        ),
      },
      {
        accessorKey: 'materialName',
        header: '物料 / 批号',
        size: 200,
        cell: ({ row }) => (
          <div className="text-xs space-y-0.5">
            <div className="font-medium">
              {row.original.materialCode || ''} {row.original.materialName || '-'}
            </div>
            {row.original.lotNo ? (
              <div className="font-mono text-muted-foreground">
                批号：{row.original.lotNo}
              </div>
            ) : null}
          </div>
        ),
      },
      {
        accessorKey: 'qty',
        header: '数量',
        size: 100,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs font-medium">
            {formatQty(row.original.qty)}{' '}
            {row.original.uomName || row.original.uomCode || ''}
          </span>
        ),
      },
      {
        id: 'statuses',
        header: '流转 / 生效 / 质量',
        size: 210,
        cell: ({ row }) => {
          const b = row.original;
          return (
            <div className="flex flex-wrap gap-1">
              <Badge
                variant={
                  BARCODE_FLOW_STATUS_META[b.flowStatus]?.variant ?? 'outline'
                }
              >
                {BARCODE_FLOW_STATUS_META[b.flowStatus]?.label ?? b.flowStatus}
              </Badge>
              <Badge
                variant={
                  BARCODE_VALID_STATUS_META[b.validStatus]?.variant ?? 'outline'
                }
              >
                {BARCODE_VALID_STATUS_META[b.validStatus]?.label ?? b.validStatus}
              </Badge>
              <Badge
                variant={
                  BARCODE_QUALITY_STATUS_META[b.qualityStatus]?.variant ??
                  'outline'
                }
              >
                {BARCODE_QUALITY_STATUS_META[b.qualityStatus]?.label ??
                  b.qualityStatus}
              </Badge>
            </div>
          );
        },
      },
      {
        id: 'location',
        header: '仓位 / 容器',
        size: 180,
        cell: ({ row }) => {
          const b = row.original;
          return (
            <div className="text-xs space-y-0.5">
              <div>
                {b.warehouseName || '-'} / {b.locationName || '-'}
              </div>
              {b.containerCode ? (
                <div className="font-mono text-muted-foreground">
                  容器：{b.containerCode}
                </div>
              ) : null}
            </div>
          );
        },
      },
      {
        accessorKey: 'printCount',
        header: '打印次数',
        size: 90,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs">{row.original.printCount}</span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        size: 260,
        cell: ({ row }) => {
          const b = row.original;
          const guards = evaluateBarcodeActionGuards(b, actionPermissions);
          return (
            <div className="flex flex-wrap items-center gap-1">
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                onClick={() => openDetail(b.code)}
              >
                <Eye className="h-3.5 w-3.5" />
                详情
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!guards.reprint.allowed}
                title={guards.reprint.reason}
                onClick={() => setReprintTarget(b)}
              >
                <Printer className="h-3.5 w-3.5" />
                补打
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!guards.split.allowed}
                title={guards.split.reason}
                onClick={() => setSplitTarget(b)}
              >
                <Scissors className="h-3.5 w-3.5" />
                拆分
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!guards.replace.allowed}
                title={guards.replace.reason}
                onClick={() => setReplaceTarget(b)}
              >
                <RefreshCw className="h-3.5 w-3.5" />
                换码
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                disabled={!guards.void.allowed}
                title={guards.void.reason}
                onClick={() => setVoidTarget(b)}
              >
                <Ban className="h-3.5 w-3.5" />
                作废
              </Button>
            </div>
          );
        },
      },
    ],
    [actionPermissions],
  );

  const selectedLotCodes = useMemo(
    () =>
      selectedRows
        .filter((r) => r.kind === 'lot' && r.validStatus === 'normal' && !r.isHeld)
        .map((r) => r.code),
    [selectedRows],
  );

  return (
    <div className="space-y-6">
      <PageHeader
        title="条码记录"
        subtitle="查询生成批次与条码明细，支持履历溯源、补打、作废、拆分、合并、换码与扫码解析。"
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              onClick={() => setScanOpen(true)}
            >
              <QrCode className="h-4 w-4" />
              扫码解析
            </Button>
            {auth.hasPermission(BARCODE_PERMISSIONS.GenerateCreate) ? (
              <Button
                type="button"
                onClick={() => {
                  if (inRouter) {
                    navigate('/barcode/generate');
                  } else {
                    window.location.assign('/barcode/generate');
                  }
                }}
              >
                去生成条码
              </Button>
            ) : null}
          </>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(val) => setActiveTab(val as 'batches' | 'barcodes')}
      >
        <TabsList>
          <TabsTrigger value="batches">生成批次</TabsTrigger>
          <TabsTrigger value="barcodes">条码明细</TabsTrigger>
        </TabsList>

        <TabsContent value="batches" className="space-y-4">
          <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-card p-3">
            <div className="relative w-64">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                placeholder="批次号 / 批号 / 物料关键字"
                className="pl-8"
                value={batchDraft.keyword}
                onChange={(e) =>
                  setBatchDraft((d) => ({ ...d, keyword: e.target.value }))
                }
              />
            </div>
            <SimpleSelect
              className="w-36"
              allowClear
              clearLabel="全部类型"
              value={batchDraft.kind}
              onValueChange={(val) =>
                setBatchDraft((d) => ({ ...d, kind: val }))
              }
              placeholder="条码类型"
              options={[
                { value: 'unit', label: '单品码' },
                { value: 'lot', label: '批号码' },
              ]}
            />
            <Input
              type="date"
              className="w-40"
              aria-label="批次开始日期"
              value={batchDraft.dateFrom}
              onChange={(e) =>
                setBatchDraft((d) => ({ ...d, dateFrom: e.target.value }))
              }
            />
            <Input
              type="date"
              className="w-40"
              aria-label="批次结束日期"
              value={batchDraft.dateTo}
              onChange={(e) =>
                setBatchDraft((d) => ({ ...d, dateTo: e.target.value }))
              }
            />
            <Button
              type="button"
              onClick={() => {
                setBatchPage(1);
                setBatchApplied({ ...batchDraft });
              }}
            >
              查询
            </Button>
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setBatchDraft(EMPTY_BATCH_FILTER);
                setBatchApplied(EMPTY_BATCH_FILTER);
                setBatchPage(1);
              }}
            >
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </div>

          <DataTable
            data={batchesQuery.data?.items ?? []}
            columns={batchColumns}
            loading={batchesQuery.isLoading}
            page={batchPage}
            pageSize={batchPageSize}
            total={batchesQuery.data?.total ?? 0}
            onPageChange={(nextPage, nextSize) => {
              setBatchPage(nextPage);
              setBatchPageSize(nextSize);
            }}
          />
        </TabsContent>

        <TabsContent value="barcodes" className="space-y-4">
          <div className="space-y-2 rounded-lg border border-border bg-card p-3">
            <div className="flex flex-wrap items-center gap-2">
              <Input
                placeholder="条码号"
                className="w-44 font-mono"
                value={barcodeDraft.code}
                onChange={(e) =>
                  setBarcodeDraft((d) => ({ ...d, code: e.target.value }))
                }
              />
              <Input
                placeholder="批号"
                className="w-36 font-mono"
                value={barcodeDraft.lotNo}
                onChange={(e) =>
                  setBarcodeDraft((d) => ({ ...d, lotNo: e.target.value }))
                }
              />
              <SimpleSelect
                className="w-44"
                allowClear
                clearLabel="全部物料"
                value={barcodeDraft.materialId}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, materialId: val }))
                }
                placeholder="物料"
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} ${m.name}`,
                }))}
              />
              <SimpleSelect
                className="w-32"
                allowClear
                clearLabel="全部类型"
                value={barcodeDraft.kind}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, kind: val }))
                }
                placeholder="类型"
                options={[
                  { value: 'unit', label: '单品码' },
                  { value: 'lot', label: '批号码' },
                  { value: 'container', label: '容器码' },
                ]}
              />
              <SimpleSelect
                className="w-32"
                allowClear
                clearLabel="全部流转"
                value={barcodeDraft.flowStatus}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, flowStatus: val }))
                }
                placeholder="流转状态"
                options={[
                  { value: 'created', label: '创建' },
                  { value: 'received', label: '暂收' },
                  { value: 'in_stock', label: '在库' },
                  { value: 'in_transit', label: '在途' },
                  { value: 'issued', label: '已出库' },
                ]}
              />
              <SimpleSelect
                className="w-32"
                allowClear
                clearLabel="全部生效"
                value={barcodeDraft.validStatus}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, validStatus: val }))
                }
                placeholder="生效状态"
                options={[
                  { value: 'normal', label: '正常' },
                  { value: 'void', label: '已作废' },
                ]}
              />
              <SimpleSelect
                className="w-32"
                allowClear
                clearLabel="全部质量"
                value={barcodeDraft.qualityStatus}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, qualityStatus: val }))
                }
                placeholder="质量状态"
                options={[
                  { value: 'uninspected', label: '未检' },
                  { value: 'qualified', label: '合格' },
                  { value: 'unqualified', label: '不合格' },
                  { value: 'scrapped', label: '报废' },
                ]}
              />
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <SimpleSelect
                className="w-40"
                allowClear
                clearLabel="全部仓库"
                value={barcodeDraft.warehouseId}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({
                    ...d,
                    warehouseId: val,
                    locationId: '',
                  }))
                }
                placeholder="仓库"
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.code} ${w.name}`,
                }))}
              />
              <SimpleSelect
                className="w-40"
                allowClear
                clearLabel="全部库位"
                value={barcodeDraft.locationId}
                onValueChange={(val) =>
                  setBarcodeDraft((d) => ({ ...d, locationId: val }))
                }
                placeholder="库位"
                options={filteredLocations.map((l) => ({
                  value: l.id,
                  label: `${l.code} ${l.name}`,
                }))}
              />
              <Input
                placeholder="容器 ID"
                className="w-36 font-mono"
                value={barcodeDraft.containerCodeOrId}
                onChange={(e) =>
                  setBarcodeDraft((d) => ({
                    ...d,
                    containerCodeOrId: e.target.value,
                  }))
                }
              />
              <Input
                type="date"
                className="w-36"
                aria-label="条码开始日期"
                value={barcodeDraft.dateFrom}
                onChange={(e) =>
                  setBarcodeDraft((d) => ({ ...d, dateFrom: e.target.value }))
                }
              />
              <Input
                type="date"
                className="w-36"
                aria-label="条码结束日期"
                value={barcodeDraft.dateTo}
                onChange={(e) =>
                  setBarcodeDraft((d) => ({ ...d, dateTo: e.target.value }))
                }
              />
              <Button
                type="button"
                onClick={() => {
                  setBarcodePage(1);
                  setBarcodeApplied({ ...barcodeDraft });
                }}
              >
                查询
              </Button>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setBarcodeDraft(EMPTY_BARCODE_FILTER);
                  setBarcodeApplied(EMPTY_BARCODE_FILTER);
                  setSelectedBatchFilter(null);
                  setBarcodePage(1);
                }}
              >
                <RotateCcw className="h-3.5 w-3.5" />
                重置
              </Button>

              {selectedBatchFilter ? (
                <Badge variant="info" className="gap-1">
                  批次：{selectedBatchFilter.batchNo}
                  <button
                    type="button"
                    aria-label="清除批次筛选"
                    onClick={() => setSelectedBatchFilter(null)}
                    className="cursor-pointer hover:opacity-75"
                  >
                    <X className="h-3 w-3" />
                  </button>
                </Badge>
              ) : null}
            </div>
          </div>

          <DataTable
            data={barcodesQuery.data?.items ?? []}
            columns={barcodeColumns}
            loading={barcodesQuery.isLoading}
            enableRowSelection
            selectedRowKeys={selectedRowKeys}
            onSelectionChange={(keys, rows) => {
              setSelectedRowKeys(keys);
              setSelectedRows(rows);
            }}
            actionsSlot={
              actionPermissions.canMerge ? (
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={selectedLotCodes.length < 2}
                  title={
                    selectedLotCodes.length < 2
                      ? '请勾选至少 2 个正常且未挂起的批号码进行合并'
                      : undefined
                  }
                  onClick={() => setMergeCodes(selectedLotCodes)}
                >
                  <GitMerge className="h-3.5 w-3.5" />
                  批量合并 ({selectedLotCodes.length})
                </Button>
              ) : null
            }
            page={barcodePage}
            pageSize={barcodePageSize}
            total={barcodesQuery.data?.total ?? 0}
            onPageChange={(nextPage, nextSize) => {
              setBarcodePage(nextPage);
              setBarcodePageSize(nextSize);
            }}
          />
        </TabsContent>
      </Tabs>

      <BarcodeDetailDrawer
        open={detailOpen}
        code={detailCode}
        onOpenChange={setDetailOpen}
        onSelectCode={(nextCode) => setDetailCode(nextCode)}
        onTriggerAction={handleActionTrigger}
      />

      <BarcodeReprintDialog
        open={Boolean(reprintTarget)}
        onOpenChange={(next) => !next && setReprintTarget(null)}
        barcode={reprintTarget}
        onSuccess={refreshAll}
      />

      <BarcodeVoidDialog
        open={Boolean(voidTarget)}
        onOpenChange={(next) => !next && setVoidTarget(null)}
        barcode={voidTarget}
        onSuccess={refreshAll}
      />

      <BarcodeSplitDialog
        open={Boolean(splitTarget)}
        onOpenChange={(next) => !next && setSplitTarget(null)}
        barcode={splitTarget}
        onSuccess={refreshAll}
      />

      <BarcodeMergeDialog
        open={Boolean(mergeCodes)}
        onOpenChange={(next) => !next && setMergeCodes(null)}
        initialCodes={mergeCodes ?? []}
        onSuccess={() => {
          setSelectedRowKeys([]);
          setSelectedRows([]);
          refreshAll();
        }}
      />

      <BarcodeReplaceDialog
        open={Boolean(replaceTarget)}
        onOpenChange={(next) => !next && setReplaceTarget(null)}
        barcode={replaceTarget}
        onSuccess={(res) => {
          if (detailOpen && res.barcode?.code) {
            setDetailCode(res.barcode.code);
          }
          refreshAll();
        }}
      />

      <ScanResolveDialog
        open={scanOpen}
        onOpenChange={setScanOpen}
        onOpenBarcodeDetail={openDetail}
      />
    </div>
  );
}
