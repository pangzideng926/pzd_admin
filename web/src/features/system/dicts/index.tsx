import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BookOpen, Loader2, Pencil, Plus, Search, Trash2, X } from 'lucide-react';
import { toast } from 'sonner';
import { dictApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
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
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import type {
  DictDataDto,
  DictDataSaveRequest,
  DictTypeDto,
  DictTypeSaveRequest,
} from '@/shared/api/types';

interface DictTypeFormValues {
  name: string;
  code: string;
  status: boolean;
  remark: string;
}

interface DictTypeFormErrors {
  name?: string;
  code?: string;
}

interface DictDataFormValues {
  label: string;
  value: string;
  color: string;
  sort: number;
  status: boolean;
  remark: string;
}

interface DictDataFormErrors {
  label?: string;
  value?: string;
}

const COLOR_TO_VARIANT: Record<string, BadgeProps['variant']> = {
  green: 'success',
  success: 'success',
  lime: 'success',
  cyan: 'info',
  blue: 'info',
  processing: 'info',
  geekblue: 'indigo',
  indigo: 'indigo',
  orange: 'warning',
  gold: 'warning',
  warning: 'warning',
  red: 'destructive',
  volcano: 'destructive',
  error: 'destructive',
  purple: 'purple',
  magenta: 'purple',
  default: 'secondary',
};

function getSemanticVariant(color?: string | null): BadgeProps['variant'] {
  if (!color) {
    return 'secondary';
  }
  return COLOR_TO_VARIANT[color.trim().toLowerCase()] ?? 'secondary';
}

const TAG_COLOR_OPTIONS: Array<{ value: string; label: string }> = [
  { value: 'default', label: '默认 (default)' },
  { value: 'processing', label: '进行中 (processing)' },
  { value: 'success', label: '成功 (success)' },
  { value: 'warning', label: '警告 (warning)' },
  { value: 'error', label: '错误 (error)' },
  { value: 'blue', label: '蓝色 (blue)' },
  { value: 'cyan', label: '青色 (cyan)' },
  { value: 'green', label: '绿色 (green)' },
  { value: 'gold', label: '金色 (gold)' },
  { value: 'orange', label: '橙色 (orange)' },
  { value: 'red', label: '红色 (red)' },
  { value: 'purple', label: '紫色 (purple)' },
  { value: 'geekblue', label: '极客蓝 (geekblue)' },
  { value: 'magenta', label: '洋红 (magenta)' },
  { value: 'volcano', label: '火山红 (volcano)' },
  { value: 'lime', label: '青柠 (lime)' },
];

const DEFAULT_TYPE_FORM: DictTypeFormValues = {
  name: '',
  code: '',
  status: true,
  remark: '',
};

const DEFAULT_ITEM_FORM: DictDataFormValues = {
  label: '',
  value: '',
  color: '',
  sort: 0,
  status: true,
  remark: '',
};

export default function DictsPage() {
  const queryClient = useQueryClient();

  const [selectedType, setSelectedType] = useState<DictTypeDto | null>(null);
  const [typePage, setTypePage] = useState(1);
  const [typePageSize, setTypePageSize] = useState(10);
  const [typeKeyword, setTypeKeyword] = useState('');

  const [itemPage, setItemPage] = useState(1);
  const [itemPageSize, setItemPageSize] = useState(10);
  const [itemKeyword, setItemKeyword] = useState('');

  const [typeModalOpen, setTypeModalOpen] = useState(false);
  const [editingType, setEditingType] = useState<DictTypeDto | null>(null);
  const [typeForm, setTypeForm] = useState<DictTypeFormValues>(DEFAULT_TYPE_FORM);
  const [typeErrors, setTypeErrors] = useState<DictTypeFormErrors>({});

  const [itemModalOpen, setItemModalOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<DictDataDto | null>(null);
  const [itemForm, setItemForm] = useState<DictDataFormValues>(DEFAULT_ITEM_FORM);
  const [itemErrors, setItemErrors] = useState<DictDataFormErrors>({});

  const [deleteTypeTarget, setDeleteTypeTarget] = useState<DictTypeDto | null>(null);
  const [deleteItemTarget, setDeleteItemTarget] = useState<DictDataDto | null>(null);

  const typesQuery = useQuery({
    queryKey: ['dict', 'types', typePage, typePageSize, typeKeyword],
    queryFn: () =>
      dictApi.pageTypes({
        page: typePage,
        pageSize: typePageSize,
        keyword: typeKeyword.trim() || undefined,
      }),
  });

  const itemsQuery = useQuery({
    queryKey: [
      'dict',
      'items',
      selectedType?.id,
      itemPage,
      itemPageSize,
      itemKeyword,
    ],
    queryFn: () =>
      dictApi.pageItems(selectedType!.id, {
        page: itemPage,
        pageSize: itemPageSize,
        keyword: itemKeyword.trim() || undefined,
      }),
    enabled: Boolean(selectedType?.id),
  });

  const saveTypeMutation = useMutation({
    mutationFn: async (payload: DictTypeSaveRequest) => {
      if (editingType) {
        return dictApi.updateType(editingType.id, payload);
      }
      return dictApi.createType(payload);
    },
    onSuccess: async (saved) => {
      toast.success(editingType ? '字典类型更新成功' : '字典类型创建成功');
      setTypeModalOpen(false);
      if (editingType && selectedType?.id === editingType.id) {
        setSelectedType(saved);
      }
      setEditingType(null);
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
    },
  });

  const deleteTypeMutation = useMutation({
    mutationFn: (id: string) => dictApi.removeType(id),
    onSuccess: async (_data, deletedId) => {
      toast.success('字典类型删除成功');
      if (selectedType?.id === deletedId) {
        setSelectedType(null);
      }
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
    },
  });

  const saveItemMutation = useMutation({
    mutationFn: async (payload: DictDataSaveRequest) => {
      if (editingItem) {
        return dictApi.updateItem(editingItem.id, payload);
      }
      return dictApi.createItem(payload);
    },
    onSuccess: async () => {
      toast.success(editingItem ? '字典项更新成功' : '字典项创建成功');
      setItemModalOpen(false);
      setEditingItem(null);
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
    },
  });

  const deleteItemMutation = useMutation({
    mutationFn: (id: string) => dictApi.removeItem(id),
    onSuccess: async () => {
      toast.success('字典项删除成功');
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
    },
  });

  const openCreateTypeModal = () => {
    setEditingType(null);
    setTypeErrors({});
    setTypeForm(DEFAULT_TYPE_FORM);
    setTypeModalOpen(true);
  };

  const openEditTypeModal = (record: DictTypeDto) => {
    setEditingType(record);
    setTypeErrors({});
    setTypeForm({
      name: record.name,
      code: record.code,
      status: record.status === 1,
      remark: record.remark ?? '',
    });
    setTypeModalOpen(true);
  };

  const handleTypeSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    const errors: DictTypeFormErrors = {};
    if (!typeForm.name.trim()) {
      errors.name = '请输入字典名称';
    }
    if (!typeForm.code.trim()) {
      errors.code = '请输入字典编码';
    }
    if (Object.keys(errors).length > 0) {
      setTypeErrors(errors);
      return;
    }

    const payload: DictTypeSaveRequest = {
      name: typeForm.name.trim(),
      code: typeForm.code.trim(),
      status: typeForm.status ? 1 : 0,
      remark: typeForm.remark.trim() || null,
    };
    try {
      await saveTypeMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const openCreateItemModal = () => {
    if (!selectedType) return;
    setEditingItem(null);
    setItemErrors({});
    setItemForm(DEFAULT_ITEM_FORM);
    setItemModalOpen(true);
  };

  const openEditItemModal = (record: DictDataDto) => {
    setEditingItem(record);
    setItemErrors({});
    setItemForm({
      label: record.label,
      value: record.value,
      color: record.color ?? '',
      sort: record.sort ?? 0,
      status: record.status === 1,
      remark: record.remark ?? '',
    });
    setItemModalOpen(true);
  };

  const handleItemSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!selectedType) return;
    const errors: DictDataFormErrors = {};
    if (!itemForm.label.trim()) {
      errors.label = '请输入标签名称';
    }
    if (!itemForm.value.trim()) {
      errors.value = '请输入字典键值';
    }
    if (Object.keys(errors).length > 0) {
      setItemErrors(errors);
      return;
    }

    const payload: DictDataSaveRequest = {
      dictTypeId: selectedType.id,
      label: itemForm.label.trim(),
      value: itemForm.value.trim(),
      color: itemForm.color.trim() || null,
      sort: Number.isFinite(itemForm.sort) ? itemForm.sort : 0,
      status: itemForm.status ? 1 : 0,
      remark: itemForm.remark.trim() || null,
    };
    try {
      await saveItemMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const typeColumns: ColumnDef<DictTypeDto>[] = [
    {
      accessorKey: 'name',
      header: '字典名称',
      cell: ({ row }) => {
        const record = row.original;
        const active = selectedType?.id === record.id;
        return (
          <button
            type="button"
            onClick={() => {
              setSelectedType(record);
              setItemKeyword('');
              setItemPage(1);
            }}
            className={cn(
              'flex w-full flex-col items-start rounded-md px-2 py-1 text-left transition-colors cursor-pointer',
              active
                ? 'bg-primary/10 text-primary ring-1 ring-primary/30'
                : 'hover:bg-muted/60',
            )}
          >
            <span className={cn('text-sm', active ? 'font-semibold' : 'font-medium')}>
              {record.name}
            </span>
            <span className="font-mono text-xs text-muted-foreground">
              {record.code}
            </span>
          </button>
        );
      },
    },
    {
      accessorKey: 'status',
      header: '状态',
      size: 76,
      cell: ({ row }) =>
        row.original.status === 1 ? (
          <Badge variant="success">启用</Badge>
        ) : (
          <Badge variant="destructive">禁用</Badge>
        ),
    },
    {
      id: 'actions',
      header: '操作',
      enableHiding: false,
      size: 130,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex items-center gap-1">
            <Auth code="system:dict:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditTypeModal(record)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:dict:delete">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => setDeleteTypeTarget(record)}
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

  const itemColumns: ColumnDef<DictDataDto>[] = [
    {
      accessorKey: 'label',
      header: '标签',
      size: 140,
      cell: ({ row }) => (
        <Badge variant={getSemanticVariant(row.original.color)}>
          {row.original.label}
        </Badge>
      ),
    },
    {
      accessorKey: 'value',
      header: '键值',
      size: 120,
      cell: ({ row }) => (
        <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
          {row.original.value}
        </code>
      ),
    },
    {
      accessorKey: 'color',
      header: '颜色',
      size: 110,
      cell: ({ row }) =>
        row.original.color ? (
          <Badge variant={getSemanticVariant(row.original.color)}>
            {row.original.color}
          </Badge>
        ) : (
          <span className="text-muted-foreground">-</span>
        ),
    },
    {
      accessorKey: 'sort',
      header: '排序',
      size: 75,
      cell: ({ row }) => <span className="tabular-nums">{row.original.sort}</span>,
    },
    {
      accessorKey: 'status',
      header: '状态',
      size: 80,
      cell: ({ row }) =>
        row.original.status === 1 ? (
          <Badge variant="success">启用</Badge>
        ) : (
          <Badge variant="destructive">禁用</Badge>
        ),
    },
    {
      accessorKey: 'remark',
      header: '备注',
      cell: ({ row }) => (
        <span className="text-muted-foreground">{row.original.remark || '-'}</span>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      enableHiding: false,
      size: 140,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex items-center gap-1">
            <Auth code="system:dict:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditItemModal(record)}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:dict:delete">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => setDeleteItemTarget(record)}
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
        title="数据字典"
        subtitle="管理字典分类与枚举选项，支持标签语义色实时预览"
      />

      <div className="grid grid-cols-1 gap-4 lg:grid-cols-12">
        <Card className="lg:col-span-5">
          <CardHeader className="border-b border-border/60 pb-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <CardTitle className="flex items-center gap-2 text-base">
                <BookOpen className="h-4 w-4 text-primary" />
                <span>字典类型</span>
              </CardTitle>
              <Auth code="system:dict:create">
                <Button size="sm" onClick={openCreateTypeModal}>
                  <Plus className="h-3.5 w-3.5" />
                  新增类型
                </Button>
              </Auth>
            </div>
          </CardHeader>
          <CardContent className="pt-4">
            <DataTable<DictTypeDto>
              data={typesQuery.data?.items ?? []}
              columns={typeColumns}
              loading={typesQuery.isLoading || typesQuery.isFetching}
              page={typePage}
              pageSize={typePageSize}
              total={typesQuery.data?.total ?? 0}
              enableColumnVisibility={false}
              onPageChange={(nextPage, nextSize) => {
                setTypePage(nextPage);
                setTypePageSize(nextSize);
              }}
              searchSlot={
                <div className="relative w-full sm:w-52">
                  <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
                  <Input
                    value={typeKeyword}
                    onChange={(e) => {
                      setTypeKeyword(e.target.value);
                      setTypePage(1);
                    }}
                    placeholder="搜索字典类型"
                    className="h-8 pr-7 pl-8 text-xs"
                  />
                  {typeKeyword ? (
                    <button
                      type="button"
                      aria-label="清空字典类型搜索"
                      onClick={() => {
                        setTypeKeyword('');
                        setTypePage(1);
                      }}
                      className="absolute top-1/2 right-2 -translate-y-1/2 rounded p-0.5 text-muted-foreground hover:bg-muted cursor-pointer"
                    >
                      <X className="h-3 w-3" />
                    </button>
                  ) : null}
                </div>
              }
            />
          </CardContent>
        </Card>

        <Card className="lg:col-span-7">
          <CardHeader className="border-b border-border/60 pb-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <CardTitle className="flex flex-wrap items-center gap-2 text-base">
                <span>
                  {selectedType ? `字典数据：${selectedType.name}` : '字典数据'}
                </span>
                {selectedType ? (
                  <Badge variant="info">{selectedType.code}</Badge>
                ) : null}
              </CardTitle>
              {selectedType ? (
                <Auth code="system:dict:create">
                  <Button size="sm" onClick={openCreateItemModal}>
                    <Plus className="h-3.5 w-3.5" />
                    新增字典项
                  </Button>
                </Auth>
              ) : null}
            </div>
          </CardHeader>
          <CardContent className="pt-4">
            {selectedType ? (
              <DataTable<DictDataDto>
                data={itemsQuery.data?.items ?? []}
                columns={itemColumns}
                loading={itemsQuery.isLoading || itemsQuery.isFetching}
                page={itemPage}
                pageSize={itemPageSize}
                total={itemsQuery.data?.total ?? 0}
                enableColumnVisibility={false}
                onPageChange={(nextPage, nextSize) => {
                  setItemPage(nextPage);
                  setItemPageSize(nextSize);
                }}
                searchSlot={
                  <div className="relative w-full sm:w-56">
                    <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      value={itemKeyword}
                      onChange={(e) => {
                        setItemKeyword(e.target.value);
                        setItemPage(1);
                      }}
                      placeholder="搜索标签或键值"
                      className="h-8 pr-7 pl-8 text-xs"
                    />
                    {itemKeyword ? (
                      <button
                        type="button"
                        aria-label="清空字典项搜索"
                        onClick={() => {
                          setItemKeyword('');
                          setItemPage(1);
                        }}
                        className="absolute top-1/2 right-2 -translate-y-1/2 rounded p-0.5 text-muted-foreground hover:bg-muted cursor-pointer"
                      >
                        <X className="h-3 w-3" />
                      </button>
                    ) : null}
                  </div>
                }
              />
            ) : (
              <div className="flex h-64 flex-col items-center justify-center rounded-xl border border-dashed border-border bg-muted/20 text-sm text-muted-foreground">
                请在左侧选择一个字典类型查看字典数据
              </div>
            )}
          </CardContent>
        </Card>
      </div>

      <Dialog
        open={typeModalOpen}
        onOpenChange={(open) => {
          if (!open) {
            setTypeModalOpen(false);
            setEditingType(null);
            setTypeErrors({});
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>
              {editingType ? '编辑字典类型' : '新增字典类型'}
            </DialogTitle>
            <DialogDescription>
              维护业务字典分类标识及启用状态
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleTypeSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="dict-type-name">字典名称</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <Input
                id="dict-type-name"
                placeholder="例如：订单状态"
                maxLength={64}
                value={typeForm.name}
                onChange={(e) => {
                  setTypeForm((prev) => ({ ...prev, name: e.target.value }));
                  if (typeErrors.name) {
                    setTypeErrors((prev) => ({ ...prev, name: undefined }));
                  }
                }}
              />
              {typeErrors.name ? (
                <p className="text-xs text-destructive">{typeErrors.name}</p>
              ) : null}
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="dict-type-code">字典编码</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <Input
                id="dict-type-code"
                placeholder="例如：order_status"
                maxLength={64}
                value={typeForm.code}
                onChange={(e) => {
                  setTypeForm((prev) => ({ ...prev, code: e.target.value }));
                  if (typeErrors.code) {
                    setTypeErrors((prev) => ({ ...prev, code: undefined }));
                  }
                }}
              />
              {typeErrors.code ? (
                <p className="text-xs text-destructive">{typeErrors.code}</p>
              ) : null}
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="dict-type-status">状态</Label>
              <div className="flex h-9 items-center gap-2.5">
                <Switch
                  id="dict-type-status"
                  checked={typeForm.status}
                  onCheckedChange={(checked) =>
                    setTypeForm((prev) => ({ ...prev, status: checked }))
                  }
                />
                <span className="text-sm text-muted-foreground">
                  {typeForm.status ? '启用' : '禁用'}
                </span>
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="dict-type-remark">备注</Label>
              <Textarea
                id="dict-type-remark"
                rows={3}
                placeholder="可选备注说明"
                maxLength={256}
                value={typeForm.remark}
                onChange={(e) =>
                  setTypeForm((prev) => ({ ...prev, remark: e.target.value }))
                }
              />
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setTypeModalOpen(false);
                  setEditingType(null);
                  setTypeErrors({});
                }}
              >
                取消
              </Button>
              <Button type="submit" disabled={saveTypeMutation.isPending}>
                {saveTypeMutation.isPending ? (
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

      <Dialog
        open={itemModalOpen}
        onOpenChange={(open) => {
          if (!open) {
            setItemModalOpen(false);
            setEditingItem(null);
            setItemErrors({});
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>
              {editingItem ? '编辑字典项' : '新增字典项'}
            </DialogTitle>
            <DialogDescription>
              配置字典选项展示标签、键值与语义徽章样式
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleItemSubmit} className="space-y-4">
            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="dict-item-label">标签名称</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <Input
                id="dict-item-label"
                placeholder="例如：已审核"
                maxLength={64}
                value={itemForm.label}
                onChange={(e) => {
                  setItemForm((prev) => ({ ...prev, label: e.target.value }));
                  if (itemErrors.label) {
                    setItemErrors((prev) => ({ ...prev, label: undefined }));
                  }
                }}
              />
              {itemErrors.label ? (
                <p className="text-xs text-destructive">{itemErrors.label}</p>
              ) : null}
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="dict-item-value">字典键值</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <Input
                id="dict-item-value"
                placeholder="例如：approved"
                maxLength={64}
                value={itemForm.value}
                onChange={(e) => {
                  setItemForm((prev) => ({ ...prev, value: e.target.value }));
                  if (itemErrors.value) {
                    setItemErrors((prev) => ({ ...prev, value: undefined }));
                  }
                }}
              />
              {itemErrors.value ? (
                <p className="text-xs text-destructive">{itemErrors.value}</p>
              ) : null}
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center justify-between">
                <Label htmlFor="dict-item-color">标签颜色</Label>
                <div className="flex items-center gap-1.5 text-xs text-muted-foreground">
                  <span>预览:</span>
                  <Badge variant={getSemanticVariant(itemForm.color)}>
                    {itemForm.label.trim() || '标签预览'}
                  </Badge>
                </div>
              </div>
              <SimpleSelect
                id="dict-item-color"
                allowClear
                clearLabel="默认无颜色"
                placeholder="选择标签展示颜色"
                value={itemForm.color || '__UNSELECTED__'}
                options={TAG_COLOR_OPTIONS.map((opt) => ({
                  value: opt.value,
                  label: (
                    <span className="inline-flex items-center gap-2">
                      <Badge variant={getSemanticVariant(opt.value)}>
                        {opt.label}
                      </Badge>
                    </span>
                  ),
                }))}
                onValueChange={(val) =>
                  setItemForm((prev) => ({ ...prev, color: val }))
                }
              />
            </div>

            <div className="grid grid-cols-2 gap-4">
              <div className="space-y-1.5">
                <Label htmlFor="dict-item-sort">排序</Label>
                <Input
                  id="dict-item-sort"
                  type="number"
                  min={0}
                  max={9999}
                  value={itemForm.sort}
                  onChange={(e) =>
                    setItemForm((prev) => ({
                      ...prev,
                      sort: Number(e.target.value || 0),
                    }))
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="dict-item-status">状态</Label>
                <div className="flex h-9 items-center gap-2.5">
                  <Switch
                    id="dict-item-status"
                    checked={itemForm.status}
                    onCheckedChange={(checked) =>
                      setItemForm((prev) => ({ ...prev, status: checked }))
                    }
                  />
                  <span className="text-sm text-muted-foreground">
                    {itemForm.status ? '启用' : '禁用'}
                  </span>
                </div>
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="dict-item-remark">备注</Label>
              <Textarea
                id="dict-item-remark"
                rows={2}
                placeholder="可选备注说明"
                maxLength={256}
                value={itemForm.remark}
                onChange={(e) =>
                  setItemForm((prev) => ({ ...prev, remark: e.target.value }))
                }
              />
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setItemModalOpen(false);
                  setEditingItem(null);
                  setItemErrors({});
                }}
              >
                取消
              </Button>
              <Button type="submit" disabled={saveItemMutation.isPending}>
                {saveItemMutation.isPending ? (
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
        open={Boolean(deleteTypeTarget)}
        onOpenChange={(open) => !open && setDeleteTypeTarget(null)}
        title={
          deleteTypeTarget
            ? `确认删除字典类型“${deleteTypeTarget.name}”吗？`
            : '确认删除字典类型'
        }
        description="删除字典类型后，其关联字典项配置也将失效。"
        confirmText="确认删除"
        variant="destructive"
        loading={deleteTypeMutation.isPending}
        onConfirm={async () => {
          if (deleteTypeTarget) {
            await deleteTypeMutation.mutateAsync(deleteTypeTarget.id);
          }
        }}
      />

      <ConfirmDialog
        open={Boolean(deleteItemTarget)}
        onOpenChange={(open) => !open && setDeleteItemTarget(null)}
        title={
          deleteItemTarget
            ? `确认删除字典项“${deleteItemTarget.label}”吗？`
            : '确认删除字典项'
        }
        description="删除后使用该键值的表单或列表展示将回退为原始键值。"
        confirmText="确认删除"
        variant="destructive"
        loading={deleteItemMutation.isPending}
        onConfirm={async () => {
          if (deleteItemTarget) {
            await deleteItemMutation.mutateAsync(deleteItemTarget.id);
          }
        }}
      />
    </div>
  );
}
