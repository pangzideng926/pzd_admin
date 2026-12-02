using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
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
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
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
/// WP11 销售收发（Spec §12.3）WebApplicationFactory 集成测试。
/// </summary>
public sealed class SalesFlowTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SalesAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public SalesAppFactory()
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
                    services.AddSalesServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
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

    private sealed record SalesTestFixture(
        long TenantId,
        long OrgId,
        long CustomerId,
        long WarehouseId,
        long LocationId,
        long DefectiveWarehouseId,
        long DefectiveLocationId,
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
            req.Headers.Add("X-Idempotency-Key", idempotencyKey);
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

    private static async Task<SalesTestFixture> SeedTestMasterDataAsync(SalesAppFactory app, decimal initialStockQty = 0m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        long tenantId;
        long orgId;
        long customerId;
        long warehouseId;
        long locationId;
        long defectiveWhId;
        long defectiveLocId;
        long uomId;
        long materialId;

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
            orgId = adminUser?.OrgId ?? 0;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "个",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();
            uomId = uom.Id;

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..16],
                Name = "测试销售客户",
                IsSupplier = false,
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();
            customerId = customer.Id;

            var wh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WH-SAL-{Guid.NewGuid():N}"[..16],
                Name = "成品主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var defectiveWh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WH-DEF-{Guid.NewGuid():N}"[..16],
                Name = "不良品仓",
                Type = WarehouseTypes.Scrap,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh, defectiveWh }).ExecuteCommandAsync();
            warehouseId = wh.Id;
            defectiveWhId = defectiveWh.Id;

            var loc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = warehouseId,
                Code = "S01-01",
                Name = "成品区01货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var defectiveLoc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = defectiveWhId,
                Code = "DEF-01",
                Name = "不良品01货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc, defectiveLoc }).ExecuteCommandAsync();
            locationId = loc.Id;
            defectiveLocId = defectiveLoc.Id;

            var material = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-SAL-{Guid.NewGuid():N}"[..18],
                Name = "销售成品A",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uomId,
                PurchaseUomId = uomId,
                DefaultWarehouseId = warehouseId,
                DefaultLocationId = locationId,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(material).ExecuteCommandAsync();
            materialId = material.Id;
        }

        if (initialStockQty > 0m)
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (currentTenant.Change(tenantId))
            {
                var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"sal-seed-stock-{Guid.NewGuid():N}",
                    SourcePage = "sal_seed",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "SEED-IN",
                    Action = "inbound",
                    Commands =
                    [
                        PostingCommand.In(
                            new InventoryDimensionKey(materialId, warehouseId, locationId, string.Empty),
                            initialStockQty,
                            InventoryChangeTypes.OtherInbound,
                            remark: "初始化销售测试库存")
                    ]
                });
            }
        }

        return new SalesTestFixture(
            tenantId,
            orgId,
            customerId,
            warehouseId,
            locationId,
            defectiveWhId,
            defectiveLocId,
            uomId,
            materialId);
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

    private static async Task<HttpResponseMessage> ConfirmAndAuditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} confirm failed: {await cRes.Content.ReadAsStringAsync()}");

        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} audit failed: {await aRes.Content.ReadAsStringAsync()}");
        return aRes;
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

    private static async Task<(long OrderId, long OrderLineId)> CreateAndAuditOrderAsync(
        HttpClient client,
        string token,
        SalesTestFixture fx,
        decimal qty)
    {
        var (orderId, orderData) = await CreateDocAsync(client, token, SalesDocTypes.Order, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty,
                    unit_price = 10m,
                    amount = qty * 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var orderLineId = ReadLong(orderData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Order, orderId);
        return (orderId, orderLineId);
    }

    private static async Task<(long DeliveryId, long DeliveryLineId)> ConvertOrderToDeliveryAsync(
        HttpClient client,
        string token,
        long orderId,
        long orderLineId,
        decimal qty)
    {
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty } }
        }));
        var convRaw = await convRes.Content.ReadAsStringAsync();
        convRes.StatusCode.Should().Be(HttpStatusCode.OK, $"convert sal_order_to_delivery failed: {convRaw}");
        var deliveryId = ReadLong(JsonSerializer.Deserialize<JsonElement>(convRaw, JsonOptions).GetProperty("data").GetProperty("targetId"));

        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}", token));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = (await detailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var deliveryLineId = ReadLong(detail.GetProperty("lines")[0].GetProperty("id"));
        return (deliveryId, deliveryLineId);
    }

    private static async Task<List<JsonElement>> GetBalancesAsync(HttpClient client, string token, long materialId, long? warehouseId = null)
    {
        var url = warehouseId is > 0
            ? $"/api/v1/inventory/balances?materialId={materialId}&warehouseId={warehouseId.Value}"
            : $"/api/v1/inventory/balances?materialId={materialId}";
        var res = await client.SendAsync(Authorized(HttpMethod.Get, url, token));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
    }

    [Fact]
    public async Task SalesSeeder_IsIdempotent_ValidatesConfigs_AndSyncsSalesParam()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var definitions = new SalesDocTypeProvider()
            .GetDefinitions()
            .ToDictionary(d => d.Code, StringComparer.Ordinal);

        var builtConfigs = SalesSeeder.BuildAllPageConfigs();
        builtConfigs.Should().HaveCount(3);
        foreach (var cfg in builtConfigs)
        {
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, new DocumentSystemPageSource(definitions[cfg.Basic.Code])))
                .ToList();
            errors.Should().BeEmpty($"页面 {cfg.Basic.Code} 不应存在配置或系统源校验错误");
        }

        int menuCount1, pageCount1, versionCount1, transitionCount1, serialCount1, tenantMenuCount1, roleMenuCount1;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            menuCount1 = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
            pageCount1 = await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync();
            versionCount1 = await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync();
            transitionCount1 = await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync();
            serialCount1 = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();
            tenantMenuCount1 = await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync();
            roleMenuCount1 = await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync();

            var dir = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Path == SalesSeeder.RootDirectoryPath)
                .FirstAsync();
            dir.Should().NotBeNull();
            dir.Title.Should().Be("销售仓储");
            dir.Sort.Should().Be(46);

            var permCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null)
                .Select(m => m.PermissionCode!)
                .ToListAsync();
            permCodes.Should().OnlyHaveUniqueItems();
            permCodes.Should().Contain(SalesPermissions.ReturnAuditNoSource);
            permCodes.Should().Contain("lc:sal_order:select");
            permCodes.Should().Contain("lc:sal_delivery:select");
            permCodes.Should().Contain("lc:sal_return:select");

            var paramDef = await db.Queryable<SysParamDef>()
                .Where(d => !d.IsDeleted && d.Key == SalesParamKeys.ReturnInspect)
                .FirstAsync();
            paramDef.Should().NotBeNull();
            paramDef.ValueType.Should().Be("bool");
            paramDef.DefaultValue.Should().Be("false");
        }

        await SalesSeeder.SeedAsync(db);
        await PermissionActionMigrator.MigrateAsync(db);
        await DatabaseSeeder.SeedAsync(db);
        await SalesSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCount1);
            (await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync()).Should().Be(pageCount1);
            (await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync()).Should().Be(versionCount1);
            (await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync()).Should().Be(transitionCount1);
            (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync()).Should().Be(serialCount1);
            (await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync()).Should().Be(tenantMenuCount1);
            (await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync()).Should().Be(roleMenuCount1);
        }
    }

    [Fact]
    public async Task ShippableLimitFormula_TracksUnexecutedDeliveryOccupancy_AndReleasesOnClose_AndAllowsOverIssueWhenEnabled()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 200m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 销售订单 qty = 100
        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 100m);

        // 2. 发货单 D1（60）审核但未执行 -> 占用 60
        var (d1Id, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 60m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, d1Id);

        // 3. 尝试再建发货单 D2（50） -> 可发 = 100 - 0 + 0 - 60 = 40 < 50 -> 422
        var overAttemptRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}", token, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = orderId,
                    source_line_id = orderLineId
                }
            }
        }));
        overAttemptRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overAttemptRes.Content.ReadAsStringAsync());

        // 4. 建 D2（40） -> 通过
        var (d2Id, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 40m);

        // 5. 关闭未执行的 D1 -> 释放 60 占用
        var closeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{SalesDocTypes.Delivery}/{d1Id}/actions/close", token, new
        {
            opinion = "取消本次发货"
        }));
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeRes.Content.ReadAsStringAsync());

        // 6. 可发恢复为 100 - 0 + 0 - 40 = 60 -> 建 D3（60）通过
        var (d3Id, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 60m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, d3Id);

        // 7. 开启 doc.allow_over_issue = true 后允许超订单数量发货
        await SetParamAsync(client, token, SalesParamKeys.AllowOverIssue, ParamScopeTypes.Material, fx.MaterialId, "true");
        var (d4Id, _) = await CreateDocAsync(client, token, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = orderId,
                    source_line_id = orderLineId
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, d4Id);
        var execD4Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{d4Id}/actions/execute", token, new { }));
        execD4Res.StatusCode.Should().Be(HttpStatusCode.OK, await execD4Res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeliveryAuditWarnsWithoutDeducting_CompetingDeliveriesSecondFails422_AndAutoAuditOneStepShips()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 50m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 订单 100，在库仅 50
        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 100m);

        // 2. 两张发货单各 40（总未执行 80 <= 100，未超订单）均审核通过：审核仅提示当前可用 50，不扣库存
        var (d1Id, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 40m);
        var auditD1Res = await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, d1Id);
        auditD1Res.Headers.TryGetValues(DocumentSystemPageWriter.WarningsHeaderName, out var d1WarnHeaders).Should().BeTrue();
        var d1Warnings = JsonSerializer.Deserialize<string[]>(string.Join("", d1WarnHeaders!), JsonOptions) ?? [];
        string.Join(";", d1Warnings).Should().Contain("当前可用 50");

        var (d2Id, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 40m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, d2Id);

        var balAfterAudit = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        balAfterAudit.Should().ContainSingle();
        balAfterAudit[0].GetProperty("onHand").GetDecimal().Should().Be(50m);
        balAfterAudit[0].GetProperty("available").GetDecimal().Should().Be(50m);

        // 3. 执行 D1（40）成功，库存降为 10
        var execD1Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{d1Id}/actions/execute", token, new { }));
        execD1Res.StatusCode.Should().Be(HttpStatusCode.OK, await execD1Res.Content.ReadAsStringAsync());

        var balAfterD1 = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        balAfterD1[0].GetProperty("onHand").GetDecimal().Should().Be(10m);

        // 4. 争抢库存：执行 D2（40）因可用不足整单 422 失败，库存保持 10，D2 executed_qty 保持 0
        var execD2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{d2Id}/actions/execute", token, new { }));
        execD2Res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await execD2Res.Content.ReadAsStringAsync());

        var balAfterD2Fail = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        balAfterD2Fail[0].GetProperty("onHand").GetDecimal().Should().Be(10m);

        var d2Detail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{d2Id}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        d2Detail.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(0m);

        // 5. 关闭未执行的 D2 以释放占用，启用 doc.auto_audit 一步直发剩余 10
        var closeD2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{SalesDocTypes.Delivery}/{d2Id}/actions/close", token, new
        {
            opinion = "库存不足改单"
        }));
        closeD2.StatusCode.Should().Be(HttpStatusCode.OK, await closeD2.Content.ReadAsStringAsync());

        await SetParamAsync(client, token, SalesParamKeys.DocAutoAudit, ParamScopeTypes.Warehouse, fx.WarehouseId, "true");

        var (d3Id, d3Data) = await CreateDocAsync(client, token, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = orderId,
                    source_line_id = orderLineId
                }
            }
        });
        d3Data.GetProperty("docStatus").GetInt32().Should().Be(2);
        d3Data.GetProperty("progress").GetInt32().Should().Be(2);
        d3Data.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(10m);

        var balAfterAutoAudit = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        balAfterAutoAudit[0].GetProperty("onHand").GetDecimal().Should().Be(0m);

        var orderAfterAutoAudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        orderAfterAutoAudit.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(50m);
        d3Id.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task OrderAutoClose_AndUnexecuteDelivery_RestoresOrderToAuditedAndReversesStock()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 50m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 50m);
        var (deliveryId, _) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 50m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, deliveryId);

        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/actions/execute", token, new { }));
        execRes.StatusCode.Should().Be(HttpStatusCode.OK, await execRes.Content.ReadAsStringAsync());

        // 订单全部完成 -> 自动关闭（docStatus=3, auto_closed=true, progress=2）
        var orderAfterExec = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        orderAfterExec.GetProperty("docStatus").GetInt32().Should().Be(3);
        orderAfterExec.GetProperty("progress").GetInt32().Should().Be(2);
        orderAfterExec.GetProperty("auto_closed").GetBoolean().Should().BeTrue();
        orderAfterExec.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(50m);

        // 反执行发货单 -> 库存冲回 50，订单恢复为 Audited(2) 且 auto_closed=false
        var unexecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/actions/unexecute", token, new { }));
        unexecRes.StatusCode.Should().Be(HttpStatusCode.OK, await unexecRes.Content.ReadAsStringAsync());

        var balAfterUnexec = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        balAfterUnexec[0].GetProperty("onHand").GetDecimal().Should().Be(50m);

        var orderAfterUnexec = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        orderAfterUnexec.GetProperty("docStatus").GetInt32().Should().Be(2);
        orderAfterUnexec.GetProperty("progress").GetInt32().Should().Be(0);
        orderAfterUnexec.GetProperty("auto_closed").GetBoolean().Should().BeFalse();
        orderAfterUnexec.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task SalesReturn_NoSourcePermission_AndReturnableLimit_WorksAndReverses()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 100m);
        using var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 1. 建订单 100，发货 60 并执行（库存 100 -> 40）
        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token: adminToken, fx, 100m);
        var (deliveryId, deliveryLineId) = await ConvertOrderToDeliveryAsync(client, adminToken, orderId, orderLineId, 60m);
        await ConfirmAndAuditAsync(client, adminToken, SalesDocTypes.Delivery, deliveryId);
        var execDlvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/actions/execute", adminToken, new { }));
        execDlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await execDlvRes.Content.ReadAsStringAsync());

        // 2. 无源退货审核：无 lc:sal_return:action:audit_no_source 返回 403，有权限用户放行
        var noPermAccount = await CreateReturnAuditUserAsync(app, fx.TenantId, fx.OrgId, includeNoSourcePerm: false);
        var noPermToken = await LoginAsync(client, noPermAccount, "Test@12345");

        var (noSrcRetId, _) = await CreateDocAsync(client, noPermToken, SalesDocTypes.Return, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            return_reason = "无源销售退货测试",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", noPermToken, new { ids = new[] { noSrcRetId }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());

        var forbiddenAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", noPermToken, new { ids = new[] { noSrcRetId }, to = 2 }));
        forbiddenAuditRes.StatusCode.Should().Be(HttpStatusCode.Forbidden, await forbiddenAuditRes.Content.ReadAsStringAsync());

        // 具备 lc:sal_return:action:audit_no_source 权限的用户可审核放行
        var withPermAccount = await CreateReturnAuditUserAsync(app, fx.TenantId, fx.OrgId, includeNoSourcePerm: true);
        var withPermToken = await LoginAsync(client, withPermAccount, "Test@12345");
        var allowedAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", withPermToken, new { ids = new[] { noSrcRetId }, to = 2 }));
        allowedAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await allowedAuditRes.Content.ReadAsStringAsync());

        // 3. 有源退货关联非 sal_delivery 来源（如 sal_order）-> 422 拦截
        var missingSrcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}", adminToken, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = orderId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = orderLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        missingSrcRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await missingSrcRes.Content.ReadAsStringAsync());

        // 4. 拉单转退货单 R1（25）并审核（未执行）-> 再尝试建 R2（40）因可退 = 60 - 0 - 25 = 35 < 40 被 422 拦截
        var convRetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/convert", adminToken, new
        {
            transitionRule = "sal_delivery_to_return",
            selectedLines = new[] { new { sourceId = deliveryId, sourceLineId = deliveryLineId, qty = 25m } }
        }));
        convRetRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRetRes.Content.ReadAsStringAsync());
        var r1Id = ReadLong((await convRetRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, adminToken, SalesDocTypes.Return, r1Id);

        var overRetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}", adminToken, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 40m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        overRetRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overRetRes.Content.ReadAsStringAsync());

        // 5. 执行 R1（25）-> 回写发货单与订单 returned_qty = 25，库存恢复 40 -> 65，订单可发 = 100 - 60 + 25 = 65
        var execR1Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/{r1Id}/actions/execute", adminToken, new { }));
        execR1Res.StatusCode.Should().Be(HttpStatusCode.OK, await execR1Res.Content.ReadAsStringAsync());

        var balAfterR1 = await GetBalancesAsync(client, adminToken, fx.MaterialId, fx.WarehouseId);
        balAfterR1[0].GetProperty("onHand").GetDecimal().Should().Be(65m);

        var dlvAfterR1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        dlvAfterR1.GetProperty("lines")[0].GetProperty("returned_qty").GetDecimal().Should().Be(25m);

        var ordAfterR1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ordAfterR1.GetProperty("lines")[0].GetProperty("returned_qty").GetDecimal().Should().Be(25m);

        // 6. 反执行 R1 -> 冲销库存回 40，发货单与订单 returned_qty 冲回 0
        var unexecR1Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/{r1Id}/actions/unexecute", adminToken, new { }));
        unexecR1Res.StatusCode.Should().Be(HttpStatusCode.OK, await unexecR1Res.Content.ReadAsStringAsync());

        var balAfterUnexecR1 = await GetBalancesAsync(client, adminToken, fx.MaterialId, fx.WarehouseId);
        balAfterUnexecR1[0].GetProperty("onHand").GetDecimal().Should().Be(40m);

        var dlvAfterUnexecR1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        dlvAfterUnexecR1.GetProperty("lines")[0].GetProperty("returned_qty").GetDecimal().Should().Be(0m);

        var ordAfterUnexecR1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ordAfterUnexecR1.GetProperty("lines")[0].GetProperty("returned_qty").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task SalesReturn_ListPage_ProjectsNoSourceFlag_AndSupportsNoSourceFilter()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 100m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 无源退货单（显式 no_source=true）
        var (noSrcId, _) = await CreateDocAsync(client, token, SalesDocTypes.Return, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            return_reason = "无源退货徽标列表投影测试",
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        // 2. 有源退货单（订单 -> 发货 -> 拉单退货）
        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 10m);
        var (deliveryId, deliveryLineId) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 10m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, deliveryId);
        var execDlvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/actions/execute", token, new { }));
        execDlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await execDlvRes.Content.ReadAsStringAsync());
        var convRetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/convert", token, new
        {
            transitionRule = "sal_delivery_to_return",
            selectedLines = new[] { new { sourceId = deliveryId, sourceLineId = deliveryLineId, qty = 3m } }
        }));
        convRetRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRetRes.Content.ReadAsStringAsync());
        var srcRetId = ReadLong((await convRetRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));

        // 3. 列表投影：无源行 noSource=true，有源行 noSource=false（徽标数据源）
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/page", token, new { page = 1, pageSize = 50 }));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageRes.Content.ReadAsStringAsync());
        var items = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");

        var noSrcRow = items.EnumerateArray().FirstOrDefault(r => ReadLong(r.GetProperty("id")) == noSrcId);
        var srcRow = items.EnumerateArray().FirstOrDefault(r => ReadLong(r.GetProperty("id")) == srcRetId);
        noSrcRow.ValueKind.Should().NotBe(JsonValueKind.Undefined, "无源退货单应出现在列表中");
        srcRow.ValueKind.Should().NotBe(JsonValueKind.Undefined, "有源退货单应出现在列表中");
        noSrcRow.TryGetProperty("noSource", out var noSrcFlag).Should().BeTrue("列表行必须投影 noSource 字段以供徽标展示");
        noSrcFlag.GetBoolean().Should().BeTrue("无源退货单 noSource 应为 true");
        srcRow.TryGetProperty("noSource", out var srcFlag).Should().BeTrue("列表行必须投影 noSource 字段");
        srcFlag.GetBoolean().Should().BeFalse("有源退货单 noSource 应为 false");

        // 4. noSource eq true 过滤：仅命中无源单
        var filterTrueRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/page", token, new
        {
            page = 1,
            pageSize = 50,
            conditions = new[] { new { field = "noSource", op = "eq", value = true } }
        }));
        filterTrueRes.StatusCode.Should().Be(HttpStatusCode.OK, await filterTrueRes.Content.ReadAsStringAsync());
        var trueItems = (await filterTrueRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        var trueIds = trueItems.EnumerateArray().Select(r => ReadLong(r.GetProperty("id"))).ToList();
        trueIds.Should().Contain(noSrcId, "noSource=true 过滤应命中无源退货单");
        trueIds.Should().NotContain(srcRetId, "noSource=true 过滤不应命中有源退货单");

        // 5. noSource eq false 过滤：排除无源单
        var filterFalseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/page", token, new
        {
            page = 1,
            pageSize = 50,
            conditions = new[] { new { field = "noSource", op = "eq", value = false } }
        }));
        filterFalseRes.StatusCode.Should().Be(HttpStatusCode.OK, await filterFalseRes.Content.ReadAsStringAsync());
        var falseItems = (await filterFalseRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        var falseIds = falseItems.EnumerateArray().Select(r => ReadLong(r.GetProperty("id"))).ToList();
        falseIds.Should().NotContain(noSrcId, "noSource=false 过滤不应命中无源退货单");
        falseIds.Should().Contain(srcRetId, "noSource=false 过滤应命中有源退货单");
    }

    [Fact]
    public async Task SalesReturn_InspectionModes_QualifiedAvailable_QcUnqualifiedLock_AndDefectiveWarehouse()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 50m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 启用物料级 sales.return_inspect = true
        await SetParamAsync(client, token, SalesParamKeys.ReturnInspect, ParamScopeTypes.Material, fx.MaterialId, "true");

        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 30m);
        var (deliveryId, deliveryLineId) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 30m);
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, deliveryId);
        var execDlvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}/actions/execute", token, new { }));
        execDlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await execDlvRes.Content.ReadAsStringAsync());
        // 主仓库存此时为 50 - 30 = 20

        // 2. 创建退货单 R1（10）：pending 结论审核应 422 拦截
        var (r1Id, r1Data) = await CreateDocAsync(client, token, SalesDocTypes.Return, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    qualified_qty = 6m,
                    unqualified_qty = 4m,
                    inspect_conclusion = SalesReturnInspectConclusions.Pending,
                    unqualified_mode = SalesReturnUnqualifiedModes.Lock,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var r1LineId = ReadLong(r1Data.GetProperty("lines")[0].GetProperty("id"));
        var r1Ver = r1Data.GetProperty("version").GetInt32();

        var cR1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 1 }));
        cR1.StatusCode.Should().Be(HttpStatusCode.OK);
        var pendingAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 2 }));
        pendingAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await pendingAuditRes.Content.ReadAsStringAsync());

        // 退回草稿后更新为 qualified=6 + unqualified=3 != 10 -> 审核仍 422
        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 0 }));
        var updMismatchRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{SalesDocTypes.Return}/{r1Id}", token, new
        {
            version = r1Ver + 2,
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            inspect_required = false,
            no_source = false,
            lines = new[]
            {
                new
                {
                    id = r1LineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    qualified_qty = 6m,
                    unqualified_qty = 3m,
                    inspect_conclusion = SalesReturnInspectConclusions.PartialQualified,
                    unqualified_mode = SalesReturnUnqualifiedModes.Lock,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        updMismatchRes.StatusCode.Should().Be(HttpStatusCode.OK, await updMismatchRes.Content.ReadAsStringAsync());
        var r1AfterMismatch = JsonSerializer.Deserialize<JsonElement>(await updMismatchRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        r1Ver = r1AfterMismatch.GetProperty("version").GetInt32();
        r1LineId = ReadLong(r1AfterMismatch.GetProperty("lines")[0].GetProperty("id"));

        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 1 }));
        var mismatchAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 2 }));
        mismatchAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await mismatchAuditRes.Content.ReadAsStringAsync());

        // 修正为 qualified=6, unqualified=4, mode=lock -> 审核并执行
        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r1Id }, to = 0 }));
        var updValidRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{SalesDocTypes.Return}/{r1Id}", token, new
        {
            version = r1Ver + 2,
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            inspect_required = false,
            no_source = false,
            lines = new[]
            {
                new
                {
                    id = r1LineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    qualified_qty = 6m,
                    unqualified_qty = 4m,
                    inspect_conclusion = SalesReturnInspectConclusions.PartialQualified,
                    unqualified_mode = SalesReturnUnqualifiedModes.Lock,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        updValidRes.StatusCode.Should().Be(HttpStatusCode.OK, await updValidRes.Content.ReadAsStringAsync());

        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Return, r1Id);
        var execR1Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/{r1Id}/actions/execute", token, new { }));
        execR1Res.StatusCode.Should().Be(HttpStatusCode.OK, await execR1Res.Content.ReadAsStringAsync());

        // 验证主仓：OnHand = 20 + 10 = 30，Available = 20 + 6 = 26，Locked = 4（qc_unqualified）
        var normalBal = await GetBalancesAsync(client, token, fx.MaterialId, fx.WarehouseId);
        normalBal.Should().ContainSingle();
        normalBal[0].GetProperty("onHand").GetDecimal().Should().Be(30m);
        normalBal[0].GetProperty("available").GetDecimal().Should().Be(26m);
        normalBal[0].GetProperty("locked").GetDecimal().Should().Be(4m);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var qcLock = await db.Queryable<InvLock>()
                    .Where(l => l.SourcePage == SalesDocTypes.Return && l.SourceId == r1Id && !l.IsDeleted)
                    .FirstAsync();
                qcLock.Should().NotBeNull();
                qcLock.Reason.Should().Be(InventoryLockReasons.QcUnqualified);
                qcLock.Qty.Should().Be(4m);
                qcLock.Status.Should().Be(InventoryLockStatuses.Active);
            }
        }

        // 3. 创建退货单 R2（5）：defective_warehouse 未填目标仓位应 422 拦截
        var (r2Id, r2Data) = await CreateDocAsync(client, token, SalesDocTypes.Return, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    qualified_qty = 0m,
                    unqualified_qty = 5m,
                    inspect_conclusion = SalesReturnInspectConclusions.Unqualified,
                    unqualified_mode = SalesReturnUnqualifiedModes.DefectiveWarehouse,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var r2LineId = ReadLong(r2Data.GetProperty("lines")[0].GetProperty("id"));
        var r2Ver = r2Data.GetProperty("version").GetInt32();

        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r2Id }, to = 1 }));
        var missingDefLocAudit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r2Id }, to = 2 }));
        missingDefLocAudit.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await missingDefLocAudit.Content.ReadAsStringAsync());

        // 补齐不良品仓与库位 -> 审核并执行 -> 不良品仓增加可用库存 5（Locked=0）
        await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/status", token, new { ids = new[] { r2Id }, to = 0 }));
        var updR2Res = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{SalesDocTypes.Return}/{r2Id}", token, new
        {
            version = r2Ver + 2,
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            inspect_required = false,
            no_source = false,
            lines = new[]
            {
                new
                {
                    id = r2LineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    qualified_qty = 0m,
                    unqualified_qty = 5m,
                    inspect_conclusion = SalesReturnInspectConclusions.Unqualified,
                    unqualified_mode = SalesReturnUnqualifiedModes.DefectiveWarehouse,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    to_warehouse_id = fx.DefectiveWarehouseId.ToString(CultureInfo.InvariantCulture),
                    to_location_id = fx.DefectiveLocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Delivery,
                    source_id = deliveryId,
                    source_line_id = deliveryLineId,
                    delivery_line_id = deliveryLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        updR2Res.StatusCode.Should().Be(HttpStatusCode.OK, await updR2Res.Content.ReadAsStringAsync());

        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Return, r2Id);
        var execR2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Return}/{r2Id}/actions/execute", token, new { }));
        execR2Res.StatusCode.Should().Be(HttpStatusCode.OK, await execR2Res.Content.ReadAsStringAsync());

        var defectiveBal = await GetBalancesAsync(client, token, fx.MaterialId, fx.DefectiveWarehouseId);
        defectiveBal.Should().ContainSingle();
        defectiveBal[0].GetProperty("onHand").GetDecimal().Should().Be(5m);
        defectiveBal[0].GetProperty("available").GetDecimal().Should().Be(5m);
        defectiveBal[0].GetProperty("locked").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task SalesDelivery_EditQtyAfterConvert_ShouldPreserveLineIdAndTraceLinks()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 20m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 新建并审核 sal_order (qty=2)，按 sal_order_to_delivery 下推生成 sal_delivery
        var (orderId, orderLineId) = await CreateAndAuditOrderAsync(client, token, fx, 2m);
        var (deliveryId, deliveryLineId) = await ConvertOrderToDeliveryAsync(client, token, orderId, orderLineId, 2m);

        var detailBeforeRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}", token));
        detailBeforeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var detailBefore = (await detailBeforeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        // 2. 编辑发货单明细数量从 2 改为 1 并保存
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{SalesDocTypes.Delivery}/{deliveryId}", token, new
        {
            version = detailBefore.GetProperty("version").GetInt32(),
            doc_no = detailBefore.GetProperty("doc_no").GetString(),
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            auto_audit = false,
            lines = new[]
            {
                new
                {
                    id = deliveryLineId.ToString(CultureInfo.InvariantCulture),
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 1m,
                    unit_price = 0m,
                    amount = 0m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = orderId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = orderLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        var updatedDelivery = (await updRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ReadLong(updatedDelivery.GetProperty("lines")[0].GetProperty("id")).Should().Be(deliveryLineId, "编辑明细不应重建行主键 ID");

        // 3. 验证 sal_order 上下游追溯仍完整保留 sal_delivery 且数量更新为 1
        var traceRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Order}/{orderId}/trace", token));
        traceRes.StatusCode.Should().Be(HttpStatusCode.OK, await traceRes.Content.ReadAsStringAsync());
        var traceData = (await traceRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        traceData.GetProperty("nodes").EnumerateArray().Should().Contain(n =>
            n.GetProperty("pageCode").GetString() == SalesDocTypes.Delivery
            && ReadLong(n.GetProperty("recordId")) == deliveryId
            && n.GetProperty("qty").GetDecimal() == 1m);
    }

    [Fact]
    public async Task SalesOrder_AutoComputeLineAmountAndHeaderTotalAmount_ShouldWork()
    {
        using var app = new SalesAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app, initialStockQty: 20m);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var (_, orderData) = await CreateDocAsync(client, token, SalesDocTypes.Order, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 3m,
                    unit_price = 40m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        orderData.GetProperty("lines")[0].GetProperty("amount").GetDecimal().Should().Be(120m);
        orderData.GetProperty("total_amount").GetDecimal().Should().Be(120m);
    }

    private static async Task<string> CreateReturnAuditUserAsync(
        SalesAppFactory app,
        long tenantId,
        long orgId,
        bool includeNoSourcePerm)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;
        var account = $"sal_ret_{Guid.NewGuid():N}"[..16];

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = $"sal_role_{Guid.NewGuid():N}"[..18],
                Name = includeNoSourcePerm ? "销售退货审核员（含无源）" : "销售退货审核员（无无源）",
                DataScope = DataScopeType.All,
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
                Name = "销售退货员",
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

            var allowedPerms = new List<string>
            {
                $"lc:{SalesDocTypes.Return}:select",
                $"lc:{SalesDocTypes.Return}:create",
                $"lc:{SalesDocTypes.Return}:update",
                $"lc:{SalesDocTypes.Return}:audit"
            };
            if (includeNoSourcePerm)
            {
                allowedPerms.Add(SalesPermissions.ReturnAuditNoSource);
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
        }

        return account;
    }
}
