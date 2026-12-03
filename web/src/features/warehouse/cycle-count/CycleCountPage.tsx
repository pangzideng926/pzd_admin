import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Calculator,
  ClipboardCheck,
  Edit3,
  History,
  Loader2,
  Play,
  Plus,
  Search,
  Settings2,
  ShieldCheck,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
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
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { formatDate, formatDateTime, formatQty } from '@/features/inventory/utils';
import {
  CYCLE_COUNT_PERMISSIONS,
  cycleCountApi,
  cycleCountMasterDataApi,
} from './api';
import type {
  AbcClass,
  CycleCountRuleDto,
  CycleCountRunLogDto,
  CycleCountVarianceEvalResultDto,
  MaterialAbcDto,
} from './types';

const ABC_OPTIONS: Array<{ value: AbcClass; label: string }> = [
  { value: 'A', label: 'A 类（高频）' },
  { value: 'B', label: 'B 类（常规）' },
  { value: 'C', label: 'C 类（低频）' },
];

export function CycleCountPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canSelect = auth.hasPermission(CYCLE_COUNT_PERMISSIONS.Select);
  const canUpdate = auth.hasPermission(CYCLE_COUNT_PERMISSIONS.Update);
  const canGenerate = auth.hasPermission(CYCLE_COUNT_PERMISSIONS.Generate);

  const [activeTab, setActiveTab] = useState<'abc' | 'rules' | 'logs'>('abc');

  // Master data
  const warehousesQuery = useQuery({
    queryKey: ['cc-warehouses'],
    queryFn: () => cycleCountMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const warehouseOptions = useMemo(
    () =>
      (warehousesQuery.data ?? []).map((w) => ({
        value: w.id,
        label: `${w.code} · ${w.name}`,
      })),
    [warehousesQuery.data],
  );

  // -------------------- ABC 分类列表 --------------------
  const [abcPage, setAbcPage] = useState(1);
  const [abcPageSize, setAbcPageSize] = useState(10);
  const [abcDraft, setAbcDraft] = useState({
    warehouseId: '',
    abcClass: '',
    dueOnly: false,
    keyword: '',
  });
  const [abcApplied, setAbcApplied] = useState(abcDraft);

  const abcQueryParams = useMemo(
    () => ({
      ...(abcApplied.warehouseId ? { warehouseId: abcApplied.warehouseId } : {}),
      ...(abcApplied.abcClass ? { abcClass: abcApplied.abcClass } : {}),
      ...(abcApplied.dueOnly ? { dueOnly: true } : {}),
      ...(abcApplied.keyword.trim() ? { keyword: abcApplied.keyword.trim() } : {}),
      page: abcPage,
      pageSize: abcPageSize,
    }),
    [abcApplied, abcPage, abcPageSize],
  );

  const abcQuery = useQuery({
    queryKey: ['cc-abc-list', abcQueryParams],
    queryFn: () => cycleCountApi.listAbc(abcQueryParams),
    enabled: canSelect && activeTab === 'abc',
  });

  // 帕累托自动计算弹窗/参数
  const [calcDialogOpen, setCalcDialogOpen] = useState(false);
  const [calcForm, setCalcForm] = useState({
    warehouseId: '',
    lookbackDays: '90',
    metric: 'qty' as 'qty' | 'frequency',
    overwriteManual: false,
  });

  const recalculateMutation = useMutation({
    mutationFn: () =>
      cycleCountApi.recalculateAbc({
        warehouseId: calcForm.warehouseId || null,
        lookbackDays: Number(calcForm.lookbackDays) || 90,
        metric: calcForm.metric,
        overwriteManual: calcForm.overwriteManual,
      }),
    onSuccess: (res) => {
      toast.success(
        `已完成 ABC 分级：共 ${res.totalEvaluated} 项（A:${res.classACount} / B:${res.classBCount} / C:${res.classCCount}）`,
      );
      setCalcDialogOpen(false);
      queryClient.invalidateQueries({ queryKey: ['cc-abc-list'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : 'ABC 计算失败');
    },
  });

  // 手工编辑 ABC 弹窗
  const [editingAbc, setEditingAbc] = useState<MaterialAbcDto | null>(null);
  const [editAbcForm, setEditAbcForm] = useState({
    abcClass: 'A' as AbcClass,
    cycleDays: '7',
    varianceThresholdQty: '0',
    varianceThresholdPct: '0.05',
    remark: '',
  });

  const upsertAbcMutation = useMutation({
    mutationFn: () =>
      cycleCountApi.upsertAbc({
        materialId: editingAbc!.materialId,
        warehouseId: editingAbc!.warehouseId ?? null,
        abcClass: editAbcForm.abcClass,
        cycleDays: Number(editAbcForm.cycleDays) || 7,
        varianceThresholdQty: Number(editAbcForm.varianceThresholdQty) || 0,
        varianceThresholdPct: Number(editAbcForm.varianceThresholdPct) || 0,
        remark: editAbcForm.remark,
      }),
    onSuccess: () => {
      toast.success('已更新物料 ABC 分类配置');
      setEditingAbc(null);
      queryClient.invalidateQueries({ queryKey: ['cc-abc-list'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存失败');
    },
  });

  // -------------------- 循环盘点策略规则 --------------------
  const [ruleWarehouseFilter, setRuleWarehouseFilter] = useState('');
  const rulesQuery = useQuery({
    queryKey: ['cc-rules', ruleWarehouseFilter],
    queryFn: () => cycleCountApi.listRules(ruleWarehouseFilter || undefined),
    enabled: canSelect && activeTab === 'rules',
  });

  const [ruleDialogOpen, setRuleDialogOpen] = useState(false);
  const [editingRuleId, setEditingRuleId] = useState<string | null>(null);
  const [ruleForm, setRuleForm] = useState({
    ruleName: '',
    warehouseId: '',
    abcClass: 'A' as AbcClass,
    cycleDays: '7',
    maxItemsPerPlan: '50',
    varianceThresholdQty: '2',
    varianceThresholdPct: '0.02',
    enabled: true,
  });

  const saveRuleMutation = useMutation({
    mutationFn: () => {
      const payload = {
        ruleName: ruleForm.ruleName.trim(),
        warehouseId: ruleForm.warehouseId || null,
        abcClass: ruleForm.abcClass,
        cycleDays: Number(ruleForm.cycleDays) || 7,
        maxItemsPerPlan: Number(ruleForm.maxItemsPerPlan) || 50,
        varianceThresholdQty: Number(ruleForm.varianceThresholdQty) || 0,
        varianceThresholdPct: Number(ruleForm.varianceThresholdPct) || 0,
        enabled: ruleForm.enabled,
      };
      return editingRuleId
        ? cycleCountApi.updateRule(editingRuleId, payload)
        : cycleCountApi.createRule(payload);
    },
    onSuccess: () => {
      toast.success('已保存循环盘点规则');
      setRuleDialogOpen(false);
      setEditingRuleId(null);
      queryClient.invalidateQueries({ queryKey: ['cc-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存规则失败');
    },
  });

  // -------------------- 生成到期盘点单 & 复盘评估 --------------------
  const generateDueMutation = useMutation({
    mutationFn: () =>
      cycleCountApi.generateDuePlans({
        warehouseId: abcApplied.warehouseId || null,
        abcClass: (abcApplied.abcClass as AbcClass) || undefined,
      }),
    onSuccess: (res) => {
      if (res.generatedCount > 0) {
        toast.success(
          `已自动生成 ${res.generatedCount} 张标准盘点计划单（共 ${res.totalItemCount} 行）`,
        );
      } else if (res.skippedIdempotentCount > 0) {
        toast.info('今日已生成过循环盘点计划，已幂等跳过重复生单');
      } else {
        toast.info('当前没有到期需要盘点的在库物料');
      }
      queryClient.invalidateQueries({ queryKey: ['cc-abc-list'] });
      queryClient.invalidateQueries({ queryKey: ['cc-run-logs'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '生成盘点计划失败');
    },
  });

  const [logsPage, setLogsPage] = useState(1);
  const [logsPageSize, setLogsPageSize] = useState(10);
  const logsQuery = useQuery({
    queryKey: ['cc-run-logs', logsPage, logsPageSize],
    queryFn: () =>
      cycleCountApi.listRunLogs({ page: logsPage, pageSize: logsPageSize }),
    enabled: canSelect && activeTab === 'logs',
  });

  const [evalResult, setEvalResult] =
    useState<CycleCountVarianceEvalResultDto | null>(null);
  const evaluateVarianceMutation = useMutation({
    mutationFn: (planId: string) => cycleCountApi.evaluateVariance(planId),
    onSuccess: (res) => {
      setEvalResult(res);
      if (res.recountRequired) {
        toast.warning(
          `盘点单 ${res.planNo} 有 ${res.exceededCount} 行超差异阈值，已生成复盘待办任务`,
        );
      } else {
        toast.success(`盘点单 ${res.planNo} 差异均在阈值范围内`);
      }
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '差异复盘评估失败');
    },
  });

  // -------------------- Columns --------------------
  const abcColumns = useMemo<ColumnDef<MaterialAbcDto>[]>(
    () => [
      {
        accessorKey: 'materialCode',
        header: '物料',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.materialCode}</div>
            <div className="font-medium">{row.original.materialName}</div>
          </div>
        ),
      },
      {
        accessorKey: 'warehouseName',
        header: '适用仓库',
        cell: ({ row }) => row.original.warehouseName || '全局默认',
      },
      {
        accessorKey: 'abcClass',
        header: 'ABC 分类',
        cell: ({ row }) => (
          <div className="flex items-center gap-1.5">
            <Badge
              variant={
                row.original.abcClass === 'A'
                  ? 'destructive'
                  : row.original.abcClass === 'B'
                    ? 'warning'
                    : 'secondary'
              }
            >
              {row.original.abcClass} 类
            </Badge>
            <span className="text-xs text-muted-foreground">
              {row.original.autoClassified ? '自动' : '手工'}
            </span>
          </div>
        ),
      },
      {
        accessorKey: 'cycleDays',
        header: '周期(天)',
        cell: ({ row }) => `${row.original.cycleDays} 天`,
      },
      {
        accessorKey: 'varianceThresholdQty',
        header: '复盘阈值(数量 / 比例)',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {formatQty(row.original.varianceThresholdQty)} /{' '}
            {(row.original.varianceThresholdPct * 100).toFixed(1)}%
          </span>
        ),
      },
      {
        accessorKey: 'nextCountDate',
        header: '下次盘点日',
        cell: ({ row }) => (
          <div className="flex items-center gap-1.5">
            <span>
              {row.original.nextCountDate
                ? formatDate(row.original.nextCountDate)
                : '待首盘'}
            </span>
            {row.original.isDue ? <Badge variant="warning">已到期</Badge> : null}
          </div>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        cell: ({ row }) =>
          canUpdate ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() => {
                setEditingAbc(row.original);
                setEditAbcForm({
                  abcClass: row.original.abcClass,
                  cycleDays: String(row.original.cycleDays),
                  varianceThresholdQty: String(row.original.varianceThresholdQty),
                  varianceThresholdPct: String(row.original.varianceThresholdPct),
                  remark: row.original.remark ?? '',
                });
              }}
            >
              <Edit3 className="mr-1 h-3.5 w-3.5" />
              调整
            </Button>
          ) : null,
      },
    ],
    [canUpdate],
  );

  const ruleColumns = useMemo<ColumnDef<CycleCountRuleDto>[]>(
    () => [
      {
        accessorKey: 'ruleName',
        header: '规则名称',
      },
      {
        accessorKey: 'warehouseName',
        header: '适用仓库',
        cell: ({ row }) => row.original.warehouseName || '全部仓库',
      },
      {
        accessorKey: 'abcClass',
        header: 'ABC 分类',
        cell: ({ row }) => <Badge>{row.original.abcClass} 类</Badge>,
      },
      {
        accessorKey: 'cycleDays',
        header: '周期 / 单次上限',
        cell: ({ row }) =>
          `${row.original.cycleDays} 天 / ${row.original.maxItemsPerPlan} 行`,
      },
      {
        accessorKey: 'varianceThresholdQty',
        header: '差异阈值',
        cell: ({ row }) =>
          `数量 > ${formatQty(row.original.varianceThresholdQty)} 或 比例 > ${(row.original.varianceThresholdPct * 100).toFixed(1)}%`,
      },
      {
        accessorKey: 'enabled',
        header: '状态',
        cell: ({ row }) => (
          <Badge variant={row.original.enabled ? 'success' : 'secondary'}>
            {row.original.enabled ? '启用' : '停用'}
          </Badge>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        cell: ({ row }) =>
          canUpdate ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() => {
                setEditingRuleId(row.original.id);
                setRuleForm({
                  ruleName: row.original.ruleName,
                  warehouseId: row.original.warehouseId ?? '',
                  abcClass: row.original.abcClass,
                  cycleDays: String(row.original.cycleDays),
                  maxItemsPerPlan: String(row.original.maxItemsPerPlan),
                  varianceThresholdQty: String(row.original.varianceThresholdQty),
                  varianceThresholdPct: String(row.original.varianceThresholdPct),
                  enabled: row.original.enabled,
                });
                setRuleDialogOpen(true);
              }}
            >
              编辑
            </Button>
          ) : null,
      },
    ],
    [canUpdate],
  );

  const logColumns = useMemo<ColumnDef<CycleCountRunLogDto>[]>(
    () => [
      {
        accessorKey: 'runAt',
        header: '生单时间',
        cell: ({ row }) => formatDateTime(row.original.runAt),
      },
      {
        accessorKey: 'warehouseName',
        header: '仓库',
      },
      {
        accessorKey: 'abcClass',
        header: '分类范围',
        cell: ({ row }) => row.original.abcClass || 'ALL',
      },
      {
        accessorKey: 'generatedPlanNo',
        header: '盘点计划单号',
        cell: ({ row }) => (
          <span className="font-mono font-medium">
            {row.original.generatedPlanNo}
          </span>
        ),
      },
      {
        accessorKey: 'itemCount',
        header: '抽盘行数',
      },
      {
        id: 'actions',
        header: '复盘评估',
        cell: ({ row }) =>
          canGenerate ? (
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={evaluateVarianceMutation.isPending}
              onClick={() =>
                evaluateVarianceMutation.mutate(row.original.generatedPlanId)
              }
            >
              <ShieldCheck className="mr-1.5 h-3.5 w-3.5" />
              差异阈值复盘检查
            </Button>
          ) : null,
      },
    ],
    [canGenerate, evaluateVarianceMutation],
  );

  if (!canSelect) {
    return (
      <div className="space-y-4">
        <PageHeader title="循环盘点管理" subtitle="ABC 分类、盘点周期策略与差异阈值复盘" />
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无权访问</AlertTitle>
          <AlertDescription>
            当前账号缺少循环盘点查询权限（wms:cycle_count:select）。
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <PageHeader
        title="循环盘点管理"
        subtitle="基于出库帕累托分布自动计算物料 ABC 分类，按周期自动生成标准盘点计划并执行差异阈值复盘。"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            {canUpdate ? (
              <Button
                type="button"
                variant="outline"
                onClick={() => setCalcDialogOpen(true)}
              >
                <Calculator className="mr-1.5 h-4 w-4" />
                ABC 自动计算
              </Button>
            ) : null}
            {canGenerate ? (
              <Button
                type="button"
                disabled={generateDueMutation.isPending}
                onClick={() => generateDueMutation.mutate()}
              >
                {generateDueMutation.isPending ? (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" />
                ) : (
                  <Play className="mr-1.5 h-4 w-4" />
                )}
                一键生成到期盘点单
              </Button>
            ) : null}
          </div>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) => setActiveTab(v as 'abc' | 'rules' | 'logs')}
      >
        <TabsList>
          <TabsTrigger value="abc" className="gap-1.5">
            <ClipboardCheck className="h-4 w-4" />
            物料 ABC 分类
          </TabsTrigger>
          <TabsTrigger value="rules" className="gap-1.5">
            <Settings2 className="h-4 w-4" />
            盘点策略规则
          </TabsTrigger>
          <TabsTrigger value="logs" className="gap-1.5">
            <History className="h-4 w-4" />
            生单与复盘记录
          </TabsTrigger>
        </TabsList>

        <TabsContent value="abc" className="space-y-4">
          <DataTable
            data={abcQuery.data?.items ?? []}
            columns={abcColumns}
            getRowId={(r) => r.id}
            loading={abcQuery.isLoading}
            page={abcPage}
            pageSize={abcPageSize}
            total={abcQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setAbcPage(p);
              setAbcPageSize(ps);
            }}
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={abcDraft.warehouseId}
                  onValueChange={(v) => setAbcDraft((d) => ({ ...d, warehouseId: v }))}
                />
                <SimpleSelect
                  className="w-36"
                  placeholder="全部ABC分类"
                  allowClear
                  options={ABC_OPTIONS}
                  value={abcDraft.abcClass}
                  onValueChange={(v) => setAbcDraft((d) => ({ ...d, abcClass: v }))}
                />
                <Input
                  className="w-44"
                  placeholder="物料编码/名称"
                  value={abcDraft.keyword}
                  onChange={(e) => setAbcDraft((d) => ({ ...d, keyword: e.target.value }))}
                />
                <label className="flex items-center gap-1.5 text-sm">
                  <Checkbox
                    checked={abcDraft.dueOnly}
                    onCheckedChange={(checked) =>
                      setAbcDraft((d) => ({ ...d, dueOnly: Boolean(checked) }))
                    }
                  />
                  仅看已到期
                </label>
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setAbcPage(1);
                    setAbcApplied(abcDraft);
                  }}
                >
                  <Search className="mr-1.5 h-4 w-4" />
                  查询
                </Button>
              </div>
            }
          />
        </TabsContent>

        <TabsContent value="rules" className="space-y-4">
          <DataTable
            data={rulesQuery.data ?? []}
            columns={ruleColumns}
            getRowId={(r) => r.id}
            loading={rulesQuery.isLoading}
            searchSlot={
              <SimpleSelect
                className="w-48"
                placeholder="全部仓库"
                allowClear
                options={warehouseOptions}
                value={ruleWarehouseFilter}
                onValueChange={setRuleWarehouseFilter}
              />
            }
            actionsSlot={
              canUpdate ? (
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setEditingRuleId(null);
                    setRuleForm({
                      ruleName: '',
                      warehouseId: '',
                      abcClass: 'A',
                      cycleDays: '7',
                      maxItemsPerPlan: '50',
                      varianceThresholdQty: '2',
                      varianceThresholdPct: '0.02',
                      enabled: true,
                    });
                    setRuleDialogOpen(true);
                  }}
                >
                  <Plus className="mr-1.5 h-4 w-4" />
                  新增规则
                </Button>
              ) : null
            }
          />
        </TabsContent>

        <TabsContent value="logs" className="space-y-4">
          <DataTable
            data={logsQuery.data?.items ?? []}
            columns={logColumns}
            getRowId={(r) => r.id}
            loading={logsQuery.isLoading}
            page={logsPage}
            pageSize={logsPageSize}
            total={logsQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setLogsPage(p);
              setLogsPageSize(ps);
            }}
          />
        </TabsContent>
      </Tabs>

      {/* ABC 自动计算弹窗 */}
      <Dialog open={calcDialogOpen} onOpenChange={setCalcDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>ABC 自动分级计算</DialogTitle>
            <DialogDescription>
              按近 N 天出库流水帕累托累计占比（前 70% 为 A、70~90% 为 B、其余为 C）自动计算物料分类。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="space-y-1">
              <Label>适用仓库（留空为全局）</Label>
              <SimpleSelect
                placeholder="全局"
                allowClear
                options={warehouseOptions}
                value={calcForm.warehouseId}
                onValueChange={(v) => setCalcForm((f) => ({ ...f, warehouseId: v }))}
              />
            </div>
            <div className="space-y-1">
              <Label>回溯统计天数</Label>
              <Input
                type="number"
                min={1}
                value={calcForm.lookbackDays}
                onChange={(e) => setCalcForm((f) => ({ ...f, lookbackDays: e.target.value }))}
              />
            </div>
            <div className="space-y-1">
              <Label>统计维度</Label>
              <SimpleSelect
                options={[
                  { value: 'qty', label: '按出库数量帕累托' },
                  { value: 'frequency', label: '按出库频次帕累托' },
                ]}
                value={calcForm.metric}
                onValueChange={(v) =>
                  setCalcForm((f) => ({ ...f, metric: v as 'qty' | 'frequency' }))
                }
              />
            </div>
            <label className="flex items-center gap-2 text-sm">
              <Checkbox
                checked={calcForm.overwriteManual}
                onCheckedChange={(c) =>
                  setCalcForm((f) => ({ ...f, overwriteManual: Boolean(c) }))
                }
              />
              覆盖已手工调整的分类
            </label>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCalcDialogOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={recalculateMutation.isPending}
              onClick={() => recalculateMutation.mutate()}
            >
              确认计算
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 手工调整物料 ABC 弹窗 */}
      <Dialog
        open={Boolean(editingAbc)}
        onOpenChange={(open) => {
          if (!open) setEditingAbc(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>调整物料 ABC 分类</DialogTitle>
            <DialogDescription>
              {editingAbc?.materialCode} · {editingAbc?.materialName}
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="space-y-1">
              <Label>ABC 分类</Label>
              <SimpleSelect
                options={ABC_OPTIONS}
                value={editAbcForm.abcClass}
                onValueChange={(v) =>
                  setEditAbcForm((f) => ({ ...f, abcClass: v as AbcClass }))
                }
              />
            </div>
            <div className="grid grid-cols-3 gap-2">
              <div className="space-y-1">
                <Label>盘点周期(天)</Label>
                <Input
                  type="number"
                  min={1}
                  value={editAbcForm.cycleDays}
                  onChange={(e) =>
                    setEditAbcForm((f) => ({ ...f, cycleDays: e.target.value }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>差异数量阈值</Label>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={editAbcForm.varianceThresholdQty}
                  onChange={(e) =>
                    setEditAbcForm((f) => ({
                      ...f,
                      varianceThresholdQty: e.target.value,
                    }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>差异比例阈值</Label>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={editAbcForm.varianceThresholdPct}
                  onChange={(e) =>
                    setEditAbcForm((f) => ({
                      ...f,
                      varianceThresholdPct: e.target.value,
                    }))
                  }
                />
              </div>
            </div>
            <div className="space-y-1">
              <Label>备注</Label>
              <Input
                value={editAbcForm.remark}
                onChange={(e) =>
                  setEditAbcForm((f) => ({ ...f, remark: e.target.value }))
                }
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setEditingAbc(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={upsertAbcMutation.isPending}
              onClick={() => upsertAbcMutation.mutate()}
            >
              保存
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 新增/编辑规则弹窗 */}
      <Dialog open={ruleDialogOpen} onOpenChange={setRuleDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{editingRuleId ? '编辑循环盘点规则' : '新增循环盘点规则'}</DialogTitle>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="space-y-1">
              <Label>规则名称</Label>
              <Input
                value={ruleForm.ruleName}
                onChange={(e) =>
                  setRuleForm((f) => ({ ...f, ruleName: e.target.value }))
                }
              />
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>适用仓库</Label>
                <SimpleSelect
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={ruleForm.warehouseId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, warehouseId: v }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>ABC 分类</Label>
                <SimpleSelect
                  options={ABC_OPTIONS}
                  value={ruleForm.abcClass}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, abcClass: v as AbcClass }))
                  }
                />
              </div>
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>周期天数</Label>
                <Input
                  type="number"
                  min={1}
                  value={ruleForm.cycleDays}
                  onChange={(e) =>
                    setRuleForm((f) => ({ ...f, cycleDays: e.target.value }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>单次最大抽盘行数</Label>
                <Input
                  type="number"
                  min={1}
                  value={ruleForm.maxItemsPerPlan}
                  onChange={(e) =>
                    setRuleForm((f) => ({
                      ...f,
                      maxItemsPerPlan: e.target.value,
                    }))
                  }
                />
              </div>
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>差异数量阈值</Label>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={ruleForm.varianceThresholdQty}
                  onChange={(e) =>
                    setRuleForm((f) => ({
                      ...f,
                      varianceThresholdQty: e.target.value,
                    }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>差异比例阈值(如0.05)</Label>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={ruleForm.varianceThresholdPct}
                  onChange={(e) =>
                    setRuleForm((f) => ({
                      ...f,
                      varianceThresholdPct: e.target.value,
                    }))
                  }
                />
              </div>
            </div>
            <div className="flex items-center justify-between pt-1">
              <Label>启用规则</Label>
              <Switch
                checked={ruleForm.enabled}
                onCheckedChange={(checked) =>
                  setRuleForm((f) => ({ ...f, enabled: checked }))
                }
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setRuleDialogOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={saveRuleMutation.isPending}
              onClick={() => saveRuleMutation.mutate()}
            >
              保存规则
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 差异阈值复盘结果弹窗 */}
      <Dialog
        open={Boolean(evalResult)}
        onOpenChange={(open) => {
          if (!open) setEvalResult(null);
        }}
      >
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>差异阈值复盘结果 · {evalResult?.planNo}</DialogTitle>
            <DialogDescription>
              共 {evalResult?.totalLines ?? 0} 行，超阈值需复盘 {evalResult?.exceededCount ?? 0} 行
              {evalResult?.createdTaskId
                ? `（已生成复盘待办任务 #${evalResult.createdTaskId}）`
                : ''}
            </DialogDescription>
          </DialogHeader>
          <div className="max-h-72 space-y-2 overflow-y-auto py-2">
            {(evalResult?.lines ?? []).map((line) => (
              <div
                key={line.lineId}
                className="flex items-center justify-between rounded-md border p-2 text-sm"
              >
                <div>
                  <div className="font-medium">
                    {line.materialCode} · {line.materialName}
                  </div>
                  <div className="text-xs text-muted-foreground">
                    账面 {formatQty(line.bookQty)} / 实盘 {formatQty(line.countedQty)} / 差异{' '}
                    {formatQty(line.diffQty)}
                  </div>
                </div>
                <Badge variant={line.needsRecount ? 'destructive' : 'success'}>
                  {line.needsRecount ? line.reason || '需复盘' : '正常'}
                </Badge>
              </div>
            ))}
          </div>
          <DialogFooter>
            <Button type="button" onClick={() => setEvalResult(null)}>
              关闭
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default CycleCountPage;
