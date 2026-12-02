using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Outbox.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class LowCodeCommandPipelineTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class RecordingTrace
    {
        public List<string> Steps { get; } = [];
    }

    private sealed class TracePageHandler(RecordingTrace trace) : IPageHandler
    {
        public string PageCode => "pipe_order";
        public string Description => "管线顺序追踪处理器";

        public Task BeforeSaveAsync(PageSaveContext context, CancellationToken ct = default)
        {
            trace.Steps.Add("Step8:BeforeSave");
            return Task.CompletedTask;
        }

        public Task AfterSaveAsync(PageSaveContext context, CancellationToken ct = default)
        {
            trace.Steps.Add("Step11:AfterSave");
            if (context.HeaderValues.TryGetValue("remark", out var rem)
                && string.Equals(rem?.ToString(), "THROW_AFTER_SAVE", StringComparison.Ordinal))
            {
                throw new BizException("模拟 Step11 AfterSave 异常回滚", 422, 422);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class TraceSideEffectHandler(RecordingTrace trace) : ICommandSideEffectHandler
    {
        public Task ExecuteAsync(CommandPipelineContext ctx, CancellationToken ct = default)
        {
            if (ctx.PageCode != "pipe_order")
                return Task.CompletedTask;

            trace.Steps.Add("Step10:SideEffect");
            ctx.PendingOutboxMessages.Add(new OutboxEnqueueItem(
                "lowcode.pipe_order.saved",
                new { recordId = ctx.RecordId, commandType = ctx.CommandType },
                $"pipe_order:{ctx.RecordId}:{ctx.CommandType}"));

            if (ctx.HeaderValues.TryGetValue("remark", out var rem)
                && string.Equals(rem?.ToString(), "THROW_SIDE_EFFECT", StringComparison.Ordinal))
            {
                throw new BizException("模拟 Step10 副作用异常回滚", 422, 422);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class AppendExecRecordAction : IPageAction
    {
        public string Code => "append_exec";
        public string Label => "登记执行";
        public string PageCode => "pipe_rec_order";
        public string Description => "向 record 执行记录表追加一条执行记录并触发槽位汇总";

        public async Task<object?> ExecuteAsync(PageActionContext context, CancellationToken ct = default)
        {
            var qty = 0m;
            if (context.Payload is not null && context.Payload.TryGetValue("execQty", out var qEl) && qEl.TryGetDecimal(out var qVal))
            {
                qty = qVal;
            }

            var headerId = context.Ids[0];
            var now = DateTime.UtcNow;
            var recId = SnowFlakeSingle.Instance.NextId();
            var maxSort = await context.Db.Ado.GetIntAsync(
                "SELECT COALESCE(MAX(\"sort\"), 0) FROM \"lc_pipe_rec_order_exec_logs\" WHERE \"header_id\" = @hid AND \"tenant_id\" = @tid AND \"is_deleted\" = 0",
                new[] { new SugarParameter("@hid", headerId), new SugarParameter("@tid", context.TenantId) });

            await context.Db.Ado.ExecuteCommandAsync(
                "INSERT INTO \"lc_pipe_rec_order_exec_logs\" " +
                "(\"id\", \"tenant_id\", \"org_id\", \"created_by\", \"created_at\", \"updated_by\", \"updated_at\", \"is_deleted\", \"header_id\", \"sort\", \"version\", \"progress\", \"exec_no\", \"exec_qty\") " +
                "VALUES (@id, @tid, 0, @uid, @now, @uid, @now, 0, @hid, @sort, 1, 0, @execNo, @execQty)",
                new[]
                {
                    new SugarParameter("@id", recId),
                    new SugarParameter("@tid", context.TenantId),
                    new SugarParameter("@uid", context.UserId),
                    new SugarParameter("@now", now),
                    new SugarParameter("@hid", headerId),
                    new SugarParameter("@sort", maxSort + 1),
                    new SugarParameter("@execNo", $"EXEC-{maxSort + 1}"),
                    new SugarParameter("@execQty", qty)
                });

            return new { lineId = recId.ToString(), execQty = qty };
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class SeededPipelineAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }
        public RecordingTrace Trace { get; } = new();

        public SeededPipelineAppFactory(
            bool registerTraceHandlers = false,
            bool registerRecordAction = false,
            TimeProvider? timeProvider = null)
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
                    if (timeProvider is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton(timeProvider);
                    }

                    if (registerTraceHandlers)
                    {
                        services.AddSingleton(Trace);
                        services.AddScoped<IPageHandler, TracePageHandler>();
                        services.AddScoped<ICommandSideEffectHandler, TraceSideEffectHandler>();
                    }

                    if (registerRecordAction)
                    {
                        services.AddScoped<IPageAction, AppendExecRecordAction>();
                    }
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue();
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "default", account, password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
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

    private static PageConfig BuildStandardOrderConfig(string code = "pipe_order", bool includeWarnRule = false, string? requireLinkedSourcePage = null)
    {
        var rules = new List<PageRuleConfig>
        {
            new()
            {
                Id = "calc_line_amt",
                Type = "compute",
                Scope = RuleScope.ForDetail("items"),
                Target = "amount",
                Trigger = "change",
                Logic = JsonDocument.Parse("""{"*":[{"var":"qty"},{"var":"price"}]}""").RootElement
            },
            new()
            {
                Id = "calc_total",
                Type = "compute",
                Scope = RuleScope.ForHeader(),
                Target = "total_amount",
                Trigger = "change",
                Logic = JsonDocument.Parse("""{"sum":"items.amount"}""").RootElement
            }
        };

        if (includeWarnRule)
        {
            rules.Add(new PageRuleConfig
            {
                Id = "warn_big_amount",
                Type = "validate",
                Scope = RuleScope.ForHeader(),
                Level = "warn",
                Message = "单据总金额超过 500，请确认是否继续",
                Stages = ["save"],
                Logic = JsonDocument.Parse("""{"<=":[{"var":"head.total_amount"},500]}""").RootElement
            });
        }

        if (!string.IsNullOrWhiteSpace(requireLinkedSourcePage))
        {
            rules.Add(new PageRuleConfig
            {
                Id = "req_audited_src",
                Type = "requireLinked",
                Scope = RuleScope.ForHeader(),
                Stages = ["audit"],
                Message = "上游采购申请单必须已审核才允许审核本单据",
                Logic = JsonDocument.Parse("""{"==":[1,1]}""").RootElement,
                Linked = new RequireLinkedConfig
                {
                    Page = requireLinkedSourcePage,
                    Status = "audited",
                    Direction = "up"
                }
            });
        }

        return new PageConfig
        {
            Basic = new PageBasicConfig { Code = code, Name = "管线订单", Layout = "masterDetail", Audit = "confirmAudit" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "单据号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, List = new FieldListConfig { Show = true, QuickFilter = true } },
                    new FieldConfig { Code = "supplier_code", Label = "供应商编码", DataType = "string", Length = 50, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true } },
                    new FieldConfig { Code = "total_amount", Label = "总金额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money", List = new FieldListConfig { Show = true } },
                    new FieldConfig { Code = "remark", Label = "备注", DataType = "string", Length = 200, Control = "input", List = new FieldListConfig { Show = true } }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "items",
                    Title = "订单明细",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "sku", Label = "物料编码", DataType = "string", Length = 50, Control = "input", Required = true, List = new FieldListConfig { Show = true, QuickFilter = true } },
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                        new FieldConfig { Code = "price", Label = "单价", DataType = "decimal", Precision = 18, Scale = 2, Control = "decimal", Required = true },
                        new FieldConfig { Code = "amount", Label = "行金额", DataType = "decimal", Precision = 18, Scale = 2, Control = "money" },
                        new FieldConfig { Code = "done_qty", Label = "已执行数量", DataType = "decimal", Precision = 18, Scale = 2, Control = "decimal", Slot = "done" }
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
                new()
                {
                    Code = "audit", Label = "审核", Sort = 6, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true, BlockedWhenHeld = true,
                    EnabledWhen = JsonDocument.Parse("""{"==":[{"var":"head.doc_status"},1]}""").RootElement,
                    DisabledReason = "仅已确认单据允许审核"
                },
                new() { Code = "unaudit", Label = "反审核", Sort = 7, Scope = "batch", Handler = "builtin.flow.unaudit", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
                new() { Code = "reject", Label = "驳回", Sort = 8, Scope = "row", Handler = "builtin.flow.reject", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
                new() { Code = "close", Label = "关闭", Sort = 9, Scope = "row", Handler = "builtin.flow.close", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
                new() { Code = "reopen", Label = "重新打开", Sort = 10, Scope = "row", Handler = "builtin.flow.reopen", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
                new() { Code = "revoke_line", Label = "撤销明细", Sort = 11, Scope = "row", Handler = "builtin.revokeLine", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
                new() { Code = "hold", Label = "挂起", Sort = 12, Scope = "row", Handler = "builtin.hold", Permission = "other", Enabled = true, BlockedWhenHeld = false },
                new() { Code = "release", Label = "解除挂起", Sort = 13, Scope = "row", Handler = "builtin.release", Permission = "other", Enabled = true, BlockedWhenHeld = false }
            },
            Rules = rules,
            Menu = new PageMenuConfig { ParentId = "0", Sort = 50, Client = "All" }
        };
    }

    [Fact]
    public async Task Pipeline_IdempotencyKey_And_BizDedupKey_ShouldReplayWithoutReExecuting()
    {
        using var app = new SeededPipelineAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        await PublishPageAsync(client, token, BuildStandardOrderConfig("idem_order"));

        var createBody = new
        {
            supplier_code = "SUP-IDEM",
            order_no = "CLIENT-IGNORED-999", // Step 5: 流水号提交值应被忽略
            items = new[] { new { sku = "SKU-A", qty = 2, price = 15m, done_qty = 0m } }
        };

        var r1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_order", token, createBody, idempotencyKey: "k-create-1"));
        r1.StatusCode.Should().Be(HttpStatusCode.OK, await r1.Content.ReadAsStringAsync());
        r1.Headers.Contains("X-Idempotent-Replayed").Should().BeFalse();
        var d1 = (await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var id = d1.GetProperty("id").GetString()!;
        var orderNo = d1.GetProperty("order_no").GetString()!;
        orderNo.Should().NotBe("CLIENT-IGNORED-999");
        d1.GetProperty("version").GetInt32().Should().Be(1);

        // 重复相同 Idempotency-Key：返回原结果并带出 duplicated: true 与 X-Idempotent-Replayed: true
        var r2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_order", token, createBody, idempotencyKey: "k-create-1"));
        r2.StatusCode.Should().Be(HttpStatusCode.OK);
        r2.Headers.GetValues("X-Idempotent-Replayed").Should().Contain("true");
        var d2 = (await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        d2.GetProperty("id").GetString().Should().Be(id);
        d2.GetProperty("order_no").GetString().Should().Be(orderNo);
        d2.GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 验证 bizDedupKey 跨不同请求去重
        var dedupBody = new
        {
            bizDedupKey = "RECV-2026-001|LOT-9",
            supplier_code = "SUP-DEDUP",
            items = new[] { new { sku = "SKU-B", qty = 1, price = 20m, done_qty = 0m } }
        };
        var dRes1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_order", token, dedupBody));
        dRes1.StatusCode.Should().Be(HttpStatusCode.OK);
        var dedupId = (await dRes1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var dRes2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_order", token, dedupBody));
        dRes2.StatusCode.Should().Be(HttpStatusCode.OK);
        dRes2.Headers.GetValues("X-Idempotent-Replayed").Should().Contain("true");
        var dRes2Data = (await dRes2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        dRes2Data.GetProperty("id").GetString().Should().Be(dedupId);
        dRes2Data.GetProperty("duplicated").GetBoolean().Should().BeTrue();

        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_idem_order")).Should().Be(2);
    }

    [Fact]
    public async Task Pipeline_FixedStepOrder_SideEffectOutbox_And_Rollback_ShouldHold()
    {
        using var app = new SeededPipelineAppFactory(registerTraceHandlers: true);
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        await PublishPageAsync(client, token, BuildStandardOrderConfig("pipe_order"));

        var okRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pipe_order", token, new
        {
            supplier_code = "SUP-OK",
            remark = "normal",
            items = new[] { new { sku = "S1", qty = 2, price = 50m, done_qty = 0m } }
        }));
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);
        app.Trace.Steps.Should().Equal("Step8:BeforeSave", "Step10:SideEffect", "Step11:AfterSave");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<SysOutbox>().Where(o => o.Type == "lowcode.pipe_order.saved").CountAsync()).Should().Be(1);
            }
        }

        // Step 10 异常时整单（含单头、明细、流水号、Outbox）全部回滚
        var failSideRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pipe_order", token, new
        {
            supplier_code = "SUP-FAIL-10",
            remark = "THROW_SIDE_EFFECT",
            items = new[] { new { sku = "S2", qty = 1, price = 10m, done_qty = 0m } }
        }));
        failSideRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Step 11 异常时整单（含 Outbox）全部回滚
        var failAfterRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pipe_order", token, new
        {
            supplier_code = "SUP-FAIL-11",
            remark = "THROW_AFTER_SAVE",
            items = new[] { new { sku = "S3", qty = 1, price = 10m, done_qty = 0m } }
        }));
        failAfterRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_pipe_order")).Should().Be(1);
                (await db.Queryable<SysOutbox>().Where(o => o.Type == "lowcode.pipe_order.saved").CountAsync()).Should().Be(1);
            }
        }
    }

    [Fact]
    public async Task Pipeline_WarnAck_RequireLinked_And_ErrorKeyContract_ShouldEnforce()
    {
        using var app = new SeededPipelineAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 发布上游采购申请单（需要审核后才可被下游引用审核）与带 warn + requireLinked 的订单
        await PublishPageAsync(client, token, BuildStandardOrderConfig("src_pr"));
        await PublishPageAsync(client, token, BuildStandardOrderConfig("warn_po", includeWarnRule: true, requireLinkedSourcePage: "src_pr"));

        // 2. §7.10 错误键：head.* 与 details.* 与 filters[0]
        var badFieldRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/warn_po", token, new
        {
            supplier_code = "",
            items = new[] { new { sku = "S1", qty = "not-an-int", price = 10m, done_qty = 0m } }
        }));
        badFieldRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errJson = await badFieldRes.Content.ReadFromJsonAsync<JsonElement>();
        var errFields = errJson.GetProperty("data").GetProperty("errors")
            .EnumerateArray().Select(e => e.GetProperty("field").GetString()!).ToList();
        errFields.Should().Contain(["head.supplier_code", "details.items[0].qty"]);

        var badFilterRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/warn_po/page", token, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "non_existent", op = "eq", value = "x" } }
        }));
        badFilterRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var fErrFields = (await badFilterRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("errors")
            .EnumerateArray().Select(e => e.GetProperty("field").GetString()!).ToList();
        fErrFields.Should().Contain("filters[0]");

        // 3. 创建上游采购申请单（草稿 status=0）
        var srcCreate = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/src_pr", token, new
        {
            supplier_code = "SUP-SRC",
            items = new[] { new { sku = "S1", qty = 1, price = 10m, done_qty = 0m } }
        }));
        srcCreate.StatusCode.Should().Be(HttpStatusCode.OK);
        var srcId = long.Parse((await srcCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        // 4. 创建下游订单触发 warn 规则（total_amount = 1000 > 500）-> 422 requireWarningAck
        var warnRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/warn_po", token, new
        {
            supplier_code = "SUP-WARN",
            sourceLink = new { fromPage = "src_pr", fromId = srcId, qty = 10m, action = "openPage" },
            items = new[] { new { sku = "S1", qty = 10, price = 100m, done_qty = 0m } }
        }));
        warnRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var warnData = (await warnRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        warnData.GetProperty("requireWarningAck").GetBoolean().Should().BeTrue();
        warnData.GetProperty("warnings")[0].GetProperty("ruleId").GetString().Should().Be("warn_big_amount");

        // 带上 acknowledgedWarnings 再次提交 -> 200 并写入确认操作日志 & lc_doc_link
        var ackRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/warn_po", token, new
        {
            supplier_code = "SUP-WARN",
            acknowledgedWarnings = new[] { "warn_big_amount" },
            sourceLink = new { fromPage = "src_pr", fromId = srcId, qty = 10m, action = "openPage" },
            items = new[] { new { sku = "S1", qty = 10, price = 100m, done_qty = 0m } }
        }));
        ackRes.StatusCode.Should().Be(HttpStatusCode.OK, await ackRes.Content.ReadAsStringAsync());
        var poId = (await ackRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 5. requireLinked 检查：确认通过，但上游未审核时审核被拒 (422)
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/warn_po/{poId}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var blockedAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/warn_po/{poId}/actions/audit", token, new { }));
        blockedAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 审核上游 src_pr -> 再次审核 warn_po 放行 (200)
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/src_pr/{srcId}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/src_pr/{srcId}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/warn_po/{poId}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 已被下游引用时，尝试反审核上游 src_pr -> 上游保护 422 拒绝
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/src_pr/{srcId}/actions/unaudit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await app.DrainLogsAsync();
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            (await db.Queryable<SysOpLog>().AnyAsync(o => o.Action.Contains("warn_big_amount"))).Should().BeTrue();
        }
    }

    [Fact]
    public async Task FlowActions_RejectCloseReopen_HoldRelease_RevokeLine_BatchAndDetailFilter_ShouldWork()
    {
        using var app = new SeededPipelineAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        await PublishPageAsync(client, token, BuildStandardOrderConfig("flow_order"));

        // 创建两张单据（其中第一张有两个明细行用于验证 detailCode.field EXISTS 不会重复单头）
        var c1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/flow_order", token, new
        {
            supplier_code = "SUP-F1",
            items = new[]
            {
                new { sku = "SKU-MATCH", qty = 2, price = 10m, done_qty = 2m },
                new { sku = "SKU-MATCH", qty = 3, price = 20m, done_qty = 0m }
            }
        }));
        c1.StatusCode.Should().Be(HttpStatusCode.OK);
        var d1 = (await c1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var id1 = d1.GetProperty("id").GetString()!;
        var line1Id = long.Parse(d1.GetProperty("items")[0].GetProperty("id").GetString()!);

        var c2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/flow_order", token, new
        {
            supplier_code = "SUP-F2",
            items = new[] { new { sku = "SKU-OTHER", qty = 1, price = 10m, done_qty = 0m } }
        }));
        var id2 = (await c2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 1. EXISTS 明细条件过滤不会重复返回 id1
        var detailFilterRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/flow_order/page", token, new
        {
            page = 1,
            pageSize = 10,
            conditions = new[] { new { field = "items.sku", op = "eq", value = "SKU-MATCH" } }
        }));
        detailFilterRes.StatusCode.Should().Be(HttpStatusCode.OK, await detailFilterRes.Content.ReadAsStringAsync());
        var pageItems = (await detailFilterRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        pageItems.GetArrayLength().Should().Be(1);
        pageItems[0].GetProperty("id").GetString().Should().Be(id1);

        // 2. 驳回必须填意见（0->1->reject->0）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/reject", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/reject", token, new { opinion = "数量需核实" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. EnabledWhen 校验（草稿不能直接 audit -> 422 输出 DisabledReason）
        var ewFail = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/audit", token, new { }));
        ewFail.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ewFail.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString().Should().Be("仅已确认单据允许审核");

        // 4. 批量操作独立事务部分成功：id1 确认，id2 保持草稿 -> 批量 audit
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var batchAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/flow_order/actions/audit", token, new
        {
            ids = new[] { id1, id2 }
        }));
        batchAuditRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var batchData = (await batchAuditRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        batchData.GetProperty("succeeded").GetArrayLength().Should().Be(1);
        batchData.GetProperty("failed").GetArrayLength().Should().Be(1);

        // 5. 撤销明细（已审核行：必填原因，写入 lc_revoke_log，置回 0，不可重复撤销）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/revoke_line", token, new
        {
            detailCode = "items",
            lineId = line1Id
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/revoke_line", token, new
        {
            detailCode = "items",
            lineId = line1Id,
            reason = "发错批次撤销"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 重复撤销返回 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/revoke_line", token, new
        {
            detailCode = "items",
            lineId = line1Id,
            reason = "重复"
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 6. 挂起与解除挂起
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/hold", token, new { reason = "质量异常隔离" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/hold", token, new { reason = "重复挂起" })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 挂起状态禁止关闭 (BlockedWhenHeld = true -> 422)
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/close", token, new { reason = "关闭" })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 查询单据 isHeld == true
        var heldDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/flow_order/{id1}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        heldDetail.GetProperty("isHeld").GetBoolean().Should().BeTrue();
        heldDetail.GetProperty("items")[0].GetProperty("done_qty").GetDecimal().Should().Be(0m);

        // 解除挂起必填 resultNote
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/release", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/release", token, new { resultNote = "复检合格解挂" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 7. 关闭 (2->3) 与重新打开 (3->2)
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/close", token, new { reason = "手动完结" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var closedDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/flow_order/{id1}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        closedDetail.GetProperty("docStatus").GetInt32().Should().Be(3);
        closedDetail.GetProperty("closedBy").GetString().Should().NotBeNullOrWhiteSpace();

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/flow_order/{id1}/actions/reopen", token, new { reason = "继续执行" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var reopenedDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/flow_order/{id1}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        reopenedDetail.GetProperty("docStatus").GetInt32().Should().Be(2);

        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var id1Long = long.Parse(id1);
            (await db.Queryable<LcOpinion>().Where(o => o.RecordId == id1Long).Select(o => o.Action).ToListAsync())
                .Should().Contain(["Reject", "Close", "Reopen"]);
            (await db.Queryable<LcRevokeLog>().Where(r => r.RecordId == id1Long).CountAsync()).Should().Be(1);
            var holdRec = await db.Queryable<LcHold>().FirstAsync(h => h.RecordId == id1Long);
            holdRec.IsActive.Should().BeFalse();
            holdRec.ResultNote.Should().Be("复检合格解挂");
        }
    }

    [Fact]
    public async Task BlankRow_RecordDetailProtection_AutoAuditParam_And_StatusFields_ShouldWork()
    {
        using var app = new SeededPipelineAppFactory(registerRecordAction: true);
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 插入系统参数控制 autoAudit
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var tid = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
                await db.Insertable(new SysParamDef
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    Key = "test.pipe_auto_audit",
                    Name = "管线测试自动审核",
                    Module = "lowcode",
                    ValueType = ParamValueTypes.Bool,
                    DefaultValue = "false",
                    ScopesJson = "[\"global\"]"
                }).ExecuteCommandAsync();
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tid,
                    Key = "test.pipe_auto_audit",
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = "true"
                }).ExecuteCommandAsync();
            }
        }

        var cfg = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "pipe_rec_order",
                Name = "记录汇总单",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                AutoAudit = JsonDocument.Parse("""{"param":"test.pipe_auto_audit"}""").RootElement
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "doc_no", Label = "单号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, List = new FieldListConfig { Show = true } },
                    new FieldConfig { Code = "done_total", Label = "累计执行数", DataType = "decimal", Precision = 18, Scale = 2, Control = "decimal", List = new FieldListConfig { Show = true }, Slot = "done" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "items",
                    Title = "计划明细",
                    Kind = "edit",
                    Fields =
                    [
                        new FieldConfig { Code = "sku", Label = "物料", DataType = "string", Length = 50, Control = "input", Required = true }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "exec_logs",
                    Title = "执行记录",
                    Kind = "record",
                    Fields =
                    [
                        new FieldConfig { Code = "exec_no", Label = "执行流水", DataType = "string", Length = 50, Control = "input" },
                        new FieldConfig { Code = "exec_qty", Label = "执行数量", DataType = "decimal", Precision = 18, Scale = 2, Control = "decimal", Slot = "done" }
                    ]
                }
            ],
            StatusFields =
            [
                new StatusFieldConfig
                {
                    Code = "prod_status",
                    Label = "生产状态",
                    Initial = "pending",
                    Values =
                    [
                        new StatusValueConfig { Code = "pending", Label = "未开工" },
                        new StatusValueConfig { Code = "running", Label = "生产中" }
                    ],
                    Transitions =
                    [
                        new StatusTransitionConfig
                        {
                            From = ["pending"],
                            To = "running",
                            By = new StatusTransitionTriggerConfig { Action = "append_exec" }
                        }
                    ]
                }
            ],
            Actions = new PageActionCollection
            {
                new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
                new() { Code = "append_exec", Label = "登记执行", Sort = 3, Scope = "row", Handler = "plugin.append_exec", Permission = "other", Enabled = true },
                new() { Code = "revoke_exec", Label = "撤销执行", Sort = 4, Scope = "row", Handler = "builtin.revokeLine", Permission = "unaudit", Enabled = true }
            },
            Menu = new PageMenuConfig { ParentId = "0", Sort = 51, Client = "All" }
        };

        await PublishPageAsync(client, token, cfg);

        // 1. 尝试直接提交 kind == "record" 行 -> 422 拒绝
        var manualRecRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pipe_rec_order", token, new
        {
            items = new[] { new { sku = "SKU-1" } },
            exec_logs = new[] { new { exec_no = "HACK", exec_qty = 5m } }
        }));
        manualRecRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 2. blankRow 剔除 + autoAudit 经参数中心生效 -> docStatus == 2 & prod_status == "pending"
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pipe_rec_order", token, new
        {
            items = new object[]
            {
                new { sku = "SKU-1" },
                new { sku = "" } // blankRow: 所有业务字段为空，自动剔除不报 Required 错误
            },
            exec_logs = new object[] { new { exec_no = "", exec_qty = (decimal?)null } }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var created = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var id = created.GetProperty("id").GetString()!;
        created.GetProperty("docStatus").GetInt32().Should().Be(2);
        created.GetProperty("prod_status").GetString().Should().Be("pending");
        created.GetProperty("items").GetArrayLength().Should().Be(1);

        // 3. 通过自定义操作 append_exec 追加记录表并自动汇总至单头 done_total + 推进 statusFields
        var execRes1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pipe_rec_order/{id}/actions/append_exec", token, new
        {
            payload = new { execQty = 12.5m }
        }));
        execRes1.StatusCode.Should().Be(HttpStatusCode.OK, await execRes1.Content.ReadAsStringAsync());
        var execLineId = long.Parse((await execRes1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("lineId").GetString()!);

        var afterExec = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pipe_rec_order/{id}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterExec.GetProperty("done_total").GetDecimal().Should().Be(12.50m);
        afterExec.GetProperty("prod_status").GetString().Should().Be("running");
        afterExec.GetProperty("exec_logs").GetArrayLength().Should().Be(1);

        // 4. 对 record 明细行执行 revokeLine：生成负向冲回行，done_total 冲回为 0，原行保持可追溯
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pipe_rec_order/{id}/actions/revoke_exec", token, new
        {
            detailCode = "exec_logs",
            lineId = execLineId,
            reason = "撤销误登记"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var afterRevoke = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pipe_rec_order/{id}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        afterRevoke.GetProperty("done_total").GetDecimal().Should().Be(0m);
        afterRevoke.GetProperty("exec_logs").GetArrayLength().Should().Be(2);
        afterRevoke.GetProperty("exec_logs")[1].GetProperty("exec_qty").GetDecimal().Should().Be(-12.50m);
    }

    [Fact]
    public async Task Pipeline_IdempotencyKey_WithFrozenHistoricalTimeProvider_ShouldReplayAndExpireByInjectedClock()
    {
        var frozenStart = new DateTimeOffset(2025, 1, 15, 8, 0, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(frozenStart);
        using var app = new SeededPipelineAppFactory(timeProvider: clock);
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        await PublishPageAsync(client, token, BuildStandardOrderConfig("idem_clock_order"));

        var createBody = new
        {
            supplier_code = "SUP-CLK",
            items = new[] { new { sku = "SKU-CLK", qty = 2, price = 15m, done_qty = 0m } }
        };

        var r1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_clock_order", token, createBody, idempotencyKey: "k-clock-1"));
        r1.StatusCode.Should().Be(HttpStatusCode.OK, await r1.Content.ReadAsStringAsync());
        var d1 = (await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var id1 = d1.GetProperty("id").GetString()!;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var req = await db.Queryable<LcCommandRequest>()
                    .Where(r => r.PageCode == "idem_clock_order" && r.IdempotencyKey == "k-clock-1")
                    .FirstAsync();
                req.Should().NotBeNull();
                req!.ExpireAt.Should().Be(frozenStart.UtcDateTime.AddHours(24));
            }
        }

        // +1h 仍在有效期内 -> 命中幂等重放
        clock.Advance(TimeSpan.FromHours(1));
        var r2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_clock_order", token, createBody, idempotencyKey: "k-clock-1"));
        r2.StatusCode.Should().Be(HttpStatusCode.OK);
        r2.Headers.GetValues("X-Idempotent-Replayed").Should().Contain("true");
        var d2 = (await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        d2.GetProperty("id").GetString().Should().Be(id1);
        d2.GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 再推进 +24h（累计 +25h，超过 24h 过期窗口）-> 应失效并重新执行生成第 2 条单据
        clock.Advance(TimeSpan.FromHours(24));
        var r3 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/idem_clock_order", token, createBody, idempotencyKey: "k-clock-1"));
        r3.StatusCode.Should().Be(HttpStatusCode.OK, await r3.Content.ReadAsStringAsync());
        r3.Headers.Contains("X-Idempotent-Replayed").Should().BeFalse();
        var d3 = (await r3.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        d3.GetProperty("id").GetString().Should().NotBe(id1);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await db.Ado.GetIntAsync("SELECT COUNT(1) FROM lc_idem_clock_order")).Should().Be(2);
        }
    }
}
