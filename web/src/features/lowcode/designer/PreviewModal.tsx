import { useEffect, useMemo, useState } from 'react';
import { createForm } from '@formily/core';
import { FormProvider } from '@formily/react';
import { Info, RotateCcw, Send } from 'lucide-react';
import { dictApi } from '@/app/http';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Separator } from '@/components/ui/separator';
import type { FormDesign } from '@/shared/lowcode';
import { compileSchema, type DictOptionsMap } from '../compiler/compileSchema';
import { LowCodeSchemaField } from '../compiler/SchemaField';

export interface PreviewModalProps {
  open: boolean;
  design: FormDesign;
  onClose: () => void;
}

export function PreviewModal({ open, design, onClose }: PreviewModalProps) {
  const [dictOptionsMap, setDictOptionsMap] = useState<DictOptionsMap>({});
  const [submittedValues, setSubmittedValues] = useState<Record<string, unknown> | null>(
    null,
  );
  const [submitting, setSubmitting] = useState(false);

  const dictCodes = useMemo(() => {
    const codes = new Set<string>();
    for (const f of design.main.fields) {
      if (f.dictCode) codes.add(f.dictCode);
    }
    for (const sub of design.details) {
      for (const col of sub.columns) {
        if (col.dictCode) codes.add(col.dictCode);
      }
    }
    return Array.from(codes);
  }, [design]);

  useEffect(() => {
    if (!open || dictCodes.length === 0) {
      return;
    }
    let cancelled = false;
    Promise.all(
      dictCodes.map(async (code) => {
        try {
          const items = await dictApi.itemsByCode(code);
          return [
            code,
            items.map((item) => ({
              label: item.label,
              value: item.value,
              color: item.color,
            })),
          ] as const;
        } catch {
          return [code, []] as const;
        }
      }),
    ).then((entries) => {
      if (!cancelled) {
        setDictOptionsMap(Object.fromEntries(entries));
      }
    });
    return () => {
      cancelled = true;
    };
  }, [open, dictCodes]);

  const schema = useMemo(
    () => compileSchema(design, undefined, dictOptionsMap),
    [design, dictOptionsMap],
  );

  const form = useMemo(
    () => createForm({ validateFirst: false }),
    // Re-create preview form whenever modal opens or schema changes
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [open, schema],
  );

  const handleClose = () => {
    setSubmittedValues(null);
    onClose();
  };

  const handleSubmit = async () => {
    setSubmitting(true);
    try {
      await form.submit((values) => {
        setSubmittedValues(values as Record<string, unknown>);
      });
    } catch {
      // Formily validation errors are displayed inline on FormItem
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(nextOpen) => {
        if (!nextOpen) handleClose();
      }}
    >
      <DialogContent className="max-h-[88vh] max-w-4xl overflow-y-auto">
        <DialogHeader>
          <DialogTitle>
            表单预览：{design.main.name || design.main.code || '未命名表单'}
          </DialogTitle>
          <DialogDescription>
            填写示例数据并点击“提交预览”，实时验证表单校验规则与提交数据结构。
          </DialogDescription>
        </DialogHeader>

        <Alert variant="info">
          <Info className="h-4 w-4" />
          <AlertDescription>
            在此填写示例数据并点击“提交预览”，可实时查看校验效果与最终提交的 JSON 结构。
          </AlertDescription>
        </Alert>

        <FormProvider form={form}>
          <LowCodeSchemaField schema={schema} />
        </FormProvider>

        <DialogFooter className="border-t border-border pt-3">
          <Button
            type="button"
            variant="outline"
            onClick={() => {
              void form.reset();
              setSubmittedValues(null);
            }}
          >
            <RotateCcw className="h-4 w-4" />
            重置
          </Button>
          <Button
            type="button"
            disabled={submitting}
            onClick={() => void handleSubmit()}
          >
            <Send className="h-4 w-4" />
            提交预览
          </Button>
        </DialogFooter>

        {submittedValues ? (
          <div className="space-y-2 pt-2">
            <Separator />
            <div className="text-xs font-semibold text-muted-foreground">
              提交数据 JSON
            </div>
            <pre
              data-testid="preview-submitted-json"
              className="max-h-60 overflow-auto rounded-lg border border-border bg-muted/50 p-3 font-mono text-xs text-foreground"
            >
              {JSON.stringify(submittedValues, null, 2)}
            </pre>
          </div>
        ) : null}
      </DialogContent>
    </Dialog>
  );
}
