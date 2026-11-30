# WP6 基础数据实施计划（Spec §9）

## 1. 目标与范围
按照 `docs/specs/2026-11-30-admin-design.md` §9 及既有低代码系统绑定契约，完整落地 23 张 `md_*` / `qm_*` 基础数据物理表、领域守卫与查询服务、15 个系统绑定低代码页面及菜单种子、全局参数定义、默认场景库位解析器、选择/下拉数据源过滤策略与 Excel 事务导入增强，并在全部前后端测试及浏览器验收（§16 第 6 期）通过后进入下一工作包。

## 2. 实体清单（23 张 `md_*` / `qm_*` 表）
1. 物料与分类：`md_material_category`、`md_material`、`md_material_uom`、`md_material_lot_rule`、`md_material_quality`、`md_material_storage`、`md_material_plan`
2. 计量单位与换算：`md_uom`、`md_uom_conversion`
3. 仓库库区库位：`md_warehouse`、`md_zone`、`md_location`、`md_default_location`
4. 往来单位与联系人：`md_partner`、`md_partner_contact`
5. 包装与容器规格：`md_package_spec`、`md_container_type`
6. 工艺与 BOM：`md_operation`、`md_routing`、`md_routing_step`、`md_bom`、`md_bom_line`
7. 质检基础数据：`qm_defect_category`、`qm_defect`、`qm_inspect_item`

> 说明：共 25 个概念中 `md_*`/`qm_*` 物理表由实体定义，注意核对仓库实际命名与 §9 全量覆盖（其中核心主表与子表共计 23~25 张，按 `DatabaseInitializer` 统一建表）。

## 3. 波次拆分与文件归属

### Wave 6A-1：`wp6-be-md-entities-core`
- **拥有目录**：
  - `server/Admin.Server/Features/MasterData/Entities/**`
  - `server/Admin.Server/Features/MasterData/Guards/**`
  - `server/Admin.Server/Features/MasterData/Queries/**`
  - `server/Admin.Server/Features/MasterData/MasterDataSceneDefaultResolver.cs`
  - `server/Admin.Server/Features/MasterData/MasterDataParamDefinitionProvider.cs`
  - `server/Admin.Tests/Unit/MasterData/MasterDataDomainTests.cs`
- **交付内容**：
  - 全部 `md_*`/`qm_*` SugarTable 实体定义（含索引/唯一约束与系统列对齐）
  - `IMaterialControlTypeChangeGuard`、`ILocationFreezeChecker`、`IMasterDataExternalReferenceChecker`、`MasterDataReferenceGuard`
  - 查询服务（§9.2 单位换算优先级与精度舍入；§9.3 场景默认库位按优先级解析并跳过停用/冻结库位；BOM DFS 环路检测）
  - `MasterDataSceneDefaultResolver`（实现 `ISceneDefaultResolver`）
  - `MasterDataParamDefinitionProvider`（注册 §9.8 全部 8 项参数）
  - TDD 单元测试 `MasterDataDomainTests.cs`

### Wave 6A-2（并行）：`wp6-be-md-sources-a` & `wp6-be-md-sources-b`
- **`wp6-be-md-sources-a`**：
  - `server/Admin.Server/Features/MasterData/SystemBinding/Core/**`（9 个系统绑定数据源与写入器：`md_material` 含 5 明细页签与 `control_type` 变更守卫、`md_material_category` 树形、`md_uom`、`md_uom_conversion`、`md_warehouse` 不启用库位时自动生成 `DEFAULT` 库位、`md_location`、`md_partner` 含 `contacts`、`md_package_spec`、`md_container_type`）
  - `server/Admin.Tests/Integration/MasterDataCoreBindingTests.cs`
- **`wp6-be-md-sources-b`**：
  - `server/Admin.Server/Features/MasterData/SystemBinding/ProdQuality/**`（6 个系统绑定数据源与写入器：`md_operation`、`md_routing`+`steps`、`md_bom`+`lines` 单启用与环路 422 校验、`qm_defect_category`、`qm_defect`、`qm_inspect_item`）
  - `server/Admin.Server/Features/MasterData/MasterDataPageSeeder.cs`（幂等创建“基础数据”菜单及 15 个已发布系统绑定低代码页面）
  - `server/Admin.Server/Features/MasterData/MasterDataServiceExtensions.cs`（程序集扫描注册 `Features.MasterData.SystemBinding` 下的 `ISystemPageSource` / `ISystemPageWriter` 及相关领域服务）
  - `server/Admin.Server/Features/LowCode/Runtime/LowCodeOptionsService.cs`（主数据 lookup 搜索仅返回 `status=1` 启用记录，历史停用 ID 仍可回显标签，支持往来类型等过滤参数）
  - `server/Admin.Server/Features/LowCode/Runtime/LowCodeImportService.cs`（主数据导入事务全部回滚模式，汇总全部行错误）
  - `server/Admin.Tests/Integration/MasterDataBomQualityImportTests.cs`

### Phase 4：主代理集成接线、全量回归与浏览器验收
- 主代理将实体注册到 `DatabaseInitializer.cs`、种子调用注册到 `DatabaseSeeder.cs`、DI 注册到 `Program.cs`。
- `@wp6-verifier` 在独立 worktree 运行完整后端与前端构建/检查/单元测试。
- 重启本地 `Admin.Server` 并通过 `browser` 子代理执行 §16 第 6 期浏览器端到端验收。
