# Phase 6–7 UI 自动化测试报告：基础数据与条码容器中心

## 执行结果

- 测试文件：`ui-tests/test-phase6-7.mjs`
- 执行命令：`cd ui-tests; $env:CI = 'true'; node test-phase6-7.mjs`
- 最终结果：`RESULT: 12/12 passed`
- 退出码：`0`
- 全部仓库、库位、往来单位、包装规格、容器类型及物料（`UI06_LOT_*`）均为本测试脚本独立新建，严禁且未触碰 `UI-MEL01`/`UI-MEI01`/`UI-MEU01` 业务夹具库存。

## 逐项结果

| 检查项 | 结果 | 说明 |
|---|---:|---|
| P6-01 仓库/库位/往来单位/包装规格/容器类型通过绑定低代码页 UI 创建成功 | PASS | 在 `md_warehouse`、`md_location`、`md_partner`、`md_package_spec`、`md_container_type` 页面逐一创建 |
| P6-02 物料主数据 UI 创建及场景默认仓位明细保存成功 | PASS | 新建批号物料并保存「场景默认仓位」子表规则 |
| P6-03 BOM 创建自引用/环路被领域门禁拦截并提示 | PASS | `md_bom` 自引用保存时被提示拦截，无环路落库 |
| P6-04 导入向导全批校验拦截含错误行文件且有效行未部分污染入库 | PASS | 上传含非法缺失行的 CSV 后报告第 2 行错误并拦截整批（有效行持久化为 0） |
| P6-05 已有条码的物料修改管控类型被服务端拒绝 | PASS | 生成条码后编辑该物料管控类型（批号→单品）被服务端拒绝 |
| P7-01 条码中心成功生成 1000 张批号码并支持大批量受保护打印预览 | PASS | `/barcode/generate` 预览并落库 1000 张批号码，启用前 100 张受保护打印范围打开预览 |
| P7-02 条码补打留痕且打印次数+1、状态保持不变 | PASS | 补打后 `printCount=1` 且 `flowStatus=created` 不变 |
| P7-03 条码拆分成功生成子码且可查 | PASS | `10 -> 6 + 4` 拆分生成子码可检索 |
| P7-04 条码换码后原码作废且详情抽屉可追溯上下游条码关系 | PASS | 换码生成新码并可在详情抽屉「溯源」页签查看原码 |
| P7-05 批号码批量合并成功（2×10->20 且原码作废） | PASS | 勾选 2 张同批号码执行批量合并生成 20 数量新码 |
| P7-06 未入库条码作废成功，已入库在库条码严格禁止作废 | PASS | 未入库条码作废为 `void`；隔离入库后的 `in_stock` 条码作废操作被拦截 |
| P7-07 容器生成、装箱防重校验、扫码解析内容物、转箱与拆箱全链路通过 | PASS | 完成 2 个容器生成、装箱、`cnt2` 重复装箱拦截、扫码解析出内部条码、转箱与全量拆箱 |

## 截图证据

最终运行截图保存在 `ui-tests/shots/`：

- `ph06-01-masterdata-setup.png`
- `ph06-02-bom-cycle-blocked.png`
- `ph06-03-import-batch-validate.png`
- `ph07-01-generate-1000.png`
- `ph07-02-records-ops.png`
- `ph07-03-container-scan-resolve.png`
- `ph07-04-container-ops.png`
