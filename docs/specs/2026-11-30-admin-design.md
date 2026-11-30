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
5. 低代码通用页面：通过配置面板定义“列表页 + 主从表单（支持多张明细表）” → 自动建真实表 → 增删改查、审核、业务操作 → 发布到菜单并受权限控制
6. 打印模板设计与预览（通用模板，传 JSON 数据即可打印；可绑定低代码页面）

不在本期：工作流（多级审批、会签）、静默打印、代码生成器、报表/大屏、移动端。

移动端以后再做，本期只预留扩展点：接口版本（4.6）、按终端区分令牌（4.2）、按终端区分菜单（5）、低代码运行时只依赖与 UI 无关的 PageConfig（7.10）、前端纯逻辑独立存放（9）。移动端技术路线到时再定。

## 2. 技术栈

| 层 | 选型 | 说明 |
|---|---|---|
| 后端 | ASP.NET Core 10（LTS） | 本机 SDK 10.0.402 |
| ORM | SqlSugar | 开发期 SQLite，保持可切换 SQL Server / MySQL / PostgreSQL |
| 认证 | JWT Access Token + Refresh Token | BCrypt 存密码 |
| 后端通用 | Serilog、FluentValidation、Mapster、xUnit + FluentAssertions | |
| 规则引擎（后端） | JsonLogic（json-everything，NuGet `JsonLogic` 6.x） | 与前端共用 JSON Logic 规则 |
| 前端 | React 19、Vite、TypeScript、React Router、Zustand、TanStack Query、axios | 本机 Node 22 |
| UI | shadcn/ui（Radix）+ Tailwind CSS 4、lucide-react 图标、sonner 消息、cmdk 命令搜索 | 组件源码放进项目，可自由修改 |
| 表格 | @tanstack/react-table 9 + @tanstack/react-virtual | 自建 `DataTable` 与 `EditableGrid` |
| 表单 | react-hook-form 7 + zod 4 + @hookform/resolvers | 系统页面与低代码运行时共用 |
| 规则引擎（前端） | json-logic-js 2.x | JSON Logic 参考实现 |
| 拖拽 | @dnd-kit/core 6 + @dnd-kit/sortable | 配置面板中字段、明细表、操作的排序 |
| 打印 | hiprint 0.4（MIT）+ 自建 React 封装 | 不使用 LGPL 的 @sv-print/hiprint |
| 前端测试 | Vitest + Testing Library | |

- 不使用 Formily、designable、antd、ProComponents。
- 新增依赖锁定到发布满 7 天的版本，不使用浮动范围；安装时逐个核对。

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
│  │     ├─ System/             # Auth、Tenants、Orgs、Posts、Users、Roles、Menus、Dicts、SerialRules、Logs
│  │     ├─ LowCode/            # Pages、DataSources、Ddl、Rules、Runtime、Actions、Publish
│  │     └─ Print/              # Templates
│  └─ Admin.Tests/
│     ├─ Unit/
│     └─ Integration/           # WebApplicationFactory + SQLite 内存库
├─ web/
│  └─ src/
│     ├─ app/                   # 路由、布局、全局状态、请求封装
│     ├─ shared/                # 与 UI 无关的纯逻辑：接口类型、请求、权限、PageConfig 模型与校验、规则求值
│     ├─ components/
│     │  ├─ ui/                 # shadcn/ui 组件源码
│     │  └─ common/             # DataTable、EditableGrid、Tree、TreeSelect、Auth 等
│     └─ features/
│        ├─ system/             # org、user、role、menu、dict、serial、log …
│        ├─ lowcode/            # config（配置面板）、runtime（列表页、详情页）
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
| `sys_menu` | ParentId、Type（目录/菜单/按钮）、Title、Path、Component、Icon、PermissionCode、Sort、Visible、KeepAlive、LowCodePageId、Client（Web / Mobile / All，默认 Web） |
| `sys_role_menu` | 关联 |
| `sys_tenant_menu` | 租户可用菜单范围 |
| `sys_field_perm` | RoleId、PageId、FieldPath（`header.amount` / `details.lines.qty`）、Mode（Hidden / ReadOnly / Editable） |
| `sys_dict_type`、`sys_dict_data` | 字典 |
| `sys_serial_rule` | Code、Name、Pattern（如 `CGDD{yyMMdd}{seq:4}`）、ResetBy（Never / Day / Month / Year） |
| `sys_serial_counter` | RuleId、TenantId、Period、Current |
| `sys_refresh_token` | UserId、Client、TokenHash、ExpireAt、RevokedAt、ReplacedBy |

规则：

- 机构移动时同步更新自身及子孙的 TreePath，不允许移动到自己的子孙下；有下级或有用户的机构不能删除。
- 菜单中按钮类型必须有 PermissionCode；同租户内权限码唯一。
- 平台菜单为全局数据，租户通过“租户可用菜单”控制范围（`sys_tenant_menu`），租户管理员只能在该范围内给角色授权。
- 编号生成：按 `规则 + 租户 + 周期` 行锁递增，与单据保存在同一事务；事务回滚则编号不占用。

### 前端权限

- 登录后调用 `/api/v1/auth/me` 获取用户信息、菜单树、权限码；菜单树只包含当前终端可用的菜单（`Client` 为当前终端或 All），权限码不区分终端。
- 菜单树生成动态路由；组件路径映射到 `features/**` 下的懒加载页面，低代码菜单统一映射到运行时页面 `/lc/{pageCode}`。
- `<Auth code="system:user:add">` 组件与 `useAuth()` 控制按钮显隐。前端只负责显隐，后端接口始终校验。

## 6. 日志

| 类型 | 表 | 采集方式 | 内容 |
|---|---|---|---|
| 登录日志 | `sys_log_login` | 认证服务 | 账号、结果、失败原因、IP、UA、时间 |
| 操作日志 | `sys_log_op` | Action 过滤器，处理带 `[OpLog("新增用户")]` 的接口；低代码保存、状态变更、业务操作自动记录 | 模块、动作、URL、请求参数（脱敏）、结果码、耗时、操作人 |
| 异常日志 | `sys_log_ex` | 全局异常中间件 | 异常类型、消息、堆栈、请求信息、TraceId |
| 数据变更日志 | `sys_log_diff` | SqlSugar 差异日志 | 表、主键、操作类型、变更前后字段值 |
| 运行日志 | 文件 | Serilog，按天滚动 | 框架、SQL（仅开发环境） |

- 脱敏：字段名命中 `password|pwd|token|secret` 时替换为 `***`；请求体超过 4 KB 截断。
- 日志写入使用后台队列，不阻塞请求；写入失败只写运行日志，不影响业务。
- 页面：查询、详情、导出；按保留天数清理，需二次确认，且只有平台管理员可操作。

## 7. 低代码通用页面

采用**配置面板**方式：用标签页式的表单定义页面，不提供画布拖拽设计器。一份 PageConfig 驱动列表页和详情页的通用渲染器，不为每个页面生成代码。

### 7.1 存储

| 表 | 关键字段 |
|---|---|
| `lc_page` | Code（唯一，`^[a-z][a-z0-9_]{0,29}$`）、Name、Status（Draft / Published）、DraftJson（PageConfig 草稿）、PublishedVersion、UpdatedAt |
| `lc_page_version` | PageId、Version、ConfigJson（已发布快照）、DdlJson（本次执行的结构变更）、PublishedBy、PublishedAt |
| `lc_table` | PageId、Role（Header / Detail）、Code、PhysicalName（`lc_{page}` / `lc_{page}_{detail}`）、Sort |
| `lc_column` | TableId、Code、DataType、Length、Precision、Scale、Nullable、Unique、Status（Active / Disabled） |
| `lc_datasource` | Code、Name、Type（Sql）、Sql、ParamsJson、ValueField、LabelField、ExtraFieldsJson、MaxRows、Status |
| `lc_user_scheme` | UserId、PageId、Name、ConditionsJson、IsDefault |
| `lc_user_columns` | UserId、PageId、TableCode、ColumnsJson（显示、顺序、宽度、固定） |

`lc_table` / `lc_column` 记录物理结构的当前状态，用于计算 DDL 差异；页面行为全部以 `lc_page_version.ConfigJson` 为准。

### 7.2 PageConfig 模型

```ts
interface PageConfig {
  basic: {
    code: string; name: string
    layout: 'single' | 'masterDetail'
    audit: 'none' | 'confirmAudit'
    openMode: 'drawer' | 'tab'
    drawer?: { placement: 'right' | 'left' | 'top' | 'bottom'; size: number }  // 百分比
    description?: string
  }
  header: { columns: 1 | 2 | 3 | 4; groups?: Group[]; fields: Field[] }
  details: DetailTable[]            // layout = masterDetail 时 1..N 张
  actions: { builtin: BuiltinActions; custom: CustomAction[] }
  prints: { templateCode: string; isDefault: boolean }[]
  rules: Rule[]
  menu: { parentId: number; icon?: string; sort: number; client: 'Web' | 'Mobile' | 'All' }
}

interface Field {
  code: string; label: string
  dataType: 'string' | 'text' | 'int' | 'decimal' | 'date' | 'datetime' | 'bool'
  length?: number; precision?: number; scale?: number
  control: 'input' | 'textarea' | 'int' | 'decimal' | 'money' | 'date' | 'datetime' | 'switch'
         | 'select' | 'multiSelect' | 'radio' | 'lookup' | 'serial' | 'currentUser' | 'currentOrg'
  required?: boolean; unique?: boolean; help?: string
  default?: { type: 'const' | 'today' | 'now' | 'currentUser' | 'currentOrg' | 'serial'; value?: unknown }
  source?: DataSourceRef            // select / multiSelect / radio / lookup
  form?: { span?: number; group?: string; readonlyWhen?: JsonLogic; hiddenWhen?: JsonLogic }
  list?: { show: boolean; width?: number; sortable?: boolean; quickFilter?: boolean
           condition?: boolean; columnFilter?: boolean; summary?: 'sum' | 'avg' | 'count' }
}

interface DetailTable {
  code: string; title: string; fields: Field[]
  minRows?: number; allowAdd: boolean; allowDelete: boolean
  uniqueBy?: string[]               // 行唯一键，例如 ['material_code']
}

type DataSourceRef =
  | { type: 'dict'; dictCode: string }
  | { type: 'options'; options: { value: string; label: string }[] }
  | { type: 'page'; pageCode: string; valueField: string; labelField: string; fill?: FillMap }
  | { type: 'entity'; entity: 'user' | 'org' | 'post'; fill?: FillMap }
  | { type: 'sql'; datasourceCode: string; params?: Record<string, string>; fill?: FillMap }
type FillMap = Record<string /* 本页字段 */, string /* 来源字段 */>
```

- 发布时自动添加系统列：`id`、`tenant_id`、`org_id`、审计字段、`is_deleted`；启用审核时再加 `doc_status`、`confirmed_by/at`、`audited_by/at`；明细表加 `header_id` 和 `sort`。
- 保留字段名：上述系统列不能作为字段编码。
- `validateConfig(config) → errors[]`（位于 `shared/`，前后端规则一致，后端独立实现并以后端为准）：编码格式、同表编码唯一、保留字冲突、数据类型与控件匹配、选择类控件必须有数据源、decimal 精度范围、明细表至少 1 张（主从布局时）、规则引用的字段存在。

### 7.3 配置面板

位于“系统管理 → 通用界面配置”。左侧是页面列表，可以按编码或名称搜索、按状态筛选。点击后打开编辑抽屉，顶部显示发布状态和保存按钮，下设页签：

| 页签 | 内容 |
|---|---|
| 基本信息 | 编码（发布后只读）、名称、布局、审核流程、详情页打开方式、抽屉位置与尺寸、说明 |
| 单头（N） | 栅格列数、分组；字段列表可拖动排序，每行显示编码、名称、类型、控件、必填和列表显示；点击字段在右侧编辑属性，属性分为“数据 / 表单 / 列表”三组 |
| 单身（N） | 明细表列表可拖动排序；选中一张表后编辑它的字段（同单头）和行规则 |
| 操作（N） | 内置操作的开关；自定义操作的列表与属性（见 7.7） |
| 打印 | 绑定打印模板，设置默认模板 |
| 校验规则（N） | 规则列表（见 7.5） |
| 菜单与权限 | 父菜单、图标、排序、终端；自动生成的权限码只读展示；字段权限矩阵（角色 × 字段） |
| 预览 | 用示例数据渲染列表页和详情页，可选择角色查看字段权限效果 |

- 保存只写草稿，不影响运行中的页面；“发布”见 7.6。
- 页签标题上的数字是该页签内的条目数，例如“单头（8）”。
- 字段编码可由名称自动生成建议值（拼音首字母），用户可修改。

### 7.4 数据源

| 类型 | 说明 |
|---|---|
| 字典 | `sys_dict_data` |
| 固定选项 | 写在字段配置中 |
| 其他页面 | 选择另一个已发布页面的单头记录；`fill` 把来源字段带入本页字段，例如选供应商后带出名称和联系人 |
| 系统实体 | 用户、机构、岗位，遵守当前用户的数据权限 |
| SQL | 引用 `lc_datasource`，见下文 |

**SQL 数据源**（首版即提供，限制如下）：

- 只有平台超级管理员可以新增或修改 SQL 数据源；租户管理员只能在页面中引用它们。
- 保存时校验：只允许单条 `SELECT` / `WITH` 语句；禁止分号、注释和写操作关键字；SQL 中必须包含 `@tenant_id` 参数，执行时由后端注入当前租户。
- 参数只能来自白名单：`@tenant_id`、`@user_id`、`@org_id`、`@keyword`，以及配置中声明、并在本页存在的字段。全部参数化执行。
- 执行时外包分页（最多 `MaxRows` 行，默认 200）和 5 秒超时，并在只读事务中执行，结束后回滚。
- 可以配置独立的只读数据库连接 `LowCode:SqlDataSourceConnection`；生产环境建议配置。
- 每次修改记操作日志，执行失败记异常日志。

### 7.5 规则（JSON Logic）

所有条件和公式都用 JSON Logic 表达，前端用 json-logic-js 实时求值，后端用 JsonLogic（.NET）在保存时重新求值。

| 规则类型 | 例子 | 前端 | 后端 |
|---|---|---|---|
| 计算 `compute` | 明细 `amount = qty × price`；单头 `amount = sum(lines.amount)` | 输入时实时计算 | 保存时重算，以后端结果为准 |
| 校验 `validate` | `delivery_date >= order_date`；明细 `qty > 0` | 提交前提示 | 保存时校验，失败返回字段错误 |
| 只读、隐藏条件 | `doc_status >= 1` 时只读 | 渲染时求值 | 保存时忽略只读字段 |

```ts
interface Rule {
  id: string; type: 'compute' | 'validate'
  scope: 'header' | { detail: string }   // 明细规则按行求值
  target?: string                          // compute 的目标字段
  logic: JsonLogic
  message?: string                         // validate 失败提示
  trigger?: 'save' | 'change'
}
```

- 自定义运算：`round(x, n)`、`sum(detailCode.field)`、`count(detailCode)`、`today()`。前后端各注册一份，用共享的测试用例保证结果一致。
- 精度：JS 使用浮点数，.NET 使用 decimal。计算结果统一按目标字段的 `scale` 四舍五入；最终入库值以后端为准。
- 计算按依赖顺序执行，出现循环依赖时发布失败。
- 配置面板提供可视化的条件编辑器（字段 / 运算符 / 值，支持且、或分组）和公式编辑器（字段、四则运算、函数）；高级模式可以直接编辑 JSON。

### 7.6 发布

1. 后端重新执行 `validateConfig`，计算与当前物理结构的差异：
   - 新增表、新增字段、加长字段、可空化：直接执行。
   - 改类型、缩短长度、改为非空、删除字段、删除明细表：判为**有损变更**，返回清单，需用户二次确认。
   - 删除字段或明细表默认只把列或表标为 Disabled，物理结构保留。
2. 通过 SqlSugar `DbMaintenance` 执行 DDL。SQLite 不支持的改列操作，按“建新表 → 复制数据 → 删旧表 → 重命名”实现。
3. 写入 `lc_page_version`，版本号加 1，更新 `lc_table` / `lc_column`。
4. 首次发布时在指定父菜单下创建菜单，并按启用的操作生成按钮权限码（见 7.7），授予租户管理员角色；再次发布时同步菜单标题、图标和权限码的增减。
5. 结构变更失败时整体回滚，草稿保留，错误写异常日志。

### 7.7 操作

**内置操作**及权限码：

| 操作 | 权限码 | 默认可用状态（启用审核时） |
|---|---|---|
| 查看、刷新、导出 | `lc:{code}:view`、`lc:{code}:export` | 任意 |
| 新增 | `lc:{code}:add` | — |
| 编辑、删除 | `lc:{code}:edit`、`lc:{code}:delete` | 待确认 |
| 确认 / 取消确认 | `lc:{code}:confirm` | 待确认 → 已确认 / 已确认 → 待确认 |
| 审核 / 反审核 | `lc:{code}:audit` | 已确认 → 已审核 / 已审核 → 已确认 |
| 打印 | `lc:{code}:print` | 任意 |

**自定义业务操作**：

```ts
interface CustomAction {
  code: string; label: string
  position: ('listToolbar' | 'row' | 'detailToolbar')[]
  confirmText?: string
  visibleWhen?: JsonLogic             // 例如只在已审核时显示
  handler: string                     // 只能从已注册的后端处理器中选
  multiple: boolean                   // 是否支持批量勾选
}
```

权限码为 `lc:{code}:action:{actionCode}`。在列表工具栏和详情工具栏中，自定义操作统一收进“业务操作”下拉菜单。

### 7.8 后端扩展

```csharp
public interface IPageHandler                 // [PageHandler("purchase_order")] 注册
{
    Task BeforeSaveAsync(PageContext ctx);      // 可修改数据或抛出 BizException
    Task AfterSaveAsync(PageContext ctx);
    Task OnStatusChangingAsync(PageContext ctx, DocStatus from, DocStatus to);
    Task BeforeDeleteAsync(PageContext ctx);
}

public interface IPageAction                  // [PageAction("purchase_order", "close")] 注册
{
    Task<ActionResult> ExecuteAsync(PageContext ctx, IReadOnlyList<long> ids);
}
```

- 启动时扫描并注册处理器；配置面板通过接口获取已注册的处理器列表，配置中不能写任意代码。
- 处理器与单据保存、状态变更在同一事务中执行；处理器抛出异常则整体回滚。

### 7.9 运行时页面

**列表页**：

- 页头：页面名称、条数、已选条数；审核流程提示（例如“确认 → 审核”）。
- 工具栏：刷新、新增、编辑、删除、打印（选模板）、确认 / 审核下拉、业务操作下拉；右侧是列设置和“显示系统字段”开关。
- 查询方案：默认方案、日期快捷方案（今天 / 本周 / 本月，作用于第一个日期类条件字段）、用户自存方案（`lc_user_scheme`）。
- 快速过滤与条件：字段 + 运算符（包含 / 等于 / 不等于 / 区间 / 大于 / 小于 / 为空）+ 值；可添加多个条件（“且”关系），可保存为方案或重置。
- 表格：行号、勾选、可展开行（以页签展示各明细表的行）、列头排序和列头过滤、固定列、列宽拖动、状态标签、按状态和权限显示的行操作。
- 底部：本页合计、全部合计（后端按配置的 `summary` 计算）、分页（15 / 30 / 50 / 100 条每页）。
- 列设置（显示、顺序、宽度、固定）按用户保存到 `lc_user_columns`。

**详情页**（按配置在抽屉或页签中打开）：

- 工具栏：返回列表、保存、删除、打印下拉、确认 / 审核下拉、业务操作下拉。
- 单头卡片：标题、编辑 / 新增标记、状态标签、最后修改人和时间、字段数；字段按栅格和分组排列，编号字段在新增时提示“保存后自动生成”。
- 单身：多张明细表显示为页签，页签标题带行数；每张表有新增行、删除选中、行内编辑（`EditableGrid`，支持键盘上下左右移动）、合计行；计算公式实时生效。
- 保存：单头和所有明细一次提交；明细按 `id` 区分新增、修改、删除；有未保存修改时离开页面需确认。

### 7.10 运行时接口

| 接口 | 权限码 | 说明 |
|---|---|---|
| `GET /api/v1/lc/{code}/meta` | `view` | 已发布的 PageConfig（与 UI 无关，Web 和以后的移动端共用）、当前用户的字段权限和操作权限 |
| `POST /api/v1/lc/{code}/page` | `view` | 条件只允许配置为可过滤的字段；排序只允许可排序字段；返回合计 |
| `GET /api/v1/lc/{code}/{id}` | `view` | 单头 + 全部明细 |
| `POST /api/v1/lc/{code}` | `add` | 新增主从 |
| `PUT /api/v1/lc/{code}/{id}` | `edit` | 修改主从；带版本号做乐观并发控制 |
| `DELETE /api/v1/lc/{code}` | `delete` | 批量软删除，主从同时 |
| `POST /api/v1/lc/{code}/status` | `confirm` / `audit` | `{ ids, to }`，按状态流转规则校验 |
| `POST /api/v1/lc/{code}/actions/{action}` | `action:{action}` | 执行自定义业务操作 |
| `POST /api/v1/lc/{code}/export` | `export` | 按当前条件导出 |
| `POST /api/v1/lc/options` | 引用页面的 `view` | 数据源查询（字典、页面、实体、SQL），带关键字和分页 |

- 主从写入、编号生成、状态变更和处理器在同一事务内完成。
- 表名、字段名只取自已发布的元数据，不使用前端传入的标识符；所有值参数化。
- 多租户、数据权限对低代码表同样生效。
- 写入时依次执行：类型转换 → 字段校验（必填、长度、精度、唯一、数据源值存在）→ 计算规则 → 校验规则 → 处理器；任一步失败返回字段错误列表。
- 低代码数据的变更写 `sys_log_diff`。

### 7.11 字段权限

- 在“菜单与权限”页签或角色管理中，为每个页面逐字段（含明细列）设置 Hidden / ReadOnly / Editable，默认 Editable。
- 多角色时取最宽松的级别（Editable > ReadOnly > Hidden）。
- 后端：查询、导出、打印数据都去掉 Hidden 字段；保存时忽略 Hidden 和 ReadOnly 字段，新增时这些字段取默认值；计算规则的目标字段即使对用户只读也照常由后端计算。
- 前端：Hidden 字段不显示、列表不出现该列；ReadOnly 字段显示但不可编辑。

## 8. 打印设计与预览

### 8.1 数据

`print_template`：Code、Name、PaperType（A4 / A5 / Custom）、Width、Height、Orientation、TemplateJson（hiprint）、SampleDataJson、FieldsJson（可选字段清单，供设计器下拉选择）、LowCodePageId（可空）、Status。

权限码：`print:template:view|add|edit|delete`。

### 8.2 设计页

- React 组件 `<PrintDesigner>` 在 `useEffect` 中创建 hiprint 实例并挂载到容器，卸载时销毁；hiprint 依赖 jQuery 和全局 DOM，只在设计页和预览弹窗中使用。
- 左侧元素：文本、长文本、图片、条形码、二维码、表格、横线、竖线、矩形。
- 右侧属性：hiprint 自带的属性面板。
- 字段来源：FieldsJson；绑定低代码页面时，从 PageConfig 自动生成单头字段和每张明细表的表格列。
- 工具栏：纸张设置、缩放、预览（使用示例数据）、保存、导入 / 导出模板 JSON。

### 8.3 使用

- 前端封装 `printService.preview(templateCode, data | data[])` 和 `printService.print(...)`；传数组时批量生成，每条数据一份。
- 表格元素绑定数组字段，超出页高时自动分页，表头重复。
- 预览弹窗提供打印和导出 PDF（浏览器打印另存为 PDF）。
- 低代码页面的“打印”：后端按字段权限组装 `{ ...header, [detailCode]: rows[] }`，前端选择模板后预览。

## 9. 前端结构与约定

- 布局：自建 AppShell——左侧可折叠菜单（shadcn Sidebar）、顶部栏（菜单与功能搜索 `cmdk`、连接状态、版本号、主题切换、全屏、用户菜单）、多页签栏（可关闭、右键关闭其他、刷新当前）、面包屑；支持亮 / 暗主题。
- 通用组件：`DataTable`（服务端分页、排序、列头过滤、列设置、合计行、展开行、虚拟滚动）、`EditableGrid`（行内编辑明细）、`Tree` / `TreeSelect`、`DateRangePicker`、`Lookup`（弹窗选择）、`ConfirmDialog`。这些属于 UI 层，基于 shadcn/ui 与 TanStack Table 自建。
- 请求：axios 拦截器统一处理 401（静默刷新令牌后重试，失败回到登录页）、403、业务错误提示（sonner）。
- 数据：TanStack Query 负责服务端数据缓存，Zustand 只保存会话、权限、页签、界面状态。
- 表单：react-hook-form + zod；低代码运行时根据 PageConfig 动态生成 zod schema，明细表使用 `useFieldArray`。
- 契约：后端 Swagger 生成 OpenAPI，前端用 openapi-typescript 生成类型（脚本 `npm run gen:api`）。
- 纯逻辑放在 `web/src/shared/`：接口类型、请求封装、权限判断、PageConfig 类型与 `validateConfig`、JSON Logic 自定义运算与求值、编码建议。这里不引用 React DOM、组件库和浏览器 API，以后可以整体抽成共享包给移动端使用。
- 页面只保留帮助操作和理解数据的信息；业务规则通过控件、校验、提交确认和失败反馈体现。

## 10. 测试策略

先写失败测试再实现（TDD）的关键逻辑：

- 权限过滤器：有码 / 无码 / 未登录 / 超级管理员。`/auth/me` 按终端过滤菜单。
- 租户过滤：跨租户查询、插入自动赋值、平台表不受影响。
- 数据权限：5 种范围及多角色并集。
- 令牌：刷新轮换、复用检测、吊销；按终端吊销不影响其他终端；单终端单会话开关。
- 编号规则：周期重置、并发生成不重号、事务回滚不占号。
- 低代码配置：`validateConfig`（前后端各一套，共用 JSON 测试用例）；DDL 差异分类。
- 规则：一份共享的 JSON 用例集（输入数据、规则、期望结果）同时在 Vitest 和 xUnit 中运行，覆盖四则运算、`round`、`sum`、比较、空值和小数精度。
- 运行时：主从事务保存及回滚；明细增改删；乐观并发冲突；状态流转的合法与非法路径；处理器异常回滚；条件和排序字段白名单。
- SQL 数据源：拒绝多语句、写操作、缺少 `@tenant_id`；未声明参数被拒绝；行数上限和超时生效；跨租户数据不可见。
- 字段权限：读取裁剪、写入忽略、导出和打印同样裁剪。
- 打印：数据组装（主从数据 → 模板数据）。

集成测试使用 WebApplicationFactory + SQLite 内存库，每个用例独立数据库。

## 11. 分期与验收

| 期 | 内容 | 验收标准 |
|---|---|---|
| 1 | 仓库骨架、AppShell 与通用组件（DataTable、Tree、TreeSelect）、认证、租户、机构 / 岗位 / 用户 / 角色 / 菜单、按钮与接口权限、数据权限、字典 | 两个租户数据互不可见；不同数据范围的角色看到的用户列表符合预期；无权限接口返回 403、按钮不显示 |
| 2 | 登录、操作、异常、数据变更日志及页面；编号规则 | 四类日志可查询；敏感字段已脱敏；日志写入失败不影响业务；并发生成编号不重复 |
| 3 | 低代码基础：配置面板（基本信息、单头、单身、菜单）、发布与 DDL、列表页与详情页、多明细表、字典 / 固定选项 / 页面 / 实体数据源、`EditableGrid` | 配置“采购订单（单头 + 采购明细 + 付款计划）”并发布后菜单出现，可增删改查；多张明细表增改删正确；保存失败时主从都回滚；有损变更需确认 |
| 4 | 低代码进阶：JSON Logic 规则、审核流程、内置与自定义操作及处理器、SQL 数据源、查询方案、列设置、合计、导出、字段权限 | 金额自动计算且前后端一致；待确认 → 已确认 → 已审核流转正确，非法流转被拒绝；SQL 数据源无法跨租户、无法执行写操作；同一页面在不同角色下字段分别为隐藏 / 只读 / 可编辑，导出和打印同样生效 |
| 5 | 打印设计与预览，绑定低代码页面 | 设计模板并绑定采购订单；勾选多张单据批量预览；多张明细表都能打印，明细超页自动分页且表头重复 |

每期结束时：后端 `dotnet test` 通过，前端 `npm run lint`、`npm run test`、`npm run build` 通过，并手工走一遍验收场景。

## 12. 风险与应对

| 风险 | 应对 |
|---|---|
| shadcn/ui 缺少后台常用组件（树选择、可编辑表格、日期区间） | 第 1 期先做 DataTable、Tree、TreeSelect，第 3 期做 EditableGrid；都基于 Radix 与 TanStack Table，统一放在 `components/common/` |
| JSON Logic 前后端结果不一致（浮点与 decimal、空值处理） | 自定义运算两端各实现一份；共享 JSON 用例同时跑 Vitest 和 xUnit；结果按字段精度取整；入库值以后端为准 |
| SQL 数据源的安全风险 | 只有平台超级管理员可配置；语法与关键字校验、强制 `@tenant_id`、参数白名单、只读事务、超时和行数上限；生产环境配置只读连接。关键字校验不能覆盖所有情况，主要防线是配置权限和只读连接 |
| SQLite 改列能力有限 | DDL 执行器按数据库类型实现策略；集成测试覆盖 SQLite，其他数据库在切换时补测 |
| hiprint 依赖 jQuery、操作全局 DOM | 只在设计页和预览弹窗中按需加载，组件卸载时销毁，避免与 React 渲染冲突 |
| 动态表与 SqlSugar 全局过滤器的结合 | 第 3 期开始时先做一次验证：动态表查询能否应用租户和数据权限过滤，不行就在动态查询构造器里显式拼接条件 |
| 低代码范围大 | 拆为第 3、4 两期；第 3 期只做能跑通主从增删改查的最小闭环，规则、审核、操作、SQL 数据源放到第 4 期 |
