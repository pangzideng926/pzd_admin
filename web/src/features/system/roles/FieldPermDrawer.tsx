import { useMemo, useState } from 'react';
import { ControlOutlined } from '@ant-design/icons';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Drawer,
  Empty,
  Form,
  Radio,
  Select,
  Space,
  Spin,
  Tag,
  Typography,
} from 'antd';
import type { RoleDto } from '@/shared/api/types';
import type { FieldPermissionMode } from '@/shared/lowcode';
import { fieldPermApi, type RoleFieldPermFieldDto } from './fieldPermApi';

export interface FieldPermDrawerProps {
  open: boolean;
  role: RoleDto | null;
  onClose: () => void;
}

const MODE_OPTIONS: Array<{ label: string; value: FieldPermissionMode }> = [
  { label: '可编辑', value: 'Editable' },
  { label: '只读', value: 'ReadOnly' },
  { label: '隐藏', value: 'Hidden' },
];

interface SelectionState {
  roleId: string | null;
  formId: string | undefined;
  draftModes: Record<string, FieldPermissionMode>;
}

export function FieldPermDrawer({ open, role, onClose }: FieldPermDrawerProps) {
  const { message } = App.useApp();
  const queryClient = useQueryClient();

  const [selection, setSelection] = useState<SelectionState>({
    roleId: null,
    formId: undefined,
    draftModes: {},
  });

  const currentRoleId = role?.id ?? null;
  const selectedFormId =
    selection.roleId === currentRoleId ? selection.formId : undefined;
  const draftModes = useMemo(
    () => (selection.roleId === currentRoleId ? selection.draftModes : {}),
    [selection.roleId, selection.draftModes, currentRoleId],
  );

  const formsQuery = useQuery({
    queryKey: ['lowcode', 'forms', 'all'],
    queryFn: () => fieldPermApi.listForms(),
    enabled: open,
    staleTime: 60 * 1000,
  });

  const fieldPermsQuery = useQuery({
    queryKey: ['roles', 'field-perms', currentRoleId, selectedFormId],
    queryFn: () => fieldPermApi.get(currentRoleId!, selectedFormId!),
    enabled: open && Boolean(currentRoleId) && Boolean(selectedFormId),
  });

  const formOptions = useMemo(
    () =>
      (formsQuery.data ?? []).map((item) => ({
        value: item.id,
        label: `${item.name} (${item.code})`,
      })),
    [formsQuery.data],
  );

  const groups = useMemo(
    () => fieldPermsQuery.data?.groups ?? [],
    [fieldPermsQuery.data],
  );

  const allFields = useMemo<RoleFieldPermFieldDto[]>(
    () => groups.flatMap((group) => group.fields),
    [groups],
  );

  const handleClose = () => {
    setSelection({ roleId: null, formId: undefined, draftModes: {} });
    onClose();
  };

  const handleFormChange = (formId: string | undefined) => {
    setSelection({
      roleId: currentRoleId,
      formId,
      draftModes: {},
    });
  };

  const handleFieldModeChange = (
    fieldPath: string,
    mode: FieldPermissionMode,
  ) => {
    setSelection((prev) => ({
      roleId: currentRoleId,
      formId: prev.roleId === currentRoleId ? prev.formId : selectedFormId,
      draftModes: {
        ...(prev.roleId === currentRoleId ? prev.draftModes : {}),
        [fieldPath]: mode,
      },
    }));
  };

  const applyBatchMode = (mode: FieldPermissionMode) => {
    const next: Record<string, FieldPermissionMode> = {};
    for (const field of allFields) {
      next[field.fieldPath] = mode;
    }
    setSelection((prev) => ({
      roleId: currentRoleId,
      formId: prev.roleId === currentRoleId ? prev.formId : selectedFormId,
      draftModes: next,
    }));
  };

  const saveMutation = useMutation({
    mutationFn: async () => {
      if (!currentRoleId || !selectedFormId) {
        return;
      }
      const items = allFields.map((field) => ({
        fieldPath: field.fieldPath,
        mode: draftModes[field.fieldPath] ?? field.mode,
      }));
      await fieldPermApi.save(currentRoleId, selectedFormId, { items });
    },
    onSuccess: async () => {
      message.success('字段权限保存成功');
      await queryClient.invalidateQueries({
        queryKey: ['roles', 'field-perms', currentRoleId, selectedFormId],
      });
      handleClose();
    },
  });

  const handleSave = async () => {
    if (!currentRoleId || !selectedFormId || allFields.length === 0) {
      return;
    }
    try {
      await saveMutation.mutateAsync();
    } catch {
      // Handled by http interceptor
    }
  };

  return (
    <Drawer
      title={
        <Space>
          <ControlOutlined />
          <span>{role ? `字段权限配置 - ${role.name}` : '字段权限配置'}</span>
        </Space>
      }
      width={680}
      open={open}
      onClose={handleClose}
      destroyOnHidden
      footer={
        <Space style={{ width: '100%', justifyContent: 'flex-end' }}>
          <Button onClick={handleClose}>取消</Button>
          <Button
            type="primary"
            loading={saveMutation.isPending}
            disabled={
              !selectedFormId ||
              fieldPermsQuery.isLoading ||
              allFields.length === 0
            }
            onClick={handleSave}
          >
            保存
          </Button>
        </Space>
      }
    >
      <Form layout="vertical">
        <Form.Item label="选择低代码表单" htmlFor="field-perm-form-select">
          <Select
            id="field-perm-form-select"
            placeholder="请选择低代码表单"
            loading={formsQuery.isLoading}
            value={selectedFormId}
            showSearch
            allowClear
            optionFilterProp="label"
            options={formOptions}
            onChange={(value) => handleFormChange(value)}
            onClear={() => handleFormChange(undefined)}
          />
        </Form.Item>
      </Form>

      {!selectedFormId ? (
        <Empty
          image={Empty.PRESENTED_IMAGE_SIMPLE}
          description="请先选择一个低代码表单"
        />
      ) : (
        <Spin spinning={fieldPermsQuery.isFetching}>
          <Space
            style={{
              width: '100%',
              justifyContent: 'space-between',
              marginBottom: 16,
            }}
            wrap
          >
            <Typography.Text type="secondary">
              共 {allFields.length} 个字段（多角色取最宽松权限：可编辑 &gt; 只读 &gt; 隐藏）
            </Typography.Text>
            <Space size={8}>
              <Button
                size="small"
                disabled={allFields.length === 0}
                onClick={() => applyBatchMode('Editable')}
              >
                全部可编辑
              </Button>
              <Button
                size="small"
                disabled={allFields.length === 0}
                onClick={() => applyBatchMode('ReadOnly')}
              >
                全部只读
              </Button>
              <Button
                size="small"
                disabled={allFields.length === 0}
                onClick={() => applyBatchMode('Hidden')}
              >
                全部隐藏
              </Button>
            </Space>
          </Space>

          {groups.length === 0 && !fieldPermsQuery.isLoading ? (
            <Empty
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description="该表单暂无配置字段"
            />
          ) : (
            groups.map((group) => (
              <Card
                key={group.tableCode}
                size="small"
                style={{ marginBottom: 12 }}
                title={
                  <Space size={8}>
                    <span>{group.tableName}</span>
                    <Tag color={group.role === 1 ? 'blue' : 'purple'}>
                      {group.role === 1 ? '主表' : '子表'}
                    </Tag>
                    <Typography.Text type="secondary" code>
                      {group.tableCode}
                    </Typography.Text>
                  </Space>
                }
              >
                {group.fields.length === 0 ? (
                  <Empty
                    image={Empty.PRESENTED_IMAGE_SIMPLE}
                    description="暂无字段"
                  />
                ) : (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                    {group.fields.map((field) => {
                      const effectiveMode =
                        draftModes[field.fieldPath] ?? field.mode;
                      return (
                        <div
                          key={field.fieldPath}
                          data-testid={`field-perm-row-${field.fieldPath}`}
                          style={{
                            display: 'flex',
                            alignItems: 'center',
                            justifyContent: 'space-between',
                            gap: 12,
                            padding: '6px 8px',
                            borderRadius: 6,
                            border: '1px solid #f0f0f0',
                          }}
                        >
                          <Space size={8} wrap>
                            <Typography.Text strong>{field.label}</Typography.Text>
                            <Typography.Text type="secondary" code>
                              {field.fieldPath}
                            </Typography.Text>
                            <Tag style={{ marginInlineEnd: 0 }}>{field.dataType}</Tag>
                          </Space>
                          <Radio.Group
                            optionType="button"
                            buttonStyle="solid"
                            size="small"
                            aria-label={`${field.label}权限`}
                            value={effectiveMode}
                            onChange={(e) =>
                              handleFieldModeChange(
                                field.fieldPath,
                                e.target.value as FieldPermissionMode,
                              )
                            }
                            options={MODE_OPTIONS}
                          />
                        </div>
                      );
                    })}
                  </div>
                )}
              </Card>
            ))
          )}
        </Spin>
      )}
    </Drawer>
  );
}
