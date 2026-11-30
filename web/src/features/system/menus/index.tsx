import { useEffect, useMemo, useRef, useState } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
  SubnodeOutlined,
} from '@ant-design/icons';
import { ProTable, type ActionType, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Col,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Radio,
  Row,
  Segmented,
  Select,
  Space,
  Switch,
  Tag,
  TreeSelect,
} from 'antd';
import type { DefaultOptionType } from 'antd/es/select';
import { menuApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import {
  MenuClient,
  MenuType,
  type MenuSaveRequest,
  type MenuTreeNode,
} from '@/shared/api/types';

type ClientFilter = '__all__' | MenuClient;

interface MenuFormValues {
  parentId?: string | null;
  type: MenuType;
  client: MenuClient;
  title: string;
  path?: string;
  component?: string;
  icon?: string;
  permissionCode?: string;
  sort: number;
  visible: boolean;
  keepAlive: boolean;
}

const CLIENT_FILTER_OPTIONS: Array<{ label: string; value: ClientFilter }> = [
  { label: '全部', value: '__all__' },
  { label: 'Web', value: MenuClient.Web },
  { label: 'Mobile', value: MenuClient.Mobile },
  { label: 'All', value: MenuClient.All },
];

const CLIENT_FORM_OPTIONS: Array<{ label: string; value: MenuClient }> = [
  { label: 'Web', value: MenuClient.Web },
  { label: 'Mobile', value: MenuClient.Mobile },
  { label: 'All', value: MenuClient.All },
];

const MENU_TYPE_META: Record<MenuType, { label: string; color: string }> = {
  [MenuType.Directory]: { label: '目录', color: 'geekblue' },
  [MenuType.Menu]: { label: '菜单', color: 'blue' },
  [MenuType.Button]: { label: '按钮', color: 'gold' },
};

const CLIENT_TAG_META: Record<string, { label: string; color: string }> = {
  [MenuClient.Web]: { label: 'Web', color: 'cyan' },
  [MenuClient.Mobile]: { label: 'Mobile', color: 'purple' },
  [MenuClient.All]: { label: 'All', color: 'green' },
};

function normalizeMenuTree(nodes: readonly MenuTreeNode[]): MenuTreeNode[] {
  return nodes.map((node) => ({
    ...node,
    children:
      node.children && node.children.length > 0
        ? normalizeMenuTree(node.children)
        : undefined,
  }));
}

function filterMenuTreeByKeyword(
  nodes: readonly MenuTreeNode[],
  keyword: string,
): MenuTreeNode[] {
  const q = keyword.trim().toLowerCase();
  if (!q) {
    return normalizeMenuTree(nodes);
  }
  return nodes.reduce<MenuTreeNode[]>((acc, node) => {
    const matchedSelf =
      node.title.toLowerCase().includes(q) ||
      (node.permissionCode ?? '').toLowerCase().includes(q) ||
      (node.path ?? '').toLowerCase().includes(q);
    const filteredChildren = node.children
      ? filterMenuTreeByKeyword(node.children, keyword)
      : [];
    if (matchedSelf || filteredChildren.length > 0) {
      acc.push({
        ...node,
        children: filteredChildren.length > 0 ? filteredChildren : undefined,
      });
    }
    return acc;
  }, []);
}

function collectExpandableIds(nodes: readonly MenuTreeNode[]): string[] {
  const ids: string[] = [];
  const walk = (items: readonly MenuTreeNode[]) => {
    for (const item of items) {
      if (item.children && item.children.length > 0) {
        ids.push(item.id);
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return ids;
}

function collectSubtreeIds(node: MenuTreeNode): Set<string> {
  const ids = new Set<string>([node.id]);
  const walk = (items?: readonly MenuTreeNode[]) => {
    if (!items) return;
    for (const item of items) {
      ids.add(item.id);
      walk(item.children);
    }
  };
  walk(node.children);
  return ids;
}

function findNodeById(
  nodes: readonly MenuTreeNode[],
  targetId: string,
): MenuTreeNode | null {
  for (const node of nodes) {
    if (node.id === targetId) {
      return node;
    }
    if (node.children) {
      const found = findNodeById(node.children, targetId);
      if (found) return found;
    }
  }
  return null;
}

interface ParentTreeOption extends DefaultOptionType {
  value: string;
  title: string;
  children?: ParentTreeOption[];
}

function buildParentTreeOptions(
  nodes: readonly MenuTreeNode[],
  excludedIds: Set<string>,
): ParentTreeOption[] {
  return nodes.reduce<ParentTreeOption[]>((acc, node) => {
    if (node.type === MenuType.Button || excludedIds.has(node.id)) {
      return acc;
    }
    const children = node.children
      ? buildParentTreeOptions(node.children, excludedIds)
      : [];
    acc.push({
      value: node.id,
      title: node.title,
      children: children.length > 0 ? children : undefined,
    });
    return acc;
  }, []);
}

export default function MenusPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType | undefined>(undefined);
  const [form] = Form.useForm<MenuFormValues>();

  const [clientFilter, setClientFilter] = useState<ClientFilter>('__all__');
  const [expandedRowKeys, setExpandedRowKeys] = useState<string[]>([]);
  const [allExpandableKeys, setAllExpandableKeys] = useState<string[]>([]);

  const [modalOpen, setModalOpen] = useState(false);
  const [editingMenu, setEditingMenu] = useState<MenuTreeNode | null>(null);

  const watchedType = Form.useWatch('type', form) ?? MenuType.Menu;

  const parentTreeQuery = useQuery({
    queryKey: ['menus', 'tree', 'parent-options'],
    queryFn: () => menuApi.tree(),
    enabled: modalOpen,
    staleTime: 30 * 1000,
  });

  const parentTreeData = useMemo(() => {
    const allNodes = parentTreeQuery.data ?? [];
    if (!editingMenu) {
      return buildParentTreeOptions(allNodes, new Set());
    }
    const targetNode = findNodeById(allNodes, editingMenu.id) ?? editingMenu;
    return buildParentTreeOptions(allNodes, collectSubtreeIds(targetNode));
  }, [parentTreeQuery.data, editingMenu]);

  useEffect(() => {
    if (watchedType !== MenuType.Button) {
      form.setFields([{ name: 'permissionCode', errors: [] }]);
    }
  }, [watchedType, form]);

  const saveMutation = useMutation({
    mutationFn: async (payload: MenuSaveRequest) => {
      if (editingMenu) {
        return menuApi.update(editingMenu.id, payload);
      }
      return menuApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingMenu ? '菜单更新成功' : '菜单创建成功');
      setModalOpen(false);
      setEditingMenu(null);
      await queryClient.invalidateQueries({ queryKey: ['menus'] });
      actionRef.current?.reload();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => menuApi.remove(id),
    onSuccess: async () => {
      message.success('菜单删除成功');
      await queryClient.invalidateQueries({ queryKey: ['menus'] });
      actionRef.current?.reload();
    },
  });

  const openCreateModal = () => {
    setEditingMenu(null);
    form.resetFields();
    form.setFieldsValue({
      parentId: undefined,
      type: MenuType.Menu,
      client: clientFilter === '__all__' ? MenuClient.Web : clientFilter,
      title: '',
      path: '',
      component: '',
      icon: '',
      permissionCode: '',
      sort: 0,
      visible: true,
      keepAlive: false,
    });
    setModalOpen(true);
  };

  const openCreateChildModal = (parent: MenuTreeNode) => {
    setEditingMenu(null);
    form.resetFields();
    const defaultChildType =
      parent.type === MenuType.Directory ? MenuType.Menu : MenuType.Button;
    form.setFieldsValue({
      parentId: parent.id,
      type: defaultChildType,
      client: parent.client ?? MenuClient.Web,
      title: '',
      path: '',
      component: '',
      icon: '',
      permissionCode: '',
      sort: 0,
      visible: defaultChildType !== MenuType.Button,
      keepAlive: false,
    });
    setModalOpen(true);
  };

  const openEditModal = (record: MenuTreeNode) => {
    setEditingMenu(record);
    form.setFieldsValue({
      parentId: record.parentId || undefined,
      type: record.type,
      client: record.client ?? MenuClient.Web,
      title: record.title,
      path: record.path ?? '',
      component: record.component ?? '',
      icon: record.icon ?? '',
      permissionCode: record.permissionCode ?? '',
      sort: record.sort ?? 0,
      visible: record.visible ?? true,
      keepAlive: record.keepAlive ?? false,
    });
    setModalOpen(true);
  };

  const closeModal = () => {
    setModalOpen(false);
    setEditingMenu(null);
  };

  const handleSubmit = async () => {
    let values: MenuFormValues;
    try {
      values = await form.validateFields();
    } catch {
      return;
    }
    const isButton = values.type === MenuType.Button;
    const isMenu = values.type === MenuType.Menu;

    const payload: MenuSaveRequest = {
      parentId: values.parentId || null,
      type: values.type,
      client: values.client,
      title: values.title.trim(),
      path: isButton ? null : values.path?.trim() || null,
      component: isMenu ? values.component?.trim() || null : null,
      icon: isButton ? null : values.icon?.trim() || null,
      permissionCode: values.permissionCode?.trim() || null,
      sort: values.sort ?? 0,
      visible: isButton ? false : Boolean(values.visible),
      keepAlive: isMenu ? Boolean(values.keepAlive) : false,
    };

    try {
      await saveMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const columns: ProColumns<MenuTreeNode>[] = [
    {
      title: '关键词',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '按标题、路由或权限码筛选',
      },
    },
    {
      title: '菜单名称',
      dataIndex: 'title',
      hideInSearch: true,
      width: 220,
      ellipsis: true,
    },
    {
      title: '类型',
      dataIndex: 'type',
      hideInSearch: true,
      width: 90,
      render: (_, record) => {
        const meta = MENU_TYPE_META[record.type];
        return meta ? <Tag color={meta.color}>{meta.label}</Tag> : <Tag>{record.type}</Tag>;
      },
    },
    {
      title: '终端',
      dataIndex: 'client',
      hideInSearch: true,
      width: 90,
      render: (_, record) => {
        const meta = CLIENT_TAG_META[String(record.client)] ?? {
          label: String(record.client),
          color: 'default',
        };
        return <Tag color={meta.color}>{meta.label}</Tag>;
      },
    },
    {
      title: '权限码',
      dataIndex: 'permissionCode',
      hideInSearch: true,
      width: 190,
      ellipsis: true,
      render: (_, record) =>
        record.permissionCode ? <Tag>{record.permissionCode}</Tag> : '-',
    },
    {
      title: '路由路径',
      dataIndex: 'path',
      hideInSearch: true,
      width: 180,
      ellipsis: true,
      render: (_, record) => record.path || '-',
    },
    {
      title: '组件路径',
      dataIndex: 'component',
      hideInSearch: true,
      width: 170,
      ellipsis: true,
      render: (_, record) => record.component || '-',
    },
    {
      title: '排序',
      dataIndex: 'sort',
      hideInSearch: true,
      width: 75,
    },
    {
      title: '可见',
      dataIndex: 'visible',
      hideInSearch: true,
      width: 80,
      render: (_, record) => {
        if (record.type === MenuType.Button) {
          return '-';
        }
        return record.visible ? (
          <Tag color="success">显示</Tag>
        ) : (
          <Tag color="default">隐藏</Tag>
        );
      },
    },
    {
      title: '操作',
      valueType: 'option',
      width: 230,
      render: (_, record) => (
        <Space size={4}>
          {record.type !== MenuType.Button && (
            <Auth code="system:menu:add">
              <Button
                type="link"
                size="small"
                icon={<SubnodeOutlined />}
                onClick={() => openCreateChildModal(record)}
              >
                新增下级
              </Button>
            </Auth>
          )}
          <Auth code="system:menu:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEditModal(record)}
            >
              编辑
            </Button>
          </Auth>
          <Auth code="system:menu:delete">
            <Popconfirm
              title={`确认删除“${record.title}”吗？`}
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
      <ProTable<MenuTreeNode, { clientFilter: ClientFilter; keyword?: string }>
        headerTitle={
          <Space size={16}>
            <span>菜单管理</span>
            <Segmented<ClientFilter>
              options={CLIENT_FILTER_OPTIONS}
              value={clientFilter}
              onChange={(val) => setClientFilter(val)}
            />
          </Space>
        }
        rowKey="id"
        actionRef={actionRef}
        params={{ clientFilter }}
        columns={columns}
        search={{ labelWidth: 'auto' }}
        pagination={false}
        expandable={{
          expandedRowKeys,
          onExpandedRowsChange: (keys) => setExpandedRowKeys(keys.map(String)),
        }}
        request={async (params) => {
          const query =
            params.clientFilter && params.clientFilter !== '__all__'
              ? { client: params.clientFilter }
              : undefined;
          const raw = await menuApi.tree(query);
          const tree = filterMenuTreeByKeyword(
            Array.isArray(raw) ? raw : [],
            typeof params.keyword === 'string' ? params.keyword : '',
          );
          const expandable = collectExpandableIds(tree);
          setAllExpandableKeys(expandable);
          setExpandedRowKeys(expandable);
          return {
            data: tree,
            total: tree.length,
            success: true,
          };
        }}
        toolBarRender={() => [
          <Button
            key="toggle-expand"
            onClick={() =>
              setExpandedRowKeys(
                expandedRowKeys.length > 0 ? [] : allExpandableKeys,
              )
            }
          >
            {expandedRowKeys.length > 0 ? '全部折叠' : '全部展开'}
          </Button>,
          <Auth key="add" code="system:menu:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={openCreateModal}>
              新增菜单
            </Button>
          </Auth>,
        ]}
      />

      <Modal
        title={editingMenu ? '编辑菜单' : '新增菜单'}
        open={modalOpen}
        onCancel={closeModal}
        onOk={handleSubmit}
        confirmLoading={saveMutation.isPending}
        destroyOnHidden
        width={640}
        okText="保存"
        cancelText="取消"
      >
        <Form<MenuFormValues> form={form} layout="vertical">
          <Row gutter={16}>
            <Col span={12}>
              <Form.Item
                label="菜单类型"
                name="type"
                rules={[{ required: true, message: '请选择菜单类型' }]}
              >
                <Radio.Group>
                  <Radio value={MenuType.Directory}>目录</Radio>
                  <Radio value={MenuType.Menu}>菜单</Radio>
                  <Radio value={MenuType.Button}>按钮</Radio>
                </Radio.Group>
              </Form.Item>
            </Col>
            <Col span={12}>
              <Form.Item
                label="所属终端"
                name="client"
                rules={[{ required: true, message: '请选择所属终端' }]}
              >
                <Select options={CLIENT_FORM_OPTIONS} />
              </Form.Item>
            </Col>
          </Row>

          <Form.Item label="上级菜单" name="parentId">
            <TreeSelect
              allowClear
              treeDefaultExpandAll
              placeholder="不选则为顶级菜单"
              treeData={parentTreeData}
              loading={parentTreeQuery.isLoading}
            />
          </Form.Item>

          <Row gutter={16}>
            <Col span={12}>
              <Form.Item
                label="菜单标题"
                name="title"
                rules={[{ required: true, whitespace: true, message: '请输入菜单标题' }]}
              >
                <Input placeholder="例如：角色管理" maxLength={50} />
              </Form.Item>
            </Col>
            <Col span={12}>
              <Form.Item
                label="权限码"
                name="permissionCode"
                rules={
                  watchedType === MenuType.Button
                    ? [
                        {
                          required: true,
                          whitespace: true,
                          message: '按钮类型必须填写权限码',
                        },
                      ]
                    : []
                }
              >
                <Input
                  placeholder={
                    watchedType === MenuType.Button
                      ? '必填，例如：system:role:add'
                      : '可选，例如：system:role:list'
                  }
                  maxLength={100}
                />
              </Form.Item>
            </Col>
          </Row>

          {watchedType !== MenuType.Button && (
            <Row gutter={16}>
              <Col span={12}>
                <Form.Item label="路由路径" name="path">
                  <Input placeholder="例如：/system/roles" maxLength={200} />
                </Form.Item>
              </Col>
              <Col span={12}>
                <Form.Item label="图标" name="icon">
                  <Input placeholder="例如：SafetyCertificateOutlined" maxLength={64} />
                </Form.Item>
              </Col>
            </Row>
          )}

          {watchedType === MenuType.Menu && (
            <Form.Item label="前端组件" name="component">
              <Input placeholder="例如：system/roles" maxLength={200} />
            </Form.Item>
          )}

          <Row gutter={16}>
            <Col span={8}>
              <Form.Item label="排序" name="sort">
                <InputNumber min={0} max={9999} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            {watchedType !== MenuType.Button && (
              <Col span={8}>
                <Form.Item label="是否显示" name="visible" valuePropName="checked">
                  <Switch checkedChildren="显示" unCheckedChildren="隐藏" />
                </Form.Item>
              </Col>
            )}
            {watchedType === MenuType.Menu && (
              <Col span={8}>
                <Form.Item label="页面缓存" name="keepAlive" valuePropName="checked">
                  <Switch checkedChildren="开启" unCheckedChildren="关闭" />
                </Form.Item>
              </Col>
            )}
          </Row>
        </Form>
      </Modal>
    </>
  );
}
