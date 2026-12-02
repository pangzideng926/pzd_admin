# UI 自动化测试参考（必读）

## 环境

- 后端 API: `http://127.0.0.1:5100`（Release，独立 SQLite 库 `.ui-acceptance/ui-acceptance.db`）
- Web: `http://127.0.0.1:5273`，PDA: `http://127.0.0.1:5274`
- 登录: 租户 `default` / 账号 `admin` / 密码 `Admin@123`
- 工作目录: `E:/pzd/pzd-admin/ui-tests`，用 `node <file>.mjs` 运行，PowerShell 7 执行
- **不要用 PowerShell 的 Set-Content/-replace 修改 .mjs 文件**（会破坏 UTF-8 中文编码）。改用 edit 工具或 Node 脚本写文件。

## 助手模块

- `helpers/browser.mjs`: `launchBrowser()`、`newPage(browser)`（playwright-core + 本机 Chrome，headless）
- `helpers/auth.mjs`: `loginWeb(page)`、`apiLogin()`、`apiGet/apiPost`、`WEB_BASE/PDA_BASE/API_BASE`、`ADMIN`
- `helpers/lc-api.mjs`: `createRecord(code,payload)`、`queryPage(code,{keyword})`、`getRecord(code,id)`、`executeAction/auditRecord`、`getMeta`、`inventoryBalance({keyword})、inventoryLedger`
- `helpers/lc-ui.mjs`（Web 低代码 UI 操作）:
  - `openList(page, code)` 打开 `/lc/{code}` 列表
  - `clickNew(page)` 返回新增抽屉 drawer（`[role=dialog]`）
  - `fillField(drawer, label, value)` 单头文本/数字/日期（aria-label 精确匹配）
  - `selectLookup(page, drawer, label, nameFragment)` 单头引用字段。传名称或业务编码片段均可命中（2026-12-01 起 lookup 已纳入编码匹配）
  - `fillGridCell(drawer, detailTitle, colLabel, row, value)` 明细文本/数字单元格
  - `selectGridLookup(page, drawer, detailTitle, colLabel, row, nameFragment)` 明细引用单元格
  - `saveAndCapture(page, drawer, code)` 点保存并捕获响应，返回 `{id, docNo, raw}`；保存失败抛错（含服务端 422 消息）
  - `searchList(page, keyword)`、`findRow(page, docNo)`、`rowStatus(page, docNo)`
  - `auditRow(page, docNo, '确认'|'审核'|'反审核'|'取消确认')` 勾选行后走“确认/审核”下拉，自动处理执行结果对话框，失败会抛错
  - `confirmAndAudit(page, docNo)` 确认+审核两步
  - `pullInDrawer(page, drawer, {ruleName, sourceDocNo, quantities})` 详情抽屉内“选单”拉单：选规则→搜来源单号→勾选全部候选行→确定带入
- `helpers/fixtures.mjs`: `setupFixtures()` 幂等创建主数据并写 `fixtures.json`；`loadFixtures()` 读取

## 已有夹具数据（fixtures.json）

| key | code | 名称 | 说明 |
|---|---|---|---|
| uom | UI-PCS | 件-UI | 计量单位 |
| whMain | UI-WH01 | UI主仓 | 普通仓 |
| whSecond | UI-WH02 | UI二仓 | 普通仓（调拨用） |
| whScrap | UI-WHSC | UI报废仓 | 报废仓 |
| locMain1/locMain2 | UI-L0101/0102 | 主仓-01/02位 | 库位 |
| locSecond | UI-L0201 | 二仓-01位 | |
| locScrap | UI-LSC01 | 报废仓-01位 | |
| supplier | UI-SUP01 | UI测试供应商 | |
| customer | UI-CUS01 | UI测试客户 | |
| matExemptLot | UI-MEL01 | P10免检批号料 | lot + exempt |
| matReqLot | UI-MRL01 | 需检批号料 | lot + required |
| matStrictLot | UI-MSL01 | P10严控批号料 | lot + strict |
| matExemptItem | UI-MEI01 | 免检品号料 | item + exempt |
| matExemptUnit | UI-MEU01 | 免检单品料 | unit + exempt |

需要更多物料/仓库时用 `createRecord` 自行创建（字段参考 `shots/meta-summary.json` 和 `shots/meta-<code>.json`）。

## 已验证的关键事实

1. 表单控件 aria-label = 字段 label；单头输入框 id = `rt-field-{fieldCode}`
2. 明细单元格 aria-label = `{明细表标题}-{列label}-第{N}行`，例如 `单据明细-物料-第1行`、`单据明细-订单数量-第1行`。采购/销售等单据明细表标题都是 `单据明细`
3. 新建在抽屉（role=dialog），URL 不变；保存成功 toast `新增成功`，抽屉自动关闭
4. 单号 serial 自动生成（`保存后自动生成`），无需填写；保存响应里有 `doc_no`
5. 审核链路：列表勾选行 → `确认/审核` 下拉 → `确认`；再 → `审核`。状态徽标 `待确认/已确认/已审核`。批处理结果对话框点 `知道了` 关闭
6. **批号(lot)物料入库类单据必须填 `批次号` 列**；**入库执行必须在明细行选 `仓库`+`库位`**（拉单不会带过来）
7. 拉单只在详情抽屉内：按钮 `选单`（页面上有 2 个同名按钮，用 `.first()`），对话框标题 `选单带入`；多规则时先用 combobox `拉单规则` 选规则；搜索框 aria-label `来源单号或关键字`；行勾选框 aria-label `选择来源行 {docNo} 第{N}行`；确认按钮 `确定带入`；拉单后 toast 提示且**不会自动保存**，需再点保存
8. 库存验证：`inventoryBalance({keyword:'物料编码'})` 返回 items[]，字段 `onHand/locked/available/inTransitQty/warehouseCode/locationCode/lotNo/controlType`
9. 单据详情 `getRecord(code,id)` 返回 header + `lines` + `barcodes`；行上 `executed_qty` 为回写执行量；`progress` 0=未执行 1=部分 2=已执行；`docStatus` 0=待确认 1=已确认 2/3=已审核
10. Radix Select/Popover 的选项渲染在 body Portal，**不要在 drawer 作用域内找 role=option**，用 `page.getByRole('option', ...)`；选项点击前要等其可见（数据异步加载）
11. lookup 搜索匹配名称与业务编码——选 fixture 时用名称片段（如 `UI主仓`、`免检批号料`）或编码片段均可
12. 流转规则（target 拉 source）：pur_receipt←pur_order/pur_delivery/pur_iqc；pur_delivery←pur_order；pur_receive←pur_order/pur_delivery；pur_temp_receipt←pur_receive；pur_return←pur_receipt；sal_delivery←sal_order；sal_return←sal_delivery；stk_diff←stk_plan
13. 参考已通过的完整测试: `test-phase10-p1.mjs`（采购订单→入库→审核→库存验证→反审核冲回）
14. 每行单元格编辑不需要点击激活，直接 fill；grid 的仓库/库位/物料等列是 combobox（用 selectGridLookup），数量/批次号/备注是 input（用 fillGridCell）

## PDA 要点（第13期）

- PDA 登录: `page.goto(PDA_BASE+'/login')`，`getByLabel('账号').fill`、`getByLabel('密码').fill`、点 `登录 PDA 终端`，落地 `/`（WMS 作业工作台）；租户编码默认已填 default
- 扫码: `page.evaluate((c) => window.__pdaTriggerScan(c), code)`，反馈在 `data-testid="pda-scan-feedback"`；或填 `input[aria-label*="扫码输入"]` 后回车
- 提交按钮各页不同：`一次性提交作业`/`一次性提交发货`/`确认同仓移库`/`提交盘点并生成差异单` 等；成功提示 `作业提交成功`（role=status）
- **每个测试用全新 browser context 或开场 localStorage.clear()**——`pzd-pda-pending-submit` 残留会锁死提交
- 菜单瓷贴：采购暂收/入库 `/work/purchase`、销售发货/退货 `/work/sales`、移库与调拨 `/work/move`、其他出入/报废 `/work/other`、盘点 `/work/stocktake`、条码 `/work/barcode`、容器 `/work/container`、扫码 `/scan`、库存查询 `/query/inventory`
- 条码生成：PDA `/work/barcode` 现场生成选物料+批次号+数量，或 Web 条码中心 `/barcode/generate`
- 详细 PDA 选择器清单在会话分析报告，需要时用源码 `pda/src/pages/*.tsx` 核对

## 销售/其他出入库/报废要点（第11期）

- **销售发货/退货、其他出库、报废是「审核」+「执行」两步**：审核不过账库存；列表勾选行 → `业务操作` 下拉 → `执行过账`（发货/退货）或 `执行`（出库/报废）。用 helper `bizActionRow(page, code, id, action)`，它处理批量结果对话框。直接审核 `oth_in` 立即过账，无执行步骤
- **超额发货**：审核仅警告不拦截；执行时整单失败提示 `可用不足，当前可发 N`，库存不变、`executed_qty` 保持 0（原子性）
- 销售退货执行后回写发货行与订单行 `returned_qty`；手工新建退货单自动 `noSource=true`，列表接口已支持投影 `noSource` 并在界面展示「无源」徽标与来源筛选，详情新建抽屉亦有无源提示横幅
- `oth_out` 链路：申请单(oth_out_apply)→审核→拉单→审核→`执行`；全额执行后申请单自动关闭 `docStatus=3`；超申请量拉单候选为空、直接 API 创建 422
- `inv_scrap` 转入报废仓模式：草稿保存即锁 source 仓库存（locked+，available−），审核不动，执行才移库到报废仓并解锁。`scrap_type` 选项 `quality_defect/expired/damaged/obsolete/other`；`disposal_mode` 选项 `scrap_out/scrap_transfer_in`
- **已修复历史说明（编号双计数器）**：低代码单据页与内核已统一共享同一 NumberRule 计数器并含幂等迁移；`helpers/serial-repair.mjs` 仍保留作为隔离库快速对齐工具

## 全量测试套件与推荐执行顺序

- 第 1–2 期：`node test-phase1-2.mjs`（16/16，组织权限与系统底座）
- 第 3–4 期：`node test-phase3-4.mjs`（11/11，低代码核心与进阶）
- 第 5 期：`node test-phase5.mjs`（5/5，打印中心）
- 第 6–7 期：`node test-phase6-7.mjs`（12/12，基础数据与条码容器）
- 第 8–9 期：`node test-phase8-9.mjs`（8/8，单据流转引擎与库存中心）
- 第 10 期：`node test-phase10.mjs`（33/33，采购收发与退货；另有 `test-phase10-p1.mjs`）
- 第 11 期：`node test-phase11.mjs`（52/52，销售、其他出入库与报废）
- 第 12 期：`node test-phase12.mjs`（25/25，同仓移库、仓间调拨与盘点）
- 第 13 期：`node test-phase13-pda.mjs`（12/12，PDA 全作业终端）
- **同库顺序执行约束**：因第 9 期 `P9-04` 会触发 Spec §11.3 `C-01` 全局一致性核对（无条码库存将被标为 `needs_check=1`），而第 10–12 期 Web 过账不含条码，单库顺序回归须先运行第 1–9 期再运行第 10–13 期（或重置 `.ui-acceptance/ui-acceptance.db` 后运行）。

## 运行注意

- 测试串行跑（同一数据库）；不同测试文件用不同物料避免库存互相干扰
- 浏览器 headless；调试时截图到 `shots/`
- 每个测试脚本结尾输出 `RESULT: x/y passed` 并以退出码标识成败
