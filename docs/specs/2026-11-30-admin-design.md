# pzd-admin 后台管理系统设计

日期：2026-11-30
状态：设计已确认，待 Spec 审阅
定位：个人作品，重在完整、可演示、代码可读

## 1. 目标与范围

完成一套前后端分离的后台管理底座，首批能力：

1. 组织（租户、机构、岗位、用户）
2. 权限（菜单 + 按钮 + 接口、数据权限、多租户、字段权限）
3. 菜单管理与动态路由
4. 日志（登录、操作、异常、数据变更、运行日志）
5. 低代码主从表单：设计 → 自动建真实表 → 列表/增删改查 → 发布到菜单并受权限控制
6. 打印模板设计与预览（通用模板，传 JSON 数据即可打印）

不在本期：工作流、静默打印、代码生成器、报表/大屏、移动端。

移动端以后再做，本期只预留扩展点：接口版本（4.6）、按终端区分令牌（4.2）、按终端区分菜单（5）、低代码返回与 UI 无关的 DesignJson（7.4）、前端纯逻辑独立存放（9）。移动端技术路线到时再定。

## 2. 技术栈

| 层 | 选型 | 说明 |
|---|---|---|
| 后端 | ASP.NET Core 10（LTS） | 本机 SDK 10.0.402 |
| ORM | SqlSugar | 开发期 SQLite，保持可切换 SQL Server / MySQL / PostgreSQL |
| 认证 | JWT Access Token + Refresh Token | BCrypt 存密码 |
| 后端通用 | Serilog、FluentValidation、Mapster、xUnit + FluentAssertions | |
| 前端 | React 19、Vite、TypeScript、React Router、Zustand、TanStack Query、axios | 本机 Node 22 |
| UI | antd **5.x**、@ant-design/pro-components 2.x | `@formily/antd-v5` 与 pro-components 的 peer 依赖为 antd ^5，不升级到 antd 6 |
| 低代码渲染 | @formily/core、@formily/react、@formily/antd-v5 | 渲染、校验、联动、子表（ArrayTable） |
| 低代码设计器 | 自建，拖拽用 @dnd-kit/core 6.x + @dnd-kit/sortable | 不使用 designable（停更于 2022，仅支持 React 16/17 + antd 4） |
| 打印 | hiprint 0.4（MIT）+ 自建 React 封装 | 不使用 LGPL 的 @sv-print/hiprint |
| 前端测试 | Vitest + Testing Library | |

新增依赖锁定到发布满 7 天的版本，不使用浮动范围。

## 3. 仓库结构

```
pzd-admin/
├─ server/
│  ├─ Admin.slnx
│  ├─ Admin.Framework/          # 通用能力，不依赖任何业务
│  │  ├─ Auth/                  # JWT、Refresh Token、当前用户、权限过滤器
│  │  ├─ Tenancy/               # 租户上下文与过滤
│  │  ├─ DataScope/             # 数据权限
│  │  ├─ Logging/               # 操作 / 异常日志采集、后台写入队列
│  │  ├─ Persistence/           # SqlSugar 配置、实体基类、审计 AOP
│  │  └─ Web/                   # 统一返回、异常中间件、校验
│  ├─ Admin.Server/             # 宿主 + 业务
│  │  ├─ Program.cs
│  │  └─ Features/
│  │     ├─ System/             # Auth、Tenants、Orgs、Posts、Users、Roles、Menus、Dicts、Logs
│  │     ├─ LowCode/            # Designs、Ddl、Runtime、Publish
│  │     └─ Print/              # Templates
│  └─ Admin.Tests/
│     ├─ Unit/
│     └─ Integration/           # WebApplicationFactory + SQLite 内存库
├─ web/
│  └─ src/
│     ├─ app/                   # 路由、布局、全局状态、请求封装
│     ├─ shared/                # 与 UI 无关的纯逻辑：接口类型、请求、权限、低代码设计模型
│     ├─ components/            # Auth、通用组件
│     └─ features/
│        ├─ system/             # org、user、role、menu、dict、log …
│        ├─ lowcode/            # designer、runtime
│        └─ print/              # designer、preview
└─ docs/
```

- 后端只有两个项目：`Admin.Framework` 提供通用能力，`Admin.Server` 依赖它并承载全部业务；测试集中在 `Admin.Tests`。
- 业务按功能放置：每个功能目录（如 `Features/System/Users/`）内放该功能的实体、DTO、服务和控制器，不按技术层拆分到不同目录。
- 功能之间通过服务接口调用，不直接操作对方的表；`Admin.Framework` 不引用 `Admin.Server`。

## 4. 后端横切机制

### 4.1 实体基类

`EntityBase`：`Id`（雪花 long）、`TenantId`、`CreatedBy`、`CreatedAt`、`UpdatedBy`、`UpdatedAt`、`IsDeleted`。
数据访问时由 SqlSugar AOP 自动填充审计字段；删除默认为软删除。

### 4.2 认证

- 登录返回 Access Token（30 分钟）和 Refresh Token（7 天，存表 `sys_refresh_token`，可吊销）。
- 刷新时轮换 Refresh Token，旧令牌立即失效；令牌复用则吊销该用户全部令牌。
- 登录请求带终端类型 `client`（`web` / `app`，默认 `web`），写入 Access Token 的 `client` 声明和 Refresh Token 记录。刷新、吊销、强制下线都可以按终端单独处理。
- 每个终端是否只允许一处登录由系统配置 `auth.singleSession.{client}` 控制，默认不限制；开启后，同一终端的新登录会吊销该终端已有的令牌。
- 登录失败 5 次锁定 15 分钟。
- 修改密码、禁用用户、强制下线时吊销令牌。

### 4.3 接口权限

- 接口标注 `[Permission("system:user:add")]`；未标注的接口默认只要求登录，`[AllowAnonymous]` 显式放行。
- 授权过滤器读取当前用户权限码集合（按 `用户 + 租户` 缓存）；角色、菜单、用户角色关系变化时清除缓存。
- 超级管理员（平台级）和租户管理员拥有本范围内全部权限码。
- 无权限返回 HTTP 403，统一结构中的 `code = 403`。

### 4.4 多租户

- 字段隔离：所有租户内业务表含 `TenantId`；SqlSugar 全局查询过滤器自动附加 `TenantId = 当前租户`，插入时自动赋值。
- 平台表（`sys_tenant` 等）不带租户过滤。
- 平台超级管理员可切换目标租户，切换后的操作照常记录日志。
- 租户禁用或过期时，该租户用户登录失败、已有令牌失效。

### 4.5 数据权限

角色 `DataScope`：

| 值 | 含义 | 过滤条件 |
|---|---|---|
| All | 全部 | 无 |
| OrgAndChildren | 本部门及下级 | `OrgId IN (本部门及子孙)`，通过 `sys_org.TreePath` 计算 |
| Org | 本部门 | `OrgId = 用户OrgId` |
| Self | 本人 | `CreatedBy = 当前用户` |
| Custom | 自定义 | `OrgId IN (sys_role_org)` |

- 用户有多个角色时取并集；任一角色为 All 则不过滤。
- 实现：需要数据权限的实体实现 `IOrgScoped`（含 `OrgId`），由全局过滤器统一拼接；低代码表一律带 `OrgId`。
- 范围计算结果按用户缓存，与权限码缓存同时失效。

### 4.6 统一返回与异常

- 返回体：`{ code, message, data }`；分页 `data = { items, total, page, pageSize }`。
- `BizException(message, code)` 表示可预期的业务错误；其余异常由全局中间件转为 500，写异常日志，不向前端暴露堆栈。
- 参数校验失败统一返回 400 和字段错误列表。
- 接口路由统一带版本：`/api/v1/...`。已发布的接口出现不兼容变更时新增 `v2`，旧版本保留到移动端旧版本不再使用。

## 5. 组织与权限数据模型

| 表 | 关键字段 |
|---|---|
| `sys_tenant` | Name、Code（唯一）、Status、ExpireAt、AdminUserId |
| `sys_org` | ParentId、Name、Code、Type（公司/部门）、Sort、TreePath（如 `/1/5/9/`）、Status |
| `sys_post` | Name、Code、Sort、Status |
| `sys_user` | Account（租户内唯一）、PasswordHash、Name、OrgId、Phone、Email、Status、IsTenantAdmin、LockoutEnd、FailedCount |
| `sys_user_role`、`sys_user_post` | 关联 |
| `sys_role` | Name、Code、DataScope、Sort、Status |
| `sys_role_org` | 自定义数据范围的部门 |
| `sys_menu` | ParentId、Type（目录/菜单/按钮）、Title、Path、Component、Icon、PermissionCode、Sort、Visible、KeepAlive、LowCodeFormId、Client（Web / Mobile / All，默认 Web） |
| `sys_role_menu` | 关联 |
| `sys_tenant_menu` | 租户可用菜单范围 |
| `sys_field_perm` | RoleId、FormId、FieldPath、Mode（Hidden / ReadOnly / Editable） |
| `sys_dict_type`、`sys_dict_data` | 字典 |
| `sys_refresh_token` | UserId、Client、TokenHash、ExpireAt、RevokedAt、ReplacedBy |

规则：

- 机构移动时同步更新自身及子孙的 TreePath，不允许移动到自己的子孙下；有下级或有用户的机构不能删除。
- 菜单中按钮类型必须有 PermissionCode；同租户内权限码唯一。
- 平台菜单为全局数据，租户通过“租户可用菜单”控制范围（`sys_tenant_menu`），租户管理员只能在该范围内给角色授权。

### 前端权限

- 登录后调用 `/api/v1/auth/me` 获取用户信息、菜单树、权限码；菜单树只包含当前终端可用的菜单（`Client` 为当前终端或 All），权限码不区分终端。
- 菜单树生成动态路由；组件路径映射到 `features/**` 下的懒加载页面，低代码菜单统一映射到运行时页面。
- `<Auth code="system:user:add">` 组件与 `useAuth()` 控制按钮显隐。前端只负责显隐，后端接口始终校验。

## 6. 日志

| 类型 | 表 | 采集方式 | 内容 |
|---|---|---|---|
| 登录日志 | `sys_log_login` | 认证服务 | 账号、结果、失败原因、IP、UA、时间 |
| 操作日志 | `sys_log_op` | Action 过滤器，处理带 `[OpLog("新增用户")]` 的接口 | 模块、动作、URL、请求参数（脱敏）、结果码、耗时、操作人 |
| 异常日志 | `sys_log_ex` | 全局异常中间件 | 异常类型、消息、堆栈、请求信息、TraceId |
| 数据变更日志 | `sys_log_diff` | SqlSugar 差异日志 | 表、主键、操作类型、变更前后字段值 |
| 运行日志 | 文件 | Serilog，按天滚动 | 框架、SQL（仅开发环境） |

- 脱敏：字段名命中 `password|pwd|token|secret` 时替换为 `***`；请求体超过 4 KB 截断。
- 日志写入使用后台队列，不阻塞请求；写入失败只写运行日志，不影响业务。
- 页面：查询、详情、导出；按保留天数清理，需二次确认，且只有平台管理员可操作。

## 7. 低代码主从表单

### 7.1 元数据

| 表 | 关键字段 |
|---|---|
| `lc_form` | Code（唯一，小写字母开头）、Name、Status（Draft / Published）、Version、DesignJson、SchemaJson（Formily）、ListJson（列表配置）、PublishedAt |
| `lc_table` | FormId、Role（Main / Detail）、Code、PhysicalName（`lc_{form}_{table}`）、Name、Sort |
| `lc_column` | TableId、Code、Name、DataType、Length、Precision、Scale、Required、Unique、DefaultValue、DictCode、Status（Active / Disabled） |
| `lc_form_version` | FormId、Version、DesignJson、MetaJson、PublishedBy、PublishedAt |

DataType：`string`、`text`、`int`、`decimal`、`date`、`datetime`、`bool`、`dict`（存字符串编码）。

### 7.2 设计器（自建）

**设计模型（DesignJson）**：设计器只编辑受约束的结构，不直接编辑任意 Formily Schema。

```ts
interface FormDesign {
  layout: { columns: 1 | 2 | 3 | 4; labelWidth: number }
  main: { code: string; name: string; fields: FieldNode[] }
  details: SubTableNode[]            // 0..N 张子表
  sections?: SectionNode[]           // 主表字段分组（卡片）
}
interface FieldNode {
  id: string; code: string; label: string
  widget: 'input' | 'textarea' | 'number' | 'date' | 'datetime' | 'select' | 'radio' | 'checkbox' | 'switch'
  dataType: DataType; length?: number; precision?: number; scale?: number
  required?: boolean; unique?: boolean; defaultValue?: unknown; dictCode?: string
  placeholder?: string; span?: number; sectionId?: string
  list?: { show: boolean; search: boolean; sortable: boolean; width?: number }
}
interface SubTableNode { id: string; code: string; name: string; columns: FieldNode[] }
```

**界面**：

- 左侧：控件面板（字段控件、分组卡片、子表）。
- 中间：画布。主表字段区为栅格排列，可拖动排序和改变跨列；每张子表显示为一张表格，列可拖动排序。
- 右侧：属性面板，编辑选中字段的标签、编码、类型、长度、必填、默认值、字典、列表显示等。
- 顶部：撤销 / 重做（设计器内维护历史栈，最多 50 步）、预览、保存、发布。
- 拖拽使用 @dnd-kit/core + @dnd-kit/sortable。

**编译（纯函数，Vitest 覆盖）**：

- `compileSchema(design) → Formily ISchema`：主表字段生成 FormGrid 布局，子表生成 `ArrayTable`。
- `compileMeta(design) → { tables, columns }`：生成后端元数据。
- `validateDesign(design) → errors[]`：编码格式 `^[a-z][a-z0-9_]{0,29}$`、同表编码唯一、保留字段名（id、tenant_id、org_id 等）冲突、字典字段必须有字典、decimal 精度范围。

**预览**：用编译后的 Schema 渲染表单，可填示例数据并查看提交值。

### 7.3 发布

1. 后端重新校验元数据（不信任前端结果），计算与当前已发布版本的差异：
   - 新增表、新增字段：直接执行。
   - 加长字段、放宽必填：直接执行。
   - 改类型、缩短长度、删除字段、删除子表：判为**有损变更**，返回变更清单，需用户二次确认。
   - 删除字段默认只把列标为 Disabled，物理列保留。
2. 通过 SqlSugar `DbMaintenance`（结构变更）和 `DynamicBuilder`（运行时实体类型）执行 DDL。SQLite 不支持的改列操作，按“建新表 → 复制数据 → 删旧表 → 重命名”实现。
3. 系统列自动添加：`id`、`tenant_id`、`org_id`、审计字段、`is_deleted`；子表额外带 `main_id` 和 `sort`。
4. 写入 `lc_form_version`，版本号加 1。
5. 首次发布时在 `sys_menu` 的指定父菜单下创建菜单，以及按钮权限码 `lc:{code}:view|add|edit|delete|print`，并授予发布者所在的租户管理员角色；再次发布只更新标题。

### 7.4 运行时接口

| 接口 | 权限码 | 说明 |
|---|---|---|
| `GET /api/v1/lowcode/{code}/meta` | `lc:{code}:view` | 返回 DesignJson、SchemaJson、列表配置、当前用户的字段权限。DesignJson 与 UI 库无关，供移动端等其他渲染器使用；SchemaJson 是 Web 端（antd）专用 |
| `POST /api/v1/lowcode/{code}/page` | `lc:{code}:view` | 条件仅允许列表配置中可搜索的字段，排序仅允许可排序字段 |
| `GET /api/v1/lowcode/{code}/{id}` | `lc:{code}:view` | 主表 + 全部子表 |
| `POST /api/v1/lowcode/{code}` | `lc:{code}:add` | 新增主从 |
| `PUT /api/v1/lowcode/{code}/{id}` | `lc:{code}:edit` | 子表按 id 区分新增、修改、删除 |
| `DELETE /api/v1/lowcode/{code}` | `lc:{code}:delete` | 批量软删除，主从同时 |

- 主表与子表在一个事务内写入。
- 表名、字段名只取自元数据，不使用前端传入的标识符；所有值参数化。
- 多租户、数据权限对低代码表同样生效。
- 写入时做类型转换和校验（必填、长度、精度、唯一、字典值存在），失败返回字段错误列表。
- 低代码数据的变更写 `sys_log_diff`。

### 7.5 字段权限

- 在角色管理中，为每个低代码表单逐字段（含子表列）设置 Hidden / ReadOnly / Editable，默认 Editable。
- 多角色时取最宽松的级别（Editable > ReadOnly > Hidden）。
- 后端：查询结果去掉 Hidden 字段；保存时忽略 Hidden 和 ReadOnly 字段，新增时这些字段取默认值。
- 前端：`meta` 接口返回字段权限，渲染时 Hidden 字段不显示、ReadOnly 字段不可编辑，列表中 Hidden 列不显示。

### 7.6 运行时页面

- 列表页：ProTable 根据 ListJson 生成搜索项和列，按权限码显示新增 / 编辑 / 删除 / 打印按钮。
- 编辑页：抽屉或独立页面，用 Formily 渲染 SchemaJson，叠加字段权限。

## 8. 打印设计与预览

### 8.1 数据

`print_template`：Code、Name、PaperType（A4 / A5 / Custom）、Width、Height、Orientation、TemplateJson（hiprint）、SampleDataJson、FieldsJson（可选字段清单，供设计器下拉选择）、LowCodeFormId（可空）、Status。

权限码：`print:template:view|add|edit|delete`。

### 8.2 设计页

- React 组件 `<PrintDesigner>` 在 `useEffect` 中创建 hiprint 实例并挂载到容器，卸载时销毁；hiprint 依赖 jQuery 和全局 DOM，只在设计页和预览弹窗中使用。
- 左侧元素：文本、长文本、图片、条形码、二维码、表格、横线、竖线、矩形。
- 右侧属性：hiprint 自带的属性面板。
- 字段来源：FieldsJson；绑定低代码表单时，从元数据自动生成主表字段和子表字段（表格列）。
- 工具栏：纸张设置、缩放、预览（使用示例数据）、保存、导入 / 导出模板 JSON。

### 8.3 使用

- 前端封装 `printService.preview(templateCode, data | data[])` 和 `printService.print(...)`；传数组时批量生成，每条数据一份。
- 表格元素绑定数组字段，超出页高时自动分页，表头重复。
- 预览弹窗提供打印和导出 PDF（浏览器打印另存为 PDF）。
- 低代码列表的“打印”按钮：选择模板后获取选中单据的主从数据并预览。

## 9. 前端结构与约定

- 布局：ProLayout（侧边菜单、多标签页、面包屑、亮 / 暗主题）。
- 请求：axios 拦截器统一处理 401（静默刷新令牌后重试，失败回到登录页）、403、业务错误提示。
- 数据：TanStack Query 负责服务端数据缓存，Zustand 只保存会话、权限、界面状态。
- 契约：后端 Swagger 生成 OpenAPI，前端用 openapi-typescript 生成类型（脚本 `npm run gen:api`）。
- 纯逻辑放在 `web/src/shared/`：接口类型、请求封装、权限判断、低代码设计模型及 `validateDesign` / `compileMeta`。这里不引用 antd、React DOM 和浏览器 API，以后可以整体抽成共享包给移动端使用。`compileSchema` 生成的是 antd 版 Schema，放在 `features/lowcode/`。
- 页面只保留帮助操作和理解数据的信息；业务规则通过控件、校验、提交确认和失败反馈体现。

## 10. 测试策略

先写失败测试再实现（TDD）的关键逻辑：

- 权限过滤器：有码 / 无码 / 未登录 / 超级管理员。`/auth/me` 按终端过滤菜单。
- 租户过滤：跨租户查询、插入自动赋值、平台表不受影响。
- 数据权限：5 种范围及多角色并集。
- 令牌：刷新轮换、复用检测、吊销；按终端吊销不影响其他终端；单终端单会话开关。
- 低代码：`validateDesign`、`compileSchema`、`compileMeta`（前端）；元数据校验、DDL 差异分类（后端）；主从事务保存及回滚；字段权限的读取裁剪和写入忽略。
- 打印：数据组装（主从数据 → 模板数据）。

集成测试使用 WebApplicationFactory + SQLite 内存库，每个用例独立数据库。

## 11. 分期与验收

| 期 | 内容 | 验收标准 |
|---|---|---|
| 1 | 仓库骨架、认证、租户、机构 / 岗位 / 用户 / 角色 / 菜单、按钮与接口权限、数据权限、字典、前端布局与动态路由 | 两个租户数据互不可见；不同数据范围的角色看到的用户列表符合预期；无权限接口返回 403、按钮不显示 |
| 2 | 登录、操作、异常、数据变更日志及页面 | 四类日志可查询；敏感字段已脱敏；日志写入失败不影响业务 |
| 3 | 低代码设计器、编译、元数据、建表、发布、运行时增删改查、菜单发布 | 设计“采购单 + 采购明细”并发布后菜单出现，可增删改查；子表增删改正确；保存失败时主从都回滚；有损变更需确认 |
| 4 | 字段权限 | 同一表单在不同角色下字段分别为隐藏 / 只读 / 可编辑，前端显示与后端返回、保存一致 |
| 5 | 打印设计与预览 | 设计模板并绑定采购单；勾选多张单据批量预览；明细超页自动分页且表头重复 |

每期结束时：后端 `dotnet test` 通过，前端 `npm run lint`、`npm run test`、`npm run build` 通过，并手工走一遍验收场景。

## 12. 风险与应对

| 风险 | 应对 |
|---|---|
| 自建设计器交互工作量 | 设计模型受约束（栅格 + 子表），第 3 期先做最小可用版本：拖入、排序、属性编辑、预览；分组卡片和撤销重做放在后续迭代 |
| SQLite 改列能力有限 | DDL 执行器按数据库类型实现策略；集成测试覆盖 SQLite，其他数据库在切换时补测 |
| hiprint 依赖 jQuery、操作全局 DOM | 只在设计页和预览弹窗中按需加载，组件卸载时销毁，避免与 React 渲染冲突 |
| antd 5 与后续 antd 6 | 锁定 antd 5.x；等 Formily 和 pro-components 支持 antd 6 后再评估升级 |
| 动态表与 SqlSugar 全局过滤器的结合 | 第 3 期开始时先做一次验证：DynamicBuilder 生成的类型能否应用租户和数据权限过滤，不行就在动态查询构造器里显式拼接条件 |
