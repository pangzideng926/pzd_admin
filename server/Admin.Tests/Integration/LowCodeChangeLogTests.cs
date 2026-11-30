using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 低代码单据字段级变更异动记录（<c>lc_change_log</c>）、全链路运行时埋点、查询 API 与权限裁剪集成测试。
/// </summary>
public sealed class LowCodeChangeLogTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class TestAuditRollbackHandler : IPageHandler
    {
        public string PageCode => "cl_order";
        public string Description => "测试字段变更日志与事务回滚处理器";

        public Task AfterSaveAsync(PageSaveContext context, CancellationToken ct = default)
        {
            if (context.HeaderValues.TryGetValue("supplier_code", out var sup)
                && string.Equals(sup?.ToString(), "ROLLBACK_AFTER", StringComparison.Ordinal))
            {
                throw new BizException("模拟 AfterSave 异常触发回滚", 400, 400);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class TestNoopCheckAction : IPageAction
    {
        public string Code => "noop_check";
        public string Label => "核验无改动";
        public string PageCode => "cl_order";
        public string Description => "仅执行核验不改动单据字段的自定义操作";

        public Task<object?> ExecuteAsync(PageActionContext context, CancellationToken ct = default)
            => Task.FromResult<object?>(new { checkedCount = context.Records.Count });
    }

    private sealed class SeededAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededAppFactory(bool registerExtensions = false)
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

                if (registerExtensions)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.AddScoped<IPageHandler, TestAuditRollbackHandler>();
                        services.AddScoped<IPageAction, TestNoopCheckAction>();
                    });
                }
            });
        }

        public HttpClient CreateClient()
        {
            var client = Factory.CreateClient();
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(typeof(LcChangeLog));
            return client;
        }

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

    private static PageConfig BuildOrderConfig(string code = "cl_order") => new()
    {
        Basic = new PageBasicConfig
        {
            Code = code,
            Name = "异动测试采购单",
            Layout = "masterDetail",
            Audit = "confirmAudit",
            OpenMode = "drawer"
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
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "priority",
                    Label = "优先级",
                    DataType = "string",
                    Length = 32,
                    Control = "select",
                    Source = new DataSourceRef { Type = "dict", DictCode = "cl_priority" },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "pay_method",
                    Label = "付款方式",
                    DataType = "string",
                    Length = 32,
                    Control = "select",
                    Source = new DataSourceRef
                    {
                        Type = "options",
                        Options =
                        [
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"cash\"").RootElement, Label = "现金" },
                            new DataSourceOptionItem { Value = JsonDocument.Parse("\"bank\"").RootElement, Label = "转账" }
                        ]
                    },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "amount",
                    Label = "采购金额",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    Required = true,
                    List = new FieldListConfig { Show = true, Summary = "sum" }
                },
                new FieldConfig
                {
                    Code = "cost_secret",
                    Label = "内部底价",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "is_urgent",
                    Label = "是否加急",
                    DataType = "bool",
                    Control = "switch",
                    Default = new FieldDefaultConfig { Type = "const", Value = JsonDocument.Parse("false").RootElement },
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "order_date",
                    Label = "单据日期",
                    DataType = "date",
                    Control = "date",
                    Required = true,
                    List = new FieldListConfig { Show = true }
                },
                new FieldConfig
                {
                    Code = "remark",
                    Label = "备注",
                    DataType = "string",
                    Length = 200,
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
                Title = "采购明细",
                AllowAdd = true,
                AllowDelete = true,
                Fields =
                [
                    new FieldConfig { Code = "sku", Label = "物料编码", DataType = "string", Length = 64, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                    new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal", Required = true },
                    new FieldConfig { Code = "unit_cost", Label = "明细成本", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal" },
                    new FieldConfig
                    {
                        Code = "line_type",
                        Label = "行类型",
                        DataType = "string",
                        Length = 32,
                        Control = "select",
                        Source = new DataSourceRef
                        {
                            Type = "options",
                            Options =
                            [
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"std\"").RootElement, Label = "标准" },
                                new DataSourceOptionItem { Value = JsonDocument.Parse("\"gift\"").RootElement, Label = "赠品" }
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
                Confirm = true,
                Audit = true
            },
            Custom =
            [
                new CustomActionConfig { Code = "mark_urgent", Label = "标记加急", Handler = "mark_urgent", Multiple = false },
                new CustomActionConfig { Code = "noop_check", Label = "核验无改动", Handler = "noop_check", Multiple = true }
            ]
        },
        Menu = new PageMenuConfig { ParentId = "0", Sort = 30, Client = "All" }
    };

    private static async Task<long> CreateAndPublishAsync(HttpClient client, string token, PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageIdStr = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageIdStr}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return long.Parse(pageIdStr, CultureInfo.InvariantCulture);
    }

    private static async Task SeedPriorityDictAsync(SeededAppFactory app)
    {
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            var dictType = new SysDictType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Name = "采购优先级",
                Code = "cl_priority",
                Status = 1
            };
            await db.Insertable(dictType).ExecuteCommandAsync();
            await db.Insertable(new[]
            {
                new SysDictData { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, DictTypeId = dictType.Id, Label = "普通", Value = "normal", Sort = 1, Status = 1 },
                new SysDictData { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, DictTypeId = dictType.Id, Label = "紧急", Value = "urgent", Sort = 2, Status = 1 }
            }).ExecuteCommandAsync();
        }
    }

    [Fact]
    public async Task FullLifecycle_CreateEditStatusActionDelete_ShouldRecordAccurateDiffsAndSystemLogs()
    {
        using var app = new SeededAppFactory(registerExtensions: true);
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await SeedPriorityDictAsync(app);
        await CreateAndPublishAsync(client, adminToken, BuildOrderConfig());

        // 1. 新增单据（含 dict/options/bool/date/decimal 与空 remark）
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order", adminToken, new
        {
            supplier_code = "SUP-001",
            priority = "normal",
            pay_method = "cash",
            amount = 100.00m,
            cost_secret = 80.00m,
            is_urgent = false,
            order_date = "2026-11-01",
            remark = "",
            items = new[]
            {
                new { sku = "SKU-1", qty = 2, price = 20.00m, unit_cost = 10.00m, line_type = "std" },
                new { sku = "SKU-2", qty = 1, price = 30.00m, unit_cost = 15.00m, line_type = "std" },
                new { sku = "SKU-3", qty = 5, price = 6.00m, unit_cost = 3.00m, line_type = "gift" }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdData = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = createdData.GetProperty("id").GetString()!;
        var createdItems = createdData.GetProperty("items").EnumerateArray().ToList();
        var item1Id = createdItems[0].GetProperty("id").GetString()!;
        var item2Id = createdItems[1].GetProperty("id").GetString()!;
        var item3Id = createdItems[2].GetProperty("id").GetString()!;

        // 验证新增异动日志
        var afterCreateLogsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", adminToken));
        afterCreateLogsRes.StatusCode.Should().Be(HttpStatusCode.OK, await afterCreateLogsRes.Content.ReadAsStringAsync());
        var afterCreateData = (await afterCreateLogsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterCreateData.GetProperty("total").GetInt32().Should().Be(1);

        var createBatch = afterCreateData.GetProperty("items")[0];
        createBatch.GetProperty("action").GetString().Should().Be("新增");
        createBatch.GetProperty("operatorName").GetString().Should().Be("默认租户管理员");
        var createEntries = createBatch.GetProperty("entries").EnumerateArray().ToList();
        createEntries.Should().HaveCount(4); // 1 header + 3 items
        createEntries[0].GetProperty("tableCode").GetString().Should().Be("header");
        createEntries[0].GetProperty("tableTitle").GetString().Should().Be("单头");
        createEntries[0].GetProperty("rowKey").ValueKind.Should().Be(JsonValueKind.Null);

        var headerCreateChanges = createEntries[0].GetProperty("changes").EnumerateArray().ToList();
        headerCreateChanges.Select(c => c.GetProperty("fieldCode").GetString()).Should().NotContain("remark");
        var priorityCreate = headerCreateChanges.Single(c => c.GetProperty("fieldCode").GetString() == "priority");
        priorityCreate.GetProperty("newValue").GetString().Should().Be("normal");
        priorityCreate.GetProperty("newDisplay").GetString().Should().Be("普通");
        var payCreate = headerCreateChanges.Single(c => c.GetProperty("fieldCode").GetString() == "pay_method");
        payCreate.GetProperty("newDisplay").GetString().Should().Be("现金");
        var urgentCreate = headerCreateChanges.Single(c => c.GetProperty("fieldCode").GetString() == "is_urgent");
        urgentCreate.GetProperty("newDisplay").GetString().Should().Be("否");

        // 2. 编辑单据：
        // - 单头：amount 传 100（数值等价于 100.00，不得误报），remark 传 null（等价于 ""，不得误报），order_date 不变，仅改 priority & pay_method
        // - 明细：SKU-1 不变（不产生日志），SKU-2 改 qty 1->3，SKU-3 删除，新增 SKU-4
        var editRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/cl_order/{orderId}", adminToken, new
        {
            rowVersion = 1,
            supplier_code = "SUP-001",
            priority = "urgent",
            pay_method = "bank",
            amount = 100,
            cost_secret = 80.00m,
            is_urgent = false,
            order_date = "2026-11-01",
            remark = (string?)null,
            items = new object[]
            {
                new { id = item1Id, sku = "SKU-1", qty = 2, price = 20, unit_cost = 10.0m, line_type = "std" },
                new { id = item2Id, sku = "SKU-2", qty = 3, price = 30.00m, unit_cost = 15.00m, line_type = "std" },
                new { sku = "SKU-4", qty = 4, price = 12.50m, unit_cost = 8.00m, line_type = "gift" }
            }
        }));
        editRes.StatusCode.Should().Be(HttpStatusCode.OK, await editRes.Content.ReadAsStringAsync());

        var afterEditLogs = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterEditLogs.GetProperty("total").GetInt32().Should().Be(2);

        var editBatch = afterEditLogs.GetProperty("items")[0];
        editBatch.GetProperty("action").GetString().Should().Be("编辑");
        var editEntries = editBatch.GetProperty("entries").EnumerateArray().ToList();
        editEntries.Should().HaveCount(4); // header Update + item2 Update + item3 Delete + item4 Insert
        editEntries.Select(e => e.GetProperty("batchId").GetString()).Distinct().Should().ContainSingle();

        var editHeaderEntry = editEntries.Single(e => e.GetProperty("tableCode").GetString() == "header");
        editHeaderEntry.GetProperty("diffType").GetString().Should().Be("Update");
        var editHeaderChanges = editHeaderEntry.GetProperty("changes").EnumerateArray().ToList();
        editHeaderChanges.Select(c => c.GetProperty("fieldCode").GetString()).Should().BeEquivalentTo(["priority", "pay_method"]);

        var priDiff = editHeaderChanges.Single(c => c.GetProperty("fieldCode").GetString() == "priority");
        priDiff.GetProperty("oldValue").GetString().Should().Be("normal");
        priDiff.GetProperty("newValue").GetString().Should().Be("urgent");
        priDiff.GetProperty("oldDisplay").GetString().Should().Be("普通");
        priDiff.GetProperty("newDisplay").GetString().Should().Be("紧急");

        var payDiff = editHeaderChanges.Single(c => c.GetProperty("fieldCode").GetString() == "pay_method");
        payDiff.GetProperty("oldDisplay").GetString().Should().Be("现金");
        payDiff.GetProperty("newDisplay").GetString().Should().Be("转账");

        var editItem2Entry = editEntries.Single(e => e.GetProperty("rowKey").GetString() == item2Id);
        editItem2Entry.GetProperty("diffType").GetString().Should().Be("Update");
        editItem2Entry.GetProperty("tableCode").GetString().Should().Be("items");
        editItem2Entry.GetProperty("tableTitle").GetString().Should().Be("采购明细");
        var item2Changes = editItem2Entry.GetProperty("changes").EnumerateArray().ToList();
        item2Changes.Should().ContainSingle();
        item2Changes[0].GetProperty("fieldPath").GetString().Should().Be("details.items.2.qty");
        item2Changes[0].GetProperty("fieldLabel").GetString().Should().Be("第 2 行 数量");
        item2Changes[0].GetProperty("oldValue").GetString().Should().Be("1");
        item2Changes[0].GetProperty("newValue").GetString().Should().Be("3");

        var delItem3Entry = editEntries.Single(e => e.GetProperty("rowKey").GetString() == item3Id);
        delItem3Entry.GetProperty("diffType").GetString().Should().Be("Delete");
        delItem3Entry.GetProperty("changes").EnumerateArray()
            .Single(c => c.GetProperty("fieldCode").GetString() == "line_type")
            .GetProperty("oldDisplay").GetString().Should().Be("赠品");

        var insItem4Entry = editEntries.Single(e => e.GetProperty("diffType").GetString() == "Insert");
        insItem4Entry.GetProperty("tableCode").GetString().Should().Be("items");
        insItem4Entry.GetProperty("changes").EnumerateArray()
            .Single(c => c.GetProperty("fieldCode").GetString() == "sku")
            .GetProperty("newValue").GetString().Should().Be("SKU-4");

        // 3. 状态流转 0 -> 1 -> 2 -> 1 -> 0
        foreach (var (toStatus, expectedAction, oldDisp, newDisp) in new[]
        {
            (1, "确认", "待确认", "已确认"),
            (2, "审核", "已确认", "已审核"),
            (1, "反审核", "已审核", "已确认"),
            (0, "取消确认", "已确认", "待确认")
        })
        {
            var statusRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order/status", adminToken, new
            {
                ids = new[] { orderId },
                to = toStatus
            }));
            statusRes.StatusCode.Should().Be(HttpStatusCode.OK, await statusRes.Content.ReadAsStringAsync());

            var latest = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs?page=1&pageSize=1", adminToken)))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
            latest.GetProperty("action").GetString().Should().Be(expectedAction);
            var entry = latest.GetProperty("entries")[0];
            entry.GetProperty("diffType").GetString().Should().Be("Status");
            var ch = entry.GetProperty("changes")[0];
            ch.GetProperty("fieldPath").GetString().Should().Be("header.doc_status");
            ch.GetProperty("oldDisplay").GetString().Should().Be(oldDisp);
            ch.GetProperty("newDisplay").GetString().Should().Be(newDisp);
        }

        // 4. 自定义操作：mark_urgent 修改字段 + noop_check 无字段改动也记流水
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order/actions/mark_urgent", adminToken, new { ids = new[] { orderId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var afterUrgent = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs?action=标记加急", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterUrgent.GetProperty("total").GetInt32().Should().Be(1);
        var urgentChange = afterUrgent.GetProperty("items")[0].GetProperty("entries")[0].GetProperty("changes")[0];
        urgentChange.GetProperty("fieldCode").GetString().Should().Be("is_urgent");
        urgentChange.GetProperty("oldDisplay").GetString().Should().Be("否");
        urgentChange.GetProperty("newDisplay").GetString().Should().Be("是");

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order/actions/noop_check", adminToken, new { ids = new[] { orderId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var afterNoop = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs?action=核验无改动", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterNoop.GetProperty("total").GetInt32().Should().Be(1);
        afterNoop.GetProperty("items")[0].GetProperty("entries")[0].GetProperty("diffType").GetString().Should().Be("Action");
        afterNoop.GetProperty("items")[0].GetProperty("entries")[0].GetProperty("changes").GetArrayLength().Should().Be(0);

        // 5. 删除单据：单据详情异动返回 404，页面级异动保留删除批次
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/cl_order", adminToken, new { ids = new[] { orderId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var pageDeleteLogs = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/change-logs?recordId={orderId}&action=删除", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pageDeleteLogs.GetProperty("total").GetInt32().Should().Be(1);
        var delEntries = pageDeleteLogs.GetProperty("items")[0].GetProperty("entries").EnumerateArray().ToList();
        delEntries.Should().HaveCount(4); // 1 header + 3 remaining items (item1, item2, item4)
        delEntries.All(e => e.GetProperty("diffType").GetString() == "Delete").Should().BeTrue();

        // 6. 验证 sys_log_op 与 sys_log_diff 都有记录
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opActions = await db.Queryable<SysOpLog>()
                    .Where(o => o.Module == "低代码运行时")
                    .Select(o => o.Action)
                    .ToListAsync();
                opActions.Should().Contain(["新增单据", "编辑单据", "单据状态流转", "执行自定义操作", "删除单据"]);

                var diffLogs = await db.Queryable<SysDiffLog>()
                    .Where(d => d.TableName == "lc_cl_order" || d.TableName == "lc_cl_order_items")
                    .ToListAsync();
                diffLogs.Select(d => d.DiffType).Should().Contain(["Insert", "Update", "Delete"]);
            }
        }
    }

    [Fact]
    public async Task TransactionRollback_ShouldLeaveNoDirtyChangeLogRecords()
    {
        using var app = new SeededAppFactory(registerExtensions: true);
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await CreateAndPublishAsync(client, adminToken, BuildOrderConfig());

        // 1. 新增在 AfterSaveAsync 抛异常触发回滚
        var failCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order", adminToken, new
        {
            supplier_code = "ROLLBACK_AFTER",
            amount = 50.00m,
            order_date = "2026-11-02",
            items = new[] { new { sku = "S1", qty = 1, price = 50.00m } }
        }));
        failCreateRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<LcChangeLog>().CountAsync()).Should().Be(0);
            }
        }

        // 2. 先正常新增一条，再编辑触发 AfterSaveAsync 异常回滚，确认无脏编辑异动记录
        var okCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order", adminToken, new
        {
            supplier_code = "SUP-OK",
            amount = 50.00m,
            order_date = "2026-11-02",
            items = new[] { new { sku = "S1", qty = 1, price = 50.00m } }
        }));
        okCreateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var orderId = (await okCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var failEditRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/cl_order/{orderId}", adminToken, new
        {
            rowVersion = 1,
            supplier_code = "ROLLBACK_AFTER",
            amount = 99.00m,
            order_date = "2026-11-02",
            items = new[] { new { sku = "S1", qty = 1, price = 50.00m } }
        }));
        failEditRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var logsData = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        logsData.GetProperty("total").GetInt32().Should().Be(1);
        logsData.GetProperty("items")[0].GetProperty("action").GetString().Should().Be("新增");
    }

    [Fact]
    public async Task HiddenFieldPermission_And_DataScope_And_ViewPerm_ShouldBeEnforced()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        var pageId = await CreateAndPublishAsync(client, adminToken, BuildOrderConfig());

        // Admin 创建单据并编辑敏感字段 cost_secret 与 unit_cost
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/cl_order", adminToken, new
        {
            supplier_code = "SUP-SEC",
            amount = 200.00m,
            cost_secret = 120.00m,
            order_date = "2026-11-05",
            items = new[] { new { sku = "SKU-SEC", qty = 1, price = 200.00m, unit_cost = 120.00m } }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var createdData = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = createdData.GetProperty("id").GetString()!;
        var detailId = createdData.GetProperty("items")[0].GetProperty("id").GetString()!;

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/cl_order/{orderId}", adminToken, new
        {
            rowVersion = 1,
            supplier_code = "SUP-SEC-2",
            amount = 200.00m,
            cost_secret = 150.00m,
            order_date = "2026-11-05",
            items = new[] { new { id = detailId, sku = "SKU-SEC", qty = 1, price = 200.00m, unit_cost = 150.00m } }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 准备三类受限用户：
        // 1) auditor_hidden：DataScope=All，有 view 权限，但 cost_secret 与 items.unit_cost 为 Hidden
        // 2) self_viewer：DataScope=Self，有 view 权限，无权看 Admin 创建的单据
        // 3) no_view_user：无 view 权限
        long auditorRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:cl_order:select" && !m.IsDeleted);

                auditorRoleId = SnowFlakeSingle.Instance.NextId();
                var selfRoleId = SnowFlakeSingle.Instance.NextId();
                var emptyRoleId = SnowFlakeSingle.Instance.NextId();

                await db.Insertable(new[]
                {
                    new SysRole { Id = auditorRoleId, TenantId = tenantId, Name = "受限审计员", Code = "cl_auditor_hidden", DataScope = DataScopeType.All, Status = 1 },
                    new SysRole { Id = selfRoleId, TenantId = tenantId, Name = "仅看本人", Code = "cl_self_viewer", DataScope = DataScopeType.Self, Status = 1 },
                    new SysRole { Id = emptyRoleId, TenantId = tenantId, Name = "无查看权限", Code = "cl_no_view", DataScope = DataScopeType.All, Status = 1 }
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = auditorRoleId, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = selfRoleId, MenuId = viewMenu.Id }
                }).ExecuteCommandAsync();

                var u1 = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "cl_auditor", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "审计员", Status = 1 };
                var u2 = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "cl_self", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "本人用户", Status = 1 };
                var u3 = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "cl_noview", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "无权用户", Status = 1 };
                await db.Insertable(new[] { u1, u2, u3 }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = u1.Id, RoleId = auditorRoleId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = u2.Id, RoleId = selfRoleId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = u3.Id, RoleId = emptyRoleId }
                }).ExecuteCommandAsync();
            }
        }

        // 配置 Hidden 字段权限
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken, new
        {
            items = new[]
            {
                new { roleId = auditorRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.cost_secret", mode = "Hidden" },
                new { roleId = auditorRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "details.items.unit_cost", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var auditorToken = await LoginAndGetTokenAsync(client, "default", "cl_auditor", "Admin@123");
        var selfToken = await LoginAndGetTokenAsync(client, "default", "cl_self", "Admin@123");
        var noViewToken = await LoginAndGetTokenAsync(client, "default", "cl_noview", "Admin@123");

        // 1. 无 view 权限返回 403
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", noViewToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/cl_order/change-logs", noViewToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. DataScope=Self 用户无法读取 Admin 单据异动（详情 404，列表为空）
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", selfToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var selfPageLogs = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/cl_order/change-logs", selfToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        selfPageLogs.GetProperty("total").GetInt32().Should().Be(0);

        // 3. Hidden 字段在单据维度与页面维度查询结果中均必须被彻底裁剪
        var auditorRecordLogs = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/cl_order/{orderId}/change-logs", auditorToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        auditorRecordLogs.GetProperty("total").GetInt32().Should().Be(2);

        var allChangePaths = auditorRecordLogs.GetProperty("items").EnumerateArray()
            .SelectMany(b => b.GetProperty("entries").EnumerateArray())
            .SelectMany(e => e.GetProperty("changes").EnumerateArray())
            .Select(c => c.GetProperty("fieldPath").GetString()!)
            .ToList();
        allChangePaths.Should().Contain("header.supplier_code");
        allChangePaths.Should().NotContain("header.cost_secret");
        allChangePaths.Should().NotContain("details.items.unit_cost");

        var auditorPageLogs = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/cl_order/change-logs", auditorToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var pageChangePaths = auditorPageLogs.GetProperty("items").EnumerateArray()
            .SelectMany(b => b.GetProperty("entries").EnumerateArray())
            .SelectMany(e => e.GetProperty("changes").EnumerateArray())
            .Select(c => c.GetProperty("fieldPath").GetString()!)
            .ToList();
        pageChangePaths.Should().NotContain("header.cost_secret");
        pageChangePaths.Should().NotContain("details.items.unit_cost");
    }

    [Fact]
    public async Task CreateWithOptionsAsync_ShouldSupportExternalTransactionAndImportAction()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await CreateAndPublishAsync(client, adminToken, BuildOrderConfig());

        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var httpContextAccessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var runtimeService = scope.ServiceProvider.GetRequiredService<ILowCodeRuntimeService>();

        long tenantId;
        long adminId;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            adminId = (await db.Queryable<SysUser>().FirstAsync(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted)).Id;
        }

        // 在后台作用域模拟已鉴权租户上下文
        httpContextAccessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", adminId.ToString(CultureInfo.InvariantCulture)),
                new Claim("account", "admin"),
                new Claim("tenant_id", tenantId.ToString(CultureInfo.InvariantCulture)),
                new Claim("is_super_admin", "true"),
                new Claim("is_tenant_admin", "true")
            ], "Test"))
        };
        using var _ = currentTenant.Change(tenantId);

        var bodyJson = JsonSerializer.SerializeToElement(new
        {
            supplier_code = "SUP-IMP-1",
            amount = 300.00m,
            order_date = "2026-11-10",
            items = new[] { new { sku = "IMP-SKU-1", qty = 3, price = 100.00m } }
        }, JsonOptions);

        // 1. 外层事务回滚时，单据与 lc_change_log 同步回滚
        var rollbackDiffLogs = new List<DiffLogEntry>();
        var actRollback = async () => await db.Ado.UseTranAsync(async () =>
        {
            await runtimeService.CreateWithOptionsAsync("cl_order", bodyJson, new RuntimeCreateOptions
            {
                ActionName = "导入",
                UseExistingTransaction = true,
                SkipPermissionCheck = true,
                ExternalDiffLogs = rollbackDiffLogs
            });
            throw new InvalidOperationException("模拟外层导入批量回滚");
        });
        var tranRes = await actRollback();
        tranRes.IsSuccess.Should().BeFalse();

        (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_cl_order")).Should().Be(0);
        (await db.Queryable<LcChangeLog>().CountAsync()).Should().Be(0);

        // 2. 外层事务提交时，记录 Action="导入" 且 ExternalDiffLogs 收集完整
        var commitDiffLogs = new List<DiffLogEntry>();
        var commitBatchId = Guid.NewGuid().ToString("N");
        var commitRes = await db.Ado.UseTranAsync(async () =>
        {
            await runtimeService.CreateWithOptionsAsync("cl_order", bodyJson, new RuntimeCreateOptions
            {
                ActionName = "导入",
                BatchId = commitBatchId,
                UseExistingTransaction = true,
                SkipPermissionCheck = true,
                ExternalDiffLogs = commitDiffLogs
            });
        });
        commitRes.IsSuccess.Should().BeTrue(commitRes.ErrorMessage);
        commitDiffLogs.Should().HaveCount(2);

        var logs = await db.Queryable<LcChangeLog>().Where(x => x.PageCode == "cl_order").ToListAsync();
        logs.Should().HaveCount(2);
        logs.All(x => x.Action == "导入" && x.BatchId == commitBatchId).Should().BeTrue();
    }
}
