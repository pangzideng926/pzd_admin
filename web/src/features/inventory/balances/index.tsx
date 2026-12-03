import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle,
  AlertTriangle,
  ArrowRight,
  Barcode,
  BookmarkCheck,
  Clock,
  Eye,
  GitBranch,
  History,
  Loader2,
  Lock,
  RotateCcw,
  Search,
  ShieldAlert,
  Unlock,
} from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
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
import { Textarea } from '@/components/ui/textarea';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_QUALITY_STATUS_META,
  MATERIAL_CONTROL_TYPE_META,
} from '@/features/barcode/utils';
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type {
  InvBalanceDto,
  InvBalanceQuery,
  InvReservationDto,
  InvReservationQuery,
} from '../types';
import {
  INVENTORY_LOCK_REASON_META,
  INVENTORY_LOCK_STATUS_META,
  INVENTORY_PERMISSIONS,
  INVENTORY_RESERVATION_STATUS_META,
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

interface ReservationFilterDraft {
  keyword: string;
  materialId: string;
  warehouseId: string;
  status: string;
}

const EMPTY_RESERVATION_FILTER: ReservationFilterDraft = {
  keyword: '',
  materialId: '',
  warehouseId: '',
  status: '',
};

export default function InventoryBalancesPage() {
  const auth = useAuth();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.BalanceSelect);
  const canUpdate = auth.hasPermission(INVENTORY_PERMISSIONS.LockUpdate);

  const [activeTab, setActiveTab] = useState<'balances' | 'reservations'>('balances');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<BalanceFilterDraft>(() =>
    parseBalanceFilterFromSearchParams(searchParams),
  );
  const [applied, setApplied] = useState<BalanceFilterDraft>(() =>
    parseBalanceFilterFromSearchParams(searchParams),
  );
  const [drilldownId, setDrilldownId] = useState<string | null>(null);

  const [resPage, setResPage] = useState(1);
  const [resPageSize, setResPageSize] = useState(10);
  const [resDraft, setResDraft] = useState<ReservationFilterDraft>(
    EMPTY_RESERVATION_FILTER,
  );
  const [resApplied, setResApplied] = useState<ReservationFilterDraft>(
    EMPTY_RESERVATION_FILTER,
  );
  const [releaseTarget, setReleaseTarget] = useState<InvReservationDto | null>(null);
  const [releaseQty, setReleaseQty] = useState('');
  const [releaseRemark, setReleaseRemark] = useState('');
  const [releaseError, setReleaseError] = useState<string | null>(null);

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

  const resQueryParams = useMemo<InvReservationQuery>(
    () => ({
      page: resPage,
      pageSize: resPageSize,
      ...(resApplied.keyword.trim()
        ? { keyword: resApplied.keyword.trim() }
        : {}),
      ...(resApplied.materialId ? { materialId: resApplied.materialId } : {}),
      ...(resApplied.warehouseId
        ? { warehouseId: resApplied.warehouseId }
        : {}),
      ...(resApplied.status ? { status: resApplied.status } : {}),
    }),
    [resPage, resPageSize, resApplied],
  );

  const reservationsQuery = useQuery({
    queryKey: ['inv-reservations', resQueryParams],
    queryFn: () => inventoryApi.listReservations(resQueryParams),
    enabled: canSelect && activeTab === 'reservations',
  });

  const releaseMutation = useMutation({
    mutationFn: async () => {
      if (!releaseTarget) throw new Error('未选择预留记录');
      const parsedQty = Number(releaseQty);
      if (!Number.isFinite(parsedQty) || parsedQty <= 0) {
        throw new Error('释放数量必须大于 0');
      }
      if (parsedQty > releaseTarget.remainingQty) {
        throw new Error(
          `释放数量不能超过当前剩余预留 (${formatQty(releaseTarget.remainingQty)})`,
        );
      }
      return inventoryApi.releaseReservation(releaseTarget.id, {
        qty: parsedQty,
        remark: releaseRemark.trim() || undefined,
      });
    },
    onSuccess: () => {
      toast.success('已完成库存预留释放');
      setReleaseTarget(null);
      queryClient.invalidateQueries({ queryKey: ['inv-reservations'] });
      queryClient.invalidateQueries({ queryKey: ['inv-balances'] });
    },
    onError: (err) => {
      setReleaseError(err instanceof Error ? err.message : '释放预留失败');
    },
  });

  const expireMutation = useMutation({
    mutationFn: () => inventoryApi.expireReservations(),
    onSuccess: (res) => {
      toast.success(`已清理 ${res.expiredCount} 条过期预留`);
      queryClient.invalidateQueries({ queryKey: ['inv-reservations'] });
      queryClient.invalidateQueries({ queryKey: ['inv-balances'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '清理过期预留失败');
    },
  });

  const openReleaseDialog = (res: InvReservationDto) => {
    setReleaseTarget(res);
    setReleaseQty(String(res.remainingQty));
    setReleaseRemark('');
    setReleaseError(null);
  };

  const handleReleaseSubmit = (e: FormEvent) => {
    e.preventDefault();
    setReleaseError(null);
    releaseMutation.mutate();
  };

  const handleResSearch = () => {
    setResPage(1);
    setResApplied(resDraft);
  };

  const handleResReset = () => {
    setResPage(1);
    setResDraft(EMPTY_RESERVATION_FILTER);
    setResApplied(EMPTY_RESERVATION_FILTER);
  };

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
      accessorKey: 'reserved',
      header: '预留',
      cell: ({ row }) => {
        const reserved = row.original.reserved ?? 0;
        return (
          <span
            className={`tabular-nums ${
              reserved > 0
                ? 'font-medium text-indigo-600 dark:text-indigo-400'
                : 'text-muted-foreground'
            }`}
          >
            {formatQty(reserved)}
          </span>
        );
      },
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

  const reservationColumns: ColumnDef<InvReservationDto>[] = [
    {
      id: 'material',
      header: '物料 / 批号',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-medium">
            <span className="font-mono">{row.original.materialCode || '-'}</span>{' '}
            {row.original.materialName || ''}
          </div>
          <div className="font-mono text-muted-foreground">
            批号：{row.original.lotNo || '-'}
          </div>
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
      id: 'qtySummary',
      header: '预留 / 已耗 / 已释 / 剩余',
      cell: ({ row }) => {
        const r = row.original;
        return (
          <div className="text-xs tabular-nums space-y-0.5">
            <div>总预留：{formatQty(r.reservedQty)}</div>
            <div className="text-muted-foreground">
              已消耗：{formatQty(r.consumedQty)} · 已释放：{formatQty(r.releasedQty)}
            </div>
            <div className="font-semibold text-indigo-600 dark:text-indigo-400">
              剩余：{formatQty(r.remainingQty)}
            </div>
          </div>
        );
      },
    },
    {
      accessorKey: 'status',
      header: '状态',
      cell: ({ row }) => {
        const meta = INVENTORY_RESERVATION_STATUS_META[row.original.status];
        return (
          <Badge variant={meta?.variant ?? 'outline'}>
            {meta?.label ?? row.original.status}
          </Badge>
        );
      },
    },
    {
      id: 'source',
      header: '来源单据',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono">{row.original.sourceNo || `#${row.original.sourceId}`}</div>
          <div className="text-muted-foreground">{row.original.sourcePage}</div>
        </div>
      ),
    },
    {
      id: 'time',
      header: '预留 / 过期时间',
      cell: ({ row }) => (
        <div className="text-xs text-muted-foreground space-y-0.5">
          <div>
            留：{row.original.reservedByName || '-'} ·{' '}
            {formatDateTime(row.original.reservedAt)}
          </div>
          {row.original.expiresAt ? (
            <div>止：{formatDateTime(row.original.expiresAt)}</div>
          ) : null}
        </div>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      cell: ({ row }) => {
        const r = row.original;
        const canRelease =
          canUpdate && r.status === 'active' && r.remainingQty > 0;
        return canRelease ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => openReleaseDialog(r)}
          >
            <Unlock className="h-3.5 w-3.5" />
            释放预留
          </Button>
        ) : (
          <span className="text-xs text-muted-foreground">-</span>
        );
      },
    },
  ];

  const drillBalance = drilldownQuery.data?.balance ?? null;
  const drillBarcodes = drilldownQuery.data?.barcodes ?? [];
  const drillLocks = drilldownQuery.data?.locks ?? [];
  const drillReservations = drilldownQuery.data?.reservations ?? [];

  return (
    <div className="space-y-4">
      <PageHeader
        title="现存量查询"
        subtitle="实时查看各物料、仓库、库位与批号维度的在库、锁定、预留、可用及在途数量，支持下钻明细与预留管理。"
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
        <Tabs
          value={activeTab}
          onValueChange={(val) =>
            setActiveTab(val === 'reservations' ? 'reservations' : 'balances')
          }
        >
          <TabsList>
            <TabsTrigger value="balances">现存量列表</TabsTrigger>
            <TabsTrigger value="reservations">
              <BookmarkCheck className="mr-1.5 h-3.5 w-3.5" />
              库存预留管理
            </TabsTrigger>
          </TabsList>

          <TabsContent value="balances" className="mt-4">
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
          </TabsContent>

          <TabsContent value="reservations" className="mt-4 space-y-3">
            <DataTable
              data={reservationsQuery.data?.items ?? []}
              columns={reservationColumns}
              loading={reservationsQuery.isLoading}
              page={resPage}
              pageSize={resPageSize}
              total={reservationsQuery.data?.total ?? 0}
              onPageChange={(nextPage, nextSize) => {
                setResPage(nextPage);
                setResPageSize(nextSize);
              }}
              emptyText="暂无符合条件的库存预留记录"
              searchSlot={
                <div className="flex flex-wrap items-center gap-2">
                  <div className="relative w-48">
                    <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      aria-label="预留记录关键字"
                      className="pl-8"
                      placeholder="来源单号 / 批号 / 备注..."
                      value={resDraft.keyword}
                      onChange={(e) =>
                        setResDraft((d) => ({ ...d, keyword: e.target.value }))
                      }
                      onKeyDown={(e) => {
                        if (e.key === 'Enter') handleResSearch();
                      }}
                    />
                  </div>
                  <SimpleSelect
                    aria-label="预留筛选物料"
                    className="w-44"
                    allowClear
                    clearLabel="全部物料"
                    value={resDraft.materialId}
                    onValueChange={(v) =>
                      setResDraft((d) => ({ ...d, materialId: v }))
                    }
                    placeholder="全部物料"
                    options={(materialsQuery.data ?? []).map((m) => ({
                      value: m.id,
                      label: `${m.code} ${m.name}`,
                    }))}
                  />
                  <SimpleSelect
                    aria-label="预留筛选仓库"
                    className="w-36"
                    allowClear
                    clearLabel="全部仓库"
                    value={resDraft.warehouseId}
                    onValueChange={(v) =>
                      setResDraft((d) => ({ ...d, warehouseId: v }))
                    }
                    placeholder="全部仓库"
                    options={(warehousesQuery.data ?? []).map((w) => ({
                      value: w.id,
                      label: `${w.name} (${w.code})`,
                    }))}
                  />
                  <SimpleSelect
                    aria-label="预留筛选状态"
                    className="w-32"
                    allowClear
                    clearLabel="全部状态"
                    value={resDraft.status}
                    onValueChange={(v) =>
                      setResDraft((d) => ({ ...d, status: v }))
                    }
                    placeholder="全部状态"
                    options={[
                      { value: 'active', label: '生效中' },
                      { value: 'consumed', label: '已消耗' },
                      { value: 'released', label: '已释放' },
                      { value: 'expired', label: '已过期' },
                    ]}
                  />
                  <Button type="button" size="sm" onClick={handleResSearch}>
                    <Search className="h-3.5 w-3.5" />
                    查询
                  </Button>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={handleResReset}
                  >
                    <RotateCcw className="h-3.5 w-3.5" />
                    重置
                  </Button>
                  {canUpdate ? (
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      disabled={expireMutation.isPending}
                      onClick={() => expireMutation.mutate()}
                    >
                      {expireMutation.isPending ? (
                        <Loader2 className="h-3.5 w-3.5 animate-spin" />
                      ) : (
                        <Clock className="h-3.5 w-3.5" />
                      )}
                      清理过期预留
                    </Button>
                  ) : null}
                </div>
              }
            />
          </TabsContent>
        </Tabs>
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

                <div className="grid grid-cols-2 gap-3 sm:grid-cols-5 pt-1">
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
                    <div className="text-xs text-muted-foreground">预留数量</div>
                    <div className="mt-0.5 text-lg font-semibold tabular-nums text-indigo-600 dark:text-indigo-400">
                      {formatQty(drillBalance.reserved ?? 0)}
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
                  <TabsTrigger value="reservations">
                    <BookmarkCheck className="mr-1.5 h-3.5 w-3.5" />
                    预留记录 ({drillReservations.length})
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

                <TabsContent value="reservations" className="mt-3">
                  {drillReservations.length === 0 ? (
                    <div className="rounded-lg border border-dashed border-border py-8 text-center text-sm text-muted-foreground">
                      当前维度暂无库存预留记录
                    </div>
                  ) : (
                    <div className="rounded-lg border border-border overflow-hidden">
                      <Table>
                        <TableHeader>
                          <TableRow>
                            <TableHead>来源单据</TableHead>
                            <TableHead className="text-right">预留</TableHead>
                            <TableHead className="text-right">已耗</TableHead>
                            <TableHead className="text-right">已释</TableHead>
                            <TableHead className="text-right">剩余</TableHead>
                            <TableHead>状态</TableHead>
                            <TableHead>预留时间</TableHead>
                          </TableRow>
                        </TableHeader>
                        <TableBody>
                          {drillReservations.map((res) => {
                            const statusMeta =
                              INVENTORY_RESERVATION_STATUS_META[res.status];
                            return (
                              <TableRow key={res.id}>
                                <TableCell className="text-xs">
                                  <div className="font-mono">
                                    {res.sourceNo || `#${res.sourceId}`}
                                  </div>
                                  <div className="text-muted-foreground">
                                    {res.sourcePage}
                                  </div>
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(res.reservedQty)}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(res.consumedQty)}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(res.releasedQty)}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs font-semibold">
                                  {formatQty(res.remainingQty)}
                                </TableCell>
                                <TableCell>
                                  <Badge
                                    variant={statusMeta?.variant ?? 'outline'}
                                  >
                                    {statusMeta?.label ?? res.status}
                                  </Badge>
                                </TableCell>
                                <TableCell className="text-xs text-muted-foreground">
                                  {formatDateTime(res.reservedAt)}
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

      <Dialog
        open={Boolean(releaseTarget)}
        onOpenChange={(open) => {
          if (!open) setReleaseTarget(null);
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <Unlock className="h-5 w-5 text-primary" />
              手动释放库存预留
            </DialogTitle>
            <DialogDescription>
              释放指定预留数量回可用库存，可部分释放或全部释放。
            </DialogDescription>
          </DialogHeader>

          {releaseTarget ? (
            <form onSubmit={handleReleaseSubmit} noValidate className="space-y-4">
              {releaseError ? (
                <Alert variant="destructive" data-testid="release-res-error">
                  <AlertCircle className="h-4 w-4" />
                  <AlertDescription>{releaseError}</AlertDescription>
                </Alert>
              ) : null}

              <div className="rounded-md border border-border bg-muted/30 p-3 text-xs space-y-1">
                <div className="font-medium">
                  {releaseTarget.materialCode} {releaseTarget.materialName}
                </div>
                <div className="text-muted-foreground">
                  仓位：{releaseTarget.warehouseName || '-'} /{' '}
                  {releaseTarget.locationCode || '-'} · 批号：
                  {releaseTarget.lotNo || '-'}
                </div>
                <div>
                  当前剩余预留：
                  <strong className="text-indigo-600 dark:text-indigo-400 tabular-nums">
                    {formatQty(releaseTarget.remainingQty)}
                  </strong>
                </div>
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="release-res-qty">释放数量 *</Label>
                <Input
                  id="release-res-qty"
                  type="number"
                  step="any"
                  min="0"
                  max={releaseTarget.remainingQty}
                  value={releaseQty}
                  onChange={(e) => setReleaseQty(e.target.value)}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="release-res-remark">释放原因（选填）</Label>
                <Textarea
                  id="release-res-remark"
                  rows={3}
                  placeholder="请输入手动释放预留原因"
                  value={releaseRemark}
                  onChange={(e) => setReleaseRemark(e.target.value)}
                />
              </div>

              <DialogFooter>
                <Button
                  type="button"
                  variant="outline"
                  onClick={() => setReleaseTarget(null)}
                >
                  取消
                </Button>
                <Button type="submit" disabled={releaseMutation.isPending}>
                  {releaseMutation.isPending ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <Unlock className="h-4 w-4" />
                  )}
                  确认释放
                </Button>
              </DialogFooter>
            </form>
          ) : null}
        </DialogContent>
      </Dialog>
    </div>
  );
}
