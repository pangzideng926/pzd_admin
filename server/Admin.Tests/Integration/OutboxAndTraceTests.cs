using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Jobs;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Outbox.Entities;
using Admin.Server.Features.System.Posts;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

[ApiController]
[Route("api/v1/outbox-trace-probe")]
public sealed class OutboxTraceProbeController : ControllerBase
{
    public sealed record ProbeInput(string Name);

    [HttpGet("ok")]
    [AllowAnonymous]
    public ApiResult<string> OkProbe() => ApiResult.Ok("ok");

    [HttpPost("validate")]
    [AllowAnonymous]
    public ApiResult<ProbeInput> ValidateProbe([FromBody] ProbeInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new FluentValidation.ValidationException("名称不能为空");

        return ApiResult.Ok(input);
    }

    [HttpGet("forbidden")]
    [Permission("system:outbox:other")]
    public ApiResult<string> ForbiddenProbe() => ApiResult.Ok("allowed");

    [HttpGet("unhandled")]
    [AllowAnonymous]
    public ApiResult ThrowUnhandled()
        => throw new InvalidOperationException("PROBE_UNHANDLED_EXCEPTION");
}

public sealed class OutboxAndTraceTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class InMemorySerilogSink : ILogEventSink
    {
        private readonly List<LogEvent> _events = [];
        private readonly Lock _lock = new();

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_lock)
                {
                    return _events.ToArray();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_lock)
            {
                _events.Add(logEvent);
            }
        }
    }

    private sealed class ProbeOutboxState
    {
        public bool ShouldFail { get; set; }
        public int ExecutionCount { get; set; }
        public List<(long? TenantId, string? TraceId, string Payload)> Captured { get; } = [];
    }

    private sealed class ProbeOutboxHandler(
        ICurrentTenant currentTenant,
        ISqlSugarClient db,
        ProbeOutboxState state) : IOutboxHandler
    {
        public string Type => "probe.event";

        public async Task HandleAsync(SysOutbox message, CancellationToken ct = default)
        {
            state.ExecutionCount++;
            if (state.ShouldFail)
                throw new InvalidOperationException("Simulated outbox handler failure");

            state.Captured.Add((currentTenant.TenantId, TraceContext.CurrentTraceId, message.PayloadJson));

            // 模拟业务处理写库触发 DiffLog，验证沿用原 TraceId
            using var doc = JsonDocument.Parse(message.PayloadJson);
            if (doc.RootElement.TryGetProperty("createPostCode", out var codeEl))
            {
                var code = codeEl.GetString()!;
                await db.Insertable(new Server.Features.System.Posts.Entities.SysPost
                {
                    Name = $"Outbox岗位_{code}",
                    Code = code,
                    Sort = 99,
                    Status = 1
                }).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        }
    }

    private sealed class ProbeTenantJob(
        IServiceScopeFactory scopeFactory,
        IOptions<PeriodicJobOptions> options,
        IHostEnvironment hostEnvironment,
        Serilog.ILogger logger,
        Func<IServiceProvider, TenantExecutionInfo, CancellationToken, Task> handler)
        : TenantPeriodicJobService(scopeFactory, options, hostEnvironment, logger)
    {
        protected override TimeSpan GetInterval(PeriodicJobOptions opts) => TimeSpan.FromSeconds(5);

        protected override Task ExecuteForTenantAsync(
            IServiceProvider sp,
            TenantExecutionInfo tenant,
            CancellationToken ct)
            => handler(sp, tenant, ct);
    }

    private sealed class OutboxTestAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }
        public ProbeOutboxState OutboxState { get; } = new();
        public MutableTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        public InMemorySerilogSink SerilogSink { get; } = new();

        public OutboxTestAppFactory(Action<IServiceCollection>? configureServices = null)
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
                    services.AddControllers().AddApplicationPart(typeof(OutboxTraceProbeController).Assembly);
                    services.AddSingleton<TimeProvider>(Clock);
                    services.AddSingleton(OutboxState);
                    services.AddOutboxServices();
                    services.AddScoped<IOutboxHandler, ProbeOutboxHandler>();
                    configureServices?.Invoke(services);
                });
            });

            // 在集中接线修改 DatabaseInitializer.cs 前，确保测试库建好 SysOutbox 及最新 SysOpLog / SysDiffLog 列
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(typeof(SysOutbox), typeof(SysOpLog), typeof(SysDiffLog));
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
        object? body = null,
        string? traceParent = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrEmpty(traceParent))
            req.Headers.TryAddWithoutValidation("traceparent", traceParent);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOptions);
        return req;
    }

    [Fact]
    public async Task TraceId_ShouldPropagateW3CTraceParent_AndAppearInHeadersAndAllErrorBodies()
    {
        using var app = new OutboxTestAppFactory();
        var client = app.CreateClient();
        const string expectedTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        const string traceParent = $"00-{expectedTraceId}-00f067aa0ba902b7-01";

        // 1. 无 traceparent 的成功请求应生成 32 位 hex X-Trace-Id
        var autoRes = await client.GetAsync("/api/v1/outbox-trace-probe/ok");
        autoRes.StatusCode.Should().Be(HttpStatusCode.OK);
        autoRes.Headers.TryGetValues("X-Trace-Id", out var autoHeaders).Should().BeTrue();
        var autoTraceId = autoHeaders!.Single();
        autoTraceId.Should().MatchRegex("^[0-9a-f]{32}$");

        // 2. 带 W3C traceparent 的成功请求沿用 traceId
        using (var okReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/outbox-trace-probe/ok"))
        {
            okReq.Headers.TryAddWithoutValidation("traceparent", traceParent);
            var okRes = await client.SendAsync(okReq);
            okRes.StatusCode.Should().Be(HttpStatusCode.OK);
            okRes.Headers.GetValues("X-Trace-Id").Single().Should().Be(expectedTraceId);
        }

        // 3. 400 参数校验错误：X-Trace-Id 与 JSON 体 traceId 一致
        using (var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/outbox-trace-probe/validate"))
        {
            badReq.Headers.TryAddWithoutValidation("traceparent", traceParent);
            badReq.Content = JsonContent.Create(new { name = "" }, options: JsonOptions);
            var badRes = await client.SendAsync(badReq);
            badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            badRes.Headers.GetValues("X-Trace-Id").Single().Should().Be(expectedTraceId);
            var badJson = await badRes.Content.ReadFromJsonAsync<JsonElement>();
            badJson.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        }

        // 4. 401 未登录错误（JwtBearer OnChallenge）
        using (var unauthReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/outbox-trace-probe/forbidden"))
        {
            unauthReq.Headers.TryAddWithoutValidation("traceparent", traceParent);
            var unauthRes = await client.SendAsync(unauthReq);
            unauthRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            unauthRes.Headers.GetValues("X-Trace-Id").Single().Should().Be(expectedTraceId);
            var unauthJson = await unauthRes.Content.ReadFromJsonAsync<JsonElement>();
            unauthJson.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        }

        // 5. 403 无权访问错误（PermissionAuthorizationFilter）
        var staffToken = await CreateNormalUserAndLoginAsync(app, client, []);
        using (var forbiddenReq = Authorized(HttpMethod.Get, "/api/v1/outbox-trace-probe/forbidden", staffToken, traceParent: traceParent))
        {
            var forbiddenRes = await client.SendAsync(forbiddenReq);
            forbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            forbiddenRes.Headers.GetValues("X-Trace-Id").Single().Should().Be(expectedTraceId);
            var forbiddenJson = await forbiddenRes.Content.ReadFromJsonAsync<JsonElement>();
            forbiddenJson.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        }

        // 6. 500 内部异常（GlobalExceptionMiddleware）
        using (var errReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/outbox-trace-probe/unhandled"))
        {
            errReq.Headers.TryAddWithoutValidation("traceparent", traceParent);
            var errRes = await client.SendAsync(errReq);
            errRes.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            errRes.Headers.GetValues("X-Trace-Id").Single().Should().Be(expectedTraceId);
            var errJson = await errRes.Content.ReadFromJsonAsync<JsonElement>();
            errJson.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        }
    }

    [Fact]
    public async Task TraceId_ShouldCorrelateOpLog_DiffLog_And_ExLog_AndSupportTraceIdQueries()
    {
        using var app = new OutboxTestAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        const string writeTraceId = "aa11bb22cc33dd44ee55ff6677889900";
        const string writeTraceParent = $"00-{writeTraceId}-00f067aa0ba902b7-01";
        const string exTraceId = "1234567890abcdef1234567890abcdef";
        const string exTraceParent = $"00-{exTraceId}-00f067aa0ba902b7-01";

        // 触发写操作：OpLog + DiffLog
        var createRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/posts",
            adminToken,
            new PostSaveRequest
            {
                Name = "Trace串联岗位",
                Code = "TRACE_POST_01",
                Sort = 1,
                Status = 1
            },
            writeTraceParent));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());

        // 再触发一次其他 traceId 的写操作以验证精确过滤
        await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/posts",
            adminToken,
            new PostSaveRequest
            {
                Name = "其他Trace岗位",
                Code = "TRACE_POST_02",
                Sort = 2,
                Status = 1
            },
            "00-ffffffffffffffffffffffffffffff00-00f067aa0ba902b7-01"));

        // 触发异常日志（带管理员 token 归属当前租户）
        using (var errReq = Authorized(HttpMethod.Get, "/api/v1/outbox-trace-probe/unhandled", adminToken, traceParent: exTraceParent))
        {
            (await client.SendAsync(errReq)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        }

        await app.DrainLogsAsync();

        // 按 traceId 查询 ops 与 diffs
        var opsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/ops?traceId={writeTraceId}", adminToken));
        opsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var opsJson = await opsRes.Content.ReadFromJsonAsync<JsonElement>();
        var opItems = opsJson.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        opItems.Should().ContainSingle();
        opItems[0].GetProperty("traceId").GetString().Should().Be(writeTraceId);

        var diffsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/diffs?traceId={writeTraceId}", adminToken));
        diffsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var diffsJson = await diffsRes.Content.ReadFromJsonAsync<JsonElement>();
        var diffItems = diffsJson.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        diffItems.Should().ContainSingle();
        diffItems[0].GetProperty("traceId").GetString().Should().Be(writeTraceId);
        diffItems[0].GetProperty("tableName").GetString().Should().Be("sys_post");

        // 按 traceId 查询 ex
        var exRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/ex?traceId={exTraceId}", adminToken));
        exRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var exItems = (await exRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        exItems.Should().ContainSingle();
        exItems[0].GetProperty("traceId").GetString().Should().Be(exTraceId);

        // 导出 op 与 diff CSV 均包含 TraceId 列与过滤后的 traceId
        var exportOp = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/op/export?traceId={writeTraceId}", adminToken));
        exportOp.StatusCode.Should().Be(HttpStatusCode.OK);
        var opCsv = await exportOp.Content.ReadAsStringAsync();
        opCsv.Should().Contain("TraceId");
        opCsv.Should().Contain(writeTraceId);

        var exportDiff = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/diff/export?traceId={writeTraceId}", adminToken));
        exportDiff.StatusCode.Should().Be(HttpStatusCode.OK);
        var diffCsv = await exportDiff.Content.ReadAsStringAsync();
        diffCsv.Should().Contain("TraceId");
        diffCsv.Should().Contain(writeTraceId);
    }

    [Fact]
    public async Task Outbox_ShouldRollbackWithBusinessTransaction_AndPersistOnCommit()
    {
        using var app = new OutboxTestAppFactory();

        long defaultTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
        }

        // 1. 事务抛异常回滚 -> sys_outbox 无残留
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxService>();

            using var _ = currentTenant.Change(defaultTenantId);
            using var __ = TraceContext.BeginScope("99990000111122223333444455556666");

            var tranRes = await db.Ado.UseTranAsync(async () =>
            {
                await db.Insertable(new Server.Features.System.Posts.Entities.SysPost
                {
                    Name = "回滚测试岗位",
                    Code = "OUTBOX_ROLLBACK",
                    Sort = 1,
                    Status = 1
                }).ExecuteCommandAsync();

                await outbox.EnqueueAsync("probe.event", new { code = "rb" }, "RB_1");
                throw new InvalidOperationException("Simulated business failure");
            });
            tranRes.IsSuccess.Should().BeFalse();
        }

        using (var verifyScope = app.Factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<SysOutbox>().AnyAsync(x => x.BizKey == "RB_1")).Should().BeFalse();
                (await db.Queryable<Server.Features.System.Posts.Entities.SysPost>().AnyAsync(x => x.Code == "OUTBOX_ROLLBACK")).Should().BeFalse();
            }
        }

        // 2. 正常提交 -> sys_outbox 同步落库并记录 TenantId 与 TraceId
        const string commitTraceId = "12340000abcd0000ef12000034560000";
        long enqueuedId = 0;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxService>();

            using var _ = currentTenant.Change(defaultTenantId);
            using var __ = TraceContext.BeginScope(commitTraceId);

            var tranRes = await db.Ado.UseTranAsync(async () =>
            {
                await db.Insertable(new Server.Features.System.Posts.Entities.SysPost
                {
                    Name = "提交测试岗位",
                    Code = "OUTBOX_COMMIT",
                    Sort = 1,
                    Status = 1
                }).ExecuteCommandAsync();

                enqueuedId = await outbox.EnqueueAsync("probe.event", new { code = "ok" }, "COMMIT_1");
            });
            tranRes.IsSuccess.Should().BeTrue();
        }

        using (var verifyScope = app.Factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var row = await db.Queryable<SysOutbox>().FirstAsync(x => x.Id == enqueuedId);
                row.Should().NotBeNull();
                row!.TenantId.Should().Be(defaultTenantId);
                row.TraceId.Should().Be(commitTraceId);
                row.Status.Should().Be(OutboxStatus.Pending);
                row.BizKey.Should().Be("COMMIT_1");
            }
        }
    }

    [Fact]
    public async Task Outbox_DispatcherShouldRestoreTenantAndTraceContext_AndBeIdempotent()
    {
        using var app = new OutboxTestAppFactory();

        long demoTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            demoTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "demo")).Id;
        }

        const string originTraceId = "7777888899990000aaaabbbbccccdddd";
        long msgId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxService>();

            using var _ = currentTenant.Change(demoTenantId);
            using var __ = TraceContext.BeginScope(originTraceId);
            msgId = await outbox.EnqueueAsync("probe.event", new { createPostCode = "OB_TRACE_POST" }, "TRACE_PROP");
        }

        // 外部 TraceContext 为空时通过 OutboxDispatchJob 运行分发器
        TraceContext.CurrentTraceId.Should().BeNull();
        var dispatchJob = app.Factory.Services.GetRequiredService<OutboxDispatchJob>();
        await dispatchJob.ExecuteOnceAsync(CancellationToken.None);

        app.OutboxState.ExecutionCount.Should().Be(1);
        app.OutboxState.Captured.Should().ContainSingle();
        app.OutboxState.Captured[0].TenantId.Should().Be(demoTenantId);
        app.OutboxState.Captured[0].TraceId.Should().Be(originTraceId);

        await app.DrainLogsAsync();

        // 验证数据库状态与 handler 产生的 DiffLog 均沿用同一 TraceId 与 TenantId
        using (var verifyScope = app.Factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var row = await db.Queryable<SysOutbox>().FirstAsync(x => x.Id == msgId);
                row.Status.Should().Be(OutboxStatus.Processed);
                row.ProcessedAt.Should().NotBeNull();

                var diff = await db.Queryable<SysDiffLog>()
                    .FirstAsync(x => x.TableName == "sys_post" && x.TraceId == originTraceId);
                diff.Should().NotBeNull();
                diff!.TenantId.Should().Be(demoTenantId);
            }
        }

        // 消费幂等：再次投递已 Processed 的消息应被跳过，handler 不重复执行
        using (var idempotentScope = app.Factory.Services.CreateScope())
        {
            var dispatcher = idempotentScope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
            (await dispatcher.DispatchMessageAsync(msgId)).Should().BeFalse();
            (await dispatcher.DispatchPendingAsync()).Should().Be(0);
        }

        app.OutboxState.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task Outbox_ShouldBackoffExponentially_MarkFailedOn5thAttempt_AndAllowManualRetryApi()
    {
        using var app = new OutboxTestAppFactory();
        var client = app.CreateClient();
        app.OutboxState.ShouldFail = true;

        long defaultTenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            defaultTenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
        }

        long msgId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxService>();

            using var _ = currentTenant.Change(defaultTenantId);
            using var __ = TraceContext.BeginScope("55556666777788889999aaaabbbbcccc");
            msgId = await outbox.EnqueueAsync("probe.event", new { code = "retry-flow" }, "RETRY_FLOW");
        }

        // 连续 4 次失败并验证指数退避推进 NextRetryAt
        DateTime? previousNextRetry = null;
        TimeSpan previousGap = TimeSpan.Zero;
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using (var dispatchScope = app.Factory.Services.CreateScope())
            {
                var dispatcher = dispatchScope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
                await dispatcher.DispatchPendingAsync();
            }

            // 未到 NextRetryAt 前立即再次调度应跳过
            using (var earlyScope = app.Factory.Services.CreateScope())
            {
                var dispatcher = earlyScope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
                (await dispatcher.DispatchPendingAsync()).Should().Be(0);
            }

            using var checkScope = app.Factory.Services.CreateScope();
            var db = checkScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var row = await db.Queryable<SysOutbox>().FirstAsync(x => x.Id == msgId);
                row.Attempts.Should().Be(attempt);
                row.Status.Should().Be(OutboxStatus.Pending);
                row.NextRetryAt.Should().NotBeNull();
                var now = app.Clock.GetUtcNow().UtcDateTime;
                var gap = row.NextRetryAt!.Value - now;
                gap.Should().BeGreaterThan(TimeSpan.Zero);
                if (previousNextRetry.HasValue)
                {
                    gap.Should().BeGreaterThan(previousGap);
                }
                previousGap = gap;
                previousNextRetry = row.NextRetryAt;
            }

            app.Clock.Advance(previousGap + TimeSpan.FromSeconds(1));
        }

        // 第 5 次失败 -> 标 Failed 并记录 Error
        using (var fifthScope = app.Factory.Services.CreateScope())
        {
            var dispatcher = fifthScope.ServiceProvider.GetRequiredService<OutboxDispatcherService>();
            await dispatcher.DispatchPendingAsync();
        }

        using (var checkScope = app.Factory.Services.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var row = await db.Queryable<SysOutbox>().FirstAsync(x => x.Id == msgId);
                row.Attempts.Should().Be(5);
                row.Status.Should().Be(OutboxStatus.Failed);
                row.Error.Should().Contain("Simulated outbox handler failure");
            }
        }

        // 通过 API 查询 Failed 列表与详情、权限控制
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/outbox?status=Failed", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var listJson = await listRes.Content.ReadFromJsonAsync<JsonElement>();
        var items = listJson.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        items.Should().ContainSingle(x => x.GetProperty("id").GetString() == msgId.ToString());

        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/outbox/{msgId}", adminToken));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await detailRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("status").GetString().Should().Be(OutboxStatus.Failed);

        // 缺少权限的普通用户查询返回 403，重试返回 403
        var viewOnlyToken = await CreateNormalUserAndLoginAsync(app, client, []);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/outbox", viewOnlyToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var forbiddenRetry = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/outbox/{msgId}/retry", viewOnlyToken));
        forbiddenRetry.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 修复故障并通过 POST /api/v1/outbox/{id}/retry 手动重推
        app.OutboxState.ShouldFail = false;
        var retryRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/outbox/{msgId}/retry", adminToken));
        retryRes.StatusCode.Should().Be(HttpStatusCode.OK, await retryRes.Content.ReadAsStringAsync());
        var retryJson = await retryRes.Content.ReadFromJsonAsync<JsonElement>();
        retryJson.GetProperty("data").GetProperty("status").GetString().Should().Be(OutboxStatus.Processed);
        retryJson.GetProperty("data").GetProperty("processedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TenantPeriodicJobService_ShouldRunActiveTenants_SkipDisabledOrExpired_AndIsolateErrors()
    {
        using var app = new OutboxTestAppFactory();

        long activeAId;
        long activeBId;
        long disabledId;
        long expiredId;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var now = app.Clock.GetUtcNow().UtcDateTime;
                activeAId = SnowFlakeSingle.Instance.NextId();
                activeBId = SnowFlakeSingle.Instance.NextId();
                disabledId = SnowFlakeSingle.Instance.NextId();
                expiredId = SnowFlakeSingle.Instance.NextId();

                await db.Insertable(new List<SysTenant>
                {
                    new() { Id = activeAId, Code = "job_active_a", Name = "活跃租户A", Status = 1, ExpireAt = null, CreatedAt = now, UpdatedAt = now },
                    new() { Id = activeBId, Code = "job_active_b", Name = "活跃租户B", Status = 1, ExpireAt = now.AddDays(5), CreatedAt = now, UpdatedAt = now },
                    new() { Id = disabledId, Code = "job_disabled", Name = "禁用租户", Status = 0, ExpireAt = null, CreatedAt = now, UpdatedAt = now },
                    new() { Id = expiredId, Code = "job_expired", Name = "过期租户", Status = 1, ExpireAt = now.AddMinutes(-5), CreatedAt = now, UpdatedAt = now }
                }).ExecuteCommandAsync();
            }
        }

        var executedTenants = new List<(long TenantId, long? ScopeTenantId)>();
        var testLogger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .WriteTo.Sink(app.SerilogSink)
            .CreateLogger();

        var job = new ProbeTenantJob(
            app.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PeriodicJobOptions { Enabled = true }),
            app.Factory.Services.GetRequiredService<IHostEnvironment>(),
            testLogger,
            (sp, tenant, _) =>
            {
                var ctTenant = sp.GetRequiredService<ICurrentTenant>();
                executedTenants.Add((tenant.Id, ctTenant.TenantId));
                if (tenant.Id == activeAId)
                    throw new InvalidOperationException("Tenant A simulated job crash");
                return Task.CompletedTask;
            });

        await job.ExecuteOnceAsync(CancellationToken.None);

        executedTenants.Should().Contain(x => x.TenantId == activeAId && x.ScopeTenantId == activeAId);
        executedTenants.Should().Contain(x => x.TenantId == activeBId && x.ScopeTenantId == activeBId);
        executedTenants.Should().NotContain(x => x.TenantId == disabledId);
        executedTenants.Should().NotContain(x => x.TenantId == expiredId);

        app.SerilogSink.Events.Should().Contain(e =>
            e.Level == LogEventLevel.Error
            && e.RenderMessage(null).Contains("job_active_a"));
        app.SerilogSink.Events.Should().Contain(e =>
            e.Level == LogEventLevel.Information);
    }

    private static async Task<string> CreateNormalUserAndLoginAsync(
        OutboxTestAppFactory app,
        HttpClient client,
        IReadOnlyCollection<string> permissionCodes)
    {
        var account = $"ob_user_{Guid.NewGuid():N}"[..16];
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = $"测试角色_{account}",
                    Code = $"role_{account}",
                    Status = 1
                };
                await db.Insertable(role).ExecuteCommandAsync();

                if (permissionCodes.Count > 0)
                {
                    var menus = await db.Queryable<SysMenu>()
                        .Where(m => permissionCodes.Contains(m.PermissionCode!) && !m.IsDeleted)
                        .ToListAsync();

                    foreach (var menu in menus)
                    {
                        await db.Insertable(new SysRoleMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = defaultTenant.Id,
                            RoleId = role.Id,
                            MenuId = menu.Id
                        }).ExecuteCommandAsync();
                    }
                }

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = account,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Staff@123"),
                    Name = account,
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = user.Id,
                    RoleId = role.Id
                }).ExecuteCommandAsync();
            }
        }

        return await LoginAndGetTokenAsync(client, "default", account, "Staff@123");
    }
}
