import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Eye,
  Layers,
  Play,
  Plus,
  RotateCcw,
  Scissors,
  Search,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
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
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { inventoryMasterDataApi } from '@/features/inventory/api';
import { formatDateTime, formatQty } from '@/features/inventory/utils';
import { pickingApi, wavesApi } from './api';
import {
  PICKING_PERMISSIONS,
  type WaveGroupBy,
  type WavePickStrategy,
  type WaveSummaryDto,
} from './types';

const WAVE_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Draft: { label: '草稿', variant: 'secondary' },
  Released: { label: '已释放', variant: 'info' },
  Picking: { label: '拣货中', variant: 'warning' },
  Completed: { label: '已完成', variant: 'success' },
  Cancelled: { label: '已取消', variant: 'destructive' },
};

const GROUP_BY_LABELS: Record<string, string> = {
  route: '按路线',
  carrier: '按承运商',
  manual: '手工合并',
};

export function WavesPage() {
  const { hasPermission } = useAuth();
  const queryClient = useQueryClient();

  const canCreate = hasPermission(PICKING_PERMISSIONS.WaveCreate);
  const canUpdate = hasPermission(PICKING_PERMISSIONS.WaveUpdate);
  const canRollback = hasPermission(PICKING_PERMISSIONS.WaveOther);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draftKeyword, setDraftKeyword] = useState('');
  const [draftStatus, setDraftStatus] = useState('');
  const [draftGroupBy, setDraftGroupBy] = useState('');
  const [draftWarehouseId, setDraftWarehouseId] = useState('');
  const [applied, setApplied] = useState({
    keyword: '',
    status: '',
    groupBy: '',
    warehouseId: '',
  });

  const [detailId, setDetailId] = useState<string | null>(null);
  const [splitOrderIds, setSplitOrderIds] = useState<string[]>([]);

  const [createOpen, setCreateOpen] = useState(false);
  const [selectedSourceKeys, setSelectedSourceKeys] = useState<string[]>([]);
  const [createGroupBy, setCreateGroupBy] = useState<WaveGroupBy>('manual');
  const [createRouteCode, setCreateRouteCode] = useState('');
  const [createCarrier, setCreateCarrier] = useState('');
  const [createPickStrategy, setCreatePickStrategy] = useState<WavePickStrategy>('merge');

  const [autoGroupOpen, setAutoGroupOpen] = useState(false);
  const [autoWarehouseId, setAutoWarehouseId] = useState('');
  const [autoGroupBy, setAutoGroupBy] = useState<'route' | 'carrier'>('route');
  const [autoPickStrategy, setAutoPickStrategy] = useState<WavePickStrategy>('merge');

  const warehousesQuery = useQuery({
    queryKey: ['wave-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
  });

  const listQuery = useQuery({
    queryKey: ['wms-waves', page, pageSize, applied],
    queryFn: () =>
      wavesApi.list({
        page,
        pageSize,
        ...(applied.keyword ? { keyword: applied.keyword } : {}),
        ...(applied.status ? { status: applied.status } : {}),
        ...(applied.groupBy ? { groupBy: applied.groupBy } : {}),
        ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      }),
  });

  const sourcesQuery = useQuery({
    queryKey: ['wms-wave-sources'],
    queryFn: () => pickingApi.listSources(),
    enabled: createOpen,
  });

  const detailQuery = useQuery({
    queryKey: ['wms-wave-detail', detailId],
    queryFn: () => wavesApi.getById(detailId!),
    enabled: Boolean(detailId),
  });

  const invalidateAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['wms-waves'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-wave-detail'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-pick-lists'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-wave-sources'] });
  };

  const createMutation = useMutation({
    mutationFn: () =>
      wavesApi.create({
        groupBy: createGroupBy,
        routeCode: createRouteCode.trim() || undefined,
        carrier: createCarrier.trim() || undefined,
        pickStrategy: createPickStrategy,
        orders: selectedSourceKeys.map((key) => {
          const [sourcePage, sourceId] = key.split(':');
          return {
            sourcePage,
            sourceId,
            routeCode: createRouteCode.trim() || undefined,
            carrier: createCarrier.trim() || undefined,
          };
        }),
      }),
    onSuccess: (created) => {
      toast.success(`波次 ${created.waveNo} 创建成功`);
      setCreateOpen(false);
      setSelectedSourceKeys([]);
      setCreateRouteCode('');
      setCreateCarrier('');
      setDetailId(created.id);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '创建波次失败'),
  });

  const autoGroupMutation = useMutation({
    mutationFn: () =>
      wavesApi.autoGroup({
        warehouseId: autoWarehouseId,
        groupBy: autoGroupBy,
        pickStrategy: autoPickStrategy,
      }),
    onSuccess: (createdList) => {
      toast.success(`已自动分组生成 ${createdList.length} 个波次`);
      setAutoGroupOpen(false);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '自动分组建波失败'),
  });

  const releaseMutation = useMutation({
    mutationFn: (id: string) => wavesApi.release(id),
    onSuccess: (res) => {
      toast.success(`波次 ${res.waveNo} 已释放，生成 ${res.pickLists.length} 张拣货单`);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '波次释放失败'),
  });

  const splitMutation = useMutation({
    mutationFn: (id: string) => wavesApi.split(id, { orderIds: splitOrderIds }),
    onSuccess: (newWave) => {
      toast.success(`已拆分生成新波次 ${newWave.waveNo}`);
      setSplitOrderIds([]);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '波次拆分失败'),
  });

  const rollbackMutation = useMutation({
    mutationFn: (id: string) =>
      wavesApi.rollback(id, { targetStatus: 'Draft', reason: 'Web端回退波次' }),
    onSuccess: (res) => {
      toast.success(`波次 ${res.waveNo} 已回退至草稿并释放预留`);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '波次回退失败'),
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => wavesApi.cancel(id, { reason: 'Web端取消波次' }),
    onSuccess: (res) => {
      toast.success(`波次 ${res.waveNo} 已取消`);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '波次取消失败'),
  });

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setPage(1);
    setApplied({
      keyword: draftKeyword.trim(),
      status: draftStatus,
      groupBy: draftGroupBy,
      warehouseId: draftWarehouseId,
    });
  };

  const toggleSourceKey = (key: string, checked: boolean) => {
    setSelectedSourceKeys((prev) =>
      checked ? [...prev, key] : prev.filter((k) => k !== key),
    );
  };

  const columns: ColumnDef<WaveSummaryDto>[] = [
    {
      id: 'waveNo',
      header: '波次号',
      cell: ({ row }) => (
        <button
          type="button"
          className="font-mono font-semibold text-primary hover:underline"
          onClick={() => {
            setSplitOrderIds([]);
            setDetailId(row.original.id);
          }}
        >
          {row.original.waveNo}
        </button>
      ),
    },
    {
      id: 'warehouseName',
      header: '仓库',
      cell: ({ row }) => row.original.warehouseName || '-',
    },
    {
      id: 'groupBy',
      header: '分组维度',
      cell: ({ row }) => (
        <div className="space-y-0.5 text-xs">
          <Badge variant="outline">
            {GROUP_BY_LABELS[row.original.groupBy] ?? row.original.groupBy}
          </Badge>
          {row.original.routeCode || row.original.carrier ? (
            <div className="text-muted-foreground">
              {row.original.routeCode ? `路线 ${row.original.routeCode}` : ''}
              {row.original.routeCode && row.original.carrier ? ' · ' : ''}
              {row.original.carrier ? `承运商 ${row.original.carrier}` : ''}
            </div>
          ) : null}
        </div>
      ),
    },
    {
      id: 'orderCount',
      header: '单据数 / 总量',
      cell: ({ row }) => (
        <span className="font-mono text-xs">
          {row.original.orderCount} 单 · {formatQty(row.original.totalQty)}
        </span>
      ),
    },
    {
      id: 'pickStrategy',
      header: '拣货策略',
      cell: ({ row }) =>
        row.original.pickStrategy === 'split_by_order' ? '按单拆拣' : '波次合拣',
    },
    {
      id: 'status',
      header: '状态',
      cell: ({ row }) => {
        const meta = WAVE_STATUS_META[row.original.status] ?? {
          label: row.original.status,
          variant: 'outline' as const,
        };
        return <Badge variant={meta.variant}>{meta.label}</Badge>;
      },
    },
    {
      id: 'createdAt',
      header: '创建时间',
      cell: ({ row }) => formatDateTime(row.original.createdAt),
    },
    {
      id: 'actions',
      header: '操作',
      cell: ({ row }) => (
        <div className="flex items-center gap-1">
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setSplitOrderIds([]);
              setDetailId(row.original.id);
            }}
          >
            <Eye className="mr-1 h-3.5 w-3.5" />
            详情
          </Button>
          {canUpdate && row.original.status === 'Draft' ? (
            <Button
              variant="outline"
              size="sm"
              disabled={releaseMutation.isPending}
              onClick={() => releaseMutation.mutate(row.original.id)}
            >
              <Play className="mr-1 h-3.5 w-3.5" />
              释放
            </Button>
          ) : null}
          {canRollback && row.original.status === 'Released' ? (
            <Button
              variant="outline"
              size="sm"
              disabled={rollbackMutation.isPending}
              onClick={() => rollbackMutation.mutate(row.original.id)}
            >
              <RotateCcw className="mr-1 h-3.5 w-3.5" />
              回退
            </Button>
          ) : null}
          {canRollback && ['Draft', 'Released'].includes(row.original.status) ? (
            <Button
              variant="ghost"
              size="sm"
              className="text-destructive"
              disabled={cancelMutation.isPending}
              onClick={() => cancelMutation.mutate(row.original.id)}
            >
              <XCircle className="mr-1 h-3.5 w-3.5" />
              取消
            </Button>
          ) : null}
        </div>
      ),
    },
  ];

  const warehouseOptions = [
    { value: '', label: '全部仓库' },
    ...(warehousesQuery.data ?? []).map((w) => ({
      value: w.id,
      label: `${w.code} · ${w.name}`,
    })),
  ];

  const detail = detailQuery.data;

  return (
    <div className="space-y-4">
      <PageHeader
        title="波次管理"
        subtitle="按路线或承运商合并多张已审核销售订单/发货单，支持波次释放合拣、拆分及未拣货回退"
        actions={
          canCreate ? (
            <div className="flex gap-2">
              <Button variant="outline" onClick={() => setAutoGroupOpen(true)}>
                <Layers className="mr-1.5 h-4 w-4" />
                按路线/承运商自动建波
              </Button>
              <Button onClick={() => setCreateOpen(true)}>
                <Plus className="mr-1.5 h-4 w-4" />
                合并建波
              </Button>
            </div>
          ) : null
        }
      />

      <form
        onSubmit={handleSearch}
        className="flex flex-wrap items-end gap-3 rounded-lg border bg-card p-3"
      >
        <div className="w-48 space-y-1">
          <Label className="text-xs">仓库</Label>
          <SimpleSelect
            value={draftWarehouseId}
            onValueChange={setDraftWarehouseId}
            options={warehouseOptions}
            placeholder="全部仓库"
          />
        </div>
        <div className="w-36 space-y-1">
          <Label className="text-xs">分组维度</Label>
          <SimpleSelect
            value={draftGroupBy}
            onValueChange={setDraftGroupBy}
            options={[
              { value: '', label: '全部分组' },
              { value: 'route', label: '按路线' },
              { value: 'carrier', label: '按承运商' },
              { value: 'manual', label: '手工合并' },
            ]}
            placeholder="全部分组"
          />
        </div>
        <div className="w-36 space-y-1">
          <Label className="text-xs">状态</Label>
          <SimpleSelect
            value={draftStatus}
            onValueChange={setDraftStatus}
            options={[
              { value: '', label: '全部状态' },
              { value: 'Draft', label: '草稿' },
              { value: 'Released', label: '已释放' },
              { value: 'Picking', label: '拣货中' },
              { value: 'Completed', label: '已完成' },
              { value: 'Cancelled', label: '已取消' },
            ]}
            placeholder="全部状态"
          />
        </div>
        <div className="min-w-48 flex-1 space-y-1">
          <Label className="text-xs">关键词</Label>
          <Input
            value={draftKeyword}
            onChange={(e) => setDraftKeyword(e.target.value)}
            placeholder="搜索波次号 / 路线 / 承运商"
          />
        </div>
        <Button type="submit" variant="secondary">
          <Search className="mr-1.5 h-4 w-4" />
          查询
        </Button>
      </form>

      <DataTable
        columns={columns}
        data={listQuery.data?.items ?? []}
        getRowId={(row) => row.id}
        loading={listQuery.isLoading}
        page={page}
        pageSize={pageSize}
        total={listQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextSize) => {
          setPage(nextPage);
          setPageSize(nextSize);
        }}
      />

      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>合并创建波次</DialogTitle>
            <DialogDescription>
              勾选同仓库的多张已审核销售订单或发货单创建波次，释放时按库位顺序合并拣货。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
              <div className="space-y-1">
                <Label className="text-xs">分组维度</Label>
                <SimpleSelect
                  value={createGroupBy}
                  onValueChange={(v) => setCreateGroupBy(v as WaveGroupBy)}
                  options={[
                    { value: 'manual', label: '手工合并' },
                    { value: 'route', label: '按路线' },
                    { value: 'carrier', label: '按承运商' },
                  ]}
                />
              </div>
              <div className="space-y-1">
                <Label className="text-xs">拣货策略</Label>
                <SimpleSelect
                  value={createPickStrategy}
                  onValueChange={(v) => setCreatePickStrategy(v as WavePickStrategy)}
                  options={[
                    { value: 'merge', label: '波次合拣' },
                    { value: 'split_by_order', label: '按单拆拣' },
                  ]}
                />
              </div>
              <div className="space-y-1">
                <Label className="text-xs">路线编码</Label>
                <Input
                  value={createRouteCode}
                  onChange={(e) => setCreateRouteCode(e.target.value)}
                  placeholder="如 R-EAST"
                />
              </div>
              <div className="space-y-1">
                <Label className="text-xs">承运商</Label>
                <Input
                  value={createCarrier}
                  onChange={(e) => setCreateCarrier(e.target.value)}
                  placeholder="如 顺丰"
                />
              </div>
            </div>

            <div className="max-h-64 overflow-y-auto rounded-lg border">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-10" />
                    <TableHead>单据号</TableHead>
                    <TableHead>仓库</TableHead>
                    <TableHead>客户</TableHead>
                    <TableHead>待发数量</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {(sourcesQuery.data ?? []).map((src) => {
                    const key = `${src.sourcePage}:${src.sourceId}`;
                    const checked = selectedSourceKeys.includes(key);
                    return (
                      <TableRow key={key}>
                        <TableCell>
                          <Checkbox
                            checked={checked}
                            onCheckedChange={(c) => toggleSourceKey(key, Boolean(c))}
                          />
                        </TableCell>
                        <TableCell className="font-mono text-xs">{src.sourceNo}</TableCell>
                        <TableCell>{src.warehouseName || '-'}</TableCell>
                        <TableCell>{src.partnerName || '-'}</TableCell>
                        <TableCell className="font-mono">
                          {formatQty(src.remainingQty)}
                        </TableCell>
                      </TableRow>
                    );
                  })}
                </TableBody>
              </Table>
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setCreateOpen(false)}>
              取消
            </Button>
            <Button
              disabled={selectedSourceKeys.length === 0 || createMutation.isPending}
              onClick={() => createMutation.mutate()}
            >
              创建波次（已选 {selectedSourceKeys.length} 单）
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={autoGroupOpen} onOpenChange={setAutoGroupOpen}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>按路线/承运商自动分组建波</DialogTitle>
            <DialogDescription>
              自动扫描指定仓库未成波的已审核销售发货单/订单，按所选维度分组建波。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3">
            <div className="space-y-1">
              <Label>仓库</Label>
              <SimpleSelect
                value={autoWarehouseId}
                onValueChange={setAutoWarehouseId}
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.code} · ${w.name}`,
                }))}
                placeholder="请选择仓库"
              />
            </div>
            <div className="space-y-1">
              <Label>分组维度</Label>
              <SimpleSelect
                value={autoGroupBy}
                onValueChange={(v) => setAutoGroupBy(v as 'route' | 'carrier')}
                options={[
                  { value: 'route', label: '按路线 (route)' },
                  { value: 'carrier', label: '按承运商 (carrier)' },
                ]}
              />
            </div>
            <div className="space-y-1">
              <Label>释放拣货策略</Label>
              <SimpleSelect
                value={autoPickStrategy}
                onValueChange={(v) => setAutoPickStrategy(v as WavePickStrategy)}
                options={[
                  { value: 'merge', label: '合并生成波次拣货单' },
                  { value: 'split_by_order', label: '按来源单据拆分拣货单' },
                ]}
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setAutoGroupOpen(false)}>
              取消
            </Button>
            <Button
              disabled={!autoWarehouseId || autoGroupMutation.isPending}
              onClick={() => autoGroupMutation.mutate()}
            >
              确认自动建波
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Sheet open={Boolean(detailId)} onOpenChange={(open) => !open && setDetailId(null)}>
        <SheetContent className="w-full overflow-y-auto sm:max-w-3xl">
          <SheetHeader>
            <SheetTitle>波次详情 · {detail?.waveNo ?? ''}</SheetTitle>
            <SheetDescription>
              查看波次来源单据与关联拣货单，支持释放、拆单生成新波次及未拣货回退。
            </SheetDescription>
          </SheetHeader>

          {detail ? (
            <div className="mt-4 space-y-5">
              <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border bg-muted/40 p-3 text-sm">
                <div className="space-y-1">
                  <div>
                    仓库：<span className="font-medium">{detail.warehouseName}</span> · 状态：
                    <Badge className="ml-1" variant={WAVE_STATUS_META[detail.status]?.variant}>
                      {WAVE_STATUS_META[detail.status]?.label ?? detail.status}
                    </Badge>
                  </div>
                  <div className="text-xs text-muted-foreground">
                    {GROUP_BY_LABELS[detail.groupBy] ?? detail.groupBy}
                    {detail.routeCode ? ` · 路线 ${detail.routeCode}` : ''}
                    {detail.carrier ? ` · 承运商 ${detail.carrier}` : ''} · 总量{' '}
                    {formatQty(detail.totalQty)}
                  </div>
                </div>

                <div className="flex gap-2">
                  {canUpdate && detail.status === 'Draft' ? (
                    <Button size="sm" onClick={() => releaseMutation.mutate(detail.id)}>
                      <Play className="mr-1 h-3.5 w-3.5" />
                      波次释放
                    </Button>
                  ) : null}
                  {canRollback && detail.status === 'Released' ? (
                    <Button
                      size="sm"
                      variant="outline"
                      onClick={() => rollbackMutation.mutate(detail.id)}
                    >
                      <RotateCcw className="mr-1 h-3.5 w-3.5" />
                      波次回退
                    </Button>
                  ) : null}
                </div>
              </div>

              <div className="space-y-2">
                <div className="flex items-center justify-between">
                  <h4 className="text-sm font-semibold">波次来源单据</h4>
                  {canUpdate && ['Draft', 'Released'].includes(detail.status) ? (
                    <Button
                      size="sm"
                      variant="outline"
                      disabled={splitOrderIds.length === 0 || splitMutation.isPending}
                      onClick={() => splitMutation.mutate(detail.id)}
                    >
                      <Scissors className="mr-1 h-3.5 w-3.5" />
                      拆分所选单据 ({splitOrderIds.length})
                    </Button>
                  ) : null}
                </div>
                <div className="rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead className="w-10" />
                        <TableHead>来源单号</TableHead>
                        <TableHead>路线</TableHead>
                        <TableHead>承运商</TableHead>
                        <TableHead>数量</TableHead>
                        <TableHead>状态</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.orders.map((ord) => {
                        const splittable =
                          ord.status === 'Active' || ord.status === 'Released';
                        const checked = splitOrderIds.includes(ord.id);
                        return (
                          <TableRow key={ord.id}>
                            <TableCell>
                              {splittable ? (
                                <Checkbox
                                  checked={checked}
                                  onCheckedChange={(c) =>
                                    setSplitOrderIds((prev) =>
                                      c
                                        ? [...prev, ord.id]
                                        : prev.filter((x) => x !== ord.id),
                                    )
                                  }
                                />
                              ) : null}
                            </TableCell>
                            <TableCell className="font-mono text-xs">{ord.sourceNo}</TableCell>
                            <TableCell>{ord.routeCode || '-'}</TableCell>
                            <TableCell>{ord.carrier || '-'}</TableCell>
                            <TableCell className="font-mono">
                              {formatQty(ord.totalQty)}
                            </TableCell>
                            <TableCell>{ord.status}</TableCell>
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                </div>
              </div>

              <div className="space-y-2">
                <h4 className="text-sm font-semibold">关联拣货单</h4>
                <div className="rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>拣货单号</TableHead>
                        <TableHead>状态</TableHead>
                        <TableHead>已拣 / 计划</TableHead>
                        <TableHead>缺货</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.pickLists.length === 0 ? (
                        <TableRow>
                          <TableCell
                            colSpan={4}
                            className="py-6 text-center text-muted-foreground"
                          >
                            尚未释放生成拣货单
                          </TableCell>
                        </TableRow>
                      ) : (
                        detail.pickLists.map((p) => (
                          <TableRow key={p.id}>
                            <TableCell className="font-mono font-medium">{p.pickNo}</TableCell>
                            <TableCell>{p.status}</TableCell>
                            <TableCell className="font-mono">
                              {formatQty(p.totalPickedQty)} / {formatQty(p.totalPlanQty)}
                            </TableCell>
                            <TableCell className="font-mono">
                              {formatQty(p.totalShortQty)}
                            </TableCell>
                          </TableRow>
                        ))
                      )}
                    </TableBody>
                  </Table>
                </div>
              </div>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}

export default WavesPage;
