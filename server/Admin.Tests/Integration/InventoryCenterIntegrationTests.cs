using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class InventoryCenterIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class InventoryAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public InventoryAppFactory()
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
                });
            });

            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            InventorySchemaMigrator.InitializeTables(db);
            InventorySeeder.SeedAsync(db).GetAwaiter().GetResult();
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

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
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { tenantCode = "default", account, password, client = "web" });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private sealed record InvFixture(
        long TenantId,
        long AdminUserId,
        MdUom UomPcs,
        MdUom UomKg,
        MdMaterial MatUnit,
        MdMaterial MatLot,
        MdMaterial MatItem,
        MdWarehouse Wh1,
        MdLocation Loc1,
        MdLocation Loc2,
        MdWarehouse Wh2,
        MdLocation Wh2Loc1,
        MdContainerType PalletType);

    private static async Task<InvFixture> SeedFixtureAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            var tenantId = tenant.Id;
            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var now = DateTime.UtcNow;

            var uomPcs = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "PCS",
                Name = "件",
                Precision = 0,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var uomKg = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "KG",
                Name = "千克",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdUom> { uomPcs, uomKg }).ExecuteCommandAsync();

            var matUnit = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-MAT-U",
                Name = "伺服驱动器",
                ControlType = MaterialControlTypes.Unit,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomPcs.Id,
                SafetyStock = 5m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matLot = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-MAT-L",
                Name = "改性树脂",
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomKg.Id,
                SafetyStock = 20m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matItem = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-MAT-I",
                Name = "散装钢珠",
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomKg.Id,
                SafetyStock = 10m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matUnit, matLot, matItem }).ExecuteCommandAsync();

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-WH1",
                Name = "主原料仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-WH2",
                Name = "线边分仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

            var loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WarehouseId = wh1.Id,
                Code = "WH1-A01",
                Name = "A区01位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WarehouseId = wh1.Id,
                Code = "WH1-B01",
                Name = "B区01位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2Loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WarehouseId = wh2.Id,
                Code = "WH2-A01",
                Name = "二仓A01位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1, loc2, wh2Loc1 }).ExecuteCommandAsync();

            var palletType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "INV-CT-PALLET",
                Name = "标准木托盘",
                Kind = ContainerKinds.Pallet,
                CapacityMode = ContainerCapacityModes.BarcodeCount,
                Capacity = 20m,
                AllowNested = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(palletType).ExecuteCommandAsync();

            return new InvFixture(
                tenantId, adminUser.Id, uomPcs, uomKg,
                matUnit, matLot, matItem,
                wh1, loc1, loc2, wh2, wh2Loc1, palletType);
        }
    }

    private static IDisposable ActAs(IServiceProvider sp, long tenantId, long userId)
    {
        var tenantCtx = sp.GetRequiredService<ICurrentTenant>();
        return tenantCtx.Change(tenantId);
    }

    private static async Task SetParamValueAsync(
        IServiceProvider sp,
        long tenantId,
        string key,
        string scopeType,
        long scopeId,
        string value)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysParamValue>()
                .Where(v => v.TenantId == tenantId && v.Key == key && v.ScopeType == scopeType && v.ScopeId == scopeId && !v.IsDeleted)
                .FirstAsync();

            if (existing is not null)
            {
                existing.Value = value;
                existing.UpdatedAt = DateTime.UtcNow;
                await db.Updateable(existing).UpdateColumns(v => new { v.Value, v.UpdatedAt }).ExecuteCommandAsync();
            }
            else
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Key = key,
                    ScopeType = scopeType,
                    ScopeId = scopeId,
                    Value = value,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        resolver.InvalidateCache(tenantId, key);
    }

    [Fact]
    public async Task Seeder_ShouldBeIdempotent_CreateMenusAnd16ChangeTypes_And_Enforce403()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();

        int menuCountAfterFirst;
        int dictDataCountAfterFirst;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                menuCountAfterFirst = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
                dictDataCountAfterFirst = await db.Queryable<SysDictData>().Where(d => !d.IsDeleted).CountAsync();
            }

            // 二次运行 DatabaseSeeder + InventorySeeder，行数应完全不变
            await DatabaseSeeder.SeedAsync(db);
            await InventorySeeder.SeedAsync(db);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var menuCountAfterSecond = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
                var dictDataCountAfterSecond = await db.Queryable<SysDictData>().Where(d => !d.IsDeleted).CountAsync();

                menuCountAfterSecond.Should().Be(menuCountAfterFirst);
                dictDataCountAfterSecond.Should().Be(dictDataCountAfterFirst);

                var invMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.Path != null && m.Path.StartsWith("/inventory"))
                    .ToListAsync();
                invMenus.Select(m => m.Path).Should().BeEquivalentTo(
                [
                    "/inventory",
                    "/inventory/balances",
                    "/inventory/ledger",
                    "/inventory/locks",
                    "/inventory/fifo-violations",
                    "/inventory/checks",
                    "/inventory/trace",
                    "/inventory/reports"
                ]);

                var defaultTenant = await db.Queryable<SysTenant>()
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .FirstAsync();
                var dictType = await db.Queryable<SysDictType>()
                    .Where(t => t.TenantId == defaultTenant.Id && t.Code == "inv_change_type" && !t.IsDeleted)
                    .FirstAsync();
                dictType.Should().NotBeNull();

                var items = await db.Queryable<SysDictData>()
                    .Where(d => d.TenantId == defaultTenant.Id && d.DictTypeId == dictType.Id && !d.IsDeleted)
                    .ToListAsync();
                items.Should().HaveCount(17);
                items.Should().Contain(i => i.Value == InventoryChangeTypes.OpeningInbound);

                // 创建仅拥有 inv:balance:select 的普通只读用户
                var rootOrg = await db.Queryable<SysOrg>()
                    .Where(o => o.TenantId == defaultTenant.Id && !o.IsDeleted)
                    .FirstAsync();
                var balMenu = invMenus.First(m => m.Path == "/inventory/balances");
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "现存量只读",
                    Code = "inv_bal_viewer",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(role).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    RoleId = role.Id,
                    MenuId = balMenu.Id,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "inv_viewer",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                    Name = "库存只读员",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = user.Id,
                    RoleId = role.Id,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        // 管理员拥有全部库存权限
        var adminToken = await LoginAsync(client);
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var perms = (await meRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms.Should().Contain(
        [
            "inv:balance:select",
            "inv:ledger:select",
            "inv:lock:select",
            "inv:lock:update",
            "inv:fifo:select",
            "inv:fifo:export",
            "inv:fifo:other",
            "inv:fifo:action:override",
            "inv:check:select",
            "inv:check:other",
            "inv:trace:select"
        ]);

        // 无权用户访问受控端点返回 403
        var viewerToken = await LoginAsync(client, "inv_viewer", "Pass@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/balances", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/ledger", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/locks", viewerToken, new
        {
            materialId = 1,
            warehouseId = 1,
            locationId = 1,
            qty = 1m,
            reason = "admin_freeze",
            detailReason = "test"
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/checks/run", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/fifo/violations/export", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/trace?direction=backward&docNo=X", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task StockExecution_Inbound_Precision_LockUnlock_Move_Transit_And_ContainerExpand_ShouldWork()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        // 生成容器和批号码
        var contRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", token, new
        {
            containerTypeId = fx.PalletType.Id,
            count = 1
        }));
        contRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var palletCode = (await contRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data")[0].GetProperty("code").GetString()!;

        var genLotRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            previewOnly = false,
            kind = "lot",
            materialId = fx.MatLot.Id,
            lotNo = "LOT-EX-01",
            totalQty = 25.50m,
            perPackQty = 25.50m
        }));
        genLotRes.StatusCode.Should().Be(HttpStatusCode.OK, await genLotRes.Content.ReadAsStringAsync());
        var lotBarcodeCode = (await genLotRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes")[0].GetProperty("code").GetString()!;

        using var scope = app.Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
        var stockExec = sp.GetRequiredService<IStockExecution>();
        var db = sp.GetRequiredService<ISqlSugarClient>();

        // 1. 单位精度校验（PCS precision=0 拒绝 1.5；KG precision=2 拒绝 1.234）
        await Assert.ThrowsAsync<BizException>(() => stockExec.InboundAsync(new StockInboundRequest
        {
            IdempotencyKey = "exec-prec-1",
            SourcePage = "other_inbound",
            SourceId = 1001,
            Lines = [new StockInboundLine { MaterialId = fx.MatItem.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, Qty = 1.234m }]
        }));

        // 2. 品号散装物料正常精度入库 + 暂收待检加锁
        var itemIn = await stockExec.InboundAsync(new StockInboundRequest
        {
            IdempotencyKey = "exec-item-in-1",
            SourcePage = "temp_receive",
            SourceId = 1002,
            SourceNo = "TR-001",
            ChangeType = InventoryChangeTypes.TempReceiveInbound,
            Lines =
            [
                new StockInboundLine
                {
                    MaterialId = fx.MatItem.Id,
                    WarehouseId = fx.Wh1.Id,
                    LocationId = fx.Loc1.Id,
                    Qty = 12.25m,
                    LockReason = InventoryLockReasons.QcPending,
                    DetailReason = "待来料检验"
                }
            ]
        });
        itemIn.Lines.Should().ContainSingle();
        var qcLockId = itemIn.Lines[0].LockId!.Value;

        // 待检锁定期间可用为 0，出库应拦截 422
        await Assert.ThrowsAsync<BizException>(() => stockExec.OutboundAsync(new StockOutboundRequest
        {
            IdempotencyKey = "exec-item-out-fail",
            SourcePage = "sales_outbound",
            SourceId = 1003,
            Lines = [new StockOutboundLine { MaterialId = fx.MatItem.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, Qty = 5m }]
        }));

        // 解锁后即可同仓移库 & 仓间调拨
        var unlockRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/inventory/locks/{qcLockId}/unlock",
            token,
            new { qty = 12.25m, reason = "来料检验合格放行" },
            idempotencyKey: "api-unlock-qc-1"));
        unlockRes.StatusCode.Should().Be(HttpStatusCode.OK, await unlockRes.Content.ReadAsStringAsync());

        // 跨仓用 MoveKind=move 应拦截 422
        await Assert.ThrowsAsync<BizException>(() => stockExec.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = "exec-cross-move-fail",
            SourcePage = "inv_move",
            SourceId = 1004,
            MoveKind = StockMoveKinds.Move,
            Lines = [new StockMoveLine { MaterialId = fx.MatItem.Id, FromWarehouseId = fx.Wh1.Id, FromLocationId = fx.Loc1.Id, ToWarehouseId = fx.Wh2.Id, ToLocationId = fx.Wh2Loc1.Id, Qty = 2m }]
        }));

        // 同仓移库 12.25 -> Loc2
        await stockExec.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = "exec-move-1",
            SourcePage = "inv_move",
            SourceId = 1005,
            SourceNo = "MV-001",
            MoveKind = StockMoveKinds.Move,
            Lines = [new StockMoveLine { MaterialId = fx.MatItem.Id, FromWarehouseId = fx.Wh1.Id, FromLocationId = fx.Loc1.Id, ToWarehouseId = fx.Wh1.Id, ToLocationId = fx.Loc2.Id, Qty = 12.25m }]
        });

        // 仓间调出 10 -> Wh2，再确认调入 Wh2Loc1
        var transitOut = await stockExec.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = "exec-transit-out-1",
            SourcePage = "inv_transfer",
            SourceId = 1006,
            SourceNo = "TF-001",
            MoveKind = StockMoveKinds.TransitOut,
            Lines = [new StockMoveLine { MaterialId = fx.MatItem.Id, FromWarehouseId = fx.Wh1.Id, FromLocationId = fx.Loc2.Id, ToWarehouseId = fx.Wh2.Id, Qty = 10m }]
        });
        var transitId = transitOut.Lines[0].InTransitId!.Value;

        await stockExec.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = "exec-transit-in-1",
            SourcePage = "inv_transfer",
            SourceId = 1006,
            SourceNo = "TF-001",
            MoveKind = StockMoveKinds.TransitIn,
            Lines = [new StockMoveLine { MaterialId = fx.MatItem.Id, FromWarehouseId = fx.Wh1.Id, FromLocationId = fx.Loc2.Id, ToWarehouseId = fx.Wh2.Id, ToLocationId = fx.Wh2Loc1.Id, Qty = 10m, InTransitId = transitId }]
        });

        // 3. 批号码入库并装箱 -> 通过容器码自动展开执行移库
        await stockExec.InboundAsync(new StockInboundRequest
        {
            IdempotencyKey = "exec-lot-in-1",
            SourcePage = "purchase_receipt",
            SourceId = 1007,
            SourceNo = "PR-001",
            Lines =
            [
                new StockInboundLine
                {
                    MaterialId = fx.MatLot.Id,
                    WarehouseId = fx.Wh1.Id,
                    LocationId = fx.Loc1.Id,
                    LotNo = "LOT-EX-01",
                    Qty = 25.50m,
                    BarcodeCodes = [lotBarcodeCode]
                }
            ]
        });

        var packRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{Uri.EscapeDataString(palletCode)}/pack",
            token,
            new { targetCodes = new[] { lotBarcodeCode }, remark = "入托盘" }));
        packRes.StatusCode.Should().Be(HttpStatusCode.OK, await packRes.Content.ReadAsStringAsync());

        // 传容器码自动展开移库 Wh1/Loc1 -> Wh1/Loc2
        var containerMove = await stockExec.MoveAsync(new StockMoveRequest
        {
            IdempotencyKey = "exec-container-move-1",
            SourcePage = "inv_move",
            SourceId = 1008,
            SourceNo = "MV-CONT-1",
            MoveKind = StockMoveKinds.Move,
            Lines =
            [
                new StockMoveLine
                {
                    MaterialId = fx.MatLot.Id,
                    FromWarehouseId = fx.Wh1.Id,
                    FromLocationId = fx.Loc1.Id,
                    ToWarehouseId = fx.Wh1.Id,
                    ToLocationId = fx.Loc2.Id,
                    LotNo = "LOT-EX-01",
                    Qty = 25.50m,
                    ContainerCodes = [palletCode]
                }
            ]
        });
        containerMove.Lines[0].Barcodes.Should().ContainSingle(b => b.Code == lotBarcodeCode);

        using (db.WithoutTenantFilter())
        {
            var movedContainer = await db.Queryable<BcContainer>().Where(c => c.Code == palletCode).FirstAsync();
            movedContainer.LocationId.Should().Be(fx.Loc2.Id);
        }
    }

    [Fact]
    public async Task LotBarcode_PartialOutbound_ShouldAutoSplitNewChildBarcode_And_KeepParentInStock()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        var genRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            previewOnly = false,
            kind = "lot",
            materialId = fx.MatLot.Id,
            lotNo = "LOT-SPLIT-01",
            totalQty = 100m,
            perPackQty = 100m
        }));
        genRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var parentBarcodeJson = (await genRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes")[0];
        var parentCode = parentBarcodeJson.GetProperty("code").GetString()!;
        var parentId = long.Parse(parentBarcodeJson.GetProperty("id").GetString()!);

        using var scope = app.Factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
        var stockExec = sp.GetRequiredService<IStockExecution>();
        var db = sp.GetRequiredService<ISqlSugarClient>();

        await stockExec.InboundAsync(new StockInboundRequest
        {
            IdempotencyKey = "split-in-1",
            SourcePage = "purchase_receipt",
            SourceId = 2001,
            SourceNo = "PR-SPLIT-1",
            Lines =
            [
                new StockInboundLine
                {
                    MaterialId = fx.MatLot.Id,
                    WarehouseId = fx.Wh1.Id,
                    LocationId = fx.Loc1.Id,
                    LotNo = "LOT-SPLIT-01",
                    Qty = 100m,
                    BarcodeIds = [parentId]
                }
            ]
        });

        // 使用整张 100kg 的批号码部分出库 35kg -> 应自动拆出 35kg 新码随货出库，原码留 65kg 在库
        var outRes = await stockExec.OutboundAsync(new StockOutboundRequest
        {
            IdempotencyKey = "split-out-1",
            SourcePage = "sales_outbound",
            SourceId = 2002,
            SourceNo = "SO-SPLIT-1",
            Lines =
            [
                new StockOutboundLine
                {
                    MaterialId = fx.MatLot.Id,
                    WarehouseId = fx.Wh1.Id,
                    LocationId = fx.Loc1.Id,
                    LotNo = "LOT-SPLIT-01",
                    Qty = 35m,
                    BarcodeCodes = [parentCode]
                }
            ]
        });

        outRes.Lines.Should().ContainSingle();
        var bcRes = outRes.Lines[0].Barcodes.Should().ContainSingle().Subject;
        bcRes.SplitChildBarcodeId.Should().NotBeNull();
        bcRes.SplitChildCode.Should().NotBeNullOrWhiteSpace();
        bcRes.AffectedQty.Should().Be(35m);

        using (db.WithoutTenantFilter())
        {
            var parentBc = await db.Queryable<BcBarcode>().Where(b => b.Id == parentId).FirstAsync();
            parentBc.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
            parentBc.Qty.Should().Be(65m);

            var childBc = await db.Queryable<BcBarcode>().Where(b => b.Id == bcRes.SplitChildBarcodeId!.Value).FirstAsync();
            childBc.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);
            childBc.Qty.Should().Be(35m);
            childBc.LotNo.Should().Be("LOT-SPLIT-01");

            var rel = await db.Queryable<BcBarcodeRelation>()
                .Where(r => r.ParentId == parentId && r.ChildId == childBc.Id)
                .FirstAsync();
            rel.Should().NotBeNull();
            rel.Type.Should().Be(BarcodeRelationTypes.Split);
            rel.Qty.Should().Be(35m);
        }
    }

    [Fact]
    public async Task Fifo_Recommend_Warn_Strict_StrictByDay_And_ExcelExport_ShouldWork()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        await SetParamValueAsync(app.Factory.Services, fx.TenantId, InventoryParamKeys.FifoOrder, ParamScopeTypes.Material, fx.MatLot.Id, "in_date,lot_no");

        long noOverrideUserId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();
            var db = sp.GetRequiredService<ISqlSugarClient>();

            // 入库 3 个批次：Day1-LotA (11/01), Day1-LotB (11/01), Day2-LotC (11/03)
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "fifo-in-1",
                SourcePage = "purchase_receipt",
                SourceId = 3001,
                SourceNo = "PR-FIFO-1",
                OccurredAt = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
                Lines = [new StockInboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-01", Qty = 30m }]
            });
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "fifo-in-2",
                SourcePage = "purchase_receipt",
                SourceId = 3002,
                SourceNo = "PR-FIFO-2",
                OccurredAt = new DateTime(2026, 11, 1, 15, 0, 0, DateTimeKind.Utc),
                Lines = [new StockInboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-02", Qty = 30m }]
            });
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "fifo-in-3",
                SourcePage = "purchase_receipt",
                SourceId = 3003,
                SourceNo = "PR-FIFO-3",
                OccurredAt = new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc),
                Lines = [new StockInboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-03", Qty = 30m }]
            });

            // 创建无 override 权限普通操作员
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var rootOrg = await db.Queryable<SysOrg>().Where(o => o.TenantId == fx.TenantId && !o.IsDeleted).FirstAsync();
                var noOverrideUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = rootOrg.Id,
                    Account = "no_fifo_override_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                    Name = "普通库管",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(noOverrideUser).ExecuteCommandAsync();
                noOverrideUserId = noOverrideUser.Id;
            }
        }

        // 查询 FIFO 推荐接口
        var recRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/fifo/recommend?materialId={fx.MatLot.Id}&warehouseId={fx.Wh1.Id}&requiredQty=40",
            token));
        recRes.StatusCode.Should().Be(HttpStatusCode.OK, await recRes.Content.ReadAsStringAsync());
        var recData = (await recRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var candidates = recData.GetProperty("candidates").EnumerateArray().ToList();
        candidates.Select(c => c.GetProperty("lotNo").GetString()).Should().ContainInOrder("LOT-F-01", "LOT-F-02", "LOT-F-03");
        candidates[0].GetProperty("recommendedQty").GetDecimal().Should().Be(30m);
        candidates[1].GetProperty("recommendedQty").GetDecimal().Should().Be(10m);

        // 1. warn 级：无原因拒绝 422，有原因放行并记越序
        await SetParamValueAsync(app.Factory.Services, fx.TenantId, InventoryParamKeys.FifoLevel, ParamScopeTypes.Material, fx.MatLot.Id, InventoryFifoLevels.Warn);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await Assert.ThrowsAsync<BizException>(() => stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-warn-fail",
                SourcePage = "sales_outbound",
                SourceId = 3010,
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-02", Qty = 5m }]
            }));

            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-warn-ok",
                SourcePage = "sales_outbound",
                SourceId = 3011,
                SourceNo = "SO-WARN-1",
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-02", Qty = 5m, OverrideReason = "客户指定批号" }]
            });
        }

        // 2. strict_by_day 级：同天 LOT-F-02 放行，跨天 LOT-F-03 拒绝，带授权放行成功
        await SetParamValueAsync(app.Factory.Services, fx.TenantId, InventoryParamKeys.FifoLevel, ParamScopeTypes.Material, fx.MatLot.Id, InventoryFifoLevels.StrictByDay);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            // 同天入库不限制
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-sbd-sameday-ok",
                SourcePage = "sales_outbound",
                SourceId = 3012,
                SourceNo = "SO-SBD-1",
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-02", Qty = 5m }]
            });

            // 跨天拦截 422
            await Assert.ThrowsAsync<BizException>(() => stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-sbd-crossday-fail",
                SourcePage = "sales_outbound",
                SourceId = 3013,
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-03", Qty = 5m }]
            }));
        }

        // 3. strict 级：需 allowFifoOverride + overrideReason + 授权人；操作人与授权人均无独立权限时必须拦截
        await SetParamValueAsync(app.Factory.Services, fx.TenantId, InventoryParamKeys.FifoLevel, ParamScopeTypes.Material, fx.MatLot.Id, InventoryFifoLevels.Strict);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, noOverrideUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            var noPermissionAct = () => stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-strict-no-permission-fail",
                SourcePage = "sales_outbound",
                SourceId = 3015,
                Lines =
                [
                    new StockOutboundLine
                    {
                        MaterialId = fx.MatLot.Id,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id,
                        LotNo = "LOT-F-03",
                        Qty = 5m,
                        AllowFifoOverride = true,
                        OverrideReason = "无权限越序测试",
                        AuthorizedByUserId = noOverrideUserId
                    }
                ]
            });
            var noPermissionEx = await noPermissionAct.Should().ThrowAsync<BizException>();
            noPermissionEx.Which.HttpStatusCode.Should().Be(422);
            noPermissionEx.Which.Message.Should().Contain(FifoService.FifoOverridePermission);
        }

        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-strict-override-ok",
                SourcePage = "sales_outbound",
                SourceId = 3014,
                SourceNo = "SO-STRICT-1",
                Lines =
                [
                    new StockOutboundLine
                    {
                        MaterialId = fx.MatLot.Id,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id,
                        LotNo = "LOT-F-03",
                        Qty = 5m,
                        AllowFifoOverride = true,
                        OverrideReason = "主管特批先发新批",
                        AuthorizedByUserId = fx.AdminUserId
                    }
                ]
            });
        }

        // 4. none 级：不做先进先出管控，越序无需原因也不写越序记录
        await SetParamValueAsync(app.Factory.Services, fx.TenantId, InventoryParamKeys.FifoLevel, ParamScopeTypes.Material, fx.MatLot.Id, InventoryFifoLevels.None);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "fifo-none-override-not-required",
                SourcePage = "sales_outbound",
                SourceId = 3016,
                SourceNo = "SO-NONE-1",
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-F-03", Qty = 5m }]
            });
        }

        // 查询越序记录与导出 Excel (.xlsx)：none 级出库不新增记录，仍为 warn 与 strict 各 1 条
        var vioRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/fifo/violations?page=1&pageSize=20", token));
        vioRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var vioItems = (await vioRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        vioItems.Should().HaveCount(2);

        var exportRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/fifo/violations/export", token));
        exportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        exportRes.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var xlsxBytes = await exportRes.Content.ReadAsByteArrayAsync();
        using var ms = new MemoryStream(xlsxBytes);
        var excelRows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
        excelRows.Should().HaveCount(2);
    }

    [Fact]
    public void InvCheckResult_LegacyDirectionColumn_IsCopiedToDiffType_Idempotently()
    {
        // 共享缓存内存库：SqlSugar 自建连接期间由 keepAlive 连接保活
        var cs = $"Data Source=inv-check-mig-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new Microsoft.Data.Sqlite.SqliteConnection(cs);
        keepAlive.Open();

        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        // 1. 手工创建改名前的旧版 inv_check_result（带 direction、无 diff_type）与历史数据
        db.Ado.ExecuteCommand("""
            CREATE TABLE inv_check_result (
                id INTEGER PRIMARY KEY NOT NULL,
                run_id TEXT NULL,
                check_date TEXT NULL,
                rule_code TEXT NULL,
                status TEXT NULL,
                material_id INTEGER NULL,
                warehouse_id INTEGER NULL,
                location_id INTEGER NULL,
                lot_no TEXT NULL,
                balance_qty REAL NULL,
                actual_qty REAL NULL,
                diff_qty REAL NULL,
                direction TEXT NULL,
                marked_needs_check INTEGER NULL,
                checked_at TEXT NULL,
                trace_id TEXT NULL,
                detail_message TEXT NULL,
                tenant_id INTEGER NULL,
                created_by INTEGER NULL,
                created_at TEXT NULL,
                updated_by INTEGER NULL,
                updated_at TEXT NULL,
                is_deleted INTEGER NULL
            )
            """);
        db.Ado.ExecuteCommand(
            "INSERT INTO inv_check_result (id, run_id, rule_code, status, direction, tenant_id, is_deleted) VALUES (1, 'RUN-A', 'C-01', 'mismatch', 'balance_over', 1, 0)");
        db.Ado.ExecuteCommand(
            "INSERT INTO inv_check_result (id, run_id, rule_code, status, direction, tenant_id, is_deleted) VALUES (2, 'RUN-A', 'C-02', 'pass', NULL, 1, 0)");

        // 2. 执行迁移：diff_type 列被补齐，direction 历史值拷入 diff_type
        InventorySchemaMigrator.InitializeTables(db);

        db.DbMaintenance.IsAnyColumn("inv_check_result", "diff_type", false)
            .Should().BeTrue("迁移后必须存在 diff_type 列");
        db.Ado.GetString("SELECT diff_type FROM inv_check_result WHERE id = 1")
            .Should().Be("balance_over", "旧 direction 值必须迁入 diff_type");
        var nullRow = db.Ado.GetScalar("SELECT diff_type FROM inv_check_result WHERE id = 2");
        (nullRow is null or DBNull).Should().BeTrue("原本无差异类型的行不应被填充");
        db.Ado.GetInt("SELECT COUNT(1) FROM inv_check_result")
            .Should().Be(2, "迁移不得丢失历史行");

        // 3. 幂等：重复执行不报错、数据不变
        InventorySchemaMigrator.InitializeTables(db);
        db.Ado.GetString("SELECT diff_type FROM inv_check_result WHERE id = 1")
            .Should().Be("balance_over");
        db.Ado.GetInt("SELECT COUNT(1) FROM inv_check_result")
            .Should().Be(2);
    }

    [Fact]
    public async Task ConsistencyCheck_ShouldDetectC01ToC04Mismatches_MarkNeedsCheck_And_BlockOutbound()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        var genRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            previewOnly = false,
            kind = "lot",
            materialId = fx.MatLot.Id,
            lotNo = "LOT-CHK-01",
            totalQty = 40m,
            perPackQty = 40m
        }));
        var bcId = long.Parse((await genRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes")[0].GetProperty("id").GetString()!);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();
            var db = sp.GetRequiredService<ISqlSugarClient>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "chk-in-1",
                SourcePage = "purchase_receipt",
                SourceId = 4001,
                SourceNo = "PR-CHK-1",
                Lines = [new StockInboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-CHK-01", Qty = 40m, BarcodeIds = [bcId] }]
            });

            // 人为向 inv_balance 造账实不一致（C-01/C-02），并同时违反 Locked <= OnHand（C-03）
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<InvBalance>()
                    .SetColumns(b => new InvBalance { OnHand = 99m, Locked = 100m })
                    .Where(b => b.MaterialId == fx.MatLot.Id && b.LotNo == "LOT-CHK-01")
                    .ExecuteCommandAsync();
            }

            // 人为插入无对应调拨流水且 ConfirmedQty > Qty 的在途记录（C-04）
            var now = DateTime.UtcNow;
            await db.Insertable(new InvInTransit
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = fx.TenantId,
                CreatedBy = fx.AdminUserId,
                CreatedAt = now,
                UpdatedBy = fx.AdminUserId,
                UpdatedAt = now,
                IsDeleted = false,
                SourcePage = "test_corrupt",
                SourceId = 4999,
                SourceNo = "CHK-C04-1",
                MaterialId = fx.MatItem.Id,
                LotNo = string.Empty,
                FromWarehouseId = fx.Wh1.Id,
                FromLocationId = fx.Loc1.Id,
                ToWarehouseId = fx.Wh2.Id,
                Qty = 10m,
                ConfirmedQty = 12m,
                Status = InventoryInTransitStatuses.Open,
                DispatchedAt = now
            }).ExecuteCommandAsync();
        }

        // 手动触发核对
        var runRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/checks/run", token));
        runRes.StatusCode.Should().Be(HttpStatusCode.OK, await runRes.Content.ReadAsStringAsync());
        var runData = (await runRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        runData.GetProperty("mismatchCount").GetInt32().Should().BeGreaterThanOrEqualTo(2);
        runData.GetProperty("needsCheckMarkedCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        var results = runData.GetProperty("results").EnumerateArray().ToList();
        results.Should().Contain(r => r.GetProperty("ruleCode").GetString() == "C-01" && r.GetProperty("status").GetString() == "mismatch");
        results.Should().Contain(r => r.GetProperty("ruleCode").GetString() == "C-02" && r.GetProperty("status").GetString() == "mismatch");
        results.Should().Contain(r => r.GetProperty("ruleCode").GetString() == "C-03" && r.GetProperty("status").GetString() == "mismatch");
        var c04DiffTypes = results
            .Where(r => r.GetProperty("ruleCode").GetString() == "C-04" && r.GetProperty("status").GetString() == "mismatch")
            .Select(r => r.TryGetProperty("diffType", out var diffType) ? diffType.GetString() : null)
            .ToList();
        c04DiffTypes.Should().Contain("transit_invalid");
        c04DiffTypes.Should().Contain("transit_short");

        // 待核行在现存量接口与 PDA 查询中也应将可用量返回为 0（与出库口径一致）
        var balRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/balances?materialId={fx.MatLot.Id}&needsCheckOnly=true",
            token));
        balRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var balItems = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems.Should().ContainSingle();
        balItems[0].GetProperty("onHand").GetDecimal().Should().Be(99m);
        balItems[0].GetProperty("available").GetDecimal().Should().Be(0m);
        balItems[0].GetProperty("needsCheck").GetBoolean().Should().BeTrue();

        var pdaBalRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/balances?materialId={fx.MatLot.Id}&warehouseId={fx.Wh1.Id}",
            token));
        pdaBalRes.StatusCode.Should().Be(HttpStatusCode.OK, await pdaBalRes.Content.ReadAsStringAsync());
        var pdaBalItems = (await pdaBalRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        pdaBalItems.Should().Contain(b =>
            b.GetProperty("needsCheck").GetBoolean()
            && b.GetProperty("onHand").GetDecimal() == 99m
            && b.GetProperty("available").GetDecimal() == 0m);

        // 待核行出库可用按 0 拦截
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await Assert.ThrowsAsync<BizException>(() => stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "chk-out-blocked",
                SourcePage = "sales_outbound",
                SourceId = 4002,
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-CHK-01", Qty = 1m }]
            }));
        }
    }

    [Fact]
    public async Task LocksApi_Drilldown_Ledger_And_Trace_WithBrokenLinkDetection_ShouldWork()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        var genRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            previewOnly = false,
            kind = "lot",
            materialId = fx.MatLot.Id,
            lotNo = "LOT-TR-01",
            totalQty = 50m,
            perPackQty = 50m
        }));
        var bcElem = (await genRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes")[0];
        var bcId = long.Parse(bcElem.GetProperty("id").GetString()!);
        var bcCode = bcElem.GetProperty("code").GetString()!;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();
            var db = sp.GetRequiredService<ISqlSugarClient>();

            // 完整链路：purchase_order(9001) -> purchase_receipt(9002) -> sales_outbound(9003)
            using (db.WithoutTenantFilter())
            {
                await db.Insertable(new LcDocLink
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    FromPage = "purchase_order",
                    FromId = 9001,
                    ToPage = "purchase_receipt",
                    ToId = 9002,
                    Qty = 50m,
                    Action = "pull",
                    IsActive = true,
                    IsSuperseded = false,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();

                await db.Insertable(new LcDocLink
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    FromPage = "purchase_receipt",
                    FromId = 9002,
                    ToPage = "sales_outbound",
                    ToId = 9003,
                    Qty = 20m,
                    Action = "pull",
                    IsActive = true,
                    IsSuperseded = false,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "tr-in-1",
                SourcePage = "purchase_receipt",
                SourceId = 9002,
                SourceNo = "PR-TR-01",
                Lines = [new StockInboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-TR-01", Qty = 50m, BarcodeIds = [bcId] }]
            });

            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "tr-out-1",
                SourcePage = "sales_outbound",
                SourceId = 9003,
                SourceNo = "SO-TR-01",
                Lines = [new StockOutboundLine { MaterialId = fx.MatLot.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, LotNo = "LOT-TR-01", Qty = 20m, BarcodeIds = [bcId] }]
            });
        }

        // 手动加锁 & 下钻 & 解锁
        var lockRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/inventory/locks",
            token,
            new
            {
                materialId = fx.MatLot.Id,
                warehouseId = fx.Wh1.Id,
                locationId = fx.Loc1.Id,
                lotNo = "LOT-TR-01",
                qty = 10m,
                reason = "admin_freeze",
                detailReason = "质检复核冻结"
            },
            idempotencyKey: "api-manual-lock-1"));
        lockRes.StatusCode.Should().Be(HttpStatusCode.OK, await lockRes.Content.ReadAsStringAsync());
        var lockId = (await lockRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var balListRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MatLot.Id}", token));
        var balData = (await balListRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        var balId = balData.GetProperty("id").GetString()!;
        balData.GetProperty("onHand").GetDecimal().Should().Be(30m);
        balData.GetProperty("locked").GetDecimal().Should().Be(10m);
        balData.GetProperty("available").GetDecimal().Should().Be(20m);

        var drillRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances/{balId}/drilldown", token));
        drillRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var drillData = (await drillRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        drillData.GetProperty("barcodes").GetArrayLength().Should().Be(1);
        drillData.GetProperty("locks").GetArrayLength().Should().Be(1);

        var unlockRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/inventory/locks/{lockId}/unlock",
            token,
            new { qty = 6m, reason = "部分放行" },
            idempotencyKey: "api-manual-unlock-1"));
        unlockRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var unlockData = (await unlockRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        unlockData.GetProperty("status").GetString().Should().Be("partial");
        unlockData.GetProperty("remainingQty").GetDecimal().Should().Be(4m);

        // 查询流水
        var ledgerRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/ledger?materialId={fx.MatLot.Id}", token));
        ledgerRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ledgerItems = (await ledgerRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        ledgerItems.Should().HaveCount(2);

        // 正向与反向完整追溯 -> hasBrokenLink == false
        var backwardOkRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/inventory/trace?direction=backward&docNo=SO-TR-01",
            token));
        backwardOkRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var backwardOk = (await backwardOkRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        backwardOk.GetProperty("hasBrokenLink").GetBoolean().Should().BeFalse();
        backwardOk.GetProperty("nodes").EnumerateArray().Should().Contain(n => n.GetProperty("docPage").GetString() == "purchase_order");

        var forwardOkRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/trace?direction=forward&barcodeCode={Uri.EscapeDataString(bcCode)}",
            token));
        forwardOkRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await forwardOkRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("hasBrokenLink").GetBoolean().Should().BeFalse();

        // 断链场景：无上游来源单据与无入库流水的孤立出库 -> hasBrokenLink == true
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "orphan-in-1",
                SourcePage = "other_inbound",
                SourceId = 9501,
                SourceNo = "OI-ORPHAN-1",
                Lines = [new StockInboundLine { MaterialId = fx.MatItem.Id, WarehouseId = fx.Wh1.Id, LocationId = fx.Loc1.Id, Qty = 15m }]
            });
        }

        var brokenRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/inventory/trace?direction=backward&docNo=OI-ORPHAN-1",
            token));
        brokenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var brokenData = (await brokenRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        brokenData.GetProperty("hasBrokenLink").GetBoolean().Should().BeTrue();
        brokenData.GetProperty("nodes").EnumerateArray().Should().Contain(n =>
            !string.IsNullOrWhiteSpace(n.GetProperty("brokenReason").GetString()));
    }

    [Fact]
    public async Task ConsistencyCheck_LotMaterialWithoutBarcodes_ShouldNotMarkNeedsCheck_AndAllowOutbound()
    {
        using var app = new InventoryAppFactory();
        var client = app.CreateClient();
        var fx = await SeedFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        // 批号管控物料无条码入库（模拟批号物料暂收入库不生成批号条码）
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = "lot-nobc-in-1",
                SourcePage = "pur_temp_receipt",
                SourceId = 9601,
                SourceNo = "PTR-NOBC-1",
                ChangeType = InventoryChangeTypes.TempReceiveInbound,
                Lines =
                [
                    new StockInboundLine
                    {
                        MaterialId = fx.MatLot.Id,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id,
                        LotNo = "LOT-NOBC-01",
                        Qty = 5m
                    }
                ]
            });
        }

        // 手动触发一致性核对
        var runRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/checks/run", token));
        runRes.StatusCode.Should().Be(HttpStatusCode.OK, await runRes.Content.ReadAsStringAsync());
        var runData = (await runRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var results = runData.GetProperty("results").EnumerateArray().ToList();
        results.Should().NotContain(r => r.GetProperty("ruleCode").GetString() == "C-01" && r.GetProperty("status").GetString() == "mismatch");

        // 现存量与 PDA 查询均不应标记待核，且可用量 = 5
        var balRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/balances?materialId={fx.MatLot.Id}",
            token));
        balRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var balItems = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems.Should().ContainSingle();
        balItems[0].GetProperty("needsCheck").GetBoolean().Should().BeFalse();
        balItems[0].GetProperty("onHand").GetDecimal().Should().Be(5m);
        balItems[0].GetProperty("available").GetDecimal().Should().Be(5m);

        var pdaBalRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/balances?materialId={fx.MatLot.Id}&warehouseId={fx.Wh1.Id}",
            token));
        pdaBalRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var pdaBalItems = (await pdaBalRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        pdaBalItems.Should().ContainSingle();
        pdaBalItems[0].GetProperty("needsCheck").GetBoolean().Should().BeFalse();
        pdaBalItems[0].GetProperty("available").GetDecimal().Should().Be(5m);

        // 出库 1 件应顺利通过，剩余可用量 = 4
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = ActAs(sp, fx.TenantId, fx.AdminUserId);
            var stockExec = sp.GetRequiredService<IStockExecution>();

            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = "lot-nobc-out-1",
                SourcePage = "oth_out",
                SourceId = 9602,
                SourceNo = "OO-NOBC-1",
                ChangeType = InventoryChangeTypes.OtherOutbound,
                Lines =
                [
                    new StockOutboundLine
                    {
                        MaterialId = fx.MatLot.Id,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id,
                        LotNo = "LOT-NOBC-01",
                        Qty = 1m
                    }
                ]
            });
        }

        var afterBalRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/balances?materialId={fx.MatLot.Id}",
            token));
        var afterItem = (await afterBalRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items")[0];
        afterItem.GetProperty("onHand").GetDecimal().Should().Be(4m);
        afterItem.GetProperty("available").GetDecimal().Should().Be(4m);
    }
}
