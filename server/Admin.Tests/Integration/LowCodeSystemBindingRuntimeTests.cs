using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class LowCodeSystemBindingRuntimeTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededSystemBindingAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededSystemBindingAppFactory()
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

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "default", account = "admin", password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static PageConfig BuildDemoOrderPageConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "sys_demo_sales",
            Name = "系统销售订单扩展",
            Category = "business",
            Storage = "system",
            SystemSource = "demo_order",
            Layout = "masterDetail",
            Audit = "confirmAudit"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, Required = true, Unique = true, List = new FieldListConfig { Show = true, QuickFilter = true, Sortable = true } },
                new FieldConfig { Code = "customer_name", Label = "客户名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true, Sortable = true } },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "text", Length = 500, Control = "textarea" },
                new FieldConfig { Code = "priority", Label = "优先级", DataType = "string", Length = 32, Control = "input", List = new FieldListConfig { Show = true, Condition = true, Sortable = true } }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "lines",
                Title = "订单明细",
                Kind = "edit",
                Fields =
                [
                    new FieldConfig { Code = "item_name", Label = "品名", DataType = "string", Length = 120, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                    new FieldConfig { Code = "unit_price", Label = "单价", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                    new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money" },
                    new FieldConfig { Code = "line_note", Label = "行扩展备注", DataType = "string", Length = 120, Control = "input" }
                ]
            }
        ],
        Actions = new PageActionCollection
        {
            new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
            new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
            new() { Code = "delete", Label = "删除", Sort = 3, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "confirm", Label = "确认", Sort = 4, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "unconfirm", Label = "取消确认", Sort = 5, Scope = "batch", Handler = "builtin.flow.unconfirm", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "audit", Label = "审核", Sort = 6, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "unaudit", Label = "反审核", Sort = 7, Scope = "batch", Handler = "builtin.flow.unaudit", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "reject", Label = "驳回", Sort = 8, Scope = "row", Handler = "builtin.flow.reject", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "close", Label = "关闭", Sort = 9, Scope = "row", Handler = "builtin.flow.close", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "reopen", Label = "重新打开", Sort = 10, Scope = "row", Handler = "builtin.flow.reopen", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "hold", Label = "挂起", Sort = 11, Scope = "row", Handler = "builtin.hold", Permission = "other", Enabled = true, BlockedWhenHeld = false },
            new() { Code = "release", Label = "解除挂起", Sort = 12, Scope = "row", Handler = "builtin.release", Permission = "other", Enabled = true, BlockedWhenHeld = false }
        },
        Menu = new PageMenuConfig { ParentId = "0", Sort = 55, Client = "All" }
    };

    [Fact]
    public async Task DemoOrderSystemBinding_CrudExtColumns_Gates_Audit_And_Hold_ShouldWorkEndToEnd()
    {
        using var app = new SeededSystemBindingAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var cfg = BuildDemoOrderPageConfig();
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config = cfg }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var pageId = (await createPageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", token, new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());

        // 1. 领域门禁拦截：空明细应返回 422
        var emptyLinesRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sys_demo_sales", token, new
        {
            customer_name = "门禁测试客户",
            priority = "high",
            lines = Array.Empty<object>()
        }));
        emptyLinesRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 数量 <= 0 被领域门禁拦截
        var badQtyRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sys_demo_sales", token, new
        {
            customer_name = "门禁测试客户",
            lines = new[] { new { item_name = "轴承", qty = 0m, unit_price = 10m } }
        }));
        badQtyRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 2. 正常新增：系统字段写入 sys_demo_order / sys_demo_order_line，扩展列写入 ext_priority / ext_line_note
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sys_demo_sales", token, new
        {
            customer_name = "系统绑定客户甲",
            remark = "首单",
            priority = "urgent",
            lines = new[]
            {
                new { item_name = "精密齿轮", qty = 2.5m, unit_price = 40m, line_note = "加急件" }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var created = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var idStr = created.GetProperty("id").GetString()!;
        var id = long.Parse(idStr);
        created.GetProperty("version").GetInt32().Should().Be(1);
        created.GetProperty("customer_name").GetString().Should().Be("系统绑定客户甲");
        created.GetProperty("priority").GetString().Should().Be("urgent");
        created.GetProperty("lines")[0].GetProperty("amount").GetDecimal().Should().Be(100.00m);
        created.GetProperty("lines")[0].GetProperty("line_note").GetString().Should().Be("加急件");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var entity = await db.Queryable<SysDemoOrder>().FirstAsync(o => o.Id == id);
                entity.Should().NotBeNull();
                entity.CustomerName.Should().Be("系统绑定客户甲");
            }
        }

        // 3. 分页查询支持系统扩展列条件过滤与排序
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sys_demo_sales/page", token, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "priority", op = "eq", value = "urgent" } },
            sortBy = "customer_name",
            sortDesc = false
        }));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageRes.Content.ReadAsStringAsync());
        var pageItems = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        pageItems.GetArrayLength().Should().Be(1);
        pageItems[0].GetProperty("priority").GetString().Should().Be("urgent");
        pageItems[0].GetProperty("version").GetInt32().Should().Be(1);

        // 4. 编辑与乐观锁 409
        var staleRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/sys_demo_sales/{idStr}", token, new
        {
            version = 99,
            customer_name = "不应成功",
            priority = "low",
            lines = new[] { new { item_name = "精密齿轮", qty = 1m, unit_price = 10m } }
        }));
        staleRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/sys_demo_sales/{idStr}", token, new
        {
            version = 1,
            customer_name = "系统绑定客户甲-更新",
            priority = "normal",
            lines = new[]
            {
                new { item_name = "精密齿轮", qty = 3m, unit_price = 50m, line_note = "已更新扩展备注" }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        var updated = (await updRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updated.GetProperty("version").GetInt32().Should().Be(2);
        updated.GetProperty("priority").GetString().Should().Be("normal");
        updated.GetProperty("lines")[0].GetProperty("amount").GetDecimal().Should().Be(150.00m);
        updated.GetProperty("lines")[0].GetProperty("line_note").GetString().Should().Be("已更新扩展备注");

        // 5. 全量状态流转与挂起保护（confirm -> reject -> confirm -> audit -> hold -> release -> close -> reopen -> unaudit -> unconfirm -> delete）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/reject", token, new { opinion = "核价退回" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 挂起拦截关闭
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/hold", token, new { reason = "信用审核挂起" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/close", token, new { reason = "尝试关闭" })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/release", token, new { resultNote = "已缴保证金解挂" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 关闭与重新打开
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/close", token, new { reason = "结案" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/reopen", token, new { reason = "重开退回到已审核" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 反审核与取消确认后删除
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/unaudit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/sys_demo_sales/{idStr}/actions/unconfirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/sys_demo_sales", token, new { ids = new[] { idStr } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/sys_demo_sales/{idStr}", token)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
