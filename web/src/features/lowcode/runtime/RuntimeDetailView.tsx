import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertCircle, ArrowLeft, Loader2, Save, X } from 'lucide-react';
import { toast } from 'sonner';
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
import type {
  Field,
  FieldPermissionMode,
  PageConfig,
} from '@/shared/lowcode';
import {
  lowcodeRuntimeApi,
  type RuntimeOptionItem,
  type RuntimeRecord,
} from '../api';
import { DetailTableEditor } from './DetailTableEditor';
import { FieldControl } from './FieldControl';
import {
  applySourceFill,
  buildSubmitPayload,
  extractSubmitError,
  getHeaderFieldPermission,
  prepareRecordState,
} from './runtimeUtils';

export interface RuntimeDetailViewProps {
  open: boolean;
  mode: 'drawer' | 'tab';
  code: string;
  pageName: string;
  config: PageConfig;
  recordId: string | null;
  fieldPermissions?: Record<string, FieldPermissionMode>;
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

/** 运行时详情编辑视图（支持抽屉模式与路由标签页模式） */
export function RuntimeDetailView({
  open,
  mode,
  code,
  pageName,
  config,
  recordId,
  fieldPermissions,
  onClose,
  onSaved,
}: RuntimeDetailViewProps) {
  const queryClient = useQueryClient();
  const isNew = !recordId;

  const [draft, setDraft] = useState<{
    key: string;
    header: Record<string, unknown>;
    details: Record<string, RuntimeRecord[]>;
  } | null>(null);
  const [discardConfirmOpen, setDiscardConfirmOpen] = useState(false);
  const [submitError, setSubmitError] = useState<{
    message: string;
    errors?: ValidationErrorItem[];
  } | null>(null);

  const recordQuery = useQuery({
    queryKey: ['lowcode-runtime', 'record', code, recordId],
    queryFn: () => lowcodeRuntimeApi.getRecord(code, recordId!),
    enabled: open && Boolean(code) && Boolean(recordId),
    staleTime: 0,
  });

  const sessionKey = `${code}:${recordId ?? 'new'}:${recordQuery.dataUpdatedAt}`;
  const baseState = useMemo(
    () => prepareRecordState(config, isNew ? null : recordQuery.data),
    [config, isNew, recordQuery.data],
  );
  const activeDraft = draft && draft.key === sessionKey ? draft : null;
  const headerValues = activeDraft ? activeDraft.header : baseState.header;
  const detailsMap = activeDraft ? activeDraft.details : baseState.details;
  const rowVersion = baseState.rowVersion;
  const isDirty = activeDraft !== null;

  const saveMutation = useMutation({
    mutationFn: async () => {
      const payload = buildSubmitPayload(
        config,
        headerValues,
        detailsMap,
        fieldPermissions,
        isNew,
        rowVersion,
      );
      if (isNew) {
        await lowcodeRuntimeApi.createRecord(code, payload);
      } else {
        await lowcodeRuntimeApi.updateRecord(code, recordId!, payload);
      }
    },
    onSuccess: async () => {
      toast.success(isNew ? '新增成功' : '保存成功');
      setDraft(null);
      setSubmitError(null);
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'page', code],
      });
      await queryClient.invalidateQueries({
        queryKey: ['lowcode-runtime', 'record', code],
      });
      onSaved();
    },
    onError: (err) => {
      setSubmitError(extractSubmitError(err));
    },
  });

  const handleRequestClose = () => {
    if (isDirty) {
      setDiscardConfirmOpen(true);
      return;
    }
    setDraft(null);
    setSubmitError(null);
    onClose();
  };

  const handleHeaderFieldChange = (
    field: Field,
    nextVal: unknown,
    matchedOption?: RuntimeOptionItem,
  ) => {
    let nextHeader = { ...headerValues, [field.code]: nextVal };
    if (field.source && matchedOption) {
      nextHeader = applySourceFill(nextHeader, field.source, matchedOption);
    }
    setDraft({
      key: sessionKey,
      header: nextHeader,
      details: detailsMap,
    });
  };

  const visibleHeaderFields = useMemo(
    () =>
      config.header.fields.filter(
        (f) => getHeaderFieldPermission(f.code, fieldPermissions) !== 'Hidden',
      ),
    [config.header.fields, fieldPermissions],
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

  const formBody = (
    <div className="space-y-5">
      {submitError ? (
        <Alert variant="destructive" className="relative pr-9">
          <AlertCircle className="h-4 w-4" />
          <AlertTitle>{submitError.message}</AlertTitle>
          {submitError.errors && submitError.errors.length > 0 ? (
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
                    const fieldReadOnly = perm === 'ReadOnly';
                    const fieldId = `rt-field-${field.code}`;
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
                          isNew={isNew}
                          readOnly={fieldReadOnly}
                          value={headerValues[field.code]}
                          onChange={(val, opt) =>
                            handleHeaderFieldChange(field, val, opt)
                          }
                        />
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
              <CardHeader className="pb-2">
                <CardTitle className="text-sm">明细数据</CardTitle>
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
                        fieldPermissions={fieldPermissions}
                        onChange={(nextRows) => {
                          setDraft({
                            key: sessionKey,
                            header: headerValues,
                            details: {
                              ...detailsMap,
                              [detail.code]: nextRows,
                            },
                          });
                        }}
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

  const titleText = isNew ? `新增${pageName}` : `编辑${pageName}`;

  const discardDialog = (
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
        setSubmitError(null);
        onClose();
      }}
    />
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
            {isDirty ? <Badge variant="warning">未保存</Badge> : null}
          </div>

          <Button
            type="button"
            size="sm"
            disabled={saveMutation.isPending || (!isNew && recordQuery.isLoading)}
            onClick={() => saveMutation.mutate()}
          >
            {saveMutation.isPending ? (
              <Loader2 className="h-3.5 w-3.5 animate-spin" />
            ) : (
              <Save className="h-3.5 w-3.5" />
            )}
            保存
          </Button>
        </div>

        {formBody}
        {discardDialog}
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
            <SheetTitle className="flex items-center gap-2">
              <span>{titleText}</span>
              {isDirty ? <Badge variant="warning">未保存</Badge> : null}
            </SheetTitle>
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
              disabled={saveMutation.isPending || (!isNew && recordQuery.isLoading)}
              onClick={() => saveMutation.mutate()}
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
      {discardDialog}
    </>
  );
}
