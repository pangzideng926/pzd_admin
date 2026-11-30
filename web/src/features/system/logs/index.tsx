import { useMemo, useState } from 'react';
import { DeleteOutlined, DownloadOutlined, EyeOutlined } from '@ant-design/icons';
import { ProTable, type ProColumns } from '@ant-design/pro-components';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Button,
  Card,
  Col,
  Descriptions,
  Drawer,
  Form,
  InputNumber,
  Modal,
  Row,
  Select,
  Space,
  Spin,
  Table,
  Tabs,
  Tag,
  Typography,
} from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { useAuthStore } from '@/app/stores/authStore';
import { Auth } from '@/components/Auth';
import type { PagedResult } from '@/shared/api/types';
import { logsApi } from './api';
import type {
  AnyLogDto,
  CleanLogType,
  CleanLogsRequest,
  DiffLogDto,
  ExLogDto,
  LoginLogDto,
  LogQueryMap,
  LogRecordMap,
  LogType,
  OpLogDto,
} from './types';

const LOG_TYPE_LABELS: Record<CleanLogType, string> = {
  all: '全部日志',
  login: '登录日志',
  op: '操作日志',
  ex: '异常日志',
  diff: '数据变更日志',
};

const LOG_TABS: Array<{ key: LogType; label: string }> = [
  { key: 'login', label: '登录日志' },
  { key: 'op', label: '操作日志' },
  { key: 'ex', label: '异常日志' },
  { key: 'diff', label: '数据变更日志' },
];

const DIFF_TYPE_META: Record<string, { label: string; color: string }> = {
  Insert: { label: '新增', color: 'success' },
  Update: { label: '更新', color: 'processing' },
  Delete: { label: '删除', color: 'error' },
};

const PRE_BLOCK_STYLE: React.CSSProperties = {
  margin: 0,
  padding: 12,
  borderRadius: 6,
  backgroundColor: 'rgba(0, 0, 0, 0.04)',
  fontFamily:
    'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", "Courier New", monospace',
  fontSize: 12,
  lineHeight: 1.5,
  whiteSpace: 'pre-wrap',
  wordBreak: 'break-all',
  maxHeight: 280,
  overflow: 'auto',
};

const INLINE_PRE_STYLE: React.CSSProperties = {
  margin: 0,
  fontFamily:
    'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", "Courier New", monospace',
  fontSize: 12,
  whiteSpace: 'pre-wrap',
  wordBreak: 'break-all',
};

function formatDateTime(value?: string | null): string {
  if (!value) {
    return '-';
  }
  const parsed = dayjs(value);
  return parsed.isValid() ? parsed.format('YYYY-MM-DD HH:mm:ss') : value;
}

function formatTextSafely(value?: string | null): string {
  if (!value || !value.trim()) {
    return '-';
  }
  try {
    const parsed: unknown = JSON.parse(value);
    return JSON.stringify(parsed, null, 2);
  } catch {
    return value;
  }
}

function tryParseJsonObject(value?: string | null): Record<string, unknown> | null {
  if (!value || !value.trim()) {
    return null;
  }
  try {
    const parsed: unknown = JSON.parse(value);
    if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
    return null;
  } catch {
    return null;
  }
}

function stringifyFieldValue(value: unknown, exists: boolean): string {
  if (!exists) {
    return '(无)';
  }
  if (value === null) {
    return 'null';
  }
  if (value === undefined) {
    return 'undefined';
  }
  if (typeof value === 'string') {
    return value;
  }
  return JSON.stringify(value);
}

interface DiffFieldRow {
  key: string;
  before: string;
  after: string;
  changed: boolean;
}

function buildDiffFieldRows(
  beforeJson?: string | null,
  afterJson?: string | null,
): { canCompare: boolean; rows: DiffFieldRow[] } {
  const beforeObj = tryParseJsonObject(beforeJson);
  const afterObj = tryParseJsonObject(afterJson);
  if (!beforeObj && !afterObj) {
    return { canCompare: false, rows: [] };
  }

  const keys = Array.from(
    new Set([...Object.keys(beforeObj ?? {}), ...Object.keys(afterObj ?? {})]),
  );

  const rows = keys.map((key) => {
    const hasBefore = Boolean(beforeObj && Object.prototype.hasOwnProperty.call(beforeObj, key));
    const hasAfter = Boolean(afterObj && Object.prototype.hasOwnProperty.call(afterObj, key));
    const beforeStr = stringifyFieldValue(beforeObj?.[key], hasBefore);
    const afterStr = stringifyFieldValue(afterObj?.[key], hasAfter);
    return {
      key,
      before: beforeStr,
      after: afterStr,
      changed: hasBefore !== hasAfter || beforeStr !== afterStr,
    };
  });

  return { canCompare: true, rows };
}

function toTrimmedString(value: unknown): string | undefined {
  if (typeof value !== 'string') {
    return undefined;
  }
  const trimmed = value.trim();
  return trimmed.length > 0 ? trimmed : undefined;
}

function extractDateRange(range: unknown): { startTime?: string; endTime?: string } {
  if (!Array.isArray(range) || range.length !== 2) {
    return {};
  }
  const [start, end] = range as [Dayjs | string | undefined, Dayjs | string | undefined];
  const parseBoundary = (input: Dayjs | string | undefined): string | undefined => {
    if (!input) {
      return undefined;
    }
    if (dayjs.isDayjs(input)) {
      return input.isValid() ? input.toISOString() : undefined;
    }
    const parsed = dayjs(input);
    return parsed.isValid() ? parsed.toISOString() : undefined;
  };
  return {
    startTime: parseBoundary(start),
    endTime: parseBoundary(end),
  };
}

function buildExportParams(query: object): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(query)) {
    if (key === 'page' || key === 'pageSize' || value === undefined || value === '') {
      continue;
    }
    result[key] = value;
  }
  return result;
}

function triggerBlobDownload(blob: Blob, filename: string) {
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = filename;
  document.body.appendChild(anchor);
  anchor.click();
  document.body.removeChild(anchor);
  URL.revokeObjectURL(url);
}

function createInitialQueries(): LogQueryMap {
  return {
    login: { page: 1, pageSize: 10 },
    op: { page: 1, pageSize: 10 },
    ex: { page: 1, pageSize: 10 },
    diff: { page: 1, pageSize: 10 },
  };
}

interface DetailState {
  type: LogType;
  record: AnyLogDto;
}

function fetchLogPage(type: LogType, queries: LogQueryMap): Promise<PagedResult<AnyLogDto>> {
  switch (type) {
    case 'login':
      return logsApi.pageLogin(queries.login);
    case 'op':
      return logsApi.pageOp(queries.op);
    case 'ex':
      return logsApi.pageEx(queries.ex);
    case 'diff':
      return logsApi.pageDiff(queries.diff);
  }
}

function fetchLogDetail(type: LogType, id: string): Promise<AnyLogDto> {
  switch (type) {
    case 'login':
      return logsApi.getLogin(id);
    case 'op':
      return logsApi.getOp(id);
    case 'ex':
      return logsApi.getEx(id);
    case 'diff':
      return logsApi.getDiff(id);
  }
}

function LogDetailBody({ type, record }: { type: LogType; record: AnyLogDto }) {
  if (type === 'login') {
    const item = record as LoginLogDto;
    return (
      <Descriptions bordered column={2} size="small">
        <Descriptions.Item label="日志 ID">{item.id}</Descriptions.Item>
        <Descriptions.Item label="租户编码">{item.tenantCode || '-'}</Descriptions.Item>
        <Descriptions.Item label="登录账号">{item.account}</Descriptions.Item>
        <Descriptions.Item label="终端">{item.client || '-'}</Descriptions.Item>
        <Descriptions.Item label="登录结果">
          <Tag color={item.success ? 'success' : 'error'}>
            {item.success ? '成功' : '失败'}
          </Tag>
        </Descriptions.Item>
        <Descriptions.Item label="IP 地址">{item.ip || '-'}</Descriptions.Item>
        <Descriptions.Item label="登录时间" span={2}>
          {formatDateTime(item.createdAt)}
        </Descriptions.Item>
        <Descriptions.Item label="失败原因" span={2}>
          {item.failReason || '-'}
        </Descriptions.Item>
        <Descriptions.Item label="User-Agent" span={2}>
          <Typography.Text style={{ wordBreak: 'break-all' }}>
            {item.userAgent || '-'}
          </Typography.Text>
        </Descriptions.Item>
      </Descriptions>
    );
  }

  if (type === 'op') {
    const item = record as OpLogDto;
    const isOk = item.resultCode === 200 || item.resultCode === 0;
    return (
      <Space direction="vertical" size="middle" style={{ width: '100%' }}>
        <Descriptions bordered column={2} size="small">
          <Descriptions.Item label="日志 ID">{item.id}</Descriptions.Item>
          <Descriptions.Item label="模块">{item.module}</Descriptions.Item>
          <Descriptions.Item label="动作">{item.action}</Descriptions.Item>
          <Descriptions.Item label="请求方法">
            <Tag>{item.method}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label="请求路径" span={2}>
            <Typography.Text code>{item.url}</Typography.Text>
          </Descriptions.Item>
          <Descriptions.Item label="结果状态码">
            <Tag color={isOk ? 'success' : 'error'}>{item.resultCode}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label="耗时">{item.elapsedMs} ms</Descriptions.Item>
          <Descriptions.Item label="操作账号">{item.operatorAccount || '-'}</Descriptions.Item>
          <Descriptions.Item label="操作人 ID">{item.operatorId || '-'}</Descriptions.Item>
          <Descriptions.Item label="IP 地址">{item.ip || '-'}</Descriptions.Item>
          <Descriptions.Item label="操作时间">{formatDateTime(item.createdAt)}</Descriptions.Item>
          <Descriptions.Item label="User-Agent" span={2}>
            <Typography.Text style={{ wordBreak: 'break-all' }}>
              {item.userAgent || '-'}
            </Typography.Text>
          </Descriptions.Item>
        </Descriptions>

        <div>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            请求参数
          </Typography.Title>
          <pre data-testid="log-request-params" style={PRE_BLOCK_STYLE}>
            {formatTextSafely(item.requestParams)}
          </pre>
        </div>
      </Space>
    );
  }

  if (type === 'ex') {
    const item = record as ExLogDto;
    return (
      <Space direction="vertical" size="middle" style={{ width: '100%' }}>
        <Descriptions bordered column={2} size="small">
          <Descriptions.Item label="日志 ID">{item.id}</Descriptions.Item>
          <Descriptions.Item label="异常类型">
            <Tag color="error">{item.exceptionType}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label="请求方法">
            <Tag>{item.method}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label="用户 ID">{item.userId || '-'}</Descriptions.Item>
          <Descriptions.Item label="请求路径" span={2}>
            <Typography.Text code>{item.url}</Typography.Text>
          </Descriptions.Item>
          <Descriptions.Item label="IP 地址">{item.ip || '-'}</Descriptions.Item>
          <Descriptions.Item label="发生时间">{formatDateTime(item.createdAt)}</Descriptions.Item>
          <Descriptions.Item label="TraceId" span={2}>
            <pre data-testid="ex-trace-id" style={INLINE_PRE_STYLE}>
              {item.traceId || '-'}
            </pre>
          </Descriptions.Item>
          <Descriptions.Item label="异常信息" span={2}>
            {item.message}
          </Descriptions.Item>
        </Descriptions>

        <div>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            请求参数
          </Typography.Title>
          <pre data-testid="log-request-params" style={PRE_BLOCK_STYLE}>
            {formatTextSafely(item.requestParams)}
          </pre>
        </div>

        <div>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            异常堆栈
          </Typography.Title>
          <pre data-testid="ex-stack-trace" style={PRE_BLOCK_STYLE}>
            {item.stackTrace || '-'}
          </pre>
        </div>
      </Space>
    );
  }

  const item = record as DiffLogDto;
  const diffMeta = DIFF_TYPE_META[item.diffType] ?? { label: item.diffType, color: 'default' };
  const diffComparison = buildDiffFieldRows(item.beforeJson, item.afterJson);

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Descriptions bordered column={2} size="small">
        <Descriptions.Item label="日志 ID">{item.id}</Descriptions.Item>
        <Descriptions.Item label="变更类型">
          <Tag color={diffMeta.color}>{diffMeta.label}</Tag>
        </Descriptions.Item>
        <Descriptions.Item label="数据表">{item.tableName}</Descriptions.Item>
        <Descriptions.Item label="主键值">{item.primaryKey}</Descriptions.Item>
        <Descriptions.Item label="操作账号">{item.operatorAccount || '-'}</Descriptions.Item>
        <Descriptions.Item label="操作人 ID">{item.operatorId || '-'}</Descriptions.Item>
        <Descriptions.Item label="变更时间" span={2}>
          {formatDateTime(item.createdAt)}
        </Descriptions.Item>
      </Descriptions>

      {diffComparison.canCompare && (
        <div>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            字段变更对比
          </Typography.Title>
          <Table<DiffFieldRow>
            rowKey="key"
            size="small"
            pagination={false}
            dataSource={diffComparison.rows}
            columns={[
              {
                title: '字段',
                dataIndex: 'key',
                width: 140,
                render: (val: string, row) => (
                  <Space size={4}>
                    <Typography.Text strong={row.changed}>{val}</Typography.Text>
                    {row.changed && <Tag color="warning">已变更</Tag>}
                  </Space>
                ),
              },
              {
                title: '变更前',
                dataIndex: 'before',
                render: (val: string) => (
                  <Typography.Text
                    type="secondary"
                    style={{ wordBreak: 'break-all', fontFamily: 'monospace' }}
                  >
                    {val}
                  </Typography.Text>
                ),
              },
              {
                title: '变更后',
                dataIndex: 'after',
                render: (val: string, row) => (
                  <Typography.Text
                    strong={row.changed}
                    style={{ wordBreak: 'break-all', fontFamily: 'monospace' }}
                  >
                    {val}
                  </Typography.Text>
                ),
              },
            ]}
          />
        </div>
      )}

      <Row gutter={12}>
        <Col span={12}>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            变更前 JSON
          </Typography.Title>
          <pre data-testid="diff-before-json" style={PRE_BLOCK_STYLE}>
            {formatTextSafely(item.beforeJson)}
          </pre>
        </Col>
        <Col span={12}>
          <Typography.Title level={5} style={{ marginBottom: 8 }}>
            变更后 JSON
          </Typography.Title>
          <pre data-testid="diff-after-json" style={PRE_BLOCK_STYLE}>
            {formatTextSafely(item.afterJson)}
          </pre>
        </Col>
      </Row>
    </Space>
  );
}

export default function LogsPage() {
  const { message, modal } = App.useApp();
  const queryClient = useQueryClient();
  const user = useAuthStore((s) => s.user);
  const [cleanForm] = Form.useForm<CleanLogsRequest>();

  const [activeTab, setActiveTab] = useState<LogType>('login');
  const [tabQueries, setTabQueries] = useState<LogQueryMap>(createInitialQueries);
  const [detailState, setDetailState] = useState<DetailState | null>(null);
  const [cleanModalOpen, setCleanModalOpen] = useState(false);

  const currentQuery = tabQueries[activeTab];

  const logsQuery = useQuery({
    queryKey: ['logs', activeTab, currentQuery],
    queryFn: () => fetchLogPage(activeTab, tabQueries),
  });

  const detailQuery = useQuery({
    queryKey: ['logs', 'detail', detailState?.type, detailState?.record.id],
    queryFn: () => fetchLogDetail(detailState!.type, detailState!.record.id),
    enabled: Boolean(detailState),
  });

  const exportMutation = useMutation({
    mutationFn: async () => {
      const exportParams = buildExportParams(currentQuery);
      return logsApi.exportLogs(activeTab, exportParams);
    },
    onSuccess: (blob) => {
      const filename = `logs-${activeTab}-${dayjs().format('YYYYMMDDHHmmss')}.csv`;
      triggerBlobDownload(blob, filename);
      message.success('日志导出成功');
    },
  });

  const cleanMutation = useMutation({
    mutationFn: (payload: CleanLogsRequest) => logsApi.cleanLogs(payload),
    onSuccess: async (res) => {
      message.success(`清理完成，共删除 ${res.deletedCount} 条日志`);
      setCleanModalOpen(false);
      cleanForm.resetFields();
      await queryClient.invalidateQueries({ queryKey: ['logs'] });
    },
  });

  const openCleanModal = () => {
    cleanForm.resetFields();
    cleanForm.setFieldsValue({
      logType: activeTab,
      retainDays: 30,
    });
    setCleanModalOpen(true);
  };

  const handleCleanSubmit = (values: CleanLogsRequest) => {
    const label = LOG_TYPE_LABELS[values.logType] ?? values.logType;
    modal.confirm({
      title: '确认清理历史日志？',
      content: `即将清理「${label}」中保留 ${values.retainDays} 天以前的日志，该操作不可恢复，是否继续？`,
      okText: '确认清理',
      cancelText: '取消',
      okButtonProps: { danger: true },
      onOk: async () => {
        await cleanMutation.mutateAsync({
          logType: values.logType,
          retainDays: Number(values.retainDays),
        });
      },
    });
  };

  const openDetailDrawer = <T extends LogType>(type: T, record: LogRecordMap[T]) => {
    setDetailState({ type, record });
  };

  const loginColumns = useMemo<ProColumns<LoginLogDto>[]>(
    () => [
      {
        title: '关键字',
        dataIndex: 'keyword',
        hideInTable: true,
        fieldProps: { placeholder: '账号 / IP / 租户编码', allowClear: true },
      },
      {
        title: '登录账号',
        dataIndex: 'account',
        search: false,
        width: 150,
      },
      {
        title: '租户编码',
        dataIndex: 'tenantCode',
        search: false,
        width: 130,
        renderText: (val) => val || '-',
      },
      {
        title: '终端',
        dataIndex: 'client',
        search: false,
        width: 90,
        renderText: (val) => val || '-',
      },
      {
        title: '登录结果',
        dataIndex: 'success',
        width: 110,
        valueType: 'select',
        valueEnum: {
          true: { text: '成功', status: 'Success' },
          false: { text: '失败', status: 'Error' },
        },
        render: (_, record) => (
          <Tag color={record.success ? 'success' : 'error'}>
            {record.success ? '成功' : '失败'}
          </Tag>
        ),
      },
      {
        title: '失败原因',
        dataIndex: 'failReason',
        search: false,
        ellipsis: true,
        renderText: (val) => val || '-',
      },
      {
        title: 'IP 地址',
        dataIndex: 'ip',
        search: false,
        width: 140,
        renderText: (val) => val || '-',
      },
      {
        title: '时间范围',
        dataIndex: 'createdRange',
        valueType: 'dateTimeRange',
        hideInTable: true,
      },
      {
        title: '登录时间',
        dataIndex: 'createdAt',
        search: false,
        width: 180,
        render: (_, record) => formatDateTime(record.createdAt),
      },
      {
        title: '操作',
        valueType: 'option',
        width: 90,
        render: (_, record) => [
          <Button
            key="detail"
            type="link"
            size="small"
            icon={<EyeOutlined />}
            onClick={() => openDetailDrawer('login', record)}
          >
            详情
          </Button>,
        ],
      },
    ],
    [],
  );

  const opColumns = useMemo<ProColumns<OpLogDto>[]>(
    () => [
      {
        title: '关键字',
        dataIndex: 'keyword',
        hideInTable: true,
        fieldProps: { placeholder: '模块 / 动作 / URL / 操作人', allowClear: true },
      },
      {
        title: '模块',
        dataIndex: 'module',
        width: 130,
      },
      {
        title: '动作',
        dataIndex: 'action',
        search: false,
        width: 140,
      },
      {
        title: '方法',
        dataIndex: 'method',
        search: false,
        width: 90,
        render: (_, record) => <Tag>{record.method}</Tag>,
      },
      {
        title: '请求路径',
        dataIndex: 'url',
        search: false,
        ellipsis: true,
      },
      {
        title: '结果码',
        dataIndex: 'resultCode',
        width: 100,
        valueType: 'select',
        valueEnum: {
          200: { text: '200 成功' },
          400: { text: '400 参数错误' },
          403: { text: '403 无权限' },
          500: { text: '500 服务端异常' },
        },
        render: (_, record) => {
          const isOk = record.resultCode === 200 || record.resultCode === 0;
          return <Tag color={isOk ? 'success' : 'error'}>{record.resultCode}</Tag>;
        },
      },
      {
        title: '耗时(ms)',
        dataIndex: 'elapsedMs',
        search: false,
        width: 100,
      },
      {
        title: '操作人',
        dataIndex: 'operatorAccount',
        search: false,
        width: 120,
        renderText: (val) => val || '-',
      },
      {
        title: '时间范围',
        dataIndex: 'createdRange',
        valueType: 'dateTimeRange',
        hideInTable: true,
      },
      {
        title: '操作时间',
        dataIndex: 'createdAt',
        search: false,
        width: 180,
        render: (_, record) => formatDateTime(record.createdAt),
      },
      {
        title: '操作',
        valueType: 'option',
        width: 90,
        render: (_, record) => [
          <Button
            key="detail"
            type="link"
            size="small"
            icon={<EyeOutlined />}
            onClick={() => openDetailDrawer('op', record)}
          >
            详情
          </Button>,
        ],
      },
    ],
    [],
  );

  const exColumns = useMemo<ProColumns<ExLogDto>[]>(
    () => [
      {
        title: '关键字',
        dataIndex: 'keyword',
        hideInTable: true,
        fieldProps: { placeholder: '异常类型 / 信息 / URL / TraceId', allowClear: true },
      },
      {
        title: '异常类型',
        dataIndex: 'exceptionType',
        width: 180,
        ellipsis: true,
        render: (_, record) => <Tag color="error">{record.exceptionType}</Tag>,
      },
      {
        title: '异常信息',
        dataIndex: 'message',
        search: false,
        ellipsis: true,
      },
      {
        title: '方法',
        dataIndex: 'method',
        search: false,
        width: 85,
        render: (_, record) => <Tag>{record.method}</Tag>,
      },
      {
        title: '请求路径',
        dataIndex: 'url',
        search: false,
        ellipsis: true,
      },
      {
        title: 'TraceId',
        dataIndex: 'traceId',
        width: 160,
        ellipsis: true,
        renderText: (val) => val || '-',
      },
      {
        title: 'IP 地址',
        dataIndex: 'ip',
        search: false,
        width: 130,
        renderText: (val) => val || '-',
      },
      {
        title: '时间范围',
        dataIndex: 'createdRange',
        valueType: 'dateTimeRange',
        hideInTable: true,
      },
      {
        title: '发生时间',
        dataIndex: 'createdAt',
        search: false,
        width: 180,
        render: (_, record) => formatDateTime(record.createdAt),
      },
      {
        title: '操作',
        valueType: 'option',
        width: 90,
        render: (_, record) => [
          <Button
            key="detail"
            type="link"
            size="small"
            icon={<EyeOutlined />}
            onClick={() => openDetailDrawer('ex', record)}
          >
            详情
          </Button>,
        ],
      },
    ],
    [],
  );

  const diffColumns = useMemo<ProColumns<DiffLogDto>[]>(
    () => [
      {
        title: '关键字',
        dataIndex: 'keyword',
        hideInTable: true,
        fieldProps: { placeholder: '表名 / 主键 / 操作人', allowClear: true },
      },
      {
        title: '数据表',
        dataIndex: 'tableName',
        width: 160,
      },
      {
        title: '主键值',
        dataIndex: 'primaryKey',
        search: false,
        width: 160,
        ellipsis: true,
      },
      {
        title: '变更类型',
        dataIndex: 'diffType',
        width: 110,
        valueType: 'select',
        valueEnum: {
          Insert: { text: '新增', status: 'Success' },
          Update: { text: '更新', status: 'Processing' },
          Delete: { text: '删除', status: 'Error' },
        },
        render: (_, record) => {
          const meta = DIFF_TYPE_META[record.diffType] ?? {
            label: record.diffType,
            color: 'default',
          };
          return <Tag color={meta.color}>{meta.label}</Tag>;
        },
      },
      {
        title: '操作人',
        dataIndex: 'operatorAccount',
        search: false,
        width: 130,
        renderText: (val) => val || '-',
      },
      {
        title: '时间范围',
        dataIndex: 'createdRange',
        valueType: 'dateTimeRange',
        hideInTable: true,
      },
      {
        title: '变更时间',
        dataIndex: 'createdAt',
        search: false,
        width: 180,
        render: (_, record) => formatDateTime(record.createdAt),
      },
      {
        title: '操作',
        valueType: 'option',
        width: 90,
        render: (_, record) => [
          <Button
            key="detail"
            type="link"
            size="small"
            icon={<EyeOutlined />}
            onClick={() => openDetailDrawer('diff', record)}
          >
            详情
          </Button>,
        ],
      },
    ],
    [],
  );

  const handleSubmit = (params: Record<string, unknown>) => {
    const keyword = toTrimmedString(params.keyword);
    const { startTime, endTime } = extractDateRange(params.createdRange);
    const pageSize = currentQuery.pageSize ?? 10;

    setTabQueries((prev) => {
      if (activeTab === 'login') {
        const rawSuccess = params.success;
        const success =
          rawSuccess === true || rawSuccess === 'true'
            ? true
            : rawSuccess === false || rawSuccess === 'false'
              ? false
              : undefined;
        return {
          ...prev,
          login: { page: 1, pageSize, keyword, success, startTime, endTime },
        };
      }

      if (activeTab === 'op') {
        const rawResultCode = params.resultCode;
        const parsedCode =
          rawResultCode !== undefined && rawResultCode !== ''
            ? Number(rawResultCode)
            : undefined;
        return {
          ...prev,
          op: {
            page: 1,
            pageSize,
            keyword,
            module: toTrimmedString(params.module),
            resultCode: parsedCode !== undefined && !Number.isNaN(parsedCode) ? parsedCode : undefined,
            startTime,
            endTime,
          },
        };
      }

      if (activeTab === 'ex') {
        return {
          ...prev,
          ex: {
            page: 1,
            pageSize,
            keyword,
            exceptionType: toTrimmedString(params.exceptionType),
            traceId: toTrimmedString(params.traceId),
            startTime,
            endTime,
          },
        };
      }

      return {
        ...prev,
        diff: {
          page: 1,
          pageSize,
          keyword,
          tableName: toTrimmedString(params.tableName),
          diffType: toTrimmedString(params.diffType),
          startTime,
          endTime,
        },
      };
    });
  };

  const handleReset = () => {
    const pageSize = currentQuery.pageSize ?? 10;
    setTabQueries((prev) => ({
      ...prev,
      [activeTab]: { page: 1, pageSize },
    }));
  };

  const handlePageChange = (page: number, pageSize: number) => {
    setTabQueries((prev) => ({
      ...prev,
      [activeTab]: {
        ...prev[activeTab],
        page,
        pageSize,
      },
    }));
  };

  const toolBarButtons = [
    <Auth key="export" code="system:log:export">
      <Button
        icon={<DownloadOutlined />}
        loading={exportMutation.isPending}
        onClick={() => exportMutation.mutate()}
      >
        导出 CSV
      </Button>
    </Auth>,
    ...(user?.isSuperAdmin
      ? [
          <Auth key="clean" code="system:log:clean">
            <Button danger icon={<DeleteOutlined />} onClick={openCleanModal}>
              清理日志
            </Button>
          </Auth>,
        ]
      : []),
  ];

  const activeColumns = (
    activeTab === 'login'
      ? loginColumns
      : activeTab === 'op'
        ? opColumns
        : activeTab === 'ex'
          ? exColumns
          : diffColumns
  ) as ProColumns<AnyLogDto>[];

  const resolvedDetail = detailQuery.data ?? detailState?.record ?? null;

  return (
    <Card>
      <Tabs
        activeKey={activeTab}
        onChange={(key) => setActiveTab(key as LogType)}
        items={LOG_TABS}
      />

      <ProTable<AnyLogDto>
        key={activeTab}
        rowKey="id"
        headerTitle={LOG_TYPE_LABELS[activeTab]}
        columns={activeColumns}
        dataSource={logsQuery.data?.items ?? []}
        loading={logsQuery.isLoading || logsQuery.isFetching}
        search={{ labelWidth: 'auto' }}
        options={{
          reload: () => {
            void logsQuery.refetch();
          },
        }}
        onSubmit={handleSubmit}
        onReset={handleReset}
        pagination={{
          current: currentQuery.page ?? 1,
          pageSize: currentQuery.pageSize ?? 10,
          total: logsQuery.data?.total ?? 0,
          showSizeChanger: true,
          onChange: handlePageChange,
        }}
        toolBarRender={() => toolBarButtons}
      />

      <Drawer
        title={detailState ? `${LOG_TYPE_LABELS[detailState.type]}详情` : '日志详情'}
        open={Boolean(detailState)}
        width={760}
        onClose={() => setDetailState(null)}
        destroyOnHidden
      >
        {detailQuery.isLoading && !resolvedDetail ? (
          <Spin />
        ) : detailState && resolvedDetail ? (
          <LogDetailBody type={detailState.type} record={resolvedDetail} />
        ) : null}
      </Drawer>

      <Modal
        title="清理历史日志"
        open={cleanModalOpen}
        onCancel={() => {
          setCleanModalOpen(false);
          cleanForm.resetFields();
        }}
        onOk={() => cleanForm.submit()}
        confirmLoading={cleanMutation.isPending}
        okText="下一步"
        destroyOnHidden
      >
        <Form<CleanLogsRequest>
          form={cleanForm}
          layout="vertical"
          onFinish={handleCleanSubmit}
        >
          <Form.Item
            label="日志类型"
            name="logType"
            rules={[{ required: true, message: '请选择日志类型' }]}
          >
            <Select
              options={[
                { label: '全部日志', value: 'all' },
                { label: '登录日志', value: 'login' },
                { label: '操作日志', value: 'op' },
                { label: '异常日志', value: 'ex' },
                { label: '数据变更日志', value: 'diff' },
              ]}
            />
          </Form.Item>
          <Form.Item
            label="保留天数（天）"
            name="retainDays"
            rules={[{ required: true, message: '请输入保留天数' }]}
            extra="将删除早于所选保留天数的历史日志；填 0 表示清空该类型全部日志"
          >
            <InputNumber min={0} precision={0} style={{ width: '100%' }} />
          </Form.Item>
        </Form>
      </Modal>
    </Card>
  );
}
