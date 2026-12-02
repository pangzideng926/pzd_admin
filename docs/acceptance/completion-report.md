# pzd-admin 质量收尾完成报告

日期：2026-12-02  
分支：`main`（未推送）

## 1. 最终验证结果

| 范围 | 命令 / 检查 | 最终结果 |
|---|---|---|
| 后端测试 | `dotnet test server/Admin.Tests -c Release` | 313 / 313 通过，0 失败，0 跳过 |
| Web 测试 | `cd web; npm run test` | 34 个测试文件、223 / 223 通过 |
| Web lint | `cd web; npm run lint` | exit 0 |
| Web 构建 | `cd web; npm run build` | exit 0 |
| PDA 测试 | `cd pda; npm run test` | 3 个测试文件、19 / 19 通过 |
| PDA lint | `cd pda; npm run lint` | exit 0 |
| PDA 构建 | `cd pda; npm run build` | exit 0 |
| 依赖漏洞 | `dotnet list package --vulnerable`（含间接依赖） | 三个 .NET 项目均无已知漏洞包；NU1902/NU1903 已消除 |
| UI 自动化第 1–2 期 | `cd ui-tests; node test-phase1-2.mjs` | 16 / 16 通过 |
| UI 自动化第 3–4 期 | `cd ui-tests; node test-phase3-4.mjs` | 11 / 11 通过 |
| UI 自动化第 5 期 | `cd ui-tests; node test-phase5.mjs` | 5 / 5 通过 |
| UI 自动化第 6–7 期 | `cd ui-tests; node test-phase6-7.mjs` | 12 / 12 通过 |
| UI 自动化第 8–9 期 | `cd ui-tests; node test-phase8-9.mjs` | 8 / 8 通过 |
| UI 自动化第 10 期 | `cd ui-tests; node test-phase10.mjs` | 33 / 33 通过 |
| UI 自动化第 11 期 | `cd ui-tests; node test-phase11.mjs` | 52 / 52 通过 |
| UI 自动化第 12 期 | `cd ui-tests; node test-phase12.mjs` | 25 / 25 通过 |
| UI 自动化第 13 期 | `cd ui-tests; node test-phase13-pda.mjs` | 12 / 12 通过 |

说明：

- Web 重型 UI 测试在 jsdom 高并发环境下存在资源竞争型随机超时；已将 Vitest `maxWorkers` 上限固定为 4 并将 `testTimeout` 调整为 `15000ms`，同时在重型用例中使用 `userEvent.setup({ delay: null, skipHover: true })`，全量测试稳定通过。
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
15. 库存一致性、FIFO、条码容器、采购 P2～P4 等测试在补强过程中发现的边界问题已按小步提交修复，详见 Git 历史。
16. **低代码命令管线时钟统一**（2026-12-02 技术债收尾）：`LowCodeCommandPipeline` 幂等判断与审核/操作时间戳统一改用注入 `TimeProvider`（与 `DocumentCommandService` 一致，`DateTime.UtcNow` 残留清零），并在 `LowCodeCommandPipelineTests` 与 `DocumentKernelTests` 补充冻结历史时间重放测试。
17. **测试缺口清零**（2026-12-02 技术债收尾）：补齐采购暂收两入口共享池与纯条码拆分/合并/换码库存守恒断言（更新 `docs/plans/test-gap.md`），后端 `Admin.Tests` 全量 `313/313` 通过。
18. **Web 无源新建提示与调拨详情页调入确认**（2026-12-02 技术债收尾）：`RuntimeDetailView` 对存在来源约束（`sourceRequired`）的页面在无源新建时展示提示横幅并在拉单后自动隐藏，同时在详情页工具栏补齐 `调入确认` 入口；新增 2 个 Vitest 组件测试（Web 总计 `223/223`）。
19. **第 1～9 期 UI 自动化全覆盖及洁净库对齐**（2026-12-02 收尾）：补齐 `test-phase1-2.mjs`（16/16）、`test-phase3-4.mjs`（11/11）、`test-phase5.mjs`（5/5）、`test-phase6-7.mjs`（12/12）、`test-phase8-9.mjs`（8/8）共 52 条真实浏览器断言，并将 `ui-tests/helpers/fixtures.mjs` 中 `UI-MEL01`/`UI-MSL01` 名称对齐 `P10` 前缀以修复洁净库重跑时的 lookup 错配；同时在 `web/vite.config.ts` 将 `testTimeout` 放宽至 `15000ms` 消除重型 jsdom 用例 5s 边界超时。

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
- UI 自动化：`ui-tests/test-phase1-2.mjs`、`test-phase3-4.mjs`、`test-phase5.mjs`、`test-phase6-7.mjs`、`test-phase8-9.mjs`、`test-phase10.mjs`、`test-phase11.mjs`、`test-phase12.mjs`、`test-phase13-pda.mjs`，各期报告 `ui-tests/test-phase*-report.md`，截图证据 `ui-tests/shots/`。

## 3. Spec 第 4～13 节完成度

| 节 | 完成度 | 证据 |
|---|---|---|
| 4 技术架构 | 已实现 | `server/`、`web/`、`pda/` 均构建通过；Release 后端可运行 |
| 5 数据库与多租户 | 已实现 | 租户隔离、动态表、迁移和集成测试；后端 313 测试通过；第 1～2 期 UI 实测租户隔离 |
| 6 认证与权限 | 已实现 | 系统页面、9 动作权限、独立权限、数据范围测试与第 1～2 期 UI 实测；本轮另修复刷新误判 403 与无源终审权限种子 |
| 7 通用前端 | 已实现 | AppShell、DataTable、Tree/TreeSelect、查询方案、列设置、汇总导出等 Web 测试与第 3～4 期 UI 实测 |
| 8 低代码平台 | 已实现 | 页面配置、运行时、命令管线、规则、数据源、发布、单据流转测试；UI 自动化覆盖第 3～4、8、10～12 期全链路；截图 `06`、`07`、`09`、`14` 及 `ph03-*`、`ph04-*`、`ph08-*` |
| 9 系统底座 | 已实现 | 日志（含 TraceId 串联与脱敏）、参数多维覆盖、编号（本轮修复双计数器缺陷）、Outbox、任务流转页面、测试与第 1～2 期 UI 实测；截图 `03`～`05`、`ph02-*` |
| 10 打印 | 已实现 | 模板（单据/标签设计器）、打印绑定、批量分页预览、普通/补打审计请求测试与第 5 期 UI 实测；截图 `08`、`ph05-*` |
| 11 库存与条码 | 已实现 | 过账内核、负库存、冲销、FIFO、一致性核对（C-01～C-04）、正反向追溯、锁定解锁、容器、拆合并换码测试与第 7、9 期 UI 实测；截图 `10`～`13`、`ph07-*`、`ph09-*` |
| 12 仓储业务 | 已实现 | 采购、销售、其他出入库、报废、调拨、盘点测试；UI 自动化第 10～12 期全链路通过；截图 `14`～`17` |
| 13 PDA | 已实现 | PDA 单元/组件测试 19/19、后端 PDA 流程测试、UI 自动化 12/12 全作业链路通过 |

## 4. 第 16 节逐期验收记录

本轮完成了 Release 环境启动、Web/PDA 全页面烟测（截图 `docs/acceptance/screenshots/`）以及 Spec 第 16 节第 1～13 期全量 playwright-core + 本机 Chrome 真实浏览器 UI 自动化验收（逐条建单、拉单、审核、执行并断言库存/回写/权限/脱敏/审计与错误提示，截图 `ui-tests/shots/`），第 1～13 期全部达到「通过」。

| 期 | 结果 | 验收记录 |
|---|---|---|
| 1 仓库骨架 / 认证 / 权限 | **通过** | UI 自动化 11 项（见 `test-phase1-2` P1-01~P1-11）：登录、机构树、岗位、字典、9 动作+独立权限矩阵、Org 数据范围、403/接口鉴权拦截、demo/default 多租户隔离；报告 `ui-tests/test-phase1-2-report.md` |
| 2 日志 / 编号 / Outbox / 参数 / 任务 | **通过** | UI 自动化 5 项（见 `test-phase1-2` P2-01~P2-05）：四类日志+密码 `***` 脱敏+TraceId 跨页签串联、编号规则试算连续递增、Outbox 页面、参数维度覆盖增删、任务认领执行完成；报告 `ui-tests/test-phase1-2-report.md` |
| 3 低代码基础 | **通过** | UI 自动化 6 项（P3-01~P3-06）：自动建表主从（双明细）、空行跳过与编辑持久化、明细必填单元格标错与整单回滚、有损 DDL 二次确认、绑定 `demo_order` + `ext_` 扩展字段读写；报告 `ui-tests/test-phase3-4-report.md` |
| 4 低代码进阶 | **通过** | UI 自动化 5 项（P4-01~P4-05）：JSON Logic 自动计算与校验阻断、确认/驳回/审核/挂起/解除/关闭/重开全流转、SQL 数据源试运行与 `@tenant_id`/写 SQL 拦截、查询方案/列设置/本页与全部合计/`.xlsx`/`.csv` 导出、字段隐藏/只读前后端一致；报告 `ui-tests/test-phase3-4-report.md` |
| 5 打印 | **通过** | UI 自动化 5 项（P5-01~P5-05）：单据与标签模板创建、标签纸张锁定提示与设计器保存、低代码打印绑定发布、多单据多明细批量分页预览（`papers=2`）、普通打印与补打在 `/print/requests` 留痕且不改单据状态进度；报告 `ui-tests/test-phase5-report.md` |
| 6 基础数据 | **通过** | UI 自动化 5 项（P6-01~P6-05）：仓库/库位/往来单位/包装规格/容器类型低代码维护、物料含场景默认仓位明细保存、BOM 自引用环路拦截、CSV 导入整批拦截无效行、已有条码后修改物料管控类型被拒；报告 `ui-tests/test-phase6-7-report.md` |
| 7 条码中心 | **通过** | UI 自动化 7 项（P7-01~P7-07）：生成 1000 张批号码及前 100 张受保护批量预览、补打计数留痕、拆分、换码+上下游溯源、批量合并、未入库作废 vs 在库禁作废、容器生成/防重装箱/扫码解析/转箱/拆箱；报告 `ui-tests/test-phase6-7-report.md` |
| 8 单据流转引擎 | **通过** | UI 自动化 4 项（P8-01~P8-04）：流转配置页新建手动拉单与自动推单（降级草稿+待办且不回滚来源单）、超额拉单拦截、多来源选单分摊、审核回写/反审核冲回/上游被引用保护与上下游追溯抽屉；报告 `ui-tests/test-phase8-9-report.md` |
| 9 库存中心与内核 | **通过** | UI 自动化 4 项（P9-01~P9-04）：现存量四维与在库条码下钻、锁定/分批解锁及超解拦截、负库存出库拦截/反执行冲销/调拨在途与流水查询、FIFO 越序记录/一致性核对手动执行/正反向库存追溯；报告 `ui-tests/test-phase8-9-report.md` |
| 10 采购收发 | **通过** | UI 自动化 33/33：P1 直入（含反审核冲回/重审恢复）、P2 送货链、P3/P4 暂收链、P5 严控 IQC 检验入库、严控拦截、采购退货执行出库；库存、回写、错误提示逐条断言；报告 `ui-tests/test-phase10-report.md` |
| 11 销售 / 其他 / 报废 | **通过** | UI 自动化 52/52：销售发货执行过账与回写、库存不足原子性拒绝、有源/无源退货、其他出入库累计控制与申请单自动关闭、报废转仓锁库存迁移；报告 `ui-tests/test-phase11-report.md` |
| 12 调拨 / 盘点 | **通过** | UI 自动化 25/25：同仓移库审核/执行两步制、跨仓拦截、仓间调拨在途与调入方限制、超调 422、盘点冻结拦截出库/差异原因必填/调整过账/自动解冻；报告 `ui-tests/test-phase12-report.md` |
| 13 PDA | **通过** | UI 自动化 12/12：登录、条码生成、万能扫码解析、采购/销售/移库/盘点/装箱作业、幂等弱网恢复、离线禁止提交、现存量与履历追溯；报告 `ui-tests/test-phase13-pda-report.md` |

说明：第 1～13 期均已通过「后端/前端自动化测试 + 隔离库真实浏览器 UI 自动化全链路验收」，所有期次均标记 **通过**。

## 5. 编译警告

后端警告已逐项审阅：真实风险项已修复；剩余主要是测试构造、第三方注解、可空注解上下文或兼容性提示，不改变运行行为，未采用全局关闭警告的方式处理。本轮修复后的服务端改动编译 0 警告 0 错误。

## 6. 已知限制、风险与待决定事项

1. ~~采购退货执行出库只能动用质量不合格锁~~：**已修复**（见第 2 节第 8 条），出库执行现在先消耗允许动用的锁、不足部分动可用库存；正常库存退货已可执行。
2. ~~Web 端「调入确认」没有数量、库位或少收原因输入入口~~：**已补齐**（见第 2 节第 9 条、第 18 条），列表与详情页工具栏均已提供逐行数量/库位/少收原因录入对话框并验证。遗留设计限制：批量多选调拨单时改为提示只选一张（行级数量无法套用多单）。
3. ~~lookup 关键字搜索不匹配业务编码~~：**已修复**（见第 2 节第 9 条），page 类型 lookup 按编码/名称均可命中。
4. ~~无源退货徽标永不显示及新建无源入口缺少提示~~：**已修复**（见第 2 节第 10 条、第 18 条），系统绑定单据列表现在投影 `noSource` 并支持来源筛选；详情抽屉/页面在存在来源约束且无源新建时亦展示 `nosource-create-hint` 提示横幅并在拉单后自动隐藏。
5. ~~库存核对差异类型字段名~~：**已改名**（见第 2 节第 11 条），`direction` 已改为 `diffType` 并含幂等数据迁移。
6. Web 测试稳定性依赖 `maxWorkers: 4` 与 `testTimeout: 15000`：重型多 Tab jsdom 用例单用例约 2～5 秒，保留上述 Vitest 并发与超时配置可消除本机高负载下 5s 边界超时。
7. ~~低代码命令管线与单据命令服务幂等重放墙钟不一致~~：**已修复**（见第 2 节第 16 条），`LowCodeCommandPipeline` 与 `DocumentCommandService` 均已统一使用注入 `TimeProvider`（0 处 `DateTime.UtcNow` 残留），冻结历史时间重放测试已通过。
8. 验收环境（5100/5273/5274 + `.ui-acceptance/`）为隔离实例，与开发实例互不影响；`.ui-acceptance/` 与 `.tmp/` 已加入 `.gitignore` 不提交。vite dev server 需加 `--host 127.0.0.1` 才能被 playwright 以 127.0.0.1 访问（默认只绑 IPv6 `::1`）。验收后端若直接从 `bin/Release` 输出目录运行会锁住后续构建，应从拷贝目录启动。
9. **UI 自动化单库顺序执行约束**：第 9 期 `P9-04` 手动执行一致性核对会按 Spec §11.3 `C-01` 检查所有已启用单品/批次条码物料，第 10～12 期 Web 过账不含条码；因此在同一 `.ui-acceptance/ui-acceptance.db` 上顺序执行回归时，须先运行第 1–9 期再运行第 10–13 期（或重置洁净验收库后按序执行）。

## 7. 交付位置

- 测试缺口清单：`docs/plans/test-gap.md`（已知缺口已清零）
- 验收截图（页面烟测）：`docs/acceptance/screenshots/`
- UI 自动化套件与证据：`ui-tests/`（第 1–13 期全部测试、报告、`shots/` 截图、`HELPERS.md` 框架文档）
- 本报告：`docs/acceptance/completion-report.md`
- 全部代码与测试均在本地分支 `main`，未推送。
