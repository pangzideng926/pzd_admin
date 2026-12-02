# pzd-admin 质量收尾完成报告

日期：2026-12-01  
分支：`quality/final-acceptance-2026-12-01`（未推送）

## 1. 最终验证结果

| 范围 | 命令 / 检查 | 最终结果 |
|---|---|---|
| 后端测试 | `dotnet test server/Admin.Tests -c Release` | 309 / 309 通过，0 失败，0 跳过 |
| Web 测试 | `cd web; npm run test` | 34 个测试文件、221 / 221 通过 |
| Web lint | `cd web; npm run lint` | exit 0 |
| Web 构建 | `cd web; npm run build` | exit 0 |
| PDA 测试 | `cd pda; npm run test` | 3 个测试文件、19 / 19 通过 |
| PDA lint | `cd pda; npm run lint` | exit 0 |
| PDA 构建 | `cd pda; npm run build` | exit 0 |
| 依赖漏洞 | `dotnet list package --vulnerable`（含间接依赖） | 三个 .NET 项目均无已知漏洞包；NU1902/NU1903 已消除 |
| UI 自动化第 10 期 | `cd ui-tests; node test-phase10.mjs` | 33 / 33 通过 |
| UI 自动化第 11 期 | `cd ui-tests; node test-phase11.mjs` | 52 / 52 通过 |
| UI 自动化第 12 期 | `cd ui-tests; node test-phase12.mjs` | 25 / 25 通过 |
| UI 自动化第 13 期 | `cd ui-tests; node test-phase13-pda.mjs` | 12 / 12 通过（连续两轮） |

说明：

- Web 重型 UI 测试在 jsdom 高并发环境下存在资源竞争型随机超时；已将 Vitest worker 上限固定为 4，并在重型用例中使用 `userEvent.setup({ delay: null, skipHover: true })`。限制 4 worker 后全量测试稳定通过。
- UI 自动化采用 playwright-core@1.65.1 + 本机 Chrome，在隔离验收环境执行：后端 Release 构建端口 5100（独立 SQLite 库 `.ui-acceptance/ui-acceptance.db`，环境变量覆盖连接串）、web 端口 5273、pda 端口 5274（`web/pda` 下 `vite.acceptance.config.ts`）。全部为真实浏览器操作页面，覆盖建单、拉单、审核、执行、库存与回写断言。框架用法与页面交互规律见 `ui-tests/HELPERS.md`。

## 2. 本轮修复与测试补强

### 已修复缺陷

1. VSTest 在受限 Windows 环境无法打开父进程句柄，导致后端测试无法启动；在 `server/Admin.Tests/Admin.Tests.csproj` 禁用父进程监视。
2. `System.Security.Cryptography.Pkcs` 8.0.1 存在 NU1902/NU1903；在 `Admin.Framework` 显式升级并锁定到 10.0.15。
3. Web 低代码配置等重型测试在 worker 资源竞争下随机超时；调整测试交互配置和 Vitest worker 数。
4. 刷新或直接访问受保护页面时，`/auth/me` 尚未完成初始化，前端权限守卫把已授权用户短暂误判为 403；现在等待会话初始化后再判定，并新增回归测试 `web/src/app/router.test.tsx`。
5. **PDA 前端与后端接口契约错位**（UI 自动化第 13 期发现）：待办列表分页对象被按数组解析导致采购/销售/其他出入库/盘点待办恒为空；单据详情包装结构未解包；盘点提交字段与后端契约不符；条码行误用来源单行 ID；全局待确认横幅与作业页 footer 状态不同步。已全部修复并补回归测试。
6. **无源单据终审权限未种子化**（UI 自动化第 13 期发现）：`oth_in`、`oth_out`、`inv_scrap` 缺少 `audit_no_source` 独立权限种子，任何角色对无源其他出入库终审均 403；已参考销退做法补齐幂等种子。
7. **单据编号双计数器命名空间分裂**（UI 自动化第 11 期发现，严重）：低代码管线（Web UI）用 `lc_{page}_doc_no` 规则计数，内核/PDA 直连用单据类型 NumberRule（如 `oth_in_no`）计数，同号段互不占位；避让循环的计数推进随外层事务回滚，内核领先超过避让窗口后 UI 创建该类单据永久性 422。修复为低代码单据页与内核共享同一 NumberRule 计数器，并新增幂等迁移 `DocumentSerialNumberNamespaceMigrator` 合并存量计数（取最大值、不回退、可重复执行）。新增集成测试复现并验证，后端测试总数 298 → 300。
8. **出库执行锁语义偏差**（UI 自动化第 10 期发现，用户确认后按推荐口径修复）：声明了 `AllowedLockReasons` 的出库（采购退货、报废）此前只能动用锁定库存，正常可用库存的退货/报废完全无法执行。过账内核改为混合消耗：先消耗允许动用的锁、不足部分动可用库存，校验前置保证原子性，错误提示携带可动用锁定与可用量双口径；不允许的锁原因仍不得动用，待核维度拦截与纯锁路径行为不变。新增 6 个内核用例（修复前按预期失败），调整 1 个固化旧语义的用例；后端测试总数 300 → 306。UI 端到端验证：不加锁的正常库存退货执行成功、库存与回写正确，第 10 期套件复跑 33/33。
9. **出库执行锁语义补齐后的两项用户确认改进**：
   - **lookup 关键字搜索纳入业务编码**：page 类型 lookup 的 valueField 通常是雪花 id、labelField 是名称，按业务编码（如 `UI-SUP01`）搜索永远命中为空。修复后在原有 label/value 匹配上追加 code 列（以页面配置/系统元数据为准且未被字段权限隐藏），行为完全 additive；后端 307/307，验收环境实测编码/名称搜索均正确。
   - **Web 调入确认支持部分调入**：仓间调拨「调入确认」原按剩余在途全额静默确认，现弹出逐行录入对话框——数量默认填满剩余在途可改、填 0 跳过该行、可按目标仓库选库位、部分调入强制少收原因；后端契约无需改动（本就支持 lineQtys/lineLocations/reason）。web 220/220（新增 3 个组件测试），端到端 18/18 验证两行部分调入、跳过、二次调入默认量刷新与单据自动关闭。
10. **系统绑定单据列表不投影 noSource**（用户确认修复）：`no_source` 投影/筛选门控此前仅覆盖非系统存储页面，而全部 WMS 单据页面均为系统绑定存储，导致列表接口从不返回 `noSource`，「无源」徽标与来源筛选在生产上永不生效。门控改为按系统源声明的头字段数据驱动判定（无 `no_source` 的主数据系统源不受影响），前端来源筛选不再排除系统存储页面。新增集成测试覆盖投影与正/反向过滤（修复前失败、修复后通过），前端新增系统存储场景测试。
11. **库存一致性核对差异类型字段改名 diffType**（用户确认改名）：`inv_check_result.direction` 实际承载差异分类（`balance_over`、`invariant_violation`、`transit_invalid` 等）而非单纯方向，字段名不副实。实体/服务/DTO/前端统一改名 `diffType`（流水 in/out 方向与追溯 forward/backward 等正确用法保持不动）；`InventorySchemaMigrator` 新增幂等数据迁移——CodeFirst 补齐 `diff_type` 列后把旧 `direction` 数据拷入，旧列保留不再读写，可重复执行。迁移路径以手工构造旧版结构的集成测试验证（含幂等重跑），并在验收库上以合成旧数据实测：迁移后 API 返回 `diffType` 且不再含 `direction`。
12. **条码幂等重放时钟不一致（时间炸弹）**：`TryReplayIdempotentAsync` 用墙钟 `DateTime.UtcNow` 判断幂等记录过期，保存侧却按注入 TimeProvider 计算 ExpireAt；测试冻结时间 +24h 的真实时刻一到（2026-12-01 16:00 起），重放必然判过期，同一测试上午通过下午失败。重放改用与保存一致的注入时钟（条码生成/操作/容器 10 处调用点），生产行为不变，BarcodeDomainTests 17/17。
13. **PDA 提交守卫 effect 同步写法触发 lint 错误**（12-02 本地全量复跑发现）：be36e1a 用 `useEffect` 把全局 store 同步进本地 state，触发 `react-hooks/set-state-in-effect` 错误——此前报告的 lint 通过实际未覆盖该提交的最终代码。改为渲染期派生（横幅成功/重置后的 footer 状态不再拷贝进本地 state），并修正 submit 锁定判定只看全局 store（原写法下横幅重置后本地残留状态会导致永久无法提交）。pda lint 0、19/19、build 通过。
14. **第 12 期 UI 验收未适配调入确认对话框的回归**（12-02 本地全量复跑发现）：4baf998 加入逐行录入对话框后第 12 期从未完整复跑，P12-10/12/13 因对话框无人确认而失败。测试改为等待「确认调入」按钮可用后点击（默认全额调入语义不变），25/25 恢复全绿；非调入方拦截在新对话框路径下仍正确呈现 422。
13. 库存一致性、FIFO、条码容器、采购 P2～P4 等测试在补强过程中发现的边界问题已按小步提交修复，详见 Git 历史。

### 关键测试证据

- 测试缺口清单：`docs/plans/test-gap.md`
- 库存中心：`server/Admin.Tests/Integration/InventoryCenterIntegrationTests.cs`
  - `ConsistencyCheck_ShouldDetectC01ToC04Mismatches_MarkNeedsCheck_And_BlockOutbound`
  - FIFO warn / strict / strict_by_day、越序原因、授权人与独立权限
- 条码与容器：`server/Admin.Tests/Unit/Inventory/InventoryPostingKernelTests.cs`
  - `Barcode_Container_SplitIssue_Reverse_And_ReplaceHook_ShouldMaintainConsistency`
- 采购收发：`server/Admin.Tests/Integration/PurchaseReceivingIntegrationTests.cs`
  - P1～P5 收货路径、P2～P4 上限、暂收 pool、IQC 拦截、回写与冲回
- 编号统一：`server/Admin.Tests/Integration/DocumentSerialNumberNamespaceIntegrationTests.cs`
- 单据流转 / 命令管线：`LowCodeCommandPipelineTests`、`LowCodeTransitionEngineTests`
- PDA：`PdaFlowTests` 与 `pda/src/__tests__/`
- 共享 JSON Logic 用例：`docs/test-fixtures/`，同时由 Vitest 与 xUnit 执行。
- UI 自动化：`ui-tests/test-phase10.mjs`、`test-phase11.mjs`、`test-phase12.mjs`、`test-phase13-pda.mjs`，各期报告 `ui-tests/test-phase1*-report.md`，截图证据 `ui-tests/shots/`。

## 3. Spec 第 4～13 节完成度

| 节 | 完成度 | 证据 |
|---|---|---|
| 4 技术架构 | 已实现 | `server/`、`web/`、`pda/` 均构建通过；Release 后端可运行 |
| 5 数据库与多租户 | 已实现 | 租户隔离、动态表、迁移和集成测试；后端 306 测试通过 |
| 6 认证与权限 | 已实现 | 系统页面、9 动作权限、独立权限、数据范围测试；本轮另修复刷新误判 403 与无源终审权限种子 |
| 7 通用前端 | 已实现 | AppShell、DataTable、Tree/TreeSelect、查询方案、列设置等 Web 测试通过 |
| 8 低代码平台 | 已实现 | 页面配置、运行时、命令管线、规则、数据源、发布等测试；UI 自动化覆盖建单/拉单/审核全链路；截图 `06`、`07`、`09`、`14` |
| 9 系统底座 | 已实现 | 日志、参数、编号（本轮修复双计数器缺陷）、Outbox、任务等页面和测试；截图 `03`～`05` |
| 10 打印 | 已实现 | 模板、请求、补打留痕测试；截图 `08` |
| 11 库存与条码 | 已实现 | 过账内核、负库存、冲销、FIFO、一致性、容器、拆合并换码测试；截图 `10`～`13` |
| 12 仓储业务 | 已实现 | 采购、销售、其他出入库、调拨、盘点测试；UI 自动化第 10～12 期全链路通过；截图 `14`～`17` |
| 13 PDA | 已实现 | PDA 单元/组件测试 19/19、后端 PDA 流程测试、UI 自动化 12/12 全作业链路通过 |

## 4. 第 16 节逐期验收记录

本轮完成了 Release 环境启动、Web 登录、主要菜单和关键页面的手工烟测（截图 `docs/acceptance/screenshots/`），并对第 10～13 期用 playwright-core + 本机 Chrome 完成了全链路 UI 自动化验收（真实浏览器逐条录入业务单据、拉单、审核、执行，断言库存数量、回写数量、错误码与错误提示，截图 `ui-tests/shots/`）。第 1～9 期业务规则级验收主要依靠自动化集成测试与页面烟测。

| 期 | 结果 | 验收记录 |
|---|---|---|
| 1 仓库骨架 / 认证 / 权限 | 部分通过 | 登录成功；用户、角色、菜单等页面可访问；权限测试通过；截图 `01`、`02` |
| 2 日志 / 编号 / Outbox / 参数 / 任务 | 部分通过 | 页面烟测通过；后端任务/参数/日志测试通过；编号双计数器缺陷已修复并有集成测试；截图 `03`～`05` |
| 3 低代码基础 | 部分通过 | 页面配置、发布页面列表正常；配置与运行时测试通过；截图 `06`、`09` |
| 4 低代码进阶 | 部分通过 | 单据流转页面正常；JSON Logic、状态流转、字段权限等由测试覆盖；截图 `07` |
| 5 打印 | 部分通过 | 模板页面正常；模板/请求测试通过；截图 `08` |
| 6 基础数据 | 部分通过 | 低代码物料档案页面正常；基础数据测试通过；截图 `09` |
| 7 条码中心 | 部分通过 | 条码生成、记录、容器页面烟测通过；条码/容器一致性测试通过；PDA 端条码生成与装箱 UI 自动化通过；截图 `10`、`11` |
| 8 单据流转引擎 | 部分通过 | 流转配置页面正常；拉单、下推、回写、幂等、深度限制等由集成测试覆盖；UI 自动化各期均含拉单链路实测；截图 `07` |
| 9 库存中心与内核 | 部分通过 | 现存量、流水、锁定、越序、核对、追溯页面烟测；11.2、负库存、冲销、FIFO、C-01～C-04 测试通过；库存断言贯穿 UI 自动化各期；截图 `12`、`13` |
| 10 采购收发 | **通过** | UI 自动化 33/33：P1 直入（含反审核冲回/重审恢复）、P2 送货链、P3/P4 暂收链、P5 严控 IQC 检验入库、严控拦截、采购退货执行出库；库存、回写、错误提示逐条断言；报告 `ui-tests/test-phase10-report.md` |
| 11 销售 / 其他 / 报废 | **通过** | UI 自动化 52/52：销售发货执行过账与回写、库存不足原子性拒绝、有源/无源退货、其他出入库累计控制与申请单自动关闭、报废转仓锁库存迁移；报告 `ui-tests/test-phase11-report.md` |
| 12 调拨 / 盘点 | **通过** | UI 自动化 25/25：同仓移库审核/执行两步制、跨仓拦截、仓间调拨在途与调入方限制、超调 422、盘点冻结拦截出库/差异原因必填/调整过账/自动解冻；报告 `ui-tests/test-phase12-report.md` |
| 13 PDA | **通过** | UI 自动化 12/12（连续两轮）：登录、条码生成、万能扫码解析、采购/销售/移库/盘点/装箱作业、幂等弱网恢复、离线禁止提交、现存量与履历追溯；报告 `ui-tests/test-phase13-pda-report.md` |

说明：第 10～13 期验收深度已满足「自动化集成测试 + 页面烟测 + UI 自动化测试」的要求；第 1～9 期为后端集成测试 + 页面烟测，未逐条录入业务单据手工验收，仍标记部分通过。

## 5. 编译警告

后端警告已逐项审阅：真实风险项已修复；剩余主要是测试构造、第三方注解、可空注解上下文或兼容性提示，不改变运行行为，未采用全局关闭警告的方式处理。本轮修复后的服务端改动编译 0 警告 0 错误。

## 6. 已知限制、风险与待决定事项

1. ~~采购退货执行出库只能动用质量不合格锁~~：**已修复**（见第 2 节第 8 条），出库执行现在先消耗允许动用的锁、不足部分动可用库存；正常库存退货已可执行。
2. ~~Web 端「调入确认」没有数量、库位或少收原因输入入口~~：**已补齐**（见第 2 节第 9 条），逐行数量/库位/少收原因录入对话框已实现并验证。遗留设计限制：批量多选调拨单时改为提示只选一张（行级数量无法套用多单），详情页因 action seed 为 batch scope 主入口仍在列表页业务操作。
3. ~~lookup 关键字搜索不匹配业务编码~~：**已修复**（见第 2 节第 9 条），page 类型 lookup 按编码/名称均可命中。
4. ~~无源退货徽标永不显示~~：**已修复**（见第 2 节第 10 条），系统绑定单据列表现在投影 `noSource` 并支持来源筛选；新建抽屉没有无源入口提示仍属已知 UX 限制，不影响功能。
5. ~~库存核对差异类型字段名~~：**已改名**（见第 2 节第 11 条），`direction` 已改为 `diffType` 并含幂等数据迁移。
6. Web 测试稳定性依赖 `maxWorkers: 4`。这是环境资源竞争下的工程折中，不代表业务缺陷；在更高性能 CI 上可重新评估。
7. 低代码命令管线（`LowCodeCommandPipeline`）与单据命令服务（`DocumentCommandService`）的幂等重放仍用 `DateTime.UtcNow` 墙钟判断记录过期，与条码服务修复前同款设计不一致；生产环境（TimeProvider.System）行为不受影响，当前亦无测试失败，但若未来测试冻结历史时间重放幂等会复现同类时间炸弹，建议择机对齐注入时钟。
8. 验收环境（5100/5273/5274 + `.ui-acceptance/`）为隔离实例，与开发实例互不影响；`.ui-acceptance/` 与 `.tmp/` 已加入 `.gitignore` 不提交。vite dev server 需加 `--host 127.0.0.1` 才能被 playwright 以 127.0.0.1 访问（默认只绑 IPv6 `::1`）。验收后端若直接从 `bin/Release` 输出目录运行会锁住后续构建，应从拷贝目录启动。

## 7. 交付位置

- 测试缺口清单：`docs/plans/test-gap.md`
- 验收截图（页面烟测）：`docs/acceptance/screenshots/`
- UI 自动化套件与证据：`ui-tests/`（各期测试、报告、`shots/` 截图、`HELPERS.md` 框架文档）
- 本报告：`docs/acceptance/completion-report.md`
- 全部代码与测试均在本地分支 `quality/final-acceptance-2026-12-01`，未推送。
