import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlarmClock,
  CheckCircle2,
  ExternalLink,
  Eye,
  Hand,
  Loader2,
  Play,
  Plus,
  RotateCcw,
  Search,
  Send,
  UserPlus,
  XCircle,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { roleApi, userApi } from '@/app/http';
import { Auth, useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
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
import { PageHeader } from '@/components/ui/page-header';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import { TaskEscalationsTab } from './TaskEscalationsTab';
import { TaskGroupsTab } from './TaskGroupsTab';
import { taskGroupsApi, tasksApi } from './api';
import {
  resolveTaskLinkPath,
  TaskAssigneeTypes,
  TaskLogActions,
  TaskScope,
  TaskStatuses,
  type TaskAssignRequest,
  type TaskCreateRequest,
  type TaskDto,
  type TaskPageQuery,
} from './types';

const STATUS_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  [TaskStatuses.Open]: { label: '待处理', variant: 'warning' },
  [TaskStatuses.InProgress]: { label: '处理中', variant: 'info' },
  [TaskStatuses.Done]: { label: '待确认', variant: 'indigo' },
  [TaskStatuses.Closed]: { label: '已关闭', variant: 'success' },
  [TaskStatuses.Cancelled]: { label: '已取消', variant: 'secondary' },
};

const ASSIGNEE_TYPE_LABELS: Record<string, string> = {
  [TaskAssigneeTypes.User]: '用户 (User)',
  [TaskAssigneeTypes.Role]: '角色 (Role)',
  [TaskAssigneeTypes.Group]: '处理组 (Group)',
};

const LOG_ACTION_LABELS: Record<string, string> = {
  [TaskLogActions.Create]: '创建任务',
  [TaskLogActions.Assign]: '指派/认领',
  [TaskLogActions.Start]: '开始处理',
  [TaskLogActions.Complete]: '提交完成',
  [TaskLogActions.Confirm]: '确认关闭',
  [TaskLogActions.Reject]: '驳回退回',
  [TaskLogActions.Escalate]: '超时升级',
  [TaskLogActions.Remind]: '超时提醒',
  [TaskLogActions.Cancel]: '取消任务',
};

interface CreateFormState {
  type: string;
  title: string;
  content: string;
  assigneeType: string;
  assigneeId: string;
  dueAt: string;
  linkPage: string;
  linkId: string;
  requireReporterConfirm: boolean;
}

const EMPTY_CREATE_FORM: CreateFormState = {
  type: '',
  title: '',
  content: '',
  assigneeType: TaskAssigneeTypes.User,
  assigneeId: '',
  dueAt: '',
  linkPage: '',
  linkId: '',
  requireReporterConfirm: false,
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function TasksPageContent({
  onNavigate,
}: {
  onNavigate?: (path: string) => void;
}) {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const [mainTab, setMainTab] = useState<'tasks' | 'groups' | 'escalations'>(
    'tasks',
  );
  const [scope, setScope] = useState<TaskScope>(TaskScope.My);
  const [statusInput, setStatusInput] = useState('');
  const [typeInput, setTypeInput] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [query, setQuery] = useState<TaskPageQuery>({
    scope: TaskScope.My,
    page: 1,
    pageSize: 10,
  });

  const [detailTask, setDetailTask] = useState<TaskDto | null>(null);

  const [createOpen, setCreateOpen] = useState(false);
  const [createForm, setCreateForm] = useState<CreateFormState>(EMPTY_CREATE_FORM);
  const [createError, setCreateError] = useState<string | null>(null);

  const [rejectTarget, setRejectTarget] = useState<TaskDto | null>(null);
  const [rejectNote, setRejectNote] = useState('');
  const [rejectError, setRejectError] = useState<string | null>(null);

  const [assignTarget, setAssignTarget] = useState<TaskDto | null>(null);
  const [assignType, setAssignType] = useState<string>(TaskAssigneeTypes.User);
  const [assignId, setAssignId] = useState('');
  const [assignNote, setAssignNote] = useState('');
  const [assignError, setAssignError] = useState<string | null>(null);

  const [cancelTarget, setCancelTarget] = useState<TaskDto | null>(null);

  const pageQuery = useQuery({
    queryKey: ['tasks', 'list', query],
    queryFn: () => tasksApi.page(query),
  });

  const detailQuery = useQuery({
    queryKey: ['tasks', 'detail', detailTask?.id],
    queryFn: () => tasksApi.get(detailTask!.id),
    enabled: Boolean(detailTask),
  });

  const groupsQuery = useQuery({
    queryKey: ['task-groups', 'all'],
    queryFn: () => taskGroupsApi.getAll(),
    enabled: hasPermission('system:task:select'),
    staleTime: 60 * 1000,
  });

  const usersQuery = useQuery({
    queryKey: ['tasks', 'ref-users'],
    queryFn: () => userApi.page({ page: 1, pageSize: 100 }),
    enabled:
      (createOpen || Boolean(assignTarget)) && hasPermission('system:user:select'),
    staleTime: 60 * 1000,
  });

  const rolesQuery = useQuery({
    queryKey: ['tasks', 'ref-roles'],
    queryFn: () => roleApi.list(),
    enabled:
      (createOpen || Boolean(assignTarget)) && hasPermission('system:role:select'),
    staleTime: 60 * 1000,
  });

  const groupNameMap = useMemo(() => {
    const map = new Map<string, string>();
    for (const g of groupsQuery.data ?? []) {
      map.set(String(g.id), g.name);
    }
    return map;
  }, [groupsQuery.data]);

  const invalidateTasks = async () => {
    await queryClient.invalidateQueries({ queryKey: ['tasks'] });
  };

  const createMutation = useMutation({
    mutationFn: (body: TaskCreateRequest) => tasksApi.create(body),
    onSuccess: async () => {
      toast.success('任务创建成功');
      setCreateOpen(false);
      setCreateForm(EMPTY_CREATE_FORM);
      await invalidateTasks();
    },
  });

  const claimMutation = useMutation({
    mutationFn: (id: string) => tasksApi.claim(id),
    onSuccess: async (updated) => {
      toast.success('任务已认领并开始处理');
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const startMutation = useMutation({
    mutationFn: (id: string) => tasksApi.start(id),
    onSuccess: async (updated) => {
      toast.success('任务已开始处理');
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const completeMutation = useMutation({
    mutationFn: (id: string) => tasksApi.complete(id),
    onSuccess: async (updated) => {
      toast.success(
        updated.status === TaskStatuses.Done
          ? '任务已提交完成，等待提报人确认'
          : '任务已完成并关闭',
      );
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const confirmMutation = useMutation({
    mutationFn: (id: string) => tasksApi.confirm(id),
    onSuccess: async (updated) => {
      toast.success('已确认关闭任务');
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const rejectMutation = useMutation({
    mutationFn: (payload: { id: string; note: string }) =>
      tasksApi.reject(payload.id, { note: payload.note }),
    onSuccess: async (updated) => {
      toast.success('任务已驳回');
      setRejectTarget(null);
      setRejectNote('');
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const assignMutation = useMutation({
    mutationFn: (payload: { id: string; body: TaskAssignRequest }) =>
      tasksApi.assign(payload.id, payload.body),
    onSuccess: async (updated) => {
      toast.success('任务已重新指派');
      setAssignTarget(null);
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const cancelMutation = useMutation({
    mutationFn: (id: string) => tasksApi.cancel(id),
    onSuccess: async (updated) => {
      toast.success('任务已取消');
      setCancelTarget(null);
      if (detailTask?.id === updated.id) setDetailTask(updated);
      await invalidateTasks();
    },
  });

  const scanTimeoutsMutation = useMutation({
    mutationFn: () => tasksApi.scanTimeouts(),
    onSuccess: async (res) => {
      toast.success(
        `超时扫描完成：提醒 ${res.remindedCount} 条，升级 ${res.escalatedCount} 条`,
      );
      await invalidateTasks();
    },
  });

  const handleScopeChange = (nextScope: TaskScope) => {
    setScope(nextScope);
    setQuery((prev) => ({
      ...prev,
      scope: nextScope,
      page: 1,
    }));
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery((prev) => ({
      scope,
      page: 1,
      pageSize: prev.pageSize ?? 10,
      ...(statusInput ? { status: statusInput } : {}),
      ...(typeInput.trim() ? { type: typeInput.trim() } : {}),
      ...(keywordInput.trim() ? { keyword: keywordInput.trim() } : {}),
    }));
  };

  const handleReset = () => {
    setStatusInput('');
    setTypeInput('');
    setKeywordInput('');
    setQuery((prev) => ({
      scope,
      page: 1,
      pageSize: prev.pageSize ?? 10,
    }));
  };

  const handleCreateSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const type = createForm.type.trim();
    const title = createForm.title.trim();
    const assigneeId = createForm.assigneeId.trim();

    if (!type) {
      setCreateError('任务类型不能为空');
      return;
    }
    if (!title) {
      setCreateError('任务标题不能为空');
      return;
    }
    if (!assigneeId || Number(assigneeId) <= 0) {
      setCreateError('必须指定有效的指派对象 ID');
      return;
    }

    const linkIdTrimmed = createForm.linkId.trim();
    if (linkIdTrimmed && (!Number.isInteger(Number(linkIdTrimmed)) || Number(linkIdTrimmed) <= 0)) {
      setCreateError('关联记录 ID 必须为大于 0 的整数');
      return;
    }

    let dueAtIso: string | undefined;
    if (createForm.dueAt.trim()) {
      const parsedDue = dayjs(createForm.dueAt);
      if (!parsedDue.isValid()) {
        setCreateError('截止时间格式无效');
        return;
      }
      dueAtIso = parsedDue.toISOString();
    }

    setCreateError(null);
    await createMutation.mutateAsync({
      type,
      title,
      ...(createForm.content.trim() ? { content: createForm.content.trim() } : {}),
      assigneeType: createForm.assigneeType,
      assigneeId,
      ...(dueAtIso ? { dueAt: dueAtIso } : {}),
      ...(createForm.linkPage.trim() ? { linkPage: createForm.linkPage.trim() } : {}),
      ...(linkIdTrimmed ? { linkId: linkIdTrimmed } : {}),
      requireReporterConfirm: createForm.requireReporterConfirm,
    });
  };

  const handleRejectSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!rejectTarget) {
      return;
    }
    const trimmed = rejectNote.trim();
    if (!trimmed) {
      setRejectError('驳回原因不能为空');
      return;
    }
    setRejectError(null);
    await rejectMutation.mutateAsync({
      id: rejectTarget.id,
      note: trimmed,
    });
  };

  const openAssignModal = (task: TaskDto) => {
    setAssignTarget(task);
    setAssignType(task.assigneeType || TaskAssigneeTypes.User);
    setAssignId(String(task.assigneeId || ''));
    setAssignNote('');
    setAssignError(null);
  };

  const handleAssignSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!assignTarget) {
      return;
    }
    const trimmedId = assignId.trim();
    if (!trimmedId || Number(trimmedId) <= 0) {
      setAssignError('必须指定有效的指派对象 ID');
      return;
    }
    setAssignError(null);
    await assignMutation.mutateAsync({
      id: assignTarget.id,
      body: {
        assigneeType: assignType,
        assigneeId: trimmedId,
        ...(assignNote.trim() ? { note: assignNote.trim() } : {}),
      },
    });
  };

  const handleNavigateLink = (path: string) => {
    if (onNavigate) {
      onNavigate(path);
    } else {
      window.location.assign(path);
    }
  };

  const renderAssigneeOptions = (
    currentType: string,
    currentId: string,
    onChangeId: (val: string) => void,
    inputId: string,
  ) => {
    if (currentType === TaskAssigneeTypes.Group && (groupsQuery.data?.length ?? 0) > 0) {
      return (
        <SimpleSelect
          id={inputId}
          aria-label="选择处理组"
          value={currentId}
          placeholder="请选择处理组"
          options={(groupsQuery.data ?? []).map((g) => ({
            value: String(g.id),
            label: `${g.name} (${g.code})`,
          }))}
          onValueChange={onChangeId}
        />
      );
    }

    if (currentType === TaskAssigneeTypes.Role && (rolesQuery.data?.length ?? 0) > 0) {
      return (
        <SimpleSelect
          id={inputId}
          aria-label="选择角色"
          value={currentId}
          placeholder="请选择角色"
          options={(rolesQuery.data ?? []).map((r) => ({
            value: String(r.id),
            label: `${r.name} (${r.code})`,
          }))}
          onValueChange={onChangeId}
        />
      );
    }

    if (
      currentType === TaskAssigneeTypes.User &&
      (usersQuery.data?.items.length ?? 0) > 0
    ) {
      return (
        <SimpleSelect
          id={inputId}
          aria-label="选择用户"
          value={currentId}
          placeholder="请选择用户"
          options={(usersQuery.data?.items ?? []).map((u) => ({
            value: String(u.id),
            label: `${u.name} (@${u.account})`,
          }))}
          onValueChange={onChangeId}
        />
      );
    }

    return (
      <Input
        id={inputId}
        value={currentId}
        onChange={(e) => onChangeId(e.target.value)}
        placeholder={`请输入 ${currentType} ID`}
      />
    );
  };

  const renderTaskActions = (task: TaskDto, compact = true) => {
    const isOpen = task.status === TaskStatuses.Open;
    const isInProgress = task.status === TaskStatuses.InProgress;
    const isDone = task.status === TaskStatuses.Done;
    const isTerminal =
      task.status === TaskStatuses.Closed ||
      task.status === TaskStatuses.Cancelled;
    const btnSize = compact ? 'sm' : 'default';
    const cls = compact ? 'h-7 px-2 text-xs' : '';

    return (
      <div className="flex flex-wrap items-center gap-1">
        {compact ? (
          <Button
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary hover:text-primary"
            onClick={() => setDetailTask(task)}
          >
            <Eye className="h-3.5 w-3.5" />
            详情
          </Button>
        ) : null}

        {isOpen ? (
          <Auth code="system:task:update">
            <Button
              variant={compact ? 'ghost' : 'outline'}
              size={btnSize}
              className={cn(cls, 'text-sky-600 hover:text-sky-700')}
              disabled={claimMutation.isPending}
              onClick={() => claimMutation.mutate(task.id)}
            >
              <Hand className="h-3.5 w-3.5" />
              认领
            </Button>
            <Button
              variant={compact ? 'ghost' : 'outline'}
              size={btnSize}
              className={cn(cls, 'text-indigo-600 hover:text-indigo-700')}
              disabled={startMutation.isPending}
              onClick={() => startMutation.mutate(task.id)}
            >
              <Play className="h-3.5 w-3.5" />
              开始
            </Button>
          </Auth>
        ) : null}

        {isInProgress ? (
          <Auth code="system:task:update">
            <Button
              variant={compact ? 'ghost' : 'default'}
              size={btnSize}
              className={cn(cls, compact && 'text-emerald-600 hover:text-emerald-700')}
              disabled={completeMutation.isPending}
              onClick={() => completeMutation.mutate(task.id)}
            >
              <CheckCircle2 className="h-3.5 w-3.5" />
              完成
            </Button>
          </Auth>
        ) : null}

        {isDone ? (
          <Auth code="system:task:update">
            <Button
              variant={compact ? 'ghost' : 'default'}
              size={btnSize}
              className={cn(cls, compact && 'text-emerald-600 hover:text-emerald-700')}
              disabled={confirmMutation.isPending}
              onClick={() => confirmMutation.mutate(task.id)}
            >
              <CheckCircle2 className="h-3.5 w-3.5" />
              确认
            </Button>
            <Button
              variant={compact ? 'ghost' : 'outline'}
              size={btnSize}
              className={cn(cls, 'text-amber-600 hover:text-amber-700')}
              onClick={() => {
                setRejectTarget(task);
                setRejectNote('');
                setRejectError(null);
              }}
            >
              <RotateCcw className="h-3.5 w-3.5" />
              驳回
            </Button>
          </Auth>
        ) : null}

        {!isTerminal ? (
          <>
            <Auth code="system:task:update">
              <Button
                variant={compact ? 'ghost' : 'outline'}
                size={btnSize}
                className={cls}
                onClick={() => openAssignModal(task)}
              >
                <UserPlus className="h-3.5 w-3.5" />
                指派
              </Button>
            </Auth>
            <Auth code="system:task:delete">
              <Button
                variant={compact ? 'ghost' : 'outline'}
                size={btnSize}
                className={cn(cls, 'text-destructive hover:text-destructive')}
                onClick={() => setCancelTarget(task)}
              >
                <XCircle className="h-3.5 w-3.5" />
                取消
              </Button>
            </Auth>
          </>
        ) : null}
      </div>
    );
  };

  const columns = useMemo<ColumnDef<TaskDto>[]>(
    () => [
      {
        accessorKey: 'title',
        header: '任务标题',
        size: 220,
        cell: ({ row }) => (
          <div className="space-y-0.5">
            <div className="font-medium text-foreground">{row.original.title}</div>
            {row.original.content ? (
              <div className="line-clamp-1 text-xs text-muted-foreground">
                {row.original.content}
              </div>
            ) : null}
          </div>
        ),
      },
      {
        accessorKey: 'type',
        header: '类型',
        size: 130,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs">
            {row.original.type}
          </code>
        ),
      },
      {
        accessorKey: 'status',
        header: '状态',
        size: 100,
        cell: ({ row }) => {
          const meta = STATUS_META[row.original.status] ?? {
            label: row.original.status,
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'assigneeId',
        header: '指派对象',
        size: 150,
        cell: ({ row }) => {
          const { assigneeType, assigneeId } = row.original;
          const display =
            assigneeType === TaskAssigneeTypes.Group
              ? groupNameMap.get(String(assigneeId)) ?? `组 #${assigneeId}`
              : `${assigneeType} #${assigneeId}`;
          return <span className="text-xs text-foreground">{display}</span>;
        },
      },
      {
        accessorKey: 'claimedBy',
        header: '认领人',
        size: 110,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.claimedBy || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'dueAt',
        header: '截止时间',
        size: 170,
        cell: ({ row }) => {
          const { dueAt, status } = row.original;
          const isOverdue =
            Boolean(dueAt) &&
            status !== TaskStatuses.Closed &&
            status !== TaskStatuses.Cancelled &&
            dayjs(dueAt).isBefore(dayjs());
          return (
            <span
              className={cn(
                'tabular-nums text-xs',
                isOverdue
                  ? 'font-semibold text-destructive'
                  : 'text-muted-foreground',
              )}
            >
              {formatDateTime(dueAt)}
            </span>
          );
        },
      },
      {
        accessorKey: 'escalationLevel',
        header: '升级等级',
        size: 95,
        cell: ({ row }) =>
          row.original.escalationLevel > 0 ? (
            <Badge variant="destructive">L{row.original.escalationLevel}</Badge>
          ) : (
            <span className="text-xs text-muted-foreground">-</span>
          ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 290,
        cell: ({ row }) => renderTaskActions(row.original, true),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [
      groupNameMap,
      claimMutation.isPending,
      startMutation.isPending,
      completeMutation.isPending,
      confirmMutation.isPending,
    ],
  );

  const resolvedDetail = detailQuery.data ?? null;
  const displayDetail = resolvedDetail ?? detailTask;
  const linkPath = displayDetail
    ? resolveTaskLinkPath(displayDetail.linkPage, displayDetail.linkId)
    : null;

  return (
    <div className="space-y-4">
      <PageHeader
        title="任务中心"
        subtitle="协同处理待办任务、管理任务处理组与超时升级策略"
        actions={
          mainTab === 'tasks' ? (
            <div className="flex flex-wrap items-center gap-2">
              <Auth code="system:task:other">
                <Button
                  variant="outline"
                  disabled={scanTimeoutsMutation.isPending}
                  onClick={() => scanTimeoutsMutation.mutate()}
                >
                  {scanTimeoutsMutation.isPending ? (
                    <Loader2 className="h-4 w-4 animate-spin" />
                  ) : (
                    <AlarmClock className="h-4 w-4" />
                  )}
                  扫描超时任务
                </Button>
              </Auth>
              <Auth code="system:task:create">
                <Button
                  onClick={() => {
                    setCreateForm(EMPTY_CREATE_FORM);
                    setCreateError(null);
                    setCreateOpen(true);
                  }}
                >
                  <Plus className="h-4 w-4" />
                  新建任务
                </Button>
              </Auth>
            </div>
          ) : null
        }
      />

      <Tabs
        value={mainTab}
        onValueChange={(v) =>
          setMainTab(v as 'tasks' | 'groups' | 'escalations')
        }
      >
        <TabsList>
          <TabsTrigger value="tasks">任务列表</TabsTrigger>
          <TabsTrigger value="groups">任务组管理</TabsTrigger>
          <TabsTrigger value="escalations">升级策略</TabsTrigger>
        </TabsList>

        <TabsContent value="tasks" className="space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <Segmented<TaskScope>
              value={scope}
              onChange={handleScopeChange}
              options={[
                { value: TaskScope.My, label: '我的任务' },
                { value: TaskScope.Reported, label: '我发起的' },
                { value: TaskScope.All, label: '全部任务' },
              ]}
            />
          </div>

          <DataTable<TaskDto>
            data={pageQuery.data?.items ?? []}
            columns={columns}
            loading={pageQuery.isLoading || pageQuery.isFetching}
            page={query.page ?? 1}
            pageSize={query.pageSize ?? 10}
            total={pageQuery.data?.total ?? 0}
            onPageChange={(page, pageSize) =>
              setQuery((prev) => ({ ...prev, page, pageSize }))
            }
            searchSlot={
              <form
                className="flex flex-wrap items-center gap-2"
                onSubmit={handleSearch}
              >
                <SimpleSelect
                  aria-label="任务状态筛选"
                  className="h-8 w-36 text-xs"
                  allowClear
                  clearLabel="全部状态"
                  placeholder="任务状态"
                  value={statusInput}
                  options={Object.entries(STATUS_META).map(([value, meta]) => ({
                    value,
                    label: meta.label,
                  }))}
                  onValueChange={setStatusInput}
                />

                <Input
                  aria-label="任务类型筛选"
                  value={typeInput}
                  onChange={(e) => setTypeInput(e.target.value)}
                  placeholder="任务类型 type"
                  className="h-8 w-40 text-xs"
                />

                <div className="relative w-52">
                  <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
                  <Input
                    aria-label="任务关键字"
                    value={keywordInput}
                    onChange={(e) => setKeywordInput(e.target.value)}
                    placeholder="标题 / 内容关键字"
                    className="h-8 pl-8 text-xs"
                  />
                </div>

                <Button type="submit" variant="secondary" size="sm">
                  查询
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  onClick={handleReset}
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  重置
                </Button>
              </form>
            }
          />
        </TabsContent>

        <TabsContent value="groups">
          <TaskGroupsTab />
        </TabsContent>

        <TabsContent value="escalations">
          <TaskEscalationsTab />
        </TabsContent>
      </Tabs>

      {/* 新建任务 Dialog */}
      <Dialog open={createOpen} onOpenChange={setCreateOpen}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>新建协作任务</DialogTitle>
            <DialogDescription>
              创建待办任务并指派给指定用户、角色或处理组
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleCreateSubmit} className="space-y-4">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="task-create-type">任务类型 *</Label>
                <Input
                  id="task-create-type"
                  value={createForm.type}
                  onChange={(e) =>
                    setCreateForm((p) => ({ ...p, type: e.target.value }))
                  }
                  placeholder="如 purchase_review"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="task-create-due">截止时间</Label>
                <Input
                  id="task-create-due"
                  type="datetime-local"
                  value={createForm.dueAt}
                  onChange={(e) =>
                    setCreateForm((p) => ({ ...p, dueAt: e.target.value }))
                  }
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="task-create-title">任务标题 *</Label>
              <Input
                id="task-create-title"
                value={createForm.title}
                onChange={(e) =>
                  setCreateForm((p) => ({ ...p, title: e.target.value }))
                }
                placeholder="请输入任务标题"
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="task-create-content">任务内容</Label>
              <Textarea
                id="task-create-content"
                rows={3}
                value={createForm.content}
                onChange={(e) =>
                  setCreateForm((p) => ({ ...p, content: e.target.value }))
                }
                placeholder="补充任务说明或处理要求"
              />
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="task-create-assignee-type">指派类型 *</Label>
                <SimpleSelect
                  id="task-create-assignee-type"
                  aria-label="指派类型"
                  value={createForm.assigneeType}
                  options={Object.entries(ASSIGNEE_TYPE_LABELS).map(
                    ([value, label]) => ({ value, label }),
                  )}
                  onValueChange={(val) =>
                    setCreateForm((p) => ({
                      ...p,
                      assigneeType: val,
                      assigneeId: '',
                    }))
                  }
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="task-create-assignee-id">指派对象 *</Label>
                {renderAssigneeOptions(
                  createForm.assigneeType,
                  createForm.assigneeId,
                  (val) => setCreateForm((p) => ({ ...p, assigneeId: val })),
                  'task-create-assignee-id',
                )}
              </div>
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="task-create-link-page">关联页面编码</Label>
                <Input
                  id="task-create-link-page"
                  value={createForm.linkPage}
                  onChange={(e) =>
                    setCreateForm((p) => ({ ...p, linkPage: e.target.value }))
                  }
                  placeholder="如 purchase_order"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="task-create-link-id">关联记录 ID</Label>
                <Input
                  id="task-create-link-id"
                  value={createForm.linkId}
                  onChange={(e) =>
                    setCreateForm((p) => ({ ...p, linkId: e.target.value }))
                  }
                  placeholder="可选记录 ID"
                />
              </div>
            </div>

            <div className="flex items-center gap-2">
              <Switch
                id="task-create-confirm"
                checked={createForm.requireReporterConfirm}
                onCheckedChange={(checked) =>
                  setCreateForm((p) => ({
                    ...p,
                    requireReporterConfirm: checked,
                  }))
                }
              />
              <Label htmlFor="task-create-confirm">
                完成后需提报人确认关闭
              </Label>
            </div>

            {createError ? (
              <p className="text-xs font-medium text-destructive">
                {createError}
              </p>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setCreateOpen(false)}
              >
                取消
              </Button>
              <Button type="submit" disabled={createMutation.isPending}>
                <Send className="h-4 w-4" />
                {createMutation.isPending ? '提交中...' : '创建任务'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* 驳回弹窗（必填说明） */}
      <Dialog
        open={Boolean(rejectTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setRejectTarget(null);
            setRejectError(null);
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>驳回任务：{rejectTarget?.title}</DialogTitle>
            <DialogDescription>
              请填写驳回说明，任务将退回至「处理中」状态
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleRejectSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="task-reject-note">驳回原因 *</Label>
              <Textarea
                id="task-reject-note"
                rows={3}
                value={rejectNote}
                onChange={(e) => {
                  setRejectNote(e.target.value);
                  if (rejectError) setRejectError(null);
                }}
                placeholder="请输入驳回原因说明"
              />
              {rejectError ? (
                <p className="text-xs font-medium text-destructive">
                  {rejectError}
                </p>
              ) : null}
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setRejectTarget(null)}
              >
                取消
              </Button>
              <Button
                type="submit"
                variant="destructive"
                disabled={rejectMutation.isPending}
              >
                {rejectMutation.isPending ? '提交中...' : '确认驳回'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* 指派弹窗 */}
      <Dialog
        open={Boolean(assignTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setAssignTarget(null);
            setAssignError(null);
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>指派任务：{assignTarget?.title}</DialogTitle>
            <DialogDescription>
              重新指派任务给用户、角色或处理组（将重置认领人并恢复为待处理）
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleAssignSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="task-assign-type">指派类型 *</Label>
              <SimpleSelect
                id="task-assign-type"
                aria-label="重新指派类型"
                value={assignType}
                options={Object.entries(ASSIGNEE_TYPE_LABELS).map(
                  ([value, label]) => ({ value, label }),
                )}
                onValueChange={(val) => {
                  setAssignType(val);
                  setAssignId('');
                }}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="task-assign-id">指派对象 *</Label>
              {renderAssigneeOptions(
                assignType,
                assignId,
                setAssignId,
                'task-assign-id',
              )}
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="task-assign-note">指派说明</Label>
              <Input
                id="task-assign-note"
                value={assignNote}
                onChange={(e) => setAssignNote(e.target.value)}
                placeholder="可选备注说明"
              />
            </div>

            {assignError ? (
              <p className="text-xs font-medium text-destructive">
                {assignError}
              </p>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setAssignTarget(null)}
              >
                取消
              </Button>
              <Button type="submit" disabled={assignMutation.isPending}>
                {assignMutation.isPending ? '提交中...' : '确认指派'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* 取消确认弹窗 */}
      <ConfirmDialog
        open={Boolean(cancelTarget)}
        onOpenChange={(open) => !open && setCancelTarget(null)}
        title="确认取消任务？"
        description={
          cancelTarget
            ? `确定要取消任务「${cancelTarget.title}」吗？取消后不可恢复。`
            : undefined
        }
        confirmText="确认取消"
        variant="destructive"
        loading={cancelMutation.isPending}
        onConfirm={async () => {
          if (cancelTarget) {
            await cancelMutation.mutateAsync(cancelTarget.id);
          }
        }}
      />

      {/* 任务详情抽屉 */}
      <Sheet
        open={Boolean(detailTask)}
        onOpenChange={(open) => !open && setDetailTask(null)}
      >
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>{displayDetail?.title || '任务详情'}</SheetTitle>
            <SheetDescription>
              查看任务上下文、状态操作及流转日志时间线
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 space-y-5 overflow-y-auto px-6 py-5">
            {detailQuery.isLoading && !displayDetail ? (
              <div className="flex h-40 items-center justify-center gap-2 text-sm text-muted-foreground">
                <Loader2 className="h-4 w-4 animate-spin" />
                <span>正在加载任务详情...</span>
              </div>
            ) : displayDetail ? (
              <>
                <div className="flex flex-wrap items-center justify-between gap-2">
                  {renderTaskActions(displayDetail, false)}
                  {linkPath ? (
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => handleNavigateLink(linkPath)}
                    >
                      <ExternalLink className="h-3.5 w-3.5" />
                      跳转关联页面
                    </Button>
                  ) : null}
                </div>

                <dl className="grid grid-cols-1 divide-y divide-border overflow-hidden rounded-lg border border-border sm:grid-cols-2 sm:divide-x">
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      任务 ID
                    </dt>
                    <dd className="font-mono text-xs">{displayDetail.id}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      任务状态
                    </dt>
                    <dd>
                      <Badge
                        variant={
                          STATUS_META[displayDetail.status]?.variant ?? 'secondary'
                        }
                      >
                        {STATUS_META[displayDetail.status]?.label ??
                          displayDetail.status}
                      </Badge>
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      任务类型
                    </dt>
                    <dd className="font-mono text-xs">{displayDetail.type}</dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      指派对象
                    </dt>
                    <dd className="text-xs">
                      {displayDetail.assigneeType} #{displayDetail.assigneeId}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      认领人 ID
                    </dt>
                    <dd className="font-mono text-xs">
                      {displayDetail.claimedBy || '-'}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      提报人 ID
                    </dt>
                    <dd className="font-mono text-xs">
                      {displayDetail.reporterId}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      截止时间
                    </dt>
                    <dd className="tabular-nums text-xs">
                      {formatDateTime(displayDetail.dueAt)}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                    <dt className="text-xs font-medium text-muted-foreground">
                      需提报人确认
                    </dt>
                    <dd className="text-xs">
                      {displayDetail.requireReporterConfirm ? '是' : '否'}
                    </dd>
                  </div>
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm sm:col-span-2">
                    <dt className="text-xs font-medium text-muted-foreground">
                      任务内容
                    </dt>
                    <dd className="whitespace-pre-wrap text-sm">
                      {displayDetail.content || '-'}
                    </dd>
                  </div>
                  {displayDetail.linkPage ? (
                    <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm sm:col-span-2">
                      <dt className="text-xs font-medium text-muted-foreground">
                        关联业务路由
                      </dt>
                      <dd className="font-mono text-xs text-muted-foreground">
                        {linkPath}
                      </dd>
                    </div>
                  ) : null}
                </dl>

                <div className="space-y-2.5">
                  <h4 className="text-sm font-semibold text-foreground">
                    流转日志时间线
                  </h4>
                  {detailQuery.isLoading && !resolvedDetail ? (
                    <div className="text-xs text-muted-foreground">
                      加载流转日志中...
                    </div>
                  ) : !resolvedDetail?.logs?.length ? (
                    <div className="rounded-lg border border-dashed border-border p-4 text-center text-xs text-muted-foreground">
                      暂无流转日志
                    </div>
                  ) : (
                    <ol
                      data-testid="task-logs-timeline"
                      className="relative ml-2.5 space-y-4 border-l border-border pl-5"
                    >
                      {resolvedDetail.logs.map((log) => (
                        <li key={log.id} className="relative">
                          <span className="absolute -left-[25px] top-1 h-2.5 w-2.5 rounded-full border-2 border-primary bg-background" />
                          <div className="flex flex-wrap items-center gap-2">
                            <Badge variant="outline">
                              {LOG_ACTION_LABELS[log.action] ?? log.action}
                            </Badge>
                            <span className="tabular-nums text-xs text-muted-foreground">
                              {formatDateTime(log.at)}
                            </span>
                            {log.operatorId ? (
                              <span className="font-mono text-xs text-muted-foreground">
                                操作人 #{log.operatorId}
                              </span>
                            ) : null}
                          </div>
                          {log.note ? (
                            <p className="mt-1 text-xs text-foreground">
                              {log.note}
                            </p>
                          ) : null}
                        </li>
                      ))}
                    </ol>
                  )}
                </div>
              </>
            ) : null}
          </div>
        </SheetContent>
      </Sheet>
    </div>
  );
}

function TasksPageWithRouter() {
  const navigate = useNavigate();
  return <TasksPageContent onNavigate={(path) => navigate(path)} />;
}

export default function TasksPage() {
  const inRouter = useInRouterContext();
  return inRouter ? <TasksPageWithRouter /> : <TasksPageContent />;
}
