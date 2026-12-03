using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Dashboard;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening;
using Admin.Server.Features.Warehouse.Opening.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S0 阶段集成测试：
/// - B0-05: 单据有效期落地 InvBalance（含旧库加列迁移）、FEFO 排序、工作台批号临期预警与去重；
/// - B0-06: 遗留已审未过账单据检测与幂等补过账、工作台原始英文文案中文化。
/// </summary>
public sealed class Stage0ExpiryAndLegacyTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Stage0AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Stage0AppFactory()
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
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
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

    [Fact]
    public async Task InventorySchemaMigrator_ShouldAddExpireDateColumn_ToLegacyInvBalanceTable()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"legacy_inv_bal_{Guid.NewGuid():N}.db");
        try
        {
            var db = new SqlSugarClient(new ConnectionConfig
            {
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={dbPath}",
                IsAutoCloseConnection = true
            });

            // 模拟旧库：inv_balance 没有 expire_date 列，且已有存量数据
            await db.Ado.ExecuteCommandAsync(@"
                CREATE TABLE ""inv_balance"" (
                    ""id"" INTEGER PRIMARY KEY NOT NULL,
                    ""tenant_id"" INTEGER NOT NULL DEFAULT 0,
                    ""created_by"" INTEGER NOT NULL DEFAULT 0,
                    ""created_at"" TEXT NOT NULL,
                    ""updated_by"" INTEGER NOT NULL DEFAULT 0,
                    ""updated_at"" TEXT NOT NULL,
                    ""is_deleted"" INTEGER NOT NULL DEFAULT 0,
                    ""material_id"" INTEGER NOT NULL,
                    ""warehouse_id"" INTEGER NOT NULL,
                    ""location_id"" INTEGER NOT NULL,
                    ""lot_no"" TEXT NOT NULL DEFAULT '',
                    ""on_hand"" NUMERIC NOT NULL DEFAULT 0,
                    ""locked"" NUMERIC NOT NULL DEFAULT 0,
                    ""needs_check"" INTEGER NOT NULL DEFAULT 0,
                    ""first_in_date"" TEXT NULL,
                    ""version"" INTEGER NOT NULL DEFAULT 1
                );
                INSERT INTO ""inv_balance"" (""id"", ""tenant_id"", ""created_at"", ""updated_at"", ""material_id"", ""warehouse_id"", ""location_id"", ""lot_no"", ""on_hand"")
                VALUES (1001, 1, '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', 10, 20, 30, 'LOT-OLD', 15);
            ");

            InventorySchemaMigrator.InitializeTables(db);
            // 再次调用应幂等不报错
            InventorySchemaMigrator.InitializeTables(db);

            db.DbMaintenance.IsAnyColumn("inv_balance", "expire_date", false).Should().BeTrue();
            var bal = await db.Queryable<InvBalance>().Where(b => b.Id == 1001).FirstAsync();
            bal.Should().NotBeNull();
            bal.OnHand.Should().Be(15m);
            bal.ExpireDate.Should().BeNull();
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                try { File.Delete(dbPath); } catch { /* ignore */ }
            }
        }
    }

    [Fact]
    public async Task OpeningExpiry_ShouldPersistToBalance_DriveFefoOrder_AndTriggerDashboardAlertsWithoutDuplication()
    {
        using var app = new Stage0AppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        long tenantId;
        long orgId;
        long uomId;
        long whId;
        long loc1Id;
        long loc2Id;
        long matLotId;
        long matShelfId;
        long matBarcodedLotId;
        var today = DateTime.Now.Date;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;
                var now = DateTime.UtcNow;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"EA-S0-{Guid.NewGuid():N}"[..12],
                    Name = "个",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WH-S0-{Guid.NewGuid():N}"[..12],
                    Name = "效期测试仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var loc1 = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "EXP-LOC-1",
                    Name = "效期库位1",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var loc2 = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "EXP-LOC-2",
                    Name = "效期库位2",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var matLot = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"MAT-EXP-L-{Guid.NewGuid():N}"[..16],
                    Name = "批号无码临期胶水",
                    ControlType = MaterialControlTypes.Lot,
                    StockUomId = uom.Id,
                    ShelfLifeDays = 60,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var matShelf = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"MAT-EXP-P-{Guid.NewGuid():N}"[..16],
                    Name = "批号推算效期试剂",
                    ControlType = MaterialControlTypes.Lot,
                    StockUomId = uom.Id,
                    ShelfLifeDays = 20,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var matBarcodedLot = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"MAT-EXP-B-{Guid.NewGuid():N}"[..16],
                    Name = "有条码批号去重料",
                    ControlType = MaterialControlTypes.Lot,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(wh).ExecuteCommandAsync();
                await db.Insertable(new[] { loc1, loc2 }).ExecuteCommandAsync();
                await db.Insertable(new[] { matLot, matShelf, matBarcodedLot }).ExecuteCommandAsync();

                uomId = uom.Id;
                whId = wh.Id;
                loc1Id = loc1.Id;
                loc2Id = loc2.Id;
                matLotId = matLot.Id;
                matShelfId = matShelf.Id;
                matBarcodedLotId = matBarcodedLot.Id;

                // 准备 1 个已绑定效期条码的库存维度，验证 Dashboard 不会重复计数
                await db.Insertable(new InvBalance
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MaterialId = matBarcodedLotId,
                    WarehouseId = whId,
                    LocationId = loc1Id,
                    LotNo = "BC-DUP-LOT",
                    OnHand = 5m,
                    Locked = 0m,
                    NeedsCheck = false,
                    FirstInDate = today.AddDays(-1),
                    ExpireDate = today.AddDays(7),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new BcBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = $"BC-DUP-{Guid.NewGuid():N}"[..16],
                    Kind = BarcodeKinds.Lot,
                    MaterialId = matBarcodedLotId,
                    WarehouseId = whId,
                    LocationId = loc1Id,
                    LotNo = "BC-DUP-LOT",
                    Qty = 5m,
                    UomId = uomId,
                    FlowStatus = BarcodeFlowStatuses.InStock,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    ExpireDate = today.AddDays(7),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        // 设置 matLot 的 FIFO 排序为 expire_date,in_date；临期预警天数设为 15 天
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{InventoryParamKeys.FifoOrder}/values", adminToken, new
        {
            scopeType = ParamScopeTypes.Material,
            scopeId = matLotId,
            value = "expire_date"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{InventoryParamKeys.ExpiryWarnDays}/values", adminToken, new
        {
            scopeType = ParamScopeTypes.Global,
            scopeId = 0L,
            value = "15"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 1. 创建期初库存单：
        // - 行1: matLot, LOT-LATE (先入库但效期晚: today+40)
        // - 行2: matLot, LOT-SOON (后入库但效期早: today+5，应排 FEFO 第一且触发临期预警)
        // - 行3: matLot, LOT-NOEXP (无有效期，应排在有有效期的之后)
        // - 行4: matShelf, LOT-CALC (未填 expire_date 但有 produce_date = today - 12, ShelfLifeDays = 20 => 推算效期 today + 8，应触发临期预警)
        var createOpening1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening", adminToken, new
        {
            warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
            lines = new object[]
            {
                new
                {
                    material_id = matLotId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-LATE",
                    qty = 10m,
                    expire_date = today.AddDays(40).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                },
                new
                {
                    material_id = matLotId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-NOEXP",
                    qty = 6m
                },
                new
                {
                    material_id = matShelfId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = loc2Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-CALC",
                    qty = 8m,
                    produce_date = today.AddDays(-12).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                }
            }
        }));
        var open1Raw = await createOpening1.Content.ReadAsStringAsync();
        createOpening1.StatusCode.Should().Be(HttpStatusCode.OK, open1Raw);
        var open1Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(open1Raw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", adminToken, new { ids = new[] { open1Id }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", adminToken, new { ids = new[] { open1Id }, to = 2 }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 第二张期初单：入库效期更早的 LOT-SOON，且同批号 LOT-LATE 再入库一次（不带 expire_date）验证不会把已有 expire_date 覆盖成 null
        var createOpening2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening", adminToken, new
        {
            warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
            lines = new object[]
            {
                new
                {
                    material_id = matLotId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = loc2Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-SOON",
                    qty = 12m,
                    expire_date = today.AddDays(5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                },
                new
                {
                    material_id = matLotId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = loc1Id.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-LATE",
                    qty = 4m
                }
            }
        }));
        var open2Raw = await createOpening2.Content.ReadAsStringAsync();
        createOpening2.StatusCode.Should().Be(HttpStatusCode.OK, open2Raw);
        var open2Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(open2Raw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", adminToken, new { ids = new[] { open2Id }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", adminToken, new { ids = new[] { open2Id }, to = 2 }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 验证 InvBalance.ExpireDate 落库及非空保护
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balLate = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matLotId && b.LotNo == "LOT-LATE")
                    .SingleAsync();
                balLate.OnHand.Should().Be(14m);
                balLate.ExpireDate.Should().NotBeNull();
                balLate.ExpireDate!.Value.Date.Should().Be(today.AddDays(40));

                var balSoon = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matLotId && b.LotNo == "LOT-SOON")
                    .SingleAsync();
                balSoon.ExpireDate.Should().NotBeNull();
                balSoon.ExpireDate!.Value.Date.Should().Be(today.AddDays(5));

                var balCalc = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matShelfId && b.LotNo == "LOT-CALC")
                    .SingleAsync();
                balCalc.ExpireDate.Should().NotBeNull();
                balCalc.ExpireDate!.Value.Date.Should().Be(today.AddDays(8));
            }
        }

        // 验证 FEFO 排序推荐：LOT-SOON (today+5) 排第一，LOT-LATE (today+40) 排第二，LOT-NOEXP (null) 排最后
        var fifoRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/fifo/recommend?materialId={matLotId}&warehouseId={whId}&requiredQty=15",
            adminToken));
        var fifoRaw = await fifoRes.Content.ReadAsStringAsync();
        fifoRes.StatusCode.Should().Be(HttpStatusCode.OK, fifoRaw);
        var fifoDto = JsonSerializer.Deserialize<ApiResult<FifoRecommendResultDto>>(fifoRaw, JsonOptions)!.Data!;
        fifoDto.Candidates.Select(c => c.LotNo).Should().ContainInOrder("LOT-SOON", "LOT-LATE", "LOT-NOEXP");
        fifoDto.Candidates[0].ExpireDate!.Value.Date.Should().Be(today.AddDays(5));
        fifoDto.Candidates[0].RecommendedQty.Should().Be(12m);
        fifoDto.Candidates[1].RecommendedQty.Should().Be(3m);

        // 验证工作台临期预警：LOT-SOON、LOT-CALC 均触发临期预警，BC-DUP-LOT 只计 1 次（来自条码）不重复计数
        var dashRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dashboard/overview?days=7", adminToken));
        var dashRaw = await dashRes.Content.ReadAsStringAsync();
        dashRes.StatusCode.Should().Be(HttpStatusCode.OK, dashRaw);
        var overview = JsonSerializer.Deserialize<ApiResult<DashboardOverviewDto>>(dashRaw, JsonOptions)!.Data!;

        overview.ExpiringAlerts.Should().ContainSingle(a => a.LotNo == "LOT-SOON" && a.SourceKind == "balance");
        overview.ExpiringAlerts.Should().ContainSingle(a => a.LotNo == "LOT-CALC" && a.SourceKind == "balance");
        overview.ExpiringAlerts.Where(a => a.LotNo == "BC-DUP-LOT").Should().HaveCount(1);
        overview.ExpiringAlerts.Should().NotContain(a => a.LotNo == "LOT-LATE");
    }

    [Fact]
    public async Task LegacyUnposted_ShouldDetectAndRemediateIdempotently_AcrossAuditPostingDocTypes()
    {
        using var app = new Stage0AppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        long tenantId;
        long orgId;
        long adminUserId;
        long uomId;
        long whId;
        long locId;
        long matId;
        long legacyOthInId;
        long legacyOthOutId;
        long alreadyPostedOthInId;
        long nonPostingOrderId;
        string nonAdminToken;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;
                adminUserId = admin.Id;
                var now = DateTime.UtcNow;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"EA-LEG-{Guid.NewGuid():N}"[..12],
                    Name = "件",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"WH-LEG-{Guid.NewGuid():N}"[..12],
                    Name = "历史补录仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var loc = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "LEG-01",
                    Name = "历史库位01",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var mat = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"MAT-LEG-{Guid.NewGuid():N}"[..14],
                    Name = "历史单据测试料",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(wh).ExecuteCommandAsync();
                await db.Insertable(loc).ExecuteCommandAsync();
                await db.Insertable(mat).ExecuteCommandAsync();

                uomId = uom.Id;
                whId = wh.Id;
                locId = loc.Id;
                matId = mat.Id;

                // 预先存在库存 50
                await db.Insertable(new InvBalance
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MaterialId = matId,
                    WarehouseId = whId,
                    LocationId = locId,
                    LotNo = string.Empty,
                    OnHand = 50m,
                    Locked = 0m,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                // 1. 遗留已审未过账其他入库单（doc_status = 2, progress = 0, 无 inv_posting）
                legacyOthInId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsOthInHeader
                {
                    Id = legacyOthInId,
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "OI-LEGACY-001",
                    DocType = OtherScrapDocTypes.OthIn,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    WarehouseId = whId,
                    AuditedBy = adminUserId,
                    AuditedAt = now.AddDays(-3),
                    CreatedBy = adminUserId,
                    CreatedAt = now.AddDays(-3),
                    UpdatedAt = now.AddDays(-3)
                }).ExecuteCommandAsync();
                await db.Insertable(new WmsOthInLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    HeaderId = legacyOthInId,
                    Sort = 1,
                    MaterialId = matId,
                    UomId = uomId,
                    WarehouseId = whId,
                    LocationId = locId,
                    Qty = 20m,
                    ExecutedQty = 0m,
                    Progress = DocProgresses.NotStarted,
                    CreatedAt = now.AddDays(-3),
                    UpdatedAt = now.AddDays(-3)
                }).ExecuteCommandAsync();

                // 2. 遗留已审未过账其他出库单（doc_status = 2, progress = 0, 无 inv_posting）
                legacyOthOutId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsOthOutHeader
                {
                    Id = legacyOthOutId,
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "OO-LEGACY-001",
                    DocType = OtherScrapDocTypes.OthOut,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    WarehouseId = whId,
                    AuditedBy = adminUserId,
                    AuditedAt = now.AddDays(-2),
                    CreatedBy = adminUserId,
                    CreatedAt = now.AddDays(-2),
                    UpdatedAt = now.AddDays(-2)
                }).ExecuteCommandAsync();
                await db.Insertable(new WmsOthOutLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    HeaderId = legacyOthOutId,
                    Sort = 1,
                    MaterialId = matId,
                    UomId = uomId,
                    WarehouseId = whId,
                    LocationId = locId,
                    Qty = 15m,
                    ExecutedQty = 0m,
                    Progress = DocProgresses.NotStarted,
                    CreatedAt = now.AddDays(-2),
                    UpdatedAt = now.AddDays(-2)
                }).ExecuteCommandAsync();

                // 3. 已过账的单据（有有效 inv_posting 且 progress=0 脏状态）-> 检测不应视为未过账，或补录应跳过不重复过账
                alreadyPostedOthInId = SnowFlakeSingle.Instance.NextId();
                var existingPostingId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsOthInHeader
                {
                    Id = alreadyPostedOthInId,
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "OI-POSTED-001",
                    DocType = OtherScrapDocTypes.OthIn,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    WarehouseId = whId,
                    PostingId = existingPostingId,
                    CreatedBy = adminUserId,
                    CreatedAt = now.AddDays(-1),
                    UpdatedAt = now.AddDays(-1)
                }).ExecuteCommandAsync();
                await db.Insertable(new InvPosting
                {
                    Id = existingPostingId,
                    TenantId = tenantId,
                    IdempotencyKey = $"posted-{existingPostingId}",
                    SourcePage = OtherScrapDocTypes.OthIn,
                    SourceId = alreadyPostedOthInId,
                    Action = "audit",
                    CommandsJson = "[]",
                    ResultJson = "{}",
                    IsReversed = false,
                    PostedAt = now.AddDays(-1),
                    CreatedAt = now.AddDays(-1),
                    UpdatedAt = now.AddDays(-1)
                }).ExecuteCommandAsync();

                // 4. 非审核即过账单据（pur_order）即使 doc_status=2, progress=0 也不应被当作遗留未过账
                nonPostingOrderId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsPurOrderHeader
                {
                    Id = nonPostingOrderId,
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "PO-LEG-SKIP",
                    DocType = PurchaseDocTypes.Order,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    CreatedBy = adminUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                // 创建普通非管理员用户，校验权限拦截
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = $"normal_{Guid.NewGuid():N}"[..14],
                    Name = "普通操作员",
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();
                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Account = "legacy_op",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("User@123"),
                    Name = "普通员",
                    Status = 1,
                    IsTenantAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        nonAdminToken = await LoginAsync(client, "legacy_op", "User@123");

        // 非管理员访问应返回 403
        var forbiddenGet = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/legacy-unposted", nonAdminToken));
        forbiddenGet.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 1. 查询遗留已审未过账清单
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/legacy-unposted", adminToken));
        var listRaw = await listRes.Content.ReadAsStringAsync();
        listRes.StatusCode.Should().Be(HttpStatusCode.OK, listRaw);
        var listData = JsonSerializer.Deserialize<JsonElement>(listRaw, JsonOptions).GetProperty("data");
        var items = listData.GetProperty("items").EnumerateArray().ToList();
        var docIds = items.Select(x => ReadLong(x.GetProperty("documentId"))).ToList();

        docIds.Should().Contain(legacyOthInId);
        docIds.Should().Contain(legacyOthOutId);
        docIds.Should().NotContain(alreadyPostedOthInId);
        docIds.Should().NotContain(nonPostingOrderId);

        // 2. 批量补过账
        var remRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/documents/legacy-unposted/remediate", adminToken, new { }));
        var remRaw = await remRes.Content.ReadAsStringAsync();
        remRes.StatusCode.Should().Be(HttpStatusCode.OK, remRaw);
        var remData = JsonSerializer.Deserialize<JsonElement>(remRaw, JsonOptions).GetProperty("data");
        remData.GetProperty("remediatedCount").GetInt32().Should().BeGreaterThanOrEqualTo(2);

        // 验证库存变动：50 + 20 - 15 = 55，且单据 Progress == 2
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matId && b.WarehouseId == whId && b.LocationId == locId)
                    .SingleAsync();
                bal.OnHand.Should().Be(55m);

                var inHdr = await db.Queryable<WmsOthInHeader>().Where(h => h.Id == legacyOthInId).SingleAsync();
                inHdr.Progress.Should().Be(DocProgresses.Completed);
                inHdr.PostingId.Should().NotBeNull();

                var outHdr = await db.Queryable<WmsOthOutHeader>().Where(h => h.Id == legacyOthOutId).SingleAsync();
                outHdr.Progress.Should().Be(DocProgresses.Completed);
                outHdr.PostingId.Should().NotBeNull();
            }
        }

        // 3. 幂等重跑：再次检测应为空，再次补过账应为 0 且库存仍为 55
        var listAfter = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/legacy-unposted", adminToken));
        listAfter.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterItems = JsonSerializer.Deserialize<JsonElement>(await listAfter.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        afterItems.Select(x => ReadLong(x.GetProperty("documentId"))).Should().NotContain(new[] { legacyOthInId, legacyOthOutId });

        var remAgain = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/documents/legacy-unposted/remediate", adminToken, new { }));
        remAgain.StatusCode.Should().Be(HttpStatusCode.OK);
        var remAgainData = JsonSerializer.Deserialize<JsonElement>(await remAgain.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        remAgainData.GetProperty("remediatedCount").GetInt32().Should().Be(0);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matId && b.WarehouseId == whId && b.LocationId == locId)
                    .SingleAsync();
                bal.OnHand.Should().Be(55m);
            }
        }
    }

    [Fact]
    public async Task Dashboard_ShouldNotExposeRawEnglishTaskTypeOrIqcConclusionCodes()
    {
        using var app = new Stage0AppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                var now = DateTime.UtcNow;

                await db.Insertable(new WmsPurIqcHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = admin.OrgId,
                    DocNo = "IQC-RAW-001",
                    DocType = PurchaseDocTypes.Iqc,
                    DocStatus = DocStatuses.Draft,
                    Progress = DocProgresses.NotStarted,
                    Conclusion = PurchaseIqcConclusions.Pending,
                    CreatedBy = admin.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new SysTask
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    Type = "qc_follow",
                    Title = "跟进测试任务",
                    AssigneeType = TaskAssigneeTypes.User,
                    AssigneeId = admin.Id,
                    Status = TaskStatuses.Open,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        var res = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dashboard/overview?days=7", adminToken));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        var overview = JsonSerializer.Deserialize<ApiResult<DashboardOverviewDto>>(raw, JsonOptions)!.Data!;

        var iqcCard = overview.Todos.First(t => t.Key == "pending_iqc");
        var iqcItem = iqcCard.Items.First(i => i.DocNo == "IQC-RAW-001");
        iqcItem.Summary.Should().NotContain("pending");
        iqcItem.Summary.Should().Contain("待判定");

        var taskCard = overview.Todos.First(t => t.Key == "my_tasks");
        var taskItem = taskCard.Items.First(i => i.DocNo == "跟进测试任务");
        taskItem.DocTypeName.Should().NotBe("qc_follow");
        taskItem.DocTypeName.Should().Be("质检跟进");
    }
}
