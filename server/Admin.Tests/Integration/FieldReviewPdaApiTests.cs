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
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Pda;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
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
/// 现场评审 Wave 1 PDA 后端接口集成测试（#104, #107, #108, #109, #116, #118, #120）。
/// </summary>
public sealed class FieldReviewPdaApiTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class FieldReviewAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public FieldReviewAppFactory()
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
                    services.AddQualityServices();
                    services.AddQmsEngineServices();
                    services.AddQmsClosedLoopServices();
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
            QualitySchemaMigrator.InitializeTables(db);
            QmsEngineSchemaMigrator.InitializeTables(db);
            QmsClosedLoopSchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
            await SalesSeeder.SeedAsync(db);
            await OtherScrapSeeder.SeedAsync(db);
            await TransferSeeder.SeedAsync(db);
            await StocktakeSeeder.SeedAsync(db);
            await QualitySeeder.SeedAsync(db);
            await QmsEngineSeeder.SeedAsync(db);
            await QmsClosedLoopSeeder.SeedAsync(db);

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

    private sealed record TestFixture(
        long TenantId,
        long OrgId,
        long UomId,
        long Wh1Id,
        string Wh1Code,
        long Loc1Id,
        long Wh2Id,
        long Loc2Id,
        long SupplierId,
        long CustomerId,
        long ExemptMaterialId,
        string ExemptMaterialCode,
        long RequiredMaterialId,
        string RequiredMaterialCode,
        long StrictMaterialId,
        string StrictMaterialCode,
        long LotMaterialId,
        string LotMaterialCode);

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

    private static string ReadMessage(string raw)
        => JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("message").GetString() ?? string.Empty;

    private static async Task<TestFixture> SeedFixtureAsync(FieldReviewAppFactory app)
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
                Precision = 2,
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
                Code = $"WH1-{Guid.NewGuid():N}"[..14],
                Name = "主仓库",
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
                Code = $"WH2-{Guid.NewGuid():N}"[..14],
                Name = "二号仓",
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

            var supplier = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"SUP-{Guid.NewGuid():N}"[..14],
                Name = "测试供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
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
            await db.Insertable(new List<MdPartner> { supplier, customer }).ExecuteCommandAsync();

            var exemptMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"RM-EX-{Guid.NewGuid():N}"[..14],
                Name = "免检电阻",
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
            var requiredMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"RM-RQ-{Guid.NewGuid():N}"[..14],
                Name = "需检电容",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Required,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var strictMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"RM-ST-{Guid.NewGuid():N}"[..14],
                Name = "严控芯片",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Strict,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var lotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = $"FG-LOT-{Guid.NewGuid():N}"[..14],
                Name = "批号成品",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh1.Id,
                DefaultLocationId = loc1.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdMaterial> { exemptMat, requiredMat, strictMat, lotMat }).ExecuteCommandAsync();

            return new TestFixture(
                tenant.Id,
                orgId,
                uom.Id,
                wh1.Id,
                wh1.Code,
                loc1.Id,
                wh2.Id,
                loc2.Id,
                supplier.Id,
                customer.Id,
                exemptMat.Id,
                exemptMat.Code,
                requiredMat.Id,
                requiredMat.Code,
                strictMat.Id,
                strictMat.Code,
                lotMat.Id,
                lotMat.Code);
        }
    }

    private static async Task<string> CreateScopedUserTokenAsync(
        FieldReviewAppFactory app,
        HttpClient client,
        TestFixture fx,
        IEnumerable<string> permissionCodes,
        IReadOnlyList<long>? allowedWarehouseIds = null)
    {
        var account = $"usr_{Guid.NewGuid():N}"[..16];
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
                    Code = $"R-{Guid.NewGuid():N}"[..14],
                    Name = "PDA专项测试角色",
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

    private static async Task<(long ReceiveId, string ReceiveDocNo)> CreateAuditedReceiveFromOrderAsync(
        HttpClient client,
        string token,
        TestFixture fx,
        params (long MaterialId, decimal Qty)[] lines)
    {
        var poLines = lines.Select((l, idx) => new
        {
            sort = idx + 1,
            materialId = l.MaterialId,
            uomId = fx.UomId,
            qty = l.Qty,
            warehouseId = fx.Wh1Id,
            locationId = fx.Loc1Id
        }).ToArray();

        var poRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = poLines
            },
            $"po-helper-{Guid.NewGuid():N}"));
        var poRaw = await poRes.Content.ReadAsStringAsync();
        poRes.StatusCode.Should().Be(HttpStatusCode.OK, poRaw);
        var poDoc = JsonSerializer.Deserialize<JsonElement>(poRaw, JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poLineIds = poDoc.GetProperty("lines").EnumerateArray().Select(l => ReadLong(l.GetProperty("id"))).ToList();

        var rcvLines = lines.Select((l, idx) => new
        {
            sort = idx + 1,
            materialId = l.MaterialId,
            uomId = fx.UomId,
            qty = l.Qty,
            warehouseId = fx.Wh1Id,
            locationId = fx.Loc1Id,
            sourcePage = PurchaseDocTypes.Order,
            sourceId = poId,
            sourceLineId = poLineIds[idx]
        }).ToArray();

        var rcvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = rcvLines
            },
            $"rcv-helper-{Guid.NewGuid():N}"));
        var rcvRaw = await rcvRes.Content.ReadAsStringAsync();
        rcvRes.StatusCode.Should().Be(HttpStatusCode.OK, rcvRaw);
        var rcvWrapper = JsonSerializer.Deserialize<JsonElement>(rcvRaw, JsonOptions).GetProperty("data");
        var rcvDoc = rcvWrapper.GetProperty("data").GetProperty("document");
        var rcvDocNo = rcvDoc.GetProperty("docNo").GetString()!;
        rcvWrapper.GetProperty("docNo").GetString().Should().Be(rcvDocNo);
        return (ReadLong(rcvDoc.GetProperty("id")), rcvDocNo);
    }

    // ==================== #104 + #120: PDA IQC 详情与多行提交一键审核 ====================

    [Fact]
    public async Task IqcDetail_ShouldExposeAqlAndLineFields_And_InspectEndpoint_ShouldAuditAndTriggerFreezeNcMrb()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 创建并审核 IQC 检验方案（AQL）
        var planCode = $"IQC-PDA-{Guid.NewGuid():N}"[..16];
        var createPlanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new
        {
            planCode,
            planName = "PDA IQC 抽样方案",
            stage = "IQC",
            materialId = fx.StrictMaterialId,
            partnerId = fx.SupplierId,
            samplingMode = "aql",
            inspectionLevel = "II",
            defaultAql = 1.0m
        }));
        createPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPlanRes.Content.ReadAsStringAsync());
        var planId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await createPlanRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. 创建 2 行采购暂收单（严控 + 需检）并审核 -> 自动生成 2 行 pur_iqc
        var (rcvId, _) = await CreateAuditedReceiveFromOrderAsync(
            client,
            token,
            fx,
            (fx.StrictMaterialId, 50m),
            (fx.RequiredMaterialId, 10m));

        long iqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var hdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == rcvId && !h.IsDeleted).FirstAsync();
                hdr.Should().NotBeNull();
                iqcId = hdr.Id;
            }
        }

        // 3. 验证 GET /api/v1/pda/documents/pur_iqc/{id} 返回主表 AQL 字段、行 extraFields 与 inspectMode
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/pur_iqc/{iqcId}", token));
        var detailRaw = await detailRes.Content.ReadAsStringAsync();
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK, detailRaw);
        var detailData = JsonSerializer.Deserialize<JsonElement>(detailRaw, JsonOptions).GetProperty("data");
        var docJson = detailData.GetProperty("document");
        var docExtra = docJson.GetProperty("extraFields");

        docExtra.GetProperty("inspect_plan_code").GetString().Should().Be(planCode);
        docExtra.GetProperty("sampling_mode").GetString().Should().Be("aql");
        docExtra.TryGetProperty("sample_qty", out _).Should().BeTrue();
        docExtra.TryGetProperty("aql_code_letter", out _).Should().BeTrue();
        docExtra.TryGetProperty("aql_ac", out _).Should().BeTrue();
        docExtra.TryGetProperty("aql_re", out _).Should().BeTrue();
        docExtra.TryGetProperty("aql_severity", out _).Should().BeTrue();
        docExtra.TryGetProperty("conclusion", out _).Should().BeTrue();
        docExtra.TryGetProperty("defect_desc", out _).Should().BeTrue();

        var linesJson = detailData.GetProperty("lines").EnumerateArray().ToList();
        linesJson.Should().HaveCount(2);
        linesJson[0].GetProperty("inspectMode").GetString().Should().Be("strict");
        linesJson[1].GetProperty("inspectMode").GetString().Should().Be("required");
        foreach (var l in linesJson)
        {
            var le = l.GetProperty("line").GetProperty("extraFields");
            le.TryGetProperty("inspect_qty", out _).Should().BeTrue();
            le.TryGetProperty("qualified_qty", out _).Should().BeTrue();
            le.TryGetProperty("unqualified_qty", out _).Should().BeTrue();
            le.TryGetProperty("defect_desc", out _).Should().BeTrue();
        }

        var line1Id = ReadLong(linesJson[0].GetProperty("line").GetProperty("id"));
        var line2Id = ReadLong(linesJson[1].GetProperty("line").GetProperty("id"));
        var iqcDocNo = docJson.GetProperty("docNo").GetString()!;

        // 4. 调用 POST /api/v1/pda/documents/pur_iqc/{id}/inspect 提交多行判定并一键审核过账
        var inspectKey = $"iqc-insp-{Guid.NewGuid():N}";
        var inspectPayload = new
        {
            expectedVersion = docJson.GetProperty("version").GetInt32(),
            defectDesc = "第2行外观划伤",
            remark = "PDA现场多行检验",
            lines = new object[]
            {
                new { lineId = line1Id, qualifiedQty = 50m, unqualifiedQty = 0m, defectDesc = (string?)null },
                new { lineId = line2Id, qualifiedQty = 7m, unqualifiedQty = 3m, defectDesc = (string?)"引脚氧化" }
            }
        };

        var inspectRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            token,
            inspectPayload,
            inspectKey));
        var inspectRaw = await inspectRes.Content.ReadAsStringAsync();
        inspectRes.StatusCode.Should().Be(HttpStatusCode.OK, inspectRaw);

        var inspectWrapper = JsonSerializer.Deserialize<JsonElement>(inspectRaw, JsonOptions).GetProperty("data");
        inspectWrapper.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        inspectWrapper.GetProperty("docNo").GetString().Should().Be(iqcDocNo);
        var auditedIqc = inspectWrapper.GetProperty("data").GetProperty("document");
        auditedIqc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        auditedIqc.GetProperty("extraFields").GetProperty("conclusion").GetString().Should().Be("partial_qualified");

        // 5. 验证幂等重放不会重复生单/冻结
        var replayRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            token,
            inspectPayload,
            inspectKey));
        replayRes.StatusCode.Should().Be(HttpStatusCode.OK, await replayRes.Content.ReadAsStringAsync());
        var replayWrapper = JsonSerializer.Deserialize<JsonElement>(await replayRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        replayWrapper.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        replayWrapper.GetProperty("docNo").GetString().Should().Be(iqcDocNo);

        // 6. 验证已审核 IQC 再次用新幂等键提交返回 422
        var reInspectRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            token,
            inspectPayload,
            $"iqc-reinspect-{Guid.NewGuid():N}"));
        reInspectRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 7. 验证不良品冻结、NC 与 MRB 自动生成
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.RequiredMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id);
                bal.Should().NotBeNull();
                bal.Locked.Should().Be(3m);

                var ncs = await db.Queryable<QmNonconformance>()
                    .Where(n => n.SourceDocPage == PurchaseDocTypes.Iqc && n.SourceDocId == iqcId && !n.IsDeleted)
                    .ToListAsync();
                ncs.Should().ContainSingle();

                var mrbs = await db.Queryable<QmNonconformingReview>()
                    .Where(r => r.IqcId == iqcId && !r.IsDeleted)
                    .ToListAsync();
                mrbs.Should().ContainSingle();
                mrbs[0].Qty.Should().Be(3m);
            }
        }
    }

    [Fact]
    public async Task IqcInspect_ShouldEnforceIdempotencyKey_Permissions_WarehouseScope_AndQtyValidation()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var adminToken = await LoginAppAsync(client);

        // 创建 Wh1 的暂收单与 IQC
        var (rcvId, _) = await CreateAuditedReceiveFromOrderAsync(client, adminToken, fx, (fx.RequiredMaterialId, 10m));

        long iqcId;
        long iqcLineId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                iqcId = (await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == rcvId && !h.IsDeleted).FirstAsync()).Id;
                iqcLineId = (await db.Queryable<WmsPurIqcLine>().Where(l => l.HeaderId == iqcId && !l.IsDeleted).FirstAsync()).Id;
            }
        }

        // 1. 缺少 Idempotency-Key -> 400
        var missingKeyRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            adminToken,
            new { lines = new[] { new { lineId = iqcLineId, qualifiedQty = 10m, unqualifiedQty = 0m } } }));
        missingKeyRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 缺少 lc:pur_iqc:audit 权限 -> 403
        var noAuditToken = await CreateScopedUserTokenAsync(app, client, fx, ["lc:pur_iqc:select", "lc:pur_iqc:update"]);
        var noAuditRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            noAuditToken,
            new { lines = new[] { new { lineId = iqcLineId, qualifiedQty = 10m, unqualifiedQty = 0m } } },
            $"no-audit-{Guid.NewGuid():N}"));
        noAuditRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. 仓库权限受限（仅允许 Wh2）-> 403
        var wh2OnlyToken = await CreateScopedUserTokenAsync(app, client, fx, ["lc:pur_iqc:select", "lc:pur_iqc:update", "lc:pur_iqc:audit"], [fx.Wh2Id]);
        var whForbiddenRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            wh2OnlyToken,
            new { lines = new[] { new { lineId = iqcLineId, qualifiedQty = 10m, unqualifiedQty = 0m } } },
            $"wh-forbid-{Guid.NewGuid():N}"));
        whForbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. 数量校验（负值、总和=0、超过待检量）-> 422
        var invalidCases = new[]
        {
            new { qualifiedQty = -1m, unqualifiedQty = 5m },
            new { qualifiedQty = 0m, unqualifiedQty = 0m },
            new { qualifiedQty = 8m, unqualifiedQty = 5m }
        };
        foreach (var bad in invalidCases)
        {
            var badRes = await client.SendAsync(Authorized(
                HttpMethod.Post,
                $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
                adminToken,
                new { lines = new[] { new { lineId = iqcLineId, bad.qualifiedQty, bad.unqualifiedQty, defectDesc = "bad" } } },
                $"bad-qty-{Guid.NewGuid():N}"));
            badRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }
    }

    // ==================== #108: 暂收入库扫码预检立即拦截需检/严控物料 ====================

    [Fact]
    public async Task TempReceiptScan_ShouldImmediatelyRejectRequiredAndStrictMaterials_WithLineNoReasonAndGuidance()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 创建 2 行暂收单：第1行免检，第2行需检
        var (rcvId, _) = await CreateAuditedReceiveFromOrderAsync(
            client,
            token,
            fx,
            (fx.ExemptMaterialId, 5m),
            (fx.RequiredMaterialId, 5m));

        // 第 2 行需检物料在 pur_temp_receipt 扫码 -> 立即拦截
        var scanReqRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new
            {
                value = fx.RequiredMaterialCode,
                docType = PurchaseDocTypes.TempReceipt,
                sourceDocType = PurchaseDocTypes.Receive,
                sourceDocId = rcvId
            }));
        var scanReqRaw = await scanReqRes.Content.ReadAsStringAsync();
        scanReqRes.StatusCode.Should().Be(HttpStatusCode.OK, scanReqRaw);
        var scanReqData = JsonSerializer.Deserialize<JsonElement>(scanReqRaw, JsonOptions).GetProperty("data");
        scanReqData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanReqData.GetProperty("errorCode").GetString().Should().Be("inspect_required");
        var reason = scanReqData.GetProperty("reason").GetString()!;
        reason.Should().Contain("第 2 行");
        reason.Should().Contain(fx.RequiredMaterialCode);
        reason.Should().Contain("需检电容");
        reason.Should().Contain("不允许走暂收入库");
        reason.Should().Contain("IQC");
        scanReqData.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();

        // 严控物料在无来源单上下文扫码 pur_temp_receipt -> 同样立即拦截
        var scanStrictRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new
            {
                value = fx.StrictMaterialCode,
                docType = PurchaseDocTypes.TempReceipt
            }));
        var scanStrictData = JsonSerializer.Deserialize<JsonElement>(await scanStrictRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanStrictData.GetProperty("valid").GetBoolean().Should().BeFalse();
        scanStrictData.GetProperty("errorCode").GetString().Should().Be("inspect_required");
        scanStrictData.GetProperty("reason").GetString().Should().Contain(fx.StrictMaterialCode);

        // 第 1 行免检物料在 pur_temp_receipt 扫码 -> 允许通过
        var scanExemptRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new
            {
                value = fx.ExemptMaterialCode,
                docType = PurchaseDocTypes.TempReceipt,
                sourceDocType = PurchaseDocTypes.Receive,
                sourceDocId = rcvId
            }));
        var scanExemptData = JsonSerializer.Deserialize<JsonElement>(await scanExemptRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        scanExemptData.GetProperty("valid").GetBoolean().Should().BeTrue();
    }

    // ==================== #109 + #118: 待办与详情实时余量（IQC 合格量 + 跨路径共享池） ====================

    [Fact]
    public async Task TodosAndDetail_PurIqc_ShouldUseQualifiedMinusExecuted_AndExcludeWhenExhausted()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 暂收 10 件需检物料 -> 自动生成草稿 IQC
        var (rcvId, _) = await CreateAuditedReceiveFromOrderAsync(client, token, fx, (fx.RequiredMaterialId, 10m));

        long iqcId, iqcLineId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                iqcId = (await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == rcvId && !h.IsDeleted).FirstAsync()).Id;
                iqcLineId = (await db.Queryable<WmsPurIqcLine>().Where(l => l.HeaderId == iqcId && !l.IsDeleted).FirstAsync()).Id;
            }
        }

        // 草稿态 IQC 必须仍在待办列表中（待检验）
        var draftTodosRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_iqc/todos", token));
        var draftTodos = JsonSerializer.Deserialize<JsonElement>(await draftTodosRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        draftTodos.Should().Contain(t => ReadLong(t.GetProperty("id")) == iqcId && t.GetProperty("remainingQty").GetDecimal() == 10m);

        // 检验判定：合格 7，不合格 3
        var inspRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/pur_iqc/{iqcId}/inspect",
            token,
            new
            {
                defectDesc = "3件不良",
                lines = new[] { new { lineId = iqcLineId, qualifiedQty = 7m, unqualifiedQty = 3m, defectDesc = "破损" } }
            },
            $"insp-rem-{Guid.NewGuid():N}"));
        inspRes.StatusCode.Should().Be(HttpStatusCode.OK, await inspRes.Content.ReadAsStringAsync());

        // 已审核态 IQC：pur_iqc/todos、pur_receipt/todos 与详情行均按合格量 7 显示余量
        var iqcTodosAfter = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_iqc/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        iqcTodosAfter.Should().Contain(t => ReadLong(t.GetProperty("id")) == iqcId && t.GetProperty("remainingQty").GetDecimal() == 7m);

        var rcptTodosBefore = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_receipt/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        rcptTodosBefore.Should().Contain(t => ReadLong(t.GetProperty("id")) == iqcId && t.GetProperty("remainingQty").GetDecimal() == 7m);

        var detailAfterInsp = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/pur_iqc/{iqcId}", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        detailAfterInsp.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(7m);

        // 部分采购入库 4 件 -> 余量变为 3
        var rcpt1Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.RequiredMaterialId,
                        uomId = fx.UomId,
                        qty = 4m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = PurchaseDocTypes.Iqc,
                        sourceId = iqcId,
                        sourceLineId = iqcLineId
                    }
                }
            },
            $"rcpt-p1-{Guid.NewGuid():N}"));
        rcpt1Res.StatusCode.Should().Be(HttpStatusCode.OK, await rcpt1Res.Content.ReadAsStringAsync());

        var iqcTodosPartial = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_iqc/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        iqcTodosPartial.Should().Contain(t => ReadLong(t.GetProperty("id")) == iqcId && t.GetProperty("remainingQty").GetDecimal() == 3m);

        // 剩余 3 件全部入库 -> 合格量已入满（7-7=0），从 pur_iqc/todos 和 pur_receipt/todos 排除
        var rcpt2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.RequiredMaterialId,
                        uomId = fx.UomId,
                        qty = 3m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = PurchaseDocTypes.Iqc,
                        sourceId = iqcId,
                        sourceLineId = iqcLineId
                    }
                }
            },
            $"rcpt-p2-{Guid.NewGuid():N}"));
        rcpt2Res.StatusCode.Should().Be(HttpStatusCode.OK, await rcpt2Res.Content.ReadAsStringAsync());

        var iqcTodosExhausted = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_iqc/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        iqcTodosExhausted.Should().NotContain(t => ReadLong(t.GetProperty("id")) == iqcId);

        var rcptTodosExhausted = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_receipt/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        rcptTodosExhausted.Should().NotContain(t => ReadLong(t.GetProperty("id")) == iqcId);
    }

    [Fact]
    public async Task TodosAndDetail_PurchaseCrossPath_ShouldReflectRealTimeSharedPoolRemaining()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 1. 采购订单（qty = 10）
        var poRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_order/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.ExemptMaterialId, uomId = fx.UomId, qty = 10m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"po-pool-{Guid.NewGuid():N}"));
        poRes.StatusCode.Should().Be(HttpStatusCode.OK, await poRes.Content.ReadAsStringAsync());
        var poDoc = JsonSerializer.Deserialize<JsonElement>(await poRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var poId = ReadLong(poDoc.GetProperty("id"));
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 2. 送货单占用 6（仅审核，不入库）
        var dlvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_delivery/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ExemptMaterialId,
                        uomId = fx.UomId,
                        qty = 6m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                }
            },
            $"dlv-pool-{Guid.NewGuid():N}"));
        dlvRes.StatusCode.Should().Be(HttpStatusCode.OK, await dlvRes.Content.ReadAsStringAsync());

        // 3. 暂收单直接从订单占用 4（暂收审核 ExecutedQty 仍为 0）
        var rcvRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_receive/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ExemptMaterialId,
                        uomId = fx.UomId,
                        qty = 4m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId,
                        sourceLineId = poLineId
                    }
                }
            },
            $"rcv-pool-{Guid.NewGuid():N}"));
        rcvRes.StatusCode.Should().Be(HttpStatusCode.OK, await rcvRes.Content.ReadAsStringAsync());
        var rcvDoc = JsonSerializer.Deserialize<JsonElement>(await rcvRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var rcvId = ReadLong(rcvDoc.GetProperty("id"));
        var rcvLineId = ReadLong(rcvDoc.GetProperty("lines")[0].GetProperty("id"));

        // 此时 PO 已跨路径占满 6+4=10：pur_receipt/todos 不应再显示 PO，PO 详情行 remainingQty 应为 0
        var rcptTodos = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_receipt/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        rcptTodos.Should().NotContain(t => t.GetProperty("docType").GetString() == PurchaseDocTypes.Order && ReadLong(t.GetProperty("id")) == poId);

        var poDetail = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/pur_order/{poId}", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        poDetail.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(0m);

        // 4. 创建未审核草稿暂收入库单占用暂收行全部 4 件 -> pur_receive 实时余量应变为 0 并从待办排除
        var tmpDraftRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/pur_temp_receipt/submit",
            token,
            new
            {
                partnerId = fx.SupplierId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = false,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.ExemptMaterialId,
                        uomId = fx.UomId,
                        qty = 4m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        sourcePage = PurchaseDocTypes.Receive,
                        sourceId = rcvId,
                        sourceLineId = rcvLineId
                    }
                }
            },
            $"tmp-pool-{Guid.NewGuid():N}"));
        tmpDraftRes.StatusCode.Should().Be(HttpStatusCode.OK, await tmpDraftRes.Content.ReadAsStringAsync());

        var tempTodos = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/pda/documents/pur_temp_receipt/todos", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        tempTodos.Should().NotContain(t => t.GetProperty("docType").GetString() == PurchaseDocTypes.Receive && ReadLong(t.GetProperty("id")) == rcvId);

        var rcvDetail = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/pur_receive/{rcvId}", token))).Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data");
        rcvDetail.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(0m);
    }

    // ==================== #107 + #116: 扫 SO 单号 + 可用批次查询 + 批号无码出库 ====================

    [Fact]
    public async Task SalesScan_ShouldResolveSoDocNo_AndMatchAvailableLotCaseInsensitively()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 先通过其他入库放入一批号库存 LOT-MIX-01（Wh1/Loc1，数量 12）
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
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 12m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-MIX-01" }
                }
            },
            $"in-lot-scan-{Guid.NewGuid():N}"));
        inRes.StatusCode.Should().Be(HttpStatusCode.OK, await inRes.Content.ReadAsStringAsync());

        // 创建并审核销售订单
        var soRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_order/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"so-scan-{Guid.NewGuid():N}"));
        soRes.StatusCode.Should().Be(HttpStatusCode.OK, await soRes.Content.ReadAsStringAsync());
        var soDoc = JsonSerializer.Deserialize<JsonElement>(await soRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var soId = ReadLong(soDoc.GetProperty("id"));
        var soNo = soDoc.GetProperty("docNo").GetString()!;

        // 1. 扫 SO 单号 -> Kind="document", pageCode="sal_order"
        var scanSoRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new { value = soNo, docType = SalesDocTypes.Delivery }));
        var scanSoRaw = await scanSoRes.Content.ReadAsStringAsync();
        scanSoRes.StatusCode.Should().Be(HttpStatusCode.OK, scanSoRaw);
        var scanSoData = JsonSerializer.Deserialize<JsonElement>(scanSoRaw, JsonOptions).GetProperty("data");
        scanSoData.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanSoData.GetProperty("matched").GetBoolean().Should().BeTrue();
        scanSoData.GetProperty("kind").GetString().Should().Be("document");
        scanSoData.GetProperty("document").GetProperty("pageCode").GetString().Should().Be(SalesDocTypes.Order);
        ReadLong(scanSoData.GetProperty("document").GetProperty("recordId")).Should().Be(soId);
        scanSoData.GetProperty("document").GetProperty("docNo").GetString().Should().Be(soNo);

        // 2. 在 sal_delivery 上下文扫描批号（小写 lot-mix-01，无 BcBarcode）-> Kind="lot" + 填充 lot & material
        var scanLotRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/scan",
            token,
            new
            {
                value = "lot-mix-01",
                docType = SalesDocTypes.Delivery,
                sourceDocType = SalesDocTypes.Order,
                sourceDocId = soId
            }));
        var scanLotRaw = await scanLotRes.Content.ReadAsStringAsync();
        scanLotRes.StatusCode.Should().Be(HttpStatusCode.OK, scanLotRaw);
        var scanLotData = JsonSerializer.Deserialize<JsonElement>(scanLotRaw, JsonOptions).GetProperty("data");
        scanLotData.GetProperty("valid").GetBoolean().Should().BeTrue();
        scanLotData.GetProperty("matched").GetBoolean().Should().BeTrue();
        scanLotData.GetProperty("kind").GetString().Should().Be("lot");
        scanLotData.GetProperty("lot").GetProperty("lotNo").GetString().Should().Be("LOT-MIX-01");
        scanLotData.GetProperty("lot").GetProperty("available").GetDecimal().Should().Be(12m);
        ReadLong(scanLotData.GetProperty("material").GetProperty("id")).Should().Be(fx.LotMaterialId);
    }

    [Fact]
    public async Task AvailableLotsEndpoint_ShouldFilterByWarehouseScope_AvailablePositive_AndOrderFefoFifo()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var adminToken = await LoginAppAsync(client);

        // 入库 3 个批次到 Wh1/Loc1：
        // LOT-NOEXP（无过期日）、LOT-LATER（较晚过期）、LOT-SOON（最早过期）、LOT-ZERO（全锁定不可用）
        var expSoon = new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var expLater = new DateTime(2027, 6, 10, 0, 0, 0, DateTimeKind.Utc);
        var inRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/oth_in/submit",
            adminToken,
            new
            {
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new object[]
                {
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-NOEXP" },
                    new { sort = 2, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-LATER", expireDate = expLater },
                    new { sort = 3, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-SOON", expireDate = expSoon },
                    new { sort = 4, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 5m, warehouseId = fx.Wh2Id, locationId = fx.Loc2Id, lotNo = "LOT-WH2" }
                }
            },
            $"in-fefo-{Guid.NewGuid():N}"));
        inRes.StatusCode.Should().Be(HttpStatusCode.OK, await inRes.Content.ReadAsStringAsync());

        // 补充过期日（验证 FEFO 排序），并插入一条 available == 0（OnHand=5, Locked=5）和一条空批号记录
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<InvBalance>()
                    .SetColumns(b => b.ExpireDate == expSoon)
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.LotMaterialId && b.LotNo == "LOT-SOON")
                    .ExecuteCommandAsync();
                await db.Updateable<InvBalance>()
                    .SetColumns(b => b.ExpireDate == expLater)
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.LotMaterialId && b.LotNo == "LOT-LATER")
                    .ExecuteCommandAsync();

                var now = DateTime.UtcNow;
                await db.Insertable(new List<InvBalance>
                {
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        MaterialId = fx.LotMaterialId,
                        WarehouseId = fx.Wh1Id,
                        LocationId = fx.Loc1Id,
                        LotNo = "LOT-LOCKED-0",
                        OnHand = 5m,
                        Locked = 5m,
                        CreatedAt = now,
                        UpdatedAt = now
                    },
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        MaterialId = fx.LotMaterialId,
                        WarehouseId = fx.Wh1Id,
                        LocationId = fx.Loc1Id,
                        LotNo = "",
                        OnHand = 5m,
                        Locked = 0m,
                        CreatedAt = now,
                        UpdatedAt = now
                    }
                }).ExecuteCommandAsync();
            }
        }

        // 1. 查询 Wh1 可用批次：顺序应为 LOT-SOON -> LOT-LATER -> LOT-NOEXP（空值置后）
        var lotsRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.LotMaterialId}&warehouseId={fx.Wh1Id}",
            adminToken));
        var lotsRaw = await lotsRes.Content.ReadAsStringAsync();
        lotsRes.StatusCode.Should().Be(HttpStatusCode.OK, lotsRaw);
        var lots = JsonSerializer.Deserialize<JsonElement>(lotsRaw, JsonOptions).GetProperty("data").EnumerateArray().ToList();
        lots.Select(l => l.GetProperty("lotNo").GetString()).Should().Equal("LOT-SOON", "LOT-LATER", "LOT-NOEXP");
        lots[0].GetProperty("materialCode").GetString().Should().Be(fx.LotMaterialCode);
        lots[0].GetProperty("warehouseCode").GetString().Should().Be(fx.Wh1Code);
        lots[0].GetProperty("available").GetDecimal().Should().Be(5m);
        lots[0].GetProperty("onHand").GetDecimal().Should().Be(5m);

        // 2. 仓权过滤：仅授权 Wh2 的用户只能看到 LOT-WH2
        var wh2Token = await CreateScopedUserTokenAsync(app, client, fx, ["inv:balance:select"], [fx.Wh2Id]);
        var scopedRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.LotMaterialId}",
            wh2Token));
        scopedRes.StatusCode.Should().Be(HttpStatusCode.OK, await scopedRes.Content.ReadAsStringAsync());
        var scopedLots = JsonSerializer.Deserialize<JsonElement>(await scopedRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").EnumerateArray().ToList();
        scopedLots.Should().ContainSingle();
        scopedLots[0].GetProperty("lotNo").GetString().Should().Be("LOT-WH2");
    }

    [Fact]
    public async Task SalesDeliverySubmit_LotMaterialWithoutBarcodes_ShouldPostOutboundAndReturnDocNo()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAppAsync(client);

        // 入库批号库存 10 件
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
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 10m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id, lotNo = "LOT-OUT-01" }
                }
            },
            $"in-lot-out-{Guid.NewGuid():N}"));
        inRes.StatusCode.Should().Be(HttpStatusCode.OK, await inRes.Content.ReadAsStringAsync());

        // 创建销售订单 qty=6
        var soRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_order/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new { sort = 1, materialId = fx.LotMaterialId, uomId = fx.UomId, qty = 6m, warehouseId = fx.Wh1Id, locationId = fx.Loc1Id }
                }
            },
            $"so-lot-out-{Guid.NewGuid():N}"));
        soRes.StatusCode.Should().Be(HttpStatusCode.OK, await soRes.Content.ReadAsStringAsync());
        var soDoc = JsonSerializer.Deserialize<JsonElement>(await soRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("document");
        var soId = ReadLong(soDoc.GetProperty("id"));
        var soLineId = ReadLong(soDoc.GetProperty("lines")[0].GetProperty("id"));

        // 无 barcodes，仅凭 (materialId, warehouseId, locationId, lotNo, qty) 提交销售发货出库
        var delKey = $"sd-lot-nobc-{Guid.NewGuid():N}";
        var delRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/documents/sal_delivery/submit",
            token,
            new
            {
                partnerId = fx.CustomerId,
                warehouseId = fx.Wh1Id,
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        sort = 1,
                        materialId = fx.LotMaterialId,
                        uomId = fx.UomId,
                        qty = 6m,
                        warehouseId = fx.Wh1Id,
                        locationId = fx.Loc1Id,
                        lotNo = "LOT-OUT-01",
                        sourcePage = SalesDocTypes.Order,
                        sourceId = soId,
                        sourceLineId = soLineId
                    }
                },
                barcodes = Array.Empty<object>()
            },
            delKey));
        var delRaw = await delRes.Content.ReadAsStringAsync();
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, delRaw);

        var delWrapper = JsonSerializer.Deserialize<JsonElement>(delRaw, JsonOptions).GetProperty("data");
        var delDocNo = delWrapper.GetProperty("data").GetProperty("document").GetProperty("docNo").GetString()!;
        delWrapper.GetProperty("docNo").GetString().Should().Be(delDocNo);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var bal = await db.Queryable<InvBalance>()
                .FirstAsync(b => b.MaterialId == fx.LotMaterialId && b.WarehouseId == fx.Wh1Id && b.LocationId == fx.Loc1Id && b.LotNo == "LOT-OUT-01");
            bal.OnHand.Should().Be(4m);

            var soLine = await db.Queryable<WmsSalOrderLine>().Where(l => l.Id == soLineId).FirstAsync();
            soLine.ExecutedQty.Should().Be(6m);
        }
    }
}
