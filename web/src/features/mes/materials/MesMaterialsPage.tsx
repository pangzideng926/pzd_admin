import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  CheckCircle2,
  ClipboardCheck,
  Eye,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  ShieldCheck,
  Trash2,
  Undo2,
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
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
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
import { mesMasterDataApi, mesWorkOrderApi } from '../api';
import { mesMaterialApi } from './api';
import type {
  BackflushLogDto,
  IssuePullCandidateLineDto,
  ProdIssueDto,
  ProdReturnDto,
} from './types';

const DOC_STATUS_META: Record<
  number,
  { label: string; variant: 'secondary' | 'success' | 'destructive' }
> = {
  0: { label: '草稿', variant: 'secondary' },
  2: { label: '已审核', variant: 'success' },
  3: { label: '已取消', variant: 'destructive' },
};

const BACKFLUSH_STATUS_META: Record<
  string,
  { label: string; variant: 'success' | 'warning' | 'secondary' }
> = {
  success: { label: '成功', variant: 'success' },
  partial_shortage: { label: '差异转盘点', variant: 'warning' },
  reversed: { label: '已冲回', variant: 'secondary' },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export function MesMaterialsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canIssueCreate = hasPermission('mes:issue:create');
  const canIssueDelete = hasPermission('mes:issue:delete');
  const canIssueAudit = hasPermission('mes:issue:audit');
  const canIssueUnaudit = hasPermission('mes:issue:unaudit');
  const canReturnCreate = hasPermission('mes:return:create');
  const canReturnDelete = hasPermission('mes:return:delete');
  const canReturnInspect = hasPermission('mes:return:inspect');
  const canReturnAudit = hasPermission('mes:return:audit');
  const canReturnUnaudit = hasPermission('mes:return:unaudit');
  const canBackflushExec = hasPermission('mes:backflush:execute');

  const [activeTab, setActiveTab] = useState<'issues' | 'returns' | 'backflush'>('issues');

  // 领/补料列表筛选
  const [issueTypeFilter, setIssueTypeFilter] = useState('ALL');
  const [issueStatusFilter, setIssueStatusFilter] = useState('ALL');
  const [issueKeyword, setIssueKeyword] = useState('');
  const [appliedIssueKeyword, setAppliedIssueKeyword] = useState('');
  const [issuePage, setIssuePage] = useState(1);

  // 退料列表筛选
  const [returnStatusFilter, setReturnStatusFilter] = useState('ALL');
  const [returnKeyword, setReturnKeyword] = useState('');
  const [appliedReturnKeyword, setAppliedReturnKeyword] = useState('');
  const [returnPage, setReturnPage] = useState(1);

  // 倒扣记录列表筛选
  const [bfTriggerFilter, setBfTriggerFilter] = useState('ALL');
  const [bfStatusFilter, setBfStatusFilter] = useState('ALL');
  const [bfKeyword, setBfKeyword] = useState('');
  const [appliedBfKeyword, setAppliedBfKeyword] = useState('');
  const [bfPage, setBfPage] = useState(1);

  // 详情抽屉
  const [detailIssueId, setDetailIssueId] = useState<string | null>(null);
  const [detailReturnId, setDetailReturnId] = useState<string | null>(null);

  // 新建领/补料弹窗
  const [createIssueOpen, setCreateIssueOpen] = useState(false);
  const [newIssueType, setNewIssueType] = useState<'issue' | 'supplement'>('issue');
  const [newIssueWoId, setNewIssueWoId] = useState('');
  const [newIssueWhId, setNewIssueWhId] = useState('');
  const [newIssueLineSideWhId, setNewIssueLineSideWhId] = useState('');
  const [newIssueOverReason, setNewIssueOverReason] = useState('');
  const [newIssueReserve, setNewIssueReserve] = useState(false);
  const [newIssueRemark, setNewIssueRemark] = useState('');
  const [pullLines, setPullLines] = useState<
    Array<{
      woMaterialId: string;
      materialId: string;
      materialCode: string;
      materialName: string;
      stillRequiredQty: number;
      qty: string;
      locationId: string;
      selected: boolean;
    }>
  >([]);

  // 审核超领确认弹窗
  const [auditIssueTarget, setAuditIssueTarget] = useState<ProdIssueDto | null>(null);
  const [auditOverReason, setAuditOverReason] = useState('');

  // 新建退料弹窗
  const [createReturnOpen, setCreateReturnOpen] = useState(false);
  const [newReturnWoId, setNewReturnWoId] = useState('');
  const [newReturnWhId, setNewReturnWhId] = useState('');
  const [newReturnNeedInspect, setNewReturnNeedInspect] = useState(false);
  const [newReturnMatId, setNewReturnMatId] = useState('');
  const [newReturnLocId, setNewReturnLocId] = useState('');
  const [newReturnQty, setNewReturnQty] = useState('');
  const [newReturnRemark, setNewReturnRemark] = useState('');

  // 退料检验弹窗
  const [inspectTarget, setInspectTarget] = useState<ProdReturnDto | null>(null);
  const [inspectPassed, setInspectPassed] = useState(true);
  const [inspectRemark, setInspectRemark] = useState('');

  // 倒扣执行弹窗
  const [execBfOpen, setExecBfOpen] = useState(false);
  const [bfWoId, setBfWoId] = useState('');
  const [bfTriggerType, setBfTriggerType] = useState<'report' | 'completion'>('report');
  const [bfProducedQty, setBfProducedQty] = useState('1');
  const [bfWarehouseId, setBfWarehouseId] = useState('');
  const [bfRemark, setBfRemark] = useState('');

  const pageSize = 15;

  const issuesQuery = useQuery({
    queryKey: [
      'mes-prod-issues',
      issueTypeFilter,
      issueStatusFilter,
      appliedIssueKeyword,
      issuePage,
    ],
    queryFn: () =>
      mesMaterialApi.getIssues({
        page: issuePage,
        pageSize,
        ...(issueTypeFilter !== 'ALL' ? { issueType: issueTypeFilter } : {}),
        ...(issueStatusFilter !== 'ALL'
          ? { docStatus: Number(issueStatusFilter) }
          : {}),
        ...(appliedIssueKeyword ? { keyword: appliedIssueKeyword } : {}),
      }),
    enabled: activeTab === 'issues',
  });

  const returnsQuery = useQuery({
    queryKey: [
      'mes-prod-returns',
      returnStatusFilter,
      appliedReturnKeyword,
      returnPage,
    ],
    queryFn: () =>
      mesMaterialApi.getReturns({
        page: returnPage,
        pageSize,
        ...(returnStatusFilter !== 'ALL'
          ? { docStatus: Number(returnStatusFilter) }
          : {}),
        ...(appliedReturnKeyword ? { keyword: appliedReturnKeyword } : {}),
      }),
    enabled: activeTab === 'returns',
  });

  const backflushQuery = useQuery({
    queryKey: [
      'mes-backflush-logs',
      bfTriggerFilter,
      bfStatusFilter,
      appliedBfKeyword,
      bfPage,
    ],
    queryFn: () =>
      mesMaterialApi.getBackflushLogs({
        page: bfPage,
        pageSize,
        ...(bfTriggerFilter !== 'ALL' ? { triggerType: bfTriggerFilter } : {}),
        ...(bfStatusFilter !== 'ALL' ? { status: bfStatusFilter } : {}),
        ...(appliedBfKeyword ? { keyword: appliedBfKeyword } : {}),
      }),
    enabled: activeTab === 'backflush',
  });

  const workOrdersQuery = useQuery({
    queryKey: ['mes-wo-active-options'],
    queryFn: () => mesWorkOrderApi.getPage({ page: 1, pageSize: 100 }),
    enabled: createIssueOpen || createReturnOpen || execBfOpen,
  });

  const warehousesQuery = useQuery({
    queryKey: ['mes-warehouses-options'],
    queryFn: () => mesMasterDataApi.listWarehouses(),
    enabled: createIssueOpen || createReturnOpen || execBfOpen,
  });

  const materialsQuery = useQuery({
    queryKey: ['mes-materials-options'],
    queryFn: () => mesMasterDataApi.listMaterials(),
    enabled: createReturnOpen,
  });

  const issueLocationsQuery = useQuery({
    queryKey: ['mes-locations-options', newIssueWhId],
    queryFn: () => mesMaterialApi.listLocations(newIssueWhId || undefined),
    enabled: createIssueOpen && Boolean(newIssueWhId),
  });

  const returnLocationsQuery = useQuery({
    queryKey: ['mes-locations-options', newReturnWhId],
    queryFn: () => mesMaterialApi.listLocations(newReturnWhId || undefined),
    enabled: createReturnOpen && Boolean(newReturnWhId),
  });

  const issueDetailQuery = useQuery({
    queryKey: ['mes-prod-issue-detail', detailIssueId],
    queryFn: () => mesMaterialApi.getIssueById(detailIssueId!),
    enabled: Boolean(detailIssueId),
  });

  const returnDetailQuery = useQuery({
    queryKey: ['mes-prod-return-detail', detailReturnId],
    queryFn: () => mesMaterialApi.getReturnById(detailReturnId!),
    enabled: Boolean(detailReturnId),
  });

  const loadPullCandidates = async (woId: string) => {
    setNewIssueWoId(woId);
    if (!woId) {
      setPullLines([]);
      return;
    }
    try {
      const list: IssuePullCandidateLineDto[] =
        await mesMaterialApi.getIssuePullCandidates(woId);
      setPullLines(
        list.map((c) => ({
          woMaterialId: c.woMaterialId,
          materialId: c.materialId,
          materialCode: c.materialCode,
          materialName: c.materialName,
          stillRequiredQty: c.stillRequiredQty,
          qty: c.stillRequiredQty > 0 ? String(c.stillRequiredQty) : '1',
          locationId: c.defaultLocationId ?? '',
          selected: c.stillRequiredQty > 0,
        })),
      );
      const wo = workOrdersQuery.data?.items.find((w) => w.id === woId);
      if (wo?.lineSideWarehouseId) {
        setNewIssueLineSideWhId(wo.lineSideWarehouseId);
      }
      if (!newIssueWhId && list[0]?.defaultWarehouseId) {
        setNewIssueWhId(list[0].defaultWarehouseId);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '加载工单用料失败');
    }
  };

  const refreshAll = async () => {
    await queryClient.invalidateQueries({ queryKey: ['mes-prod-issues'] });
    await queryClient.invalidateQueries({ queryKey: ['mes-prod-returns'] });
    await queryClient.invalidateQueries({ queryKey: ['mes-backflush-logs'] });
    await queryClient.invalidateQueries({ queryKey: ['mes-wip-balances'] });
  };

  const createIssueMutation = useMutation({
    mutationFn: () => {
      const selected = pullLines.filter((l) => l.selected && Number(l.qty) > 0);
      if (selected.length === 0) {
        throw new Error('请至少勾选一条数量大于 0 的领料明细');
      }
      return mesMaterialApi.createIssue({
        issueType: newIssueType,
        workOrderId: newIssueWoId,
        warehouseId: newIssueWhId,
        ...(newIssueLineSideWhId
          ? { lineSideWarehouseId: newIssueLineSideWhId }
          : {}),
        ...(newIssueOverReason.trim()
          ? { overIssueReason: newIssueOverReason.trim() }
          : {}),
        reserveOnCreate: newIssueReserve,
        ...(newIssueRemark.trim() ? { remark: newIssueRemark.trim() } : {}),
        lines: selected.map((l) => ({
          woMaterialId: l.woMaterialId,
          materialId: l.materialId,
          warehouseId: newIssueWhId,
          ...(l.locationId ? { locationId: l.locationId } : {}),
          qty: Number(l.qty),
        })),
      });
    },
    onSuccess: async (created) => {
      toast.success(`单据「${created.issueNo}」已创建`);
      setCreateIssueOpen(false);
      setNewIssueOverReason('');
      setNewIssueRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建领/补料单失败');
    },
  });

  const issueActionMutation = useMutation({
    mutationFn: async (vars: {
      id: string;
      action: 'audit' | 'unaudit' | 'cancel' | 'delete' | 'reserve';
      overIssueReason?: string;
    }) => {
      switch (vars.action) {
        case 'audit':
          return mesMaterialApi.auditIssue(
            vars.id,
            vars.overIssueReason
              ? { overIssueReason: vars.overIssueReason }
              : undefined,
          );
        case 'unaudit':
          return mesMaterialApi.unauditIssue(vars.id);
        case 'cancel':
          return mesMaterialApi.cancelIssue(vars.id);
        case 'reserve':
          return mesMaterialApi.reserveIssue(vars.id);
        case 'delete':
          return mesMaterialApi.deleteIssue(vars.id);
      }
    },
    onSuccess: async (_, vars) => {
      const msgMap = {
        audit: '审核过账成功',
        unaudit: '反审核回冲成功',
        cancel: '已取消',
        reserve: '库存预留建立成功',
        delete: '已删除',
      };
      toast.success(msgMap[vars.action]);
      setAuditIssueTarget(null);
      setAuditOverReason('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '操作失败');
    },
  });

  const createReturnMutation = useMutation({
    mutationFn: () =>
      mesMaterialApi.createReturn({
        workOrderId: newReturnWoId,
        warehouseId: newReturnWhId,
        needInspect: newReturnNeedInspect,
        ...(newReturnRemark.trim() ? { remark: newReturnRemark.trim() } : {}),
        lines: [
          {
            materialId: newReturnMatId,
            warehouseId: newReturnWhId,
            ...(newReturnLocId ? { locationId: newReturnLocId } : {}),
            qty: Number(newReturnQty),
          },
        ],
      }),
    onSuccess: async (created) => {
      toast.success(`退料单「${created.returnNo}」已创建`);
      setCreateReturnOpen(false);
      setNewReturnQty('');
      setNewReturnRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建退料单失败');
    },
  });

  const returnActionMutation = useMutation({
    mutationFn: async (vars: {
      id: string;
      action: 'audit' | 'unaudit' | 'cancel' | 'delete';
    }) => {
      switch (vars.action) {
        case 'audit':
          return mesMaterialApi.auditReturn(vars.id);
        case 'unaudit':
          return mesMaterialApi.unauditReturn(vars.id);
        case 'cancel':
          return mesMaterialApi.cancelReturn(vars.id);
        case 'delete':
          return mesMaterialApi.deleteReturn(vars.id);
      }
    },
    onSuccess: async (_, vars) => {
      const msgMap = {
        audit: '退料审核入库成功',
        unaudit: '退料反审核成功',
        cancel: '退料单已取消',
        delete: '退料单已删除',
      };
      toast.success(msgMap[vars.action]);
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '操作失败');
    },
  });

  const inspectMutation = useMutation({
    mutationFn: () => {
      if (!inspectTarget) throw new Error('未选择退料单');
      return mesMaterialApi.inspectReturn(inspectTarget.id, {
        passed: inspectPassed,
        ...(inspectRemark.trim() ? { remark: inspectRemark.trim() } : {}),
      });
    },
    onSuccess: async () => {
      toast.success('退料检验结果已录入');
      setInspectTarget(null);
      setInspectRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '检验录入失败');
    },
  });

  const executeBackflushMutation = useMutation({
    mutationFn: () =>
      mesMaterialApi.executeBackflush({
        workOrderId: bfWoId,
        triggerType: bfTriggerType,
        producedQty: Number(bfProducedQty),
        ...(bfWarehouseId ? { warehouseId: bfWarehouseId } : {}),
        ...(bfRemark.trim() ? { remark: bfRemark.trim() } : {}),
      }),
    onSuccess: async (res) => {
      toast.success(
        res.totalShortageQty > 0
          ? `倒扣完成：实扣 ${formatQty(res.totalDeductedQty)}，差异 ${formatQty(res.totalShortageQty)} 已转盘点计划`
          : `倒扣完成：实扣 ${formatQty(res.totalDeductedQty)}`,
      );
      setExecBfOpen(false);
      setBfRemark('');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '倒扣执行失败');
    },
  });

  const reverseBackflushMutation = useMutation({
    mutationFn: (id: string) => mesMaterialApi.reverseBackflush(id),
    onSuccess: async () => {
      toast.success('倒扣料已完整冲回');
      await refreshAll();
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '倒扣冲回失败');
    },
  });

  const issues = issuesQuery.data?.items ?? [];
  const returns = returnsQuery.data?.items ?? [];
  const bfLogs = backflushQuery.data?.items ?? [];
  const activeWos = (workOrdersQuery.data?.items ?? []).filter(
    (w) => w.status === 'Released' || w.status === 'InProgress',
  );
  const warehouses = warehousesQuery.data ?? [];
  const materials = materialsQuery.data ?? [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="生产领退补料与倒扣管理"
        subtitle="支持按生产工单拉单领料、超领审批控制、退料检验入库、补料与 BOM 倒扣料追溯及冲回。"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            {canIssueCreate ? (
              <>
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setNewIssueType('issue');
                    setNewIssueWoId('');
                    setPullLines([]);
                    setCreateIssueOpen(true);
                  }}
                >
                  <Plus className="mr-1.5 h-3.5 w-3.5" />
                  新建领料单
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  onClick={() => {
                    setNewIssueType('supplement');
                    setNewIssueWoId('');
                    setPullLines([]);
                    setCreateIssueOpen(true);
                  }}
                >
                  <Plus className="mr-1.5 h-3.5 w-3.5" />
                  新建补料单
                </Button>
              </>
            ) : null}
            {canReturnCreate ? (
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={() => setCreateReturnOpen(true)}
              >
                <RotateCcw className="mr-1.5 h-3.5 w-3.5" />
                新建退料单
              </Button>
            ) : null}
            {canBackflushExec ? (
              <Button
                type="button"
                size="sm"
                variant="secondary"
                onClick={() => setExecBfOpen(true)}
              >
                <ShieldCheck className="mr-1.5 h-3.5 w-3.5" />
                执行倒扣料
              </Button>
            ) : null}
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() => refreshAll()}
            >
              <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
              刷新
            </Button>
          </div>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) =>
          setActiveTab(v as 'issues' | 'returns' | 'backflush')
        }
      >
        <TabsList>
          <TabsTrigger value="issues">生产领料/补料</TabsTrigger>
          <TabsTrigger value="returns">生产退料</TabsTrigger>
          <TabsTrigger value="backflush">倒扣料记录</TabsTrigger>
        </TabsList>

        {/* Tab 1: 领料/补料 */}
        <TabsContent value="issues" className="mt-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center gap-3">
                <SimpleSelect
                  value={issueTypeFilter}
                  onValueChange={(val) => {
                    setIssueTypeFilter(val);
                    setIssuePage(1);
                  }}
                  options={[
                    { value: 'ALL', label: '全部类型' },
                    { value: 'issue', label: '生产领料' },
                    { value: 'supplement', label: '生产补料' },
                  ]}
                  className="w-36"
                />
                <SimpleSelect
                  value={issueStatusFilter}
                  onValueChange={(val) => {
                    setIssueStatusFilter(val);
                    setIssuePage(1);
                  }}
                  options={[
                    { value: 'ALL', label: '全部状态' },
                    { value: '0', label: '草稿' },
                    { value: '2', label: '已审核' },
                    { value: '3', label: '已取消' },
                  ]}
                  className="w-32"
                />
                <div className="flex items-center gap-2">
                  <Input
                    value={issueKeyword}
                    onChange={(e) => setIssueKeyword(e.target.value)}
                    placeholder="单号 / 工单号"
                    className="w-56"
                  />
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      setAppliedIssueKeyword(issueKeyword.trim());
                      setIssuePage(1);
                    }}
                  >
                    <Search className="mr-1 h-3.5 w-3.5" />
                    查询
                  </Button>
                </div>
              </div>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>领/补料单号</TableHead>
                    <TableHead>类型</TableHead>
                    <TableHead>关联工单</TableHead>
                    <TableHead>发料仓库</TableHead>
                    <TableHead>线边仓</TableHead>
                    <TableHead>超领</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {issues.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={8}
                        className="py-8 text-center text-muted-foreground"
                      >
                        暂无生产领/补料单据
                      </TableCell>
                    </TableRow>
                  ) : (
                    issues.map((item) => {
                      const statusMeta = DOC_STATUS_META[item.docStatus] ?? {
                        label: String(item.docStatus),
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={item.id}>
                          <TableCell className="font-medium">
                            {item.issueNo}
                          </TableCell>
                          <TableCell>
                            <Badge
                              variant={
                                item.issueType === 'supplement'
                                  ? 'warning'
                                  : 'outline'
                              }
                            >
                              {item.issueType === 'supplement'
                                ? '生产补料'
                                : '生产领料'}
                            </Badge>
                          </TableCell>
                          <TableCell>{item.woNo}</TableCell>
                          <TableCell>{item.warehouseName}</TableCell>
                          <TableCell>
                            {item.lineSideWarehouseName || '-'}
                          </TableCell>
                          <TableCell>
                            {item.isOverIssue ? (
                              <Badge variant="warning">超领</Badge>
                            ) : (
                              '-'
                            )}
                          </TableCell>
                          <TableCell>
                            <Badge variant={statusMeta.variant}>
                              {statusMeta.label}
                            </Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1.5">
                              <Button
                                type="button"
                                size="sm"
                                variant="ghost"
                                onClick={() => setDetailIssueId(item.id)}
                              >
                                <Eye className="mr-1 h-3.5 w-3.5" />
                                详情
                              </Button>
                              {item.docStatus === 0 && canIssueAudit ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  onClick={() => {
                                    if (item.isOverIssue && !item.overIssueReason) {
                                      setAuditIssueTarget(item);
                                      setAuditOverReason('');
                                    } else {
                                      issueActionMutation.mutate({
                                        id: item.id,
                                        action: 'audit',
                                      });
                                    }
                                  }}
                                >
                                  <CheckCircle2 className="mr-1 h-3.5 w-3.5" />
                                  审核过账
                                </Button>
                              ) : null}
                              {item.docStatus === 2 && canIssueUnaudit ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="outline"
                                  onClick={() =>
                                    issueActionMutation.mutate({
                                      id: item.id,
                                      action: 'unaudit',
                                    })
                                  }
                                >
                                  <Undo2 className="mr-1 h-3.5 w-3.5" />
                                  反审核
                                </Button>
                              ) : null}
                              {item.docStatus === 0 && canIssueDelete ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="ghost"
                                  onClick={() =>
                                    issueActionMutation.mutate({
                                      id: item.id,
                                      action: 'delete',
                                    })
                                  }
                                >
                                  <Trash2 className="h-3.5 w-3.5" />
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

        {/* Tab 2: 生产退料 */}
        <TabsContent value="returns" className="mt-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center gap-3">
                <SimpleSelect
                  value={returnStatusFilter}
                  onValueChange={(val) => {
                    setReturnStatusFilter(val);
                    setReturnPage(1);
                  }}
                  options={[
                    { value: 'ALL', label: '全部状态' },
                    { value: '0', label: '草稿' },
                    { value: '2', label: '已审核' },
                    { value: '3', label: '已取消' },
                  ]}
                  className="w-32"
                />
                <div className="flex items-center gap-2">
                  <Input
                    value={returnKeyword}
                    onChange={(e) => setReturnKeyword(e.target.value)}
                    placeholder="退料单号 / 工单号"
                    className="w-56"
                  />
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      setAppliedReturnKeyword(returnKeyword.trim());
                      setReturnPage(1);
                    }}
                  >
                    <Search className="mr-1 h-3.5 w-3.5" />
                    查询
                  </Button>
                </div>
              </div>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>退料单号</TableHead>
                    <TableHead>关联工单</TableHead>
                    <TableHead>退入仓库</TableHead>
                    <TableHead>需检验</TableHead>
                    <TableHead>检验结果</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {returns.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={7}
                        className="py-8 text-center text-muted-foreground"
                      >
                        暂无生产退料单据
                      </TableCell>
                    </TableRow>
                  ) : (
                    returns.map((ret) => {
                      const statusMeta = DOC_STATUS_META[ret.docStatus] ?? {
                        label: String(ret.docStatus),
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={ret.id}>
                          <TableCell className="font-medium">
                            {ret.returnNo}
                          </TableCell>
                          <TableCell>{ret.woNo}</TableCell>
                          <TableCell>{ret.warehouseName}</TableCell>
                          <TableCell>
                            {ret.needInspect ? '是' : '免检'}
                          </TableCell>
                          <TableCell>
                            {!ret.needInspect ? (
                              '-'
                            ) : ret.inspectPassed === true ? (
                              <Badge variant="success">合格</Badge>
                            ) : ret.inspectPassed === false ? (
                              <Badge variant="destructive">不合格</Badge>
                            ) : (
                              <Badge variant="secondary">待检</Badge>
                            )}
                          </TableCell>
                          <TableCell>
                            <Badge variant={statusMeta.variant}>
                              {statusMeta.label}
                            </Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            <div className="flex justify-end gap-1.5">
                              <Button
                                type="button"
                                size="sm"
                                variant="ghost"
                                onClick={() => setDetailReturnId(ret.id)}
                              >
                                <Eye className="mr-1 h-3.5 w-3.5" />
                                详情
                              </Button>
                              {ret.docStatus === 0 &&
                              ret.needInspect &&
                              canReturnInspect ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="outline"
                                  onClick={() => {
                                    setInspectTarget(ret);
                                    setInspectPassed(true);
                                    setInspectRemark('');
                                  }}
                                >
                                  <ClipboardCheck className="mr-1 h-3.5 w-3.5" />
                                  检验
                                </Button>
                              ) : null}
                              {ret.docStatus === 0 && canReturnAudit ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  onClick={() =>
                                    returnActionMutation.mutate({
                                      id: ret.id,
                                      action: 'audit',
                                    })
                                  }
                                >
                                  <CheckCircle2 className="mr-1 h-3.5 w-3.5" />
                                  审核入库
                                </Button>
                              ) : null}
                              {ret.docStatus === 2 && canReturnUnaudit ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="outline"
                                  onClick={() =>
                                    returnActionMutation.mutate({
                                      id: ret.id,
                                      action: 'unaudit',
                                    })
                                  }
                                >
                                  <Undo2 className="mr-1 h-3.5 w-3.5" />
                                  反审核
                                </Button>
                              ) : null}
                              {ret.docStatus === 0 && canReturnDelete ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="ghost"
                                  onClick={() =>
                                    returnActionMutation.mutate({
                                      id: ret.id,
                                      action: 'delete',
                                    })
                                  }
                                >
                                  <Trash2 className="h-3.5 w-3.5" />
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

        {/* Tab 3: 倒扣料记录 */}
        <TabsContent value="backflush" className="mt-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-center gap-3">
                <SimpleSelect
                  value={bfTriggerFilter}
                  onValueChange={(val) => {
                    setBfTriggerFilter(val);
                    setBfPage(1);
                  }}
                  options={[
                    { value: 'ALL', label: '全部触发来源' },
                    { value: 'report', label: '工序报工' },
                    { value: 'completion', label: '完工入库' },
                  ]}
                  className="w-36"
                />
                <SimpleSelect
                  value={bfStatusFilter}
                  onValueChange={(val) => {
                    setBfStatusFilter(val);
                    setBfPage(1);
                  }}
                  options={[
                    { value: 'ALL', label: '全部状态' },
                    { value: 'success', label: '成功' },
                    { value: 'partial_shortage', label: '差异转盘点' },
                    { value: 'reversed', label: '已冲回' },
                  ]}
                  className="w-36"
                />
                <div className="flex items-center gap-2">
                  <Input
                    value={bfKeyword}
                    onChange={(e) => setBfKeyword(e.target.value)}
                    placeholder="倒扣流水号 / 工单号"
                    className="w-56"
                  />
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      setAppliedBfKeyword(bfKeyword.trim());
                      setBfPage(1);
                    }}
                  >
                    <Search className="mr-1 h-3.5 w-3.5" />
                    查询
                  </Button>
                </div>
              </div>
            </CardHeader>
            <CardContent>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>倒扣流水号</TableHead>
                    <TableHead>工单号</TableHead>
                    <TableHead>触发</TableHead>
                    <TableHead>物料</TableHead>
                    <TableHead>仓库 / 批号</TableHead>
                    <TableHead className="text-right">应扣</TableHead>
                    <TableHead className="text-right">实扣</TableHead>
                    <TableHead className="text-right">缺口差异</TableHead>
                    <TableHead>差异盘点单</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {bfLogs.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={11}
                        className="py-8 text-center text-muted-foreground"
                      >
                        暂无倒扣料执行记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    bfLogs.map((log: BackflushLogDto) => {
                      const meta = BACKFLUSH_STATUS_META[log.status] ?? {
                        label: log.status,
                        variant: 'secondary' as const,
                      };
                      return (
                        <TableRow key={log.id}>
                          <TableCell className="font-medium">
                            {log.backflushNo}
                          </TableCell>
                          <TableCell>{log.woNo}</TableCell>
                          <TableCell>
                            {log.triggerType === 'completion'
                              ? '完工入库'
                              : '工序报工'}
                          </TableCell>
                          <TableCell>
                            {log.materialCode} {log.materialName}
                          </TableCell>
                          <TableCell>
                            {log.warehouseName}
                            {log.lotNo ? ` / ${log.lotNo}` : ''}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(log.expectedQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(log.deductedQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {log.shortageQty > 0 ? (
                              <span className="font-medium text-amber-600">
                                {formatQty(log.shortageQty)}
                              </span>
                            ) : (
                              formatQty(log.shortageQty)
                            )}
                          </TableCell>
                          <TableCell>
                            {log.varianceStocktakePlanNo || '-'}
                          </TableCell>
                          <TableCell>
                            <Badge variant={meta.variant}>{meta.label}</Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            {!log.isReversed &&
                            !log.reversalOfId &&
                            canBackflushExec ? (
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                onClick={() =>
                                  reverseBackflushMutation.mutate(
                                    log.reportId ?? log.id,
                                  )
                                }
                              >
                                <XCircle className="mr-1 h-3.5 w-3.5" />
                                冲回
                              </Button>
                            ) : (
                              '-'
                            )}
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
      </Tabs>

      {/* 领/补料详情抽屉 */}
      <Sheet
        open={Boolean(detailIssueId)}
        onOpenChange={(open) => !open && setDetailIssueId(null)}
      >
        <SheetContent className="w-full sm:max-w-2xl overflow-y-auto">
          <SheetHeader>
            <SheetTitle>
              {issueDetailQuery.data?.issueNo ?? '领料单详情'}
            </SheetTitle>
            <SheetDescription>
              工单 {issueDetailQuery.data?.woNo} · 发料仓{' '}
              {issueDetailQuery.data?.warehouseName}
            </SheetDescription>
          </SheetHeader>
          {issueDetailQuery.data ? (
            <div className="mt-4 space-y-4">
              {issueDetailQuery.data.isOverIssue ? (
                <Alert>
                  <AlertTriangle className="h-4 w-4" />
                  <AlertTitle>超领单据</AlertTitle>
                  <AlertDescription>
                    原因：{issueDetailQuery.data.overIssueReason || '待填写'}
                  </AlertDescription>
                </Alert>
              ) : null}
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>物料</TableHead>
                    <TableHead>库位</TableHead>
                    <TableHead>批号</TableHead>
                    <TableHead className="text-right">数量</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {issueDetailQuery.data.lines.map((l) => (
                    <TableRow key={l.id}>
                      <TableCell>
                        {l.materialCode} {l.materialName}
                      </TableCell>
                      <TableCell>{l.locationName || l.locationCode}</TableCell>
                      <TableCell>{l.lotNo || '-'}</TableCell>
                      <TableCell className="text-right">
                        {formatQty(l.qty)} {l.uomName}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>

      {/* 退料详情抽屉 */}
      <Sheet
        open={Boolean(detailReturnId)}
        onOpenChange={(open) => !open && setDetailReturnId(null)}
      >
        <SheetContent className="w-full sm:max-w-2xl overflow-y-auto">
          <SheetHeader>
            <SheetTitle>
              {returnDetailQuery.data?.returnNo ?? '退料单详情'}
            </SheetTitle>
            <SheetDescription>
              工单 {returnDetailQuery.data?.woNo} · 退入仓{' '}
              {returnDetailQuery.data?.warehouseName}
            </SheetDescription>
          </SheetHeader>
          {returnDetailQuery.data ? (
            <div className="mt-4">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>物料</TableHead>
                    <TableHead>库位</TableHead>
                    <TableHead>批号</TableHead>
                    <TableHead className="text-right">退料数量</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {returnDetailQuery.data.lines.map((l) => (
                    <TableRow key={l.id}>
                      <TableCell>
                        {l.materialCode} {l.materialName}
                      </TableCell>
                      <TableCell>{l.locationName || l.locationCode}</TableCell>
                      <TableCell>{l.lotNo || '-'}</TableCell>
                      <TableCell className="text-right">
                        {formatQty(l.qty)} {l.uomName}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>

      {/* 新建领/补料单弹窗 */}
      <Dialog open={createIssueOpen} onOpenChange={setCreateIssueOpen}>
        <DialogContent className="max-w-3xl max-h-[85vh] overflow-y-auto">
          <DialogHeader>
            <DialogTitle>
              {newIssueType === 'supplement' ? '新建生产补料单' : '新建生产领料单'}
            </DialogTitle>
            <DialogDescription>
              选择已下达或生产中工单自动拉取用料需求，并指定发料仓库。
            </DialogDescription>
          </DialogHeader>
          <div className="grid grid-cols-1 gap-4 md:grid-cols-2">
            <div>
              <Label>生产工单</Label>
              <SimpleSelect
                value={newIssueWoId}
                onValueChange={loadPullCandidates}
                placeholder="请选择工单"
                options={activeWos.map((w) => ({
                  value: w.id,
                  label: `${w.woNo} - ${w.materialName}`,
                }))}
              />
            </div>
            <div>
              <Label>发料仓库</Label>
              <SimpleSelect
                value={newIssueWhId}
                onValueChange={setNewIssueWhId}
                placeholder="请选择发料仓"
                options={warehouses.map((w) => ({
                  value: w.id,
                  label: `${w.code} ${w.name}`,
                }))}
              />
            </div>
            <div>
              <Label>目标线边仓（可选）</Label>
              <SimpleSelect
                value={newIssueLineSideWhId}
                onValueChange={setNewIssueLineSideWhId}
                placeholder="跟随工单或默认"
                options={warehouses.map((w) => ({
                  value: w.id,
                  label: `${w.code} ${w.name}`,
                }))}
              />
            </div>
            <div className="flex items-end gap-2 pb-2">
              <Checkbox
                id="reserve-on-create"
                checked={newIssueReserve}
                onCheckedChange={(v) => setNewIssueReserve(Boolean(v))}
              />
              <Label htmlFor="reserve-on-create">创建时建立库存预留</Label>
            </div>
            <div className="md:col-span-2">
              <Label>超领原因（超领或补料超出需求时必填）</Label>
              <Input
                value={newIssueOverReason}
                onChange={(e) => setNewIssueOverReason(e.target.value)}
                placeholder="例如：产线制程损耗补领"
              />
            </div>
          </div>

          {pullLines.length > 0 ? (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="w-12">选</TableHead>
                  <TableHead>物料</TableHead>
                  <TableHead className="text-right">待领</TableHead>
                  <TableHead>库位</TableHead>
                  <TableHead className="w-28 text-right">本次数量</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {pullLines.map((line, idx) => (
                  <TableRow key={line.woMaterialId}>
                    <TableCell>
                      <Checkbox
                        checked={line.selected}
                        onCheckedChange={(v) => {
                          const next = [...pullLines];
                          next[idx] = { ...line, selected: Boolean(v) };
                          setPullLines(next);
                        }}
                      />
                    </TableCell>
                    <TableCell>
                      {line.materialCode} {line.materialName}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(line.stillRequiredQty)}
                    </TableCell>
                    <TableCell>
                      <SimpleSelect
                        value={line.locationId}
                        onValueChange={(val) => {
                          const next = [...pullLines];
                          next[idx] = { ...line, locationId: val };
                          setPullLines(next);
                        }}
                        placeholder="默认库位"
                        options={(issueLocationsQuery.data ?? []).map((loc) => ({
                          value: loc.id,
                          label: `${loc.code} ${loc.name}`,
                        }))}
                      />
                    </TableCell>
                    <TableCell>
                      <Input
                        type="number"
                        value={line.qty}
                        onChange={(e) => {
                          const next = [...pullLines];
                          next[idx] = { ...line, qty: e.target.value };
                          setPullLines(next);
                        }}
                      />
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          ) : null}

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateIssueOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={createIssueMutation.isPending || !newIssueWoId || !newIssueWhId}
              onClick={() => createIssueMutation.mutate()}
            >
              确认创建
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 超领原因确认审核弹窗 */}
      <Dialog
        open={Boolean(auditIssueTarget)}
        onOpenChange={(open) => !open && setAuditIssueTarget(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>超领审核确认</DialogTitle>
            <DialogDescription>
              单据 {auditIssueTarget?.issueNo} 存在超领，请填写超领原因后提交审批。
            </DialogDescription>
          </DialogHeader>
          <Textarea
            value={auditOverReason}
            onChange={(e) => setAuditOverReason(e.target.value)}
            placeholder="请输入超领原因"
          />
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setAuditIssueTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={!auditOverReason.trim() || issueActionMutation.isPending}
              onClick={() =>
                auditIssueTarget &&
                issueActionMutation.mutate({
                  id: auditIssueTarget.id,
                  action: 'audit',
                  overIssueReason: auditOverReason.trim(),
                })
              }
            >
              确认审核
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 新建退料单弹窗 */}
      <Dialog open={createReturnOpen} onOpenChange={setCreateReturnOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>新建生产退料单</DialogTitle>
            <DialogDescription>
              退料数量不得超过工单净已领量；若启用退料检验，须检验合格后方可审核入库。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <div>
              <Label>生产工单</Label>
              <SimpleSelect
                value={newReturnWoId}
                onValueChange={setNewReturnWoId}
                placeholder="请选择工单"
                options={activeWos.map((w) => ({
                  value: w.id,
                  label: `${w.woNo} - ${w.materialName}`,
                }))}
              />
            </div>
            <div>
              <Label>退入仓库</Label>
              <SimpleSelect
                value={newReturnWhId}
                onValueChange={setNewReturnWhId}
                placeholder="请选择退入仓库"
                options={warehouses.map((w) => ({
                  value: w.id,
                  label: `${w.code} ${w.name}`,
                }))}
              />
            </div>
            <div>
              <Label>退入库位（可选）</Label>
              <SimpleSelect
                value={newReturnLocId}
                onValueChange={setNewReturnLocId}
                placeholder="默认库位"
                options={(returnLocationsQuery.data ?? []).map((loc) => ({
                  value: loc.id,
                  label: `${loc.code} ${loc.name}`,
                }))}
              />
            </div>
            <div>
              <Label>退料物料</Label>
              <SimpleSelect
                value={newReturnMatId}
                onValueChange={setNewReturnMatId}
                placeholder="请选择物料"
                options={materials.map((m) => ({
                  value: m.id,
                  label: `${m.code} ${m.name}`,
                }))}
              />
            </div>
            <div>
              <Label>退料数量</Label>
              <Input
                type="number"
                value={newReturnQty}
                onChange={(e) => setNewReturnQty(e.target.value)}
                placeholder="输入退料数量"
              />
            </div>
            <div className="flex items-center gap-2">
              <Checkbox
                id="return-need-inspect"
                checked={newReturnNeedInspect}
                onCheckedChange={(v) => setNewReturnNeedInspect(Boolean(v))}
              />
              <Label htmlFor="return-need-inspect">需要退料检验</Label>
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateReturnOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={
                createReturnMutation.isPending ||
                !newReturnWoId ||
                !newReturnWhId ||
                !newReturnMatId ||
                Number(newReturnQty) <= 0
              }
              onClick={() => createReturnMutation.mutate()}
            >
              确认创建
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 退料检验弹窗 */}
      <Dialog
        open={Boolean(inspectTarget)}
        onOpenChange={(open) => !open && setInspectTarget(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>退料检验录入</DialogTitle>
            <DialogDescription>
              单据 {inspectTarget?.returnNo} 检验判定
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <SimpleSelect
              value={inspectPassed ? 'pass' : 'fail'}
              onValueChange={(v) => setInspectPassed(v === 'pass')}
              options={[
                { value: 'pass', label: '检验合格（允许审核入库）' },
                { value: 'fail', label: '检验不合格（拦截入库）' },
              ]}
            />
            <Textarea
              value={inspectRemark}
              onChange={(e) => setInspectRemark(e.target.value)}
              placeholder="检验说明（可选）"
            />
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setInspectTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={inspectMutation.isPending}
              onClick={() => inspectMutation.mutate()}
            >
              提交检验结果
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 执行倒扣料弹窗 */}
      <Dialog open={execBfOpen} onOpenChange={setExecBfOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>执行生产倒扣料</DialogTitle>
            <DialogDescription>
              按工单 BOM 倒扣子件（含损耗率）与 FIFO/FEFO 策略扣减库存。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <div>
              <Label>生产工单</Label>
              <SimpleSelect
                value={bfWoId}
                onValueChange={setBfWoId}
                placeholder="请选择工单"
                options={activeWos.map((w) => ({
                  value: w.id,
                  label: `${w.woNo} - ${w.materialName}`,
                }))}
              />
            </div>
            <div>
              <Label>触发方式</Label>
              <SimpleSelect
                value={bfTriggerType}
                onValueChange={(v) =>
                  setBfTriggerType(v as 'report' | 'completion')
                }
                options={[
                  { value: 'report', label: '工序报工倒扣' },
                  { value: 'completion', label: '完工入库倒扣' },
                ]}
              />
            </div>
            <div>
              <Label>产出数量</Label>
              <Input
                type="number"
                value={bfProducedQty}
                onChange={(e) => setBfProducedQty(e.target.value)}
              />
            </div>
            <div>
              <Label>指定仓库（可选）</Label>
              <SimpleSelect
                value={bfWarehouseId}
                onValueChange={setBfWarehouseId}
                placeholder="默认优先工单线边仓"
                options={warehouses.map((w) => ({
                  value: w.id,
                  label: `${w.code} ${w.name}`,
                }))}
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setExecBfOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={
                executeBackflushMutation.isPending ||
                !bfWoId ||
                Number(bfProducedQty) <= 0
              }
              onClick={() => executeBackflushMutation.mutate()}
            >
              执行倒扣
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default MesMaterialsPage;
