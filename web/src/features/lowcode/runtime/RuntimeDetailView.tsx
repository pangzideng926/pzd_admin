import { useMemo, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import dayjs from 'dayjs';
import {
  AlertCircle,
  ArrowLeft,
  Clock,
  FilePlus2,
  GitBranch,
  History,
  Loader2,
  Lock,
  Save,
  Trash2,
  User,
  X,
} from 'lucide-react';
import { useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { useAuth } from '@/components/Auth';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { Label } from '@/components/ui/label';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/components/ui/sheet';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import type { ValidationErrorItem } from '@/shared/api/types';
import {
  buildEvalData,
  evaluateCondition,
  evaluateValidateRules,
  normalizePageConfig,
  type Field,
  type FieldPermissionMode,
  type PageAction,
  type PageConfig,
  type RuleWarningAckItem,
} from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeOptionItem,
  type RuntimeRecord,
} from '../api';
import { DetailTableEditor } from './DetailTableEditor';
import { DocTraceDrawer } from './DocTraceDrawer';
import { FieldControl } from './FieldControl';
import {
  PullCandidatesDialog,
  type PullCandidatesConfirmPayload,
} from './PullCandidatesDialog';
import { RecordChangeLogDrawer } from './RecordChangeLogDrawer';
import {
  ActionButtonWithTooltip,
  ActionInputDialog,
  AuditStatusDropdownButton,
  OverrideReasonDialog,
  PrintDropdownButton,
  WarningAckDialog,
} from './RuntimeActionMenus';
import { TransferConfirmActionDialog } from './TransferConfirmDialog';
import { isTransferConfirmAction } from './transferConfirmUtils';
import {
  convertDocument,
  createRecordWithPipeline,
  deleteRecordsWithPipeline,
  executeSingleAction,
  getPageTransitions,
  updateRecordWithPipeline,
  type RuntimeActionExecuteRequest,
  type SourceLinkInput,
} from './runtimeApi';
import {
  applyComputeRulesSafe,
  applySourceFill,
  buildOpenPagePrefill,
  buildSubmitPayloadWithMeta,
  clearDependentFields,
  collectCascadeDependents,
  collectWritebackProtectedPaths,
  evaluateActionGate,
  extractManualPullRules,
  extractSubmitError,
  getDocStatusMeta,
  getHeaderFieldPermission,
  getDetailComputeTargetFields,
  getRecordDocStatus,
  getStatusFieldBadgeProps,
  isBlankDetailRow,
  isConvertResponse,
  isHeaderFieldWritebackProtected,
  isRecordAuditLocked,
  mapValidationErrors,
  prepareRecordState,
  resolveActionPromptSpec,
  resolveRecordProgressMeta,
  stripBlankDetailRows,
} from './runtimeUtils';
import { useRuntimeRuleContext } from './useRuntimeRuleContext';

export interface RuntimeDetailViewProps {
  open: boolean;
  mode: 'drawer' | 'tab';
  code: string;
  pageName: string;
  pageId?: string;
  config: PageConfig;
  recordId: string | null;
  fieldPermissions?: Record<string, FieldPermissionMode>;
  permissions?: string[];
  initialData?: {
    header?: Record<string, unknown>;
    details?: Record<string, RuntimeRecord[]>;
  };
  sourceLink?: SourceLinkInput | null;
  onClose: () => void;
  onSaved: () => void;
}

function getGridColumnsClass(columns: 1 | 2 | 3 | 4): string {
  switch (columns) {
    case 1:
      return 'grid-cols-1';
    case 3:
      return 'grid-cols-1 md:grid-cols-3';
    case 4:
      return 'grid-cols-1 md:grid-cols-2 lg:grid-cols-4';
    case 2:
    default:
      return 'grid-cols-1 md:grid-cols-2';
  }
}

function getColSpanStyle(span: number | undefined, maxCols: number) {
  if (!span || span <= 1) {
    return undefined;
  }
  const clamped = Math.min(span, maxCols);
  return { gridColumn: `span ${clamped} / span ${clamped}` };
}

function formatUpdatedAt(value: unknown): string {
  if (!value) return '-';
  const parsed = dayjs(String(value));
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : String(value);
}

type PendingWarningRetry =
  | {
      kind: 'save';
      warnings: RuleWarningAckItem[];
      acknowledged: string[];
    }
  | {
      kind: 'action';
      action: PageAction;
      request: RuntimeActionExecuteRequest;
      warnings: RuleWarningAckItem[];
      acknowledged: string[];
    };

type PendingOverrideRetry =
  | {
      kind: 'save';
      message: string;
      acknowledgedWarnings?: string[];
    }
  | {
      kind: 'action';
      action: PageAction;
      request: RuntimeActionExecuteRequest;
      message: string;
    }
  | {
      kind: 'convert';
      action: PageAction;
      message: string;
    };

/** 运行时详情编辑视图（支持抽屉/标签页双模式、13步管线、§7.10 错误定位、warn二次确认、三道判断与选单/下推/追溯） */
export function RuntimeDetailView({
  open,
  mode,
  code,
  pageName,
  pageId,
  config: rawConfig,
  recordId,
  fieldPermissions,
  permissions,
  initialData,
  sourceLink,
  onClose,
  onSaved,
}: RuntimeDetailViewProps) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { hasPermission, isSuperAdmin } = useAuth();
  const isNew = !recordId;

  const config = useMemo(() => normalizePageConfig(rawConfig), [rawConfig]);

  const canPerm = (perm: string): boolean =>
    isSuperAdmin ||
    hasPermission(perm) ||
    Boolean(permissions?.includes(perm));

  const [draft, setDraft] = useState<{
    key: string;
    header: Record<string, unknown>;
    details: Record<string, RuntimeRecord[]>;
  } | null>(null);
  const [pulledSourceState, setPulledSourceState] = useState<{
    key: string;
    sourceLink: SourceLinkInput;
  } | null>(null);
  const [pullDialogOpen, setPullDialogOpen] = useState(false);
  const [traceDrawerOpen, setTraceDrawerOpen] = useState(false);
  const [discardConfirmOpen, setDiscardConfirmOpen] = useState(false);
  const [deleteConfirmOpen, setDeleteConfirmOpen] = useState(false);
  const [changeLogOpen, setChangeLogOpen] = useState(false);

  const [headerErrors, setHeaderErrors] = useState<Record<string, string>>({});
  const [detailCellErrors, setDetailCellErrors] = useState<
    Record<string, Record<string, string>>
  >({});
  const [submitError, setSubmitError] = useState<{
    title: string;
    errors: ValidationErrorItem[];
    isClientValidate?: boolean;
  } | null>(null);

  const [pendingWarningRetry, setPendingWarningRetry] =
    useState<PendingWarningRetry | null>(null);
  const [pendingOverrideRetry, setPendingOverrideRetry] =
    useState<PendingOverrideRetry | null>(null);
  const [pendingConfirmAction, setPendingConfirmAction] =
    useState<PageAction | null>(null);
  const [pendingInputAction, setPendingInputAction] = useState<{
    action: PageAction;
    detailCode?: string;
    lineId?: string;
    requireLinePicker?: boolean;
  } | null>(null);
  const [pendingTransferConfirmAction, setPendingTransferConfirmAction] =
    useState<PageAction | null>(null);

  const [openPageDrawer, setOpenPageDrawer] = useState<{
    open: boolean;
    code: string;
    pageId?: string;
    pageName: string;
    config: PageConfig;
    fieldPermissions?: Record<string, FieldPermissionMode>;
    permissions?: string[];
    initialData: {
      header: Record<string, unknown>;
      details: Record<string, RuntimeRecord[]>;
    };
    sourceLink: SourceLinkInput;
  } | null>(null);

  const lastRowIndexMapRef = useRef<Record<string, number[]>>({});

  const recordQuery = useQuery({
    queryKey: ['lowcode-runtime', 'record', code, recordId],
    queryFn: () => lowcodeRuntimeApi.getRecord(code, recordId!),
    enabled: open && Boolean(code) && Boolean(recordId),
    staleTime: 0,
  });

  const transitionsQuery = useQuery({
    queryKey: ['lowcode-runtime', 'transitions', code],
    queryFn: async () => {
      try {
        return await getPageTransitions(code);
      } catch {
        return [];
      }
    },
    enabled: open && Boolean(code),
    staleTime: 30 * 1000,
  });

  const manualPullRules = useMemo(
    () => extractManualPullRules(transitionsQuery.data, code),
    [transitionsQuery.data, code],
  );
  const hasSourceRequiredPullRule = useMemo(
    () => manualPullRules.some((r) => Boolean(r.sourceRequired)),
    [manualPullRules],
  );
  const writebackProtectedPaths = useMemo(
    () => collectWritebackProtectedPaths(transitionsQuery.data, code),
    [transitionsQuery.data, code],
  );

  const rawRecord = isNew ? undefined : recordQuery.data;
  const docStatus = getRecordDocStatus(rawRecord);
  const isAuditEnabled = config.basic.audit === 'confirmAudit';
  const isAuditLocked = !isNew && isRecordAuditLocked(config, docStatus, rawRecord);

  const sessionKey = `${code}:${recordId ?? 'new'}:${recordQuery.dataUpdatedAt}:${JSON.stringify(initialData ?? null)}`;
  const baseState = useMemo(() => {
    const locked =
      !isNew &&
      isRecordAuditLocked(
        config,
        getRecordDocStatus(recordQuery.data),
        recordQuery.data,
      );
    const prepared = prepareRecordState(
      config,
      isNew ? null : recordQuery.data,
      { readOnly: locked },
    );

    let mergedHeader = prepared.header;
    let mergedDetails = prepared.details;
    if (isNew && initialData) {
      if (initialData.header) {
        mergedHeader = { ...mergedHeader, ...initialData.header };
      }
      if (initialData.details) {
        mergedDetails = { ...mergedDetails };
        for (const [dCode, dRows] of Object.entries(initialData.details)) {
          if (Array.isArray(dRows) && dRows.length > 0) {
            mergedDetails[dCode] = dRows.map((r) => ({ ...r }));
          }
        }
      }
    }

    const computed = applyComputeRulesSafe(config, mergedHeader, mergedDetails);
    return {
      header: computed.header,
      details: computed.details,
      rowVersion: prepared.rowVersion,
    };
  }, [config, isNew, recordQuery.data, initialData]);

  const activeDraft = draft && draft.key === sessionKey ? draft : null;
  const headerValues = activeDraft ? activeDraft.header : baseState.header;
  const detailsMap = activeDraft ? activeDraft.details : baseState.details;
  const rowVersion = baseState.rowVersion;
  const isDirty = activeDraft !== null;

  const headerFieldCodes = useMemo(
    () => new Set(config.header.fields.map((f) => f.code)),
    [config.header.fields],
  );

  const { headerEvalContext, getRowEvalContext, registerOptionRaw } =
    useRuntimeRuleContext({
      code,
      config,
      open,
      headerValues,
      detailsMap,
    });

  const effectiveSourceLink =
    (pulledSourceState && pulledSourceState.key === sessionKey
      ? pulledSourceState.sourceLink
      : null) ?? sourceLink;

  const statusMeta = getDocStatusMeta(docStatus);
  const isHeld = Boolean(rawRecord?.isHeld);
  const isNoSource = !isNew && Boolean(rawRecord?.noSource);
  const holdReason =
    rawRecord && typeof rawRecord.holdReason === 'string'
      ? rawRecord.holdReason
      : null;
  const hasProgress =
    rawRecord?.progress !== undefined ||
    Boolean(config.basic.progress) ||
    config.details.some((d) => d.kind === 'record') ||
    config.header.fields.some((f) => f.slot === 'plan') ||
    config.details.some((d) => d.fields.some((f) => f.slot === 'plan'));
  const progressMeta = resolveRecordProgressMeta(
    isNew
      ? headerValues
      : { ...rawRecord, ...headerValues },
    config,
    detailsMap,
  );
  const updatedByName =
    rawRecord && typeof rawRecord.updatedByName === 'string'
      ? rawRecord.updatedByName
      : null;
  const updatedAt = rawRecord?.updatedAt;

  const evalContextData = useMemo(
    () =>
      buildEvalData(
        {
          ...headerValues,
          docStatus,
          doc_status: docStatus,
        },
        detailsMap,
        undefined,
        headerEvalContext,
      ),
    [headerValues, detailsMap, docStatus, headerEvalContext],
  );

  const invalidateAllQueries = async () => {
    await queryClient.invalidateQueries({
      queryKey: ['lowcode-runtime', 'page', code],
    });
    await queryClient.invalidateQueries({
      queryKey: ['lowcode-runtime', 'record', code],
    });
    await queryClient.invalidateQueries({
      queryKey: ['lowcode-runtime', 'change-logs', code],
    });
  };

  const saveMutation = useMutation({
    mutationFn: async (opts?: {
      acknowledgedWarnings?: string[];
      overrideReason?: string;
    }) => {
      const { payload, detailRowIndexMap } = buildSubmitPayloadWithMeta(
        config,
        headerValues,
        detailsMap,
        fieldPermissions,
        isNew,
        rowVersion,
        {
          acknowledgedWarnings: opts?.acknowledgedWarnings,
          sourceLink: effectiveSourceLink,
          overrideReason: opts?.overrideReason,
          writebackProtectedPaths,
        },
      );
      lastRowIndexMapRef.current = detailRowIndexMap;
      if (isNew) {
        await createRecordWithPipeline(code, payload);
      } else {
        await updateRecordWithPipeline(code, recordId!, payload);
      }
    },
    onSuccess: async () => {
      toast.success(isNew ? '新增成功' : '保存成功');
      setDraft(null);
      setPulledSourceState(null);
      setHeaderErrors({});
      setDetailCellErrors({});
      setSubmitError(null);
      setPendingWarningRetry(null);
      setPendingOverrideRetry(null);
      await invalidateAllQueries();
      onSaved();
    },
    onError: (err, vars) => {
      const extracted = extractSubmitError(err);
      if (extracted.requiresOverrideReason) {
        setPendingOverrideRetry({
          kind: 'save',
          message: extracted.message,
          acknowledgedWarnings: vars?.acknowledgedWarnings,
        });
        return;
      }
      if (
        extracted.requireWarningAck &&
        extracted.warnings &&
        extracted.warnings.length > 0
      ) {
        setPendingWarningRetry({
          kind: 'save',
          warnings: extracted.warnings,
          acknowledged: vars?.acknowledgedWarnings ?? [],
        });
        return;
      }

      if (
        extracted.httpStatus === 400 ||
        (extracted.errors && extracted.errors.length > 0)
      ) {
        const mapped = mapValidationErrors(
          extracted.errors,
          config,
          lastRowIndexMapRef.current,
        );
        setHeaderErrors(mapped.headerErrors);
        setDetailCellErrors(mapped.detailCellErrors);
        if (mapped.unmappedErrors.length > 0) {
          setSubmitError({
            title: `有 ${mapped.unmappedErrors.length} 处需要修正`,
            errors: mapped.unmappedErrors,
          });
        } else if (mapped.totalCount > 0) {
          setSubmitError({
            title: `有 ${mapped.totalCount} 处需要修正`,
            errors: [],
          });
        } else {
          setSubmitError({
            title: extracted.message,
            errors: [],
          });
        }
        return;
      }

      setSubmitError({
        title: extracted.message,
        errors: [],
      });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: async () => {
      if (!recordId) return;
      await deleteRecordsWithPipeline(code, [recordId]);
    },
    onSuccess: async () => {
      toast.success('删除成功');
      setDeleteConfirmOpen(false);
      setDraft(null);
      setHeaderErrors({});
      setDetailCellErrors({});
      setSubmitError(null);
      await invalidateAllQueries();
      onSaved();
    },
  });

  const convertMutation = useMutation({
    mutationFn: async ({
      action,
      overrideReason,
    }: {
      action: PageAction;
      overrideReason?: string;
    }) => {
      if (!recordId) return null;
      return convertDocument(code, recordId, {
        ...(action.transitionRule
          ? { transitionRule: action.transitionRule }
          : {}),
        ...(action.targetPage ? { targetPage: action.targetPage } : {}),
        ...(overrideReason ? { overrideReason } : {}),
      });
    },
    onSuccess: async (res) => {
      if (!res) return;
      setPendingOverrideRetry(null);
      const targetDisplay = res.targetDocNo || `${res.targetPage}#${res.targetId}`;
      const splitDisplay = res.splitTargetId
        ? `；已拆分超额单据 ${res.splitTargetDocNo || `${res.splitTargetPage ?? ''}#${res.splitTargetId}`}`
        : '';
      toast.success(`下推生成成功：${targetDisplay}${splitDisplay}`);
      await invalidateAllQueries();
      if (mode === 'drawer') {
        onClose();
      }
      navigate(
        `/lc/${encodeURIComponent(res.targetPage)}/${encodeURIComponent(String(res.targetId))}`,
      );
    },
    onError: (err, vars) => {
      const extracted = extractSubmitError(err);
      if (extracted.requiresOverrideReason) {
        setPendingOverrideRetry({
          kind: 'convert',
          action: vars.action,
          message: extracted.message,
        });
        return;
      }
      setSubmitError({
        title: extracted.message,
        errors: extracted.errors ?? [],
      });
    },
  });

  const singleActionMutation = useMutation({
    mutationFn: async ({
      action,
      request,
    }: {
      action: PageAction;
      request: RuntimeActionExecuteRequest;
    }) => {
      if (!recordId) return null;
      return executeSingleAction(code, recordId, action.code, request);
    },
    onSuccess: async (data, vars) => {
      setPendingWarningRetry(null);
      setPendingOverrideRetry(null);
      setDraft(null);
      await invalidateAllQueries();
      if (isConvertResponse(data)) {
        const targetDisplay =
          data.targetDocNo || `${data.targetPage}#${data.targetId}`;
        const splitDisplay = data.splitTargetId
          ? `；已拆分超额单据 ${data.splitTargetDocNo || `${data.splitTargetPage ?? ''}#${data.splitTargetId}`}`
          : '';
        toast.success(`下推生成成功：${targetDisplay}${splitDisplay}`);
        if (mode === 'drawer') {
          onClose();
        }
        navigate(
          `/lc/${encodeURIComponent(data.targetPage)}/${encodeURIComponent(String(data.targetId))}`,
        );
        return;
      }
      toast.success(`「${vars.action.label}」执行成功`);
    },
    onError: (err, vars) => {
      const extracted = extractSubmitError(err);
      if (extracted.requiresOverrideReason) {
        setPendingOverrideRetry({
          kind: 'action',
          action: vars.action,
          request: vars.request,
          message: extracted.message,
        });
        return;
      }
      if (
        extracted.requireWarningAck &&
        extracted.warnings &&
        extracted.warnings.length > 0
      ) {
        setPendingWarningRetry({
          kind: 'action',
          action: vars.action,
          request: vars.request,
          warnings: extracted.warnings,
          acknowledged: vars.request.acknowledgedWarnings ?? [],
        });
        return;
      }
      setSubmitError({
        title: extracted.message,
        errors: extracted.errors ?? [],
      });
    },
  });

  const handleSave = () => {
    if (isAuditLocked) {
      return;
    }
    const strippedDetails = stripBlankDetailRows(config, detailsMap);
    const violations = evaluateValidateRules(
      config,
      headerValues,
      strippedDetails,
      { trigger: 'save', context: headerEvalContext },
    );
    const blockingViolations = violations.filter((v) => v.level !== 'warn');

    if (blockingViolations.length > 0) {
      const nextHeaderErrors: Record<string, string> = {};
      const nextDetailErrors: Record<string, Record<string, string>> = {};
      const listErrors: ValidationErrorItem[] = [];

      for (const v of blockingViolations) {
        if (typeof v.scope === 'string') {
          if (v.field) {
            nextHeaderErrors[v.field] = v.message;
          }
          listErrors.push({
            field: v.field ?? '',
            message: v.message,
          });
        } else {
          const dCode = v.scope.detail;
          if (v.field && v.rowIndex !== undefined) {
            if (!nextDetailErrors[dCode]) nextDetailErrors[dCode] = {};
            nextDetailErrors[dCode][`${v.rowIndex}.${v.field}`] = v.message;
          }
          listErrors.push({
            field: `${dCode}${v.rowIndex !== undefined ? `[第${v.rowIndex + 1}行]` : ''}`,
            message: v.message,
          });
        }
      }

      setHeaderErrors(nextHeaderErrors);
      setDetailCellErrors(nextDetailErrors);
      setSubmitError({
        title: '表单规则校验未通过',
        errors: listErrors,
        isClientValidate: true,
      });
      return;
    }

    setHeaderErrors({});
    setDetailCellErrors({});
    setSubmitError(null);
    saveMutation.mutate(undefined);
  };

  const handleRequestClose = () => {
    if (isDirty && !isAuditLocked) {
      setDiscardConfirmOpen(true);
      return;
    }
    setDraft(null);
    setPulledSourceState(null);
    setHeaderErrors({});
    setDetailCellErrors({});
    setSubmitError(null);
    onClose();
  };

  const clearRemainingSummaryIfEmpty = (
    nextHeaderErrs: Record<string, string>,
    nextDetailErrs: Record<string, Record<string, string>>,
  ) => {
    const remainingMapped =
      Object.keys(nextHeaderErrs).length +
      Object.values(nextDetailErrs).reduce(
        (sum, m) => sum + Object.keys(m).length,
        0,
      );
    setSubmitError((prev) => {
      if (!prev || prev.isClientValidate) {
        return prev;
      }
      const unmappedCount = prev.errors.length;
      if (remainingMapped + unmappedCount === 0) {
        return null;
      }
      if (unmappedCount === 0) {
        return { title: `有 ${remainingMapped} 处需要修正`, errors: [] };
      }
      return prev;
    });
  };

  const handleHeaderFieldChange = (
    field: Field,
    nextVal: unknown,
    matchedOption?: RuntimeOptionItem,
  ) => {
    if (headerErrors[field.code]) {
      const nextHeaderErrs = { ...headerErrors };
      delete nextHeaderErrs[field.code];
      setHeaderErrors(nextHeaderErrs);
      clearRemainingSummaryIfEmpty(nextHeaderErrs, detailCellErrors);
    }

    registerOptionRaw(field.code, nextVal, matchedOption?.raw);

    let nextHeader: Record<string, unknown> = {
      ...headerValues,
      [field.code]: nextVal,
    };
    nextHeader = clearDependentFields(
      nextHeader,
      field.code,
      config.header.fields,
    );
    if (field.source) {
      nextHeader = applySourceFill(
        nextHeader,
        field.source,
        matchedOption,
        nextVal === null,
      );
    }

    const nextDetails: Record<string, RuntimeRecord[]> = { ...detailsMap };
    for (const detail of config.details) {
      const depsMap = collectCascadeDependents(detail.fields, headerFieldCodes);
      if (!depsMap.has(field.code)) {
        continue;
      }
      const existingRows = detailsMap[detail.code];
      if (!Array.isArray(existingRows) || existingRows.length === 0) {
        continue;
      }
      let detailChanged = false;
      const updatedRows = existingRows.map((row) => {
        const hasRowOwnValue =
          row[field.code] !== undefined &&
          row[field.code] !== null &&
          row[field.code] !== '';
        if (hasRowOwnValue) {
          return row;
        }
        const clearedRow = clearDependentFields(
          row,
          field.code,
          detail.fields,
          headerFieldCodes,
        );
        if (clearedRow !== row) {
          detailChanged = true;
        }
        return clearedRow as RuntimeRecord;
      });
      if (detailChanged) {
        nextDetails[detail.code] = updatedRows;
      }
    }

    const immediateContext =
      matchedOption?.raw &&
      nextVal !== null &&
      nextVal !== undefined &&
      nextVal !== ''
        ? {
            ...headerEvalContext,
            ref: {
              ...(headerEvalContext.ref ?? {}),
              [field.code]: matchedOption.raw,
            },
          }
        : headerEvalContext;

    const computed = applyComputeRulesSafe(
      config,
      nextHeader,
      nextDetails,
      immediateContext,
    );
    setDraft({
      key: sessionKey,
      header: computed.header,
      details: computed.details,
    });
  };

  const handleClearDetailCellError = (
    detailCode: string,
    rowIndex: number,
    fieldCode: string,
  ) => {
    const cellKey = `${rowIndex}.${fieldCode}`;
    const existing = detailCellErrors[detailCode];
    if (!existing || !existing[cellKey]) {
      return;
    }
    const nextDetailMap = { ...existing };
    delete nextDetailMap[cellKey];
    const nextAll = { ...detailCellErrors, [detailCode]: nextDetailMap };
    setDetailCellErrors(nextAll);
    clearRemainingSummaryIfEmpty(headerErrors, nextAll);
  };

  const handleDetailRowsChange = (
    detailCode: string,
    nextRows: RuntimeRecord[],
  ) => {
    const nextDetails = {
      ...detailsMap,
      [detailCode]: nextRows,
    };
    const computed = applyComputeRulesSafe(
      config,
      headerValues,
      nextDetails,
      headerEvalContext,
    );
    setDraft({
      key: sessionKey,
      header: computed.header,
      details: computed.details,
    });
  };

  const handleOpenPageAction = async (action: PageAction) => {
    if (!action.targetPage || !rawRecord) {
      toast.warning('未配置目标页面或当前单据尚未保存');
      return;
    }
    try {
      const targetMeta = await queryClient.fetchQuery({
        queryKey: ['lowcode-runtime', 'meta', action.targetPage],
        queryFn: () => lowcodeRuntimeApi.getMeta(action.targetPage!),
      });
      const normalizedTargetConfig = normalizePageConfig(targetMeta.config);
      const sourceRecordFull: RuntimeRecord = {
        ...rawRecord,
        ...headerValues,
        ...detailsMap,
        id: recordId ?? rawRecord.id,
      };
      const prefill = buildOpenPagePrefill(
        action,
        code,
        sourceRecordFull,
        normalizedTargetConfig,
      );
      setOpenPageDrawer({
        open: true,
        code: targetMeta.code,
        pageId: targetMeta.pageId,
        pageName: targetMeta.name || normalizedTargetConfig.basic.name || action.targetPage,
        config: normalizedTargetConfig,
        fieldPermissions: targetMeta.fieldPermissions,
        permissions: targetMeta.permissions,
        initialData: prefill.initialData,
        sourceLink: prefill.sourceLink,
      });
    } catch {
      // 错误由拦截器提示
    }
  };

  const handlePullConfirm = (pullResult: PullCandidatesConfirmPayload) => {
    const nextHeader = { ...headerValues, ...pullResult.headerPatch };
    const nextDetails = { ...detailsMap };
    let finalSourceLink = pullResult.sourceLink;

    if (pullResult.targetDetailCode.toLowerCase() !== 'header') {
      const dCode = pullResult.targetDetailCode;
      const targetDetail = config.details.find(
        (d) => d.code.toLowerCase() === dCode.toLowerCase(),
      );
      const computeTargets = getDetailComputeTargetFields(config).get(dCode);
      const existingRows = nextDetails[dCode] ?? [];
      const nonBlankExisting = targetDetail
        ? existingRows.filter((r) => !isBlankDetailRow(r, targetDetail, computeTargets))
        : existingRows;
      const pulledRows = pullResult.detailsPatch[dCode] ?? [];
      nextDetails[dCode] = [...nonBlankExisting, ...pulledRows];

      if (nonBlankExisting.length > 0) {
        const offset = nonBlankExisting.length;
        const shiftedLinks = (pullResult.sourceLink.lineLinks ?? []).map(
          (ll, idx) => ({
            ...ll,
            targetRowIndex:
              ll.targetRowIndex !== undefined && ll.targetRowIndex !== null
                ? ll.targetRowIndex + offset
                : offset + idx,
          }),
        );
        const prevLinks = effectiveSourceLink?.lineLinks ?? [];
        const mergedLinks = [...prevLinks, ...shiftedLinks];
        finalSourceLink = {
          ...pullResult.sourceLink,
          qty: mergedLinks.reduce((s, l) => s + (l.qty ?? 0), 0),
          lineLinks: mergedLinks,
        };
      }
    }

    const computed = applyComputeRulesSafe(
      config,
      nextHeader,
      nextDetails,
      headerEvalContext,
    );
    setDraft({
      key: sessionKey,
      header: computed.header,
      details: computed.details,
    });
    setPulledSourceState({
      key: sessionKey,
      sourceLink: finalSourceLink,
    });
    toast.success(`已从「${pullResult.rule.name || pullResult.rule.code}」带入来源明细`);
  };

  const triggerSingleAction = (action: PageAction) => {
    if (!recordId) return;
    if (action.handler === 'builtin.trace') {
      setTraceDrawerOpen(true);
      return;
    }
    if (action.handler === 'openPage') {
      void handleOpenPageAction(action);
      return;
    }
    if (action.handler === 'convert') {
      if (action.confirmText && action.confirmText.trim()) {
        setPendingConfirmAction(action);
        return;
      }
      void convertMutation.mutateAsync({ action });
      return;
    }
    if (isTransferConfirmAction(code, action)) {
      setPendingTransferConfirmAction(action);
      return;
    }
    const promptSpec = resolveActionPromptSpec(action.handler, action.label);
    if (promptSpec) {
      setPendingInputAction({
        action,
        requireLinePicker: action.handler === 'builtin.revokeLine',
      });
      return;
    }
    if (action.confirmText && action.confirmText.trim()) {
      setPendingConfirmAction(action);
      return;
    }
    void singleActionMutation.mutateAsync({ action, request: {} });
  };

  const visibleHeaderFields = useMemo(
    () =>
      config.header.fields.filter(
        (f) =>
          getHeaderFieldPermission(f.code, fieldPermissions) !== 'Hidden' &&
          !evaluateCondition(f.form?.hiddenWhen, evalContextData),
      ),
    [config.header.fields, fieldPermissions, evalContextData],
  );

  // 按 groups 分组渲染单头字段
  const groupedSections = useMemo(() => {
    const groups = config.header.groups ?? [];
    if (groups.length === 0) {
      return [{ key: '__default__', title: '', fields: visibleHeaderFields }];
    }

    const groupMap = new Map<string, Field[]>();
    for (const g of groups) {
      groupMap.set(g.code, []);
    }
    const ungrouped: Field[] = [];

    for (const field of visibleHeaderFields) {
      const groupCode = field.form?.group;
      if (groupCode && groupMap.has(groupCode)) {
        groupMap.get(groupCode)!.push(field);
      } else {
        ungrouped.push(field);
      }
    }

    const sections: Array<{ key: string; title: string; fields: Field[] }> = [];
    for (const g of groups) {
      const fields = groupMap.get(g.code) ?? [];
      if (fields.length > 0) {
        sections.push({ key: g.code, title: g.title, fields });
      }
    }
    if (ungrouped.length > 0) {
      sections.push({ key: '__ungrouped__', title: '其他信息', fields: ungrouped });
    }
    return sections;
  }, [config.header.groups, visibleHeaderFields]);

  const gridClass = getGridColumnsClass(config.header.columns);
  const titleText = isNew
    ? `新增${pageName}`
    : isAuditLocked
      ? `查看${pageName}`
      : `编辑${pageName}`;

  const sortedActions = useMemo(
    () => [...config.actions].sort((a, b) => (a.sort ?? 0) - (b.sort ?? 0)),
    [config.actions],
  );

  const currentRecordForMenus: RuntimeRecord[] = useMemo(() => {
    if (isNew || !recordId) return [];
    return [
      {
        ...rawRecord,
        ...headerValues,
        id: recordId,
        docStatus,
        isHeld,
        holdReason,
      },
    ];
  }, [isNew, recordId, rawRecord, headerValues, docStatus, isHeld, holdReason]);

  const deleteActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.delete'),
    [sortedActions],
  );
  const printActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.print'),
    [sortedActions],
  );
  const confirmActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.confirm'),
    [sortedActions],
  );
  const unconfirmActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.unconfirm'),
    [sortedActions],
  );
  const auditActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.audit'),
    [sortedActions],
  );
  const unauditActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.flow.unaudit'),
    [sortedActions],
  );
  const traceActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.trace'),
    [sortedActions],
  );
  const revokeLineActionCfg = useMemo(
    () => sortedActions.find((a) => a.handler === 'builtin.revokeLine') ?? null,
    [sortedActions],
  );

  const detailToolbarExtraActions = useMemo(
    () =>
      sortedActions.filter(
        (a) =>
          (a.scope === 'detailToolbar' ||
            (isTransferConfirmAction(code, a) &&
              !isNew &&
              Boolean(recordId) &&
              docStatus === 2 &&
              Number(rawRecord?.progress ?? 0) < 2)) &&
          a.handler !== 'builtin.print' &&
          a.handler !== 'builtin.delete' &&
          a.handler !== 'builtin.flow.confirm' &&
          a.handler !== 'builtin.flow.unconfirm' &&
          a.handler !== 'builtin.flow.audit' &&
          a.handler !== 'builtin.flow.unaudit',
      ),
    [sortedActions, code, isNew, recordId, docStatus, rawRecord?.progress],
  );

  const hasToolbarTraceAction = detailToolbarExtraActions.some(
    (a) => a.handler === 'builtin.trace',
  );
  const showBuiltInTraceBtn =
    !isNew &&
    Boolean(recordId) &&
    !hasToolbarTraceAction &&
    (!traceActionCfg || traceActionCfg.enabled !== false) &&
    canPerm(`lc:${code}:select`);

  const deleteGate = useMemo(
    () =>
      deleteActionCfg && !isNew
        ? evaluateActionGate(
            code,
            deleteActionCfg,
            canPerm,
            currentRecordForMenus,
            config,
          )
        : { visible: false, enabled: false },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [deleteActionCfg, isNew, code, permissions, currentRecordForMenus, config],
  );

  const printGate = useMemo(
    () =>
      printActionCfg && !isNew
        ? evaluateActionGate(
            code,
            printActionCfg,
            canPerm,
            currentRecordForMenus,
            config,
          )
        : { visible: false, enabled: false },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [printActionCfg, isNew, code, permissions, currentRecordForMenus, config],
  );

  const confirmGate = confirmActionCfg
    ? evaluateActionGate(
        code,
        confirmActionCfg,
        canPerm,
        currentRecordForMenus,
        config,
      )
    : { visible: false, enabled: false };
  const unconfirmGate = unconfirmActionCfg
    ? evaluateActionGate(
        code,
        unconfirmActionCfg,
        canPerm,
        currentRecordForMenus,
        config,
      )
    : { visible: false, enabled: false };
  const auditGate = auditActionCfg
    ? evaluateActionGate(
        code,
        auditActionCfg,
        canPerm,
        currentRecordForMenus,
        config,
      )
    : { visible: false, enabled: false };
  const unauditGate = unauditActionCfg
    ? evaluateActionGate(
        code,
        unauditActionCfg,
        canPerm,
        currentRecordForMenus,
        config,
      )
    : { visible: false, enabled: false };

  const flowActionForTo = (to: number): PageAction | undefined => {
    if (to === 1 && docStatus === 0) return confirmActionCfg;
    if (to === 0 && docStatus === 1) return unconfirmActionCfg;
    if (to === 2 && docStatus === 1) return auditActionCfg;
    if (to === 1 && docStatus === 2) return unauditActionCfg;
    return undefined;
  };

  const headerMetaCard = (
    <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-border bg-muted/20 px-4 py-2.5 text-xs">
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant={isNew ? 'info' : 'secondary'}>
          {isNew ? '新增' : '编辑'}
        </Badge>
        {isAuditEnabled || docStatus === 3 ? (
          <Badge variant={statusMeta.variant}>{statusMeta.label}</Badge>
        ) : null}
        {hasProgress && !isNew ? (
          <Badge variant={progressMeta.variant}>{progressMeta.label}</Badge>
        ) : null}
        {isNoSource ? (
          <Badge variant="warning">无源</Badge>
        ) : null}
        {isHeld ? (
          <Badge
            variant="destructive"
            title={holdReason || '单据已挂起'}
          >
            已挂起{holdReason ? `：${holdReason}` : ''}
          </Badge>
        ) : null}
        {(config.statusFields ?? []).map((sf) => {
          const badgeProps = getStatusFieldBadgeProps(
            sf,
            rawRecord?.[sf.code] ?? headerValues[sf.code],
          );
          return (
            <Badge
              key={sf.code}
              variant={badgeProps.variant}
              style={badgeProps.style}
            >
              {sf.label}：{badgeProps.label}
            </Badge>
          );
        })}
        {isAuditLocked ? (
          <Badge variant="outline" className="gap-1 text-amber-700">
            <Lock className="h-3 w-3" />
            已锁定只读
          </Badge>
        ) : null}
        <Badge variant="outline" className="tabular-nums">
          可见字段 {visibleHeaderFields.length} 项
        </Badge>
      </div>

      {!isNew ? (
        <div className="flex flex-wrap items-center gap-3 text-muted-foreground">
          <span className="inline-flex items-center gap-1">
            <User className="h-3.5 w-3.5" />
            最后修改人：{updatedByName || '-'}
          </span>
          <span className="inline-flex items-center gap-1 tabular-nums">
            <Clock className="h-3.5 w-3.5" />
            最后修改时间：{formatUpdatedAt(updatedAt)}
          </span>
        </div>
      ) : null}
    </div>
  );

  const showPullButton = manualPullRules.length > 0 && !isAuditLocked;
  const showNoSourceCreateHint =
    isNew && !effectiveSourceLink && hasSourceRequiredPullRule;

  const renderToolbarButtons = (includeSave: boolean) => (
    <div className="flex flex-wrap items-center gap-2">
      {showPullButton ? (
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => setPullDialogOpen(true)}
        >
          <FilePlus2 className="h-3.5 w-3.5" />
          选单
        </Button>
      ) : null}

      {deleteGate.visible ? (
        <ActionButtonWithTooltip
          type="button"
          variant="destructive"
          size="sm"
          disabled={!deleteGate.enabled || deleteMutation.isPending}
          disabledReason={deleteGate.disabledReason}
          onClick={() => setDeleteConfirmOpen(true)}
        >
          <Trash2 className="h-3.5 w-3.5" />
          {deleteActionCfg?.label || '删除'}
        </ActionButtonWithTooltip>
      ) : null}

      {printGate.visible ? (
        <PrintDropdownButton
          code={code}
          pageName={pageName}
          pageId={pageId}
          config={config}
          selectedIds={recordId ? [recordId] : []}
          size="sm"
          disabled={!printGate.enabled}
          disabledReason={printGate.disabledReason}
        />
      ) : null}

      {!isNew && recordId ? (
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => setChangeLogOpen(true)}
        >
          <History className="h-3.5 w-3.5" />
          变更记录
        </Button>
      ) : null}

      {showBuiltInTraceBtn ? (
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => setTraceDrawerOpen(true)}
        >
          <GitBranch className="h-3.5 w-3.5" />
          上下游追溯
        </Button>
      ) : null}

      {!isNew && isAuditEnabled ? (
        <AuditStatusDropdownButton
          selectedRecords={currentRecordForMenus}
          canConfirm={confirmGate.visible}
          canUnconfirm={unconfirmGate.visible}
          canAudit={auditGate.visible}
          canUnaudit={unauditGate.visible}
          loading={singleActionMutation.isPending}
          size="sm"
          onChangeStatus={async (_ids, to) => {
            const act = flowActionForTo(to);
            if (!act) return;
            await singleActionMutation.mutateAsync({ action: act, request: {} });
          }}
        />
      ) : null}

      {!isNew
        ? detailToolbarExtraActions.map((act) => {
            const gate = evaluateActionGate(
              code,
              act,
              canPerm,
              currentRecordForMenus,
              config,
            );
            if (!gate.visible) {
              return null;
            }
            const variant =
              act.style === 'primary'
                ? 'default'
                : act.style === 'danger'
                  ? 'destructive'
                  : 'outline';
            return (
              <ActionButtonWithTooltip
                key={act.code}
                type="button"
                variant={variant}
                size="sm"
                disabled={
                  !gate.enabled ||
                  singleActionMutation.isPending ||
                  convertMutation.isPending
                }
                disabledReason={gate.disabledReason}
                onClick={() => triggerSingleAction(act)}
              >
                {act.label}
              </ActionButtonWithTooltip>
            );
          })
        : null}

      {includeSave ? (
        <Button
          type="button"
          size="sm"
          disabled={
            isAuditLocked ||
            saveMutation.isPending ||
            (!isNew && recordQuery.isLoading)
          }
          onClick={handleSave}
        >
          {saveMutation.isPending ? (
            <Loader2 className="h-3.5 w-3.5 animate-spin" />
          ) : (
            <Save className="h-3.5 w-3.5" />
          )}
          保存
        </Button>
      ) : null}
    </div>
  );

  const formBody = (
    <div className="space-y-4">
      {headerMetaCard}

      {showNoSourceCreateHint ? (
        <Alert
          data-testid="nosource-create-hint"
          className="flex flex-wrap items-center justify-between gap-2 border-amber-300/80 bg-amber-50/70 text-amber-950 dark:border-amber-700/60 dark:bg-amber-950/30 dark:text-amber-100"
        >
          <div className="flex items-start gap-2">
            <AlertCircle className="mt-0.5 h-4 w-4 shrink-0 text-amber-600 dark:text-amber-400" />
            <AlertDescription className="text-xs leading-relaxed">
              当前未关联来源单据：直接保存将标记为「无源」单据（终审需具备独立无源审核权限），或点击右侧「选单」从上游单据带入。
            </AlertDescription>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-7 shrink-0 text-xs"
            onClick={() => setPullDialogOpen(true)}
          >
            从来源单据选单
          </Button>
        </Alert>
      ) : null}

      {submitError ? (
        <Alert variant="destructive" className="relative pr-9">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>{submitError.title}</AlertTitle>
          {submitError.errors.length > 0 ? (
            <AlertDescription>
              <ul className="mt-1 list-disc space-y-0.5 pl-4 text-xs">
                {submitError.errors.map((item, idx) => (
                  <li key={`${item.field}-${idx}`}>
                    {item.field ? `${item.field}: ` : ''}
                    {item.message}
                  </li>
                ))}
              </ul>
            </AlertDescription>
          ) : null}
          <button
            type="button"
            aria-label="关闭错误提示"
            onClick={() => setSubmitError(null)}
            className="absolute top-3 right-3 cursor-pointer rounded p-0.5 text-destructive/80 hover:bg-destructive/15 hover:text-destructive"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </Alert>
      ) : null}

      {!isNew && recordQuery.isLoading ? (
        <div className="flex items-center justify-center gap-2 py-10 text-sm text-muted-foreground">
          <Loader2 className="h-4 w-4 animate-spin text-primary" />
          <span>正在加载单据详情...</span>
        </div>
      ) : !isNew && recordQuery.isError ? (
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>加载详情失败</AlertTitle>
          <AlertDescription>
            {recordQuery.error instanceof Error
              ? recordQuery.error.message
              : '请稍后重试'}
          </AlertDescription>
        </Alert>
      ) : (
        <>
          {/* 单头分组网格 */}
          <div className="space-y-4">
            {groupedSections.map((section) => (
              <div
                key={section.key}
                className="space-y-3 rounded-xl border border-border bg-card p-4"
              >
                {section.title ? (
                  <h3 className="border-b border-border/60 pb-2 text-sm font-semibold text-foreground">
                    {section.title}
                  </h3>
                ) : null}
                <div className={`grid gap-4 ${gridClass}`}>
                  {section.fields.map((field) => {
                    const perm = getHeaderFieldPermission(
                      field.code,
                      fieldPermissions,
                    );
                    const writebackProtected = isHeaderFieldWritebackProtected(
                      field,
                      writebackProtectedPaths,
                    );
                    const fieldReadOnly =
                      isAuditLocked ||
                      perm === 'ReadOnly' ||
                      Boolean(field.form?.readonly) ||
                      writebackProtected ||
                      evaluateCondition(
                        field.form?.readonlyWhen,
                        evalContextData,
                      );
                    const fieldId = `rt-field-${field.code}`;
                    const fieldError = headerErrors[field.code];
                    return (
                      <div
                        key={field.code}
                        style={getColSpanStyle(
                          field.form?.span,
                          config.header.columns,
                        )}
                        className="space-y-1.5"
                      >
                        <Label htmlFor={fieldId} className="text-xs font-medium">
                          {field.label}
                          {field.required ? (
                            <span className="ml-0.5 text-destructive">*</span>
                          ) : null}
                        </Label>
                        <FieldControl
                          id={fieldId}
                          field={field}
                          invalid={Boolean(fieldError)}
                          isNew={isNew}
                          readOnly={fieldReadOnly}
                          formValues={headerValues}
                          value={headerValues[field.code]}
                          onChange={(val, opt) =>
                            handleHeaderFieldChange(field, val, opt)
                          }
                        />
                        {fieldError ? (
                          <p role="alert" className="text-xs text-destructive">
                            {fieldError}
                          </p>
                        ) : null}
                        {field.help ? (
                          <p className="text-[11px] text-muted-foreground">
                            {field.help}
                          </p>
                        ) : null}
                      </div>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>

          {/* 多明细表 Tabs */}
          {config.details.length > 0 ? (
            <Card>
              <CardHeader className="flex flex-row items-center justify-between space-y-0 pb-2">
                <CardTitle className="text-sm">明细数据</CardTitle>
                {showPullButton ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => setPullDialogOpen(true)}
                  >
                    <FilePlus2 className="h-3.5 w-3.5" />
                    选单
                  </Button>
                ) : null}
              </CardHeader>
              <CardContent>
                <Tabs defaultValue={config.details[0].code} className="w-full">
                  <TabsList>
                    {config.details.map((detail) => {
                      const count = (detailsMap[detail.code] ?? []).length;
                      return (
                        <TabsTrigger
                          key={detail.code}
                          value={detail.code}
                          className="gap-1.5"
                        >
                          <span>{detail.title}</span>
                          <Badge
                            variant="secondary"
                            className="px-1.5 py-0 text-[10px] tabular-nums"
                          >
                            {count}
                          </Badge>
                        </TabsTrigger>
                      );
                    })}
                  </TabsList>

                  {config.details.map((detail) => (
                    <TabsContent key={detail.code} value={detail.code}>
                      <DetailTableEditor
                        detail={detail}
                        rows={detailsMap[detail.code] ?? []}
                        headerValues={headerValues}
                        detailsMap={detailsMap}
                        headerFieldCodes={headerFieldCodes}
                        headerEvalContext={headerEvalContext}
                        getRowEvalContext={getRowEvalContext}
                        onOptionRawSelected={registerOptionRaw}
                        fieldPermissions={fieldPermissions}
                        writebackProtectedPaths={writebackProtectedPaths}
                        readOnly={isAuditLocked}
                        cellErrors={detailCellErrors[detail.code]}
                        onClearCellError={(rowIdx, fieldCode) =>
                          handleClearDetailCellError(
                            detail.code,
                            rowIdx,
                            fieldCode,
                          )
                        }
                        revokeLineAction={!isNew ? revokeLineActionCfg : null}
                        pageCode={code}
                        canPerm={canPerm}
                        onRevokeLine={(detailCode, lineId) => {
                          if (!revokeLineActionCfg) return;
                          setPendingInputAction({
                            action: revokeLineActionCfg,
                            detailCode,
                            lineId,
                            requireLinePicker: false,
                          });
                        }}
                        onChange={(nextRows) =>
                          handleDetailRowsChange(detail.code, nextRows)
                        }
                      />
                    </TabsContent>
                  ))}
                </Tabs>
              </CardContent>
            </Card>
          ) : null}
        </>
      )}
    </div>
  );

  const confirmDialogs = (
    <>
      <ConfirmDialog
        open={discardConfirmOpen}
        onOpenChange={setDiscardConfirmOpen}
        title="确认放弃未保存的更改？"
        description="当前表单存在未保存的修改，关闭后将丢失这些修改。"
        confirmText="放弃修改"
        cancelText="继续编辑"
        variant="destructive"
        onConfirm={() => {
          setDiscardConfirmOpen(false);
          setDraft(null);
          setHeaderErrors({});
          setDetailCellErrors({});
          setSubmitError(null);
          onClose();
        }}
      />

      <ConfirmDialog
        open={deleteConfirmOpen}
        onOpenChange={setDeleteConfirmOpen}
        title="确认删除单据"
        description="确认删除当前单据吗？删除后主从数据将一并软删除。"
        confirmText="确认删除"
        cancelText="取消"
        variant="destructive"
        loading={deleteMutation.isPending}
        onConfirm={async () => {
          await deleteMutation.mutateAsync();
        }}
      />

      <ConfirmDialog
        open={Boolean(pendingConfirmAction)}
        onOpenChange={(next) => {
          if (!next) setPendingConfirmAction(null);
        }}
        title={pendingConfirmAction?.label ?? '确认执行操作'}
        description={
          pendingConfirmAction?.confirmText ?? '确认执行该业务操作吗？'
        }
        confirmText="确认执行"
        cancelText="取消"
        variant="default"
        loading={singleActionMutation.isPending || convertMutation.isPending}
        onConfirm={async () => {
          if (!pendingConfirmAction) return;
          const act = pendingConfirmAction;
          setPendingConfirmAction(null);
          if (act.handler === 'convert') {
            await convertMutation.mutateAsync({ action: act });
            return;
          }
          await singleActionMutation.mutateAsync({ action: act, request: {} });
        }}
      />

      <ActionInputDialog
        open={Boolean(pendingInputAction)}
        onOpenChange={(next) => {
          if (!next) setPendingInputAction(null);
        }}
        spec={
          pendingInputAction
            ? resolveActionPromptSpec(
                pendingInputAction.action.handler,
                pendingInputAction.action.label,
              )
            : null
        }
        loading={singleActionMutation.isPending}
        requireLinePicker={Boolean(pendingInputAction?.requireLinePicker)}
        details={config.details}
        detailsMap={detailsMap}
        initialDetailCode={pendingInputAction?.detailCode}
        initialLineId={pendingInputAction?.lineId}
        onSubmit={async (payload) => {
          if (!pendingInputAction) return;
          const target = pendingInputAction;
          setPendingInputAction(null);
          await singleActionMutation.mutateAsync({
            action: target.action,
            request: payload,
          });
        }}
      />

      {pendingTransferConfirmAction && recordId ? (
        <TransferConfirmActionDialog
          open
          onOpenChange={(next) => {
            if (!next) setPendingTransferConfirmAction(null);
          }}
          pageCode={code}
          recordId={recordId}
          actionLabel={pendingTransferConfirmAction.label}
          config={config}
          loading={singleActionMutation.isPending}
          onSubmit={async (request) => {
            const action = pendingTransferConfirmAction;
            setPendingTransferConfirmAction(null);
            await singleActionMutation.mutateAsync({ action, request });
          }}
        />
      ) : null}

      <WarningAckDialog
        open={Boolean(pendingWarningRetry)}
        onOpenChange={(next) => {
          if (!next) setPendingWarningRetry(null);
        }}
        warnings={pendingWarningRetry?.warnings ?? []}
        loading={saveMutation.isPending || singleActionMutation.isPending}
        onConfirm={async () => {
          if (!pendingWarningRetry) return;
          const retry = pendingWarningRetry;
          setPendingWarningRetry(null);
          const mergedAck = Array.from(
            new Set([
              ...retry.acknowledged,
              ...retry.warnings.map((w) => w.ruleId),
            ]),
          );
          if (retry.kind === 'save') {
            await saveMutation.mutateAsync({ acknowledgedWarnings: mergedAck });
          } else {
            await singleActionMutation.mutateAsync({
              action: retry.action,
              request: {
                ...retry.request,
                acknowledgedWarnings: mergedAck,
              },
            });
          }
        }}
      />

      {openPageDrawer ? (
        <RuntimeDetailView
          open={openPageDrawer.open}
          mode="drawer"
          code={openPageDrawer.code}
          pageId={openPageDrawer.pageId}
          pageName={openPageDrawer.pageName}
          config={openPageDrawer.config}
          recordId={null}
          fieldPermissions={openPageDrawer.fieldPermissions}
          permissions={openPageDrawer.permissions}
          initialData={openPageDrawer.initialData}
          sourceLink={openPageDrawer.sourceLink}
          onClose={() => setOpenPageDrawer(null)}
          onSaved={() => {
            setOpenPageDrawer(null);
            void invalidateAllQueries();
          }}
        />
      ) : null}

      <RecordChangeLogDrawer
        open={changeLogOpen}
        code={code}
        pageName={pageName}
        recordId={recordId}
        onOpenChange={setChangeLogOpen}
      />

      <PullCandidatesDialog
        open={pullDialogOpen}
        onOpenChange={setPullDialogOpen}
        targetPageCode={code}
        targetConfig={config}
        pullRules={manualPullRules}
        canOverride={canPerm(`lc:${code}:action:override`)}
        onConfirm={handlePullConfirm}
      />

      <DocTraceDrawer
        open={traceDrawerOpen}
        onOpenChange={setTraceDrawerOpen}
        pageCode={code}
        recordId={recordId}
      />

      <OverrideReasonDialog
        open={Boolean(pendingOverrideRetry)}
        onOpenChange={(next) => {
          if (!next) setPendingOverrideRetry(null);
        }}
        message={pendingOverrideRetry?.message}
        loading={
          saveMutation.isPending ||
          singleActionMutation.isPending ||
          convertMutation.isPending
        }
        onSubmit={async (overrideReason) => {
          if (!pendingOverrideRetry) return;
          const retry = pendingOverrideRetry;
          setPendingOverrideRetry(null);
          if (retry.kind === 'save') {
            await saveMutation.mutateAsync({
              acknowledgedWarnings: retry.acknowledgedWarnings,
              overrideReason,
            });
          } else if (retry.kind === 'convert') {
            await convertMutation.mutateAsync({
              action: retry.action,
              overrideReason,
            });
          } else {
            await singleActionMutation.mutateAsync({
              action: retry.action,
              request: {
                ...retry.request,
                overrideReason,
              },
            });
          }
        }}
      />
    </>
  );

  if (mode === 'tab') {
    if (!open) {
      return null;
    }
    return (
      <div className="space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-border bg-card px-4 py-3">
          <div className="flex items-center gap-3">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={handleRequestClose}
            >
              <ArrowLeft className="h-3.5 w-3.5" />
              返回列表
            </Button>
            <h1 className="text-base font-semibold text-foreground">
              {titleText}
            </h1>
            {isDirty && !isAuditLocked ? (
              <Badge variant="warning">未保存</Badge>
            ) : null}
          </div>

          {renderToolbarButtons(true)}
        </div>

        {formBody}
        {confirmDialogs}
      </div>
    );
  }

  const placement = config.basic.drawer?.placement ?? 'right';
  const sizePct = Math.min(100, Math.max(10, config.basic.drawer?.size ?? 60));
  const sizeStyle =
    placement === 'left' || placement === 'right'
      ? { width: `${sizePct}%`, maxWidth: '100vw' }
      : { height: `${sizePct}%`, maxHeight: '100vh' };

  return (
    <>
      <Sheet
        open={open}
        onOpenChange={(nextOpen) => {
          if (!nextOpen) {
            handleRequestClose();
          }
        }}
      >
        <SheetContent
          side={placement}
          style={sizeStyle}
          className="flex flex-col gap-0 p-0 sm:max-w-none"
        >
          <SheetHeader className="border-b border-border px-6 py-4">
            <div className="flex flex-wrap items-center justify-between gap-2 pr-8">
              <SheetTitle className="flex items-center gap-2">
                <span>{titleText}</span>
                {isDirty && !isAuditLocked ? (
                  <Badge variant="warning">未保存</Badge>
                ) : null}
              </SheetTitle>
              {renderToolbarButtons(false)}
            </div>
            <SheetDescription className="sr-only">
              填写单头与明细数据并保存单据
            </SheetDescription>
          </SheetHeader>

          <div className="flex-1 overflow-y-auto px-6 py-4">{formBody}</div>

          <SheetFooter className="border-t border-border bg-muted/20 px-6 py-3.5">
            <Button type="button" variant="outline" onClick={handleRequestClose}>
              取消
            </Button>
            <Button
              type="button"
              disabled={
                isAuditLocked ||
                saveMutation.isPending ||
                (!isNew && recordQuery.isLoading)
              }
              onClick={handleSave}
            >
              {saveMutation.isPending ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <Save className="h-4 w-4" />
              )}
              保存
            </Button>
          </SheetFooter>
        </SheetContent>
      </Sheet>
      {confirmDialogs}
    </>
  );
}
