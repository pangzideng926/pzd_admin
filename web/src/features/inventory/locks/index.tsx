import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle,
  AlertTriangle,
  Loader2,
  Lock,
  Plus,
  RotateCcw,
  Search,
  Unlock,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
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
import { Textarea } from '@/components/ui/textarea';
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type { InvLockDto, InvLockQuery } from '../types';
import {
  INVENTORY_LOCK_REASON_META,
  INVENTORY_LOCK_STATUS_META,
  INVENTORY_PERMISSIONS,
  createIdempotencyKey,
  formatDateTime,
  formatQty,
} from '../utils';

interface LockFilterDraft {
  keyword: string;
  materialId: string;
  warehouseId: string;
  status: string;
  reason: string;
}

const EMPTY_FILTER: LockFilterDraft = {
  keyword: '',
  materialId: '',
  warehouseId: '',
  status: '',
  reason: '',
};

export default function InventoryLocksPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.LockSelect);
  const canUpdate = auth.hasPermission(INVENTORY_PERMISSIONS.LockUpdate);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<LockFilterDraft>(EMPTY_FILTER);
  const [applied, setApplied] = useState<LockFilterDraft>(EMPTY_FILTER);

  // Create Lock dialog state
  const [createOpen, setCreateOpen] = useState(false);
  const [createMaterialId, setCreateMaterialId] = useState('');
  const [createWarehouseId, setCreateWarehouseId] = useState('');
  const [createLocationId, setCreateLocationId] = useState('');
  const [createLotNo, setCreateLotNo] = useState('');
  const [createQty, setCreateQty] = useState('');
  const [createReason, setCreateReason] = useState('admin_freeze');
  const [createDetailReason, setCreateDetailReason] = useState('');
  const [lockIdempotencyKey, setLockIdempotencyKey] = useState(() =>
    createIdempotencyKey('invlock'),
  );
  const [createError, setCreateError] = useState<string | null>(null);

  // Unlock dialog state
  const [unlockTarget, setUnlockTarget] = useState<InvLockDto | null>(null);
  const [unlockQty, setUnlockQty] = useState('');
  const [unlockReason, setUnlockReason] = useState('');
  const [unlockIdempotencyKey, setUnlockIdempotencyKey] = useState(() =>
    createIdempotencyKey('invunlock'),
  );
  const [unlockError, setUnlockError] = useState<string | null>(null);

  const materialsQuery = useQuery({
    queryKey: ['inv-lock-materials'],
    queryFn: () => inventoryMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const warehousesQuery = useQuery({
    queryKey: ['inv-lock-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const locationsQuery = useQuery({
    queryKey: ['inv-lock-locations'],
    queryFn: () => inventoryMasterDataApi.listLocations(),
    enabled: canSelect,
  });

  const createLocations = useMemo(() => {
    const all = locationsQuery.data ?? [];
    if (!createWarehouseId) return [];
    return all.filter((l) => l.warehouseId === createWarehouseId);
  }, [locationsQuery.data, createWarehouseId]);

  const queryParams = useMemo<InvLockQuery>(
    () => ({
      page,
      pageSize,
      ...(applied.keyword.trim() ? { keyword: applied.keyword.trim() } : {}),
      ...(applied.materialId ? { materialId: applied.materialId } : {}),
      ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      ...(applied.status ? { status: applied.status } : {}),
      ...(applied.reason ? { reason: applied.reason } : {}),
    }),
    [page, pageSize, applied],
  );

  const locksQuery = useQuery({
    queryKey: ['inv-locks', queryParams],
    queryFn: () => inventoryApi.listLocks(queryParams),
    enabled: canSelect,
  });

  const createLockMutation = useMutation({
    mutationFn: async () => {
      if (!createMaterialId) throw new Error('请选择物料');
      if (!createWarehouseId) throw new Error('请选择仓库');
      if (!createLocationId) throw new Error('请选择库位');
      const parsedQty = Number(createQty);
      if (!Number.isFinite(parsedQty) || parsedQty <= 0) {
        throw new Error('锁定数量必须大于 0');
      }
      if (!createReason) throw new Error('请选择锁定原因');
      if (!createDetailReason.trim()) {
        throw new Error('请填写锁定原因说明');
      }
      return inventoryApi.createLock({
        materialId: createMaterialId,
        warehouseId: createWarehouseId,
        locationId: createLocationId,
        lotNo: createLotNo.trim() || undefined,
        qty: parsedQty,
        reason: createReason,
        detailReason: createDetailReason.trim(),
        idempotencyKey: lockIdempotencyKey,
      });
    },
    onSuccess: () => {
      toast.success('已完成库存手动加锁');
      setCreateOpen(false);
      queryClient.invalidateQueries({ queryKey: ['inv-locks'] });
      queryClient.invalidateQueries({ queryKey: ['inv-balances'] });
    },
    onError: (err) => {
      setCreateError(err instanceof Error ? err.message : '手动加锁失败');
    },
  });

  const unlockMutation = useMutation({
    mutationFn: async () => {
      if (!unlockTarget) throw new Error('未选择锁定记录');
      const parsedQty = Number(unlockQty);
      if (!Number.isFinite(parsedQty) || parsedQty <= 0) {
        throw new Error('释放数量必须大于 0');
      }
      if (parsedQty > unlockTarget.remainingQty) {
        throw new Error(
          `释放数量不能超过当前剩余锁定数量 (${formatQty(unlockTarget.remainingQty)})`,
        );
      }
      if (!unlockReason.trim()) {
        throw new Error('请填写解锁原因');
      }
      return inventoryApi.unlock(unlockTarget.id, {
        qty: parsedQty,
        reason: unlockReason.trim(),
        idempotencyKey: unlockIdempotencyKey,
      });
    },
    onSuccess: () => {
      toast.success('已完成库存解锁释放');
      setUnlockTarget(null);
      queryClient.invalidateQueries({ queryKey: ['inv-locks'] });
      queryClient.invalidateQueries({ queryKey: ['inv-balances'] });
    },
    onError: (err) => {
      setUnlockError(err instanceof Error ? err.message : '解锁失败');
    },
  });

  const openCreateDialog = () => {
    setCreateMaterialId('');
    setCreateWarehouseId('');
    setCreateLocationId('');
    setCreateLotNo('');
    setCreateQty('');
    setCreateReason('admin_freeze');
    setCreateDetailReason('');
    setCreateError(null);
    setLockIdempotencyKey(createIdempotencyKey('invlock'));
    setCreateOpen(true);
  };

  const openUnlockDialog = (lock: InvLockDto) => {
    setUnlockTarget(lock);
    setUnlockQty(String(lock.remainingQty));
    setUnlockReason('');
    setUnlockError(null);
    setUnlockIdempotencyKey(createIdempotencyKey('invunlock'));
  };

  const handleCreateSubmit = (e: FormEvent) => {
    e.preventDefault();
    setCreateError(null);
    createLockMutation.mutate();
  };

  const handleUnlockSubmit = (e: FormEvent) => {
    e.preventDefault();
    setUnlockError(null);
    unlockMutation.mutate();
  };

  const handleSearch = () => {
    setPage(1);
    setApplied(draft);
  };

  const handleReset = () => {
    setPage(1);
    setDraft(EMPTY_FILTER);
    setApplied(EMPTY_FILTER);
  };

  const columns: ColumnDef<InvLockDto>[] = [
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
            {row.original.locationCode || row.original.locationName || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'qtySummary',
      header: '锁定 / 已释 / 剩余',
      cell: ({ row }) => {
        const lk = row.original;
        return (
          <div className="text-xs tabular-nums space-y-0.5">
            <div>总锁定：{formatQty(lk.qty)}</div>
            <div className="text-muted-foreground">
              已释放：{formatQty(lk.releasedQty)}
            </div>
            <div className="font-semibold text-amber-600 dark:text-amber-400">
              剩余：{formatQty(lk.remainingQty)}
            </div>
          </div>
        );
      },
    },
    {
      id: 'reason',
      header: '锁定原因',
      cell: ({ row }) => {
        const lk = row.original;
        const meta = INVENTORY_LOCK_REASON_META[lk.reason];
        return (
          <div className="space-y-1 text-xs">
            <Badge variant={meta?.variant ?? 'outline'}>
              {meta?.label ?? lk.reason}
            </Badge>
            {lk.detailReason ? (
              <div className="max-w-52 text-muted-foreground">
                {lk.detailReason}
              </div>
            ) : null}
          </div>
        );
      },
    },
    {
      accessorKey: 'status',
      header: '状态',
      cell: ({ row }) => {
        const meta = INVENTORY_LOCK_STATUS_META[row.original.status];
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
          <div className="font-mono">{row.original.sourceNo || '手动加锁'}</div>
          {row.original.sourcePage ? (
            <div className="text-muted-foreground">{row.original.sourcePage}</div>
          ) : null}
        </div>
      ),
    },
    {
      id: 'lockActor',
      header: '加锁 / 解锁记录',
      cell: ({ row }) => (
        <div className="text-xs text-muted-foreground space-y-0.5">
          <div>
            加：{row.original.lockedByName || '-'} ·{' '}
            {formatDateTime(row.original.lockedAt)}
          </div>
          {row.original.releasedAt ? (
            <div>
              解：{row.original.releasedByName || '-'} ·{' '}
              {formatDateTime(row.original.releasedAt)}
            </div>
          ) : null}
        </div>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      cell: ({ row }) => {
        const lk = row.original;
        const canRelease =
          canUpdate && lk.status !== 'released' && lk.remainingQty > 0;
        return canRelease ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => openUnlockDialog(lk)}
          >
            <Unlock className="h-3.5 w-3.5" />
            解锁
          </Button>
        ) : (
          <span className="text-xs text-muted-foreground">-</span>
        );
      },
    },
  ];

  return (
    <div className="space-y-4">
      <PageHeader
        title="库存锁定管理"
        subtitle="管理质量待检锁、不合格锁与管理冻结锁，支持在权限受控下进行手动加锁与分批解锁释放。"
        actions={
          canUpdate ? (
            <Button type="button" onClick={openCreateDialog}>
              <Plus className="h-4 w-4" />
              手动加锁
            </Button>
          ) : null
        }
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无查询权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:lock:select</code> 权限，无法查看锁定记录。
          </AlertDescription>
        </Alert>
      ) : (
        <DataTable
          data={locksQuery.data?.items ?? []}
          columns={columns}
          loading={locksQuery.isLoading}
          page={page}
          pageSize={pageSize}
          total={locksQuery.data?.total ?? 0}
          onPageChange={(nextPage, nextSize) => {
            setPage(nextPage);
            setPageSize(nextSize);
          }}
          emptyText="暂无符合条件的锁定记录"
          searchSlot={
            <div className="flex flex-wrap items-center gap-2">
              <div className="relative w-48">
                <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
                <Input
                  aria-label="锁定记录关键字"
                  className="pl-8"
                  placeholder="单号 / 批号 / 原因..."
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
              <SimpleSelect
                aria-label="筛选锁定状态"
                className="w-32"
                allowClear
                clearLabel="全部状态"
                value={draft.status}
                onValueChange={(v) => setDraft((d) => ({ ...d, status: v }))}
                placeholder="全部状态"
                options={[
                  { value: 'active', label: '生效中' },
                  { value: 'partial', label: '部分释放' },
                  { value: 'released', label: '已释放' },
                ]}
              />
              <SimpleSelect
                aria-label="筛选锁定原因"
                className="w-36"
                allowClear
                clearLabel="全部原因"
                value={draft.reason}
                onValueChange={(v) => setDraft((d) => ({ ...d, reason: v }))}
                placeholder="全部原因"
                options={Object.entries(INVENTORY_LOCK_REASON_META).map(
                  ([key, meta]) => ({
                    value: key,
                    label: meta.label,
                  }),
                )}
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

      {/* 手动加锁弹窗 */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <Lock className="h-5 w-5 text-primary" />
              手动加锁
            </DialogTitle>
            <DialogDescription>
              通过过账内核冻结指定维度库存数量，加锁后该部分数量将从可用量中扣减。
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleCreateSubmit} noValidate className="space-y-4">
            {createError ? (
              <Alert variant="destructive" data-testid="create-lock-error">
                <AlertCircle className="h-4 w-4" />
                <AlertDescription>{createError}</AlertDescription>
              </Alert>
            ) : null}

            <div className="space-y-1.5">
              <Label htmlFor="lock-material">物料 *</Label>
              <SimpleSelect
                id="lock-material"
                aria-label="加锁物料"
                value={createMaterialId}
                onValueChange={setCreateMaterialId}
                placeholder="请选择物料"
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} ${m.name}`,
                }))}
              />
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="lock-warehouse">仓库 *</Label>
                <SimpleSelect
                  id="lock-warehouse"
                  aria-label="加锁仓库"
                  value={createWarehouseId}
                  onValueChange={(v) => {
                    setCreateWarehouseId(v);
                    setCreateLocationId('');
                  }}
                  placeholder="请选择仓库"
                  options={(warehousesQuery.data ?? []).map((w) => ({
                    value: w.id,
                    label: `${w.name} (${w.code})`,
                  }))}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="lock-location">库位 *</Label>
                <SimpleSelect
                  id="lock-location"
                  aria-label="加锁库位"
                  disabled={!createWarehouseId}
                  value={createLocationId}
                  onValueChange={setCreateLocationId}
                  placeholder={
                    createWarehouseId ? '请选择库位' : '请先选择仓库'
                  }
                  options={createLocations.map((l) => ({
                    value: l.id,
                    label: `${l.code} ${l.name}`,
                  }))}
                />
              </div>
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="lock-lot">批号（选填）</Label>
                <Input
                  id="lock-lot"
                  placeholder="批号管控物料必填"
                  value={createLotNo}
                  onChange={(e) => setCreateLotNo(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="lock-qty">锁定数量 *</Label>
                <Input
                  id="lock-qty"
                  type="number"
                  step="any"
                  min="0"
                  placeholder="输入大于 0 的数量"
                  value={createQty}
                  onChange={(e) => setCreateQty(e.target.value)}
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="lock-reason">锁定原因 *</Label>
              <SimpleSelect
                id="lock-reason"
                aria-label="选择锁定原因"
                value={createReason}
                onValueChange={setCreateReason}
                options={Object.entries(INVENTORY_LOCK_REASON_META).map(
                  ([key, meta]) => ({
                    value: key,
                    label: meta.label,
                  }),
                )}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="lock-detail-reason">原因备注 *</Label>
              <Textarea
                id="lock-detail-reason"
                rows={3}
                placeholder="请输入加锁原因或质量复核说明"
                value={createDetailReason}
                onChange={(e) => setCreateDetailReason(e.target.value)}
              />
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setCreateOpen(false)}
              >
                取消
              </Button>
              <Button type="submit" disabled={createLockMutation.isPending}>
                {createLockMutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Lock className="h-4 w-4" />
                )}
                确认加锁
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* 解锁释放弹窗 */}
      <Dialog
        open={Boolean(unlockTarget)}
        onOpenChange={(open) => {
          if (!open) setUnlockTarget(null);
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <Unlock className="h-5 w-5 text-primary" />
              解锁库存
            </DialogTitle>
            <DialogDescription>
              释放指定锁定数量为可用库存，可分批部分解锁或一次全部释放。
            </DialogDescription>
          </DialogHeader>

          {unlockTarget ? (
            <form onSubmit={handleUnlockSubmit} noValidate className="space-y-4">
              {unlockError ? (
                <Alert variant="destructive" data-testid="unlock-lock-error">
                  <AlertCircle className="h-4 w-4" />
                  <AlertDescription>{unlockError}</AlertDescription>
                </Alert>
              ) : null}

              <div className="rounded-md border border-border bg-muted/30 p-3 text-xs space-y-1">
                <div className="font-medium">
                  {unlockTarget.materialCode} {unlockTarget.materialName}
                </div>
                <div className="text-muted-foreground">
                  仓位：{unlockTarget.warehouseName || '-'} /{' '}
                  {unlockTarget.locationCode || '-'} · 批号：
                  {unlockTarget.lotNo || '-'}
                </div>
                <div>
                  当前剩余锁定：
                  <strong className="text-amber-600 dark:text-amber-400 tabular-nums">
                    {formatQty(unlockTarget.remainingQty)}
                  </strong>
                </div>
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="unlock-qty">释放数量 *</Label>
                <Input
                  id="unlock-qty"
                  type="number"
                  step="any"
                  min="0"
                  max={unlockTarget.remainingQty}
                  value={unlockQty}
                  onChange={(e) => setUnlockQty(e.target.value)}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="unlock-reason">解锁原因 *</Label>
                <Textarea
                  id="unlock-reason"
                  rows={3}
                  placeholder="请输入解锁释放原因"
                  value={unlockReason}
                  onChange={(e) => setUnlockReason(e.target.value)}
                />
              </div>

              <DialogFooter>
                <Button
                  type="button"
                  variant="outline"
                  onClick={() => setUnlockTarget(null)}
                >
                  取消
                </Button>
                <Button type="submit" disabled={unlockMutation.isPending}>
                  {unlockMutation.isPending ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <Unlock className="h-4 w-4" />
                  )}
                  确认解锁
                </Button>
              </DialogFooter>
            </form>
          ) : null}
        </DialogContent>
      </Dialog>
    </div>
  );
}
