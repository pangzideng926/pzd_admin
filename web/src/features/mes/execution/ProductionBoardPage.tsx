import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Activity,
  AlertTriangle,
  BarChart3,
  CheckCircle2,
  Cpu,
  Plus,
  RefreshCw,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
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
import { mesWorkCenterApi } from '@/features/mes/api';
import { mesBoardApi } from './api';

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

const WO_STATUS_LABEL: Record<string, string> = {
  Draft: '草稿',
  Released: '已下达',
  InProgress: '生产中',
  Paused: '已暂停',
  Completed: '已完工',
  Closed: '已关闭',
};

export function ProductionBoardPage() {
  const queryClient = useQueryClient();

  const [workCenterFilter, setWorkCenterFilter] = useState('');
  const [statDate, setStatDate] = useState('');

  // 异常提报弹窗
  const [exOpen, setExOpen] = useState(false);
  const [exWoId, setExWoId] = useState('');
  const [exType, setExType] = useState('process');
  const [exTitle, setExTitle] = useState('');
  const [exContent, setExContent] = useState('');

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const boardQuery = useQuery({
    queryKey: ['mes-board-overview', workCenterFilter, statDate],
    queryFn: () =>
      mesBoardApi.getOverview({
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        ...(statDate ? { date: statDate } : {}),
      }),
  });

  const reportExMutation = useMutation({
    mutationFn: () =>
      mesBoardApi.reportException({
        ...(exWoId ? { workOrderId: exWoId } : {}),
        ...(workCenterFilter ? { workCenterId: workCenterFilter } : {}),
        exceptionType: exType,
        title: exTitle.trim(),
        content: exContent.trim() || undefined,
      }),
    onSuccess: async (task) => {
      toast.success(`生产异常「${task.title}」已提报至任务中心`);
      setExOpen(false);
      setExTitle('');
      setExContent('');
      await queryClient.invalidateQueries({ queryKey: ['mes-board-overview'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '异常提报失败');
    },
  });

  const board = boardQuery.data;
  const summary = board?.summary;
  const today = board?.todayReports;
  const workOrders = board?.workOrders ?? [];
  const wcLoads = board?.workCenterLoads ?? [];
  const recentExceptions = board?.recentExceptions ?? [];

  return (
    <div className="space-y-4">
      <PageHeader
        title="MES 生产实时看板"
        subtitle="实时汇总工单达成率、各工序在制（WIP）、工作中心产能负荷及当日报工统计，支持一键异常协同"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Input
              aria-label="统计日期"
              type="date"
              className="w-40"
              value={statDate}
              onChange={(e) => setStatDate(e.target.value)}
            />
            <div className="w-48">
              <SimpleSelect
                aria-label="筛选工作中心"
                allowClear
                clearLabel="全部工作中心"
                placeholder="全部工作中心"
                value={workCenterFilter}
                onValueChange={setWorkCenterFilter}
                options={(workCentersQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.code} · ${w.name}`,
                }))}
              />
            </div>
            <Button
              variant="outline"
              size="sm"
              onClick={() => void boardQuery.refetch()}
            >
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            <Button
              variant="destructive"
              size="sm"
              onClick={() => setExOpen(true)}
            >
              <Plus className="mr-1.5 h-4 w-4" />
              生产异常提报
            </Button>
          </div>
        }
      />

      {/* KPI 汇总卡片 */}
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <Card>
          <CardHeader className="pb-1">
            <CardTitle className="flex items-center justify-between text-xs font-medium text-muted-foreground">
              <span>工单达成进度</span>
              <BarChart3 className="h-4 w-4 text-primary" />
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-bold">
              {summary?.overallAchievementRate ?? 0}%
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              完工 {formatQty(summary?.totalCompletedQty ?? 0)} / 计划{' '}
              {formatQty(summary?.totalPlanQty ?? 0)}（进行中 {summary?.inProgressWorkOrders ?? 0}）
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="pb-1">
            <CardTitle className="flex items-center justify-between text-xs font-medium text-muted-foreground">
              <span>当前工序在制（WIP）</span>
              <Activity className="h-4 w-4 text-indigo-500" />
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-bold">
              {formatQty(summary?.totalWipQty ?? 0)}
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              口径：前道完工良品 − 本道已报工总数
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="pb-1">
            <CardTitle className="flex items-center justify-between text-xs font-medium text-muted-foreground">
              <span>当日报工产出 / 良率</span>
              <CheckCircle2 className="h-4 w-4 text-emerald-600" />
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-bold">{today?.yieldRate ?? 0}%</div>
            <div className="mt-1 text-xs text-muted-foreground">
              良品 {formatQty(today?.goodQty ?? 0)} / 不良 {formatQty(today?.ngQty ?? 0)} / 报废{' '}
              {formatQty(today?.scrapQty ?? 0)}
            </div>
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="pb-1">
            <CardTitle className="flex items-center justify-between text-xs font-medium text-muted-foreground">
              <span>待处理生产异常</span>
              <AlertTriangle className="h-4 w-4 text-destructive" />
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-bold text-destructive">
              {summary?.openExceptionCount ?? 0}
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              当日开工 {today?.startCount ?? 0} 次 · 报工 {today?.activeCompleteCount ?? 0} 笔
            </div>
          </CardContent>
        </Card>
      </div>

      {/* 工作中心负荷 */}
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <Cpu className="h-4 w-4" />
            工作中心负荷与当日产出
          </CardTitle>
        </CardHeader>
        <CardContent>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>工作中心</TableHead>
                <TableHead className="text-right">日产能(h)</TableHead>
                <TableHead className="text-right">已排工时(h)</TableHead>
                <TableHead className="text-right">负荷率</TableHead>
                <TableHead className="text-right">当日良品 / 不良 / 报废</TableHead>
                <TableHead className="text-right">实际工时(分)</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {wcLoads.length === 0 ? (
                <TableRow>
                  <TableCell colSpan={6} className="text-center text-muted-foreground py-6">
                    暂无工作中心数据
                  </TableCell>
                </TableRow>
              ) : (
                wcLoads.map((wc) => (
                  <TableRow key={wc.workCenterId}>
                    <TableCell className="font-medium">
                      {wc.workCenterCode} · {wc.workCenterName}
                    </TableCell>
                    <TableCell className="text-right">{wc.dailyCapacityHours}</TableCell>
                    <TableCell className="text-right">{wc.dispatchedHours}</TableCell>
                    <TableCell className="text-right">
                      <Badge variant={wc.isOverloaded ? 'destructive' : 'secondary'}>
                        {wc.loadRate}%
                      </Badge>
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(wc.todayGoodQty)} / {formatQty(wc.todayNgQty)} /{' '}
                      {formatQty(wc.todayScrapQty)}
                    </TableCell>
                    <TableCell className="text-right">{wc.todayWorkMinutes}</TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </CardContent>
      </Card>

      {/* 工单与工序 WIP 明细 */}
      <Card>
        <CardHeader>
          <CardTitle className="text-base">工单执行进度与工序在制（WIP）明细</CardTitle>
        </CardHeader>
        <CardContent className="space-y-3">
          {workOrders.length === 0 ? (
            <div className="py-6 text-center text-sm text-muted-foreground">
              暂无工单进度数据
            </div>
          ) : (
            workOrders.map((wo) => (
              <div
                key={wo.workOrderId}
                className="rounded-lg border p-3 space-y-2"
              >
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    <span className="font-mono font-semibold">{wo.woNo}</span>
                    <span className="text-sm text-muted-foreground">
                      {wo.materialCode} · {wo.materialName}
                    </span>
                    <Badge variant="outline">
                      {WO_STATUS_LABEL[wo.status] ?? wo.status}
                    </Badge>
                  </div>
                  <div className="text-xs font-medium">
                    达成率 <span className="font-bold">{wo.achievementRate}%</span> · 完工{' '}
                    {formatQty(wo.completedQty)}/{formatQty(wo.planQty)} · 在制{' '}
                    {formatQty(wo.wipQty)}
                  </div>
                </div>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>工序</TableHead>
                      <TableHead>工作中心</TableHead>
                      <TableHead className="text-right">计划</TableHead>
                      <TableHead className="text-right">投入</TableHead>
                      <TableHead className="text-right">良品</TableHead>
                      <TableHead className="text-right">不良</TableHead>
                      <TableHead className="text-right">报废</TableHead>
                      <TableHead className="text-right">在制 WIP</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {wo.operations.map((op) => (
                      <TableRow key={op.woOperationId}>
                        <TableCell>
                          [{op.stepSeq}] {op.operationName}
                        </TableCell>
                        <TableCell>{op.workCenterName || '-'}</TableCell>
                        <TableCell className="text-right">{formatQty(op.planQty)}</TableCell>
                        <TableCell className="text-right">{formatQty(op.inQty)}</TableCell>
                        <TableCell className="text-right font-semibold text-emerald-700">
                          {formatQty(op.goodQty)}
                        </TableCell>
                        <TableCell className="text-right">{formatQty(op.ngQty)}</TableCell>
                        <TableCell className="text-right">{formatQty(op.scrapQty)}</TableCell>
                        <TableCell className="text-right font-semibold text-indigo-600">
                          {formatQty(op.wipQty)}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            ))
          )}
        </CardContent>
      </Card>

      {/* 最近生产异常 */}
      <Card>
        <CardHeader>
          <CardTitle className="text-base">最近生产异常协同任务（TaskCenter）</CardTitle>
        </CardHeader>
        <CardContent className="space-y-2">
          {recentExceptions.length === 0 ? (
            <div className="py-4 text-center text-sm text-muted-foreground">
              暂无异常记录
            </div>
          ) : (
            recentExceptions.map((ex) => (
              <Alert key={ex.id}>
                <AlertTriangle className="h-4 w-4" />
                <AlertTitle className="flex items-center justify-between">
                  <span>{ex.title}</span>
                  <Badge variant="outline">{ex.status}</Badge>
                </AlertTitle>
                {ex.content ? (
                  <AlertDescription>{ex.content}</AlertDescription>
                ) : null}
              </Alert>
            ))
          )}
        </CardContent>
      </Card>

      {/* 生产异常提报弹窗 */}
      <Dialog open={exOpen} onOpenChange={setExOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>生产异常提报</DialogTitle>
            <DialogDescription>
              提报后将直接写入平台任务中心（SysTask）并按任务升级规则流转处理。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div>
              <Label>关联工单（可选）</Label>
              <SimpleSelect
                allowClear
                clearLabel="不指定工单"
                value={exWoId}
                onValueChange={setExWoId}
                options={workOrders.map((w) => ({
                  value: w.workOrderId,
                  label: `${w.woNo} · ${w.materialName}`,
                }))}
              />
            </div>
            <div>
              <Label>异常类型</Label>
              <SimpleSelect
                value={exType}
                onValueChange={setExType}
                options={[
                  { value: 'process', label: '工艺异常' },
                  { value: 'equipment', label: '设备故障' },
                  { value: 'material', label: '物料短缺' },
                  { value: 'quality', label: '质量异常' },
                ]}
              />
            </div>
            <div>
              <Label htmlFor="board-ex-title">异常标题</Label>
              <Input
                id="board-ex-title"
                value={exTitle}
                onChange={(e) => setExTitle(e.target.value)}
                placeholder="例如：一号装配线传感器报警停机"
              />
            </div>
            <div>
              <Label htmlFor="board-ex-content">异常描述</Label>
              <Textarea
                id="board-ex-content"
                rows={3}
                value={exContent}
                onChange={(e) => setExContent(e.target.value)}
                placeholder="详细描述异常现象、影响范围与紧急程度"
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setExOpen(false)}>
              取消
            </Button>
            <Button
              variant="destructive"
              disabled={!exTitle.trim() || reportExMutation.isPending}
              onClick={() => reportExMutation.mutate()}
            >
              提交异常任务
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
