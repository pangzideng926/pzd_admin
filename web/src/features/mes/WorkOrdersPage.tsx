import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowRightLeft,
  CheckCircle2,
  ClipboardCheck,
  Eye,
  Pause,
  Play,
  Plus,
  RefreshCw,
  Rocket,
  RotateCcw,
  Search,
  Square,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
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
  mesMasterDataApi,
  mesWorkCenterApi,
  mesWorkOrderApi,
} from './api';
import type {
  SalesOrderPushCandidateDto,
  WorkOrderListItemDto,
} from './types';

const WO_STATUS_META: Record<
  string,
  {
    label: string;
    variant: 'secondary' | 'info' | 'indigo' | 'warning' | 'success' | 'outline' | 'destructive';
  }
> = {
  Draft: { label: '草稿', variant: 'secondary' },
  Released: { label: '已下达', variant: 'info' },
  InProgress: { label: '生产中', variant: 'indigo' },
  Paused: { label: '已暂停', variant: 'warning' },
  Completed: { label: '已完工', variant: 'success' },
  Closed: { label: '已关闭', variant: 'outline' },
  Cancelled: { label: '已取消', variant: 'destructive' },
};

const OP_STATUS_META: Record<
  string,
  { label: string; variant: 'secondary' | 'info' | 'indigo' | 'warning' | 'success' }
> = {
  Pending: { label: '待派工', variant: 'secondary' },
  Dispatched: { label: '已派工', variant: 'info' },
  InProgress: { label: '加工中', variant: 'indigo' },
  Paused: { label: '已暂停', variant: 'warning' },
  Completed: { label: '已完工', variant: 'success' },
};

const QC_CHECKPOINT_LABEL: Record<string, string> = {
  none: '免检',
  first: '首检',
  patrol: '巡检',
  final: '末检',
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

function formatDate(val?: string | null): string {
  if (!val) return '-';
  return val.slice(0, 10);
}

export function WorkOrdersPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:work_order:create');
  const canUpdate = hasPermission('mes:work_order:update');
  const canRelease = hasPermission('mes:work_order:release');
  const canClose = hasPermission('mes:work_order:close');

  const [statusFilter, setStatusFilter] = useState('ALL');
  const [workCenterFilter, setWorkCenterFilter] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  // 创建工单弹窗状态
  const [createOpen, setCreateOpen] = useState(false);
  const [createMaterialId, setCreateMaterialId] = useState('');
  const [createPlanQty, setCreatePlanQty] = useState('10');
  const [createWorkCenterId, setCreateWorkCenterId] = useState('');
  const [createWarehouseId, setCreateWarehouseId] = useState('');
  const [createPriority, setCreatePriority] = useState('50');
  const [createPlanStartDate, setCreatePlanStartDate] = useState('');
  const [createPlanEndDate, setCreatePlanEndDate] = useState('');
  const [createRemark, setCreateRemark] = useState('');
  const [createReleaseNow, setCreateReleaseNow] = useState(false);

  // 销售订单下推弹窗状态
  const [pushOpen, setPushOpen] = useState(false);
  const [selectedCandidate, setSelectedCandidate] =
    useState<SalesOrderPushCandidateDto | null>(null);
  const [pushQty, setPushQty] = useState('');
  const [pushWorkCenterId, setPushWorkCenterId] = useState('');
  const [pushWarehouseId, setPushWarehouseId] = useState('');

  // 详情抽屉与齐套检查弹窗状态
  const [detailWoId, setDetailWoId] = useState<string | null>(null);
  const [kitWo, setKitWo] = useState<{ id: string; woNo: string } | null>(null);
  const [kitWarehouseId, setKitWarehouseId] = useState('');
  const [reopenTarget, setReopenTarget] = useState<{
    id: string;
    woNo: string;
  } | null>(null);

  const pageQuery = useQuery({
    queryKey: [
      'mes-work-orders',
      statusFilter,
      workCenterFilter,
      appliedKeyword,
      page,
      pageSize,
    ],
    queryFn: () =>
      mesWorkOrderApi.getPage({
        page,
        pageSize,
        ...(statusFilter !== 'ALL' ? { status: statusFilter } : {}),
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const materialsQuery = useQuery({
    queryKey: ['mes-materials-options'],
    queryFn: () => mesMasterDataApi.listMaterials(),
    enabled: createOpen,
  });

  const warehousesQuery = useQuery({
    queryKey: ['mes-warehouses-options'],
    queryFn: () => mesMasterDataApi.listWarehouses(),
    enabled: createOpen || pushOpen || Boolean(kitWo),
  });

  const salesCandidatesQuery = useQuery({
    queryKey: ['mes-sal-order-candidates'],
    queryFn: () => mesWorkOrderApi.getSalesOrderCandidates(),
    enabled: pushOpen,
  });

  const detailQuery = useQuery({
    queryKey: ['mes-work-order-detail', detailWoId],
    queryFn: () => mesWorkOrderApi.getById(detailWoId!),
    enabled: Boolean(detailWoId),
  });

  const kitCheckQuery = useQuery({
    queryKey: ['mes-work-order-kit', kitWo?.id, kitWarehouseId],
    queryFn: () =>
      mesWorkOrderApi.kitCheck(kitWo!.id, kitWarehouseId || undefined),
    enabled: Boolean(kitWo),
  });

  const refreshAll = async (woId?: string) => {
    await queryClient.invalidateQueries({ queryKey: ['mes-work-orders'] });
    if (woId) {
      await queryClient.invalidateQueries({
        queryKey: ['mes-work-order-detail', woId],
      });
    }
  };

  const createMutation = useMutation({
    mutationFn: () =>
      mesWorkOrderApi.create({
        materialId: createMaterialId,
        planQty: Number(createPlanQty),
        ...(createWorkCenterId ? { workCenterId: createWorkCenterId } : {}),
        ...(createWarehouseId ? { lineSideWarehouseId: createWarehouseId } : {}),
        priority: Number(createPriority) || 50,
        ...(createPlanStartDate ? { planStartDate: createPlanStartDate } : {}),
        ...(createPlanEndDate ? { planEndDate: createPlanEndDate } : {}),
        ...(createRemark.trim() ? { remark: createRemark.trim() } : {}),
        releaseImmediately: createReleaseNow,
      }),
    onSuccess: async (created) => {
      toast.success(`工单「${created.woNo}」已创建`);
      setCreateOpen(false);
      setCreateRemark('');
      setCreateReleaseNow(false);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建工单失败');
    },
  });

  const pushMutation = useMutation({
    mutationFn: () => {
      if (!selectedCandidate) throw new Error('请选择销售订单行');
      return mesWorkOrderApi.createFromSalesOrder({
        salesOrderId: selectedCandidate.salesOrderId,
        salesOrderLineId: selectedCandidate.salesOrderLineId,
        planQty: Number(pushQty),
        ...(pushWorkCenterId ? { workCenterId: pushWorkCenterId } : {}),
        ...(pushWarehouseId ? { lineSideWarehouseId: pushWarehouseId } : {}),
      });
    },
    onSuccess: async (created) => {
      toast.success(`已由销售订单下推生成工单「${created.woNo}」`);
      setPushOpen(false);
      setSelectedCandidate(null);
      await Promise.all([
        refreshAll(),
        queryClient.invalidateQueries({ queryKey: ['mes-sal-order-candidates'] }),
      ]);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '下推工单失败');
    },
  });

  const transitionMutation = useMutation({
    mutationFn: async (args: {
      id: string;
      action: 'release' | 'pause' | 'resume' | 'close' | 'reopen' | 'cancel';
    }) => {
      switch (args.action) {
        case 'release':
          return mesWorkOrderApi.release(args.id);
        case 'pause':
          return mesWorkOrderApi.pause(args.id);
        case 'resume':
          return mesWorkOrderApi.resume(args.id);
        case 'close':
          return mesWorkOrderApi.close(args.id);
        case 'reopen':
          return mesWorkOrderApi.reopen(args.id);
        case 'cancel':
          return mesWorkOrderApi.cancel(args.id);
      }
    },
    onSuccess: async (updated, vars) => {
      const actionLabels: Record<typeof vars.action, string> = {
        release: '下达',
        pause: '暂停',
        resume: '恢复',
        close: '关闭',
        reopen: '重开',
        cancel: '取消',
      };
      toast.success(`工单「${updated.woNo}」已${actionLabels[vars.action]}`);
      await refreshAll(updated.id);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '状态流转失败');
    },
  });

  const data = pageQuery.data;
  const items = data?.items ?? [];
  const totalPages = Math.max(1, Math.ceil((data?.total ?? 0) / pageSize));

  const workCenterOptions = useMemo(
    () =>
      (workCentersQuery.data ?? []).map((wc) => ({
        value: wc.id,
        label: `${wc.code} - ${wc.name}`,
      })),
    [workCentersQuery.data],
  );

  const renderStatusActions = (wo: {
    id: string;
    woNo: string;
    status: string;
    goodQty?: number;
    ngQty?: number;
    scrapQty?: number;
  }) => {
    const busy = transitionMutation.isPending;
    return (
      <div className="inline-flex flex-wrap items-center justify-end gap-1">
        {wo.status === 'Draft' && canRelease ? (
          <Button
            type="button"
            size="sm"
            variant="default"
            disabled={busy}
            onClick={() =>
              transitionMutation.mutate({ id: wo.id, action: 'release' })
            }
          >
            <Rocket className="mr-1 h-3.5 w-3.5" />
            下达
          </Button>
        ) : null}

        {(wo.status === 'Released' || wo.status === 'InProgress') && canUpdate ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy}
            onClick={() =>
              transitionMutation.mutate({ id: wo.id, action: 'pause' })
            }
          >
            <Pause className="mr-1 h-3.5 w-3.5" />
            暂停
          </Button>
        ) : null}

        {wo.status === 'Paused' && canUpdate ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy}
            onClick={() =>
              transitionMutation.mutate({ id: wo.id, action: 'resume' })
            }
          >
            <Play className="mr-1 h-3.5 w-3.5" />
            恢复
          </Button>
        ) : null}

        {(wo.status === 'Released' ||
          wo.status === 'InProgress' ||
          wo.status === 'Paused' ||
          wo.status === 'Completed') &&
        canClose ? (
          <Button
            type="button"
            size="sm"
            variant="secondary"
            disabled={busy}
            onClick={() =>
              transitionMutation.mutate({ id: wo.id, action: 'close' })
            }
          >
            <Square className="mr-1 h-3.5 w-3.5" />
            关闭
          </Button>
        ) : null}

        {wo.status === 'Closed' && canClose ? (
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy}
            onClick={() => setReopenTarget({ id: wo.id, woNo: wo.woNo })}
          >
            <RotateCcw className="mr-1 h-3.5 w-3.5" />
            重开工单
          </Button>
        ) : null}

        {(wo.status === 'Draft' || wo.status === 'Released') && canUpdate ? (
          <Button
            type="button"
            size="sm"
            variant="ghost"
            disabled={busy}
            onClick={() =>
              transitionMutation.mutate({ id: wo.id, action: 'cancel' })
            }
          >
            <XCircle className="mr-1 h-3.5 w-3.5" />
            取消
          </Button>
        ) : null}
      </div>
    );
  };

  return (
    <div className="space-y-6">
      <PageHeader
        title="生产工单"
        subtitle="基于已审核 BOM 与工艺路线生成不可变工单快照，支持齐套检查、销售订单下推及下达/暂停/恢复/关闭全生命周期管控。"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            {canCreate ? (
              <>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  onClick={() => {
                    setSelectedCandidate(null);
                    setPushQty('');
                    setPushOpen(true);
                  }}
                >
                  <ArrowRightLeft className="mr-1.5 h-3.5 w-3.5" />
                  销售订单下推
                </Button>
                <Button
                  type="button"
                  size="sm"
                  onClick={() => setCreateOpen(true)}
                >
                  <Plus className="mr-1.5 h-3.5 w-3.5" />
                  新建工单
                </Button>
              </>
            ) : null}
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => pageQuery.refetch()}
              disabled={pageQuery.isFetching}
            >
              <RefreshCw
                className={`mr-1.5 h-3.5 w-3.5 ${pageQuery.isFetching ? 'animate-spin' : ''}`}
              />
              刷新
            </Button>
          </div>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-col gap-3 lg:flex-row lg:items-center lg:justify-between">
            <Tabs
              value={statusFilter}
              onValueChange={(v) => {
                setStatusFilter(v);
                setPage(1);
              }}
            >
              <TabsList className="flex-wrap">
                <TabsTrigger value="ALL">全部</TabsTrigger>
                <TabsTrigger value="Draft">草稿</TabsTrigger>
                <TabsTrigger value="Released">已下达</TabsTrigger>
                <TabsTrigger value="InProgress">生产中</TabsTrigger>
                <TabsTrigger value="Paused">已暂停</TabsTrigger>
                <TabsTrigger value="Completed">已完工</TabsTrigger>
                <TabsTrigger value="Closed">已关闭</TabsTrigger>
              </TabsList>
            </Tabs>

            <div className="flex flex-wrap items-center gap-2">
              <div className="w-44">
                <SimpleSelect
                  aria-label="筛选工作中心"
                  value={workCenterFilter}
                  onValueChange={(v) => {
                    setWorkCenterFilter(v);
                    setPage(1);
                  }}
                  options={workCenterOptions}
                  allowClear
                  clearLabel="全部工作中心"
                  className="h-8 text-xs"
                />
              </div>

              <div className="relative w-60">
                <Search className="pointer-events-none absolute top-2.5 left-2.5 h-3.5 w-3.5 text-muted-foreground" />
                <Input
                  value={keywordInput}
                  onChange={(e) => setKeywordInput(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      setPage(1);
                      setAppliedKeyword(keywordInput.trim());
                    }
                  }}
                  placeholder="工单号 / 物料 / 来源单号"
                  className="h-8 pl-8 text-xs"
                />
              </div>
              <Button
                type="button"
                size="sm"
                variant="secondary"
                onClick={() => {
                  setPage(1);
                  setAppliedKeyword(keywordInput.trim());
                }}
              >
                查询
              </Button>
            </div>
          </div>
        </CardHeader>

        <CardContent>
          {pageQuery.isLoading ? (
            <Skeleton className="h-48 w-full" />
          ) : pageQuery.isError ? (
            <Alert variant="destructive">
              <AlertTitle>加载生产工单列表失败</AlertTitle>
              <AlertDescription>
                {pageQuery.error instanceof Error
                  ? pageQuery.error.message
                  : '请检查租户是否开启 MES 模块或稍后重试'}
              </AlertDescription>
            </Alert>
          ) : items.length === 0 ? (
            <div className="flex flex-col items-center justify-center gap-2 rounded-xl border border-dashed py-12 text-center text-sm text-muted-foreground">
              <span>暂无符合条件的生产工单</span>
            </div>
          ) : (
            <div className="space-y-4">
              <div className="overflow-x-auto rounded-lg border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>工单号</TableHead>
                      <TableHead>产品物料</TableHead>
                      <TableHead className="text-right">
                        计划 / 报工良品 / 已入库
                      </TableHead>
                      <TableHead>BOM / 工艺版本</TableHead>
                      <TableHead>工作中心 / 线边仓</TableHead>
                      <TableHead>来源单据</TableHead>
                      <TableHead>计划交期</TableHead>
                      <TableHead>状态</TableHead>
                      <TableHead className="text-right">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {items.map((row: WorkOrderListItemDto) => {
                      const meta = WO_STATUS_META[row.status] ?? {
                        label: row.status,
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={row.id}>
                          <TableCell>
                            <button
                              type="button"
                              onClick={() => setDetailWoId(row.id)}
                              className="font-mono text-xs font-semibold text-primary hover:underline cursor-pointer"
                            >
                              {row.woNo}
                            </button>
                          </TableCell>
                          <TableCell>
                            <div className="text-xs font-medium text-foreground">
                              {row.materialName}
                            </div>
                            <div className="text-[11px] text-muted-foreground">
                              {row.materialCode}
                            </div>
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            <div>
                              <span title="计划量" className="font-semibold">
                                {formatQty(row.planQty)}
                              </span>
                              {' / '}
                              <span
                                title="报工良品"
                                className="text-emerald-600 dark:text-emerald-400"
                              >
                                {formatQty(row.goodQty)}
                              </span>
                              {row.uomName ? ` ${row.uomName}` : ''}
                            </div>
                            <div className="text-[11px] text-muted-foreground">
                              已入库{' '}
                              <span className="font-semibold text-blue-600 dark:text-blue-400">
                                {formatQty(row.receiptedQty ?? 0)}
                              </span>
                            </div>
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            <div>BOM: {row.bomVersion || '-'} ({row.materialCount}项)</div>
                            <div>路线: {row.routingVersion || '-'} ({row.operationCount}步)</div>
                          </TableCell>
                          <TableCell className="text-xs">
                            <div>{row.workCenterName || '-'}</div>
                            {row.lineSideWarehouseName ? (
                              <div className="text-[11px] text-muted-foreground">
                                线边: {row.lineSideWarehouseName}
                              </div>
                            ) : null}
                          </TableCell>
                          <TableCell className="font-mono text-xs text-muted-foreground">
                            {row.sourceNo || '-'}
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {formatDate(row.planEndDate)}
                          </TableCell>
                          <TableCell>
                            <Badge variant={meta.variant}>{meta.label}</Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="inline-flex flex-wrap items-center justify-end gap-1">
                              <Button
                                type="button"
                                size="sm"
                                variant="ghost"
                                onClick={() => setDetailWoId(row.id)}
                              >
                                <Eye className="mr-1 h-3.5 w-3.5" />
                                详情
                              </Button>
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                onClick={() => {
                                  setKitWarehouseId(row.lineSideWarehouseId || '');
                                  setKitWo({ id: row.id, woNo: row.woNo });
                                }}
                              >
                                <ClipboardCheck className="mr-1 h-3.5 w-3.5" />
                                齐套检查
                              </Button>
                              {renderStatusActions(row)}
                            </div>
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </div>

              {totalPages > 1 ? (
                <div className="flex items-center justify-end gap-2 text-xs">
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={page <= 1}
                    onClick={() => setPage((p) => Math.max(1, p - 1))}
                  >
                    上一页
                  </Button>
                  <span className="text-muted-foreground">
                    第 {page} / {totalPages} 页
                  </span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={page >= totalPages}
                    onClick={() => setPage((p) => p + 1)}
                  >
                    下一页
                  </Button>
                </div>
              ) : null}
            </div>
          )}
        </CardContent>
      </Card>

      {/* 新建工单弹窗 */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>新建生产工单</DialogTitle>
            <DialogDescription>
              创建工单时自动匹配当前已审核生效的 BOM 与工艺路线并生成快照。
            </DialogDescription>
          </DialogHeader>

          <div className="grid gap-3 py-1">
            <div className="space-y-1">
              <Label className="text-xs font-semibold">成品 / 半成品物料 *</Label>
              <SimpleSelect
                aria-label="选择生产物料"
                value={createMaterialId}
                onValueChange={setCreateMaterialId}
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} - ${m.name}`,
                }))}
                placeholder="请选择生产物料"
              />
            </div>

            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1">
                <Label htmlFor="wo-plan-qty" className="text-xs font-semibold">
                  计划数量 *
                </Label>
                <Input
                  id="wo-plan-qty"
                  type="number"
                  min="0.0001"
                  step="any"
                  value={createPlanQty}
                  onChange={(e) => setCreatePlanQty(e.target.value)}
                />
              </div>
              <div className="space-y-1">
                <Label htmlFor="wo-priority" className="text-xs font-semibold">
                  优先级（1~999）
                </Label>
                <Input
                  id="wo-priority"
                  type="number"
                  min="1"
                  max="999"
                  value={createPriority}
                  onChange={(e) => setCreatePriority(e.target.value)}
                />
              </div>
            </div>

            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1">
                <Label className="text-xs font-semibold">默认工作中心</Label>
                <SimpleSelect
                  aria-label="选择工作中心"
                  value={createWorkCenterId}
                  onValueChange={setCreateWorkCenterId}
                  options={workCenterOptions}
                  allowClear
                  clearLabel="不指定"
                />
              </div>
              <div className="space-y-1">
                <Label className="text-xs font-semibold">线边仓</Label>
                <SimpleSelect
                  aria-label="选择线边仓"
                  value={createWarehouseId}
                  onValueChange={setCreateWarehouseId}
                  options={(warehousesQuery.data ?? []).map((w) => ({
                    value: w.id,
                    label: `${w.code} - ${w.name}`,
                  }))}
                  allowClear
                  clearLabel="跟随工作中心默认"
                />
              </div>
            </div>

            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1">
                <Label htmlFor="wo-start-date" className="text-xs">
                  计划开工日期
                </Label>
                <Input
                  id="wo-start-date"
                  type="date"
                  value={createPlanStartDate}
                  onChange={(e) => setCreatePlanStartDate(e.target.value)}
                />
              </div>
              <div className="space-y-1">
                <Label htmlFor="wo-end-date" className="text-xs">
                  计划完工日期
                </Label>
                <Input
                  id="wo-end-date"
                  type="date"
                  value={createPlanEndDate}
                  onChange={(e) => setCreatePlanEndDate(e.target.value)}
                />
              </div>
            </div>

            <div className="space-y-1">
              <Label htmlFor="wo-remark" className="text-xs">
                备注
              </Label>
              <Textarea
                id="wo-remark"
                rows={2}
                value={createRemark}
                onChange={(e) => setCreateRemark(e.target.value)}
                placeholder="可选填写排产说明"
              />
            </div>

            {canRelease ? (
              <label className="flex cursor-pointer items-center gap-2 text-xs">
                <Checkbox
                  checked={createReleaseNow}
                  onCheckedChange={(v) => setCreateReleaseNow(Boolean(v))}
                />
                <span>创建后立即下达（校验并固化 BOM/工艺路线快照）</span>
              </label>
            ) : null}
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={
                !createMaterialId ||
                !(Number(createPlanQty) > 0) ||
                createMutation.isPending
              }
              onClick={() => createMutation.mutate()}
            >
              {createMutation.isPending ? '创建中...' : '确认创建'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 销售订单下推工单弹窗 */}
      <Dialog open={pushOpen} onOpenChange={setPushOpen}>
        <DialogContent className="sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>从销售订单下推生产工单</DialogTitle>
            <DialogDescription>
              仅显示已审核且存在未排产余量的销售订单明细行。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            {salesCandidatesQuery.isLoading ? (
              <Skeleton className="h-32 w-full" />
            ) : (salesCandidatesQuery.data ?? []).length === 0 ? (
              <div className="rounded-lg border border-dashed py-8 text-center text-xs text-muted-foreground">
                暂无可下推的已审核销售订单行
              </div>
            ) : (
              <div className="max-h-60 overflow-y-auto rounded-lg border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>销售单号</TableHead>
                      <TableHead>物料</TableHead>
                      <TableHead className="text-right">订单数</TableHead>
                      <TableHead className="text-right">剩余可下推</TableHead>
                      <TableHead className="text-right">选择</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {(salesCandidatesQuery.data ?? []).map((c) => {
                      const active =
                        selectedCandidate?.salesOrderLineId ===
                        c.salesOrderLineId;
                      return (
                        <TableRow
                          key={c.salesOrderLineId}
                          className={active ? 'bg-primary/5' : undefined}
                        >
                          <TableCell className="font-mono text-xs">
                            {c.docNo}
                          </TableCell>
                          <TableCell className="text-xs">
                            {c.materialCode} - {c.materialName}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {formatQty(c.orderQty)} {c.uomName}
                          </TableCell>
                          <TableCell className="text-right font-semibold tabular-nums text-xs text-primary">
                            {formatQty(c.remainingQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            <Button
                              type="button"
                              size="sm"
                              variant={active ? 'default' : 'outline'}
                              onClick={() => {
                                setSelectedCandidate(c);
                                setPushQty(String(c.remainingQty));
                              }}
                            >
                              {active ? '已选' : '选择'}
                            </Button>
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </div>
            )}

            {selectedCandidate ? (
              <div className="grid gap-3 rounded-lg border bg-muted/20 p-3 sm:grid-cols-3">
                <div className="space-y-1">
                  <Label htmlFor="push-plan-qty" className="text-xs font-semibold">
                    下推计划数量 *
                  </Label>
                  <Input
                    id="push-plan-qty"
                    type="number"
                    min="0.0001"
                    max={selectedCandidate.remainingQty}
                    step="any"
                    value={pushQty}
                    onChange={(e) => setPushQty(e.target.value)}
                  />
                </div>
                <div className="space-y-1">
                  <Label className="text-xs">工作中心</Label>
                  <SimpleSelect
                    aria-label="下推工作中心"
                    value={pushWorkCenterId}
                    onValueChange={setPushWorkCenterId}
                    options={workCenterOptions}
                    allowClear
                    clearLabel="不指定"
                  />
                </div>
                <div className="space-y-1">
                  <Label className="text-xs">线边仓</Label>
                  <SimpleSelect
                    aria-label="下推线边仓"
                    value={pushWarehouseId}
                    onValueChange={setPushWarehouseId}
                    options={(warehousesQuery.data ?? []).map((w) => ({
                      value: w.id,
                      label: `${w.code} - ${w.name}`,
                    }))}
                    allowClear
                    clearLabel="跟随工作中心"
                  />
                </div>
              </div>
            ) : null}
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setPushOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={
                !selectedCandidate ||
                !(Number(pushQty) > 0) ||
                pushMutation.isPending
              }
              onClick={() => pushMutation.mutate()}
            >
              {pushMutation.isPending ? '生成中...' : '确认下推生成工单'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 工单详情抽屉：BOM 快照 & 工序展开快照 */}
      <Sheet
        open={Boolean(detailWoId)}
        onOpenChange={(open) => {
          if (!open) setDetailWoId(null);
        }}
      >
        <SheetContent className="w-full overflow-y-auto sm:max-w-3xl">
          <SheetHeader>
            <SheetTitle>
              {detailQuery.data
                ? `工单详情 · ${detailQuery.data.woNo}`
                : '工单详情'}
            </SheetTitle>
            <SheetDescription>
              查看工单基本信息、固化的 BOM 用料快照（mes_wo_material）与工艺路线工序展开表（mes_wo_operation）。
            </SheetDescription>
          </SheetHeader>

          {detailQuery.isLoading ? (
            <Skeleton className="h-64 w-full" />
          ) : detailQuery.isError ? (
            <Alert variant="destructive">
              <AlertTitle>加载工单详情失败</AlertTitle>
              <AlertDescription>
                {detailQuery.error instanceof Error
                  ? detailQuery.error.message
                  : '请稍后重试'}
              </AlertDescription>
            </Alert>
          ) : detailQuery.data ? (
            (() => {
              const detail = detailQuery.data;
              const statusMeta = WO_STATUS_META[detail.status] ?? {
                label: detail.status,
                variant: 'secondary' as const,
              };
              return (
                <div className="space-y-5 pt-2">
                  <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border bg-muted/20 p-3">
                    <div className="space-y-1">
                      <div className="flex items-center gap-2">
                        <span className="font-mono text-sm font-bold">
                          {detail.woNo}
                        </span>
                        <Badge variant={statusMeta.variant}>
                          {statusMeta.label}
                        </Badge>
                      </div>
                      <div className="text-xs text-muted-foreground">
                        {detail.materialCode} · {detail.materialName} · 计划{' '}
                        <span className="font-semibold text-foreground">
                          {formatQty(detail.planQty)} {detail.uomName}
                        </span>
                      </div>
                    </div>

                    <div className="flex flex-wrap items-center gap-1.5">
                      <Button
                        type="button"
                        size="sm"
                        variant="outline"
                        onClick={() => {
                          setKitWarehouseId(detail.lineSideWarehouseId || '');
                          setKitWo({ id: detail.id, woNo: detail.woNo });
                        }}
                      >
                        <ClipboardCheck className="mr-1 h-3.5 w-3.5" />
                        齐套检查
                      </Button>
                      {renderStatusActions(detail)}
                    </div>
                  </div>

                  <div className="grid grid-cols-2 gap-3 rounded-lg border p-3 text-xs sm:grid-cols-5">
                    <div>
                      <div className="text-muted-foreground">BOM 版本</div>
                      <div className="mt-0.5 font-medium">
                        {detail.bomVersion || '-'}
                      </div>
                    </div>
                    <div>
                      <div className="text-muted-foreground">工艺路线版本</div>
                      <div className="mt-0.5 font-medium">
                        {detail.routingVersion || '-'}
                      </div>
                    </div>
                    <div>
                      <div className="text-muted-foreground">工作中心 / 线边仓</div>
                      <div className="mt-0.5 font-medium">
                        {detail.workCenterName || '-'}
                        {detail.lineSideWarehouseName
                          ? ` / ${detail.lineSideWarehouseName}`
                          : ''}
                      </div>
                    </div>
                    <div>
                      <div className="text-muted-foreground">已入库数量</div>
                      <div className="mt-0.5 font-semibold tabular-nums text-blue-600 dark:text-blue-400">
                        {formatQty(detail.receiptedQty ?? 0)}
                        {detail.uomName ? ` ${detail.uomName}` : ''}
                      </div>
                    </div>
                    <div>
                      <div className="text-muted-foreground">
                        完工 / 报工良品 / 不良 / 报废
                      </div>
                      <div className="mt-0.5 font-medium tabular-nums">
                        {formatQty(detail.completedQty)} / {formatQty(detail.goodQty)} /{' '}
                        {formatQty(detail.ngQty)} / {formatQty(detail.scrapQty)}
                      </div>
                    </div>
                  </div>

                  <Tabs defaultValue="materials">
                    <TabsList>
                      <TabsTrigger value="materials">
                        BOM 用料快照 ({detail.materials.length})
                      </TabsTrigger>
                      <TabsTrigger value="operations">
                        工序展开表 ({detail.operations.length})
                      </TabsTrigger>
                    </TabsList>

                    <TabsContent value="materials" className="pt-2">
                      {detail.materials.length === 0 ? (
                        <div className="rounded-lg border border-dashed py-8 text-center text-xs text-muted-foreground">
                          暂无 BOM 用料快照
                        </div>
                      ) : (
                        <div className="overflow-x-auto rounded-lg border">
                          <Table>
                            <TableHeader>
                              <TableRow>
                                <TableHead>行号</TableHead>
                                <TableHead>子件物料</TableHead>
                                <TableHead className="text-right">单位用量</TableHead>
                                <TableHead className="text-right">损耗率</TableHead>
                                <TableHead className="text-right">应领量</TableHead>
                                <TableHead className="text-right">已领 / 退料</TableHead>
                                <TableHead>发料方式</TableHead>
                                <TableHead>替代料</TableHead>
                              </TableRow>
                            </TableHeader>
                            <TableBody>
                              {detail.materials.map((m) => (
                                <TableRow key={m.id}>
                                  <TableCell className="text-xs">{m.lineNo}</TableCell>
                                  <TableCell>
                                    <div className="text-xs font-medium">
                                      {m.materialName}
                                    </div>
                                    <div className="text-[11px] text-muted-foreground">
                                      {m.materialCode}
                                    </div>
                                  </TableCell>
                                  <TableCell className="text-right tabular-nums text-xs">
                                    {formatQty(m.unitQty)} {m.uomName}
                                  </TableCell>
                                  <TableCell className="text-right tabular-nums text-xs">
                                    {(m.scrapRate * 100).toFixed(1)}%
                                  </TableCell>
                                  <TableCell className="text-right font-semibold tabular-nums text-xs">
                                    {formatQty(m.requiredQty)}
                                  </TableCell>
                                  <TableCell className="text-right tabular-nums text-xs">
                                    {formatQty(m.issuedQty)} / {formatQty(m.returnedQty)}
                                  </TableCell>
                                  <TableCell>
                                    <Badge
                                      variant={
                                        m.issueMode === 'backflush'
                                          ? 'indigo'
                                          : 'secondary'
                                      }
                                    >
                                      {m.issueMode === 'backflush' ? '倒扣' : '领料'}
                                    </Badge>
                                  </TableCell>
                                  <TableCell className="text-xs text-muted-foreground">
                                    {m.substitutes.length > 0
                                      ? m.substitutes
                                          .map(
                                            (s) =>
                                              `${s.substituteMaterialCode}(P${s.priority}*${formatQty(s.ratio)})`,
                                          )
                                          .join(', ')
                                      : '-'}
                                  </TableCell>
                                </TableRow>
                              ))}
                            </TableBody>
                          </Table>
                        </div>
                      )}
                    </TabsContent>

                    <TabsContent value="operations" className="pt-2">
                      {detail.operations.length === 0 ? (
                        <div className="rounded-lg border border-dashed py-8 text-center text-xs text-muted-foreground">
                          暂无工艺路线工序快照
                        </div>
                      ) : (
                        <div className="overflow-x-auto rounded-lg border">
                          <Table>
                            <TableHeader>
                              <TableRow>
                                <TableHead>工序号</TableHead>
                                <TableHead>工序</TableHead>
                                <TableHead>工作中心</TableHead>
                                <TableHead>检验点</TableHead>
                                <TableHead className="text-right">准备/加工(分)</TableHead>
                                <TableHead className="text-right">计划 / 良品 / 不良</TableHead>
                                <TableHead>状态</TableHead>
                              </TableRow>
                            </TableHeader>
                            <TableBody>
                              {detail.operations.map((op) => {
                                const opMeta = OP_STATUS_META[op.status] ?? {
                                  label: op.status,
                                  variant: 'secondary' as const,
                                };
                                return (
                                  <TableRow key={op.id}>
                                    <TableCell className="font-mono text-xs font-semibold">
                                      {op.stepSeq}
                                    </TableCell>
                                    <TableCell>
                                      <div className="text-xs font-medium">
                                        {op.operationName}
                                      </div>
                                      <div className="text-[11px] text-muted-foreground">
                                        {op.operationCode}
                                      </div>
                                    </TableCell>
                                    <TableCell className="text-xs">
                                      {op.workCenterName || '-'}
                                    </TableCell>
                                    <TableCell className="text-xs">
                                      {QC_CHECKPOINT_LABEL[op.qcCheckpointType] ??
                                        op.qcCheckpointType}
                                    </TableCell>
                                    <TableCell className="text-right tabular-nums text-xs">
                                      {formatQty(op.setupMinutes)} / {formatQty(op.runMinutes)}
                                    </TableCell>
                                    <TableCell className="text-right tabular-nums text-xs">
                                      {formatQty(op.planQty)} /{' '}
                                      <span className="text-emerald-600 dark:text-emerald-400">
                                        {formatQty(op.goodQty)}
                                      </span>{' '}
                                      /{' '}
                                      <span className="text-rose-600 dark:text-rose-400">
                                        {formatQty(op.ngQty)}
                                      </span>
                                    </TableCell>
                                    <TableCell>
                                      <Badge variant={opMeta.variant}>
                                        {opMeta.label}
                                      </Badge>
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
              );
            })()
          ) : null}
        </SheetContent>
      </Sheet>

      {/* 齐套检查弹窗（高亮缺料行） */}
      <Dialog
        open={Boolean(kitWo)}
        onOpenChange={(open) => {
          if (!open) setKitWo(null);
        }}
      >
        <DialogContent className="sm:max-w-3xl">
          <DialogHeader>
            <DialogTitle>工单齐套检查 · {kitWo?.woNo}</DialogTitle>
            <DialogDescription>
              对比尚需领料量（应领 − 已领 + 已退）与库存现存可用量（在库 − 锁定 − 预留）。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-2">
                <Label className="text-xs whitespace-nowrap">检查仓库范围</Label>
                <div className="w-56">
                  <SimpleSelect
                    aria-label="齐套检查仓库"
                    value={kitWarehouseId}
                    onValueChange={setKitWarehouseId}
                    options={(warehousesQuery.data ?? []).map((w) => ({
                      value: w.id,
                      label: `${w.code} - ${w.name}`,
                    }))}
                    allowClear
                    clearLabel="全部仓库合计"
                    className="h-8 text-xs"
                  />
                </div>
              </div>

              {kitCheckQuery.data ? (
                <div className="flex items-center gap-2 text-xs">
                  <Badge
                    variant={
                      kitCheckQuery.data.isAllKitted
                        ? 'success'
                        : 'destructive'
                    }
                  >
                    {kitCheckQuery.data.isAllKitted ? (
                      <>
                        <CheckCircle2 className="mr-1 h-3 w-3" />
                        全部齐套
                      </>
                    ) : (
                      <>
                        <AlertTriangle className="mr-1 h-3 w-3" />
                        存在缺料 ({kitCheckQuery.data.shortageLines} 项)
                      </>
                    )}
                  </Badge>
                  <span className="font-semibold tabular-nums">
                    齐套率 {(kitCheckQuery.data.overallKitRate * 100).toFixed(1)}%
                  </span>
                </div>
              ) : null}
            </div>

            {kitCheckQuery.isLoading ? (
              <Skeleton className="h-40 w-full" />
            ) : kitCheckQuery.isError ? (
              <Alert variant="destructive">
                <AlertTitle>齐套检查失败</AlertTitle>
                <AlertDescription>
                  {kitCheckQuery.error instanceof Error
                    ? kitCheckQuery.error.message
                    : '请稍后重试'}
                </AlertDescription>
              </Alert>
            ) : kitCheckQuery.data ? (
              kitCheckQuery.data.lines.length === 0 ? (
                <div className="rounded-lg border border-dashed py-8 text-center text-xs text-muted-foreground">
                  该工单暂无 BOM 用料行
                </div>
              ) : (
                <div className="max-h-80 overflow-y-auto rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>行号</TableHead>
                        <TableHead>子件物料</TableHead>
                        <TableHead className="text-right">尚需领料</TableHead>
                        <TableHead className="text-right">库存可用</TableHead>
                        <TableHead className="text-right">缺口数量</TableHead>
                        <TableHead className="text-right">行齐套率</TableHead>
                        <TableHead>齐套状态</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {kitCheckQuery.data.lines.map((line) => (
                        <TableRow
                          key={line.workOrderMaterialId}
                          data-shortage={!line.isKitted ? 'true' : 'false'}
                          className={
                            !line.isKitted
                              ? 'bg-rose-50/80 hover:bg-rose-50 dark:bg-rose-950/30'
                              : undefined
                          }
                        >
                          <TableCell className="text-xs">{line.lineNo}</TableCell>
                          <TableCell>
                            <div className="text-xs font-medium">
                              {line.materialName}
                            </div>
                            <div className="text-[11px] text-muted-foreground">
                              {line.materialCode}
                            </div>
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {formatQty(line.stillRequiredQty)} {line.uomName}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {formatQty(line.availableQty)}
                          </TableCell>
                          <TableCell
                            className={`text-right font-semibold tabular-nums text-xs ${
                              !line.isKitted
                                ? 'text-rose-600 dark:text-rose-400'
                                : 'text-muted-foreground'
                            }`}
                          >
                            {formatQty(line.shortageQty)}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {(line.kitRate * 100).toFixed(1)}%
                          </TableCell>
                          <TableCell>
                            <Badge
                              variant={line.isKitted ? 'success' : 'destructive'}
                            >
                              {line.isKitted ? '齐套' : '缺料'}
                            </Badge>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              )
            ) : null}
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setKitWo(null)}
            >
              关闭
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(reopenTarget)}
        onOpenChange={(open) => {
          if (!open) setReopenTarget(null);
        }}
        title="确认重开工单"
        description={
          reopenTarget
            ? `确定要重开已关闭工单「${reopenTarget.woNo}」吗？系统将按实际完工与报工/领料进度恢复为对应执行状态。`
            : ''
        }
        confirmText="确认重开"
        variant="default"
        loading={transitionMutation.isPending}
        onConfirm={async () => {
          if (!reopenTarget) return;
          await transitionMutation.mutateAsync({
            id: reopenTarget.id,
            action: 'reopen',
          });
        }}
      />
    </div>
  );
}

export default WorkOrdersPage;
