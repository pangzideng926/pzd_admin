import { useRef, useState } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
  RocketOutlined,
} from '@ant-design/icons';
import {
  ProTable,
  type ActionType,
  type ProColumns,
} from '@ant-design/pro-components';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { App, Button, Drawer, Popconfirm, Space, Tag } from 'antd';
import { Auth } from '@/components/Auth';
import type { FormDesign } from '@/shared/lowcode';
import { FormDesigner, type FormDesignerSavePayload } from '../designer/FormDesigner';
import { createDefaultFormDesign } from '../designer/palette';
import { lowcodeFormsApi, type LowCodeFormDto } from './api';
import { PublishModal } from './PublishModal';

function parseDesignJson(raw?: string | null, fallbackName?: string, fallbackCode?: string): FormDesign {
  if (raw) {
    try {
      const parsed = JSON.parse(raw) as Partial<FormDesign>;
      if (parsed && parsed.main && parsed.layout) {
        return {
          layout: {
            columns: parsed.layout.columns ?? 2,
            labelWidth: parsed.layout.labelWidth ?? 100,
          },
          main: {
            code: parsed.main.code ?? fallbackCode ?? '',
            name: parsed.main.name ?? fallbackName ?? '',
            fields: Array.isArray(parsed.main.fields) ? parsed.main.fields : [],
          },
          details: Array.isArray(parsed.details) ? parsed.details : [],
          sections: Array.isArray(parsed.sections) ? parsed.sections : [],
        };
      }
    } catch {
      // Fallback below
    }
  }
  const base = createDefaultFormDesign();
  base.main.name = fallbackName ?? '';
  base.main.code = fallbackCode ?? '';
  return base;
}

export default function LowCodeFormsPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType | undefined>(undefined);

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingForm, setEditingForm] = useState<LowCodeFormDto | null>(null);
  const [designerInitialDesign, setDesignerInitialDesign] = useState<FormDesign>(
    () => createDefaultFormDesign(),
  );

  const [publishTarget, setPublishTarget] = useState<LowCodeFormDto | null>(null);

  const saveMutation = useMutation({
    mutationFn: async (payload: FormDesignerSavePayload) => {
      const body = {
        code: payload.design.main.code,
        name: payload.design.main.name,
        designJson: JSON.stringify(payload.design),
        schemaJson: JSON.stringify(payload.schema),
        listJson: JSON.stringify(payload.listConfig),
      };
      if (editingForm) {
        return lowcodeFormsApi.update(editingForm.id, body);
      }
      return lowcodeFormsApi.create(body);
    },
    onSuccess: async (saved) => {
      setEditingForm(saved);
      await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
      actionRef.current?.reload();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => lowcodeFormsApi.remove(id),
    onSuccess: async () => {
      message.success('表单删除成功');
      await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
      actionRef.current?.reload();
    },
  });

  const openCreateDesigner = () => {
    setEditingForm(null);
    setDesignerInitialDesign(createDefaultFormDesign());
    setDrawerOpen(true);
  };

  const openEditDesigner = async (record: LowCodeFormDto) => {
    try {
      const detail = await lowcodeFormsApi.get(record.id);
      setEditingForm(detail);
      setDesignerInitialDesign(
        parseDesignJson(detail.designJson, detail.name, detail.code),
      );
      setDrawerOpen(true);
    } catch {
      // Handled by http interceptor
    }
  };

  const handleDesignerSave = async (payload: FormDesignerSavePayload) => {
    try {
      await saveMutation.mutateAsync(payload);
      message.success('表单设计保存成功');
    } catch {
      // Handled by http interceptor
    }
  };

  const handleDesignerPublish = async (payload: FormDesignerSavePayload) => {
    try {
      const saved = await saveMutation.mutateAsync(payload);
      setPublishTarget(saved);
    } catch {
      // Handled by http interceptor
    }
  };

  const columns: ProColumns<LowCodeFormDto>[] = [
    {
      title: '表单名称',
      dataIndex: 'name',
      ellipsis: true,
    },
    {
      title: '表单编码',
      dataIndex: 'code',
      copyable: true,
      width: 180,
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 110,
      valueType: 'select',
      valueEnum: {
        0: { text: '草稿', status: 'Default' },
        1: { text: '已发布', status: 'Success' },
      },
      render: (_, record) =>
        record.status === 1 ? (
          <Tag color="success">已发布</Tag>
        ) : (
          <Tag color="default">草稿</Tag>
        ),
    },
    {
      title: '版本',
      dataIndex: 'version',
      search: false,
      width: 90,
      render: (_, record) => <Tag color="blue">v{record.version}</Tag>,
    },
    {
      title: '发布时间',
      dataIndex: 'publishedAt',
      search: false,
      width: 180,
      render: (_, record) => record.publishedAt || '-',
    },
    {
      title: '更新时间',
      dataIndex: 'updatedAt',
      search: false,
      width: 180,
      render: (_, record) => record.updatedAt || '-',
    },
    {
      title: '操作',
      valueType: 'option',
      width: 220,
      render: (_, record) => (
        <Space size={4}>
          <Auth code="lowcode:form:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEditDesigner(record)}
            >
              设计
            </Button>
          </Auth>
          <Auth code="lowcode:form:publish">
            <Button
              type="link"
              size="small"
              icon={<RocketOutlined />}
              onClick={() => setPublishTarget(record)}
            >
              发布
            </Button>
          </Auth>
          <Auth code="lowcode:form:delete">
            <Popconfirm
              title={`确认删除表单“${record.name}”吗？`}
              onConfirm={() => deleteMutation.mutateAsync(record.id)}
              okText="确认"
              cancelText="取消"
            >
              <Button type="link" size="small" danger icon={<DeleteOutlined />}>
                删除
              </Button>
            </Popconfirm>
          </Auth>
        </Space>
      ),
    },
  ];

  return (
    <>
      <ProTable<LowCodeFormDto, { keyword?: string; status?: number }>
        headerTitle="低代码表单管理"
        rowKey="id"
        actionRef={actionRef}
        columns={columns}
        search={{ labelWidth: 'auto' }}
        request={async (params) => {
          const keyword =
            (params as Record<string, unknown>).name as string | undefined ??
            (params as Record<string, unknown>).code as string | undefined ??
            params.keyword;
          const result = await lowcodeFormsApi.page({
            page: params.current ?? 1,
            pageSize: params.pageSize ?? 10,
            keyword: typeof keyword === 'string' && keyword.trim() ? keyword.trim() : undefined,
            status: params.status !== undefined ? Number(params.status) : undefined,
          });
          return {
            data: result.items,
            total: result.total,
            success: true,
          };
        }}
        toolBarRender={() => [
          <Auth key="add" code="lowcode:form:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={openCreateDesigner}>
              新增表单
            </Button>
          </Auth>,
        ]}
      />

      <Drawer
        title={editingForm ? `设计表单：${editingForm.name}` : '新建低代码表单'}
        open={drawerOpen}
        onClose={() => setDrawerOpen(false)}
        width="100%"
        destroyOnHidden
        styles={{ body: { padding: 16 } }}
      >
        <FormDesigner
          key={editingForm?.id ?? 'new'}
          initialDesign={designerInitialDesign}
          saving={saveMutation.isPending}
          onSave={handleDesignerSave}
          onPublish={handleDesignerPublish}
        />
      </Drawer>

      <PublishModal
        key={publishTarget?.id ?? 'closed'}
        open={Boolean(publishTarget)}
        form={publishTarget}
        onClose={() => setPublishTarget(null)}
        onPublished={async () => {
          message.success('表单发布成功');
          setPublishTarget(null);
          await queryClient.invalidateQueries({ queryKey: ['lowcode-forms'] });
          actionRef.current?.reload();
        }}
      />
    </>
  );
}
