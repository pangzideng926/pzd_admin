import { Card, Col, Descriptions, Row, Statistic, Tag } from 'antd';
import { useAuthStore } from '@/app/stores/authStore';

export default function DashboardPage() {
  const user = useAuthStore((s) => s.user);
  const activeTenantId = useAuthStore((s) => s.activeTenantId);
  const permissions = useAuthStore((s) => s.permissions);
  const menus = useAuthStore((s) => s.menus);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <Row gutter={16}>
        <Col xs={24} sm={8}>
          <Card>
            <Statistic title="当前账号" value={user?.account || '-'} />
          </Card>
        </Col>
        <Col xs={24} sm={8}>
          <Card>
            <Statistic title="可见菜单节点" value={menus.length} />
          </Card>
        </Col>
        <Col xs={24} sm={8}>
          <Card>
            <Statistic title="权限码数量" value={permissions.length} />
          </Card>
        </Col>
      </Row>

      <Card title="当前会话信息">
        <Descriptions column={{ xs: 1, sm: 2 }} bordered size="small">
          <Descriptions.Item label="用户名">{user?.name || '-'}</Descriptions.Item>
          <Descriptions.Item label="账号">{user?.account || '-'}</Descriptions.Item>
          <Descriptions.Item label="当前租户 ID">
            {activeTenantId || user?.tenantId || '-'}
          </Descriptions.Item>
          <Descriptions.Item label="身份">
            {user?.isSuperAdmin ? (
              <Tag color="gold">平台超级管理员</Tag>
            ) : user?.isTenantAdmin ? (
              <Tag color="blue">租户管理员</Tag>
            ) : (
              <Tag>普通用户</Tag>
            )}
          </Descriptions.Item>
        </Descriptions>
      </Card>
    </div>
  );
}
