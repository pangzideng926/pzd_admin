import { useState, type FormEvent } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowDownRight,
  ArrowUpLeft,
  Download,
  Factory,
  GitBranch,
  Lock,
  Package,
  Search,
  Truck,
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
import { Segmented } from '@/components/ui/segmented';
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
import { mesMasterDataApi } from '../api';
import { mesGenealogyApi } from './api';
import type { GenealogyTraceQuery } from './types';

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

function downloadBlob(blob: Blob, filename: string) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  URL.revokeObjectURL(url);
}

export function GenealogyTracePage() {
  const { hasPermission } = useAuth();
  const canSelect = hasPermission('mes:genealogy:select');
  const canExport = hasPermission('mes:genealogy:export');
  const canFreeze = hasPermission('mes:genealogy:freeze');

  const [direction, setDirection] = useState<'forward' | 'backward'>('forward');
  const [materialId, setMaterialId] = useState('');
  const [lotNo, setLotNo] = useState('');
  const [barcodeCode, setBarcodeCode] = useState('');
  const [submitted, setSubmitted] = useState<GenealogyTraceQuery | null>(null);
  const [impactTab, setImpactTab] = useState('instock');

  const [freezeOpen, setFreezeOpen] = useState(false);
  const [freezeReason, setFreezeReason] = useState('');

  const materialsQuery = useQuery({
    queryKey: ['mes-genealogy-materials'],
    queryFn: () => mesMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const forwardReportQuery = useQuery({
    queryKey: ['mes-genealogy-recall-report', submitted],
    queryFn: () => mesGenealogyApi.getRecallReport(submitted!),
    enabled: canSelect && direction === 'forward' && Boolean(submitted),
  });

  const backwardTraceQuery = useQuery({
    queryKey: ['mes-genealogy-backward', submitted],
    queryFn: () => mesGenealogyApi.backwardTrace(submitted!),
    enabled: canSelect && direction === 'backward' && Boolean(submitted),
  });

  const exportMutation = useMutation({
    mutationFn: () => {
      if (!submitted) {
        throw new Error('请先输入追溯条件并查询');
      }
      return mesGenealogyApi.exportRecallReport(submitted);
    },
    onSuccess: (blob) => {
      const stamp = new Date().toISOString().slice(0, 10);
      downloadBlob(blob, `mes-recall-report-${stamp}.xlsx`);
      toast.success('召回影响报告已导出');
    },
  });

  const freezeMutation = useMutation({
    mutationFn: () => {
      if (!submitted) {
        throw new Error('请先执行正向召回查询');
      }
      return mesGenealogyApi.freezeAffectedInventory({
        ...submitted,
        ...(freezeReason.trim() ? { reason: freezeReason.trim() } : {}),
      });
    },
    onSuccess: (res) => {
      toast.success(res.message || `已冻结 ${res.frozenCount} 条库存`);
      setFreezeOpen(false);
      setFreezeReason('');
      void forwardReportQuery.refetch();
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!materialId && !lotNo.trim() && !barcodeCode.trim()) {
      toast.error('请至少输入批次号、条码号或选择物料');
      return;
    }
    setSubmitted({
      ...(materialId ? { materialId } : {}),
      ...(lotNo.trim() ? { lotNo: lotNo.trim() } : {}),
      ...(barcodeCode.trim() ? { barcodeCode: barcodeCode.trim() } : {}),
    });
  };

  const report = forwardReportQuery.data;
  const backward = backwardTraceQuery.data;

  return (
    <div className="space-y-4">
      <PageHeader
        title="生产谱系追溯与召回中心"
        subtitle="贯通供应商来料批次 ↔ 生产领料/倒扣 ↔ 工单 ↔ 成品批次/条码 ↔ 销售发货与客户，支持一键冻结问题库存"
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <Segmented
              value={direction}
              onChange={(val) =>
                setDirection(val === 'backward' ? 'backward' : 'forward')
              }
              options={[
                {
                  value: 'forward',
                  label: (
                    <span className="flex items-center gap-1.5">
                      <ArrowDownRight className="h-3.5 w-3.5" />
                      正向追溯 & 召回影响
                    </span>
                  ),
                },
                {
                  value: 'backward',
                  label: (
                    <span className="flex items-center gap-1.5">
                      <ArrowUpLeft className="h-3.5 w-3.5" />
                      反向追溯（成品 → 供应商）
                    </span>
                  ),
                },
              ]}
            />
            {direction === 'forward' && report ? (
              <div className="flex flex-wrap gap-2">
                {canExport ? (
                  <Button
                    variant="outline"
                    size="sm"
                    disabled={exportMutation.isPending}
                    onClick={() => exportMutation.mutate()}
                  >
                    <Download className="mr-1.5 h-4 w-4" />
                    {exportMutation.isPending
                      ? '导出中...'
                      : '导出召回报告 (.xlsx)'}
                  </Button>
                ) : null}
                {canFreeze ? (
                  <Button
                    variant="destructive"
                    size="sm"
                    disabled={
                      freezeMutation.isPending ||
                      report.totalInStockAvailable <= 0
                    }
                    onClick={() => setFreezeOpen(true)}
                  >
                    <Lock className="mr-1.5 h-4 w-4" />
                    受影响库存一键冻结
                  </Button>
                ) : null}
              </div>
            ) : null}
          </div>
        </CardHeader>

        <CardContent>
          <form
            onSubmit={handleSubmit}
            className="grid grid-cols-1 gap-3 md:grid-cols-4"
          >
            <div className="space-y-1">
              <Label>物料（可选）</Label>
              <SimpleSelect
                value={materialId || 'ALL'}
                onValueChange={(val) =>
                  setMaterialId(val === 'ALL' ? '' : val)
                }
                options={[
                  { value: 'ALL', label: '全部物料' },
                  ...(materialsQuery.data ?? []).map((m) => ({
                    value: m.id,
                    label: `${m.code} ${m.name}`,
                  })),
                ]}
              />
            </div>
            <div className="space-y-1">
              <Label>批次号</Label>
              <Input
                placeholder="输入原料/半成品/成品批次号"
                value={lotNo}
                onChange={(e) => setLotNo(e.target.value)}
              />
            </div>
            <div className="space-y-1">
              <Label>条码号</Label>
              <Input
                placeholder="输入单品码或批号码"
                value={barcodeCode}
                onChange={(e) => setBarcodeCode(e.target.value)}
              />
            </div>
            <div className="flex items-end">
              <Button type="submit" className="w-full md:w-auto">
                <Search className="mr-1.5 h-4 w-4" />
                {direction === 'forward' ? '执行正向召回分析' : '执行反向溯源'}
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>

      {/* 正向追溯与召回报告视图 */}
      {direction === 'forward' && report ? (
        <div className="space-y-4">
          <div className="grid grid-cols-2 gap-3 md:grid-cols-5">
            <Card>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">受影响批次节点</div>
                <div className="mt-1 text-2xl font-semibold">
                  {report.affectedLotCount}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">在库总数量</div>
                <div className="mt-1 text-2xl font-semibold font-mono">
                  {formatQty(report.totalInStockOnHand)}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">
                  在库可用（待冻结）
                </div>
                <div className="mt-1 text-2xl font-semibold font-mono text-amber-600">
                  {formatQty(report.totalInStockAvailable)}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">在制工单占用</div>
                <div className="mt-1 text-2xl font-semibold font-mono">
                  {formatQty(report.totalWipQty)}
                </div>
              </CardContent>
            </Card>
            <Card>
              <CardContent className="pt-4">
                <div className="text-xs text-muted-foreground">已发货给客户</div>
                <div className="mt-1 text-2xl font-semibold font-mono text-destructive">
                  {formatQty(report.totalShippedQty)}
                </div>
              </CardContent>
            </Card>
          </div>

          <Card>
            <CardHeader className="pb-2">
              <CardTitle className="flex items-center gap-2 text-base">
                <GitBranch className="h-4 w-4 text-primary" />
                多级正向生产谱系链 ({report.links.length})
              </CardTitle>
            </CardHeader>
            <CardContent>
              {report.links.length === 0 ? (
                <p className="py-4 text-sm text-muted-foreground">
                  暂未找到向下游加工流转的生产谱系记录。
                </p>
              ) : (
                <div className="rounded-md border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>层级</TableHead>
                        <TableHead>投入子件物料 / 批次 / 条码</TableHead>
                        <TableHead>消耗来源单据</TableHead>
                        <TableHead>生产工单</TableHead>
                        <TableHead>产出物料 / 批次 / 条码</TableHead>
                        <TableHead className="text-right">产出数量</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {report.links.map((link) => (
                        <TableRow key={link.id}>
                          <TableCell>
                            <Badge variant="outline">L{link.depth}</Badge>
                          </TableCell>
                          <TableCell>
                            <div className="font-medium">
                              {link.childMaterialCode} {link.childMaterialName}
                            </div>
                            <div className="font-mono text-xs text-muted-foreground">
                              批次 {link.childLotNo || '-'}
                              {link.childBarcodeCode
                                ? ` · 条码 ${link.childBarcodeCode}`
                                : ''}
                            </div>
                          </TableCell>
                          <TableCell>
                            <Badge variant="secondary">
                              {link.consumptionType === 'backflush'
                                ? '倒扣'
                                : '领料'}
                            </Badge>{' '}
                            <span className="font-mono text-xs">
                              {link.consumptionDocNo || '-'}
                            </span>
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {link.woNo}
                          </TableCell>
                          <TableCell>
                            <div className="font-medium">
                              {link.parentMaterialCode}{' '}
                              {link.parentMaterialName}
                            </div>
                            <div className="font-mono text-xs text-muted-foreground">
                              批次 {link.parentLotNo || '-'}
                              {link.parentBarcodeCode
                                ? ` · 条码 ${link.parentBarcodeCode}`
                                : ''}
                            </div>
                          </TableCell>
                          <TableCell className="text-right font-mono">
                            {formatQty(link.parentQty)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              )}
            </CardContent>
          </Card>

          <Card>
            <CardHeader className="pb-2">
              <CardTitle className="text-base">召回影响三大清单</CardTitle>
            </CardHeader>
            <CardContent>
              <Tabs value={impactTab} onValueChange={setImpactTab}>
                <TabsList>
                  <TabsTrigger value="instock">
                    <Package className="mr-1.5 h-3.5 w-3.5" />
                    受影响在库库存 ({report.inStockItems.length})
                  </TabsTrigger>
                  <TabsTrigger value="wip">
                    <Factory className="mr-1.5 h-3.5 w-3.5" />
                    受影响在制工单 ({report.wipWorkOrders.length})
                  </TabsTrigger>
                  <TabsTrigger value="shipped">
                    <Truck className="mr-1.5 h-3.5 w-3.5" />
                    受影响已发货清单 ({report.shippedDeliveries.length})
                  </TabsTrigger>
                </TabsList>

                <TabsContent value="instock" className="mt-3">
                  <div className="rounded-md border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>仓库 / 库位</TableHead>
                          <TableHead>物料</TableHead>
                          <TableHead>批次号</TableHead>
                          <TableHead className="text-right">在库量</TableHead>
                          <TableHead className="text-right">已锁定</TableHead>
                          <TableHead className="text-right">可用量</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {report.inStockItems.length === 0 ? (
                          <TableRow>
                            <TableCell
                              colSpan={6}
                              className="py-6 text-center text-muted-foreground"
                            >
                              暂无受影响在库库存
                            </TableCell>
                          </TableRow>
                        ) : (
                          report.inStockItems.map((item) => (
                            <TableRow key={item.balanceId}>
                              <TableCell>
                                {item.warehouseName} / {item.locationCode}
                              </TableCell>
                              <TableCell>
                                {item.materialCode} {item.materialName}
                              </TableCell>
                              <TableCell className="font-mono">
                                {item.lotNo || '-'}
                              </TableCell>
                              <TableCell className="text-right font-mono">
                                {formatQty(item.onHand)}
                              </TableCell>
                              <TableCell className="text-right font-mono">
                                {formatQty(item.locked)}
                              </TableCell>
                              <TableCell className="text-right font-mono font-medium">
                                {formatQty(item.available)}
                              </TableCell>
                            </TableRow>
                          ))
                        )}
                      </TableBody>
                    </Table>
                  </div>
                </TabsContent>

                <TabsContent value="wip" className="mt-3">
                  <div className="rounded-md border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>工单号</TableHead>
                          <TableHead>成品物料</TableHead>
                          <TableHead>状态</TableHead>
                          <TableHead className="text-right">计划量</TableHead>
                          <TableHead className="text-right">已完工</TableHead>
                          <TableHead className="text-right">在制量</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {report.wipWorkOrders.length === 0 ? (
                          <TableRow>
                            <TableCell
                              colSpan={6}
                              className="py-6 text-center text-muted-foreground"
                            >
                              暂无受影响在制工单
                            </TableCell>
                          </TableRow>
                        ) : (
                          report.wipWorkOrders.map((wo) => (
                            <TableRow key={wo.workOrderId}>
                              <TableCell className="font-mono">
                                {wo.woNo}
                              </TableCell>
                              <TableCell>
                                {wo.materialCode} {wo.materialName}
                              </TableCell>
                              <TableCell>
                                <Badge variant="secondary">{wo.status}</Badge>
                              </TableCell>
                              <TableCell className="text-right font-mono">
                                {formatQty(wo.planQty)}
                              </TableCell>
                              <TableCell className="text-right font-mono">
                                {formatQty(wo.completedQty)}
                              </TableCell>
                              <TableCell className="text-right font-mono font-medium">
                                {formatQty(wo.wipQty)}
                              </TableCell>
                            </TableRow>
                          ))
                        )}
                      </TableBody>
                    </Table>
                  </div>
                </TabsContent>

                <TabsContent value="shipped" className="mt-3">
                  <div className="rounded-md border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>销售发货单号</TableHead>
                          <TableHead>客户</TableHead>
                          <TableHead>发货日期</TableHead>
                          <TableHead>物料</TableHead>
                          <TableHead>批次 / 条码</TableHead>
                          <TableHead className="text-right">发货数量</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {report.shippedDeliveries.length === 0 ? (
                          <TableRow>
                            <TableCell
                              colSpan={6}
                              className="py-6 text-center text-muted-foreground"
                            >
                              暂无受影响已发货记录
                            </TableCell>
                          </TableRow>
                        ) : (
                          report.shippedDeliveries.map((del, idx) => (
                            <TableRow
                              key={`${del.deliveryId}-${del.barcodeCode ?? idx}`}
                            >
                              <TableCell className="font-mono">
                                {del.deliveryNo}
                              </TableCell>
                              <TableCell>
                                {del.partnerName
                                  ? `${del.partnerCode ?? ''} ${del.partnerName}`
                                  : '-'}
                              </TableCell>
                              <TableCell>
                                {formatDate(del.deliveryDate)}
                              </TableCell>
                              <TableCell>
                                {del.materialCode} {del.materialName}
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {del.lotNo || '-'}
                                {del.barcodeCode ? ` · ${del.barcodeCode}` : ''}
                              </TableCell>
                              <TableCell className="text-right font-mono font-medium">
                                {formatQty(del.qty)}
                              </TableCell>
                            </TableRow>
                          ))
                        )}
                      </TableBody>
                    </Table>
                  </div>
                </TabsContent>
              </Tabs>
            </CardContent>
          </Card>
        </div>
      ) : null}

      {/* 反向追溯视图 */}
      {direction === 'backward' && backward ? (
        <div className="space-y-4">
          <Card>
            <CardHeader className="pb-2">
              <CardTitle className="flex items-center gap-2 text-base">
                <GitBranch className="h-4 w-4 text-primary" />
                反向投料谱系链 ({backward.links.length})
              </CardTitle>
            </CardHeader>
            <CardContent>
              {backward.links.length === 0 ? (
                <p className="py-4 text-sm text-muted-foreground">
                  未查询到上游生产谱系链。
                </p>
              ) : (
                <div className="rounded-md border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>层级</TableHead>
                        <TableHead>成品 / 半成品</TableHead>
                        <TableHead>工单号</TableHead>
                        <TableHead>投入子件</TableHead>
                        <TableHead>消耗方式 / 单号</TableHead>
                        <TableHead className="text-right">消耗数量</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {backward.links.map((link) => (
                        <TableRow key={link.id}>
                          <TableCell>
                            <Badge variant="outline">L{link.depth}</Badge>
                          </TableCell>
                          <TableCell>
                            <div>
                              {link.parentMaterialCode}{' '}
                              {link.parentMaterialName}
                            </div>
                            <div className="font-mono text-xs text-muted-foreground">
                              批次 {link.parentLotNo || '-'}
                              {link.parentBarcodeCode
                                ? ` · ${link.parentBarcodeCode}`
                                : ''}
                            </div>
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {link.woNo}
                          </TableCell>
                          <TableCell>
                            <div>
                              {link.childMaterialCode} {link.childMaterialName}
                            </div>
                            <div className="font-mono text-xs text-muted-foreground">
                              批次 {link.childLotNo || '-'}
                              {link.childBarcodeCode
                                ? ` · ${link.childBarcodeCode}`
                                : ''}
                            </div>
                          </TableCell>
                          <TableCell>
                            <Badge variant="secondary">
                              {link.consumptionType === 'backflush'
                                ? '倒扣'
                                : '领料'}
                            </Badge>{' '}
                            <span className="font-mono text-xs">
                              {link.consumptionDocNo || '-'}
                            </span>
                          </TableCell>
                          <TableCell className="text-right font-mono">
                            {formatQty(link.childQty)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              )}
            </CardContent>
          </Card>

          <Card>
            <CardHeader className="pb-2">
              <CardTitle className="flex items-center gap-2 text-base">
                <Truck className="h-4 w-4 text-emerald-600" />
                源头采购入库与供应商 ({backward.purchaseSources.length})
              </CardTitle>
            </CardHeader>
            <CardContent>
              <div className="rounded-md border">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>来源单据类型</TableHead>
                      <TableHead>入库单号</TableHead>
                      <TableHead>供应商</TableHead>
                      <TableHead>物料</TableHead>
                      <TableHead>来料批次号</TableHead>
                      <TableHead>入库日期</TableHead>
                      <TableHead className="text-right">入库数量</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {backward.purchaseSources.length === 0 ? (
                      <TableRow>
                        <TableCell
                          colSpan={7}
                          className="py-6 text-center text-muted-foreground"
                        >
                          暂未匹配到上游采购入库或暂收单据
                        </TableCell>
                      </TableRow>
                    ) : (
                      backward.purchaseSources.map((src, idx) => (
                        <TableRow
                          key={`${src.sourceDocType}-${src.headerId}-${idx}`}
                        >
                          <TableCell>{src.sourceDocType}</TableCell>
                          <TableCell className="font-mono">
                            {src.docNo}
                          </TableCell>
                          <TableCell>
                            {src.supplierName
                              ? `${src.supplierCode ?? ''} ${src.supplierName}`
                              : '-'}
                          </TableCell>
                          <TableCell>
                            {src.materialCode} {src.materialName}
                          </TableCell>
                          <TableCell className="font-mono">
                            {src.lotNo || '-'}
                          </TableCell>
                          <TableCell>{formatDate(src.receiptDate)}</TableCell>
                          <TableCell className="text-right font-mono">
                            {formatQty(src.qty)}
                          </TableCell>
                        </TableRow>
                      ))
                    )}
                  </TableBody>
                </Table>
              </div>
            </CardContent>
          </Card>
        </div>
      ) : null}

      {/* 一键冻结确认弹窗 */}
      <Dialog open={freezeOpen} onOpenChange={setFreezeOpen}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>确认一键冻结受影响在库库存</DialogTitle>
            <DialogDescription>
              将对当前召回清单中全部可用库存（合计{' '}
              {report ? formatQty(report.totalInStockAvailable) : 0}
              ）执行质量不合格锁定（qc_unqualified）。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-2 py-1">
            <Alert variant="destructive">
              <AlertTriangle className="h-4 w-4" />
              <AlertTitle>不可逆质量锁定提示</AlertTitle>
              <AlertDescription>
                冻结后库存将转为质量不合格锁定状态，须通过 QMS 不合格品评审处置解锁。
              </AlertDescription>
            </Alert>
            <Label>冻结原因说明（可选）</Label>
            <Input
              placeholder="如：供应商批次质量异常召回冻结"
              value={freezeReason}
              onChange={(e) => setFreezeReason(e.target.value)}
            />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setFreezeOpen(false)}>
              取消
            </Button>
            <Button
              variant="destructive"
              disabled={freezeMutation.isPending}
              onClick={() => freezeMutation.mutate()}
            >
              {freezeMutation.isPending ? '冻结执行中...' : '确认一键冻结'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
export default GenealogyTracePage;
