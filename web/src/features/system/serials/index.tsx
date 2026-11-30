import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Edit,
  HelpCircle,
  Play,
  Plus,
  RotateCcw,
  Search,
  Sparkles,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { Auth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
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
import { SimpleSelect } from '@/components/ui/select';
import { serialRulesApi } from './api';
import {
  SerialResetBy,
  type SerialRuleDto,
  type SerialRulePageQuery,
  type SerialRulePreviewDto,
  type SerialRuleSaveRequest,
} from './types';

const RESET_BY_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  [SerialResetBy.Never]: { label: '永不重置 (Never)', variant: 'secondary' },
  [SerialResetBy.Day]: { label: '按日重置 (Day)', variant: 'info' },
  [SerialResetBy.Month]: { label: '按月重置 (Month)', variant: 'indigo' },
  [SerialResetBy.Year]: { label: '按年重置 (Year)', variant: 'purple' },
};

const TEMPLATE_TOKENS: Array<{ token: string; desc: string }> = [
  { token: '{yyyyMMdd}', desc: '8 位年月日 (20261130)' },
  { token: '{yyMMdd}', desc: '6 位年月日 (261130)' },
  { token: '{yyyyMM}', desc: '6 位年月 (202611)' },
  { token: '{yyyy}', desc: '4 位年份 (2026)' },
  { token: '{MM}', desc: '2 位月份 (11)' },
  { token: '{dd}', desc: '2 位日期 (30)' },
  { token: '{seq:4}', desc: '4 位补零流水号（支持 1-12）' },
  { token: '{seq}', desc: '默认 4 位流水号' },
];

const CODE_REGEX = /^[a-zA-Z][a-zA-Z0-9_:-]{0,63}$/;
const SEQ_TOKEN_REGEX = /\{seq(?::(\d+))?\}/g;

function hasValidSeqToken(pattern: string): boolean {
  const matches = Array.from(pattern.matchAll(SEQ_TOKEN_REGEX));
  if (matches.length === 0) {
    return false;
  }
  return matches.every((m) => {
    if (!m[1]) {
      return true;
    }
    const width = Number(m[1]);
    return Number.isInteger(width) && width >= 1 && width <= 12;
  });
}

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

interface RuleFormState {
  code: string;
  name: string;
  pattern: string;
  resetBy: string;
}

const EMPTY_FORM: RuleFormState = {
  code: '',
  name: '',
  pattern: 'ORD-{yyyyMMdd}-{seq:4}',
  resetBy: SerialResetBy.Day,
};

export default function SerialRulesPage() {
  const queryClient = useQueryClient();

  const [keywordInput, setKeywordInput] = useState('');
  const [resetByInput, setResetByInput] = useState('');
  const [query, setQuery] = useState<SerialRulePageQuery>({
    page: 1,
    pageSize: 10,
  });

  const [formOpen, setFormOpen] = useState(false);
  const [editingRule, setEditingRule] = useState<SerialRuleDto | null>(null);
  const [form, setForm] = useState<RuleFormState>(EMPTY_FORM);
  const [formError, setFormError] = useState<string | null>(null);
  const [formPreview, setFormPreview] = useState<SerialRulePreviewDto | null>(null);

  const [previewTarget, setPreviewTarget] = useState<SerialRuleDto | null>(null);
  const [previewSeqInput, setPreviewSeqInput] = useState('');
  const [previewResult, setPreviewResult] = useState<SerialRulePreviewDto | null>(null);

  const [deletingRule, setDeletingRule] = useState<SerialRuleDto | null>(null);

  const pageQuery = useQuery({
    queryKey: ['serial-rules', query],
    queryFn: () => serialRulesApi.page(query),
  });

  const saveMutation = useMutation({
    mutationFn: (payload: { id?: string; body: SerialRuleSaveRequest }) =>
      payload.id
        ? serialRulesApi.update(payload.id, payload.body)
        : serialRulesApi.create(payload.body),
    onSuccess: async () => {
      toast.success(editingRule ? '编号规则已更新' : '编号规则已创建');
      setFormOpen(false);
      setEditingRule(null);
      await queryClient.invalidateQueries({ queryKey: ['serial-rules'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => serialRulesApi.remove(id),
    onSuccess: async () => {
      toast.success('编号规则已删除');
      setDeletingRule(null);
      await queryClient.invalidateQueries({ queryKey: ['serial-rules'] });
    },
  });

  const previewMutation = useMutation({
    mutationFn: (payload: {
      code: string;
      pattern?: string;
      seq?: number;
      target: 'form' | 'modal';
    }) =>
      serialRulesApi.preview(payload.code, {
        ...(payload.pattern ? { pattern: payload.pattern } : {}),
        ...(payload.seq !== undefined ? { seq: payload.seq } : {}),
      }),
    onSuccess: (res, vars) => {
      if (vars.target === 'form') {
        setFormPreview(res);
      } else {
        setPreviewResult(res);
      }
    },
  });

  const openCreateModal = () => {
    setEditingRule(null);
    setForm(EMPTY_FORM);
    setFormError(null);
    setFormPreview(null);
    setFormOpen(true);
  };

  const openEditModal = (rule: SerialRuleDto) => {
    setEditingRule(rule);
    setForm({
      code: rule.code,
      name: rule.name,
      pattern: rule.pattern,
      resetBy: rule.resetBy,
    });
    setFormError(null);
    setFormPreview(null);
    setFormOpen(true);
  };

  const openPreviewModal = async (rule: SerialRuleDto) => {
    setPreviewTarget(rule);
    setPreviewSeqInput('');
    setPreviewResult(null);
    await previewMutation.mutateAsync({
      code: rule.code,
      pattern: rule.pattern,
      target: 'modal',
    });
  };

  const handleFormPreview = async () => {
    const code = form.code.trim();
    const pattern = form.pattern.trim();
    if (!CODE_REGEX.test(code)) {
      setFormError('请先输入合法的规则编码（以字母开头，仅含字母/数字/_/: /-）');
      return;
    }
    if (!hasValidSeqToken(pattern)) {
      setFormError('编号格式必须包含有效的 {seq} 或 {seq:1-12} 占位符');
      return;
    }
    setFormError(null);
    await previewMutation.mutateAsync({
      code,
      pattern,
      target: 'form',
    });
  };

  const handleFormSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const code = form.code.trim();
    const name = form.name.trim();
    const pattern = form.pattern.trim();

    if (!CODE_REGEX.test(code)) {
      setFormError('规则编码必须以字母开头，仅含字母、数字、下划线、冒号或连字符');
      return;
    }
    if (!name) {
      setFormError('规则名称不能为空');
      return;
    }
    if (!hasValidSeqToken(pattern)) {
      setFormError('编号格式必须包含有效的 {seq} 或 {seq:1-12} 占位符');
      return;
    }

    setFormError(null);
    await saveMutation.mutateAsync({
      id: editingRule?.id,
      body: {
        code,
        name,
        pattern,
        resetBy: form.resetBy,
      },
    });
  };

  const handleModalPreview = async (e: FormEvent) => {
    e.preventDefault();
    if (!previewTarget) {
      return;
    }
    const trimmed = previewSeqInput.trim();
    const parsedSeq = trimmed ? Number(trimmed) : undefined;
    if (
      parsedSeq !== undefined &&
      (!Number.isInteger(parsedSeq) || parsedSeq <= 0)
    ) {
      toast.error('试算序号必须为大于 0 的整数');
      return;
    }
    await previewMutation.mutateAsync({
      code: previewTarget.code,
      pattern: previewTarget.pattern,
      seq: parsedSeq,
      target: 'modal',
    });
  };

  const handleSearch = (e: FormEvent) => {
    e.preventDefault();
    setQuery((prev) => ({
      page: 1,
      pageSize: prev.pageSize ?? 10,
      ...(keywordInput.trim() ? { keyword: keywordInput.trim() } : {}),
      ...(resetByInput ? { resetBy: resetByInput } : {}),
    }));
  };

  const handleReset = () => {
    setKeywordInput('');
    setResetByInput('');
    setQuery((prev) => ({ page: 1, pageSize: prev.pageSize ?? 10 }));
  };

  const columns = useMemo<ColumnDef<SerialRuleDto>[]>(
    () => [
      {
        accessorKey: 'code',
        header: '规则编码',
        size: 180,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
            {row.original.code}
          </code>
        ),
      },
      {
        accessorKey: 'name',
        header: '规则名称',
        size: 180,
        cell: ({ row }) => (
          <span className="font-medium text-foreground">{row.original.name}</span>
        ),
      },
      {
        accessorKey: 'pattern',
        header: '编号模板',
        cell: ({ row }) => (
          <code className="font-mono text-xs text-primary">{row.original.pattern}</code>
        ),
      },
      {
        accessorKey: 'resetBy',
        header: '重置周期',
        size: 160,
        cell: ({ row }) => {
          const meta = RESET_BY_META[row.original.resetBy] ?? {
            label: row.original.resetBy,
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'updatedAt',
        header: '更新时间',
        size: 170,
        cell: ({ row }) => (
          <span className="tabular-nums text-xs text-muted-foreground">
            {formatDateTime(row.original.updatedAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 200,
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            <Button
              variant="ghost"
              size="sm"
              className="h-7 px-2 text-xs text-sky-600 hover:text-sky-700"
              onClick={() => openPreviewModal(row.original)}
            >
              <Play className="h-3.5 w-3.5" />
              试算
            </Button>
            <Auth code="system:serial:update">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => openEditModal(row.original)}
              >
                <Edit className="h-3.5 w-3.5" />
                编辑
              </Button>
            </Auth>
            <Auth code="system:serial:delete">
              <Button
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                onClick={() => setDeletingRule(row.original)}
              >
                <Trash2 className="h-3.5 w-3.5" />
                删除
              </Button>
            </Auth>
          </div>
        ),
      },
    ],
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="编号规则"
        subtitle="维护业务单据与低代码表单的自动流水号模板、重置周期及实时试算"
        actions={
          <Auth code="system:serial:create">
            <Button onClick={openCreateModal}>
              <Plus className="h-4 w-4" />
              新增规则
            </Button>
          </Auth>
        }
      />

      <DataTable<SerialRuleDto>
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
          <form className="flex flex-wrap items-center gap-2" onSubmit={handleSearch}>
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="规则关键字"
                value={keywordInput}
                onChange={(e) => setKeywordInput(e.target.value)}
                placeholder="规则编码 / 名称"
                className="h-8 pl-8 text-xs"
              />
            </div>

            <SimpleSelect
              aria-label="重置周期筛选"
              className="h-8 w-44 text-xs"
              allowClear
              clearLabel="全部周期"
              placeholder="重置周期"
              value={resetByInput}
              options={Object.entries(RESET_BY_META).map(([value, meta]) => ({
                value,
                label: meta.label,
              }))}
              onValueChange={setResetByInput}
            />

            <Button type="submit" variant="secondary" size="sm">
              查询
            </Button>
            <Button type="button" variant="ghost" size="sm" onClick={handleReset}>
              <RotateCcw className="h-3.5 w-3.5" />
              重置
            </Button>
          </form>
        }
      />

      <Dialog open={formOpen} onOpenChange={setFormOpen}>
        <DialogContent className="sm:max-w-xl">
          <DialogHeader>
            <DialogTitle>
              {editingRule ? '编辑编号规则' : '新增编号规则'}
            </DialogTitle>
            <DialogDescription>
              配置唯一编码、日期流水模板与周期重置策略，支持实时试算
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleFormSubmit} className="space-y-4">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="serial-code">规则编码 *</Label>
                <Input
                  id="serial-code"
                  value={form.code}
                  onChange={(e) => setForm((p) => ({ ...p, code: e.target.value }))}
                  placeholder="如 PO_NO 或 lc_order_no"
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="serial-name">规则名称 *</Label>
                <Input
                  id="serial-name"
                  value={form.name}
                  onChange={(e) => setForm((p) => ({ ...p, name: e.target.value }))}
                  placeholder="如 采购订单号"
                />
              </div>
            </div>

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
              <div className="space-y-1.5 sm:col-span-2">
                <Label htmlFor="serial-pattern">编号模板 *</Label>
                <div className="flex gap-2">
                  <Input
                    id="serial-pattern"
                    value={form.pattern}
                    onChange={(e) =>
                      setForm((p) => ({ ...p, pattern: e.target.value }))
                    }
                    placeholder="ORD-{yyyyMMdd}-{seq:4}"
                  />
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={previewMutation.isPending}
                    onClick={handleFormPreview}
                  >
                    <Sparkles className="h-3.5 w-3.5" />
                    试算
                  </Button>
                </div>
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="serial-reset-by">重置周期 *</Label>
                <SimpleSelect
                  id="serial-reset-by"
                  aria-label="重置周期"
                  value={form.resetBy}
                  options={Object.entries(RESET_BY_META).map(([value, meta]) => ({
                    value,
                    label: meta.label,
                  }))}
                  onValueChange={(val) => setForm((p) => ({ ...p, resetBy: val }))}
                />
              </div>
            </div>

            <Alert>
              <HelpCircle className="h-4 w-4" />
              <AlertTitle>模板占位符说明（点击可追加到模板）</AlertTitle>
              <AlertDescription>
                <div className="mt-1.5 flex flex-wrap gap-1.5">
                  {TEMPLATE_TOKENS.map((item) => (
                    <button
                      key={item.token}
                      type="button"
                      onClick={() =>
                        setForm((p) => ({
                          ...p,
                          pattern: `${p.pattern}${item.token}`,
                        }))
                      }
                      className="cursor-pointer rounded border border-border bg-background px-1.5 py-0.5 font-mono text-[11px] hover:border-primary hover:text-primary"
                      title={item.desc}
                    >
                      {item.token}
                    </button>
                  ))}
                </div>
                <p className="mt-1.5 text-xs text-muted-foreground">
                  模板必须包含 {'{seq}'} 或 {'{seq:1-12}'} 流水号占位符。
                </p>
              </AlertDescription>
            </Alert>

            {formPreview ? (
              <div
                data-testid="serial-form-preview"
                className="rounded-lg border border-sky-200 bg-sky-50/70 px-3.5 py-2.5 text-xs dark:border-sky-800/60 dark:bg-sky-950/30"
              >
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="font-medium text-sky-900 dark:text-sky-200">
                    预览结果：
                    <code className="ml-1.5 rounded bg-background px-1.5 py-0.5 font-mono text-sm font-semibold text-primary">
                      {formPreview.preview}
                    </code>
                  </span>
                  <span className="text-muted-foreground">
                    周期：{formPreview.period} / 序号：{formPreview.nextSeq}
                  </span>
                </div>
              </div>
            ) : null}

            {formError ? (
              <p className="text-xs font-medium text-destructive">{formError}</p>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setFormOpen(false)}
              >
                取消
              </Button>
              <Button type="submit" disabled={saveMutation.isPending}>
                {saveMutation.isPending ? '保存中...' : '保存'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <Dialog
        open={Boolean(previewTarget)}
        onOpenChange={(open) => {
          if (!open) {
            setPreviewTarget(null);
            setPreviewResult(null);
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>编号试算：{previewTarget?.name}</DialogTitle>
            <DialogDescription>
              编码 <code className="font-mono">{previewTarget?.code}</code> · 模板{' '}
              <code className="font-mono">{previewTarget?.pattern}</code>
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleModalPreview} className="space-y-4">
            <div className="space-y-1.5">
              <Label htmlFor="preview-seq-input">指定序号（可选）</Label>
              <Input
                id="preview-seq-input"
                type="number"
                min={1}
                step={1}
                value={previewSeqInput}
                onChange={(e) => setPreviewSeqInput(e.target.value)}
                placeholder="留空则按当前周期下一序号试算"
              />
            </div>

            {previewResult ? (
              <div
                data-testid="serial-modal-preview"
                className="space-y-1.5 rounded-lg border border-border bg-muted/40 p-3.5 text-sm"
              >
                <div className="text-xs text-muted-foreground">试算编号</div>
                <div className="font-mono text-lg font-bold text-primary">
                  {previewResult.preview}
                </div>
                <div className="flex items-center gap-3 text-xs text-muted-foreground">
                  <span>周期键：{previewResult.period}</span>
                  <span>序号：{previewResult.nextSeq}</span>
                  <span>重置：{previewResult.resetBy}</span>
                </div>
              </div>
            ) : null}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setPreviewTarget(null)}
              >
                关闭
              </Button>
              <Button type="submit" disabled={previewMutation.isPending}>
                <Sparkles className="h-4 w-4" />
                {previewMutation.isPending ? '试算中...' : '重新试算'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(deletingRule)}
        onOpenChange={(open) => !open && setDeletingRule(null)}
        title="确认删除编号规则？"
        description={
          deletingRule
            ? `确定要删除编号规则「${deletingRule.name} (${deletingRule.code})」吗？`
            : undefined
        }
        confirmText="确认删除"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deletingRule) {
            await deleteMutation.mutateAsync(deletingRule.id);
          }
        }}
      />
    </div>
  );
}
