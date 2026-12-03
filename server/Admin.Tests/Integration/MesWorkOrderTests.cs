using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Services;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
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
/// S3 B3-04（工单 mes_work_order：创建、BOM/路线快照不可变性、齐套检查、状态机与权限）
/// 与 B3-05（工序 mes_wo_operation 展开、数量回写/冲回与流转规则种子）集成测试。
/// </summary>
public sealed class MesWorkOrderTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class WorkOrderTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public WorkOrderTestAppFactory()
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
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            await MesWorkOrderSeeder.SeedAsync(db);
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

    private sealed record TestFixture(
        long TenantId,
        long OrgId,
        long UomId,
        long WhMainId,
        long LocMainId,
        long WhOtherId,
        long LocOtherId,
        long WhLineSideId,
        long LocLineSideId,
        long WorkCenterId,
        long FgMaterialId,
        long Rm1MaterialId,
        long Rm2MaterialId,
        long Rm3MaterialId,
        long SubMaterialId,
        long Op1Id,
        long Op2Id,
        long Op3Id,
        long BomV1Id,
        long RoutingV1Id,
        long CustomerId);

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

    private static async Task<TestFixture> SeedMasterAndBomRoutingAsync(WorkOrderTestAppFactory app, HttpClient client, string token)
    {
        long tenantId, orgId, uomId;
        long whMainId, locMainId, whOtherId, locOtherId, whLineSideId, locLineSideId, wcId;
        long fgId, rm1Id, rm2Id, rm3Id, subId;
        long op1Id, op2Id, op3Id, customerId;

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

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"PCS-{Guid.NewGuid():N}"[..12],
                    Name = "件",
                    Precision = 4,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var whMain = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WH-M-{Guid.NewGuid():N}"[..12],
                    Name = "原料主仓",
                    Type = WarehouseTypes.Normal,
                    LocationRequired = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var whOther = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WH-O-{Guid.NewGuid():N}"[..12],
                    Name = "备用原料仓",
                    Type = WarehouseTypes.Normal,
                    LocationRequired = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var whLine = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WH-L-{Guid.NewGuid():N}"[..12],
                    Name = "一号产线边仓",
                    Type = WarehouseTypes.Lineside,
                    LocationRequired = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { whMain, whOther, whLine }).ExecuteCommandAsync();
                whMainId = whMain.Id;
                whOtherId = whOther.Id;
                whLineSideId = whLine.Id;

                var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMainId, Code = "M-01", Name = "主仓位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locOther = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whOtherId, Code = "O-01", Name = "备仓位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLineSideId, Code = "L-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { locMain, locOther, locLine }).ExecuteCommandAsync();
                locMainId = locMain.Id;
                locOtherId = locOther.Id;
                locLineSideId = locLine.Id;

                var wc = new MesWorkCenter
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WC-{Guid.NewGuid():N}"[..10],
                    Name = "一号自动化装配线",
                    CenterType = WorkCenterTypes.Line,
                    WarehouseId = whLineSideId,
                    LocationId = locLineSideId,
                    DailyCapacityHours = 16m,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(wc).ExecuteCommandAsync();
                wcId = wc.Id;

                var fg = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"FG-{Guid.NewGuid():N}"[..12], Name = "智能控制器", Source = MaterialSources.SelfMade, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rm1 = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RM1-{Guid.NewGuid():N}"[..12], Name = "主控芯片", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rm2 = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RM2-{Guid.NewGuid():N}"[..12], Name = "外壳组件", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rm3 = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RM3-{Guid.NewGuid():N}"[..12], Name = "新版散热片", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var sub = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"SUB-{Guid.NewGuid():N}"[..12], Name = "替代主控芯片", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { fg, rm1, rm2, rm3, sub }).ExecuteCommandAsync();
                fgId = fg.Id;
                rm1Id = rm1.Id;
                rm2Id = rm2.Id;
                rm3Id = rm3.Id;
                subId = sub.Id;

                var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP1-{Guid.NewGuid():N}"[..10], Name = "贴片", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var op2 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP2-{Guid.NewGuid():N}"[..10], Name = "总装", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var op3 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP3-{Guid.NewGuid():N}"[..10], Name = "老化测试", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { op1, op2, op3 }).ExecuteCommandAsync();
                op1Id = op1.Id;
                op2Id = op2.Id;
                op3Id = op3.Id;

                var customer = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"CUS-{Guid.NewGuid():N}"[..10], Name = "核心客户", IsCustomer = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(customer).ExecuteCommandAsync();
                customerId = customer.Id;
            }
        }

        // 创建并审核 BOM V1.0（RM1 qty=2 scrap=0.1 pick + 替代料 SUB；RM2 qty=3 scrap=0 backflush）
        var bomRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = fgId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-01-01",
            is_default = true,
            status = 1,
            lines = new object[]
            {
                new { child_material_id = rm1Id.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.1m, issue_mode = "pick" },
                new { child_material_id = rm2Id.ToString(), qty = 3m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "backflush" }
            }
        }));
        var bomRaw = await bomRes.Content.ReadAsStringAsync();
        bomRes.StatusCode.Should().Be(HttpStatusCode.OK, bomRaw);
        var bomData = JsonSerializer.Deserialize<JsonElement>(bomRaw, JsonOptions).GetProperty("data");
        var bomV1Id = ReadLong(bomData.GetProperty("id"));
        var bomLine1Id = ReadLong(bomData.GetProperty("lines")[0].GetProperty("id"));

        var subRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomV1Id}/substitutes", token, new
        {
            bomLineId = bomLine1Id,
            substituteMaterialId = subId,
            priority = 1,
            ratio = 1m
        }));
        subRes.StatusCode.Should().Be(HttpStatusCode.OK, await subRes.Content.ReadAsStringAsync());

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomV1Id}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建并审核工艺路线 V1.0（Op10 first, Op20 final）
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-{Guid.NewGuid():N}"[..12],
            name = "标准组装工艺",
            material_id = fgId.ToString(),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(), work_center_id = wcId.ToString(), qc_checkpoint_type = "first", successor_step_seq = 20, is_report = true, is_inspect = true, setup_minutes = 15m, run_minutes = 5m },
                new { seq = 20, operation_id = op2Id.ToString(), work_center_id = wcId.ToString(), qc_checkpoint_type = "final", predecessor_step_seq = 10, is_report = true, is_inspect = true, setup_minutes = 10m, run_minutes = 8m }
            }
        }));
        var routingRaw = await routingRes.Content.ReadAsStringAsync();
        routingRes.StatusCode.Should().Be(HttpStatusCode.OK, routingRaw);
        var routingV1Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(routingRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingV1Id}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        return new TestFixture(
            tenantId, orgId, uomId,
            whMainId, locMainId, whOtherId, locOtherId, whLineSideId, locLineSideId, wcId,
            fgId, rm1Id, rm2Id, rm3Id, subId,
            op1Id, op2Id, op3Id,
            bomV1Id, routingV1Id, customerId);
    }

    [Fact]
    public async Task MesWorkOrderSchemaMigrator_And_Seeder_ShouldBeIdempotent()
    {
        var cs = $"Data Source=mes_wo_schema_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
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

        // 连续两次迁移与播种验证幂等
        MesWorkOrderSchemaMigrator.InitializeTables(db);
        MesWorkOrderSchemaMigrator.InitializeTables(db);
        await MesWorkOrderSeeder.SeedAsync(db);
        await MesWorkOrderSeeder.SeedAsync(db);

        db.DbMaintenance.IsAnyTable("mes_work_order", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("mes_wo_material", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("mes_wo_operation", false).Should().BeTrue();

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) indexNames.Add(reader.GetString(0));
            }
        }
        indexNames.Should().Contain(["uq_mes_wo_tenant_no", "uq_mes_wo_mat_line", "uq_mes_wo_op_seq"]);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var woMenuCount = await db.Queryable<SysMenu>()
                .Where(m => m.PermissionCode == MesWorkOrderPermissions.Select && !m.IsDeleted)
                .CountAsync();
            woMenuCount.Should().Be(1);

            var btnCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Button && m.PermissionCode != null && m.PermissionCode.StartsWith("mes:work_order:"))
                .Select(m => m.PermissionCode!)
                .ToListAsync();
            btnCodes.Should().Contain([
                MesWorkOrderPermissions.Create,
                MesWorkOrderPermissions.Update,
                MesWorkOrderPermissions.Delete,
                MesWorkOrderPermissions.Release,
                MesWorkOrderPermissions.Close
            ]);

            var defaultTenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            defaultTenant.Should().NotBeNull();

            var tenantCount = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .CountAsync();

            var serialCount = await db.Queryable<SysSerialRule>()
                .Where(r => r.Code == MesWorkOrderNumberRules.WorkOrder && !r.IsDeleted)
                .CountAsync();
            serialCount.Should().Be(tenantCount);

            var defaultTenantSerialCount = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == defaultTenant.Id && r.Code == MesWorkOrderNumberRules.WorkOrder && !r.IsDeleted)
                .CountAsync();
            defaultTenantSerialCount.Should().Be(1);

            var transitions = await db.Queryable<LcTransition>()
                .Where(t => t.TenantId == defaultTenant.Id && !t.IsDeleted && (t.Code == MesWorkOrderSeeder.RuleSalOrderToWorkOrder || t.Code == MesWorkOrderSeeder.RuleWorkOrderToProdIssue))
                .ToListAsync();
            transitions.Should().HaveCount(2);
            transitions.Should().Contain(t => t.SourcePage == "sal_order" && t.TargetPage == "mes_work_order" && t.Enabled);
            transitions.Should().Contain(t => t.SourcePage == "mes_work_order" && t.TargetPage == "mes_prod_issue" && t.Enabled);
        }
    }

    [Fact]
    public async Task MesFeatureGuard_WhenDisabled_ShouldReturn403ForAllWorkOrderEndpoints()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(false);
        var token = await LoginAsync(client);

        // /api/v1/auth/me 裁剪掉 /mes/work-orders 与 mes:work_order:* 权限
        var meOff = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        meOff.GetProperty("enableMes").GetBoolean().Should().BeFalse();
        meOff.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!)
            .Should().NotContain(p => p.StartsWith("mes:work_order:"));

        var endpoints = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/mes/work-orders", null),
            (HttpMethod.Get, "/api/v1/mes/work-orders/sales-order-candidates", null),
            (HttpMethod.Get, "/api/v1/mes/work-orders/1", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders", new { materialId = 1, planQty = 10 }),
            (HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", new { salesOrderId = 1, salesOrderLineId = 1 }),
            (HttpMethod.Put, "/api/v1/mes/work-orders/1", new { planQty = 10 }),
            (HttpMethod.Delete, "/api/v1/mes/work-orders/1", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders/1/release", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders/1/pause", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders/1/resume", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders/1/close", null),
            (HttpMethod.Post, "/api/v1/mes/work-orders/1/cancel", null),
            (HttpMethod.Get, "/api/v1/mes/work-orders/1/kit-check", null)
        };

        foreach (var (method, url, body) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {url} should return 403 when enable_mes=false");
        }
    }

    [Fact]
    public async Task CreateAndReleaseWorkOrder_ShouldGenerateImmutableBomAndRoutingSnapshots()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fx = await SeedMasterAndBomRoutingAsync(app, client, token);

        // 1. 创建工单（PlanQty = 10），验证自动匹配生效 BOM/工艺路线并生成快照
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgMaterialId,
            planQty = 10m,
            workCenterId = fx.WorkCenterId,
            priority = 20,
            planStartDate = "2026-12-03",
            planEndDate = "2026-12-10",
            remark = "首批试产"
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var wo = JsonSerializer.Deserialize<JsonElement>(createRaw, JsonOptions).GetProperty("data");
        var woId = ReadLong(wo.GetProperty("id"));

        wo.GetProperty("woNo").GetString().Should().StartWith("WO-");
        wo.GetProperty("status").GetString().Should().Be("Draft");
        wo.GetProperty("bomVersion").GetString().Should().Be("V1.0");
        wo.GetProperty("routingVersion").GetString().Should().Be("V1.0");
        ReadLong(wo.GetProperty("lineSideWarehouseId")).Should().Be(fx.WhLineSideId);

        var mats = wo.GetProperty("materials").EnumerateArray().ToList();
        mats.Should().HaveCount(2);
        mats[0].GetProperty("requiredQty").GetDecimal().Should().Be(22m); // 10 * 2 * (1 + 0.1)
        mats[0].GetProperty("issueMode").GetString().Should().Be("pick");
        mats[0].GetProperty("substitutes").GetArrayLength().Should().Be(1);
        mats[1].GetProperty("requiredQty").GetDecimal().Should().Be(30m); // 10 * 3
        mats[1].GetProperty("issueMode").GetString().Should().Be("backflush");

        var ops = wo.GetProperty("operations").EnumerateArray().ToList();
        ops.Should().HaveCount(2);
        ops[0].GetProperty("stepSeq").GetInt32().Should().Be(10);
        ops[0].GetProperty("qcCheckpointType").GetString().Should().Be("first");
        ops[0].GetProperty("planQty").GetDecimal().Should().Be(10m);
        ops[1].GetProperty("stepSeq").GetInt32().Should().Be(20);
        ops[1].GetProperty("qcCheckpointType").GetString().Should().Be("final");

        // 2. 下达工单
        var releaseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woId}/release", token));
        var releaseRaw = await releaseRes.Content.ReadAsStringAsync();
        releaseRes.StatusCode.Should().Be(HttpStatusCode.OK, releaseRaw);
        var releasedWo = JsonSerializer.Deserialize<JsonElement>(releaseRaw, JsonOptions).GetProperty("data");
        releasedWo.GetProperty("status").GetString().Should().Be("Released");
        releasedWo.GetProperty("releasedAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 下达后禁止通过 PUT 编辑（422）
        var editReleasedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/mes/work-orders/{woId}", token, new
        {
            planQty = 99m
        }));
        editReleasedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 变更主数据：为 BOM 创建 V2.0（加入 RM3）并审核，同时反审核修改 BOM V1.0 的用量；为 Routing 创建 V2.0（增加 Op3）并审核
        var newBomRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{fx.BomV1Id}/new-version", token, new
        {
            newVersion = "V2.0",
            effectiveDate = "2026-12-01",
            isDefault = true
        }));
        newBomRes.StatusCode.Should().Be(HttpStatusCode.OK, await newBomRes.Content.ReadAsStringAsync());
        var bomV2Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await newBomRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        // 修改 V2.0 为 3 行（加入 RM3），并审核 V2.0
        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_bom/{bomV2Id}", token, new
        {
            version = 1,
            parent_material_id = fx.FgMaterialId.ToString(),
            bom_version = "V2.0",
            effective_date = "2026-12-01",
            is_default = true,
            status = 1,
            lines = new object[]
            {
                new { child_material_id = fx.Rm1MaterialId.ToString(), qty = 5m, uom_id = fx.UomId.ToString(), scrap_rate = 0m, issue_mode = "pick" },
                new { child_material_id = fx.Rm3MaterialId.ToString(), qty = 1m, uom_id = fx.UomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomV2Id}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 即使直接修改数据库中的 md_bom_line / md_routing_step，已下达工单快照也绝对不变
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<MdBomLine>()
                    .SetColumns(l => l.Qty == 999m)
                    .Where(l => l.HeaderId == fx.BomV1Id)
                    .ExecuteCommandAsync();

                await db.Updateable<MdRoutingStep>()
                    .SetColumns(s => s.RunMinutes == 999m)
                    .Where(s => s.HeaderId == fx.RoutingV1Id)
                    .ExecuteCommandAsync();
            }
        }

        // 4. 重新查询已下达工单：BOM/工艺快照完全保持 V1.0 原样
        var checkRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}", token));
        checkRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterWo = JsonSerializer.Deserialize<JsonElement>(await checkRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        afterWo.GetProperty("bomVersion").GetString().Should().Be("V1.0");
        afterWo.GetProperty("routingVersion").GetString().Should().Be("V1.0");

        var afterMats = afterWo.GetProperty("materials").EnumerateArray().ToList();
        afterMats.Should().HaveCount(2);
        afterMats[0].GetProperty("unitQty").GetDecimal().Should().Be(2m);
        afterMats[0].GetProperty("requiredQty").GetDecimal().Should().Be(22m);
        afterMats[1].GetProperty("unitQty").GetDecimal().Should().Be(3m);
        afterMats[1].GetProperty("requiredQty").GetDecimal().Should().Be(30m);

        var afterOps = afterWo.GetProperty("operations").EnumerateArray().ToList();
        afterOps.Should().HaveCount(2);
        afterOps[0].GetProperty("runMinutes").GetDecimal().Should().Be(5m);
        afterOps[1].GetProperty("runMinutes").GetDecimal().Should().Be(8m);
    }

    [Fact]
    public async Task KitCheck_ShouldRespectReservedQty_And_CalculateShortagesAccurately()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fx = await SeedMasterAndBomRoutingAsync(app, client, token);

        // 创建工单 PlanQty = 10 -> RM1 RequiredQty = 22, RM2 RequiredQty = 30
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgMaterialId,
            planQty = 10m,
            workCenterId = fx.WorkCenterId
        }));
        var woId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await createRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        // 注入库存与锁定/预留：
        // WHMain: RM1 OnHand=25, Locked=2, Reserved=5 => Available=18 (缺口 22 - 18 = 4)
        // WHMain: RM2 OnHand=35, Locked=0, Reserved=3 => Available=32 (齐套 >= 30)
        // WHOther: RM1 OnHand=10, Locked=0, Reserved=0 => Available=10 (跨仓总可用 = 28 >= 22)
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (currentTenant.Change(fx.TenantId))
            {
                var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"wo-kit-seed-{Guid.NewGuid():N}",
                    SourcePage = "mes_wo_seed",
                    SourceId = woId,
                    Action = "inbound",
                    Commands =
                    [
                        PostingCommand.In(new InventoryDimensionKey(fx.Rm1MaterialId, fx.WhMainId, fx.LocMainId, string.Empty), 25m, InventoryChangeTypes.OtherInbound),
                        PostingCommand.In(new InventoryDimensionKey(fx.Rm2MaterialId, fx.WhMainId, fx.LocMainId, string.Empty), 35m, InventoryChangeTypes.OtherInbound),
                        PostingCommand.In(new InventoryDimensionKey(fx.Rm1MaterialId, fx.WhOtherId, fx.LocOtherId, string.Empty), 10m, InventoryChangeTypes.OtherInbound)
                    ]
                });
            }

            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<InvBalance>()
                    .SetColumns(b => new InvBalance { Locked = 2m, Reserved = 5m })
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.Rm1MaterialId && b.WarehouseId == fx.WhMainId)
                    .ExecuteCommandAsync();

                await db.Updateable<InvBalance>()
                    .SetColumns(b => new InvBalance { Reserved = 3m })
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.Rm2MaterialId && b.WarehouseId == fx.WhMainId)
                    .ExecuteCommandAsync();
            }
        }

        // 1. 按 WHMain 单独齐套检查：RM1 缺 4，RM2 齐套
        var kitWhRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}/kit-check?warehouseId={fx.WhMainId}", token));
        kitWhRes.StatusCode.Should().Be(HttpStatusCode.OK, await kitWhRes.Content.ReadAsStringAsync());
        var kitWh = JsonSerializer.Deserialize<JsonElement>(await kitWhRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");

        kitWh.GetProperty("isAllKitted").GetBoolean().Should().BeFalse();
        kitWh.GetProperty("totalLines").GetInt32().Should().Be(2);
        kitWh.GetProperty("kittedLines").GetInt32().Should().Be(1);
        kitWh.GetProperty("shortageLines").GetInt32().Should().Be(1);
        // (18 + 30) / (22 + 30) = 48 / 52 = 0.9231
        kitWh.GetProperty("overallKitRate").GetDecimal().Should().Be(0.9231m);

        var kitLines = kitWh.GetProperty("lines").EnumerateArray().ToList();
        kitLines[0].GetProperty("availableQty").GetDecimal().Should().Be(18m);
        kitLines[0].GetProperty("shortageQty").GetDecimal().Should().Be(4m);
        kitLines[0].GetProperty("isKitted").GetBoolean().Should().BeFalse();

        kitLines[1].GetProperty("availableQty").GetDecimal().Should().Be(32m);
        kitLines[1].GetProperty("shortageQty").GetDecimal().Should().Be(0m);
        kitLines[1].GetProperty("isKitted").GetBoolean().Should().BeTrue();

        // 2. 全仓合计齐套检查：RM1 可用 18+10=28 >= 22 -> 全单齐套
        var kitAllRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}/kit-check", token));
        kitAllRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var kitAll = JsonSerializer.Deserialize<JsonElement>(await kitAllRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        kitAll.GetProperty("isAllKitted").GetBoolean().Should().BeTrue();
        kitAll.GetProperty("overallKitRate").GetDecimal().Should().Be(1m);
    }

    [Fact]
    public async Task WorkOrderStateMachine_ShouldEnforceValidTransitions_And_BlockIllegalOnesWith422()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fx = await SeedMasterAndBomRoutingAsync(app, client, token);

        // 工单1：Draft -> 非法跳转拦截 -> Release -> Pause -> Resume -> Cancel -> 终态拦截
        var wo1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgMaterialId,
            planQty = 5m,
            workCenterId = fx.WorkCenterId
        }));
        var wo1Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await wo1Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        // Draft 禁止 pause / resume / close
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/pause", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/resume", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/close", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Draft -> Released
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/release", token))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/release", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Released -> Paused -> Released
        var pauseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/pause", token));
        pauseRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await pauseRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("status").GetString().Should().Be("Paused");

        var resumeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/resume", token));
        resumeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await resumeRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("status").GetString().Should().Be("Released");

        // 未领料未报工的 Released 工单允许 Cancel
        var cancelRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/cancel", token));
        cancelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await cancelRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("status").GetString().Should().Be("Cancelled");

        // Cancelled 禁止任何流转
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/release", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo1Id}/close", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 工单2：立即下达 -> 发生领料进入 InProgress -> 禁止取消 -> 暂停 -> 恢复回到 InProgress -> 关闭 -> 终态拦截
        var wo2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgMaterialId,
            planQty = 5m,
            workCenterId = fx.WorkCenterId,
            releaseImmediately = true
        }));
        var wo2Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await wo2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<IMesWorkOrderService>();
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (currentTenant.Change(fx.TenantId))
            {
                await svc.ApplyMaterialIssueAsync(new ApplyMaterialIssueRequest
                {
                    WorkOrderId = wo2Id,
                    MaterialId = fx.Rm1MaterialId,
                    IssuedQtyDelta = 2m
                });
            }
        }

        // 已领料进入 InProgress，禁止取消
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo2Id}/cancel", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 暂停再恢复，应恢复为 InProgress
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo2Id}/pause", token))).StatusCode.Should().Be(HttpStatusCode.OK);
        var resume2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo2Id}/resume", token));
        resume2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await resume2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("status").GetString().Should().Be("InProgress");

        // 关闭并验证终态
        var closeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo2Id}/close", token));
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await closeRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("status").GetString().Should().Be("Closed");
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{wo2Id}/pause", token))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task FromSalesOrder_ShouldCreateLinkedWorkOrder_And_EnforceRemainingQty()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fx = await SeedMasterAndBomRoutingAsync(app, client, token);

        // 创建并审核销售订单（数量 10）
        var salRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order", token, new
        {
            partner_id = fx.CustomerId.ToString(),
            warehouse_id = fx.WhMainId.ToString(),
            order_date = "2026-12-03",
            delivery_date = "2026-12-20",
            lines = new[]
            {
                new
                {
                    material_id = fx.FgMaterialId.ToString(),
                    uom_id = fx.UomId.ToString(),
                    qty = 10m,
                    unit_price = 100m,
                    amount = 1000m,
                    warehouse_id = fx.WhMainId.ToString(),
                    location_id = fx.LocMainId.ToString()
                }
            }
        }));
        var salRaw = await salRes.Content.ReadAsStringAsync();
        salRes.StatusCode.Should().Be(HttpStatusCode.OK, salRaw);
        var salData = JsonSerializer.Deserialize<JsonElement>(salRaw, JsonOptions).GetProperty("data");
        var salId = ReadLong(salData.GetProperty("id"));
        var salLineId = ReadLong(salData.GetProperty("lines")[0].GetProperty("id"));

        // 未审核前禁止下推（422）
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", token, new
        {
            salesOrderId = salId,
            salesOrderLineId = salLineId,
            planQty = 6m
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 确认并审核销售订单
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order/status", token, new { ids = new[] { salId }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order/status", token, new { ids = new[] { salId }, to = 2 }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 候选查询包含该行
        var candRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-orders/sales-order-candidates", token));
        candRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var cands = JsonSerializer.Deserialize<JsonElement>(await candRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").EnumerateArray().ToList();
        cands.Should().ContainSingle(c => ReadLong(c.GetProperty("salesOrderLineId")) == salLineId && c.GetProperty("remainingQty").GetDecimal() == 10m);

        // 下推 6 台
        var push1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", token, new
        {
            salesOrderId = salId,
            salesOrderLineId = salLineId,
            planQty = 6m,
            workCenterId = fx.WorkCenterId
        }));
        var push1Raw = await push1Res.Content.ReadAsStringAsync();
        push1Res.StatusCode.Should().Be(HttpStatusCode.OK, push1Raw);
        var wo1 = JsonSerializer.Deserialize<JsonElement>(push1Raw, JsonOptions).GetProperty("data");
        wo1.GetProperty("sourcePage").GetString().Should().Be("sal_order");
        ReadLong(wo1.GetProperty("sourceId")).Should().Be(salId);
        ReadLong(wo1.GetProperty("sourceLineId")).Should().Be(salLineId);
        wo1.GetProperty("planQty").GetDecimal().Should().Be(6m);
        wo1.GetProperty("materials").GetArrayLength().Should().Be(2);
        wo1.GetProperty("operations").GetArrayLength().Should().Be(2);

        // 超额下推 5 台（剩余仅 4 台）-> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", token, new
        {
            salesOrderId = salId,
            salesOrderLineId = salLineId,
            planQty = 5m
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 验证 LcDocLink 已写入
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var linkCount = await db.Queryable<LcDocLink>()
                    .Where(l => l.FromPage == "sal_order" && l.FromLineId == salLineId && l.ToPage == "mes_work_order" && l.IsActive && !l.IsDeleted)
                    .CountAsync();
                linkCount.Should().Be(1);
            }
        }
    }

    [Fact]
    public async Task OperationReportAndMaterialIssueWriteback_ShouldConserveQuantities_And_SupportReversal()
    {
        using var app = new WorkOrderTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var fx = await SeedMasterAndBomRoutingAsync(app, client, token);

        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgMaterialId,
            planQty = 10m,
            workCenterId = fx.WorkCenterId,
            releaseImmediately = true
        }));
        var woId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await createRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<IMesWorkOrderService>();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using var _ = currentTenant.Change(fx.TenantId);

        // 1. 领料、退料与冲回守恒
        var afterIssue = await svc.ApplyMaterialIssueAsync(new ApplyMaterialIssueRequest
        {
            WorkOrderId = woId,
            MaterialId = fx.Rm1MaterialId,
            IssuedQtyDelta = 12m
        });
        afterIssue.Status.Should().Be("InProgress");
        afterIssue.Materials[0].IssuedQty.Should().Be(12m);
        afterIssue.Materials[0].StillRequiredQty.Should().Be(10m); // 22 - 12

        var afterReturn = await svc.ApplyMaterialIssueAsync(new ApplyMaterialIssueRequest
        {
            WorkOrderId = woId,
            MaterialId = fx.Rm1MaterialId,
            ReturnedQtyDelta = 2m
        });
        afterReturn.Materials[0].ReturnedQty.Should().Be(2m);
        afterReturn.Materials[0].StillRequiredQty.Should().Be(12m); // 22 - 12 + 2

        // 退料超限（> 已领）拦截
        var overReturnAct = () => svc.ApplyMaterialIssueAsync(new ApplyMaterialIssueRequest
        {
            WorkOrderId = woId,
            MaterialId = fx.Rm1MaterialId,
            ReturnedQtyDelta = 15m
        });
        await overReturnAct.Should().ThrowAsync<BizException>();

        // 2. 工序报工（Step 10 -> Step 20）与冲回
        var afterOp10 = await svc.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = woId,
            StepSeq = 10,
            InQtyDelta = 10m,
            GoodQtyDelta = 8m,
            NgQtyDelta = 1m,
            ScrapQtyDelta = 1m
        });
        afterOp10.Operations[0].Status.Should().Be("Completed");
        afterOp10.Operations[0].GoodQty.Should().Be(8m);
        afterOp10.Status.Should().Be("InProgress");
        afterOp10.GoodQty.Should().Be(0m); // 末道工序尚未报工
        afterOp10.NgQty.Should().Be(1m);
        afterOp10.ScrapQty.Should().Be(1m);

        var afterOp20Part = await svc.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = woId,
            StepSeq = 20,
            InQtyDelta = 10m,
            GoodQtyDelta = 10m
        });
        afterOp20Part.Operations[1].Status.Should().Be("Completed");
        afterOp20Part.Status.Should().Be("Completed");
        afterOp20Part.GoodQty.Should().Be(10m);
        afterOp20Part.CompletedQty.Should().Be(10m);
        afterOp20Part.ActualEndAt.Should().NotBeNull();

        // 负向冲回 3 件：工单与末道工序应精确回退为 InProgress
        var afterReverse = await svc.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = woId,
            StepSeq = 20,
            GoodQtyDelta = -3m
        });
        afterReverse.Operations[1].Status.Should().Be("InProgress");
        afterReverse.Operations[1].GoodQty.Should().Be(7m);
        afterReverse.Status.Should().Be("InProgress");
        afterReverse.GoodQty.Should().Be(7m);
        afterReverse.CompletedQty.Should().Be(7m);
        afterReverse.ActualEndAt.Should().BeNull();

        // 超额负向冲回（导致负数）必须拦截
        var overReverseAct = () => svc.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = woId,
            StepSeq = 20,
            GoodQtyDelta = -10m
        });
        await overReverseAct.Should().ThrowAsync<BizException>();
    }
}
