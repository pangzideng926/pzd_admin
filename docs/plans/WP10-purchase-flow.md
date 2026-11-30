# WP10 采购收发业务流实施计划（Spec §12.2 & §16 第 10 期）

## 1. 目标与范围
基于 WP9 通用单据内核（`DocTypeDefinition`、`DocumentCommandService`、`DocumentSystemPageSource`/`Writer`）及 WP5/WP7/WP8 能力，完整交付 Spec §12.2 采购收发 7 种单据与 **P1～P5 五条收货路径**：
- `pur_order`（采购订单 — 来源）
- `pur_delivery`（送货单 — 业务）
- `pur_receive`（暂收单 — 业务：仅把条码改为暂收，不写库存）
- `pur_iqc`（来料检验单 — 质检：按检验项目判定合格数、不合格数与不良项；需检/严控暂收审核自动生成）
- `pur_receipt`（采购入库单 — 业务：P1/P2 正式入库或 P5 检验入库，审核即加库存并沿链路回写）
- `pur_temp_receipt`（暂收入库单 — 业务：把免检暂收行转为正式库存）
- `pur_return`（采购退货单 — 业务：审核不动库存，执行调用通用出库可动用 `qc_unqualified` 锁）

> 编码统一使用 `pur_*` 前缀，避免与早期演示页 `purchase_order` / `demo_order` 冲突。

## 2. 物理表结构（19 张表）
- 每种单据 3 张系统表（继承 `WmsDocumentHeaderBase`、`WmsDocumentLineBase`、`WmsDocumentBarcodeBase`）：
  1. `wms_pur_order`, `wms_pur_order_line`, `wms_pur_order_barcode`
  2. `wms_pur_delivery`, `wms_pur_delivery_line`, `wms_pur_delivery_barcode`
  3. `wms_pur_receive`, `wms_pur_receive_line`, `wms_pur_receive_barcode`
  4. `wms_pur_iqc`, `wms_pur_iqc_line`, `wms_pur_iqc_barcode`, 以及检验结果子表 `wms_pur_iqc_item`（检验项目结果、不良分类/不良原因、复检次数）
  5. `wms_pur_receipt`, `wms_pur_receipt_line`, `wms_pur_receipt_barcode`
  6. `wms_pur_temp_receipt`, `wms_pur_temp_receipt_line`, `wms_pur_temp_receipt_barcode`
  7. `wms_pur_return`, `wms_pur_return_line`, `wms_pur_return_barcode`
  *(含 7×3 − 订单无须单独条码或含条码 = 19~22 张实体表由 `PurchaseSchemaMigrator.InitializeTables` 统一建表并建唯一 `doc_no` 索引。)*

## 3. 五条路径与门禁 / 扩展点
1. **7 个领域门禁 (`PurchaseGates.cs`)**：
   - `gate.pur_order_audited_readonly`：采购订单审核后数量/单价/供应商不可改（422）。
   - `gate.pur_over_receipt_check`：按 `inv.over_receipt_percent`（`Material > Partner > Category > Global`）实时重算可收/可入上限并拦截超额。
   - `gate.pur_inspect_mode_path`：严控物料（`strict`）走 P1/P2 直接采购入库拒绝 422；需检物料（`required`）走 P1/P2 输出提示警告。
   - `gate.pur_receipt_limit_and_pool`：按上游行加锁串行化校验剩余上限：P5 检验入库上限 `min(iqc.qualified_qty - iqc.executed_qty, receive.qty - receive.executed_qty)`，与 `pur_temp_receipt` 共用暂收行剩余量（`pool`）。
   - `gate.pur_temp_receipt_no_iqc`：有检验单（`has_iqc == true` / 存在关联 `pur_iqc`）的暂收行禁止走暂收入库 422。
   - `gate.pur_iqc_qty_and_recheck`：`qualified_qty + unqualified_qty == qty`，不合格必填不良项，复检次数校验参数 `qm.recheck_max_times`。
   - `gate.pur_return_limit`：可退量 = 原入库数量 − 已退数量，超退必须具备 `lc:pur_return:action:over_return` 且必填原因；无源退货审核需要 `lc:pur_return:action:audit_no_source`。
2. **4 个领域扩展点 (`PurchaseExtensions.cs`)**：
   - `ext.pur_receive_auto_iqc`：暂收审核时对需检/严控物料行自动生成来料检验单并回标 `has_iqc`/`iqc_id` 与写 `lc_doc_link`。
   - `ext.pur_iqc_sync_receive`：来料检验单审核时回写暂收行合格/不合格数与检验结论；反审核时清退回写（已被后续检验入库占用时拒绝）。
   - `ext.pur_receipt_chain_writeback`：采购入库/暂收入库审核时沿 `pur_iqc -> pur_receive -> pur_delivery -> pur_order` 链路回写 `executed_qty` 与行/头 `progress`，订单所有行入完自动关闭（`doc_status = 3`）；反审核时原路冲回（并恢复自动关闭的订单为 `Audited`）。注意避免与通用 `lc_transition` 在同一槽位上重复累加！
   - `ext.pur_return_writeback`：采购退货执行时回写来源入库/订单行 `returned_qty`，反执行冲回。

## 4. 波次分工
- **Wave 10A-1 (`wp10-be-pur-core`)**：`Entities/**`、`Gates/**`、`Extensions/**`、`PurchaseDocTypeProvider.cs`、`PurchaseServiceExtensions.cs`、`PurchaseFlowDomainTests.cs`（含 SQLite 文件库并发抢收防超收测试）。
- **Wave 10A-2 (`wp10-be-pur-seed-tests`)**：`PurchaseSeeder.cs`（`采购仓储` 菜单 + 7 已发布系统绑定低代码页 + 7 编号规则 + 8 流转规则）及 `PurchaseReceivingIntegrationTests.cs`。
- **Phase 4**：主代理接线 `DatabaseInitializer.cs`/`DatabaseSeeder.cs`/`Program.cs`，`wp10-verifier` 全量回归，重启后端并执行 `browser` Spec §16 第 10 期验收。
