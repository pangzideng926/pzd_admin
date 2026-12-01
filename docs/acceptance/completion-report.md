# pzd-admin 质量收尾完成报告

日期：2026-12-01  
分支：`quality/final-acceptance-2026-12-01`（未推送）

## 1. 最终验证结果

| 范围 | 命令 / 检查 | 最终结果 |
|---|---|---|
| 后端测试 | `dotnet test server/Admin.Tests -c Release` | 298 / 298 通过，0 失败，0 跳过 |
| Web 测试 | `cd web; npm run test` | 33 个测试文件、217 / 217 通过 |
| Web lint | `cd web; npm run lint` | exit 0 |
| Web 构建 | `cd web; npm run build` | exit 0 |
| PDA 测试 | `cd pda; npm run test` | 3 个测试文件、16 / 16 通过 |
| PDA lint | `cd pda; npm run lint` | exit 0 |
| PDA 构建 | `cd pda; npm run build` | exit 0 |
| 依赖漏洞 | `dotnet list package --vulnerable`（含间接依赖） | 三个 .NET 项目均无已知漏洞包；NU1902/NU1903 已消除 |

说明：Web 重型 UI 测试在 jsdom 高并发环境下存在资源竞争型随机超时；已将 Vitest worker 上限固定为 4，并在重型用例中使用 `userEvent.setup({ delay: null, skipHover: true })`。限制 4 worker 后全量测试稳定通过。

## 2. 本轮修复与测试补强

### 已修复缺陷

1. VSTest 在受限 Windows 环境无法打开父进程句柄，导致后端测试无法启动；在 `server/Admin.Tests/Admin.Tests.csproj` 禁用父进程监视。
2. `System.Security.Cryptography.Pkcs` 8.0.1 存在 NU1902/NU1903；在 `Admin.Framework` 显式升级并锁定到 10.0.15。
3. Web 低代码配置等重型测试在 worker 资源竞争下随机超时；调整测试交互配置和 Vitest worker 数。
4. 刷新或直接访问受保护页面时，`/auth/me` 尚未完成初始化，前端权限守卫把已授权用户短暂误判为 403；现在等待会话初始化后再判定，并新增回归测试 `web/src/app/router.test.tsx`。
5. 库存一致性、FIFO、条码容器、采购 P2～P4 等测试在补强过程中发现的边界问题已按小步提交修复，详见 Git 历史。

### 关键测试证据

- 测试缺口清单：`docs/plans/test-gap.md`
- 库存中心：`server/Admin.Tests/Integration/InventoryCenterIntegrationTests.cs`
  - `ConsistencyCheck_ShouldDetectC01ToC04Mismatches_MarkNeedsCheck_And_BlockOutbound`
  - FIFO warn / strict / strict_by_day、越序原因、授权人与独立权限
- 条码与容器：`server/Admin.Tests/Unit/Inventory/InventoryPostingKernelTests.cs`
  - `Barcode_Container_SplitIssue_Reverse_And_ReplaceHook_ShouldMaintainConsistency`
- 采购收发：`server/Admin.Tests/Integration/PurchaseReceivingIntegrationTests.cs`
  - P1～P5 收货路径、P2～P4 上限、暂收 pool、IQC 拦截、回写与冲回
- 单据流转 / 命令管线：`LowCodeCommandPipelineTests`、`LowCodeTransitionEngineTests`
- PDA：`PdaFlowTests` 与 `pda/src/__tests__/`
- 共享 JSON Logic 用例：`docs/test-fixtures/`，同时由 Vitest 与 xUnit 执行。

## 3. Spec 第 4～13 节完成度

| 节 | 完成度 | 证据 |
|---|---|---|
| 4 技术架构 | 已实现 | `server/`、`web/`、`pda/` 均构建通过；Release 后端可运行 |
| 5 数据库与多租户 | 已实现 | 租户隔离、动态表、迁移和集成测试；后端 298 测试通过 |
| 6 认证与权限 | 已实现 | 系统页面、9 动作权限、独立权限、数据范围测试；本轮另修复刷新误判 403 |
| 7 通用前端 | 已实现 | AppShell、DataTable、Tree/TreeSelect、查询方案、列设置等 Web 测试通过 |
| 8 低代码平台 | 已实现 | 页面配置、运行时、命令管线、规则、数据源、发布等测试；截图 `06`、`07`、`09`、`14` |
| 9 系统底座 | 已实现 | 日志、参数、编号、Outbox、任务等页面和测试；截图 `03`～`05` |
| 10 打印 | 已实现 | 模板、请求、补打留痕测试；截图 `08` |
| 11 库存与条码 | 已实现 | 过账内核、负库存、冲销、FIFO、一致性、容器、拆合并换码测试；截图 `10`～`13` |
| 12 仓储业务 | 已实现 | 采购、销售、其他出入库、调拨、盘点测试与页面烟测；截图 `14`～`17` |
| 13 PDA | 已实现 | PDA 登录、扫码、弱网/幂等测试 16/16；后端 `PdaFlowTests` |

## 4. 第 16 节逐期验收记录

本轮完成了 Release 环境启动、Web 登录、主要菜单和关键页面的手工烟测，并保存截图到 `docs/acceptance/screenshots/`。业务规则级验收主要依靠上述自动化集成测试；尚未逐条录入完整业务单据进行全链路手工操作，因此对“手工跑完每一条业务路径”的标准只能标记为“部分通过”。

| 期 | 结果 | 验收记录 |
|---|---|---|
| 1 仓库骨架 / 认证 / 权限 | 部分通过 | 登录成功；用户、角色、菜单等页面可访问；权限测试通过；截图 `01`、`02` |
| 2 日志 / 编号 / Outbox / 参数 / 任务 | 部分通过 | 页面烟测通过；后端任务/参数/日志测试通过；截图 `03`～`05` |
| 3 低代码基础 | 部分通过 | 页面配置、发布页面列表正常；配置与运行时测试通过；截图 `06`、`09` |
| 4 低代码进阶 | 部分通过 | 单据流转页面正常；JSON Logic、状态流转、字段权限等由测试覆盖；截图 `07` |
| 5 打印 | 部分通过 | 模板页面正常；模板/请求测试通过；截图 `08` |
| 6 基础数据 | 部分通过 | 低代码物料档案页面正常；基础数据测试通过；截图 `09` |
| 7 条码中心 | 部分通过 | 条码生成、记录、容器页面烟测通过；条码/容器一致性测试通过；截图 `10`、`11` |
| 8 单据流转引擎 | 部分通过 | 流转配置页面正常；拉单、下推、回写、幂等、深度限制等由集成测试覆盖；截图 `07` |
| 9 库存中心与内核 | 部分通过 | 现存量、流水、锁定、越序、核对、追溯页面烟测；11.2、负库存、冲销、FIFO、C-01～C-04 测试通过；截图 `12`、`13` |
| 10 采购收发 | 部分通过 | 采购订单等低代码页面可打开；P1～P5 与 P2～P4 收货路径由集成测试覆盖；截图 `14` |
| 11 销售 / 其他 / 报废 | 部分通过 | 销售订单页面可打开；销售/其他出入库规则由后端集成测试覆盖；截图 `15` |
| 12 调拨 / 盘点 | 部分通过 | 调拨、盘点计划页面可打开；在途、调入确认、冻结、复盘等由测试覆盖；截图 `16`、`17` |
| 13 PDA | 部分通过 | PDA 单元/组件测试与后端 PDA 流程测试通过；本轮未完成真机或完整逐流程手工操作 |

截图清单：`01-dashboard.png` 至 `17-stocktake-plan.png`，保存于 `docs/acceptance/screenshots/`。

## 5. 编译警告

后端 60 个警告已逐项审阅：真实风险项已修复；剩余主要是测试构造、第三方注解、可空注解上下文或兼容性提示，不改变运行行为，未采用全局关闭警告的方式处理。具体审阅结论见本轮 Git 提交说明。

## 6. 已知限制、风险与待决定事项

1. **最重要限制**：第 16 节要求的逐条全链路手工业务验收尚未完全执行。本报告不把这些条目标记为完全通过；当前证据是“页面烟测 + 自动化集成测试”。
2. 验收环境使用独立端口 5100/5273/5274；后端数据库隔离方式仍建议复核，避免与开发实例共用 `admin.db` 后污染开发数据。
3. `InvCheckResultDto` 没有 `diffType` 字段，库存核对差异类型当前通过 `direction` 字段返回（如 `balance_over`、`invariant_violation`、`transit_invalid`）。这是现有 API 契约；如 Spec 希望字段名为 `diffType`，需要单独决定是否改 API 并写兼容迁移。
4. Web 测试稳定性依赖 `maxWorkers: 4`。这是环境资源竞争下的工程折中，不代表业务缺陷；在更高性能 CI 上可重新评估。
5. 需要用户决定：是否接受当前“自动化集成测试 + 页面烟测”的验收深度，还是继续安排一轮完整业务单据录入式手工验收（重点第 10～13 期）。

## 7. 交付位置

- 测试缺口清单：`docs/plans/test-gap.md`
- 验收截图：`docs/acceptance/screenshots/`
- 本报告：`docs/acceptance/completion-report.md`
- 全部代码与测试均在本地分支 `quality/final-acceptance-2026-12-01`，未推送。
