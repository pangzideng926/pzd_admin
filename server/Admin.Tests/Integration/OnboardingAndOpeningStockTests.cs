using System.Data;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Onboarding;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening;
using Admin.Server.Features.Warehouse.Opening.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 第 3 阶段：新客户 5 步初始化向导、跳过错误行+编码反查外键导入、专用期初库存单（inv_opening）集成测试。
/// </summary>
public sealed class OnboardingAndOpeningStockTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class OnboardingAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public OnboardingAppFactory()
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
                    services.AddOpeningServices();
                    services.AddOnboardingServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            OpeningSchemaMigrator.InitializeTables(db);
            await OpeningSeeder.SeedAsync(db);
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

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static HttpRequestMessage AuthorizedMultipart(
        string url,
        string token,
        byte[] fileBytes,
        string fileName,
        string optionsJson)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(fileBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(fileContent, "file", fileName);
        content.Add(new StringContent(optionsJson), "options");
        req.Content = content;
        return req;
    }

    private static byte[] BuildXlsxBytes(Action<DataTable> buildTable)
    {
        using var dt = new DataTable();
        buildTable(dt);
        using var ms = new MemoryStream();
        ms.SaveAs(dt);
        return ms.ToArray();
    }

    private static async Task<string> LoginAdminAsync(HttpClient client, string tenantCode = "default", string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = "web"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)!
            .GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    [Fact]
    public async Task MasterDataImport_PartialMode_ShouldResolveLookupCodesAndSkipInvalidRows()
    {
        using var app = new OnboardingAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        long tenantId;
        long orgId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;

                await db.Insertable(new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "PCS-OB",
                    Name = "个",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        // 构造包含：2条有效行（用编码 PCS-OB 匹配计量单位）+ 1条未知单位错行 + 1条重复编码错行
        var xlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("物料编码");
            dt.Columns.Add("物料名称");
            dt.Columns.Add("管控类型");
            dt.Columns.Add("库存单位");
            dt.Columns.Add("安全库存");
            dt.Rows.Add("MAT-OB-01", "正常轴承", "批号", "PCS-OB", "50");
            dt.Rows.Add("MAT-OB-02", "坏单位物料", "批号", "NO-SUCH-UOM", "10");
            dt.Rows.Add("MAT-OB-03", "正常垫片", "品号", "PCS-OB", "20");
            dt.Rows.Add("MAT-OB-01", "重复物料编码", "批号", "PCS-OB", "30");
        });

        var optionsJson = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["code"] = "物料编码",
                ["name"] = "物料名称",
                ["control_type"] = "管控类型",
                ["stock_uom_id"] = "库存单位",
                ["safety_stock"] = "安全库存"
            },
            mode = "partial"
        });

        var res = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/md_material/import/execute",
            token,
            xlsx,
            "materials_partial.xlsx",
            optionsJson));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);

        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        data.GetProperty("mode").GetString().Should().Be("partial", raw);
        data.GetProperty("status").GetString().Should().Be("Partial", raw);
        data.GetProperty("totalRows").GetInt32().Should().Be(4, raw);
        data.GetProperty("successRows").GetInt32().Should().Be(2, raw);
        data.GetProperty("failedRows").GetInt32().Should().Be(2, raw);

        var errors = data.GetProperty("errors").EnumerateArray().ToList();
        errors.Select(e => e.GetProperty("rowNumber").GetInt32()).Should().ContainInOrder(3, 5);
        errors[0].GetProperty("reason").GetString().Should().Contain("NO-SUCH-UOM");
        errors[1].GetProperty("reason").GetString().Should().Contain("已存在");

        var logId = data.GetProperty("logId").GetString()!;
        var errExcelRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/lc/md_material/import/logs/{logId}/errors-excel",
            token));
        errExcelRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await errExcelRes.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

        await using var checkScope = app.Factory.Services.CreateAsyncScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (checkDb.WithoutTenantFilter())
        using (checkDb.WithoutDataScopeFilter())
        {
            var mats = await checkDb.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && m.Code.StartsWith("MAT-OB-") && !m.IsDeleted)
                .ToListAsync();
            mats.Select(m => m.Code).Should().BeEquivalentTo(["MAT-OB-01", "MAT-OB-03"]);
        }
    }

    [Fact]
    public async Task OpeningStockDocument_And_OnboardingWizard_ShouldWorkEndToEnd()
    {
        using var app = new OnboardingAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client, tenantCode: "demo", account: "demo_admin");

        // 1. 查看新租户 demo 初始向导状态（已有默认组织，其余 4 步待设置）
        var initRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/onboarding/status", token));
        var initRaw = await initRes.Content.ReadAsStringAsync();
        initRes.StatusCode.Should().Be(HttpStatusCode.OK, initRaw);
        var initStatus = JsonSerializer.Deserialize<ApiResult<OnboardingStatusDto>>(initRaw, JsonOptions)!.Data!;
        initStatus.IsCompleted.Should().BeFalse();
        initStatus.Steps.Single(s => s.Key == "org").Completed.Should().BeTrue();
        initStatus.Steps.Single(s => s.Key == "opening_stock").Completed.Should().BeFalse();

        long tenantId;
        long orgId;
        long matId;
        long whId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "demo" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "demo_admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;
                var now = DateTime.UtcNow;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "PCS-OP",
                    Name = "个",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "WH-OP-01",
                    Name = "期初主仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var loc = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "LOC-OP-01",
                    Name = "期初货位",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var mat = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "MAT-OP-01",
                    Name = "期初建账螺母",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var partner = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "SUP-OP-01",
                    Name = "期初供应商",
                    IsSupplier = true,
                    IsCustomer = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(wh).ExecuteCommandAsync();
                await db.Insertable(loc).ExecuteCommandAsync();
                await db.Insertable(mat).ExecuteCommandAsync();
                await db.Insertable(partner).ExecuteCommandAsync();

                matId = mat.Id;
                whId = wh.Id;
            }
        }

        // 2. 通过专用期初库存单（inv_opening）按编码导入期初数据，混入 1 行无效物料编码验证跳过错行
        var opXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("批次分组");
            dt.Columns.Add("仓库");
            dt.Columns.Add("期初批次");
            dt.Columns.Add("物料");
            dt.Columns.Add("单位");
            dt.Columns.Add("明细仓库");
            dt.Columns.Add("库位");
            dt.Columns.Add("期初数量");
            dt.Rows.Add("GRP-GOOD", "WH-OP-01", "INIT-202612", "MAT-OP-01", "PCS-OP", "WH-OP-01", "LOC-OP-01", "120");
            dt.Rows.Add("GRP-BAD", "WH-OP-01", "INIT-202612", "NOT-EXIST-MAT", "PCS-OP", "WH-OP-01", "LOC-OP-01", "50");
        });

        var opOptions = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["warehouse_id"] = "仓库",
                ["opening_batch"] = "期初批次"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["material_id"] = "物料",
                ["uom_id"] = "单位",
                ["warehouse_id"] = "明细仓库",
                ["location_id"] = "库位",
                ["qty"] = "期初数量"
            },
            groupByColumn = "批次分组",
            mode = "partial"
        });

        var impRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/inv_opening/import/execute",
            token,
            opXlsx,
            "opening_stock.xlsx",
            opOptions));
        var impRaw = await impRes.Content.ReadAsStringAsync();
        impRes.StatusCode.Should().Be(HttpStatusCode.OK, impRaw);
        var impData = JsonSerializer.Deserialize<JsonElement>(impRaw, JsonOptions).GetProperty("data");
        impData.GetProperty("status").GetString().Should().Be("Partial", impRaw);
        impData.GetProperty("successRows").GetInt32().Should().Be(1, impRaw);
        impData.GetProperty("failedRows").GetInt32().Should().Be(1, impRaw);

        // 3. 确认并审核导入生成的期初库存单
        long openingId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var doc = await db.Queryable<WmsOpeningHeader>()
                    .Where(h => h.TenantId == tenantId && !h.IsDeleted)
                    .SingleAsync();
                openingId = doc.Id;
            }
        }

        var confirmRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/lc/inv_opening/status",
            token,
            new { ids = new[] { openingId }, to = 1 }));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmRes.Content.ReadAsStringAsync());

        var auditRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/lc/inv_opening/status",
            token,
            new { ids = new[] { openingId }, to = 2 }));
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditRes.Content.ReadAsStringAsync());

        // 4. 验证库存余额、流水类型为 opening_inbound（非 other_inbound）、看板报表 otherInQty=0 且溯源无断链
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matId && b.WarehouseId == whId && !b.IsDeleted)
                    .SingleAsync();
                bal.OnHand.Should().Be(120m);

                var ledger = await db.Queryable<InvLedger>()
                    .Where(l => l.TenantId == tenantId && l.SourcePage == OpeningDocTypes.Opening && l.SourceId == openingId && !l.IsDeleted)
                    .SingleAsync();
                ledger.ChangeType.Should().Be(InventoryChangeTypes.OpeningInbound);
                ledger.ChangeType.Should().NotBe(InventoryChangeTypes.OtherInbound);
                ledger.Qty.Should().Be(120m);
            }
        }

        var dashRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dashboard/overview?days=7", token));
        var dashRaw = await dashRes.Content.ReadAsStringAsync();
        dashRes.StatusCode.Should().Be(HttpStatusCode.OK, dashRaw);
        var reports = JsonSerializer.Deserialize<JsonElement>(dashRaw, JsonOptions).GetProperty("data").GetProperty("reports");
        reports.GetProperty("totalInQty").GetDecimal().Should().Be(120m);
        reports.GetProperty("otherInQty").GetDecimal().Should().Be(0m);

        var traceRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/inventory/trace?materialId={matId}&direction=both",
            token));
        var traceRaw = await traceRes.Content.ReadAsStringAsync();
        traceRes.StatusCode.Should().Be(HttpStatusCode.OK, traceRaw);
        var traceData = JsonSerializer.Deserialize<JsonElement>(traceRaw, JsonOptions).GetProperty("data");
        traceData.GetProperty("hasBrokenLink").GetBoolean().Should().BeFalse(traceRaw);
        traceData.GetProperty("nodes").GetArrayLength().Should().BeGreaterThan(0);

        // 5. 验证初始化向导全部 5 步自动变为已完成，且支持 dismiss / reopen / complete 持久化
        var doneRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/onboarding/status", token));
        var doneStatus = JsonSerializer.Deserialize<ApiResult<OnboardingStatusDto>>(await doneRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        doneStatus.CompletedStepCount.Should().Be(5);
        doneStatus.IsCompleted.Should().BeTrue();

        var dismissRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/onboarding/dismiss", token));
        var dismissed = JsonSerializer.Deserialize<ApiResult<OnboardingStatusDto>>(await dismissRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        dismissed.Dismissed.Should().BeTrue();

        var reopenRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/onboarding/reopen", token));
        var reopened = JsonSerializer.Deserialize<ApiResult<OnboardingStatusDto>>(await reopenRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        reopened.Dismissed.Should().BeFalse();
    }

    [Fact]
    public async Task OpeningStockImport_PartialMode_DefaultGrouping_ShouldSkipBadRowsReportAllErrorsAndSaveGoodRows()
    {
        using var app = new OnboardingAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client, tenantCode: "demo", account: "demo_admin");

        long tenantId, orgId, whId, mat1Id, mat2Id, mat3Id;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "demo" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "demo_admin" && !u.IsDeleted).FirstAsync();
                orgId = admin.OrgId;
                var now = DateTime.UtcNow;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "PCS-DEF",
                    Name = "个",
                    Precision = 2,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var wh = new MdWarehouse
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "WH-DEF-01",
                    Name = "默认分组主仓",
                    Type = WarehouseTypes.Normal,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var loc = new MdLocation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    WarehouseId = wh.Id,
                    Code = "LOC-DEF-01",
                    Name = "默认货位",
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var mat1 = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "MAT-DEF-01",
                    Name = "期初物料一",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var mat2 = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "MAT-DEF-02",
                    Name = "期初物料二",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var mat3 = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = "MAT-DEF-03",
                    Name = "期初物料三",
                    ControlType = MaterialControlTypes.Item,
                    StockUomId = uom.Id,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(wh).ExecuteCommandAsync();
                await db.Insertable(loc).ExecuteCommandAsync();
                await db.Insertable(new[] { mat1, mat2, mat3 }).ExecuteCommandAsync();

                whId = wh.Id;
                mat1Id = mat1.Id;
                mat2Id = mat2.Id;
                mat3Id = mat3.Id;
            }
        }

        // 不显式指定 groupByColumn（默认分组），混入 3 条好行 + 2 条坏行
        var xlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("仓库");
            dt.Columns.Add("期初批次");
            dt.Columns.Add("物料");
            dt.Columns.Add("单位");
            dt.Columns.Add("明细仓库");
            dt.Columns.Add("库位");
            dt.Columns.Add("期初数量");
            dt.Rows.Add("WH-DEF-01", "INIT-DEF-01", "MAT-DEF-01", "PCS-DEF", "WH-DEF-01", "LOC-DEF-01", "10");
            dt.Rows.Add("WH-DEF-01", "INIT-DEF-01", "BAD-MAT-X", "PCS-DEF", "WH-DEF-01", "LOC-DEF-01", "20");
            dt.Rows.Add("WH-DEF-01", "INIT-DEF-01", "MAT-DEF-02", "PCS-DEF", "WH-DEF-01", "LOC-DEF-01", "30");
            dt.Rows.Add("WH-DEF-01", "INIT-DEF-01", "MAT-DEF-03", "BAD-UOM-Y", "WH-DEF-01", "LOC-DEF-01", "bad-qty");
            dt.Rows.Add("WH-DEF-01", "INIT-DEF-01", "MAT-DEF-03", "PCS-DEF", "WH-DEF-01", "LOC-DEF-01", "40");
        });

        var options = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["warehouse_id"] = "仓库",
                ["opening_batch"] = "期初批次"
            },
            detailCode = "lines",
            detailMapping = new Dictionary<string, string>
            {
                ["material_id"] = "物料",
                ["uom_id"] = "单位",
                ["warehouse_id"] = "明细仓库",
                ["location_id"] = "库位",
                ["qty"] = "期初数量"
            },
            mode = "partial"
        });

        var res = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/inv_opening/import/execute",
            token,
            xlsx,
            "opening_default_group_partial.xlsx",
            options));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);

        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        data.GetProperty("status").GetString().Should().Be("Partial", raw);
        data.GetProperty("totalRows").GetInt32().Should().Be(5, raw);
        data.GetProperty("successRows").GetInt32().Should().Be(3, raw);
        data.GetProperty("failedRows").GetInt32().Should().Be(2, raw);

        var errors = data.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().HaveCount(2, raw);
        errors.Select(e => e.GetProperty("rowNumber").GetInt32()).Should().ContainInOrder(3, 5);
        errors[0].GetProperty("reason").GetString().Should().Contain("BAD-MAT-X");
        errors[1].GetProperty("reason").GetString().Should().Contain("BAD-UOM-Y");
        errors[1].GetProperty("reason").GetString().Should().Contain("有效数字");

        long openingId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var headers = await db.Queryable<WmsOpeningHeader>()
                    .Where(h => h.TenantId == tenantId && !h.IsDeleted)
                    .ToListAsync();
                headers.Should().ContainSingle("默认分组应将全部好行合并组成单张期初库存单");
                openingId = headers[0].Id;

                var lines = await db.Queryable<WmsOpeningLine>()
                    .Where(l => l.HeaderId == openingId && !l.IsDeleted)
                    .OrderBy(l => l.Sort)
                    .ToListAsync();
                lines.Should().HaveCount(3);
                lines.Select(l => l.Qty).Should().Equal(10m, 30m, 40m);
            }
        }

        // 确认并审核该期初库存单，验证 3 条好行全部正常入账
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", token, new { ids = new[] { openingId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/inv_opening/status", token, new { ids = new[] { openingId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bals = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.WarehouseId == whId && !b.IsDeleted)
                    .ToListAsync();
                bals.Single(b => b.MaterialId == mat1Id).OnHand.Should().Be(10m);
                bals.Single(b => b.MaterialId == mat2Id).OnHand.Should().Be(30m);
                bals.Single(b => b.MaterialId == mat3Id).OnHand.Should().Be(40m);
            }
        }
    }
}
