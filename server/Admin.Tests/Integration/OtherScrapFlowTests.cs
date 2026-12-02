using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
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
/// WP11 其他出入库与报废（Spec §12.4）全链路集成测试。
/// </summary>
public sealed class OtherScrapFlowTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class OtherScrapAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public OtherScrapAppFactory()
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

    private sealed record TestMasterData(
        long TenantId,
        long OrgId,
        long UomId,
        long MainWarehouseId,
        long MainLocationId,
        long ScrapWarehouseId,
        long ScrapLocationId,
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
            password = "Admin@123"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<TestMasterData> SeedMasterDataAsync(OtherScrapAppFactory app)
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
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "个",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var mainWh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-M-{Guid.NewGuid():N}"[..16],
                Name = "主仓库",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var scrapWh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-S-{Guid.NewGuid():N}"[..16],
                Name = "报废仓",
                Type = WarehouseTypes.Scrap,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { mainWh, scrapWh }).ExecuteCommandAsync();

            var mainLoc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = mainWh.Id,
                Code = "M-01",
                Name = "主仓货位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var scrapLoc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = scrapWh.Id,
                Code = "S-01",
                Name = "报废仓货位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { mainLoc, scrapLoc }).ExecuteCommandAsync();

            var material = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"MAT-O-{Guid.NewGuid():N}"[..18],
                Name = "通用标准件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = mainWh.Id,
                DefaultLocationId = mainLoc.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(material).ExecuteCommandAsync();

            return new TestMasterData(
                tenant.Id,
                orgId,
                uom.Id,
                mainWh.Id,
                mainLoc.Id,
                scrapWh.Id,
                scrapLoc.Id,
                material.Id);
        }
    }

    private static async Task SetParamAsync(
        OtherScrapAppFactory app,
        long tenantId,
        string key,
        string value,
        string scopeType = ParamScopeTypes.Global,
        long scopeId = 0)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysParamValue>()
                .Where(v => v.TenantId == tenantId && v.Key == key && v.ScopeType == scopeType && v.ScopeId == scopeId && !v.IsDeleted)
                .FirstAsync();

            if (existing is not null)
            {
                await db.Updateable<SysParamValue>()
                    .SetColumns(v => new SysParamValue { Value = value, UpdatedAt = now })
                    .Where(v => v.Id == existing.Id)
                    .ExecuteCommandAsync();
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
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        resolver.InvalidateCache(tenantId, key);
    }

    private static long ReadLong(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Number => element.GetInt64(),
            JsonValueKind.String => long.Parse(element.GetString()!, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind} when reading long.")
        };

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
        var id = ReadLong(data.GetProperty("id"));
        return (id, data);
    }

    private static async Task ConfirmAndAuditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} confirm failed: {await cRes.Content.ReadAsStringAsync()}");

        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} audit failed: {await aRes.Content.ReadAsStringAsync()}");
    }

    private static async Task UnauditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var uRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        uRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} unaudit failed: {await uRes.Content.ReadAsStringAsync()}");
    }

    private static async Task<JsonElement> GetDocAsync(HttpClient client, string token, string pageCode, long id)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{pageCode}/{id}", token));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private static async Task<(decimal OnHand, decimal Locked, decimal Available)> GetBalanceAsync(
        HttpClient client,
        string token,
        long materialId,
        long warehouseId,
        long locationId)
    {
        var res = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/balances?materialId={materialId}&warehouseId={warehouseId}",
            token));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());

        var items = (await res.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        var matched = items.FirstOrDefault(x => ReadLong(x.GetProperty("locationId")) == locationId);
        if (matched.ValueKind == JsonValueKind.Undefined)
        {
            return (0m, 0m, 0m);
        }

        return (
            matched.GetProperty("onHand").GetDecimal(),
            matched.GetProperty("locked").GetDecimal(),
            matched.GetProperty("available").GetDecimal());
    }

    [Fact]
    public async Task OtherScrapSeeder_IsIdempotent_ValidatesConfigs_AndSeedsTransitions()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var definitions = new OtherScrapDocTypeProvider()
            .GetDefinitions()
            .ToDictionary(d => d.Code, StringComparer.Ordinal);

        definitions.Keys.Should().BeEquivalentTo(OtherScrapDocTypes.All);

        var configs = OtherScrapSeeder.BuildAllPageConfigs();
        configs.Should().HaveCount(5);
        foreach (var cfg in configs)
        {
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(
                    cfg,
                    new Admin.Server.Features.Documents.SystemBinding.DocumentSystemPageSource(definitions[cfg.Basic.Code])))
                .ToList();
            errors.Should().BeEmpty($"页面 {cfg.Basic.Code} 不应存在配置或系统源校验错误");
        }

        int menuCount1, pageCount1, versionCount1, transitionCount1, serialCount1;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var dir = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == OtherScrapSeeder.RootDirectoryPath)
                .FirstAsync();
            dir.Should().NotBeNull();
            dir.Title.Should().Be("其他与报废");
            dir.Sort.Should().Be(47);

            menuCount1 = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
            pageCount1 = await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync();
            versionCount1 = await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync();
            transitionCount1 = await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync();
            serialCount1 = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();

            var transitionCodes = await db.Queryable<LcTransition>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Code)
                .ToListAsync();
            transitionCodes.Should().Contain(["oth_in_apply_to_in", "oth_out_apply_to_out"]);
        }

        // 幂等重复执行
        await OtherScrapSeeder.SeedAsync(db);
        await OtherScrapSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCount1);
            (await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync()).Should().Be(pageCount1);
            (await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync()).Should().Be(versionCount1);
            (await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync()).Should().Be(transitionCount1);
            (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync()).Should().Be(serialCount1);
        }
    }

    [Fact]
    public async Task OthInApply_To_OthIn_DoesNotAffectStockOnApply_EnforcesLimit_WritesBackAndReverses()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 新建其他入库申请单 (qty=20) 并审核 -> 不动库存
        var (applyId, applyData) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthInApply, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            dept_id = fx.OrgId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "盘盈补录申请",
            apply_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 20m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var applyLineId = ReadLong(applyData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.OthInApply, applyId);

        var (onHandAfterApply, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        onHandAfterApply.Should().Be(0m, "申请单审核不得变动库存");

        // 2. 拉单生成第一张其他入库单 (qty=12) -> 审核入库 -> 库存=12，申请行 executed_qty=12（部分执行）
        var convertRes1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthInApply}/{applyId}/convert", token, new
        {
            transitionRule = "oth_in_apply_to_in",
            selectedLines = new[] { new { sourceId = applyId, sourceLineId = applyLineId, qty = 12m } }
        }));
        convertRes1.StatusCode.Should().Be(HttpStatusCode.OK, await convertRes1.Content.ReadAsStringAsync());
        var othInId1 = ReadLong((await convertRes1.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));

        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.OthIn, othInId1);

        var (bal1, _, avail1) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        bal1.Should().Be(12m);
        avail1.Should().Be(12m);

        var applyAfterIn1 = await GetDocAsync(client, token, OtherScrapDocTypes.OthInApply, applyId);
        applyAfterIn1.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(12m);
        applyAfterIn1.GetProperty("progress").GetInt32().Should().Be(1);
        applyAfterIn1.GetProperty("docStatus").GetInt32().Should().Be(2);

        // 3. 尝试再建单 qty=9（12 + 9 > 20）-> 422 拦截
        var overRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthIn}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "超额测试",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 9m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthInApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        overRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overRes.Content.ReadAsStringAsync());

        // 4. 新建未执行草稿 (qty=5) 占用额度，再尝试新建 (qty=4) 应因 12 + 5 + 4 > 20 被 422 拦截
        var (pendingInId, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthIn, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "在途占用测试",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthInApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var conflictRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthIn}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 4m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthInApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        conflictRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await conflictRes.Content.ReadAsStringAsync());

        // 5. 将草稿修改为 qty=8 后审核 -> 库存=20，申请单自动关闭（docStatus=3, progress=2）
        var pendingDetail = await GetDocAsync(client, token, OtherScrapDocTypes.OthIn, pendingInId);
        var pendingLineId = ReadLong(pendingDetail.GetProperty("lines")[0].GetProperty("id"));
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{OtherScrapDocTypes.OthIn}/{pendingInId}", token, new
        {
            version = pendingDetail.GetProperty("version").GetInt32(),
            doc_no = pendingDetail.GetProperty("doc_no").GetString(),
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "补足剩余入库",
            lines = new[]
            {
                new
                {
                    id = pendingLineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 8m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthInApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.OthIn, pendingInId);

        var (bal2, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        bal2.Should().Be(20m);

        var applyClosed = await GetDocAsync(client, token, OtherScrapDocTypes.OthInApply, applyId);
        applyClosed.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(20m);
        applyClosed.GetProperty("progress").GetInt32().Should().Be(2);
        applyClosed.GetProperty("docStatus").GetInt32().Should().Be(3);

        // 6. 反审核第二张入库单 -> 库存回退为 12，申请单恢复 Audited (2) 且 executed_qty=12
        await UnauditAsync(client, token, OtherScrapDocTypes.OthIn, pendingInId);

        var (bal3, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        bal3.Should().Be(12m);

        var applyReopened = await GetDocAsync(client, token, OtherScrapDocTypes.OthInApply, applyId);
        applyReopened.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(12m);
        applyReopened.GetProperty("progress").GetInt32().Should().Be(1);
        applyReopened.GetProperty("docStatus").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task DirectOthInAndOthOut_WithoutApply_SupportsAutoAuditViaParam()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 开启 doc.auto_audit = true
        await SetParamAsync(app, fx.TenantId, OtherScrapParamKeys.DocAutoAudit, "true", ParamScopeTypes.Global, 0);

        // 1. 免申请一步直办其他入库 (qty=30)
        var (othInId, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthIn, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "免申请一步直办入库",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 30m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var inDoc = await GetDocAsync(client, token, OtherScrapDocTypes.OthIn, othInId);
        inDoc.GetProperty("docStatus").GetInt32().Should().Be(2);
        inDoc.GetProperty("progress").GetInt32().Should().Be(2);
        var (balAfterIn, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterIn.Should().Be(30m);

        // 2. 免申请一步直办其他出库 (qty=12) -> 自动确认+审核+执行扣减库存
        var (othOutId, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthOut, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "免申请一步直办出库",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 12m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var outDoc = await GetDocAsync(client, token, OtherScrapDocTypes.OthOut, othOutId);
        outDoc.GetProperty("docStatus").GetInt32().Should().Be(2);
        outDoc.GetProperty("progress").GetInt32().Should().Be(2);
        var (balAfterOut, _, availAfterOut) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterOut.Should().Be(18m);
        availAfterOut.Should().Be(18m);
    }

    [Fact]
    public async Task OthOutApply_To_OthOut_WarnOnAudit_EnforcesLimit_AllowOverIssue_AndReverses()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 先通过免申请其他入库单（header.auto_audit = true）准备 25 件库存
        await CreateDocAsync(client, token, OtherScrapDocTypes.OthIn, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            auto_audit = true,
            biz_reason = "初始化可用库存",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 25m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        // 1. 新建其他出库申请单 (qty=10) -> 审核不动库存
        var (applyId, applyData) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthOutApply, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            dept_id = fx.OrgId.ToString(CultureInfo.InvariantCulture),
            biz_reason = "研发领用申请",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var applyLineId = ReadLong(applyData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.OthOutApply, applyId);

        var (bal0, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        bal0.Should().Be(25m);

        // 2. 超申请创建其他出库单 (11 > 10) -> 422
        var overRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 11m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthOutApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        overRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overRes.Content.ReadAsStringAsync());

        // 3. 拉单生成其他出库单 (qty=10) -> 审核阶段仅提示警告不扣库存
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOutApply}/{applyId}/convert", token, new
        {
            transitionRule = "oth_out_apply_to_out",
            selectedLines = new[] { new { sourceId = applyId, sourceLineId = applyLineId, qty = 10m } }
        }));
        convRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRes.Content.ReadAsStringAsync());
        var othOutId = ReadLong((await convRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));

        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}/status", token, new { ids = new[] { othOutId }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());
        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}/status", token, new { ids = new[] { othOutId }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, await aRes.Content.ReadAsStringAsync());
        aRes.Headers.TryGetValues("X-Document-Warnings", out var warnValues).Should().BeTrue("审核阶段应提示可用库存警告");
        var decodedWarnings = warnValues!
            .SelectMany(v => JsonSerializer.Deserialize<string[]>(v, JsonOptions) ?? [])
            .ToList();
        decodedWarnings.Should().Contain(w => w.Contains("当前可用 25"));

        var (balAfterAudit, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterAudit.Should().Be(25m, "其他出库单审核仅提示不扣库存");

        // 4. 执行出库 -> 库存减为 15，申请单自动关闭
        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}/{othOutId}/actions/execute", token, new { }));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());

        var (balAfterExec, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterExec.Should().Be(15m);

        var applyClosed = await GetDocAsync(client, token, OtherScrapDocTypes.OthOutApply, applyId);
        applyClosed.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(10m);
        applyClosed.GetProperty("docStatus").GetInt32().Should().Be(3);

        // 5. 反执行 -> 库存恢复为 25，申请单重开为 Audited (2) 且 executed_qty=0
        var unexecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}/{othOutId}/actions/unexecute", token, new { reason = "领料撤回" }));
        unexecRes.StatusCode.Should().Be(HttpStatusCode.OK, await unexecRes.Content.ReadAsStringAsync());

        var (balAfterUnexec, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterUnexec.Should().Be(25m);

        var applyReopened = await GetDocAsync(client, token, OtherScrapDocTypes.OthOutApply, applyId);
        applyReopened.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(0m);
        applyReopened.GetProperty("docStatus").GetInt32().Should().Be(2);

        // 6. 开启 doc.allow_over_issue = true 后允许超申请执行
        await SetParamAsync(app, fx.TenantId, OtherScrapParamKeys.DocAllowOverIssue, "true", ParamScopeTypes.Material, fx.MaterialId);
        var (overAllowedId, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.OthOut, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            auto_audit = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 12m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = OtherScrapDocTypes.OthOutApply,
                    source_id = applyId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = applyLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        overAllowedId.Should().BeGreaterThan(0);

        var (balAfterOver, _, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        balAfterOver.Should().Be(13m);
    }

    [Fact]
    public async Task Scrap_SaveLocks_EditReLocks_DeleteUnlocks_AuditNoStock_ExecuteScrapOutAndReverse()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 准备 20 件可用库存
        await CreateDocAsync(client, token, OtherScrapDocTypes.OthIn, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            auto_audit = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 20m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        // 1. 门禁校验：非法枚举 400；缺少 scrap_type / scrap_reason / scrap_transfer_in 缺目标仓位 -> 均返回 422
        var invalidTypeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = "invalid_type",
            scrap_reason = "损坏",
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        invalidTypeRes.StatusCode.Should().Be(HttpStatusCode.BadRequest, await invalidTypeRes.Content.ReadAsStringAsync());

        var missingTypeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_reason = "损坏",
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        missingTypeRes.StatusCode.Should().Be(HttpStatusCode.BadRequest, await missingTypeRes.Content.ReadAsStringAsync());

        var missingReasonRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = ScrapTypes.Damaged,
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        missingReasonRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await missingReasonRes.Content.ReadAsStringAsync());

        var missingTargetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}", token, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = ScrapTypes.Damaged,
            scrap_reason = "损坏",
            disposal_mode = ScrapDisposalModes.ScrapTransferIn,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        missingTargetRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await missingTargetRes.Content.ReadAsStringAsync());

        // 2. 新建报废草稿 (scrap_out, qty=8) -> 立即产生 AdminFreeze 锁定（OnHand=20, Locked=8, Available=12）
        var (scrapId, scrapData) = await CreateDocAsync(client, token, OtherScrapDocTypes.Scrap, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_date = DateTime.UtcNow.ToString("O"),
            scrap_type = ScrapTypes.Damaged,
            scrap_reason = "搬运跌落损坏",
            dept_id = fx.OrgId.ToString(CultureInfo.InvariantCulture),
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 8m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    scrap_reason = "外壳破裂"
                }
            }
        });

        var scrapLineId = ReadLong(scrapData.GetProperty("lines")[0].GetProperty("id"));
        var (oh1, lk1, av1) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        oh1.Should().Be(20m);
        lk1.Should().Be(8m);
        av1.Should().Be(12m);

        // 3. 修改草稿 qty=8 -> 5 -> 释放旧锁并重新锁定 5（OnHand=20, Locked=5, Available=15）
        var scrapDetail = await GetDocAsync(client, token, OtherScrapDocTypes.Scrap, scrapId);
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapId}", token, new
        {
            version = scrapDetail.GetProperty("version").GetInt32(),
            doc_no = scrapDetail.GetProperty("doc_no").GetString(),
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = ScrapTypes.Damaged,
            scrap_reason = "复核确认报废5件",
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    id = scrapLineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    scrap_reason = "外壳破裂"
                }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());

        var (oh2, lk2, av2) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        oh2.Should().Be(20m);
        lk2.Should().Be(5m);
        av2.Should().Be(15m);

        // 4. 再建第二张草稿 (qty=3 -> Locked=8)，然后删除第二张草稿 -> 解锁恢复 Locked=5
        var (scrapId2, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.Scrap, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = ScrapTypes.Expired,
            scrap_reason = "临时报废草稿",
            disposal_mode = ScrapDisposalModes.ScrapOut,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 3m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var (_, lkWithTwo, _) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        lkWithTwo.Should().Be(8m);

        var delRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}", token, new { ids = new[] { scrapId2 } }));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, await delRes.Content.ReadAsStringAsync());

        var (ohAfterDel, lkAfterDel, avAfterDel) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        ohAfterDel.Should().Be(20m);
        lkAfterDel.Should().Be(5m);
        avAfterDel.Should().Be(15m);

        // 5. 确认并审核第一张报废单 -> 审批只流转状态不动库存
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.Scrap, scrapId);
        var (ohAfterAudit, lkAfterAudit, avAfterAudit) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        ohAfterAudit.Should().Be(20m);
        lkAfterAudit.Should().Be(5m);
        avAfterAudit.Should().Be(15m);

        // 6. 执行 scrap_out -> 在锁下核销：OnHand=15, Locked=0, Available=15，流水=scrap_outbound
        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapId}/actions/execute", token, new { }));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());

        var (ohAfterExec, lkAfterExec, avAfterExec) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        ohAfterExec.Should().Be(15m);
        lkAfterExec.Should().Be(0m);
        avAfterExec.Should().Be(15m);

        var scrapAfterExec = await GetDocAsync(client, token, OtherScrapDocTypes.Scrap, scrapId);
        scrapAfterExec.GetProperty("progress").GetInt32().Should().Be(2);
        scrapAfterExec.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(5m);

        var ledgerRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/ledger?materialId={fx.MaterialId}", token));
        ledgerRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ledgers = (await ledgerRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        ledgers.Should().Contain(x => x.GetProperty("changeType").GetString() == InventoryChangeTypes.ScrapOutbound
                                    && x.GetProperty("qty").GetDecimal() == 5m);

        // 7. 反执行 -> 恢复 OnHand=20, Locked=5, Available=15
        var unexecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapId}/actions/unexecute", token, new { reason = "撤回核销" }));
        unexecRes.StatusCode.Should().Be(HttpStatusCode.OK, await unexecRes.Content.ReadAsStringAsync());

        var (ohAfterUnexec, lkAfterUnexec, avAfterUnexec) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        ohAfterUnexec.Should().Be(20m);
        lkAfterUnexec.Should().Be(5m);
        avAfterUnexec.Should().Be(15m);
    }

    [Fact]
    public async Task Scrap_TransferIn_UnlocksAndMovesToScrapWarehouse_AndReverseRestoresLock()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 准备 15 件主仓可用库存
        await CreateDocAsync(client, token, OtherScrapDocTypes.OthIn, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            auto_audit = true,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 15m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        // 1. 新建转废仓报废单 (disposal_mode = scrap_transfer_in, qty=6) -> 锁定主仓 6 件
        var (scrapId, _) = await CreateDocAsync(client, token, OtherScrapDocTypes.Scrap, new
        {
            warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
            to_warehouse_id = fx.ScrapWarehouseId.ToString(CultureInfo.InvariantCulture),
            scrap_type = ScrapTypes.QualityDefect,
            scrap_reason = "检验不合格转入报废仓",
            disposal_mode = ScrapDisposalModes.ScrapTransferIn,
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 6m,
                    warehouse_id = fx.MainWarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.MainLocationId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.ScrapWarehouseId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.ScrapLocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var (mainOh0, mainLk0, mainAv0) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        mainOh0.Should().Be(15m);
        mainLk0.Should().Be(6m);
        mainAv0.Should().Be(9m);

        // 2. 确认并审核 -> 库存不变
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.Scrap, scrapId);
        var (mainOh1, mainLk1, mainAv1) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        mainOh1.Should().Be(15m);
        mainLk1.Should().Be(6m);
        mainAv1.Should().Be(9m);

        // 3. 执行报废转废仓 -> 解锁主仓并原子移入报废仓
        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapId}/actions/execute", token, new { }));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());

        var (mainOh2, mainLk2, mainAv2) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        mainOh2.Should().Be(9m);
        mainLk2.Should().Be(0m);
        mainAv2.Should().Be(9m);

        var (scrapOh2, scrapLk2, scrapAv2) = await GetBalanceAsync(client, token, fx.MaterialId, fx.ScrapWarehouseId, fx.ScrapLocationId);
        scrapOh2.Should().Be(6m);
        scrapLk2.Should().Be(0m);
        scrapAv2.Should().Be(6m);

        var ledgerRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/ledger?materialId={fx.MaterialId}", token));
        var ledgers = (await ledgerRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        ledgers.Should().Contain(x => x.GetProperty("changeType").GetString() == InventoryChangeTypes.ScrapTransferIn
                                    && x.GetProperty("direction").GetString() == InventoryDirections.In
                                    && ReadLong(x.GetProperty("warehouseId")) == fx.ScrapWarehouseId
                                    && x.GetProperty("qty").GetDecimal() == 6m);

        // 4. 反执行 -> 废仓回退 0，主仓恢复 15 在库且自动恢复 6 锁定
        var unexecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapId}/actions/unexecute", token, new { reason = "撤回转废仓" }));
        unexecRes.StatusCode.Should().Be(HttpStatusCode.OK, await unexecRes.Content.ReadAsStringAsync());

        var (mainOh3, mainLk3, mainAv3) = await GetBalanceAsync(client, token, fx.MaterialId, fx.MainWarehouseId, fx.MainLocationId);
        mainOh3.Should().Be(15m);
        mainLk3.Should().Be(6m);
        mainAv3.Should().Be(9m);

        var (scrapOh3, scrapLk3, scrapAv3) = await GetBalanceAsync(client, token, fx.MaterialId, fx.ScrapWarehouseId, fx.ScrapLocationId);
        scrapOh3.Should().Be(0m);
        scrapLk3.Should().Be(0m);
        scrapAv3.Should().Be(0m);
    }

    [Fact]
    public async Task ScrapMeta_ShouldMarkScrapTypeAndDisposalModeRequired()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var metaRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/meta", token));
        metaRes.StatusCode.Should().Be(HttpStatusCode.OK, await metaRes.Content.ReadAsStringAsync());
        var fields = (await metaRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("config").GetProperty("header").GetProperty("fields").EnumerateArray().ToList();

        var scrapTypeField = fields.First(f => f.GetProperty("code").GetString() == "scrap_type");
        var disposalModeField = fields.First(f => f.GetProperty("code").GetString() == "disposal_mode");

        scrapTypeField.GetProperty("required").GetBoolean().Should().BeTrue("报废类型应标为前端必填 (*)");
        disposalModeField.GetProperty("required").GetBoolean().Should().BeTrue("处置方式应标为前端必填 (*)");
    }

    [Fact]
    public async Task OthIn_MetaAndActions_ShouldAuditPostWithoutExecuteAction_AndGateExecuteActions()
    {
        using var app = new OtherScrapAppFactory();
        await app.InitializeAsync();
        await SeedMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var othInMetaRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{OtherScrapDocTypes.OthIn}/meta", token));
        othInMetaRes.StatusCode.Should().Be(HttpStatusCode.OK, await othInMetaRes.Content.ReadAsStringAsync());
        var othInActions = (await othInMetaRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("config").GetProperty("actions").EnumerateArray().ToList();

        othInActions.Should().NotContain(a => a.GetProperty("code").GetString() == "execute", "其他入库单审核已过账，不应暴露冗余的执行动作");
        othInActions.Should().NotContain(a => a.GetProperty("code").GetString() == "unexecute", "其他入库单应走反审冲销而非反执行");

        var othOutMetaRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{OtherScrapDocTypes.OthOut}/meta", token));
        othOutMetaRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var othOutActions = (await othOutMetaRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("config").GetProperty("actions").EnumerateArray().ToList();
        var execAction = othOutActions.First(a => a.GetProperty("code").GetString() == "execute");
        execAction.TryGetProperty("enabledWhen", out var enabledWhenEl).Should().BeTrue("需独立执行单据的执行按钮应配置 enabledWhen 门控");
        enabledWhenEl.ValueKind.Should().Be(JsonValueKind.Object);
    }
}
