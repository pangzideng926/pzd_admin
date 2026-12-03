import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowUpRight,
  CheckCircle2,
  ClipboardCheck,
  FilePlus2,
  Gavel,
  Lock,
  Plus,
  RefreshCw,
  Search,
  ShieldAlert,
  TimerReset,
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
import { qmsClosedLoopApi, qmsClosedLoopMasterDataApi } from './api';
import {
  CAPA_ACTION_TYPE_OPTIONS,
  NC_DISPOSITION_OPTIONS,
  NC_SEVERITY_OPTIONS,
  NC_STAGE_OPTIONS,
  type CapaDto,
  type NcDto,
  type QmsAttachmentItem,
  type QmsCapaActionType,
  type QmsCapaStatus,
  type QmsNcDisposition,
  type QmsNcSeverity,
  type QmsNcSourceStage,
} from './types';

const NC_STATUS_META: Record<
  string,
  { label: string; variant: 'secondary' | 'warning' | 'success' | 'destructive' }
> = {
  Open: { label: '待处理', variant: 'destructive' },
  UnderReview: { label: '评审中', variant: 'warning' },
  Disposed: { label: '已处置', variant: 'secondary' },
  Closed: { label: '已关闭', variant: 'success' },
};

const SEVERITY_META: Record<
  string,
  { label: string; variant: 'destructive' | 'warning' | 'secondary' }
> = {
  critical: { label: '严重', variant: 'destructive' },
  major: { label: '一般', variant: 'warning' },
  minor: { label: '轻微', variant: 'secondary' },
};

const CAPA_STATUS_META: Record<
  QmsCapaStatus,
  { label: string; variant: 'secondary' | 'warning' | 'success' | 'destructive' }
> = {
  Open: { label: '待启动 (D1-D2)', variant: 'destructive' },
  Investigating: { label: '根因调查 (D3-D4)', variant: 'warning' },
  Actioning: { label: '措施执行 (D5)', variant: 'warning' },
  Verifying: { label: '效果验证 (D6-D8)', variant: 'secondary' },
  Closed: { label: '已闭环关闭', variant: 'success' },
};

const CAPA_STEPS: QmsCapaStatus[] = [
  'Open',
  'Investigating',
  'Actioning',
  'Verifying',
  'Closed',
];

function formatDateTime(value?: string | null): string {
  if (!value) return '-';
  const d = new Date(value);
  if (Number.isNaN(d.getTime())) return value;
  return d.toLocaleString('zh-CN', { hour12: false });
}

export function NcCapaPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canNcCreate = hasPermission('qm:nc:create');
  const canNcUpdate = hasPermission('qm:nc:update');
  const canNcDispose = hasPermission('qm:nc:dispose');
  const canNcClose = hasPermission('qm:nc:close');
  const canNcEscalate = hasPermission('qm:nc:escalate');

  const canCapaSelect =
    hasPermission('qm:capa:select') || hasPermission('qm:nc:select');
  const canCapaCreate = hasPermission('qm:capa:create');
  const canCapaUpdate = hasPermission('qm:capa:update');
  const canCapaVerify = hasPermission('qm:capa:verify');
  const canCapaClose = hasPermission('qm:capa:close');
  const canCapaScanOverdue = hasPermission('qm:capa:scan_overdue');

  const [activeTab, setActiveTab] = useState<'nc' | 'capa'>('nc');

  // ---------- NC 列表与筛选 ----------
  const [ncStageFilter, setNcStageFilter] = useState('');
  const [ncStatusFilter, setNcStatusFilter] = useState('');
  const [ncKeywordInput, setNcKeywordInput] = useState('');
  const [ncAppliedKeyword, setNcAppliedKeyword] = useState('');
  const [ncPage, setNcPage] = useState(1);

  const ncQuery = useQuery({
    queryKey: [
      'qms-nc-page',
      ncStageFilter,
      ncStatusFilter,
      ncAppliedKeyword,
      ncPage,
    ],
    queryFn: () =>
      qmsClosedLoopApi.getNcPage({
        page: ncPage,
        pageSize: 15,
        ...(ncStageFilter ? { sourceStage: ncStageFilter } : {}),
        ...(ncStatusFilter ? { status: ncStatusFilter } : {}),
        ...(ncAppliedKeyword ? { keyword: ncAppliedKeyword } : {}),
      }),
  });

  // ---------- 主数据下拉 ----------
  const materialsQuery = useQuery({
    queryKey: ['qms-cl-materials'],
    queryFn: () => qmsClosedLoopMasterDataApi.listMaterials(),
  });
  const partnersQuery = useQuery({
    queryKey: ['qms-cl-partners'],
    queryFn: () => qmsClosedLoopMasterDataApi.listPartners(),
  });
  const warehousesQuery = useQuery({
    queryKey: ['qms-cl-warehouses'],
    queryFn: () => qmsClosedLoopMasterDataApi.listWarehouses(),
  });
  const locationsQuery = useQuery({
    queryKey: ['qms-cl-locations'],
    queryFn: () => qmsClosedLoopMasterDataApi.listLocations(),
  });
  const usersQuery = useQuery({
    queryKey: ['qms-cl-users'],
    queryFn: () => qmsClosedLoopMasterDataApi.listUsers(),
  });

  // ---------- 新建 NC 弹窗 ----------
  const [createNcOpen, setCreateNcOpen] = useState(false);
  const [ncForm, setNcForm] = useState({
    sourceStage: 'CustomerComplaint' as QmsNcSourceStage,
    severity: 'major' as QmsNcSeverity,
    materialId: '',
    partnerId: '',
    lotNo: '',
    warehouseId: '',
    locationId: '',
    defectQty: '1',
    defectCode: '',
    defectName: '',
    description: '',
    createInventoryFreeze: false,
  });

  const filteredLocations = useMemo(() => {
    const all = locationsQuery.data ?? [];
    if (!ncForm.warehouseId) return all;
    return all.filter((l) => l.warehouseId === ncForm.warehouseId);
  }, [locationsQuery.data, ncForm.warehouseId]);

  const createNcMutation = useMutation({
    mutationFn: () =>
      qmsClosedLoopApi.createNc({
        sourceStage: ncForm.sourceStage,
        severity: ncForm.severity,
        materialId: ncForm.materialId.trim(),
        partnerId: ncForm.partnerId || null,
        lotNo: ncForm.lotNo.trim() || null,
        warehouseId: ncForm.warehouseId || null,
        locationId: ncForm.locationId || null,
        defectQty: Number(ncForm.defectQty) || 0,
        defectCode: ncForm.defectCode.trim() || null,
        defectName: ncForm.defectName.trim() || null,
        description: ncForm.description.trim() || null,
        createInventoryFreeze: ncForm.createInventoryFreeze,
      }),
    onSuccess: (created) => {
      toast.success(`已创建质量异常单 ${created.ncNo}`);
      setCreateNcOpen(false);
      void queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建质量异常单失败');
    },
  });

  // ---------- 从来源生成 NC 弹窗 ----------
  const [fromSourceOpen, setFromSourceOpen] = useState(false);
  const [fromSourceForm, setFromSourceForm] = useState<{
    sourceDocPage: 'qm_nonconforming_review' | 'pur_iqc' | 'inv_lock';
    sourceId: string;
    severity: QmsNcSeverity;
    defectCode: string;
    defectName: string;
    createInventoryFreeze: boolean;
  }>({
    sourceDocPage: 'qm_nonconforming_review',
    sourceId: '',
    severity: 'major',
    defectCode: '',
    defectName: '',
    createInventoryFreeze: false,
  });

  const fromSourceMutation = useMutation({
    mutationFn: () => {
      const id = fromSourceForm.sourceId.trim();
      return qmsClosedLoopApi.createNcFromSource({
        sourceDocPage: fromSourceForm.sourceDocPage,
        ...(fromSourceForm.sourceDocPage === 'qm_nonconforming_review'
          ? { reviewId: id }
          : fromSourceForm.sourceDocPage === 'inv_lock'
            ? { freezeLockId: id }
            : { sourceDocId: id }),
        severity: fromSourceForm.severity,
        defectCode: fromSourceForm.defectCode.trim() || undefined,
        defectName: fromSourceForm.defectName.trim() || undefined,
        createInventoryFreeze: fromSourceForm.createInventoryFreeze,
      });
    },
    onSuccess: (created) => {
      toast.success(`已从来源生成 NC ${created.ncNo}`);
      setFromSourceOpen(false);
      void queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '生成质量异常单失败');
    },
  });

  // ---------- NC 处置/关闭/冻结/升级 ----------
  const [disposeTarget, setDisposeTarget] = useState<NcDto | null>(null);
  const [disposition, setDisposition] = useState<QmsNcDisposition>('rework');
  const [disposeReason, setDisposeReason] = useState('');

  const disposeNcMutation = useMutation({
    mutationFn: () => {
      if (!disposeTarget) throw new Error('未选择异常单');
      return qmsClosedLoopApi.disposeNc(disposeTarget.id, {
        disposition,
        reason: disposeReason.trim() || undefined,
      });
    },
    onSuccess: (updated) => {
      toast.success(`NC ${updated.ncNo} 已处置`);
      setDisposeTarget(null);
      setDisposeReason('');
      void queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '处置失败');
    },
  });

  const closeNcMutation = useMutation({
    mutationFn: (id: string) => qmsClosedLoopApi.closeNc(id, '已确认闭环'),
    onSuccess: (updated) => {
      toast.success(`NC ${updated.ncNo} 已关闭`);
      void queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '关闭失败');
    },
  });

  const freezeNcMutation = useMutation({
    mutationFn: (id: string) => qmsClosedLoopApi.freezeNcInventory(id),
    onSuccess: (updated) => {
      toast.success(`NC ${updated.ncNo} 已创建库存冻结 #${updated.freezeLockId}`);
      void queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建库存冻结失败');
    },
  });

  const escalateMutation = useMutation({
    mutationFn: (nc: NcDto) =>
      qmsClosedLoopApi.escalateNcToCapa(nc.id, {
        title: `[NC升级] ${nc.ncNo} ${nc.defectName || nc.sourceStage}`,
        containmentAction: '隔离异常批次库存并通知相关工序核查',
      }),
    onSuccess: async (capa) => {
      toast.success(`已升级发起 CAPA ${capa.capaNo}`);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['qms-nc-page'] }),
        queryClient.invalidateQueries({ queryKey: ['qms-capa-page'] }),
      ]);
      setActiveTab('capa');
      openCapaDetail(capa);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '升级 CAPA 失败');
    },
  });

  // ---------- CAPA / 8D ----------
  const [capaStatusFilter, setCapaStatusFilter] = useState('');
  const [capaOverdueOnly, setCapaOverdueOnly] = useState(false);
  const [capaKeywordInput, setCapaKeywordInput] = useState('');
  const [capaAppliedKeyword, setCapaAppliedKeyword] = useState('');
  const [capaPage, setCapaPage] = useState(1);

  const capaQuery = useQuery({
    queryKey: [
      'qms-capa-page',
      capaStatusFilter,
      capaOverdueOnly,
      capaAppliedKeyword,
      capaPage,
    ],
    queryFn: () =>
      qmsClosedLoopApi.getCapaPage({
        page: capaPage,
        pageSize: 15,
        ...(capaStatusFilter ? { status: capaStatusFilter } : {}),
        ...(capaOverdueOnly ? { overdueOnly: true } : {}),
        ...(capaAppliedKeyword ? { keyword: capaAppliedKeyword } : {}),
      }),
    enabled: canCapaSelect,
  });

  const [createCapaOpen, setCreateCapaOpen] = useState(false);
  const [newCapaForm, setNewCapaForm] = useState({
    title: '',
    problemDesc: '',
    containmentAction: '',
    ownerUserId: '',
    dueDate: '',
  });

  const createCapaMutation = useMutation({
    mutationFn: () =>
      qmsClosedLoopApi.createCapa({
        title: newCapaForm.title.trim(),
        problemDesc: newCapaForm.problemDesc.trim() || null,
        containmentAction: newCapaForm.containmentAction.trim() || null,
        ownerUserId: newCapaForm.ownerUserId || null,
        dueDate: newCapaForm.dueDate
          ? new Date(newCapaForm.dueDate).toISOString()
          : null,
      }),
    onSuccess: (created) => {
      toast.success(`已创建 CAPA ${created.capaNo}`);
      setCreateCapaOpen(false);
      setNewCapaForm({
        title: '',
        problemDesc: '',
        containmentAction: '',
        ownerUserId: '',
        dueDate: '',
      });
      void queryClient.invalidateQueries({ queryKey: ['qms-capa-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建 CAPA 失败');
    },
  });

  const scanOverdueMutation = useMutation({
    mutationFn: () => qmsClosedLoopApi.scanCapaOverdue(),
    onSuccess: (res) => {
      toast.success(
        `扫描完成：升级 CAPA ${res.escalatedCapaCount} 条、措施 ${res.escalatedActionCount} 条，新建预警任务 ${res.createdWarningTaskCount} 条`,
      );
      void queryClient.invalidateQueries({ queryKey: ['qms-capa-page'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '扫描超期失败');
    },
  });

  // ---------- CAPA 8D 详情弹窗 ----------
  const [activeCapa, setActiveCapa] = useState<CapaDto | null>(null);
  const [capa8dForm, setCapa8dForm] = useState({
    problemDesc: '',
    containmentAction: '',
    rootCause: '',
    correctivePlan: '',
    preventivePlan: '',
    verificationResult: '',
    attachments: [] as QmsAttachmentItem[],
  });
  const [attName, setAttName] = useState('');
  const [attUrl, setAttUrl] = useState('');
  const [newActionForm, setNewActionForm] = useState({
    actionType: 'corrective' as QmsCapaActionType,
    description: '',
    assigneeUserId: '',
    dueDate: '',
  });

  const openCapaDetail = (capa: CapaDto) => {
    setActiveCapa(capa);
    setCapa8dForm({
      problemDesc: capa.problemDesc ?? '',
      containmentAction: capa.containmentAction ?? '',
      rootCause: capa.rootCause ?? '',
      correctivePlan: capa.correctivePlan ?? '',
      preventivePlan: capa.preventivePlan ?? '',
      verificationResult: capa.verificationResult ?? '',
      attachments: capa.attachments ?? [],
    });
  };

  const refreshActiveCapa = async (updated: CapaDto) => {
    setActiveCapa(updated);
    openCapaDetail(updated);
    await queryClient.invalidateQueries({ queryKey: ['qms-capa-page'] });
  };

  const saveCapaMutation = useMutation({
    mutationFn: () => {
      if (!activeCapa) throw new Error('未选中 CAPA');
      return qmsClosedLoopApi.updateCapa(activeCapa.id, capa8dForm);
    },
    onSuccess: async (updated) => {
      toast.success('8D 内容已保存');
      await refreshActiveCapa(updated);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存失败');
    },
  });

  const advanceCapaMutation = useMutation({
    mutationFn: async (target: QmsCapaStatus) => {
      if (!activeCapa) throw new Error('未选中 CAPA');
      switch (target) {
        case 'Investigating':
          return qmsClosedLoopApi.startCapaInvestigation(
            activeCapa.id,
            capa8dForm,
          );
        case 'Actioning':
          return qmsClosedLoopApi.startCapaActioning(activeCapa.id, capa8dForm);
        case 'Verifying':
          return qmsClosedLoopApi.submitCapaVerification(
            activeCapa.id,
            capa8dForm,
          );
        case 'Closed':
          return qmsClosedLoopApi.closeCapa(activeCapa.id, capa8dForm);
        default:
          throw new Error('无效的目标状态');
      }
    },
    onSuccess: async (updated) => {
      toast.success(`CAPA ${updated.capaNo} 已流转至 ${updated.status}`);
      await refreshActiveCapa(updated);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '状态流转失败');
    },
  });

  const addActionMutation = useMutation({
    mutationFn: async () => {
      if (!activeCapa) throw new Error('未选中 CAPA');
      await qmsClosedLoopApi.addCapaAction(activeCapa.id, {
        actionType: newActionForm.actionType,
        description: newActionForm.description.trim(),
        assigneeUserId: newActionForm.assigneeUserId || null,
        dueDate: newActionForm.dueDate
          ? new Date(newActionForm.dueDate).toISOString()
          : null,
      });
      return qmsClosedLoopApi.getCapaById(activeCapa.id);
    },
    onSuccess: async (updated) => {
      toast.success('已添加措施并同步写入任务中心');
      setNewActionForm({
        actionType: 'corrective',
        description: '',
        assigneeUserId: '',
        dueDate: '',
      });
      await refreshActiveCapa(updated);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '新增措施失败');
    },
  });

  const completeActionMutation = useMutation({
    mutationFn: async (actionId: string) => {
      if (!activeCapa) throw new Error('未选中 CAPA');
      await qmsClosedLoopApi.completeCapaAction(activeCapa.id, actionId, {
        note: '已完成执行',
      });
      return qmsClosedLoopApi.getCapaById(activeCapa.id);
    },
    onSuccess: async (updated) => {
      toast.success('措施已完成');
      await refreshActiveCapa(updated);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '完成措施失败');
    },
  });

  const verifyActionMutation = useMutation({
    mutationFn: async (actionId: string) => {
      if (!activeCapa) throw new Error('未选中 CAPA');
      await qmsClosedLoopApi.verifyCapaAction(activeCapa.id, actionId, {
        note: '已验证有效',
      });
      return qmsClosedLoopApi.getCapaById(activeCapa.id);
    },
    onSuccess: async (updated) => {
      toast.success('措施已验证');
      await refreshActiveCapa(updated);
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '验证措施失败');
    },
  });

  const ncItems = ncQuery.data?.items ?? [];
  const capaItems = capaQuery.data?.items ?? [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="质量异常单 (NC) 与 CAPA / 8D 闭环"
        subtitle="支持检验不合格/库存冻结自动生成或手工登记 NC，联动质量冻结与处置关闭，并严格按 8D 状态机闭环与超期任务升级。"
        actions={
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => {
              void ncQuery.refetch();
              if (canCapaSelect) void capaQuery.refetch();
            }}
          >
            <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
            刷新
          </Button>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(v) => setActiveTab(v as 'nc' | 'capa')}
      >
        <TabsList>
          <TabsTrigger value="nc" className="gap-1.5">
            <ShieldAlert className="h-4 w-4" />
            质量异常单 (NC)
          </TabsTrigger>
          <TabsTrigger value="capa" className="gap-1.5">
            <ClipboardCheck className="h-4 w-4" />
            CAPA / 8D 闭环
          </TabsTrigger>
        </TabsList>

        {/* ==================== Tab 1: NC ==================== */}
        <TabsContent value="nc" className="mt-4 space-y-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-col gap-3 lg:flex-row lg:items-center lg:justify-between">
                <div className="flex flex-wrap items-center gap-2">
                  <div className="w-40">
                    <SimpleSelect
                      aria-label="来源阶段筛选"
                      value={ncStageFilter}
                      onValueChange={(v) => {
                        setNcStageFilter(v);
                        setNcPage(1);
                      }}
                      placeholder="全部阶段"
                      options={[
                        { value: '', label: '全部阶段' },
                        ...NC_STAGE_OPTIONS,
                      ]}
                    />
                  </div>
                  <div className="w-36">
                    <SimpleSelect
                      aria-label="异常状态筛选"
                      value={ncStatusFilter}
                      onValueChange={(v) => {
                        setNcStatusFilter(v);
                        setNcPage(1);
                      }}
                      placeholder="全部状态"
                      options={[
                        { value: '', label: '全部状态' },
                        { value: 'Open', label: '待处理' },
                        { value: 'UnderReview', label: '评审中' },
                        { value: 'Disposed', label: '已处置' },
                        { value: 'Closed', label: '已关闭' },
                      ]}
                    />
                  </div>
                  <div className="relative w-56">
                    <Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-muted-foreground" />
                    <Input
                      aria-label="搜索NC单号或物料"
                      placeholder="NC单号/批次/物料/不良..."
                      className="pl-8"
                      value={ncKeywordInput}
                      onChange={(e) => setNcKeywordInput(e.target.value)}
                      onKeyDown={(e) => {
                        if (e.key === 'Enter') {
                          setNcAppliedKeyword(ncKeywordInput.trim());
                          setNcPage(1);
                        }
                      }}
                    />
                  </div>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    onClick={() => {
                      setNcAppliedKeyword(ncKeywordInput.trim());
                      setNcPage(1);
                    }}
                  >
                    查询
                  </Button>
                </div>

                {canNcCreate ? (
                  <div className="flex flex-wrap items-center gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      onClick={() => setFromSourceOpen(true)}
                    >
                      <FilePlus2 className="mr-1.5 h-3.5 w-3.5" />
                      从检验/冻结生成
                    </Button>
                    <Button
                      type="button"
                      size="sm"
                      onClick={() => setCreateNcOpen(true)}
                    >
                      <Plus className="mr-1.5 h-3.5 w-3.5" />
                      新建异常单
                    </Button>
                  </div>
                ) : null}
              </div>
            </CardHeader>
            <CardContent>
              <div className="rounded-md border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>异常单号 / 来源</TableHead>
                      <TableHead>严重度</TableHead>
                      <TableHead>物料 / 批次</TableHead>
                      <TableHead>供应商</TableHead>
                      <TableHead className="text-right">不良数量</TableHead>
                      <TableHead>冻结 / CAPA</TableHead>
                      <TableHead>状态 / 处置</TableHead>
                      <TableHead className="text-right">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {ncItems.length === 0 ? (
                      <TableRow>
                        <TableCell
                          colSpan={8}
                          className="h-24 text-center text-muted-foreground"
                        >
                          暂无质量异常单记录
                        </TableCell>
                      </TableRow>
                    ) : (
                      ncItems.map((row) => {
                        const statusMeta = NC_STATUS_META[row.status] ?? {
                          label: row.status,
                          variant: 'secondary' as const,
                        };
                        const sevMeta = SEVERITY_META[row.severity] ?? {
                          label: row.severity,
                          variant: 'secondary' as const,
                        };
                        return (
                          <TableRow key={row.id}>
                            <TableCell>
                              <div className="font-medium">{row.ncNo}</div>
                              <div className="text-xs text-muted-foreground">
                                {row.sourceStage}
                                {row.sourceDocNo ? ` · ${row.sourceDocNo}` : ''}
                              </div>
                            </TableCell>
                            <TableCell>
                              <Badge variant={sevMeta.variant}>
                                {sevMeta.label}
                              </Badge>
                            </TableCell>
                            <TableCell>
                              <div className="font-medium">
                                {row.materialName || row.materialCode || row.materialId}
                              </div>
                              <div className="text-xs text-muted-foreground">
                                批次: {row.lotNo || '-'}
                                {row.defectName ? ` · ${row.defectName}` : ''}
                              </div>
                            </TableCell>
                            <TableCell>{row.partnerName || '-'}</TableCell>
                            <TableCell className="text-right tabular-nums font-medium">
                              {row.defectQty}
                            </TableCell>
                            <TableCell>
                              <div className="flex flex-wrap gap-1">
                                {row.freezeLockId ? (
                                  <Badge variant="warning" className="gap-1">
                                    <Lock className="h-3 w-3" />
                                    冻结 #{row.freezeLockId}
                                  </Badge>
                                ) : null}
                                {row.capaNo ? (
                                  <Badge variant="secondary">
                                    {row.capaNo}
                                  </Badge>
                                ) : null}
                                {!row.freezeLockId && !row.capaNo ? (
                                  <span className="text-xs text-muted-foreground">
                                    -
                                  </span>
                                ) : null}
                              </div>
                            </TableCell>
                            <TableCell>
                              <Badge variant={statusMeta.variant}>
                                {statusMeta.label}
                              </Badge>
                              {row.disposition ? (
                                <div className="mt-0.5 text-xs text-muted-foreground">
                                  处置: {row.disposition}
                                </div>
                              ) : null}
                            </TableCell>
                            <TableCell className="text-right">
                              <div className="flex justify-end gap-1">
                                {canNcUpdate &&
                                !row.freezeLockId &&
                                row.warehouseId &&
                                row.locationId &&
                                row.status !== 'Closed' ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    variant="outline"
                                    onClick={() => freezeNcMutation.mutate(row.id)}
                                  >
                                    冻结库存
                                  </Button>
                                ) : null}
                                {canNcEscalate && !row.capaId ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    variant="outline"
                                    onClick={() => escalateMutation.mutate(row)}
                                  >
                                    <ArrowUpRight className="mr-1 h-3.5 w-3.5" />
                                    升级CAPA
                                  </Button>
                                ) : null}
                                {canNcDispose &&
                                (row.status === 'Open' ||
                                  row.status === 'UnderReview') ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    variant="secondary"
                                    onClick={() => {
                                      setDisposeTarget(row);
                                      setDisposition('rework');
                                      setDisposeReason('');
                                    }}
                                  >
                                    <Gavel className="mr-1 h-3.5 w-3.5" />
                                    处置
                                  </Button>
                                ) : null}
                                {canNcClose && row.status === 'Disposed' ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    onClick={() => closeNcMutation.mutate(row.id)}
                                  >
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
              </div>
            </CardContent>
          </Card>
        </TabsContent>

        {/* ==================== Tab 2: CAPA / 8D ==================== */}
        <TabsContent value="capa" className="mt-4 space-y-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-col gap-3 lg:flex-row lg:items-center lg:justify-between">
                <div className="flex flex-wrap items-center gap-2">
                  <div className="w-40">
                    <SimpleSelect
                      aria-label="CAPA状态筛选"
                      value={capaStatusFilter}
                      onValueChange={(v) => {
                        setCapaStatusFilter(v);
                        setCapaPage(1);
                      }}
                      placeholder="全部状态"
                      options={[
                        { value: '', label: '全部状态' },
                        { value: 'Open', label: '待启动' },
                        { value: 'Investigating', label: '根因调查' },
                        { value: 'Actioning', label: '措施执行' },
                        { value: 'Verifying', label: '效果验证' },
                        { value: 'Closed', label: '已关闭' },
                      ]}
                    />
                  </div>
                  <Button
                    type="button"
                    variant={capaOverdueOnly ? 'destructive' : 'outline'}
                    size="sm"
                    onClick={() => {
                      setCapaOverdueOnly((v) => !v);
                      setCapaPage(1);
                    }}
                  >
                    仅看超期
                  </Button>
                  <div className="relative w-52">
                    <Search className="pointer-events-none absolute left-2.5 top-2.5 h-4 w-4 text-muted-foreground" />
                    <Input
                      aria-label="搜索CAPA单号或标题"
                      placeholder="CAPA单号/标题/根因..."
                      className="pl-8"
                      value={capaKeywordInput}
                      onChange={(e) => setCapaKeywordInput(e.target.value)}
                    />
                  </div>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    onClick={() => {
                      setCapaAppliedKeyword(capaKeywordInput.trim());
                      setCapaPage(1);
                    }}
                  >
                    查询
                  </Button>
                </div>

                <div className="flex flex-wrap items-center gap-2">
                  {canCapaScanOverdue ? (
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      disabled={scanOverdueMutation.isPending}
                      onClick={() => scanOverdueMutation.mutate()}
                    >
                      <TimerReset className="mr-1.5 h-3.5 w-3.5" />
                      扫描超期升级
                    </Button>
                  ) : null}
                  {canCapaCreate ? (
                    <Button
                      type="button"
                      size="sm"
                      onClick={() => setCreateCapaOpen(true)}
                    >
                      <Plus className="mr-1.5 h-3.5 w-3.5" />
                      新建 CAPA
                    </Button>
                  ) : null}
                </div>
              </div>
            </CardHeader>
            <CardContent>
              <div className="rounded-md border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>CAPA 单号 / 标题</TableHead>
                      <TableHead>关联 NC</TableHead>
                      <TableHead>状态</TableHead>
                      <TableHead>负责人 / 截止日期</TableHead>
                      <TableHead>超期升级</TableHead>
                      <TableHead>措施完成度</TableHead>
                      <TableHead className="text-right">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {capaItems.length === 0 ? (
                      <TableRow>
                        <TableCell
                          colSpan={7}
                          className="h-24 text-center text-muted-foreground"
                        >
                          暂无 CAPA / 8D 记录
                        </TableCell>
                      </TableRow>
                    ) : (
                      capaItems.map((c) => {
                        const meta = CAPA_STATUS_META[c.status] ?? {
                          label: c.status,
                          variant: 'secondary' as const,
                        };
                        const doneCount = c.actions.filter(
                          (a) => a.status === 'Done' || a.status === 'Verified',
                        ).length;
                        return (
                          <TableRow key={c.id}>
                            <TableCell>
                              <div className="font-medium">{c.capaNo}</div>
                              <div className="text-xs text-muted-foreground">
                                {c.title}
                              </div>
                            </TableCell>
                            <TableCell>{c.ncNo || '-'}</TableCell>
                            <TableCell>
                              <Badge variant={meta.variant}>{meta.label}</Badge>
                            </TableCell>
                            <TableCell>
                              <div>{c.ownerUserName || '-'}</div>
                              <div className="text-xs text-muted-foreground">
                                截止: {formatDateTime(c.dueDate)}
                              </div>
                            </TableCell>
                            <TableCell>
                              {c.escalated ? (
                                <Badge variant="destructive" className="gap-1">
                                  <AlertTriangle className="h-3 w-3" />
                                  已超期升级
                                </Badge>
                              ) : (
                                <span className="text-xs text-muted-foreground">
                                  正常
                                </span>
                              )}
                            </TableCell>
                            <TableCell className="tabular-nums">
                              {doneCount} / {c.actions.length}
                            </TableCell>
                            <TableCell className="text-right">
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                onClick={() => openCapaDetail(c)}
                              >
                                8D 工作台
                              </Button>
                            </TableCell>
                          </TableRow>
                        );
                      })
                    )}
                  </TableBody>
                </Table>
              </div>
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>

      {/* ==================== 新建 NC 弹窗 ==================== */}
      <Dialog open={createNcOpen} onOpenChange={setCreateNcOpen}>
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>新建质量异常单 (NC)</DialogTitle>
            <DialogDescription>
              登记制程、来料、出货或客诉异常，支持同步锁定对应批次库存。
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-3 sm:grid-cols-2">
            <div className="space-y-1.5">
              <Label htmlFor="nc-stage">来源阶段</Label>
              <SimpleSelect
                id="nc-stage"
                aria-label="来源阶段"
                value={ncForm.sourceStage}
                onValueChange={(v) =>
                  setNcForm((f) => ({
                    ...f,
                    sourceStage: v as QmsNcSourceStage,
                  }))
                }
                options={NC_STAGE_OPTIONS}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-severity">严重等级</Label>
              <SimpleSelect
                id="nc-severity"
                aria-label="严重等级"
                value={ncForm.severity}
                onValueChange={(v) =>
                  setNcForm((f) => ({ ...f, severity: v as QmsNcSeverity }))
                }
                options={NC_SEVERITY_OPTIONS}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-material">物料</Label>
              {(materialsQuery.data ?? []).length > 0 ? (
                <SimpleSelect
                  id="nc-material"
                  aria-label="物料"
                  value={ncForm.materialId}
                  onValueChange={(v) =>
                    setNcForm((f) => ({ ...f, materialId: v }))
                  }
                  placeholder="请选择物料"
                  options={(materialsQuery.data ?? []).map((m) => ({
                    value: m.id,
                    label: `${m.code} · ${m.name}`,
                  }))}
                />
              ) : (
                <Input
                  id="nc-material"
                  aria-label="物料 ID"
                  placeholder="输入物料 ID"
                  value={ncForm.materialId}
                  onChange={(e) =>
                    setNcForm((f) => ({ ...f, materialId: e.target.value }))
                  }
                />
              )}
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-partner">往来单位（选填）</Label>
              <SimpleSelect
                id="nc-partner"
                aria-label="往来单位"
                value={ncForm.partnerId}
                onValueChange={(v) =>
                  setNcForm((f) => ({ ...f, partnerId: v }))
                }
                placeholder="不指定"
                options={[
                  { value: '', label: '不指定' },
                  ...(partnersQuery.data ?? []).map((p) => ({
                    value: p.id,
                    label: `${p.code} · ${p.name}`,
                  })),
                ]}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-qty">不良数量</Label>
              <Input
                id="nc-qty"
                type="number"
                min={0.0001}
                value={ncForm.defectQty}
                onChange={(e) =>
                  setNcForm((f) => ({ ...f, defectQty: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-lot">批次号（选填）</Label>
              <Input
                id="nc-lot"
                value={ncForm.lotNo}
                onChange={(e) =>
                  setNcForm((f) => ({ ...f, lotNo: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-wh">仓库（冻结必填）</Label>
              <SimpleSelect
                id="nc-wh"
                aria-label="仓库"
                value={ncForm.warehouseId}
                onValueChange={(v) =>
                  setNcForm((f) => ({ ...f, warehouseId: v, locationId: '' }))
                }
                placeholder="不指定"
                options={[
                  { value: '', label: '不指定' },
                  ...(warehousesQuery.data ?? []).map((w) => ({
                    value: w.id,
                    label: `${w.code} · ${w.name}`,
                  })),
                ]}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-loc">库位（冻结必填）</Label>
              <SimpleSelect
                id="nc-loc"
                aria-label="库位"
                value={ncForm.locationId}
                onValueChange={(v) =>
                  setNcForm((f) => ({ ...f, locationId: v }))
                }
                placeholder="不指定"
                options={[
                  { value: '', label: '不指定' },
                  ...filteredLocations.map((l) => ({
                    value: l.id,
                    label: `${l.code} · ${l.name}`,
                  })),
                ]}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-defect-code">不良代码</Label>
              <Input
                id="nc-defect-code"
                value={ncForm.defectCode}
                onChange={(e) =>
                  setNcForm((f) => ({ ...f, defectCode: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-defect-name">不良名称</Label>
              <Input
                id="nc-defect-name"
                value={ncForm.defectName}
                onChange={(e) =>
                  setNcForm((f) => ({ ...f, defectName: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5 sm:col-span-2">
              <Label htmlFor="nc-desc">异常现象描述</Label>
              <Textarea
                id="nc-desc"
                rows={2}
                value={ncForm.description}
                onChange={(e) =>
                  setNcForm((f) => ({ ...f, description: e.target.value }))
                }
              />
            </div>
            <label className="flex items-center gap-2 text-sm sm:col-span-2">
              <input
                type="checkbox"
                checked={ncForm.createInventoryFreeze}
                onChange={(e) =>
                  setNcForm((f) => ({
                    ...f,
                    createInventoryFreeze: e.target.checked,
                  }))
                }
              />
              同步创建库存质量冻结（InvLock · qc_unqualified）
            </label>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateNcOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={createNcMutation.isPending || !ncForm.materialId.trim()}
              onClick={() => createNcMutation.mutate()}
            >
              提交异常单
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* ==================== 从来源生成 NC 弹窗 ==================== */}
      <Dialog open={fromSourceOpen} onOpenChange={setFromSourceOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>从检验或冻结记录自动生成 NC</DialogTitle>
          </DialogHeader>
          <div className="space-y-3">
            <div className="space-y-1.5">
              <Label htmlFor="src-page">来源单据类型</Label>
              <SimpleSelect
                id="src-page"
                aria-label="来源单据类型"
                value={fromSourceForm.sourceDocPage}
                onValueChange={(v) =>
                  setFromSourceForm((f) => ({
                    ...f,
                    sourceDocPage: v as
                      | 'qm_nonconforming_review'
                      | 'pur_iqc'
                      | 'inv_lock',
                  }))
                }
                options={[
                  {
                    value: 'qm_nonconforming_review',
                    label: '不合格品评审单 (MRB)',
                  },
                  { value: 'pur_iqc', label: '来料检验单 (IQC)' },
                  { value: 'inv_lock', label: '库存冻结记录 (InvLock)' },
                ]}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="src-id">来源记录 ID</Label>
              <Input
                id="src-id"
                value={fromSourceForm.sourceId}
                onChange={(e) =>
                  setFromSourceForm((f) => ({ ...f, sourceId: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="src-defect">不良名称（选填）</Label>
              <Input
                id="src-defect"
                value={fromSourceForm.defectName}
                onChange={(e) =>
                  setFromSourceForm((f) => ({
                    ...f,
                    defectName: e.target.value,
                  }))
                }
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setFromSourceOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={
                fromSourceMutation.isPending || !fromSourceForm.sourceId.trim()
              }
              onClick={() => fromSourceMutation.mutate()}
            >
              自动生成 NC
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* ==================== NC 处置弹窗 ==================== */}
      <Dialog
        open={Boolean(disposeTarget)}
        onOpenChange={(open) => {
          if (!open) setDisposeTarget(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>处置质量异常单 {disposeTarget?.ncNo}</DialogTitle>
          </DialogHeader>
          <div className="space-y-3">
            <div className="space-y-1.5">
              <Label htmlFor="nc-disp">处置方式</Label>
              <SimpleSelect
                id="nc-disp"
                aria-label="处置方式"
                value={disposition}
                onValueChange={(v) => setDisposition(v as QmsNcDisposition)}
                options={NC_DISPOSITION_OPTIONS}
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="nc-disp-reason">处置意见与依据</Label>
              <Textarea
                id="nc-disp-reason"
                rows={3}
                value={disposeReason}
                onChange={(e) => setDisposeReason(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setDisposeTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={disposeNcMutation.isPending}
              onClick={() => disposeNcMutation.mutate()}
            >
              确认处置
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* ==================== 新建 CAPA 弹窗 ==================== */}
      <Dialog open={createCapaOpen} onOpenChange={setCreateCapaOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>新建 CAPA / 8D 改善单</DialogTitle>
          </DialogHeader>
          <div className="space-y-3">
            <div className="space-y-1.5">
              <Label htmlFor="new-capa-title">改善标题</Label>
              <Input
                id="new-capa-title"
                value={newCapaForm.title}
                onChange={(e) =>
                  setNewCapaForm((f) => ({ ...f, title: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="new-capa-desc">D2 问题描述</Label>
              <Textarea
                id="new-capa-desc"
                rows={2}
                value={newCapaForm.problemDesc}
                onChange={(e) =>
                  setNewCapaForm((f) => ({ ...f, problemDesc: e.target.value }))
                }
              />
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="new-capa-owner">负责人</Label>
                <SimpleSelect
                  id="new-capa-owner"
                  aria-label="CAPA负责人"
                  value={newCapaForm.ownerUserId}
                  onValueChange={(v) =>
                    setNewCapaForm((f) => ({ ...f, ownerUserId: v }))
                  }
                  placeholder="默认当前用户"
                  options={[
                    { value: '', label: '默认当前用户' },
                    ...(usersQuery.data ?? []).map((u) => ({
                      value: u.id,
                      label: u.name || u.account,
                    })),
                  ]}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="new-capa-due">要求闭环日期</Label>
                <Input
                  id="new-capa-due"
                  type="date"
                  value={newCapaForm.dueDate}
                  onChange={(e) =>
                    setNewCapaForm((f) => ({ ...f, dueDate: e.target.value }))
                  }
                />
              </div>
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setCreateCapaOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={createCapaMutation.isPending || !newCapaForm.title.trim()}
              onClick={() => createCapaMutation.mutate()}
            >
              创建 CAPA
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* ==================== CAPA 8D 工作台弹窗 ==================== */}
      <Dialog
        open={Boolean(activeCapa)}
        onOpenChange={(open) => {
          if (!open) setActiveCapa(null);
        }}
      >
        <DialogContent className="max-h-[90vh] max-w-4xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2">
              <span>CAPA / 8D 闭环：{activeCapa?.capaNo}</span>
              {activeCapa ? (
                <Badge
                  variant={
                    CAPA_STATUS_META[activeCapa.status]?.variant ?? 'secondary'
                  }
                >
                  {CAPA_STATUS_META[activeCapa.status]?.label ?? activeCapa.status}
                </Badge>
              ) : null}
              {activeCapa?.escalated ? (
                <Badge variant="destructive">已超期升级</Badge>
              ) : null}
            </DialogTitle>
            <DialogDescription>{activeCapa?.title}</DialogDescription>
          </DialogHeader>

          {activeCapa ? (
            <div className="space-y-4">
              {/* 8D 阶段进度条 */}
              <div className="flex flex-wrap items-center gap-2 rounded-lg border bg-muted/30 p-3">
                {CAPA_STEPS.map((st, idx) => {
                  const isCurrent = activeCapa.status === st;
                  const passed =
                    CAPA_STEPS.indexOf(activeCapa.status) > idx ||
                    activeCapa.status === 'Closed';
                  return (
                    <div key={st} className="flex items-center gap-1.5 text-xs">
                      <Badge
                        variant={
                          isCurrent
                            ? 'default'
                            : passed
                              ? 'success'
                              : 'secondary'
                        }
                      >
                        {st}
                      </Badge>
                      {idx < CAPA_STEPS.length - 1 ? (
                        <span className="text-muted-foreground">→</span>
                      ) : null}
                    </div>
                  );
                })}
              </div>

              {activeCapa.status === 'Verifying' ? (
                <Alert>
                  <CheckCircle2 className="h-4 w-4" />
                  <AlertTitle>闭环关闭前校验要求</AlertTitle>
                  <AlertDescription>
                    关闭前必须填写根本原因（D4）、纠正措施（D5）、预防措施（D7）及验证结论（D6/D8），且所有措施明细须完成或验证。
                  </AlertDescription>
                </Alert>
              ) : null}

              <div className="grid gap-3 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="d2-problem">D2 问题描述</Label>
                  <Textarea
                    id="d2-problem"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.problemDesc}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        problemDesc: e.target.value,
                      }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="d3-containment">D3 围堵措施</Label>
                  <Textarea
                    id="d3-containment"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.containmentAction}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        containmentAction: e.target.value,
                      }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="d4-root">D4 根本原因</Label>
                  <Textarea
                    id="d4-root"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.rootCause}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        rootCause: e.target.value,
                      }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="d5-corrective">D5 纠正措施方案</Label>
                  <Textarea
                    id="d5-corrective"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.correctivePlan}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        correctivePlan: e.target.value,
                      }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="d7-preventive">D7 预防措施方案</Label>
                  <Textarea
                    id="d7-preventive"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.preventivePlan}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        preventivePlan: e.target.value,
                      }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="d8-verify">D6/D8 验证结论</Label>
                  <Textarea
                    id="d8-verify"
                    rows={2}
                    disabled={activeCapa.status === 'Closed'}
                    value={capa8dForm.verificationResult}
                    onChange={(e) =>
                      setCapa8dForm((f) => ({
                        ...f,
                        verificationResult: e.target.value,
                      }))
                    }
                  />
                </div>
              </div>

              {/* 附件清单 */}
              <div className="space-y-2 rounded-lg border p-3">
                <div className="text-sm font-medium">8D 佐证附件</div>
                <div className="flex flex-wrap gap-2">
                  {capa8dForm.attachments.map((att, idx) => (
                    <Badge key={`${att.name}-${idx}`} variant="secondary">
                      {att.name}
                    </Badge>
                  ))}
                  {capa8dForm.attachments.length === 0 ? (
                    <span className="text-xs text-muted-foreground">
                      暂无附件
                    </span>
                  ) : null}
                </div>
                {activeCapa.status !== 'Closed' ? (
                  <div className="flex flex-wrap gap-2">
                    <Input
                      aria-label="附件名称"
                      placeholder="附件名称"
                      className="w-40"
                      value={attName}
                      onChange={(e) => setAttName(e.target.value)}
                    />
                    <Input
                      aria-label="附件链接"
                      placeholder="附件 URL（如 /files/8d.pdf）"
                      className="w-60"
                      value={attUrl}
                      onChange={(e) => setAttUrl(e.target.value)}
                    />
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      onClick={() => {
                        if (!attName.trim() || !attUrl.trim()) return;
                        setCapa8dForm((f) => ({
                          ...f,
                          attachments: [
                            ...f.attachments,
                            { name: attName.trim(), url: attUrl.trim() },
                          ],
                        }));
                        setAttName('');
                        setAttUrl('');
                      }}
                    >
                      添加附件
                    </Button>
                  </div>
                ) : null}
              </div>

              {/* 明细措施表 */}
              <Card>
                <CardHeader className="pb-2">
                  <CardTitle className="text-sm">
                    CAPA 明细措施（自动派发任务中心 SysTask）
                  </CardTitle>
                </CardHeader>
                <CardContent className="space-y-3">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>类型</TableHead>
                        <TableHead>措施描述</TableHead>
                        <TableHead>执行人</TableHead>
                        <TableHead>状态</TableHead>
                        <TableHead className="text-right">操作</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {activeCapa.actions.length === 0 ? (
                        <TableRow>
                          <TableCell
                            colSpan={5}
                            className="text-center text-xs text-muted-foreground"
                          >
                            暂无措施明细
                          </TableCell>
                        </TableRow>
                      ) : (
                        activeCapa.actions.map((act) => (
                          <TableRow key={act.id}>
                            <TableCell>{act.actionType}</TableCell>
                            <TableCell>{act.description}</TableCell>
                            <TableCell>{act.assigneeUserName || '-'}</TableCell>
                            <TableCell>
                              <Badge
                                variant={
                                  act.status === 'Pending'
                                    ? 'warning'
                                    : 'success'
                                }
                              >
                                {act.status}
                              </Badge>
                            </TableCell>
                            <TableCell className="text-right">
                              <div className="flex justify-end gap-1">
                                {canCapaUpdate && act.status === 'Pending' ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    variant="outline"
                                    onClick={() =>
                                      completeActionMutation.mutate(act.id)
                                    }
                                  >
                                    完成措施
                                  </Button>
                                ) : null}
                                {canCapaVerify && act.status === 'Done' ? (
                                  <Button
                                    type="button"
                                    size="sm"
                                    variant="secondary"
                                    onClick={() =>
                                      verifyActionMutation.mutate(act.id)
                                    }
                                  >
                                    验证通过
                                  </Button>
                                ) : null}
                              </div>
                            </TableCell>
                          </TableRow>
                        ))
                      )}
                    </TableBody>
                  </Table>

                  {canCapaUpdate && activeCapa.status !== 'Closed' ? (
                    <div className="grid gap-2 sm:grid-cols-12">
                      <div className="sm:col-span-3">
                        <SimpleSelect
                          aria-label="新增措施类型"
                          value={newActionForm.actionType}
                          onValueChange={(v) =>
                            setNewActionForm((f) => ({
                              ...f,
                              actionType: v as QmsCapaActionType,
                            }))
                          }
                          options={CAPA_ACTION_TYPE_OPTIONS}
                        />
                      </div>
                      <div className="sm:col-span-5">
                        <Input
                          aria-label="新增措施内容"
                          placeholder="输入纠正或预防措施内容"
                          value={newActionForm.description}
                          onChange={(e) =>
                            setNewActionForm((f) => ({
                              ...f,
                              description: e.target.value,
                            }))
                          }
                        />
                      </div>
                      <div className="sm:col-span-2">
                        <Input
                          aria-label="措施截止日期"
                          type="date"
                          value={newActionForm.dueDate}
                          onChange={(e) =>
                            setNewActionForm((f) => ({
                              ...f,
                              dueDate: e.target.value,
                            }))
                          }
                        />
                      </div>
                      <div className="sm:col-span-2">
                        <Button
                          type="button"
                          size="sm"
                          className="w-full"
                          disabled={
                            addActionMutation.isPending ||
                            !newActionForm.description.trim()
                          }
                          onClick={() => addActionMutation.mutate()}
                        >
                          添加措施
                        </Button>
                      </div>
                    </div>
                  ) : null}
                </CardContent>
              </Card>
            </div>
          ) : null}

          <DialogFooter className="flex flex-wrap gap-2">
            {activeCapa && activeCapa.status !== 'Closed' && canCapaUpdate ? (
              <Button
                type="button"
                variant="outline"
                disabled={saveCapaMutation.isPending}
                onClick={() => saveCapaMutation.mutate()}
              >
                保存 8D 内容
              </Button>
            ) : null}
            {activeCapa?.status === 'Open' && canCapaUpdate ? (
              <Button
                type="button"
                disabled={advanceCapaMutation.isPending}
                onClick={() => advanceCapaMutation.mutate('Investigating')}
              >
                进入根因调查
              </Button>
            ) : null}
            {activeCapa?.status === 'Investigating' && canCapaUpdate ? (
              <Button
                type="button"
                disabled={advanceCapaMutation.isPending}
                onClick={() => advanceCapaMutation.mutate('Actioning')}
              >
                进入措施执行
              </Button>
            ) : null}
            {activeCapa?.status === 'Actioning' && canCapaVerify ? (
              <Button
                type="button"
                disabled={advanceCapaMutation.isPending}
                onClick={() => advanceCapaMutation.mutate('Verifying')}
              >
                提交效果验证
              </Button>
            ) : null}
            {activeCapa?.status === 'Verifying' && canCapaClose ? (
              <Button
                type="button"
                disabled={advanceCapaMutation.isPending}
                onClick={() => advanceCapaMutation.mutate('Closed')}
              >
                闭环关闭 CAPA
              </Button>
            ) : null}
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default NcCapaPage;
