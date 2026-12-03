import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Edit3,
  History,
  Plus,
  Search,
  Settings2,
  Sparkles,
  Trash2,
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
import { formatDateTime, formatQty } from '@/features/inventory/utils';
import {
  PUTAWAY_PERMISSIONS,
  putawayApi,
  putawayReplenishMasterDataApi,
} from './api';
import type {
  PutawayLogDto,
  PutawayRecommendResultDto,
  PutawayRuleDto,
} from './types';

export function PutawayRulesPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const canSelect = auth.hasPermission(PUTAWAY_PERMISSIONS.Select);
  const canCreate = auth.hasPermission(PUTAWAY_PERMISSIONS.Create);
  const canUpdate = auth.hasPermission(PUTAWAY_PERMISSIONS.Update);
  const canDelete = auth.hasPermission(PUTAWAY_PERMISSIONS.Delete);

  const [activeTab, setActiveTab] = useState<'rules' | 'logs'>('rules');

  // Master data
  const warehousesQuery = useQuery({
    queryKey: ['pa-warehouses'],
    queryFn: () => putawayReplenishMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });
  const locationsQuery = useQuery({
    queryKey: ['pa-locations'],
    queryFn: () => putawayReplenishMasterDataApi.listLocations(),
    enabled: canSelect,
  });
  const materialsQuery = useQuery({
    queryKey: ['pa-materials'],
    queryFn: () => putawayReplenishMasterDataApi.listMaterials(),
    enabled: canSelect,
  });
  const categoriesQuery = useQuery({
    queryKey: ['pa-categories'],
    queryFn: () => putawayReplenishMasterDataApi.listMaterialCategories(),
    enabled: canSelect,
  });
  const containerTypesQuery = useQuery({
    queryKey: ['pa-container-types'],
    queryFn: () => putawayReplenishMasterDataApi.listContainerTypes(),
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
  const categoryOptions = useMemo(
    () =>
      (categoriesQuery.data ?? []).map((c) => ({
        value: c.id,
        label: `${c.code} · ${c.name}`,
      })),
    [categoriesQuery.data],
  );
  const containerTypeOptions = useMemo(
    () =>
      (containerTypesQuery.data ?? []).map((ct) => ({
        value: ct.id,
        label: `${ct.code} · ${ct.name}`,
      })),
    [containerTypesQuery.data],
  );

  // -------------------- Rules List --------------------
  const [rulePage, setRulePage] = useState(1);
  const [rulePageSize, setRulePageSize] = useState(10);
  const [ruleDraft, setRuleDraft] = useState({ warehouseId: '', keyword: '' });
  const [ruleApplied, setRuleApplied] = useState(ruleDraft);

  const rulesQuery = useQuery({
    queryKey: ['pa-rules', rulePage, rulePageSize, ruleApplied],
    queryFn: () =>
      putawayApi.listRules({
        page: rulePage,
        pageSize: rulePageSize,
        ...(ruleApplied.warehouseId ? { warehouseId: ruleApplied.warehouseId } : {}),
        ...(ruleApplied.keyword ? { keyword: ruleApplied.keyword } : {}),
      }),
    enabled: canSelect && activeTab === 'rules',
  });

  // Rule Dialog
  const [ruleDialogOpen, setRuleDialogOpen] = useState(false);
  const [editingRuleId, setEditingRuleId] = useState<string | null>(null);
  const [ruleForm, setRuleForm] = useState({
    ruleCode: '',
    ruleName: '',
    priority: '10',
    warehouseId: '',
    materialCategoryId: '',
    materialId: '',
    containerTypeId: '',
    targetZone: '',
    targetLocationId: '',
    allowMixedMaterial: false,
    allowMixedLot: false,
    maxCapacityQty: '',
    enabled: true,
    remark: '',
  });

  const filteredLocationOptions = useMemo(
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
        ruleCode: ruleForm.ruleCode.trim(),
        ruleName: ruleForm.ruleName.trim(),
        priority: Number(ruleForm.priority) || 10,
        warehouseId: ruleForm.warehouseId,
        materialCategoryId: ruleForm.materialCategoryId || null,
        materialId: ruleForm.materialId || null,
        containerTypeId: ruleForm.containerTypeId || null,
        targetZone: ruleForm.targetZone.trim() || null,
        targetLocationId: ruleForm.targetLocationId || null,
        allowMixedMaterial: ruleForm.allowMixedMaterial,
        allowMixedLot: ruleForm.allowMixedLot,
        maxCapacityQty: ruleForm.maxCapacityQty.trim()
          ? Number(ruleForm.maxCapacityQty)
          : null,
        enabled: ruleForm.enabled,
        remark: ruleForm.remark.trim() || null,
      };
      return editingRuleId
        ? putawayApi.updateRule(editingRuleId, payload)
        : putawayApi.createRule(payload);
    },
    onSuccess: () => {
      toast.success('已保存上架策略规则');
      setRuleDialogOpen(false);
      setEditingRuleId(null);
      void queryClient.invalidateQueries({ queryKey: ['pa-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存规则失败');
    },
  });

  const deleteRuleMutation = useMutation({
    mutationFn: (id: string) => putawayApi.deleteRule(id),
    onSuccess: () => {
      toast.success('已删除上架策略规则');
      void queryClient.invalidateQueries({ queryKey: ['pa-rules'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除失败');
    },
  });

  // Recommend Simulator Dialog
  const [simDialogOpen, setSimDialogOpen] = useState(false);
  const [simForm, setSimForm] = useState({
    warehouseId: '',
    materialId: '',
    lotNo: '',
    qty: '10',
    containerTypeId: '',
  });
  const [simResult, setSimResult] = useState<PutawayRecommendResultDto | null>(null);

  const recommendMutation = useMutation({
    mutationFn: () =>
      putawayApi.recommend({
        warehouseId: simForm.warehouseId,
        materialId: simForm.materialId,
        lotNo: simForm.lotNo.trim() || undefined,
        qty: Number(simForm.qty) || 1,
        containerTypeId: simForm.containerTypeId || undefined,
      }),
    onSuccess: (res) => {
      setSimResult(res);
      toast.success(`推荐上架库位：${res.recommendedLocationCode}`);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '模拟推荐失败');
    },
  });

  // -------------------- Logs List --------------------
  const [logPage, setLogPage] = useState(1);
  const [logPageSize, setLogPageSize] = useState(10);
  const [logOnlyOverridden, setLogOnlyOverridden] = useState(false);

  const logsQuery = useQuery({
    queryKey: ['pa-logs', logPage, logPageSize, logOnlyOverridden],
    queryFn: () =>
      putawayApi.listLogs({
        page: logPage,
        pageSize: logPageSize,
        ...(logOnlyOverridden ? { isOverridden: true } : {}),
      }),
    enabled: canSelect && activeTab === 'logs',
  });

  const ruleColumns = useMemo<ColumnDef<PutawayRuleDto>[]>(
    () => [
      {
        accessorKey: 'priority',
        header: '优先级',
        cell: ({ row }) => (
          <Badge variant="outline" className="font-mono">
            #{row.original.priority}
          </Badge>
        ),
      },
      {
        accessorKey: 'ruleCode',
        header: '规则编码 / 名称',
        cell: ({ row }) => (
          <div>
            <div className="font-mono text-xs">{row.original.ruleCode}</div>
            <div className="font-medium">{row.original.ruleName}</div>
          </div>
        ),
      },
      {
        accessorKey: 'warehouseName',
        header: '适用仓库',
        cell: ({ row }) => row.original.warehouseName || '-',
      },
      {
        id: 'matchCondition',
        header: '匹配条件（分类 / 物料 / 容器）',
        cell: ({ row }) => {
          const parts = [
            row.original.materialCategoryName
              ? `分类:${row.original.materialCategoryName}`
              : null,
            row.original.materialCode ? `物料:${row.original.materialCode}` : null,
            row.original.containerTypeName
              ? `容器:${row.original.containerTypeName}`
              : null,
          ].filter(Boolean);
          return parts.length > 0 ? parts.join(' · ') : '全仓通用';
        },
      },
      {
        id: 'target',
        header: '目标库区 / 库位',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {row.original.targetLocationCode
              ? `指定 ${row.original.targetLocationCode}`
              : row.original.targetZone
                ? `库区 ${row.original.targetZone}`
                : '任意库位'}
          </span>
        ),
      },
      {
        id: 'constraints',
        header: '混放与容量限制',
        cell: ({ row }) => (
          <div className="text-xs text-muted-foreground">
            {row.original.allowMixedMaterial ? '允许混料' : '禁混料'} ·{' '}
            {row.original.allowMixedLot ? '允许混批' : '禁混批'}
            {row.original.maxCapacityQty
              ? ` · 上限 ${formatQty(row.original.maxCapacityQty)}`
              : ''}
          </div>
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
                    ruleCode: row.original.ruleCode,
                    ruleName: row.original.ruleName,
                    priority: String(row.original.priority),
                    warehouseId: row.original.warehouseId,
                    materialCategoryId: row.original.materialCategoryId ?? '',
                    materialId: row.original.materialId ?? '',
                    containerTypeId: row.original.containerTypeId ?? '',
                    targetZone: row.original.targetZone ?? '',
                    targetLocationId: row.original.targetLocationId ?? '',
                    allowMixedMaterial: row.original.allowMixedMaterial,
                    allowMixedLot: row.original.allowMixedLot,
                    maxCapacityQty: row.original.maxCapacityQty
                      ? String(row.original.maxCapacityQty)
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

  const logColumns = useMemo<ColumnDef<PutawayLogDto>[]>(
    () => [
      {
        accessorKey: 'occurredAt',
        header: '上架时间',
        cell: ({ row }) => formatDateTime(row.original.occurredAt),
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
              {row.original.lotNo ? ` (${row.original.lotNo})` : ''}
            </div>
          </div>
        ),
      },
      {
        accessorKey: 'qty',
        header: '数量',
        cell: ({ row }) => <span className="font-mono">{formatQty(row.original.qty)}</span>,
      },
      {
        accessorKey: 'recommendedLocationCode',
        header: '推荐库位',
        cell: ({ row }) => (
          <span className="font-mono text-xs">
            {row.original.recommendedLocationCode || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'actualLocationCode',
        header: '实际库位',
        cell: ({ row }) => (
          <span className="font-mono font-semibold">
            {row.original.actualLocationCode}
          </span>
        ),
      },
      {
        accessorKey: 'isOverridden',
        header: '是否覆盖',
        cell: ({ row }) => (
          <div className="space-y-0.5">
            <Badge variant={row.original.isOverridden ? 'warning' : 'success'}>
              {row.original.isOverridden ? '已覆盖推荐' : '采纳推荐'}
            </Badge>
            {row.original.overrideReason ? (
              <div className="text-xs text-muted-foreground">
                {row.original.overrideReason}
              </div>
            ) : null}
          </div>
        ),
      },
    ],
    [],
  );

  if (!canSelect) {
    return (
      <div className="space-y-4">
        <PageHeader title="上架策略配置" subtitle="上架优先级规则与推荐覆盖留痕" />
        <Alert variant="destructive">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无权访问</AlertTitle>
          <AlertDescription>
            当前账号缺少上架策略查询权限（wms:putaway:select）。
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <PageHeader
        title="上架策略配置"
        subtitle="按物料分类、物料、容器类型与库区优先级推荐上架库位，支持混放/容量约束与覆盖留痕追溯。"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setSimResult(null);
                setSimDialogOpen(true);
              }}
            >
              <Sparkles className="mr-1.5 h-4 w-4" />
              模拟库位推荐
            </Button>
            {canCreate ? (
              <Button
                type="button"
                onClick={() => {
                  setEditingRuleId(null);
                  setRuleForm({
                    ruleCode: '',
                    ruleName: '',
                    priority: '10',
                    warehouseId: warehouseOptions[0]?.value ?? '',
                    materialCategoryId: '',
                    materialId: '',
                    containerTypeId: '',
                    targetZone: '',
                    targetLocationId: '',
                    allowMixedMaterial: false,
                    allowMixedLot: false,
                    maxCapacityQty: '',
                    enabled: true,
                    remark: '',
                  });
                  setRuleDialogOpen(true);
                }}
              >
                <Plus className="mr-1.5 h-4 w-4" />
                新增上架规则
              </Button>
            ) : null}
          </div>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) => setActiveTab(v as 'rules' | 'logs')}
      >
        <TabsList>
          <TabsTrigger value="rules" className="gap-1.5">
            <Settings2 className="h-4 w-4" />
            上架策略规则
          </TabsTrigger>
          <TabsTrigger value="logs" className="gap-1.5">
            <History className="h-4 w-4" />
            推荐与覆盖留痕
          </TabsTrigger>
        </TabsList>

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
              <div className="flex flex-wrap items-center gap-2">
                <SimpleSelect
                  className="w-44"
                  placeholder="全部仓库"
                  allowClear
                  options={warehouseOptions}
                  value={ruleDraft.warehouseId}
                  onValueChange={(v) => setRuleDraft((d) => ({ ...d, warehouseId: v }))}
                />
                <Input
                  className="w-48"
                  placeholder="规则编码 / 名称 / 库区"
                  value={ruleDraft.keyword}
                  onChange={(e) => setRuleDraft((d) => ({ ...d, keyword: e.target.value }))}
                />
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setRulePage(1);
                    setRuleApplied(ruleDraft);
                  }}
                >
                  <Search className="mr-1.5 h-4 w-4" />
                  查询
                </Button>
              </div>
            }
          />
        </TabsContent>

        <TabsContent value="logs" className="space-y-4">
          <DataTable
            data={logsQuery.data?.items ?? []}
            columns={logColumns}
            getRowId={(r) => r.id}
            loading={logsQuery.isLoading}
            page={logPage}
            pageSize={logPageSize}
            total={logsQuery.data?.total ?? 0}
            onPageChange={(p, ps) => {
              setLogPage(p);
              setLogPageSize(ps);
            }}
            searchSlot={
              <label className="flex items-center gap-2 text-sm">
                <Checkbox
                  checked={logOnlyOverridden}
                  onCheckedChange={(c) => {
                    setLogPage(1);
                    setLogOnlyOverridden(Boolean(c));
                  }}
                />
                仅看推荐被覆盖记录
              </label>
            }
          />
        </TabsContent>
      </Tabs>

      {/* 新增/编辑上架规则弹窗 */}
      <Dialog open={ruleDialogOpen} onOpenChange={setRuleDialogOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>{editingRuleId ? '编辑上架策略规则' : '新增上架策略规则'}</DialogTitle>
            <DialogDescription>
              优先级数值越小越优先匹配；禁止混料/混批时自动跳过存在异物料或异批号库存的库位。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="grid grid-cols-3 gap-2">
              <div className="space-y-1">
                <Label>规则编码</Label>
                <Input
                  value={ruleForm.ruleCode}
                  onChange={(e) => setRuleForm((f) => ({ ...f, ruleCode: e.target.value }))}
                  placeholder="如 PA-RAW-A"
                />
              </div>
              <div className="space-y-1">
                <Label>规则名称</Label>
                <Input
                  value={ruleForm.ruleName}
                  onChange={(e) => setRuleForm((f) => ({ ...f, ruleName: e.target.value }))}
                  placeholder="如 原料上架A区"
                />
              </div>
              <div className="space-y-1">
                <Label>优先级(升序)</Label>
                <Input
                  type="number"
                  min={0}
                  value={ruleForm.priority}
                  onChange={(e) => setRuleForm((f) => ({ ...f, priority: e.target.value }))}
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>适用仓库</Label>
                <SimpleSelect
                  placeholder="请选择仓库"
                  options={warehouseOptions}
                  value={ruleForm.warehouseId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, warehouseId: v, targetLocationId: '' }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>物料分类（可选）</Label>
                <SimpleSelect
                  placeholder="不限分类"
                  allowClear
                  options={categoryOptions}
                  value={ruleForm.materialCategoryId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, materialCategoryId: v }))
                  }
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>指定物料（可选）</Label>
                <SimpleSelect
                  placeholder="不限物料"
                  allowClear
                  options={materialOptions}
                  value={ruleForm.materialId}
                  onValueChange={(v) => setRuleForm((f) => ({ ...f, materialId: v }))}
                />
              </div>
              <div className="space-y-1">
                <Label>容器类型（可选）</Label>
                <SimpleSelect
                  placeholder="不限容器"
                  allowClear
                  options={containerTypeOptions}
                  value={ruleForm.containerTypeId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, containerTypeId: v }))
                  }
                />
              </div>
            </div>

            <div className="grid grid-cols-3 gap-2">
              <div className="space-y-1">
                <Label>目标库区/前缀</Label>
                <Input
                  value={ruleForm.targetZone}
                  onChange={(e) => setRuleForm((f) => ({ ...f, targetZone: e.target.value }))}
                  placeholder="如 A / BULK"
                />
              </div>
              <div className="space-y-1">
                <Label>指定目标库位</Label>
                <SimpleSelect
                  placeholder="按库区优选"
                  allowClear
                  options={filteredLocationOptions}
                  value={ruleForm.targetLocationId}
                  onValueChange={(v) =>
                    setRuleForm((f) => ({ ...f, targetLocationId: v }))
                  }
                />
              </div>
              <div className="space-y-1">
                <Label>最大容量上限</Label>
                <Input
                  type="number"
                  min={0}
                  step="0.01"
                  value={ruleForm.maxCapacityQty}
                  onChange={(e) =>
                    setRuleForm((f) => ({ ...f, maxCapacityQty: e.target.value }))
                  }
                  placeholder="留空不限"
                />
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-6 pt-1">
              <label className="flex items-center gap-2 text-sm">
                <Checkbox
                  checked={ruleForm.allowMixedMaterial}
                  onCheckedChange={(c) =>
                    setRuleForm((f) => ({ ...f, allowMixedMaterial: Boolean(c) }))
                  }
                />
                允许混放不同物料
              </label>
              <label className="flex items-center gap-2 text-sm">
                <Checkbox
                  checked={ruleForm.allowMixedLot}
                  onCheckedChange={(c) =>
                    setRuleForm((f) => ({ ...f, allowMixedLot: Boolean(c) }))
                  }
                />
                允许混放不同批号
              </label>
              <div className="flex items-center gap-2">
                <Label>启用</Label>
                <Switch
                  checked={ruleForm.enabled}
                  onCheckedChange={(c) => setRuleForm((f) => ({ ...f, enabled: c }))}
                />
              </div>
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

      {/* 模拟推荐弹窗 */}
      <Dialog open={simDialogOpen} onOpenChange={setSimDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>模拟上架库位推荐</DialogTitle>
            <DialogDescription>
              输入仓库、物料与上架数量，实时验证策略规则匹配与混放限制结果。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-2">
            <div className="space-y-1">
              <Label>目标仓库</Label>
              <SimpleSelect
                placeholder="请选择仓库"
                options={warehouseOptions}
                value={simForm.warehouseId}
                onValueChange={(v) => setSimForm((f) => ({ ...f, warehouseId: v }))}
              />
            </div>
            <div className="space-y-1">
              <Label>物料</Label>
              <SimpleSelect
                placeholder="请选择物料"
                options={materialOptions}
                value={simForm.materialId}
                onValueChange={(v) => setSimForm((f) => ({ ...f, materialId: v }))}
              />
            </div>
            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1">
                <Label>批号（可选）</Label>
                <Input
                  value={simForm.lotNo}
                  onChange={(e) => setSimForm((f) => ({ ...f, lotNo: e.target.value }))}
                />
              </div>
              <div className="space-y-1">
                <Label>上架数量</Label>
                <Input
                  type="number"
                  min={0.0001}
                  step="any"
                  value={simForm.qty}
                  onChange={(e) => setSimForm((f) => ({ ...f, qty: e.target.value }))}
                />
              </div>
            </div>
            {simResult ? (
              <Alert>
                <Sparkles className="h-4 w-4" />
                <AlertTitle>
                  推荐库位：{simResult.recommendedLocationCode} ·{' '}
                  {simResult.recommendedLocationName}
                </AlertTitle>
                <AlertDescription>
                  {simResult.matchedRuleCode
                    ? `命中规则 ${simResult.matchedRuleCode}（${simResult.matchedRuleName}）`
                    : `回退策略：${simResult.matchType}`}
                </AlertDescription>
              </Alert>
            ) : null}
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setSimDialogOpen(false)}
            >
              关闭
            </Button>
            <Button
              type="button"
              disabled={recommendMutation.isPending}
              onClick={() => recommendMutation.mutate()}
            >
              运行推荐
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default PutawayRulesPage;
