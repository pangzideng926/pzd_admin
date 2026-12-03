using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Dashboard;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Picking;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish;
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
/// 第 2 阶段：首页按角色待办、库存/效期/超期预警与基础仓储报表集成测试。
/// </summary>
public sealed class DashboardTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class DashboardAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public DashboardAppFactory()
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
                    services.AddTransferServices();
                    services.AddStocktakeServices();
                    services.AddDashboardServices();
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
            TransferSchemaMigrator.InitializeTables(db);
            StocktakeSchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
            await SalesSeeder.SeedAsync(db);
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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string account,
        string password)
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

    private static async Task<DashboardOverviewDto> GetOverviewAsync(
        HttpClient client,
        string token,
        int days = 7)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/dashboard/overview?days={days}", token));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        var wrapper = JsonSerializer.Deserialize<ApiResult<DashboardOverviewDto>>(raw, JsonOptions);
        wrapper.Should().NotBeNull();
        wrapper!.Data.Should().NotBeNull();
        return wrapper.Data!;
    }

    private static long ReadId(string raw)
        => long.Parse(JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

    [Fact]
    public async Task Overview_ShouldScopeTodosAndAlertsByUserRolePermissions()
    {
        using var app = new DashboardAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client, "admin", "Admin@123");

        long tenantId;
        long orgId;
        long adminUserId;
        long iqcWarehouseId;
        List<long> iqcMenuIds;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>()
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .FirstAsync();
                tenantId = tenant.Id;

                var adminUser = await db.Queryable<SysUser>()
                    .Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted)
                    .FirstAsync();
                orgId = adminUser.OrgId;
                adminUserId = adminUser.Id;

                var now = DateTime.UtcNow;
                var iqcWh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = $"WH-IQC-{Guid.NewGuid():N}"[..16],
                    Name = "检验待检仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(iqcWh).ExecuteCommandAsync();
                iqcWarehouseId = iqcWh.Id;

                // 种入 1 条已确认待审核的采购订单、1 条待检验的 IQC、1 条在途调拨单、1 个超期销售订单
                await db.Insertable(new WmsPurOrderHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "PO-DASH-001",
                    DocType = PurchaseDocTypes.Order,
                    DocStatus = DocStatuses.Confirmed,
                    Progress = DocProgresses.NotStarted,
                    DeliveryDate = DateTime.Now.Date.AddDays(-2),
                    CreatedBy = adminUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsPurIqcHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = iqcWarehouseId,
                    DocNo = "IQC-DASH-001",
                    DocType = PurchaseDocTypes.Iqc,
                    DocStatus = DocStatuses.Draft,
                    Progress = DocProgresses.NotStarted,
                    CreatedBy = adminUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsTransferHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "TRF-DASH-001",
                    DocType = TransferDocTypes.Transfer,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.Partial,
                    TransferStatus = TransferStatuses.InTransit,
                    AuditedAt = now,
                    CreatedBy = adminUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsSalOrderHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    DocNo = "SO-OVERDUE-001",
                    DocType = SalesDocTypes.Order,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    DeliveryDate = DateTime.Now.Date.AddDays(-5),
                    CreatedBy = adminUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                iqcMenuIds = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted
                        && (m.PermissionCode == "lc:pur_iqc:select" || m.PermissionCode == "lc:pur_iqc:audit"))
                    .Select(m => m.Id)
                    .ToListAsync();
                iqcMenuIds.Should().NotBeEmpty();
            }
        }

        // 创建仅拥有来料检验权限的“质检员”角色与用户
        var roleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/roles", adminToken, new
        {
            name = "质检专员",
            code = "iqc_inspector",
            dataScope = DataScopeType.All,
            sort = 10,
            status = 1,
            menuIds = iqcMenuIds
        }));
        var roleRaw = await roleRes.Content.ReadAsStringAsync();
        roleRes.StatusCode.Should().Be(HttpStatusCode.OK, roleRaw);
        var roleId = ReadId(roleRaw);

        var userRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/users", adminToken, new
        {
            orgId,
            account = "iqc_user",
            password = "IqcUser@123",
            name = "张质检",
            status = 1,
            roleIds = new[] { roleId },
            warehouseIds = new[] { iqcWarehouseId }
        }));
        var userRaw = await userRes.Content.ReadAsStringAsync();
        userRes.StatusCode.Should().Be(HttpStatusCode.OK, userRaw);
        var iqcUserId = ReadId(userRaw);

        // 给张质检分派 1 个任务
        var taskRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", adminToken, new
        {
            type = "qc_follow",
            title = "复核批号来料质量",
            assigneeType = TaskAssigneeTypes.User,
            assigneeId = iqcUserId,
            dueAt = DateTime.UtcNow.AddDays(-1)
        }));
        taskRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 1. 管理员视角：能看到全部待办卡片与报表开关
        var adminOverview = await GetOverviewAsync(client, adminToken);
        adminOverview.CanViewInventoryAlerts.Should().BeTrue();
        adminOverview.CanViewReports.Should().BeTrue();
        adminOverview.Todos.Select(t => t.Key).Should().Contain(
            ["pending_receive", "pending_audit", "pending_transfer_in", "pending_iqc", "my_tasks"]);
        adminOverview.Todos.First(t => t.Key == "pending_transfer_in").Count.Should().Be(1);
        adminOverview.Todos.First(t => t.Key == "pending_iqc").Count.Should().Be(1);

        // 2. 质检专员视角：只能看到“待检验”、“待审核”（仅自己有审权且目前仅 IQC 草稿故待审 0）、“待处理任务”
        //    不应看到采购收货、调拨确认、库存/报表与超期采购/销售订单
        var iqcToken = await LoginAsync(client, "iqc_user", "IqcUser@123");
        var iqcOverview = await GetOverviewAsync(client, iqcToken);
        iqcOverview.RoleNames.Should().Contain("质检专员");
        iqcOverview.CanViewInventoryAlerts.Should().BeFalse();
        iqcOverview.CanViewReports.Should().BeFalse();
        iqcOverview.Reports.Should().BeNull();
        iqcOverview.Todos.Select(t => t.Key).Should().NotContain(["pending_receive", "pending_transfer_in"]);
        iqcOverview.Todos.First(t => t.Key == "pending_iqc").Count.Should().Be(1);
        iqcOverview.Todos.First(t => t.Key == "pending_audit").Count.Should().Be(0);
        iqcOverview.Todos.First(t => t.Key == "my_tasks").Count.Should().Be(1);
        iqcOverview.OverdueDocAlerts.Should().NotContain(d => d.DocNo == "SO-OVERDUE-001");
        iqcOverview.OverdueDocAlerts.Should().Contain(d => d.DocType == "sys_task" && d.DocNo == "复核批号来料质量");
    }

    [Fact]
    public async Task Overview_ShouldDetectZeroStockLowStock_ExpiringBarcodes_AndOverdueDocuments()
    {
        using var app = new DashboardAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client, "admin", "Admin@123");

        // 通过参数接口调整临期预警天数为 15 天，验证参数驱动生效
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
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
                var orgId = adminUser.OrgId;
                var now = DateTime.UtcNow;
                var today = DateTime.Now.Date;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    Code = "EA-D2",
                    Name = "件",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(uom).ExecuteCommandAsync();

                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    Code = "WH-D2",
                    Name = "预警测试仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(wh).ExecuteCommandAsync();

                var loc = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "LOC-D2-01",
                    Name = "A01",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(loc).ExecuteCommandAsync();

                // 物料 1：安全库存 50，但无任何 inv_balance 记录（0 库存，必须进入低库存预警）
                var matZero = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    Code = "MAT-ZERO-01",
                    Name = "零库存紧缺料",
                    ControlType = MaterialControlTypes.Lot,
                    StockUomId = uom.Id,
                    SafetyStock = 50m,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                // 物料 2：安全库存 20，现有 15 但锁定 10（可用 5 < 20，必须进入低库存预警）
                var matPartial = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    Code = "MAT-LOW-02",
                    Name = "锁定后不足料",
                    ControlType = MaterialControlTypes.Lot,
                    StockUomId = uom.Id,
                    SafetyStock = 20m,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                // 物料 3：品号级保质期物料（入库 25 天 + 保质 30 天 => 剩 5 天 <= 15 天预警）
                var matShelf = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    Code = "MAT-SHELF-03",
                    Name = "品号级临期试剂",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    SafetyStock = 0m,
                    ShelfLifeDays = 30,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                await db.Insertable(new[] { matZero, matPartial, matShelf }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new InvBalance
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matPartial.Id,
                        WarehouseId = wh.Id,
                        LocationId = loc.Id,
                        LotNo = "L02",
                        OnHand = 15m,
                        Locked = 10m,
                        NeedsCheck = false,
                        FirstInDate = today.AddDays(-5),
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new InvBalance
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matShelf.Id,
                        WarehouseId = wh.Id,
                        LocationId = loc.Id,
                        LotNo = string.Empty,
                        OnHand = 8m,
                        Locked = 0m,
                        NeedsCheck = false,
                        FirstInDate = today.AddDays(-25),
                        CreatedAt = now,
                        UpdatedAt = now
                    }
                }).ExecuteCommandAsync();

                // 条码效期测试：1 条已过期（-3天）、1 条临期（+10天 <= 15）、1 条未临期（+40天 > 15）
                await db.Insertable(new[]
                {
                    new BcBarcode
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        Code = "BC-EXP-NEG3",
                        Kind = BarcodeKinds.Lot,
                        MaterialId = matPartial.Id,
                        WarehouseId = wh.Id,
                        LocationId = loc.Id,
                        LotNo = "LOT-EXPIRED",
                        Qty = 4m,
                        UomId = uom.Id,
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        ValidStatus = BarcodeValidStatuses.Normal,
                        ExpireDate = today.AddDays(-3),
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new BcBarcode
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        Code = "BC-EXP-SOON10",
                        Kind = BarcodeKinds.Lot,
                        MaterialId = matPartial.Id,
                        WarehouseId = wh.Id,
                        LocationId = loc.Id,
                        LotNo = "LOT-SOON",
                        Qty = 6m,
                        UomId = uom.Id,
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        ValidStatus = BarcodeValidStatuses.Normal,
                        ExpireDate = today.AddDays(10),
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new BcBarcode
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        Code = "BC-EXP-SAFE40",
                        Kind = BarcodeKinds.Lot,
                        MaterialId = matPartial.Id,
                        WarehouseId = wh.Id,
                        LocationId = loc.Id,
                        LotNo = "LOT-SAFE",
                        Qty = 9m,
                        UomId = uom.Id,
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        ValidStatus = BarcodeValidStatuses.Normal,
                        ExpireDate = today.AddDays(40),
                        CreatedAt = now,
                        UpdatedAt = now
                    }
                }).ExecuteCommandAsync();

                // 超期未完成采购订单 + 盘点计划单 + 在途超时
                await db.Insertable(new WmsPurOrderHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    DocNo = "PO-LATE-001",
                    DocType = PurchaseDocTypes.Order,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.Partial,
                    DeliveryDate = today.AddDays(-4),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsStkPlanHeader
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = orgId,
                    DocNo = "STK-LATE-001",
                    DocType = StocktakeDocTypes.Plan,
                    DocStatus = DocStatuses.Confirmed,
                    Progress = DocProgresses.NotStarted,
                    Scope = "all",
                    PlanDate = today.AddDays(-2),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new InvInTransit
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    SourcePage = TransferDocTypes.Transfer,
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "TRF-LATE-001",
                    MaterialId = matPartial.Id,
                    LotNo = "L02",
                    FromWarehouseId = wh.Id,
                    FromLocationId = loc.Id,
                    ToWarehouseId = wh.Id,
                    Qty = 10m,
                    ConfirmedQty = 0m,
                    Status = InventoryInTransitStatuses.Open,
                    DispatchedAt = DateTime.UtcNow.AddDays(-6),
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        // 将 inv.expiry_warn_days 设为 15 天（Scoped HTTP）
        var setParamRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/inv.expiry_warn_days/values", adminToken, new
        {
            scopeType = "global",
            scopeId = 0L,
            value = "15"
        }));
        var setParamRaw = await setParamRes.Content.ReadAsStringAsync();
        setParamRes.StatusCode.Should().Be(HttpStatusCode.OK, setParamRaw);

        var overview = await GetOverviewAsync(client, adminToken);
        overview.ExpiryWarnDays.Should().Be(15);

        overview.LowStockTotal.Should().Be(2);
        var zeroAlert = overview.LowStockAlerts.Single(x => x.MaterialCode == "MAT-ZERO-01");
        zeroAlert.AvailableQty.Should().Be(0m);
        zeroAlert.ShortageQty.Should().Be(50m);
        var lowAlert = overview.LowStockAlerts.Single(x => x.MaterialCode == "MAT-LOW-02");
        lowAlert.OnHandQty.Should().Be(15m);
        lowAlert.AvailableQty.Should().Be(5m);
        lowAlert.ShortageQty.Should().Be(15m);

        overview.ExpiringTotal.Should().Be(3);
        overview.ExpiredTotal.Should().Be(1);
        overview.ExpiringAlerts.Select(x => x.BarcodeCode ?? x.MaterialCode).Should()
            .Contain(["BC-EXP-NEG3", "BC-EXP-SOON10", "MAT-SHELF-03"]);
        overview.ExpiringAlerts.Select(x => x.BarcodeCode).Should().NotContain("BC-EXP-SAFE40");

        overview.OverdueDocAlerts.Should().Contain(d => d.DocNo == "PO-LATE-001" && d.OverdueDays == 4);
        overview.OverdueDocAlerts.Should().Contain(d => d.DocNo == "STK-LATE-001" && d.OverdueDays == 2);
        overview.OverdueDocAlerts.Should().Contain(d => d.DocNo == "TRF-LATE-001" && d.OverdueDays >= 5);
    }

    [Fact]
    public async Task Overview_Reports_ShouldAggregateInOutAndOtherShareExcludingReversals()
    {
        using var app = new DashboardAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client, "admin", "Admin@123");

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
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
                var orgId = adminUser.OrgId;
                var now = DateTime.Now;

                var uomId = SnowFlakeSingle.Instance.NextId();
                var whId = SnowFlakeSingle.Instance.NextId();
                var locId = SnowFlakeSingle.Instance.NextId();
                var matId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new MdUom { Id = uomId, TenantId = tenant.Id, OrgId = orgId, Code = "KG-R", Name = "千克", Status = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow }).ExecuteCommandAsync();
                await db.Insertable(new MdWarehouse { Id = whId, TenantId = tenant.Id, OrgId = orgId, Code = "WH-R", Name = "报表主仓", Type = WarehouseTypes.Normal, Status = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow }).ExecuteCommandAsync();
                await db.Insertable(new MdLocation { Id = locId, TenantId = tenant.Id, OrgId = orgId, WarehouseId = whId, Code = "LOC-R", Name = "R01", Status = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow }).ExecuteCommandAsync();
                await db.Insertable(new MdMaterial { Id = matId, TenantId = tenant.Id, OrgId = orgId, Code = "MAT-R", Name = "报表料", ControlType = MaterialControlTypes.Item, StockUomId = uomId, Status = 1, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow }).ExecuteCommandAsync();

                var reversedOrigId = SnowFlakeSingle.Instance.NextId();
                var reversalId = SnowFlakeSingle.Instance.NextId();

                await db.Insertable(new[]
                {
                    // 采购入库 80
                    new InvLedger
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.PurchaseInbound,
                        Direction = InventoryDirections.In,
                        Qty = 80m,
                        BalanceAfter = 80m,
                        SourcePage = PurchaseDocTypes.Receipt,
                        SourceId = 1,
                        PostingId = 1,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddHours(9)
                    },
                    // 其他入库 20 => 总入库 100，其他入库占比 20%
                    new InvLedger
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.OtherInbound,
                        Direction = InventoryDirections.In,
                        Qty = 20m,
                        BalanceAfter = 100m,
                        SourcePage = "oth_in",
                        SourceId = 2,
                        PostingId = 2,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddDays(-1).AddHours(10)
                    },
                    // 销售出库 30
                    new InvLedger
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.SalesOutbound,
                        Direction = InventoryDirections.Out,
                        Qty = 30m,
                        BalanceAfter = 70m,
                        SourcePage = SalesDocTypes.Delivery,
                        SourceId = 3,
                        PostingId = 3,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddHours(11)
                    },
                    // 其他出库 10 => 总出库 40，其他出库占比 25%
                    new InvLedger
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.OtherOutbound,
                        Direction = InventoryDirections.Out,
                        Qty = 10m,
                        BalanceAfter = 60m,
                        SourcePage = "oth_out",
                        SourceId = 4,
                        PostingId = 4,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddHours(12)
                    },
                    // 一笔被冲销的原入库与冲销流水，应从有效汇总中剔除
                    new InvLedger
                    {
                        Id = reversedOrigId,
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.OtherInbound,
                        Direction = InventoryDirections.In,
                        Qty = 999m,
                        BalanceAfter = 1059m,
                        SourcePage = "oth_in",
                        SourceId = 5,
                        PostingId = 5,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddHours(13)
                    },
                    new InvLedger
                    {
                        Id = reversalId,
                        TenantId = tenant.Id,
                        MaterialId = matId,
                        WarehouseId = whId,
                        LocationId = locId,
                        LotNo = string.Empty,
                        ChangeType = InventoryChangeTypes.OtherInbound,
                        Direction = InventoryDirections.Out,
                        Qty = 999m,
                        BalanceAfter = 60m,
                        SourcePage = "oth_in",
                        SourceId = 5,
                        PostingId = 6,
                        ReversalOfId = reversedOrigId,
                        OperatorId = adminUser.Id,
                        OccurredAt = now.Date.AddHours(14)
                    }
                }).ExecuteCommandAsync();
            }
        }

        var overview = await GetOverviewAsync(client, adminToken, days: 7);
        var reports = overview.Reports!;
        reports.Should().NotBeNull();
        reports.Days.Should().Be(7);
        reports.DailySeries.Should().HaveCount(7);
        reports.TotalInQty.Should().Be(100m);
        reports.TotalOutQty.Should().Be(40m);
        reports.NetQty.Should().Be(60m);
        reports.OtherInQty.Should().Be(20m);
        reports.OtherInRatioPercent.Should().Be(20m);
        reports.OtherOutQty.Should().Be(10m);
        reports.OtherOutRatioPercent.Should().Be(25m);
        reports.WarehouseBreakdown.Should().Contain(w => w.WarehouseName == "报表主仓" && w.InQty == 100m && w.OutQty == 40m);
        reports.ChangeTypeBreakdown.Should().Contain(c => c.ChangeType == InventoryChangeTypes.OtherInbound && c.RatioPercent == 20m);
    }

    private static List<JsonElement> FlattenMenuNodes(JsonElement nodes)
    {
        var list = new List<JsonElement>();
        if (nodes.ValueKind != JsonValueKind.Array)
        {
            return list;
        }
        foreach (var item in nodes.EnumerateArray())
        {
            list.Add(item);
            if (item.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                list.AddRange(FlattenMenuNodes(children));
            }
        }
        return list;
    }

    [Fact]
    public async Task AuthMe_ShouldReturnTenantName_FixSeederClient_AndExcludeMobileWorkMenusFromWeb()
    {
        using var app = new DashboardAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await PickingSeeder.SeedAsync(db);
                await PutawayReplenishSeeder.SeedAsync(db);

                // 模拟存量旧库中被错误标为 All / Web 的移动端 /work/* 菜单
                await db.Updateable<SysMenu>()
                    .SetColumns(m => new SysMenu { Client = MenuClient.All })
                    .Where(m => m.Path == "/work/picking" && !m.IsDeleted)
                    .ExecuteCommandAsync();
                await db.Updateable<SysMenu>()
                    .SetColumns(m => new SysMenu { Client = MenuClient.Web })
                    .Where(m => m.Path == "/work/putaway-replenish" && !m.IsDeleted)
                    .ExecuteCommandAsync();

                // 再次运行 Seeder 必须幂等纠正为 MenuClient.Mobile
                await PickingSeeder.SeedAsync(db);
                await PutawayReplenishSeeder.SeedAsync(db);

                var pickPda = await db.Queryable<SysMenu>()
                    .Where(m => m.Path == "/work/picking" && !m.IsDeleted)
                    .FirstAsync();
                var putawayPda = await db.Queryable<SysMenu>()
                    .Where(m => m.Path == "/work/putaway-replenish" && !m.IsDeleted)
                    .FirstAsync();
                pickPda.Client.Should().Be(MenuClient.Mobile);
                putawayPda.Client.Should().Be(MenuClient.Mobile);
            }
        }

        // Web 端调用 /api/v1/auth/me：返回真实租户名称且不含任何 /work/* 移动端菜单
        var webToken = await LoginAsync(client, "admin", "Admin@123");
        var webMeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webToken));
        var webMeRaw = await webMeRes.Content.ReadAsStringAsync();
        webMeRes.StatusCode.Should().Be(HttpStatusCode.OK, webMeRaw);

        var webData = JsonSerializer.Deserialize<JsonElement>(webMeRaw, JsonOptions).GetProperty("data");
        webData.GetProperty("tenantName").GetString().Should().Be("默认租户");
        webData.GetProperty("tenantCode").GetString().Should().Be("default");
        webData.GetProperty("user").GetProperty("tenantName").GetString().Should().Be("默认租户");
        webData.GetProperty("user").GetProperty("tenantCode").GetString().Should().Be("default");

        var webMenus = FlattenMenuNodes(webData.GetProperty("menus"));
        webMenus.Should().NotContain(m => m.GetProperty("path").GetString() == "/work/picking");
        webMenus.Should().NotContain(m => m.GetProperty("path").GetString() == "/work/putaway-replenish");
        webMenus.Should().NotContain(m => (m.GetProperty("path").GetString() ?? string.Empty).StartsWith("/work/", StringComparison.OrdinalIgnoreCase));
        webMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/wms/pick-lists");
        webMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/wms/putaway-rules");

        // App 端调用 /api/v1/auth/me 仍正常返回移动端 /work/* 菜单
        var appLoginRes = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123",
            client = "app"
        });
        var appLoginRaw = await appLoginRes.Content.ReadAsStringAsync();
        appLoginRes.StatusCode.Should().Be(HttpStatusCode.OK, appLoginRaw);
        var appToken = JsonSerializer.Deserialize<JsonElement>(appLoginRaw, JsonOptions)
            .GetProperty("data").GetProperty("accessToken").GetString()!;

        var appMeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appToken));
        var appMeRaw = await appMeRes.Content.ReadAsStringAsync();
        appMeRes.StatusCode.Should().Be(HttpStatusCode.OK, appMeRaw);
        var appMenus = FlattenMenuNodes(JsonSerializer.Deserialize<JsonElement>(appMeRaw, JsonOptions)
            .GetProperty("data").GetProperty("menus"));
        appMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/work/picking");
        appMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/work/putaway-replenish");
    }
}
