using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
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
/// WP10 采购收发存与 IQC 集成测试（WebApplicationFactory 全链路验证）。
/// </summary>
public sealed class PurchaseReceivingIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class PurchaseAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public PurchaseAppFactory()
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
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            PurchaseSchemaMigrator.InitializeTables(db);
            await PurchaseSeeder.SeedAsync(db);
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

    private sealed record PurchaseTestFixture(
        long TenantId,
        long OrgId,
        long SupplierId,
        long WarehouseId,
        long LocationId,
        long UomId,
        long ExemptMaterialId,
        long StrictMaterialId,
        long InspectItemId,
        string StrictBarcodeCode);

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

    private static async Task<PurchaseTestFixture> SeedTestMasterDataAsync(PurchaseAppFactory app)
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

            var supplier = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"SUP-{Guid.NewGuid():N}"[..16],
                Name = "测试采购供应商",
                IsSupplier = true,
                IsCustomer = false,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(supplier).ExecuteCommandAsync();

            var warehouse = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"WH-{Guid.NewGuid():N}"[..16],
                Name = "原材料主仓",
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
                Code = "A01-01",
                Name = "A区01货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(location).ExecuteCommandAsync();

            var matExempt = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"MAT-EX-{Guid.NewGuid():N}"[..18],
                Name = "免检标准件",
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

            var matStrict = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"MAT-ST-{Guid.NewGuid():N}"[..18],
                Name = "严控精密芯片",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = warehouse.Id,
                DefaultLocationId = location.Id,
                InspectMode = MaterialInspectModes.Strict,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matExempt, matStrict }).ExecuteCommandAsync();

            var inspectItem = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"CHK-{Guid.NewGuid():N}"[..16],
                Name = "外观尺寸检验",
                Kind = InspectItemKinds.Count,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(inspectItem).ExecuteCommandAsync();

            var matInspect = new MdMaterialInspect
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                HeaderId = matStrict.Id,
                Sort = 1,
                InspectItemId = inspectItem.Id,
                SamplingMode = MaterialSamplingModes.Fixed,
                SamplingValue = 2m,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(matInspect).ExecuteCommandAsync();

            var barcodeCode = $"BC-PUR-{Guid.NewGuid():N}"[..20];
            var barcode = new BcBarcode
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                Code = barcodeCode,
                Kind = BarcodeKinds.Lot,
                MaterialId = matStrict.Id,
                LotNo = "LOT-ST-001",
                Qty = 10m,
                UomId = uom.Id,
                FlowStatus = BarcodeFlowStatuses.Created,
                ValidStatus = BarcodeValidStatuses.Normal,
                QualityStatus = BarcodeQualityStatuses.Uninspected,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(barcode).ExecuteCommandAsync();

            return new PurchaseTestFixture(
                tenant.Id,
                orgId,
                supplier.Id,
                warehouse.Id,
                location.Id,
                uom.Id,
                matExempt.Id,
                matStrict.Id,
                inspectItem.Id,
                barcodeCode);
        }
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

    private static async Task UnauditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var uRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        uRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} unaudit failed: {await uRes.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task PurchaseSeeder_IsIdempotent_ValidatesConfigs_AndKeepsPermissionMigrationClean()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var definitions = new PurchaseDocTypeProvider()
            .GetDefinitions()
            .ToDictionary(d => d.Code, StringComparer.Ordinal);

        // 1. 全部 7 个 PageConfig 必须通过 PageConfigValidator.Validate + ValidateAgainstSystemSource
        var builtConfigs = PurchaseSeeder.BuildAllPageConfigs();
        builtConfigs.Should().HaveCount(7);
        foreach (var cfg in builtConfigs)
        {
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, new DocumentSystemPageSource(definitions[cfg.Basic.Code])))
                .ToList();
            errors.Should().BeEmpty($"页面 {cfg.Basic.Code} 不应存在任何配置或系统源校验错误");
        }

        // 2. 记录首次 Seed 后的数量基线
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

            var permCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null)
                .Select(m => m.PermissionCode!)
                .ToListAsync();
            permCodes.Should().OnlyHaveUniqueItems("SysMenu PermissionCode 不允许重复");
            permCodes.Should().Contain(PurchasePermissions.ReturnOverReturn);
            permCodes.Should().Contain(PurchasePermissions.ReturnAuditNoSource);
            permCodes.Should().Contain("lc:pur_return:other");
        }

        // 3. 连续二次执行 PurchaseSeeder.SeedAsync + PermissionActionMigrator + DatabaseSeeder.SeedAsync
        await PurchaseSeeder.SeedAsync(db);
        await PermissionActionMigrator.MigrateAsync(db);
        await DatabaseSeeder.SeedAsync(db);
        await PurchaseSeeder.SeedAsync(db);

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
    public async Task P1_OrderToReceipt_WebLowCodeFlow_UpdatesInventoryAndReversesOnUnaudit()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. POST /api/v1/lc/pur_order 建单（50 个免检物料）-> 确认 -> 审核
        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var orderLineId = long.Parse(orderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);

        // 2. 通过 pur_order_to_receipt 拉单候选校验 & convert 下推生成采购入库单（50）
        var pullRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates", token, new
        {
            ruleCode = "pur_order_to_receipt"
        }));
        pullRes.StatusCode.Should().Be(HttpStatusCode.OK, await pullRes.Content.ReadAsStringAsync());
        var pullJson = await pullRes.Content.ReadFromJsonAsync<JsonElement>();
        var pullItem = pullJson.GetProperty("data").GetProperty("items").EnumerateArray()
            .First(x => ReadLong(x.GetProperty("sourceId")) == orderId);
        pullItem.GetProperty("effectiveRemaining").GetDecimal().Should().Be(50m);
        pullItem.GetProperty("sourceFieldTitles").GetProperty("material_id").GetString().Should().NotBeNullOrWhiteSpace();
        pullItem.GetProperty("sourceLineLabels").GetProperty("material_id").GetString().Should().NotBeNullOrWhiteSpace();

        var convertRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_receipt",
            selectedLines = new[]
            {
                new { sourceId = orderId, sourceLineId = orderLineId, qty = 50m }
            }
        }));
        var convertRaw = await convertRes.Content.ReadAsStringAsync();
        convertRes.StatusCode.Should().Be(HttpStatusCode.OK, $"convert failed: {convertRaw}");
        var receiptId = ReadLong(JsonSerializer.Deserialize<JsonElement>(convertRaw, JsonOptions)
            .GetProperty("data").GetProperty("targetId"));

        // 3. 确认 -> 审核 pur_receipt
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        // 4. 验证库存余额 = 50，可用 = 50，流水 = purchase_inbound
        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ExemptMaterialId}", token));
        balRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var balItems = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems.Should().ContainSingle();
        balItems[0].GetProperty("onHand").GetDecimal().Should().Be(50m);
        balItems[0].GetProperty("available").GetDecimal().Should().Be(50m);

        var ledgerRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/ledger?materialId={fx.ExemptMaterialId}", token));
        ledgerRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ledgerItems = (await ledgerRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        ledgerItems.Should().ContainSingle();
        ledgerItems[0].GetProperty("changeType").GetString().Should().Be(InventoryChangeTypes.PurchaseInbound);
        ledgerItems[0].GetProperty("qty").GetDecimal().Should().Be(50m);

        // 5. 验证原 pur_order 已精准回写 executed_qty=50（无翻倍）并自动变为 Executed (2) + Closed (3)
        var orderAfterAudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        orderAfterAudit.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(50m);
        orderAfterAudit.GetProperty("progress").GetInt32().Should().Be(2);
        orderAfterAudit.GetProperty("docStatus").GetInt32().Should().Be(3);

        // 6. 反审核 pur_receipt -> 验证库存冲回为 0，原订单恢复为 Audited (2) 且 executed_qty=0
        await UnauditAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        var balAfterUnaudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ExemptMaterialId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balAfterUnaudit.Should().ContainSingle();
        balAfterUnaudit[0].GetProperty("onHand").GetDecimal().Should().Be(0m);
        balAfterUnaudit[0].GetProperty("available").GetDecimal().Should().Be(0m);

        var orderAfterUnaudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        orderAfterUnaudit.GetProperty("docStatus").GetInt32().Should().Be(2);
        orderAfterUnaudit.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task StrictMaterial_P1Blocked_And_P5_OrderReceiveIqcReceipt_WorksAndReverses()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 严控物料直接通过 /api/v1/lc/pur_receipt 入库应返回 422
        var blockedRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}", token, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-ST-001"
                }
            }
        }));
        blockedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedRes.Content.ReadAsStringAsync());

        // 严控物料走 P2（订单 -> 送货单 -> 采购入库）也必须在最终入库前拦截
        var (p2OrderId, p2OrderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-ST-P2"
                }
            }
        });
        var p2OrderLineId = long.Parse(p2OrderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, p2OrderId);

        var p2DeliveryConvertRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{p2OrderId}/convert", token, new
        {
            transitionRule = "pur_order_to_delivery",
            selectedLines = new[] { new { sourceId = p2OrderId, sourceLineId = p2OrderLineId, qty = 2m } }
        }));
        p2DeliveryConvertRes.StatusCode.Should().Be(HttpStatusCode.OK, await p2DeliveryConvertRes.Content.ReadAsStringAsync());
        var p2DeliveryId = ReadLong((await p2DeliveryConvertRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));
        var p2DeliveryDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/{p2DeliveryId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var p2DeliveryLineId = long.Parse(p2DeliveryDetail.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Delivery, p2DeliveryId);

        var p2BlockedRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/{p2DeliveryId}/convert", token, new
        {
            transitionRule = "pur_delivery_to_receipt",
            selectedLines = new[] { new { sourceId = p2DeliveryId, sourceLineId = p2DeliveryLineId, qty = 2m } }
        }));
        p2BlockedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await p2BlockedRes.Content.ReadAsStringAsync());

        // 2. P5 链路：pur_order(10) -> 确认 -> 审核 -> 下推 pur_receive -> 暂收审核
        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-ST-001"
                }
            }
        });
        var orderLineId = long.Parse(orderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);

        var toReceiveRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty = 10m } }
        }));
        toReceiveRes.StatusCode.Should().Be(HttpStatusCode.OK, await toReceiveRes.Content.ReadAsStringAsync());
        var receiveId = ReadLong((await toReceiveRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));

        var receiveDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Receive}/{receiveId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var receiveLineId = long.Parse(receiveDetail.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 扫码校验并绑定条码记录到暂收单，再确认审核
        var scanRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{PurchaseDocTypes.Receive}/scan", token, new
        {
            scanValue = fx.StrictBarcodeCode,
            documentId = receiveId,
            lineId = receiveLineId
        }));
        scanRes.StatusCode.Should().Be(HttpStatusCode.OK, await scanRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var now = DateTime.UtcNow;
                await db.Insertable(new WmsPurReceiveBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = receiveId,
                    LineId = receiveLineId,
                    Sort = 1,
                    BarcodeCode = fx.StrictBarcodeCode,
                    Qty = 10m,
                    LotNo = "LOT-ST-001",
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocationId,
                    Action = BarcodePostingActions.Receive,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        // 验证暂收审核不动库存、条码转 received、自动生成 pur_iqc 草稿并带出检验项目
        var balDuringReceive = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.StrictMaterialId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balDuringReceive.Should().BeEmpty();

        long iqcId, iqcLineId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bc = await db.Queryable<BcBarcode>().Where(b => b.Code == fx.StrictBarcodeCode && !b.IsDeleted).FirstAsync();
                bc.FlowStatus.Should().Be(BarcodeFlowStatuses.Received);

                var iqcHdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == receiveId && !h.IsDeleted).FirstAsync();
                iqcHdr.Should().NotBeNull();
                iqcHdr.DocStatus.Should().Be(0);
                iqcId = iqcHdr.Id;

                var iqcLine = await db.Queryable<WmsPurIqcLine>().Where(l => l.HeaderId == iqcId && !l.IsDeleted).FirstAsync();
                iqcLine.Should().NotBeNull();
                iqcLineId = iqcLine.Id;

                var iqcItems = await db.Queryable<WmsPurIqcItem>().Where(i => i.HeaderId == iqcId && !i.IsDeleted).ToListAsync();
                iqcItems.Should().ContainSingle(i => i.InspectItemId == fx.InspectItemId);
            }
        }

        // 3. 录入 pur_iqc 合格 8、不合格 2 并审核
        var iqcDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var iqcVer = iqcDetail.GetProperty("version").GetInt32();
        var iqcLineDetail = iqcDetail.GetProperty("lines")[0];

        var updIqcRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            version = iqcVer,
            doc_no = iqcDetail.GetProperty("doc_no").GetString(),
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_id = iqcDetail.GetProperty("receive_id").GetString(),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.PartialQualified,
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = iqcLineDetail.GetProperty("receive_id").GetString(),
                    receive_line_id = iqcLineDetail.GetProperty("receive_line_id").GetString(),
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    inspect_qty = 10m,
                    recheck_count = 0,
                    qualified_qty = 8m,
                    unqualified_qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-ST-001",
                    defect_desc = "外观划伤"
                }
            }
        }));
        var updIqcRaw = await updIqcRes.Content.ReadAsStringAsync();
        updIqcRes.StatusCode.Should().Be(HttpStatusCode.OK, updIqcRaw);
        iqcLineId = ReadLong(JsonSerializer.Deserialize<JsonElement>(updIqcRaw, JsonOptions)
            .GetProperty("data").GetProperty("lines")[0].GetProperty("id"));

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 验证暂收行同步质量数
        var recvAfterIqc = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Receive}/{receiveId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        recvAfterIqc.GetProperty("lines")[0].GetProperty("qualified_qty").GetDecimal().Should().Be(8m);
        recvAfterIqc.GetProperty("lines")[0].GetProperty("unqualified_qty").GetDecimal().Should().Be(2m);

        // 4. 尝试超合格数转入库 9 -> 422 拦截
        var overConvertRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}/convert", token, new
        {
            transitionRule = "pur_iqc_to_receipt",
            selectedLines = new[] { new { sourceId = iqcId, sourceLineId = iqcLineId, qty = 9m } }
        }));
        overConvertRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overConvertRes.Content.ReadAsStringAsync());

        // 5. 拉单转 pur_receipt 合格 8 -> 确认审核 -> 校验库存加 8 -> 反审核冲回
        var okConvertRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}/convert", token, new
        {
            transitionRule = "pur_iqc_to_receipt",
            selectedLines = new[] { new { sourceId = iqcId, sourceLineId = iqcLineId, qty = 8m } }
        }));
        okConvertRes.StatusCode.Should().Be(HttpStatusCode.OK, await okConvertRes.Content.ReadAsStringAsync());
        var receiptId = ReadLong((await okConvertRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        var balAfterIqcIn = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.StrictMaterialId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balAfterIqcIn.Should().ContainSingle();
        // 合格入库 8 + 不合格自动质量冻结 2 => 在库 10，锁定 2，可用 8
        balAfterIqcIn[0].GetProperty("onHand").GetDecimal().Should().Be(10m);
        balAfterIqcIn[0].GetProperty("locked").GetDecimal().Should().Be(2m);
        balAfterIqcIn[0].GetProperty("available").GetDecimal().Should().Be(8m);

        await UnauditAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        var balAfterUnaudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.StrictMaterialId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        // 合格入库 8 已冲回，不合格 2 仍锁定在质量冻结区（可用为 0）
        balAfterUnaudit[0].GetProperty("onHand").GetDecimal().Should().Be(2m);
        balAfterUnaudit[0].GetProperty("locked").GetDecimal().Should().Be(2m);
        balAfterUnaudit[0].GetProperty("available").GetDecimal().Should().Be(0m);
    }

    [Fact]
    public async Task P2P3P4_ReceivePaths_ShouldEnforceLineLimits_AndPostInventory()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        async Task<(long OrderId, long OrderLineId)> CreateAuditedOrderAsync(decimal qty)
        {
            var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
            {
                partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                order_date = DateTime.UtcNow.ToString("O"),
                lines = new[]
                {
                    new
                    {
                        material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                    }
                }
            });
            var orderLineId = long.Parse(orderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
            await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);
            return (orderId, orderLineId);
        }

        async Task<long> ConvertAsync(long sourceId, long sourceLineId, decimal qty, string ruleCode, bool expectSuccess = true)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{sourceId}/convert", token, new
            {
                transitionRule = ruleCode,
                selectedLines = new[] { new { sourceId, sourceLineId, qty } }
            }));
            if (expectSuccess)
            {
                res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
                return ReadLong((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
            }

            res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await res.Content.ReadAsStringAsync());
            return 0;
        }

        async Task<long> ConvertFromPageAsync(string sourcePage, long sourceId, long sourceLineId, decimal qty, string ruleCode, bool expectSuccess = true)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{sourcePage}/{sourceId}/convert", token, new
            {
                transitionRule = ruleCode,
                selectedLines = new[] { new { sourceId, sourceLineId, qty } }
            }));
            if (expectSuccess)
            {
                res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
                return ReadLong((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
            }

            res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await res.Content.ReadAsStringAsync());
            return 0;
        }

        async Task<long> FirstLineIdAsync(string pageCode, long id)
        {
            var detail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{pageCode}/{id}", token)))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            return long.Parse(detail.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        }

        async Task<decimal> OnHandAsync()
        {
            var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ExemptMaterialId}", token));
            balRes.StatusCode.Should().Be(HttpStatusCode.OK);
            var items = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
            return items.Count == 0 ? 0m : items.Sum(x => x.GetProperty("onHand").GetDecimal());
        }

        // P2：采购订单 -> 送货单 -> 采购入库；超过送货单行剩余数量必须拒绝
        var (p2OrderId, p2OrderLineId) = await CreateAuditedOrderAsync(20m);
        var p2DeliveryId = await ConvertAsync(p2OrderId, p2OrderLineId, 20m, "pur_order_to_delivery");
        var p2DeliveryLineId = await FirstLineIdAsync(PurchaseDocTypes.Delivery, p2DeliveryId);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Delivery, p2DeliveryId);
        await ConvertFromPageAsync(PurchaseDocTypes.Delivery, p2DeliveryId, p2DeliveryLineId, 21m, "pur_delivery_to_receipt", expectSuccess: false);
        var p2ReceiptId = await ConvertFromPageAsync(PurchaseDocTypes.Delivery, p2DeliveryId, p2DeliveryLineId, 20m, "pur_delivery_to_receipt");
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, p2ReceiptId);
        (await OnHandAsync()).Should().Be(20m);

        // P3：采购订单 -> 送货单 -> 暂收 -> 暂收入库；超过暂收行剩余数量必须拒绝
        var (p3OrderId, p3OrderLineId) = await CreateAuditedOrderAsync(30m);
        var p3DeliveryId = await ConvertAsync(p3OrderId, p3OrderLineId, 30m, "pur_order_to_delivery");
        var p3DeliveryLineId = await FirstLineIdAsync(PurchaseDocTypes.Delivery, p3DeliveryId);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Delivery, p3DeliveryId);
        var p3ReceiveId = await ConvertFromPageAsync(PurchaseDocTypes.Delivery, p3DeliveryId, p3DeliveryLineId, 30m, "pur_delivery_to_receive");
        var p3ReceiveLineId = await FirstLineIdAsync(PurchaseDocTypes.Receive, p3ReceiveId);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, p3ReceiveId);
        await ConvertFromPageAsync(PurchaseDocTypes.Receive, p3ReceiveId, p3ReceiveLineId, 31m, "pur_receive_to_temp_receipt", expectSuccess: false);
        var p3TempReceiptId = await ConvertFromPageAsync(PurchaseDocTypes.Receive, p3ReceiveId, p3ReceiveLineId, 30m, "pur_receive_to_temp_receipt");
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.TempReceipt, p3TempReceiptId);
        (await OnHandAsync()).Should().Be(50m);

        // P4：采购订单 -> 暂收 -> 暂收入库；超过暂收行剩余数量必须拒绝
        var (p4OrderId, p4OrderLineId) = await CreateAuditedOrderAsync(40m);
        var p4ReceiveId = await ConvertAsync(p4OrderId, p4OrderLineId, 40m, "pur_order_to_receive");
        var p4ReceiveLineId = await FirstLineIdAsync(PurchaseDocTypes.Receive, p4ReceiveId);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, p4ReceiveId);
        await ConvertFromPageAsync(PurchaseDocTypes.Receive, p4ReceiveId, p4ReceiveLineId, 41m, "pur_receive_to_temp_receipt", expectSuccess: false);
        var p4TempReceiptId = await ConvertFromPageAsync(PurchaseDocTypes.Receive, p4ReceiveId, p4ReceiveLineId, 40m, "pur_receive_to_temp_receipt");
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.TempReceipt, p4TempReceiptId);
        (await OnHandAsync()).Should().Be(90m);
    }

    [Fact]
    public async Task PurchaseReturn_QcUnqualifiedLock_And_NoSourceAuditRequiresPermission()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 先通过 P1 完成 10 件免检物料采购入库，并加 2 件 qc_unqualified 锁
        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var orderLineId = long.Parse(orderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);

        var convReceiptRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_receipt",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty = 10m } }
        }));
        convReceiptRes.StatusCode.Should().Be(HttpStatusCode.OK, await convReceiptRes.Content.ReadAsStringAsync());
        var receiptId = ReadLong((await convReceiptRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        var receiptDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/{receiptId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var receiptLineId = long.Parse(receiptDetail.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        // 对在库 10 件加 2 件 qc_unqualified 锁（Available=8, Locked=2, OnHand=10）
        var lockRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/locks", token, new
        {
            materialId = fx.ExemptMaterialId,
            warehouseId = fx.WarehouseId,
            locationId = fx.LocationId,
            qty = 2m,
            reason = InventoryLockReasons.QcUnqualified,
            sourcePage = PurchaseDocTypes.Receipt,
            sourceId = receiptId,
            sourceLineId = receiptLineId,
            detailReason = "来料复检不合格锁定"
        }, idempotencyKey: $"lock-qc-{Guid.NewGuid():N}"));
        lockRes.StatusCode.Should().Be(HttpStatusCode.OK, await lockRes.Content.ReadAsStringAsync());

        // 2. 下推新建关联 pur_return（2）并确认审核 -> 审核即过账：动用 qc_unqualified 锁扣减 OnHand(10->8) 与 Locked(2->0)，并回写 returned_qty=2
        var convReturnRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/{receiptId}/convert", token, new
        {
            transitionRule = "pur_receipt_to_return",
            selectedLines = new[] { new { sourceId = receiptId, sourceLineId = receiptLineId, qty = 2m } }
        }));
        convReturnRes.StatusCode.Should().Be(HttpStatusCode.OK, await convReturnRes.Content.ReadAsStringAsync());
        var returnId = ReadLong((await convReturnRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, returnId);

        var balAfterExec = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.ExemptMaterialId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balAfterExec[0].GetProperty("onHand").GetDecimal().Should().Be(8m);
        balAfterExec[0].GetProperty("locked").GetDecimal().Should().Be(0m);
        balAfterExec[0].GetProperty("available").GetDecimal().Should().Be(8m);

        var receiptAfterReturn = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/{receiptId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        receiptAfterReturn.GetProperty("lines")[0].GetProperty("returned_qty").GetDecimal().Should().Be(2m);

        // 4. 无源退货审核无 lc:pur_return:action:audit_no_source 权限应返回 403
        var noPermAccount = await CreateUserWithReturnAuditWithoutNoSourceAsync(app, fx.TenantId, fx.OrgId, fx.WarehouseId);
        var noPermToken = await LoginAsync(client, noPermAccount, "Test@12345");

        var (noSrcRetId, _) = await CreateDocAsync(client, noPermToken, PurchaseDocTypes.Return, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            return_reason = "无源退货权限测试",
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 1m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Return}/status", noPermToken, new { ids = new[] { noSrcRetId }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());

        var noSrcAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Return}/status", noPermToken, new { ids = new[] { noSrcRetId }, to = 2 }));
        noSrcAuditRes.StatusCode.Should().Be(HttpStatusCode.Forbidden, await noSrcAuditRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReceiveLine_TwoExits_And_SharedPool_ShouldEnforceMutualExclusionAndPoolCap()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        async Task<(long OrderId, long OrderLineId)> CreateAuditedOrderAsync(long materialId, decimal qty, string? lotNo = null)
        {
            var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
            {
                partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                order_date = DateTime.UtcNow.ToString("O"),
                lines = new[]
                {
                    new
                    {
                        material_id = materialId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                        lot_no = lotNo
                    }
                }
            });
            var orderLineId = long.Parse(orderData.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
            await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);
            return (orderId, orderLineId);
        }

        async Task<long> ConvertFromAsync(string sourcePage, long sourceId, long sourceLineId, decimal qty, string ruleCode, bool expectSuccess = true)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{sourcePage}/{sourceId}/convert", token, new
            {
                transitionRule = ruleCode,
                selectedLines = new[] { new { sourceId, sourceLineId, qty } }
            }));
            var raw = await res.Content.ReadAsStringAsync();
            if (expectSuccess)
            {
                res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
                return ReadLong(JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data").GetProperty("targetId"));
            }

            res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, raw);
            return 0;
        }

        async Task<long> FirstLineIdAsync(string pageCode, long id)
        {
            var detail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{pageCode}/{id}", token)))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            return long.Parse(detail.GetProperty("lines")[0].GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        }

        async Task<decimal> MaterialOnHandAsync(long materialId)
        {
            var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={materialId}", token));
            balRes.StatusCode.Should().Be(HttpStatusCode.OK);
            var items = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
            return items.Sum(x => x.GetProperty("onHand").GetDecimal());
        }

        // 场景 A：免检暂收行（无 IQC）在暂收入库（pur_temp_receipt）上共享池扣减校验
        var (exemptOrderId, exemptOrderLineId) = await CreateAuditedOrderAsync(fx.ExemptMaterialId, 10m);
        var exemptReceiveId = await ConvertFromAsync(PurchaseDocTypes.Order, exemptOrderId, exemptOrderLineId, 10m, "pur_order_to_receive");
        var exemptReceiveLineId = await FirstLineIdAsync(PurchaseDocTypes.Receive, exemptReceiveId);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, exemptReceiveId);

        // 先拉 6（未审核草稿占用共享池 6，剩余 4）
        var tr1Id = await ConvertFromAsync(PurchaseDocTypes.Receive, exemptReceiveId, exemptReceiveLineId, 6m, "pur_receive_to_temp_receipt");
        // 再拉 5 应被 422 拦截（剩余池仅 4）
        await ConvertFromAsync(PurchaseDocTypes.Receive, exemptReceiveId, exemptReceiveLineId, 5m, "pur_receive_to_temp_receipt", expectSuccess: false);
        // 改为 4 成功，两张均审核后库存 = 10
        var tr2Id = await ConvertFromAsync(PurchaseDocTypes.Receive, exemptReceiveId, exemptReceiveLineId, 4m, "pur_receive_to_temp_receipt");
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.TempReceipt, tr1Id);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.TempReceipt, tr2Id);
        (await MaterialOnHandAsync(fx.ExemptMaterialId)).Should().Be(10m);

        // 场景 B：严控物料暂收审核自动生成 pur_iqc 后，双出口互斥 + 检验入库共享池校验
        var (strictOrderId, strictOrderLineId) = await CreateAuditedOrderAsync(fx.StrictMaterialId, 10m, "LOT-ST-001");
        var strictReceiveId = await ConvertFromAsync(PurchaseDocTypes.Order, strictOrderId, strictOrderLineId, 10m, "pur_order_to_receive");
        var strictReceiveLineId = await FirstLineIdAsync(PurchaseDocTypes.Receive, strictReceiveId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var now = DateTime.UtcNow;
                await db.Insertable(new WmsPurReceiveBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = strictReceiveId,
                    LineId = strictReceiveLineId,
                    Sort = 1,
                    BarcodeCode = fx.StrictBarcodeCode,
                    Qty = 10m,
                    LotNo = "LOT-ST-001",
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocationId,
                    Action = BarcodePostingActions.Receive,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, strictReceiveId);

        // 已有检验单的暂收行禁止走暂收入库（TempReceiptNoIqcGate 422 拦截）
        await ConvertFromAsync(PurchaseDocTypes.Receive, strictReceiveId, strictReceiveLineId, 5m, "pur_receive_to_temp_receipt", expectSuccess: false);

        // 获取自动生成的 IQC 并录入全部合格 10 审核
        long iqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcHdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == strictReceiveId && !h.IsDeleted).FirstAsync();
                iqcHdr.Should().NotBeNull();
                iqcId = iqcHdr!.Id;
            }
        }

        var iqcDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var iqcVer = iqcDetail.GetProperty("version").GetInt32();
        var iqcLineDetail = iqcDetail.GetProperty("lines")[0];
        var iqcLineId = long.Parse(iqcLineDetail.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        var updIqcRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            version = iqcVer,
            doc_no = iqcDetail.GetProperty("doc_no").GetString(),
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_id = iqcDetail.GetProperty("receive_id").GetString(),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.Qualified,
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = iqcLineDetail.GetProperty("receive_id").GetString(),
                    receive_line_id = iqcLineDetail.GetProperty("receive_line_id").GetString(),
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    inspect_qty = 10m,
                    recheck_count = 0,
                    qualified_qty = 10m,
                    unqualified_qty = 0m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-ST-001"
                }
            }
        }));
        updIqcRes.StatusCode.Should().Be(HttpStatusCode.OK, await updIqcRes.Content.ReadAsStringAsync());
        iqcLineId = ReadLong((await updIqcRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 检验入库草稿先占用暂收池 6（剩余 4），再拉 5 应 422 拦截，改拉 4 成功并入库
        var rec1Id = await ConvertFromAsync(PurchaseDocTypes.Iqc, iqcId, iqcLineId, 6m, "pur_iqc_to_receipt");
        await ConvertFromAsync(PurchaseDocTypes.Iqc, iqcId, iqcLineId, 5m, "pur_iqc_to_receipt", expectSuccess: false);
        var rec2Id = await ConvertFromAsync(PurchaseDocTypes.Iqc, iqcId, iqcLineId, 4m, "pur_iqc_to_receipt");
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, rec1Id);
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, rec2Id);
        (await MaterialOnHandAsync(fx.StrictMaterialId)).Should().Be(10m);
    }

    [Fact]
    public async Task PurchaseOrder_AutoComputeLineAmountAndHeaderTotalAmount_ShouldWork()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 4m,
                    unit_price = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                },
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2.5m,
                    unit_price = 20m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        orderData.GetProperty("lines")[0].GetProperty("amount").GetDecimal().Should().Be(200m);
        orderData.GetProperty("lines")[1].GetProperty("amount").GetDecimal().Should().Be(50m);
        orderData.GetProperty("total_amount").GetDecimal().Should().Be(250m);

        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}", token));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = (await detailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        detail.GetProperty("total_amount").GetDecimal().Should().Be(250m);
    }

    [Fact]
    public async Task PurchaseOrder_Audit_ShouldBeBlockedWhenSupplierSuspended_AndAllowedWhenResumed()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        var (orderId, _) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });

        // 确认采购订单
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 1. 暂停供应商准入
        var suspendRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/qms/supplier-quality/partners/{fx.SupplierId}/suspension",
            token,
            new { suspended = true, reason = "来料质量不达标，暂停供货准入" }));
        suspendRes.StatusCode.Should().Be(HttpStatusCode.OK, await suspendRes.Content.ReadAsStringAsync());

        // 2. 采购订单审核应被 422 拦截
        var blockedAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 2 }));
        var blockedRaw = await blockedAuditRes.Content.ReadAsStringAsync();
        blockedAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedRaw);
        JsonSerializer.Deserialize<JsonElement>(blockedRaw, JsonOptions)
            .GetProperty("message").GetString().Should().Contain("暂停准入");

        // 3. 恢复供应商准入后，采购订单审核 200 通过
        var resumeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/qms/supplier-quality/partners/{fx.SupplierId}/suspension",
            token,
            new { suspended = false, reason = "供应商整改验证通过" }));
        resumeRes.StatusCode.Should().Be(HttpStatusCode.OK, await resumeRes.Content.ReadAsStringAsync());

        var passAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/status", token, new { ids = new[] { orderId }, to = 2 }));
        passAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await passAuditRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Iqc_WithUnifiedAqlPlan_ShouldComputeSampleAndItems_DriveSwitchState_AndAutoCreateNcOnFail()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 创建并审核生效针对严控物料与测试供应商的 IQC GB/T 2828.1 AQL 检验方案
        var planCode = $"IQC-PLAN-{Guid.NewGuid():N}"[..16];
        var createPlanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new
        {
            planCode,
            planName = "精密芯片IQC-AQL方案",
            stage = "IQC",
            materialId = fx.StrictMaterialId,
            partnerId = fx.SupplierId,
            samplingMode = "aql",
            inspectionLevel = "II",
            defaultAql = 1.0m,
            items = new object[]
            {
                new
                {
                    seq = 1,
                    inspectItemId = fx.InspectItemId,
                    itemCode = "DIM-01",
                    itemName = "关键厚度尺寸",
                    inspectType = "quantitative",
                    targetValue = "5.00",
                    lowerLimit = 4.95m,
                    upperLimit = 5.05m,
                    unit = "mm",
                    samplingMode = "aql",
                    aql = 1.0m,
                    defectLevel = "major",
                    isMandatory = true
                },
                new
                {
                    seq = 2,
                    itemCode = "VIS-01",
                    itemName = "表面划伤检查",
                    inspectType = "qualitative",
                    samplingMode = "aql",
                    aql = 1.0m,
                    defectLevel = "minor",
                    isMandatory = true
                }
            }
        }));
        var createPlanRaw = await createPlanRes.Content.ReadAsStringAsync();
        createPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, createPlanRaw);
        var planId = ReadLong(JsonSerializer.Deserialize<JsonElement>(createPlanRaw, JsonOptions).GetProperty("data").GetProperty("id"));

        var auditPlanRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token));
        auditPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditPlanRes.Content.ReadAsStringAsync());

        // 计算期望的 GB/T 2828.1 抽样参数（批量 50，水平 II，AQL 1.0）
        var calcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/sampling/calculate", token, new
        {
            planId,
            lotSize = 50m,
            stage = "IQC",
            materialId = fx.StrictMaterialId,
            partnerId = fx.SupplierId
        }));
        calcRes.StatusCode.Should().Be(HttpStatusCode.OK, await calcRes.Content.ReadAsStringAsync());
        var expectedSampling = (await calcRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var expectedSampleQty = expectedSampling.GetProperty("sampleQty").GetDecimal();
        var expectedCodeLetter = expectedSampling.GetProperty("codeLetter").GetString();
        var expectedAc = expectedSampling.GetProperty("ac").GetInt32();
        var expectedRe = expectedSampling.GetProperty("re").GetInt32();
        var expectedSeverity = expectedSampling.GetProperty("severity").GetString();

        // 2. 采购订单 -> 暂收单（50件），暂收审核自动生成 pur_iqc
        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-AQL-01"
                }
            }
        });
        var orderLineId = ReadLong(orderData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);

        var convRcvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty = 50m } }
        }));
        convRcvRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRcvRes.Content.ReadAsStringAsync());
        var receiveId = ReadLong((await convRcvRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        // 3. 验证自动生成的 pur_iqc 带出方案字段、GB/T 2828.1 抽样数/字码/Ac/Re/严格度 及 方案检验项目
        long iqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcHdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == receiveId && !h.IsDeleted).FirstAsync();
                iqcHdr.Should().NotBeNull();
                iqcId = iqcHdr!.Id;

                iqcHdr.InspectPlanId.Should().Be(planId);
                iqcHdr.InspectPlanCode.Should().Be(planCode);
                iqcHdr.InspectPlanVersion.Should().Be("V1.0");
                iqcHdr.SamplingMode.Should().Be("aql");
                iqcHdr.SampleQty.Should().Be(expectedSampleQty);
                iqcHdr.AqlCodeLetter.Should().Be(expectedCodeLetter);
                iqcHdr.AqlAc.Should().Be(expectedAc);
                iqcHdr.AqlRe.Should().Be(expectedRe);
                iqcHdr.AqlSeverity.Should().Be(expectedSeverity);

                var iqcItems = await db.Queryable<WmsPurIqcItem>()
                    .Where(i => i.HeaderId == iqcId && !i.IsDeleted)
                    .OrderBy(i => i.Sort)
                    .ToListAsync();
                iqcItems.Should().HaveCount(2);
                iqcItems[0].InspectItemCode.Should().Be("DIM-01");
                iqcItems[0].SampleQty.Should().Be(expectedSampleQty);
                iqcItems[1].InspectItemCode.Should().Be("VIS-01");
                iqcItems[1].SampleQty.Should().Be(expectedSampleQty);
            }
        }

        // 通过低代码接口读取 pur_iqc 确认字段暴露
        var iqcDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ReadLong(iqcDetail.GetProperty("inspect_plan_id")).Should().Be(planId);
        iqcDetail.GetProperty("inspect_plan_code").GetString().Should().Be(planCode);
        iqcDetail.GetProperty("inspect_plan_version").GetString().Should().Be("V1.0");
        iqcDetail.GetProperty("sampling_mode").GetString().Should().Be("aql");
        iqcDetail.GetProperty("sample_qty").GetDecimal().Should().Be(expectedSampleQty);
        iqcDetail.GetProperty("aql_ac").GetInt32().Should().Be(expectedAc);
        iqcDetail.GetProperty("aql_re").GetInt32().Should().Be(expectedRe);
        iqcDetail.GetProperty("aql_code_letter").GetString().Should().Be(expectedCodeLetter);
        iqcDetail.GetProperty("aql_severity").GetString().Should().Be(expectedSeverity);

        // 4. 判定不合格（合格 45、不合格 5）并审核 -> 应自动生成 qm_nc、回写 pur_iqc.nc_id 并驱动 AQL 严宽转移状态机
        var iqcVer = iqcDetail.GetProperty("version").GetInt32();
        var iqcLineDetail = iqcDetail.GetProperty("lines")[0];
        var iqcLineId = ReadLong(iqcLineDetail.GetProperty("id"));
        var updIqcRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            version = iqcVer,
            doc_no = iqcDetail.GetProperty("doc_no").GetString(),
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_id = iqcDetail.GetProperty("receive_id").GetString(),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.PartialQualified,
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = iqcLineDetail.GetProperty("receive_id").GetString(),
                    receive_line_id = iqcLineDetail.GetProperty("receive_line_id").GetString(),
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    inspect_qty = expectedSampleQty,
                    recheck_count = 0,
                    qualified_qty = 45m,
                    unqualified_qty = 5m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-AQL-01",
                    defect_desc = "AQL抽检不合格"
                }
            }
        }));
        updIqcRes.StatusCode.Should().Be(HttpStatusCode.OK, await updIqcRes.Content.ReadAsStringAsync());

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 校验自动生成 qm_nc 及 nc_id 回写
        var iqcAfterAudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        iqcAfterAudit.GetProperty("nc_id").ValueKind.Should().NotBe(JsonValueKind.Null);
        var ncId = ReadLong(iqcAfterAudit.GetProperty("nc_id"));
        ncId.Should().BeGreaterThan(0);

        var ncRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{ncId}", token));
        ncRes.StatusCode.Should().Be(HttpStatusCode.OK, await ncRes.Content.ReadAsStringAsync());
        var ncData = (await ncRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ncData.GetProperty("sourceStage").GetString().Should().Be("IQC");
        ncData.GetProperty("sourceDocPage").GetString().Should().Be(PurchaseDocTypes.Iqc);
        ReadLong(ncData.GetProperty("sourceDocId")).Should().Be(iqcId);
        ncData.GetProperty("defectQty").GetDecimal().Should().Be(5m);
        ncData.GetProperty("reviewId").ValueKind.Should().NotBe(JsonValueKind.Null);
        ncData.GetProperty("freezeLockId").ValueKind.Should().NotBe(JsonValueKind.Null);

        // 校验 AQL 严宽转移状态机已记录本次不合格结果
        var switchRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/qms/sampling/switch-state?stage=IQC&materialId={fx.StrictMaterialId}&partnerId={fx.SupplierId}",
            token));
        switchRes.StatusCode.Should().Be(HttpStatusCode.OK, await switchRes.Content.ReadAsStringAsync());
        var switchData = (await switchRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var recent = switchData.GetProperty("recentResults").EnumerateArray().ToList();
        recent.Should().ContainSingle();
        recent[0].GetProperty("accepted").GetBoolean().Should().BeFalse();

        // 5. 第二批全合格判定 -> 不生 NC，且 AQL 转移状态追加 accepted = true
        var (order2Id, order2Data) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-AQL-02"
                }
            }
        });
        var order2LineId = ReadLong(order2Data.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, order2Id);
        var convRcv2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{order2Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = order2Id, sourceLineId = order2LineId, qty = 50m } }
        }));
        var receive2Id = ReadLong((await convRcv2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receive2Id);

        long iqc2Id;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                iqc2Id = (await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == receive2Id && !h.IsDeleted).FirstAsync()).Id;
            }
        }
        var iqc2Detail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqc2Id}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var iqc2Line = iqc2Detail.GetProperty("lines")[0];
        var updIqc2Res = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqc2Id}", token, new
        {
            version = iqc2Detail.GetProperty("version").GetInt32(),
            doc_no = iqc2Detail.GetProperty("doc_no").GetString(),
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_id = iqc2Detail.GetProperty("receive_id").GetString(),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.Qualified,
            lines = new[]
            {
                new
                {
                    id = ReadLong(iqc2Line.GetProperty("id")).ToString(CultureInfo.InvariantCulture),
                    receive_id = iqc2Line.GetProperty("receive_id").GetString(),
                    receive_line_id = iqc2Line.GetProperty("receive_line_id").GetString(),
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    inspect_qty = expectedSampleQty,
                    recheck_count = 0,
                    qualified_qty = 50m,
                    unqualified_qty = 0m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-AQL-02"
                }
            }
        }));
        updIqc2Res.StatusCode.Should().Be(HttpStatusCode.OK, await updIqc2Res.Content.ReadAsStringAsync());
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqc2Id);

        var iqc2AfterAudit = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqc2Id}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        iqc2AfterAudit.GetProperty("nc_id").ValueKind.Should().Be(JsonValueKind.Null);

        var switch2Data = (await (await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/qms/sampling/switch-state?stage=IQC&materialId={fx.StrictMaterialId}&partnerId={fx.SupplierId}",
            token))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var recent2 = switch2Data.GetProperty("recentResults").EnumerateArray().ToList();
        recent2.Should().HaveCount(2);
        recent2[1].GetProperty("accepted").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task PurchaseSeeder_ShouldUpgradeLegacyPurIqcPageSnapshot_SoGetByIdExposesPlanAndAqlFields()
    {
        using var app = new PurchaseAppFactory();
        await app.InitializeAsync();
        var fx = await SeedTestMasterDataAsync(app);

        var legacyHiddenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "inspect_plan_id",
            "inspect_plan_code",
            "inspect_plan_version",
            "sampling_mode",
            "sample_qty",
            "aql_code_letter",
            "aql_ac",
            "aql_re",
            "aql_severity",
            "nc_id"
        };

        // 1. 将数据库中的 pur_iqc 页面配置和字段元数据回退为旧版（不含检验方案/AQL/NC字段）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcPages = await db.Queryable<LcPage>()
                    .Where(p => p.Code == PurchaseDocTypes.Iqc && !p.IsDeleted)
                    .ToListAsync();
                iqcPages.Should().NotBeEmpty();

                foreach (var page in iqcPages)
                {
                    var draftCfg = JsonSerializer.Deserialize<PageConfig>(page.DraftJson, JsonOptions)!;
                    draftCfg.Header.Fields.RemoveAll(f => legacyHiddenCodes.Contains(f.Code));
                    page.DraftJson = JsonSerializer.Serialize(draftCfg, JsonOptions);
                    await db.Updateable(page).UpdateColumns(p => new { p.DraftJson }).ExecuteCommandAsync();

                    var versions = await db.Queryable<LcPageVersion>()
                        .Where(v => v.PageId == page.Id && !v.IsDeleted)
                        .ToListAsync();
                    foreach (var ver in versions)
                    {
                        var verCfg = JsonSerializer.Deserialize<PageConfig>(ver.ConfigJson, JsonOptions)!;
                        verCfg.Header.Fields.RemoveAll(f => legacyHiddenCodes.Contains(f.Code));
                        ver.ConfigJson = JsonSerializer.Serialize(verCfg, JsonOptions);
                        await db.Updateable(ver).UpdateColumns(v => new { v.ConfigJson }).ExecuteCommandAsync();
                    }

                    var headerTableIds = await db.Queryable<LcTable>()
                        .Where(t => t.PageId == page.Id && t.Role == LcTableRole.Header && !t.IsDeleted)
                        .Select(t => t.Id)
                        .ToListAsync();
                    if (headerTableIds.Count > 0)
                    {
                        await db.Deleteable<LcColumn>()
                            .Where(c => headerTableIds.Contains(c.TableId) && legacyHiddenCodes.Contains(c.Code))
                            .ExecuteCommandAsync();
                    }
                }
            }
        }

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 2. 创建并审核 IQC 检验方案，随后建单暂收生成 pur_iqc
        var planCode = $"IQC-LEG-{Guid.NewGuid():N}"[..16];
        var createPlanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new
        {
            planCode,
            planName = "旧库升级测试IQC方案",
            stage = "IQC",
            materialId = fx.StrictMaterialId,
            partnerId = fx.SupplierId,
            samplingMode = "aql",
            inspectionLevel = "II",
            defaultAql = 1.0m
        }));
        createPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPlanRes.Content.ReadAsStringAsync());
        var planId = ReadLong((await createPlanRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var (orderId, orderData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-LEG-01"
                }
            }
        });
        var orderLineId = ReadLong(orderData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, orderId);

        var convRcvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty = 50m } }
        }));
        convRcvRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRcvRes.Content.ReadAsStringAsync());
        var receiveId = ReadLong((await convRcvRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        long iqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                iqcId = (await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == receiveId && !h.IsDeleted).FirstAsync()).Id;
            }
        }

        // 升级前：旧版快照缺少这些字段，GET /api/v1/lc/pur_iqc/{id} 看不到
        var beforeDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        beforeDetail.TryGetProperty("inspect_plan_code", out _).Should().BeFalse();

        // 3. 执行 PurchaseSeeder.SeedAsync（两次验证幂等升级）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await PurchaseSeeder.SeedAsync(db);
            await PurchaseSeeder.SeedAsync(db);
        }

        // 4. 升级后：GET /api/v1/lc/pur_iqc/{id} 立即返回全部检验方案与 AQL 抽样字段
        var afterDetail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        ReadLong(afterDetail.GetProperty("inspect_plan_id")).Should().Be(planId);
        afterDetail.GetProperty("inspect_plan_code").GetString().Should().Be(planCode);
        afterDetail.GetProperty("inspect_plan_version").GetString().Should().Be("V1.0");
        afterDetail.GetProperty("sampling_mode").GetString().Should().Be("aql");
        afterDetail.GetProperty("sample_qty").GetDecimal().Should().BeGreaterThan(0m);
        afterDetail.GetProperty("aql_code_letter").GetString().Should().NotBeNullOrWhiteSpace();
        afterDetail.GetProperty("aql_ac").GetInt32().Should().BeGreaterThanOrEqualTo(0);
        afterDetail.GetProperty("aql_re").GetInt32().Should().BeGreaterThan(0);
        afterDetail.GetProperty("aql_severity").GetString().Should().NotBeNullOrWhiteSpace();
        afterDetail.TryGetProperty("nc_id", out _).Should().BeTrue();
    }

    private static async Task<string> CreateUserWithReturnAuditWithoutNoSourceAsync(PurchaseAppFactory app, long tenantId, long orgId, long warehouseId)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;
        var account = $"ret_user_{Guid.NewGuid():N}"[..16];

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = $"ret_role_{Guid.NewGuid():N}"[..18],
                Name = "退货审核员（无无源审核）",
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
                Name = "退货员",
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

            await db.Insertable(new SysUserWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                UserId = user.Id,
                WarehouseId = warehouseId,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            var allowedPerms = new[]
            {
                $"lc:{PurchaseDocTypes.Return}:select",
                $"lc:{PurchaseDocTypes.Return}:create",
                $"lc:{PurchaseDocTypes.Return}:update",
                $"lc:{PurchaseDocTypes.Return}:audit"
            };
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
