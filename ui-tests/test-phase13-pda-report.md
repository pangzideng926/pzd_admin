# Phase 13 PDA 终端 UI 自动化测试报告

## 1. 执行信息与最终结果

- 测试文件：`ui-tests/test-phase13-pda.mjs`
- 执行命令：`cd ui-tests && node test-phase13-pda.mjs`
- 执行环境：API `http://127.0.0.1:5100`，Web `http://127.0.0.1:5273`，PDA `http://127.0.0.1:5274`
- 登录：`default / admin / Admin@123`
- 最终结果：**`RESULT: 12/12 passed`**
- 稳定性复核：最后一轮通过后，又完整重跑一轮，仍为 **`12/12 passed`**（连续两轮全量通过）。
- 数据隔离：专用物料 `UI-PDL01`、专用仓 `UI-PDWH1`、专用库位 `UI-PD-BIN1` / `UI-PD-BIN2`、容器类型 `UI-PDCT`；盘点每次新建独立仓 `PDSTKWH-*` 以避免全仓快照串行库存影响；未使用并行测试材料 `UI-MEL01/MRL01/MSL01/MEI01/MEU01`。
- 截图：`ui-tests/shots/p13-*.png`。

## 2. 逐项最终结果

| # | 测试项 | 结果 | 验证点 |
|---|---|---|---|
| 01 | 登录/菜单入口/退出登录 | PASS | 登录后 9 个业务入口全部可见，在线标识正常，退出后回到登录页 |
| 02 | 条码生成（选择 UI-PD 物料并生成批号码） | PASS | PDA 选择 `UI-PDL01` 生成唯一批号码；API 可查到条码且初始状态为 `created` |
| 03 | 万能扫码解析（条码/库位/物料） | PASS | 批号码、库位编码、物料编码均能解析并显示详情 |
| 04 | 采购入库扫码（采购订单 -> 采购入库） | PASS | 待办采购订单可选择，扫描生成态批号码后一次提交；库存增加 3，条码变为 `in_stock` |
| 05 | 销售出库扫码（销售订单直发） | PASS | 待办销售订单可选择，扫描在库批号码后一次发货；库存减少 2，条码进入出库终态 |
| 06 | 同仓移库扫码（库位1 -> 库位2） | PASS | 扫描在库批号码和目标库位 `UI-PD-BIN2`；两库位库存分别正确增减，条码库位同步更新 |
| 07 | 无源其他入库扫码（生成态条码入库） | PASS | 无源提交成功；库存增加 2，条码状态/库位正确 |
| 08 | 盘点作业（实盘差异生成差异单） | PASS | 已审核计划快照出行；扫码定位行并录入实盘 4/账面 5；PDA 提交生成差异单，差异数量 `-1`；按业务流程补差异原因、确认/审核差异单，自动生成并执行调整单，库存最终调整为 4 |
| 09 | 容器装箱扫码 | PASS | 扫描容器码和在库批号码，装箱成功；容器内容物为 1，条码绑定容器 |
| 10 | 幂等与弱网恢复（pack 请求已执行但客户端断连） | PASS | 服务端已执行但浏览器表现为断连后进入“待确认（已锁定）”；点击顶部全局横幅查询后 footer 同步恢复首次成功结果；POST 只发生 1 次，无自动重发/重复装箱 |
| 11 | 现存量查询/扫码追溯履历 | PASS | 批号可查现存量；条码可查状态、仓库/库位和操作履历 |
| 12 | 离线提示与禁止提交 | PASS | 离线横幅、离线指示、禁用按钮均正确；离线输入保留，恢复在线后指示恢复 |

## 3. 已发现并修复的产品缺陷

### PDA-D1 待办列表响应契约不匹配（高，已修复）

- 问题：后端 `GET /api/v1/pda/documents/{docType}/todos` 返回分页对象 `data.items`，且字段是 `lineCount`；前端按数组/`linesCount` 解析，导致采购、销售、其他出入库、盘点待办均显示 0。
- 修复：
  - `pda/src/core/pdaHttp.ts:67-73` 增加待办归一化，兼容 `lineCount/linesCount`。
  - `pda/src/core/pdaHttp.ts:198-208` 解包分页对象 `items`。
  - `pda/src/core/pdaTypes.ts:287-289` 在类型中兼容两种字段。
- 回归测试：`pda/src/__tests__/pdaSubmitGuard.test.ts:189-217`。

### PDA-D2 单据详情响应结构不匹配（高，已修复）

- 问题：后端详情返回 `{ document, lines: [{ line, materialCode, ... }] }` 包装结构；前端直接按扁平单据和扁平行读取，导致选择待办后不能正确显示/校验明细。
- 修复：
  - `pda/src/core/pdaTypes.ts:302-332` 增加后端 wire DTO 类型。
  - `pda/src/core/pdaHttp.ts:76-159` 增加行与详情归一化，扁平化物料/单位/仓库/库位名称，并将 snake_case extraFields 中盘点数量映射为 camelCase。
  - `pda/src/core/pdaHttp.ts:210-215` `getDocument()` 统一返回页面可用结构。
- 回归测试：`pda/src/__tests__/pdaSubmitGuard.test.ts:219-288`。

### PDA-D3 盘点录入提交契约不匹配（高，已修复）

- 问题：前端发送 `{ counts, isRecount }` 并在行内多传服务端不读取的字段；后端实际契约是 `{ lines, submit, expectedVersion?, remark? }`，行字段为 `lineId/firstCountQty/recountQty/remark`。
- 修复：
  - `pda/src/core/pdaTypes.ts:379-392` 对齐服务端 DTO。
  - `pda/src/pages/StocktakeWorkPage.tsx:103-131` 改为提交 `lines` 并携带 `expectedVersion`。
- 回归测试：`pda/src/__tests__/pdaPages.test.tsx:315-332`。

### PDA-D4 无源其他出入库/报废独立终审权限未种子化（高，已修复）

- 问题：后端门禁要求无源单据终审/执行具备 `lc:{docType}:action:audit_no_source`；OtherScrap 种子只有标准 8 个按钮，导致管理员 PDA 无源其他入库返回 403。
- 修复：
  - `server/Admin.Server/Features/Warehouse/OtherScrap/Entities/OtherScrapConstants.cs:53-58` 新增 `lc:oth_in/oth_out/inv_scrap:action:audit_no_source` 权限常量。
  - `server/Admin.Server/Features/Warehouse/OtherScrap/OtherScrapSeeder.cs:32-60` 为 `oth_in`、`oth_out`、`inv_scrap` 配置额外“无源审核”按钮。
  - `server/Admin.Server/Features/Warehouse/OtherScrap/OtherScrapSeeder.cs:301-317` 将额外按钮纳入幂等种子和授权。
- 验证：重启后端后 `/api/v1/pda/bootstrap` 返回权限数 `353`，且 `othIn/othOut/scrap` 三个无源终审权限均为 `true`；场景 07 UI 通过。

### PDA-D5 全局待确认横幅与作业页 footer 状态不同步（中，已修复）

- 问题：弱网“结果未知”时，若点击顶部全局横幅的“查询提交结果”，全局横幅确认成功，但当前作业页 footer 仍保持“待确认（已锁定）”。
- 修复：
  - `pda/src/core/pdaSubmitGuard.ts:176-202` 监听全局 pending/lastConfirmedResult，把全局查询成功同步回当前页本地 `success` 状态，或在全局重置时回到 `idle`。
- 回归测试：`pda/src/__tests__/pdaSubmitGuard.test.ts:290-317`；UI 场景 10 已通过。

### PDA-D6 新建目标单据的条码行错用来源单行 ID（高，已修复）

- 问题：`buildSubmitPayloadFromEntries()` 把来源单据行 ID（如采购订单行/销售订单行）放入提交条码的 `lineId`。但后端在创建目标单据条码记录时将 `lineId` 解释为目标单据行 ID；目标行尚未存在，导致采购/销售提交返回 422“条码记录关联的明细行不存在”。
- 修复：
  - `pda/src/core/pdaTypes.ts:252-256` 为条码 DTO 增加 `lineSort`。
  - `pda/src/core/pdaScanHelpers.ts:175-220` 按本次提交分组生成 `lineSort`，条码通过 `lineSort` 关联本次 `lines`，不再误传来源行 ID。
- 验证：场景 04、05 均通过，库存和条码状态正确。

## 4. 测试脚本自身的修正（非产品缺陷）

1. `ui-tests/test-phase13-pda.mjs:577-581`：盘点计划为异步加载，原脚本点击计划后立即扫码，可能早于明细渲染；现等待“行 N 初盘数”输入框出现后再扫码。
2. `ui-tests/test-phase13-pda.mjs:586-610`：纠正对盘点业务的断言。PDA 提交盘点只生成差异单草稿，库存不会立即变化；按系统设计还需差异原因、差异单确认/审核、自动生成调整单、执行调整单。脚本现在完整走该后端流程并验证库存调整。
3. `ui-tests/test-phase13-pda.mjs:138-154` 增加低代码编辑与动作执行辅助函数，用于差异单后续业务流验证。
4. `ui-tests/test-phase13-pda.mjs:563-566` 盘点使用每次运行专属仓库，避免全仓快照把其他测试库存行带入计划。

## 5. 编译与回归验证

- 后端：`dotnet build -c Release` 通过（OtherScrap 修改后 0 warning / 0 error），后端已用 Release 构建重启。
- PDA 单元/组件测试：`cd pda && npm test`：**3 个测试文件、19/19 tests passed**。
- PDA TypeScript：`cd pda && npx tsc -b --pretty false`：通过。
- PDA 生产构建：`cd pda && npm run build`：通过，产物约 `458.12 kB` JS（gzip `142.49 kB`）。Windows 默认 TEMP 下 esbuild 偶发 `remove ... Access is denied`，改用本项目临时目录 `TEMP=... npm run build` 后成功；这是本机工具链/临时目录问题，不是代码错误。
- PDA API 权限复核：`/api/v1/pda/bootstrap` 权限数 `353`，`lc:oth_in:action:audit_no_source`、`lc:oth_out:action:audit_no_source`、`lc:inv_scrap:action:audit_no_source` 均存在。
- 全量 UI 自动化：连续两轮 `RESULT: 12/12 passed`。

## 6. 关键截图

- 首页菜单：`shots/p13-01-home-menu.png`
- 条码生成：`shots/p13-02-barcode-generated.png`
- 万能扫码：`shots/p13-03-scan-resolve.png`
- 采购入库：`shots/p13-04-purchase-submit.png`
- 销售出库：`shots/p13-05-sales-submit.png`
- 同仓移库：`shots/p13-06-move-submit.png`
- 无源其他入库：`shots/p13-07-other-in-submit.png`
- 盘点提交：`shots/p13-08-stocktake-submit.png`
- 容器装箱：`shots/p13-09-container-pack.png`
- 弱网幂等恢复：`shots/p13-10-idempotency-recovered.png`
- 现存量：`shots/p13-11-inventory-balance.png`
- 条码履历：`shots/p13-11-barcode-trace.png`
- 离线禁止提交：`shots/p13-12-offline-blocked.png`
- 每项最终状态：`shots/p13-01-final.png` 至 `shots/p13-12-final.png`

## 7. 文件清单

### 产品修复文件

- `pda/src/core/pdaHttp.ts`
- `pda/src/core/pdaTypes.ts`
- `pda/src/core/pdaScanHelpers.ts`
- `pda/src/core/pdaSubmitGuard.ts`
- `pda/src/pages/StocktakeWorkPage.tsx`
- `server/Admin.Server/Features/Warehouse/OtherScrap/Entities/OtherScrapConstants.cs`
- `server/Admin.Server/Features/Warehouse/OtherScrap/OtherScrapSeeder.cs`

### 测试更新文件

- `pda/src/__tests__/pdaPages.test.tsx`
- `pda/src/__tests__/pdaSubmitGuard.test.ts`
- `ui-tests/test-phase13-pda.mjs`
- `ui-tests/test-phase13-pda-report.md`

## 8. 遗留问题与结论

- 当前 12 个 PDA 终端场景全部通过，未发现新的未修复产品缺陷。
- 未进行 git 提交。
- 测试运行会按产品设计产生独立批号码、库存流水、业务单据和容器数据；均使用 `UI-PD*` / `PD*` 前缀或每次运行专属仓库，不触碰并行测试材料。