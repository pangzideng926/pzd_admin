# 低代码平台增强（P0 + P1 + P2）UI 自动化验收报告

- **执行日期**：2026-12-02
- **验收环境**：洁净 `.ui-acceptance/ui-acceptance.db` 重建发布态环境（后端 `http://127.0.0.1:5100`，Web `http://127.0.0.1:5273`，PDA `http://127.0.0.1:5274`）
- **专项脚本**：[test-lowcode-enhance.mjs](file:///e:/pzd/pzd-admin/ui-tests/test-lowcode-enhance.mjs)

## 1. 本次低代码增强专项 E2E 结果（14 / 14 Passed）

| 用例编号 | 验收场景 | 核心断言与实测结果 | 证据截图 |
|---|---|---|---|
| `ENH-01-1` | 运行时明细级联过滤 | 选择仓库 `UI主仓` 后库位仅列 `主仓-01位`，未出现 `二仓-01位`（`主仓=true, 二仓=false`） | — |
| `ENH-01-2` | 上游变更自动联动清空 | 明细行将仓库由 `UI主仓` 切换为 `UI二仓` 后，下游 `库位` 自动清空还原为 `请选择库位` | — |
| `ENH-01-3` | 批量选品号弹窗 + `fill` 回填 | 点击「批量选择物料」多选 2 项物料，一次生成 2 行并自动回填单位 `件(UI)` | — |
| `ENH-01-4` | 批量加行单据提交 | 补全批次与数量后保存 `pur_receipt` 成功，返回单号 `PR-20261202-0006` | — |
| `ENH-01-5` | 列表关联外键中文回显 | 列表行正确展示 `UI测试供应商`、`UI主仓`，无 16–22 位雪花 ID 裸露 | — |
| `ENH-01-6` | 详情抽屉外键中文回显 | 重新打开详情编辑抽屉，供应商 `combobox` 正确回显 `UI测试供应商` | [enh-01-batch-cascade.png](file:///e:/pzd/pzd-admin/ui-tests/shots/enh-01-batch-cascade.png) |
| `ENH-02-1` | 配置器数据源全下拉化 | `/lc/pages` 选中 `pur_receipt` 明细字段 `material_id`，确认渲染 `目标页面编码` 与 `选择交互方式` 下拉 | — |
| `ENH-02-2` | 规则编辑器 `ref.*`/`param.*` 补全 | 新增校验规则后，`JsonLogicEditor` 自动呈现 `选择引用字段 ref.*` 与 `选择系统参数 param.*` 下拉 | — |
| `ENH-02-3` | 配置器流转页签拓扑图 | 切换「流转」Tab，确认渲染紧凑只读拓扑图及节点 `[data-graph-node="pur_receipt"]` | [enh-02-config-source-graph.png](file:///e:/pzd/pzd-admin/ui-tests/shots/enh-02-config-source-graph.png) |
| `ENH-03-1` | 流转中心可视化流程图视图 | `/lc/transitions` 切换「流程图视图」，渲染全量单据节点与 16 条带触发标签的流转连线 | [enh-03-transitions-graph.png](file:///e:/pzd/pzd-admin/ui-tests/shots/enh-03-transitions-graph.png) |
| `ENH-03-2` | 点击连线打开编辑抽屉 | 点击流程图中的流转连线 Pill 成功打开编辑规则抽屉 | — |
| `ENH-03-3` | 节点端口拖线新建流转规则 | 勾选「显示未连线单据」并自适应画布，从 `pur_order` 输出端口拖拽连线至 `sal_order` 节点，自动打开新建抽屉并预填编码 `pur_order_to_sal_order` | — |
| `ENH-04-1` | 单据追溯抽屉拓扑图视图 | 采购订单拉单生成采购入库单并打开「上下游追溯」，切换「拓扑图」同时渲染根节点 `pur_receipt:*` 与上游节点 `pur_order:*` | [enh-04-trace-graph.png](file:///e:/pzd/pzd-admin/ui-tests/shots/enh-04-trace-graph.png) |
| `ENH-04-2` | 拓扑图节点点击跳转 | 点击上游 `pur_order` 节点成功跳转至 `/lc/pur_order/...` 详情页 | — |

## 2. 洁净库既有全量 UI 回归结果（130 / 130 Passed）

在本次 P0 + P1 + P2 全部合入后的同一洁净重建验收库上，按规范顺序依次跑通以下既有用例（全部 0 失败）：

| 回归套件 | 通过 / 总数 | 说明 |
|---|---|---|
| `node test-phase8-9.mjs` | **8 / 8 passed** | 第 8 期流转引擎 + 第 9 期库存中心与追溯 |
| `node test-phase10.mjs` | **33 / 33 passed** | 第 10 期采购全链路 + 严控拦截 + 采购退货 |
| `node test-phase11.mjs` | **52 / 52 passed** | 第 11 期销售发货/退货、其他出入库与报废 |
| `node test-phase12.mjs` | **25 / 25 passed** | 第 12 期同仓移库、仓间调拨与盘点全闭环 |
| `node test-phase13-pda.mjs` | **12 / 12 passed** | 第 13 期 PDA 扫码入出移盘、容器、弱网幂等与离线保护 |
| **合计（既有回归）** | **130 / 130 passed** | 零回归影响 |
