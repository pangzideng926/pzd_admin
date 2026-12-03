import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Ban,
  Calculator,
  CheckCircle2,
  ClipboardCheck,
  CopyPlus,
  Edit3,
  Plus,
  RefreshCw,
  Search,
  ShieldCheck,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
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
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { qmsEngineApi } from './api';
import { GateLogsPanel } from './GateLogsPage';
import {
  QMS_AQL_VALUES,
  QMS_LEVEL_OPTIONS,
  QMS_SAMPLING_MODE_OPTIONS,
  QMS_SEVERITY_OPTIONS,
  QMS_STAGE_OPTIONS,
  type InspectPlanDto,
  type QmsAqlSeverity,
  type QmsDefectLevel,
  type QmsInspectionLevel,
  type QmsInspectType,
  type QmsSamplingMode,
  type QmsStage,
  type SamplingCalculateResult,
  type SaveInspectPlanItemRequest,
} from './types';

const DOC_STATUS_BADGE: Record<
  number,
  { label: string; variant: 'secondary' | 'success' | 'destructive' }
> = {
  0: { label: '草稿', variant: 'secondary' },
  2: { label: '已审核生效', variant: 'success' },
  3: { label: '已失效', variant: 'destructive' },
};

function createEmptyItem(seq: number): SaveInspectPlanItemRequest {
  return {
    seq,
    itemCode: '',
    itemName: '',
    inspectType: 'qualitative',
    targetValue: '',
    lowerLimit: null,
    upperLimit: null,
    unit: '',
    defectLevel: 'major',
    isMandatory: true,
  };
}

export function AqlCalculatorPanel() {
  const [samplingMode, setSamplingMode] = useState<QmsSamplingMode>('aql');
  const [lotSize, setLotSize] = useState('1000');
  const [inspectionLevel, setInspectionLevel] =
    useState<QmsInspectionLevel>('II');
  const [aql, setAql] = useState('1');
  const [severity, setSeverity] = useState<QmsAqlSeverity>('Normal');
  const [fixedSampleQty, setFixedSampleQty] = useState('10');
  const [samplePercent, setSamplePercent] = useState('10');
  const [result, setResult] = useState<SamplingCalculateResult | null>(null);

  const calcMutation = useMutation({
    mutationFn: () =>
      qmsEngineApi.calculateSampling({
        samplingMode,
        lotSize: Number(lotSize) || 0,
        inspectionLevel,
        aql: Number(aql) || 1.0,
        severity,
        fixedSampleQty:
          samplingMode === 'fixed' ? Number(fixedSampleQty) || 0 : undefined,
        samplePercent:
          samplingMode === 'percent' ? Number(samplePercent) || 0 : undefined,
      }),
    onSuccess: (data) => {
      setResult(data);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '抽样计算失败');
    },
  });

  return (
    <div className="grid gap-4 lg:grid-cols-12">
      <Card className="lg:col-span-5">
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <Calculator className="h-4 w-4 text-primary" />
            GB/T 2828.1 抽样参数试算
          </CardTitle>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="space-y-1.5">
            <Label htmlFor="calc-mode">抽样方式</Label>
            <SimpleSelect
              id="calc-mode"
              aria-label="抽样方式"
              value={samplingMode}
              onValueChange={(v) => setSamplingMode(v as QmsSamplingMode)}
              options={QMS_SAMPLING_MODE_OPTIONS}
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="calc-lot-size">检验批量 (Lot Size)</Label>
            <Input
              id="calc-lot-size"
              type="number"
              min={1}
              value={lotSize}
              onChange={(e) => setLotSize(e.target.value)}
            />
          </div>

          {samplingMode === 'aql' ? (
            <>
              <div className="grid gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="calc-level">一般检验水平</Label>
                  <SimpleSelect
                    id="calc-level"
                    aria-label="一般检验水平"
                    value={inspectionLevel}
                    onValueChange={(v) =>
                      setInspectionLevel(v as QmsInspectionLevel)
                    }
                    options={QMS_LEVEL_OPTIONS}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="calc-aql">AQL 值</Label>
                  <SimpleSelect
                    id="calc-aql"
                    aria-label="AQL 值"
                    value={aql}
                    onValueChange={setAql}
                    options={QMS_AQL_VALUES.map((v) => ({
                      value: String(v),
                      label: `AQL ${v}`,
                    }))}
                  />
                </div>
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="calc-severity">检验严格度</Label>
                <SimpleSelect
                  id="calc-severity"
                  aria-label="检验严格度"
                  value={severity}
                  onValueChange={(v) => setSeverity(v as QmsAqlSeverity)}
                  options={QMS_SEVERITY_OPTIONS}
                />
              </div>
            </>
          ) : null}

          {samplingMode === 'fixed' ? (
            <div className="space-y-1.5">
              <Label htmlFor="calc-fixed-qty">固定抽样件数</Label>
              <Input
                id="calc-fixed-qty"
                type="number"
                min={1}
                value={fixedSampleQty}
                onChange={(e) => setFixedSampleQty(e.target.value)}
              />
            </div>
          ) : null}

          {samplingMode === 'percent' ? (
            <div className="space-y-1.5">
              <Label htmlFor="calc-percent">抽样百分比 (%)</Label>
              <Input
                id="calc-percent"
                type="number"
                min={0.1}
                max={100}
                step={0.5}
                value={samplePercent}
                onChange={(e) => setSamplePercent(e.target.value)}
              />
            </div>
          ) : null}

          <Button
            type="button"
            className="w-full"
            disabled={calcMutation.isPending}
            onClick={() => calcMutation.mutate()}
          >
            立即试算抽样方案
          </Button>
        </CardContent>
      </Card>

      <Card className="lg:col-span-7">
        <CardHeader>
          <CardTitle className="text-base">抽样判定结果</CardTitle>
        </CardHeader>
        <CardContent>
          {result ? (
            <div className="space-y-4">
              <div className="grid gap-3 sm:grid-cols-4">
                <div className="rounded-lg border bg-muted/30 p-3">
                  <div className="text-xs text-muted-foreground">样本量字码</div>
                  <div
                    data-testid="calc-code-letter"
                    className="mt-1 text-2xl font-bold"
                  >
                    {result.codeLetter || '-'}
                  </div>
                </div>
                <div className="rounded-lg border bg-muted/30 p-3">
                  <div className="text-xs text-muted-foreground">抽检样本量 (n)</div>
                  <div
                    data-testid="calc-sample-qty"
                    className="mt-1 text-2xl font-bold text-primary tabular-nums"
                  >
                    {result.sampleQty}
                  </div>
                </div>
                <div className="rounded-lg border bg-emerald-500/5 p-3">
                  <div className="text-xs text-muted-foreground">接收数 (Ac)</div>
                  <div
                    data-testid="calc-ac"
                    className="mt-1 text-2xl font-bold text-emerald-600 tabular-nums"
                  >
                    {result.ac ?? '-'}
                  </div>
                </div>
                <div className="rounded-lg border bg-rose-500/5 p-3">
                  <div className="text-xs text-muted-foreground">拒收数 (Re)</div>
                  <div
                    data-testid="calc-re"
                    className="mt-1 text-2xl font-bold text-rose-600 tabular-nums"
                  >
                    {result.re ?? '-'}
                  </div>
                </div>
              </div>

              <Alert>
                <AlertTitle>
                  {result.isFullInspection ? '触发全检截断' : '抽样方案说明'}
                </AlertTitle>
                <AlertDescription>{result.description}</AlertDescription>
              </Alert>
            </div>
          ) : (
            <div className="flex h-44 items-center justify-center rounded-lg border border-dashed text-sm text-muted-foreground">
              输入批量、检验水平与 AQL 后点击“立即试算抽样方案”查看字码与 Ac/Re
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}

export function InspectPlansPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('qm:plan:create');
  const canUpdate = hasPermission('qm:plan:update');
  const canDelete = hasPermission('qm:plan:delete');
  const canAudit = hasPermission('qm:plan:audit');
  const canInvalidate = hasPermission('qm:plan:invalidate');

  const [mainTab, setMainTab] = useState<'plans' | 'calculator' | 'gates'>('plans');
  const [stageFilter, setStageFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  // 弹窗表单状态
  const [dialogOpen, setDialogOpen] = useState(false);
  const [editingPlan, setEditingPlan] = useState<InspectPlanDto | null>(null);
  const [isReadOnlyView, setIsReadOnlyView] = useState(false);

  const [planCode, setPlanCode] = useState('');
  const [planName, setPlanName] = useState('');
  const [stage, setStage] = useState<QmsStage>('IQC');
  const [version, setVersion] = useState('V1.0');
  const [materialId, setMaterialId] = useState('');
  const [materialCategoryId, setMaterialCategoryId] = useState('');
  const [partnerId, setPartnerId] = useState('');
  const [samplingMode, setSamplingMode] = useState<QmsSamplingMode>('aql');
  const [inspectionLevel, setInspectionLevel] =
    useState<QmsInspectionLevel>('II');
  const [defaultAql, setDefaultAql] = useState('1');
  const [fixedSampleQty, setFixedSampleQty] = useState('');
  const [samplePercent, setSamplePercent] = useState('');
  const [remark, setRemark] = useState('');
  const [items, setItems] = useState<SaveInspectPlanItemRequest[]>([
    createEmptyItem(1),
  ]);

  const plansQuery = useQuery({
    queryKey: [
      'qms-inspect-plans',
      stageFilter,
      statusFilter,
      appliedKeyword,
      page,
    ],
    queryFn: () =>
      qmsEngineApi.getPlans({
        page,
        pageSize,
        ...(stageFilter ? { stage: stageFilter } : {}),
        ...(statusFilter !== '' ? { docStatus: Number(statusFilter) } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const saveMutation = useMutation({
    mutationFn: () => {
      const payload = {
        planCode: planCode.trim(),
        planName: planName.trim(),
        stage,
        version: version.trim() || 'V1.0',
        materialId: materialId.trim() ? materialId.trim() : null,
        materialCategoryId: materialCategoryId.trim()
          ? materialCategoryId.trim()
          : null,
        partnerId: partnerId.trim() ? partnerId.trim() : null,
        samplingMode,
        inspectionLevel,
        defaultAql: Number(defaultAql) || 1.0,
        fixedSampleQty:
          samplingMode === 'fixed' && fixedSampleQty
            ? Number(fixedSampleQty)
            : null,
        samplePercent:
          samplingMode === 'percent' && samplePercent
            ? Number(samplePercent)
            : null,
        remark: remark.trim() || null,
        items: items.map((it, idx) => ({
          ...it,
          seq: idx + 1,
          itemCode: it.itemCode.trim(),
          itemName: it.itemName.trim(),
        })),
      };

      return editingPlan
        ? qmsEngineApi.updatePlan(editingPlan.id, payload)
        : qmsEngineApi.createPlan(payload);
    },
    onSuccess: async () => {
      toast.success(editingPlan ? '检验方案已更新' : '检验方案草稿已创建');
      setDialogOpen(false);
      await queryClient.invalidateQueries({ queryKey: ['qms-inspect-plans'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存检验方案失败');
    },
  });

  const auditMutation = useMutation({
    mutationFn: (id: string) => qmsEngineApi.auditPlan(id),
    onSuccess: async (plan) => {
      toast.success(`检验方案「${plan.planCode} ${plan.version}」已审核生效`);
      await queryClient.invalidateQueries({ queryKey: ['qms-inspect-plans'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '审核失败');
    },
  });

  const invalidateMutation = useMutation({
    mutationFn: (id: string) => qmsEngineApi.invalidatePlan(id),
    onSuccess: async (plan) => {
      toast.success(`检验方案「${plan.planCode} ${plan.version}」已失效`);
      await queryClient.invalidateQueries({ queryKey: ['qms-inspect-plans'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '失效失败');
    },
  });

  const newVersionMutation = useMutation({
    mutationFn: (id: string) => qmsEngineApi.createNewVersion(id),
    onSuccess: async (plan) => {
      toast.success(`已生成新版本草稿「${plan.planCode} ${plan.version}」`);
      await queryClient.invalidateQueries({ queryKey: ['qms-inspect-plans'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '生成新版本失败');
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => qmsEngineApi.deletePlan(id),
    onSuccess: async () => {
      toast.success('已删除检验方案草稿');
      await queryClient.invalidateQueries({ queryKey: ['qms-inspect-plans'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除失败');
    },
  });

  const openCreateDialog = () => {
    setEditingPlan(null);
    setIsReadOnlyView(false);
    setPlanCode('');
    setPlanName('');
    setStage('IQC');
    setVersion('V1.0');
    setMaterialId('');
    setMaterialCategoryId('');
    setPartnerId('');
    setSamplingMode('aql');
    setInspectionLevel('II');
    setDefaultAql('1');
    setFixedSampleQty('');
    setSamplePercent('');
    setRemark('');
    setItems([createEmptyItem(1)]);
    setDialogOpen(true);
  };

  const openPlanDialog = async (row: InspectPlanDto) => {
    try {
      const detail = await qmsEngineApi.getPlanById(row.id);
      setEditingPlan(detail);
      setIsReadOnlyView(detail.docStatus !== 0);
      setPlanCode(detail.planCode);
      setPlanName(detail.planName);
      setStage(detail.stage);
      setVersion(detail.version);
      setMaterialId(detail.materialId ?? '');
      setMaterialCategoryId(detail.materialCategoryId ?? '');
      setPartnerId(detail.partnerId ?? '');
      setSamplingMode(detail.samplingMode);
      setInspectionLevel(detail.inspectionLevel);
      setDefaultAql(String(detail.defaultAql));
      setFixedSampleQty(
        detail.fixedSampleQty !== null && detail.fixedSampleQty !== undefined
          ? String(detail.fixedSampleQty)
          : '',
      );
      setSamplePercent(
        detail.samplePercent !== null && detail.samplePercent !== undefined
          ? String(detail.samplePercent)
          : '',
      );
      setRemark(detail.remark ?? '');
      setItems(
        detail.items.length > 0
          ? detail.items.map((it) => ({
              seq: it.seq,
              inspectItemId: it.inspectItemId,
              itemCode: it.itemCode,
              itemName: it.itemName,
              inspectType: it.inspectType,
              targetValue: it.targetValue ?? '',
              lowerLimit: it.lowerLimit ?? null,
              upperLimit: it.upperLimit ?? null,
              unit: it.unit ?? '',
              samplingMode: it.samplingMode ?? null,
              aql: it.aql ?? null,
              defectLevel: it.defectLevel,
              isMandatory: it.isMandatory,
            }))
          : [createEmptyItem(1)],
      );
      setDialogOpen(true);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '加载检验方案详情失败');
    }
  };

  const data = plansQuery.data;
  const planRows = data?.items ?? [];
  const totalPages = Math.max(1, Math.ceil((data?.total ?? 0) / pageSize));

  return (
    <div className="space-y-6">
      <PageHeader
        title="检验方案与 GB/T 2828.1 抽样引擎"
        subtitle="支持 IQC / IPQC / FQC / OQC 分阶段检验方案版本化管理、按物料×往来单位优先级解析、GB/T 2828.1 抽样试算与门禁管理。"
        actions={
          <div className="flex items-center gap-2">
            {canCreate && mainTab === 'plans' ? (
              <Button type="button" size="sm" onClick={openCreateDialog}>
                <Plus className="mr-1.5 h-3.5 w-3.5" />
                新建检验方案
              </Button>
            ) : null}
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => plansQuery.refetch()}
              disabled={plansQuery.isFetching}
            >
              <RefreshCw
                className={`mr-1.5 h-3.5 w-3.5 ${plansQuery.isFetching ? 'animate-spin' : ''}`}
              />
              刷新
            </Button>
          </div>
        }
      />

      <Tabs
        value={mainTab}
        onValueChange={(v) => setMainTab(v as 'plans' | 'calculator' | 'gates')}
      >
        <TabsList>
          <TabsTrigger value="plans" className="gap-1.5">
            <ClipboardCheck className="h-3.5 w-3.5" />
            检验方案管理
          </TabsTrigger>
          <TabsTrigger value="calculator" className="gap-1.5">
            <Calculator className="h-3.5 w-3.5" />
            GB/T 2828.1 抽样试算器
          </TabsTrigger>
          <TabsTrigger value="gates" className="gap-1.5">
            <ShieldCheck className="h-3.5 w-3.5" />
            质量门禁与日志
          </TabsTrigger>
        </TabsList>

        <TabsContent value="plans" className="space-y-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-col gap-3 md:flex-row md:items-center">
                <div className="w-full md:w-44">
                  <SimpleSelect
                    aria-label="筛选检验阶段"
                    value={stageFilter}
                    onValueChange={(v) => {
                      setStageFilter(v);
                      setPage(1);
                    }}
                    allowClear
                    clearLabel="全部阶段"
                    options={QMS_STAGE_OPTIONS}
                  />
                </div>
                <div className="w-full md:w-40">
                  <SimpleSelect
                    aria-label="筛选方案状态"
                    value={statusFilter}
                    onValueChange={(v) => {
                      setStatusFilter(v);
                      setPage(1);
                    }}
                    allowClear
                    clearLabel="全部状态"
                    options={[
                      { value: '0', label: '草稿' },
                      { value: '2', label: '已审核生效' },
                      { value: '3', label: '已失效' },
                    ]}
                  />
                </div>
                <div className="flex flex-1 gap-2">
                  <Input
                    placeholder="按方案编码或名称搜索..."
                    value={keywordInput}
                    onChange={(e) => setKeywordInput(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        setAppliedKeyword(keywordInput.trim());
                        setPage(1);
                      }
                    }}
                  />
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => {
                      setAppliedKeyword(keywordInput.trim());
                      setPage(1);
                    }}
                  >
                    <Search className="mr-1.5 h-3.5 w-3.5" />
                    查询
                  </Button>
                </div>
              </div>
            </CardHeader>
            <CardContent className="p-0">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>方案编码</TableHead>
                    <TableHead>版本</TableHead>
                    <TableHead>方案名称</TableHead>
                    <TableHead>阶段</TableHead>
                    <TableHead>适用范围（物料 / 分类 / 往来单位）</TableHead>
                    <TableHead>抽样规则</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {planRows.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={8}
                        className="py-8 text-center text-sm text-muted-foreground"
                      >
                        暂无检验方案记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    planRows.map((row) => {
                      const st = DOC_STATUS_BADGE[row.docStatus] ?? {
                        label: String(row.docStatus),
                        variant: 'secondary' as const,
                      };
                      const scopeText = [
                        row.materialCode ||
                          (row.materialId ? `物料#${row.materialId}` : null),
                        row.materialCategoryName ||
                          (row.materialCategoryId
                            ? `分类#${row.materialCategoryId}`
                            : null),
                        row.partnerName ||
                          (row.partnerId ? `往来#${row.partnerId}` : null),
                      ]
                        .filter(Boolean)
                        .join(' / ');

                      const samplingText =
                        row.samplingMode === 'aql'
                          ? `AQL ${row.defaultAql} (水平 ${row.inspectionLevel})`
                          : row.samplingMode === 'fixed'
                            ? `固定 ${row.fixedSampleQty ?? '-'} 件`
                            : `百分比 ${row.samplePercent ?? '-'}%`;

                      return (
                        <TableRow key={row.id}>
                          <TableCell className="font-mono text-xs font-medium">
                            {row.planCode}
                          </TableCell>
                          <TableCell>
                            <Badge variant="outline">{row.version}</Badge>
                          </TableCell>
                          <TableCell className="font-medium">
                            {row.planName}
                          </TableCell>
                          <TableCell>
                            <Badge variant="info">{row.stage}</Badge>
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {scopeText || '通用'}
                          </TableCell>
                          <TableCell className="text-xs">{samplingText}</TableCell>
                          <TableCell>
                            <Badge variant={st.variant}>{st.label}</Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1">
                              <Button
                                type="button"
                                variant="ghost"
                                size="sm"
                                onClick={() => void openPlanDialog(row)}
                              >
                                <Edit3 className="mr-1 h-3.5 w-3.5" />
                                {row.docStatus === 0 ? '编辑' : '查看'}
                              </Button>

                              {row.docStatus === 0 && canAudit ? (
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="sm"
                                  onClick={() => auditMutation.mutate(row.id)}
                                >
                                  <CheckCircle2 className="mr-1 h-3.5 w-3.5 text-emerald-600" />
                                  审核生效
                                </Button>
                              ) : null}

                              {row.docStatus === 2 && canCreate ? (
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="sm"
                                  onClick={() =>
                                    newVersionMutation.mutate(row.id)
                                  }
                                >
                                  <CopyPlus className="mr-1 h-3.5 w-3.5" />
                                  生成新版本
                                </Button>
                              ) : null}

                              {row.docStatus === 2 && canInvalidate ? (
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="sm"
                                  onClick={() =>
                                    invalidateMutation.mutate(row.id)
                                  }
                                >
                                  <Ban className="mr-1 h-3.5 w-3.5 text-amber-600" />
                                  失效
                                </Button>
                              ) : null}

                              {row.docStatus === 0 && canDelete ? (
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="sm"
                                  onClick={() => deleteMutation.mutate(row.id)}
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

              <div className="flex items-center justify-between border-t px-4 py-3 text-xs text-muted-foreground">
                <span>共 {data?.total ?? 0} 条检验方案</span>
                <div className="flex items-center gap-2">
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={page <= 1}
                    onClick={() => setPage((p) => Math.max(1, p - 1))}
                  >
                    上一页
                  </Button>
                  <span>
                    {page} / {totalPages}
                  </span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={page >= totalPages}
                    onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                  >
                    下一页
                  </Button>
                </div>
              </div>
            </CardContent>
          </Card>
        </TabsContent>

        <TabsContent value="calculator">
          <AqlCalculatorPanel />
        </TabsContent>

        <TabsContent value="gates">
          <GateLogsPanel embedded />
        </TabsContent>
      </Tabs>

      <Dialog open={dialogOpen} onOpenChange={setDialogOpen}>
        <DialogContent className="max-w-3xl max-h-[88vh] overflow-y-auto">
          <DialogHeader>
            <DialogTitle>
              {editingPlan
                ? isReadOnlyView
                  ? `查看检验方案（${editingPlan.planCode} ${editingPlan.version} · 只读）`
                  : `编辑检验方案（${editingPlan.planCode} ${editingPlan.version}）`
                : '新建检验方案'}
            </DialogTitle>
            <DialogDescription>
              已审核生效的方案为只读状态，如需修订请使用“生成新版本”基于原方案复制草稿。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <div className="grid gap-3 sm:grid-cols-3">
              <div className="space-y-1.5">
                <Label htmlFor="plan-code">方案编码</Label>
                <Input
                  id="plan-code"
                  disabled={isReadOnlyView}
                  value={planCode}
                  onChange={(e) => setPlanCode(e.target.value)}
                  placeholder="如 QMP-IQC-001"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="plan-name">方案名称</Label>
                <Input
                  id="plan-name"
                  disabled={isReadOnlyView}
                  value={planName}
                  onChange={(e) => setPlanName(e.target.value)}
                  placeholder="如 主轴来料检验方案"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="plan-stage">检验阶段</Label>
                <SimpleSelect
                  id="plan-stage"
                  aria-label="方案阶段"
                  disabled={isReadOnlyView}
                  value={stage}
                  onValueChange={(v) => setStage(v as QmsStage)}
                  options={QMS_STAGE_OPTIONS}
                />
              </div>
            </div>

            <div className="grid gap-3 sm:grid-cols-4">
              <div className="space-y-1.5">
                <Label htmlFor="plan-version">版本号</Label>
                <Input
                  id="plan-version"
                  disabled={isReadOnlyView}
                  value={version}
                  onChange={(e) => setVersion(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="plan-material-id">物料 ID（选填）</Label>
                <Input
                  id="plan-material-id"
                  disabled={isReadOnlyView}
                  value={materialId}
                  onChange={(e) => setMaterialId(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="plan-cat-id">物料分类 ID（选填）</Label>
                <Input
                  id="plan-cat-id"
                  disabled={isReadOnlyView}
                  value={materialCategoryId}
                  onChange={(e) => setMaterialCategoryId(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="plan-partner-id">往来单位 ID（选填）</Label>
                <Input
                  id="plan-partner-id"
                  disabled={isReadOnlyView}
                  value={partnerId}
                  onChange={(e) => setPartnerId(e.target.value)}
                />
              </div>
            </div>

            <div className="grid gap-3 sm:grid-cols-3">
              <div className="space-y-1.5">
                <Label htmlFor="plan-sampling-mode">抽样方式</Label>
                <SimpleSelect
                  id="plan-sampling-mode"
                  aria-label="方案抽样方式"
                  disabled={isReadOnlyView}
                  value={samplingMode}
                  onValueChange={(v) => setSamplingMode(v as QmsSamplingMode)}
                  options={QMS_SAMPLING_MODE_OPTIONS}
                />
              </div>

              {samplingMode === 'aql' ? (
                <>
                  <div className="space-y-1.5">
                    <Label htmlFor="plan-level">检验水平</Label>
                    <SimpleSelect
                      id="plan-level"
                      aria-label="方案检验水平"
                      disabled={isReadOnlyView}
                      value={inspectionLevel}
                      onValueChange={(v) =>
                        setInspectionLevel(v as QmsInspectionLevel)
                      }
                      options={QMS_LEVEL_OPTIONS}
                    />
                  </div>
                  <div className="space-y-1.5">
                    <Label htmlFor="plan-aql">默认 AQL</Label>
                    <SimpleSelect
                      id="plan-aql"
                      aria-label="方案默认AQL"
                      disabled={isReadOnlyView}
                      value={defaultAql}
                      onValueChange={setDefaultAql}
                      options={QMS_AQL_VALUES.map((v) => ({
                        value: String(v),
                        label: `AQL ${v}`,
                      }))}
                    />
                  </div>
                </>
              ) : null}

              {samplingMode === 'fixed' ? (
                <div className="space-y-1.5">
                  <Label htmlFor="plan-fixed-qty">固定样本量</Label>
                  <Input
                    id="plan-fixed-qty"
                    type="number"
                    disabled={isReadOnlyView}
                    value={fixedSampleQty}
                    onChange={(e) => setFixedSampleQty(e.target.value)}
                  />
                </div>
              ) : null}

              {samplingMode === 'percent' ? (
                <div className="space-y-1.5">
                  <Label htmlFor="plan-percent">抽样比例 (%)</Label>
                  <Input
                    id="plan-percent"
                    type="number"
                    disabled={isReadOnlyView}
                    value={samplePercent}
                    onChange={(e) => setSamplePercent(e.target.value)}
                  />
                </div>
              ) : null}
            </div>

            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <Label>检验项目明细</Label>
                {!isReadOnlyView ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() =>
                      setItems((prev) => [
                        ...prev,
                        createEmptyItem(prev.length + 1),
                      ])
                    }
                  >
                    <Plus className="mr-1 h-3.5 w-3.5" />
                    添加项目
                  </Button>
                ) : null}
              </div>

              <div className="space-y-2">
                {items.map((item, idx) => (
                  <div
                    key={idx}
                    className="grid gap-2 rounded-md border p-2.5 sm:grid-cols-6"
                  >
                    <Input
                      placeholder="项目编码"
                      disabled={isReadOnlyView}
                      value={item.itemCode}
                      onChange={(e) =>
                        setItems((prev) =>
                          prev.map((x, i) =>
                            i === idx ? { ...x, itemCode: e.target.value } : x,
                          ),
                        )
                      }
                    />
                    <Input
                      placeholder="项目名称"
                      disabled={isReadOnlyView}
                      value={item.itemName}
                      onChange={(e) =>
                        setItems((prev) =>
                          prev.map((x, i) =>
                            i === idx ? { ...x, itemName: e.target.value } : x,
                          ),
                        )
                      }
                    />
                    <SimpleSelect
                      aria-label={`第${idx + 1}行检验类型`}
                      disabled={isReadOnlyView}
                      value={item.inspectType}
                      onValueChange={(v) =>
                        setItems((prev) =>
                          prev.map((x, i) =>
                            i === idx
                              ? { ...x, inspectType: v as QmsInspectType }
                              : x,
                          ),
                        )
                      }
                      options={[
                        { value: 'quantitative', label: '定量' },
                        { value: 'qualitative', label: '定性' },
                      ]}
                    />
                    <Input
                      placeholder="目标值/标准"
                      disabled={isReadOnlyView}
                      value={item.targetValue ?? ''}
                      onChange={(e) =>
                        setItems((prev) =>
                          prev.map((x, i) =>
                            i === idx
                              ? { ...x, targetValue: e.target.value }
                              : x,
                          ),
                        )
                      }
                    />
                    <SimpleSelect
                      aria-label={`第${idx + 1}行缺陷等级`}
                      disabled={isReadOnlyView}
                      value={item.defectLevel}
                      onValueChange={(v) =>
                        setItems((prev) =>
                          prev.map((x, i) =>
                            i === idx
                              ? { ...x, defectLevel: v as QmsDefectLevel }
                              : x,
                          ),
                        )
                      }
                      options={[
                        { value: 'critical', label: '严重 (CR)' },
                        { value: 'major', label: '一般 (MA)' },
                        { value: 'minor', label: '轻微 (MI)' },
                      ]}
                    />
                    <div className="flex items-center justify-end gap-1">
                      {!isReadOnlyView && items.length > 1 ? (
                        <Button
                          type="button"
                          variant="ghost"
                          size="sm"
                          onClick={() =>
                            setItems((prev) => prev.filter((_, i) => i !== idx))
                          }
                        >
                          <Trash2 className="h-3.5 w-3.5 text-destructive" />
                        </Button>
                      ) : null}
                    </div>
                  </div>
                ))}
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="plan-remark">备注</Label>
              <Textarea
                id="plan-remark"
                rows={2}
                disabled={isReadOnlyView}
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
              />
            </div>
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setDialogOpen(false)}
            >
              关闭
            </Button>
            {!isReadOnlyView && (canCreate || canUpdate) ? (
              <Button
                type="button"
                disabled={saveMutation.isPending}
                onClick={() => saveMutation.mutate()}
              >
                保存方案
              </Button>
            ) : null}
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default InspectPlansPage;
