import { useEffect, useMemo, useState } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  KeyOutlined,
  LogoutOutlined,
  PlusOutlined,
  SearchOutlined,
} from '@ant-design/icons';
import { ProTable, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Col,
  Drawer,
  Form,
  Input,
  Modal,
  Popconfirm,
  Radio,
  Row,
  Select,
  Space,
  Spin,
  Tag,
  Tree,
  TreeSelect,
  type TreeDataNode,
} from 'antd';
import dayjs from 'dayjs';
import { http, orgApi, postApi, roleApi, userApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import type {
  OrgTreeNode,
  PageQuery,
  UserDto,
  UserSaveRequest,
} from '@/shared/api/types';

interface UserQueryParams extends PageQuery {
  status?: number;
}

interface UserFormValues {
  orgId?: string | null;
  account: string;
  password?: string;
  name: string;
  phone?: string | null;
  email?: string | null;
  status: number;
  roleIds?: string[];
  postIds?: string[];
}

interface ResetPasswordValues {
  password: string;
  confirmPassword: string;
}

type ForceLogoutClientOption = 'all' | 'web' | 'app';

interface OrgTreeSelectNode {
  title: string;
  value: string;
  children?: OrgTreeSelectNode[];
}

function filterOrgTree(nodes: readonly OrgTreeNode[], keyword: string): OrgTreeNode[] {
  const trimmed = keyword.trim().toLowerCase();
  if (!trimmed) {
    return [...nodes];
  }

  return nodes.reduce<OrgTreeNode[]>((acc, node) => {
    const matchedChildren = node.children ? filterOrgTree(node.children, trimmed) : [];
    const selfMatched =
      node.name.toLowerCase().includes(trimmed) ||
      node.code.toLowerCase().includes(trimmed);

    if (selfMatched || matchedChildren.length > 0) {
      acc.push({
        ...node,
        children: matchedChildren.length > 0 ? matchedChildren : undefined,
      });
    }
    return acc;
  }, []);
}

function toAntdTreeData(nodes: readonly OrgTreeNode[]): TreeDataNode[] {
  return nodes.map((node) => ({
    key: node.id,
    title: node.name,
    children: node.children && node.children.length > 0 ? toAntdTreeData(node.children) : undefined,
  }));
}

function toTreeSelectData(nodes: readonly OrgTreeNode[]): OrgTreeSelectNode[] {
  return nodes.map((node) => ({
    title: node.name,
    value: node.id,
    children:
      node.children && node.children.length > 0
        ? toTreeSelectData(node.children)
        : undefined,
  }));
}

function collectOrgKeys(nodes: readonly OrgTreeNode[]): string[] {
  const keys: string[] = [];
  const walk = (list: readonly OrgTreeNode[]) => {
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

export default function UsersPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const [userForm] = Form.useForm<UserFormValues>();
  const [resetPwdForm] = Form.useForm<ResetPasswordValues>();

  const [orgSearch, setOrgSearch] = useState('');
  const [selectedOrgId, setSelectedOrgId] = useState<string | undefined>(undefined);
  const [collapsedOrgIds, setCollapsedOrgIds] = useState<Set<string>>(() => new Set());

  const [queryParams, setQueryParams] = useState<UserQueryParams>({
    page: 1,
    pageSize: 10,
  });

  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingUser, setEditingUser] = useState<UserDto | null>(null);

  const [resetPwdUser, setResetPwdUser] = useState<UserDto | null>(null);
  const [forceLogoutUser, setForceLogoutUser] = useState<UserDto | null>(null);
  const [forceLogoutClient, setForceLogoutClient] = useState<ForceLogoutClientOption>('all');

  const orgTreeQuery = useQuery({
    queryKey: ['orgs', 'tree'],
    queryFn: () => orgApi.tree(),
  });

  const filteredOrgs = useMemo(
    () => filterOrgTree(orgTreeQuery.data ?? [], orgSearch),
    [orgTreeQuery.data, orgSearch],
  );

  const orgTreeData = useMemo(() => toAntdTreeData(filteredOrgs), [filteredOrgs]);
  const orgSelectData = useMemo(
    () => toTreeSelectData(orgTreeQuery.data ?? []),
    [orgTreeQuery.data],
  );

  const allVisibleOrgKeys = useMemo(() => collectOrgKeys(filteredOrgs), [filteredOrgs]);
  const expandedOrgKeys = useMemo(
    () =>
      orgSearch.trim()
        ? allVisibleOrgKeys
        : allVisibleOrgKeys.filter((id) => !collapsedOrgIds.has(id)),
    [allVisibleOrgKeys, collapsedOrgIds, orgSearch],
  );

  const usersQuery = useQuery({
    queryKey: ['users', 'page', { ...queryParams, orgId: selectedOrgId }],
    queryFn: () =>
      userApi.page({
        ...queryParams,
        orgId: selectedOrgId,
      }),
  });

  const userDetailQuery = useQuery({
    queryKey: ['users', 'detail', editingUser?.id],
    queryFn: () => userApi.get(editingUser!.id),
    enabled: drawerOpen && Boolean(editingUser?.id),
  });

  const rolesQuery = useQuery({
    queryKey: ['roles', 'all'],
    queryFn: () => roleApi.list(),
    enabled: drawerOpen,
  });

  const postsQuery = useQuery({
    queryKey: ['posts', 'all'],
    queryFn: () => postApi.list(),
    enabled: drawerOpen,
  });

  useEffect(() => {
    if (drawerOpen && editingUser && userDetailQuery.data) {
      const detail = userDetailQuery.data;
      userForm.setFieldsValue({
        orgId: detail.orgId ?? undefined,
        account: detail.account,
        name: detail.name,
        phone: detail.phone ?? '',
        email: detail.email ?? '',
        status: detail.status,
        roleIds: detail.roleIds ?? [],
        postIds: detail.postIds ?? [],
      });
    }
  }, [drawerOpen, editingUser, userDetailQuery.data, userForm]);

  const saveMutation = useMutation({
    mutationFn: async (values: UserFormValues) => {
      const payload: UserSaveRequest = {
        orgId: values.orgId || null,
        account: values.account.trim(),
        name: values.name.trim(),
        phone: values.phone?.trim() || null,
        email: values.email?.trim() || null,
        status: values.status,
        roleIds: values.roleIds ?? [],
        postIds: values.postIds ?? [],
      };
      if (!editingUser) {
        payload.password = values.password;
        return userApi.create(payload);
      }
      return userApi.update(editingUser.id, payload);
    },
    onSuccess: async () => {
      message.success(editingUser ? '用户更新成功' : '用户创建成功');
      setDrawerOpen(false);
      setEditingUser(null);
      userForm.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['users'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => userApi.remove(id),
    onSuccess: async () => {
      message.success('用户删除成功');
      await queryClient.invalidateQueries({ queryKey: ['users'] });
    },
  });

  const resetPwdMutation = useMutation({
    mutationFn: ({ id, password }: { id: string; password: string }) =>
      userApi.resetPassword(id, password),
    onSuccess: () => {
      message.success('密码重置成功');
      setResetPwdUser(null);
      resetPwdForm.resetFields();
    },
  });

  const forceLogoutMutation = useMutation({
    mutationFn: ({ id, client }: { id: string; client?: 'web' | 'app' }) =>
      http.post<void>(`/users/${id}/force-logout`, { client }),
    onSuccess: () => {
      message.success('已强制下线');
      setForceLogoutUser(null);
      setForceLogoutClient('all');
    },
  });

  const openCreateDrawer = () => {
    setEditingUser(null);
    userForm.resetFields();
    userForm.setFieldsValue({
      orgId: selectedOrgId,
      status: 1,
      roleIds: [],
      postIds: [],
    });
    setDrawerOpen(true);
  };

  const openEditDrawer = (record: UserDto) => {
    setEditingUser(record);
    userForm.resetFields();
    userForm.setFieldsValue({
      orgId: record.orgId ?? undefined,
      account: record.account,
      name: record.name,
      phone: record.phone ?? '',
      email: record.email ?? '',
      status: record.status,
      roleIds: record.roleIds ?? [],
      postIds: record.postIds ?? [],
    });
    setDrawerOpen(true);
  };

  const openResetPwdModal = (record: UserDto) => {
    setResetPwdUser(record);
    resetPwdForm.resetFields();
  };

  const openForceLogoutModal = (record: UserDto) => {
    setForceLogoutUser(record);
    setForceLogoutClient('all');
  };

  const columns: ProColumns<UserDto>[] = [
    {
      title: '关键字',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '账号 / 姓名 / 手机号',
        allowClear: true,
      },
    },
    {
      title: '账号',
      dataIndex: 'account',
      search: false,
      width: 130,
    },
    {
      title: '姓名',
      dataIndex: 'name',
      search: false,
      width: 120,
    },
    {
      title: '所属机构',
      dataIndex: 'orgName',
      search: false,
      width: 150,
      render: (_, record) => record.orgName || '-',
    },
    {
      title: '手机号',
      dataIndex: 'phone',
      search: false,
      width: 130,
      render: (_, record) => record.phone || '-',
    },
    {
      title: '邮箱',
      dataIndex: 'email',
      search: false,
      ellipsis: true,
      render: (_, record) => record.email || '-',
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 90,
      valueType: 'select',
      valueEnum: {
        1: { text: '正常', status: 'Success' },
        0: { text: '停用', status: 'Error' },
      },
      render: (_, record) => <DictTag dictCode="sys_common_status" value={record.status} />,
    },
    {
      title: '管理员',
      dataIndex: 'isTenantAdmin',
      search: false,
      width: 90,
      render: (_, record) =>
        record.isTenantAdmin ? <Tag color="blue">租户管理员</Tag> : '-',
    },
    {
      title: '创建时间',
      dataIndex: 'createdAt',
      search: false,
      width: 170,
      render: (_, record) =>
        record.createdAt ? dayjs(record.createdAt).format('YYYY-MM-DD HH:mm:ss') : '-',
    },
    {
      title: '操作',
      valueType: 'option',
      width: 260,
      render: (_, record) => [
        <Auth key="edit" code="system:user:edit">
          <Button
            type="link"
            size="small"
            icon={<EditOutlined />}
            onClick={() => openEditDrawer(record)}
          >
            编辑
          </Button>
        </Auth>,
        <Auth key="resetPwd" code="system:user:resetPwd">
          <Button
            type="link"
            size="small"
            icon={<KeyOutlined />}
            onClick={() => openResetPwdModal(record)}
          >
            重置密码
          </Button>
        </Auth>,
        <Auth key="forceLogout" code="system:user:edit">
          <Button
            type="link"
            size="small"
            icon={<LogoutOutlined />}
            onClick={() => openForceLogoutModal(record)}
          >
            强退
          </Button>
        </Auth>,
        <Auth key="delete" code="system:user:delete">
          <Popconfirm
            title="确认删除该用户？"
            description={`删除后用户「${record.name}」将无法登录`}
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

  return (
    <>
      <Row gutter={16}>
        <Col xs={24} md={7} lg={6}>
          <Card
            title="组织机构"
            size="small"
            extra={
              selectedOrgId ? (
                <Button
                  type="link"
                  size="small"
                  onClick={() => {
                    setSelectedOrgId(undefined);
                    setQueryParams((prev) => ({ ...prev, page: 1 }));
                  }}
                >
                  全部
                </Button>
              ) : null
            }
          >
            <Input
              allowClear
              prefix={<SearchOutlined />}
              placeholder="搜索机构名称或编码"
              value={orgSearch}
              onChange={(e) => setOrgSearch(e.target.value)}
              style={{ marginBottom: 12 }}
            />
            <Spin spinning={orgTreeQuery.isLoading}>
              <Tree
                blockNode
                treeData={orgTreeData}
                expandedKeys={expandedOrgKeys}
                onExpand={(keys) => {
                  const nextExpanded = new Set(keys.map(String));
                  setCollapsedOrgIds(
                    new Set(allVisibleOrgKeys.filter((id) => !nextExpanded.has(id))),
                  );
                }}
                selectedKeys={selectedOrgId ? [selectedOrgId] : []}
                onSelect={(keys) => {
                  const nextOrgId = keys.length > 0 ? String(keys[0]) : undefined;
                  setSelectedOrgId(nextOrgId);
                  setQueryParams((prev) => ({ ...prev, page: 1 }));
                }}
              />
            </Spin>
          </Card>
        </Col>
        <Col xs={24} md={17} lg={18}>
          <ProTable<UserDto>
            rowKey="id"
            headerTitle="用户管理"
            columns={columns}
            dataSource={usersQuery.data?.items ?? []}
            loading={usersQuery.isLoading || usersQuery.isFetching}
            search={{ labelWidth: 'auto' }}
            options={{
              reload: () => {
                void usersQuery.refetch();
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
              total: usersQuery.data?.total ?? 0,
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
              <Auth key="add" code="system:user:add">
                <Button type="primary" icon={<PlusOutlined />} onClick={openCreateDrawer}>
                  新建用户
                </Button>
              </Auth>,
            ]}
          />
        </Col>
      </Row>

      <Drawer
        title={editingUser ? '编辑用户' : '新建用户'}
        open={drawerOpen}
        width={520}
        destroyOnHidden
        onClose={() => {
          setDrawerOpen(false);
          setEditingUser(null);
          userForm.resetFields();
        }}
        extra={
          <Space>
            <Button
              onClick={() => {
                setDrawerOpen(false);
                setEditingUser(null);
                userForm.resetFields();
              }}
            >
              取消
            </Button>
            <Button
              type="primary"
              loading={saveMutation.isPending}
              onClick={() => userForm.submit()}
            >
              保存
            </Button>
          </Space>
        }
      >
        <Spin spinning={Boolean(editingUser) && userDetailQuery.isLoading}>
          <Form<UserFormValues>
            form={userForm}
            layout="vertical"
            onFinish={(values) => saveMutation.mutate(values)}
          >
            <Form.Item label="所属机构" name="orgId">
              <TreeSelect
                allowClear
                treeDefaultExpandAll
                treeData={orgSelectData}
                placeholder="请选择所属机构"
              />
            </Form.Item>
            <Form.Item
              label="账号"
              name="account"
              rules={[{ required: true, message: '请输入账号' }]}
            >
              <Input
                placeholder="请输入登录账号"
                maxLength={32}
                disabled={Boolean(editingUser)}
              />
            </Form.Item>
            {!editingUser && (
              <Form.Item
                label="密码"
                name="password"
                rules={[
                  { required: true, message: '请输入密码' },
                  { min: 6, message: '密码长度至少 6 位' },
                ]}
              >
                <Input.Password placeholder="请输入初始密码" />
              </Form.Item>
            )}
            <Form.Item
              label="姓名"
              name="name"
              rules={[{ required: true, message: '请输入姓名' }]}
            >
              <Input placeholder="请输入用户姓名" maxLength={32} />
            </Form.Item>
            <Form.Item label="手机号" name="phone">
              <Input placeholder="请输入手机号" maxLength={20} />
            </Form.Item>
            <Form.Item
              label="邮箱"
              name="email"
              rules={[{ type: 'email', message: '请输入正确的邮箱格式' }]}
            >
              <Input placeholder="请输入邮箱" maxLength={64} />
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
            <Form.Item label="角色" name="roleIds">
              <Select
                mode="multiple"
                allowClear
                loading={rolesQuery.isLoading}
                placeholder="请选择角色"
                options={(rolesQuery.data ?? []).map((r) => ({
                  label: r.name,
                  value: r.id,
                }))}
              />
            </Form.Item>
            <Form.Item label="岗位" name="postIds">
              <Select
                mode="multiple"
                allowClear
                loading={postsQuery.isLoading}
                placeholder="请选择岗位"
                options={(postsQuery.data ?? []).map((p) => ({
                  label: p.name,
                  value: p.id,
                }))}
              />
            </Form.Item>
          </Form>
        </Spin>
      </Drawer>

      <Modal
        title={resetPwdUser ? `重置密码 - ${resetPwdUser.name}` : '重置密码'}
        open={Boolean(resetPwdUser)}
        onCancel={() => {
          setResetPwdUser(null);
          resetPwdForm.resetFields();
        }}
        onOk={() => resetPwdForm.submit()}
        confirmLoading={resetPwdMutation.isPending}
        destroyOnHidden
      >
        <Form<ResetPasswordValues>
          form={resetPwdForm}
          layout="vertical"
          onFinish={(values) => {
            if (!resetPwdUser) {
              return;
            }
            resetPwdMutation.mutate({
              id: resetPwdUser.id,
              password: values.password,
            });
          }}
        >
          <Form.Item
            label="新密码"
            name="password"
            rules={[
              { required: true, message: '请输入新密码' },
              { min: 6, message: '密码长度至少 6 位' },
            ]}
          >
            <Input.Password placeholder="请输入新密码" />
          </Form.Item>
          <Form.Item
            label="确认新密码"
            name="confirmPassword"
            dependencies={['password']}
            rules={[
              { required: true, message: '请再次输入新密码' },
              ({ getFieldValue }) => ({
                validator(_, value) {
                  if (!value || getFieldValue('password') === value) {
                    return Promise.resolve();
                  }
                  return Promise.reject(new Error('两次输入的密码不一致'));
                },
              }),
            ]}
          >
            <Input.Password placeholder="请再次输入新密码" />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={forceLogoutUser ? `强制下线 - ${forceLogoutUser.name}` : '强制下线'}
        open={Boolean(forceLogoutUser)}
        onCancel={() => {
          setForceLogoutUser(null);
          setForceLogoutClient('all');
        }}
        onOk={() => {
          if (!forceLogoutUser) {
            return;
          }
          forceLogoutMutation.mutate({
            id: forceLogoutUser.id,
            client: forceLogoutClient === 'all' ? undefined : forceLogoutClient,
          });
        }}
        confirmLoading={forceLogoutMutation.isPending}
        okText="确认强退"
        destroyOnHidden
      >
        <Space direction="vertical" size={12} style={{ width: '100%' }}>
          <div>请选择需要强制下线的终端范围：</div>
          <Radio.Group
            value={forceLogoutClient}
            onChange={(e) => setForceLogoutClient(e.target.value as ForceLogoutClientOption)}
          >
            <Space direction="vertical">
              <Radio value="all">全部终端</Radio>
              <Radio value="web">仅 Web 端 (web)</Radio>
              <Radio value="app">仅 App 端 (app)</Radio>
            </Space>
          </Radio.Group>
        </Space>
      </Modal>
    </>
  );
}
