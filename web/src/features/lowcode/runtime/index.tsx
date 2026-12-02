import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import {
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
} from '@tanstack/react-query';
import type {
  ColumnOrderState,
  ColumnPinningState,
  ColumnSizingState,
  VisibilityState,
} from '@tanstack/react-table';
import dayjs from 'dayjs';
import {
  AlertCircle,
  ChevronDown,
  Download,
  Eye,
  FileSpreadsheet,
  FileWarning,
  Filter,
  GitBranch,
  History,
  Loader2,
  Paperclip,
  Pencil,
  Plus,
  Printer,
  RefreshCw,
  ShieldAlert,
  Trash2,
  Upload,
} from 'lucide-react';
import { useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuthStore } from '@/app/stores/authStore';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { PageHeader } from '@/components/ui/page-header';
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from '@/components/ui/popover';
import { RadioGroup, RadioGroupItem } from '@/components/ui/radio-group';
import { SimpleSelect } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { TableCell, TableFooter, TableRow } from '@/components/ui/table';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import type { PrintDataRecord, PrintTemplateDto } from '@/features/print/types';
import {
  SELECTION_CONTROLS,
  normalizePageConfig,
  parseAttachmentValue,
  type BatchActionResult,
  type Field,
  type FieldPermissionMode,
  type PageAction,
  type PageConfig,
  type RuleWarningAckItem,
} from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeCondition,
  type RuntimeOptionItem,
  type RuntimeRecord,
} from '../api';
import { ColumnSettingsPopover } from './ColumnSettingsPopover';
import { DocTraceDrawer } from './DocTraceDrawer';
import { ExpandedDetailTabs } from './ExpandedDetailTabs';
import { importApi } from './importAuditApi';
import { ImportLogsDrawer } from './ImportLogsDrawer';
import { ImportWizardDialog } from './ImportWizardDialog';
import { QuerySchemeBar, type BuiltinSchemeKey } from './QuerySchemeBar';
import { QuickFilterBuilder } from './QuickFilterBuilder';
import { RecordChangeLogDrawer } from './RecordChangeLogDrawer';
import {
  ActionButtonWithTooltip,
  ActionInputDialog,
  AuditStatusDropdownButton,
  BatchActionResultDialog,
  CustomActionsDropdownButton,
  OverrideReasonDialog,
  PrintDropdownButton,
  WarningAckDialog,
} from './RuntimeActionMenus';
import { RuntimeDetailView } from './RuntimeDetailView';
import { TransferConfirmActionDialog } from './TransferConfirmDialog';
import { isTransferConfirmAction } from './transferConfirmUtils';
import {
  columnsApi,
  convertDocument,
  deleteRecordsWithPipeline,
  executeBatchAction,
  executeSingleAction,
  runtimeStep2Api,
  schemesApi,
  triggerBlobDownload,
  type RuntimeActionExecuteRequest,
  type SourceLinkInput,
  type UserColumnItemDto,
  type UserSchemeDto,
} from './runtimeApi';
import {
  buildOpenPagePrefill,
  buildQuickDateRange,
  computeDetailSummary,
  deserializeConditionsToRows,
  evaluateActionGate,
  extractSubmitError,
  formatDecimalDisplay,
  formatSummaryValue,
  getDocStatusMeta,
  getHeaderFieldPermission,
  getRecordDocStatus,
  getStatusFieldBadgeProps,
  isBatchActionResult,
  isConvertResponse,
  isRecordAuditLocked,
  mergeColumnSettings,
  parseSchemeQueryJson,
  resolveActionPromptSpec,
  resolveDataSourceParams,
  resolveRecordProgressMeta,
  resolveRuntimeRoute,
  serializeQuickFilterRows,
  SYSTEM_LIST_COLUMNS,
  type ColumnSettingMeta,
  type QuickFilterDraftRow,
  type QuickFilterOptionField,
} from './runtimeUtils';
import { useRuntimePrintTemplates } from './useRuntimePrintTemplates';

export interface LowCodeRuntimePageProps {
  onPrint?: (context: { code: string; ids: string[] }) => void;
}

function renderListCell(
  field: Field,
  value: unknown,
  optionLabelMap: ReadonlyMap<string, string>,
): ReactNode {
  if (value === null || value === undefined || value === '') {
    return <span className="text-muted-foreground">-</span>;
  }

  if (field.control === 'attachment') {
    const items = parseAttachmentValue(value);
    if (items.length === 0) {
      return <span className="text-muted-foreground">-</span>;
    }
    const namesText = items.map((item) => item.name).join('、');
    return (
      <div className="flex max-w-56 items-center gap-1.5" title={namesText}>
        <Badge variant="secondary" className="shrink-0 gap-1 tabular-nums">
          <Paperclip className="h-3 w-3" />
          {items.length} 个附件
        </Badge>
        <span className="truncate text-xs text-muted-foreground">
          {namesText}
        </span>
      </div>
    );
  }

  if (field.control === 'switch' || field.dataType === 'bool') {
    const boolVal =
      typeof value === 'boolean'
        ? value
        : value === 1 || value === '1' || value === 'true';
    return (
      <Badge variant={boolVal ? 'success' : 'secondary'}>
        {boolVal ? '是' : '否'}
      </Badge>
    );
  }

  if (SELECTION_CONTROLS.has(field.control) && field.source) {
    const values = Array.isArray(value)
      ? value.map(String)
      : typeof value === 'string' && value.startsWith('[')
        ? (() => {
            try {
              const parsed = JSON.parse(value);
              return Array.isArray(parsed) ? parsed.map(String) : [value];
            } catch {
              return [value];
            }
          })()
        : [String(value)];

    return (
      <div className="flex flex-wrap items-center gap-1">
        {values.map((val) => (
          <Badge key={val} variant="secondary">
            {optionLabelMap.get(val) ?? val}
          </Badge>
        ))}
      </div>
    );
  }

  if (field.control === 'date' || field.dataType === 'date') {
    if (typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
      return <span className="tabular-nums">{value}</span>;
    }
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid() ? parsed.format('YYYY-MM-DD') : String(value)}
      </span>
    );
  }

  if (field.control === 'datetime' || field.dataType === 'datetime') {
    const parsed = dayjs(String(value));
    return (
      <span className="tabular-nums">
        {parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : String(value)}
      </span>
    );
  }

  if (field.control === 'money' || field.dataType === 'decimal') {
    const num = Number(value);
    if (Number.isFinite(num)) {
      return (
        <span className="tabular-nums">{formatDecimalDisplay(num, field)}</span>
      );
    }
  }

  return (
    <span className="line-clamp-2" title={String(value)}>
      {String(value)}
    </span>
  );
}

const ListFieldOptionMapContext = createContext<
  ReadonlyMap<string, RuntimeOptionItem[]>
>(new Map());

function RuntimeBusinessCell({
  field,
  fieldIdx,
  showDocStatusCol,
  rowOriginal,
}: {
  field: Field;
  fieldIdx: number;
  showDocStatusCol: boolean;
  rowOriginal: RuntimeRecord;
}) {
  const optionMap = useContext(ListFieldOptionMapContext);
  const labelMap = useMemo(() => {
    const opts = optionMap.get(field.code) ?? [];
    return new Map(opts.map((o) => [String(o.value), o.label]));
  }, [optionMap, field.code]);
  const content = renderListCell(field, rowOriginal[field.code], labelMap);
  const showInlineHold =
    fieldIdx === 0 && !showDocStatusCol && Boolean(rowOriginal.isHeld);
  const showInlineNoSource =
    fieldIdx === 0 && !showDocStatusCol && Boolean(rowOriginal.noSource);
  if (showInlineHold || showInlineNoSource) {
    const holdTitle =
      typeof rowOriginal.holdReason === 'string' &&
      rowOriginal.holdReason.trim()
        ? `单据已挂起：${rowOriginal.holdReason.trim()}`
        : '单据已挂起';
    return (
      <div className="flex flex-wrap items-center gap-1.5">
        {content}
        {showInlineHold ? (
          <Badge variant="destructive" title={holdTitle}>
            已挂起
          </Badge>
        ) : null}
        {showInlineNoSource ? <Badge variant="warning">无源</Badge> : null}
      </div>
    );
  }
  return <>{content}</>;
}

function ColumnHeaderFilterPopover({
  field,
  activeValue,
  options,
  onApply,
  onClear,
}: {
  field: Field;
  activeValue: string;
  options: RuntimeOptionItem[];
  onApply: (val: string) => void;
  onClear: () => void;
}) {
  const [open, setOpen] = useState(false);
  const [draft, setDraft] = useState(activeValue);
  const isActive = activeValue.trim().length > 0;

  return (
    <Popover
      open={open}
      onOpenChange={(next) => {
        setOpen(next);
        if (next) {
          setDraft(activeValue);
        }
      }}
    >
      <PopoverTrigger asChild>
        <button
          type="button"
          aria-label={`列筛选 ${field.label}`}
          onClick={(e) => e.stopPropagation()}
          className={`inline-flex h-5 w-5 cursor-pointer items-center justify-center rounded hover:bg-muted ${
            isActive ? 'text-primary' : 'text-muted-foreground/70'
          }`}
        >
          <Filter className="h-3 w-3" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="start" className="w-56 p-2.5">
        <div className="space-y-2">
          <div className="text-xs font-medium text-foreground">
            筛选：{field.label}
          </div>
          {SELECTION_CONTROLS.has(field.control) ? (
            <SimpleSelect
              aria-label={`列筛选值 ${field.label}`}
              placeholder={`请选择${field.label}`}
              allowClear
              clearLabel="全部"
              value={draft}
              onValueChange={setDraft}
              className="h-8 text-xs"
              options={options.map((o) => ({ label: o.label, value: o.value }))}
            />
          ) : (
            <Input
              aria-label={`列筛选值 ${field.label}`}
              type={
                field.dataType === 'date'
                  ? 'date'
                  : field.dataType === 'int' || field.dataType === 'decimal'
                    ? 'number'
                    : 'text'
              }
              placeholder={`输入${field.label}`}
              value={draft}
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  onApply(draft);
                  setOpen(false);
                }
              }}
              className="h-8 text-xs"
            />
          )}
          <div className="flex items-center justify-end gap-1.5">
            <Button
              type="button"
              size="sm"
              variant="ghost"
              className="h-7 px-2 text-xs"
              onClick={() => {
                setDraft('');
                onClear();
                setOpen(false);
              }}
            >
              清除
            </Button>
            <Button
              type="button"
              size="sm"
              className="h-7 px-2 text-xs"
              onClick={() => {
                onApply(draft);
                setOpen(false);
              }}
            >
              确定
            </Button>
          </div>
        </div>
      </PopoverContent>
    </Popover>
  );
}

/** 低代码通用运行时页面（支持列表高级筛选、查询方案、列偏好、13步管线操作栏、状态徽章与明细编辑） */
export default function LowCodeRuntimePage({
  onPrint,
}: LowCodeRuntimePageProps) {
  const params = useParams<{ code?: string; id?: string }>();
  const location = useLocation();
  const route = useMemo(
    () => resolveRuntimeRoute(params, location.pathname),
    [params, location.pathname],
  );

  if (!route.code) {
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-2 py-16 text-center">
          <FileWarning className="h-10 w-10 text-amber-500" />
          <h2 className="text-base font-semibold text-foreground">
            未指定低代码页面编码
          </h2>
          <p className="text-sm text-muted-foreground">
            请从左侧菜单或 /lc/:code 访问低代码业务页面。
          </p>
        </CardContent>
      </Card>
    );
  }

  return (
    <LowCodeRuntimeView
      key={route.code}
      code={route.code}
      routeMode={route.mode}
      routeRecordId={route.recordId}
      onPrint={onPrint}
    />
  );
}

function parseInitialRuntimeSearchFromParams(sp: URLSearchParams): {
  keyword: string;
  conditions: RuntimeCondition[];
} | null {
  const keyword = sp.get('keyword')?.trim() ?? '';
  const conditions: RuntimeCondition[] = [];
  const docStatusRaw = sp.get('docStatus')?.trim();
  if (docStatusRaw !== undefined && docStatusRaw !== '') {
    const parsed = Number(docStatusRaw);
    if (Number.isInteger(parsed)) {
      conditions.push({ field: 'docStatus', op: 'eq', value: parsed });
    }
  }
  const progressRaw = sp.get('progress')?.trim();
  if (progressRaw !== undefined && progressRaw !== '') {
    const parsed = Number(progressRaw);
    if (Number.isInteger(parsed)) {
      conditions.push({ field: 'progress', op: 'eq', value: parsed });
    }
  }
  if (!keyword && conditions.length === 0) {
    return null;
  }
  return { keyword, conditions };
}

function LowCodeRuntimeView({
  code,
  routeMode,
  routeRecordId,
  onPrint,
}: {
  code: string;
  routeMode: 'list' | 'new' | 'edit';
  routeRecordId: string | null;
  onPrint?: (context: { code: string; ids: string[] }) => void;
}) {
  const navigate = useNavigate();
  const location = useLocation();
  const [searchParams, setSearchParams] = useSearchParams();
  const queryClient = useQueryClient();
  const { hasPermission, isSuperAdmin } = useAuth();
  const addTab = useAuthStore((s) => s.addTab);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [sortBy, setSortBy] = useState<string | undefined>(undefined);
  const [sortDesc, setSortDesc] = useState(false);

  const [draftKeyword, setDraftKeyword] = useState<string | null>(
    () => parseInitialRuntimeSearchFromParams(searchParams)?.keyword ?? null,
  );
  const [draftFilterRows, setDraftFilterRows] = useState<
    QuickFilterDraftRow[] | null
  >(() => {
    const initial = parseInitialRuntimeSearchFromParams(searchParams);
    return initial ? deserializeConditionsToRows(initial.conditions) : null;
  });
  const [appliedSearch, setAppliedSearch] = useState<{
    keyword: string;
    conditions: RuntimeCondition[];
  } | null>(() => parseInitialRuntimeSearchFromParams(searchParams));
  const [noSourceFilter, setNoSourceFilter] = useState<'all' | 'true' | 'false'>(
    'all',
  );
  const [manualSchemeKey, setManualSchemeKey] = useState<string | null>(null);
  const [schemeDialogOpen, setSchemeDialogOpen] = useState(false);

  const [columnDraft, setColumnDraft] = useState<UserColumnItemDto[] | null>(
    null,
  );
  const [showSystemFieldsDraft, setShowSystemFieldsDraft] = useState<
    boolean | null
  >(null);
  const [showPageSummaryDraft, setShowPageSummaryDraft] = useState<
    boolean | null
  >(null);
  const [showTotalSummaryDraft, setShowTotalSummaryDraft] = useState<
    boolean | null
  >(null);
  const [columnSizingDraft, setColumnSizingDraft] = useState<ColumnSizingState>(
    {},
  );

  const [selectedRowKeys, setSelectedRowKeys] = useState<string[]>([]);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [drawerRecordId, setDrawerRecordId] = useState<string | null>(null);
  const [deleteIds, setDeleteIds] = useState<string[] | null>(null);
  const [pendingActionConfirm, setPendingActionConfirm] = useState<{
    action: PageAction;
    ids: string[];
    forceBatch?: boolean;
  } | null>(null);
  const [pendingInputAction, setPendingInputAction] = useState<{
    action: PageAction;
    ids: string[];
    forceBatch?: boolean;
  } | null>(null);
  const [pendingTransferConfirm, setPendingTransferConfirm] = useState<{
    action: PageAction;
    recordId: string;
    forceBatch?: boolean;
  } | null>(null);
  const [pendingWarningRetry, setPendingWarningRetry] = useState<{
    action: PageAction;
    ids: string[];
    request: RuntimeActionExecuteRequest;
    forceBatch?: boolean;
    warnings: RuleWarningAckItem[];
    acknowledged: string[];
  } | null>(null);
  const [pendingOverrideRetry, setPendingOverrideRetry] = useState<{
    kind: 'convert' | 'action';
    action: PageAction;
    ids: string[];
    request?: RuntimeActionExecuteRequest;
    forceBatch?: boolean;
    message: string;
  } | null>(null);
  const [traceTarget, setTraceTarget] = useState<{
    recordId: string;
    docNo?: string;
  } | null>(null);
  const [batchResultState, setBatchResultState] = useState<{
    actionLabel: string;
    result: BatchActionResult;
  } | null>(null);

  const [openPageDrawer, setOpenPageDrawer] = useState<{
    open: boolean;
    code: string;
    pageId?: string;
    pageName: string;
    config: PageConfig;
    fieldPermissions?: Record<string, FieldPermissionMode>;
    permissions?: string[];
    initialData: {
      header: Record<string, unknown>;
      details: Record<string, RuntimeRecord[]>;
    };
    sourceLink: SourceLinkInput;
  } | null>(null);

  const [printingLoading, setPrintingLoading] = useState(false);
  const [templatePickerOpen, setTemplatePickerOpen] = useState(false);
  const [selectedTemplateCode, setSelectedTemplateCode] = useState('');
  const [pendingPrintIds, setPendingPrintIds] = useState<string[]>([]);
  const [printPreviewOpen, setPrintPreviewOpen] = useState(false);
  const [activePrintTemplate, setActivePrintTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [printRecords, setPrintRecords] = useState<PrintDataRecord[]>([]);

  const [importWizardOpen, setImportWizardOpen] = useState(false);
  const [importLogsOpen, setImportLogsOpen] = useState(false);
  const [changeLogDrawerOpen, setChangeLogDrawerOpen] = useState(false);
  const [changeLogRecordId, setChangeLogRecordId] = useState<string | null>(
    null,
  );
  const [downloadingTemplate, setDownloadingTemplate] = useState(false);

  const metaQuery = useQuery({
    queryKey: ['lowcode-runtime', 'meta', code],
    queryFn: () => lowcodeRuntimeApi.getMeta(code),
    enabled: Boolean(code),
  });

  const meta = metaQuery.data;
  const rawConfig = meta?.config;
  const config: PageConfig | undefined = useMemo(
    () => (rawConfig ? normalizePageConfig(rawConfig) : undefined),
    [rawConfig],
  );

  const canPerm = (perm: string): boolean =>
    isSuperAdmin ||
    hasPermission(perm) ||
    Boolean(meta?.permissions?.includes(perm));

  const isTabRouteActive = routeMode === 'new' || routeMode === 'edit';

  useEffect(() => {
    if (isTabRouteActive && meta) {
      addTab({
        key: location.pathname,
        label:
          routeMode === 'new'
            ? `新增${meta.name || code}`
            : `${meta.name || code} #${routeRecordId ?? ''}`,
        closable: true,
      });
    }
  }, [isTabRouteActive, meta, code, routeMode, routeRecordId, location.pathname, addTab]);

  const schemesQuery = useQuery({
    queryKey: ['lowcode-runtime', 'schemes', code],
    queryFn: () => schemesApi.list(code),
    enabled: Boolean(meta) && !isTabRouteActive,
  });

  const columnsQuery = useQuery({
    queryKey: ['lowcode-runtime', 'columns', code],
    queryFn: () => columnsApi.get(code),
    enabled: Boolean(meta) && !isTabRouteActive,
  });

  const schemes = useMemo(() => schemesQuery.data ?? [], [schemesQuery.data]);
  const defaultUserScheme = useMemo(
    () => schemes.find((s) => s.isDefault) ?? null,
    [schemes],
  );
  const activeSchemeKey =
    manualSchemeKey ??
    (defaultUserScheme ? `user:${defaultUserScheme.id}` : 'default');

  const defaultParsedScheme = useMemo(
    () =>
      defaultUserScheme
        ? parseSchemeQueryJson(defaultUserScheme.queryJson)
        : { keyword: '', conditions: [] as RuntimeCondition[] },
    [defaultUserScheme],
  );

  const effectiveSearch = appliedSearch ?? defaultParsedScheme;
  const appliedKeyword = effectiveSearch.keyword;
  const appliedConditions = effectiveSearch.conditions;
  const queryConditions = useMemo(() => {
    const base = appliedConditions.filter((c) => c.field !== 'noSource');
    if (noSourceFilter === 'true') {
      return [...base, { field: 'noSource', op: 'eq' as const, value: true }];
    }
    if (noSourceFilter === 'false') {
      return [...base, { field: 'noSource', op: 'eq' as const, value: false }];
    }
    return appliedConditions;
  }, [appliedConditions, noSourceFilter]);

  const currentKeyword = draftKeyword ?? effectiveSearch.keyword;
  const currentFilterRows = useMemo(
    () =>
      draftFilterRows ?? deserializeConditionsToRows(effectiveSearch.conditions),
    [draftFilterRows, effectiveSearch.conditions],
  );

  const defaultShowPageSummary = config?.basic.showPageSummary !== false;
  const defaultShowTotalSummary = config?.basic.showTotalSummary !== false;
  const effectiveShowPageSummary =
    showPageSummaryDraft ??
    columnsQuery.data?.showPageSummary ??
    defaultShowPageSummary;
  const effectiveShowTotalSummary =
    showTotalSummaryDraft ??
    columnsQuery.data?.showTotalSummary ??
    defaultShowTotalSummary;

  const pageQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'page',
      code,
      page,
      pageSize,
      appliedKeyword,
      queryConditions,
      sortBy,
      sortDesc,
      effectiveShowTotalSummary,
    ],
    enabled: Boolean(meta) && !isTabRouteActive,
    queryFn: () =>
      runtimeStep2Api.pageWithSummary(code, {
        page,
        pageSize,
        includeSummary: effectiveShowTotalSummary,
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(queryConditions.length > 0
          ? { conditions: queryConditions }
          : {}),
        ...(sortBy ? { sortBy, sortDesc } : {}),
      }),
  });

  const rowsList = useMemo(
    () => pageQuery.data?.items ?? [],
    [pageQuery.data?.items],
  );

  const isAuditEnabled = config?.basic.audit === 'confirmAudit';
  const showDocStatusCol =
    isAuditEnabled ||
    rowsList.some((r) => getRecordDocStatus(r) === 3);
  const showProgressCol =
    Boolean(config?.basic.progress) ||
    Boolean(config?.details.some((d) => d.kind === 'record')) ||
    rowsList.some((r) => r.progress !== undefined && r.progress !== null);

  const visibleBusinessFields = useMemo(() => {
    if (!config) return [];
    return config.header.fields.filter(
      (f) =>
        getHeaderFieldPermission(f.code, meta?.fieldPermissions) !== 'Hidden',
    );
  }, [config, meta?.fieldPermissions]);

  const filterableFields = useMemo<QuickFilterOptionField[]>(() => {
    if (!config) return [];
    const list: QuickFilterOptionField[] = visibleBusinessFields
      .filter((f) =>
        Boolean(f.list?.quickFilter || f.list?.condition || f.list?.columnFilter),
      )
      .map((f) => ({
        code: f.code,
        label: f.label,
        dataType: f.dataType,
        control: f.control,
      }));
    if (isAuditEnabled) {
      list.push({
        code: 'docStatus',
        label: '单据状态',
        dataType: 'int',
        control: 'select',
        isDocStatus: true,
      });
    }
    list.push({
      code: 'createdAt',
      label: '创建时间',
      dataType: 'datetime',
      control: 'datetime',
    });
    return list;
  }, [config, visibleBusinessFields, isAuditEnabled]);

  const sourceFields = useMemo(() => {
    const map = new Map<string, Field>();
    for (const f of visibleBusinessFields) {
      if (SELECTION_CONTROLS.has(f.control) && f.source) {
        map.set(f.code, f);
      }
    }
    return Array.from(map.values());
  }, [visibleBusinessFields]);

  const optionQueries = useQueries({
    queries: sourceFields.map((field) => {
      const sanitizedSource =
        resolveDataSourceParams(field.source, undefined).sanitizedSource ??
        field.source!;
      return {
        queryKey: [
          'lowcode-runtime',
          'list-options',
          code,
          field.code,
          JSON.stringify(sanitizedSource),
        ],
        enabled: Boolean(meta) && Boolean(field.source),
        staleTime: 60 * 1000,
        queryFn: async () => {
          try {
            return await lowcodeRuntimeApi.queryOptions({
              source: sanitizedSource,
              page: 1,
              pageSize: 100,
            });
          } catch {
            return { items: [] as RuntimeOptionItem[], total: 0 };
          }
        },
      };
    }),
  });

  // 按当前列表行实值反查前 100 条之外或已停用的关联主数据，防止列表列裸露雪花 ID
  const missingRowValuesPerField = useMemo(() => {
    return sourceFields.map((field, idx) => {
      const firstPageQuery = optionQueries[idx];
      if (
        !field.source ||
        field.source.type === 'options' ||
        rowsList.length === 0 ||
        firstPageQuery?.isPending
      ) {
        return [] as string[];
      }
      const loadedValues = new Set(
        (firstPageQuery?.data?.items ?? []).map((it) => String(it.value)),
      );
      const missing = new Set<string>();
      for (const row of rowsList) {
        const rawVal = row[field.code];
        if (rawVal === null || rawVal === undefined) continue;
        if (Array.isArray(rawVal)) {
          for (const item of rawVal) {
            const s = String(item).trim();
            if (s && !loadedValues.has(s)) missing.add(s);
          }
        } else {
          const s = String(rawVal).trim();
          if (s && !loadedValues.has(s)) missing.add(s);
        }
      }
      return Array.from(missing).sort();
    });
  }, [sourceFields, optionQueries, rowsList]);

  const missingOptionQueries = useQueries({
    queries: sourceFields.map((field, idx) => {
      const missingVals = missingRowValuesPerField[idx] ?? [];
      const sanitizedSource =
        resolveDataSourceParams(field.source, undefined).sanitizedSource ??
        field.source!;
      return {
        queryKey: [
          'lowcode-runtime',
          'list-options-by-val',
          code,
          field.code,
          missingVals.join(','),
        ],
        enabled: Boolean(meta) && missingVals.length > 0 && Boolean(field.source),
        staleTime: 5 * 60 * 1000,
        queryFn: async () => {
          try {
            return await lowcodeRuntimeApi.queryOptions({
              source: sanitizedSource,
              values: missingVals,
              page: 1,
              pageSize: Math.min(200, Math.max(20, missingVals.length)),
            });
          } catch {
            return { items: [] as RuntimeOptionItem[], total: 0 };
          }
        },
      };
    }),
  });

  const fieldOptionMap = useMemo(() => {
    const result = new Map<string, RuntimeOptionItem[]>();
    sourceFields.forEach((field, idx) => {
      const remoteItems = optionQueries[idx]?.data?.items ?? [];
      const extraItems = missingOptionQueries[idx]?.data?.items ?? [];
      if (remoteItems.length > 0 || extraItems.length > 0) {
        const deduped = new Map<string, RuntimeOptionItem>();
        for (const item of [...remoteItems, ...extraItems]) {
          deduped.set(String(item.value), item);
        }
        result.set(field.code, Array.from(deduped.values()));
      } else if (field.source?.type === 'options') {
        result.set(
          field.code,
          field.source.options.map((o) => ({ value: o.value, label: o.label })),
        );
      } else {
        result.set(field.code, []);
      }
    });
    return result;
  }, [sourceFields, optionQueries, missingOptionQueries]);

  const effectiveShowSystemFields =
    showSystemFieldsDraft ?? columnsQuery.data?.showSystemFields ?? false;

  const columnSettingMetas = useMemo<ColumnSettingMeta[]>(() => {
    const metas: ColumnSettingMeta[] = visibleBusinessFields.map((f) => ({
      code: f.code,
      label: f.label,
      defaultVisible: f.list?.show !== false,
      defaultWidth: f.list?.width,
    }));
    if (showDocStatusCol) {
      metas.push({
        code: 'docStatus',
        label: '单据状态',
        defaultVisible: true,
        defaultWidth: 120,
      });
    }
    if (showProgressCol) {
      metas.push({
        code: 'progress',
        label: '执行进度',
        defaultVisible: true,
        defaultWidth: 100,
      });
    }
    for (const sf of config?.statusFields ?? []) {
      metas.push({
        code: sf.code,
        label: sf.label,
        defaultVisible: true,
        defaultWidth: 110,
      });
    }
    for (const sysCol of SYSTEM_LIST_COLUMNS) {
      metas.push({
        code: sysCol.code,
        label: sysCol.label,
        defaultVisible: true,
        defaultWidth: sysCol.width,
      });
    }
    return metas;
  }, [
    visibleBusinessFields,
    showDocStatusCol,
    showProgressCol,
    config?.statusFields,
  ]);

  const effectiveColumnSettings = useMemo(
    () =>
      mergeColumnSettings(
        columnSettingMetas,
        columnDraft ?? columnsQuery.data?.columns,
      ),
    [columnSettingMetas, columnDraft, columnsQuery.data?.columns],
  );

  const systemColumnCodes = useMemo(
    () => new Set<string>(SYSTEM_LIST_COLUMNS.map((s) => s.code)),
    [],
  );

  const columnVisibility = useMemo<VisibilityState>(() => {
    const vis: VisibilityState = {};
    for (const item of effectiveColumnSettings) {
      if (systemColumnCodes.has(item.code)) {
        vis[item.code] = effectiveShowSystemFields && item.visible;
      } else {
        vis[item.code] = item.visible;
      }
    }
    return vis;
  }, [effectiveColumnSettings, effectiveShowSystemFields, systemColumnCodes]);

  const columnOrder = useMemo<ColumnOrderState>(
    () => [
      '__index__',
      ...effectiveColumnSettings.map((c) => c.code),
      '__actions__',
    ],
    [effectiveColumnSettings],
  );

  const columnPinning = useMemo<ColumnPinningState>(() => {
    const left: string[] = [];
    const right: string[] = [];
    for (const item of effectiveColumnSettings) {
      if (item.pin === 'left') left.push(item.code);
      if (item.pin === 'right') right.push(item.code);
    }
    return { left, right };
  }, [effectiveColumnSettings]);

  const columnSizing = useMemo<ColumnSizingState>(() => {
    const saved: ColumnSizingState = {};
    for (const item of effectiveColumnSettings) {
      if (item.width && item.width >= 40) {
        saved[item.code] = item.width;
      }
    }
    return { ...saved, ...columnSizingDraft };
  }, [effectiveColumnSettings, columnSizingDraft]);

  const { options: printTemplateOptions, defaultOption: defaultPrintOption } =
    useRuntimePrintTemplates(
      meta?.pageId,
      config,
      Boolean(meta) && !isTabRouteActive,
    );

  const saveColumnsMutation = useMutation({
    mutationFn: (req: {
      columns: UserColumnItemDto[];
      showSystemFields: boolean;
      showPageSummary?: boolean | null;
      showTotalSummary?: boolean | null;
    }) => columnsApi.save(code, req),
    onSuccess: (updated) => {
      queryClient.setQueryData(['lowcode-runtime', 'columns', code], updated);
      setColumnDraft(null);
      setShowSystemFieldsDraft(null);
      setShowPageSummaryDraft(null);
      setShowTotalSummaryDraft(null);
    },
  });

  const saveSchemeMutation = useMutation({
    mutationFn: async (req: {
      id?: string;
      name: string;
      isDefault: boolean;
      queryJson: string;
    }) => {
      if (req.id) {
        return schemesApi.update(code, req.id, {
          name: req.name,
          queryJson: req.queryJson,
          isDefault: req.isDefault,
        });
      }
      return schemesApi.create(code, {
        name: req.name,
        queryJson: req.queryJson,
        isDefault: req.isDefault,
      });
    },
    onSuccess: async (saved) => {
      toast.success('查询方案保存成功');
      setManualSchemeKey(`user:${saved.id}`);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'schemes', code],
      });
    },
  });

  const deleteSchemeMutation = useMutation({
    mutationFn: (id: string) => schemesApi.remove(code, id),
    onSuccess: async (_data, deletedId) => {
      toast.success('已删除查询方案');
      if (activeSchemeKey === `user:${deletedId}`) {
        setManualSchemeKey('default');
      }
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'schemes', code],
      });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (ids: string[]) => deleteRecordsWithPipeline(code, ids),
    onSuccess: async (_data, ids) => {
      toast.success('删除成功');
      const deletedSet = new Set(ids);
      setSelectedRowKeys((prev) => prev.filter((k) => !deletedSet.has(k)));
      setDeleteIds(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'change-logs', code],
      });
    },
  });

  const convertMutation = useMutation({
    mutationFn: async ({
      action,
      sourceId,
      overrideReason,
    }: {
      action: PageAction;
      sourceId: string;
      overrideReason?: string;
    }) =>
      convertDocument(code, sourceId, {
        ...(action.transitionRule
          ? { transitionRule: action.transitionRule }
          : {}),
        ...(action.targetPage ? { targetPage: action.targetPage } : {}),
        ...(overrideReason ? { overrideReason } : {}),
      }),
    onSuccess: async (res) => {
      setPendingOverrideRetry(null);
      const targetDisplay =
        res.targetDocNo || `${res.targetPage}#${res.targetId}`;
      const splitDisplay = res.splitTargetId
        ? `；已拆分超额单据 ${res.splitTargetDocNo || `${res.splitTargetPage ?? ''}#${res.splitTargetId}`}`
        : '';
      toast.success(`下推生成成功：${targetDisplay}${splitDisplay}`);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'change-logs', code],
      });
      navigate(
        `/lc/${encodeURIComponent(res.targetPage)}/${encodeURIComponent(String(res.targetId))}`,
      );
    },
    onError: (err, vars) => {
      const extracted = extractSubmitError(err);
      if (extracted.requiresOverrideReason) {
        setPendingOverrideRetry({
          kind: 'convert',
          action: vars.action,
          ids: [vars.sourceId],
          message: extracted.message,
        });
      }
    },
  });

  const actionMutation = useMutation({
    mutationFn: async ({
      action,
      ids,
      request,
      forceBatch,
    }: {
      action: PageAction;
      ids: string[];
      request?: RuntimeActionExecuteRequest;
      forceBatch?: boolean;
    }) => {
      const req = request ?? {};
      if (!forceBatch && action.scope === 'row' && ids.length === 1) {
        return executeSingleAction(code, ids[0], action.code, req);
      }
      return executeBatchAction(code, action.code, {
        ids,
        ...req,
      });
    },
    onSuccess: async (data, vars) => {
      setPendingWarningRetry(null);
      setPendingOverrideRetry(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'change-logs', code],
      });
      if (isConvertResponse(data)) {
        const targetDisplay =
          data.targetDocNo || `${data.targetPage}#${data.targetId}`;
        const splitDisplay = data.splitTargetId
          ? `；已拆分超额单据 ${data.splitTargetDocNo || `${data.splitTargetPage ?? ''}#${data.splitTargetId}`}`
          : '';
        toast.success(`下推生成成功：${targetDisplay}${splitDisplay}`);
        navigate(
          `/lc/${encodeURIComponent(data.targetPage)}/${encodeURIComponent(String(data.targetId))}`,
        );
        return;
      }
      if (isBatchActionResult(data)) {
        setBatchResultState({
          actionLabel: vars.action.label,
          result: data,
        });
      } else {
        toast.success(`「${vars.action.label}」执行成功`);
      }
    },
    onError: (err, vars) => {
      const extracted = extractSubmitError(err);
      if (extracted.requiresOverrideReason) {
        setPendingOverrideRetry({
          kind: 'action',
          action: vars.action,
          ids: vars.ids,
          request: vars.request ?? {},
          forceBatch: vars.forceBatch,
          message: extracted.message,
        });
        return;
      }
      if (
        extracted.requireWarningAck &&
        extracted.warnings &&
        extracted.warnings.length > 0
      ) {
        setPendingWarningRetry({
          action: vars.action,
          ids: vars.ids,
          request: vars.request ?? {},
          forceBatch: vars.forceBatch,
          warnings: extracted.warnings,
          acknowledged: vars.request?.acknowledgedWarnings ?? [],
        });
      }
    },
  });

  const exportMutation = useMutation({
    mutationFn: async (format: 'csv' | 'xlsx') => {
      const req = {
        ...(appliedKeyword ? { keyword: appliedKeyword } : {}),
        ...(appliedConditions.length > 0
          ? { conditions: appliedConditions }
          : {}),
        ...(sortBy ? { sortBy, sortDesc } : {}),
        ...(selectedRowKeys.length > 0 ? { ids: selectedRowKeys } : {}),
        format,
      };
      const blob =
        format === 'xlsx'
          ? await runtimeStep2Api.exportExcel(code, req)
          : await runtimeStep2Api.exportCsv(code, req);
      triggerBlobDownload(
        blob,
        `${code}-${dayjs().format('YYYYMMDDHHmmss')}.${format}`,
      );
    },
    onSuccess: (_data, format) => {
      toast.success(format === 'xlsx' ? 'Excel 导出已开始' : 'CSV 导出已开始');
    },
  });

  const handleOpenAdd = () => {
    if (config?.basic.openMode === 'tab') {
      navigate(`/lc/${encodeURIComponent(code)}/new`);
      return;
    }
    setDrawerRecordId(null);
    setDrawerOpen(true);
  };

  const handleOpenEdit = (id: string) => {
    if (!id) return;
    if (config?.basic.openMode === 'tab') {
      navigate(`/lc/${encodeURIComponent(code)}/${encodeURIComponent(id)}`);
      return;
    }
    setDrawerRecordId(id);
    setDrawerOpen(true);
  };

  const handleOpenPageFromRecord = async (
    action: PageAction,
    sourceRecord: RuntimeRecord,
  ) => {
    if (!action.targetPage) {
      toast.warning('未配置目标页面编码');
      return;
    }
    const rowId =
      sourceRecord.id !== undefined && sourceRecord.id !== null
        ? String(sourceRecord.id)
        : '';
    let fullRecord = sourceRecord;
    const needsDetails =
      Boolean(config && config.details.length > 0) &&
      !config?.details.some((d) => Array.isArray(sourceRecord[d.code]));
    if (needsDetails && rowId) {
      try {
        fullRecord = await lowcodeRuntimeApi.getRecord(code, rowId);
      } catch {
        // 回退使用列表行数据
      }
    }
    try {
      const targetMeta = await queryClient.fetchQuery({
        queryKey: ['lowcode-runtime', 'meta', action.targetPage],
        queryFn: () => lowcodeRuntimeApi.getMeta(action.targetPage!),
      });
      const normalizedTargetConfig = normalizePageConfig(targetMeta.config);
      const prefill = buildOpenPagePrefill(
        action,
        code,
        fullRecord,
        normalizedTargetConfig,
      );
      setOpenPageDrawer({
        open: true,
        code: targetMeta.code,
        pageId: targetMeta.pageId,
        pageName:
          targetMeta.name || normalizedTargetConfig.basic.name || action.targetPage,
        config: normalizedTargetConfig,
        fieldPermissions: targetMeta.fieldPermissions,
        permissions: targetMeta.permissions,
        initialData: prefill.initialData,
        sourceLink: prefill.sourceLink,
      });
    } catch {
      // 错误由拦截器提示
    }
  };

  const triggerRuntimeAction = (
    action: PageAction,
    records: readonly RuntimeRecord[],
    forceBatch = false,
    skipConfirm = false,
  ) => {
    const ids = records
      .map((r) => (r.id !== undefined && r.id !== null ? String(r.id) : ''))
      .filter(Boolean);

    if (action.handler === 'builtin.trace') {
      if (ids.length === 0) {
        toast.warning('请先选择要追溯的单据');
        return;
      }
      setTraceTarget({ recordId: ids[0] });
      return;
    }

    if (action.handler === 'openPage') {
      if (records.length === 0) {
        toast.warning('请先选择要下推的单据');
        return;
      }
      void handleOpenPageFromRecord(action, records[0]);
      return;
    }

    if (action.handler === 'convert') {
      if (ids.length === 0) {
        toast.warning('请先选择要下推的单据');
        return;
      }
      if (!skipConfirm && action.confirmText && action.confirmText.trim()) {
        setPendingActionConfirm({ action, ids: [ids[0]], forceBatch });
        return;
      }
      void convertMutation.mutateAsync({ action, sourceId: ids[0] });
      return;
    }

    if (isTransferConfirmAction(code, action)) {
      if (ids.length !== 1) {
        toast.warning('调入确认需要逐单录入数量，请只选择一张调拨单');
        return;
      }
      setPendingTransferConfirm({ action, recordId: ids[0], forceBatch });
      return;
    }

    const promptSpec = resolveActionPromptSpec(action.handler, action.label);
    if (promptSpec) {
      setPendingInputAction({ action, ids, forceBatch });
      return;
    }

    if (!skipConfirm && action.confirmText && action.confirmText.trim()) {
      setPendingActionConfirm({ action, ids, forceBatch });
      return;
    }

    void actionMutation.mutateAsync({ action, ids, forceBatch });
  };

  const handleSearch = () => {
    const nextKeyword = currentKeyword.trim();
    const nextConditions = serializeQuickFilterRows(
      currentFilterRows,
      filterableFields,
    );
    setPage(1);
    setAppliedSearch({ keyword: nextKeyword, conditions: nextConditions });
  };

  const handleResetFilters = () => {
    setManualSchemeKey('default');
    setDraftKeyword('');
    setDraftFilterRows([]);
    setNoSourceFilter('all');
    setAppliedSearch({ keyword: '', conditions: [] });
    setPage(1);
    if (
      searchParams.has('keyword') ||
      searchParams.has('docStatus') ||
      searchParams.has('progress')
    ) {
      const next = new URLSearchParams(searchParams);
      next.delete('keyword');
      next.delete('docStatus');
      next.delete('progress');
      setSearchParams(next, { replace: true });
    }
  };

  const handleSelectBuiltinScheme = (key: BuiltinSchemeKey) => {
    setManualSchemeKey(key);
    setPage(1);
    if (key === 'default') {
      setDraftKeyword('');
      setDraftFilterRows([]);
      setAppliedSearch({ keyword: '', conditions: [] });
      return;
    }
    const { start, end } = buildQuickDateRange(key);
    const nonDateConditions = appliedConditions.filter(
      (c) => c.field !== 'createdAt',
    );
    const nextConditions: RuntimeCondition[] = [
      ...nonDateConditions,
      { field: 'createdAt', op: 'between', value: start, valueEnd: end },
    ];
    setDraftFilterRows(deserializeConditionsToRows(nextConditions));
    setAppliedSearch({
      keyword: currentKeyword.trim(),
      conditions: nextConditions,
    });
  };

  const handleSelectUserScheme = (scheme: UserSchemeDto) => {
    const parsed = parseSchemeQueryJson(scheme.queryJson);
    setManualSchemeKey(`user:${scheme.id}`);
    setDraftKeyword(parsed.keyword);
    setDraftFilterRows(deserializeConditionsToRows(parsed.conditions));
    setAppliedSearch(parsed);
    setPage(1);
  };

  const handleColumnQuickFilter = (field: Field, rawValue: string) => {
    const trimmed = rawValue.trim();
    const others = appliedConditions.filter((c) => c.field !== field.code);
    let nextConditions = others;
    if (trimmed) {
      const op =
        SELECTION_CONTROLS.has(field.control) ||
        field.dataType === 'int' ||
        field.dataType === 'decimal' ||
        field.dataType === 'date' ||
        field.dataType === 'bool'
          ? 'eq'
          : 'contains';
      const val =
        field.dataType === 'int' || field.dataType === 'decimal'
          ? Number(trimmed)
          : trimmed;
      nextConditions = [...others, { field: field.code, op, value: val }];
    }
    setDraftFilterRows(deserializeConditionsToRows(nextConditions));
    setAppliedSearch({ keyword: appliedKeyword, conditions: nextConditions });
    setPage(1);
  };

  const openPrintPreviewWithTemplate = async (
    template: PrintTemplateDto,
    ids: string[],
  ) => {
    setPrintingLoading(true);
    try {
      const records = await runtimeStep2Api.getPrintData(code, ids);
      setActivePrintTemplate(template);
      setPrintRecords(records);
      setPrintPreviewOpen(true);
    } catch {
      // 拦截器已弹出提示
    } finally {
      setPrintingLoading(false);
    }
  };

  const handleRowPrint = async (ids: string[]) => {
    if (onPrint) {
      onPrint({ code, ids });
      return;
    }
    if (ids.length === 0) {
      toast.warning('请先选择至少一条要打印的记录');
      return;
    }
    if (printTemplateOptions.length === 0) {
      toast.info(`页面「${meta?.name || code}」暂未绑定打印模板`);
      return;
    }
    if (defaultPrintOption?.template) {
      await openPrintPreviewWithTemplate(defaultPrintOption.template, ids);
      return;
    }
    if (printTemplateOptions.length === 1) {
      setPrintingLoading(true);
      try {
        const tpl = await printTemplatesApi.getByCode(
          printTemplateOptions[0].templateCode,
        );
        await openPrintPreviewWithTemplate(tpl, ids);
      } finally {
        setPrintingLoading(false);
      }
      return;
    }
    setSelectedTemplateCode(printTemplateOptions[0].templateCode);
    setPendingPrintIds(ids);
    setTemplatePickerOpen(true);
  };

  const selectedRecords = useMemo(() => {
    const keySet = new Set(selectedRowKeys);
    return rowsList.filter(
      (r, idx) =>
        keySet.has(
          r.id !== undefined && r.id !== null ? String(r.id) : String(idx),
        ),
    );
  }, [rowsList, selectedRowKeys]);

  const sortedActions = useMemo(
    () =>
      config
        ? [...config.actions].sort((a, b) => (a.sort ?? 0) - (b.sort ?? 0))
        : [],
    [config],
  );

  const newActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.new'),
    [sortedActions],
  );
  const editActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.edit'),
    [sortedActions],
  );
  const viewActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.view'),
    [sortedActions],
  );
  const deleteActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.delete'),
    [sortedActions],
  );
  const importActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.import'),
    [sortedActions],
  );
  const exportActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.export'),
    [sortedActions],
  );
  const printActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.print'),
    [sortedActions],
  );
  const confirmActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.confirm'),
    [sortedActions],
  );
  const unconfirmActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.unconfirm'),
    [sortedActions],
  );
  const auditActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.audit'),
    [sortedActions],
  );
  const unauditActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.unaudit'),
    [sortedActions],
  );
  const traceActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.trace'),
    [sortedActions],
  );

  const isReservedBuiltinHandler = (handler: string): boolean =>
    handler === 'builtin.new' ||
    handler === 'builtin.edit' ||
    handler === 'builtin.view' ||
    handler === 'builtin.delete' ||
    handler === 'builtin.import' ||
    handler === 'builtin.export' ||
    handler === 'builtin.print' ||
    handler === 'builtin.flow.confirm' ||
    handler === 'builtin.flow.unconfirm' ||
    handler === 'builtin.flow.audit' ||
    handler === 'builtin.flow.unaudit';

  const rowExtraActions = useMemo(
    () =>
      sortedActions.filter(
        (a) => a.scope === 'row' && !isReservedBuiltinHandler(a.handler),
      ),
    [sortedActions],
  );

  const toolbarAndBatchDropdownActions = useMemo(
    () =>
      sortedActions.filter(
        (a) =>
          (a.scope === 'toolbar' || a.scope === 'batch') &&
          !isReservedBuiltinHandler(a.handler) &&
          a.handler !== 'openPage' &&
          a.handler !== 'convert' &&
          a.handler !== 'builtin.trace' &&
          a.handler !== 'builtin.hold' &&
          a.handler !== 'builtin.release' &&
          a.handler !== 'builtin.flow.close' &&
          a.handler !== 'builtin.flow.reopen' &&
          a.handler !== 'builtin.flow.reject',
      ),
    [sortedActions],
  );

  const toolbarAndBatchDirectActions = useMemo(
    () =>
      sortedActions.filter(
        (a) =>
          (a.scope === 'toolbar' || a.scope === 'batch') &&
          (a.handler === 'openPage' ||
            a.handler === 'convert' ||
            a.handler === 'builtin.trace' ||
            a.handler === 'builtin.hold' ||
            a.handler === 'builtin.release' ||
            a.handler === 'builtin.flow.close' ||
            a.handler === 'builtin.flow.reopen' ||
            a.handler === 'builtin.flow.reject'),
      ),
    [sortedActions],
  );

  const showBuiltInRowTrace =
    !rowExtraActions.some((a) => a.handler === 'builtin.trace') &&
    (!traceActionCfg || traceActionCfg.enabled !== false) &&
    canPerm(`lc:${code}:select`);

  const businessFieldMap = useMemo(
    () => new Map(visibleBusinessFields.map((f) => [f.code, f])),
    [visibleBusinessFields],
  );

  const columns = useMemo<ColumnDef<RuntimeRecord>[]>(() => {
    const result: ColumnDef<RuntimeRecord>[] = [
      {
        id: '__index__',
        header: '序号',
        size: 64,
        enableSorting: false,
        enableHiding: false,
        enableResizing: false,
        cell: ({ row }) => (
          <span className="text-xs text-muted-foreground tabular-nums">
            {(page - 1) * pageSize + row.index + 1}
          </span>
        ),
      },
    ];

    visibleBusinessFields.forEach((field, fieldIdx) => {
      result.push({
        id: field.code,
        accessorKey: field.code,
        header: field.label,
        size: field.list?.width ?? 140,
        enableSorting: Boolean(field.list?.sortable),
        cell: ({ row }) => (
          <RuntimeBusinessCell
            field={field}
            fieldIdx={fieldIdx}
            showDocStatusCol={showDocStatusCol}
            rowOriginal={row.original}
          />
        ),
      });
    });

    if (showDocStatusCol) {
      result.push({
        id: 'docStatus',
        accessorKey: 'docStatus',
        header: '单据状态',
        size: 120,
        enableSorting: false,
        cell: ({ row }) => {
          const statusMeta = getDocStatusMeta(getRecordDocStatus(row.original));
          const isHeld = Boolean(row.original.isHeld);
          const isNoSource = Boolean(row.original.noSource);
          const holdTitle =
            typeof row.original.holdReason === 'string' &&
            row.original.holdReason.trim()
              ? `单据已挂起：${row.original.holdReason.trim()}`
              : '单据已挂起';
          return (
            <div className="flex flex-wrap items-center gap-1">
              <Badge variant={statusMeta.variant}>{statusMeta.label}</Badge>
              {isNoSource ? <Badge variant="warning">无源</Badge> : null}
              {isHeld ? (
                <Badge variant="destructive" title={holdTitle}>
                  已挂起
                </Badge>
              ) : null}
            </div>
          );
        },
      });
    }

    if (showProgressCol) {
      result.push({
        id: 'progress',
        accessorKey: 'progress',
        header: '执行进度',
        size: 100,
        enableSorting: false,
        cell: ({ row }) => {
          const progressMeta = resolveRecordProgressMeta(row.original, config);
          return (
            <Badge variant={progressMeta.variant}>{progressMeta.label}</Badge>
          );
        },
      });
    }

    for (const sf of config?.statusFields ?? []) {
      result.push({
        id: sf.code,
        accessorKey: sf.code,
        header: sf.label,
        size: 110,
        enableSorting: false,
        cell: ({ row }) => {
          const badgeProps = getStatusFieldBadgeProps(sf, row.original[sf.code]);
          return (
            <Badge variant={badgeProps.variant} style={badgeProps.style}>
              {badgeProps.label}
            </Badge>
          );
        },
      });
    }

    for (const sysCol of SYSTEM_LIST_COLUMNS) {
      result.push({
        id: sysCol.code,
        accessorKey: sysCol.code,
        header: sysCol.label,
        size: sysCol.width,
        enableSorting: sysCol.sortable,
        cell: ({ row }) => {
          const val =
            sysCol.code === 'rowVersion'
              ? (row.original.version ?? row.original.rowVersion)
              : row.original[sysCol.code];
          if (val === null || val === undefined || val === '') {
            return <span className="text-muted-foreground">-</span>;
          }
          if (sysCol.code === 'createdAt' || sysCol.code === 'updatedAt') {
            const parsed = dayjs(String(val));
            return (
              <span className="text-xs tabular-nums">
                {parsed.isValid()
                  ? parsed.format('YYYY-MM-DD HH:mm:ss')
                  : String(val)}
              </span>
            );
          }
          return <span className="text-xs tabular-nums">{String(val)}</span>;
        },
      });
    }

    result.push({
      id: '__actions__',
      header: '操作',
      size: 280,
      enableHiding: false,
      enableSorting: false,
      enableResizing: false,
      cell: ({ row }) => {
        const record = row.original;
        const rowId =
          record.id !== undefined && record.id !== null ? String(record.id) : '';
        const locked = config
          ? isRecordAuditLocked(config, getRecordDocStatus(record), record)
          : false;

        const editGate = editActionCfg
          ? evaluateActionGate(code, editActionCfg, canPerm, [record], config)
          : { visible: false, enabled: false };
        const viewGate = viewActionCfg
          ? evaluateActionGate(code, viewActionCfg, canPerm, [record], config)
          : { visible: true, enabled: true };
        const printGate = printActionCfg
          ? evaluateActionGate(code, printActionCfg, canPerm, [record], config)
          : { visible: false, enabled: false };
        const deleteGate = deleteActionCfg
          ? evaluateActionGate(code, deleteActionCfg, canPerm, [record], config)
          : { visible: false, enabled: false };

        return (
          <div className="flex flex-wrap items-center gap-1">
            {editGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="ghost"
                size="sm"
                disabled={!editGate.enabled}
                disabledReason={editGate.disabledReason}
                className="h-7 px-2 text-xs text-primary hover:text-primary"
                onClick={() => handleOpenEdit(rowId)}
              >
                <Pencil className="h-3.5 w-3.5" />
                {editActionCfg?.label || '编辑'}
              </ActionButtonWithTooltip>
            ) : null}

            {(locked || !editGate.visible) && viewGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="ghost"
                size="sm"
                disabled={!viewGate.enabled}
                disabledReason={viewGate.disabledReason}
                className="h-7 px-2 text-xs"
                onClick={() => handleOpenEdit(rowId)}
              >
                <Eye className="h-3.5 w-3.5" />
                {viewActionCfg?.label || '查看'}
              </ActionButtonWithTooltip>
            ) : null}

            {printGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                disabled={!printGate.enabled || printingLoading}
                disabledReason={printGate.disabledReason}
                onClick={() => void handleRowPrint(rowId ? [rowId] : [])}
              >
                <Printer className="h-3.5 w-3.5" />
                {printActionCfg?.label || '打印'}
              </ActionButtonWithTooltip>
            ) : null}

            {deleteGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="ghost"
                size="sm"
                disabled={!deleteGate.enabled}
                disabledReason={deleteGate.disabledReason}
                className="h-7 px-2 text-xs text-destructive hover:bg-destructive/10 hover:text-destructive"
                onClick={() => {
                  if (rowId) {
                    setDeleteIds([rowId]);
                  }
                }}
              >
                <Trash2 className="h-3.5 w-3.5" />
                {deleteActionCfg?.label || '删除'}
              </ActionButtonWithTooltip>
            ) : null}

            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="h-7 px-2 text-xs"
              onClick={() => {
                if (!rowId) return;
                setChangeLogRecordId(rowId);
                setChangeLogDrawerOpen(true);
              }}
            >
              <History className="h-3.5 w-3.5" />
              变更记录
            </Button>

            {showBuiltInRowTrace ? (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="h-7 px-2 text-xs"
                onClick={() => {
                  if (!rowId) return;
                  setTraceTarget({ recordId: rowId });
                }}
              >
                <GitBranch className="h-3.5 w-3.5" />
                上下游追溯
              </Button>
            ) : null}

            {rowExtraActions.map((act) => {
              const gate = evaluateActionGate(
                code,
                act,
                canPerm,
                [record],
                config,
              );
              if (!gate.visible) {
                return null;
              }
              return (
                <ActionButtonWithTooltip
                  key={act.code}
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={!gate.enabled || actionMutation.isPending}
                  disabledReason={gate.disabledReason}
                  className={
                    act.style === 'danger'
                      ? 'h-7 px-2 text-xs text-destructive hover:bg-destructive/10'
                      : 'h-7 px-2 text-xs text-indigo-600 hover:bg-indigo-50'
                  }
                  onClick={() => triggerRuntimeAction(act, [record])}
                >
                  {act.label}
                </ActionButtonWithTooltip>
              );
            })}
          </div>
        );
      },
    });

    return result;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    code,
    page,
    pageSize,
    visibleBusinessFields,
    showDocStatusCol,
    showProgressCol,
    printingLoading,
    meta?.permissions,
    config,
    editActionCfg,
    viewActionCfg,
    printActionCfg,
    deleteActionCfg,
    rowExtraActions,
    actionMutation.isPending,
  ]);

  if (metaQuery.isLoading) {
    return (
      <Card>
        <CardContent className="flex items-center justify-center py-16">
          <div className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="h-5 w-5 animate-spin text-primary" />
            <span>正在加载页面配置...</span>
          </div>
        </CardContent>
      </Card>
    );
  }

  if (metaQuery.isError || !meta || !config) {
    const errStatus =
      (metaQuery.error as { status?: number; code?: number } | null)?.status ??
      (metaQuery.error as { status?: number; code?: number } | null)?.code;
    if (errStatus === 403) {
      return (
        <Card>
          <CardContent className="flex flex-col items-center justify-center gap-3 py-14 text-center">
            <ShieldAlert className="h-10 w-10 text-destructive" />
            <div className="space-y-1">
              <h2 className="text-base font-semibold text-foreground">403 · 无权访问</h2>
              <p className="text-sm text-muted-foreground">
                抱歉，您没有权限访问该表单页面。
              </p>
            </div>
            <Button onClick={() => navigate('/dashboard')}>返回工作台</Button>
          </CardContent>
        </Card>
      );
    }

    const errMsg =
      metaQuery.error instanceof Error
        ? metaQuery.error.message
        : '加载页面元数据失败';
    return (
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-3 py-14 text-center">
          <AlertCircle className="h-10 w-10 text-destructive" />
          <div className="space-y-1">
            <h2 className="text-base font-semibold text-foreground">
              页面加载失败
            </h2>
            <p className="text-sm text-muted-foreground">{errMsg}</p>
          </div>
          <Button onClick={() => void metaQuery.refetch()}>重试</Button>
        </CardContent>
      </Card>
    );
  }

  // 路由标签页详情模式（/lc/:code/new 与 /lc/:code/:id）
  if (isTabRouteActive) {
    return (
      <RuntimeDetailView
        open
        mode="tab"
        code={code}
        pageId={meta.pageId}
        pageName={meta.name || config.basic.name || code}
        config={config}
        recordId={routeMode === 'edit' ? routeRecordId : null}
        fieldPermissions={meta.fieldPermissions}
        permissions={meta.permissions}
        onClose={() => navigate(`/lc/${encodeURIComponent(code)}`)}
        onSaved={() => navigate(`/lc/${encodeURIComponent(code)}`)}
      />
    );
  }

  const total = pageQuery.data?.total ?? 0;
  const pageSummaryMap = pageQuery.data?.summary ?? {};
  const hasAnySummaryCol = visibleBusinessFields.some((f) =>
    Boolean(f.list?.summary),
  );
  const isBatchDelete = (deleteIds?.length ?? 0) > 1;

  const newGate = newActionCfg
    ? evaluateActionGate(code, newActionCfg, canPerm, [], config)
    : { visible: false, enabled: false };
  const toolbarEditGate = editActionCfg
    ? evaluateActionGate(code, editActionCfg, canPerm, selectedRecords, config)
    : { visible: false, enabled: false };
  const toolbarDeleteGate = deleteActionCfg
    ? evaluateActionGate(
        code,
        deleteActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };
  const toolbarPrintGate = printActionCfg
    ? evaluateActionGate(
        code,
        printActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };
  const toolbarExportGate = exportActionCfg
    ? evaluateActionGate(code, exportActionCfg, canPerm, [], config)
    : { visible: false, enabled: false };
  const toolbarImportGate = importActionCfg
    ? evaluateActionGate(code, importActionCfg, canPerm, [], config)
    : { visible: false, enabled: false };

  const confirmGate = confirmActionCfg
    ? evaluateActionGate(
        code,
        confirmActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };
  const unconfirmGate = unconfirmActionCfg
    ? evaluateActionGate(
        code,
        unconfirmActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };
  const auditGate = auditActionCfg
    ? evaluateActionGate(
        code,
        auditActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };
  const unauditGate = unauditActionCfg
    ? evaluateActionGate(
        code,
        unauditActionCfg,
        canPerm,
        selectedRecords,
        config,
      )
    : { visible: false, enabled: false };

  const resolveBatchFlowAction = (
    ids: string[],
    to: number,
  ): PageAction | undefined => {
    const firstStatus =
      selectedRecords.length > 0 ? getRecordDocStatus(selectedRecords[0]) : 0;
    if (to === 1 && firstStatus === 0) return confirmActionCfg;
    if (to === 0 && firstStatus === 1) return unconfirmActionCfg;
    if (to === 2 && firstStatus === 1) return auditActionCfg;
    if (to === 1 && firstStatus === 2) return unauditActionCfg;
    if (ids.length > 0 && to === 1) return confirmActionCfg;
    return undefined;
  };

  return (
    <div className="space-y-4">
      <PageHeader
        title={meta.name || config.basic.name || code}
        subtitle={
          <span className="flex flex-wrap items-center gap-2">
            <span>
              页面编码：{meta.code} · 版本 v{meta.version}
            </span>
            <Badge variant="outline" className="tabular-nums">
              共 {total} 条
            </Badge>
            <Badge
              variant={selectedRowKeys.length > 0 ? 'info' : 'secondary'}
              className="tabular-nums"
            >
              已选 {selectedRowKeys.length} 项
            </Badge>
          </span>
        }
        actions={
          <>
            <Button
              type="button"
              variant="outline"
              onClick={() => void pageQuery.refetch()}
            >
              <RefreshCw className="h-4 w-4" />
              刷新
            </Button>

            {newGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                disabled={!newGate.enabled}
                disabledReason={newGate.disabledReason}
                onClick={handleOpenAdd}
              >
                <Plus className="h-4 w-4" />
                {newActionCfg?.label || '新增'}
              </ActionButtonWithTooltip>
            ) : null}

            {toolbarEditGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="outline"
                disabled={
                  selectedRowKeys.length !== 1 || !toolbarEditGate.enabled
                }
                disabledReason={
                  selectedRowKeys.length === 1
                    ? toolbarEditGate.disabledReason
                    : undefined
                }
                onClick={() => handleOpenEdit(selectedRowKeys[0])}
              >
                <Pencil className="h-4 w-4" />
                {editActionCfg?.label || '编辑'}
              </ActionButtonWithTooltip>
            ) : null}

            {toolbarDeleteGate.visible ? (
              <ActionButtonWithTooltip
                type="button"
                variant="destructive"
                disabled={
                  selectedRowKeys.length === 0 || !toolbarDeleteGate.enabled
                }
                disabledReason={
                  selectedRowKeys.length > 0
                    ? toolbarDeleteGate.disabledReason
                    : undefined
                }
                onClick={() => setDeleteIds(selectedRowKeys)}
              >
                <Trash2 className="h-4 w-4" />
                {deleteActionCfg?.label || '删除'}
                {selectedRowKeys.length > 0
                  ? ` (${selectedRowKeys.length})`
                  : ''}
              </ActionButtonWithTooltip>
            ) : null}

            {toolbarPrintGate.visible ? (
              <PrintDropdownButton
                code={code}
                pageName={meta.name || config.basic.name || code}
                pageId={meta.pageId}
                config={config}
                selectedIds={selectedRowKeys}
                disabled={!toolbarPrintGate.enabled}
                disabledReason={toolbarPrintGate.disabledReason}
                onExternalPrint={onPrint}
              />
            ) : null}

            {isAuditEnabled ? (
              <AuditStatusDropdownButton
                selectedRecords={selectedRecords}
                canConfirm={confirmGate.visible}
                canUnconfirm={unconfirmGate.visible}
                canAudit={auditGate.visible}
                canUnaudit={unauditGate.visible}
                loading={actionMutation.isPending}
                onChangeStatus={async (ids, to) => {
                  const act = resolveBatchFlowAction(ids, to);
                  if (!act) return;
                  await actionMutation.mutateAsync({
                    action: act,
                    ids,
                    forceBatch: true,
                  });
                }}
              />
            ) : null}

            {toolbarAndBatchDirectActions.map((act) => {
              const contextRecords =
                act.scope === 'batch' ? selectedRecords : [];
              const gate = evaluateActionGate(
                code,
                act,
                canPerm,
                contextRecords,
                config,
              );
              if (!gate.visible) {
                return null;
              }
              const needsSelection =
                act.scope === 'batch' ||
                act.handler === 'openPage' ||
                act.handler === 'convert' ||
                act.handler === 'builtin.trace';
              const selectionDisabled =
                needsSelection && selectedRecords.length === 0;
              const disabled =
                !gate.enabled ||
                selectionDisabled ||
                actionMutation.isPending ||
                convertMutation.isPending;
              const variant =
                act.style === 'primary'
                  ? 'default'
                  : act.style === 'danger'
                    ? 'destructive'
                    : 'outline';
              return (
                <ActionButtonWithTooltip
                  key={act.code}
                  type="button"
                  variant={variant}
                  disabled={disabled}
                  disabledReason={
                    !gate.enabled ? gate.disabledReason : undefined
                  }
                  onClick={() =>
                    triggerRuntimeAction(
                      act,
                      selectedRecords,
                      act.scope === 'batch',
                    )
                  }
                >
                  {act.label}
                </ActionButtonWithTooltip>
              );
            })}

            {toolbarAndBatchDropdownActions.length > 0 ? (
              <CustomActionsDropdownButton
                actions={toolbarAndBatchDropdownActions}
                selectedRecords={selectedRecords}
                canPerm={canPerm}
                code={code}
                config={config}
                loading={actionMutation.isPending}
                onExecute={async (act) => {
                  triggerRuntimeAction(
                    act as PageAction,
                    selectedRecords,
                    (act as PageAction).scope === 'batch',
                    true,
                  );
                }}
              />
            ) : null}

            {toolbarExportGate.visible ? (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    type="button"
                    variant="outline"
                    disabled={
                      !toolbarExportGate.enabled || exportMutation.isPending
                    }
                  >
                    {exportMutation.isPending ? (
                      <Loader2 className="h-4 w-4 animate-spin" />
                    ) : (
                      <Download className="h-4 w-4" />
                    )}
                    {exportActionCfg?.label || '导出'}
                    <ChevronDown className="h-3.5 w-3.5 opacity-70" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-44">
                  <DropdownMenuItem
                    onSelect={() => exportMutation.mutate('xlsx')}
                  >
                    <FileSpreadsheet className="h-3.5 w-3.5" />
                    导出 Excel (.xlsx)
                  </DropdownMenuItem>
                  <DropdownMenuItem
                    onSelect={() => exportMutation.mutate('csv')}
                  >
                    <Download className="h-3.5 w-3.5" />
                    导出 CSV (.csv)
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            ) : null}

            {toolbarImportGate.visible ? (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    type="button"
                    variant="outline"
                    disabled={
                      !toolbarImportGate.enabled || downloadingTemplate
                    }
                  >
                    {downloadingTemplate ? (
                      <Loader2 className="h-4 w-4 animate-spin" />
                    ) : (
                      <Upload className="h-4 w-4" />
                    )}
                    {importActionCfg?.label || '导入'}
                    <ChevronDown className="h-3.5 w-3.5 opacity-70" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-48">
                  <DropdownMenuItem onSelect={() => setImportWizardOpen(true)}>
                    <Upload className="h-3.5 w-3.5" />
                    导入数据 (Excel / CSV)
                  </DropdownMenuItem>
                  <DropdownMenuItem
                    onSelect={async () => {
                      setDownloadingTemplate(true);
                      try {
                        const blob = await importApi.downloadTemplate(code);
                        triggerBlobDownload(
                          blob,
                          `${code}-import-template.xlsx`,
                        );
                        toast.success('导入模板下载已开始');
                      } catch {
                        // 拦截器已提示
                      } finally {
                        setDownloadingTemplate(false);
                      }
                    }}
                  >
                    <Download className="h-3.5 w-3.5" />
                    下载导入模板
                  </DropdownMenuItem>
                  <DropdownMenuItem onSelect={() => setImportLogsOpen(true)}>
                    <History className="h-3.5 w-3.5" />
                    导入记录
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            ) : null}

            <Button
              type="button"
              variant="outline"
              onClick={() => {
                setChangeLogRecordId(null);
                setChangeLogDrawerOpen(true);
              }}
            >
              <History className="h-4 w-4" />
              异动日志
            </Button>
          </>
        }
      />

      <QuerySchemeBar
        activeSchemeKey={activeSchemeKey}
        schemes={schemes}
        saving={saveSchemeMutation.isPending}
        saveDialogOpen={schemeDialogOpen}
        onSaveDialogOpenChange={setSchemeDialogOpen}
        onSelectBuiltin={handleSelectBuiltinScheme}
        onSelectUserScheme={handleSelectUserScheme}
        onSaveScheme={async ({ id, name, isDefault }) => {
          const conditionsToSave = serializeQuickFilterRows(
            currentFilterRows,
            filterableFields,
          );
          const queryJson = JSON.stringify({
            keyword: currentKeyword.trim(),
            conditions: conditionsToSave,
          });
          await saveSchemeMutation.mutateAsync({
            id,
            name,
            isDefault,
            queryJson,
          });
        }}
        onDeleteScheme={async (id) => {
          await deleteSchemeMutation.mutateAsync(id);
        }}
      />

      {pageQuery.isError ? (
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>列表查询失败</AlertTitle>
          <AlertDescription>
            {pageQuery.error instanceof Error
              ? pageQuery.error.message
              : '请检查筛选条件后重试'}
          </AlertDescription>
        </Alert>
      ) : null}

      <ListFieldOptionMapContext.Provider value={fieldOptionMap}>
        <DataTable<RuntimeRecord>
          data={rowsList}
        columns={columns}
        getRowId={(row, idx) =>
          row.id !== undefined && row.id !== null ? String(row.id) : String(idx)
        }
        loading={pageQuery.isLoading || pageQuery.isFetching}
        page={page}
        pageSize={pageSize}
        total={total}
        pageSizeOptions={[15, 30, 50, 100]}
        onPageChange={(nextPage, nextPageSize) => {
          setPage(nextPage);
          setPageSize(nextPageSize);
        }}
        onSortChange={(nextSortBy, nextSortDesc) => {
          setSortBy(nextSortBy);
          setSortDesc(nextSortDesc);
          setPage(1);
        }}
        enableRowSelection
        selectedRowKeys={selectedRowKeys}
        onSelectionChange={(keys) => setSelectedRowKeys(keys)}
        enableColumnVisibility={false}
        columnVisibility={columnVisibility}
        columnOrder={columnOrder}
        columnPinning={columnPinning}
        columnSizing={columnSizing}
        onColumnSizingChange={setColumnSizingDraft}
        enableColumnResizing
        renderHeaderExtra={(column) => {
          const field = businessFieldMap.get(column.id);
          if (!field || !field.list?.columnFilter) {
            return null;
          }
          const existing = appliedConditions.find(
            (c) => c.field === field.code,
          );
          const activeVal =
            existing?.value !== undefined && existing?.value !== null
              ? String(existing.value)
              : '';
          return (
            <ColumnHeaderFilterPopover
              field={field}
              activeValue={activeVal}
              options={fieldOptionMap.get(field.code) ?? []}
              onApply={(val) => handleColumnQuickFilter(field, val)}
              onClear={() => handleColumnQuickFilter(field, '')}
            />
          );
        }}
        renderExpandedRow={
          config.details.length > 0
            ? (row) => (
                <ExpandedDetailTabs
                  pageCode={code}
                  record={row}
                  details={config.details}
                  fieldPermissions={meta.fieldPermissions}
                />
              )
            : undefined
        }
        searchSlot={
          <div className="space-y-2">
            <div className="flex flex-wrap items-start gap-2">
              <div className="flex-1">
                <QuickFilterBuilder
                  keyword={currentKeyword}
                  onKeywordChange={setDraftKeyword}
                  rows={currentFilterRows}
                  onRowsChange={setDraftFilterRows}
                  filterableFields={filterableFields}
                  fieldOptionMap={fieldOptionMap}
                  onSearch={handleSearch}
                  onReset={handleResetFilters}
                  onOpenSaveScheme={() => setSchemeDialogOpen(true)}
                />
              </div>
              {isAuditEnabled ? (
                <SimpleSelect
                  aria-label="来源筛选"
                  value={noSourceFilter}
                  onValueChange={(val) => {
                    const next =
                      val === 'true' || val === 'false' ? val : 'all';
                    setNoSourceFilter(next);
                    setPage(1);
                  }}
                  className="h-8 w-32 text-xs"
                  options={[
                    { label: '来源：全部', value: 'all' },
                    { label: '仅无源', value: 'true' },
                    { label: '有源', value: 'false' },
                  ]}
                />
              ) : null}
            </div>
          </div>
        }
        actionsSlot={
          <div className="flex flex-wrap items-center gap-3">
            <label className="inline-flex cursor-pointer items-center gap-1.5 text-xs text-muted-foreground">
              <Switch
                aria-label="显示系统字段"
                checked={effectiveShowSystemFields}
                onCheckedChange={(checked) => {
                  const nextShow = checked === true;
                  setShowSystemFieldsDraft(nextShow);
                  void saveColumnsMutation.mutateAsync({
                    columns: effectiveColumnSettings,
                    showSystemFields: nextShow,
                    showPageSummary:
                      showPageSummaryDraft ??
                      columnsQuery.data?.showPageSummary ??
                      null,
                    showTotalSummary:
                      showTotalSummaryDraft ??
                      columnsQuery.data?.showTotalSummary ??
                      null,
                  });
                }}
              />
              <span>显示系统字段</span>
            </label>

            <ColumnSettingsPopover
              columns={columnSettingMetas}
              items={effectiveColumnSettings}
              hasSummaryColumns={hasAnySummaryCol}
              showPageSummary={effectiveShowPageSummary}
              showTotalSummary={effectiveShowTotalSummary}
              saving={saveColumnsMutation.isPending}
              onChange={(nextItems) => setColumnDraft(nextItems)}
              onShowPageSummaryChange={(nextShow) =>
                setShowPageSummaryDraft(nextShow)
              }
              onShowTotalSummaryChange={(nextShow) =>
                setShowTotalSummaryDraft(nextShow)
              }
              onSave={async (nextItems) => {
                const withWidths = nextItems.map((item) => ({
                  ...item,
                  width: columnSizing[item.code] ?? item.width ?? null,
                }));
                await saveColumnsMutation.mutateAsync({
                  columns: withWidths,
                  showSystemFields: effectiveShowSystemFields,
                  showPageSummary: effectiveShowPageSummary,
                  showTotalSummary: effectiveShowTotalSummary,
                });
                toast.success('列设置已保存');
              }}
              onReset={async () => {
                const resetItems = mergeColumnSettings(
                  columnSettingMetas,
                  undefined,
                );
                setColumnSizingDraft({});
                setColumnDraft(resetItems);
                setShowPageSummaryDraft(null);
                setShowTotalSummaryDraft(null);
                await saveColumnsMutation.mutateAsync({
                  columns: resetItems,
                  showSystemFields: false,
                  showPageSummary: null,
                  showTotalSummary: null,
                });
                toast.success('已恢复默认列设置');
              }}
            />
          </div>
        }
        footerSlot={
          hasAnySummaryCol &&
          rowsList.length > 0 &&
          (effectiveShowPageSummary || effectiveShowTotalSummary)
            ? (table) => {
                const leafCols = table.getVisibleLeafColumns();
                return (
                  <TableFooter>
                    {effectiveShowPageSummary ? (
                      <TableRow className="bg-muted/30 hover:bg-muted/30">
                        {leafCols.map((col) => {
                          if (col.id === '__index__') {
                            return (
                              <TableCell
                                key={col.id}
                                className="text-xs font-semibold text-foreground whitespace-nowrap"
                              >
                                本页合计
                              </TableCell>
                            );
                          }
                          const field = businessFieldMap.get(col.id);
                          return (
                            <TableCell
                              key={col.id}
                              className="text-xs font-semibold tabular-nums"
                            >
                              {field?.list?.summary
                                ? computeDetailSummary(rowsList, field)
                                : ''}
                            </TableCell>
                          );
                        })}
                      </TableRow>
                    ) : null}
                    {effectiveShowTotalSummary ? (
                      <TableRow className="bg-muted/50 hover:bg-muted/50">
                        {leafCols.map((col) => {
                          if (col.id === '__index__') {
                            return (
                              <TableCell
                                key={col.id}
                                className="text-xs font-semibold text-primary whitespace-nowrap"
                              >
                                全部合计
                              </TableCell>
                            );
                          }
                          const field = businessFieldMap.get(col.id);
                          return (
                            <TableCell
                              key={col.id}
                              className="text-xs font-semibold text-primary tabular-nums"
                            >
                              {field?.list?.summary
                                ? formatSummaryValue(
                                    pageSummaryMap[field.code],
                                    field,
                                  )
                                : ''}
                            </TableCell>
                          );
                        })}
                      </TableRow>
                    ) : null}
                  </TableFooter>
                );
              }
            : undefined
        }
        />
      </ListFieldOptionMapContext.Provider>

      {/* 抽屉模式详情编辑器 */}
      <RuntimeDetailView
        open={drawerOpen}
        mode="drawer"
        code={code}
        pageId={meta.pageId}
        pageName={meta.name || config.basic.name || code}
        config={config}
        recordId={drawerRecordId}
        fieldPermissions={meta.fieldPermissions}
        permissions={meta.permissions}
        onClose={() => {
          setDrawerOpen(false);
          setDrawerRecordId(null);
        }}
        onSaved={() => {
          setDrawerOpen(false);
          setDrawerRecordId(null);
        }}
      />

      {/* openPage 下推目标页面新建抽屉 */}
      {openPageDrawer ? (
        <RuntimeDetailView
          open={openPageDrawer.open}
          mode="drawer"
          code={openPageDrawer.code}
          pageId={openPageDrawer.pageId}
          pageName={openPageDrawer.pageName}
          config={openPageDrawer.config}
          recordId={null}
          fieldPermissions={openPageDrawer.fieldPermissions}
          permissions={openPageDrawer.permissions}
          initialData={openPageDrawer.initialData}
          sourceLink={openPageDrawer.sourceLink}
          onClose={() => setOpenPageDrawer(null)}
          onSaved={() => {
            setOpenPageDrawer(null);
            void queryClient.invalidateQueries({
              queryKey: ['lowcode-runtime', 'page', code],
            });
          }}
        />
      ) : null}

      {/* 删除 / 批量删除确认弹窗 */}
      <ConfirmDialog
        open={Boolean(deleteIds && deleteIds.length > 0)}
        onOpenChange={(next) => {
          if (!next) {
            setDeleteIds(null);
          }
        }}
        title={isBatchDelete ? '确认批量删除' : '确认删除'}
        description={
          isBatchDelete
            ? `确认删除选中的 ${deleteIds?.length ?? 0} 条记录吗？删除后主从数据将一并软删除。`
            : '确认删除该记录吗？删除后主从数据将一并软删除。'
        }
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          if (deleteIds && deleteIds.length > 0) {
            await deleteMutation.mutateAsync(deleteIds);
          }
        }}
      />

      {/* 行级/批量操作二次确认弹窗 */}
      <ConfirmDialog
        open={Boolean(pendingActionConfirm)}
        onOpenChange={(next) => {
          if (!next) setPendingActionConfirm(null);
        }}
        title={pendingActionConfirm?.action.label ?? '确认执行操作'}
        description={
          pendingActionConfirm?.action.confirmText ?? '确认执行该业务操作吗？'
        }
        confirmText="确认执行"
        cancelText="取消"
        variant="default"
        loading={actionMutation.isPending || convertMutation.isPending}
        onConfirm={async () => {
          if (!pendingActionConfirm) return;
          const target = pendingActionConfirm;
          setPendingActionConfirm(null);
          if (target.action.handler === 'convert' && target.ids.length > 0) {
            await convertMutation.mutateAsync({
              action: target.action,
              sourceId: target.ids[0],
            });
            return;
          }
          await actionMutation.mutateAsync({
            action: target.action,
            ids: target.ids,
            forceBatch: target.forceBatch,
          });
        }}
      />

      {/* 操作必填原因/意见/处理结果弹窗 */}
      <ActionInputDialog
        open={Boolean(pendingInputAction)}
        onOpenChange={(next) => {
          if (!next) setPendingInputAction(null);
        }}
        spec={
          pendingInputAction
            ? resolveActionPromptSpec(
                pendingInputAction.action.handler,
                pendingInputAction.action.label,
              )
            : null
        }
        loading={actionMutation.isPending}
        onSubmit={async (payload) => {
          if (!pendingInputAction) return;
          const target = pendingInputAction;
          setPendingInputAction(null);
          await actionMutation.mutateAsync({
            action: target.action,
            ids: target.ids,
            request: payload,
            forceBatch: target.forceBatch,
          });
        }}
      />

      {/* 仓间调拨调入确认逐行录入弹窗 */}
      {pendingTransferConfirm ? (
        <TransferConfirmActionDialog
          open
          onOpenChange={(next) => {
            if (!next) setPendingTransferConfirm(null);
          }}
          pageCode={code}
          recordId={pendingTransferConfirm.recordId}
          actionLabel={pendingTransferConfirm.action.label}
          config={config}
          loading={actionMutation.isPending}
          onSubmit={async (request) => {
            const target = pendingTransferConfirm;
            setPendingTransferConfirm(null);
            await actionMutation.mutateAsync({
              action: target.action,
              ids: [target.recordId],
              request,
              forceBatch: target.forceBatch,
            });
          }}
        />
      ) : null}

      {/* warn 提示级规则二次确认弹窗 */}
      <WarningAckDialog
        open={Boolean(pendingWarningRetry)}
        onOpenChange={(next) => {
          if (!next) setPendingWarningRetry(null);
        }}
        warnings={pendingWarningRetry?.warnings ?? []}
        loading={actionMutation.isPending}
        onConfirm={async () => {
          if (!pendingWarningRetry) return;
          const retry = pendingWarningRetry;
          setPendingWarningRetry(null);
          const mergedAck = Array.from(
            new Set([
              ...retry.acknowledged,
              ...retry.warnings.map((w) => w.ruleId),
            ]),
          );
          await actionMutation.mutateAsync({
            action: retry.action,
            ids: retry.ids,
            forceBatch: retry.forceBatch,
            request: {
              ...retry.request,
              acknowledgedWarnings: mergedAck,
            },
          });
        }}
      />

      {/* 批量操作逐单执行结果摘要弹窗 */}
      <BatchActionResultDialog
        open={Boolean(batchResultState)}
        onOpenChange={(next) => {
          if (!next) setBatchResultState(null);
        }}
        actionLabel={batchResultState?.actionLabel}
        result={batchResultState?.result ?? null}
      />

      {/* 多打印模板选择弹窗（行内打印无默认模板时触发） */}
      <Dialog
        open={templatePickerOpen}
        onOpenChange={(next) => {
          setTemplatePickerOpen(next);
          if (!next) {
            setPendingPrintIds([]);
          }
        }}
      >
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>选择打印模板</DialogTitle>
            <DialogDescription>
              该页面绑定了多个打印模板，请选择一个模板进行打印预览。
            </DialogDescription>
          </DialogHeader>
          <RadioGroup
            value={selectedTemplateCode}
            onValueChange={setSelectedTemplateCode}
            className="gap-2.5 py-1"
          >
            {printTemplateOptions.map((opt) => {
              const radioId = `print-tpl-${opt.templateCode}`;
              return (
                <div
                  key={opt.templateCode}
                  className="flex items-center gap-3 rounded-lg border border-border px-3.5 py-2.5 hover:bg-muted/40"
                >
                  <RadioGroupItem id={radioId} value={opt.templateCode} />
                  <Label
                    htmlFor={radioId}
                    className="flex flex-1 cursor-pointer items-center justify-between gap-2 font-normal"
                  >
                    <span className="font-medium text-foreground">
                      {opt.label}
                    </span>
                    {opt.isDefault ? <Badge variant="info">默认</Badge> : null}
                  </Label>
                </div>
              );
            })}
          </RadioGroup>
          <DialogFooter>
            <Button
              variant="outline"
              onClick={() => {
                setTemplatePickerOpen(false);
                setPendingPrintIds([]);
              }}
            >
              取消
            </Button>
            <Button
              disabled={printingLoading}
              onClick={async () => {
                const picked =
                  printTemplateOptions.find(
                    (t) => t.templateCode === selectedTemplateCode,
                  ) ?? printTemplateOptions[0];
                if (!picked) return;
                setTemplatePickerOpen(false);
                const tpl =
                  picked.template ??
                  (await printTemplatesApi.getByCode(picked.templateCode));
                await openPrintPreviewWithTemplate(tpl, pendingPrintIds);
              }}
            >
              确认预览
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <PrintPreviewModal
        open={printPreviewOpen}
        template={activePrintTemplate}
        data={printRecords}
        onClose={() => {
          setPrintPreviewOpen(false);
          setActivePrintTemplate(null);
          setPrintRecords([]);
        }}
      />

      <ImportWizardDialog
        open={importWizardOpen}
        code={code}
        pageName={meta.name || config.basic.name || code}
        onOpenChange={setImportWizardOpen}
        onImported={async () => {
          await queryClient.invalidateQueries({
            queryKey: ['lowcode-runtime', 'page', code],
          });
          await queryClient.invalidateQueries({
            queryKey: ['lowcode-runtime', 'change-logs', code],
          });
        }}
        onOpenLogs={() => setImportLogsOpen(true)}
      />

      <ImportLogsDrawer
        open={importLogsOpen}
        code={code}
        pageName={meta.name || config.basic.name || code}
        onOpenChange={setImportLogsOpen}
      />

      <RecordChangeLogDrawer
        open={changeLogDrawerOpen}
        code={code}
        pageName={meta.name || config.basic.name || code}
        recordId={changeLogRecordId}
        onOpenChange={(next) => {
          setChangeLogDrawerOpen(next);
          if (!next) {
            setChangeLogRecordId(null);
          }
        }}
      />

      <DocTraceDrawer
        open={Boolean(traceTarget)}
        onOpenChange={(next) => {
          if (!next) {
            setTraceTarget(null);
          }
        }}
        pageCode={code}
        recordId={traceTarget?.recordId ?? null}
        docNo={traceTarget?.docNo}
      />

      <OverrideReasonDialog
        open={Boolean(pendingOverrideRetry)}
        onOpenChange={(next) => {
          if (!next) setPendingOverrideRetry(null);
        }}
        message={pendingOverrideRetry?.message}
        loading={actionMutation.isPending || convertMutation.isPending}
        onSubmit={async (overrideReason) => {
          if (!pendingOverrideRetry) return;
          const retry = pendingOverrideRetry;
          setPendingOverrideRetry(null);
          if (retry.kind === 'convert' && retry.ids.length > 0) {
            await convertMutation.mutateAsync({
              action: retry.action,
              sourceId: retry.ids[0],
              overrideReason,
            });
            return;
          }
          await actionMutation.mutateAsync({
            action: retry.action,
            ids: retry.ids,
            forceBatch: retry.forceBatch,
            request: {
              ...retry.request,
              overrideReason,
            },
          });
        }}
      />
    </div>
  );
}
