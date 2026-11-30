# WP2 实施计划：底座能力（Spec 4.7～4.11、5、7.15）

- **依据章节**：Spec 4.7（Outbox）、4.8（全链路 TraceId）、4.9（文件中心）、4.10（参数中心）、4.11（后台周期作业）、5（任务体系与编号规则表）、7.15（编号规则并发/回滚/溢出错）
- **基线提交**：`main`（WP1 合并后）

---

## 一、模块与文件划分（Wave 2A 3 路后端并行 + Wave 2B 2 路前端并行）

### 1.1 Wave 2A-1：`wp2-be-trace-outbox-job`（全链路 TraceId + 周期作业底座 + Outbox）
- `server/Admin.Framework/Logging/TraceContext.cs`、`TraceIdMiddleware.cs`（解析/沿用 W3C `traceparent` 或生成 32 位 hex，写入响应头 `X-Trace-Id` 与 Serilog `LogContext`）
- `server/Admin.Framework/Web/ApiResult.cs`、`GlobalExceptionMiddleware.cs`、`FluentValidationFilter.cs`、`Auth/PermissionAuthorizationFilter.cs`、`FrameworkServiceCollectionExtensions.cs`（统一错误响应携带 `traceId`）
- `server/Admin.Framework/Logging/LogEntries.cs`、`OpLogActionFilter.cs`、`Persistence/SqlSugarSetup.cs`；`server/Admin.Server/Features/System/Logs/`（`SysOpLog` / `SysDiffLog` 补 `trace_id` 及现有 SQLite 表结构幂等补列、`LogsService` 返回并支持 `traceId` 检索）
- `server/Admin.Framework/Jobs/TenantPeriodicJobService.cs`（基于 `BackgroundService` + `PeriodicTimer` 按启用的租户串行调度，测试环境可开关与手动 `RunOnceAsync`）
- `server/Admin.Server/Features/System/Outbox/`：`SysOutbox`、`IOutboxService`、`IOutboxHandler`、`OutboxDispatcherService`（5 次指数退避，沿用源消息 `TraceId` 与租户上下文）、`OutboxDispatchJob`、`OutboxController`、`OutboxServiceExtensions.cs`
- 先行测试：`server/Admin.Tests/Integration/OutboxAndTraceTests.cs`

### 1.2 Wave 2A-2：`wp2-be-file-serial`（文件中心 + 统一编号规则 + `lc_serial_seq` 迁移）
- `server/Admin.Framework/Storage/IFileStorage.cs`、`LocalFileStorage.cs`（按 `tenant/{tid}/yyyy/MM/` 存储）
- `server/Admin.Server/Features/System/Files/`：`SysFile`、`SysFileBind`、`FileService`（类型白名单 + 默认 20MB 上限 + SHA256 + 业务记录 `select` 权限校验下载）、`FilesController`
- `server/Admin.Server/Features/System/SerialRules/`：`SysSerialRule`、`SysSerialCounter`、`ISerialNumberGenerator`（`Never`/`Day`/`Month`/`Year` 重置、最多 5 次查重顺延、用满 422 拒绝不截断、并发安全与回滚不占号）、`SerialRuleMigrator`（将 `lc_serial_seq` 幂等迁入 `sys_serial_*`）、`SerialRuleService`、`SerialRulesController`
- `server/Admin.Server/Features/LowCode/Runtime/LowCodeSerialGenerator.cs`（委托 `ISerialNumberGenerator`）、`Config/PageConfigValidator.cs`（支持 `attachment` 控件）
- 先行测试：`server/Admin.Tests/Integration/FileAndSerialRuleTests.cs`（含独立 SQLite 文件库并发生成不重号测试）

### 1.3 Wave 2A-3：`wp2-be-param-task`（参数中心 + 任务流与超时升级）
- `server/Admin.Server/Features/System/Params/`：`SysParamDef`、`SysParamValue`、`IParamDefinitionProvider`（注册内置参数并支持跨模块扩展）、`IParamResolver` & `IParamSnapshot`（`material > partner > category[沿树向上] > warehouse > global > default` 回退 + 缓存失效 + 命令快照 + 操作日志）、`ParamsController`
- `server/Admin.Server/Features/System/Tasks/`：`SysTask`、`SysTaskGroup`、`SysTaskGroupMember`、`SysTaskEscalation`、`SysTaskLog`、`ITaskNotificationPublisher`、`ITaskService`、`TaskTimeoutScanService`（超时提醒抄送主管 + 按 `sys_task_escalation` 逐级升级与转组 + 后台扫描作业）、`TasksController`
- 先行测试：`server/Admin.Tests/Integration/ParamAndTaskTests.cs`

### 1.4 集中接线与 Wave 2B 前端
- 后端接线：`DatabaseInitializer.cs`（注册 12 张表）、`Program.cs`、`DatabaseSeeder.cs`（播种 `后台消息` / `参数中心` / `编号规则` / `任务中心` 菜单、9 动作权码、`SerialRuleMigrator` 与内置 `SysParamDef`）、`LowCodeRuntimeService.cs`（DiffLog 带 TraceId）。
- 前端 `wp2-fe-sys-pages`：`web/src/features/system/outbox/`、`params/`、`serials/`、`tasks/`、`logs/`（TraceId 列表列与筛选串联）、`routeRegistry.ts`、`AdminLayout.tsx`（顶部栏我的任务待办红点轮询）、`wp2SystemPages.test.tsx`。
- 前端 `wp2-fe-attachment`：`web/src/shared/lowcode/`、`web/src/features/system/files/`、`FieldEditor.tsx`、`FieldControl.tsx`、`runtime/index.tsx`、`attachmentControl.test.tsx`。

---

## 二、先行失败测试与验收标准（Spec 第 15、16 节）
- **TDD**：先写入失败测试覆盖 TraceId 串联、Outbox 同事务/退避/幂等、文件白名单与鉴权下载、编号规则并发不重号/回滚/溢出 422/迁移幂等、参数多维回退与分类树+快照、任务认领/提报确认/退回/超时升级，全部验证失败后再实现。
- **手工与真浏览器验收**：重启后端升级 `admin.dev.db`（保留 WP1 数据），在浏览器验证 4 个新系统页、顶部待办任务计数与日志 `TraceId` 串联正常。
