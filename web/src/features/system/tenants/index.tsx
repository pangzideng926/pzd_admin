import { useMemo, useRef, useState } from 'react';
import {
  ApartmentOutlined,
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
} from '@ant-design/icons';
import { ProTable, type ActionType, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  DatePicker,
  Drawer,
  Form,
  Input,
  Modal,
  Popconfirm,
  Radio,
  Space,
  Spin,
  Tree,
  type TreeDataNode,
} from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { menuApi, tenantApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import type {
  MenuTreeNode,
  PageQuery,
  TenantDto,
  TenantSaveRequest,
} from '@/shared/api/types';

interface TenantQueryParams extends PageQuery {
  status?: number;
}

interface TenantFormValues {
  name: string;
  code: string;
  status: number;
  expireAt?: Dayjs | null;
  adminAccount?: string;
  adminPassword?: string;
  adminName?: string;
}

function toMenuTreeData(nodes: readonly MenuTreeNode[]): TreeDataNode[] {
  return nodes.map((node) => ({
    key: node.id,
    title: node.title,
    children: node.children && node.children.length > 0 ? toMenuTreeData(node.children) : undefined,
  }));
}

function collectAllMenuKeys(nodes: readonly MenuTreeNode[]): string[] {
  const keys: string[] = [];
  const walk = (list: readonly MenuTreeNode[]) => {
    for (const item of list) {
      keys.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return keys;
}

/**
 * Ant Design checkable Tree auto-checks all children if a parent key is in `checkedKeys`.
 * Strip parent keys whose children are only partially selected so they render as half-checked.
 */
function splitCheckedMenuKeys(
  nodes: readonly MenuTreeNode[],
  serverIds: readonly string[],
): { checked: string[]; halfChecked: string[] } {
  const idSet = new Set(serverIds);
  const checked: string[] = [];
  const halfChecked: string[] = [];

  const visit = (node: MenuTreeNode): 'all' | 'partial' | 'none' => {
    const children = node.children ?? [];
    if (children.length === 0) {
      if (idSet.has(node.id)) {
        checked.push(node.id);
        return 'all';
      }
      return 'none';
    }

    const childStates = children.map(visit);
    const allChecked = childStates.every((s) => s === 'all');
    const anyChecked = childStates.some((s) => s !== 'none');

    if (allChecked && idSet.has(node.id)) {
      checked.push(node.id);
      return 'all';
    }
    if (anyChecked) {
      if (idSet.has(node.id)) {
        halfChecked.push(node.id);
      }
      return 'partial';
    }
    if (idSet.has(node.id)) {
      checked.push(node.id);
      return 'all';
    }
    return 'none';
  };

  for (const node of nodes) {
    visit(node);
  }
  return { checked, halfChecked };
}

export default function TenantsPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const actionRef = useRef<ActionType>(undefined);
  const [form] = Form.useForm<TenantFormValues>();

  const [queryParams, setQueryParams] = useState<TenantQueryParams>({
    page: 1,
    pageSize: 10,
  });

  const [modalOpen, setModalOpen] = useState(false);
  const [editingTenant, setEditingTenant] = useState<TenantDto | null>(null);

  const [menuDrawerOpen, setMenuDrawerOpen] = useState(false);
  const [menuTenant, setMenuTenant] = useState<TenantDto | null>(null);
  const [collapsedMenuIds, setCollapsedMenuIds] = useState<Set<string>>(() => new Set());
  const [menuSelectionOverride, setMenuSelectionOverride] = useState<{
    tenantId: string;
    checked: string[];
    halfChecked: string[];
  } | null>(null);

  const tenantsQuery = useQuery({
    queryKey: ['tenants', 'page', queryParams],
    queryFn: () => tenantApi.page(queryParams),
  });

  const menuTreeQuery = useQuery({
    queryKey: ['menus', 'tree'],
    queryFn: () => menuApi.tree(),
    enabled: menuDrawerOpen,
  });

  const tenantMenusQuery = useQuery({
    queryKey: ['tenants', menuTenant?.id, 'menus'],
    queryFn: () => tenantApi.getMenuIds(menuTenant!.id),
    enabled: menuDrawerOpen && Boolean(menuTenant?.id),
  });

  const menuTreeData = useMemo(
    () => toMenuTreeData(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const allMenuKeys = useMemo(
    () => collectAllMenuKeys(menuTreeQuery.data ?? []),
    [menuTreeQuery.data],
  );

  const expandedMenuKeys = useMemo(
    () => allMenuKeys.filter((id) => !collapsedMenuIds.has(id)),
    [allMenuKeys, collapsedMenuIds],
  );

  const serverMenuSelection = useMemo(() => {
    if (!menuDrawerOpen || !tenantMenusQuery.data) {
      return { checked: [], halfChecked: [] };
    }
    return splitCheckedMenuKeys(menuTreeQuery.data ?? [], tenantMenusQuery.data);
  }, [menuDrawerOpen, menuTreeQuery.data, tenantMenusQuery.data]);

  const activeMenuSelection =
    menuSelectionOverride && menuSelectionOverride.tenantId === menuTenant?.id
      ? menuSelectionOverride
      : serverMenuSelection;

  const saveMutation = useMutation({
    mutationFn: async (values: TenantFormValues) => {
      const payload: TenantSaveRequest = {
        name: values.name.trim(),
        code: values.code.trim(),
        status: values.status,
        expireAt: values.expireAt ? values.expireAt.toISOString() : null,
      };
      if (editingTenant) {
        return tenantApi.update(editingTenant.id, payload);
      }
      payload.adminAccount = values.adminAccount?.trim();
      payload.adminPassword = values.adminPassword;
      payload.adminName = values.adminName?.trim();
      return tenantApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingTenant ? '租户更新成功' : '租户创建成功');
      setModalOpen(false);
      setEditingTenant(null);
      form.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['tenants'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => tenantApi.remove(id),
    onSuccess: async () => {
      message.success('租户删除成功');
      await queryClient.invalidateQueries({ queryKey: ['tenants'] });
    },
  });

  const saveMenusMutation = useMutation({
    mutationFn: ({ tenantId, menuIds }: { tenantId: string; menuIds: string[] }) =>
      tenantApi.setMenus(tenantId, menuIds),
    onSuccess: async () => {
      message.success('租户可用菜单授权已保存');
      if (menuTenant) {
        await queryClient.invalidateQueries({
          queryKey: ['tenants', menuTenant.id, 'menus'],
        });
      }
      setMenuDrawerOpen(false);
      setMenuTenant(null);
      setMenuSelectionOverride(null);
    },
  });

  const openCreateModal = () => {
    setEditingTenant(null);
    form.resetFields();
    form.setFieldsValue({
      status: 1,
      expireAt: null,
    });
    setModalOpen(true);
  };

  const openEditModal = (record: TenantDto) => {
    setEditingTenant(record);
    form.resetFields();
    form.setFieldsValue({
      name: record.name,
      code: record.code,
      status: record.status,
      expireAt: record.expireAt ? dayjs(record.expireAt) : null,
    });
    setModalOpen(true);
  };

  const openMenuDrawer = (record: TenantDto) => {
    setMenuTenant(record);
    setMenuSelectionOverride(null);
    setMenuDrawerOpen(true);
  };

  const columns: ProColumns<TenantDto>[] = [
    {
      title: '关键字',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '租户名称 / 编码',
        allowClear: true,
      },
    },
    {
      title: '租户名称',
      dataIndex: 'name',
      search: false,
      ellipsis: true,
    },
    {
      title: '租户编码',
      dataIndex: 'code',
      search: false,
      width: 160,
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 100,
      valueType: 'select',
      valueEnum: {
        1: { text: '正常', status: 'Success' },
        0: { text: '停用', status: 'Error' },
      },
      render: (_, record) => <DictTag dictCode="sys_common_status" value={record.status} />,
    },
    {
      title: '到期时间',
      dataIndex: 'expireAt',
      search: false,
      width: 180,
      render: (_, record) =>
        record.expireAt ? dayjs(record.expireAt).format('YYYY-MM-DD HH:mm:ss') : '永不过期',
    },
    {
      title: '创建时间',
      dataIndex: 'createdAt',
      search: false,
      width: 180,
      render: (_, record) =>
        record.createdAt ? dayjs(record.createdAt).format('YYYY-MM-DD HH:mm:ss') : '-',
    },
    {
      title: '操作',
      valueType: 'option',
      width: 240,
      render: (_, record) => [
        <Auth key="edit" code="system:tenant:edit">
          <Button
            type="link"
            size="small"
            icon={<EditOutlined />}
            onClick={() => openEditModal(record)}
          >
            编辑
          </Button>
        </Auth>,
        <Auth key="menu" code="system:tenant:menu">
          <Button
            type="link"
            size="small"
            icon={<ApartmentOutlined />}
            onClick={() => openMenuDrawer(record)}
          >
            可用菜单授权
          </Button>
        </Auth>,
        <Auth key="delete" code="system:tenant:delete">
          <Popconfirm
            title="确认删除该租户？"
            description={`删除后租户「${record.name}」将无法使用`}
            onConfirm={() => deleteMutation.mutate(record.id)}
          >
            <Button type="link" size="small" danger icon={<DeleteOutlined />}>
              删除
            </Button>
          </Popconfirm>
        </Auth>,
      ],
    },
  ];

  const handleSaveMenus = () => {
    if (!menuTenant) {
      return;
    }
    const mergedIds = Array.from(
      new Set([...activeMenuSelection.checked, ...activeMenuSelection.halfChecked]),
    );
    saveMenusMutation.mutate({
      tenantId: menuTenant.id,
      menuIds: mergedIds,
    });
  };

  return (
    <>
      <ProTable<TenantDto>
        actionRef={actionRef}
        rowKey="id"
        headerTitle="租户管理"
        columns={columns}
        dataSource={tenantsQuery.data?.items ?? []}
        loading={tenantsQuery.isLoading || tenantsQuery.isFetching}
        search={{ labelWidth: 'auto' }}
        options={{
          reload: () => {
            void tenantsQuery.refetch();
          },
        }}
        onSubmit={(params) => {
          const nextKeyword =
            typeof params.keyword === 'string' && params.keyword.trim()
              ? params.keyword.trim()
              : undefined;
          const nextStatus =
            params.status !== undefined && params.status !== ''
              ? Number(params.status)
              : undefined;
          setQueryParams({
            page: 1,
            pageSize: queryParams.pageSize ?? 10,
            keyword: nextKeyword,
            status: Number.isNaN(nextStatus) ? undefined : nextStatus,
          });
        }}
        onReset={() => {
          setQueryParams({
            page: 1,
            pageSize: queryParams.pageSize ?? 10,
          });
        }}
        pagination={{
          current: queryParams.page ?? 1,
          pageSize: queryParams.pageSize ?? 10,
          total: tenantsQuery.data?.total ?? 0,
          showSizeChanger: true,
          onChange: (page, pageSize) => {
            setQueryParams((prev) => ({
              ...prev,
              page,
              pageSize,
            }));
          },
        }}
        toolBarRender={() => [
          <Auth key="add" code="system:tenant:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={openCreateModal}>
              新建租户
            </Button>
          </Auth>,
        ]}
      />

      <Modal
        title={editingTenant ? '编辑租户' : '新建租户'}
        open={modalOpen}
        onCancel={() => {
          setModalOpen(false);
          setEditingTenant(null);
          form.resetFields();
        }}
        onOk={() => form.submit()}
        confirmLoading={saveMutation.isPending}
        destroyOnHidden
      >
        <Form<TenantFormValues>
          form={form}
          layout="vertical"
          onFinish={(values) => saveMutation.mutate(values)}
        >
          <Form.Item
            label="租户名称"
            name="name"
            rules={[{ required: true, message: '请输入租户名称' }]}
          >
            <Input placeholder="请输入租户名称" maxLength={64} />
          </Form.Item>
          <Form.Item
            label="租户编码"
            name="code"
            rules={[
              { required: true, message: '请输入租户编码' },
              {
                pattern: /^[a-zA-Z0-9_-]+$/,
                message: '编码只能包含字母、数字、下划线或连字符',
              },
            ]}
          >
            <Input placeholder="请输入租户编码" maxLength={32} />
          </Form.Item>
          <Form.Item
            label="状态"
            name="status"
            rules={[{ required: true, message: '请选择状态' }]}
          >
            <Radio.Group>
              <Radio value={1}>正常</Radio>
              <Radio value={0}>停用</Radio>
            </Radio.Group>
          </Form.Item>
          <Form.Item label="到期时间" name="expireAt">
            <DatePicker
              showTime
              style={{ width: '100%' }}
              placeholder="留空表示永不过期"
              allowClear
            />
          </Form.Item>

          {!editingTenant && (
            <>
              <Form.Item
                label="租户管理员账号"
                name="adminAccount"
                rules={[{ required: true, message: '请输入租户管理员账号' }]}
              >
                <Input placeholder="请输入管理员登录账号" maxLength={32} />
              </Form.Item>
              <Form.Item
                label="租户管理员密码"
                name="adminPassword"
                rules={[
                  { required: true, message: '请输入租户管理员密码' },
                  { min: 6, message: '密码长度至少 6 位' },
                ]}
              >
                <Input.Password placeholder="请输入管理员初始密码" />
              </Form.Item>
              <Form.Item
                label="租户管理员姓名"
                name="adminName"
                rules={[{ required: true, message: '请输入租户管理员姓名' }]}
              >
                <Input placeholder="请输入管理员姓名" maxLength={32} />
              </Form.Item>
            </>
          )}
        </Form>
      </Modal>

      <Drawer
        title={menuTenant ? `可用菜单授权 - ${menuTenant.name}` : '可用菜单授权'}
        open={menuDrawerOpen}
        width={460}
        destroyOnHidden
        onClose={() => {
          setMenuDrawerOpen(false);
          setMenuTenant(null);
          setMenuSelectionOverride(null);
        }}
        extra={
          <Space>
            <Button
              onClick={() => {
                setMenuDrawerOpen(false);
                setMenuTenant(null);
                setMenuSelectionOverride(null);
              }}
            >
              取消
            </Button>
            <Button
              type="primary"
              loading={saveMenusMutation.isPending}
              onClick={handleSaveMenus}
            >
              保存授权
            </Button>
          </Space>
        }
      >
        <Spin spinning={menuTreeQuery.isLoading || tenantMenusQuery.isLoading}>
          <Space style={{ marginBottom: 12 }}>
            <Button
              size="small"
              onClick={() => {
                if (!menuTenant) {
                  return;
                }
                setMenuSelectionOverride({
                  tenantId: menuTenant.id,
                  checked: collectAllMenuKeys(menuTreeQuery.data ?? []),
                  halfChecked: [],
                });
              }}
            >
              全选
            </Button>
            <Button
              size="small"
              onClick={() => {
                if (!menuTenant) {
                  return;
                }
                setMenuSelectionOverride({
                  tenantId: menuTenant.id,
                  checked: [],
                  halfChecked: [],
                });
              }}
            >
              清空
            </Button>
          </Space>
          <Tree
            checkable
            treeData={menuTreeData}
            expandedKeys={expandedMenuKeys}
            onExpand={(keys) => {
              const nextExpanded = new Set(keys.map(String));
              setCollapsedMenuIds(
                new Set(allMenuKeys.filter((id) => !nextExpanded.has(id))),
              );
            }}
            checkedKeys={activeMenuSelection.checked}
            onCheck={(keys, info) => {
              if (!menuTenant) {
                return;
              }
              const nextChecked = Array.isArray(keys)
                ? keys.map(String)
                : keys.checked.map(String);
              const nextHalf = (info.halfCheckedKeys ?? []).map(String);
              setMenuSelectionOverride({
                tenantId: menuTenant.id,
                checked: nextChecked,
                halfChecked: nextHalf,
              });
            }}
          />
        </Spin>
      </Drawer>
    </>
  );
}
