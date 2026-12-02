# Phase 3–4 UI 自动化测试报告：低代码核心与进阶

## 执行结果

- 测试文件：`ui-tests/test-phase3-4.mjs`
- 执行命令：`cd ui-tests; $env:CI = 'true'; node test-phase3-4.mjs`
- 最终结果：`RESULT: 11/11 passed`
- 退出码：`0`
- 所有测试页面（自动建表采购申请 `ui03_pr_*`、示例系统数据源绑定 `demo_order` -> `ui03_sys_*`）、SQL 数据源、查询方案、角色与测试用户均使用独立时间戳命名，未修改或污染任何第 10–13 期仓储业务表及夹具。

## 逐项结果

| 检查项 | 结果 | 说明 |
|---|---:|---|
| P3-01 自动建表配置「采购申请（单头+申请明细+付款计划）」并发布成功 | PASS | 新建并发布含双明细表的自动建表页面，`/meta` 返回 200 |
| P3-02 自动建表运行时支持默认空行、多明细保存且全空行不落库 | PASS | 主从保存后多余全空行被自动忽略（`items=1`, `payments=1`） |
| P3-03 自动建表编辑修改持久化生效 | PASS | 编辑单头标题保存并复查持久化一致 |
| P3-04 明细必填失败时单元格标记错误且主从整体回滚 | PASS | 明细校验失败保持弹窗、标记单元格错误（`cellErrCount=5`）且数据库 0 落库 |
| P3-05 删除字段发布触发有损变更二次确认并生效 | PASS | 发布预览识别有损变更并要求勾选风险确认后执行 DDL 发布 |
| P3-06 绑定示例系统数据源(`demo_order`)增加扩展字段发布并成功读写 | PASS | 绑定系统源增加非必填扩展列发布并在运行时写入读出成功 |
| P4-01 JSON Logic 自动计算（明细+单头 `sum`）与校验规则在前后端一致生效 | PASS | 超额（20000 > 10000）被提示阻断；`3 × 12.5 = 37.5` 前后端一致落库 |
| P4-02 确认/驳回/审核/挂起拦截/解除挂起/关闭/重新打开流转路径正确 | PASS | 完整覆盖驳回、重审、挂起后操作拦截（HTTP 422）、解除、关闭与重开 |
| P4-03 SQL 数据源 UI 试运行与保存成功，且无 `@tenant_id` 与写 SQL 被严格拦截 | PASS | 超管试运行保存成功；缺 `@tenant_id` 与含 `DELETE` 语句均返回 400 |
| P4-04 查询方案、列设置、本页/全部合计行及 Excel/CSV 导出均正常工作 | PASS | 方案切换、`本页合计 37.50 / 全部合计 37.50`、`.xlsx` 与 `.csv` 下载均成功 |
| P4-05 字段权限（隐藏/只读）在列表、表单与后端接口查询裁剪中保持一致 | PASS | 隐藏列在列表/表单/API 中均不可见，只读字段在表单呈禁用状态 |

## 截图证据

最终运行截图保存在 `ui-tests/shots/`：

- `ph03-01-page-config.png`
- `ph03-02-autocreate-crud.png`
- `ph03-03-cell-error-rollback.png`
- `ph03-04-system-binding-ext.png`
- `ph04-01-rules-compute.png`
- `ph04-02-audit-hold-flow.png`
- `ph04-03-sql-datasources.png`
- `ph04-04-scheme-summary-export.png`
- `ph04-05-field-permissions.png`
