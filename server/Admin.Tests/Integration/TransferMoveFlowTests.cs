using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Transfer;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// WP11 调拨移库（Spec §12.5）集成测试（WebApplicationFactory 全链路验证）。
/// </summary>
public sealed class TransferMoveFlowTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class TransferAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public TransferAppFactory()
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
                    services.AddTransferServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            TransferSchemaMigrator.InitializeTables(db);
            await TransferSeeder.SeedAsync(db);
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

    private sealed record TransferTestFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long Wh1Id,
        long Loc1AId,
        long Loc1BId,
        long Wh2Id,
        long Loc2AId,
        long UomId,
        long MaterialId);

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

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<TransferTestFixture> SeedTestMasterDataAndStockAsync(
        TransferAppFactory app,
        decimal initialStockQty = 100m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

        long tenantId, orgId, adminUserId;
        long wh1Id, loc1AId, loc1BId, wh2Id, loc2AId, uomId, matId;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            tenant.Should().NotBeNull();
            tenantId = tenant.Id;

            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            adminUser.Should().NotBeNull();
            adminUserId = adminUser.Id;
            orgId = adminUser.OrgId;

            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "件",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();
            uomId = uom.Id;

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WH1-{Guid.NewGuid():N}"[..16],
                Name = "调出主仓",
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
                OrgId = orgId,
                Code = $"WH2-{Guid.NewGuid():N}"[..16],
                Name = "调入分仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();
            wh1Id = wh1.Id;
            wh2Id = wh2.Id;

            var loc1A = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = "A01",
                Name = "A01货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc1B = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = "A02",
                Name = "A02货位",
                IsDefault = false,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2A = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = wh2.Id,
                Code = "B01",
                Name = "B01货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1A, loc1B, loc2A }).ExecuteCommandAsync();
            loc1AId = loc1A.Id;
            loc1BId = loc1B.Id;
            loc2AId = loc2A.Id;

            var mat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-TRF-{Guid.NewGuid():N}"[..18],
                Name = "调拨测试物料",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1A.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(mat).ExecuteCommandAsync();
            matId = mat.Id;
        }

        // 通过 HTTP 登录或直接切租户初始化 Wh1-Loc1A 期初库存
        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        var inboundRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/stock-in", token, new
        {
            sourcePage = "init_seed",
            sourceId = SnowFlakeSingle.Instance.NextId(),
            sourceNo = "INIT-SEED",
            changeType = InventoryChangeTypes.OtherInbound,
            lines = new[]
            {
                new
                {
                    materialId = matId,
                    warehouseId = wh1Id,
                    locationId = loc1AId,
                    qty = initialStockQty,
                    uomId = uomId
                }
            }
        }, idempotencyKey: $"init-seed-{Guid.NewGuid():N}"));

        // 若 /api/v1/inventory/stock-in 不存在，则直接调用 Kernel 过账（同时保持租户上下文）
        if (inboundRes.StatusCode == HttpStatusCode.NotFound)
        {
            var tenantCtx = scope.ServiceProvider.GetRequiredService<Admin.Framework.Tenancy.ICurrentTenant>();
            using (tenantCtx.Change(tenantId))
            {
                await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"init-seed-{Guid.NewGuid():N}",
                    SourcePage = "init_seed",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "INIT-SEED",
                    Action = "init",
                    Commands =
                    [
                        PostingCommand.In(
                            new InventoryDimensionKey(matId, wh1Id, loc1AId),
                            initialStockQty,
                            InventoryChangeTypes.OtherInbound)
                    ]
                });
            }
        }
        else
        {
            inboundRes.StatusCode.Should().Be(HttpStatusCode.OK, await inboundRes.Content.ReadAsStringAsync());
        }

        return new TransferTestFixture(
            tenantId, orgId, adminUserId,
            wh1Id, loc1AId, loc1BId,
            wh2Id, loc2AId,
            uomId, matId);
    }

    private static async Task<(long Id, JsonElement Data)> CreateDocAsync(
        HttpClient client,
        string token,
        string pageCode,
        object body)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}", token, body));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} create failed: {raw}");
        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        var id = long.Parse(data.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        return (id, data);
    }

    private static async Task ConfirmAndAuditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} confirm failed: {await cRes.Content.ReadAsStringAsync()}");

        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} audit failed: {await aRes.Content.ReadAsStringAsync()}");
    }

    private static async Task<(long UserId, string Account, long RoleId)> CreateUserWithTransferPermsAsync(
        TransferAppFactory app,
        long tenantId,
        long orgId,
        bool grantConfirmInPerm,
        params long[] warehouseIds)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;
        var account = $"trf_usr_{Guid.NewGuid():N}"[..16];

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = $"trf_role_{Guid.NewGuid():N}"[..18],
                Name = "调拨操作员角色",
                DataScope = Admin.Framework.DataScope.DataScopeType.All,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(role).ExecuteCommandAsync();

            var user = new SysUser
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Account = account,
                Name = "调拨接收员",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Test@12345"),
                Status = 1,
                IsTenantAdmin = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(user).ExecuteCommandAsync();

            await db.Insertable(new SysUserRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                UserId = user.Id,
                RoleId = role.Id,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            if (warehouseIds.Length > 0)
            {
                var whLinks = warehouseIds.Distinct().Select(whId => new SysUserWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = user.Id,
                    WarehouseId = whId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(whLinks).ExecuteCommandAsync();
            }

            var allowedPerms = new List<string>
            {
                $"lc:{TransferDocTypes.Transfer}:select",
                $"lc:{TransferDocTypes.Transfer}:create",
                $"lc:{TransferDocTypes.Transfer}:update",
                $"lc:{TransferDocTypes.Transfer}:audit",
                $"lc:{TransferDocTypes.Transfer}:other"
            };
            if (grantConfirmInPerm)
            {
                allowedPerms.Add(TransferPermissions.TransferConfirmIn);
            }

            var menuIds = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null && allowedPerms.Contains(m.PermissionCode))
                .Select(m => m.Id)
                .ToListAsync();

            var roleMenus = menuIds.Select(mid => new SysRoleMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RoleId = role.Id,
                MenuId = mid,
                CreatedAt = now,
                UpdatedAt = now
            }).ToList();
            if (roleMenus.Count > 0)
            {
                await db.Insertable(roleMenus).ExecuteCommandAsync();
            }

            return (user.Id, account, role.Id);
        }
    }

    private static async Task<decimal> GetBalanceOnHandAsync(
        ISqlSugarClient db,
        long tenantId,
        long materialId,
        long warehouseId,
        long locationId)
    {
        using (db.WithoutTenantFilter())
        {
            var bal = await db.Queryable<InvBalance>()
                .Where(b => b.TenantId == tenantId
                         && b.MaterialId == materialId
                         && b.WarehouseId == warehouseId
                         && b.LocationId == locationId
                         && !b.IsDeleted)
                .FirstAsync();
            return bal?.OnHand ?? 0m;
        }
    }

    [Fact]
    public async Task TransferSeeder_IsIdempotent_ValidatesConfigs_AndRegistersMenusAndSerialRules()
    {
        using var app = new TransferAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var definitions = new TransferDocTypeProvider()
            .GetDefinitions()
            .ToDictionary(d => d.Code, StringComparer.Ordinal);

        definitions.Keys.Should().BeEquivalentTo([TransferDocTypes.Move, TransferDocTypes.Transfer]);

        var configs = TransferSeeder.BuildAllPageConfigs();
        configs.Should().HaveCount(2);

        foreach (var cfg in configs)
        {
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, new DocumentSystemPageSource(definitions[cfg.Basic.Code])))
                .ToList();
            errors.Should().BeEmpty($"页面 {cfg.Basic.Code} 必须通过 PageConfigValidator 硬校验");
        }

        int menuCount1, pageCount1, versionCount1, serialCount1, tenantMenuCount1, roleMenuCount1;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var dirMenu = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == "/trf")
                .FirstAsync();
            dirMenu.Should().NotBeNull();
            dirMenu.Title.Should().Be("调拨移库");
            dirMenu.Sort.Should().Be(48);

            var permCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null)
                .Select(m => m.PermissionCode!)
                .ToListAsync();
            permCodes.Should().OnlyHaveUniqueItems();
            permCodes.Should().Contain(TransferPermissions.TransferConfirmIn);
            permCodes.Should().Contain($"lc:{TransferDocTypes.Move}:other");
            permCodes.Should().Contain($"lc:{TransferDocTypes.Transfer}:other");

            var defaultTenant = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted && t.Code == "default")
                .FirstAsync();
            defaultTenant.Should().NotBeNull();
            var serialCodes = await db.Queryable<SysSerialRule>()
                .Where(r => !r.IsDeleted && r.TenantId == defaultTenant.Id && (r.Code == TransferNumberRules.Move || r.Code == TransferNumberRules.Transfer))
                .ToListAsync();
            serialCodes.Should().HaveCount(2);
            serialCodes.Should().Contain(r => r.Code == TransferNumberRules.Move && r.Pattern == "MOV-{yyyyMMdd}-{seq:4}");
            serialCodes.Should().Contain(r => r.Code == TransferNumberRules.Transfer && r.Pattern == "TRF-{yyyyMMdd}-{seq:4}");

            menuCount1 = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
            pageCount1 = await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync();
            versionCount1 = await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync();
            serialCount1 = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();
            tenantMenuCount1 = await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync();
            roleMenuCount1 = await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync();
        }

        // 幂等重复执行
        await TransferSeeder.SeedAsync(db);
        await PermissionActionMigrator.MigrateAsync(db);
        await DatabaseSeeder.SeedAsync(db);
        await TransferSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCount1);
            (await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync()).Should().Be(pageCount1);
            (await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync()).Should().Be(versionCount1);
            (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync()).Should().Be(serialCount1);
            (await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync()).Should().Be(tenantMenuCount1);
            (await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync()).Should().Be(roleMenuCount1);
        }
    }

    [Fact]
    public async Task SameWarehouseMove_PairedPostingKeepsTotalConstant_And_CrossWarehouseOrSameLocationBlocked422()
    {
        using var app = new TransferAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAndStockAsync(app, initialStockQty: 50m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 跨仓移库（to_warehouse_id != warehouse_id）应被 422 拦截
        var crossWhRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Move}", token, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
            move_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc2AId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        crossWhRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await crossWhRes.Content.ReadAsStringAsync());

        // 2. 同库位移库（fromLocation == toLocation）应被 422 拦截
        var sameLocRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Move}", token, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            move_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        sameLocRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await sameLocRes.Content.ReadAsStringAsync());

        // 3. 合法同仓移库（Wh1 Loc1A -> Loc1B，20 件）-> 确认 -> 审核 -> 执行移库
        var (moveId, _) = await CreateDocAsync(client, token, TransferDocTypes.Move, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            move_date = DateTime.UtcNow.ToString("O"),
            move_reason = "库区整理移库",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 20m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc1BId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        await ConfirmAndAuditAsync(client, token, TransferDocTypes.Move, moveId);

        // 验证审核即成对记账（move_out + move_in），总库存保持 50 不变（Loc1A=30, Loc1B=20）
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        var bal1A = await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId);
        var bal1B = await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1BId);
        bal1A.Should().Be(30m);
        bal1B.Should().Be(20m);
        (bal1A + bal1B).Should().Be(50m);

        using (db.WithoutTenantFilter())
        {
            var moveLedgers = await db.Queryable<InvLedger>()
                .Where(l => l.TenantId == fx.TenantId && l.SourcePage == TransferDocTypes.Move && l.SourceId == moveId)
                .ToListAsync();
            moveLedgers.Should().HaveCount(2);
            moveLedgers.Should().Contain(l => l.ChangeType == InventoryChangeTypes.MoveOut && l.Direction == InventoryDirections.Out && l.Qty == 20m && l.LocationId == fx.Loc1AId);
            moveLedgers.Should().Contain(l => l.ChangeType == InventoryChangeTypes.MoveIn && l.Direction == InventoryDirections.In && l.Qty == 20m && l.LocationId == fx.Loc1BId);

            // 审核过账后处于 Audited 且 Completed，可反审核冲销
            var hdr = await db.Queryable<WmsMoveHeader>().Where(h => h.Id == moveId).FirstAsync();
            hdr.DocStatus.Should().Be(DocStatuses.Audited);
            hdr.Progress.Should().Be(DocProgresses.Completed);
        }

        // 4. 验证开启 doc.auto_audit 时保存即自动审核并执行移库（再移 5 件）
        using (db.WithoutTenantFilter())
        {
            var now = DateTime.UtcNow;
            var existingParam = await db.Queryable<SysParamDef>().Where(p => p.Key == TransferParamKeys.DocAutoAudit && !p.IsDeleted).FirstAsync();
            if (existingParam is null)
            {
                await db.Insertable(new SysParamDef
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    Key = TransferParamKeys.DocAutoAudit,
                    Name = "单据保存自动审核",
                    Module = "warehouse",
                    ValueType = ParamValueTypes.Bool,
                    DefaultValue = "false",
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
            var existingVal = await db.Queryable<SysParamValue>()
                .Where(v => v.TenantId == fx.TenantId && v.Key == TransferParamKeys.DocAutoAudit && v.ScopeType == ParamScopeTypes.Global && !v.IsDeleted)
                .FirstAsync();
            if (existingVal is null)
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Key = TransferParamKeys.DocAutoAudit,
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = "true",
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
            else
            {
                await db.Updateable<SysParamValue>()
                    .SetColumns(v => new SysParamValue { Value = "true", UpdatedAt = now })
                    .Where(v => v.Id == existingVal.Id)
                    .ExecuteCommandAsync();
            }
        }
        scope.ServiceProvider.GetRequiredService<IParamResolver>().InvalidateCache(fx.TenantId);

        var (autoMoveId, autoMoveData) = await CreateDocAsync(client, token, TransferDocTypes.Move, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            move_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc1BId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        autoMoveData.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        autoMoveData.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);

        (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(25m);
        (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1BId)).Should().Be(25m);
        _ = autoMoveId;
    }

    [Fact]
    public async Task InterWarehouseTransfer_FullLifecycle_Isolation_Shortage_UnauditGuard_AndCompletion()
    {
        using var app = new TransferAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAndStockAsync(app, initialStockQty: 60m);
        var receiver = await CreateUserWithTransferPermsAsync(app, fx.TenantId, fx.OrgId, grantConfirmInPerm: true, fx.Wh2Id);
        var outsider = await CreateUserWithTransferPermsAsync(app, fx.TenantId, fx.OrgId, grantConfirmInPerm: false, fx.Wh2Id);

        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var receiverToken = await LoginAsync(client, receiver.Account, "Test@12345");
        var outsiderToken = await LoginAsync(client, outsider.Account, "Test@12345");

        // 1. 同仓调拨（Wh1 -> Wh1）应被 422 拦截
        var sameWhTrfRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}", adminToken, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc1BId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        sameWhTrfRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await sameWhTrfRes.Content.ReadAsStringAsync());

        // 2. 创建无源仓间调拨单（Wh1 Loc1A -> Wh2 Loc2A，30 件，指定接收人 receiver.UserId）
        var (trfId, trfData) = await CreateDocAsync(client, adminToken, TransferDocTypes.Transfer, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
            receiver_user_id = receiver.UserId.ToString(CultureInfo.InvariantCulture),
            transfer_date = DateTime.UtcNow.ToString("O"),
            no_source = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 30m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc2AId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var trfLineId = long.Parse(trfData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 3. 确认 -> 审核调出：验证扣减 Wh1、产生 inv_in_transit、生成 transfer_in 任务
        await ConfirmAndAuditAsync(client, adminToken, TransferDocTypes.Transfer, trfId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(30m);
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh2Id, fx.Loc2AId)).Should().Be(0m);

            using (db.WithoutTenantFilter())
            {
                var transit = await db.Queryable<InvInTransit>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourcePage == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                transit.Should().NotBeNull();
                transit.Qty.Should().Be(30m);
                transit.ConfirmedQty.Should().Be(0m);
                transit.Status.Should().Be(InventoryInTransitStatuses.Open);

                var hdr = await db.Queryable<WmsTransferHeader>().Where(h => h.Id == trfId).FirstAsync();
                hdr.TransferStatus.Should().Be(TransferStatuses.InTransit);
                hdr.OutPostingId.Should().BeGreaterThan(0);

                var line = await db.Queryable<WmsTransferLine>().Where(l => l.Id == trfLineId).FirstAsync();
                line.OutQty.Should().Be(30m);
                line.InQty.Should().Be(0m);
                line.InTransitId.Should().Be(transit.Id);

                var inTask = await db.Queryable<SysTask>()
                    .Where(t => t.TenantId == fx.TenantId && t.Type == TransferTaskTypes.TransferIn && t.SourceType == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                inTask.Should().NotBeNull();
                inTask.AssigneeType.Should().Be(TaskAssigneeTypes.User);
                inTask.AssigneeId.Should().Be(receiver.UserId);
                inTask.Status.Should().Be(TaskStatuses.Open);
            }
        }

        // 4. 非调入方确认（即使 admin 管理员）必须返回 403
        var adminConfirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{TransferDocTypes.Transfer}/{trfId}/actions/execute", adminToken, new
        {
            qty = 30m,
            lineId = trfLineId
        }));
        adminConfirmRes.StatusCode.Should().Be(HttpStatusCode.Forbidden, await adminConfirmRes.Content.ReadAsStringAsync());

        var outsiderConfirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/{trfId}/actions/execute", outsiderToken, new
        {
            payload = new { qty = 30m, lineId = trfLineId }
        }));
        outsiderConfirmRes.StatusCode.Should().Be(HttpStatusCode.Forbidden, await outsiderConfirmRes.Content.ReadAsStringAsync());

        // 5. 调入数量超调出（35 > 30）返回 422
        var overQtyRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{TransferDocTypes.Transfer}/{trfId}/actions/execute", receiverToken, new
        {
            qty = 35m,
            lineId = trfLineId
        }));
        overQtyRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overQtyRes.Content.ReadAsStringAsync());

        // 6. 少收不填原因（20 < 30，无 reason）返回 422
        var shortNoReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{TransferDocTypes.Transfer}/{trfId}/actions/execute", receiverToken, new
        {
            qty = 20m,
            lineId = trfLineId
        }));
        shortNoReasonRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await shortNoReasonRes.Content.ReadAsStringAsync());

        // 7. 少收填原因（实收 20，差额 10）-> 200 OK：差额留在途，生成 transfer_short_handle 任务
        var shortOkRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{TransferDocTypes.Transfer}/{trfId}/actions/execute", receiverToken, new
        {
            qty = 20m,
            lineId = trfLineId,
            reason = "运输破损少收10件"
        }));
        shortOkRes.StatusCode.Should().Be(HttpStatusCode.OK, await shortOkRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh2Id, fx.Loc2AId)).Should().Be(20m);

            using (db.WithoutTenantFilter())
            {
                var transit = await db.Queryable<InvInTransit>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourcePage == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                transit.ConfirmedQty.Should().Be(20m);
                transit.Status.Should().Be(InventoryInTransitStatuses.Partial);

                var hdr = await db.Queryable<WmsTransferHeader>().Where(h => h.Id == trfId).FirstAsync();
                hdr.TransferStatus.Should().Be(TransferStatuses.PartialIn);
                hdr.DocStatus.Should().Be(DocStatuses.Audited);
                hdr.Progress.Should().Be(DocProgresses.Partial);
                hdr.InPostingId.Should().BeGreaterThan(0);

                var shortTask = await db.Queryable<SysTask>()
                    .Where(t => t.TenantId == fx.TenantId && t.Type == TransferTaskTypes.TransferShortHandle && t.SourceType == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                shortTask.Should().NotBeNull();
                shortTask.AssigneeType.Should().Be(TaskAssigneeTypes.User);
                shortTask.AssigneeId.Should().Be(fx.AdminUserId);
                shortTask.Status.Should().Be(TaskStatuses.Open);
            }
        }

        // 8. 已有部分调入后禁止反审核撤销调出（422）
        var unauditAfterPartialRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/status", adminToken, new
        {
            ids = new[] { trfId },
            to = 1
        }));
        unauditAfterPartialRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await unauditAfterPartialRes.Content.ReadAsStringAsync());

        // 9. 全量确认剩余在途 10 件（通过 /api/v1/lc/{code}/{id}/actions/execute 缺省全额确认剩余量）-> 在途清零、调入仓=30、单据关闭、关联任务关闭
        var finalConfirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/{trfId}/actions/execute", receiverToken, new { }));
        finalConfirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await finalConfirmRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(30m);
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh2Id, fx.Loc2AId)).Should().Be(30m);

            using (db.WithoutTenantFilter())
            {
                var transit = await db.Queryable<InvInTransit>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourcePage == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                transit.ConfirmedQty.Should().Be(30m);
                transit.Status.Should().Be(InventoryInTransitStatuses.Closed);

                var hdr = await db.Queryable<WmsTransferHeader>().Where(h => h.Id == trfId).FirstAsync();
                hdr.TransferStatus.Should().Be(TransferStatuses.Completed);
                hdr.DocStatus.Should().Be(DocStatuses.Closed);
                hdr.Progress.Should().Be(DocProgresses.Completed);

                var line = await db.Queryable<WmsTransferLine>().Where(l => l.Id == trfLineId).FirstAsync();
                line.InQty.Should().Be(30m);
                line.ExecutedQty.Should().Be(30m);

                var tasks = await db.Queryable<SysTask>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourceType == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .ToListAsync();
                tasks.Should().NotBeEmpty();
                tasks.Should().OnlyContain(t => t.Status == TaskStatuses.Closed);
            }
        }
    }

    [Fact]
    public async Task InterWarehouseTransfer_UnauditBeforeConfirm_ReversesTransitOut_And_RoleConfirmWithLineQtysWorks()
    {
        using var app = new TransferAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAndStockAsync(app, initialStockQty: 40m);
        var roleReceiver = await CreateUserWithTransferPermsAsync(app, fx.TenantId, fx.OrgId, grantConfirmInPerm: false, fx.Wh2Id);
        var noRoleUser = await CreateUserWithTransferPermsAsync(app, fx.TenantId, fx.OrgId, grantConfirmInPerm: false, fx.Wh2Id);

        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var roleReceiverToken = await LoginAsync(client, roleReceiver.Account, "Test@12345");
        var noRoleToken = await LoginAsync(client, noRoleUser.Account, "Test@12345");

        // 1. 创建按角色隔离的调拨单（receiver_role_id = roleReceiver.RoleId）
        var (trfId, trfData) = await CreateDocAsync(client, adminToken, TransferDocTypes.Transfer, new
        {
            warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
            receiver_role_id = roleReceiver.RoleId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 15m,
                    warehouse_id = fx.Wh1Id.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Loc1AId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.Wh2Id.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.Loc2AId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var lineId = long.Parse(trfData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 2. 确认 -> 审核 -> 未确认调入前反审核撤销调出
        await ConfirmAndAuditAsync(client, adminToken, TransferDocTypes.Transfer, trfId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(25m);
        }

        var unauditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/status", adminToken, new
        {
            ids = new[] { trfId },
            to = 1
        }));
        unauditRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(40m);

            using (db.WithoutTenantFilter())
            {
                var hdr = await db.Queryable<WmsTransferHeader>().Where(h => h.Id == trfId).FirstAsync();
                hdr.TransferStatus.Should().Be(TransferStatuses.Draft);
                hdr.OutPostingId.Should().BeNull();

                var line = await db.Queryable<WmsTransferLine>().Where(l => l.Id == lineId).FirstAsync();
                line.OutQty.Should().Be(0m);
                line.InTransitId.Should().BeNull();

                var transit = await db.Queryable<InvInTransit>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourcePage == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .FirstAsync();
                transit.Status.Should().Be(InventoryInTransitStatuses.Reversed);

                var tasks = await db.Queryable<SysTask>()
                    .Where(t => t.TenantId == fx.TenantId && t.SourceType == TransferDocTypes.Transfer && t.SourceId == trfId && !t.IsDeleted)
                    .ToListAsync();
                tasks.Should().ContainSingle();
                tasks[0].Status.Should().Be(TaskStatuses.Closed);
            }
        }

        // 3. 重新审核调出，测试角色隔离与 Payload["lineQtys"] map
        var reAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/status", adminToken, new
        {
            ids = new[] { trfId },
            to = 2
        }));
        reAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await reAuditRes.Content.ReadAsStringAsync());

        var noRoleRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/{trfId}/actions/execute", noRoleToken, new
        {
            payload = new Dictionary<string, object?>
            {
                ["lineQtys"] = new Dictionary<string, decimal> { [lineId.ToString(CultureInfo.InvariantCulture)] = 15m }
            }
        }));
        noRoleRes.StatusCode.Should().Be(HttpStatusCode.Forbidden, await noRoleRes.Content.ReadAsStringAsync());

        var roleOkRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{TransferDocTypes.Transfer}/{trfId}/actions/execute", roleReceiverToken, new
        {
            payload = new Dictionary<string, object?>
            {
                ["lineQtys"] = new Dictionary<string, decimal> { [lineId.ToString(CultureInfo.InvariantCulture)] = 15m }
            }
        }));
        roleOkRes.StatusCode.Should().Be(HttpStatusCode.OK, await roleOkRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh1Id, fx.Loc1AId)).Should().Be(25m);
            (await GetBalanceOnHandAsync(db, fx.TenantId, fx.MaterialId, fx.Wh2Id, fx.Loc2AId)).Should().Be(15m);
        }
    }
}
