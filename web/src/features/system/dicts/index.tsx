import { useRef, useState } from 'react';
import { DeleteOutlined, EditOutlined, PlusOutlined } from '@ant-design/icons';
import { ProTable, type ActionType, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Col,
  Empty,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Row,
  Select,
  Space,
  Switch,
  Tag,
  Typography,
} from 'antd';
import { dictApi } from '@/app/http';
import { Auth } from '@/components/Auth';
import type {
  DictDataDto,
  DictDataSaveRequest,
  DictTypeDto,
  DictTypeSaveRequest,
} from '@/shared/api/types';

interface DictTypeFormValues {
  name: string;
  code: string;
  status: boolean;
  remark?: string;
}

interface DictDataFormValues {
  label: string;
  value: string;
  color?: string;
  sort: number;
  status: boolean;
  remark?: string;
}

const TAG_COLOR_OPTIONS: Array<{ value: string; label: string }> = [
  { value: 'default', label: '默认 (default)' },
  { value: 'processing', label: '进行中 (processing)' },
  { value: 'success', label: '成功 (success)' },
  { value: 'warning', label: '警告 (warning)' },
  { value: 'error', label: '错误 (error)' },
  { value: 'blue', label: '蓝色 (blue)' },
  { value: 'cyan', label: '青色 (cyan)' },
  { value: 'green', label: '绿色 (green)' },
  { value: 'gold', label: '金色 (gold)' },
  { value: 'orange', label: '橙色 (orange)' },
  { value: 'red', label: '红色 (red)' },
  { value: 'purple', label: '紫色 (purple)' },
  { value: 'geekblue', label: '极客蓝 (geekblue)' },
  { value: 'magenta', label: '洋红 (magenta)' },
  { value: 'volcano', label: '火山红 (volcano)' },
  { value: 'lime', label: '青柠 (lime)' },
];

export default function DictsPage() {
  const { message } = App.useApp();
  const queryClient = useQueryClient();

  const typeActionRef = useRef<ActionType | undefined>(undefined);
  const itemActionRef = useRef<ActionType | undefined>(undefined);

  const [typeForm] = Form.useForm<DictTypeFormValues>();
  const [itemForm] = Form.useForm<DictDataFormValues>();

  const [selectedType, setSelectedType] = useState<DictTypeDto | null>(null);
  const [typeKeyword, setTypeKeyword] = useState('');
  const [itemKeyword, setItemKeyword] = useState('');

  const [typeModalOpen, setTypeModalOpen] = useState(false);
  const [editingType, setEditingType] = useState<DictTypeDto | null>(null);

  const [itemModalOpen, setItemModalOpen] = useState(false);
  const [editingItem, setEditingItem] = useState<DictDataDto | null>(null);

  const saveTypeMutation = useMutation({
    mutationFn: async (payload: DictTypeSaveRequest) => {
      if (editingType) {
        return dictApi.updateType(editingType.id, payload);
      }
      return dictApi.createType(payload);
    },
    onSuccess: async (saved) => {
      message.success(editingType ? '字典类型更新成功' : '字典类型创建成功');
      setTypeModalOpen(false);
      if (editingType && selectedType?.id === editingType.id) {
        setSelectedType(saved);
      }
      setEditingType(null);
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
      typeActionRef.current?.reload();
    },
  });

  const deleteTypeMutation = useMutation({
    mutationFn: (id: string) => dictApi.removeType(id),
    onSuccess: async (_data, deletedId) => {
      message.success('字典类型删除成功');
      if (selectedType?.id === deletedId) {
        setSelectedType(null);
      }
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
      typeActionRef.current?.reload();
    },
  });

  const saveItemMutation = useMutation({
    mutationFn: async (payload: DictDataSaveRequest) => {
      if (editingItem) {
        return dictApi.updateItem(editingItem.id, payload);
      }
      return dictApi.createItem(payload);
    },
    onSuccess: async () => {
      message.success(editingItem ? '字典项更新成功' : '字典项创建成功');
      setItemModalOpen(false);
      setEditingItem(null);
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
      itemActionRef.current?.reload();
    },
  });

  const deleteItemMutation = useMutation({
    mutationFn: (id: string) => dictApi.removeItem(id),
    onSuccess: async () => {
      message.success('字典项删除成功');
      await queryClient.invalidateQueries({ queryKey: ['dict'] });
      itemActionRef.current?.reload();
    },
  });

  const openCreateTypeModal = () => {
    setEditingType(null);
    typeForm.resetFields();
    typeForm.setFieldsValue({
      name: '',
      code: '',
      status: true,
      remark: '',
    });
    setTypeModalOpen(true);
  };

  const openEditTypeModal = (record: DictTypeDto) => {
    setEditingType(record);
    typeForm.setFieldsValue({
      name: record.name,
      code: record.code,
      status: record.status === 1,
      remark: record.remark ?? '',
    });
    setTypeModalOpen(true);
  };

  const handleTypeSubmit = async () => {
    let values: DictTypeFormValues;
    try {
      values = await typeForm.validateFields();
    } catch {
      return;
    }
    const payload: DictTypeSaveRequest = {
      name: values.name.trim(),
      code: values.code.trim(),
      status: values.status ? 1 : 0,
      remark: values.remark?.trim() || null,
    };
    try {
      await saveTypeMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const openCreateItemModal = () => {
    if (!selectedType) return;
    setEditingItem(null);
    itemForm.resetFields();
    itemForm.setFieldsValue({
      label: '',
      value: '',
      color: undefined,
      sort: 0,
      status: true,
      remark: '',
    });
    setItemModalOpen(true);
  };

  const openEditItemModal = (record: DictDataDto) => {
    setEditingItem(record);
    itemForm.setFieldsValue({
      label: record.label,
      value: record.value,
      color: record.color ?? undefined,
      sort: record.sort ?? 0,
      status: record.status === 1,
      remark: record.remark ?? '',
    });
    setItemModalOpen(true);
  };

  const handleItemSubmit = async () => {
    if (!selectedType) return;
    let values: DictDataFormValues;
    try {
      values = await itemForm.validateFields();
    } catch {
      return;
    }
    const payload: DictDataSaveRequest = {
      dictTypeId: selectedType.id,
      label: values.label.trim(),
      value: values.value.trim(),
      color: values.color || null,
      sort: values.sort ?? 0,
      status: values.status ? 1 : 0,
      remark: values.remark?.trim() || null,
    };
    try {
      await saveItemMutation.mutateAsync(payload);
    } catch {
      // Handled by http interceptor
    }
  };

  const typeColumns: ProColumns<DictTypeDto>[] = [
    {
      title: '字典名称',
      dataIndex: 'name',
      ellipsis: true,
      render: (_, record) => (
        <Space direction="vertical" size={0}>
          <Typography.Text strong={selectedType?.id === record.id}>
            {record.name}
          </Typography.Text>
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {record.code}
          </Typography.Text>
        </Space>
      ),
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 76,
      render: (_, record) =>
        record.status === 1 ? <Tag color="success">启用</Tag> : <Tag color="error">禁用</Tag>,
    },
    {
      title: '操作',
      valueType: 'option',
      width: 120,
      render: (_, record) => (
        <Space size={2} onClick={(e) => e.stopPropagation()}>
          <Auth code="system:dict:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEditTypeModal(record)}
            >
              编辑
            </Button>
          </Auth>
          <Auth code="system:dict:delete">
            <Popconfirm
              title={`确认删除字典类型“${record.name}”吗？`}
              onConfirm={() => deleteTypeMutation.mutateAsync(record.id)}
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

  const itemColumns: ProColumns<DictDataDto>[] = [
    {
      title: '标签',
      dataIndex: 'label',
      width: 140,
      render: (_, record) => (
        <Tag color={record.color || undefined}>{record.label}</Tag>
      ),
    },
    {
      title: '键值',
      dataIndex: 'value',
      width: 120,
      copyable: true,
    },
    {
      title: '颜色',
      dataIndex: 'color',
      width: 110,
      render: (_, record) =>
        record.color ? <Tag color={record.color}>{record.color}</Tag> : '-',
    },
    {
      title: '排序',
      dataIndex: 'sort',
      width: 75,
    },
    {
      title: '状态',
      dataIndex: 'status',
      width: 80,
      render: (_, record) =>
        record.status === 1 ? <Tag color="success">启用</Tag> : <Tag color="error">禁用</Tag>,
    },
    {
      title: '备注',
      dataIndex: 'remark',
      ellipsis: true,
      render: (_, record) => record.remark || '-',
    },
    {
      title: '操作',
      valueType: 'option',
      width: 140,
      render: (_, record) => (
        <Space size={4}>
          <Auth code="system:dict:edit">
            <Button
              type="link"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEditItemModal(record)}
            >
              编辑
            </Button>
          </Auth>
          <Auth code="system:dict:delete">
            <Popconfirm
              title={`确认删除字典项“${record.label}”吗？`}
              onConfirm={() => deleteItemMutation.mutateAsync(record.id)}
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
      <Row gutter={16}>
        <Col xs={24} lg={10}>
          <ProTable<DictTypeDto, { keyword: string }>
            headerTitle="字典类型"
            rowKey="id"
            actionRef={typeActionRef}
            params={{ keyword: typeKeyword }}
            columns={typeColumns}
            search={false}
            options={{ density: false, setting: false }}
            pagination={{ defaultPageSize: 10, size: 'small' }}
            onRow={(record) => ({
              onClick: () => {
                setSelectedType(record);
                setItemKeyword('');
              },
              style: {
                cursor: 'pointer',
                backgroundColor:
                  selectedType?.id === record.id
                    ? 'rgba(22, 119, 255, 0.08)'
                    : undefined,
              },
            })}
            request={async (params) => {
              const result = await dictApi.pageTypes({
                page: params.current ?? 1,
                pageSize: params.pageSize ?? 10,
                keyword: params.keyword.trim() || undefined,
              });
              return {
                data: result.items,
                total: result.total,
                success: true,
              };
            }}
            toolBarRender={() => [
              <Input.Search
                key="search"
                allowClear
                placeholder="搜索字典类型"
                style={{ width: 160 }}
                onSearch={(val) => setTypeKeyword(val)}
              />,
              <Auth key="add" code="system:dict:add">
                <Button type="primary" icon={<PlusOutlined />} onClick={openCreateTypeModal}>
                  新增类型
                </Button>
              </Auth>,
            ]}
          />
        </Col>

        <Col xs={24} lg={14}>
          {selectedType ? (
            <ProTable<DictDataDto, { dictTypeId: string; keyword: string }>
              headerTitle={
                <Space>
                  <span>字典数据：{selectedType.name}</span>
                  <Tag color="blue">{selectedType.code}</Tag>
                </Space>
              }
              rowKey="id"
              actionRef={itemActionRef}
              params={{ dictTypeId: selectedType.id, keyword: itemKeyword }}
              columns={itemColumns}
              search={false}
              options={{ density: false, setting: false }}
              pagination={{ defaultPageSize: 10, size: 'small' }}
              request={async (params) => {
                const result = await dictApi.pageItems(params.dictTypeId, {
                  page: params.current ?? 1,
                  pageSize: params.pageSize ?? 10,
                  keyword: params.keyword.trim() || undefined,
                });
                return {
                  data: result.items,
                  total: result.total,
                  success: true,
                };
              }}
              toolBarRender={() => [
                <Input.Search
                  key="search-items"
                  allowClear
                  placeholder="搜索标签或键值"
                  style={{ width: 170 }}
                  value={itemKeyword}
                  onChange={(e) => setItemKeyword(e.target.value)}
                  onSearch={(val) => setItemKeyword(val)}
                />,
                <Auth key="add-item" code="system:dict:add">
                  <Button type="primary" icon={<PlusOutlined />} onClick={openCreateItemModal}>
                    新增字典项
                  </Button>
                </Auth>,
              ]}
            />
          ) : (
            <Card title="字典数据">
              <Empty description="请在左侧选择一个字典类型查看字典数据" />
            </Card>
          )}
        </Col>
      </Row>

      <Modal
        title={editingType ? '编辑字典类型' : '新增字典类型'}
        open={typeModalOpen}
        onCancel={() => {
          setTypeModalOpen(false);
          setEditingType(null);
        }}
        onOk={handleTypeSubmit}
        confirmLoading={saveTypeMutation.isPending}
        destroyOnHidden
        okText="保存"
        cancelText="取消"
      >
        <Form<DictTypeFormValues> form={typeForm} layout="vertical">
          <Form.Item
            label="字典名称"
            name="name"
            rules={[{ required: true, whitespace: true, message: '请输入字典名称' }]}
          >
            <Input placeholder="例如：订单状态" maxLength={64} />
          </Form.Item>
          <Form.Item
            label="字典编码"
            name="code"
            rules={[{ required: true, whitespace: true, message: '请输入字典编码' }]}
          >
            <Input placeholder="例如：order_status" maxLength={64} />
          </Form.Item>
          <Form.Item label="状态" name="status" valuePropName="checked">
            <Switch checkedChildren="启用" unCheckedChildren="禁用" />
          </Form.Item>
          <Form.Item label="备注" name="remark">
            <Input.TextArea rows={3} placeholder="可选备注说明" maxLength={256} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={editingItem ? '编辑字典项' : '新增字典项'}
        open={itemModalOpen}
        onCancel={() => {
          setItemModalOpen(false);
          setEditingItem(null);
        }}
        onOk={handleItemSubmit}
        confirmLoading={saveItemMutation.isPending}
        destroyOnHidden
        okText="保存"
        cancelText="取消"
      >
        <Form<DictDataFormValues> form={itemForm} layout="vertical">
          <Form.Item
            label="标签名称"
            name="label"
            rules={[{ required: true, whitespace: true, message: '请输入标签名称' }]}
          >
            <Input placeholder="例如：已审核" maxLength={64} />
          </Form.Item>
          <Form.Item
            label="字典键值"
            name="value"
            rules={[{ required: true, whitespace: true, message: '请输入字典键值' }]}
          >
            <Input placeholder="例如：approved" maxLength={64} />
          </Form.Item>
          <Form.Item label="标签颜色" name="color">
            <Select
              allowClear
              placeholder="选择标签展示颜色"
              options={TAG_COLOR_OPTIONS.map((opt) => ({
                value: opt.value,
                label: <Tag color={opt.value}>{opt.label}</Tag>,
              }))}
            />
          </Form.Item>
          <Row gutter={16}>
            <Col span={12}>
              <Form.Item label="排序" name="sort">
                <InputNumber min={0} max={9999} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col span={12}>
              <Form.Item label="状态" name="status" valuePropName="checked">
                <Switch checkedChildren="启用" unCheckedChildren="禁用" />
              </Form.Item>
            </Col>
          </Row>
          <Form.Item label="备注" name="remark">
            <Input.TextArea rows={2} placeholder="可选备注说明" maxLength={256} />
          </Form.Item>
        </Form>
      </Modal>
    </>
  );
}
