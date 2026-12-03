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
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Picking;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S1 拣货单（B1-03）、波次（B1-04）与 PDA 拣货/缺货/复核打包（B1-05）全链路集成测试。
/// </summary>
public sealed class PickingWaveAndPdaTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class PickingAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public PickingAppFactory()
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
                    services.AddSalesServices();
                    services.AddPickingServices();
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
            SalesSchemaMigrator.InitializeTables(db);
            await SalesSeeder.SeedAsync(db);
            PickingSchemaMigrator.InitializeTables(db);
            await PickingSeeder.SeedAsync(db);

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
        long CustomerId,
        long UomId,
        long Wh1Id,
        long Wh2Id,
        long LocA1Id,
        long LocA2Id,
        long LocB1Id,
        long LocWh2Id,
        long LotMaterialId,
        long ItemMaterialId);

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

    private static async Task SetParamAsync(
        HttpClient client,
        string token,
        string key,
        string scopeType,
        long scopeId,
        string value)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{key}/values", token, new
        {
            scopeType,
            scopeId,
            value
        }));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
    }

    private static long ReadLong(JsonElement el)
        => el.ValueKind == JsonValueKind.Number
            ? el.GetInt64()
            : long.Parse(el.GetString()!, CultureInfo.InvariantCulture);

    private static async Task<MasterFixture> SeedMasterFixtureAsync(PickingAppFactory app)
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

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..14],
                Name = "波次拣货测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();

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

            // 故意按倒序插入库位，验证拣货单按 LocationCode 升序生成 PickSeq
            var locB1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh1.Id,
                Code = "B-02-01",
                Name = "B区02排01位",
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
                Code = "A-01-02",
                Name = "A区01排02位",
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
                Code = "A-01-01",
                Name = "A区01排01位",
                IsDefault = true,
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
                Code = "C-01-01",
                Name = "二号仓01位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { locB1, locA2, locA1, locWh2 }).ExecuteCommandAsync();

            var lotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"MAT-L-{Guid.NewGuid():N}"[..16],
                Name = "批号成品",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = locA1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var itemMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"MAT-I-{Guid.NewGuid():N}"[..16],
                Name = "品号成品",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = locA1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { lotMat, itemMat }).ExecuteCommandAsync();

            return new MasterFixture(
                tenant.Id,
                adminUser.OrgId,
                adminUser.Id,
                customer.Id,
                uom.Id,
                wh1.Id,
                wh2.Id,
                locA1.Id,
                locA2.Id,
                locB1.Id,
                locWh2.Id,
                lotMat.Id,
                itemMat.Id);
        }
    }

    private static async Task<BcBarcode?> InboundAsync(
        PickingAppFactory app,
        MasterFixture fx,
        long warehouseId,
        long locationId,
        long materialId,
        string lotNo,
        decimal qty,
        DateTime? occurredAt = null,
        DateTime? expireDate = null,
        string? barcodeCode = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

        using (tenantCtx.Change(fx.TenantId))
        {
            BcBarcode? createdBarcode = null;
            List<BarcodePostingSpec>? barcodeSpecs = null;
            if (!string.IsNullOrWhiteSpace(barcodeCode))
            {
                var now = DateTime.UtcNow;
                createdBarcode = new BcBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    CreatedBy = fx.AdminUserId,
                    CreatedAt = now,
                    UpdatedBy = fx.AdminUserId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = barcodeCode,
                    Kind = BarcodeKinds.Lot,
                    MaterialId = materialId,
                    LotNo = lotNo,
                    Qty = qty,
                    UomId = fx.UomId,
                    FlowStatus = BarcodeFlowStatuses.Created,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = BarcodeQualityStatuses.Qualified,
                    ExpireDate = expireDate
                };
                await db.Insertable(createdBarcode).ExecuteCommandAsync();
                barcodeSpecs = [new BarcodePostingSpec(createdBarcode.Id, qty)];
            }

            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"pick-in-{Guid.NewGuid():N}",
                SourcePage = "pick_seed",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "PICK-SEED-IN",
                Action = "inbound",
                OccurredAt = occurredAt,
                Commands =
                [
                    PostingCommand.In(
                        new InventoryDimensionKey(materialId, warehouseId, locationId, lotNo),
                        qty,
                        InventoryChangeTypes.OtherInbound,
                        barcodes: barcodeSpecs,
                        expireDate: expireDate)
                ]
            });

            return createdBarcode;
        }
    }

    private static async Task<long> CreateAuditedSalesOrderAsync(
        HttpClient client,
        string token,
        MasterFixture fx,
        long warehouseId,
        params (long MaterialId, decimal Qty, long? LocationId, string? LotNo)[] lines)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
            lines = lines.Select(l => new
            {
                material_id = l.MaterialId.ToString(CultureInfo.InvariantCulture),
                uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                qty = l.Qty,
                warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
                location_id = l.LocationId?.ToString(CultureInfo.InvariantCulture),
                lot_no = l.LotNo
            }).ToArray()
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var orderId = ReadLong((await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 2 }));
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditRes.Content.ReadAsStringAsync());
        return orderId;
    }

    private static async Task<long> CreateAuditedSalesDeliveryAsync(
        HttpClient client,
        string token,
        MasterFixture fx,
        long warehouseId,
        string? carrier,
        params (long MaterialId, decimal Qty, long LocationId, string? LotNo)[] lines)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            carrier,
            lines = lines.Select(l => new
            {
                material_id = l.MaterialId.ToString(CultureInfo.InvariantCulture),
                uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                qty = l.Qty,
                warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
                location_id = l.LocationId.ToString(CultureInfo.InvariantCulture),
                lot_no = l.LotNo
            }).ToArray()
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var dlvId = ReadLong((await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 2 }));
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditRes.Content.ReadAsStringAsync());
        return dlvId;
    }

    [Fact]
    public async Task GeneratePickList_ShouldUseReservationsOrFifoFefo_SortByLocationCode_AndReleaseOnCancel()
    {
        using var app = new PickingAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        // 准备 3 个库位库存，按 B-02-01, A-01-02, A-01-01 分布，并配置 FEFO 效期排序
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocB1Id, fx.ItemMaterialId, string.Empty, 15m, DateTime.UtcNow.AddDays(-3));
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA2Id, fx.LotMaterialId, "LOT-LATE", 20m, DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(60));
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.LotMaterialId, "LOT-EARLY", 10m, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(10));

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 配置 FEFO 效期优先与启用预留
        await SetParamAsync(client, token, InventoryParamKeys.FifoOrder, ParamScopeTypes.Material, fx.LotMaterialId, "expire_date");
        await SetParamAsync(client, token, InventoryParamKeys.EnableReservation, ParamScopeTypes.Warehouse, fx.Wh1Id, "true");

        // 场景 A：已审核销售订单自带预留（LotMaterial 25 -> LOT-EARLY 10 + LOT-LATE 15；ItemMaterial 10）
        var orderA = await CreateAuditedSalesOrderAsync(
            client,
            token,
            fx,
            fx.Wh1Id,
            (fx.ItemMaterialId, 10m, null, null),
            (fx.LotMaterialId, 25m, null, null));

        var genResA = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/pick-lists/generate", token, new
        {
            sourcePage = SalesDocTypes.Order,
            sourceId = orderA,
            autoRelease = false
        }));
        genResA.StatusCode.Should().Be(HttpStatusCode.OK, await genResA.Content.ReadAsStringAsync());
        var pickA = (await genResA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var pickAId = ReadLong(pickA.GetProperty("id"));
        var linesA = pickA.GetProperty("lines").EnumerateArray().ToList();

        linesA.Should().HaveCount(3);
        // 严格按库位编码升序排序：A-01-01 -> A-01-02 -> B-02-01
        linesA.Select(l => l.GetProperty("locationCode").GetString()).Should().Equal("A-01-01", "A-01-02", "B-02-01");
        linesA.Select(l => l.GetProperty("pickSeq").GetInt32()).Should().Equal(1, 2, 3);
        // 复用原销售订单预留，ReservationOwnedByPick = false
        linesA.All(l => l.GetProperty("reservationId").ValueKind != JsonValueKind.Null).Should().BeTrue();
        linesA.All(l => !l.GetProperty("reservationOwnedByPick").GetBoolean()).Should().BeTrue();

        // 取消拣货单 A -> 归还原单预留（销售订单预留依然 active）
        var cancelARes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/pick-lists/{pickAId}/cancel", token, new { reason = "测试归还原单预留" }));
        cancelARes.StatusCode.Should().Be(HttpStatusCode.OK);
        var resPageA = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/reservations?sourcePage=sal_order&status=active", token));
        var activeResCountA = (await resPageA.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").GetArrayLength();
        activeResCountA.Should().Be(3);

        // 关闭订单 A 释放其预留以便场景 B
        var closeARes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new
        {
            ids = new[] { orderA },
            to = 3,
            opinion = "测试关闭释放预留"
        }));
        closeARes.StatusCode.Should().Be(HttpStatusCode.OK, await closeARes.Content.ReadAsStringAsync());

        // 场景 B：未开启预留时审核订单 B，再开启预留后生成拣货单 -> 由拣货单新建预留，取消时释放预留
        await SetParamAsync(client, token, InventoryParamKeys.EnableReservation, ParamScopeTypes.Warehouse, fx.Wh1Id, "false");
        var orderB = await CreateAuditedSalesOrderAsync(
            client,
            token,
            fx,
            fx.Wh1Id,
            (fx.LotMaterialId, 20m, null, null));

        await SetParamAsync(client, token, InventoryParamKeys.EnableReservation, ParamScopeTypes.Warehouse, fx.Wh1Id, "true");
        var genResB = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/pick-lists/generate", token, new
        {
            sourcePage = SalesDocTypes.Order,
            sourceId = orderB,
            autoRelease = true
        }));
        genResB.StatusCode.Should().Be(HttpStatusCode.OK, await genResB.Content.ReadAsStringAsync());
        var pickB = (await genResB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var pickBId = ReadLong(pickB.GetProperty("id"));
        var linesB = pickB.GetProperty("lines").EnumerateArray().ToList();
        linesB.Should().HaveCount(2);
        // FEFO 推荐先取 A-01-01 (LOT-EARLY 10) 再取 A-01-02 (LOT-LATE 10)
        linesB[0].GetProperty("lotNo").GetString().Should().Be("LOT-EARLY");
        linesB[1].GetProperty("lotNo").GetString().Should().Be("LOT-LATE");
        linesB.All(l => l.GetProperty("reservationOwnedByPick").GetBoolean()).Should().BeTrue();

        var balDuringPickB = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItemsB = (await balDuringPickB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItemsB.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(20m);

        // 取消拣货单 B -> 自动释放由拣货单新建的 20 预留
        var cancelBRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/pick-lists/{pickBId}/cancel", token, new { reason = "取消释放预留" }));
        cancelBRes.StatusCode.Should().Be(HttpStatusCode.OK, await cancelBRes.Content.ReadAsStringAsync());

        var balAfterCancelB = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItemsAfterB = (await balAfterCancelB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItemsAfterB.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(0m);
        balItemsAfterB.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(30m);
    }

    [Fact]
    public async Task Wave_AutoGroupByCarrierAndRoute_ReleaseSplitRollback_ShouldEnforcePickGuard()
    {
        using var app = new PickingAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.ItemMaterialId, string.Empty, 100m);
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocB1Id, fx.ItemMaterialId, string.Empty, 100m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 创建 3 张已审核发货单（分别归属顺丰与京东承运商）
        var dlv1 = await CreateAuditedSalesDeliveryAsync(client, token, fx, fx.Wh1Id, "SF", (fx.ItemMaterialId, 10m, fx.LocB1Id, null));
        var dlv2 = await CreateAuditedSalesDeliveryAsync(client, token, fx, fx.Wh1Id, "SF", (fx.ItemMaterialId, 15m, fx.LocA1Id, null));
        var dlv3 = await CreateAuditedSalesDeliveryAsync(client, token, fx, fx.Wh1Id, "JD", (fx.ItemMaterialId, 20m, fx.LocA1Id, null));

        // 1. 按承运商自动分组建波 -> 应生成 SF（2单）与 JD（1单）两个波次
        var autoRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/waves/auto-group", token, new
        {
            warehouseId = fx.Wh1Id,
            groupBy = "carrier",
            pickStrategy = "merge",
            orders = new[]
            {
                new { sourcePage = SalesDocTypes.Delivery, sourceId = dlv1, routeCode = "R-NORTH", carrier = "SF" },
                new { sourcePage = SalesDocTypes.Delivery, sourceId = dlv2, routeCode = "R-NORTH", carrier = "SF" },
                new { sourcePage = SalesDocTypes.Delivery, sourceId = dlv3, routeCode = "R-SOUTH", carrier = "JD" }
            }
        }));
        autoRes.StatusCode.Should().Be(HttpStatusCode.OK, await autoRes.Content.ReadAsStringAsync());
        var waves = (await autoRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        waves.Should().HaveCount(2);

        var sfWave = waves.First(w => w.GetProperty("carrier").GetString() == "SF");
        var sfWaveId = ReadLong(sfWave.GetProperty("id"));
        sfWave.GetProperty("orderCount").GetInt32().Should().Be(2);
        sfWave.GetProperty("totalQty").GetDecimal().Should().Be(25m);

        // 2. 释放 SF 波次（合并拣货单，按库位 A-01-01 -> B-02-01 排序）
        var relRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{sfWaveId}/release", token, new { pickStrategy = "merge" }));
        relRes.StatusCode.Should().Be(HttpStatusCode.OK, await relRes.Content.ReadAsStringAsync());
        var relWave = (await relRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        relWave.GetProperty("status").GetString().Should().Be("Released");
        var pickLists = relWave.GetProperty("pickLists").EnumerateArray().ToList();
        pickLists.Should().ContainSingle();
        var mergedPickId = ReadLong(pickLists[0].GetProperty("id"));

        // 3. 在未发生拣货前，拆分 dlv1 生成新波次
        var splitRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{sfWaveId}/split", token, new
        {
            orderIds = new[] { dlv1 },
            remark = "拆出急单"
        }));
        splitRes.StatusCode.Should().Be(HttpStatusCode.OK, await splitRes.Content.ReadAsStringAsync());
        var splitNewWave = (await splitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        splitNewWave.GetProperty("orderCount").GetInt32().Should().Be(1);
        splitNewWave.GetProperty("status").GetString().Should().Be("Draft");

        var sfAfterSplit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/waves/{sfWaveId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        sfAfterSplit.GetProperty("orderCount").GetInt32().Should().Be(1);

        // 4. 在未发生拣货前，波次回退至 Draft 成功
        var rbRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{sfWaveId}/rollback", token, new
        {
            targetStatus = "Draft",
            reason = "重新调整波次"
        }));
        rbRes.StatusCode.Should().Be(HttpStatusCode.OK, await rbRes.Content.ReadAsStringAsync());
        var rbWave = (await rbRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        rbWave.GetProperty("status").GetString().Should().Be("Draft");

        // 5. 创建并释放一个 2 单合并波次，执行其中 1 行拣货后，验证回退与拆分均被 422 拦截
        var dlv4 = await CreateAuditedSalesDeliveryAsync(client, token, fx, fx.Wh1Id, "EMS", (fx.ItemMaterialId, 5m, fx.LocA1Id, null));
        var dlv5 = await CreateAuditedSalesDeliveryAsync(client, token, fx, fx.Wh1Id, "EMS", (fx.ItemMaterialId, 5m, fx.LocB1Id, null));
        var emsCreate = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/waves", token, new
        {
            warehouseId = fx.Wh1Id,
            groupBy = "route",
            routeCode = "R-EMS",
            pickStrategy = "merge",
            orders = new[]
            {
                new { sourcePage = SalesDocTypes.Delivery, sourceId = dlv4 },
                new { sourcePage = SalesDocTypes.Delivery, sourceId = dlv5 }
            }
        }));
        emsCreate.StatusCode.Should().Be(HttpStatusCode.OK, await emsCreate.Content.ReadAsStringAsync());
        var emsWaveId = ReadLong((await emsCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var emsRel = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{emsWaveId}/release", token, new { }));
        emsRel.StatusCode.Should().Be(HttpStatusCode.OK);
        var emsPickId = ReadLong((await emsRel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("pickLists")[0].GetProperty("id"));

        var emsPickDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/pick-lists/{emsPickId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var firstLineId = ReadLong(emsPickDetail.GetProperty("lines")[0].GetProperty("id"));
        var firstLocCode = emsPickDetail.GetProperty("lines")[0].GetProperty("locationCode").GetString()!;

        // 确认第 1 行拣货
        var pickExec = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{emsPickId}/pick-line", token, new
        {
            lineId = firstLineId,
            qty = 5m,
            locationCode = firstLocCode
        }, idempotencyKey: $"wave-pick-{Guid.NewGuid():N}"));
        pickExec.StatusCode.Should().Be(HttpStatusCode.OK, await pickExec.Content.ReadAsStringAsync());

        // 已开始拣货：回退返回 422
        var rbBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{emsWaveId}/rollback", token, new { targetStatus = "Draft" }));
        rbBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 已开始拣货：拆分返回 422
        var splitBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{emsWaveId}/split", token, new { orderIds = new[] { dlv4 } }));
        splitBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task PdaPicking_ScanLocationBarcode_ShortageTask_AndPackClosure_ShouldWorkEndToEnd()
    {
        using var app = new PickingAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        var bc1Code = $"BC-PK-A-{Guid.NewGuid():N}"[..16];
        var bc2Code = $"BC-PK-B-{Guid.NewGuid():N}"[..16];
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.LotMaterialId, "LOT-A1", 20m, DateTime.UtcNow.AddDays(-2), barcodeCode: bc1Code);
        await InboundAsync(app, fx, fx.Wh1Id, fx.LocB1Id, fx.LotMaterialId, "LOT-B1", 10m, DateTime.UtcNow.AddDays(-1), barcodeCode: bc2Code);

        using var client = app.CreateClient();
        var token = await LoginAsync(client, clientType: "app");

        var orderId = await CreateAuditedSalesOrderAsync(
            client,
            token,
            fx,
            fx.Wh1Id,
            (fx.LotMaterialId, 30m, null, null));

        // 建波并释放，验证拣货 + 打包闭环自动推进波次为 Completed
        var waveRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/waves", token, new
        {
            warehouseId = fx.Wh1Id,
            groupBy = "manual",
            pickStrategy = "merge",
            orders = new[] { new { sourcePage = SalesDocTypes.Order, sourceId = orderId } }
        }));
        waveRes.StatusCode.Should().Be(HttpStatusCode.OK, await waveRes.Content.ReadAsStringAsync());
        var waveId = ReadLong((await waveRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var relWaveRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{waveId}/release", token, new { }));
        relWaveRes.StatusCode.Should().Be(HttpStatusCode.OK, await relWaveRes.Content.ReadAsStringAsync());
        var pickId = ReadLong((await relWaveRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("pickLists")[0].GetProperty("id"));

        // 1. PDA 待拣列表与详情
        var todosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/picking/todos?mode=pick", token));
        todosRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var todoItems = (await todosRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        todoItems.Should().Contain(x => ReadLong(x.GetProperty("id")) == pickId);

        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/picking/{pickId}", token));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var lines = (await detailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(2);
        lines[0].GetProperty("locationCode").GetString().Should().Be("A-01-01");
        lines[1].GetProperty("locationCode").GetString().Should().Be("B-02-01");

        var line1Id = ReadLong(lines[0].GetProperty("id"));
        var line2Id = ReadLong(lines[1].GetProperty("id"));

        // 2. 扫错库位被 422 拦截
        var wrongLocRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", token, new
        {
            lineId = line1Id,
            qty = 20m,
            locationCode = "B-02-01",
            barcodeCode = bc1Code
        }, idempotencyKey: $"wrong-loc-{Guid.NewGuid():N}"));
        wrongLocRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 超拣被 422 拦截
        var overPickRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", token, new
        {
            lineId = line1Id,
            qty = 25m,
            locationCode = "A-01-01",
            barcodeCode = bc1Code
        }, idempotencyKey: $"over-pick-{Guid.NewGuid():N}"));
        overPickRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 4. 正确扫库位+条码拣货第 1 行 (20) 并验证幂等重放
        var idempKey1 = $"pick-l1-{Guid.NewGuid():N}";
        var okPick1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", token, new
        {
            lineId = line1Id,
            qty = 20m,
            locationCode = "A-01-01",
            barcodeCode = bc1Code
        }, idempotencyKey: idempKey1));
        okPick1.StatusCode.Should().Be(HttpStatusCode.OK, await okPick1.Content.ReadAsStringAsync());

        var replayPick1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", token, new
        {
            lineId = line1Id,
            qty = 20m,
            locationCode = "A-01-01",
            barcodeCode = bc1Code
        }, idempotencyKey: idempKey1));
        replayPick1.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replayPick1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 5. 第 2 行拣 6 件 + 上报缺货 4 件 -> 写 wms_pick_shortage 且允许缺货完结拣货 (Status = Picked)
        var okPick2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", token, new
        {
            lineId = line2Id,
            qty = 6m,
            locationCode = "B-02-01",
            barcodeCode = bc2Code
        }, idempotencyKey: $"pick-l2-{Guid.NewGuid():N}"));
        okPick2.StatusCode.Should().Be(HttpStatusCode.OK, await okPick2.Content.ReadAsStringAsync());

        var shortRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/shortage", token, new
        {
            lineId = line2Id,
            shortQty = 4m,
            reason = "货位实物破损",
            createTask = true
        }, idempotencyKey: $"short-l2-{Guid.NewGuid():N}"));
        shortRes.StatusCode.Should().Be(HttpStatusCode.OK, await shortRes.Content.ReadAsStringAsync());
        var afterShort = (await shortRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("data");
        afterShort.GetProperty("status").GetString().Should().Be("Picked");
        afterShort.GetProperty("totalPickedQty").GetDecimal().Should().Be(26m);
        afterShort.GetProperty("totalShortQty").GetDecimal().Should().Be(4m);
        var shortages = afterShort.GetProperty("shortages").EnumerateArray().ToList();
        shortages.Should().ContainSingle(s => s.GetProperty("reason").GetString() == "货位实物破损" && s.GetProperty("shortQty").GetDecimal() == 4m);
        shortages[0].GetProperty("taskId").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 6. 复核打包 -> 写 wms_pack_record，拣货单推进为 Packed，波次推进为 Completed
        var packRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pack", token, new
        {
            carrier = "顺丰速运",
            trackingNo = "SF20261203001",
            boxCount = 2,
            weightKg = 15.5m,
            remark = "复核打包完成"
        }, idempotencyKey: $"pack-{Guid.NewGuid():N}"));
        packRes.StatusCode.Should().Be(HttpStatusCode.OK, await packRes.Content.ReadAsStringAsync());
        var afterPack = (await packRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("data");
        afterPack.GetProperty("status").GetString().Should().Be("Packed");
        var packRecords = afterPack.GetProperty("packRecords").EnumerateArray().ToList();
        packRecords.Should().ContainSingle(r => r.GetProperty("trackingNo").GetString() == "SF20261203001" && r.GetProperty("boxCount").GetInt32() == 2);

        var waveAfterPack = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/waves/{waveId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        waveAfterPack.GetProperty("status").GetString().Should().Be("Completed");
    }

    [Fact]
    public async Task WarehouseDataScope_ShouldFilterListAndBlockUnauthorizedWarehouseAccessWith403()
    {
        using var app = new PickingAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);

        await InboundAsync(app, fx, fx.Wh1Id, fx.LocA1Id, fx.ItemMaterialId, string.Empty, 30m);
        await InboundAsync(app, fx, fx.Wh2Id, fx.LocWh2Id, fx.ItemMaterialId, string.Empty, 30m);

        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 在一号仓与二号仓各生成一张拣货单和波次
        var ordWh1 = await CreateAuditedSalesOrderAsync(client, adminToken, fx, fx.Wh1Id, (fx.ItemMaterialId, 10m, fx.LocA1Id, null));
        var ordWh2 = await CreateAuditedSalesOrderAsync(client, adminToken, fx, fx.Wh2Id, (fx.ItemMaterialId, 10m, fx.LocWh2Id, null));

        var pick1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/pick-lists/generate", adminToken, new { sourcePage = SalesDocTypes.Order, sourceId = ordWh1, autoRelease = true }));
        var pick1Id = ReadLong((await pick1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var pick2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/pick-lists/generate", adminToken, new { sourcePage = SalesDocTypes.Order, sourceId = ordWh2, autoRelease = true }));
        var pick2Id = ReadLong((await pick2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var wave2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/wms/waves", adminToken, new
        {
            warehouseId = fx.Wh2Id,
            groupBy = "manual",
            pickStrategy = "merge",
            orders = new[] { new { sourcePage = SalesDocTypes.Order, sourceId = ordWh2 } }
        }));
        var wave2Id = ReadLong((await wave2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        // 获取拣货与波次菜单权限并创建仅授权一号仓（Wh1Id）的操作员
        List<long> menuIds;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                menuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && (m.Path == "/wms" || m.Path == "/wms/pick-lists" || m.Path == "/wms/waves"
                        || (m.PermissionCode != null && (m.PermissionCode.StartsWith("wms:pick:") || m.PermissionCode.StartsWith("wms:wave:")))))
                    .Select(m => m.Id)
                    .ToListAsync();
            }
        }

        var roleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/roles", adminToken, new
        {
            name = "一号仓拣货员",
            code = $"wh1_picker_{Guid.NewGuid():N}"[..16],
            dataScope = DataScopeType.All,
            sort = 10,
            status = 1,
            menuIds
        }));
        roleRes.StatusCode.Should().Be(HttpStatusCode.OK, await roleRes.Content.ReadAsStringAsync());
        var roleId = ReadLong((await roleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        var account = $"wh1_op_{Guid.NewGuid():N}"[..14];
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

        // 1. 列表仅可见 Wh1Id，不可见 Wh2Id
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/wms/pick-lists", wh1Token));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var visibleIds = (await listRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")
            .EnumerateArray()
            .Select(x => ReadLong(x.GetProperty("id")))
            .ToList();
        visibleIds.Should().Contain(pick1Id);
        visibleIds.Should().NotContain(pick2Id);

        // 2. 越权读取/操作 Wh2Id 拣货单与波次均返回 403
        var getPick2 = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/pick-lists/{pick2Id}", wh1Token));
        getPick2.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var cancelPick2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/wms/pick-lists/{pick2Id}/cancel", wh1Token, new { }));
        cancelPick2.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var getWave2 = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/wms/waves/{wave2Id}", wh1Token));
        getWave2.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
