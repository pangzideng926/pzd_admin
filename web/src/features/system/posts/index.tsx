import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Edit,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { postApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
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
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import type { PageQuery, PostDto, PostSaveRequest } from '@/shared/api/types';

interface PostFormState {
  name: string;
  code: string;
  sort: number;
  status: number;
}

type PostFormErrors = Partial<Record<keyof PostFormState, string>>;

function createInitialPostFormState(editingPost: PostDto | null): PostFormState {
  if (editingPost) {
    return {
      name: editingPost.name,
      code: editingPost.code,
      sort: editingPost.sort,
      status: editingPost.status,
    };
  }
  return {
    name: '',
    code: '',
    sort: 0,
    status: 1,
  };
}

interface PostFormDialogProps {
  open: boolean;
  editingPost: PostDto | null;
  isSubmitting: boolean;
  onOpenChange: (open: boolean) => void;
  onSubmit: (values: PostFormState) => void;
}

function PostFormDialog({
  open,
  editingPost,
  isSubmitting,
  onOpenChange,
  onSubmit,
}: PostFormDialogProps) {
  const [formState, setFormState] = useState<PostFormState>(() =>
    createInitialPostFormState(editingPost),
  );
  const [errors, setErrors] = useState<PostFormErrors>({});

  const validate = (): boolean => {
    const nextErrors: PostFormErrors = {};
    if (!formState.name.trim()) {
      nextErrors.name = '请输入岗位名称';
    }
    if (!formState.code.trim()) {
      nextErrors.code = '请输入岗位编码';
    } else if (!/^[a-zA-Z0-9_-]+$/.test(formState.code.trim())) {
      nextErrors.code = '编码只能包含字母、数字、下划线或连字符';
    }
    setErrors(nextErrors);
    return Object.keys(nextErrors).length === 0;
  };

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (!validate()) {
      return;
    }
    onSubmit(formState);
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>{editingPost ? '编辑岗位' : '新建岗位'}</DialogTitle>
          <DialogDescription>
            {editingPost
              ? '修改岗位名称、编码、排序及启用状态。'
              : '添加新的岗位信息用于用户职务归类。'}
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-1.5">
            <Label htmlFor="post-name">
              岗位名称 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="post-name"
              placeholder="请输入岗位名称"
              maxLength={64}
              value={formState.name}
              onChange={(e) => {
                setFormState((prev) => ({ ...prev, name: e.target.value }));
                if (errors.name) setErrors((prev) => ({ ...prev, name: undefined }));
              }}
            />
            {errors.name ? (
              <p className="text-xs text-destructive">{errors.name}</p>
            ) : null}
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="post-code">
              岗位编码 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="post-code"
              placeholder="请输入岗位编码"
              maxLength={32}
              value={formState.code}
              onChange={(e) => {
                setFormState((prev) => ({ ...prev, code: e.target.value }));
                if (errors.code) setErrors((prev) => ({ ...prev, code: undefined }));
              }}
            />
            {errors.code ? (
              <p className="text-xs text-destructive">{errors.code}</p>
            ) : null}
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="post-sort">排序</Label>
            <Input
              id="post-sort"
              type="number"
              min={0}
              max={9999}
              value={formState.sort}
              onChange={(e) =>
                setFormState((prev) => ({
                  ...prev,
                  sort: Math.max(0, Number(e.target.value) || 0),
                }))
              }
            />
          </div>

          <div className="space-y-2">
            <Label>
              状态 <span className="text-destructive">*</span>
            </Label>
            <RadioGroup
              className="flex items-center gap-6"
              value={String(formState.status)}
              onValueChange={(val) =>
                setFormState((prev) => ({ ...prev, status: Number(val) }))
              }
            >
              <div className="flex items-center gap-2">
                <RadioGroupItem id="post-status-1" value="1" />
                <Label htmlFor="post-status-1" className="cursor-pointer font-normal">
                  正常
                </Label>
              </div>
              <div className="flex items-center gap-2">
                <RadioGroupItem id="post-status-0" value="0" />
                <Label htmlFor="post-status-0" className="cursor-pointer font-normal">
                  停用
                </Label>
              </div>
            </RadioGroup>
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => onOpenChange(false)}
              disabled={isSubmitting}
            >
              取消
            </Button>
            <Button type="submit" disabled={isSubmitting}>
              {isSubmitting ? '提交中...' : '确定'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export default function PostsPage() {
  const queryClient = useQueryClient();

  const [keywordInput, setKeywordInput] = useState('');
  const [queryParams, setQueryParams] = useState<PageQuery>({
    page: 1,
    pageSize: 10,
  });

  const [modalOpen, setModalOpen] = useState(false);
  const [editingPost, setEditingPost] = useState<PostDto | null>(null);
  const [dialogSeed, setDialogSeed] = useState(0);

  const postsQuery = useQuery({
    queryKey: ['posts', 'page', queryParams],
    queryFn: () => postApi.page(queryParams),
  });

  const saveMutation = useMutation({
    mutationFn: async (values: PostFormState) => {
      const payload: PostSaveRequest = {
        name: values.name.trim(),
        code: values.code.trim(),
        sort: values.sort ?? 0,
        status: values.status,
      };
      if (editingPost) {
        return postApi.update(editingPost.id, payload);
      }
      return postApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingPost ? '岗位更新成功' : '岗位创建成功');
      setModalOpen(false);
      setEditingPost(null);
      await queryClient.invalidateQueries({ queryKey: ['posts'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => postApi.remove(id),
    onSuccess: async () => {
      toast.success('岗位删除成功');
      await queryClient.invalidateQueries({ queryKey: ['posts'] });
    },
  });

  const openCreateModal = () => {
    setEditingPost(null);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const openEditModal = (record: PostDto) => {
    setEditingPost(record);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const handleSearch = (event?: FormEvent) => {
    event?.preventDefault();
    const nextKeyword = keywordInput.trim() || undefined;
    setQueryParams((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      keyword: nextKeyword,
    }));
  };

  const handleReset = () => {
    setKeywordInput('');
    setQueryParams((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
    }));
  };

  const columns: ColumnDef<PostDto>[] = [
    {
      accessorKey: 'name',
      header: '岗位名称',
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.name}</span>
      ),
    },
    {
      accessorKey: 'code',
      header: '岗位编码',
      size: 160,
      cell: ({ row }) => (
        <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
          {row.original.code}
        </code>
      ),
    },
    {
      accessorKey: 'sort',
      header: '排序',
      size: 90,
      cell: ({ row }) => (
        <span className="tabular-nums text-muted-foreground">{row.original.sort}</span>
      ),
    },
    {
      accessorKey: 'status',
      header: '状态',
      size: 100,
      cell: ({ row }) => (
        <DictTag dictCode="sys_common_status" value={row.original.status} />
      ),
    },
    {
      accessorKey: 'createdAt',
      header: '创建时间',
      size: 180,
      cell: ({ row }) => (
        <span className="tabular-nums text-muted-foreground">
          {row.original.createdAt
            ? dayjs(row.original.createdAt).format('YYYY-MM-DD HH:mm:ss')
            : '-'}
        </span>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      size: 170,
      enableHiding: false,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            <Auth code="system:post:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => openEditModal(record)}
              >
                <Edit className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:post:delete">
              <ConfirmDialog
                title="确认删除该岗位？"
                description={`删除后岗位「${record.name}」将无法恢复`}
                confirmText="确认删除"
                onConfirm={async () => {
                  await deleteMutation.mutateAsync(record.id);
                }}
                trigger={
                  <Button
                    variant="ghost"
                    size="sm"
                    className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                    删除
                  </Button>
                }
              />
            </Auth>
          </div>
        );
      },
    },
  ];

  return (
    <div className="space-y-5">
      <PageHeader
        title="岗位管理"
        subtitle="维护组织内的岗位名称、编码与展示排序。"
        actions={
          <Auth code="system:post:create">
            <Button onClick={openCreateModal}>
              <Plus className="h-4 w-4" />
              新建岗位
            </Button>
          </Auth>
        }
      />

      <DataTable<PostDto>
        data={postsQuery.data?.items ?? []}
        columns={columns}
        loading={postsQuery.isLoading || postsQuery.isFetching}
        page={queryParams.page ?? 1}
        pageSize={queryParams.pageSize ?? 10}
        total={postsQuery.data?.total ?? 0}
        onPageChange={(page, pageSize) => {
          setQueryParams((prev) => ({
            ...prev,
            page,
            pageSize,
          }));
        }}
        searchSlot={
          <form onSubmit={handleSearch} className="flex flex-wrap items-center gap-2">
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                placeholder="岗位名称 / 编码"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                className="h-8 pl-8 text-xs"
              />
            </div>
            <Button type="submit" size="sm" variant="secondary">
              查询
            </Button>
            <Button type="button" size="sm" variant="ghost" onClick={handleReset}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </form>
        }
        actionsSlot={
          <Button
            variant="outline"
            size="sm"
            onClick={() => void postsQuery.refetch()}
            disabled={postsQuery.isFetching}
          >
            <RefreshCw
              className={`h-3.5 w-3.5 ${postsQuery.isFetching ? 'animate-spin' : ''}`}
            />
            刷新
          </Button>
        }
      />

      {modalOpen ? (
        <PostFormDialog
          key={`${editingPost?.id ?? 'new'}-${dialogSeed}`}
          open={modalOpen}
          editingPost={editingPost}
          isSubmitting={saveMutation.isPending}
          onOpenChange={(open) => {
            setModalOpen(open);
            if (!open) {
              setEditingPost(null);
            }
          }}
          onSubmit={(values) => saveMutation.mutate(values)}
        />
      ) : null}
    </div>
  );
}
