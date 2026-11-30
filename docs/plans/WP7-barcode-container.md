# WP7 条码与容器中心实施计划（Spec §10）

## 1. 目标与范围
按照 `docs/specs/2026-11-30-admin-design.md` §10 及关联 §9 / §15 / §16 第 7 期验收标准，实现完整的条码与容器中心（6 张 `bc_*` 物理表、批量发号、条码生成/预览、打印/补打/作废/拆分/合并/换码、容器装拆转与 3 层嵌套防环、单据扫码解析、独立菜单与手写前端页面、默认编号规则与标签打印模板种子）。

## 2. 物理表结构（6 张 `bc_*` 表）
1. `bc_generate_batch`：生成批次（BatchNo 租户内唯一、MaterialId、Kind、LotNo、TotalQty、PerPackQty、PackCount、UomId、ProduceDate、ExpireDate、SourcePage/Id/LineId、GeneratedBy/At、TraceId）
2. `bc_barcode`：条码主表（Code 租户内唯一不可改、Kind=`unit`/`lot`/`container`、MaterialId、LotNo、Qty、UomId、FlowStatus=`created`/`received`/`in_stock`/`in_transit`/`issued`、ValidStatus=`normal`/`void`、QualityStatus=`uninspected`/`qualified`/`unqualified`/`scrapped`、WarehouseId、LocationId、ContainerId、ProduceDate、ExpireDate、InDate、GenerateBatchId、SourcePage/Id/LineId、PrintCount、LastPrintedAt）
3. `bc_barcode_log`：条码履历（BarcodeId、Action、DocPage/Id/No、QtyBefore/Delta/After、From/To WarehouseId & LocationId & ContainerId、From/To QualityStatus、OperatorId、OccurredAt、TraceId、Remark）
4. `bc_barcode_relation`：条码溯源关系（ParentId、ChildId、Type=`split`/`merge`/`replace`、Qty、OperatorId、OccurredAt、TraceId）
5. `bc_container`：容器扩展档案（BarcodeId 唯一、Code、ContainerTypeId、Status=`empty`/`in_use`/`disabled`、ParentContainerId、WarehouseId、LocationId）
6. `bc_container_log`：容器作业日志（ContainerId、Action=`pack`/`unpack`/`transfer_out`/`transfer_in`、TargetType=`barcode`/`container`、TargetId/Code、Qty、TargetContainerId、From/To WarehouseId & LocationId、OperatorId、OccurredAt、TraceId）

## 3. REST API 与 DTO 契约（Spec §10.6）
- `POST /api/v1/barcodes/generate`（`barcode:generate:create`）：支持 `{ previewOnly: true | false, kind, materialId, lotNo?, totalQty, perPackQty, produceDate?, batchNo?, sourcePage?, sourceId?, sourceLineId?, remark? }` + 请求头 `Idempotency-Key`；返回 `{ batch, barcodes, previewCodes, duplicated }`。
- `GET /api/v1/barcodes/batches`（`barcode:barcode:select`）：分页查询生成批次，含物料信息、`printedCount`、TraceId。
- `GET /api/v1/barcodes`（`barcode:barcode:select`）：支持 `code` / `materialId` / `lotNo` / `kind` / `flowStatus` / `validStatus` / `qualityStatus` / `warehouseId` / `locationId` / `containerId` / `batchId` / `dateFrom` / `dateTo` 筛选，并附带 `isHeld` 挂起标识。
- `GET /api/v1/barcodes/{code}`（`barcode:barcode:select`）：返回 `{ barcode, logs, parents, children, hold, docLinks }`。
- `POST /api/v1/barcodes/{code}/actions/reprint`（`barcode:barcode:other`）：仅正常未作废条码允许，挂起不拦截补打；写履历，不改流转/质量状态。可选关联打印请求。
- `POST /api/v1/barcodes/{code}/actions/void`（`lc:barcode:action:void`）：仅 `created` 或 `issued` 允许（`received`/`in_stock`/`in_transit` 返回 422）；保留原 `FlowStatus`，仅改 `ValidStatus=void`。
- `POST /api/v1/barcodes/{code}/actions/split`（`lc:barcode:action:split`）：仅正常批号码且 `splitQty` 按单位精度合法且 `< qty`；生成新批号码继承属性（不在任何容器内），记 `split` 关系与双向履历。
- `POST /api/v1/barcodes/{code}/actions/merge`（`lc:barcode:action:merge`）：至少 2 个相同物料/批号/仓位/流转/质量/单位的正常批号码；旧码作废，新码汇总数量，记 `merge` 关系与履历。
- `POST /api/v1/barcodes/{code}/actions/replace`（`lc:barcode:action:replace`）：所有正常未作废未挂起条码（单品/批号）；新码继承全属性与容器归属，旧码作废，记 `replace` 关系并调用 `IBarcodeReplaceStockHook`。
- `GET /api/v1/containers` & `GET /api/v1/containers/{code}`（`barcode:barcode:select`）：容器列表与详情（含直接/递归子项）。
- `POST /api/v1/containers/generate`（`barcode:container:update`）：按 `containerTypeId` 与 `count` 生成容器码及 `bc_container`。
- `POST /api/v1/containers/{code}/pack`（`barcode:container:update`）：装箱（支持条码或子容器；校验正常态、`received`/`in_stock`、同仓位、不在他容器、容量按个数/数量、`barcode.container_allow_mixed` 仓库>全局、嵌套允许且 <=3 层无环）。
- `POST /api/v1/containers/{code}/unpack`（`barcode:container:update`）：拆箱（部分或全部；变空后重置 `empty` 清仓位）。
- `POST /api/v1/containers/{code}/transfer`（`barcode:container:update`）：转箱（单事务从原容器拆入目标容器，执行全套装箱校验）。
- `GET /api/v1/scan/{value}`（`barcode:barcode:select`）：依次按条码/容器（容器展开全部递归内容物）-> 物料 -> 库位 -> 已发布低代码单据号解析返回统一结构。

## 4. 波次分工
- **Wave 7A-1 (`wp7-be-bc-core`)**：`ISerialNumberGenerator` 批量扩展（保持 `NextAsync` 不变）、6 张 `bc_*` 实体与迁移器、`BarcodeDtos.cs`、`IBarcodePostingApplier`、`BarcodeGenerationService`、`BarcodeOperationService`、`BarcodeGuards`、`BarcodeDomainTests.cs`。
- **Wave 7A-2 (`wp7-be-bc-api` || `wp7-fe-bc-pages`)**：
  - `wp7-be-bc-api`：`ContainerScanDtos`、`ContainerService`、`ScanResolverService`、Controllers、`BarcodeSeeder`（菜单 + 权限 + 5 编号规则 + 3 标签模板）、`BarcodeServiceExtensions`、`BarcodeContainerIntegrationTests.cs`。
  - `wp7-fe-bc-pages`：`web/src/features/barcode/**`（生成页、记录页+详情抽屉+操作弹窗、容器管理页、统一扫码解析弹窗、Vitest 单测）及 `routeRegistry.ts` / `routeRegistry.test.ts`。
- **Phase 4**：主代理接线 `DatabaseInitializer.cs`/`DatabaseSeeder.cs`/`Program.cs`，`wp7-verifier` 全量前后端测试 + 主工作区 `npm run build`，重启后端并执行 `browser` Spec §16 第 7 期验收。
