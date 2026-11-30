import { useEffect, useMemo, useState } from 'react';
import {
  BulbFilled,
  BulbOutlined,
  DashboardOutlined,
  KeyOutlined,
  LogoutOutlined,
  UserOutlined,
} from '@ant-design/icons';
import { ProLayout, type MenuDataItem } from '@ant-design/pro-components';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  App,
  Dropdown,
  Form,
  Input,
  Modal,
  Select,
  Space,
  Tabs,
  Tag,
  type MenuProps,
} from 'antd';
import { Outlet, useLocation, useNavigate } from 'react-router-dom';
import { authApi, tenantApi } from '@/app/http';
import { buildDynamicRoutes, resolveMenuRoutePath } from '@/app/routeRegistry';
import { useAuthStore } from '@/app/stores/authStore';
import { MenuType, type MenuTreeNode } from '@/shared/api/types';
import { filterMenusByClient } from '@/shared/auth/permissions';

interface PasswordFormValues {
  oldPassword: string;
  newPassword: string;
  confirmPassword: string;
}

function toProMenuItems(nodes: readonly MenuTreeNode[]): MenuDataItem[] {
  const result: MenuDataItem[] = [];
  for (const node of nodes) {
    if (node.type === MenuType.Button || !node.visible) {
      continue;
    }
    const path = resolveMenuRoutePath(node) || `/${node.id}`;
    const children = node.children ? toProMenuItems(node.children) : undefined;
    result.push({
      key: node.id,
      path,
      name: node.title,
      children: children && children.length > 0 ? children : undefined,
    });
  }
  return result;
}

export default function AdminLayout() {
  const { message } = App.useApp();
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();

  const accessToken = useAuthStore((s) => s.accessToken);
  const refreshToken = useAuthStore((s) => s.refreshToken);
  const user = useAuthStore((s) => s.user);
  const menus = useAuthStore((s) => s.menus);
  const activeTenantId = useAuthStore((s) => s.activeTenantId);
  const meLoaded = useAuthStore((s) => s.meLoaded);
  const theme = useAuthStore((s) => s.theme);
  const openTabs = useAuthStore((s) => s.openTabs);

  const setMe = useAuthStore((s) => s.setMe);
  const setActiveTenantId = useAuthStore((s) => s.setActiveTenantId);
  const toggleTheme = useAuthStore((s) => s.toggleTheme);
  const addTab = useAuthStore((s) => s.addTab);
  const removeTab = useAuthStore((s) => s.removeTab);
  const clearAuth = useAuthStore((s) => s.clearAuth);

  const [pwdModalOpen, setPwdModalOpen] = useState(false);
  const [pwdSubmitting, setPwdSubmitting] = useState(false);
  const [pwdForm] = Form.useForm<PasswordFormValues>();

  const meQuery = useQuery({
    queryKey: ['auth', 'me', activeTenantId],
    queryFn: () => authApi.me(),
    enabled: Boolean(accessToken) && !meLoaded,
    staleTime: 60 * 1000,
  });

  useEffect(() => {
    if (meQuery.data) {
      setMe(meQuery.data);
    }
  }, [meQuery.data, setMe]);

  const tenantsQuery = useQuery({
    queryKey: ['tenants', 'all'],
    queryFn: () => tenantApi.list(),
    enabled: Boolean(user?.isSuperAdmin),
    staleTime: 5 * 60 * 1000,
  });

  const webMenus = useMemo(() => filterMenusByClient(menus, 'web'), [menus]);
  const proMenuRoutes = useMemo<MenuDataItem[]>(
    () => [
      {
        key: 'dashboard',
        path: '/dashboard',
        name: '工作台',
        icon: <DashboardOutlined />,
      },
      ...toProMenuItems(webMenus),
    ],
    [webMenus],
  );

  const dynamicRoutes = useMemo(() => buildDynamicRoutes(webMenus), [webMenus]);

  useEffect(() => {
    const pathname = location.pathname;
    if (pathname === '/403' || pathname === '/login') {
      return;
    }
    if (pathname === '/dashboard') {
      addTab({ key: '/dashboard', label: '工作台', closable: false });
      return;
    }
    const matched = dynamicRoutes.find((r) => r.path === pathname);
    if (matched) {
      addTab({ key: pathname, label: matched.title, closable: true });
    }
  }, [location.pathname, dynamicRoutes, addTab]);

  const handleLogout = async () => {
    try {
      await authApi.logout(refreshToken);
    } catch {
      // Best-effort logout
    } finally {
      clearAuth();
      queryClient.clear();
      navigate('/login', { replace: true });
    }
  };

  const handleTenantSwitch = async (tenantId: string) => {
    setActiveTenantId(tenantId);
    await queryClient.invalidateQueries();
  };

  const handlePasswordSubmit = async (values: PasswordFormValues) => {
    setPwdSubmitting(true);
    try {
      await authApi.changePassword({
        oldPassword: values.oldPassword,
        newPassword: values.newPassword,
      });
      message.success('密码修改成功，请重新登录');
      setPwdModalOpen(false);
      pwdForm.resetFields();
      clearAuth();
      queryClient.clear();
      navigate('/login', { replace: true });
    } catch {
      // Handled by http interceptor
    } finally {
      setPwdSubmitting(false);
    }
  };

  const handleTabEdit = (
    targetKey: React.MouseEvent | React.KeyboardEvent | string,
    action: 'add' | 'remove',
  ) => {
    if (action !== 'remove' || typeof targetKey !== 'string') {
      return;
    }
    const currentIndex = openTabs.findIndex((t) => t.key === targetKey);
    removeTab(targetKey);
    if (location.pathname === targetKey) {
      const remaining = openTabs.filter((t) => !t.closable || t.key !== targetKey);
      const fallbackTab =
        remaining[Math.min(currentIndex, remaining.length - 1)] || remaining[0];
      navigate(fallbackTab?.key || '/dashboard');
    }
  };

  const userDropdownItems: MenuProps['items'] = [
    {
      key: 'change-password',
      icon: <KeyOutlined />,
      label: '修改密码',
      onClick: () => setPwdModalOpen(true),
    },
    {
      type: 'divider',
    },
    {
      key: 'logout',
      icon: <LogoutOutlined />,
      label: '退出登录',
      onClick: handleLogout,
    },
  ];

  return (
    <>
      <ProLayout
        title="pzd-admin"
        layout="mix"
        fixSiderbar
        fixedHeader
        navTheme={theme === 'dark' ? 'realDark' : 'light'}
        location={{ pathname: location.pathname }}
        route={{ path: '/', routes: proMenuRoutes }}
        onMenuHeaderClick={() => navigate('/dashboard')}
        menuItemRender={(item, dom) => (
          <a
            href={item.path || '#'}
            onClick={(e) => {
              e.preventDefault();
              if (item.path) {
                navigate(item.path);
              }
            }}
          >
            {dom}
          </a>
        )}
        actionsRender={() => {
          const actions = [];
          if (user?.isSuperAdmin) {
            actions.push(
              <Select
                key="tenant-switcher"
                size="small"
                style={{ width: 180 }}
                placeholder="切换租户"
                value={activeTenantId ?? user.tenantId}
                loading={tenantsQuery.isLoading}
                options={(tenantsQuery.data ?? []).map((t) => ({
                  label: `${t.name} (${t.code})`,
                  value: t.id,
                }))}
                onChange={handleTenantSwitch}
              />,
            );
          }
          actions.push(
            <span
              key="theme-toggle"
              role="button"
              tabIndex={0}
              title={theme === 'dark' ? '切换亮色主题' : '切换暗色主题'}
              onClick={toggleTheme}
              onKeyDown={(e) => {
                if (e.key === 'Enter' || e.key === ' ') {
                  toggleTheme();
                }
              }}
              style={{ cursor: 'pointer', fontSize: 16 }}
            >
              {theme === 'dark' ? <BulbFilled /> : <BulbOutlined />}
            </span>,
          );
          return actions;
        }}
        avatarProps={{
          icon: <UserOutlined />,
          size: 'small',
          title: (
            <Space size={4}>
              <span>{user?.name || user?.account || '用户'}</span>
              {user?.isSuperAdmin && <Tag color="gold">超管</Tag>}
            </Space>
          ),
          render: (_props, dom) => (
            <Dropdown menu={{ items: userDropdownItems }} placement="bottomRight">
              <div style={{ cursor: 'pointer' }}>{dom}</div>
            </Dropdown>
          ),
        }}
      >
        <div style={{ marginBottom: 12 }}>
          <Tabs
            type="editable-card"
            hideAdd
            size="small"
            activeKey={location.pathname}
            onChange={(key) => navigate(key)}
            onEdit={handleTabEdit}
            items={openTabs.map((tab) => ({
              key: tab.key,
              label: tab.label,
              closable: tab.closable,
            }))}
          />
        </div>
        <Outlet />
      </ProLayout>

      <Modal
        title="修改密码"
        open={pwdModalOpen}
        onCancel={() => {
          setPwdModalOpen(false);
          pwdForm.resetFields();
        }}
        onOk={() => pwdForm.submit()}
        confirmLoading={pwdSubmitting}
        destroyOnHidden
      >
        <Form<PasswordFormValues>
          form={pwdForm}
          layout="vertical"
          onFinish={handlePasswordSubmit}
        >
          <Form.Item
            label="原密码"
            name="oldPassword"
            rules={[{ required: true, message: '请输入原密码' }]}
          >
            <Input.Password placeholder="请输入原密码" />
          </Form.Item>
          <Form.Item
            label="新密码"
            name="newPassword"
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
            dependencies={['newPassword']}
            rules={[
              { required: true, message: '请再次输入新密码' },
              ({ getFieldValue }) => ({
                validator(_, value) {
                  if (!value || getFieldValue('newPassword') === value) {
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
    </>
  );
}
