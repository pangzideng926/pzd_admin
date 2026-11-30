using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class ParamAndTaskTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class TestParamDefinitionProvider : IParamDefinitionProvider
    {
        public IEnumerable<ParamDefinition> GetDefinitions()
        {
            yield return new ParamDefinition(
                Key: "test.inventory.over_receipt_percent",
                Name: "测试超收比例(%)",
                Module: "库存管理",
                ValueType: "int",
                DefaultValue: "0",
                Scopes: ["material", "partner", "category", "warehouse", "global"],
                Description: "用于测试多维度回退与分类树向上查找");

            yield return new ParamDefinition(
                Key: "test.qc.fifo_level",
                Name: "测试先进先出级别",
                Module: "库存管理",
                ValueType: "enum",
                DefaultValue: "warn",
                Scopes: ["warehouse", "global"],
                EnumOptions:
                [
                    new ParamEnumOption("none", "不管控"),
                    new ParamEnumOption("warn", "提醒"),
                    new ParamEnumOption("block", "强管控")
                ],
                Description: "枚举参数测试");
        }
    }

    private sealed class SpyTaskNotificationPublisher : ITaskNotificationPublisher
    {
        public List<TaskTimeoutReminderNotification> Reminders { get; } = [];
        public List<TaskEscalatedNotification> Escalations { get; } = [];

        public Task PublishTimeoutReminderAsync(TaskTimeoutReminderNotification notification, CancellationToken ct = default)
        {
            Reminders.Add(notification);
            return Task.CompletedTask;
        }

        public Task PublishEscalatedAsync(TaskEscalatedNotification notification, CancellationToken ct = default)
        {
            Escalations.Add(notification);
            return Task.CompletedTask;
        }
    }

    private sealed class ParamAndTaskAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }
        public SpyTaskNotificationPublisher NotificationSpy { get; } = new();

        public ParamAndTaskAppFactory()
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
                    services.AddParamAndTaskServices();
                    services.AddSingleton<IParamDefinitionProvider, TestParamDefinitionProvider>();
                    services.Replace(ServiceDescriptor.Scoped<ITaskNotificationPublisher>(_ => NotificationSpy));
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task InitializeParamAndTaskSchemaAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(
                typeof(SysParamDef),
                typeof(SysParamValue),
                typeof(SysTask),
                typeof(SysTaskGroup),
                typeof(SysTaskGroupMember),
                typeof(SysTaskEscalation),
                typeof(SysTaskLog));

            var sync = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await sync.SyncAsync();
        }

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue("background log queue should drain within timeout");
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static async Task<string> LoginAndGetTokenAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = "web"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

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

    private static async Task<(long TenantId, long RootOrgId)> GetDefaultTenantAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
            var org = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenant.Id && !o.IsDeleted);
            return (tenant.Id, org.Id);
        }
    }

    private static async Task<(long UserId, long RoleId)> CreateUserWithPermissionsAsync(
        IServiceProvider services,
        long tenantId,
        long orgId,
        string account,
        string name,
        params string[] permissionCodes)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var menuIds = new List<long>();
            foreach (var code in permissionCodes)
            {
                var menu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == code && !m.IsDeleted);
                if (menu is null)
                {
                    menu = new SysMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        ParentId = 0,
                        Type = MenuType.Button,
                        Title = code,
                        PermissionCode = code,
                        Sort = 1,
                        Visible = false,
                        Client = MenuClient.Web,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    await db.Insertable(menu).ExecuteCommandAsync();
                }

                var hasTenantMenu = await db.Queryable<SysTenantMenu>()
                    .AnyAsync(tm => tm.TenantId == tenantId && tm.MenuId == menu.Id && !tm.IsDeleted);
                if (!hasTenantMenu)
                {
                    await db.Insertable(new SysTenantMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        MenuId = menu.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync();
                }

                menuIds.Add(menu.Id);
            }

            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Name = $"Role_{account}",
                Code = $"role_{account}",
                Sort = 1,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(role).ExecuteCommandAsync();

            foreach (var menuId in menuIds)
            {
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    RoleId = role.Id,
                    MenuId = menuId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }

            var user = new SysUser
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Account = account,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                Name = name,
                Status = 1,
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

            return (user.Id, role.Id);
        }
    }

    [Fact]
    public async Task Params_DefinitionSync_ShouldSyncProviderDefinitions_AndRejectCreateDefOrInvalidKey()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // Sync again to verify idempotency
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await sync.SyncAsync();

            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var defs = await db.Queryable<SysParamDef>().Where(d => !d.IsDeleted).ToListAsync();
            defs.Should().Contain(d => d.Key == "sys.file.max_size_mb");
            defs.Should().Contain(d => d.Key == "sys.task.default_due_minutes");
            defs.Count(d => d.Key == "test.inventory.over_receipt_percent").Should().Be(1);
        }

        // No API endpoint to create param definitions
        var createDefRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/params", adminToken, new
        {
            key = "custom.not.allowed",
            name = "非法新增"
        }));
        createDefRes.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);

        // GET /api/v1/params returns grouped definitions
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/params", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK, await listRes.Content.ReadAsStringAsync());
        var listJson = await listRes.Content.ReadFromJsonAsync<JsonElement>();
        var groups = listJson.GetProperty("data").EnumerateArray().ToList();
        groups.Should().Contain(g => g.GetProperty("module").GetString() == "库存管理");

        // Invalid key returns 404
        var badGetRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/params/unknown.param.key/values", adminToken));
        badGetRes.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var badPutRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/unknown.param.key/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "global",
            ScopeId = 0,
            Value = "10"
        }));
        badPutRes.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Params_MultiDimensionalFallback_And_CategoryTreeLookup_ShouldFollowFineToCoarseOrder()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var (tenantId, _) = await GetDefaultTenantAsync(app.Factory.Services);
        const string paramKey = "test.inventory.over_receipt_percent";

        int Resolve(ParamResolveContext ctx)
        {
            using var scope = app.Factory.Services.CreateScope();
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                return resolver.Get<int>(paramKey, ctx);
            }
        }

        // 1. Default only -> 0
        var fullCtx = new ParamResolveContext(
            MaterialId: 300,
            PartnerId: 200,
            CategoryAncestorIds: [30, 20, 10],
            WarehouseId: 100);
        Resolve(fullCtx).Should().Be(0);

        // 2. Global -> 5
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "global",
            ScopeId = 0,
            Value = "5"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        Resolve(fullCtx).Should().Be(5);

        // 3. Warehouse(100) -> 10; Warehouse(999) falls back to global(5)
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "warehouse",
            ScopeId = 100,
            Value = "10"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        Resolve(fullCtx).Should().Be(10);
        Resolve(new ParamResolveContext(WarehouseId: 999)).Should().Be(5);

        // 4. Category tree: parent 10 = 15, child 20 = 20, leaf 30 unconfigured
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "category",
            ScopeId = 10,
            Value = "15"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "category",
            ScopeId = 20,
            Value = "20"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Using CategoryTreePath = "/10/20/30/" -> leaf 30 misses, hits parent 20 (=20), beating warehouse(100)
        Resolve(new ParamResolveContext(
            MaterialId: 300,
            PartnerId: 200,
            WarehouseId: 100,
            CategoryTreePath: "/10/20/30/")).Should().Be(20);

        // Using CategoryAncestorIds = [31, 10] -> leaf 31 misses, hits grandparent 10 (=15)
        Resolve(new ParamResolveContext(
            CategoryAncestorIds: [31, 10],
            WarehouseId: 100)).Should().Be(15);

        // 5. Partner(200) -> 25 (beats category)
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "partner",
            ScopeId = 200,
            Value = "25"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        Resolve(fullCtx).Should().Be(25);

        // 6. Material(300) -> 30 (beats partner)
        var matPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "material",
            ScopeId = 300,
            Value = "30"
        }));
        matPutRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var matValueId = (await matPutRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;
        Resolve(fullCtx).Should().Be(30);

        // 7. Disallowed scope -> 400
        var disallowedScopeRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/sys.file.max_size_mb/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "warehouse",
            ScopeId = 100,
            Value = "50"
        }));
        disallowedScopeRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Invalid value type -> 400
        var invalidTypeRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{paramKey}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "global",
            ScopeId = 0,
            Value = "not_an_int"
        }));
        invalidTypeRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 8. Delete material override -> falls back to partner(25)
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/params/values/{matValueId}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        Resolve(fullCtx).Should().Be(25);

        // 9. Enum param validation and resolution
        (await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/test.qc.fifo_level/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "global",
            ScopeId = 0,
            Value = "invalid_enum"
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/test.qc.fifo_level/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "warehouse",
            ScopeId = 100,
            Value = "block"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                resolver.Get<string>("test.qc.fifo_level", new ParamResolveContext(WarehouseId: 100)).Should().Be("block");
                resolver.Get<string>("test.qc.fifo_level", new ParamResolveContext(WarehouseId: 999)).Should().Be("warn");
            }
        }
    }

    [Fact]
    public async Task Params_UpdateViaApi_ShouldInvalidateCacheImmediately_AndWriteOpLog()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var (tenantId, _) = await GetDefaultTenantAsync(app.Factory.Services);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                resolver.Get<int>("sys.file.max_size_mb").Should().Be(20);
            }
        }

        // Update via API
        var putRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/sys.file.max_size_mb/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "global",
            ScopeId = 0,
            Value = "64"
        }));
        putRes.StatusCode.Should().Be(HttpStatusCode.OK, await putRes.Content.ReadAsStringAsync());

        // Immediately visible via IParamResolver
        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                resolver.Get<int>("sys.file.max_size_mb").Should().Be(64);
            }
        }

        // Verify OpLog in sys_log_op
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opLogs = await db.Queryable<SysOpLog>()
                    .Where(x => x.TenantId == tenantId && x.Module == "参数中心")
                    .ToListAsync();
                opLogs.Should().Contain(x => x.Action == "维护系统参数" && x.ResultCode == 0);
            }
        }
    }

    [Fact]
    public async Task Params_Snapshot_ShouldRemainImmutableAfterDbUpdateAndCacheClear()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var (tenantId, _) = await GetDefaultTenantAsync(app.Factory.Services);
        const string key = "test.inventory.over_receipt_percent";
        var ctx = new ParamResolveContext(WarehouseId: 10);

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{key}/values", adminToken, new ParamValueSaveRequest
        {
            ScopeType = "warehouse",
            ScopeId = 10,
            Value = "12"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        IParamSnapshot snapshot;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                snapshot = resolver.CreateSnapshot();
                snapshot.Get<int>(key, ctx).Should().Be(12);
            }
        }

        // Directly mutate DB and clear cache
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();

            using (tenant.Change(tenantId))
            {
                await db.Updateable<SysParamValue>()
                    .SetColumns(v => v.Value == "99")
                    .Where(v => v.Key == key && v.ScopeType == "warehouse" && v.ScopeId == 10)
                    .ExecuteCommandAsync();

                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Key = "sys.file.max_size_mb",
                    ScopeType = "global",
                    ScopeId = 0,
                    Value = "999",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();

                var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
                resolver.InvalidateCache(tenantId);
                if (cache is MemoryCache mc)
                {
                    mc.Compact(1.0);
                }

                // Live resolver returns updated DB values
                resolver.Get<int>(key, ctx).Should().Be(99);
                resolver.Get<int>("sys.file.max_size_mb").Should().Be(999);
            }
        }

        // Original snapshot STILL returns snapshot-time values for both pre-read and post-read keys
        snapshot.Get<int>(key, ctx).Should().Be(12);
        snapshot.Get<int>("sys.file.max_size_mb").Should().Be(20);
    }

    [Fact]
    public async Task Tasks_AssignToUserRoleGroup_MyCount_And_Claim_ShouldWorkAccurately()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var (tenantId, rootOrgId) = await GetDefaultTenantAsync(app.Factory.Services);

        string[] taskPerms =
        [
            "system:task:select",
            "system:task:create",
            "system:task:update",
            "system:task:delete",
            "system:task:other"
        ];
        var (userAId, roleAId) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "task_user_a", "处理人A", taskPerms);
        var (userBId, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "task_user_b", "处理人B", taskPerms);
        var (reporterId, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "task_reporter", "提报人", taskPerms);

        var tokenA = await LoginAndGetTokenAsync(client, "default", "task_user_a", "Pass@123");
        var tokenB = await LoginAndGetTokenAsync(client, "default", "task_user_b", "Pass@123");
        var reporterToken = await LoginAndGetTokenAsync(client, "default", "task_reporter", "Pass@123");

        // Create Task Group with userA & userB
        var groupRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/task-groups", adminToken, new TaskGroupSaveRequest
        {
            Code = "QC_GRP_1",
            Name = "品控一组",
            LeaderUserId = userBId,
            Status = 1,
            Members =
            [
                new TaskGroupMemberItem { UserId = userAId, IsLeader = false },
                new TaskGroupMemberItem { UserId = userBId, IsLeader = true }
            ]
        }));
        groupRes.StatusCode.Should().Be(HttpStatusCode.OK, await groupRes.Content.ReadAsStringAsync());
        var groupId = long.Parse((await groupRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        // Create 3 tasks: User(A), Role(roleA), Group(groupId)
        async Task<long> CreateTask(string assigneeType, long assigneeId, string title)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", reporterToken, new TaskCreateRequest
            {
                Type = "qc_issue",
                Title = title,
                AssigneeType = assigneeType,
                AssigneeId = assigneeId,
                RequireReporterConfirm = true
            }));
            res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
            return long.Parse((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);
        }

        await CreateTask(TaskAssigneeTypes.User, userAId, "个人任务");
        await CreateTask(TaskAssigneeTypes.Role, roleAId, "角色任务");
        var groupTaskId = await CreateTask(TaskAssigneeTypes.Group, groupId, "处理组任务");

        // Verify my-count
        async Task<int> GetMyCount(string token)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/tasks/my-count", token));
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("count").GetInt32();
        }

        (await GetMyCount(tokenA)).Should().Be(3);
        (await GetMyCount(tokenB)).Should().Be(1);
        (await GetMyCount(reporterToken)).Should().Be(0);

        // userA claims the group task -> Open -> InProgress, claimedBy = userA
        var claimRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{groupTaskId}/claim", tokenA, new TaskNoteRequest { Note = "我来处理" }));
        claimRes.StatusCode.Should().Be(HttpStatusCode.OK, await claimRes.Content.ReadAsStringAsync());
        var claimedDto = (await claimRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        claimedDto.GetProperty("status").GetString().Should().Be(TaskStatuses.InProgress);
        claimedDto.GetProperty("claimedBy").GetString().Should().Be(userAId.ToString());

        // userB's my-count drops to 0 and userB cannot re-claim or complete
        (await GetMyCount(tokenB)).Should().Be(0);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{groupTaskId}/claim", tokenB)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{groupTaskId}/complete", tokenB)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Verify logs on detail
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/tasks/{groupTaskId}", tokenA));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var logs = (await detailRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("logs").EnumerateArray()
            .Select(x => x.GetProperty("action").GetString()!)
            .ToList();
        logs.Should().Contain(TaskLogActions.Create);
        logs.Should().Contain(a => a == TaskLogActions.Assign || a == TaskLogActions.Start);

        // Verify scope=my vs scope=reported vs scope=all
        var myListJson = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/tasks?scope=my", tokenA)))
            .Content.ReadFromJsonAsync<JsonElement>();
        myListJson.GetProperty("data").GetProperty("total").GetInt32().Should().Be(3);

        var reportedListJson = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/tasks?scope=reported", reporterToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        reportedListJson.GetProperty("data").GetProperty("total").GetInt32().Should().Be(3);

        // Update group & members, and cancel a task
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/task-groups/{groupId}", adminToken, new TaskGroupSaveRequest
        {
            Code = "QC_GRP_1",
            Name = "品控一组(更新)",
            LeaderUserId = userBId,
            Status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var cancelTaskId = await CreateTask(TaskAssigneeTypes.User, userBId, "待取消任务");
        var cancelRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{cancelTaskId}/cancel", reporterToken, new TaskNoteRequest { Note = "误报取消" }));
        cancelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cancelRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be(TaskStatuses.Cancelled);
    }

    [Fact]
    public async Task Tasks_ReporterConfirm_Reject_DirectClose_And_InvalidTransitions_ShouldWork()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var (tenantId, rootOrgId) = await GetDefaultTenantAsync(app.Factory.Services);
        string[] taskPerms = ["system:task:select", "system:task:create", "system:task:update"];
        var (handlerId, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "flow_handler", "处理人", taskPerms);
        var (_, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "flow_reporter", "提报人", taskPerms);

        var handlerToken = await LoginAndGetTokenAsync(client, "default", "flow_handler", "Pass@123");
        var reporterToken = await LoginAndGetTokenAsync(client, "default", "flow_reporter", "Pass@123");

        // Flow A: RequireReporterConfirm = true
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", reporterToken, new TaskCreateRequest
        {
            Type = "abnormal",
            Title = "需提报人确认任务",
            AssigneeType = TaskAssigneeTypes.User,
            AssigneeId = handlerId,
            RequireReporterConfirm = true
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var taskAId = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // Claim -> InProgress
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/claim", handlerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Non-handler (reporter) cannot complete -> 403
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/complete", reporterToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Handler completes -> Done
        var comp1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/complete", handlerToken, new TaskNoteRequest { Note = "已整改" }));
        comp1.StatusCode.Should().Be(HttpStatusCode.OK);
        (await comp1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be(TaskStatuses.Done);

        // Non-reporter (handler) cannot confirm -> 403
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/confirm", handlerToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Reject without note -> 400
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/reject", reporterToken, new TaskRejectRequest { Note = "  " })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Reporter rejects with note -> InProgress
        var rejectRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/reject", reporterToken, new TaskRejectRequest { Note = "现场照片不清晰" }));
        rejectRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rejectRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be(TaskStatuses.InProgress);

        // Handler completes again -> Done, then Reporter confirms -> Closed
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/complete", handlerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var confirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskAId}/confirm", reporterToken, new TaskNoteRequest { Note = "确认闭环" }));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await confirmRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be(TaskStatuses.Closed);

        // Verify all lifecycle logs exist
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/tasks/{taskAId}", reporterToken));
        var logActions = (await detailRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("logs").EnumerateArray()
            .Select(l => l.GetProperty("action").GetString()!)
            .ToList();
        logActions.Should().Contain(TaskLogActions.Complete);
        logActions.Should().Contain(TaskLogActions.Reject);
        logActions.Should().Contain(TaskLogActions.Confirm);

        // Flow B: RequireReporterConfirm = false -> Complete directly closes
        var createBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", reporterToken, new TaskCreateRequest
        {
            Type = "routine",
            Title = "直接闭环任务",
            AssigneeType = TaskAssigneeTypes.User,
            AssigneeId = handlerId,
            RequireReporterConfirm = false
        }));
        var taskBId = (await createBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskBId}/claim", handlerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var compB = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/tasks/{taskBId}/complete", handlerToken));
        compB.StatusCode.Should().Be(HttpStatusCode.OK);
        (await compB.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("status").GetString().Should().Be(TaskStatuses.Closed);
    }

    [Fact]
    public async Task Tasks_TimeoutScan_ShouldRemindAndEscalateStepByStep_And_AutoCloseBySource()
    {
        using var app = new ParamAndTaskAppFactory();
        var client = app.CreateClient();
        await app.InitializeParamAndTaskSchemaAsync();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var (tenantId, rootOrgId) = await GetDefaultTenantAsync(app.Factory.Services);

        var (member1Id, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "esc_m1", "成员1", "system:task:select");
        var (leader1Id, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "esc_l1", "主管1", "system:task:select");
        var (leader2Id, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "esc_l2", "主管2", "system:task:select");
        var (leader3Id, _) = await CreateUserWithPermissionsAsync(app.Factory.Services, tenantId, rootOrgId, "esc_l3", "主管3", "system:task:select");

        async Task<long> CreateGroup(string code, string name, long leaderId, long memberId)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/task-groups", adminToken, new TaskGroupSaveRequest
            {
                Code = code,
                Name = name,
                LeaderUserId = leaderId,
                Status = 1,
                Members = [new TaskGroupMemberItem { UserId = memberId, IsLeader = false }]
            }));
            res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
            return long.Parse((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);
        }

        var group1Id = await CreateGroup("ESC_G1", "一线处理组", leader1Id, member1Id);
        var group2Id = await CreateGroup("ESC_G2", "二线主管组", leader2Id, leader2Id);
        var group3Id = await CreateGroup("ESC_G3", "三线总监组", leader3Id, leader3Id);

        // Escalation rules: Level 1 @ 30min -> Group2, Level 2 @ 60min -> Group3
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/task-escalations", adminToken, new TaskEscalationSaveRequest
        {
            TaskType = "qc_timeout",
            Level = 1,
            AfterMinutes = 30,
            ToGroupId = group2Id
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/task-escalations", adminToken, new TaskEscalationSaveRequest
        {
            TaskType = "qc_timeout",
            Level = 2,
            AfterMinutes = 60,
            ToGroupId = group3Id
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var dueAt = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
        var createTaskRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", adminToken, new TaskCreateRequest
        {
            Type = "qc_timeout",
            Title = "来料检验超时任务",
            AssigneeType = TaskAssigneeTypes.Group,
            AssigneeId = group1Id,
            DueAt = dueAt
        }));
        createTaskRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var taskId = long.Parse((await createTaskRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        async Task ScanAt(DateTime utcNow)
        {
            using var scope = app.Factory.Services.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<TaskTimeoutScanService>();
            await scanner.ScanTenantAsync(tenantId, utcNow);
        }

        // 1. +5 min: Remind only (recipients + leader1), no escalation
        await ScanAt(dueAt.AddMinutes(5));
        app.NotificationSpy.Reminders.Should().HaveCount(1);
        app.NotificationSpy.Reminders[0].RecipientUserIds.Should().Contain(member1Id);
        app.NotificationSpy.Reminders[0].CcUserIds.Should().Contain(leader1Id);
        app.NotificationSpy.Escalations.Should().BeEmpty();

        // 2. +35 min: No duplicate remind; escalate to Level 1 -> Group2
        await ScanAt(dueAt.AddMinutes(35));
        app.NotificationSpy.Reminders.Should().HaveCount(1);
        app.NotificationSpy.Escalations.Should().HaveCount(1);
        app.NotificationSpy.Escalations[0].ToLevel.Should().Be(1);
        app.NotificationSpy.Escalations[0].ToGroupId.Should().Be(group2Id);

        // 3. +40 min: Same level does not escalate again
        await ScanAt(dueAt.AddMinutes(40));
        app.NotificationSpy.Escalations.Should().HaveCount(1);

        // 4. +65 min: Escalate to Level 2 -> Group3
        await ScanAt(dueAt.AddMinutes(65));
        app.NotificationSpy.Escalations.Should().HaveCount(2);
        app.NotificationSpy.Escalations[1].ToLevel.Should().Be(2);
        app.NotificationSpy.Escalations[1].ToGroupId.Should().Be(group3Id);

        // Check task state & logs in DB
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var task = await db.Queryable<SysTask>().FirstAsync(t => t.Id == taskId);
                task.EscalationLevel.Should().Be(2);
                task.AssigneeType.Should().Be(TaskAssigneeTypes.Group);
                task.AssigneeId.Should().Be(group3Id);
                task.LastRemindedAt.Should().NotBeNull();

                var logs = await db.Queryable<SysTaskLog>().Where(l => l.TaskId == taskId).ToListAsync();
                logs.Count(l => l.Action == TaskLogActions.Remind).Should().Be(1);
                logs.Count(l => l.Action == TaskLogActions.Escalate).Should().Be(2);
            }
        }

        // 5. AutoCloseBySourceAsync
        const long sourceDocId = 8889990001L;
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", adminToken, new TaskCreateRequest
        {
            Type = "push_fallback",
            Title = "推单降级任务1",
            AssigneeType = TaskAssigneeTypes.User,
            AssigneeId = member1Id,
            SourceType = "po_receipt",
            SourceId = sourceDocId
        }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", adminToken, new TaskCreateRequest
        {
            Type = "push_fallback",
            Title = "推单降级任务2",
            AssigneeType = TaskAssigneeTypes.User,
            AssigneeId = member1Id,
            SourceType = "po_receipt",
            SourceId = sourceDocId
        }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tasks", adminToken, new TaskCreateRequest
        {
            Type = "push_fallback",
            Title = "其他单据任务",
            AssigneeType = TaskAssigneeTypes.User,
            AssigneeId = member1Id,
            SourceType = "po_receipt",
            SourceId = 7777777L
        }));

        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenant.Change(tenantId))
            {
                var taskService = scope.ServiceProvider.GetRequiredService<ITaskService>();
                var closedCount = await taskService.AutoCloseBySourceAsync("po_receipt", sourceDocId);
                closedCount.Should().Be(2);

                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                var sourceTasks = await db.Queryable<SysTask>().Where(t => t.SourceType == "po_receipt" && t.SourceId == sourceDocId).ToListAsync();
                sourceTasks.Should().OnlyContain(t => t.Status == TaskStatuses.Closed);

                var otherTask = await db.Queryable<SysTask>().FirstAsync(t => t.SourceType == "po_receipt" && t.SourceId == 7777777L);
                otherTask.Status.Should().Be(TaskStatuses.Open);
            }
        }
    }
}
