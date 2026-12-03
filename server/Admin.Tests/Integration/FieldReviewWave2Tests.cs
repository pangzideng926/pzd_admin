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

    // ==================== #112: 盘点盲盘参数 + 差异原因透传 + PDA 差异单审核接口 ====================

    [Fact]
    public async Task Stocktake_BlindCountParam_DiffReasonPropagation_And_PdaDiffAudit_ShouldWorkEndToEnd()
    {
        using var app = new Wave2AppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. bootstrap 默认 stocktakeBlindCount = false；设置为 true 后返回 true
        var boot1 = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("params");
        boot1.GetProperty("stocktakeBlindCount").GetBoolean().Should().BeFalse();

        await SetParamAsync(app, fx.TenantId, StocktakeParamKeys.BlindCount, "true", ParamScopeTypes.Global, 0);
        var boot2 = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("params");
        boot2.GetProperty("stocktakeBlindCount").GetBoolean().Should().BeTrue();

        // 2. 准备库存（Wh1/Loc1 账面 10 件）并创建下发盘点计划单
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
                    new { sort = 1, materialId = fx.ItemMaterialId, uomId = fx.UomId, qty = 10m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"in-stk-{Guid.NewGuid():N}"));
        inRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var planRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/stk_plan/submit",
            token,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                extraFields = new Dictionary<string, object?>
                {
                    ["scope"] = StocktakeScopes.Full,
                    ["freeze_enabled"] = false
                }
            },
            $"plan-112-{Guid.NewGuid():N}"));
        var planRaw = await planRes.Content.ReadAsStringAsync();
        planRes.StatusCode.Should().Be(HttpStatusCode.OK, planRaw);
        var planId = ReadLong(JsonSerializer.Deserialize<JsonElement>(planRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document").GetProperty("id"));

        var planDetail = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/stk_plan/{planId}", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        var planLineId = ReadLong(planDetail.GetProperty("lines")[0].GetProperty("line").GetProperty("id"));

        // 3. 提交实盘数量=7（差异 -3），行级 diffReason 留空时应自动回退到表头 diffReason
        var countRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/{planId}/count",
            token,
            new
            {
                submit = true,
                diffReason = "货位损耗少盘三件",
                remark = "PDA盲盘录入提交",
                lines = new[]
                {
                    new { lineId = planLineId, firstCountQty = 7m }
                }
            },
            $"cnt-112-{Guid.NewGuid():N}"));
        var countRaw = await countRes.Content.ReadAsStringAsync();
        countRes.StatusCode.Should().Be(HttpStatusCode.OK, countRaw);
        var countWrapper = JsonSerializer.Deserialize<JsonElement>(countRaw, JsonOptions).GetProperty("data");
        countWrapper.GetProperty("docNo").GetString().Should().NotBeNullOrWhiteSpace();
        var diffDocId = ReadLong(countWrapper.GetProperty("diffDocId"));
        var diffDocNo = countWrapper.GetProperty("diffDocNo").GetString()!;
        diffDocId.Should().BeGreaterThan(0);
        diffDocNo.Should().NotBeNullOrWhiteSpace();

        long diffLineId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var planLine = await db.Queryable<WmsStkPlanLine>().FirstAsync(l => l.Id == planLineId);
                planLine.Remark.Should().Be("货位损耗少盘三件");

                var diffHdr = await db.Queryable<WmsStkDiffHeader>().FirstAsync(h => h.Id == diffDocId);
                diffHdr.Should().NotBeNull();
                diffHdr.DocNo.Should().Be(diffDocNo);
                diffHdr.DocStatus.Should().Be(DocStatuses.Draft);

                var diffLine = await db.Queryable<WmsStkDiffLine>().FirstAsync(l => l.HeaderId == diffDocId && !l.IsDeleted);
                diffLine.DiffReason.Should().Be("货位损耗少盘三件");
                diffLine.Remark.Should().Be("货位损耗少盘三件");
                diffLineId = diffLine.Id;
            }
        }

        // 4. 校验 PDA 差异单审核接口：缺 Idempotency-Key -> 400；缺权限 -> 403
        var missingKeyAudit = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/diffs/{diffDocId}/audit",
            token,
            new { diffReason = "复核确认差异原因" }));
        missingKeyAudit.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noPermToken = await CreateScopedUserTokenAsync(app, client, fx, ["lc:stk_diff:select"]);
        var noPermAudit = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/diffs/{diffDocId}/audit",
            noPermToken,
            new { diffReason = "无权限尝试审核" },
            $"diff-noperm-{Guid.NewGuid():N}"));
        noPermAudit.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 5. 正式调用 PDA 差异单审核接口（补齐最新差异原因）-> Draft -> Confirm -> Audit，生成调整单
        var auditKey = $"diff-audit-{Guid.NewGuid():N}";
        var auditPayload = new
        {
            diffReason = "表头兜底差异原因",
            lines = new[]
            {
                new { lineId = diffLineId, diffReason = "PDA复核确认实盘少货3件" }
            }
        };
        var auditRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/diffs/{diffDocId}/audit",
            token,
            auditPayload,
            auditKey));
        var auditRaw = await auditRes.Content.ReadAsStringAsync();
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, auditRaw);
        var auditWrapper = JsonSerializer.Deserialize<JsonElement>(auditRaw, JsonOptions).GetProperty("data");
        auditWrapper.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        auditWrapper.GetProperty("docNo").GetString().Should().Be(diffDocNo);
        var auditedDiffDoc = auditWrapper.GetProperty("data").GetProperty("document");
        auditedDiffDoc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);

        // 幂等重放
        var replayRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/diffs/{diffDocId}/audit",
            token,
            auditPayload,
            auditKey));
        replayRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var replayWrapper = JsonSerializer.Deserialize<JsonElement>(await replayRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        replayWrapper.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        replayWrapper.GetProperty("docNo").GetString().Should().Be(diffDocNo);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var diffLine = await db.Queryable<WmsStkDiffLine>().FirstAsync(l => l.Id == diffLineId);
                diffLine.DiffReason.Should().Be("PDA复核确认实盘少货3件");

                var diffHdr = await db.Queryable<WmsStkDiffHeader>().FirstAsync(h => h.Id == diffDocId);
                diffHdr.DocStatus.Should().Be(DocStatuses.Audited);
                diffHdr.AdjustDocId.Should().BeGreaterThan(0);

                var adjHdr = await db.Queryable<WmsStkAdjustHeader>().FirstAsync(a => a.Id == diffHdr.AdjustDocId);
                adjHdr.Should().NotBeNull();
                var adjLine = await db.Queryable<WmsStkAdjustLine>().FirstAsync(l => l.HeaderId == adjHdr.Id && !l.IsDeleted);
                adjLine.DiffReason.Should().Be("PDA复核确认实盘少货3件");
            }
        }
    }

    // ==================== #130: 在库无码库存补码绑定 ====================

    [Fact]
    public async Task BindInStockBarcodes_LotAndUnit_ShouldEnforcePermissionsLimits_GenerateInStock_AndShipViaSalesDelivery()
    {
        using var app = new Wave2AppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var adminToken = await LoginAppAsync(client);

        // 1. 准备无码在库库存：
        //    - 批号物料 Wh1/Loc1 批号 LOT-BIND-01 在库 10
        //    - 单品物料：直接通过库存入库接口（模拟历史无码库存或系统初始化在库）写入 Wh1/Loc1 在库 5
        var inLotRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            adminToken,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 10m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-BIND-01" }
                }
            },
            $"in-bind-lot-{Guid.NewGuid():N}"));
        inLotRes.StatusCode.Should().Be(HttpStatusCode.OK, await inLotRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stockExec = scope.ServiceProvider.GetRequiredService<Admin.Server.Features.Inventory.Services.IStockExecution>();
            using var _ = scope.ServiceProvider.GetRequiredService<Admin.Framework.Tenancy.ICurrentTenant>().Change(fx.TenantId);
            await stockExec.InboundAsync(new Admin.Server.Features.Inventory.Dtos.StockInboundRequest
            {
                IdempotencyKey = $"seed-unit-bal-{Guid.NewGuid():N}",
                SourcePage = "opening",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "OP-UNIT-01",
                ChangeType = InventoryChangeTypes.OpeningInbound,
                Lines =
                [
                    new Admin.Server.Features.Inventory.Dtos.StockInboundLine
                    {
                        MaterialId = fx.UnitMaterialId,
                        WarehouseId = fx.Wh1Id,
                        LocationId = fx.Loc1Id,
                        Qty = 5m
                    }
                ]
            });
        }

        // 2. 校验请求头、权限与仓库数据权限拦截
        var missingKeyRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new { materialId = fx.LotMaterialId, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-BIND-01", kind = "lot", totalQty = 2m }));
        missingKeyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noPermToken = await CreateScopedUserTokenAsync(app, client, fx, ["barcode:barcode:select"]);
        var noPermRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            noPermToken,
            new { materialId = fx.LotMaterialId, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-BIND-01", kind = "lot", totalQty = 2m },
            $"bind-noperm-{Guid.NewGuid():N}"));
        noPermRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var wh2OnlyToken = await CreateScopedUserTokenAsync(app, client, fx, ["barcode:barcode:create"], [fx.Wh2Id]);
        var whForbidRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            wh2OnlyToken,
            new { materialId = fx.LotMaterialId, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-BIND-01", kind = "lot", totalQty = 2m },
            $"bind-whforbid-{Guid.NewGuid():N}"));
        whForbidRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. 批号库存补码（totalQty = 6, perPackQty = 3 -> 生成 2 张 InStock 批号码）
        var bindLotKey = $"bind-lot-{Guid.NewGuid():N}";
        var bindLotRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.LotMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                lotNo = "LOT-BIND-01",
                kind = "lot",
                totalQty = 6m,
                perPackQty = 3m,
                remark = "在库批号补码"
            },
            bindLotKey));
        var bindLotRaw = await bindLotRes.Content.ReadAsStringAsync();
        bindLotRes.StatusCode.Should().Be(HttpStatusCode.OK, bindLotRaw);
        var bindLotWrapper = JsonSerializer.Deserialize<JsonElement>(bindLotRaw, JsonOptions).GetProperty("data");
        bindLotWrapper.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        var lotBarcodes = bindLotWrapper.GetProperty("data").GetProperty("barcodes").EnumerateArray().ToList();
        lotBarcodes.Should().HaveCount(2);
        foreach (var bc in lotBarcodes)
        {
            bc.GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock);
            ReadLong(bc.GetProperty("warehouseId")).Should().Be(fx.Wh1Id);
            ReadLong(bc.GetProperty("locationId")).Should().Be(fx.Loc1Id);
            bc.GetProperty("sourcePage").GetString().Should().Be("inv_bind_in_stock");
            bc.GetProperty("qty").GetDecimal().Should().Be(3m);
        }

        // 幂等重放
        var bindLotReplay = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.LotMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                lotNo = "LOT-BIND-01",
                kind = "lot",
                totalQty = 6m,
                perPackQty = 3m
            },
            bindLotKey));
        bindLotReplay.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonSerializer.Deserialize<JsonElement>(await bindLotReplay.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        var firstLotBarcodeId = ReadLong(lotBarcodes[0].GetProperty("id"));
        var firstLotBarcodeCode = lotBarcodes[0].GetProperty("code").GetString()!;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var log = await db.Queryable<BcBarcodeLog>().FirstAsync(l => l.BarcodeId == firstLotBarcodeId && l.Action == "bind_in_stock");
                log.Should().NotBeNull();
                log.ToWarehouseId.Should().Be(fx.Wh1Id);
                log.ToLocationId.Should().Be(fx.Loc1Id);
            }
        }

        // 4. 防超绑校验：在库 10，已绑 6，剩余可补 4；尝试补 5 -> 422 明确提示在库量、已绑码量与剩余可补码量
        var overBindRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.LotMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                lotNo = "LOT-BIND-01",
                kind = "lot",
                totalQty = 5m
            },
            $"bind-over-{Guid.NewGuid():N}"));
        var overBindRaw = await overBindRes.Content.ReadAsStringAsync();
        overBindRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, overBindRaw);
        var overMsg = JsonSerializer.Deserialize<JsonElement>(overBindRaw, JsonOptions).GetProperty("message").GetString()!;
        overMsg.Should().Contain("10");
        overMsg.Should().Contain("6");
        overMsg.Should().Contain("4");

        // 无库存仓位 -> 422
        var noStockRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.LotMaterialId,
                warehouseId = fx.Wh2Id,
                locationId = fx.Loc2Id,
                lotNo = "LOT-BIND-01",
                kind = "lot",
                totalQty = 1m
            },
            $"bind-nostock-{Guid.NewGuid():N}"));
        noStockRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. 单品库存补码（totalQty = 3 -> 3 张 unit 条码；再补 3 -> 3+3=6 > 5 被 422 拦截；>500 或小数被 422 拦截）
        var badUnitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.UnitMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                kind = "unit",
                totalQty = 501m
            },
            $"bind-unit-501-{Guid.NewGuid():N}"));
        badUnitRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var bindUnitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.UnitMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                kind = "unit",
                totalQty = 3m,
                remark = "在库单品补码"
            },
            $"bind-unit-{Guid.NewGuid():N}"));
        var bindUnitRaw = await bindUnitRes.Content.ReadAsStringAsync();
        bindUnitRes.StatusCode.Should().Be(HttpStatusCode.OK, bindUnitRaw);
        var unitBarcodes = JsonSerializer.Deserialize<JsonElement>(bindUnitRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes").EnumerateArray().ToList();
        unitBarcodes.Should().HaveCount(3);
        unitBarcodes.Should().AllSatisfy(b => b.GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock));
        var firstUnitBarcodeId = ReadLong(unitBarcodes[0].GetProperty("id"));
        var firstUnitBarcodeCode = unitBarcodes[0].GetProperty("code").GetString()!;

        var overUnitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            adminToken,
            new
            {
                materialId = fx.UnitMaterialId,
                warehouseId = fx.Wh1Id,
                locationId = fx.Loc1Id,
                kind = "unit",
                totalQty = 3m
            },
            $"bind-unit-over-{Guid.NewGuid():N}"));
        overUnitRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 6. 验证生成的批号码与单品码均可直接通过 POST /api/v1/pda/scan (sal_delivery) 并完成销售发货出库审核！
        var soRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_order/submit",
            adminToken,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new object[]
                {
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 3m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id },
                    new { sort = 2, materialId = fx.UnitMaterialId, uomId = fx.UomId, qty = 1m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"so-bind-{Guid.NewGuid():N}"));
        var soRaw = await soRes.Content.ReadAsStringAsync();
        soRes.StatusCode.Should().Be(HttpStatusCode.OK, soRaw);
        var soDoc = JsonSerializer.Deserialize<JsonElement>(soRaw, JsonOptions).GetProperty("data").GetProperty("data").GetProperty("document");
        var soId = ReadLong(soDoc.GetProperty("id"));
        var soLine1Id = ReadLong(soDoc.GetProperty("lines")[0].GetProperty("id"));
        var soLine2Id = ReadLong(soDoc.GetProperty("lines")[1].GetProperty("id"));

        var scanLotRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            adminToken,
            new { value = firstLotBarcodeCode, docType = SalesDocTypes.Delivery, sourceDocType = SalesDocTypes.Order, sourceDocId = soId }));
        scanLotRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanLotData = JsonSerializer.Deserialize<JsonElement>(await scanLotRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanLotData.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanLotData.GetProperty("barcode").GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock);

        var scanUnitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            adminToken,
            new { value = firstUnitBarcodeCode, docType = SalesDocTypes.Delivery, sourceDocType = SalesDocTypes.Order, sourceDocId = soId }));
        scanUnitRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var scanUnitData = JsonSerializer.Deserialize<JsonElement>(await scanUnitRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanUnitData.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanUnitData.GetProperty("barcode").GetProperty("flowStatus").GetString().Should().Be(BarcodeFlowStatuses.InStock);

        var delRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_delivery/submit",
            adminToken,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new object[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.LotMaterialId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        lotNo = "LOT-BIND-01",
                        sourcePage = SalesDocTypes.Order,
                        sourceId = soId,
                        sourceLineId = soLine1Id
                    },
                    new
                    {
                        sort = 2,
                        materialId = fx.UnitMaterialId,
                        uomId = fx.UomId,
                        qty = 1m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = SalesDocTypes.Order,
                        sourceId = soId,
                        sourceLineId = soLine2Id
                    }
                },
                barcodes = new object[]
                {
                    new { lineSort = 1, barcodeId = firstLotBarcodeId, barcodeCode = firstLotBarcodeCode, qty = 3m },
                    new { lineSort = 2, barcodeId = firstUnitBarcodeId, barcodeCode = firstUnitBarcodeCode, qty = 1m }
                }
            },
            $"sd-bind-{Guid.NewGuid():N}"));
        var delRaw = await delRes.Content.ReadAsStringAsync();
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, delRaw);
        JsonSerializer.Deserialize<JsonElement>(delRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document").GetProperty("docStatus").GetInt32()
            .Should().Be(DocStatuses.Audited);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var lotBal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.LotMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id && b.LotNo == "LOT-BIND-01");
                lotBal.OnHand.Should().Be(7m);

                var unitBal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.UnitMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id);
                unitBal.OnHand.Should().Be(4m);

                var shippedLotBc = await db.Queryable<BcBarcode>().FirstAsync(b => b.Id == firstLotBarcodeId);
                shippedLotBc.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);

                var shippedUnitBc = await db.Queryable<BcBarcode>().FirstAsync(b => b.Id == firstUnitBarcodeId);
                shippedUnitBc.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);
            }
        }
    }

    private static async Task<string> CreateScopedUserTokenAsync(
        Wave2AppFactory app,
        HttpClient client,
        Wave2Fixture fx,
        IEnumerable<string> permissionCodes,
        IReadOnlyList<long>? allowedWarehouseIds = null)
    {
        var account = $"w2usr_{Guid.NewGuid():N}"[..16];
        var permSet = permissionCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var now = DateTime.UtcNow;
                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"R2-{Guid.NewGuid():N}"[..14],
                    Name = "Wave2测试角色",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(role).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = account,
                    Name = account,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("User@123456"),
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(user).ExecuteCommandAsync();

                var whIdsToGrant = allowedWarehouseIds ?? [fx.Wh1Id, fx.Wh2Id];
                var userWarehouses = whIdsToGrant.Select(whId => new SysUserWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = user.Id,
                    WarehouseId = whId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                if (userWarehouses.Count > 0)
                {
                    await db.Insertable(userWarehouses).ExecuteCommandAsync();
                }

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    UserId = user.Id,
                    RoleId = role.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                var menus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && permSet.Contains(m.PermissionCode))
                    .ToListAsync();

                var existingTenantMenus = (await db.Queryable<SysTenantMenu>()
                        .Where(tm => tm.TenantId == fx.TenantId && !tm.IsDeleted)
                        .Select(tm => tm.MenuId)
                        .ToListAsync())
                    .ToHashSet();

                var missingTenantMenus = menus
                    .Where(m => !existingTenantMenus.Contains(m.Id))
                    .Select(m => new SysTenantMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        MenuId = m.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    })
                    .ToList();
                if (missingTenantMenus.Count > 0)
                {
                    await db.Insertable(missingTenantMenus).ExecuteCommandAsync();
                }

                var roleMenus = menus.Select(m => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    RoleId = role.Id,
                    MenuId = m.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList();
                if (roleMenus.Count > 0)
                {
                    await db.Insertable(roleMenus).ExecuteCommandAsync();
                }
            }
        }

        return await LoginAppAsync(client, account, "User@123456");
    }
}
