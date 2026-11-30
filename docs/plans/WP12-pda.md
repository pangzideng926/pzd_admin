# WP12 实施计划：PDA 薄层接口与 Capacitor + React 移动端作业应用（Spec §13）

> 对应验收期：Spec §16 第 13 期（PDA：确定技术栈、PDA 底座以及第 10～12 期全部流程的 PDA 作业）。

## 1. PDA 技术栈选型 ADR（Spec §13 L1323）

| 评估维度 | 方案 A：Capacitor + React + Vite（**选定**） | 方案 B：React Native / Expo | 方案 C：原生 Android（Kotlin + Compose） |
|---|---|---|---|
| **复用 `web/src/shared/`** | **100% 源码级直连**（`@shared -> ../web/src/shared`） | 可复用 TS 逻辑，但需 Metro 额外跨包配置 | 0%（需重写 DTO / API / 权限两套代码） |
| **团队与技术栈一致性** | React 19 + TS 5.9 + Tailwind 4 + Zustand + TanStack Query 全统一 | React Native 原生组件体系不同 | 完全异构语言栈 |
| **工业 PDA 扫码头接入** | 完美兼容 HID 键盘楔与 Android DataWedge Broadcast Intent 桥接 | 需原生插件 | 最底层原生态控制 |
| **自动化测试与浏览器实测** | Vitest 完整 DOM 测试 + Vite Dev 真实移动视口端到端验收 | 仅逻辑层与 Expo Web，难以直测原生行为 | 本环境无 Android SDK / Emulator，无法执行端到端可视化实测 |
| **离线包与 APK 打包** | `pda/capacitor.config.ts` 一键 `npx cap sync android` 输出原生工程 | 依赖 EAS 或本地 Android SDK | 依赖本地 Gradle + Android SDK |

**架构决策**：选用 **Capacitor + React 19 + Vite + Tailwind 4** 建设独立移动端前端工程 `pda/`，与仓库根下服务端薄层 `/api/v1/pda/*` 解耦；若未来切换 React Native 或原生 Android 壳层，后端 API 契约与 `web/src/shared/` 完全保留复用。

---

## 2. 后端 `/api/v1/pda/*` 薄层架构（Spec §13）

1. **薄层委派纪律**：100% 复用 `IDocumentCommands`、`IScanResolverService`、`IBarcodeGenerationService`、`IBarcodeOperationService`、`IContainerService`、`IInventoryQueryService`、`ITaskService`、`IParamResolver`、`IDocTypeRegistry`；不重写任何仓储校验、过账或流转规则，也不得修改 `Features/Documents/{Core,SystemBinding,Gates}/**`。
2. **强制幂等与超时协议**：
   - 所有写入类接口强制校验请求头 `Idempotency-Key`（缺省或空白一律 HTTP `400`）；
   - 借助 `lc_command_request` + `IDbLockManager.ExecuteImmediateAsync` 保证同键只执行一次，重放返回首次结果并设 `Duplicated = true` 与响应头 `X-Idempotent-Replayed: true`；
   - 提供只读查询接口 `GET /api/v1/pda/requests/{key}`：查到返回完整首次响应快照（`Found = true, Status = "completed"`），未查到返回 `Found = false, Status = "not_found"`，绝不自动重发。
3. **业务去重 (`PdaBizDedupService`)**：
   - 同条码不能同时出现在两张未完成（`DocStatus != Closed && Progress != Completed && !IsReversed`）的暂收单或入库单中，冲突抛 `422`；
   - 同一容器码在同一张单据中只能扫入一次，重复抛 `422`。
4. **扫码上下文校验 (`POST /api/v1/pda/scan`)**：
   - 扫码解析条码/容器/物料/库位后按预期物料或目标单据行校验，物料不符直接返回 `Valid = false` 与明确中文原因（如 `"扫到的物料是 M-002，与订单物料不符"`），容器自动展开 `ExpandedBarcodes`。

---

## 3. 移动端 `pda/` 工程与作业清单

- **底座 (`pda/src/core/`)**：
  - `pdaHttp.ts`（基于 `@shared/api/client` 与 `@shared/api/endpoints`，登录固定 `client: 'app'`）；
  - `pdaAuthStore.ts`（鉴权、权限 `@shared/auth/permissions`、移动菜单与网络在线状态）；
  - `pdaSubmitGuard.ts`（`usePdaSubmit`：离线禁提、自动 `Idempotency-Key`、超时标 `pending_confirm` 禁自动重发、手动查结果 `GET /api/v1/pda/requests/{key}`）；
  - `pdaScanner.ts`（`usePdaScanner`：HID 键盘楔 + Android Broadcast Bridge + 触屏扫码 + 红/绿实时反馈条）。
- **作业页面 (`pda/src/pages/`)**：
  1. 登录与工作台（`client = app`，仅展示 `Mobile | All` 入口）；
  2. 扫码解析（`ScanResolvePage`）；
  3. 采购收货与入库（P1–P5，`PurchaseWorkPage`）；
  4. 销售发货与退货（`SalesWorkPage`）；
  5. 同仓移库、上架与仓间调拨调出/调入确认（`MoveTransferWorkPage`）；
  6. 其他出入库与报废执行（`OtherScrapWorkPage`）；
  7. 盘点扫码录入初复盘并提交（`StocktakeWorkPage`）；
  8. 条码现场生成/补打/拆分/合并（`BarcodeWorkPage`）；
  9. 容器装箱/拆箱/转箱（`ContainerWorkPage`）；
  10. 现存量与条码履历查询（`InventoryQueryPage`）。

---

## 4. 验证与验收标准

- 后端：`PdaFlowTests` 覆盖 `client=app` 菜单过滤、缺 `Idempotency-Key` 400、同键重放、`GET /requests/{key}` 超时恢复、跨单条码/同单容器去重 422、物料不符提示及全套仓储作业委托调用；全库 `dotnet test server/Admin.slnx` 0 失败、0 跳过。
- PDA 前端：`npm run lint`、`npx tsc -b`、`npx vitest run`、`npm run build` 0 错误全通过；真实移动视口（`http://localhost:5174` + `http://localhost:5000`）浏览器端到端走通无 500 与 Console Error。
