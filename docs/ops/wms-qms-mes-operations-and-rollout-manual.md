# pzd-admin WMS + QMS + MES 试点客户上线与运维手册

适用版本：WMS 一期（第 1–13 期）+ S0–S10 全阶段交付基线  
目标读者：实施工程师、运维工程师、技术支持工程师  
配套预检脚本：[scripts/upgrade-and-preflight.ps1](file:///scripts/upgrade-and-preflight.ps1)

---

## 1. 系统架构与模块清单

### 1.1 运行架构总览

- **后端服务（`Admin.Server` + `Admin.Framework`）**：.NET 10 + ASP.NET Core + SqlSugar ORM + SQLite（可切换 PostgreSQL/SQL Server）；内置 Serilog 异步日志队列、Outbox 异步投递及 `TenantPeriodicJobService` 周期后台作业。
- **Web 管理端（`web/`）**：React 19 + Vite + TypeScript + shadcn/ui + TanStack Query；低代码运行时页面（`/lc/{pageCode}`）与手写复杂页面（条码/库存/MES/QMS/波次/看板）共存。
- **PDA 作业端（`pda/`）**：Capacitor + React 19；与 Web 共享同一套领域命令与门禁校验，所有提交强制携带 `Idempotency-Key`。

### 1.2 核心业务模块矩阵

| 产品域 | 阶段 | 核心能力与子模块 | 关键数据表 | Web / PDA 入口 | 租户可见性 |
|---|---|---|---|---|---|
| **系统底座与治理** | 1–5 / S0 | 租户、机构/岗位/用户/角色、9 动作与独立权限、字段权限、分仓权限、四类日志 + TraceId、编号规则、参数中心、Outbox、任务超时升级、低代码引擎与流转引擎、打印设计/留痕 | `sys_*`、`lc_*`、`print_*` | `/system/*`、`/lc/*`、`/print/*`、`/onboarding` | 全租户启用 |
| **WMS 核心（一期）** | 6–13 | 物料/仓储/往来单位/包装/容器、条码生成/记录/拆合换作废/容器装拆转、库存四维账/流水/锁定/在途/FIFO/盘点冻结/C-01~C-04 核对/正反向追溯、采购收发 P1–P5、销售收发、其他出入库与报废、移库调拨、盘点、专用期初库存单 | `md_*`、`bc_*`、`inv_balance`、`inv_ledger`、`inv_lock`、`inv_in_transit`、`inv_posting`、`inv_freeze`、`inv_fifo_violation`、`inv_check_result`、`wms_pur_*`、`wms_sal_*`、`wms_oth_*`、`wms_scrap_*`、`wms_move_*`、`wms_transfer_*`、`wms_stk_*`、`wms_opening_*` | `/barcode/*`、`/inventory/*`、`/lc/pur_*`、`/lc/sal_*`、`/lc/inv_opening` 等；PDA `/work/purchase`、`/work/sales`、`/work/move`、`/work/other`、`/work/stocktake`、`/work/barcode`、`/work/container` | 全租户启用 |
| **WMS 增强** | S1–S2 | 可开关库存预留（`可用 = 在库 - 锁定 - 预留`）、拣货单、波次拣货、PDA 拣货复核打包、上架策略推荐、最小最大补货规则与任务、ABC 循环盘点、库龄/呆滞/收发存汇总报表 | `inv_reservation`、`wms_pick_list*`、`wms_pick_shortage`、`wms_pack_record`、`wms_wave*`、`wms_putaway_*`、`wms_replenish_*`、`wms_material_abc`、`wms_cycle_count_*` | `/wms/pick-lists`、`/wms/waves`、`/wms/putaway-rules`、`/wms/replenishment`、`/wms/cycle-count`、`/inventory/reports`；PDA `/work/picking`、`/work/putaway-replenish` | 全租户启用（预留按参数 `inv.enable_reservation` 开关） |
| **QMS 质量引擎与闭环** | 12 / S6 / S8 | 不合格品三选一评审、统一检验方案、固定/百分比/GB/T 2828.1 AQL 抽样与严宽转移、IPQC/FQC/OQC 检验、统一质量门禁 `IQualityGate`、质量异常单（NC）、CAPA/8D 与超期升级、供应商质量绩效与质量报表 | `qm_nonconforming_review`、`qm_inspect_plan*`、`qm_aql_switch_state`、`qm_gate_override`、`qm_gate_log`、`qm_stage_inspection*`、`qm_nc`、`qm_capa*`、`qm_supplier_quality` | `/quality/nonconforming`、`/qms/inspect-plans`、`/qms/gate-logs`、`/qms/stage-inspections`、`/qms/nc-capa`、`/qms/supplier-quality`、`/qms/reports` | IQC/OQC/NC/CAPA 全租户可用；IPQC/FQC 随 MES 业务联动 |
| **MES 制造执行（租户可选）** | S3–S5 / S7 / S9 | BOM/工艺路线版本审核与替代料、工作中心与班次、工单与工序展开及齐套检查、生产领/退/补料、倒扣料与 WIP 在制账、派工排程、报工与冲回、PDA 工位作业、生产看板、完工入库、生产谱系追溯与召回一键冻结；S9 可选设备台账/停机/点检保养/安灯升级/简版 OEE | `md_bom_substitute`、`mes_work_center*`、`mes_shift_calendar`、`mes_work_order`、`mes_wo_material`、`mes_wo_operation`、`mes_prod_issue*`、`mes_prod_return*`、`mes_backflush_log`、`mes_wip_*`、`mes_dispatch`、`mes_report`、`mes_completion_receipt`、`mes_genealogy`、`mes_equipment`、`mes_downtime_log`、`mes_maintenance_*`、`mes_andon_call` | `/mes/work-centers`、`/mes/shifts`、`/mes/work-orders`、`/mes/bom-explode`、`/mes/materials`、`/mes/wip`、`/mes/dispatch`、`/mes/reports`、`/mes/board`、`/mes/completions`、`/mes/genealogy`、`/mes/equipment`、`/mes/andon-oee`；PDA `/work/mes`、`/work/andon` | **受 `sys_tenant.enable_mes` 控制（默认 `0` 关闭）**，未开启租户菜单/权限/API/PDA 全面裁剪 |

---

## 2. 存量客户平滑升级步骤（一期 WMS → S0–S10）

> [!IMPORTANT]
> 升级过程由后端启动阶段的 `DatabaseInitializer.Initialize(db)` 与 `DatabaseSeeder.SeedAsync(db)` 自动执行增量列补齐（`DEFAULT` + `NULL` 回填）、建新表、补建索引与种子同步。**禁止**在运行中直接覆盖或热拷贝正在写入的 SQLite 文件。

### 2.1 升级前准备与备份（使用预检脚本）

1. 先运行演练模式确认环境、工具与路径无误：
   ```powershell
   pwsh -NoProfile -File scripts/upgrade-and-preflight.ps1 -DbPath "D:\data\pzd-admin\admin.db" -DryRun
   ```
   *(Windows PowerShell 5.1 环境可使用 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\upgrade-and-preflight.ps1 -DbPath ... -DryRun`)*
2. **停止旧版服务**：停止后端、Web、PDA 进程（验收环境可执行 `pwsh scripts/stop-acceptance.ps1`；生产环境停止对应的 Windows Service 或进程，确认无 `-wal`/`-shm` 活动写锁）。
3. **执行正式备份 + Integrity Check + Release 编译预检**：
   ```powershell
   $env:TMP = "E:\pzd\pzd-admin\.tmp"; $env:TEMP = "E:\pzd\pzd-admin\.tmp"
   pwsh -NoProfile -File scripts/upgrade-and-preflight.ps1 `
     -DbPath "D:\data\pzd-admin\admin.db" `
     -BackupDir "D:\backups\pzd-admin" `
     -CheckIntegrity `
     -ReportPath "D:\backups\pzd-admin\preflight-report.json"
   ```
   确认输出满足：
   - 备份文件 `<db>.<timestamp>.bak` 与 `.sha256` 清单生成，源库与备份 SHA256 一致；
   - `integrityCheck.status` 为 `PASS`（`PRAGMA integrity_check` 返回 `ok`）；
   - Release 编译成功（`Admin.Server.dll` / `Admin.Framework.dll` 就绪）。

### 2.2 部署新包与自动迁移（拷贝运行模式）

1. **禁止从 `bin/Release/net10.0` 直接启动服务**：将 `server/Admin.Server/bin/Release/net10.0/*` 完整拷贝到独立运行目录（如 `D:\runtime\pzd-admin\server\`）后再启动，避免 Windows 内存映射锁定 DLL 引发后续编译/升级 `MSB3027`。
2. 部署前端静态构建产物（`web/dist/`、`pda/dist/`）。
3. 启动新版后端服务，观察启动日志确认以下链路无异常：
   - `DatabaseInitializer.Initialize`：先补齐 `sys_tenant.enable_mes`、`lc_doc_link.is_superseded`/`superseded_by_id`、`print_template.template_type`/`required_fields_json`、`inv_balance.expire_date`/`reserved`、`md_bom.*`、`md_routing.*`、`md_routing_step.*` 等存量表列，再执行 `CodeFirst.InitTables` 建立 S1–S9 新表，回填 `NULL` 默认值，并创建性能索引与唯一索引。
   - `DatabaseSeeder.SeedAsync`：幂等同步动作字典、菜单树、系统绑定页与权限种子。
   - `DocumentSerialNumberNamespaceMigrator.MigrateAsync`：合并历史双计数器编号空间，取最大值不回退。
   - `PageLookupEnhancementMigrator.MigrateAsync` & `IParamDefinitionSynchronizer.SyncAsync`：同步参数定义至 `sys_param_def`。
4. 验证健康检查：`GET /api/v1/health` 返回 HTTP `200`。

### 2.3 升级后遗留未过账单据核对与补过账

存量早期单据可能存在“单据已审核（`doc_status = 2`），但未生成库存过账记录（`inv_posting`）”的历史状态。升级后必须由管理员登录执行巡检：

1. **检测遗留未过账单据**：
   ```powershell
   $headers = @{ Authorization = "Bearer <ADMIN_JWT>" }
   Invoke-RestMethod -Uri "http://127.0.0.1:5100/api/v1/documents/legacy-unposted" -Headers $headers
   ```
   （可追加 `?docType=purchase_receipt` 按单据类型筛选。）
2. **核对清单与执行幂等补过账**：
   - 核对返回的未过账单据明细、仓库与可用量是否满足过账条件；
   - 确认无误后调用补过账接口（写入操作日志「历史未过账单据补过账」）：
     ```powershell
     Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:5100/api/v1/documents/legacy-unposted/remediate" `
       -ContentType "application/json" -Body "{}" -Headers $headers
     ```
   - 再次调用 `GET /api/v1/documents/legacy-unposted` 确认待处理数量清零。

### 2.4 升级后抽检与回滚预案

- **升级后 5 分钟冒烟抽检**：
  1. 纯 WMS 租户登录 Web：确认左侧菜单**不显示** `/mes/*` 目录及工序/工艺路线/BOM 菜单；调用 `/api/v1/mes/work-orders` 返回 `403`；
  2. 查询现存量 `/inventory/balances`：确认存量物料数量与历史一致，`reserved == 0`、`可用 = 在库 - 锁定`；
  3. 手动执行一次库存一致性核对（`/inventory/checks`）确认 `C-01~C-04` 无新增异常；
  4. PDA 登录确认待办列表加载正常。
- **回滚预案（发现阻断性异常时立即回退）**：
  1. 停止新版后端、Web、PDA 进程；
  2. 校验升级前备份文件 SHA256 与 `.sha256` 一致；
  3. 删除新版可能产生的 `-wal` / `-shm` 侧车文件后，用备份 `.bak` 覆盖还原 `admin.db`；
  4. 将运行目录切换回旧版本产物并启动服务，验证 `/api/v1/health` 与核心查询恢复正常。

---

## 3. 试点客户 5 步上线实施清单

### 3.1 对接「新客户初始化向导」（`/onboarding`）

系统内置 5 步初始化向导（服务端接口 `GET /api/v1/onboarding/status`，前端页面 [OnboardingWizardPage.tsx](file:///web/src/features/onboarding/OnboardingWizardPage.tsx)），建议实施工程师按以下 5 步指导试点客户完成建账：

| 步骤 | 向导 Key | 目标与操作要点 | 对应页面 / 导入页编码 | 完成判定标准 |
|---|---|---|---|---|
| **Step 1** | `org` | 确认公司主体、部门树与岗位，创建操作员账号并配置角色、数据权限及**按用户分仓权限**（`sys_user_warehouse`） | `/system/orgs`、`/system/users`、`/system/roles` | 启用组织数 `> 0` 且分仓权限核对完成 |
| **Step 2** | `warehouse` | 先建计量单位（`md_uom`）与全局换算，再导入/建立仓库（普通/线边/委外/报废/待检）与库位档案 | `/lc/md_uom`、`/lc/md_warehouse`、`/lc/md_location` | `md_warehouse > 0` 且 `md_location > 0` |
| **Step 3** | `material` | 建立物料分类与物料主数据（区分 `unit` 单品 / `item` 品号 / `lot` 批号管控类型、有效天数 `ShelfLifeDays`、安全库存、来料检验方式） | `/lc/md_material_category`、`/lc/md_material` | 启用物料数 `> 0`，批号/单品管控策略与实物条码一致 |
| **Step 4** | `partner` | 导入或维护供应商与客户档案（勾选 `IsSupplier` / `IsCustomer` 与联系人） | `/lc/md_partner` | 往来单位数 `> 0` |
| **Step 5** | `opening_stock` | 使用专用「**期初库存单（`inv_opening`）**」录入或 Excel 导入期初库存（支持有效期导入、`partial` 跳过错行、编码反查单位/仓位），审核后记为 `opening_inbound` 入账 | `/lc/inv_opening` | 已审核期初单 `> 0` 或有效库存行 `> 0`；核对 `/inventory/balances` 总量与财务台账一致 |

> [!TIP]
> 物料导入时，单品管控物料若存在期初实物，建议期初建账后在 `/barcode/generate` 或 PDA 补打实物标签并完成库位绑定，确保 `C-01`（条码总量 = 库存 `on_hand`）从上线第一天保持一致。

### 3.2 核心参数渐进开启策略（由简入繁，分阶段灰度）

所有业务参数在「系统管理 → 参数中心（`/system/params`）」按优先级维度覆盖（`Material > Partner > Category > Warehouse > Global`）。**严禁上线首日全量开启强卡控参数**，推荐按以下三阶段渐进开启：

| 阶段 | 参数 / 开关 | 默认值 | 推荐开启节奏与策略 | 说明与影响 |
|---|---|---|---|---|
| **第 1 周（试运行平稳过渡）** | `sys_tenant.enable_mes` | `0`（关闭） | 纯仓客户永久保持 `0`；**MES 试点租户**在测试库演练通过后开启为 `1` | 租户管理页面切换；开启后解锁 `/mes/*` 菜单、BOM/路线版本、工单/领料/报工/完工/谱系及 PDA 工位入口 |
| **第 1 周** | `inv.enable_reservation` | `false` | 初期保持 `false`（直入直出）；仓储与波次拣货稳定后先按**单个试点仓库**开启 `true` | 开启后可用量改为 `在库 - 锁定 - 预留`，销售订单/波次/拣货单审核建立 `inv_reservation` |
| **第 1–2 周** | `doc.forbid_self_audit` | `false` | 单人操作阶段可暂维持 `false`；多岗位上线后在仓库或全局维度开启 `true` | 开启后制单人与审核人不得为同一用户，防止自制自审 |
| **第 2 周** | `qm.gate.iqc_enabled`<br>`qm.gate.ipqc_enabled`<br>`qm.gate.fqc_enabled`<br>`qm.gate.oqc_enabled` | 均为 `true` | **注意**：4 个门禁默认即为 `true`！若试点客户暂未配置某环节检验方案，应先在全局或物料分类维度显式设为 `false`，待对应检验方案（`qm_inspect_plan`）与质检员就绪后再逐一打开 | 未关闭且物料/方案触发必检时，对应入库/下道工序/完工入库/销售发货会被 `IQualityGate` 阻断；支持授权人通过 `qm_gate_override` 特采放行并留痕 |
| **第 2–3 周（MES 上线）** | `mes.backflush.negative_policy` | `block` | 线边仓账实未完全理顺前，可按试点车间/仓库设为 `shortage_to_stocktake`（允许报工倒扣并自动生成 `stk_plan` 盘点差异计划）；账实精准后切回 `block`（缺料直接 422 拦截） | 避免试运行期因线边账面误差阻断整条产线报工，同时保留差异审计与盘点闭环 |
| **常态运营** | `inv.expiry_warn_days`<br>`sales.return_inspect` | `30`<br>`false` | 按行业保质期要求调整临期天数；需退货质检的客户开启 `sales.return_inspect = true` | 控制工作台临期预警窗口与销售退货质量门禁 |

### 3.3 `sys_tenant.enable_mes` 租户灰度开启检查清单

为试点租户开启 MES 前，逐项核对：
1. 确认 `sys_tenant` 目标租户记录 `enable_mes` 更新为 `1`（Web「租户管理」或平台超管接口）；
2. 确认该租户管理员重新登录（触发 `/api/v1/auth/me` 重新拉取菜单与权限码），确认可见 `/mes/*` 菜单，且已在「角色管理」分配 `mes:*` 权限；
3. 按物料维护启用并已审核（`doc_status = 2`）的 BOM（`md_bom`）与工艺路线（`md_routing` + 工作中心 `mes_work_center`）；
4. 确认线边仓（`md_warehouse.Type` 为线边仓）及物料 `IsBackflush` 属性已配置；
5. 对同一集群下的其他**纯 WMS 租户**抽查确认：其 `enable_mes` 仍为 `0`，菜单与单据流无任何变化。

---

## 4. PDA 作业运维规范与常见故障排查

### 4.1 PDA 扫码、补打标签与弱网离线保护规范

1. **一物一码（`unit`）与条码强制校验**：
   - `unit` 单品物料禁止无码入账，PDA 收货页面可手填数量现场自动生成单品码并直接触发标签补打；
   - `lot` 批号物料部分出库时系统自动拆出新批号码随货出库、原码保留剩余数量；
   - 在库/暂收条码禁止直接作废（只能出库、报废或使用「换码」继承属性）。
2. **标签补打规范（`print_request` 留痕）**：
   - 标签破损但号码仍可辨识时使用「补打」（`/api/v1/pda/barcodes/{code}/reprint`），系统生成 `print_request` 审计记录，**不修改**条码流转状态、质量状态与库存；
   - 模板必填字段缺失时打印会被整张拦截，**严禁手写贴纸替代系统条码**，否则将导致 `C-01` 一致性核对报错。
3. **弱网与离线保护机制（`pdaSubmitGuard.ts`）**：
   - PDA 离线（`navigator.onLine === false`）时禁止提交作业，避免产生本地假成功；
   - 每次提交由客户端生成唯一 UUID `Idempotency-Key`；若发生网络超时或无 HTTP 响应，PDA 自动进入 `pending_confirm`（待确认）锁定态并持久化至 `localStorage`（`pzd-pda-pending-submit`），**绝不自动重发**；
   - 现场人员恢复信号后只能点击「查询结果」（调用 `GET /api/v1/pda/requests/{key}`）：若后端已成功过账则返回原结果并解除锁定；若确认未入库再手动重新提交，彻底杜绝重复过账。

### 4.2 后台定时任务与日常巡检项

系统通过 `TenantPeriodicJobService` 运行以下内置周期作业（配置节点 `PeriodicJobs`，默认 `Enabled = true`）：

| 作业类 | 默认周期（可配项） | 核心职责 | 运维关注点 |
|---|---|---|---|
| `OutboxDispatchJob` | `OutboxPollSeconds`（默认 5 秒） | 按租户投递 `sys_outbox`（自动推单、任务超时/升级通知）；失败指数退避最多 5 次 | 关注「后台消息 `/system/outbox`」是否存在 `Failed` 状态消息，排查后可手动重试 |
| `TaskTimeoutScanJob` | `TaskScanSeconds`（默认 60 秒） | 扫描超时 `sys_task` 并按 `sys_task_escalation` 逐级升级与提醒 | 检查任务处理组与升级规则配置是否完整 |
| `TransitionScheduleScanJob` | `TaskScanSeconds`（默认 60 秒） | 扫描低代码定时流转规则（`dateField + afterDays <= today`）并入队 Outbox | 排查定时自动生成单据是否按期触发 |
| `InventoryConsistencyCheckJob` | 固定 24 小时 | 遍历活跃租户执行库存四层一致性核对（`C-01`~`C-04`）写入 `inv_check_result` | 每日检查 `/inventory/checks` 是否有 `needs_check` 待核行 |
| `LogQueueHostedService` | 异步通道批量刷盘 | 将登录/操作/异常/变更日志写入数据库 | 关注运行日志是否有 SQLite 写入锁超时告警 |

### 4.3 Windows 环境与常见故障排查（Troubleshooting）

| 故障现象 | 根因定位 | 标准处置方案 |
|---|---|---|
| 构建/发布或重启更新报 `MSB3027` / `The file is locked by Admin.Server.exe` | Windows 对运行中进程加载的 DLL 持有内存映射锁，直接从 `bin/Release/net10.0` 启动导致构建目录被锁 | 严格采用**拷贝运行模式**：将 Release 产物拷贝到独立目录（如 `.run/acceptance/server/` 或生产部署目录）再启动；先停止服务再更新或执行构建 |
| 构建/前端 Vite/esbuild 报 `Access is denied` | Windows 安全软件实时扫描系统 `%TEMP%` 锁定临时可执行文件 | 将构建与服务运行终端的 `$env:TMP` 与 `$env:TEMP` 重定向至仓库或运行目录内白名单路径（如 `E:\pzd\pzd-admin\.tmp`） |
| `vite dev server` 无法通过 `127.0.0.1` 访问 | Vite 默认仅绑定 `localhost` (`::1` IPv6) | 验收/内网调试启动增加 `--host 127.0.0.1`（参见 [scripts/start-acceptance.ps1](file:///scripts/start-acceptance.ps1)） |
| 升级后出库/领料提示「可用不足」但 `inv_balance.OnHand` 足够 | 1) 检查该维度是否被 `inv_lock` 锁定或被 `inv_reservation` 预留占用；2) 检查是否因 `C-01~C-04` 一致性异常被标为 `needs_check = 1`（待核行可用量强制按 0 计算） | 到 `/inventory/balances` 下钻锁定与预留明细，或到 `/inventory/checks` 查看差异清单并通过盘点调整消除 `needs_check` |
| 升级后某租户报 `403 当前租户未开启 MES 生产制造功能` | 该租户 `sys_tenant.enable_mes` 为 `0`（纯 WMS 模式默认行为） | 若为纯 WMS 租户属正常权限边界裁剪；若为 MES 试点租户，由平台超管开启 `enable_mes = 1` 并让用户重新登录刷新 `/auth/me` |
| PDA 提交后卡在「待确认」横幅无法继续扫码 | 上一笔提交发生网络超时，触发防重复保护锁 | 恢复网络后在横幅点击「查询提交结果」确认后端执行状态；切勿直接清理浏览器缓存绕过，确认后端未落地后再手动重提 |
| 出库/报工/完工入库被质量门禁 `IQualityGate` 拦截 | 对应物料启用了 `qm.gate.*` 且关联的 IQC/IPQC/FQC/OQC 检验单未完成或判定不合格 | 按正常流程完成对应阶段检验单（`/qms/stage-inspections`），或由具备授权权限的主管执行门禁特采放行并记录 `qm_gate_override` |
