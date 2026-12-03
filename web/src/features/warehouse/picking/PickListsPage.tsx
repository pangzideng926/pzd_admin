import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  CheckCircle2,
  Eye,
  Package,
  Play,
  Plus,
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
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { inventoryMasterDataApi } from '@/features/inventory/api';
import { formatDateTime, formatQty } from '@/features/inventory/utils';
import { pickingApi } from './api';
import {
  PICKING_PERMISSIONS,
  type PickListDetailDto,
  type PickListSummaryDto,
  type PickShortageDto,
} from './types';

const PICK_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Draft: { label: '草稿', variant: 'secondary' },
  Released: { label: '已下达', variant: 'info' },
  Picking: { label: '拣货中', variant: 'warning' },
  Picked: { label: '已拣完', variant: 'indigo' },
  Packed: { label: '已打包', variant: 'success' },
  Cancelled: { label: '已取消', variant: 'destructive' },
};

const SOURCE_PAGE_LABELS: Record<string, string> = {
  sal_order: '销售订单',
  sal_delivery: '销售发货单',
  wms_wave: '波次合并',
  inv_reservation: '库存预留',
};

export function PickListsPage() {
  const { hasPermission } = useAuth();
  const queryClient = useQueryClient();

  const canCreate = hasPermission(PICKING_PERMISSIONS.PickCreate);
  const canUpdate = hasPermission(PICKING_PERMISSIONS.PickUpdate);
  const canCancel = hasPermission(PICKING_PERMISSIONS.PickOther);

  const [activeTab, setActiveTab] = useState<'picks' | 'shortages'>('picks');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draftKeyword, setDraftKeyword] = useState('');
  const [draftStatus, setDraftStatus] = useState('');
  const [draftWarehouseId, setDraftWarehouseId] = useState('');
  const [applied, setApplied] = useState({
    keyword: '',
    status: '',
    warehouseId: '',
  });

  const [detailId, setDetailId] = useState<string | null>(null);
  const [generateOpen, setGenerateOpen] = useState(false);
  const [selectedSourceKey, setSelectedSourceKey] = useState('');
  const [autoRelease, setAutoRelease] = useState(true);
  const [generateRemark, setGenerateRemark] = useState('');

  const [packDialogOpen, setPackDialogOpen] = useState(false);
  const [packCarrier, setPackCarrier] = useState('');
  const [packTrackingNo, setPackTrackingNo] = useState('');
  const [packBoxCount, setPackBoxCount] = useState('1');

  const warehousesQuery = useQuery({
    queryKey: ['picking-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
  });

  const listQuery = useQuery({
    queryKey: ['wms-pick-lists', page, pageSize, applied],
    queryFn: () =>
      pickingApi.list({
        page,
        pageSize,
        ...(applied.keyword ? { keyword: applied.keyword } : {}),
        ...(applied.status ? { status: applied.status } : {}),
        ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      }),
  });

  const shortagesQuery = useQuery({
    queryKey: ['wms-pick-shortages'],
    queryFn: () => pickingApi.listShortages(),
    enabled: activeTab === 'shortages',
  });

  const sourcesQuery = useQuery({
    queryKey: ['wms-pick-sources'],
    queryFn: () => pickingApi.listSources(),
    enabled: generateOpen,
  });

  const detailQuery = useQuery({
    queryKey: ['wms-pick-list-detail', detailId],
    queryFn: () => pickingApi.getById(detailId!),
    enabled: Boolean(detailId),
  });

  const invalidateAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['wms-pick-lists'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-pick-list-detail'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-pick-shortages'] });
    void queryClient.invalidateQueries({ queryKey: ['wms-pick-sources'] });
  };

  const generateMutation = useMutation({
    mutationFn: () => {
      const [sourcePage, sourceId] = selectedSourceKey.split(':');
      return pickingApi.generate({
        sourcePage,
        sourceId,
        autoRelease,
        remark: generateRemark.trim() || undefined,
      });
    },
    onSuccess: (created) => {
      toast.success(`已生成拣货单 ${created.pickNo}`);
      setGenerateOpen(false);
      setSelectedSourceKey('');
      setGenerateRemark('');
      setDetailId(created.id);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '生成拣货单失败'),
  });

  const releaseMutation = useMutation({
    mutationFn: (id: string) => pickingApi.release(id),
    onSuccess: (res) => {
      toast.success(`拣货单 ${res.pickNo} 已下达`);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '下达失败'),
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => pickingApi.cancel(id, { reason: 'Web端手工取消' }),
    onSuccess: (res) => {
      toast.success(`拣货单 ${res.pickNo} 已取消并释放关联预留`);
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '取消失败'),
  });

  const packMutation = useMutation({
    mutationFn: (pick: PickListDetailDto) =>
      pickingApi.pack(pick.id, {
        carrier: packCarrier.trim() || undefined,
        trackingNo: packTrackingNo.trim() || undefined,
        boxCount: Number(packBoxCount) || 1,
      }),
    onSuccess: (res) => {
      toast.success(`拣货单 ${res.pickNo} 已完成复核打包`);
      setPackDialogOpen(false);
      setPackCarrier('');
      setPackTrackingNo('');
      setPackBoxCount('1');
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '打包失败'),
  });

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setPage(1);
    setApplied({
      keyword: draftKeyword.trim(),
      status: draftStatus,
      warehouseId: draftWarehouseId,
    });
  };

  const columns: ColumnDef<PickListSummaryDto>[] = [
    {
      id: 'pickNo',
      header: '拣货单号',
      cell: ({ row }) => (
        <button
          type="button"
          className="font-mono font-semibold text-primary hover:underline"
          onClick={() => setDetailId(row.original.id)}
        >
          {row.original.pickNo}
        </button>
      ),
    },
    {
      id: 'warehouseName',
      header: '仓库',
      cell: ({ row }) => row.original.warehouseName || '-',
    },
    {
      id: 'sourceNo',
      header: '来源单据',
      cell: ({ row }) => (
        <div className="space-y-0.5">
          <div className="text-xs text-muted-foreground">
            {SOURCE_PAGE_LABELS[row.original.sourcePage ?? ''] ??
              row.original.sourcePage ??
              '-'}
          </div>
          <div className="font-mono text-xs">{row.original.sourceNo || '-'}</div>
        </div>
      ),
    },
    {
      id: 'waveNo',
      header: '所属波次',
      cell: ({ row }) => (
        <span className="font-mono text-xs">{row.original.waveNo || '-'}</span>
      ),
    },
    {
      id: 'status',
      header: '状态',
      cell: ({ row }) => {
        const meta = PICK_STATUS_META[row.original.status] ?? {
          label: row.original.status,
          variant: 'outline' as const,
        };
        return <Badge variant={meta.variant}>{meta.label}</Badge>;
      },
    },
    {
      id: 'qty',
      header: '已拣 / 计划 (缺货)',
      cell: ({ row }) => (
        <span className="font-mono text-xs">
          {formatQty(row.original.totalPickedQty)} /{' '}
          {formatQty(row.original.totalPlanQty)}
          {row.original.totalShortQty > 0
            ? ` (缺 ${formatQty(row.original.totalShortQty)})`
            : ''}
        </span>
      ),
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
            onClick={() => setDetailId(row.original.id)}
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
              下达
            </Button>
          ) : null}
          {canCancel &&
          ['Draft', 'Released', 'Picking'].includes(row.original.status) &&
          row.original.totalPickedQty === 0 ? (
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
        title="拣货单管理"
        subtitle="按库存预留与 FIFO/FEFO 生成动线库位排序拣货单，支持下达、缺货记录与复核打包闭环"
        actions={
          canCreate ? (
            <Button onClick={() => setGenerateOpen(true)}>
              <Plus className="mr-1.5 h-4 w-4" />
              生成拣货单
            </Button>
          ) : null
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) => setActiveTab(v as 'picks' | 'shortages')}
      >
        <TabsList>
          <TabsTrigger value="picks">拣货单列表</TabsTrigger>
          <TabsTrigger value="shortages">缺货记录明细</TabsTrigger>
        </TabsList>

        <TabsContent value="picks" className="space-y-4">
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
            <div className="w-40 space-y-1">
              <Label className="text-xs">状态</Label>
              <SimpleSelect
                value={draftStatus}
                onValueChange={setDraftStatus}
                options={[
                  { value: '', label: '全部状态' },
                  { value: 'Draft', label: '草稿' },
                  { value: 'Released', label: '已下达' },
                  { value: 'Picking', label: '拣货中' },
                  { value: 'Picked', label: '已拣完' },
                  { value: 'Packed', label: '已打包' },
                  { value: 'Cancelled', label: '已取消' },
                ]}
                placeholder="全部状态"
              />
            </div>
            <div className="min-w-52 flex-1 space-y-1">
              <Label className="text-xs">关键词</Label>
              <Input
                value={draftKeyword}
                onChange={(e) => setDraftKeyword(e.target.value)}
                placeholder="搜索拣货单号 / 来源单号"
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
        </TabsContent>

        <TabsContent value="shortages">
          <div className="rounded-lg border bg-card">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>拣货单号</TableHead>
                  <TableHead>仓库 / 库位</TableHead>
                  <TableHead>物料</TableHead>
                  <TableHead>缺货数量</TableHead>
                  <TableHead>缺货原因</TableHead>
                  <TableHead>关联任务</TableHead>
                  <TableHead>上报时间</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {(shortagesQuery.data ?? []).length === 0 ? (
                  <TableRow>
                    <TableCell colSpan={7} className="py-8 text-center text-muted-foreground">
                      暂无缺货记录
                    </TableCell>
                  </TableRow>
                ) : (
                  (shortagesQuery.data ?? []).map((s: PickShortageDto) => (
                    <TableRow key={s.id}>
                      <TableCell className="font-mono font-medium">
                        {s.pickNo || s.pickListId}
                      </TableCell>
                      <TableCell>
                        {s.warehouseName} / <span className="font-mono">{s.locationCode}</span>
                      </TableCell>
                      <TableCell>
                        {s.materialCode} · {s.materialName}
                      </TableCell>
                      <TableCell className="font-mono font-semibold text-amber-600">
                        {formatQty(s.shortQty)}
                      </TableCell>
                      <TableCell>{s.reason}</TableCell>
                      <TableCell className="font-mono text-xs">
                        {s.taskId ? `#${s.taskId}` : '-'}
                      </TableCell>
                      <TableCell>{formatDateTime(s.reportedAt)}</TableCell>
                    </TableRow>
                  ))
                )}
              </TableBody>
            </Table>
          </div>
        </TabsContent>
      </Tabs>

      <Dialog open={generateOpen} onOpenChange={setGenerateOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>从来源单据生成拣货单</DialogTitle>
            <DialogDescription>
              优先按已有库存预留分配；未预留行调用 FIFO/FEFO 推荐并按动线库位升序排序。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <div className="space-y-1.5">
              <Label>选择已审核销售订单 / 发货单</Label>
              <SimpleSelect
                value={selectedSourceKey}
                onValueChange={setSelectedSourceKey}
                options={(sourcesQuery.data ?? []).map((src) => ({
                  value: `${src.sourcePage}:${src.sourceId}`,
                  label: `[${SOURCE_PAGE_LABELS[src.sourcePage] ?? src.sourcePage}] ${src.sourceNo} (${src.warehouseName ?? '-'} · 余量 ${formatQty(src.remainingQty)})`,
                }))}
                placeholder={sourcesQuery.isLoading ? '加载来源单据...' : '请选择来源单据'}
              />
            </div>

            <div className="flex items-center gap-2">
              <Checkbox
                id="auto-release-pick"
                checked={autoRelease}
                onCheckedChange={(checked) => setAutoRelease(Boolean(checked))}
              />
              <Label htmlFor="auto-release-pick">生成后立即下达至 PDA</Label>
            </div>

            <div className="space-y-1.5">
              <Label>备注</Label>
              <Input
                value={generateRemark}
                onChange={(e) => setGenerateRemark(e.target.value)}
                placeholder="选填备注"
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setGenerateOpen(false)}>
              取消
            </Button>
            <Button
              disabled={!selectedSourceKey || generateMutation.isPending}
              onClick={() => generateMutation.mutate()}
            >
              确认生成
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Sheet open={Boolean(detailId)} onOpenChange={(open) => !open && setDetailId(null)}>
        <SheetContent className="w-full overflow-y-auto sm:max-w-3xl">
          <SheetHeader>
            <SheetTitle>拣货单详情 · {detail?.pickNo ?? ''}</SheetTitle>
            <SheetDescription>
              动线拣货顺序（按库位编码升序）、缺货异常与复核打包记录
            </SheetDescription>
          </SheetHeader>

          {detail ? (
            <div className="mt-4 space-y-5">
              <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border bg-muted/40 p-3 text-sm">
                <div className="space-y-1">
                  <div>
                    仓库：<span className="font-medium">{detail.warehouseName}</span> · 状态：
                    <Badge className="ml-1" variant={PICK_STATUS_META[detail.status]?.variant}>
                      {PICK_STATUS_META[detail.status]?.label ?? detail.status}
                    </Badge>
                  </div>
                  <div className="text-xs text-muted-foreground">
                    来源：{detail.sourceNo || '-'} · 计划 {formatQty(detail.totalPlanQty)} · 已拣{' '}
                    {formatQty(detail.totalPickedQty)} · 缺货 {formatQty(detail.totalShortQty)}
                  </div>
                </div>

                <div className="flex gap-2">
                  {canUpdate && detail.status === 'Draft' ? (
                    <Button size="sm" onClick={() => releaseMutation.mutate(detail.id)}>
                      <Play className="mr-1 h-3.5 w-3.5" />
                      下达拣货
                    </Button>
                  ) : null}
                  {canUpdate && detail.status === 'Picked' ? (
                    <Button size="sm" onClick={() => setPackDialogOpen(true)}>
                      <Package className="mr-1 h-3.5 w-3.5" />
                      复核打包
                    </Button>
                  ) : null}
                </div>
              </div>

              <div className="space-y-2">
                <h4 className="text-sm font-semibold">拣货明细行（按库位编码升序）</h4>
                <div className="rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>序</TableHead>
                        <TableHead>库位</TableHead>
                        <TableHead>物料</TableHead>
                        <TableHead>批号</TableHead>
                        <TableHead>计划</TableHead>
                        <TableHead>已拣</TableHead>
                        <TableHead>缺货</TableHead>
                        <TableHead>预留ID</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.lines.map((l) => (
                        <TableRow key={l.id}>
                          <TableCell className="font-mono">{l.pickSeq}</TableCell>
                          <TableCell className="font-mono font-semibold">
                            {l.locationCode}
                          </TableCell>
                          <TableCell>
                            {l.materialCode} · {l.materialName}
                          </TableCell>
                          <TableCell className="font-mono text-xs">{l.lotNo || '-'}</TableCell>
                          <TableCell className="font-mono">{formatQty(l.planQty)}</TableCell>
                          <TableCell className="font-mono text-emerald-600">
                            {formatQty(l.pickedQty)}
                          </TableCell>
                          <TableCell className="font-mono text-amber-600">
                            {formatQty(l.shortQty)}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {l.reservationId ? `#${l.reservationId}` : '-'}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              </div>

              {detail.shortages.length > 0 ? (
                <div className="space-y-2">
                  <h4 className="flex items-center gap-1.5 text-sm font-semibold text-amber-700">
                    <AlertTriangle className="h-4 w-4" />
                    缺货异常记录
                  </h4>
                  <div className="space-y-1.5 rounded-lg border border-amber-200 bg-amber-50/50 p-3 text-xs">
                    {detail.shortages.map((s) => (
                      <div key={s.id} className="flex items-center justify-between">
                        <span>
                          库位 {s.locationCode} · {s.materialCode} 缺货{' '}
                          <strong>{formatQty(s.shortQty)}</strong>（{s.reason}）
                        </span>
                        <span className="font-mono text-muted-foreground">
                          {s.taskId ? `任务 #${s.taskId}` : ''}
                        </span>
                      </div>
                    ))}
                  </div>
                </div>
              ) : null}

              {detail.packRecords.length > 0 ? (
                <div className="space-y-2">
                  <h4 className="flex items-center gap-1.5 text-sm font-semibold text-emerald-700">
                    <CheckCircle2 className="h-4 w-4" />
                    复核打包记录
                  </h4>
                  <div className="space-y-1.5 rounded-lg border border-emerald-200 bg-emerald-50/50 p-3 text-xs">
                    {detail.packRecords.map((p) => (
                      <div key={p.id} className="flex items-center justify-between">
                        <span className="font-mono font-medium">
                          {p.packageNo} · {p.carrier || '-'} · {p.trackingNo || '-'} ·{' '}
                          {p.boxCount} 箱
                        </span>
                        <span className="text-muted-foreground">
                          {formatDateTime(p.packedAt)}
                        </span>
                      </div>
                    ))}
                  </div>
                </div>
              ) : null}
            </div>
          ) : null}
        </SheetContent>
      </Sheet>

      <Dialog open={packDialogOpen} onOpenChange={setPackDialogOpen}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>复核打包 · {detail?.pickNo}</DialogTitle>
            <DialogDescription>
              已拣数量 {detail ? formatQty(detail.totalPickedQty) : 0}，填写物流信息完成打包。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <div className="space-y-1">
              <Label>承运商</Label>
              <Input
                value={packCarrier}
                onChange={(e) => setPackCarrier(e.target.value)}
                placeholder="如：顺丰速运"
              />
            </div>
            <div className="space-y-1">
              <Label>运单号</Label>
              <Input
                value={packTrackingNo}
                onChange={(e) => setPackTrackingNo(e.target.value)}
                placeholder="选填运单号"
              />
            </div>
            <div className="space-y-1">
              <Label>箱数</Label>
              <Input
                type="number"
                min="1"
                value={packBoxCount}
                onChange={(e) => setPackBoxCount(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setPackDialogOpen(false)}>
              取消
            </Button>
            <Button
              disabled={!detail || packMutation.isPending}
              onClick={() => detail && packMutation.mutate(detail)}
            >
              确认打包
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default PickListsPage;
