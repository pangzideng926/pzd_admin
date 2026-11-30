import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Loader2,
  Pencil,
  Plus,
  RotateCcw,
  Search,
  ShieldCheck,
  SlidersHorizontal,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { http, menuApi, orgApi, roleApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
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
import { TreeView, type TreeNodeData } from '@/components/ui/tree-view';
import {
  DataScopeType,
  MenuType,
  type MenuTreeNode,
  type OrgTreeNode,
  type RoleDto,
  type RoleSaveRequest,
} from '@/shared/api/types';
import { FieldPermDrawer } from './FieldPermDrawer';

interface RoleFormValues {
  name: string;
  code: string;
  dataScope: DataScopeType;
  sort: number;
  status: boolean;
}

interface RoleFormErrors {
  name?: string;
  code?: string;
}

const DATA_SCOPE_OPTIONS: Array<{
  value: DataScopeType;
  label: string;
  variant: BadgeProps['variant'];
}> = [
  { value: DataScopeType.All, label: '全部', variant: 'success' },
  { value: DataScopeType.OrgAndChildren, label: '本部门及下级', variant: 'info' },
  { value: DataScopeType.Org, label: '本部门', variant: 'indigo' },
  { value: DataScopeType.Self, label: '本人', variant: 'warning' },
  { value: DataScopeType.Custom, label: '自定义', variant: 'purple' },
];

const DATA_SCOPE_MAP = Object.fromEntries(
  DATA_SCOPE_OPTIONS.map((item) => [item.value, item]),
) as Record<
  DataScopeType,
  { value: DataScopeType; label: string; variant: BadgeProps['variant'] }
>;

const MENU_TYPE_LABELS: Record<
  MenuType,
  { text: string; variant: BadgeProps['variant'] }
> = {
  [MenuType.Directory]: { text: '目录', variant: 'indigo' },
  [MenuType.Menu]: { text: '菜单', variant: 'info' },
  [MenuType.Button]: { text: '按钮', variant: 'warning' },
};

async function fetchAvailableMenuTree(): Promise<MenuTreeNode[]> {
  try {
    const res = await http.get<MenuTreeNode[]>('/menus/tree', {
      params: { tenantAvailable: true },
    });
    if (Array.isArray(res)) {
      return res;
    }
  } catch {
    // Gracefully fall back to standard menu tree when tenantAvailable query fails
  }
  const fallback = await menuApi.tree();
  return Array.isArray(fallback) ? fallback : [];
}

function toMenuTreeNodes(nodes: readonly MenuTreeNode[]): TreeNodeData[] {
  return nodes.map((node) => {
    const typeMeta = MENU_TYPE_LABELS[node.type] ?? {
      text: '菜单',
      variant: 'secondary' as const,
    };
    return {
      key: node.id,
      searchText: node.title,
      label: (
        <span className="inline-flex items-center gap-1.5">
          <span>{node.title}</span>
          <Badge variant={typeMeta.variant}>{typeMeta.text}</Badge>
        </span>
      ),
      children:
        node.children && node.children.length > 0
          ? toMenuTreeNodes(node.children)
          : undefined,
    };
  });
}

function toOrgTreeNodes(nodes: readonly OrgTreeNode[]): TreeNodeData[] {
  return nodes.map((node) => ({
    key: node.id,
    searchText: node.name,
    label: node.name,
    children:
      node.children && node.children.length > 0
        ? toOrgTreeNodes(node.children)
        : undefined,
  }));
}

interface TreeIdNode {
  id: string;
  children?: readonly TreeIdNode[];
}

function collectTreeKeys(nodes: readonly TreeIdNode[]): string[] {
  const keys: string[] = [];
  const walk = (items: readonly TreeIdNode[]) => {
    for (const item of items) {
      keys.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

function isNodeFullyChecked(
  node: MenuTreeNode,
  selectedSet: Set<string>,
): boolean {
  if (!selectedSet.has(node.id)) {
    return false;
  }
  if (!node.children || node.children.length === 0) {
    return true;
  }
  return node.children.every((child) => isNodeFullyChecked(child, selectedSet));
}

function getDisplayCheckedMenuKeys(
  nodes: readonly MenuTreeNode[],
  selectedIds: readonly string[],
): string[] {
  const selectedSet = new Set(selectedIds);
  const result: string[] = [];
  const walk = (items: readonly MenuTreeNode[]) => {
    for (const item of items) {
      if (isNodeFullyChecked(item, selectedSet)) {
        result.push(item.id);
      }
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return result;
}

function normalizeCascadeCheckedKeys(
  nodes: readonly MenuTreeNode[],
  rawKeys: readonly string[],
): string[] {
  const rawSet = new Set(rawKeys);
  const normalized = new Set<string>();

  const walk = (node: MenuTreeNode): boolean => {
    if (!node.children || node.children.length === 0) {
      const checked = rawSet.has(node.id);
      if (checked) {
        normalized.add(node.id);
      }
      return checked;
    }
    const childResults = node.children.map((child) => walk(child));
    const allChildrenChecked = childResults.every(Boolean);
    if (allChildrenChecked) {
      normalized.add(node.id);
    }
    return allChildrenChecked;
  };

  for (const node of nodes) {
    walk(node);
  }
  return Array.from(normalized);
}

function getHalfCheckedAncestors(
  nodes: readonly MenuTreeNode[],
  checkedIds: readonly string[],
): string[] {
  const checkedSet = new Set(checkedIds);
  const halfChecked = new Set<string>();

  const walk = (item: MenuTreeNode): boolean => {
    let hasCheckedDescendant = checkedSet.has(item.id);
    if (item.children && item.children.length > 0) {
      for (const child of item.children) {
        if (walk(child)) {
          hasCheckedDescendant = true;
        }
      }
    }
    if (hasCheckedDescendant && !checkedSet.has(item.id)) {
      halfChecked.add(item.id);
    }
    return hasCheckedDescendant;
  };

  for (const node of nodes) {
    walk(node);
  }
  return Array.from(halfChecked);
}

const DEFAULT_FORM_VALUES: RoleFormValues = {
  name: '',
  code: '',
  dataScope: DataScopeType.All,
  sort: 0,
  status: true,
};

export default function RolesPage() {
  const queryClient = useQueryClient();

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState<string | undefined>(undefined);

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingRole, setEditingRole] = useState<RoleDto | null>(null);
  const [formOverrides, setFormOverrides] = useState<Partial<RoleFormValues> | null>(null);
  const [formErrors, setFormErrors] = useState<RoleFormErrors>({});

  const [deleteTarget, setDeleteTarget] = useState<RoleDto | null>(null);
  const [fieldPermOpen, setFieldPermOpen] = useState(false);
  const [fieldPermRole, setFieldPermRole] = useState<RoleDto | null>(null);

  const [userMenuSelection, setUserMenuSelection] = useState<{
    checked: string[];
    halfChecked: string[];
  } | null>(null);
  const [userOrgKeys, setUserOrgKeys] = useState<string[] | null>(null);
  const [menuExpandAll, setMenuExpandAll] = useState(true);
  const [menuExpandCycle, setMenuExpandCycle] = useState(0);

  const rolesQuery = useQuery({
    queryKey: ['roles', 'page', page, pageSize, appliedKeyword],
    queryFn: () =>
      roleApi.page({
        page,
        pageSize,
        keyword: appliedKeyword,
      }),
  });

  const roleDetailQuery = useQuery({
    queryKey: ['roles', 'detail', editingRole?.id],
    queryFn: () => roleApi.get(editingRole!.id),
    enabled: drawerOpen && Boolean(editingRole?.id),
  });

  const formValues = useMemo<RoleFormValues>(() => {
    const source = editingRole ? (roleDetailQuery.data ?? editingRole) : null;
    const base: RoleFormValues = source
      ? {
          name: source.name,
          code: source.code,
          dataScope: source.dataScope,
          sort: source.sort,
          status: source.status === 1,
        }
      : DEFAULT_FORM_VALUES;
    return formOverrides ? { ...base, ...formOverrides } : base;
  }, [editingRole, roleDetailQuery.data, formOverrides]);

  const setFormValues = (
    updater:
      | Partial<RoleFormValues>
      | ((prev: RoleFormValues) => RoleFormValues),
  ) => {
    setFormOverrides((prev) => {
      const source = editingRole ? (roleDetailQuery.data ?? editingRole) : null;
      const base: RoleFormValues = source
        ? {
            name: source.name,
            code: source.code,
            dataScope: source.dataScope,
            sort: source.sort,
            status: source.status === 1,
          }
        : DEFAULT_FORM_VALUES;
      const current = prev ? { ...base, ...prev } : base;
      const next =
        typeof updater === 'function' ? updater(current) : { ...current, ...updater };
      return next;
    });
  };

  const isCustomScope = formValues.dataScope === DataScopeType.Custom;

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'tenantAvailable'],
    queryFn: fetchAvailableMenuTree,
    enabled: drawerOpen,
    staleTime: 60 * 1000,
  });

  const orgTreeQuery = useQuery({
    queryKey: ['orgs', 'tree'],
    queryFn: () => orgApi.tree(),
    enabled: drawerOpen && isCustomScope,
    staleTime: 60 * 1000,
  });

  const rawMenuTree = useMemo(() => menuTreeQuery.data ?? [], [menuTreeQuery.data]);
  const rawOrgTree = useMemo(() => orgTreeQuery.data ?? [], [orgTreeQuery.data]);
  const menuTreeNodes = useMemo(() => toMenuTreeNodes(rawMenuTree), [rawMenuTree]);
  const orgTreeNodes = useMemo(() => toOrgTreeNodes(rawOrgTree), [rawOrgTree]);
  const allMenuKeys = useMemo(() => collectTreeKeys(rawMenuTree), [rawMenuTree]);
  const allOrgKeys = useMemo(() => collectTreeKeys(rawOrgTree), [rawOrgTree]);

  const effectiveMenuSelection = useMemo(() => {
    if (userMenuSelection) {
      return userMenuSelection;
    }
    if (!editingRole) {
      return { checked: [], halfChecked: [] };
    }
    const source = roleDetailQuery.data ?? editingRole;
    const rawMenuIds = source.menuIds ?? [];
    if (rawMenuTree.length > 0) {
      const displayChecked = getDisplayCheckedMenuKeys(rawMenuTree, rawMenuIds);
      return {
        checked: displayChecked,
        halfChecked: getHalfCheckedAncestors(rawMenuTree, displayChecked),
      };
    }
    return { checked: rawMenuIds, halfChecked: [] };
  }, [userMenuSelection, editingRole, roleDetailQuery.data, rawMenuTree]);

  const effectiveOrgKeys = useMemo(() => {
    if (userOrgKeys) {
      return userOrgKeys;
    }
    if (!editingRole) {
      return [];
    }
    const source = roleDetailQuery.data ?? editingRole;
    return source.orgIds ?? [];
  }, [userOrgKeys, editingRole, roleDetailQuery.data]);

  const saveMutation = useMutation({
    mutationFn: async (payload: RoleSaveRequest) => {
      if (editingRole) {
        return roleApi.update(editingRole.id, payload);
      }
      return roleApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingRole ? '角色更新成功' : '角色创建成功');
      setDrawerOpen(false);
      setEditingRole(null);
      await queryClient.invalidateQueries({ queryKey: ['roles'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => roleApi.remove(id),
    onSuccess: async () => {
      toast.success('角色删除成功');
      await queryClient.invalidateQueries({ queryKey: ['roles'] });
    },
  });

  const openCreateDrawer = () => {
    setEditingRole(null);
    setUserMenuSelection(null);
    setUserOrgKeys(null);
    setMenuExpandAll(true);
    setMenuExpandCycle((c) => c + 1);
    setFormErrors({});
    setFormOverrides(null);
    setDrawerOpen(true);
  };

  const openEditDrawer = (record: RoleDto) => {
    setEditingRole(record);
    setUserMenuSelection(null);
    setUserOrgKeys(null);
    setMenuExpandAll(true);
    setMenuExpandCycle((c) => c + 1);
    setFormErrors({});
    setFormOverrides(null);
    setDrawerOpen(true);
  };

  const closeDrawer = () => {
    setDrawerOpen(false);
    setEditingRole(null);
    setFormOverrides(null);
    setFormErrors({});
  };

  const openFieldPermDrawer = (record: RoleDto) => {
    setFieldPermRole(record);
    setFieldPermOpen(true);
  };

  const closeFieldPermDrawer = () => {
    setFieldPermOpen(false);
    setFieldPermRole(null);
  };

  const handleSearch = () => {
    const trimmed = keywordInput.trim();
    setPage(1);
    setAppliedKeyword(trimmed || undefined);
  };

  const handleReset = () => {
    setKeywordInput('');
    setPage(1);
    setAppliedKeyword(undefined);
  };

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    const errors: RoleFormErrors = {};
    if (!formValues.name.trim()) {
      errors.name = '请输入角色名称';
    }
    if (!formValues.code.trim()) {
      errors.code = '请输入角色编码';
    }
    if (Object.keys(errors).length > 0) {
      setFormErrors(errors);
      return;
    }

    const menuIds = Array.from(
      new Set([
        ...effectiveMenuSelection.checked,
        ...effectiveMenuSelection.halfChecked,
      ]),
    );
    const payload: RoleSaveRequest = {
      name: formValues.name.trim(),
      code: formValues.code.trim(),
      dataScope: formValues.dataScope,
      sort: Number.isFinite(formValues.sort) ? formValues.sort : 0,
      status: formValues.status ? 1 : 0,
      menuIds,
      orgIds: formValues.dataScope === DataScopeType.Custom ? effectiveOrgKeys : [],
    };
    try {
      await saveMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const columns: ColumnDef<RoleDto>[] = [
    {
      accessorKey: 'name',
      header: '角色名称',
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.name}</span>
      ),
    },
    {
      accessorKey: 'code',
      header: '角色编码',
      cell: ({ row }) => (
        <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
          {row.original.code}
        </code>
      ),
    },
    {
      accessorKey: 'dataScope',
      header: '数据范围',
      size: 150,
      cell: ({ row }) => {
        const meta = DATA_SCOPE_MAP[row.original.dataScope];
        return meta ? (
          <Badge variant={meta.variant}>{meta.label}</Badge>
        ) : (
          <Badge variant="secondary">{row.original.dataScope}</Badge>
        );
      },
    },
    {
      accessorKey: 'sort',
      header: '排序',
      size: 90,
      cell: ({ row }) => <span className="tabular-nums">{row.original.sort}</span>,
    },
    {
      accessorKey: 'status',
      header: '状态',
      size: 100,
      cell: ({ row }) =>
        row.original.status === 1 ? (
          <Badge variant="success">启用</Badge>
        ) : (
          <Badge variant="destructive">禁用</Badge>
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
      enableHiding: false,
      size: 260,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            <Auth code="system:role:edit">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditDrawer(record)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:role:edit">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openFieldPermDrawer(record)}
              >
                <SlidersHorizontal className="h-3.5 w-3.5" />
                字段权限
              </Button>
            </Auth>
            <Auth code="system:role:delete">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => setDeleteTarget(record)}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            </Auth>
          </div>
        );
      },
    },
  ];

  return (
    <div className="space-y-4">
      <PageHeader
        title="角色管理"
        subtitle="管理系统角色、数据权限范围与菜单/字段权限分配"
        actions={
          <Auth code="system:role:add">
            <Button onClick={openCreateDrawer}>
              <Plus className="h-4 w-4" />
              新增角色
            </Button>
          </Auth>
        }
      />

      <DataTable<RoleDto>
        data={rolesQuery.data?.items ?? []}
        columns={columns}
        loading={rolesQuery.isLoading || rolesQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={rolesQuery.data?.total ?? 0}
        onPageChange={(nextPage, nextSize) => {
          setPage(nextPage);
          setPageSize(nextSize);
        }}
        searchSlot={
          <form
            className="flex flex-wrap items-center gap-2"
            onSubmit={(e) => {
              e.preventDefault();
              handleSearch();
            }}
          >
            <div className="relative w-64">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
              <Input
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                placeholder="按角色名称或编码搜索"
                className="pl-8"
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

      <Sheet open={drawerOpen} onOpenChange={(next) => !next && closeDrawer()}>
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle className="flex items-center gap-2">
              <ShieldCheck className="h-4 w-4 text-primary" />
              <span>{editingRole ? '编辑角色' : '新增角色'}</span>
            </SheetTitle>
            <SheetDescription>
              配置角色基本信息、数据访问范围与可用菜单权限
            </SheetDescription>
          </SheetHeader>

          <form
            id="role-edit-form"
            onSubmit={handleSubmit}
            className="flex flex-1 flex-col overflow-hidden"
          >
            <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
              {roleDetailQuery.isFetching ? (
                <div className="flex items-center gap-2 rounded-lg border border-border bg-muted/30 px-3 py-2 text-xs text-muted-foreground">
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  <span>正在同步角色详情...</span>
                </div>
              ) : null}

              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="role-name">角色名称</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <Input
                  id="role-name"
                  placeholder="例如：部门主管"
                  maxLength={50}
                  value={formValues.name}
                  onChange={(e) => {
                    setFormValues((prev) => ({ ...prev, name: e.target.value }));
                    if (formErrors.name) {
                      setFormErrors((prev) => ({ ...prev, name: undefined }));
                    }
                  }}
                />
                {formErrors.name ? (
                  <p className="text-xs text-destructive">{formErrors.name}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="role-code">角色编码</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <Input
                  id="role-code"
                  placeholder="例如：dept_manager"
                  maxLength={50}
                  value={formValues.code}
                  onChange={(e) => {
                    setFormValues((prev) => ({ ...prev, code: e.target.value }));
                    if (formErrors.code) {
                      setFormErrors((prev) => ({ ...prev, code: undefined }));
                    }
                  }}
                />
                {formErrors.code ? (
                  <p className="text-xs text-destructive">{formErrors.code}</p>
                ) : null}
              </div>

              <div className="grid grid-cols-2 gap-4">
                <div className="space-y-1.5">
                  <Label htmlFor="role-sort">排序</Label>
                  <Input
                    id="role-sort"
                    type="number"
                    min={0}
                    max={9999}
                    value={formValues.sort}
                    onChange={(e) =>
                      setFormValues((prev) => ({
                        ...prev,
                        sort: Number(e.target.value || 0),
                      }))
                    }
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="role-status">状态</Label>
                  <div className="flex h-9 items-center gap-2.5">
                    <Switch
                      id="role-status"
                      checked={formValues.status}
                      onCheckedChange={(checked) =>
                        setFormValues((prev) => ({ ...prev, status: checked }))
                      }
                    />
                    <span className="text-sm text-muted-foreground">
                      {formValues.status ? '启用' : '禁用'}
                    </span>
                  </div>
                </div>
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="role-data-scope">数据范围</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <SimpleSelect
                  id="role-data-scope"
                  value={String(formValues.dataScope)}
                  options={DATA_SCOPE_OPTIONS.map((item) => ({
                    value: String(item.value),
                    label: item.label,
                  }))}
                  onValueChange={(next) =>
                    setFormValues((prev) => ({
                      ...prev,
                      dataScope: Number(next) as DataScopeType,
                    }))
                  }
                />
              </div>

              {isCustomScope ? (
                <div className="space-y-1.5">
                  <Label>自定义机构权限</Label>
                  <div className="max-h-60 overflow-y-auto rounded-lg border border-border bg-background p-2.5">
                    {orgTreeQuery.isLoading ? (
                      <div className="flex items-center justify-center gap-2 py-6 text-xs text-muted-foreground">
                        <Loader2 className="h-4 w-4 animate-spin" />
                        <span>正在加载机构树...</span>
                      </div>
                    ) : (
                      <TreeView
                        checkable
                        checkStrictly
                        defaultExpandAll
                        nodes={orgTreeNodes}
                        checkedKeys={effectiveOrgKeys}
                        emptyText="暂无机构数据"
                        onCheckedChange={(keys) => setUserOrgKeys(keys)}
                      />
                    )}
                  </div>
                  <p className="text-xs text-muted-foreground">
                    已选机构数：{effectiveOrgKeys.length}（共 {allOrgKeys.length} 个）
                  </p>
                </div>
              ) : null}

              <div className="space-y-1.5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <Label>菜单与按钮权限</Label>
                  <div className="flex items-center gap-1">
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      className="h-7 px-2 text-xs text-primary"
                      onClick={() =>
                        setUserMenuSelection({
                          checked: allMenuKeys,
                          halfChecked: [],
                        })
                      }
                    >
                      全选
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      className="h-7 px-2 text-xs text-primary"
                      onClick={() =>
                        setUserMenuSelection({ checked: [], halfChecked: [] })
                      }
                    >
                      清空
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      className="h-7 px-2 text-xs text-primary"
                      onClick={() => {
                        setMenuExpandAll((prev) => !prev);
                        setMenuExpandCycle((c) => c + 1);
                      }}
                    >
                      {menuExpandAll ? '折叠' : '展开'}
                    </Button>
                  </div>
                </div>
                <div className="max-h-80 overflow-y-auto rounded-lg border border-border bg-background p-2.5">
                  {menuTreeQuery.isLoading ? (
                    <div className="flex items-center justify-center gap-2 py-6 text-xs text-muted-foreground">
                      <Loader2 className="h-4 w-4 animate-spin" />
                      <span>正在加载菜单树...</span>
                    </div>
                  ) : (
                    <TreeView
                      key={`${editingRole?.id ?? 'new'}-${menuExpandCycle}`}
                      checkable
                      defaultExpandAll={menuExpandAll}
                      nodes={menuTreeNodes}
                      checkedKeys={effectiveMenuSelection.checked}
                      emptyText="暂无可分配菜单"
                      onCheckedChange={(rawKeys) => {
                        const checked = normalizeCascadeCheckedKeys(
                          rawMenuTree,
                          rawKeys,
                        );
                        setUserMenuSelection({
                          checked,
                          halfChecked: getHalfCheckedAncestors(
                            rawMenuTree,
                            checked,
                          ),
                        });
                      }}
                    />
                  )}
                </div>
              </div>
            </div>

            <SheetFooter className="border-t border-border px-6 py-4">
              <Button type="button" variant="outline" onClick={closeDrawer}>
                取消
              </Button>
              <Button type="submit" disabled={saveMutation.isPending}>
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
          </form>
        </SheetContent>
      </Sheet>

      <ConfirmDialog
        open={Boolean(deleteTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setDeleteTarget(null);
          }
        }}
        title={deleteTarget ? `确认删除角色“${deleteTarget.name}”吗？` : '确认删除角色'}
        description="删除后关联用户将失去该角色授权，操作不可撤销。"
        confirmText="确认删除"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deleteTarget) {
            await deleteMutation.mutateAsync(deleteTarget.id);
          }
        }}
      />

      <FieldPermDrawer
        open={fieldPermOpen}
        role={fieldPermRole}
        onClose={closeFieldPermDrawer}
      />
    </div>
  );
}
