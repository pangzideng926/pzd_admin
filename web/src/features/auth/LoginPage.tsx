import { useState } from 'react';
import { LockOutlined, SafetyCertificateOutlined, UserOutlined } from '@ant-design/icons';
import { App, Button, Card, Form, Input, Typography } from 'antd';
import { useLocation, useNavigate } from 'react-router-dom';
import { authApi } from '@/app/http';
import { useAuthStore } from '@/app/stores/authStore';
import type { LoginRequest } from '@/shared/api/types';

interface LoginFormValues {
  tenantCode: string;
  account: string;
  password: string;
}

export default function LoginPage() {
  const { message } = App.useApp();
  const navigate = useNavigate();
  const location = useLocation();
  const setTokens = useAuthStore((s) => s.setTokens);
  const setMe = useAuthStore((s) => s.setMe);
  const [submitting, setSubmitting] = useState(false);

  const from =
    (location.state as { from?: { pathname?: string } } | null)?.from?.pathname ||
    '/dashboard';

  const handleFinish = async (values: LoginFormValues) => {
    setSubmitting(true);
    try {
      const payload: LoginRequest = {
        tenantCode: values.tenantCode.trim() || 'default',
        account: values.account.trim(),
        password: values.password,
        client: 'web',
      };
      const tokens = await authApi.login(payload);
      setTokens(tokens);
      const me = await authApi.me();
      setMe(me);
      message.success('登录成功');
      navigate(from, { replace: true });
    } catch {
      // Errors are surfaced via http client onError handler
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div
      style={{
        minHeight: '100vh',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        padding: 24,
      }}
    >
      <Card style={{ width: 400 }} bordered>
        <div style={{ textAlign: 'center', marginBottom: 24 }}>
          <Typography.Title level={3} style={{ marginBottom: 4 }}>
            pzd-admin
          </Typography.Title>
          <Typography.Text type="secondary">后台管理系统</Typography.Text>
        </div>
        <Form<LoginFormValues>
          layout="vertical"
          initialValues={{ tenantCode: 'default', account: '', password: '' }}
          onFinish={handleFinish}
          autoComplete="off"
        >
          <Form.Item
            label="租户编码"
            name="tenantCode"
            rules={[{ required: true, message: '请输入租户编码' }]}
          >
            <Input
              prefix={<SafetyCertificateOutlined />}
              placeholder="请输入租户编码"
              size="large"
            />
          </Form.Item>
          <Form.Item
            label="账号"
            name="account"
            rules={[{ required: true, message: '请输入账号' }]}
          >
            <Input
              prefix={<UserOutlined />}
              placeholder="请输入账号"
              size="large"
            />
          </Form.Item>
          <Form.Item
            label="密码"
            name="password"
            rules={[{ required: true, message: '请输入密码' }]}
          >
            <Input.Password
              prefix={<LockOutlined />}
              placeholder="请输入密码"
              size="large"
            />
          </Form.Item>
          <Form.Item style={{ marginBottom: 0 }}>
            <Button
              type="primary"
              htmlType="submit"
              size="large"
              block
              loading={submitting}
            >
              登录
            </Button>
          </Form.Item>
        </Form>
      </Card>
    </div>
  );
}
