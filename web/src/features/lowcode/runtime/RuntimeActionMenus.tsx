import { useState } from 'react';
import {
  CheckCircle2,
  ChevronDown,
  Loader2,
  Printer,
  ShieldCheck,
  Undo2,
  Zap,
} from 'lucide-react';
import { toast } from 'sonner';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { printTemplatesApi } from '@/features/print/api';
import { PrintPreviewModal } from '@/features/print/preview/PrintPreviewModal';
import type { PrintDataRecord, PrintTemplateDto } from '@/features/print/types';
import {
  buildEvalData,
  evaluateCondition,
  type CustomAction,
  type PageConfig,
} from '@/shared/lowcode';
import type { RuntimeRecord } from '../api';
import { runtimeStep2Api } from './runtimeApi';
import { hasCustomActionPermission } from './runtimeUtils';
import {
  useRuntimePrintTemplates,
  type ResolvedPrintOption,
} from './useRuntimePrintTemplates';

export interface PrintDropdownButtonProps {
  code: string;
  pageName: string;
  pageId?: string;
  config: PageConfig;
  selectedIds: string[];
  size?: 'sm' | 'default';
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

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button
            type="button"
            variant="outline"
            size={size}
            disabled={printingLoading}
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
  onChangeStatus: (ids: string[], to: number) => Promise<void>;
}

/** 确认 / 审核状态流转下拉菜单（0=待确认, 1=已确认, 2=已审核） */
export function AuditStatusDropdownButton({
  selectedRecords,
  canConfirm,
  canAudit,
  canUnaudit = false,
  canUnconfirm,
  loading = false,
  size = 'default',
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
  const statuses = selectedRecords.map((r) => Number(r.docStatus ?? 0));
  const hasSelection = ids.length > 0;
  const allPending = hasSelection && statuses.every((s) => s === 0);
  const allConfirmed = hasSelection && statuses.every((s) => s === 1);
  const allAudited = hasSelection && statuses.every((s) => s === 2);

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button
          type="button"
          variant="outline"
          size={size}
          disabled={!hasSelection || loading}
        >
          {loading ? (
            <Loader2 className="h-4 w-4 animate-spin" />
          ) : (
            <ShieldCheck className="h-4 w-4" />
          )}
          确认/审核
          <ChevronDown className="h-3.5 w-3.5 opacity-70" />
        </Button>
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
  actions: CustomAction[];
  selectedRecords: RuntimeRecord[];
  canPerm: (perm: string) => boolean;
  code: string;
  loading?: boolean;
  size?: 'sm' | 'default';
  onExecute: (action: CustomAction, ids: string[]) => Promise<unknown>;
}

/** 自定义业务操作下拉菜单：校验权限、visibleWhen 条件、multiple 限制与 confirmText 确认 */
export function CustomActionsDropdownButton({
  actions,
  selectedRecords,
  canPerm,
  code,
  loading = false,
  size = 'default',
  onExecute,
}: CustomActionsDropdownButtonProps) {
  const [pendingAction, setPendingAction] = useState<CustomAction | null>(null);

  const visibleActions = actions.filter((action) => {
    if (!hasCustomActionPermission(code, action, canPerm)) {
      return false;
    }
    if (!action.visibleWhen) {
      return true;
    }
    if (selectedRecords.length === 0) {
      return evaluateCondition(action.visibleWhen, buildEvalData({}));
    }
    return selectedRecords.every((record) =>
      evaluateCondition(action.visibleWhen, buildEvalData(record)),
    );
  });

  if (visibleActions.length === 0) {
    return null;
  }

  const selectedIds = selectedRecords
    .map((r) => (r.id !== undefined && r.id !== null ? String(r.id) : ''))
    .filter(Boolean);

  const triggerAction = (action: CustomAction) => {
    if (action.multiple === false && selectedIds.length > 1) {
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
        <DropdownMenuContent align="end" className="w-48">
          <DropdownMenuLabel>自定义业务操作</DropdownMenuLabel>
          <DropdownMenuSeparator />
          {visibleActions.map((action) => {
            const singleOnlyBlocked =
              action.multiple === false && selectedIds.length > 1;
            return (
              <DropdownMenuItem
                key={action.code}
                disabled={singleOnlyBlocked || loading}
                onSelect={() => triggerAction(action)}
              >
                <span className="truncate">{action.label}</span>
                {action.multiple === false ? (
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
