using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Stocktake;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Features.Warehouse.Transfer;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// WP12 PDA 后端薄层接口（Spec §13 &amp; §15）WebApplicationFactory 全链路集成测试。
/// </summary>
public sealed class PdaFlowTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class PdaAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public PdaAppFactory()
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
                    services.AddPurchaseServices();
                    services.AddSalesServices();
                    services.AddOtherScrapServices();
                    services.AddTransferServices();
                    services.AddStocktakeServices();
                    services.AddPdaServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            PurchaseSchemaMigrator.InitializeTables(db);
            SalesSchemaMigrator.InitializeTables(db);
            OtherScrapSchemaMigrator.InitializeTables(db);
            TransferSchemaMigrator.InitializeTables(db);
            StocktakeSchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
            await SalesSeeder.SeedAsync(db);
            await OtherScrapSeeder.SeedAsync(db);
            await TransferSeeder.SeedAsync(db);
            await StocktakeSeeder.SeedAsync(db);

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

    private sealed record PdaMasterFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long UomId,
        long Wh1Id,
        long Loc1AId,
        long Loc1BId,
        long Wh2Id,
        long Loc2AId,
        long SupplierId,
        long CustomerId,
        long LotMaterialAId,
        long LotMaterialBId,
        long ItemMaterialId,
        long UnitMaterialId,
        long ContainerTypeId);

    private static HttpRequestMessage Authorized(
        HttpMethod method,
        string url,
        string token,
        object? body = null,
        string? idempotencyKey = null,
        bool useXHeader = false)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            req.Headers.Add(useXHeader ? "X-Idempotency-Key" : "Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static async Task<string> LoginAppAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123",
        string clientType = "app")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = clientType
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        var json = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions);
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JsonValueKind {el.ValueKind}")
    };

    private static string ReadMessage(string raw)
        => JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("message").GetString() ?? string.Empty;

    private static async Task<PdaMasterFixture> SeedMasterDataAsync(PdaAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var orgId = adminUser.OrgId;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "个",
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
                Code = $"WH1-{Guid.NewGuid():N}"[..16],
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
                Code = $"WH2-{Guid.NewGuid():N}"[..16],
                Name = "二号分仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

            var loc1A = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = $"L1A-{Guid.NewGuid():N}"[..14],
                Name = "A01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc1B = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = $"L1B-{Guid.NewGuid():N}"[..14],
                Name = "B01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2A = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh2.Id,
                Code = $"L2A-{Guid.NewGuid():N}"[..14],
                Name = "C01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1A, loc1B, loc2A }).ExecuteCommandAsync();

            var supplier = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"SUP-{Guid.NewGuid():N}"[..16],
                Name = "测试供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..16],
                Name = "测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdPartner> { supplier, customer }).ExecuteCommandAsync();

            var matA = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-A-{Guid.NewGuid():N}"[..16],
                Name = "批号物料A",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1A.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matB = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-B-{Guid.NewGuid():N}"[..16],
                Name = "批号物料B",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1A.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matItem = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-I-{Guid.NewGuid():N}"[..16],
                Name = "品号物料C",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1A.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matUnit = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-U-{Guid.NewGuid():N}"[..16],
                Name = "单品伺服电机",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Unit,
                StockUomId = uom.Id,
                ShelfLifeDays = 180,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1A.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matA, matB, matItem, matUnit }).ExecuteCommandAsync();

            var containerType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"CT-{Guid.NewGuid():N}"[..14],
                Name = "周转箱",
                Kind = ContainerKinds.Tote,
                CapacityMode = ContainerCapacityModes.BarcodeCount,
                Capacity = 10,
                AllowNested = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(containerType).ExecuteCommandAsync();

            return new PdaMasterFixture(
                tenant.Id,
                orgId,
                adminUser.Id,
                uom.Id,
                wh1.Id,
                loc1A.Id,
                loc1B.Id,
                wh2.Id,
                loc2A.Id,
                supplier.Id,
                customer.Id,
                matA.Id,
                matB.Id,
                matItem.Id,
                matUnit.Id,
                containerType.Id);
        }
    }

    private static List<JsonElement> FlattenMenus(JsonElement nodes)
    {
        var list = new List<JsonElement>();
        foreach (var node in nodes.EnumerateArray())
        {
            list.Add(node);
            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                list.AddRange(FlattenMenus(children));
            }
        }
        return list;
    }

    [Fact]
    public async Task AppLogin_And_AuthMe_And_PdaBootstrap_ShouldFilterMobileAndAllMenus_AndExposeParamsAndTodos()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();

        // 显式插入一条仅 Mobile 可见菜单验证 Mobile 过滤
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default").FirstAsync();
                var mobileMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = 0,
                    Type = MenuType.Menu,
                    Title = "PDA 快捷作业",
                    Path = "/pda/quick",
                    Client = MenuClient.Mobile,
                    Visible = true,
                    Sort = 99,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(mobileMenu).ExecuteCommandAsync();
                await db.Insertable(new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    MenuId = mobileMenu.Id,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        using var client = app.CreateClient();
        var appToken = await LoginAppAsync(client, clientType: "app");

        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appToken));
        var meRaw = await meRes.Content.ReadAsStringAsync();
        meRes.StatusCode.Should().Be(HttpStatusCode.OK, meRaw);

        var meMenus = FlattenMenus(JsonSerializer.Deserialize<JsonElement>(meRaw, JsonOptions)
            .GetProperty("data").GetProperty("menus"));
        meMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/pda/quick");
        meMenus.Should().NotContain(m => m.GetProperty("path").GetString() == "/system/tenants");
        meMenus.Should().OnlyContain(m =>
            string.Equals(m.GetProperty("client").GetString(), nameof(MenuClient.Mobile), StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.GetProperty("client").GetString(), nameof(MenuClient.All), StringComparison.OrdinalIgnoreCase));

        var bootRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", appToken));
        var bootRaw = await bootRes.Content.ReadAsStringAsync();
        bootRes.StatusCode.Should().Be(HttpStatusCode.OK, bootRaw);

        var bootData = JsonSerializer.Deserialize<JsonElement>(bootRaw, JsonOptions).GetProperty("data");
        bootData.GetProperty("user").GetProperty("account").GetString().Should().Be("admin");
        bootData.GetProperty("permissions").GetArrayLength().Should().BeGreaterThan(0);
        bootData.GetProperty("featureGroups").GetArrayLength().Should().BeGreaterThan(0);
        bootData.GetProperty("params").TryGetProperty("docAutoAudit", out _).Should().BeTrue();
        bootData.GetProperty("params").TryGetProperty("invFifoLevel", out _).Should().BeTrue();
        bootData.GetProperty("params").TryGetProperty("stocktakeRecountThreshold", out _).Should().BeTrue();

        var bootMenus = FlattenMenus(bootData.GetProperty("menus"));
        bootMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/pda/quick");
        bootMenus.Should().NotContain(m => m.GetProperty("path").GetString() == "/system/tenants");
    }

    [Fact]
    public async Task MissingIdempotencyKey_ShouldReturn400_AcrossAllWriteEndpoints()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        var submitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new { warehouseId = fx.Wh1Id, lines = new[] { new { materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 1m, locationId = fx.Loc1AId } } }));
        submitRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadMessage(await submitRes.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");

        var actionRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/1/actions/execute",
            token,
            new { }));
        actionRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadMessage(await actionRes.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");

        var countRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/stocktake/1/count",
            token,
            new { submit = true, lines = Array.Empty<object>() }));
        countRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadMessage(await countRes.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");

        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialAId, totalQty = 5m, perPackQty = 5m }));
        genRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadMessage(await genRes.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");

        var packRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/containers/C001/pack",
            token,
            new { targetCodes = new[] { "B001" } }));
        packRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadMessage(await packRes.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");
    }

    [Fact]
    public async Task IdempotentReplay_And_RequestStatusQuery_ShouldReturnFirstSnapshot_WithoutDuplicatingStock()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);
        var key = $"pda-idem-{Guid.NewGuid():N}";

        var payload = new
        {
            warehouseId = fx.Wh1Id,
            submitAndExecute = true,
            remark = "PDA其他入库幂等测试",
            lines = new[]
            {
                new
                {
                    materialId = fx.ItemMaterialId,
                    uomId = fx.UomId,
                    qty = 10m,
                    warehouseId = fx.Wh1Id,
                    locationId = fx.Loc1AId
                }
            }
        };

        var res1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/documents/oth_in/submit", token, payload, key));
        var raw1 = await res1.Content.ReadAsStringAsync();
        res1.StatusCode.Should().Be(HttpStatusCode.OK, raw1);
        var data1 = JsonSerializer.Deserialize<JsonElement>(raw1, JsonOptions).GetProperty("data");
        data1.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var docNo1 = data1.GetProperty("data").GetProperty("document").GetProperty("docNo").GetString();

        // 重复提交相同 Idempotency-Key（兼容 X-Idempotency-Key 头）
        var res2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/documents/oth_in/submit", token, payload, key, useXHeader: true));
        var raw2 = await res2.Content.ReadAsStringAsync();
        res2.StatusCode.Should().Be(HttpStatusCode.OK, raw2);
        res2.Headers.TryGetValues("X-Idempotent-Replayed", out var replayHeaders).Should().BeTrue();
        replayHeaders!.First().Should().Be("true");
        var data2 = JsonSerializer.Deserialize<JsonElement>(raw2, JsonOptions).GetProperty("data");
        data2.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        data2.GetProperty("data").GetProperty("document").GetProperty("docNo").GetString().Should().Be(docNo1);

        // 库存仅增加一次（10m，而非 20m）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.ItemMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1AId);
                bal.OnHand.Should().Be(10m);
            }
        }

        // 查询已完成记录
        var reqFoundRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/requests/{key}", token));
        var reqFoundRaw = await reqFoundRes.Content.ReadAsStringAsync();
        reqFoundRes.StatusCode.Should().Be(HttpStatusCode.OK, reqFoundRaw);
        var reqFoundData = JsonSerializer.Deserialize<JsonElement>(reqFoundRaw, JsonOptions).GetProperty("data");
        reqFoundData.GetProperty("found").GetBoolean().Should().BeTrue();
        reqFoundData.GetProperty("status").GetString().Should().Be("completed");
        reqFoundData.GetProperty("commandType").GetString().Should().StartWith("pda:");
        reqFoundData.GetProperty("result").GetProperty("data").GetProperty("document").GetProperty("docNo").GetString().Should().Be(docNo1);

        // 查询不存在记录 -> not_found（零副作用）
        var missingKey = $"missing-{Guid.NewGuid():N}";
        var reqMissingRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/requests/{missingKey}", token));
        var reqMissingRaw = await reqMissingRes.Content.ReadAsStringAsync();
        reqMissingRes.StatusCode.Should().Be(HttpStatusCode.OK, reqMissingRaw);
        var reqMissingData = JsonSerializer.Deserialize<JsonElement>(reqMissingRaw, JsonOptions).GetProperty("data");
        reqMissingData.GetProperty("found").GetBoolean().Should().BeFalse();
        reqMissingData.GetProperty("status").GetString().Should().Be("not_found");
        reqMissingData.GetProperty("message").GetString().Should().Contain("服务端未收到该笔提交记录");
    }

    [Fact]
    public async Task BusinessDedup_CrossDocBarcodeConflict_And_SameDocDuplicateContainer_ShouldReturn422()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 生成 2 个批号码
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialAId, lotNo = "LOT-DEDUP-1", totalQty = 10m, perPackQty = 5m },
            $"gen-{Guid.NewGuid():N}"));
        var genRaw = await genRes.Content.ReadAsStringAsync();
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, genRaw);
        var barcodesJson = JsonSerializer.Deserialize<JsonElement>(genRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes");
        var bc1Id = ReadLong(barcodesJson[0].GetProperty("id"));
        var bc1Code = barcodesJson[0].GetProperty("code").GetString()!;

        // 创建未完成的采购暂收单（未关闭/未入库），绑定 bc1Code
        var rcvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                noSource = true,
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = false,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.LotMaterialAId,
                        uomId = fx.UomId,
                        qty = 5m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        lotNo = "LOT-DEDUP-1"
                    }
                },
                barcodes = new[]
                {
                    new
                    {
                        lineSort = 1,
                        barcodeId = bc1Id,
                        barcodeCode = bc1Code,
                        materialId = fx.LotMaterialAId,
                        lotNo = "LOT-DEDUP-1",
                        qty = 5m
                    }
                }
            },
            $"rcv1-{Guid.NewGuid():N}"));
        rcvRes.StatusCode.Should().Be(HttpStatusCode.OK, await rcvRes.Content.ReadAsStringAsync());

        // 1. 另一张未完成暂收单再扫同一个条码 -> 422
        var rcv2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                noSource = true,
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-DEDUP-1" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, barcodeId = bc1Id, barcodeCode = bc1Code, materialId = fx.LotMaterialAId, lotNo = "LOT-DEDUP-1", qty = 5m }
                }
            },
            $"rcv2-{Guid.NewGuid():N}"));
        var rcv2Raw = await rcv2Res.Content.ReadAsStringAsync();
        rcv2Res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, rcv2Raw);
        ReadMessage(rcv2Raw).Should().Contain("已在未完成的单据");

        // 2. 独立入库单（非拉单来源）扫同一个条码 -> 422
        var rcptRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                noSource = true,
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-DEDUP-1" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, barcodeId = bc1Id, barcodeCode = bc1Code, materialId = fx.LotMaterialAId, lotNo = "LOT-DEDUP-1", qty = 5m }
                }
            },
            $"rcpt-{Guid.NewGuid():N}"));
        var rcptRaw = await rcptRes.Content.ReadAsStringAsync();
        rcptRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, rcptRaw);
        ReadMessage(rcptRaw).Should().Contain("已在未完成的单据");

        // 3. 扫码预检也应识别跨单占用冲突
        var scanConflictRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = bc1Code, docType = "pur_receipt" }));
        var scanConflictRaw = await scanConflictRes.Content.ReadAsStringAsync();
        scanConflictRes.StatusCode.Should().Be(HttpStatusCode.OK, scanConflictRaw);
        var scanConflictData = JsonSerializer.Deserialize<JsonElement>(scanConflictRaw, JsonOptions).GetProperty("data");
        scanConflictData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanConflictData.GetProperty("reason").GetString().Should().Contain("已在未完成的单据");

        // 4. 同一容器码同单扫两次 -> 422
        var cGenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", token, new { containerTypeId = fx.ContainerTypeId, count = 1 }));
        cGenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var containerCode = JsonSerializer.Deserialize<JsonElement>(await cGenRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data")[0].GetProperty("code").GetString()!;

        var dupContRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-DEDUP-1" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, containerCode, barcodeCode = containerCode, qty = 5m },
                    new { lineSort = 1, containerCode, barcodeCode = containerCode, qty = 5m }
                }
            },
            $"dup-cont-{Guid.NewGuid():N}"));
        var dupContRaw = await dupContRes.Content.ReadAsStringAsync();
        dupContRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, dupContRaw);
        ReadMessage(dupContRaw).Should().Contain("同一张单据中只能扫入一次");
    }

    [Fact]
    public async Task PdaScan_MaterialMismatch_Unknown_And_ContainerExpansion_ShouldWork()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 生成物料B条码并入库（进入在库状态后才允许装箱）
        var genBRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialBId, lotNo = "LOT-B-01", totalQty = 4m, perPackQty = 4m },
            $"genb-{Guid.NewGuid():N}"));
        var genBRaw = await genBRes.Content.ReadAsStringAsync();
        genBRes.StatusCode.Should().Be(HttpStatusCode.OK, genBRaw);
        var bcBJson = JsonSerializer.Deserialize<JsonElement>(genBRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes")[0];
        var bcBId = ReadLong(bcBJson.GetProperty("id"));
        var bcBCode = bcBJson.GetProperty("code").GetString()!;

        var inBRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialBId, uomId = fx.UomId, qty = 4m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-B-01" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, barcodeId = bcBId, barcodeCode = bcBCode, materialId = fx.LotMaterialBId, lotNo = "LOT-B-01", qty = 4m }
                }
            },
            $"inb-{Guid.NewGuid():N}"));
        inBRes.StatusCode.Should().Be(HttpStatusCode.OK, await inBRes.Content.ReadAsStringAsync());

        // GET /api/v1/pda/scan/{value} 快捷解析
        var scanGetRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/scan/{bcBCode}", token));
        scanGetRes.StatusCode.Should().Be(HttpStatusCode.OK, await scanGetRes.Content.ReadAsStringAsync());
        JsonSerializer.Deserialize<JsonElement>(await scanGetRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("valid").GetBoolean().Should().BeTrue();

        // 1. 未识别编码
        var unknownRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = "NOT-EXIST-CODE-999" }));
        unknownRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var unknownData = JsonSerializer.Deserialize<JsonElement>(await unknownRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        unknownData.GetProperty("valid").GetBoolean().Should().BeFalse();
        unknownData.GetProperty("reason").GetString().Should().Contain("未识别");

        // 2. 物料不符提示（期望物料A，扫到物料B）
        var mismatchRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = bcBCode, expectedMaterialId = fx.LotMaterialAId }));
        var mismatchRaw = await mismatchRes.Content.ReadAsStringAsync();
        mismatchRes.StatusCode.Should().Be(HttpStatusCode.OK, mismatchRaw);
        var mismatchData = JsonSerializer.Deserialize<JsonElement>(mismatchRaw, JsonOptions).GetProperty("data");
        mismatchData.GetProperty("valid").GetBoolean().Should().BeFalse();
        mismatchData.GetProperty("errorCode").GetString().Should().Be("material_mismatch");
        mismatchData.GetProperty("reason").GetString().Should().Contain("与订单物料不符");

        // 3. 容器装箱并扫码展开内容物 + 重复容器预检
        var cGenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", token, new { containerTypeId = fx.ContainerTypeId, count = 1 }));
        cGenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var contCode = JsonSerializer.Deserialize<JsonElement>(await cGenRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data")[0].GetProperty("code").GetString()!;

        var packRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/containers/{contCode}/pack",
            token,
            new { targetCodes = new[] { bcBCode } },
            $"pack-{Guid.NewGuid():N}"));
        packRes.StatusCode.Should().Be(HttpStatusCode.OK, await packRes.Content.ReadAsStringAsync());

        var scanContRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = contCode, expectedMaterialId = fx.LotMaterialBId }));
        var scanContRaw = await scanContRes.Content.ReadAsStringAsync();
        scanContRes.StatusCode.Should().Be(HttpStatusCode.OK, scanContRaw);
        var scanContData = JsonSerializer.Deserialize<JsonElement>(scanContRaw, JsonOptions).GetProperty("data");
        scanContData.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanContData.GetProperty("kind").GetString().Should().Be("container");
        scanContData.GetProperty("expandedBarcodes").GetArrayLength().Should().Be(1);
        scanContData.GetProperty("expandedBarcodes")[0].GetProperty("code").GetString().Should().Be(bcBCode);

        var dupScanContRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = contCode, alreadyScannedContainers = new[] { contCode } }));
        dupScanContRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dupScanData = JsonSerializer.Deserialize<JsonElement>(await dupScanContRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        dupScanData.GetProperty("valid").GetBoolean().Should().BeFalse();
        dupScanData.GetProperty("reason").GetString().Should().Contain("只能扫入一次");
    }

    [Fact]
    public async Task PdaScan_VoidHeldAndInvalidFlowStatus_ShouldBeRejectedImmediately()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 生成 3 个批号码：一个作废，一个保持 created（未入库），一个入库（in_stock）
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/barcodes/generate",
            token,
            new { previewOnly = false, kind = "lot", materialId = fx.LotMaterialAId, lotNo = "LOT-SCAN-01", totalQty = 15m, perPackQty = 5m }));
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, await genRes.Content.ReadAsStringAsync());
        var bcs = JsonSerializer.Deserialize<JsonElement>(await genRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("barcodes").EnumerateArray().ToList();
        var voidCode = bcs[0].GetProperty("code").GetString()!;
        var createdCode = bcs[1].GetProperty("code").GetString()!;
        var inStockId = ReadLong(bcs[2].GetProperty("id"));
        var inStockCode = bcs[2].GetProperty("code").GetString()!;

        var voidRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{voidCode}/actions/void",
            token,
            new { reason = "扫码测试作废" }));
        voidRes.StatusCode.Should().Be(HttpStatusCode.OK, await voidRes.Content.ReadAsStringAsync());

        var putInRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-SCAN-01" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, barcodeId = inStockId, barcodeCode = inStockCode, materialId = fx.LotMaterialAId, lotNo = "LOT-SCAN-01", qty = 5m }
                }
            },
            $"in-lot-{Guid.NewGuid():N}"));
        putInRes.StatusCode.Should().Be(HttpStatusCode.OK, await putInRes.Content.ReadAsStringAsync());

        // 1. 采购入库扫作废条码 -> valid=false
        var scanVoidRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = voidCode, docType = "pur_receipt" }));
        scanVoidRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanVoidData = JsonSerializer.Deserialize<JsonElement>(await scanVoidRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanVoidData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanVoidData.GetProperty("errorCode").GetString().Should().Be("barcode_void");

        // 2. 销售发货扫未入库（created）条码 -> valid=false
        var scanCreatedOutRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = createdCode, docType = "sal_delivery" }));
        scanCreatedOutRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanCreatedOutData = JsonSerializer.Deserialize<JsonElement>(await scanCreatedOutRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanCreatedOutData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanCreatedOutData.GetProperty("errorCode").GetString().Should().Be("barcode_flow_status_invalid");

        // 3. 采购入库扫已在库（in_stock）条码 -> valid=false（兼容旧参数 targetDocType）
        var scanInStockInRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { scanValue = inStockCode, targetDocType = "pur_receipt" }));
        scanInStockInRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanInStockInData = JsonSerializer.Deserialize<JsonElement>(await scanInStockInRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanInStockInData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanInStockInData.GetProperty("errorCode").GetString().Should().Be("barcode_flow_status_invalid");

        // 4. 万能扫码 GET /pda/scan/{value} 仍能识别并查看作废条码信息
        var scanQueryRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/scan/{voidCode}",
            token));
        scanQueryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanQueryData = JsonSerializer.Deserialize<JsonElement>(await scanQueryRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanQueryData.GetProperty("matched").GetBoolean().Should().BeTrue();
        scanQueryData.GetProperty("valid").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task PdaBarcodeAndContainerOps_GenerateReprintSplitMerge_PackUnpackTransfer_ShouldSucceed()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 生成批号码
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialAId, lotNo = "LOT-OP-1", totalQty = 10m, perPackQty = 10m },
            $"pda-gen-{Guid.NewGuid():N}"));
        var genRaw = await genRes.Content.ReadAsStringAsync();
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, genRaw);
        var primaryCode = JsonSerializer.Deserialize<JsonElement>(genRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes")[0].GetProperty("code").GetString()!;

        // 2. 补打
        var reprintRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/barcodes/{primaryCode}/reprint",
            token,
            new { copies = 2, remark = "PDA现场补打" },
            $"pda-reprint-{Guid.NewGuid():N}"));
        reprintRes.StatusCode.Should().Be(HttpStatusCode.OK, await reprintRes.Content.ReadAsStringAsync());

        // 3. 拆分（10 -> 6 + 4）
        var splitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/barcodes/{primaryCode}/split",
            token,
            new { splitQty = 4m, remark = "PDA拆箱" },
            $"pda-split-{Guid.NewGuid():N}"));
        var splitRaw = await splitRes.Content.ReadAsStringAsync();
        splitRes.StatusCode.Should().Be(HttpStatusCode.OK, splitRaw);
        var childCode = JsonSerializer.Deserialize<JsonElement>(splitRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcode").GetProperty("code").GetString()!;

        // 4. 合并
        var mergeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/barcodes/{primaryCode}/merge",
            token,
            new { codes = new[] { primaryCode, childCode }, remark = "PDA合批" },
            $"pda-merge-{Guid.NewGuid():N}"));
        var mergeRaw = await mergeRes.Content.ReadAsStringAsync();
        mergeRes.StatusCode.Should().Be(HttpStatusCode.OK, mergeRaw);
        var mergedBarcodeJson = JsonSerializer.Deserialize<JsonElement>(mergeRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcode");
        var mergedId = ReadLong(mergedBarcodeJson.GetProperty("id"));
        var mergedCode = mergedBarcodeJson.GetProperty("code").GetString()!;

        // 5. 条码详情查询
        var bcDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/barcodes/{mergedCode}", token));
        bcDetailRes.StatusCode.Should().Be(HttpStatusCode.OK, await bcDetailRes.Content.ReadAsStringAsync());

        // 入库后（in_stock）再执行容器装箱 -> 转箱 -> 拆箱 -> 容器查询
        var putInRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 10m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-OP-1" }
                },
                barcodes = new[]
                {
                    new { lineSort = 1, barcodeId = mergedId, barcodeCode = mergedCode, materialId = fx.LotMaterialAId, lotNo = "LOT-OP-1", qty = 10m }
                }
            },
            $"pda-in-pack-{Guid.NewGuid():N}"));
        putInRes.StatusCode.Should().Be(HttpStatusCode.OK, await putInRes.Content.ReadAsStringAsync());

        // 6. 生成 2 个容器并执行装箱 -> 转箱 -> 拆箱 -> 容器查询
        var cGenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", token, new { containerTypeId = fx.ContainerTypeId, count = 2 }));
        cGenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var cArray = JsonSerializer.Deserialize<JsonElement>(await cGenRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var c1 = cArray[0].GetProperty("code").GetString()!;
        var c2 = cArray[1].GetProperty("code").GetString()!;

        var packRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/containers/{c1}/pack",
            token,
            new { targetCodes = new[] { mergedCode } },
            $"pda-pack-{Guid.NewGuid():N}"));
        packRes.StatusCode.Should().Be(HttpStatusCode.OK, await packRes.Content.ReadAsStringAsync());

        var trfRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/containers/{c1}/transfer",
            token,
            new { toContainerCode = c2, transferAll = true },
            $"pda-ctrf-{Guid.NewGuid():N}"));
        trfRes.StatusCode.Should().Be(HttpStatusCode.OK, await trfRes.Content.ReadAsStringAsync());

        var contDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/containers/{c2}", token));
        var contDetailRaw = await contDetailRes.Content.ReadAsStringAsync();
        contDetailRes.StatusCode.Should().Be(HttpStatusCode.OK, contDetailRaw);
        JsonSerializer.Deserialize<JsonElement>(contDetailRaw, JsonOptions)
            .GetProperty("data").GetProperty("expandedBarcodes").GetArrayLength().Should().Be(1);

        var unpackRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/containers/{c2}/unpack",
            token,
            new { unpackAll = true },
            $"pda-unpack-{Guid.NewGuid():N}"));
        unpackRes.StatusCode.Should().Be(HttpStatusCode.OK, await unpackRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PdaEndToEnd_Purchase_Sales_TransferMove_OtherScrap_Stocktake_And_Queries_ShouldSucceed()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 采购暂收 + 采购入库（P1 免检直入）
        var purOrderRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 20m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"po-{Guid.NewGuid():N}"));
        purOrderRes.StatusCode.Should().Be(HttpStatusCode.OK, await purOrderRes.Content.ReadAsStringAsync());
        var poDoc = JsonSerializer.Deserialize<JsonElement>(await purOrderRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 拉单待办查询
        var rcvTodosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_receive/todos", token));
        rcvTodosRes.StatusCode.Should().Be(HttpStatusCode.OK, await rcvTodosRes.Content.ReadAsStringAsync());

        // 暂收提交（Confirm + Audit）
        var rcvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 20m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                }
            },
            $"prcv-{Guid.NewGuid():N}"));
        rcvRes.StatusCode.Should().Be(HttpStatusCode.OK, await rcvRes.Content.ReadAsStringAsync());
        var rcvDoc = JsonSerializer.Deserialize<JsonElement>(await rcvRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var rcvId = ReadLong(rcvDoc.GetProperty("id"));
        var rcvLineId = ReadLong(rcvDoc.GetProperty("lines")[0].GetProperty("id"));

        // 入库单提交（Audit 自动触发 StockInbound，总库存 +20）
        var rcptRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 20m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        sourcePage = PurchaseDocTypes.Receive,
                        sourceId = rcvId,
                        sourceLineId = rcvLineId,
                        extraFields = new Dictionary<string, object?> { ["receive_line_id"] = rcvLineId }
                    }
                }
            },
            $"pr-{Guid.NewGuid():N}"));
        rcptRes.StatusCode.Should().Be(HttpStatusCode.OK, await rcptRes.Content.ReadAsStringAsync());

        // 2. 销售订单 -> 销售发货（出库 5，剩 15）
        var salOrderRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_order/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"so-{Guid.NewGuid():N}"));
        salOrderRes.StatusCode.Should().Be(HttpStatusCode.OK, await salOrderRes.Content.ReadAsStringAsync());
        var soDoc = JsonSerializer.Deserialize<JsonElement>(await salOrderRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var soId = ReadLong(soDoc.GetProperty("id"));
        var soLineId = ReadLong(soDoc.GetProperty("lines")[0].GetProperty("id"));

        var delRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_delivery/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 5m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        sourcePage = SalesDocTypes.Order,
                        sourceId = soId,
                        sourceLineId = soLineId
                    }
                }
            },
            $"sd-{Guid.NewGuid():N}"));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, await delRes.Content.ReadAsStringAsync());

        // 3. 同仓移库（Loc1A -> Loc1B 数量 4，Loc1A 剩 11，Loc1B 有 4）
        var moveRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_move/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 4m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        toWarehouseId = fx.Wh1Id,
                        toLocationId = fx.Loc1BId
                    }
                }
            },
            $"mov-{Guid.NewGuid():N}"));
        moveRes.StatusCode.Should().Be(HttpStatusCode.OK, await moveRes.Content.ReadAsStringAsync());

        // 4. 仓间调拨（Wh1/Loc1B -> Wh2/Loc2A 数量 3：Audit 调出在途，Execute 调入确认）
        var trfCreateRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_transfer/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                toWarehouseId = fx.Wh2Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1BId,
                        toWarehouseId = fx.Wh2Id,
                        toLocationId = fx.Loc2AId
                    }
                }
            },
            $"trf-out-{Guid.NewGuid():N}"));
        var trfCreateRaw = await trfCreateRes.Content.ReadAsStringAsync();
        trfCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, trfCreateRaw);
        var trfId = ReadLong(JsonSerializer.Deserialize<JsonElement>(trfCreateRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document").GetProperty("id"));

        var trfTodosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/inv_transfer/todos", token));
        trfTodosRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var trfTodos = JsonSerializer.Deserialize<JsonElement>(await trfTodosRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        trfTodos.EnumerateArray().Should().Contain(x => ReadLong(x.GetProperty("id")) == trfId);

        var trfInRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/inv_transfer/{trfId}/actions/execute",
            token,
            new { },
            $"trf-in-{Guid.NewGuid():N}"));
        trfInRes.StatusCode.Should().Be(HttpStatusCode.OK, await trfInRes.Content.ReadAsStringAsync());

        // 5. 其他出库 + 报废执行（Loc1A 出库 1 -> 剩 10；Loc1A 报废 2 -> 剩 8）
        var othOutRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_out/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 1m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"oo-{Guid.NewGuid():N}"));
        othOutRes.StatusCode.Should().Be(HttpStatusCode.OK, await othOutRes.Content.ReadAsStringAsync());

        var scrapRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_scrap/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                extraFields = new Dictionary<string, object?>
                {
                    ["scrap_type"] = ScrapTypes.Damaged,
                    ["disposal_mode"] = ScrapDisposalModes.ScrapOut,
                    ["scrap_reason"] = "PDA现场报废核销"
                },
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 2m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"scr-{Guid.NewGuid():N}"));
        scrapRes.StatusCode.Should().Be(HttpStatusCode.OK, await scrapRes.Content.ReadAsStringAsync());

        // 6. 盘点单创建下发 -> PDA 盘点录入并提交生成差异单
        var planCreateRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/stk_plan/submit",
            token,
            new
            {
                warehouseId = fx.Wh2Id,
                submitAndExecute = true, // Audit 下发生成快照，SupportsAutoAudit=false 不会自动 Execute
                extraFields = new Dictionary<string, object?>
                {
                    ["scope"] = StocktakeScopes.Full,
                    ["freeze_enabled"] = false
                }
            },
            $"stk-plan-{Guid.NewGuid():N}"));
        var planCreateRaw = await planCreateRes.Content.ReadAsStringAsync();
        planCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, planCreateRaw);
        var planId = ReadLong(JsonSerializer.Deserialize<JsonElement>(planCreateRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document").GetProperty("id"));

        var stkTodosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_plan/todos", token));
        stkTodosRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var stkTodoItems = JsonSerializer.Deserialize<JsonElement>(await stkTodosRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        stkTodoItems.EnumerateArray().Should().Contain(x => ReadLong(x.GetProperty("id")) == planId);

        var planDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/stk_plan/{planId}", token));
        planDetailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var planDetailLines = JsonSerializer.Deserialize<JsonElement>(await planDetailRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("lines");
        planDetailLines.GetArrayLength().Should().Be(1);
        var planLineId = ReadLong(planDetailLines[0].GetProperty("line").GetProperty("id"));

        // 账面为 3，录入初盘 5 并提交生成差异单
        var countRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/{planId}/count",
            token,
            new
            {
                submit = true,
                remark = "PDA盘点实盘录入",
                lines = new[] { new { lineId = planLineId, firstCountQty = 5m } }
            },
            $"stk-cnt-{Guid.NewGuid():N}"));
        var countRaw = await countRes.Content.ReadAsStringAsync();
        countRes.StatusCode.Should().Be(HttpStatusCode.OK, countRaw);
        var planAfterCount = JsonSerializer.Deserialize<JsonElement>(countRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        planAfterCount.GetProperty("extraFields").GetProperty("diff_doc_id").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 盘点实盘提交并生成未审核差异单后，stk_plan 应继续保留在待办列表中并携带差异单信息，供离开重进后继续审核差异单 (#138)
        var stkTodosAfterRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_plan/todos", token));
        stkTodosAfterRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var stkTodoAfterItems = JsonSerializer.Deserialize<JsonElement>(await stkTodosAfterRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        var retainedPlan = stkTodoAfterItems.EnumerateArray().FirstOrDefault(x => ReadLong(x.GetProperty("id")) == planId);
        retainedPlan.ValueKind.Should().Be(JsonValueKind.Object);
        var expectedDiffDocId = ReadLong(planAfterCount.GetProperty("extraFields").GetProperty("diff_doc_id"));
        ReadLong(retainedPlan.GetProperty("diffDocId")).Should().Be(expectedDiffDocId);
        retainedPlan.GetProperty("diffDocNo").GetString().Should().NotBeNullOrWhiteSpace();
        retainedPlan.GetProperty("diffDocStatus").GetInt32().Should().Be(DocStatuses.Draft);

        var diffTodosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_diff/todos", token));
        diffTodosRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var diffTodoItems = JsonSerializer.Deserialize<JsonElement>(await diffTodosRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        diffTodoItems.EnumerateArray().Should().ContainSingle(x => ReadLong(x.GetProperty("id")) == expectedDiffDocId);

        // 7. 现存量 & 基础资料 Lookup 查询
        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/inventory/balances?materialId={fx.ItemMaterialId}", token));
        var balRaw = await balRes.Content.ReadAsStringAsync();
        balRes.StatusCode.Should().Be(HttpStatusCode.OK, balRaw);
        var balItems = JsonSerializer.Deserialize<JsonElement>(balRaw, JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems.Should().Contain(b => ReadLong(b.GetProperty("locationId")) == fx.Loc1AId && b.GetProperty("onHand").GetDecimal() == 8m);
        balItems.Should().Contain(b => ReadLong(b.GetProperty("locationId")) == fx.Loc1BId && b.GetProperty("onHand").GetDecimal() == 1m);
        balItems.Should().Contain(b => ReadLong(b.GetProperty("locationId")) == fx.Loc2AId && b.GetProperty("onHand").GetDecimal() == 3m);

        var whLookupRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/lookup/warehouses", token));
        whLookupRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await whLookupRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetArrayLength().Should().BeGreaterThanOrEqualTo(2);

        var locLookupRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/lookup/locations?warehouseId={fx.Wh1Id}", token));
        locLookupRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await locLookupRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetArrayLength().Should().Be(2);

        var matLookupRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/lookup/materials", token));
        matLookupRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await matLookupRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetArrayLength().Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task PdaPurchaseReceipt_FromOrder_ShouldCreateDocTraceLinks()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 生成 3 个批号码 & 创建并审核采购订单 (qty=4)
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialAId, lotNo = "LOT-TR-59", totalQty = 3m, perPackQty = 1m },
            $"gen59-{Guid.NewGuid():N}"));
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, await genRes.Content.ReadAsStringAsync());
        var bcArray = JsonSerializer.Deserialize<JsonElement>(await genRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes").EnumerateArray().ToList();

        var poRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialAId, uomId = fx.UomId, qty = 4m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId, lotNo = "LOT-TR-59" }
                }
            },
            $"po59-{Guid.NewGuid():N}"));
        poRes.StatusCode.Should().Be(HttpStatusCode.OK, await poRes.Content.ReadAsStringAsync());
        var poDoc = JsonSerializer.Deserialize<JsonElement>(await poRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poNo = poDoc.GetProperty("docNo").GetString()!;
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 2. PDA 按 pur_order 扫 3 个码提交采购入库 (qty=3)
        var barcodesPayload = bcArray.Select(b => new
        {
            lineSort = 1,
            barcodeId = ReadLong(b.GetProperty("id")),
            barcodeCode = b.GetProperty("code").GetString()!,
            materialId = fx.LotMaterialAId,
            lotNo = "LOT-TR-59",
            qty = 1m
        }).ToArray();

        var prRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                sourceDocNo = poNo,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.LotMaterialAId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        lotNo = "LOT-TR-59",
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                },
                barcodes = barcodesPayload
            },
            $"pr59-{Guid.NewGuid():N}"));
        prRes.StatusCode.Should().Be(HttpStatusCode.OK, await prRes.Content.ReadAsStringAsync());
        var prDoc = JsonSerializer.Deserialize<JsonElement>(await prRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var prId = ReadLong(prDoc.GetProperty("id"));
        var prNo = prDoc.GetProperty("docNo").GetString()!;
        prDoc.GetProperty("sourceDocNo").GetString().Should().Be(poNo);

        // 3. 验证单据上下游追溯包含 PO -> PR，且库存正向与逆向追溯均能解析真实单号且无断链告警 (#59 / #65)
        var poTraceRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/trace", token));
        poTraceRes.StatusCode.Should().Be(HttpStatusCode.OK, await poTraceRes.Content.ReadAsStringAsync());
        var poTraceData = (await poTraceRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        poTraceData.GetProperty("nodes").EnumerateArray().Should().Contain(n =>
            n.GetProperty("pageCode").GetString() == PurchaseDocTypes.Receipt
            && ReadLong(n.GetProperty("recordId")) == prId
            && n.GetProperty("qty").GetDecimal() == 3m);

        var firstBcCode = bcArray[0].GetProperty("code").GetString()!;
        var invTraceRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/trace?direction=forward&barcodeCode={Uri.EscapeDataString(firstBcCode)}",
            token));
        invTraceRes.StatusCode.Should().Be(HttpStatusCode.OK, await invTraceRes.Content.ReadAsStringAsync());
        var invTraceData = (await invTraceRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        invTraceData.GetProperty("hasBrokenLink").GetBoolean().Should().BeFalse();
        var invNodes = invTraceData.GetProperty("nodes").EnumerateArray().ToList();
        invNodes.Should().Contain(n =>
            n.GetProperty("docPage").GetString() == PurchaseDocTypes.Order
            && n.GetProperty("docNo").GetString() == poNo
            && string.IsNullOrWhiteSpace(n.GetProperty("brokenReason").GetString()));
        invNodes.Should().Contain(n =>
            n.GetProperty("docPage").GetString() == PurchaseDocTypes.Receipt
            && n.GetProperty("docNo").GetString() == prNo
            && string.IsNullOrWhiteSpace(n.GetProperty("brokenReason").GetString()));

        // 按系统表收货单号反查逆向追溯，应能通过 LcTable 解析真实表头而非 docPage#id
        var backwardByDocRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/trace?direction=backward&docNo={Uri.EscapeDataString(prNo)}",
            token));
        backwardByDocRes.StatusCode.Should().Be(HttpStatusCode.OK, await backwardByDocRes.Content.ReadAsStringAsync());
        var backwardData = (await backwardByDocRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        backwardData.GetProperty("hasBrokenLink").GetBoolean().Should().BeFalse();
        var backwardNodes = backwardData.GetProperty("nodes").EnumerateArray().ToList();
        backwardNodes.Should().Contain(n =>
            n.GetProperty("docPage").GetString() == PurchaseDocTypes.Order
            && n.GetProperty("docNo").GetString() == poNo);
        backwardNodes.Should().Contain(n =>
            n.GetProperty("docPage").GetString() == PurchaseDocTypes.Receipt
            && n.GetProperty("docNo").GetString() == prNo);
    }

    [Fact]
    public async Task PdaStage1_WarehouseLocationScan_Guidance_And_ReprintDefaultTemplate_ShouldWork()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        string wh1Code;
        string wh2Code;
        string itemCode;
        const string sharedLocCode = "SHARED-A01";
        var now = DateTime.UtcNow;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var wh1 = await db.Queryable<MdWarehouse>().Where(w => w.Id == fx.Wh1Id).FirstAsync();
                var wh2 = await db.Queryable<MdWarehouse>().Where(w => w.Id == fx.Wh2Id).FirstAsync();
                var itemMat = await db.Queryable<MdMaterial>().Where(m => m.Id == fx.ItemMaterialId).FirstAsync();
                wh1Code = wh1.Code;
                wh2Code = wh2.Code;
                itemCode = itemMat.Code;

                // 同编码库位分布于两个仓库（其中 2 号仓冻结、1 号仓正常）
                await db.Insertable(new List<MdLocation>
                {
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        OrgId = fx.OrgId,
                        WarehouseId = fx.Wh1Id,
                        Code = sharedLocCode,
                        Name = "一仓同名位",
                        IsFrozen = false,
                        Status = MasterDataStatus.Enabled,
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        OrgId = fx.OrgId,
                        WarehouseId = fx.Wh2Id,
                        Code = sharedLocCode,
                        Name = "二仓冻结位",
                        IsFrozen = true,
                        Status = MasterDataStatus.Enabled,
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        OrgId = fx.OrgId,
                        WarehouseId = fx.Wh2Id,
                        Code = "FROZEN-ONLY",
                        Name = "纯冻结库位",
                        IsFrozen = true,
                        Status = MasterDataStatus.Enabled,
                        CreatedAt = now,
                        UpdatedAt = now
                    }
                }).ExecuteCommandAsync();

                await db.Insertable(new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = "WH-DISABLED",
                    Name = "已停用仓",
                    Type = WarehouseTypes.Normal,
                    LocationRequired = true,
                    Status = MasterDataStatus.Disabled,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                var itemTpl = await db.Queryable<PrintTemplate>()
                    .Where(t => t.TenantId == fx.TenantId && t.Code == "bc_item_label" && !t.IsDeleted)
                    .FirstAsync();
                itemTpl.Should().NotBeNull();
                itemTpl.TemplateType.Should().Be(PrintTemplateTypes.ItemLabel);
            }
        }

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 扫仓库编码（直扫 + WH: 前缀）返回 warehouse 及默认库位
        var whRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/scan", token, new
        {
            value = wh1Code,
            docType = "pur_receipt",
            expectedMaterialId = fx.LotMaterialAId
        }));
        whRes.StatusCode.Should().Be(HttpStatusCode.OK, await whRes.Content.ReadAsStringAsync());
        var whData = JsonSerializer.Deserialize<JsonElement>(await whRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        whData.GetProperty("valid").GetBoolean().Should().BeTrue();
        whData.GetProperty("kind").GetString().Should().Be("warehouse");
        ReadLong(whData.GetProperty("warehouse").GetProperty("id")).Should().Be(fx.Wh1Id);
        ReadLong(whData.GetProperty("warehouse").GetProperty("defaultLocationId")).Should().Be(fx.Loc1AId);

        // 停用仓库被拦截并返回指导建议
        var whDisRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/scan", token, new { value = "WH:WH-DISABLED" }));
        var whDisData = JsonSerializer.Deserialize<JsonElement>(await whDisRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        whDisData.GetProperty("valid").GetBoolean().Should().BeFalse();
        whDisData.GetProperty("errorCode").GetString().Should().Be("warehouse_disabled");
        whDisData.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();

        // 2. 同名库位按 warehouseId 消歧（Wh1 正常通过；Wh2 命中冻结库位被拦截）
        var locWh1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/scan", token, new
        {
            value = sharedLocCode,
            warehouseId = fx.Wh1Id,
            docType = "pur_receipt"
        }));
        var locWh1Data = JsonSerializer.Deserialize<JsonElement>(await locWh1Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        locWh1Data.GetProperty("valid").GetBoolean().Should().BeTrue();
        locWh1Data.GetProperty("kind").GetString().Should().Be("location");
        ReadLong(locWh1Data.GetProperty("location").GetProperty("warehouseId")).Should().Be(fx.Wh1Id);

        var locWh2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/scan", token, new
        {
            value = $"{wh2Code}:{sharedLocCode}",
            docType = "pur_receipt"
        }));
        var locWh2Data = JsonSerializer.Deserialize<JsonElement>(await locWh2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        locWh2Data.GetProperty("valid").GetBoolean().Should().BeFalse();
        locWh2Data.GetProperty("errorCode").GetString().Should().Be("location_frozen");
        locWh2Data.GetProperty("guidance").GetString().Should().Contain("冻结");

        // 3. 品号管控物料无码直接扫物料编码通过
        var matRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/pda/scan", token, new
        {
            value = itemCode,
            docType = "pur_receipt",
            expectedMaterialId = fx.ItemMaterialId
        }));
        var matData = JsonSerializer.Deserialize<JsonElement>(await matRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        matData.GetProperty("valid").GetBoolean().Should().BeTrue();
        matData.GetProperty("kind").GetString().Should().Be("material");

        // 4. PDA 补打不传 templateCode/terminal 时自动补默认模板并落盘 terminal=Pda 的 print_request
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/generate",
            token,
            new { kind = "lot", materialId = fx.LotMaterialAId, lotNo = "LOT-PRINT-1", totalQty = 2m, perPackQty = 2m },
            $"genp-{Guid.NewGuid():N}"));
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, await genRes.Content.ReadAsStringAsync());
        var bcCode = JsonSerializer.Deserialize<JsonElement>(await genRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes")[0].GetProperty("code").GetString()!;

        var reprintRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/barcodes/{bcCode}/reprint",
            token,
            new { copies = 2, remark = "PDA收货口补打" },
            $"reprint-pda-{Guid.NewGuid():N}"));
        var reprintRaw = await reprintRes.Content.ReadAsStringAsync();
        reprintRes.StatusCode.Should().Be(HttpStatusCode.OK, reprintRaw);
        var reprintData = JsonSerializer.Deserialize<JsonElement>(reprintRaw, JsonOptions).GetProperty("data").GetProperty("data");
        var printReq = reprintData.GetProperty("printRequest");
        printReq.GetProperty("templateCode").GetString().Should().Be("bc_lot_label");
        printReq.GetProperty("terminal").GetString().Should().Be("Pda");
        printReq.GetProperty("isReprint").GetBoolean().Should().BeTrue();
        printReq.GetProperty("copies").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task PdaUnitMaterial_InboundWithoutBarcodeAndWithoutAutoGenerate_ShouldReturn422_AcrossReceiveReceiptAndOthIn()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 采购订单（源单据允许无条码）
        var poRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.UnitMaterialId, uomId = fx.UomId, qty = 3m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"po-unit-block-{Guid.NewGuid():N}"));
        poRes.StatusCode.Should().Be(HttpStatusCode.OK, await poRes.Content.ReadAsStringAsync());
        var poDoc = JsonSerializer.Deserialize<JsonElement>(await poRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poNo = poDoc.GetProperty("docNo").GetString()!;
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 1. 采购暂收单：单品物料无条码且未启用自动生码 -> 必须拦截 422
        var rcvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                sourceDocNo = poNo,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.UnitMaterialId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                }
            },
            $"rcv-unit-block-{Guid.NewGuid():N}"));
        var rcvRaw = await rcvRes.Content.ReadAsStringAsync();
        rcvRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, rcvRaw);
        ReadMessage(rcvRaw).Should().Contain("单品");

        // 2. 采购入库单：单品物料无条码且未启用自动生码 -> 必须拦截 422
        var rcptRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                sourceDocNo = poNo,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.UnitMaterialId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId,
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                }
            },
            $"rcpt-unit-block-{Guid.NewGuid():N}"));
        var rcptRaw = await rcptRes.Content.ReadAsStringAsync();
        rcptRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, rcptRaw);
        ReadMessage(rcptRaw).Should().Contain("单品");

        // 3. 其他入库单：单品物料无条码且未启用自动生码 -> 必须拦截 422
        var othInRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                noSource = true,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.UnitMaterialId,
                        uomId = fx.UomId,
                        qty = 2m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1AId
                    }
                }
            },
            $"oth-unit-block-{Guid.NewGuid():N}"));
        var othInRaw = await othInRes.Content.ReadAsStringAsync();
        othInRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, othInRaw);
        ReadMessage(othInRaw).Should().Contain("单品");

        // 确认库存与单品码均未产生
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var bal = await db.Queryable<InvBalance>()
                .FirstAsync(b => b.MaterialId == fx.UnitMaterialId && b.WarehouseId == fx.Wh1Id);
            bal.Should().BeNull();
            var bcCount = await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == fx.UnitMaterialId && !b.IsDeleted)
                .CountAsync();
            bcCount.Should().Be(0);
        }
    }

    [Fact]
    public async Task PdaUnitMaterial_ManualQtyN_ShouldAutoGenerateNUnitBarcodes_BindAndPostInbound_WithTraceability()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 创建采购订单 (qty=5)
        var poRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.UnitMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1AId }
                }
            },
            $"po-unit-gen-{Guid.NewGuid():N}"));
        poRes.StatusCode.Should().Be(HttpStatusCode.OK, await poRes.Content.ReadAsStringAsync());
        var poDoc = JsonSerializer.Deserialize<JsonElement>(await poRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poNo = poDoc.GetProperty("docNo").GetString()!;
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 2. PDA 采购入库手填 N=3 自动生成 3 个单品码并过账入库
        var submitKey = $"pr-unit-gen-{Guid.NewGuid():N}";
        var produceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var prPayload = new
        {
            partnerId = fx.SupplierId,
            warehouseId = fx.Wh1Id,
            sourceDocNo = poNo,
            submitAndExecute = true,
            lines = new[]
            {
                new
                {
                    sort = 1,
                    materialId = fx.UnitMaterialId,
                    uomId = fx.UomId,
                    qty = 3m,
                    warehouseId = fx.Wh1Id,
                    locationId = fx.Loc1AId,
                    lotNo = "LOT-UNIT-01",
                    produceDate,
                    autoGenerateUnitBarcodes = true,
                    sourcePage = PurchaseDocTypes.Order,
                    sourceId = poId,
                    sourceLineId = poLineId
                }
            }
        };

        var prRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            prPayload,
            submitKey));
        var prRaw = await prRes.Content.ReadAsStringAsync();
        prRes.StatusCode.Should().Be(HttpStatusCode.OK, prRaw);

        var prWrapper = JsonSerializer.Deserialize<JsonElement>(prRaw, JsonOptions).GetProperty("data");
        var generatedBarcodes = prWrapper.GetProperty("generatedBarcodes").EnumerateArray().ToList();
        generatedBarcodes.Should().HaveCount(3);

        var generatedCodes = generatedBarcodes.Select(b => b.GetProperty("code").GetString()!).ToList();
        generatedCodes.Should().OnlyHaveUniqueItems();

        foreach (var bc in generatedBarcodes)
        {
            bc.GetProperty("kind").GetString().Should().Be(BarcodeKinds.Unit);
            bc.GetProperty("qty").GetDecimal().Should().Be(1m);
            ReadLong(bc.GetProperty("materialId")).Should().Be(fx.UnitMaterialId);
            bc.GetProperty("lotNo").GetString().Should().Be("LOT-UNIT-01");
            bc.GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock);
            ReadLong(bc.GetProperty("warehouseId")).Should().Be(fx.Wh1Id);
            ReadLong(bc.GetProperty("locationId")).Should().Be(fx.Loc1AId);
            bc.GetProperty("sourcePage").GetString().Should().Be(PurchaseDocTypes.Order);
            ReadLong(bc.GetProperty("sourceId")).Should().Be(poId);
            ReadLong(bc.GetProperty("sourceLineId")).Should().Be(poLineId);
            bc.GetProperty("expireDate").ValueKind.Should().NotBe(JsonValueKind.Null);
        }

        var prDoc = prWrapper.GetProperty("data").GetProperty("document");
        var prId = ReadLong(prDoc.GetProperty("id"));
        var prNo = prDoc.GetProperty("docNo").GetString()!;
        var docBarcodes = prDoc.GetProperty("barcodes").EnumerateArray().ToList();
        docBarcodes.Should().HaveCount(3);
        docBarcodes.Select(b => b.GetProperty("barcodeCode").GetString()!).Should().BeEquivalentTo(generatedCodes);

        // 3. 幂等重放应返回同一批 3 个单品码，不重复生成
        var replayRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            prPayload,
            submitKey));
        var replayRaw = await replayRes.Content.ReadAsStringAsync();
        replayRes.StatusCode.Should().Be(HttpStatusCode.OK, replayRaw);
        var replayWrapper = JsonSerializer.Deserialize<JsonElement>(replayRaw, JsonOptions).GetProperty("data");
        replayWrapper.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        replayWrapper.GetProperty("generatedBarcodes").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()!)
            .Should().BeEquivalentTo(generatedCodes);

        // 4. 校验 bc_barcode、wms_pur_receipt_barcode、bc_barcode_log 与 inv_balance 落库及追溯完整
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var dbBarcodes = await db.Queryable<BcBarcode>()
                    .Where(b => b.MaterialId == fx.UnitMaterialId && !b.IsDeleted)
                    .ToListAsync();
                dbBarcodes.Should().HaveCount(3);
                dbBarcodes.Select(b => b.Code).Should().BeEquivalentTo(generatedCodes);
                foreach (var b in dbBarcodes)
                {
                    b.Kind.Should().Be(BarcodeKinds.Unit);
                    b.Qty.Should().Be(1m);
                    b.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
                    b.WarehouseId.Should().Be(fx.Wh1Id);
                    b.LocationId.Should().Be(fx.Loc1AId);
                    b.LotNo.Should().Be("LOT-UNIT-01");
                    b.ProduceDate.Should().NotBeNull();
                    b.ExpireDate.Should().Be(produceDate.AddDays(180));
                    b.InDate.Should().NotBeNull();
                    b.SourcePage.Should().Be(PurchaseDocTypes.Order);
                    b.SourceId.Should().Be(poId);
                    b.SourceLineId.Should().Be(poLineId);
                }

                var rcptBarcodes = await db.Queryable<WmsPurReceiptBarcode>()
                    .Where(rb => rb.HeaderId == prId && !rb.IsDeleted)
                    .ToListAsync();
                rcptBarcodes.Should().HaveCount(3);
                rcptBarcodes.Select(rb => rb.BarcodeCode).Should().BeEquivalentTo(generatedCodes);

                var bcIds = dbBarcodes.Select(b => b.Id).ToList();
                var logs = await db.Queryable<BcBarcodeLog>()
                    .Where(l => bcIds.Contains(l.BarcodeId) && !l.IsDeleted)
                    .ToListAsync();
                logs.Should().Contain(l => l.Action == BarcodeActions.Putaway && l.DocPage == PurchaseDocTypes.Receipt && l.DocNo == prNo);

                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.UnitMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1AId && b.LotNo == "LOT-UNIT-01");
                bal.Should().NotBeNull();
                bal.OnHand.Should().Be(3m);
            }
        }

        // 5. 支持现场一键补打其中一张生成的单品码（默认 bc_unit_label）
        var reprintRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/barcodes/{generatedCodes[0]}/reprint",
            token,
            new { copies = 1, remark = "PDA入库后单品码补打" },
            $"reprint-unit-{Guid.NewGuid():N}"));
        var reprintRaw = await reprintRes.Content.ReadAsStringAsync();
        reprintRes.StatusCode.Should().Be(HttpStatusCode.OK, reprintRaw);
        var printReq = JsonSerializer.Deserialize<JsonElement>(reprintRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("printRequest");
        printReq.GetProperty("templateCode").GetString().Should().Be("bc_unit_label");
        printReq.GetProperty("terminal").GetString().Should().Be("Pda");

        // 6. 无源其他入库 (oth_in) 手填 N=2 同样自动生成 2 个单品码并绑定到 oth_in 来源
        var othRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                noSource = true,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.UnitMaterialId,
                        uomId = fx.UomId,
                        qty = 2m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1BId,
                        autoGenerateUnitBarcodes = true
                    }
                }
            },
            $"oth-unit-gen-{Guid.NewGuid():N}"));
        var othRaw = await othRes.Content.ReadAsStringAsync();
        othRes.StatusCode.Should().Be(HttpStatusCode.OK, othRaw);
        var othWrapper = JsonSerializer.Deserialize<JsonElement>(othRaw, JsonOptions).GetProperty("data");
        var othGenerated = othWrapper.GetProperty("generatedBarcodes").EnumerateArray().ToList();
        othGenerated.Should().HaveCount(2);
        var othDocId = ReadLong(othWrapper.GetProperty("data").GetProperty("document").GetProperty("id"));
        var othLineId = ReadLong(othWrapper.GetProperty("data").GetProperty("document").GetProperty("lines")[0].GetProperty("id"));
        foreach (var bc in othGenerated)
        {
            bc.GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock);
            bc.GetProperty("sourcePage").GetString().Should().Be(OtherScrapDocTypes.OthIn);
            ReadLong(bc.GetProperty("sourceId")).Should().Be(othDocId);
            ReadLong(bc.GetProperty("sourceLineId")).Should().Be(othLineId);
        }
    }

    [Fact]
    public async Task PdaUnitMaterial_ManualQtyInvalid_DecimalZeroNegativeOrOverLimit_ShouldReturn422()
    {
        using var app = new PdaAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);

        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        foreach (var invalidQty in new[] { 1.5m, 0m, -2m, 501m })
        {
            var res = await client.SendAsync(Authorized(
                HttpMethod.Post,
                "/api/v1/pda/documents/oth_in/submit",
                token,
                new
                {
                    warehouseId = fx.Wh1Id,
                    noSource = true,
                    submitAndExecute = true,
                    lines = new[]
                    {
                        new
                        {
                            sort = 1,
                            materialId = fx.UnitMaterialId,
                            uomId = fx.UomId,
                            qty = invalidQty,
                            warehouseId = fx.Wh1Id,
                            locationId = fx.Loc1AId,
                            autoGenerateUnitBarcodes = true
                        }
                    }
                },
                $"oth-unit-invalid-{invalidQty}-{Guid.NewGuid():N}"));
            var raw = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, $"qty={invalidQty} raw={raw}");
        }

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var bcCount = await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == fx.UnitMaterialId && !b.IsDeleted)
                .CountAsync();
            bcCount.Should().Be(0);
        }
    }
}
