# Phase 8–9 UI 自动化测试报告：单据流转引擎与库存中心

## 执行结果

- 测试文件：`ui-tests/test-phase8-9.mjs`
- 执行命令：`cd ui-tests; $env:CI = 'true'; node test-phase8-9.mjs`
- 最终结果：`RESULT: 8/8 passed`
- 退出码：`0`
- 使用独立自动建表页面（`ui08_req_*`、`ui08_exec_*`、`ui08_auto_*`）与独立物料/双仓三库位（`UI09_MAT_*`、`UI09_W1`/`W2`），未污染任何第 10–13 期业务夹具库存。

## 逐项结果

| 检查项 | 结果 | 说明 |
|---|---:|---|
| P8-01 在流转配置页创建手动拉单（带回写）与自动推单（降级草稿+任务）规则 | PASS | 在 `/lc/transitions` 配置拉单与 `autoPush`（`draftWithTask`）规则成功 |
| P8-02 来源单审核后自动推单因信息不齐降级保存为草稿并生成待办，且不回滚来源单 | PASS | 审核后推单记录为 `Draft`、目标自动生成草稿且来源单保持 `docStatus=2` |
| P8-03 超额拉单被禁止拦截，多来源选单分摊带入明细成功 | PASS | 超额（15 > 10）提示超限且未落库；多来源 `6 + 4` 选单分摊成功 |
| P8-04 审核回写/反审核冲回、上游已引用保护与上下游追溯抽屉均通过 | PASS | 审核回写 `4+6=10`、上游被引用禁反审核、反审核冲回 `0`、上下游追溯正常 |
| P9-01 现存量页展示批次四个数维度且下钻明细展示在库条码 | PASS | `/inventory/balances` 展示两个独立批号且下钻抽屉可见在库条码 |
| P9-02 库存锁定与分批解锁校验通过（30 锁15 解5 -> 现存30/锁定10/可用20） | PASS | `/inventory/locks` UI 加锁 15、超额解锁 20 拦截、分批解锁 5 后四维一致 |
| P9-03 负库存出库拦截、出库冲销恢复、调拨在途数量及库存流水查询均正确 | PASS | `oth_out` 负库存执行被拦；`qty=5` 执行扣减至 25、反执行恢复至 30；调拨在途 `inTransitQty=8`；`/inventory/ledger` 查询命中 |
| P9-04 FIFO 越序记录、一致性核对手动执行与正反向库存追溯页面均通过 | PASS | `/inventory/fifo-violations`、`/inventory/checks` 手动核对（含 C-01~C-04）与 `/inventory/trace` 正/反向节点均通过 |

## 截图证据

最终运行截图保存在 `ui-tests/shots/`：

- `ph08-01-transitions-config.png`
- `ph08-02-multi-pull-exec.png`
- `ph08-03-doc-trace.png`
- `ph09-01-balance-drilldown.png`
- `ph09-02-locks-ops.png`
- `ph09-03-reconcile.png`
- `ph09-04-trace.png`
