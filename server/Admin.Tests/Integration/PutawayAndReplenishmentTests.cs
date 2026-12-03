using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S2 上架策略推荐与留痕（B2-01）、最小最大补货规则/任务/PDA 移库（B2-02）全链路集成测试。
/// </summary>
public sealed class PutawayAndReplenishmentTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class PutawayReplenishAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public PutawayReplenishAppFactory()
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
                    services.AddInventoryServices();
                    services.AddPutawayReplenishServices();
                    services.AddPdaServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            InventorySchemaMigrator.InitializeTables(db);
            await InventorySeeder.SeedAsync(db);
            PutawayReplenishSchemaMigrator.InitializeTables(db);
            await PutawayReplenishSeeder.SeedAsync(db);

            var synchronizer = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await synchronizer.SyncAsync();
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

    private sealed record MasterFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long UomId,
        long Wh1Id,
        long Wh2Id,
        long StageLocId,
        long LocA1Id,
        long LocA2Id,
        long LocPick1Id,
        long LocBulk1Id,
        long LocBulk2Id,
        long LocWh2Id,
        long CatRawId,
        long CatFgId,
        long ContainerPalletId,
        long MatRawId,
        long MatOtherId,
        long MatFgId);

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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123",
        string clientType = "web")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = clientType
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static long ReadLong(JsonElement el)
        => el.ValueKind == JsonValueKind.Number
            ? el.GetInt64()
            : long.Parse(el.GetString()!, CultureInfo.InvariantCulture);

    private static async Task<MasterFixture> SeedMasterFixtureAsync(PutawayReplenishAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..14],
                Name = "件",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var catRaw = new MdMaterialCategory
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                ParentId = 0,
                Code = $"CAT-RAW-{Guid.NewGuid():N}"[..14],
                Name = "原料分类",
                TreePath = "/",
                Sort = 1,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var catFg = new MdMaterialCategory
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                ParentId = 0,
                Code = $"CAT-FG-{Guid.NewGuid():N}"[..14],
                Name = "成品分类",
                TreePath = "/",
                Sort = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterialCategory> { catRaw, catFg }).ExecuteCommandAsync();

            var palletType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"PLT-{Guid.NewGuid():N}"[..12],
                Name = "标准木托盘",
                Kind = ContainerKinds.Pallet,
                CapacityMode = ContainerCapacityModes.Qty,
                Capacity = 100m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(palletType).ExecuteCommandAsync();

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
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
                OrgId = adminUser.OrgId,
                Code = $"WH2-{Guid.NewGuid():N}"[..12],
                Name = "二号隔离仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

            var stageLoc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "STAGE",
                Code = "STAGE-01",
                Name = "收货暂存位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locA1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "A",
                Code = "A-01-01",
                Name = "A区01位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locA2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "A",
                Code = "A-01-02",
                Name = "A区02位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locPick1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "PICK",
                Code = "PICK-01",
                Name = "拣货位01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locBulk1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "BULK",
                Code = "BULK-01",
                Name = "存储位01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locBulk2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Zone = "BULK",
                Code = "BULK-02",
                Name = "存储位02",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locWh2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh2.Id,
                Zone = "C",
                Code = "C-01-01",
                Name = "二号仓01位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation>
            {
                stageLoc, locA1, locA2, locPick1, locBulk1, locBulk2, locWh2
            }).ExecuteCommandAsync();

            var matRaw = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"RAW-{Guid.NewGuid():N}"[..14],
                Name = "原料铝材",
                CategoryId = catRaw.Id,
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = locA2.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matOther = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"OTH-{Guid.NewGuid():N}"[..14],
                Name = "异类铜材",
                CategoryId = catRaw.Id,
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = locA1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matFg = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"FG-{Guid.NewGuid():N}"[..14],
                Name = "成品外壳",
                CategoryId = catFg.Id,
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = locPick1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matRaw, matOther, matFg }).ExecuteCommandAsync();

            return new MasterFixture(
                tenant.Id,
                adminUser.OrgId,
                adminUser.Id,
                uom.Id,
                wh1.Id,
                wh2.Id,
                stageLoc.Id,
                locA1.Id,
                locA2.Id,
                locPick1.Id,
                locBulk1.Id,
                locBulk2.Id,
                locWh2.Id,
                catRaw.Id,
                catFg.Id,
                palletType.Id,
                matRaw.Id,
                matOther.Id,
                matFg.Id);
        }
    }

    private static async Task InboundAsync(
        PutawayReplenishAppFactory app,
        MasterFixture fx,
        long warehouseId,
        long locationId,
        long materialId,
        string lotNo,
        decimal qty,
        DateTime? occurredAt = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

        using (tenantCtx.Change(fx.TenantId))
        {
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"pr-in-{Guid.NewGuid():N}",
                SourcePage = "putaway_replenish_seed",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "PR-SEED-IN",
                Action = "inbound",
                OccurredAt = occurredAt,
                Commands =
                [
                    PostingCommand.In(
                        new InventoryDimensionKey(materialId, warehouseId, locationId, lotNo),
                        qty,
                        InventoryChangeTypes.OtherInbound)
                ]
            });
        }
    }

    [Fact]
    public async Task PutawayStrategy_ShouldMatchByCategoryContainerZone_AvoidMixedMaterial_AndLogOverrideMove()
    {
        using var app = new PutawayReplenishAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        // 1. A-01-01 已有异物料 MatOther（20），STAGE-01 有待上架 MatRaw（30）
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.MatOtherId, "LOT-X", 20m);
        await InboundAsync(app, fx, fx.Wh1Id, fx.StageLocId, fx.MatRawId, "LOT-R1", 30m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 2. 创建上架规则（按原料分类 + 托盘容器类型 + 目标库区 A + 禁止混放不同物料 + 禁止混批）
        var createRuleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/putaway/rules", token, new
        {
            ruleCode = "PA-RAW-PALLET-A",
            ruleName = "原料托盘上架A区",
            priority = 5,
            warehouseId = fx.Wh1Id,
            materialCategoryId = fx.CatRawId,
            containerTypeId = fx.ContainerPalletId,
            targetZone = "A",
            allowMixedMaterial = false,
            allowMixedLot = false,
            maxCapacityQty = 100m,
            enabled = true
        }));
        createRuleRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRuleRes.Content.ReadAsStringAsync());
        var ruleId = ReadLong((await createRuleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        // 3. 请求上架推荐：A-01-01 因已有异物料 MatOther 被不混放规则避开，应推荐 A-01-02
        var recRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/putaway/recommend", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            lotNo = "LOT-R1",
            qty = 30m,
            containerTypeId = fx.ContainerPalletId,
            excludeLocationId = fx.StageLocId
        }));
        recRes.StatusCode.Should().Be(HttpStatusCode.OK, await recRes.Content.ReadAsStringAsync());
        var recData = (await recRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ReadLong(recData.GetProperty("matchedRuleId")).Should().Be(ruleId);
        recData.GetProperty("matchType").GetString().Should().Be("rule");
        ReadLong(recData.GetProperty("recommendedLocationId")).Should().Be(fx.LocA2Id);
        recData.GetProperty("recommendedLocationCode").GetString().Should().Be("A-01-02");

        // 未命中任何规则的物料 MatFg 应回退物料默认库位 (LocPick1Id)
        var fallbackRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/putaway/recommend", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatFgId,
            qty = 10m
        }));
        fallbackRes.StatusCode.Should().Be(HttpStatusCode.OK, await fallbackRes.Content.ReadAsStringAsync());
        var fallbackData = (await fallbackRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        fallbackData.GetProperty("matchType").GetString().Should().Be("material_default");
        ReadLong(fallbackData.GetProperty("recommendedLocationId")).Should().Be(fx.LocPick1Id);

        // 4. 操作员在 PDA 覆盖推荐库位（将 A-01-02 覆盖为 BULK-01）并从 STAGE-01 移库上架 30
        var idempKey = $"pda-put-{Guid.NewGuid():N}";
        var confirmRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/putaway/confirm", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            lotNo = "LOT-R1",
            qty = 30m,
            fromLocationId = fx.StageLocId,
            matchedRuleId = ruleId,
            recommendedLocationId = fx.LocA2Id,
            recommendedLocationCode = "A-01-02",
            actualLocationId = fx.LocBulk1Id,
            actualLocationCode = "BULK-01",
            overrideReason = "A区通道临时检修",
            sourcePage = "pda_putaway",
            sourceNo = "RCV-001"
        }, idempotencyKey: idempKey));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmRes.Content.ReadAsStringAsync());
        var confirmData = (await confirmRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        confirmData.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var logObj = confirmData.GetProperty("data").GetProperty("log");
        logObj.GetProperty("isOverridden").GetBoolean().Should().BeTrue();
        logObj.GetProperty("overrideReason").GetString().Should().Be("A区通道临时检修");
        logObj.GetProperty("recommendedLocationCode").GetString().Should().Be("A-01-02");
        logObj.GetProperty("actualLocationCode").GetString().Should().Be("BULK-01");
        confirmData.GetProperty("data").GetProperty("postingId").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 重复提交相同 Idempotency-Key 应幂等重放不重复移库
        var replayRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/putaway/confirm", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            lotNo = "LOT-R1",
            qty = 30m,
            fromLocationId = fx.StageLocId,
            actualLocationId = fx.LocBulk1Id
        }, idempotencyKey: idempKey));
        replayRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replayRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 验证 wms_putaway_log 查询与库存移动（STAGE-01 归零，BULK-01 增加到 30）
        var logsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/putaway/logs?isOverridden=true&warehouseId={fx.Wh1Id}", token));
        logsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var logsItems = (await logsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        logsItems.Should().ContainSingle(l => l.GetProperty("overrideReason").GetString() == "A区通道临时检修");

        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MatRawId}", token));
        var balances = (await balRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balances.Where(b => ReadLong(b.GetProperty("locationId")) == fx.StageLocId).Sum(b => b.GetProperty("onHand").GetDecimal()).Should().Be(0m);
        balances.Where(b => ReadLong(b.GetProperty("locationId")) == fx.LocBulk1Id).Sum(b => b.GetProperty("onHand").GetDecimal()).Should().Be(30m);
    }

    [Fact]
    public async Task PutawayStrategy_NoMixedMaterialRule_ShouldNotBeBypassedByMaterialDefault()
    {
        using var app = new PutawayReplenishAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        // 1. 将 MatRaw 默认库位设置为 LocA1Id（A-01-01），并在 A-01-01 放入异物料 MatOther（复现 QA #89）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<MdMaterial>()
                    .SetColumns(m => new MdMaterial { DefaultWarehouseId = fx.Wh1Id, DefaultLocationId = fx.LocA1Id })
                    .Where(m => m.Id == fx.MatRawId)
                    .ExecuteCommandAsync();
            }
        }
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.MatOtherId, "LOT-OTHER", 10m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 2. 配置针对 MatRaw 的上架规则 QA-PA-RM4（目标 A-01-01，AllowMixedMaterial = false）
        var ruleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/putaway/rules", token, new
        {
            ruleCode = $"QA-PA-RM4-{Guid.NewGuid():N}"[..16],
            ruleName = "原料禁混放规则",
            priority = 1,
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            targetLocationId = fx.LocA1Id,
            allowMixedMaterial = false,
            allowMixedLot = true,
            enabled = true
        }));
        ruleRes.StatusCode.Should().Be(HttpStatusCode.OK, await ruleRes.Content.ReadAsStringAsync());

        // 3. 请求推荐：A-01-01 已被异物料占用，绝不能通过 material_default 绕回 A-01-01，应推荐同仓同区空闲库位 A-01-02
        var recRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/putaway/recommend", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            lotNo = "LOT-R9",
            qty = 10m,
            excludeLocationId = fx.StageLocId
        }));
        var recRaw = await recRes.Content.ReadAsStringAsync();
        recRes.StatusCode.Should().Be(HttpStatusCode.OK, recRaw);
        var recData = JsonSerializer.Deserialize<JsonElement>(recRaw, JsonOptions).GetProperty("data");
        ReadLong(recData.GetProperty("recommendedLocationId")).Should().Be(fx.LocA2Id);
        recData.GetProperty("recommendedLocationCode").GetString().Should().Be("A-01-02");

        // 4. 若全仓剩余可用库位全部被异物料占用，应明确返回 422 提示无满足禁混放策略的可用库位
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA2Id, fx.MatOtherId, "LOT-OTHER", 5m);
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocPick1Id, fx.MatOtherId, "LOT-OTHER", 5m);
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocBulk1Id, fx.MatOtherId, "LOT-OTHER", 5m);
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocBulk2Id, fx.MatOtherId, "LOT-OTHER", 5m);

        var blockedRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/putaway/recommend", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            lotNo = "LOT-R9",
            qty = 10m,
            excludeLocationId = fx.StageLocId
        }));
        blockedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Replenishment_ScanIdempotent_AndPdaExecute_ShouldPostMoveLedgersAndConserveStock()
    {
        using var app = new PutawayReplenishAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        // 1. 拣货位 PICK-01 只有 5 (< MinQty 10)；存储位 BULK-01 (较早) 50，BULK-02 (较晚) 40
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocPick1Id, fx.MatRawId, "LOT-1", 5m, DateTime.UtcNow.AddDays(-5));
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocBulk1Id, fx.MatRawId, "LOT-1", 50m, DateTime.UtcNow.AddDays(-3));
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocBulk2Id, fx.MatRawId, "LOT-2", 40m, DateTime.UtcNow.AddDays(-1));

        using var client = app.CreateClient();
        var token = await LoginAsync(client, clientType: "app");

        // 2. 配置最小最大补货规则（SourceLocationId=null 自动按 FIFO 从存储位选取，Min=10, Max=45 -> 需补 40）
        var ruleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/replenishment/rules", token, new
        {
            warehouseId = fx.Wh1Id,
            materialId = fx.MatRawId,
            pickLocationId = fx.LocPick1Id,
            minQty = 10m,
            maxQty = 45m,
            enabled = true
        }));
        ruleRes.StatusCode.Should().Be(HttpStatusCode.OK, await ruleRes.Content.ReadAsStringAsync());

        // 3. 首次扫描生成补货任务 -> 应生成 1 张任务，从 FIFO 最早存储位 BULK-01 补 40 至 PICK-01
        var scan1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/replenishment/scan", token, new { warehouseId = fx.Wh1Id }));
        scan1Res.StatusCode.Should().Be(HttpStatusCode.OK, await scan1Res.Content.ReadAsStringAsync());
        var scan1Data = (await scan1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scan1Data.GetProperty("generatedCount").GetInt32().Should().Be(1);
        var taskObj = scan1Data.GetProperty("tasks")[0];
        var taskId = ReadLong(taskObj.GetProperty("id"));
        ReadLong(taskObj.GetProperty("fromLocationId")).Should().Be(fx.LocBulk1Id);
        ReadLong(taskObj.GetProperty("toLocationId")).Should().Be(fx.LocPick1Id);
        taskObj.GetProperty("planQty").GetDecimal().Should().Be(40m);
        taskObj.GetProperty("status").GetString().Should().Be("Open");

        // 4. 重复扫描同一低库存规则 -> 幂等跳过，不重复生单
        var scan2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/replenishment/scan", token, new { warehouseId = fx.Wh1Id }));
        scan2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var scan2Data = (await scan2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scan2Data.GetProperty("generatedCount").GetInt32().Should().Be(0);
        scan2Data.GetProperty("skippedExistingTaskCount").GetInt32().Should().Be(1);

        // 5. PDA 获取待补货任务列表
        var todosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/replenishment/todos", token));
        todosRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var todoItems = (await todosRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        todoItems.Should().ContainSingle(x => ReadLong(x.GetProperty("id")) == taskId);

        // 缺少 Idempotency-Key 应返回 400
        var noKeyRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/replenishment/{taskId}/execute", token, new
        {
            fromLocationCode = "BULK-01",
            toLocationCode = "PICK-01",
            qty = 40m
        }));
        noKeyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 6. PDA 扫码确认执行补货移库过账，并验证幂等重放
        var execKey = $"pda-rep-{Guid.NewGuid():N}";
        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/replenishment/{taskId}/execute", token, new
        {
            fromLocationCode = "BULK-01",
            toLocationCode = "PICK-01",
            qty = 40m
        }, idempotencyKey: execKey));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());
        var execPayload = (await execRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        execPayload.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var completedTask = execPayload.GetProperty("data");
        completedTask.GetProperty("status").GetString().Should().Be("Completed");
        completedTask.GetProperty("actualQty").GetDecimal().Should().Be(40m);
        var postingId = ReadLong(completedTask.GetProperty("movePostingId"));
        postingId.Should().BeGreaterThan(0);

        // 相同 Idempotency-Key 幂等重放
        var execReplay = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/replenishment/{taskId}/execute", token, new
        {
            fromLocationCode = "BULK-01",
            toLocationCode = "PICK-01",
            qty = 40m
        }, idempotencyKey: execKey));
        execReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await execReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 7. 校验库存守恒（BULK-01: 50->10, PICK-01: 5->45）且生成标准 MoveOut / MoveIn 流水
        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MatRawId}", token));
        var balances = (await balRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balances.Where(b => ReadLong(b.GetProperty("locationId")) == fx.LocBulk1Id).Sum(b => b.GetProperty("onHand").GetDecimal()).Should().Be(10m);
        balances.Where(b => ReadLong(b.GetProperty("locationId")) == fx.LocPick1Id).Sum(b => b.GetProperty("onHand").GetDecimal()).Should().Be(45m);
        balances.Sum(b => b.GetProperty("onHand").GetDecimal()).Should().Be(95m);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var ledgers = await db.Queryable<InvLedger>()
                .Where(l => l.PostingId == postingId)
                .ToListAsync();
            ledgers.Should().HaveCount(2);
            ledgers.Should().ContainSingle(l =>
                l.LocationId == fx.LocBulk1Id
                && l.Direction == InventoryDirections.Out
                && l.ChangeType == InventoryChangeTypes.MoveOut
                && l.Qty == 40m);
            ledgers.Should().ContainSingle(l =>
                l.LocationId == fx.LocPick1Id
                && l.Direction == InventoryDirections.In
                && l.ChangeType == InventoryChangeTypes.MoveIn
                && l.Qty == 40m);
        }
    }

    [Fact]
    public async Task WarehouseDataScope_AndSeederMenus_ShouldEnforce403OnUnauthorizedWarehouse()
    {
        using var app = new PutawayReplenishAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        await InboundAsync(app, fx, fx.Wh2Id, fx.LocWh2Id, fx.MatRawId, "LOT-W2", 20m);

        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 验证 PutawayReplenishSeeder 已幂等播种菜单
        List<long> menuIds;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var seededMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && (
                        m.Path == PutawayReplenishSeeder.PutawayMenuPath
                        || m.Path == PutawayReplenishSeeder.ReplenishMenuPath
                        || m.Path == "/work/putaway-replenish"))
                    .ToListAsync();
                seededMenus.Should().HaveCount(3);

                menuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && (
                        m.Path == "/wms"
                        || m.Path == PutawayReplenishSeeder.PutawayMenuPath
                        || m.Path == PutawayReplenishSeeder.ReplenishMenuPath
                        || (m.PermissionCode != null && (m.PermissionCode.StartsWith("wms:putaway:") || m.PermissionCode.StartsWith("wms:replenish:")))))
                    .Select(m => m.Id)
                    .ToListAsync();
            }
        }

        // 在二号仓创建补货规则
        var wh2RuleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/replenishment/rules", adminToken, new
        {
            warehouseId = fx.Wh2Id,
            materialId = fx.MatRawId,
            pickLocationId = fx.LocWh2Id,
            minQty = 50m,
            maxQty = 100m,
            enabled = true
        }));
        wh2RuleRes.StatusCode.Should().Be(HttpStatusCode.OK, await wh2RuleRes.Content.ReadAsStringAsync());

        // 创建仅授权一号仓的库管员
        var roleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/roles", adminToken, new
        {
            name = "一号仓上架补货员",
            code = $"wh1_pr_{Guid.NewGuid():N}"[..16],
            dataScope = DataScopeType.All,
            sort = 11,
            status = 1,
            menuIds
        }));
        roleRes.StatusCode.Should().Be(HttpStatusCode.OK, await roleRes.Content.ReadAsStringAsync());
        var roleId = ReadLong((await roleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var account = $"wh1_pr_{Guid.NewGuid():N}"[..14];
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

        // 对未授权的二号仓进行推荐/确认/补货规则/扫描均返回 403
        var rec403 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/putaway/recommend", wh1Token, new
        {
            warehouseId = fx.Wh2Id,
            materialId = fx.MatRawId,
            qty = 5m
        }));
        rec403.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var confirm403 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/putaway/confirm", wh1Token, new
        {
            warehouseId = fx.Wh2Id,
            materialId = fx.MatRawId,
            qty = 5m,
            actualLocationId = fx.LocWh2Id
        }, idempotencyKey: $"forbid-{Guid.NewGuid():N}"));
        confirm403.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var repRule403 = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/replenishment/rules?warehouseId={fx.Wh2Id}", wh1Token));
        repRule403.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var repScan403 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/replenishment/scan", wh1Token, new
        {
            warehouseId = fx.Wh2Id
        }));
        repScan403.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
