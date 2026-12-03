import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Activity,
  CalendarCheck2,
  Link2,
  Plus,
  RefreshCw,
  Search,
  Settings2,
  Trash2,
  Wrench,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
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
import { Textarea } from '@/components/ui/textarea';
import { mesWorkCenterApi } from '@/features/mes/api';
import { mesEquipmentApi } from './api';
import type {
  EquipmentStatus,
  MesEquipmentDto,
  MesMaintenanceRecordDto,
} from './types';

const STATUS_META: Record<
  string,
  { label: string; variant: 'success' | 'info' | 'warning' | 'destructive' | 'secondary' }
> = {
  Running: { label: '运行中', variant: 'success' },
  Idle: { label: '待机中', variant: 'info' },
  Maintenance: { label: '保养中', variant: 'warning' },
  Down: { label: '故障停机', variant: 'destructive' },
  Retired: { label: '已报废', variant: 'secondary' },
};

const PLAN_TYPE_LABEL: Record<string, string> = {
  inspect: '点检',
  maintain: '保养',
};

function todayIsoDate(): string {
  return new Date().toISOString().slice(0, 10);
}

export function EquipmentPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:equipment:create');
  const canUpdate = hasPermission('mes:equipment:update');
  const canDelete = hasPermission('mes:equipment:delete');

  const [tab, setTab] = useState<'equipments' | 'plans' | 'records' | 'downtimes'>(
    'equipments',
  );
  const [keyword, setKeyword] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [statusFilter, setStatusFilter] = useState('ALL');

  // 设备新增/编辑弹窗
  const [equipDialogOpen, setEquipDialogOpen] = useState(false);
  const [editingEquip, setEditingEquip] = useState<MesEquipmentDto | null>(null);
  const [eqCode, setEqCode] = useState('');
  const [eqName, setEqName] = useState('');
  const [eqCategory, setEqCategory] = useState('');
  const [eqModel, setEqModel] = useState('');
  const [eqSerialNo, setEqSerialNo] = useState('');
  const [eqWcId, setEqWcId] = useState('');
  const [eqStatus, setEqStatus] = useState<EquipmentStatus>('Running');
  const [eqRemark, setEqRemark] = useState('');

  // 状态切换弹窗
  const [statusTarget, setStatusTarget] = useState<MesEquipmentDto | null>(null);
  const [nextStatus, setNextStatus] = useState<EquipmentStatus>('Down');
  const [statusReasonCode, setStatusReasonCode] = useState('breakdown');
  const [statusReasonName, setStatusReasonName] = useState('');

  // 新建点检/保养计划弹窗
  const [planDialogOpen, setPlanDialogOpen] = useState(false);
  const [planName, setPlanName] = useState('');
  const [planEquipId, setPlanEquipId] = useState('');
  const [planType, setPlanType] = useState<'inspect' | 'maintain'>('inspect');
  const [planCycleDays, setPlanCycleDays] = useState('7');
  const [planNextDueDate, setPlanNextDueDate] = useState(todayIsoDate);
  const [planRemark, setPlanRemark] = useState('');

  // 执行点检/保养弹窗
  const [execTarget, setExecTarget] = useState<MesMaintenanceRecordDto | null>(null);
  const [execResult, setExecResult] = useState<'normal' | 'abnormal'>('normal');
  const [execTriggerDown, setExecTriggerDown] = useState(false);
  const [execRemark, setExecRemark] = useState('');

  const workCentersQuery = useQuery({
    queryKey: ['mes-work-center-options'],
    queryFn: () => mesWorkCenterApi.getOptions(),
  });

  const equipmentsQuery = useQuery({
    queryKey: ['mes-equipments', appliedKeyword, statusFilter],
    queryFn: () =>
      mesEquipmentApi.getPage({
        page: 1,
        pageSize: 50,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(statusFilter !== 'ALL' ? { status: statusFilter } : {}),
      }),
  });

  const equipOptionsQuery = useQuery({
    queryKey: ['mes-equipment-options'],
    queryFn: () => mesEquipmentApi.getOptions(),
  });

  const plansQuery = useQuery({
    queryKey: ['mes-maint-plans', appliedKeyword],
    queryFn: () =>
      mesEquipmentApi.getMaintenancePlans({
        page: 1,
        pageSize: 50,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
    enabled: tab === 'plans',
  });

  const recordsQuery = useQuery({
    queryKey: ['mes-maint-records'],
    queryFn: () =>
      mesEquipmentApi.getMaintenanceRecords({
        page: 1,
        pageSize: 50,
      }),
    enabled: tab === 'records',
  });

  const downtimesQuery = useQuery({
    queryKey: ['mes-equip-downtimes'],
    queryFn: () =>
      mesEquipmentApi.getDowntimes({
        page: 1,
        pageSize: 50,
      }),
    enabled: tab === 'downtimes',
  });

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['mes-equipments'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-equipment-options'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-maint-plans'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-maint-records'] }),
      queryClient.invalidateQueries({ queryKey: ['mes-equip-downtimes'] }),
    ]);
  };

  const saveEquipMutation = useMutation({
    mutationFn: () => {
      const payload = {
        equipmentCode: eqCode.trim(),
        equipmentName: eqName.trim(),
        category: eqCategory.trim() || undefined,
        model: eqModel.trim() || undefined,
        serialNo: eqSerialNo.trim() || undefined,
        workCenterId: eqWcId || undefined,
        status: eqStatus,
        remark: eqRemark.trim() || undefined,
      };
      return editingEquip
        ? mesEquipmentApi.update(editingEquip.id, payload)
        : mesEquipmentApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingEquip ? '设备台账已更新' : '设备台账已创建');
      setEquipDialogOpen(false);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存设备台账失败');
    },
  });

  const deleteEquipMutation = useMutation({
    mutationFn: (id: string) => mesEquipmentApi.remove(id),
    onSuccess: async () => {
      toast.success('设备台账已删除');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除设备失败');
    },
  });

  const statusMutation = useMutation({
    mutationFn: () => {
      if (!statusTarget) throw new Error('请选择目标设备');
      return mesEquipmentApi.changeStatus(statusTarget.id, {
        status: nextStatus,
        reasonCode: statusReasonCode,
        reasonName: statusReasonName.trim() || undefined,
      });
    },
    onSuccess: async (updated) => {
      toast.success(`设备「${updated.equipmentCode}」状态已切换为 ${updated.status}`);
      setStatusTarget(null);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '状态切换失败');
    },
  });

  const createPlanMutation = useMutation({
    mutationFn: () =>
      mesEquipmentApi.createMaintenancePlan({
        planName: planName.trim(),
        equipmentId: planEquipId,
        planType,
        cycleDays: Number(planCycleDays) || 7,
        nextDueDate: planNextDueDate || undefined,
        enabled: true,
        remark: planRemark.trim() || undefined,
      }),
    onSuccess: async () => {
      toast.success('点检/保养计划已创建');
      setPlanDialogOpen(false);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建计划失败');
    },
  });

  const generateDueMutation = useMutation({
    mutationFn: () => mesEquipmentApi.generateDueMaintenance(),
    onSuccess: async (res) => {
      toast.success(
        `到期扫描完成：新生成 ${res.generatedCount} 条待办任务（跳过 ${res.skippedCount} 条）`,
      );
      setTab('records');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '扫描到期计划失败');
    },
  });

  const completeRecordMutation = useMutation({
    mutationFn: () => {
      if (!execTarget) throw new Error('请选择点检/保养任务');
      return mesEquipmentApi.completeMaintenanceRecord(execTarget.id, {
        result: execResult,
        triggerEquipmentDown: execResult === 'abnormal' && execTriggerDown,
        remark: execRemark.trim() || undefined,
      });
    },
    onSuccess: async () => {
      toast.success('点检/保养任务已完成并关闭关联协同任务');
      setExecTarget(null);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '提交点检结果失败');
    },
  });

  const openCreateEquip = () => {
    setEditingEquip(null);
    setEqCode('');
    setEqName('');
    setEqCategory('');
    setEqModel('');
    setEqSerialNo('');
    setEqWcId('');
    setEqStatus('Running');
    setEqRemark('');
    setEquipDialogOpen(true);
  };

  const openEditEquip = (eq: MesEquipmentDto) => {
    setEditingEquip(eq);
    setEqCode(eq.equipmentCode);
    setEqName(eq.equipmentName);
    setEqCategory(eq.category ?? '');
    setEqModel(eq.model ?? '');
    setEqSerialNo(eq.serialNo ?? '');
    setEqWcId(eq.workCenterId ?? '');
    setEqStatus((eq.status as EquipmentStatus) || 'Running');
    setEqRemark(eq.remark ?? '');
    setEquipDialogOpen(true);
  };

  const workCenterOptions = (workCentersQuery.data ?? []).map((w) => ({
    value: w.id,
    label: `${w.code} · ${w.name}`,
  }));

  const equipmentOptions = (equipOptionsQuery.data ?? []).map((e) => ({
    value: e.id,
    label: `${e.equipmentCode} · ${e.equipmentName}`,
  }));

  const equipments = equipmentsQuery.data?.items ?? [];
  const plans = plansQuery.data?.items ?? [];
  const records = recordsQuery.data?.items ?? [];
  const downtimes = downtimesQuery.data?.items ?? [];

  return (
    <div className="space-y-4">
      <PageHeader
        title="设备台账与点检保养"
        subtitle="设备主数据与工作中心绑定、状态与停机流水追踪、周期性点检/保养计划与 SysTask 闭环"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="outline" size="sm" onClick={() => void refreshAll()}>
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            {canUpdate ? (
              <Button
                variant="secondary"
                size="sm"
                disabled={generateDueMutation.isPending}
                onClick={() => generateDueMutation.mutate()}
              >
                <CalendarCheck2 className="mr-1.5 h-4 w-4" />
                扫描生成到期任务
              </Button>
            ) : null}
            {canCreate && tab === 'plans' ? (
              <Button
                size="sm"
                onClick={() => {
                  setPlanName('');
                  setPlanEquipId(equipments[0]?.id ?? '');
                  setPlanType('inspect');
                  setPlanCycleDays('7');
                  setPlanNextDueDate(todayIsoDate());
                  setPlanRemark('');
                  setPlanDialogOpen(true);
                }}
              >
                <Plus className="mr-1.5 h-4 w-4" />
                新建点检计划
              </Button>
            ) : null}
            {canCreate && tab !== 'plans' ? (
              <Button size="sm" onClick={openCreateEquip}>
                <Plus className="mr-1.5 h-4 w-4" />
                新增设备
              </Button>
            ) : null}
          </div>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-2">
            <div className="relative w-64">
              <Search className="pointer-events-none absolute top-2.5 left-2.5 h-4 w-4 text-muted-foreground" />
              <Input
                className="pl-8"
                placeholder="搜设备编码 / 名称 / 型号"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') setAppliedKeyword(keyword.trim());
                }}
              />
            </div>
            {tab === 'equipments' ? (
              <div className="w-40">
                <SimpleSelect
                  aria-label="筛选设备状态"
                  value={statusFilter}
                  onValueChange={setStatusFilter}
                  options={[
                    { value: 'ALL', label: '全部状态' },
                    { value: 'Running', label: '运行中' },
                    { value: 'Idle', label: '待机中' },
                    { value: 'Maintenance', label: '保养中' },
                    { value: 'Down', label: '故障停机' },
                    { value: 'Retired', label: '已报废' },
                  ]}
                />
              </div>
            ) : null}
            <Button
              variant="secondary"
              size="sm"
              onClick={() => setAppliedKeyword(keyword.trim())}
            >
              查询
            </Button>
          </div>
        </CardHeader>

        <CardContent>
          <Tabs
            value={tab}
            onValueChange={(v) =>
              setTab(v as 'equipments' | 'plans' | 'records' | 'downtimes')
            }
          >
            <TabsList>
              <TabsTrigger value="equipments">
                设备台账 ({equipments.length})
              </TabsTrigger>
              <TabsTrigger value="plans">点检保养计划</TabsTrigger>
              <TabsTrigger value="records">点检保养任务</TabsTrigger>
              <TabsTrigger value="downtimes">停机记录流水</TabsTrigger>
            </TabsList>

            <TabsContent value="equipments" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>设备编码</TableHead>
                    <TableHead>设备名称</TableHead>
                    <TableHead>类别 / 型号</TableHead>
                    <TableHead>绑定工作中心</TableHead>
                    <TableHead>运行状态</TableHead>
                    <TableHead>当前停机信息</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {equipments.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={7} className="py-8 text-center text-muted-foreground">
                        暂无设备台账数据
                      </TableCell>
                    </TableRow>
                  ) : (
                    equipments.map((eq) => {
                      const meta = STATUS_META[eq.status] ?? {
                        label: eq.status,
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={eq.id}>
                          <TableCell className="font-mono text-xs font-semibold">
                            {eq.equipmentCode}
                          </TableCell>
                          <TableCell className="font-medium">{eq.equipmentName}</TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {[eq.category, eq.model].filter(Boolean).join(' · ') || '-'}
                          </TableCell>
                          <TableCell>
                            {eq.workCenterName ? (
                              <span className="inline-flex items-center gap-1 text-xs font-medium">
                                <Link2 className="h-3.5 w-3.5 text-blue-600" />
                                {eq.workCenterCode} {eq.workCenterName}
                              </span>
                            ) : (
                              <span className="text-xs text-muted-foreground">未绑定</span>
                            )}
                          </TableCell>
                          <TableCell>
                            <Badge variant={meta.variant}>{meta.label}</Badge>
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {eq.activeDowntimeId
                              ? `${eq.activeDowntimeReasonName || '停机中'} (${eq.activeDowntimeStartAt?.slice(0, 16).replace('T', ' ') ?? ''})`
                              : '-'}
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1">
                              {canUpdate ? (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  aria-label={`切换状态 ${eq.equipmentCode}`}
                                  onClick={() => {
                                    setStatusTarget(eq);
                                    setNextStatus(
                                      eq.status === 'Down' || eq.status === 'Maintenance'
                                        ? 'Running'
                                        : 'Down',
                                    );
                                    setStatusReasonCode('breakdown');
                                    setStatusReasonName('');
                                  }}
                                >
                                  <Activity className="h-3.5 w-3.5" />
                                </Button>
                              ) : null}
                              {canUpdate ? (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  aria-label={`编辑设备 ${eq.equipmentCode}`}
                                  onClick={() => openEditEquip(eq)}
                                >
                                  <Settings2 className="h-3.5 w-3.5" />
                                </Button>
                              ) : null}
                              {canDelete ? (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  aria-label={`删除设备 ${eq.equipmentCode}`}
                                  onClick={() => deleteEquipMutation.mutate(eq.id)}
                                >
                                  <Trash2 className="h-3.5 w-3.5 text-destructive" />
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

            <TabsContent value="plans" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>计划编号</TableHead>
                    <TableHead>计划名称</TableHead>
                    <TableHead>关联设备</TableHead>
                    <TableHead>类型</TableHead>
                    <TableHead>周期(天)</TableHead>
                    <TableHead>下次到期日</TableHead>
                    <TableHead>上次执行</TableHead>
                    <TableHead>状态</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {plans.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={8} className="py-8 text-center text-muted-foreground">
                        暂无点检/保养计划
                      </TableCell>
                    </TableRow>
                  ) : (
                    plans.map((p) => (
                      <TableRow key={p.id}>
                        <TableCell className="font-mono text-xs font-semibold">
                          {p.planCode}
                        </TableCell>
                        <TableCell className="font-medium">{p.planName}</TableCell>
                        <TableCell>
                          {p.equipmentCode} · {p.equipmentName}
                        </TableCell>
                        <TableCell>
                          <Badge variant={p.planType === 'inspect' ? 'info' : 'indigo'}>
                            {PLAN_TYPE_LABEL[p.planType] ?? p.planType}
                          </Badge>
                        </TableCell>
                        <TableCell>{p.cycleDays} 天</TableCell>
                        <TableCell>{p.nextDueDate.slice(0, 10)}</TableCell>
                        <TableCell className="text-xs text-muted-foreground">
                          {p.lastExecutedAt ? p.lastExecutedAt.slice(0, 10) : '-'}
                        </TableCell>
                        <TableCell>
                          <Badge variant={p.enabled ? 'success' : 'secondary'}>
                            {p.enabled ? '启用' : '停用'}
                          </Badge>
                        </TableCell>
                      </TableRow>
                    ))
                  )}
                </TableBody>
              </Table>
            </TabsContent>

            <TabsContent value="records" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>计划编号 / 名称</TableHead>
                    <TableHead>设备</TableHead>
                    <TableHead>类型</TableHead>
                    <TableHead>到期日</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead>结论</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {records.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={7} className="py-8 text-center text-muted-foreground">
                        暂无点检/保养任务记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    records.map((r) => (
                      <TableRow key={r.id}>
                        <TableCell>
                          <div className="font-mono text-xs font-semibold">{r.planCode}</div>
                          <div className="text-xs text-muted-foreground">{r.planName}</div>
                        </TableCell>
                        <TableCell>
                          {r.equipmentCode} · {r.equipmentName}
                        </TableCell>
                        <TableCell>{PLAN_TYPE_LABEL[r.planType] ?? r.planType}</TableCell>
                        <TableCell>{r.dueDate.slice(0, 10)}</TableCell>
                        <TableCell>
                          <Badge variant={r.status === 'Completed' ? 'success' : 'warning'}>
                            {r.status === 'Completed' ? '已完成' : '待执行'}
                          </Badge>
                        </TableCell>
                        <TableCell>
                          {r.result ? (
                            <Badge variant={r.result === 'normal' ? 'success' : 'destructive'}>
                              {r.result === 'normal' ? '正常' : '异常'}
                            </Badge>
                          ) : (
                            '-'
                          )}
                        </TableCell>
                        <TableCell className="text-right">
                          {canUpdate && r.status === 'Pending' ? (
                            <Button
                              variant="outline"
                              size="sm"
                              onClick={() => {
                                setExecTarget(r);
                                setExecResult('normal');
                                setExecTriggerDown(false);
                                setExecRemark('');
                              }}
                            >
                              <Wrench className="mr-1 h-3.5 w-3.5" />
                              执行确认
                            </Button>
                          ) : null}
                        </TableCell>
                      </TableRow>
                    ))
                  )}
                </TableBody>
              </Table>
            </TabsContent>

            <TabsContent value="downtimes" className="mt-3">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>设备</TableHead>
                    <TableHead>工作中心</TableHead>
                    <TableHead>停机原因</TableHead>
                    <TableHead>开始时间</TableHead>
                    <TableHead>结束时间</TableHead>
                    <TableHead className="text-right">停机时长(分)</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {downtimes.length === 0 ? (
                    <TableRow>
                      <TableCell colSpan={6} className="py-8 text-center text-muted-foreground">
                        暂无停机记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    downtimes.map((d) => (
                      <TableRow key={d.id}>
                        <TableCell>
                          {d.equipmentCode} · {d.equipmentName}
                        </TableCell>
                        <TableCell>{d.workCenterName || '-'}</TableCell>
                        <TableCell>{d.reasonName}</TableCell>
                        <TableCell className="text-xs">
                          {d.startAt.slice(0, 19).replace('T', ' ')}
                        </TableCell>
                        <TableCell className="text-xs">
                          {d.endAt ? d.endAt.slice(0, 19).replace('T', ' ') : '进行中'}
                        </TableCell>
                        <TableCell className="text-right font-mono font-semibold">
                          {d.durationMinutes}
                        </TableCell>
                      </TableRow>
                    ))
                  )}
                </TableBody>
              </Table>
            </TabsContent>
          </Tabs>
        </CardContent>
      </Card>

      {/* 新增/编辑设备弹窗 */}
      <Dialog open={equipDialogOpen} onOpenChange={setEquipDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{editingEquip ? '编辑设备台账' : '新增设备台账'}</DialogTitle>
            <DialogDescription>维护设备基础档案并可绑定到目标工作中心。</DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div className="grid grid-cols-2 gap-3">
              <div>
                <Label htmlFor="eq-code">设备编码</Label>
                <Input
                  id="eq-code"
                  value={eqCode}
                  onChange={(e) => setEqCode(e.target.value)}
                  placeholder="如 CNC-001"
                />
              </div>
              <div>
                <Label htmlFor="eq-name">设备名称</Label>
                <Input
                  id="eq-name"
                  value={eqName}
                  onChange={(e) => setEqName(e.target.value)}
                  placeholder="如 五轴立式加工中心"
                />
              </div>
            </div>
            <div className="grid grid-cols-3 gap-3">
              <div>
                <Label htmlFor="eq-category">类别</Label>
                <Input
                  id="eq-category"
                  value={eqCategory}
                  onChange={(e) => setEqCategory(e.target.value)}
                  placeholder="CNC/SMT"
                />
              </div>
              <div>
                <Label htmlFor="eq-model">型号</Label>
                <Input
                  id="eq-model"
                  value={eqModel}
                  onChange={(e) => setEqModel(e.target.value)}
                />
              </div>
              <div>
                <Label htmlFor="eq-serial">出厂序列号</Label>
                <Input
                  id="eq-serial"
                  value={eqSerialNo}
                  onChange={(e) => setEqSerialNo(e.target.value)}
                />
              </div>
            </div>
            <div className="grid grid-cols-2 gap-3">
              <div>
                <Label>绑定工作中心（可选）</Label>
                <SimpleSelect
                  allowClear
                  clearLabel="暂不绑定"
                  options={workCenterOptions}
                  value={eqWcId}
                  onValueChange={setEqWcId}
                />
              </div>
              <div>
                <Label>当前状态</Label>
                <SimpleSelect
                  options={[
                    { value: 'Running', label: '运行中 (Running)' },
                    { value: 'Idle', label: '待机中 (Idle)' },
                    { value: 'Maintenance', label: '保养中 (Maintenance)' },
                    { value: 'Down', label: '故障停机 (Down)' },
                    { value: 'Retired', label: '已报废 (Retired)' },
                  ]}
                  value={eqStatus}
                  onValueChange={(v) => setEqStatus(v as EquipmentStatus)}
                />
              </div>
            </div>
            <div>
              <Label htmlFor="eq-remark">备注</Label>
              <Textarea
                id="eq-remark"
                rows={2}
                value={eqRemark}
                onChange={(e) => setEqRemark(e.target.value)}
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={() => setEquipDialogOpen(false)}>
              取消
            </Button>
            <Button
              disabled={saveEquipMutation.isPending}
              onClick={() => saveEquipMutation.mutate()}
            >
              保存设备
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 设备状态切换弹窗 */}
      <Dialog open={Boolean(statusTarget)} onOpenChange={(o) => !o && setStatusTarget(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>切换设备状态 · {statusTarget?.equipmentCode}</DialogTitle>
            <DialogDescription>
              切换为 Down/Maintenance 将自动开启停机记录；恢复 Running/Idle 将自动结束停机并计算时长。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div>
              <Label>目标状态</Label>
              <SimpleSelect
                options={[
                  { value: 'Running', label: '运行中 (Running)' },
                  { value: 'Idle', label: '待机中 (Idle)' },
                  { value: 'Maintenance', label: '保养中 (Maintenance)' },
                  { value: 'Down', label: '故障停机 (Down)' },
                ]}
                value={nextStatus}
                onValueChange={(v) => setNextStatus(v as EquipmentStatus)}
              />
            </div>
            {nextStatus === 'Down' || nextStatus === 'Maintenance' ? (
              <>
                <div>
                  <Label>停机原因分类</Label>
                  <SimpleSelect
                    options={[
                      { value: 'breakdown', label: '设备故障 (breakdown)' },
                      { value: 'maintenance', label: '计划保养 (maintenance)' },
                      { value: 'changeover', label: '换型调试 (changeover)' },
                      { value: 'material_wait', label: '待料停机 (material_wait)' },
                      { value: 'quality_stop', label: '质量停机 (quality_stop)' },
                      { value: 'other', label: '其他 (other)' },
                    ]}
                    value={statusReasonCode}
                    onValueChange={setStatusReasonCode}
                  />
                </div>
                <div>
                  <Label htmlFor="status-reason-name">停机详细说明</Label>
                  <Input
                    id="status-reason-name"
                    value={statusReasonName}
                    onChange={(e) => setStatusReasonName(e.target.value)}
                    placeholder="如：主轴伺服报警"
                  />
                </div>
              </>
            ) : null}
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setStatusTarget(null)}>
              取消
            </Button>
            <Button
              disabled={statusMutation.isPending}
              onClick={() => statusMutation.mutate()}
            >
              确认切换
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 新建点检/保养计划弹窗 */}
      <Dialog open={planDialogOpen} onOpenChange={setPlanDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>新建点检 / 保养计划</DialogTitle>
            <DialogDescription>设定周期天数与下次到期日期，到期扫描后自动生成 SysTask。</DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div>
              <Label htmlFor="plan-name">计划名称</Label>
              <Input
                id="plan-name"
                value={planName}
                onChange={(e) => setPlanName(e.target.value)}
                placeholder="如 CNC 日常点检"
              />
            </div>
            <div>
              <Label>关联设备</Label>
              <SimpleSelect
                options={equipmentOptions}
                value={planEquipId}
                onValueChange={setPlanEquipId}
              />
            </div>
            <div className="grid grid-cols-3 gap-3">
              <div>
                <Label>类型</Label>
                <SimpleSelect
                  options={[
                    { value: 'inspect', label: '日常点检' },
                    { value: 'maintain', label: '周期保养' },
                  ]}
                  value={planType}
                  onValueChange={(v) => setPlanType(v as 'inspect' | 'maintain')}
                />
              </div>
              <div>
                <Label htmlFor="plan-cycle">周期(天)</Label>
                <Input
                  id="plan-cycle"
                  type="number"
                  min={1}
                  value={planCycleDays}
                  onChange={(e) => setPlanCycleDays(e.target.value)}
                />
              </div>
              <div>
                <Label htmlFor="plan-due">下次到期日</Label>
                <Input
                  id="plan-due"
                  type="date"
                  value={planNextDueDate}
                  onChange={(e) => setPlanNextDueDate(e.target.value)}
                />
              </div>
            </div>
            <div>
              <Label htmlFor="plan-remark">点检要求说明</Label>
              <Textarea
                id="plan-remark"
                rows={2}
                value={planRemark}
                onChange={(e) => setPlanRemark(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setPlanDialogOpen(false)}>
              取消
            </Button>
            <Button
              disabled={createPlanMutation.isPending}
              onClick={() => createPlanMutation.mutate()}
            >
              创建计划
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 执行点检/保养确认弹窗 */}
      <Dialog open={Boolean(execTarget)} onOpenChange={(o) => !o && setExecTarget(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>执行点检/保养 · {execTarget?.planName}</DialogTitle>
            <DialogDescription>
              确认结果后将同步关闭任务中心待办并推进计划下次到期时间。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div>
              <Label>点检/保养结论</Label>
              <SimpleSelect
                options={[
                  { value: 'normal', label: '正常 (normal)' },
                  { value: 'abnormal', label: '异常 (abnormal)' },
                ]}
                value={execResult}
                onValueChange={(v) => setExecResult(v as 'normal' | 'abnormal')}
              />
            </div>
            {execResult === 'abnormal' ? (
              <div className="flex items-center gap-2">
                <Checkbox
                  id="exec-trigger-down"
                  checked={execTriggerDown}
                  onCheckedChange={(v) => setExecTriggerDown(Boolean(v))}
                />
                <Label htmlFor="exec-trigger-down">
                  异常同步将设备置为故障停机（Down）并记录停机
                </Label>
              </div>
            ) : null}
            <div>
              <Label htmlFor="exec-remark">执行说明</Label>
              <Textarea
                id="exec-remark"
                rows={2}
                value={execRemark}
                onChange={(e) => setExecRemark(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setExecTarget(null)}>
              取消
            </Button>
            <Button
              disabled={completeRecordMutation.isPending}
              onClick={() => completeRecordMutation.mutate()}
            >
              确认完成
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default EquipmentPage;
