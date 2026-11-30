import { useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowRightLeft,
  Eye,
  PackageMinus,
  PackagePlus,
  Plus,
  Printer,
  QrCode,
  RotateCcw,
  Search,
} from 'lucide-react';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import { barcodeMasterDataApi, containerApi } from '../api';
import {
  ContainerDetailDrawer,
  ContainerGenerateDialog,
  ContainerPackDialog,
  ContainerTransferDialog,
  ContainerUnpackDialog,
} from '../components/ContainerActionDialogs';
import { ScanResolveDialog } from '../components/ScanResolveDialog';
import type { BcContainerDto, ContainerPageQuery } from '../types';
import {
  BARCODE_PERMISSIONS,
  CONTAINER_CAPACITY_MODE_LABELS,
  CONTAINER_KIND_LABELS,
  CONTAINER_STATUS_META,
  DEFAULT_LABEL_TEMPLATES,
  buildContainerLabelPrintData,
  formatQty,
  getContainerAllowNest,
} from '../utils';

interface ContainerFilterDraft {
  keyword: string;
  containerTypeId: string;
  status: string;
  warehouseId: string;
}

const EMPTY_FILTER: ContainerFilterDraft = {
  keyword: '',
  containerTypeId: '',
  status: '',
  warehouseId: '',
};

export default function BarcodeContainersPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canUpdate = auth.hasPermission(BARCODE_PERMISSIONS.ContainerUpdate);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<ContainerFilterDraft>(EMPTY_FILTER);
  const [applied, setApplied] = useState<ContainerFilterDraft>(EMPTY_FILTER);

  const [generateOpen, setGenerateOpen] = useState(false);
  const [scanOpen, setScanOpen] = useState(false);

  const [detailCode, setDetailCode] = useState<string | null>(null);
  const [detailOpen, setDetailOpen] = useState(false);

  const [packTarget, setPackTarget] = useState<BcContainerDto | null>(null);
  const [unpackState, setUnpackState] = useState<{
    container: BcContainerDto;
    codes: string[];
  } | null>(null);
  const [transferState, setTransferState] = useState<{
    container: BcContainerDto;
    codes: string[];
  } | null>(null);
  const [printContainers, setPrintContainers] = useState<BcContainerDto[] | null>(
    null,
  );

  const typesQuery = useQuery({
    queryKey: ['barcode-containers-types'],
    queryFn: () => barcodeMasterDataApi.listContainerTypes(),
  });

  const warehousesQuery = useQuery({
    queryKey: ['barcode-containers-warehouses'],
    queryFn: () => barcodeMasterDataApi.listWarehouses(),
  });

  const labelTemplatesQuery = useQuery({
    queryKey: ['barcode-container-label-templates'],
    queryFn: () => printTemplatesApi.page({ page: 1, pageSize: 100, status: 1 }),
  });

  const queryParams = useMemo<ContainerPageQuery>(
    () => ({
      page,
      pageSize,
      ...(applied.keyword.trim() ? { keyword: applied.keyword.trim() } : {}),
      ...(applied.containerTypeId
        ? { containerTypeId: applied.containerTypeId }
        : {}),
      ...(applied.status ? { status: applied.status } : {}),
      ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
    }),
    [page, pageSize, applied],
  );

  const containersQuery = useQuery({
    queryKey: ['barcode-containers', queryParams],
    queryFn: () => containerApi.page(queryParams),
  });

  const containerTemplate = useMemo(() => {
    const items = labelTemplatesQuery.data?.items ?? [];
    return (
      items.find((t) => t.code === DEFAULT_LABEL_TEMPLATES.container) ??
      items.find((t) => t.templateType === 'ContainerLabel') ??
      items[0] ??
      null
    );
  }, [labelTemplatesQuery.data]);

  const refreshAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['barcode-containers'] });
    if (detailCode) {
      void queryClient.invalidateQueries({
        queryKey: ['container-detail', detailCode],
      });
    }
  };

  const openDetail = (code: string) => {
    setDetailCode(code);
    setDetailOpen(true);
  };

  const columns = useMemo<ColumnDef<BcContainerDto>[]>(
    () => [
      {
        accessorKey: 'code',
        header: '容器编码',
        size: 170,
        cell: ({ row }) => (
          <button
            type="button"
            className="font-mono text-xs font-semibold text-primary hover:underline cursor-pointer"
            onClick={() => openDetail(row.original.code)}
          >
            {row.original.code}
          </button>
        ),
      },
      {
        accessorKey: 'containerTypeName',
        header: '容器类型 / 嵌套',
        size: 200,
        cell: ({ row }) => {
          const c = row.original;
          const allowNest = getContainerAllowNest(c);
          return (
            <div className="space-y-1 text-xs">
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="font-medium">{c.containerTypeName || '-'}</span>
                {c.kind ? (
                  <Badge variant="outline">
                    {CONTAINER_KIND_LABELS[c.kind] ?? c.kind}
                  </Badge>
                ) : null}
                <Badge variant={allowNest ? 'indigo' : 'secondary'}>
                  {allowNest ? '可嵌套' : '不可嵌套'}
                </Badge>
              </div>
              <div className="text-muted-foreground">
                {CONTAINER_CAPACITY_MODE_LABELS[c.capacityMode ?? ''] ??
                  c.capacityMode ??
                  '-'}{' '}
                · 上限 {formatQty(c.capacity)}
              </div>
            </div>
          );
        },
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 95,
        cell: ({ row }) => (
          <Badge
            variant={
              CONTAINER_STATUS_META[row.original.status]?.variant ?? 'outline'
            }
          >
            {CONTAINER_STATUS_META[row.original.status]?.label ??
              row.original.status}
          </Badge>
        ),
      },
      {
        id: 'location',
        header: '当前仓库 / 库位',
        size: 180,
        cell: ({ row }) => (
          <div className="text-xs">
            {row.original.warehouseName || '-'} /{' '}
            {row.original.locationName || '-'}
          </div>
        ),
      },
      {
        accessorKey: 'parentContainerCode',
        header: '上级容器',
        size: 140,
        cell: ({ row }) =>
          row.original.parentContainerCode ? (
            <button
              type="button"
              className="font-mono text-xs text-primary hover:underline cursor-pointer"
              onClick={() => openDetail(row.original.parentContainerCode!)}
            >
              {row.original.parentContainerCode}
            </button>
          ) : (
            <span className="text-xs text-muted-foreground">-</span>
          ),
      },
      {
        id: 'counts',
        header: '直接件数 / 总码数 / 总数量',
        size: 190,
        cell: ({ row }) => {
          const c = row.original;
          return (
            <div className="text-xs tabular-nums">
              <span>{c.directItemCount} 件</span>
              <span className="text-muted-foreground">
                {' '}
                / {c.totalBarcodeCount} 码 /{' '}
              </span>
              <span className="font-medium">{formatQty(c.totalQty)}</span>
            </div>
          );
        },
      },
      {
        id: 'actions',
        header: '操作',
        size: 260,
        cell: ({ row }) => {
          const c = row.original;
          return (
            <div className="flex flex-wrap items-center gap-1">
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                onClick={() => openDetail(c.code)}
              >
                <Eye className="h-3.5 w-3.5" />
                详情
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!canUpdate || c.status === 'disabled'}
                onClick={() => setPackTarget(c)}
              >
                <PackagePlus className="h-3.5 w-3.5" />
                装箱
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!canUpdate || c.directItemCount === 0}
                onClick={() => setUnpackState({ container: c, codes: [] })}
              >
                <PackageMinus className="h-3.5 w-3.5" />
                拆箱
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!canUpdate || c.directItemCount === 0}
                onClick={() => setTransferState({ container: c, codes: [] })}
              >
                <ArrowRightLeft className="h-3.5 w-3.5" />
                转箱
              </Button>
              <Button
                type="button"
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-xs"
                disabled={!containerTemplate}
                onClick={() => setPrintContainers([c])}
              >
                <Printer className="h-3.5 w-3.5" />
                打印
              </Button>
            </div>
          );
        },
      },
    ],
    [canUpdate, containerTemplate],
  );

  return (
    <div className="space-y-6">
      <PageHeader
        title="容器管理"
        subtitle="管理托盘、周转箱与纸箱等容器编码，支持批量生码、3 层嵌套装箱、拆箱、转箱与扫码解析。"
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
            {canUpdate ? (
              <Button type="button" onClick={() => setGenerateOpen(true)}>
                <Plus className="h-4 w-4" />
                批量生成容器码
              </Button>
            ) : null}
          </>
        }
      />

      <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-card p-3">
        <div className="relative w-56">
          <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
          <Input
            placeholder="容器编码关键字"
            className="pl-8 font-mono"
            value={draft.keyword}
            onChange={(e) =>
              setDraft((d) => ({ ...d, keyword: e.target.value }))
            }
          />
        </div>
        <SimpleSelect
          className="w-44"
          allowClear
          clearLabel="全部容器类型"
          value={draft.containerTypeId}
          onValueChange={(val) =>
            setDraft((d) => ({ ...d, containerTypeId: val }))
          }
          placeholder="容器类型"
          options={(typesQuery.data ?? []).map((t) => ({
            value: t.id,
            label: `${t.name} (${t.code})`,
          }))}
        />
        <SimpleSelect
          className="w-32"
          allowClear
          clearLabel="全部状态"
          value={draft.status}
          onValueChange={(val) => setDraft((d) => ({ ...d, status: val }))}
          placeholder="状态"
          options={[
            { value: 'empty', label: '空' },
            { value: 'in_use', label: '使用中' },
            { value: 'disabled', label: '停用' },
          ]}
        />
        <SimpleSelect
          className="w-40"
          allowClear
          clearLabel="全部仓库"
          value={draft.warehouseId}
          onValueChange={(val) => setDraft((d) => ({ ...d, warehouseId: val }))}
          placeholder="仓库"
          options={(warehousesQuery.data ?? []).map((w) => ({
            value: w.id,
            label: `${w.code} ${w.name}`,
          }))}
        />
        <Button
          type="button"
          onClick={() => {
            setPage(1);
            setApplied({ ...draft });
          }}
        >
          查询
        </Button>
        <Button
          type="button"
          variant="outline"
          onClick={() => {
            setDraft(EMPTY_FILTER);
            setApplied(EMPTY_FILTER);
            setPage(1);
          }}
        >
          <RotateCcw className="h-3.5 w-3.5" />
          重置
        </Button>
      </div>

      <DataTable
        data={containersQuery.data?.items ?? []}
        columns={columns}
        loading={containersQuery.isLoading}
        page={page}
        pageSize={pageSize}
        total={containersQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextSize) => {
          setPage(nextPage);
          setPageSize(nextSize);
        }}
      />

      <ContainerGenerateDialog
        open={generateOpen}
        onOpenChange={setGenerateOpen}
        onGenerated={() => refreshAll()}
        onPrintContainers={(items) => {
          setGenerateOpen(false);
          setPrintContainers(items);
        }}
      />

      <ContainerDetailDrawer
        open={detailOpen}
        code={detailCode}
        onOpenChange={setDetailOpen}
        onSelectContainerCode={(nextCode) => setDetailCode(nextCode)}
        onPack={(c) => setPackTarget(c)}
        onUnpack={(c, codes) =>
          setUnpackState({ container: c, codes: codes ?? [] })
        }
        onTransfer={(c, codes) =>
          setTransferState({ container: c, codes: codes ?? [] })
        }
        onPrint={(c) => setPrintContainers([c])}
      />

      <ContainerPackDialog
        open={Boolean(packTarget)}
        onOpenChange={(next) => !next && setPackTarget(null)}
        container={packTarget}
        onSuccess={refreshAll}
      />

      <ContainerUnpackDialog
        open={Boolean(unpackState)}
        onOpenChange={(next) => !next && setUnpackState(null)}
        container={unpackState?.container ?? null}
        initialSelectedCodes={unpackState?.codes ?? []}
        onSuccess={refreshAll}
      />

      <ContainerTransferDialog
        open={Boolean(transferState)}
        onOpenChange={(next) => !next && setTransferState(null)}
        container={transferState?.container ?? null}
        initialSelectedCodes={transferState?.codes ?? []}
        onSuccess={refreshAll}
      />

      <ScanResolveDialog
        open={scanOpen}
        onOpenChange={setScanOpen}
        onOpenContainerDetail={openDetail}
      />

      {printContainers ? (
        <PrintPreviewModal
          open={Boolean(printContainers)}
          title="容器标签打印预览"
          template={containerTemplate}
          data={buildContainerLabelPrintData(printContainers)}
          bizType="bc_barcode"
          bizIds={printContainers.map((c) => c.code)}
          onClose={() => setPrintContainers(null)}
        />
      ) : null}
    </div>
  );
}
