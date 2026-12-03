import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  CheckCircle2,
  Eye,
  RefreshCw,
  Search,
} from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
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
import { mesMaterialApi } from './api';
import type { WipBalanceDto } from './types';

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export function MesWipPage() {
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [onlyNonZero, setOnlyNonZero] = useState(false);
  const [page, setPage] = useState(1);
  const [summaryWoId, setSummaryWoId] = useState<string | null>(null);

  const wipQuery = useQuery({
    queryKey: ['mes-wip-balances', appliedKeyword, onlyNonZero, page],
    queryFn: () =>
      mesMaterialApi.getWipPage({
        page,
        pageSize: 15,
        onlyNonZero,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const summaryQuery = useQuery({
    queryKey: ['mes-wip-wo-summary', summaryWoId],
    queryFn: () => mesMaterialApi.getWorkOrderWipSummary(summaryWoId!),
    enabled: Boolean(summaryWoId),
  });

  const ledgersQuery = useQuery({
    queryKey: ['mes-wip-wo-ledgers', summaryWoId],
    queryFn: () =>
      mesMaterialApi.getWipLedgers({
        page: 1,
        pageSize: 50,
        workOrderId: summaryWoId!,
      }),
    enabled: Boolean(summaryWoId),
  });

  const rows = wipQuery.data?.items ?? [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="在制品（WIP）余额与平衡对账"
        subtitle="实时跟踪工单与线边仓维度的在制数量（WipQty = 已领 - 已退 + 倒扣 - 完工核销 - 报废），支持投入产出平衡核对。"
        actions={
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => wipQuery.refetch()}
            disabled={wipQuery.isFetching}
          >
            <RefreshCw
              className={`mr-1.5 h-3.5 w-3.5 ${wipQuery.isFetching ? 'animate-spin' : ''}`}
            />
            刷新
          </Button>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <div className="flex flex-wrap items-center gap-4">
            <div className="flex items-center gap-2">
              <Input
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                placeholder="工单号 / 物料编码名称"
                className="w-60"
              />
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={() => {
                  setAppliedKeyword(keywordInput.trim());
                  setPage(1);
                }}
              >
                <Search className="mr-1 h-3.5 w-3.5" />
                查询
              </Button>
            </div>
            <div className="flex items-center gap-2">
              <Checkbox
                id="wip-nonzero"
                checked={onlyNonZero}
                onCheckedChange={(v) => {
                  setOnlyNonZero(Boolean(v));
                  setPage(1);
                }}
              />
              <Label htmlFor="wip-nonzero">仅显示在制 &gt; 0</Label>
            </div>
          </div>
        </CardHeader>
        <CardContent>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>工单号</TableHead>
                <TableHead>工单状态</TableHead>
                <TableHead>物料</TableHead>
                <TableHead>线边仓</TableHead>
                <TableHead className="text-right">已领</TableHead>
                <TableHead className="text-right">已退</TableHead>
                <TableHead className="text-right">倒扣</TableHead>
                <TableHead className="text-right">完工核销</TableHead>
                <TableHead className="text-right">报废</TableHead>
                <TableHead className="text-right">当前在制</TableHead>
                <TableHead>平衡校验</TableHead>
                <TableHead className="text-right">操作</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {rows.length === 0 ? (
                <TableRow>
                  <TableCell
                    colSpan={12}
                    className="py-8 text-center text-muted-foreground"
                  >
                    暂无在制品余额数据
                  </TableCell>
                </TableRow>
              ) : (
                rows.map((row: WipBalanceDto) => (
                  <TableRow key={row.id}>
                    <TableCell className="font-medium">{row.woNo}</TableCell>
                    <TableCell>{row.workOrderStatus}</TableCell>
                    <TableCell>
                      {row.materialCode} {row.materialName}
                    </TableCell>
                    <TableCell>
                      {row.lineSideWarehouseName || '默认/未指定'}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(row.issuedQty)}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(row.returnedQty)}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(row.backflushQty)}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(row.consumedByCompletionQty)}
                    </TableCell>
                    <TableCell className="text-right">
                      {formatQty(row.scrapQty)}
                    </TableCell>
                    <TableCell className="text-right font-semibold">
                      {formatQty(row.wipQty)} {row.uomName}
                    </TableCell>
                    <TableCell>
                      {row.isEquationBalanced ? (
                        <Badge variant="success">平衡</Badge>
                      ) : (
                        <Badge variant="destructive">异常</Badge>
                      )}
                    </TableCell>
                    <TableCell className="text-right">
                      <Button
                        type="button"
                        size="sm"
                        variant="ghost"
                        onClick={() => setSummaryWoId(row.workOrderId)}
                      >
                        <Eye className="mr-1 h-3.5 w-3.5" />
                        平衡对账
                      </Button>
                    </TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </CardContent>
      </Card>

      {/* 工单 WIP 平衡对账抽屉 */}
      <Sheet
        open={Boolean(summaryWoId)}
        onOpenChange={(open) => !open && setSummaryWoId(null)}
      >
        <SheetContent className="w-full sm:max-w-3xl overflow-y-auto">
          <SheetHeader>
            <SheetTitle>
              工单在制平衡对账：{summaryQuery.data?.woNo ?? ''}
            </SheetTitle>
            <SheetDescription>
              展示线边库在制、各工序在制及领料/完工/报废投入产出平衡核对结果。
            </SheetDescription>
          </SheetHeader>

          {summaryQuery.data ? (
            <div className="mt-4 space-y-4">
              <Alert
                variant={
                  summaryQuery.data.isBalanced ? 'default' : 'destructive'
                }
              >
                {summaryQuery.data.isBalanced ? (
                  <CheckCircle2 className="h-4 w-4 text-emerald-600" />
                ) : (
                  <AlertTriangle className="h-4 w-4" />
                )}
                <AlertTitle>
                  {summaryQuery.data.isBalanced ? '投入产出平衡通过' : '发现平衡差异'}
                </AlertTitle>
                <AlertDescription>
                  {summaryQuery.data.balanceCheckMessage}（当前工单总在制：
                  {formatQty(summaryQuery.data.totalWipQty)}）
                </AlertDescription>
              </Alert>

              <Tabs defaultValue="ops">
                <TabsList>
                  <TabsTrigger value="ops">工序在制汇总</TabsTrigger>
                  <TabsTrigger value="lineside">线边库在制</TabsTrigger>
                  <TabsTrigger value="ledgers">在制流水</TabsTrigger>
                </TabsList>

                <TabsContent value="ops" className="mt-3">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>工序号</TableHead>
                        <TableHead>工序名称</TableHead>
                        <TableHead className="text-right">接收</TableHead>
                        <TableHead className="text-right">良品</TableHead>
                        <TableHead className="text-right">不良</TableHead>
                        <TableHead className="text-right">报废</TableHead>
                        <TableHead className="text-right">工序在制</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {summaryQuery.data.operationWip.map((op) => (
                        <TableRow key={op.workOrderOperationId}>
                          <TableCell>{op.stepSeq}</TableCell>
                          <TableCell>{op.operationName}</TableCell>
                          <TableCell className="text-right">
                            {formatQty(op.inQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(op.goodQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(op.ngQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(op.scrapQty)}
                          </TableCell>
                          <TableCell className="text-right font-semibold">
                            {formatQty(op.operationWipQty)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TabsContent>

                <TabsContent value="lineside" className="mt-3">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>线边仓</TableHead>
                        <TableHead className="text-right">领料</TableHead>
                        <TableHead className="text-right">退料</TableHead>
                        <TableHead className="text-right">倒扣</TableHead>
                        <TableHead className="text-right">完工核销</TableHead>
                        <TableHead className="text-right">报废</TableHead>
                        <TableHead className="text-right">在制余额</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {summaryQuery.data.lineSideSummary.map((ls) => (
                        <TableRow key={ls.lineSideWarehouseId}>
                          <TableCell>{ls.warehouseName}</TableCell>
                          <TableCell className="text-right">
                            {formatQty(ls.issuedQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(ls.returnedQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(ls.backflushQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(ls.consumedByCompletionQty)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(ls.scrapQty)}
                          </TableCell>
                          <TableCell className="text-right font-semibold">
                            {formatQty(ls.wipQty)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TabsContent>

                <TabsContent value="ledgers" className="mt-3">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>变动类型</TableHead>
                        <TableHead>物料</TableHead>
                        <TableHead>来源单据</TableHead>
                        <TableHead className="text-right">变动量</TableHead>
                        <TableHead className="text-right">结余</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {(ledgersQuery.data?.items ?? []).map((lg) => (
                        <TableRow key={lg.id}>
                          <TableCell>{lg.moveType}</TableCell>
                          <TableCell>
                            {lg.materialCode} {lg.materialName}
                          </TableCell>
                          <TableCell>{lg.sourceNo || lg.sourcePage}</TableCell>
                          <TableCell className="text-right">
                            {lg.qtyDelta > 0
                              ? `+${formatQty(lg.qtyDelta)}`
                              : formatQty(lg.qtyDelta)}
                          </TableCell>
                          <TableCell className="text-right">
                            {formatQty(lg.wipAfter)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TabsContent>
              </Tabs>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}

export default MesWipPage;
