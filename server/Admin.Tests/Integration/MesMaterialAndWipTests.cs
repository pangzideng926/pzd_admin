using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Materials;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.Materials.Services;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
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
/// S4 集成测试：B4-01（生产领料与超领控制）、B4-02（生产退料与检验、补料）、
/// B4-03（倒扣料引擎与 block/shortage_to_stocktake 策略及冲回）、B4-04（WIP 在制余额与平衡校验）。
/// </summary>
public sealed class MesMaterialAndWipTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MaterialTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public MaterialTestAppFactory()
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
                    services.AddMesMaterialServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            MesMaterialSchemaMigrator.InitializeTables(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesMaterialSeeder.SeedAsync(db);
            var synchronizer = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await synchronizer.SyncAsync();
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
        long WhLineSideId,
        long LocLineSideId,
        long WorkCenterId,
        long FgMaterialId,
        long RmPickId,
        long RmBackflushId,
        long WorkOrderId,
        string WoNo,
        long WoMatPickId,
        long WoMatBackflushId);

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

    private static async Task<TestFixture> SeedAndReleaseWorkOrderAsync(
        MaterialTestAppFactory app,
        HttpClient client,
        string token)
    {
        long tenantId, orgId, uomId;
        long whMainId, locMainId, whLineSideId, locLineSideId, wcId;
        long fgId, rmPickId, rmBackflushId;
        long op1Id;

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
                    Name = "主原料仓",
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
                    Name = "产线边仓",
                    Type = WarehouseTypes.Lineside,
                    LocationRequired = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { whMain, whLine }).ExecuteCommandAsync();
                whMainId = whMain.Id;
                whLineSideId = whLine.Id;

                var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMainId, Code = "M-01", Name = "主仓位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLineSideId, Code = "L-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { locMain, locLine }).ExecuteCommandAsync();
                locMainId = locMain.Id;
                locLineSideId = locLine.Id;

                var wc = new MesWorkCenter
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WC-{Guid.NewGuid():N}"[..10],
                    Name = "装配一线",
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

                var fg = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"FG-{Guid.NewGuid():N}"[..12], Name = "智能终端", Source = MaterialSources.SelfMade, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rmPick = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RMP-{Guid.NewGuid():N}"[..12], Name = "主板模块", Source = MaterialSources.Purchase, ControlType = MaterialControlTypes.Item, StockUomId = uomId, DefaultWarehouseId = whMainId, DefaultLocationId = locMainId, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rmBf = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RMB-{Guid.NewGuid():N}"[..12], Name = "紧固螺丝包", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whLineSideId, DefaultLocationId = locLineSideId, IsBackflush = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { fg, rmPick, rmBf }).ExecuteCommandAsync();
                fgId = fg.Id;
                rmPickId = rmPick.Id;
                rmBackflushId = rmBf.Id;

                var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP1-{Guid.NewGuid():N}"[..10], Name = "组装", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(op1).ExecuteCommandAsync();
                op1Id = op1.Id;
            }
        }

        // 创建并审核 BOM：RM_PICK qty=2 scrap=0.1 (Plan=10 -> Required=22)；RM_BF qty=3 scrap=0.1 (backflush)
        var bomRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = fgId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-01-01",
            is_default = true,
            status = 1,
            lines = new object[]
            {
                new { child_material_id = rmPickId.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.1m, issue_mode = "pick" },
                new { child_material_id = rmBackflushId.ToString(), qty = 3m, uom_id = uomId.ToString(), scrap_rate = 0.1m, issue_mode = "backflush" }
            }
        }));
        var bomRaw = await bomRes.Content.ReadAsStringAsync();
        bomRes.StatusCode.Should().Be(HttpStatusCode.OK, bomRaw);
        var bomId = ReadLong(JsonSerializer.Deserialize<JsonElement>(bomRaw, JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建并审核工艺路线
        var rtRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-{Guid.NewGuid():N}"[..12],
            name = "标准工艺",
            material_id = fgId.ToString(),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(), work_center_id = wcId.ToString(), is_report = true, is_inspect = false }
            }
        }));
        var rtRaw = await rtRes.Content.ReadAsStringAsync();
        rtRes.StatusCode.Should().Be(HttpStatusCode.OK, rtRaw);
        var rtId = ReadLong(JsonSerializer.Deserialize<JsonElement>(rtRaw, JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{rtId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建并下达工单 PlanQty = 10
        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fgId,
            planQty = 10m,
            workCenterId = wcId,
            lineSideWarehouseId = whLineSideId,
            releaseImmediately = true
        }));
        var woRaw = await woRes.Content.ReadAsStringAsync();
        woRes.StatusCode.Should().Be(HttpStatusCode.OK, woRaw);
        var woData = JsonSerializer.Deserialize<JsonElement>(woRaw, JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;
        var woMats = woData.GetProperty("materials").EnumerateArray().ToList();
        var woMatPickId = ReadLong(woMats.First(m => ReadLong(m.GetProperty("materialId")) == rmPickId).GetProperty("id"));
        var woMatBfId = ReadLong(woMats.First(m => ReadLong(m.GetProperty("materialId")) == rmBackflushId).GetProperty("id"));

        return new TestFixture(
            tenantId, orgId, uomId,
            whMainId, locMainId, whLineSideId, locLineSideId, wcId,
            fgId, rmPickId, rmBackflushId,
            woId, woNo, woMatPickId, woMatBfId);
    }

    private static async Task SeedStockAsync(
        MaterialTestAppFactory app,
        long tenantId,
        long materialId,
        long warehouseId,
        long locationId,
        decimal qty,
        string? lotNo = null,
        DateTime? occurredAt = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using var _ = currentTenant.Change(tenantId);
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
        await kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"test-seed:{Guid.NewGuid():N}",
            SourcePage = "opening_stock",
            SourceId = SnowFlakeSingle.Instance.NextId(),
            SourceNo = "INIT-001",
            Action = "audit",
            OccurredAt = occurredAt ?? DateTime.UtcNow,
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(materialId, warehouseId, locationId, lotNo),
                    qty,
                    InventoryChangeTypes.OpeningInbound)
            ]
        });
    }

    private static async Task SetGlobalParamAsync(MaterialTestAppFactory app, long tenantId, string key, string value)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysParamValue>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.Key == key && p.ScopeType == ParamScopeTypes.Global && p.ScopeId == 0)
                .FirstAsync();

            var now = DateTime.UtcNow;
            if (existing is not null)
            {
                existing.Value = value;
                existing.UpdatedAt = now;
                await db.Updateable(existing).UpdateColumns(x => new { x.Value, x.UpdatedAt }).ExecuteCommandAsync();
            }
            else
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Key = key,
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = value,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }
        resolver.InvalidateCache(tenantId, key);
    }

    [Fact]
    public async Task MesMaterialSchemaMigrator_And_Seeder_ShouldBeIdempotent()
    {
        var cs = $"Data Source=mes_mat_schema_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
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
        MesWorkOrderSchemaMigrator.InitializeTables(db);
        await MesWorkOrderSeeder.SeedAsync(db);

        // 连续两次幂等执行
        MesMaterialSchemaMigrator.InitializeTables(db);
        MesMaterialSchemaMigrator.InitializeTables(db);
        await MesMaterialSeeder.SeedAsync(db);
        await MesMaterialSeeder.SeedAsync(db);

        foreach (var tbl in new[]
        {
            "mes_prod_issue", "mes_prod_issue_line",
            "mes_prod_return", "mes_prod_return_line",
            "mes_backflush_log", "mes_wip_balance", "mes_wip_ledger"
        })
        {
            db.DbMaintenance.IsAnyTable(tbl, false).Should().BeTrue();
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var matMenuCount = await db.Queryable<SysMenu>()
                .Where(m => m.Path == MesMaterialSeeder.MaterialsMenuPath && !m.IsDeleted)
                .CountAsync();
            matMenuCount.Should().Be(1);

            var wipMenuCount = await db.Queryable<SysMenu>()
                .Where(m => m.Path == MesMaterialSeeder.WipMenuPath && !m.IsDeleted)
                .CountAsync();
            wipMenuCount.Should().Be(1);

            var btnCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Button && m.PermissionCode != null && m.PermissionCode.StartsWith("mes:"))
                .Select(m => m.PermissionCode!)
                .ToListAsync();

            btnCodes.Should().Contain([
                MesMaterialPermissions.IssueCreate,
                MesMaterialPermissions.IssueAudit,
                MesMaterialPermissions.IssueUnaudit,
                MesMaterialPermissions.IssueOverAuthorize,
                MesMaterialPermissions.ReturnCreate,
                MesMaterialPermissions.ReturnInspect,
                MesMaterialPermissions.ReturnAudit,
                MesMaterialPermissions.BackflushExecute
            ]);

            var defaultTenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var rules = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == defaultTenant.Id && !r.IsDeleted && new[]
                {
                    MesMaterialNumberRules.ProdIssue,
                    MesMaterialNumberRules.ProdSupplement,
                    MesMaterialNumberRules.ProdReturn,
                    MesMaterialNumberRules.Backflush
                }.Contains(r.Code))
                .ToListAsync();
            rules.Should().HaveCount(4);
        }
    }

    [Fact]
    public async Task MesFeatureGuard_WhenDisabled_ShouldReturn403ForAllMaterialBackflushAndWipEndpoints()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(false);
        var token = await LoginAsync(client);

        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", token));
        var meData = JsonSerializer.Deserialize<JsonElement>(await meRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        meData.GetProperty("enableMes").GetBoolean().Should().BeFalse();
        var perms = meData.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();
        perms.Should().NotContain(p => p.StartsWith("mes:issue:") || p.StartsWith("mes:return:") || p.StartsWith("mes:backflush:") || p.StartsWith("mes:wip:"));

        var endpoints = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/mes/materials/issues", null),
            (HttpMethod.Get, "/api/v1/mes/materials/issues/pull-candidates?workOrderId=1", null),
            (HttpMethod.Post, "/api/v1/mes/materials/issues", new { workOrderId = 1, warehouseId = 1, lines = Array.Empty<object>() }),
            (HttpMethod.Get, "/api/v1/mes/materials/returns", null),
            (HttpMethod.Post, "/api/v1/mes/materials/returns", new { workOrderId = 1, warehouseId = 1, lines = Array.Empty<object>() }),
            (HttpMethod.Get, "/api/v1/mes/backflush/logs", null),
            (HttpMethod.Post, "/api/v1/mes/backflush/execute", new { workOrderId = 1, triggerType = "report", producedQty = 1m }),
            (HttpMethod.Post, "/api/v1/mes/backflush/reverse/1", null),
            (HttpMethod.Get, "/api/v1/mes/wip", null),
            (HttpMethod.Get, "/api/v1/mes/wip/ledgers", null),
            (HttpMethod.Get, "/api/v1/mes/wip/work-orders/1/summary", null)
        };

        foreach (var (method, url, body) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {url} should return 403 when MES disabled");
        }
    }

    [Fact]
    public async Task ProdIssue_PullReservationAuditAndUnaudit_ShouldMaintainInventoryWorkOrderAndWip()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, token);
        await SeedStockAsync(app, fx.TenantId, fx.RmPickId, fx.WhMainId, fx.LocMainId, 50m);
        await SetGlobalParamAsync(app, fx.TenantId, InventoryParamKeys.EnableReservation, "true");

        // 拉单候选应显示 RequiredQty = 22, StillRequiredQty = 22
        var pullRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/materials/issues/pull-candidates?workOrderId={fx.WorkOrderId}", token));
        pullRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var pullLines = JsonSerializer.Deserialize<JsonElement>(await pullRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        pullLines.EnumerateArray().First(x => ReadLong(x.GetProperty("materialId")) == fx.RmPickId)
            .GetProperty("stillRequiredQty").GetDecimal().Should().Be(22m);

        // 创建领料单并建立库存预留 (Qty = 10)
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new
        {
            issueType = "issue",
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            reserveOnCreate = true,
            remark = "首轮领料",
            lines = new[]
            {
                new
                {
                    woMaterialId = fx.WoMatPickId,
                    materialId = fx.RmPickId,
                    warehouseId = fx.WhMainId,
                    locationId = fx.LocMainId,
                    qty = 10m
                }
            }
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var issueData = JsonSerializer.Deserialize<JsonElement>(createRaw, JsonOptions).GetProperty("data");
        var issueId = ReadLong(issueData.GetProperty("id"));
        issueData.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Draft);
        ReadLong(issueData.GetProperty("lines")[0].GetProperty("reservationId")).Should().BeGreaterThan(0);

        // 预留后在库 50, 预留 10, 可用 40
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmPickId && b.WarehouseId == fx.WhMainId)
                    .FirstAsync();
                bal.OnHand.Should().Be(50m);
                bal.Reserved.Should().Be(10m);
                bal.Available.Should().Be(40m);
            }
        }

        // 审核即过账：出库并消耗预留、回写工单 IssuedQty=10 与状态 InProgress、写入 WIP
        var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", token, new { }));
        var auditRaw = await auditRes.Content.ReadAsStringAsync();
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, auditRaw);
        var audited = JsonSerializer.Deserialize<JsonElement>(auditRaw, JsonOptions).GetProperty("data");
        audited.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Audited);
        ReadLong(audited.GetProperty("postingId")).Should().BeGreaterThan(0);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmPickId && b.WarehouseId == fx.WhMainId)
                    .FirstAsync();
                bal.OnHand.Should().Be(40m);
                bal.Reserved.Should().Be(0m);
                bal.Available.Should().Be(40m);

                var ledger = await db.Queryable<InvLedger>()
                    .Where(l => l.TenantId == fx.TenantId && l.SourcePage == "mes_prod_issue" && l.SourceId == issueId && l.Direction == InventoryDirections.Out)
                    .FirstAsync();
                ledger.Should().NotBeNull();
                ledger.ChangeType.Should().Be(InventoryChangeTypes.ProductionIssueOutbound);
                ledger.Qty.Should().Be(10m);

                var wo = await db.Queryable<MesWorkOrder>().Where(w => w.Id == fx.WorkOrderId).FirstAsync();
                wo.Status.Should().Be(MesWorkOrderStatuses.InProgress);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatPickId).FirstAsync();
                woMat.IssuedQty.Should().Be(10m);

                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmPickId && w.LineSideWarehouseId == fx.WhLineSideId)
                    .FirstAsync();
                wipBal.IssuedQty.Should().Be(10m);
                wipBal.WipQty.Should().Be(10m);
            }
        }

        // WIP 对账汇总
        var summaryRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{fx.WorkOrderId}/summary", token));
        summaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = JsonSerializer.Deserialize<JsonElement>(await summaryRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        summary.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        summary.GetProperty("totalIssuedQty").GetDecimal().Should().Be(10m);
        summary.GetProperty("totalWipQty").GetDecimal().Should().Be(10m);

        // 反审核领料单：回冲库存（含预留恢复）、扣减 IssuedQty=0、冲回 WIP=0
        var unauditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/unaudit", token));
        var unauditRaw = await unauditRes.Content.ReadAsStringAsync();
        unauditRes.StatusCode.Should().Be(HttpStatusCode.OK, unauditRaw);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmPickId && b.WarehouseId == fx.WhMainId)
                    .FirstAsync();
                bal.OnHand.Should().Be(50m);
                bal.Reserved.Should().Be(10m);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatPickId).FirstAsync();
                woMat.IssuedQty.Should().Be(0m);

                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmPickId)
                    .FirstAsync();
                wipBal.IssuedQty.Should().Be(0m);
                wipBal.WipQty.Should().Be(0m);
            }
        }
    }

    [Fact]
    public async Task ProdIssue_OverIssueAndSupplement_ShouldBlock422WithoutAuthAndPassWhenAuthorized()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var adminToken = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, adminToken);
        await SeedStockAsync(app, fx.TenantId, fx.RmPickId, fx.WhMainId, fx.LocMainId, 100m);

        // 创建一个仅拥有 mes:issue:select/create/audit 权限但无 mes:issue:over_authorize 的普通仓管员
        string opAccount = $"op_{Guid.NewGuid():N}"[..12];
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"op_role_{Guid.NewGuid():N}"[..16],
                    Name = "普通发料员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                var permMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && new[]
                    {
                        MesMaterialPermissions.IssueSelect,
                        MesMaterialPermissions.IssueCreate,
                        MesMaterialPermissions.IssueAudit
                    }.Contains(m.PermissionCode))
                    .ToListAsync();

                await db.Insertable(permMenus.Select(m => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = role.Id,
                    MenuId = m.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()).ExecuteCommandAsync();

                var opUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = opAccount,
                    Name = "普通发料员",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Op@123456"),
                    Status = 1,
                    IsTenantAdmin = false,
                    IsSuperAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(opUser).ExecuteCommandAsync();

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = opUser.Id,
                    RoleId = role.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = opUser.Id, WarehouseId = fx.WhMainId, CreatedAt = now, UpdatedAt = now },
                    new SysUserWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = opUser.Id, WarehouseId = fx.WhLineSideId, CreatedAt = now, UpdatedAt = now }
                }).ExecuteCommandAsync();
            }
        }

        var opToken = await LoginAsync(client, opAccount, "Op@123456");

        // 创建超领补料单：RequiredQty=22，本次直接补领 25
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", opToken, new
        {
            issueType = "supplement",
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[]
            {
                new { woMaterialId = fx.WoMatPickId, materialId = fx.RmPickId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 25m }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var issueData = JsonSerializer.Deserialize<JsonElement>(await createRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var issueId = ReadLong(issueData.GetProperty("id"));
        issueData.GetProperty("isOverIssue").GetBoolean().Should().BeTrue();
        issueData.GetProperty("issueType").GetString().Should().Be("supplement");

        // 无超领原因审核 -> 422
        var noReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", opToken, new { }));
        ((int)noReasonRes.StatusCode).Should().Be(422);

        // 有超领原因但操作人无 mes:issue:over_authorize 授权 -> 422
        var noAuthRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", opToken, new
        {
            overIssueReason = "产线损耗补领"
        }));
        ((int)noAuthRes.StatusCode).Should().Be(422);

        // 管理员审核授权 -> 200 OK
        var authRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", adminToken, new
        {
            overIssueReason = "产线损耗补领"
        }));
        authRes.StatusCode.Should().Be(HttpStatusCode.OK, await authRes.Content.ReadAsStringAsync());
        var audited = JsonSerializer.Deserialize<JsonElement>(await authRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        audited.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Audited);
        ReadLong(audited.GetProperty("overIssueAuthorizedBy")).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ProdReturn_NeedInspectGateAndNetIssuedLimit_ShouldEnforce422AndUpdateInventoryAndWip()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, token);
        await SeedStockAsync(app, fx.TenantId, fx.RmPickId, fx.WhMainId, fx.LocMainId, 50m);

        // 先领料 15
        var issueRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new
        {
            issueType = "issue",
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[]
            {
                new { woMaterialId = fx.WoMatPickId, materialId = fx.RmPickId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 15m }
            }
        }));
        var issueId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await issueRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", token, new { }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 超出净已领量 15 的退料 (18) -> 422
        var overReturnRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/returns", token, new
        {
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            needInspect = false,
            lines = new[]
            {
                new { woMaterialId = fx.WoMatPickId, materialId = fx.RmPickId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 18m }
            }
        }));
        ((int)overReturnRes.StatusCode).Should().Be(422);

        // 创建需要检验的退料单 Qty = 5
        var retCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/returns", token, new
        {
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            needInspect = true,
            remark = "余料退库",
            lines = new[]
            {
                new { woMaterialId = fx.WoMatPickId, materialId = fx.RmPickId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 5m }
            }
        }));
        retCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await retCreateRes.Content.ReadAsStringAsync());
        var returnId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await retCreateRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));

        // 未检验直接审核 -> 422
        var uninspectedAudit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/audit", token));
        ((int)uninspectedAudit.StatusCode).Should().Be(422);

        // 检验不合格 -> 审核仍返回 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/inspect", token, new { passed = false, remark = "外包装破损" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        ((int)(await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/audit", token))).StatusCode).Should().Be(422);

        // 复检合格 -> 审核入库成功
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/inspect", token, new { passed = true, remark = "复检合格" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var auditRetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/audit", token));
        auditRetRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditRetRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmPickId && b.WarehouseId == fx.WhMainId).FirstAsync();
                bal.OnHand.Should().Be(40m); // 50 - 15 + 5

                var ledger = await db.Queryable<InvLedger>()
                    .Where(l => l.TenantId == fx.TenantId && l.SourcePage == "mes_prod_return" && l.SourceId == returnId)
                    .FirstAsync();
                ledger.ChangeType.Should().Be(InventoryChangeTypes.ProductionReturnInbound);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatPickId).FirstAsync();
                woMat.ReturnedQty.Should().Be(5m);

                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmPickId)
                    .FirstAsync();
                wipBal.IssuedQty.Should().Be(15m);
                wipBal.ReturnedQty.Should().Be(5m);
                wipBal.WipQty.Should().Be(10m);
            }
        }

        // 反审核退料单 -> 库存扣回 35, ReturnedQty=0, WipQty=15
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/returns/{returnId}/unaudit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmPickId && b.WarehouseId == fx.WhMainId).FirstAsync();
                bal.OnHand.Should().Be(35m);
                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatPickId).FirstAsync();
                woMat.ReturnedQty.Should().Be(0m);
                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmPickId)
                    .FirstAsync();
                wipBal.WipQty.Should().Be(15m);
            }
        }
    }

    [Fact]
    public async Task BackflushEngine_FifoAndNegativePoliciesAndReversal_ShouldWorkEndToEnd()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, token);

        // RM_BACKFLUSH: UnitQty=3, ScrapRate=0.1 -> ProducedQty=4 => ExpectedQty = 4 * 3 * 1.1 = 13.2
        // 线边仓两批库存：LOT-OLD = 8, LOT-NEW = 10（总 18 >= 13.2）
        var t1 = DateTime.UtcNow.AddDays(-5);
        var t2 = DateTime.UtcNow.AddDays(-1);
        await SeedStockAsync(app, fx.TenantId, fx.RmBackflushId, fx.WhLineSideId, fx.LocLineSideId, 8m, "LOT-OLD", t1);
        await SeedStockAsync(app, fx.TenantId, fx.RmBackflushId, fx.WhLineSideId, fx.LocLineSideId, 10m, "LOT-NEW", t2);

        var bfRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/backflush/execute", token, new
        {
            workOrderId = fx.WorkOrderId,
            reportId = 90001L,
            triggerType = "report",
            producedQty = 4m,
            remark = "工序报工倒扣"
        }));
        var bfRaw = await bfRes.Content.ReadAsStringAsync();
        bfRes.StatusCode.Should().Be(HttpStatusCode.OK, bfRaw);
        var bfData = JsonSerializer.Deserialize<JsonElement>(bfRaw, JsonOptions).GetProperty("data");
        bfData.GetProperty("totalExpectedQty").GetDecimal().Should().Be(13.2m);
        bfData.GetProperty("totalDeductedQty").GetDecimal().Should().Be(13.2m);
        bfData.GetProperty("totalShortageQty").GetDecimal().Should().Be(0m);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var oldBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-OLD").FirstAsync();
                var newBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-NEW").FirstAsync();
                oldBal.OnHand.Should().Be(0m);
                newBal.OnHand.Should().Be(4.8m);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatBackflushId).FirstAsync();
                woMat.BackflushQty.Should().Be(13.2m);
            }
        }

        // 报工撤销冲回倒扣料 -> LOT-OLD 恢复 8, LOT-NEW 恢复 10, BackflushQty=0
        var revRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/backflush/reverse/90001", token));
        revRes.StatusCode.Should().Be(HttpStatusCode.OK, await revRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var oldBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-OLD").FirstAsync();
                var newBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-NEW").FirstAsync();
                oldBal.OnHand.Should().Be(8m);
                newBal.OnHand.Should().Be(10m);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatBackflushId).FirstAsync();
                woMat.BackflushQty.Should().Be(0m);
            }
        }

        // 测试库存不足策略（需要 ProducedQty=10 => Expected=33 > 可用 18）
        // 默认 block -> 返回 422
        var blockRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/backflush/execute", token, new
        {
            workOrderId = fx.WorkOrderId,
            reportId = 90002L,
            triggerType = "completion",
            producedQty = 10m
        }));
        ((int)blockRes.StatusCode).Should().Be(422);

        // 切换为 shortage_to_stocktake -> 扣减可用 18，记录差异 15 并自动生成 stk_plan 盘点计划
        await SetGlobalParamAsync(app, fx.TenantId, MesMaterialParamKeys.BackflushNegativePolicy, MesBackflushPolicies.ShortageToStocktake);

        var stRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/backflush/execute", token, new
        {
            workOrderId = fx.WorkOrderId,
            reportId = 90003L,
            triggerType = "completion",
            producedQty = 10m
        }));
        var stRaw = await stRes.Content.ReadAsStringAsync();
        stRes.StatusCode.Should().Be(HttpStatusCode.OK, stRaw);
        var stData = JsonSerializer.Deserialize<JsonElement>(stRaw, JsonOptions).GetProperty("data");
        stData.GetProperty("totalExpectedQty").GetDecimal().Should().Be(33m);
        stData.GetProperty("totalDeductedQty").GetDecimal().Should().Be(18m);
        stData.GetProperty("totalShortageQty").GetDecimal().Should().Be(15m);
        var planId = ReadLong(stData.GetProperty("varianceStocktakePlanId"));
        planId.Should().BeGreaterThan(0);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var plan = await db.Queryable<WmsStkPlanHeader>().Where(p => p.Id == planId && !p.IsDeleted).FirstAsync();
                plan.Should().NotBeNull();
                plan.DocStatus.Should().Be(DocStatuses.Draft);
                plan.WarehouseId.Should().Be(fx.WhLineSideId);
                plan.SourceDocNo.Should().Be(fx.WoNo);

                var planLine = await db.Queryable<WmsStkPlanLine>().Where(l => l.HeaderId == planId && !l.IsDeleted).FirstAsync();
                planLine.Should().NotBeNull();
                planLine.MaterialId.Should().Be(fx.RmBackflushId);
                planLine.Qty.Should().Be(15m);

                var oldBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-OLD").FirstAsync();
                var newBal = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-NEW").FirstAsync();
                oldBal.OnHand.Should().Be(0m);
                newBal.OnHand.Should().Be(0m);
            }
        }
    }

    [Fact]
    public async Task WipService_EquationAndReconciliation_ShouldEnforceConservation()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, token);
        await SeedStockAsync(app, fx.TenantId, fx.RmPickId, fx.WhMainId, fx.LocMainId, 50m);

        // 领料 10
        var issueRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new
        {
            issueType = "issue",
            workOrderId = fx.WorkOrderId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[] { new { woMaterialId = fx.WoMatPickId, materialId = fx.RmPickId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 10m } }
        }));
        var issueId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await issueRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", token, new { }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 模拟完工核销 6 与报废 1.5
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var wipSvc = scope.ServiceProvider.GetRequiredService<IMesWipService>();
            await wipSvc.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = fx.WorkOrderId,
                MaterialId = fx.RmPickId,
                UomId = fx.UomId,
                LineSideWarehouseId = fx.WhLineSideId,
                MoveType = MesWipMoveTypes.Completion,
                Qty = 6m,
                SourcePage = "mes_completion",
                SourceId = 7001,
                SourceNo = "CMP-001"
            });

            await wipSvc.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = fx.WorkOrderId,
                MaterialId = fx.RmPickId,
                UomId = fx.UomId,
                LineSideWarehouseId = fx.WhLineSideId,
                MoveType = MesWipMoveTypes.Scrap,
                Qty = 1.5m,
                SourcePage = "mes_report",
                SourceId = 7002,
                SourceNo = "RPT-001"
            });

            // 超出当前 WIP (10 - 6 - 1.5 = 2.5) 的完工核销 3.0 应抛 422 守恒异常
            Func<Task> invalidAct = () => wipSvc.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = fx.WorkOrderId,
                MaterialId = fx.RmPickId,
                UomId = fx.UomId,
                LineSideWarehouseId = fx.WhLineSideId,
                MoveType = MesWipMoveTypes.Completion,
                Qty = 3m,
                SourcePage = "mes_completion",
                SourceId = 7003
            });
            await invalidAct.Should().ThrowAsync<BizException>();
        }

        // 查询 WIP 分页与平衡校验
        var wipPageRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/wip?workOrderId={fx.WorkOrderId}&onlyNonZero=true", token));
        wipPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var wipPage = JsonSerializer.Deserialize<JsonElement>(await wipPageRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        wipPage.GetProperty("total").GetInt32().Should().Be(1);
        wipPage.GetProperty("items")[0].GetProperty("wipQty").GetDecimal().Should().Be(2.5m);

        var sumRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{fx.WorkOrderId}/summary", token));
        sumRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var sum = JsonSerializer.Deserialize<JsonElement>(await sumRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        sum.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        sum.GetProperty("totalIssuedQty").GetDecimal().Should().Be(10m);
        sum.GetProperty("totalConsumedByCompletionQty").GetDecimal().Should().Be(6m);
        sum.GetProperty("totalScrapQty").GetDecimal().Should().Be(1.5m);
        sum.GetProperty("totalWipQty").GetDecimal().Should().Be(2.5m);
        sum.GetProperty("operationWip").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task ReportComplete_AndReverse_ShouldAutoTriggerAndReverseBackflushViaHook()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        var fx = await SeedAndReleaseWorkOrderAsync(app, client, token);

        // RM_BACKFLUSH: UnitQty=3, ScrapRate=0.1 -> GoodQty=4 => Expected=13.2
        await SeedStockAsync(app, fx.TenantId, fx.RmBackflushId, fx.WhLineSideId, fx.LocLineSideId, 20m, "LOT-HOOK-01", DateTime.UtcNow.AddDays(-2));

        // 1. 通过 S5 完工报工接口报工 4 件 -> 应通过 MesReportBackflushHook 自动触发 S4 倒扣 13.2
        var completeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = fx.WorkOrderId,
            stepSeq = 10,
            goodQty = 4m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 30m
        }));
        var completeRaw = await completeRes.Content.ReadAsStringAsync();
        completeRes.StatusCode.Should().Be(HttpStatusCode.OK, completeRaw);
        var reportId = ReadLong(JsonSerializer.Deserialize<JsonElement>(completeRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-HOOK-01")
                    .FirstAsync();
                bal.OnHand.Should().Be(6.8m);

                var bfLog = await db.Queryable<MesBackflushLog>()
                    .Where(l => l.TenantId == fx.TenantId && l.WorkOrderId == fx.WorkOrderId && l.ReportId == reportId && !l.IsReversed)
                    .FirstAsync();
                bfLog.Should().NotBeNull();
                bfLog.TriggerType.Should().Be(MesBackflushTriggerTypes.Report);
                bfLog.ExpectedQty.Should().Be(13.2m);
                bfLog.DeductedQty.Should().Be(13.2m);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatBackflushId).FirstAsync();
                woMat.BackflushQty.Should().Be(13.2m);

                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmBackflushId)
                    .FirstAsync();
                wipBal.BackflushQty.Should().Be(13.2m);
                wipBal.WipQty.Should().Be(13.2m);
            }
        }

        // 2. 通过 S5 报工撤销接口冲回 -> 应自动冲回本次报工产生的倒扣记录与库存/WIP
        var reverseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{reportId}/reverse", token, new
        {
            reason = "跨模块联调撤销报工"
        }));
        var reverseRaw = await reverseRes.Content.ReadAsStringAsync();
        reverseRes.StatusCode.Should().Be(HttpStatusCode.OK, reverseRaw);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.RmBackflushId && b.LotNo == "LOT-HOOK-01")
                    .FirstAsync();
                bal.OnHand.Should().Be(20m);

                var origLog = await db.Queryable<MesBackflushLog>()
                    .Where(l => l.TenantId == fx.TenantId && l.ReportId == reportId && l.ReversalOfId == null)
                    .FirstAsync();
                origLog.IsReversed.Should().BeTrue();

                var revLog = await db.Queryable<MesBackflushLog>()
                    .Where(l => l.TenantId == fx.TenantId && l.ReportId == reportId && l.ReversalOfId == origLog.Id)
                    .FirstAsync();
                revLog.Should().NotBeNull();
                revLog.DeductedQty.Should().Be(-13.2m);

                var woMat = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == fx.WoMatBackflushId).FirstAsync();
                woMat.BackflushQty.Should().Be(0m);

                var wipBal = await db.Queryable<MesWipBalance>()
                    .Where(w => w.TenantId == fx.TenantId && w.WorkOrderId == fx.WorkOrderId && w.MaterialId == fx.RmBackflushId)
                    .FirstAsync();
                wipBal.BackflushQty.Should().Be(0m);
                wipBal.WipQty.Should().Be(0m);
            }
        }
    }

    [Fact]
    public async Task TwoOperationRouting_ReportBackflush_ShouldOnlyDeductOnceAtFinalOperation_AndEliminatePhantomWip()
    {
        using var app = new MaterialTestAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);

        long tenantId, orgId, uomId, whMainId, locMainId, whLineSideId, locLineSideId, whFgId, locFgId;
        long wcId, op1Id, op2Id, fgId, rmBfId;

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

                var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"PCS-2OP-{Guid.NewGuid():N}"[..12], Name = "件", Precision = 4, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var whMain = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHM-2OP-{Guid.NewGuid():N}"[..12], Name = "主仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var whLine = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHL-2OP-{Guid.NewGuid():N}"[..12], Name = "线边仓", Type = WarehouseTypes.Lineside, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var whFg = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHF-2OP-{Guid.NewGuid():N}"[..12], Name = "成品仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { whMain, whLine, whFg }).ExecuteCommandAsync();
                whMainId = whMain.Id;
                whLineSideId = whLine.Id;
                whFgId = whFg.Id;

                var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMainId, Code = "M-01", Name = "主仓位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLineSideId, Code = "L-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locFg = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whFgId, Code = "F-01", Name = "成品位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { locMain, locLine, locFg }).ExecuteCommandAsync();
                locMainId = locMain.Id;
                locLineSideId = locLine.Id;
                locFgId = locFg.Id;

                var wc = new MesWorkCenter { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WC-2OP-{Guid.NewGuid():N}"[..12], Name = "双工序线", CenterType = WorkCenterTypes.Line, WarehouseId = whLineSideId, LocationId = locLineSideId, DailyCapacityHours = 16m, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(wc).ExecuteCommandAsync();
                wcId = wc.Id;

                var fg = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"FG-2OP-{Guid.NewGuid():N}"[..12], Name = "成品2OP", Source = MaterialSources.SelfMade, StockUomId = uomId, DefaultWarehouseId = whFgId, DefaultLocationId = locFgId, InspectMode = MaterialInspectModes.Exempt, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var rmBf = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"RM-2OP-{Guid.NewGuid():N}"[..12], Name = "倒扣件RM02", Source = MaterialSources.Purchase, StockUomId = uomId, DefaultWarehouseId = whLineSideId, DefaultLocationId = locLineSideId, IsBackflush = true, InspectMode = MaterialInspectModes.Exempt, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { fg, rmBf }).ExecuteCommandAsync();
                fgId = fg.Id;
                rmBfId = rmBf.Id;

                var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP1-2OP-{Guid.NewGuid():N}"[..12], Name = "前道加工", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var op2 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP2-2OP-{Guid.NewGuid():N}"[..12], Name = "末道装配", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { op1, op2 }).ExecuteCommandAsync();
                op1Id = op1.Id;
                op2Id = op2.Id;
            }
        }

        // 禁用 FQC 门禁以免干扰完工入库流程
        await SetGlobalParamAsync(app, tenantId, "qm.gate.fqc_enabled", "false");

        // 线边仓期初库存 RM-02 = 100
        await SeedStockAsync(app, tenantId, rmBfId, whLineSideId, locLineSideId, 100m, "LOT-2OP-01", DateTime.UtcNow.AddDays(-2));

        // BOM: UnitQty = 4, ScrapRate = 0.05 -> 单件倒扣 = 4.2, PlanQty=10 -> 计划 42
        var bomRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = fgId.ToString(CultureInfo.InvariantCulture),
            bom_version = "V1.0",
            effective_date = "2026-01-01",
            is_default = true,
            status = 1,
            lines = new object[]
            {
                new { child_material_id = rmBfId.ToString(CultureInfo.InvariantCulture), qty = 4m, uom_id = uomId.ToString(CultureInfo.InvariantCulture), scrap_rate = 0.05m, issue_mode = "backflush" }
            }
        }));
        var bomId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await bomRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 两道工序工艺路线（Op10 -> Op20）
        var rtRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-2OP-{Guid.NewGuid():N}"[..12],
            name = "两道工序工艺",
            material_id = fgId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), successor_step_seq = 20, is_report = true, is_inspect = false },
                new { seq = 20, operation_id = op2Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), predecessor_step_seq = 10, is_report = true, is_inspect = false }
            }
        }));
        var rtId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await rtRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{rtId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fgId,
            planQty = 10m,
            workCenterId = wcId,
            lineSideWarehouseId = whLineSideId,
            releaseImmediately = true
        }));
        var woData = JsonSerializer.Deserialize<JsonElement>(await woRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var woMatBfId = ReadLong(woData.GetProperty("materials")[0].GetProperty("id"));

        // 1. Op10 报工 10 -> 中间工序不应触发倒扣料，库存仍为 100，BackflushQty = 0
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new { workOrderId = woId, stepSeq = 10, startQty = 10m }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new { workOrderId = woId, stepSeq = 10, goodQty = 10m, ngQty = 0m, scrapQty = 0m, workMinutes = 20m }))).StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balAfterOp10 = await db.Queryable<InvBalance>().Where(b => b.TenantId == tenantId && b.MaterialId == rmBfId && b.LotNo == "LOT-2OP-01").FirstAsync();
                balAfterOp10.OnHand.Should().Be(100m);

                var woMatAfterOp10 = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == woMatBfId).FirstAsync();
                woMatAfterOp10.BackflushQty.Should().Be(0m);

                var bfCount = await db.Queryable<MesBackflushLog>().Where(l => l.TenantId == tenantId && l.WorkOrderId == woId && !l.IsDeleted).CountAsync();
                bfCount.Should().Be(0);
            }
        }

        // 2. Op20 末道工序报工 良 8 / 不良 1 / 报废 1（产出 = 8 + 1 = 9）-> 仅扣一次 9 * 4 * 1.05 = 37.8
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new { workOrderId = woId, stepSeq = 20, startQty = 10m }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var op20CompRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new { workOrderId = woId, stepSeq = 20, goodQty = 8m, ngQty = 1m, scrapQty = 1m, workMinutes = 30m }));
        var op20CompRaw = await op20CompRes.Content.ReadAsStringAsync();
        op20CompRes.StatusCode.Should().Be(HttpStatusCode.OK, op20CompRaw);
        var report20Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(op20CompRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balAfterOp20 = await db.Queryable<InvBalance>().Where(b => b.TenantId == tenantId && b.MaterialId == rmBfId && b.LotNo == "LOT-2OP-01").FirstAsync();
                balAfterOp20.OnHand.Should().Be(62.2m);

                var woMatAfterOp20 = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == woMatBfId).FirstAsync();
                woMatAfterOp20.BackflushQty.Should().Be(37.8m);
            }
        }

        // 3. 完工入库 8 件良品 -> 不应重复倒扣，且 WIP 核销后余额归零无虚假残留
        var crRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woId,
            warehouseId = whFgId,
            locationId = locFgId,
            lotNo = "FG-2OP-LOT1",
            qty = 8m
        }));
        var crRaw = await crRes.Content.ReadAsStringAsync();
        crRes.StatusCode.Should().Be(HttpStatusCode.OK, crRaw);
        var crId = ReadLong(JsonSerializer.Deserialize<JsonElement>(crRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        var crAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/audit", token, new { }));
        crAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await crAuditRes.Content.ReadAsStringAsync());

        var wipSummaryRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{woId}/summary", token));
        wipSummaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var wipSummary = JsonSerializer.Deserialize<JsonElement>(await wipSummaryRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        wipSummary.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        wipSummary.GetProperty("totalWipQty").GetDecimal().Should().Be(0m);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balFinal = await db.Queryable<InvBalance>().Where(b => b.TenantId == tenantId && b.MaterialId == rmBfId && b.LotNo == "LOT-2OP-01").FirstAsync();
                balFinal.OnHand.Should().Be(62.2m);
            }
        }

        // 4. 反审核完工入库并撤销末序报工 -> 完整冲回至初始 100 库存与 0 WIP
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/unaudit", token))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{report20Id}/reverse", token, new { reason = "撤销末序报工" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balRestored = await db.Queryable<InvBalance>().Where(b => b.TenantId == tenantId && b.MaterialId == rmBfId && b.LotNo == "LOT-2OP-01").FirstAsync();
                balRestored.OnHand.Should().Be(100m);

                var woMatRestored = await db.Queryable<MesWorkOrderMaterial>().Where(m => m.Id == woMatBfId).FirstAsync();
                woMatRestored.BackflushQty.Should().Be(0m);

                var wipRestored = await db.Queryable<MesWipBalance>().Where(w => w.TenantId == tenantId && w.WorkOrderId == woId && w.MaterialId == rmBfId).FirstAsync();
                wipRestored.BackflushQty.Should().Be(0m);
                wipRestored.ScrapQty.Should().Be(0m);
                wipRestored.WipQty.Should().Be(0m);
            }
        }
    }
}
