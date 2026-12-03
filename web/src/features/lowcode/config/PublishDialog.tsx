import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { AlertTriangle, Info, Loader2, Rocket, ShieldAlert } from 'lucide-react';
import { authApi } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import type { ConfigChangeItem, DdlChangeItem, PageDto } from '@/shared/lowcode';
import { lowcodePagesApi } from '../api';

const CONFIG_SCOPE_LABEL: Record<string, string> = {
  basic: '基础配置',
  header: '单头字段',
  detail: '明细表',
  action: '操作动作',
  rule: '校验规则',
};

function getChangeTypeMeta(changeType: string): {
  label: string;
  variant: 'success' | 'destructive' | 'info';
} {
  switch (changeType) {
    case 'Add':
      return { label: '新增', variant: 'success' };
    case 'Remove':
      return { label: '移除', variant: 'destructive' };
    default:
      return { label: '修改', variant: 'info' };
  }
}

export interface PublishDialogProps {
  open: boolean;
  pageId: string | null;
  pageName: string;
  requirePreview?: boolean;
  hasPreviewed?: boolean;
  onClose: () => void;
  onPublished: (page: PageDto) => void;
}

/** 发布预览与有损变更二次确认弹窗 */
export function PublishDialog({
  open,
  pageId,
  pageName,
  requirePreview = false,
  hasPreviewed = true,
  onClose,
  onPublished,
}: PublishDialogProps) {
  const [confirmStep, setConfirmStep] = useState(false);
  const [acknowledgedDestructive, setAcknowledgedDestructive] = useState(false);
  const previewBlocked = requirePreview && !hasPreviewed;

  const handleClose = () => {
    setConfirmStep(false);
    setAcknowledgedDestructive(false);
    onClose();
  };

  const previewQuery = useQuery({
    queryKey: ['lowcode-pages', 'publish-preview', pageId],
    queryFn: () => lowcodePagesApi.publishPreview(pageId!),
    enabled: open && Boolean(pageId),
    gcTime: 0,
    retry: false,
  });

  const publishMutation = useMutation({
    mutationFn: async (confirmDestructive: boolean) => {
      if (!pageId) {
        throw new Error('缺少页面 ID');
      }
      const publishedPage = await lowcodePagesApi.publish(pageId, {
        confirmDestructive,
      });
      const me = await authApi.me();
      useAuthStore.getState().setMe(me);
      return publishedPage;
    },
    onSuccess: (publishedPage) => {
      setConfirmStep(false);
      setAcknowledgedDestructive(false);
      onPublished(publishedPage);
    },
  });

  const preview = previewQuery.data;
  const hasDestructive = Boolean(preview?.hasDestructiveChanges);
  const changes: DdlChangeItem[] = preview?.changes ?? [];
  const configChanges: ConfigChangeItem[] = preview?.configChanges ?? [];

  const handlePrimaryPublish = async () => {
    if (!pageId || !preview || previewBlocked) {
      return;
    }
    if (hasDestructive && !confirmStep) {
      setConfirmStep(true);
      setAcknowledgedDestructive(false);
      return;
    }
    if (hasDestructive && !acknowledgedDestructive) {
      return;
    }
    try {
      await publishMutation.mutateAsync(hasDestructive);
    } catch {
      // 错误提示由 http 拦截器统一处理
    }
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen) {
          handleClose();
        }
      }}
    >
      <DialogContent className="max-h-[85vh] max-w-2xl overflow-y-auto">
        <DialogHeader>
          <DialogTitle>发布页面：{pageName}</DialogTitle>
          <DialogDescription>
            检查数据库 DDL 变更预览后执行发布，发布成功后将自动同步菜单、权限与运行时快照。
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-4">
          {previewBlocked ? (
            <Alert variant="warning">
              <AlertTriangle className="h-4 w-4" />
              <AlertTitle>请先预览修改效果</AlertTitle>
              <AlertDescription>
                修改系统内置页面后，请先在“预览”页签确认效果再发布。
              </AlertDescription>
            </Alert>
          ) : null}
          {previewQuery.isLoading ? (
            <div className="flex items-center justify-center gap-2 rounded-lg border border-border bg-muted/30 py-8 text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 animate-spin text-primary" />
              <span>正在分析 DDL 变更...</span>
            </div>
          ) : previewQuery.isError ? (
            <Alert variant="destructive">
              <ShieldAlert className="h-4 w-4" />
              <AlertDescription>
                获取发布预览失败，请确认草稿已保存且配置校验通过。
              </AlertDescription>
            </Alert>
          ) : preview ? (
            <div className="space-y-3">
              {hasDestructive ? (
                <Alert variant="warning">
                  <AlertTriangle className="h-4 w-4" />
                  <AlertTitle>检测到有损结构变更</AlertTitle>
                  <AlertDescription>
                    包含字段类型变更、长度/精度缩窄、或表/字段停用等有损操作，需要二次确认后才能发布。
                  </AlertDescription>
                </Alert>
              ) : null}

              {changes.length === 0 && configChanges.length === 0 ? (
                <Alert variant="info">
                  <Info className="h-4 w-4" />
                  <AlertDescription>
                    物理表结构及页面配置均无变更，本次发布将生成新版本快照并同步菜单与按钮权限。
                  </AlertDescription>
                </Alert>
              ) : changes.length === 0 ? (
                <Alert variant="info">
                  <Info className="h-4 w-4" />
                  <AlertDescription>
                    物理表结构无 DDL 变更，检测到 {configChanges.length} 项配置/字段级变更，本次发布将生成新版本快照并同步配置。
                  </AlertDescription>
                </Alert>
              ) : (
                <ul className="divide-y divide-border overflow-hidden rounded-lg border border-border bg-card">
                  {changes.map((item, idx) => (
                    <li
                      key={`${item.tableCode}-${item.columnCode ?? 'table'}-${idx}`}
                      className="flex items-start gap-2.5 px-3.5 py-2.5 text-sm"
                    >
                      <Badge
                        variant={item.isDestructive ? 'destructive' : 'info'}
                        className="mt-0.5 shrink-0"
                      >
                        {item.isDestructive ? '有损变更' : '安全变更'}
                      </Badge>
                      <div className="min-w-0 flex-1 space-y-0.5">
                        <div className="font-medium text-foreground">
                          {item.description}
                        </div>
                        <div className="text-xs text-muted-foreground">
                          表：{item.tableName} ({item.physicalName})
                          {item.columnCode ? ` · 字段：${item.columnCode}` : ''}
                        </div>
                      </div>
                    </li>
                  ))}
                </ul>
              )}

              {configChanges.length > 0 ? (
                <div className="space-y-2">
                  <div className="text-xs font-semibold text-foreground">
                    配置/字段级变更（{configChanges.length} 项）
                  </div>
                  <ul className="divide-y divide-border overflow-hidden rounded-lg border border-border bg-card">
                    {configChanges.map((item, idx) => {
                      const typeMeta = getChangeTypeMeta(item.changeType);
                      const scopeLabel = CONFIG_SCOPE_LABEL[item.scope] ?? item.scope;
                      return (
                        <li
                          key={`${item.scope}-${item.targetCode}-${item.fieldLabel}-${idx}`}
                          className="flex items-start gap-2.5 px-3.5 py-2.5 text-sm"
                        >
                          <Badge variant={typeMeta.variant} className="mt-0.5 shrink-0">
                            {typeMeta.label}
                          </Badge>
                          <div className="min-w-0 flex-1 space-y-1">
                            <div className="flex flex-wrap items-center gap-1.5">
                              <Badge variant="outline" className="px-1.5 py-0 text-[10px]">
                                {scopeLabel}
                              </Badge>
                              <span className="font-medium text-foreground">
                                {item.description}
                              </span>
                            </div>
                            {item.before != null || item.after != null ? (
                              <div className="text-xs text-muted-foreground">
                                {item.fieldLabel}：
                                <span className="line-through opacity-75">
                                  {item.before ?? '（空）'}
                                </span>{' '}
                                →{' '}
                                <span className="font-medium text-foreground">
                                  {item.after ?? '（空）'}
                                </span>
                              </div>
                            ) : null}
                          </div>
                        </li>
                      );
                    })}
                  </ul>
                </div>
              ) : null}

              {confirmStep && hasDestructive ? (
                <Alert variant="destructive" className="space-y-2">
                  <ShieldAlert className="h-4 w-4" />
                  <div>
                    <AlertTitle>
                      二次确认：请确认已备份数据或知晓有损变更影响
                    </AlertTitle>
                    <AlertDescription className="mt-2">
                      <label className="inline-flex cursor-pointer items-center gap-2 text-xs font-medium text-destructive">
                        <Checkbox
                          checked={acknowledgedDestructive}
                          onCheckedChange={(checked) =>
                            setAcknowledgedDestructive(checked === true)
                          }
                        />
                        <span>我已知晓有损变更风险，确认继续执行发布</span>
                      </label>
                    </AlertDescription>
                  </div>
                </Alert>
              ) : null}
            </div>
          ) : null}
        </div>

        <DialogFooter className="border-t border-border pt-3">
          <Button type="button" variant="outline" onClick={handleClose}>
            取消
          </Button>
          {!confirmStep ? (
            <Button
              type="button"
              disabled={
                previewBlocked ||
                previewQuery.isLoading ||
                previewQuery.isError ||
                !preview ||
                publishMutation.isPending
              }
              onClick={() => void handlePrimaryPublish()}
            >
              <Rocket className="h-4 w-4" />
              {publishMutation.isPending
                ? '发布中...'
                : hasDestructive
                  ? '下一步：确认有损变更'
                  : '确认发布'}
            </Button>
          ) : (
            <Button
              type="button"
              variant="destructive"
              disabled={
                previewBlocked ||
                !acknowledgedDestructive ||
                publishMutation.isPending
              }
              onClick={() => void handlePrimaryPublish()}
            >
              <AlertTriangle className="h-4 w-4" />
              {publishMutation.isPending ? '发布中...' : '确认执行有损发布'}
            </Button>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
