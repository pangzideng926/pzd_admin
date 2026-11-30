# WP11 实施计划：销售收发、其他出入库与报废、调拨移库、盘点（Spec §12.3–12.7）

> 对应验收期：Spec §16 第 11 期（销售收发、其他出入库与报废）与第 12 期（调拨移库、盘点）。

## 1. 架构原则与共享约束
1. **内核隔离**：严格遵守 `DocumentArchitectureTests`，通用内核目录 `Features/Documents/{Core,SystemBinding,Gates}/**` 不新增任何业务单据字面量；四大领域分别隔离在 `Features/Warehouse/{Sales,OtherScrap,Transfer,Stocktake}/**`。
2. **共享启动文件统一接线**：`DatabaseInitializer.cs`、`DatabaseSeeder.cs`、`Program.cs` 由 Coordinator 在合并四个并行模块后统一接线。
3. **Seeder 幂等性**：全库菜单 `PermissionCode` 唯一；凡添加独立权限按钮 `lc:{page}:action:{code}` 必须同时配齐标准 8 个动作按钮（含 `other`）；所有内置 `PageConfig` 启动时通过 `PageConfigValidator` 双重校验；若 `IDocumentExtension` 负责回写已执行/已退回数量，则对应 `LcTransition.Writebacks` 设为 `[]` 以避免重复累加。

---

## 2. 模块与单据矩阵（共 13 种单据、39 张物理表）

| 模块 | 单据编码 | 名称 | 物理表前缀 | 动作 / 过账模式 | 核心业务规则 |
|---|---|---|---|---|---|
| 销售收发 (`Sales`) | `sal_order` | 销售订单 | `wms_sal_order_*` | Audit: `None` | 记录 `executed_qty` / `returned_qty`；全行发完自动关闭 |
| | `sal_delivery` | 销售发货单 | `wms_sal_delivery_*` | Audit: 可用提醒；Execute: `StockOutbound(sales_outbound)` | `可发 = 订单 - 已发 + 已退 - 其他未执行发货单关联量`；支持 `doc.auto_audit` |
| | `sal_return` | 销售退货单 | `wms_sal_return_*` | Execute: 扩展按检验过账 (`sales_return_inbound`) | 无源需 `lc:sal_return:action:audit_no_source`；`可退 = 原发货 - 已退`；合格入可用，不合格入 `qc_unqualified` 锁定或不良品仓 |
| 其他与报废 (`OtherScrap`) | `oth_in_apply` | 其他入库申请 | `wms_oth_in_apply_*` | Audit: `None` | 仅表达诉求不动库存 |
| | `oth_in` | 其他入库单 | `wms_oth_in_*` | Audit/Execute: `StockInbound(other_inbound)` | 有源累计不超过申请（除非 `doc.allow_over_issue`）；可直办；支持 `doc.auto_audit` |
| | `oth_out_apply` | 其他出库申请 | `wms_oth_out_apply_*` | Audit: `None` | 仅表达诉求不动库存 |
| | `oth_out` | 其他出库单 | `wms_oth_out_*` | Audit: 可用提醒；Execute: `StockOutbound(other_outbound)` | 有源累计不超过申请；可直办；支持 `doc.auto_audit` |
| | `inv_scrap` | 报废单 | `wms_scrap_*` | Save 锁定 / Audit 审批 / Execute 核销或转入报废仓 | 登记即 `Lock(admin_freeze)`；`scrap_out` 核销锁定出库；`scrap_transfer_in` 解锁并调入报废仓 |
| 调拨移库 (`Transfer`) | `inv_move` | 移库单 | `wms_move_*` | Execute: `StockMove(move_out/move_in)` | 仅限同仓不同库位；跨仓被 `gate.same_warehouse_only` 拦截 422 |
| | `inv_transfer` | 调拨单 | `wms_transfer_*` | Audit: `TransitOut(transfer_out)`；Execute: `TransitIn(transfer_in)` | 仅限跨仓；调出增加在途并给调入方生成 `SysTask`；仅调入方确认调入；调入 ≤ 调出；少收需填原因，差额留在途并生成处理任务 |
| 盘点管理 (`Stocktake`) | `stk_plan` | 盘点单 | `wms_stk_plan_*` | 全动作 `PostingMode.None` | **盘点单永不写库存**；下发冻结全仓或指定库位并固化账面快照；提交自动生成只含差异行的 `stk_diff` |
| | `stk_diff` | 盘点差异单 | `wms_stk_diff_*` | Audit: 生成 `stk_adjust` | 每条差异行原因必填（≥4 字）；超过 `stocktake.recount_threshold` 必须复盘后才可审核 |
| | `stk_adjust` | 盘点调整单 | `wms_stk_adjust_*` | Execute: 盈 `StocktakeGain` / 亏 `StocktakeLoss` (`AllowedStocktakeId`) | 仅本盘点调整单可在冻结范围内豁免过账；全部调整执行完自动关闭 `stk_plan` 并解冻库位 |

---

## 3. 实施阶段与并行 Worker 分工

1. **Phase 1**：落盘本计划文档、更新 Swarm 标题与执行检查清单、提交计划文档到 `main`。
2. **Phase 2（4 路并行，`gemini-4-hydrogen-high` + `share`）**：
   - `wp11-be-sales`：`Features/Warehouse/Sales/**` + `Integration/SalesFlowTests.cs`
   - `wp11-be-other-scrap`：`Features/Warehouse/OtherScrap/**` + `Integration/OtherScrapFlowTests.cs`
   - `wp11-be-transfer`：`Features/Warehouse/Transfer/**` + `Integration/TransferMoveFlowTests.cs`
   - `wp11-be-stocktake`：`Features/Warehouse/Stocktake/**` + `Integration/StocktakeFlowTests.cs`
3. **Phase 3**：
   - `--no-ff` 合并 4 个分支到 `main` 并回收 worker；
   - 在 `DatabaseInitializer.cs`、`DatabaseSeeder.cs`、`Program.cs` 完成统一接线；
   - 派出 `wp11-verifier` 运行后端与前端全量测试及架构/幂等验证；
   - 替换本地 `Admin.Server.dll` 进程，通过 `browser` 子代理按 §16 第 11–12 期执行端到端浏览器验收并留存截图证据。
