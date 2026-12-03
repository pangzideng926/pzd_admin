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
using Admin.Server.Features.Inventory.Reports;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Stocktake;
using Admin.Server.Features.Warehouse.Stocktake.CycleCount;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// Wave 3 B2-03（循环盘点：ABC 分类、周期自动生单、差异阈值复盘）与 B2-04（库龄/呆滞/收发存汇总报表与导出）集成测试。
/// </summary>
public sealed class CycleCountAndReportsTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class CycleReportsAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public CycleReportsAppFactory()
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
                    services.AddCycleCountServices();
                    services.AddInventoryReportServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            StocktakeSchemaMigrator.InitializeTables(db);
            CycleCountSchemaMigrator.InitializeTables(db);
            await StocktakeSeeder.SeedAsync(db);
            await CycleCountSeeder.SeedAsync(db);
        }

        public Task DisposeAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

        public HttpClient CreateClient() => Factory.CreateClient();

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
        long Wh1Id,
        long Wh2Id,
        long Loc1Id,
        long Loc2Id,
        long Mat1Id,
        long Mat2Id,
        long Mat3Id,
        long Mat4Id);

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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123")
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
        var json = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions);
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage res)
    {
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        var envelope = JsonSerializer.Deserialize<ApiResult<T>>(raw, JsonOptions);
        envelope.Should().NotBeNull();
        envelope!.Data.Should().NotBeNull();
        return envelope.Data!;
    }

    private static long ReadId(string rawJson)
    {
        var el = JsonSerializer.Deserialize<JsonElement>(rawJson, JsonOptions).GetProperty("data").GetProperty("id");
        return el.ValueKind == JsonValueKind.Number
            ? el.GetInt64()
            : long.Parse(el.GetString()!, CultureInfo.InvariantCulture);
    }

    private static async Task<TestFixture> SeedMasterDataAsync(CycleReportsAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var adminUser = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var now = DateTime.UtcNow;
            var orgId = adminUser.OrgId;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..12],
                Name = "件",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH1-{Guid.NewGuid():N}"[..12],
                Name = "一号主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH2-{Guid.NewGuid():N}"[..12],
                Name = "二号备件仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { wh1, wh2 }).ExecuteCommandAsync();

            var loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = $"L1-{Guid.NewGuid():N}"[..10],
                Name = "一号仓A01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh2.Id,
                Code = $"L2-{Guid.NewGuid():N}"[..10],
                Name = "二号仓B01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { loc1, loc2 }).ExecuteCommandAsync();

            var mats = Enumerable.Range(1, 4).Select(idx => new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"CC-M{idx}-{Guid.NewGuid():N}"[..14],
                Name = $"循环测试物料{idx}",
                Spec = $"SPEC-{idx}",
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                ShelfLifeDays = idx == 1 ? 180 : null,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            }).ToArray();
            await db.Insertable(mats).ExecuteCommandAsync();

            return new TestFixture(
                tenant.Id, orgId, uom.Id,
                wh1.Id, wh2.Id, loc1.Id, loc2.Id,
                mats[0].Id, mats[1].Id, mats[2].Id, mats[3].Id);
        }
    }

    [Fact]
    public async Task CycleCountSeeder_IsIdempotent_AndSeedsMenusAndDefaultRules()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        // 重复播种应幂等无异常、无重复记录
        CycleCountSchemaMigrator.InitializeTables(db);
        await CycleCountSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var cycleMenus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Path == CycleCountSeeder.CycleCountMenuPath)
                .ToListAsync();
            cycleMenus.Should().ContainSingle();

            var reportMenus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Path == CycleCountSeeder.InventoryReportsMenuPath)
                .ToListAsync();
            reportMenus.Should().ContainSingle();

            var rules = await db.Queryable<WmsCycleCountRule>().Where(r => !r.IsDeleted).ToListAsync();
            rules.Select(r => r.AbcClass).Distinct().Should().Contain(["A", "B", "C"]);
        }
    }

    [Fact]
    public async Task CycleCount_AbcAutoRecalculate_FollowsPareto_AndPreservesManualOverride()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            // 先入库足够库存
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"abc-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IN-ABC-01",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 200m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 200m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat3Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 200m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat4Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 200m, LotNo = "L1" }
                ]
            });

            // 制造帕累托出库分布：Mat1=75 (75%), Mat2=15 (75~90%), Mat3=5 (90~95%), Mat4=5 (95~100%)
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = $"abc-out-{Guid.NewGuid():N}",
                SourcePage = "sal_outbound",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "OUT-ABC-01",
                ChangeType = InventoryChangeTypes.SalesOutbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 75m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 15m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat3Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 5m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat4Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 5m, LotNo = "L1" }
                ]
            });
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 触发自动计算
        var calcRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/abc/recalculate",
            token,
            new { warehouseId = fx.Wh1Id, lookbackDays = 90, metric = "qty" }));
        var calcData = await ReadDataAsync<RecalculateAbcResultDto>(calcRes);
        calcData.TotalEvaluated.Should().Be(4);
        calcData.ClassACount.Should().Be(1);
        calcData.ClassBCount.Should().Be(1);
        calcData.ClassCCount.Should().Be(2);

        // 查询并核对各物料分类
        var listRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/wms/cycle-count/abc?warehouseId={fx.Wh1Id}&pageSize=50",
            token));
        var listData = await ReadDataAsync<PagedResult<MaterialAbcDto>>(listRes);
        listData.Items.First(x => x.MaterialId == fx.Mat1Id).AbcClass.Should().Be("A");
        listData.Items.First(x => x.MaterialId == fx.Mat2Id).AbcClass.Should().Be("B");
        listData.Items.First(x => x.MaterialId == fx.Mat3Id).AbcClass.Should().Be("C");
        listData.Items.First(x => x.MaterialId == fx.Mat4Id).AbcClass.Should().Be("C");

        // 2. 手工覆盖 Mat4 为 A 类并设置自定义阈值
        var overrideRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            "/api/v1/wms/cycle-count/abc",
            token,
            new
            {
                materialId = fx.Mat4Id,
                warehouseId = fx.Wh1Id,
                abcClass = "A",
                cycleDays = 3,
                varianceThresholdQty = 1m,
                varianceThresholdPct = 0.01m,
                remark = "关键物料手工设为A类"
            }));
        var overrideDto = await ReadDataAsync<MaterialAbcDto>(overrideRes);
        overrideDto.AbcClass.Should().Be("A");
        overrideDto.CycleDays.Should().Be(3);
        overrideDto.AutoClassified.Should().BeFalse();

        // 3. 再次自动计算（OverwriteManual = false），应保留 Mat4 手工覆盖
        var recalc2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/abc/recalculate",
            token,
            new { warehouseId = fx.Wh1Id, lookbackDays = 90, overwriteManual = false }));
        var recalc2 = await ReadDataAsync<RecalculateAbcResultDto>(recalc2Res);
        recalc2.SkippedManualCount.Should().Be(1);

        var list2Res = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/wms/cycle-count/abc?warehouseId={fx.Wh1Id}&pageSize=50",
            token));
        var list2 = await ReadDataAsync<PagedResult<MaterialAbcDto>>(list2Res);
        var mat4After = list2.Items.First(x => x.MaterialId == fx.Mat4Id);
        mat4After.AbcClass.Should().Be("A");
        mat4After.AutoClassified.Should().BeFalse();
    }

    [Fact]
    public async Task CycleCount_GenerateDuePlans_IsCompatibleWithStkPlan_AndIdempotentSameDay()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"gen-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IN-GEN-01",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 50m, LotNo = "LOT-A" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 30m, LotNo = "LOT-B" }
                ]
            });
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        var today = DateTime.UtcNow.Date;

        // Mat1 到期（NextCountDate = yesterday）；Mat2 未到期（NextCountDate = today + 10）
        await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/wms/cycle-count/abc", token, new
        {
            materialId = fx.Mat1Id,
            warehouseId = fx.Wh1Id,
            abcClass = "A",
            cycleDays = 7,
            nextCountDate = today.AddDays(-1)
        }));

        await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/wms/cycle-count/abc", token, new
        {
            materialId = fx.Mat2Id,
            warehouseId = fx.Wh1Id,
            abcClass = "B",
            cycleDays = 30,
            nextCountDate = today.AddDays(10)
        }));

        // 1. 生成到期盘点计划
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/generate-due",
            token,
            new { warehouseId = fx.Wh1Id, asOfDate = today }));
        var genData = await ReadDataAsync<GenerateDueCycleCountResultDto>(genRes);
        genData.GeneratedCount.Should().Be(1);
        genData.TotalItemCount.Should().Be(1);
        genData.Plans.Should().ContainSingle();
        var planInfo = genData.Plans[0];
        planInfo.AlreadyGeneratedToday.Should().BeFalse();

        // 2. 验证生成的标准 stk_plan 可通过低代码单据 API 读取与流转
        var getPlanRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planInfo.PlanId}", token));
        var getPlanRaw = await getPlanRes.Content.ReadAsStringAsync();
        getPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, getPlanRaw);
        var planDoc = JsonSerializer.Deserialize<JsonElement>(getPlanRaw, JsonOptions).GetProperty("data");
        planDoc.GetProperty("doc_no").GetString().Should().Be(planInfo.PlanNo);
        planDoc.GetProperty("scope").GetString().Should().Be(StocktakeScopes.Partial);
        var linesEl = planDoc.GetProperty("lines");
        linesEl.GetArrayLength().Should().Be(1);
        long.Parse(linesEl[0].GetProperty("material_id").GetRawText().Trim('"')).Should().Be(fx.Mat1Id);

        // 验证确认 -> 审核标准流程兼容
        var confirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/status", token, new { ids = new[] { planInfo.PlanId }, to = 1 }));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmRes.Content.ReadAsStringAsync());
        var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/status", token, new { ids = new[] { planInfo.PlanId }, to = 2 }));
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditRes.Content.ReadAsStringAsync());

        // 3. 验证 Mat1 下次盘点日已推后、且运行日志已落库
        var abcRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/cycle-count/abc?warehouseId={fx.Wh1Id}", token));
        var abcList = await ReadDataAsync<PagedResult<MaterialAbcDto>>(abcRes);
        var mat1Abc = abcList.Items.First(x => x.MaterialId == fx.Mat1Id);
        mat1Abc.LastCountedAt.Should().NotBeNull();
        mat1Abc.NextCountDate!.Value.Date.Should().Be(today.AddDays(7));

        var logsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/cycle-count/run-logs?warehouseId={fx.Wh1Id}", token));
        var logs = await ReadDataAsync<PagedResult<CycleCountRunLogDto>>(logsRes);
        logs.Items.Should().Contain(l => l.GeneratedPlanId == planInfo.PlanId && l.ItemCount == 1);

        // 4. 同日再次调用应幂等跳过，不重复生单
        var genAgainRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/generate-due",
            token,
            new { warehouseId = fx.Wh1Id, asOfDate = today }));
        var genAgain = await ReadDataAsync<GenerateDueCycleCountResultDto>(genAgainRes);
        genAgain.GeneratedCount.Should().Be(0);
        genAgain.SkippedIdempotentCount.Should().Be(1);
        genAgain.Plans[0].PlanId.Should().Be(planInfo.PlanId);
        genAgain.Plans[0].AlreadyGeneratedToday.Should().BeTrue();
    }

    [Fact]
    public async Task CycleCount_EvaluateVariance_ExceedingThreshold_MarksDiffAndCreatesRecountTask()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"var-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IN-VAR-01",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 100m, LotNo = "L1" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 100m, LotNo = "L1" }
                ]
            });
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // Mat1 阈值：qty > 3 或 pct > 3%；Mat2 阈值：qty > 10 或 pct > 10%
        await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/wms/cycle-count/abc", token, new
        {
            materialId = fx.Mat1Id,
            warehouseId = fx.Wh1Id,
            abcClass = "A",
            cycleDays = 7,
            varianceThresholdQty = 3m,
            varianceThresholdPct = 0.03m
        }));
        await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/wms/cycle-count/abc", token, new
        {
            materialId = fx.Mat2Id,
            warehouseId = fx.Wh1Id,
            abcClass = "B",
            cycleDays = 30,
            varianceThresholdQty = 10m,
            varianceThresholdPct = 0.10m
        }));

        // 创建并审核标准盘点计划单
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}", token, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            location_ids_json = new[] { fx.Loc1Id.ToString(CultureInfo.InvariantCulture) },
            lines = new[]
            {
                new
                {
                    material_id = fx.Mat1Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "L1",
                    qty = 100m
                },
                new
                {
                    material_id = fx.Mat2Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "L1",
                    qty = 100m
                }
            }
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var planId = ReadId(createRaw);

        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/status", token, new { ids = new[] { planId }, to = 1 }));
        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/status", token, new { ids = new[] { planId }, to = 2 }));

        // 获取行 ID 并录入实盘数：Mat1 实盘 90（差异 10 > 3，超阈值）；Mat2 实盘 98（差异 2 <= 10，未超阈值）
        var planJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        var lines = planJson.GetProperty("lines").EnumerateArray().ToList();
        var line1 = lines.First(l => l.GetProperty("material_id").GetString() == fx.Mat1Id.ToString(CultureInfo.InvariantCulture));
        var line2 = lines.First(l => l.GetProperty("material_id").GetString() == fx.Mat2Id.ToString(CultureInfo.InvariantCulture));

        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}", token, new
        {
            version = planJson.GetProperty("version").GetInt32(),
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            lines = new[]
            {
                new
                {
                    id = line1.GetProperty("id").GetString(),
                    material_id = fx.Mat1Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "L1",
                    qty = 100m,
                    first_count_qty = 90m
                },
                new
                {
                    id = line2.GetProperty("id").GetString(),
                    material_id = fx.Mat2Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "L1",
                    qty = 100m,
                    first_count_qty = 98m
                }
            }
        }));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());

        // 提交盘点（生成差异单）
        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}/actions/execute", token, new { }));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());

        // 调用循环盘点差异阈值复盘评估
        var evalRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/wms/cycle-count/evaluate-variance/{planId}",
            token,
            new { }));
        var evalData = await ReadDataAsync<CycleCountVarianceEvalResultDto>(evalRes);
        evalData.ExceededCount.Should().Be(1);
        evalData.RecountRequired.Should().BeTrue();
        evalData.CreatedTaskId.Should().NotBeNull();
        evalData.Lines.First(l => l.MaterialId == fx.Mat1Id).NeedsRecount.Should().BeTrue();
        evalData.Lines.First(l => l.MaterialId == fx.Mat2Id).NeedsRecount.Should().BeFalse();

        // 验证 SysTask 任务中心已创建复盘待办且重复评估幂等复用
        var eval2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/wms/cycle-count/evaluate-variance/{planId}",
            token,
            new { }));
        var eval2Data = await ReadDataAsync<CycleCountVarianceEvalResultDto>(eval2Res);
        eval2Data.CreatedTaskId.Should().Be(evalData.CreatedTaskId);

        await using var scope2 = app.Factory.Services.CreateAsyncScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db2.WithoutTenantFilter())
        using (db2.WithoutDataScopeFilter())
        {
            var task = await db2.Queryable<SysTask>().Where(t => t.Id == evalData.CreatedTaskId!.Value).FirstAsync();
            task.Should().NotBeNull();
            task!.Type.Should().Be(CycleCountTaskTypes.VarianceRecount);
            task.SourceId.Should().Be(planId);

            var diffHeader = await db2.Queryable<WmsStkDiffHeader>().Where(d => d.StocktakeId == planId).FirstAsync();
            diffHeader.Should().NotBeNull();
            diffHeader!.HasRecountRequired.Should().BeTrue();

            var diffLines = await db2.Queryable<WmsStkDiffLine>().Where(l => l.HeaderId == diffHeader.Id).ToListAsync();
            diffLines.First(l => l.MaterialId == fx.Mat1Id).RecountRequired.Should().BeTrue();
            diffLines.First(l => l.MaterialId == fx.Mat2Id).RecountRequired.Should().BeFalse();
        }
    }

    [Fact]
    public async Task InventoryReports_AgingAndSluggish_ComputeAccurateBucketsInactiveDaysAndExportXlsx()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        var today = DateTime.UtcNow.Date;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            // 入库 4 批库存
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"rep-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IN-REP-01",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 10m, LotNo = "AGE-10" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 20m, LotNo = "AGE-45" },
                    new() { MaterialId = fx.Mat3Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 30m, LotNo = "AGE-75" },
                    new() { MaterialId = fx.Mat4Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 45m, LotNo = "AGE-120" }
                ]
            });

            // 仅对 Mat2（AGE-45）在 15 天前做一次出库（剩余 15），对 Mat4 在 100 天前做一次出库（剩余 40），Mat3 从未出库（75天）
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = $"rep-out-{Guid.NewGuid():N}",
                SourcePage = "sal_outbound",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "OUT-REP-01",
                ChangeType = InventoryChangeTypes.SalesOutbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 5m, LotNo = "AGE-45" },
                    new() { MaterialId = fx.Mat4Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 5m, LotNo = "AGE-120" }
                ]
            });

            // 回写精确 FirstInDate 与历史出库 OccurredAt 以便断言分桶与呆滞天数
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<InvBalance>().SetColumns(b => new InvBalance { FirstInDate = today.AddDays(-10), ExpireDate = today.AddDays(50) })
                    .Where(b => b.TenantId == fx.TenantId && b.LotNo == "AGE-10").ExecuteCommandAsync();
                await db.Updateable<InvBalance>().SetColumns(b => new InvBalance { FirstInDate = today.AddDays(-45) })
                    .Where(b => b.TenantId == fx.TenantId && b.LotNo == "AGE-45").ExecuteCommandAsync();
                await db.Updateable<InvBalance>().SetColumns(b => new InvBalance { FirstInDate = today.AddDays(-75) })
                    .Where(b => b.TenantId == fx.TenantId && b.LotNo == "AGE-75").ExecuteCommandAsync();
                await db.Updateable<InvBalance>().SetColumns(b => new InvBalance { FirstInDate = today.AddDays(-120) })
                    .Where(b => b.TenantId == fx.TenantId && b.LotNo == "AGE-120").ExecuteCommandAsync();

                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-15) })
                    .Where(l => l.TenantId == fx.TenantId && l.Direction == InventoryDirections.Out && l.LotNo == "AGE-45").ExecuteCommandAsync();
                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-100) })
                    .Where(l => l.TenantId == fx.TenantId && l.Direction == InventoryDirections.Out && l.LotNo == "AGE-120").ExecuteCommandAsync();
            }
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 库龄分析报表
        var agingRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/aging?warehouseId={fx.Wh1Id}&asOfDate={today:yyyy-MM-dd}",
            token));
        var aging = await ReadDataAsync<InventoryAgingReportDto>(agingRes);
        aging.Total.Should().Be(4);
        aging.Summary.TotalOnHand.Should().Be(95m); // 10 + 15 + 30 + 40
        aging.Summary.Buckets.First(b => b.BucketCode == "0-30").OnHandQty.Should().Be(10m);
        aging.Summary.Buckets.First(b => b.BucketCode == "31-60").OnHandQty.Should().Be(15m);
        aging.Summary.Buckets.First(b => b.BucketCode == "61-90").OnHandQty.Should().Be(30m);
        aging.Summary.Buckets.First(b => b.BucketCode == "90+").OnHandQty.Should().Be(40m);
        aging.Items.First(i => i.LotNo == "AGE-10").RemainingShelfLifeDays.Should().Be(50);

        // 导出库龄 .xlsx 验证可解析
        var agingExportRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/aging/export?warehouseId={fx.Wh1Id}&asOfDate={today:yyyy-MM-dd}",
            token));
        agingExportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        agingExportRes.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using (var ms = new MemoryStream(await agingExportRes.Content.ReadAsByteArrayAsync()))
        {
            var rows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            rows.Should().HaveCount(4);
            rows.Select(r => Convert.ToString(r["批次号"])).Should().Contain(["AGE-10", "AGE-45", "AGE-75", "AGE-120"]);
        }

        // 2. 呆滞库存报表（inactiveDays=90：仅 AGE-120 最后出库100天前满足；AGE-75 75天不满90；AGE-45 15天前有出库）
        var slug90Res = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/sluggish?warehouseId={fx.Wh1Id}&inactiveDays=90&asOfDate={today:yyyy-MM-dd}",
            token));
        var slug90 = await ReadDataAsync<InventorySluggishReportDto>(slug90Res);
        slug90.Total.Should().Be(1);
        slug90.Items[0].LotNo.Should().Be("AGE-120");
        slug90.Items[0].SluggishDays.Should().Be(100);

        // inactiveDays=60：AGE-120(100天) 与 AGE-75(75天且从未出库) 均应入榜
        var slug60Res = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/sluggish?warehouseId={fx.Wh1Id}&inactiveDays=60&asOfDate={today:yyyy-MM-dd}",
            token));
        var slug60 = await ReadDataAsync<InventorySluggishReportDto>(slug60Res);
        slug60.Total.Should().Be(2);
        slug60.Items.Select(x => x.LotNo).Should().BeEquivalentTo(["AGE-120", "AGE-75"]);

        var slugExportRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/sluggish/export?warehouseId={fx.Wh1Id}&inactiveDays=60&asOfDate={today:yyyy-MM-dd}",
            token));
        slugExportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var ms = new MemoryStream(await slugExportRes.Content.ReadAsByteArrayAsync()))
        {
            var rows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            rows.Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task InventoryReports_InOutBalance_ReconcilesOpeningInOutClosingWithBalanceAndLedger()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        var today = DateTime.UtcNow.Date;
        var periodStart = today.AddDays(-10);
        var periodEnd = today.AddDays(-2);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            // 期初前入库 100（OccurredAt = today - 20d）
            var inPre = await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"iob-pre-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IOB-PRE",
                ChangeType = InventoryChangeTypes.OpeningInbound,
                Lines = [new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 100m, LotNo = "L1" }]
            });

            // 期间入库 40（OccurredAt = today - 5d）
            var inMid = await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"iob-mid-in-{Guid.NewGuid():N}",
                SourcePage = "pur_inbound",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IOB-MID-IN",
                ChangeType = InventoryChangeTypes.PurchaseInbound,
                Lines = [new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 40m, LotNo = "L1" }]
            });

            // 期间出库 25（OccurredAt = today - 3d）
            var outMid = await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = $"iob-mid-out-{Guid.NewGuid():N}",
                SourcePage = "sal_outbound",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IOB-MID-OUT",
                ChangeType = InventoryChangeTypes.SalesOutbound,
                Lines = [new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 25m, LotNo = "L1" }]
            });

            // 期末后入库 15（OccurredAt = today - 1d，即当前实时在库 = 100 + 40 - 25 + 15 = 130）
            var inPost = await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"iob-post-{Guid.NewGuid():N}",
                SourcePage = "pur_inbound",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IOB-POST",
                ChangeType = InventoryChangeTypes.PurchaseInbound,
                Lines = [new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 15m, LotNo = "L1" }]
            });

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-20) })
                    .Where(l => l.PostingId == inPre.PostingId).ExecuteCommandAsync();
                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-5) })
                    .Where(l => l.PostingId == inMid.PostingId).ExecuteCommandAsync();
                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-3) })
                    .Where(l => l.PostingId == outMid.PostingId).ExecuteCommandAsync();
                await db.Updateable<InvLedger>().SetColumns(l => new InvLedger { OccurredAt = today.AddDays(-1) })
                    .Where(l => l.PostingId == inPost.PostingId).ExecuteCommandAsync();
            }
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 查询历史区间 [today-10, today-2]
        var res1 = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/in-out-balance?warehouseId={fx.Wh1Id}&startDate={periodStart:yyyy-MM-dd}&endDate={periodEnd:yyyy-MM-dd}",
            token));
        var report1 = await ReadDataAsync<InventoryInOutBalanceReportDto>(res1);
        report1.Items.Should().ContainSingle();
        var row1 = report1.Items[0];
        row1.OpeningQty.Should().Be(100m);
        row1.InQty.Should().Be(40m);
        row1.OutQty.Should().Be(25m);
        row1.ClosingQty.Should().Be(115m);
        (row1.OpeningQty + row1.InQty - row1.OutQty).Should().Be(row1.ClosingQty);

        // 查询截至今日 [today-10, today]，期末应严格等于实时 InvBalance.OnHand (130)
        var res2 = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/in-out-balance?warehouseId={fx.Wh1Id}&startDate={periodStart:yyyy-MM-dd}&endDate={today:yyyy-MM-dd}",
            token));
        var report2 = await ReadDataAsync<InventoryInOutBalanceReportDto>(res2);
        report2.Items[0].OpeningQty.Should().Be(100m);
        report2.Items[0].InQty.Should().Be(55m);
        report2.Items[0].OutQty.Should().Be(25m);
        report2.Items[0].ClosingQty.Should().Be(130m);

        // 导出 .xlsx 验证
        var expRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/reports/in-out-balance/export?warehouseId={fx.Wh1Id}&startDate={periodStart:yyyy-MM-dd}&endDate={periodEnd:yyyy-MM-dd}",
            token));
        expRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var ms = new MemoryStream(await expRes.Content.ReadAsByteArrayAsync()))
        {
            var rows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            rows.Should().ContainSingle();
            Convert.ToDecimal(rows[0]["期初结存"], CultureInfo.InvariantCulture).Should().Be(100m);
            Convert.ToDecimal(rows[0]["期间入库"], CultureInfo.InvariantCulture).Should().Be(40m);
            Convert.ToDecimal(rows[0]["期间出库"], CultureInfo.InvariantCulture).Should().Be(25m);
            Convert.ToDecimal(rows[0]["期末结存"], CultureInfo.InvariantCulture).Should().Be(115m);
        }
    }

    [Fact]
    public async Task CycleCountAndReports_EnforceWarehouseDataScopeIsolation()
    {
        using var app = new CycleReportsAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = sp.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"scope-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "IN-SCOPE-01",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new() { MaterialId = fx.Mat1Id, WarehouseId = fx.Wh1Id, LocationId = fx.Loc1Id, Qty = 10m, LotNo = "S1" },
                    new() { MaterialId = fx.Mat2Id, WarehouseId = fx.Wh2Id, LocationId = fx.Loc2Id, Qty = 20m, LotNo = "S2" }
                ]
            });
        }

        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        List<long> permMenuIds;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                permMenuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted
                             && (m.Path == CycleCountSeeder.CycleCountMenuPath
                                 || m.Path == CycleCountSeeder.InventoryReportsMenuPath
                                 || m.PermissionCode == CycleCountPermissions.Select
                                 || m.PermissionCode == CycleCountPermissions.Update
                                 || m.PermissionCode == CycleCountPermissions.Generate
                                 || m.PermissionCode == CycleCountSeeder.ReportSelectPermission
                                 || m.PermissionCode == CycleCountSeeder.ReportExportPermission))
                    .Select(m => m.Id)
                    .ToListAsync();
            }
        }

        var roleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/roles", adminToken, new
        {
            name = "一号仓盘点报表员",
            code = $"wh1_operator_{Guid.NewGuid():N}"[..18],
            dataScope = DataScopeType.All,
            sort = 10,
            status = 1,
            menuIds = permMenuIds
        }));
        var roleRaw = await roleRes.Content.ReadAsStringAsync();
        roleRes.StatusCode.Should().Be(HttpStatusCode.OK, roleRaw);
        var roleId = ReadId(roleRaw);

        var account = $"wh1_user_{Guid.NewGuid():N}"[..14];
        var userRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/users", adminToken, new
        {
            orgId = fx.OrgId,
            account,
            password = "Wh1User@123",
            name = "一号仓操作员",
            status = 1,
            roleIds = new[] { roleId },
            warehouseIds = new[] { fx.Wh1Id }
        }));
        userRes.StatusCode.Should().Be(HttpStatusCode.OK, await userRes.Content.ReadAsStringAsync());

        var wh1Token = await LoginAsync(client, account, "Wh1User@123");

        // 1. 库龄与收发存报表仅可见一号仓，禁止查二号仓
        var agingRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/reports/aging", wh1Token));
        var aging = await ReadDataAsync<InventoryAgingReportDto>(agingRes);
        aging.Items.Should().OnlyContain(x => x.WarehouseId == fx.Wh1Id);

        var forbiddenAging = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/reports/aging?warehouseId={fx.Wh2Id}", wh1Token));
        forbiddenAging.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var iobRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/reports/in-out-balance", wh1Token));
        var iob = await ReadDataAsync<InventoryInOutBalanceReportDto>(iobRes);
        iob.Items.Should().OnlyContain(x => x.WarehouseId == fx.Wh1Id);

        // 2. 循环盘点生单禁止指定二号仓，不传仓时仅生成一号仓盘点计划
        var forbiddenGen = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/generate-due",
            wh1Token,
            new { warehouseId = fx.Wh2Id }));
        forbiddenGen.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/wms/cycle-count/generate-due",
            wh1Token,
            new { }));
        var genData = await ReadDataAsync<GenerateDueCycleCountResultDto>(genRes);
        genData.Plans.Should().OnlyContain(p => p.WarehouseId == fx.Wh1Id);
    }
}
