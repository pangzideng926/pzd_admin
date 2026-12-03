using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S6 B6-01（检验方案与优先级解析/IQC回退）、B6-02（GB/T 2828.1 抽样引擎与严宽转移）与 B6-05（统一质量门禁与审计日志）全链路测试。
/// </summary>
public sealed class QmsEngineAndSamplingTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class QmsEngineAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public QmsEngineAppFactory()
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
                    services.AddQmsEngineServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            PurchaseSchemaMigrator.InitializeTables(db);
            QmsEngineSchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
            await QmsEngineSeeder.SeedAsync(db);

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

    private sealed record MasterFixture(
        long TenantId,
        long OrgId,
        long AdminId,
        long UomId,
        long WhId,
        long LocId,
        long CategoryParentId,
        long CategoryChildId,
        long SupplierAId,
        long SupplierBId,
        long CustomerAId,
        long MaterialWithPlanId,
        long MaterialLegacyIqcId,
        long InspectItemMeasureId,
        long InspectItemCountId);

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

    private static async Task<string> LoginAdminAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123",
            client = "web"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)!
            .GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<MasterFixture> SeedMasterFixtureAsync(QmsEngineAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var orgId = admin.OrgId;
            var now = DateTime.UtcNow;

            var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "PCS-QMSE", Name = "件", Precision = 2, Status = 1, CreatedAt = now, UpdatedAt = now };
            var wh = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "WH-QMSE", Name = "QMS测试仓", Type = WarehouseTypes.Normal, Status = 1, CreatedAt = now, UpdatedAt = now };
            var loc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, WarehouseId = wh.Id, Code = "LOC-QMSE-01", Name = "检验区", Status = 1, CreatedAt = now, UpdatedAt = now };

            var catParent = new MdMaterialCategory { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, ParentId = 0, Code = "CAT-QMS-P", Name = "金属材料", TreePath = "/", Status = 1, CreatedAt = now, UpdatedAt = now };
            var catChild = new MdMaterialCategory { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, ParentId = catParent.Id, Code = "CAT-QMS-C", Name = "精密轴件", TreePath = $"/{catParent.Id}/", Status = 1, CreatedAt = now, UpdatedAt = now };

            var supA = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "SUP-QMSE-A", Name = "供应商A", IsSupplier = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var supB = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "SUP-QMSE-B", Name = "供应商B", IsSupplier = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var custA = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "CUS-QMSE-A", Name = "客户A", IsCustomer = true, Status = 1, CreatedAt = now, UpdatedAt = now };

            var matPlan = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = "MAT-QMSE-01",
                Name = "精密主轴",
                CategoryId = catChild.Id,
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Required,
                StockUomId = uom.Id,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            var matLegacy = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = "MAT-QMSE-LEGACY",
                Name = "老IQC回退物料",
                CategoryId = null,
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Strict,
                StockUomId = uom.Id,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            var itemMeasure = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = "QM-OD",
                Name = "外径尺寸",
                Kind = InspectItemKinds.Measure,
                Unit = "mm",
                StdValue = 20.0m,
                Lower = 19.95m,
                Upper = 20.05m,
                IsKey = true,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            var itemCount = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = "QM-APPEAR",
                Name = "外观划伤",
                Kind = InspectItemKinds.Count,
                IsKey = false,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            var matLegacyInspect = new MdMaterialInspect
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                HeaderId = matLegacy.Id,
                Sort = 1,
                InspectItemId = itemMeasure.Id,
                SamplingMode = MaterialSamplingModes.Fixed,
                SamplingValue = 5m,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(loc).ExecuteCommandAsync();
            await db.Insertable(new[] { catParent, catChild }).ExecuteCommandAsync();
            await db.Insertable(new[] { supA, supB, custA }).ExecuteCommandAsync();
            await db.Insertable(new[] { matPlan, matLegacy }).ExecuteCommandAsync();
            await db.Insertable(new[] { itemMeasure, itemCount }).ExecuteCommandAsync();
            await db.Insertable(matLegacyInspect).ExecuteCommandAsync();

            return new MasterFixture(
                tenant.Id, orgId, admin.Id, uom.Id, wh.Id, loc.Id,
                catParent.Id, catChild.Id, supA.Id, supB.Id, custA.Id,
                matPlan.Id, matLegacy.Id, itemMeasure.Id, itemCount.Id);
        }
    }

    [Fact]
    public async Task InspectPlan_ShouldSupportLifecycleVersioningPriorityResolutionAndIqcFallback()
    {
        using var app = new QmsEngineAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 验证 Seeder 幂等播种菜单与权限码
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await QmsEngineSeeder.SeedAsync(db); // 再次调用应幂等
            using (db.WithoutTenantFilter())
            {
                var menus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && (m.Path == "/qms/inspect-plans" || m.Path == "/qms/gate-logs"))
                    .ToListAsync();
                menus.Should().HaveCount(2);
            }
        }

        // 2. 创建 4 个不同优先级的 IQC 方案并依次审核
        async Task<InspectPlanDto> CreateAndAuditPlanAsync(
            string code,
            string name,
            long? materialId,
            long? categoryId,
            long? partnerId,
            decimal aql)
        {
            var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
            {
                PlanCode = code,
                PlanName = name,
                Stage = "IQC",
                MaterialId = materialId,
                MaterialCategoryId = categoryId,
                PartnerId = partnerId,
                SamplingMode = "aql",
                InspectionLevel = "II",
                DefaultAql = aql,
                Items =
                [
                    new SaveInspectPlanItemRequest
                    {
                        Seq = 1,
                        InspectItemId = fx.InspectItemMeasureId,
                        InspectType = "quantitative",
                        DefectLevel = "critical",
                        IsMandatory = true
                    }
                ]
            }));
            var createBody = await createRes.Content.ReadAsStringAsync();
            createRes.StatusCode.Should().Be(HttpStatusCode.OK, createBody);
            var created = JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(createBody, JsonOptions)!.Data!;
            created.DocStatus.Should().Be(InspectPlanDocStatus.Draft);
            created.Items.Should().ContainSingle(i => i.ItemCode == "QM-OD" && i.LowerLimit == 19.95m && i.UpperLimit == 20.05m);

            var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{created.Id}/audit", token));
            var auditBody = await auditRes.Content.ReadAsStringAsync();
            auditRes.StatusCode.Should().Be(HttpStatusCode.OK, auditBody);
            return JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(auditBody, JsonOptions)!.Data!;
        }

        var catGeneric = await CreateAndAuditPlanAsync("PLAN-CAT-GEN", "类别通用方案", null, fx.CategoryChildId, null, 2.5m);
        var catPartner = await CreateAndAuditPlanAsync("PLAN-CAT-SUP", "类别+供应商方案", null, fx.CategoryChildId, fx.SupplierAId, 1.5m);
        var matGeneric = await CreateAndAuditPlanAsync("PLAN-MAT-GEN", "物料通用方案", fx.MaterialWithPlanId, null, null, 1.0m);
        var matPartner = await CreateAndAuditPlanAsync("PLAN-MAT-SUP", "物料+供应商方案", fx.MaterialWithPlanId, null, fx.SupplierAId, 0.65m);

        // 3. 验证已审核方案只读：修改/删除返回 422
        var updateAudited = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/qms/inspect-plans/{matPartner.Id}", token, new SaveInspectPlanRequest
        {
            PlanCode = matPartner.PlanCode,
            PlanName = "试图篡改已审核方案",
            Stage = "IQC",
            SamplingMode = "aql",
            InspectionLevel = "II",
            DefaultAql = 0.65m
        }));
        updateAudited.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var deleteAudited = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/qms/inspect-plans/{matPartner.Id}", token));
        deleteAudited.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 4. 验证精准优先级解析：物料+往来单位 > 物料通用 > 物料类别+往来单位 > 物料类别通用
        async Task<ResolvedInspectPlanDto?> ResolveAsync(string stage, long materialId, long? partnerId)
        {
            var url = $"/api/v1/qms/inspect-plans/resolve?stage={stage}&materialId={materialId}"
                      + (partnerId.HasValue ? $"&partnerId={partnerId.Value}" : "");
            var res = await client.SendAsync(Authorized(HttpMethod.Get, url, token));
            var body = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonSerializer.Deserialize<ApiResult<ResolvedInspectPlanDto?>>(body, JsonOptions)!.Data;
        }

        // Tier 1: 物料 + SupplierA
        var r1 = await ResolveAsync("IQC", fx.MaterialWithPlanId, fx.SupplierAId);
        r1.Should().NotBeNull();
        r1!.PlanCode.Should().Be("PLAN-MAT-SUP");
        r1.MatchScope.Should().Be("material_partner");
        r1.DefaultAql.Should().Be(0.65m);

        // Tier 2: 物料 + SupplierB（无专属时退回物料通用）
        var r2 = await ResolveAsync("IQC", fx.MaterialWithPlanId, fx.SupplierBId);
        r2!.PlanCode.Should().Be("PLAN-MAT-GEN");
        r2.MatchScope.Should().Be("material");

        // 失效物料+SupplierA 和物料通用，应落到 Tier 3（类别+SupplierA）和 Tier 4（类别通用）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{matPartner.Id}/invalidate", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{matGeneric.Id}/invalidate", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var r3 = await ResolveAsync("IQC", fx.MaterialWithPlanId, fx.SupplierAId);
        r3!.PlanCode.Should().Be("PLAN-CAT-SUP");
        r3.MatchScope.Should().Be("category_partner");

        var r4 = await ResolveAsync("IQC", fx.MaterialWithPlanId, fx.SupplierBId);
        r4!.PlanCode.Should().Be("PLAN-CAT-GEN");
        r4.MatchScope.Should().Be("category");

        // 5. 验证 new-version 生成 V2.0 草稿并可修改、删除或审核
        var newVerRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{catGeneric.Id}/new-version", token, new CreateNewVersionRequest()));
        var newVerBody = await newVerRes.Content.ReadAsStringAsync();
        newVerRes.StatusCode.Should().Be(HttpStatusCode.OK, newVerBody);
        var v2 = JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(newVerBody, JsonOptions)!.Data!;
        v2.PlanCode.Should().Be("PLAN-CAT-GEN");
        v2.Version.Should().Be("V2.0");
        v2.DocStatus.Should().Be(InspectPlanDocStatus.Draft);
        v2.Items.Should().HaveCount(1);

        // 6. 验证 IQC 兼容回退：未配置方案的严格检验物料回退读取 MdMaterial + qm_inspect_item
        var legacyResolved = await ResolveAsync("IQC", fx.MaterialLegacyIqcId, fx.SupplierAId);
        legacyResolved.Should().NotBeNull();
        legacyResolved!.IsFallback.Should().BeTrue();
        legacyResolved.FallbackSource.Should().Be("material_master");
        legacyResolved.LegacyInspectMode.Should().Be(MaterialInspectModes.Strict);
        legacyResolved.InspectRequired.Should().BeTrue();
        legacyResolved.Items.Should().ContainSingle(i => i.ItemCode == "QM-OD" && i.FixedSampleQty == 5m);

        // 非 IQC 阶段无方案返回 null
        var missingFqc = await ResolveAsync("FQC", fx.MaterialLegacyIqcId, null);
        missingFqc.Should().BeNull();
    }

    [Fact]
    public async Task SamplingEngine_ShouldMatchGb2828TablesAndExecuteAllSwitchingRules()
    {
        using var app = new QmsEngineAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        async Task<SamplingCalculateResult> CalcAsync(SamplingCalculateRequest req)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/sampling/calculate", token, req));
            var body = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonSerializer.Deserialize<ApiResult<SamplingCalculateResult>>(body, JsonOptions)!.Data!;
        }

        // 1. GB/T 2828.1 典型对照：批量 1000 / 水平 II / AQL 1.0
        var n1000Normal = await CalcAsync(new SamplingCalculateRequest
        {
            SamplingMode = "aql",
            LotSize = 1000,
            InspectionLevel = "II",
            Aql = 1.0m,
            Severity = "Normal"
        });
        n1000Normal.CodeLetter.Should().Be("J");
        n1000Normal.SampleQty.Should().Be(80);
        n1000Normal.Ac.Should().Be(2);
        n1000Normal.Re.Should().Be(3);

        var n1000Tightened = await CalcAsync(new SamplingCalculateRequest
        {
            SamplingMode = "aql",
            LotSize = 1000,
            InspectionLevel = "II",
            Aql = 1.0m,
            Severity = "Tightened"
        });
        n1000Tightened.CodeLetter.Should().Be("J");
        n1000Tightened.SampleQty.Should().Be(80);
        n1000Tightened.Ac.Should().Be(1);
        n1000Tightened.Re.Should().Be(2);

        var n1000Reduced = await CalcAsync(new SamplingCalculateRequest
        {
            SamplingMode = "aql",
            LotSize = 1000,
            InspectionLevel = "II",
            Aql = 1.0m,
            Severity = "Reduced"
        });
        n1000Reduced.CodeLetter.Should().Be("J");
        n1000Reduced.SampleQty.Should().Be(32);
        n1000Reduced.Ac.Should().Be(1);
        n1000Reduced.Re.Should().Be(2);

        // 2. 箭头跳转规则验证：批量 500 / 水平 II / AQL 0.65 (字码 H)
        var arrowNormal = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "aql", LotSize = 500, InspectionLevel = "II", Aql = 0.65m, Severity = "Normal" });
        arrowNormal.CodeLetter.Should().Be("H");
        arrowNormal.RedirectedCodeLetter.Should().Be("J");
        arrowNormal.SampleQty.Should().Be(80);
        arrowNormal.Ac.Should().Be(1);
        arrowNormal.Re.Should().Be(2);

        var arrowTightened = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "aql", LotSize = 500, InspectionLevel = "II", Aql = 0.65m, Severity = "Tightened" });
        arrowTightened.CodeLetter.Should().Be("H");
        arrowTightened.RedirectedCodeLetter.Should().Be("G");
        arrowTightened.SampleQty.Should().Be(32);
        arrowTightened.Ac.Should().Be(0);
        arrowTightened.Re.Should().Be(1);

        // 3. 批量 3000 / 水平 II / AQL 2.5 -> 字码 K, n=125, Ac=7, Re=8
        var kPlan = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "aql", LotSize = 3000, InspectionLevel = "II", Aql = 2.5m, Severity = "Normal" });
        kPlan.CodeLetter.Should().Be("K");
        kPlan.SampleQty.Should().Be(125);
        kPlan.Ac.Should().Be(7);
        kPlan.Re.Should().Be(8);

        // 4. 检验水平 I / III 及 sampleSize > lotSize 全检截断
        var levelI = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "aql", LotSize = 1000, InspectionLevel = "I", Aql = 1.0m, Severity = "Normal" });
        levelI.CodeLetter.Should().Be("G");

        var fullTrunc = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "aql", LotSize = 10, InspectionLevel = "II", Aql = 0.65m, Severity = "Normal" });
        fullTrunc.SampleQty.Should().Be(10);
        fullTrunc.IsFullInspection.Should().BeTrue();
        fullTrunc.Ac.Should().Be(0);
        fullTrunc.Re.Should().Be(1);

        // 5. 固定与百分比抽样
        var fixedCalc = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "fixed", LotSize = 12, FixedSampleQty = 20 });
        fixedCalc.SampleQty.Should().Be(12);
        fixedCalc.IsFullInspection.Should().BeTrue();

        var pctCalc = await CalcAsync(new SamplingCalculateRequest { SamplingMode = "percent", LotSize = 21, SamplePercent = 10m });
        pctCalc.SampleQty.Should().Be(3);
        pctCalc.IsFullInspection.Should().BeFalse();

        // 6. 严宽转移全状态机验证（Normal -> Tightened -> Discontinue -> Normal -> Reduced -> Normal）
        async Task<AqlSwitchTransitionResult> RecordAsync(bool accepted, string docNo)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/sampling/record-result", token, new RecordInspectionResultRequest
            {
                Stage = "IQC",
                MaterialId = fx.MaterialWithPlanId,
                PartnerId = fx.SupplierAId,
                Accepted = accepted,
                DocNo = docNo
            }));
            var body = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonSerializer.Deserialize<ApiResult<AqlSwitchTransitionResult>>(body, JsonOptions)!.Data!;
        }

        // 6.1 Normal 中 5 批内 2 批不接收 -> Tightened
        (await RecordAsync(true, "LOT-1")).CurrentSeverity.Should().Be("Normal");
        (await RecordAsync(false, "LOT-2")).CurrentSeverity.Should().Be("Normal");
        (await RecordAsync(true, "LOT-3")).CurrentSeverity.Should().Be("Normal");
        var toTightened = await RecordAsync(false, "LOT-4");
        toTightened.Switched.Should().BeTrue();
        toTightened.CurrentSeverity.Should().Be("Tightened");

        // 6.2 加严下连续 5 批不接收 -> DiscontinueSuggested = true
        for (var i = 1; i <= 4; i++)
        {
            var r = await RecordAsync(false, $"LOT-T-FAIL-{i}");
            r.DiscontinueSuggested.Should().BeFalse();
        }
        var discontinued = await RecordAsync(false, "LOT-T-FAIL-5");
        discontinued.CurrentSeverity.Should().Be("Tightened");
        discontinued.DiscontinueSuggested.Should().BeTrue();

        // 6.3 加严下连续 5 批初次检验接收 -> Normal
        for (var i = 1; i <= 4; i++)
        {
            var r = await RecordAsync(true, $"LOT-T-PASS-{i}");
            r.CurrentSeverity.Should().Be("Tightened");
        }
        var backToNormal = await RecordAsync(true, "LOT-T-PASS-5");
        backToNormal.Switched.Should().BeTrue();
        backToNormal.CurrentSeverity.Should().Be("Normal");
        backToNormal.DiscontinueSuggested.Should().BeFalse();

        // 6.4 Normal 下连续 10 批接收 -> Reduced
        for (var i = 1; i <= 9; i++)
        {
            var r = await RecordAsync(true, $"LOT-N-PASS-{i}");
            r.CurrentSeverity.Should().Be("Normal");
        }
        var toReduced = await RecordAsync(true, "LOT-N-PASS-10");
        toReduced.Switched.Should().BeTrue();
        toReduced.CurrentSeverity.Should().Be("Reduced");

        // 查询当前状态接口，并验证未显式指定 Severity 时试算自动引用 Reduced
        var stateRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/qms/sampling/switch-state?stage=IQC&materialId={fx.MaterialWithPlanId}&partnerId={fx.SupplierAId}",
            token));
        var stateBody = await stateRes.Content.ReadAsStringAsync();
        stateRes.StatusCode.Should().Be(HttpStatusCode.OK, stateBody);
        var stateDto = JsonSerializer.Deserialize<ApiResult<AqlSwitchStateDto>>(stateBody, JsonOptions)!.Data!;
        stateDto.CurrentSeverity.Should().Be("Reduced");

        var autoSeverityCalc = await CalcAsync(new SamplingCalculateRequest
        {
            SamplingMode = "aql",
            LotSize = 1000,
            InspectionLevel = "II",
            Aql = 1.0m,
            Stage = "IQC",
            MaterialId = fx.MaterialWithPlanId,
            PartnerId = fx.SupplierAId
        });
        autoSeverityCalc.Severity.Should().Be("Reduced");
        autoSeverityCalc.SampleQty.Should().Be(32);

        // 6.5 Reduced 下出现 1 批不接收 -> 立即转回 Normal
        var reducedFail = await RecordAsync(false, "LOT-R-FAIL-1");
        reducedFail.Switched.Should().BeTrue();
        reducedFail.CurrentSeverity.Should().Be("Normal");
    }

    [Fact]
    public async Task QualityGate_ShouldBlockPassBypassAndWriteAuditLogs()
    {
        using var app = new QmsEngineAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 先为 FQC 阶段创建并审核一个检验方案
        var planRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = "PLAN-FQC-GATE",
            PlanName = "成品FQC方案",
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 5m
        }));
        planRes.StatusCode.Should().Be(HttpStatusCode.OK, await planRes.Content.ReadAsStringAsync());
        var plan = JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(await planRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{plan.Id}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<QualityGateResult> CheckAsync(QualityGateCheckRequest req)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/gates/check", token, req));
            var body = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonSerializer.Deserialize<ApiResult<QualityGateResult>>(body, JsonOptions)!.Data!;
        }

        // 1. 有生效 FQC 方案但未传入检验结论 -> Blocked
        var blockedNoInspect = await CheckAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            SourcePage = "mes_finish_in",
            SourceId = 1001,
            SourceNo = "FIN-001"
        });
        blockedNoInspect.Allowed.Should().BeFalse();
        blockedNoInspect.Decision.Should().Be("Blocked");
        blockedNoInspect.PlanId.Should().Be(plan.Id);
        blockedNoInspect.LogId.Should().BeGreaterThan(0);

        // 2. 传入不合格结论 -> Blocked
        var blockedFail = await CheckAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            SourcePage = "mes_finish_in",
            SourceId = 1002,
            SourceNo = "FIN-002",
            InspectionId = 8801,
            InspectionConclusion = "unqualified"
        });
        blockedFail.Allowed.Should().BeFalse();
        blockedFail.Decision.Should().Be("Blocked");

        // 3. 传入合格结论 -> Pass
        var passed = await CheckAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            SourcePage = "mes_finish_in",
            SourceId = 1003,
            SourceNo = "FIN-003",
            InspectionId = 8802,
            InspectionConclusion = "qualified"
        });
        passed.Allowed.Should().BeTrue();
        passed.Decision.Should().Be("Pass");
        passed.PlanId.Should().Be(plan.Id);

        // 4. 按物料配置门禁豁免开关 -> Bypassed
        var overrideRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/gates/overrides", token, new SaveGateOverrideRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            IsBypassed = true,
            Reason = "紧急客户特批免终检放行",
            Status = 1
        }));
        var overrideBody = await overrideRes.Content.ReadAsStringAsync();
        overrideRes.StatusCode.Should().Be(HttpStatusCode.OK, overrideBody);

        var bypassedByMat = await CheckAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialWithPlanId,
            SourcePage = "mes_finish_in",
            SourceId = 1004,
            SourceNo = "FIN-004"
        });
        bypassedByMat.Allowed.Should().BeTrue();
        bypassedByMat.Decision.Should().Be("Bypassed");

        // 5. 按系统参数关闭 OQC 门禁（例如按客户关闭或全局关闭）-> Bypassed
        var setParamRes = await client.SendAsync(Authorized(
            HttpMethod.Put,
            $"/api/v1/params/{QmsEngineParamKeys.GateOqcEnabled}/values",
            token,
            new ParamValueSaveRequest
            {
                ScopeType = ParamScopeTypes.Partner,
                ScopeId = fx.CustomerAId,
                Value = "false"
            }));
        setParamRes.StatusCode.Should().Be(HttpStatusCode.OK, await setParamRes.Content.ReadAsStringAsync());

        var bypassedByParam = await CheckAsync(new QualityGateCheckRequest
        {
            Stage = "OQC",
            MaterialId = fx.MaterialWithPlanId,
            PartnerId = fx.CustomerAId,
            SourcePage = "sal_delivery",
            SourceId = 2001,
            SourceNo = "SD-001",
            RequirePlan = true
        });
        bypassedByParam.Allowed.Should().BeTrue();
        bypassedByParam.Decision.Should().Be("Bypassed");

        // 6. 验证 qm_gate_log 审计留痕可分页查询
        var logsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/qms/gates/logs?page=1&pageSize=20", token));
        var logsBody = await logsRes.Content.ReadAsStringAsync();
        logsRes.StatusCode.Should().Be(HttpStatusCode.OK, logsBody);
        var logs = JsonSerializer.Deserialize<ApiResult<PagedResult<GateLogDto>>>(logsBody, JsonOptions)!.Data!;
        logs.Total.Should().BeGreaterThanOrEqualTo(5);
        logs.Items.Should().Contain(l => l.SourceNo == "FIN-001" && l.Decision == "Blocked");
        logs.Items.Should().Contain(l => l.SourceNo == "FIN-003" && l.Decision == "Pass");
        logs.Items.Should().Contain(l => l.SourceNo == "FIN-004" && l.Decision == "Bypassed" && l.BypassReason == "紧急客户特批免终检放行");
        logs.Items.Should().Contain(l => l.SourceNo == "SD-001" && l.Decision == "Bypassed");
    }
}
