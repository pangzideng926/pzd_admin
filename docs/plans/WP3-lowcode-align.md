# WP3 低代码对齐实施计划（Spec 7.1～7.13、7.16～7.18）

## 1. 目标与范围
依据 `docs/specs/2026-11-30-admin-design.md`（commit `82ff64e`），完成低代码引擎从“一期基础能力”向设计规范全量契约对齐：
1. **模型与迁移**：`PageConfig` 新增 `basic.category`、`basic.storage`、`basic.systemSource`、`basic.autoAudit`、`basic.progress`、`statusFields`、`Field.slot`、`Field.form.readonly`、`DetailTable.kind / blankRow`、`Rule.type = requireLinked` / `field` / `level` / `stages`；`actions` 统一为 `PageAction[]`（替代旧版 `{ builtin, custom }`），并提供幂等迁移器 `PageActionMigrator` 与物理列迁移器 `LowCodeSystemColumnsMigrator`（`row_version` → `version`，补充 `doc_status` 0..3、`closed_by/at`、`progress`、`no_source`）。
2. **绑定系统表（7.1）**：定义 `ISystemPageSource`、`ISystemPageWriter`、`ISystemPageSourceRegistry`，仅对 `ext_*` 扩展列执行 DDL；提供 `DemoOrder`（`sys_demo_order` + `sys_demo_order_line`）示例系统数据源打通配置、发布与运行时全链路。
3. **规则引擎扩展（7.5）**：支持 `head.*` / `line.*` / `ref.{field}.*` / `param.{key}` / `user.*` / `today`、按阶段 `stages` 求值、`level = warn` 二次确认（`acknowledgedWarnings`）与 `requireLinked` 关联单校验；扩展共享 JSON 测试用例。
4. **统一操作与挂起/意见/撤销记录（7.7、7.17、7.18）**：统一 `PageAction` 三道判断与服务端 6 步校验；支持单张及逐单独立事务批量执行；补齐驳回（`lc_opinion`）、关闭、重新打开、撤销明细（`lc_revoke_log` 反向冲回）、挂起/解除挂起（`lc_hold`）、自定义业务状态（`statusFields`）与只追加 `record` 明细表自动汇总。
5. **13 步命令管线与错误契约（7.10、7.13）**：SQLite `BEGIN IMMEDIATE` 与升序加锁；`Idempotency-Key`（`lc_command_request`，24h 幂等与 `duplicated: true`）及业务去重键；事务内参数快照；统一错误契约 `head.*` / `details.{code}[i].*` / `filters[{i}]`（400 / 422 / 409）。

## 2. 分波次实施（Swarm 并行 + 验收）
- **Wave 3A-1 (`wp3-be-core-contracts`)**：框架锁管理器与 `BEGIN IMMEDIATE`、`BizException.Data`、WP3 实体（`LcCommandRequest`/`LcHold`/`LcRevokeLog`/`LcOpinion`/`LcDocLink`）、`SystemBinding` 契约与 `DemoOrder` 示例、`PageConfigModels`、`PageActionMigrator`、`RuleEngineContracts` 及单测。
- **Wave 3A-2（3 个并发 Worker）**：
  - `wp3-be-validator-ddl`：`PageConfigValidator`（含系统表约束）、DDL 与发布（`version`/`progress`/`ext_*`、系统列迁移器）、共享 `validateConfig` 测试夹具。
  - `wp3-be-rules`：`LowCodeRuleEngine` + `RuleReferenceLoader`（`ref.*`/`param.*`/`requireLinked`/`warn`/`stages`）、共享 `jsonlogic` 测试夹具。
  - `wp3-be-pipeline-runtime`：13 步 `LowCodeCommandPipeline`、全量内置状态/挂起/撤销/自定义操作执行、独立批量事务、`storage=system` 读写委托、`EXISTS` 明细筛选与集成测试。
- **Wave 3B-1 (`wp3-fe-shared`)**：`web/src/shared/lowcode/**` 类型、`validateConfig`、`rules` 全量对齐。
- **Wave 3B-2（2 个并发 Worker）**：
  - `wp3-fe-config`：配置面板支持存储方式与系统数据源锁定、`ext_` 扩展字段、`PageAction[]` 拖拽编辑、`StatusField`、只读流转页签、`requireLinked` / `warn` 规则编辑。
  - `wp3-fe-runtime`：通用 `EditableGrid`、三道判断动作栏、驳回/关闭/挂起/撤销弹窗、`warn` 二次确认、`blankRow` 剔除、`record` 只读表、行内精准错误高亮、`Idempotency-Key`。

## 3. 验证清单
1. 前后端共享测试夹具（`docs/test-fixtures/lowcode-validate-cases.json`、`lowcode-jsonlogic-cases.json`）在 xUnit 与 Vitest 同步全绿。
2. 后端 `dotnet build server/Admin.slnx` 0 错误、`dotnet test server/Admin.slnx --no-build` 全部通过（含 SQLite 文件库 `BEGIN IMMEDIATE` 并发测试）。
3. 前端 `npm run lint`、`npx vitest run --maxWorkers=2`、`npm run build` 全绿。
4. 重启本地开发服务并升级既有 `admin.dev.db`，通过 Playwright 浏览器端到端验收 Spec §16 第 3～4 期场景（旧页面 `purchase_order` 兼容 + 新建 `auto` 主从单据 + `system` 绑定 `demo_order` 扩展列）。
