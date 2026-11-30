import { useMemo, useState } from 'react';
import { ExclamationCircleOutlined, RocketOutlined } from '@ant-design/icons';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  Alert,
  Button,
  List,
  Modal,
  Space,
  Spin,
  Tag,
  TreeSelect,
  Typography,
} from 'antd';
import { authApi, menuApi } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';
import {
  lowcodeFormsApi,
  type LowCodeFormDto,
  type PublishChangeItem,
} from './api';

interface MenuTreeOption {
  value: string;
  title: string;
  children?: MenuTreeOption[];
}

function mapMenuTreeOptions(nodes: MenuTreeNode[]): MenuTreeOption[] {
  const result: MenuTreeOption[] = [];
  for (const node of nodes) {
    if (node.type === MenuType.Button) continue;
    const children = node.children ? mapMenuTreeOptions(node.children) : [];
    result.push({
      value: node.id,
      title: node.title,
      ...(children.length > 0 ? { children } : {}),
    });
  }
  return result;
}

function formatChangeItem(item: PublishChangeItem | string): {
  text: string;
  destructive: boolean;
} {
  if (typeof item === 'string') {
    return { text: item, destructive: false };
  }
  const destructive = Boolean(item.destructive ?? item.isDestructive);
  const label =
    item.description ||
    item.message ||
    [item.kind ?? item.type, item.table, item.column, item.target]
      .filter(Boolean)
      .join(' · ') ||
    JSON.stringify(item);
  return { text: label, destructive };
}

export interface PublishModalProps {
  open: boolean;
  form: LowCodeFormDto | null;
  onClose: () => void;
  onPublished: () => void;
}

export function PublishModal({
  open,
  form,
  onClose,
  onPublished,
}: PublishModalProps) {
  const [parentMenuId, setParentMenuId] = useState<string | undefined>(undefined);
  const [confirmStep, setConfirmStep] = useState(false);

  const handleClose = () => {
    setConfirmStep(false);
    setParentMenuId(undefined);
    onClose();
  };

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'publish-select'],
    queryFn: () => menuApi.tree(),
    enabled: open,
  });

  const previewQuery = useQuery({
    queryKey: ['lowcode-forms', 'publish-preview', form?.id],
    queryFn: () => lowcodeFormsApi.publishPreview(form!.id),
    enabled: open && Boolean(form?.id),
    retry: false,
  });

  const publishMutation = useMutation({
    mutationFn: async (confirmDestructive: boolean) => {
      if (!form) return;
      await lowcodeFormsApi.publish(form.id, {
        parentMenuId: parentMenuId || null,
        confirmDestructive,
      });
      const me = await authApi.me();
      useAuthStore.getState().setMe(me);
    },
    onSuccess: () => {
      onPublished();
    },
  });

  const menuOptions = useMemo(
    () => mapMenuTreeOptions(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const preview = previewQuery.data;
  const hasDestructive = Boolean(preview?.hasDestructiveChanges);

  const handlePrimaryPublish = async () => {
    if (!form || !preview) return;
    if (hasDestructive && !confirmStep) {
      setConfirmStep(true);
      return;
    }
    try {
      await publishMutation.mutateAsync(hasDestructive);
    } catch {
      // Handled by http interceptor
    }
  };

  return (
    <Modal
      title={`发布表单：${form?.name ?? ''}`}
      open={open}
      onCancel={handleClose}
      width={620}
      destroyOnHidden
      footer={[
        <Button key="cancel" onClick={handleClose}>
          取消
        </Button>,
        !confirmStep ? (
          <Button
            key="publish"
            type="primary"
            icon={<RocketOutlined />}
            disabled={previewQuery.isLoading || previewQuery.isError || !preview}
            loading={publishMutation.isPending}
            onClick={handlePrimaryPublish}
          >
            {hasDestructive ? '下一步：确认有损变更' : '确认发布'}
          </Button>
        ) : (
          <Button
            key="confirm-destructive"
            type="primary"
            danger
            icon={<ExclamationCircleOutlined />}
            loading={publishMutation.isPending}
            onClick={handlePrimaryPublish}
          >
            确认执行有损发布
          </Button>
        ),
      ]}
    >
      <Space direction="vertical" style={{ width: '100%' }} size={14}>
        <div>
          <Typography.Text strong style={{ display: 'block', marginBottom: 6 }}>
            挂载父级菜单（可选，默认“低代码平台”）
          </Typography.Text>
          <TreeSelect
            allowClear
            treeDefaultExpandAll
            style={{ width: '100%' }}
            placeholder="请选择父级目录（不选则默认挂载到低代码平台下）"
            value={parentMenuId}
            onChange={(val) => setParentMenuId(val)}
            treeData={menuOptions}
            loading={menuTreeQuery.isLoading}
          />
        </div>

        <div>
          <Typography.Text strong style={{ display: 'block', marginBottom: 6 }}>
            DDL 变更预览
          </Typography.Text>

          {previewQuery.isLoading ? (
            <div style={{ textAlign: 'center', padding: 24 }}>
              <Spin />
            </div>
          ) : previewQuery.isError ? (
            <Alert
              type="error"
              showIcon
              message="获取变更预览失败，请检查表单设计校验是否通过。"
            />
          ) : preview ? (
            <>
              {hasDestructive && (
                <Alert
                  type="warning"
                  showIcon
                  style={{ marginBottom: 10 }}
                  message="检测到有损变更"
                  description="包含字段类型修改、长度/精度缩窄、约束收紧或字段/子表移除，需二次确认后才能发布。"
                />
              )}

              {preview.changes.length === 0 ? (
                <Alert
                  type="info"
                  showIcon
                  message="表结构无变更，仅更新表单版本与菜单标题。"
                />
              ) : (
                <List
                  size="small"
                  bordered
                  dataSource={preview.changes}
                  renderItem={(item) => {
                    const parsed = formatChangeItem(item);
                    return (
                      <List.Item>
                        <Space>
                          <Tag color={parsed.destructive ? 'error' : 'processing'}>
                            {parsed.destructive ? '有损变更' : '安全变更'}
                          </Tag>
                          <span>{parsed.text}</span>
                        </Space>
                      </List.Item>
                    );
                  }}
                />
              )}

              {confirmStep && hasDestructive && (
                <Alert
                  type="error"
                  showIcon
                  style={{ marginTop: 12 }}
                  message="二次确认：请确认已备份或知晓上述有损变更影响，点击下方“确认执行有损发布”继续。"
                />
              )}
            </>
          ) : null}
        </div>
      </Space>
    </Modal>
  );
}
