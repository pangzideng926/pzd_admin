using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Persistence;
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
/// S3 B3-03（工作中心/产线主数据与简化班次日历）与 B3-06（MES 租户开关全链路裁剪）集成测试。
/// </summary>
public sealed class MesWorkCenterAndToggleTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class FakeMesWorkOrderDocProvider : IDocTypeDefinitionProvider
    {
        public IEnumerable<DocTypeDefinition> GetDefinitions()
        {
            yield return new DocTypeDefinition(
                Code: "mes_work_order",
                Name: "生产工单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables("mes_work_order", "mes_work_order_line"),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots: [new QtySlotSpec("qty", "qty", "计划数量", IsTotalTarget: true)],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Audit] = new(PostingMode: DocPostingMode.None)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty)
                ],
                Extensions: [],
                NumberRule: "mes_work_order_no");
        }
    }

    private sealed class MesTestAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public MesTestAppFactory(bool registerFakeMesDocType = false)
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
                if (registerFakeMesDocType)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.AddSingleton<IDocTypeDefinitionProvider, FakeMesWorkOrderDocProvider>();
                    });
                }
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
                        paths.Add(p);
                }
                if (item.TryGetProperty("children", out var childrenProp))
                    Walk(childrenProp);
            }
        }
        Walk(menusElement);
        return paths;
    }

    private static async Task EnableMesForDefaultTenantAsync(HttpClient client, string superToken, bool enable)
    {
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", superToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var tenantId = JsonSerializer.Deserialize<JsonElement>(await meRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("user").GetProperty("tenantId").GetString()!;

        var putRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{tenantId}", superToken, new
        {
            name = "默认租户",
            code = "default",
            status = 1,
            enableMes = enable
        }));
        putRes.StatusCode.Should().Be(HttpStatusCode.OK, await putRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LegacyDbUpgrade_And_MesSchemaMigration_ShouldBeIdempotent()
    {
        var cs = $"Data Source=mes-legacy-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();

        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        // 构造缺少 enable_mes 与 mes_* 表的旧库
        db.Ado.ExecuteCommand("""
            CREATE TABLE "sys_tenant" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "name" TEXT NOT NULL,
                "code" TEXT NOT NULL,
                "status" INTEGER NOT NULL,
                "expire_at" TEXT NULL,
                "admin_user_id" INTEGER NULL,
                "remark" TEXT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );
            INSERT INTO "sys_tenant" ("id", "name", "code", "status", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (1001, '默认租户', 'default', 1, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);
            """);

        // 连续两次初始化 + 两次种子化验证幂等
        DatabaseInitializer.Initialize(db);
        DatabaseInitializer.Initialize(db);
        await DatabaseSeeder.SeedAsync(db);
        await DatabaseSeeder.SeedAsync(db);

        db.DbMaintenance.IsAnyTable("mes_work_center", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("mes_work_center_operation", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("mes_shift_calendar", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("sys_tenant", "enable_mes", false).Should().BeTrue();
        db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 1001").Should().Be(0);

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) indexNames.Add(reader.GetString(0));
            }
        }
        indexNames.Should().Contain("uq_mes_work_center_tenant_code");
        indexNames.Should().Contain("uq_mes_wc_op_pair");
        indexNames.Should().Contain("ix_mes_shift_calendar_wc_code");

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var wcMenus = await db.Queryable<SysMenu>()
                .Where(m => m.PermissionCode == MesPermissions.WorkCenterSelect && !m.IsDeleted)
                .CountAsync();
            wcMenus.Should().Be(1);

            var shiftMenus = await db.Queryable<SysMenu>()
                .Where(m => m.PermissionCode == MesPermissions.ShiftSelect && !m.IsDeleted)
                .CountAsync();
            shiftMenus.Should().Be(1);
        }
    }

    [Fact]
    public async Task MesFeatureGuard_StaticPredicates_ShouldRecognizeAllMesPrefixes()
    {
        MesFeatureGuard.IsMesPageCode("md_operation").Should().BeTrue();
        MesFeatureGuard.IsMesPageCode("md_routing").Should().BeTrue();
        MesFeatureGuard.IsMesPageCode("md_bom").Should().BeTrue();
        MesFeatureGuard.IsMesPageCode("mes_work_order").Should().BeTrue();
        MesFeatureGuard.IsMesPageCode("mes_report").Should().BeTrue();
        MesFeatureGuard.IsMesPageCode("pur_receipt").Should().BeFalse();

        MesFeatureGuard.IsMesDocType("mes_work_order").Should().BeTrue();
        MesFeatureGuard.IsMesDocType("mes_pick").Should().BeTrue();
        MesFeatureGuard.IsMesDocType("mes_completion").Should().BeTrue();
        MesFeatureGuard.IsMesDocType("pur_receipt").Should().BeFalse();

        MesFeatureGuard.IsMesPermission("mes:work_center:select").Should().BeTrue();
        MesFeatureGuard.IsMesPermission("mes:shift:create").Should().BeTrue();
        MesFeatureGuard.IsMesPermission("lc:md_bom:select").Should().BeTrue();
        MesFeatureGuard.IsMesPermission("lc:mes_work_order:audit").Should().BeTrue();
        MesFeatureGuard.IsMesPermission("lc:pur_receipt:select").Should().BeFalse();

        await Task.CompletedTask;
    }

    [Fact]
    public async Task MesToggle_WhenDisabled_HidesMenusStripsPermissionsFiltersDocTypesAndBlocksApis_AndRestoresWhenEnabled()
    {
        using var app = new MesTestAppFactory(registerFakeMesDocType: true);
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var superToken = await LoginAsync(client, "superadmin", "Admin@123");
        var pdaToken = await LoginAsync(client, "admin", "Admin@123", "app");

        // 创建普通操作员并授予全部菜单 + 未来低代码 MES 单据权限 lc:mes_work_order:select
        string opAccount = $"mes_op_{Guid.NewGuid():N}"[..14];
        string opToken;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                var org = await db.Queryable<SysOrg>().Where(o => o.TenantId == tenant.Id && !o.IsDeleted).FirstAsync();
                var mesDir = await db.Queryable<SysMenu>().Where(m => m.Path == "/mes" && !m.IsDeleted).FirstAsync();

                var futureMesMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = mesDir.Id,
                    Type = MenuType.Menu,
                    Title = "生产工单",
                    Path = "/lc/mes_work_order",
                    Component = "lowcode/runtime",
                    PermissionCode = "lc:mes_work_order:select",
                    Sort = 99,
                    Visible = true,
                    Client = MenuClient.All,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(futureMesMenu).ExecuteCommandAsync();
                await db.Insertable(new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    MenuId = futureMesMenu.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    Code = $"mes_op_{Guid.NewGuid():N}"[..14],
                    Name = "MES操作员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                var allMenuIds = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).Select(m => m.Id).ToListAsync();
                await db.Insertable(allMenuIds.Select(mid => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    RoleId = role.Id,
                    MenuId = mid,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()).ExecuteCommandAsync();

                var opUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = org.Id,
                    Account = opAccount,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("User@12345"),
                    Name = "MES操作员",
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(opUser).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    UserId = opUser.Id,
                    RoleId = role.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }
        opToken = await LoginAsync(client, opAccount, "User@12345");

        // 1. enable_mes = false（默认关闭）：
        var meOffJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        meOffJson.GetProperty("enableMes").GetBoolean().Should().BeFalse();
        var offPaths = CollectMenuPaths(meOffJson.GetProperty("menus"));
        offPaths.Should().NotContain("/mes");
        offPaths.Should().NotContain("/mes/work-centers");
        offPaths.Should().NotContain("/mes/shifts");
        offPaths.Should().NotContain("/lc/md_bom");
        offPaths.Should().NotContain("/lc/mes_work_order");

        var offPerms = meOffJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        offPerms.Should().NotContain("mes:work_center:select");
        offPerms.Should().NotContain("mes:shift:select");
        offPerms.Should().NotContain("lc:md_bom:select");
        offPerms.Should().NotContain("lc:mes_work_order:select");

        // 普通操作员同样被剥离所有 MES 权限与菜单
        var opMeOffJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", opToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        opMeOffJson.GetProperty("enableMes").GetBoolean().Should().BeFalse();
        opMeOffJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!)
            .Should().NotContain(["mes:work_center:select", "mes:shift:select", "lc:md_operation:select", "lc:mes_work_order:select"]);

        // PDA bootstrap 返回 enableMes = false
        var pdaBootOff = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", pdaToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        pdaBootOff.GetProperty("enableMes").GetBoolean().Should().BeFalse();

        // MES 接口全部返回 403
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-centers", adminToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-centers", adminToken, new { code = "WC-1", name = "产线1" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/shifts", adminToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // /api/v1/documents/types 过滤 mes_work_order，保留 WMS 单据；scan 与 actions 返回 403
        var docTypesOffJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/types", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        var docCodesOff = docTypesOffJson.EnumerateArray().Select(d => d.GetProperty("code").GetString()!).ToList();
        docCodesOff.Should().NotContain("mes_work_order");
        docCodesOff.Should().Contain("pur_receipt");

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/documents/mes_work_order/scan", adminToken, new { scanValue = "TEST" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/documents/mes_work_order/1/actions/audit", adminToken, new { })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 开启 enable_mes = true 后全部恢复
        await EnableMesForDefaultTenantAsync(client, superToken, true);

        var meOnJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        meOnJson.GetProperty("enableMes").GetBoolean().Should().BeTrue();
        var onPaths = CollectMenuPaths(meOnJson.GetProperty("menus"));
        onPaths.Should().Contain("/mes");
        onPaths.Should().Contain("/mes/work-centers");
        onPaths.Should().Contain("/mes/shifts");
        onPaths.Should().Contain("/lc/md_bom");
        onPaths.Should().Contain("/lc/mes_work_order");

        var onPerms = meOnJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        onPerms.Should().Contain(["mes:work_center:select", "mes:shift:select", "lc:md_bom:select", "lc:mes_work_order:select"]);

        var opMeOnJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", opToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        opMeOnJson.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!)
            .Should().Contain(["mes:work_center:select", "mes:shift:select", "lc:md_operation:select", "lc:mes_work_order:select"]);

        var pdaBootOn = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", pdaToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        pdaBootOn.GetProperty("enableMes").GetBoolean().Should().BeTrue();

        var docTypesOnJson = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/types", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        docTypesOnJson.EnumerateArray().Select(d => d.GetProperty("code").GetString()!).ToList()
            .Should().Contain("mes_work_order");

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-centers", adminToken))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/shifts", adminToken))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. 再次关闭 enable_mes = false -> 立即重新拦截
        await EnableMesForDefaultTenantAsync(client, superToken, false);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-centers", adminToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var meReDisabled = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        meReDisabled.GetProperty("enableMes").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task WorkCenter_Crud_BindOperations_And_ReservedEquipmentId_ShouldWork()
    {
        using var app = new MesTestAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var superToken = await LoginAsync(client, "superadmin", "Admin@123");
        await EnableMesForDefaultTenantAsync(client, superToken, true);

        long whId, locId, op1Id, op2Id;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                var org = await db.Queryable<SysOrg>().Where(o => o.TenantId == tenant.Id && !o.IsDeleted).FirstAsync();

                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = org.Id,
                    Code = $"WH-LINE-{Guid.NewGuid():N}"[..14],
                    Name = "一号装配线边仓",
                    Type = WarehouseTypes.Lineside,
                    LocationRequired = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(wh).ExecuteCommandAsync();
                whId = wh.Id;

                var loc = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = org.Id,
                    WarehouseId = wh.Id,
                    Code = "LS-01",
                    Name = "线边缓存位01",
                    IsDefault = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(loc).ExecuteCommandAsync();
                locId = loc.Id;

                var op1 = new MdOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = org.Id,
                    Code = $"OP-A-{Guid.NewGuid():N}"[..12],
                    Name = "激光下料",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var op2 = new MdOperation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    OrgId = org.Id,
                    Code = $"OP-B-{Guid.NewGuid():N}"[..12],
                    Name = "精密焊接",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new List<MdOperation> { op1, op2 }).ExecuteCommandAsync();
                op1Id = op1.Id;
                op2Id = op2.Id;
            }
        }

        // 1. 创建工作中心（含预留 equipmentId 与初始工序绑定）
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-centers", adminToken, new
        {
            code = "LINE-01",
            name = "一号自动化产线",
            centerType = "line",
            warehouseId = whId,
            locationId = locId,
            dailyCapacityHours = 16m,
            hourlyRate = 125.5m,
            equipmentId = 99001L,
            status = 1,
            remark = "主装配线",
            operations = new[]
            {
                new { operationId = op1Id, isPrimary = true, priority = 1, remark = "首道主工序" }
            }
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var created = JsonSerializer.Deserialize<JsonElement>(createRaw, JsonOptions).GetProperty("data");
        var wcId = ReadLong(created.GetProperty("id"));
        created.GetProperty("code").GetString().Should().Be("LINE-01");
        created.GetProperty("centerType").GetString().Should().Be("line");
        ReadLong(created.GetProperty("equipmentId")).Should().Be(99001L);
        created.GetProperty("warehouseName").GetString().Should().Be("一号装配线边仓");
        created.GetProperty("operations").GetArrayLength().Should().Be(1);

        // 2. 重复编码或非法类型被拒绝
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-centers", adminToken, new
        {
            code = "LINE-01",
            name = "重复线",
            centerType = "line"
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-centers", adminToken, new
        {
            code = "LINE-BAD",
            name = "非法类型",
            centerType = "invalid_type"
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. 查询分页、选项与详情
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-centers?keyword=LINE-01", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await listRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(1);

        var optsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-centers/options", adminToken));
        optsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await optsRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").EnumerateArray().Select(x => x.GetProperty("code").GetString()).Should().Contain("LINE-01");

        // 4. 更新工作中心与预留设备字段
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/mes/work-centers/{wcId}", adminToken, new
        {
            code = "LINE-01",
            name = "一号自动化单元",
            centerType = "cell",
            warehouseId = whId,
            locationId = locId,
            dailyCapacityHours = 12m,
            hourlyRate = 150m,
            equipmentId = 99002L,
            status = 1,
            remark = "已升级单元"
        }));
        var updateRaw = await updateRes.Content.ReadAsStringAsync();
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, updateRaw);
        var updated = JsonSerializer.Deserialize<JsonElement>(updateRaw, JsonOptions).GetProperty("data");
        updated.GetProperty("centerType").GetString().Should().Be("cell");
        ReadLong(updated.GetProperty("equipmentId")).Should().Be(99002L);
        updated.GetProperty("dailyCapacityHours").GetDecimal().Should().Be(12m);

        // 5. 工序绑定 / 批量覆盖 / 解绑
        var bindRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-centers/{wcId}/operations", adminToken, new
        {
            operationId = op2Id,
            isPrimary = true,
            priority = 2,
            remark = "切换为主工序"
        }));
        bindRes.StatusCode.Should().Be(HttpStatusCode.OK, await bindRes.Content.ReadAsStringAsync());
        var boundOps = JsonSerializer.Deserialize<JsonElement>(await bindRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        boundOps.GetArrayLength().Should().Be(2);
        boundOps.EnumerateArray().First(o => ReadLong(o.GetProperty("operationId")) == op2Id)
            .GetProperty("isPrimary").GetBoolean().Should().BeTrue();
        boundOps.EnumerateArray().First(o => ReadLong(o.GetProperty("operationId")) == op1Id)
            .GetProperty("isPrimary").GetBoolean().Should().BeFalse();

        var unbindRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/mes/work-centers/{wcId}/operations/{op1Id}", adminToken));
        unbindRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterUnbind = JsonSerializer.Deserialize<JsonElement>(await unbindRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        afterUnbind.GetArrayLength().Should().Be(1);
        ReadLong(afterUnbind[0].GetProperty("operationId")).Should().Be(op2Id);

        // 6. 删除工作中心
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/mes/work-centers/{wcId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-centers/{wcId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ShiftCalendar_Crud_GlobalAndWorkCenterSpecific_ShouldWork()
    {
        using var app = new MesTestAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var superToken = await LoginAsync(client, "superadmin", "Admin@123");
        await EnableMesForDefaultTenantAsync(client, superToken, true);

        // 创建工作中心
        var wcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-centers", adminToken, new
        {
            code = "WC-SHIFT",
            name = "班次测试工作中心",
            centerType = "station"
        }));
        wcRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var wcId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await wcRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id"));

        // 1. 创建全厂通用早班（workCenterId = null）
        var globalShiftRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/shifts", adminToken, new
        {
            shiftCode = "DAY",
            shiftName = "白班",
            startTime = "08:00",
            endTime = "17:00",
            workMinutes = 480,
            workDays = "1,2,3,4,5",
            status = 1,
            remark = "标准白班"
        }));
        var globalRaw = await globalShiftRes.Content.ReadAsStringAsync();
        globalShiftRes.StatusCode.Should().Be(HttpStatusCode.OK, globalRaw);
        var globalShift = JsonSerializer.Deserialize<JsonElement>(globalRaw, JsonOptions).GetProperty("data");
        var globalShiftId = ReadLong(globalShift.GetProperty("id"));
        globalShift.GetProperty("workCenterId").ValueKind.Should().Be(JsonValueKind.Null);
        globalShift.GetProperty("workMinutes").GetInt32().Should().Be(480);

        // 同范围重复编码拒绝
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/shifts", adminToken, new
        {
            shiftCode = "DAY",
            shiftName = "重复白班",
            startTime = "08:00",
            endTime = "17:00"
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 创建指定工作中心跨夜晚班（自动推算 WorkMinutes = 480）
        var wcShiftRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/shifts", adminToken, new
        {
            workCenterId = wcId,
            shiftCode = "NIGHT",
            shiftName = "晚班",
            startTime = "22:00",
            endTime = "06:00",
            workDays = "1,2,3,4,5,6",
            status = 1
        }));
        var wcShiftRaw = await wcShiftRes.Content.ReadAsStringAsync();
        wcShiftRes.StatusCode.Should().Be(HttpStatusCode.OK, wcShiftRaw);
        var wcShift = JsonSerializer.Deserialize<JsonElement>(wcShiftRaw, JsonOptions).GetProperty("data");
        var wcShiftId = ReadLong(wcShift.GetProperty("id"));
        ReadLong(wcShift.GetProperty("workCenterId")).Should().Be(wcId);
        wcShift.GetProperty("workCenterCode").GetString().Should().Be("WC-SHIFT");
        wcShift.GetProperty("workMinutes").GetInt32().Should().Be(480);

        // 3. 过滤查询
        var globalOnlyRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/shifts?globalOnly=true", adminToken));
        globalOnlyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var globalItems = JsonSerializer.Deserialize<JsonElement>(await globalOnlyRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        globalItems.GetArrayLength().Should().Be(1);
        globalItems[0].GetProperty("shiftCode").GetString().Should().Be("DAY");

        var wcOnlyRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/shifts?workCenterId={wcId}", adminToken));
        wcOnlyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var wcItems = JsonSerializer.Deserialize<JsonElement>(await wcOnlyRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items");
        wcItems.GetArrayLength().Should().Be(1);
        wcItems[0].GetProperty("shiftCode").GetString().Should().Be("NIGHT");

        // 4. 更新与删除
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/mes/shifts/{globalShiftId}", adminToken, new
        {
            shiftCode = "DAY",
            shiftName = "标准早班",
            startTime = "08:30",
            endTime = "17:30",
            workMinutes = 480,
            workDays = "1,2,3,4,5",
            status = 1
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        JsonSerializer.Deserialize<JsonElement>(await updRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("shiftName").GetString().Should().Be("标准早班");

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/mes/shifts/{wcShiftId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/mes/shifts/{globalShiftId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/shifts/{globalShiftId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
