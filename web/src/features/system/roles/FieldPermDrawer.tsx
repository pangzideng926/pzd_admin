import { useMemo, useState } from 'react';
import { Loader2, SlidersHorizontal } from 'lucide-react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Label } from '@/components/ui/label';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import type { RoleDto } from '@/shared/api/types';
import type { FieldPermissionMode } from '@/shared/lowcode';
import { fieldPermApi, type RoleFieldPermFieldDto } from './fieldPermApi';

export interface FieldPermDrawerProps {
  open: boolean;
  role: RoleDto | null;
  onClose: () => void;
}

const MODE_OPTIONS: Array<{ label: string; value: FieldPermissionMode }> = [
  { label: '可编辑', value: 'Editable' },
  { label: '只读', value: 'ReadOnly' },
  { label: '隐藏', value: 'Hidden' },
];

interface SelectionState {
  roleId: string | null;
  formId: string | undefined;
  draftModes: Record<string, FieldPermissionMode>;
}

export function FieldPermDrawer({ open, role, onClose }: FieldPermDrawerProps) {
  const queryClient = useQueryClient();

  const [selection, setSelection] = useState<SelectionState>({
    roleId: null,
    formId: undefined,
    draftModes: {},
  });

  const currentRoleId = role?.id ?? null;
  const selectedFormId =
    selection.roleId === currentRoleId ? selection.formId : undefined;
  const draftModes = useMemo(
    () => (selection.roleId === currentRoleId ? selection.draftModes : {}),
    [selection.roleId, selection.draftModes, currentRoleId],
  );

  const formsQuery = useQuery({
    queryKey: ['lowcode', 'forms', 'all'],
    queryFn: () => fieldPermApi.listForms(),
    enabled: open,
    staleTime: 60 * 1000,
  });

  const fieldPermsQuery = useQuery({
    queryKey: ['roles', 'field-perms', currentRoleId, selectedFormId],
    queryFn: () => fieldPermApi.get(currentRoleId!, selectedFormId!),
    enabled: open && Boolean(currentRoleId) && Boolean(selectedFormId),
  });

  const formOptions = useMemo(
    () =>
      (formsQuery.data ?? []).map((item) => ({
        value: item.id,
        label: `${item.name} (${item.code})`,
      })),
    [formsQuery.data],
  );

  const groups = useMemo(
    () => fieldPermsQuery.data?.groups ?? [],
    [fieldPermsQuery.data],
  );

  const allFields = useMemo<RoleFieldPermFieldDto[]>(
    () => groups.flatMap((group) => group.fields),
    [groups],
  );

  const handleClose = () => {
    setSelection({ roleId: null, formId: undefined, draftModes: {} });
    onClose();
  };

  const handleFormChange = (formId: string | undefined) => {
    setSelection({
      roleId: currentRoleId,
      formId,
      draftModes: {},
    });
  };

  const handleFieldModeChange = (
    fieldPath: string,
    mode: FieldPermissionMode,
  ) => {
    setSelection((prev) => ({
      roleId: currentRoleId,
      formId: prev.roleId === currentRoleId ? prev.formId : selectedFormId,
      draftModes: {
        ...(prev.roleId === currentRoleId ? prev.draftModes : {}),
        [fieldPath]: mode,
      },
    }));
  };

  const applyBatchMode = (mode: FieldPermissionMode) => {
    const next: Record<string, FieldPermissionMode> = {};
    for (const field of allFields) {
      next[field.fieldPath] = mode;
    }
    setSelection((prev) => ({
      roleId: currentRoleId,
      formId: prev.roleId === currentRoleId ? prev.formId : selectedFormId,
      draftModes: next,
    }));
  };

  const saveMutation = useMutation({
    mutationFn: async () => {
      if (!currentRoleId || !selectedFormId) {
        return;
      }
      const items = allFields.map((field) => ({
        fieldPath: field.fieldPath,
        mode: draftModes[field.fieldPath] ?? field.mode,
      }));
      await fieldPermApi.save(currentRoleId, selectedFormId, { items });
    },
    onSuccess: async () => {
      toast.success('字段权限保存成功');
      await queryClient.invalidateQueries({
        queryKey: ['roles', 'field-perms', currentRoleId, selectedFormId],
      });
      handleClose();
    },
  });

  const handleSave = async () => {
    if (!currentRoleId || !selectedFormId || allFields.length === 0) {
      return;
    }
    try {
      await saveMutation.mutateAsync();
    } catch {
      // Handled by http interceptor
    }
  };

  return (
    <Sheet open={open} onOpenChange={(next) => !next && handleClose()}>
      <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
        <SheetHeader className="border-b border-border px-6 py-4">
          <SheetTitle className="flex items-center gap-2">
            <SlidersHorizontal className="h-4 w-4 text-primary" />
            <span>{role ? `字段权限配置 - ${role.name}` : '字段权限配置'}</span>
          </SheetTitle>
          <SheetDescription>
            配置角色对低代码表单主表及子表字段的访问权限
          </SheetDescription>
        </SheetHeader>

        <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
          <div className="space-y-1.5">
            <Label htmlFor="field-perm-form-select">选择低代码表单</Label>
            <SimpleSelect
              id="field-perm-form-select"
              placeholder={formsQuery.isLoading ? '正在加载表单...' : '请选择低代码表单'}
              allowClear
              clearLabel="暂不选择"
              disabled={formsQuery.isLoading}
              value={selectedFormId ?? '__UNSELECTED__'}
              options={formOptions}
              onValueChange={(value) => handleFormChange(value || undefined)}
            />
          </div>

          {!selectedFormId ? (
            <div className="flex h-44 flex-col items-center justify-center rounded-xl border border-dashed border-border bg-muted/20 text-sm text-muted-foreground">
              请先选择一个低代码表单
            </div>
          ) : fieldPermsQuery.isLoading ? (
            <div className="flex h-44 items-center justify-center gap-2 text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 animate-spin" />
              <span>正在加载字段权限...</span>
            </div>
          ) : (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <p className="text-xs text-muted-foreground">
                  共 {allFields.length} 个字段（多角色取最宽松权限：可编辑 &gt; 只读 &gt; 隐藏）
                </p>
                <div className="flex flex-wrap items-center gap-1.5">
                  <Button
                    variant="outline"
                    size="sm"
                    disabled={allFields.length === 0}
                    onClick={() => applyBatchMode('Editable')}
                  >
                    全部可编辑
                  </Button>
                  <Button
                    variant="outline"
                    size="sm"
                    disabled={allFields.length === 0}
                    onClick={() => applyBatchMode('ReadOnly')}
                  >
                    全部只读
                  </Button>
                  <Button
                    variant="outline"
                    size="sm"
                    disabled={allFields.length === 0}
                    onClick={() => applyBatchMode('Hidden')}
                  >
                    全部隐藏
                  </Button>
                </div>
              </div>

              {groups.length === 0 ? (
                <div className="flex h-36 items-center justify-center rounded-xl border border-dashed border-border bg-muted/20 text-sm text-muted-foreground">
                  该表单暂无配置字段
                </div>
              ) : (
                <div className="space-y-3">
                  {groups.map((group) => (
                    <Card key={group.tableCode}>
                      <CardHeader className="border-b border-border/60 px-4 py-3">
                        <CardTitle className="flex flex-wrap items-center gap-2 text-sm">
                          <span>{group.tableName}</span>
                          <Badge variant={group.role === 1 ? 'info' : 'purple'}>
                            {group.role === 1 ? '主表' : '子表'}
                          </Badge>
                          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs font-normal text-muted-foreground">
                            {group.tableCode}
                          </code>
                        </CardTitle>
                      </CardHeader>
                      <CardContent className="p-3">
                        {group.fields.length === 0 ? (
                          <div className="py-4 text-center text-xs text-muted-foreground">
                            暂无字段
                          </div>
                        ) : (
                          <div className="space-y-2">
                            {group.fields.map((field) => {
                              const effectiveMode =
                                draftModes[field.fieldPath] ?? field.mode;
                              return (
                                <div
                                  key={field.fieldPath}
                                  data-testid={`field-perm-row-${field.fieldPath}`}
                                  className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-background px-3 py-2"
                                >
                                  <div className="flex min-w-0 flex-wrap items-center gap-2">
                                    <span className="text-sm font-medium text-foreground">
                                      {field.label}
                                    </span>
                                    <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
                                      {field.fieldPath}
                                    </code>
                                    <Badge variant="outline">{field.dataType}</Badge>
                                  </div>
                                  <Segmented<FieldPermissionMode>
                                    size="sm"
                                    value={effectiveMode}
                                    options={MODE_OPTIONS}
                                    onChange={(mode) =>
                                      handleFieldModeChange(field.fieldPath, mode)
                                    }
                                  />
                                </div>
                              );
                            })}
                          </div>
                        )}
                      </CardContent>
                    </Card>
                  ))}
                </div>
              )}
            </div>
          )}
        </div>

        <SheetFooter className="border-t border-border px-6 py-4">
          <Button variant="outline" onClick={handleClose}>
            取消
          </Button>
          <Button
            disabled={
              saveMutation.isPending ||
              !selectedFormId ||
              fieldPermsQuery.isLoading ||
              allFields.length === 0
            }
            onClick={handleSave}
          >
            {saveMutation.isPending ? (
              <>
                <Loader2 className="h-4 w-4 animate-spin" />
                保存中...
              </>
            ) : (
              '保存'
            )}
          </Button>
        </SheetFooter>
      </SheetContent>
    </Sheet>
  );
}
