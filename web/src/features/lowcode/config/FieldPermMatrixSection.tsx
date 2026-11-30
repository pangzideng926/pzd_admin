import { Fragment, useMemo } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Info, Loader2, Save, Shield } from 'lucide-react';
import { toast } from 'sonner';
import { Auth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { SimpleSelect } from '@/components/ui/select';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import type { FieldPermissionMode } from '@/shared/lowcode';
import {
  lowcodeFieldPermMatrixApi,
  type PageFieldPermMatrixDto,
  type SavePageFieldPermItem,
} from '../api';

export interface FieldPermMatrixSectionProps {
  selectedPageId: string | null;
  isCreatingNew: boolean;
  dirtyConfig: boolean;
  draftMatrix: Record<string, Record<string, FieldPermissionMode>>;
  onDraftMatrixChange: (
    next: Record<string, Record<string, FieldPermissionMode>>,
  ) => void;
}

const MODE_OPTIONS: ReadonlyArray<{ label: string; value: FieldPermissionMode }> = [
  { label: '可编辑', value: 'Editable' },
  { label: '只读', value: 'ReadOnly' },
  { label: '隐藏', value: 'Hidden' },
];

/**
 * Tab 7 角色 × 字段权限矩阵配置区块
 */
export function FieldPermMatrixSection({
  selectedPageId,
  isCreatingNew,
  dirtyConfig,
  draftMatrix,
  onDraftMatrixChange,
}: FieldPermMatrixSectionProps) {
  const queryClient = useQueryClient();

  const matrixQuery = useQuery({
    queryKey: ['lowcode', 'page-field-perms', selectedPageId],
    queryFn: () => lowcodeFieldPermMatrixApi.get(selectedPageId!),
    enabled: !isCreatingNew && Boolean(selectedPageId),
  });

  const data: PageFieldPermMatrixDto | undefined = matrixQuery.data;

  const effectiveMatrix = useMemo(() => {
    const base = data?.matrix ?? {};
    const merged: Record<string, Record<string, FieldPermissionMode>> = {};
    for (const role of data?.roles ?? []) {
      merged[role.roleId] = {
        ...(base[role.roleId] ?? {}),
        ...(draftMatrix[role.roleId] ?? {}),
      };
    }
    return merged;
  }, [data, draftMatrix]);

  const hasUnsavedMatrixChanges = useMemo(
    () => Object.keys(draftMatrix).length > 0,
    [draftMatrix],
  );

  const handleCellChange = (
    roleId: string,
    fieldPath: string,
    mode: FieldPermissionMode,
  ) => {
    const currentRoleDraft = {
      ...(effectiveMatrix[roleId] ?? {}),
      [fieldPath]: mode,
    };
    onDraftMatrixChange({
      ...draftMatrix,
      [roleId]: currentRoleDraft,
    });
  };

  const handleBatchRoleMode = (roleId: string, mode: FieldPermissionMode) => {
    if (!data) return;
    const nextRoleMap: Record<string, FieldPermissionMode> = {};
    for (const group of data.groups) {
      for (const field of group.fields) {
        nextRoleMap[field.fieldPath] = mode;
      }
    }
    onDraftMatrixChange({
      ...draftMatrix,
      [roleId]: nextRoleMap,
    });
  };

  const saveMatrixMutation = useMutation({
    mutationFn: async () => {
      if (!selectedPageId || !data) return;
      const items: SavePageFieldPermItem[] = [];
      for (const role of data.roles) {
        const roleRow = effectiveMatrix[role.roleId] ?? {};
        for (const group of data.groups) {
          for (const field of group.fields) {
            items.push({
              roleId: role.roleId,
              fieldPath: field.fieldPath,
              mode: roleRow[field.fieldPath] ?? 'Editable',
            });
          }
        }
      }
      await lowcodeFieldPermMatrixApi.save(selectedPageId, { items });
    },
    onSuccess: async () => {
      toast.success('角色 × 字段权限矩阵保存成功');
      onDraftMatrixChange({});
      await queryClient.invalidateQueries({
        queryKey: ['lowcode', 'page-field-perms', selectedPageId],
      });
    },
  });

  if (isCreatingNew || !selectedPageId) {
    return (
      <div className="space-y-3 rounded-xl border border-border bg-muted/20 p-4">
        <div className="flex items-center gap-2">
          <Shield className="h-4 w-4 text-primary" />
          <h3 className="text-sm font-semibold text-foreground">
            角色 × 字段权限矩阵
          </h3>
        </div>
        <Alert>
          <Info className="h-4 w-4" />
          <AlertTitle className="text-xs font-semibold">请先保存页面草稿</AlertTitle>
          <AlertDescription className="text-xs">
            当前页面尚未保存到服务端，请先点击右上角“保存草稿”，随后即可在此批量配置各角色对主表及明细字段的可编辑 / 只读 / 隐藏权限。
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  return (
    <div className="space-y-3 rounded-xl border border-border bg-card p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="space-y-0.5">
          <div className="flex items-center gap-2">
            <Shield className="h-4 w-4 text-primary" />
            <h3 className="text-sm font-semibold text-foreground">
              角色 × 字段权限矩阵
            </h3>
            {hasUnsavedMatrixChanges ? (
              <Badge variant="warning" className="text-[10px]">
                矩阵有未保存更改
              </Badge>
            ) : null}
          </div>
          <p className="text-xs text-muted-foreground">
            按单头与子表分组配置不同角色对字段的可见性与只读策略，并在“预览”页即时模拟效果。
          </p>
        </div>

        <Auth code="lowcode:page:update">
          <Button
            type="button"
            size="sm"
            disabled={
              matrixQuery.isLoading ||
              saveMatrixMutation.isPending ||
              !data ||
              data.roles.length === 0 ||
              data.groups.every((g) => g.fields.length === 0)
            }
            onClick={() => void saveMatrixMutation.mutateAsync()}
          >
            {saveMatrixMutation.isPending ? (
              <Loader2 className="h-3.5 w-3.5 animate-spin" />
            ) : (
              <Save className="h-3.5 w-3.5" />
            )}
            保存权限矩阵
          </Button>
        </Auth>
      </div>

      {dirtyConfig ? (
        <Alert>
          <Info className="h-4 w-4" />
          <AlertDescription className="text-xs">
            当前页面配置存在未保存修改，如需同步新增或修改的字段到权限矩阵，请先点击右上角“保存草稿”。
          </AlertDescription>
        </Alert>
      ) : null}

      {matrixQuery.isLoading ? (
        <div className="flex items-center justify-center gap-2 py-10 text-xs text-muted-foreground">
          <Loader2 className="h-4 w-4 animate-spin" />
          <span>正在加载角色与字段权限矩阵...</span>
        </div>
      ) : !data || data.roles.length === 0 ? (
        <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
          当前租户暂无启用角色，请先在系统角色管理中创建并启用角色。
        </div>
      ) : data.groups.every((g) => g.fields.length === 0) ? (
        <div className="rounded-lg border border-dashed border-border py-10 text-center text-xs text-muted-foreground">
          当前页面暂无可用字段，请先在单头或单身中配置字段并保存草稿。
        </div>
      ) : (
        <div className="overflow-x-auto rounded-lg border border-border">
          <Table aria-label="角色字段权限矩阵">
            <TableHeader>
              <TableRow>
                <TableHead className="min-w-52">字段分组 / 路径</TableHead>
                {data.roles.map((role) => (
                  <TableHead key={role.roleId} className="min-w-36">
                    <div className="space-y-1">
                      <div className="font-semibold text-foreground">
                        {role.roleName}
                      </div>
                      <div className="flex items-center gap-1">
                        <button
                          type="button"
                          className="cursor-pointer text-[10px] font-normal text-primary hover:underline"
                          onClick={() => handleBatchRoleMode(role.roleId, 'Editable')}
                        >
                          全可编
                        </button>
                        <span className="text-muted-foreground">·</span>
                        <button
                          type="button"
                          className="cursor-pointer text-[10px] font-normal text-primary hover:underline"
                          onClick={() => handleBatchRoleMode(role.roleId, 'ReadOnly')}
                        >
                          全只读
                        </button>
                        <span className="text-muted-foreground">·</span>
                        <button
                          type="button"
                          className="cursor-pointer text-[10px] font-normal text-destructive hover:underline"
                          onClick={() => handleBatchRoleMode(role.roleId, 'Hidden')}
                        >
                          全隐藏
                        </button>
                      </div>
                    </div>
                  </TableHead>
                ))}
              </TableRow>
            </TableHeader>
            <TableBody>
              {data.groups.map((group) => (
                <Fragment key={`group-${group.tableCode}`}>
                  <TableRow
                    className="bg-muted/40 hover:bg-muted/40"
                  >
                    <TableCell
                      colSpan={data.roles.length + 1}
                      className="py-2 text-xs font-semibold text-foreground"
                    >
                      <div className="flex items-center gap-2">
                        <Badge variant={group.role === 1 ? 'info' : 'purple'}>
                          {group.role === 1 ? '单头' : '明细'}
                        </Badge>
                        <span>{group.tableName}</span>
                        <code className="font-mono text-[11px] font-normal text-muted-foreground">
                          {group.tableCode}
                        </code>
                      </div>
                    </TableCell>
                  </TableRow>

                  {group.fields.map((field) => (
                    <TableRow key={field.fieldPath}>
                      <TableCell className="py-2">
                        <div className="space-y-0.5">
                          <div className="text-xs font-medium text-foreground">
                            {field.label}
                          </div>
                          <div className="flex items-center gap-1.5 text-[11px] text-muted-foreground">
                            <code className="font-mono">{field.fieldPath}</code>
                            <span>· {field.dataType}</span>
                          </div>
                        </div>
                      </TableCell>
                      {data.roles.map((role) => {
                        const mode =
                          effectiveMatrix[role.roleId]?.[field.fieldPath] ??
                          'Editable';
                        return (
                          <TableCell key={`${role.roleId}-${field.fieldPath}`} className="py-2">
                            <SimpleSelect
                              aria-label={`${role.roleName}-${field.label}-权限`}
                              className="h-8 text-xs"
                              value={mode}
                              options={MODE_OPTIONS}
                              onValueChange={(val) =>
                                handleCellChange(
                                  role.roleId,
                                  field.fieldPath,
                                  val as FieldPermissionMode,
                                )
                              }
                            />
                          </TableCell>
                        );
                      })}
                    </TableRow>
                  ))}
                </Fragment>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </div>
  );
}
