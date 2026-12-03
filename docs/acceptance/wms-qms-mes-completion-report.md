# pzd-admin WMS + QMS + MES 全阶段（S0–S10）能力交付与验收总报告

基线：`c0aec6b`（一期底座 + WMS 第 1–13 期）→ S0–S10 全阶段演进  
日期：2026-12-03  
依据：[docs/specs/2026-11-30-admin-design.md](file:///docs/specs/2026-11-30-admin-design.md)（§1.1 决策 #79 修订 & §16.1）  
配套运维手册：[docs/ops/wms-qms-mes-operations-and-rollout-manual.md](file:///docs/ops/wms-qms-mes-operations-and-rollout-manual.md)  
一期验收记录：[docs/acceptance/completion-report.md](file:///docs/acceptance/completion-report.md)

---

## 1. 交付范围与架构总览

本阶段交付在已验收的一期底座与 WMS（第 1–13 期）基础上，按 S0–S10 路线图完成了以下三大核心升级：

1. **S0 底座加固与规格升版**：存量 SQLite 库向后兼容升级（`sys_tenant.enable_mes` 默认 0 与 `NULL` 回填）、审核后分批拉单/下推占重去重、Excel `partial` 导入按行隔离跳过、PDA 单品无码拦截与现场自动生码、期初有效期落地与历史未过账单据检测/补过账接口（`/api/v1/documents/legacy-unposted`）、工作台原始字段映射修复及产品设计规格书升版。
2. **S1–S2 WMS 仓储增强**：可参数开关的库存预留（`inv_reservation`，`可用 = 在库 - 锁定 - 预留`，关闭 `inv.enable_reservation` 时 100% 兼容一期直入直出）、拣货单（`wms_pick_list`）与波次拣货（`wms_wave`）、PDA 拣货/缺货/复核打包、上架策略推荐留痕（`wms_putaway_rule`/`wms_putaway_log`）、最小最大补货规则与任务（`wms_replenish_rule`/`wms_replenish_task`）、ABC 分类循环盘点（`wms_material_abc`/`wms_cycle_count_*`）以及库龄/呆滞料/收发存汇总报表。
3. **S3–S5 / S7 / S9 MES 制造执行（租户可选模块，决策 #79）**：由 `sys_tenant.enable_mes`（`INTEGER NOT NULL DEFAULT 0`）通过 `MesFeatureGuard` 统一裁剪菜单树、权限码、后端 MES/生产基础 API、PDA 工位/安灯入口及单据类型；覆盖 BOM/工艺路线版本审核与替代料、工作中心与班次、工单与工序展开及齐套检查、生产领/退/补料、倒扣料引擎与 WIP 在制账、派工排程、报工与冲回、PDA 工位作业、生产看板、完工入库、生产谱系追溯与召回一键冻结，以及 S9 可选设备台账/点检保养/安灯升级链/简版 OEE。
4. **S6 / S8 QMS 质量引擎与闭环**：统一检验方案（`qm_inspect_plan`）、固定/百分比/GB/T 2828.1 AQL 抽样与严宽转移（`Gb2828SamplingEngine`、`qm_aql_switch_state`）、IQC/IPQC/FQC/OQC 与统一门禁 `IQualityGate`、质量异常单（`qm_nc`）、CAPA/8D 与任务超时升级（`qm_capa`、`qm_capa_action`）、供应商质量绩效（`qm_supplier_quality`）与质量帕累托/趋势报表。
5. **S10 收官加固与交付（Wave 6）**：端到端全链路回归与前端 ESLint 清零（`B10-01`）、高频数据库索引加固与并发/压测基准（`B10-02`）、全阶段旧库升级验证、升级预检脚本、试点上线运维手册与交付总报告（`B10-03`）。

> 说明：S0–S10 路线图按 Wave 1–6 共拆分为 **`B0-01`～`B10-03` 合计 49 项细分任务**（涵盖原规划 47 项主待办及拆分细项），下表逐项核实仓库代码、数据库表、API 路由、Web/PDA 入口与测试覆盖。

---

## 2. S0–S10 全量任务交付清单（`B0-01`～`B10-03`）

### 2.1 S0：底座加固与规格升版（`B0-01`～`B0-07`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B0-01` | 存量旧库 `enable_mes` 与非空列平滑升级 | [DatabaseInitializer.cs](file:///server/Admin.Server/Persistence/DatabaseInitializer.cs) | `sys_tenant`（`enable_mes`）、`lc_doc_link`、`print_template` | 启动自动迁移 | 全局生效 | [SchemaUpgradeMigrationTests.cs](file:///server/Admin.Tests/Integration/SchemaUpgradeMigrationTests.cs) |
| `B0-02` | 审核后分批拉单/下推占用重复扣减修复 | `server/Admin.Server/Features/LowCode/Transitions/` | `lc_doc_link`、`lc_push_log`、`lc_writeback_log` | `/api/v1/lc/transitions`、`/api/v1/lc` | `/lc/transitions`、`/lc/{page}` | [LowCodeTransitionEngineTests.cs](file:///server/Admin.Tests/Integration/LowCodeTransitionEngineTests.cs) |
| `B0-03` | 导入 `partial` 模式分组拆分与错行跳过返回全量错误 | [LowCodeImportService.cs](file:///server/Admin.Server/Features/LowCode/Runtime/LowCodeImportService.cs) | `lc_import_log`、`lc_import_mapping` | `/api/v1/lc`（导入端点） | `/lc/{page}`、`/onboarding` | [LowCodeExcelExportImportTests.cs](file:///server/Admin.Tests/Integration/LowCodeExcelExportImportTests.cs) |
| `B0-04` | PDA 单品物料禁无码入账与手填数量自动生码补打 | `server/Admin.Server/Features/Pda/Services/` | `bc_barcode`、`bc_generate_batch`、`print_request` | `/api/v1/pda` | PDA `/work/purchase`、`/work/barcode` | [PdaFlowTests.cs](file:///server/Admin.Tests/Integration/PdaFlowTests.cs)、[pdaPages.test.tsx](file:///pda/src/__tests__/pdaPages.test.tsx) |
| `B0-05` | 期初库存单有效期 `expire_date` 落地库存维度 | `server/Admin.Server/Features/Warehouse/Opening/`、`InventorySchemaMigrator.cs` | `inv_balance`、`wms_opening_*` | `/api/v1/documents`、`/api/v1/inventory` | `/lc/inv_opening`、`/inventory/balances` | [Stage0ExpiryAndLegacyTests.cs](file:///server/Admin.Tests/Integration/Stage0ExpiryAndLegacyTests.cs)、[OnboardingAndOpeningStockTests.cs](file:///server/Admin.Tests/Integration/OnboardingAndOpeningStockTests.cs) |
| `B0-06` | 历史未过账单据检测补录 + 工作台原始文案映射修复 | [DocumentsController.cs](file:///server/Admin.Server/Features/Documents/Controllers/DocumentsController.cs)、`server/Admin.Server/Features/Dashboard/` | `inv_posting`、`sys_log_op` | `/api/v1/documents/legacy-unposted`、`/api/v1/dashboard` | `/dashboard` | [Stage0ExpiryAndLegacyTests.cs](file:///server/Admin.Tests/Integration/Stage0ExpiryAndLegacyTests.cs)、[DashboardTests.cs](file:///server/Admin.Tests/Integration/DashboardTests.cs)、[dashboard.test.tsx](file:///web/src/features/dashboard/dashboard.test.tsx) |
| `B0-07` | 产品设计规格书升版（纳入 WMS+QMS+MES）与协作规范更新 | [2026-11-30-admin-design.md](file:///docs/specs/2026-11-30-admin-design.md)、[AGENTS.md](file:///AGENTS.md) | — | — | — | 文档审阅核验 |

### 2.2 S1：WMS 增强一 — 库存预留、拣货与波次（`B1-01`～`B1-05`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B1-01` | 库存预留表与 `可用 = 在库 − 锁定 − 预留` 口径 | `server/Admin.Server/Features/Inventory/`（`InventoryEntities.cs`、`InventoryParamDefinitionProvider.cs`） | `inv_reservation`、`inv_balance`（`reserved`） | `/api/v1/inventory` | `/inventory/balances` | [InventoryReservationTests.cs](file:///server/Admin.Tests/Integration/InventoryReservationTests.cs) |
| `B1-02` | 销售订单/发货单预留策略（`inv.enable_reservation` 可关闭回退直入直出） | `server/Admin.Server/Features/Warehouse/Sales/` | `inv_reservation`、`wms_sal_order_*`、`wms_sal_delivery_*` | `/api/v1/documents`、`/api/v1/inventory` | `/lc/sal_order`、`/lc/sal_delivery` | [InventoryReservationTests.cs](file:///server/Admin.Tests/Integration/InventoryReservationTests.cs)、[SalesFlowTests.cs](file:///server/Admin.Tests/Integration/SalesFlowTests.cs) |
| `B1-03` | 拣货单管理与预留联动 | `server/Admin.Server/Features/Warehouse/Picking/`（[PickingController.cs](file:///server/Admin.Server/Features/Warehouse/Picking/Controllers/PickingController.cs)） | `wms_pick_list`、`wms_pick_list_line`、`wms_pick_shortage`、`wms_pack_record` | `/api/v1/wms/pick-lists` | `/wms/pick-lists` | [PickingWaveAndPdaTests.cs](file:///server/Admin.Tests/Integration/PickingWaveAndPdaTests.cs)、[picking.test.tsx](file:///web/src/features/warehouse/picking/picking.test.tsx) |
| `B1-04` | 波次合并拣货与释放 | `server/Admin.Server/Features/Warehouse/Picking/`（[WavesController.cs](file:///server/Admin.Server/Features/Warehouse/Picking/Controllers/WavesController.cs)） | `wms_wave`、`wms_wave_order` | `/api/v1/wms/waves` | `/wms/waves` | [PickingWaveAndPdaTests.cs](file:///server/Admin.Tests/Integration/PickingWaveAndPdaTests.cs)、[picking.test.tsx](file:///web/src/features/warehouse/picking/picking.test.tsx) |
| `B1-05` | PDA 拣货、缺货处理、复核与打包闭环 | [PdaController.cs](file:///server/Admin.Server/Features/Pda/Controllers/PdaController.cs)、[PickingWorkPage.tsx](file:///pda/src/pages/PickingWorkPage.tsx) | `wms_pick_list*`、`wms_pick_shortage`、`wms_pack_record` | `/api/v1/pda/picking/*` | PDA `/work/picking` | [PickingWaveAndPdaTests.cs](file:///server/Admin.Tests/Integration/PickingWaveAndPdaTests.cs)、[pdaPicking.test.tsx](file:///pda/src/__tests__/pdaPicking.test.tsx) |

### 2.3 S2：WMS 增强二 — 上架、补货、循环盘点与库存报表（`B2-01`～`B2-04`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B2-01` | 上架策略规则与 PDA 上架推荐/确认留痕 | `server/Admin.Server/Features/Warehouse/PutawayReplenish/`（[PutawayController.cs](file:///server/Admin.Server/Features/Warehouse/PutawayReplenish/Controllers/PutawayController.cs)） | `wms_putaway_rule`、`wms_putaway_log` | `/api/v1/wms/putaway`、`/api/v1/pda/putaway/*` | `/wms/putaway-rules`；PDA `/work/putaway-replenish` | [PutawayAndReplenishmentTests.cs](file:///server/Admin.Tests/Integration/PutawayAndReplenishmentTests.cs)、[putawayReplenish.test.tsx](file:///web/src/features/warehouse/putaway-replenish/putawayReplenish.test.tsx)、[pdaPutawayReplenish.test.tsx](file:///pda/src/__tests__/pdaPutawayReplenish.test.tsx) |
| `B2-02` | 最小最大补货规则、补货任务单与 PDA 补货移库 | `server/Admin.Server/Features/Warehouse/PutawayReplenish/`（[ReplenishmentController.cs](file:///server/Admin.Server/Features/Warehouse/PutawayReplenish/Controllers/ReplenishmentController.cs)） | `wms_replenish_rule`、`wms_replenish_task` | `/api/v1/wms/replenishment`、`/api/v1/pda/replenishment/*` | `/wms/replenishment`；PDA `/work/putaway-replenish` | [PutawayAndReplenishmentTests.cs](file:///server/Admin.Tests/Integration/PutawayAndReplenishmentTests.cs)、[putawayReplenish.test.tsx](file:///web/src/features/warehouse/putaway-replenish/putawayReplenish.test.tsx)、[pdaPutawayReplenish.test.tsx](file:///pda/src/__tests__/pdaPutawayReplenish.test.tsx) |
| `B2-03` | ABC 分类循环盘点规则与自动生成盘点计划 | `server/Admin.Server/Features/Warehouse/Stocktake/CycleCount/`（[CycleCountController.cs](file:///server/Admin.Server/Features/Warehouse/Stocktake/CycleCount/CycleCountController.cs)） | `wms_material_abc`、`wms_cycle_count_rule`、`wms_cycle_count_run_log`、`wms_stk_plan*` | `/api/v1/wms/cycle-count` | `/wms/cycle-count` | [CycleCountAndReportsTests.cs](file:///server/Admin.Tests/Integration/CycleCountAndReportsTests.cs)、[cycleCount.test.tsx](file:///web/src/features/warehouse/cycle-count/cycleCount.test.tsx) |
| `B2-04` | 库龄、呆滞料与收发存汇总报表及导出 | `server/Admin.Server/Features/Inventory/Reports/`（[InventoryReportsController.cs](file:///server/Admin.Server/Features/Inventory/Reports/InventoryReportsController.cs)） | `inv_balance`、`inv_ledger`（只读聚合） | `/api/v1/inventory/reports` | `/inventory/reports` | [CycleCountAndReportsTests.cs](file:///server/Admin.Tests/Integration/CycleCountAndReportsTests.cs)、[inventoryReports.test.tsx](file:///web/src/features/inventory/reports/inventoryReports.test.tsx) |

### 2.4 S3：MES 基础、工单展开与租户开关裁剪（`B3-01`～`B3-06`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B3-01` | BOM 版本审核、有效区间、替代料、多级展开与反查 | [MesBomController.cs](file:///server/Admin.Server/Features/MasterData/Controllers/MesBomController.cs)、`MasterDataSchemaMigrator.cs` | `md_bom`、`md_bom_line`、`md_bom_substitute` | `/api/v1/mes/bom` | `/mes/bom-explode`、`/lc/md_bom` | [MesBomRoutingUpgradeTests.cs](file:///server/Admin.Tests/Integration/MesBomRoutingUpgradeTests.cs)、[mes.test.tsx](file:///web/src/features/mes/mes.test.tsx) |
| `B3-02` | 工艺路线版本审核、工作中心绑定、工时与检验点 | [MesRoutingController.cs](file:///server/Admin.Server/Features/MasterData/Controllers/MesRoutingController.cs)、`MasterDataSchemaMigrator.cs` | `md_routing`、`md_routing_step` | `/api/v1/mes/routing` | `/lc/md_routing` | [MesBomRoutingUpgradeTests.cs](file:///server/Admin.Tests/Integration/MesBomRoutingUpgradeTests.cs) |
| `B3-03` | 工作中心/产线主数据与简化班次日历 | [MesWorkCentersController.cs](file:///server/Admin.Server/Features/Mes/Controllers/MesWorkCentersController.cs)、`MesSchemaMigrator.cs` | `mes_work_center`、`mes_work_center_operation`、`mes_shift_calendar` | `/api/v1/mes` | `/mes/work-centers`、`/mes/shifts` | [MesWorkCenterAndToggleTests.cs](file:///server/Admin.Tests/Integration/MesWorkCenterAndToggleTests.cs)、[mes.test.tsx](file:///web/src/features/mes/mes.test.tsx) |
| `B3-04` | 生产工单创建、BOM/工艺快照、齐套检查、下达/暂停/关闭 | `server/Admin.Server/Features/Mes/WorkOrders/`（[MesWorkOrdersController.cs](file:///server/Admin.Server/Features/Mes/WorkOrders/Controllers/MesWorkOrdersController.cs)） | `mes_work_order`、`mes_wo_material` | `/api/v1/mes/work-orders` | `/mes/work-orders` | [MesWorkOrderTests.cs](file:///server/Admin.Tests/Integration/MesWorkOrderTests.cs)、[mes.test.tsx](file:///web/src/features/mes/mes.test.tsx) |
| `B3-05` | 工单工序展开与工单状态流转 | `server/Admin.Server/Features/Mes/WorkOrders/` | `mes_wo_operation` | `/api/v1/mes/work-orders` | `/mes/work-orders` | [MesWorkOrderTests.cs](file:///server/Admin.Tests/Integration/MesWorkOrderTests.cs) |
| `B3-06` | `sys_tenant.enable_mes` 租户开关全链路裁剪（菜单/权限/API/PDA/单据类型） | [MesFeatureGuard.cs](file:///server/Admin.Server/Features/System/Tenants/MesFeatureGuard.cs)、`MesControllerGuard.cs` | `sys_tenant`（`enable_mes`）、`sys_menu` | 全局过滤器与守卫 | Web `/mes/*` 动态路由、PDA `/work/mes` & `/work/andon` | [MesWorkCenterAndToggleTests.cs](file:///server/Admin.Tests/Integration/MesWorkCenterAndToggleTests.cs)、[pdaMesToggle.test.tsx](file:///pda/src/__tests__/pdaMesToggle.test.tsx) |

### 2.5 S4：MES 投料、倒扣料与 WIP 在制账（`B4-01`～`B4-04`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B4-01` | 生产领料单与发料过账 | `server/Admin.Server/Features/Mes/Materials/`（[MesMaterialsController.cs](file:///server/Admin.Server/Features/Mes/Materials/Controllers/MesMaterialsController.cs)） | `mes_prod_issue`、`mes_prod_issue_line`、`inv_ledger` | `/api/v1/mes` | `/mes/materials` | [MesMaterialAndWipTests.cs](file:///server/Admin.Tests/Integration/MesMaterialAndWipTests.cs)、[mesMaterials.test.tsx](file:///web/src/features/mes/materials/mesMaterials.test.tsx) |
| `B4-02` | 生产退料单与补料单 | `server/Admin.Server/Features/Mes/Materials/` | `mes_prod_return`、`mes_prod_return_line`、`mes_prod_issue*` | `/api/v1/mes` | `/mes/materials` | [MesMaterialAndWipTests.cs](file:///server/Admin.Tests/Integration/MesMaterialAndWipTests.cs)、[mesMaterials.test.tsx](file:///web/src/features/mes/materials/mesMaterials.test.tsx) |
| `B4-03` | 倒扣料引擎与缺料策略（`block` / `shortage_to_stocktake`） | `MesBackflushService.cs`、`MesReportBackflushHook.cs`、`MesMaterialParamDefinitionProvider.cs` | `mes_backflush_log`、`wms_stk_plan*` | `/api/v1/mes`（报工/完工钩子触发） | `/mes/materials`、`/system/params` | [MesMaterialAndWipTests.cs](file:///server/Admin.Tests/Integration/MesMaterialAndWipTests.cs) |
| `B4-04` | WIP 在制余额与投入产出平衡账 | `MesWipService.cs` | `mes_wip_balance`、`mes_wip_ledger` | `/api/v1/mes` | `/mes/wip` | [MesMaterialAndWipTests.cs](file:///server/Admin.Tests/Integration/MesMaterialAndWipTests.cs)、[mesMaterials.test.tsx](file:///web/src/features/mes/materials/mesMaterials.test.tsx) |

### 2.6 S5：MES 派工、报工、PDA 工位与生产看板（`B5-01`～`B5-04`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B5-01` | 派工与工序排程 | `MesDispatchService.cs`、`MesExecutionController.cs` | `mes_dispatch` | `/api/v1/mes` | `/mes/dispatch` | [MesExecutionAndBoardTests.cs](file:///server/Admin.Tests/Integration/MesExecutionAndBoardTests.cs)、[mesExecution.test.tsx](file:///web/src/features/mes/execution/mesExecution.test.tsx) |
| `B5-02` | 报工记录表与冲回（含首末序与数量约束） | `MesReportService.cs`、`MesExecutionController.cs` | `mes_report` | `/api/v1/mes` | `/mes/reports` | [MesExecutionAndBoardTests.cs](file:///server/Admin.Tests/Integration/MesExecutionAndBoardTests.cs)、[mesExecution.test.tsx](file:///web/src/features/mes/execution/mesExecution.test.tsx) |
| `B5-03` | PDA 工位作业后端与独立页面（开工/报工/异常提报） | [MesPdaWorkstationController.cs](file:///server/Admin.Server/Features/Mes/Execution/Controllers/MesPdaWorkstationController.cs)、[MesWorkstationPage.tsx](file:///pda/src/pages/MesWorkstationPage.tsx) | `mes_dispatch`、`mes_report`、`sys_task` | `/api/v1/pda/mes` | PDA `/work/mes` | [MesExecutionAndBoardTests.cs](file:///server/Admin.Tests/Integration/MesExecutionAndBoardTests.cs)、[pdaMesWorkstation.test.tsx](file:///pda/src/__tests__/pdaMesWorkstation.test.tsx) |
| `B5-04` | 生产看板与异常任务联动 | `MesBoardService.cs`、`MesExecutionController.cs` | `mes_work_order`、`mes_wo_operation`、`sys_task` | `/api/v1/mes` | `/mes/board` | [MesExecutionAndBoardTests.cs](file:///server/Admin.Tests/Integration/MesExecutionAndBoardTests.cs)、[mesExecution.test.tsx](file:///web/src/features/mes/execution/mesExecution.test.tsx) |

### 2.7 S6：QMS 检验方案、抽样引擎、阶段检验与统一门禁（`B6-01`～`B6-05`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B6-01` | 统一检验方案管理 | `server/Admin.Server/Features/Quality/Engine/`（[QmsEngineController.cs](file:///server/Admin.Server/Features/Quality/Engine/QmsEngineController.cs)） | `qm_inspect_plan`、`qm_inspect_plan_item` | `/api/v1/qms` | `/qms/inspect-plans` | [QmsEngineAndSamplingTests.cs](file:///server/Admin.Tests/Integration/QmsEngineAndSamplingTests.cs)、[qmsEngine.test.tsx](file:///web/src/features/quality/plans/qmsEngine.test.tsx) |
| `B6-02` | GB/T 2828.1 AQL 抽样引擎与严宽转移状态机 | `Gb2828SamplingEngine.cs`、`QmsEngineParamDefinitionProvider.cs` | `qm_aql_switch_state` | `/api/v1/qms` | `/qms/inspect-plans` | [QmsEngineAndSamplingTests.cs](file:///server/Admin.Tests/Integration/QmsEngineAndSamplingTests.cs) |
| `B6-03` | IPQC：报工触发首/巡/末检、不合格阻断下道工序并冻结在制 | `server/Admin.Server/Features/Quality/StageInspections/`（`MesReportIpqcHook.cs`） | `qm_stage_inspection`、`qm_stage_inspection_item`、`mes_wip_balance` | `/api/v1/qms/stage-inspections` | `/qms/stage-inspections` | [QmsStageInspectionsTests.cs](file:///server/Admin.Tests/Integration/QmsStageInspectionsTests.cs)、[stageInspections.test.tsx](file:///web/src/features/quality/stage-inspections/stageInspections.test.tsx) |
| `B6-04` | FQC 完工检验 + OQC 发货前检验与销售发货门禁联动 | `QmStageInspectionService.cs`、`SalesGates.cs` | `qm_stage_inspection`、`qm_stage_inspection_item` | `/api/v1/qms/stage-inspections` | `/qms/stage-inspections` | [QmsStageInspectionsTests.cs](file:///server/Admin.Tests/Integration/QmsStageInspectionsTests.cs)、[stageInspections.test.tsx](file:///web/src/features/quality/stage-inspections/stageInspections.test.tsx) |
| `B6-05` | 统一质量门禁 `IQualityGate`、特采放行与审计日志 | `QualityGateService.cs`、`QmsEngineController.cs` | `qm_gate_override`、`qm_gate_log` | `/api/v1/qms` | `/qms/gate-logs` | [QmsEngineAndSamplingTests.cs](file:///server/Admin.Tests/Integration/QmsEngineAndSamplingTests.cs)、[qmsEngine.test.tsx](file:///web/src/features/quality/plans/qmsEngine.test.tsx) |

### 2.8 S7：MES 完工入库与生产谱系追溯（`B7-01`～`B7-03`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B7-01` | 完工入库单（FQC 门禁、批号/条码生成、倒扣结算、超产授权） | [MesCompletionController.cs](file:///server/Admin.Server/Features/Mes/Completion/Controllers/MesCompletionController.cs)、`MesCompletionService.cs` | `mes_completion_receipt`、`bc_barcode`、`inv_balance` | `/api/v1/mes/completions` | `/mes/completions` | [MesCompletionAndGenealogyTests.cs](file:///server/Admin.Tests/Integration/MesCompletionAndGenealogyTests.cs)、[completionTrace.test.tsx](file:///web/src/features/mes/completion-trace/completionTrace.test.tsx) |
| `B7-02` | 生产谱系表正反向全链路追溯 | [MesGenealogyController.cs](file:///server/Admin.Server/Features/Mes/Completion/Controllers/MesGenealogyController.cs)、`MesGenealogyService.cs` | `mes_genealogy` | `/api/v1/mes/genealogy` | `/mes/genealogy` | [MesCompletionAndGenealogyTests.cs](file:///server/Admin.Tests/Integration/MesCompletionAndGenealogyTests.cs) |
| `B7-03` | 追溯页面、召回影响分析报告与受影响库存一键冻结 | `MesGenealogyService.cs`、[GenealogyTracePage.tsx](file:///web/src/features/mes/completion-trace/GenealogyTracePage.tsx) | `mes_genealogy`、`inv_lock` | `/api/v1/mes/genealogy` | `/mes/genealogy` | [MesCompletionAndGenealogyTests.cs](file:///server/Admin.Tests/Integration/MesCompletionAndGenealogyTests.cs)、[completionTrace.test.tsx](file:///web/src/features/mes/completion-trace/completionTrace.test.tsx) |

### 2.9 S8：QMS 质量闭环、供应商绩效与质量报表（`B8-01`～`B8-04`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B8-01` | 质量异常单（NC）管理与隔离联动 | `QmNcService.cs`、[QmsClosedLoopController.cs](file:///server/Admin.Server/Features/Quality/ClosedLoop/QmsClosedLoopController.cs) | `qm_nc` | `/api/v1/qms` | `/qms/nc-capa` | [QmsClosedLoopTests.cs](file:///server/Admin.Tests/Integration/QmsClosedLoopTests.cs)、[qmsClosedLoop.test.tsx](file:///web/src/features/quality/closed-loop/qmsClosedLoop.test.tsx) |
| `B8-02` | CAPA / 8D 纠正预防措施与任务中心超时升级 | `QmCapaService.cs`、`QmsClosedLoopController.cs` | `qm_capa`、`qm_capa_action`、`sys_task` | `/api/v1/qms` | `/qms/nc-capa` | [QmsClosedLoopTests.cs](file:///server/Admin.Tests/Integration/QmsClosedLoopTests.cs)、[qmsClosedLoop.test.tsx](file:///web/src/features/quality/closed-loop/qmsClosedLoop.test.tsx) |
| `B8-03` | 供应商质量绩效评价与预警 | `SupplierQualityService.cs`、`QmsClosedLoopController.cs` | `qm_supplier_quality` | `/api/v1/qms` | `/qms/supplier-quality` | [QmsClosedLoopTests.cs](file:///server/Admin.Tests/Integration/QmsClosedLoopTests.cs)、[qmsClosedLoop.test.tsx](file:///web/src/features/quality/closed-loop/qmsClosedLoop.test.tsx) |
| `B8-04` | 质量报表（合格率、不良帕累托、趋势分析） | `QualityReportService.cs`、`QmsClosedLoopController.cs` | `qm_stage_inspection*`、`qm_nc`（聚合查询） | `/api/v1/qms` | `/qms/reports` | [QmsClosedLoopTests.cs](file:///server/Admin.Tests/Integration/QmsClosedLoopTests.cs)、[qmsClosedLoop.test.tsx](file:///web/src/features/quality/closed-loop/qmsClosedLoop.test.tsx) |

### 2.10 S9：MES 设备台账、点检保养、安灯与简版 OEE（可选扩展，`B9-01`～`B9-04`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 | API 前缀 / 端点 | Web / PDA 入口 | 测试覆盖清单 |
|---|---|---|---|---|---|---|
| `B9-01` | 设备台账、状态变更与工作中心绑定 | [MesEquipmentController.cs](file:///server/Admin.Server/Features/Mes/Equipment/Controllers/MesEquipmentController.cs)、`MesEquipmentService.cs` | `mes_equipment`、`mes_downtime_log` | `/api/v1/mes/equipment` | `/mes/equipment` | [MesEquipmentAndonOeeTests.cs](file:///server/Admin.Tests/Integration/MesEquipmentAndonOeeTests.cs)、[equipment.test.tsx](file:///web/src/features/mes/equipment/equipment.test.tsx) |
| `B9-02` | 点检与保养计划、任务执行记录 | `MesEquipmentService.cs`、`MesEquipmentController.cs` | `mes_maintenance_plan`、`mes_maintenance_record` | `/api/v1/mes/equipment` | `/mes/equipment` | [MesEquipmentAndonOeeTests.cs](file:///server/Admin.Tests/Integration/MesEquipmentAndonOeeTests.cs)、[equipment.test.tsx](file:///web/src/features/mes/equipment/equipment.test.tsx) |
| `B9-03` | 安灯呼叫升级链、响应时长统计与 PDA 一键呼叫 | [MesAndonController.cs](file:///server/Admin.Server/Features/Mes/Equipment/Controllers/MesAndonController.cs)、[MesPdaAndonController.cs](file:///server/Admin.Server/Features/Mes/Equipment/Controllers/MesPdaAndonController.cs)、[MesAndonPage.tsx](file:///pda/src/pages/MesAndonPage.tsx) | `mes_andon_call`、`sys_task` | `/api/v1/mes/andon`、`/api/v1/pda/mes/andon` | `/mes/andon-oee`；PDA `/work/andon` | [MesEquipmentAndonOeeTests.cs](file:///server/Admin.Tests/Integration/MesEquipmentAndonOeeTests.cs)、[equipment.test.tsx](file:///web/src/features/mes/equipment/equipment.test.tsx)、[pdaMesAndon.test.tsx](file:///pda/src/__tests__/pdaMesAndon.test.tsx) |
| `B9-04` | 简版设备 OEE（可用率/性能率/良率指标） | `MesOeeService.cs`、`MesAndonController.cs` | `mes_equipment`、`mes_downtime_log`、`mes_report` | `/api/v1/mes/andon` | `/mes/andon-oee` | [MesEquipmentAndonOeeTests.cs](file:///server/Admin.Tests/Integration/MesEquipmentAndonOeeTests.cs)、[equipment.test.tsx](file:///web/src/features/mes/equipment/equipment.test.tsx) |

### 2.11 S10：收官回归、性能索引加固与迁移交付（Wave 6，`B10-01`～`B10-03`）

| 任务编号 | 任务名称 | 落地模块路径 | 核心数据库表 / 产物 | API 前缀 / 端点 | Web / PDA 入口 | 测试与验证状态 |
|---|---|---|---|---|---|---|
| `B10-01` | WMS+QMS+MES 端到端全链路回归 + 纯 WMS 租户零泄漏 + Web ESLint warning 清零 | `Stage10EndToEndChainTests.cs`、`web/src/features/quality/plans/index.tsx` *(Wave 6 并行分支)* | 贯穿采购→IQC→入库→工单领料→报工/IPQC/倒扣→FQC→完工谱系→预留/波次/拣货/OQC→销售发货 | 全业务接口 | 全端校验 | Wave 6 并行分支交付，待协调者集成合入后统一复跑 |
| `B10-02` | 高频索引加固与并发/压测基准（库存预留/过账、500+ 谱系、30 单波次） | `PerformanceIndexMigrator.cs`、`Stage10PerformanceBenchmarkTests.cs` *(Wave 6 并行分支)* | `inv_balance`、`inv_reservation`、`mes_genealogy`、`wms_wave*` 等高频索引 | — | — | Wave 6 并行分支交付，含并发无超预留无死锁与 `EXPLAIN QUERY PLAN` 索引命中验证 |
| `B10-03` | 全阶段旧库升级验证、升级预检脚本、运维手册与 S0–S10 交付总报告 | [SchemaUpgradeMigrationTests.cs](file:///server/Admin.Tests/Integration/SchemaUpgradeMigrationTests.cs)、[upgrade-and-preflight.ps1](file:///scripts/upgrade-and-preflight.ps1)、[wms-qms-mes-operations-and-rollout-manual.md](file:///docs/ops/wms-qms-mes-operations-and-rollout-manual.md)、[wms-qms-mes-completion-report.md](file:///docs/acceptance/wms-qms-mes-completion-report.md) | 覆盖早期一期旧库升级至 S1–S9 全部核心新表及增量列 | `/api/v1/documents/legacy-unposted`（脚本巡检指引） | — | 已在本分支验证：`SchemaUpgradeMigrationTests` 3/3 通过；`upgrade-and-preflight.ps1 -DryRun` 在 `pwsh` 与 Windows PS 5.1 均退出码 0 |

---

## 3. 数据库与业务参数清单核查汇总

### 3.1 模块化 Schema 迁移器注册清单（`DatabaseInitializer.Initialize`）

[DatabaseInitializer.cs](file:///server/Admin.Server/Persistence/DatabaseInitializer.cs) 按固定顺序执行旧表增量列前置检查、系统表 `CodeFirst.InitTables`、NULL 默认值回填、系统唯一索引与 22 个领域迁移器：

- `MasterDataSchemaMigrator`（基础数据 24 张 + S3 `md_bom_substitute`，含 `md_bom` / `md_routing` / `md_routing_step` 存量列前置升级）
- `BarcodeSchemaMigrator`（条码与容器 6 张表）
- `InventorySchemaMigrator`（库存中心 10 张表，含 `inv_balance.expire_date` / `inv_balance.reserved` / `inv_check_result.diff_type` 幂等迁移）
- 仓储业务迁移器：`PurchaseSchemaMigrator`、`SalesSchemaMigrator`、`PickingSchemaMigrator`、`OtherScrapSchemaMigrator`、`TransferSchemaMigrator`、`StocktakeSchemaMigrator`、`CycleCountSchemaMigrator`、`PutawayReplenishSchemaMigrator`、`OpeningSchemaMigrator`
- QMS 质量迁移器：`QualitySchemaMigrator`、`QmsEngineSchemaMigrator`、`QmsClosedLoopSchemaMigrator`、`QmsStageInspectionSchemaMigrator`
- MES 制造迁移器：`MesSchemaMigrator`、`MesWorkOrderSchemaMigrator`、`MesMaterialSchemaMigrator`、`MesExecutionSchemaMigrator`、`MesCompletionSchemaMigrator`、`MesEquipmentSchemaMigrator`

### 3.2 关键治理与渐进开启参数汇总

| 参数键 | 模块 | 默认值 | 覆盖维度 | 来源定义 |
|---|---|---|---|---|
| `inv.enable_reservation` | 仓储库存 | `false` | `Warehouse > Global` | [InventoryParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Inventory/InventoryParamDefinitionProvider.cs) |
| `inv.expiry_warn_days` | 仓储库存 | `30` | `Warehouse > Global` | [DashboardParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Dashboard/DashboardParamDefinitionProvider.cs) |
| `doc.forbid_self_audit` | 仓储单据 | `false` | `Warehouse > Global` | [DocumentParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Documents/DocumentParamDefinitionProvider.cs) |
| `sales.return_inspect` | 销售仓储 | `false` | `Material > Partner > Global` | [SalesParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Warehouse/Sales/SalesParamDefinitionProvider.cs) |
| `qm.gate.iqc_enabled` / `ipqc_enabled` / `fqc_enabled` / `oqc_enabled` | 质量管理 | `true` | `Material > Partner > Category > Global` | [QmsEngineParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Quality/Engine/QmsEngineParamDefinitionProvider.cs) |
| `mes.backflush.negative_policy` | 生产制造 | `block` | `Material > Warehouse > Global` | [MesMaterialParamDefinitionProvider.cs](file:///server/Admin.Server/Features/Mes/Materials/MesMaterialParamDefinitionProvider.cs) |
| `sys_tenant.enable_mes`（租户字段） | 多租户 | `0`（false） | 租户级总开关 | [MesFeatureGuard.cs](file:///server/Admin.Server/Features/System/Tenants/MesFeatureGuard.cs) |

---

## 4. `B10-03` 本分支实测验证记录

1. **旧库全量升级回归测试**：
   - 命令：`dotnet test server/Admin.Tests -c Release -o "E:\pzd\pzd-admin\.tmp\testbin-w6-ops" --filter "FullyQualifiedName~SchemaUpgradeMigrationTests"`
   - 结果：3 / 3 通过，0 失败，0 跳过（覆盖中间版本 NULL 回填、常规旧库升级，以及新增的一期早期生产 SQLite 库经两次幂等 `Initialize + SeedAsync` 平滑升级至 S1–S9 全部核心物理表并保持纯 WMS 租户零破坏）。
2. **安全升级备份与预检脚本演练测试**：
   - 命令：`pwsh -NoProfile -File scripts/upgrade-and-preflight.ps1 -DryRun`（及 Windows PowerShell 5.1 兼容测试 + 临时 SQLite 库 `-CheckIntegrity -DryRun` 校验）
   - 结果：退出码 `0`，无语法与编码错误，成功输出结构化 JSON 预检报告、SHA256 校验、遗留未过账巡检 API 指引、租户开关核对表及回滚命令。

> 注：S0–S10 全仓集成合入后的后端全量测试、Web lint/test/build 与 PDA lint/test/build 最终数字将由 Wave 6 集成阶段统一复跑并确认。
