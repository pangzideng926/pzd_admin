import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { GitFork, Search } from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { mesBomApi, mesMasterDataApi } from './api';

function formatQty(val: number): string {
  if (!Number.isFinite(val)) return '0';
  return Number.isInteger(val) ? String(val) : val.toFixed(4).replace(/\.?0+$/, '');
}

export function BomExplodePage() {
  const [selectedBomId, setSelectedBomId] = useState('');
  const [requestQty, setRequestQty] = useState('1');
  const [asOfDate, setAsOfDate] = useState('');
  const [submittedExplode, setSubmittedExplode] = useState<{
    bomId: string;
    qty: number;
    asOfDate?: string;
  } | null>(null);

  const [whereUsedMaterialId, setWhereUsedMaterialId] = useState('');

  const bomsQuery = useQuery({
    queryKey: ['mes-bom-options'],
    queryFn: () => mesMasterDataApi.listBoms(),
  });

  const materialsQuery = useQuery({
    queryKey: ['mes-bom-materials'],
    queryFn: () => mesMasterDataApi.listMaterials(),
  });

  const explodeQuery = useQuery({
    queryKey: ['mes-bom-explode', submittedExplode],
    queryFn: () =>
      mesBomApi.explode(
        submittedExplode!.bomId,
        submittedExplode!.qty,
        submittedExplode!.asOfDate,
      ),
    enabled: Boolean(submittedExplode?.bomId),
  });

  const whereUsedQuery = useQuery({
    queryKey: ['mes-bom-where-used', whereUsedMaterialId],
    queryFn: () => mesBomApi.whereUsed(whereUsedMaterialId, true),
    enabled: Boolean(whereUsedMaterialId),
  });

  const materialMap = new Map(
    (materialsQuery.data ?? []).map((m) => [m.id, m]),
  );

  return (
    <div className="space-y-6">
      <PageHeader
        title="BOM 多级展开与反查"
        subtitle="按指定生产数量与基准日期执行多级 BOM 展开（含损耗与替代料），以及子件反查（Where-Used）。"
      />

      <Tabs defaultValue="explode">
        <TabsList>
          <TabsTrigger value="explode" className="gap-1.5">
            <GitFork className="h-3.5 w-3.5" />
            多级展开查询
          </TabsTrigger>
          <TabsTrigger value="where-used" className="gap-1.5">
            <Search className="h-3.5 w-3.5" />
            物料反查（Where-Used）
          </TabsTrigger>
        </TabsList>

        <TabsContent value="explode" className="space-y-4 pt-2">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-wrap items-end gap-3">
                <div className="w-64 space-y-1">
                  <Label className="text-xs font-semibold">选择 BOM</Label>
                  <SimpleSelect
                    aria-label="选择BOM"
                    value={selectedBomId}
                    onValueChange={setSelectedBomId}
                    options={(bomsQuery.data ?? []).map((b) => {
                      const mat = materialMap.get(b.parentMaterialId);
                      return {
                        value: b.id,
                        label: `${mat ? `${mat.code} ${mat.name}` : b.parentMaterialId} · ${b.bomVersion}`,
                      };
                    })}
                    placeholder="请选择 BOM 版本"
                  />
                </div>
                <div className="w-32 space-y-1">
                  <Label htmlFor="bom-explode-qty" className="text-xs font-semibold">
                    展开数量
                  </Label>
                  <Input
                    id="bom-explode-qty"
                    type="number"
                    min="0.0001"
                    step="any"
                    value={requestQty}
                    onChange={(e) => setRequestQty(e.target.value)}
                  />
                </div>
                <div className="w-40 space-y-1">
                  <Label htmlFor="bom-explode-date" className="text-xs">
                    生效基准日期
                  </Label>
                  <Input
                    id="bom-explode-date"
                    type="date"
                    value={asOfDate}
                    onChange={(e) => setAsOfDate(e.target.value)}
                  />
                </div>
                <Button
                  type="button"
                  disabled={!selectedBomId || !(Number(requestQty) > 0)}
                  onClick={() =>
                    setSubmittedExplode({
                      bomId: selectedBomId,
                      qty: Number(requestQty) || 1,
                      ...(asOfDate ? { asOfDate } : {}),
                    })
                  }
                >
                  展开计算
                </Button>
              </div>
            </CardHeader>

            <CardContent className="space-y-4">
              {explodeQuery.isLoading ? (
                <Skeleton className="h-44 w-full" />
              ) : explodeQuery.isError ? (
                <Alert variant="destructive">
                  <AlertTitle>BOM 展开失败</AlertTitle>
                  <AlertDescription>
                    {explodeQuery.error instanceof Error
                      ? explodeQuery.error.message
                      : '请稍后重试'}
                  </AlertDescription>
                </Alert>
              ) : explodeQuery.data ? (
                <>
                  <div className="text-xs text-muted-foreground">
                    父件：
                    <span className="font-semibold text-foreground">
                      {explodeQuery.data.parentMaterialCode}{' '}
                      {explodeQuery.data.parentMaterialName}
                    </span>
                    {' · '}版本 {explodeQuery.data.bomVersion} · 展开基数{' '}
                    {formatQty(explodeQuery.data.requestQty)}
                  </div>

                  <div className="overflow-x-auto rounded-lg border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>层级 / 路径</TableHead>
                          <TableHead>父件</TableHead>
                          <TableHead>子件</TableHead>
                          <TableHead className="text-right">单位用量</TableHead>
                          <TableHead className="text-right">损耗率</TableHead>
                          <TableHead className="text-right">净需求</TableHead>
                          <TableHead className="text-right">毛需求</TableHead>
                          <TableHead>发料方式</TableHead>
                          <TableHead>替代料</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {explodeQuery.data.items.map((item) => (
                          <TableRow key={`${item.path}-${item.lineId}`}>
                            <TableCell className="font-mono text-xs">
                              L{item.level} ({item.path})
                            </TableCell>
                            <TableCell className="text-xs text-muted-foreground">
                              {item.parentMaterialCode}
                            </TableCell>
                            <TableCell>
                              <div className="text-xs font-medium">
                                {item.childMaterialName}
                              </div>
                              <div className="text-[11px] text-muted-foreground">
                                {item.childMaterialCode}
                              </div>
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(item.unitQty)} {item.uomName}
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {(item.scrapRate * 100).toFixed(1)}%
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(item.netQty)}
                            </TableCell>
                            <TableCell className="text-right font-semibold tabular-nums text-xs">
                              {formatQty(item.grossQty)}
                            </TableCell>
                            <TableCell>
                              <Badge
                                variant={
                                  item.issueMode === 'backflush'
                                    ? 'indigo'
                                    : 'secondary'
                                }
                              >
                                {item.issueMode === 'backflush' ? '倒扣' : '领料'}
                              </Badge>
                            </TableCell>
                            <TableCell className="text-xs text-muted-foreground">
                              {item.substitutes.length > 0
                                ? item.substitutes
                                    .map(
                                      (s) =>
                                        `${s.substituteMaterialCode}(${formatQty(s.substituteQty)})`,
                                    )
                                    .join(', ')
                                : '-'}
                            </TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>

                  {explodeQuery.data.summary.length > 0 ? (
                    <div className="space-y-2">
                      <div className="text-xs font-semibold">末级物料汇总需求</div>
                      <div className="overflow-x-auto rounded-lg border">
                        <Table>
                          <TableHeader>
                            <TableRow>
                              <TableHead>物料编码</TableHead>
                              <TableHead>物料名称</TableHead>
                              <TableHead className="text-right">合计净需求</TableHead>
                              <TableHead className="text-right">合计毛需求</TableHead>
                            </TableRow>
                          </TableHeader>
                          <TableBody>
                            {explodeQuery.data.summary.map((s) => (
                              <TableRow key={s.materialId}>
                                <TableCell className="font-mono text-xs">
                                  {s.materialCode}
                                </TableCell>
                                <TableCell className="text-xs">
                                  {s.materialName}
                                </TableCell>
                                <TableCell className="text-right tabular-nums text-xs">
                                  {formatQty(s.totalNetQty)} {s.uomName}
                                </TableCell>
                                <TableCell className="text-right font-semibold tabular-nums text-xs">
                                  {formatQty(s.totalGrossQty)} {s.uomName}
                                </TableCell>
                              </TableRow>
                            ))}
                          </TableBody>
                        </Table>
                      </div>
                    </div>
                  ) : null}
                </>
              ) : (
                <div className="rounded-lg border border-dashed py-10 text-center text-xs text-muted-foreground">
                  请选择 BOM 并点击「展开计算」查看多级展开明细
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>

        <TabsContent value="where-used" className="space-y-4 pt-2">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex items-end gap-3">
                <div className="w-72 space-y-1">
                  <Label className="text-xs font-semibold">子件 / 替代料物料</Label>
                  <SimpleSelect
                    aria-label="选择反查物料"
                    value={whereUsedMaterialId}
                    onValueChange={setWhereUsedMaterialId}
                    options={(materialsQuery.data ?? []).map((m) => ({
                      value: m.id,
                      label: `${m.code} - ${m.name}`,
                    }))}
                    placeholder="请选择要反查的物料"
                  />
                </div>
              </div>
            </CardHeader>
            <CardContent>
              {whereUsedQuery.isLoading ? (
                <Skeleton className="h-36 w-full" />
              ) : whereUsedQuery.isError ? (
                <Alert variant="destructive">
                  <AlertTitle>反查失败</AlertTitle>
                  <AlertDescription>
                    {whereUsedQuery.error instanceof Error
                      ? whereUsedQuery.error.message
                      : '请稍后重试'}
                  </AlertDescription>
                </Alert>
              ) : whereUsedMaterialId ? (
                (whereUsedQuery.data ?? []).length === 0 ? (
                  <div className="rounded-lg border border-dashed py-10 text-center text-xs text-muted-foreground">
                    未找到引用该物料的 BOM
                  </div>
                ) : (
                  <div className="overflow-x-auto rounded-lg border">
                    <Table>
                      <TableHeader>
                        <TableRow>
                          <TableHead>层级</TableHead>
                          <TableHead>父件物料</TableHead>
                          <TableHead>BOM 版本</TableHead>
                          <TableHead>引用类型</TableHead>
                          <TableHead>对应子件</TableHead>
                          <TableHead className="text-right">用量</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody>
                        {(whereUsedQuery.data ?? []).map((row, idx) => (
                          <TableRow key={`${row.bomLineId}-${idx}`}>
                            <TableCell className="font-mono text-xs">
                              L{row.level}
                            </TableCell>
                            <TableCell className="text-xs font-medium">
                              {row.parentMaterialCode} · {row.parentMaterialName}
                            </TableCell>
                            <TableCell className="text-xs">
                              {row.bomVersion}
                            </TableCell>
                            <TableCell>
                              <Badge
                                variant={
                                  row.usageType === 'substitute'
                                    ? 'warning'
                                    : 'secondary'
                                }
                              >
                                {row.usageType === 'substitute'
                                  ? '替代料'
                                  : '主料'}
                              </Badge>
                            </TableCell>
                            <TableCell className="text-xs text-muted-foreground">
                              {row.childMaterialCode} · {row.childMaterialName}
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(row.qty)}
                            </TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>
                )
              ) : (
                <div className="rounded-lg border border-dashed py-10 text-center text-xs text-muted-foreground">
                  请选择物料执行 BOM 反查
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>
    </div>
  );
}

export default BomExplodePage;
