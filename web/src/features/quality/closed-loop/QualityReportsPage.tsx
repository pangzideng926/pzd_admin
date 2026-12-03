import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  BarChart3,
  CheckCircle2,
  RefreshCw,
  ShieldAlert,
  TrendingUp,
} from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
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
import { qmsClosedLoopApi } from './api';
import { NC_STAGE_OPTIONS, type QmsTrendGranularity } from './types';

function defaultDateRange() {
  const end = new Date();
  const start = new Date();
  start.setDate(start.getDate() - 30);
  return {
    startDate: start.toISOString().slice(0, 10),
    endDate: end.toISOString().slice(0, 10),
  };
}

export function QualityReportsPage() {
  const initialRange = useMemo(() => defaultDateRange(), []);
  const [draft, setDraft] = useState({
    startDate: initialRange.startDate,
    endDate: initialRange.endDate,
    stage: '',
    granularity: 'day' as QmsTrendGranularity,
  });
  const [applied, setApplied] = useState(draft);

  const queryParams = useMemo(
    () => ({
      startDate: applied.startDate || undefined,
      endDate: applied.endDate || undefined,
      stage: applied.stage || undefined,
      granularity: applied.granularity,
    }),
    [applied],
  );

  const summaryQuery = useQuery({
    queryKey: ['qms-report-summary', queryParams],
    queryFn: () => qmsClosedLoopApi.getReportSummary(queryParams),
  });

  const paretoQuery = useQuery({
    queryKey: ['qms-report-pareto', queryParams],
    queryFn: () => qmsClosedLoopApi.getReportPareto(queryParams),
  });

  const trendQuery = useQuery({
    queryKey: ['qms-report-trend', queryParams],
    queryFn: () => qmsClosedLoopApi.getReportTrend(queryParams),
  });

  const summary = summaryQuery.data;
  const pareto = paretoQuery.data;
  const trend = trendQuery.data;
  const maxParetoQty = Math.max(
    1,
    ...(pareto?.items.map((x) => x.defectQty) ?? [0]),
  );

  return (
    <div className="space-y-6">
      <PageHeader
        title="质量统计报表：合格率、不良帕累托与趋势"
        subtitle="按检验阶段与时间区间对账统计批次/数量合格率、不良帕累托（累计占比 0~100%）与时间趋势。"
        actions={
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => {
              void summaryQuery.refetch();
              void paretoQuery.refetch();
              void trendQuery.refetch();
            }}
          >
            <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
            刷新报表
          </Button>
        }
      />

      {/* 筛选栏 */}
      <Card>
        <CardContent className="pt-5">
          <div className="flex flex-wrap items-end gap-3">
            <div className="space-y-1.5">
              <Label htmlFor="qr-start">开始日期</Label>
              <Input
                id="qr-start"
                type="date"
                value={draft.startDate}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, startDate: e.target.value }))
                }
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="qr-end">结束日期</Label>
              <Input
                id="qr-end"
                type="date"
                value={draft.endDate}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, endDate: e.target.value }))
                }
              />
            </div>
            <div className="w-44 space-y-1.5">
              <Label htmlFor="qr-stage">质量阶段</Label>
              <SimpleSelect
                id="qr-stage"
                aria-label="质量阶段"
                value={draft.stage}
                onValueChange={(v) => setDraft((d) => ({ ...d, stage: v }))}
                placeholder="全部阶段"
                options={[
                  { value: '', label: '全部阶段' },
                  ...NC_STAGE_OPTIONS,
                ]}
              />
            </div>
            <div className="w-36 space-y-1.5">
              <Label htmlFor="qr-granularity">趋势粒度</Label>
              <SimpleSelect
                id="qr-granularity"
                aria-label="趋势粒度"
                value={draft.granularity}
                onValueChange={(v) =>
                  setDraft((d) => ({
                    ...d,
                    granularity: v as QmsTrendGranularity,
                  }))
                }
                options={[
                  { value: 'day', label: '按日 (Day)' },
                  { value: 'week', label: '按周 (Week)' },
                  { value: 'month', label: '按月 (Month)' },
                ]}
              />
            </div>
            <Button type="button" onClick={() => setApplied(draft)}>
              查询统计
            </Button>
          </div>
        </CardContent>
      </Card>

      {/* KPI 卡片 */}
      <div className="grid gap-4 sm:grid-cols-4">
        <Card>
          <CardContent className="pt-5">
            <div className="text-xs text-muted-foreground">批次合格率</div>
            <div
              data-testid="kpi-lot-pass-rate"
              className="mt-1 text-2xl font-bold tabular-nums text-emerald-600"
            >
              {summary?.overallLotPassRate ?? 0}%
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              合格 {summary?.totalPassedLots ?? 0} / 总批{' '}
              {summary?.totalInspectionLots ?? 0}
            </div>
          </CardContent>
        </Card>
        <Card>
          <CardContent className="pt-5">
            <div className="text-xs text-muted-foreground">数量合格率</div>
            <div
              data-testid="kpi-qty-pass-rate"
              className="mt-1 text-2xl font-bold tabular-nums text-primary"
            >
              {summary?.overallQtyPassRate ?? 0}%
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              合格 {summary?.totalQualifiedQty ?? 0} / 检验{' '}
              {summary?.totalInspectQty ?? 0}
            </div>
          </CardContent>
        </Card>
        <Card>
          <CardContent className="pt-5">
            <div className="text-xs text-muted-foreground">质量异常 (NC)</div>
            <div
              data-testid="kpi-nc-count"
              className="mt-1 text-2xl font-bold tabular-nums text-rose-600"
            >
              {summary?.totalNcCount ?? 0}
            </div>
            <div className="mt-1 text-xs text-muted-foreground">
              不良总数 {summary?.totalNcDefectQty ?? 0}
            </div>
          </CardContent>
        </Card>
        <Card>
          <CardContent className="pt-5">
            <div className="text-xs text-muted-foreground">NC 闭环情况</div>
            <div className="mt-1 flex items-center gap-2 text-lg font-bold tabular-nums">
              <span className="text-amber-600">
                待闭环 {summary?.openNcCount ?? 0}
              </span>
              <span className="text-muted-foreground">/</span>
              <span className="text-emerald-600">
                已关闭 {summary?.closedNcCount ?? 0}
              </span>
            </div>
          </CardContent>
        </Card>
      </div>

      {/* 分阶段合格率与异常对账 */}
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <CheckCircle2 className="h-4 w-4 text-primary" />
            分阶段质量合格率与 NC 对账明细
          </CardTitle>
        </CardHeader>
        <CardContent>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>质量阶段</TableHead>
                <TableHead className="text-right">检验批(合格/总)</TableHead>
                <TableHead className="text-right">批次合格率</TableHead>
                <TableHead className="text-right">检验数量</TableHead>
                <TableHead className="text-right">检验不合格数</TableHead>
                <TableHead className="text-right">NC 单数</TableHead>
                <TableHead className="text-right">NC 不良数量</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {(summary?.stages ?? []).map((st) => (
                <TableRow key={st.stage}>
                  <TableCell className="font-medium">{st.stage}</TableCell>
                  <TableCell className="text-right tabular-nums">
                    {st.passedLots} / {st.inspectionLots}
                  </TableCell>
                  <TableCell className="text-right tabular-nums">
                    {st.lotPassRate}%
                  </TableCell>
                  <TableCell className="text-right tabular-nums">
                    {st.inspectQty}
                  </TableCell>
                  <TableCell className="text-right tabular-nums">
                    {st.unqualifiedQty}
                  </TableCell>
                  <TableCell className="text-right tabular-nums">
                    {st.ncCount}
                  </TableCell>
                  <TableCell className="text-right tabular-nums font-medium">
                    {st.ncDefectQty}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </CardContent>
      </Card>

      {/* 不良帕累托 (Pareto) */}
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <BarChart3 className="h-4 w-4 text-rose-600" />
            不良帕累托分析 (Pareto)
          </CardTitle>
        </CardHeader>
        <CardContent className="space-y-4">
          {pareto && pareto.items.length > 0 ? (
            <>
              <div className="space-y-2">
                {pareto.items.map((item) => {
                  const barWidth = Math.max(
                    4,
                    Math.round((item.defectQty / maxParetoQty) * 100),
                  );
                  return (
                    <div
                      key={`${item.defectCode}-${item.defectName}`}
                      className="space-y-1"
                    >
                      <div className="flex items-center justify-between text-xs">
                        <span className="font-medium">
                          {item.defectCode} · {item.defectName}
                        </span>
                        <span className="tabular-nums text-muted-foreground">
                          不良 {item.defectQty} ({item.sharePercent}%) · 累计{' '}
                          <strong className="text-foreground">
                            {item.cumulativePercent}%
                          </strong>
                        </span>
                      </div>
                      <div className="h-2.5 w-full overflow-hidden rounded-full bg-muted">
                        <div
                          className="h-full rounded-full bg-rose-500"
                          style={{ width: `${barWidth}%` }}
                        />
                      </div>
                    </div>
                  );
                })}
              </div>

              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>不良代码</TableHead>
                    <TableHead>不良名称</TableHead>
                    <TableHead className="text-right">NC 次数</TableHead>
                    <TableHead className="text-right">不良数量</TableHead>
                    <TableHead className="text-right">单项占比</TableHead>
                    <TableHead className="text-right">累计占比</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {pareto.items.map((item) => (
                    <TableRow key={`${item.defectCode}-${item.defectName}-row`}>
                      <TableCell className="font-medium">
                        {item.defectCode}
                      </TableCell>
                      <TableCell>{item.defectName}</TableCell>
                      <TableCell className="text-right tabular-nums">
                        {item.ncCount}
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        {item.defectQty}
                      </TableCell>
                      <TableCell className="text-right tabular-nums">
                        {item.sharePercent}%
                      </TableCell>
                      <TableCell className="text-right tabular-nums font-medium">
                        <Badge
                          variant={
                            item.cumulativePercent <= 80
                              ? 'destructive'
                              : 'secondary'
                          }
                        >
                          {item.cumulativePercent}%
                        </Badge>
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </>
          ) : (
            <div className="flex h-24 items-center justify-center rounded-md border border-dashed text-sm text-muted-foreground">
              <ShieldAlert className="mr-2 h-4 w-4" />
              当前筛选条件内暂无 NC 不良记录
            </div>
          )}
        </CardContent>
      </Card>

      {/* 质量趋势 */}
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <TrendingUp className="h-4 w-4 text-primary" />
            质量合格率与 NC 趋势（粒度：{trend?.granularity ?? draft.granularity}）
          </CardTitle>
        </CardHeader>
        <CardContent>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>时间周期</TableHead>
                <TableHead className="text-right">检验批(合格/总)</TableHead>
                <TableHead className="text-right">批次合格率</TableHead>
                <TableHead className="text-right">检验数量</TableHead>
                <TableHead className="text-right">NC 单数</TableHead>
                <TableHead className="text-right">NC 不良数量</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {(trend?.points ?? []).length === 0 ? (
                <TableRow>
                  <TableCell
                    colSpan={6}
                    className="h-20 text-center text-muted-foreground"
                  >
                    暂无趋势数据
                  </TableCell>
                </TableRow>
              ) : (
                (trend?.points ?? []).map((pt) => (
                  <TableRow key={pt.periodKey}>
                    <TableCell className="font-medium">
                      {pt.periodKey}
                    </TableCell>
                    <TableCell className="text-right tabular-nums">
                      {pt.passedLots} / {pt.inspectionLots}
                    </TableCell>
                    <TableCell className="text-right tabular-nums">
                      {pt.lotPassRate}%
                    </TableCell>
                    <TableCell className="text-right tabular-nums">
                      {pt.inspectQty}
                    </TableCell>
                    <TableCell className="text-right tabular-nums">
                      {pt.ncCount}
                    </TableCell>
                    <TableCell className="text-right tabular-nums font-medium">
                      {pt.ncDefectQty}
                    </TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </CardContent>
      </Card>
    </div>
  );
}

export default QualityReportsPage;
