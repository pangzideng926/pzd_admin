import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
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
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type { InvFifoViolationDto, InvFifoViolationQuery } from '../types';
import {
  INVENTORY_FIFO_LEVEL_META,
  INVENTORY_PERMISSIONS,
  formatDateTime,
  formatQty,
  parseSkippedLots,
  triggerInventoryFileDownload,
} from '../utils';

interface FifoFilterDraft {
  keyword: string;
  materialId: string;
  warehouseId: string;
  docNo: string;
  fifoLevel: string;
  dateFrom: string;
  dateTo: string;
}

const EMPTY_FILTER: FifoFilterDraft = {
  keyword: '',
  materialId: '',
  warehouseId: '',
  docNo: '',
  fifoLevel: '',
  dateFrom: '',
  dateTo: '',
};

export default function InventoryFifoViolationsPage() {
  const auth = useAuth();
  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.FifoSelect);
  const canExport = auth.hasPermission(INVENTORY_PERMISSIONS.FifoExport);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<FifoFilterDraft>(EMPTY_FILTER);
  const [applied, setApplied] = useState<FifoFilterDraft>(EMPTY_FILTER);

  const materialsQuery = useQuery({
    queryKey: ['inv-fifo-materials'],
    queryFn: () => inventoryMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const warehousesQuery = useQuery({
    queryKey: ['inv-fifo-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const filterParams = useMemo<
    Omit<InvFifoViolationQuery, 'page' | 'pageSize'>
  >(
    () => ({
      ...(applied.keyword.trim() ? { keyword: applied.keyword.trim() } : {}),
      ...(applied.materialId ? { materialId: applied.materialId } : {}),
      ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      ...(applied.docNo.trim() ? { docNo: applied.docNo.trim() } : {}),
      ...(applied.fifoLevel ? { fifoLevel: applied.fifoLevel } : {}),
      ...(applied.dateFrom ? { dateFrom: applied.dateFrom } : {}),
      ...(applied.dateTo ? { dateTo: applied.dateTo } : {}),
    }),
    [applied],
  );

  const queryParams = useMemo<InvFifoViolationQuery>(
    () => ({
      ...filterParams,
      page,
      pageSize,
    }),
    [filterParams, page, pageSize],
  );

  const violationsQuery = useQuery({
    queryKey: ['inv-fifo-violations', queryParams],
    queryFn: () => inventoryApi.listFifoViolations(queryParams),
    enabled: canSelect,
  });

  const exportMutation = useMutation({
    mutationFn: () => inventoryApi.exportFifoViolations(filterParams),
    onSuccess: (blob) => {
      const stamp = new Date().toISOString().slice(0, 10).replace(/-/g, '');
      triggerInventoryFileDownload(blob, `fifo-violations-${stamp}.xlsx`);
      toast.success('已导出先进先出越序记录');
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '导出 Excel 失败');
    },
  });

  const handleSearch = () => {
    setPage(1);
    setApplied(draft);
  };

  const handleReset = () => {
    setPage(1);
    setDraft(EMPTY_FILTER);
    setApplied(EMPTY_FILTER);
  };

  const columns: ColumnDef<InvFifoViolationDto>[] = [
    {
      id: 'doc',
      header: '越序单据',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono font-semibold">
            {row.original.docNo || '-'}
          </div>
          <div className="text-muted-foreground">
            {row.original.docPage || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'material',
      header: '物料',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono font-medium">
            {row.original.materialCode || '-'}
          </div>
          <div>{row.original.materialName || '-'}</div>
        </div>
      ),
    },
    {
      id: 'warehouseLocation',
      header: '仓库 / 库位',
      cell: ({ row }) => (
        <div className="text-xs">
          <div>{row.original.warehouseName || '-'}</div>
          <div className="font-mono text-muted-foreground">
            {row.original.locationCode || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'skippedLots',
      header: '被跳过批次',
      cell: ({ row }) => {
        const lots = parseSkippedLots(row.original.skippedLotsJson);
        if (lots.length === 0) {
          return <span className="text-xs text-muted-foreground">-</span>;
        }
        return (
          <div className="flex flex-wrap gap-1 max-w-64">
            {lots.map((lot, idx) => {
              const qtyVal = lot.availableQty ?? lot.qty;
              return (
                <Badge
                  key={`${lot.lotNo ?? 'lot'}-${idx}`}
                  variant="warning"
                  className="font-mono text-[11px]"
                >
                  {lot.lotNo || '无批号'}
                  {lot.locationCode ? `@${lot.locationCode}` : ''}
                  {qtyVal !== undefined ? ` ×${formatQty(qtyVal)}` : ''}
                </Badge>
              );
            })}
          </div>
        );
      },
    },
    {
      id: 'actual',
      header: '实发批次 / 数量',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono font-semibold">
            {row.original.actualLotNo || '-'}
          </div>
          <div className="tabular-nums text-muted-foreground">
            实发：{formatQty(row.original.actualQty)}
          </div>
        </div>
      ),
    },
    {
      accessorKey: 'fifoLevel',
      header: '管控级别',
      cell: ({ row }) => {
        const meta = INVENTORY_FIFO_LEVEL_META[row.original.fifoLevel];
        return (
          <Badge variant={meta?.variant ?? 'outline'}>
            {meta?.label ?? row.original.fifoLevel}
          </Badge>
        );
      },
    },
    {
      accessorKey: 'reason',
      header: '越序原因',
      cell: ({ row }) => (
        <span className="text-xs">{row.original.reason || '-'}</span>
      ),
    },
    {
      id: 'actors',
      header: '操作人 / 授权人',
      cell: ({ row }) => (
        <div className="text-xs">
          <div>操作：{row.original.operatorName || '-'}</div>
          <div className="text-muted-foreground">
            授权：{row.original.authorizedByName || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'occurredAndTrace',
      header: '发生时间 / TraceId',
      cell: ({ row }) => (
        <div className="text-xs">
          <div>{formatDateTime(row.original.occurredAt)}</div>
          <div className="font-mono text-[11px] text-muted-foreground">
            {row.original.traceId || '-'}
          </div>
        </div>
      ),
    },
  ];

  return (
    <div className="space-y-4">
      <PageHeader
        title="FIFO 越序记录"
        subtitle="审计先进先出提醒级与管控级放行的越序出库明细，记录被跳过推荐批次、实发批次、原因与授权人。"
        actions={
          canExport ? (
            <Button
              type="button"
              variant="outline"
              disabled={exportMutation.isPending}
              onClick={() => exportMutation.mutate()}
            >
              {exportMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <Download className="h-4 w-4" />
              )}
              导出 Excel
            </Button>
          ) : null
        }
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无查询权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:fifo:select</code> 权限，无法查看越序记录。
          </AlertDescription>
        </Alert>
      ) : (
        <DataTable
          data={violationsQuery.data?.items ?? []}
          columns={columns}
          loading={violationsQuery.isLoading}
          page={page}
          pageSize={pageSize}
          total={violationsQuery.data?.total ?? 0}
          onPageChange={(nextPage, nextSize) => {
            setPage(nextPage);
            setPageSize(nextSize);
          }}
          emptyText="暂无先进先出越序记录"
          searchSlot={
            <div className="flex flex-wrap items-center gap-2">
              <div className="relative w-44">
                <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                <Input
                  aria-label="越序关键字"
                  className="pl-8"
                  placeholder="单据 / 物料 / 原因..."
                  value={draft.keyword}
                  onChange={(e) =>
                    setDraft((d) => ({ ...d, keyword: e.target.value }))
                  }
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') handleSearch();
                  }}
                />
              </div>
              <SimpleSelect
                aria-label="筛选物料"
                className="w-44"
                allowClear
                clearLabel="全部物料"
                value={draft.materialId}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, materialId: v }))
                }
                placeholder="全部物料"
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} ${m.name}`,
                }))}
              />
              <SimpleSelect
                aria-label="筛选仓库"
                className="w-36"
                allowClear
                clearLabel="全部仓库"
                value={draft.warehouseId}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, warehouseId: v }))
                }
                placeholder="全部仓库"
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.name} (${w.code})`,
                }))}
              />
              <Input
                aria-label="越序单据号"
                className="w-36 font-mono"
                placeholder="单据号..."
                value={draft.docNo}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, docNo: e.target.value }))
                }
              />
              <SimpleSelect
                aria-label="筛选管控级别"
                className="w-32"
                allowClear
                clearLabel="全部级别"
                value={draft.fifoLevel}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, fifoLevel: v }))
                }
                placeholder="全部级别"
                options={[
                  { value: 'warn', label: '提醒级' },
                  { value: 'strict', label: '管控级' },
                  { value: 'strict_by_day', label: '管控按天' },
                ]}
              />
              <Input
                aria-label="开始日期"
                type="date"
                className="w-36"
                value={draft.dateFrom}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, dateFrom: e.target.value }))
                }
              />
              <Input
                aria-label="结束日期"
                type="date"
                className="w-36"
                value={draft.dateTo}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, dateTo: e.target.value }))
                }
              />
              <Button type="button" size="sm" onClick={handleSearch}>
                <Search className="h-3.5 w-3.5" />
                查询
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={handleReset}
              >
                <RotateCcw className="h-3.5 w-3.5" />
                重置
              </Button>
            </div>
          }
        />
      )}
    </div>
  );
}
