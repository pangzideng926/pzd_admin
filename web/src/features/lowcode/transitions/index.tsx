import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowRight,
  GitBranch,
  History,
  List,
  Pencil,
  Plus,
  Power,
  RotateCcw,
  Search,
  Trash2,
  Workflow,
} from 'lucide-react';
import { toast } from 'sonner';
import { Auth, useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Badge, type BadgeProps } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { Input } from '@/components/ui/input';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import {
  PageStatus,
  TRANSITION_OVER_LIMIT_LABELS,
  TRANSITION_TRIGGER_MODE_LABELS,
  type TransitionListQuery,
  type TransitionRuleDto,
  type TransitionTriggerMode,
} from '@/shared/lowcode';
import { lowcodePagesApi } from '../api';
import { PushLogsTab } from './PushLogsTab';
import {
  TransitionGraphView,
  type TransitionConnectionDraft,
} from './TransitionGraphView';
import { TransitionRuleDrawer } from './TransitionRuleDrawer';
import { lowcodeTransitionsApi } from './api';
import { createDefaultTransitionRuleConfig, parseRuleConfig } from './utils';

const TRIGGER_BADGE_VARIANT: Record<
  TransitionTriggerMode,
  BadgeProps['variant']
> = {
  manualPull: 'info',
  convert: 'indigo',
  autoPush: 'purple',
  schedule: 'warning',
};

/**
 * 低代码单据流转配置与推单记录管理页面 (/lc/transitions)
 */
export default function LowCodeTransitionsPage() {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();

  const [activeTab, setActiveTab] = useState<'rules' | 'pushLogs'>('rules');
  const [viewMode, setViewMode] = useState<'list' | 'graph'>('list');
  const [keywordInput, setKeywordInput] = useState('');
  const [sourceFilter, setSourceFilter] = useState('');
  const [targetFilter, setTargetFilter] = useState('');
  const [enabledFilter, setEnabledFilter] = useState<string>('');

  const [appliedFilters, setAppliedFilters] = useState<
    Omit<TransitionListQuery, 'page' | 'pageSize'>
  >({});
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingRule, setEditingRule] = useState<TransitionRuleDto | null>(null);
  const [initialConnection, setInitialConnection] =
    useState<TransitionConnectionDraft | null>(null);
  const [deletingRule, setDeletingRule] = useState<TransitionRuleDto | null>(null);

  const canSelect = hasPermission('lowcode:transition:select');
  const canManageGraph =
    hasPermission('lowcode:transition:create') ||
    hasPermission('lowcode:transition:update');

  const publishedPagesQuery = useQuery({
    queryKey: ['lowcode-pages', 'published-all'],
    queryFn: () => lowcodePagesApi.all(PageStatus.Published),
    enabled: canSelect,
  });

  const pageOptions = useMemo(
    () =>
      (publishedPagesQuery.data ?? []).map((p) => ({
        label: `${p.name} (${p.code})`,
        value: p.code,
      })),
    [publishedPagesQuery.data],
  );

  const rulesQuery = useQuery({
    queryKey: ['lowcode-transitions', 'list', page, pageSize, appliedFilters],
    queryFn: () =>
      lowcodeTransitionsApi.list({
        page,
        pageSize,
        ...appliedFilters,
      }),
    enabled: canSelect,
  });

  const graphRulesQuery = useQuery({
    queryKey: ['lowcode-transitions', 'graph-all'],
    queryFn: () =>
      lowcodeTransitionsApi.list({
        page: 1,
        pageSize: 200,
      }),
    enabled: canSelect && viewMode === 'graph',
  });

  const toggleMutation = useMutation({
    mutationFn: (rule: TransitionRuleDto) => {
      const cfg =
        parseRuleConfig(rule) ?? {
          ...createDefaultTransitionRuleConfig(),
          code: rule.code,
          name: rule.name,
          sources: [{ page: rule.sourcePage, detail: 'items' }],
          target: { page: rule.targetPage, detail: 'items', slot: 'plan' },
        };
      const nextEnabled = !rule.enabled;
      return lowcodeTransitionsApi.update(rule.id, {
        config: { ...cfg, enabled: nextEnabled },
        enabled: nextEnabled,
        sort: rule.sort,
        description: rule.description ?? null,
      });
    },
    onSuccess: async (_, rule) => {
      toast.success(rule.enabled ? '流转规则已停用' : '流转规则已启用');
      await queryClient.invalidateQueries({ queryKey: ['lowcode-transitions'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => lowcodeTransitionsApi.remove(id),
    onSuccess: async () => {
      toast.success('流转规则已删除');
      setDeletingRule(null);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-transitions'] });
    },
  });

  const handleSearch = (e: React.FormEvent) => {
    e.preventDefault();
    setPage(1);
    setAppliedFilters({
      keyword: keywordInput.trim() || undefined,
      sourcePage: sourceFilter || undefined,
      targetPage: targetFilter || undefined,
      enabled:
        enabledFilter === 'true'
          ? true
          : enabledFilter === 'false'
            ? false
            : undefined,
    });
  };

  const handleReset = () => {
    setKeywordInput('');
    setSourceFilter('');
    setTargetFilter('');
    setEnabledFilter('');
    setPage(1);
    setAppliedFilters({});
  };

  const columns = useMemo<ColumnDef<TransitionRuleDto>[]>(
    () => [
      {
        accessorKey: 'code',
        header: '规则编码',
        cell: ({ row }) => (
          <span className="font-mono text-xs font-medium text-foreground">
            {row.original.code}
          </span>
        ),
      },
      {
        accessorKey: 'name',
        header: '规则名称',
        cell: ({ row }) => (
          <div className="space-y-0.5">
            <div className="text-sm font-medium text-foreground">
              {row.original.name}
            </div>
            {row.original.description ? (
              <div className="text-[11px] text-muted-foreground line-clamp-1">
                {row.original.description}
              </div>
            ) : null}
          </div>
        ),
      },
      {
        id: 'direction',
        header: '来源 → 目标',
        cell: ({ row }) => {
          const cfg = parseRuleConfig(row.original);
          const sourceNames =
            cfg?.sources && cfg.sources.length > 0
              ? cfg.sources.map((s) => `${s.page}.${s.detail}`).join(' / ')
              : row.original.sourcePage;
          const targetDesc = cfg?.target
            ? `${cfg.target.page}.${cfg.target.detail} (${cfg.target.slot})`
            : row.original.targetPage;
          return (
            <div className="flex flex-wrap items-center gap-1.5 font-mono text-xs">
              <Badge variant="outline">{sourceNames}</Badge>
              <ArrowRight className="h-3.5 w-3.5 text-muted-foreground" />
              <Badge variant="outline">{targetDesc}</Badge>
            </div>
          );
        },
      },
      {
        id: 'triggerMode',
        header: '触发模式',
        cell: ({ row }) => {
          const cfg = parseRuleConfig(row.original);
          const mode = cfg?.trigger?.mode ?? 'manualPull';
          const variant = TRIGGER_BADGE_VARIANT[mode] ?? 'secondary';
          const label = TRANSITION_TRIGGER_MODE_LABELS[mode] ?? mode;
          return (
            <div className="flex flex-wrap items-center gap-1">
              <Badge variant={variant}>{label}</Badge>
              {mode === 'autoPush' && cfg?.trigger?.on ? (
                <span className="font-mono text-[11px] text-muted-foreground">
                  @{cfg.trigger.on}
                </span>
              ) : null}
              {mode === 'schedule' && cfg?.trigger?.dateField ? (
                <span className="font-mono text-[11px] text-muted-foreground">
                  +{cfg.trigger.afterDays ?? 0}d
                </span>
              ) : null}
            </div>
          );
        },
      },
      {
        id: 'policy',
        header: '余量与策略',
        cell: ({ row }) => {
          const cfg = parseRuleConfig(row.original);
          const overMode = cfg?.overLimit?.mode ?? 'forbid';
          const overLabel = TRANSITION_OVER_LIMIT_LABELS[overMode] ?? overMode;
          const wbCount = cfg?.writebacks?.length ?? 0;
          return (
            <div className="flex flex-wrap items-center gap-1.5 text-xs">
              <Badge variant="secondary">{overLabel}</Badge>
              {cfg?.pool ? (
                <Badge variant="outline" className="font-mono text-[10px]">
                  pool:{cfg.pool}
                </Badge>
              ) : null}
              {wbCount > 0 ? (
                <span className="text-[11px] text-muted-foreground">
                  回写×{wbCount}
                </span>
              ) : null}
            </div>
          );
        },
      },
      {
        accessorKey: 'enabled',
        header: '启用状态',
        cell: ({ row }) =>
          row.original.enabled ? (
            <Badge variant="success">已启用</Badge>
          ) : (
            <Badge variant="secondary">已停用</Badge>
          ),
      },
      {
        id: 'actions',
        header: '操作',
        cell: ({ row }) => (
          <div className="flex items-center gap-1">
            <Auth code="lowcode:transition:update">
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                aria-label={`编辑 ${row.original.name}`}
                onClick={() => {
                  setEditingRule(row.original);
                  setInitialConnection(null);
                  setDrawerOpen(true);
                }}
              >
                <Pencil className="h-3.5 w-3.5" />
                编辑
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                aria-label={`${row.original.enabled ? '停用' : '启用'} ${row.original.name}`}
                disabled={toggleMutation.isPending}
                onClick={() => toggleMutation.mutate(row.original)}
              >
                <Power className="h-3.5 w-3.5" />
                {row.original.enabled ? '停用' : '启用'}
              </Button>
            </Auth>
            <Auth code="lowcode:transition:delete">
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs text-destructive hover:text-destructive"
                aria-label={`删除 ${row.original.name}`}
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
    [toggleMutation],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="单据流转配置"
        subtitle="统一管理跨单据选单拉取、按钮下推、自动推单、定时触发规则及自动推单执行日志。"
        actions={
          activeTab === 'rules' ? (
            <Auth code="lowcode:transition:create">
              <Button
                type="button"
                size="sm"
                onClick={() => {
                  setEditingRule(null);
                  setInitialConnection(null);
                  setDrawerOpen(true);
                }}
              >
                <Plus className="h-4 w-4" />
                新建流转规则
              </Button>
            </Auth>
          ) : null
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(val) => setActiveTab(val as 'rules' | 'pushLogs')}
      >
        <div className="flex flex-wrap items-center justify-between gap-2">
          <TabsList>
            <TabsTrigger value="rules" className="gap-1.5">
              <GitBranch className="h-3.5 w-3.5" />
              流转规则
            </TabsTrigger>
            <TabsTrigger value="pushLogs" className="gap-1.5">
              <History className="h-3.5 w-3.5" />
              推单执行记录
            </TabsTrigger>
          </TabsList>

          {activeTab === 'rules' ? (
            <div className="flex items-center gap-1 rounded-lg border border-border bg-card p-1">
              <Button
                type="button"
                size="sm"
                variant={viewMode === 'list' ? 'default' : 'ghost'}
                className="h-7 px-2.5 text-xs"
                onClick={() => setViewMode('list')}
              >
                <List className="h-3.5 w-3.5" />
                列表视图
              </Button>
              <Button
                type="button"
                size="sm"
                variant={viewMode === 'graph' ? 'default' : 'ghost'}
                className="h-7 px-2.5 text-xs"
                onClick={() => setViewMode('graph')}
              >
                <Workflow className="h-3.5 w-3.5" />
                流程图视图
              </Button>
            </div>
          ) : null}
        </div>

        <TabsContent value="rules" className="space-y-4">
          {viewMode === 'graph' ? (
            <TransitionGraphView
              rules={graphRulesQuery.data?.items ?? rulesQuery.data?.items ?? []}
              pages={publishedPagesQuery.data ?? []}
              loading={graphRulesQuery.isLoading}
              canManage={canManageGraph}
              onEditRule={(rule) => {
                setEditingRule(rule);
                setInitialConnection(null);
                setDrawerOpen(true);
              }}
              onCreateConnection={(conn) => {
                setEditingRule(null);
                setInitialConnection(conn);
                setDrawerOpen(true);
              }}
            />
          ) : (
            <>
              <form
                onSubmit={handleSearch}
                className="flex flex-wrap items-center gap-2 rounded-xl border border-border bg-card p-3.5"
              >
                <Input
                  aria-label="搜索流转规则"
                  className="h-9 w-52 text-xs"
                  placeholder="规则编码或名称关键字"
                  value={keywordInput}
                  onChange={(e) => setKeywordInput(e.target.value)}
                />
                <SimpleSelect
                  aria-label="按来源页筛选"
                  className="h-9 w-44 text-xs"
                  allowClear
                  clearLabel="全部来源页"
                  value={sourceFilter}
                  options={pageOptions}
                  onValueChange={setSourceFilter}
                />
                <SimpleSelect
                  aria-label="按目标页筛选"
                  className="h-9 w-44 text-xs"
                  allowClear
                  clearLabel="全部目标页"
                  value={targetFilter}
                  options={pageOptions}
                  onValueChange={setTargetFilter}
                />
                <SimpleSelect
                  aria-label="按启用状态筛选"
                  className="h-9 w-32 text-xs"
                  allowClear
                  clearLabel="全部状态"
                  value={enabledFilter}
                  options={[
                    { label: '已启用', value: 'true' },
                    { label: '已停用', value: 'false' },
                  ]}
                  onValueChange={setEnabledFilter}
                />
                <Button type="submit" size="sm" variant="secondary">
                  <Search className="h-3.5 w-3.5" />
                  查询
                </Button>
                <Button type="button" size="sm" variant="ghost" onClick={handleReset}>
                  <RotateCcw className="h-3.5 w-3.5" />
                  重置
                </Button>
              </form>

              <DataTable
                data={rulesQuery.data?.items ?? []}
                columns={columns}
                loading={rulesQuery.isLoading}
                page={page}
                pageSize={pageSize}
                total={rulesQuery.data?.total ?? 0}
                onPageChange={(nextPage, nextSize) => {
                  setPage(nextPage);
                  setPageSize(nextSize);
                }}
                emptyText="暂无单据流转规则，点击右上角“新建流转规则”开始配置"
              />
            </>
          )}
        </TabsContent>

        <TabsContent value="pushLogs">
          <PushLogsTab />
        </TabsContent>
      </Tabs>

      <TransitionRuleDrawer
        open={drawerOpen}
        editingRule={editingRule}
        initialConnection={initialConnection}
        onOpenChange={(nextOpen) => {
          setDrawerOpen(nextOpen);
          if (!nextOpen) {
            setInitialConnection(null);
          }
        }}
        onSaved={() => {
          void queryClient.invalidateQueries({ queryKey: ['lowcode-transitions'] });
        }}
      />

      <ConfirmDialog
        open={Boolean(deletingRule)}
        onOpenChange={(open) => {
          if (!open) setDeletingRule(null);
        }}
        title="确认删除流转规则？"
        description={
          deletingRule
            ? `确定删除流转规则「${deletingRule.name}」(${deletingRule.code})？删除后将不再参与单据流转与自动推单。`
            : undefined
        }
        confirmText="确认删除"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (!deletingRule) return;
          await deleteMutation.mutateAsync(deletingRule.id);
        }}
      />
    </div>
  );
}
