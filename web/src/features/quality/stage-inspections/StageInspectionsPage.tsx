import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircle2,
  ClipboardCheck,
  Eye,
  Lock,
  Plus,
  RefreshCw,
  Search,
  ShieldAlert,
  Sparkles,
  Trash2,
  Unlock,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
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
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { stageInspectionMasterDataApi, stageInspectionsApi } from './api';
import {
  IPQC_SUBTYPE_OPTIONS,
  STAGE_INSPECT_OPTIONS,
  STAGE_RESULT_OPTIONS,
  WIP_RELEASE_DISPOSITION_OPTIONS,
  type StageInspectResult,
  type StageInspectStage,
  type StageInspectionDto,
  type StageInspectionPreviewDto,
} from './types';

const RESULT_BADGE: Record<
  StageInspectResult,
  { label: string; variant: 'secondary' | 'success' | 'destructive' }
> = {
  pending: { label: '待检', variant: 'secondary' },
  pass: { label: '合格', variant: 'success' },
  fail: { label: '不合格', variant: 'destructive' },
};

const SUBTYPE_LABELS: Record<string, string> = {
  first: '首检',
  patrol: '巡检',
  final: '末检',
  fqc: 'FQC终检',
  oqc: 'OQC出货检',
};

interface JudgeItemDraft {
  itemId: string;
  seq: number;
  itemCode: string;
  itemName: string;
  inspectType: string;
  targetValue?: string | null;
  lowerLimit?: number | null;
  upperLimit?: number | null;
  unit?: string | null;
  measuredValue: string;
  defectQty: string;
  itemResult: '' | 'pass' | 'fail';
  remark: string;
}

export function StageInspectionsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const enableMes = useAuthStore((s) => s.enableMes);

  const canCreate = hasPermission('qm:stage_inspect:create');
  const canJudge = hasPermission('qm:stage_inspect:judge');
  const canRelease = hasPermission('qm:stage_inspect:release');
  const canDelete = hasPermission('qm:stage_inspect:delete');

  const [stageTab, setStageTab] = useState<'ALL' | StageInspectStage>('ALL');
  const [resultFilter, setResultFilter] = useState('');
  const [frozenOnly, setFrozenOnly] = useState(false);
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  // 查询列表
  const listQuery = useQuery({
    queryKey: [
      'qms-stage-inspections',
      stageTab,
      resultFilter,
      frozenOnly,
      appliedKeyword,
      page,
    ],
    queryFn: () =>
      stageInspectionsApi.getPage({
        page,
        pageSize,
        ...(stageTab !== 'ALL' ? { stage: stageTab } : {}),
        ...(resultFilter ? { result: resultFilter } : {}),
        ...(frozenOnly ? { isWipFrozen: true } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  // 辅助选项
  const materialsQuery = useQuery({
    queryKey: ['qms-si-materials'],
    queryFn: () => stageInspectionMasterDataApi.listMaterials(),
  });
  const partnersQuery = useQuery({
    queryKey: ['qms-si-partners'],
    queryFn: () => stageInspectionMasterDataApi.listPartners(),
  });
  const workOrdersQuery = useQuery({
    queryKey: ['qms-si-workorders', enableMes],
    enabled: enableMes,
    queryFn: () => stageInspectionMasterDataApi.listWorkOrders(),
  });
  const deliveriesQuery = useQuery({
    queryKey: ['qms-si-deliveries'],
    queryFn: () => stageInspectionMasterDataApi.listDeliveries(),
  });

  // ---------- 新建检验单弹窗 ----------
  const [createOpen, setCreateOpen] = useState(false);
  const [createStage, setCreateStage] = useState<StageInspectStage>('FQC');
  const [createSubType, setCreateSubType] = useState('fqc');
  const [createWorkOrderId, setCreateWorkOrderId] = useState('');
  const [createDeliveryId, setCreateDeliveryId] = useState('');
  const [createMaterialId, setCreateMaterialId] = useState('');
  const [createPartnerId, setCreatePartnerId] = useState('');
  const [createLotNo, setCreateLotNo] = useState('');
  const [createLotQty, setCreateLotQty] = useState('50');
  const [createRemark, setCreateRemark] = useState('');
  const [preview, setPreview] = useState<StageInspectionPreviewDto | null>(null);

  const previewMutation = useMutation({
    mutationFn: () =>
      stageInspectionsApi.previewSampling({
        stage: createStage,
        materialId: createMaterialId.trim(),
        partnerId: createPartnerId.trim() || null,
        lotQty: Number(createLotQty) || 1,
      }),
    onSuccess: (res) => {
      setPreview(res);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '匹配抽样方案失败');
    },
  });

  const createMutation = useMutation({
    mutationFn: () =>
      stageInspectionsApi.create({
        stage: createStage,
        subType: createStage === 'IPQC' ? createSubType : createStage.toLowerCase(),
        ...(createStage === 'OQC' && createDeliveryId
          ? { sourcePage: 'sal_delivery', sourceId: createDeliveryId }
          : {}),
        ...(createWorkOrderId ? { workOrderId: createWorkOrderId } : {}),
        ...(createMaterialId ? { materialId: createMaterialId } : {}),
        ...(createPartnerId ? { partnerId: createPartnerId } : {}),
        ...(createLotNo.trim() ? { lotNo: createLotNo.trim() } : {}),
        ...(createLotQty ? { lotQty: Number(createLotQty) } : {}),
        ...(createRemark.trim() ? { remark: createRemark.trim() } : {}),
      }),
    onSuccess: async (created) => {
      toast.success(`已创建检验单 ${created.inspectNo}`);
      setCreateOpen(false);
      await queryClient.invalidateQueries({
        queryKey: ['qms-stage-inspections'],
      });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建阶段检验单失败');
    },
  });

  // ---------- 详情与判定弹窗 ----------
  const [detailTarget, setDetailTarget] = useState<StageInspectionDto | null>(
    null,
  );
  const [judgeOpen, setJudgeOpen] = useState(false);
  const [judgeResult, setJudgeResult] = useState<'pass' | 'fail'>('pass');
  const [judgeQualifiedQty, setJudgeQualifiedQty] = useState('');
  const [judgeUnqualifiedQty, setJudgeUnqualifiedQty] = useState('0');
  const [judgeDefectName, setJudgeDefectName] = useState('');
  const [judgeRemark, setJudgeRemark] = useState('');
  const [judgeItems, setJudgeItems] = useState<JudgeItemDraft[]>([]);

  const openDetailOrJudge = async (
    row: StageInspectionDto,
    openJudgeMode: boolean,
  ) => {
    try {
      const detail = await stageInspectionsApi.getById(row.id);
      setDetailTarget(detail);
      setJudgeResult('pass');
      setJudgeQualifiedQty(String(detail.sampleQty || detail.lotQty || 0));
      setJudgeUnqualifiedQty('0');
      setJudgeDefectName('');
      setJudgeRemark('');
      setJudgeItems(
        (detail.items ?? []).map((it) => ({
          itemId: it.id,
          seq: it.seq,
          itemCode: it.itemCode,
          itemName: it.itemName,
          inspectType: it.inspectType,
          targetValue: it.targetValue,
          lowerLimit: it.lowerLimit,
          upperLimit: it.upperLimit,
          unit: it.unit,
          measuredValue: it.measuredValue ?? '',
          defectQty: String(it.defectQty ?? 0),
          itemResult: it.itemResult === 'pending' ? '' : it.itemResult,
          remark: it.remark ?? '',
        })),
      );
      setJudgeOpen(openJudgeMode);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '加载检验单详情失败');
    }
  };

  const judgeMutation = useMutation({
    mutationFn: () => {
      if (!detailTarget) throw new Error('未选择检验单');
      return stageInspectionsApi.judge(detailTarget.id, {
        result: judgeResult,
        qualifiedQty: judgeQualifiedQty !== '' ? Number(judgeQualifiedQty) : null,
        unqualifiedQty:
          judgeUnqualifiedQty !== '' ? Number(judgeUnqualifiedQty) : null,
        defectName: judgeDefectName.trim() || null,
        remark: judgeRemark.trim() || null,
        items: judgeItems.map((it) => ({
          itemId: it.itemId,
          seq: it.seq,
          measuredValue: it.measuredValue.trim() || null,
          defectQty: Number(it.defectQty) || 0,
          ...(it.itemResult ? { itemResult: it.itemResult } : {}),
          remark: it.remark.trim() || null,
        })),
      });
    },
    onSuccess: async (updated) => {
      toast.success(
        updated.result === 'pass'
          ? `检验单 ${updated.inspectNo} 判定合格`
          : `检验单 ${updated.inspectNo} 判定不合格${updated.isWipFrozen ? '（已冻结在制并生成异常单）' : '（已生成异常单）'}`,
      );
      setJudgeOpen(false);
      setDetailTarget(null);
      await queryClient.invalidateQueries({
        queryKey: ['qms-stage-inspections'],
      });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '提交判定失败');
    },
  });

  // ---------- 在制解冻放行弹窗 ----------
  const [releaseTarget, setReleaseTarget] = useState<StageInspectionDto | null>(
    null,
  );
  const [releaseDisposition, setReleaseDisposition] = useState('rework');
  const [releaseReason, setReleaseReason] = useState('');

  const releaseMutation = useMutation({
    mutationFn: () => {
      if (!releaseTarget) throw new Error('未选择冻结检验单');
      return stageInspectionsApi.releaseWipFreeze(releaseTarget.id, {
        disposition: releaseDisposition,
        reason: releaseReason.trim(),
      });
    },
    onSuccess: async (updated) => {
      toast.success(`检验单 ${updated.inspectNo} 已评审放行并解除在制冻结`);
      setReleaseTarget(null);
      setReleaseReason('');
      await queryClient.invalidateQueries({
        queryKey: ['qms-stage-inspections'],
      });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '评审放行失败');
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => stageInspectionsApi.remove(id),
    onSuccess: async () => {
      toast.success('已删除待检检验单');
      await queryClient.invalidateQueries({
        queryKey: ['qms-stage-inspections'],
      });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除失败');
    },
  });

  const openCreateDialog = () => {
    const defaultStage: StageInspectStage = !enableMes
      ? 'OQC'
      : stageTab === 'ALL'
        ? 'FQC'
        : stageTab;
    setCreateStage(defaultStage);
    setCreateSubType(
      defaultStage === 'IPQC' ? 'first' : defaultStage.toLowerCase(),
    );
    setCreateWorkOrderId('');
    setCreateDeliveryId('');
    setCreateMaterialId('');
    setCreatePartnerId('');
    setCreateLotNo('');
    setCreateLotQty('50');
    setCreateRemark('');
    setPreview(null);
    setCreateOpen(true);
  };

  const data = listQuery.data;
  const rows = data?.items ?? [];
  const totalPages = Math.max(1, Math.ceil((data?.total ?? 0) / pageSize));

  return (
    <div className="space-y-6">
      <PageHeader
        title="过程与出货检验 (IPQC / FQC / OQC)"
        subtitle="支持报工触发首/巡/末检、不合格在制冻结与评审放行、FQC 完工检与 OQC 出货门禁联动及 GB/T 2828.1 抽样计算。"
        actions={
          <div className="flex items-center gap-2">
            {canCreate ? (
              <Button type="button" size="sm" onClick={openCreateDialog}>
                <Plus className="mr-1.5 h-3.5 w-3.5" />
                新建检验单
              </Button>
            ) : null}
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => void listQuery.refetch()}
              disabled={listQuery.isFetching}
            >
              <RefreshCw
                className={`mr-1.5 h-3.5 w-3.5 ${listQuery.isFetching ? 'animate-spin' : ''}`}
              />
              刷新
            </Button>
          </div>
        }
      />

      <Tabs
        value={stageTab}
        onValueChange={(v) => {
          setStageTab(v as 'ALL' | StageInspectStage);
          setPage(1);
        }}
      >
        <TabsList>
          <TabsTrigger value="ALL">全部阶段</TabsTrigger>
          <TabsTrigger value="IPQC">IPQC 过程检验</TabsTrigger>
          <TabsTrigger value="FQC">FQC 完工检验</TabsTrigger>
          <TabsTrigger value="OQC">OQC 出货检验</TabsTrigger>
        </TabsList>
      </Tabs>

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-col gap-3 md:flex-row md:items-center">
            <div className="w-full md:w-36">
              <SimpleSelect
                aria-label="筛选判定结论"
                value={resultFilter}
                onValueChange={(v) => {
                  setResultFilter(v);
                  setPage(1);
                }}
                allowClear
                clearLabel="全部结论"
                options={STAGE_RESULT_OPTIONS}
              />
            </div>
            <Button
              type="button"
              variant={frozenOnly ? 'default' : 'outline'}
              size="sm"
              onClick={() => {
                setFrozenOnly((prev) => !prev);
                setPage(1);
              }}
            >
              <Lock className="mr-1.5 h-3.5 w-3.5" />
              {frozenOnly ? '仅看在制冻结（已启用）' : '仅看在制冻结'}
            </Button>
            <div className="flex flex-1 gap-2">
              <Input
                placeholder="按检验单号、工单/发货单号、批号、物料搜索..."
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
                <TableHead>检验单号</TableHead>
                <TableHead>阶段 / 类型</TableHead>
                <TableHead>来源单据 / 工序</TableHead>
                <TableHead>物料 / 往来单位</TableHead>
                <TableHead>抽样方案 (批量/抽样/Ac/Re)</TableHead>
                <TableHead>结论</TableHead>
                <TableHead>在制冻结与异常</TableHead>
                <TableHead className="text-right">操作</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {rows.length === 0 ? (
                <TableRow>
                  <TableCell
                    colSpan={8}
                    className="py-8 text-center text-sm text-muted-foreground"
                  >
                    暂无阶段质量检验单
                  </TableCell>
                </TableRow>
              ) : (
                rows.map((row) => {
                  const resBadge = RESULT_BADGE[row.result] ?? {
                    label: row.result,
                    variant: 'secondary' as const,
                  };
                  return (
                    <TableRow key={row.id}>
                      <TableCell className="font-mono text-xs font-medium">
                        {row.inspectNo}
                      </TableCell>
                      <TableCell>
                        <div className="flex items-center gap-1.5">
                          <Badge variant="info">{row.stage}</Badge>
                          <Badge variant="outline">
                            {SUBTYPE_LABELS[row.subType] ?? row.subType}
                          </Badge>
                        </div>
                      </TableCell>
                      <TableCell className="text-xs">
                        <div className="font-medium">
                          {row.woNo || row.sourceNo || '-'}
                        </div>
                        {row.stepSeq ? (
                          <div className="text-muted-foreground">
                            工序 {row.stepSeq} {row.operationName ?? ''}
                          </div>
                        ) : row.sourcePage ? (
                          <div className="text-muted-foreground">
                            {row.sourcePage}
                          </div>
                        ) : null}
                      </TableCell>
                      <TableCell className="text-xs">
                        <div className="font-medium">
                          {row.materialName || `物料#${row.materialId}`}
                        </div>
                        <div className="text-muted-foreground">
                          {row.materialCode ?? ''}
                          {row.partnerName ? ` · ${row.partnerName}` : ''}
                        </div>
                      </TableCell>
                      <TableCell className="text-xs tabular-nums">
                        <div>
                          批量 {row.lotQty} / 抽样 {row.sampleQty}
                        </div>
                        <div className="text-muted-foreground">
                          {row.ac !== null && row.ac !== undefined
                            ? `Ac=${row.ac} / Re=${row.re} (${row.severity})`
                            : `${row.planCode ?? '固定抽样'} (${row.severity})`}
                        </div>
                      </TableCell>
                      <TableCell>
                        <Badge variant={resBadge.variant}>
                          {resBadge.label}
                        </Badge>
                      </TableCell>
                      <TableCell className="text-xs">
                        {row.isWipFrozen ? (
                          row.wipFreezeReleased ? (
                            <Badge variant="success" className="gap-1">
                              <Unlock className="h-3 w-3" />
                              已评审解冻
                            </Badge>
                          ) : (
                            <Badge variant="destructive" className="gap-1">
                              <Lock className="h-3 w-3" />
                              在制已冻结
                            </Badge>
                          )
                        ) : (
                          <span className="text-muted-foreground">-</span>
                        )}
                        {row.ncNo ? (
                          <div className="mt-1 font-mono text-[11px] text-amber-600">
                            NC: {row.ncNo}
                          </div>
                        ) : null}
                      </TableCell>
                      <TableCell className="text-right">
                        <div className="flex justify-end gap-1">
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            onClick={() => void openDetailOrJudge(row, false)}
                          >
                            <Eye className="mr-1 h-3.5 w-3.5" />
                            详情
                          </Button>
                          {row.result === 'pending' && canJudge ? (
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              onClick={() => void openDetailOrJudge(row, true)}
                            >
                              <ClipboardCheck className="mr-1 h-3.5 w-3.5 text-primary" />
                              录入判定
                            </Button>
                          ) : null}
                          {row.isWipFrozen &&
                          !row.wipFreezeReleased &&
                          canRelease ? (
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              onClick={() => {
                                setReleaseTarget(row);
                                setReleaseDisposition('rework');
                                setReleaseReason('');
                              }}
                            >
                              <Unlock className="mr-1 h-3.5 w-3.5 text-emerald-600" />
                              评审解冻放行
                            </Button>
                          ) : null}
                          {row.result === 'pending' && canDelete ? (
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
            <span>共 {data?.total ?? 0} 条检验单</span>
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

      {/* 新建阶段检验单弹窗 */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>新建阶段质量检验单</DialogTitle>
            <DialogDescription>
              选择检验阶段、物料与来源单据后，自动匹配检验方案并计算 GB/T 2828.1 抽样数量与 Ac/Re。
            </DialogDescription>
          </DialogHeader>

          <div className="grid gap-4 py-2 sm:grid-cols-2">
            <div className="space-y-1.5">
              <Label htmlFor="si-stage">检验阶段</Label>
              <SimpleSelect
                id="si-stage"
                aria-label="检验阶段"
                value={createStage}
                onValueChange={(v) => {
                  const st = v as StageInspectStage;
                  setCreateStage(st);
                  setCreateSubType(st === 'IPQC' ? 'first' : st.toLowerCase());
                  setPreview(null);
                }}
                options={
                  enableMes
                    ? STAGE_INSPECT_OPTIONS
                    : STAGE_INSPECT_OPTIONS.filter((opt) => opt.value === 'OQC')
                }
              />
              {!enableMes ? (
                <p
                  data-testid="si-mes-disabled-hint"
                  className="text-xs text-amber-700"
                >
                  当前租户未开启 MES，仅支持 OQC 出货检验（IPQC / FQC 需先开启 MES 模块）
                </p>
              ) : null}
            </div>

            {createStage === 'IPQC' ? (
              <div className="space-y-1.5">
                <Label htmlFor="si-subtype">IPQC 检验类型</Label>
                <SimpleSelect
                  id="si-subtype"
                  aria-label="IPQC 检验类型"
                  value={createSubType}
                  onValueChange={setCreateSubType}
                  options={IPQC_SUBTYPE_OPTIONS}
                />
              </div>
            ) : (
              <div className="space-y-1.5">
                <Label htmlFor="si-lot-no">批次号（选填）</Label>
                <Input
                  id="si-lot-no"
                  value={createLotNo}
                  onChange={(e) => setCreateLotNo(e.target.value)}
                  placeholder="例如 LOT-20261203"
                />
              </div>
            )}

            {createStage !== 'OQC' ? (
              <div className="space-y-1.5">
                <Label htmlFor="si-work-order">关联生产工单（选填）</Label>
                {enableMes ? (
                  <SimpleSelect
                    id="si-work-order"
                    aria-label="关联生产工单"
                    value={createWorkOrderId}
                    onValueChange={(v) => {
                      setCreateWorkOrderId(v);
                      const matched = (workOrdersQuery.data ?? []).find(
                        (w) => w.id === v,
                      );
                      if (matched) {
                        setCreateMaterialId(matched.materialId);
                        setCreateLotQty(String(matched.planQty || 1));
                      }
                    }}
                    allowClear
                    clearLabel="不关联工单"
                    options={(workOrdersQuery.data ?? []).map((w) => ({
                      value: w.id,
                      label: `${w.woNo} - ${w.materialName ?? w.materialId}`,
                    }))}
                  />
                ) : (
                  <div className="rounded-md border border-dashed px-3 py-2 text-xs text-muted-foreground">
                    当前租户未开启 MES，暂无生产工单可选
                  </div>
                )}
              </div>
            ) : (
              <div className="space-y-1.5">
                <Label htmlFor="si-delivery">关联销售发货单（选填）</Label>
                <SimpleSelect
                  id="si-delivery"
                  aria-label="关联销售发货单"
                  value={createDeliveryId}
                  onValueChange={(v) => {
                    setCreateDeliveryId(v);
                    const matched = (deliveriesQuery.data ?? []).find(
                      (d) => d.id === v,
                    );
                    if (matched?.partnerId) {
                      setCreatePartnerId(matched.partnerId);
                    }
                  }}
                  allowClear
                  clearLabel="不关联发货单"
                  options={(deliveriesQuery.data ?? []).map((d) => ({
                    value: d.id,
                    label: d.docNo,
                  }))}
                />
              </div>
            )}

            <div className="space-y-1.5">
              <Label htmlFor="si-material">检验物料</Label>
              <SimpleSelect
                id="si-material"
                aria-label="检验物料"
                value={createMaterialId}
                onValueChange={(v) => {
                  setCreateMaterialId(v);
                  setPreview(null);
                }}
                allowClear
                clearLabel="请选择物料"
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} - ${m.name}`,
                }))}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="si-partner">往来单位 / 客户（选填）</Label>
              <SimpleSelect
                id="si-partner"
                aria-label="往来单位"
                value={createPartnerId}
                onValueChange={(v) => {
                  setCreatePartnerId(v);
                  setPreview(null);
                }}
                allowClear
                clearLabel="无"
                options={(partnersQuery.data ?? []).map((p) => ({
                  value: p.id,
                  label: `${p.code} - ${p.name}`,
                }))}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="si-lot-qty">检验批量 (LotQty)</Label>
              <div className="flex gap-2">
                <Input
                  id="si-lot-qty"
                  type="number"
                  min={1}
                  value={createLotQty}
                  onChange={(e) => setCreateLotQty(e.target.value)}
                />
                <Button
                  type="button"
                  variant="outline"
                  disabled={!createMaterialId || previewMutation.isPending}
                  onClick={() => previewMutation.mutate()}
                >
                  <Sparkles className="mr-1.5 h-3.5 w-3.5" />
                  自动带出抽样方案
                </Button>
              </div>
            </div>
          </div>

          {preview ? (
            <Alert>
              <AlertTitle>
                {preview.planCode
                  ? `已匹配检验方案：${preview.planCode} (${preview.planName})`
                  : '未配置专用方案（使用默认固定抽样）'}
              </AlertTitle>
              <AlertDescription className="mt-1 space-y-1 text-xs">
                <div>
                  应抽样数：<strong data-testid="preview-sample-qty">{preview.sampleQty}</strong>
                  {preview.ac !== null && preview.ac !== undefined
                    ? ` · Ac=${preview.ac} / Re=${preview.re}`
                    : ''}
                  {` · 严格度：${preview.severity}`}
                </div>
                <div>{preview.description}</div>
                {preview.items.length > 0 ? (
                  <div className="text-muted-foreground">
                    自动带出 {preview.items.length} 个检验项：
                    {preview.items.map((it) => it.itemName).join('、')}
                  </div>
                ) : null}
              </AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="si-remark">备注</Label>
            <Textarea
              id="si-remark"
              rows={2}
              value={createRemark}
              onChange={(e) => setCreateRemark(e.target.value)}
              placeholder="检验批说明..."
            />
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={createMutation.isPending}
              onClick={() => createMutation.mutate()}
            >
              创建检验单
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 详情与判定弹窗 */}
      <Dialog
        open={Boolean(detailTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setDetailTarget(null);
            setJudgeOpen(false);
          }
        }}
      >
        <DialogContent className="max-w-3xl">
          <DialogHeader>
            <DialogTitle>
              {judgeOpen ? '录入检验判定' : '检验单详情'} —{' '}
              {detailTarget?.inspectNo}
            </DialogTitle>
            <DialogDescription>
              阶段：{detailTarget?.stage} ({detailTarget?.subType}) · 物料：
              {detailTarget?.materialName} · 批量：{detailTarget?.lotQty} · 应抽样：
              {detailTarget?.sampleQty}
              {detailTarget?.ac !== null && detailTarget?.ac !== undefined
                ? ` · Ac=${detailTarget.ac} / Re=${detailTarget.re}`
                : ''}
            </DialogDescription>
          </DialogHeader>

          <div className="max-h-72 overflow-y-auto rounded-md border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>#</TableHead>
                  <TableHead>检验项目</TableHead>
                  <TableHead>标准范围</TableHead>
                  <TableHead>实测值</TableHead>
                  <TableHead>不良数</TableHead>
                  <TableHead>单项判定</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {judgeItems.length === 0 ? (
                  <TableRow>
                    <TableCell
                      colSpan={6}
                      className="py-4 text-center text-xs text-muted-foreground"
                    >
                      无明细检验项目，可直接录入整批判定结论
                    </TableCell>
                  </TableRow>
                ) : (
                  judgeItems.map((it, idx) => (
                    <TableRow key={it.itemId}>
                      <TableCell className="text-xs">{it.seq}</TableCell>
                      <TableCell className="text-xs font-medium">
                        {it.itemName}
                        <div className="font-mono text-[11px] text-muted-foreground">
                          {it.itemCode}
                        </div>
                      </TableCell>
                      <TableCell className="text-xs text-muted-foreground">
                        {it.lowerLimit !== null && it.lowerLimit !== undefined
                          ? `${it.lowerLimit} ~ ${it.upperLimit ?? ''} ${it.unit ?? ''}`
                          : it.targetValue || '定性目视'}
                      </TableCell>
                      <TableCell>
                        {judgeOpen ? (
                          <Input
                            aria-label={`实测值-${it.itemCode}`}
                            className="h-8 text-xs"
                            value={it.measuredValue}
                            onChange={(e) => {
                              const next = [...judgeItems];
                              next[idx] = {
                                ...it,
                                measuredValue: e.target.value,
                              };
                              setJudgeItems(next);
                            }}
                          />
                        ) : (
                          <span className="text-xs">
                            {it.measuredValue || '-'}
                          </span>
                        )}
                      </TableCell>
                      <TableCell>
                        {judgeOpen ? (
                          <Input
                            aria-label={`不良数-${it.itemCode}`}
                            type="number"
                            min={0}
                            className="h-8 w-20 text-xs"
                            value={it.defectQty}
                            onChange={(e) => {
                              const next = [...judgeItems];
                              next[idx] = { ...it, defectQty: e.target.value };
                              setJudgeItems(next);
                            }}
                          />
                        ) : (
                          <span className="text-xs tabular-nums">
                            {it.defectQty}
                          </span>
                        )}
                      </TableCell>
                      <TableCell className="text-xs">
                        {it.itemResult || '待定'}
                      </TableCell>
                    </TableRow>
                  ))
                )}
              </TableBody>
            </Table>
          </div>

          {judgeOpen && detailTarget?.result === 'pending' ? (
            <div className="space-y-3 border-t pt-3">
              <div className="grid gap-3 sm:grid-cols-3">
                <div className="space-y-1.5">
                  <Label htmlFor="judge-result">整批判定结论</Label>
                  <SimpleSelect
                    id="judge-result"
                    aria-label="整批判定结论"
                    value={judgeResult}
                    onValueChange={(v) => setJudgeResult(v as 'pass' | 'fail')}
                    options={[
                      { value: 'pass', label: '合格 (Pass)' },
                      { value: 'fail', label: '不合格 (Fail)' },
                    ]}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="judge-qual-qty">合格数</Label>
                  <Input
                    id="judge-qual-qty"
                    type="number"
                    min={0}
                    value={judgeQualifiedQty}
                    onChange={(e) => setJudgeQualifiedQty(e.target.value)}
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="judge-unqual-qty">不合格数</Label>
                  <Input
                    id="judge-unqual-qty"
                    type="number"
                    min={0}
                    value={judgeUnqualifiedQty}
                    onChange={(e) => setJudgeUnqualifiedQty(e.target.value)}
                  />
                </div>
              </div>

              {judgeResult === 'fail' ? (
                <Alert variant="destructive">
                  <ShieldAlert className="h-4 w-4" />
                  <AlertTitle>不合格联动提示</AlertTitle>
                  <AlertDescription className="text-xs">
                    {detailTarget?.stage === 'IPQC'
                      ? 'IPQC 判定不合格将自动冻结该工序在制、拦截下道工序开工/报工，并自动生成质量异常单 (NC) 与任务中心待办。'
                      : '判定不合格将自动生成质量异常单 (NC) 与任务中心待办，质量门禁将拦截下游流转。'}
                  </AlertDescription>
                </Alert>
              ) : null}

              {judgeResult === 'fail' ? (
                <div className="grid gap-3 sm:grid-cols-2">
                  <div className="space-y-1.5">
                    <Label htmlFor="judge-defect-name">不良现象/缺陷名称</Label>
                    <Input
                      id="judge-defect-name"
                      value={judgeDefectName}
                      onChange={(e) => setJudgeDefectName(e.target.value)}
                      placeholder="例如：外径超差 / 表面划伤"
                    />
                  </div>
                  <div className="space-y-1.5">
                    <Label htmlFor="judge-remark">判定备注</Label>
                    <Input
                      id="judge-remark"
                      value={judgeRemark}
                      onChange={(e) => setJudgeRemark(e.target.value)}
                      placeholder="异常原因或处置建议"
                    />
                  </div>
                </div>
              ) : null}
            </div>
          ) : null}

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setDetailTarget(null);
                setJudgeOpen(false);
              }}
            >
              关闭
            </Button>
            {judgeOpen && detailTarget?.result === 'pending' ? (
              <Button
                type="button"
                disabled={judgeMutation.isPending}
                onClick={() => judgeMutation.mutate()}
              >
                <CheckCircle2 className="mr-1.5 h-3.5 w-3.5" />
                提交检验判定
              </Button>
            ) : null}
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 在制冻结评审放行弹窗 */}
      <Dialog
        open={Boolean(releaseTarget)}
        onOpenChange={(open) => {
          if (!open) setReleaseTarget(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>
              IPQC 在制冻结评审放行 — {releaseTarget?.inspectNo}
            </DialogTitle>
            <DialogDescription>
              确认不合格品评审处置结论后，将解除对应工单工序的在制冻结状态，允许下道工序继续开工/报工。
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-3 py-2">
            <div className="space-y-1.5">
              <Label htmlFor="release-disposition">评审处置方式</Label>
              <SimpleSelect
                id="release-disposition"
                aria-label="评审处置方式"
                value={releaseDisposition}
                onValueChange={setReleaseDisposition}
                options={WIP_RELEASE_DISPOSITION_OPTIONS}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="release-reason">放行评审说明</Label>
              <Textarea
                id="release-reason"
                rows={3}
                value={releaseReason}
                onChange={(e) => setReleaseReason(e.target.value)}
                placeholder="填写返修/挑选/让步评审意见..."
              />
            </div>
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setReleaseTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={!releaseReason.trim() || releaseMutation.isPending}
              onClick={() => releaseMutation.mutate()}
            >
              确认解冻放行
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default StageInspectionsPage;
