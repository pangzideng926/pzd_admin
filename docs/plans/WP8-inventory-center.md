# WP8 库存中心与过账内核实施计划（Spec §11）

## 1. 目标与范围
按照 `docs/specs/2026-11-30-admin-design.md` §11（及关联 §9 / §10 / §15 / §16 第 9 期库存中心部分），实现直入直出库存体系、9 张 `inv_*` 物理表、`IInventoryPostingKernel` 过账内核、`IStockExecution` 通用出入移执行、`IFifoService` 四级 FIFO 推荐与越序记录、`IInventoryFreezeService` 盘点冻结与豁免、`IInventoryConsistencyService` C-01～C-04 一致性核对与每日作业、6 个只读/锁定查询手写页面、及 16 项 `inv_change_type` 字典。

## 2. 物理表结构（9 张 `inv_*` 表）
1. `inv_balance`：维度 `MaterialId`、`WarehouseId`、`LocationId`、`LotNo`（非批号规范为 `""`）；指标 `OnHand`、`Locked`、`NeedsCheck`、`FirstInDate`、`Version`（乐观锁）、`UpdatedAt`。唯一索引 `uq_inv_balance_dim(tenant_id, material_id, warehouse_id, location_id, lot_no) WHERE is_deleted = 0`（兼容 `DefaultMaterialControlTypeChangeGuard` 对 `tenant_id/is_deleted/material_id/on_hand/locked` 的查询）。
2. `inv_ledger`（只追加）：维度字段、`ChangeType`、`Direction`（`in`/`out`）、`Qty`（正数）、`BalanceAfter`、`LockedAfter`、`SourcePage`、`SourceId`、`SourceLineId`、`SourceNo`、`PostingId`、`ReversalOfId`、`OperatorId`、`OccurredAt`、`TraceId`、`Remark`。
3. `inv_ledger_barcode`：关联流水 `LedgerId` 与条码 `BarcodeId`/`BarcodeCode`、`Qty`、`LotNo`、`ContainerId`。
4. `inv_in_transit`：仓间调拨在途表（`SourcePage`、`SourceId`、`SourceLineId`、`SourceNo`、`MaterialId`、`LotNo`、`FromWarehouseId`、`FromLocationId`、`ToWarehouseId`、`Qty`、`ConfirmedQty`、`BarcodeIdsJson`、`Status`=`open`/`partial`/`closed`/`reversed`、`DispatchedAt`、`TraceId`）。
5. `inv_lock`：维度字段、`Qty`、`ReleasedQty`、`Reason`（`qc_pending`/`qc_unqualified`/`admin_freeze`/`other`）、`DetailReason`、`SourcePage`、`SourceId`、`SourceNo`、`LockedBy`、`LockedAt`、`ReleasedBy`、`ReleasedAt`、`Status`（`active`/`partial`/`released`）。
6. `inv_posting`：过账幂等记录（`IdempotencyKey` 唯一索引 `(tenant_id, idempotency_key) WHERE is_deleted = 0`、`SourcePage`、`SourceId`、`SourceLineId`、`Action`、`SeqNo`、`CommandsJson`、`ResultJson`、`IsReversed`、`ReversedByPostingId`、`PostedAt`、`TraceId`）。
7. `inv_freeze`：盘点冻结表（`StocktakeId`、`StocktakeNo`、`WarehouseId`、`LocationId`（整仓冻结时可为空）、`Status`=`1`(冻结)/`0`(解冻)、`FrozenBy`、`FrozenAt`、`UnfrozenBy`、`UnfrozenAt`、`Remark`；列名严格兼容 `DefaultLocationFreezeChecker` 查询 `tenant_id/is_deleted/status/warehouse_id/location_id`）。
8. `inv_fifo_violation`：FIFO 越序记录（`DocPage`、`DocId`、`DocNo`、`DocLineId`、`MaterialId`、`WarehouseId`、`LocationId`、`SkippedLotsJson`、`ActualLotNo`、`ActualQty`、`FifoLevel`、`Reason`、`OperatorId`、`AuthorizedBy`、`OccurredAt`、`TraceId`）。
9. `inv_check_result`：C-01～C-04 核对结果（`RunId`、`CheckDate`、`RuleCode`=`C-01`/`C-02`/`C-03`/`C-04`、`Status`=`pass`/`mismatch`、`MaterialId`、`WarehouseId`、`LocationId`、`LotNo`、`BalanceQty`、`ActualQty`、`DiffQty`、`Direction`、`MarkedNeedsCheck`、`CheckedAt`、`TraceId`、`DetailMessage`）。

## 3. REST API 与权限契约（Spec §11.10）
- 严禁暴露直接修改 `inv_balance` 的写入接口。
- 全部列表/查询/导出均返回标准 `ApiResult<T>`（`long` 序列化为 `string`）：
  - `GET /api/v1/inventory/balances` (`inv:balance:select`)：筛选 `materialId/warehouseId/locationId/lotNo/belowSafetyOnly/needsCheckOnly/keyword` -> `PagedResult<InvBalanceDto>`（含安全库存 `safetyStock`、`isBelowSafety`、`available`、`inTransitQty`、`needsCheck`）。
  - `GET /api/v1/inventory/balances/{id}/drilldown` (`inv:balance:select`) -> `InvBalanceDrilldownDto`（`balance`、`barcodes: BcBarcodeDto[]`、`locks: InvLockDto[]`）。
  - `GET /api/v1/inventory/ledger` (`inv:ledger:select`)：筛选 `materialId/warehouseId/locationId/lotNo/changeType/direction/sourcePage/sourceNo/dateFrom/dateTo` -> `PagedResult<InvLedgerDto>`（含 `reversalOfId`/`reversedByLedgerIds`、`barcodes`）。
  - `GET /api/v1/inventory/locks` (`inv:lock:select`) -> `PagedResult<InvLockDto>`。
  - `POST /api/v1/inventory/locks` (`inv:lock:update`)：手动管理冻结锁，调用 `IInventoryPostingKernel`（必填 `reason`、`materialId`、`warehouseId`、`locationId`、`qty`，可选 `lotNo`、`detailReason`、`idempotencyKey`）。
  - `POST /api/v1/inventory/locks/{id}/unlock` (`inv:lock:update`)：手动解锁（必填 `qty` 与 `remark`/`reason`），经 `IInventoryPostingKernel` 解锁释放。
  - `GET /api/v1/inventory/fifo/recommend` (`inv:balance:select`)：查询 `materialId`、`warehouseId?`、`requiredQty?`、`lotNo?` 返回 FIFO 候选列表。
  - `GET /api/v1/inventory/fifo/violations` (`inv:fifo:select`) -> `PagedResult<InvFifoViolationDto>`。
  - `GET /api/v1/inventory/fifo/violations/export` (`inv:fifo:export`) -> Excel 文件流。
  - `GET /api/v1/inventory/checks` (`inv:check:select`) -> `PagedResult<InvCheckResultDto>`（可按 `runId`/`ruleCode`/`status`/`dateFrom`/`dateTo` 筛选）。
  - `POST /api/v1/inventory/checks/run` (`inv:check:other`) -> `InvCheckRunSummaryDto`（立即执行一次 C-01～C-04 核对并落库）。
  - `GET /api/v1/inventory/trace` (`inv:trace:select`)：参数 `direction` (`forward`/`backward`)、`materialId?`、`lotNo?`、`barcodeCode?`、`docPage?`、`docNo?` -> `InvTraceResultDto`（节点与边列表 + `hasBrokenLink` + 断链原因提示）。

## 4. 波次分工
- **Wave 8A-1 (`wp8-be-inv-kernel`)**：`Entities/**`、`Dtos/InventoryKernelDtos.cs`、`IInventoryFreezeService`/`InventoryFreezeService`、`IInventoryPostingKernel`/`InventoryPostingKernel`、`InventoryBarcodeReplaceStockHook`、`InventoryPostingKernelTests.cs`（含 SQLite 文件库并发出库争用测试）。
- **Wave 8A-2 (`wp8-be-inv-exec-api` || `wp8-fe-inv-pages`)**：
  - `wp8-be-inv-exec-api`：`Dtos/InventoryApiDtos.cs`、`IFifoService`/`FifoService`、`IStockExecution`/`StockExecutionService`、`IInventoryConsistencyService`/`InventoryConsistencyService`/`InventoryConsistencyCheckJob`、`IInventoryQueryService`/`InventoryQueryService`、`InventoryController`、`InventorySeeder`、`InventoryServiceExtensions`、`InventoryCenterIntegrationTests.cs`。
  - `wp8-fe-inv-pages`：`web/src/features/inventory/**`（6 页 + `inventory.test.tsx`）、`routeRegistry.ts`/`routeRegistry.test.ts`、及 WP7 两处轻量 UX 优化（`ScanResolveDialog.tsx`、`barcode/generate/index.tsx`）。
- **Phase 4**：主代理接线 `DatabaseInitializer.cs`/`DatabaseSeeder.cs`/`Program.cs`，`wp8-verifier` 全量前后端测试 + 主工作区 `npm run build`，重启后端并执行 `browser` WP8 验收。
