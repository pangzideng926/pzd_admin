import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, Calculator, Loader2, Search } from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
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
import { SimpleSelect } from '@/components/ui/select';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import type { PageConfig } from '@/shared/lowcode';
import type { RuntimeRecord } from '../api';
import {
  pullCandidates,
  type PullCandidateItemDto,
  type SourceLinkInput,
  type TransitionRuleConfig,
} from './runtimeApi';
import {
  allocatePullQuantitiesSequentially,
  buildPullTargetPrefill,
  getCandidatePlanAndUsed,
  getCandidateRemainingQty,
  getDocStatusMeta,
} from './runtimeUtils';

export interface PullCandidatesConfirmPayload {
  rule: TransitionRuleConfig;
  headerPatch: Record<string, unknown>;
  detailsPatch: Record<string, RuntimeRecord[]>;
  sourceLink: SourceLinkInput;
  targetDetailCode: string;
  hasOverLimit: boolean;
}

export interface PullCandidatesDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  targetPageCode: string;
  targetConfig: PageConfig;
  pullRules: readonly TransitionRuleConfig[];
  existingRowOffset?: number;
  canOverride?: boolean;
  onConfirm: (payload: PullCandidatesConfirmPayload) => void;
}

const IGNORED_LINE_KEYS = new Set([
  'id',
  'header_id',
  'headerId',
  'tenant_id',
  'tenantId',
  'is_deleted',
  'isDeleted',
  'progress',
  'sort',
  'version',
  'rowVersion',
  'source_page',
  'source_id',
  'source_line_id',
]);

const LINE_FIELD_TITLE_FALLBACKS: Record<string, string> = {
  material_id: '品号',
  uom_id: '单位',
  warehouse_id: '仓库',
  location_id: '库位',
  to_warehouse_id: '调入仓库',
  to_location_id: '调入库位',
  lot_no: '批号',
  qty: '数量',
  unit_price: '单价',
  amount: '金额',
  remark: '备注',
  delivery_date: '交期',
};

function getCandidateKey(item: PullCandidateItemDto): string {
  return `${item.ruleCode}:${item.sourcePage}:${item.sourceId}:${item.sourceLineId ?? 'head'}`;
}

function summarizeSourceLineFields(
  item: PullCandidateItemDto,
): Array<{ key: string; title: string; value: string }> {
  const entries: Array<{ key: string; title: string; value: string }> = [];
  for (const [key, val] of Object.entries(item.sourceLine ?? {})) {
    if (IGNORED_LINE_KEYS.has(key) || val === null || val === undefined || val === '') {
      continue;
    }
    const title = item.sourceFieldTitles?.[key] ?? LINE_FIELD_TITLE_FALLBACKS[key] ?? key;
    const displayValue = item.sourceLineLabels?.[key] ?? String(val);
    entries.push({ key, title, value: displayValue });
  }
  return entries.slice(0, 6);
}

/** 选单拉单弹窗：支持跨来源单据勾选、逐行改数、按选择顺序分摊及 limits 瓶颈提示 */
export function PullCandidatesDialog({
  open,
  onOpenChange,
  targetPageCode,
  targetConfig,
  pullRules,
  existingRowOffset = 0,
  canOverride = false,
  onConfirm,
}: PullCandidatesDialogProps) {
  const [selectedRuleCode, setSelectedRuleCode] = useState<string>('');
  const [keywordInput, setKeywordInput] = useState('');
  const [appliedKeyword, setAppliedKeyword] = useState('');
  const [selectedOrder, setSelectedOrder] = useState<string[]>([]);
  const [qtyMap, setQtyMap] = useState<Record<string, number>>({});
  const [totalQtyInput, setTotalQtyInput] = useState('');

  const activeRule = useMemo(
    () =>
      pullRules.find((r) => r.code === selectedRuleCode) ??
      pullRules[0] ??
      null,
    [pullRules, selectedRuleCode],
  );

  const candidatesQuery = useQuery({
    queryKey: [
      'lowcode-runtime',
      'pull-candidates',
      targetPageCode,
      activeRule?.code ?? '',
      appliedKeyword,
    ],
    enabled: open && Boolean(targetPageCode) && Boolean(activeRule),
    staleTime: 0,
    queryFn: () =>
      pullCandidates(targetPageCode, {
        ruleCode: activeRule?.code,
        keyword: appliedKeyword || undefined,
        page: 1,
        pageSize: 100,
      }),
  });

  const items = useMemo(
    () => candidatesQuery.data?.items ?? [],
    [candidatesQuery.data?.items],
  );

  const itemByKey = useMemo(() => {
    const map = new Map<string, PullCandidateItemDto>();
    for (const item of items) {
      map.set(getCandidateKey(item), item);
    }
    return map;
  }, [items]);

  const selectedSet = useMemo(() => new Set(selectedOrder), [selectedOrder]);

  const orderedSelectedEntries = useMemo(() => {
    const list: Array<{ key: string; item: PullCandidateItemDto; qty: number; remaining: number }> = [];
    for (const key of selectedOrder) {
      const item = itemByKey.get(key);
      if (!item) continue;
      const remaining = getCandidateRemainingQty(item);
      const qty = qtyMap[key] !== undefined ? qtyMap[key] : remaining;
      list.push({ key, item, qty, remaining });
    }
    return list;
  }, [selectedOrder, itemByKey, qtyMap]);

  const totalSelectedAvailable = useMemo(
    () => orderedSelectedEntries.reduce((sum, e) => sum + e.remaining, 0),
    [orderedSelectedEntries],
  );

  const totalSelectedRequested = useMemo(
    () => orderedSelectedEntries.reduce((sum, e) => sum + (Number.isFinite(e.qty) ? e.qty : 0), 0),
    [orderedSelectedEntries],
  );

  const overLimitRows = useMemo(
    () => orderedSelectedEntries.filter((e) => e.qty > e.remaining),
    [orderedSelectedEntries],
  );

  const hasOverLimit =
    overLimitRows.length > 0 ||
    (orderedSelectedEntries.length > 0 &&
      totalSelectedRequested > totalSelectedAvailable);

  const resetLocalState = () => {
    setKeywordInput('');
    setAppliedKeyword('');
    setSelectedOrder([]);
    setQtyMap({});
    setTotalQtyInput('');
  };

  const toggleItem = (item: PullCandidateItemDto, checked: boolean) => {
    const key = getCandidateKey(item);
    if (checked) {
      setSelectedOrder((prev) => (prev.includes(key) ? prev : [...prev, key]));
      setQtyMap((prev) => {
        if (prev[key] !== undefined) return prev;
        return { ...prev, [key]: getCandidateRemainingQty(item) };
      });
    } else {
      setSelectedOrder((prev) => prev.filter((k) => k !== key));
    }
  };

  const handleAllocateByOrder = () => {
    if (orderedSelectedEntries.length === 0) {
      toast.warning('请先勾选至少一条来源明细行');
      return;
    }
    const totalNum = Number(totalQtyInput);
    if (!Number.isFinite(totalNum) || totalNum <= 0) {
      toast.warning('请输入大于 0 的本次总数量');
      return;
    }
    const { allocations } = allocatePullQuantitiesSequentially(
      orderedSelectedEntries.map((e) => e.item),
      totalNum,
      getCandidateKey,
    );
    setQtyMap((prev) => ({ ...prev, ...allocations }));
  };

  const handleConfirm = () => {
    if (!activeRule) {
      return;
    }
    const positiveEntries = orderedSelectedEntries
      .filter((e) => Number.isFinite(e.qty) && e.qty > 0)
      .map((e) => ({ item: e.item, qty: e.qty }));

    if (positiveEntries.length === 0) {
      toast.warning('请选择来源明细行并输入大于 0 的拉取数量');
      return;
    }

    const prefill = buildPullTargetPrefill(
      activeRule,
      targetConfig,
      positiveEntries,
      existingRowOffset,
    );

    onConfirm({
      rule: activeRule,
      headerPatch: prefill.headerPatch,
      detailsPatch: prefill.detailsPatch,
      sourceLink: prefill.sourceLink,
      targetDetailCode: prefill.targetDetailCode,
      hasOverLimit,
    });
    resetLocalState();
    onOpenChange(false);
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!next) {
          resetLocalState();
        }
        onOpenChange(next);
      }}
    >
      <DialogContent className="flex max-h-[88vh] max-w-5xl flex-col gap-0 p-0">
        <DialogHeader className="border-b border-border px-6 py-4">
          <DialogTitle>选单带入</DialogTitle>
          <DialogDescription>
            从上游已审核/已确认来源单据选择明细行，支持跨单勾选与按选择顺序分摊数量。
          </DialogDescription>
        </DialogHeader>

        <div className="flex-1 space-y-3 overflow-y-auto px-6 py-4">
          {/* 查询与分摊工具栏 */}
          <div className="flex flex-wrap items-end justify-between gap-3 rounded-lg border border-border bg-muted/20 p-3">
            <div className="flex flex-wrap items-end gap-2">
              {pullRules.length > 1 ? (
                <div className="space-y-1">
                  <Label className="text-xs">拉单规则</Label>
                  <SimpleSelect
                    aria-label="拉单规则"
                    value={activeRule?.code ?? ''}
                    onValueChange={(val) => {
                      setSelectedRuleCode(val);
                      setSelectedOrder([]);
                      setQtyMap({});
                    }}
                    className="h-8 w-44 text-xs"
                    options={pullRules.map((r) => ({
                      label: r.name || r.code,
                      value: r.code,
                    }))}
                  />
                </div>
              ) : activeRule ? (
                <Badge variant="outline" className="h-8 px-2.5 text-xs">
                  规则：{activeRule.name || activeRule.code}
                </Badge>
              ) : null}

              <div className="space-y-1">
                <Label htmlFor="pull-search-input" className="text-xs">
                  来源单号 / 关键字
                </Label>
                <div className="flex items-center gap-1.5">
                  <Input
                    id="pull-search-input"
                    aria-label="来源单号或关键字"
                    placeholder="输入来源单号或关键字..."
                    value={keywordInput}
                    onChange={(e) => setKeywordInput(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        setAppliedKeyword(keywordInput.trim());
                      }
                    }}
                    className="h-8 w-52 text-xs"
                  />
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    className="h-8 text-xs"
                    onClick={() => setAppliedKeyword(keywordInput.trim())}
                  >
                    <Search className="h-3.5 w-3.5" />
                    查询
                  </Button>
                </div>
              </div>
            </div>

            <div className="flex flex-wrap items-end gap-2">
              <div className="space-y-1">
                <Label htmlFor="pull-total-qty-input" className="text-xs">
                  本次总数量
                </Label>
                <Input
                  id="pull-total-qty-input"
                  type="number"
                  min={0}
                  step="any"
                  aria-label="本次总数量"
                  placeholder="输入总数量"
                  value={totalQtyInput}
                  onChange={(e) => setTotalQtyInput(e.target.value)}
                  className="h-8 w-32 text-xs tabular-nums"
                />
              </div>
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="h-8 text-xs"
                onClick={handleAllocateByOrder}
              >
                <Calculator className="h-3.5 w-3.5" />
                按选择顺序分摊
              </Button>
            </div>
          </div>

          {hasOverLimit ? (
            <Alert
              variant="destructive"
              className="border-amber-300 bg-amber-50/90 text-amber-900"
            >
              <AlertTriangle className="h-4 w-4 text-amber-700" />
              <AlertTitle className="text-xs font-semibold text-amber-900">
                拉取数量超出可用余量
              </AlertTitle>
              <AlertDescription className="text-xs text-amber-800">
                当前已分配数量 {totalSelectedRequested}，所选行可用余量合计{' '}
                {totalSelectedAvailable}。
                {activeRule?.overrideWithReason && canOverride
                  ? ' 您拥有超额放行权限，保存提交时将弹窗填写超额原因放行。'
                  : activeRule?.overLimit?.mode === 'split'
                    ? ' 超出部分将按规则拆单处理。'
                    : ' 请调减拉取数量或确认规则超额配置。'}
              </AlertDescription>
            </Alert>
          ) : null}

          <div className="overflow-x-auto rounded-lg border border-border">
            <Table>
              <TableHeader>
                <TableRow className="hover:bg-transparent">
                  <TableHead className="w-16 text-center">选择</TableHead>
                  <TableHead className="min-w-36">来源单号</TableHead>
                  <TableHead className="min-w-52">来源行字段</TableHead>
                  <TableHead className="w-24 text-right">总计划</TableHead>
                  <TableHead className="w-24 text-right">已用</TableHead>
                  <TableHead className="w-28 text-right">剩余可用</TableHead>
                  <TableHead className="min-w-44">limits 瓶颈说明</TableHead>
                  <TableHead className="w-36">本次拉取数量</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {candidatesQuery.isLoading ? (
                  <TableRow>
                    <TableCell colSpan={8} className="py-10 text-center">
                      <div className="inline-flex items-center gap-2 text-xs text-muted-foreground">
                        <Loader2 className="h-4 w-4 animate-spin text-primary" />
                        <span>正在加载可拉取来源明细...</span>
                      </div>
                    </TableCell>
                  </TableRow>
                ) : items.length === 0 ? (
                  <TableRow>
                    <TableCell
                      colSpan={8}
                      className="py-10 text-center text-xs text-muted-foreground"
                    >
                      暂无可拉取的来源单据明细
                    </TableCell>
                  </TableRow>
                ) : (
                  items.map((item, idx) => {
                    const key = getCandidateKey(item);
                    const checked = selectedSet.has(key);
                    const orderIdx = selectedOrder.indexOf(key);
                    const { planQty, usedQty, remainingQty } =
                      getCandidatePlanAndUsed(item, activeRule);
                    const currentQty =
                      qtyMap[key] !== undefined ? qtyMap[key] : remainingQty;
                    const rowExceeded = checked && currentQty > remainingQty;
                    const statusMeta = getDocStatusMeta(item.docStatus);
                    const lineFields = summarizeSourceLineFields(item);

                    return (
                      <TableRow
                        key={key}
                        className={
                          rowExceeded
                            ? 'bg-amber-50/70 hover:bg-amber-50'
                            : checked
                              ? 'bg-primary/5'
                              : undefined
                        }
                      >
                        <TableCell className="text-center">
                          <div className="inline-flex items-center gap-1.5">
                            <Checkbox
                              checked={checked}
                              aria-label={`选择来源行 ${item.sourceDocNo} 第${idx + 1}行`}
                              onCheckedChange={(val) =>
                                toggleItem(item, val === true)
                              }
                            />
                            {orderIdx >= 0 ? (
                              <Badge
                                variant="info"
                                className="px-1 py-0 text-[10px] tabular-nums"
                              >
                                #{orderIdx + 1}
                              </Badge>
                            ) : null}
                          </div>
                        </TableCell>
                        <TableCell>
                          <div className="space-y-1">
                            <div className="font-mono text-xs font-medium text-foreground">
                              {item.sourceDocNo || `#${item.sourceId}`}
                            </div>
                            <div className="flex flex-wrap items-center gap-1">
                              <Badge
                                variant={statusMeta.variant}
                                className="px-1.5 py-0 text-[10px]"
                              >
                                {statusMeta.label}
                              </Badge>
                              <span className="text-[10px] text-muted-foreground">
                                {item.sourcePage}
                              </span>
                            </div>
                          </div>
                        </TableCell>
                        <TableCell>
                          {lineFields.length === 0 ? (
                            <span className="text-xs text-muted-foreground">
                              -
                            </span>
                          ) : (
                            <div className="flex flex-wrap gap-1">
                              {lineFields.map((lf) => (
                                <Badge
                                  key={lf.key}
                                  variant="secondary"
                                  className="text-[11px] font-normal"
                                >
                                  {lf.title}: {lf.value}
                                </Badge>
                              ))}
                            </div>
                          )}
                        </TableCell>
                        <TableCell className="text-right text-xs tabular-nums">
                          {planQty !== null ? planQty : '-'}
                        </TableCell>
                        <TableCell className="text-right text-xs tabular-nums">
                          {usedQty !== null ? usedQty : '-'}
                        </TableCell>
                        <TableCell className="text-right">
                          <span className="font-semibold text-primary tabular-nums">
                            {remainingQty}
                          </span>
                        </TableCell>
                        <TableCell>
                          {item.limitSummary ? (
                            <span className="text-xs text-amber-700">
                              {item.limitSummary}
                            </span>
                          ) : item.limitValues && item.limitValues.length > 0 ? (
                            <span className="text-xs text-muted-foreground">
                              上限约束: {item.limitValues.join(' / ')}
                            </span>
                          ) : (
                            <span className="text-xs text-muted-foreground">
                              无额外瓶颈
                            </span>
                          )}
                        </TableCell>
                        <TableCell>
                          <div className="space-y-1">
                            <Input
                              type="number"
                              min={0}
                              step="any"
                              aria-label={`拉取数量 ${item.sourceDocNo} 第${idx + 1}行`}
                              disabled={!checked}
                              value={checked ? String(currentQty) : ''}
                              placeholder={String(remainingQty)}
                              onChange={(e) => {
                                const val =
                                  e.target.value === ''
                                    ? 0
                                    : Number(e.target.value);
                                setQtyMap((prev) => ({
                                  ...prev,
                                  [key]: Number.isFinite(val) ? val : 0,
                                }));
                              }}
                              className={`h-8 w-28 text-xs tabular-nums ${
                                rowExceeded
                                  ? 'border-amber-500 ring-1 ring-amber-400'
                                  : ''
                              }`}
                            />
                            {rowExceeded ? (
                              <span className="block text-[10px] font-medium text-amber-700">
                                超出可用余量 ({remainingQty})
                              </span>
                            ) : null}
                          </div>
                        </TableCell>
                      </TableRow>
                    );
                  })
                )}
              </TableBody>
            </Table>
          </div>
        </div>

        <DialogFooter className="border-t border-border bg-muted/20 px-6 py-3.5 sm:justify-between">
          <div className="flex items-center gap-2 text-xs text-muted-foreground">
            <span>已选 {orderedSelectedEntries.length} 行</span>
            <span>·</span>
            <span className="tabular-nums">
              本次合计拉取 {totalSelectedRequested} / 可用 {totalSelectedAvailable}
            </span>
          </div>
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="outline"
              onClick={() => onOpenChange(false)}
            >
              取消
            </Button>
            <Button
              type="button"
              disabled={orderedSelectedEntries.length === 0}
              onClick={handleConfirm}
            >
              确定带入
            </Button>
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
