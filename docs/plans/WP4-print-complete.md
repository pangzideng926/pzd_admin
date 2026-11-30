# WP4 打印补齐实施计划（Spec 8.3～8.4）

## 1. 目标与范围
依据 `docs/specs/2026-11-30-admin-design.md` 第 8.3～8.4 节，在现有打印模板与 hiprint 设计器基础上补齐以下能力：
1. **标签模板类型与纸张锁定（8.3）**：
   - `print_template` 增加 `TemplateType`（`Document` / `UnitLabel` / `LotLabel` / `ContainerLabel` / `ItemLabel`）与 `RequiredFieldsJson`（必填字段列表）；
   - 标签模板在设计保存后纸张宽高锁定于模板配置，运行时预览/打印不可修改。
2. **必填字段缺失阻断（8.3）**：
   - 预览与打印前根据模板声明的必填字段（`RequiredFieldsJson` + `FieldsJson` 中标 `required: true` 的字段）逐条数据核验，任何一条缺少或为空时**立即停止渲染并提示具体缺少的字段名，绝不打印半张标签**；后端 `POST /api/v1/print/requests` 同样支持必填校验，缺失返回 422。
3. **打印请求留痕与补打标记（8.4）**：
   - 新增实体与数据表 `print_request`：`RequestId`（唯一，前端/PDA 生成）、`TemplateCode`、`BizType`、`BizIdsJson`、`Copies`、`Terminal`（`Browser` | `Pda` | `Service`）、`Printer`、`IsReprint`、`Status`（`Submitted` | `Printed` | `Failed`）、`ErrorMessage`、`SubmittedBy`、`SubmittedAt`、`TraceId`；
   - 同一 `RequestId` 重复提交保持幂等，只记一条记录并返回第一次结果（`duplicated: true`）；
   - 补打写入 `IsReprint = true` 的打印请求与操作日志，绝不改变业务单据或条码业务状态；
   - 提供 `GET /api/v1/print/requests/summary` 按 `bizType` + `bizIds` 汇总打印次数与最后打印时间（为 WP7 条码中心复用）；
   - 新增打印记录查询页面 `/print/requests`（支持按业务对象、模板、状态、是否补打、操作人、时间筛选，并可点击 TraceId 跳转日志串联）。

## 2. 并发分工（Swarm）
- **`wp4-be-print`**（后端 + 数据库迁移/菜单种子 + 集成测试）：
  - `server/Admin.Server/Features/Print/**`
  - `server/Admin.Server/Persistence/DatabaseInitializer.cs`、`DatabaseSeeder.cs`
  - `server/Admin.Tests/Integration/PrintTemplateTests.cs`、`PrintRequestAndLabelTests.cs`
- **`wp4-fe-print`**（前端 + 路由注册 + Vitest 单测）：
  - `web/src/features/print/**`
  - `web/src/app/routeRegistry.ts`

## 3. 验收标准
1. 后端 `dotnet build server/Admin.slnx` 0 错误、`dotnet test server/Admin.slnx --no-build` 100% 通过（含 `PrintRequestAndLabelTests`）。
2. 前端 `npm run lint`、`npx vitest run --maxWorkers=2`、`npm run build` 全绿。
3. 浏览器端到端验证：创建带必填字段的标签模板 -> 缺字段预览/打印被阻断并明确提示缺失字段 -> 补齐数据打印与补打 -> `/print/requests` 显示提交/补打记录与 TraceId 联动，无控制台错误与 500。
