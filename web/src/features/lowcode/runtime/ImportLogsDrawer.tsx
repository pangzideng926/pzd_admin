import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlertCircle,
  Download,
  Eye,
  History,
  Loader2,
  RefreshCw,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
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
import { importApi, type ImportStatus } from './importAuditApi';
import { triggerBlobDownload } from './runtimeApi';

export interface ImportLogsDrawerProps {
  open: boolean;
  code: string;
  pageName: string;
  onOpenChange: (open: boolean) => void;
}

function getStatusBadge(status: ImportStatus): {
  label: string;
  variant: 'success' | 'warning' | 'destructive';
} {
  switch (status) {
    case 'Succeeded':
      return { label: '成功', variant: 'success' };
    case 'Partial':
      return { label: '部分成功', variant: 'warning' };
    case 'Failed':
    default:
      return { label: '失败', variant: 'destructive' };
  }
}

/** 通用导入历史记录抽屉 */
export function ImportLogsDrawer({
  open,
  code,
  pageName,
  onOpenChange,
}: ImportLogsDrawerProps) {
  const [page, setPage] = useState(1);
  const pageSize = 15;
  const [statusFilter, setStatusFilter] = useState<string>('');
  const [selectedLogId, setSelectedLogId] = useState<string | null>(null);
  const [downloadingId, setDownloadingId] = useState<string | null>(null);

  const logsQuery = useQuery({
    queryKey: ['lowcode-runtime', 'import-logs', code, page, pageSize, statusFilter],
    queryFn: () =>
      importApi.listLogs(code, {
        page,
        pageSize,
        ...(statusFilter ? { status: statusFilter } : {}),
      }),
    enabled: open && Boolean(code),
  });

  const detailQuery = useQuery({
    queryKey: ['lowcode-runtime', 'import-log-detail', code, selectedLogId],
    queryFn: () => importApi.getLog(code, selectedLogId!),
    enabled: open && Boolean(code) && Boolean(selectedLogId),
  });

  const handleDownloadErrors = async (logId: string) => {
    setDownloadingId(logId);
    try {
      const blob = await importApi.downloadErrorExcel(code, logId);
      triggerBlobDownload(blob, `${code}-import-errors-${logId}.xlsx`);
      toast.success('失败行 Excel 下载已开始');
    } catch {
      // 拦截器已提示
    } finally {
      setDownloadingId(null);
    }
  };

  const items = logsQuery.data?.items ?? [];
  const total = logsQuery.data?.total ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent
        side="right"
        className="flex w-full flex-col gap-0 p-0 sm:max-w-4xl"
      >
        <SheetHeader className="border-b border-border px-6 py-4">
          <SheetTitle className="flex items-center gap-2">
            <History className="h-5 w-5 text-primary" />
            <span>导入记录 · {pageName}</span>
          </SheetTitle>
          <SheetDescription>
            查看历史 Excel / CSV 导入执行记录，支持查看失败行明细与下载失败行 Excel。
          </SheetDescription>
        </SheetHeader>

        <div className="flex-1 overflow-y-auto px-6 py-4 space-y-4">
          {/* 顶部筛选栏 */}
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <div className="w-44">
                <SimpleSelect
                  aria-label="按导入状态筛选"
                  allowClear
                  clearLabel="全部状态"
                  value={statusFilter}
                  onValueChange={(val) => {
                    setStatusFilter(val);
                    setPage(1);
                  }}
                  options={[
                    { value: 'Succeeded', label: '成功' },
                    { value: 'Partial', label: '部分成功' },
                    { value: 'Failed', label: '失败' },
                  ]}
                  className="h-8 text-xs"
                />
              </div>
              <Badge variant="outline" className="tabular-nums">
                共 {total} 条
              </Badge>
            </div>

            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => void logsQuery.refetch()}
            >
              <RefreshCw className="h-3.5 w-3.5" />
              刷新
            </Button>
          </div>

          {logsQuery.isError ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>加载导入记录失败</AlertTitle>
              <AlertDescription>
                {logsQuery.error instanceof Error
                  ? logsQuery.error.message
                  : '请稍后重试'}
              </AlertDescription>
            </Alert>
          ) : null}

          {logsQuery.isLoading ? (
            <div className="flex items-center justify-center gap-2 py-10 text-sm text-muted-foreground">
              <Loader2 className="h-4 w-4 animate-spin text-primary" />
              <span>正在加载导入记录...</span>
            </div>
          ) : items.length === 0 ? (
            <div className="rounded-xl border border-dashed border-border py-12 text-center text-sm text-muted-foreground">
              暂无导入历史记录
            </div>
          ) : (
            <div className="rounded-xl border border-border bg-card">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>时间</TableHead>
                    <TableHead>文件名</TableHead>
                    <TableHead>操作人</TableHead>
                    <TableHead>映射方案</TableHead>
                    <TableHead>模式</TableHead>
                    <TableHead>总/成功/失败</TableHead>
                    <TableHead>状态</TableHead>
                    <TableHead className="text-right">操作</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {items.map((item) => {
                    const logId = String(item.id);
                    const statusMeta = getStatusBadge(item.status);
                    const isSelected = selectedLogId === logId;
                    return (
                      <TableRow
                        key={logId}
                        className={isSelected ? 'bg-primary/5' : undefined}
                      >
                        <TableCell className="whitespace-nowrap text-xs tabular-nums">
                          {dayjs(item.createdAt).isValid()
                            ? dayjs(item.createdAt).format('YYYY-MM-DD HH:mm:ss')
                            : item.createdAt}
                        </TableCell>
                        <TableCell className="max-w-44 truncate text-xs font-medium">
                          {item.fileName}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-xs">
                          {item.operatorName || item.operatorAccount || '-'}
                        </TableCell>
                        <TableCell className="max-w-32 truncate text-xs text-muted-foreground">
                          {item.mappingName || '-'}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-xs">
                          {item.mode === 'rollback' ? '整体回滚' : '跳过错误'}
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-xs tabular-nums">
                          <span>{item.totalRows}</span> /{' '}
                          <span className="text-emerald-600">
                            {item.successRows}
                          </span>{' '}
                          /{' '}
                          <span className="text-destructive">
                            {item.failedRows}
                          </span>
                        </TableCell>
                        <TableCell>
                          <Badge variant={statusMeta.variant}>
                            {statusMeta.label}
                          </Badge>
                        </TableCell>
                        <TableCell className="whitespace-nowrap text-right">
                          <div className="inline-flex items-center gap-1">
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 px-2 text-xs"
                              onClick={() =>
                                setSelectedLogId(isSelected ? null : logId)
                              }
                            >
                              <Eye className="h-3.5 w-3.5" />
                              详情
                            </Button>
                            {item.failedRows > 0 ? (
                              <Button
                                type="button"
                                variant="ghost"
                                size="sm"
                                className="h-7 px-2 text-xs text-primary"
                                disabled={downloadingId === logId}
                                onClick={() => void handleDownloadErrors(logId)}
                              >
                                {downloadingId === logId ? (
                                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                                ) : (
                                  <Download className="h-3.5 w-3.5" />
                                )}
                                下载失败行
                              </Button>
                            ) : null}
                          </div>
                        </TableCell>
                      </TableRow>
                    );
                  })}
                </TableBody>
              </Table>
            </div>
          )}

          {/* 选中行的失败明细 */}
          {selectedLogId ? (
            <div className="space-y-2 rounded-xl border border-border bg-muted/15 p-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="text-sm font-semibold text-foreground">
                  导入失败明细
                  {detailQuery.data?.fileName
                    ? ` · ${detailQuery.data.fileName}`
                    : ''}
                </div>
                {detailQuery.data && detailQuery.data.failedRows > 0 ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={downloadingId === selectedLogId}
                    onClick={() => void handleDownloadErrors(selectedLogId)}
                  >
                    <Download className="h-3.5 w-3.5" />
                    下载失败行 Excel
                  </Button>
                ) : null}
              </div>

              {detailQuery.isLoading ? (
                <div className="flex items-center gap-2 py-4 text-xs text-muted-foreground">
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  <span>正在加载失败明细...</span>
                </div>
              ) : detailQuery.data && detailQuery.data.errors.length > 0 ? (
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead className="w-24">Excel 行号</TableHead>
                      <TableHead>失败原因</TableHead>
                      <TableHead>原始数据</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {detailQuery.data.errors.map((err, idx) => (
                      <TableRow key={`${err.rowNumber}-${idx}`}>
                        <TableCell className="tabular-nums text-xs font-medium">
                          第 {err.rowNumber} 行
                        </TableCell>
                        <TableCell className="text-xs text-destructive">
                          {err.reason}
                        </TableCell>
                        <TableCell className="max-w-72 truncate font-mono text-[11px] text-muted-foreground">
                          {JSON.stringify(err.rawRow)}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              ) : (
                <p className="text-xs text-muted-foreground">
                  该批次导入无失败行明细。
                </p>
              )}
            </div>
          ) : null}

          {totalPages > 1 ? (
            <div className="flex items-center justify-between text-xs text-muted-foreground">
              <span>
                第 {page} / {totalPages} 页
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
        </div>
      </SheetContent>
    </Sheet>
  );
}
