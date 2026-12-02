# Phase 5 UI 自动化测试报告：打印中心

## 执行结果

- 测试文件：`ui-tests/test-phase5.mjs`
- 执行命令：`cd ui-tests; $env:CI = 'true'; node test-phase5.mjs`
- 最终结果：`RESULT: 5/5 passed`
- 退出码：`0`
- 使用独立自动建表页面 `ui05_doc_*` 与独立打印模板编码，未改动既有仓储单据模板或污染业务夹具。

## 逐项结果

| 检查项 | 结果 | 说明 |
|---|---:|---|
| P5-01 创建单据打印模板并关联低代码字段 | PASS | `/print/templates` 创建 A4 单据模板并同步关联表单字段 |
| P5-02 创建标签打印模板与设计器锁定纸张提示生效 | PASS | 创建 Label 标签模板并在弹窗与设计器内显示纸张锁定提示并保存 |
| P5-03 在低代码页面配置中成功绑定打印模板并发布 | PASS | 在页面配置「打印」Tab 绑定模板并发布生效 |
| P5-04 多单据与多行明细触发批量打印预览渲染正常 | PASS | 勾选多张单据（含 18 行明细）批量触发预览，`hiprint-printPaper` 分页渲染正常（`papers=2`） |
| P5-05 普通打印与补打在打印记录中心可审计追溯，且不改变原业务单据状态与进度 | PASS | 提交普通打印与「标记为补打」打印后，`/print/requests` 查询留痕齐全，原单据 `docStatus` 与 `progress` 保持不变 |

## 截图证据

最终运行截图保存在 `ui-tests/shots/`：

- `ph05-01-print-designer.png`
- `ph05-02-batch-preview.png`
- `ph05-03-print-requests.png`
