using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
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
/// 现场评审 Wave 2 后端回归测试（#113, #112, #130）。
/// </summary>
public sealed class FieldReviewWave2Tests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Wave2AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Wave2AppFactory()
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
                    services.AddOtherScrapServices();
                    services.AddTransferServices();
                    services.AddStocktakeServices();
                    services.AddPdaServices();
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
            OtherScrapSchemaMigrator.InitializeTables(db);
            TransferSchemaMigrator.InitializeTables(db);
            StocktakeSchemaMigrator.InitializeTables(db);

            await BarcodeSeeder.SeedAsync(db);
            await PurchaseSeeder.SeedAsync(db);
            await SalesSeeder.SeedAsync(db);
            await OtherScrapSeeder.SeedAsync(db);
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

    private sealed record Wave2Fixture(
        long TenantId,
        long OrgId,
        long UomId,
        long Wh1Id,
        long Loc1Id,
        long Wh2Id,
        long Loc2Id,
        long CustomerId,
        long ItemMaterialId,
        long LotMaterialId,
        long UnitMaterialId);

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

    private static async Task<string> LoginAppAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = "app"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JsonValueKind {el.ValueKind}")
    };

    private static async Task<Wave2Fixture> SeedFixtureAsync(Wave2AppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var adminUser = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();
            var orgId = adminUser.OrgId;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "个",
                Precision = 0,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"W1-{Guid.NewGuid():N}"[..14],
                Name = "一号主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"W2-{Guid.NewGuid():N}"[..14],
                Name = "二号分仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

            var loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh1.Id,
                Code = $"L1-{Guid.NewGuid():N}"[..12],
                Name = "A01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                WarehouseId = wh2.Id,
                Code = $"L2-{Guid.NewGuid():N}"[..12],
                Name = "B01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1, loc2 }).ExecuteCommandAsync();

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..14],
                Name = "测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();

            var itemMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-ITEM-{Guid.NewGuid():N}"[..14],
                Name = "品号物料",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var lotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-LOT-{Guid.NewGuid():N}"[..14],
                Name = "批号物料",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var unitMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"M-UNIT-{Guid.NewGuid():N}"[..14],
                Name = "单品物料",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Unit,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { itemMat, lotMat, unitMat }).ExecuteCommandAsync();

            return new Wave2Fixture(
                tenant.Id,
                orgId,
                uom.Id,
                wh1.Id,
                loc1.Id,
                wh2.Id,
                loc2.Id,
                customer.Id,
                itemMat.Id,
                lotMat.Id,
                unitMat.Id);
        }
    }

    private static async Task SetParamAsync(
        Wave2AppFactory app,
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

    // ==================== #113: PDA 报废审批开关参数 + 报废原因透传 ====================

    [Fact]
    public async Task Scrap_PdaRequireApproval_ShouldSwitchBetweenDirectPostAndDraft_AndPersistReasons()
    {
        using var app = new Wave2AppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 0. 默认关闭 inv.scrap.pda_require_approval，bootstrap 应返回 scrapPdaRequireApproval = false
        var bootRes1 = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", token));
        var bootRaw1 = await bootRes1.Content.ReadAsStringAsync();
        bootRes1.StatusCode.Should().Be(HttpStatusCode.OK, bootRaw1);
        var bootParams1 = JsonSerializer.Deserialize<JsonElement>(bootRaw1, JsonOptions)
            .GetProperty("data").GetProperty("params");
        bootParams1.GetProperty("scrapPdaRequireApproval").GetBoolean().Should().BeFalse();

        // 1. 入库 20 件品号物料到 Wh1/Loc1
        var inRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 20m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"in-scr-{Guid.NewGuid():N}"));
        inRes.StatusCode.Should().Be(HttpStatusCode.OK, await inRes.Content.ReadAsStringAsync());

        // 2. 开关 = false 时，PDA 提交 inv_scrap (submitAndExecute = true) -> 直接审核过账扣减库存
        var directRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_scrap/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                remark = "现场直接报废备注",
                extraFields = new Dictionary<string, object?>
                {
                    ["scrap_type"] = ScrapTypes.Damaged,
                    ["disposal_mode"] = ScrapDisposalModes.ScrapOut,
                    ["scrap_reason"] = "跌落破损直接核销"
                },
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 3m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"scr-direct-{Guid.NewGuid():N}"));
        var directRaw = await directRes.Content.ReadAsStringAsync();
        directRes.StatusCode.Should().Be(HttpStatusCode.OK, directRaw);
        var directWrapper = JsonSerializer.Deserialize<JsonElement>(directRaw, JsonOptions).GetProperty("data");
        var directDoc = directWrapper.GetProperty("data").GetProperty("document");
        var directId = ReadLong(directDoc.GetProperty("id"));
        var directDocNo = directDoc.GetProperty("docNo").GetString()!;
        directWrapper.GetProperty("docNo").GetString().Should().Be(directDocNo);
        directDoc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.ItemMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id);
                bal.OnHand.Should().Be(17m);

                var hdr = await db.Queryable<WmsScrapHeader>().FirstAsync(h => h.Id == directId);
                hdr.ScrapType.Should().Be(ScrapTypes.Damaged);
                hdr.ScrapReason.Should().Be("跌落破损直接核销");
                hdr.Remark.Should().Be("现场直接报废备注");

                var line = await db.Queryable<WmsScrapLine>().FirstAsync(l => l.HeaderId == directId);
                line.ScrapReason.Should().Be("跌落破损直接核销");
            }
        }

        // 3. 开启 inv.scrap.pda_require_approval = true（Global 开启）
        await SetParamAsync(app, fx.TenantId, InventoryParamKeys.ScrapPdaRequireApproval, "true", ParamScopeTypes.Global, 0);

        var bootRes2 = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", token));
        var bootRaw2 = await bootRes2.Content.ReadAsStringAsync();
        bootRes2.StatusCode.Should().Be(HttpStatusCode.OK, bootRaw2);
        JsonSerializer.Deserialize<JsonElement>(bootRaw2, JsonOptions)
            .GetProperty("data").GetProperty("params").GetProperty("scrapPdaRequireApproval").GetBoolean()
            .Should().BeTrue();

        // 4. 即使前端传 submitAndExecute = true 且 autoAudit = true，也必须保留 Draft 状态且不扣减 OnHand
        var draftRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_scrap/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                autoAudit = true,
                submitAndExecute = true,
                remark = "需审批报废单整单备注",
                extraFields = new Dictionary<string, object?>
                {
                    ["scrap_type"] = ScrapTypes.QualityDefect,
                    ["disposal_mode"] = ScrapDisposalModes.ScrapOut,
                    ["scrap_reason"] = "质量缺陷待PC审核"
                },
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ItemMaterialId,
                        uomId = fx.UomId,
                        qty = 5m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        remark = "行级报废备注"
                    }
                }
            },
            $"scr-draft-{Guid.NewGuid():N}"));
        var draftRaw = await draftRes.Content.ReadAsStringAsync();
        draftRes.StatusCode.Should().Be(HttpStatusCode.OK, draftRaw);

        var draftRoot = JsonSerializer.Deserialize<JsonElement>(draftRaw, JsonOptions);
        var draftWrapper = draftRoot.GetProperty("data");
        var draftDoc = draftWrapper.GetProperty("data").GetProperty("document");
        var draftId = ReadLong(draftDoc.GetProperty("id"));
        var draftDocNo = draftDoc.GetProperty("docNo").GetString()!;
        draftWrapper.GetProperty("docNo").GetString().Should().Be(draftDocNo);
        draftDoc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Draft);
        draftWrapper.GetProperty("message").GetString().Should().Contain("草稿");

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.ItemMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id);
                bal.OnHand.Should().Be(17m, "需审批开启时 PDA 提交不得扣减在库数量");
                bal.Locked.Should().Be(5m, "Draft 保存锁定 5 件等待审批");
                bal.Available.Should().Be(12m);

                var hdr = await db.Queryable<WmsScrapHeader>().FirstAsync(h => h.Id == draftId);
                hdr.DocStatus.Should().Be(DocStatuses.Draft);
                hdr.ScrapType.Should().Be(ScrapTypes.QualityDefect);
                hdr.ScrapReason.Should().Be("质量缺陷待PC审核");
                hdr.Remark.Should().Be("需审批报废单整单备注");

                var line = await db.Queryable<WmsScrapLine>().FirstAsync(l => l.HeaderId == draftId);
                line.ScrapReason.Should().Be("质量缺陷待PC审核");
                line.Remark.Should().Be("行级报废备注");
            }
        }

        // 5. 仓库级覆盖为 false（Warehouse 优先于 Global）-> Wh1 恢复直过账
        await SetParamAsync(app, fx.TenantId, InventoryParamKeys.ScrapPdaRequireApproval, "false", ParamScopeTypes.Warehouse, fx.Wh1Id);
        var whOverrideRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/inv_scrap/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                extraFields = new Dictionary<string, object?>
                {
                    ["scrap_type"] = ScrapTypes.Expired,
                    ["disposal_mode"] = ScrapDisposalModes.ScrapOut,
                    ["scrap_reason"] = "仓库级关闭审批直过账"
                },
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 2m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"scr-wh-{Guid.NewGuid():N}"));
        var whOverrideRaw = await whOverrideRes.Content.ReadAsStringAsync();
        whOverrideRes.StatusCode.Should().Be(HttpStatusCode.OK, whOverrideRaw);
        JsonSerializer.Deserialize<JsonElement>(whOverrideRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document").GetProperty("docStatus").GetInt32()
            .Should().Be(DocStatuses.Audited);
    }
}
