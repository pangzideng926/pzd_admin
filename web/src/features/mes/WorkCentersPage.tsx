import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CalendarClock, Factory, Plus, RefreshCw, Search, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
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
import { Textarea } from '@/components/ui/textarea';
import { mesMasterDataApi, mesWorkCenterApi } from './api';
import type { ShiftCalendarDto, WorkCenterDto } from './types';

const CENTER_TYPE_LABELS: Record<string, string> = {
  workshop: '车间',
  line: '产线',
  cell: '生产单元',
  station: '工位',
};

export function WorkCentersPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const canCreate = hasPermission('mes:work_center:create');
  const canDelete = hasPermission('mes:work_center:delete');

  const [activeTab, setActiveTab] = useState<'centers' | 'shifts'>('centers');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [centerTypeFilter, setCenterTypeFilter] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 15;

  const [createOpen, setCreateOpen] = useState(false);
  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [centerType, setCenterType] = useState('line');
  const [warehouseId, setWarehouseId] = useState('');
  const [dailyCapacityHours, setDailyCapacityHours] = useState('8');
  const [remark, setRemark] = useState('');

  const centersQuery = useQuery({
    queryKey: ['mes-work-centers', appliedKeyword, centerTypeFilter, page, pageSize],
    queryFn: () =>
      mesWorkCenterApi.getPage({
        page,
        pageSize,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(centerTypeFilter ? { centerType: centerTypeFilter } : {}),
      }),
    enabled: activeTab === 'centers',
  });

  const shiftsQuery = useQuery({
    queryKey: ['mes-shifts', appliedKeyword],
    queryFn: () =>
      mesWorkCenterApi.getShifts({
        page: 1,
        pageSize: 50,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
      }),
    enabled: activeTab === 'shifts',
  });

  const warehousesQuery = useQuery({
    queryKey: ['mes-wc-warehouses'],
    queryFn: () => mesMasterDataApi.listWarehouses(),
    enabled: createOpen,
  });

  const createMutation = useMutation({
    mutationFn: () =>
      mesWorkCenterApi.create({
        code: code.trim(),
        name: name.trim(),
        centerType,
        ...(warehouseId ? { warehouseId } : {}),
        dailyCapacityHours: Number(dailyCapacityHours) || 8,
        status: 1,
        ...(remark.trim() ? { remark: remark.trim() } : {}),
      }),
    onSuccess: async (created) => {
      toast.success(`工作中心「${created.name}」已创建`);
      setCreateOpen(false);
      setCode('');
      setName('');
      setRemark('');
      await queryClient.invalidateQueries({ queryKey: ['mes-work-centers'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '创建工作中心失败');
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => mesWorkCenterApi.remove(id),
    onSuccess: async () => {
      toast.success('工作中心已删除');
      await queryClient.invalidateQueries({ queryKey: ['mes-work-centers'] });
    },
    onError: (err) => {
      toast.error(err instanceof Error ? err.message : '删除工作中心失败');
    },
  });

  const centers = centersQuery.data?.items ?? [];
  const shifts = shiftsQuery.data?.items ?? [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="工作中心与班次日历"
        subtitle="维护车间/产线/单元/工位主数据、默认线边仓、标准产能工时及班次日历。"
        actions={
          <div className="flex items-center gap-2">
            {canCreate && activeTab === 'centers' ? (
              <Button
                type="button"
                size="sm"
                onClick={() => setCreateOpen(true)}
              >
                <Plus className="mr-1.5 h-3.5 w-3.5" />
                新增工作中心
              </Button>
            ) : null}
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() =>
                activeTab === 'centers'
                  ? centersQuery.refetch()
                  : shiftsQuery.refetch()
              }
            >
              <RefreshCw className="mr-1.5 h-3.5 w-3.5" />
              刷新
            </Button>
          </div>
        }
      />

      <Card>
        <CardHeader className="pb-3">
          <Tabs
            value={activeTab}
            onValueChange={(v) => setActiveTab(v as 'centers' | 'shifts')}
          >
            <div className="flex flex-col gap-3 md:flex-row md:items-center md:justify-between">
              <TabsList>
                <TabsTrigger value="centers" className="gap-1.5">
                  <Factory className="h-3.5 w-3.5" />
                  工作中心
                </TabsTrigger>
                <TabsTrigger value="shifts" className="gap-1.5">
                  <CalendarClock className="h-3.5 w-3.5" />
                  班次日历
                </TabsTrigger>
              </TabsList>

              <div className="flex flex-wrap items-center gap-2">
                {activeTab === 'centers' ? (
                  <div className="w-36">
                    <SimpleSelect
                      aria-label="类型筛选"
                      value={centerTypeFilter}
                      onValueChange={(v) => {
                        setCenterTypeFilter(v);
                        setPage(1);
                      }}
                      options={[
                        { value: 'workshop', label: '车间' },
                        { value: 'line', label: '产线' },
                        { value: 'cell', label: '生产单元' },
                        { value: 'station', label: '工位' },
                      ]}
                      allowClear
                      clearLabel="全部类型"
                      className="h-8 text-xs"
                    />
                  </div>
                ) : null}

                <div className="relative w-56">
                  <Search className="pointer-events-none absolute top-2.5 left-2.5 h-3.5 w-3.5 text-muted-foreground" />
                  <Input
                    value={keywordInput}
                    onChange={(e) => setKeywordInput(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        setPage(1);
                        setAppliedKeyword(keywordInput.trim());
                      }
                    }}
                    placeholder="编码 / 名称"
                    className="h-8 pl-8 text-xs"
                  />
                </div>
                <Button
                  type="button"
                  size="sm"
                  variant="secondary"
                  onClick={() => {
                    setPage(1);
                    setAppliedKeyword(keywordInput.trim());
                  }}
                >
                  查询
                </Button>
              </div>
            </div>

            <TabsContent value="centers" className="pt-4">
              {centersQuery.isLoading ? (
                <Skeleton className="h-44 w-full" />
              ) : centersQuery.isError ? (
                <Alert variant="destructive">
                  <AlertTitle>加载工作中心失败</AlertTitle>
                  <AlertDescription>
                    {centersQuery.error instanceof Error
                      ? centersQuery.error.message
                      : '请稍后重试'}
                  </AlertDescription>
                </Alert>
              ) : centers.length === 0 ? (
                <div className="rounded-lg border border-dashed py-10 text-center text-xs text-muted-foreground">
                  暂无工作中心记录
                </div>
              ) : (
                <div className="overflow-x-auto rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>编码</TableHead>
                        <TableHead>名称</TableHead>
                        <TableHead>类型</TableHead>
                        <TableHead>默认线边仓 / 库位</TableHead>
                        <TableHead className="text-right">日产能(小时)</TableHead>
                        <TableHead>绑定工序</TableHead>
                        <TableHead>状态</TableHead>
                        <TableHead className="text-right">操作</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {centers.map((wc: WorkCenterDto) => (
                        <TableRow key={wc.id}>
                          <TableCell className="font-mono text-xs font-medium">
                            {wc.code}
                          </TableCell>
                          <TableCell className="text-xs font-medium">
                            {wc.name}
                          </TableCell>
                          <TableCell className="text-xs">
                            {CENTER_TYPE_LABELS[wc.centerType] ?? wc.centerType}
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {wc.warehouseName
                              ? `${wc.warehouseName}${wc.locationName ? ` / ${wc.locationName}` : ''}`
                              : '-'}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {wc.dailyCapacityHours}
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {wc.operations.length > 0
                              ? wc.operations
                                  .map((o) => o.operationName)
                                  .join('、')
                              : '-'}
                          </TableCell>
                          <TableCell>
                            <Badge
                              variant={wc.status === 1 ? 'success' : 'secondary'}
                            >
                              {wc.status === 1 ? '启用' : '停用'}
                            </Badge>
                          </TableCell>
                          <TableCell className="text-right">
                            {canDelete ? (
                              <Button
                                type="button"
                                size="sm"
                                variant="ghost"
                                onClick={() => deleteMutation.mutate(wc.id)}
                              >
                                <Trash2 className="h-3.5 w-3.5 text-destructive" />
                              </Button>
                            ) : (
                              '-'
                            )}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              )}
            </TabsContent>

            <TabsContent value="shifts" className="pt-4">
              {shiftsQuery.isLoading ? (
                <Skeleton className="h-44 w-full" />
              ) : shiftsQuery.isError ? (
                <Alert variant="destructive">
                  <AlertTitle>加载班次日历失败</AlertTitle>
                  <AlertDescription>
                    {shiftsQuery.error instanceof Error
                      ? shiftsQuery.error.message
                      : '请稍后重试'}
                  </AlertDescription>
                </Alert>
              ) : shifts.length === 0 ? (
                <div className="rounded-lg border border-dashed py-10 text-center text-xs text-muted-foreground">
                  暂无班次日历记录
                </div>
              ) : (
                <div className="overflow-x-auto rounded-lg border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>班次编码</TableHead>
                        <TableHead>班次名称</TableHead>
                        <TableHead>适用范围</TableHead>
                        <TableHead>时段</TableHead>
                        <TableHead className="text-right">工作分钟</TableHead>
                        <TableHead>工作日</TableHead>
                        <TableHead>状态</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {shifts.map((s: ShiftCalendarDto) => (
                        <TableRow key={s.id}>
                          <TableCell className="font-mono text-xs font-medium">
                            {s.shiftCode}
                          </TableCell>
                          <TableCell className="text-xs">{s.shiftName}</TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {s.workCenterName || '全厂通用'}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {s.startTime} - {s.endTime}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {s.workMinutes}
                          </TableCell>
                          <TableCell className="text-xs text-muted-foreground">
                            {s.workDays}
                          </TableCell>
                          <TableCell>
                            <Badge
                              variant={s.status === 1 ? 'success' : 'secondary'}
                            >
                              {s.status === 1 ? '启用' : '停用'}
                            </Badge>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </div>
              )}
            </TabsContent>
          </Tabs>
        </CardHeader>
        <CardContent />
      </Card>

      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>新增工作中心</DialogTitle>
            <DialogDescription>
              创建车间/产线/单元/工位，并可绑定默认线边仓。
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-3 py-1">
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1">
                <Label htmlFor="wc-code" className="text-xs font-semibold">
                  编码 *
                </Label>
                <Input
                  id="wc-code"
                  value={code}
                  onChange={(e) => setCode(e.target.value)}
                  placeholder="如 LINE-01"
                />
              </div>
              <div className="space-y-1">
                <Label htmlFor="wc-name" className="text-xs font-semibold">
                  名称 *
                </Label>
                <Input
                  id="wc-name"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                  placeholder="如 一号装配线"
                />
              </div>
            </div>
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="space-y-1">
                <Label className="text-xs font-semibold">类型</Label>
                <SimpleSelect
                  aria-label="工作中心类型"
                  value={centerType}
                  onValueChange={setCenterType}
                  options={[
                    { value: 'workshop', label: '车间' },
                    { value: 'line', label: '产线' },
                    { value: 'cell', label: '生产单元' },
                    { value: 'station', label: '工位' },
                  ]}
                />
              </div>
              <div className="space-y-1">
                <Label htmlFor="wc-cap" className="text-xs font-semibold">
                  日产能(小时)
                </Label>
                <Input
                  id="wc-cap"
                  type="number"
                  min="0"
                  max="24"
                  step="0.5"
                  value={dailyCapacityHours}
                  onChange={(e) => setDailyCapacityHours(e.target.value)}
                />
              </div>
            </div>
            <div className="space-y-1">
              <Label className="text-xs">默认线边仓</Label>
              <SimpleSelect
                aria-label="默认线边仓"
                value={warehouseId}
                onValueChange={setWarehouseId}
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.code} - ${w.name}`,
                }))}
                allowClear
                clearLabel="不指定"
              />
            </div>
            <div className="space-y-1">
              <Label htmlFor="wc-remark" className="text-xs">
                备注
              </Label>
              <Textarea
                id="wc-remark"
                rows={2}
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
              />
            </div>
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
              disabled={!code.trim() || !name.trim() || createMutation.isPending}
              onClick={() => createMutation.mutate()}
            >
              {createMutation.isPending ? '保存中...' : '保存'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

export default WorkCentersPage;
