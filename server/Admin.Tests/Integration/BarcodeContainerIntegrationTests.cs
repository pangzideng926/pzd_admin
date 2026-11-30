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
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class BarcodeContainerIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class BarcodeAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public BarcodeAppFactory()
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
                    services.AddBarcodeServices();
                });
            });

            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            BarcodeSchemaMigrator.InitializeTables(db);
            BarcodeSeeder.SeedAsync(db).GetAwaiter().GetResult();
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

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
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { tenantCode = "default", account, password, client = "web" });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private sealed record MasterFixture(
        long TenantId,
        MdUom UomPcs,
        MdUom UomKg,
        MdMaterial MatUnit,
        MdMaterial MatLotA,
        MdMaterial MatLotB,
        MdMaterial MatItem,
        MdWarehouse Wh1,
        MdLocation Loc1,
        MdLocation Loc2,
        MdWarehouse Wh2,
        MdLocation Wh2Loc1,
        MdContainerType PalletType,
        MdContainerType ToteType,
        MdContainerType CartonType,
        MdContainerType BoxType);

    private static async Task<MasterFixture> SeedMasterFixtureAsync(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();
            var tenantId = tenant.Id;
            var now = DateTime.UtcNow;

            var uomPcs = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "PCS",
                Name = "件",
                Precision = 0,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var uomKg = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "KG",
                Name = "千克",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdUom> { uomPcs, uomKg }).ExecuteCommandAsync();

            var matUnit = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "MAT-U-01",
                Name = "伺服电机",
                Spec = "750W",
                ControlType = MaterialControlTypes.Unit,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomPcs.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matLotA = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "MAT-L-A",
                Name = "树脂原料A",
                Spec = "25KG",
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomKg.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matLotB = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "MAT-L-B",
                Name = "树脂原料B",
                Spec = "25KG",
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomKg.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var matItem = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "MAT-I-01",
                Name = "散装螺钉",
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uomPcs.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { matUnit, matLotA, matLotB, matItem }).ExecuteCommandAsync();

            var wh1 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "WH-01",
                Name = "一号原料仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2 = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "WH-02",
                Name = "二号成品仓",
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
                TenantId = tenantId,
                WarehouseId = wh1.Id,
                Code = "LOC-01-A",
                Name = "一仓A01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WarehouseId = wh1.Id,
                Code = "LOC-01-B",
                Name = "一仓B01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var wh2Loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WarehouseId = wh2.Id,
                Code = "LOC-02-A",
                Name = "二仓A01",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1, loc2, wh2Loc1 }).ExecuteCommandAsync();

            var palletType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "CT-PALLET",
                Name = "标准托盘",
                Kind = ContainerKinds.Pallet,
                CapacityMode = ContainerCapacityModes.BarcodeCount,
                Capacity = 2m,
                AllowNested = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var toteType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "CT-TOTE",
                Name = "周转箱",
                Kind = ContainerKinds.Tote,
                CapacityMode = ContainerCapacityModes.Qty,
                Capacity = 50m,
                AllowNested = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var cartonType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "CT-CARTON",
                Name = "不可嵌套纸箱",
                Kind = ContainerKinds.Carton,
                CapacityMode = ContainerCapacityModes.BarcodeCount,
                Capacity = 5m,
                AllowNested = false,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var boxType = new MdContainerType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "CT-BOX",
                Name = "可嵌套小箱",
                Kind = ContainerKinds.Other,
                CapacityMode = ContainerCapacityModes.BarcodeCount,
                Capacity = 5m,
                AllowNested = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdContainerType> { palletType, toteType, cartonType, boxType }).ExecuteCommandAsync();

            return new MasterFixture(
                tenantId, uomPcs, uomKg, matUnit, matLotA, matLotB, matItem,
                wh1, loc1, loc2, wh2, wh2Loc1,
                palletType, toteType, cartonType, boxType);
        }
    }

    [Fact]
    public async Task Seeder_ShouldBeIdempotent_CreateMenusRulesTemplates_And_Enforce403()
    {
        using var app = new BarcodeAppFactory();
        var client = app.CreateClient();

        // 再次调用 BarcodeSeeder 应完全幂等
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await BarcodeSeeder.SeedAsync(db);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenants = await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).ToListAsync();
                tenants.Should().HaveCountGreaterThanOrEqualTo(2);

                var barcodeMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.Path != null && m.Path.StartsWith("/barcode"))
                    .ToListAsync();
                barcodeMenus.Select(m => m.Path).Should().BeEquivalentTo(
                [
                    "/barcode",
                    "/barcode/generate",
                    "/barcode/records",
                    "/barcode/containers"
                ]);

                foreach (var tenant in tenants)
                {
                    var rules = await db.Queryable<SysSerialRule>()
                        .Where(r => r.TenantId == tenant.Id && !r.IsDeleted)
                        .Select(r => r.Code)
                        .ToListAsync();
                    rules.Should().Contain(
                    [
                        BarcodeSerialRuleCodes.UnitBarcode,
                        BarcodeSerialRuleCodes.LotBarcode,
                        BarcodeSerialRuleCodes.ContainerBarcode,
                        BarcodeSerialRuleCodes.LotNo,
                        BarcodeSerialRuleCodes.GenerateBatchNo
                    ]);

                    var templates = await db.Queryable<PrintTemplate>()
                        .Where(t => t.TenantId == tenant.Id && !t.IsDeleted)
                        .ToListAsync();
                    templates.Select(t => t.Code).Should().Contain(
                    [
                        "bc_unit_label",
                        "bc_lot_label",
                        "bc_container_label"
                    ]);
                    templates.First(t => t.Code == "bc_unit_label").TemplateType.Should().Be(PrintTemplateTypes.UnitLabel);
                    templates.First(t => t.Code == "bc_lot_label").TemplateType.Should().Be(PrintTemplateTypes.LotLabel);
                    templates.First(t => t.Code == "bc_container_label").TemplateType.Should().Be(PrintTemplateTypes.ContainerLabel);
                }

                // 创建一个仅拥有查询权限的普通角色用户，验证 403 拦截
                var defaultTenant = tenants.First(t => t.Code == "default");
                var rootOrg = await db.Queryable<SysOrg>()
                    .Where(o => o.TenantId == defaultTenant.Id && !o.IsDeleted)
                    .FirstAsync();

                var selectMenu = barcodeMenus.First(m => m.Path == "/barcode/records");
                var viewerRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "条码只读员",
                    Code = "bc_viewer",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(viewerRole).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    RoleId = viewerRole.Id,
                    MenuId = selectMenu.Id,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();

                var viewerUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "bc_viewer_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                    Name = "只读员",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(viewerUser).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = viewerUser.Id,
                    RoleId = viewerRole.Id,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        // 管理员登录验证 /auth/me 权限点完整
        var adminToken = await LoginAsync(client);
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var perms = (await meRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms.Should().Contain(
        [
            "barcode:generate:create",
            "barcode:barcode:select",
            "barcode:barcode:other",
            "lc:barcode:action:void",
            "lc:barcode:action:split",
            "lc:barcode:action:merge",
            "lc:barcode:action:replace",
            "barcode:container:update"
        ]);

        // 只读用户登录：可读列表与扫码，写操作返回 403
        var viewerToken = await LoginAsync(client, "bc_viewer_user", "Pass@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/barcodes", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/scan/UNKNOWN-CODE", viewerToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", viewerToken, new
        {
            kind = "lot",
            materialId = 1,
            totalQty = 10
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/B-1/actions/void", viewerToken, new { })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", viewerToken, new
        {
            containerTypeId = 1,
            count = 1
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BarcodeApi_Generate1000_PrintRecord_Reprint_Void_Split_Merge_Replace_And_Idempotency_ShouldWork()
    {
        using var app = new BarcodeAppFactory();
        var client = app.CreateClient();
        var fx = await SeedMasterFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        // 1. 生成 1000 张批号码 + Idempotency-Key 头幂等重放
        var genRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/barcodes/generate",
            token,
            new
            {
                previewOnly = false,
                kind = "lot",
                materialId = fx.MatLotA.Id,
                lotNo = "LOT-INT-1000",
                totalQty = 1000m,
                perPackQty = 1m
            },
            idempotencyKey: "api-gen-1000"));
        genRes.StatusCode.Should().Be(HttpStatusCode.OK, await genRes.Content.ReadAsStringAsync());
        var genData = (await genRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        genData.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        genData.GetProperty("packCount").GetInt32().Should().Be(1000);
        var barcodesArr = genData.GetProperty("barcodes").EnumerateArray().ToList();
        barcodesArr.Should().HaveCount(1000);
        var firstCode = barcodesArr[0].GetProperty("code").GetString()!;
        var secondCode = barcodesArr[1].GetProperty("code").GetString()!;
        var thirdCode = barcodesArr[2].GetProperty("code").GetString()!;

        var replayGenRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/barcodes/generate",
            token,
            new
            {
                previewOnly = false,
                kind = "lot",
                materialId = fx.MatLotA.Id,
                lotNo = "LOT-INT-1000",
                totalQty = 1000m,
                perPackQty = 1m
            },
            idempotencyKey: "api-gen-1000"));
        replayGenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replayGenRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 2. 打印登记与补打（不改 FlowStatus / ValidStatus）
        var printRecordRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/barcodes/print-record",
            token,
            new { codes = new[] { firstCode, secondCode }, copies = 1, remark = "首打" }));
        printRecordRes.StatusCode.Should().Be(HttpStatusCode.OK, await printRecordRes.Content.ReadAsStringAsync());

        var batchesRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/barcodes/batches?page=1&pageSize=10", token));
        batchesRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var batchItem = (await batchesRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().First();
        batchItem.GetProperty("printedCount").GetInt32().Should().Be(2);

        var reprintRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(firstCode)}/actions/reprint",
            token,
            new { templateCode = "bc_lot_label", copies = 2, remark = "破损补打" },
            idempotencyKey: "api-reprint-1"));
        reprintRes.StatusCode.Should().Be(HttpStatusCode.OK, await reprintRes.Content.ReadAsStringAsync());
        var reprintData = (await reprintRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        reprintData.GetProperty("barcode").GetProperty("printCount").GetInt32().Should().Be(3);
        reprintData.GetProperty("barcode").GetProperty("flowStatus").GetString().Should().Be("created");
        reprintData.GetProperty("barcode").GetProperty("validStatus").GetString().Should().Be("normal");
        reprintData.GetProperty("printRequest").GetProperty("isReprint").GetBoolean().Should().BeTrue();

        // 3. 作废规则：created 可作废，received/in_stock 返回 422
        var voidCreatedRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(thirdCode)}/actions/void",
            token,
            new { reason = "多余标签" },
            idempotencyKey: "api-void-3"));
        voidCreatedRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await voidCreatedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcode").GetProperty("validStatus").GetString().Should().Be("void");

        // 再生成一批较大数量批号码用于拆分/合并/换码与状态守卫
        var opGenRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/barcodes/generate",
            token,
            new
            {
                previewOnly = false,
                kind = "lot",
                materialId = fx.MatLotA.Id,
                lotNo = "LOT-OP-01",
                totalQty = 100m,
                perPackQty = 50m
            }));
        opGenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var opBarcodes = (await opGenRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes").EnumerateArray().ToList();
        var opCode1 = opBarcodes[0].GetProperty("code").GetString()!;
        var opCode2 = opBarcodes[1].GetProperty("code").GetString()!;
        var opId1 = long.Parse(opBarcodes[0].GetProperty("id").GetString()!);
        var opId2 = long.Parse(opBarcodes[1].GetProperty("id").GetString()!);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        FlowStatus = BarcodeFlowStatuses.Received,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id
                    })
                    .Where(b => b.Id == opId1)
                    .ExecuteCommandAsync();

                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id
                    })
                    .Where(b => b.Id == opId2)
                    .ExecuteCommandAsync();
            }
        }

        // received 与 in_stock 均拒绝作废 422
        (await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(opCode1)}/actions/void",
            token,
            new { reason = "尝试作废暂收" }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(opCode2)}/actions/void",
            token,
            new { reason = "尝试作废在库" }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 4. 拆分（带 Idempotency-Key）+ 幂等重放
        var splitRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(opCode2)}/actions/split",
            token,
            new { splitQty = 20m, remark = "分包" },
            idempotencyKey: "api-split-1"));
        splitRes.StatusCode.Should().Be(HttpStatusCode.OK, await splitRes.Content.ReadAsStringAsync());
        var splitChildCode = (await splitRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcode").GetProperty("code").GetString()!;

        var splitReplay = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(opCode2)}/actions/split",
            token,
            new { splitQty = 20m, remark = "分包" },
            idempotencyKey: "api-split-1"));
        (await splitReplay.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("duplicated").GetBoolean().Should().BeTrue();

        // 5. 合并（将 opCode2 剩余 30 与 splitChildCode 20 合并为 50）
        var mergeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(opCode2)}/actions/merge",
            token,
            new { codes = new[] { opCode2, splitChildCode }, remark = "合包" },
            idempotencyKey: "api-merge-1"));
        mergeRes.StatusCode.Should().Be(HttpStatusCode.OK, await mergeRes.Content.ReadAsStringAsync());
        var mergedData = (await mergeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("barcode");
        var mergedCode = mergedData.GetProperty("code").GetString()!;
        mergedData.GetProperty("qty").GetDecimal().Should().Be(50m);

        // 6. 换码 + 详情追溯链核验
        var replaceRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/barcodes/{Uri.EscapeDataString(mergedCode)}/actions/replace",
            token,
            new { reason = "标签磨损" },
            idempotencyKey: "api-replace-1"));
        replaceRes.StatusCode.Should().Be(HttpStatusCode.OK, await replaceRes.Content.ReadAsStringAsync());
        var replacedCode = (await replaceRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcode").GetProperty("code").GetString()!;

        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/barcodes/{Uri.EscapeDataString(replacedCode)}", token));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var detailData = (await detailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        detailData.GetProperty("parents").EnumerateArray().Should().ContainSingle(p =>
            p.GetProperty("relatedCode").GetString() == mergedCode
            && p.GetProperty("type").GetString() == "replace");
        detailData.GetProperty("logs").EnumerateArray().Should().ContainSingle(l =>
            l.GetProperty("action").GetString() == "replace");
    }

    [Fact]
    public async Task ContainerApi_Pack7Validations_Unpack_Transfer_DocMovement_And_Scan_ShouldWork()
    {
        using var app = new BarcodeAppFactory();
        var client = app.CreateClient();
        var fx = await SeedMasterFixtureAsync(app.Factory.Services);
        var token = await LoginAsync(client);

        // 1. 批量生成容器（托盘/周转箱/不可嵌套纸箱/可嵌套小箱）
        async Task<List<string>> GenContainersAsync(long typeId, int count)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/containers/generate", token, new
            {
                containerTypeId = typeId,
                count,
                remark = "测试生成容器"
            }));
            res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
            return (await res.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("data").EnumerateArray()
                .Select(c => c.GetProperty("code").GetString()!)
                .ToList();
        }

        var pallets = await GenContainersAsync(fx.PalletType.Id, 2); // CapacityMode=barcode_count, Cap=2, AllowNested=true
        var totes = await GenContainersAsync(fx.ToteType.Id, 2);     // CapacityMode=qty, Cap=50, AllowNested=true
        var cartons = await GenContainersAsync(fx.CartonType.Id, 1); // AllowNested=false
        var boxes = await GenContainersAsync(fx.BoxType.Id, 2);      // AllowNested=true

        var pallet1 = pallets[0];
        var pallet2 = pallets[1];
        var tote1 = totes[0];
        var tote2 = totes[1];
        var carton1 = cartons[0];
        var box1 = boxes[0];
        var box2 = boxes[1];

        // 准备条码：A1/A2/A3 (MatLotA, qty 20 each), B1 (MatLotB, qty 10), CreatedBc, VoidBc
        var genARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            kind = "lot",
            materialId = fx.MatLotA.Id,
            lotNo = "LOT-C-A",
            totalQty = 80m,
            perPackQty = 20m
        }));
        var aList = (await genARes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes").EnumerateArray()
            .Select(x => (Code: x.GetProperty("code").GetString()!, Id: long.Parse(x.GetProperty("id").GetString()!)))
            .ToList();

        var genBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            kind = "lot",
            materialId = fx.MatLotB.Id,
            lotNo = "LOT-C-B",
            totalQty = 10m,
            perPackQty = 10m
        }));
        var b1 = (await genBRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes").EnumerateArray()
            .Select(x => (Code: x.GetProperty("code").GetString()!, Id: long.Parse(x.GetProperty("id").GetString()!)))
            .First();

        var genCreatedRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/barcodes/generate", token, new
        {
            kind = "lot",
            materialId = fx.MatLotA.Id,
            lotNo = "LOT-C-NEW",
            totalQty = 10m,
            perPackQty = 10m
        }));
        var createdCode = (await genCreatedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("barcodes").EnumerateArray().First()
            .GetProperty("code").GetString()!;

        // 置 A0/A1/A2 在 WH1-LOC1，A3 在 WH1-LOC2，B1 在 WH1-LOC1；box2 置停用；发布一个测试低代码单据页面用于 Scan 识别
        long tote1Id;
        long box2Id;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id
                    })
                    .Where(b => b.Id == aList[0].Id || b.Id == aList[1].Id || b.Id == b1.Id)
                    .ExecuteCommandAsync();

                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        FlowStatus = BarcodeFlowStatuses.Received,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc1.Id
                    })
                    .Where(b => b.Id == aList[2].Id)
                    .ExecuteCommandAsync();

                await db.Updateable<BcBarcode>()
                    .SetColumns(b => new BcBarcode
                    {
                        FlowStatus = BarcodeFlowStatuses.InStock,
                        WarehouseId = fx.Wh1.Id,
                        LocationId = fx.Loc2.Id
                    })
                    .Where(b => b.Id == aList[3].Id)
                    .ExecuteCommandAsync();

                tote1Id = (await db.Queryable<BcContainer>().Where(c => c.Code == tote1).FirstAsync()).Id;
                box2Id = (await db.Queryable<BcContainer>().Where(c => c.Code == box2).FirstAsync()).Id;
                await db.Updateable<BcContainer>()
                    .SetColumns(c => c.Status == ContainerStatuses.Disabled)
                    .Where(c => c.Id == box2Id)
                    .ExecuteCommandAsync();
            }
        }

        // 校验 1: 状态校验（created 条码拒绝 422；停用容器拒绝 422）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{tote1}/pack", token, new
        {
            targetCodes = new[] { createdCode }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{box2}/pack", token, new
        {
            targetCodes = new[] { aList[0].Code }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 校验 2 & 4: tote1 (qty cap=50) 装入 A0(20) + A1(20) -> 成功采用 WH1-LOC1 并设为 in_use；再装 A2(20) 超容量 (60 > 50) -> 422
        var packToteRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{tote1}/pack",
            token,
            new { targetCodes = new[] { aList[0].Code, aList[1].Code }, remark = "装入两袋" },
            idempotencyKey: "pack-tote-1"));
        packToteRes.StatusCode.Should().Be(HttpStatusCode.OK, await packToteRes.Content.ReadAsStringAsync());
        var toteDetail = (await packToteRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        toteDetail.GetProperty("container").GetProperty("status").GetString().Should().Be("in_use");
        toteDetail.GetProperty("container").GetProperty("warehouseId").GetString().Should().Be(fx.Wh1.Id.ToString());
        toteDetail.GetProperty("container").GetProperty("locationId").GetString().Should().Be(fx.Loc1.Id.ToString());
        toteDetail.GetProperty("container").GetProperty("totalQty").GetDecimal().Should().Be(40m);

        // 容量超限 (40 + 20 > 50) -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{tote1}/pack", token, new
        {
            targetCodes = new[] { aList[2].Code }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 校验 5: 混装关闭时，往 tote1 装入 MatLotB (B1, qty 10) -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{tote1}/pack", token, new
        {
            targetCodes = new[] { b1.Code }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 校验 3: A0 已在 tote1 内，不能直接装入 pallet1 -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{pallet1}/pack", token, new
        {
            targetCodes = new[] { aList[0].Code }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 校验 2: pallet1 装入不同仓位 A3(WH1-LOC2) 与 tote1(WH1-LOC1) -> 先装 tote1，再装 A3 应被 422 拒绝
        var packPalletWithTote = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{pallet1}/pack",
            token,
            new { targetCodes = new[] { tote1 } }));
        packPalletWithTote.StatusCode.Should().Be(HttpStatusCode.OK, await packPalletWithTote.Content.ReadAsStringAsync());

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{pallet1}/pack", token, new
        {
            targetCodes = new[] { aList[3].Code }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 校验 6 & 7: 3 层嵌套与第 4 层拒绝 + 不可嵌套拒绝 + 防环
        // pallet1 (L1) -> tote1 (L2) -> box1 (L3) 允许
        var packBoxIntoTote = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{tote1}/pack",
            token,
            new { targetCodes = new[] { box1 } }));
        packBoxIntoTote.StatusCode.Should().Be(HttpStatusCode.OK, await packBoxIntoTote.Content.ReadAsStringAsync());

        // 防环：不能把祖先 pallet1 装入后代 box1 -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{box1}/pack", token, new
        {
            targetCodes = new[] { pallet1 }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 第 4 层拒绝：tote2 装入 box1 会形成 pallet1 -> tote1 -> box1 -> tote2 (4层) -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{box1}/pack", token, new
        {
            targetCodes = new[] { tote2 }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 不可嵌套容器 carton1 (AllowNested=false) 试图装入 tote2 -> 422
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{carton1}/pack", token, new
        {
            targetCodes = new[] { tote2 }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 打开仓库级参数 barcode.container_allow_mixed = true 后，允许混装 B1
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var paramResolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();
            using (db.WithoutTenantFilter())
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Key = "barcode.container_allow_mixed",
                    ScopeType = ParamScopeTypes.Warehouse,
                    ScopeId = fx.Wh1.Id,
                    Value = "true",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
            paramResolver.InvalidateCache(fx.TenantId, "barcode.container_allow_mixed");
        }

        var mixedPackRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{tote1}/pack",
            token,
            new { targetCodes = new[] { b1.Code } }));
        mixedPackRes.StatusCode.Should().Be(HttpStatusCode.OK, await mixedPackRes.Content.ReadAsStringAsync());

        // 拆出 box1 并将其装入 B1 所在层级以验证 3 层扫码展开（先将 B1 转箱到 box1，再在扫码解析 pallet1 时展开 A0, A1, B1）
        // 目前 box1 在 tote1 下（第 3 层），先把 A0 从 tote1 转箱到 box1 (第 3 层)
        var transferToBoxRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/containers/{tote1}/transfer",
            token,
            new { toContainerCode = box1, targetCodes = new[] { aList[0].Code }, remark = "转入第3层小箱" }));
        transferToBoxRes.StatusCode.Should().Be(HttpStatusCode.OK, await transferToBoxRes.Content.ReadAsStringAsync());

        // 验证扫码解析 pallet1 返回完整递归内容物 (A0, A1, B1)
        var scanPalletRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/scan/{pallet1}", token));
        scanPalletRes.StatusCode.Should().Be(HttpStatusCode.OK, await scanPalletRes.Content.ReadAsStringAsync());
        var scanPalletData = (await scanPalletRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scanPalletData.GetProperty("matched").GetBoolean().Should().BeTrue();
        scanPalletData.GetProperty("kind").GetString().Should().Be("container");
        var expandedCodes = scanPalletData.GetProperty("expandedBarcodes").EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()!)
            .ToList();
        expandedCodes.Should().BeEquivalentTo([aList[0].Code, aList[1].Code, b1.Code]);

        // 验证扫码解析物料、库位、单据、未知
        var scanMatRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/scan/{fx.MatUnit.Code}", token));
        (await scanMatRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("kind").GetString().Should().Be("material");

        var scanLocRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/scan/{fx.Loc1.Code}", token));
        (await scanLocRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("kind").GetString().Should().Be("location");

        // 发布一个低代码单据页面并插入一条记录，验证 scan 识别 document
        var lcConfig = new PageConfig
        {
            Basic = new PageBasicConfig { Code = "test_scan_doc", Name = "扫码测试单", Category = "business", Storage = "auto", Layout = "single", Audit = "confirmAudit" },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "doc_no", Label = "单号", DataType = "string", Length = 64, Control = "input", Required = true }
                ]
            },
            Actions = [new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true }],
            Menu = new PageMenuConfig { ParentId = "0", Sort = 99, Client = "All" }
        };
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config = lcConfig }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var pageId = (await createPageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", token, new { confirmDestructive = false })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var createDocRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/test_scan_doc", token, new { doc_no = "DOC-SCAN-999" }));
        createDocRes.StatusCode.Should().Be(HttpStatusCode.OK, await createDocRes.Content.ReadAsStringAsync());

        var scanDocRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/scan/DOC-SCAN-999", token));
        var scanDocData = (await scanDocRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scanDocData.GetProperty("matched").GetBoolean().Should().BeTrue();
        scanDocData.GetProperty("kind").GetString().Should().Be("document");
        scanDocData.GetProperty("document").GetProperty("pageCode").GetString().Should().Be("test_scan_doc");
        scanDocData.GetProperty("document").GetProperty("docNo").GetString().Should().Be("DOC-SCAN-999");

        var scanUnknownRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/scan/NOT-EXIST-999", token));
        var scanUnknownData = (await scanUnknownRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scanUnknownData.GetProperty("matched").GetBoolean().Should().BeFalse();
        scanUnknownData.GetProperty("kind").GetString().Should().Be("unknown");

        // 验证转箱与拆空清仓位：把 pallet2 装入 A2，然后全转箱到 tote2，pallet2 应变为 empty 且清仓位
        var packP2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{pallet2}/pack", token, new
        {
            targetCodes = new[] { aList[2].Code }
        }));
        packP2Res.StatusCode.Should().Be(HttpStatusCode.OK);

        var transferRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{pallet2}/transfer", token, new
        {
            toContainerCode = tote2,
            transferAll = true,
            remark = "整箱转移"
        }));
        transferRes.StatusCode.Should().Be(HttpStatusCode.OK, await transferRes.Content.ReadAsStringAsync());
        var transferData = (await transferRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        transferData.GetProperty("fromContainer").GetProperty("status").GetString().Should().Be("empty");
        transferData.GetProperty("fromContainer").GetProperty("warehouseId").ValueKind.Should().Be(JsonValueKind.Null);
        transferData.GetProperty("fromContainer").GetProperty("locationId").ValueKind.Should().Be(JsonValueKind.Null);
        transferData.GetProperty("toContainer").GetProperty("status").GetString().Should().Be("in_use");
        transferData.GetProperty("toContainer").GetProperty("warehouseId").GetString().Should().Be(fx.Wh1.Id.ToString());

        // 测试 ApplyDocumentMovementAsync：全移跟随到 WH2-LOC1；部分移动自动拆箱并记 unpack 履历
        using (var scope = app.Factory.Services.CreateScope())
        {
            using var _tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var containerSvc = scope.ServiceProvider.GetRequiredService<IContainerService>();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

            var pallet1Entity = await db.Queryable<BcContainer>().Where(c => c.Code == pallet1).FirstAsync();
            var expanded = await containerSvc.ExpandContainerBarcodesAsync(fx.TenantId, pallet1Entity.Id);
            expanded.Select(b => b.Code).Should().BeEquivalentTo([aList[0].Code, aList[1].Code, b1.Code]);

            // 全移跟随到 WH2-LOC1
            await containerSvc.ApplyDocumentMovementAsync(new ContainerDocumentMovementRequest(
                fx.TenantId,
                pallet1Entity.Id,
                expanded.Select(b => b.Id).ToList(),
                fx.Wh2.Id,
                fx.Wh2Loc1.Id,
                DocPage: "inv_move",
                DocId: 9001,
                DocNo: "MOV-001",
                Remark: "整托盘移库"));

            var palletAfterFullMove = await containerSvc.GetDetailAsync(pallet1);
            palletAfterFullMove.Container.WarehouseId.Should().Be(fx.Wh2.Id);
            palletAfterFullMove.Container.LocationId.Should().Be(fx.Wh2Loc1.Id);
            palletAfterFullMove.ExpandedBarcodes.Should().HaveCount(3);

            // 部分移动仅移动 B1：B1 自动从 tote1 拆出并写 unpack 履历，其余 A0/A1 留在容器内
            await containerSvc.ApplyDocumentMovementAsync(new ContainerDocumentMovementRequest(
                fx.TenantId,
                pallet1Entity.Id,
                [b1.Id],
                fx.Wh1.Id,
                fx.Loc2.Id,
                DocPage: "inv_move",
                DocId: 9002,
                DocNo: "MOV-002",
                Remark: "部分拆零移库"));

            var b1AfterPartial = await db.Queryable<BcBarcode>().Where(b => b.Id == b1.Id).FirstAsync();
            b1AfterPartial.ContainerId.Should().BeNull();
            var b1UnpackLogs = await db.Queryable<BcBarcodeLog>()
                .Where(l => l.BarcodeId == b1.Id && l.Action == BarcodeActions.Unpack && l.DocNo == "MOV-002")
                .ToListAsync();
            b1UnpackLogs.Should().ContainSingle();

            var tote1Logs = await db.Queryable<BcContainerLog>()
                .Where(l => l.ContainerId == tote1Id && l.Action == ContainerLogActions.Unpack && l.TargetCode == b1.Code)
                .ToListAsync();
            tote1Logs.Should().ContainSingle();
        }

        // 测试拆箱 API：将 tote2 全部拆箱后状态变 empty 且清空仓位
        var unpackRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/containers/{tote2}/unpack", token, new
        {
            unpackAll = true,
            remark = "全部拆箱"
        }));
        unpackRes.StatusCode.Should().Be(HttpStatusCode.OK, await unpackRes.Content.ReadAsStringAsync());
        var unpackData = (await unpackRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        unpackData.GetProperty("container").GetProperty("status").GetString().Should().Be("empty");
        unpackData.GetProperty("container").GetProperty("warehouseId").ValueKind.Should().Be(JsonValueKind.Null);
        unpackData.GetProperty("container").GetProperty("locationId").ValueKind.Should().Be(JsonValueKind.Null);
        unpackData.GetProperty("items").EnumerateArray().Should().BeEmpty();
    }
}
