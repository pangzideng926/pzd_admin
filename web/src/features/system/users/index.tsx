import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Building2,
  ChevronDown,
  Edit,
  KeyRound,
  LogOut,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { http, orgApi, postApi, roleApi, userApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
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
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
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
import {
  TreeSelect,
  TreeView,
  type TreeNodeData,
} from '@/components/ui/tree-view';
import { cn } from '@/lib/utils';
import type {
  OrgTreeNode,
  PageQuery,
  UserDto,
  UserSaveRequest,
} from '@/shared/api/types';

interface UserQueryParams extends PageQuery {
  status?: number;
}

interface UserFormState {
  orgId: string | null;
  account: string;
  password: string;
  name: string;
  phone: string;
  email: string;
  status: number;
  roleIds: string[];
  postIds: string[];
  warehouseIds: string[];
}

type UserFormErrors = Partial<Record<keyof UserFormState, string>>;

interface ResetPasswordState {
  password: string;
  confirmPassword: string;
}

type ResetPasswordErrors = Partial<Record<keyof ResetPasswordState, string>>;

type ForceLogoutClientOption = 'all' | 'web' | 'app';

interface MultiSelectOption {
  label: string;
  value: string;
}

interface MultiSelectFieldProps {
  id?: string;
  options: readonly MultiSelectOption[];
  value: readonly string[];
  onChange: (next: string[]) => void;
  placeholder: string;
  loading?: boolean;
}

function MultiSelectField({
  id,
  options,
  value,
  onChange,
  placeholder,
  loading = false,
}: MultiSelectFieldProps) {
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState('');

  const selectedSet = useMemo(() => new Set(value), [value]);
  const optionMap = useMemo(() => {
    const map = new Map<string, MultiSelectOption>();
    for (const opt of options) {
      map.set(opt.value, opt);
    }
    return map;
  }, [options]);

  const filteredOptions = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return options;
    return options.filter((opt) => opt.label.toLowerCase().includes(q));
  }, [options, search]);

  const toggleValue = (val: string) => {
    if (selectedSet.has(val)) {
      onChange(value.filter((item) => item !== val));
    } else {
      onChange([...value, val]);
    }
  };

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          id={id}
          type="button"
          className={cn(
            'flex min-h-9 w-full items-center justify-between gap-2 rounded-md border border-input bg-background px-3 py-1.5 text-sm shadow-xs transition-colors hover:bg-muted/30 focus-visible:border-ring focus-visible:ring-2 focus-visible:ring-ring/25 focus-visible:outline-none cursor-pointer',
          )}
        >
          <span className="flex flex-1 flex-wrap items-center gap-1.5 text-left">
            {value.length === 0 ? (
              <span className="text-muted-foreground">
                {loading ? '加载中...' : placeholder}
              </span>
            ) : (
              value.map((val) => {
                const label = optionMap.get(val)?.label ?? val;
                return (
                  <Badge
                    key={val}
                    variant="secondary"
                    className="gap-1 pr-1 font-normal"
                  >
                    <span>{label}</span>
                    <span
                      role="button"
                      aria-label={`移除 ${label}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        onChange(value.filter((item) => item !== val));
                      }}
                      className="rounded-sm p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground"
                    >
                      <X className="h-3 w-3" />
                    </span>
                  </Badge>
                );
              })
            )}
          </span>
          <ChevronDown className="h-4 w-4 shrink-0 text-muted-foreground" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-72 p-2.5">
        <div className="space-y-2">
          <div className="relative">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="筛选选项..."
              className="h-8 pl-8 text-xs"
            />
          </div>
          <div className="max-h-52 space-y-0.5 overflow-y-auto">
            {loading ? (
              <div className="py-4 text-center text-xs text-muted-foreground">
                加载中...
              </div>
            ) : filteredOptions.length === 0 ? (
              <div className="py-4 text-center text-xs text-muted-foreground">
                暂无可选项
              </div>
            ) : (
              filteredOptions.map((opt) => {
                const checked = selectedSet.has(opt.value);
                return (
                  <label
                    key={opt.value}
                    className="flex cursor-pointer items-center gap-2 rounded-md px-2 py-1.5 text-sm hover:bg-muted/70"
                  >
                    <Checkbox
                      checked={checked}
                      onCheckedChange={() => toggleValue(opt.value)}
                    />
                    <span className="flex-1 truncate">{opt.label}</span>
                  </label>
                );
              })
            )}
          </div>
        </div>
      </PopoverContent>
    </Popover>
  );
}

function toOrgTreeNodes(nodes: readonly OrgTreeNode[]): TreeNodeData[] {
  return nodes.map((node) => ({
    key: node.id,
    label: node.name,
    searchText: `${node.name} ${node.code}`,
    children:
      node.children && node.children.length > 0
        ? toOrgTreeNodes(node.children)
        : undefined,
  }));
}

function createInitialUserFormState(
  editingUser: UserDto | null,
  detail: UserDto | undefined,
  defaultOrgId?: string,
): UserFormState {
  const source = detail ?? editingUser;
  if (source) {
    return {
      orgId: source.orgId ?? null,
      account: source.account,
      password: '',
      name: source.name,
      phone: source.phone ?? '',
      email: source.email ?? '',
      status: source.status,
      roleIds: source.roleIds ?? [],
      postIds: source.postIds ?? [],
      warehouseIds: source.warehouseIds ?? [],
    };
  }
  return {
    orgId: defaultOrgId ?? null,
    account: '',
    password: '',
    name: '',
    phone: '',
    email: '',
    status: 1,
    roleIds: [],
    postIds: [],
    warehouseIds: [],
  };
}

interface UserFormSheetContentProps {
  editingUser: UserDto | null;
  detail: UserDto | undefined;
  detailLoading: boolean;
  defaultOrgId?: string;
  orgSelectNodes: readonly TreeNodeData[];
  roleOptions: readonly MultiSelectOption[];
  postOptions: readonly MultiSelectOption[];
  warehouseOptions: readonly MultiSelectOption[];
  rolesLoading: boolean;
  postsLoading: boolean;
  warehousesLoading: boolean;
  isSubmitting: boolean;
  onCancel: () => void;
  onSubmit: (values: UserFormState) => void;
}

function UserFormSheetContent({
  editingUser,
  detail,
  detailLoading,
  defaultOrgId,
  orgSelectNodes,
  roleOptions,
  postOptions,
  warehouseOptions,
  rolesLoading,
  postsLoading,
  warehousesLoading,
  isSubmitting,
  onCancel,
  onSubmit,
}: UserFormSheetContentProps) {
  const [formState, setFormState] = useState<UserFormState>(() =>
    createInitialUserFormState(editingUser, detail, defaultOrgId),
  );
  const [errors, setErrors] = useState<UserFormErrors>({});

  const validate = (): boolean => {
    const nextErrors: UserFormErrors = {};
    if (!formState.account.trim()) {
      nextErrors.account = '请输入账号';
    }
    if (!editingUser) {
      if (!formState.password.trim()) {
        nextErrors.password = '请输入密码（不能为空白字符）';
      } else if (formState.password.length < 6) {
        nextErrors.password = '密码长度至少 6 位';
      }
    }
    if (!formState.name.trim()) {
      nextErrors.name = '请输入姓名';
    }
    if (
      formState.email.trim() &&
      !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(formState.email.trim())
    ) {
      nextErrors.email = '请输入正确的邮箱格式';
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
    <form onSubmit={handleSubmit} className="flex min-h-0 flex-1 flex-col">
      <div className="min-h-0 flex-1 space-y-4 overflow-y-auto py-1 pr-1">
        {detailLoading ? (
          <div className="space-y-3 py-2">
            <Skeleton className="h-9 w-full" />
            <Skeleton className="h-9 w-full" />
            <Skeleton className="h-9 w-full" />
            <Skeleton className="h-9 w-full" />
          </div>
        ) : (
          <>
            <div className="space-y-1.5">
              <Label>所属机构</Label>
              <TreeSelect
                nodes={orgSelectNodes}
                value={formState.orgId}
                onChange={(val) =>
                  setFormState((prev) => ({ ...prev, orgId: val }))
                }
                placeholder="请选择所属机构"
                allowClear
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="user-account">
                账号 <span className="text-destructive">*</span>
              </Label>
              <Input
                id="user-account"
                placeholder="请输入登录账号"
                maxLength={32}
                disabled={Boolean(editingUser)}
                value={formState.account}
                onChange={(e) => {
                  setFormState((prev) => ({ ...prev, account: e.target.value }));
                  if (errors.account) {
                    setErrors((prev) => ({ ...prev, account: undefined }));
                  }
                }}
              />
              {errors.account ? (
                <p className="text-xs text-destructive">{errors.account}</p>
              ) : null}
            </div>

            {!editingUser ? (
              <div className="space-y-1.5">
                <Label htmlFor="user-password">
                  密码 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="user-password"
                  type="password"
                  maxLength={128}
                  placeholder="请输入初始密码（至少 6 位）"
                  value={formState.password}
                  onChange={(e) => {
                    setFormState((prev) => ({ ...prev, password: e.target.value }));
                    if (errors.password) {
                      setErrors((prev) => ({ ...prev, password: undefined }));
                    }
                  }}
                />
                {errors.password ? (
                  <p className="text-xs text-destructive">{errors.password}</p>
                ) : null}
              </div>
            ) : null}

            <div className="space-y-1.5">
              <Label htmlFor="user-name">
                姓名 <span className="text-destructive">*</span>
              </Label>
              <Input
                id="user-name"
                placeholder="请输入用户姓名"
                maxLength={32}
                value={formState.name}
                onChange={(e) => {
                  setFormState((prev) => ({ ...prev, name: e.target.value }));
                  if (errors.name) {
                    setErrors((prev) => ({ ...prev, name: undefined }));
                  }
                }}
              />
              {errors.name ? (
                <p className="text-xs text-destructive">{errors.name}</p>
              ) : null}
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="user-phone">手机号</Label>
                <Input
                  id="user-phone"
                  placeholder="请输入手机号"
                  maxLength={20}
                  value={formState.phone}
                  onChange={(e) =>
                    setFormState((prev) => ({ ...prev, phone: e.target.value }))
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="user-email">邮箱</Label>
                <Input
                  id="user-email"
                  type="email"
                  placeholder="请输入邮箱"
                  maxLength={64}
                  value={formState.email}
                  onChange={(e) => {
                    setFormState((prev) => ({ ...prev, email: e.target.value }));
                    if (errors.email) {
                      setErrors((prev) => ({ ...prev, email: undefined }));
                    }
                  }}
                />
                {errors.email ? (
                  <p className="text-xs text-destructive">{errors.email}</p>
                ) : null}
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
                  <RadioGroupItem id="user-status-1" value="1" />
                  <Label htmlFor="user-status-1" className="cursor-pointer font-normal">
                    正常
                  </Label>
                </div>
                <div className="flex items-center gap-2">
                  <RadioGroupItem id="user-status-0" value="0" />
                  <Label htmlFor="user-status-0" className="cursor-pointer font-normal">
                    停用
                  </Label>
                </div>
              </RadioGroup>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="user-roles">角色</Label>
              <MultiSelectField
                id="user-roles"
                options={roleOptions}
                value={formState.roleIds}
                onChange={(roleIds) =>
                  setFormState((prev) => ({ ...prev, roleIds }))
                }
                placeholder="请选择角色"
                loading={rolesLoading}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="user-posts">岗位</Label>
              <MultiSelectField
                id="user-posts"
                options={postOptions}
                value={formState.postIds}
                onChange={(postIds) =>
                  setFormState((prev) => ({ ...prev, postIds }))
                }
                placeholder="请选择岗位"
                loading={postsLoading}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="user-warehouses">负责仓库</Label>
              <MultiSelectField
                id="user-warehouses"
                options={warehouseOptions}
                value={formState.warehouseIds}
                onChange={(warehouseIds) =>
                  setFormState((prev) => ({ ...prev, warehouseIds }))
                }
                placeholder="请选择负责仓库（未分配默认无仓库权限）"
                loading={warehousesLoading}
              />
            </div>
          </>
        )}
      </div>

      <SheetFooter className="border-t border-border pt-4">
        <Button
          type="button"
          variant="outline"
          onClick={onCancel}
          disabled={isSubmitting}
        >
          取消
        </Button>
        <Button type="submit" disabled={isSubmitting || detailLoading}>
          {isSubmitting ? '保存中...' : '保存'}
        </Button>
      </SheetFooter>
    </form>
  );
}

interface ResetPasswordDialogProps {
  user: UserDto | null;
  isSubmitting: boolean;
  onClose: () => void;
  onSubmit: (id: string, password: string) => void;
}

function ResetPasswordDialog({
  user,
  isSubmitting,
  onClose,
  onSubmit,
}: ResetPasswordDialogProps) {
  const [formState, setFormState] = useState<ResetPasswordState>({
    password: '',
    confirmPassword: '',
  });
  const [errors, setErrors] = useState<ResetPasswordErrors>({});

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (!user) return;
    const nextErrors: ResetPasswordErrors = {};
    if (!formState.password.trim()) {
      nextErrors.password = '请输入新密码（不能为空白字符）';
    } else if (formState.password.length < 6) {
      nextErrors.password = '密码长度至少 6 位';
    }
    if (!formState.confirmPassword) {
      nextErrors.confirmPassword = '请再次输入新密码';
    } else if (formState.password !== formState.confirmPassword) {
      nextErrors.confirmPassword = '两次输入的密码不一致';
    }
    setErrors(nextErrors);
    if (Object.keys(nextErrors).length > 0) {
      return;
    }
    onSubmit(user.id, formState.password);
  };

  return (
    <Dialog open={Boolean(user)} onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>
            {user ? `重置密码 - ${user.name}` : '重置密码'}
          </DialogTitle>
          <DialogDescription>
            为该用户设置新的登录密码，长度至少 6 位。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-1.5">
            <Label htmlFor="reset-password">
              新密码 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="reset-password"
              type="password"
              maxLength={128}
              placeholder="请输入新密码（至少 6 位）"
              value={formState.password}
              onChange={(e) => {
                setFormState((prev) => ({ ...prev, password: e.target.value }));
                if (errors.password) {
                  setErrors((prev) => ({ ...prev, password: undefined }));
                }
              }}
            />
            {errors.password ? (
              <p className="text-xs text-destructive">{errors.password}</p>
            ) : null}
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="reset-password-confirm">
              确认新密码 <span className="text-destructive">*</span>
            </Label>
            <Input
              id="reset-password-confirm"
              type="password"
              maxLength={128}
              placeholder="请再次输入新密码"
              value={formState.confirmPassword}
              onChange={(e) => {
                setFormState((prev) => ({
                  ...prev,
                  confirmPassword: e.target.value,
                }));
                if (errors.confirmPassword) {
                  setErrors((prev) => ({ ...prev, confirmPassword: undefined }));
                }
              }}
            />
            {errors.confirmPassword ? (
              <p className="text-xs text-destructive">{errors.confirmPassword}</p>
            ) : null}
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={onClose}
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

export default function UsersPage() {
  const queryClient = useQueryClient();

  const [selectedOrgId, setSelectedOrgId] = useState<string | undefined>(undefined);
  const [keywordInput, setKeywordInput] = useState('');
  const [statusInput, setStatusInput] = useState('');
  const [queryParams, setQueryParams] = useState<UserQueryParams>({
    page: 1,
    pageSize: 10,
  });

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingUser, setEditingUser] = useState<UserDto | null>(null);
  const [sheetSeed, setSheetSeed] = useState(0);

  const [resetPwdUser, setResetPwdUser] = useState<UserDto | null>(null);
  const [forceLogoutUser, setForceLogoutUser] = useState<UserDto | null>(null);
  const [forceLogoutClient, setForceLogoutClient] =
    useState<ForceLogoutClientOption>('all');

  const orgTreeQuery = useQuery({
    queryKey: ['orgs', 'tree'],
    queryFn: () => orgApi.tree(),
  });

  const orgTreeNodes = useMemo(
    () => toOrgTreeNodes(orgTreeQuery.data ?? []),
    [orgTreeQuery.data],
  );

  const usersQuery = useQuery({
    queryKey: ['users', 'page', { ...queryParams, orgId: selectedOrgId }],
    queryFn: () =>
      userApi.page({
        ...queryParams,
        orgId: selectedOrgId,
      }),
  });

  const userDetailQuery = useQuery({
    queryKey: ['users', 'detail', editingUser?.id],
    queryFn: () => userApi.get(editingUser!.id),
    enabled: drawerOpen && Boolean(editingUser?.id),
  });

  const rolesQuery = useQuery({
    queryKey: ['roles', 'all'],
    queryFn: () => roleApi.list(),
    enabled: drawerOpen,
  });

  const postsQuery = useQuery({
    queryKey: ['posts', 'all'],
    queryFn: () => postApi.list(),
    enabled: drawerOpen,
  });

  const warehousesQuery = useQuery({
    queryKey: ['users', 'warehouses'],
    queryFn: async () => {
      const resp = await http.post<{
        items?: Array<{ value: unknown; label: string }>;
      }>('/lc/options', {
        source: {
          type: 'page',
          pageCode: 'md_warehouse',
          valueField: 'id',
          labelField: 'name',
          params: { scope: 'all' },
        },
        page: 1,
        pageSize: 200,
      });
      return resp?.items ?? [];
    },
    enabled: drawerOpen,
  });

  const roleOptions = useMemo<MultiSelectOption[]>(
    () => (rolesQuery.data ?? []).map((r) => ({ label: r.name, value: r.id })),
    [rolesQuery.data],
  );

  const postOptions = useMemo<MultiSelectOption[]>(
    () => (postsQuery.data ?? []).map((p) => ({ label: p.name, value: p.id })),
    [postsQuery.data],
  );

  const warehouseOptions = useMemo<MultiSelectOption[]>(
    () =>
      (warehousesQuery.data ?? []).map((w) => ({
        label: w.label,
        value: String(w.value),
      })),
    [warehousesQuery.data],
  );

  const saveMutation = useMutation({
    mutationFn: async (values: UserFormState) => {
      const payload: UserSaveRequest = {
        orgId: values.orgId || null,
        account: values.account.trim(),
        name: values.name.trim(),
        phone: values.phone.trim() || null,
        email: values.email.trim() || null,
        status: values.status,
        roleIds: values.roleIds,
        postIds: values.postIds,
        warehouseIds: values.warehouseIds,
      };
      if (!editingUser) {
        payload.password = values.password;
        return userApi.create(payload);
      }
      return userApi.update(editingUser.id, payload);
    },
    onSuccess: async () => {
      toast.success(editingUser ? '用户更新成功' : '用户创建成功');
      setDrawerOpen(false);
      setEditingUser(null);
      await queryClient.invalidateQueries({ queryKey: ['users'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => userApi.remove(id),
    onSuccess: async () => {
      toast.success('用户删除成功');
      await queryClient.invalidateQueries({ queryKey: ['users'] });
    },
  });

  const resetPwdMutation = useMutation({
    mutationFn: ({ id, password }: { id: string; password: string }) =>
      userApi.resetPassword(id, password),
    onSuccess: () => {
      toast.success('密码重置成功');
      setResetPwdUser(null);
    },
  });

  const forceLogoutMutation = useMutation({
    mutationFn: ({ id, client }: { id: string; client?: 'web' | 'app' }) =>
      http.post<void>(`/users/${id}/force-logout`, { client }),
    onSuccess: () => {
      toast.success('已强制下线');
      setForceLogoutUser(null);
      setForceLogoutClient('all');
    },
  });

  const openCreateDrawer = () => {
    setEditingUser(null);
    setSheetSeed((n) => n + 1);
    setDrawerOpen(true);
  };

  const openEditDrawer = (record: UserDto) => {
    setEditingUser(record);
    setSheetSeed((n) => n + 1);
    setDrawerOpen(true);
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

  const columns: ColumnDef<UserDto>[] = [
    {
      accessorKey: 'account',
      header: '账号',
      size: 130,
      cell: ({ row }) => (
        <span className="font-medium text-foreground">{row.original.account}</span>
      ),
    },
    {
      accessorKey: 'name',
      header: '姓名',
      size: 120,
    },
    {
      accessorKey: 'orgName',
      header: '所属机构',
      size: 140,
      cell: ({ row }) => (
        <span className="text-muted-foreground">{row.original.orgName || '-'}</span>
      ),
    },
    {
      accessorKey: 'warehouseNames',
      header: '负责仓库',
      size: 160,
      cell: ({ row }) => {
        const names = row.original.warehouseNames;
        return (
          <span className="truncate text-muted-foreground">
            {names && names.length > 0 ? names.join('、') : '-'}
          </span>
        );
      },
    },
    {
      accessorKey: 'phone',
      header: '手机号',
      size: 130,
      cell: ({ row }) => (
        <span className="tabular-nums text-muted-foreground">
          {row.original.phone || '-'}
        </span>
      ),
    },
    {
      accessorKey: 'email',
      header: '邮箱',
      cell: ({ row }) => (
        <span className="truncate text-muted-foreground">
          {row.original.email || '-'}
        </span>
      ),
    },
    {
      accessorKey: 'status',
      header: '状态',
      size: 90,
      cell: ({ row }) => (
        <DictTag dictCode="sys_common_status" value={row.original.status} />
      ),
    },
    {
      accessorKey: 'isTenantAdmin',
      header: '管理员',
      size: 100,
      cell: ({ row }) =>
        row.original.isTenantAdmin ? (
          <Badge variant="info">租户管理员</Badge>
        ) : (
          <span className="text-muted-foreground">-</span>
        ),
    },
    {
      accessorKey: 'createdAt',
      header: '创建时间',
      size: 170,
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
      size: 270,
      enableHiding: false,
      cell: ({ row }) => {
        const record = row.original;
        return (
          <div className="flex flex-nowrap items-center gap-1 whitespace-nowrap">
            <Auth code="system:user:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => openEditDrawer(record)}
              >
                <Edit className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:user:other">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => setResetPwdUser(record)}
              >
                <KeyRound className="h-3.5 w-3.5" />
                重置密码
              </Button>
            </Auth>
            <Auth code="system:user:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => {
                  setForceLogoutUser(record);
                  setForceLogoutClient('all');
                }}
              >
                <LogOut className="h-3.5 w-3.5" />
                强退
              </Button>
            </Auth>
            <Auth code="system:user:delete">
              <ConfirmDialog
                title="确认删除该用户？"
                description={`删除后用户「${record.name}」将无法登录`}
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

  const formKey = `${editingUser?.id ?? 'new'}-${sheetSeed}-${
    editingUser && userDetailQuery.data ? 'loaded' : 'init'
  }`;

  return (
    <div className="space-y-5">
      <PageHeader
        title="用户管理"
        subtitle="按组织机构筛选用户，配置角色、岗位与登录会话控制。"
        actions={
          <Auth code="system:user:create">
            <Button onClick={openCreateDrawer}>
              <Plus className="h-4 w-4" />
              新建用户
            </Button>
          </Auth>
        }
      />

      <div className="grid grid-cols-1 gap-4 md:grid-cols-[240px_minmax(0,1fr)]">
        <Card className="h-fit">
          <CardHeader className="flex flex-row items-center justify-between space-y-0 pb-3">
            <CardTitle className="flex items-center gap-2 text-sm font-semibold">
              <Building2 className="h-4 w-4 text-primary" />
              组织机构
            </CardTitle>
            {selectedOrgId ? (
              <Button
                type="button"
                variant="link"
                size="sm"
                className="h-auto px-1 py-0 text-xs"
                onClick={() => {
                  setSelectedOrgId(undefined);
                  setQueryParams((prev) => ({ ...prev, page: 1 }));
                }}
              >
                全部
              </Button>
            ) : null}
          </CardHeader>
          <CardContent>
            {orgTreeQuery.isLoading ? (
              <div className="space-y-2">
                <Skeleton className="h-8 w-full" />
                <Skeleton className="h-7 w-5/6" />
                <Skeleton className="h-7 w-4/6" />
              </div>
            ) : (
              <TreeView
                nodes={orgTreeNodes}
                selectedKey={selectedOrgId ?? null}
                searchable
                searchPlaceholder="搜索机构名称或编码"
                defaultExpandAll
                onSelect={(key) => {
                  const nextOrgId = selectedOrgId === key ? undefined : key;
                  setSelectedOrgId(nextOrgId);
                  setQueryParams((prev) => ({ ...prev, page: 1 }));
                }}
              />
            )}
          </CardContent>
        </Card>

        <DataTable<UserDto>
          data={usersQuery.data?.items ?? []}
          columns={columns}
          loading={usersQuery.isLoading || usersQuery.isFetching}
          page={queryParams.page ?? 1}
          pageSize={queryParams.pageSize ?? 10}
          total={usersQuery.data?.total ?? 0}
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
                  placeholder="账号 / 姓名 / 手机号"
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
              onClick={() => void usersQuery.refetch()}
              disabled={usersQuery.isFetching}
            >
              <RefreshCw
                className={`h-3.5 w-3.5 ${usersQuery.isFetching ? 'animate-spin' : ''}`}
              />
              刷新
            </Button>
          }
        />
      </div>

      <Sheet
        open={drawerOpen}
        onOpenChange={(open) => {
          setDrawerOpen(open);
          if (!open) {
            setEditingUser(null);
          }
        }}
      >
        <SheetContent className="flex flex-col sm:max-w-lg">
          <SheetHeader>
            <SheetTitle>{editingUser ? '编辑用户' : '新建用户'}</SheetTitle>
            <SheetDescription>
              {editingUser
                ? '更新用户所属机构、基本资料及关联角色岗位。'
                : '创建新用户账号并分配组织机构、角色与岗位。'}
            </SheetDescription>
          </SheetHeader>

          {drawerOpen ? (
            <UserFormSheetContent
              key={formKey}
              editingUser={editingUser}
              detail={userDetailQuery.data}
              detailLoading={Boolean(editingUser) && userDetailQuery.isLoading}
              defaultOrgId={selectedOrgId}
              orgSelectNodes={orgTreeNodes}
              roleOptions={roleOptions}
              postOptions={postOptions}
              warehouseOptions={warehouseOptions}
              rolesLoading={rolesQuery.isLoading}
              postsLoading={postsQuery.isLoading}
              warehousesLoading={warehousesQuery.isLoading}
              isSubmitting={saveMutation.isPending}
              onCancel={() => {
                setDrawerOpen(false);
                setEditingUser(null);
              }}
              onSubmit={(values) => saveMutation.mutate(values)}
            />
          ) : null}
        </SheetContent>
      </Sheet>

      {resetPwdUser ? (
        <ResetPasswordDialog
          key={resetPwdUser.id}
          user={resetPwdUser}
          isSubmitting={resetPwdMutation.isPending}
          onClose={() => setResetPwdUser(null)}
          onSubmit={(id, password) => resetPwdMutation.mutate({ id, password })}
        />
      ) : null}

      <Dialog
        open={Boolean(forceLogoutUser)}
        onOpenChange={(open) => {
          if (!open) {
            setForceLogoutUser(null);
            setForceLogoutClient('all');
          }
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>
              {forceLogoutUser ? `强制下线 - ${forceLogoutUser.name}` : '强制下线'}
            </DialogTitle>
            <DialogDescription>
              请选择需要强制下线的终端范围，目标会话将立即失效。
            </DialogDescription>
          </DialogHeader>

          <RadioGroup
            className="space-y-2.5 py-2"
            value={forceLogoutClient}
            onValueChange={(val) =>
              setForceLogoutClient(val as ForceLogoutClientOption)
            }
          >
            <div className="flex items-center gap-2.5">
              <RadioGroupItem id="force-logout-all" value="all" />
              <Label htmlFor="force-logout-all" className="cursor-pointer font-normal">
                全部终端
              </Label>
            </div>
            <div className="flex items-center gap-2.5">
              <RadioGroupItem id="force-logout-web" value="web" />
              <Label htmlFor="force-logout-web" className="cursor-pointer font-normal">
                仅 Web 端 (web)
              </Label>
            </div>
            <div className="flex items-center gap-2.5">
              <RadioGroupItem id="force-logout-app" value="app" />
              <Label htmlFor="force-logout-app" className="cursor-pointer font-normal">
                仅 App 端 (app)
              </Label>
            </div>
          </RadioGroup>

          <DialogFooter>
            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setForceLogoutUser(null);
                setForceLogoutClient('all');
              }}
              disabled={forceLogoutMutation.isPending}
            >
              取消
            </Button>
            <Button
              type="button"
              variant="destructive"
              disabled={forceLogoutMutation.isPending}
              onClick={() => {
                if (!forceLogoutUser) return;
                forceLogoutMutation.mutate({
                  id: forceLogoutUser.id,
                  client:
                    forceLogoutClient === 'all' ? undefined : forceLogoutClient,
                });
              }}
            >
              {forceLogoutMutation.isPending ? '处理中...' : '确认强退'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
