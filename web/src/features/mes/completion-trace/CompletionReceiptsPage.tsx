import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Barcode,
  CheckCircle2,
  Eye,
  Plus,
  RefreshCw,
  Search,
  ShieldAlert,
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
import { Textarea } from '@/components/ui/textarea';
import { mesMasterDataApi, mesWorkOrderApi } from '../api';
import { mesCompletionApi } from './api';
import type { CompletionReceiptDto } from './types';

const DOC_STATUS_META: Record<
  number,
  { label: string; variant: 'secondary' | 'success' | 'destructive' }
> = {
  0: { label: '草稿', variant: 'secondary' },
  2: { label: '已审核入库', variant: 'success' },
  3: { label: '已取消', variant: 'destructive' },
};

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val)
    ? String(val)
    : val.toFixed(4).replace(/\.?0+$/, '');
}

function formatDate(iso?: string | null): string {
  if (!iso) return '-';
  return iso.slice(0, 10);
}

export function CompletionReceiptsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:completion:create');
  const canDelete = hasPermission('mes:completion:delete');
  const canAudit = hasPermission('mes:completion:audit');
  const canUnaudit = hasPermission('mes:completion:unaudit');

  const [statusFilter, setStatusFilter] = useState('ALL');
  const [keyword, setKeyword] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  const [detailId, setDetailId] = useState<string | null>(null);

  // 新建弹窗
  const [createOpen, setCreateOpen] = useState(false);
  const [newWoId, setNewWoId] = useState('');
  const [newWhId, setNewWhId] = useState('');
  const [newLocId, setNewLocId] = useState('');
  const [newLotNo, setNewLotNo] = useState('');
  const [newProduceDate, setNewProduceDate] = useState('');
  const [newExpireDate, setNewExpireDate] = useState('');
  const [newQty, setNewQty] = useState('1');
  const [newAutoGenBarcodes, setNewAutoGenBarcodes] = useState(true);
  const [newOverReason, setNewOverReason] = useState('');
  const [newFqcConclusion, setNewFqcConclusion] = useState('');
  const [newRemark, setNewRemark] = useState('');

  // 审核弹窗
  const [auditTarget, setAuditTarget] = useState<CompletionReceiptDto | null>(
    null,
  );
  const [auditFqcInspectionId, setAuditFqcInspectionId] = useState('');
  const [auditFqcConclusion, setAuditFqcConclusion] = useState('');
  const [auditOverReason, setAuditOverReason] = useState('');
  const [auditRemark, setAuditRemark] = useState('');

  const receiptsQuery = useQuery({
    queryKey: [
      'mes-completion-receipts',
      statusFilter,
      appliedKeyword,
      page,
    ],
    queryFn: () =>
      mesCompletionApi.getPage({
        page,
        pageSize,
        ...(statusFilter !== 'ALL'
          ? { docStatus: Number(statusFilter) }
          : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const detailQuery = useQuery({
    queryKey: ['mes-completion-receipt-detail', detailId],
    queryFn: () => mesCompletionApi.getById(detailId!),
    enabled: Boolean(detailId),
  });

  const workOrdersQuery = useQuery({
    queryKey: ['mes-completion-wo-options'],
    queryFn: () => mesWorkOrderApi.getPage({ page: 1, pageSize: 100 }),
    enabled: createOpen,
  });

  const warehousesQuery = useQuery({
    queryKey: ['mes-completion-wh-options'],
    queryFn: () => mesMasterDataApi.listWarehouses(),
    enabled: createOpen,
  });

  const locationsQuery = useQuery({
    queryKey: ['mes-completion-loc-options', newWhId],
    queryFn: () => mesCompletionApi.listLocations(newWhId || undefined),
    enabled: createOpen && Boolean(newWhId),
  });

  const invalidateAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['mes-completion-receipts'] });
    void queryClient.invalidateQueries({
      queryKey: ['mes-completion-receipt-detail'],
    });
  };

  const createMutation = useMutation({
    mutationFn: () => {
      const qty = Number(newQty);
      if (!newWoId || !newWhId || !Number.isFinite(qty) || qty <= 0) {
        throw new Error('请选择工单、入库仓库并填写大于 0 的完工数量');
      }
      return mesCompletionApi.create({
        workOrderId: newWoId,
        warehouseId: newWhId,
        ...(newLocId ? { locationId: newLocId } : {}),
        ...(newLotNo.trim() ? { lotNo: newLotNo.trim() } : {}),
        ...(newProduceDate ? { produceDate: newProduceDate } : {}),
        ...(newExpireDate ? { expireDate: newExpireDate } : {}),
        qty,
        autoGenerateBarcodes: newAutoGenBarcodes,
        ...(newOverReason.trim()
          ? { overProduceReason: newOverReason.trim() }
          : {}),
        ...(newFqcConclusion && newFqcConclusion !== 'NONE'
          ? { fqcConclusion: newFqcConclusion }
          : {}),
        ...(newRemark.trim() ? { remark: newRemark.trim() } : {}),
      });
    },
    onSuccess: (created) => {
      toast.success(`完工入库单 ${created.receiptNo} 已创建`);
      setCreateOpen(false);
      setNewWoId('');
      setNewWhId('');
      setNewLocId('');
      setNewLotNo('');
      setNewProduceDate('');
      setNewExpireDate('');
      setNewQty('1');
      setNewOverReason('');
      setNewFqcConclusion('');
      setNewRemark('');
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '创建失败'),
  });

  const auditMutation = useMutation({
    mutationFn: () => {
      if (!auditTarget) {
        throw new Error('未选择要审核的单据');
      }
      const fqcConc =
        auditFqcConclusion && auditFqcConclusion !== 'NONE'
          ? auditFqcConclusion
          : undefined;
      return mesCompletionApi.audit(auditTarget.id, {
        ...(auditFqcInspectionId.trim()
          ? { fqcInspectionId: auditFqcInspectionId.trim() }
          : {}),
        ...(fqcConc ? { fqcConclusion: fqcConc } : {}),
        ...(fqcConc === 'qualified' ? { fqcPassed: true } : {}),
        ...(fqcConc === 'unqualified' ? { fqcPassed: false } : {}),
        ...(auditOverReason.trim()
          ? { overProduceReason: auditOverReason.trim() }
          : {}),
        ...(auditRemark.trim() ? { remark: auditRemark.trim() } : {}),
      });
    },
    onSuccess: (res) => {
      toast.success(`完工入库单 ${res.receiptNo} 已审核入库并写入生产谱系`);
      setAuditTarget(null);
      setAuditFqcInspectionId('');
      setAuditFqcConclusion('');
      setAuditOverReason('');
      setAuditRemark('');
      invalidateAll();
    },
    onError: (err: Error) => toast.error(err.message || '审核入库失败'),
  });

  const unauditMutation = useMutation({
    mutationFn: (id: string) => mesCompletionApi.unaudit(id),
    onSuccess: (res) => {
      toast.success(`完工入库单 ${res.receiptNo} 已反审核并完整回冲`);
      invalidateAll();
    },
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => mesCompletionApi.cancel(id),
    onSuccess: (res) => {
      toast.success(`完工入库单 ${res.receiptNo} 已取消`);
      invalidateAll();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => mesCompletionApi.remove(id),
    onSuccess: () => {
      toast.success('完工入库单已删除');
      invalidateAll();
    },
  });

  const items = receiptsQuery.data?.items ?? [];
  const total = receiptsQuery.data?.total ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  const selectableWos = (workOrdersQuery.data?.items ?? []).filter((w) =>
    ['Released', 'InProgress', 'Completed'].includes(w.status),
  );

  const selectedCreateWo = selectableWos.find((w) => w.id === newWoId);
  const parsedCreateQty = Number(newQty) || 0;
  const createWillOverProduce =
    Boolean(selectedCreateWo) &&
    selectedCreateWo!.completedQty + parsedCreateQty > selectedCreateWo!.planQty;

  const openAuditDialog = (row: CompletionReceiptDto) => {
    setAuditTarget(row);
    setAuditFqcInspectionId(row.fqcInspectionId ?? '');
    setAuditFqcConclusion(row.fqcConclusion ?? 'NONE');
    setAuditOverReason(row.overProduceReason ?? '');
    setAuditRemark('');
  };

  return (
    <div className="space-y-4">
      <PageHeader
        title="生产完工入库单"
        subtitle="成品完工入库、FQC 终检门禁联动、批号/单品条码自动生成、倒扣结算与 WIP 消减"
        actions={
          <>
            <Button
              variant="outline"
              size="sm"
              onClick={() => void receiptsQuery.refetch()}
            >
              <RefreshCw className="mr-1.5 h-4 w-4" />
              刷新
            </Button>
            {canCreate ? (
              <Button size="sm" onClick={() => setCreateOpen(true)}>
                <Plus className="mr-1.5 h-4 w-4" />
                新建完工入库单
              </Button>
            ) : null}
          </>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-2">
            <div className="w-40">
              <SimpleSelect
                value={statusFilter}
                onValueChange={(val) => {
                  setStatusFilter(val);
                  setPage(1);
                }}
                options={[
                  { value: 'ALL', label: '全部状态' },
                  { value: '0', label: '草稿' },
                  { value: '2', label: '已审核入库' },
                  { value: '3', label: '已取消' },
                ]}
              />
            </div>
            <div className="flex flex-1 items-center gap-2 min-w-56">
              <Input
                placeholder="搜索入库单号、工单号或成品批次号"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    setAppliedKeyword(keyword.trim());
                    setPage(1);
                  }
                }}
              />
              <Button
                variant="secondary"
                size="sm"
                onClick={() => {
                  setAppliedKeyword(keyword.trim());
                  setPage(1);
                }}
              >
                <Search className="mr-1 h-4 w-4" />
                查询
              </Button>
            </div>
          </div>
        </CardHeader>

        <CardContent>
          <div className="rounded-md border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>入库单号</TableHead>
                  <TableHead>生产工单</TableHead>
                  <TableHead>成品物料</TableHead>
                  <TableHead>仓位</TableHead>
                  <TableHead>成品批次</TableHead>
                  <TableHead className="text-right">完工数量</TableHead>
                  <TableHead>条码 / 联动标识</TableHead>
                  <TableHead>状态</TableHead>
                  <TableHead className="text-right">操作</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {receiptsQuery.isLoading ? (
                  <TableRow>
                    <TableCell
                      colSpan={9}
                      className="py-8 text-center text-muted-foreground"
                    >
                      加载中...
                    </TableCell>
                  </TableRow>
                ) : items.length === 0 ? (
                  <TableRow>
                    <TableCell
                      colSpan={9}
                      className="py-8 text-center text-muted-foreground"
                    >
                      暂无完工入库单记录
                    </TableCell>
                  </TableRow>
                ) : (
                  items.map((row) => {
                    const statusMeta = DOC_STATUS_META[row.docStatus] ?? {
                      label: String(row.docStatus),
                      variant: 'secondary' as const,
                    };
                    return (
                      <TableRow key={row.id}>
                        <TableCell className="font-mono font-medium">
                          {row.receiptNo}
                        </TableCell>
                        <TableCell>
                          <div className="font-mono text-xs">{row.woNo}</div>
                          <div className="text-xs text-muted-foreground">
                            完工 {formatQty(row.workOrderCompletedQty)} / 计划{' '}
                            {formatQty(row.workOrderPlanQty)}
                          </div>
                        </TableCell>
                        <TableCell>
                          <div className="font-medium">{row.materialName}</div>
                          <div className="text-xs text-muted-foreground">
                            {row.materialCode}
                          </div>
                        </TableCell>
                        <TableCell>
                          <div>{row.warehouseName}</div>
                          <div className="text-xs text-muted-foreground">
                            {row.locationCode}
                          </div>
                        </TableCell>
                        <TableCell className="font-mono text-xs">
                          {row.lotNo || '-'}
                        </TableCell>
                        <TableCell className="text-right font-mono font-medium">
                          {formatQty(row.qty)} {row.uomName}
                        </TableCell>
                        <TableCell>
                          <div className="flex flex-wrap gap-1">
                            {row.generatedBarcodes.length > 0 ? (
                              <Badge variant="outline">
                                <Barcode className="mr-1 h-3 w-3" />
                                {row.generatedBarcodes.length} 码
                              </Badge>
                            ) : row.autoGenerateBarcodes ? (
                              <Badge variant="secondary">待生码</Badge>
                            ) : null}
                            {row.isOverProduce ? (
                              <Badge variant="warning">超产</Badge>
                            ) : null}
                            {row.backflushTriggered ? (
                              <Badge variant="outline">已倒扣</Badge>
                            ) : null}
                            {row.fqcConclusion === 'qualified' ? (
                              <Badge variant="success">FQC合格</Badge>
                            ) : null}
                          </div>
                        </TableCell>
                        <TableCell>
                          <Badge variant={statusMeta.variant}>
                            {statusMeta.label}
                          </Badge>
                        </TableCell>
                        <TableCell className="text-right">
                          <div className="flex justify-end gap-1">
                            <Button
                              variant="ghost"
                              size="sm"
                              aria-label={`查看 ${row.receiptNo}`}
                              onClick={() => setDetailId(row.id)}
                            >
                              <Eye className="h-4 w-4" />
                            </Button>
                            {row.docStatus === 0 && canAudit ? (
                              <Button
                                variant="default"
                                size="sm"
                                onClick={() => openAuditDialog(row)}
                              >
                                <CheckCircle2 className="mr-1 h-3.5 w-3.5" />
                                审核入库
                              </Button>
                            ) : null}
                            {row.docStatus === 2 && canUnaudit ? (
                              <Button
                                variant="outline"
                                size="sm"
                                disabled={unauditMutation.isPending}
                                onClick={() => unauditMutation.mutate(row.id)}
                              >
                                <Undo2 className="mr-1 h-3.5 w-3.5" />
                                反审核
                              </Button>
                            ) : null}
                            {row.docStatus === 0 && canCreate ? (
                              <Button
                                variant="ghost"
                                size="sm"
                                disabled={cancelMutation.isPending}
                                onClick={() => cancelMutation.mutate(row.id)}
                              >
                                <XCircle className="h-4 w-4 text-muted-foreground" />
                              </Button>
                            ) : null}
                            {(row.docStatus === 0 || row.docStatus === 3) &&
                            canDelete ? (
                              <Button
                                variant="ghost"
                                size="sm"
                                disabled={deleteMutation.isPending}
                                onClick={() => deleteMutation.mutate(row.id)}
                              >
                                <Trash2 className="h-4 w-4 text-destructive" />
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

          <div className="mt-3 flex items-center justify-between text-xs text-muted-foreground">
            <span>
              共 {total} 条记录 · 第 {page} / {totalPages} 页
            </span>
            <div className="flex gap-2">
              <Button
                variant="outline"
                size="sm"
                disabled={page <= 1}
                onClick={() => setPage((p) => Math.max(1, p - 1))}
              >
                上一页
              </Button>
              <Button
                variant="outline"
                size="sm"
                disabled={page >= totalPages}
                onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
              >
                下一页
              </Button>
            </div>
          </div>
        </CardContent>
      </Card>

      {/* 新建完工入库单弹窗 */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>新建生产完工入库单</DialogTitle>
            <DialogDescription>
              选择已下达或生产中工单，保存草稿后可执行 FQC 门禁核验与审核入库。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-1">
            <div className="space-y-1.5">
              <Label>生产工单 *</Label>
              <SimpleSelect
                value={newWoId}
                onValueChange={(val) => setNewWoId(val)}
                placeholder="请选择生产工单"
                options={selectableWos.map((wo) => ({
                  value: wo.id,
                  label: `${wo.woNo} - ${wo.materialName} (${formatQty(wo.completedQty)}/${formatQty(wo.planQty)})`,
                }))}
              />
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div className="space-y-1.5">
                <Label>入库仓库 *</Label>
                <SimpleSelect
                  value={newWhId}
                  onValueChange={(val) => {
                    setNewWhId(val);
                    setNewLocId('');
                  }}
                  placeholder="请选择仓库"
                  options={(warehousesQuery.data ?? []).map((w) => ({
                    value: w.id,
                    label: `${w.code} ${w.name}`,
                  }))}
                />
              </div>
              <div className="space-y-1.5">
                <Label>入库库位（可选）</Label>
                <SimpleSelect
                  value={newLocId}
                  onValueChange={setNewLocId}
                  placeholder="默认取推荐库位"
                  options={(locationsQuery.data ?? []).map((l) => ({
                    value: l.id,
                    label: `${l.code} ${l.name}`,
                  }))}
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div className="space-y-1.5">
                <Label>完工入库数量 *</Label>
                <Input
                  type="number"
                  min="0.0001"
                  step="any"
                  value={newQty}
                  onChange={(e) => setNewQty(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label>成品批次号（批号料留空则自动生成）</Label>
                <Input
                  placeholder="可选，如 CLOT-20261203-0001"
                  value={newLotNo}
                  onChange={(e) => setNewLotNo(e.target.value)}
                />
              </div>
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div className="space-y-1.5">
                <Label>生产日期（可选）</Label>
                <Input
                  type="date"
                  value={newProduceDate}
                  onChange={(e) => setNewProduceDate(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label>失效日期（可选）</Label>
                <Input
                  type="date"
                  value={newExpireDate}
                  onChange={(e) => setNewExpireDate(e.target.value)}
                />
              </div>
            </div>

            <div className="flex items-center space-x-2 pt-1">
              <Checkbox
                id="auto-gen-bc"
                checked={newAutoGenBarcodes}
                onCheckedChange={(checked) =>
                  setNewAutoGenBarcodes(checked === true)
                }
              />
              <Label htmlFor="auto-gen-bc" className="cursor-pointer">
                审核入库时自动生成成品条码（单品管控物料强制自动生码）
              </Label>
            </div>

            <div className="space-y-1.5">
              <Label>FQC 终检预填结论（可选）</Label>
              <SimpleSelect
                value={newFqcConclusion || 'NONE'}
                onValueChange={(val) =>
                  setNewFqcConclusion(val === 'NONE' ? '' : val)
                }
                options={[
                  { value: 'NONE', label: '暂不指定（审核时由 FQC 门禁判定）' },
                  { value: 'qualified', label: '合格 (qualified)' },
                  { value: 'unqualified', label: '不合格 (unqualified)' },
                ]}
              />
            </div>

            {createWillOverProduce ? (
              <Alert variant="warning">
                <AlertTriangle className="h-4 w-4" />
                <AlertTitle>超产提示</AlertTitle>
                <AlertDescription>
                  当前完工数量将超出工单计划量，审核入库时需具备{' '}
                  <code>mes:completion:over_authorize</code> 权限并填写超产原因。
                </AlertDescription>
              </Alert>
            ) : null}

            {createWillOverProduce ? (
              <div className="space-y-1.5">
                <Label>超产原因</Label>
                <Input
                  placeholder="请填写超产原因"
                  value={newOverReason}
                  onChange={(e) => setNewOverReason(e.target.value)}
                />
              </div>
            ) : null}

            <div className="space-y-1.5">
              <Label>备注</Label>
              <Textarea
                rows={2}
                value={newRemark}
                onChange={(e) => setNewRemark(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setCreateOpen(false)}>
              取消
            </Button>
            <Button
              disabled={createMutation.isPending}
              onClick={() => createMutation.mutate()}
            >
              {createMutation.isPending ? '提交中...' : '保存草稿'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 审核入库弹窗 */}
      <Dialog
        open={Boolean(auditTarget)}
        onOpenChange={(open) => !open && setAuditTarget(null)}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>审核完工入库单</DialogTitle>
            <DialogDescription>
              单号 {auditTarget?.receiptNo} · 数量{' '}
              {auditTarget ? formatQty(auditTarget.qty) : ''}{' '}
              {auditTarget?.uomName}。审核后将校验 FQC 门禁、自动倒扣/消减 WIP
              并写入生产谱系。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3 py-1">
            <div className="space-y-1.5">
              <Label>FQC 终检结论（若已开启 FQC 门禁）</Label>
              <SimpleSelect
                value={auditFqcConclusion || 'NONE'}
                onValueChange={setAuditFqcConclusion}
                options={[
                  { value: 'NONE', label: '不传结论（交由门禁规则判定）' },
                  { value: 'qualified', label: 'FQC 合格放行 (qualified)' },
                  { value: 'unqualified', label: 'FQC 不合格 (unqualified)' },
                ]}
              />
            </div>
            <div className="space-y-1.5">
              <Label>FQC 检验单/门禁流水 ID（可选）</Label>
              <Input
                placeholder="可选关联 FQC 检验单 ID"
                value={auditFqcInspectionId}
                onChange={(e) => setAuditFqcInspectionId(e.target.value)}
              />
            </div>
            {auditTarget &&
            auditTarget.workOrderCompletedQty + auditTarget.qty >
              auditTarget.workOrderPlanQty ? (
              <div className="space-y-1.5">
                <Alert variant="warning">
                  <ShieldAlert className="h-4 w-4" />
                  <AlertTitle>超产授权校验</AlertTitle>
                  <AlertDescription>
                    累计完工量将超出计划量，请填写超产原因并确保具备超产授权权限。
                  </AlertDescription>
                </Alert>
                <Label>超产原因 *</Label>
                <Input
                  placeholder="请输入超产原因"
                  value={auditOverReason}
                  onChange={(e) => setAuditOverReason(e.target.value)}
                />
              </div>
            ) : null}
            <div className="space-y-1.5">
              <Label>审核备注（可选）</Label>
              <Textarea
                rows={2}
                value={auditRemark}
                onChange={(e) => setAuditRemark(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setAuditTarget(null)}>
              取消
            </Button>
            <Button
              disabled={auditMutation.isPending}
              onClick={() => auditMutation.mutate()}
            >
              {auditMutation.isPending ? '审核入库中...' : '确认审核入库'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* 详情抽屉 */}
      <Sheet
        open={Boolean(detailId)}
        onOpenChange={(open) => !open && setDetailId(null)}
      >
        <SheetContent className="w-full sm:max-w-xl overflow-y-auto">
          <SheetHeader>
            <SheetTitle>
              完工入库单详情 · {detailQuery.data?.receiptNo ?? ''}
            </SheetTitle>
            <SheetDescription>
              查看成品批次、效期、自动生成条码及工单倒扣关联状态
            </SheetDescription>
          </SheetHeader>
          {detailQuery.data ? (
            <div className="mt-4 space-y-4 text-sm">
              <div className="grid grid-cols-2 gap-2 rounded-md border p-3">
                <div>
                  <span className="text-muted-foreground">工单号：</span>
                  <span className="font-mono">{detailQuery.data.woNo}</span>
                </div>
                <div>
                  <span className="text-muted-foreground">物料：</span>
                  {detailQuery.data.materialCode} {detailQuery.data.materialName}
                </div>
                <div>
                  <span className="text-muted-foreground">仓库/库位：</span>
                  {detailQuery.data.warehouseName} /{' '}
                  {detailQuery.data.locationCode}
                </div>
                <div>
                  <span className="text-muted-foreground">批次号：</span>
                  <span className="font-mono">
                    {detailQuery.data.lotNo || '-'}
                  </span>
                </div>
                <div>
                  <span className="text-muted-foreground">入库数量：</span>
                  <span className="font-mono font-medium">
                    {formatQty(detailQuery.data.qty)} {detailQuery.data.uomName}
                  </span>
                </div>
                <div>
                  <span className="text-muted-foreground">生产 / 效期：</span>
                  {formatDate(detailQuery.data.produceDate)} /{' '}
                  {formatDate(detailQuery.data.expireDate)}
                </div>
                <div>
                  <span className="text-muted-foreground">触发完工倒扣：</span>
                  {detailQuery.data.backflushTriggered ? '是' : '否'}
                </div>
                <div>
                  <span className="text-muted-foreground">是否超产：</span>
                  {detailQuery.data.isOverProduce
                    ? `是（${detailQuery.data.overProduceReason ?? '-'}）`
                    : '否'}
                </div>
              </div>

              <div>
                <h4 className="mb-2 font-medium">
                  自动生成条码 ({detailQuery.data.generatedBarcodes.length})
                </h4>
                {detailQuery.data.generatedBarcodes.length === 0 ? (
                  <p className="text-xs text-muted-foreground">
                    本次未生成条码记录
                  </p>
                ) : (
                  <div className="rounded-md border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>条码号</TableHead>
                          <TableHead>类型</TableHead>
                          <TableHead>批次号</TableHead>
                          <TableHead className="text-right">数量</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {detailQuery.data.generatedBarcodes.map((bc) => (
                          <TableRow key={bc.barcodeId}>
                            <TableCell className="font-mono">
                              {bc.code}
                            </TableCell>
                            <TableCell>{bc.kind}</TableCell>
                            <TableCell className="font-mono">
                              {bc.lotNo || '-'}
                            </TableCell>
                            <TableCell className="text-right font-mono">
                              {formatQty(bc.qty)}
                            </TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>
                )}
              </div>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}
export default CompletionReceiptsPage;
