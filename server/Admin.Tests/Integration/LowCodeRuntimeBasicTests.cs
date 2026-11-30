using System.Globalization;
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
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Posts.Entities;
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

public sealed class LowCodeRuntimeBasicTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededRuntimeAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededRuntimeAppFactory()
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

    private static PageConfig BuildPurchaseOrderConfig(
        string code = "purchase_order",
        string name = "采购单",
        bool allowAddItems = true,
        bool allowDeleteItems = true,
        int? itemsMinRows = 1,
        int? paymentsMinRows = null) => new()
        {
            Basic = new PageBasicConfig
            {
                Code = code,
                Name = name,
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer",
                Drawer = new DrawerConfig { Placement = "right", Size = 70 }
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig
                    {
                        Code = "order_no",
                        Label = "采购单号",
                        DataType = "string",
                        Length = 64,
                        Control = "serial",
                        Required = true,
                        Unique = true,
                        Default = new FieldDefaultConfig { Type = "serial" },
                        List = new FieldListConfig { Show = true, Width = 180, Sortable = true, QuickFilter = true }
                    },
                    new FieldConfig
                    {
                        Code = "supplier_code",
                        Label = "供应商编码",
                        DataType = "string",
                        Length = 64,
                        Control = "input",
                        Required = true,
                        List = new FieldListConfig { Show = true, Sortable = true, QuickFilter = true, Condition = true }
                    },
                    new FieldConfig
                    {
                        Code = "amount",
                        Label = "采购总额",
                        DataType = "decimal",
                        Precision = 10,
                        Scale = 2,
                        Control = "money",
                        Required = true,
                        List = new FieldListConfig { Show = true, Sortable = true, Condition = true, Summary = "sum" }
                    },
                    new FieldConfig
                    {
                        Code = "order_date",
                        Label = "单据日期",
                        DataType = "date",
                        Control = "date",
                        Default = new FieldDefaultConfig { Type = "today" },
                        List = new FieldListConfig { Show = true, Sortable = true, Condition = true }
                    },
                    new FieldConfig
                    {
                        Code = "pay_type",
                        Label = "结算方式",
                        DataType = "string",
                        Length = 32,
                        Control = "select",
                        Source = new DataSourceRef { Type = "dict", DictCode = "po_pay_type" },
                        List = new FieldListConfig { Show = true, ColumnFilter = true }
                    },
                    new FieldConfig
                    {
                        Code = "priority",
                        Label = "优先级",
                        DataType = "string",
                        Length = 32,
                        Control = "radio",
                        Source = new DataSourceRef
                        {
                            Type = "options",
                            Options =
                            [
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"normal\"").RootElement, Label = "普通" },
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"high\"").RootElement, Label = "紧急" }
                            ]
                        },
                        Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("\"normal\"").RootElement },
                        List = new FieldListConfig { Show = true, Condition = true }
                    },
                    new FieldConfig
                    {
                        Code = "tags",
                        Label = "标签",
                        DataType = "text",
                        Control = "multiSelect",
                        Source = new DataSourceRef
                        {
                            Type = "options",
                            Options =
                            [
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"vip\"").RootElement, Label = "重点" },
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"urgent\"").RootElement, Label = "加急" },
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"export\"").RootElement, Label = "外贸" }
                            ]
                        },
                        List = new FieldListConfig { Show = true }
                    },
                    new FieldConfig
                    {
                        Code = "is_urgent",
                        Label = "是否加急",
                        DataType = "bool",
                        Control = "switch",
                        Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("false").RootElement },
                        List = new FieldListConfig { Show = true, Condition = true }
                    },
                    new FieldConfig
                    {
                        Code = "buyer_id",
                        Label = "采购员",
                        DataType = "string",
                        Length = 32,
                        Control = "currentUser",
                        Default = new FieldDefaultConfig { Type = "currentUser" },
                        List = new FieldListConfig { Show = true }
                    },
                    new FieldConfig
                    {
                        Code = "remark",
                        Label = "备注",
                        DataType = "string",
                        Length = 20,
                        Control = "input",
                        List = new FieldListConfig { Show = true }
                    }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "items",
                    Title = "采购商品明细",
                    MinRows = itemsMinRows,
                    AllowAdd = allowAddItems,
                    AllowDelete = allowDeleteItems,
                    UniqueBy = ["sku_code"],
                    Fields =
                    [
                        new FieldConfig { Code = "sku_code", Label = "物料编码", DataType = "string", Length = 50, Control = "input", Required = true },
                        new FieldConfig { Code = "sku_name", Label = "物料名称", DataType = "string", Length = 100, Control = "input", Required = true },
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                        new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal", Required = true }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "payments",
                    Title = "付款计划",
                    MinRows = paymentsMinRows,
                    AllowAdd = true,
                    AllowDelete = true,
                    UniqueBy = ["stage_no"],
                    Fields =
                    [
                        new FieldConfig { Code = "stage_no", Label = "期次", DataType = "int", Control = "int", Required = true },
                        new FieldConfig { Code = "pay_amount", Label = "付款金额", DataType = "decimal", Precision = 10, Scale = 2, Control = "money", Required = true },
                        new FieldConfig
                        {
                            Code = "pay_method",
                            Label = "支付方式",
                            DataType = "string",
                            Length = 32,
                            Control = "select",
                            Required = true,
                            Source = new DataSourceRef
                            {
                                Type = "options",
                                Options =
                                [
                                    new DataSourceOptionItem { Value = JsonDocument.Parse("\"bank\"").RootElement, Label = "银行转账" },
                                    new DataSourceOptionItem { Value = JsonDocument.Parse("\"cash\"").RootElement, Label = "现金" }
                                ]
                            }
                        }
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
                Custom = []
            },
            Menu = new PageMenuConfig
            {
                ParentId = "0",
                Icon = "ShoppingCartOutlined",
                Sort = 10,
                Client = "All"
            }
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

    private static async Task SeedPayTypeDictAsync(IServiceProvider services, long tenantId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var dictType = new SysDictType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Name = "采购结算方式",
                Code = "po_pay_type",
                Status = 1
            };
            await db.Insertable(dictType).ExecuteCommandAsync();
            await db.Insertable(new[]
            {
                new SysDictData
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    DictTypeId = dictType.Id,
                    Label = "月结",
                    Value = "monthly",
                    Sort = 1,
                    Status = 1
                },
                new SysDictData
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    DictTypeId = dictType.Id,
                    Label = "预付",
                    Value = "prepay",
                    Sort = 2,
                    Status = 1
                },
                new SysDictData
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    DictTypeId = dictType.Id,
                    Label = "已停用方式",
                    Value = "legacy_disabled",
                    Sort = 3,
                    Status = 0
                }
            }).ExecuteCommandAsync();
        }
    }

    [Fact]
    public async Task MetaAndSnapshotIsolation_ShouldServePublishedVersionOnlyAndVerifyMenuAndPermissions()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        var config = BuildPurchaseOrderConfig();
        var pageId = await CreateAndPublishAsync(client, adminToken, config);

        // 1. 验证菜单及 /auth/me 权限码已生成
        var meJson = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var perms = meJson.GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms.Should().Contain(["lc:purchase_order:select", "lc:purchase_order:create", "lc:purchase_order:update", "lc:purchase_order:delete"]);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var menu = await db.Queryable<SysMenu>().FirstAsync(m => m.LowCodeFormId == long.Parse(pageId) && m.Type == MenuType.Menu && !m.IsDeleted);
            menu.Should().NotBeNull();
            menu!.Path.Should().Be("/lc/purchase_order");
        }

        // 2. 获取运行时 meta
        var metaRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/purchase_order/meta", adminToken));
        metaRes.StatusCode.Should().Be(HttpStatusCode.OK, await metaRes.Content.ReadAsStringAsync());
        var metaData = (await metaRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        metaData.GetProperty("pageId").GetString().Should().Be(pageId);
        metaData.GetProperty("code").GetString().Should().Be("purchase_order");
        metaData.GetProperty("name").GetString().Should().Be("采购单");
        metaData.GetProperty("version").GetInt32().Should().Be(1);
        metaData.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).Should().Contain("lc:purchase_order:create");

        // 3. 修改草稿（不发布）不得影响运行时快照！
        var draftConfig = BuildPurchaseOrderConfig(name: "采购单_草稿未发布改名");
        draftConfig.Header.Fields.Add(new FieldConfig
        {
            Code = "draft_only_field",
            Label = "草稿新字段",
            DataType = "string",
            Length = 50,
            Control = "input"
        });
        var putDraftRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = draftConfig }));
        putDraftRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var metaAfterDraft = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/purchase_order/meta", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        metaAfterDraft.GetProperty("name").GetString().Should().Be("采购单");
        metaAfterDraft.GetProperty("version").GetInt32().Should().Be(1);
        var publishedFieldCodes = metaAfterDraft.GetProperty("config").GetProperty("header").GetProperty("fields")
            .EnumerateArray().Select(f => f.GetProperty("code").GetString()!).ToList();
        publishedFieldCodes.Should().NotContain("draft_only_field");

        // 4. 权限校验：无 lc:purchase_order:add 的普通用户调用 POST 返回 403
        long tenantId;
        long rootOrgId;
        long viewMenuId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                tenantId = tenant.Id;
                var org = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && !o.IsDeleted);
                rootOrgId = org.Id;

                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:select" && !m.IsDeleted);
                viewMenuId = viewMenu.Id;

                var viewerRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Name = "只读采购查看员",
                    Code = "po_viewer",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                var viewerUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrgId,
                    Account = "po_viewer_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "查看员",
                    Status = 1
                };
                await db.Insertable(viewerRole).ExecuteCommandAsync();
                await db.Insertable(viewerUser).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = viewerUser.Id,
                    RoleId = viewerRole.Id
                }).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    RoleId = viewerRole.Id,
                    MenuId = viewMenuId
                }).ExecuteCommandAsync();
            }
        }

        var viewerToken = await LoginAndGetTokenAsync(client, "default", "po_viewer_user", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/purchase_order/meta", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", viewerToken, new { supplier_code = "S1", amount = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task MasterDetailCrud_BothDetails_RollbackAndOptimisticConcurrency409_ShouldWork()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        long defaultTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            }
        }

        await SeedPayTypeDictAsync(app.Factory.Services, defaultTenantId);
        await CreateAndPublishAsync(client, adminToken, BuildPurchaseOrderConfig());

        // 1. 验证第二张明细表（payments）校验失败时，单头与两张明细表均无数据且不占用流水号
        var badPaymentsPayload = new
        {
            supplier_code = "SUP-001",
            amount = 500.00m,
            pay_type = "monthly",
            tags = new[] { "vip" },
            items = new[]
            {
                new { sku_code = "SKU-1", sku_name = "螺丝", qty = 10, price = 50.00m }
            },
            payments = new[]
            {
                new { stage_no = 1, pay_amount = 500.00m, pay_method = "invalid_method" }
            }
        };

        var failCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, badPaymentsPayload));
        failCreateRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_items")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_payments")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_serial_seq")).Should().Be(0);
        }

        // 2. 验证事务内 SQL 约束异常（如在 payments 触发唯一索引/非空异常）整体回滚单头、items 与 lc_serial_seq
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Ado.ExecuteCommandAsync(
                "CREATE UNIQUE INDEX uq_test_payments_stage ON lc_purchase_order_payments (tenant_id, stage_no) WHERE is_deleted = 0");
        }

        var txRollbackPayload = new
        {
            supplier_code = "SUP-TX",
            amount = 200.00m,
            pay_type = "monthly",
            items = new[]
            {
                new { sku_code = "SKU-TX", sku_name = "回滚测试件", qty = 2, price = 100.00m }
            },
            payments = new[]
            {
                new { stage_no = 1, pay_amount = 100.00m, pay_method = "bank" },
                new { stage_no = 2, pay_amount = 100.00m, pay_method = "cash" }
            }
        };

        // 先插入一条占用 stage_no = 2 的孤立明细以触发第二行插入时 DB 异常，验证单头+items+第1行payments+流水号全回滚
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Ado.ExecuteCommandAsync(
                $"INSERT INTO lc_purchase_order_payments (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, header_id, sort, stage_no, pay_amount, pay_method) " +
                $"VALUES (999001, {defaultTenantId}, 1, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 888, 1, 2, 10, 'cash')");
        }

        var txFailRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, txRollbackPayload));
        txFailRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_items")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_payments WHERE header_id <> 888")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_serial_seq")).Should().Be(0);

            await db.Ado.ExecuteCommandAsync("DELETE FROM lc_purchase_order_payments WHERE id = 999001");
            await db.Ado.ExecuteCommandAsync("DROP INDEX uq_test_payments_stage");
        }

        // 3. 正常新增主从单据（单头 + items + payments）
        var createPayload = new
        {
            supplier_code = "SUP-100",
            amount = 350.50m,
            pay_type = "monthly",
            tags = new[] { "vip", "urgent" },
            is_urgent = true,
            remark = "首批采购",
            items = new[]
            {
                new { sku_code = "SKU-A", sku_name = "钢板", qty = 2, price = 100.25m },
                new { sku_code = "SKU-B", sku_name = "铝材", qty = 3, price = 50.00m }
            },
            payments = new[]
            {
                new { stage_no = 1, pay_amount = 150.50m, pay_method = "bank" },
                new { stage_no = 2, pay_amount = 200.00m, pay_method = "cash" }
            }
        };

        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, createPayload));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var created = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        var id = created.GetProperty("id").GetString()!;
        created.GetProperty("rowVersion").GetInt32().Should().Be(1);
        created.GetProperty("docStatus").GetInt32().Should().Be(0);
        var expectedPrefix = $"PURCHASE_ORDER-{DateTime.UtcNow:yyyyMMdd}-0001";
        var orderNo = created.GetProperty("order_no").GetString()!;
        orderNo.Should().Be(expectedPrefix);
        created.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!).Should().BeEquivalentTo(["vip", "urgent"]);
        created.GetProperty("is_urgent").GetBoolean().Should().BeTrue();
        created.GetProperty("buyer_id").GetString().Should().NotBeNullOrWhiteSpace();

        var createdItems = created.GetProperty("items").EnumerateArray().ToList();
        createdItems.Should().HaveCount(2);
        createdItems[0].GetProperty("sort").GetInt32().Should().Be(1);
        createdItems[1].GetProperty("sort").GetInt32().Should().Be(2);
        var item1Id = createdItems[0].GetProperty("id").GetString()!;

        var createdPayments = created.GetProperty("payments").EnumerateArray().ToList();
        createdPayments.Should().HaveCount(2);
        var pay1Id = createdPayments[0].GetProperty("id").GetString()!;

        // 4. GET /{id} 验证详情
        var getRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{id}", adminToken));
        getRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = (await getRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        fetched.GetProperty("id").GetString().Should().Be(id);
        fetched.GetProperty("items").GetArrayLength().Should().Be(2);
        fetched.GetProperty("payments").GetArrayLength().Should().Be(2);

        // 5. PUT /{id} 同时增/改/删两张明细表，验证版本号递增与软删除
        var updatePayload = new
        {
            rowVersion = 1,
            supplier_code = "SUP-100-REV",
            amount = 420.00m,
            pay_type = "prepay",
            tags = new[] { "export" },
            is_urgent = false,
            remark = "修改后备注",
            items = new object[]
            {
                new { id = item1Id, sku_code = "SKU-A", sku_name = "精钢板", qty = 4, price = 80.00m },
                new { sku_code = "SKU-C", sku_name = "铜线", qty = 1, price = 100.00m }
            },
            payments = new object[]
            {
                new { id = pay1Id, stage_no = 1, pay_amount = 220.00m, pay_method = "bank" },
                new { stage_no = 3, pay_amount = 200.00m, pay_method = "bank" }
            }
        };

        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/purchase_order/{id}", adminToken, updatePayload));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());
        var updated = (await updateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        updated.GetProperty("rowVersion").GetInt32().Should().Be(2);
        updated.GetProperty("order_no").GetString().Should().Be(orderNo);
        updated.GetProperty("supplier_code").GetString().Should().Be("SUP-100-REV");

        var updatedItems = updated.GetProperty("items").EnumerateArray().ToList();
        updatedItems.Should().HaveCount(2);
        updatedItems[0].GetProperty("id").GetString().Should().Be(item1Id);
        updatedItems[0].GetProperty("sku_name").GetString().Should().Be("精钢板");
        updatedItems[1].GetProperty("sku_code").GetString().Should().Be("SKU-C");

        var updatedPayments = updated.GetProperty("payments").EnumerateArray().ToList();
        updatedPayments.Should().HaveCount(2);
        updatedPayments[0].GetProperty("id").GetString().Should().Be(pay1Id);
        updatedPayments[0].GetProperty("pay_amount").GetDecimal().Should().Be(220.00m);
        updatedPayments[1].GetProperty("stage_no").GetInt32().Should().Be(3);

        // 6. 乐观并发冲突：再次以过期 rowVersion = 1 提交 PUT 必须返回 409
        var conflictRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/purchase_order/{id}", adminToken, updatePayload));
        conflictRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflictJson = await conflictRes.Content.ReadFromJsonAsync<JsonElement>();
        conflictJson.GetProperty("code").GetInt32().Should().Be(409);
        conflictJson.GetProperty("message").GetString().Should().Be("数据已被他人修改，请刷新后重试");

        // 7. 批量软删除（使用字符串 ID 验证 LongToStringJsonConverter）
        var delRes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/purchase_order", adminToken, new
        {
            ids = new[] { id }
        }));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, await delRes.Content.ReadAsStringAsync());

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{id}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order WHERE is_deleted = 0")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_items WHERE is_deleted = 0")).Should().Be(0);
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_purchase_order_payments WHERE is_deleted = 0")).Should().Be(0);
        }

        // 8. 验证变更日志 sys_log_diff 与操作日志 sys_log_op
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var diffs = await db.Queryable<SysDiffLog>()
                    .Where(d => d.TableName.StartsWith("lc_purchase_order"))
                    .ToListAsync();
                diffs.Should().Contain(d => d.TableName == "lc_purchase_order" && d.DiffType == "Insert");
                diffs.Should().Contain(d => d.TableName == "lc_purchase_order" && d.DiffType == "Update");
                diffs.Should().Contain(d => d.TableName == "lc_purchase_order" && d.DiffType == "Delete");
                diffs.Should().Contain(d => d.TableName == "lc_purchase_order_items" && d.DiffType == "Insert");
                diffs.Should().Contain(d => d.TableName == "lc_purchase_order_payments" && d.DiffType == "Insert");

                var ops = await db.Queryable<SysOpLog>()
                    .Where(o => o.Module == "低代码运行时")
                    .ToListAsync();
                ops.Select(o => o.Action).Should().Contain(["新增单据", "编辑单据", "删除单据"]);
            }
        }
    }

    [Fact]
    public async Task QueryPageWhitelist_OperatorsAndValidationConstraints_ShouldBehaveCorrectly()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        long defaultTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            }
        }
        await SeedPayTypeDictAsync(app.Factory.Services, defaultTenantId);

        var cfg = BuildPurchaseOrderConfig();
        await CreateAndPublishAsync(client, adminToken, cfg);

        // 1. 写入校验规则验证：
        // - 停用字典值被拒绝
        var disabledDictRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-V1",
            amount = 100m,
            pay_type = "legacy_disabled",
            items = new[] { new { sku_code = "S1", sku_name = "N1", qty = 1, price = 100m } }
        }));
        disabledDictRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // - decimal 超出精度 / 小数位被拒绝
        var badDecimalRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-V2",
            amount = 100.123m,
            items = new[] { new { sku_code = "S1", sku_name = "N1", qty = 1, price = 100m } }
        }));
        badDecimalRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // - string 超出 Length (remark max 20) 被拒绝
        var badLenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-V3",
            amount = 100m,
            remark = new string('A', 21),
            items = new[] { new { sku_code = "S1", sku_name = "N1", qty = 1, price = 100m } }
        }));
        badLenRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // - 明细 minRows = 1 校验与 uniqueBy 重复行校验
        var emptyItemsRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-V4",
            amount = 100m,
            items = Array.Empty<object>()
        }));
        emptyItemsRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var dupUniqueByRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-V5",
            amount = 100m,
            items = new[]
            {
                new { sku_code = "DUP-SKU", sku_name = "A", qty = 1, price = 50m },
                new { sku_code = "DUP-SKU", sku_name = "B", qty = 1, price = 50m }
            }
        }));
        dupUniqueByRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 插入 3 条合法单据测试查询运算符与排序白名单
        var payloads = new[]
        {
            new
            {
                supplier_code = "ALPHA-01",
                amount = 100.00m,
                order_date = "2026-11-01",
                pay_type = "monthly",
                priority = "normal",
                is_urgent = false,
                remark = (string?)"单据一",
                items = new[] { new { sku_code = "A1", sku_name = "商品1", qty = 1, price = 100m } }
            },
            new
            {
                supplier_code = "BETA-02",
                amount = 250.00m,
                order_date = "2026-11-15",
                pay_type = "prepay",
                priority = "high",
                is_urgent = true,
                remark = (string?)null,
                items = new[] { new { sku_code = "B1", sku_name = "商品2", qty = 1, price = 250m } }
            },
            new
            {
                supplier_code = "GAMMA-03",
                amount = 500.00m,
                order_date = "2026-11-30",
                pay_type = "monthly",
                priority = "high",
                is_urgent = false,
                remark = (string?)"单据三",
                items = new[] { new { sku_code = "G1", sku_name = "商品3", qty = 1, price = 500m } }
            }
        };

        foreach (var p in payloads)
        {
            (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, p)))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // contains + keyword + sortBy
        var q1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "supplier_code", op = "contains", value = "BETA" } }
        }));
        q1.StatusCode.Should().Be(HttpStatusCode.OK);
        var q1Items = (await q1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        q1Items.Should().ContainSingle();
        q1Items[0].GetProperty("supplier_code").GetString().Should().Be("BETA-02");

        // between + gt + neq + eq + isEmpty
        var qBetween = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new object[]
            {
                new { field = "amount", op = "between", value = 100, valueEnd = 300 },
                new { field = "priority", op = "neq", value = "normal" }
            },
            sortBy = "amount",
            sortDesc = false
        }));
        qBetween.StatusCode.Should().Be(HttpStatusCode.OK);
        var qBetweenItems = (await qBetween.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        qBetweenItems.Should().ContainSingle();
        qBetweenItems[0].GetProperty("supplier_code").GetString().Should().Be("BETA-02");

        var qGtLt = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new object[]
            {
                new { field = "amount", op = "gt", value = 100 },
                new { field = "amount", op = "lt", value = 500 },
                new { field = "is_urgent", op = "eq", value = true }
            }
        }));
        qGtLt.StatusCode.Should().Be(HttpStatusCode.OK);
        (await qGtLt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        var qEmpty = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new object[]
            {
                new { field = "pay_type", op = "isEmpty" }
            }
        }));
        qEmpty.StatusCode.Should().Be(HttpStatusCode.OK);
        (await qEmpty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("total").GetInt32().Should().Be(0);

        // 白名单拦截：不可过滤字段 remark 返回 400
        var badFilterRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "remark", op = "contains", value = "单据" } }
        }));
        badFilterRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 白名单拦截：不可排序字段 remark 返回 400
        var badSortRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            sortBy = "remark",
            sortDesc = true
        }));
        badSortRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 默认允许的系统排序字段 createdAt 应正常返回 200
        var sysSortRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            sortBy = "createdAt",
            sortDesc = true
        }));
        sysSortRes.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TenantAndDataScopeIsolation_ShouldRestrictRecordsAndOptions()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();

        var defaultAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // 两个租户分别发布 supplier 页面（用于测试 page 数据源）与 purchase_order 页面
        var supplierCfg = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "supplier", Name = "供应商", Layout = "single", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "code", Label = "编码", DataType = "string", Length = 50, Control = "input", Required = true, Unique = true, List = new FieldListConfig { Show = true, QuickFilter = true } },
                    new FieldConfig { Code = "name", Label = "名称", DataType = "string", Length = 100, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true } },
                    new FieldConfig { Code = "contact", Label = "联系人", DataType = "string", Length = 50, Control = "input", List = new FieldListConfig { Show = true } }
                ]
            },
            Actions = new PageActionsConfig { Builtin = new BuiltinActionsConfig { Add = true, Edit = true, Delete = true } },
            Menu = new PageMenuConfig { ParentId = "0", Sort = 5, Client = "All" }
        };

        await CreateAndPublishAsync(client, defaultAdminToken, supplierCfg);

        var poCfg = BuildPurchaseOrderConfig(itemsMinRows: null);
        await CreateAndPublishAsync(client, defaultAdminToken, poCfg);

        // 演示租户发布自有页面并验证独立物理表与同租户隔离
        var demoSupplierCfg = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "demo_supplier", Name = "演示供应商", Layout = "single", Audit = "none", OpenMode = "drawer" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "code", Label = "编码", DataType = "string", Length = 50, Control = "input", Required = true, Unique = true, List = new FieldListConfig { Show = true, QuickFilter = true } },
                    new FieldConfig { Code = "name", Label = "名称", DataType = "string", Length = 100, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true } }
                ]
            },
            Actions = new PageActionsConfig { Builtin = new BuiltinActionsConfig { Add = true, Edit = true, Delete = true } },
            Menu = new PageMenuConfig { ParentId = "0", Sort = 6, Client = "All" }
        };
        await CreateAndPublishAsync(client, demoAdminToken, demoSupplierCfg);

        // 在默认租户下创建 OrgA、OrgB、两个部门用户（DataScopeType.Org）及一个仅本人数据用户（DataScopeType.Self）
        long defaultTenantId, demoTenantId, orgAId, orgBId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                demoTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "demo" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenantId && o.ParentId == 0 && !o.IsDeleted);

                orgAId = SnowFlakeSingle.Instance.NextId();
                orgBId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new[]
                {
                    new SysOrg { Id = orgAId, TenantId = defaultTenantId, ParentId = rootOrg.Id, Name = "华东采购部", Code = "ORG_EAST", TreePath = $"{rootOrg.TreePath}{orgAId}/", Status = 1, Sort = 1 },
                    new SysOrg { Id = orgBId, TenantId = defaultTenantId, ParentId = rootOrg.Id, Name = "华南采购部", Code = "ORG_SOUTH", TreePath = $"{rootOrg.TreePath}{orgBId}/", Status = 1, Sort = 2 }
                }).ExecuteCommandAsync();

                var post = new SysPost
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenantId,
                    Name = "高级采购",
                    Code = "SR_BUYER",
                    Status = 1,
                    Sort = 1
                };
                await db.Insertable(post).ExecuteCommandAsync();

                await db.Insertable(new SysPost
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = demoTenantId,
                    Name = "演示岗位",
                    Code = "DEMO_POST",
                    Status = 1,
                    Sort = 1
                }).ExecuteCommandAsync();

                var poMenuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && (m.PermissionCode.StartsWith("lc:purchase_order:") || m.PermissionCode.StartsWith("lc:supplier:")))
                    .Select(m => m.Id)
                    .ToListAsync();

                var orgRole = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, Name = "部门采购", Code = "dept_buyer", DataScope = DataScopeType.Org, Status = 1 };
                var selfRole = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, Name = "个人采购", Code = "self_buyer", DataScope = DataScopeType.Self, Status = 1 };
                await db.Insertable(new[] { orgRole, selfRole }).ExecuteCommandAsync();

                var roleMenus = new List<SysRoleMenu>();
                foreach (var mId in poMenuIds)
                {
                    roleMenus.Add(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, RoleId = orgRole.Id, MenuId = mId });
                    roleMenus.Add(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, RoleId = selfRole.Id, MenuId = mId });
                }
                await db.Insertable(roleMenus).ExecuteCommandAsync();

                var userA = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, OrgId = orgAId, Account = "buyer_east", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "华东张三", Status = 1 };
                var userA2 = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, OrgId = orgAId, Account = "buyer_east_2", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "华东李四", Status = 1 };
                var userB = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, OrgId = orgBId, Account = "buyer_south", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "华南王五", Status = 1 };
                await db.Insertable(new[] { userA, userA2, userB }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, UserId = userA.Id, RoleId = orgRole.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, UserId = userA2.Id, RoleId = selfRole.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenantId, UserId = userB.Id, RoleId = orgRole.Id }
                }).ExecuteCommandAsync();
            }
        }

        await SeedPayTypeDictAsync(app.Factory.Services, defaultTenantId);

        var eastToken = await LoginAndGetTokenAsync(client, "default", "buyer_east", "Admin@123");
        var eastSelfToken = await LoginAndGetTokenAsync(client, "default", "buyer_east_2", "Admin@123");
        var southToken = await LoginAndGetTokenAsync(client, "default", "buyer_south", "Admin@123");

        // 写入供应商：OrgA 一个、OrgB 一个、并在物理表写入一条 demo 租户的同编码数据验证物理表租户隔离
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/supplier", eastToken, new { code = "SUP-EAST", name = "华东供应商", contact = "张经理" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/supplier", southToken, new { code = "SUP-SOUTH", name = "华南供应商", contact = "王经理" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/demo_supplier", demoAdminToken, new { code = "SUP-DEMO", name = "演示租户供应商" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 在 lc_supplier 物理表直接写入另一租户的同编码记录，验证 default 租户既不冲突也不泄露
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Ado.ExecuteCommandAsync(
                $"INSERT INTO lc_supplier (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, code, name, contact) " +
                $"VALUES (888001, {demoTenantId}, 1, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 'SUP-OTHER-TENANT', '其他租户供应商', '隐身')");
        }

        // 写入采购单：OrgA(buyer_east) 一条、OrgA(buyer_east_2) 一条、OrgB(buyer_south) 一条
        var poEastRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", eastToken, new { supplier_code = "SUP-EAST", amount = 100m }));
        var poEastId = (await poEastRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var poEastSelfRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", eastSelfToken, new { supplier_code = "SUP-EAST-SELF", amount = 150m }));
        var poEastSelfId = (await poEastSelfRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var poSouthRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", southToken, new { supplier_code = "SUP-SOUTH", amount = 200m }));
        var poSouthId = (await poSouthRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 1. DataScope.Org 验证：buyer_east 能看 OrgA 的 2 条，不能看 OrgB 的记录
        var eastPage = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", eastToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>();
        eastPage.GetProperty("data").GetProperty("total").GetInt32().Should().Be(2);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{poSouthId}", eastToken))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/purchase_order", eastToken, new { ids = new[] { poSouthId } }))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // default 租户中仍可新建编码为 SUP-OTHER-TENANT 的供应商（Unique 按租户隔离）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/supplier", eastToken, new { code = "SUP-OTHER-TENANT", name = "本租户同名编码供应商", contact = "李经理" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. DataScope.Self 验证：buyer_east_2 只能看自己创建的 1 条
        var selfPage = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", eastSelfToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>();
        selfPage.GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);
        selfPage.GetProperty("data").GetProperty("items")[0].GetProperty("id").GetString().Should().Be(poEastSelfId);

        // 3. 跨租户隔离验证：demoAdmin 看不到 default 租户的单据与页面
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{poEastId}", demoAdminToken))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", demoAdminToken, new { page = 1, pageSize = 20 }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/supplier/888001", defaultAdminToken))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 4. /api/v1/lc/options 四类数据源验证（dict / options / page / entity）
        // 4a. dict（仅返回启用字典项，不含 legacy_disabled）
        var dictOptRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new { type = "dict", dictCode = "po_pay_type" },
            page = 1,
            pageSize = 20
        }));
        dictOptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dictItems = (await dictOptRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        dictItems.Should().HaveCount(2);
        dictItems.Select(x => x.GetProperty("value").GetString()!).Should().NotContain("legacy_disabled");

        // 4b. options（支持 keyword 与 values 回显）
        var staticOptRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new
            {
                type = "options",
                options = new[]
                {
                    new { value = "normal", label = "普通" },
                    new { value = "high", label = "紧急" }
                }
            },
            keyword = "紧"
        }));
        staticOptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var staticItems = (await staticOptRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        staticItems.Should().ContainSingle();
        staticItems[0].GetProperty("value").GetString().Should().Be("high");

        // 4c. page（尊重租户 + DataScope + fill raw 字段）
        var pageOptRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new
            {
                type = "page",
                pageCode = "supplier",
                valueField = "code",
                labelField = "name",
                fill = new Dictionary<string, string> { ["supplier_name"] = "name", ["contact"] = "contact" }
            },
            page = 1,
            pageSize = 20
        }));
        pageOptRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageOptRes.Content.ReadAsStringAsync());
        var pageOptItems = (await pageOptRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        pageOptItems.Should().Contain(x =>
            x.GetProperty("value").GetString() == "SUP-EAST"
            && x.GetProperty("label").GetString() == "华东供应商"
            && x.GetProperty("raw").GetProperty("contact").GetString() == "张经理");
        pageOptItems.Should().NotContain(x => x.GetProperty("value").GetString() == "SUP-SOUTH");
        pageOptItems.Should().NotContain(x => x.GetProperty("value").GetString() == "SUP-DEMO");

        // 4d. entity（user / org / post 遵守租户与 DataScope）
        var userEntityRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new { type = "entity", entity = "user" },
            page = 1,
            pageSize = 20
        }));
        userEntityRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var userLabels = (await userEntityRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().Select(x => x.GetProperty("label").GetString()!).ToList();
        userLabels.Should().Contain(["华东张三", "华东李四"]);
        userLabels.Should().NotContain("华南王五");
        userLabels.Should().NotContain("演示租户管理员");

        var orgEntityRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new { type = "entity", entity = "org" },
            page = 1,
            pageSize = 20
        }));
        orgEntityRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var orgLabels = (await orgEntityRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().Select(x => x.GetProperty("label").GetString()!).ToList();
        orgLabels.Should().ContainSingle().Which.Should().Be("华东采购部");

        var postEntityRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", eastToken, new
        {
            source = new { type = "entity", entity = "post" },
            page = 1,
            pageSize = 20
        }));
        postEntityRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var postLabels = (await postEntityRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().Select(x => x.GetProperty("label").GetString()!).ToList();
        postLabels.Should().Contain("高级采购");
        postLabels.Should().NotContain("演示岗位");
    }

    [Fact]
    public async Task FieldPermissionsHiddenReadOnly_CustomSerialTemplate_And_DetailRestrictions_ShouldWork()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        var cfg = BuildPurchaseOrderConfig(
            allowAddItems: false,
            allowDeleteItems: false,
            itemsMinRows: null);
        cfg.Header.Fields.First(f => f.Code == "order_no").Default = new FieldDefaultConfig
        {
            Type = "serial",
            Value = JsonDocument.Parse("\"PO-{yyyyMM}-{seq:5}\"").RootElement
        };

        var pageId = await CreateAndPublishAsync(client, adminToken, cfg);

        // 验证自定义流水号模板及 allowAdd = false
        var disallowAddRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-CS",
            amount = 100m,
            items = new[] { new { sku_code = "S1", sku_name = "测试", qty = 1, price = 100m } }
        }));
        disallowAddRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var okCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order", adminToken, new
        {
            supplier_code = "SUP-CS",
            amount = 100m,
            remark = "初始备注"
        }));
        okCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await okCreateRes.Content.ReadAsStringAsync());
        var created = (await okCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = created.GetProperty("id").GetString()!;
        created.GetProperty("order_no").GetString().Should().Be($"PO-{DateTime.UtcNow:yyyyMM}-00001");

        // 创建普通角色并授予 Hidden(amount) 与 ReadOnly(remark)
        long tenantId;
        long roleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);
                var poMenuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode.StartsWith("lc:purchase_order:"))
                    .Select(m => m.Id)
                    .ToListAsync();

                roleId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRole
                {
                    Id = roleId,
                    TenantId = tenantId,
                    Name = "受限操作员",
                    Code = "po_limited",
                    DataScope = DataScopeType.All,
                    Status = 1
                }).ExecuteCommandAsync();

                foreach (var mId in poMenuIds)
                {
                    await db.Insertable(new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = roleId,
                        MenuId = mId
                    }).ExecuteCommandAsync();
                }

                var limitedUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "po_limited_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "受限用户",
                    Status = 1
                };
                await db.Insertable(limitedUser).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = limitedUser.Id,
                    RoleId = roleId
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysFieldPerm { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = roleId, PageId = long.Parse(pageId), FieldPath = "header.amount", Mode = FieldPermissionMode.Hidden },
                    new SysFieldPerm { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = roleId, PageId = long.Parse(pageId), FieldPath = "header.remark", Mode = FieldPermissionMode.ReadOnly }
                }).ExecuteCommandAsync();
            }
        }

        var limitedToken = await LoginAndGetTokenAsync(client, "default", "po_limited_user", "Admin@123");

        // Hidden 字段从列表与详情裁剪，且不可用于查询或排序
        var detailJson = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{orderId}", limitedToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        detailJson.TryGetProperty("amount", out _).Should().BeFalse();

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", limitedToken, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "amount", op = "gt", value = 10 } }
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/purchase_order/page", limitedToken, new
        {
            page = 1,
            pageSize = 10,
            sortBy = "amount",
            sortDesc = true
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // PUT 时忽略 Hidden(amount) 与 ReadOnly(remark) 的篡改尝试
        var putLimitedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/purchase_order/{orderId}", limitedToken, new
        {
            rowVersion = 1,
            supplier_code = "SUP-CS-UPDATED",
            amount = 99999.99m,
            remark = "试图篡改只读备注"
        }));
        putLimitedRes.StatusCode.Should().Be(HttpStatusCode.OK, await putLimitedRes.Content.ReadAsStringAsync());

        var adminVerify = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/purchase_order/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminVerify.GetProperty("supplier_code").GetString().Should().Be("SUP-CS-UPDATED");
        adminVerify.GetProperty("amount").GetDecimal().Should().Be(100m);
        adminVerify.GetProperty("remark").GetString().Should().Be("初始备注");
    }
}
