import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowDownLeft,
  ArrowUpRight,
  Barcode,
  Eye,
  GitBranch,
  Link2,
  RotateCcw,
  Search,
} from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '@/components/Auth';
import { DataTable, type ColumnDef } from '@/components/data-table/DataTable';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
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
import { inventoryApi, inventoryMasterDataApi } from '../api';
import type { InvLedgerDto, InvLedgerQuery } from '../types';
import {
  INVENTORY_CHANGE_TYPE_LABELS,
  INVENTORY_CHANGE_TYPE_OPTIONS,
  INVENTORY_DIRECTION_META,
  INVENTORY_PERMISSIONS,
  formatDateTime,
  formatQty,
} from '../utils';

interface LedgerFilterDraft {
  materialId: string;
  warehouseId: string;
  changeType: string;
  direction: string;
  sourcePage: string;
  sourceNo: string;
  dateFrom: string;
  dateTo: string;
}

function createInitialFilter(searchParams: URLSearchParams): LedgerFilterDraft {
  return {
    materialId: searchParams.get('materialId') ?? '',
    warehouseId: searchParams.get('warehouseId') ?? '',
    changeType: searchParams.get('changeType') ?? '',
    direction: searchParams.get('direction') ?? '',
    sourcePage: searchParams.get('sourcePage') ?? '',
    sourceNo: searchParams.get('sourceNo') ?? '',
    dateFrom: searchParams.get('dateFrom') ?? '',
    dateTo: searchParams.get('dateTo') ?? '',
  };
}

const EMPTY_FILTER: LedgerFilterDraft = {
  materialId: '',
  warehouseId: '',
  changeType: '',
  direction: '',
  sourcePage: '',
  sourceNo: '',
  dateFrom: '',
  dateTo: '',
};

export default function InventoryLedgerPage() {
  const auth = useAuth();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();

  const canSelect = auth.hasPermission(INVENTORY_PERMISSIONS.LedgerSelect);

  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [draft, setDraft] = useState<LedgerFilterDraft>(() =>
    createInitialFilter(searchParams),
  );
  const [applied, setApplied] = useState<LedgerFilterDraft>(() =>
    createInitialFilter(searchParams),
  );
  const [selectedLedger, setSelectedLedger] = useState<InvLedgerDto | null>(null);
  const [highlightedLedgerId, setHighlightedLedgerId] = useState<string | null>(
    null,
  );
  const [linkLookupNote, setLinkLookupNote] = useState<string | null>(null);

  const materialsQuery = useQuery({
    queryKey: ['inv-ledger-materials'],
    queryFn: () => inventoryMasterDataApi.listMaterials(),
    enabled: canSelect,
  });

  const warehousesQuery = useQuery({
    queryKey: ['inv-ledger-warehouses'],
    queryFn: () => inventoryMasterDataApi.listWarehouses(),
    enabled: canSelect,
  });

  const pagesQuery = useQuery({
    queryKey: ['inv-ledger-pages'],
    queryFn: () => inventoryMasterDataApi.listPublishedPages(),
    enabled: canSelect,
  });

  const changeTypeDictQuery = useQuery({
    queryKey: ['inv-ledger-change-types'],
    queryFn: () => inventoryMasterDataApi.listChangeTypes(),
    enabled: canSelect,
  });

  const changeTypeOptions = useMemo(() => {
    const dictItems = changeTypeDictQuery.data ?? [];
    if (dictItems.length > 0) {
      return dictItems.map((item) => ({
        value: item.value,
        label: item.label,
      }));
    }
    return INVENTORY_CHANGE_TYPE_OPTIONS.map((item) => ({
      value: item.value,
      label: item.label,
    }));
  }, [changeTypeDictQuery.data]);

  const queryParams = useMemo<InvLedgerQuery>(
    () => ({
      page,
      pageSize,
      ...(applied.materialId ? { materialId: applied.materialId } : {}),
      ...(applied.warehouseId ? { warehouseId: applied.warehouseId } : {}),
      ...(applied.changeType ? { changeType: applied.changeType } : {}),
      ...(applied.direction ? { direction: applied.direction } : {}),
      ...(applied.sourcePage ? { sourcePage: applied.sourcePage } : {}),
      ...(applied.sourceNo.trim() ? { sourceNo: applied.sourceNo.trim() } : {}),
      ...(applied.dateFrom ? { dateFrom: applied.dateFrom } : {}),
      ...(applied.dateTo ? { dateTo: applied.dateTo } : {}),
    }),
    [page, pageSize, applied],
  );

  const ledgerQuery = useQuery({
    queryKey: ['inv-ledger', queryParams],
    queryFn: () => inventoryApi.listLedger(queryParams),
    enabled: canSelect,
  });

  const items = useMemo(
    () => ledgerQuery.data?.items ?? [],
    [ledgerQuery.data?.items],
  );

  const handleSearch = () => {
    setPage(1);
    setApplied(draft);
  };

  const handleReset = () => {
    setPage(1);
    setDraft(EMPTY_FILTER);
    setApplied(EMPTY_FILTER);
    setHighlightedLedgerId(null);
  };

  const handleJumpToRelatedLedger = async (
    targetId: string,
    fallbackSourceNo?: string | null,
  ) => {
    setLinkLookupNote(null);
    const localMatch = items.find((item) => item.id === targetId);
    if (localMatch) {
      setHighlightedLedgerId(localMatch.id);
      setSelectedLedger(localMatch);
      return;
    }

    // Attempt a broader query by sourceNo or global page if not in current page
    try {
      const res = await inventoryApi.listLedger({
        ...(fallbackSourceNo ? { sourceNo: fallbackSourceNo } : {}),
        page: 1,
        pageSize: 50,
      });
      const remoteMatch = (res.items ?? []).find((item) => item.id === targetId);
      if (remoteMatch) {
        setHighlightedLedgerId(remoteMatch.id);
        setSelectedLedger(remoteMatch);
        return;
      }
    } catch {
      // Fall through to informative message
    }
    setLinkLookupNote(
      `未在当前筛选页找到流水 #${targetId}，可清空筛选条件后按单据号或日期范围检索。`,
    );
  };

  const columns: ColumnDef<InvLedgerDto>[] = [
    {
      accessorKey: 'id',
      header: '流水 ID',
      cell: ({ row }) => {
        const isHighlighted = highlightedLedgerId === row.original.id;
        return (
          <div className="flex items-center gap-1.5">
            <span
              className={`font-mono text-xs font-medium ${
                isHighlighted ? 'text-primary font-bold underline' : ''
              }`}
            >
              #{row.original.id}
            </span>
            {isHighlighted ? <Badge variant="info">已定位</Badge> : null}
          </div>
        );
      },
    },
    {
      id: 'changeAndDirection',
      header: '变动类型 / 方向',
      cell: ({ row }) => {
        const l = row.original;
        const dirMeta = INVENTORY_DIRECTION_META[l.direction];
        const typeLabel =
          l.changeTypeName ||
          INVENTORY_CHANGE_TYPE_LABELS[l.changeType] ||
          l.changeType;
        return (
          <div className="flex flex-wrap items-center gap-1.5">
            <Badge variant={dirMeta?.variant ?? 'outline'}>
              {l.direction === 'in' ? (
                <ArrowDownLeft className="h-3 w-3" />
              ) : (
                <ArrowUpRight className="h-3 w-3" />
              )}
              {dirMeta?.label ?? l.direction}
            </Badge>
            <span className="text-xs font-medium">{typeLabel}</span>
          </div>
        );
      },
    },
    {
      id: 'material',
      header: '物料 / 批号',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-medium">
            <span className="font-mono">{row.original.materialCode || '-'}</span>{' '}
            {row.original.materialName || ''}
          </div>
          <div className="font-mono text-muted-foreground">
            批号：{row.original.lotNo || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'warehouseLocation',
      header: '仓库 / 库位',
      cell: ({ row }) => (
        <div className="text-xs">
          <div>{row.original.warehouseName || '-'}</div>
          <div className="font-mono text-muted-foreground">
            {row.original.locationCode || '-'}
          </div>
        </div>
      ),
    },
    {
      accessorKey: 'qty',
      header: '变动数量',
      cell: ({ row }) => {
        const l = row.original;
        const dirMeta = INVENTORY_DIRECTION_META[l.direction];
        return (
          <span
            className={`font-semibold tabular-nums ${
              dirMeta?.textClass ?? 'text-foreground'
            }`}
          >
            {dirMeta?.sign ?? ''}
            {formatQty(l.qty)}
          </span>
        );
      },
    },
    {
      id: 'afterBalances',
      header: '变动后结存',
      cell: ({ row }) => (
        <div className="text-xs tabular-nums">
          <div>在库：{formatQty(row.original.balanceAfter)}</div>
          <div className="text-muted-foreground">
            锁定：{formatQty(row.original.lockedAfter)}
          </div>
        </div>
      ),
    },
    {
      id: 'source',
      header: '来源单据',
      cell: ({ row }) => (
        <div className="text-xs">
          <div className="font-mono font-medium">
            {row.original.sourceNo || '-'}
          </div>
          <div className="text-muted-foreground">
            {row.original.sourcePage || '-'}
          </div>
        </div>
      ),
    },
    {
      id: 'reversal',
      header: '冲销互链',
      cell: ({ row }) => {
        const l = row.original;
        const revIds = l.reversedByLedgerIds ?? [];
        if (!l.reversalOfId && revIds.length === 0) {
          return <span className="text-xs text-muted-foreground">-</span>;
        }
        return (
          <div className="flex flex-col items-start gap-1">
            {l.reversalOfId ? (
              <div className="flex flex-wrap items-center gap-1">
                <Badge variant="destructive">冲销流水</Badge>
                <button
                  type="button"
                  className="inline-flex items-center gap-0.5 font-mono text-xs text-primary hover:underline cursor-pointer"
                  onClick={() =>
                    handleJumpToRelatedLedger(l.reversalOfId!, l.sourceNo)
                  }
                >
                  <Link2 className="h-3 w-3" />
                  原流水 #{l.reversalOfId}
                </button>
              </div>
            ) : null}
            {revIds.length > 0 ? (
              <div className="flex flex-wrap items-center gap-1">
                <Badge variant="warning">已被冲销</Badge>
                {revIds.map((revId) => (
                  <button
                    key={revId}
                    type="button"
                    className="inline-flex items-center gap-0.5 font-mono text-xs text-primary hover:underline cursor-pointer"
                    onClick={() => handleJumpToRelatedLedger(revId, l.sourceNo)}
                  >
                    <Link2 className="h-3 w-3" />
                    冲销 #{revId}
                  </button>
                ))}
              </div>
            ) : null}
          </div>
        );
      },
    },
    {
      id: 'meta',
      header: '操作人 / 时间',
      cell: ({ row }) => (
        <div className="text-xs">
          <div>{row.original.operatorName || '-'}</div>
          <div className="text-muted-foreground">
            {formatDateTime(row.original.occurredAt)}
          </div>
        </div>
      ),
    },
    {
      id: 'actions',
      header: '操作',
      cell: ({ row }) => {
        const bcCount = row.original.barcodes?.length ?? 0;
        return (
          <div className="flex items-center gap-1.5">
            {bcCount > 0 ? (
              <Badge variant="purple">{bcCount} 码</Badge>
            ) : null}
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() => {
                setLinkLookupNote(null);
                setSelectedLedger(row.original);
              }}
            >
              <Eye className="h-3.5 w-3.5" />
              详情
            </Button>
          </div>
        );
      },
    },
  ];

  return (
    <div className="space-y-4">
      <PageHeader
        title="库存流水"
        subtitle="只追加的库存变动明细账，支持按变动类型/方向/来源单据筛选、条码明细展开及冲销流水双向互链查看。"
      />

      {!canSelect ? (
        <Alert variant="warning">
          <AlertTriangle className="h-4 w-4" />
          <AlertTitle>无查询权限</AlertTitle>
          <AlertDescription>
            当前账号缺少 <code>inv:ledger:select</code> 权限，无法加载库存流水数据。
          </AlertDescription>
        </Alert>
      ) : (
        <DataTable
          data={items}
          columns={columns}
          loading={ledgerQuery.isLoading}
          page={page}
          pageSize={pageSize}
          total={ledgerQuery.data?.total ?? 0}
          onPageChange={(nextPage, nextSize) => {
            setPage(nextPage);
            setPageSize(nextSize);
          }}
          getRowCanExpand={(row) => (row.barcodes?.length ?? 0) > 0}
          renderExpandedRow={(row) => {
            const barcodes = row.barcodes ?? [];
            return (
              <div className="space-y-2">
                <div className="flex items-center gap-2 text-xs font-medium text-muted-foreground">
                  <Barcode className="h-3.5 w-3.5 text-primary" />
                  关联条码明细（共 {barcodes.length} 条）
                </div>
                <div className="rounded-md border border-border bg-background overflow-hidden">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>条码号</TableHead>
                        <TableHead>批号</TableHead>
                        <TableHead className="text-right">数量</TableHead>
                        <TableHead>容器</TableHead>
                        <TableHead className="text-right">追溯</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {barcodes.map((bc, idx) => {
                        const code = bc.barcodeCode || bc.code || '-';
                        return (
                          <TableRow key={bc.id || bc.barcodeId || `${code}-${idx}`}>
                            <TableCell className="font-mono text-xs font-medium">
                              {code}
                            </TableCell>
                            <TableCell className="font-mono text-xs">
                              {bc.lotNo || row.lotNo || '-'}
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(bc.qty)}
                            </TableCell>
                            <TableCell className="font-mono text-xs">
                              {bc.containerCode || '-'}
                            </TableCell>
                            <TableCell className="text-right">
                              {code !== '-' ? (
                                <Button
                                  type="button"
                                  size="sm"
                                  variant="ghost"
                                  onClick={() =>
                                    navigate(
                                      `/inventory/trace?direction=forward&barcodeCode=${encodeURIComponent(code)}`,
                                    )
                                  }
                                >
                                  <GitBranch className="h-3.5 w-3.5" />
                                  追溯
                                </Button>
                              ) : null}
                            </TableCell>
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                </div>
              </div>
            );
          }}
          emptyText="暂无符合条件的库存流水"
          searchSlot={
            <div className="flex flex-wrap items-center gap-2">
              <SimpleSelect
                aria-label="筛选物料"
                className="w-44"
                allowClear
                clearLabel="全部物料"
                value={draft.materialId}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, materialId: v }))
                }
                placeholder="全部物料"
                options={(materialsQuery.data ?? []).map((m) => ({
                  value: m.id,
                  label: `${m.code} ${m.name}`,
                }))}
              />
              <SimpleSelect
                aria-label="筛选仓库"
                className="w-36"
                allowClear
                clearLabel="全部仓库"
                value={draft.warehouseId}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, warehouseId: v }))
                }
                placeholder="全部仓库"
                options={(warehousesQuery.data ?? []).map((w) => ({
                  value: w.id,
                  label: `${w.name} (${w.code})`,
                }))}
              />
              <SimpleSelect
                aria-label="筛选变动类型"
                className="w-40"
                allowClear
                clearLabel="全部变动类型"
                value={draft.changeType}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, changeType: v }))
                }
                placeholder="全部变动类型"
                options={changeTypeOptions}
              />
              <SimpleSelect
                aria-label="筛选方向"
                className="w-28"
                allowClear
                clearLabel="全部方向"
                value={draft.direction}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, direction: v }))
                }
                placeholder="全部方向"
                options={[
                  { value: 'in', label: '入库 (+)' },
                  { value: 'out', label: '出库 (-)' },
                ]}
              />
              <SimpleSelect
                aria-label="筛选来源单据类型"
                className="w-40"
                allowClear
                clearLabel="全部来源页"
                value={draft.sourcePage}
                onValueChange={(v) =>
                  setDraft((d) => ({ ...d, sourcePage: v }))
                }
                placeholder="全部来源页"
                options={(pagesQuery.data ?? []).map((p) => ({
                  value: p.code,
                  label: `${p.name} (${p.code})`,
                }))}
              />
              <Input
                aria-label="来源单据号"
                className="w-36 font-mono"
                placeholder="来源单据号..."
                value={draft.sourceNo}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, sourceNo: e.target.value }))
                }
                onKeyDown={(e) => {
                  if (e.key === 'Enter') handleSearch();
                }}
              />
              <Input
                aria-label="开始日期"
                type="date"
                className="w-36"
                value={draft.dateFrom}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, dateFrom: e.target.value }))
                }
              />
              <Input
                aria-label="结束日期"
                type="date"
                className="w-36"
                value={draft.dateTo}
                onChange={(e) =>
                  setDraft((d) => ({ ...d, dateTo: e.target.value }))
                }
              />
              <Button type="button" size="sm" onClick={handleSearch}>
                <Search className="h-3.5 w-3.5" />
                查询
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={handleReset}
              >
                <RotateCcw className="h-3.5 w-3.5" />
                重置
              </Button>
            </div>
          }
        />
      )}

      <Sheet
        open={Boolean(selectedLedger)}
        onOpenChange={(open) => {
          if (!open) {
            setSelectedLedger(null);
            setLinkLookupNote(null);
          }
        }}
      >
        <SheetContent
          className="w-full sm:max-w-2xl overflow-y-auto"
          data-testid="ledger-detail-drawer"
        >
          <SheetHeader>
            <SheetTitle className="flex items-center gap-2">
              流水详情 #{selectedLedger?.id}
            </SheetTitle>
            <SheetDescription>
              查看过账流水属性、关联冲销链路与条码明细。
            </SheetDescription>
          </SheetHeader>

          {selectedLedger ? (
            <div className="mt-4 space-y-4">
              {linkLookupNote ? (
                <Alert variant="warning">
                  <AlertTriangle className="h-4 w-4" />
                  <AlertDescription>{linkLookupNote}</AlertDescription>
                </Alert>
              ) : null}

              <div className="rounded-lg border border-border bg-muted/25 p-4 space-y-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex flex-wrap items-center gap-2">
                    <Badge
                      variant={
                        INVENTORY_DIRECTION_META[selectedLedger.direction]
                          ?.variant ?? 'outline'
                      }
                    >
                      {INVENTORY_DIRECTION_META[selectedLedger.direction]
                        ?.label ?? selectedLedger.direction}
                    </Badge>
                    <span className="font-semibold">
                      {selectedLedger.changeTypeName ||
                        INVENTORY_CHANGE_TYPE_LABELS[selectedLedger.changeType] ||
                        selectedLedger.changeType}
                    </span>
                    {selectedLedger.reversalOfId ? (
                      <Badge variant="destructive">冲销流水</Badge>
                    ) : null}
                    {(selectedLedger.reversedByLedgerIds?.length ?? 0) > 0 ? (
                      <Badge variant="warning">已被冲销</Badge>
                    ) : null}
                  </div>
                  <span
                    className={`text-lg font-bold tabular-nums ${
                      INVENTORY_DIRECTION_META[selectedLedger.direction]
                        ?.textClass ?? ''
                    }`}
                  >
                    {INVENTORY_DIRECTION_META[selectedLedger.direction]?.sign ??
                      ''}
                    {formatQty(selectedLedger.qty)}
                  </span>
                </div>

                <div className="grid grid-cols-2 gap-3 text-xs sm:grid-cols-3">
                  <div>
                    <div className="text-muted-foreground">物料</div>
                    <div className="font-medium">
                      {selectedLedger.materialCode || '-'}{' '}
                      {selectedLedger.materialName || ''}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">仓库 / 库位</div>
                    <div>
                      {selectedLedger.warehouseName || '-'} /{' '}
                      {selectedLedger.locationCode || '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">批号</div>
                    <div className="font-mono">
                      {selectedLedger.lotNo || '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">变动后在库</div>
                    <div className="font-semibold tabular-nums">
                      {formatQty(selectedLedger.balanceAfter)}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">变动后锁定</div>
                    <div className="font-semibold tabular-nums">
                      {formatQty(selectedLedger.lockedAfter)}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">过账记录 ID</div>
                    <div className="font-mono">
                      {selectedLedger.postingId || '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">来源单据</div>
                    <div className="font-mono">
                      {selectedLedger.sourcePage || '-'} /{' '}
                      {selectedLedger.sourceNo || '-'}
                    </div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">操作人</div>
                    <div>{selectedLedger.operatorName || '-'}</div>
                  </div>
                  <div>
                    <div className="text-muted-foreground">发生时间</div>
                    <div>{formatDateTime(selectedLedger.occurredAt)}</div>
                  </div>
                  <div className="col-span-2 sm:col-span-3">
                    <div className="text-muted-foreground">TraceId</div>
                    <div className="font-mono">
                      {selectedLedger.traceId || '-'}
                    </div>
                  </div>
                  {selectedLedger.remark ? (
                    <div className="col-span-2 sm:col-span-3">
                      <div className="text-muted-foreground">备注</div>
                      <div>{selectedLedger.remark}</div>
                    </div>
                  ) : null}
                </div>
              </div>

              {selectedLedger.reversalOfId ||
              (selectedLedger.reversedByLedgerIds?.length ?? 0) > 0 ? (
                <div className="rounded-lg border border-border p-4 space-y-2.5">
                  <div className="text-sm font-semibold">冲销关联链</div>
                  <div className="flex flex-wrap items-center gap-2">
                    {selectedLedger.reversalOfId ? (
                      <Button
                        type="button"
                        size="sm"
                        variant="outline"
                        onClick={() =>
                          handleJumpToRelatedLedger(
                            selectedLedger.reversalOfId!,
                            selectedLedger.sourceNo,
                          )
                        }
                      >
                        <Link2 className="h-3.5 w-3.5" />
                        查看原流水 #{selectedLedger.reversalOfId}
                      </Button>
                    ) : null}
                    {(selectedLedger.reversedByLedgerIds ?? []).map((revId) => (
                      <Button
                        key={revId}
                        type="button"
                        size="sm"
                        variant="outline"
                        onClick={() =>
                          handleJumpToRelatedLedger(
                            revId,
                            selectedLedger.sourceNo,
                          )
                        }
                      >
                        <Link2 className="h-3.5 w-3.5" />
                        查看冲销流水 #{revId}
                      </Button>
                    ))}
                  </div>
                </div>
              ) : null}

              <div className="rounded-lg border border-border overflow-hidden">
                <div className="border-b border-border bg-muted/30 px-4 py-2 text-sm font-medium">
                  条码明细（{selectedLedger.barcodes?.length ?? 0} 条）
                </div>
                {(selectedLedger.barcodes?.length ?? 0) === 0 ? (
                  <div className="py-6 text-center text-xs text-muted-foreground">
                    该笔流水无条码明细
                  </div>
                ) : (
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>条码号</TableHead>
                        <TableHead>批号</TableHead>
                        <TableHead className="text-right">数量</TableHead>
                        <TableHead>容器</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {(selectedLedger.barcodes ?? []).map((bc, idx) => (
                        <TableRow
                          key={bc.id || bc.barcodeId || `${bc.barcodeCode}-${idx}`}
                        >
                          <TableCell className="font-mono text-xs">
                            {bc.barcodeCode || bc.code || '-'}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {bc.lotNo || selectedLedger.lotNo || '-'}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {formatQty(bc.qty)}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {bc.containerCode || '-'}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </div>
            </div>
          ) : null}
        </SheetContent>
      </Sheet>
    </div>
  );
}
