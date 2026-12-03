# pzd-admin 后台管理系统设计

日期：2026-11-30（2026-12-03 基于基线 `c0aec6b` 升版）
状态：一期（第 1～13 期底座与 WMS）已验收交付；S1–S9（WMS 增强 + QMS 完整化 + MES）纳入正式产品范围
定位：个人作品，重在完整、可演示、代码可读

## 1. 目标与范围

完成一套前后端分离的后台管理底座，并在其上实现仓储（WMS）、质量（QMS）与按租户可选启用的制造执行（MES）一体化业务。范围：

1. 组织（租户、机构、岗位、用户、按用户分仓权限）
2. 权限（菜单 + 按钮 + 接口、数据权限、多租户、字段权限、租户级 MES 模块裁剪）
3. 菜单管理与动态路由
4. 日志（登录、操作、异常、数据变更、运行日志）与全链路 TraceId
5. 低代码通用页面：通过配置面板定义“列表页 + 主从表单（支持多张明细表）”，支持两种存储方式——自动建表，或绑定系统表（7.1）
6. 单据流转（借鉴 mescloud 的 WMS / MES / QMS 设计）：拉单、下推、自动推单、剩余数量控制、回写、上查下查
7. 打印模板设计与预览，打印请求留痕
8. 基础数据：物料、仓储、往来单位、包装与容器类型、生产基础、质量基础、参数中心（第 9 节）
9. 条码中心：条码生成、条码记录、打印、拆分合并换码作废、容器装拆（第 10 节）
10. 库存中心：现存量、流水、锁定、在途、过账内核、先进先出、盘点冻结、一致性核对、追溯；一期直入直出已落地，S1 起引入可开关的库存预留 `inv_reservation`（第 11 节）
11. 仓储业务流程（WMS）：采购收发、销售收发、其他出入库与报废、调拨移库、盘点（第 12 节），及 S1–S2 增强（库存预留、拣货单、波次、PDA 拣货复核打包、上架策略、补货规则与任务、ABC 循环盘点、库龄/呆滞/收发存汇总报表）
12. PDA 作业：仓储与工位扫码作业（第 13 节）
13. 完整 QMS（S6、S8）：统一检验方案（`qm_inspect_plan`）、抽样引擎（固定 / 百分比 / GB/T 2828.1 AQL 与严宽转移）、IPQC/FQC/OQC 与统一门禁 `IQualityGate`、质量异常单（NC）、CAPA/8D、供应商质量绩效与质量报表
14. MES 生产执行（S3–S5、S7、可选 S9，租户可选）：BOM/工艺路线版本审核、工作中心与班次、工单（`mes_work_order`）与工序展开（`mes_wo_operation`）、生产领料/退料/补料/倒扣料/WIP、派工与报工（`mes_report`）、PDA 工位作业、完工入库、生产谱系追溯（`mes_genealogy`），以及可选 S9（设备台账、点检保养、安灯、简版 OEE）

**已确认的架构原则**：

- Web 端所有页面（基础资料与业务单据）由低代码渲染；条码生成、库存查询、追溯等少数复杂页面手写。
- 与库存、条码相关的表由代码定义，结构固定；低代码页面绑定这些系统表，负责列表、详情、筛选、列设置等显示，允许增加 `ext_` 扩展列。
- 绑定页面上的保存、审核、反审核等写操作委托给领域代码执行，低代码不写库存规则。
- PDA 作业流程手写，调用与 Web 相同的领域命令，两端共用同一套校验和过账逻辑。
- 与库存无关的普通业务页面（台账、申请单、质量异常单等）由低代码自动建表、自动增删改查。

暂不纳入本轮路线图：多级工作流审批/会签引擎、静默打印、代码生成器、复杂 APS 自动排程与大屏组态设计器。

移动端扩展点：接口版本（4.6）、按终端区分令牌（4.2）、按终端区分菜单（5）、低代码运行时只依赖与 UI 无关的 PageConfig（7.10）、前端纯逻辑独立存放（14）。PDA 选用 Capacitor + React 19（13）。

### 1.1 关键架构决策记录（基线 `c0aec6b`，2026-12-03）

| 编号 | 主题 | 决策内容与演进 |
|---|---|---|
| D12 | 通用单据内核 | 所有仓储/生产单据共用单据聚合与命令管线，每种单据类型用 C# `DocTypeDefinition` 声明（12.1）。 |
| #79 *(修订)* | MES 纳入范围与租户裁剪策略 | **原口径**：MES 不在一期范围，仅保留 `md_operation` / `md_routing` / `md_bom` 基础表。<br>**2026-12-03 修订（基线 `c0aec6b`）**：MES（S3–S5、S7 及可选 S9）正式纳入产品范围，但保持**租户可选模块**（默认关闭）。由平台级租户字段 `sys_tenant.enable_mes`（`INTEGER NOT NULL DEFAULT 0`）统一控制菜单树、权限码集合、后端 MES/生产基础 API、PDA 入口及单据类型的整体裁剪；对未开启 MES 的纯 WMS 租户零影响、不增加操作负担。 |
| D80 | 库存预留参数化兼容 | S1 引入 `inv_reservation` 后可用量定义为 `可用 = 在库 − 锁定 − 预留`；支持通过参数中心关闭预留，关闭时保持一期简化直入直出路径（11.2）。 |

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
│  │     ├─ System/             # Auth、Tenants、Orgs、Posts、Users、Roles、Menus、Dicts、SerialRules、Logs、Tasks、Files、Params
│  │     ├─ LowCode/            # Pages、SystemSources、DataSources、Ddl、Rules、Runtime、Actions、Publish、Pipeline、Transitions、Holds
│  │     ├─ Print/              # Templates、Requests
│  │     ├─ MasterData/         # Materials、Uoms、Warehouses、Partners、Packaging、Production、Quality
│  │     ├─ Barcode/            # Generate、Barcodes、Containers、Scan
│  │     ├─ Inventory/          # Balances、Ledger、Locks、Execution、Transit、Posting、Fifo、Freeze、Consistency、Trace
│  │     ├─ Documents/          # 通用单据内核 + 各流程单据类型声明（Purchase、Sales、Misc、Transfer、Stocktake）
│  │     └─ Pda/                # PDA 接口（薄层，调用领域命令）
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
│        ├─ print/              # designer、preview
│        ├─ barcode/            # 条码生成、条码记录、容器（手写页面）
│        └─ inventory/          # 现存量、流水、锁定、越序记录、一致性核对、追溯（手写页面）
├─ pda/                         # PDA 应用（技术栈在 PDA 期确定）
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

- 需要在事务提交后执行的异步副作用（自动推单、任务通知等）写入 `sys_outbox`（Type、PayloadJson、TenantId、Status、Attempts、NextRetryAt、Error），与业务数据在同一个事务里写入。
- 后台服务（`BackgroundService`）轮询投递，按租户上下文执行；失败按指数退避重试，最多 5 次，之后标记为失败，在“系统管理 → 后台消息”页面查看并手动重试。
- 消费方必须幂等（例如自动推单的 `lc_push_log`，见 7.12）。

### 4.8 TraceId

- 每个请求生成 TraceId（有 W3C `traceparent` 时沿用），响应头返回 `X-Trace-Id`；错误响应体带 `traceId`。
- 操作日志、异常日志、运行日志、Outbox 消息、过账记录都带 TraceId；Outbox 投递时沿用产生消息的 TraceId，便于串起“审核 → 自动推单 → 下游单据”整条链路。

### 4.9 文件中心

- `IFileStorage` 抽象，默认本地磁盘存储（按 `tenant/{tid}/yyyy/MM/` 分目录），以后可以扩展为对象存储（引入时再列方案）。
- `sys_file`（Name、Ext、Size、Sha256、StorageKey、ContentType、UploadedBy）、`sys_file_bind`（FileId、BizType、BizId、FieldCode）。
- 上传限制文件类型白名单和大小（默认 20 MB）；下载时校验对所绑定业务记录的 `select` 权限。
- 低代码字段控件 `attachment` 使用文件中心；SOP、图纸等业务文件同样以绑定方式挂到物料、工序等记录上。

### 4.10 参数中心

- `sys_param_def`：Key、Name、Module、ValueType、DefaultValue、Scopes（允许覆盖的维度及优先级，例如 `["material", "partner", "category", "warehouse", "global"]`）、Description。参数定义由代码注册，页面不能新增定义。
- `sys_param_value`：Key、ScopeType、ScopeId、Value、UpdatedBy、UpdatedAt。
- `IParamResolver.Get<T>(key, context)`：按定义的维度优先级逐个查找，**细的优先**；物料分类沿分类树向上查找；都没有时取全局值，再没有取默认值。结果缓存，修改时失效，修改写操作日志。
- 命令管线在加载阶段对本次用到的参数取一次快照（7.13），同一命令内参数不变。
- 页面：按模块分组的参数列表；点击参数查看并维护各维度的覆盖值。

### 4.11 后台作业

用内置 `BackgroundService` + `PeriodicTimer` 实现内部周期作业，不引入调度框架：Outbox 投递、任务超时提醒与升级（5）、定时触发的流转规则（7.12）、幂等记录清理、库存一致性核对（11.3）。作业按租户依次执行，单个租户失败不影响其他租户，执行结果写运行日志。

## 5. 组织与权限数据模型

| 表 | 关键字段 |
|---|---|
| `sys_tenant` | Name、Code（唯一）、Status、EnableMes（默认 0，租户级 MES 模块总开关）、ExpireAt、AdminUserId |
| `sys_org` | ParentId、Name、Code、Type（公司/部门）、Sort、TreePath（如 `/1/5/9/`）、Status |
| `sys_post` | Name、Code、Sort、Status |
| `sys_user` | Account（租户内唯一）、PasswordHash、Name、OrgId、Phone、Email、Status、IsTenantAdmin、LockoutEnd、FailedCount |
| `sys_user_role`、`sys_user_post`、`sys_user_warehouse` | 角色、岗位与按用户分仓权限关联 |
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
| `sys_task` | Type、Title、Content、LinkPage、LinkId、AssigneeType（User / Role / Group）、AssigneeId、Status（Open / InProgress / Done / Closed / Cancelled）、DueAt、EscalationLevel、SourceType、SourceId、ReporterId、RequireReporterConfirm |
| `sys_task_group`、`sys_task_group_member` | 处理组及成员 |
| `sys_task_escalation` | TaskType、Level、AfterMinutes、ToGroupId（超时未处理时升级到哪个组） |
| `sys_task_log` | TaskId、Action（Create / Assign / Start / Complete / Confirm / Reject / Escalate / Remind）、Note、OperatorId、At |

规则：

- 机构移动时同步更新自身及子孙的 TreePath，不允许移动到自己的子孙下；有下级或有用户的机构不能删除。
- 菜单中按钮类型必须有 PermissionCode；同租户内权限码唯一。
- 平台菜单为全局数据，租户通过“租户可用菜单”控制范围（`sys_tenant_menu`），租户管理员只能在该范围内给角色授权。
- 编号生成：按 `规则 + 租户 + 周期` 行锁递增，与单据保存在同一事务；事务回滚则编号不占用。细节见 7.15。
- 任务（借鉴 MES 异常报警的处理流）：任务可以指派给人、角色或处理组；组内成员认领后开始处理；完成后，若要求提报人确认，由提报人确认才关闭，提报人可以退回。
- 超时：到 `DueAt` 仍未完成时提醒接收人并抄送其主管；按 `sys_task_escalation` 的时间逐级升级、转给更高一级的处理组。由后台作业（4.11）扫描。
- 顶部栏显示“我的任务”数量（轮询），点击打开任务列表，任务可以直接跳到关联的单据。系统生成的任务（自动推单降级、待检验等）在关联单据处理完成后由生成方自动关闭。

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

### 7.1 存储方式与元数据

**两种存储方式**（`basic.storage`）：

| 方式 | 用途 | 表结构 | 写入 |
|---|---|---|---|
| `auto` 自动建表 | 与库存无关的普通页面：台账、申请单、质量异常单、自定义资料 | 发布时按配置建表或改表（7.6） | 低代码命令管线（7.13） |
| `system` 绑定系统表 | 基础数据（9）、条码（10）、库存（11）、仓储单据（12） | 由代码定义并通过迁移脚本维护；系统字段的类型、长度、必填由代码决定 | 委托给领域写入适配器 `ISystemPageWriter`，在同一个命令管线和事务中执行 |

**系统数据源注册**：每个可绑定的系统实体实现 `ISystemPageSource`，声明：编码（如 `md_material`、`doc_purchase_receipt`）、单头表和明细表、字段元数据（编码、名称、类型、是否可编辑、是否必填）、可用操作（保存、删除、审核、反审核、关闭、业务动作）、状态字段、允许过滤和排序的字段。配置面板只能从已注册的数据源中选择。

**绑定系统表时配置面板能做的事**：

- 选择显示哪些字段、标签、布局、分组、列表配置、查询方案、打印、菜单、字段权限——这些都可以配置。
- 不能修改系统字段的类型和长度；不能把代码规定为必填的字段改成非必填。
- 可以增加扩展字段：发布时在系统表上加 `ext_{编码}` 列（7.6 的 DDL 规则同样适用）。领域代码不读扩展列；扩展列在领域写入完成后、同一事务内保存。
- 校验规则：可以增加界面级的补充校验，但**只在 Web 页面生效**；所有终端都必须遵守的规则写在领域门禁里（12.1）。计算规则只能写到扩展字段。
- 操作：只能在数据源声明的操作中选择、排序、改名、配置显示和可用条件。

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
| `lc_hold` | PageCode、RecordId、Reason、HeldBy、HeldAt、ReleasedBy、ReleasedAt、ResultNote（7.17） |
| `lc_revoke_log` | PageCode、RecordId、LineId、Reason、ReversalJson、OperatorId、At（7.7 撤销明细） |
| `lc_opinion` | PageCode、RecordId、Action（Reject / Close / Reopen / Override）、Opinion、OperatorId、At |

`lc_table` / `lc_column` 记录物理结构的当前状态，用于计算 DDL 差异；页面行为全部以 `lc_page_version.ConfigJson` 为准。

### 7.2 PageConfig 模型

```ts
interface PageConfig {
  basic: {
    code: string; name: string
    category: 'master' | 'source' | 'business' | 'quality'   // 单据身份，见 7.12
    storage: 'auto' | 'system'
    systemSource?: string             // storage = system 时绑定的系统数据源编码
    layout: 'single' | 'masterDetail'
    audit: 'none' | 'confirmAudit'
    autoAudit?: boolean | { param: string }   // 保存即审核；可以绑定参数中心的参数
    openMode: 'drawer' | 'tab'
    drawer?: { placement: 'right' | 'left' | 'top' | 'bottom'; size: number }  // 百分比
    progress?: { done: JsonLogic }    // 完工判定公式，见 7.12 执行进度
    description?: string
  }
  header: { columns: 1 | 2 | 3 | 4; groups?: Group[]; fields: Field[] }
  details: DetailTable[]            // layout = masterDetail 时 1..N 张
  statusFields?: StatusField[]      // 自定义业务状态，见 7.16
  actions: PageAction[]             // 见 7.7，内置操作也是其中的条目
  prints: { templateCode: string; isDefault: boolean }[]
  rules: Rule[]
  menu: { parentId: number; icon?: string; sort: number; client: 'Web' | 'Mobile' | 'All' }
}

interface Field {
  code: string; label: string
  dataType: 'string' | 'text' | 'int' | 'decimal' | 'date' | 'datetime' | 'bool'
  length?: number; precision?: number; scale?: number
  control: 'input' | 'textarea' | 'int' | 'decimal' | 'money' | 'date' | 'datetime' | 'switch'
         | 'select' | 'multiSelect' | 'radio' | 'lookup' | 'serial' | 'currentUser' | 'currentOrg' | 'attachment'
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
  kind?: 'edit' | 'record'          // record：执行记录表，只能由操作追加，见 7.18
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

- 发布时自动添加系统列：`id`、`tenant_id`、`org_id`、审计字段、`is_deleted`、`version`（乐观并发）；明细表加 `header_id` 和 `sort`。
- 启用审核或参与流转时再加：
  - `doc_status`：0 待确认 / 1 已确认 / 2 已审核 / 3 已关闭（只管“能不能改、能不能执行”），以及 `confirmed_by/at`、`audited_by/at`、`closed_by/at`；
  - `progress`：单头和明细行都有，0 未执行 / 1 部分执行 / 2 已执行（只管“执行到哪”，见 7.12）。
  - 两者互相独立，不合成一个“万能状态”；质量结论、生产状态等其他维度用自定义业务状态（7.16）或普通字段表达。
- 未启用审核的页面 `doc_status` 固定为 0，可以随时修改和删除。
- 保留字段名：上述系统列不能作为字段编码。
- `validateConfig(config) → errors[]`（位于 `shared/`，前后端规则一致，后端独立实现并以后端为准）：编码格式、同表编码唯一、保留字冲突、数据类型与控件匹配、选择类控件必须有数据源、decimal 精度范围、明细表至少 1 张（主从布局时）、规则引用的字段存在。

### 7.3 配置面板

位于“系统管理 → 通用界面配置”。左侧是页面列表，可以按编码或名称搜索、按状态筛选。点击后打开编辑抽屉，顶部显示发布状态和保存按钮，下设页签：

| 页签 | 内容 |
|---|---|
| 基本信息 | 编码（发布后只读）、名称、单据身份、存储方式与绑定的系统数据源（发布后只读）、布局、审核流程、保存即审核、完工判定公式、详情页打开方式、抽屉位置与尺寸、说明 |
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
  id: string; type: 'compute' | 'validate' | 'requireLinked'
  scope: 'header' | { detail: string }   // 明细规则按行求值
  target?: string                          // compute 的目标字段
  field?: string                           // validate 失败时定位的字段
  logic: JsonLogic                         // compute 的公式；validate / requireLinked 的生效条件
  level?: 'error' | 'warn'                 // warn：提示后允许用户确认继续
  message?: string                         // 失败提示
  trigger?: 'change' | 'save'              // compute 的计算时机
  stages?: ('save' | 'confirm' | 'audit' | 'unaudit' | 'delete' | 'action')[]  // 生效阶段，默认 save
  linked?: { page: string; status: 'confirmed' | 'audited'; direction: 'up' | 'down' }  // requireLinked 用
}
```

**规则里可用的数据**：

| 变量 | 含义 |
|---|---|
| `head.*`、`line.*` | 本单单头、当前明细行 |
| `ref.{字段}.*` | 弹窗选择字段所引用记录的字段，例如 `ref.material_id.inspect_mode`、`ref.material_id.control_type`；只能访问数据源声明的字段，后端按需加载 |
| `param.{key}` | 参数中心的值，按当前行的物料、往来单位、仓库等维度解析（4.10） |
| `user.*`、`today` | 当前用户、当天日期 |

例如“物料管控类型为批号时批号必填”写作 `ref.material_id.control_type == 'lot'` 时校验 `line.lot_no` 非空。

**提示级规则**（`level = 'warn'`，借鉴“严格卡控拦截、未开启只提示”）：前端弹出确认框，用户确认后带上 `acknowledgedWarnings: [ruleId]` 重新提交；后端校验这些提示确实被确认过，并写入操作日志。

**必须存在关联单**（`requireLinked`，借鉴 QMS“阻断下游”）：条件成立时，要求本单（或本行）存在指定页面、指定状态的关联单据，否则拒绝。例如“物料检验方式为严控时，入库行必须关联已审核的检验单”。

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
6. 绑定系统表的页面：只对 `ext_` 扩展列执行第 1、2 步；系统列不做任何 DDL。发布时校验所选字段、操作、状态字段都在数据源声明范围内。

### 7.7 操作

**权限动作**统一使用 4.3 的动作字典。界面动作与权限动作的对应：

| 界面动作 | 权限动作 |
|---|---|
| 查看、刷新、上查下查 | `select` |
| 新增、拉单新增 | `create` |
| 编辑、删除 | `update`、`delete` |
| 导入、导出 | `import`、`export` |
| 确认、审核、驳回、关闭、重新打开 | `audit` |
| 取消确认、反审核、撤销明细 | `unaudit` |
| 打印、下推、挂起、解除挂起、自定义业务操作 | `other` |

**操作模型**：工具栏按钮、行按钮、批量按钮、详情工具栏按钮和“业务操作”下拉里的项都是同一种配置，区别只在作用范围和处理器。内置操作在新建页面时预置成默认条目，同样可以调整顺序、改名、停用。

```ts
interface PageAction {
  code: string; label: string; sort: number
  scope: 'toolbar' | 'row' | 'batch' | 'detailToolbar'
  handler:
    | 'builtin.new' | 'builtin.edit' | 'builtin.view' | 'builtin.delete'
    | 'builtin.export' | 'builtin.import' | 'builtin.print' | 'builtin.trace'
    | 'builtin.flow.confirm' | 'builtin.flow.unconfirm' | 'builtin.flow.audit' | 'builtin.flow.unaudit'
    | 'builtin.flow.reject' | 'builtin.flow.close' | 'builtin.flow.reopen'
    | 'builtin.revokeLine'          // 撤销明细：按原记录反向冲回
    | 'builtin.hold' | 'builtin.release'   // 挂起与解除挂起，见 7.17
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

**状态类内置操作**：

| 操作 | 允许的状态 | 结果 | 要求 |
|---|---|---|---|
| 确认 / 取消确认 | 待确认 ↔ 已确认 | 改 `doc_status` | 取消确认前做上游保护检查（7.12） |
| 审核 / 反审核 | 已确认 ↔ 已审核 | 改 `doc_status`，触发回写、过账等副作用 | 反审核前做上游保护检查 |
| 驳回 | 已确认 | 回到待确认；**驳回不是一种状态** | 必填驳回意见，写入 `lc_opinion` |
| 关闭 | 已审核 | 已关闭；剩余数量不再可拉 | 必填原因；所有行都已执行时自动关闭，无需操作 |
| 重新打开 | 已关闭（手动关闭的） | 回到已审核 | 必填原因 |
| 撤销明细 | 已审核单据上已执行的行 | 按原记录写反向记录，冲回该行的回写、关联数量和过账；行的执行数量回到 0 | 必填原因，写入 `lc_revoke_log`；冲回会导致负数或超出可撤销量时拒绝 |

未启用审核的页面只有关闭、重新打开、挂起类操作。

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

借鉴 mescloud 的 WMS / MES / QMS 统一流转设计：单据之间“从哪来、到哪去、数量怎么扣、进度怎么回写”都用声明描述，不在代码里写死。自动建表页面和系统单据（12）使用同一套规则；系统单据的生单、回写由领域命令执行，同样经过领域门禁。

**单据身份**（`basic.category`，不随流转关系改变）：

| 身份 | 职责 | 例子 |
|---|---|---|
| `master` 主数据 | 被其他单据引用，不参与流转 | 物料、往来单位、仓库 |
| `source` 来源单 | 只提供需求行和剩余数量，接收下游的进度回写 | 采购订单、销售订单 |
| `business` 业务单 | 建单、审核、执行的主体 | 暂收单、入库单、发货单 |
| `quality` 质检单 | 对上游数量做判定，输出合格 / 不良 / 让步等多个数量 | 来料检验单 |

**数量槽**：明细表的数值字段可以标记为数量槽（`Field.slot`，例如 `plan` 计划、`done` 已执行、`ok` 合格、`ng` 不良、`scrap` 报废、`returned` 已退）。流转规则和回写只引用槽，不引用具体字段名。

- **每个槽只有一个写入方**（借鉴 MES“数量只在一处结算”）：槽的写入方声明为某条回写、某个操作或某张记录表的汇总（7.18），其他来源的写入一律拒绝；表单上的槽字段只读。
- 数量一律按库存单位（物料的库存单位）计；明细行使用其他单位时，按物料单位换算（9.2）折算后写入槽，换算不到时拒绝。

**流转规则**（`lc_transition`，在“系统管理 → 单据流转”中配置，一条规则就是一条“来源页面 → 目标页面”的连线）：

```ts
interface TransitionRule {
  code: string; name: string; enabled: boolean
  sources: { page: string; detail: string }[]               // 允许的来源；一张目标单可以引用多张来源单
  target: { page: string; detail: string; slot: string }    // 写入目标单哪张明细的哪个数量槽
  remaining: { plus: string[]; minus: string[] }            // 来源行剩余数量公式，见下文
  limits?: { page: string; detail: string; plus: string[]; minus: string[]; via: 'source' | `origin:${string}` }[]  // 额外上限，取最小值
  pool?: string                                             // 共享余量组：同组规则共用来源行的剩余数量
  trigger:
    | { mode: 'manualPull' }                                // 在目标单里“选单”拉取
    | { mode: 'convert' }                                   // 在来源单上点“下推”
    | { mode: 'autoPush'; on: 'confirmed' | 'audited' }     // 来源单到达状态时自动生成
    | { mode: 'schedule'; dateField: string; afterDays: number }  // 按时间触发，例如入库满 N 天
  requireSourceStatus: 'confirmed' | 'audited'
  condition?: JsonLogic                                     // 按来源单头、行、ref、param 求值
  fieldMap: { head: FieldMap; line: FieldMap }              // 目标字段 ← 来源字段或常量
  fill?: Record<string, ('source' | 'sceneDefault' | 'targetDefault' | 'const')[]>  // 缺失字段的补齐顺序
  targetStatus: 'draft' | 'confirmed' | 'audited'           // 自动生成后的状态
  onIncomplete: 'fail' | 'draftWithTask'                    // 字段不齐或校验不过时
  overLimit:
    | { mode: 'forbid' }
    | { mode: 'allowPercent'; percent: number | { param: string } }   // 比例可取自参数中心，例如物料超收比例
    | { mode: 'split'; toPage: string }                              // 超出部分拆到另一种单据，例如超领单
  overrideWithReason?: boolean                              // 允许有独立权限的人填写原因后超额放行
  sourceRequired?: boolean                                  // 目标单必须有来源；否则标记为无源单，审核需独立权限
  maxTimes?: number                                         // 同一来源行最多触发几次，例如最多复检 3 次
  supersede?: boolean                                       // 同一来源行再次触发时，旧的目标单标为“已被替代”，只认最新一张
  writebacks: Writeback[]
}

interface Writeback {
  page: string; detail: string; field: string   // 写回到哪个页面的哪个字段，例如采购明细的“已入库数量”
  via: 'source' | `origin:${string}`            // 直接来源行，或沿关联链向上找到该页面的行
  op: 'add' | 'subtract' | 'set'                // 不假设方向，显式声明；set 用于复检结论回写原单
  from: string                                  // 目标单的数量槽或字段
  on: 'saved' | 'confirmed' | 'audited'         // 目标单到达该状态时写回，退回该状态时反向冲回
}
```

**剩余数量**：

- 来源行剩余数量 = Σ`plus` 槽 − Σ`minus` 槽 − 有效关联的数量合计（下称“关联数量”，这是单据之间的数量控制，与库存无关）。例如生产领料“可领 = 需求 − 已领 + 已退”，销售发货“可发 = 订单数 − 已发 + 已退”。
- **待审核的目标单也计入关联数量**：目标单保存时就写入关联；目标行删除、目标单作废或驳回后删除时释放（借鉴 WMS BR-04）。
- 有 `limits` 时取所有上限的最小值。例如检验入库可入数 = min（检验单合格数 − 检验单已入，暂收行暂收数 − 暂收行已入）。
- 有 `pool` 时，同组规则合并计算关联数量。例如同一行暂收的“检验入库”和“暂收入库”两个出口共用一份余量，避免重复入库。
- 在命令管线中锁定来源行后计算，并发拉单不会超额。余量不足时的提示要具体：“第 2 行剩余可收 30，已被张三于 14:05 的 RK2611300012 引用 50”。
- 超额按 `overLimit` 处理；`overrideWithReason` 开启时，持有该规则独立权限（`lc:{目标页面}:action:override`）的用户可以填写原因放行，原因写入 `lc_opinion` 和操作日志。

**拉单、下推与合并**：

- 目标页面新增时，“选单”按钮调用 `pull-candidates`，列出满足状态和条件、剩余数量大于 0 的来源行，可以**跨多张来源单多选**；用户填写本次总数量时，按选择顺序依次分摊到各来源行。
- 下推在来源单上发起，按规则在服务端生成目标单。
- `sourceRequired` 开启且没有来源时，目标单标记 `no_source = 1`（列表显示“无源”标签，可以筛选）；审核需要独立权限 `lc:{页面}:action:audit_no_source`。

**回写**：

- 目标单到达 `on` 状态时，在同一事务内按声明写回；退回该状态（取消确认、反审核、撤销明细）时按原记录反向冲回。回写不改变来源单的 `doc_status`。
- `via: origin:{页面}` 沿关联链向上找到指定页面的行，例如入库单审核时同时回写暂收行、送货单行、采购订单行的已入数量。
- **防重复累计**：每次回写以“目标行 + 规则 + 命令”为唯一键记录，同一回写不会执行两次；多条规则写同一个字段时，以该字段所在槽的唯一写入方为准，其余在配置保存时拒绝。

**执行进度与自动关闭**：

- 行的 `progress` 由该行的“已执行数量”与“计划数量”比较得出：0 未执行 / 1 部分执行 / 2 已执行；单头的 `progress` 由所有行汇总。
- 完工判定公式由 `basic.progress.done` 配置（默认“已执行 ≥ 计划”），列表、看板、自动关闭都只用这一个公式；计划数量为空或 0 时，进度显示“—”，不显示 0%。
- 来源单所有行都已执行时自动关闭（`doc_status = 3`）；有行被撤销或冲回后，自动重新打开。

**上游保护**：来源单存在有效的下游关联时，不能取消确认、反审核或删除，提示“已被 N 张下游单据引用”，并可以通过下查找到这些单据。

**上查下查**：按关联递归查询，默认深度 3，最大 10；结果按页面分组，显示单号、状态、数量，点击打开对应单据；无源单显示“无源”。

**自动推单与定时触发**：

- 来源单到达触发状态后写入 Outbox（4.7），事务提交后由后台投递执行，**不在来源单的事务里生成下游单据**，下游失败不会回滚来源单。
- `schedule` 触发由后台作业（4.11）每天扫描：例如“入库满 90 天的批次生成在库复检单”。
- 幂等：执行记录 `lc_push_log` 以“规则 + 来源单 + 来源行 + 触发事件”为唯一键，重复投递不会重复生单；`maxTimes` 达到上限后不再触发。
- 防循环：投递链路记录深度，超过 5 层停止并记异常日志；规则保存时检测环路并拒绝。
- 字段不齐或校验不过时：`onIncomplete = draftWithTask` 时生成草稿单，并给来源单的制单人或配置的角色推送任务（5）；`fail` 时只记录失败，可以在执行记录页面中重试。

**由接收方确认**（借鉴调拨“调入方确认”）：规则生成的目标单可以设置为草稿，并给接收方（目标仓库的仓管角色）推送任务；目标单的确认操作配置为独立权限，只有接收方能确认。

**典型配置示例**：

| 场景 | 配置要点 |
|---|---|
| 暂收审核后，需检物料自动生成来料检验单 | `autoPush on audited`，`condition: ref.material_id.inspect_mode != 'exempt'` |
| 检验合格入库、不良退货 | 两条规则从检验单出发：入库取 `ok` 槽，退货取 `ng` 槽；入库与暂收入库共用 `pool` |
| 检验不合格后复检 | 规则从检验单到检验单自身，`condition: head.result == 'ng'`，`maxTimes` 取参数，`supersede`；复检结论用 `op: set` 回写原单 |
| 质量异常单按处置决策生成后续单据 | 多条规则从异常单出发，`condition` 判断处置决策（返修、挑选、报废、判退），各规则共用 `pool`，合计不超过来源不良数 |
| 超领 | `overLimit: split` 到超领单 |

### 7.13 命令管线

所有改变数据的入口（保存、删除、状态流转、操作、拉单、下推、自动推单；Web 和 PDA）都经过同一条管线，步骤顺序由框架固定，页面配置、处理器和领域代码都不能改变顺序：

| 步骤 | 内容 |
|---|---|
| 1 幂等 | 带 `Idempotency-Key` 时查 `lc_command_request`，命中则直接返回第一次的结果，并标记 `duplicated: true`；领域命令还可以声明业务去重键（例如“暂收单号 + 批号”、“箱码 + 单号”），命中时同样返回已有结果 |
| 2 加载与加锁 | 加载单据并锁定；涉及来源行、库存键时，按“对象类型 + id”升序加锁，防止死锁；检查乐观并发版本；检查挂起（7.17） |
| 3 参数快照 | 解析本次用到的参数（4.10），整个命令使用同一份快照 |
| 4 转换与字段校验 | 类型转换，必填、长度、精度、唯一、数据源值存在 |
| 5 字段权限 | 去掉 Hidden 字段和权限只读字段的提交值 |
| 6 计算规则 | 按依赖顺序计算，结果按精度取整 |
| 7 校验规则 | 按阶段执行：save / confirm / audit / unaudit / delete / action；包括提示级规则和必须存在关联单的规则 |
| 8 领域门禁 / 处理器 Before | 系统单据执行领域门禁（12.1）；自动建表页面执行 `IPageHandler.Before*` |
| 9 变更 | 写单头、明细、状态、编号；系统单据由领域写入适配器执行，之后保存扩展列 |
| 10 流转与库存副作用 | 计入或释放关联数量、写关联、回写、上游保护检查；系统单据的库存过账和条码状态变更（11.7） |
| 11 处理器 After | `IPageHandler.After*`、`IPageAction` |
| 12 日志与 Outbox | 数据变更日志、操作日志、Outbox 消息（自动推单、任务通知） |
| 13 提交与返回 | 提交事务，保存幂等结果；Outbox 在提交后投递 |

- 步骤 2～12 在同一个事务中执行，任一步失败整体回滚。SQLite 用 `BEGIN IMMEDIATE` 串行化写入，其他数据库用行锁（`SELECT ... FOR UPDATE` / `UPDLOCK`）；锁的实现放在 `Admin.Framework/Persistence`，按数据库类型区分。
- **反向操作一律写反向记录，不覆盖、不清零**（借鉴 MES 的教训）：取消确认、反审核、撤销明细、作废产生的冲回，都以新记录抵消原记录，原记录保留，可以追溯。

### 7.14 库存过账

低代码自动建表的页面**不能动库存**。库存只能由系统单据（12）在审核或执行时通过过账内核（11.7）改动，过账方式由单据类型在代码中声明。

### 7.15 编号规则细节

- 编号字段的默认值类型为 `serial`，引用 `sys_serial_rule`。
- 取号在命令管线的事务内进行：锁定计数行 → 生成下一个号 → 检查目标字段是否已存在该号，存在则继续往后取（最多 5 次）→ 写回计数。事务回滚时计数一并回滚，不占号。
- 流水号用满（超过位数）时返回 422，并写明规则名称；**绝不写空单号，也不截断**。
- 提交中编号字段的值一律忽略，由服务端生成；编辑时编号不可修改。
- 删除单据不回退计数。
- 条码号和批号同样使用编号规则（10.2）。

### 7.16 自定义业务状态

借鉴 MES 工单同时有“单据状态 / 生产状态 / 工序状态”：一张单可以有多个业务状态字段，各自推进，互不覆盖，也不影响 `doc_status`。

```ts
interface StatusField {
  code: string; label: string
  values: { code: string; label: string; color?: string }[]
  initial: string
  transitions: {
    from: string[]; to: string
    by: { action: string } | { when: JsonLogic }   // 由某个操作触发，或在保存后条件成立时自动切换
  }[]
}
```

- 状态值存在普通列中，列表可以按它筛选，显示为带颜色的标签。
- 操作的 `enabledWhen` 可以引用业务状态，例如“生产中才能报工”。
- 每次切换写操作日志（原值、新值、触发操作或条件）。
- 暂停这类状态不是终态：恢复就是切回原状态，切换历史保留。

### 7.17 挂起

借鉴 QMS 的质量隔离：任意记录（低代码页面的单据、系统单据、条码、批次）都可以挂起。挂起后，被配置为“挂起时禁止”的操作一律拒绝；解除挂起时必须登记处理结果。

- 挂起记录存 `lc_hold`；同一记录同一时间只能有一条有效挂起。
- 操作配置 `blockedWhenHeld`，状态变更类操作默认为 true；PDA 作业同样检查（命令管线第 2 步）。
- 挂起和解除挂起都是操作（`builtin.hold` / `builtin.release`），需要权限，必填原因或处理结果；也可以由规则、插件或领域代码触发，例如检验判定不合格时挂起该批次。
- 挂起和库存锁定（11.6）是两回事：挂起拦截对记录的操作，库存锁定冻结数量。质量隔离通常两者同时使用。

### 7.18 记录表

借鉴 MES 的开工、投料、报工记录：明细表可以声明为记录表（`kind = 'record'`）。

- 记录表的行只能由操作或 PDA 作业追加，表单里不能编辑、不能删除；需要更正时追加一条反向记录（7.13）。
- 记录表的数值按配置汇总到单头或明细的数量槽，并作为该槽的唯一写入方（7.12）。
- 典型用法：发料记录汇总为领料单的已发数量；扫码记录汇总为入库单的实收数量。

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
- 模板类型：单据模板，以及条码标签模板（单品码、批号码、容器码、品号标签，见 10）。标签模板的纸张宽高取自模板，运行时不可改。
- 模板中标为必填的字段取不到值时停止渲染并提示缺少哪些字段，**不打印半张标签**。

### 8.4 打印请求留痕

借鉴 WMS 标签打印：每一次打印（包括补打）都写一条打印请求，否则视为没有打印。

- `print_request`：RequestId（唯一，前端或 PDA 生成）、TemplateCode、BizType、BizIdsJson（单据 id 或条码号）、Copies、Terminal（Browser / Pda / Service）、Printer、IsReprint、Status（Submitted / Printed / Failed）、SubmittedBy、SubmittedAt。
- 同一 RequestId 重复提交只记一次，返回第一次的结果。
- 条码的打印次数和最后打印时间由打印请求汇总；补打不改变条码的任何状态。
- 页面：打印记录查询，可以按业务对象、操作人、时间筛选。

## 9. 基础数据

### 9.1 原则

- 表结构由代码定义（`md_*`、`qm_*`），通过迁移脚本维护；Web 页面是绑定这些系统表的低代码页面（7.1），用户可以加 `ext_` 扩展列。
- 条码、库存、单据只通过基础数据模块的查询服务读取（如 `IMaterialQueries`），不直接查表。
- 编码在租户内唯一；被引用的记录不能删除，只能停用；停用的记录不能被新单据选择，已有单据照常显示。
- 每张基础数据表都支持导入导出；导入先校验全部行，有错误时整批不导入并返回逐行错误。Excel 读写库在实现时列方案再定。

### 9.2 物料

`md_material`：

| 字段 | 说明 |
|---|---|
| Code、Name、Spec、Model、DrawingNo | 品号、品名、规格、型号、图号 |
| CategoryId | 物料分类 |
| Source | 来源：自制 / 采购 / 委外 |
| **ControlType** | **管控类型：单品 / 品号 / 批号**（替代“是否批次管理”），见下表 |
| StockUomId、PurchaseUomId、SalesUomId | 库存、采购、销售单位 |
| ShelfLifeDays | 有效天数；生成条码时据此算有效期 |
| SafetyStock | 安全库存 |
| DefaultWarehouseId、DefaultLocationId | 预设仓位，场景默认仓位都没有时使用 |
| InspectMode | 来料检验：免检 / 需检 / 严控（严控时入库必须关联已审核的检验单） |
| IsBackflush | 是否倒扣料（随 MES 使用） |
| DefaultPackageSpecId | 默认包装规格，生成条码时带出每码数量 |
| Status、Remark | |

**管控类型**：

| 类型 | 条码 | 库存记账维度 | 作业方式 |
|---|---|---|---|
| 单品 `unit` | 一物一码，每个条码数量固定为 1 个库存单位 | 物料 + 仓库 + 库位 | 逐件扫码 |
| 品号 `item` | 不生成条码，可以打印品号标签（内容为物料编码） | 物料 + 仓库 + 库位 | 扫物料编码或选物料，手工填数量 |
| 批号 `lot` | 批号码，一个条码带批号和数量；同一批号可以有多个条码 | 物料 + 仓库 + 库位 + **批号** | 扫批号码；所有入库都必须有批号 |

- 已有库存或条码的物料不能修改管控类型（422，提示先清空库存）。
- 单品码可以带批号（用于生产批次追溯），但单品物料的库存不按批号记账。

**散装物料**：

| 情况 | 选择的管控类型 | 处理 |
|---|---|---|
| 散放在库位上、没有包装，也不需要按批追溯（例如料仓里的颗粒、线材） | 品号 | 不生成条码，按数量作业；数量可以是小数，小数位由库存单位的精度决定 |
| 桶装、袋装，需要按批追溯，会被拆零发出（例如一桶 200 kg 发 35 kg） | 批号 | 一个容器单元贴一张批号码；部分出库时自动拆出新码随货走（10.4） |
| 一物一码的件 | 单品 | 不能拆零 |

不同单位之间的换算（例如桶 ↔ kg）按物料单位换算（本节“单位换算”页签）。

**物料的明细页签**（系统明细表）：

| 页签 | 表 | 内容 |
|---|---|---|
| 单位换算 | `md_material_uom` | 其他单位与库存单位的换算率，优先于全局换算 |
| 往来料号 | `md_material_partner` | 客户 / 供应商的料号与品名 |
| 场景默认仓位 | `md_material_location` | 场景（入库推荐 / 发料 / 退料 / 调出 / 调入 / 报废 / 倒扣）、优先级 1～5、仓库、库位 |
| 包装规格 | `md_material_package` | 适用的包装规格 |
| 检验配置 | `md_material_inspect` | 检验项目与抽样方式（固定数量 / 百分比），AQL 留给以后的 QMS 模块 |

**物料分类** `md_material_category`：树形（ParentId、Code、Name、TreePath）。分类本身不存属性默认值，分类级默认值通过参数中心按分类维度配置（4.10）。

**计量单位** `md_uom`（Code、Name、Precision 小数位）、全局换算 `md_uom_conversion`（FromUom、ToUom、Rate）。换算顺序：物料单位换算 → 全局换算 → 找不到时拒绝（422）。数量按目标单位的小数位四舍五入。

### 9.3 仓储

- `md_warehouse`：Code、Name、Type（普通 / 线边 / 委外 / 报废 / 待检）、OrgId、PartnerId（委外仓所属的供应商）、LocationRequired、Status。
- `md_location`：WarehouseId、Code（仓库内唯一）、Name、Zone、Status。`LocationRequired = false` 的仓库自动创建一个“默认库位”，作业时不需要选库位。
- **场景默认仓位**解析顺序（借鉴 WMS）：物料的场景默认仓位按优先级逐个尝试，跳过停用或冻结的库位 → 物料预设仓位 → 单据上的仓库的默认库位 → 都没有时要求用户选择。流转规则的 `fill` 链中的 `sceneDefault` 就是这个解析器。
- 仓库类型决定库存用途：委外仓的库存不能被自有业务领用；报废仓只能接收报废并做报废出库；待检仓的库存不计入可用量。

### 9.4 往来单位

- `md_partner`：Code、Name、ShortName、IsSupplier、IsCustomer（一个单位可以同时是供应商和客户）、ContactName、Phone、Address、TaxNo、Status。
- 明细页签 `md_partner_contact`：多个联系人。
- 采购类单据只能选供应商，销售类单据只能选客户。

### 9.5 包装与容器类型

- `md_package_spec`：Code、Name、MaterialId（可空，为空表示通用）、QtyPerPack、UomId、Status。生成条码时用来确定每码数量。
- `md_container_type`：Code、Name、Kind（托盘 / 周转箱 / 纸箱 / 其他）、CapacityMode（按条码个数 / 按数量）、Capacity、AllowNested（能否装其他容器）、Status。

### 9.6 生产基础

一期已完成基础表维护（`sys_tenant.enable_mes` 为关闭时菜单与权限自动裁剪），S3 起在此基础上扩展版本审核、工作中心与班次：

- `md_operation`（工序）：Code、Name、IsOutsource、IsInspect、Status。
- `md_routing` + `md_routing_step`（工艺路线）：Seq、OperationId、IsReport、IsInspect、StdMinutes（S3 扩展版本审核流）。
- `md_bom` + `md_bom_line`：BOM 头（父件、版本、生效日期、Status）；行（子件、单位用量、单位、损耗率、发料方式：领料 / 倒扣）。同一父件只能有一个生效版本；保存时检查不能出现循环引用（S3 扩展版本发布/审核）。
- `md_work_center`、`md_shift`（S3 新增）：工作中心与班次定义，支撑工单派工、报工及可选 S9 设备台账/OEE。

### 9.7 质量基础

- `qm_defect_category`（树）+ `qm_defect`（不良信息）：Code、Name、CategoryId、Level（严重 / 一般 / 轻微）。
- `qm_inspect_item`（检验项目）：Code、Name、Kind（计数 / 计量 / 文本）、Unit、StdValue、Upper、Lower、IsKey（关键项）。
- 一期来料检验单（12.2）与不合格品评审单（`qm_nonconforming_review`）使用上述基础资料；S6 起新增统一检验方案（`qm_inspect_plan`）与抽样引擎（固定 / 百分比 / GB/T 2828.1 AQL 与严宽转移）、IPQC/FQC/OQC 与统一门禁 `IQualityGate`；S8 补齐质量异常单（NC）、CAPA/8D、供应商质量绩效与质量报表。

### 9.8 首批参数

| Key | 说明 | 覆盖维度 |
|---|---|---|
| `inv.over_receipt_percent` | 超收比例，默认 0（按剩余数量严格控制） | 物料 > 往来单位 > 分类 > 全局 |
| `inv.fifo_level` | 先进先出级别：不管控 / 提醒 / 管控 / 管控按天 | 物料 > 分类 > 仓库 > 全局 |
| `inv.fifo_order` | 先进先出排序依据的优先级（入库日期 / 生产日期 / 有效期 / 批号） | 物料 > 分类 > 全局 |
| `doc.auto_audit.{单据类型}` | 保存即审核 | 仓库 > 全局 |
| `doc.allow_over_issue` | 是否允许超发 | 物料 > 分类 > 全局 |
| `qm.recheck_max_times` | 最大复检次数 | 物料 > 往来单位 > 全局 |
| `barcode.container_allow_mixed` | 容器能否混装不同物料 | 仓库 > 全局 |
| `stocktake.recount_threshold` | 盘点差异超过多少需要复盘 | 仓库 > 全局 |

## 10. 条码中心

### 10.1 条码对象

`bc_barcode`：

| 字段 | 说明 |
|---|---|
| Code | 条码号，租户内唯一，不可修改 |
| Kind | 单品码 / 批号码 / 容器码 |
| MaterialId、LotNo、Qty、UomId | 容器码没有物料和数量；单品码数量为 1；批号码必须有批号 |
| FlowStatus | 流转状态：创建 / 暂收 / 在库 / 在途 / 已出库 |
| ValidStatus | 生效状态：正常 / 作废（**作废不是流转状态**，作废后保留最后的流转状态供追溯） |
| QualityStatus | 质量状态：未检 / 合格 / 不合格 / 报废 |
| WarehouseId、LocationId | 当前仓位 |
| ContainerId | 当前所在容器 |
| ProduceDate、ExpireDate、InDate | 生产日期、有效期、首次入库日期（先进先出用） |
| GenerateBatchId、SourcePage、SourceId、SourceLineId | 生成批次与来源单据 |
| PrintCount、LastPrintedAt | 由打印请求汇总（8.4） |

- `bc_barcode_log`（条码履历）：BarcodeId、Action（生成 / 打印 / 补打 / 暂收 / 检验 / 入库 / 移库 / 调出 / 调入 / 出库 / 退回 / 拆分 / 合并 / 换码 / 作废 / 装箱 / 拆箱）、单据、数量变化、仓位变化、质量状态变化、OperatorId、At、TraceId。
- `bc_barcode_relation`：ParentId、ChildId、Type（拆分 / 合并 / 换码），用于追溯条码之间的来源。

**状态由谁改变**：

| 动作 | 流转状态 | 质量状态 | 仓位 |
|---|---|---|---|
| 生成 | 创建 | 需检物料为未检，免检物料为合格 | 无 |
| 暂收审核 | 暂收 | 不变 | 暂收单上的仓位 |
| 检验判定 | 不变 | 合格 / 不合格 | 不变 |
| 入库审核 | 在库 | 不变 | 入库仓位 |
| 移库 | 在库 | 不变 | 目标库位 |
| 仓间调出 / 调入确认 | 在途 / 在库 | 不变 | 清空 / 调入仓位 |
| 出库（发货、退供、其他出库） | 已出库 | 不变 | 清空 |
| 批号码部分出库 | 原码在库（数量减少）；拆出的新码已出库 | 不变 | 原码不变；新码清空 |
| 报废出库 | 已出库 | 报废 | 清空 |
| 退回入库（销售退货、生产退料） | 在库 | 按检验结果 | 入库仓位 |

条码状态只能由单据通过过账内核（11.7）或本节的条码操作改变，没有直接修改状态的接口。

### 10.2 条码生成页面（手写）

位于“条码中心 → 条码生成”：

1. 选择物料（只能选单品或批号管控的物料）；可以选择来源单据行（采购订单行、送货单行等），带出物料、数量和批号。
2. 批号码：填写批号，或按批号规则自动生成；单品码可以选填批号。
3. 填写总数量和每码数量（默认取包装规格的 QtyPerPack；单品码固定为 1），系统算出张数；不能整除时，尾数单独生成一张。
4. 填写生产日期，按物料有效天数算出有效期。
5. 预览条码清单（号码按条码规则生成，规则按条码类型配置在 `sys_serial_rule`）。
6. 确认生成：同一事务内写入生成批次 `bc_generate_batch`（物料、批号、总数量、每码数量、张数、来源单据、生成人、时间）和全部条码，状态为“创建”。单次最多 5000 张。
7. 选择标签模板打印，写打印请求（8.4）。

- 生成的条码在入库单审核前没有库存。
- PDA 入库作业中也可以现场生成条码，调用同一个生成服务。

### 10.3 条码记录页面（手写）

- 生成批次列表：物料、批号、张数、总数量、来源单据、生成人和时间、已打印张数；点击展开该批次的条码。
- 条码查询：按条码号、物料、批号、三种状态、仓库库位、所在容器、日期范围筛选。
- 条码详情：基本信息、当前仓位和容器、条码履历、来源关系（拆分、合并、换码的上下游），以及到单据的正反向追溯（11.10）。
- 条码操作：补打、作废、拆分、合并、换码。

### 10.4 条码操作规则

| 操作 | 适用 | 规则 |
|---|---|---|
| 补打 | 所有正常条码 | 号码和状态都不变，只写打印请求和履历 |
| 作废 | 创建、已出库状态的条码 | 直接作废；**在库或暂收的条码不能直接作废**，需要先走出库或报废，或者改用换码 |
| 拆分 | 批号码 | 从原条码拆出指定数量，生成新的批号码（同物料、同批号、同仓位、同质量状态）；原条码数量减少；库存不变（同一记账维度）；新条码默认不在任何容器里 |
| 合并 | 批号码 | 物料、批号、仓位、流转状态、质量状态都相同的多个条码合并为一个新条码；原条码作废并记关系；库存不变 |
| 换码 | 所有正常条码 | 新条码继承全部属性、仓位、容器关系和库存归属；旧条码作废；用于标签破损又必须换号的情况（只是破损用补打） |
| 拆零出库 | 在库的批号码 | 出库数量小于条码数量时，**固定拆出新码随货走**：由通用出库执行（11.5）自动拆出一张数量等于出库数量的新批号码，打印标签贴在发出的货上，新码出库；原码保留剩余数量，仍然在库。新码记录来源关系（拆分），可以追溯 |

- 拆分、合并、换码都写履历和来源关系，并经过命令管线（幂等、加锁、日志）。
- 被挂起（7.17）的条码不能做任何操作，补打除外。

### 10.5 容器

容器也是一种条码（容器码），另有 `bc_container`（BarcodeId、ContainerTypeId、Status：空 / 使用中 / 停用、ParentContainerId、WarehouseId、LocationId）。

**容器没有库存**：库存永远记在容器里的单品码、批号码上；容器只是把它们归集成一个可以整体搬运的单元。

- **装箱**：扫容器码，再扫条码或其他容器（容器类型允许嵌套时，最多 3 层，不能形成环）。校验：
  - 条码为正常状态，流转状态为暂收或在库；
  - 条码与容器在同一仓位（空容器装入第一件时取该条码的仓位）；
  - 条码不在其他容器里（需要先拆箱，或使用“转箱”）；
  - 不超过容量（按条码个数或按数量）；是否允许混装不同物料由参数 `barcode.container_allow_mixed` 控制；
  - 品号管控的物料没有条码，不能装箱。
- **拆箱**：移出部分或全部内容物；容器变空后状态改为“空”，清空仓位。
- **转箱**：在同一个操作里把内容物从一个容器转到另一个容器。
- **单据中扫容器码**：展开为容器内的全部条码（含嵌套），逐个执行单据动作；内容物全部移动时，容器跟随到新仓位；只移动部分内容物时，被移动的条码自动从容器拆出并记履历。
- 装箱、拆箱、转箱写 `bc_container_log`，同时写所涉条码的履历；不产生库存流水。
- 容器标签使用容器码模板打印。

### 10.6 接口

| 接口 | 说明 |
|---|---|
| `POST /api/v1/barcodes/generate`（预览与生成） | 生成条码，返回批次和条码清单 |
| `GET /api/v1/barcodes/batches`、`GET /api/v1/barcodes` | 生成批次、条码查询 |
| `GET /api/v1/barcodes/{code}` | 条码详情、履历、来源关系 |
| `POST /api/v1/barcodes/{code}/actions/{reprint\|void\|split\|merge\|replace}` | 条码操作 |
| `POST /api/v1/containers/{code}/pack\|unpack\|transfer` | 装箱、拆箱、转箱 |
| `GET /api/v1/scan/{value}` | 扫码解析：判断是单品码、批号码、容器码、物料编码还是单据号，返回统一结构（PDA 共用） |

权限：`barcode:generate:create`；`barcode:barcode:select`、`other`（补打），作废、拆分、合并、换码为独立权限；`barcode:container:update`。

## 11. 库存中心

### 11.1 原则

1. **库存只能由已审核或已执行的系统单据通过过账内核改动**（11.7）；没有直接修改库存的接口，盘点也不例外（盘点差异经审批后生成调整单执行）。
2. 反向操作写冲销流水，不覆盖、不删除原流水。
3. 任何情况下不允许负库存；不足时整单失败，不做部分过账。
4. 发现账实或分层不一致时**不静默修正**：输出差异清单，并把有差异的行标为“待核”，在出库分配时其可用量按 0 计算，等盘点调整处理。
5. 报表的出入库量从流水统计，不从单据数量求和；库存总量直接取现存量，不用“累计入 − 累计出”倒推；收货与退货、发货与退货分开统计，不互相抵销。

### 11.2 库存数（直入直出与可选库存预留）

- **一期默认路径（直入直出）**：单据审核不预留库存，出库在执行/审核过账时直接按可用量扣减；入库在执行/审核过账时直接增加。
- **S1 WMS 增强（可参数开关的库存预留 `inv_reservation`）**：支持按参数中心开关启用库存预留；启用后，已审核的发货单、波次（`wms_wave`）、拣货单（`wms_pick_list`）或 MES 工单（`mes_work_order`）对库存维度建立 `inv_reservation` 预留占用，并在出库/发料消耗或单据关闭/取消时释放。参数关闭时 `预留 Reserved = 0`，系统完全保持一期简化直入直出路径。

| 名称 | 定义 |
|---|---|
| 在库 OnHand | 实物在库房里的数量，含锁定与预留 |
| 锁定 Locked | 因质量或管理原因冻结的数量；只能由有权限的人或质量结论解锁 |
| 预留 Reserved | `inv_reservation` 中有效预留占用数量（参数关闭时恒为 0） |
| 可用 Available | = 在库 − 锁定 − 预留，普通出库、领料、调出只能动这个数 |
| 在途 InTransit | 已离开调出仓、尚未被调入仓确认的数量；两端都不计入在库 |

**单据动作与库存数的对应**：

| 动作 | 在库 | 锁定 | 预留 | 可用 |
|---|---|---|---|---|
| 建单、审核（未开预留） | — | — | — | — |
| 预留分配（开启预留，如波次/拣货/工单齐套） | — | — | ↑ | ↓ |
| 释放预留（关闭/取消/调整） | — | — | ↓ | ↑ |
| 按预留出库执行（消耗对应预留） | ↓ | — | ↓ | — |
| 入库执行（合格） | ↑ | — | — | ↑ |
| 入库执行（待检，非待检仓） | ↑ | ↑ | — | — |
| 普通出库执行（无预留） | ↓ | — | — | ↓ |
| 出库执行（动用允许的锁，例如退供出库动用“质量不合格”锁） | ↓ | ↓ | — | — |
| 检验合格 / 不合格 | — | ↓ / 不变 | — | ↑ / — |
| 暂收、检验判定（暂收阶段） | — | — | — | — |
| 撤销已执行的行 | 反向 | 反向 | — | 反向（不足即拦截） |
| 仓间调出 | ↓ | — | — | ↓，在途 ↑ |
| 仓间调入确认 | ↑ | — | — | ↑，在途 ↓ |
| 盘点调整执行 | ↑ / ↓ | — | — | ↑ / ↓ |

- 未开启预留时，出库类单据审核/确认前只提示“当前可用 N”，不拦截；过账时可用量不足则整单失败，提示“可用不足，当前可发 N”；两张单据争用同一批库存时，先过账的成功，后过账的失败，这是直入直出有意接受的结果。
- 开启预留后，已建立 `inv_reservation` 的波次/拣货单优先消耗自身预留，不被未预留单据抢占。
- 单据之间的数量控制（例如订单可发数量）由单据流转的关联数量负责（7.12），与库存预留相互独立。

### 11.3 记账维度与一致性核对

- `inv_balance`：主键维度为 物料 + 仓库 + 库位 + 批号（非批号管控时批号为空），字段 OnHand、Locked、UpdatedAt、Version。
- 按物料、按物料 + 仓库的汇总通过查询或视图得到，不另建汇总表，避免多份数据对不齐。
- 有条码的物料还有条码层：正常且在库的条码数量之和，应等于对应维度的 OnHand。
- **核对式**：

| 编号 | 判定 |
|---|---|
| C-01 | 单品、批号管控物料：按维度汇总“正常且在库”的条码数量 = `inv_balance.OnHand` |
| C-02 | 流水按维度累计 = `inv_balance.OnHand` |
| C-03 | 每行 OnHand ≥ 0、Locked ≥ 0、Locked ≤ OnHand |
| C-04 | 在途记录合计 = 未确认的调拨出库数量合计 |

- 后台作业每天核对一次（4.11），也可以在页面上手动执行；结果写入 `inv_check_result`。不一致的维度标为“待核”，差异清单显示各层的实算值、差额和方向。

### 11.4 流水

`inv_ledger`（只追加）：维度字段、ChangeType、Direction（入 / 出）、Qty（库存单位，正数）、BalanceAfter（变动后的在库）、SourcePage、SourceId、SourceLineId、SourceNo、ReversalOfId（冲销哪条流水）、OperatorId、OccurredAt、TraceId；条码明细存 `inv_ledger_barcode`。

**变动类型**（字典 `inv_change_type`，带方向和统计分类：入库 / 出库 / 内部转移 / 盘点）：采购入库、暂收入库、检验入库、采购退货出库、销售出库、销售退货入库、其他入库、其他出库、报废出库、报废转入、移库移出、移库移入、调拨出库、调拨入库、盘盈、盘亏；生产领料、生产退料、生产入库、委外发料、委外入库等随 MES 增加。每一笔库存变动都必须属于其中之一。

### 11.5 通用入库执行与出库执行

系统只有一套入库方法和一套出库方法，所有业务单据（采购入库、退供、发货、退货、其他出入库、报废、调拨、盘点调整）执行时都调用它们，单据类型只声明方向、变动类型和允许动用的锁。

```csharp
public interface IStockExecution
{
    Task<ExecutionResult> InboundAsync(InboundRequest req);    // 行：物料、数量、目标仓位、批号、条码、质量状态、是否待检加锁
    Task<ExecutionResult> OutboundAsync(OutboundRequest req);  // 行：物料、数量、来源仓位（可空，按先进先出推荐）、批号、条码、允许动用的锁
    Task<ExecutionResult> MoveAsync(MoveRequest req);           // 同仓移库、仓间调出 / 调入确认
}
```

两个方法内部统一完成，单据不重复实现：

1. 通用门禁：仓位存在且启用、库位属于仓库、批号物料必须有批号、条码与物料和批号一致且状态允许、条码未挂起、库位未冻结、品号物料数量符合单位精度。
2. 出库时解析来源：没有指定仓位或批号时按先进先出推荐（11.8）；指定了但不符合先进先出时按级别提示或拦截。
3. 批号码拆零：出库数量小于条码数量时，先自动拆出新条码（10.4），新条码随货出库。
4. 生成过账指令并调用过账内核（11.7），同步更新条码和容器。
5. 返回逐行的执行结果（实际仓位、批号、条码、流水 id），供单据回写执行数量。

PDA 作业和 Web 上的“执行”操作都经过这两个方法，校验和过账逻辑只有一份。

### 11.6 锁定

- `inv_lock`：维度（具体到库位和批号）、Qty、ReleasedQty、Reason（质量待检 / 质量不合格 / 管理冻结 / 其他）、SourcePage、SourceId、LockedBy、LockedAt、Status。
- 质量锁由单据自动产生和释放（例如待检入库、检验结论）；管理锁在“锁定管理”页面手动加锁、解锁，需要独立权限，必填原因。
- 锁定的数量只能被明确允许的单据动用：退供出库可以动用“质量不合格”锁，报废出库可以动用质量类锁。

### 11.7 过账内核

`IInventoryPostingKernel.Post(PostingBatch)`，在命令管线第 10 步由通用入库 / 出库执行（11.5）调用，单据不直接调用过账内核：

| 指令 | 说明 |
|---|---|
| `In(key, qty, changeType, barcodes?, lockReason?)` | 入库；带 `lockReason` 时同时加锁 |
| `Out(key, qty, changeType, barcodes?, fromLock?)` | 出库，默认从可用量出；`fromLock` 指定动用哪类锁 |
| `Move(fromKey, toKey, qty, changeType, barcodes?)` | 同仓移库（一出一入，成对记账） |
| `TransitOut` / `TransitIn` | 仓间调拨的调出和调入确认 |
| `Lock` / `Unlock` | 加锁与解锁 |
| `Reverse(postingId)` | 冲销一次过账 |

- 同一批指令按维度升序加锁后执行，全部成功或全部失败。
- 有条码的行：条码数量之和必须等于行数量，条码的物料、批号、仓位必须与维度一致；过账时同步更新条码的流转状态、仓位和履历，以及容器跟随（10.5）。
- 每次过账写 `inv_posting`（幂等键：来源行 + 动作 + 序号），同一过账不会执行两次。
- 冲销：生成反向流水并设置 `ReversalOfId`；冲销会导致负库存时拒绝，并提示“库存不足，无法撤销：当前可用 N”。
- 冻结的库位（11.9）上的普通过账一律拒绝。
- 单据类型在代码中声明每个动作要发出哪些指令（12.1），低代码配置不能修改。

### 11.8 先进先出

- 级别由参数 `inv.fifo_level` 决定：不管控（按常规排序）/ 提醒（越序时提示最优批次）/ 管控（只能按推荐顺序发出）/ 管控按天（同一天入库的批次之间不限制）。
- 排序依据由参数 `inv.fifo_order` 决定，可以组合：入库日期、生产日期、有效期、批号。
- 推荐接口返回按规则排序的候选库位、批号、条码；PDA 和 Web 出库时默认带出推荐结果。
- 越序时：提醒级要求填写原因；管控级拒绝，持有独立权限的人可以填写原因并指定授权人后放行。越序写入 `inv_fifo_violation`（单据、物料、被跳过的批次和数量、实发批次、原因、操作人、授权人）。

### 11.9 盘点冻结

- 盘点单下发时按单据上的“冻结”开关决定是否冻结；冻结粒度到库位（全盘冻结整个仓库，抽盘冻结指定库位），写 `inv_freeze`。
- 冻结期间，涉及这些库位的普通过账一律拒绝，提示“库位盘点中”；查询、打印、报表不受影响；冻结前已审核、冻结后才执行的单据同样被拦截。
- 只有本次盘点产生的、已审批的调整单可以在冻结范围内执行。
- 盘点单关闭（无差异关闭，或全部差异调整执行完成）或作废时解除冻结。

### 11.10 页面与接口

手写页面（只读查询为主）：

| 页面 | 内容 |
|---|---|
| 现存量 | 按物料、仓库、库位、批号查询在库、锁定、可用、在途；可以下钻到条码、锁定明细；低于安全库存的标出 |
| 库存流水 | 按物料、仓库、变动类型、单据、日期查询；冲销流水与原流水互相链接 |
| 锁定管理 | 加锁、解锁、锁定记录 |
| 越序记录 | 先进先出越序查询与导出 |
| 一致性核对 | 核对结果、差异清单、手动执行核对 |
| 追溯 | 正向：物料 → 批号 / 条码 → 入库单 → 来源单 → 供应商；反向：发货单 → 条码 / 批号 → 入库单 → 供应商。基于流水、条码履历和单据关联（7.12）；链路断开的地方标出“断链” |

接口：`/api/v1/inventory/balances`、`/ledger`、`/locks`（含加锁、解锁）、`/fifo/recommend`、`/trace`、`/checks`。

## 12. 仓储单据与业务流程

### 12.1 通用单据内核

借鉴 mescloud WMS 重建设计（D12）：所有仓储单据共用一个单据聚合 `Document`，每种单据类型用 C# 声明 `DocTypeDefinition`，不为每种单据各写一套代码。

```csharp
public sealed record DocTypeDefinition(
    string Code,                         // 如 purchase_receipt
    DocCategory Category,                // Source / Business / Quality
    DocTables Tables,                    // 单头表、明细表、条码明细表
    StateMachineSpec States,             // 可用动作与前置状态
    IReadOnlyList<QtySlotSpec> Slots,    // 启用的数量槽
    IReadOnlyDictionary<DocAction, ExecutionSpec> Execution,  // 各动作调用通用入库 / 出库 / 移库执行的方向、变动类型、允许动用的锁（11.5）
    IReadOnlyList<GateBinding> Gates,    // 门禁：阶段 + 门禁实现 + 启用条件（参数）
    IReadOnlyList<string> Extensions,    // 扩展点
    string? AutoAuditParam,              // 保存即审核的参数键
    string NumberRule);                  // 编号规则
```

- 单据明细行的通用结构：物料、单位、数量槽、来源仓位 / 目标仓位、批号、条码明细、来源行。
- **门禁**（Gate）：按阶段（扫码 / 保存 / 确认 / 审核 / 反审核 / 执行 / 作废 / 关闭）执行的校验，例如“批号物料必须有批号”“库位属于所选仓库”“严控物料必须有已审核检验单”。门禁写在代码里，对 Web 和 PDA 同样生效；报错文字是可以直接给用户看的中文。
- 单据类型之间的差异只能出现在声明、门禁实现和扩展点里；架构测试禁止在声明注册之外出现按单据类型的分支判断。
- Web 页面绑定单据表（7.1）；写操作经 `ISystemPageWriter` 调用 `IDocumentCommands`；PDA 直接调用 `IDocumentCommands`。
- 流转规则（7.12）对单据类型同样适用：拉单、下推、自动推单、回写都由领域命令执行。

**两种执行方式**：

- 预建单据：Web 建单 → 审核（不动库存，出库类只提示当前可用量）→ PDA 扫码执行（调用通用入库 / 出库执行过账）。
- 现场作业：PDA 扫码提交时建单，按参数“保存即审核”同时审核并执行。

### 12.2 采购收发

| 单据 | 身份 | 作用 |
|---|---|---|
| 采购订单 | 来源 | 供应商、物料、数量、交期、单价；审核后数量、单价、供应商只读，要改先关闭再新建 |
| 送货单 | 业务 | 登记供应商实际送达的物料与批号，可以跨多张订单 |
| 暂收单 | 业务 | 实物已到、检验未完成时的临时接收；**不写库存**，只把条码改为暂收 |
| 来料检验单 | 质检 | 简化版：按检验项目录入结果，判定合格数、不合格数、不良项；需检物料在暂收审核时自动生成 |
| 采购入库单 | 业务 | 正式入库，确定仓库、库位、批号；审核时加库存 |
| 暂收入库单 | 业务 | 把免检的暂收行转为正式库存 |
| 采购退货单 | 业务 | 退回供应商；审核不动库存，执行时调用通用出库（可以动用“质量不合格”锁）；不单独建退供出库单；关联原入库单或检验单，无来源时标为无源并需要独立权限审核 |

**五条收货路径**（借鉴 WMS 2.1）：

| 路径 | 链路 | 入库上限 |
|---|---|---|
| P1 | 采购订单 → 采购入库 | 订单剩余 |
| P2 | 采购订单 → 送货单 → 采购入库 | 送货单行剩余 |
| P3 | 采购订单 → 送货单 → 暂收 → 暂收入库 | 暂收行剩余 |
| P4 | 采购订单 → 暂收 → 暂收入库 | 暂收行剩余 |
| P5 | 采购订单 →（送货单）→ 暂收 → 来料检验 → 检验入库 | min（合格数 − 检验单已入，暂收行剩余） |

**关键规则**：

- 走哪条路径由物料检验方式决定：严控物料不能走 P1、P2（门禁拦截），需检物料走 P1、P2 时提示。
- 同一行暂收的两个出口分工：有检验单的行只能检验入库（按合格数），没有检验单的行只能暂收入库；两个出口共用暂收行剩余数量（`pool`）。
- 超收按参数 `inv.over_receipt_percent`，默认 0；暂收、入库都在服务端提交时重算剩余数量。
- 入库单审核时回写暂收行、送货单行、检验单、采购订单行的已入数量；订单所有行都已入完时自动关闭。
- 不合格数量进入采购退货；可退量 = 原入库数量 − 已退数量，超退需要独立权限并填写原因。
- 同一订单行被两台设备同时收货时，按订单行加锁串行处理，后到者拿到实时剩余数量。

### 12.3 销售收发

| 单据 | 身份 | 作用 |
|---|---|---|
| 销售订单 | 来源 | 客户、物料、数量、交期、单价；记录已发数量、已退数量 |
| 发货单 | 业务 | 预建并审核后，PDA 扫码执行出库；也可以在 PDA 按订单直接发货，提交即审核并出库 |
| 销售退货单 | 业务 | 必须关联原发货单（无源退货需要独立权限审核）；参数要求检验时先检验，合格入可用、不合格入锁定或不良品仓 |

- 可发数量 = 订单数量 − 已发 + 已退 − 未执行发货单的关联数量（防止重复开单；这是单据数量控制，不占库存）。
- 可退数量 = 原发货数量 − 已退数量。
- 发货与退货共用订单行的已发、已退字段，但报表分开统计。
- 拣货单、装车发运留到以后。

### 12.4 其他出入库与报废

- 统一按“申请 → 审批 → 执行”三段：其他入库申请 / 其他出库申请只表达诉求，不动库存；其他入库单 / 其他出库单执行时动库存；累计执行数量不能超过申请数量。
- 申请不是必经：PDA 可以直接做其他入库或出库，按参数“保存即审核”。
- 报废单：登记报废类型、原因、责任部门、去向（报废出库 / 转入报废仓）；登记时只锁定数量，审批后由 PDA 执行报废出库或转入报废仓。
- 其他出入库是兜底通道，报表中单独统计它的占比。

### 12.5 调拨移库

| 类型 | 单据 | 谁确认完成 | 库存 |
|---|---|---|---|
| 仓内移库 | 移库单 1 张 | 执行人执行即完成 | 库位之间一减一增，总量不变 |
| 仓间调拨 | 调拨单（调出、调入两段） | **调入方确认** | 调出时调出仓减、在途增；调入确认时在途减、调入仓增；调入数量不能超过调出数量 |
| 无源调拨 | 同仓间调拨，没有上游单据 | 调入方确认 | 同上 |

- 移出和移入必须成对记账；把跨仓调拨做成移库单会被门禁拦截。
- 调出后，调入方会收到任务（5）；调入差异（少收）需要说明原因，差额留在在途，由调出方处理（退回或报损）。
- 批号拆分、合并属于条码操作（10.4），不动库存。拆解单依赖 BOM，随 MES 再做。

### 12.6 盘点

| 单据 | 作用 |
|---|---|
| 盘点单 | 范围（全盘 / 抽盘的库位清单）、是否冻结；下发时固化账面快照并冻结库位（11.9） |
| 盘点明细 | PDA 按库位录入初盘数、复盘数；可以扫条码逐个清点 |
| 差异单 | 盘点提交后自动生成，只保留有差异的行，区分盘盈、盘亏；有差异的行必须填写原因（至少 4 个字） |
| 调整单 | 差异审批通过后生成（盘盈走其他入库、盘亏走其他出库），执行时才改库存 |

- **盘点单本身永远不写库存**。
- 差异超过参数 `stocktake.recount_threshold` 时必须复盘后才能审批。
- 标签破损不能制造盘亏：条码重新打印或换码都不改变库存数量。
- 全部调整执行完成后，盘点单关闭并解除冻结。

### 12.7 状态与进度

- 所有单据使用 `doc_status`（待确认 / 已确认 / 已审核 / 已关闭）和 `progress`（未执行 / 部分执行 / 已执行），两者互相独立（7.2）。
- 来源单的行进度由下游回写计算；所有行执行完自动关闭。
- 驳回、关闭、重新打开、撤销明细的规则见 7.7。

## 13. PDA 作业

- **范围**：扫码解析、采购暂收与入库（P1～P5）、上架与移库、仓间调拨的调出和调入确认、销售发货与退货、其他出入库、报废执行、盘点录入、条码现场生成与补打、拆分合并、容器装箱拆箱转箱、库存与条码查询。
- **接口**：`/api/v1/pda/*` 是薄层，参数校验后调用与 Web 相同的领域命令（12.1），不另写业务规则。
- **登录与菜单**：登录时 `client = app`，菜单只显示 `Client` 为 Mobile 或 All 的项（5）。
- **弱网与幂等**（借鉴 WMS PDA 弱网设计）：
  - 每次提交必须带 `Idempotency-Key`（缺少时返回 400）；重复提交返回第一次的结果并标记 `duplicated`。
  - 提交超时后，PDA 把该提交标为“待确认”，**只允许查询结果**（`GET /api/v1/pda/requests/{key}`），不自动重发。
  - 作业一次提交，不提供暂存；离线时不能提交。
  - 业务去重：同一个条码不能同时出现在两张未完成的暂收或入库单里；同一个箱码在同一张单据中只能扫入一次。
- **扫码反馈**：扫到不符合当前作业的条码时直接提示原因（例如“扫到的物料是 M-002，与订单物料不符”），不加入明细。
- **技术栈**：在 PDA 期开始时列出可选方案（例如 React Native / Expo、Capacitor + React 复用 Web 代码、原生 Android）及取舍，由你决定后再实施。

## 14. 前端结构与约定

- 布局：自建 AppShell——左侧可折叠菜单（shadcn Sidebar）、顶部栏（菜单与功能搜索 `cmdk`、连接状态、版本号、主题切换、全屏、用户菜单）、多页签栏（可关闭、右键关闭其他、刷新当前）、面包屑；支持亮 / 暗主题。
- 通用组件：`DataTable`（服务端分页、排序、列头过滤、列设置、合计行、展开行、虚拟滚动）、`EditableGrid`（行内编辑明细）、`Tree` / `TreeSelect`、`DateRangePicker`、`Lookup`（弹窗选择）、`ConfirmDialog`。这些属于 UI 层，基于 shadcn/ui 与 TanStack Table 自建。
- 请求：axios 拦截器统一处理 401（静默刷新令牌后重试，失败回到登录页）、403、业务错误提示（sonner）。
- 数据：TanStack Query 负责服务端数据缓存，Zustand 只保存会话、权限、页签、界面状态。
- 表单：react-hook-form + zod；低代码运行时根据 PageConfig 动态生成 zod schema，明细表使用 `useFieldArray`。
- 契约：后端 Swagger 生成 OpenAPI，前端用 openapi-typescript 生成类型（脚本 `npm run gen:api`）。
- 纯逻辑放在 `web/src/shared/`：接口类型、请求封装、权限判断、PageConfig 类型与 `validateConfig`、JSON Logic 自定义运算与求值、编码建议。这里不引用 React DOM、组件库和浏览器 API，以后可以整体抽成共享包给移动端使用。
- 手写页面只有：条码生成、条码记录、容器管理（`features/barcode`），现存量、库存流水、锁定管理、越序记录、一致性核对、追溯（`features/inventory`），以及打印设计、单据流转配置、参数中心、任务列表。其余页面一律由低代码渲染。
- 页面只保留帮助操作和理解数据的信息；业务规则通过控件、校验、提交确认和失败反馈体现。

## 15. 测试策略

先写失败测试再实现（TDD）的关键逻辑：

**底座**

- 权限过滤器：有码 / 无码 / 未登录 / 超级管理员；独立权限码；`/auth/me` 按终端过滤菜单。
- 租户过滤：跨租户查询、插入自动赋值、平台表不受影响。
- 数据权限：5 种范围及多角色并集。
- 令牌：刷新轮换、复用检测、吊销；按终端吊销不影响其他终端；单终端单会话开关。
- 编号规则：周期重置、并发生成不重号、事务回滚不占号、流水号用满报错。
- 参数中心：维度优先级回退、分类树向上查找、默认值、缓存失效、命令内快照不变。
- 任务：认领、完成、提报人确认与退回、超时提醒、逐级升级。
- Outbox：同事务写入；重试与失败标记；消费方幂等；TraceId 沿用。

**低代码**

- 配置：`validateConfig`（前后端各一套，共用 JSON 测试用例）；DDL 差异分类；系统表只对扩展列做 DDL；系统字段不能改类型、不能放宽必填。
- 规则：共享 JSON 用例集同时在 Vitest 和 xUnit 中运行，覆盖四则运算、`round`、`sum`、比较、空值、小数精度、`ref.*`、`param.*`；提示级规则的确认流程；必须存在关联单的规则。
- 运行时：主从事务保存及回滚；明细增改删；全空行不落库；乐观并发冲突；状态流转的合法与非法路径（含驳回、关闭、重新打开、撤销明细）；条件和排序字段白名单；EXISTS 语义与 LIKE 转义；错误键名与 400 / 422 / 409 契约。
- 操作：服务端执行顺序；批量部分成功；openPage 写关联；挂起时被拦截。
- 只读：配置只读字段照常保存；权限只读字段的提交值被忽略。
- 命令管线：同一 `Idempotency-Key` 重复提交返回第一次结果并标记 `duplicated`；业务去重键；步骤顺序固定；任一步失败整体回滚；反向操作只追加记录。
- 单据流转：剩余数量正负公式；多约束取最小；共享余量组；待审核单据计入关联数量与释放；并发拉单不超额；超额的禁止、比例、拆单、带原因放行；多来源按顺序分摊；沿关联链回写与冲回；回写不重复累计；槽的唯一写入方；无源单审核权限；`maxTimes` 与 `supersede`；上游保护；自动推单幂等、深度限制、降级为草稿并生成任务且不回滚来源单；定时触发；执行进度与自动关闭。
- 自定义业务状态、记录表汇总、SQL 数据源限制、字段权限裁剪（含导出和打印）。

**基础数据、条码、库存**

- 物料：已有库存或条码时不能改管控类型；单位换算顺序；场景默认仓位解析（优先级、跳过停用和冻结库位、回落）。
- 条码：生成张数与尾数；单品码数量固定为 1；批号码必须有批号；状态迁移只能由单据和条码操作触发；在库条码不能直接作废；拆分、合并、换码后库存不变且关系可追溯；补打不改状态。
- 容器：装箱的各项校验（状态、同仓位、不在其他容器、容量、混装、嵌套层数、不能成环）；拆箱、转箱；单据中扫容器码展开内容物；部分移动时自动拆出；容器没有库存流水。
- 通用入库 / 出库执行：通用门禁逐项生效；未指定仓位时按先进先出推荐；批号码部分出库时自动拆出新码随货出库，原码保留剩余数量；散装品号物料按单位精度校验小数数量。
- 过账内核：各指令对库存数的影响（逐行对照 11.2 的表）；不允许负库存；整批原子；按维度排序加锁；条码与行数量一致性；幂等；冲销及冲销不足时拒绝；冻结库位拦截；锁定数量只能被允许的单据动用。
- 直入直出：出库审核不动库存；两张已审核出库单争用同一批库存时，先执行的成功，后执行的整单失败并提示当前可用量。
- 先进先出：四个级别、排序组合、越序原因与授权、越序记录。
- 一致性核对：C-01～C-04 各自能发现对应的不一致；待核行的可用量按 0 参与分配。

**仓储流程**

- 采购：P1～P5 五条路径的入库上限；严控物料拦截 P1、P2；两个出口共用暂收余量；超收参数；入库审核回写整条链路及反审核冲回；订单自动关闭；可退量。
- 销售：可发数量公式（含未执行发货单的关联数量）；可退量；无源退货权限。
- 其他出入库：累计执行不超过申请；保存即审核参数。
- 调拨：仓间调拨的在途；只有调入方能确认；调入不超过调出；跨仓做移库单被拦截。
- 盘点：盘点单不写库存；冻结与解冻时机；差异原因必填；超阈值必须复盘；只有本盘点的调整单能在冻结范围内执行。
- PDA：缺少幂等键返回 400；超时后只能查询结果；同一条码不能出现在两张未完成的单据里。

集成测试使用 WebApplicationFactory + SQLite 内存库，每个用例独立数据库；并发类用例另外在 SQLite 文件库上运行，验证 `BEGIN IMMEDIATE` 的串行化。

## 16. 分期与验收

| 期 | 内容 | 验收标准 |
|---|---|---|
| 1 | 仓库骨架、AppShell 与通用组件（DataTable、Tree、TreeSelect）、认证、租户、机构 / 岗位 / 用户 / 角色 / 菜单、9 动作权限与独立权限、数据权限、字典 | 两个租户数据互不可见；不同数据范围的角色看到的用户列表符合预期；无权限接口返回 403、按钮不显示 |
| 2 | 日志与 TraceId、编号规则、Outbox、后台作业、参数中心、文件中心、任务 | 四类日志可查询并能按 TraceId 串联；敏感字段已脱敏；并发生成编号不重复；参数按维度回退；任务超时后自动升级 |
| 3 | 低代码基础：两种存储方式（自动建表、绑定系统表框架）、配置面板、发布与 DDL、命令管线、列表页与详情页、多明细表、数据源、`EditableGrid`、错误契约、默认空行 | 用自动建表配置“采购申请（单头 + 申请明细 + 付款计划）”并完成增删改查；用一个示例系统数据源配置绑定页面并增加扩展字段；保存失败时主从都回滚，错误标到对应单元格；有损变更需确认 |
| 4 | 低代码进阶：JSON Logic 规则（含 `ref`、`param`、提示级、必须存在关联单）、审核流程（含驳回、关闭、重新打开、撤销明细）、操作模型与处理器、SQL 数据源、查询方案、列设置、合计、导出、字段权限与两种只读、自定义业务状态、记录表、挂起 | 金额自动计算且前后端一致；状态流转合法、非法路径都正确；按钮按三道判断显示或置灰；挂起后操作被拦截；SQL 数据源不能跨租户、不能写；字段权限在页面、导出、打印中一致 |
| 5 | 打印：模板设计与预览、单据模板与标签模板、打印请求留痕 | 设计模板并绑定页面；批量预览；明细超页自动分页且表头重复；补打写打印请求且不改业务状态 |
| 6 | 基础数据：物料（含管控类型和全部明细页签）、分类、单位换算、仓库库位、场景默认仓位、往来单位、包装规格、容器类型、生产基础、质量基础、首批参数 | 全部通过绑定系统表的低代码页面维护，并可以加扩展列；已有库存的物料不能改管控类型（用测试数据模拟）；场景默认仓位按优先级解析；BOM 循环引用被拒绝；导入整批校验 |
| 7 | 条码中心：条码生成页、条码记录页、打印、补打、作废、拆分、合并、换码、容器装拆转、扫码解析 | 为批号物料生成 1000 张批号码并打印；拆分、合并、换码后关系可追溯；容器装箱的各项校验生效；扫容器码能解析出全部内容物 |
| 8 | 单据流转引擎（在自动建表页面上验证）、拉单、下推、自动推单、定时触发、回写、剩余数量、上查下查 | 用自动建表配置“申请单 → 执行单”，验证剩余数量、多来源分摊、超额策略、回写与冲回、上游保护、自动推单降级为草稿并生成任务、上查下查 |
| 9 | 库存中心与通用单据内核：库存四个数、流水、锁定、在途、通用入库 / 出库执行、过账内核、先进先出、盘点冻结、一致性核对、现存量 / 流水 / 锁定 / 越序 / 核对 / 追溯页面 | 用测试单据类型逐条验证 11.2 的对照表；负库存被拒绝；冲销正确；人为制造不一致后核对能发现并标为待核 |
| 10 | 采购收发（Web）：采购订单、送货单、暂收单、来料检验单、采购入库单、暂收入库单、采购退货单 | P1～P5 五条路径全部跑通，入库上限正确；严控物料拦截；检验合格入库、不合格退货；入库审核回写整条链路，反审核冲回；订单自动关闭 |
| 11 | 销售收发、其他出入库与报废（Web） | 发货执行与可用量不足时的整单失败；销售退货检验后入可用或锁定；申请与执行分离；报废转入报废仓 |
| 12 | 调拨移库、盘点（Web） | 仓间调拨在途与调入方确认；盘点冻结期间普通单据被拦截；差异审批后调整单执行、解冻 |
| 13 | PDA：确定技术栈（Capacitor + React 19）、PDA 底座（登录、菜单、扫码、弱网与幂等），以及第 10～12 期全部流程的 PDA 作业 | 每个流程都能在 PDA 上完成，与 Web 共用领域命令；断网重试不产生重复单据；超时只能查询结果 *(已验收)* |

### 16.1 后续演进路线图：WMS 增强 + QMS 完整化 + MES（基线 `c0aec6b`，2026-12-03）

| 阶段 | 模块 | 核心范围与关键表 / 机制 | 验收要点 |
|---|---|---|---|
| **S0** | 底座加固与规格升版 | 存量库平滑升级（`sys_tenant.enable_mes` 回填 0 与旧库迁移测试）、流转下推占用去重、导入 `partial` 按行跳过并返回全部错误、PDA/看板/前端体验修补、本规格书与 `AGENTS.md` 升版 | 既有第 1–13 期与第 5 阶段治理全回归通过；旧库无损升级可读写 `enable_mes` |
| **S1** | WMS 增强一（预留与拣货波次） | 库存预留（`inv_reservation`，`可用 = 在库 − 锁定 − 预留`，可按参数关闭退回直入直出）、拣货单（`wms_pick_list`）、波次（`wms_wave`）、PDA 拣货/复核/打包作业 | 预留分配/消耗/释放守恒；参数关闭时不写预留且直入直出路径 100% 兼容；波次合并拣货与 PDA 复核打包跑通 |
| **S2** | WMS 增强二（库内策略与报表） | 上架策略、补货规则与任务、ABC 循环盘点、库龄 / 呆滞料 / 收发存汇总报表 | 入库按策略推荐上架库位；低于安全下限触发补货任务；ABC 循环盘点按周期生成盘点计划；报表口径与流水/现存量一致 |
| **S3** | MES 基础与工单展开 | 遵循决策 #79 修订（`sys_tenant.enable_mes` 租户开关裁剪）；BOM/工艺路线版本审核、工作中心与班次、工单（`mes_work_order`）与工序展开（`mes_wo_operation`） | `enable_mes=0` 租户菜单/权限/API/PDA 不可见且零影响；工单下达按生效 BOM 与工艺路线正确展开工序与用料需求 |
| **S4** | MES 投料与 WIP | 生产领料、生产退料、生产补料、倒扣料（结合 `IsBackflush`）与在制品 WIP 账 | 领/退/补料经过统一过账内核；超领受参数与流转约束；倒扣料按工序/完工触发；WIP 投入产出平衡 |
| **S5** | MES 报工、PDA 工位与完工入库 | 派工与报工（`mes_report`）、PDA 工位作业（开工/报工/投料扫码）、完工入库 | 首末序数量约束、合格/报废/返工数量结算、PDA 弱网幂等报工、完工入库自动生成成品条码与库存 |
| **S6** | QMS 检验方案与过程/出货检验 | 统一检验方案（`qm_inspect_plan`）、抽样引擎（固定 / 百分比 / GB/T 2828.1 AQL 与严宽转移）、IPQC / FQC / OQC 与统一门禁 `IQualityGate` | AQL 样本量与 Ac/Re 判定及放宽/正常/加严转移正确；IQC/IPQC/FQC/OQC 共用 `IQualityGate` 阻断未检或不合格放行 |
| **S7** | MES 生产谱系追溯 | 生产谱系追溯（`mes_genealogy`）：串联原料批次/条码 → 领料/投料 → 工序报工 → 成品条码/入库 → 销售发货 | 正向（原料批次追成品与客户）与反向（成品条码追工序、工位、操作员与原料批号）全链路可查 |
| **S8** | QMS 质量闭环与绩效报表 | 质量异常单（NC）、CAPA / 8D 纠正预防措施、供应商质量绩效与质量报表 | 不合格与检验失败可发起 NC 并联动挂起/冻结；CAPA/8D 闭环验证；供应商合格率/PPM 绩效可统计 |
| **S9** *(可选)* | MES 设备与现场精益 | 设备台账、点检与保养计划、安灯（Andon）呼叫与升级、简版 OEE | 仅对开启 `enable_mes` 的租户可见；点检到期提醒、安灯联动任务中心升级、OEE 可用/性能/良率可算 |

每期结束时：后端测试通过，前端 `npm run lint`、`npm run test`、`npm run build` 通过，并手工或自动化走一遍验收场景。

## 17. 风险与应对

| 风险 | 应对 |
|---|---|
| shadcn/ui 缺少后台常用组件（树选择、可编辑表格、日期区间） | 第 1 期先做 DataTable、Tree、TreeSelect，第 3 期做 EditableGrid；统一放在 `components/common/` |
| JSON Logic 前后端结果不一致（浮点与 decimal、空值处理） | 自定义运算两端各实现一份；共享 JSON 用例同时跑 Vitest 和 xUnit；结果按字段精度取整；入库值以后端为准 |
| SQL 数据源的安全风险 | 只有平台超级管理员可配置；语法与关键字校验、强制 `@tenant_id`、参数白名单、只读事务、超时和行数上限；生产环境配置只读连接 |
| SQLite 改列能力有限、不支持行锁 | DDL 执行器按数据库类型实现策略；SQLite 用 `BEGIN IMMEDIATE` 串行化写入；切换数据库时补跑 DDL 和并发测试 |
| hiprint 依赖 jQuery、操作全局 DOM | 只在设计页和预览弹窗中按需加载，组件卸载时销毁 |
| 动态表与 SqlSugar 全局过滤器的结合 | 第 3 期开始时先验证，不行就在动态查询构造器里显式拼接租户和数据权限条件 |
| 低代码绑定系统表时，页面规则与领域门禁不一致 | 明确规定：所有终端都必须遵守的规则只写在领域门禁里；页面规则只做 Web 界面补充校验，并在配置面板上标出“仅 Web 生效” |
| 自动推单形成级联或循环 | 只在事务提交后经 Outbox 异步执行；执行记录唯一键保证幂等；链路深度超过 5 层停止；规则保存时检测环路 |
| 剩余数量、库存并发超额 | 在命令管线中按固定顺序锁定来源行和库存维度后计算；并发场景有专门的集成测试 |
| 库存与条码分层不一致 | 只有过账内核能改库存和条码状态；每天自动核对；不一致时阻断该维度的出库分配，等盘点调整 |
| 范围很大（17 节、13 期） | 每期都能独立验收；第 3～8 期的底座能力不依赖仓储业务，可以先交付；仓储流程从第 10 期开始逐个流程推进 |
| Excel 导入导出、PDA 技术栈、对象存储尚未选型 | 在对应期开始时列出方案和取舍，由你决定后再引入 |
