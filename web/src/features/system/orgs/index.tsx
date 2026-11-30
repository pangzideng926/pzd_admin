import { useMemo, useState } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  PlusOutlined,
  SubnodeOutlined,
} from '@ant-design/icons';
import { ProTable, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Radio,
  TreeSelect,
} from 'antd';
import { orgApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import type { OrgSaveRequest, OrgTreeNode } from '@/shared/api/types';

interface OrgFilterParams {
  keyword?: string;
  status?: number;
}

interface OrgFormValues {
  parentId?: string | null;
  name: string;
  code: string;
  type: number;
  sort: number;
  status: number;
}

interface OrgTreeSelectNode {
  title: string;
  value: string;
  disabled?: boolean;
  children?: OrgTreeSelectNode[];
}

function normalizeTreeNodes(nodes: readonly OrgTreeNode[]): OrgTreeNode[] {
  return nodes.map((node) => ({
    ...node,
    children:
      node.children && node.children.length > 0
        ? normalizeTreeNodes(node.children)
        : undefined,
  }));
}

function collectNodeIds(nodes: readonly OrgTreeNode[]): string[] {
  const ids: string[] = [];
  const walk = (list: readonly OrgTreeNode[]) => {
    for (const item of list) {
      ids.push(item.id);
      if (item.children && item.children.length > 0) {
        walk(item.children);
      }
    }
  };
  walk(nodes);
  return ids;
}

function collectSubtreeIds(nodes: readonly OrgTreeNode[], targetId: string): Set<string> {
  const result = new Set<string>();
  const findAndCollect = (list: readonly OrgTreeNode[]): boolean => {
    for (const item of list) {
      if (item.id === targetId) {
        for (const id of collectNodeIds([item])) {
          result.add(id);
        }
        return true;
      }
      if (item.children && findAndCollect(item.children)) {
        return true;
      }
    }
    return false;
  };
  findAndCollect(nodes);
  return result;
}

function toTreeSelectData(
  nodes: readonly OrgTreeNode[],
  disabledIds: ReadonlySet<string>,
): OrgTreeSelectNode[] {
  return nodes.map((node) => ({
    title: node.name,
    value: node.id,
    disabled: disabledIds.has(node.id),
    children:
      node.children && node.children.length > 0
        ? toTreeSelectData(node.children, disabledIds)
        : undefined,
  }));
}

export default function OrgsPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const [form] = Form.useForm<OrgFormValues>();

  const [filterParams, setFilterParams] = useState<OrgFilterParams>({});
  const [collapsedIds, setCollapsedIds] = useState<Set<string>>(() => new Set());
  const [modalOpen, setModalOpen] = useState(false);
  const [editingOrg, setEditingOrg] = useState<OrgTreeNode | null>(null);

  const orgsQuery = useQuery({
    queryKey: ['orgs', 'tree', filterParams],
    queryFn: () => orgApi.tree(filterParams),
  });

  const fullOrgsQuery = useQuery({
    queryKey: ['orgs', 'tree', 'all'],
    queryFn: () => orgApi.tree(),
    enabled: modalOpen,
  });

  const tableData = useMemo(
    () => normalizeTreeNodes(orgsQuery.data ?? []),
    [orgsQuery.data],
  );

  const allNodeIds = useMemo(() => collectNodeIds(tableData), [tableData]);
  const expandedRowKeys = useMemo(
    () => allNodeIds.filter((id) => !collapsedIds.has(id)),
    [allNodeIds, collapsedIds],
  );

  const disabledParentIds = useMemo(() => {
    if (!editingOrg) {
      return new Set<string>();
    }
    return collectSubtreeIds(fullOrgsQuery.data ?? tableData, editingOrg.id);
  }, [editingOrg, fullOrgsQuery.data, tableData]);

  const parentTreeData = useMemo(
    () => toTreeSelectData(fullOrgsQuery.data ?? tableData, disabledParentIds),
    [fullOrgsQuery.data, tableData, disabledParentIds],
  );

  const saveMutation = useMutation({
    mutationFn: async (values: OrgFormValues) => {
      const payload: OrgSaveRequest = {
        parentId: values.parentId || null,
        name: values.name.trim(),
        code: values.code.trim(),
        type: values.type,
        sort: values.sort ?? 0,
        status: values.status,
      };
      if (editingOrg) {
        return orgApi.update(editingOrg.id, payload);
      }
      return orgApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingOrg ? '机构更新成功' : '机构创建成功');
      setModalOpen(false);
      setEditingOrg(null);
      form.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['orgs'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => orgApi.remove(id),
    onSuccess: async () => {
      message.success('机构删除成功');
      await queryClient.invalidateQueries({ queryKey: ['orgs'] });
    },
  });

  const openCreateModal = (parentId?: string) => {
    setEditingOrg(null);
    form.resetFields();
    form.setFieldsValue({
      parentId: parentId || undefined,
      type: parentId ? 2 : 1,
      sort: 0,
      status: 1,
    });
    setModalOpen(true);
  };

  const openEditModal = (record: OrgTreeNode) => {
    setEditingOrg(record);
    form.resetFields();
    form.setFieldsValue({
      parentId: record.parentId && record.parentId !== '0' ? record.parentId : undefined,
      name: record.name,
      code: record.code,
      type: record.type,
      sort: record.sort,
      status: record.status,
    });
    setModalOpen(true);
  };

  const columns: ProColumns<OrgTreeNode>[] = [
    {
      title: '关键字',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '机构名称 / 编码',
        allowClear: true,
      },
    },
    {
      title: '机构名称',
      dataIndex: 'name',
      search: false,
    },
    {
      title: '机构编码',
      dataIndex: 'code',
      search: false,
      width: 160,
    },
    {
      title: '机构类型',
      dataIndex: 'type',
      search: false,
      width: 110,
      render: (_, record) => <DictTag dictCode="sys_org_type" value={record.type} />,
    },
    {
      title: '排序',
      dataIndex: 'sort',
      search: false,
      width: 80,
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
      title: '操作',
      valueType: 'option',
      width: 220,
      render: (_, record) => [
        <Auth key="addChild" code="system:org:add">
          <Button
            type="link"
            size="small"
            icon={<SubnodeOutlined />}
            onClick={() => openCreateModal(record.id)}
          >
            新增下级
          </Button>
        </Auth>,
        <Auth key="edit" code="system:org:edit">
          <Button
            type="link"
            size="small"
            icon={<EditOutlined />}
            onClick={() => openEditModal(record)}
          >
            编辑
          </Button>
        </Auth>,
        <Auth key="delete" code="system:org:delete">
          <Popconfirm
            title="确认删除该机构？"
            description="存在下级机构或用户的机构无法删除"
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
      <ProTable<OrgTreeNode>
        rowKey="id"
        headerTitle="机构管理"
        columns={columns}
        dataSource={tableData}
        loading={orgsQuery.isLoading || orgsQuery.isFetching}
        pagination={false}
        search={{ labelWidth: 'auto' }}
        expandable={{
          expandedRowKeys,
          onExpandedRowsChange: (keys) => {
            const nextExpanded = new Set(keys.map(String));
            setCollapsedIds(new Set(allNodeIds.filter((id) => !nextExpanded.has(id))));
          },
        }}
        options={{
          reload: () => {
            void orgsQuery.refetch();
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
          setFilterParams({
            keyword: nextKeyword,
            status: Number.isNaN(nextStatus) ? undefined : nextStatus,
          });
        }}
        onReset={() => {
          setFilterParams({});
        }}
        toolBarRender={() => [
          <Auth key="add" code="system:org:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={() => openCreateModal()}>
              新建机构
            </Button>
          </Auth>,
        ]}
      />

      <Modal
        title={editingOrg ? '编辑机构' : '新建机构'}
        open={modalOpen}
        onCancel={() => {
          setModalOpen(false);
          setEditingOrg(null);
          form.resetFields();
        }}
        onOk={() => form.submit()}
        confirmLoading={saveMutation.isPending}
        destroyOnHidden
      >
        <Form<OrgFormValues>
          form={form}
          layout="vertical"
          onFinish={(values) => saveMutation.mutate(values)}
        >
          <Form.Item label="上级机构" name="parentId">
            <TreeSelect
              allowClear
              treeDefaultExpandAll
              treeData={parentTreeData}
              placeholder="不选则为顶级机构"
            />
          </Form.Item>
          <Form.Item
            label="机构名称"
            name="name"
            rules={[{ required: true, message: '请输入机构名称' }]}
          >
            <Input placeholder="请输入机构名称" maxLength={64} />
          </Form.Item>
          <Form.Item
            label="机构编码"
            name="code"
            rules={[
              { required: true, message: '请输入机构编码' },
              {
                pattern: /^[a-zA-Z0-9_-]+$/,
                message: '编码只能包含字母、数字、下划线或连字符',
              },
            ]}
          >
            <Input placeholder="请输入机构编码" maxLength={32} />
          </Form.Item>
          <Form.Item
            label="机构类型"
            name="type"
            rules={[{ required: true, message: '请选择机构类型' }]}
          >
            <Radio.Group>
              <Radio value={1}>公司</Radio>
              <Radio value={2}>部门</Radio>
            </Radio.Group>
          </Form.Item>
          <Form.Item label="排序" name="sort">
            <InputNumber min={0} max={9999} style={{ width: '100%' }} />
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
        </Form>
      </Modal>
    </>
  );
}
