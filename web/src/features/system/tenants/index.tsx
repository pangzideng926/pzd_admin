import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Building2,
  CheckSquare,
  Edit,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  ShieldCheck,
  Square,
  Trash2,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { authApi, menuApi, tenantApi } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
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
import { PageHeader } from '@/components/ui/page-header';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Skeleton } from '@/components/ui/skeleton';
import { Switch } from '@/components/ui/switch';
import { TreeView, type TreeNodeData } from '@/components/ui/tree-view';
import type {
  MenuTreeNode,
  PageQuery,
  TenantDto,
  TenantSaveRequest,
} from '@/shared/api/types';

interface TenantQueryParams extends PageQuery {
  status?: number;
}

interface TenantFormState {
  name: string;
  code: string;
  status: number;
  enableMes: boolean;
  expireAt: string;
  adminAccount: string;
  adminPassword: string;
  adminName: string;
}

type TenantFormErrors = Partial<Record<keyof TenantFormState, string>>;

function toMenuTreeNodes(nodes: readonly MenuTreeNode[]): TreeNodeData[] {
  return nodes.map((node) => ({
    key: node.id,
    label: node.title,
    searchText: node.title,
    children:
      node.children && node.children.length > 0
        ? toMenuTreeNodes(node.children)
        : undefined,
  }));
}

function collectAllMenuKeys(nodes: readonly MenuTreeNode[]): string[] {
  const keys: string[] = [];
  const walk = (list: readonly MenuTreeNode[]) => {
    for (const item of list) {
      keys.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

/**
 * Keep parent keys in `checkedKeys` only when all of their descendants are checked,
 * so `TreeView` displays partial parents as indeterminate instead of fully checked.
 */
function normalizeCheckedMenuKeys(
  nodes: readonly MenuTreeNode[],
  rawKeys: readonly string[],
): string[] {
  const selected = new Set(rawKeys);
  const normalized: string[] = [];

  const visit = (node: MenuTreeNode): boolean => {
    const children = node.children ?? [];
    if (children.length === 0) {
      const checked = selected.has(node.id);
      if (checked) {
        normalized.push(node.id);
      }
      return checked;
    }

    const childStates = children.map(visit);
    const allChecked = childStates.every(Boolean);
    if (allChecked && (selected.has(node.id) || childStates.length > 0)) {
      normalized.push(node.id);
      return true;
    }
    return false;
  };

  for (const node of nodes) {
    visit(node);
  }
  return normalized;
}

/**
 * Expand leaf/subtree selections to include ancestor menu IDs expected by the backend.
 */
function collectCheckedWithAncestors(
  nodes: readonly MenuTreeNode[],
  checkedKeys: readonly string[],
): string[] {
  const checkedSet = new Set(checkedKeys);
  const result = new Set<string>();

  const visit = (node: MenuTreeNode): boolean => {
    const children = node.children ?? [];
    if (children.length === 0) {
      if (checkedSet.has(node.id)) {
        result.add(node.id);
        return true;
      }
      return false;
    }

    const anyChildSelected = children.map(visit).some(Boolean);
    if (anyChildSelected || checkedSet.has(node.id)) {
      result.add(node.id);
      return true;
    }
    return false;
  };

  for (const node of nodes) {
    visit(node);
  }
  return Array.from(result);
}

function createInitialFormState(tenant?: TenantDto | null): TenantFormState {
  if (!tenant) {
    return {
      name: '',
      code: '',
      status: 1,
      enableMes: false,
      expireAt: '',
      adminAccount: '',
      adminPassword: '',
      adminName: '',
    };
  }
  return {
    name: tenant.name,
    code: tenant.code,
    status: tenant.status,
    enableMes: Boolean(tenant.enableMes),
    expireAt: tenant.expireAt ? dayjs(tenant.expireAt).format('YYYY-MM-DDTHH:mm') : '',
    adminAccount: '',
    adminPassword: '',
    adminName: '',
  };
}

interface TenantFormDialogProps {
  open: boolean;
  editingTenant: TenantDto | null;
  isSubmitting: boolean;
  onOpenChange: (open: boolean) => void;
  onSubmit: (values: TenantFormState) => void;
}

function TenantFormDialog({
  open,
  editingTenant,
  isSubmitting,
  onOpenChange,
  onSubmit,
}: TenantFormDialogProps) {
  const [formState, setFormState] = useState<TenantFormState>(() =>
    createInitialFormState(editingTenant),
  );
  const [errors, setErrors] = useState<TenantFormErrors>({});

  const validate = (): boolean => {
    const nextErrors: TenantFormErrors = {};
    if (!formState.name.trim()) {
      nextErrors.name = '请输入租户名称';
    }
    if (!formState.code.trim()) {
      nextErrors.code = '请输入租户编码';
    } else if (!/^[a-zA-Z0-9_-]+$/.test(formState.code.trim())) {
      nextErrors.code = '编码只能包含字母、数字、下划线或连字符';
    }

    if (!editingTenant) {
      if (!formState.adminAccount.trim()) {
        nextErrors.adminAccount = '请输入租户管理员账号';
      }
      if (!formState.adminPassword) {
        nextErrors.adminPassword = '请输入租户管理员密码';
      } else if (formState.adminPassword.length < 6) {
        nextErrors.adminPassword = '密码长度至少 6 位';
      }
      if (!formState.adminName.trim()) {
        nextErrors.adminName = '请输入租户管理员姓名';
      }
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
          <DialogTitle>{editingTenant ? '编辑租户' : '新建租户'}</DialogTitle>
          <DialogDescription>
            {editingTenant
              ? '修改租户基础信息、启停状态与到期时间。'
              : '创建新租户并初始化其租户管理员账号。'}
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-1.5">
            <Label htmlFor="tenant-name">
              租户名称 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="tenant-name"
              placeholder="请输入租户名称"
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
            <Label htmlFor="tenant-code">
              租户编码 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="tenant-code"
              placeholder="请输入租户编码"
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
                <RadioGroupItem id="tenant-status-1" value="1" />
                <Label htmlFor="tenant-status-1" className="cursor-pointer font-normal">
                  正常
                </Label>
              </div>
              <div className="flex items-center gap-2">
                <RadioGroupItem id="tenant-status-0" value="0" />
                <Label htmlFor="tenant-status-0" className="cursor-pointer font-normal">
                  停用
                </Label>
              </div>
            </RadioGroup>
          </div>

          <div className="flex items-center justify-between rounded-lg border border-border bg-muted/20 px-3 py-2.5">
            <div className="space-y-0.5">
              <Label htmlFor="tenant-enable-mes">MES 生产制造模块</Label>
              <p className="text-xs text-muted-foreground">
                开启后显示生产制造目录及工序、工艺路线、物料清单（BOM）菜单与权限
              </p>
            </div>
            <Switch
              id="tenant-enable-mes"
              aria-label="MES 生产制造模块"
              checked={formState.enableMes}
              onCheckedChange={(enableMes) =>
                setFormState((prev) => ({ ...prev, enableMes }))
              }
            />
          </div>

          <div className="space-y-1.5">
            <div className="flex items-center justify-between">
              <Label htmlFor="tenant-expire-at">到期时间</Label>
              {formState.expireAt ? (
                <button
                  type="button"
                  onClick={() => setFormState((prev) => ({ ...prev, expireAt: '' }))}
                  className="inline-flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground cursor-pointer"
                >
                  <X className="h-3 w-3" />
                  设为永不过期
                </button>
              ) : null}
            </div>
            <Input
              id="tenant-expire-at"
              type="datetime-local"
              value={formState.expireAt}
              onChange={(e) =>
                setFormState((prev) => ({ ...prev, expireAt: e.target.value }))
              }
            />
            <p className="text-xs text-muted-foreground">留空表示永不过期</p>
          </div>

          {!editingTenant ? (
            <div className="space-y-4 rounded-lg border border-border bg-muted/25 p-3.5">
              <p className="text-xs font-medium text-muted-foreground">
                初始管理员配置
              </p>

              <div className="space-y-1.5">
                <Label htmlFor="tenant-admin-account">
                  租户管理员账号 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="tenant-admin-account"
                  placeholder="请输入管理员登录账号"
                  maxLength={32}
                  value={formState.adminAccount}
                  onChange={(e) => {
                    setFormState((prev) => ({ ...prev, adminAccount: e.target.value }));
                    if (errors.adminAccount) {
                      setErrors((prev) => ({ ...prev, adminAccount: undefined }));
                    }
                  }}
                />
                {errors.adminAccount ? (
                  <p className="text-xs text-destructive">{errors.adminAccount}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tenant-admin-password">
                  租户管理员密码 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="tenant-admin-password"
                  type="password"
                  placeholder="请输入管理员初始密码"
                  value={formState.adminPassword}
                  onChange={(e) => {
                    setFormState((prev) => ({ ...prev, adminPassword: e.target.value }));
                    if (errors.adminPassword) {
                      setErrors((prev) => ({ ...prev, adminPassword: undefined }));
                    }
                  }}
                />
                {errors.adminPassword ? (
                  <p className="text-xs text-destructive">{errors.adminPassword}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="tenant-admin-name">
                  租户管理员姓名 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="tenant-admin-name"
                  placeholder="请输入管理员姓名"
                  maxLength={32}
                  value={formState.adminName}
                  onChange={(e) => {
                    setFormState((prev) => ({ ...prev, adminName: e.target.value }));
                    if (errors.adminName) {
                      setErrors((prev) => ({ ...prev, adminName: undefined }));
                    }
                  }}
                />
                {errors.adminName ? (
                  <p className="text-xs text-destructive">{errors.adminName}</p>
                ) : null}
              </div>
            </div>
          ) : null}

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

export default function TenantsPage() {
  const queryClient = useQueryClient();

  const [keywordInput, setKeywordInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [queryParams, setQueryParams] = useState<TenantQueryParams>({
    page: 1,
    pageSize: 10,
  });

  const [modalOpen, setModalOpen] = useState(false);
  const [editingTenant, setEditingTenant] = useState<TenantDto | null>(null);
  const [dialogSeed, setDialogSeed] = useState(0);

  const [menuDrawerOpen, setMenuDrawerOpen] = useState(false);
  const [menuTenant, setMenuTenant] = useState<TenantDto | null>(null);
  const [menuSelectionOverride, setMenuSelectionOverride] = useState<{
    tenantId: string;
    checked: string[];
  } | null>(null);

  const tenantsQuery = useQuery({
    queryKey: ['tenants', 'page', queryParams],
    queryFn: () => tenantApi.page(queryParams),
  });

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree'],
    queryFn: () => menuApi.tree(),
    enabled: menuDrawerOpen,
  });

  const tenantMenusQuery = useQuery({
    queryKey: ['tenants', menuTenant?.id, 'menus'],
    queryFn: () => tenantApi.getMenuIds(menuTenant!.id),
    enabled: menuDrawerOpen && Boolean(menuTenant?.id),
  });

  const menuTreeNodes = useMemo(
    () => toMenuTreeNodes(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const allMenuKeys = useMemo(
    () => collectAllMenuKeys(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const serverCheckedKeys = useMemo(() => {
    if (!menuDrawerOpen || !tenantMenusQuery.data) {
      return [];
    }
    return normalizeCheckedMenuKeys(
      menuTreeQuery.data ?? [],
      tenantMenusQuery.data,
    );
  }, [menuDrawerOpen, menuTreeQuery.data, tenantMenusQuery.data]);

  const activeCheckedKeys =
    menuSelectionOverride && menuSelectionOverride.tenantId === menuTenant?.id
      ? menuSelectionOverride.checked
      : serverCheckedKeys;

  const saveMutation = useMutation({
    mutationFn: async (values: TenantFormState) => {
      const payload: TenantSaveRequest = {
        name: values.name.trim(),
        code: values.code.trim(),
        status: values.status,
        enableMes: values.enableMes,
        expireAt: values.expireAt ? dayjs(values.expireAt).toISOString() : null,
      };
      if (editingTenant) {
        return tenantApi.update(editingTenant.id, payload);
      }
      payload.adminAccount = values.adminAccount.trim();
      payload.adminPassword = values.adminPassword;
      payload.adminName = values.adminName.trim();
      return tenantApi.create(payload);
    },
    onSuccess: async () => {
      const editedId = editingTenant?.id;
      toast.success(editingTenant ? '租户更新成功' : '租户创建成功');
      setModalOpen(false);
      setEditingTenant(null);
      await queryClient.invalidateQueries({ queryKey: ['tenants'] });

      const authState = useAuthStore.getState();
      const currentTid = authState.activeTenantId ?? authState.user?.tenantId;
      if (editedId && currentTid === editedId && typeof authApi?.me === 'function') {
        try {
          const me = await authApi.me();
          authState.setMe(me);
        } catch {
          // 忽略非关键会话刷新异常
        }
      }
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => tenantApi.remove(id),
    onSuccess: async () => {
      toast.success('租户删除成功');
      await queryClient.invalidateQueries({ queryKey: ['tenants'] });
    },
  });

  const saveMenusMutation = useMutation({
    mutationFn: ({ tenantId, menuIds }: { tenantId: string; menuIds: string[] }) =>
      tenantApi.setMenus(tenantId, menuIds),
    onSuccess: async () => {
      toast.success('租户可用菜单授权已保存');
      if (menuTenant) {
        await queryClient.invalidateQueries({
          queryKey: ['tenants', menuTenant.id, 'menus'],
        });
      }
      setMenuDrawerOpen(false);
      setMenuTenant(null);
      setMenuSelectionOverride(null);
    },
  });

  const openCreateModal = () => {
    setEditingTenant(null);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const openEditModal = (record: TenantDto) => {
    setEditingTenant(record);
    setDialogSeed((n) => n + 1);
    setModalOpen(true);
  };

  const openMenuDrawer = (record: TenantDto) => {
    setMenuTenant(record);
    setMenuSelectionOverride(null);
    setMenuDrawerOpen(true);
  };

  const handleSearch = (event?: FormEvent) => {
    event?.preventDefault();
    const nextKeyword = keywordInput.trim() || undefined;
    const nextStatus = statusInput !== '' ? Number(statusInput) : undefined;
    setQueryParams((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      keyword: nextKeyword,
      status: nextStatus !== undefined && !Number.isNaN(nextStatus) ? nextStatus : undefined,
    }));
  };

  const handleReset = () => {
    setKeywordInput('');
    setStatusInput('');
    setQueryParams((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
    }));
  };

  const handleSaveMenus = () => {
    if (!menuTenant) {
      return;
    }
    const mergedIds = collectCheckedWithAncestors(
      menuTreeQuery.data ?? [],
      activeCheckedKeys,
    );
    saveMenusMutation.mutate({
      tenantId: menuTenant.id,
      menuIds: mergedIds,
    });
  };

  const columns: ColumnDef<TenantDto>[] = [
    {
      accessorKey: 'name',
      header: '租户名称',
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.name}</span>
      ),
    },
    {
      accessorKey: 'code',
      header: '租户编码',
      size: 160,
      cell: ({ row }) => (
        <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
          {row.original.code}
        </code>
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
      accessorKey: 'enableMes',
      header: 'MES 模块',
      size: 100,
      cell: ({ row }) => (
        <Badge variant={row.original.enableMes ? 'success' : 'secondary'}>
          {row.original.enableMes ? '已启用' : '未启用'}
        </Badge>
      ),
    },
    {
      accessorKey: 'expireAt',
      header: '到期时间',
      size: 180,
      cell: ({ row }) => (
        <span className="tabular-nums text-muted-foreground">
          {row.original.expireAt
            ? dayjs(row.original.expireAt).format('YYYY-MM-DD HH:mm:ss')
            : '永不过期'}
        </span>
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
      size: 250,
      enableHiding: false,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            <Auth code="system:tenant:update">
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
            <Auth code="system:tenant:other">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => openMenuDrawer(record)}
              >
                <ShieldCheck className="h-3.5 w-3.5" />
                可用菜单授权
              </Button>
            </Auth>
            <Auth code="system:tenant:delete">
              <ConfirmDialog
                title="确认删除该租户？"
                description={`删除后租户「${record.name}」将无法使用`}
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
        title="租户管理"
        subtitle="管理系统租户生命周期、有效期限与可用菜单边界。"
        actions={
          <Auth code="system:tenant:create">
            <Button onClick={openCreateModal}>
              <Plus className="h-4 w-4" />
              新建租户
            </Button>
          </Auth>
        }
      />

      <DataTable<TenantDto>
        data={tenantsQuery.data?.items ?? []}
        columns={columns}
        loading={tenantsQuery.isLoading || tenantsQuery.isFetching}
        page={queryParams.page ?? 1}
        pageSize={queryParams.pageSize ?? 10}
        total={tenantsQuery.data?.total ?? 0}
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
                placeholder="租户名称 / 编码"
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
            onClick={() => void tenantsQuery.refetch()}
            disabled={tenantsQuery.isFetching}
          >
            <RefreshCw
              className={`h-3.5 w-3.5 ${tenantsQuery.isFetching ? 'animate-spin' : ''}`}
            />
            刷新
          </Button>
        }
      />

      {modalOpen ? (
        <TenantFormDialog
          key={`${editingTenant?.id ?? 'new'}-${dialogSeed}`}
          open={modalOpen}
          editingTenant={editingTenant}
          isSubmitting={saveMutation.isPending}
          onOpenChange={(open) => {
            setModalOpen(open);
            if (!open) {
              setEditingTenant(null);
            }
          }}
          onSubmit={(values) => saveMutation.mutate(values)}
        />
      ) : null}

      <Sheet
        open={menuDrawerOpen}
        onOpenChange={(open) => {
          setMenuDrawerOpen(open);
          if (!open) {
            setMenuTenant(null);
            setMenuSelectionOverride(null);
          }
        }}
      >
        <SheetContent className="flex flex-col sm:max-w-md">
          <SheetHeader>
            <SheetTitle className="flex items-center gap-2">
              <Building2 className="h-4 w-4 text-primary" />
              {menuTenant ? `可用菜单授权 - ${menuTenant.name}` : '可用菜单授权'}
            </SheetTitle>
            <SheetDescription>
              勾选该租户允许访问的菜单与按钮权限，未勾选菜单将对该租户隐藏。
            </SheetDescription>
          </SheetHeader>

          <div className="flex items-center gap-2 border-y border-border py-2.5">
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() => {
                if (!menuTenant) return;
                setMenuSelectionOverride({
                  tenantId: menuTenant.id,
                  checked: allMenuKeys,
                });
              }}
            >
              <CheckSquare className="h-3.5 w-3.5" />
              全选
            </Button>
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() => {
                if (!menuTenant) return;
                setMenuSelectionOverride({
                  tenantId: menuTenant.id,
                  checked: [],
                });
              }}
            >
              <Square className="h-3.5 w-3.5" />
              清空
            </Button>
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto pr-1">
            {menuTreeQuery.isLoading || tenantMenusQuery.isLoading ? (
              <div className="space-y-2.5 py-2">
                <Skeleton className="h-7 w-full" />
                <Skeleton className="h-7 w-5/6" />
                <Skeleton className="h-7 w-4/6" />
                <Skeleton className="h-7 w-5/6" />
              </div>
            ) : (
              <TreeView
                checkable
                searchable
                searchPlaceholder="搜索菜单名称..."
                nodes={menuTreeNodes}
                checkedKeys={activeCheckedKeys}
                onCheckedChange={(keys) => {
                  if (!menuTenant) return;
                  const normalized = normalizeCheckedMenuKeys(
                    menuTreeQuery.data ?? [],
                    keys,
                  );
                  setMenuSelectionOverride({
                    tenantId: menuTenant.id,
                    checked: normalized,
                  });
                }}
              />
            )}
          </div>

          <SheetFooter className="border-t border-border pt-4">
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setMenuDrawerOpen(false);
                setMenuTenant(null);
                setMenuSelectionOverride(null);
              }}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={saveMenusMutation.isPending}
              onClick={handleSaveMenus}
            >
              {saveMenusMutation.isPending ? '保存中...' : '保存授权'}
            </Button>
          </SheetFooter>
        </SheetContent>
      </Sheet>
    </div>
  );
}
