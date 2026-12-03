import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle,
  Lock,
  Menu as MenuIconLucide,
  Plus,
  Rocket,
  Save,
  Search,
  Settings2,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { menuApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card';
import { Checkbox } from '@/components/ui/checkbox';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { TreeSelect, type TreeNodeData } from '@/components/ui/tree-view';
import { MenuIcon } from '@/lib/icons';
import { cn } from '@/lib/utils';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  PageStatus,
  suggestFieldCode,
  toPhysicalColumnName,
  validateConfig,
  validateConfigAgainstSystemSource,
  type AuditMode,
  type AutoAuditConfig,
  type DetailTable,
  type DetailTableKind,
  type DrawerPlacement,
  type Field,
  type FieldPermissionMode,
  type MenuClientType,
  type OpenMode,
  type PageCategory,
  type PageConfig,
  type PageDto,
  type PageLayout,
  type PageStorageMode,
  type PageValidationError,
  type SystemFieldDescriptor,
  type SystemPageSourceDescriptor,
} from '@/shared/lowcode';
import { lowcodePagesApi, lowcodeSystemSourcesApi } from '../api';
import { ActionsTab } from './ActionsTab';
import { FieldEditor } from './FieldEditor';
import { FieldPermMatrixSection } from './FieldPermMatrixSection';
import { JsonLogicEditor } from './JsonLogicEditor';
import { PreviewTab } from './PreviewTab';
import { PrintsTab } from './PrintsTab';
import { PublishDialog } from './PublishDialog';
import { RulesTab } from './RulesTab';
import { SortableList } from './SortableList';
import { StatusFieldsSection } from './StatusFieldsSection';
import { TransitionsTab } from './TransitionsTab';
import {
  DETAIL_KIND_OPTIONS,
  PAGE_CATEGORY_OPTIONS,
  PAGE_STORAGE_OPTIONS,
  applySystemSourceToConfig,
  buildPreviewPermissionCodes,
  createDefaultDetailTable,
  createDefaultField,
  createDefaultPageConfig,
  makeUniqueCode,
  parseDraftConfig,
  syncBuiltinActionsForAudit,
} from './defaults';

function mapMenuTreeNodes(nodes: readonly MenuTreeNode[]): TreeNodeData[] {
  const result: TreeNodeData[] = [];
  for (const node of nodes) {
    if (node.type === MenuType.Button) {
      continue;
    }
    const children = node.children ? mapMenuTreeNodes(node.children) : [];
    result.push({
      key: node.id,
      label: node.title,
      searchText: node.title,
      ...(children.length > 0 ? { children } : {}),
    });
  }
  return result;
}

/** 低代码页面配置面板 */
export default function LowCodeConfigPage() {
  const queryClient = useQueryClient();

  const [keyword, setKeyword] = useState('');
  const [statusFilter, setStatusFilter] = useState<string>('');
  const [selectedPageId, setSelectedPageId] = useState<string | null>(null);
  const [isCreatingNew, setIsCreatingNew] = useState(false);
  const [config, setConfig] = useState<PageConfig>(() => createDefaultPageConfig());
  const [dirty, setDirty] = useState(false);
  const [validationErrors, setValidationErrors] = useState<PageValidationError[]>([]);
  const [draftFieldPermMatrix, setDraftFieldPermMatrix] = useState<
    Record<string, Record<string, FieldPermissionMode>>
  >({});

  const [activeTab, setActiveTab] = useState('basic');
  const [selectedHeaderFieldIdx, setSelectedHeaderFieldIdx] = useState<number>(0);
  const [newHeaderFieldLabel, setNewHeaderFieldLabel] = useState('');
  const [selectedDetailIdx, setSelectedDetailIdx] = useState<number>(0);
  const [selectedDetailFieldIdx, setSelectedDetailFieldIdx] = useState<number>(0);
  const [newDetailFieldLabel, setNewDetailFieldLabel] = useState('');

  const [publishOpen, setPublishOpen] = useState(false);
  const [publishTargetPage, setPublishTargetPage] = useState<PageDto | null>(null);
  const [previewedSignature, setPreviewedSignature] = useState<string | null>(null);

  const pagesQuery = useQuery({
    queryKey: ['lowcode-pages', 'list', keyword, statusFilter],
    queryFn: () =>
      lowcodePagesApi.page({
        page: 1,
        pageSize: 100,
        keyword: keyword.trim() || undefined,
        status: statusFilter !== '' ? Number(statusFilter) : undefined,
      }),
  });

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'lowcode-config'],
    queryFn: () => menuApi.tree(),
    staleTime: 60 * 1000,
  });

  const pageItems = useMemo(() => pagesQuery.data?.items ?? [], [pagesQuery.data]);
  const selectedPage = useMemo(
    () => pageItems.find((item) => item.id === selectedPageId) ?? null,
    [pageItems, selectedPageId],
  );
  const isPublished = !isCreatingNew && selectedPage?.status === PageStatus.Published;
  const hasEditorOpen = isCreatingNew || Boolean(selectedPage);

  const systemSourcesQuery = useQuery({
    queryKey: ['lowcode', 'system-sources'],
    queryFn: () => lowcodeSystemSourcesApi.list(),
    enabled:
      hasEditorOpen &&
      (config.basic.storage === 'system' || Boolean(config.basic.systemSource)),
    staleTime: 60 * 1000,
  });

  const systemSources = useMemo(
    () => systemSourcesQuery.data ?? [],
    [systemSourcesQuery.data],
  );

  const selectedSystemSource = useMemo<SystemPageSourceDescriptor | null>(() => {
    if (config.basic.storage !== 'system' || !config.basic.systemSource) {
      return null;
    }
    return (
      systemSources.find((s) => s.code === config.basic.systemSource) ?? null
    );
  }, [config.basic.storage, config.basic.systemSource, systemSources]);

  const isSystemStorage = config.basic.storage === 'system';
  const isSystemPageLocked = !isCreatingNew && isSystemStorage;
  const isSystemMetaLocked = isSystemStorage && (Boolean(config.basic.systemSource) || !isCreatingNew);
  const currentDraftSignature = useMemo(() => JSON.stringify(config), [config]);
  const hasPreviewedCurrentDraft = !isSystemStorage || previewedSignature === currentDraftSignature;

  const handleTabChange = (nextTab: string) => {
    setActiveTab(nextTab);
    if (nextTab === 'preview' && hasEditorOpen) {
      setPreviewedSignature(currentDraftSignature);
    }
  };

  const sysHeaderFieldMap = useMemo(() => {
    const map = new Map<string, SystemFieldDescriptor>();
    for (const f of selectedSystemSource?.headerFields ?? []) {
      map.set(f.code.toLowerCase(), f);
    }
    return map;
  }, [selectedSystemSource]);

  const sysDetailFieldsByCode = useMemo(() => {
    const map = new Map<string, Map<string, SystemFieldDescriptor>>();
    if (!selectedSystemSource) return map;
    for (const dt of selectedSystemSource.detailTables ?? []) {
      const fMap = new Map<string, SystemFieldDescriptor>();
      const declared =
        selectedSystemSource.detailFieldsByTable?.[dt.code] ?? dt.fields ?? [];
      for (const f of declared) {
        fMap.set(f.code.toLowerCase(), f);
      }
      map.set(dt.code.toLowerCase(), fMap);
    }
    return map;
  }, [selectedSystemSource]);

  const menuTreeNodes = useMemo(
    () => mapMenuTreeNodes(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const updateConfigState = (updater: (prev: PageConfig) => PageConfig) => {
    setConfig((prev) => updater(prev));
    setDirty(true);
    setValidationErrors([]);
  };

  const handleSelectPage = async (item: PageDto) => {
    setIsCreatingNew(false);
    setSelectedPageId(item.id);
    setConfig(parseDraftConfig(item));
    setPreviewedSignature(null);
    setDirty(false);
    setValidationErrors([]);
    setDraftFieldPermMatrix({});
    setSelectedHeaderFieldIdx(0);
    setSelectedDetailIdx(0);
    setSelectedDetailFieldIdx(0);
  };

  const handleStartCreate = () => {
    setIsCreatingNew(true);
    setSelectedPageId(null);
    setConfig(createDefaultPageConfig());
    setPreviewedSignature(null);
    setDirty(true);
    setValidationErrors([]);
    setDraftFieldPermMatrix({});
    setActiveTab('basic');
    setSelectedHeaderFieldIdx(0);
    setSelectedDetailIdx(0);
    setSelectedDetailFieldIdx(0);
  };

  const saveMutation = useMutation({
    mutationFn: async (targetConfig: PageConfig) => {
      if (isCreatingNew || !selectedPageId) {
        return lowcodePagesApi.create({ config: targetConfig });
      }
      return lowcodePagesApi.update(selectedPageId, { config: targetConfig });
    },
    onSuccess: async (saved) => {
      setIsCreatingNew(false);
      setSelectedPageId(saved.id);
      setConfig(parseDraftConfig(saved));
      setDirty(false);
      setValidationErrors([]);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-pages'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => lowcodePagesApi.remove(id),
    onSuccess: async () => {
      toast.success('页面已删除');
      setSelectedPageId(null);
      setIsCreatingNew(false);
      setDirty(false);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-pages'] });
    },
  });

  const runFullValidation = (target: PageConfig): PageValidationError[] => {
    const errors = validateConfig(target);
    if (target.basic.storage === 'system' && selectedSystemSource) {
      errors.push(
        ...validateConfigAgainstSystemSource(target, selectedSystemSource),
      );
    }
    return errors;
  };

  const handleSaveDraft = async (): Promise<PageDto | null> => {
    const errors = runFullValidation(config);
    if (errors.length > 0) {
      setValidationErrors(errors);
      toast.error(`配置存在 ${errors.length} 项校验错误，请修正后再保存`);
      return null;
    }
    try {
      const saved = await saveMutation.mutateAsync(config);
      toast.success('草稿保存成功');
      return saved;
    } catch {
      return null;
    }
  };

  const handleOpenPublish = async () => {
    const errors = runFullValidation(config);
    if (errors.length > 0) {
      setValidationErrors(errors);
      toast.error(`配置存在 ${errors.length} 项校验错误，请修正后再发布`);
      return;
    }

    if (isSystemStorage && !hasPreviewedCurrentDraft) {
      handleTabChange('preview');
      toast.info('修改系统内置页面后，请先在“预览”页签确认效果再发布');
      return;
    }

    let target = selectedPage;
    if (isCreatingNew || dirty || !target) {
      try {
        target = await saveMutation.mutateAsync(config);
        if (isSystemStorage) {
          setPreviewedSignature(JSON.stringify(parseDraftConfig(target)));
        }
      } catch {
        return;
      }
    }

    setPublishTargetPage(target);
    setPublishOpen(true);
  };

  // 单头字段操作
  const headerFields = config.header.fields;
  const activeHeaderField = headerFields[selectedHeaderFieldIdx] ?? null;

  const handleAddHeaderField = () => {
    const label = newHeaderFieldLabel.trim() || `新字段${headerFields.length + 1}`;
    const existingCodes = new Set(headerFields.map((f) => f.code));
    const newField = createDefaultField(label, existingCodes);
    updateConfigState((prev) => ({
      ...prev,
      header: {
        ...prev.header,
        fields: [...prev.header.fields, newField],
      },
    }));
    setSelectedHeaderFieldIdx(headerFields.length);
    setNewHeaderFieldLabel('');
  };

  const handleUpdateHeaderField = (idx: number, nextField: Field) => {
    updateConfigState((prev) => ({
      ...prev,
      header: {
        ...prev.header,
        fields: prev.header.fields.map((f, i) => (i === idx ? nextField : f)),
      },
    }));
  };

  const handleRemoveHeaderField = (idx: number) => {
    updateConfigState((prev) => ({
      ...prev,
      header: {
        ...prev.header,
        fields: prev.header.fields.filter((_, i) => i !== idx),
      },
    }));
    setSelectedHeaderFieldIdx((prev) => Math.max(0, Math.min(prev, headerFields.length - 2)));
  };

  // 明细表及字段操作
  const details = config.details;
  const activeDetail: DetailTable | null = details[selectedDetailIdx] ?? null;
  const activeDetailFields = activeDetail?.fields ?? [];
  const activeDetailField = activeDetailFields[selectedDetailFieldIdx] ?? null;

  const handleAddDetailTable = () => {
    const existingCodes = new Set(details.map((d) => d.code));
    const nextDetail = createDefaultDetailTable(details.length + 1, existingCodes);
    updateConfigState((prev) => ({
      ...prev,
      basic: {
        ...prev.basic,
        layout: 'masterDetail',
      },
      details: [...prev.details, nextDetail],
    }));
    setSelectedDetailIdx(details.length);
    setSelectedDetailFieldIdx(0);
  };

  const handleUpdateDetail = (idx: number, nextDetail: DetailTable) => {
    updateConfigState((prev) => ({
      ...prev,
      details: prev.details.map((d, i) => (i === idx ? nextDetail : d)),
    }));
  };

  const handleRemoveDetail = (idx: number) => {
    updateConfigState((prev) => ({
      ...prev,
      details: prev.details.filter((_, i) => i !== idx),
    }));
    setSelectedDetailIdx((prev) => Math.max(0, Math.min(prev, details.length - 2)));
    setSelectedDetailFieldIdx(0);
  };

  const handleAddDetailField = () => {
    if (!activeDetail) return;
    const label =
      newDetailFieldLabel.trim() || `明细字段${activeDetail.fields.length + 1}`;
    const existingCodes = new Set(activeDetail.fields.map((f) => f.code));
    const newField = createDefaultField(label, existingCodes);
    handleUpdateDetail(selectedDetailIdx, {
      ...activeDetail,
      fields: [...activeDetail.fields, newField],
    });
    setSelectedDetailFieldIdx(activeDetail.fields.length);
    setNewDetailFieldLabel('');
  };

  const permissionPreview = useMemo(
    () => buildPreviewPermissionCodes(config),
    [config],
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="低代码页面配置"
        subtitle="配置单头、明细表、菜单权限与发布版本，发布后自动建表并生成运行时入口"
      />

      <div className="grid grid-cols-1 gap-4 lg:grid-cols-12">
        {/* 左侧页面列表卡片 */}
        <Card className="lg:col-span-4 xl:col-span-3">
          <CardHeader className="space-y-3 border-b border-border pb-3">
            <div className="flex items-center justify-between gap-2">
              <CardTitle className="text-base">页面列表</CardTitle>
              <Auth code="lowcode:page:create">
                <Button type="button" size="sm" onClick={handleStartCreate}>
                  <Plus className="h-3.5 w-3.5" />
                  新建页面
                </Button>
              </Auth>
            </div>
            <div className="space-y-2">
              <div className="relative">
                <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
                <Input
                  aria-label="搜索页面"
                  placeholder="搜索编码或名称..."
                  value={keyword}
                  onChange={(e) => setKeyword(e.target.value)}
                  className="h-8 pl-8 text-xs"
                />
              </div>
              <SimpleSelect
                aria-label="状态筛选"
                className="h-8 text-xs"
                allowClear
                clearLabel="全部状态"
                placeholder="全部状态"
                value={statusFilter}
                onValueChange={setStatusFilter}
                options={[
                  { label: '草稿', value: String(PageStatus.Draft) },
                  { label: '已发布', value: String(PageStatus.Published) },
                ]}
              />
            </div>
          </CardHeader>

          <CardContent className="p-2.5">
            {pagesQuery.isLoading ? (
              <div className="py-10 text-center text-xs text-muted-foreground">
                正在加载页面列表...
              </div>
            ) : pageItems.length === 0 ? (
              <div className="py-10 text-center text-xs text-muted-foreground">
                暂无匹配的页面配置，点击上方“新建页面”开始创建。
              </div>
            ) : (
              <div className="space-y-1.5" role="list" aria-label="低代码页面列表">
                {pageItems.map((item) => {
                  const active = !isCreatingNew && selectedPageId === item.id;
                  return (
                    <button
                      key={item.id}
                      type="button"
                      onClick={() => void handleSelectPage(item)}
                      className={cn(
                        'flex w-full cursor-pointer flex-col gap-1 rounded-lg border px-3 py-2.5 text-left transition-colors',
                        active
                          ? 'border-primary bg-primary/5 shadow-2xs'
                          : 'border-border bg-card hover:bg-muted/50',
                      )}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="truncate text-sm font-medium text-foreground">
                          {item.name}
                        </span>
                        <Badge
                          variant={
                            item.status === PageStatus.Published
                              ? 'success'
                              : 'secondary'
                          }
                          className="shrink-0 text-[10px]"
                        >
                          {item.status === PageStatus.Published ? '已发布' : '草稿'}
                        </Badge>
                      </div>
                      <div className="flex items-center justify-between text-xs text-muted-foreground">
                        <code className="truncate font-mono">{item.code}</code>
                        <span className="tabular-nums">
                          v{item.publishedVersion}
                        </span>
                      </div>
                    </button>
                  );
                })}
              </div>
            )}
          </CardContent>
        </Card>

        {/* 右侧编辑面板 */}
        <Card className="lg:col-span-8 xl:col-span-9" aria-label="页面配置面板">
          {!hasEditorOpen ? (
            <CardContent className="flex min-h-[420px] flex-col items-center justify-center gap-3 text-center">
              <Settings2 className="h-10 w-10 text-muted-foreground/40" />
              <div className="space-y-1">
                <h2 className="text-base font-semibold text-foreground">
                  请选择或新建低代码页面
                </h2>
                <p className="text-sm text-muted-foreground">
                  从左侧列表选择一个页面进行编辑，或点击“新建页面”创建一个新模型。
                </p>
              </div>
            </CardContent>
          ) : (
            <>
              <CardHeader className="border-b border-border pb-3">
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <div className="flex flex-wrap items-center gap-2">
                    <CardTitle className="text-base">
                      {isCreatingNew
                        ? '新建低代码页面'
                        : config.basic.name || selectedPage?.name || '编辑页面'}
                    </CardTitle>
                    <Badge variant={isPublished ? 'success' : 'secondary'}>
                      {isPublished ? '已发布' : '草稿'}
                    </Badge>
                    {!isCreatingNew && selectedPage ? (
                      <Badge variant="info" className="tabular-nums">
                        v{selectedPage.publishedVersion}
                      </Badge>
                    ) : null}
                    {dirty ? (
                      <Badge variant="warning">未保存</Badge>
                    ) : null}
                  </div>

                  <div className="flex flex-wrap items-center gap-2">
                    <Auth code="lowcode:page:update">
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        disabled={saveMutation.isPending}
                        onClick={() => void handleSaveDraft()}
                      >
                        <Save className="h-3.5 w-3.5" />
                        {saveMutation.isPending ? '保存中...' : '保存草稿'}
                      </Button>
                    </Auth>
                    <Auth code="lowcode:page:other">
                      <Button
                        type="button"
                        size="sm"
                        disabled={saveMutation.isPending}
                        onClick={() => void handleOpenPublish()}
                      >
                        <Rocket className="h-3.5 w-3.5" />
                        发布
                      </Button>
                    </Auth>
                    {!isCreatingNew && selectedPage ? (
                      <Auth code="lowcode:page:delete">
                        {isSystemPageLocked ? (
                          <Button
                            type="button"
                            variant="ghost"
                            size="sm"
                            disabled
                            title="系统内置页面不允许删除"
                            className="text-muted-foreground"
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                            删除
                          </Button>
                        ) : (
                          <ConfirmDialog
                            title={`确认删除页面“${selectedPage.name}”吗？`}
                            description="删除后该页面将不再出现在配置列表中。"
                            confirmText="确认删除"
                            onConfirm={async () => {
                              await deleteMutation.mutateAsync(selectedPage.id);
                            }}
                            trigger={
                              <Button
                                type="button"
                                variant="ghost"
                                size="sm"
                                className="text-destructive hover:bg-destructive/10 hover:text-destructive"
                              >
                                <Trash2 className="h-3.5 w-3.5" />
                                删除
                              </Button>
                            }
                          />
                        )}
                      </Auth>
                    ) : null}
                  </div>
                </div>
                {config.basic.code ? (
                  <CardDescription>
                    页面编码：<code className="font-mono">{config.basic.code}</code>
                  </CardDescription>
                ) : null}
              </CardHeader>

              <CardContent className="space-y-4 pt-4">
                {isSystemStorage ? (
                  <Alert variant="info">
                    <Lock className="h-4 w-4" />
                    <AlertTitle>系统内置页面锁定说明</AlertTitle>
                    <AlertDescription>
                      系统内置页面：关键基础配置、系统明细表及全部系统字段已锁定不可删除；可调整字段标签/展示或新增{' '}
                      <code className="font-mono">ext_</code> 扩展字段，修改后需先预览再发布。
                    </AlertDescription>
                  </Alert>
                ) : null}

                {validationErrors.length > 0 ? (
                  <Alert variant="destructive">
                    <AlertCircle className="h-4 w-4" />
                    <AlertTitle>配置校验未通过 ({validationErrors.length})</AlertTitle>
                    <AlertDescription>
                      <ul className="mt-1 list-disc space-y-0.5 pl-4 text-xs">
                        {validationErrors.slice(0, 6).map((err, idx) => (
                          <li key={`${err.code}-${err.path}-${idx}`}>
                            [{err.path}] {err.message}
                          </li>
                        ))}
                      </ul>
                    </AlertDescription>
                  </Alert>
                ) : null}

                <Tabs value={activeTab} onValueChange={handleTabChange}>
                  <TabsList className="flex h-auto w-full flex-wrap justify-start gap-1">
                    <TabsTrigger value="basic">基本信息</TabsTrigger>
                    <TabsTrigger value="header">
                      单头 ({config.header.fields.length})
                    </TabsTrigger>
                    <TabsTrigger value="details">
                      单身 ({config.details.length})
                    </TabsTrigger>
                    <TabsTrigger value="actions">
                      操作 ({config.actions.length})
                    </TabsTrigger>
                    <TabsTrigger value="prints">
                      打印 ({config.prints.length})
                    </TabsTrigger>
                    <TabsTrigger value="rules">
                      校验规则 ({config.rules.length})
                    </TabsTrigger>
                    <TabsTrigger value="transitions">流转</TabsTrigger>
                    <TabsTrigger value="menu">菜单与权限</TabsTrigger>
                    <TabsTrigger value="preview">预览</TabsTrigger>
                  </TabsList>

                  {/* Tab 1: 基本信息 */}
                  <TabsContent value="basic" className="space-y-4">
                    <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                      <div className="space-y-1.5">
                        <Label htmlFor="basic-name">
                          页面名称 <span className="text-destructive">*</span>
                        </Label>
                        <Input
                          id="basic-name"
                          aria-label="页面名称"
                          placeholder="例如：采购订单"
                          value={config.basic.name}
                          onChange={(e) => {
                            const nextName = e.target.value;
                            updateConfigState((prev) => {
                              const prevSuggested = suggestFieldCode(prev.basic.name);
                              const shouldSuggest =
                                !isPublished &&
                                (!prev.basic.code ||
                                  prev.basic.code === prevSuggested ||
                                  prev.basic.code === 'field');
                              return {
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  name: nextName,
                                  code: shouldSuggest
                                    ? suggestFieldCode(nextName)
                                    : prev.basic.code,
                                },
                              };
                            });
                          }}
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-code">
                          页面编码 <span className="text-destructive">*</span>
                          {isSystemPageLocked ? (
                            <span className="ml-1.5 text-xs text-muted-foreground">
                              （系统内置不可修改）
                            </span>
                          ) : isPublished ? (
                            <span className="ml-1.5 text-xs text-muted-foreground">
                              （已发布不可修改）
                            </span>
                          ) : null}
                        </Label>
                        <Input
                          id="basic-code"
                          aria-label="页面编码"
                          placeholder="例如：purchase_order"
                          readOnly={isPublished || isSystemPageLocked}
                          disabled={isPublished || isSystemPageLocked}
                          value={config.basic.code}
                          onChange={(e) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: { ...prev.basic, code: e.target.value },
                            }))
                          }
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-category">单据身份 (category)</Label>
                        <SimpleSelect
                          id="basic-category"
                          aria-label="单据身份"
                          disabled={isSystemMetaLocked}
                          value={config.basic.category ?? 'business'}
                          onValueChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                category: val as PageCategory,
                              },
                            }))
                          }
                          options={PAGE_CATEGORY_OPTIONS.map((o) => ({
                            label: o.label,
                            value: o.value,
                          }))}
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-storage">
                          存储方式 (storage)
                          {isPublished ? (
                            <span className="ml-1.5 text-xs text-muted-foreground">
                              （已发布不可修改）
                            </span>
                          ) : null}
                        </Label>
                        <SimpleSelect
                          id="basic-storage"
                          aria-label="存储方式"
                          disabled={isPublished || isSystemPageLocked}
                          value={config.basic.storage ?? 'auto'}
                          onValueChange={(val) => {
                            const nextStorage = val as PageStorageMode;
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                storage: nextStorage,
                                systemSource:
                                  nextStorage === 'system'
                                    ? prev.basic.systemSource
                                    : undefined,
                              },
                            }));
                          }}
                          options={PAGE_STORAGE_OPTIONS.map((o) => ({
                            label: o.label,
                            value: o.value,
                          }))}
                        />
                      </div>

                      {isSystemStorage ? (
                        <div className="space-y-1.5 sm:col-span-2">
                          <Label htmlFor="basic-system-source">
                            绑定系统数据源 (systemSource){' '}
                            <span className="text-destructive">*</span>
                            {isPublished ? (
                              <span className="ml-1.5 text-xs text-muted-foreground">
                                （已发布不可修改）
                              </span>
                            ) : null}
                          </Label>
                          <SimpleSelect
                            id="basic-system-source"
                            aria-label="系统数据源"
                            disabled={isPublished || isSystemPageLocked}
                            placeholder={
                              systemSourcesQuery.isLoading
                                ? '正在加载系统数据源...'
                                : '请选择系统数据源'
                            }
                            value={config.basic.systemSource ?? ''}
                            onValueChange={(sourceCode) => {
                              const matched = systemSources.find(
                                (s) => s.code === sourceCode,
                              );
                              if (matched) {
                                updateConfigState((prev) =>
                                  applySystemSourceToConfig(prev, matched),
                                );
                                setSelectedHeaderFieldIdx(0);
                                setSelectedDetailIdx(0);
                                setSelectedDetailFieldIdx(0);
                              } else {
                                updateConfigState((prev) => ({
                                  ...prev,
                                  basic: {
                                    ...prev.basic,
                                    systemSource: sourceCode || undefined,
                                  },
                                }));
                              }
                            }}
                            options={[
                              ...(config.basic.systemSource &&
                              !systemSources.some(
                                (s) => s.code === config.basic.systemSource,
                              )
                                ? [
                                    {
                                      label: config.basic.systemSource,
                                      value: config.basic.systemSource,
                                    },
                                  ]
                                : []),
                              ...systemSources.map((s) => ({
                                label: `${s.name} (${s.code} · ${s.headerTable})`,
                                value: s.code,
                              })),
                            ]}
                          />
                          {selectedSystemSource ? (
                            <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-muted/20 px-3 py-2 text-xs text-muted-foreground">
                              <span>
                                主表：<code className="font-mono">{selectedSystemSource.headerTable}</code>
                              </span>
                              <span>·</span>
                              <span>
                                明细表：{selectedSystemSource.detailTables.length} 张
                              </span>
                              <span>·</span>
                              <span>
                                允许动作：{selectedSystemSource.allowedActions.length} 项
                              </span>
                            </div>
                          ) : null}
                        </div>
                      ) : null}

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-layout">布局模式</Label>
                        <SimpleSelect
                          id="basic-layout"
                          aria-label="布局模式"
                          disabled={isSystemMetaLocked}
                          value={config.basic.layout}
                          onValueChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                layout: val as PageLayout,
                              },
                            }))
                          }
                          options={[
                            { label: '单表 (single)', value: 'single' },
                            { label: '主从表 (masterDetail)', value: 'masterDetail' },
                          ]}
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-audit">审核模式</Label>
                        <SimpleSelect
                          id="basic-audit"
                          aria-label="审核模式"
                          disabled={isSystemMetaLocked}
                          value={config.basic.audit}
                          onValueChange={(val) => {
                            const nextAudit = val as AuditMode;
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                audit: nextAudit,
                              },
                              actions: syncBuiltinActionsForAudit(
                                prev.actions,
                                nextAudit,
                              ),
                            }));
                          }}
                          options={[
                            { label: '无审核流程 (none)', value: 'none' },
                            { label: '确认与审核 (confirmAudit)', value: 'confirmAudit' },
                          ]}
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-auto-audit">保存即审核 (autoAudit)</Label>
                        <SimpleSelect
                          id="basic-auto-audit"
                          aria-label="保存即审核"
                          value={
                            typeof config.basic.autoAudit === 'object' &&
                            config.basic.autoAudit !== null
                              ? 'param'
                              : config.basic.autoAudit === true
                                ? 'always'
                                : 'off'
                          }
                          onValueChange={(val) => {
                            let nextAutoAudit: AutoAuditConfig | undefined;
                            if (val === 'always') {
                              nextAutoAudit = true;
                            } else if (val === 'param') {
                              nextAutoAudit = {
                                param:
                                  typeof config.basic.autoAudit === 'object' &&
                                  config.basic.autoAudit !== null
                                    ? config.basic.autoAudit.param
                                    : '',
                              };
                            } else {
                              nextAutoAudit = undefined;
                            }
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                autoAudit: nextAutoAudit,
                              },
                            }));
                          }}
                          options={[
                            { label: '关闭 (false)', value: 'off' },
                            { label: '恒开启 (true)', value: 'always' },
                            { label: '绑定系统参数 ({ param })', value: 'param' },
                          ]}
                        />
                      </div>

                      {typeof config.basic.autoAudit === 'object' &&
                      config.basic.autoAudit !== null ? (
                        <div className="space-y-1.5">
                          <Label htmlFor="basic-auto-audit-param">
                            自动审核参数键 (autoAudit.param)
                          </Label>
                          <Input
                            id="basic-auto-audit-param"
                            aria-label="自动审核参数键"
                            placeholder="例如：po.auto_audit"
                            value={config.basic.autoAudit.param}
                            onChange={(e) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  autoAudit: { param: e.target.value },
                                },
                              }))
                            }
                          />
                        </div>
                      ) : null}

                      <div className="space-y-1.5">
                        <Label htmlFor="basic-open-mode">详情打开方式</Label>
                        <SimpleSelect
                          id="basic-open-mode"
                          aria-label="详情打开方式"
                          value={config.basic.openMode}
                          onValueChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              basic: {
                                ...prev.basic,
                                openMode: val as OpenMode,
                                drawer:
                                  val === 'drawer'
                                    ? prev.basic.drawer ?? {
                                        placement: 'right',
                                        size: 60,
                                      }
                                    : prev.basic.drawer,
                              },
                            }))
                          }
                          options={[
                            { label: '抽屉弹窗 (drawer)', value: 'drawer' },
                            { label: '路由标签页 (tab)', value: 'tab' },
                          ]}
                        />
                      </div>
                    </div>

                    {config.basic.openMode === 'drawer' ? (
                      <div className="grid grid-cols-1 gap-4 rounded-lg border border-border bg-muted/20 p-3.5 sm:grid-cols-2">
                        <div className="space-y-1.5">
                          <Label htmlFor="basic-drawer-placement">抽屉弹出方向</Label>
                          <SimpleSelect
                            id="basic-drawer-placement"
                            aria-label="抽屉弹出方向"
                            value={config.basic.drawer?.placement ?? 'right'}
                            onValueChange={(val) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  drawer: {
                                    placement: val as DrawerPlacement,
                                    size: prev.basic.drawer?.size ?? 60,
                                  },
                                },
                              }))
                            }
                            options={[
                              { label: '右侧 (right)', value: 'right' },
                              { label: '左侧 (left)', value: 'left' },
                              { label: '顶部 (top)', value: 'top' },
                              { label: '底部 (bottom)', value: 'bottom' },
                            ]}
                          />
                        </div>

                        <div className="space-y-1.5">
                          <Label htmlFor="basic-drawer-size">
                            抽屉尺寸百分比 (10-100%)
                          </Label>
                          <Input
                            id="basic-drawer-size"
                            aria-label="抽屉尺寸百分比"
                            type="number"
                            min={10}
                            max={100}
                            value={config.basic.drawer?.size ?? 60}
                            onChange={(e) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  drawer: {
                                    placement: prev.basic.drawer?.placement ?? 'right',
                                    size: Number(e.target.value) || 60,
                                  },
                                },
                              }))
                            }
                          />
                        </div>
                      </div>
                    ) : null}

                    <div className="rounded-lg border border-border bg-muted/20 p-3.5 space-y-2.5">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div>
                          <div className="text-xs font-semibold text-foreground">
                            列表合计行默认设置
                          </div>
                          <p className="text-[11px] text-muted-foreground">
                            设定该页面在列表底部是否默认显示“本页合计 / 全部合计”（用户在运行时列表的列设置中可按个人需要覆盖）
                          </p>
                        </div>
                      </div>
                      <div className="flex flex-wrap items-center gap-6 pt-0.5">
                        <label className="inline-flex cursor-pointer items-center gap-2 text-xs font-medium">
                          <Switch
                            aria-label="默认显示本页合计"
                            checked={config.basic.showPageSummary !== false}
                            onCheckedChange={(checked) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  showPageSummary: checked === true,
                                },
                              }))
                            }
                          />
                          <span>显示本页合计</span>
                        </label>
                        <label className="inline-flex cursor-pointer items-center gap-2 text-xs font-medium">
                          <Switch
                            aria-label="默认显示全部合计"
                            checked={config.basic.showTotalSummary !== false}
                            onCheckedChange={(checked) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                basic: {
                                  ...prev.basic,
                                  showTotalSummary: checked === true,
                                },
                              }))
                            }
                          />
                          <span>显示全部合计（关闭后默认跳过后端全表聚合 SQL）</span>
                        </label>
                      </div>
                    </div>

                    <div className="space-y-2 rounded-xl border border-border bg-muted/20 p-3.5">
                      <div className="space-y-0.5">
                        <div className="text-xs font-semibold text-foreground">
                          执行进度完工判定公式 (progress.done)
                        </div>
                        <p className="text-[11px] text-muted-foreground">
                          可选：配置单据自动标记为完工状态的 JSON Logic 条件表达式
                        </p>
                      </div>
                      <JsonLogicEditor
                        key={`basic-progress-${selectedPageId ?? (isCreatingNew ? 'new' : 'none')}`}
                        idPrefix="basic-progress-done"
                        mode="condition"
                        allowClear
                        value={config.basic.progress?.done}
                        headerFields={config.header.fields}
                        details={config.details}
                        statusFields={config.statusFields}
                        onChange={(done) =>
                          updateConfigState((prev) => ({
                            ...prev,
                            basic: {
                              ...prev.basic,
                              progress: done !== undefined ? { done } : undefined,
                            },
                          }))
                        }
                      />
                    </div>

                    <StatusFieldsSection
                      config={config}
                      systemSource={selectedSystemSource}
                      onChange={updateConfigState}
                    />

                    <div className="space-y-1.5">
                      <Label htmlFor="basic-description">页面描述</Label>
                      <Textarea
                        id="basic-description"
                        rows={3}
                        placeholder="请输入业务页面用途说明"
                        value={config.basic.description ?? ''}
                        onChange={(e) =>
                          updateConfigState((prev) => ({
                            ...prev,
                            basic: { ...prev.basic, description: e.target.value },
                          }))
                        }
                      />
                    </div>
                  </TabsContent>

                  {/* Tab 2: 单头 */}
                  <TabsContent value="header" className="space-y-4">
                    {/* 栅格列数与分组设置 */}
                    <div className="grid grid-cols-1 gap-4 rounded-lg border border-border bg-muted/20 p-3.5 md:grid-cols-3">
                      <div className="space-y-1.5">
                        <Label htmlFor="header-columns" className="text-xs">
                          表单栅格列数 (1-4)
                        </Label>
                        <SimpleSelect
                          id="header-columns"
                          aria-label="表单栅格列数"
                          value={String(config.header.columns)}
                          onValueChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              header: {
                                ...prev.header,
                                columns: Number(val) as 1 | 2 | 3 | 4,
                              },
                            }))
                          }
                          options={[
                            { label: '1 列', value: '1' },
                            { label: '2 列', value: '2' },
                            { label: '3 列', value: '3' },
                            { label: '4 列', value: '4' },
                          ]}
                        />
                      </div>

                      <div className="space-y-2 md:col-span-2">
                        <div className="flex items-center justify-between">
                          <span className="text-xs font-medium text-foreground">
                            表单分组 (groups)
                          </span>
                          <Button
                            type="button"
                            variant="outline"
                            size="sm"
                            className="h-7 px-2 text-xs"
                            onClick={() => {
                              const existing = new Set(
                                (config.header.groups ?? []).map((g) => g.code),
                              );
                              const nextIdx = (config.header.groups?.length ?? 0) + 1;
                              const code = makeUniqueCode(`group_${nextIdx}`, existing);
                              updateConfigState((prev) => ({
                                ...prev,
                                header: {
                                  ...prev.header,
                                  groups: [
                                    ...(prev.header.groups ?? []),
                                    { code, title: `分组${nextIdx}` },
                                  ],
                                },
                              }));
                            }}
                          >
                            <Plus className="h-3 w-3" />
                            添加分组
                          </Button>
                        </div>
                        {(config.header.groups ?? []).length === 0 ? (
                          <p className="text-xs text-muted-foreground">
                            暂无分组，所有单头字段将在默认区域展示。
                          </p>
                        ) : (
                          <div className="space-y-1.5">
                            {(config.header.groups ?? []).map((group, gIdx) => (
                              <div key={gIdx} className="flex items-center gap-2">
                                <Input
                                  aria-label={`分组标题 ${gIdx + 1}`}
                                  value={group.title}
                                  placeholder="分组标题"
                                  className="h-7 text-xs"
                                  onChange={(e) =>
                                    updateConfigState((prev) => ({
                                      ...prev,
                                      header: {
                                        ...prev.header,
                                        groups: (prev.header.groups ?? []).map((g, i) =>
                                          i === gIdx ? { ...g, title: e.target.value } : g,
                                        ),
                                      },
                                    }))
                                  }
                                />
                                <Input
                                  aria-label={`分组编码 ${gIdx + 1}`}
                                  value={group.code}
                                  placeholder="分组编码"
                                  className="h-7 font-mono text-xs"
                                  onChange={(e) =>
                                    updateConfigState((prev) => ({
                                      ...prev,
                                      header: {
                                        ...prev.header,
                                        groups: (prev.header.groups ?? []).map((g, i) =>
                                          i === gIdx ? { ...g, code: e.target.value } : g,
                                        ),
                                      },
                                    }))
                                  }
                                />
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="icon-sm"
                                  className="h-7 w-7 shrink-0 text-destructive"
                                  aria-label={`删除分组 ${group.title}`}
                                  onClick={() =>
                                    updateConfigState((prev) => ({
                                      ...prev,
                                      header: {
                                        ...prev.header,
                                        groups: (prev.header.groups ?? []).filter(
                                          (_, i) => i !== gIdx,
                                        ),
                                      },
                                    }))
                                  }
                                >
                                  <Trash2 className="h-3.5 w-3.5" />
                                </Button>
                              </div>
                            ))}
                          </div>
                        )}
                      </div>
                    </div>

                    {/* 单头字段列表 + 右侧属性编辑器 */}
                    <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
                      <div className="space-y-2.5 xl:col-span-5">
                        <div className="flex items-center gap-1.5">
                          <Input
                            aria-label="新增单头字段名称"
                            placeholder="输入字段名称，如：采购单号"
                            className="h-8 text-xs"
                            value={newHeaderFieldLabel}
                            onChange={(e) => setNewHeaderFieldLabel(e.target.value)}
                            onKeyDown={(e) => {
                              if (e.key === 'Enter') {
                                handleAddHeaderField();
                              }
                            }}
                          />
                          <Button
                            type="button"
                            size="sm"
                            className="shrink-0"
                            onClick={handleAddHeaderField}
                          >
                            <Plus className="h-3.5 w-3.5" />
                            添加字段
                          </Button>
                        </div>

                        <SortableList
                          items={headerFields.map((f, idx) => ({
                            id: `${idx}:${f.code}`,
                            field: f,
                            idx,
                          }))}
                          onReorder={(reordered) => {
                            const nextFields = reordered.map((r) => r.field);
                            updateConfigState((prev) => ({
                              ...prev,
                              header: { ...prev.header, fields: nextFields },
                            }));
                            setSelectedHeaderFieldIdx(0);
                          }}
                          renderItem={(item, idx, dragHandle) => {
                            const selected = selectedHeaderFieldIdx === idx;
                            const isSys =
                              isSystemStorage &&
                              sysHeaderFieldMap.has(item.field.code.toLowerCase());
                            return (
                              <div
                                className={cn(
                                  'flex items-center gap-1.5 rounded-lg border px-2 py-1.5 transition-colors',
                                  selected
                                    ? 'border-primary bg-primary/5'
                                    : 'border-border bg-card hover:bg-muted/40',
                                )}
                              >
                                {dragHandle}
                                <button
                                  type="button"
                                  className="min-w-0 flex-1 cursor-pointer text-left"
                                  onClick={() => setSelectedHeaderFieldIdx(idx)}
                                >
                                  <div className="flex flex-wrap items-center gap-1.5">
                                    <span className="truncate text-xs font-medium text-foreground">
                                      {item.field.label || '未命名字段'}
                                    </span>
                                    {isSystemStorage ? (
                                      <Badge
                                        variant={isSys ? 'info' : 'purple'}
                                        className="px-1 py-0 text-[10px]"
                                      >
                                        {isSys ? (
                                          <>
                                            <Lock className="mr-0.5 inline h-2.5 w-2.5" />
                                            系统字段
                                          </>
                                        ) : (
                                          '扩展列 (ext_)'
                                        )}
                                      </Badge>
                                    ) : null}
                                  </div>
                                  <div className="truncate font-mono text-[11px] text-muted-foreground">
                                    {isSystemStorage && !isSys
                                      ? toPhysicalColumnName(item.field.code, true)
                                      : item.field.code}{' '}
                                    · {item.field.control}
                                  </div>
                                </button>
                                <Button
                                  type="button"
                                  variant="ghost"
                                  size="icon-sm"
                                  className="h-6 w-6 shrink-0 text-destructive"
                                  disabled={isSys}
                                  title={isSys ? '系统内置字段已锁定，不可删除' : undefined}
                                  aria-label={`删除单头字段 ${item.field.label}`}
                                  onClick={() => handleRemoveHeaderField(idx)}
                                >
                                  <Trash2 className="h-3 w-3" />
                                </Button>
                              </div>
                            );
                          }}
                        />
                      </div>

                      <div className="rounded-xl border border-border bg-card p-3.5 xl:col-span-7">
                        {activeHeaderField ? (
                          <FieldEditor
                            key={`header-${selectedHeaderFieldIdx}`}
                            field={activeHeaderField}
                            scope="header"
                            groups={config.header.groups}
                            pageConfig={config}
                            isSystemStorage={isSystemStorage}
                            systemField={
                              isSystemStorage
                                ? (sysHeaderFieldMap.get(
                                    activeHeaderField.code.toLowerCase(),
                                  ) ?? null)
                                : null
                            }
                            onChange={(nextField) =>
                              handleUpdateHeaderField(selectedHeaderFieldIdx, nextField)
                            }
                          />
                        ) : (
                          <div className="py-12 text-center text-xs text-muted-foreground">
                            请先添加或选择一个单头字段以编辑属性
                          </div>
                        )}
                      </div>
                    </div>
                  </TabsContent>

                  {/* Tab 3: 单身（明细表） */}
                  <TabsContent value="details" className="space-y-4">
                    <div className="grid grid-cols-1 gap-4 xl:grid-cols-12">
                      {/* 左侧明细表列表（支持拖拽排序） */}
                      <div className="space-y-2.5 xl:col-span-4">
                        <div className="flex items-center justify-between">
                          <span className="text-xs font-semibold text-foreground">
                            明细表列表
                          </span>
                          <Button
                            type="button"
                            size="sm"
                            variant="outline"
                            onClick={handleAddDetailTable}
                          >
                            <Plus className="h-3.5 w-3.5" />
                            添加明细表
                          </Button>
                        </div>

                        {details.length === 0 ? (
                          <div className="rounded-lg border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
                            暂无明细表，点击“添加明细表”创建子表。
                          </div>
                        ) : (
                          <SortableList
                            items={details.map((d, idx) => ({
                              id: `${idx}:${d.code}`,
                              detail: d,
                              idx,
                            }))}
                            onReorder={(reordered) => {
                              updateConfigState((prev) => ({
                                ...prev,
                                details: reordered.map((r) => r.detail),
                              }));
                              setSelectedDetailIdx(0);
                            }}
                            renderItem={(item, idx, dragHandle) => {
                              const selected = selectedDetailIdx === idx;
                              return (
                                <div
                                  className={cn(
                                    'flex items-center gap-1.5 rounded-lg border px-2 py-2',
                                    selected
                                      ? 'border-primary bg-primary/5'
                                      : 'border-border bg-card hover:bg-muted/40',
                                  )}
                                >
                                  {dragHandle}
                                  <button
                                    type="button"
                                    className="min-w-0 flex-1 cursor-pointer text-left"
                                    onClick={() => {
                                      setSelectedDetailIdx(idx);
                                      setSelectedDetailFieldIdx(0);
                                    }}
                                  >
                                    <div className="truncate text-xs font-medium text-foreground">
                                      {item.detail.title}
                                    </div>
                                    <div className="truncate font-mono text-[11px] text-muted-foreground">
                                      {item.detail.code} · {item.detail.fields.length} 字段
                                    </div>
                                  </button>
                                  <Button
                                    type="button"
                                    variant="ghost"
                                    size="icon-sm"
                                    className="h-6 w-6 shrink-0 text-destructive"
                                    disabled={isSystemStorage && sysDetailFieldsByCode.has(item.detail.code.toLowerCase())}
                                    title={isSystemStorage && sysDetailFieldsByCode.has(item.detail.code.toLowerCase()) ? '系统明细表不可删除' : undefined}
                                    aria-label={`删除明细表 ${item.detail.title}`}
                                    onClick={() => handleRemoveDetail(idx)}
                                  >
                                    <Trash2 className="h-3 w-3" />
                                  </Button>
                                </div>
                              );
                            }}
                          />
                        )}
                      </div>

                      {/* 右侧选中明细表配置 + 明细字段拖拽编辑 */}
                      <div className="space-y-4 xl:col-span-8">
                        {!activeDetail ? (
                          <div className="rounded-xl border border-dashed border-border py-14 text-center text-xs text-muted-foreground">
                            请选择或添加一张明细表进行配置
                          </div>
                        ) : (
                          <>
                            <div className="space-y-3 rounded-xl border border-border bg-muted/20 p-3.5">
                              <div className="grid grid-cols-1 gap-3 sm:grid-cols-4">
                                <div className="space-y-1">
                                  <Label htmlFor="detail-title" className="text-xs">
                                    明细表标题
                                  </Label>
                                  <Input
                                    id="detail-title"
                                    value={activeDetail.title}
                                    onChange={(e) => {
                                      const nextTitle = e.target.value;
                                      const prevSuggested = suggestFieldCode(
                                        activeDetail.title,
                                      );
                                      const autoCode =
                                        !isSystemStorage &&
                                        (!activeDetail.code ||
                                          activeDetail.code === prevSuggested);
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        title: nextTitle,
                                        code: autoCode
                                          ? suggestFieldCode(nextTitle)
                                          : activeDetail.code,
                                      });
                                    }}
                                  />
                                </div>

                                <div className="space-y-1">
                                  <Label htmlFor="detail-code" className="text-xs">
                                    明细表编码
                                  </Label>
                                  <Input
                                    id="detail-code"
                                    readOnly={
                                      isSystemStorage &&
                                      sysDetailFieldsByCode.has(
                                        activeDetail.code.toLowerCase(),
                                      )
                                    }
                                    disabled={
                                      isSystemStorage &&
                                      sysDetailFieldsByCode.has(
                                        activeDetail.code.toLowerCase(),
                                      )
                                    }
                                    value={activeDetail.code}
                                    onChange={(e) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        code: e.target.value,
                                      })
                                    }
                                  />
                                </div>

                                <div className="space-y-1">
                                  <Label htmlFor="detail-kind" className="text-xs">
                                    明细表类型 (kind)
                                  </Label>
                                  <SimpleSelect
                                    id="detail-kind"
                                    aria-label="明细表类型"
                                    value={activeDetail.kind ?? 'edit'}
                                    onValueChange={(val) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        kind: val as DetailTableKind,
                                      })
                                    }
                                    options={DETAIL_KIND_OPTIONS.map((o) => ({
                                      label: o.label,
                                      value: o.value,
                                    }))}
                                  />
                                </div>

                                <div className="space-y-1">
                                  <Label htmlFor="detail-min-rows" className="text-xs">
                                    最少行数 (minRows)
                                  </Label>
                                  <Input
                                    id="detail-min-rows"
                                    type="number"
                                    min={0}
                                    value={activeDetail.minRows ?? 0}
                                    onChange={(e) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        minRows: Number(e.target.value) || 0,
                                      })
                                    }
                                  />
                                </div>
                              </div>

                              <div className="flex flex-wrap items-center gap-6">
                                <label className="flex items-center gap-2 text-xs font-medium">
                                  <Switch
                                    aria-label="允许新增行"
                                    checked={activeDetail.allowAdd}
                                    onCheckedChange={(allowAdd) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        allowAdd,
                                      })
                                    }
                                  />
                                  <span>允许新增行</span>
                                </label>
                                <label className="flex items-center gap-2 text-xs font-medium">
                                  <Switch
                                    aria-label="允许删除行"
                                    checked={activeDetail.allowDelete}
                                    onCheckedChange={(allowDelete) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        allowDelete,
                                      })
                                    }
                                  />
                                  <span>允许删除行</span>
                                </label>
                                <label className="flex items-center gap-2 text-xs font-medium">
                                  <Switch
                                    aria-label="默认保留空行"
                                    checked={activeDetail.blankRow !== false}
                                    onCheckedChange={(blankRow) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        blankRow,
                                      })
                                    }
                                  />
                                  <span>默认保留空行 (blankRow)</span>
                                </label>
                              </div>

                              {activeDetail.fields.length > 0 ? (
                                <div className="space-y-1.5">
                                  <span className="text-xs font-medium text-foreground">
                                    行内唯一组合键 (uniqueBy)
                                  </span>
                                  <div className="flex flex-wrap gap-3">
                                    {activeDetail.fields.map((df) => {
                                      const checked = (
                                        activeDetail.uniqueBy ?? []
                                      ).includes(df.code);
                                      return (
                                        <label
                                          key={df.code}
                                          className="inline-flex cursor-pointer items-center gap-1.5 text-xs"
                                        >
                                          <Checkbox
                                            checked={checked}
                                            onCheckedChange={(isChecked) => {
                                              const prevSet = new Set(
                                                activeDetail.uniqueBy ?? [],
                                              );
                                              if (isChecked === true) {
                                                prevSet.add(df.code);
                                              } else {
                                                prevSet.delete(df.code);
                                              }
                                              handleUpdateDetail(selectedDetailIdx, {
                                                ...activeDetail,
                                                uniqueBy: Array.from(prevSet),
                                              });
                                            }}
                                          />
                                          <span>
                                            {df.label} ({df.code})
                                          </span>
                                        </label>
                                      );
                                    })}
                                  </div>
                                </div>
                              ) : null}
                            </div>

                            <div className="grid grid-cols-1 gap-4 lg:grid-cols-12">
                              <div className="space-y-2 lg:col-span-5">
                                <div className="flex items-center gap-1.5">
                                  <Input
                                    aria-label="新增明细字段名称"
                                    placeholder="明细字段名称"
                                    className="h-8 text-xs"
                                    value={newDetailFieldLabel}
                                    onChange={(e) =>
                                      setNewDetailFieldLabel(e.target.value)
                                    }
                                    onKeyDown={(e) => {
                                      if (e.key === 'Enter') {
                                        handleAddDetailField();
                                      }
                                    }}
                                  />
                                  <Button
                                    type="button"
                                    size="sm"
                                    onClick={handleAddDetailField}
                                  >
                                    <Plus className="h-3.5 w-3.5" />
                                    添加
                                  </Button>
                                </div>

                                <SortableList
                                  items={activeDetailFields.map((f, idx) => ({
                                    id: `${selectedDetailIdx}:${idx}:${f.code}`,
                                    field: f,
                                    idx,
                                  }))}
                                  onReorder={(reordered) => {
                                    handleUpdateDetail(selectedDetailIdx, {
                                      ...activeDetail,
                                      fields: reordered.map((r) => r.field),
                                    });
                                    setSelectedDetailFieldIdx(0);
                                  }}
                                  renderItem={(item, idx, dragHandle) => {
                                    const selected = selectedDetailFieldIdx === idx;
                                    const sysDetailMap = sysDetailFieldsByCode.get(
                                      activeDetail.code.toLowerCase(),
                                    );
                                    const isSys =
                                      isSystemStorage &&
                                      Boolean(
                                        sysDetailMap?.has(item.field.code.toLowerCase()),
                                      );
                                    return (
                                      <div
                                        className={cn(
                                          'flex items-center gap-1.5 rounded-lg border px-2 py-1.5',
                                          selected
                                            ? 'border-primary bg-primary/5'
                                            : 'border-border bg-card hover:bg-muted/40',
                                        )}
                                      >
                                        {dragHandle}
                                        <button
                                          type="button"
                                          className="min-w-0 flex-1 cursor-pointer text-left"
                                          onClick={() => setSelectedDetailFieldIdx(idx)}
                                        >
                                          <div className="flex flex-wrap items-center gap-1.5">
                                            <span className="truncate text-xs font-medium text-foreground">
                                              {item.field.label || '未命名字段'}
                                            </span>
                                            {isSystemStorage ? (
                                              <Badge
                                                variant={isSys ? 'info' : 'purple'}
                                                className="px-1 py-0 text-[10px]"
                                              >
                                                {isSys ? (
                                                  <>
                                                    <Lock className="mr-0.5 inline h-2.5 w-2.5" />
                                                    系统字段
                                                  </>
                                                ) : (
                                                  '扩展列 (ext_)'
                                                )}
                                              </Badge>
                                            ) : null}
                                          </div>
                                          <div className="truncate font-mono text-[11px] text-muted-foreground">
                                            {isSystemStorage && !isSys
                                              ? toPhysicalColumnName(item.field.code, true)
                                              : item.field.code}{' '}
                                            · {item.field.control}
                                          </div>
                                        </button>
                                        <Button
                                          type="button"
                                          variant="ghost"
                                          size="icon-sm"
                                          className="h-6 w-6 shrink-0 text-destructive"
                                          disabled={isSys}
                                          title={isSys ? '系统内置字段已锁定，不可删除' : undefined}
                                          aria-label={`删除明细字段 ${item.field.label}`}
                                          onClick={() => {
                                            const nextFields =
                                              activeDetail.fields.filter(
                                                (_, i) => i !== idx,
                                              );
                                            handleUpdateDetail(selectedDetailIdx, {
                                              ...activeDetail,
                                              fields: nextFields,
                                              uniqueBy: (
                                                activeDetail.uniqueBy ?? []
                                              ).filter((c) => c !== item.field.code),
                                            });
                                            setSelectedDetailFieldIdx((prev) =>
                                              Math.max(0, Math.min(prev, nextFields.length - 1)),
                                            );
                                          }}
                                        >
                                          <Trash2 className="h-3 w-3" />
                                        </Button>
                                      </div>
                                    );
                                  }}
                                />
                              </div>

                              <div className="rounded-xl border border-border bg-card p-3.5 lg:col-span-7">
                                {activeDetailField ? (
                                  <FieldEditor
                                    key={`detail-${selectedDetailIdx}-${selectedDetailFieldIdx}`}
                                    field={activeDetailField}
                                    scope="detail"
                                    pageConfig={config}
                                    currentDetailCode={activeDetail.code}
                                    isSystemStorage={isSystemStorage}
                                    systemField={
                                      isSystemStorage
                                        ? (sysDetailFieldsByCode
                                            .get(activeDetail.code.toLowerCase())
                                            ?.get(activeDetailField.code.toLowerCase()) ??
                                            null)
                                        : null
                                    }
                                    onChange={(nextField) =>
                                      handleUpdateDetail(selectedDetailIdx, {
                                        ...activeDetail,
                                        fields: activeDetail.fields.map((f, i) =>
                                          i === selectedDetailFieldIdx ? nextField : f,
                                        ),
                                      })
                                    }
                                  />
                                ) : (
                                  <div className="py-12 text-center text-xs text-muted-foreground">
                                    请选择或添加一个明细字段以编辑属性
                                  </div>
                                )}
                              </div>
                            </div>
                          </>
                        )}
                      </div>
                    </div>
                  </TabsContent>

                  {/* Tab 4: 菜单与权限 */}
                  <TabsContent value="menu" className="space-y-4">
                    <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                      <div className="space-y-1.5">
                        <Label>上级菜单 (parentId)</Label>
                        <TreeSelect
                          nodes={menuTreeNodes}
                          value={
                            config.menu.parentId && config.menu.parentId !== '0'
                              ? config.menu.parentId
                              : null
                          }
                          placeholder="默认挂载到“低代码平台”目录下"
                          disabled={menuTreeQuery.isLoading}
                          onChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              menu: {
                                ...prev.menu,
                                parentId: val || '0',
                              },
                            }))
                          }
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="menu-icon">菜单图标</Label>
                        <div className="flex items-center gap-2">
                          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md border border-input bg-muted/30">
                            <MenuIcon name={config.menu.icon} className="h-4 w-4 text-primary" />
                          </div>
                          <Input
                            id="menu-icon"
                            value={config.menu.icon ?? ''}
                            placeholder="例如：TableOutlined 或 ShoppingCartOutlined"
                            onChange={(e) =>
                              updateConfigState((prev) => ({
                                ...prev,
                                menu: { ...prev.menu, icon: e.target.value },
                              }))
                            }
                          />
                        </div>
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="menu-sort">显示排序</Label>
                        <Input
                          id="menu-sort"
                          type="number"
                          value={config.menu.sort}
                          onChange={(e) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              menu: {
                                ...prev.menu,
                                sort: Number(e.target.value) || 0,
                              },
                            }))
                          }
                        />
                      </div>

                      <div className="space-y-1.5">
                        <Label htmlFor="menu-client">适用终端 (client)</Label>
                        <SimpleSelect
                          id="menu-client"
                          aria-label="适用终端"
                          value={config.menu.client}
                          onValueChange={(val) =>
                            updateConfigState((prev) => ({
                              ...prev,
                              menu: {
                                ...prev.menu,
                                client: val as MenuClientType,
                              },
                            }))
                          }
                          options={[
                            { label: 'Web 端 (Web)', value: 'Web' },
                            { label: '移动端 (Mobile)', value: 'Mobile' },
                            { label: '全端通用 (All)', value: 'All' },
                          ]}
                        />
                      </div>
                    </div>

                    <div className="space-y-2 rounded-xl border border-border bg-muted/20 p-4">
                      <div className="flex items-center gap-2">
                        <MenuIconLucide className="h-4 w-4 text-primary" />
                        <span className="text-sm font-semibold text-foreground">
                          自动生成的权限标识（只读）
                        </span>
                      </div>
                      <p className="text-xs text-muted-foreground">
                        页面发布时将自动同步路由 <code className="font-mono">/lc/{config.basic.code || '{code}'}</code> 及以下菜单与按钮权限码：
                      </p>
                      <div className="grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-3">
                        {permissionPreview.map((perm) => (
                          <div
                            key={perm.code}
                            className="flex items-center justify-between gap-2 rounded-lg border border-border bg-background px-3 py-2 text-xs"
                          >
                            <code className="truncate font-mono text-foreground">
                              {perm.code}
                            </code>
                            <Badge variant="outline" className="shrink-0">
                              {perm.label}
                            </Badge>
                          </div>
                        ))}
                      </div>
                    </div>

                    <FieldPermMatrixSection
                      selectedPageId={selectedPageId}
                      isCreatingNew={isCreatingNew}
                      dirtyConfig={dirty}
                      draftMatrix={draftFieldPermMatrix}
                      onDraftMatrixChange={setDraftFieldPermMatrix}
                    />
                  </TabsContent>

                  {/* Tab 4: 操作 */}
                  <TabsContent value="actions">
                    <ActionsTab
                      config={config}
                      systemSource={selectedSystemSource}
                      onChange={updateConfigState}
                    />
                  </TabsContent>

                  {/* Tab 5: 打印 */}
                  <TabsContent value="prints">
                    <PrintsTab
                      selectedPageId={selectedPageId}
                      config={config}
                      onChange={updateConfigState}
                    />
                  </TabsContent>

                  {/* Tab 6: 校验规则 */}
                  <TabsContent value="rules">
                    <RulesTab
                      config={config}
                      systemSource={selectedSystemSource}
                      onChange={updateConfigState}
                    />
                  </TabsContent>

                  {/* Tab 7: 流转 */}
                  <TabsContent value="transitions">
                    <TransitionsTab
                      config={config}
                      onNavigateTab={(tab) => handleTabChange(tab)}
                    />
                  </TabsContent>

                  {/* Tab 8: 预览 */}
                  <TabsContent value="preview">
                    <PreviewTab
                      key={selectedPageId ?? (isCreatingNew ? 'new' : 'empty')}
                      selectedPageId={selectedPageId}
                      isCreatingNew={isCreatingNew}
                      config={config}
                      draftMatrix={draftFieldPermMatrix}
                    />
                  </TabsContent>
                </Tabs>
              </CardContent>
            </>
          )}
        </Card>
      </div>

      {/* 发布预览与二次确认弹窗 */}
      <PublishDialog
        key={publishTargetPage?.id ?? 'closed'}
        open={publishOpen}
        pageId={publishTargetPage?.id ?? null}
        pageName={publishTargetPage?.name || config.basic.name || ''}
        requirePreview={isSystemStorage}
        hasPreviewed={hasPreviewedCurrentDraft}
        onClose={() => {
          setPublishOpen(false);
          setPublishTargetPage(null);
        }}
        onPublished={async (published) => {
          toast.success(`页面「${published.name}」发布成功`);
          setPublishOpen(false);
          setPublishTargetPage(null);
          setSelectedPageId(published.id);
          setConfig(parseDraftConfig(published));
          setPreviewedSignature(null);
          setDirty(false);
          await queryClient.invalidateQueries({ queryKey: ['lowcode-pages'] });
        }}
      />
    </div>
  );
}
