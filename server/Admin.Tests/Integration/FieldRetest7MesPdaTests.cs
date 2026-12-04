using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Materials;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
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
/// 复测 20261203-7 MES &amp; PDA 后端回归测试（#133, #134, #135, #138, #140）。
/// </summary>
public sealed class FieldRetest7MesPdaTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Retest7AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Retest7AppFactory()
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
                    services.AddOtherScrapServices();
                    services.AddTransferServices();
                    services.AddStocktakeServices();
                    services.AddQmsEngineServices();
                    services.AddQmsStageInspectionServices();
                    services.AddMesWorkOrderServices();
                    services.AddMesMaterialServices();
                    services.AddMesCompletionServices();
                    services.AddPdaServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            SalesSchemaMigrator.InitializeTables(db);
            OtherScrapSchemaMigrator.InitializeTables(db);
            TransferSchemaMigrator.InitializeTables(db);
            StocktakeSchemaMigrator.InitializeTables(db);
            QmsEngineSchemaMigrator.InitializeTables(db);
            QmsStageInspectionSchemaMigrator.InitializeTables(db);
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            MesMaterialSchemaMigrator.InitializeTables(db);
            MesCompletionSchemaMigrator.InitializeTables(db);

            await BarcodeSeeder.SeedAsync(db);
            await SalesSeeder.SeedAsync(db);
            await OtherScrapSeeder.SeedAsync(db);
            await TransferSeeder.SeedAsync(db);
            await StocktakeSeeder.SeedAsync(db);
            await QmsEngineSeeder.SeedAsync(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesMaterialSeeder.SeedAsync(db);
            await MesCompletionSeeder.SeedAsync(db);

            var synchronizer = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await synchronizer.SyncAsync();
        }

        public Task DisposeAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task SetTenantMesEnabledAsync(bool enabled)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == enabled)
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .ExecuteCommandAsync();
            }
        }

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private sealed record BaseFixture(
        long TenantId,
        long OrgId,
        long AdminId,
        long UomId,
        long CustomerId,
        long WhMainId,
        string WhMainName,
        long LocMainId,
        string LocMainName,
        long WhLineSideId,
        long LocLineSideId,
        long WhFgId,
        long LocFgId,
        long WorkCenterId,
        long Op1Id,
        long FgLotId,
        string FgLotCode,
        long RmLotId,
        string RmLotCode,
        string RmLotName,
        long RmUnitId,
        string RmUnitCode,
        long RmItemId,
        string RmItemCode,
        long BomId);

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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123",
        string clientType = "app")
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
            .GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JsonValueKind {el.ValueKind}")
    };

    private static string ReadErrorMessage(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.TryGetProperty("message", out var msg)
            ? (msg.GetString() ?? rawJson)
            : rawJson;
    }

    private static async Task<JsonElement> SendAndUnwrapOkAsync(HttpClient client, HttpRequestMessage req)
    {
        var res = await client.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{req.Method} {req.RequestUri} failed: {raw}");
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
    }

    private static async Task SetGlobalParamAsync(Retest7AppFactory app, long tenantId, string key, string value)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysParamValue>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.Key == key && p.ScopeType == ParamScopeTypes.Global && p.ScopeId == 0)
                .FirstAsync();

            var now = DateTime.UtcNow;
            if (existing is not null)
            {
                existing.Value = value;
                existing.UpdatedAt = now;
                await db.Updateable(existing).UpdateColumns(x => new { x.Value, x.UpdatedAt }).ExecuteCommandAsync();
            }
            else
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Key = key,
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = value,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }
        resolver.InvalidateCache(tenantId, key);
    }

    private static async Task SeedStockAsync(
        Retest7AppFactory app,
        long tenantId,
        long materialId,
        long warehouseId,
        long locationId,
        decimal qty,
        string? lotNo = null,
        DateTime? expireDate = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
        await kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"r7-seed:{Guid.NewGuid():N}",
            SourcePage = "opening_stock",
            SourceId = SnowFlakeSingle.Instance.NextId(),
            SourceNo = "INIT-R7",
            Action = "audit",
            OccurredAt = DateTime.UtcNow,
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(materialId, warehouseId, locationId, lotNo),
                    qty,
                    InventoryChangeTypes.OpeningInbound,
                    expireDate: expireDate)
            ]
        });
    }

    private static async Task<string> CreateScopedUserTokenAsync(
        Retest7AppFactory app,
        HttpClient client,
        long tenantId,
        long orgId,
        long[] warehouseIds,
        string[] permissionCodes)
    {
        var account = $"u_{Guid.NewGuid():N}"[..12];
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var role = new SysRole
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = $"role_{Guid.NewGuid():N}"[..16],
                Name = "复测受限角色",
                DataScope = DataScopeType.All,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(role).ExecuteCommandAsync();

            if (permissionCodes.Length > 0)
            {
                var menus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && permissionCodes.Contains(m.PermissionCode))
                    .ToListAsync();

                if (menus.Count > 0)
                {
                    await db.Insertable(menus.Select(m => new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = role.Id,
                        MenuId = m.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ToList()).ExecuteCommandAsync();
                }
            }

            var user = new SysUser
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Account = account,
                Name = "受限操作员",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Test@1234"),
                Status = 1,
                IsTenantAdmin = false,
                IsSuperAdmin = false,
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
                await db.Insertable(warehouseIds.Select(whId => new SysUserWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    UserId = user.Id,
                    WarehouseId = whId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()).ExecuteCommandAsync();
            }
        }

        return await LoginAsync(client, account, "Test@1234", "app");
    }

    private static async Task<BaseFixture> SeedBaseFixtureAsync(Retest7AppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var tenantId = tenant.Id;
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var orgId = admin.OrgId;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..12],
                Name = "件",
                Precision = 4,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..12],
                Name = "复测客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();

            var whMain = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHM-{Guid.NewGuid():N}"[..12], Name = "主原料仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whLine = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHL-{Guid.NewGuid():N}"[..12], Name = "产线边仓", Type = WarehouseTypes.Lineside, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whFg = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WHF-{Guid.NewGuid():N}"[..12], Name = "标准成品仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { whMain, whLine, whFg }).ExecuteCommandAsync();

            var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMain.Id, Code = "M-01", Name = "主仓位A1", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLine.Id, Code = "L-01", Name = "线边位L1", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locFg = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whFg.Id, Code = "F-01", Name = "成品位F1", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { locMain, locLine, locFg }).ExecuteCommandAsync();

            var wc = new MesWorkCenter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WC-{Guid.NewGuid():N}"[..10],
                Name = "装配工作中心",
                CenterType = WorkCenterTypes.Line,
                WarehouseId = whLine.Id,
                LocationId = locLine.Id,
                DailyCapacityHours = 16m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wc).ExecuteCommandAsync();

            var op1 = new MdOperation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"OP-{Guid.NewGuid():N}"[..10],
                Name = "总装工序",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(op1).ExecuteCommandAsync();

            var fgLot = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"FG-LOT-{Guid.NewGuid():N}"[..13],
                Name = "成品批次组件",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = whFg.Id,
                DefaultLocationId = locFg.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var rmLot = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RM-LOT-{Guid.NewGuid():N}"[..13],
                Name = "批次控制芯片",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = whMain.Id,
                DefaultLocationId = locMain.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var rmUnit = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RM-UNIT-{Guid.NewGuid():N}"[..14],
                Name = "单品核心板",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Unit,
                StockUomId = uom.Id,
                DefaultWarehouseId = whMain.Id,
                DefaultLocationId = locMain.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var rmItem = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RM-ITEM-{Guid.NewGuid():N}"[..14],
                Name = "品号标准螺丝",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = whMain.Id,
                DefaultLocationId = locMain.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { fgLot, rmLot, rmUnit, rmItem }).ExecuteCommandAsync();

            var bom = new MdBom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                ParentMaterialId = fgLot.Id,
                BomVersion = "V1.0",
                DocStatus = MesMasterDocStatus.Audited,
                IsDefault = true,
                EffectiveDate = now.AddDays(-1),
                EffectiveTo = now.AddYears(1),
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(bom).ExecuteCommandAsync();

            var bomLines = new[]
            {
                new MdBomLine { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, HeaderId = bom.Id, Sort = 10, ChildMaterialId = rmLot.Id, UomId = uom.Id, Qty = 2m, ScrapRate = 0m, IssueMode = BomIssueModes.Pick, CreatedAt = now, UpdatedAt = now },
                new MdBomLine { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, HeaderId = bom.Id, Sort = 20, ChildMaterialId = rmItem.Id, UomId = uom.Id, Qty = 1m, ScrapRate = 0m, IssueMode = BomIssueModes.Pick, CreatedAt = now, UpdatedAt = now }
            };
            await db.Insertable(bomLines).ExecuteCommandAsync();

            return new BaseFixture(
                tenantId, orgId, admin.Id, uom.Id, customer.Id,
                whMain.Id, whMain.Name, locMain.Id, locMain.Name,
                whLine.Id, locLine.Id, whFg.Id, locFg.Id,
                wc.Id, op1.Id,
                fgLot.Id, fgLot.Code,
                rmLot.Id, rmLot.Code, rmLot.Name,
                rmUnit.Id, rmUnit.Code,
                rmItem.Id, rmItem.Code,
                bom.Id);
        }
    }

    // ==================== #133: 完工自动预留批次在选批出库置顶且扫码匹配 ====================

    [Fact]
    public async Task Issue133_CompletionAutoReservedLot_ShouldBeVisiblePinnedAndScannableForSalOrder()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var fx = await SeedBaseFixtureAsync(app);
        await SetGlobalParamAsync(app, fx.TenantId, InventoryParamKeys.EnableReservation, "true");
        await SetGlobalParamAsync(app, fx.TenantId, "qm.gate.fqc_enabled", "false");

        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 先在成品仓准备一个更早效期的自由批次 LOT-OLD-FREE（用于验证本单预留置顶优先级高于效期排序）
        await SeedStockAsync(app, fx.TenantId, fx.FgLotId, fx.WhFgId, fx.LocFgId, 5m, "LOT-OLD-FREE", DateTime.UtcNow.AddDays(10));

        // 2. 创建并审核销售订单（需求 10 件；先关闭预留模拟按单生产 MTO 场景，审单后再开启预留）
        await SetGlobalParamAsync(app, fx.TenantId, InventoryParamKeys.EnableReservation, "false");
        var soWrapper = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_order/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.WhFgId,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.FgLotId, uomId = fx.UomId, qty = 10m, warehouseId = fx.WhFgId, locationId = fx.LocFgId }
                }
            },
            $"so-133-{Guid.NewGuid():N}"));
        var soDoc = soWrapper.GetProperty("data").GetProperty("document");
        var soId = ReadLong(soDoc.GetProperty("id"));
        var soLineId = ReadLong(soDoc.GetProperty("lines")[0].GetProperty("id"));
        await SetGlobalParamAsync(app, fx.TenantId, InventoryParamKeys.EnableReservation, "true");

        // 3. 从销售订单下推工单并下达，直接完工入库 10 件 LOT-WO-RES（效期晚于 LOT-OLD-FREE）
        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", token, new
        {
            salesOrderId = soId,
            salesOrderLineId = soLineId,
            planQty = 10m,
            bomId = fx.BomId,
            workCenterId = fx.WorkCenterId,
            lineSideWarehouseId = fx.WhLineSideId
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woId}/release", token));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions/create-and-audit", token, new
        {
            workOrderId = woId,
            warehouseId = fx.WhFgId,
            locationId = fx.LocFgId,
            lotNo = "LOT-WO-RES",
            expireDate = DateTime.UtcNow.AddDays(90),
            qty = 10m
        }));

        // 4. 不传 sourceDocType/sourceDocId 时，LOT-WO-RES 全部被预留（可用=0），只返回自由批次 LOT-OLD-FREE
        var generalLots = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.FgLotId}&warehouseId={fx.WhFgId}",
            token));
        generalLots.GetArrayLength().Should().Be(1);
        generalLots[0].GetProperty("lotNo").GetString().Should().Be("LOT-OLD-FREE");

        // 5. 传入 sourceDocType=sal_order&sourceDocId={soId} 时，LOT-WO-RES 可见且置顶，reservedForSourceQty=10, available=10
        var soLots = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.FgLotId}&warehouseId={fx.WhFgId}&sourceDocType=sal_order&sourceDocId={soId}",
            token));
        soLots.GetArrayLength().Should().Be(2);
        soLots[0].GetProperty("lotNo").GetString().Should().Be("LOT-WO-RES");
        soLots[0].GetProperty("reservedForSourceQty").GetDecimal().Should().Be(10m);
        soLots[0].GetProperty("available").GetDecimal().Should().Be(10m);
        soLots[1].GetProperty("lotNo").GetString().Should().Be("LOT-OLD-FREE");
        soLots[1].GetProperty("reservedForSourceQty").GetDecimal().Should().Be(0m);

        // 6. sal_delivery 上下文直接扫批号 LOT-WO-RES（带上 sourceDocType/sourceDocId）应匹配成功并返回本单预留
        var scanRes = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new
            {
                value = "LOT-WO-RES",
                docType = SalesDocTypes.Delivery,
                sourceDocType = SalesDocTypes.Order,
                sourceDocId = soId,
                warehouseId = fx.WhFgId
            }));
        scanRes.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanRes.GetProperty("kind").GetString().Should().Be("lot");
        scanRes.GetProperty("lot").GetProperty("lotNo").GetString().Should().Be("LOT-WO-RES");
        scanRes.GetProperty("lot").GetProperty("available").GetDecimal().Should().Be(10m);
        scanRes.GetProperty("lot").GetProperty("reservedForSourceQty").GetDecimal().Should().Be(10m);
    }

    // ==================== #134: 扫纯物料码拦截空批号 + 领料校验与报错明细 ====================

    [Fact]
    public async Task Issue134_PdaScanPureMaterial_ShouldRejectLotAndUnitOnOutbound_AndAllowItemOrInbound()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var fx = await SeedBaseFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var outboundDocTypes = new[] { "sal_delivery", "oth_out", "inv_scrap", "inv_move", "inv_transfer", "mes_prod_issue" };
        foreach (var docType in outboundDocTypes)
        {
            var lotScan = await SendAndUnwrapOkAsync(client, Authorized(
                HttpMethod.Post,
                "/api/v1/pda/scan",
                token,
                new { value = fx.RmLotCode, docType }));
            lotScan.GetProperty("valid").GetBoolean().Should().BeFalse($"docType={docType}");
            lotScan.GetProperty("errorCode").GetString().Should().Be("lot_required");
            lotScan.GetProperty("reason").GetString().Should().Contain(fx.RmLotCode).And.Contain("批次").And.Contain("选批出库");
            lotScan.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();

            var unitScan = await SendAndUnwrapOkAsync(client, Authorized(
                HttpMethod.Post,
                "/api/v1/pda/scan",
                token,
                new { value = fx.RmUnitCode, docType }));
            unitScan.GetProperty("valid").GetBoolean().Should().BeFalse($"docType={docType}");
            unitScan.GetProperty("errorCode").GetString().Should().Be("unit_barcode_required");
            unitScan.GetProperty("reason").GetString().Should().Contain(fx.RmUnitCode).And.Contain("单品");
            unitScan.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();

            var itemScan = await SendAndUnwrapOkAsync(client, Authorized(
                HttpMethod.Post,
                "/api/v1/pda/scan",
                token,
                new { value = fx.RmItemCode, docType }));
            itemScan.GetProperty("valid").GetBoolean().Should().BeTrue($"item material allowed for docType={docType}");
        }

        // 入库与纯查询场景扫批次物料纯物料码不受影响
        var inboundScan = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = fx.RmLotCode, docType = "pur_receipt" }));
        inboundScan.GetProperty("valid").GetBoolean().Should().BeTrue();

        var queryScan = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/scan/{fx.RmLotCode}",
            token));
        queryScan.GetProperty("valid").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Issue134_AuditIssue_ShouldRejectEmptyLotForLotMaterial_AndExplainShortageWithLotWhLoc()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var fx = await SeedBaseFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgLotId,
            planQty = 5m,
            bomId = fx.BomId,
            workCenterId = fx.WorkCenterId,
            lineSideWarehouseId = fx.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));

        // 1. 批次料领料未指定批号 -> 审核抛出 422 明确提示
        var noLotDraft = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[]
            {
                new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, qty = 2m }
            }
        }));
        var noLotIssueId = ReadLong(noLotDraft.GetProperty("id"));
        var noLotAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{noLotIssueId}/audit", token, new { }));
        noLotAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        ReadErrorMessage(await noLotAuditRes.Content.ReadAsStringAsync())
            .Should().Contain(fx.RmLotCode).And.Contain("批次管控物料，领料必须指定批号");

        // 2. 批号 LOT-SHORT 在库 5、锁定 2 -> 可用 3；同单分两行共领 4 (2+2) -> 合并校验可用不足并指明物料、批号、仓库、库位
        await SeedStockAsync(app, fx.TenantId, fx.RmLotId, fx.WhMainId, fx.LocMainId, 5m, "LOT-SHORT");
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
            await kernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"r7-lock:{Guid.NewGuid():N}",
                SourcePage = "manual_lock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "LOCK-R7",
                Action = "lock",
                OccurredAt = DateTime.UtcNow,
                Commands =
                [
                    PostingCommand.Lock(
                        new InventoryDimensionKey(fx.RmLotId, fx.WhMainId, fx.LocMainId, "LOT-SHORT"),
                        2m,
                        InventoryLockReasons.AdminFreeze,
                        "复测锁定")
                ]
            });
        }

        var shortRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues/create-and-audit", token, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[]
            {
                new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-SHORT", qty = 2m },
                new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-SHORT", qty = 2m }
            }
        }));
        shortRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var shortMsg = ReadErrorMessage(await shortRes.Content.ReadAsStringAsync());
        shortMsg.Should().Contain(fx.RmLotCode);
        shortMsg.Should().Contain(fx.RmLotName);
        shortMsg.Should().Contain("批号：LOT-SHORT");
        shortMsg.Should().Contain($"仓库：{fx.WhMainName}");
        shortMsg.Should().Contain($"库位：{fx.LocMainName}");
        shortMsg.Should().Contain("当前可用 3");
        shortMsg.Should().Contain("本次领料 4");
    }

    // ==================== #135: 领料/退料/完工入库单事务原子 create-and-audit ====================

    [Fact]
    public async Task Issue135_CreateAndAuditEndpoints_ShouldEnforceDualPerms_RollbackZeroDraftOnFailure_AndCommitWhenValid()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var fx = await SeedBaseFixtureAsync(app);
        await SetGlobalParamAsync(app, fx.TenantId, "qm.gate.fqc_enabled", "true");

        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);

        // 创建并审核生效成品 FQC 检验方案，确保 qm.gate.fqc_enabled=true 时真正拦截未过 FQC 的完工入库
        var fqcPlanData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", adminToken, new
        {
            planCode = $"FQC-PLAN-{Guid.NewGuid():N}"[..16],
            planName = "成品FQC终检方案",
            stage = QmsStages.Fqc,
            materialId = fx.FgLotId,
            samplingMode = "fixed",
            inspectionLevel = "II",
            defaultAql = 1.0m,
            fixedSampleQty = 2m
        }));
        var fqcPlanId = ReadLong(fqcPlanData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{fqcPlanId}/audit", adminToken));

        await SeedStockAsync(app, fx.TenantId, fx.RmLotId, fx.WhMainId, fx.LocMainId, 30m, "LOT-RM-A1");

        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", adminToken, new
        {
            materialId = fx.FgLotId,
            planQty = 5m,
            bomId = fx.BomId,
            workCenterId = fx.WorkCenterId,
            lineSideWarehouseId = fx.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));

        // 1. 权限校验：仅有 create 无 audit 权限的用户调 3 个 create-and-audit 接口均应返回 403
        var createOnlyToken = await CreateScopedUserTokenAsync(
            app, client, fx.TenantId, fx.OrgId,
            [fx.WhMainId, fx.WhLineSideId, fx.WhFgId],
            [MesMaterialPermissions.IssueCreate, MesMaterialPermissions.ReturnCreate, MesCompletionPermissions.CompletionCreate]);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues/create-and-audit", createOnlyToken, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 2m } }
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/returns/create-and-audit", createOnlyToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 1m } }
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/completions/create-and-audit", createOnlyToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhFgId,
            locationId = fx.LocFgId,
            lotNo = "FG-LOT-FAIL",
            qty = 5m
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 领料 create-and-audit 审核失败（超领未填原因）-> 422 且数据库零草稿残留
        var badIssueRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues/create-and-audit", adminToken, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 15m } }
        }));
        badIssueRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                (await db.Queryable<MesProdIssue>().Where(x => x.WorkOrderId == woId && !x.IsDeleted).CountAsync()).Should().Be(0);
            }
        }

        // 3. 领料 create-and-audit 成功（10 件）-> 一步过账并扣减库存与增加 WIP
        var okIssue = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues/create-and-audit", adminToken, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 10m } }
        }));
        okIssue.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Audited);
        ReadLong(okIssue.GetProperty("postingId")).Should().BeGreaterThan(0);

        // 4. 退料 create-and-audit 审核失败（needInspect=true 且 autoPassInspect=false）-> 422 且零草稿残留
        var badRetRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/materials/returns/create-and-audit", adminToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            needInspect = true,
            autoPassInspect = false,
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 2m } }
        }));
        badRetRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                (await db.Queryable<MesProdReturn>().Where(x => x.WorkOrderId == woId && !x.IsDeleted).CountAsync()).Should().Be(0);
            }
        }

        // 5. 退料 create-and-audit 成功（needInspect=true, autoPassInspect=true）-> 退回 2 件，可用变为 22
        var okRet = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/returns/create-and-audit", adminToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            needInspect = true,
            autoPassInspect = true,
            remark = "退回多余物料",
            lines = new[] { new { materialId = fx.RmLotId, warehouseId = fx.WhMainId, locationId = fx.LocMainId, lotNo = "LOT-RM-A1", qty = 2m } }
        }));
        okRet.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Audited);
        okRet.GetProperty("inspectPassed").GetBoolean().Should().BeTrue();

        // 6. 完工入库 create-and-audit 失败（开启 FQC 门禁但无合格 FQC）-> 422 且数据库零草稿残留
        var badCompRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/completions/create-and-audit", adminToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhFgId,
            locationId = fx.LocFgId,
            lotNo = "FG-LOT-FAIL",
            qty = 4m
        }));
        badCompRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        long fqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                (await db.Queryable<MesCompletionReceipt>().Where(x => x.WorkOrderId == woId && !x.IsDeleted).CountAsync()).Should().Be(0);

                // 插入一张已通过 FQC 终检单用于后续原子完工入库
                var fqc = new QmStageInspection
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    InspectNo = $"FQC-{Guid.NewGuid():N}"[..14],
                    Stage = QmsStages.Fqc,
                    SubType = QmsStageInspectSubTypes.Fqc,
                    SourcePage = "mes_work_order",
                    SourceId = woId,
                    SourceNo = woData.GetProperty("woNo").GetString()!,
                    WorkOrderId = woId,
                    MaterialId = fx.FgLotId,
                    LotNo = "FG-LOT-OK1",
                    LotQty = 4m,
                    SampleQty = 4m,
                    QualifiedQty = 4m,
                    UnqualifiedQty = 0m,
                    Result = QmsStageInspectResults.Pass,
                    InspectorId = fx.AdminId,
                    InspectedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                fqcId = fqc.Id;
                await db.Insertable(fqc).ExecuteCommandAsync();
            }
        }

        // 7. 完工入库 create-and-audit 成功（已通过 FQC）-> 自动过账并写库存
        var okComp = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions/create-and-audit", adminToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhFgId,
            locationId = fx.LocFgId,
            lotNo = "FG-LOT-OK1",
            qty = 4m,
            fqcInspectionId = fqcId,
            fqcPassed = true
        }));
        okComp.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        ReadLong(okComp.GetProperty("postingId")).Should().BeGreaterThan(0);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var fgBal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.FgLotId && b.LotNo == "FG-LOT-OK1" && !b.IsDeleted)
                    .FirstAsync();
                fgBal.Should().NotBeNull();
                fgBal.OnHand.Should().Be(4m);
            }
        }
    }

    // ==================== #138: PDA 盘点待办保留待审核差异单信息 ====================

    [Fact]
    public async Task Issue138_StocktakeTodos_ShouldKeepPlanWithPendingDiff_AndReturnPendingDiffsWithSourceDocNo()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        var fx = await SeedBaseFixtureAsync(app);
        await SeedStockAsync(app, fx.TenantId, fx.RmItemId, fx.WhMainId, fx.LocMainId, 10m);

        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 提交并下发盘点计划
        var planSubmit = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/stk_plan/submit",
            token,
            new
            {
                warehouseId = fx.WhMainId,
                submitAndExecute = true,
                extraFields = new Dictionary<string, object?>
                {
                    ["scope"] = StocktakeScopes.Full,
                    ["freeze_enabled"] = false
                }
            },
            $"r7-stk-plan-{Guid.NewGuid():N}"));
        var planDoc = planSubmit.GetProperty("data").GetProperty("document");
        var planId = ReadLong(planDoc.GetProperty("id"));
        var planNo = planDoc.GetProperty("docNo").GetString()!;

        var planDetail = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/pda/documents/stk_plan/{planId}", token));
        var planLineId = ReadLong(planDetail.GetProperty("lines")[0].GetProperty("line").GetProperty("id"));

        // 2. 盘点录入差异数量（10 -> 8）并提交生成草稿差异单
        var countRes = await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/{planId}/count",
            token,
            new
            {
                submit = true,
                diffReason = "现场少两件",
                lines = new[] { new { lineId = planLineId, firstCountQty = 8m } }
            },
            $"r7-stk-cnt-{Guid.NewGuid():N}"));
        var diffDocId = ReadLong(countRes.GetProperty("diffDocId"));
        var diffDocNo = countRes.GetProperty("diffDocNo").GetString()!;

        // 3. 离开重进：stk_plan/todos 必须继续保留该盘点计划并附带 diffDocId/diffDocNo/diffDocStatus=0
        var planTodos = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_plan/todos", token));
        var matchedPlan = planTodos.GetProperty("items").EnumerateArray().FirstOrDefault(x => ReadLong(x.GetProperty("id")) == planId);
        matchedPlan.ValueKind.Should().Be(JsonValueKind.Object);
        matchedPlan.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Partial);
        ReadLong(matchedPlan.GetProperty("diffDocId")).Should().Be(diffDocId);
        matchedPlan.GetProperty("diffDocNo").GetString().Should().Be(diffDocNo);
        matchedPlan.GetProperty("diffDocStatus").GetInt32().Should().Be(DocStatuses.Draft);

        // 4. stk_diff/todos 必须返回该未审核差异单（含 sourceDocNo 与明细余量），绝不返回拉单候选混入
        var diffTodos = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_diff/todos", token));
        var diffItems = diffTodos.GetProperty("items").EnumerateArray().ToList();
        diffItems.Should().ContainSingle(x => ReadLong(x.GetProperty("id")) == diffDocId);
        var matchedDiff = diffItems.First(x => ReadLong(x.GetProperty("id")) == diffDocId);
        matchedDiff.GetProperty("docType").GetString().Should().Be("stk_diff");
        matchedDiff.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Draft);
        matchedDiff.GetProperty("sourceDocNo").GetString().Should().Be(planNo);
        matchedDiff.GetProperty("remainingQty").GetDecimal().Should().Be(2m);
        matchedDiff.GetProperty("lines").GetArrayLength().Should().Be(1);

        // 5. 仅 Confirm（DocStatus=1）时，二者仍应出现在待办中
        await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/stk_diff/{diffDocId}/actions/confirm",
            token,
            new { },
            $"r7-diff-confirm-{Guid.NewGuid():N}"));

        var planTodosConfirmed = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_plan/todos", token));
        var matchedPlanConf = planTodosConfirmed.GetProperty("items").EnumerateArray().FirstOrDefault(x => ReadLong(x.GetProperty("id")) == planId);
        matchedPlanConf.ValueKind.Should().Be(JsonValueKind.Object);
        matchedPlanConf.GetProperty("diffDocStatus").GetInt32().Should().Be(DocStatuses.Confirmed);

        var diffTodosConfirmed = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_diff/todos", token));
        diffTodosConfirmed.GetProperty("items").EnumerateArray()
            .Should().ContainSingle(x => ReadLong(x.GetProperty("id")) == diffDocId && x.GetProperty("docStatus").GetInt32() == DocStatuses.Confirmed);

        // 6. 差异单审核通过后，plan 与 diff 均从待办移除
        await SendAndUnwrapOkAsync(client, Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/stocktake/diffs/{diffDocId}/audit",
            token,
            new { diffReason = "盘点复核确认" },
            $"r7-diff-audit-{Guid.NewGuid():N}"));

        var planTodosAfter = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_plan/todos", token));
        planTodosAfter.GetProperty("items").EnumerateArray().Should().NotContain(x => ReadLong(x.GetProperty("id")) == planId);

        var diffTodosAfter = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/documents/stk_diff/todos", token));
        diffTodosAfter.GetProperty("items").EnumerateArray().Should().NotContain(x => ReadLong(x.GetProperty("id")) == diffDocId);
    }

    // ==================== #140: 工单列表与详情返回成品物料默认仓库与库位 ====================

    [Fact]
    public async Task Issue140_WorkOrderListAndDetail_ShouldReturnMaterialDefaultWarehouseAndLocation()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var fx = await SeedBaseFixtureAsync(app);

        var client = app.CreateClient();
        var token = await LoginAsync(client);

        var created = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.FgLotId,
            planQty = 6m,
            bomId = fx.BomId,
            workCenterId = fx.WorkCenterId,
            lineSideWarehouseId = fx.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(created.GetProperty("id"));
        var woNo = created.GetProperty("woNo").GetString()!;

        ReadLong(created.GetProperty("lineSideWarehouseId")).Should().Be(fx.WhLineSideId);
        ReadLong(created.GetProperty("materialDefaultWarehouseId")).Should().Be(fx.WhFgId);
        ReadLong(created.GetProperty("materialDefaultLocationId")).Should().Be(fx.LocFgId);

        var detail = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}", token));
        ReadLong(detail.GetProperty("materialDefaultWarehouseId")).Should().Be(fx.WhFgId);
        ReadLong(detail.GetProperty("materialDefaultLocationId")).Should().Be(fx.LocFgId);

        var list = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders?keyword={woNo}", token));
        var listItem = list.GetProperty("items").EnumerateArray().First(x => ReadLong(x.GetProperty("id")) == woId);
        ReadLong(listItem.GetProperty("lineSideWarehouseId")).Should().Be(fx.WhLineSideId);
        ReadLong(listItem.GetProperty("materialDefaultWarehouseId")).Should().Be(fx.WhFgId);
        ReadLong(listItem.GetProperty("materialDefaultLocationId")).Should().Be(fx.LocFgId);
    }
}
