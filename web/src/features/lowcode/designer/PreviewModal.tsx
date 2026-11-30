import { useEffect, useMemo, useState } from 'react';
import { createForm } from '@formily/core';
import { FormProvider } from '@formily/react';
import { FormButtonGroup, Submit } from '@formily/antd-v5';
import { Alert, Button, Divider, Modal, Space, Typography } from 'antd';
import { dictApi } from '@/app/http';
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
  const [submittedValues, setSubmittedValues] = useState<Record<string, unknown> | null>(null);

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

  return (
    <Modal
      title={`表单预览：${design.main.name || design.main.code || '未命名表单'}`}
      open={open}
      onCancel={handleClose}
      width={920}
      footer={null}
      destroyOnHidden
    >
      <Alert
        type="info"
        showIcon
        style={{ marginBottom: 16 }}
        message="在此填写示例数据并点击“提交预览”，可实时查看校验效果与最终提交的 JSON 结构。"
      />

      <FormProvider form={form}>
        <LowCodeSchemaField schema={schema} />
        <FormButtonGroup align="right" style={{ marginTop: 16 }}>
          <Space>
            <Button
              onClick={() => {
                form.reset();
                setSubmittedValues(null);
              }}
            >
              重置
            </Button>
            <Submit
              type="primary"
              onSubmit={(values) => {
                setSubmittedValues(values as Record<string, unknown>);
              }}
            >
              提交预览
            </Submit>
          </Space>
        </FormButtonGroup>
      </FormProvider>

      {submittedValues && (
        <>
          <Divider orientation="left">提交数据 JSON</Divider>
          <Typography.Paragraph>
            <pre
              data-testid="preview-submitted-json"
              style={{
                background: 'rgba(0,0,0,0.04)',
                padding: 12,
                borderRadius: 6,
                maxHeight: 240,
                overflow: 'auto',
                margin: 0,
              }}
            >
              {JSON.stringify(submittedValues, null, 2)}
            </pre>
          </Typography.Paragraph>
        </>
      )}
    </Modal>
  );
}
