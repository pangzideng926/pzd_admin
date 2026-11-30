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
6. 单据流转（借鉴 WMS / MES / QMS）：拉单、下推、自动推单、剩余数量控制、来源单进度回写、上查下查
7. 打印模板设计与预览（通用模板，传 JSON 数据即可打印；可绑定低代码页面）

不在本期：工作流（多级审批、会签）、库存过账（只预留扩展，见 7.14）、静默打印、代码生成器、报表/大屏、移动端。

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
│  │     ├─ LowCode/            # Pages、DataSources、Ddl、Rules、Runtime、Actions、Publish、Pipeline、Transitions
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
│        ├─ lowcode/            # config（配置面板）、runtime（列表页、详情页）、transitions（单据流转）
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

- 权限码格式为 `{模块}:{资源}:{动作}`，低代码页面为 `lc:{页面编码}:{动作}`。动作来自固定的**动作字典**（`sys_action`），共 9 个：

  | 动作 | 名称 | 含义 |
  |---|---|---|
  | `select` | 查询 | 菜单可见、可打开列表和详情 |
  | `create` | 新增 | |
  | `update` | 修改 | |
  | `delete` | 删除 | |
  | `import` | 导入 | |
  | `export` | 导出 | |
  | `audit` | 审核 | 确认、审核共用 |
  | `unaudit` | 反审核 | 取消确认、反审核共用 |
  | `other` | 更多功能 | 打印、下推及其余业务操作的总开关 |

- 角色授权界面是“菜单 × 9 个动作”的矩阵。某个操作需要单独授权时，配置为独立权限（低代码见 7.7 的 `standalone`），生成 `lc:{页面编码}:action:{操作编码}`，在矩阵中多出一列；动作字典本身是数据，需要时可以增加动作。
- 接口标注 `[Permission("system:user:create")]`；未标注的接口默认只要求登录，`[AllowAnonymous]` 显式放行。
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

### 4.7 Outbox

- 需要在事务提交后执行的异步副作用（自动推单、待办通知等）写入 `sys_outbox`（Type、PayloadJson、TenantId、Status、Attempts、NextRetryAt、Error），与业务数据在同一个事务里写入。
- 后台服务（`BackgroundService`）轮询投递，按租户上下文执行；失败按指数退避重试，最多 5 次，之后标记为失败，在“系统管理 → 后台消息”页面查看并手动重试。
- 消费方必须幂等（例如自动推单的 `lc_push_log`，见 7.12）。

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
| `sys_field_perm` | RoleId、PageId、FieldPath（`head.amount` / `details.lines.qty`）、Mode（Hidden / ReadOnly / Editable） |
| `sys_dict_type`、`sys_dict_data` | 字典 |
| `sys_serial_rule` | Code、Name、Pattern（如 `CGDD{yyMMdd}{seq:4}`）、ResetBy（Never / Day / Month / Year） |
| `sys_serial_counter` | RuleId、TenantId、Period、Current |
| `sys_refresh_token` | UserId、Client、TokenHash、ExpireAt、RevokedAt、ReplacedBy |
| `sys_action` | Code、Name、Sort（动作字典，见 4.3） |
| `sys_todo` | UserId 或 RoleId、Title、Content、LinkPage、LinkId、Status（Open / Done）、SourceType |

规则：

- 机构移动时同步更新自身及子孙的 TreePath，不允许移动到自己的子孙下；有下级或有用户的机构不能删除。
- 菜单中按钮类型必须有 PermissionCode；同租户内权限码唯一。
- 平台菜单为全局数据，租户通过“租户可用菜单”控制范围（`sys_tenant_menu`），租户管理员只能在该范围内给角色授权。
- 编号生成：按 `规则 + 租户 + 周期` 行锁递增，与单据保存在同一事务；事务回滚则编号不占用。细节见 7.15。
- 待办：顶部栏显示未完成待办数量（轮询），点击后打开关联的单据；单据处理完成后由生成方关闭待办。

### 前端权限

- 登录后调用 `/api/v1/auth/me` 获取用户信息、菜单树、权限码；菜单树只包含当前终端可用的菜单（`Client` 为当前终端或 All），权限码不区分终端。
- 菜单树生成动态路由；组件路径映射到 `features/**` 下的懒加载页面，低代码菜单统一映射到运行时页面 `/lc/{pageCode}`。
- `<Auth code="system:user:create">` 组件与 `useAuth()` 控制按钮显隐。前端只负责显隐，后端接口始终校验。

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
| `lc_transition` | Code、Name、SourcePage、TargetPage、ConfigJson（TransitionRule）、Enabled |
| `lc_doc_link` | FromPage、FromId、FromLineId、ToPage、ToId、ToLineId、Qty、RuleCode、Action、IsActive |
| `lc_push_log` | RuleCode、SourceId、SourceLineId、Event（唯一键）、Status（Success / Draft / Failed）、TargetId、Error |
| `lc_command_request` | IdempotencyKey（唯一）、UserId、ResultJson、ExpireAt |

`lc_table` / `lc_column` 记录物理结构的当前状态，用于计算 DDL 差异；页面行为全部以 `lc_page_version.ConfigJson` 为准。

### 7.2 PageConfig 模型

```ts
interface PageConfig {
  basic: {
    code: string; name: string
    category: 'master' | 'source' | 'business' | 'quality'   // 单据身份，见 7.12
    layout: 'single' | 'masterDetail'
    audit: 'none' | 'confirmAudit'
    openMode: 'drawer' | 'tab'
    drawer?: { placement: 'right' | 'left' | 'top' | 'bottom'; size: number }  // 百分比
    description?: string
  }
  header: { columns: 1 | 2 | 3 | 4; groups?: Group[]; fields: Field[] }
  details: DetailTable[]            // layout = masterDetail 时 1..N 张
  actions: PageAction[]             // 见 7.7，内置操作也是其中的条目
  prints: { templateCode: string; isDefault: boolean }[]
  rules: Rule[]
  menu: { parentId: number; icon?: string; sort: number; client: 'Web' | 'Mobile' | 'All' }
  posting?: unknown                 // 预留：库存过账声明，见 7.14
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
  form?: { span?: number; group?: string; readonly?: boolean; readonlyWhen?: JsonLogic; hiddenWhen?: JsonLogic }
  slot?: string                     // 明细数值字段的数量槽，例如 plan / done / ok / ng，见 7.12
  list?: { show: boolean; width?: number; sortable?: boolean; quickFilter?: boolean
           condition?: boolean; columnFilter?: boolean; summary?: 'sum' | 'avg' | 'count' }
}

interface DetailTable {
  code: string; title: string; fields: Field[]
  minRows?: number; allowAdd: boolean; allowDelete: boolean
  uniqueBy?: string[]               // 行唯一键，例如 ['material_code']
  blankRow?: boolean                // 新增时默认一行空行，默认 true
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
| 基本信息 | 编码（发布后只读）、名称、单据身份、布局、审核流程、详情页打开方式、抽屉位置与尺寸、说明 |
| 单头（N） | 栅格列数、分组；字段列表可拖动排序，每行显示编码、名称、类型、控件、必填和列表显示；点击字段在右侧编辑属性，属性分为“数据 / 表单 / 列表”三组 |
| 单身（N） | 明细表列表可拖动排序；选中一张表后编辑它的字段（同单头）和行规则 |
| 操作（N） | 操作列表（内置与自定义），可拖动排序；编辑作用范围、处理器、显示和可用条件、确认文字、是否独立授权（见 7.7） |
| 流转 | 只读展示以本页为来源或目标的流转规则，可跳转到“单据流转”配置（见 7.12） |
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
| 校验 `validate` | `delivery_date >= order_date`；明细 `qty > 0` | 提交前提示 | 按阶段校验；指定了 `field` 的返回 400 字段错误，未指定的返回 422 |
| 只读、隐藏条件 | `doc_status >= 1` 时只读 | 渲染时求值 | 配置只读照常保存（见 7.11） |

```ts
interface Rule {
  id: string; type: 'compute' | 'validate'
  scope: 'header' | { detail: string }   // 明细规则按行求值
  target?: string                          // compute 的目标字段
  field?: string                           // validate 失败时定位的字段
  logic: JsonLogic
  message?: string                         // validate 失败提示
  trigger?: 'change' | 'save'              // compute 的计算时机
  stages?: ('save' | 'confirm' | 'audit' | 'unaudit' | 'delete' | 'action')[]  // validate 生效的阶段，默认 save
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
4. 首次发布时在指定父菜单下创建菜单，生成 `lc:{code}:{动作}` 权限码（9 个动作）以及独立授权操作的权限码（见 7.7），授予租户管理员角色；再次发布时同步菜单标题、图标和独立权限码的增减。权限码失效时保留已有授权记录，便于追溯。
5. 结构变更失败时整体回滚，草稿保留，错误写异常日志。

### 7.7 操作

**权限动作**统一使用 4.3 的动作字典。界面动作与权限动作的对应：

| 界面动作 | 权限动作 |
|---|---|
| 查看、刷新、上查下查 | `select` |
| 新增、拉单新增 | `create` |
| 编辑、删除 | `update`、`delete` |
| 导入、导出 | `import`、`export` |
| 确认、审核 | `audit` |
| 取消确认、反审核 | `unaudit` |
| 打印、下推、自定义业务操作 | `other` |

**操作模型**：工具栏按钮、行按钮、批量按钮、详情工具栏按钮和“业务操作”下拉里的项都是同一种配置，区别只在作用范围和处理器。内置操作在新建页面时预置成默认条目，同样可以调整顺序、改名、停用。

```ts
interface PageAction {
  code: string; label: string; sort: number
  scope: 'toolbar' | 'row' | 'batch' | 'detailToolbar'
  handler:
    | 'builtin.new' | 'builtin.edit' | 'builtin.view' | 'builtin.delete'
    | 'builtin.export' | 'builtin.import' | 'builtin.print' | 'builtin.trace'
    | 'builtin.flow.confirm' | 'builtin.flow.unconfirm' | 'builtin.flow.audit' | 'builtin.flow.unaudit'
    | 'openPage'                    // 打开另一个通用页面的新建抽屉并预填
    | 'convert'                     // 按流转规则在服务端生成下游单据（7.12）
    | `plugin.${string}`            // 已注册的后端操作（7.8）
  permission?: 'select'|'create'|'update'|'delete'|'import'|'export'|'audit'|'unaudit'|'other'  // 默认按 handler 推导
  standalone?: boolean              // true：额外生成独立权限码 lc:{page}:action:{code}，授权矩阵中单独一列
  targetPage?: string               // openPage / convert
  transitionRule?: string           // convert 使用的流转规则
  fieldMap?: FieldMap               // openPage 的预填映射，支持常量；明细写作 details.{code}[*].{field}
  params?: Record<string, unknown>  // 传给插件
  visibleWhen?: JsonLogic           // 不满足时不显示
  enabledWhen?: JsonLogic           // 不满足时置灰
  disabledReason?: string           // 置灰时悬停显示的原因
  confirmText?: string; icon?: string; style?: 'primary' | 'default' | 'danger'
}
```

- **权限判断**：`standalone = false` 时判定 `lc:{page}:{permission}`；`standalone = true` 时还要求持有 `lc:{page}:action:{code}`。
- **按钮三道判断**（前端）：没有权限 → 不显示；`visibleWhen` 不成立或操作已停用 → 不显示；`enabledWhen` 不成立 → 置灰，悬停显示 `disabledReason`。
- **服务端执行顺序**（前端只决定显不显示，不决定能不能执行）：操作存在且启用 → 作用范围与选中数量匹配 → 逐单求值 `enabledWhen` → 权限 → 插件白名单 → 进入命令管线（7.13）→ 写操作日志。
- **批量执行**：逐单独立事务，返回 `{ succeeded: [{ id, docNo }], failed: [{ id, docNo, reason }] }`，前端汇总显示成功和失败的条数及原因。
- **openPage**：打开目标页面（必须已发布）的新建抽屉，按 `fieldMap` 把当前单据的值预填进去。保存时走目标页面自己的校验和权限；保存成功后写一条单据关联（`lc_doc_link`，见 7.12），之后可以在两边上查下查。
- **convert**：在服务端按流转规则生成下游单据，返回新单据的 id，前端随后打开它。

### 7.8 后端扩展

```csharp
public interface IPageHandler                 // [PageHandler("purchase_order")] 注册
{
    Task<Error?> BeforeSaveAsync(PageContext ctx);                      // 可修改数据或拒绝
    Task AfterSaveAsync(PageContext ctx);
    Task<Error?> BeforeStatusAsync(PageContext ctx, DocStatus from, DocStatus to);
    Task AfterStatusAsync(PageContext ctx, DocStatus from, DocStatus to);
    Task<Error?> BeforeDeleteAsync(PageContext ctx);
}

public interface IPageAction                  // [PageAction("close_order")] 注册
{
    Task<ActionResult> ExecuteAsync(PageContext ctx);                   // 单张执行；批量由框架逐单调用
}
```

- `PageContext` 提供：页面编码、单据当前值（单头和全部明细）、修改前的值、操作人、动作、`params`，以及当前事务的 `IUnitOfWork`。处理器所需的其他服务通过依赖注入获取，必须使用当前事务，不能另开连接。
- 启动时扫描并注册；配置面板通过接口获取已注册的处理器列表，只能选择，不能写代码。
- 处理器在命令管线的固定位置执行（7.13），返回错误或抛出异常都会让整个命令回滚。

### 7.9 运行时页面

**列表页**：

- 页头：页面名称、条数、已选条数；审核流程提示（例如“确认 → 审核”）。
- 工具栏：按操作配置渲染；右侧是列设置和“显示系统字段”开关（默认收起创建人、创建时间、修改人、修改时间四列）。
- 查询方案：默认方案、日期快捷方案（今天 / 本周 / 本月，作用于第一个日期类条件字段）、用户自存方案（`lc_user_scheme`）。
- 快速过滤与条件：字段 + 运算符 + 值；可以添加多个条件（“且”关系），可保存为方案或重置。可用运算符由控件类型决定（文本：包含 / 等于 / 不等于 / 为空；数字：等于 / 区间 / 大于 / 小于；日期：区间 / 等于），字段配置里的运算符只决定默认选中项。
- 表格：行号（按分页连续编号，固定在最左）、勾选、可展开行（展开后用页签展示各明细表的行，默认全部收起）、列头排序和过滤、固定列、列宽拖动、状态标签、按状态和权限显示的行操作。
- 底部：本页合计、全部合计（后端按配置的 `summary` 计算）、分页（15 / 30 / 50 / 100 条每页）。
- 列设置（显示、顺序、宽度、固定）按用户保存到 `lc_user_columns`。
- 页面配置发布后，运行时页面再次进入或窗口重新获得焦点时重新获取元数据，配置变更立即生效。

**详情页**（按配置在抽屉或页签中打开）：

- 工具栏：返回列表、保存、删除、打印下拉、确认 / 审核下拉、业务操作下拉、上查下查。
- 单头卡片：标题、新增 / 编辑标记、状态标签、最后修改人和时间、字段数；字段按栅格和分组排列；配置了编号规则的字段只读，新增时提示“保存后自动生成”。
- 单身：多张明细表显示为页签，页签标题带行数；每张表有新增行、删除选中、行内编辑（`EditableGrid`，支持方向键移动）、合计行；计算公式实时生效。
- 默认空行：新增单据，或编辑一张没有明细的单据时，每张明细表默认有一行空行。空行不算修改（取消时不提示放弃）；**全空的行不提交**，前后端各剔除一次；只读查看时不显示空行。
- 保存：单头和所有明细一次提交；明细按 `id` 区分新增、修改、删除；有未保存修改时离开页面需确认。
- 保存失败：按 7.10 的错误键把错误标在对应的输入框或单元格上；定位不到的进顶部汇总（“有 N 处需要修正”）；用户修改该字段后清除它的提示。422 业务错误只显示消息。

### 7.10 运行时接口

| 接口 | 权限动作 | 说明 |
|---|---|---|
| `GET /api/v1/lc/{code}/meta` | `select` | 已发布的 PageConfig（与 UI 无关，Web 和以后的移动端共用）、当前用户的字段权限和可用操作 |
| `POST /api/v1/lc/{code}/page` | `select` | 结构化条件 `filters[]`、排序、分页；返回合计 |
| `GET /api/v1/lc/{code}/{id}` | `select` | 单头 + 全部明细 |
| `POST /api/v1/lc/{code}` | `create` | 新增主从 |
| `PUT /api/v1/lc/{code}/{id}` | `update` | 修改主从；带版本号做乐观并发控制，冲突返回 409 |
| `DELETE /api/v1/lc/{code}` | `delete` | 批量软删除，单头和明细一起 |
| `POST /api/v1/lc/{code}/{id}/actions/{action}` | 按操作 | 单张执行操作（包括状态流转、下推、插件） |
| `POST /api/v1/lc/{code}/actions/{action}` | 按操作 | 批量执行，`{ ids }`，返回逐单结果 |
| `GET /api/v1/lc/{code}/{id}/trace?direction=up\|down&depth=3` | `select` | 上查下查（7.12） |
| `POST /api/v1/lc/{code}/pull-candidates` | 目标页面的 `create` | 拉单时可选的上游单据行及剩余数量（7.12） |
| `POST /api/v1/lc/{code}/export` | `export` | 按当前条件导出 |
| `POST /api/v1/lc/options` | 引用页面的 `select` | 数据源查询（字典、页面、实体、SQL），带关键字和分页 |

**写入类接口**可以带请求头 `Idempotency-Key`，同一个键在 24 小时内重复提交时，直接返回第一次的结果（7.13）。以后移动端在弱网下重试时必须带这个键。

**筛选规则**：

- 只有配置为可过滤的字段才能作为条件；传了不可过滤的字段返回 400，并说明原因，不静默丢弃。
- 明细字段写作 `{明细编码}.{字段}`，语义是“**至少有一行**满足”（`EXISTS`），不会导致单头重复；同一明细表的多个条件不要求是同一行。
- LIKE 的 `%`、`_`、`\` 先转义；日期区间只给日期时，下界补 `00:00:00`，上界补 `23:59:59`；所有值参数化。

**错误契约**：

| 情况 | HTTP | `data.errors` |
|---|---|---|
| 字段级错误（必填、长度、范围、选项外、未知字段） | 400 | 有 |
| 业务规则不允许（未指定字段的校验规则、状态不允许、处理器拒绝、剩余数量不足、被下游引用） | 422 | 无，只有 `message` |
| 乐观并发冲突 | 409 | 无 |

- 错误键：单头 `head.{字段}`；明细 `details.{明细编码}[{行下标}].{字段}`（行下标是请求中数组的位置，从 0 开始）；筛选 `filters[{i}]`。
- 消息是可以直接显示的中文短句，并带字段中文名，例如“「数量」不能大于 999。”，不出现字段编码。

**写入顺序**见 7.13。表名和字段名只取自已发布的元数据；多租户、数据权限照常生效；变更写 `sys_log_diff`，明细字段的差异键为 `details.{明细编码}.{行号}.{字段}`，中文名显示为“第 N 行 字段名”。

### 7.11 只读与字段权限

**两种只读要分开处理**：

| 来源 | 例子 | 前端 | 后端 |
|---|---|---|---|
| 配置只读（`form.readonly` 或 `readonlyWhen`） | 由弹窗回填的品名、规格；由公式计算的金额 | 控件禁用 | **照常接收并保存**。计算字段以后端重算结果为准；回填字段在保存时按数据源重新取值校验 |
| 权限只读（字段权限 ReadOnly） | 某角色不能改单价 | 控件禁用 | **忽略提交的值**，保留数据库原值；新增时取默认值 |

**字段权限**：

- 在“菜单与权限”页签或角色管理中，为每个页面逐字段（含明细列）设置 Hidden / ReadOnly / Editable，默认 Editable。
- 多角色时取最宽松的级别（Editable > ReadOnly > Hidden）。
- 后端：查询、导出、打印数据都去掉 Hidden 字段；保存时忽略 Hidden 和权限只读字段；计算规则的目标字段即使对用户只读也照常由后端计算。
- 前端：Hidden 字段不显示、列表不出现该列；ReadOnly 字段显示但不可编辑。

### 7.12 单据流转

借鉴 WMS / MES / QMS 的统一流转设计：单据之间的“从哪来、到哪去、数量怎么扣、进度怎么回写”都用声明描述，不在代码里写死。

**单据身份**（`basic.category`，不随流转关系改变）：

| 身份 | 职责 | 例子 |
|---|---|---|
| `master` 主数据 | 被其他单据引用，不参与流转 | 物料、供应商、仓库 |
| `source` 来源单 | 只提供需求行和剩余数量，接收下游的进度回写 | 采购订单、销售订单 |
| `business` 业务单 | 建单、审核、执行的主体 | 送货单、入库单、领料单 |
| `quality` 质检单 | 对上游数量做判定，输出合格 / 不良 / 让步等多个数量 | 来料检验单 |

**数量槽**：明细表中的数值字段可以标记为数量槽（`Field.slot`，例如 `plan` 计划、`done` 完成、`ok` 合格、`ng` 不良、`scrap` 报废、`return` 退回）。流转规则和回写只引用槽，不引用具体字段名。

**流转规则**（`lc_transition`，在“系统管理 → 单据流转”中配置，一条规则就是一条“来源页面 → 目标页面”的连线）：

```ts
interface TransitionRule {
  code: string; name: string; enabled: boolean
  source: { page: string; detail: string; slot: string }   // 从来源单哪张明细的哪个数量槽取数
  target: { page: string; detail: string; slot: string }   // 写入目标单哪张明细的哪个数量槽
  trigger:
    | { mode: 'manualPull' }                                // 在目标单里“选单”拉取
    | { mode: 'convert' }                                   // 在来源单上点“下推”
    | { mode: 'autoPush'; on: 'confirmed' | 'audited' }     // 来源单状态到达时自动生成
  requireSourceStatus: 'confirmed' | 'audited'              // 来源单至少达到的状态
  condition?: JsonLogic                                     // 按来源单头和行求值，例如 ok > 0
  fieldMap: { head: FieldMap; line: FieldMap }              // 目标字段 ← 来源字段或常量
  fill?: Record<string, ('source' | 'targetDefault' | 'const')[]>  // 缺失字段的补齐顺序
  targetStatus: 'draft' | 'confirmed' | 'audited'           // 自动生成后的状态
  onIncomplete: 'fail' | 'draftWithTodo'                    // 字段不齐或校验不过时
  overLimit: { mode: 'forbid' | 'allowPercent'; percent?: number }  // 超出剩余数量时
  writebacks: Writeback[]
}

interface Writeback {
  page: string; detail: string; field: string   // 写回到来源单的哪个字段（例如采购明细的“已入库数量”）
  op: 'add' | 'subtract'                        // 不假设方向，显式声明
  from: string                                  // 目标单的数量槽
  on: 'confirmed' | 'audited'                   // 目标单到达该状态时写回，退回该状态时反向冲回
}
```

**单据关联**（`lc_doc_link`）：

| 字段 | 说明 |
|---|---|
| FromPage、FromId、FromLineId | 来源单及来源行 |
| ToPage、ToId、ToLineId | 目标单及目标行 |
| Qty | 本次占用的数量 |
| RuleCode、Action | 产生关联的规则，以及方式（manualPull / convert / autoPush / openPage） |
| IsActive | 目标行删除或目标单作废时置为无效 |

- **剩余数量** = 来源行该数量槽的值 − 有效关联的数量合计。在命令管线中锁定来源行后计算，并发拉单不会超额；超额按 `overLimit` 处理。
- **拉单**：目标页面新增时，“选单”按钮调用 `pull-candidates`，列出满足状态和条件、剩余数量大于 0 的来源行；用户勾选并修改数量后预填到目标单，保存时写入关联并占用数量。
- **回写**：目标单到达 `on` 状态时，在同一事务内按声明写回来源单；退回该状态（取消确认、反审核）时反向冲回。回写不改变来源单的状态。
- **上游保护**：来源单存在有效的下游关联时，不能取消确认、反审核或删除，提示“已被 N 张下游单据引用”，并可以通过下查找到这些单据。
- **上查下查**：按关联递归查询，默认深度 3，最大 10；结果按页面分组，显示单号、状态、数量，点击打开对应单据。
- **自动推单**：来源单到达触发状态后写入 Outbox（4.7），事务提交后由后台投递执行，**不在来源单的事务里生成下游单据**，下游失败不会回滚来源单。
  - 幂等：执行记录 `lc_push_log` 以“规则 + 来源单 + 来源行 + 触发事件”为唯一键，重复投递不会重复生单。
  - 防循环：投递链路记录深度，超过 5 层停止并记异常日志。
  - 字段不齐或校验不过时：`onIncomplete = draftWithTodo` 时生成草稿单，并给来源单的制单人或配置的角色推送待办（`sys_todo`）；`fail` 时只记录失败，可以在执行记录页面中重试。

### 7.13 命令管线

所有改变低代码数据的入口（保存、删除、状态流转、操作、拉单、下推、自动推单）都经过同一条管线，步骤顺序由框架固定，页面配置和处理器都不能改变顺序：

| 步骤 | 内容 |
|---|---|
| 1 幂等 | 带 `Idempotency-Key` 时查 `lc_command_request`，命中则直接返回第一次的结果 |
| 2 加载与加锁 | 加载单据并锁定；涉及来源行时，按“页面编码 + 行 id”升序加锁，防止死锁；检查乐观并发版本 |
| 3 转换与字段校验 | 类型转换，必填、长度、精度、唯一、数据源值存在 |
| 4 字段权限 | 去掉 Hidden 字段和权限只读字段的提交值 |
| 5 计算规则 | 按依赖顺序计算，结果按精度取整 |
| 6 校验规则 | 按阶段执行：save / confirm / audit / unaudit / delete / action |
| 7 处理器 Before | `IPageHandler.Before*` |
| 8 变更 | 写单头、明细、状态、编号 |
| 9 流转副作用 | 占用或释放剩余数量、写关联、回写来源单、上游保护检查 |
| 10 处理器 After | `IPageHandler.After*`、`IPageAction` |
| 11 日志与 Outbox | 数据变更日志、操作日志、Outbox 消息（自动推单、待办通知） |
| 12 提交与返回 | 提交事务，保存幂等结果；Outbox 在提交后投递 |

步骤 2～11 在同一个事务中执行，任一步失败整体回滚。SQLite 用 `BEGIN IMMEDIATE` 串行化写入，其他数据库用行锁（`SELECT ... FOR UPDATE` / `UPDLOCK`）；锁的实现放在 `Admin.Framework/Persistence`，按数据库类型区分。

### 7.14 库存过账（预留扩展）

本期不实现，只预留配置位置（`PageConfig.posting`），以后作为独立模块实现。设计要点借鉴 WMS：

- **单据名不决定库存方向**：每个业务页面声明 `StockPostingProfile { effect: none | inbound | outbound | transfer; sourceBucket; targetBucket; sign: blue | red }`，库存类别包括可用、待检隔离、委外、在制、报废。流转规则可以对单条连线覆盖。
- **过账与回写互相独立**：库存增减只看过账声明，来源单进度只看回写声明（7.12）。
- 审核时过账，反审核时冲回；任何情况下都不允许负库存（返回 422）；按库存键（物料 + 仓库 + 库位 + 批号 + 类别）排序加锁。
- 账本表 `inv_balance`（余额）和 `inv_ledger`（流水），在命令管线的第 9 步执行。

### 7.15 编号规则细节

- 编号字段的默认值类型为 `serial`，引用 `sys_serial_rule`。
- 取号在命令管线的事务内进行：锁定计数行 → 生成下一个号 → 检查目标字段是否已存在该号，存在则继续往后取（最多 5 次）→ 写回计数。事务回滚时计数一并回滚，不占号。
- 流水号用满（超过位数）时返回 422，并写明规则名称；**绝不写空单号，也不截断**。
- 提交中编号字段的值一律忽略，由服务端生成；编辑时编号不可修改。
- 删除单据不回退计数。

## 8. 打印设计与预览

### 8.1 数据

`print_template`：Code、Name、PaperType（A4 / A5 / Custom）、Width、Height、Orientation、TemplateJson（hiprint）、SampleDataJson、FieldsJson（可选字段清单，供设计器下拉选择）、LowCodePageId（可空）、Status。

权限码：`print:template:select|create|update|delete`。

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
- 运行时：主从事务保存及回滚；明细增改删；全空行不落库；乐观并发冲突；状态流转的合法与非法路径；处理器异常回滚；条件和排序字段白名单；明细条件的 EXISTS 语义与 LIKE 转义；错误键名与 400 / 422 / 409 契约。
- 操作：服务端执行顺序（停用、选中数量、`enabledWhen`、权限、独立权限码）；批量部分成功；openPage 写关联。
- 只读：配置只读字段照常保存；权限只读字段的提交值被忽略。
- 命令管线：同一 `Idempotency-Key` 重复提交返回第一次结果；步骤顺序固定；任一步失败整体回滚。
- 单据流转：剩余数量计算与并发拉单不超额；超额策略；回写在到达状态时写入、退回状态时冲回；来源单被引用时不能反审核或删除；目标单删除后释放数量；自动推单幂等、深度超过 5 层停止、字段不齐时生成草稿和待办且不回滚来源单；上查下查递归深度。
- Outbox：同事务写入；重试与失败标记；消费方幂等。
- SQL 数据源：拒绝多语句、写操作、缺少 `@tenant_id`；未声明参数被拒绝；行数上限和超时生效；跨租户数据不可见。
- 字段权限：读取裁剪、写入忽略、导出和打印同样裁剪。
- 打印：数据组装（主从数据 → 模板数据）。

集成测试使用 WebApplicationFactory + SQLite 内存库，每个用例独立数据库。

## 11. 分期与验收

| 期 | 内容 | 验收标准 |
|---|---|---|
| 1 | 仓库骨架、AppShell 与通用组件（DataTable、Tree、TreeSelect）、认证、租户、机构 / 岗位 / 用户 / 角色 / 菜单、按钮与接口权限、数据权限、字典 | 两个租户数据互不可见；不同数据范围的角色看到的用户列表符合预期；无权限接口返回 403、按钮不显示 |
| 2 | 登录、操作、异常、数据变更日志及页面；编号规则 | 四类日志可查询；敏感字段已脱敏；日志写入失败不影响业务；并发生成编号不重复 |
| 3 | 低代码基础：配置面板（基本信息、单头、单身、菜单）、发布与 DDL、命令管线、列表页与详情页、多明细表、字典 / 固定选项 / 页面 / 实体数据源、`EditableGrid`、错误契约、默认空行 | 用低代码配置“物料、供应商”两个主数据页面和“采购订单（单头 + 采购明细 + 付款计划）”，发布后菜单出现，可增删改查；多张明细表增改删正确；保存失败时主从都回滚，错误标到对应单元格；有损变更需确认 |
| 4 | 低代码进阶：JSON Logic 规则、审核流程、操作模型（内置、openPage、插件）与处理器、SQL 数据源、查询方案、列设置、合计、导出、字段权限与两种只读 | 金额自动计算且前后端一致；待确认 → 已确认 → 已审核流转正确，非法流转被拒绝；按钮按三道判断显示或置灰；SQL 数据源无法跨租户、无法执行写操作；同一页面在不同角色下字段分别为隐藏 / 只读 / 可编辑，导出和打印同样生效 |
| 5 | 打印设计与预览，绑定低代码页面 | 设计模板并绑定采购订单；勾选多张单据批量预览；多张明细表都能打印，明细超页自动分页且表头重复 |
| 6 | 单据流转：流转规则配置、拉单、下推、剩余数量控制、回写、上游保护、上查下查、Outbox、自动推单、待办 | 配置“采购订单 → 到货单 → 来料检验 →（合格）入库单 /（不良）退货单”：到货单拉单时只能拉剩余数量，并发拉单不超额；检验审核后自动生成入库单和退货单，字段不齐时生成草稿并推送待办；入库单审核后采购明细的“已入库数量”增加，反审核后冲回；采购订单被引用时不能反审核；任一单据都能上查下查到整条链路 |
| 后续 | 库存过账（7.14）、工作流、移动端 | 另行设计 |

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
| 低代码范围大 | 拆为第 3、4、6 三期；第 3 期只做能跑通主从增删改查的最小闭环，规则、审核、操作、SQL 数据源放到第 4 期，单据流转放到第 6 期 |
| 自动推单形成级联或循环 | 只在事务提交后经 Outbox 异步执行；执行记录唯一键保证幂等；链路深度超过 5 层停止；规则保存时检测“A → B → A”这类环路并拒绝 |
| 剩余数量并发超额 | 在命令管线中按固定顺序锁定来源行后计算剩余数量；并发拉单有专门的集成测试 |
| SQLite 不支持行锁 | SQLite 用 `BEGIN IMMEDIATE` 串行化写入；切换到其他数据库时用行锁，并补跑并发测试 |
