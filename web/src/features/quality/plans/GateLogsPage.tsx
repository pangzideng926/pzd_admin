import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircle2,
  Plus,
  RefreshCw,
  Search,
  ShieldAlert,
  ShieldCheck,
  ShieldOff,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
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
import { Switch } from '@/components/ui/switch';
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
import {
  QMS_STAGE_OPTIONS,
  type GateLogDto,
  type GateOverrideDto,
  type QmsGateDecision,
  type QmsGateStage,
} from './types';

const DECISION_BADGE: Record<
  QmsGateDecision,
  { label: string; variant: 'success' | 'destructive' | 'warning' }
> = {
  Pass: { label: '放行 (Pass)', variant: 'success' },
  Blocked: { label: '拦截 (Blocked)', variant: 'destructive' },
  Bypassed: { label: '豁免 (Bypassed)', variant: 'warning' },
};

const GATE_STAGE_OPTIONS: Array<{ value: QmsGateStage; label: string }> = [
  ...QMS_STAGE_OPTIONS,
  { value: 'ALL', label: 'ALL 全部阶段' },
];

function formatDateTime(val?: string | null): string {
  if (!val) return '-';
  const dt = new Date(val);
  if (Number.isNaN(dt.getTime())) return val;
  return dt.toLocaleString('zh-CN', { hour12: false });
}

export function GateLogsPanel({ embedded = false }: { embedded?: boolean }) {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const canManage = hasPermission('qm:gate:manage');

  const [tab, setTab] = useState<'logs' | 'overrides'>('logs');
  const [stageFilter, setStageFilter] = useState('');
  const [decisionFilter, setDecisionFilter] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [logPage, setLogPage] = useState(1);
  const [overridePage, setOverridePage] = useState(1);
  const pageSize = 15;

  const [overrideDialogOpen, setOverrideDialogOpen] = useState(false);
  const [ovStage, setOvStage] = useState<QmsGateStage>('OQC');
  const [ovMaterialId, setOvMaterialId] = useState('');
  const [ovPartnerId, setOvPartnerId] = useState('');
  const [ovIsBypassed, setOvIsBypassed] = useState(true);
  const [ovReason, setOvReason] = useState('');

  const logsQuery = useQuery({
    queryKey: [
      'qms-gate-logs',
      stageFilter,
      decisionFilter,
      appliedKeyword,
      logPage,
    ],
    queryFn: () =>
      qmsEngineApi.getLogs({
        page: logPage,
        pageSize,
        ...(stageFilter ? { stage: stageFilter } : {}),
        ...(decisionFilter ? { decision: decisionFilter } : {}),
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
  });

  const overridesQuery = useQuery({
    queryKey: ['qms-gate-overrides', stageFilter, overridePage],
    queryFn: () =>
      qmsEngineApi.getOverrides({
        page: overridePage,
        pageSize,
        ...(stageFilter ? { stage: stageFilter } : {}),
      }),
    enabled: tab === 'overrides',
  });

  const createOverrideMutation = useMutation({
    mutationFn: () =>
      qmsEngineApi.createOverride({
        stage: ovStage,
        materialId: ovMaterialId.trim() ? ovMaterialId.trim() : null,
        partnerId: ovPartnerId.trim() ? ovPartnerId.trim() : null,
        isBypassed: ovIsBypassed,
        reason: ovReason.trim() || null,
        status: 1,
      }),
    onSuccess: async () => {
      toast.success('已保存质量门禁豁免开关');
      setOverrideDialogOpen(false);
      setOvMaterialId('');
      setOvPartnerId('');
      setOvReason('');
      await queryClient.invalidateQueries({ queryKey: ['qms-gate-overrides'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '保存豁免配置失败');
    },
  });

  const deleteOverrideMutation = useMutation({
    mutationFn: (id: string) => qmsEngineApi.deleteOverride(id),
    onSuccess: async () => {
      toast.success('已删除门禁豁免配置');
      await queryClient.invalidateQueries({ queryKey: ['qms-gate-overrides'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除豁免配置失败');
    },
  });

  const logsData = logsQuery.data;
  const logItems: GateLogDto[] = logsData?.items ?? [];
  const logTotalPages = Math.max(1, Math.ceil((logsData?.total ?? 0) / pageSize));

  const ovData = overridesQuery.data;
  const ovItems: GateOverrideDto[] = ovData?.items ?? [];
  const ovTotalPages = Math.max(1, Math.ceil((ovData?.total ?? 0) / pageSize));

  return (
    <div className="space-y-6">
      {!embedded ? (
        <PageHeader
          title="质量门禁与审计日志"
          subtitle="统一管理 IQC / IPQC / FQC / OQC 质量门禁按物料或往来单位豁免开关，并全量留痕每次门禁判定。"
          actions={
            <div className="flex items-center gap-2">
              {canManage ? (
                <Button
                  type="button"
                  size="sm"
                  onClick={() => setOverrideDialogOpen(true)}
                >
                  <Plus className="mr-1.5 h-3.5 w-3.5" />
                  新增门禁豁免
                </Button>
              ) : null}
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => {
                  void logsQuery.refetch();
                  void overridesQuery.refetch();
                }}
              >
                <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
                刷新
              </Button>
            </div>
          }
        />
      ) : null}

      <Tabs
        value={tab}
        onValueChange={(v) => setTab(v as 'logs' | 'overrides')}
      >
        <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
          <TabsList>
            <TabsTrigger value="logs" className="gap-1.5">
              <ShieldCheck className="h-3.5 w-3.5" />
              门禁审计日志
            </TabsTrigger>
            <TabsTrigger value="overrides" className="gap-1.5">
              <ShieldOff className="h-3.5 w-3.5" />
              物料 / 客户豁免开关
            </TabsTrigger>
          </TabsList>

          {embedded && canManage ? (
            <Button
              type="button"
              size="sm"
              onClick={() => setOverrideDialogOpen(true)}
            >
              <Plus className="mr-1.5 h-3.5 w-3.5" />
              新增门禁豁免
            </Button>
          ) : null}
        </div>

        <TabsContent value="logs" className="space-y-4">
          <Card>
            <CardHeader className="pb-3">
              <div className="flex flex-col gap-3 md:flex-row md:items-center">
                <div className="w-full md:w-44">
                  <SimpleSelect
                    aria-label="筛选门禁阶段"
                    value={stageFilter}
                    onValueChange={(v) => {
                      setStageFilter(v);
                      setLogPage(1);
                    }}
                    allowClear
                    clearLabel="全部阶段"
                    options={QMS_STAGE_OPTIONS}
                  />
                </div>
                <div className="w-full md:w-44">
                  <SimpleSelect
                    aria-label="筛选判定结果"
                    value={decisionFilter}
                    onValueChange={(v) => {
                      setDecisionFilter(v);
                      setLogPage(1);
                    }}
                    allowClear
                    clearLabel="全部判定"
                    options={[
                      { value: 'Pass', label: '放行 (Pass)' },
                      { value: 'Blocked', label: '拦截 (Blocked)' },
                      { value: 'Bypassed', label: '豁免 (Bypassed)' },
                    ]}
                  />
                </div>
                <div className="flex flex-1 gap-2">
                  <Input
                    placeholder="搜索来源单号、豁免原因或详情..."
                    value={keywordInput}
                    onChange={(e) => setKeywordInput(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        setAppliedKeyword(keywordInput.trim());
                        setLogPage(1);
                      }
                    }}
                  />
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => {
                      setAppliedKeyword(keywordInput.trim());
                      setLogPage(1);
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
                    <TableHead>评估时间</TableHead>
                    <TableHead>阶段</TableHead>
                    <TableHead>判定</TableHead>
                    <TableHead>来源单据</TableHead>
                    <TableHead>物料</TableHead>
                    <TableHead>往来单位</TableHead>
                    <TableHead>方案/原因</TableHead>
                    <TableHead>详情</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {logItems.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={8}
                        className="py-8 text-center text-sm text-muted-foreground"
                      >
                        暂无质量门禁审计记录
                      </TableCell>
                    </TableRow>
                  ) : (
                    logItems.map((log) => {
                      const badge = DECISION_BADGE[log.decision] ?? {
                        label: log.decision,
                        variant: 'warning' as const,
                      };
                      return (
                        <TableRow key={log.id}>
                          <TableCell className="whitespace-nowrap text-xs text-muted-foreground">
                            {formatDateTime(log.evaluatedAt)}
                          </TableCell>
                          <TableCell>
                            <Badge variant="outline">{log.stage}</Badge>
                          </TableCell>
                          <TableCell>
                            <Badge variant={badge.variant}>
                              {log.decision === 'Blocked' ? (
                                <ShieldAlert className="h-3 w-3" />
                              ) : (
                                <CheckCircle2 className="h-3 w-3" />
                              )}
                              {badge.label}
                            </Badge>
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {log.sourceNo || log.sourcePage || '-'}
                          </TableCell>
                          <TableCell className="text-xs">
                            {log.materialCode
                              ? `${log.materialCode} ${log.materialName ?? ''}`
                              : log.materialId}
                          </TableCell>
                          <TableCell className="text-xs">
                            {log.partnerName || log.partnerId || '-'}
                          </TableCell>
                          <TableCell className="text-xs">
                            {log.bypassReason || log.planCode || '-'}
                          </TableCell>
                          <TableCell className="max-w-xs truncate text-xs text-muted-foreground">
                            {log.detailMessage || '-'}
                          </TableCell>
                        </TableRow>
                      );
                    })
                  )}
                </TableBody>
              </Table>
              <div className="flex items-center justify-between border-t px-4 py-3 text-xs text-muted-foreground">
                <span>共 {logsData?.total ?? 0} 条记录</span>
                <div className="flex items-center gap-2">
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={logPage <= 1}
                    onClick={() => setLogPage((p) => Math.max(1, p - 1))}
                  >
                    上一页
                  </Button>
                  <span>
                    {logPage} / {logTotalPages}
                  </span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={logPage >= logTotalPages}
                    onClick={() =>
                      setLogPage((p) => Math.min(logTotalPages, p + 1))
                    }
                  >
                    下一页
                  </Button>
                </div>
              </div>
            </CardContent>
          </Card>
        </TabsContent>

        <TabsContent value="overrides" className="space-y-4">
          <Card>
            <CardHeader>
              <CardTitle className="text-base">
                按物料 / 客户门禁豁免配置
              </CardTitle>
            </CardHeader>
            <CardContent className="p-0">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>阶段</TableHead>
                    <TableHead>物料</TableHead>
                    <TableHead>往来单位（供应商/客户）</TableHead>
                    <TableHead>门禁动作</TableHead>
                    <TableHead>豁免原因</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {ovItems.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={7}
                        className="py-8 text-center text-sm text-muted-foreground"
                      >
                        暂无物料/往来单位级门禁豁免配置
                      </TableCell>
                    </TableRow>
                  ) : (
                    ovItems.map((ov) => (
                      <TableRow key={ov.id}>
                        <TableCell>
                          <Badge variant="outline">{ov.stage}</Badge>
                        </TableCell>
                        <TableCell className="text-xs">
                          {ov.materialCode
                            ? `${ov.materialCode} ${ov.materialName ?? ''}`
                            : ov.materialId || '（全部物料）'}
                        </TableCell>
                        <TableCell className="text-xs">
                          {ov.partnerName || ov.partnerId || '（全部往来单位）'}
                        </TableCell>
                        <TableCell>
                          <Badge variant={ov.isBypassed ? 'warning' : 'info'}>
                            {ov.isBypassed ? '关闭门禁（豁免）' : '强制校验'}
                          </Badge>
                        </TableCell>
                        <TableCell className="text-xs">
                          {ov.reason || '-'}
                        </TableCell>
                        <TableCell>
                          <Badge variant={ov.status === 1 ? 'success' : 'secondary'}>
                            {ov.status === 1 ? '启用' : '停用'}
                          </Badge>
                        </TableCell>
                        <TableCell className="text-right">
                          {canManage ? (
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              onClick={() => deleteOverrideMutation.mutate(ov.id)}
                            >
                              <Trash2 className="h-3.5 w-3.5 text-destructive" />
                            </Button>
                          ) : null}
                        </TableCell>
                      </TableRow>
                    ))
                  )}
                </TableBody>
              </Table>
              <div className="flex items-center justify-between border-t px-4 py-3 text-xs text-muted-foreground">
                <span>共 {ovData?.total ?? 0} 条配置</span>
                <div className="flex items-center gap-2">
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={overridePage <= 1}
                    onClick={() => setOverridePage((p) => Math.max(1, p - 1))}
                  >
                    上一页
                  </Button>
                  <span>
                    {overridePage} / {ovTotalPages}
                  </span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={overridePage >= ovTotalPages}
                    onClick={() =>
                      setOverridePage((p) => Math.min(ovTotalPages, p + 1))
                    }
                  >
                    下一页
                  </Button>
                </div>
              </div>
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>

      <Dialog open={overrideDialogOpen} onOpenChange={setOverrideDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>新增质量门禁豁免开关</DialogTitle>
            <DialogDescription>
              支持按指定物料、客户/供应商或组合维度关闭对应阶段质量门禁（写入 qm_gate_override）。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="ov-stage">适用阶段</Label>
              <SimpleSelect
                id="ov-stage"
                aria-label="豁免阶段"
                value={ovStage}
                onValueChange={(v) => setOvStage(v as QmsGateStage)}
                options={GATE_STAGE_OPTIONS}
              />
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="ov-material-id">物料 ID（选填）</Label>
                <Input
                  id="ov-material-id"
                  placeholder="留空表示适用全部物料"
                  value={ovMaterialId}
                  onChange={(e) => setOvMaterialId(e.target.value)}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="ov-partner-id">往来单位 ID（选填）</Label>
                <Input
                  id="ov-partner-id"
                  placeholder="留空表示适用全部客户/供应商"
                  value={ovPartnerId}
                  onChange={(e) => setOvPartnerId(e.target.value)}
                />
              </div>
            </div>
            <div className="flex items-center justify-between rounded-md border p-3">
              <div>
                <div className="text-sm font-medium">关闭门禁（允许免检豁免放行）</div>
                <div className="text-xs text-muted-foreground">
                  开启后对应单据流转将被记录为 Bypassed 并放行
                </div>
              </div>
              <Switch
                checked={ovIsBypassed}
                onCheckedChange={setOvIsBypassed}
                aria-label="是否豁免"
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="ov-reason">豁免原因说明</Label>
              <Textarea
                id="ov-reason"
                rows={3}
                placeholder="例如：老客户长期免检协议 / 紧急特批放行"
                value={ovReason}
                onChange={(e) => setOvReason(e.target.value)}
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => setOverrideDialogOpen(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={createOverrideMutation.isPending}
              onClick={() => createOverrideMutation.mutate()}
            >
              保存豁免开关
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default function GateLogsPage() {
  return <GateLogsPanel embedded={false} />;
}
