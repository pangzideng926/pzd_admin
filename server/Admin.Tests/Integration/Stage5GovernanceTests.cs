using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 第 5 阶段：统一审核过账、禁止自审参数、按用户分仓、租户 MES 开关与低代码系统内置页保护集成测试。
/// </summary>
public sealed class Stage5GovernanceTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Stage5AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Stage5AppFactory()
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

        public Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            return Task.CompletedTask;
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

    private sealed record GovernanceMasterFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long WhAId,
        long LocAId,
        long WhBId,
        long LocBId,
        long MaterialId,
        long UomId,
        long OperatorRoleId);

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
            password
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"login failed for {account}: {raw}");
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
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind} when reading long.")
        };

    private static async Task<GovernanceMasterFixture> SeedMasterFixtureAsync(Stage5AppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default").FirstAsync();
            var admin = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var orgId = admin.OrgId;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"EA-{Guid.NewGuid():N}"[..12],
                Name = "件",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var whA = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-A-{Guid.NewGuid():N}"[..14],
                Name = "主仓库A",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var whB = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-B-{Guid.NewGuid():N}"[..14],
                Name = "分仓库B",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { whA, whB }).ExecuteCommandAsync();

            var locA = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = whA.Id,
                Code = "A-01",
                Name = "A库位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locB = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = whB.Id,
                Code = "B-01",
                Name = "B库位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { locA, locB }).ExecuteCommandAsync();

            var material = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"MAT-S5-{Guid.NewGuid():N}"[..16],
                Name = "治理测试物料",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = whA.Id,
                DefaultLocationId = locA.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(material).ExecuteCommandAsync();

            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                Code = $"s5_op_{Guid.NewGuid():N}"[..16],
                Name = "五期操作员",
                DataScope = DataScopeType.All,
                Status = 1,
                Sort = 90,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(role).ExecuteCommandAsync();

            var menuIds = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted)
                .Select(m => m.Id)
                .ToListAsync();
            var roleMenus = menuIds.Select(mid => new SysRoleMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                RoleId = role.Id,
                MenuId = mid,
                CreatedAt = now,
                UpdatedAt = now
            }).ToList();
            if (roleMenus.Count > 0)
            {
                await db.Insertable(roleMenus).ExecuteCommandAsync();
            }

            return new GovernanceMasterFixture(
                tenant.Id,
                orgId,
                admin.Id,
                whA.Id,
                locA.Id,
                whB.Id,
                locB.Id,
                material.Id,
                uom.Id,
                role.Id);
        }
    }

    private static async Task<long> CreateOperatorUserAsync(
        HttpClient client,
        string adminToken,
        GovernanceMasterFixture fx,
        string account,
        params long[] warehouseIds)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/users", adminToken, new
        {
            orgId = fx.OrgId,
            account,
            password = "User@12345",
            name = account,
            status = 1,
            roleIds = new[] { fx.OperatorRoleId },
            warehouseIds
        }));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"create user {account} failed: {raw}");
        return ReadLong(JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data").GetProperty("id"));
    }

    private static async Task SeedStockBalanceAsync(
        Stage5AppFactory app,
        GovernanceMasterFixture fx,
        long warehouseId,
        long locationId,
        decimal qty)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            await db.Insertable(new InvBalance
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = fx.TenantId,
                WarehouseId = warehouseId,
                LocationId = locationId,
                MaterialId = fx.MaterialId,
                LotNo = string.Empty,
                OnHand = qty,
                Locked = 0m,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
        }
    }

    [Fact]
    public async Task UnifiedPosting_SingleStepDocsAuditPostsAndUnauditReverses_WhileTransferKeepsTwoStep()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedMasterFixtureAsync(app);
        await SeedStockBalanceAsync(app, fx, fx.WhAId, fx.LocAId, 50m);

        // 1. 新建 oth_out 并确认 -> 尚未过账
        var createOutRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", adminToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    qty = 12m
                }
            }
        }));
        var createOutRaw = await createOutRes.Content.ReadAsStringAsync();
        createOutRes.StatusCode.Should().Be(HttpStatusCode.OK, createOutRaw);
        var outId = ReadLong(JsonSerializer.Deserialize<JsonElement>(createOutRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        var confirmOutRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", adminToken, new { ids = new[] { outId }, to = 1 }));
        confirmOutRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmOutRes.Content.ReadAsStringAsync());

        // 独立 execute 动作已移除，调用应被拒绝
        var obsoleteExecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/oth_out/{outId}/actions/execute", adminToken, new { }));
        obsoleteExecRes.IsSuccessStatusCode.Should().BeFalse();

        // 2. 审核即过账 -> 库存 50 -> 38 且产生扣减流水
        var auditOutRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", adminToken, new { ids = new[] { outId }, to = 2 }));
        auditOutRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditOutRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.WarehouseId == fx.WhAId && b.MaterialId == fx.MaterialId)
                    .FirstAsync();
                bal.OnHand.Should().Be(38m);
            }
        }

        // 3. 反审即回冲 -> 库存恢复 50
        var unauditOutRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", adminToken, new { ids = new[] { outId }, to = 1 }));
        unauditOutRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditOutRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.WarehouseId == fx.WhAId && b.MaterialId == fx.MaterialId)
                    .FirstAsync();
                bal.OnHand.Should().Be(50m);
            }
        }

        // 4. 双步例外 inv_transfer：审核扣减调出仓 WhA，confirm_in 增加调入仓 WhB
        var createTransferRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer", adminToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
            receiver_id = fx.AdminUserId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.LocBId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m
                }
            }
        }));
        var transferRaw = await createTransferRes.Content.ReadAsStringAsync();
        createTransferRes.StatusCode.Should().Be(HttpStatusCode.OK, transferRaw);
        var transferId = ReadLong(JsonSerializer.Deserialize<JsonElement>(transferRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        var cTrRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer/status", adminToken, new { ids = new[] { transferId }, to = 1 }));
        cTrRes.StatusCode.Should().Be(HttpStatusCode.OK, await cTrRes.Content.ReadAsStringAsync());

        var aTrRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer/status", adminToken, new { ids = new[] { transferId }, to = 2 }));
        aTrRes.StatusCode.Should().Be(HttpStatusCode.OK, await aTrRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balA = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.WarehouseId == fx.WhAId && b.MaterialId == fx.MaterialId).FirstAsync();
                var balB = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.WarehouseId == fx.WhBId && b.MaterialId == fx.MaterialId).FirstAsync();
                balA.OnHand.Should().Be(40m);
                (balB?.OnHand ?? 0m).Should().Be(0m);
            }
        }

        var confirmInRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/inv_transfer/{transferId}/actions/execute", adminToken, new { }));
        confirmInRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmInRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balB = await db.Queryable<InvBalance>().Where(b => b.TenantId == fx.TenantId && b.WarehouseId == fx.WhBId && b.MaterialId == fx.MaterialId).FirstAsync();
                balB.OnHand.Should().Be(10m);
            }
        }
    }

    [Fact]
    public async Task ForbidSelfAudit_BlocksCreatorAuditAcrossWmsAndAutoLowCode_AndAllowsSecondUser()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedMasterFixtureAsync(app);
        await SeedStockBalanceAsync(app, fx, fx.WhAId, fx.LocAId, 60m);

        var opAAccount = $"op_a_{Guid.NewGuid():N}"[..12];
        var opBAccount = $"op_b_{Guid.NewGuid():N}"[..12];
        await CreateOperatorUserAsync(client, adminToken, fx, opAAccount, fx.WhAId);
        await CreateOperatorUserAsync(client, adminToken, fx, opBAccount, fx.WhAId);
        var opAToken = await LoginAsync(client, opAAccount, "User@12345");
        var opBToken = await LoginAsync(client, opBAccount, "User@12345");

        // 1. 开启 doc.forbid_self_audit = true
        var enableParamRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            $"/api/v1/params/{DocumentParamKeys.ForbidSelfAudit}/values",
            adminToken,
            new { scopeType = ParamScopeTypes.Global, scopeId = 0L, value = "true" }));
        enableParamRes.StatusCode.Should().Be(HttpStatusCode.OK, await enableParamRes.Content.ReadAsStringAsync());

        // 2. 发布一张低代码自建单据，验证低代码流转同样受禁止自审限制
        var autoPageCode = $"s5_auto_{Guid.NewGuid():N}"[..14];
        var autoPageConfig = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = autoPageCode,
                Name = "五期自审测试单",
                Category = "business",
                Storage = "auto",
                Layout = "single",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "title", Label = "标题", DataType = "string", Length = 64, Control = "input", Required = true }
                ]
            },
            Actions = new PageActionCollection
            {
                new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                new() { Code = "confirm", Label = "确认", Sort = 2, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true },
                new() { Code = "audit", Label = "审核", Sort = 3, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true }
            },
            Menu = new PageMenuConfig { ParentId = "0", Sort = 99, Client = "All" }
        };
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = autoPageConfig }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var autoPageId = JsonSerializer.Deserialize<JsonElement>(await createPageRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id").GetString()!;
        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{autoPageId}/publish", adminToken, new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());

        // 给操作员角色授权刚发布页面的按钮/菜单权限并清缓存
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            {
                var newMenus = await db.Queryable<SysMenu>()
                    .Where(m => m.PermissionCode != null && m.PermissionCode.StartsWith($"lc:{autoPageCode}:") && !m.IsDeleted)
                    .Select(m => m.Id)
                    .ToListAsync();
                var roleMenus = newMenus.Select(mid => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = fx.OperatorRoleId,
                    MenuId = mid,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(roleMenus).ExecuteCommandAsync();
            }

            PermissionCacheKeys.BumpTenantVersion(cache, fx.TenantId);
        }

        // 3. opA 创建并确认 oth_out -> opA 自审被 422 拦截 -> opB 审核成功
        var outRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", opAToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m
                }
            }
        }));
        var outRaw = await outRes.Content.ReadAsStringAsync();
        outRes.StatusCode.Should().Be(HttpStatusCode.OK, outRaw);
        var outId = ReadLong(JsonSerializer.Deserialize<JsonElement>(outRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", opAToken, new { ids = new[] { outId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var selfAuditWmsRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", opAToken, new { ids = new[] { outId }, to = 2 }));
        selfAuditWmsRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        JsonSerializer.Deserialize<JsonElement>(await selfAuditWmsRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("message").GetString().Should().Contain("禁止自审");

        var secondAuditWmsRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", opBToken, new { ids = new[] { outId }, to = 2 }));
        secondAuditWmsRes.StatusCode.Should().Be(HttpStatusCode.OK, await secondAuditWmsRes.Content.ReadAsStringAsync());

        // 4. opA 创建并确认低代码自建单 -> opA 自审被 422 拦截 -> opB 审核成功
        var createAutoDocRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{autoPageCode}", opAToken, new { title = "测试记录" }));
        var autoDocRaw = await createAutoDocRes.Content.ReadAsStringAsync();
        createAutoDocRes.StatusCode.Should().Be(HttpStatusCode.OK, autoDocRaw);
        var autoDocId = ReadLong(JsonSerializer.Deserialize<JsonElement>(autoDocRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{autoPageCode}/status", opAToken, new { ids = new[] { autoDocId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var selfAuditLcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{autoPageCode}/status", opAToken, new { ids = new[] { autoDocId }, to = 2 }));
        selfAuditLcRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        JsonSerializer.Deserialize<JsonElement>(await selfAuditLcRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("message").GetString().Should().Contain("禁止自审");

        var secondAuditLcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{autoPageCode}/status", opBToken, new { ids = new[] { autoDocId }, to = 2 }));
        secondAuditLcRes.StatusCode.Should().Be(HttpStatusCode.OK, await secondAuditLcRes.Content.ReadAsStringAsync());

        // 5. 关闭禁止自审参数后，opA 可再次自审
        var disableParamRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            $"/api/v1/params/{DocumentParamKeys.ForbidSelfAudit}/values",
            adminToken,
            new { scopeType = ParamScopeTypes.Global, scopeId = 0L, value = "false" }));
        disableParamRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var out2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", opAToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    qty = 3m
                }
            }
        }));
        var out2Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await out2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", opAToken, new { ids = new[] { out2Id }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var selfAuditAllowedRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", opAToken, new { ids = new[] { out2Id }, to = 2 }));
        selfAuditAllowedRes.StatusCode.Should().Be(HttpStatusCode.OK, await selfAuditAllowedRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ForbidSelfAudit_ShouldExemptAutoAuditOnCreate_WhileBlockingManualSelfAudit()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedMasterFixtureAsync(app);
        await SeedStockBalanceAsync(app, fx, fx.WhAId, fx.LocAId, 60m);

        var opAAccount = $"op_aa_{Guid.NewGuid():N}"[..12];
        var opBAccount = $"op_bb_{Guid.NewGuid():N}"[..12];
        await CreateOperatorUserAsync(client, adminToken, fx, opAAccount, fx.WhAId);
        await CreateOperatorUserAsync(client, adminToken, fx, opBAccount, fx.WhAId);
        var opAToken = await LoginAsync(client, opAAccount, "User@12345");
        var opBToken = await LoginAsync(client, opBAccount, "User@12345");

        // 1. 开启 doc.forbid_self_audit = true
        var enableParamRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            $"/api/v1/params/{DocumentParamKeys.ForbidSelfAudit}/values",
            adminToken,
            new { scopeType = ParamScopeTypes.Global, scopeId = 0L, value = "true" }));
        enableParamRes.StatusCode.Should().Be(HttpStatusCode.OK, await enableParamRes.Content.ReadAsStringAsync());

        // 2. 系统单据（oth_in）携带 auto_audit = true 保存即审核应豁免禁自审 -> 200 且直接变为已审核(2)
        var autoInRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in", opAToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            auto_audit = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    qty = 4m
                }
            }
        }));
        var autoInRaw = await autoInRes.Content.ReadAsStringAsync();
        autoInRes.StatusCode.Should().Be(HttpStatusCode.OK, autoInRaw);
        JsonSerializer.Deserialize<JsonElement>(autoInRaw, JsonOptions)
            .GetProperty("data").GetProperty("docStatus").GetInt32().Should().Be(2);

        // 3. 自定义低代码单据配置 autoAudit = true 时，新建保存即审核应豁免禁自审 -> 200 且 doc_status = 2
        var autoPageCode = $"s5_aa_{Guid.NewGuid():N}"[..14];
        var autoPageConfig = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = autoPageCode,
                Name = "五期保存即审核豁免测试单",
                Category = "business",
                Storage = "auto",
                Layout = "single",
                Audit = "confirmAudit",
                AutoAudit = JsonSerializer.SerializeToElement(true, JsonOptions),
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "title", Label = "标题", DataType = "string", Length = 64, Control = "input", Required = true }
                ]
            },
            Actions = new PageActionCollection
            {
                new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                new() { Code = "confirm", Label = "确认", Sort = 2, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true },
                new() { Code = "audit", Label = "审核", Sort = 3, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true }
            },
            Menu = new PageMenuConfig { ParentId = "0", Sort = 99, Client = "All" }
        };
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = autoPageConfig }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var autoPageId = JsonSerializer.Deserialize<JsonElement>(await createPageRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id").GetString()!;
        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{autoPageId}/publish", adminToken, new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            {
                var newMenus = await db.Queryable<SysMenu>()
                    .Where(m => m.PermissionCode != null && m.PermissionCode.StartsWith($"lc:{autoPageCode}:") && !m.IsDeleted)
                    .Select(m => m.Id)
                    .ToListAsync();
                var roleMenus = newMenus.Select(mid => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = fx.OperatorRoleId,
                    MenuId = mid,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                await db.Insertable(roleMenus).ExecuteCommandAsync();
            }
            PermissionCacheKeys.BumpTenantVersion(cache, fx.TenantId);
        }

        var autoLcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{autoPageCode}", opAToken, new { title = "保存即审核记录" }));
        var autoLcRaw = await autoLcRes.Content.ReadAsStringAsync();
        autoLcRes.StatusCode.Should().Be(HttpStatusCode.OK, autoLcRaw);
        JsonSerializer.Deserialize<JsonElement>(autoLcRaw, JsonOptions)
            .GetProperty("data").GetProperty("docStatus").GetInt32().Should().Be(2);

        // 4. 未勾选保存即审核时，手工确认后自审仍被 422 拦截，他人（opB）审核仍 200 通过
        var manualInRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in", opAToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            auto_audit = false,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    qty = 3m
                }
            }
        }));
        var manualInRaw = await manualInRes.Content.ReadAsStringAsync();
        manualInRes.StatusCode.Should().Be(HttpStatusCode.OK, manualInRaw);
        var manualInId = ReadLong(JsonSerializer.Deserialize<JsonElement>(manualInRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in/status", opAToken, new { ids = new[] { manualInId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var selfAuditManualRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in/status", opAToken, new { ids = new[] { manualInId }, to = 2 }));
        selfAuditManualRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await selfAuditManualRes.Content.ReadAsStringAsync());

        var otherAuditManualRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in/status", opBToken, new { ids = new[] { manualInId }, to = 2 }));
        otherAuditManualRes.StatusCode.Should().Be(HttpStatusCode.OK, await otherAuditManualRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UserWarehouseScope_IsolatesDocsBalancesTodosAndAllowsScopeAllTransferTarget()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedMasterFixtureAsync(app);
        await SeedStockBalanceAsync(app, fx, fx.WhAId, fx.LocAId, 30m);
        await SeedStockBalanceAsync(app, fx, fx.WhBId, fx.LocBId, 20m);

        // 管理员在 WhA 与 WhB 各建一张待处理其他出库单
        var docARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", adminToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            lines = new[] { new { material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture), warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture), location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture), qty = 2m } }
        }));
        docARes.StatusCode.Should().Be(HttpStatusCode.OK);
        var docAId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await docARes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", adminToken, new { ids = new[] { docAId }, to = 1 }));

        var docBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", adminToken, new
        {
            warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
            lines = new[] { new { material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture), warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture), location_id = fx.LocBId.ToString(CultureInfo.InvariantCulture), qty = 2m } }
        }));
        docBRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var docBId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await docBRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/status", adminToken, new { ids = new[] { docBId }, to = 1 }));

        // 1. 未分配任何仓库的操作员：单据、库存余额、待办均为空且新建仓单返回 403
        var opAccount = $"op_wh_{Guid.NewGuid():N}"[..12];
        var opUserId = await CreateOperatorUserAsync(client, adminToken, fx, opAccount);
        var opToken = await LoginAsync(client, opAccount, "User@12345");

        var emptyPageJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/page", opToken, new { page = 1, pageSize = 50 }))).Content.ReadAsStringAsync(),
            JsonOptions);
        emptyPageJson.GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(0);

        var emptyBalJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/balances?page=1&pageSize=50", opToken))).Content.ReadAsStringAsync(),
            JsonOptions);
        emptyBalJson.GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(0);

        var emptyDashJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dashboard/overview", opToken))).Content.ReadAsStringAsync(),
            JsonOptions);
        var emptyAuditTodo = emptyDashJson.GetProperty("data").GetProperty("todos").EnumerateArray()
            .FirstOrDefault(t => t.GetProperty("key").GetString() == "pending_audit");
        (emptyAuditTodo.ValueKind == JsonValueKind.Undefined ? 0 : emptyAuditTodo.GetProperty("count").GetInt32()).Should().Be(0);

        var forbidCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", opToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            lines = new[] { new { material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture), warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture), location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture), qty = 1m } }
        }));
        forbidCreateRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 通过接口为 opUser 分配仓库 WhA（仅 WhA，不含 WhB）
        var assignWhRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/users/{opUserId}", adminToken, new
        {
            orgId = fx.OrgId,
            account = opAccount,
            name = opAccount,
            status = 1,
            roleIds = new[] { fx.OperatorRoleId },
            warehouseIds = new[] { fx.WhAId }
        }));
        assignWhRes.StatusCode.Should().Be(HttpStatusCode.OK, await assignWhRes.Content.ReadAsStringAsync());

        // 仅可见 WhA 单据与库存，写 WhB 被 403 拒绝
        var whAPageJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out/page", opToken, new { page = 1, pageSize = 50 }))).Content.ReadAsStringAsync(),
            JsonOptions);
        var visibleDocIds = whAPageJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => ReadLong(x.GetProperty("id")))
            .ToList();
        visibleDocIds.Should().Contain(docAId);
        visibleDocIds.Should().NotContain(docBId);

        var whABalJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/balances?page=1&pageSize=50", opToken))).Content.ReadAsStringAsync(),
            JsonOptions);
        var balWhIds = whABalJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => ReadLong(x.GetProperty("warehouseId")))
            .ToList();
        balWhIds.Should().Contain(fx.WhAId);
        balWhIds.Should().NotContain(fx.WhBId);

        var createWhBForbidden = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_out", opToken, new
        {
            warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
            lines = new[] { new { material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture), warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture), location_id = fx.LocBId.ToString(CultureInfo.InvariantCulture), qty = 1m } }
        }));
        createWhBForbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. /lc/options 默认按分仓过滤，携带 scope=all 后可返回 WhB 供调拨目标仓选择
        var scopedOptsJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", opToken, new
            {
                source = new { type = "page", pageCode = "md_warehouse", valueField = "id", labelField = "name" },
                pageSize = 50
            }))).Content.ReadAsStringAsync(),
            JsonOptions);
        var scopedValues = scopedOptsJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("value").GetString())
            .ToList();
        scopedValues.Should().Contain(fx.WhAId.ToString(CultureInfo.InvariantCulture));
        scopedValues.Should().NotContain(fx.WhBId.ToString(CultureInfo.InvariantCulture));

        var allOptsJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", opToken, new
            {
                source = new { type = "page", pageCode = "md_warehouse", valueField = "id", labelField = "name", @params = new { scope = "all" } },
                pageSize = 50
            }))).Content.ReadAsStringAsync(),
            JsonOptions);
        var allValues = allOptsJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("value").GetString())
            .ToList();
        allValues.Should().Contain(fx.WhAId.ToString(CultureInfo.InvariantCulture));
        allValues.Should().Contain(fx.WhBId.ToString(CultureInfo.InvariantCulture));

        // 4. opUser 发起 WhA -> WhB 调拨，管理员审核后，负责 WhB 的 opUserB 可执行调入确认（actions/execute）
        var opBAccount = $"op_b2_{Guid.NewGuid():N}"[..12];
        var opBUserId = await CreateOperatorUserAsync(client, adminToken, fx, opBAccount, fx.WhBId);
        var opBToken = await LoginAsync(client, opBAccount, "User@12345");

        var trRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer", opToken, new
        {
            warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
            receiver_id = opBUserId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhAId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocAId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.WhBId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.LocBId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m
                }
            }
        }));
        var trRaw = await trRes.Content.ReadAsStringAsync();
        trRes.StatusCode.Should().Be(HttpStatusCode.OK, trRaw);
        var trId = ReadLong(JsonSerializer.Deserialize<JsonElement>(trRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer/status", adminToken, new { ids = new[] { trId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_transfer/status", adminToken, new { ids = new[] { trId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var confirmInByB = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/inv_transfer/{trId}/actions/execute", opBToken, new { }));
        confirmInByB.StatusCode.Should().Be(HttpStatusCode.OK, await confirmInByB.Content.ReadAsStringAsync());

        // 5. 管理员不受分仓限制，可同时看到 WhA 与 WhB 库存
        var adminBalJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/inventory/balances?page=1&pageSize=50", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions);
        var adminWhIds = adminBalJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => ReadLong(x.GetProperty("warehouseId")))
            .ToList();
        adminWhIds.Should().Contain(fx.WhAId);
        adminWhIds.Should().Contain(fx.WhBId);
    }

    [Fact]
    public async Task TenantMesToggle_HidesMesMenusAndBlocksRuntimeUntilEnabled()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var superAdminToken = await LoginAsync(client, "superadmin", "Admin@123");

        // 1. 默认租户 EnableMes = false -> /auth/me 不返回 /mes 及 MES 菜单，访问 /lc/md_bom 返回 403
        var meBeforeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meBeforeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var meBeforeJson = JsonSerializer.Deserialize<JsonElement>(await meBeforeRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var beforePaths = CollectMenuPaths(meBeforeJson.GetProperty("menus"));
        beforePaths.Should().NotContain("/mes");
        beforePaths.Should().NotContain("/lc/md_bom");
        meBeforeJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).Should().NotContain("lc:md_bom:select");

        var bomForbiddenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom/page", adminToken, new { page = 1, pageSize = 10 }));
        bomForbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 超管开启默认租户 enableMes = true
        var tenantId = meBeforeJson.GetProperty("user").GetProperty("tenantId").GetString()!;
        var updateTenantRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{tenantId}", superAdminToken, new
        {
            name = "默认租户",
            code = "default",
            status = 1,
            enableMes = true
        }));
        updateTenantRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateTenantRes.Content.ReadAsStringAsync());

        // 3. 立即刷新 /auth/me 与访问 /lc/md_bom -> 可见 MES 菜单且允许访问
        var meAfterRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meAfterRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var meAfterJson = JsonSerializer.Deserialize<JsonElement>(await meAfterRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var afterPaths = CollectMenuPaths(meAfterJson.GetProperty("menus"));
        afterPaths.Should().Contain("/mes");
        afterPaths.Should().Contain("/lc/md_bom");
        afterPaths.Should().Contain("/lc/md_routing");
        afterPaths.Should().Contain("/lc/md_operation");
        meAfterJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()).Should().Contain("lc:md_bom:select");

        var bomAllowedRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom/page", adminToken, new { page = 1, pageSize = 10 }));
        bomAllowedRes.StatusCode.Should().Be(HttpStatusCode.OK, await bomAllowedRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LowCodeSystemPageGuardrails_LockSystemConfigAndPreserveActionMenusOnRepublish()
    {
        using var app = new Stage5AppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 查找种子系统内置页 sal_return（包含预置动作权限 lc:sal_return:action:audit_no_source）
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages?keyword=sal_return&page=1&pageSize=20", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var listData = JsonSerializer.Deserialize<JsonElement>(await listRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var pageItem = listData.GetProperty("items").EnumerateArray()
            .First(p => p.GetProperty("code").GetString() == "sal_return");
        var pageId = pageItem.GetProperty("id").GetString()!;
        var draftJsonText = pageItem.GetProperty("draftJson").GetString()!;
        var config = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;

        // 1. 删除系统内置页被拒绝（400）
        var deleteRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/pages/{pageId}", adminToken));
        deleteRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 篡改编码、存储方式或审核模式均被拒绝（400）
        var badCodeConfig = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;
        badCodeConfig.Basic.Code = "sal_return_hacked";
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = badCodeConfig })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badStorageConfig = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;
        badStorageConfig.Basic.Storage = "auto";
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = badStorageConfig })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badAuditConfig = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;
        badAuditConfig.Basic.Audit = "none";
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = badAuditConfig })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. 删除必填系统字段（doc_no）或删除系统明细表被拒绝（400）
        var missingFieldConfig = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;
        missingFieldConfig.Header.Fields.RemoveAll(f => f.Code == "doc_no");
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = missingFieldConfig })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var missingDetailConfig = JsonSerializer.Deserialize<PageConfig>(draftJsonText, JsonOptions)!;
        missingDetailConfig.Details.Clear();
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = missingDetailConfig })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. 合法新增 ext_* 扩展字段后保存并重发布，保留预置 :action: 按钮权限菜单
        config.Header.Fields.Add(new FieldConfig
        {
            Code = "ext_govern_note",
            Label = "治理扩展备注",
            DataType = "string",
            Length = 100,
            Control = "input"
        });
        var saveExtRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config }));
        saveExtRes.StatusCode.Should().Be(HttpStatusCode.OK, await saveExtRes.Content.ReadAsStringAsync());

        var pubExtRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        pubExtRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubExtRes.Content.ReadAsStringAsync());

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var actionMenu = await db.Queryable<SysMenu>()
                .Where(m => m.PermissionCode == "lc:sal_return:action:audit_no_source" && !m.IsDeleted)
                .FirstAsync();
            actionMenu.Should().NotBeNull("republishing a system page must preserve seeded :action: permission menus");
        }
    }

    private static HashSet<string> CollectMenuPaths(JsonElement menusElement)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(JsonElement array)
        {
            if (array.ValueKind != JsonValueKind.Array) return;
            foreach (var item in array.EnumerateArray())
            {
                if (item.TryGetProperty("path", out var pathProp) && pathProp.ValueKind == JsonValueKind.String)
                {
                    var p = pathProp.GetString();
                    if (!string.IsNullOrWhiteSpace(p))
                    {
                        paths.Add(p);
                    }
                }
                if (item.TryGetProperty("children", out var childrenProp))
                {
                    Walk(childrenProp);
                }
            }
        }

        Walk(menusElement);
        return paths;
    }
}
