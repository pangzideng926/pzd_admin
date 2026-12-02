import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircle2,
  ExternalLink,
  Gavel,
  RefreshCw,
  Search,
  ShieldAlert,
  Trash2,
  Undo2,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardHeader,
} from '@/components/ui/card';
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
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { inventoryMasterDataApi } from '@/features/inventory/api';
import { qualityNonconformingApi } from './api';
import type {
  NonconformingDisposition,
  NonconformingReviewDto,
} from './types';

const DISPOSITION_META: Record<
  NonconformingDisposition,
  { label: string; desc: string; docHint: string }
> = {
  return: {
    label: '退货处理',
    desc: '生成采购退货单，执行后从质量冻结区直接退回供应商并扣减冻结库存。',
    docHint: '生成「采购退货单 (pur_return)」',
  },
  concession: {
    label: '让步接收',
    desc: '释放质量冻结并生成让步采购入库单，审核后转为正常可用库存。',
    docHint: '生成「采购入库单 (pur_receipt · 让步接收)」',
  },
  scrap: {
    label: '报废核销',
    desc: '生成库存报废单，审核执行后直接核销质量冻结区的不合格品。',
    docHint: '生成「库存报废单 (inv_scrap)」',
  },
};

const STATUS_BADGE_MAP: Record<
  string,
  { label: string; variant: 'warning' | 'success' | 'secondary' }
> = {
  pending: { label: '质量冻结·待评审', variant: 'warning' },
  disposed: { label: '已评审处置', variant: 'success' },
  cancelled: { label: '已取消', variant: 'secondary' },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(2).replace(/\.?0+$/, '');
}

export default function QualityNonconformingPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canDispose = hasPermission('qm:review:dispose');

  const [statusTab, setStatusTab] = useState<'pending' | 'disposed' | 'all'>('pending');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  const [activeReview, setActiveReview] = useState<NonconformingReviewDto | null>(null);
  const [disposition, setDisposition] = useState<NonconformingDisposition>('return');
  const [reason, setReason] = useState('');
  const [targetWarehouseId, setTargetWarehouseId] = useState('');
  const [targetLocationId, setTargetLocationId] = useState('');

  const pageQuery = useQuery({
    queryKey: ['quality-nonconforming', statusTab, appliedKeyword, page, pageSize],
    queryFn: () =>
      qualityNonconformingApi.getPage({
        page,
        pageSize,
        ...(statusTab !== 'all' ? { status: statusTab } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const warehousesQuery = useQuery({
    queryKey: ['qm-mrb-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
    enabled: Boolean(activeReview) && disposition === 'concession',
  });

  const locationsQuery = useQuery({
    queryKey: ['qm-mrb-locations'],
    queryFn: () => inventoryMasterDataApi.listLocations(),
    enabled: Boolean(activeReview) && disposition === 'concession',
  });

  const filteredLocations = useMemo(() => {
    const all = locationsQuery.data ?? [];
    if (!targetWarehouseId) return all;
    return all.filter((l) => l.warehouseId === targetWarehouseId);
  }, [locationsQuery.data, targetWarehouseId]);

  const disposeMutation = useMutation({
    mutationFn: () => {
      if (!activeReview) throw new Error('未选择评审记录');
      return qualityNonconformingApi.dispose(activeReview.id, {
        disposition,
        reason: reason.trim(),
        ...(disposition === 'concession' && targetWarehouseId
          ? { targetWarehouseId }
          : {}),
        ...(disposition === 'concession' && targetLocationId
          ? { targetLocationId }
          : {}),
      });
    },
    onSuccess: async (updated) => {
      toast.success(
        `评审已完成：已生成${updated.resultDocTypeName || '处置单据'}「${updated.resultDocNo}」`,
      );
      setActiveReview(null);
      setReason('');
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['quality-nonconforming'] }),
        queryClient.invalidateQueries({ queryKey: ['dashboard-overview'] }),
      ]);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '评审处置失败');
    },
  });

  const openDisposeDialog = (row: NonconformingReviewDto) => {
    setActiveReview(row);
    setDisposition('return');
    setReason('');
    setTargetWarehouseId(row.warehouseId);
    setTargetLocationId(row.locationId);
  };

  const data = pageQuery.data;
  const items = data?.items ?? [];
  const totalPages = Math.max(1, Math.ceil((data?.total ?? 0) / pageSize));

  return (
    <div className="space-y-6">
      <PageHeader
        title="不合格品冻结与评审"
        subtitle="来料检验不合格数量自动转入质量冻结区并生成待办；评审后可选择退货、让步接收或报废并自动生成对应单据。"
        actions={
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
        }
      />

      {/* 顶部概览卡 */}
      <div className="grid gap-4 sm:grid-cols-2">
        <Card>
          <CardContent className="flex items-center justify-between pt-5">
            <div>
              <div className="text-xs text-muted-foreground">质量冻结·待评审</div>
              <div className="mt-1 text-2xl font-bold tabular-nums text-rose-600 dark:text-rose-400">
                {data?.pendingCount ?? 0}
              </div>
            </div>
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-rose-500/10 text-rose-600 dark:text-rose-400">
              <ShieldAlert className="h-5 w-5" />
            </div>
          </CardContent>
        </Card>
        <Card>
          <CardContent className="flex items-center justify-between pt-5">
            <div>
              <div className="text-xs text-muted-foreground">已评审处置</div>
              <div className="mt-1 text-2xl font-bold tabular-nums text-emerald-600 dark:text-emerald-400">
                {data?.disposedCount ?? 0}
              </div>
            </div>
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/10 text-emerald-600 dark:text-emerald-400">
              <CheckCircle2 className="h-5 w-5" />
            </div>
          </CardContent>
        </Card>
      </div>

      {/* 列表卡片 */}
      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-col gap-3 md:flex-row md:items-center md:justify-between">
            <Tabs
              value={statusTab}
              onValueChange={(v) => {
                setStatusTab(v as 'pending' | 'disposed' | 'all');
                setPage(1);
              }}
            >
              <TabsList>
                <TabsTrigger value="pending" className="gap-1.5">
                  待评审
                  <Badge variant={(data?.pendingCount ?? 0) > 0 ? 'destructive' : 'secondary'}>
                    {data?.pendingCount ?? 0}
                  </Badge>
                </TabsTrigger>
                <TabsTrigger value="disposed">已处置</TabsTrigger>
                <TabsTrigger value="all">全部记录</TabsTrigger>
              </TabsList>
            </Tabs>

            <div className="flex items-center gap-2">
              <div className="relative w-64">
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
                  placeholder="评审号 / IQC单号 / 物料 / 批次"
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
              <AlertTitle>加载不合格品评审记录失败</AlertTitle>
              <AlertDescription>
                {pageQuery.error instanceof Error
                  ? pageQuery.error.message
                  : '请稍后重试'}
              </AlertDescription>
            </Alert>
          ) : items.length === 0 ? (
            <div className="flex flex-col items-center justify-center gap-2 rounded-xl border border-dashed py-12 text-center text-sm text-muted-foreground">
              <CheckCircle2 className="h-8 w-8 text-emerald-500" />
              <span>当前筛选条件下暂无不合格品评审记录</span>
            </div>
          ) : (
            <div className="space-y-4">
              <div className="overflow-x-auto rounded-lg border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>评审单号</TableHead>
                      <TableHead>来源 IQC</TableHead>
                      <TableHead>物料与批次</TableHead>
                      <TableHead>冻结仓位</TableHead>
                      <TableHead className="text-right">冻结数量</TableHead>
                      <TableHead>不良说明</TableHead>
                      <TableHead>状态 / 处置单据</TableHead>
                      <TableHead className="text-right">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {items.map((row) => {
                      const statusMeta = STATUS_BADGE_MAP[row.status] ?? {
                        label: row.status,
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={row.id}>
                          <TableCell className="font-mono text-xs font-medium">
                            {row.reviewNo}
                          </TableCell>
                          <TableCell>
                            <button
                              type="button"
                              onClick={() => navigate(`/lc/pur_iqc/${row.iqcId}`)}
                              className="inline-flex items-center gap-1 font-mono text-xs text-primary hover:underline cursor-pointer"
                            >
                              {row.iqcDocNo}
                              <ExternalLink className="h-3 w-3" />
                            </button>
                          </TableCell>
                          <TableCell>
                            <div className="text-xs font-medium text-foreground">
                              {row.materialName}
                            </div>
                            <div className="text-[11px] text-muted-foreground">
                              {row.materialCode}
                              {row.lotNo ? ` · 批号 ${row.lotNo}` : ''}
                            </div>
                          </TableCell>
                          <TableCell className="text-xs">
                            {row.warehouseName} / {row.locationName}
                          </TableCell>
                          <TableCell className="text-right font-semibold tabular-nums text-rose-600 dark:text-rose-400">
                            {formatQty(row.qty)}
                            {row.uomName ? ` ${row.uomName}` : ''}
                          </TableCell>
                          <TableCell className="max-w-52 truncate text-xs text-muted-foreground">
                            {row.defectDesc || '-'}
                          </TableCell>
                          <TableCell>
                            <div className="space-y-1">
                              <Badge variant={statusMeta.variant}>
                                {statusMeta.label}
                              </Badge>
                              {row.resultDocNo && row.resultDocPath ? (
                                <div>
                                  <button
                                    type="button"
                                    onClick={() => navigate(row.resultDocPath!)}
                                    className="inline-flex items-center gap-1 text-xs text-primary hover:underline cursor-pointer"
                                  >
                                    {row.resultDocTypeName}：{row.resultDocNo}
                                    <ExternalLink className="h-3 w-3" />
                                  </button>
                                </div>
                              ) : null}
                            </div>
                          </TableCell>
                          <TableCell className="text-right">
                            {row.status === 'pending' && canDispose ? (
                              <Button
                                type="button"
                                size="sm"
                                onClick={() => openDisposeDialog(row)}
                              >
                                <Gavel className="mr-1 h-3.5 w-3.5" />
                                评审处置
                              </Button>
                            ) : row.resultDocPath ? (
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                onClick={() => navigate(row.resultDocPath!)}
                              >
                                查看单据
                              </Button>
                            ) : (
                              <span className="text-xs text-muted-foreground">-</span>
                            )}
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

      {/* 三选一评审处置弹窗 */}
      <Dialog
        open={Boolean(activeReview)}
        onOpenChange={(open) => {
          if (!open) setActiveReview(null);
        }}
      >
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>不合格品评审处置</DialogTitle>
            <DialogDescription>
              {activeReview
                ? `评审单 ${activeReview.reviewNo} · ${activeReview.materialName}（冻结数量 ${formatQty(activeReview.qty)}）`
                : ''}
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4 py-1">
            <div className="space-y-2">
              <Label className="text-xs font-semibold">选择处置结论（三选一）</Label>
              <RadioGroup
                value={disposition}
                onValueChange={(v) =>
                  setDisposition(v as NonconformingDisposition)
                }
                className="space-y-2"
              >
                <label className="flex cursor-pointer items-start gap-3 rounded-lg border p-3 hover:bg-muted/30">
                  <RadioGroupItem value="return" id="disp-return" className="mt-0.5" />
                  <div className="space-y-0.5 text-xs">
                    <div className="flex items-center gap-1.5 font-semibold text-foreground">
                      <Undo2 className="h-3.5 w-3.5 text-amber-600" />
                      {DISPOSITION_META.return.label}
                    </div>
                    <p className="text-muted-foreground">
                      {DISPOSITION_META.return.desc}
                    </p>
                  </div>
                </label>

                <label className="flex cursor-pointer items-start gap-3 rounded-lg border p-3 hover:bg-muted/30">
                  <RadioGroupItem
                    value="concession"
                    id="disp-concession"
                    className="mt-0.5"
                  />
                  <div className="space-y-0.5 text-xs">
                    <div className="flex items-center gap-1.5 font-semibold text-foreground">
                      <CheckCircle2 className="h-3.5 w-3.5 text-emerald-600" />
                      {DISPOSITION_META.concession.label}
                    </div>
                    <p className="text-muted-foreground">
                      {DISPOSITION_META.concession.desc}
                    </p>
                  </div>
                </label>

                <label className="flex cursor-pointer items-start gap-3 rounded-lg border p-3 hover:bg-muted/30">
                  <RadioGroupItem value="scrap" id="disp-scrap" className="mt-0.5" />
                  <div className="space-y-0.5 text-xs">
                    <div className="flex items-center gap-1.5 font-semibold text-foreground">
                      <Trash2 className="h-3.5 w-3.5 text-rose-600" />
                      {DISPOSITION_META.scrap.label}
                    </div>
                    <p className="text-muted-foreground">
                      {DISPOSITION_META.scrap.desc}
                    </p>
                  </div>
                </label>
              </RadioGroup>
            </div>

            {disposition === 'concession' ? (
              <div className="grid gap-3 rounded-lg border bg-muted/20 p-3 sm:grid-cols-2">
                <div className="space-y-1">
                  <Label className="text-xs">让步入库目标仓库</Label>
                  <SimpleSelect
                    aria-label="让步入库目标仓库"
                    value={targetWarehouseId}
                    onValueChange={(nextWh) => {
                      setTargetWarehouseId(nextWh);
                      setTargetLocationId('');
                    }}
                    options={(warehousesQuery.data ?? []).map((w) => ({
                      value: w.id,
                      label: `${w.code} - ${w.name}`,
                    }))}
                    placeholder="默认原冻结仓库"
                    className="h-8 text-xs"
                  />
                </div>
                <div className="space-y-1">
                  <Label className="text-xs">让步入库目标库位</Label>
                  <SimpleSelect
                    aria-label="让步入库目标库位"
                    value={targetLocationId}
                    onValueChange={setTargetLocationId}
                    options={filteredLocations.map((l) => ({
                      value: l.id,
                      label: `${l.code} - ${l.name}`,
                    }))}
                    placeholder="默认原冻结库位"
                    className="h-8 text-xs"
                  />
                </div>
              </div>
            ) : null}

            <div className="space-y-1.5">
              <Label htmlFor="mrb-reason" className="text-xs font-semibold">
                评审意见 / 原因说明 *
              </Label>
              <Textarea
                id="mrb-reason"
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                rows={3}
                placeholder={`请填写判定原因（将写入${DISPOSITION_META[disposition].docHint}）`}
              />
            </div>
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setActiveReview(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={!reason.trim() || disposeMutation.isPending}
              onClick={() => disposeMutation.mutate()}
            >
              {disposeMutation.isPending ? '正在生成单据...' : '确认评审并生成单据'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
