import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertOctagon,
  ArrowUpCircle,
  BellRing,
  CheckCircle2,
  Gauge,
  Plus,
  RefreshCw,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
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
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { mesWorkCenterApi } from '@/features/mes/api';
import { mesAndonApi, mesEquipmentApi } from './api';
import type { AndonCallType } from './types';

const ANDON_STATUS_META: Record<
  string,
  { label: string; variant: 'destructive' | 'warning' | 'info' | 'success' | 'secondary' }
> = {
  Open: { label: '待响应', variant: 'destructive' },
  Escalated: { label: '已升级', variant: 'destructive' },
  Acknowledged: { label: '处理中', variant: 'warning' },
  Resolved: { label: '已解决', variant: 'info' },
  Closed: { label: '已关闭', variant: 'success' },
};

function defaultDateOffset(days: number): string {
  const d = new Date();
  d.setDate(d.getDate() + days);
  return d.toISOString().slice(0, 10);
}

export function AndonOeePage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:andon:create');
  const canAck = hasPermission('mes:andon:acknowledge');
  const canResolve = hasPermission('mes:andon:resolve');
  const canClose = hasPermission('mes:andon:close');
  const canEscalate = hasPermission('mes:andon:escalate');
  const canOee = hasPermission('mes:oee:select');

  const [tab, setTab] = useState<'andon' | 'oee'>('andon');
  const [statusFilter, setStatusFilter] = useState('ALL');
  const [typeFilter, setTypeFilter] = useState('ALL');

  const [oeeStartDate, setOeeStartDate] = useState(() => defaultDateOffset(-6));
  const [oeeEndDate, setOeeEndDate] = useState(() => defaultDateOffset(0));
  const [oeeEquipmentId, setOeeEquipmentId] = useState('');

  // 发起安灯弹窗
  const [createOpen, setCreateOpen] = useState(false);
  const [callType, setCallType] = useState<AndonCallType>('equipment');
  const [callWcId, setCallWcId] = useState('');
  const [callEquipId, setCallEquipId] = useState('');
  const [callDesc, setCallDesc] = useState('');
  const [callTimeout, setCallTimeout] = useState('15');

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const equipOptionsQuery = useQuery({
    queryKey: ['mes-equipment-options'],
    queryFn: () => mesEquipmentApi.getOptions(),
  });

  const callsQuery = useQuery({
    queryKey: ['mes-andon-calls', statusFilter, typeFilter],
    queryFn: () =>
      mesAndonApi.getCalls({
        page: 1,
        pageSize: 50,
        ...(statusFilter !== 'ALL' ? { status: statusFilter } : {}),
        ...(typeFilter !== 'ALL' ? { callType: typeFilter } : {}),
      }),
  });

  const statsQuery = useQuery({
    queryKey: ['mes-andon-stats'],
    queryFn: () => mesAndonApi.getStats(),
  });

  const oeeQuery = useQuery({
    queryKey: ['mes-equipment-oee', oeeStartDate, oeeEndDate, oeeEquipmentId],
    queryFn: () =>
      mesEquipmentApi.getOee({
        startDate: oeeStartDate || undefined,
        endDate: oeeEndDate || undefined,
        equipmentId: oeeEquipmentId || undefined,
      }),
    enabled: canOee && tab === 'oee',
  });

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['mes-andon-calls'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-andon-stats'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-equipment-oee'] }),
    ]);
  };

  const createMutation = useMutation({
    mutationFn: () =>
      mesAndonApi.createCall({
        callType,
        workCenterId: callWcId,
        equipmentId: callEquipId || undefined,
        description: callDesc.trim() || undefined,
        escalationTimeoutMinutes: Number(callTimeout) || 15,
      }),
    onSuccess: async (created) => {
      toast.success(`安灯呼叫「${created.callNo}」已发起`);
      setCreateOpen(false);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '发起安灯呼叫失败');
    },
  });

  const ackMutation = useMutation({
    mutationFn: (id: string) => mesAndonApi.acknowledge(id),
    onSuccess: async () => {
      toast.success('已响应安灯呼叫');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '响应失败');
    },
  });

  const resolveMutation = useMutation({
    mutationFn: (id: string) => mesAndonApi.resolve(id, { resumeEquipment: true }),
    onSuccess: async () => {
      toast.success('安灯呼叫已解决');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '解决失败');
    },
  });

  const closeMutation = useMutation({
    mutationFn: (id: string) => mesAndonApi.close(id),
    onSuccess: async () => {
      toast.success('安灯呼叫已闭环关闭');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '关闭失败');
    },
  });

  const scanEscMutation = useMutation({
    mutationFn: () => mesAndonApi.scanEscalations(),
    onSuccess: async (res) => {
      toast.success(`升级扫描完成：共扫描 ${res.scannedCount} 条，升级 ${res.escalatedCount} 条`);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '扫描升级失败');
    },
  });

  const wcOptions = (workCentersQuery.data ?? []).map((w) => ({
    value: w.id,
    label: `${w.code} · ${w.name}`,
  }));

  const eqOptions = (equipOptionsQuery.data ?? []).map((e) => ({
    value: e.id,
    label: `${e.equipmentCode} · ${e.equipmentName}`,
  }));

  const calls = callsQuery.data?.items ?? [];
  const stats = statsQuery.data;
  const oee = oeeQuery.data;

  return (
    <div className="space-y-4">
      <PageHeader
        title="安灯呼叫与设备 OEE 看板"
        subtitle="现场安灯呼叫、多级超时升级链与响应时长统计；设备时间稼动率、性能与良品率三要素 OEE 对账"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="outline" size="sm" onClick={() => void refreshAll()}>
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            {canEscalate ? (
              <Button
                variant="secondary"
                size="sm"
                disabled={scanEscMutation.isPending}
                onClick={() => scanEscMutation.mutate()}
              >
                <ArrowUpCircle className="mr-1.5 h-4 w-4" />
                扫描超时升级
              </Button>
            ) : null}
            {canCreate ? (
              <Button
                size="sm"
                onClick={() => {
                  setCallType('equipment');
                  setCallWcId(workCentersQuery.data?.[0]?.id ?? '');
                  setCallEquipId('');
                  setCallDesc('');
                  setCallTimeout('15');
                  setCreateOpen(true);
                }}
              >
                <Plus className="mr-1.5 h-4 w-4" />
                发起安灯呼叫
              </Button>
            ) : null}
          </div>
        }
      />

      <Tabs value={tab} onValueChange={(v) => setTab(v as 'andon' | 'oee')}>
        <TabsList>
          <TabsTrigger value="andon">
            <BellRing className="mr-1.5 h-4 w-4" />
            安灯呼叫与升级链
          </TabsTrigger>
          {canOee ? (
            <TabsTrigger value="oee">
              <Gauge className="mr-1.5 h-4 w-4" />
              设备简版 OEE 看板
            </TabsTrigger>
          ) : null}
        </TabsList>

        <TabsContent value="andon" className="mt-3 space-y-4">
          {stats ? (
            <div className="grid gap-3 sm:grid-cols-4">
              <Card>
                <CardHeader className="pb-1">
                  <CardTitle className="text-xs text-muted-foreground">累计呼叫</CardTitle>
                </CardHeader>
                <CardContent className="text-2xl font-bold">{stats.totalCalls}</CardContent>
              </Card>
              <Card>
                <CardHeader className="pb-1">
                  <CardTitle className="text-xs text-muted-foreground">已升级</CardTitle>
                </CardHeader>
                <CardContent className="text-2xl font-bold text-destructive">
                  {stats.escalatedCalls}
                </CardContent>
              </Card>
              <Card>
                <CardHeader className="pb-1">
                  <CardTitle className="text-xs text-muted-foreground">平均响应时长</CardTitle>
                </CardHeader>
                <CardContent className="text-2xl font-bold">
                  {stats.avgResponseSeconds} 秒
                </CardContent>
              </Card>
              <Card>
                <CardHeader className="pb-1">
                  <CardTitle className="text-xs text-muted-foreground">平均解决时长</CardTitle>
                </CardHeader>
                <CardContent className="text-2xl font-bold text-emerald-700">
                  {stats.avgResolveSeconds} 秒
                </CardContent>
              </Card>
            </div>
          ) : null}

          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center gap-2">
                <div className="w-40">
                  <SimpleSelect
                    aria-label="筛选呼叫类型"
                    value={typeFilter}
                    onValueChange={setTypeFilter}
                    options={[
                      { value: 'ALL', label: '全部类型' },
                      { value: 'equipment', label: '设备故障' },
                      { value: 'material', label: '物料短缺' },
                      { value: 'quality', label: '质量异常' },
                      { value: 'safety', label: '安全告警' },
                      { value: 'other', label: '其他' },
                    ]}
                  />
                </div>
                <div className="w-40">
                  <SimpleSelect
                    aria-label="筛选呼叫状态"
                    value={statusFilter}
                    onValueChange={setStatusFilter}
                    options={[
                      { value: 'ALL', label: '全部状态' },
                      { value: 'Open', label: '待响应' },
                      { value: 'Escalated', label: '已升级' },
                      { value: 'Acknowledged', label: '处理中' },
                      { value: 'Resolved', label: '已解决' },
                      { value: 'Closed', label: '已关闭' },
                    ]}
                  />
                </div>
              </div>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>呼叫单号</TableHead>
                    <TableHead>类型</TableHead>
                    <TableHead>工作中心 / 设备</TableHead>
                    <TableHead>问题描述</TableHead>
                    <TableHead>升级层级</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">响应 / 解决(秒)</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {calls.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={8} className="py-8 text-center text-muted-foreground">
                        暂无安灯呼叫记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    calls.map((c) => {
                      const meta = ANDON_STATUS_META[c.status] ?? {
                        label: c.status,
                        variant: 'secondary' as const,
                      };
                      const canAckRow =
                        canAck && (c.status === 'Open' || c.status === 'Escalated');
                      const canResolveRow =
                        canResolve &&
                        (c.status === 'Open' ||
                          c.status === 'Escalated' ||
                          c.status === 'Acknowledged');
                      const canCloseRow = canClose && c.status === 'Resolved';

                      return (
                        <TableRow key={c.id}>
                          <TableCell className="font-mono text-xs font-semibold">
                            {c.callNo}
                          </TableCell>
                          <TableCell>{c.callTypeName}</TableCell>
                          <TableCell>
                            <div>{c.workCenterName}</div>
                            {c.equipmentName ? (
                              <div className="text-xs text-muted-foreground">
                                {c.equipmentCode} · {c.equipmentName}
                              </div>
                            ) : null}
                          </TableCell>
                          <TableCell className="max-w-xs truncate text-xs">
                            {c.description || '-'}
                          </TableCell>
                          <TableCell>
                            <Badge variant={c.currentLevel > 1 ? 'destructive' : 'secondary'}>
                              L{c.currentLevel}
                            </Badge>
                          </TableCell>
                          <TableCell>
                            <Badge variant={meta.variant}>{meta.label}</Badge>
                          </TableCell>
                          <TableCell className="text-right font-mono text-xs">
                            {c.responseSeconds ?? '-'} / {c.resolveSeconds ?? '-'}
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1">
                              {canAckRow ? (
                                <Button
                                  variant="outline"
                                  size="sm"
                                  onClick={() => ackMutation.mutate(c.id)}
                                >
                                  响应
                                </Button>
                              ) : null}
                              {canResolveRow ? (
                                <Button
                                  variant="outline"
                                  size="sm"
                                  onClick={() => resolveMutation.mutate(c.id)}
                                >
                                  解决
                                </Button>
                              ) : null}
                              {canCloseRow ? (
                                <Button
                                  variant="secondary"
                                  size="sm"
                                  onClick={() => closeMutation.mutate(c.id)}
                                >
                                  <CheckCircle2 className="mr-1 h-3.5 w-3.5" />
                                  关闭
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
            </CardContent>
          </Card>
        </TabsContent>

        <TabsContent value="oee" className="mt-3 space-y-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center gap-3">
                <div className="flex items-center gap-2">
                  <Label htmlFor="oee-start">开始</Label>
                  <Input
                    id="oee-start"
                    type="date"
                    className="w-40"
                    value={oeeStartDate}
                    onChange={(e) => setOeeStartDate(e.target.value)}
                  />
                </div>
                <div className="flex items-center gap-2">
                  <Label htmlFor="oee-end">结束</Label>
                  <Input
                    id="oee-end"
                    type="date"
                    className="w-40"
                    value={oeeEndDate}
                    onChange={(e) => setOeeEndDate(e.target.value)}
                  />
                </div>
                <div className="w-56">
                  <SimpleSelect
                    allowClear
                    clearLabel="全部设备"
                    placeholder="全部设备"
                    options={eqOptions}
                    value={oeeEquipmentId}
                    onValueChange={setOeeEquipmentId}
                  />
                </div>
              </div>
            </CardHeader>
          </Card>

          {oee ? (
            <>
              <div className="grid gap-3 sm:grid-cols-4" data-testid="oee-kpi-cards">
                <Card>
                  <CardHeader className="pb-1">
                    <CardTitle className="text-xs text-muted-foreground">综合 OEE</CardTitle>
                  </CardHeader>
                  <CardContent className="text-2xl font-bold text-indigo-700">
                    {oee.oeePct}%
                  </CardContent>
                </Card>
                <Card>
                  <CardHeader className="pb-1">
                    <CardTitle className="text-xs text-muted-foreground">时间稼动率</CardTitle>
                  </CardHeader>
                  <CardContent className="text-2xl font-bold">
                    {oee.availabilityPct}%
                  </CardContent>
                </Card>
                <Card>
                  <CardHeader className="pb-1">
                    <CardTitle className="text-xs text-muted-foreground">性能/有效工时比</CardTitle>
                  </CardHeader>
                  <CardContent className="text-2xl font-bold">
                    {oee.performanceRatePct}%
                  </CardContent>
                </Card>
                <Card>
                  <CardHeader className="pb-1">
                    <CardTitle className="text-xs text-muted-foreground">良品率</CardTitle>
                  </CardHeader>
                  <CardContent className="text-2xl font-bold text-emerald-700">
                    {oee.qualityRatePct}%
                  </CardContent>
                </Card>
              </div>

              <Card>
                <CardHeader className="pb-2">
                  <CardTitle className="text-sm">设备 OEE 明细对账表</CardTitle>
                </CardHeader>
                <CardContent>
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>设备</TableHead>
                        <TableHead>工作中心</TableHead>
                        <TableHead className="text-right">计划(分)</TableHead>
                        <TableHead className="text-right">停机(分)</TableHead>
                        <TableHead className="text-right">报工工时(分)</TableHead>
                        <TableHead className="text-right">良品 / 总产</TableHead>
                        <TableHead className="text-right">稼动率</TableHead>
                        <TableHead className="text-right">性能率</TableHead>
                        <TableHead className="text-right">良品率</TableHead>
                        <TableHead className="text-right">OEE</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {oee.items.length === 0 ? (
                        <TableRow>
                          <TableCell colSpan={10} className="py-8 text-center text-muted-foreground">
                            暂无设备 OEE 统计数据
                          </TableCell>
                        </TableRow>
                      ) : (
                        oee.items.map((item) => (
                          <TableRow key={item.equipmentId}>
                            <TableCell>
                              {item.equipmentCode} · {item.equipmentName}
                            </TableCell>
                            <TableCell>{item.workCenterName || '-'}</TableCell>
                            <TableCell className="text-right">{item.plannedMinutes}</TableCell>
                            <TableCell className="text-right text-destructive">
                              {item.downtimeMinutes}
                            </TableCell>
                            <TableCell className="text-right">{item.reportedWorkMinutes}</TableCell>
                            <TableCell className="text-right">
                              {item.goodQty} / {item.totalOutputQty}
                            </TableCell>
                            <TableCell className="text-right">{item.availabilityPct}%</TableCell>
                            <TableCell className="text-right">{item.performanceRatePct}%</TableCell>
                            <TableCell className="text-right">{item.qualityRatePct}%</TableCell>
                            <TableCell className="text-right font-bold text-indigo-700">
                              {item.oeePct}%
                            </TableCell>
                          </TableRow>
                        ))
                      )}
                    </TableBody>
                  </Table>
                </CardContent>
              </Card>
            </>
          ) : null}
        </TabsContent>
      </Tabs>

      {/* 发起安灯呼叫弹窗 */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <AlertOctagon className="h-5 w-5 text-destructive" />
              发起安灯呼叫
            </DialogTitle>
            <DialogDescription>
              自动在任务中心创建协同待办并指派 Level 1 责任人，超时未处理可逐级升级。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div>
              <Label>呼叫类型</Label>
              <SimpleSelect
                options={[
                  { value: 'equipment', label: '设备故障 (equipment)' },
                  { value: 'material', label: '物料短缺 (material)' },
                  { value: 'quality', label: '质量异常 (quality)' },
                  { value: 'safety', label: '安全告警 (safety)' },
                  { value: 'other', label: '其他呼叫 (other)' },
                ]}
                value={callType}
                onValueChange={(v) => setCallType(v as AndonCallType)}
              />
            </div>
            <div>
              <Label>工作中心</Label>
              <SimpleSelect
                options={wcOptions}
                value={callWcId}
                onValueChange={setCallWcId}
              />
            </div>
            <div>
              <Label>关联设备（可选）</Label>
              <SimpleSelect
                allowClear
                clearLabel="不指定设备"
                options={eqOptions}
                value={callEquipId}
                onValueChange={setCallEquipId}
              />
            </div>
            <div>
              <Label htmlFor="andon-timeout">升级超时阈值（分钟）</Label>
              <Input
                id="andon-timeout"
                type="number"
                min={1}
                value={callTimeout}
                onChange={(e) => setCallTimeout(e.target.value)}
              />
            </div>
            <div>
              <Label htmlFor="andon-desc">异常描述</Label>
              <Textarea
                id="andon-desc"
                rows={2}
                value={callDesc}
                onChange={(e) => setCallDesc(e.target.value)}
                placeholder="描述异常现象"
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setCreateOpen(false)}>
              取消
            </Button>
            <Button
              disabled={createMutation.isPending || !callWcId}
              onClick={() => createMutation.mutate()}
            >
              确认发起
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default AndonOeePage;
