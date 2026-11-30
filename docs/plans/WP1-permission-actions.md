# WP1 实施计划：权限动作统一与角色矩阵（Spec 4.3、7.6、7.7）

- **依据章节**：Spec 4.3（接口权限与 9 动作字典）、7.6（发布生成权限码）、7.7（操作权限动作与 `standalone` 独立权限）
- **基线提交**：`82ff64e`

---

## 一、9 动作统一模型与迁移映射

### 1.1 标准 9 动作（`sys_action` 字典）
| Sort | Code | Name | 说明 |
|---|---|---|---|
| 1 | `select` | 查询 | 菜单可见、可打开列表和详情 |
| 2 | `create` | 新增 | 新增与拉单新增 |
| 3 | `update` | 修改 | 编辑与保存 |
| 4 | `delete` | 删除 | 单条或批量软删除 |
| 5 | `import` | 导入 | Excel / CSV 批量导入 |
| 6 | `export` | 导出 | 导出文件 |
| 7 | `audit` | 审核 | 确认与审核共用 |
| 8 | `unaudit` | 反审核 | 取消确认与反审核共用 |
| 9 | `other` | 更多功能 | 打印、重置密码、租户菜单、日志清理、页面发布、下推、挂起及普通自定义操作总开关 |

### 1.2 存量权限码幂等迁移表（`PermissionActionMigrator`）
| 旧权限码模式 | 新权限码 | 租户/角色授权处理 |
|---|---|---|
| `*:view` / `*:list` | `*:select` | 原地改写或合并到目标菜单 ID，保持原角色/租户授权不变 |
| `*:add` | `*:create` | 同上 |
| `*:edit` | `*:update` | 同上 |
| `*:delete` | `*:delete` | 保持不变 |
| `*:import` / `*:export` | `*:import` / `*:export` | 保持不变 |
| `system:user:resetPwd` | `system:user:other` | 原地迁移，原授权归入 `other` |
| `system:tenant:menu` | `system:tenant:other` | 原地迁移 |
| `system:log:clean` | `system:log:other` | 原地迁移，并保持 `TenantService` 平台超管专属排除 |
| `lowcode:page:publish` | `lowcode:page:other` | 原地迁移 |
| `lc:{code}:print` | `lc:{code}:other` | 合并至同一页面的 `lc:{code}:other` |
| `lc:{code}:confirm` / `lc:{code}:audit` | `lc:{code}:audit` + `lc:{code}:unaudit` | 若旧库中角色/租户拥有 `confirm` 或 `audit`，迁移后同步拥有 `audit` 与 `unaudit` |
| `lc:{code}:action:{act}` | 保留 `lc:{code}:action:{act}` | 为持有人补齐对应 `lc:{code}:other`（防升级后因新网关检查 `other` 而失权），并同步更新既有 `lc_page` / `lc_page_version` JSON 中对应自定义操作的 `standalone = true` |

---

## 二、文件改动清单

### 后端（`wp1-be-perms`）
1. **框架层**：
   - 新增 `server/Admin.Framework/Auth/PermissionActions.cs`（9 动作常量与权限解析辅助）
2. **动作字典与迁移**：
   - 新增 `server/Admin.Server/Features/System/Actions/Entities/SysAction.cs`、`ActionDtos.cs`、`ActionService.cs`、`ActionsController.cs`（`GET /api/v1/actions` 需登录；增删改限平台超管）
   - 修改 `server/Admin.Server/Persistence/DatabaseInitializer.cs`（注册 `SysAction`）、`OrgIamServiceExtensions.cs`、`DatabaseSeeder.cs`（先迁移再播种，并播种 9 动作与更新默认菜单按钮码）
   - 新增 `server/Admin.Server/Persistence/PermissionActionMigrator.cs`
   - 修改 `server/Admin.Server/Features/System/Tenants/TenantService.cs`（同步排除 `system:log:other`）
3. **控制器与低代码权限对齐**：
   - 修改 `UsersController`、`RolesController`、`MenusController`、`OrgsController`、`PostsController`、`DictsController`、`TenantsController`、`LogsController`、`FieldPermController`、`PageFieldPermController`、`PagesController`、`LowCodeDatasourcesController`、`LowCodeExtensibilityController`、`PrintController`
   - 修改 `PageConfigModels.cs`（`CustomActionConfig.Standalone`）、`PagePublishService.cs`（生成 9 动作 + 仅 `standalone` 独立权限码）、`LowCodeRuntimeService.cs`、`LowCodeExportPrintService.cs`、`LowCodeImportService.cs`、`LowCodeChangeLogService.cs`、`LowCodeUserPrefsService.cs`、`LowCodeOptionsService.cs`
4. **后端测试**：
   - 新增 `server/Admin.Tests/Integration/PermissionActionMigrationTests.cs`
   - 更新 `server/Admin.Tests/Unit/Framework/JwtAndPermissionFilterTests.cs` 及既有用例中的旧权限码断言

### 前端（`wp1-fe-perms`）
1. **纯逻辑与 API 契约**：
   - 修改 `web/src/shared/auth/permissions.ts`、`web/src/shared/api/types.ts`、`web/src/shared/api/endpoints.ts`、`web/src/app/http.ts`、`web/src/shared/lowcode/pageConfigTypes.ts`
2. **角色 9 动作 + 独立权限矩阵**：
   - 新建 `web/src/features/system/roles/RolePermissionMatrix.tsx`
   - 修改 `web/src/features/system/roles/index.tsx`
3. **页面与低代码配置/运行时迁码**：
   - 修改 `web/src/features/system/**`、`web/src/features/print/**`、`web/src/features/lowcode/config/**`（`ActionsTab.tsx` 增加 `standalone` 开关、`index.tsx` 权限预览、`datasources/index.tsx`）、`web/src/features/lowcode/runtime/**`（`index.tsx`、`RuntimeDetailView.tsx`、`RuntimeActionMenus.tsx`）
4. **前端测试**：
   - 扩充 `web/src/shared/auth/permissions.test.ts` 与 `web/src/features/system/roles/roles.test.tsx`，同步既有测试文件中的旧权限码

---

## 三、先行失败测试与验收标准

- **TDD 先行测试**：
  1. 后端构造含旧权限码的菜单+租户+多角色用户库，断言迁移后菜单无旧码、二次迁移完全幂等、同一用户升级前后可访问能力逐项等价；断言 `audit`/`unaudit` 分离与 `standalone` 独立权限双校验（缺少 `other` 或 `action:*` 均 403）。
  2. 前端断言 9 动作解析及角色矩阵表按「菜单 × 9 动作 + 独立权限列」正确勾选/取消与提交 `menuIds`。
- **手工验收（Spec 第 16 节第 1 期）**：
  1. 重启后端对既有 `admin.dev.db` 无损执行幂等迁移（保留原 `purchase_order` 演示数据）。
  2. 打开角色管理编辑抽屉展示 9 动作 + 独立权限矩阵并成功保存测试角色授权；低代码 `purchase_order` 页查询、导出、打印（`other`）、确认/审核（`audit`）、取消确认/反审核（`unaudit`）与变更记录全部正常可用。
