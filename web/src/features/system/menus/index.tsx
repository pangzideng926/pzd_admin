import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ChevronsDownUp,
  ChevronsUpDown,
  CornerDownRight,
  Loader2,
  Pencil,
  Plus,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { menuApi } from '@/app/http';
import { Auth } from '@/components/Auth';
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
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { Segmented } from '@/components/ui/segmented';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { TreeSelect, type TreeNodeData } from '@/components/ui/tree-view';
import {
  MenuClient,
  MenuType,
  type MenuSaveRequest,
  type MenuTreeNode,
} from '@/shared/api/types';

type ClientFilter = '__all__' | MenuClient;

interface MenuFormValues {
  parentId: string | null;
  type: MenuType;
  client: MenuClient;
  title: string;
  path: string;
  component: string;
  icon: string;
  permissionCode: string;
  sort: number;
  visible: boolean;
  keepAlive: boolean;
}

interface MenuFormErrors {
  title?: string;
  permissionCode?: string;
}

const CLIENT_FILTER_OPTIONS: Array<{ label: string; value: ClientFilter }> = [
  { label: '全部', value: '__all__' },
  { label: 'Web', value: MenuClient.Web },
  { label: 'Mobile', value: MenuClient.Mobile },
  { label: 'All', value: MenuClient.All },
];

const CLIENT_FORM_OPTIONS: Array<{ label: string; value: MenuClient }> = [
  { label: 'Web', value: MenuClient.Web },
  { label: 'Mobile', value: MenuClient.Mobile },
  { label: 'All', value: MenuClient.All },
];

const MENU_TYPE_META: Record<
  MenuType,
  { label: string; variant: BadgeProps['variant'] }
> = {
  [MenuType.Directory]: { label: '目录', variant: 'indigo' },
  [MenuType.Menu]: { label: '菜单', variant: 'info' },
  [MenuType.Button]: { label: '按钮', variant: 'warning' },
};

const CLIENT_TAG_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  [MenuClient.Web]: { label: 'Web', variant: 'info' },
  [MenuClient.Mobile]: { label: 'Mobile', variant: 'purple' },
  [MenuClient.All]: { label: 'All', variant: 'success' },
};

function normalizeMenuTree(nodes: readonly MenuTreeNode[]): MenuTreeNode[] {
  return nodes.map((node) => ({
    ...node,
    children:
      node.children && node.children.length > 0
        ? normalizeMenuTree(node.children)
        : undefined,
  }));
}

function filterMenuTreeByKeyword(
  nodes: readonly MenuTreeNode[],
  keyword: string,
): MenuTreeNode[] {
  const q = keyword.trim().toLowerCase();
  if (!q) {
    return normalizeMenuTree(nodes);
  }
  return nodes.reduce<MenuTreeNode[]>((acc, node) => {
    const matchedSelf =
      node.title.toLowerCase().includes(q) ||
      (node.permissionCode ?? '').toLowerCase().includes(q) ||
      (node.path ?? '').toLowerCase().includes(q);
    const filteredChildren = node.children
      ? filterMenuTreeByKeyword(node.children, keyword)
      : [];
    if (matchedSelf || filteredChildren.length > 0) {
      acc.push({
        ...node,
        children: filteredChildren.length > 0 ? filteredChildren : undefined,
      });
    }
    return acc;
  }, []);
}

function collectSubtreeIds(node: MenuTreeNode): Set<string> {
  const ids = new Set<string>([node.id]);
  const walk = (items?: readonly MenuTreeNode[]) => {
    if (!items) return;
    for (const item of items) {
      ids.add(item.id);
      walk(item.children);
    }
  };
  walk(node.children);
  return ids;
}

function findNodeById(
  nodes: readonly MenuTreeNode[],
  targetId: string,
): MenuTreeNode | null {
  for (const node of nodes) {
    if (node.id === targetId) {
      return node;
    }
    if (node.children) {
      const found = findNodeById(node.children, targetId);
      if (found) return found;
    }
  }
  return null;
}

function buildParentTreeNodes(
  nodes: readonly MenuTreeNode[],
  excludedIds: Set<string>,
): TreeNodeData[] {
  return nodes.reduce<TreeNodeData[]>((acc, node) => {
    if (node.type === MenuType.Button || excludedIds.has(node.id)) {
      return acc;
    }
    const children = node.children
      ? buildParentTreeNodes(node.children, excludedIds)
      : [];
    acc.push({
      key: node.id,
      searchText: node.title,
      label: node.title,
      children: children.length > 0 ? children : undefined,
    });
    return acc;
  }, []);
}

const DEFAULT_FORM_VALUES: MenuFormValues = {
  parentId: null,
  type: MenuType.Menu,
  client: MenuClient.Web,
  title: '',
  path: '',
  component: '',
  icon: '',
  permissionCode: '',
  sort: 0,
  visible: true,
  keepAlive: false,
};

export default function MenusPage() {
  const queryClient = useQueryClient();

  const [clientFilter, setClientFilter] = useState<ClientFilter>('__all__');
  const [keyword, setKeyword] = useState('');
  const [expandAll, setExpandAll] = useState(true);
  const [expandCycle, setExpandCycle] = useState(0);

  const [modalOpen, setModalOpen] = useState(false);
  const [editingMenu, setEditingMenu] = useState<MenuTreeNode | null>(null);
  const [formValues, setFormValues] = useState<MenuFormValues>(DEFAULT_FORM_VALUES);
  const [formErrors, setFormErrors] = useState<MenuFormErrors>({});

  const [deleteTarget, setDeleteTarget] = useState<MenuTreeNode | null>(null);

  const menusQuery = useQuery({
    queryKey: ['menus', 'tree', clientFilter],
    queryFn: () =>
      menuApi.tree(
        clientFilter !== '__all__' ? { client: clientFilter } : undefined,
      ),
  });

  const parentTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'parent-options'],
    queryFn: () => menuApi.tree(),
    enabled: modalOpen,
    staleTime: 30 * 1000,
  });

  const filteredTree = useMemo(
    () =>
      filterMenuTreeByKeyword(
        Array.isArray(menusQuery.data) ? menusQuery.data : [],
        keyword,
      ),
    [menusQuery.data, keyword],
  );

  const parentTreeNodes = useMemo(() => {
    const allNodes = parentTreeQuery.data ?? [];
    if (!editingMenu) {
      return buildParentTreeNodes(allNodes, new Set());
    }
    const targetNode = findNodeById(allNodes, editingMenu.id) ?? editingMenu;
    return buildParentTreeNodes(allNodes, collectSubtreeIds(targetNode));
  }, [parentTreeQuery.data, editingMenu]);

  const saveMutation = useMutation({
    mutationFn: async (payload: MenuSaveRequest) => {
      if (editingMenu) {
        return menuApi.update(editingMenu.id, payload);
      }
      return menuApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingMenu ? '菜单更新成功' : '菜单创建成功');
      setModalOpen(false);
      setEditingMenu(null);
      await queryClient.invalidateQueries({ queryKey: ['menus'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => menuApi.remove(id),
    onSuccess: async () => {
      toast.success('菜单删除成功');
      await queryClient.invalidateQueries({ queryKey: ['menus'] });
    },
  });

  const openCreateModal = () => {
    setEditingMenu(null);
    setFormErrors({});
    setFormValues({
      ...DEFAULT_FORM_VALUES,
      client: clientFilter === '__all__' ? MenuClient.Web : clientFilter,
    });
    setModalOpen(true);
  };

  const openCreateChildModal = (parent: MenuTreeNode) => {
    const defaultChildType =
      parent.type === MenuType.Directory ? MenuType.Menu : MenuType.Button;
    setEditingMenu(null);
    setFormErrors({});
    setFormValues({
      ...DEFAULT_FORM_VALUES,
      parentId: parent.id,
      type: defaultChildType,
      client: parent.client ?? MenuClient.Web,
      visible: defaultChildType !== MenuType.Button,
    });
    setModalOpen(true);
  };

  const openEditModal = (record: MenuTreeNode) => {
    setEditingMenu(record);
    setFormErrors({});
    setFormValues({
      parentId: record.parentId ?? null,
      type: record.type,
      client: record.client ?? MenuClient.Web,
      title: record.title,
      path: record.path ?? '',
      component: record.component ?? '',
      icon: record.icon ?? '',
      permissionCode: record.permissionCode ?? '',
      sort: record.sort ?? 0,
      visible: record.visible ?? true,
      keepAlive: record.keepAlive ?? false,
    });
    setModalOpen(true);
  };

  const closeModal = () => {
    setModalOpen(false);
    setEditingMenu(null);
    setFormErrors({});
  };

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    const errors: MenuFormErrors = {};
    if (!formValues.title.trim()) {
      errors.title = '请输入菜单标题';
    }
    if (
      formValues.type === MenuType.Button &&
      !formValues.permissionCode.trim()
    ) {
      errors.permissionCode = '按钮类型必须填写权限码';
    }
    if (Object.keys(errors).length > 0) {
      setFormErrors(errors);
      return;
    }

    const isButton = formValues.type === MenuType.Button;
    const isMenu = formValues.type === MenuType.Menu;

    const payload: MenuSaveRequest = {
      parentId: formValues.parentId || null,
      type: formValues.type,
      client: formValues.client,
      title: formValues.title.trim(),
      path: isButton ? null : formValues.path.trim() || null,
      component: isMenu ? formValues.component.trim() || null : null,
      icon: isButton ? null : formValues.icon.trim() || null,
      permissionCode: formValues.permissionCode.trim() || null,
      sort: Number.isFinite(formValues.sort) ? formValues.sort : 0,
      visible: isButton ? false : Boolean(formValues.visible),
      keepAlive: isMenu ? Boolean(formValues.keepAlive) : false,
    };

    try {
      await saveMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const columns: ColumnDef<MenuTreeNode>[] = [
    {
      accessorKey: 'title',
      header: '菜单名称',
      size: 220,
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.title}</span>
      ),
    },
    {
      accessorKey: 'type',
      header: '类型',
      size: 90,
      cell: ({ row }) => {
        const meta = MENU_TYPE_META[row.original.type];
        return meta ? (
          <Badge variant={meta.variant}>{meta.label}</Badge>
        ) : (
          <Badge variant="secondary">{row.original.type}</Badge>
        );
      },
    },
    {
      accessorKey: 'client',
      header: '终端',
      size: 90,
      cell: ({ row }) => {
        const meta = CLIENT_TAG_META[String(row.original.client)] ?? {
          label: String(row.original.client),
          variant: 'secondary' as const,
        };
        return <Badge variant={meta.variant}>{meta.label}</Badge>;
      },
    },
    {
      accessorKey: 'permissionCode',
      header: '权限码',
      size: 190,
      cell: ({ row }) =>
        row.original.permissionCode ? (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-muted-foreground">
            {row.original.permissionCode}
          </code>
        ) : (
          <span className="text-muted-foreground">-</span>
        ),
    },
    {
      accessorKey: 'path',
      header: '路由路径',
      size: 180,
      cell: ({ row }) => (
        <span className="text-muted-foreground">{row.original.path || '-'}</span>
      ),
    },
    {
      accessorKey: 'component',
      header: '组件路径',
      size: 170,
      cell: ({ row }) => (
        <span className="text-muted-foreground">
          {row.original.component || '-'}
        </span>
      ),
    },
    {
      accessorKey: 'sort',
      header: '排序',
      size: 75,
      cell: ({ row }) => <span className="tabular-nums">{row.original.sort}</span>,
    },
    {
      accessorKey: 'visible',
      header: '可见',
      size: 80,
      cell: ({ row }) => {
        if (row.original.type === MenuType.Button) {
          return <span className="text-muted-foreground">-</span>;
        }
        return row.original.visible ? (
          <Badge variant="success">显示</Badge>
        ) : (
          <Badge variant="secondary">隐藏</Badge>
        );
      },
    },
    {
      id: 'actions',
      header: '操作',
      enableHiding: false,
      size: 240,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-wrap items-center gap-1">
            {record.type !== MenuType.Button ? (
              <Auth code="system:menu:create">
                <Button
                  variant="ghost"
                  size="sm"
                  className="h-7 px-2 text-xs text-primary hover:text-primary"
                  onClick={() => openCreateChildModal(record)}
                >
                  <CornerDownRight className="h-3.5 w-3.5" />
                  新增下级
                </Button>
              </Auth>
            ) : null}
            <Auth code="system:menu:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditModal(record)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:menu:delete">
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
        title="菜单管理"
        subtitle="按终端维度管理目录、页面路由及按钮权限标识"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Segmented<ClientFilter>
              options={CLIENT_FILTER_OPTIONS}
              value={clientFilter}
              onChange={(val) => setClientFilter(val)}
            />
            <Auth code="system:menu:create">
              <Button onClick={openCreateModal}>
                <Plus className="h-4 w-4" />
                新增菜单
              </Button>
            </Auth>
          </div>
        }
      />

      <DataTable<MenuTreeNode>
        key={`${clientFilter}-${expandCycle}`}
        data={filteredTree}
        columns={columns}
        loading={menusQuery.isLoading || menusQuery.isFetching}
        getSubRows={(row) => row.children}
        defaultExpanded={expandAll}
        showPagination={false}
        searchSlot={
          <div className="relative w-72">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              value={keyword}
              onChange={(e) => setKeyword(e.target.value)}
              placeholder="按标题、路由或权限码筛选"
              className="pr-8 pl-8"
            />
            {keyword ? (
              <button
                type="button"
                aria-label="清空筛选"
                onClick={() => setKeyword('')}
                className="absolute top-1/2 right-2 -translate-y-1/2 rounded p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
              >
                <X className="h-3.5 w-3.5" />
              </button>
            ) : null}
          </div>
        }
        actionsSlot={
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              setExpandAll((prev) => !prev);
              setExpandCycle((c) => c + 1);
            }}
          >
            {expandAll ? (
              <>
                <ChevronsDownUp className="h-3.5 w-3.5" />
                全部折叠
              </>
            ) : (
              <>
                <ChevronsUpDown className="h-3.5 w-3.5" />
                全部展开
              </>
            )}
          </Button>
        }
      />

      <Dialog open={modalOpen} onOpenChange={(open) => !open && closeModal()}>
        <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>{editingMenu ? '编辑菜单' : '新增菜单'}</DialogTitle>
            <DialogDescription>
              配置菜单节点层级、所属终端、路由及权限标识
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleSubmit} className="space-y-4">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-2">
                <div className="flex items-center gap-1">
                  <Label>菜单类型</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <RadioGroup
                  className="flex items-center gap-4 pt-1"
                  value={String(formValues.type)}
                  onValueChange={(val) => {
                    const nextType = Number(val) as MenuType;
                    setFormValues((prev) => ({ ...prev, type: nextType }));
                    if (nextType !== MenuType.Button && formErrors.permissionCode) {
                      setFormErrors((prev) => ({
                        ...prev,
                        permissionCode: undefined,
                      }));
                    }
                  }}
                >
                  <div className="flex items-center gap-1.5">
                    <RadioGroupItem
                      id="menu-type-dir"
                      value={String(MenuType.Directory)}
                    />
                    <Label htmlFor="menu-type-dir" className="font-normal cursor-pointer">
                      目录
                    </Label>
                  </div>
                  <div className="flex items-center gap-1.5">
                    <RadioGroupItem
                      id="menu-type-menu"
                      value={String(MenuType.Menu)}
                    />
                    <Label htmlFor="menu-type-menu" className="font-normal cursor-pointer">
                      菜单
                    </Label>
                  </div>
                  <div className="flex items-center gap-1.5">
                    <RadioGroupItem
                      id="menu-type-btn"
                      value={String(MenuType.Button)}
                    />
                    <Label htmlFor="menu-type-btn" className="font-normal cursor-pointer">
                      按钮
                    </Label>
                  </div>
                </RadioGroup>
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="menu-client">所属终端</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <SimpleSelect
                  id="menu-client"
                  value={formValues.client}
                  options={CLIENT_FORM_OPTIONS.map((opt) => ({
                    value: opt.value,
                    label: opt.label,
                  }))}
                  onValueChange={(val) =>
                    setFormValues((prev) => ({
                      ...prev,
                      client: val as MenuClient,
                    }))
                  }
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <Label>上级菜单</Label>
              <TreeSelect
                nodes={parentTreeNodes}
                value={formValues.parentId}
                disabled={parentTreeQuery.isLoading}
                placeholder={
                  parentTreeQuery.isLoading ? '正在加载菜单树...' : '不选则为顶级菜单'
                }
                onChange={(val) =>
                  setFormValues((prev) => ({ ...prev, parentId: val }))
                }
              />
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="menu-title">菜单标题</Label>
                  <span className="text-destructive" aria-hidden="true">*</span>
                </div>
                <Input
                  id="menu-title"
                  placeholder="例如：角色管理"
                  maxLength={50}
                  value={formValues.title}
                  onChange={(e) => {
                    setFormValues((prev) => ({ ...prev, title: e.target.value }));
                    if (formErrors.title) {
                      setFormErrors((prev) => ({ ...prev, title: undefined }));
                    }
                  }}
                />
                {formErrors.title ? (
                  <p className="text-xs text-destructive">{formErrors.title}</p>
                ) : null}
              </div>

              <div className="space-y-1.5">
                <div className="flex items-center gap-1">
                  <Label htmlFor="menu-permission-code">权限码</Label>
                  {formValues.type === MenuType.Button ? (
                    <span className="text-destructive" aria-hidden="true">*</span>
                  ) : null}
                </div>
                <Input
                  id="menu-permission-code"
                  placeholder={
                    formValues.type === MenuType.Button
                      ? '必填，例如：system:role:create'
                      : '可选，例如：system:role:select'
                  }
                  maxLength={100}
                  value={formValues.permissionCode}
                  onChange={(e) => {
                    setFormValues((prev) => ({
                      ...prev,
                      permissionCode: e.target.value,
                    }));
                    if (formErrors.permissionCode) {
                      setFormErrors((prev) => ({
                        ...prev,
                        permissionCode: undefined,
                      }));
                    }
                  }}
                />
                {formErrors.permissionCode ? (
                  <p className="text-xs text-destructive">
                    {formErrors.permissionCode}
                  </p>
                ) : null}
              </div>
            </div>

            {formValues.type !== MenuType.Button ? (
              <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="menu-path">路由路径</Label>
                  <Input
                    id="menu-path"
                    placeholder="例如：/system/roles"
                    maxLength={200}
                    value={formValues.path}
                    onChange={(e) =>
                      setFormValues((prev) => ({ ...prev, path: e.target.value }))
                    }
                  />
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="menu-icon">图标</Label>
                  <Input
                    id="menu-icon"
                    placeholder="例如：ShieldCheck"
                    maxLength={64}
                    value={formValues.icon}
                    onChange={(e) =>
                      setFormValues((prev) => ({ ...prev, icon: e.target.value }))
                    }
                  />
                </div>
              </div>
            ) : null}

            {formValues.type === MenuType.Menu ? (
              <div className="space-y-1.5">
                <Label htmlFor="menu-component">前端组件</Label>
                <Input
                  id="menu-component"
                  placeholder="例如：system/roles"
                  maxLength={200}
                  value={formValues.component}
                  onChange={(e) =>
                    setFormValues((prev) => ({
                      ...prev,
                      component: e.target.value,
                    }))
                  }
                />
              </div>
            ) : null}

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
              <div className="space-y-1.5">
                <Label htmlFor="menu-sort">排序</Label>
                <Input
                  id="menu-sort"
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

              {formValues.type !== MenuType.Button ? (
                <div className="space-y-1.5">
                  <Label htmlFor="menu-visible">是否显示</Label>
                  <div className="flex h-9 items-center gap-2.5">
                    <Switch
                      id="menu-visible"
                      checked={formValues.visible}
                      onCheckedChange={(checked) =>
                        setFormValues((prev) => ({ ...prev, visible: checked }))
                      }
                    />
                    <span className="text-sm text-muted-foreground">
                      {formValues.visible ? '显示' : '隐藏'}
                    </span>
                  </div>
                </div>
              ) : null}

              {formValues.type === MenuType.Menu ? (
                <div className="space-y-1.5">
                  <Label htmlFor="menu-keep-alive">页面缓存</Label>
                  <div className="flex h-9 items-center gap-2.5">
                    <Switch
                      id="menu-keep-alive"
                      checked={formValues.keepAlive}
                      onCheckedChange={(checked) =>
                        setFormValues((prev) => ({ ...prev, keepAlive: checked }))
                      }
                    />
                    <span className="text-sm text-muted-foreground">
                      {formValues.keepAlive ? '开启' : '关闭'}
                    </span>
                  </div>
                </div>
              ) : null}
            </div>

            <DialogFooter>
              <Button type="button" variant="outline" onClick={closeModal}>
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
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(deleteTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setDeleteTarget(null);
          }
        }}
        title={deleteTarget ? `确认删除“${deleteTarget.title}”吗？` : '确认删除菜单'}
        description="删除菜单将同步影响其权限标识配置，请确认是否继续。"
        confirmText="确认删除"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deleteTarget) {
            await deleteMutation.mutateAsync(deleteTarget.id);
          }
        }}
      />
    </div>
  );
}
