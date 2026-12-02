import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft,
  ArrowRight,
  Building2,
  CheckCircle2,
  CircleDot,
  Download,
  ExternalLink,
  History,
  Info,
  Loader2,
  Package,
  Rocket,
  Sparkles,
  Upload,
  Users,
  Warehouse,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { importApi } from '@/features/lowcode/runtime/importAuditApi';
import { ImportLogsDrawer } from '@/features/lowcode/runtime/ImportLogsDrawer';
import { ImportWizardDialog } from '@/features/lowcode/runtime/ImportWizardDialog';
import { triggerBlobDownload } from '@/features/lowcode/runtime/runtimeApi';
import { cn } from '@/lib/utils';
import { onboardingApi } from './api';
import type { OnboardingStepDto } from './types';

const STEP_ICON_MAP = {
  org: Building2,
  warehouse: Warehouse,
  material: Package,
  partner: Users,
  opening_stock: Rocket,
} as const;

export default function OnboardingWizardPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const [importTarget, setImportTarget] = useState<{
    code: string;
    name: string;
  } | null>(null);
  const [logsTarget, setLogsTarget] = useState<{
    code: string;
    name: string;
  } | null>(null);
  const [downloadingCode, setDownloadingCode] = useState<string | null>(null);

  const statusQuery = useQuery({
    queryKey: ['onboarding-status'],
    queryFn: () => onboardingApi.getStatus(),
  });

  const completeMutation = useMutation({
    mutationFn: () => onboardingApi.complete(),
    onSuccess: async () => {
      toast.success('已完成系统初始化向导');
      await queryClient.invalidateQueries({ queryKey: ['onboarding-status'] });
      navigate('/dashboard');
    },
  });

  const dismissMutation = useMutation({
    mutationFn: () => onboardingApi.dismiss(),
    onSuccess: async () => {
      toast.info('已暂存进度，可随时从工作台快捷入口继续初始化');
      await queryClient.invalidateQueries({ queryKey: ['onboarding-status'] });
      navigate('/dashboard');
    },
  });

  const status = statusQuery.data;
  const steps: OnboardingStepDto[] = status?.steps ?? [];

  const defaultStepKey =
    steps.find((s) => !s.completed)?.key ?? steps[0]?.key ?? 'org';
  const activeStepKey = selectedKey ?? defaultStepKey;
  const activeIndex = Math.max(
    0,
    steps.findIndex((s) => s.key === activeStepKey),
  );
  const activeStep = steps[activeIndex];

  const handleDownloadTemplate = async (pageCode: string) => {
    setDownloadingCode(pageCode);
    try {
      const blob = await importApi.downloadTemplate(pageCode);
      triggerBlobDownload(blob, `${pageCode}_导入模板.xlsx`);
      toast.success(`已下载 ${pageCode} 导入模板`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : '模板下载失败');
    } finally {
      setDownloadingCode(null);
    }
  };

  const progressPercent = status?.totalStepCount
    ? Math.round((status.completedStepCount / status.totalStepCount) * 100)
    : 0;

  return (
    <div className="space-y-6">
      {/* 头部横幅 */}
      <div className="relative overflow-hidden rounded-2xl border border-indigo-500/20 bg-gradient-to-r from-indigo-600 via-indigo-600 to-sky-600 p-6 text-white shadow-sm">
        <div className="relative z-10 flex flex-col gap-4 md:flex-row md:items-center md:justify-between">
          <div className="space-y-1.5">
            <div className="flex items-center gap-2">
              <Badge className="bg-white/15 text-white border-0 hover:bg-white/20">
                <Sparkles className="mr-1 h-3 w-3" />
                开局 5 步初始化
              </Badge>
              {status?.isCompleted ? (
                <Badge className="bg-emerald-500/25 text-white border-0">
                  全部配置已就绪
                </Badge>
              ) : null}
            </div>
            <h1 className="text-2xl font-bold tracking-tight">
              新客户初始化向导
            </h1>
            <p className="text-sm text-indigo-100/90">
              按步骤完成组织、仓库与库位、物料、供应商与客户设置，并通过专用期初库存单导入期初库存。
            </p>
          </div>
          <div className="flex flex-col items-start gap-2 md:items-end">
            <div className="text-sm font-semibold tabular-nums">
              已完成 {status?.completedStepCount ?? 0} /{' '}
              {status?.totalStepCount ?? 5} 步（{progressPercent}%）
            </div>
            <div className="h-2 w-48 overflow-hidden rounded-full bg-white/20">
              <div
                className="h-full rounded-full bg-emerald-400 transition-all"
                style={{ width: `${progressPercent}%` }}
              />
            </div>
          </div>
        </div>
      </div>

      {statusQuery.isLoading ? (
        <div className="space-y-4">
          <Skeleton className="h-24 w-full rounded-xl" />
          <Skeleton className="h-72 w-full rounded-xl" />
        </div>
      ) : null}

      {!statusQuery.isLoading && steps.length > 0 ? (
        <>
          {/* 5 步导航条 */}
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
            {steps.map((step) => {
              const isCurrent = step.key === activeStep?.key;
              const StepIcon =
                STEP_ICON_MAP[step.key as keyof typeof STEP_ICON_MAP] ??
                CircleDot;
              return (
                <button
                  key={step.key}
                  type="button"
                  onClick={() => setSelectedKey(step.key)}
                  className={cn(
                    'flex flex-col gap-2 rounded-xl border p-3.5 text-left transition-all cursor-pointer',
                    isCurrent
                      ? 'border-primary bg-primary/5 ring-2 ring-primary/20'
                      : 'border-border bg-card hover:border-primary/40',
                  )}
                >
                  <div className="flex items-center justify-between gap-2">
                    <span className="inline-flex items-center gap-1.5 text-xs font-semibold text-muted-foreground">
                      <StepIcon className="h-3.5 w-3.5 text-primary" />
                      第 {step.order} 步
                    </span>
                    {step.completed ? (
                      <CheckCircle2 className="h-4 w-4 text-emerald-500" />
                    ) : (
                      <Badge variant="outline" className="text-[10px]">
                        待设置
                      </Badge>
                    )}
                  </div>
                  <div className="font-semibold text-sm text-foreground">
                    {step.title}
                  </div>
                  <div className="text-xs text-muted-foreground line-clamp-1">
                    {step.summary}
                  </div>
                </button>
              );
            })}
          </div>

          {/* 当前步骤详情卡片 */}
          {activeStep ? (
            <Card>
              <CardHeader>
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div className="space-y-1">
                    <div className="flex items-center gap-2">
                      <Badge variant="outline">第 {activeStep.order} 步</Badge>
                      <Badge
                        variant={activeStep.completed ? 'success' : 'warning'}
                      >
                        {activeStep.completed ? '已完成' : '待配置'}
                      </Badge>
                    </div>
                    <CardTitle className="text-lg">{activeStep.title}</CardTitle>
                    <CardDescription>{activeStep.description}</CardDescription>
                  </div>
                  <div className="flex flex-wrap items-center gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      onClick={() => navigate(activeStep.managePath)}
                    >
                      {activeStep.manageLabel || '前往维护页面'}
                      <ExternalLink className="ml-1.5 h-3.5 w-3.5" />
                    </Button>
                    {activeStep.key === 'opening_stock' ? (
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => navigate('/inventory/balances')}
                      >
                        查看当前库存余额
                        <ExternalLink className="ml-1.5 h-3.5 w-3.5" />
                      </Button>
                    ) : null}
                  </div>
                </div>
              </CardHeader>
              <CardContent className="space-y-5">
                {/* 数据概览指标 */}
                <div className="grid gap-3 sm:grid-cols-3">
                  {activeStep.metrics.map((m) => (
                    <div
                      key={m.label}
                      className="rounded-xl border bg-muted/25 p-4"
                    >
                      <div className="text-xs text-muted-foreground">
                        {m.label}
                      </div>
                      <div className="mt-1 text-2xl font-bold tabular-nums text-foreground">
                        {m.value}
                      </div>
                    </div>
                  ))}
                </div>

                {activeStep.key === 'opening_stock' ? (
                  <Alert>
                    <Info className="h-4 w-4" />
                    <AlertTitle>使用专用「期初库存单（inv_opening）」建账</AlertTitle>
                    <AlertDescription className="text-xs leading-relaxed">
                      期初库存不再借用「其他入库」，审核后独立记入「期初入库（opening_inbound）」台账流水，确保日常「其他出入库占比」报表真实准确、库存溯源无断链。导入成功后请前往「期初库存单」列表确认并审核过账。
                    </AlertDescription>
                  </Alert>
                ) : null}

                {/* 批量导入区块 */}
                {activeStep.importPages.length > 0 ? (
                  <div className="space-y-3 rounded-xl border bg-muted/15 p-4">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div>
                        <h3 className="text-sm font-semibold text-foreground">
                          Excel 批量导入（支持按编码/名称匹配与跳过错误行）
                        </h3>
                        <p className="text-xs text-muted-foreground">
                          导入时自动跳过格式或引用有误的数据行，保留正确数据并在完成页下载失败行明细 Excel。
                        </p>
                      </div>
                    </div>

                    <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
                      {activeStep.importPages.map((imp) => (
                        <div
                          key={imp.pageCode}
                          className="flex flex-col justify-between gap-3 rounded-lg border bg-card p-3.5"
                        >
                          <div>
                            <div className="font-medium text-sm text-foreground">
                              {imp.pageName}
                            </div>
                            <div className="font-mono text-[11px] text-muted-foreground">
                              {imp.pageCode}
                            </div>
                          </div>
                          <div className="flex flex-wrap items-center gap-1.5">
                            <Button
                              type="button"
                              size="sm"
                              onClick={() =>
                                setImportTarget({
                                  code: imp.pageCode,
                                  name: imp.pageName,
                                })
                              }
                            >
                              <Upload className="mr-1 h-3.5 w-3.5" />
                              上传导入
                            </Button>
                            <Button
                              type="button"
                              size="sm"
                              variant="outline"
                              disabled={downloadingCode === imp.pageCode}
                              onClick={() =>
                                void handleDownloadTemplate(imp.pageCode)
                              }
                            >
                              {downloadingCode === imp.pageCode ? (
                                <Loader2 className="mr-1 h-3.5 w-3.5 animate-spin" />
                              ) : (
                                <Download className="mr-1 h-3.5 w-3.5" />
                              )}
                              模板
                            </Button>
                            <Button
                              type="button"
                              size="sm"
                              variant="ghost"
                              onClick={() =>
                                setLogsTarget({
                                  code: imp.pageCode,
                                  name: imp.pageName,
                                })
                              }
                            >
                              <History className="mr-1 h-3.5 w-3.5" />
                              记录
                            </Button>
                          </div>
                        </div>
                      ))}
                    </div>
                  </div>
                ) : null}

                {/* 底部操作栏 */}
                <div className="flex flex-wrap items-center justify-between gap-3 border-t pt-4">
                  <div className="flex items-center gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      disabled={activeIndex <= 0}
                      onClick={() => {
                        if (activeIndex > 0) {
                          setSelectedKey(steps[activeIndex - 1].key);
                        }
                      }}
                    >
                      <ArrowLeft className="mr-1 h-4 w-4" />
                      上一步
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      disabled={activeIndex >= steps.length - 1}
                      onClick={() => {
                        if (activeIndex < steps.length - 1) {
                          setSelectedKey(steps[activeIndex + 1].key);
                        }
                      }}
                    >
                      下一步
                      <ArrowRight className="ml-1 h-4 w-4" />
                    </Button>
                  </div>

                  <div className="flex items-center gap-2">
                    <Button
                      type="button"
                      variant="ghost"
                      disabled={dismissMutation.isPending}
                      onClick={() => dismissMutation.mutate()}
                    >
                      稍后再说
                    </Button>
                    <Button
                      type="button"
                      disabled={completeMutation.isPending}
                      onClick={() => completeMutation.mutate()}
                    >
                      <CheckCircle2 className="mr-1.5 h-4 w-4" />
                      完成初始化
                    </Button>
                  </div>
                </div>
              </CardContent>
            </Card>
          ) : null}
        </>
      ) : null}

      <ImportWizardDialog
        open={Boolean(importTarget)}
        code={importTarget?.code ?? ''}
        pageName={importTarget?.name ?? ''}
        onOpenChange={(open) => {
          if (!open) setImportTarget(null);
        }}
        onImported={async () => {
          await queryClient.invalidateQueries({
            queryKey: ['onboarding-status'],
          });
        }}
        onOpenLogs={() => {
          if (importTarget) {
            setLogsTarget(importTarget);
            setImportTarget(null);
          }
        }}
      />

      <ImportLogsDrawer
        open={Boolean(logsTarget)}
        code={logsTarget?.code ?? ''}
        pageName={logsTarget?.name ?? ''}
        onOpenChange={(open) => {
          if (!open) setLogsTarget(null);
        }}
      />
    </div>
  );
}
