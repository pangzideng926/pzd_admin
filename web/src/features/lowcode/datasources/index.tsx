import { Database } from 'lucide-react';
import { Card, CardContent } from '@/components/ui/card';
import { PageHeader } from '@/components/ui/page-header';

/**
 * SQL 数据源管理页面（阶段二 Step 2 扩展占位）
 */
export default function LowCodeDataSourcesPage() {
  return (
    <div className="space-y-4">
      <PageHeader
        title="SQL 数据源管理"
        subtitle="配置参数化只读 SQL 数据源，供下拉选择、弹出选择与报表查询复用"
      />
      <Card>
        <CardContent className="flex flex-col items-center justify-center gap-3 py-16 text-center">
          <div className="flex h-12 w-12 items-center justify-center rounded-2xl bg-primary/10 text-primary">
            <Database className="h-6 w-6" />
          </div>
          <div className="space-y-1">
            <h2 className="text-base font-semibold text-foreground">
              SQL 数据源管理即将上线
            </h2>
            <p className="max-w-md text-sm text-muted-foreground">
              该模块将在下一阶段提供 SQL 模板管理、参数提取、只读白名单校验与结果集预览功能。
            </p>
          </div>
        </CardContent>
      </Card>
    </div>
  );
}
