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
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Outbox.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class LowCodeTransitionEngineTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
    }

    private sealed class CustomSceneDefaultResolver(SceneDefaultLocation location) : ISceneDefaultResolver
    {
        public Task<SceneDefaultLocation?> ResolveAsync(SceneDefaultResolveContext context, CancellationToken ct = default)
            => Task.FromResult<SceneDefaultLocation?>(location);
    }

    private sealed class SeededTransitionApp : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }
        public MutableTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

        public SeededTransitionApp(SceneDefaultLocation? sceneDefault = null)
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

                builder.ConfigureServices(services =>
                {
                    services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
                    if (sceneDefault is not null)
                    {
                        services.Replace(ServiceDescriptor.Scoped<ISceneDefaultResolver>(_ => new CustomSceneDefaultResolver(sceneDefault)));
                    }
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

    private sealed class SqliteFileAppFactory : IDisposable
    {
        private readonly string _dbFilePath;
        public WebApplicationFactory<Program> Factory { get; }

        public SqliteFileAppFactory()
        {
            _dbFilePath = Path.Combine(Path.GetTempPath(), $"admin_wp5_conc_{Guid.NewGuid():N}.db");
            var connStr = $"Data Source={_dbFilePath};";

            Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:DbType"] = "Sqlite",
                        ["Database:ConnectionString"] = connStr,
                        ["Database:EnableSqlLog"] = "false",
                        ["Database:SeedOnStartup"] = "true"
                    });
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            SqliteConnection.ClearAllPools();
            try
            {
                if (File.Exists(_dbFilePath)) File.Delete(_dbFilePath);
                if (File.Exists(_dbFilePath + "-wal")) File.Delete(_dbFilePath + "-wal");
                if (File.Exists(_dbFilePath + "-shm")) File.Delete(_dbFilePath + "-shm");
            }
            catch
            {
                // ignore file cleanup race on Windows
            }
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOptions);
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "default", account, password });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task PublishPageAsync(HttpClient client, string token, PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", token, new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
    }

    private static async Task CreateTransitionAsync(HttpClient client, string token, TransitionRuleConfig rule)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/transitions", token, new { config = rule }));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
    }

    private static PageConfig BuildDocPage(
        string code,
        string name,
        string category,
        bool includeDocDate = true,
        bool includeRequiredRemark = false,
        bool includeWarehouse = false,
        bool includeResult = false,
        PageActionConfig? extraAction = null,
        JsonElement? customProgressDone = null,
        params (string Code, string Label, string? Slot)[] lineFields)
    {
        var headerFields = new List<FieldConfig>
        {
            new() { Code = "doc_no", Label = "单据号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, List = new FieldListConfig { Show = true, QuickFilter = true } },
            new() { Code = "supplier_code", Label = "往来方", DataType = "string", Length = 64, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true } }
        };

        if (includeDocDate)
        {
            headerFields.Add(new FieldConfig { Code = "doc_date", Label = "单据日期", DataType = "date", Control = "date", Default = new FieldDefaultConfig { Type = "today" }, List = new FieldListConfig { Show = true } });
        }
        if (includeRequiredRemark)
        {
            headerFields.Add(new FieldConfig { Code = "required_note", Label = "必填说明", DataType = "string", Length = 100, Control = "input", Required = true, List = new FieldListConfig { Show = true } });
        }
        if (includeWarehouse)
        {
            headerFields.Add(new FieldConfig { Code = "warehouse_code", Label = "仓库编码", DataType = "string", Length = 50, Control = "input", List = new FieldListConfig { Show = true } });
        }
        if (includeResult)
        {
            headerFields.Add(new FieldConfig { Code = "result", Label = "检验结论", DataType = "string", Length = 32, Control = "input", List = new FieldListConfig { Show = true } });
        }

        var detailFields = new List<FieldConfig>
        {
            new() { Code = "sku", Label = "物料编码", DataType = "string", Length = 64, Control = "input", Required = true }
        };
        foreach (var (fCode, fLabel, fSlot) in lineFields)
        {
            detailFields.Add(new FieldConfig
            {
                Code = fCode,
                Label = fLabel,
                DataType = "decimal",
                Precision = 18,
                Scale = 4,
                Control = "decimal",
                Slot = fSlot
            });
        }

        var actions = new PageActionCollection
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
            new() { Code = "revoke_line", Label = "撤销明细", Sort = 11, Scope = "row", Handler = "builtin.revokeLine", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true }
        };

        if (extraAction is not null)
            actions.Add(extraAction);

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = code,
                Name = name,
                Category = category,
                Storage = "auto",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                Progress = customProgressDone.HasValue ? new PageProgressConfig { Done = customProgressDone.Value } : null
            },
            Header = new PageHeaderConfig { Columns = 2, Fields = headerFields },
            Details =
            [
                new DetailTableConfig { Code = "lines", Title = "明细", Kind = "edit", Fields = detailFields }
            ],
            Actions = actions,
            Menu = new PageMenuConfig { ParentId = "0", Sort = 60, Client = "All" }
        };
    }

    private static async Task<(long Id, List<long> LineIds, string DocNo)> CreateAndAuditDocAsync(
        HttpClient client,
        string token,
        string pageCode,
        object body,
        bool audit = true)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}", token, body));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var data = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var id = long.Parse(data.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        var docNo = data.GetProperty("doc_no").GetString()!;
        var lineIds = data.GetProperty("lines").EnumerateArray()
            .Select(x => long.Parse(x.GetProperty("id").GetString()!, CultureInfo.InvariantCulture))
            .ToList();

        if (audit)
        {
            var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
            cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());
            var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
            aRes.StatusCode.Should().Be(HttpStatusCode.OK, await aRes.Content.ReadAsStringAsync());
        }

        return (id, lineIds, docNo);
    }

    private static async Task<(string Token, long UserId)> CreateNormalUserWithPermissionsAsync(
        SeededTransitionApp app,
        HttpClient client,
        string account,
        params string[] permissions)
    {
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenant.Id && o.ParentId == 0);
                var now = DateTime.UtcNow;
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    Code = $"role_{account}_{Guid.NewGuid():N}"[..24],
                    Name = $"角色_{account}",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                foreach (var perm in permissions.Distinct(StringComparer.Ordinal))
                {
                    var menu = await db.Queryable<SysMenu>()
                        .FirstAsync(m => !m.IsDeleted && m.PermissionCode == perm);
                    if (menu is null)
                    {
                        menu = new SysMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            ParentId = 0,
                            Type = MenuType.Button,
                            Title = perm,
                            PermissionCode = perm,
                            Sort = 999,
                            Visible = false,
                            Client = MenuClient.Web,
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        await db.Insertable(menu).ExecuteCommandAsync();
                    }

                    var hasTenantMenu = await db.Queryable<SysTenantMenu>()
                        .AnyAsync(tm => !tm.IsDeleted && tm.TenantId == tenant.Id && tm.MenuId == menu.Id);
                    if (!hasTenantMenu)
                    {
                        await db.Insertable(new SysTenantMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenant.Id,
                            MenuId = menu.Id,
                            CreatedAt = now,
                            UpdatedAt = now
                        }).ExecuteCommandAsync();
                    }

                    await db.Insertable(new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        RoleId = role.Id,
                        MenuId = menu.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync();
                }

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = rootOrg?.Id ?? 1,
                    Account = account,
                    Name = account == "zhangsan" ? "张三" : account,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("User@123"),
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(user).ExecuteCommandAsync();

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    UserId = user.Id,
                    RoleId = role.Id
                }).ExecuteCommandAsync();

                var token = await LoginAsync(client, account, "User@123");
                return (token, user.Id);
            }
        }
    }

    [Fact]
    public async Task RemainingFormula_Pool_DraftOccupancy_DeleteRelease_And_WritebackSlotReadOnly_ShouldWork()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await PublishPageAsync(client, token, BuildDocPage("po_src", "采购订单", "source",
            lineFields: [("qty", "订单数量", "plan"), ("in_qty", "已入库", "done"), ("returned_qty", "已退", "returned")]));
        await PublishPageAsync(client, token, BuildDocPage("in_a", "入库单A", "business",
            lineFields: [("qty", "入库数量", "plan")]));
        await PublishPageAsync(client, token, BuildDocPage("in_b", "入库单B", "business",
            lineFields: [("qty", "入库数量", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "po_to_in_a",
            Name = "采购转入库A",
            Sources = [new TransitionEndpointRef { Page = "po_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "in_a", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan", "returned"], Minus = ["done"] },
            Pool = "po_in_pool",
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            },
            Writebacks =
            [
                new TransitionWritebackSpec { Page = "po_src", Detail = "lines", Field = "in_qty", Via = "source", Op = "add", From = "plan", On = "audited" }
            ]
        });

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "po_to_in_b",
            Name = "采购转入库B",
            Sources = [new TransitionEndpointRef { Page = "po_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "in_b", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan", "returned"], Minus = ["done"] },
            Pool = "po_in_pool",
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            Writebacks =
            [
                new TransitionWritebackSpec { Page = "po_src", Detail = "lines", Field = "in_qty", Via = "source", Op = "add", From = "plan", On = "audited" }
            ]
        });

        // 来源单：plan=100, returned=10, done=0 (表单试图提交 in_qty=999 应被槽位只读拦截保持 0)
        var (poId, poLines, _) = await CreateAndAuditDocAsync(client, token, "po_src", new
        {
            supplier_code = "SUP-01",
            lines = new[] { new { sku = "M-1", qty = 100m, returned_qty = 10m, in_qty = 999m } }
        }, audit: false);

        var poAfterCreate = await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_src/{poId}", token))).Content.ReadFromJsonAsync<JsonElement>();
        poAfterCreate.GetProperty("data").GetProperty("lines")[0].GetProperty("in_qty").GetDecimal().Should().Be(0m);
        var poVer = poAfterCreate.GetProperty("data").GetProperty("version").GetInt32();

        // 编辑表单再次试图覆盖 in_qty=888 仍应被忽略保留 0
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/po_src/{poId}", token, new
        {
            version = poVer,
            supplier_code = "SUP-01",
            lines = new[] { new { id = poLines[0].ToString(), sku = "M-1", qty = 100m, returned_qty = 10m, in_qty = 888m } }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        (await updRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("lines")[0].GetProperty("in_qty").GetDecimal().Should().Be(0m);

        // 审核 po_src
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_src/status", token, new { ids = new[] { poId }, to = 1 }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_src/status", token, new { ids = new[] { poId }, to = 2 }));

        // 1. pull-candidates 应返回 110
        var pull1 = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/in_a/pull-candidates", token, new { }))).Content.ReadFromJsonAsync<JsonElement>();
        pull1.GetProperty("data").GetProperty("items")[0].GetProperty("effectiveRemaining").GetDecimal().Should().Be(110m);

        // 2. 创建待审核草稿 in_a (qty=40) -> 立即占用，共享池余量降为 70
        var createARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/in_a", token, new
        {
            supplier_code = "SUP-01",
            sourceLink = new
            {
                fromPage = "po_src",
                fromId = poId,
                fromLineId = poLines[0],
                qty = 40m,
                ruleCode = "po_to_in_a",
                action = "pull",
                lineLinks = new[] { new { fromId = poId, fromLineId = poLines[0], targetRowIndex = 0, qty = 40m } }
            },
            lines = new[] { new { sku = "M-1", qty = 40m } }
        }));
        createARes.StatusCode.Should().Be(HttpStatusCode.OK, await createARes.Content.ReadAsStringAsync());
        var inAId = long.Parse((await createARes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 共享池规则 po_to_in_b 查 pull-candidates 应看到剩余 70
        var pullB = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/in_b/pull-candidates", token, new { }))).Content.ReadFromJsonAsync<JsonElement>();
        pullB.GetProperty("data").GetProperty("items")[0].GetProperty("effectiveRemaining").GetDecimal().Should().Be(70m);

        // 3. 删除草稿 in_a -> 释放占用 40 -> 恢复 110
        var delARes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/in_a", token, new { ids = new[] { inAId } }));
        delARes.StatusCode.Should().Be(HttpStatusCode.OK, await delARes.Content.ReadAsStringAsync());

        var pullAfterDel = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/in_b/pull-candidates", token, new { }))).Content.ReadFromJsonAsync<JsonElement>();
        pullAfterDel.GetProperty("data").GetProperty("items")[0].GetProperty("effectiveRemaining").GetDecimal().Should().Be(110m);
    }

    [Fact]
    public async Task LimitsOrigin_MultiLevelWriteback_Idempotency_UpstreamProtect_Reversal_Progress_And_AutoCloseReopen_ShouldWork()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 3 级链路：receipt(qty=100, in_qty) -> iqc(ok_qty=80, in_qty) -> stock_in(qty)
        await PublishPageAsync(client, token, BuildDocPage("rcpt_p", "暂收单", "source",
            lineFields: [("qty", "暂收数量", "plan"), ("in_qty", "已入库", "done")]));
        await PublishPageAsync(client, token, BuildDocPage("iqc_p", "来料检验单", "quality",
            lineFields: [("qty", "检验数量", "plan"), ("ok_qty", "合格数", "ok"), ("in_qty", "已入库", "done")]));
        await PublishPageAsync(client, token, BuildDocPage("stkin_p", "采购入库单", "business",
            lineFields: [("qty", "入库数量", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "rcpt_to_iqc",
            Name = "暂收转检验",
            Sources = [new TransitionEndpointRef { Page = "rcpt_p", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "iqc_p", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "iqc_to_stkin",
            Name = "检验合格入库",
            Sources = [new TransitionEndpointRef { Page = "iqc_p", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "stkin_p", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["ok"], Minus = ["done"] },
            Limits =
            [
                new TransitionLimitSpec { Page = "rcpt_p", Detail = "lines", Plus = ["plan"], Minus = ["done"], Via = "origin:rcpt_p" }
            ],
            Pool = "rcpt_in_pool",
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            },
            Writebacks =
            [
                new TransitionWritebackSpec { Page = "iqc_p", Detail = "lines", Field = "in_qty", Via = "source", Op = "add", From = "plan", On = "audited" },
                new TransitionWritebackSpec { Page = "rcpt_p", Detail = "lines", Field = "in_qty", Via = "origin:rcpt_p", Op = "add", From = "plan", On = "audited" }
            ]
        });

        // 创建暂收单 qty=60 (1行) + qty=0 (测试 plan<=0 视为 progress=0)
        var (rcptId, rcptLines, _) = await CreateAndAuditDocAsync(client, token, "rcpt_p", new
        {
            supplier_code = "SUP-L",
            lines = new[] { new { sku = "MAT-1", qty = 60m, in_qty = 0m } }
        });

        // 下推生成检验单：设置 ok_qty=80（高于暂收 qty=60，用于验证 origin:rcpt_p 上限取 min(80, 60)=60）
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/rcpt_p/{rcptId}/convert", token, new
        {
            transitionRule = "rcpt_to_iqc",
            lineOverrides = new[] { new { ok_qty = 80m } }
        }));
        convRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRes.Content.ReadAsStringAsync());
        var iqcId = long.Parse((await convRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);

        // 审核检验单
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/iqc_p/status", token, new { ids = new[] { iqcId }, to = 1 }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/iqc_p/status", token, new { ids = new[] { iqcId }, to = 2 }));

        // pull-candidates 应取 min(iqc ok=80, origin:rcpt_p 60) = 60
        var pullRes = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/pull-candidates", token, new { }))).Content.ReadFromJsonAsync<JsonElement>();
        var cand = pullRes.GetProperty("data").GetProperty("items")[0];
        cand.GetProperty("baseRemaining").GetDecimal().Should().Be(80m);
        cand.GetProperty("effectiveRemaining").GetDecimal().Should().Be(60m);
        var iqcLineId = long.Parse(cand.GetProperty("sourceLineId").GetString()!, CultureInfo.InvariantCulture);

        // 1. 部分入库 25 并审核 -> progress=1 (部分执行)，rcpt_p.in_qty=25，iqc_p.in_qty=25
        var in1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p", token, new
        {
            supplier_code = "SUP-L",
            sourceLink = new
            {
                fromPage = "iqc_p",
                fromId = iqcId,
                fromLineId = iqcLineId,
                qty = 25m,
                ruleCode = "iqc_to_stkin",
                action = "pull",
                lineLinks = new[] { new { fromId = iqcId, fromLineId = iqcLineId, targetRowIndex = 0, qty = 25m } }
            },
            lines = new[] { new { sku = "MAT-1", qty = 25m } }
        }));
        in1Res.StatusCode.Should().Be(HttpStatusCode.OK, await in1Res.Content.ReadAsStringAsync());
        var in1Id = long.Parse((await in1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/status", token, new { ids = new[] { in1Id }, to = 1 }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/status", token, new { ids = new[] { in1Id }, to = 2 }));

        var rcptAfter1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/rcpt_p/{rcptId}", token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rcptAfter1.GetProperty("progress").GetInt32().Should().Be(1);
        rcptAfter1.GetProperty("docStatus").GetInt32().Should().Be(2);
        rcptAfter1.GetProperty("lines")[0].GetProperty("in_qty").GetDecimal().Should().Be(25m);

        // 上游保护：检验单 iqc_p 有下游 stkin_p 引用，不允许反审核或删除 (422)
        var unauditIqcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/iqc_p/status", token, new { ids = new[] { iqcId }, to = 1 }));
        unauditIqcRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await unauditIqcRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString().Should().Contain("下游单据引用");

        // 2. 再次入库 35（累计 60 == rcpt.qty）并审核 -> rcpt_p progress=2 且自动关闭 (docStatus=3)
        var in2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p", token, new
        {
            supplier_code = "SUP-L",
            sourceLink = new
            {
                fromPage = "iqc_p",
                fromId = iqcId,
                fromLineId = iqcLineId,
                qty = 35m,
                ruleCode = "iqc_to_stkin",
                action = "pull",
                lineLinks = new[] { new { fromId = iqcId, fromLineId = iqcLineId, targetRowIndex = 0, qty = 35m } }
            },
            lines = new[] { new { sku = "MAT-1", qty = 35m } }
        }));
        var in2Id = long.Parse((await in2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/status", token, new { ids = new[] { in2Id }, to = 1 }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/status", token, new { ids = new[] { in2Id }, to = 2 }));

        var rcptAfter2 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/rcpt_p/{rcptId}", token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rcptAfter2.GetProperty("progress").GetInt32().Should().Be(2);
        rcptAfter2.GetProperty("docStatus").GetInt32().Should().Be(3);
        rcptAfter2.GetProperty("closedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        rcptAfter2.GetProperty("lines")[0].GetProperty("in_qty").GetDecimal().Should().Be(60m);

        // 3. 反审核 in2Id -> 追加冲回日志 (不删原记录)，rcpt_p in_qty 退回 25，progress=1 且自动重新打开 (docStatus=2, closedAt=null)
        var unauditIn2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/stkin_p/status", token, new { ids = new[] { in2Id }, to = 1 }));
        unauditIn2.StatusCode.Should().Be(HttpStatusCode.OK, await unauditIn2.Content.ReadAsStringAsync());

        var rcptAfterRev = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/rcpt_p/{rcptId}", token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rcptAfterRev.GetProperty("progress").GetInt32().Should().Be(1);
        rcptAfterRev.GetProperty("docStatus").GetInt32().Should().Be(2);
        rcptAfterRev.GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.Null);
        rcptAfterRev.GetProperty("lines")[0].GetProperty("in_qty").GetDecimal().Should().Be(25m);

        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var wbLogs = await db.Queryable<LcWritebackLog>()
                .Where(w => w.TargetPage == "stkin_p" && w.TargetId == in2Id)
                .ToListAsync();
            wbLogs.Count(w => !w.IsReversal).Should().Be(2); // iqc_p + rcpt_p
            wbLogs.Count(w => w.IsReversal).Should().Be(2);
        }
    }

    [Fact]
    public async Task OverLimit_Forbid_AllowPercentParam_Split_And_OverrideWithReason_ShouldWork()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 创建参数 inv.over_pct = 10
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default");
            var now = DateTime.UtcNow;
            await db.Insertable(new SysParamDef
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                Key = "inv.over_pct",
                Name = "超收比例",
                Module = "inv",
                ValueType = ParamValueTypes.Decimal,
                DefaultValue = "10",
                ScopesJson = "[\"global\"]",
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
            await db.Insertable(new SysParamValue
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                Key = "inv.over_pct",
                ScopeType = ParamScopeTypes.Global,
                ScopeId = 0,
                Value = "10",
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
        }

        await PublishPageAsync(client, adminToken, BuildDocPage("ol_src", "来源单", "source",
            lineFields: [("qty", "数量", "plan"), ("done_qty", "已转", "done")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("ol_forbid", "禁止超额单", "business",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("ol_pct", "比例超额单", "business",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("ol_split", "拆单主单", "business",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("ol_extra", "超领拆单", "business",
            lineFields: [("qty", "数量", "plan")]));

        await CreateTransitionAsync(client, adminToken, new TransitionRuleConfig
        {
            Code = "ol_r_forbid",
            Name = "禁止与特批规则",
            Sources = [new TransitionEndpointRef { Page = "ol_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ol_forbid", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            OverLimit = new TransitionOverLimitSpec { Mode = "forbid" },
            OverrideWithReason = true
        });

        await CreateTransitionAsync(client, adminToken, new TransitionRuleConfig
        {
            Code = "ol_r_pct",
            Name = "参数比例超收规则",
            Sources = [new TransitionEndpointRef { Page = "ol_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ol_pct", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            OverLimit = new TransitionOverLimitSpec
            {
                Mode = "allowPercent",
                Percent = JsonDocument.Parse("""{"param":"inv.over_pct"}""").RootElement
            }
        });

        await CreateTransitionAsync(client, adminToken, new TransitionRuleConfig
        {
            Code = "ol_r_split",
            Name = "超额拆单规则",
            Sources = [new TransitionEndpointRef { Page = "ol_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ol_split", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            },
            OverLimit = new TransitionOverLimitSpec { Mode = "split", ToPage = "ol_extra" }
        });

        var (zsToken, _) = await CreateNormalUserWithPermissionsAsync(
            app, client, "zhangsan",
            "lc:ol_src:select", "lc:ol_src:create", "lc:ol_forbid:create", "lc:ol_forbid:select");
        var (overrideToken, _) = await CreateNormalUserWithPermissionsAsync(
            app, client, "approver",
            "lc:ol_forbid:create", "lc:ol_forbid:select", "lc:ol_forbid:action:override");

        var (srcId, srcLines, _) = await CreateAndAuditDocAsync(client, adminToken, "ol_src", new
        {
            supplier_code = "SUP-OL",
            lines = new[] { new { sku = "SKU-OL", qty = 100m, done_qty = 0m } }
        });

        // 张三先占 70 -> 剩余 30
        var occRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_forbid", zsToken, new
        {
            supplier_code = "SUP-OL",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 70m,
                ruleCode = "ol_r_forbid",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 70m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 70m } }
        }));
        occRes.StatusCode.Should().Be(HttpStatusCode.OK, await occRes.Content.ReadAsStringAsync());

        // 1. 无特批权限且未带 reason -> 422 精准占单文案
        var forbidRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_forbid", zsToken, new
        {
            supplier_code = "SUP-OL",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 50m,
                ruleCode = "ol_r_forbid",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 50m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 50m } }
        }));
        forbidRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await forbidRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString().Should().Contain("张三");

        // 2. 无特批权限但带 overrideReason -> 403
        var noPermOverride = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_forbid", zsToken, new
        {
            supplier_code = "SUP-OL",
            overrideReason = "越权放行",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 50m,
                ruleCode = "ol_r_forbid",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 50m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 50m } }
        }));
        noPermOverride.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. 有特批权限 + overrideReason -> 放行成功并写入 LcOpinion(Action="Override")
        var okOverride = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_forbid", overrideToken, new
        {
            supplier_code = "SUP-OL",
            overrideReason = "紧急客户加单特批",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 50m,
                ruleCode = "ol_r_forbid",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 50m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 50m } }
        }));
        okOverride.StatusCode.Should().Be(HttpStatusCode.OK, await okOverride.Content.ReadAsStringAsync());
        var overrideDocId = long.Parse((await okOverride.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opinion = await db.Queryable<LcOpinion>().Where(o => o.PageCode == "ol_forbid" && o.RecordId == overrideDocId && o.Action == "Override").FirstAsync();
                opinion.Should().NotBeNull();
                opinion!.Opinion.Should().Be("紧急客户加单特批");
            }
        }

        // 4. allowPercent 参数比例 (100 * 1.1 = 110 允许，111 拒绝)
        var pctOk = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_pct", adminToken, new
        {
            supplier_code = "SUP-OL",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 110m,
                ruleCode = "ol_r_pct",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 110m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 110m } }
        }));
        pctOk.StatusCode.Should().Be(HttpStatusCode.OK, await pctOk.Content.ReadAsStringAsync());

        var pctFail = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ol_pct", adminToken, new
        {
            supplier_code = "SUP-OL",
            sourceLink = new
            {
                fromPage = "ol_src",
                fromId = srcId,
                fromLineId = srcLines[0],
                qty = 111m,
                ruleCode = "ol_r_pct",
                action = "pull",
                lineLinks = new[] { new { fromId = srcId, fromLineId = srcLines[0], targetRowIndex = 0, qty = 111m } }
            },
            lines = new[] { new { sku = "SKU-OL", qty = 111m } }
        }));
        pctFail.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. split 拆单：请求 125（可用 100）-> 主单 ol_split 100 + 拆单 ol_extra 25
        var splitRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/ol_src/{srcId}/convert", adminToken, new
        {
            transitionRule = "ol_r_split",
            totalQty = 125m
        }));
        splitRes.StatusCode.Should().Be(HttpStatusCode.OK, await splitRes.Content.ReadAsStringAsync());
        var splitData = (await splitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        splitData.GetProperty("targetPage").GetString().Should().Be("ol_split");
        splitData.GetProperty("splitTargetPage").GetString().Should().Be("ol_extra");

        var mainId = long.Parse(splitData.GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);
        var extraId = long.Parse(splitData.GetProperty("splitTargetId").GetString()!, CultureInfo.InvariantCulture);
        var mainDoc = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/ol_split/{mainId}", adminToken))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var extraDoc = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/ol_extra/{extraId}", adminToken))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        mainDoc.GetProperty("lines")[0].GetProperty("qty").GetDecimal().Should().Be(100m);
        extraDoc.GetProperty("lines")[0].GetProperty("qty").GetDecimal().Should().Be(25m);
    }

    [Fact]
    public async Task Convert_SequentialMultiSourceAllocation_FillSceneDefault_And_ActionHandler_ShouldWork()
    {
        using var app = new SeededTransitionApp(new SceneDefaultLocation(WarehouseId: 1, WarehouseCode: "WH-SCENE"));
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var pushAction = new PageActionConfig
        {
            Code = "push_exec",
            Label = "下推执行",
            Sort = 20,
            Scope = "row",
            Handler = "convert",
            Permission = "select",
            TargetPage = "conv_dst",
            TransitionRule = "conv_rule",
            Enabled = true
        };

        await PublishPageAsync(client, token, BuildDocPage("conv_src", "多来源申请单", "source", extraAction: pushAction,
            lineFields: [("qty", "需求数", "plan"), ("done_qty", "已转", "done")]));
        await PublishPageAsync(client, token, BuildDocPage("conv_dst", "合并执行单", "business", includeWarehouse: true,
            lineFields: [("qty", "执行数", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "conv_rule",
            Name = "申请合并下推执行",
            Sources = [new TransitionEndpointRef { Page = "conv_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "conv_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            TargetStatus = "confirmed",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            },
            Fill = new Dictionary<string, List<string>>
            {
                ["warehouse_code"] = ["source", "sceneDefault", "const"]
            }
        });

        var (s1Id, s1Lines, _) = await CreateAndAuditDocAsync(client, token, "conv_src", new
        {
            supplier_code = "SUP-M",
            lines = new[] { new { sku = "SKU-1", qty = 30m, done_qty = 0m }, new { sku = "SKU-2", qty = 50m, done_qty = 0m } }
        });
        var (s2Id, s2Lines, _) = await CreateAndAuditDocAsync(client, token, "conv_src", new
        {
            supplier_code = "SUP-M",
            lines = new[] { new { sku = "SKU-3", qty = 40m, done_qty = 0m } }
        });

        // 跨 2 张来源单按顺序分摊总量 65 -> [30, 35, 0]，并校验 sceneDefault 补齐 warehouse_code="WH-SCENE" 且自动确认 (docStatus=1)
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/conv_src/{s1Id}/convert", token, new
        {
            transitionRule = "conv_rule",
            totalQty = 65m,
            selectedLines = new[]
            {
                new { sourceId = s1Id, sourceLineId = s1Lines[0] },
                new { sourceId = s1Id, sourceLineId = s1Lines[1] },
                new { sourceId = s2Id, sourceLineId = s2Lines[0] }
            }
        }));
        convRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRes.Content.ReadAsStringAsync());
        var convData = (await convRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var dstId = long.Parse(convData.GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);

        var dstDoc = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/conv_dst/{dstId}", token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        dstDoc.GetProperty("docStatus").GetInt32().Should().Be(1);
        dstDoc.GetProperty("warehouse_code").GetString().Should().Be("WH-SCENE");
        var dstLines = dstDoc.GetProperty("lines").EnumerateArray().ToList();
        dstLines.Should().HaveCount(2);
        dstLines[0].GetProperty("qty").GetDecimal().Should().Be(30m);
        dstLines[1].GetProperty("qty").GetDecimal().Should().Be(35m);

        // 通过命令管线操作 handler=="convert" 下推第 2 张来源单剩余 40
        var actRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/conv_src/{s2Id}/actions/push_exec", token, new { }));
        actRes.StatusCode.Should().Be(HttpStatusCode.OK, await actRes.Content.ReadAsStringAsync());
        var actData = (await actRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        actData.GetProperty("targetPage").GetString().Should().Be("conv_dst");
    }

    [Fact]
    public async Task NoSource_AuditPermission_MaxTimes_Supersede_And_Trace_ShouldWork()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        await PublishPageAsync(client, adminToken, BuildDocPage("ns_src", "采购单", "source",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("ns_dst", "入库单", "business",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, adminToken, BuildDocPage("qc_self", "检验单", "quality", includeResult: true,
            lineFields: [("qty", "数量", "plan"), ("done_qty", "已检", "done")]));

        await CreateTransitionAsync(client, adminToken, new TransitionRuleConfig
        {
            Code = "ns_rule",
            Name = "无源校验规则",
            Sources = [new TransitionEndpointRef { Page = "ns_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ns_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            SourceRequired = true
        });

        // 自环复检规则：maxTimes=2, supersede=true, condition: head.result == 'ng'
        await CreateTransitionAsync(client, adminToken, new TransitionRuleConfig
        {
            Code = "qc_recheck",
            Name = "检验不合格复检",
            Sources = [new TransitionEndpointRef { Page = "qc_self", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "qc_self", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            Condition = JsonDocument.Parse("""{"==":[{"var":"head.result"},"ng"]}""").RootElement,
            MaxTimes = 2,
            Supersede = true,
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement, ["result"] = JsonDocument.Parse("\"ng\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        var (normalAuditorToken, _) = await CreateNormalUserWithPermissionsAsync(
            app, client, "auditor_no_ns",
            "lc:ns_dst:create", "lc:ns_dst:select", "lc:ns_dst:audit");
        var (specialAuditorToken, _) = await CreateNormalUserWithPermissionsAsync(
            app, client, "auditor_with_ns",
            "lc:ns_dst:create", "lc:ns_dst:select", "lc:ns_dst:audit", "lc:ns_dst:action:audit_no_source");

        // 1. 无源单建单：noSource=true，普通审核员 403，拥有 audit_no_source 权限用户 200
        var nsCreate = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ns_dst", normalAuditorToken, new
        {
            supplier_code = "SUP-NS",
            lines = new[] { new { sku = "S-NS", qty = 10m } }
        }));
        nsCreate.StatusCode.Should().Be(HttpStatusCode.OK, await nsCreate.Content.ReadAsStringAsync());
        var nsData = (await nsCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        nsData.GetProperty("noSource").GetBoolean().Should().BeTrue();
        var nsId = long.Parse(nsData.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 确认成功
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ns_dst/status", normalAuditorToken, new { ids = new[] { nsId }, to = 1 }));
        // 无 audit_no_source 终审被 403 拦截
        var forbidAudit = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ns_dst/status", normalAuditorToken, new { ids = new[] { nsId }, to = 2 }));
        forbidAudit.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 持 audit_no_source 终审通过
        var okAudit = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ns_dst/status", specialAuditorToken, new { ids = new[] { nsId }, to = 2 }));
        okAudit.StatusCode.Should().Be(HttpStatusCode.OK);

        // 列表按 noSource 筛选 & trace 返回 isNoSource=true
        var pageRes = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/ns_dst/page", adminToken, new
        {
            conditions = new[] { new { field = "noSource", op = "eq", value = true } }
        }))).Content.ReadFromJsonAsync<JsonElement>();
        pageRes.GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        var nsTrace = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/ns_dst/{nsId}/trace", adminToken))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        nsTrace.GetProperty("isNoSource").GetBoolean().Should().BeTrue();

        // 2. maxTimes=2 与 supersede=true 自环复检
        var (qcId, _, _) = await CreateAndAuditDocAsync(client, adminToken, "qc_self", new
        {
            supplier_code = "SUP-QC",
            result = "ng",
            lines = new[] { new { sku = "MAT-QC", qty = 10m, done_qty = 0m } }
        });

        // 第 1 次复检成功
        var r1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/qc_self/{qcId}/convert", adminToken, new { transitionRule = "qc_recheck" }));
        r1.StatusCode.Should().Be(HttpStatusCode.OK, await r1.Content.ReadAsStringAsync());
        var recheck1Id = long.Parse((await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);

        // 第 2 次复检成功，且第 1 次被标记 IsSuperseded=true
        var r2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/qc_self/{qcId}/convert", adminToken, new { transitionRule = "qc_recheck" }));
        r2.StatusCode.Should().Be(HttpStatusCode.OK, await r2.Content.ReadAsStringAsync());
        var recheck2Id = long.Parse((await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);

        // 第 3 次触发超过 maxTimes=2 -> 422 拒绝
        var r3 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/qc_self/{qcId}/convert", adminToken, new { transitionRule = "qc_recheck" }));
        r3.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // trace 应展示被替代节点 recheck1 与有效节点 recheck2
        var qcTrace = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/qc_self/{qcId}/trace?direction=down&depth=3", adminToken))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var nodes = qcTrace.GetProperty("nodes").EnumerateArray().ToList();
        nodes.First(n => long.Parse(n.GetProperty("recordId").GetString()!, CultureInfo.InvariantCulture) == recheck1Id).GetProperty("isSuperseded").GetBoolean().Should().BeTrue();
        nodes.First(n => long.Parse(n.GetProperty("recordId").GetString()!, CultureInfo.InvariantCulture) == recheck2Id).GetProperty("isSuperseded").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AutoPush_OutboxIdempotency_DepthBreaker_DraftWithTask_And_ScheduleScan_ShouldWork()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await PublishPageAsync(client, token, BuildDocPage("ap_src", "暂收审核源", "source",
            lineFields: [("qty", "数量", "plan")]));
        // 目标单要求必填字段 required_note，验证 draftWithTask 降级生成草稿 + 任务
        await PublishPageAsync(client, token, BuildDocPage("ap_dst", "质检目标单", "quality", includeRequiredRemark: true,
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, token, BuildDocPage("sched_src", "在库批次单", "source",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, token, BuildDocPage("sched_dst", "在库复检单", "quality",
            lineFields: [("qty", "数量", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "ap_rule",
            Name = "暂收自动推质检",
            Sources = [new TransitionEndpointRef { Page = "ap_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ap_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "autoPush", On = "audited" },
            RequireSourceStatus = "audited",
            TargetStatus = "audited",
            OnIncomplete = "draftWithTask",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "sched_rule",
            Name = "满90天自动复检",
            Sources = [new TransitionEndpointRef { Page = "sched_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "sched_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "schedule", DateField = "doc_date", AfterDays = 90 },
            RequireSourceStatus = "audited",
            TargetStatus = "draft",
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        // 1. 审核 ap_src：来源单应正常提交（doc_status=2），且 Outbox 入队 1 条 lc.transition.auto_push
        var (apSrcId, _, _) = await CreateAndAuditDocAsync(client, token, "ap_src", new
        {
            supplier_code = "SUP-AP",
            lines = new[] { new { sku = "MAT-AP", qty = 15m } }
        });

        using (var scope = app.Factory.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
            var processed = await dispatcher.DispatchPendingAsync();
            processed.Should().BeGreaterThanOrEqualTo(1);

            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var pushLogs = await db.Queryable<LcPushLog>().Where(p => p.RuleCode == "ap_rule" && p.SourceId == apSrcId).ToListAsync();
                pushLogs.Should().ContainSingle();
                var pushLog = pushLogs[0];
                pushLog.Status.Should().Be(LcPushLogStatus.Draft);
                pushLog.TargetId.Should().NotBeNull();
                pushLog.TaskId.Should().NotBeNull();

                var task = await db.Queryable<SysTask>().Where(t => t.Id == pushLog.TaskId!.Value).FirstAsync();
                task.Should().NotBeNull();
                task!.LinkPage.Should().Be("ap_dst");
                task.LinkId.Should().Be(pushLog.TargetId);

                // 幂等校验：再次投递不应重复创建草稿或任务
                var outbox = await db.Queryable<SysOutbox>().Where(o => o.Type == TransitionAutoPushOutboxHandler.OutboxType).FirstAsync();
                var handler = scope.ServiceProvider.GetServices<IOutboxHandler>().First(h => h.Type == TransitionAutoPushOutboxHandler.OutboxType);
                await handler.HandleAsync(outbox);
                (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_ap_dst WHERE is_deleted = 0")).Should().Be(1);

                // 深度 > 5 熔断校验
                await handler.HandleAsync(new SysOutbox
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = outbox.TenantId,
                    Type = TransitionAutoPushOutboxHandler.OutboxType,
                    PayloadJson = JsonSerializer.Serialize(new AutoPushOutboxPayload
                    {
                        RuleCode = "ap_rule",
                        SourcePage = "ap_src",
                        SourceId = apSrcId,
                        Event = "audited_depth_test",
                        Depth = 6,
                        TraceId = "trace-depth-6"
                    }, JsonOptions)
                });

                var depthFailLog = await db.Queryable<LcPushLog>().Where(p => p.Event == "audited_depth_test").FirstAsync();
                depthFailLog.Should().NotBeNull();
                depthFailLog!.Status.Should().Be(LcPushLogStatus.Failed);
                depthFailLog.Error.Should().Contain("5 层");
                (await db.Queryable<SysExLog>().Where(e => e.ExceptionType == "TransitionDepthLimitExceeded").AnyAsync()).Should().BeTrue();
            }
        }

        // 2. 补齐草稿必填字段 required_note 后，通过 push-logs/{id}/retry 重试推单 -> 晋升为 Success
        long draftTargetId;
        long pushLogId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var pl = await db.Queryable<LcPushLog>().Where(p => p.RuleCode == "ap_rule" && p.SourceId == apSrcId).FirstAsync();
                pushLogId = pl.Id;
                draftTargetId = pl.TargetId!.Value;
            }
        }

        var draftGet = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/ap_dst/{draftTargetId}", token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        draftGet.GetProperty("docStatus").GetInt32().Should().Be(0);
        var draftVer = draftGet.GetProperty("version").GetInt32();

        var fillDraftRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/ap_dst/{draftTargetId}", token, new
        {
            version = draftVer,
            supplier_code = "SUP-AP",
            required_note = "已手工补齐",
            lines = new[] { new { id = draftGet.GetProperty("lines")[0].GetProperty("id").GetString(), sku = "MAT-AP", qty = 15m } }
        }));
        fillDraftRes.StatusCode.Should().Be(HttpStatusCode.OK, await fillDraftRes.Content.ReadAsStringAsync());

        var retryRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/transitions/push-logs/{pushLogId}/retry", token));
        retryRes.StatusCode.Should().Be(HttpStatusCode.OK, await retryRes.Content.ReadAsStringAsync());
        (await retryRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be("Success");

        // 3. 定时触发扫描：1 张满足 doc_date + 90 <= 2026-11-30，1 张未到期
        await CreateAndAuditDocAsync(client, token, "sched_src", new
        {
            supplier_code = "SUP-OLD",
            doc_date = "2026-08-01",
            lines = new[] { new { sku = "LOT-OLD", qty = 20m } }
        });
        await CreateAndAuditDocAsync(client, token, "sched_src", new
        {
            supplier_code = "SUP-NEW",
            doc_date = "2026-11-20",
            lines = new[] { new { sku = "LOT-NEW", qty = 20m } }
        });

        var scanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/transitions/scan-schedules", token));
        scanRes.StatusCode.Should().Be(HttpStatusCode.OK, await scanRes.Content.ReadAsStringAsync());
        (await scanRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("triggered").GetInt32().Should().Be(1);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
            await dispatcher.DispatchPendingAsync();

            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_sched_dst WHERE is_deleted = 0")).Should().Be(1);
        }

        // 再次扫描不应重复触发
        var scanRes2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/transitions/scan-schedules", token));
        (await scanRes2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("triggered").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Concurrency_PullOnRealSqliteFileDb_BeginImmediate_ShouldPreventOverAllocation()
    {
        using var fileApp = new SqliteFileAppFactory();
        var client = fileApp.CreateClient();
        var token = await LoginAsync(client);

        await PublishPageAsync(client, token, BuildDocPage("conc_src", "并发来源单", "source",
            lineFields: [("qty", "计划数量", "plan")]));
        await PublishPageAsync(client, token, BuildDocPage("conc_dst", "并发拉单", "business",
            lineFields: [("qty", "拉取数量", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "conc_rule",
            Name = "并发拉单控制规则",
            Sources = [new TransitionEndpointRef { Page = "conc_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "conc_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            OverLimit = new TransitionOverLimitSpec { Mode = "forbid" },
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        // 来源行共 100
        var (srcId, srcLines, _) = await CreateAndAuditDocAsync(client, token, "conc_src", new
        {
            supplier_code = "SUP-CONC",
            lines = new[] { new { sku = "MAT-CONC", qty = 100m } }
        });

        // 8 个并发 Task 各尝试下推 40（最多 2 个成功，合计 80 <= 100，其余 6 个必须被 422 拦截且无超额/无 500 锁冲突）
        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            using var c = fileApp.CreateClient();
            return await c.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/conc_src/{srcId}/convert", token, new
            {
                transitionRule = "conc_rule",
                selectedLines = new[] { new { sourceId = srcId, sourceLineId = srcLines[0], qty = 40m } }
            }));
        }).ToArray();

        var responses = await Task.WhenAll(tasks);
        var okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var rejectCount = responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity);

        okCount.Should().Be(2);
        rejectCount.Should().Be(6);

        using var scope = fileApp.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var activeLinks = await db.Queryable<LcDocLink>()
                .Where(l => l.FromPage == "conc_src" && l.FromId == srcId && l.IsActive && !l.IsDeleted)
                .ToListAsync();
            activeLinks.Should().HaveCount(2);
            activeLinks.Sum(l => l.Qty).Should().Be(80m);
        }
    }

    [Fact]
    public async Task Trace_MultiLineTransition_ShouldAccumulateNodeQtyAcrossLines()
    {
        using var app = new SeededTransitionApp();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        await PublishPageAsync(client, token, BuildDocPage("ml_src", "多行来源单", "source",
            lineFields: [("qty", "数量", "plan")]));
        await PublishPageAsync(client, token, BuildDocPage("ml_dst", "多行目标单", "quality",
            lineFields: [("qty", "数量", "plan")]));

        await CreateTransitionAsync(client, token, new TransitionRuleConfig
        {
            Code = "ml_rule",
            Name = "多行全量下推",
            Sources = [new TransitionEndpointRef { Page = "ml_src", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = "ml_dst", Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = [] },
            Trigger = new TransitionTriggerSpec { Mode = "convert" },
            RequireSourceStatus = "audited",
            OverLimit = new TransitionOverLimitSpec { Mode = "forbid" },
            FieldMap = new TransitionFieldMap
            {
                Head = new Dictionary<string, JsonElement> { ["supplier_code"] = JsonDocument.Parse("\"supplier_code\"").RootElement },
                Line = new Dictionary<string, JsonElement> { ["sku"] = JsonDocument.Parse("\"sku\"").RootElement }
            }
        });

        var (srcId, srcLines, _) = await CreateAndAuditDocAsync(client, token, "ml_src", new
        {
            supplier_code = "SUP-ML",
            lines = new[]
            {
                new { sku = "MAT-1", qty = 3m },
                new { sku = "MAT-2", qty = 5m }
            }
        });
        srcLines.Should().HaveCount(2);

        var convertRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/ml_src/{srcId}/convert", token, new
        {
            transitionRule = "ml_rule",
            selectedLines = new[]
            {
                new { sourceId = srcId, sourceLineId = srcLines[0], qty = 3m },
                new { sourceId = srcId, sourceLineId = srcLines[1], qty = 5m }
            }
        }));
        convertRes.StatusCode.Should().Be(HttpStatusCode.OK, await convertRes.Content.ReadAsStringAsync());
        var dstId = long.Parse((await convertRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId").GetString()!, CultureInfo.InvariantCulture);

        var downTrace = (await (await client.SendAsync(Authorized(
            HttpMethod.Get, $"/api/v1/lc/ml_src/{srcId}/trace?direction=down&depth=2", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var dstNode = downTrace.GetProperty("nodes").EnumerateArray()
            .First(n => n.GetProperty("pageCode").GetString() == "ml_dst");
        dstNode.GetProperty("qty").GetDecimal().Should().Be(8m);

        var upTrace = (await (await client.SendAsync(Authorized(
            HttpMethod.Get, $"/api/v1/lc/ml_dst/{dstId}/trace?direction=up&depth=2", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var srcNode = upTrace.GetProperty("nodes").EnumerateArray()
            .First(n => n.GetProperty("pageCode").GetString() == "ml_src");
        srcNode.GetProperty("qty").GetDecimal().Should().Be(8m);
    }
}
