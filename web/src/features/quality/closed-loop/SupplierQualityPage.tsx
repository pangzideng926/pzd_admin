import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Award,
  Ban,
  Calculator,
  CheckCircle2,
  RefreshCw,
  Search,
  ShieldAlert,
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
import { qmsClosedLoopApi, qmsClosedLoopMasterDataApi } from './api';
import type { SupplierQualityDto } from './types';

const GRADE_BADGE_MAP: Record<
  string,
  { variant: 'success' | 'secondary' | 'warning' | 'destructive' }
> = {
  A: { variant: 'success' },
  B: { variant: 'secondary' },
  C: { variant: 'warning' },
  D: { variant: 'destructive' },
};

function getCurrentMonthRange() {
  const now = new Date();
  const start = new Date(now.getFullYear(), now.getMonth(), 1);
  return {
    period: `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`,
    start: start.toISOString().slice(0, 10),
    end: now.toISOString().slice(0, 10),
  };
}

export function SupplierQualityPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCalculate = hasPermission('qm:supplier_quality:calculate');
  const canSuspend = hasPermission('qm:supplier_quality:suspend');

  const [periodFilter, setPeriodFilter] = useState('');
  const [gradeFilter, setGradeFilter] = useState('');
  const [warningOnly, setWarningOnly] = useState(false);
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);

  const listQuery = useQuery({
    queryKey: [
      'qms-supplier-quality',
      periodFilter,
      gradeFilter,
      warningOnly,
      appliedKeyword,
      page,
    ],
    queryFn: () =>
      qmsClosedLoopApi.getSupplierQualityPage({
        page,
        pageSize: 15,
        ...(periodFilter ? { period: periodFilter } : {}),
        ...(gradeFilter ? { grade: gradeFilter } : {}),
        ...(warningOnly ? { warningOnly: true } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const partnersQuery = useQuery({
    queryKey: ['qms-sq-partners'],
    queryFn: () => qmsClosedLoopMasterDataApi.listPartners(),
  });

  const initialRange = useMemo(() => getCurrentMonthRange(), []);
  const [calcOpen, setCalcOpen] = useState(false);
  const [calcForm, setCalcForm] = useState({
    period: initialRange.period,
    periodStart: initialRange.start,
    periodEnd: initialRange.end,
    partnerId: '',
  });

  const calcMutation = useMutation({
    mutationFn: () =>
      qmsClosedLoopApi.calculateSupplierQuality({
        period: calcForm.period.trim() || undefined,
        periodStart: calcForm.periodStart,
        periodEnd: calcForm.periodEnd,
        partnerId: calcForm.partnerId || null,
      }),
    onSuccess: (rows) => {
      toast.success(`已完成 ${rows.length} 家供应商质量绩效评估`);
      setCalcOpen(false);
      void queryClient.invalidateQueries({ queryKey: ['qms-supplier-quality'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '计算绩效失败');
    },
  });

  const [suspendTarget, setSuspendTarget] = useState<SupplierQualityDto | null>(
    null,
  );
  const [suspendReason, setSuspendReason] = useState('');

  const suspendMutation = useMutation({
    mutationFn: () => {
      if (!suspendTarget) throw new Error('未选择供应商记录');
      return qmsClosedLoopApi.toggleSupplierSuspension(suspendTarget.id, {
        suspended: !suspendTarget.qualificationSuspended,
        reason: suspendReason.trim() || undefined,
      });
    },
    onSuccess: (updated) => {
      toast.success(
        updated.qualificationSuspended
          ? `已暂停「${updated.partnerName || updated.partnerId}」供货准入`
          : `已恢复「${updated.partnerName || updated.partnerId}」供货准入`,
      );
      setSuspendTarget(null);
      setSuspendReason('');
      void queryClient.invalidateQueries({ queryKey: ['qms-supplier-quality'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '操作失败');
    },
  });

  const items = listQuery.data?.items ?? [];
  const warningCount = items.filter((i) => i.warningFlag).length;
  const suspendedCount = items.filter((i) => i.qualificationSuspended).length;
  const avgScore =
    items.length > 0
      ? (items.reduce((acc, i) => acc + i.score, 0) / items.length).toFixed(1)
      : '-';

  return (
    <div className="space-y-6">
      <PageHeader
        title="供应商质量绩效与准入预警"
        subtitle="汇总来料检验批退率与质量异常（NC）扣分计算绩效评级（A/B/C/D），支持质量预警与供货准入暂停控制。"
        actions={
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => listQuery.refetch()}
            >
              <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
              刷新
            </Button>
            {canCalculate ? (
              <Button
                type="button"
                size="sm"
                onClick={() => setCalcOpen(true)}
              >
                <Calculator className="mr-1.5 h-3.5 w-3.5" />
                重算周期绩效
              </Button>
            ) : null}
          </div>
        }
      />

      <div className="grid gap-4 sm:grid-cols-3">
        <Card>
          <CardContent className="flex items-center justify-between pt-5">
            <div>
              <div className="text-xs text-muted-foreground">当前页平均绩效分</div>
              <div className="mt-1 text-2xl font-bold tabular-nums">
                {avgScore}
              </div>
            </div>
            <Award className="h-6 w-6 text-primary" />
          </CardContent>
        </Card>
        <Card>
          <CardContent className="flex items-center justify-between pt-5">
            <div>
              <div className="text-xs text-muted-foreground">触发质量预警</div>
              <div className="mt-1 text-2xl font-bold tabular-nums text-amber-600">
                {warningCount}
              </div>
            </div>
            <AlertTriangle className="h-6 w-6 text-amber-600" />
          </CardContent>
        </Card>
        <Card>
          <CardContent className="flex items-center justify-between pt-5">
            <div>
              <div className="text-xs text-muted-foreground">已暂停准入</div>
              <div className="mt-1 text-2xl font-bold tabular-nums text-rose-600">
                {suspendedCount}
              </div>
            </div>
            <Ban className="h-6 w-6 text-rose-600" />
          </CardContent>
        </Card>
      </div>

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-2">
            <Input
              aria-label="评估周期筛选"
              placeholder="周期如 2026-12"
              className="w-36"
              value={periodFilter}
              onChange={(e) => {
                setPeriodFilter(e.target.value);
                setPage(1);
              }}
            />
            <div className="w-32">
              <SimpleSelect
                aria-label="评级筛选"
                value={gradeFilter}
                onValueChange={(v) => {
                  setGradeFilter(v);
                  setPage(1);
                }}
                placeholder="全部评级"
                options={[
                  { value: '', label: '全部评级' },
                  { value: 'A', label: 'A 级' },
                  { value: 'B', label: 'B 级' },
                  { value: 'C', label: 'C 级' },
                  { value: 'D', label: 'D 级' },
                ]}
              />
            </div>
            <Button
              type="button"
              size="sm"
              variant={warningOnly ? 'destructive' : 'outline'}
              onClick={() => {
                setWarningOnly((w) => !w);
                setPage(1);
              }}
            >
              仅看预警
            </Button>
            <div className="relative w-52">
              <Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-muted-foreground" />
              <Input
                aria-label="搜索供应商"
                placeholder="供应商编码/名称..."
                className="pl-8"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
              />
            </div>
            <Button
              type="button"
              size="sm"
              variant="secondary"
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
          <div className="rounded-md border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>供应商</TableHead>
                  <TableHead>评估周期</TableHead>
                  <TableHead className="text-right">来料批次(合格/总)</TableHead>
                  <TableHead className="text-right">合格率 / 批退率</TableHead>
                  <TableHead className="text-right">NC(严重)</TableHead>
                  <TableHead className="text-right">绩效分 / 评级</TableHead>
                  <TableHead>预警与准入状态</TableHead>
                  <TableHead className="text-right">操作</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.length === 0 ? (
                  <TableRow>
                    <TableCell
                      colSpan={8}
                      className="h-24 text-center text-muted-foreground"
                    >
                      暂无供应商质量绩效快照，请点击“重算周期绩效”生成
                    </TableCell>
                  </TableRow>
                ) : (
                  items.map((row) => (
                    <TableRow key={row.id}>
                      <TableCell>
                        <div className="font-medium">
                          {row.partnerName || row.partnerId}
                        </div>
                        <div className="text-xs text-muted-foreground">
                          {row.partnerCode || '-'}
                        </div>
                      </TableCell>
                      <TableCell>{row.period}</TableCell>
                      <TableCell className="text-right tabular-nums">
                        {row.passedLots} / {row.totalLots}
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        <div>{row.lotPassRate}%</div>
                        <div className="text-xs text-muted-foreground">
                          批退 {row.lotRejectRate}%
                        </div>
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        {row.ncCount} ({row.criticalNcCount})
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        <span className="mr-2 font-bold">{row.score}</span>
                        <Badge
                          variant={
                            GRADE_BADGE_MAP[row.grade]?.variant ?? 'secondary'
                          }
                        >
                          {row.grade}
                        </Badge>
                      </TableCell>
                      <TableCell>
                        <div className="flex flex-wrap gap-1">
                          {row.warningFlag ? (
                            <Badge variant="warning" className="gap-1">
                              <ShieldAlert className="h-3 w-3" />
                              质量预警
                            </Badge>
                          ) : (
                            <Badge variant="success" className="gap-1">
                              <CheckCircle2 className="h-3 w-3" />
                              达标
                            </Badge>
                          )}
                          {row.qualificationSuspended ? (
                            <Badge variant="destructive">准入暂停</Badge>
                          ) : null}
                        </div>
                      </TableCell>
                      <TableCell className="text-right">
                        {canSuspend ? (
                          <Button
                            type="button"
                            size="sm"
                            variant={
                              row.qualificationSuspended
                                ? 'outline'
                                : 'destructive'
                            }
                            onClick={() => {
                              setSuspendTarget(row);
                              setSuspendReason(row.suspendReason ?? '');
                            }}
                          >
                            {row.qualificationSuspended
                              ? '恢复准入'
                              : '暂停准入'}
                          </Button>
                        ) : null}
                      </TableCell>
                    </TableRow>
                  ))
                )}
              </TableBody>
            </Table>
          </div>
        </CardContent>
      </Card>

      {/* 重算周期绩效弹窗 */}
      <Dialog open={calcOpen} onOpenChange={setCalcOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>重算供应商质量绩效</DialogTitle>
            <DialogDescription>
              基于统计区间内已审核 IQC 来料检验单与 NC 异常单计算合格率、批退率及扣分评级。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <div className="space-y-1.5">
              <Label htmlFor="sq-period">周期标识</Label>
              <Input
                id="sq-period"
                value={calcForm.period}
                onChange={(e) =>
                  setCalcForm((f) => ({ ...f, period: e.target.value }))
                }
              />
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="sq-start">开始日期</Label>
                <Input
                  id="sq-start"
                  type="date"
                  value={calcForm.periodStart}
                  onChange={(e) =>
                    setCalcForm((f) => ({ ...f, periodStart: e.target.value }))
                  }
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="sq-end">结束日期</Label>
                <Input
                  id="sq-end"
                  type="date"
                  value={calcForm.periodEnd}
                  onChange={(e) =>
                    setCalcForm((f) => ({ ...f, periodEnd: e.target.value }))
                  }
                />
              </div>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sq-partner">指定供应商（选填）</Label>
              <SimpleSelect
                id="sq-partner"
                aria-label="指定供应商"
                value={calcForm.partnerId}
                onValueChange={(v) =>
                  setCalcForm((f) => ({ ...f, partnerId: v }))
                }
                placeholder="全部供应商"
                options={[
                  { value: '', label: '全部供应商' },
                  ...(partnersQuery.data ?? [])
                    .filter((p) => p.isSupplier !== false)
                    .map((p) => ({
                      value: p.id,
                      label: `${p.code} · ${p.name}`,
                    })),
                ]}
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCalcOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={calcMutation.isPending}
              onClick={() => calcMutation.mutate()}
            >
              开始评估计算
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 准入暂停确认弹窗 */}
      <Dialog
        open={Boolean(suspendTarget)}
        onOpenChange={(open) => {
          if (!open) setSuspendTarget(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>
              {suspendTarget?.qualificationSuspended
                ? '恢复供应商供货准入'
                : '暂停供应商供货准入'}
            </DialogTitle>
            <DialogDescription>
              供应商：{suspendTarget?.partnerName || suspendTarget?.partnerId}
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-1.5">
            <Label htmlFor="sq-suspend-reason">原因说明</Label>
            <Textarea
              id="sq-suspend-reason"
              rows={3}
              value={suspendReason}
              onChange={(e) => setSuspendReason(e.target.value)}
            />
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setSuspendTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              variant={
                suspendTarget?.qualificationSuspended
                  ? 'default'
                  : 'destructive'
              }
              disabled={suspendMutation.isPending}
              onClick={() => suspendMutation.mutate()}
            >
              确认执行
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default SupplierQualityPage;
