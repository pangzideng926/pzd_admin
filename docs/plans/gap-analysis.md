# pzd-admin Spec 差距分析与总体执行计划

- **基准仓库与分支**：`E:/pzd/pzd-admin`（分支 `main`，commit `82ff64e`）
- **唯一设计依据**：[2026-11-30-admin-design.md](file:///e:/pzd/pzd-admin/docs/specs/2026-11-30-admin-design.md)（commit `82ff64e`，第 1～17 节）
- **共享测试夹具**：[lowcode-jsonlogic-cases.json](file:///e:/pzd/pzd-admin/docs/test-fixtures/lowcode-jsonlogic-cases.json)、[lowcode-validate-cases.json](file:///e:/pzd/pzd-admin/docs/test-fixtures/lowcode-validate-cases.json)
- **前置门禁状态**：本文件仅完成现状核对、基线测试确认与执行计划编写；**已提交的既有冲突决策项待用户确认后再启动 WP1**。

---

## 一、基线测试与构建核对（commit `82ff64e`）

在独立 Medium-integrity worktree 中执行完整基线检查（未修改任何代码），全部通过、零失败：

| 检查项 | 执行目录 | 命令 | 结果 | 耗时与备注 |
|---|---|---|---|---|
| Git HEAD | 仓库根目录 | `git rev-parse --short HEAD` | `82ff64e` | 工作区无代码改动 |
| 后端编译 | `server/` | `dotnet build Admin.slnx` | **通过（0 错误）** | 12 条既有 `System.Security.Cryptography.Pkcs` 8.0.1 NuGet 审计警告（NU1902/NU1903）；耗时 `2.66s` |
| 后端测试 | `server/` | `dotnet test Admin.slnx --no-build --verbosity minimal` | **通过（118/118，失败 0，跳过 0）** | 耗时 `20s` |
| 前端依赖 | `web/` | `npm ci` | **通过（422 packages）** | 与 `package-lock.json` 一致；耗时 `7.81s` |
| 前端 Lint | `web/` | `npm run lint` | **通过（0 错误，0 警告）** | 耗时 `9.97s` |
| 前端单测 | `web/` | `npx vitest run --maxWorkers=2` | **通过（25 个文件，142/142 用例，失败 0，跳过 0）** | Vitest 耗时 `30.29s` |
| 前端构建 | `web/` | `npm run build`（`tsc -b && vite build`） | **通过（2987 modules）** | Vite 耗时 `6.65s` |

> 结论：**当前基线全部健康，无需额外的预修复提交。**

---

## 二、逐节 Spec 对照差距表（第 4 ～ 15 节）

### 2.1 后端横切机制与组织权限、日志（Spec 4.x、5、6）

| 章节 | 模块 / 主题 | 状态 | 对应 WP | 现有代码证据与具体缺口 |
|---|---|---|---|---|
| **4.1** | 实体基类与软删除 / 审计 AOP | **已实现** | — | 证据：`server/Admin.Framework/Persistence/Entities.cs`、`SqlSugarSetup.cs`、`SqlSugarExtensions.cs`（`PlatformEntityBase` / `EntityBase`、`IOrgScoped`、`ISoftDelete` 与 AOP 自动填充及软删除扩展）。 |
| **4.2** | 认证与双 Token / 终端隔离 | **已实现** | — | 证据：`server/Admin.Server/Features/System/Auth/AuthService.cs`、`Entities/SysRefreshToken.cs`、`ServerTokenValidator.cs`、`AuthClients.cs`、`Features/System/Config/SysConfigService.cs`（支持 Refresh 轮换、复用检测全吊销、`client` 声明、按终端吊销、`auth.singleSession.{client}` 单终端会话、5 次失败锁定 15 分钟）。 |
| **4.3** | 接口权限与 9 动作授权矩阵 | **部分实现** | **WP1** | 已有：`PermissionAttribute.cs`、`PermissionAuthorizationFilter.cs`、`ServerPermissionProvider.cs`（缓存及失效、超管/租户管理员放行、403）。<br>缺口：缺 `sys_action` 9 动作字典（`select/create/update/delete/import/export/audit/unaudit/other`）；系统控制器与种子菜单仍用旧动作 `view/add/edit`、`resetPwd`、`menu`、`clean`、`publish`（如 `UsersController.cs`、`DatabaseSeeder.cs`）；低代码页面仍用 `view/add/edit/print/confirm`；缺独立权限 `standalone` 与角色管理“菜单 × 9 动作 + 独立权限列”矩阵（现 `web/src/features/system/roles/index.tsx` 为树形勾选）；缺存量菜单按钮及角色授权幂等迁移。 |
| **4.4** | 多租户隔离 | **已实现** | — | 证据：`server/Admin.Framework/Tenancy/TenantResolutionMiddleware.cs`、`TenantContext.cs`、`SqlSugarSetup.cs`、`Features/System/Tenants/TenantService.cs`（全局 `TenantId` 过滤与自动赋值、平台表放行、超管切换租户、租户禁用/过期校验）。 |
| **4.5** | 数据权限（5 范围） | **已实现** | — | 证据：`server/Admin.Framework/DataScope/DataScopeMiddleware.cs`、`EffectiveDataScope.cs`、`Features/System/Roles/ServerDataScopeProvider.cs`（`All`/`OrgAndChildren`/`Org`/`Self`/`Custom` 及多角色并集、缓存同权限失效）。 |
| **4.6** | 统一返回、异常与 API 版本 | **部分实现** | **WP2 / WP3** | 已有：`Admin.Framework/Web/ApiResult.cs`、`BizException.cs`、`GlobalExceptionMiddleware.cs`、`ValidationErrorFormatter.cs`，接口均为 `/api/v1/...`。<br>缺口：错误响应体缺少 `traceId`；运行时业务规则违例尚未按 `400`（带 `data.errors`）与 `422`（仅 `message`）区分。 |
| **4.7** | Outbox 事务发件箱与后台投递 | **未实现** | **WP2** | 缺 `sys_outbox` 实体与表、同事务写入封装、指数退避（最多 5 次）投递 `BackgroundService`、及“系统管理 → 后台消息”失败查看与手动重试页面。 |
| **4.8** | 全链路 TraceId | **部分实现** | **WP2** | 已有：`GlobalExceptionMiddleware.cs`（L69）与 `SysLogEntities.cs`（`SysExLog.TraceId`）记录 `Activity.Current?.Id ?? context.TraceIdentifier`。<br>缺口：无入口中间件统一生成并沿用 W3C `traceparent`；响应头缺 `X-Trace-Id`；错误响应体缺 `traceId`；`sys_log_op`、`sys_log_diff`、Serilog 运行日志、Outbox 及后续过账记录均未携带 TraceId 串联。 |
| **4.9** | 文件中心与附件控件 | **未实现** | **WP2** | 缺 `IFileStorage` 抽象与本地按 `tenant/{tid}/yyyy/MM/` 存储、`sys_file` / `sys_file_bind` 表、20 MB 与白名单校验、按绑定业务记录 `select` 鉴权下载、以及低代码 `attachment` 控件。 |
| **4.10** | 参数中心 | **未实现** | **WP2** | 缺 `sys_param_def` / `sys_param_value` 表、代码注册机制、`IParamResolver.Get<T>(key, context)` 细维度回退（含物料分类树向上查找）、命令内参数快照、操作日志、以及按模块分组的参数维护页面。（注：现有 `SysConfig` 仅作全局认证 KV，不能替代多维度参数中心。） |
| **4.11** | 后台周期作业 | **未实现** | **WP2** | 当前 `LogsHostedService` / `DatabaseLogWriter.cs` 仅为队列消费后台服务；缺基于 `BackgroundService` + `PeriodicTimer` 的按租户隔离周期作业底座（承载 Outbox 投递、任务升级、定时流转、幂等清理、库存核对）及运行日志记录。 |
| **5** | 组织与权限数据模型 / 任务中心 / 编号规则入口 | **部分实现** | **WP1 / WP2** | 已有：`sys_tenant`、`sys_org`（含 `TreePath` 移动与删除保护）、`sys_post`、`sys_user`、`sys_user_role`、`sys_user_post`、`sys_role`、`sys_role_org`、`sys_menu`、`sys_role_menu`、`sys_tenant_menu`、`sys_field_perm`、`sys_dict_type`/`sys_dict_data`、`sys_refresh_token`；前端 `/auth/me` 按 `Client` 过滤动态路由及 `<Auth>`/`useAuth()`（`AuthService.cs`、`MenuService.cs`、`web/src/shared/auth/permissions.ts`）。<br>缺口：`sys_action`（WP1）；`sys_serial_rule` + `sys_serial_counter`（WP2 统一替代 `lc_serial_seq`）；`sys_task` / `sys_task_group` / `sys_task_group_member` / `sys_task_escalation` / `sys_task_log` 全套任务指派/认领/提报确认/超时提醒与逐级升级、及顶部栏“我的任务”数量轮询（WP2）；另存在命名差异见第三节。 |
| **6** | 日志管理（4 类日志 + 运行日志） | **已实现** | — *(WP2 补 TraceId)* | 证据：`SysLogEntities.cs`、`OpLogActionFilter.cs`、`GlobalExceptionMiddleware.cs`、`DatabaseLogWriter.cs`、`BackgroundLogQueue.cs`、`LogSanitizer.cs`、`SerilogSetup.cs`、`LogsService.cs`、`LogsController.cs`、`web/src/features/system/logs/`（4 类日志采集、脱敏 4KB 截断、异步队列、查询/详情/导出、平台超管二次确认清理、按天滚动 Serilog）。*(仅差 4.8 全链路 TraceId 贯穿，归入 WP2。)* |

---

### 2.2 低代码通用页面与单据流转引擎（Spec 7.1 ～ 7.18）

| 章节 | 模块 / 主题 | 状态 | 对应 WP | 现有代码证据与具体缺口 |
|---|---|---|---|---|
| **7.1** | 存储方式与元数据表 | **部分实现** | **WP3 / WP5** | 已有：`LcPage`、`LcPageVersion`、`LcTable`、`LcColumn`、`LcDatasource`、`LcUserScheme`、`LcUserColumns`（`server/Admin.Server/Features/LowCode/Entities/`），另已实现 Spec 外增量表 `LcChangeLog`、`LcImportMapping`、`LcImportLog`。<br>缺口：未实现 `storage = 'system'` 绑定系统表框架（`ISystemPageSource` 注册表、`ISystemPageWriter` 委托、系统表 `ext_` 扩展列保存）；未建表 `lc_transition`、`lc_doc_link`、`lc_push_log`（**WP5**）与 `lc_command_request`、`lc_hold`、`lc_revoke_log`、`lc_opinion`（**WP3**）。 |
| **7.2** | `PageConfig` 模型与系统列、`validateConfig` | **部分实现** | **WP3** | 已有：`PageConfigModels.cs`、`PageConfigValidator.cs`、`web/src/shared/lowcode/pageConfigTypes.ts`、`validateConfig.ts`，及 `docs/test-fixtures/lowcode-validate-cases.json`。<br>缺口：`PageConfig` 缺 `basic.category` / `storage` / `systemSource` / `autoAudit` / `progress`、`statusFields`、统一的 `actions: PageAction[]`、`Field.form.readonly` / `Field.slot` / `attachment` 控件、`DetailTable.kind` / `blankRow`；系统列现为 `row_version`（非 `version`），`doc_status` 缺 `3 已关闭` 与 `closed_by/at`，缺单头和明细 `progress`；共享 `validateConfig` 测试集需同步扩展。 |
| **7.3** | 配置面板 | **部分实现** | **WP3 / WP5** | 已有：8 页签配置面板（`web/src/features/lowcode/config/` 下的 `index.tsx`、`FieldEditor.tsx`、`ActionsTab.tsx`、`PrintsTab.tsx`、`RulesTab.tsx`、`FieldPermMatrixSection.tsx`、`PreviewTab.tsx`、`PublishDialog.tsx`、`SortableList.tsx`）。<br>缺口：缺“绑定系统表”选择、`systemSource` 字段/操作限制提示与扩展列控制；“操作”页签需改造成统一 `PageAction[]`（支持作用域/处理器/三道条件/独立权限/排序）；缺“流转”只读页签（WP5）及新增规则/状态字段/记录表编辑 UI。 |
| **7.4** | 数据源（5 类及 SQL 安全限制） | **已实现** | — *(WP3 补 `fill` 回填校验)* | 证据：`LowCodeOptionsService.cs`、`SqlDatasourceExecutor.cs`、`SqlDatasourceService.cs`、`SqlDatasourceValidator.cs`、`LowCodeDatasourcesController.cs`、`web/src/features/lowcode/datasources/index.tsx`（5 类数据源、超管限制、`SELECT/WITH` 与 `@tenant_id` 强制、参数白名单、只读事务+5s 超时+独立只读连接、日志）。 |
| **7.5** | JSON Logic 规则引擎 | **部分实现** | **WP3** | 已有：`LowCodeRuleEngine.cs`、`web/src/shared/lowcode/rules.ts`、`docs/test-fixtures/lowcode-jsonlogic-cases.json`、`JsonLogicEditor.tsx`（`compute`/`validate`、`round`/`sum`/`count`/`today`、依赖拓扑防环、精度取整）。<br>缺口：缺 `type = 'requireLinked'`（必须存在关联单）；缺 `level = 'warn'` 提示级确认流（`acknowledgedWarnings` + 操作日志）；缺 `Rule.field` 精确定位与 `stages`（`save`/`confirm`/`audit`/`unaudit`/`delete`/`action`）；缺规则上下文变量 `ref.{field}.*` 与 `param.{key}`。 |
| **7.6** | 页面发布与 DDL 同步 | **部分实现** | **WP3** | 已有：`PagePublishService.cs`、`DdlDiffCalculator.cs`、`SqliteLowCodeDdlExecutor.cs`、`GenericLowCodeDdlExecutor.cs`、`LowCodeRuntimeValidator.cs`（版本快照、有损变更二次确认、SQLite 建新表重命名迁移、列停用、菜单权限同步）。<br>缺口：未生成 9 动作权限码与 `standalone` 独立权限码；未实现绑定系统表（`storage = 'system'`）校验声明范围并仅对 `ext_` 扩展列执行 DDL。 |
| **7.7** | 统一操作模型 `PageAction` 与内置流程操作 | **部分实现** | **WP3** *(convert 见 WP5)* | 已有：`BuiltinActionsConfig`（含 `import`）+ `CustomActionConfig`、`LowCodeRuntimeService.cs` 含 `0↔1↔2` 状态流转与自定义操作、`RuntimeActionMenus.tsx`。<br>缺口：需将 `builtin + custom` 迁移升级为统一 `PageAction[]`；支持 `standalone` 独立权限、三道判断 `enabledWhen`/`disabledReason`、批量执行逐单独立事务返回 `{ succeeded, failed }`、`openPage` 联动预填并写关联、`convert`（WP5 接入）；内置状态操作补齐 **驳回**（必填写入 `lc_opinion`）、**关闭**、**重新打开**、**撤销明细**（写入 `lc_revoke_log`）、**挂起/解除挂起**（写入 `lc_hold`）。 |
| **7.8** | 后端扩展点 `IPageHandler` / `IPageAction` | **部分实现** | **WP3** | 已有：`Extensibility/IPageHandler.cs`、`IPageAction.cs`、`PageExtensibilityRegistry.cs`、`BuiltinPageExtensions.cs`、`LowCodeExtensibilityController.cs`。<br>缺口：当前方法签名为 `PageSaveContext`/`BeforeSaveAsync` throw 异常模式；与 Spec 7.8 规定的统一 `PageContext`（含 `IUnitOfWork`、`params`、修改前后值）、`Task<Error?>` 返回、`BeforeStatusAsync`/`AfterStatusAsync` 及管线第 8/11 步严格钩子位存在差异，需在 WP3 对齐（保留已有演示扩展迁移兼容）。 |
| **7.9** | 运行时通用页面（列表与详情） | **部分实现** | **WP3** *(trace/pull 见 WP5)* | 已有：`web/src/features/lowcode/runtime/`（`index.tsx`、`RuntimeDetailView.tsx`、`DetailTableEditor.tsx`、`QuerySchemeBar.tsx`、`QuickFilterBuilder.tsx`、`ColumnSettingsPopover.tsx`、`ExpandedDetailTabs.tsx`、`ImportWizardDialog.tsx`、`ImportLogsDrawer.tsx`、`RecordChangeLogDrawer.tsx`），已支持方案、汇总、列偏好、Excel 导入导出、字段异动。<br>缺口：缺页面切换回流或窗口重新聚焦自动刷新元数据；缺默认空行 `blankRow`（新增或无明细编辑时默认 1 空行且全空行不提交/不触发放弃确认）；缺保存错误按 `head.*` / `details.{code}[i].*` 精确高亮到输入框/单元格；缺顶部与明细“上查下查 / 选单 / 驳回关闭撤销挂起”等交互入口。 |
| **7.10** | 运行时接口、筛选与错误契约 | **部分实现** | **WP3 / WP5** | 已有：`LowCodeRuntimeController.cs`、`LowCodeExportPrintController.cs`、`LowCodeImportController.cs`、`LowCodeChangeLogController.cs`，已实现可过滤/排序白名单、LIKE 转义、日期上下界补齐。<br>缺口：缺写入类接口 `Idempotency-Key`（24h 幂等与 `duplicated`）；缺 `POST /api/v1/lc/{code}/{id}/actions/{action}` 单张统一操作入口与逐单结果格式；缺 `{明细编码}.{字段}` `EXISTS` 跨明细过滤；缺 `trace` 与 `pull-candidates`（WP5）；错误键仍为 `{field}`/`details.{detail}.{row}.{field}` 且 400/422/409 分层未完全对齐 `head.*` / `details.{code}[i].*` 契约。 |
| **7.11** | 两种只读与字段权限 | **部分实现** | **WP3** | 已有：`FieldPermService.cs`、`ServerFieldPermissionProvider.cs`、`FieldPermDrawer.tsx`、`LowCodeRuntimeValidator.cs`（已支持权限 `Hidden`/`ReadOnly`/`Editable`、列表/导出/打印/变更日志剔除、及 `form.readonlyWhen` 照常保存）。<br>缺口：缺 `Field.form.readonly` 静态配置支持及回填字段在后端保存时按数据源重新取值校验；路径前缀与 Spec 存在 `header.*` vs `head.*` 冲突（见第三节）。 |
| **7.12** | 单据流转引擎（拉单 / 下推 / 推单 / 回写） | **未实现** | **WP5** | 全节未实现：缺 `lc_transition`、`lc_doc_link`、`lc_push_log`、配置页面“系统管理 → 单据流转”及“流转”页签、正负剩余数量公式、多上限 `limits`、`pool`、待审核计入与并发锁定、`overLimit`（`forbid`/`allowPercent`/`split`/带原因放行 `overrideWithReason`）、多来源顺序分摊、`sourceRequired`（无源 `no_source` + 独立审核权限 `audit_no_source`）、`maxTimes`/`supersede`、沿 `via` 链路回写与冲回、防重复累计与槽唯一写入方、行/头 `progress` 与自动关闭、上游保护、上查下查、`autoPush` 经 Outbox（含 5 层环路拦截与 `draftWithTask`）、`schedule` 后台扫描。 |
| **7.13** | 统一 13 步命令管线 | **未实现** *(仅散落逻辑)* | **WP3** | 当前写入逻辑分散于 `LowCodeRuntimeService.cs` 各个方法中。<br>缺口：未提炼 13 步固定顺序通用管线；缺 `lc_command_request` 与 `Idempotency-Key` / `duplicated` / 业务去重键；缺按对象升序加锁与 SQLite `BEGIN IMMEDIATE`（`Admin.Framework/Persistence`）；缺命令内参数快照；缺反向操作强制只追加记录与系统表/自动表统一经过第 8～12 步。 |
| **7.14** | 库存过账边界原则 | **已实现** *(按现状约束)* | **WP3 / WP8** | 当前自动建表低代码页面均不涉及库存写操作，已符合边界原则；待 WP3/WP8 接入系统表与 `IInventoryPostingKernel` 时持续通过声明与管线约束。 |
| **7.15** | 统一编号规则细节 | **部分实现** | **WP2** | 已有：`LcSerialSeq.cs`、`LowCodeSerialGenerator.cs`（事务内按租户/页面/字段/周期递增，回滚不占号）。<br>缺口：当前仅限低代码专用 `lc_serial_seq`，尚未迁移至 `sys_serial_rule` / `sys_serial_counter`（需幂等迁移）；缺条码/批号/业务单据共用入口、生成后最多 5 次查重避让、用满时严格 422 拒绝（写明规则名，不截断不置空）。 |
| **7.16** | 自定义业务状态 `StatusField` | **未实现** | **WP3** | 缺 `StatusField` 配置与发布存储列生成、`actions` 引用状态迁移及 `when` 条件自动切换、带色列表标签筛选、每次切换记操作日志及非终态恢复保留历史。 |
| **7.17** | 挂起与解除挂起 `lc_hold` | **未实现** | **WP3** | 缺 `lc_hold` 表、同时仅允许一条有效挂起约束、`PageAction.blockedWhenHeld` 检查、命令管线第 2 步拦截、与 `builtin.hold`/`builtin.release`（或规则/插件触发）。 |
| **7.18** | 执行记录表 `kind = 'record'` | **未实现** | **WP3** | 缺明细表 `kind = 'record'` 模型与前端只读禁编辑删除、操作/PDA 仅追加（更正写反向记录）、以及记录表数值按配置唯一汇总至数量槽。 |

---

### 2.3 打印与业务域（Spec 8 ～ 14）

| 章节 | 模块 / 主题 | 状态 | 对应 WP | 现有代码证据与具体缺口 |
|---|---|---|---|---|
| **8.1 / 8.2** | 打印模板模型、设计与预览 | **已实现** *(列名待对齐)* | **WP4** | 证据：`PrintTemplate.cs`、`PrintService.cs`、`PrintController.cs`、`web/src/features/print/`（`PrintDesigner.tsx`、`PrintPreviewModal.tsx`、`templates/index.tsx`、`printDataBuilder.ts`、`hiprintLoader.ts`）。*(另 `print_template.low_code_form_id` 与 Spec `LowCodePageId` 命名差异见第三节。)* |
| **8.3 / 8.4** | 标签模板类型、必填检查与打印请求留痕 | **部分实现** | **WP4** | 已有：`printService.preview/print` 批量打印、低代码套打数据组装与模板绑定选择、`hiprint` 分页。<br>缺口：缺单据/条码标签模板类型区分（单品码/批号码/容器码/品号标签固定模板纸张不可改）；缺必填字段取值缺失阻断渲染（不打印半张标签）；缺 `print_request` 表（`RequestId` 幂等、补打 `IsReprint` 不改条码状态、汇总打印次数与末次打印时间）及打印记录查询页面。 |
| **9.1 ～ 9.8** | 基础数据（物料 / 仓储 / 往来单位 / 包装容器 / 生产 / 质量 / 首批参数） | **未实现** | **WP6** | 全节未实现：`md_*` 与 `qm_*` 全部系统表（含物料 3 管控类型及 5 明细页签、`md_warehouse`/`md_location` 场景默认仓位解析、单位换算、`md_partner`、`md_package_spec`/`md_container_type`、`md_operation`/`md_routing`/`md_bom` 防环、质量不良与检验项目、8 个首批参数、通过 WP3 绑定系统表的低代码页面 + 整批校验导入）。 |
| **10.1 ～ 10.6** | 条码中心与容器管理 | **未实现** | **WP7** | 全节未实现：`bc_barcode`/`bc_barcode_log`/`bc_barcode_relation`/`bc_generate_batch`/`bc_container`/`bc_container_log`、手写生成与记录页、补打/在库禁直接作废/拆分/合并/换码/拆零出库服务、容器嵌套（≤3 层无环）与校验、`/api/v1/barcodes/*` / `/containers/*` / `/scan/{value}`。 |
| **11.1 ～ 11.10** | 库存中心（直入直出） | **未实现** | **WP8** | 全节未实现：`inv_balance`/`inv_ledger`/`inv_ledger_barcode`/`inv_lock`/`inv_posting`/`inv_freeze`/`inv_fifo_violation`/`inv_check_result`、变动类型字典、`IInventoryPostingKernel`（7 类指令+幂等+负库存拒绝+冲销）、`IStockExecution` 通用入库/出库/移库、FIFO 4 级推荐与越序授权、盘点冻结、C-01～C-04 核对作业、以及 6 个手写库存查询/追溯页。 |
| **12.1** | 通用单据内核 | **未实现** | **WP9** | 全节未实现：`Document` 聚合、`DocTypeDefinition` 声明驱动、`GateBinding` 门禁、`IDocumentCommands`、作为 `ISystemPageSource` 接入低代码及“声明之外禁止按单据类型分支”架构测试。 |
| **12.2** | 采购收发业务流（P1～P5） | **未实现** | **WP10** | 全节未实现：采购订单、送货单、暂收单、简化来料检验单、采购入库单、暂收入库单、采购退货单（调用通用出库）及 P1～P5 路径与并发锁/回写规则。 |
| **12.3 ～ 12.7** | 销售收发 / 其他出入库与报废 / 调拨移库 / 盘点 / 状态进度 | **未实现** | **WP11** | 全节未实现：可拆分为 4 个独立子包并行实施（销售收发、其他出入库与报废、移库调拨含在途、盘点含冻结/差异/调整）。 |
| **13** | PDA 移动端扫码作业与弱网幂等 | **未实现** | **WP12** | 全节未实现：`/api/v1/pda/*` 薄层、弱网幂等键与超时仅查状态、以及各流程 PDA 作业（实施前需先提交技术栈取舍方案由用户决策）。 |
| **14** | 前端基础结构、通用组件与界面约定 | **部分实现** | **WP1～WP11** | 已有：`AdminLayout.tsx`（可折叠侧边栏、多页签、右键/关闭、面包屑、亮暗主题）、`DataTable.tsx`、`TreeView`、`ConfirmDialog.tsx`、`web/src/shared/` 纯逻辑目录（与 UI 隔离）、`http.ts` / `client.ts`（401 刷新重试、403/sonner 拦截）、TanStack Query + Zustand、`gen:api` 脚本。<br>缺口：AppShell 顶部缺 `cmdk` 命令搜索、连接状态、版本号、全屏、我的任务数（WP2）；`DataTable` 尚未接 `@tanstack/react-virtual`（WP3）；低代码表单暂以受控状态 + `validateConfig`/JSON Logic 校验实现，未引入 `react-hook-form` + `zod`（见第三节）；缺独立的 `EditableGrid`/`DateRangePicker`/`Lookup` 通用封装与各手写业务页面（WP2/WP4/WP5/WP7/WP8）。 |
| **15** | 共享测试夹具与测试基础设施 | **部分实现** | **全 WP** | 已有：`Admin.Tests/Infrastructure/TestWebAppFactory.cs`（内存 SQLite）、`docs/test-fixtures/lowcode-jsonlogic-cases.json`、`lowcode-validate-cases.json`、`Unit/` 与 `Integration/` 共 118 个后端测试、Vitest 共 25 文件 142 个测试。<br>缺口：并发验证所需的 **SQLite 文件库 + `BEGIN IMMEDIATE` 测试基建**（WP2/WP3/WP5/WP8/WP10）；架构约束测试（WP9）；共享夹具针对新字段、新规则和错误契约的同步扩充。 |

---

## 三、现存实现与 Spec 冲突及待确认事项

在开始 WP1 前，以下 **6 项现存实现与 Spec `82ff64e` 的差异/决策点** 请您确认：

1. **字段权限路径前缀：`header.*`（现有） vs `head.*`（Spec 5 & 7.10）**
   - **现状**：`FieldPermService.cs`、`IFieldPermissionProvider.cs`、`LowCodeRuntimeValidator.cs`、`web/src/features/lowcode/runtime/runtimeUtils.ts` 等当前均存储和判定 `header.{field}`（数据库 `sys_field_perm.field_path` 亦存此值）。
   - **Spec**：第 5 节写 `head.amount`，第 7.10 节错误键亦规定为 `head.{字段}`。
   - **建议**：在 **WP3** 连同错误契约统一迁移为 `head.*`（并写幂等 SQL 迁移将已有 `sys_field_perm.field_path` 的 `header.` 前缀替换为 `head.`，过渡期读取同时兼容识别旧前缀）。请确认是否按此统一为 `head.*`？

2. **低代码物理表乐观锁列名：`row_version`（现有） vs `version`（Spec 7.2）**
   - **现状**：`DdlDiffCalculator.cs`、`SqliteLowCodeDdlExecutor.cs`、`LowCodeRuntimeService.cs` 当前在物理表中生成的系统列名为 `row_version`（JSON DTO 返回 `rowVersion`）。
   - **Spec**：第 7.2 节规定系统列为 `version`。
   - **建议**：方案 A（推荐）：在 **WP3** 提供幂等 DDL 迁移脚本将既有 `lc_*` 表的 `row_version` 重命名为 `version`（SQLite 3.25+ 支持 `ALTER TABLE ... RENAME COLUMN row_version TO version`，并在新发布与命令管线中全面使用 `version` / DTO 兼容）；方案 B：物理列保持 `row_version` 并同步修订 Spec。请确认采用方案 A 还是方案 B？

3. **部分已存在外键列名：`low_code_form_id` vs Spec `LowCodePageId`**
   - **现状**：`SysMenu.LowCodeFormId`（列名 `low_code_form_id`）和 `PrintTemplate.LowCodeFormId`（列名 `low_code_form_id`）已存在于实体、数据库和前端 DTO 中。
   - **Spec**：第 5 节和第 8.1 节分别写 `LowCodePageId`。
   - **建议**：鉴于无功能差异且重命名会破坏既有 `admin.dev.db` / API JSON 契约，建议保持底层列 `low_code_form_id` 与现有 JSON 字段名不变，在代码中保留明确注释或等价同步到 Spec；若必须改表名，需额外编排 SQLite 列重命名迁移。请确认是否保留 `low_code_form_id`？

4. **WP1 非 9 动作既有权限码的映射归并规则**
   - **现状**：系统与低代码已存在的非标准动作权限码包括：`view`、`add`、`edit`、`print`、`confirm`、`system:user:resetPwd`、`system:tenant:menu`、`system:log:clean`、`lowcode:page:publish`。
   - **Spec**：4.3 规定固定 9 个动作（`select / create / update / delete / import / export / audit / unaudit / other`），特殊操作可用独立权限。
   - **建议迁移映射表**：
     - `*:view` → `*:select`；`*:add` → `*:create`；`*:edit` → `*:update`
     - `lc:{code}:confirm` → `lc:{code}:audit`（并对应生成 `lc:{code}:unaudit`）
     - `lc:{code}:print` → 归入 `lc:{code}:other`（默认 `other` 为打印/下推/挂起等总开关；若某个操作配置 `standalone: true` 才额外生成 `lc:{code}:action:{code}`）
     - 现有系统管理特殊按钮：`system:user:resetPwd`、`system:tenant:menu`、`system:log:clean`、`lowcode:page:publish` —— **请您确认**：统一归入对应菜单的 `:other` 动作（矩阵天然 9 列无需特例），还是保留为 `*:action:*` 独立权限列？

5. **低代码已实现但未写入 Spec 7.1 的 3 张表（`lc_change_log`、`lc_import_mapping`、`lc_import_log`）及 Excel 库**
   - **现状**：仓库在 `82ff64e` 之前已提交实现了通用 Excel 导出/带映射导入（后端固定使用 `MiniExcel 1.47.1`）以及页内字段级变更异动时间线（`lc_change_log`、`lc_import_mapping`、`lc_import_log`）。
   - **建议**：完整保留这 3 张表和通用导入导出能力，在 **WP3** 接入 13 步命令管线与新 `head.*`/`progress`/`statusFields` 规范；**WP6** 基础数据导入直接复用已锁定的 `MiniExcel 1.47.1`（符合任务要求“Excel 库沿用项目里已有的那个，不要另引新库”）。请确认。

6. **前端技术栈版本与未引入库（Spec 第 2 / 14 节）**
   - **现状**：`web/package.json` 当前为 `@tanstack/react-table` `8.21.3`，且尚未引入 `cmdk`、`@tanstack/react-virtual`、`react-hook-form`、`zod`、`@hookform/resolvers`。此外 Spec 第 7.9/14 节提到的 `@tanstack/react-table 9` 在 npm 稳定发布与生态兼容性需逐一核对（若 v9 尚未满足“发布满 7 天稳定版”或导致重写全部既有表格，成本较高）。
   - **建议**：表格底座继续保持稳定的 `@tanstack/react-table 8.21.3`（如需更新或修订 Spec 表述请确认）；在需要对应功能时按“发布满 7 天固定版本”原则逐一引入 `cmdk`（WP2 顶部搜索）、`@tanstack/react-virtual`（WP3 大数据量虚拟滚动），以及在 WP3 对低代码动态表单是否改用 `react-hook-form 7 + zod 4` 还是延续现有轻量受控表单 + `validateConfig` 引擎（`RuntimeDetailView` + `DetailTableEditor` 已完整运行）请予明确。

---

## 四、WP1 ～ WP12 总体执行计划

### 4.1 依赖拓扑与推进顺序

```mermaid
flowchart LR
  WP1["WP1 权限动作统一 (9动作 + 独立权限 + 迁移)"]
  WP2["WP2 底座能力 (Outbox / TraceId / 文件 / 参数 / 作业 / 任务 / 编号)"]
  WP3["WP3 低代码对齐 (存储/系统表绑定 / 13步管线 / PageAction / 规则 / 状态 / 挂起 / 记录表)"]
  WP4["WP4 打印补齐 (print_request / 标签 / 必填拦截)"]
  WP5["WP5 单据流转引擎 (lc_transition / 回写 / 余量 / 推单)"]
  WP6["WP6 基础数据 (md_* / qm_* + 低代码绑定页)"]
  WP7["WP7 条码中心 (条码 + 容器 + 扫码)"]
  WP8["WP8 库存中心 (直入直出 + 过账内核 + FIFO + 盘点冻结 + 核对)"]
  WP9["WP9 通用单据内核 (Document + DocTypeDefinition + 架构测试)"]
  WP10["WP10 采购收发 (P1~P5)"]
  WP11["WP11 四子包并行 (销售 / 杂项报废 / 调拨移库 / 盘点)"]
  WP12["WP12 PDA (先定技术栈 → 薄层接口与作业)"]

  WP1 --> WP3
  WP2 --> WP3
  WP2 --> WP4
  WP3 --> WP5
  WP3 --> WP6
  WP4 --> WP7
  WP6 --> WP7
  WP7 --> WP8
  WP5 --> WP9
  WP8 --> WP9
  WP9 --> WP10
  WP9 --> WP11
  WP10 --> WP12
  WP11 --> WP12
```

### 4.2 工作包拆解与验收规划

> **统一执行纪律**：每个 WP 开始前先在 `docs/plans/WPx-*.md` 写明修改文件清单、先写失败测试（覆盖 Spec 第 15 节全部要点）、与手工验收清单；使用独立工作分支/worktree 并行开发，互不修改同一组文件；合并前 rebase 到最新 `main` 并运行后端全量测试、前端 `lint` / `vitest` / `build` 与第 16 节对应期验收场景。

| WP | 范围与核心交付 | 前置依赖 | 先行失败测试重点（Spec 15） | 并行拆分建议 |
|---|---|---|---|---|
| **WP1** | 9 动作字典 `sys_action`、全量系统/低代码 `[Permission]` 与菜单按钮码重构、独立权限 `standalone` 机制、存量菜单/角色授权幂等迁移、角色管理“菜单 × 9 动作 + 独立权限”矩阵 UI（对应 Spec 4.3、7.6、7.7）。 | 无 *(最先实施，等待第三节决策确认)* | 鉴权过滤器（9 动作/独立权限码/超管与租户管/403）、`/auth/me` 按终端过滤菜单、**数据迁移前后同一用户有效权限不变回归测试**、角色矩阵保存与权限缓存失效。 | 拆 2 路：`be-rbac-migration`（框架字典、控制器迁移、幂等迁移脚本、测试） + `fe-role-matrix`（前端权限常量、`<Auth>`、角色 9 动作矩阵 UI 与单测）。 |
| **WP2** | `sys_outbox` + 退避投递作业 + 失败重推页；全链路 TraceId（`traceparent` / `X-Trace-Id` / 错误体 `traceId` / 4 类日志+Serilog+Outbox）；文件中心 `sys_file`/`sys_file_bind` 与 `attachment` 控件；参数中心 `sys_param_def`/`sys_param_value`/`IParamResolver`/快照/页；`BackgroundService + PeriodicTimer` 作业调度底座；`sys_task*` 任务流与超时逐级升级+顶部栏任务数；编号规则统一至 `sys_serial_rule` / `sys_serial_counter`（含 `lc_serial_seq` 迁移）。*(Spec 16 第 2 期验收)* | 可与 WP1 顺序或轻量衔接（建议 WP1 合并后立即启动，避免菜单与权限表同时改动） | TraceId 串联、Outbox 同事务+5 次退避+失败列表+TraceId 延续、文件白名单/20MB/鉴权下载、参数维度回退+分类树向上查找+命令快照不变、任务认领/退回/超时升级、编号周期重置+SQLite 文件库并发不重号+回滚不占号+用满 422。 | 拆 3 路（严格按目录隔离）：① Outbox+TraceId+后台作业底座 ② 文件中心+编号规则统一（含前端 attachment） ③ 参数中心+任务流（前后端分目录）。 |
| **WP3** | `PageConfig` 新字段同步扩展与共享 `validateConfig` 测试；系统列对齐（`version` / `doc_status 0~3` / `progress`）；统一 `PageAction[]` 与内置页配置迁移 + 驳回(`lc_opinion`)/关闭/重新打开/撤销明细(`lc_revoke_log`)/挂起(`lc_hold`)；规则扩展（`requireLinked`/`warn` 确认/`ref.*`/`param.*`/`stages`）与共享 JSON 夹具；13 步命令管线与 `lc_command_request` 幂等（含 SQLite `BEGIN IMMEDIATE` 并发验证）、`400/422/409` 及 `head.*`/`details.{code}[i].*` 错误契约；自定义业务状态 `StatusField`；记录表 `kind='record'`；绑定系统表框架 `ISystemPageSource` / `ISystemPageWriter` / `ext_` 扩展列 DDL，并用示例数据源跑通端到端。*(Spec 16 第 3～4 期验收)* | **WP1、WP2** | `validateConfig` 新夹具、共享 JSON Logic（含 `ref.*`/`param.*`/warn）、13 步管线与 `Idempotency-Key` `duplicated`、SQLite 文件库 `BEGIN IMMEDIATE` 并发测试、配置只读 vs 权限只读与回填校验、状态路径+驳回关闭撤销挂起、错误键名与 400/422/409、`ISystemPageSource` 绑定与扩展列 DDL。 | 拆 3 阶段子波次：① 配置/DDL/系统数据源内核 + 共享 `validateConfig`/Rules ② 13 步命令管线/幂等/PageAction/StatusField/Hold ③ 配置面板 Tabs 与运行时 `EditableGrid`/错误高亮/操作菜单。 |
| **WP4** | `print_template` 区分单据模板与 4 类条码标签模板（固定尺寸不可改）；必填字段缺失阻断渲染；`print_request` 留痕表、`RequestId` 幂等、补打 `IsReprint` 不改业务状态、打印记录查询页面。*(Spec 16 第 5 期验收)* | **WP2**（依赖作业/Trace/文件或独立接口，不依赖 WP3 可与 WP3 后段或 WP5 并行） | `RequestId` 幂等重复提交返回首次结果、`IsReprint` 汇总次数与时间、标签模板必填缺失阻断逻辑与测试。 | 单全栈工作包或拆后端 `Features/Print/` + 前端 `features/print/`。 |
| **WP5** | 单据流转引擎：`lc_transition`、`lc_doc_link`、`lc_push_log`；正负剩余数量、`limits`、`pool`、待审核占位与释放、并发拉单加锁；`overLimit`（禁止/比例/拆单/带原因放行）；多来源顺序分摊、`sourceRequired`/`audit_no_source`、`maxTimes`/`supersede`；沿关联链回写与冲回、防重复累计、槽唯一写入方；进度与自动关闭；上游保护、上查下查；Outbox 自动推单（≤5 层防环、`draftWithTask`）与定时 `schedule`；“系统管理 → 单据流转”配置页与表单“流转”页签及“选单/下推/上查下查”UI。*(Spec 16 第 8 期验收，用自动建表页面验证)* | **WP3** | 涵盖 Spec 15 “单据流转”全部 15+ 场景（特别含 SQLite 文件库并发拉单不超额、跨规则共享 `pool`、回写防重复、冲回、推单 5 层上限与 `draftWithTask` 降级）。 | 拆 2 路：流转引擎+Outbox 消费后端、流转规则配置+运行时选单/上查下查 UI。 |
| **WP6** | 基础数据全量 `md_*` / `qm_*` 表结构与迁移、管控类型（单品/品号/批号）与有库存/条码禁改（422）、物料 5 明细页签、`IMaterialQueries` 等只读查询契约、单位换算解析、仓库类型与场景默认仓位解析器、往来单位、包装规格、容器类型、工序/工艺路线/BOM（保存防环）、不良/检验项目、8 个首批参数注册；全部绑定低代码系统表页面 + 复用 `MiniExcel 1.47.1` 实现整批校验导入。*(Spec 16 第 6 期验收)* | **WP3（系统表绑定）、WP2（参数/文件/编号）** | 有库存/条码禁改管控类型、单位换算优先级与精度取整、场景默认仓位优先级与跳过冻结/停用、BOM 循环引用拦截、整批预校验导入有错全拒。 | 按领域实体+低代码配置与种子初始化分 2～3 路并行。 |
| **WP7** | `bc_barcode`/`bc_barcode_log`/`bc_barcode_relation`/`bc_generate_batch`/`bc_container`/`bc_container_log`；条码生成（批量最多 5000 张、尾数成张）与条码记录手写页；补打/作废（在库或暂收禁止）/拆分/合并/换码/拆零出库服务；容器装拆转（禁品号、≤3 层、防环、同仓、容量、`allow_mixed`）；扫码解析 `GET /api/v1/scan/{value}`。*(Spec 16 第 7 期验收)* | **WP6、WP4** | 生成张数/尾数、单品码 qty=1、批号必填、在库禁止直接作废、拆分合并换码后关系追溯与库存不变、容器校验全项、挂起条码拦截。 | 拆条码生成+履历后端、容器后端、前端手写 `features/barcode/` 3 路并行。 |
| **WP8** | 库存中心（**直入直出，不做库存占用**）：`inv_*` 全部表与 `inv_change_type` 字典；`IInventoryPostingKernel`（7 类指令、维度升序加锁、幂等键、负库存全单拒绝、反向流水冲销）；`IStockExecution`（通用门禁、FIFO 4 级推荐与越序授权/违规记录、批号码部分出库自动拆新码随货走、散装小数精度）；盘点冻结 `inv_freeze`；一致性核对 C-01～C-04（后台每日作业 + 手动执行 + 待核阻断）；6 个手写库存查询与追溯页。*(Spec 16 第 9 期验收)* | **WP7** | 逐行对照 Spec 11.2 库存动作矩阵、并发抢占库存（先成功、后整单失败）、负库存拒绝、冲销不足拒绝、冻结库位拦截、FIFO 4 级与越序、批号码拆零、C-01～C-04 故障注入检出与待核分配清零。 | 拆过账内核+通用执行、FIFO+冻结+一致性核对、前端手写 `features/inventory/` 3 路并行。 |
| **WP9** | `Document` 通用单据聚合、`DocTypeDefinition` C# 声明、`GateBinding` 门禁机制、`IDocumentCommands`、`ISystemPageSource` 接入低代码体系，**架构测试验证声明注册之外禁止按单据类型出现分支判断**。 | **WP8、WP5** | 单据内核生命周期、门禁拦截、并发锁行、**架构单元测试（反射/语法检查无 `switch`/`if` 单据类型分支泄露）**。 | 单核团队开发+架构测试，配合 WP10/11 模板契约。 |
| **WP10** | 采购收发流程（7 类 `DocTypeDefinition`：采购订单、送货单、暂收单、来料检验单、采购入库单、暂收入库单、采购退货单）及 P1～P5 路径、严控物料拦截、暂收双出口共用 `pool`、审核回写与反审核冲回、订单自动关闭、退货动用“质量不合格”锁。*(Spec 16 第 10 期验收)* | **WP9** | P1～P5 路径与各自剩余上限、严控拦截 P1/P2、双出口共用 `pool`、并发收货防超收、`over_receipt_percent`、入库审核回写整链与冲回、退货超退独立权限。 | 2 路并行：`DocTypeDefinition`+门禁扩展、流转规则与低代码系统页面配置+集成测试。 |
| **WP11** | 4 个独立仓储子包完全并行实施：**11A** 销售收发（订单/发货/销售退货）；**11B** 其他出入库与报废（申请/审批/执行 + 报废锁定与去向）；**11C** 调拨移库（同仓移库 + 跨仓调拨在途与调入方确认）；**11D** 盘点（冻结与账面快照 + 初复盘 + 差异原因/超阈值复盘 + 调整单审批执行解冻）。*(Spec 16 第 11～12 期验收)* | **WP9** | 销售可发数公式（含未执行关联）、其他出库不超申请、调拨在途与调入方确认、跨仓移库被拦、盘点本身不动库存+冻结解冻+复盘阈值+调整才动库存。 | 4 个独立分支/worktree 并行推进，每子包独立测试后再依次 rebase 合入 `main`。 |
| **WP12** | 第一步先提交 PDA 技术栈比选与取舍方案（React Native / Expo vs Capacitor 复用 `web/src/shared` vs 原生 Android）待用户拍板；确认后实施 `/api/v1/pda/*` 薄层接口、强制 `Idempotency-Key`、超时仅查结果 `/requests/{key}`、扫码校验反馈及第 10～12 期全流程 PDA 扫码作业。*(Spec 16 第 13 期验收)* | **WP10、WP11** | 缺 `Idempotency-Key` 400、同键返回 `duplicated`、超时后查询接口幂等、业务去重键拦截（同条码不能跨未完结暂收/入库单）、物料不符扫码提示。 | 先技术方案决策，再分 API 薄层与 PDA 端界面/流程实施。 |
