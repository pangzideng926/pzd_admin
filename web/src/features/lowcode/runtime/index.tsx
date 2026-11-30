import { Card, Typography } from 'antd';
import { useParams } from 'react-router-dom';

export default function LowCodeRuntimePage() {
  const { code } = useParams<{ code: string }>();
  return (
    <Card title="低代码表单运行时">
      <Typography.Text type="secondary">
        表单编码：{code || '-'}（Phase 3 实现）
      </Typography.Text>
    </Card>
  );
}
