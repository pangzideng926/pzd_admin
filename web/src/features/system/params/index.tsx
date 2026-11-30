import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Edit,
  Loader2,
  RotateCcw,
  Save,
  Search,
  SlidersHorizontal,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { Auth, useAuth } from '@/components/Auth';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Skeleton } from '@/components/ui/skeleton';
import { Switch } from '@/components/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { paramsApi } from './api';
import {
  ParamScopeTypes,
  ParamValueTypes,
  type ParamDefWithValuesDto,
  type ParamQuery,
  type ParamValueDto,
  type ParamValueSaveRequest,
} from './types';

const SCOPE_LABELS: Record<string, string> = {
  [ParamScopeTypes.Global]: '全局 (Global)',
  [ParamScopeTypes.Warehouse]: '仓库 (Warehouse)',
  [ParamScopeTypes.Category]: '分类 (Category)',
  [ParamScopeTypes.Partner]: '往来单位 (Partner)',
  [ParamScopeTypes.Material]: '物料 (Material)',
};

const VALUE_TYPE_LABELS: Record<string, string> = {
  [ParamValueTypes.Int]: '整数 (Int)',
  [ParamValueTypes.Decimal]: '小数 (Decimal)',
  [ParamValueTypes.Bool]: '布尔 (Bool)',
  [ParamValueTypes.String]: '文本 (String)',
  [ParamValueTypes.Enum]: '枚举 (Enum)',
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function getScopeLabel(scope: string): string {
  return SCOPE_LABELS[scope.toLowerCase()] ?? scope;
}

function formatDisplayValue(
  def: ParamDefWithValuesDto,
  value: string,
): string {
  if (def.valueType === ParamValueTypes.Bool) {
    return value === 'true' || value === '1' ? '开启 (true)' : '关闭 (false)';
  }
  if (def.valueType === ParamValueTypes.Enum && def.enumOptions?.length) {
    const matched = def.enumOptions.find((o) => o.value === value);
    return matched ? `${matched.label} (${matched.value})` : value;
  }
  return value;
}

function normalizeInitialEditorValue(
  def: ParamDefWithValuesDto,
  raw?: string | null,
): string {
  const base = raw ?? def.effectiveGlobalValue ?? def.defaultValue ?? '';
  if (def.valueType === ParamValueTypes.Bool) {
    return base === 'true' || base === '1' ? 'true' : 'false';
  }
  return base;
}

export default function ParamsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const canUpdate = hasPermission('system:param:update');

  const [moduleFilter, setModuleFilter] = useState('');
  const [keywordInput, setKeywordInput] = useState('');
  const [query, setQuery] = useState<ParamQuery>({});

  const [editingParam, setEditingParam] = useState<ParamDefWithValuesDto | null>(null);
  const [scopeType, setScopeType] = useState<string>(ParamScopeTypes.Global);
  const [scopeId, setScopeId] = useState<string>('0');
  const [valueInput, setValueInput] = useState<string>('');
  const [formError, setFormError] = useState<string | null>(null);

  const groupedQuery = useQuery({
    queryKey: ['params', 'grouped', query],
    queryFn: () => paramsApi.getGrouped(query),
  });

  const allModulesQuery = useQuery({
    queryKey: ['params', 'modules'],
    queryFn: () => paramsApi.getGrouped({}),
    staleTime: 60 * 1000,
  });

  const valuesQuery = useQuery({
    queryKey: ['params', 'values', editingParam?.key],
    queryFn: () => paramsApi.getValues(editingParam!.key),
    enabled: Boolean(editingParam),
  });

  const moduleOptions = useMemo(() => {
    const source = allModulesQuery.data ?? groupedQuery.data ?? [];
    const seen = new Set<string>();
    const opts: Array<{ label: string; value: string }> = [];
    for (const group of source) {
      if (group.module && !seen.has(group.module)) {
        seen.add(group.module);
        opts.push({ label: group.module, value: group.module });
      }
    }
    return opts;
  }, [allModulesQuery.data, groupedQuery.data]);

  const upsertMutation = useMutation({
    mutationFn: (payload: { key: string; body: ParamValueSaveRequest }) =>
      paramsApi.upsertValue(payload.key, payload.body),
    onSuccess: async () => {
      toast.success('参数覆盖值已保存');
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['params', 'grouped'] }),
        queryClient.invalidateQueries({
          queryKey: ['params', 'values', editingParam?.key],
        }),
      ]);
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => paramsApi.deleteValue(id),
    onSuccess: async () => {
      toast.success('已删除参数覆盖值');
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['params', 'grouped'] }),
        queryClient.invalidateQueries({
          queryKey: ['params', 'values', editingParam?.key],
        }),
      ]);
    },
  });

  const openEditor = (def: ParamDefWithValuesDto) => {
    const initialScope =
      def.scopes.find((s) => s.toLowerCase() === ParamScopeTypes.Global) ??
      def.scopes[0] ??
      ParamScopeTypes.Global;
    setEditingParam(def);
    setScopeType(initialScope.toLowerCase());
    setScopeId('0');
    setValueInput(normalizeInitialEditorValue(def, def.globalValue));
    setFormError(null);
  };

  const handleScopeChange = (nextScope: string) => {
    const normalized = nextScope.toLowerCase();
    setScopeType(normalized);
    setFormError(null);
    if (normalized === ParamScopeTypes.Global) {
      setScopeId('0');
      if (editingParam) {
        const existingGlobal = (valuesQuery.data ?? editingParam.values).find(
          (v) => v.scopeType.toLowerCase() === ParamScopeTypes.Global,
        );
        setValueInput(
          normalizeInitialEditorValue(editingParam, existingGlobal?.value),
        );
      }
    } else {
      setScopeId('');
    }
  };

  const handleLoadRowToEditor = (item: ParamValueDto) => {
    setScopeType(item.scopeType.toLowerCase());
    setScopeId(
      item.scopeType.toLowerCase() === ParamScopeTypes.Global
        ? '0'
        : String(item.scopeId),
    );
    if (editingParam) {
      setValueInput(normalizeInitialEditorValue(editingParam, item.value));
    }
    setFormError(null);
  };

  const handleSaveValue = async (e: FormEvent) => {
    e.preventDefault();
    if (!editingParam) {
      return;
    }

    const normalizedScope = scopeType.toLowerCase();
    const isGlobal = normalizedScope === ParamScopeTypes.Global;
    let resolvedScopeId = 0;

    if (!isGlobal) {
      const parsedId = Number(scopeId.trim());
      if (!scopeId.trim() || !Number.isInteger(parsedId) || parsedId <= 0) {
        setFormError('非全局维度必须输入大于 0 的整数对象 ID');
        return;
      }
      resolvedScopeId = parsedId;
    }

    const trimmedVal = valueInput.trim();
    if (editingParam.valueType === ParamValueTypes.Int) {
      if (!trimmedVal || !Number.isInteger(Number(trimmedVal))) {
        setFormError('请输入有效的整数');
        return;
      }
    } else if (editingParam.valueType === ParamValueTypes.Decimal) {
      if (!trimmedVal || Number.isNaN(Number(trimmedVal))) {
        setFormError('请输入有效的数值');
        return;
      }
    } else if (
      editingParam.valueType === ParamValueTypes.Enum &&
      !trimmedVal
    ) {
      setFormError('请选择枚举选项');
      return;
    }

    setFormError(null);
    await upsertMutation.mutateAsync({
      key: editingParam.key,
      body: {
        scopeType: normalizedScope,
        scopeId: isGlobal ? 0 : resolvedScopeId,
        value:
          editingParam.valueType === ParamValueTypes.Bool
            ? valueInput === 'true'
              ? 'true'
              : 'false'
            : valueInput,
      },
    });
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery({
      ...(moduleFilter ? { module: moduleFilter } : {}),
      ...(keywordInput.trim() ? { keyword: keywordInput.trim() } : {}),
    });
  };

  const handleReset = () => {
    setModuleFilter('');
    setKeywordInput('');
    setQuery({});
  };

  const groups = groupedQuery.data ?? [];
  const activeValues = valuesQuery.data ?? editingParam?.values ?? [];
  const filteredValues = activeValues.filter(
    (v) => v.scopeType.toLowerCase() === scopeType.toLowerCase(),
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="参数中心"
        subtitle="按业务模块查看系统参数定义，并按全局、仓库、分类、往来单位、物料维度配置覆盖值"
      />

      <div className="flex flex-col gap-3 rounded-xl border border-border bg-card p-3.5 shadow-xs sm:flex-row sm:items-center sm:justify-between">
        <form className="flex flex-wrap items-center gap-2" onSubmit={handleSearch}>
          <SimpleSelect
            aria-label="模块筛选"
            className="h-8 w-44 text-xs"
            allowClear
            clearLabel="全部模块"
            placeholder="选择模块"
            value={moduleFilter}
            options={moduleOptions}
            onValueChange={(val) => {
              setModuleFilter(val);
              setQuery({
                ...(val ? { module: val } : {}),
                ...(keywordInput.trim() ? { keyword: keywordInput.trim() } : {}),
              });
            }}
          />

          <div className="relative w-64">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label="参数关键字"
              value={keywordInput}
              onChange={(e) => setKeywordInput(e.target.value)}
              placeholder="参数键 / 名称 / 说明"
              className="h-8 pl-8 text-xs"
            />
          </div>

          <Button type="submit" variant="secondary" size="sm">
            查询
          </Button>
          <Button type="button" variant="ghost" size="sm" onClick={handleReset}>
            <RotateCcw className="h-3.5 w-3.5" />
            重置
          </Button>
        </form>
      </div>

      {groupedQuery.isLoading ? (
        <div className="space-y-4">
          <Skeleton className="h-44 w-full rounded-xl" />
          <Skeleton className="h-44 w-full rounded-xl" />
        </div>
      ) : groups.length === 0 ? (
        <Card>
          <CardContent className="flex h-36 items-center justify-center text-sm text-muted-foreground">
            暂无匹配的系统参数定义
          </CardContent>
        </Card>
      ) : (
        <div className="space-y-4">
          {groups.map((group) => (
            <Card key={group.module}>
              <CardHeader className="border-b border-border/70 py-3.5">
                <div className="flex items-center justify-between">
                  <CardTitle className="flex items-center gap-2 text-base">
                    <SlidersHorizontal className="h-4 w-4 text-primary" />
                    <span>{group.module}</span>
                  </CardTitle>
                  <Badge variant="secondary">{group.items.length} 项参数</Badge>
                </div>
              </CardHeader>
              <CardContent className="p-0">
                <Table>
                  <TableHeader>
                    <TableRow className="hover:bg-transparent">
                      <TableHead className="w-56">参数键 (Key)</TableHead>
                      <TableHead className="w-44">参数名称</TableHead>
                      <TableHead className="w-32">类型</TableHead>
                      <TableHead className="w-32">默认值</TableHead>
                      <TableHead className="w-40">当前全局生效值</TableHead>
                      <TableHead className="w-24">覆盖数</TableHead>
                      <TableHead>允许维度 (Scopes)</TableHead>
                      <TableHead className="w-28">操作</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {group.items.map((item) => (
                      <TableRow key={item.key}>
                        <TableCell>
                          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
                            {item.key}
                          </code>
                        </TableCell>
                        <TableCell>
                          <div className="font-medium text-foreground">{item.name}</div>
                          {item.description ? (
                            <div className="text-xs text-muted-foreground">
                              {item.description}
                            </div>
                          ) : null}
                        </TableCell>
                        <TableCell>
                          <Badge variant="outline">
                            {VALUE_TYPE_LABELS[item.valueType.toLowerCase()] ??
                              item.valueType}
                          </Badge>
                        </TableCell>
                        <TableCell className="font-mono text-xs text-muted-foreground">
                          {formatDisplayValue(item, item.defaultValue)}
                        </TableCell>
                        <TableCell>
                          <Badge variant="info" className="font-mono">
                            {formatDisplayValue(item, item.effectiveGlobalValue)}
                          </Badge>
                        </TableCell>
                        <TableCell>
                          <Badge
                            variant={item.overrideCount > 0 ? 'indigo' : 'secondary'}
                            className="tabular-nums"
                          >
                            {item.overrideCount}
                          </Badge>
                        </TableCell>
                        <TableCell>
                          <div className="flex flex-wrap gap-1">
                            {item.scopes.map((s) => (
                              <Badge key={s} variant="secondary" className="text-[11px]">
                                {getScopeLabel(s)}
                              </Badge>
                            ))}
                          </div>
                        </TableCell>
                        <TableCell>
                          <Button
                            variant="ghost"
                            size="sm"
                            className="h-7 px-2 text-xs text-primary hover:text-primary"
                            onClick={() => openEditor(item)}
                          >
                            <Edit className="h-3.5 w-3.5" />
                            {canUpdate ? '配置' : '查看'}
                          </Button>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </CardContent>
            </Card>
          ))}
        </div>
      )}

      <Sheet
        open={Boolean(editingParam)}
        onOpenChange={(open) => {
          if (!open) {
            setEditingParam(null);
          }
        }}
      >
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>参数配置：{editingParam?.name}</SheetTitle>
            <SheetDescription>
              按维度查看与维护参数覆盖值（由细到粗优先匹配）
            </SheetDescription>
          </SheetHeader>

          {editingParam ? (
            <div className="flex-1 space-y-5 overflow-y-auto px-6 py-5">
              <dl className="grid grid-cols-1 divide-y divide-border overflow-hidden rounded-lg border border-border sm:grid-cols-2 sm:divide-x">
                <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                  <dt className="text-xs font-medium text-muted-foreground">参数键</dt>
                  <dd className="font-mono text-xs">{editingParam.key}</dd>
                </div>
                <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                  <dt className="text-xs font-medium text-muted-foreground">所属模块</dt>
                  <dd>{editingParam.module}</dd>
                </div>
                <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                  <dt className="text-xs font-medium text-muted-foreground">系统默认值</dt>
                  <dd className="font-mono text-xs">
                    {formatDisplayValue(editingParam, editingParam.defaultValue)}
                  </dd>
                </div>
                <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm">
                  <dt className="text-xs font-medium text-muted-foreground">
                    全局生效值
                  </dt>
                  <dd className="font-mono text-xs font-semibold text-primary">
                    {formatDisplayValue(
                      editingParam,
                      editingParam.effectiveGlobalValue,
                    )}
                  </dd>
                </div>
                {editingParam.description ? (
                  <div className="flex flex-col gap-1 px-3.5 py-2.5 text-sm sm:col-span-2">
                    <dt className="text-xs font-medium text-muted-foreground">说明</dt>
                    <dd className="text-xs text-muted-foreground">
                      {editingParam.description}
                    </dd>
                  </div>
                ) : null}
              </dl>

              <div className="space-y-2">
                <Label>选择覆盖维度 (Scopes)</Label>
                <div className="flex flex-wrap gap-1.5">
                  {editingParam.scopes.map((s) => {
                    const normalized = s.toLowerCase();
                    const active = normalized === scopeType.toLowerCase();
                    return (
                      <Button
                        key={s}
                        type="button"
                        size="sm"
                        variant={active ? 'default' : 'outline'}
                        onClick={() => handleScopeChange(normalized)}
                      >
                        {getScopeLabel(normalized)}
                      </Button>
                    );
                  })}
                </div>
              </div>

              <Auth code="system:param:update">
                <form
                  onSubmit={handleSaveValue}
                  className="space-y-4 rounded-xl border border-border bg-muted/20 p-4"
                >
                  <div className="text-sm font-semibold text-foreground">
                    设置「{getScopeLabel(scopeType)}」覆盖值
                  </div>

                  {scopeType !== ParamScopeTypes.Global ? (
                    <div className="space-y-1.5">
                      <Label htmlFor="param-scope-id">
                        维度对象 ID ({getScopeLabel(scopeType)})
                      </Label>
                      <Input
                        id="param-scope-id"
                        type="number"
                        min={1}
                        step={1}
                        value={scopeId}
                        onChange={(e) => setScopeId(e.target.value)}
                        placeholder="请输入目标对象 ID（大于 0 的整数）"
                      />
                    </div>
                  ) : null}

                  <div className="space-y-1.5">
                    <Label htmlFor="param-value-input">参数值</Label>
                    {editingParam.valueType === ParamValueTypes.Enum ? (
                      <SimpleSelect
                        id="param-value-input"
                        aria-label="参数枚举值"
                        value={valueInput}
                        options={(editingParam.enumOptions ?? []).map((opt) => ({
                          label: `${opt.label} (${opt.value})`,
                          value: opt.value,
                        }))}
                        onValueChange={setValueInput}
                      />
                    ) : editingParam.valueType === ParamValueTypes.Bool ? (
                      <div className="flex items-center gap-3 pt-1">
                        <Switch
                          id="param-value-input"
                          aria-label="参数开关"
                          checked={valueInput === 'true'}
                          onCheckedChange={(checked) =>
                            setValueInput(checked ? 'true' : 'false')
                          }
                        />
                        <span className="text-sm text-muted-foreground">
                          {valueInput === 'true' ? '开启 (true)' : '关闭 (false)'}
                        </span>
                      </div>
                    ) : editingParam.valueType === ParamValueTypes.Int ? (
                      <Input
                        id="param-value-input"
                        type="number"
                        step={1}
                        value={valueInput}
                        onChange={(e) => setValueInput(e.target.value)}
                        placeholder="请输入整数"
                      />
                    ) : editingParam.valueType === ParamValueTypes.Decimal ? (
                      <Input
                        id="param-value-input"
                        type="number"
                        step="any"
                        value={valueInput}
                        onChange={(e) => setValueInput(e.target.value)}
                        placeholder="请输入数值"
                      />
                    ) : (
                      <Input
                        id="param-value-input"
                        value={valueInput}
                        onChange={(e) => setValueInput(e.target.value)}
                        placeholder="请输入参数值"
                      />
                    )}
                  </div>

                  {formError ? (
                    <p className="text-xs font-medium text-destructive">
                      {formError}
                    </p>
                  ) : null}

                  <div className="flex justify-end">
                    <Button type="submit" disabled={upsertMutation.isPending}>
                      <Save className="h-4 w-4" />
                      {upsertMutation.isPending ? '保存中...' : '保存覆盖值'}
                    </Button>
                  </div>
                </form>
              </Auth>

              <div className="space-y-2">
                <div className="flex items-center justify-between">
                  <h4 className="text-sm font-semibold text-foreground">
                    当前维度覆盖列表 ({getScopeLabel(scopeType)})
                  </h4>
                  {valuesQuery.isFetching ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin text-muted-foreground" />
                  ) : null}
                </div>

                <div className="overflow-hidden rounded-lg border border-border">
                  <Table>
                    <TableHeader>
                      <TableRow className="hover:bg-transparent">
                        <TableHead>维度</TableHead>
                        <TableHead>对象 ID</TableHead>
                        <TableHead>覆盖值</TableHead>
                        <TableHead>更新时间</TableHead>
                        <TableHead className="w-32">操作</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {filteredValues.length === 0 ? (
                        <TableRow className="hover:bg-transparent">
                          <TableCell
                            colSpan={5}
                            className="h-20 text-center text-xs text-muted-foreground"
                          >
                            当前维度暂无覆盖值，将回退至上级维度或系统默认值
                          </TableCell>
                        </TableRow>
                      ) : (
                        filteredValues.map((val) => (
                          <TableRow key={val.id}>
                            <TableCell className="text-xs">
                              {getScopeLabel(val.scopeType)}
                            </TableCell>
                            <TableCell className="font-mono text-xs">
                              {val.scopeType.toLowerCase() === ParamScopeTypes.Global
                                ? '0 (全局)'
                                : val.scopeId}
                            </TableCell>
                            <TableCell className="font-mono text-xs font-medium">
                              {formatDisplayValue(editingParam, val.value)}
                            </TableCell>
                            <TableCell className="tabular-nums text-xs text-muted-foreground">
                              {formatDateTime(val.updatedAt)}
                            </TableCell>
                            <TableCell>
                              <Auth code="system:param:update">
                                <div className="flex items-center gap-1">
                                  <Button
                                    type="button"
                                    variant="ghost"
                                    size="sm"
                                    className="h-7 px-2 text-xs"
                                    onClick={() => handleLoadRowToEditor(val)}
                                  >
                                    编辑
                                  </Button>
                                  <Button
                                    type="button"
                                    variant="ghost"
                                    size="sm"
                                    aria-label={`删除覆盖值 ${val.id}`}
                                    className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                                    disabled={deleteMutation.isPending}
                                    onClick={() => deleteMutation.mutate(val.id)}
                                  >
                                    <Trash2 className="h-3.5 w-3.5" />
                                    删除
                                  </Button>
                                </div>
                              </Auth>
                            </TableCell>
                          </TableRow>
                        ))
                      )}
                    </TableBody>
                  </Table>
                </div>
              </div>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}
