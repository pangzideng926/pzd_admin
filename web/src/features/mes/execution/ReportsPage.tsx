import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircle2,
  Play,
  RefreshCw,
  RotateCcw,
  Search,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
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
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { mesWorkCenterApi, mesWorkOrderApi } from '@/features/mes/api';
import { mesReportApi } from './api';
import type { MesReportDto } from './types';

const ACTION_META: Record<
  string,
  { label: string; variant: 'info' | 'success' | 'destructive' }
> = {
  start: { label: '开工', variant: 'info' },
  complete: { label: '完工报工', variant: 'success' },
  reverse: { label: '冲回记录', variant: 'destructive' },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export function ReportsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:report:create');
  const canReverse = hasPermission('mes:report:reverse');

  const [actionFilter, setActionFilter] = useState('ALL');
  const [workCenterFilter, setWorkCenterFilter] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 20;

  // 新建开工/完工报工弹窗
  const [dialogMode, setDialogMode] = useState<'start' | 'complete' | null>(null);
  const [selectedWoId, setSelectedWoId] = useState('');
  const [selectedOpId, setSelectedOpId] = useState('');
  const [goodQty, setGoodQty] = useState('1');
  const [ngQty, setNgQty] = useState('0');
  const [scrapQty, setScrapQty] = useState('0');
  const [workMinutes, setWorkMinutes] = useState('30');
  const [barcodeCode, setBarcodeCode] = useState('');
  const [defectReason, setDefectReason] = useState('');
  const [remark, setRemark] = useState('');

  // 撤销冲回弹窗
  const [reverseTarget, setReverseTarget] = useState<MesReportDto | null>(null);
  const [reverseReason, setReverseReason] = useState('');

  const reportsQuery = useQuery({
    queryKey: [
      'mes-reports',
      actionFilter,
      workCenterFilter,
      appliedKeyword,
      page,
      pageSize,
    ],
    queryFn: () =>
      mesReportApi.getPage({
        page,
        pageSize,
        ...(actionFilter !== 'ALL' ? { actionType: actionFilter } : {}),
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const workOrdersQuery = useQuery({
    queryKey: ['mes-work-orders-executable'],
    queryFn: () => mesWorkOrderApi.getPage({ page: 1, pageSize: 100 }),
    enabled: dialogMode !== null,
  });

  const selectedWoDetailQuery = useQuery({
    queryKey: ['mes-work-order-detail', selectedWoId],
    queryFn: () => mesWorkOrderApi.getById(selectedWoId),
    enabled: Boolean(selectedWoId) && dialogMode !== null,
  });

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['mes-reports'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-work-orders'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-board-overview'] }),
    ]);
  };

  const startMutation = useMutation({
    mutationFn: () =>
      mesReportApi.start({
        workOrderId: selectedWoId,
        woOperationId: selectedOpId || undefined,
        remark: remark.trim() || undefined,
      }),
    onSuccess: async (created) => {
      toast.success(`开工流水「${created.reportNo}」已记录`);
      setDialogMode(null);
      setRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '开工登记失败');
    },
  });

  const completeMutation = useMutation({
    mutationFn: () =>
      mesReportApi.complete({
        workOrderId: selectedWoId,
        woOperationId: selectedOpId || undefined,
        goodQty: Number(goodQty) || 0,
        ngQty: Number(ngQty) || 0,
        scrapQty: Number(scrapQty) || 0,
        workMinutes: Number(workMinutes) || 0,
        barcodeCode: barcodeCode.trim() || undefined,
        defectReason: defectReason.trim() || undefined,
        remark: remark.trim() || undefined,
      }),
    onSuccess: async (created) => {
      toast.success(`完工报工「${created.reportNo}」已结算`);
      setDialogMode(null);
      setBarcodeCode('');
      setDefectReason('');
      setRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '完工报工失败');
    },
  });

  const reverseMutation = useMutation({
    mutationFn: () => {
      if (!reverseTarget) throw new Error('请选择报工记录');
      return mesReportApi.reverse(reverseTarget.id, reverseReason.trim() || undefined);
    },
    onSuccess: async (rev) => {
      toast.success(`已生成冲回记录「${rev.reportNo}」，原记录已标记为已撤销`);
      setReverseTarget(null);
      setReverseReason('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '撤销冲回失败');
    },
  });

  const items = reportsQuery.data?.items ?? [];
  const totalPages = Math.max(1, Math.ceil((reportsQuery.data?.total ?? 0) / pageSize));

  const executableWos = (workOrdersQuery.data?.items ?? []).filter(
    (w) => w.status === 'Released' || w.status === 'InProgress',
  );
  const woOps = selectedWoDetailQuery.data?.operations ?? [];

  return (
    <div className="space-y-4">
      <PageHeader
        title="生产报工记录与冲回"
        subtitle="完整追溯开工、完工报工与负数冲回流水；撤销不覆盖原记录，统一结算回写工单工序进度"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="outline" size="sm" onClick={() => void refreshAll()}>
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            {canCreate ? (
              <>
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={() => setDialogMode('start')}
                >
                  <Play className="mr-1.5 h-4 w-4" />
                  开工登记
                </Button>
                <Button size="sm" onClick={() => setDialogMode('complete')}>
                  <CheckCircle2 className="mr-1.5 h-4 w-4" />
                  完工报工
                </Button>
              </>
            ) : null}
          </div>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-2">
            <div className="w-40">
              <SimpleSelect
                aria-label="筛选报工动作"
                value={actionFilter}
                onValueChange={(v) => {
                  setActionFilter(v);
                  setPage(1);
                }}
                options={[
                  { value: 'ALL', label: '全部动作' },
                  { value: 'start', label: '开工' },
                  { value: 'complete', label: '完工报工' },
                  { value: 'reverse', label: '冲回记录' },
                ]}
              />
            </div>

            <div className="w-52">
              <SimpleSelect
                aria-label="筛选工作中心"
                allowClear
                clearLabel="全部工作中心"
                placeholder="全部工作中心"
                value={workCenterFilter}
                onValueChange={(v) => {
                  setWorkCenterFilter(v);
                  setPage(1);
                }}
                options={(workCentersQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.code} · ${w.name}`,
                }))}
              />
            </div>

            <div className="relative w-64">
              <Search className="pointer-events-none absolute top-2.5 left-2.5 h-4 w-4 text-muted-foreground" />
              <Input
                className="pl-8"
                placeholder="搜报工号 / 工单号 / 条码 / 不良"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    setAppliedKeyword(keywordInput.trim());
                    setPage(1);
                  }
                }}
              />
            </div>
            <Button
              variant="secondary"
              size="sm"
              onClick={() => {
                setAppliedKeyword(keywordInput.trim());
                setPage(1);
              }}
            >
              查询
            </Button>
          </div>
        </CardHeader>

        <CardContent>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>报工单号</TableHead>
                <TableHead>动作</TableHead>
                <TableHead>工单 / 工序</TableHead>
                <TableHead>工作中心</TableHead>
                <TableHead>操作员</TableHead>
                <TableHead className="text-right">良品</TableHead>
                <TableHead className="text-right">不良</TableHead>
                <TableHead className="text-right">报废</TableHead>
                <TableHead className="text-right">工时(分)</TableHead>
                <TableHead>条码 / 不良原因</TableHead>
                <TableHead>状态</TableHead>
                <TableHead className="text-right">操作</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {items.length === 0 ? (
                <TableRow>
                  <TableCell colSpan={12} className="text-center text-muted-foreground py-8">
                    暂无报工记录
                  </TableCell>
                </TableRow>
              ) : (
                items.map((r) => {
                  const meta = ACTION_META[r.actionType] ?? {
                    label: r.actionType,
                    variant: 'info' as const,
                  };
                  const canReverseRow =
                    canReverse && r.actionType === 'complete' && !r.isReversed;
                  return (
                    <TableRow key={r.id}>
                      <TableCell className="font-mono text-xs font-semibold">
                        {r.reportNo}
                      </TableCell>
                      <TableCell>
                        <Badge variant={meta.variant}>{meta.label}</Badge>
                      </TableCell>
                      <TableCell>
                        <div className="font-medium">{r.woNo}</div>
                        <div className="text-xs text-muted-foreground">
                          [{r.stepSeq}] {r.operationName}
                        </div>
                      </TableCell>
                      <TableCell>{r.workCenterName || '-'}</TableCell>
                      <TableCell>{r.operatorName}</TableCell>
                      <TableCell className="text-right font-semibold">
                        {formatQty(r.goodQty)}
                      </TableCell>
                      <TableCell className="text-right">{formatQty(r.ngQty)}</TableCell>
                      <TableCell className="text-right">{formatQty(r.scrapQty)}</TableCell>
                      <TableCell className="text-right">{r.workMinutes}</TableCell>
                      <TableCell className="max-w-44 truncate text-xs">
                        {[r.barcodeCode, r.defectReason].filter(Boolean).join(' · ') || '-'}
                      </TableCell>
                      <TableCell>
                        {r.isReversed ? (
                          <Badge variant="outline">已撤销</Badge>
                        ) : r.reversalOfId ? (
                          <Badge variant="destructive">反向冲回</Badge>
                        ) : (
                          <Badge variant="secondary">有效</Badge>
                        )}
                      </TableCell>
                      <TableCell className="text-right">
                        {canReverseRow ? (
                          <Button
                            variant="ghost"
                            size="sm"
                            aria-label={`撤销报工 ${r.reportNo}`}
                            onClick={() => setReverseTarget(r)}
                          >
                            <RotateCcw className="mr-1 h-3.5 w-3.5 text-destructive" />
                            撤销
                          </Button>
                        ) : null}
                      </TableCell>
                    </TableRow>
                  );
                })
              )}
            </TableBody>
          </Table>

          <div className="mt-3 flex items-center justify-between text-xs text-muted-foreground">
            <span>共 {reportsQuery.data?.total ?? 0} 条记录</span>
            <div className="flex items-center gap-2">
              <Button
                variant="outline"
                size="sm"
                disabled={page <= 1}
                onClick={() => setPage((p) => Math.max(1, p - 1))}
              >
                上一页
              </Button>
              <span>
                {page} / {totalPages}
              </span>
              <Button
                variant="outline"
                size="sm"
                disabled={page >= totalPages}
                onClick={() => setPage((p) => p + 1)}
              >
                下一页
              </Button>
            </div>
          </div>
        </CardContent>
      </Card>

      {/* 开工 / 完工报工弹窗 */}
      <Dialog open={dialogMode !== null} onOpenChange={(o) => !o && setDialogMode(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>
              {dialogMode === 'start' ? '工序开工登记' : '工序完工报工'}
            </DialogTitle>
            <DialogDescription>
              请选择已下达或生产中的工单及目标工序。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div>
              <Label>生产工单</Label>
              <SimpleSelect
                placeholder="选择生产工单"
                value={selectedWoId}
                onValueChange={(v) => {
                  setSelectedWoId(v);
                  setSelectedOpId('');
                }}
                options={executableWos.map((w) => ({
                  value: w.id,
                  label: `${w.woNo} · ${w.materialName} (计划 ${formatQty(w.planQty)})`,
                }))}
              />
            </div>

            <div>
              <Label>工单工序</Label>
              <SimpleSelect
                placeholder="选择工序"
                value={selectedOpId}
                onValueChange={setSelectedOpId}
                options={woOps.map((op) => ({
                  value: op.id,
                  label: `[${op.stepSeq}] ${op.operationName} (良 ${formatQty(op.goodQty)} / 计划 ${formatQty(op.planQty)})`,
                }))}
              />
            </div>

            {dialogMode === 'complete' ? (
              <>
                <div className="grid grid-cols-2 gap-3">
                  <div>
                    <Label htmlFor="rep-good">良品数</Label>
                    <Input
                      id="rep-good"
                      type="number"
                      min={0}
                      value={goodQty}
                      onChange={(e) => setGoodQty(e.target.value)}
                    />
                  </div>
                  <div>
                    <Label htmlFor="rep-ng">不良数</Label>
                    <Input
                      id="rep-ng"
                      type="number"
                      min={0}
                      value={ngQty}
                      onChange={(e) => setNgQty(e.target.value)}
                    />
                  </div>
                  <div>
                    <Label htmlFor="rep-scrap">报废数</Label>
                    <Input
                      id="rep-scrap"
                      type="number"
                      min={0}
                      value={scrapQty}
                      onChange={(e) => setScrapQty(e.target.value)}
                    />
                  </div>
                  <div>
                    <Label htmlFor="rep-minutes">工时（分钟）</Label>
                    <Input
                      id="rep-minutes"
                      type="number"
                      min={0}
                      value={workMinutes}
                      onChange={(e) => setWorkMinutes(e.target.value)}
                    />
                  </div>
                </div>
                <div>
                  <Label htmlFor="rep-barcode">条码（可选）</Label>
                  <Input
                    id="rep-barcode"
                    value={barcodeCode}
                    onChange={(e) => setBarcodeCode(e.target.value)}
                    placeholder="扫描或录入产品流转条码"
                  />
                </div>
                <div>
                  <Label htmlFor="rep-defect">不良原因（可选）</Label>
                  <Input
                    id="rep-defect"
                    value={defectReason}
                    onChange={(e) => setDefectReason(e.target.value)}
                    placeholder="填写不良或报废原因"
                  />
                </div>
              </>
            ) : null}

            <div>
              <Label htmlFor="rep-remark">备注</Label>
              <Input
                id="rep-remark"
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
                placeholder="可选备注"
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setDialogMode(null)}>
              取消
            </Button>
            <Button
              disabled={!selectedWoId || startMutation.isPending || completeMutation.isPending}
              onClick={() =>
                dialogMode === 'start' ? startMutation.mutate() : completeMutation.mutate()
              }
            >
              {dialogMode === 'start' ? '确认开工' : '确认报工'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 撤销冲回弹窗 */}
      <Dialog
        open={Boolean(reverseTarget)}
        onOpenChange={(o) => !o && setReverseTarget(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>撤销冲回报工 · {reverseTarget?.reportNo}</DialogTitle>
            <DialogDescription>
              将保留原报工记录并标记为已撤销，同时写入一条负数冲回流水并回退工单工序数量。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-2 py-2">
            <Label htmlFor="reverse-reason">冲回原因</Label>
            <Textarea
              id="reverse-reason"
              rows={3}
              value={reverseReason}
              onChange={(e) => setReverseReason(e.target.value)}
              placeholder="请填写撤销冲回原因（例如：多报、错报工序）"
            />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setReverseTarget(null)}>
              取消
            </Button>
            <Button
              variant="destructive"
              disabled={reverseMutation.isPending}
              onClick={() => reverseMutation.mutate()}
            >
              确认撤销冲回
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
