import { useState } from 'react';
import { Bookmark, Check, Loader2, Plus, Star, Trash2 } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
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
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';
import type { UserSchemeDto } from './runtimeApi';

export type BuiltinSchemeKey = 'default' | 'today' | 'week' | 'month';

export interface QuerySchemeBarProps {
  activeSchemeKey: string;
  schemes: UserSchemeDto[];
  saving?: boolean;
  onSelectBuiltin: (key: BuiltinSchemeKey) => void;
  onSelectUserScheme: (scheme: UserSchemeDto) => void;
  onSaveScheme: (req: {
    id?: string;
    name: string;
    isDefault: boolean;
  }) => Promise<void>;
  onDeleteScheme: (id: string) => Promise<void>;
  saveDialogOpen: boolean;
  onSaveDialogOpenChange: (open: boolean) => void;
}

const BUILTIN_SCHEMES: Array<{ key: BuiltinSchemeKey; label: string }> = [
  { key: 'default', label: '默认方案' },
  { key: 'today', label: '今天' },
  { key: 'week', label: '本周' },
  { key: 'month', label: '本月' },
];

/** 查询方案栏：内置时间快捷方案（默认/今天/本周/本月）与用户自定义方案管理 */
export function QuerySchemeBar({
  activeSchemeKey,
  schemes,
  saving = false,
  onSelectBuiltin,
  onSelectUserScheme,
  onSaveScheme,
  onDeleteScheme,
  saveDialogOpen,
  onSaveDialogOpenChange,
}: QuerySchemeBarProps) {
  const [editingSchemeId, setEditingSchemeId] = useState<string | undefined>(
    undefined,
  );
  const [schemeName, setSchemeName] = useState('');
  const [schemeIsDefault, setSchemeIsDefault] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState<UserSchemeDto | null>(null);
  const [deleting, setDeleting] = useState(false);

  const openCreateDialog = () => {
    setEditingSchemeId(undefined);
    setSchemeName('');
    setSchemeIsDefault(false);
    onSaveDialogOpenChange(true);
  };

  const handleConfirmSave = async () => {
    const trimmed = schemeName.trim();
    if (!trimmed) {
      return;
    }
    await onSaveScheme({
      id: editingSchemeId,
      name: trimmed,
      isDefault: schemeIsDefault,
    });
    setSchemeName('');
    setEditingSchemeId(undefined);
    onSaveDialogOpenChange(false);
  };

  return (
    <div className="flex flex-wrap items-center gap-2 rounded-xl border border-border bg-card px-3.5 py-2.5 shadow-xs">
      <div className="flex items-center gap-1.5 text-xs font-medium text-muted-foreground">
        <Bookmark className="h-3.5 w-3.5" />
        <span>查询方案：</span>
      </div>

      {BUILTIN_SCHEMES.map((item) => {
        const active = activeSchemeKey === item.key;
        return (
          <Button
            key={item.key}
            type="button"
            size="sm"
            variant={active ? 'default' : 'outline'}
            className="h-7 px-2.5 text-xs"
            onClick={() => onSelectBuiltin(item.key)}
          >
            {item.label}
          </Button>
        );
      })}

      {schemes.map((scheme) => {
        const active = activeSchemeKey === `user:${scheme.id}`;
        return (
          <div
            key={scheme.id}
            className={cn(
              'inline-flex items-center rounded-md border transition-colors',
              active
                ? 'border-primary bg-primary text-primary-foreground'
                : 'border-border bg-background hover:bg-muted/60',
            )}
          >
            <button
              type="button"
              onClick={() => onSelectUserScheme(scheme)}
              className="inline-flex h-7 cursor-pointer items-center gap-1 px-2.5 text-xs font-medium"
            >
              {scheme.isDefault ? (
                <Star
                  className={cn(
                    'h-3 w-3',
                    active ? 'fill-current' : 'fill-amber-400 text-amber-500',
                  )}
                />
              ) : null}
              <span>{scheme.name}</span>
              {scheme.isDefault ? (
                <Badge
                  variant={active ? 'secondary' : 'outline'}
                  className="ml-0.5 px-1 py-0 text-[10px]"
                >
                  默认
                </Badge>
              ) : null}
            </button>

            <button
              type="button"
              aria-label={`更新方案 ${scheme.name}`}
              title="将当前条件覆盖到此方案"
              onClick={() => {
                setEditingSchemeId(scheme.id);
                setSchemeName(scheme.name);
                setSchemeIsDefault(scheme.isDefault);
                onSaveDialogOpenChange(true);
              }}
              className={cn(
                'inline-flex h-7 cursor-pointer items-center px-1.5 text-xs opacity-70 hover:opacity-100',
                active ? 'hover:bg-primary-foreground/15' : 'hover:bg-muted',
              )}
            >
              <Check className="h-3 w-3" />
            </button>

            <button
              type="button"
              aria-label={`删除方案 ${scheme.name}`}
              title="删除方案"
              onClick={() => setDeleteTarget(scheme)}
              className={cn(
                'inline-flex h-7 cursor-pointer items-center rounded-r-md px-1.5 text-xs opacity-70 hover:opacity-100',
                active
                  ? 'hover:bg-primary-foreground/15'
                  : 'text-destructive hover:bg-destructive/10',
              )}
            >
              <Trash2 className="h-3 w-3" />
            </button>
          </div>
        );
      })}

      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="h-7 px-2 text-xs text-primary"
        onClick={openCreateDialog}
      >
        <Plus className="h-3.5 w-3.5" />
        新建方案
      </Button>

      <Dialog open={saveDialogOpen} onOpenChange={onSaveDialogOpenChange}>
        <DialogContent className="max-w-sm">
          <DialogHeader>
            <DialogTitle>
              {editingSchemeId ? '更新查询方案' : '保存为查询方案'}
            </DialogTitle>
            <DialogDescription>
              保存当前关键字和条件筛选，方便后续快速切换查询。
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-4 py-2">
            <div className="space-y-1.5">
              <Label htmlFor="scheme-name-input">方案名称</Label>
              <Input
                id="scheme-name-input"
                aria-label="方案名称"
                placeholder="例如：本月待审核订单"
                value={schemeName}
                onChange={(e) => setSchemeName(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' && schemeName.trim()) {
                    void handleConfirmSave();
                  }
                }}
              />
            </div>
            <div className="flex items-center justify-between rounded-lg border border-border px-3 py-2">
              <Label htmlFor="scheme-default-switch" className="cursor-pointer">
                设为默认方案
              </Label>
              <Switch
                id="scheme-default-switch"
                aria-label="设为默认方案"
                checked={schemeIsDefault}
                onCheckedChange={setSchemeIsDefault}
              />
            </div>
          </div>
          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => onSaveDialogOpenChange(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={!schemeName.trim() || saving}
              onClick={() => void handleConfirmSave()}
            >
              {saving ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
              保存方案
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(deleteTarget)}
        onOpenChange={(open) => {
          if (!open) setDeleteTarget(null);
        }}
        title="确认删除查询方案"
        description={`确定删除查询方案「${deleteTarget?.name ?? ''}」吗？`}
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleting}
        onConfirm={async () => {
          if (!deleteTarget) return;
          setDeleting(true);
          try {
            await onDeleteScheme(deleteTarget.id);
            setDeleteTarget(null);
          } finally {
            setDeleting(false);
          }
        }}
      />
    </div>
  );
}
