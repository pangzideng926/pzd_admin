import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowRightLeft,
  Edit3,
  ListChecks,
  Loader2,
  Play,
  Plus,
  Search,
  Settings2,
  Trash2,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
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
import { formatDateTime, formatQty } from '@/features/inventory/utils';
import {
  REPLENISH_PERMISSIONS,
  putawayReplenishMasterDataApi,
  replenishmentApi,
} from './api';
import type { ReplenishRuleDto, ReplenishTaskDto } from './types';

const TASK_STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Open: { label: '待执行', variant: 'warning' },
  InProgress: { label: '执行中', variant: 'info' },
  Completed: { label: '已完成', variant: 'success' },
  Cancelled: { label: '已取消', variant: 'secondary' },
};

export function ReplenishmentPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canSelect = auth.hasPermission(REPLENISH_PERMISSIONS.Select);
  const canCreate = auth.hasPermission(REPLENISH_PERMISSIONS.Create);
  const canUpdate = auth.hasPermission(REPLENISH_PERMISSIONS.Update);
  const canDelete = auth.hasPermission(REPLENISH_PERMISSIONS.Delete);
  const canCancel = auth.hasPermission(REPLENISH_PERMISSIONS.Other);

  const [activeTab, setActiveTab] = useState<'tasks' | 'rules'>('tasks');

  // Master data
  const warehousesQuery = useQuery({
    queryKey: ['rep-warehouses'],
    queryFn: () => putawayReplenishMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });
  const locationsQuery = useQuery({
    queryKey: ['rep-locations'],
    queryFn: () => putawayReplenishMasterDataApi.listLocations(),
    enabled: canSelect,
  });
  const materialsQuery = useQuery({
    queryKey: ['rep-materials'],
    queryFn: () => putawayReplenishMasterDataApi.listMaterials(),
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
  const materialOptions = useMemo(
    () =>
      (materialsQuery.data ?? []).map((m) => ({
        value: m.id,
        label: `${m.code} · ${m.name}`,
      })),
    [materialsQuery.data],
  );

  // -------------------- Tasks Tab --------------------
  const [taskPage, setTaskPage] = useState(1);
  const [taskPageSize, setTaskPageSize] = useState(10);
  const [taskDraft, setTaskDraft] = useState({
    warehouseId: '',
    status: '',
    keyword: '',
  });
  const [taskApplied, setTaskApplied] = useState(taskDraft);

  const tasksQuery = useQuery({
    queryKey: ['rep-tasks', taskPage, taskPageSize, taskApplied],
    queryFn: () =>
      replenishmentApi.listTasks({
        page: taskPage,
        pageSize: taskPageSize,
        ...(taskApplied.warehouseId ? { warehouseId: taskApplied.warehouseId } : {}),
        ...(taskApplied.status ? { status: taskApplied.status } : {}),
        ...(taskApplied.keyword ? { keyword: taskApplied.keyword } : {}),
      }),
    enabled: canSelect && activeTab === 'tasks',
  });

  const scanMutation = useMutation({
    mutationFn: () =>
      replenishmentApi.scan({
        warehouseId: taskApplied.warehouseId || null,
      }),
    onSuccess: (res) => {
      if (res.generatedCount > 0) {
        toast.success(`已扫描生成 ${res.generatedCount} 条补货任务单`);
      } else if (res.skippedExistingTaskCount > 0) {
        toast.info('低库存规则均已存在未完结补货任务，已幂等跳过重复生单');
      } else {
        toast.info('当前拣货位库存充足或暂无可补存储库存');
      }
      void queryClient.invalidateQueries({ queryKey: ['rep-tasks'] });
      void queryClient.invalidateQueries({ queryKey: ['rep-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '扫描补货失败');
    },
  });

  const executeMutation = useMutation({
    mutationFn: (task: ReplenishTaskDto) =>
      replenishmentApi.executeTask(task.id, { qty: task.planQty }),
    onSuccess: (res) => {
      toast.success(`补货任务 ${res.taskNo} 已完成移库过账`);
      void queryClient.invalidateQueries({ queryKey: ['rep-tasks'] });
      void queryClient.invalidateQueries({ queryKey: ['rep-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '执行补货失败');
    },
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => replenishmentApi.cancelTask(id, 'Web端取消'),
    onSuccess: (res) => {
      toast.success(`补货任务 ${res.taskNo} 已取消`);
      void queryClient.invalidateQueries({ queryKey: ['rep-tasks'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '取消任务失败');
    },
  });

  // -------------------- Rules Tab --------------------
  const [rulePage, setRulePage] = useState(1);
  const [rulePageSize, setRulePageSize] = useState(10);
  const [ruleWarehouseFilter, setRuleWarehouseFilter] = useState('');

  const rulesQuery = useQuery({
    queryKey: ['rep-rules', rulePage, rulePageSize, ruleWarehouseFilter],
    queryFn: () =>
      replenishmentApi.listRules({
        page: rulePage,
        pageSize: rulePageSize,
        ...(ruleWarehouseFilter ? { warehouseId: ruleWarehouseFilter } : {}),
      }),
    enabled: canSelect && activeTab === 'rules',
  });

  const [ruleDialogOpen, setRuleDialogOpen] = useState(false);
  const [editingRuleId, setEditingRuleId] = useState<string | null>(null);
  const [ruleForm, setRuleForm] = useState({
    warehouseId: '',
    materialId: '',
    pickLocationId: '',
    sourceLocationId: '',
    minQty: '10',
    maxQty: '50',
    replenishUnitQty: '',
    enabled: true,
    remark: '',
  });

  const warehouseLocationOptions = useMemo(
    () =>
      (locationsQuery.data ?? [])
        .filter((l) => !ruleForm.warehouseId || l.warehouseId === ruleForm.warehouseId)
        .map((l) => ({
          value: l.id,
          label: `${l.code} · ${l.name}`,
        })),
    [locationsQuery.data, ruleForm.warehouseId],
  );

  const saveRuleMutation = useMutation({
    mutationFn: () => {
      const payload = {
        warehouseId: ruleForm.warehouseId,
        materialId: ruleForm.materialId,
        pickLocationId: ruleForm.pickLocationId,
        sourceLocationId: ruleForm.sourceLocationId || null,
        minQty: Number(ruleForm.minQty) || 0,
        maxQty: Number(ruleForm.maxQty) || 0,
        replenishUnitQty: ruleForm.replenishUnitQty.trim()
          ? Number(ruleForm.replenishUnitQty)
          : null,
        enabled: ruleForm.enabled,
        remark: ruleForm.remark.trim() || null,
      };
      return editingRuleId
        ? replenishmentApi.updateRule(editingRuleId, payload)
        : replenishmentApi.createRule(payload);
    },
    onSuccess: () => {
      toast.success('已保存补货规则');
      setRuleDialogOpen(false);
      setEditingRuleId(null);
      void queryClient.invalidateQueries({ queryKey: ['rep-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存规则失败');
    },
  });

  const deleteRuleMutation = useMutation({
    mutationFn: (id: string) => replenishmentApi.deleteRule(id),
    onSuccess: () => {
      toast.success('已删除补货规则');
      void queryClient.invalidateQueries({ queryKey: ['rep-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除规则失败');
    },
  });

  const taskColumns = useMemo<ColumnDef<ReplenishTaskDto>[]>(
    () => [
      {
        accessorKey: 'taskNo',
        header: '补货任务单号',
        cell: ({ row }) => (
          <span className="font-mono font-semibold">{row.original.taskNo}</span>
        ),
      },
      {
        accessorKey: 'warehouseName',
        header: '仓库',
      },
      {
        accessorKey: 'materialCode',
        header: '物料 / 批号',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.materialCode}</div>
            <div className="text-xs text-muted-foreground">
              {row.original.materialName}
              {row.original.lotNo ? ` · ${row.original.lotNo}` : ''}
            </div>
          </div>
        ),
      },
      {
        id: 'route',
        header: '存储位 → 拣货位',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {row.original.fromLocationCode} → {row.original.toLocationCode}
          </span>
        ),
      },
      {
        id: 'qty',
        header: '计划 / 实补',
        cell: ({ row }) => (
          <span className="font-mono">
            {formatQty(row.original.actualQty)} / {formatQty(row.original.planQty)}
          </span>
        ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        cell: ({ row }) => {
          const meta = TASK_STATUS_META[row.original.status] ?? {
            label: row.original.status,
            variant: 'outline' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'createdAt',
        header: '创建时间',
        cell: ({ row }) => formatDateTime(row.original.createdAt),
      },
      {
        id: 'actions',
        header: '操作',
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            {canUpdate &&
            ['Open', 'InProgress'].includes(row.original.status) ? (
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={executeMutation.isPending}
                onClick={() => executeMutation.mutate(row.original)}
              >
                <ArrowRightLeft className="mr-1 h-3.5 w-3.5" />
                执行补货
              </Button>
            ) : null}
            {canCancel &&
            ['Open', 'InProgress'].includes(row.original.status) ? (
              <Button
                type="button"
                size="sm"
                variant="ghost"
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
    ],
    [canCancel, canUpdate, cancelMutation, executeMutation],
  );

  const ruleColumns = useMemo<ColumnDef<ReplenishRuleDto>[]>(
    () => [
      {
        accessorKey: 'warehouseName',
        header: '仓库',
      },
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
        accessorKey: 'pickLocationCode',
        header: '拣货位 (当前可用)',
        cell: ({ row }) => (
          <div>
            <span className="font-mono font-semibold">
              {row.original.pickLocationCode}
            </span>
            <span className="ml-2 font-mono text-xs text-muted-foreground">
              可用 {formatQty(row.original.currentPickAvailable)}
            </span>
            {row.original.currentPickAvailable < row.original.minQty ? (
              <Badge variant="warning" className="ml-2">
                低于下限
              </Badge>
            ) : null}
          </div>
        ),
      },
      {
        accessorKey: 'sourceLocationCode',
        header: '源存储位',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {row.original.sourceLocationCode || '按 FIFO/FEFO 自动选取'}
          </span>
        ),
      },
      {
        id: 'bounds',
        header: '最小 / 最大 (倍数)',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {formatQty(row.original.minQty)} / {formatQty(row.original.maxQty)}
            {row.original.replenishUnitQty
              ? ` (×${formatQty(row.original.replenishUnitQty)})`
              : ''}
          </span>
        ),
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
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            {canUpdate ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                onClick={() => {
                  setEditingRuleId(row.original.id);
                  setRuleForm({
                    warehouseId: row.original.warehouseId,
                    materialId: row.original.materialId,
                    pickLocationId: row.original.pickLocationId,
                    sourceLocationId: row.original.sourceLocationId ?? '',
                    minQty: String(row.original.minQty),
                    maxQty: String(row.original.maxQty),
                    replenishUnitQty: row.original.replenishUnitQty
                      ? String(row.original.replenishUnitQty)
                      : '',
                    enabled: row.original.enabled,
                    remark: row.original.remark ?? '',
                  });
                  setRuleDialogOpen(true);
                }}
              >
                <Edit3 className="mr-1 h-3.5 w-3.5" />
                编辑
              </Button>
            ) : null}
            {canDelete ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="text-destructive"
                disabled={deleteRuleMutation.isPending}
                onClick={() => deleteRuleMutation.mutate(row.original.id)}
              >
                <Trash2 className="mr-1 h-3.5 w-3.5" />
                删除
              </Button>
            ) : null}
          </div>
        ),
      },
    ],
    [canDelete, canUpdate, deleteRuleMutation],
  );

  if (!canSelect) {
    return (
      <div className="space-y-4">
        <PageHeader title="补货规则与任务管理" subtitle="最小最大补货触发与同仓移库执行" />
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无权访问</AlertTitle>
          <AlertDescription>
            当前账号缺少补货管理查询权限（wms:replenish:select）。
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <PageHeader
        title="补货规则与任务管理"
        subtitle="监控拣货位安全下限，自动生成补货任务并经统一库存过账内核完成存储位向拣货位同仓移库。"
        actions={
          canCreate ? (
            <div className="flex flex-wrap items-center gap-2">
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setEditingRuleId(null);
                  setRuleForm({
                    warehouseId: warehouseOptions[0]?.value ?? '',
                    materialId: '',
                    pickLocationId: '',
                    sourceLocationId: '',
                    minQty: '10',
                    maxQty: '50',
                    replenishUnitQty: '',
                    enabled: true,
                    remark: '',
                  });
                  setRuleDialogOpen(true);
                }}
              >
                <Plus className="mr-1.5 h-4 w-4" />
                新增补货规则
              </Button>
              <Button
                type="button"
                disabled={scanMutation.isPending}
                onClick={() => scanMutation.mutate()}
              >
                {scanMutation.isPending ? (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" />
                ) : (
                  <Play className="mr-1.5 h-4 w-4" />
                )}
                扫描低库存生成补货任务
              </Button>
            </div>
          ) : null
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) => setActiveTab(v as 'tasks' | 'rules')}
      >
        <TabsList>
          <TabsTrigger value="tasks" className="gap-1.5">
            <ListChecks className="h-4 w-4" />
            补货任务单
          </TabsTrigger>
          <TabsTrigger value="rules" className="gap-1.5">
            <Settings2 className="h-4 w-4" />
            最小最大补货规则
          </TabsTrigger>
        </TabsList>

        <TabsContent value="tasks" className="space-y-4">
          <DataTable
            data={tasksQuery.data?.items ?? []}
            columns={taskColumns}
            getRowId={(r) => r.id}
            loading={tasksQuery.isLoading}
            page={taskPage}
            pageSize={taskPageSize}
            total={tasksQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setTaskPage(p);
              setTaskPageSize(ps);
            }}
            searchSlot={
              <div className="flex flex-wrap items-center gap-2">
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={taskDraft.warehouseId}
                  onValueChange={(v) =>
                    setTaskDraft((d) => ({ ...d, warehouseId: v }))
                  }
                />
                <SimpleSelect
                  className="w-36"
                  placeholder="全部状态"
                  allowClear
                  options={[
                    { value: 'Open', label: '待执行' },
                    { value: 'InProgress', label: '执行中' },
                    { value: 'Completed', label: '已完成' },
                    { value: 'Cancelled', label: '已取消' },
                  ]}
                  value={taskDraft.status}
                  onValueChange={(v) => setTaskDraft((d) => ({ ...d, status: v }))}
                />
                <Input
                  className="w-48"
                  placeholder="任务单号 / 物料编码"
                  value={taskDraft.keyword}
                  onChange={(e) =>
                    setTaskDraft((d) => ({ ...d, keyword: e.target.value }))
                  }
                />
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setTaskPage(1);
                    setTaskApplied(taskDraft);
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
            data={rulesQuery.data?.items ?? []}
            columns={ruleColumns}
            getRowId={(r) => r.id}
            loading={rulesQuery.isLoading}
            page={rulePage}
            pageSize={rulePageSize}
            total={rulesQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setRulePage(p);
              setRulePageSize(ps);
            }}
            searchSlot={
              <SimpleSelect
                className="w-48"
                placeholder="全部仓库"
                allowClear
                options={warehouseOptions}
                value={ruleWarehouseFilter}
                onValueChange={(v) => {
                  setRulePage(1);
                  setRuleWarehouseFilter(v);
                }}
              />
            }
          />
        </TabsContent>
      </Tabs>

      {/* 新增/编辑补货规则弹窗 */}
      <Dialog open={ruleDialogOpen} onOpenChange={setRuleDialogOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>{editingRuleId ? '编辑补货规则' : '新增补货规则'}</DialogTitle>
            <DialogDescription>
              当拣货位可用量低于下限时，从指定存储位或同仓其他非拣货存储位按 FIFO/FEFO 补满至上限。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>适用仓库</Label>
                <SimpleSelect
                  placeholder="请选择仓库"
                  options={warehouseOptions}
                  value={ruleForm.warehouseId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({
                      ...f,
                      warehouseId: v,
                      pickLocationId: '',
                      sourceLocationId: '',
                    }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>物料</Label>
                <SimpleSelect
                  placeholder="请选择物料"
                  options={materialOptions}
                  value={ruleForm.materialId}
                  onValueChange={(v) => setRuleForm((f) => ({ ...f, materialId: v }))}
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>拣货位</Label>
                <SimpleSelect
                  placeholder="请选择拣货位"
                  options={warehouseLocationOptions}
                  value={ruleForm.pickLocationId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, pickLocationId: v }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>源存储位（可选）</Label>
                <SimpleSelect
                  placeholder="留空按FIFO/FEFO自动选"
                  allowClear
                  options={warehouseLocationOptions}
                  value={ruleForm.sourceLocationId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, sourceLocationId: v }))
                  }
                />
              </div>
            </div>

            <div className="grid grid-cols-3 gap-2">
              <div className="space-y-1">
                <Label>触发下限 (Min)</Label>
                <Input
                  type="number"
                  min={0}
                  step="any"
                  value={ruleForm.minQty}
                  onChange={(e) => setRuleForm((f) => ({ ...f, minQty: e.target.value }))}
                />
              </div>
              <div className="space-y-1">
                <Label>补满上限 (Max)</Label>
                <Input
                  type="number"
                  min={0.0001}
                  step="any"
                  value={ruleForm.maxQty}
                  onChange={(e) => setRuleForm((f) => ({ ...f, maxQty: e.target.value }))}
                />
              </div>
              <div className="space-y-1">
                <Label>补货倍数（可选）</Label>
                <Input
                  type="number"
                  min={0}
                  step="any"
                  value={ruleForm.replenishUnitQty}
                  onChange={(e) =>
                    setRuleForm((f) => ({ ...f, replenishUnitQty: e.target.value }))
                  }
                  placeholder="如整箱数"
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
    </div>
  );
}

export default ReplenishmentPage;
