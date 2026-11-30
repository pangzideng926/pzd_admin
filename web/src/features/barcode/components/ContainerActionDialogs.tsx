import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  AlertCircle,
  ArrowRightLeft,
  Box,
  History,
  Loader2,
  PackageMinus,
  PackagePlus,
  Printer,
} from 'lucide-react';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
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
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';
import { barcodeMasterDataApi, containerApi } from '../api';
import type {
  BcContainerDto,
  ContainerDetailDto,
  ContainerTransferResultDto,
} from '../types';
import {
  BARCODE_FLOW_STATUS_META,
  BARCODE_KIND_META,
  BARCODE_PERMISSIONS,
  BARCODE_QUALITY_STATUS_META,
  CONTAINER_CAPACITY_MODE_LABELS,
  CONTAINER_KIND_LABELS,
  CONTAINER_LOG_ACTION_LABELS,
  CONTAINER_STATUS_META,
  createIdempotencyKey,
  formatDateTime,
  formatQty,
  getContainerAllowNest,
  parseCodeLines,
} from '../utils';

export interface ContainerGenerateDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onGenerated: (containers: BcContainerDto[]) => void;
  onPrintContainers?: (containers: BcContainerDto[]) => void;
}

export function ContainerGenerateDialog({
  open,
  onOpenChange,
  onGenerated,
  onPrintContainers,
}: ContainerGenerateDialogProps) {
  const [containerTypeId, setContainerTypeId] = useState('');
  const [count, setCount] = useState('1');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [generatedList, setGeneratedList] = useState<BcContainerDto[] | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setErrorMsg(null);
      setGeneratedList(null);
      setCount('1');
      setRemark('');
    }
  }

  const typesQuery = useQuery({
    queryKey: ['barcode-container-types'],
    enabled: open,
    queryFn: () => barcodeMasterDataApi.listContainerTypes(),
  });

  const enabledTypes = useMemo(
    () => (typesQuery.data ?? []).filter((t) => t.status === 1),
    [typesQuery.data],
  );

  const mutation = useMutation({
    mutationFn: () =>
      containerApi.generate({
        containerTypeId,
        count: Math.trunc(Number(count)),
        remark: remark.trim() || undefined,
      }),
    onSuccess: (items) => {
      setErrorMsg(null);
      setGeneratedList(items);
      toast.success(`成功生成 ${items.length} 个容器码`);
      onGenerated(items);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '生成容器码失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!containerTypeId) {
      setErrorMsg('请选择容器类型');
      return;
    }
    const parsedCount = Math.trunc(Number(count));
    if (!Number.isFinite(parsedCount) || parsedCount < 1 || parsedCount > 200) {
      setErrorMsg('生成数量必须在 1 到 200 之间');
      return;
    }
    setErrorMsg(null);
    mutation.mutate();
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>批量生成容器码</DialogTitle>
          <DialogDescription>
            按选择的容器类型生成指定数量的容器条码及容器档案（初始状态为“空”）。
          </DialogDescription>
        </DialogHeader>

        {generatedList ? (
          <div className="space-y-4">
            <Alert variant="success">
              <AlertTitle>已生成 {generatedList.length} 个容器码</AlertTitle>
              <AlertDescription className="mt-1 max-h-40 overflow-y-auto font-mono text-xs space-y-0.5">
                {generatedList.map((c) => (
                  <div key={c.id}>{c.code}</div>
                ))}
              </AlertDescription>
            </Alert>
            <DialogFooter>
              {onPrintContainers ? (
                <Button
                  type="button"
                  onClick={() => onPrintContainers(generatedList)}
                >
                  <Printer className="h-4 w-4" />
                  打印容器标签
                </Button>
              ) : null}
              <Button
                type="button"
                variant="outline"
                onClick={() => onOpenChange(false)}
              >
                关闭
              </Button>
            </DialogFooter>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="space-y-4">
            {errorMsg ? (
              <Alert variant="destructive">
                <AlertCircle className="h-4 w-4" />
                <AlertDescription>{errorMsg}</AlertDescription>
              </Alert>
            ) : null}

            <div className="space-y-1.5">
              <Label htmlFor="gen-container-type">容器类型 *</Label>
              <SimpleSelect
                id="gen-container-type"
                value={containerTypeId}
                onValueChange={setContainerTypeId}
                placeholder="请选择容器类型"
                options={enabledTypes.map((t) => ({
                  value: t.id,
                  label: `${t.name} (${t.code}) · ${CONTAINER_KIND_LABELS[t.kind] ?? t.kind} · 上限 ${t.capacity}`,
                }))}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="gen-container-count">生成数量 (1-200) *</Label>
              <Input
                id="gen-container-count"
                type="number"
                min={1}
                max={200}
                value={count}
                onChange={(e) => setCount(e.target.value)}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="gen-container-remark">备注</Label>
              <Input
                id="gen-container-remark"
                placeholder="选填说明"
                value={remark}
                onChange={(e) => setRemark(e.target.value)}
              />
            </div>

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => onOpenChange(false)}
              >
                取消
              </Button>
              <Button type="submit" disabled={mutation.isPending}>
                {mutation.isPending ? (
                  <Loader2 className="h-4 w-4 animate-spin" />
                ) : null}
                确认生成
              </Button>
            </DialogFooter>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}

export interface ContainerPackDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  container: BcContainerDto | null;
  onSuccess: (detail: ContainerDetailDto) => void;
}

export function ContainerPackDialog({
  open,
  onOpenChange,
  container,
  onSuccess,
}: ContainerPackDialogProps) {
  const [codesText, setCodesText] = useState('');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setCodesText('');
      setRemark('');
      setErrorMsg(null);
    }
  }

  const targetCodes = useMemo(() => parseCodeLines(codesText), [codesText]);

  const mutation = useMutation({
    mutationFn: async (codes: string[]) => {
      if (!container) {
        throw new Error('未选择目标容器');
      }
      return containerApi.pack(container.code, {
        targetCodes: codes,
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('pack'),
      });
    },
    onSuccess: (detail) => {
      toast.success(`容器 ${detail.container.code} 装箱成功`);
      onSuccess(detail);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '装箱失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (targetCodes.length === 0) {
      setErrorMsg('请输入至少一个待装箱的单品码、批号码或子容器码');
      return;
    }
    setErrorMsg(null);
    mutation.mutate(targetCodes);
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>容器装箱</DialogTitle>
          <DialogDescription>
            扫描或输入待装入的单品码、批号码或子容器码（支持最多 3 层嵌套、自动校验仓位/容量/混装）。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {container ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm flex flex-wrap items-center justify-between gap-2">
              <span>
                目标容器：<code className="font-mono font-semibold">{container.code}</code>
              </span>
              <span className="text-xs text-muted-foreground">
                {container.warehouseName || '空容器待定仓位'} /{' '}
                {container.locationName || '-'}
              </span>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive" data-testid="pack-error-alert">
              <AlertCircle className="h-4 w-4" />
              <AlertTitle>装箱校验未通过</AlertTitle>
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <div className="flex items-center justify-between">
              <Label htmlFor="pack-codes">条码 / 子容器编码（每行或逗号分隔）</Label>
              <Badge variant="secondary">已输入 {targetCodes.length} 个</Badge>
            </div>
            <Textarea
              id="pack-codes"
              rows={5}
              className="font-mono text-xs"
              placeholder="输入要装入的条码号或子容器码"
              value={codesText}
              onChange={(e) => setCodesText(e.target.value)}
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="pack-remark">备注</Label>
            <Input
              id="pack-remark"
              placeholder="选填装箱备注"
              value={remark}
              onChange={(e) => setRemark(e.target.value)}
            />
          </div>

          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              取消
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              {mutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确认装箱
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface ContainerUnpackDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  container: BcContainerDto | null;
  initialSelectedCodes?: string[];
  onSuccess: (detail: ContainerDetailDto) => void;
}

export function ContainerUnpackDialog({
  open,
  onOpenChange,
  container,
  initialSelectedCodes = [],
  onSuccess,
}: ContainerUnpackDialogProps) {
  const [unpackAll, setUnpackAll] = useState(initialSelectedCodes.length === 0);
  const [selectedCodes, setSelectedCodes] = useState<string[]>(initialSelectedCodes);
  const [manualCodesText, setManualCodesText] = useState('');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setUnpackAll(initialSelectedCodes.length === 0);
      setSelectedCodes(initialSelectedCodes);
      setManualCodesText('');
      setRemark('');
      setErrorMsg(null);
    }
  }

  const detailQuery = useQuery({
    queryKey: ['container-detail-unpack', container?.code],
    enabled: open && Boolean(container?.code),
    queryFn: () => containerApi.detail(container!.code),
  });

  const directCandidates = useMemo(() => {
    const d = detailQuery.data;
    if (!d) return [];
    return [
      ...d.childContainers.map((c) => ({
        code: c.code,
        label: `[子容器] ${c.code} (${c.containerTypeName || ''})`,
      })),
      ...d.items.map((b) => ({
        code: b.code,
        label: `[条码] ${b.code} · ${b.materialName || b.materialCode || ''} × ${formatQty(b.qty)}`,
      })),
    ];
  }, [detailQuery.data]);

  const mutation = useMutation({
    mutationFn: async () => {
      if (!container) {
        throw new Error('未选择容器');
      }
      const manual = parseCodeLines(manualCodesText);
      const targetCodes = Array.from(new Set([...selectedCodes, ...manual]));
      return containerApi.unpack(container.code, {
        unpackAll,
        ...(unpackAll ? {} : { targetCodes }),
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('unpack'),
      });
    },
    onSuccess: (detail) => {
      toast.success(`容器 ${detail.container.code} 拆箱完成`);
      onSuccess(detail);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '拆箱失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    const manual = parseCodeLines(manualCodesText);
    const merged = Array.from(new Set([...selectedCodes, ...manual]));
    if (!unpackAll && merged.length === 0) {
      setErrorMsg('请勾选全部拆箱或选择/输入至少一个待拆箱编码');
      return;
    }
    setErrorMsg(null);
    mutation.mutate();
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>容器拆箱</DialogTitle>
          <DialogDescription>
            移出容器内部分或全部内容物；容器变空后自动重置为空状态并清空仓位。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {container ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm">
              容器：<code className="font-mono font-semibold">{container.code}</code>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="flex items-center gap-2">
            <Checkbox
              id="unpack-all"
              checked={unpackAll}
              onCheckedChange={(checked) => setUnpackAll(checked === true)}
            />
            <Label htmlFor="unpack-all" className="cursor-pointer">
              全部拆箱（移出容器内全部直接内容物）
            </Label>
          </div>

          {!unpackAll ? (
            <div className="space-y-3">
              {directCandidates.length > 0 ? (
                <div className="max-h-44 overflow-y-auto rounded-md border border-border p-2 space-y-1.5">
                  {directCandidates.map((item) => {
                    const checked = selectedCodes.includes(item.code);
                    return (
                      <label
                        key={item.code}
                        className="flex items-center gap-2 rounded px-2 py-1 text-xs hover:bg-muted/50 cursor-pointer"
                      >
                        <Checkbox
                          checked={checked}
                          onCheckedChange={(next) => {
                            setSelectedCodes((prev) =>
                              next === true
                                ? [...prev, item.code]
                                : prev.filter((c) => c !== item.code),
                            );
                          }}
                        />
                        <span className="font-mono">{item.label}</span>
                      </label>
                    );
                  })}
                </div>
              ) : null}

              <div className="space-y-1.5">
                <Label htmlFor="unpack-manual-codes">或手动输入待拆箱编码</Label>
                <Textarea
                  id="unpack-manual-codes"
                  rows={3}
                  className="font-mono text-xs"
                  placeholder="输入条码或子容器码（选填）"
                  value={manualCodesText}
                  onChange={(e) => setManualCodesText(e.target.value)}
                />
              </div>
            </div>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="unpack-remark">备注</Label>
            <Input
              id="unpack-remark"
              placeholder="选填拆箱备注"
              value={remark}
              onChange={(e) => setRemark(e.target.value)}
            />
          </div>

          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              取消
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              {mutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确认拆箱
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface ContainerTransferDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  container: BcContainerDto | null;
  initialSelectedCodes?: string[];
  onSuccess: (res: ContainerTransferResultDto) => void;
}

export function ContainerTransferDialog({
  open,
  onOpenChange,
  container,
  initialSelectedCodes = [],
  onSuccess,
}: ContainerTransferDialogProps) {
  const [toContainerCode, setToContainerCode] = useState('');
  const [transferAll, setTransferAll] = useState(
    initialSelectedCodes.length === 0,
  );
  const [selectedCodes, setSelectedCodes] =
    useState<string[]>(initialSelectedCodes);
  const [manualCodesText, setManualCodesText] = useState('');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setToContainerCode('');
      setTransferAll(initialSelectedCodes.length === 0);
      setSelectedCodes(initialSelectedCodes);
      setManualCodesText('');
      setRemark('');
      setErrorMsg(null);
    }
  }

  const detailQuery = useQuery({
    queryKey: ['container-detail-transfer', container?.code],
    enabled: open && Boolean(container?.code),
    queryFn: () => containerApi.detail(container!.code),
  });

  const containersQuery = useQuery({
    queryKey: ['container-transfer-targets'],
    enabled: open,
    queryFn: () => containerApi.page({ page: 1, pageSize: 100 }),
  });

  const directCandidates = useMemo(() => {
    const d = detailQuery.data;
    if (!d) return [];
    return [
      ...d.childContainers.map((c) => ({
        code: c.code,
        label: `[子容器] ${c.code} (${c.containerTypeName || ''})`,
      })),
      ...d.items.map((b) => ({
        code: b.code,
        label: `[条码] ${b.code} · ${b.materialName || b.materialCode || ''} × ${formatQty(b.qty)}`,
      })),
    ];
  }, [detailQuery.data]);

  const targetContainerOptions = useMemo(() => {
    return (containersQuery.data?.items ?? [])
      .filter((c) => c.code !== container?.code && c.status !== 'disabled')
      .map((c) => ({
        value: c.code,
        label: `${c.code} · ${c.containerTypeName || ''} (${CONTAINER_STATUS_META[c.status]?.label ?? c.status})`,
      }));
  }, [containersQuery.data, container?.code]);

  const mutation = useMutation({
    mutationFn: async () => {
      if (!container) {
        throw new Error('未选择源容器');
      }
      const manual = parseCodeLines(manualCodesText);
      const targetCodes = Array.from(new Set([...selectedCodes, ...manual]));
      return containerApi.transfer(container.code, {
        toContainerCode: toContainerCode.trim(),
        transferAll,
        ...(transferAll ? {} : { targetCodes }),
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('transfer'),
      });
    },
    onSuccess: (res) => {
      toast.success(
        `已将内容物从 ${res.fromContainer.code} 转入 ${res.toContainer.code}`,
      );
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '转箱失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!toContainerCode.trim()) {
      setErrorMsg('请输入或选择目标容器编码');
      return;
    }
    const manual = parseCodeLines(manualCodesText);
    const merged = Array.from(new Set([...selectedCodes, ...manual]));
    if (!transferAll && merged.length === 0) {
      setErrorMsg('请勾选全部转箱或选择/输入待转箱编码');
      return;
    }
    setErrorMsg(null);
    mutation.mutate();
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>容器转箱</DialogTitle>
          <DialogDescription>
            在同一事务中将源容器的部分或全部内容物转入目标容器，自动执行目标容器的仓位/容量/混装/嵌套校验。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {container ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm">
              源容器：<code className="font-mono font-semibold">{container.code}</code>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="transfer-target">目标容器编码 *</Label>
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
              <SimpleSelect
                value={
                  targetContainerOptions.some((o) => o.value === toContainerCode)
                    ? toContainerCode
                    : ''
                }
                onValueChange={(val) => {
                  if (val) setToContainerCode(val);
                }}
                placeholder="从列表选择目标容器"
                options={targetContainerOptions}
              />
              <Input
                id="transfer-target"
                placeholder="或直接扫码输入目标容器码"
                className="font-mono"
                value={toContainerCode}
                onChange={(e) => setToContainerCode(e.target.value)}
              />
            </div>
          </div>

          <div className="flex items-center gap-2">
            <Checkbox
              id="transfer-all"
              checked={transferAll}
              onCheckedChange={(checked) => setTransferAll(checked === true)}
            />
            <Label htmlFor="transfer-all" className="cursor-pointer">
              全部转箱
            </Label>
          </div>

          {!transferAll ? (
            <div className="space-y-3">
              {directCandidates.length > 0 ? (
                <div className="max-h-40 overflow-y-auto rounded-md border border-border p-2 space-y-1.5">
                  {directCandidates.map((item) => {
                    const checked = selectedCodes.includes(item.code);
                    return (
                      <label
                        key={item.code}
                        className="flex items-center gap-2 rounded px-2 py-1 text-xs hover:bg-muted/50 cursor-pointer"
                      >
                        <Checkbox
                          checked={checked}
                          onCheckedChange={(next) => {
                            setSelectedCodes((prev) =>
                              next === true
                                ? [...prev, item.code]
                                : prev.filter((c) => c !== item.code),
                            );
                          }}
                        />
                        <span className="font-mono">{item.label}</span>
                      </label>
                    );
                  })}
                </div>
              ) : null}

              <div className="space-y-1.5">
                <Label htmlFor="transfer-manual-codes">或手动输入编码</Label>
                <Textarea
                  id="transfer-manual-codes"
                  rows={2}
                  className="font-mono text-xs"
                  placeholder="输入条码或子容器码（选填）"
                  value={manualCodesText}
                  onChange={(e) => setManualCodesText(e.target.value)}
                />
              </div>
            </div>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="transfer-remark">备注</Label>
            <Input
              id="transfer-remark"
              placeholder="选填转箱备注"
              value={remark}
              onChange={(e) => setRemark(e.target.value)}
            />
          </div>

          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              取消
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              {mutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确认转箱
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface ContainerDetailDrawerProps {
  open: boolean;
  code: string | null;
  onOpenChange: (open: boolean) => void;
  onSelectContainerCode: (code: string) => void;
  onPack: (container: BcContainerDto) => void;
  onUnpack: (container: BcContainerDto, selectedCodes?: string[]) => void;
  onTransfer: (container: BcContainerDto, selectedCodes?: string[]) => void;
  onPrint: (container: BcContainerDto) => void;
}

export function ContainerDetailDrawer({
  open,
  code,
  onOpenChange,
  onSelectContainerCode,
  onPack,
  onUnpack,
  onTransfer,
  onPrint,
}: ContainerDetailDrawerProps) {
  const auth = useAuth();
  const canUpdate = auth.hasPermission(BARCODE_PERMISSIONS.ContainerUpdate);
  const [selectedDirectCodes, setSelectedDirectCodes] = useState<string[]>([]);
  const [prevKey, setPrevKey] = useState(`${open}-${code ?? ''}`);
  const currentKey = `${open}-${code ?? ''}`;

  if (currentKey !== prevKey) {
    setPrevKey(currentKey);
    setSelectedDirectCodes([]);
  }

  const detailQuery = useQuery({
    queryKey: ['container-detail', code],
    enabled: open && Boolean(code),
    staleTime: 0,
    queryFn: () => containerApi.detail(code!),
  });

  const detail = detailQuery.data;
  const container = detail?.container;

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent side="right" className="w-full sm:max-w-2xl overflow-y-auto">
        <SheetHeader>
          <SheetTitle className="flex flex-wrap items-center gap-2">
            <Box className="h-4 w-4 text-primary" />
            <span>容器详情</span>
            {code ? (
              <code className="rounded bg-muted px-2 py-0.5 font-mono text-sm">
                {code}
              </code>
            ) : null}
            {container ? (
              <Badge
                variant={
                  CONTAINER_STATUS_META[container.status]?.variant ?? 'outline'
                }
              >
                {CONTAINER_STATUS_META[container.status]?.label ?? container.status}
              </Badge>
            ) : null}
          </SheetTitle>
          <SheetDescription>
            查看容器基础属性、直接子项、递归展开的全部条码与容器作业日志。
          </SheetDescription>
        </SheetHeader>

        {detailQuery.isLoading ? (
          <div className="flex items-center justify-center py-16 text-sm text-muted-foreground">
            <Loader2 className="mr-2 h-4 w-4 animate-spin text-primary" />
            正在加载容器详情...
          </div>
        ) : detailQuery.isError ? (
          <Alert variant="destructive">
            <AlertCircle className="h-4 w-4" />
            <AlertTitle>加载失败</AlertTitle>
            <AlertDescription>
              {detailQuery.error instanceof Error
                ? detailQuery.error.message
                : '获取容器详情失败'}
            </AlertDescription>
          </Alert>
        ) : detail && container ? (
          <div className="space-y-4">
            <div className="grid grid-cols-2 gap-3 rounded-lg border border-border p-4 text-sm sm:grid-cols-3">
              <div>
                <div className="text-xs text-muted-foreground">容器类型</div>
                <div className="font-medium">
                  {container.containerTypeName || '-'}{' '}
                  {container.kind
                    ? `(${CONTAINER_KIND_LABELS[container.kind] ?? container.kind})`
                    : ''}
                </div>
              </div>
              <div>
                <div className="text-xs text-muted-foreground">容量规则</div>
                <div>
                  {CONTAINER_CAPACITY_MODE_LABELS[container.capacityMode ?? ''] ??
                    container.capacityMode ??
                    '-'}{' '}
                  · {formatQty(container.capacity)}
                </div>
              </div>
              <div>
                <div className="text-xs text-muted-foreground">嵌套允许</div>
                <div>{getContainerAllowNest(container) ? '允许' : '不允许'}</div>
              </div>
              <div>
                <div className="text-xs text-muted-foreground">当前仓位</div>
                <div>
                  {container.warehouseName || '-'} /{' '}
                  {container.locationName || '-'}
                </div>
              </div>
              <div>
                <div className="text-xs text-muted-foreground">上级容器</div>
                <div className="font-mono">
                  {container.parentContainerCode ? (
                    <button
                      type="button"
                      className="text-primary hover:underline cursor-pointer"
                      onClick={() =>
                        onSelectContainerCode(container.parentContainerCode!)
                      }
                    >
                      {container.parentContainerCode}
                    </button>
                  ) : (
                    '无'
                  )}
                </div>
              </div>
              <div>
                <div className="text-xs text-muted-foreground">统计</div>
                <div className="tabular-nums">
                  直接 {container.directItemCount} 件 / 展开{' '}
                  {container.totalBarcodeCount} 码 / 总量{' '}
                  {formatQty(container.totalQty)}
                </div>
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-muted/20 p-2.5">
              <Button
                type="button"
                size="sm"
                disabled={!canUpdate || container.status === 'disabled'}
                onClick={() => onPack(container)}
              >
                <PackagePlus className="h-3.5 w-3.5" />
                装箱
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={!canUpdate || container.directItemCount === 0}
                onClick={() => onUnpack(container, selectedDirectCodes)}
              >
                <PackageMinus className="h-3.5 w-3.5" />
                {selectedDirectCodes.length > 0
                  ? `拆箱选中 (${selectedDirectCodes.length})`
                  : '拆箱'}
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={!canUpdate || container.directItemCount === 0}
                onClick={() => onTransfer(container, selectedDirectCodes)}
              >
                <ArrowRightLeft className="h-3.5 w-3.5" />
                {selectedDirectCodes.length > 0
                  ? `转箱选中 (${selectedDirectCodes.length})`
                  : '转箱'}
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={() => onPrint(container)}
              >
                <Printer className="h-3.5 w-3.5" />
                打印标签
              </Button>
            </div>

            <Tabs defaultValue="direct" className="w-full">
              <TabsList className="w-full grid grid-cols-3">
                <TabsTrigger value="direct">
                  直接子项 ({detail.items.length + detail.childContainers.length})
                </TabsTrigger>
                <TabsTrigger value="expanded">
                  递归展开条码 ({detail.expandedBarcodes.length})
                </TabsTrigger>
                <TabsTrigger value="logs">
                  作业日志 ({detail.logs.length})
                </TabsTrigger>
              </TabsList>

              <TabsContent value="direct" className="space-y-3 pt-2">
                {detail.childContainers.length === 0 && detail.items.length === 0 ? (
                  <div className="rounded-lg border border-dashed border-border py-10 text-center text-sm text-muted-foreground">
                    当前容器为空
                  </div>
                ) : (
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead className="w-10" />
                        <TableHead>类型</TableHead>
                        <TableHead>编码</TableHead>
                        <TableHead>内容摘要</TableHead>
                        <TableHead className="text-right">数量</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.childContainers.map((child) => {
                        const checked = selectedDirectCodes.includes(child.code);
                        return (
                          <TableRow key={`child-${child.id}`}>
                            <TableCell>
                              <Checkbox
                                checked={checked}
                                onCheckedChange={(next) => {
                                  setSelectedDirectCodes((prev) =>
                                    next === true
                                      ? [...prev, child.code]
                                      : prev.filter((c) => c !== child.code),
                                  );
                                }}
                              />
                            </TableCell>
                            <TableCell>
                              <Badge variant="purple">子容器</Badge>
                            </TableCell>
                            <TableCell className="font-mono text-xs">
                              <button
                                type="button"
                                className="text-primary hover:underline cursor-pointer"
                                onClick={() => onSelectContainerCode(child.code)}
                              >
                                {child.code}
                              </button>
                            </TableCell>
                            <TableCell className="text-xs">
                              {child.containerTypeName || '-'} · 含{' '}
                              {child.totalBarcodeCount} 码
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(child.totalQty)}
                            </TableCell>
                          </TableRow>
                        );
                      })}
                      {detail.items.map((item) => {
                        const checked = selectedDirectCodes.includes(item.code);
                        return (
                          <TableRow key={`item-${item.id}`}>
                            <TableCell>
                              <Checkbox
                                checked={checked}
                                onCheckedChange={(next) => {
                                  setSelectedDirectCodes((prev) =>
                                    next === true
                                      ? [...prev, item.code]
                                      : prev.filter((c) => c !== item.code),
                                  );
                                }}
                              />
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
                            <TableCell className="font-mono text-xs">
                              {item.code}
                            </TableCell>
                            <TableCell className="text-xs">
                              {item.materialCode} {item.materialName || '-'}{' '}
                              {item.lotNo ? `· 批号 ${item.lotNo}` : ''}
                            </TableCell>
                            <TableCell className="text-right tabular-nums text-xs">
                              {formatQty(item.qty)} {item.uomName || ''}
                            </TableCell>
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                )}
              </TabsContent>

              <TabsContent value="expanded" className="pt-2">
                {detail.expandedBarcodes.length === 0 ? (
                  <div className="rounded-lg border border-dashed border-border py-10 text-center text-sm text-muted-foreground">
                    暂无展开条码
                  </div>
                ) : (
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>条码号</TableHead>
                        <TableHead>物料</TableHead>
                        <TableHead>批号</TableHead>
                        <TableHead className="text-right">数量</TableHead>
                        <TableHead>状态</TableHead>
                        <TableHead>所在容器</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.expandedBarcodes.map((b) => (
                        <TableRow key={b.id}>
                          <TableCell className="font-mono text-xs">{b.code}</TableCell>
                          <TableCell className="text-xs">
                            {b.materialCode} {b.materialName || '-'}
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {b.lotNo || '-'}
                          </TableCell>
                          <TableCell className="text-right tabular-nums text-xs">
                            {formatQty(b.qty)} {b.uomName || ''}
                          </TableCell>
                          <TableCell>
                            <div className="flex flex-wrap gap-1">
                              <Badge
                                variant={
                                  BARCODE_FLOW_STATUS_META[b.flowStatus]?.variant ??
                                  'outline'
                                }
                              >
                                {BARCODE_FLOW_STATUS_META[b.flowStatus]?.label ??
                                  b.flowStatus}
                              </Badge>
                              <Badge
                                variant={
                                  BARCODE_QUALITY_STATUS_META[b.qualityStatus]
                                    ?.variant ?? 'outline'
                                }
                              >
                                {BARCODE_QUALITY_STATUS_META[b.qualityStatus]?.label ??
                                  b.qualityStatus}
                              </Badge>
                            </div>
                          </TableCell>
                          <TableCell className="font-mono text-xs">
                            {b.containerCode || '-'}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </TabsContent>

              <TabsContent value="logs" className="pt-2">
                {detail.logs.length === 0 ? (
                  <div className="rounded-lg border border-dashed border-border py-10 text-center text-sm text-muted-foreground">
                    暂无容器作业日志
                  </div>
                ) : (
                  <div className="space-y-2">
                    {detail.logs.map((log) => (
                      <div
                        key={log.id}
                        className="rounded-lg border border-border p-3 text-sm space-y-1"
                      >
                        <div className="flex items-center justify-between gap-2">
                          <div className="flex items-center gap-2">
                            <History className="h-3.5 w-3.5 text-primary" />
                            <Badge variant="outline">
                              {CONTAINER_LOG_ACTION_LABELS[log.action] ?? log.action}
                            </Badge>
                            <code className="font-mono text-xs">{log.targetCode}</code>
                            <span className="text-xs text-muted-foreground tabular-nums">
                              数量 {formatQty(log.qty)}
                            </span>
                          </div>
                          <span className="text-xs text-muted-foreground tabular-nums">
                            {formatDateTime(log.occurredAt)}
                          </span>
                        </div>
                        <div className="text-xs text-muted-foreground">
                          操作人：{log.operatorName || log.operatorId}
                          {log.traceId ? ` · TraceId: ${log.traceId}` : ''}
                          {log.remark ? ` · ${log.remark}` : ''}
                        </div>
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
