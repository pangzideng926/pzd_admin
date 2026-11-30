import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import { Edit, Plus, RotateCcw, Search, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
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
import { SimpleSelect } from '@/components/ui/select';
import { taskEscalationsApi, taskGroupsApi } from './api';
import type {
  TaskEscalationDto,
  TaskEscalationQuery,
  TaskEscalationSaveRequest,
} from './types';

interface EscalationFormState {
  taskType: string;
  level: string;
  afterMinutes: string;
  toGroupId: string;
}

const EMPTY_FORM: EscalationFormState = {
  taskType: '',
  level: '1',
  afterMinutes: '30',
  toGroupId: '',
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

export function TaskEscalationsTab() {
  const queryClient = useQueryClient();

  const [taskTypeInput, setTaskTypeInput] = useState('');
  const [query, setQuery] = useState<TaskEscalationQuery>({
    page: 1,
    pageSize: 10,
  });

  const [formOpen, setFormOpen] = useState(false);
  const [editingRule, setEditingRule] = useState<TaskEscalationDto | null>(null);
  const [form, setForm] = useState<EscalationFormState>(EMPTY_FORM);
  const [formError, setFormError] = useState<string | null>(null);

  const [deletingRule, setDeletingRule] = useState<TaskEscalationDto | null>(null);

  const pageQuery = useQuery({
    queryKey: ['task-escalations', query],
    queryFn: () => taskEscalationsApi.page(query),
  });

  const groupsQuery = useQuery({
    queryKey: ['task-groups', 'all'],
    queryFn: () => taskGroupsApi.getAll(),
    staleTime: 60 * 1000,
  });

  const groupMap = useMemo(() => {
    const map = new Map<string, string>();
    for (const g of groupsQuery.data ?? []) {
      map.set(String(g.id), `${g.name} (${g.code})`);
    }
    return map;
  }, [groupsQuery.data]);

  const saveMutation = useMutation({
    mutationFn: (payload: { id?: string; body: TaskEscalationSaveRequest }) =>
      payload.id
        ? taskEscalationsApi.update(payload.id, payload.body)
        : taskEscalationsApi.create(payload.body),
    onSuccess: async () => {
      toast.success(editingRule ? '升级策略已更新' : '升级策略已创建');
      setFormOpen(false);
      setEditingRule(null);
      await queryClient.invalidateQueries({ queryKey: ['task-escalations'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => taskEscalationsApi.remove(id),
    onSuccess: async () => {
      toast.success('升级策略已删除');
      setDeletingRule(null);
      await queryClient.invalidateQueries({ queryKey: ['task-escalations'] });
    },
  });

  const openCreateModal = () => {
    setEditingRule(null);
    setForm({
      ...EMPTY_FORM,
      toGroupId: groupsQuery.data?.[0]?.id ? String(groupsQuery.data[0].id) : '',
    });
    setFormError(null);
    setFormOpen(true);
  };

  const openEditModal = (rule: TaskEscalationDto) => {
    setEditingRule(rule);
    setForm({
      taskType: rule.taskType,
      level: String(rule.level),
      afterMinutes: String(rule.afterMinutes),
      toGroupId: String(rule.toGroupId),
    });
    setFormError(null);
    setFormOpen(true);
  };

  const handleFormSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const taskType = form.taskType.trim();
    const level = Number(form.level);
    const afterMinutes = Number(form.afterMinutes);
    const toGroupId = form.toGroupId.trim();

    if (!taskType) {
      setFormError('任务类型不能为空');
      return;
    }
    if (!Number.isInteger(level) || level <= 0) {
      setFormError('升级等级必须为大于 0 的整数');
      return;
    }
    if (!Number.isInteger(afterMinutes) || afterMinutes <= 0) {
      setFormError('超时分钟数必须为大于 0 的整数');
      return;
    }
    if (!toGroupId || Number(toGroupId) <= 0) {
      setFormError('请选择或输入目标处理组');
      return;
    }

    setFormError(null);
    await saveMutation.mutateAsync({
      id: editingRule?.id,
      body: {
        taskType,
        level,
        afterMinutes,
        toGroupId,
      },
    });
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      ...(taskTypeInput.trim() ? { taskType: taskTypeInput.trim() } : {}),
    }));
  };

  const handleReset = () => {
    setTaskTypeInput('');
    setQuery((prev) => ({ page: 1, pageSize: prev.pageSize ?? 10 }));
  };

  const columns = useMemo<ColumnDef<TaskEscalationDto>[]>(
    () => [
      {
        accessorKey: 'taskType',
        header: '任务类型',
        size: 180,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
            {row.original.taskType}
          </code>
        ),
      },
      {
        accessorKey: 'level',
        header: '升级等级',
        size: 110,
        cell: ({ row }) => (
          <Badge variant="indigo" className="tabular-nums">
            Level {row.original.level}
          </Badge>
        ),
      },
      {
        accessorKey: 'afterMinutes',
        header: '超时阈值（分钟）',
        size: 140,
        cell: ({ row }) => (
          <span className="tabular-nums font-medium">
            {row.original.afterMinutes} 分钟
          </span>
        ),
      },
      {
        accessorKey: 'toGroupId',
        header: '升级目标处理组',
        cell: ({ row }) => (
          <span className="text-sm text-foreground">
            {groupMap.get(String(row.original.toGroupId)) ??
              `组 #${row.original.toGroupId}`}
          </span>
        ),
      },
      {
        accessorKey: 'createdAt',
        header: '创建时间',
        size: 170,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 150,
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            <Auth code="system:task:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditModal(row.original)}
              >
                <Edit className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:task:delete">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                onClick={() => setDeletingRule(row.original)}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            </Auth>
          </div>
        ),
      },
    ],
    [groupMap],
  );

  const groupOptions = (groupsQuery.data ?? []).map((g) => ({
    value: String(g.id),
    label: `${g.name} (${g.code})`,
  }));

  return (
    <div className="space-y-4">
      <DataTable<TaskEscalationDto>
        data={pageQuery.data?.items ?? []}
        columns={columns}
        loading={pageQuery.isLoading || pageQuery.isFetching}
        page={query.page ?? 1}
        pageSize={query.pageSize ?? 10}
        total={pageQuery.data?.total ?? 0}
        onPageChange={(page, pageSize) =>
          setQuery((prev) => ({ ...prev, page, pageSize }))
        }
        actionsSlot={
          <Auth code="system:task:create">
            <Button size="sm" onClick={openCreateModal}>
              <Plus className="h-4 w-4" />
              新增升级策略
            </Button>
          </Auth>
        }
        searchSlot={
          <form className="flex flex-wrap items-center gap-2" onSubmit={handleSearch}>
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="升级策略任务类型筛选"
                value={taskTypeInput}
                onChange={(e) => setTaskTypeInput(e.target.value)}
                placeholder="任务类型 taskType"
                className="h-8 pl-8 text-xs"
              />
            </div>
            <Button type="submit" variant="secondary" size="sm">
              查询
            </Button>
            <Button type="button" variant="ghost" size="sm" onClick={handleReset}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </form>
        }
      />

      <Dialog open={formOpen} onOpenChange={setFormOpen}>
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>
              {editingRule ? '编辑超时升级策略' : '新增超时升级策略'}
            </DialogTitle>
            <DialogDescription>
              配置任务超时后逐级转交的目标处理组及超时分钟数
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleFormSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="esc-task-type">任务类型 *</Label>
              <Input
                id="esc-task-type"
                value={form.taskType}
                onChange={(e) =>
                  setForm((p) => ({ ...p, taskType: e.target.value }))
                }
                placeholder="如 approval_review"
              />
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="esc-level">升级等级 *</Label>
                <Input
                  id="esc-level"
                  type="number"
                  min={1}
                  step={1}
                  value={form.level}
                  onChange={(e) => setForm((p) => ({ ...p, level: e.target.value }))}
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="esc-minutes">超时分钟数 *</Label>
                <Input
                  id="esc-minutes"
                  type="number"
                  min={1}
                  step={1}
                  value={form.afterMinutes}
                  onChange={(e) =>
                    setForm((p) => ({ ...p, afterMinutes: e.target.value }))
                  }
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="esc-to-group">目标处理组 *</Label>
              {groupOptions.length > 0 ? (
                <SimpleSelect
                  id="esc-to-group"
                  aria-label="目标处理组"
                  value={form.toGroupId}
                  placeholder="请选择处理组"
                  options={groupOptions}
                  onValueChange={(val) =>
                    setForm((p) => ({ ...p, toGroupId: val }))
                  }
                />
              ) : (
                <Input
                  id="esc-to-group"
                  value={form.toGroupId}
                  onChange={(e) =>
                    setForm((p) => ({ ...p, toGroupId: e.target.value }))
                  }
                  placeholder="请输入目标处理组 ID"
                />
              )}
            </div>

            {formError ? (
              <p className="text-xs font-medium text-destructive">{formError}</p>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setFormOpen(false)}
              >
                取消
              </Button>
              <Button type="submit" disabled={saveMutation.isPending}>
                {saveMutation.isPending ? '保存中...' : '保存'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(deletingRule)}
        onOpenChange={(open) => !open && setDeletingRule(null)}
        title="确认删除超时升级策略？"
        description={
          deletingRule
            ? `确定要删除「${deletingRule.taskType}」Level ${deletingRule.level} 升级规则吗？`
            : undefined
        }
        confirmText="确认删除"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deletingRule) {
            await deleteMutation.mutateAsync(deletingRule.id);
          }
        }}
      />
    </div>
  );
}
