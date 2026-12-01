using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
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
/// 单据编号命名空间一致性集成测试：PDA/内核直写与低代码页面必须共用同一单据类型计数器。
/// </summary>
public sealed class DocumentSerialNumberNamespaceIntegrationTests
{
    private const int KernelGeneratedCount = 7;
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class OtherInAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public OtherInAppFactory()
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
                    services.AddOtherScrapServices();
                    services.AddPdaServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            OtherScrapSchemaMigrator.InitializeTables(db);
            await OtherScrapSeeder.SeedAsync(db);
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
        long UomId,
        long WarehouseId,
        long LocationId,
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

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123",
            client = "app"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<TestFixture> SeedMasterDataAsync(OtherInAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            tenant.Should().NotBeNull();

            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var orgId = adminUser?.OrgId ?? 0;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"UOM-{Guid.NewGuid():N}"[..16],
                Name = "个",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var warehouse = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-{Guid.NewGuid():N}"[..16],
                Name = "编号一致性测试仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(warehouse).ExecuteCommandAsync();

            var location = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = warehouse.Id,
                Code = "A-01",
                Name = "编号一致性货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(location).ExecuteCommandAsync();

            var material = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"MAT-{Guid.NewGuid():N}"[..18],
                Name = "编号一致性测试料",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = warehouse.Id,
                DefaultLocationId = location.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(material).ExecuteCommandAsync();

            return new TestFixture(tenant.Id, orgId, uom.Id, warehouse.Id, location.Id, material.Id);
        }
    }

    [Fact]
    public async Task LowCodeDocumentCreate_AfterKernelGeneratedBeyondCollisionWindow_MustShareCounterAndSucceed()
    {
        using var app = new OtherInAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 先走 PDA/内核直连路径连续生成 7 个编号（超过低代码避让循环窗口）。
        var kernelDocNos = new List<string>(KernelGeneratedCount);
        for (var i = 0; i < KernelGeneratedCount; i++)
        {
            var payload = new
            {
                warehouseId = fx.WarehouseId,
                remark = $"内核编号占位 {i + 1}",
                lines = new[]
                {
                    new
                    {
                        materialId = fx.MaterialId,
                        uomId = fx.UomId,
                        qty = 1m,
                        warehouseId = fx.WarehouseId,
                        locationId = fx.LocationId
                    }
                }
            };

            var res = await client.SendAsync(Authorized(
                HttpMethod.Post,
                $"/api/v1/pda/documents/{OtherScrapDocTypes.OthIn}/submit",
                token,
                payload,
                $"kernel-serial-{Guid.NewGuid():N}"));
            var raw = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, raw);

            var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
            var docNo = data.GetProperty("data").GetProperty("document").GetProperty("docNo").GetString();
            docNo.Should().NotBeNullOrWhiteSpace();
            kernelDocNos.Add(docNo!);
        }

        kernelDocNos.Should().OnlyHaveUniqueItems();

        // 再走 Web UI 低代码管线路径创建同一单据类型：必须与内核共用计数器并直接成功。
        var lowCodeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OtherScrapDocTypes.OthIn}",
            token,
            new
            {
                warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                biz_reason = "低代码与内核编号计数器一致性验证",
                lines = new[]
                {
                    new
                    {
                        material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty = 1m,
                        warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                    }
                }
            },
            $"lc-serial-{Guid.NewGuid():N}"));
        var lowCodeRaw = await lowCodeRes.Content.ReadAsStringAsync();
        lowCodeRes.StatusCode.Should().Be(HttpStatusCode.OK, lowCodeRaw);

        var lowCodeData = JsonSerializer.Deserialize<JsonElement>(lowCodeRaw, JsonOptions).GetProperty("data");
        var lowCodeDocNo = lowCodeData.GetProperty("doc_no").GetString();
        lowCodeDocNo.Should().NotBeNullOrWhiteSpace();
        kernelDocNos.Should().NotContain(lowCodeDocNo);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var kernelRule = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == fx.TenantId && r.Code == OtherScrapNumberRules.OthIn && !r.IsDeleted)
                .FirstAsync();
            kernelRule.Should().NotBeNull();

            var kernelCounters = await db.Queryable<SysSerialCounter>()
                .Where(c => c.TenantId == fx.TenantId && c.RuleId == kernelRule.Id && !c.IsDeleted)
                .ToListAsync();
            kernelCounters.Sum(c => c.Current).Should().Be(KernelGeneratedCount + 1);

            var legacyLowCodeRule = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == fx.TenantId && r.Code == "lc_oth_in_doc_no" && !r.IsDeleted)
                .FirstAsync();
            legacyLowCodeRule.Should().BeNull("低代码单据页不得再创建独立的 lc_{page}_doc_no 计数器命名空间");
        }
    }

    [Fact]
    public async Task DocumentSerialNumberNamespaceMigrator_ShouldMergeLegacyCounterMax_Idempotently()
    {
        using var app = new OtherInAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var registry = scope.ServiceProvider.GetRequiredService<IDocTypeRegistry>();
        const string legacyRuleCode = "lc_oth_in_doc_no";
        const string period = "20990101";
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenantId = (await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync()).Id;
            var canonicalRule = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == tenantId && r.Code == OtherScrapNumberRules.OthIn && !r.IsDeleted)
                .FirstAsync();
            canonicalRule.Should().NotBeNull();

            var legacyRule = new SysSerialRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = legacyRuleCode,
                Name = legacyRuleCode,
                Pattern = OtherScrapNumberRules.DefaultOthInPattern,
                ResetBy = SerialResetBy.Day,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(legacyRule).ExecuteCommandAsync();

            var canonicalCounter = new SysSerialCounter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleId = canonicalRule!.Id,
                Period = period,
                Current = 7,
                CreatedAt = now,
                UpdatedAt = now
            };
            var legacyCounter = new SysSerialCounter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleId = legacyRule.Id,
                Period = period,
                Current = 42,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<SysSerialCounter> { canonicalCounter, legacyCounter }).ExecuteCommandAsync();

            // 第一次迁移：低代码历史计数 42 必须合并到内核共享计数器（取最大值，而不是覆盖为低值）。
            await DocumentSerialNumberNamespaceMigrator.MigrateAsync(db, registry);
            var merged = await db.Queryable<SysSerialCounter>()
                .Where(c => c.TenantId == tenantId && c.RuleId == canonicalRule.Id && c.Period == period && !c.IsDeleted)
                .FirstAsync();
            merged.Should().NotBeNull();
            merged!.Current.Should().Be(42);

            var counterCountAfterFirst = await db.Queryable<SysSerialCounter>()
                .Where(c => !c.IsDeleted)
                .CountAsync();

            // 第二次迁移完全幂等：不新增计数行、不改变已合并值。
            await DocumentSerialNumberNamespaceMigrator.MigrateAsync(db, registry);
            (await db.Queryable<SysSerialCounter>().Where(c => !c.IsDeleted).CountAsync())
                .Should().Be(counterCountAfterFirst);
            (await db.Queryable<SysSerialCounter>()
                .Where(c => c.TenantId == tenantId && c.RuleId == canonicalRule.Id && c.Period == period && !c.IsDeleted)
                .FirstAsync())!.Current.Should().Be(42);

            // 若共享计数器已经领先，迁移只允许取 max，绝不能回退。
            merged.Current = 50;
            await db.Updateable(merged)
                .UpdateColumns(c => new { c.Current })
                .ExecuteCommandAsync();
            await DocumentSerialNumberNamespaceMigrator.MigrateAsync(db, registry);
            (await db.Queryable<SysSerialCounter>()
                .Where(c => c.TenantId == tenantId && c.RuleId == canonicalRule.Id && c.Period == period && !c.IsDeleted)
                .FirstAsync())!.Current.Should().Be(50);
        }
    }
}
