import { useCallback, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  Download,
  Eye,
  Loader2,
  RotateCcw,
  Search,
  Trash2,
} from 'lucide-react';
import { useInRouterContext, useSearchParams } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuthStore } from '@/app/stores/authStore';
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
import { SimpleSelect } from '@/components/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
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
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { cn } from '@/lib/utils';
import type { PagedResult } from '@/shared/api/types';
import { logsApi } from './api';
import type {
  AnyLogDto,
  CleanLogType,
  CleanLogsRequest,
  DiffLogDto,
  ExLogDto,
  LoginLogDto,
  LogQueryMap,
  LogRecordMap,
  LogType,
  OpLogDto,
} from './types';

const LOG_TYPE_LABELS: Record<CleanLogType, string> = {
  all: '全部日志',
  login: '登录日志',
  op: '操作日志',
  ex: '异常日志',
  diff: '数据变更日志',
};

const LOG_TABS: Array<{ key: LogType; label: string }> = [
  { key: 'login', label: '登录日志' },
  { key: 'op', label: '操作日志' },
  { key: 'ex', label: '异常日志' },
  { key: 'diff', label: '数据变更日志' },
];

const DIFF_TYPE_META: Record<
  string,
  { label: string; variant: BadgeProps['variant'] }
> = {
  Insert: { label: '新增', variant: 'success' },
  Update: { label: '更新', variant: 'info' },
  Delete: { label: '删除', variant: 'destructive' },
};

const KEYWORD_PLACEHOLDERS: Record<LogType, string> = {
  login: '账号 / IP / 租户编码',
  op: '模块 / 动作 / URL / 操作人',
  ex: '异常类型 / 信息 / URL / TraceId',
  diff: '表名 / 主键 / 操作人',
};

interface TabFilterDraft {
  keyword: string;
  traceId: string;
  success: string;
  resultCode: string;
  diffType: string;
  startTime: string;
  endTime: string;
}

type FilterDraftMap = Record<LogType, TabFilterDraft>;

function createEmptyDraft(traceId = ''): TabFilterDraft {
  return {
    keyword: '',
    traceId,
    success: '',
    resultCode: '',
    diffType: '',
    startTime: '',
    endTime: '',
  };
}

function createInitialDrafts(initialTraceId = ''): FilterDraftMap {
  return {
    login: createEmptyDraft(),
    op: createEmptyDraft(initialTraceId),
    ex: createEmptyDraft(initialTraceId),
    diff: createEmptyDraft(initialTraceId),
  };
}

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function formatTextSafely(value?: string | null): string {
  if (!value || !value.trim()) {
    return '-';
  }
  try {
    const parsed: unknown = JSON.parse(value);
    return JSON.stringify(parsed, null, 2);
  } catch {
    return value;
  }
}

function tryParseJsonObject(
  value?: string | null,
): Record<string, unknown> | null {
  if (!value || !value.trim()) {
    return null;
  }
  try {
    const parsed: unknown = JSON.parse(value);
    if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
    return null;
  } catch {
    return null;
  }
}

function stringifyFieldValue(value: unknown, exists: boolean): string {
  if (!exists) {
    return '(无)';
  }
  if (value === null) {
    return 'null';
  }
  if (value === undefined) {
    return 'undefined';
  }
  if (typeof value === 'string') {
    return value;
  }
  return JSON.stringify(value);
}

interface DiffFieldRow {
  key: string;
  before: string;
  after: string;
  changed: boolean;
}

function buildDiffFieldRows(
  beforeJson?: string | null,
  afterJson?: string | null,
): { canCompare: boolean; rows: DiffFieldRow[] } {
  const beforeObj = tryParseJsonObject(beforeJson);
  const afterObj = tryParseJsonObject(afterJson);
  if (!beforeObj && !afterObj) {
    return { canCompare: false, rows: [] };
  }

  const keys = Array.from(
    new Set([...Object.keys(beforeObj ?? {}), ...Object.keys(afterObj ?? {})]),
  );

  const rows = keys.map((key) => {
    const hasBefore = Boolean(
      beforeObj && Object.prototype.hasOwnProperty.call(beforeObj, key),
    );
    const hasAfter = Boolean(
      afterObj && Object.prototype.hasOwnProperty.call(afterObj, key),
    );
    const beforeStr = stringifyFieldValue(beforeObj?.[key], hasBefore);
    const afterStr = stringifyFieldValue(afterObj?.[key], hasAfter);
    return {
      key,
      before: beforeStr,
      after: afterStr,
      changed: hasBefore !== hasAfter || beforeStr !== afterStr,
    };
  });

  return { canCompare: true, rows };
}

function parseIsoBoundary(input: string): string | undefined {
  const trimmed = input.trim();
  if (!trimmed) {
    return undefined;
  }
  const parsed = dayjs(trimmed);
  return parsed.isValid() ? parsed.toISOString() : undefined;
}

function buildExportParams(query: object): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(query)) {
    if (key === 'page' || key === 'pageSize' || value === undefined || value === '') {
      continue;
    }
    result[key] = value;
  }
  return result;
}

function triggerBlobDownload(blob: Blob, filename: string) {
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = filename;
  document.body.appendChild(anchor);
  anchor.click();
  document.body.removeChild(anchor);
  URL.revokeObjectURL(url);
}

function createInitialQueries(initialTraceId = ''): LogQueryMap {
  const tracePatch = initialTraceId ? { traceId: initialTraceId } : {};
  return {
    login: { page: 1, pageSize: 10 },
    op: { page: 1, pageSize: 10, ...tracePatch },
    ex: { page: 1, pageSize: 10, ...tracePatch },
    diff: { page: 1, pageSize: 10, ...tracePatch },
  };
}

interface DetailState {
  type: LogType;
  record: AnyLogDto;
}

function fetchLogPage(
  type: LogType,
  queries: LogQueryMap,
): Promise<PagedResult<AnyLogDto>> {
  switch (type) {
    case 'login':
      return logsApi.pageLogin(queries.login);
    case 'op':
      return logsApi.pageOp(queries.op);
    case 'ex':
      return logsApi.pageEx(queries.ex);
    case 'diff':
      return logsApi.pageDiff(queries.diff);
  }
}

function fetchLogDetail(type: LogType, id: string): Promise<AnyLogDto> {
  switch (type) {
    case 'login':
      return logsApi.getLogin(id);
    case 'op':
      return logsApi.getOp(id);
    case 'ex':
      return logsApi.getEx(id);
    case 'diff':
      return logsApi.getDiff(id);
  }
}

interface DetailField {
  label: string;
  value: React.ReactNode;
  span?: 1 | 2;
}

function DetailDescriptions({ items }: { items: DetailField[] }) {
  return (
    <dl className="grid grid-cols-1 divide-y divide-border overflow-hidden rounded-lg border border-border sm:grid-cols-2 sm:divide-x">
      {items.map((item) => (
        <div
          key={item.label}
          className={cn(
            'flex flex-col gap-1 px-3.5 py-2.5 text-sm',
            item.span === 2 && 'sm:col-span-2',
          )}
        >
          <dt className="text-xs font-medium text-muted-foreground">
            {item.label}
          </dt>
          <dd className="min-w-0 break-words text-foreground">{item.value}</dd>
        </div>
      ))}
    </dl>
  );
}

function LogDetailBody({
  type,
  record,
  onFilterTraceId,
}: {
  type: LogType;
  record: AnyLogDto;
  onFilterTraceId?: (traceId: string, targetTab?: LogType) => void;
}) {
  if (type === 'login') {
    const item = record as LoginLogDto;
    return (
      <DetailDescriptions
        items={[
          { label: '日志 ID', value: <span className="font-mono text-xs">{item.id}</span> },
          { label: '租户编码', value: item.tenantCode || '-' },
          { label: '登录账号', value: item.account },
          { label: '终端', value: item.client || '-' },
          {
            label: '登录结果',
            value: (
              <Badge variant={item.success ? 'success' : 'destructive'}>
                {item.success ? '成功' : '失败'}
              </Badge>
            ),
          },
          { label: 'IP 地址', value: item.ip || '-' },
          { label: '登录时间', value: formatDateTime(item.createdAt), span: 2 },
          { label: '失败原因', value: item.failReason || '-', span: 2 },
          {
            label: 'User-Agent',
            value: (
              <span className="break-all text-xs text-muted-foreground">
                {item.userAgent || '-'}
              </span>
            ),
            span: 2,
          },
        ]}
      />
    );
  }

  if (type === 'op') {
    const item = record as OpLogDto;
    const isOk = item.resultCode === 200 || item.resultCode === 0;
    return (
      <div className="space-y-4">
        <DetailDescriptions
          items={[
            { label: '日志 ID', value: <span className="font-mono text-xs">{item.id}</span> },
            { label: '模块', value: item.module },
            { label: '动作', value: item.action },
            {
              label: '请求方法',
              value: <Badge variant="secondary">{item.method}</Badge>,
            },
            {
              label: '请求路径',
              value: (
                <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs break-all">
                  {item.url}
                </code>
              ),
              span: 2,
            },
            {
              label: '结果状态码',
              value: (
                <Badge variant={isOk ? 'success' : 'destructive'}>
                  {item.resultCode}
                </Badge>
              ),
            },
            { label: '耗时', value: `${item.elapsedMs} ms` },
            { label: '操作账号', value: item.operatorAccount || '-' },
            { label: '操作人 ID', value: item.operatorId || '-' },
            { label: 'IP 地址', value: item.ip || '-' },
            { label: '操作时间', value: formatDateTime(item.createdAt) },
            {
              label: 'TraceId',
              value: item.traceId ? (
                <div className="flex flex-wrap items-center gap-2">
                  <code className="font-mono text-xs">{item.traceId}</code>
                  {onFilterTraceId ? (
                    <>
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        className="h-6 px-2 text-[11px]"
                        onClick={() => onFilterTraceId(item.traceId!, 'ex')}
                      >
                        查同链异常
                      </Button>
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        className="h-6 px-2 text-[11px]"
                        onClick={() => onFilterTraceId(item.traceId!, 'diff')}
                      >
                        查同链变更
                      </Button>
                    </>
                  ) : null}
                </div>
              ) : (
                '-'
              ),
              span: 2,
            },
            {
              label: 'User-Agent',
              value: (
                <span className="break-all text-xs text-muted-foreground">
                  {item.userAgent || '-'}
                </span>
              ),
              span: 2,
            },
          ]}
        />

        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">请求参数</h4>
          <pre
            data-testid="log-request-params"
            className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
          >
            {formatTextSafely(item.requestParams)}
          </pre>
        </div>
      </div>
    );
  }

  if (type === 'ex') {
    const item = record as ExLogDto;
    return (
      <div className="space-y-4">
        <DetailDescriptions
          items={[
            { label: '日志 ID', value: <span className="font-mono text-xs">{item.id}</span> },
            {
              label: '异常类型',
              value: <Badge variant="destructive">{item.exceptionType}</Badge>,
            },
            {
              label: '请求方法',
              value: <Badge variant="secondary">{item.method}</Badge>,
            },
            { label: '用户 ID', value: item.userId || '-' },
            {
              label: '请求路径',
              value: (
                <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs break-all">
                  {item.url}
                </code>
              ),
              span: 2,
            },
            { label: 'IP 地址', value: item.ip || '-' },
            { label: '发生时间', value: formatDateTime(item.createdAt) },
            {
              label: 'TraceId',
              value: (
                <pre
                  data-testid="ex-trace-id"
                  className="m-0 font-mono text-xs whitespace-pre-wrap break-all text-foreground"
                >
                  {item.traceId || '-'}
                </pre>
              ),
              span: 2,
            },
            { label: '异常信息', value: item.message, span: 2 },
          ]}
        />

        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">请求参数</h4>
          <pre
            data-testid="log-request-params"
            className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
          >
            {formatTextSafely(item.requestParams)}
          </pre>
        </div>

        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">异常堆栈</h4>
          <pre
            data-testid="ex-stack-trace"
            className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
          >
            {item.stackTrace || '-'}
          </pre>
        </div>
      </div>
    );
  }

  const item = record as DiffLogDto;
  const diffMeta = DIFF_TYPE_META[item.diffType] ?? {
    label: item.diffType,
    variant: 'secondary' as const,
  };
  const diffComparison = buildDiffFieldRows(item.beforeJson, item.afterJson);

  return (
    <div className="space-y-4">
      <DetailDescriptions
        items={[
          { label: '日志 ID', value: <span className="font-mono text-xs">{item.id}</span> },
          {
            label: '变更类型',
            value: <Badge variant={diffMeta.variant}>{diffMeta.label}</Badge>,
          },
          { label: '数据表', value: item.tableName },
          { label: '主键值', value: item.primaryKey },
          { label: '操作账号', value: item.operatorAccount || '-' },
          { label: '操作人 ID', value: item.operatorId || '-' },
          { label: '变更时间', value: formatDateTime(item.createdAt) },
          {
            label: 'TraceId',
            value: item.traceId ? (
              <div className="flex flex-wrap items-center gap-2">
                <code className="font-mono text-xs">{item.traceId}</code>
                {onFilterTraceId ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="h-6 px-2 text-[11px]"
                    onClick={() => onFilterTraceId(item.traceId!, 'op')}
                  >
                    查同链操作
                  </Button>
                ) : null}
              </div>
            ) : (
              '-'
            ),
          },
        ]}
      />

      {diffComparison.canCompare ? (
        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">字段变更对比</h4>
          <div className="overflow-hidden rounded-lg border border-border">
            <Table>
              <TableHeader>
                <TableRow className="hover:bg-transparent">
                  <TableHead className="w-36">字段</TableHead>
                  <TableHead>变更前</TableHead>
                  <TableHead>变更后</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {diffComparison.rows.map((row) => (
                  <TableRow
                    key={row.key}
                    className={cn(row.changed && 'bg-amber-50/50 dark:bg-amber-950/20')}
                  >
                    <TableCell>
                      <div className="flex flex-wrap items-center gap-1.5">
                        <span className={cn(row.changed && 'font-semibold')}>
                          {row.key}
                        </span>
                        {row.changed ? (
                          <Badge variant="warning">已变更</Badge>
                        ) : null}
                      </div>
                    </TableCell>
                    <TableCell className="font-mono text-xs break-all text-muted-foreground">
                      {row.before}
                    </TableCell>
                    <TableCell
                      className={cn(
                        'font-mono text-xs break-all',
                        row.changed ? 'font-semibold text-foreground' : 'text-muted-foreground',
                      )}
                    >
                      {row.after}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </div>
      ) : null}

      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">变更前 JSON</h4>
          <pre
            data-testid="diff-before-json"
            className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
          >
            {formatTextSafely(item.beforeJson)}
          </pre>
        </div>
        <div className="space-y-1.5">
          <h4 className="text-sm font-semibold text-foreground">变更后 JSON</h4>
          <pre
            data-testid="diff-after-json"
            className="max-h-72 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs leading-relaxed whitespace-pre-wrap break-all text-foreground"
          >
            {formatTextSafely(item.afterJson)}
          </pre>
        </div>
      </div>
    </div>
  );
}

function resolveInitialTab(
  rawTab: string | null | undefined,
  hasTraceId: boolean,
): LogType {
  if (rawTab === 'login' || rawTab === 'op' || rawTab === 'ex' || rawTab === 'diff') {
    return rawTab;
  }
  return hasTraceId ? 'op' : 'login';
}

function LogsPageContent({
  urlTraceId = '',
  urlTab = null,
  onSyncTraceId,
}: {
  urlTraceId?: string;
  urlTab?: string | null;
  onSyncTraceId?: (traceId: string) => void;
}) {
  const queryClient = useQueryClient();
  const user = useAuthStore((s) => s.user);
  const trimmedInitialTrace = urlTraceId.trim();

  const [activeTab, setActiveTab] = useState<LogType>(() =>
    resolveInitialTab(urlTab, Boolean(trimmedInitialTrace)),
  );
  const [tabQueries, setTabQueries] = useState<LogQueryMap>(() =>
    createInitialQueries(trimmedInitialTrace),
  );
  const [filterDrafts, setFilterDrafts] = useState<FilterDraftMap>(() =>
    createInitialDrafts(trimmedInitialTrace),
  );
  const [detailState, setDetailState] = useState<DetailState | null>(null);
  const [prevUrlTraceId, setPrevUrlTraceId] = useState(trimmedInitialTrace);

  if (trimmedInitialTrace !== prevUrlTraceId) {
    setPrevUrlTraceId(trimmedInitialTrace);
    if (trimmedInitialTrace) {
      if (urlTab === 'op' || urlTab === 'ex' || urlTab === 'diff') {
        setActiveTab(urlTab);
      } else if (activeTab === 'login') {
        setActiveTab('op');
      }
      setFilterDrafts((prev) => ({
        ...prev,
        op: { ...prev.op, traceId: trimmedInitialTrace },
        ex: { ...prev.ex, traceId: trimmedInitialTrace },
        diff: { ...prev.diff, traceId: trimmedInitialTrace },
      }));
      setTabQueries((prev) => ({
        ...prev,
        op: { ...prev.op, page: 1, traceId: trimmedInitialTrace },
        ex: { ...prev.ex, page: 1, traceId: trimmedInitialTrace },
        diff: { ...prev.diff, page: 1, traceId: trimmedInitialTrace },
      }));
    }
  }

  const [cleanModalOpen, setCleanModalOpen] = useState(false);
  const [cleanForm, setCleanForm] = useState<{
    logType: CleanLogType;
    retainDays: string;
  }>({
    logType: 'login',
    retainDays: '30',
  });
  const [cleanError, setCleanError] = useState<string | null>(null);
  const [pendingClean, setPendingClean] = useState<CleanLogsRequest | null>(null);

  const currentQuery = tabQueries[activeTab];
  const currentDraft = filterDrafts[activeTab];

  const logsQuery = useQuery({
    queryKey: ['logs', activeTab, currentQuery],
    queryFn: () => fetchLogPage(activeTab, tabQueries),
  });

  const detailQuery = useQuery({
    queryKey: ['logs', 'detail', detailState?.type, detailState?.record.id],
    queryFn: () => fetchLogDetail(detailState!.type, detailState!.record.id),
    enabled: Boolean(detailState),
  });

  const exportMutation = useMutation({
    mutationFn: async () => {
      const exportParams = buildExportParams(currentQuery);
      return logsApi.exportLogs(activeTab, exportParams);
    },
    onSuccess: (blob) => {
      const filename = `logs-${activeTab}-${dayjs().format('YYYYMMDDHHmmss')}.csv`;
      triggerBlobDownload(blob, filename);
      toast.success('日志导出成功');
    },
  });

  const cleanMutation = useMutation({
    mutationFn: (payload: CleanLogsRequest) => logsApi.cleanLogs(payload),
    onSuccess: async (res) => {
      toast.success(`清理完成，共删除 ${res.deletedCount} 条日志`);
      setPendingClean(null);
      setCleanModalOpen(false);
      await queryClient.invalidateQueries({ queryKey: ['logs'] });
    },
  });

  const updateDraft = (patch: Partial<TabFilterDraft>) => {
    setFilterDrafts((prev) => ({
      ...prev,
      [activeTab]: {
        ...prev[activeTab],
        ...patch,
      },
    }));
  };

  const applySearch = () => {
    const draft = filterDrafts[activeTab];
    const keyword = draft.keyword.trim() || undefined;
    const traceId = draft.traceId.trim() || undefined;
    const startTime = parseIsoBoundary(draft.startTime);
    const endTime = parseIsoBoundary(draft.endTime);
    const pageSize = currentQuery.pageSize ?? 10;

    setTabQueries((prev) => {
      if (activeTab === 'login') {
        const success =
          draft.success === 'true'
            ? true
            : draft.success === 'false'
              ? false
              : undefined;
        return {
          ...prev,
          login: {
            page: 1,
            pageSize,
            ...(keyword ? { keyword } : {}),
            ...(success !== undefined ? { success } : {}),
            ...(startTime ? { startTime } : {}),
            ...(endTime ? { endTime } : {}),
          },
        };
      }

      if (activeTab === 'op') {
        const parsedCode = draft.resultCode ? Number(draft.resultCode) : undefined;
        return {
          ...prev,
          op: {
            page: 1,
            pageSize,
            ...(keyword ? { keyword } : {}),
            ...(traceId ? { traceId } : {}),
            ...(parsedCode !== undefined && !Number.isNaN(parsedCode)
              ? { resultCode: parsedCode }
              : {}),
            ...(startTime ? { startTime } : {}),
            ...(endTime ? { endTime } : {}),
          },
        };
      }

      if (activeTab === 'ex') {
        return {
          ...prev,
          ex: {
            page: 1,
            pageSize,
            ...(keyword ? { keyword } : {}),
            ...(traceId ? { traceId } : {}),
            ...(startTime ? { startTime } : {}),
            ...(endTime ? { endTime } : {}),
          },
        };
      }

      const diffType = draft.diffType.trim() || undefined;
      return {
        ...prev,
        diff: {
          page: 1,
          pageSize,
          ...(keyword ? { keyword } : {}),
          ...(traceId ? { traceId } : {}),
          ...(diffType ? { diffType } : {}),
          ...(startTime ? { startTime } : {}),
          ...(endTime ? { endTime } : {}),
        },
      };
    });
  };

  const applyTraceIdAcrossTabs = useCallback(
    (traceId: string, targetTab?: LogType) => {
      const trimmed = traceId.trim();
      if (!trimmed) {
        return;
      }
      setPrevUrlTraceId(trimmed);
      setFilterDrafts((prev) => ({
        ...prev,
        op: { ...prev.op, traceId: trimmed },
        ex: { ...prev.ex, traceId: trimmed },
        diff: { ...prev.diff, traceId: trimmed },
      }));
      setTabQueries((prev) => ({
        ...prev,
        op: { ...prev.op, page: 1, traceId: trimmed },
        ex: { ...prev.ex, page: 1, traceId: trimmed },
        diff: { ...prev.diff, page: 1, traceId: trimmed },
      }));
      if (targetTab && targetTab !== 'login') {
        setActiveTab(targetTab);
        setDetailState(null);
      }
      onSyncTraceId?.(trimmed);
    },
    [onSyncTraceId],
  );

  const handleReset = () => {
    const pageSize = currentQuery.pageSize ?? 10;
    setFilterDrafts((prev) => ({
      ...prev,
      [activeTab]: createEmptyDraft(),
    }));
    setTabQueries((prev) => ({
      ...prev,
      [activeTab]: { page: 1, pageSize },
    }));
    if (activeTab !== 'login') {
      onSyncTraceId?.('');
    }
  };

  const handlePageChange = (page: number, pageSize: number) => {
    setTabQueries((prev) => ({
      ...prev,
      [activeTab]: {
        ...prev[activeTab],
        page,
        pageSize,
      },
    }));
  };

  const openCleanModal = () => {
    setCleanForm({
      logType: activeTab,
      retainDays: '30',
    });
    setCleanError(null);
    setCleanModalOpen(true);
  };

  const handleCleanNext = (event: React.FormEvent) => {
    event.preventDefault();
    const trimmed = cleanForm.retainDays.trim();
    const days = trimmed === '' ? Number.NaN : Number(trimmed);
    if (!Number.isFinite(days) || days < 0 || !Number.isInteger(days)) {
      setCleanError('请输入大于等于 0 的整数保留天数');
      return;
    }
    setCleanError(null);
    setPendingClean({
      logType: cleanForm.logType,
      retainDays: days,
    });
    setCleanModalOpen(false);
  };

  const openDetailDrawer = <T extends LogType>(
    type: T,
    record: LogRecordMap[T],
  ) => {
    setDetailState({ type, record });
  };

  const loginColumns = useMemo<ColumnDef<LoginLogDto>[]>(
    () => [
      {
        accessorKey: 'account',
        header: '登录账号',
        size: 150,
        cell: ({ row }) => (
          <span className="font-medium text-foreground">
            {row.original.account}
          </span>
        ),
      },
      {
        accessorKey: 'tenantCode',
        header: '租户编码',
        size: 130,
        cell: ({ row }) => (
          <span className="text-muted-foreground">
            {row.original.tenantCode || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'client',
        header: '终端',
        size: 90,
        cell: ({ row }) => (
          <span className="text-muted-foreground">
            {row.original.client || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'success',
        header: '登录结果',
        size: 110,
        cell: ({ row }) => (
          <Badge variant={row.original.success ? 'success' : 'destructive'}>
            {row.original.success ? '成功' : '失败'}
          </Badge>
        ),
      },
      {
        accessorKey: 'failReason',
        header: '失败原因',
        cell: ({ row }) => (
          <span className="text-muted-foreground">
            {row.original.failReason || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'ip',
        header: 'IP 地址',
        size: 140,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.ip || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'createdAt',
        header: '登录时间',
        size: 180,
        cell: ({ row }) => (
          <span className="tabular-nums text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 90,
        cell: ({ row }) => (
          <Button
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary hover:text-primary"
            onClick={() => openDetailDrawer('login', row.original)}
          >
            <Eye className="h-3.5 w-3.5" />
            详情
          </Button>
        ),
      },
    ],
    [],
  );

  const opColumns = useMemo<ColumnDef<OpLogDto>[]>(
    () => [
      {
        accessorKey: 'module',
        header: '模块',
        size: 130,
      },
      {
        accessorKey: 'action',
        header: '动作',
        size: 140,
      },
      {
        accessorKey: 'method',
        header: '方法',
        size: 90,
        cell: ({ row }) => <Badge variant="secondary">{row.original.method}</Badge>,
      },
      {
        accessorKey: 'url',
        header: '请求路径',
        cell: ({ row }) => (
          <code className="font-mono text-xs text-muted-foreground">
            {row.original.url}
          </code>
        ),
      },
      {
        accessorKey: 'resultCode',
        header: '结果码',
        size: 100,
        cell: ({ row }) => {
          const isOk =
            row.original.resultCode === 200 || row.original.resultCode === 0;
          return (
            <Badge variant={isOk ? 'success' : 'destructive'}>
              {row.original.resultCode}
            </Badge>
          );
        },
      },
      {
        accessorKey: 'elapsedMs',
        header: '耗时(ms)',
        size: 100,
        cell: ({ row }) => (
          <span className="tabular-nums">{row.original.elapsedMs}</span>
        ),
      },
      {
        accessorKey: 'operatorAccount',
        header: '操作人',
        size: 120,
        cell: ({ row }) => (
          <span className="text-muted-foreground">
            {row.original.operatorAccount || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'traceId',
        header: 'TraceId',
        size: 160,
        cell: ({ row }) =>
          row.original.traceId ? (
            <button
              type="button"
              onClick={() => applyTraceIdAcrossTabs(row.original.traceId!)}
              className="cursor-pointer rounded bg-sky-50 px-1.5 py-0.5 font-mono text-xs text-sky-700 underline-offset-2 hover:underline dark:bg-sky-950/60 dark:text-sky-300"
              title="点击按此 TraceId 过滤"
            >
              {row.original.traceId}
            </button>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'createdAt',
        header: '操作时间',
        size: 180,
        cell: ({ row }) => (
          <span className="tabular-nums text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 90,
        cell: ({ row }) => (
          <Button
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary hover:text-primary"
            onClick={() => openDetailDrawer('op', row.original)}
          >
            <Eye className="h-3.5 w-3.5" />
            详情
          </Button>
        ),
      },
    ],
    [applyTraceIdAcrossTabs],
  );

  const exColumns = useMemo<ColumnDef<ExLogDto>[]>(
    () => [
      {
        accessorKey: 'exceptionType',
        header: '异常类型',
        size: 180,
        cell: ({ row }) => (
          <Badge variant="destructive">{row.original.exceptionType}</Badge>
        ),
      },
      {
        accessorKey: 'message',
        header: '异常信息',
        cell: ({ row }) => (
          <span className="line-clamp-1 text-foreground">
            {row.original.message}
          </span>
        ),
      },
      {
        accessorKey: 'method',
        header: '方法',
        size: 85,
        cell: ({ row }) => <Badge variant="secondary">{row.original.method}</Badge>,
      },
      {
        accessorKey: 'url',
        header: '请求路径',
        cell: ({ row }) => (
          <code className="font-mono text-xs text-muted-foreground">
            {row.original.url}
          </code>
        ),
      },
      {
        accessorKey: 'traceId',
        header: 'TraceId',
        size: 160,
        cell: ({ row }) =>
          row.original.traceId ? (
            <button
              type="button"
              onClick={() => applyTraceIdAcrossTabs(row.original.traceId!)}
              className="cursor-pointer rounded bg-sky-50 px-1.5 py-0.5 font-mono text-xs text-sky-700 underline-offset-2 hover:underline dark:bg-sky-950/60 dark:text-sky-300"
              title="点击按此 TraceId 过滤"
            >
              {row.original.traceId}
            </button>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'ip',
        header: 'IP 地址',
        size: 130,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.ip || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'createdAt',
        header: '发生时间',
        size: 180,
        cell: ({ row }) => (
          <span className="tabular-nums text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 90,
        cell: ({ row }) => (
          <Button
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary hover:text-primary"
            onClick={() => openDetailDrawer('ex', row.original)}
          >
            <Eye className="h-3.5 w-3.5" />
            详情
          </Button>
        ),
      },
    ],
    [applyTraceIdAcrossTabs],
  );

  const diffColumns = useMemo<ColumnDef<DiffLogDto>[]>(
    () => [
      {
        accessorKey: 'tableName',
        header: '数据表',
        size: 160,
        cell: ({ row }) => (
          <code className="rounded bg-muted px-1.5 py-0.5 font-mono text-xs text-foreground">
            {row.original.tableName}
          </code>
        ),
      },
      {
        accessorKey: 'primaryKey',
        header: '主键值',
        size: 160,
        cell: ({ row }) => (
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.primaryKey}
          </span>
        ),
      },
      {
        accessorKey: 'diffType',
        header: '变更类型',
        size: 110,
        cell: ({ row }) => {
          const meta = DIFF_TYPE_META[row.original.diffType] ?? {
            label: row.original.diffType,
            variant: 'secondary' as const,
          };
          return <Badge variant={meta.variant}>{meta.label}</Badge>;
        },
      },
      {
        accessorKey: 'operatorAccount',
        header: '操作人',
        size: 130,
        cell: ({ row }) => (
          <span className="text-muted-foreground">
            {row.original.operatorAccount || '-'}
          </span>
        ),
      },
      {
        accessorKey: 'traceId',
        header: 'TraceId',
        size: 160,
        cell: ({ row }) =>
          row.original.traceId ? (
            <button
              type="button"
              onClick={() => applyTraceIdAcrossTabs(row.original.traceId!)}
              className="cursor-pointer rounded bg-sky-50 px-1.5 py-0.5 font-mono text-xs text-sky-700 underline-offset-2 hover:underline dark:bg-sky-950/60 dark:text-sky-300"
              title="点击按此 TraceId 过滤"
            >
              {row.original.traceId}
            </button>
          ) : (
            <span className="text-muted-foreground">-</span>
          ),
      },
      {
        accessorKey: 'createdAt',
        header: '变更时间',
        size: 180,
        cell: ({ row }) => (
          <span className="tabular-nums text-muted-foreground">
            {formatDateTime(row.original.createdAt)}
          </span>
        ),
      },
      {
        id: 'actions',
        header: '操作',
        enableHiding: false,
        size: 90,
        cell: ({ row }) => (
          <Button
            variant="ghost"
            size="sm"
            className="h-7 px-2 text-xs text-primary hover:text-primary"
            onClick={() => openDetailDrawer('diff', row.original)}
          >
            <Eye className="h-3.5 w-3.5" />
            详情
          </Button>
        ),
      },
    ],
    [applyTraceIdAcrossTabs],
  );

  const activeColumns = (
    activeTab === 'login'
      ? loginColumns
      : activeTab === 'op'
        ? opColumns
        : activeTab === 'ex'
          ? exColumns
          : diffColumns
  ) as ColumnDef<AnyLogDto>[];

  const resolvedDetail = detailQuery.data ?? detailState?.record ?? null;

  return (
    <div className="space-y-4">
      <PageHeader
        title="审计日志"
        subtitle="审计追踪登录、业务操作、系统异常与数据字段变更历史"
        actions={
          <div className="flex flex-wrap items-center gap-2">
            <Auth code="system:log:export">
              <Button
                variant="outline"
                disabled={exportMutation.isPending}
                onClick={() => exportMutation.mutate()}
              >
                {exportMutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : (
                  <Download className="h-4 w-4" />
                )}
                导出 CSV
              </Button>
            </Auth>
            {user?.isSuperAdmin ? (
              <Auth code="system:log:other">
                <Button variant="destructive" onClick={openCleanModal}>
                  <Trash2 className="h-4 w-4" />
                  清理日志
                </Button>
              </Auth>
            ) : null}
          </div>
        }
      />

      <Tabs
        value={activeTab}
        onValueChange={(value) => setActiveTab(value as LogType)}
      >
        <TabsList>
          {LOG_TABS.map((tab) => (
            <TabsTrigger key={tab.key} value={tab.key}>
              {tab.label}
            </TabsTrigger>
          ))}
        </TabsList>
      </Tabs>

      <DataTable<AnyLogDto>
        key={activeTab}
        data={logsQuery.data?.items ?? []}
        columns={activeColumns}
        loading={logsQuery.isLoading || logsQuery.isFetching}
        page={currentQuery.page ?? 1}
        pageSize={currentQuery.pageSize ?? 10}
        total={logsQuery.data?.total ?? 0}
        onPageChange={handlePageChange}
        searchSlot={
          <form
            className="flex flex-wrap items-center gap-2"
            onSubmit={(e) => {
              e.preventDefault();
              applySearch();
            }}
          >
            <div className="relative w-56">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                value={currentDraft.keyword}
                onChange={(e) => updateDraft({ keyword: e.target.value })}
                placeholder={KEYWORD_PLACEHOLDERS[activeTab]}
                className="h-8 pl-8 text-xs"
              />
            </div>

            {activeTab !== 'login' ? (
              <Input
                aria-label="TraceId 筛选"
                value={currentDraft.traceId}
                onChange={(e) => updateDraft({ traceId: e.target.value })}
                placeholder="TraceId"
                className="h-8 w-44 text-xs font-mono"
              />
            ) : null}

            {activeTab === 'login' ? (
              <SimpleSelect
                aria-label="登录结果筛选"
                className="h-8 w-32 text-xs"
                allowClear
                clearLabel="全部结果"
                placeholder="登录结果"
                value={currentDraft.success}
                options={[
                  { value: 'true', label: '成功' },
                  { value: 'false', label: '失败' },
                ]}
                onValueChange={(val) => updateDraft({ success: val })}
              />
            ) : null}

            {activeTab === 'op' ? (
              <SimpleSelect
                aria-label="结果码筛选"
                className="h-8 w-36 text-xs"
                allowClear
                clearLabel="全部状态码"
                placeholder="结果状态码"
                value={currentDraft.resultCode}
                options={[
                  { value: '200', label: '200 成功' },
                  { value: '400', label: '400 参数错误' },
                  { value: '403', label: '403 无权限' },
                  { value: '500', label: '500 服务端异常' },
                ]}
                onValueChange={(val) => updateDraft({ resultCode: val })}
              />
            ) : null}

            {activeTab === 'diff' ? (
              <SimpleSelect
                aria-label="变更类型筛选"
                className="h-8 w-32 text-xs"
                allowClear
                clearLabel="全部变更"
                placeholder="变更类型"
                value={currentDraft.diffType}
                options={[
                  { value: 'Insert', label: '新增' },
                  { value: 'Update', label: '更新' },
                  { value: 'Delete', label: '删除' },
                ]}
                onValueChange={(val) => updateDraft({ diffType: val })}
              />
            ) : null}

            <Input
              type="datetime-local"
              aria-label="开始时间"
              value={currentDraft.startTime}
              onChange={(e) => updateDraft({ startTime: e.target.value })}
              className="h-8 w-44 text-xs"
            />
            <span className="text-xs text-muted-foreground">至</span>
            <Input
              type="datetime-local"
              aria-label="结束时间"
              value={currentDraft.endTime}
              onChange={(e) => updateDraft({ endTime: e.target.value })}
              className="h-8 w-44 text-xs"
            />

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

      <Sheet
        open={Boolean(detailState)}
        onOpenChange={(open) => !open && setDetailState(null)}
      >
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-3xl">
          <SheetHeader className="border-b border-border px-6 py-4">
            <SheetTitle>
              {detailState ? `${LOG_TYPE_LABELS[detailState.type]}详情` : '日志详情'}
            </SheetTitle>
            <SheetDescription>
              查看完整请求上下文、脱敏参数与变更详情
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 overflow-y-auto px-6 py-5">
            {detailQuery.isLoading && !resolvedDetail ? (
              <div className="flex h-44 items-center justify-center gap-2 text-sm text-muted-foreground">
                <Loader2 className="h-4 w-4 animate-spin" />
                <span>正在加载日志详情...</span>
              </div>
            ) : detailState && resolvedDetail ? (
              <LogDetailBody
                type={detailState.type}
                record={resolvedDetail}
                onFilterTraceId={applyTraceIdAcrossTabs}
              />
            ) : null}
          </div>
        </SheetContent>
      </Sheet>

      <Dialog
        open={cleanModalOpen}
        onOpenChange={(open) => {
          if (!open) {
            setCleanModalOpen(false);
            setCleanError(null);
          }
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>清理历史日志</DialogTitle>
            <DialogDescription>
              选择需要清理的日志类型及保留天数，将在下一步进行二次确认
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleCleanNext} className="space-y-4">
            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="clean-log-type">日志类型</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <SimpleSelect
                id="clean-log-type"
                value={cleanForm.logType}
                options={[
                  { label: '全部日志', value: 'all' },
                  { label: '登录日志', value: 'login' },
                  { label: '操作日志', value: 'op' },
                  { label: '异常日志', value: 'ex' },
                  { label: '数据变更日志', value: 'diff' },
                ]}
                onValueChange={(val) =>
                  setCleanForm((prev) => ({
                    ...prev,
                    logType: val as CleanLogType,
                  }))
                }
              />
            </div>

            <div className="space-y-1.5">
              <div className="flex items-center gap-1">
                <Label htmlFor="clean-retain-days">保留天数（天）</Label>
                <span className="text-destructive" aria-hidden="true">*</span>
              </div>
              <Input
                id="clean-retain-days"
                type="number"
                min={0}
                step={1}
                value={cleanForm.retainDays}
                onChange={(e) => {
                  setCleanForm((prev) => ({
                    ...prev,
                    retainDays: e.target.value,
                  }));
                  if (cleanError) {
                    setCleanError(null);
                  }
                }}
              />
              {cleanError ? (
                <p className="text-xs text-destructive">{cleanError}</p>
              ) : (
                <p className="text-xs text-muted-foreground">
                  将删除早于所选保留天数的历史日志；填 0 表示清空该类型全部日志
                </p>
              )}
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => {
                  setCleanModalOpen(false);
                  setCleanError(null);
                }}
              >
                取消
              </Button>
              <Button type="submit">下一步</Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <ConfirmDialog
        open={Boolean(pendingClean)}
        onOpenChange={(open) => {
          if (!open) {
            setPendingClean(null);
          }
        }}
        title="确认清理历史日志？"
        description={
          pendingClean
            ? `即将清理「${LOG_TYPE_LABELS[pendingClean.logType] ?? pendingClean.logType}」中保留 ${pendingClean.retainDays} 天以前的日志，该操作不可恢复，是否继续？`
            : undefined
        }
        confirmText="确认清理"
        cancelText="取消"
        variant="destructive"
        loading={cleanMutation.isPending}
        onConfirm={async () => {
          if (pendingClean) {
            await cleanMutation.mutateAsync(pendingClean);
          }
        }}
      />
    </div>
  );
}

function LogsPageWithRouter() {
  const [searchParams, setSearchParams] = useSearchParams();
  const urlTraceId = searchParams.get('traceId') ?? '';
  const urlTab = searchParams.get('tab');

  return (
    <LogsPageContent
      urlTraceId={urlTraceId}
      urlTab={urlTab}
      onSyncTraceId={(traceId) => {
        setSearchParams(
          (prev) => {
            const next = new URLSearchParams(prev);
            if (traceId) {
              next.set('traceId', traceId);
            } else {
              next.delete('traceId');
            }
            return next;
          },
          { replace: true },
        );
      }}
    />
  );
}

export default function LogsPage() {
  const inRouter = useInRouterContext();
  if (inRouter) {
    return <LogsPageWithRouter />;
  }
  const params =
    typeof window !== 'undefined'
      ? new URLSearchParams(window.location.search)
      : null;
  return (
    <LogsPageContent
      urlTraceId={params?.get('traceId') ?? ''}
      urlTab={params?.get('tab') ?? null}
    />
  );
}
