import { useState, type ComponentProps, type ReactNode } from 'react';
import {
  AlertTriangle,
  CheckCircle2,
  ChevronDown,
  Loader2,
  Printer,
  ShieldCheck,
  Undo2,
  XCircle,
  Zap,
} from 'lucide-react';
import { toast } from 'sonner';
import { Badge } from '@/components/ui/badge';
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
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Label } from '@/components/ui/label';
import { SimpleSelect } from '@/components/ui/select';
import { Textarea } from '@/components/ui/textarea';
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from '@/components/ui/tooltip';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import type { PrintDataRecord, PrintTemplateDto } from '@/features/print/types';
import {
  buildEvalData,
  evaluateCondition,
  type BatchActionResult,
  type CustomAction,
  type DetailTable,
  type PageAction,
  type PageConfig,
  type RuleWarningAckItem,
} from '@/shared/lowcode';
import type { RuntimeRecord } from '../api';
import {
  runtimeStep2Api,
  type RuntimeActionExecuteRequest,
} from './runtimeApi';
import {
  evaluateActionGate,
  hasCustomActionPermission,
  type ActionPromptSpec,
} from './runtimeUtils';
import {
  useRuntimePrintTemplates,
  type ResolvedPrintOption,
} from './useRuntimePrintTemplates';

export interface ActionButtonWithTooltipProps
  extends Omit<ComponentProps<typeof Button>, 'title'> {
  disabledReason?: string;
  tooltipSide?: 'top' | 'bottom' | 'left' | 'right';
}

/** 带禁用原因 Tooltip/title 的通用操作按钮 */
export function ActionButtonWithTooltip({
  disabled,
  disabledReason,
  tooltipSide = 'top',
  children,
  ...buttonProps
}: ActionButtonWithTooltipProps) {
  const btn = (
    <Button
      {...buttonProps}
      disabled={disabled}
      title={disabled && disabledReason ? disabledReason : undefined}
    >
      {children}
    </Button>
  );

  if (disabled && disabledReason) {
    return (
      <Tooltip>
        <TooltipTrigger asChild>
          <span className="inline-flex" title={disabledReason}>
            {btn}
          </span>
        </TooltipTrigger>
        <TooltipContent side={tooltipSide}>{disabledReason}</TooltipContent>
      </Tooltip>
    );
  }

  return btn;
}

export interface ActionInputDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  spec: ActionPromptSpec | null;
  loading?: boolean;
  requireLinePicker?: boolean;
  details?: readonly DetailTable[];
  detailsMap?: Record<string, RuntimeRecord[]>;
  initialDetailCode?: string;
  initialLineId?: string;
  onSubmit: (payload: Partial<RuntimeActionExecuteRequest>) => Promise<void> | void;
}

/** 业务操作必填意见/原因/处理结果/撤销明细行弹窗 */
export function ActionInputDialog({
  open,
  onOpenChange,
  spec,
  loading = false,
  requireLinePicker = false,
  details = [],
  detailsMap = {},
  initialDetailCode,
  initialLineId,
  onSubmit,
}: ActionInputDialogProps) {
  const [textValue, setTextValue] = useState('');
  const [selectedDetailCode, setSelectedDetailCode] = useState(
    initialDetailCode ?? details[0]?.code ?? '',
  );
  const [selectedLineId, setSelectedLineId] = useState(initialLineId ?? '');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  const effectiveDetailCode =
    initialDetailCode ?? (selectedDetailCode || details[0]?.code || '');
  const detailRows = effectiveDetailCode
    ? (detailsMap[effectiveDetailCode] ?? []).filter(
        (r) => r.id !== undefined && r.id !== null && String(r.id) !== '',
      )
    : [];
  const effectiveLineId =
    initialLineId ??
    (selectedLineId ||
      (detailRows[0]?.id !== undefined ? String(detailRows[0].id) : ''));

  const handleConfirm = async () => {
    if (!spec) return;
    const trimmed = textValue.trim();
    if (!trimmed) {
      setErrorMsg(spec.requiredMessage);
      return;
    }
    if (requireLinePicker && (!effectiveDetailCode || !effectiveLineId)) {
      setErrorMsg('请选择要撤销的明细行');
      return;
    }
    setErrorMsg(null);
    const req = spec.buildRequest(trimmed, {
      detailCode: effectiveDetailCode || undefined,
      lineId: effectiveLineId || undefined,
    });
    try {
      await onSubmit(req);
      setTextValue('');
    } catch {
      /* handled by caller toast/error alert */
    }
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!next) {
          setTextValue('');
          setErrorMsg(null);
        }
        onOpenChange(next);
      }}
    >
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>{spec?.title ?? '操作确认'}</DialogTitle>
          <DialogDescription>
            请填写{spec?.fieldLabel ?? '原因'}后确认执行。
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-3 py-1">
          {requireLinePicker && details.length > 0 ? (
            <div className="space-y-2">
              {details.length > 1 ? (
                <div className="space-y-1">
                  <Label className="text-xs">明细表</Label>
                  <SimpleSelect
                    aria-label="选择明细表"
                    value={effectiveDetailCode}
                    onValueChange={(val) => {
                      setSelectedDetailCode(val);
                      setSelectedLineId('');
                    }}
                    options={details.map((d) => ({
                      label: d.title,
                      value: d.code,
                    }))}
                  />
                </div>
              ) : null}
              <div className="space-y-1">
                <Label className="text-xs">
                  目标明细行 <span className="text-destructive">*</span>
                </Label>
                <SimpleSelect
                  aria-label="选择明细行"
                  placeholder="请选择明细行"
                  value={effectiveLineId}
                  onValueChange={setSelectedLineId}
                  options={detailRows.map((r, idx) => ({
                    label: `第 ${idx + 1} 行 (#${String(r.id)})`,
                    value: String(r.id),
                  }))}
                />
              </div>
            </div>
          ) : null}

          <div className="space-y-1.5">
            <Label htmlFor="action-input-textarea" className="text-xs">
              {spec?.fieldLabel ?? '说明'}{' '}
              <span className="text-destructive">*</span>
            </Label>
            <Textarea
              id="action-input-textarea"
              aria-label={spec?.fieldLabel ?? '操作说明'}
              rows={3}
              placeholder={spec?.placeholder ?? '请输入...'}
              value={textValue}
              onChange={(e) => {
                setTextValue(e.target.value);
                if (errorMsg) setErrorMsg(null);
              }}
            />
            {errorMsg ? (
              <p role="alert" className="text-xs text-destructive">
                {errorMsg}
              </p>
            ) : null}
          </div>
        </div>

        <DialogFooter>
          <Button
            type="button"
            variant="outline"
            disabled={loading}
            onClick={() => onOpenChange(false)}
          >
            取消
          </Button>
          <Button
            type="button"
            disabled={loading}
            onClick={() => void handleConfirm()}
          >
            {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            确认提交
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export interface WarningAckDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  warnings: readonly RuleWarningAckItem[];
  loading?: boolean;
  onConfirm: () => Promise<void> | void;
}

/** 提示级（warn）规则二次确认对话框 */
export function WarningAckDialog({
  open,
  onOpenChange,
  warnings,
  loading = false,
  onConfirm,
}: WarningAckDialogProps) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent role="alertdialog" className="max-w-md">
        <DialogHeader>
          <DialogTitle className="inline-flex items-center gap-2 text-amber-700">
            <AlertTriangle className="h-4 w-4" />
            存在以下风险提示，是否继续提交？
          </DialogTitle>
          <DialogDescription>
            系统检测到以下提示级校验规则，确认继续后将记录放行确认并重新提交：
          </DialogDescription>
        </DialogHeader>

        <ul className="list-disc space-y-1 rounded-md border border-amber-200 bg-amber-50/60 py-2 pr-3 pl-6 text-xs text-amber-900">
          {warnings.map((w, idx) => (
            <li key={`${w.ruleId}-${idx}`}>
              <span>{w.message}</span>
              {w.detailCode && w.rowIndex !== undefined && w.rowIndex !== null ? (
                <span className="ml-1 text-muted-foreground">
                  ({w.detailCode} 第 {w.rowIndex + 1} 行
                  {w.field ? ` · ${w.field}` : ''})
                </span>
              ) : w.field ? (
                <span className="ml-1 text-muted-foreground">({w.field})</span>
              ) : null}
            </li>
          ))}
        </ul>

        <DialogFooter>
          <Button
            type="button"
            variant="outline"
            disabled={loading}
            onClick={() => onOpenChange(false)}
          >
            返回修改
          </Button>
          <Button
            type="button"
            disabled={loading}
            onClick={() => void onConfirm()}
          >
            {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            确认继续
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export interface BatchActionResultDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  actionLabel?: string;
  result: BatchActionResult | null;
}

/** 批量操作逐单执行结果摘要弹窗（展示成功 N 条 / 失败 M 条及逐条失败原因） */
export function BatchActionResultDialog({
  open,
  onOpenChange,
  actionLabel = '批量操作',
  result,
}: BatchActionResultDialogProps) {
  const succeeded = result?.succeeded ?? [];
  const failed = result?.failed ?? [];

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>{actionLabel}执行结果</DialogTitle>
          <DialogDescription>
            成功 {succeeded.length} 条 / 失败 {failed.length} 条
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-3 py-1 text-xs">
          <div className="flex flex-wrap items-center gap-2">
            <Badge variant="success" className="gap-1">
              <CheckCircle2 className="h-3 w-3" />
              成功 {succeeded.length} 条
            </Badge>
            <Badge variant={failed.length > 0 ? 'destructive' : 'secondary'} className="gap-1">
              <XCircle className="h-3 w-3" />
              失败 {failed.length} 条
            </Badge>
          </div>

          {failed.length > 0 ? (
            <div className="max-h-56 space-y-1.5 overflow-y-auto rounded-lg border border-destructive/30 bg-destructive/5 p-2.5">
              <div className="font-medium text-destructive">失败明细：</div>
              <ul className="space-y-1">
                {failed.map((item) => (
                  <li
                    key={item.id}
                    className="flex items-start justify-between gap-2 rounded bg-background/80 px-2 py-1"
                  >
                    <span className="shrink-0 font-mono font-medium text-foreground">
                      {item.docNo || `#${item.id}`}
                    </span>
                    <span className="text-right text-destructive">
                      {item.reason}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}

          {succeeded.length > 0 ? (
            <div className="max-h-32 overflow-y-auto rounded-lg border border-border bg-muted/20 p-2.5 text-muted-foreground">
              <span>成功单据：</span>
              <span className="font-mono text-foreground">
                {succeeded.map((s) => s.docNo || `#${s.id}`).join('、')}
              </span>
            </div>
          ) : null}
        </div>

        <DialogFooter>
          <Button type="button" onClick={() => onOpenChange(false)}>
            知道了
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export interface PrintDropdownButtonProps {
  code: string;
  pageName: string;
  pageId?: string;
  config: PageConfig;
  selectedIds: string[];
  size?: 'sm' | 'default';
  disabled?: boolean;
  disabledReason?: string;
  onExternalPrint?: (context: { code: string; ids: string[] }) => void;
}

/** 打印下拉按钮：展示绑定模板（含默认标记），调用 POST /lc/{code}/print-data 并打开预览弹窗 */
export function PrintDropdownButton({
  code,
  pageName,
  pageId,
  config,
  selectedIds,
  size = 'default',
  disabled = false,
  disabledReason,
  onExternalPrint,
}: PrintDropdownButtonProps) {
  const { options } = useRuntimePrintTemplates(pageId, config, true);
  const [printingLoading, setPrintingLoading] = useState(false);
  const [previewOpen, setPreviewOpen] = useState(false);
  const [activeTemplate, setActiveTemplate] =
    useState<PrintTemplateDto | null>(null);
  const [printRecords, setPrintRecords] = useState<PrintDataRecord[]>([]);

  const handlePrintWithOption = async (opt: ResolvedPrintOption) => {
    if (onExternalPrint) {
      onExternalPrint({ code, ids: selectedIds });
      return;
    }
    if (selectedIds.length === 0) {
      toast.warning('请先选择至少一条要打印的记录');
      return;
    }

    setPrintingLoading(true);
    try {
      const tpl =
        opt.template ??
        (await printTemplatesApi.getByCode(opt.templateCode));
      const data = await runtimeStep2Api.getPrintData(code, selectedIds);
      setActiveTemplate(tpl);
      setPrintRecords(data);
      setPreviewOpen(true);
    } catch {
      // 拦截器已提示错误
    } finally {
      setPrintingLoading(false);
    }
  };

  const triggerBtn = (
    <Button
      type="button"
      variant="outline"
      size={size}
      disabled={disabled || printingLoading}
      title={disabled && disabledReason ? disabledReason : undefined}
      onClick={(e) => {
        if (onExternalPrint) {
          e.preventDefault();
          onExternalPrint({ code, ids: selectedIds });
        }
      }}
    >
      {printingLoading ? (
        <Loader2 className="h-4 w-4 animate-spin" />
      ) : (
        <Printer className="h-4 w-4" />
      )}
      打印
      {selectedIds.length > 0 ? ` (${selectedIds.length})` : ''}
      <ChevronDown className="h-3.5 w-3.5 opacity-70" />
    </Button>
  );

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          {disabled && disabledReason ? (
            <Tooltip>
              <TooltipTrigger asChild>
                <span className="inline-flex" title={disabledReason}>
                  {triggerBtn}
                </span>
              </TooltipTrigger>
              <TooltipContent>{disabledReason}</TooltipContent>
            </Tooltip>
          ) : (
            triggerBtn
          )}
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-56">
          <DropdownMenuLabel>选择打印模板</DropdownMenuLabel>
          <DropdownMenuSeparator />
          {options.length === 0 ? (
            <div className="px-2.5 py-2 text-xs text-muted-foreground">
              页面「{pageName}」暂未绑定打印模板
            </div>
          ) : (
            options.map((opt) => (
              <DropdownMenuItem
                key={opt.templateCode}
                onSelect={() => void handlePrintWithOption(opt)}
                className="flex items-center justify-between gap-2"
              >
                <span className="truncate">{opt.label}</span>
                {opt.isDefault ? (
                  <Badge variant="info" className="px-1.5 py-0 text-[10px]">
                    默认
                  </Badge>
                ) : null}
              </DropdownMenuItem>
            ))
          )}
        </DropdownMenuContent>
      </DropdownMenu>

      <PrintPreviewModal
        open={previewOpen}
        template={activeTemplate}
        data={printRecords}
        onClose={() => {
          setPreviewOpen(false);
          setActiveTemplate(null);
          setPrintRecords([]);
        }}
      />
    </>
  );
}

export interface AuditStatusDropdownButtonProps {
  selectedRecords: RuntimeRecord[];
  canConfirm: boolean;
  canAudit: boolean;
  canUnaudit?: boolean;
  canUnconfirm?: boolean;
  loading?: boolean;
  size?: 'sm' | 'default';
  disabledReason?: string;
  onChangeStatus: (ids: string[], to: number) => Promise<void>;
}

/** 确认 / 审核状态流转下拉菜单（0=待确认, 1=已确认, 2=已审核，支持挂起拦截与提示） */
export function AuditStatusDropdownButton({
  selectedRecords,
  canConfirm,
  canAudit,
  canUnaudit = false,
  canUnconfirm,
  loading = false,
  size = 'default',
  disabledReason,
  onChangeStatus,
}: AuditStatusDropdownButtonProps) {
  const showConfirm = canConfirm;
  const showUnconfirm = canUnconfirm ?? canUnaudit;
  const showAudit = canAudit;
  const showUnaudit = canUnaudit;

  if (!showConfirm && !showUnconfirm && !showAudit && !showUnaudit) {
    return null;
  }

  const ids = selectedRecords
    .map((r) => (r.id !== undefined && r.id !== null ? String(r.id) : ''))
    .filter(Boolean);
  const statuses = selectedRecords.map((r) =>
    Number(r.docStatus ?? r.doc_status ?? 0),
  );
  const hasSelection = ids.length > 0;
  const hasHeld = selectedRecords.some((r) => Boolean(r.isHeld));
  const holdReason = hasHeld
    ? (() => {
        const heldRec = selectedRecords.find((r) => Boolean(r.isHeld));
        return typeof heldRec?.holdReason === 'string' &&
          heldRec.holdReason.trim()
          ? `单据已挂起：${heldRec.holdReason.trim()}`
          : '单据已挂起';
      })()
    : undefined;
  const effectiveDisabledReason = disabledReason ?? holdReason;

  const allPending = hasSelection && !hasHeld && statuses.every((s) => s === 0);
  const allConfirmed =
    hasSelection && !hasHeld && statuses.every((s) => s === 1);
  const allAudited = hasSelection && !hasHeld && statuses.every((s) => s === 2);
  const isButtonDisabled = !hasSelection || loading || Boolean(effectiveDisabledReason);

  const triggerBtn = (
    <Button
      type="button"
      variant="outline"
      size={size}
      disabled={isButtonDisabled}
      title={isButtonDisabled && effectiveDisabledReason ? effectiveDisabledReason : undefined}
    >
      {loading ? (
        <Loader2 className="h-4 w-4 animate-spin" />
      ) : (
        <ShieldCheck className="h-4 w-4" />
      )}
      确认/审核
      <ChevronDown className="h-3.5 w-3.5 opacity-70" />
    </Button>
  );

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        {isButtonDisabled && effectiveDisabledReason ? (
          <Tooltip>
            <TooltipTrigger asChild>
              <span className="inline-flex" title={effectiveDisabledReason}>
                {triggerBtn}
              </span>
            </TooltipTrigger>
            <TooltipContent>{effectiveDisabledReason}</TooltipContent>
          </Tooltip>
        ) : (
          triggerBtn
        )}
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-44">
        <DropdownMenuLabel>单据状态流转</DropdownMenuLabel>
        <DropdownMenuSeparator />
        {showConfirm ? (
          <DropdownMenuItem
            disabled={!allPending || loading}
            onSelect={() => void onChangeStatus(ids, 1)}
          >
            <CheckCircle2 className="h-3.5 w-3.5 text-sky-600" />
            确认
          </DropdownMenuItem>
        ) : null}
        {showUnconfirm ? (
          <DropdownMenuItem
            disabled={!allConfirmed || loading}
            onSelect={() => void onChangeStatus(ids, 0)}
          >
            <Undo2 className="h-3.5 w-3.5 text-amber-600" />
            取消确认
          </DropdownMenuItem>
        ) : null}
        {showAudit ? (
          <DropdownMenuItem
            disabled={!allConfirmed || loading}
            onSelect={() => void onChangeStatus(ids, 2)}
          >
            <ShieldCheck className="h-3.5 w-3.5 text-emerald-600" />
            审核
          </DropdownMenuItem>
        ) : null}
        {showUnaudit ? (
          <DropdownMenuItem
            disabled={!allAudited || loading}
            onSelect={() => void onChangeStatus(ids, 1)}
          >
            <Undo2 className="h-3.5 w-3.5 text-amber-600" />
            反审核
          </DropdownMenuItem>
        ) : null}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

export interface CustomActionsDropdownButtonProps {
  actions: Array<PageAction | CustomAction>;
  selectedRecords: RuntimeRecord[];
  canPerm: (perm: string) => boolean;
  code: string;
  loading?: boolean;
  size?: 'sm' | 'default';
  config?: PageConfig;
  onExecute: (action: PageAction | CustomAction, ids: string[]) => Promise<unknown>;
}

function isPageActionItem(act: PageAction | CustomAction): act is PageAction {
  return 'scope' in act && 'handler' in act && typeof act.handler === 'string';
}

/** 业务操作下拉菜单：兼容 PageAction[] 三道判断与旧版 CustomAction[] */
export function CustomActionsDropdownButton({
  actions,
  selectedRecords,
  canPerm,
  code,
  loading = false,
  size = 'default',
  config,
  onExecute,
}: CustomActionsDropdownButtonProps) {
  const [pendingAction, setPendingAction] = useState<
    PageAction | CustomAction | null
  >(null);

  const evaluatedItems = actions
    .map((action) => {
      if (isPageActionItem(action)) {
        const gate = evaluateActionGate(
          code,
          action,
          canPerm,
          selectedRecords,
          config,
        );
        return { action, gate };
      }
      if (!hasCustomActionPermission(code, action, canPerm)) {
        return { action, gate: { visible: false, enabled: false } };
      }
      const vis = !action.visibleWhen
        ? true
        : selectedRecords.length === 0
          ? evaluateCondition(action.visibleWhen, buildEvalData({}))
          : selectedRecords.every((r) =>
              evaluateCondition(action.visibleWhen, buildEvalData(r)),
            );
      return {
        action,
        gate: { visible: vis, enabled: vis, disabledReason: undefined as string | undefined },
      };
    })
    .filter((item) => item.gate.visible);

  if (evaluatedItems.length === 0) {
    return null;
  }

  const selectedIds = selectedRecords
    .map((r) => (r.id !== undefined && r.id !== null ? String(r.id) : ''))
    .filter(Boolean);

  const triggerAction = (action: PageAction | CustomAction) => {
    if (!isPageActionItem(action) && action.multiple === false && selectedIds.length > 1) {
      toast.warning(`操作「${action.label}」仅支持单条记录执行`);
      return;
    }
    if (action.confirmText && action.confirmText.trim()) {
      setPendingAction(action);
      return;
    }
    void onExecute(action, selectedIds);
  };

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button
            type="button"
            variant="outline"
            size={size}
            disabled={loading}
          >
            {loading ? (
              <Loader2 className="h-4 w-4 animate-spin" />
            ) : (
              <Zap className="h-4 w-4" />
            )}
            业务操作
            <ChevronDown className="h-3.5 w-3.5 opacity-70" />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-52">
          <DropdownMenuLabel>业务操作</DropdownMenuLabel>
          <DropdownMenuSeparator />
          {evaluatedItems.map(({ action, gate }) => {
            const singleOnlyBlocked =
              !isPageActionItem(action) &&
              action.multiple === false &&
              selectedIds.length > 1;
            const batchRequiresSelection =
              isPageActionItem(action) &&
              action.scope === 'batch' &&
              selectedIds.length === 0;
            const disabled =
              !gate.enabled ||
              singleOnlyBlocked ||
              batchRequiresSelection ||
              loading;
            const reason =
              gate.disabledReason ??
              (batchRequiresSelection ? '请先勾选单据记录' : undefined);
            return (
              <DropdownMenuItem
                key={action.code}
                disabled={disabled}
                title={reason}
                onSelect={() => triggerAction(action)}
              >
                <span className="truncate">{action.label}</span>
                {reason && !gate.enabled ? (
                  <span className="ml-auto max-w-24 truncate text-[10px] text-muted-foreground">
                    {reason}
                  </span>
                ) : !isPageActionItem(action) && action.multiple === false ? (
                  <span className="ml-auto text-[10px] text-muted-foreground">
                    单条
                  </span>
                ) : null}
              </DropdownMenuItem>
            );
          })}
        </DropdownMenuContent>
      </DropdownMenu>

      <ConfirmDialog
        open={Boolean(pendingAction)}
        onOpenChange={(open) => {
          if (!open) setPendingAction(null);
        }}
        title={pendingAction?.label ?? '确认执行操作'}
        description={pendingAction?.confirmText ?? '确认执行该业务操作吗？'}
        confirmText="确认执行"
        cancelText="取消"
        loading={loading}
        onConfirm={async () => {
          if (!pendingAction) return;
          const act = pendingAction;
          setPendingAction(null);
          await onExecute(act, selectedIds);
        }}
      />
    </>
  );
}

export interface OverrideReasonDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  message?: string;
  loading?: boolean;
  onSubmit: (overrideReason: string) => Promise<void> | void;
}

/** 超额放行原因填写弹窗（持有 lc:{page}:action:override 权限时在超额 422 后提交放行） */
export function OverrideReasonDialog({
  open,
  onOpenChange,
  message,
  loading = false,
  onSubmit,
}: OverrideReasonDialogProps) {
  const [reason, setReason] = useState('');
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  const handleConfirm = async () => {
    const trimmed = reason.trim();
    if (!trimmed) {
      setErrorMsg('请填写超额放行原因');
      return;
    }
    setErrorMsg(null);
    await onSubmit(trimmed);
    setReason('');
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!next) {
          setReason('');
          setErrorMsg(null);
        }
        onOpenChange(next);
      }}
    >
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle className="inline-flex items-center gap-2 text-amber-700">
            <AlertTriangle className="h-4 w-4" />
            超额放行确认
          </DialogTitle>
          <DialogDescription>
            {message || '当前数量超出来源可用上限，请填写超额放行原因后继续提交。'}
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-1.5 py-1">
          <Label htmlFor="override-reason-textarea" className="text-xs">
            超额原因 <span className="text-destructive">*</span>
          </Label>
          <Textarea
            id="override-reason-textarea"
            aria-label="超额原因"
            rows={3}
            placeholder="请输入超额放行原因..."
            value={reason}
            onChange={(e) => {
              setReason(e.target.value);
              if (errorMsg) setErrorMsg(null);
            }}
          />
          {errorMsg ? (
            <p role="alert" className="text-xs text-destructive">
              {errorMsg}
            </p>
          ) : null}
        </div>

        <DialogFooter>
          <Button
            type="button"
            variant="outline"
            disabled={loading}
            onClick={() => onOpenChange(false)}
          >
            取消
          </Button>
          <Button
            type="button"
            disabled={loading}
            onClick={() => void handleConfirm()}
          >
            {loading ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            确认放行
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

export type { ReactNode };
