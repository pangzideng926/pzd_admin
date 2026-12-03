import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  CalendarClock,
  Edit3,
  RefreshCw,
  Search,
  Send,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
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
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { mesWorkCenterApi } from '@/features/mes/api';
import { mesDispatchApi } from './api';
import type {
  MesDispatchDto,
  PendingDispatchOperationDto,
  WorkCenterCapacityWarningDto,
} from './types';

const DISPATCH_STATUS_META: Record<
  string,
  { label: string; variant: 'info' | 'indigo' | 'success' | 'destructive' }
> = {
  Dispatched: { label: '已派工', variant: 'info' },
  InProgress: { label: '作业中', variant: 'indigo' },
  Completed: { label: '已完工', variant: 'success' },
  Cancelled: { label: '已取消', variant: 'destructive' },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

function todayIsoDate(): string {
  return new Date().toISOString().slice(0, 10);
}

export function DispatchPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:dispatch:create');
  const canUpdate = hasPermission('mes:dispatch:update');
  const canDelete = hasPermission('mes:dispatch:delete');

  const [tab, setTab] = useState<'pending' | 'dispatched'>('pending');
  const [workCenterFilter, setWorkCenterFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('ALL');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');

  // 批量选择待派工工序
  const [selectedOpIds, setSelectedOpIds] = useState<string[]>([]);
  const [batchOpen, setBatchOpen] = useState(false);
  const [batchWcId, setBatchWcId] = useState('');
  const [batchAssigneeId, setBatchAssigneeId] = useState('');
  const [batchShiftId, setBatchShiftId] = useState('');
  const [batchDate, setBatchDate] = useState(todayIsoDate);
  const [batchWarnings, setBatchWarnings] = useState<WorkCenterCapacityWarningDto[]>([]);

  // 调整/改派弹窗
  const [editTarget, setEditTarget] = useState<MesDispatchDto | null>(null);
  const [editWcId, setEditWcId] = useState('');
  const [editAssigneeId, setEditAssigneeId] = useState('');
  const [editDate, setEditDate] = useState('');
  const [editPriority, setEditPriority] = useState('50');

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const operatorsQuery = useQuery({
    queryKey: ['mes-dispatch-operators'],
    queryFn: () => mesDispatchApi.getOperators(),
  });

  const shiftsQuery = useQuery({
    queryKey: ['mes-shifts-options'],
    queryFn: () => mesWorkCenterApi.getShifts({ page: 1, pageSize: 100, status: 1 }),
  });

  const pendingQuery = useQuery({
    queryKey: ['mes-dispatch-pending', workCenterFilter, appliedKeyword],
    queryFn: () =>
      mesDispatchApi.getPending({
        page: 1,
        pageSize: 50,
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const dispatchedQuery = useQuery({
    queryKey: ['mes-dispatch-list', workCenterFilter, statusFilter, appliedKeyword],
    queryFn: () =>
      mesDispatchApi.getPage({
        page: 1,
        pageSize: 50,
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        ...(statusFilter !== 'ALL' ? { status: statusFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const pendingItems = useMemo(
    () => pendingQuery.data?.items ?? [],
    [pendingQuery.data?.items],
  );
  const dispatchedItems = useMemo(
    () => dispatchedQuery.data?.items ?? [],
    [dispatchedQuery.data?.items],
  );

  const selectedPendingOps = useMemo<PendingDispatchOperationDto[]>(() => {
    const idSet = new Set(selectedOpIds);
    return pendingItems.filter((item) => idSet.has(item.woOperationId));
  }, [pendingItems, selectedOpIds]);

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['mes-dispatch-pending'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-dispatch-list'] }),
    ]);
  };

  const batchMutation = useMutation({
    mutationFn: () =>
      mesDispatchApi.batchDispatch({
        items: selectedPendingOps.map((op) => ({
          woOperationId: op.woOperationId,
          planQty: op.remainingDispatchQty,
        })),
        ...(batchWcId ? { defaultWorkCenterId: batchWcId } : {}),
        ...(batchAssigneeId ? { defaultAssigneeUserId: batchAssigneeId } : {}),
        ...(batchShiftId ? { defaultShiftId: batchShiftId } : {}),
        ...(batchDate ? { defaultScheduledDate: batchDate } : {}),
      }),
    onSuccess: async (res) => {
      setBatchWarnings(res.capacityWarnings ?? []);
      setBatchOpen(false);
      setSelectedOpIds([]);
      setTab('dispatched');
      if (res.hasCapacityWarning && res.capacityWarnings.length > 0) {
        toast.warning(res.capacityWarnings[0].message);
      } else {
        toast.success(`已成功派工 ${res.dispatches.length} 道工序`);
      }
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '批量派工失败');
    },
  });

  const updateMutation = useMutation({
    mutationFn: () => {
      if (!editTarget) throw new Error('请选择派工单');
      return mesDispatchApi.update(editTarget.id, {
        ...(editWcId ? { workCenterId: editWcId } : {}),
        ...(editAssigneeId ? { assigneeUserId: editAssigneeId } : {}),
        ...(editDate ? { scheduledDate: editDate } : {}),
        priority: Number(editPriority) || 50,
      });
    },
    onSuccess: async (updated) => {
      setEditTarget(null);
      if (updated.overCapacityWarning && updated.capacityWarningMessage) {
        toast.warning(updated.capacityWarningMessage);
      } else {
        toast.success(`派工单「${updated.dispatchNo}」已调整`);
      }
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '调整派工失败');
    },
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => mesDispatchApi.cancel(id, '人工取消派工'),
    onSuccess: async (cancelled) => {
      toast.success(`派工单「${cancelled.dispatchNo}」已取消`);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '取消派工失败');
    },
  });

  const toggleSelectOp = (opId: string, checked: boolean) => {
    setSelectedOpIds((prev) =>
      checked ? (prev.includes(opId) ? prev : [...prev, opId]) : prev.filter((id) => id !== opId),
    );
  };

  const openEditDialog = (d: MesDispatchDto) => {
    setEditTarget(d);
    setEditWcId(d.workCenterId);
    setEditAssigneeId(d.assigneeUserId ?? '');
    setEditDate(d.scheduledDate.slice(0, 10));
    setEditPriority(String(d.priority));
  };

  const workCenterOptions = (workCentersQuery.data ?? []).map((w) => ({
    value: w.id,
    label: `${w.code} · ${w.name}`,
  }));
  const operatorOptions = (operatorsQuery.data ?? []).map((u) => ({
    value: u.id,
    label: `${u.name} (${u.account})`,
  }));
  const shiftOptions = (shiftsQuery.data?.items ?? []).map((s) => ({
    value: s.id,
    label: `${s.shiftName} (${s.startTime}-${s.endTime})`,
  }));

  return (
    <div className="space-y-4">
      <PageHeader
        title="派工与工序排程"
        subtitle="按工作中心筛选待派工工序、批量派工排程、日产能超载预警及改派调整"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => void refreshAll()}
            >
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            {canCreate ? (
              <Button
                size="sm"
                disabled={selectedPendingOps.length === 0}
                onClick={() => setBatchOpen(true)}
              >
                <Send className="mr-1.5 h-4 w-4" />
                批量派工（已选 {selectedPendingOps.length}）
              </Button>
            ) : null}
          </div>
        }
      />

      {batchWarnings.length > 0 ? (
        <Alert variant="destructive" data-testid="dispatch-capacity-warning-banner">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>工作中心超产能预警</AlertTitle>
          <AlertDescription className="space-y-1">
            {batchWarnings.map((w) => (
              <div key={`${w.workCenterId}-${w.scheduledDate}`}>{w.message}</div>
            ))}
          </AlertDescription>
        </Alert>
      ) : null}

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-2">
            <div className="w-56">
              <SimpleSelect
                aria-label="筛选工作中心"
                allowClear
                clearLabel="全部工作中心"
                placeholder="全部工作中心"
                options={workCenterOptions}
                value={workCenterFilter}
                onValueChange={setWorkCenterFilter}
              />
            </div>

            {tab === 'dispatched' ? (
              <div className="w-40">
                <SimpleSelect
                  aria-label="筛选派工状态"
                  value={statusFilter}
                  onValueChange={setStatusFilter}
                  options={[
                    { value: 'ALL', label: '全部状态' },
                    { value: 'Dispatched', label: '已派工' },
                    { value: 'InProgress', label: '作业中' },
                    { value: 'Completed', label: '已完工' },
                    { value: 'Cancelled', label: '已取消' },
                  ]}
                />
              </div>
            ) : null}

            <div className="relative w-64">
              <Search className="pointer-events-none absolute top-2.5 left-2.5 h-4 w-4 text-muted-foreground" />
              <Input
                className="pl-8"
                placeholder="搜工单号 / 派工单号 / 工序"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') setAppliedKeyword(keywordInput.trim());
                }}
              />
            </div>
            <Button
              variant="secondary"
              size="sm"
              onClick={() => setAppliedKeyword(keywordInput.trim())}
            >
              查询
            </Button>
          </div>
        </CardHeader>

        <CardContent>
          <Tabs value={tab} onValueChange={(v) => setTab(v as 'pending' | 'dispatched')}>
            <TabsList>
              <TabsTrigger value="pending">
                待派工工序 ({pendingItems.length})
              </TabsTrigger>
              <TabsTrigger value="dispatched">
                已派工排程 ({dispatchedItems.length})
              </TabsTrigger>
            </TabsList>

            <TabsContent value="pending" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-10">选</TableHead>
                    <TableHead>优先级</TableHead>
                    <TableHead>工单号</TableHead>
                    <TableHead>产品物料</TableHead>
                    <TableHead>工序</TableHead>
                    <TableHead>工作中心</TableHead>
                    <TableHead className="text-right">待派数量</TableHead>
                    <TableHead className="text-right">标准工时(分/件)</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {pendingItems.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={8} className="text-center text-muted-foreground py-8">
                        暂无待派工工序
                      </TableCell>
                    </TableRow>
                  ) : (
                    pendingItems.map((op) => {
                      const checked = selectedOpIds.includes(op.woOperationId);
                      return (
                        <TableRow key={op.woOperationId}>
                          <TableCell>
                            <Checkbox
                              aria-label={`选择工序 ${op.woNo}-${op.stepSeq}`}
                              checked={checked}
                              onCheckedChange={(v) => toggleSelectOp(op.woOperationId, Boolean(v))}
                            />
                          </TableCell>
                          <TableCell>{op.woPriority}</TableCell>
                          <TableCell className="font-medium">{op.woNo}</TableCell>
                          <TableCell>
                            {op.materialCode} · {op.materialName}
                          </TableCell>
                          <TableCell>
                            [{op.stepSeq}] {op.operationName}
                          </TableCell>
                          <TableCell>{op.workCenterName || '-'}</TableCell>
                          <TableCell className="text-right font-semibold">
                            {formatQty(op.remainingDispatchQty)} / {formatQty(op.planQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {op.runMinutes} (准备 {op.setupMinutes})
                          </TableCell>
                        </TableRow>
                      );
                    })
                  )}
                </TableBody>
              </Table>
            </TabsContent>

            <TabsContent value="dispatched" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>派工单号</TableHead>
                    <TableHead>工单 / 工序</TableHead>
                    <TableHead>工作中心</TableHead>
                    <TableHead>操作员</TableHead>
                    <TableHead>排程日期</TableHead>
                    <TableHead>优先级</TableHead>
                    <TableHead className="text-right">派工数 / 预估工时</TableHead>
                    <TableHead>状态与预警</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {dispatchedItems.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={9} className="text-center text-muted-foreground py-8">
                        暂无派工排程记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    dispatchedItems.map((d) => {
                      const meta = DISPATCH_STATUS_META[d.status] ?? {
                        label: d.status,
                        variant: 'info' as const,
                      };
                      const canEdit = d.status === 'Dispatched' || d.status === 'InProgress';
                      return (
                        <TableRow key={d.id}>
                          <TableCell className="font-mono text-xs font-semibold">
                            {d.dispatchNo}
                          </TableCell>
                          <TableCell>
                            <div className="font-medium">{d.woNo}</div>
                            <div className="text-xs text-muted-foreground">
                              [{d.stepSeq}] {d.operationName}
                            </div>
                          </TableCell>
                          <TableCell>{d.workCenterName}</TableCell>
                          <TableCell>{d.assigneeUserName || '-'}</TableCell>
                          <TableCell>{d.scheduledDate.slice(0, 10)}</TableCell>
                          <TableCell>{d.priority}</TableCell>
                          <TableCell className="text-right">
                            <div>{formatQty(d.planQty)}</div>
                            <div className="text-xs text-muted-foreground">
                              {d.estimatedHours} h
                            </div>
                          </TableCell>
                          <TableCell>
                            <div className="flex flex-wrap items-center gap-1">
                              <Badge variant={meta.variant}>{meta.label}</Badge>
                              {d.overCapacityWarning ? (
                                <Badge variant="destructive">超产能预警</Badge>
                              ) : null}
                            </div>
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1">
                              {canUpdate && canEdit ? (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  aria-label={`调整派工 ${d.dispatchNo}`}
                                  onClick={() => openEditDialog(d)}
                                >
                                  <Edit3 className="h-3.5 w-3.5" />
                                </Button>
                              ) : null}
                              {canDelete && canEdit ? (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  aria-label={`取消派工 ${d.dispatchNo}`}
                                  onClick={() => cancelMutation.mutate(d.id)}
                                >
                                  <XCircle className="h-3.5 w-3.5 text-destructive" />
                                </Button>
                              ) : null}
                            </div>
                          </TableCell>
                        </TableRow>
                      );
                    })
                  )}
                </TableBody>
              </Table>
            </TabsContent>
          </Tabs>
        </CardContent>
      </Card>

      {/* 批量派工弹窗 */}
      <Dialog open={batchOpen} onOpenChange={setBatchOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <CalendarClock className="h-5 w-5" />
              批量派工（{selectedPendingOps.length} 道工序）
            </DialogTitle>
            <DialogDescription>
              系统将按所选工作中心日产能自动校验是否超载并给出预警提示。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div>
              <Label>指派工作中心（可选覆盖）</Label>
              <SimpleSelect
                allowClear
                clearLabel="使用工序默认工作中心"
                options={workCenterOptions}
                value={batchWcId}
                onValueChange={setBatchWcId}
              />
            </div>
            <div>
              <Label>指派作业员</Label>
              <SimpleSelect
                allowClear
                clearLabel="暂不指定作业员"
                options={operatorOptions}
                value={batchAssigneeId}
                onValueChange={setBatchAssigneeId}
              />
            </div>
            <div className="grid grid-cols-2 gap-3">
              <div>
                <Label htmlFor="batch-schedule-date">排程日期</Label>
                <Input
                  id="batch-schedule-date"
                  type="date"
                  value={batchDate}
                  onChange={(e) => setBatchDate(e.target.value)}
                />
              </div>
              <div>
                <Label>班次（可选）</Label>
                <SimpleSelect
                  allowClear
                  clearLabel="不限班次"
                  options={shiftOptions}
                  value={batchShiftId}
                  onValueChange={setBatchShiftId}
                />
              </div>
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setBatchOpen(false)}>
              取消
            </Button>
            <Button
              disabled={batchMutation.isPending}
              onClick={() => batchMutation.mutate()}
            >
              {batchMutation.isPending ? '派工中...' : '确认批量派工'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 改派/调整优先级弹窗 */}
      <Dialog open={Boolean(editTarget)} onOpenChange={(o) => !o && setEditTarget(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>调整派工排程 · {editTarget?.dispatchNo}</DialogTitle>
            <DialogDescription>
              修改工作中心、作业员、排程日期或优先级（1 为最高优先级）。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div>
              <Label>工作中心</Label>
              <SimpleSelect
                options={workCenterOptions}
                value={editWcId}
                onValueChange={setEditWcId}
              />
            </div>
            <div>
              <Label>作业员</Label>
              <SimpleSelect
                allowClear
                clearLabel="未指派"
                options={operatorOptions}
                value={editAssigneeId}
                onValueChange={setEditAssigneeId}
              />
            </div>
            <div className="grid grid-cols-2 gap-3">
              <div>
                <Label htmlFor="edit-schedule-date">排程日期</Label>
                <Input
                  id="edit-schedule-date"
                  type="date"
                  value={editDate}
                  onChange={(e) => setEditDate(e.target.value)}
                />
              </div>
              <div>
                <Label htmlFor="edit-priority">优先级 (1-999)</Label>
                <Input
                  id="edit-priority"
                  type="number"
                  min={1}
                  max={999}
                  value={editPriority}
                  onChange={(e) => setEditPriority(e.target.value)}
                />
              </div>
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setEditTarget(null)}>
              取消
            </Button>
            <Button
              disabled={updateMutation.isPending}
              onClick={() => updateMutation.mutate()}
            >
              保存调整
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
