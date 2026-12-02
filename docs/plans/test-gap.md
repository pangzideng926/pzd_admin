# Spec 第 15 节关键测试缺口核对表

核对日期：2026-12-01  
核对基线：`server/Admin.Tests` 现有 297 个用例；`web` 216 个 Vitest 用例；`pda` 16 个 Vitest 用例。  
口径：以 Spec 第 15 节逐项核对测试名、关键断言和共享夹具接入情况；“已有”表示已有直接业务断言，“部分”表示只覆盖正向或缺少关键负例/边界，“缺失”表示未发现直接覆盖。

## 1. 底座

| Spec 要求 | 状态 | 证据 / 缺口 |
|---|---|---|
| 权限过滤器、有码/无码/未登录/超级管理员、独立权限码、`/auth/me` 按终端过滤菜单 | 已有 | `JwtAndPermissionFilterTests`、`AuthAndTenantTests.AuthMe_ShouldFilterMenusByClient...`、`PermissionActionMigrationTests` |
| 租户过滤、跨租户隔离、平台表不受影响 | 已有 | `EntityAuditAndTenantFilterTests`、`OrgIamTests.CrossTenantIsolation...`、各集成测试租户断言 |
| 数据权限 5 种范围及多角色并集 | 已有 | `DataScopeFilterTests.AllFiveDataScopesAndUnions...`、`OrgIamTests.UsersQuery_ShouldEnforceAllFiveDataScopes...` |
| 令牌刷新轮换、复用检测、吊销、终端隔离、单会话 | 已有 | `AuthAndTenantTests.RefreshTokenRotation...`、`ClientScopedLogout...` |
| 编号规则周期重置、并发不重号、回滚不占号、用满报错 | 已有 | `FileAndSerialRuleTests`，含 SQLite 文件库 20 并发用例 |
| 参数维度回退、分类树向上查找、默认值、缓存失效、命令内快照 | 已有 | `ParamAndTaskTests.Params_MultiDimensionalFallback...`、`Params_UpdateViaApi...`、`Params_Snapshot...` |
| 任务认领、确认/退回、超时提醒、逐级升级 | 已有 | `ParamAndTaskTests.Tasks_*` |
| Outbox 同事务、重试失败、消费幂等、TraceId 沿用 | 已有 | `OutboxAndTraceTests` |
| 9 动作迁移前后有效权限不变 | 已有 | `PermissionActionMigrationTests.LegacyMigration_ShouldBeIdempotent_And_PreserveEquivalentEffectivePermissions` |

## 2. 低代码与命令管线

| Spec 要求 | 状态 | 证据 / 缺口 |
|---|---|---|
| `validateConfig` 前后端共用 JSON 测试用例 | 已有 | `web/src/shared/lowcode/validateConfig.test.ts` 与 `PageConfigValidatorTests` 同读 `docs/test-fixtures/lowcode-validate-cases.json` |
| JSON Logic 共享用例同时在 Vitest 与 xUnit 执行 | 已有 | `web/src/shared/lowcode/rules.test.ts` 与 `JsonLogicRulesTests.SharedJsonLogicCases...` 同读 `lowcode-jsonlogic-cases.json` |
| DDL 差异分类、系统表只扩列、系统字段类型/必填限制 | 已有 | `LowCodePagePublishTests`、`Wp3CoreContractsTests`、配置面板/发布集成测试 |
| 主从事务保存与回滚、明细增删改、全空行、乐观并发、状态流转、白名单、EXISTS/LIKE、错误契约 | 已有 | `LowCodeRuntimeBasicTests`、`LowCodeCommandPipelineTests`、`DocumentKernelIntegrationTests` |
| 服务端操作顺序、批量部分成功、openPage 写关联、挂起拦截 | 已有 | `LowCodeCommandPipelineTests.FlowActions_RejectCloseReopen_HoldRelease...` 等 |
| 两种只读 | 已有 | `LowCodeRuntimeBasicTests.FieldPermissionsHiddenReadOnly...`、`LowCodeAuditAndHandlerTests.ComputeValidatePipeline_ReadOnlyHidden...` |
| 幂等键重复返回首次结果并标记 duplicated、业务去重、固定步骤、整体回滚、反向只追加 | 已有 | `LowCodeCommandPipelineTests.Pipeline_IdempotencyKey...`、`Pipeline_FixedStepOrder...` |
| 剩余数量公式、limits 取最小、pool 共享余量、草稿占用/释放 | 已有 | `LowCodeTransitionEngineTests.RemainingFormula_Pool_DraftOccupancy...` |
| 并发拉单不超额（SQLite 文件库、BEGIN IMMEDIATE） | 已有 | `LowCodeTransitionEngineTests.Concurrency_PullOnRealSqliteFileDb_BeginImmediate...` |
| 超额 forbid / allowPercent / split / 带原因放行 | 已有 | `LowCodeTransitionEngineTests.OverLimit_Forbid_AllowPercentParam_Split_And_OverrideWithReason...` |
| 多来源按顺序分摊、关联链回写/冲回、不重复累计、槽唯一写入方、无源权限、maxTimes/supersede、上游保护 | 已有 | `LowCodeTransitionEngineTests.Convert_Sequential...`、`LimitsOrigin_MultiLevelWriteback...`、`NoSource_AuditPermission...` |
| 自动推单幂等、深度限制、字段不齐降级草稿+任务且不回滚来源单、定时触发 | 已有 | `LowCodeTransitionEngineTests.AutoPush_OutboxIdempotency_DepthBreaker_DraftWithTask_And_ScheduleScan...` |
| 自定义业务状态、记录表汇总、SQL 数据源限制、字段权限裁剪（导出/打印） | 已有 | `LowCodeCommandPipelineTests.BlankRow_RecordDetailProtection_AutoAuditParam_And_StatusFields...`、`LowCodeSqlDatasourceTests`、`LowCodeFieldPermAndExportTests` |

## 3. 基础数据、条码、库存

| Spec 要求 | 状态 | 证据 / 缺口 |
|---|---|---|
| 物料有库存/条码时不能改管控类型；单位换算；场景默认仓位 | 已有 | `MasterDataCoreBindingTests`、`MasterDataDomainTests` |
| 条码生成张数/尾数、单品码数量 1、批号码必须有批号 | 已有 | `BarcodeDomainTests.Generate_ShouldHandleRemainder...`、`Generate_ShouldEnforceControlTypeRules...` |
| 在库条码不能直接作废；补打不改状态 | 已有 | `BarcodeDomainTests.Void_ShouldRejectInStock...`、`BarcodeApi_Generate1000_PrintRecord_Reprint...` |
| 拆分、合并、换码库存不变且关系可追溯 | 已补齐 | `BarcodeDomainTests.Split_Merge_Replace...`、`InventoryPostingKernelTests.Barcode_Container...` 与 `InventoryPostingKernelTests.Barcode_PureSplitMergeReplace_InStock_ShouldKeepInventoryFourDimensionsAndLedgerUnchanged` |
| 装箱校验：状态、同仓位、不在其他容器、容量、混装、品号物料不能装、最多 3 层、不成环 | 已有 | `BarcodeContainerIntegrationTests.ContainerApi_Pack7Validations...` |
| 拆箱、转箱、扫容器展开、部分移动自动拆出 | 已有 | `BarcodeContainerIntegrationTests.ContainerApi_Pack7Validations_Unpack_Transfer_DocMovement_And_Scan...` |
| 容器操作不产生库存流水 | 已补齐 | 本轮在 `InventoryPostingKernelTests.Barcode_Container...` 增加装箱/转箱/拆箱前后 `inv_ledger` 数量不变断言 |
| 通用入出库门禁、FIFO 推荐、批号码部分出库拆新码、单位精度 | 已有 | `InventoryCenterIntegrationTests.StockExecution...`、`LotBarcode_PartialOutbound...` |
| 过账内核逐行动作表、负库存、整批原子、排序加锁、条码数量一致、幂等、冲销不足提示当前可用、冻结、锁定动用范围 | 已有 | `InventoryPostingKernelTests` 各用例；冲销不足断言包含“当前可用 10” |
| 直入直出审核不动库存；并发两张出库单先成后败并提示可用量 | 已有 | `DocumentKernelTests.OutboundExecuteAndUnexecute...`、`SalesFlowTests.DeliveryAuditWarnsWithoutDeducting_CompetingDeliveries...` |
| FIFO 四个级别、排序组合、越序原因/授权、越序记录 | 已补齐 | 原已有 warn/strict_by_day/strict 正向和导出；本轮补 `none` 级不管控，以及 strict 操作人与授权人均无 `inv:fifo:action:override` 时 422 |
| 一致性核对 C-01～C-04；待核行可用按 0 | 已补齐 | 原已有 C-01/C-02 与待核阻断；本轮在同一集成用例人为制造 C-03（Locked>OnHand）与 C-04（无效/无流水在途）并断言规则、方向与待核 |
| 盘点冻结普通单据拦截，仅本盘点调整单可执行，冻结/解冻时机 | 已有 | `InventoryPostingKernelTests.FreezeService...`、`StocktakeFlowTests.FullWarehouseStocktake_Freeze...` |

## 4. 仓储流程

| Spec 要求 | 状态 | 证据 / 缺口 |
|---|---|---|
| 采购 P1 入库上限、审核回写、反审核冲回、订单自动关闭 | 已有 | `PurchaseReceivingIntegrationTests.P1_OrderToReceipt...` |
| 采购严控物料拦截 P1/P2 | 已补齐 | P1 直接入库 422 已有；本轮补 P2（送货单转采购入库）严控负例 |
| 采购 P2：订单 → 送货单 → 采购入库，上限为送货单行剩余 | 已补齐 | `PurchaseReceivingIntegrationTests.P2P3P4_ReceivePaths...` 覆盖超送货单行 422 与合法入库 |
| 采购 P3：订单 → 送货单 → 暂收 → 暂收入库，上限为暂收行剩余 | 已补齐 | 同上，覆盖超暂收行 422 与合法暂收入库 |
| 采购 P4：订单 → 暂收 → 暂收入库，上限为暂收行剩余 | 已补齐 | 同上，覆盖超暂收行 422 与合法暂收入库 |
| 采购 P5：检验入库上限、合格/不合格、回写与冲回 | 已有 | `StrictMaterial_P1Blocked_And_P5_OrderReceiveIqcReceipt...` |
| 两个出口共用暂收余量、超收参数、并发收货、可退量/超退权限 | 已补齐 | 超收/并发/退货已有 `PurchaseFlowDomainTests` 与退货测试；`PurchaseReceivingIntegrationTests.ReceiveLine_TwoExits_And_SharedPool_ShouldEnforceMutualExclusionAndPoolCap` 已补齐双出口互斥与暂收共享池端到端验证 |
| 销售可发数量公式（含未执行发货占用）、竞争出库、自动关闭、可退量、无源退货权限 | 已有 | `SalesFlowTests` |
| 其他出入库累计执行不超过申请、保存即审核参数、报废锁定/转报废仓 | 已有 | `OtherScrapFlowTests` |
| 调拨在途、只有调入方确认、调入不超过调出、跨仓移库拦截 | 已有 | `TransferMoveFlowTests`、`DocumentKernelTests.TransitTransfer...` |
| 盘点不写库存、差异原因必填、超阈值复盘、冻结/解冻、调整单例外 | 已有 | `StocktakeFlowTests`、`InventoryPostingKernelTests.FreezeService...` |

## 5. PDA

| Spec 要求 | 状态 | 证据 / 缺口 |
|---|---|---|
| 缺少幂等键返回 400 | 已有 | `PdaFlowTests.MissingIdempotencyKey_ShouldReturn400_AcrossAllWriteEndpoints` |
| 重复提交返回首次快照、不重复扣库存；超时后只能查询结果 | 已有 | `PdaFlowTests.IdempotentReplay_And_RequestStatusQuery...` |
| 同一条码不能出现在两张未完成单据；同单箱码只扫一次 | 已有 | `PdaFlowTests.BusinessDedup_CrossDocBarcodeConflict...` |
| 扫码物料不符、未知码、容器展开 | 已有 | `PdaFlowTests.PdaScan_MaterialMismatch...` |
| PDA 采购/销售/调拨/其他/报废/盘点端到端 | 已有 | `PdaFlowTests.PdaEndToEnd_Purchase_Sales_TransferMove_OtherScrap_Stocktake...` |

## 6. 本轮优先补齐清单

1. 库存一致性 C-03/C-04：已补（见 `InventoryCenterIntegrationTests.ConsistencyCheck_ShouldDetectC01ToC04...`）。
2. 容器操作不产生库存流水：已补（见 `InventoryPostingKernelTests.Barcode_Container...`）。
3. FIFO `none` 级与 strict 无独立权限负例：已补（见 `InventoryCenterIntegrationTests.Fifo_Recommend...`）。
4. 采购 P2/P3/P4 端到端路径、P2 严控负例、两个出口共用暂收余量：已补齐（见 `PurchaseReceivingIntegrationTests.P2P3P4_ReceivePaths...` 与 `ReceiveLine_TwoExits_And_SharedPool...`）。
5. 拆分/合并/换码后库存四维不变的纯操作级断言：已补齐（见 `InventoryPostingKernelTests.Barcode_PureSplitMergeReplace_InStock_ShouldKeepInventoryFourDimensionsAndLedgerUnchanged`）。
