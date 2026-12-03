using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Execution;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S9 可选扩展集成测试：B9-01 设备台账与停机派工预警、B9-02 点检保养与任务中心闭环、
/// B9-03 安灯呼叫升级链与 PDA 一键呼叫、B9-04 简版设备 OEE 对账及 MES 租户开关 403 校验。
/// </summary>
public sealed class MesEquipmentAndonOeeTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MesEquipmentTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public MesEquipmentTestAppFactory()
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
                    services.AddMesEquipmentServices();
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
            MesEquipmentSchemaMigrator.InitializeTables(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesExecutionSeeder.SeedAsync(db);
            await MesEquipmentSeeder.SeedAsync(db);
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

    private sealed record EquipmentFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long Level2UserId,
        long Level3UserId,
        long WorkCenterId,
        long WorkOrderId,
        long Op10Id);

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

    private static async Task<EquipmentFixture> SeedFixtureAsync(MesEquipmentTestAppFactory app)
    {
        long tenantId, orgId, adminUserId, user2Id, user3Id, wcId, woId, op10Id;

        await using var scope = app.Factory.Services.CreateAsyncScope();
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

            var user2 = new SysUser
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Account = $"eng_{Guid.NewGuid():N}"[..12],
                Name = "设备主管",
                PasswordHash = admin.PasswordHash,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            var user3 = new SysUser
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Account = $"mgr_{Guid.NewGuid():N}"[..12],
                Name = "厂长",
                PasswordHash = admin.PasswordHash,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { user2, user3 }).ExecuteCommandAsync();
            user2Id = user2.Id;
            user3Id = user3.Id;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..10],
                Name = "件",
                Precision = 4,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var wc = new MesWorkCenter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WC-EQ-{Guid.NewGuid():N}"[..12],
                Name = "CNC加工中心线",
                CenterType = WorkCenterTypes.Line,
                DailyCapacityHours = 8m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wc).ExecuteCommandAsync();
            wcId = wc.Id;

            var fg = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"FG-{Guid.NewGuid():N}"[..10],
                Name = "精密壳体",
                Source = MaterialSources.SelfMade,
                StockUomId = uom.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(fg).ExecuteCommandAsync();

            var op = new MdOperation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"OP-CNC-{Guid.NewGuid():N}"[..12],
                Name = "精加工",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(op).ExecuteCommandAsync();

            var wo = new MesWorkOrder
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WoNo = $"WO-{Guid.NewGuid():N}"[..14],
                MaterialId = fg.Id,
                UomId = uom.Id,
                PlanQty = 100m,
                WorkCenterId = wcId,
                Status = MesWorkOrderStatuses.Released,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wo).ExecuteCommandAsync();
            woId = wo.Id;

            var woOp = new MesWorkOrderOperation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WorkOrderId = woId,
                StepSeq = 10,
                OperationId = op.Id,
                OperationCode = op.Code,
                OperationName = op.Name,
                WorkCenterId = wcId,
                NeedReport = true,
                SetupMinutes = 10m,
                RunMinutes = 2m,
                PlanQty = 100m,
                Status = MesWorkOrderOperationStatuses.Pending,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(woOp).ExecuteCommandAsync();
            op10Id = woOp.Id;
        }

        return new EquipmentFixture(tenantId, orgId, adminUserId, user2Id, user3Id, wcId, woId, op10Id);
    }

    [Fact]
    public async Task MesDisabled_ShouldReturn403ForAllEquipmentAndonAndOeeEndpoints()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(false);
        var token = await LoginAsync(client);

        var endpoints = new (HttpMethod Method, string Url, object? Body, string? Key)[]
        {
            (HttpMethod.Get, "/api/v1/mes/equipment", null, null),
            (HttpMethod.Post, "/api/v1/mes/equipment", new { equipmentCode = "EQ-403", equipmentName = "测试设备" }, null),
            (HttpMethod.Get, "/api/v1/mes/equipment/downtimes", null, null),
            (HttpMethod.Get, "/api/v1/mes/equipment/maintenance/plans", null, null),
            (HttpMethod.Post, "/api/v1/mes/equipment/maintenance/generate-due", new { }, null),
            (HttpMethod.Get, "/api/v1/mes/equipment/oee", null, null),
            (HttpMethod.Get, "/api/v1/mes/andon/calls", null, null),
            (HttpMethod.Get, "/api/v1/mes/andon/stats", null, null),
            (HttpMethod.Post, "/api/v1/mes/andon/scan-escalations", new { }, null),
            (HttpMethod.Get, "/api/v1/pda/mes/andon/options", null, null),
            (HttpMethod.Post, "/api/v1/pda/mes/andon/call", new { callType = "equipment", workCenterId = 1L }, "k-403")
        };

        foreach (var (method, url, body, key) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body, key));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"endpoint {method} {url} must return 403 when enable_mes=false");
        }
    }

    [Fact]
    public async Task Equipment_BindWorkCenter_StatusDowntime_And_DispatchEquipmentDownWarning_ShouldWork()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fix = await SeedFixtureAsync(app);

        // 1. 创建设备并绑定工作中心
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment", token, new
        {
            equipmentCode = "CNC-001",
            equipmentName = "五轴立式加工中心",
            category = "CNC",
            model = "DMG-50",
            serialNo = "SN-2026-01",
            status = "Running"
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var equipData = JsonSerializer.Deserialize<JsonElement>(createRaw, JsonOptions).GetProperty("data");
        var equipId = ReadLong(equipData.GetProperty("id"));

        var bindRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/equipment/{equipId}/bind-work-center", token, new
        {
            workCenterId = fix.WorkCenterId
        }));
        bindRes.StatusCode.Should().Be(HttpStatusCode.OK, await bindRes.Content.ReadAsStringAsync());

        // 验证 MesWorkCenter.EquipmentId 已同步
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var wc = await db.Queryable<MesWorkCenter>().Where(w => w.Id == fix.WorkCenterId).FirstAsync();
                wc.EquipmentId.Should().Be(equipId);
            }
        }

        // 2. 设备状态切换为 Down -> 自动开启停机记录
        var t0 = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var downRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/equipment/{equipId}/status", token, new
        {
            status = "Down",
            reasonCode = "breakdown",
            reasonName = "主轴伺服过载",
            startAt = t0
        }));
        var downRaw = await downRes.Content.ReadAsStringAsync();
        downRes.StatusCode.Should().Be(HttpStatusCode.OK, downRaw);
        var downData = JsonSerializer.Deserialize<JsonElement>(downRaw, JsonOptions).GetProperty("data");
        downData.GetProperty("status").GetString().Should().Be("Down");
        ReadLong(downData.GetProperty("activeDowntimeId")).Should().BeGreaterThan(0);

        // 3. 在设备停机状态下派工 -> 不阻断派工，但触发 EquipmentDownWarning
        var dispatchRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/dispatch/batch", token, new
        {
            defaultWorkCenterId = fix.WorkCenterId,
            items = new[] { new { woOperationId = fix.Op10Id, planQty = 20m } }
        }));
        var dispatchRaw = await dispatchRes.Content.ReadAsStringAsync();
        dispatchRes.StatusCode.Should().Be(HttpStatusCode.OK, dispatchRaw);
        var dispatchRoot = JsonSerializer.Deserialize<JsonElement>(dispatchRaw, JsonOptions).GetProperty("data");
        dispatchRoot.GetProperty("equipmentDownWarning").GetBoolean().Should().BeTrue();
        dispatchRoot.GetProperty("equipmentDownWarnings").GetArrayLength().Should().Be(1);
        dispatchRoot.GetProperty("dispatches")[0].GetProperty("equipmentDownWarning").GetBoolean().Should().BeTrue();
        dispatchRoot.GetProperty("dispatches")[0].GetProperty("equipmentDownWarningMessage").GetString().Should().Contain("CNC-001");

        // 4. 设备恢复 Running -> 自动结束停机记录并计算时长（45 分钟）
        var t1 = t0.AddMinutes(45);
        var resumeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/equipment/{equipId}/status", token, new
        {
            status = "Running",
            endAt = t1
        }));
        resumeRes.StatusCode.Should().Be(HttpStatusCode.OK, await resumeRes.Content.ReadAsStringAsync());

        var dtListRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/equipment/downtimes?equipmentId={equipId}", token));
        dtListRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dtItems = JsonSerializer.Deserialize<JsonElement>(await dtListRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        dtItems.GetArrayLength().Should().Be(1);
        dtItems[0].GetProperty("durationMinutes").GetDecimal().Should().Be(45m);
        dtItems[0].GetProperty("endAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 5. 解绑工作中心 -> 同步清空 MesWorkCenter.EquipmentId
        var unbindRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/equipment/{equipId}/unbind-work-center", token));
        unbindRes.StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var wc = await db.Queryable<MesWorkCenter>().Where(w => w.Id == fix.WorkCenterId).FirstAsync();
                wc.EquipmentId.Should().BeNull();
            }
        }
    }

    [Fact]
    public async Task MaintenancePlan_GenerateDueIdempotently_And_CompleteWithSysTaskClosure_ShouldWork()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fix = await SeedFixtureAsync(app);

        // 1. 创建设备与到期点检计划
        var eqRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment", token, new
        {
            equipmentCode = "SMT-002",
            equipmentName = "高速贴片机",
            workCenterId = fix.WorkCenterId,
            status = "Running"
        }));
        var eqId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await eqRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id"));

        var dueDate = DateTime.UtcNow.Date;
        var planRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment/maintenance/plans", token, new
        {
            planName = "贴片机日常点检",
            equipmentId = eqId,
            planType = "inspect",
            cycleDays = 7,
            nextDueDate = dueDate,
            assigneeUserId = fix.AdminUserId,
            checklistJson = "[{\"item\":\"气压表读数\",\"std\":\"0.5~0.7MPa\"}]"
        }));
        var planRaw = await planRes.Content.ReadAsStringAsync();
        planRes.StatusCode.Should().Be(HttpStatusCode.OK, planRaw);
        var planId = ReadLong(JsonSerializer.Deserialize<JsonElement>(planRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        // 2. 扫描到期计划生成任务（首次生成 1 条，二次重放幂等跳过）
        var gen1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment/maintenance/generate-due", token, new
        {
            asOfDate = dueDate
        }));
        var gen1Raw = await gen1Res.Content.ReadAsStringAsync();
        gen1Res.StatusCode.Should().Be(HttpStatusCode.OK, gen1Raw);
        var gen1Data = JsonSerializer.Deserialize<JsonElement>(gen1Raw, JsonOptions).GetProperty("data");
        gen1Data.GetProperty("generatedCount").GetInt32().Should().Be(1);
        var recId = ReadLong(gen1Data.GetProperty("records")[0].GetProperty("id"));
        var taskId = ReadLong(gen1Data.GetProperty("records")[0].GetProperty("taskId"));
        taskId.Should().BeGreaterThan(0);

        var gen2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment/maintenance/generate-due", token, new
        {
            asOfDate = dueDate
        }));
        var gen2Data = JsonSerializer.Deserialize<JsonElement>(await gen2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        gen2Data.GetProperty("generatedCount").GetInt32().Should().Be(0);
        gen2Data.GetProperty("skippedCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        // 3. 执行点检（结果 abnormal 且触发设备异常停机），验证 SysTask 自动关闭且 NextDueDate 后推
        var compRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/equipment/maintenance/records/{recId}/complete", token, new
        {
            result = "abnormal",
            checklistResultJson = "[{\"item\":\"气压表读数\",\"value\":\"0.3MPa\",\"ok\":false}]",
            remark = "主气源压力偏低",
            triggerEquipmentDown = true
        }));
        var compRaw = await compRes.Content.ReadAsStringAsync();
        compRes.StatusCode.Should().Be(HttpStatusCode.OK, compRaw);
        var compData = JsonSerializer.Deserialize<JsonElement>(compRaw, JsonOptions).GetProperty("data");
        compData.GetProperty("status").GetString().Should().Be("Completed");
        compData.GetProperty("result").GetString().Should().Be("abnormal");

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var task = await db.Queryable<SysTask>().Where(t => t.Id == taskId).FirstAsync();
            task.Status.Should().Be(TaskStatuses.Closed);

            var plan = await db.Queryable<MesMaintenancePlan>().Where(p => p.Id == planId).FirstAsync();
            plan.LastExecutedAt.Should().NotBeNull();
            plan.NextDueDate.Date.Should().Be(DateTime.UtcNow.Date.AddDays(7));

            var eq = await db.Queryable<MesEquipment>().Where(e => e.Id == eqId).FirstAsync();
            eq.Status.Should().Be(MesEquipmentStatuses.Down);
        }
    }

    [Fact]
    public async Task Andon_PdaOneClickCall_EscalationChain_AckResolveClose_And_Stats_ShouldWork()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fix = await SeedFixtureAsync(app);

        var eqRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment", token, new
        {
            equipmentCode = "PRESS-003",
            equipmentName = "精密冲床",
            workCenterId = fix.WorkCenterId,
            status = "Running"
        }));
        var eqId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await eqRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id"));

        // 1. PDA 未带 Idempotency-Key 必须 400
        var noKeyRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/andon/call", token, new
        {
            callType = "equipment",
            workCenterId = fix.WorkCenterId,
            equipmentId = eqId
        }));
        noKeyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. PDA 一键安灯呼叫 + 幂等重放
        var callBody = new
        {
            callType = "equipment",
            workCenterId = fix.WorkCenterId,
            equipmentId = eqId,
            workOrderId = fix.WorkOrderId,
            description = "冲床压力异常报警",
            escalationTimeoutMinutes = 10,
            escalationUserIds = new[] { fix.AdminUserId, fix.Level2UserId, fix.Level3UserId }
        };

        var pdaCall1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/andon/call", token, callBody, "andon-pda-1"));
        var pdaCall1Raw = await pdaCall1.Content.ReadAsStringAsync();
        pdaCall1.StatusCode.Should().Be(HttpStatusCode.OK, pdaCall1Raw);
        var call1Wrapper = JsonSerializer.Deserialize<JsonElement>(pdaCall1Raw, JsonOptions).GetProperty("data");
        call1Wrapper.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var call1Data = call1Wrapper.GetProperty("data");
        var callId = ReadLong(call1Data.GetProperty("id"));
        var taskId = ReadLong(call1Data.GetProperty("taskId"));
        var reportedAt = call1Data.GetProperty("reportedAt").GetDateTime();
        call1Data.GetProperty("status").GetString().Should().Be("Open");
        call1Data.GetProperty("currentLevel").GetInt32().Should().Be(1);

        var pdaReplay = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/mes/andon/call", token, callBody, "andon-pda-1"));
        pdaReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        pdaReplay.Headers.Contains("X-Idempotent-Replayed").Should().BeTrue();
        var replayData = JsonSerializer.Deserialize<JsonElement>(await pdaReplay.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        replayData.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        ReadLong(replayData.GetProperty("data").GetProperty("id")).Should().Be(callId);

        // 3. 超时升级扫描：10 分钟后升级至 Level 2（转派 Level2User），再 10 分钟升级至 Level 3（转派 Level3User）
        var esc1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/andon/scan-escalations", token, new
        {
            asOfTime = reportedAt.AddMinutes(11)
        }));
        var esc1Raw = await esc1Res.Content.ReadAsStringAsync();
        esc1Res.StatusCode.Should().Be(HttpStatusCode.OK, esc1Raw);
        var esc1Data = JsonSerializer.Deserialize<JsonElement>(esc1Raw, JsonOptions).GetProperty("data");
        esc1Data.GetProperty("escalatedCount").GetInt32().Should().Be(1);
        esc1Data.GetProperty("escalatedCalls")[0].GetProperty("currentLevel").GetInt32().Should().Be(2);
        esc1Data.GetProperty("escalatedCalls")[0].GetProperty("status").GetString().Should().Be("Escalated");

        var esc2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/andon/scan-escalations", token, new
        {
            asOfTime = reportedAt.AddMinutes(22)
        }));
        var esc2Data = JsonSerializer.Deserialize<JsonElement>(await esc2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        esc2Data.GetProperty("escalatedCalls")[0].GetProperty("currentLevel").GetInt32().Should().Be(3);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var task = await db.Queryable<SysTask>().Where(t => t.Id == taskId).FirstAsync();
                task.EscalationLevel.Should().Be(3);
                task.AssigneeId.Should().Be(fix.Level3UserId);
            }
        }

        // 4. 响应（25分钟 = 1500秒）-> 解决（40分钟 = 2400秒，恢复设备）-> 关闭
        var ackRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/andon/calls/{callId}/acknowledge", token, new
        {
            occurredAt = reportedAt.AddMinutes(25),
            note = "维修人员到场"
        }));
        var ackRaw = await ackRes.Content.ReadAsStringAsync();
        ackRes.StatusCode.Should().Be(HttpStatusCode.OK, ackRaw);
        var ackData = JsonSerializer.Deserialize<JsonElement>(ackRaw, JsonOptions).GetProperty("data");
        ackData.GetProperty("status").GetString().Should().Be("Acknowledged");
        ackData.GetProperty("responseSeconds").GetInt32().Should().Be(1500);

        var resolveRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/andon/calls/{callId}/resolve", token, new
        {
            occurredAt = reportedAt.AddMinutes(40),
            note = "更换液压阀恢复运行",
            resumeEquipment = true
        }));
        var resolveRaw = await resolveRes.Content.ReadAsStringAsync();
        resolveRes.StatusCode.Should().Be(HttpStatusCode.OK, resolveRaw);
        var resolveData = JsonSerializer.Deserialize<JsonElement>(resolveRaw, JsonOptions).GetProperty("data");
        resolveData.GetProperty("status").GetString().Should().Be("Resolved");
        resolveData.GetProperty("resolveSeconds").GetInt32().Should().Be(2400);

        var closeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/andon/calls/{callId}/close", token, new
        {
            occurredAt = reportedAt.AddMinutes(45),
            note = "产线确认闭环"
        }));
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeRes.Content.ReadAsStringAsync());

        // 验证 SysTask 关闭 & 设备恢复 Running
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var task = await db.Queryable<SysTask>().Where(t => t.Id == taskId).FirstAsync();
                task.Status.Should().Be(TaskStatuses.Closed);

                var eq = await db.Queryable<MesEquipment>().Where(e => e.Id == eqId).FirstAsync();
                eq.Status.Should().Be(MesEquipmentStatuses.Running);
            }
        }

        // 5. 统计接口验证
        var statsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/andon/stats", token));
        var statsRaw = await statsRes.Content.ReadAsStringAsync();
        statsRes.StatusCode.Should().Be(HttpStatusCode.OK, statsRaw);
        var stats = JsonSerializer.Deserialize<JsonElement>(statsRaw, JsonOptions).GetProperty("data");
        stats.GetProperty("totalCalls").GetInt32().Should().Be(1);
        stats.GetProperty("closedCalls").GetInt32().Should().Be(1);
        stats.GetProperty("avgResponseSeconds").GetDecimal().Should().Be(1500m);
        stats.GetProperty("avgResolveSeconds").GetDecimal().Should().Be(2400m);
        stats.GetProperty("byType")[0].GetProperty("callType").GetString().Should().Be("equipment");
    }

    [Fact]
    public async Task Oee_ShouldStrictlyReconcileWithDowntimeLogsAndUnreversedMesReports()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fix = await SeedFixtureAsync(app);

        // 1. 创建设备绑定工作中心（DailyCapacityHours = 8h -> 480 分钟/天）
        var eqRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment", token, new
        {
            equipmentCode = "OEE-EQ-01",
            equipmentName = "OEE测试加工中心",
            workCenterId = fix.WorkCenterId,
            status = "Running"
        }));
        var eqId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await eqRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id"));

        var statDay = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

        // 2. 产生 60 分钟停机（Availability = (480 - 60) / 480 = 420 / 480 = 0.875）
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/equipment/downtimes", token, new
        {
            equipmentId = eqId,
            reasonCode = "breakdown",
            reasonName = "主轴报警",
            startAt = statDay.AddHours(9),
            endAt = statDay.AddHours(10)
        }));

        // 3. 插入 MesReport：
        //    - 有效完工报工 R1: Good=90, Ng=5, Scrap=5 (Total=100), WorkMinutes=336 -> Performance = 336/420 = 0.8, Quality = 90/100 = 0.9
        //    - 已冲回完工报工 R2: Good=100, WorkMinutes=100, IsReversed=true -> 必须被排除！
        //    - 冲回流水 R3: ActionType="reverse", Good=-100 -> 必须被排除！
        //    预期 OEE = 0.875 * 0.8 * 0.9 = 0.6300
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new[]
                {
                    new MesReport
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fix.TenantId,
                        ReportNo = "RP-OEE-01",
                        WorkOrderId = fix.WorkOrderId,
                        WoNo = "WO-OEE",
                        WoOperationId = fix.Op10Id,
                        StepSeq = 10,
                        WorkCenterId = fix.WorkCenterId,
                        OperatorId = fix.AdminUserId,
                        ActionType = MesReportActionTypes.Complete,
                        GoodQty = 90m,
                        NgQty = 5m,
                        ScrapQty = 5m,
                        WorkMinutes = 336m,
                        IsReversed = false,
                        OccurredAt = statDay.AddHours(14),
                        CreatedAt = statDay,
                        UpdatedAt = statDay
                    },
                    new MesReport
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fix.TenantId,
                        ReportNo = "RP-OEE-02",
                        WorkOrderId = fix.WorkOrderId,
                        WoNo = "WO-OEE",
                        WoOperationId = fix.Op10Id,
                        StepSeq = 10,
                        WorkCenterId = fix.WorkCenterId,
                        OperatorId = fix.AdminUserId,
                        ActionType = MesReportActionTypes.Complete,
                        GoodQty = 100m,
                        NgQty = 0m,
                        ScrapQty = 0m,
                        WorkMinutes = 100m,
                        IsReversed = true,
                        OccurredAt = statDay.AddHours(15),
                        CreatedAt = statDay,
                        UpdatedAt = statDay
                    },
                    new MesReport
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fix.TenantId,
                        ReportNo = "RP-OEE-03",
                        WorkOrderId = fix.WorkOrderId,
                        WoNo = "WO-OEE",
                        WoOperationId = fix.Op10Id,
                        StepSeq = 10,
                        WorkCenterId = fix.WorkCenterId,
                        OperatorId = fix.AdminUserId,
                        ActionType = MesReportActionTypes.Reverse,
                        GoodQty = -100m,
                        NgQty = 0m,
                        ScrapQty = 0m,
                        WorkMinutes = -100m,
                        IsReversed = false,
                        OccurredAt = statDay.AddHours(16),
                        CreatedAt = statDay,
                        UpdatedAt = statDay
                    }
                }).ExecuteCommandAsync();
            }
        }

        var oeeRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/mes/equipment/oee?startDate={statDay:yyyy-MM-dd}&endDate={statDay:yyyy-MM-dd}&equipmentId={eqId}",
            token));
        var oeeRaw = await oeeRes.Content.ReadAsStringAsync();
        oeeRes.StatusCode.Should().Be(HttpStatusCode.OK, oeeRaw);
        var oee = JsonSerializer.Deserialize<JsonElement>(oeeRaw, JsonOptions).GetProperty("data");

        oee.GetProperty("plannedMinutes").GetDecimal().Should().Be(480m);
        oee.GetProperty("downtimeMinutes").GetDecimal().Should().Be(60m);
        oee.GetProperty("operatingMinutes").GetDecimal().Should().Be(420m);
        oee.GetProperty("reportedWorkMinutes").GetDecimal().Should().Be(336m);
        oee.GetProperty("goodQty").GetDecimal().Should().Be(90m);
        oee.GetProperty("ngQty").GetDecimal().Should().Be(5m);
        oee.GetProperty("scrapQty").GetDecimal().Should().Be(5m);
        oee.GetProperty("availability").GetDecimal().Should().Be(0.875m);
        oee.GetProperty("performanceRate").GetDecimal().Should().Be(0.8m);
        oee.GetProperty("qualityRate").GetDecimal().Should().Be(0.9m);
        oee.GetProperty("oee").GetDecimal().Should().Be(0.63m);
        oee.GetProperty("downtimeByReason")[0].GetProperty("reasonCode").GetString().Should().Be("breakdown");
        oee.GetProperty("downtimeByReason")[0].GetProperty("minutes").GetDecimal().Should().Be(60m);
    }

    [Fact]
    public async Task Seeder_ShouldSeedMenusPermissionsAndSerialRulesIdempotently()
    {
        using var app = new MesEquipmentTestAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        // 幂等重跑一次 Seeder
        await MesEquipmentSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var menus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && (m.Path == "/mes/equipment" || m.Path == "/mes/andon-oee"))
                .ToListAsync();
            menus.Should().HaveCount(2);

            var oeePerm = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode == MesEquipmentPermissions.OeeSelect)
                .ToListAsync();
            oeePerm.Should().HaveCount(1);

            var rules = await db.Queryable<SysSerialRule>()
                .Where(r => !r.IsDeleted && (r.Code == MesEquipmentNumberRules.MaintenancePlan || r.Code == MesEquipmentNumberRules.AndonCall))
                .ToListAsync();
            rules.Count.Should().BeGreaterThanOrEqualTo(2);
        }
    }
}
