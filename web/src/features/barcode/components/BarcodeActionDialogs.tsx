import { useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { AlertCircle, Loader2, Printer } from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription } from '@/components/ui/alert';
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
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Textarea } from '@/components/ui/textarea';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import type { PrintTemplateDto } from '@/features/print/types';
import { serialRulesApi } from '@/features/system/serials/api';
import { barcodeApi } from '../api';
import type { BarcodeOperationResultDto, BcBarcodeDto } from '../types';
import {
  DEFAULT_LABEL_TEMPLATES,
  buildBarcodeLabelPrintData,
  createIdempotencyKey,
  formatQty,
  parseCodeLines,
} from '../utils';

interface CommonActionProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onSuccess: (result: BarcodeOperationResultDto) => void;
}

export interface BarcodeReprintDialogProps extends CommonActionProps {
  barcode: BcBarcodeDto | null;
}

export function BarcodeReprintDialog({
  open,
  onOpenChange,
  barcode,
  onSuccess,
}: BarcodeReprintDialogProps) {
  const defaultTemplateCode =
    barcode?.kind === 'unit'
      ? DEFAULT_LABEL_TEMPLATES.unit
      : barcode?.kind === 'container'
        ? DEFAULT_LABEL_TEMPLATES.container
        : DEFAULT_LABEL_TEMPLATES.lot;

  const [templateCode, setTemplateCode] = useState<string>(defaultTemplateCode);
  const [copies, setCopies] = useState('1');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [previewOpen, setPreviewOpen] = useState(false);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setTemplateCode(defaultTemplateCode);
      setCopies('1');
      setRemark('');
      setErrorMsg(null);
      setPreviewOpen(false);
    }
  }

  const templatesQuery = useQuery({
    queryKey: ['barcode-label-templates'],
    enabled: open,
    queryFn: () => printTemplatesApi.page({ page: 1, pageSize: 100, status: 1 }),
  });

  const labelTemplates = useMemo<PrintTemplateDto[]>(() => {
    const items = templatesQuery.data?.items ?? [];
    return items.filter(
      (t) =>
        t.templateType !== 'Document' ||
        t.code.startsWith('bc_'),
    );
  }, [templatesQuery.data]);

  const selectedTemplate = useMemo(
    () => labelTemplates.find((t) => t.code === templateCode) ?? null,
    [labelTemplates, templateCode],
  );

  const reprintMutation = useMutation({
    mutationFn: async (opts: { includeTemplateInApi: boolean }) => {
      if (!barcode) {
        throw new Error('未选择条码');
      }
      const parsedCopies = Math.max(1, Math.trunc(Number(copies) || 1));
      return barcodeApi.reprint(barcode.code, {
        ...(opts.includeTemplateInApi && templateCode
          ? { templateCode }
          : {}),
        copies: parsedCopies,
        terminal: 'Browser',
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('reprint'),
      });
    },
    onSuccess: (res) => {
      toast.success(`条码 ${res.barcode.code} 补打已留痕`);
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '补打失败');
    },
  });

  const handleOpenPreview = () => {
    if (!selectedTemplate) {
      setErrorMsg('请选择可用的标签打印模板');
      return;
    }
    setErrorMsg(null);
    setPreviewOpen(true);
  };

  return (
    <>
      <Dialog open={open} onOpenChange={onOpenChange}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>条码补打</DialogTitle>
            <DialogDescription>
              条码号与状态保持不变，仅增加打印次数并记录补打履历。
            </DialogDescription>
          </DialogHeader>

          {barcode ? (
            <div className="space-y-4">
              <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm">
                当前条码：<code className="font-mono font-semibold">{barcode.code}</code>
              </div>

              {errorMsg ? (
                <Alert variant="destructive">
                  <AlertCircle className="h-4 w-4" />
                  <AlertDescription>{errorMsg}</AlertDescription>
                </Alert>
              ) : null}

              <div className="space-y-1.5">
                <Label htmlFor="reprint-template">标签模板</Label>
                <SimpleSelect
                  id="reprint-template"
                  value={templateCode}
                  onValueChange={setTemplateCode}
                  placeholder="选择标签模板"
                  options={labelTemplates.map((t) => ({
                    value: t.code,
                    label: `${t.name} (${t.code})`,
                  }))}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="reprint-copies">补打份数</Label>
                <Input
                  id="reprint-copies"
                  type="number"
                  min={1}
                  max={100}
                  value={copies}
                  onChange={(e) => setCopies(e.target.value)}
                />
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="reprint-remark">补打原因 / 备注</Label>
                <Input
                  id="reprint-remark"
                  placeholder="例如：标签破损补打"
                  value={remark}
                  onChange={(e) => setRemark(e.target.value)}
                />
              </div>
            </div>
          ) : null}

          <DialogFooter className="gap-2 sm:justify-end">
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              取消
            </Button>
            <Button
              type="button"
              variant="outline"
              disabled={reprintMutation.isPending || !barcode}
              onClick={() => reprintMutation.mutate({ includeTemplateInApi: true })}
            >
              {reprintMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              直接补打留痕
            </Button>
            <Button
              type="button"
              disabled={reprintMutation.isPending || !barcode || !selectedTemplate}
              onClick={handleOpenPreview}
            >
              <Printer className="h-4 w-4" />
              预览并补打
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {barcode ? (
        <PrintPreviewModal
          open={previewOpen}
          title={`条码补打预览 - ${barcode.code}`}
          template={selectedTemplate}
          data={buildBarcodeLabelPrintData([barcode])}
          bizType="bc_barcode"
          bizIds={[barcode.code]}
          copies={Math.max(1, Math.trunc(Number(copies) || 1))}
          isReprint
          onPrinted={() => {
            setPreviewOpen(false);
            reprintMutation.mutate({ includeTemplateInApi: false });
          }}
          onClose={() => setPreviewOpen(false)}
        />
      ) : null}
    </>
  );
}

export interface BarcodeVoidDialogProps extends CommonActionProps {
  barcode: BcBarcodeDto | null;
}

export function BarcodeVoidDialog({
  open,
  onOpenChange,
  barcode,
  onSuccess,
}: BarcodeVoidDialogProps) {
  const [reason, setReason] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setReason('');
      setErrorMsg(null);
    }
  }

  const mutation = useMutation({
    mutationFn: async () => {
      if (!barcode) {
        throw new Error('未选择条码');
      }
      return barcodeApi.void(barcode.code, {
        reason: reason.trim() || undefined,
        idempotencyKey: createIdempotencyKey('void'),
      });
    },
    onSuccess: (res) => {
      toast.success(`条码 ${res.barcode.code} 已作废`);
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '作废失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    mutation.mutate();
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>确认作废条码</DialogTitle>
          <DialogDescription>
            作废操作不可逆，仅“创建”或“已出库”状态的正常条码允许作废。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {barcode ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm">
              条码号：<code className="font-mono font-semibold">{barcode.code}</code>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="void-reason">作废原因</Label>
            <Input
              id="void-reason"
              placeholder="输入作废原因（选填）"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          </div>

          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
              取消
            </Button>
            <Button type="submit" variant="destructive" disabled={mutation.isPending}>
              {mutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : null}
              确认作废
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface BarcodeSplitDialogProps extends CommonActionProps {
  barcode: BcBarcodeDto | null;
}

export function BarcodeSplitDialog({
  open,
  onOpenChange,
  barcode,
  onSuccess,
}: BarcodeSplitDialogProps) {
  const [splitQty, setSplitQty] = useState('');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setSplitQty('');
      setRemark('');
      setErrorMsg(null);
    }
  }

  const mutation = useMutation({
    mutationFn: async (parsedQty: number) => {
      if (!barcode) {
        throw new Error('未选择条码');
      }
      return barcodeApi.split(barcode.code, {
        splitQty: parsedQty,
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('split'),
      });
    },
    onSuccess: (res) => {
      toast.success(`拆分成功，已生成新批号码 ${res.barcode.code}`);
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '拆分失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!barcode) {
      return;
    }
    const parsed = Number(splitQty);
    if (!Number.isFinite(parsed) || parsed <= 0 || parsed >= barcode.qty) {
      setErrorMsg(`拆分数量必须大于 0 且小于原条码数量 (${formatQty(barcode.qty)})`);
      return;
    }
    setErrorMsg(null);
    mutation.mutate(parsed);
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>条码拆分</DialogTitle>
          <DialogDescription>
            从当前批号码拆出指定数量生成新批号码，新条码默认不放入任何容器。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {barcode ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm space-y-1">
              <div>
                原条码：<code className="font-mono font-semibold">{barcode.code}</code>
              </div>
              <div className="text-xs text-muted-foreground tabular-nums">
                当前数量：{formatQty(barcode.qty)} {barcode.uomName || barcode.uomCode || ''}
              </div>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="split-qty">拆出数量</Label>
            <Input
              id="split-qty"
              type="number"
              step="any"
              placeholder="输入要拆出的数量"
              value={splitQty}
              onChange={(e) => setSplitQty(e.target.value)}
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="split-remark">备注</Label>
            <Input
              id="split-remark"
              placeholder="选填拆分说明"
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
              确认拆分
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface BarcodeMergeDialogProps extends CommonActionProps {
  initialCodes: string[];
}

export function BarcodeMergeDialog({
  open,
  onOpenChange,
  initialCodes,
  onSuccess,
}: BarcodeMergeDialogProps) {
  const [codesText, setCodesText] = useState('');
  const [remark, setRemark] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setCodesText(initialCodes.join('\n'));
      setRemark('');
      setErrorMsg(null);
    }
  }

  const parsedCodes = useMemo(() => parseCodeLines(codesText), [codesText]);

  const mutation = useMutation({
    mutationFn: async (codes: string[]) => {
      return barcodeApi.merge(codes[0], {
        codes,
        remark: remark.trim() || undefined,
        idempotencyKey: createIdempotencyKey('merge'),
      });
    },
    onSuccess: (res) => {
      toast.success(`合并成功，新批号码：${res.barcode.code}`);
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '合并失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (parsedCodes.length < 2) {
      setErrorMsg('合并至少需要 2 个不同的批号码');
      return;
    }
    setErrorMsg(null);
    mutation.mutate(parsedCodes);
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>条码合并</DialogTitle>
          <DialogDescription>
            将同一物料、批号、仓位、流转/质量状态、单位及容器归属的多个批号码合并为一个新条码，原条码自动作废。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <div className="flex items-center justify-between">
              <Label htmlFor="merge-codes">待合并条码清单（每行或逗号分隔）</Label>
              <Badge variant="secondary">已输入 {parsedCodes.length} 个</Badge>
            </div>
            <Textarea
              id="merge-codes"
              rows={5}
              className="font-mono text-xs"
              placeholder="每行输入一个批号码，至少 2 个"
              value={codesText}
              onChange={(e) => setCodesText(e.target.value)}
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="merge-remark">备注</Label>
            <Input
              id="merge-remark"
              placeholder="选填合并原因"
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
              确认合并
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

export interface BarcodeReplaceDialogProps extends CommonActionProps {
  barcode: BcBarcodeDto | null;
}

export function BarcodeReplaceDialog({
  open,
  onOpenChange,
  barcode,
  onSuccess,
}: BarcodeReplaceDialogProps) {
  const [reason, setReason] = useState('');
  const [targetRuleCode, setTargetRuleCode] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [prevOpen, setPrevOpen] = useState(open);

  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setReason('');
      setTargetRuleCode('');
      setErrorMsg(null);
    }
  }

  const rulesQuery = useQuery({
    queryKey: ['barcode-serial-rules'],
    enabled: open,
    queryFn: () => serialRulesApi.page({ page: 1, pageSize: 100 }),
  });

  const mutation = useMutation({
    mutationFn: async () => {
      if (!barcode) {
        throw new Error('未选择条码');
      }
      return barcodeApi.replace(barcode.code, {
        reason: reason.trim() || undefined,
        targetRuleCode: targetRuleCode.trim() || undefined,
        idempotencyKey: createIdempotencyKey('replace'),
      });
    },
    onSuccess: (res) => {
      toast.success(`换码成功，新条码：${res.barcode.code}`);
      onSuccess(res);
      onOpenChange(false);
    },
    onError: (err) => {
      setErrorMsg(err instanceof Error ? err.message : '换码失败');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!reason.trim()) {
      setErrorMsg('请填写换码原因');
      return;
    }
    setErrorMsg(null);
    mutation.mutate();
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>条码换码</DialogTitle>
          <DialogDescription>
            生成新条码继承原条码全部属性、仓位、容器归属与库存归属，旧条码作废并记录换码溯源关系。
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          {barcode ? (
            <div className="rounded-md border border-border bg-muted/30 px-3 py-2 text-sm">
              旧条码：<code className="font-mono font-semibold">{barcode.code}</code>
            </div>
          ) : null}

          {errorMsg ? (
            <Alert variant="destructive">
              <AlertCircle className="h-4 w-4" />
              <AlertDescription>{errorMsg}</AlertDescription>
            </Alert>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="replace-reason">换码原因 *</Label>
            <Input
              id="replace-reason"
              placeholder="例如：原标签严重破损无法识别"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="replace-rule">目标编号规则（选填）</Label>
            <SimpleSelect
              id="replace-rule"
              allowClear
              clearLabel="按条码类型默认规则"
              value={targetRuleCode}
              onValueChange={setTargetRuleCode}
              placeholder="按条码类型默认规则"
              options={(rulesQuery.data?.items ?? []).map((r) => ({
                value: r.code,
                label: `${r.name} (${r.code})`,
              }))}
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
              确认换码
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
