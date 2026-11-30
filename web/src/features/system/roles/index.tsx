import { useEffect, useMemo, useRef, useState } from 'react';
import {
  ControlOutlined,
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
  SafetyCertificateOutlined,
} from '@ant-design/icons';
import { ProTable, type ActionType, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Drawer,
  Empty,
  Form,
  Input,
  InputNumber,
  Popconfirm,
  Select,
  Space,
  Spin,
  Switch,
  Tag,
  Tree,
  Typography,
} from 'antd';
import type { DataNode } from 'antd/es/tree';
import { http, menuApi, orgApi, roleApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import {
  DataScopeType,
  MenuType,
  type MenuTreeNode,
  type OrgTreeNode,
  type RoleDto,
  type RoleSaveRequest,
} from '@/shared/api/types';
import { FieldPermDrawer } from './FieldPermDrawer';

interface RoleFormValues {
  name: string;
  code: string;
  dataScope: DataScopeType;
  sort: number;
  status: boolean;
}

const DATA_SCOPE_OPTIONS: Array<{
  value: DataScopeType;
  label: string;
  color: string;
}> = [
  { value: DataScopeType.All, label: '全部', color: 'green' },
  { value: DataScopeType.OrgAndChildren, label: '本部门及下级', color: 'blue' },
  { value: DataScopeType.Org, label: '本部门', color: 'cyan' },
  { value: DataScopeType.Self, label: '本人', color: 'orange' },
  { value: DataScopeType.Custom, label: '自定义', color: 'purple' },
];

const DATA_SCOPE_MAP = Object.fromEntries(
  DATA_SCOPE_OPTIONS.map((item) => [item.value, item]),
) as Record<DataScopeType, { value: DataScopeType; label: string; color: string }>;

const MENU_TYPE_LABELS: Record<MenuType, { text: string; color: string }> = {
  [MenuType.Directory]: { text: '目录', color: 'geekblue' },
  [MenuType.Menu]: { text: '菜单', color: 'blue' },
  [MenuType.Button]: { text: '按钮', color: 'gold' },
};

async function fetchAvailableMenuTree(): Promise<MenuTreeNode[]> {
  try {
    const res = await http.get<MenuTreeNode[]>('/menus/tree', {
      params: { tenantAvailable: true },
    });
    if (Array.isArray(res)) {
      return res;
    }
  } catch {
    // Gracefully fall back to standard menu tree when tenantAvailable query fails
  }
  const fallback = await menuApi.tree();
  return Array.isArray(fallback) ? fallback : [];
}

function toMenuTreeData(nodes: readonly MenuTreeNode[]): DataNode[] {
  return nodes.map((node) => {
    const typeMeta = MENU_TYPE_LABELS[node.type] ?? { text: '菜单', color: 'default' };
    return {
      key: node.id,
      title: (
        <Space size={6}>
          <span>{node.title}</span>
          <Tag color={typeMeta.color} style={{ marginInlineEnd: 0 }}>
            {typeMeta.text}
          </Tag>
        </Space>
      ),
      children: node.children && node.children.length > 0 ? toMenuTreeData(node.children) : undefined,
    };
  });
}

function toOrgTreeData(nodes: readonly OrgTreeNode[]): DataNode[] {
  return nodes.map((node) => ({
    key: node.id,
    title: node.name,
    children: node.children && node.children.length > 0 ? toOrgTreeData(node.children) : undefined,
  }));
}

interface TreeIdNode {
  id: string;
  children?: readonly TreeIdNode[];
}

function collectTreeKeys(nodes: readonly TreeIdNode[]): string[] {
  const keys: string[] = [];
  const walk = (items: readonly TreeIdNode[]) => {
    for (const item of items) {
      keys.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

function isNodeFullyChecked(node: MenuTreeNode, selectedSet: Set<string>): boolean {
  if (!selectedSet.has(node.id)) {
    return false;
  }
  if (!node.children || node.children.length === 0) {
    return true;
  }
  return node.children.every((child) => isNodeFullyChecked(child, selectedSet));
}

function getDisplayCheckedMenuKeys(
  nodes: readonly MenuTreeNode[],
  selectedIds: readonly string[],
): string[] {
  const selectedSet = new Set(selectedIds);
  const result: string[] = [];
  const walk = (items: readonly MenuTreeNode[]) => {
    for (const item of items) {
      if (isNodeFullyChecked(item, selectedSet)) {
        result.push(item.id);
      }
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return result;
}

function getHalfCheckedAncestors(
  nodes: readonly MenuTreeNode[],
  checkedIds: readonly string[],
): string[] {
  const checkedSet = new Set(checkedIds);
  const halfChecked = new Set<string>();

  const walk = (item: MenuTreeNode): boolean => {
    let hasCheckedDescendant = checkedSet.has(item.id);
    if (item.children && item.children.length > 0) {
      for (const child of item.children) {
        if (walk(child)) {
          hasCheckedDescendant = true;
        }
      }
    }
    if (hasCheckedDescendant && !checkedSet.has(item.id)) {
      halfChecked.add(item.id);
    }
    return hasCheckedDescendant;
  };

  for (const node of nodes) {
    walk(node);
  }
  return Array.from(halfChecked);
}

export default function RolesPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType | undefined>(undefined);
  const [form] = Form.useForm<RoleFormValues>();

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingRole, setEditingRole] = useState<RoleDto | null>(null);
  const [fieldPermOpen, setFieldPermOpen] = useState(false);
  const [fieldPermRole, setFieldPermRole] = useState<RoleDto | null>(null);
  const [userMenuSelection, setUserMenuSelection] = useState<{
    checked: string[];
    halfChecked: string[];
  } | null>(null);
  const [userOrgKeys, setUserOrgKeys] = useState<string[] | null>(null);
  const [menuExpandedKeys, setMenuExpandedKeys] = useState<string[] | null>(null);

  const watchedDataScope = Form.useWatch('dataScope', form);
  const isCustomScope = watchedDataScope === DataScopeType.Custom;

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'tenantAvailable'],
    queryFn: fetchAvailableMenuTree,
    enabled: drawerOpen,
    staleTime: 60 * 1000,
  });

  const orgTreeQuery = useQuery({
    queryKey: ['orgs', 'tree'],
    queryFn: () => orgApi.tree(),
    enabled: drawerOpen && isCustomScope,
    staleTime: 60 * 1000,
  });

  const roleDetailQuery = useQuery({
    queryKey: ['roles', 'detail', editingRole?.id],
    queryFn: () => roleApi.get(editingRole!.id),
    enabled: drawerOpen && Boolean(editingRole?.id),
  });

  const rawMenuTree = useMemo(() => menuTreeQuery.data ?? [], [menuTreeQuery.data]);
  const rawOrgTree = useMemo(() => orgTreeQuery.data ?? [], [orgTreeQuery.data]);
  const menuTreeData = useMemo(() => toMenuTreeData(rawMenuTree), [rawMenuTree]);
  const orgTreeData = useMemo(() => toOrgTreeData(rawOrgTree), [rawOrgTree]);
  const allMenuKeys = useMemo(() => collectTreeKeys(rawMenuTree), [rawMenuTree]);
  const allOrgKeys = useMemo(() => collectTreeKeys(rawOrgTree), [rawOrgTree]);

  const effectiveMenuExpandedKeys = menuExpandedKeys ?? allMenuKeys;

  const effectiveMenuSelection = useMemo(() => {
    if (userMenuSelection) {
      return userMenuSelection;
    }
    if (!editingRole) {
      return { checked: [], halfChecked: [] };
    }
    const source = roleDetailQuery.data ?? editingRole;
    const rawMenuIds = source.menuIds ?? [];
    if (rawMenuTree.length > 0) {
      const displayChecked = getDisplayCheckedMenuKeys(rawMenuTree, rawMenuIds);
      return {
        checked: displayChecked,
        halfChecked: getHalfCheckedAncestors(rawMenuTree, displayChecked),
      };
    }
    return { checked: rawMenuIds, halfChecked: [] };
  }, [userMenuSelection, editingRole, roleDetailQuery.data, rawMenuTree]);

  const effectiveOrgKeys = useMemo(() => {
    if (userOrgKeys) {
      return userOrgKeys;
    }
    if (!editingRole) {
      return [];
    }
    const source = roleDetailQuery.data ?? editingRole;
    return source.orgIds ?? [];
  }, [userOrgKeys, editingRole, roleDetailQuery.data]);

  useEffect(() => {
    if (!drawerOpen || !roleDetailQuery.data) {
      return;
    }
    const source = roleDetailQuery.data;
    form.setFieldsValue({
      name: source.name,
      code: source.code,
      dataScope: source.dataScope,
      sort: source.sort,
      status: source.status === 1,
    });
  }, [drawerOpen, roleDetailQuery.data, form]);

  const saveMutation = useMutation({
    mutationFn: async (payload: RoleSaveRequest) => {
      if (editingRole) {
        return roleApi.update(editingRole.id, payload);
      }
      return roleApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingRole ? '角色更新成功' : '角色创建成功');
      setDrawerOpen(false);
      setEditingRole(null);
      await queryClient.invalidateQueries({ queryKey: ['roles'] });
      actionRef.current?.reload();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => roleApi.remove(id),
    onSuccess: async () => {
      message.success('角色删除成功');
      await queryClient.invalidateQueries({ queryKey: ['roles'] });
      actionRef.current?.reload();
    },
  });

  const openCreateDrawer = () => {
    setEditingRole(null);
    setUserMenuSelection(null);
    setUserOrgKeys(null);
    setMenuExpandedKeys(null);
    form.resetFields();
    form.setFieldsValue({
      name: '',
      code: '',
      dataScope: DataScopeType.All,
      sort: 0,
      status: true,
    });
    setDrawerOpen(true);
  };

  const openEditDrawer = (record: RoleDto) => {
    setEditingRole(record);
    setUserMenuSelection(null);
    setUserOrgKeys(null);
    setMenuExpandedKeys(null);
    form.setFieldsValue({
      name: record.name,
      code: record.code,
      dataScope: record.dataScope,
      sort: record.sort,
      status: record.status === 1,
    });
    setDrawerOpen(true);
  };

  const closeDrawer = () => {
    setDrawerOpen(false);
    setEditingRole(null);
  };

  const openFieldPermDrawer = (record: RoleDto) => {
    setFieldPermRole(record);
    setFieldPermOpen(true);
  };

  const closeFieldPermDrawer = () => {
    setFieldPermOpen(false);
    setFieldPermRole(null);
  };

  const handleSubmit = async () => {
    let values: RoleFormValues;
    try {
      values = await form.validateFields();
    } catch {
      return;
    }
    const menuIds = Array.from(
      new Set([...effectiveMenuSelection.checked, ...effectiveMenuSelection.halfChecked]),
    );
    const payload: RoleSaveRequest = {
      name: values.name.trim(),
      code: values.code.trim(),
      dataScope: values.dataScope,
      sort: values.sort ?? 0,
      status: values.status ? 1 : 0,
      menuIds,
      orgIds: values.dataScope === DataScopeType.Custom ? effectiveOrgKeys : [],
    };
    try {
      await saveMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const columns: ProColumns<RoleDto>[] = [
    {
      title: '关键词',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '按角色名称或编码搜索',
      },
    },
    {
      title: '角色名称',
      dataIndex: 'name',
      hideInSearch: true,
      ellipsis: true,
    },
    {
      title: '角色编码',
      dataIndex: 'code',
      hideInSearch: true,
      copyable: true,
    },
    {
      title: '数据范围',
      dataIndex: 'dataScope',
      hideInSearch: true,
      width: 150,
      render: (_, record) => {
        const meta = DATA_SCOPE_MAP[record.dataScope];
        return meta ? <Tag color={meta.color}>{meta.label}</Tag> : <Tag>{record.dataScope}</Tag>;
      },
    },
    {
      title: '排序',
      dataIndex: 'sort',
      hideInSearch: true,
      width: 90,
    },
    {
      title: '状态',
      dataIndex: 'status',
      hideInSearch: true,
      width: 100,
      render: (_, record) =>
        record.status === 1 ? <Tag color="success">启用</Tag> : <Tag color="error">禁用</Tag>,
    },
    {
      title: '创建时间',
      dataIndex: 'createdAt',
      valueType: 'dateTime',
      hideInSearch: true,
      width: 180,
    },
    {
      title: '操作',
      valueType: 'option',
      width: 240,
      render: (_, record) => (
        <Space size={4}>
          <Auth code="system:role:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEditDrawer(record)}
            >
              编辑
            </Button>
          </Auth>
          <Auth code="system:role:edit">
            <Button
              type="link"
              size="small"
              icon={<ControlOutlined />}
              onClick={() => openFieldPermDrawer(record)}
            >
              字段权限
            </Button>
          </Auth>
          <Auth code="system:role:delete">
            <Popconfirm
              title={`确认删除角色“${record.name}”吗？`}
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
      <ProTable<RoleDto>
        headerTitle="角色管理"
        rowKey="id"
        actionRef={actionRef}
        columns={columns}
        search={{ labelWidth: 'auto' }}
        pagination={{ defaultPageSize: 20, showSizeChanger: true }}
        request={async (params) => {
          const result = await roleApi.page({
            page: params.current ?? 1,
            pageSize: params.pageSize ?? 20,
            keyword: typeof params.keyword === 'string' && params.keyword.trim() ? params.keyword.trim() : undefined,
          });
          return {
            data: result.items,
            total: result.total,
            success: true,
          };
        }}
        toolBarRender={() => [
          <Auth key="add" code="system:role:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={openCreateDrawer}>
              新增角色
            </Button>
          </Auth>,
        ]}
      />

      <Drawer
        title={
          <Space>
            <SafetyCertificateOutlined />
            <span>{editingRole ? '编辑角色' : '新增角色'}</span>
          </Space>
        }
        width={560}
        open={drawerOpen}
        onClose={closeDrawer}
        destroyOnHidden
        footer={
          <Space style={{ width: '100%', justifyContent: 'flex-end' }}>
            <Button onClick={closeDrawer}>取消</Button>
            <Button type="primary" loading={saveMutation.isPending} onClick={handleSubmit}>
              保存
            </Button>
          </Space>
        }
      >
        <Spin spinning={roleDetailQuery.isFetching}>
          <Form<RoleFormValues> form={form} layout="vertical">
            <Form.Item
              label="角色名称"
              name="name"
              rules={[{ required: true, whitespace: true, message: '请输入角色名称' }]}
            >
              <Input placeholder="例如：部门主管" maxLength={50} />
            </Form.Item>

            <Form.Item
              label="角色编码"
              name="code"
              rules={[{ required: true, whitespace: true, message: '请输入角色编码' }]}
            >
              <Input placeholder="例如：dept_manager" maxLength={50} />
            </Form.Item>

            <Space size={16} style={{ display: 'flex' }} align="start">
              <Form.Item label="排序" name="sort" style={{ width: 160 }}>
                <InputNumber min={0} max={9999} style={{ width: '100%' }} />
              </Form.Item>

              <Form.Item label="状态" name="status" valuePropName="checked">
                <Switch checkedChildren="启用" unCheckedChildren="禁用" />
              </Form.Item>
            </Space>

            <Form.Item
              label="数据范围"
              name="dataScope"
              rules={[{ required: true, message: '请选择数据范围' }]}
            >
              <Select
                options={DATA_SCOPE_OPTIONS.map((item) => ({
                  value: item.value,
                  label: item.label,
                }))}
              />
            </Form.Item>

            {isCustomScope && (
              <Form.Item label="自定义机构权限">
                <div
                  style={{
                    border: '1px solid #d9d9d9',
                    borderRadius: 6,
                    padding: 12,
                    maxHeight: 240,
                    overflow: 'auto',
                  }}
                >
                  {orgTreeQuery.isLoading ? (
                    <Spin size="small" />
                  ) : orgTreeData.length === 0 ? (
                    <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="暂无机构数据" />
                  ) : (
                    <Tree
                      checkable
                      checkStrictly
                      defaultExpandAll
                      treeData={orgTreeData}
                      checkedKeys={{ checked: effectiveOrgKeys, halfChecked: [] }}
                      onCheck={(keys) => {
                        const next = Array.isArray(keys) ? keys : keys.checked;
                        setUserOrgKeys(next.map(String));
                      }}
                    />
                  )}
                </div>
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  已选机构数：{effectiveOrgKeys.length}（共 {allOrgKeys.length} 个）
                </Typography.Text>
              </Form.Item>
            )}

            <Form.Item
              label={
                <Space>
                  <span>菜单与按钮权限</span>
                  <Button
                    type="link"
                    size="small"
                    onClick={() => {
                      setUserMenuSelection({ checked: allMenuKeys, halfChecked: [] });
                    }}
                  >
                    全选
                  </Button>
                  <Button
                    type="link"
                    size="small"
                    onClick={() => {
                      setUserMenuSelection({ checked: [], halfChecked: [] });
                    }}
                  >
                    清空
                  </Button>
                  <Button
                    type="link"
                    size="small"
                    onClick={() =>
                      setMenuExpandedKeys(
                        effectiveMenuExpandedKeys.length > 0 ? [] : allMenuKeys,
                      )
                    }
                  >
                    {effectiveMenuExpandedKeys.length > 0 ? '折叠' : '展开'}
                  </Button>
                </Space>
              }
            >
              <div
                style={{
                  border: '1px solid #d9d9d9',
                  borderRadius: 6,
                  padding: 12,
                  maxHeight: 320,
                  overflow: 'auto',
                }}
              >
                {menuTreeQuery.isLoading ? (
                  <Spin size="small" />
                ) : menuTreeData.length === 0 ? (
                  <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="暂无可分配菜单" />
                ) : (
                  <Tree
                    checkable
                    treeData={menuTreeData}
                    expandedKeys={effectiveMenuExpandedKeys}
                    onExpand={(keys) => setMenuExpandedKeys(keys.map(String))}
                    checkedKeys={effectiveMenuSelection.checked}
                    onCheck={(keys, info) => {
                      const next = Array.isArray(keys) ? keys : keys.checked;
                      setUserMenuSelection({
                        checked: next.map(String),
                        halfChecked: (info.halfCheckedKeys ?? []).map(String),
                      });
                    }}
                  />
                )}
              </div>
            </Form.Item>
          </Form>
        </Spin>
      </Drawer>

      <FieldPermDrawer
        open={fieldPermOpen}
        role={fieldPermRole}
        onClose={closeFieldPermDrawer}
      />
    </>
  );
}
