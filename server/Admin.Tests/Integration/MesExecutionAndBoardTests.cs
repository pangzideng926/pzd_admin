using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Execution;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S5 现场执行与看板（B5-01 派工排程、B5-02 报工与反向冲回、B5-03 PDA 工位作业、B5-04 生产看板与异常任务）集成测试。
/// </summary>
public sealed class MesExecutionAndBoardTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class RecordingMesReportHook : IMesReportHook
    {
        public List<MesReportHookContext> CompletedCalls { get; } = [];
        public List<MesReportHookContext> ReversedCalls { get; } = [];

        public Task OnReportCompletedAsync(MesReportHookContext context, CancellationToken ct = default)
        {
            CompletedCalls.Add(context);
            return Task.CompletedTask;
        }

        public Task OnReportReversedAsync(MesReportHookContext context, CancellationToken ct = default)
        {
            ReversedCalls.Add(context);
            return Task.CompletedTask;
        }
    }

    private sealed class MesExecutionTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public RecordingMesReportHook HookRecorder { get; } = new();
        public WebApplicationFactory<Program> Factory { get; }

        public MesExecutionTestAppFactory()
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
                    services.AddMesWorkOrderServices();
                    services.AddMesExecutionServices();
                    services.AddSingleton<IMesReportHook>(HookRecorder);
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            MesExecutionSchemaMigrator.InitializeTables(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesExecutionSeeder.SeedAsync(db);
        }

        public Task DisposeAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task SetTenantMesEnabledAsync(bool enabled)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == enabled)
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .ExecuteCommandAsync();
            }
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private sealed record ExecutionFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long UomId,
        long WorkCenterId,
        long WorkCenter2Id,
        long FgMaterialId,
        long Op1Id,
        long Op2Id,
        long DefectId,
        long WorkOrderId,
        string WoNo,
        long Op10Id,
        long Op20Id,
        string BarcodeCode);

    private static HttpRequestMessage Authorized(
        HttpMethod method,
        string url,
        string token,
        object? body = null,
        string? idempotencyKey = null)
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

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = "web"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString()!;
    }

    private static long ReadLong(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Number => element.GetInt64(),
            JsonValueKind.String => long.Parse(element.GetString()!, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind}")
        };

    private static async Task<ExecutionFixture> SeedExecutionFixtureAsync(
        MesExecutionTestAppFactory app,
        HttpClient client,
        string token,
        decimal planQty = 10m,
        decimal wcDailyCapacityHours = 8m)
    {
        long tenantId, orgId, adminUserId, uomId, wc1Id, wc2Id, fgId, op1Id, op2Id, defectId;
        string barcodeCode = $"BC-{Guid.NewGuid():N}"[..14];

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;
                adminUserId = admin.Id;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"PCS-{Guid.NewGuid():N}"[..12],
                    Name = "台",
                    Precision = 4,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var wc1 = new MesWorkCenter
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WC1-{Guid.NewGuid():N}"[..10],
                    Name = "一号装配线",
                    CenterType = WorkCenterTypes.Line,
                    DailyCapacityHours = wcDailyCapacityHours,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wc2 = new MesWorkCenter
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WC2-{Guid.NewGuid():N}"[..10],
                    Name = "二号包装线",
                    CenterType = WorkCenterTypes.Line,
                    DailyCapacityHours = 12m,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { wc1, wc2 }).ExecuteCommandAsync();
                wc1Id = wc1.Id;
                wc2Id = wc2.Id;

                var fg = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"FG-{Guid.NewGuid():N}"[..12],
                    Name = "智能控制器",
                    Source = MaterialSources.SelfMade,
                    StockUomId = uomId,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(fg).ExecuteCommandAsync();
                fgId = fg.Id;

                var op1 = new MdOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"OP1-{Guid.NewGuid():N}"[..10],
                    Name = "贴片",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var op2 = new MdOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"OP2-{Guid.NewGuid():N}"[..10],
                    Name = "总装",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { op1, op2 }).ExecuteCommandAsync();
                op1Id = op1.Id;
                op2Id = op2.Id;

                var defect = new QmDefect
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"DEF-{Guid.NewGuid():N}"[..10],
                    Name = "虚焊",
                    Level = DefectLevels.Major,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(defect).ExecuteCommandAsync();
                defectId = defect.Id;

                var barcode = new BcBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = barcodeCode,
                    Kind = BarcodeKinds.Unit,
                    MaterialId = fgId,
                    Qty = 1m,
                    UomId = uomId,
                    FlowStatus = BarcodeFlowStatuses.Created,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = BarcodeQualityStatuses.Uninspected,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(barcode).ExecuteCommandAsync();
            }
        }

        // S5 现场执行与看板测试专注验证派工/报工/冲回/WIP，不走 S6 IPQC 检验判定，故关闭 IPQC 门禁
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateIpqcEnabled}/values", token, new
        {
            scopeType = "Global",
            scopeId = 0L,
            value = "false"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建并审核工艺路线（Op10: setup 60min, run 60min/件; Op20: predecessor 10, setup 30min, run 30min/件）
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-{Guid.NewGuid():N}"[..12],
            name = "标准生产工艺",
            material_id = fgId.ToString(),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(), work_center_id = wc1Id.ToString(), qc_checkpoint_type = "first", successor_step_seq = 20, is_report = true, is_inspect = true, setup_minutes = 60m, run_minutes = 60m },
                new { seq = 20, operation_id = op2Id.ToString(), work_center_id = wc1Id.ToString(), qc_checkpoint_type = "final", predecessor_step_seq = 10, is_report = true, is_inspect = true, setup_minutes = 30m, run_minutes = 30m }
            }
        }));
        var routingRaw = await routingRes.Content.ReadAsStringAsync();
        routingRes.StatusCode.Should().Be(HttpStatusCode.OK, routingRaw);
        var routingId = ReadLong(JsonSerializer.Deserialize<JsonElement>(routingRaw, JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建并立即下达工单
        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fgId,
            planQty,
            routingId,
            workCenterId = wc1Id,
            priority = 30,
            releaseImmediately = true
        }));
        var woRaw = await woRes.Content.ReadAsStringAsync();
        woRes.StatusCode.Should().Be(HttpStatusCode.OK, woRaw);
        var woData = JsonSerializer.Deserialize<JsonElement>(woRaw, JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;
        var opsArr = woData.GetProperty("operations");
        var op10Id = ReadLong(opsArr[0].GetProperty("id"));
        var op20Id = ReadLong(opsArr[1].GetProperty("id"));

        // 关联条码到工单
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode { SourcePage = "mes_work_order", SourceId = woId })
                    .Where(b => b.TenantId == tenantId && b.Code == barcodeCode)
                    .ExecuteCommandAsync();
            }
        }

        return new ExecutionFixture(
            tenantId, orgId, adminUserId, uomId,
            wc1Id, wc2Id, fgId, op1Id, op2Id, defectId,
            woId, woNo, op10Id, op20Id, barcodeCode);
    }

    [Fact]
    public async Task MesExecutionSchemaMigrator_And_Seeder_ShouldBeIdempotent()
    {
        var cs = $"Data Source=mes_exec_schema_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();

        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        Admin.Server.Persistence.DatabaseInitializer.Initialize(db);
        await Admin.Server.Persistence.DatabaseSeeder.SeedAsync(db);

        MesExecutionSchemaMigrator.InitializeTables(db);
        MesExecutionSchemaMigrator.InitializeTables(db);
        await MesExecutionSeeder.SeedAsync(db);
        await MesExecutionSeeder.SeedAsync(db);

        db.DbMaintenance.IsAnyTable("mes_dispatch", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("mes_report", false).Should().BeTrue();

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) indexNames.Add(reader.GetString(0));
            }
        }
        indexNames.Should().Contain([
            "uq_mes_dispatch_tenant_no",
            "ix_mes_dispatch_wc_date",
            "uq_mes_report_tenant_no",
            "uq_mes_report_idempotency"
        ]);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var menuCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null &&
                            (m.PermissionCode.StartsWith("mes:dispatch:")
                             || m.PermissionCode.StartsWith("mes:report:")
                             || m.PermissionCode == MesExecutionPermissions.BoardSelect))
                .Select(m => m.PermissionCode!)
                .ToListAsync();

            menuCodes.Should().Contain([
                MesExecutionPermissions.DispatchSelect,
                MesExecutionPermissions.DispatchCreate,
                MesExecutionPermissions.DispatchUpdate,
                MesExecutionPermissions.DispatchDelete,
                MesExecutionPermissions.ReportSelect,
                MesExecutionPermissions.ReportCreate,
                MesExecutionPermissions.ReportReverse,
                MesExecutionPermissions.BoardSelect
            ]);
            menuCodes.Should().OnlyHaveUniqueItems();

            var tenantCount = await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).CountAsync();
            var dispatchRuleCount = await db.Queryable<SysSerialRule>()
                .Where(r => r.Code == MesExecutionNumberRules.Dispatch && !r.IsDeleted).CountAsync();
            var reportRuleCount = await db.Queryable<SysSerialRule>()
                .Where(r => r.Code == MesExecutionNumberRules.Report && !r.IsDeleted).CountAsync();

            dispatchRuleCount.Should().Be(tenantCount);
            reportRuleCount.Should().Be(tenantCount);
        }
    }

    [Fact]
    public async Task MesFeatureGuard_WhenDisabled_ShouldReturn403ForAllExecutionAndPdaEndpoints()
    {
        using var app = new MesExecutionTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(false);
        var token = await LoginAsync(client);

        var endpoints = new (HttpMethod Method, string Url, object? Body, string? IdempKey)[]
        {
            (HttpMethod.Get, "/api/v1/mes/dispatch", null, null),
            (HttpMethod.Get, "/api/v1/mes/dispatch/pending", null, null),
            (HttpMethod.Post, "/api/v1/mes/dispatch/batch", new { items = new[] { new { woOperationId = 1 } } }, null),
            (HttpMethod.Get, "/api/v1/mes/reports", null, null),
            (HttpMethod.Post, "/api/v1/mes/reports/start", new { workOrderId = 1, stepSeq = 10 }, null),
            (HttpMethod.Post, "/api/v1/mes/reports/complete", new { workOrderId = 1, stepSeq = 10, goodQty = 1 }, null),
            (HttpMethod.Post, "/api/v1/mes/reports/1/reverse", new { reason = "test" }, null),
            (HttpMethod.Get, "/api/v1/mes/board/overview", null, null),
            (HttpMethod.Post, "/api/v1/mes/board/exceptions", new { title = "test" }, null),
            (HttpMethod.Get, "/api/v1/pda/mes/work-orders/scan?code=WO-1", null, null),
            (HttpMethod.Get, "/api/v1/pda/mes/defects", null, null),
            (HttpMethod.Post, "/api/v1/pda/mes/start", new { workOrderId = 1, stepSeq = 10 }, "k-403-1"),
            (HttpMethod.Post, "/api/v1/pda/mes/complete", new { workOrderId = 1, stepSeq = 10, goodQty = 1 }, "k-403-2"),
            (HttpMethod.Post, "/api/v1/pda/mes/exception", new { title = "ex" }, "k-403-3")
        };

        foreach (var (method, url, body, key) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body, key));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"Expected 403 for {method} {url}");
        }
    }

    [Fact]
    public async Task BatchDispatch_ShouldDetectOverCapacityWarning_AndSupportReassignAndCancel()
    {
        using var app = new MesExecutionTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        // PlanQty=10 -> Op10 预计工时 = 10*60/60 + 60/60 = 11h；Op20 = 10*30/60 + 30/60 = 5.5h；合计 16.5h > 日产能 8h
        var fix = await SeedExecutionFixtureAsync(app, client, token, planQty: 10m, wcDailyCapacityHours: 8m);

        var pendingRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/mes/dispatch/pending?workCenterId={fix.WorkCenterId}",
            token));
        var pendingRaw = await pendingRes.Content.ReadAsStringAsync();
        pendingRes.StatusCode.Should().Be(HttpStatusCode.OK, pendingRaw);
        var pendingItems = JsonSerializer.Deserialize<JsonElement>(pendingRaw, JsonOptions).GetProperty("data").GetProperty("items");
        pendingItems.GetArrayLength().Should().Be(2);

        var scheduledDate = "2026-12-05";
        var batchRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/dispatch/batch", token, new
        {
            defaultWorkCenterId = fix.WorkCenterId,
            defaultAssigneeUserId = fix.AdminUserId,
            defaultScheduledDate = scheduledDate,
            items = new[]
            {
                new { woOperationId = fix.Op10Id, planQty = 10m, priority = 10 },
                new { woOperationId = fix.Op20Id, planQty = 10m, priority = 20 }
            }
        }));
        var batchRaw = await batchRes.Content.ReadAsStringAsync();
        batchRes.StatusCode.Should().Be(HttpStatusCode.OK, batchRaw);

        var batchData = JsonSerializer.Deserialize<JsonElement>(batchRaw, JsonOptions).GetProperty("data");
        batchData.GetProperty("hasCapacityWarning").GetBoolean().Should().BeTrue();
        var warnings = batchData.GetProperty("capacityWarnings");
        warnings.GetArrayLength().Should().Be(1);
        warnings[0].GetProperty("totalScheduledHours").GetDecimal().Should().Be(16.5m);
        warnings[0].GetProperty("exceededHours").GetDecimal().Should().Be(8.5m);

        var dispatches = batchData.GetProperty("dispatches");
        dispatches.GetArrayLength().Should().Be(2);
        var d1Id = ReadLong(dispatches[0].GetProperty("id"));
        var d2Id = ReadLong(dispatches[1].GetProperty("id"));
        dispatches[0].GetProperty("overCapacityWarning").GetBoolean().Should().BeTrue();
        dispatches[0].GetProperty("estimatedHours").GetDecimal().Should().Be(11m);

        // 改派 d2 到二号工作中心（日产能 12h，5.5h < 12h -> 不再超产能）并调整优先级
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/mes/dispatch/{d2Id}", token, new
        {
            workCenterId = fix.WorkCenter2Id,
            priority = 5
        }));
        var updateRaw = await updateRes.Content.ReadAsStringAsync();
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, updateRaw);
        var updated = JsonSerializer.Deserialize<JsonElement>(updateRaw, JsonOptions).GetProperty("data");
        ReadLong(updated.GetProperty("workCenterId")).Should().Be(fix.WorkCenter2Id);
        updated.GetProperty("priority").GetInt32().Should().Be(5);
        updated.GetProperty("overCapacityWarning").GetBoolean().Should().BeFalse();

        // 取消派工 d1，应恢复工序状态为 Pending
        var cancelRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/dispatch/{d1Id}/cancel", token, new
        {
            reason = "调整排期"
        }));
        cancelRes.StatusCode.Should().Be(HttpStatusCode.OK, await cancelRes.Content.ReadAsStringAsync());

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var op10 = await db.Queryable<MesWorkOrderOperation>().Where(o => o.Id == fix.Op10Id).FirstAsync();
            op10.Status.Should().Be(MesWorkOrderOperationStatuses.Pending);
        }
    }

    [Fact]
    public async Task ReportFlow_StartCompleteAndReverse_ShouldReconcileWithWorkOrderAndInvokeHooks()
    {
        using var app = new MesExecutionTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fix = await SeedExecutionFixtureAsync(app, client, token, planQty: 10m);

        // 1. 前道工序无良品时直接开工后道工序 Op20 -> 422 拦截
        var badStartRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op20Id
        }));
        badStartRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 2. 开工 Op10
        var start10Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            startQty = 10m
        }));
        var start10Raw = await start10Res.Content.ReadAsStringAsync();
        start10Res.StatusCode.Should().Be(HttpStatusCode.OK, start10Raw);

        // 3. 完工报工 Op10: Good=8, Ng=1, Scrap=1, WorkMinutes=45
        var comp10Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            goodQty = 8m,
            ngQty = 1m,
            scrapQty = 1m,
            workMinutes = 45m,
            defectReason = "虚焊",
            barcodeCode = fix.BarcodeCode
        }));
        var comp10Raw = await comp10Res.Content.ReadAsStringAsync();
        comp10Res.StatusCode.Should().Be(HttpStatusCode.OK, comp10Raw);
        var comp10Data = JsonSerializer.Deserialize<JsonElement>(comp10Raw, JsonOptions).GetProperty("data");
        var report10Id = ReadLong(comp10Data.GetProperty("id"));

        app.HookRecorder.CompletedCalls.Should().ContainSingle(h => h.ReportId == report10Id && h.GoodQty == 8m && !h.IsFinalOperation);

        // 4. 超报校验：Op10 已报 8+1+1=10，再报 1 应返回 422
        var overRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            goodQty = 1m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 5m
        }));
        overRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. Op20 开工并部分报工 Good=6（不超过 Op10 良品 8）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op20Id,
            startQty = 8m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var comp20Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op20Id,
            goodQty = 6m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 30m
        }));
        comp20Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var report20Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await comp20Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        app.HookRecorder.CompletedCalls.Should().Contain(h => h.ReportId == report20Id && h.GoodQty == 6m && h.IsFinalOperation);

        // 核对工单汇总数量（末序 Good=6，总 Ng=1，总 Scrap=1）
        var woDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{fix.WorkOrderId}", token));
        var woDetail = JsonSerializer.Deserialize<JsonElement>(await woDetailRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        woDetail.GetProperty("completedQty").GetDecimal().Should().Be(6m);
        woDetail.GetProperty("goodQty").GetDecimal().Should().Be(6m);
        woDetail.GetProperty("ngQty").GetDecimal().Should().Be(1m);
        woDetail.GetProperty("scrapQty").GetDecimal().Should().Be(1m);

        // 6. 撤销 Op20 报工 -> 原记录保留不覆盖，新写一条 ActionType="reverse" 负数记录，工单数量回退
        var rev20Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{report20Id}/reverse", token, new
        {
            reason = "错报数量"
        }));
        var rev20Raw = await rev20Res.Content.ReadAsStringAsync();
        rev20Res.StatusCode.Should().Be(HttpStatusCode.OK, rev20Raw);
        var rev20Data = JsonSerializer.Deserialize<JsonElement>(rev20Raw, JsonOptions).GetProperty("data");
        rev20Data.GetProperty("actionType").GetString().Should().Be("reverse");
        rev20Data.GetProperty("goodQty").GetDecimal().Should().Be(-6m);
        rev20Data.GetProperty("workMinutes").GetDecimal().Should().Be(-30m);
        ReadLong(rev20Data.GetProperty("reversalOfId")).Should().Be(report20Id);

        app.HookRecorder.ReversedCalls.Should().ContainSingle(h => h.ReversalOfId == report20Id && h.GoodQty == -6m);

        // 7. 重复撤销同一报工必须返回 422
        var dupRevRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{report20Id}/reverse", token, new
        {
            reason = "再次撤销"
        }));
        dupRevRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 验证数据库原记录未覆盖/清零且工单与工序数量守恒归零
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var original20 = await db.Queryable<MesReport>().Where(r => r.Id == report20Id).FirstAsync();
            original20.IsReversed.Should().BeTrue();
            original20.GoodQty.Should().Be(6m);
            original20.WorkMinutes.Should().Be(30m);

            var op20 = await db.Queryable<MesWorkOrderOperation>().Where(o => o.Id == fix.Op20Id).FirstAsync();
            op20.GoodQty.Should().Be(0m);
            op20.Status.Should().Be(MesWorkOrderOperationStatuses.InProgress);

            var wo = await db.Queryable<MesWorkOrder>().Where(w => w.Id == fix.WorkOrderId).FirstAsync();
            wo.CompletedQty.Should().Be(0m);
            wo.GoodQty.Should().Be(0m);
            wo.NgQty.Should().Be(1m);
            wo.ScrapQty.Should().Be(1m);
        }
    }

    [Fact]
    public async Task PdaWorkstation_And_ProductionBoard_ShouldSupportScanIdempotentReportReconciliationAndExceptions()
    {
        using var app = new MesExecutionTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fix = await SeedExecutionFixtureAsync(app, client, token, planQty: 10m, wcDailyCapacityHours: 8m);

        // 派工 Op10 (11h > 8h 触发超产能)
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/dispatch/batch", token, new
        {
            defaultWorkCenterId = fix.WorkCenterId,
            items = new[] { new { woOperationId = fix.Op10Id, planQty = 10m } }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 1. PDA 扫码定位（工单号、条码号）与不良原因列表
        var scanWoRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/mes/work-orders/scan?code={fix.WoNo}", token));
        var scanWoRaw = await scanWoRes.Content.ReadAsStringAsync();
        scanWoRes.StatusCode.Should().Be(HttpStatusCode.OK, scanWoRaw);
        var scanData = JsonSerializer.Deserialize<JsonElement>(scanWoRaw, JsonOptions).GetProperty("data");
        ReadLong(scanData.GetProperty("selectedOperationId")).Should().Be(fix.Op10Id);

        var scanBcRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/mes/work-orders/scan?code={fix.BarcodeCode}", token));
        scanBcRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanBcData = JsonSerializer.Deserialize<JsonElement>(await scanBcRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanBcData.GetProperty("matchedBy").GetString().Should().Be("barcode");

        var defectsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/mes/defects", token));
        defectsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var defectsArr = JsonSerializer.Deserialize<JsonElement>(await defectsRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        defectsArr.GetArrayLength().Should().BeGreaterThanOrEqualTo(1);

        // 2. PDA 未携带 Idempotency-Key 必须返回 400
        var noKeyRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id
        }));
        noKeyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. PDA 开工 & 完工报工（含幂等重放验证）
        var pdaStartRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            startQty = 10m
        }, idempotencyKey: "pda-start-1"));
        pdaStartRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var pdaCompleteBody = new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            goodQty = 7m,
            ngQty = 1m,
            scrapQty = 0m,
            workMinutes = 40m,
            defectReason = "虚焊",
            barcodeCode = fix.BarcodeCode
        };

        var pdaComp1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/complete", token, pdaCompleteBody, "pda-comp-1"));
        var pdaComp1Raw = await pdaComp1.Content.ReadAsStringAsync();
        pdaComp1.StatusCode.Should().Be(HttpStatusCode.OK, pdaComp1Raw);
        var comp1Data = JsonSerializer.Deserialize<JsonElement>(pdaComp1Raw, JsonOptions).GetProperty("data");
        comp1Data.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var firstReportId = ReadLong(comp1Data.GetProperty("data").GetProperty("id"));

        // 同一 Idempotency-Key 重放：返回 Duplicated = true 且不重复累加数量
        var pdaCompReplay = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/complete", token, pdaCompleteBody, "pda-comp-1"));
        pdaCompReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        pdaCompReplay.Headers.Contains("X-Idempotent-Replayed").Should().BeTrue();
        var replayData = JsonSerializer.Deserialize<JsonElement>(await pdaCompReplay.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        replayData.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        ReadLong(replayData.GetProperty("data").GetProperty("id")).Should().Be(firstReportId);

        // Op20 开工并报工 Good=3（此时 Op10 WIP = 10 - (7+1) = 2；Op20 WIP = 7 - 3 = 4）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/start", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op20Id,
            startQty = 7m
        }, "pda-start-2"))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/complete", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op20Id,
            goodQty = 3m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 20m
        }, "pda-comp-2"))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. PDA 异常提报与看板异常提报 -> 写入 SysTask
        var pdaExRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/exception", token, new
        {
            workOrderId = fix.WorkOrderId,
            woOperationId = fix.Op10Id,
            exceptionType = "equipment",
            title = "贴片机吸嘴告警",
            content = "抛料率偏高"
        }, "pda-ex-1"));
        pdaExRes.StatusCode.Should().Be(HttpStatusCode.OK, await pdaExRes.Content.ReadAsStringAsync());

        var boardExRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/board/exceptions", token, new
        {
            workOrderId = fix.WorkOrderId,
            exceptionType = "material",
            title = "主控芯片余料不足"
        }));
        boardExRes.StatusCode.Should().Be(HttpStatusCode.OK, await boardExRes.Content.ReadAsStringAsync());

        // 5. 生产看板对账验证
        var boardRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/board/overview", token));
        var boardRaw = await boardRes.Content.ReadAsStringAsync();
        boardRes.StatusCode.Should().Be(HttpStatusCode.OK, boardRaw);
        var board = JsonSerializer.Deserialize<JsonElement>(boardRaw, JsonOptions).GetProperty("data");

        var summary = board.GetProperty("summary");
        summary.GetProperty("totalPlanQty").GetDecimal().Should().Be(10m);
        summary.GetProperty("totalCompletedQty").GetDecimal().Should().Be(3m);
        summary.GetProperty("totalGoodQty").GetDecimal().Should().Be(3m);
        summary.GetProperty("totalNgQty").GetDecimal().Should().Be(1m);
        summary.GetProperty("overallAchievementRate").GetDecimal().Should().Be(30m);
        summary.GetProperty("totalWipQty").GetDecimal().Should().Be(6m); // Op10(10-8=2) + Op20(7-3=4) = 6
        summary.GetProperty("openExceptionCount").GetInt32().Should().BeGreaterThanOrEqualTo(2);

        var todayReports = board.GetProperty("todayReports");
        todayReports.GetProperty("startCount").GetInt32().Should().Be(2);
        todayReports.GetProperty("completeCount").GetInt32().Should().Be(2);
        todayReports.GetProperty("goodQty").GetDecimal().Should().Be(10m); // 7 + 3
        todayReports.GetProperty("ngQty").GetDecimal().Should().Be(1m);
        todayReports.GetProperty("workMinutes").GetDecimal().Should().Be(60m); // 40 + 20

        var woProgress = board.GetProperty("workOrders").EnumerateArray()
            .First(w => ReadLong(w.GetProperty("workOrderId")) == fix.WorkOrderId);
        woProgress.GetProperty("achievementRate").GetDecimal().Should().Be(30m);
        var boardOps = woProgress.GetProperty("operations");
        boardOps[0].GetProperty("wipQty").GetDecimal().Should().Be(2m);
        boardOps[1].GetProperty("wipQty").GetDecimal().Should().Be(4m);

        var wcLoad = board.GetProperty("workCenterLoads").EnumerateArray()
            .First(w => ReadLong(w.GetProperty("workCenterId")) == fix.WorkCenterId);
        wcLoad.GetProperty("dispatchedHours").GetDecimal().Should().Be(11m);
        wcLoad.GetProperty("isOverloaded").GetBoolean().Should().BeTrue();
        wcLoad.GetProperty("todayGoodQty").GetDecimal().Should().Be(10m);

        // 确认 SysTask 已落库
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tasks = await db.Queryable<SysTask>()
                .Where(t => t.TenantId == fix.TenantId && !t.IsDeleted && t.Type == "mes_exception")
                .ToListAsync();
            tasks.Should().Contain(t => t.Title.Contains("贴片机吸嘴告警"));
            tasks.Should().Contain(t => t.Title.Contains("主控芯片余料不足"));
        }
    }
}
