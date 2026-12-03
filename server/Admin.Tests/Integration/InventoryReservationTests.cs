using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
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
/// S1 库存预留（B1-01）与销售订单/发货单预留策略（B1-02）集成测试。
/// </summary>
public sealed class InventoryReservationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class ReservationAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public ReservationAppFactory()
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

    private sealed record TestFixture(
        long TenantId,
        long OrgId,
        long UserId,
        long CustomerId,
        long WarehouseId,
        long Location1Id,
        long Location2Id,
        long UomId,
        long ItemMaterialId,
        long LotMaterialId);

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

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123",
            client = "web"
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

    private static async Task<TestFixture> SeedFixtureAsync(ReservationAppFactory app)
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
                Name = "个",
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
                Name = "预留测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();

            var wh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"WH-RES-{Guid.NewGuid():N}"[..14],
                Name = "预留测试主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wh).ExecuteCommandAsync();

            var loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh.Id,
                Code = "R-01-01",
                Name = "预留01位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                WarehouseId = wh.Id,
                Code = "R-01-02",
                Name = "预留02位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1, loc2 }).ExecuteCommandAsync();

            var matItem = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"MAT-I-{Guid.NewGuid():N}"[..16],
                Name = "标准品号成品",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matLot = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = adminUser.OrgId,
                Code = $"MAT-L-{Guid.NewGuid():N}"[..16],
                Name = "批次管控成品",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matItem, matLot }).ExecuteCommandAsync();

            return new TestFixture(
                tenant.Id,
                adminUser.OrgId,
                adminUser.Id,
                customer.Id,
                wh.Id,
                loc1.Id,
                loc2.Id,
                uom.Id,
                matItem.Id,
                matLot.Id);
        }
    }

    private static async Task InboundAsync(
        ReservationAppFactory app,
        TestFixture fx,
        long materialId,
        long locationId,
        string lotNo,
        decimal qty,
        DateTime? occurredAt = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (tenantCtx.Change(fx.TenantId))
        {
            var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"res-in-{Guid.NewGuid():N}",
                SourcePage = "res_seed",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "RES-SEED-IN",
                Action = "inbound",
                OccurredAt = occurredAt,
                Commands =
                [
                    PostingCommand.In(
                        new InventoryDimensionKey(materialId, fx.WarehouseId, locationId, lotNo),
                        qty,
                        InventoryChangeTypes.OtherInbound)
                ]
            });
        }
    }

    private static long ReadLong(JsonElement el)
        => el.ValueKind == JsonValueKind.Number
            ? el.GetInt64()
            : long.Parse(el.GetString()!, CultureInfo.InvariantCulture);

    [Fact]
    public void LegacyInvBalanceSchema_ShouldMigrateReservedColumnAndCreateReservationTableIdempotently()
    {
        var cs = $"Data Source=legacy-inv-res-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();

        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        db.Ado.ExecuteCommand("""
            CREATE TABLE "inv_balance" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL,
                "material_id" INTEGER NOT NULL,
                "warehouse_id" INTEGER NOT NULL,
                "location_id" INTEGER NOT NULL,
                "lot_no" TEXT NOT NULL,
                "on_hand" REAL NOT NULL,
                "locked" REAL NOT NULL,
                "needs_check" INTEGER NOT NULL,
                "first_in_date" TEXT NULL,
                "version" INTEGER NOT NULL
            );

            INSERT INTO "inv_balance" ("id", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted", "material_id", "warehouse_id", "location_id", "lot_no", "on_hand", "locked", "needs_check", "version")
            VALUES (1, 1001, 1, '2026-12-01 00:00:00', 1, '2026-12-01 00:00:00', 0, 10, 20, 30, '', 50, 5, 0, 1);
            """);

        InventorySchemaMigrator.InitializeTables(db);
        InventorySchemaMigrator.InitializeTables(db); // 幂等二次执行

        db.DbMaintenance.IsAnyColumn("inv_balance", "reserved", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("inv_reservation", false).Should().BeTrue();

        var bal = db.Queryable<InvBalance>().Where(b => b.Id == 1).First();
        bal.Should().NotBeNull();
        bal.Reserved.Should().Be(0m);
        bal.Available.Should().Be(45m);
    }

    [Fact]
    public async Task ReservationLifecycle_ReserveConsumeReleaseExpire_ShouldConserveAvailable()
    {
        using var app = new ReservationAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        await InboundAsync(app, fx, fx.ItemMaterialId, fx.Location1Id, string.Empty, 100m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 先锁定 20 -> Available = 80
        var lockRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/locks", token, new
        {
            materialId = fx.ItemMaterialId,
            warehouseId = fx.WarehouseId,
            locationId = fx.Location1Id,
            qty = 20m,
            reason = InventoryLockReasons.AdminFreeze,
            detailReason = "测试锁定",
            idempotencyKey = $"lock-{Guid.NewGuid():N}"
        }));
        lockRes.StatusCode.Should().Be(HttpStatusCode.OK, await lockRes.Content.ReadAsStringAsync());

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var resSvc = scope.ServiceProvider.GetRequiredService<IInventoryReservationService>();

        InvReservationDto r1;
        InvReservationDto r2Overdue;
        using (tenantCtx.Change(fx.TenantId))
        {
            // 预留 30 -> Available = 50
            r1 = await resSvc.ReserveAsync(new ReserveStockRequest
            {
                MaterialId = fx.ItemMaterialId,
                WarehouseId = fx.WarehouseId,
                LocationId = fx.Location1Id,
                Qty = 30m,
                SourcePage = "sal_order",
                SourceId = 9001,
                SourceLineId = 90011,
                SourceNo = "SO-TEST-001",
                Remark = "第一笔预留"
            });
            r1.ReservedQty.Should().Be(30m);
            r1.RemainingQty.Should().Be(30m);
            r1.Status.Should().Be(InventoryReservationStatuses.Active);

            // 超可用预留 60 (> 50) 应被拒绝 422
            var overAct = () => resSvc.ReserveAsync(new ReserveStockRequest
            {
                MaterialId = fx.ItemMaterialId,
                WarehouseId = fx.WarehouseId,
                LocationId = fx.Location1Id,
                Qty = 60m,
                SourcePage = "sal_order",
                SourceId = 9002,
                SourceLineId = 90021,
                SourceNo = "SO-TEST-002"
            });
            await overAct.Should().ThrowAsync<BizException>();

            // 消耗 10 -> r1 剩余 20，Available = 60
            var consumed = await resSvc.ConsumeAsync(new ConsumeReservationRequest
            {
                ReservationId = r1.Id,
                MaterialId = fx.ItemMaterialId,
                WarehouseId = fx.WarehouseId,
                LocationId = fx.Location1Id,
                Qty = 10m
            });
            consumed.Should().ContainSingle(c => c.ReservationId == r1.Id && c.Qty == 10m);

            // 创建已过期预留 10 -> Reserved = 30, Available = 50
            r2Overdue = await resSvc.ReserveAsync(new ReserveStockRequest
            {
                MaterialId = fx.ItemMaterialId,
                WarehouseId = fx.WarehouseId,
                LocationId = fx.Location1Id,
                Qty = 10m,
                SourcePage = "mes_work_order",
                SourceId = 9003,
                SourceLineId = 90031,
                SourceNo = "WO-OVERDUE-001",
                ExpiresAt = DateTime.UtcNow.AddHours(-1)
            });
        }

        // API 释放 r1 的 5 -> r1 剩余 15
        var relRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/inventory/reservations/{r1.Id}/release",
            token,
            new { qty = 5m, remark = "部分手动释放" }));
        relRes.StatusCode.Should().Be(HttpStatusCode.OK, await relRes.Content.ReadAsStringAsync());
        var relDto = (await relRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        relDto.GetProperty("releasedQty").GetDecimal().Should().Be(5m);
        relDto.GetProperty("remainingQty").GetDecimal().Should().Be(15m);
        relDto.GetProperty("status").GetString().Should().Be("active");

        // API 清理过期预留 -> r2Overdue 变为 expired，Reserved = 15, Available = 100 - 20 - 15 = 65
        var expRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/reservations/expire", token, new { }));
        expRes.StatusCode.Should().Be(HttpStatusCode.OK, await expRes.Content.ReadAsStringAsync());
        var expData = (await expRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        expData.GetProperty("expiredCount").GetInt32().Should().Be(1);

        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ItemMaterialId}", token));
        balRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var balItem = (await balRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        balItem.GetProperty("onHand").GetDecimal().Should().Be(100m);
        balItem.GetProperty("locked").GetDecimal().Should().Be(20m);
        balItem.GetProperty("reserved").GetDecimal().Should().Be(15m);
        balItem.GetProperty("available").GetDecimal().Should().Be(65m);

        var pageRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/reservations?materialId={fx.ItemMaterialId}", token));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        items.Should().Contain(x => ReadLong(x.GetProperty("id")) == r2Overdue.Id && x.GetProperty("status").GetString() == "expired");
    }

    [Fact]
    public async Task ConcurrentReservations_ShouldNeverOverReserve()
    {
        using var app = new ReservationAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        await InboundAsync(app, fx, fx.ItemMaterialId, fx.Location1Id, string.Empty, 50m);

        var tasks = Enumerable.Range(1, 10).Select(async idx =>
        {
            await using var scope = app.Factory.Services.CreateAsyncScope();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var resSvc = scope.ServiceProvider.GetRequiredService<IInventoryReservationService>();
            using (tenantCtx.Change(fx.TenantId))
            {
                try
                {
                    await resSvc.ReserveAsync(new ReserveStockRequest
                    {
                        MaterialId = fx.ItemMaterialId,
                        WarehouseId = fx.WarehouseId,
                        LocationId = fx.Location1Id,
                        Qty = 10m,
                        SourcePage = "sal_order",
                        SourceId = 8000 + idx,
                        SourceLineId = 80000 + idx,
                        SourceNo = $"SO-CONC-{idx:D2}"
                    });
                    return true;
                }
                catch (BizException)
                {
                    return false;
                }
            }
        });

        var outcomes = await Task.WhenAll(tasks);
        outcomes.Count(x => x).Should().Be(5);
        outcomes.Count(x => !x).Should().Be(5);

        await using var checkScope = app.Factory.Services.CreateAsyncScope();
        var db = checkScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (checkScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId))
        {
            var bal = await db.Queryable<InvBalance>()
                .Where(b => b.MaterialId == fx.ItemMaterialId && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.Location1Id)
                .FirstAsync();
            bal.Reserved.Should().Be(50m);
            bal.Available.Should().Be(0m);
        }
    }

    [Fact]
    public async Task PostingKernel_ReservationConsumeAndReverse_AndConsistencyRuleC05_ShouldWork()
    {
        using var app = new ReservationAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        await InboundAsync(app, fx, fx.ItemMaterialId, fx.Location1Id, string.Empty, 100m);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var resSvc = scope.ServiceProvider.GetRequiredService<IInventoryReservationService>();
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
        var consistency = scope.ServiceProvider.GetRequiredService<IInventoryConsistencyService>();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (tenantCtx.Change(fx.TenantId))
        {
            var dim = new InventoryDimensionKey(fx.ItemMaterialId, fx.WarehouseId, fx.Location1Id, string.Empty);
            var r = await resSvc.ReserveAsync(new ReserveStockRequest
            {
                MaterialId = fx.ItemMaterialId,
                WarehouseId = fx.WarehouseId,
                LocationId = fx.Location1Id,
                Qty = 60m,
                SourcePage = "wms_pick_list",
                SourceId = 7001,
                SourceLineId = 70011,
                SourceNo = "PK-7001"
            });

            // 1. 未预留单据试图出库 50（当前可用 40）-> 422 拦截
            var unreservedFail = () => kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"out-unres-fail-{Guid.NewGuid():N}",
                SourcePage = "other_outbound",
                SourceId = 101,
                Action = "outbound",
                Commands = [PostingCommand.Out(dim, 50m, InventoryChangeTypes.OtherOutbound)]
            });
            await unreservedFail.Should().ThrowAsync<BizException>();

            // 2. 未预留单据出库 40（仅动用未预留可用量）-> 成功
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"out-unres-ok-{Guid.NewGuid():N}",
                SourcePage = "other_outbound",
                SourceId = 102,
                Action = "outbound",
                Commands = [PostingCommand.Out(dim, 40m, InventoryChangeTypes.OtherOutbound)]
            });

            // 3. 持有预留的单据出库 60（指定来源预留）-> 消耗自身预留并扣减在库
            var reservedOut = await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"out-res-ok-{Guid.NewGuid():N}",
                SourcePage = "wms_pick_list",
                SourceId = 7001,
                Action = "outbound",
                Commands =
                [
                    PostingCommand.Out(
                        dim,
                        60m,
                        InventoryChangeTypes.SalesOutbound,
                        consumeReservationSourcePage: "wms_pick_list",
                        consumeReservationSourceId: 7001,
                        consumeReservationSourceLineId: 70011)
                ]
            });

            var balAfterOut = await db.Queryable<InvBalance>().Where(b => b.MaterialId == fx.ItemMaterialId).FirstAsync();
            balAfterOut.OnHand.Should().Be(0m);
            balAfterOut.Reserved.Should().Be(0m);

            var resAfterOut = await db.Queryable<InvReservation>().Where(x => x.Id == r.Id).FirstAsync();
            resAfterOut.Status.Should().Be(InventoryReservationStatuses.Consumed);
            resAfterOut.ConsumedQty.Should().Be(60m);

            // 4. 冲销预留出库：预留未释放 -> 恢复预留 60 与在库 60
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"rev-res-out-{Guid.NewGuid():N}",
                SourcePage = "wms_pick_list",
                SourceId = 7001,
                Action = "reverse",
                Commands = [PostingCommand.Reverse(reservedOut.PostingId, "反审出库恢复预留")]
            });

            var balAfterRev = await db.Queryable<InvBalance>().Where(b => b.MaterialId == fx.ItemMaterialId).FirstAsync();
            balAfterRev.OnHand.Should().Be(60m);
            balAfterRev.Reserved.Should().Be(60m);
            balAfterRev.Available.Should().Be(0m);

            var resAfterRev = await db.Queryable<InvReservation>().Where(x => x.Id == r.Id).FirstAsync();
            resAfterRev.Status.Should().Be(InventoryReservationStatuses.Active);
            resAfterRev.ConsumedQty.Should().Be(0m);

            // 5. 部分消耗 20 后释放剩余 40（变为 released），再冲销 20 -> 预留已释放不再恢复预留，直接退回可用量
            var partialOut = await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"out-res-part-{Guid.NewGuid():N}",
                SourcePage = "wms_pick_list",
                SourceId = 7001,
                Action = "outbound",
                Commands =
                [
                    PostingCommand.Out(
                        dim,
                        20m,
                        InventoryChangeTypes.SalesOutbound,
                        consumeReservationId: r.Id)
                ]
            });
            await resSvc.ReleaseByIdAsync(r.Id, null, "剩余释放");
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"rev-res-part-{Guid.NewGuid():N}",
                SourcePage = "wms_pick_list",
                SourceId = 7001,
                Action = "reverse",
                Commands = [PostingCommand.Reverse(partialOut.PostingId, "释放后冲销退回可用")]
            });

            var balAfterReleaseRev = await db.Queryable<InvBalance>().Where(b => b.MaterialId == fx.ItemMaterialId).FirstAsync();
            balAfterReleaseRev.OnHand.Should().Be(60m);
            balAfterReleaseRev.Reserved.Should().Be(0m);
            balAfterReleaseRev.Available.Should().Be(60m);

            // 6. C-05 一致性核对：正常应通过；人为篡改 reserved 后应检测不一致并标记待核
            var okCheck = await consistency.RunCheckAsync();
            okCheck.Results.Should().Contain(x => x.RuleCode == "C-05" && x.Status == InventoryCheckStatuses.Pass);

            await db.Updateable<InvBalance>()
                .SetColumns(b => b.Reserved == 12m)
                .Where(b => b.Id == balAfterReleaseRev.Id)
                .ExecuteCommandAsync();

            var badCheck = await consistency.RunCheckAsync();
            badCheck.Results.Should().Contain(x => x.RuleCode == "C-05" && x.Status == InventoryCheckStatuses.Mismatch && x.MarkedNeedsCheck);
            var flagged = await db.Queryable<InvBalance>().Where(b => b.Id == balAfterReleaseRev.Id).FirstAsync();
            flagged.NeedsCheck.Should().BeTrue();
        }
    }

    [Fact]
    public async Task SalesFlow_WhenReservationDisabled_ShouldKeepLegacyDirectPath()
    {
        using var app = new ReservationAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        await InboundAsync(app, fx, fx.ItemMaterialId, fx.Location1Id, string.Empty, 50m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // inv.enable_reservation 默认 false：允许订单 qty=100 审核通过（尽管在库仅 50），且不生成 inv_reservation
        var createOrd = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.ItemMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 100m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        createOrd.StatusCode.Should().Be(HttpStatusCode.OK, await createOrd.Content.ReadAsStringAsync());
        var ordData = (await createOrd.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = ReadLong(ordData.GetProperty("id"));
        var orderLineId = ReadLong(ordData.GetProperty("lines")[0].GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var resPage = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/reservations?materialId={fx.ItemMaterialId}", token));
        var resItems = (await resPage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        resItems.Should().BeEmpty();

        // 转发货单 50 并审核出库成功
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty = 50m } }
        }));
        convRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dlvId = ReadLong((await convRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ItemMaterialId}", token));
        var bal = (await balRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        bal.GetProperty("onHand").GetDecimal().Should().Be(0m);
        bal.GetProperty("reserved").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task SalesFlow_WhenReservationEnabled_ShouldReserveOnOrderAudit_ConsumeOnDelivery_BlockUnreserved_RestoreOnUnaudit_ReleaseOnClose()
    {
        using var app = new ReservationAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);

        // Lot1（早入库 30）与 Lot2（晚入库 40），合计 70
        await InboundAsync(app, fx, fx.LotMaterialId, fx.Location1Id, "LOT-01", 30m, DateTime.UtcNow.AddDays(-2));
        await InboundAsync(app, fx, fx.LotMaterialId, fx.Location2Id, "LOT-02", 40m, DateTime.UtcNow.AddDays(-1));

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 开启仓库维度 inv.enable_reservation = true
        await SetParamAsync(client, token, InventoryParamKeys.EnableReservation, ParamScopeTypes.Warehouse, fx.WarehouseId, "true");

        // 1. 订单请求 80 (> 可用 70) -> 审核被 422 拒绝
        var overOrdRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 80m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        overOrdRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var overOrdId = ReadLong((await overOrdRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { overOrdId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var overAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { overOrdId }, to = 2 }));
        overAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overAuditRes.Content.ReadAsStringAsync());

        // 2. 订单 SO-1 请求 50 -> 审核通过并按 FIFO 预留 LOT-01(30) + LOT-02(20)，剩余可用仅 LOT-02(20)
        var ordRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        ordRes.StatusCode.Should().Be(HttpStatusCode.OK, await ordRes.Content.ReadAsStringAsync());
        var ordData = (await ordRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var orderId = ReadLong(ordData.GetProperty("id"));
        var orderLineId = ReadLong(ordData.GetProperty("lines")[0].GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var balAfterOrder = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItems1 = (await balAfterOrder.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems1.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(50m);
        balItems1.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(20m);

        // 3. 另一张无源/未预留发货单企图抢发 30（含 LOT-01 或超出未预留 20）-> 422 拦截
        var competeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 30m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-01"
                }
            }
        }));
        competeRes.StatusCode.Should().Be(HttpStatusCode.OK, await competeRes.Content.ReadAsStringAsync());
        var competeId = ReadLong((await competeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { competeId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var competeAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { competeId }, to = 2 }));
        competeAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await competeAuditRes.Content.ReadAsStringAsync());

        // 4. 创建关联 SO-1 的发货单 SD-1（LOT-01 30 + LOT-02 20）并审核过账 -> 消耗 SO-1 全部预留并扣减在库，SO-1 自动关闭
        var dlvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 30m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-01",
                    source_page = SalesDocTypes.Order,
                    source_id = orderId,
                    source_line_id = orderLineId
                },
                new
                {
                    material_id = fx.LotMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 20m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location2Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-02",
                    source_page = SalesDocTypes.Order,
                    source_id = orderId,
                    source_line_id = orderLineId
                }
            }
        }));
        dlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await dlvRes.Content.ReadAsStringAsync());
        var dlvId = ReadLong((await dlvRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var dlvAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 2 }));
        dlvAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await dlvAuditRes.Content.ReadAsStringAsync());

        var balAfterShip = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItems2 = (await balAfterShip.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems2.Sum(x => x.GetProperty("onHand").GetDecimal()).Should().Be(20m);
        balItems2.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(0m);
        balItems2.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(20m);

        // 5. 反审核发货单 SD-1 -> 库存回冲至 70，SO-1 恢复为已审核，且自动恢复 50 预留
        var unauditDlvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { dlvId }, to = 1 }));
        unauditDlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditDlvRes.Content.ReadAsStringAsync());

        var balAfterUnaudit = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItems3 = (await balAfterUnaudit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems3.Sum(x => x.GetProperty("onHand").GetDecimal()).Should().Be(70m);
        balItems3.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(50m);
        balItems3.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(20m);

        // 6. 关闭订单 SO-1 -> 自动释放全部剩余 50 预留，可用量恢复 70
        var closeOrdRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new
        {
            ids = new[] { orderId },
            to = 3,
            opinion = "客户取消剩余订单"
        }));
        closeOrdRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeOrdRes.Content.ReadAsStringAsync());

        var balAfterClose = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.LotMaterialId}", token));
        var balItems4 = (await balAfterClose.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems4.Sum(x => x.GetProperty("onHand").GetDecimal()).Should().Be(70m);
        balItems4.Sum(x => x.GetProperty("reserved").GetDecimal()).Should().Be(0m);
        balItems4.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(70m);

        // 7. 验证非批号物料下推 sal_order_to_delivery 全链路 + 订单反审核释放预留
        await InboundAsync(app, fx, fx.ItemMaterialId, fx.Location1Id, string.Empty, 25m);
        var itemOrdRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.ItemMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 25m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        itemOrdRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var itemOrdData = (await itemOrdRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var itemOrderId = ReadLong(itemOrdData.GetProperty("id"));
        var itemOrderLineId = ReadLong(itemOrdData.GetProperty("lines")[0].GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { itemOrderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { itemOrderId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 订单反审核 -> 释放预留 25
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { itemOrderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var balAfterOrdUnaudit = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ItemMaterialId}", token));
        var itemBal1 = (await balAfterOrdUnaudit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        itemBal1.GetProperty("reserved").GetDecimal().Should().Be(0m);
        itemBal1.GetProperty("available").GetDecimal().Should().Be(25m);

        // 重新审核建立预留 -> convert 转发货单 -> 审核出库消耗预留
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { itemOrderId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var convItemRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{itemOrderId}/convert", token, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = itemOrderId, sourceLineId = itemOrderLineId, qty = 25m } }
        }));
        convItemRes.StatusCode.Should().Be(HttpStatusCode.OK, await convItemRes.Content.ReadAsStringAsync());
        var itemDlvId = ReadLong((await convItemRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { itemDlvId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { itemDlvId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var balAfterItemShip = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ItemMaterialId}", token));
        var itemBal2 = (await balAfterItemShip.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        itemBal2.GetProperty("onHand").GetDecimal().Should().Be(0m);
        itemBal2.GetProperty("reserved").GetDecimal().Should().Be(0m);
    }
}
