# WP5 单据流转引擎实施计划（Spec 7.12）

## 1. 目标与范围
依据 `docs/specs/2026-11-30-admin-design.md` 第 7.12 节，打造通用单据流转引擎，同时服务低代码自动建表与后续系统单据（12 节）：
1. **流转配置与防呆校验**：
   - `lc_transition` 实体与 `/api/v1/lc/transitions` CRUD；
   - `TransitionRuleValidator`：校验来源/目标页面/明细/数量槽合法性；`autoPush`/`schedule` 跨规则成环检测；**数量槽唯一写入方**冲突检测（同一字段/槽仅允许一个写入方，或显式共享 `pool`）；
   - `lc_doc_link` 补充 `IsSuperseded` / `SupersededById` 替代追溯字段，`TransitionSchemaMigrator` 幂等迁移。
2. **剩余数量与并发锁定内核 (`TransitionQuantityEngine`)**：
   - 剩余公式 `Sum(plus) - Sum(minus) - Max(0, ActiveLinkedQty - AlreadyWrittenBack)`，待审核目标单保存即计入关联数量，删行/退回/删除释放；
   - `limits[]` 多上限取最小值（支持 `source` 与 `origin:{page}`）；`pool` 共享余量组；多来源按顺序分摊；
   - `overLimit` 四策略：`forbid`、`allowPercent`（固定或 `{ param }` 参数快照）、`split`（超额拆单）、`overrideWithReason`（独立权限 `lc:{page}:action:override` + `lc_opinion`）；
   - 通过 `IDbLockManager`（SQLite `BEGIN IMMEDIATE` + 升序锁定来源行）防止并发超拉；余量不足精准指明占单人、时间、单号、数量。
3. **拉单、下推、回写与状态推进 (`TransitionSideEffectHandler`, `TransitionExecutionService`)**：
   - `POST /api/v1/lc/{code}/pull-candidates`、`POST /api/v1/lc/{code}/{id}/convert`（与 `handler = convert`）、`GET /api/v1/lc/{code}/{id}/trace?direction=up|down|both&depth=3..10`；
   - `sourceRequired` 无源单标记 `no_source = 1` 与审核独立权限 `lc:{page}:action:audit_no_source`；
   - `maxTimes` 上限与 `supersede` 替代旧单与冲回；
   - `lc_writeback_log` 防重复累计，支持沿关联链 `origin:{page}` 回写，退回/撤销一律**只追加反向冲回记录**；
   - 上游保护（存在有效下游关联时禁止取消确认、反审核、删除）；
   - 行/头 `progress`（`basic.progress.done`）计算及来源单全完工**自动关闭 (`doc_status = 3`)** / 撤销冲回**自动重新打开 (`doc_status = 3 -> 2`)**。
4. **自动推单 Outbox 与定时触发**：
   - `autoPush` 在来源单到达状态后写入 Outbox (`lc.transition.auto_push`)，提交后后台异步生成下游单据；`lc_push_log` 幂等；深度 > 5 停止并记异常日志；
   - `onIncomplete = draftWithTask` 字段不齐生成草稿并推送 `SysTask` 给制单人/指定角色，绝不回滚来源单；支持失败手工重试与 `TenantPeriodicJobService` 每日定时扫描 `schedule` 规则。
5. **前端配置与运行时流转**：
   - `/lc/transitions` 单据流转规则管理与推单执行记录页面；`config/TransitionsTab.tsx` 实时读取页面流转规则；
   - 运行时 `PullCandidatesDialog`（跨单多选拉单与顺序分摊）、`DocTraceDrawer`（上查下查）、`convert` 下推、“无源”徽标与“—”空计划显示。

## 2. 分波次实施
- **Wave 5A-1 (`wp5-be-core`)**：实体、`TransitionSchemaMigrator`、`TransitionRuleValidator`、CRUD API、`TransitionQuantityEngine`、`ISceneDefaultResolver`、菜单种子、TDD 单测。
- **Wave 5A-2 (`wp5-be-engine`)**：`TransitionSideEffectHandler`、`TransitionExecutionService` & 运行时接口、`TransitionAutoPushOutboxHandler`、`TransitionScheduleScanService/Job`、全量 §15 流转集成测试（含并发拉单）。
- **Wave 5B (`wp5-fe-transitions` + `wp5-fe-runtime-flow` 并行)**：流转配置 UI、执行记录 UI、选单弹窗、追溯抽屉与单元测试。
- **验收 (`@wp5-verifier` + 浏览器端到端)**：全量前后端测试全绿 + 重启本地服务升级数据库 + 浏览器端到端跑通 `flow_req -> flow_exec` 完整流转、自动关闭、上游保护、追溯场景。
