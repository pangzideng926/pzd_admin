import { useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowDownRight,
  ArrowUpRight,
  Ban,
  ExternalLink,
  GitMerge,
  History,
  Loader2,
  Printer,
  RefreshCw,
  Scissors,
} from 'lucide-react';
import { useInRouterContext, useNavigate } from 'react-router-dom';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Separator } from '@/components/ui/separator';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { barcodeApi } from '../api';
import type { BcBarcodeDto } from '../types';
import {
  BARCODE_ACTION_LABELS,
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_PERMISSIONS,
  BARCODE_QUALITY_STATUS_META,
  BARCODE_RELATION_LABELS,
  BARCODE_VALID_STATUS_META,
  evaluateBarcodeActionGuards,
  formatDate,
  formatDateTime,
  formatQty,
} from '../utils';

export type BarcodeDrawerActionType =
  | 'reprint'
  | 'void'
  | 'split'
  | 'merge'
  | 'replace';

export interface BarcodeDetailDrawerProps {
  open: boolean;
  code: string | null;
  onOpenChange: (open: boolean) => void;
  onSelectCode: (code: string) => void;
  onTriggerAction?: (
    action: BarcodeDrawerActionType,
    barcode: BcBarcodeDto,
  ) => void;
}

export function BarcodeDetailDrawer({
  open,
  code,
  onOpenChange,
  onSelectCode,
  onTriggerAction,
}: BarcodeDetailDrawerProps) {
  const inRouter = useInRouterContext();
  const navigate = useNavigate();
  const auth = useAuth();

  const detailQuery = useQuery({
    queryKey: ['barcode-detail', code],
    enabled: open && Boolean(code),
    staleTime: 0,
    queryFn: () => barcodeApi.detail(code!),
  });

  const detail = detailQuery.data;
  const barcode = detail?.barcode;

  const guards = useMemo(() => {
    if (!barcode) {
      return null;
    }
    return evaluateBarcodeActionGuards(barcode, {
      canReprint: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeReprint),
      canVoid: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeVoid),
      canSplit: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeSplit),
      canMerge: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeMerge),
      canReplace: auth.hasPermission(BARCODE_PERMISSIONS.BarcodeReplace),
    });
  }, [barcode, auth]);

  const handleNavigateDoc = (docPage: string, docId: string) => {
    const path = `/lc/${encodeURIComponent(docPage)}/${encodeURIComponent(docId)}`;
    if (inRouter) {
      navigate(path);
      onOpenChange(false);
    } else {
      window.location.assign(path);
    }
  };

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent side="right" className="w-full sm:max-w-2xl overflow-y-auto">
        <SheetHeader>
          <SheetTitle className="flex flex-wrap items-center gap-2">
            <span>条码详情</span>
            {code ? (
              <code className="rounded bg-muted px-2 py-0.5 font-mono text-sm">
                {code}
              </code>
            ) : null}
            {barcode ? (
              <>
                <Badge
                  variant={BARCODE_KIND_META[barcode.kind]?.variant ?? 'outline'}
                >
                  {BARCODE_KIND_META[barcode.kind]?.label ?? barcode.kind}
                </Badge>
                <Badge
                  variant={
                    BARCODE_FLOW_STATUS_META[barcode.flowStatus]?.variant ??
                    'outline'
                  }
                >
                  {BARCODE_FLOW_STATUS_META[barcode.flowStatus]?.label ??
                    barcode.flowStatus}
                </Badge>
                <Badge
                  variant={
                    BARCODE_VALID_STATUS_META[barcode.validStatus]?.variant ??
                    'outline'
                  }
                >
                  {BARCODE_VALID_STATUS_META[barcode.validStatus]?.label ??
                    barcode.validStatus}
                </Badge>
                <Badge
                  variant={
                    BARCODE_QUALITY_STATUS_META[barcode.qualityStatus]?.variant ??
                    'outline'
                  }
                >
                  {BARCODE_QUALITY_STATUS_META[barcode.qualityStatus]?.label ??
                    barcode.qualityStatus}
                </Badge>
              </>
            ) : null}
          </SheetTitle>
          <SheetDescription>
            查看条码基础属性、仓位容器归属、操作履历时间线与上下游溯源关系。
          </SheetDescription>
        </SheetHeader>

        {detailQuery.isLoading ? (
          <div className="flex items-center justify-center py-16 text-sm text-muted-foreground">
            <Loader2 className="mr-2 h-4 w-4 animate-spin text-primary" />
            正在加载条码详情...
          </div>
        ) : detailQuery.isError ? (
          <Alert variant="destructive">
            <AlertTriangle className="h-4 w-4" />
            <AlertTitle>加载失败</AlertTitle>
            <AlertDescription>
              {detailQuery.error instanceof Error
                ? detailQuery.error.message
                : '获取条码详情失败'}
            </AlertDescription>
          </Alert>
        ) : detail && barcode ? (
          <div className="space-y-4">
            {detail.hold || barcode.isHeld ? (
              <Alert variant="warning" data-testid="barcode-hold-banner">
                <AlertTriangle className="h-4 w-4" />
                <AlertTitle>条码已挂起（仅允许补打，其余变更操作已拦截）</AlertTitle>
                <AlertDescription className="space-y-0.5">
                  <div>
                    原因：{detail.hold?.reason || barcode.holdReason || '已挂起'}
                  </div>
                  {detail.hold ? (
                    <div className="text-xs">
                      挂起人：{detail.hold.heldByName || detail.hold.heldBy} ·{' '}
                      {formatDateTime(detail.hold.heldAt)}
                    </div>
                  ) : null}
                </AlertDescription>
              </Alert>
            ) : null}

            {guards && onTriggerAction ? (
              <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-muted/20 p-2.5">
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={!guards.reprint.allowed}
                  title={guards.reprint.reason}
                  onClick={() => onTriggerAction('reprint', barcode)}
                >
                  <Printer className="h-3.5 w-3.5" />
                  补打
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={!guards.split.allowed}
                  title={guards.split.reason}
                  onClick={() => onTriggerAction('split', barcode)}
                >
                  <Scissors className="h-3.5 w-3.5" />
                  拆分
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={!guards.merge.allowed}
                  title={guards.merge.reason}
                  onClick={() => onTriggerAction('merge', barcode)}
                >
                  <GitMerge className="h-3.5 w-3.5" />
                  合并
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  disabled={!guards.replace.allowed}
                  title={guards.replace.reason}
                  onClick={() => onTriggerAction('replace', barcode)}
                >
                  <RefreshCw className="h-3.5 w-3.5" />
                  换码
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="destructive"
                  disabled={!guards.void.allowed}
                  title={guards.void.reason}
                  onClick={() => onTriggerAction('void', barcode)}
                >
                  <Ban className="h-3.5 w-3.5" />
                  作废
                </Button>
              </div>
            ) : null}

            <Tabs defaultValue="base" className="w-full">
              <TabsList className="w-full grid grid-cols-4">
                <TabsTrigger value="base">基本信息</TabsTrigger>
                <TabsTrigger value="logs">
                  履历 ({detail.logs.length})
                </TabsTrigger>
                <TabsTrigger value="relations">
                  溯源 ({detail.parents.length + detail.children.length})
                </TabsTrigger>
                <TabsTrigger value="docs">
                  单据 ({detail.docLinks.length})
                </TabsTrigger>
              </TabsList>

              <TabsContent value="base" className="space-y-4 pt-2">
                <div className="grid grid-cols-2 gap-3 rounded-lg border border-border p-4 text-sm">
                  <div>
                    <div className="text-xs text-muted-foreground">物料编码 / 名称</div>
                    <div className="font-medium">
                      {barcode.materialCode || '-'} {barcode.materialName || ''}
                    </div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">物料规格</div>
                    <div>{barcode.materialSpec || '-'}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">批号</div>
                    <div className="font-mono">{barcode.lotNo || '-'}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">当前数量</div>
                    <div className="font-semibold tabular-nums">
                      {formatQty(barcode.qty)}{' '}
                      {barcode.uomName || barcode.uomCode || ''}
                    </div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">生产日期</div>
                    <div>{formatDate(barcode.produceDate)}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">有效期至</div>
                    <div>{formatDate(barcode.expireDate)}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">生成批次号</div>
                    <div className="font-mono">{barcode.generateBatchNo || '-'}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">入库日期</div>
                    <div>{formatDateTime(barcode.inDate)}</div>
                  </div>
                </div>

                <div className="grid grid-cols-2 gap-3 rounded-lg border border-border p-4 text-sm">
                  <div>
                    <div className="text-xs text-muted-foreground">当前仓库</div>
                    <div>
                      {barcode.warehouseName
                        ? `${barcode.warehouseCode ?? ''} ${barcode.warehouseName}`
                        : '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">当前库位</div>
                    <div>
                      {barcode.locationName
                        ? `${barcode.locationCode ?? ''} ${barcode.locationName}`
                        : '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">所在容器</div>
                    <div className="font-mono">{barcode.containerCode || '未装箱'}</div>
                  </div>
                  <div>
                    <div className="text-xs text-muted-foreground">打印次数 / 最后打印</div>
                    <div className="tabular-nums">
                      {barcode.printCount} 次 · {formatDateTime(barcode.lastPrintedAt)}
                    </div>
                  </div>
                </div>
              </TabsContent>

              <TabsContent value="logs" className="pt-2">
                {detail.logs.length === 0 ? (
                  <div className="rounded-lg border border-dashed border-border py-10 text-center text-sm text-muted-foreground">
                    暂无操作履历
                  </div>
                ) : (
                  <div className="space-y-2.5">
                    {detail.logs.map((log) => (
                      <div
                        key={log.id}
                        className="rounded-lg border border-border bg-card p-3 text-sm space-y-1.5"
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div className="flex items-center gap-2">
                            <History className="h-3.5 w-3.5 text-primary" />
                            <Badge variant="outline">
                              {BARCODE_ACTION_LABELS[log.action] ?? log.action}
                            </Badge>
                            <span className="text-xs text-muted-foreground">
                              操作人：{log.operatorName || log.operatorId}
                            </span>
                          </div>
                          <span className="text-xs text-muted-foreground tabular-nums">
                            {formatDateTime(log.occurredAt)}
                          </span>
                        </div>
                        <div className="flex flex-wrap items-center gap-3 text-xs text-muted-foreground">
                          {log.qtyBefore !== null &&
                          log.qtyBefore !== undefined &&
                          log.qtyAfter !== null &&
                          log.qtyAfter !== undefined ? (
                            <span className="tabular-nums">
                              数量：{formatQty(log.qtyBefore)} →{' '}
                              <strong className="text-foreground">
                                {formatQty(log.qtyAfter)}
                              </strong>
                              {log.qtyDelta ? ` (${log.qtyDelta > 0 ? '+' : ''}${formatQty(log.qtyDelta)})` : ''}
                            </span>
                          ) : null}
                          {log.docNo ? (
                            <span>
                              单据：<code className="font-mono">{log.docNo}</code>
                            </span>
                          ) : null}
                          {log.traceId ? (
                            <span>
                              TraceId：<code className="font-mono">{log.traceId}</code>
                            </span>
                          ) : null}
                        </div>
                        {log.remark ? (
                          <div className="text-xs text-foreground">
                            备注：{log.remark}
                          </div>
                        ) : null}
                      </div>
                    ))}
                  </div>
                )}
              </TabsContent>

              <TabsContent value="relations" className="space-y-4 pt-2">
                <div className="space-y-2">
                  <div className="flex items-center gap-1.5 text-sm font-medium">
                    <ArrowUpRight className="h-4 w-4 text-sky-600" />
                    上游来源（{detail.parents.length}）
                  </div>
                  {detail.parents.length === 0 ? (
                    <div className="rounded-lg border border-dashed border-border py-5 text-center text-xs text-muted-foreground">
                      无上游来源关系
                    </div>
                  ) : (
                    <div className="space-y-2">
                      {detail.parents.map((rel) => (
                        <div
                          key={rel.id}
                          className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border px-3 py-2 text-sm"
                        >
                          <div className="flex flex-wrap items-center gap-2">
                            <Badge variant="indigo">
                              {BARCODE_RELATION_LABELS[rel.type] ?? rel.type}
                            </Badge>
                            <button
                              type="button"
                              className="font-mono text-primary hover:underline cursor-pointer"
                              onClick={() => onSelectCode(rel.relatedCode)}
                            >
                              {rel.relatedCode}
                            </button>
                            <span className="text-xs text-muted-foreground tabular-nums">
                              关系数量 {formatQty(rel.qty)} · 现量{' '}
                              {formatQty(rel.relatedQty)}
                            </span>
                          </div>
                          <div className="flex items-center gap-1.5">
                            <Badge
                              variant={
                                BARCODE_VALID_STATUS_META[rel.relatedValidStatus]
                                  ?.variant ?? 'outline'
                              }
                            >
                              {BARCODE_VALID_STATUS_META[rel.relatedValidStatus]
                                ?.label ?? rel.relatedValidStatus}
                            </Badge>
                            <span className="text-xs text-muted-foreground">
                              {formatDateTime(rel.occurredAt)}
                            </span>
                          </div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>

                <Separator />

                <div className="space-y-2">
                  <div className="flex items-center gap-1.5 text-sm font-medium">
                    <ArrowDownRight className="h-4 w-4 text-emerald-600" />
                    下游去向（{detail.children.length}）
                  </div>
                  {detail.children.length === 0 ? (
                    <div className="rounded-lg border border-dashed border-border py-5 text-center text-xs text-muted-foreground">
                      无下游去向关系
                    </div>
                  ) : (
                    <div className="space-y-2">
                      {detail.children.map((rel) => (
                        <div
                          key={rel.id}
                          className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border px-3 py-2 text-sm"
                        >
                          <div className="flex flex-wrap items-center gap-2">
                            <Badge variant="purple">
                              {BARCODE_RELATION_LABELS[rel.type] ?? rel.type}
                            </Badge>
                            <button
                              type="button"
                              className="font-mono text-primary hover:underline cursor-pointer"
                              onClick={() => onSelectCode(rel.relatedCode)}
                            >
                              {rel.relatedCode}
                            </button>
                            <span className="text-xs text-muted-foreground tabular-nums">
                              关系数量 {formatQty(rel.qty)} · 现量{' '}
                              {formatQty(rel.relatedQty)}
                            </span>
                          </div>
                          <div className="flex items-center gap-1.5">
                            <Badge
                              variant={
                                BARCODE_VALID_STATUS_META[rel.relatedValidStatus]
                                  ?.variant ?? 'outline'
                              }
                            >
                              {BARCODE_VALID_STATUS_META[rel.relatedValidStatus]
                                ?.label ?? rel.relatedValidStatus}
                            </Badge>
                            <span className="text-xs text-muted-foreground">
                              {formatDateTime(rel.occurredAt)}
                            </span>
                          </div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </TabsContent>

              <TabsContent value="docs" className="pt-2">
                {detail.docLinks.length === 0 ? (
                  <div className="rounded-lg border border-dashed border-border py-10 text-center text-sm text-muted-foreground">
                    暂无关联业务单据
                  </div>
                ) : (
                  <div className="space-y-2">
                    {detail.docLinks.map((doc, idx) => (
                      <div
                        key={`${doc.docPage}-${doc.docId}-${idx}`}
                        className="flex items-center justify-between gap-2 rounded-lg border border-border px-3 py-2.5 text-sm"
                      >
                        <div className="space-y-0.5">
                          <div className="flex items-center gap-2">
                            <Badge variant="outline">{doc.docPage}</Badge>
                            <span className="font-mono font-medium">
                              {doc.docNo || doc.docId}
                            </span>
                            {doc.action ? (
                              <Badge variant="secondary">
                                {BARCODE_ACTION_LABELS[doc.action] ?? doc.action}
                              </Badge>
                            ) : null}
                          </div>
                          <div className="text-xs text-muted-foreground">
                            {formatDateTime(doc.occurredAt)}
                          </div>
                        </div>
                        <Button
                          type="button"
                          size="sm"
                          variant="ghost"
                          onClick={() => handleNavigateDoc(doc.docPage, doc.docId)}
                        >
                          <ExternalLink className="h-3.5 w-3.5" />
                          查看单据
                        </Button>
                      </div>
                    ))}
                  </div>
                )}
              </TabsContent>
            </Tabs>
          </div>
        ) : null}
      </SheetContent>
    </Sheet>
  );
}
