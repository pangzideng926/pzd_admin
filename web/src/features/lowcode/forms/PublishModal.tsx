import { useMemo, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  Info,
  Loader2,
  Rocket,
  ShieldAlert,
} from 'lucide-react';
import { authApi, menuApi } from '@/app/http';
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
import { Label } from '@/components/ui/label';
import { TreeSelect, type TreeNodeData } from '@/components/ui/tree-view';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  lowcodeFormsApi,
  type LowCodeFormDto,
  type PublishChangeItem,
} from './api';

function mapMenuTreeNodes(nodes: MenuTreeNode[]): TreeNodeData[] {
  const result: TreeNodeData[] = [];
  for (const node of nodes) {
    if (node.type === MenuType.Button) continue;
    const children = node.children ? mapMenuTreeNodes(node.children) : [];
    result.push({
      key: node.id,
      label: node.title,
      searchText: node.title,
      ...(children.length > 0 ? { children } : {}),
    });
  }
  return result;
}

function formatChangeItem(item: PublishChangeItem | string): {
  text: string;
  destructive: boolean;
} {
  if (typeof item === 'string') {
    return { text: item, destructive: false };
  }
  const destructive = Boolean(item.destructive ?? item.isDestructive);
  const label =
    item.description ||
    item.message ||
    [item.kind ?? item.type, item.table, item.column, item.target]
      .filter(Boolean)
      .join(' · ') ||
    JSON.stringify(item);
  return { text: label, destructive };
}

export interface PublishModalProps {
  open: boolean;
  form: LowCodeFormDto | null;
  onClose: () => void;
  onPublished: () => void;
}

export function PublishModal({
  open,
  form,
  onClose,
  onPublished,
}: PublishModalProps) {
  const [parentMenuId, setParentMenuId] = useState<string | null>(null);
  const [confirmStep, setConfirmStep] = useState(false);
  const [acknowledgedDestructive, setAcknowledgedDestructive] = useState(false);

  const handleClose = () => {
    setConfirmStep(false);
    setAcknowledgedDestructive(false);
    setParentMenuId(null);
    onClose();
  };

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'publish-select'],
    queryFn: () => menuApi.tree(),
    enabled: open,
  });

  const previewQuery = useQuery({
    queryKey: ['lowcode-forms', 'publish-preview', form?.id],
    queryFn: () => lowcodeFormsApi.publishPreview(form!.id),
    enabled: open && Boolean(form?.id),
    retry: false,
  });

  const publishMutation = useMutation({
    mutationFn: async (confirmDestructive: boolean) => {
      if (!form) return;
      await lowcodeFormsApi.publish(form.id, {
        parentMenuId: parentMenuId || null,
        confirmDestructive,
      });
      const me = await authApi.me();
      useAuthStore.getState().setMe(me);
    },
    onSuccess: () => {
      onPublished();
    },
  });

  const menuNodes = useMemo(
    () => mapMenuTreeNodes(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const preview = previewQuery.data;
  const hasDestructive = Boolean(preview?.hasDestructiveChanges);

  const handlePrimaryPublish = async () => {
    if (!form || !preview) return;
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
      // Handled by http interceptor
    }
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen) handleClose();
      }}
    >
      <DialogContent className="max-h-[85vh] max-w-2xl overflow-y-auto">
        <DialogHeader>
          <DialogTitle>发布表单：{form?.name ?? ''}</DialogTitle>
          <DialogDescription>
            选择菜单挂载位置并检查数据库 DDL 变更后执行发布。
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-4">
          <div className="space-y-1.5">
            <Label className="text-sm font-medium">
              挂载父级菜单（可选，默认“低代码平台”）
            </Label>
            <TreeSelect
              nodes={menuNodes}
              value={parentMenuId}
              onChange={(val) => setParentMenuId(val)}
              allowClear
              disabled={menuTreeQuery.isLoading}
              placeholder="请选择父级目录（不选则默认挂载到低代码平台下）"
            />
          </div>

          <div className="space-y-2">
            <Label className="text-sm font-medium">DDL 变更预览</Label>

            {previewQuery.isLoading ? (
              <div className="flex items-center justify-center gap-2 rounded-lg border border-border bg-muted/30 py-8 text-sm text-muted-foreground">
                <Loader2 className="h-4 w-4 animate-spin text-primary" />
                <span>正在分析 DDL 变更...</span>
              </div>
            ) : previewQuery.isError ? (
              <Alert variant="destructive">
                <ShieldAlert className="h-4 w-4" />
                <AlertDescription>
                  获取变更预览失败，请检查表单设计校验是否通过。
                </AlertDescription>
              </Alert>
            ) : preview ? (
              <div className="space-y-3">
                {hasDestructive ? (
                  <Alert variant="warning">
                    <AlertTriangle className="h-4 w-4" />
                    <AlertTitle>检测到有损变更</AlertTitle>
                    <AlertDescription>
                      包含字段类型修改、长度/精度缩窄、约束收紧或字段/子表移除，需二次确认后才能发布。
                    </AlertDescription>
                  </Alert>
                ) : null}

                {preview.changes.length === 0 ? (
                  <Alert variant="info">
                    <Info className="h-4 w-4" />
                    <AlertDescription>
                      表结构无变更，仅更新表单版本与菜单标题。
                    </AlertDescription>
                  </Alert>
                ) : (
                  <ul className="divide-y divide-border overflow-hidden rounded-lg border border-border bg-card">
                    {preview.changes.map((item, idx) => {
                      const parsed = formatChangeItem(item);
                      return (
                        <li
                          key={idx}
                          className="flex items-center gap-2.5 px-3.5 py-2.5 text-sm"
                        >
                          <Badge
                            variant={parsed.destructive ? 'destructive' : 'info'}
                          >
                            {parsed.destructive ? '有损变更' : '安全变更'}
                          </Badge>
                          <span className="min-w-0 flex-1 break-all text-foreground">
                            {parsed.text}
                          </span>
                        </li>
                      );
                    })}
                  </ul>
                )}

                {confirmStep && hasDestructive ? (
                  <Alert variant="destructive" className="space-y-3">
                    <ShieldAlert className="h-4 w-4" />
                    <div>
                      <AlertTitle>
                        二次确认：请确认已备份或知晓上述有损变更影响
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
        </div>

        <DialogFooter className="border-t border-border pt-3">
          <Button type="button" variant="outline" onClick={handleClose}>
            取消
          </Button>
          {!confirmStep ? (
            <Button
              type="button"
              disabled={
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
              disabled={!acknowledgedDestructive || publishMutation.isPending}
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
