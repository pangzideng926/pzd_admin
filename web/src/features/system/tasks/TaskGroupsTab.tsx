import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Edit,
  Loader2,
  Plus,
  RotateCcw,
  Search,
  Trash2,
  Users,
} from 'lucide-react';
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
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Switch } from '@/components/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { taskGroupsApi } from './api';
import type {
  TaskGroupDto,
  TaskGroupMemberItem,
  TaskGroupQuery,
  TaskGroupSaveRequest,
} from './types';

interface GroupFormState {
  code: string;
  name: string;
  leaderUserId: string;
  status: string;
}

const EMPTY_GROUP_FORM: GroupFormState = {
  code: '',
  name: '',
  leaderUserId: '',
  status: '1',
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

export function TaskGroupsTab() {
  const queryClient = useQueryClient();

  const [keywordInput, setKeywordInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [query, setQuery] = useState<TaskGroupQuery>({ page: 1, pageSize: 10 });

  const [formOpen, setFormOpen] = useState(false);
  const [editingGroup, setEditingGroup] = useState<TaskGroupDto | null>(null);
  const [form, setForm] = useState<GroupFormState>(EMPTY_GROUP_FORM);
  const [formError, setFormError] = useState<string | null>(null);

  const [deletingGroup, setDeletingGroup] = useState<TaskGroupDto | null>(null);

  const [memberTarget, setMemberTarget] = useState<TaskGroupDto | null>(null);
  const [memberDrafts, setMemberDrafts] = useState<
    Array<{ userId: string; isLeader: boolean }>
  >([]);
  const [newMemberUserId, setNewMemberUserId] = useState('');
  const [newMemberLeader, setNewMemberLeader] = useState(false);
  const [memberError, setMemberError] = useState<string | null>(null);

  const pageQuery = useQuery({
    queryKey: ['task-groups', query],
    queryFn: () => taskGroupsApi.page(query),
  });

  const groupDetailQuery = useQuery({
    queryKey: ['task-groups', 'detail', memberTarget?.id],
    queryFn: () => taskGroupsApi.get(memberTarget!.id),
    enabled: Boolean(memberTarget),
  });

  const saveMutation = useMutation({
    mutationFn: (payload: { id?: string; body: TaskGroupSaveRequest }) =>
      payload.id
        ? taskGroupsApi.update(payload.id, payload.body)
        : taskGroupsApi.create(payload.body),
    onSuccess: async () => {
      toast.success(editingGroup ? '任务组已更新' : '任务组已创建');
      setFormOpen(false);
      setEditingGroup(null);
      await queryClient.invalidateQueries({ queryKey: ['task-groups'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => taskGroupsApi.remove(id),
    onSuccess: async () => {
      toast.success('任务组已删除');
      setDeletingGroup(null);
      await queryClient.invalidateQueries({ queryKey: ['task-groups'] });
    },
  });

  const setMembersMutation = useMutation({
    mutationFn: (payload: { id: string; members: TaskGroupMemberItem[] }) =>
      taskGroupsApi.setMembers(payload.id, { members: payload.members }),
    onSuccess: async () => {
      toast.success('任务组成员已保存');
      setMemberTarget(null);
      await queryClient.invalidateQueries({ queryKey: ['task-groups'] });
    },
  });

  const openCreateModal = () => {
    setEditingGroup(null);
    setForm(EMPTY_GROUP_FORM);
    setFormError(null);
    setFormOpen(true);
  };

  const openEditModal = (group: TaskGroupDto) => {
    setEditingGroup(group);
    setForm({
      code: group.code,
      name: group.name,
      leaderUserId: group.leaderUserId ?? '',
      status: String(group.status),
    });
    setFormError(null);
    setFormOpen(true);
  };

  const openMembersSheet = async (group: TaskGroupDto) => {
    setMemberTarget(group);
    setNewMemberUserId('');
    setNewMemberLeader(false);
    setMemberError(null);
    try {
      const detail = await taskGroupsApi.get(group.id);
      setMemberDrafts(
        detail.members.map((m) => ({
          userId: String(m.userId),
          isLeader: m.isLeader,
        })),
      );
    } catch {
      setMemberDrafts([]);
    }
  };

  const handleFormSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const code = form.code.trim();
    const name = form.name.trim();
    if (!code) {
      setFormError('处理组编码不能为空');
      return;
    }
    if (!name) {
      setFormError('处理组名称不能为空');
      return;
    }

    const trimmedLeader = form.leaderUserId.trim();
    if (trimmedLeader && (!Number.isInteger(Number(trimmedLeader)) || Number(trimmedLeader) <= 0)) {
      setFormError('组长用户 ID 必须为大于 0 的整数');
      return;
    }

    setFormError(null);
    await saveMutation.mutateAsync({
      id: editingGroup?.id,
      body: {
        code,
        name,
        leaderUserId: trimmedLeader ? trimmedLeader : null,
        status: Number(form.status),
      },
    });
  };

  const handleAddMember = () => {
    const trimmed = newMemberUserId.trim();
    const parsed = Number(trimmed);
    if (!trimmed || !Number.isInteger(parsed) || parsed <= 0) {
      setMemberError('请输入大于 0 的用户 ID');
      return;
    }
    if (memberDrafts.some((m) => m.userId === trimmed)) {
      setMemberError('该用户已在成员列表中');
      return;
    }
    setMemberError(null);
    setMemberDrafts((prev) => [
      ...prev,
      { userId: trimmed, isLeader: newMemberLeader },
    ]);
    setNewMemberUserId('');
    setNewMemberLeader(false);
  };

  const handleSaveMembers = async () => {
    if (!memberTarget) {
      return;
    }
    await setMembersMutation.mutateAsync({
      id: memberTarget.id,
      members: memberDrafts.map((m) => ({
        userId: m.userId,
        isLeader: m.isLeader,
      })),
    });
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      ...(keywordInput.trim() ? { keyword: keywordInput.trim() } : {}),
      ...(statusInput !== '' ? { status: Number(statusInput) } : {}),
    }));
  };

  const handleReset = () => {
    setKeywordInput('');
    setStatusInput('');
    setQuery((prev) => ({ page: 1, pageSize: prev.pageSize ?? 10 }));
  };

  const columns = useMemo<ColumnDef<TaskGroupDto>[]>(
    () => [
      {
        accessorKey: 'code',
        header: '处理组编码',
        size: 160,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
            {row.original.code}
          </code>
        ),
      },
      {
        accessorKey: 'name',
        header: '处理组名称',
        size: 180,
        cell: ({ row }) => (
          <span className="font-medium text-foreground">{row.original.name}</span>
        ),
      },
      {
        accessorKey: 'leaderUserId',
        header: '组长用户 ID',
        size: 140,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.leaderUserId || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'memberCount',
        header: '成员数',
        size: 100,
        cell: ({ row }) => (
          <Badge variant="secondary" className="tabular-nums">
            {row.original.memberCount}
          </Badge>
        ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 100,
        cell: ({ row }) => (
          <Badge variant={row.original.status === 1 ? 'success' : 'secondary'}>
            {row.original.status === 1 ? '启用' : '停用'}
          </Badge>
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
        size: 220,
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            <Auth code="system:task:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-sky-600 hover:text-sky-700"
                onClick={() => openMembersSheet(row.original)}
              >
                <Users className="h-3.5 w-3.5" />
                成员
              </Button>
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
                onClick={() => setDeletingGroup(row.original)}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            </Auth>
          </div>
        ),
      },
    ],
    [],
  );

  return (
    <div className="space-y-4">
      <DataTable<TaskGroupDto>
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
              新增任务组
            </Button>
          </Auth>
        }
        searchSlot={
          <form className="flex flex-wrap items-center gap-2" onSubmit={handleSearch}>
            <div className="relative w-52">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="任务组关键字"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                placeholder="编码 / 名称"
                className="h-8 pl-8 text-xs"
              />
            </div>

            <SimpleSelect
              aria-label="任务组状态筛选"
              className="h-8 w-32 text-xs"
              allowClear
              clearLabel="全部状态"
              placeholder="状态"
              value={statusInput}
              options={[
                { value: '1', label: '启用' },
                { value: '0', label: '停用' },
              ]}
              onValueChange={setStatusInput}
            />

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
              {editingGroup ? '编辑任务处理组' : '新增任务处理组'}
            </DialogTitle>
            <DialogDescription>
              维护处理组编码、名称、默认组长与启用状态
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleFormSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="group-code">处理组编码 *</Label>
              <Input
                id="group-code"
                value={form.code}
                onChange={(e) => setForm((p) => ({ ...p, code: e.target.value }))}
                placeholder="如 qa_team"
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="group-name">处理组名称 *</Label>
              <Input
                id="group-name"
                value={form.name}
                onChange={(e) => setForm((p) => ({ ...p, name: e.target.value }))}
                placeholder="如 质检复核组"
              />
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="group-leader">组长用户 ID</Label>
                <Input
                  id="group-leader"
                  value={form.leaderUserId}
                  onChange={(e) =>
                    setForm((p) => ({ ...p, leaderUserId: e.target.value }))
                  }
                  placeholder="可选用户 ID"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="group-status">状态</Label>
                <SimpleSelect
                  id="group-status"
                  aria-label="任务组状态"
                  value={form.status}
                  options={[
                    { value: '1', label: '启用' },
                    { value: '0', label: '停用' },
                  ]}
                  onValueChange={(val) => setForm((p) => ({ ...p, status: val }))}
                />
              </div>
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

      <Sheet
        open={Boolean(memberTarget)}
        onOpenChange={(open) => !open && setMemberTarget(null)}
      >
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>处理组成员管理：{memberTarget?.name}</SheetTitle>
            <SheetDescription>
              添加或移除处理组成员，并设置组长标识用于超时提醒抄送
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
            <div className="flex flex-wrap items-end gap-2 rounded-lg border border-border bg-muted/20 p-3">
              <div className="min-w-40 flex-1 space-y-1">
                <Label htmlFor="group-member-user-id" className="text-xs">
                  成员用户 ID
                </Label>
                <Input
                  id="group-member-user-id"
                  value={newMemberUserId}
                  onChange={(e) => setNewMemberUserId(e.target.value)}
                  placeholder="输入用户 ID"
                  className="h-8 text-xs"
                />
              </div>
              <div className="flex items-center gap-2 pb-1">
                <Switch
                  id="group-member-is-leader"
                  checked={newMemberLeader}
                  onCheckedChange={setNewMemberLeader}
                />
                <Label htmlFor="group-member-is-leader" className="text-xs">
                  设为组长
                </Label>
              </div>
              <Button type="button" size="sm" onClick={handleAddMember}>
                <Plus className="h-3.5 w-3.5" />
                添加
              </Button>
            </div>

            {memberError ? (
              <p className="text-xs font-medium text-destructive">{memberError}</p>
            ) : null}

            {groupDetailQuery.isLoading ? (
              <div className="flex h-28 items-center justify-center gap-2 text-sm text-muted-foreground">
                <Loader2 className="h-4 w-4 animate-spin" />
                <span>正在加载成员...</span>
              </div>
            ) : (
              <div className="overflow-hidden rounded-lg border border-border">
                <Table>
                  <TableHeader>
                    <TableRow className="hover:bg-transparent">
                      <TableHead>用户 ID</TableHead>
                      <TableHead className="w-28">组长</TableHead>
                      <TableHead className="w-24">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {memberDrafts.length === 0 ? (
                      <TableRow className="hover:bg-transparent">
                        <TableCell
                          colSpan={3}
                          className="h-20 text-center text-xs text-muted-foreground"
                        >
                          暂无成员，请在上方输入用户 ID 添加
                        </TableCell>
                      </TableRow>
                    ) : (
                      memberDrafts.map((member) => (
                        <TableRow key={member.userId}>
                          <TableCell className="font-mono text-xs">
                            {member.userId}
                          </TableCell>
                          <TableCell>
                            <Switch
                              aria-label={`成员 ${member.userId} 组长开关`}
                              checked={member.isLeader}
                              onCheckedChange={(checked) =>
                                setMemberDrafts((prev) =>
                                  prev.map((m) =>
                                    m.userId === member.userId
                                      ? { ...m, isLeader: checked }
                                      : m,
                                  ),
                                )
                              }
                            />
                          </TableCell>
                          <TableCell>
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                              onClick={() =>
                                setMemberDrafts((prev) =>
                                  prev.filter((m) => m.userId !== member.userId),
                                )
                              }
                            >
                              移除
                            </Button>
                          </TableCell>
                        </TableRow>
                      ))
                    )}
                  </TableBody>
                </Table>
              </div>
            )}
          </div>

          <SheetFooter className="border-t border-border px-6 py-4">
            <Button
              type="button"
              variant="outline"
              onClick={() => setMemberTarget(null)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={setMembersMutation.isPending}
              onClick={handleSaveMembers}
            >
              {setMembersMutation.isPending ? '保存中...' : '保存成员'}
            </Button>
          </SheetFooter>
        </SheetContent>
      </Sheet>

      <ConfirmDialog
        open={Boolean(deletingGroup)}
        onOpenChange={(open) => !open && setDeletingGroup(null)}
        title="确认删除任务处理组？"
        description={
          deletingGroup
            ? `确定要删除处理组「${deletingGroup.name} (${deletingGroup.code})」吗？`
            : undefined
        }
        confirmText="确认删除"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deletingGroup) {
            await deleteMutation.mutateAsync(deletingGroup.id);
          }
        }}
      />
    </div>
  );
}
