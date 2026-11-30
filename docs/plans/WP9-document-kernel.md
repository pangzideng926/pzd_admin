# WP9 通用单据内核实施计划（Spec §12.1）

## 1. 目标与范围
按照 `docs/specs/2026-11-30-admin-design.md` §12.1（通用单据内核）与 §12.7（状态与进度），建设面向后续采购、销售、其他出入库、报废、调拨移库、盘点与 PDA 共用的统一单据聚合引擎：以 `DocTypeDefinition` 声明驱动单据差异，零按单据类型硬编码分支，完整衔接 WP3 命令管线、WP5 单据流转、WP7 条码/容器与 WP8 库存过账内核，并通过架构测试守住代码边界。

## 2. 核心契约与模块设计

### 2.1 `Abstractions/`
- `DocTypeDefinition.cs`：
  - `DocCategory`（`Source` / `Business` / `Quality`）
  - `DocTables`（`HeaderTable`, `LineTable`, `BarcodeTable`, `HeaderType`, `LineType`, `BarcodeType`）
  - `DocAction`（`Save`, `Confirm`, `Unconfirm`, `Audit`, `Unaudit`, `Reject`, `Execute`, `Unexecute`, `RevokeLine`, `Close`, `Reopen`, `Delete`）
  - `StateMachineSpec`（每个动作允许的前置 `DocStatus`、目标状态及是否启用）
  - `QtySlotSpec`（启用的数量槽如 `qty`/`executed_qty`/`received_qty`/`qualified_qty`/`unqualified_qty`/`returned_qty` 与回写关系）
  - `ExecutionSpec`（`PostingMode`: `None` / `StockInbound` / `StockOutbound` / `StockMove` / `StockTransitOut` / `StockTransitIn` / `BarcodeOnly` / `LockOnly` / `UnlockOnly`, `ChangeType`, `AllowedLockReasons`, `BarcodeAction`, `BarcodeFlowStatus`, `LockReason`, `SupportsAutoAudit`）
  - `GateBinding`（`Stage`, `GateCode`, `ParamKey?`, `ConfigJson?`）
  - `DocTypeDefinition` 完整记录定义（`Code`, `Name`, `Category`, `Tables`, `States`, `Slots`, `Execution`, `Gates`, `Extensions`, `AutoAuditParam`, `NumberRule`, `AuditMode`, `SupportsProgress`）。
- `DocumentAggregate.cs`：`DocumentAggregate` / `DocumentLine` / `DocumentBarcodeRecord` 内存读写视图与状态/进度重算辅助。
- `IDocumentGate.cs`、`IDocumentExtension.cs`、`IDocTypeRegistry.cs`、`IDocumentCommands.cs`（`SaveAsync`, `ExecuteActionAsync`, `ScanAsync`, `GetByIdAsync`）。

### 2.2 `Entities/`
- `WmsDocumentEntities.cs`：`WmsDocumentHeaderBase`、`WmsDocumentLineBase`、`WmsDocumentBarcodeBase` 抽象实体基类（继承 `EntityBase`，与低代码系统字段完全兼容：`doc_no`, `doc_status`, `progress`, `no_source`, `version`, `org_id`, `confirmed_*`, `audited_*`, `closed_*`, `posting_id`, `reversed_posting_id`；明细含 `header_id`, `sort`, `material_id`, `uom_id`, `qty`, `executed_qty`, `received_qty`, `qualified_qty`, `unqualified_qty`, `returned_qty`, `warehouse_id`, `location_id`, `to_warehouse_id`, `to_location_id`, `lot_no`, `source_*`, `in_transit_id`, `version`, `progress`；条码记录表含 `header_id`, `line_id`, `sort`, `barcode_id`, `barcode_code`, `qty`, `lot_no`, `warehouse_id`, `location_id`, `container_id`, `result_barcode_id`, `result_barcode_code`, `action`, `is_reversed`, `version`, `progress`）。

### 2.3 `Gates/`（通用可复用门禁）
- `gate.lines_not_empty`、`gate.material_enabled`、`gate.lot_required`、`gate.location_belongs_to_warehouse`、`gate.same_warehouse_only`、`gate.diff_warehouse_required`、`gate.barcode_matches_line`、`gate.stock_available_warn_on_audit`（出库单审核只记提示警告 `当前可用 N` 绝不拦截）、`gate.uom_precision`、`gate.no_source_permission`。

### 2.4 `Core/`
- `DocTypeRegistry.cs`、`DocumentRepository.cs`、`DocumentCommandService.cs`：
  - 统一实现 `SaveAsync`、`ExecuteActionAsync`、`ScanAsync`、`GetByIdAsync`；
  - 内部严格按 `DocTypeDefinition` 声明执行，**禁止出现按具体单据编码的 `if/switch` 分支**；
  - 完整协同 `IDbLockManager`、`lc_command_request`、`lc_hold`、`lc_opinion`、`lc_revoke_log`、`ISerialNumberGenerator`、`IParamResolver`（`AutoAuditParam`）、`IStockExecution`、`IInventoryPostingKernel`（含 `Reverse`）、`IBarcodePostingApplier`、`IScanResolverService`。

### 2.5 `SystemBinding/`、`Controllers/` 与架构守卫
- `DocumentSystemPageSource` / `DocumentSystemPageWriter` / `DocumentSystemBindingFactory`：把已注册的 `DocTypeDefinition` 自动投影为可绑定的 `ISystemPageSource` 与同事务委托 `IDocumentCommands` 的 `ISystemPageWriter`；更新 `SystemPageSourceRegistry` 动态融合之。
- `DocumentsController`（`GET /api/v1/documents/types`、`POST /api/v1/documents/{docType}/scan`、`POST /api/v1/documents/{docType}/{id}/actions/{action}`）。
- `DocumentArchitectureTests.cs`：源码扫描确保 `Features/Documents/Core/**` 与 `SystemBinding/**` 不含特定业务单据分支，并校验所有 `DocTypeDefinition` 绑定合法。

## 3. 波次分工
- **Wave 9A-1 (`wp9-be-doc-core`)**：`Abstractions/**`、`Entities/**`、`Gates/**`、`Core/**`、`DocumentKernelTests.cs`。
- **Wave 9A-2 (`wp9-be-doc-binding`)**：`SystemBinding/**`、`LowCode/SystemBinding/SystemPageSourceRegistry.cs`、`Controllers/**`、`DocumentServiceExtensions.cs`、`DocumentKernelIntegrationTests.cs`、`DocumentArchitectureTests.cs`。
- **Phase 4**：主代理接线 `Program.cs` (`AddDocumentKernelServices()`)，`wp9-verifier` 全量回归并重启 WP9 后端进程验证零启动报错。
