using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class LowCodeAuditAndHandlerTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class TestRollbackOrderHandler : IPageHandler
    {
        public string PageCode => "audit_order";
        public string Description => "测试事务回滚与生命周期拦截处理器";

        public Task AfterSaveAsync(PageSaveContext context, CancellationToken ct = default)
        {
            if (context.HeaderValues.TryGetValue("supplier_code", out var sup)
                && string.Equals(sup?.ToString(), "ROLLBACK_AFTER", StringComparison.Ordinal))
            {
                throw new BizException("模拟 AfterSave 异常触发回滚", 400, 400);
            }

            return Task.CompletedTask;
        }

        public Task BeforeDeleteAsync(PageDeleteContext context, CancellationToken ct = default)
        {
            if (context.Records.Any(r =>
                    r.TryGetValue("supplier_code", out var sup)
                    && string.Equals(sup?.ToString(), "BLOCK_DELETE", StringComparison.Ordinal)))
            {
                throw new BizException("处理器禁止删除该测试单据", 400, 400);
            }

            return Task.CompletedTask;
        }

        public Task OnStatusChangingAsync(PageStatusChangeContext context, CancellationToken ct = default)
        {
            if (context.ToStatus == 2
                && context.Records.Any(r =>
                    r.TryGetValue("supplier_code", out var sup)
                    && string.Equals(sup?.ToString(), "BLOCK_AUDIT", StringComparison.Ordinal)))
            {
                throw new BizException("处理器拒绝审核该测试单据", 400, 400);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class SeededAuditAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededAuditAppFactory(bool registerRollbackHandler = false)
        {
            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = "true"
                    });
                });

                if (registerRollbackHandler)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.AddScoped<IPageHandler, TestRollbackOrderHandler>();
                    });
                }
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue("后台日志队列应在超时内完成刷新");
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static async Task<string> LoginAndGetTokenAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = "web"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage Authorized(
        HttpMethod method,
        string url,
        string token,
        object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static PageConfig BuildAuditOrderConfig(string code = "audit_order") => new()
    {
        Basic = new PageBasicConfig
        {
            Code = code,
            Name = "审核采购单",
            Layout = "masterDetail",
            Audit = "confirmAudit",
            OpenMode = "tab"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig
                {
                    Code = "order_no",
                    Label = "单据编号",
                    DataType = "string",
                    Length = 64,
                    Control = "serial",
                    Required = true,
                    Unique = true,
                    Default = new FieldDefaultConfig { Type = "serial" },
                    List = new FieldListConfig { Show = true, Sortable = true, QuickFilter = true }
                },
                new FieldConfig
                {
                    Code = "supplier_code",
                    Label = "供应商编码",
                    DataType = "string",
                    Length = 64,
                    Control = "input",
                    Required = true,
                    List = new FieldListConfig { Show = true, Condition = true }
                },
                new FieldConfig
                {
                    Code = "buyer_user_id",
                    Label = "采购员",
                    DataType = "string",
                    Length = 32,
                    Control = "lookup",
                    Source = new DataSourceRef { Type = "entity", Entity = "user" },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "order_date",
                    Label = "订单日期",
                    DataType = "date",
                    Control = "date",
                    Required = true,
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "delivery_date",
                    Label = "交货日期",
                    DataType = "date",
                    Control = "date",
                    Required = true,
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "freight",
                    Label = "运费",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("0").RootElement },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "total_amount",
                    Label = "单据总额",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    Required = true,
                    List = new FieldListConfig { Show = true, Summary = "sum" }
                },
                new FieldConfig
                {
                    Code = "is_urgent",
                    Label = "是否加急",
                    DataType = "bool",
                    Control = "switch",
                    Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("false").RootElement },
                    List = new FieldListConfig { Show = true }
                }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "items",
                Title = "订单明细",
                MinRows = 1,
                AllowAdd = true,
                AllowDelete = true,
                Fields =
                [
                    new FieldConfig { Code = "sku", Label = "物料", DataType = "string", Length = 50, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                    new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal", Required = true },
                    new FieldConfig { Code = "amount", Label = "行金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "money", Required = true }
                ]
            }
        ],
        Actions = new PageActionsConfig
        {
            Builtin = new BuiltinActionsConfig
            {
                Add = true,
                Edit = true,
                Delete = true,
                Export = true,
                Print = true,
                Confirm = true,
                Audit = true
            },
            Custom =
            [
                new CustomActionConfig
                {
                    Code = "recalculate",
                    Label = "重新计算",
                    Position = JsonDocument.Parse("\"toolbar\"").RootElement,
                    Handler = "recalculate",
                    Multiple = true
                },
                new CustomActionConfig
                {
                    Code = "mark_urgent",
                    Label = "标记加急",
                    Position = JsonDocument.Parse("\"row\"").RootElement,
                    Handler = "mark_urgent",
                    Multiple = false
                }
            ]
        },
        Rules =
        [
            new PageRuleConfig
            {
                Id = "r_line_amt",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Logic = JsonDocument.Parse("{\"*\":[{\"var\":\"qty\"},{\"var\":\"price\"}]}").RootElement,
                Trigger = "change"
            },
            new PageRuleConfig
            {
                Id = "r_total_amt",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total_amount",
                Logic = JsonDocument.Parse("{\"+\":[{\"sum\":\"items.amount\"},{\"var\":\"freight\"}]}").RootElement,
                Trigger = "change"
            },
            new PageRuleConfig
            {
                Id = "r_qty_pos",
                Type = "validate",
                Scope = RuleScope.ForDetail("items"),
                Logic = JsonDocument.Parse("{\">\":[{\"var\":\"qty\"},0]}").RootElement,
                Message = "明细数量必须大于 0",
                Trigger = "save"
            },
            new PageRuleConfig
            {
                Id = "r_delivery_ge_order",
                Type = "validate",
                Scope = RuleScope.ForHeader(),
                Logic = JsonDocument.Parse("{\">=\":[{\"var\":\"delivery_date\"},{\"var\":\"order_date\"}]}").RootElement,
                Message = "交货日期不能早于订单日期",
                Trigger = "save"
            }
        ],
        Menu = new PageMenuConfig { ParentId = "0", Sort = 10, Client = "All" }
    };

    private static async Task<string> CreateAndPublishAsync(HttpClient client, string token, PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return pageId;
    }

    [Fact]
    public async Task Publish_WithCircularComputeRules_ShouldBeRejected()
    {
        using var app = new SeededAuditAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        var cyclicConfig = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "cyclic_pub", Name = "循环规则页", Layout = "single", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "a", Label = "字段A", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "b", Label = "字段B", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal" }
                ]
            },
            Rules =
            [
                new PageRuleConfig
                {
                    Id = "r1",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "a",
                    Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"b\"},1]}").RootElement
                },
                new PageRuleConfig
                {
                    Id = "r2",
                    Type = "compute",
                    Scope = RuleScope.ForHeader(),
                    Target = "b",
                    Logic = JsonDocument.Parse("{\"+\":[{\"var\":\"a\"},1]}").RootElement
                }
            ]
        };

        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = cyclicConfig }));
        createRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ComputeValidatePipeline_ReadOnlyHiddenComputeTarget_And_EntitySourceCheck_ShouldWork()
    {
        using var app = new SeededAuditAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        var cfg = BuildAuditOrderConfig();
        var pageId = await CreateAndPublishAsync(client, adminToken, cfg);

        // 1. 校验规则拦截：交货日期早于订单日期
        var badDateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "SUP-01",
            order_date = "2026-11-20",
            delivery_date = "2026-11-10",
            freight = 10m,
            items = new[] { new { sku = "M1", qty = 2, price = 50m } }
        }));
        badDateRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 2. 实体数据源存在性校验：不存在的 buyer_user_id 被拒绝
        var badEntityRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "SUP-01",
            buyer_user_id = "999999999999",
            order_date = "2026-11-10",
            delivery_date = "2026-11-20",
            freight = 10m,
            items = new[] { new { sku = "M1", qty = 2, price = 50m } }
        }));
        badEntityRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. 配置普通用户角色：对 total_amount 设为 Hidden、对 items.amount 设为 ReadOnly，验证后端依然正确计算并入库！
        long tenantId;
        long adminUserId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var adminUser = await db.Queryable<SysUser>().FirstAsync(u => u.TenantId == tenantId && u.Account == "admin");
                adminUserId = adminUser.Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0);
                var menuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode.StartsWith("lc:audit_order:"))
                    .Select(m => m.Id)
                    .ToListAsync();

                var roleId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRole
                {
                    Id = roleId,
                    TenantId = tenantId,
                    Name = "规则受限员",
                    Code = "audit_rule_limited",
                    DataScope = DataScopeType.All,
                    Status = 1
                }).ExecuteCommandAsync();

                foreach (var mId in menuIds)
                {
                    await db.Insertable(new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = roleId,
                        MenuId = mId
                    }).ExecuteCommandAsync();
                }

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "rule_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "规则员",
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = user.Id,
                    RoleId = roleId
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysFieldPerm { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = roleId, PageId = long.Parse(pageId), FieldPath = "header.total_amount", Mode = FieldPermissionMode.Hidden },
                    new SysFieldPerm { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = roleId, PageId = long.Parse(pageId), FieldPath = "details.items.amount", Mode = FieldPermissionMode.ReadOnly }
                }).ExecuteCommandAsync();
            }
        }

        var ruleUserToken = await LoginAndGetTokenAsync(client, "default", "rule_user", "Admin@123");

        // 客户端试图传入错误的 amount/total_amount（甚至被字段权限忽略），后端仍按公式 qty*price 及 sum(items.amount)+freight 计算
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", ruleUserToken, new
        {
            supplier_code = "SUP-CALC",
            buyer_user_id = adminUserId.ToString(),
            order_date = "2026-11-10",
            delivery_date = "2026-11-20",
            freight = 15.50m,
            total_amount = 1.00m,
            items = new[]
            {
                new { sku = "M1", qty = 3, price = 20.10m, amount = 999m },
                new { sku = "M2", qty = 2, price = 10.00m, amount = 999m }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdByLimited = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = createdByLimited.GetProperty("id").GetString()!;

        // Hidden 字段从 rule_user 响应裁剪
        createdByLimited.TryGetProperty("total_amount", out _).Should().BeFalse();

        // Admin 读取：total_amount 应为 3*20.10 + 2*10.00 + 15.50 = 95.80，且包含 updatedByName
        var adminGet = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminGet.GetProperty("total_amount").GetDecimal().Should().Be(95.80m);
        adminGet.GetProperty("createdBy").GetString().Should().NotBeNullOrWhiteSpace();
        adminGet.GetProperty("updatedBy").GetString().Should().NotBeNullOrWhiteSpace();
        adminGet.GetProperty("updatedByName").GetString().Should().Be("规则员");
        var itemAmounts = adminGet.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("amount").GetDecimal()).ToList();
        itemAmounts.Should().BeEquivalentTo([60.30m, 20.00m]);
    }

    [Fact]
    public async Task AuditStateMachine_Permissions_EditDeleteBlock_And_SystemConditions_ShouldWork()
    {
        using var app = new SeededAuditAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await CreateAndPublishAsync(client, adminToken, BuildAuditOrderConfig());

        // 创建仅拥有 select + audit（无 unaudit）的角色用户
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0);
                var auditMenu = await db.Queryable<SysMenu>().FirstAsync(m => !m.IsDeleted && m.PermissionCode == "lc:audit_order:audit");
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => !m.IsDeleted && m.PermissionCode == "lc:audit_order:select");

                var role = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "仅审核员", Code = "only_audit", DataScope = DataScopeType.All, Status = 1 };
                var user = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "auditor_only", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "审核员", Status = 1 };
                await db.Insertable(role).ExecuteCommandAsync();
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = user.Id, RoleId = role.Id }).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = role.Id, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = role.Id, MenuId = auditMenu.Id }
                }).ExecuteCommandAsync();
            }
        }

        var auditorOnlyToken = await LoginAndGetTokenAsync(client, "default", "auditor_only", "Admin@123");

        // 1. 新增待确认单据 (docStatus = 0)
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "SUP-FLOW",
            order_date = "2026-11-01",
            delivery_date = "2026-11-10",
            freight = 0m,
            items = new[] { new { sku = "S1", qty = 1, price = 100m } }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var orderId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 2. 非法跃迁 0 -> 2 直接审核必须被拒
        var skipConfirmRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new
        {
            ids = new[] { orderId },
            to = 2
        }));
        skipConfirmRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 确认 0 -> 1（auditorOnly 有 audit 权限，有权确认）
        var confirmRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", auditorOnlyToken, new
        {
            ids = new[] { orderId },
            to = 1
        }));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmRes.Content.ReadAsStringAsync());

        var afterConfirm = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterConfirm.GetProperty("docStatus").GetInt32().Should().Be(1);
        afterConfirm.GetProperty("rowVersion").GetInt32().Should().Be(2);
        afterConfirm.GetProperty("confirmedBy").GetString().Should().NotBeNullOrWhiteSpace();
        afterConfirm.GetProperty("confirmedAt").GetString().Should().NotBeNullOrWhiteSpace();

        // 4. 已确认状态禁止编辑与删除
        var editConfirmedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/audit_order/{orderId}", adminToken, new
        {
            rowVersion = 2,
            supplier_code = "SUP-EDIT-BLOCKED",
            order_date = "2026-11-01",
            delivery_date = "2026-11-10",
            freight = 0m,
            items = new[] { new { sku = "S1", qty = 2, price = 100m } }
        }));
        editConfirmedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await editConfirmedRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()
            .Should().Be("仅待确认（草稿）状态的单据允许修改，请先取消确认或反审核");

        var delConfirmedRes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/audit_order", adminToken, new { ids = new[] { orderId } }));
        delConfirmedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. auditorOnly 审核 1 -> 2 放行，但无 unaudit 权限尝试反审核 2 -> 1 必须返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", auditorOnlyToken, new
        {
            ids = new[] { orderId },
            to = 2
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", auditorOnlyToken, new
        {
            ids = new[] { orderId },
            to = 1
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var afterAudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterAudit.GetProperty("docStatus").GetInt32().Should().Be(2);
        afterAudit.GetProperty("auditedBy").GetString().Should().NotBeNullOrWhiteSpace();
        afterAudit.GetProperty("auditedAt").GetString().Should().NotBeNullOrWhiteSpace();

        // 7. 分页查询支持 docStatus 与 createdAt 系统字段条件，且返回 summary 字典和 updatedByName
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new object[]
            {
                new { field = "docStatus", op = "eq", value = 2 },
                new { field = "createdAt", op = "between", value = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), valueEnd = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd") }
            }
        }));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageRes.Content.ReadAsStringAsync());
        var pageData = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pageData.GetProperty("total").GetInt32().Should().Be(1);
        pageData.TryGetProperty("summary", out _).Should().BeTrue();
        pageData.GetProperty("items")[0].GetProperty("updatedByName").GetString().Should().Be("审核员");

        // 8. 非法跃迁 2 -> 0 必须被拒
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new
        {
            ids = new[] { orderId },
            to = 0
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 9. 反审核 2 -> 1，再取消确认 1 -> 0，之后允许编辑与删除
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new
        {
            ids = new[] { orderId },
            to = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var afterUnaudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterUnaudit.GetProperty("docStatus").GetInt32().Should().Be(1);
        afterUnaudit.GetProperty("auditedBy").ValueKind.Should().Be(JsonValueKind.Null);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new
        {
            ids = new[] { orderId },
            to = 0
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var afterUnconfirm = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterUnconfirm.GetProperty("docStatus").GetInt32().Should().Be(0);
        afterUnconfirm.GetProperty("confirmedBy").ValueKind.Should().Be(JsonValueKind.Null);

        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/audit_order", adminToken, new { ids = new[] { orderId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 10. 验证操作日志与 DiffLog
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var ops = await db.Queryable<SysOpLog>().Where(o => o.Module == "低代码运行时").ToListAsync();
                ops.Select(o => o.Action).Should().Contain("单据状态流转");
            }
        }
    }

    [Fact]
    public async Task Extensibility_CustomActions_And_HandlerTransactionRollback_ShouldWork()
    {
        using var app = new SeededAuditAppFactory(registerRollbackHandler: true);
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await CreateAndPublishAsync(client, adminToken, BuildAuditOrderConfig());

        // 1. GET /api/v1/lc/extensibility 返回内置处理器与全局操作
        var extRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/extensibility", adminToken));
        extRes.StatusCode.Should().Be(HttpStatusCode.OK, await extRes.Content.ReadAsStringAsync());
        var extData = (await extRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        extData.GetProperty("handlers").EnumerateArray().Select(h => h.GetProperty("pageCode").GetString()!)
            .Should().Contain(["purchase_order", "audit_order"]);
        extData.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("code").GetString()!)
            .Should().Contain(["recalculate", "mark_urgent"]);

        // 2. AfterSaveAsync 抛异常时，单头、明细与 lc_serial_seq 整体回滚
        var rollbackRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "ROLLBACK_AFTER",
            order_date = "2026-11-01",
            delivery_date = "2026-11-10",
            freight = 0m,
            items = new[] { new { sku = "S1", qty = 1, price = 100m } }
        }));
        rollbackRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_audit_order")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_audit_order_items")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_serial_seq")).Should().Be(0);
        }

        // 3. 正常创建两张单据用于自定义操作与处理器拦截测试
        var r1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "BLOCK_DELETE",
            order_date = "2026-11-01",
            delivery_date = "2026-11-10",
            freight = 5m,
            items = new[] { new { sku = "S1", qty = 2, price = 10m } }
        }));
        r1.StatusCode.Should().Be(HttpStatusCode.OK);
        var id1 = (await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var r2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order", adminToken, new
        {
            supplier_code = "BLOCK_AUDIT",
            order_date = "2026-11-01",
            delivery_date = "2026-11-10",
            freight = 0m,
            items = new[] { new { sku = "S2", qty = 3, price = 20m } }
        }));
        r2.StatusCode.Should().Be(HttpStatusCode.OK);
        var id2 = (await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // BeforeDeleteAsync 拦截删除
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/audit_order", adminToken, new { ids = new[] { id1 } })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // OnStatusChangingAsync 拦截审核（确认后尝试审核失败，状态仍为 1）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new { ids = new[] { id2 }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/status", adminToken, new { ids = new[] { id2 }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var checkId2 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{id2}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        checkId2.GetProperty("docStatus").GetInt32().Should().Be(1);

        // 4. mark_urgent multiple=false 传入 2 条记录必须拒绝
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/actions/mark_urgent", adminToken, new
        {
            ids = new[] { id1, id2 }
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 单条执行 mark_urgent 成功
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/actions/mark_urgent", adminToken, new
        {
            ids = new[] { id1 }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var urgentRecord = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{id1}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        urgentRecord.GetProperty("is_urgent").GetBoolean().Should().BeTrue();

        // 5. 批量执行 recalculate（先直接改库制造脏计算值，再通过 recalculate 重算恢复）
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Ado.ExecuteCommandAsync($"UPDATE lc_audit_order SET total_amount = 1.00 WHERE id = {id1}");
        }

        var recalcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/actions/recalculate", adminToken, new
        {
            ids = new[] { id1 }
        }));
        recalcRes.StatusCode.Should().Be(HttpStatusCode.OK, await recalcRes.Content.ReadAsStringAsync());

        var afterRecalc = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/audit_order/{id1}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterRecalc.GetProperty("total_amount").GetDecimal().Should().Be(25.00m);

        // 6. 无 action 权限的用户调用自定义操作返回 403
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0);
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => !m.IsDeleted && m.PermissionCode == "lc:audit_order:select");

                var role = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "无动作权限", Code = "no_action_role", DataScope = DataScopeType.All, Status = 1 };
                var user = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "no_action_user", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "无权操作员", Status = 1 };
                await db.Insertable(role).ExecuteCommandAsync();
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = user.Id, RoleId = role.Id }).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = role.Id, MenuId = viewMenu.Id }).ExecuteCommandAsync();
            }
        }
        var noActionToken = await LoginAndGetTokenAsync(client, "default", "no_action_user", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/audit_order/actions/recalculate", noActionToken, new
        {
            ids = new[] { id1 }
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
