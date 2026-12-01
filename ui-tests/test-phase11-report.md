# 第 11 期 UI 自动化测试报告：销售发货/退货、其他入库/出库、报废

日期：2026-12-01　执行方式：`cd ui-tests && node test-phase11.mjs`（串行、headless Chromium、admin 登录 Web UI）

## 最终结果

**RESULT: 52/52 passed，退出码 0**（在数据库被外部重置后的全新环境中完整复跑验证通过）

| 模块 | 场景 | 断言数 | 结果 |
|---|---|---|---|
| T1 销售发货主流程 | 订单创建/审核 → 拉单 → 审核 → **执行过账** → 库存 −10 → 订单 executed_qty 回写 → 出库流水 | 8/8 | PASS |
| T2 库存不足 | 超额发货单审核（仅警告）→ 执行整单失败 `可用不足，当前可发 156` → 库存不变、executed_qty=0 | 6/6 | PASS |
| T3 有源销售退货 | 发货单拉退货单 → 审核 → 执行 → 库存 +4 → 发货行/订单行 returned_qty=4 → 退货入库流水 | 8/8 | PASS |
| T3b 无源退货 | UI 手工新建 → 自动 noSource=true → admin 审核执行 → 库存 +2 | 6/6 | PASS |
| T4 其他入库 | 直接创建 → 审核即过账（无执行步骤）→ 库存 +20 → 入库流水 | 5/5 | PASS |
| T5 其他出库 | 申请→审核→拉单→审核→执行 → 库存 −8 → 申请单自动关闭(docStatus=3) → 超额拉单候选为空、直接 API 超额创建被 422 拦截 | 10/10 | PASS |
| T6 报废（转入报废仓） | 草稿锁定库存 → 审核不动 → 执行移库 → 原仓 −5 解锁、报废仓 +5 → 转仓流水 | 9/9 | PASS |

## 关键业务语义（经服务端集成测试与 UI 实测双重确认）

1. **审核 ≠ 过账**：销售发货/退货、其他出库、报废在 `确认+审核` 后库存不动，必须在列表勾选行 → `业务操作` → `执行过账`/`执行` 才真正过账；`oth_in`（其他入库）审核即过账、无单独执行步骤。
2. **超额发货原子失败**：发货量可超过库存创建并审核（设计如此，仅警告）；执行时整单失败、库存零变化，提示 `可用不足，当前可发 N`。
3. **申请量累计控制**：其他出库全额执行后申请单自动关闭；超申请量时拉单无候选行，绕过 UI 直接 API 创建返回 422。
4. **报废两阶段锁定**：转入报废仓模式下，草稿保存即锁定源仓库存，执行才实际移库并解锁。

## 确认的产品缺陷

### 缺陷 1（严重）：单据编号双计数器命名空间分裂，可导致 UI 创建永久失败

- **现象**：UI 创建其他入库单反复失败：`编号规则「lc_oth_in_doc_no」连续 5 次重号避让失败，请检查编号配置或存量数据`（422）。
- **根因**：同号段存在两套独立计数器——低代码管线（Web UI / `/api/v1/lc/*`）按页面字段生成 `lc_{page}_doc_no` 规则（如 `lc_oth_in_doc_no`），而单据内核/PDA 直连 `documentCommands.SaveAsync` 用单据类型规则（如 `oth_in_no`）。两者 pattern 相同（`OIN-{yyyyMMdd}-{seq:4}`）但**互不占位**：`ISerialNumberGenerator` 仅在生成侧做有限次（6 次）重号避让，且失败事务回滚时计数器一并回滚不占号。当 PDA/内核路径领先超过避让窗口（实测内核 28 vs 低代码 10；新库中内核 22 vs 低代码 2），UI 侧生成的每个候选号都与内核已签发单号冲突，**创建永久失败**——共享环境下任何混合使用 Web 与 PDA 的单据类型都会随时间必然触发。
- **相关代码**：`server/Admin.Server/Features/LowCode/Runtime/LowCodeCommandPipeline.cs`（`GenerateSerialFieldsAsync`）、`LowCode/Runtime/LowCodeSerialGenerator.cs`（规则码 `lc_*` 委托 `sys_serial_counter`）、`Features/System/SerialRules/ISerialNumberGenerator.cs`（避让循环）、PDA `Features/Pda/Services/PdaAppService.cs`（直接调 `documentCommands.SaveAsync` 走内核编号）。
- **测试侧兜底（非产品修复）**：`ui-tests/helpers/serial-repair.mjs` 的 `repairSerialCounters()` 在测试启动时把同号段计数器对齐到共同高水位；`test-phase11.mjs` 的 `saveDoc()` 对重号错误再自动重试 5 次。
- **修复建议**：统一编号签发通道（内核生成时若 doc_no 为空且存在 `lc_{page}_doc_no` 规则，应使用同一计数器），或让两套规则使用同一计数器行。

### 缺陷 2（轻微，UX）：无源退货列表无「无源」徽标

手工新建的退货单被服务端正确标记 `noSource=true`，但**列表接口不返回 `no_source` 字段**，前端徽标逻辑因此永不显示「无源」标识；且退货单新建抽屉内没有任何"无源/有源"入口提示，用户无从感知该单据属于受控类别（`NoSourcePermissionGate` 要求 `lc:{docType}:action:audit_no_source` 特权方可审核）。

## 环境重要发现

- **后端实例的 SQLite 库文件漂移**：`HELPERS.md` 记载为 `.ui-acceptance/ui-acceptance.db`，但实测运行中的实例使用 `server/Admin.Server/admin.db`（重启后配置漂移）。测试期间该库被外部重置过一次，fixtures 已重建。`repairSerialCounters` 已同时覆盖两个候选文件。

## 交付物

- `ui-tests/test-phase11.mjs` — 52 项断言完整套件（销售发货/退货/无源退货/其他入库/其他出库/报废）
- `ui-tests/helpers/lc-ui.mjs` — 新增 `bizActionRow()`（业务操作执行/执行过账 + 批量结果对话框处理）；增强 lookup 选择可靠性
- `ui-tests/helpers/serial-repair.mjs` — 测试环境专用的编号计数器对齐工具（直接 SQLite 操作，仅测试用）
- `ui-tests/test-phase11-report.md` — 本报告
- `ui-tests/HELPERS.md` — 补充第 11 期已验证要点
- 截图证据 `ui-tests/shots/`：`p11-t1-delivery-pulled/audited/executed.png`、`p11-t2-execute-failed.png`（可用不足失败对话框）、`p11-t3-return-*.png`、`p11-t3b-nosource-return.png`、`p11-t4-othin-audited.png`、`p11-t5-overpull-no-candidates.png`（超额拉单空候选）、`p11-t5-othout-executed.png`、`p11-t6-scrap-filled/executed.png` 等

## 测试数据隔离

专用 fixtures：物料 `UI-MEI01/免检品号料`、客户 `UI测试客户/UI-CUS01`、仓库 `UI主仓`+`UI报废仓`、库位 `主仓-01位`/`报废仓-01位`；库存断言全部采用操作前后差值对比，与其它并行测试互不干扰。
