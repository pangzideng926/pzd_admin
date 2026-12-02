import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowRight,
  Barcode,
  Eye,
  GitBranch,
  History,
  Lock,
  RotateCcw,
  Search,
  ShieldAlert,
} from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_QUALITY_STATUS_META,
  MATERIAL_CONTROL_TYPE_META,
} from '@/features/barcode/utils';
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type { InvBalanceDto, InvBalanceQuery } from '../types';
import {
  INVENTORY_LOCK_REASON_META,
  INVENTORY_LOCK_STATUS_META,
  INVENTORY_PERMISSIONS,
  formatDate,
  formatDateTime,
  formatQty,
} from '../utils';

interface BalanceFilterDraft {
  keyword: string;
  materialId: string;
  warehouseId: string;
  locationId: string;
  lotNo: string;
  belowSafetyOnly: boolean;
  needsCheckOnly: boolean;
}

const EMPTY_FILTER: BalanceFilterDraft = {
  keyword: '',
  materialId: '',
  warehouseId: '',
  locationId: '',
  lotNo: '',
  belowSafetyOnly: false,
  needsCheckOnly: false,
};

function parseBalanceFilterFromSearchParams(sp: URLSearchParams): BalanceFilterDraft {
  const below = sp.get('belowSafetyOnly')?.trim().toLowerCase();
  const needsCheck = sp.get('needsCheckOnly')?.trim().toLowerCase();
  return {
    keyword: sp.get('keyword') ?? '',
    materialId: sp.get('materialId') ?? '',
    warehouseId: sp.get('warehouseId') ?? '',
    locationId: sp.get('locationId') ?? '',
    lotNo: sp.get('lotNo') ?? '',
    belowSafetyOnly: below === 'true' || below === '1',
    needsCheckOnly: needsCheck === 'true' || needsCheck === '1',
  };
}

export default function InventoryBalancesPage() {
  const auth = useAuth();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.BalanceSelect);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<BalanceFilterDraft>(() =>
    parseBalanceFilterFromSearchParams(searchParams),
  );
  const [applied, setApplied] = useState<BalanceFilterDraft>(() =>
    parseBalanceFilterFromSearchParams(searchParams),
  );
  const [drilldownId, setDrilldownId] = useState<string | null>(null);

  const materialsQuery = useQuery({
    queryKey: ['inv-bal-materials'],
    queryFn: () => inventoryMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const warehousesQuery = useQuery({
    queryKey: ['inv-bal-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const locationsQuery = useQuery({
    queryKey: ['inv-bal-locations'],
    queryFn: () => inventoryMasterDataApi.listLocations(),
    enabled: canSelect,
  });

  const filteredLocations = useMemo(() => {
    const all = locationsQuery.data ?? [];
    if (!draft.warehouseId) {
      return all;
    }
    return all.filter((loc) => loc.warehouseId === draft.warehouseId);
  }, [locationsQuery.data, draft.warehouseId]);

  const queryParams = useMemo<InvBalanceQuery>(
    () => ({
      page,
      pageSize,
      ...(applied.keyword.trim() ? { keyword: applied.keyword.trim() } : {}),
      ...(applied.materialId ? { materialId: applied.materialId } : {}),
      ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      ...(applied.locationId ? { locationId: applied.locationId } : {}),
      ...(applied.lotNo.trim() ? { lotNo: applied.lotNo.trim() } : {}),
      ...(applied.belowSafetyOnly ? { belowSafetyOnly: true } : {}),
      ...(applied.needsCheckOnly ? { needsCheckOnly: true } : {}),
    }),
    [page, pageSize, applied],
  );

  const balancesQuery = useQuery({
    queryKey: ['inv-balances', queryParams],
    queryFn: () => inventoryApi.listBalances(queryParams),
    enabled: canSelect,
  });

  const drilldownQuery = useQuery({
    queryKey: ['inv-balance-drilldown', drilldownId],
    queryFn: () => inventoryApi.getBalanceDrilldown(drilldownId!),
    enabled: Boolean(drilldownId),
  });

  const handleSearch = () => {
    setPage(1);
    setApplied(draft);
  };

  const handleReset = () => {
    setPage(1);
    setDraft(EMPTY_FILTER);
    setApplied(EMPTY_FILTER);
    if (searchParams.size > 0) {
      setSearchParams({}, { replace: true });
    }
  };

  const goTrace = (params: Record<string, string | undefined>) => {
    const sp = new URLSearchParams();
    sp.set('direction', 'forward');
    for (const [k, v] of Object.entries(params)) {
      if (v) sp.set(k, v);
    }
    setDrilldownId(null);
    navigate(`/inventory/trace?${sp.toString()}`);
  };

  const goLedger = (row: InvBalanceDto) => {
    const sp = new URLSearchParams();
    if (row.materialId) sp.set('materialId', row.materialId);
    if (row.warehouseId) sp.set('warehouseId', row.warehouseId);
    if (row.lotNo) sp.set('lotNo', row.lotNo);
    setDrilldownId(null);
    navigate(`/inventory/ledger?${sp.toString()}`);
  };

  const columns: ColumnDef<InvBalanceDto>[] = [
    {
      id: 'material',
      header: '物料',
      cell: ({ row }) => {
        const b = row.original;
        const ctrlMeta = MATERIAL_CONTROL_TYPE_META[b.controlType];
        return (
          <div className="space-y-0.5">
            <div className="flex flex-wrap items-center gap-1.5">
              <span className="font-mono text-xs font-semibold">
                {b.materialCode}
              </span>
              <span className="text-sm font-medium">{b.materialName}</span>
              {ctrlMeta ? (
                <Badge variant={ctrlMeta.variant}>{ctrlMeta.label}</Badge>
              ) : null}
            </div>
            {b.materialSpec ? (
              <div className="text-xs text-muted-foreground">{b.materialSpec}</div>
            ) : null}
          </div>
        );
      },
    },
    {
      id: 'warehouseLocation',
      header: '仓库 / 库位',
      cell: ({ row }) => {
        const b = row.original;
        return (
          <div className="text-xs">
            <div className="font-medium">
              {b.warehouseName || b.warehouseCode || '-'}
            </div>
            <div className="font-mono text-muted-foreground">
              {b.locationCode || b.locationName || '-'}
            </div>
          </div>
        );
      },
    },
    {
      accessorKey: 'lotNo',
      header: '批号',
      cell: ({ row }) => (
        <span className="font-mono text-xs">{row.original.lotNo || '-'}</span>
      ),
    },
    {
      accessorKey: 'onHand',
      header: '在库',
      cell: ({ row }) => (
        <span className="font-semibold tabular-nums">
          {formatQty(row.original.onHand)}
          {row.original.uomName ? (
            <span className="ml-1 text-xs font-normal text-muted-foreground">
              {row.original.uomName}
            </span>
          ) : null}
        </span>
      ),
    },
    {
      accessorKey: 'locked',
      header: '锁定',
      cell: ({ row }) => (
        <span
          className={`tabular-nums ${
            row.original.locked > 0
              ? 'font-medium text-amber-600 dark:text-amber-400'
              : 'text-muted-foreground'
          }`}
        >
          {formatQty(row.original.locked)}
        </span>
      ),
    },
    {
      accessorKey: 'available',
      header: '可用',
      cell: ({ row }) =>
        row.original.needsCheck ? (
          <span className="inline-flex items-center gap-1.5 font-semibold text-amber-600 tabular-nums dark:text-amber-400">
            <span>{formatQty(0)}</span>
            <Badge variant="warning" className="px-1 py-0 text-[10px]">
              待核
            </Badge>
          </span>
        ) : (
          <span className="font-semibold text-emerald-600 tabular-nums dark:text-emerald-400">
            {formatQty(row.original.available)}
          </span>
        ),
    },
    {
      accessorKey: 'inTransitQty',
      header: '在途',
      cell: ({ row }) => (
        <span
          className={`tabular-nums ${
            row.original.inTransitQty > 0
              ? 'font-medium text-sky-600 dark:text-sky-400'
              : 'text-muted-foreground'
          }`}
        >
          {formatQty(row.original.inTransitQty)}
        </span>
      ),
    },
    {
      accessorKey: 'safetyStock',
      header: '安全库存',
      cell: ({ row }) => (
        <span className="tabular-nums text-xs text-muted-foreground">
          {row.original.safetyStock !== null &&
          row.original.safetyStock !== undefined
            ? formatQty(row.original.safetyStock)
            : '-'}
        </span>
      ),
    },
    {
      id: 'alerts',
      header: '状态警示',
      cell: ({ row }) => {
        const b = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            {b.isBelowSafety ? (
              <Badge variant="warning" data-testid={`below-safety-${b.id}`}>
                <AlertTriangle className="h-3 w-3" />
                低于安全库存
              </Badge>
            ) : null}
            {b.needsCheck ? (
              <Badge variant="destructive" data-testid={`needs-check-${b.id}`}>
                <ShieldAlert className="h-3 w-3" />
                待核
              </Badge>
            ) : null}
            {!b.isBelowSafety && !b.needsCheck ? (
              <Badge variant="success">正常</Badge>
            ) : null}
          </div>
        );
      },
    },
    {
      id: 'dates',
      header: '首次入库 / 更新时间',
      cell: ({ row }) => (
        <div className="text-xs text-muted-foreground">
          <div>入：{formatDate(row.original.firstInDate)}</div>
          <div>更：{formatDateTime(row.original.updatedAt)}</div>
        </div>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      cell: ({ row }) => (
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={() => setDrilldownId(row.original.id)}
        >
          <Eye className="h-3.5 w-3.5" />
          下钻明细
        </Button>
      ),
    },
  ];

  const drillBalance = drilldownQuery.data?.balance ?? null;
  const drillBarcodes = drilldownQuery.data?.barcodes ?? [];
  const drillLocks = drilldownQuery.data?.locks ?? [];

  return (
    <div className="space-y-4">
      <PageHeader
        title="现存量查询"
        subtitle="实时查看各物料、仓库、库位与批号维度的在库、锁定、可用及在途数量，支持下钻条码与锁定明细。"
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无查询权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:balance:select</code> 权限，无法加载现存量数据。
          </AlertDescription>
        </Alert>
      ) : (
        <DataTable
          data={balancesQuery.data?.items ?? []}
          columns={columns}
          loading={balancesQuery.isLoading}
          page={page}
          pageSize={pageSize}
          total={balancesQuery.data?.total ?? 0}
          onPageChange={(nextPage, nextSize) => {
            setPage(nextPage);
            setPageSize(nextSize);
          }}
          emptyText="暂无符合条件的现存量记录"
          searchSlot={
            <div className="flex flex-wrap items-center gap-2">
              <div className="relative w-52">
                <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                <Input
                  aria-label="现存量关键字"
                  className="pl-8"
                  placeholder="物料编码 / 名称 / 批号..."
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
                  setDraft((d) => ({ ...d, warehouseId: v, locationId: '' }))
                }
                placeholder="全部仓库"
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.name} (${w.code})`,
                }))}
              />
              <SimpleSelect
                aria-label="筛选库位"
                className="w-36"
                allowClear
                clearLabel="全部库位"
                value={draft.locationId}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, locationId: v }))
                }
                placeholder="全部库位"
                options={filteredLocations.map((l) => ({
                  value: l.id,
                  label: `${l.code} ${l.name}`,
                }))}
              />
              <Input
                aria-label="筛选批号"
                className="w-36 font-mono"
                placeholder="批号精确/模糊..."
                value={draft.lotNo}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, lotNo: e.target.value }))
                }
                onKeyDown={(e) => {
                  if (e.key === 'Enter') handleSearch();
                }}
              />
              <Label className="flex items-center gap-1.5 text-xs cursor-pointer select-none px-1">
                <Checkbox
                  checked={draft.belowSafetyOnly}
                  onCheckedChange={(checked) =>
                    setDraft((d) => ({
                      ...d,
                      belowSafetyOnly: checked === true,
                    }))
                  }
                />
                仅看低于安全库存
              </Label>
              <Label className="flex items-center gap-1.5 text-xs cursor-pointer select-none px-1">
                <Checkbox
                  checked={draft.needsCheckOnly}
                  onCheckedChange={(checked) =>
                    setDraft((d) => ({
                      ...d,
                      needsCheckOnly: checked === true,
                    }))
                  }
                />
                仅看“待核”
              </Label>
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

      <Sheet
        open={Boolean(drilldownId)}
        onOpenChange={(open) => {
          if (!open) setDrilldownId(null);
        }}
      >
        <SheetContent className="w-full sm:max-w-3xl overflow-y-auto">
          <SheetHeader>
            <SheetTitle className="flex items-center gap-2">
              <Eye className="h-5 w-5 text-primary" />
              现存量下钻明细
            </SheetTitle>
            <SheetDescription>
              展示该库存维度关联的在库条码清单与有效锁定记录，支持一键跳转追溯或流水。
            </SheetDescription>
          </SheetHeader>

          {drilldownQuery.isLoading ? (
            <div className="space-y-3 py-4">
              <Skeleton className="h-24 w-full" />
              <Skeleton className="h-48 w-full" />
            </div>
          ) : drilldownQuery.error ? (
            <Alert variant="destructive" className="mt-4">
              <AlertTriangle className="h-4 w-4" />
              <AlertTitle>加载明细失败</AlertTitle>
              <AlertDescription>
                {drilldownQuery.error instanceof Error
                  ? drilldownQuery.error.message
                  : '请稍后重试'}
              </AlertDescription>
            </Alert>
          ) : drillBalance ? (
            <div className="mt-4 space-y-5">
              {drillBalance.needsCheck ? (
                <Alert variant="destructive">
                  <ShieldAlert className="h-4 w-4" />
                  <AlertTitle>账实/分层待核（可用量按 0 计算）</AlertTitle>
                  <AlertDescription>
                    该维度在一致性核对中被标为“待核”，出库分配时可用量按 0 处理，请核查差异并执行盘点调整。
                  </AlertDescription>
                </Alert>
              ) : null}

              {drillBalance.isBelowSafety ? (
                <Alert variant="warning">
                  <AlertTriangle className="h-4 w-4" />
                  <AlertTitle>低于安全库存预警</AlertTitle>
                  <AlertDescription>
                    当前在库 {formatQty(drillBalance.onHand)}，低于安全库存阈值{' '}
                    {formatQty(drillBalance.safetyStock)}。
                  </AlertDescription>
                </Alert>
              ) : null}

              <div className="rounded-lg border border-border bg-muted/25 p-4 space-y-3">
                <div className="flex flex-wrap items-start justify-between gap-2">
                  <div>
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono text-sm font-semibold">
                        {drillBalance.materialCode}
                      </span>
                      <span className="text-base font-semibold">
                        {drillBalance.materialName}
                      </span>
                    </div>
                    <div className="mt-1 text-xs text-muted-foreground">
                      仓位：{drillBalance.warehouseName || '-'} /{' '}
                      {drillBalance.locationCode ||
                        drillBalance.locationName ||
                        '-'}{' '}
                      · 批号：{drillBalance.lotNo || '无批号'}
                    </div>
                  </div>
                  <div className="flex flex-wrap items-center gap-2">
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      onClick={() => goLedger(drillBalance)}
                    >
                      <History className="h-3.5 w-3.5" />
                      查看流水
                    </Button>
                    <Button
                      type="button"
                      size="sm"
                      onClick={() =>
                        goTrace({
                          materialId: drillBalance.materialId,
                          lotNo: drillBalance.lotNo || undefined,
                        })
                      }
                    >
                      <GitBranch className="h-3.5 w-3.5" />
                      前往追溯
                    </Button>
                  </div>
                </div>

                <div className="grid grid-cols-2 gap-3 sm:grid-cols-4 pt-1">
                  <div className="rounded-md border border-border bg-background px-3 py-2">
                    <div className="text-xs text-muted-foreground">在库数量</div>
                    <div className="mt-0.5 text-lg font-semibold tabular-nums">
                      {formatQty(drillBalance.onHand)}
                    </div>
                  </div>
                  <div className="rounded-md border border-border bg-background px-3 py-2">
                    <div className="text-xs text-muted-foreground">锁定数量</div>
                    <div className="mt-0.5 text-lg font-semibold tabular-nums text-amber-600 dark:text-amber-400">
                      {formatQty(drillBalance.locked)}
                    </div>
                  </div>
                  <div className="rounded-md border border-border bg-background px-3 py-2">
                    <div className="text-xs text-muted-foreground">
                      {drillBalance.needsCheck ? '可用数量（待核冻结）' : '可用数量'}
                    </div>
                    <div
                      className={`mt-0.5 text-lg font-semibold tabular-nums ${
                        drillBalance.needsCheck
                          ? 'text-amber-600 dark:text-amber-400'
                          : 'text-emerald-600 dark:text-emerald-400'
                      }`}
                    >
                      {formatQty(drillBalance.needsCheck ? 0 : drillBalance.available)}
                    </div>
                  </div>
                  <div className="rounded-md border border-border bg-background px-3 py-2">
                    <div className="text-xs text-muted-foreground">在途数量</div>
                    <div className="mt-0.5 text-lg font-semibold tabular-nums text-sky-600 dark:text-sky-400">
                      {formatQty(drillBalance.inTransitQty)}
                    </div>
                  </div>
                </div>
              </div>

              <Tabs defaultValue="barcodes">
                <TabsList>
                  <TabsTrigger value="barcodes">
                    <Barcode className="mr-1.5 h-3.5 w-3.5" />
                    关联在库条码 ({drillBarcodes.length})
                  </TabsTrigger>
                  <TabsTrigger value="locks">
                    <Lock className="mr-1.5 h-3.5 w-3.5" />
                    有效锁定记录 ({drillLocks.length})
                  </TabsTrigger>
                </TabsList>

                <TabsContent value="barcodes" className="mt-3">
                  {drillBarcodes.length === 0 ? (
                    <div className="rounded-lg border border-dashed border-border py-8 text-center text-sm text-muted-foreground">
                      该库存维度下暂无关联在库条码（可能为品号管控物料或暂无条码）
                    </div>
                  ) : (
                    <div className="rounded-lg border border-border overflow-hidden">
                      <Table>
                        <TableHeader>
                          <TableRow>
                            <TableHead>条码号</TableHead>
                            <TableHead>类型</TableHead>
                            <TableHead>批号</TableHead>
                            <TableHead className="text-right">数量</TableHead>
                            <TableHead>状态</TableHead>
                            <TableHead>容器</TableHead>
                            <TableHead className="text-right">追溯</TableHead>
                          </TableRow>
                        </TableHeader>
                        <TableBody>
                          {drillBarcodes.map((bc) => (
                            <TableRow key={bc.id || bc.code}>
                              <TableCell className="font-mono text-xs font-medium">
                                {bc.code}
                              </TableCell>
                              <TableCell>
                                <Badge
                                  variant={
                                    BARCODE_KIND_META[bc.kind]?.variant ??
                                    'outline'
                                  }
                                >
                                  {BARCODE_KIND_META[bc.kind]?.label ?? bc.kind}
                                </Badge>
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {bc.lotNo || '-'}
                              </TableCell>
                              <TableCell className="text-right tabular-nums text-xs">
                                {formatQty(bc.qty)} {bc.uomName || ''}
                              </TableCell>
                              <TableCell>
                                <div className="flex flex-wrap gap-1">
                                  <Badge
                                    variant={
                                      BARCODE_FLOW_STATUS_META[bc.flowStatus]
                                        ?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_FLOW_STATUS_META[bc.flowStatus]
                                      ?.label ?? bc.flowStatus}
                                  </Badge>
                                  <Badge
                                    variant={
                                      BARCODE_QUALITY_STATUS_META[
                                        bc.qualityStatus
                                      ]?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_QUALITY_STATUS_META[
                                      bc.qualityStatus
                                    ]?.label ?? bc.qualityStatus}
                                  </Badge>
                                </div>
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {bc.containerCode || '-'}
                              </TableCell>
                              <TableCell className="text-right">
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="ghost"
                                  onClick={() =>
                                    goTrace({ barcodeCode: bc.code })
                                  }
                                >
                                  去追溯
                                  <ArrowRight className="h-3.5 w-3.5" />
                                </Button>
                              </TableCell>
                            </TableRow>
                          ))}
                        </TableBody>
                      </Table>
                    </div>
                  )}
                </TabsContent>

                <TabsContent value="locks" className="mt-3">
                  {drillLocks.length === 0 ? (
                    <div className="rounded-lg border border-dashed border-border py-8 text-center text-sm text-muted-foreground">
                      当前维度暂无有效锁定记录
                    </div>
                  ) : (
                    <div className="rounded-lg border border-border overflow-hidden">
                      <Table>
                        <TableHeader>
                          <TableRow>
                            <TableHead>锁定原因</TableHead>
                            <TableHead className="text-right">锁定</TableHead>
                            <TableHead className="text-right">已释</TableHead>
                            <TableHead className="text-right">剩余</TableHead>
                            <TableHead>状态</TableHead>
                            <TableHead>来源单号</TableHead>
                            <TableHead>加锁时间</TableHead>
                          </TableRow>
                        </TableHeader>
                        <TableBody>
                          {drillLocks.map((lk) => {
                            const reasonMeta =
                              INVENTORY_LOCK_REASON_META[lk.reason];
                            const statusMeta =
                              INVENTORY_LOCK_STATUS_META[lk.status];
                            return (
                              <TableRow key={lk.id}>
                                <TableCell className="text-xs">
                                  <div className="flex flex-col gap-0.5">
                                    <Badge
                                      variant={reasonMeta?.variant ?? 'outline'}
                                    >
                                      {reasonMeta?.label ?? lk.reason}
                                    </Badge>
                                    {lk.detailReason ? (
                                      <span className="text-muted-foreground">
                                        {lk.detailReason}
                                      </span>
                                    ) : null}
                                  </div>
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(lk.qty)}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(lk.releasedQty)}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs font-semibold">
                                  {formatQty(lk.remainingQty)}
                                </TableCell>
                                <TableCell>
                                  <Badge
                                    variant={statusMeta?.variant ?? 'outline'}
                                  >
                                    {statusMeta?.label ?? lk.status}
                                  </Badge>
                                </TableCell>
                                <TableCell className="font-mono text-xs">
                                  {lk.sourceNo || '-'}
                                </TableCell>
                                <TableCell className="text-xs text-muted-foreground">
                                  {formatDateTime(lk.lockedAt)}
                                </TableCell>
                              </TableRow>
                            );
                          })}
                        </TableBody>
                      </Table>
                    </div>
                  )}
                </TabsContent>
              </Tabs>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}
