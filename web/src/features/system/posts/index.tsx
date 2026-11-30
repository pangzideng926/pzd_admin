import { useState } from 'react';
import { DeleteOutlined, EditOutlined, PlusOutlined } from '@ant-design/icons';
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
} from 'antd';
import dayjs from 'dayjs';
import { postApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import { DictTag } from '@/components/DictTag';
import type { PageQuery, PostDto, PostSaveRequest } from '@/shared/api/types';

interface PostFormValues {
  name: string;
  code: string;
  sort: number;
  status: number;
}

export default function PostsPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const [form] = Form.useForm<PostFormValues>();

  const [queryParams, setQueryParams] = useState<PageQuery>({
    page: 1,
    pageSize: 10,
  });

  const [modalOpen, setModalOpen] = useState(false);
  const [editingPost, setEditingPost] = useState<PostDto | null>(null);

  const postsQuery = useQuery({
    queryKey: ['posts', 'page', queryParams],
    queryFn: () => postApi.page(queryParams),
  });

  const saveMutation = useMutation({
    mutationFn: async (values: PostFormValues) => {
      const payload: PostSaveRequest = {
        name: values.name.trim(),
        code: values.code.trim(),
        sort: values.sort ?? 0,
        status: values.status,
      };
      if (editingPost) {
        return postApi.update(editingPost.id, payload);
      }
      return postApi.create(payload);
    },
    onSuccess: async () => {
      message.success(editingPost ? '岗位更新成功' : '岗位创建成功');
      setModalOpen(false);
      setEditingPost(null);
      form.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['posts'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => postApi.remove(id),
    onSuccess: async () => {
      message.success('岗位删除成功');
      await queryClient.invalidateQueries({ queryKey: ['posts'] });
    },
  });

  const openCreateModal = () => {
    setEditingPost(null);
    form.resetFields();
    form.setFieldsValue({
      sort: 0,
      status: 1,
    });
    setModalOpen(true);
  };

  const openEditModal = (record: PostDto) => {
    setEditingPost(record);
    form.resetFields();
    form.setFieldsValue({
      name: record.name,
      code: record.code,
      sort: record.sort,
      status: record.status,
    });
    setModalOpen(true);
  };

  const columns: ProColumns<PostDto>[] = [
    {
      title: '关键字',
      dataIndex: 'keyword',
      hideInTable: true,
      fieldProps: {
        placeholder: '岗位名称 / 编码',
        allowClear: true,
      },
    },
    {
      title: '岗位名称',
      dataIndex: 'name',
      search: false,
    },
    {
      title: '岗位编码',
      dataIndex: 'code',
      search: false,
      width: 160,
    },
    {
      title: '排序',
      dataIndex: 'sort',
      search: false,
      width: 90,
    },
    {
      title: '状态',
      dataIndex: 'status',
      search: false,
      width: 100,
      render: (_, record) => <DictTag dictCode="sys_common_status" value={record.status} />,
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
      width: 160,
      render: (_, record) => [
        <Auth key="edit" code="system:post:edit">
          <Button
            type="link"
            size="small"
            icon={<EditOutlined />}
            onClick={() => openEditModal(record)}
          >
            编辑
          </Button>
        </Auth>,
        <Auth key="delete" code="system:post:delete">
          <Popconfirm
            title="确认删除该岗位？"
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
      <ProTable<PostDto>
        rowKey="id"
        headerTitle="岗位管理"
        columns={columns}
        dataSource={postsQuery.data?.items ?? []}
        loading={postsQuery.isLoading || postsQuery.isFetching}
        search={{ labelWidth: 'auto' }}
        options={{
          reload: () => {
            void postsQuery.refetch();
          },
        }}
        onSubmit={(params) => {
          const nextKeyword =
            typeof params.keyword === 'string' && params.keyword.trim()
              ? params.keyword.trim()
              : undefined;
          setQueryParams({
            page: 1,
            pageSize: queryParams.pageSize ?? 10,
            keyword: nextKeyword,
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
          total: postsQuery.data?.total ?? 0,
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
          <Auth key="add" code="system:post:add">
            <Button type="primary" icon={<PlusOutlined />} onClick={openCreateModal}>
              新建岗位
            </Button>
          </Auth>,
        ]}
      />

      <Modal
        title={editingPost ? '编辑岗位' : '新建岗位'}
        open={modalOpen}
        onCancel={() => {
          setModalOpen(false);
          setEditingPost(null);
          form.resetFields();
        }}
        onOk={() => form.submit()}
        confirmLoading={saveMutation.isPending}
        destroyOnHidden
      >
        <Form<PostFormValues>
          form={form}
          layout="vertical"
          onFinish={(values) => saveMutation.mutate(values)}
        >
          <Form.Item
            label="岗位名称"
            name="name"
            rules={[{ required: true, message: '请输入岗位名称' }]}
          >
            <Input placeholder="请输入岗位名称" maxLength={64} />
          </Form.Item>
          <Form.Item
            label="岗位编码"
            name="code"
            rules={[
              { required: true, message: '请输入岗位编码' },
              {
                pattern: /^[a-zA-Z0-9_-]+$/,
                message: '编码只能包含字母、数字、下划线或连字符',
              },
            ]}
          >
            <Input placeholder="请输入岗位编码" maxLength={32} />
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
