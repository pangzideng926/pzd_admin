import { useState, type FormEvent } from 'react';
import { useMutation } from '@tanstack/react-query';
import {
  AlertCircle,
  Barcode,
  Box,
  FileText,
  Loader2,
  MapPin,
  Package,
  QrCode,
  Search,
} from 'lucide-react';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import { scanApi } from '../api';
import type { BcBarcodeDto, BcContainerDto, ScanResolveResultDto } from '../types';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_QUALITY_STATUS_META,
  BARCODE_VALID_STATUS_META,
  CONTAINER_CAPACITY_MODE_LABELS,
  CONTAINER_KIND_LABELS,
  CONTAINER_STATUS_META,
  formatDate,
  formatQty,
  getContainerAllowNest,
} from '../utils';

export interface ScanResolveDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  initialValue?: string;
  onOpenBarcodeDetail?: (code: string) => void;
  onOpenContainerDetail?: (code: string) => void;
}

const SCAN_KIND_LABELS: Record<string, string> = {
  unit: '单品码',
  lot: '批号码',
  container: '容器码',
  material: '物料编码',
  location: '库位编码',
  document: '业务单据',
  unknown: '未识别',
};

function renderDictFields(record: Record<string, unknown>) {
  return Object.entries(record)
    .filter(([, value]) => value !== null && value !== undefined && value !== '')
    .slice(0, 10)
    .map(([key, value]) => (
      <div key={key} className="rounded-md border border-border bg-muted/25 px-3 py-2">
        <div className="text-xs text-muted-foreground">{key}</div>
        <div className="mt-0.5 truncate text-sm font-medium text-foreground">
          {typeof value === 'object' ? JSON.stringify(value) : String(value)}
        </div>
      </div>
    ));
}

export function ScanResolveDialog({
  open,
  onOpenChange,
  initialValue = '',
  onOpenBarcodeDetail,
  onOpenContainerDetail,
}: ScanResolveDialogProps) {
  const [inputValue, setInputValue] = useState(initialValue);
  const [result, setResult] = useState<ScanResolveResultDto | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  const resolveMutation = useMutation({
    mutationFn: (value: string) => scanApi.resolve(value),
    onSuccess: (data) => {
      setErrorMsg(null);
      setResult(data);
    },
    onError: (err) => {
      setResult(null);
      setErrorMsg(err instanceof Error ? err.message : '扫码解析失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    const trimmed = inputValue.trim();
    if (!trimmed) {
      setErrorMsg('请输入或扫描条码号、容器码、物料编码、库位编码或单据号');
      return;
    }
    resolveMutation.mutate(trimmed);
  };

  const containerRaw = result?.container ?? null;
  const containerDto: BcContainerDto | null = containerRaw
    ? 'container' in containerRaw && containerRaw.container
      ? containerRaw.container
      : 'code' in containerRaw
        ? containerRaw
        : null
    : null;

  const nestedExpanded =
    containerRaw &&
    'expandedBarcodes' in containerRaw &&
    Array.isArray(containerRaw.expandedBarcodes)
      ? containerRaw.expandedBarcodes
      : [];

  const expandedList: BcBarcodeDto[] =
    result?.expandedBarcodes && result.expandedBarcodes.length > 0
      ? result.expandedBarcodes
      : nestedExpanded;

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="w-[95vw] max-w-4xl max-h-[88vh] flex flex-col gap-4 overflow-hidden">
        <DialogHeader>
          <DialogTitle className="flex items-center gap-2">
            <QrCode className="h-5 w-5 text-primary" />
            统一扫码解析
          </DialogTitle>
          <DialogDescription>
            输入或使用扫码枪扫入条码号、容器码、物料编码、库位编码或单据号，自动识别并展开容器内全部内容物。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="flex items-center gap-2">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label="扫码输入"
              placeholder="扫描或输入条码号 / 容器码 / 物料编码 / 库位编码 / 单据号，按回车解析"
              value={inputValue}
              onChange={(e) => setInputValue(e.target.value)}
              className="pl-9 font-mono"
              autoFocus
            />
          </div>
          <Button type="submit" disabled={resolveMutation.isPending}>
            {resolveMutation.isPending ? (
              <Loader2 className="h-4 w-4 animate-spin" />
            ) : (
              <QrCode className="h-4 w-4" />
            )}
            解析
          </Button>
          <Button
            type="button"
            variant="outline"
            onClick={() => {
              setInputValue('');
              setResult(null);
              setErrorMsg(null);
            }}
          >
            清空
          </Button>
        </form>

        <div className="flex-1 overflow-y-auto space-y-4 pr-1">
          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>解析出错</AlertTitle>
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          {result && !result.matched ? (
            <Alert variant="warning">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>未匹配到任何记录</AlertTitle>
              <AlertDescription>
                输入值 <code className="font-mono">{result.rawValue}</code>{' '}
                未匹配到当前租户下的条码、容器、物料、库位或已发布单据。
              </AlertDescription>
            </Alert>
          ) : null}

          {result && result.matched ? (
            <div className="space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-muted/30 px-4 py-2.5">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="text-xs text-muted-foreground">识别类型</span>
                  <Badge variant="info">
                    {SCAN_KIND_LABELS[result.kind] ?? result.kind}
                  </Badge>
                  <code className="rounded bg-background px-2 py-0.5 font-mono text-sm font-semibold">
                    {result.rawValue}
                  </code>
                </div>
                {result.barcode && onOpenBarcodeDetail && result.kind !== 'container' ? (
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      onOpenBarcodeDetail(result.barcode!.code);
                      onOpenChange(false);
                    }}
                  >
                    查看条码详情
                  </Button>
                ) : null}
                {containerDto && onOpenContainerDetail ? (
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      onOpenContainerDetail(containerDto.code);
                      onOpenChange(false);
                    }}
                  >
                    查看容器详情
                  </Button>
                ) : null}
              </div>

              {result.barcode && result.kind !== 'container' ? (
                <div className="rounded-lg border border-border p-4 space-y-3">
                  <div className="flex items-center gap-2 text-sm font-semibold">
                    <Barcode className="h-4 w-4 text-primary" />
                    条码信息
                    <Badge
                      variant={
                        BARCODE_KIND_META[result.barcode.kind]?.variant ?? 'outline'
                      }
                    >
                      {BARCODE_KIND_META[result.barcode.kind]?.label ?? result.barcode.kind}
                    </Badge>
                    <Badge
                      variant={
                        BARCODE_FLOW_STATUS_META[result.barcode.flowStatus]?.variant ??
                        'outline'
                      }
                    >
                      {BARCODE_FLOW_STATUS_META[result.barcode.flowStatus]?.label ??
                        result.barcode.flowStatus}
                    </Badge>
                    <Badge
                      variant={
                        BARCODE_VALID_STATUS_META[result.barcode.validStatus]?.variant ??
                        'outline'
                      }
                    >
                      {BARCODE_VALID_STATUS_META[result.barcode.validStatus]?.label ??
                        result.barcode.validStatus}
                    </Badge>
                    <Badge
                      variant={
                        BARCODE_QUALITY_STATUS_META[result.barcode.qualityStatus]
                          ?.variant ?? 'outline'
                      }
                    >
                      {BARCODE_QUALITY_STATUS_META[result.barcode.qualityStatus]
                        ?.label ?? result.barcode.qualityStatus}
                    </Badge>
                  </div>

                  <div className="grid grid-cols-2 gap-3 text-sm sm:grid-cols-3">
                    <div>
                      <span className="text-xs text-muted-foreground">物料</span>
                      <div className="font-medium">
                        {result.barcode.materialCode} {result.barcode.materialName || '-'}
                      </div>
                    </div>
                    <div>
                      <span className="text-xs text-muted-foreground">批号</span>
                      <div className="font-mono">{result.barcode.lotNo || '-'}</div>
                    </div>
                    <div>
                      <span className="text-xs text-muted-foreground">数量</span>
                      <div className="font-medium tabular-nums">
                        {formatQty(result.barcode.qty)}{' '}
                        {result.barcode.uomName || result.barcode.uomCode || ''}
                      </div>
                    </div>
                    <div>
                      <span className="text-xs text-muted-foreground">当前仓位</span>
                      <div>
                        {result.barcode.warehouseName || '-'} /{' '}
                        {result.barcode.locationName || '-'}
                      </div>
                    </div>
                    <div>
                      <span className="text-xs text-muted-foreground">所在容器</span>
                      <div className="font-mono">
                        {result.barcode.containerCode || '未装箱'}
                      </div>
                    </div>
                    <div>
                      <span className="text-xs text-muted-foreground">有效期</span>
                      <div>{formatDate(result.barcode.expireDate)}</div>
                    </div>
                  </div>
                </div>
              ) : null}

              {containerDto ? (
                <div className="space-y-3">
                  <div
                    className="rounded-lg border border-border p-4 space-y-3"
                    data-testid="scan-container-card"
                  >
                    <div className="flex flex-wrap items-center gap-2 text-sm font-semibold">
                      <Box className="h-4 w-4 text-primary" />
                      容器属性
                      <Badge
                        variant={
                          CONTAINER_STATUS_META[containerDto.status]?.variant ?? 'outline'
                        }
                      >
                        {CONTAINER_STATUS_META[containerDto.status]?.label ??
                          containerDto.status}
                      </Badge>
                      {getContainerAllowNest(containerDto) ? (
                        <Badge variant="indigo">支持嵌套</Badge>
                      ) : (
                        <Badge variant="outline">不可嵌套</Badge>
                      )}
                    </div>
                    <div className="grid grid-cols-2 gap-3 text-sm sm:grid-cols-4">
                      <div>
                        <span className="text-xs text-muted-foreground">容器编码</span>
                        <div className="font-mono font-medium">{containerDto.code}</div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">容器状态</span>
                        <div className="pt-0.5">
                          <Badge
                            variant={
                              CONTAINER_STATUS_META[containerDto.status]?.variant ??
                              'outline'
                            }
                          >
                            {CONTAINER_STATUS_META[containerDto.status]?.label ??
                              containerDto.status}
                          </Badge>
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">容器类型</span>
                        <div>
                          {containerDto.containerTypeName || '-'}{' '}
                          {containerDto.kind
                            ? `(${CONTAINER_KIND_LABELS[containerDto.kind] ?? containerDto.kind})`
                            : ''}
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">容量模式 / 上限</span>
                        <div>
                          {CONTAINER_CAPACITY_MODE_LABELS[
                            containerDto.capacityMode ?? ''
                          ] ??
                            containerDto.capacityMode ??
                            '-'}{' '}
                          / 上限 {formatQty(containerDto.capacity)}
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">当前仓库库位</span>
                        <div>
                          {containerDto.warehouseName ||
                            containerDto.warehouseCode ||
                            '-'}{' '}
                          /{' '}
                          {containerDto.locationName ||
                            containerDto.locationCode ||
                            '-'}
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">上级容器</span>
                        <div className="font-mono">
                          {containerDto.parentContainerCode || '无'}
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">直接件数</span>
                        <div className="font-medium tabular-nums">
                          {containerDto.directItemCount}
                        </div>
                      </div>
                      <div>
                        <span className="text-xs text-muted-foreground">
                          递归总条码数 / 总量
                        </span>
                        <div className="font-medium tabular-nums">
                          {containerDto.totalBarcodeCount} 条 /{' '}
                          {formatQty(containerDto.totalQty)}
                        </div>
                      </div>
                    </div>
                  </div>

                  <div className="rounded-lg border border-border overflow-hidden">
                    <div className="flex items-center justify-between border-b border-border bg-muted/30 px-4 py-2.5">
                      <span className="text-sm font-medium">
                        递归展开全部内容物（共 {expandedList.length} 条）
                      </span>
                    </div>
                    {expandedList.length === 0 ? (
                      <div className="py-8 text-center text-sm text-muted-foreground">
                        当前容器为空，暂无内容物
                      </div>
                    ) : (
                      <Table>
                        <TableHeader>
                          <TableRow>
                            <TableHead>条码号</TableHead>
                            <TableHead>类型</TableHead>
                            <TableHead>物料</TableHead>
                            <TableHead>批号</TableHead>
                            <TableHead className="text-right">数量</TableHead>
                            <TableHead>状态</TableHead>
                            <TableHead>直接容器</TableHead>
                          </TableRow>
                        </TableHeader>
                        <TableBody>
                          {expandedList.map((item) => (
                            <TableRow key={item.id || item.code}>
                              <TableCell className="font-mono text-xs">
                                {onOpenBarcodeDetail ? (
                                  <button
                                    type="button"
                                    className="text-primary hover:underline cursor-pointer"
                                    onClick={() => {
                                      onOpenBarcodeDetail(item.code);
                                      onOpenChange(false);
                                    }}
                                  >
                                    {item.code}
                                  </button>
                                ) : (
                                  item.code
                                )}
                              </TableCell>
                              <TableCell>
                                <Badge
                                  variant={
                                    BARCODE_KIND_META[item.kind]?.variant ?? 'outline'
                                  }
                                >
                                  {BARCODE_KIND_META[item.kind]?.label ?? item.kind}
                                </Badge>
                              </TableCell>
                              <TableCell className="text-xs">
                                {item.materialCode} {item.materialName || '-'}
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {item.lotNo || '-'}
                              </TableCell>
                              <TableCell className="text-right tabular-nums text-xs">
                                {formatQty(item.qty)} {item.uomName || ''}
                              </TableCell>
                              <TableCell>
                                <div className="flex flex-wrap gap-1">
                                  <Badge
                                    variant={
                                      BARCODE_FLOW_STATUS_META[item.flowStatus]
                                        ?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_FLOW_STATUS_META[item.flowStatus]?.label ??
                                      item.flowStatus}
                                  </Badge>
                                  <Badge
                                    variant={
                                      BARCODE_QUALITY_STATUS_META[item.qualityStatus]
                                        ?.variant ?? 'outline'
                                    }
                                  >
                                    {BARCODE_QUALITY_STATUS_META[item.qualityStatus]
                                      ?.label ?? item.qualityStatus}
                                  </Badge>
                                </div>
                              </TableCell>
                              <TableCell className="font-mono text-xs">
                                {item.containerCode || '-'}
                              </TableCell>
                            </TableRow>
                          ))}
                        </TableBody>
                      </Table>
                    )}
                  </div>
                </div>
              ) : null}

              {result.material ? (
                <div className="rounded-lg border border-border p-4 space-y-2.5">
                  <div className="flex items-center gap-2 text-sm font-semibold">
                    <Package className="h-4 w-4 text-primary" />
                    物料信息
                  </div>
                  <div className="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
                    {renderDictFields(result.material)}
                  </div>
                </div>
              ) : null}

              {result.location ? (
                <div className="rounded-lg border border-border p-4 space-y-2.5">
                  <div className="flex items-center gap-2 text-sm font-semibold">
                    <MapPin className="h-4 w-4 text-primary" />
                    库位信息
                  </div>
                  <div className="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
                    {renderDictFields(result.location)}
                  </div>
                </div>
              ) : null}

              {result.document ? (
                <div className="rounded-lg border border-border p-4 space-y-2.5">
                  <div className="flex items-center gap-2 text-sm font-semibold">
                    <FileText className="h-4 w-4 text-primary" />
                    业务单据信息
                  </div>
                  <div className="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
                    {renderDictFields(result.document)}
                  </div>
                </div>
              ) : null}
            </div>
          ) : null}
        </div>

        <DialogFooter>
          <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
            关闭
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
