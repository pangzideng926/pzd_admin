import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Edit,
  GitBranchPlus,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { orgApi } from '@/app/http';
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
import { SimpleSelect } from '@/components/ui/select';
import { TreeSelect, type TreeNodeData } from '@/components/ui/tree-view';
import type { OrgSaveRequest, OrgTreeNode } from '@/shared/api/types';

interface OrgFilterParams {
  keyword?: string;
  status?: number;
}

interface OrgFormState {
  parentId: string | null;
  name: string;
  code: string;
  type: number;
  sort: number;
  status: number;
}

type OrgFormErrors = Partial<Record<keyof OrgFormState, string>>;

function normalizeTreeNodes(nodes: readonly OrgTreeNode[]): OrgTreeNode[] {
  return nodes.map((node) => ({
    ...node,
    children:
      node.children && node.children.length > 0
        ? normalizeTreeNodes(node.children)
        : undefined,
  }));
}

function collectNodeIds(nodes: readonly OrgTreeNode[]): string[] {
  const ids: string[] = [];
  const walk = (list: readonly OrgTreeNode[]) => {
    for (const item of list) {
      ids.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return ids;
}

function collectSubtreeIds(
  nodes: readonly OrgTreeNode[],
  targetId: string,
): Set<string> {
  const result = new Set<string>();
  const findAndCollect = (list: readonly OrgTreeNode[]): boolean => {
    for (const item of list) {
      if (item.id === targetId) {
        for (const id of collectNodeIds([item])) {
          result.add(id);
        }
        return true;
      }
      if (item.children && findAndCollect(item.children)) {
        return true;
      }
    }
    return false;
  };
  findAndCollect(nodes);
  return result;
}

function toTreeSelectNodes(
  nodes: readonly OrgTreeNode[],
  disabledIds: ReadonlySet<string>,
): TreeNodeData[] {
  return nodes.map((node) => ({
    key: node.id,
    label: node.name,
    searchText: `${node.name} ${node.code}`,
    disabled: disabledIds.has(node.id),
    children:
      node.children && node.children.length > 0
        ? toTreeSelectNodes(node.children, disabledIds)
        : undefined,
  }));
}

function createInitialOrgFormState(
  editingOrg: OrgTreeNode | null,
  defaultParentId?: string,
): OrgFormState {
  if (editingOrg) {
    return {
      parentId:
        editingOrg.parentId && editingOrg.parentId !== '0'
          ? editingOrg.parentId
          : null,
      name: editingOrg.name,
      code: editingOrg.code,
      type: editingOrg.type,
      sort: editingOrg.sort,
      status: editingOrg.status,
    };
  }
  return {
    parentId: defaultParentId ?? null,
    name: '',
    code: '',
    type: defaultParentId ? 2 : 1,
    sort: 0,
    status: 1,
  };
}

interface OrgFormDialogProps {
  open: boolean;
  editingOrg: OrgTreeNode | null;
  defaultParentId?: string;
  parentTreeNodes: readonly TreeNodeData[];
  isSubmitting: boolean;
  onOpenChange: (open: boolean) => void;
  onSubmit: (values: OrgFormState) => void;
}

function OrgFormDialog({
  open,
  editingOrg,
  defaultParentId,
  parentTreeNodes,
  isSubmitting,
  onOpenChange,
  onSubmit,
}: OrgFormDialogProps) {
  const [formState, setFormState] = useState<OrgFormState>(() =>
    createInitialOrgFormState(editingOrg, defaultParentId),
  );
  const [errors, setErrors] = useState<OrgFormErrors>({});

  const validate = (): boolean => {
    const nextErrors: OrgFormErrors = {};
    if (!formState.name.trim()) {
      nextErrors.name = '请输入机构名称';
    }
    if (!formState.code.trim()) {
      nextErrors.code = '请输入机构编码';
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
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{editingOrg ? '编辑机构' : '新建机构'}</DialogTitle>
          <DialogDescription>
            {editingOrg
              ? '更新组织机构层级、名称编码与启停状态。'
              : '添加新的公司或部门节点到组织架构树。'}
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-1.5">
            <Label>上级机构</Label>
            <TreeSelect
              nodes={parentTreeNodes}
              value={formState.parentId}
              onChange={(val) =>
                setFormState((prev) => ({ ...prev, parentId: val }))
              }
              placeholder="不选则为顶级机构"
              allowClear
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="org-name">
              机构名称 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="org-name"
              placeholder="请输入机构名称"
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
            <Label htmlFor="org-code">
              机构编码 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="org-code"
              placeholder="请输入机构编码"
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

          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div className="space-y-2">
              <Label>
                机构类型 <span className="text-destructive">*</span>
              </Label>
              <RadioGroup
                className="flex items-center gap-5 pt-1"
                value={String(formState.type)}
                onValueChange={(val) =>
                  setFormState((prev) => ({ ...prev, type: Number(val) }))
                }
              >
                <div className="flex items-center gap-2">
                  <RadioGroupItem id="org-type-1" value="1" />
                  <Label htmlFor="org-type-1" className="cursor-pointer font-normal">
                    公司
                  </Label>
                </div>
                <div className="flex items-center gap-2">
                  <RadioGroupItem id="org-type-2" value="2" />
                  <Label htmlFor="org-type-2" className="cursor-pointer font-normal">
                    部门
                  </Label>
                </div>
              </RadioGroup>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="org-sort">排序</Label>
              <Input
                id="org-sort"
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
                <RadioGroupItem id="org-status-1" value="1" />
                <Label htmlFor="org-status-1" className="cursor-pointer font-normal">
                  正常
                </Label>
              </div>
              <div className="flex items-center gap-2">
                <RadioGroupItem id="org-status-0" value="0" />
                <Label htmlFor="org-status-0" className="cursor-pointer font-normal">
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

export default function OrgsPage() {
  const queryClient = useQueryClient();

  const [keywordInput, setKeywordInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [filterParams, setFilterParams] = useState<OrgFilterParams>({});

  const [modalOpen, setModalOpen] = useState(false);
  const [editingOrg, setEditingOrg] = useState<OrgTreeNode | null>(null);
  const [defaultParentId, setDefaultParentId] = useState<string | undefined>(undefined);
  const [dialogSeed, setDialogSeed] = useState(0);

  const orgsQuery = useQuery({
    queryKey: ['orgs', 'tree', filterParams],
    queryFn: () => orgApi.tree(filterParams),
  });

  const fullOrgsQuery = useQuery({
    queryKey: ['orgs', 'tree', 'all'],
    queryFn: () => orgApi.tree(),
    enabled: modalOpen,
  });

  const tableData = useMemo(
    () => normalizeTreeNodes(orgsQuery.data ?? []),
    [orgsQuery.data],
  );

  const disabledParentIds = useMemo(() => {
    if (!editingOrg) {
      return new Set<string>();
    }
    return collectSubtreeIds(fullOrgsQuery.data ?? tableData, editingOrg.id);
  }, [editingOrg, fullOrgsQuery.data, tableData]);

  const parentTreeNodes = useMemo(
    () => toTreeSelectNodes(fullOrgsQuery.data ?? tableData, disabledParentIds),
    [fullOrgsQuery.data, tableData, disabledParentIds],
  );

  const saveMutation = useMutation({
    mutationFn: async (values: OrgFormState) => {
      const payload: OrgSaveRequest = {
        parentId: values.parentId || null,
        name: values.name.trim(),
        code: values.code.trim(),
        type: values.type,
        sort: values.sort ?? 0,
        status: values.status,
      };
      if (editingOrg) {
        return orgApi.update(editingOrg.id, payload);
      }
      return orgApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingOrg ? '机构更新成功' : '机构创建成功');
      setModalOpen(false);
      setEditingOrg(null);
      setDefaultParentId(undefined);
      await queryClient.invalidateQueries({ queryKey: ['orgs'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => orgApi.remove(id),
    onSuccess: async () => {
      toast.success('机构删除成功');
      await queryClient.invalidateQueries({ queryKey: ['orgs'] });
    },
  });

  const openCreateModal = (parentId?: string) => {
    setEditingOrg(null);
    setDefaultParentId(parentId);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const openEditModal = (record: OrgTreeNode) => {
    setEditingOrg(record);
    setDefaultParentId(undefined);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const handleSearch = (event?: FormEvent) => {
    event?.preventDefault();
    const nextKeyword = keywordInput.trim() || undefined;
    const nextStatus = statusInput !== '' ? Number(statusInput) : undefined;
    setFilterParams({
      keyword: nextKeyword,
      status: nextStatus !== undefined && !Number.isNaN(nextStatus) ? nextStatus : undefined,
    });
  };

  const handleReset = () => {
    setKeywordInput('');
    setStatusInput('');
    setFilterParams({});
  };

  const columns: ColumnDef<OrgTreeNode>[] = [
    {
      accessorKey: 'name',
      header: '机构名称',
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.name}</span>
      ),
    },
    {
      accessorKey: 'code',
      header: '机构编码',
      size: 160,
      cell: ({ row }) => (
        <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
          {row.original.code}
        </code>
      ),
    },
    {
      accessorKey: 'type',
      header: '机构类型',
      size: 110,
      cell: ({ row }) => (
        <DictTag dictCode="sys_org_type" value={row.original.type} />
      ),
    },
    {
      accessorKey: 'sort',
      header: '排序',
      size: 80,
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
      id: 'actions',
      header: '操作',
      size: 240,
      enableHiding: false,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            <Auth code="system:org:create">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => openCreateModal(record.id)}
              >
                <GitBranchPlus className="h-3.5 w-3.5" />
                新增下级
              </Button>
            </Auth>
            <Auth code="system:org:update">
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
            <Auth code="system:org:delete">
              <ConfirmDialog
                title="确认删除该机构？"
                description="存在下级机构或用户的机构无法删除"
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
        title="机构管理"
        subtitle="维护公司与部门组织架构树，支持多级展开与节点编排。"
        actions={
          <Auth code="system:org:create">
            <Button onClick={() => openCreateModal()}>
              <Plus className="h-4 w-4" />
              新建机构
            </Button>
          </Auth>
        }
      />

      <DataTable<OrgTreeNode>
        data={tableData}
        columns={columns}
        loading={orgsQuery.isLoading || orgsQuery.isFetching}
        getSubRows={(row) => row.children}
        defaultExpanded
        showPagination={false}
        searchSlot={
          <form onSubmit={handleSearch} className="flex flex-wrap items-center gap-2">
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                placeholder="机构名称 / 编码"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                className="h-8 pl-8 text-xs"
              />
            </div>
            <SimpleSelect
              aria-label="状态筛选"
              className="h-8 w-32 text-xs"
              value={statusInput}
              onValueChange={setStatusInput}
              allowClear
              clearLabel="全部状态"
              placeholder="状态"
              options={[
                { label: '正常', value: '1' },
                { label: '停用', value: '0' },
              ]}
            />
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
            onClick={() => void orgsQuery.refetch()}
            disabled={orgsQuery.isFetching}
          >
            <RefreshCw
              className={`h-3.5 w-3.5 ${orgsQuery.isFetching ? 'animate-spin' : ''}`}
            />
            刷新
          </Button>
        }
      />

      {modalOpen ? (
        <OrgFormDialog
          key={`${editingOrg?.id ?? defaultParentId ?? 'root'}-${dialogSeed}`}
          open={modalOpen}
          editingOrg={editingOrg}
          defaultParentId={defaultParentId}
          parentTreeNodes={parentTreeNodes}
          isSubmitting={saveMutation.isPending}
          onOpenChange={(open) => {
            setModalOpen(open);
            if (!open) {
              setEditingOrg(null);
              setDefaultParentId(undefined);
            }
          }}
          onSubmit={(values) => saveMutation.mutate(values)}
        />
      ) : null}
    </div>
  );
}
