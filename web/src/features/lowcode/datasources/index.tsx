import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Database,
  Info,
  Loader2,
  Play,
  Plus,
  Search,
  ShieldAlert,
  Sparkles,
  Trash2,
  Pencil,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Textarea } from '@/components/ui/textarea';
import { suggestFieldCode } from '@/shared/lowcode';
import {
  lowcodeDatasourcesApi,
  type SaveSqlDatasourceRequest,
  type SqlDatasourceDto,
  type SqlDatasourceTestResult,
} from '../api';

const CODE_REGEX = /^[a-z][a-z0-9_]{0,29}$/;
const SYSTEM_PARAMS = new Set(['tenant_id', 'user_id', 'org_id', 'keyword']);

interface FormState {
  code: string;
  name: string;
  sqlText: string;
  params: string[];
  valueField: string;
  labelField: string;
  maxRows: number;
  description: string;
}

function createEmptyForm(): FormState {
  return {
    code: '',
    name: '',
    sqlText: 'SELECT id, name FROM sys_org WHERE tenant_id = @tenant_id AND is_deleted = 0',
    params: [],
    valueField: 'id',
    labelField: 'name',
    maxRows: 200,
    description: '',
  };
}

function dtoToForm(ds: SqlDatasourceDto): FormState {
  return {
    code: ds.code,
    name: ds.name,
    sqlText: ds.sqlText,
    params: [...(ds.params ?? [])],
    valueField: ds.valueField,
    labelField: ds.labelField,
    maxRows: ds.maxRows || 200,
    description: ds.description ?? '',
  };
}

function extractSqlCustomParams(sqlText: string): string[] {
  // 剔除单引号字面量后再提取 @param，避免字符串中的 @ 误识别
  const stripped = sqlText.replace(/'(?:''|[^'])*'/g, "''");
  const matches = stripped.matchAll(/@([a-zA-Z_][a-zA-Z0-9_]*)/g);
  const found = new Set<string>();
  for (const m of matches) {
    const name = m[1];
    if (!SYSTEM_PARAMS.has(name.toLowerCase())) {
      found.add(name);
    }
  }
  return Array.from(found);
}

function TestResultPreview({ result }: { result: SqlDatasourceTestResult | null }) {
  if (!result) return null;

  const displayCols =
    result.columns.length > 0
      ? result.columns
      : ['value', 'label'];

  return (
    <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-3">
      <div className="flex items-center justify-between">
        <span className="text-xs font-semibold text-foreground">试运行结果预览</span>
        <Badge variant="info" className="tabular-nums">
          共 {result.total} 条（展示 {result.items.length} 条）
        </Badge>
      </div>

      {result.items.length === 0 ? (
        <div className="py-6 text-center text-xs text-muted-foreground">
          查询执行成功，但未返回匹配数据行。
        </div>
      ) : (
        <div className="max-h-56 overflow-auto rounded border border-border bg-background">
          <Table aria-label="试运行结果表">
            <TableHeader>
              <TableRow>
                <TableHead className="text-xs">选项值 (value)</TableHead>
                <TableHead className="text-xs">显示标签 (label)</TableHead>
                {displayCols.map((col) => (
                  <TableHead key={col} className="font-mono text-xs">
                    {col}
                  </TableHead>
                ))}
              </TableRow>
            </TableHeader>
            <TableBody>
              {result.items.map((item, idx) => (
                <TableRow key={`${item.value}-${idx}`}>
                  <TableCell className="font-mono text-xs">{item.value}</TableCell>
                  <TableCell className="text-xs">{item.label}</TableCell>
                  {displayCols.map((col) => {
                    const rawVal = item.raw?.[col];
                    return (
                      <TableCell key={col} className="text-xs">
                        {rawVal !== undefined && rawVal !== null ? String(rawVal) : '-'}
                      </TableCell>
                    );
                  })}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </div>
  );
}

/**
 * 平台级 SQL 数据源管理页面
 */
export default function LowCodeDataSourcesPage() {
  const queryClient = useQueryClient();
  const { isSuperAdmin } = useAuth();

  const [keyword, setKeyword] = useState('');
  const [searchTerm, setSearchTerm] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 20;

  const [editorOpen, setEditorOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<SqlDatasourceDto | null>(null);
  const [form, setForm] = useState<FormState>(() => createEmptyForm());
  const [newParamName, setNewParamName] = useState('');
  const [formError, setFormError] = useState<string | null>(null);

  // 编辑器内临时试运行状态
  const [adhocKeyword, setAdhocKeyword] = useState('');
  const [adhocParamValues, setAdhocParamValues] = useState<Record<string, string>>({});
  const [adhocResult, setAdhocResult] = useState<SqlDatasourceTestResult | null>(null);

  // 已保存数据源独立试运行弹窗
  const [testTarget, setTestTarget] = useState<SqlDatasourceDto | null>(null);
  const [savedTestKeyword, setSavedTestKeyword] = useState('');
  const [savedTestParamValues, setSavedTestParamValues] = useState<Record<string, string>>({});
  const [savedTestResult, setSavedTestResult] = useState<SqlDatasourceTestResult | null>(null);

  const listQuery = useQuery({
    queryKey: ['lowcode-datasources', 'page', page, pageSize, searchTerm],
    queryFn: () =>
      lowcodeDatasourcesApi.page({
        page,
        pageSize,
        keyword: searchTerm || undefined,
      }),
  });

  const items = useMemo(() => listQuery.data?.items ?? [], [listQuery.data]);
  const total = listQuery.data?.total ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  const saveMutation = useMutation({
    mutationFn: async (payload: SaveSqlDatasourceRequest) => {
      if (editingItem) {
        return lowcodeDatasourcesApi.update(editingItem.id, payload);
      }
      return lowcodeDatasourcesApi.create(payload);
    },
    onSuccess: async () => {
      toast.success(editingItem ? 'SQL 数据源已更新' : 'SQL 数据源已创建');
      setEditorOpen(false);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-datasources'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => lowcodeDatasourcesApi.remove(id),
    onSuccess: async () => {
      toast.success('SQL 数据源已删除');
      await queryClient.invalidateQueries({ queryKey: ['lowcode-datasources'] });
    },
  });

  const testAdhocMutation = useMutation({
    mutationFn: () => {
      const paramValues: Record<string, unknown> = {};
      for (const p of form.params) {
        const val = adhocParamValues[p];
        if (val !== undefined && val !== '') {
          paramValues[p] = val;
        }
      }
      return lowcodeDatasourcesApi.testAdhoc({
        sqlText: form.sqlText,
        params: form.params,
        valueField: form.valueField,
        labelField: form.labelField,
        maxRows: form.maxRows,
        keyword: adhocKeyword || undefined,
        page: 1,
        pageSize: 20,
        paramValues,
      });
    },
    onSuccess: (res) => {
      setAdhocResult(res);
      toast.success(`试运行成功，返回 ${res.items.length} 条记录`);
    },
  });

  const testSavedMutation = useMutation({
    mutationFn: () => {
      if (!testTarget) {
        throw new Error('未选择数据源');
      }
      const params: Record<string, unknown> = {};
      for (const p of testTarget.params ?? []) {
        const val = savedTestParamValues[p];
        if (val !== undefined && val !== '') {
          params[p] = val;
        }
      }
      return lowcodeDatasourcesApi.testById(testTarget.id, {
        keyword: savedTestKeyword || undefined,
        page: 1,
        pageSize: 20,
        params,
      });
    },
    onSuccess: (res) => {
      setSavedTestResult(res);
      toast.success(`试运行成功，返回 ${res.items.length} 条记录`);
    },
  });

  const handleOpenCreate = () => {
    setEditingItem(null);
    setForm(createEmptyForm());
    setNewParamName('');
    setFormError(null);
    setAdhocKeyword('');
    setAdhocParamValues({});
    setAdhocResult(null);
    setEditorOpen(true);
  };

  const handleOpenEdit = (ds: SqlDatasourceDto) => {
    setEditingItem(ds);
    setForm(dtoToForm(ds));
    setNewParamName('');
    setFormError(null);
    setAdhocKeyword('');
    setAdhocParamValues({});
    setAdhocResult(null);
    setEditorOpen(true);
  };

  const handleOpenSavedTest = (ds: SqlDatasourceDto) => {
    setTestTarget(ds);
    setSavedTestKeyword('');
    setSavedTestParamValues({});
    setSavedTestResult(null);
  };

  const handleAddParam = () => {
    const clean = newParamName.trim();
    if (!clean) return;
    if (SYSTEM_PARAMS.has(clean.toLowerCase())) {
      toast.error(`@${clean} 为系统保留注入参数，无需重复声明`);
      return;
    }
    if (!form.params.includes(clean)) {
      setForm((prev) => ({ ...prev, params: [...prev.params, clean] }));
    }
    setNewParamName('');
  };

  const handleExtractParams = () => {
    const extracted = extractSqlCustomParams(form.sqlText);
    const merged = Array.from(new Set([...form.params, ...extracted]));
    setForm((prev) => ({ ...prev, params: merged }));
    toast.success(
      extracted.length > 0
        ? `已提取 ${extracted.length} 个自定义参数`
        : '未检测到除系统参数外的自定义 @参数',
    );
  };

  const validateBeforeSubmit = (): string | null => {
    if (!CODE_REGEX.test(form.code.trim())) {
      return '数据源编码必须以小写字母开头，仅含小写字母、数字或下划线，长度 1-30';
    }
    if (!form.name.trim()) {
      return '数据源名称不能为空';
    }
    if (!form.sqlText.trim()) {
      return 'SQL 查询语句不能为空';
    }
    if (!/@tenant_id\b/i.test(form.sqlText)) {
      return '安全校验要求 SQL 必须包含 @tenant_id 租户隔离条件';
    }
    if (!form.valueField.trim() || !form.labelField.trim()) {
      return '值字段与显示字段不能为空';
    }
    if (form.maxRows < 1 || form.maxRows > 200) {
      return '最大返回行数必须在 1 到 200 之间';
    }
    return null;
  };

  const handleSave = async () => {
    const err = validateBeforeSubmit();
    if (err) {
      setFormError(err);
      return;
    }
    setFormError(null);
    await saveMutation.mutateAsync({
      code: form.code.trim(),
      name: form.name.trim(),
      sqlText: form.sqlText.trim(),
      params: form.params,
      valueField: form.valueField.trim(),
      labelField: form.labelField.trim(),
      maxRows: Number(form.maxRows) || 200,
      description: form.description.trim() || undefined,
    });
  };

  return (
    <div className="space-y-4">
      <PageHeader
        title="SQL 数据源管理"
        subtitle="配置平台级只读参数化 SQL 查询模板，供低代码下拉选择与弹出参照安全复用"
      />

      {!isSuperAdmin ? (
        <Alert>
          <ShieldAlert className="h-4 w-4" />
          <AlertTitle className="text-sm font-semibold">只读浏览模式</AlertTitle>
          <AlertDescription className="text-xs">
            当前账号非平台超级管理员（SuperAdmin），仅可查看已有 SQL 数据源列表；新建、编辑、删除与试运行操作仅限平台超级管理员执行。
          </AlertDescription>
        </Alert>
      ) : null}

      <Card>
        <CardHeader className="flex flex-col gap-3 border-b border-border pb-4 sm:flex-row sm:items-center sm:justify-between">
          <div className="flex items-center gap-2">
            <Database className="h-4 w-4 text-primary" />
            <CardTitle className="text-base">SQL 数据源列表</CardTitle>
            <Badge variant="outline" className="tabular-nums">
              共 {total} 条
            </Badge>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="搜索 SQL 数据源"
                placeholder="搜索编码或名称..."
                className="h-8 pl-8 text-xs"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    setPage(1);
                    setSearchTerm(keyword.trim());
                  }
                }}
              />
            </div>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => {
                setPage(1);
                setSearchTerm(keyword.trim());
              }}
            >
              查询
            </Button>
            {isSuperAdmin ? (
              <Button type="button" size="sm" onClick={handleOpenCreate}>
                <Plus className="h-3.5 w-3.5" />
                新建数据源
              </Button>
            ) : null}
          </div>
        </CardHeader>

        <CardContent className="p-0">
          {listQuery.isLoading ? (
            <div className="flex items-center justify-center gap-2 py-14 text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 animate-spin" />
              <span>正在加载 SQL 数据源...</span>
            </div>
          ) : items.length === 0 ? (
            <div className="py-14 text-center text-sm text-muted-foreground">
              暂无 SQL 数据源记录
            </div>
          ) : (
            <Table aria-label="SQL 数据源列表">
              <TableHeader>
                <TableRow>
                  <TableHead>编码</TableHead>
                  <TableHead>名称</TableHead>
                  <TableHead>声明参数</TableHead>
                  <TableHead>值 / 显示字段</TableHead>
                  <TableHead>行数上限</TableHead>
                  <TableHead>说明</TableHead>
                  <TableHead className="text-right">操作</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.map((ds) => (
                  <TableRow key={ds.id}>
                    <TableCell className="font-mono text-xs font-medium">
                      {ds.code}
                    </TableCell>
                    <TableCell className="text-sm font-medium">{ds.name}</TableCell>
                    <TableCell>
                      <div className="flex flex-wrap gap-1">
                        {ds.params && ds.params.length > 0 ? (
                          ds.params.map((p) => (
                            <Badge
                              key={p}
                              variant="outline"
                              className="px-1.5 py-0 font-mono text-[10px]"
                            >
                              @{p}
                            </Badge>
                          ))
                        ) : (
                          <span className="text-xs text-muted-foreground">仅系统参数</span>
                        )}
                      </div>
                    </TableCell>
                    <TableCell className="font-mono text-xs text-muted-foreground">
                      {ds.valueField} / {ds.labelField}
                    </TableCell>
                    <TableCell className="text-xs tabular-nums">{ds.maxRows}</TableCell>
                    <TableCell className="max-w-52 truncate text-xs text-muted-foreground">
                      {ds.description || '-'}
                    </TableCell>
                    <TableCell className="text-right">
                      {isSuperAdmin ? (
                        <div className="inline-flex items-center gap-1">
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            className="h-7 px-2 text-xs"
                            aria-label={`试运行 ${ds.name}`}
                            onClick={() => handleOpenSavedTest(ds)}
                          >
                            <Play className="h-3 w-3" />
                            试运行
                          </Button>
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            className="h-7 px-2 text-xs"
                            aria-label={`编辑 ${ds.name}`}
                            onClick={() => handleOpenEdit(ds)}
                          >
                            <Pencil className="h-3 w-3" />
                            编辑
                          </Button>
                          <ConfirmDialog
                            title={`确认删除 SQL 数据源“${ds.name}”吗？`}
                            description="删除后引用该数据源编码的低代码字段将无法查询选项。"
                            confirmText="确认删除"
                            onConfirm={async () => {
                              await deleteMutation.mutateAsync(ds.id);
                            }}
                            trigger={
                              <Button
                                type="button"
                                variant="ghost"
                                size="sm"
                                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                                aria-label={`删除 ${ds.name}`}
                              >
                                <Trash2 className="h-3 w-3" />
                                删除
                              </Button>
                            }
                          />
                        </div>
                      ) : (
                        <Badge variant="secondary" className="text-[10px]">
                          仅查看
                        </Badge>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}

          {totalPages > 1 ? (
            <div className="flex items-center justify-between border-t border-border px-4 py-3 text-xs text-muted-foreground">
              <span>
                第 {page} / {totalPages} 页，共 {total} 条
              </span>
              <div className="flex items-center gap-2">
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={page <= 1}
                  onClick={() => setPage((p) => Math.max(1, p - 1))}
                >
                  上一页
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={page >= totalPages}
                  onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                >
                  下一页
                </Button>
              </div>
            </div>
          ) : null}
        </CardContent>
      </Card>

      {/* 新建 / 编辑 + 临时试运行抽屉 */}
      <Sheet open={editorOpen} onOpenChange={setEditorOpen}>
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>
              {editingItem ? `编辑 SQL 数据源 - ${editingItem.name}` : '新建 SQL 数据源'}
            </SheetTitle>
            <SheetDescription>
              配置只读参数化 SQL 模板，保存前可随时使用右侧测试参数试运行验证结果集。
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
            <Alert>
              <Info className="h-4 w-4" />
              <AlertTitle className="text-xs font-semibold">SQL 安全白名单约束</AlertTitle>
              <AlertDescription className="text-xs">
                1. 仅允许单条 <code className="font-mono">SELECT</code> 或{' '}
                <code className="font-mono">WITH</code> 查询，禁止{' '}
                <code className="font-mono">;</code>、<code className="font-mono">--</code>、
                <code className="font-mono">/* */</code> 及任何写/DDL 关键字。
                <br />
                2. 查询语句<strong>必须包含</strong>{' '}
                <code className="font-mono">@tenant_id</code> 隔离过滤；服务端自动注入{' '}
                <code className="font-mono">@tenant_id</code>、
                <code className="font-mono">@user_id</code>、
                <code className="font-mono">@org_id</code>、
                <code className="font-mono">@keyword</code>，执行超时 5 秒且强制只读事务回滚。
              </AlertDescription>
            </Alert>

            {formError ? (
              <Alert variant="destructive">
                <AlertDescription className="text-xs">{formError}</AlertDescription>
              </Alert>
            ) : null}

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="ds-name" className="text-xs">
                  数据源名称 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="ds-name"
                  aria-label="数据源名称"
                  placeholder="例如：启用供应商列表"
                  value={form.name}
                  onChange={(e) => {
                    const nextName = e.target.value;
                    setForm((prev) => {
                      const prevSuggested = suggestFieldCode(prev.name);
                      const shouldAuto =
                        !editingItem &&
                        (!prev.code || prev.code === prevSuggested);
                      return {
                        ...prev,
                        name: nextName,
                        code: shouldAuto ? suggestFieldCode(nextName) : prev.code,
                      };
                    });
                  }}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="ds-code" className="text-xs">
                  数据源编码 <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="ds-code"
                  aria-label="数据源编码"
                  placeholder="例如：active_suppliers"
                  value={form.code}
                  onChange={(e) =>
                    setForm((prev) => ({ ...prev, code: e.target.value }))
                  }
                />
              </div>
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center justify-between">
                <Label htmlFor="ds-sql" className="text-xs">
                  SQL 查询语句 <span className="text-destructive">*</span>
                </Label>
                <button
                  type="button"
                  className="inline-flex cursor-pointer items-center gap-1 text-[11px] text-primary hover:underline"
                  onClick={handleExtractParams}
                >
                  <Sparkles className="h-3 w-3" />
                  自动提取 @参数
                </button>
              </div>
              <Textarea
                id="ds-sql"
                aria-label="SQL 查询语句"
                rows={5}
                className="font-mono text-xs"
                value={form.sqlText}
                onChange={(e) =>
                  setForm((prev) => ({ ...prev, sqlText: e.target.value }))
                }
              />
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div className="space-y-1.5">
                <Label htmlFor="ds-value-field" className="text-xs">
                  值字段 (valueField) <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="ds-value-field"
                  aria-label="值字段"
                  value={form.valueField}
                  onChange={(e) =>
                    setForm((prev) => ({ ...prev, valueField: e.target.value }))
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="ds-label-field" className="text-xs">
                  显示字段 (labelField) <span className="text-destructive">*</span>
                </Label>
                <Input
                  id="ds-label-field"
                  aria-label="显示字段"
                  value={form.labelField}
                  onChange={(e) =>
                    setForm((prev) => ({ ...prev, labelField: e.target.value }))
                  }
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="ds-max-rows" className="text-xs">
                  最大返回行数 (1-200)
                </Label>
                <Input
                  id="ds-max-rows"
                  aria-label="最大返回行数"
                  type="number"
                  min={1}
                  max={200}
                  value={form.maxRows}
                  onChange={(e) =>
                    setForm((prev) => ({
                      ...prev,
                      maxRows: Number(e.target.value) || 200,
                    }))
                  }
                />
              </div>
            </div>

            {/* 声明自定义参数列表 */}
            <div className="space-y-2 rounded-lg border border-border bg-muted/20 p-3">
              <Label className="text-xs font-semibold">
                声明自定义参数白名单 (params)
              </Label>
              <div className="flex items-center gap-2">
                <Input
                  aria-label="新增 SQL 参数名"
                  placeholder="输入自定义参数名（不含 @），如：category_id"
                  className="h-8 text-xs"
                  value={newParamName}
                  onChange={(e) => setNewParamName(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') {
                      e.preventDefault();
                      handleAddParam();
                    }
                  }}
                />
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={handleAddParam}
                >
                  添加参数
                </Button>
              </div>
              <div className="flex flex-wrap gap-1.5">
                {form.params.length === 0 ? (
                  <span className="text-xs text-muted-foreground">
                    暂无声明的自定义参数（仅使用系统内置参数 @tenant_id / @user_id / @org_id / @keyword）
                  </span>
                ) : (
                  form.params.map((p) => (
                    <Badge key={p} variant="secondary" className="gap-1 font-mono text-xs">
                      @{p}
                      <button
                        type="button"
                        aria-label={`移除参数 ${p}`}
                        className="ml-1 cursor-pointer text-muted-foreground hover:text-destructive"
                        onClick={() =>
                          setForm((prev) => ({
                            ...prev,
                            params: prev.params.filter((x) => x !== p),
                          }))
                        }
                      >
                        ×
                      </button>
                    </Badge>
                  ))
                )}
              </div>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="ds-desc" className="text-xs">
                备注说明
              </Label>
              <Input
                id="ds-desc"
                aria-label="备注说明"
                value={form.description}
                placeholder="数据源用途描述"
                onChange={(e) =>
                  setForm((prev) => ({ ...prev, description: e.target.value }))
                }
              />
            </div>

            {/* 临时试运行面板 */}
            <div className="space-y-3 rounded-xl border border-border bg-card p-3.5">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="text-xs font-semibold text-foreground">
                  试运行验证 (POST /lc/datasources/test)
                </span>
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={testAdhocMutation.isPending}
                  onClick={() => void testAdhocMutation.mutateAsync()}
                >
                  {testAdhocMutation.isPending ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  ) : (
                    <Play className="h-3.5 w-3.5" />
                  )}
                  执行试运行
                </Button>
              </div>

              <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                <div className="space-y-1">
                  <Label htmlFor="adhoc-kw" className="text-[11px]">
                    系统参数 @keyword
                  </Label>
                  <Input
                    id="adhoc-kw"
                    aria-label="临时试运行 keyword"
                    className="h-8 text-xs"
                    placeholder="可选关键字"
                    value={adhocKeyword}
                    onChange={(e) => setAdhocKeyword(e.target.value)}
                  />
                </div>
                {form.params.map((p) => (
                  <div key={p} className="space-y-1">
                    <Label htmlFor={`adhoc-param-${p}`} className="text-[11px]">
                      自定义参数 @{p}
                    </Label>
                    <Input
                      id={`adhoc-param-${p}`}
                      aria-label={`临时试运行参数 ${p}`}
                      className="h-8 text-xs"
                      value={adhocParamValues[p] ?? ''}
                      onChange={(e) =>
                        setAdhocParamValues((prev) => ({
                          ...prev,
                          [p]: e.target.value,
                        }))
                      }
                    />
                  </div>
                ))}
              </div>

              <TestResultPreview result={adhocResult} />
            </div>
          </div>

          <SheetFooter className="border-t border-border px-6 py-4">
            <Button type="button" variant="outline" onClick={() => setEditorOpen(false)}>
              取消
            </Button>
            <Button
              type="button"
              disabled={saveMutation.isPending}
              onClick={() => void handleSave()}
            >
              {saveMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              {editingItem ? '保存修改' : '确认创建'}
            </Button>
          </SheetFooter>
        </SheetContent>
      </Sheet>

      {/* 已保存数据源试运行弹窗 */}
      <Dialog
        open={Boolean(testTarget)}
        onOpenChange={(open) => {
          if (!open) setTestTarget(null);
        }}
      >
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>
              试运行数据源 - {testTarget?.name} ({testTarget?.code})
            </DialogTitle>
            <DialogDescription>
              输入测试参数并调用服务端只读查询验证返回字段与选项结果。
            </DialogDescription>
          </DialogHeader>

          {testTarget ? (
            <div className="space-y-3">
              <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                <div className="space-y-1">
                  <Label htmlFor="saved-test-kw" className="text-xs">
                    系统参数 @keyword
                  </Label>
                  <Input
                    id="saved-test-kw"
                    aria-label="已保存试运行 keyword"
                    className="h-8 text-xs"
                    value={savedTestKeyword}
                    onChange={(e) => setSavedTestKeyword(e.target.value)}
                  />
                </div>
                {(testTarget.params ?? []).map((p) => (
                  <div key={p} className="space-y-1">
                    <Label htmlFor={`saved-param-${p}`} className="text-xs">
                      自定义参数 @{p}
                    </Label>
                    <Input
                      id={`saved-param-${p}`}
                      aria-label={`已保存试运行参数 ${p}`}
                      className="h-8 text-xs"
                      value={savedTestParamValues[p] ?? ''}
                      onChange={(e) =>
                        setSavedTestParamValues((prev) => ({
                          ...prev,
                          [p]: e.target.value,
                        }))
                      }
                    />
                  </div>
                ))}
              </div>

              <div className="flex justify-end">
                <Button
                  type="button"
                  size="sm"
                  disabled={testSavedMutation.isPending}
                  onClick={() => void testSavedMutation.mutateAsync()}
                >
                  {testSavedMutation.isPending ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  ) : (
                    <Play className="h-3.5 w-3.5" />
                  )}
                  运行测试
                </Button>
              </div>

              <TestResultPreview result={savedTestResult} />
            </div>
          ) : null}
        </DialogContent>
      </Dialog>
    </div>
  );
}
