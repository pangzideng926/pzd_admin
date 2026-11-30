import { useQuery } from '@tanstack/react-query';
import { Loader2 } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import type { DetailTable, FieldPermissionMode } from '@/shared/lowcode';
import { lowcodeRuntimeApi, type RuntimeRecord } from '../api';
import {
  getDetailFieldPermission,
  resolveDetailRowProgressMeta,
} from './runtimeUtils';

export interface ExpandedDetailTabsProps {
  pageCode: string;
  record: RuntimeRecord;
  details: readonly DetailTable[];
  fieldPermissions?: Record<string, FieldPermissionMode>;
}

/** 列表行展开面板：使用 Tabs 展示当前单据的各明细表只读内容 */
export function ExpandedDetailTabs({
  pageCode,
  record,
  details,
  fieldPermissions,
}: ExpandedDetailTabsProps) {
  const recordId =
    record.id !== undefined && record.id !== null ? String(record.id) : '';
  const hasInlineDetails = details.some((d) => Array.isArray(record[d.code]));

  const detailQuery = useQuery({
    queryKey: ['lowcode-runtime', 'expand-record', pageCode, recordId],
    queryFn: () => lowcodeRuntimeApi.getRecord(pageCode, recordId),
    enabled: Boolean(pageCode) && Boolean(recordId) && !hasInlineDetails,
    staleTime: 30 * 1000,
  });

  const resolvedRecord = hasInlineDetails ? record : (detailQuery.data ?? record);

  if (details.length === 0) {
    return (
      <div className="text-xs text-muted-foreground">该页面未配置明细表</div>
    );
  }

  if (!hasInlineDetails && detailQuery.isLoading) {
    return (
      <div className="flex items-center gap-2 py-3 text-xs text-muted-foreground">
        <Loader2 className="h-3.5 w-3.5 animate-spin text-primary" />
        <span>正在加载明细数据...</span>
      </div>
    );
  }

  return (
    <Tabs defaultValue={details[0].code} className="w-full">
      <TabsList>
        {details.map((detail) => {
          const rows = Array.isArray(resolvedRecord[detail.code])
            ? (resolvedRecord[detail.code] as RuntimeRecord[])
            : [];
          return (
            <TabsTrigger key={detail.code} value={detail.code} className="gap-1.5">
              <span>{detail.title}</span>
              <Badge variant="secondary" className="px-1.5 py-0 text-[10px] tabular-nums">
                {rows.length}
              </Badge>
            </TabsTrigger>
          );
        })}
      </TabsList>

      {details.map((detail) => {
        const rows = Array.isArray(resolvedRecord[detail.code])
          ? (resolvedRecord[detail.code] as RuntimeRecord[])
          : [];
        const visibleCols = detail.fields.filter(
          (f) =>
            getDetailFieldPermission(detail.code, f.code, fieldPermissions) !==
            'Hidden',
        );
        const showRowProgress =
          detail.fields.some((f) => f.slot === 'plan') ||
          rows.some((r) => r.progress !== undefined && r.progress !== null);

        return (
          <TabsContent key={detail.code} value={detail.code}>
            <div className="overflow-x-auto rounded-lg border border-border bg-background">
              <Table>
                <TableHeader>
                  <TableRow className="hover:bg-transparent">
                    <TableHead className="w-12 text-center">序号</TableHead>
                    {visibleCols.map((col) => (
                      <TableHead key={col.code}>{col.label}</TableHead>
                    ))}
                    {showRowProgress ? (
                      <TableHead className="w-24">执行进度</TableHead>
                    ) : null}
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {rows.length === 0 ? (
                    <TableRow>
                      <TableCell
                        colSpan={visibleCols.length + 1 + (showRowProgress ? 1 : 0)}
                        className="py-4 text-center text-xs text-muted-foreground"
                      >
                        暂无明细行
                      </TableCell>
                    </TableRow>
                  ) : (
                    rows.map((row, idx) => {
                      const rowProgressMeta = showRowProgress
                        ? resolveDetailRowProgressMeta(row, detail)
                        : null;
                      return (
                        <TableRow key={(row.id as string | undefined) ?? idx}>
                          <TableCell className="text-center text-xs text-muted-foreground tabular-nums">
                            {idx + 1}
                          </TableCell>
                          {visibleCols.map((col) => {
                            const val = row[col.code];
                            return (
                              <TableCell key={col.code} className="text-xs">
                                {val === null || val === undefined || val === ''
                                  ? '-'
                                  : Array.isArray(val)
                                    ? val.join('、')
                                    : typeof val === 'boolean'
                                      ? val
                                        ? '是'
                                        : '否'
                                      : String(val)}
                              </TableCell>
                            );
                          })}
                          {rowProgressMeta ? (
                            <TableCell className="text-xs">
                              {rowProgressMeta.isEmptyPlan ? (
                                <span className="text-muted-foreground">
                                  {rowProgressMeta.label}
                                </span>
                              ) : (
                                <Badge variant={rowProgressMeta.variant}>
                                  {rowProgressMeta.label}
                                </Badge>
                              )}
                            </TableCell>
                          ) : null}
                        </TableRow>
                      );
                    })
                  )}
                </TableBody>
              </Table>
            </div>
          </TabsContent>
        );
      })}
    </Tabs>
  );
}
