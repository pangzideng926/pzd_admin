using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// WP6 Wave 6A-2：生产与质量系统数据源（md_operation / md_routing / md_bom / qm_*）、
/// MasterDataServiceExtensions 程序集扫描、MasterDataPageSeeder 幂等性、
/// LowCodeOptionsService 主数据过滤/回显、LowCodeImportService 事务全回滚多行错误收集集成测试。
/// </summary>
public sealed class MasterDataBomQualityImportTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MasterDataAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public MasterDataAppFactory()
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
                    services.AddMasterDataServices();

                    // 若 Core/ 尚未合并进当前工作树，注册最小测试桩源以使跨表 lookup (md_material/md_uom/md_partner) 映射到物理表
                    var hasCoreSources = services.Any(d =>
                        d.ServiceType == typeof(ISystemPageSource)
                        && d.ImplementationType?.Namespace?.EndsWith(".Core", StringComparison.Ordinal) == true);
                    if (!hasCoreSources)
                    {
                        services.AddScoped<ISystemPageSource>(_ => new TestStubSystemSource(
                            "md_material", "物料档案", "md_material",
                            [
                                new("code", "品号", "string", Length: 64, Required: true),
                                new("name", "品名", "string", Length: 200, Required: true),
                                new("spec", "规格", "string", Length: 200),
                                new("model", "型号", "string", Length: 120),
                                new("drawing_no", "图号", "string", Length: 120),
                                new("category_id", "物料分类", "string"),
                                new("source", "来源", "string", Length: 32, Required: true),
                                new("control_type", "管控类型", "string", Length: 16, Required: true),
                                new("stock_uom_id", "库存单位", "string", Required: true),
                                new("purchase_uom_id", "采购单位", "string"),
                                new("sales_uom_id", "销售单位", "string"),
                                new("shelf_life_days", "有效天数", "int"),
                                new("safety_stock", "安全库存", "decimal", Precision: 18, Scale: 4),
                                new("default_warehouse_id", "预设仓库", "string"),
                                new("default_location_id", "预设库位", "string"),
                                new("inspect_mode", "来料检验", "string", Length: 16, Required: true),
                                new("is_backflush", "倒扣料", "bool"),
                                new("default_package_spec_id", "默认包装规格", "string"),
                                new("status", "状态", "int"),
                                new("remark", "备注", "string", Length: 500)
                            ]));
                        services.AddScoped<ISystemPageSource>(_ => new TestStubSystemSource(
                            "md_uom", "计量单位", "md_uom",
                            [
                                new("code", "单位编码", "string", Length: 32, Required: true),
                                new("name", "单位名称", "string", Length: 64, Required: true),
                                new("precision", "小数位精度", "int", Required: true),
                                new("status", "状态", "int"),
                                new("remark", "备注", "string", Length: 255)
                            ]));
                        services.AddScoped<ISystemPageSource>(_ => new TestStubSystemSource(
                            "md_partner", "往来单位", "md_partner",
                            [
                                new("code", "单位编码", "string", Length: 64, Required: true),
                                new("name", "单位名称", "string", Length: 200, Required: true),
                                new("short_name", "简称", "string", Length: 100),
                                new("is_supplier", "供应商", "bool"),
                                new("is_customer", "客户", "bool"),
                                new("contact_name", "默认联系人", "string", Length: 64),
                                new("phone", "联系电话", "string", Length: 32),
                                new("address", "地址", "string", Length: 255),
                                new("tax_no", "税号", "string", Length: 64),
                                new("status", "状态", "int"),
                                new("remark", "备注", "string", Length: 500)
                            ]));
                    }
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task InitializeMasterDataAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            MasterDataSchemaMigrator.InitializeTables(db);
            await MasterDataPageSeeder.SeedAsync(db);
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == true)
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

    private sealed class TestStubSystemSource(
        string code,
        string name,
        string headerTable,
        IReadOnlyList<SystemFieldDescriptor> headerFields) : ISystemPageSource
    {
        public string Code => code;
        public string Name => name;
        public string Category => "master";
        public string AuditMode => "none";
        public string HeaderTable => headerTable;
        public IReadOnlyList<SystemDetailDescriptor> DetailTables => [];
        public IReadOnlyList<SystemFieldDescriptor> HeaderFields => headerFields;
        public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable { get; } =
            new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal);
        public IReadOnlyList<string> AllowedActions { get; } = ["builtin.new", "builtin.edit", "builtin.view", "builtin.delete", "builtin.import", "builtin.export"];
        public IReadOnlyList<string> StatusFields => [];
        public IReadOnlyList<string> FilterableFields => headerFields.Select(f => f.Code).ToList();
        public IReadOnlyList<string> SortableFields => headerFields.Select(f => f.Code).ToList();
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
        string? optionsJson = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(fileBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(fileContent, "file", fileName);
        if (optionsJson is not null)
        {
            content.Add(new StringContent(optionsJson, Encoding.UTF8, "text/plain"), "options");
        }
        req.Content = content;
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client, string tenantCode = "default", string account = "admin")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode, account, password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static byte[] BuildXlsxBytes(Action<DataTable> populate)
    {
        using var dt = new DataTable();
        populate(dt);
        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, dt);
        return ms.ToArray();
    }

    private static async Task<long> GetDefaultTenantIdAsync(ISqlSugarClient db)
    {
        using (db.WithoutTenantFilter())
        {
            return (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
        }
    }

    [Fact]
    public async Task DiScan_And_PageSeeder_ShouldBeIdempotent_AndPublishAll15MasterDataPages()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();

        // 1. 验证 AddMasterDataServices DI 注册与程序集扫描
        using (var scope = app.Factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<IBomQueryService>().Should().NotBeNull();
            sp.GetRequiredService<IMaterialQueries>().Should().NotBeNull();
            sp.GetRequiredService<IMasterDataReferenceGuard>().Should().NotBeNull();
            sp.GetRequiredService<ISceneDefaultResolver>().Should().BeOfType<MasterDataSceneDefaultResolver>();
            sp.GetServices<IParamDefinitionProvider>().Should().Contain(p => p is MasterDataParamDefinitionProvider);

            var registry = sp.GetRequiredService<ISystemPageSourceRegistry>();
            var prodQualityCodes = new[]
            {
                "md_operation",
                "md_routing",
                "md_bom",
                "qm_defect_category",
                "qm_defect",
                "qm_inspect_item"
            };

            foreach (var code in prodQualityCodes)
            {
                var src = registry.GetSource(code);
                src.Should().NotBeNull($"source {code} should be registered by assembly scan");
                registry.GetWriter(code).Should().NotBeNull($"writer {code} should be registered by assembly scan");
            }

            // 验证 Seeder 产出的 PageConfig 对所有已注册 SystemSource 校验通过
            var allConfigs = MasterDataPageSeeder.BuildAllPageConfigs();
            allConfigs.Should().HaveCount(15);
            foreach (var cfg in allConfigs)
            {
                PageConfigValidator.Validate(cfg).Should().BeEmpty($"PageConfig for {cfg.Basic.Code} must be valid");
                var sysSrc = registry.GetSource(cfg.Basic.SystemSource!);
                if (sysSrc is not null and not TestStubSystemSource)
                {
                    PageConfigValidator.ValidateAgainstSystemSource(cfg, sysSrc)
                        .Should().BeEmpty($"PageConfig for {cfg.Basic.Code} must match {sysSrc.Code}");
                }
            }
        }

        // 2. 验证 MasterDataPageSeeder.SeedAsync 重复执行幂等性
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var menuCountBefore = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
                var pageCountBefore = await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync();
                var versionCountBefore = await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync();
                var tableCountBefore = await db.Queryable<LcTable>().Where(t => !t.IsDeleted).CountAsync();

                await MasterDataPageSeeder.SeedAsync(db);

                (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCountBefore);
                (await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync()).Should().Be(pageCountBefore);
                (await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync()).Should().Be(versionCountBefore);
                (await db.Queryable<LcTable>().Where(t => !t.IsDeleted).CountAsync()).Should().Be(tableCountBefore);

                var baseDataDir = await db.Queryable<SysMenu>()
                    .FirstAsync(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Title == "基础数据");
                baseDataDir.Should().NotBeNull();

                var baseChildMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.ParentId == baseDataDir.Id && m.Type == MenuType.Menu)
                    .ToListAsync();
                baseChildMenus.Should().HaveCount(12);

                var mesDir = await db.Queryable<SysMenu>()
                    .FirstAsync(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == "/mes");
                mesDir.Should().NotBeNull();

                var mesChildMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.ParentId == mesDir.Id && m.Type == MenuType.Menu)
                    .ToListAsync();
                mesChildMenus.Where(m => m.LowCodeFormId != null).Should().HaveCount(3);

                var defaultTenantId = await GetDefaultTenantIdAsync(db);
                var publishedPages = await db.Queryable<LcPage>()
                    .Where(p => p.TenantId == defaultTenantId
                                && MasterDataPageSeeder.AllPageCodes.Contains(p.Code)
                                && !p.IsDeleted)
                    .ToListAsync();
                publishedPages.Should().HaveCount(15);
                publishedPages.Should().AllSatisfy(p =>
                {
                    p.Status.Should().Be(LcPageStatus.Published);
                    p.PublishedVersion.Should().BeGreaterThanOrEqualTo(1);
                    p.MenuId.Should().NotBeNull();
                });
            }
        }

        // 3. 验证系统数据源列表接口也能正常返回已扫描的数据源
        var token = await LoginAsync(client);
        var srcRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/system-sources", token));
        srcRes.StatusCode.Should().Be(HttpStatusCode.OK, await srcRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Bom_ShouldRejectDirectAndIndirectCycles_AndEnforceSingleActiveVersion()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();
        var token = await LoginAsync(client);

        long uomId, matAId, matBId, matCId, matDId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantId = await GetDefaultTenantIdAsync(db);
            using (db.WithoutTenantFilter())
            {
                var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "PCS", Name = "件", Precision = 0, Status = 1 };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var mA = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "BOM-A", Name = "成品A", StockUomId = uomId, Status = 1 };
                var mB = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "BOM-B", Name = "半成品B", StockUomId = uomId, Status = 1 };
                var mC = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "BOM-C", Name = "半成品C", StockUomId = uomId, Status = 1 };
                var mD = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "BOM-D", Name = "原料D", StockUomId = uomId, Status = 1 };
                await db.Insertable(new[] { mA, mB, mC, mD }).ExecuteCommandAsync();
                matAId = mA.Id;
                matBId = mB.Id;
                matCId = mC.Id;
                matDId = mD.Id;
            }
        }

        // 1. 直接自环 A -> A 被 422 拒绝
        var selfCycleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matAId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matAId.ToString(), qty = 1m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        selfCycleRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await selfCycleRes.Content.ReadAsStringAsync());
        var selfErrMsg = (await selfCycleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()!;
        selfErrMsg.Should().Contain("循环引用");

        // 2. 创建正常链路 B -> C，C -> D，A -> B
        var bomBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matBId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matCId.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.05m, issue_mode = "pick" }
            }
        }));
        bomBRes.StatusCode.Should().Be(HttpStatusCode.OK, await bomBRes.Content.ReadAsStringAsync());
        var bomBId = (await bomBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var bomCRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matCId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matDId.ToString(), qty = 3m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "backflush" }
            }
        }));
        bomCRes.StatusCode.Should().Be(HttpStatusCode.OK, await bomCRes.Content.ReadAsStringAsync());

        var bomARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matAId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matBId.ToString(), qty = 1m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        bomARes.StatusCode.Should().Be(HttpStatusCode.OK, await bomARes.Content.ReadAsStringAsync());

        // 3. 间接环路 D -> A（形成 A -> B -> C -> D -> A）应被 422 拒绝
        var indirectCycleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matDId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matAId.ToString(), qty = 1m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        indirectCycleRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var indirectMsg = (await indirectCycleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()!;
        indirectMsg.Should().Contain("循环引用");
        indirectMsg.Should().Contain("BOM-A");

        // 4. 同一父件不允许同时存在 2 个启用（status=1）版本
        var dupActiveRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matBId.ToString(),
            bom_version = "V2.0",
            effective_date = "2026-12-01",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matDId.ToString(), qty = 4m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        dupActiveRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await dupActiveRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()!
            .Should().Contain("只允许 1 个有效启用版本");

        // 5. 新建停用版本 V2.0（status=0）成功，然后停用 V1.0 再更新启用 V2.0 成功
        var disabledV2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matBId.ToString(),
            bom_version = "V2.0",
            effective_date = "2026-12-01",
            status = 0,
            lines = new[]
            {
                new { child_material_id = matDId.ToString(), qty = 4m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        disabledV2Res.StatusCode.Should().Be(HttpStatusCode.OK, await disabledV2Res.Content.ReadAsStringAsync());
        var bomBV2Id = (await disabledV2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 停用 V1.0
        var disableV1Res = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_bom/{bomBId}", token, new
        {
            version = 1,
            parent_material_id = matBId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-11-30",
            status = 0,
            lines = new[]
            {
                new { child_material_id = matCId.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.05m, issue_mode = "pick" }
            }
        }));
        disableV1Res.StatusCode.Should().Be(HttpStatusCode.OK, await disableV1Res.Content.ReadAsStringAsync());

        // 启用 V2.0
        var enableV2Res = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_bom/{bomBV2Id}", token, new
        {
            version = 1,
            parent_material_id = matBId.ToString(),
            bom_version = "V2.0",
            effective_date = "2026-12-01",
            status = 1,
            lines = new[]
            {
                new { child_material_id = matDId.ToString(), qty = 4m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" }
            }
        }));
        enableV2Res.StatusCode.Should().Be(HttpStatusCode.OK, await enableV2Res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Routing_Operation_And_QualitySources_ShouldSupportCrudGuardsAndExtColumns()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();
        var token = await LoginAsync(client);

        // 1. md_operation CRUD
        var op1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_operation", token, new
        {
            code = "OP-CUT",
            name = "下料",
            is_outsource = false,
            is_inspect = true,
            status = 1
        }));
        op1Res.StatusCode.Should().Be(HttpStatusCode.OK, await op1Res.Content.ReadAsStringAsync());
        var op1Id = (await op1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 2. md_routing CRUD（含明细 steps）
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = "RT-001",
            name = "标准机加路线",
            status = 1,
            steps = new[]
            {
                new { seq = 10, operation_id = op1Id, is_report = true, is_inspect = true, std_minutes = 15.5m }
            }
        }));
        routingRes.StatusCode.Should().Be(HttpStatusCode.OK, await routingRes.Content.ReadAsStringAsync());
        var routing = (await routingRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var routingId = routing.GetProperty("id").GetString()!;
        routing.GetProperty("steps").GetArrayLength().Should().Be(1);
        routing.GetProperty("steps")[0].GetProperty("std_minutes").GetDecimal().Should().Be(15.5m);

        // 被工艺路线引用的工序禁止删除（422）
        var delOpBlocked = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_operation", token, new { ids = new[] { op1Id } }));
        delOpBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 更新工艺路线
        var updRouting = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_routing/{routingId}", token, new
        {
            version = 1,
            code = "RT-001",
            name = "标准机加路线-更新",
            status = 1,
            steps = new[]
            {
                new { seq = 10, operation_id = op1Id, is_report = true, is_inspect = false, std_minutes = 20m }
            }
        }));
        updRouting.StatusCode.Should().Be(HttpStatusCode.OK, await updRouting.Content.ReadAsStringAsync());

        // 3. qm_defect_category + qm_defect CRUD 与分类树保护
        var catRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/qm_defect_category", token, new
        {
            code = "DC-SURFACE",
            name = "外观不良",
            sort = 1,
            status = 1
        }));
        catRes.StatusCode.Should().Be(HttpStatusCode.OK, await catRes.Content.ReadAsStringAsync());
        var catData = (await catRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var catId = catData.GetProperty("id").GetString()!;
        catData.GetProperty("tree_path").GetString().Should().Be($"/{catId}/");

        var defectRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/qm_defect", token, new
        {
            code = "DEF-SCRATCH",
            name = "表面划伤",
            category_id = catId,
            level = "major",
            status = 1
        }));
        defectRes.StatusCode.Should().Be(HttpStatusCode.OK, await defectRes.Content.ReadAsStringAsync());
        var defectId = (await defectRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 已被不良引用的分类不可删除
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/qm_defect_category", token, new { ids = new[] { catId } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 更新并删除不良后即可删除分类
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/qm_defect/{defectId}", token, new
        {
            version = 1,
            code = "DEF-SCRATCH",
            name = "表面划伤-修订",
            category_id = catId,
            level = "critical",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/qm_defect", token, new { ids = new[] { defectId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/qm_defect_category", token, new { ids = new[] { catId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. qm_inspect_item 添加扩展列并发布，验证 ext_* 透传
        var pagesRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages/all", token));
        pagesRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var inspectPage = (await pagesRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").EnumerateArray()
            .First(p => p.GetProperty("code").GetString() == "qm_inspect_item");
        var inspectPageId = inspectPage.GetProperty("id").GetString()!;
        var inspectConfig = JsonSerializer.Deserialize<PageConfig>(inspectPage.GetProperty("draftJson").GetString()!, JsonOptions)!;
        inspectConfig.Header.Fields.Add(new FieldConfig
        {
            Code = "inspect_tool",
            Label = "检测工具",
            DataType = "string",
            Length = 64,
            Control = "input",
            List = new FieldListConfig { Show = true, Condition = true }
        });

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{inspectPageId}", token, new { config = inspectConfig })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{inspectPageId}/publish", token, new { confirmDestructive = false })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 下限 > 上限应返回 422
        var badRangeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/qm_inspect_item", token, new
        {
            code = "INSP-BAD",
            name = "外径尺寸",
            kind = "measure",
            unit = "mm",
            std_value = 10m,
            upper = 9m,
            lower = 11m,
            is_key = true,
            status = 1
        }));
        badRangeRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var inspCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/qm_inspect_item", token, new
        {
            code = "INSP-OD",
            name = "外径尺寸",
            kind = "measure",
            unit = "mm",
            std_value = 10m,
            upper = 10.2m,
            lower = 9.8m,
            is_key = true,
            status = 1,
            inspect_tool = "千分尺"
        }));
        inspCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await inspCreateRes.Content.ReadAsStringAsync());
        var inspData = (await inspCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        inspData.GetProperty("inspect_tool").GetString().Should().Be("千分尺");
    }

    [Fact]
    public async Task OptionsService_ShouldHideDisabledMasterDataInSearch_ResolveDisabledById_AndSupportDynamicFilters()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();
        var token = await LoginAsync(client);

        long cat1Id, cat2Id, enabledMatId, disabledMatId, supplierId, customerId, disabledSupplierId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantId = await GetDefaultTenantIdAsync(db);
            using (db.WithoutTenantFilter())
            {
                var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "EA", Name = "个", Precision = 0, Status = 1 };
                await db.Insertable(uom).ExecuteCommandAsync();

                var cat1 = new MdMaterialCategory { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "CAT-1", Name = "五金类", Status = 1 };
                var cat2 = new MdMaterialCategory { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "CAT-2", Name = "电子类", Status = 1 };
                await db.Insertable(new[] { cat1, cat2 }).ExecuteCommandAsync();
                cat1Id = cat1.Id;
                cat2Id = cat2.Id;

                var m1 = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "MAT-ON", Name = "启用螺丝", CategoryId = cat1Id, StockUomId = uom.Id, Status = 1 };
                var m2 = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "MAT-ON-C2", Name = "启用芯片", CategoryId = cat2Id, StockUomId = uom.Id, Status = 1 };
                var mDis = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "MAT-OFF", Name = "停用老料号", CategoryId = cat1Id, StockUomId = uom.Id, Status = 0 };
                await db.Insertable(new[] { m1, m2, mDis }).ExecuteCommandAsync();
                enabledMatId = m1.Id;
                disabledMatId = mDis.Id;

                var sup = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "P-SUP", Name = "优质供应商", IsSupplier = true, IsCustomer = false, Status = 1 };
                var cus = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "P-CUS", Name = "核心客户", IsSupplier = false, IsCustomer = true, Status = 1 };
                var disSup = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "P-SUP-OFF", Name = "停用供应商", IsSupplier = true, IsCustomer = false, Status = 0 };
                await db.Insertable(new[] { sup, cus, disSup }).ExecuteCommandAsync();
                supplierId = sup.Id;
                customerId = cus.Id;
                disabledSupplierId = disSup.Id;
            }
        }

        // 1. 搜索主数据列表默认仅返回 status = 1，隐藏停用物料
        var searchMatRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_material", valueField = "id", labelField = "name" },
            page = 1,
            pageSize = 20
        }));
        searchMatRes.StatusCode.Should().Be(HttpStatusCode.OK, await searchMatRes.Content.ReadAsStringAsync());
        var searchMatItems = (await searchMatRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        searchMatItems.Select(x => x.GetProperty("value").GetString()!).Should().Contain(enabledMatId.ToString());
        searchMatItems.Select(x => x.GetProperty("value").GetString()!).Should().NotContain(disabledMatId.ToString());

        // 2. 按已选 ID 回显时，已停用主数据仍能正常返回显示标签
        var resolveDisabledRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_material", valueField = "id", labelField = "name" },
            values = new[] { disabledMatId.ToString() }
        }));
        resolveDisabledRes.StatusCode.Should().Be(HttpStatusCode.OK, await resolveDisabledRes.Content.ReadAsStringAsync());
        var resolvedItems = (await resolveDisabledRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        resolvedItems.Should().ContainSingle();
        resolvedItems[0].GetProperty("label").GetString().Should().Be("停用老料号");

        // 3. 按分类 category_id 动态过滤物料
        var filterCatRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_material", valueField = "id", labelField = "name" },
            @params = new Dictionary<string, object> { ["category_id"] = cat1Id.ToString() }
        }));
        filterCatRes.StatusCode.Should().Be(HttpStatusCode.OK, await filterCatRes.Content.ReadAsStringAsync());
        var catItems = (await filterCatRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        catItems.Should().ContainSingle().Which.GetProperty("label").GetString().Should().Be("启用螺丝");

        // 4. 往来单位按 partner_type 过滤供应商/客户且默认仅返回启用记录
        var supRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_partner", valueField = "id", labelField = "name" },
            @params = new Dictionary<string, object> { ["partner_type"] = "supplier" }
        }));
        supRes.StatusCode.Should().Be(HttpStatusCode.OK, await supRes.Content.ReadAsStringAsync());
        var supIds = (await supRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("value").GetString()!)
            .ToList();
        supIds.Should().Contain(supplierId.ToString());
        supIds.Should().NotContain(customerId.ToString());
        supIds.Should().NotContain(disabledSupplierId.ToString());

        var cusRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_partner", valueField = "id", labelField = "name" },
            @params = new Dictionary<string, object> { ["partner_type"] = "customer" }
        }));
        cusRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var cusIds = (await cusRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("value").GetString()!)
            .ToList();
        cusIds.Should().ContainSingle().Which.Should().Be(customerId.ToString());
    }

    [Fact]
    public async Task OptionsService_PageKeywordSearch_ShouldMatchBusinessCodeWhenValueFieldIsId_AndKeepLabelSearch()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();
        var token = await LoginAsync(client);

        long materialId, supplierId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantId = await GetDefaultTenantIdAsync(db);
            using (db.WithoutTenantFilter())
            {
                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = "EA",
                    Name = "个",
                    Precision = 0,
                    Status = 1
                };
                await db.Insertable(uom).ExecuteCommandAsync();

                var material = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = "UI-ME-001",
                    Name = "编码检索物料",
                    StockUomId = uom.Id,
                    Status = 1
                };
                var supplier = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = "UI-SUP01",
                    Name = "编码检索供应商",
                    IsSupplier = true,
                    IsCustomer = false,
                    Status = 1
                };
                await db.Insertable<MdMaterial>(material).ExecuteCommandAsync();
                await db.Insertable<MdPartner>(supplier).ExecuteCommandAsync();
                materialId = material.Id;
                supplierId = supplier.Id;
            }
        }

        // 按完整供应商编码搜索：lookup valueField 是 id，编码不在 value 中，必须额外命中业务编码列。
        var supplierByCodeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_partner", valueField = "id", labelField = "name" },
            keyword = "UI-SUP01",
            page = 1,
            pageSize = 20
        }));
        supplierByCodeRes.StatusCode.Should().Be(HttpStatusCode.OK, await supplierByCodeRes.Content.ReadAsStringAsync());
        var supplierByCodeItems = (await supplierByCodeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        supplierByCodeItems.Should().ContainSingle();
        supplierByCodeItems[0].GetProperty("value").GetString().Should().Be(supplierId.ToString());
        supplierByCodeItems[0].GetProperty("raw").GetProperty("code").GetString().Should().Be("UI-SUP01");

        // 按物料编码片段搜索：覆盖用户常见的模糊编码输入。
        var materialByCodeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_material", valueField = "id", labelField = "name" },
            keyword = "UI-ME",
            page = 1,
            pageSize = 20
        }));
        materialByCodeRes.StatusCode.Should().Be(HttpStatusCode.OK, await materialByCodeRes.Content.ReadAsStringAsync());
        var materialByCodeItems = (await materialByCodeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        materialByCodeItems.Should().ContainSingle();
        materialByCodeItems[0].GetProperty("value").GetString().Should().Be(materialId.ToString());
        materialByCodeItems[0].GetProperty("raw").GetProperty("code").GetString().Should().Be("UI-ME-001");

        // 名称片段搜索保持原行为。
        var supplierByNameRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", token, new
        {
            source = new { type = "page", pageCode = "md_partner", valueField = "id", labelField = "name" },
            keyword = "编码检索供应",
            page = 1,
            pageSize = 20
        }));
        supplierByNameRes.StatusCode.Should().Be(HttpStatusCode.OK, await supplierByNameRes.Content.ReadAsStringAsync());
        var supplierByNameItems = (await supplierByNameRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        supplierByNameItems.Should().ContainSingle();
        supplierByNameItems[0].GetProperty("value").GetString().Should().Be(supplierId.ToString());
    }

    [Fact]
    public async Task ImportService_MasterDataRollbackMode_ShouldCollectAllRowErrorsAndRollbackAllRows()
    {
        using var app = new MasterDataAppFactory();
        var client = app.CreateClient();
        await app.InitializeMasterDataAsync();
        var token = await LoginAsync(client);

        // 1. 构造含多行不同阶段错误的检验项目导入文件：
        // Row 2: 正常行 (INSP-IMP-1)
        // Row 3: 标准值为无效数字（类型转换错误）
        // Row 4: 检验类型无效（选项校验失败）
        // Row 5: 下限 > 上限（领域门禁 BizException 422）
        // Row 6: 与 Row 2 同编码 INSP-IMP-1（同批次内唯一性冲突）
        var badXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("项目编码");
            dt.Columns.Add("项目名称");
            dt.Columns.Add("检验类型");
            dt.Columns.Add("标准值");
            dt.Columns.Add("上限");
            dt.Columns.Add("下限");
            dt.Rows.Add("INSP-IMP-1", "有效项目", "计量", "10", "10.5", "9.5");
            dt.Rows.Add("INSP-IMP-2", "格式错项目", "计量", "not-a-number", "10", "9");
            dt.Rows.Add("INSP-IMP-3", "类型错项目", "非法类型", "10", "11", "9");
            dt.Rows.Add("INSP-IMP-4", "上下限倒挂", "计量", "10", "8", "12");
            dt.Rows.Add("INSP-IMP-1", "重复编码项目", "计数", "", "", "");
        });

        var optionsJson = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["code"] = "项目编码",
                ["name"] = "项目名称",
                ["kind"] = "检验类型",
                ["std_value"] = "标准值",
                ["upper"] = "上限",
                ["lower"] = "下限"
            },
            mode = "strict"
        });

        var badImportRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/qm_inspect_item/import/execute",
            token,
            badXlsx,
            "inspect_items_invalid.xlsx",
            optionsJson));
        badImportRes.StatusCode.Should().Be(HttpStatusCode.OK, await badImportRes.Content.ReadAsStringAsync());

        var badData = (await badImportRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        badData.GetProperty("status").GetString().Should().Be("Failed");
        badData.GetProperty("successRows").GetInt32().Should().Be(0);
        badData.GetProperty("failedRows").GetInt32().Should().Be(5);

        var errors = badData.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().HaveCount(4, "must collect errors from all 4 invalid rows instead of breaking on the first error");
        errors.Select(e => e.GetProperty("rowNumber").GetInt32()).Should().ContainInOrder(3, 4, 5, 6);
        errors[0].GetProperty("reason").GetString().Should().Contain("有效数字");
        errors[1].GetProperty("reason").GetString().Should().Contain("不在可选范围内");
        errors[2].GetProperty("reason").GetString().Should().Contain("下限不能大于上限");
        errors[3].GetProperty("reason").GetString().Should().Contain("已存在");

        // 确认第 2 行有效记录也已全量回滚，数据库中 0 新增
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var count = await db.Queryable<QmInspectItem>()
                    .Where(x => x.Code.StartsWith("INSP-IMP-") && !x.IsDeleted)
                    .CountAsync();
                count.Should().Be(0);
            }
        }

        // 2. 全部行合法时统一提交成功（且主数据页不传 mode 也默认全校验回滚）
        var goodXlsx = BuildXlsxBytes(dt =>
        {
            dt.Columns.Add("项目编码");
            dt.Columns.Add("项目名称");
            dt.Columns.Add("检验类型");
            dt.Columns.Add("标准值");
            dt.Columns.Add("上限");
            dt.Columns.Add("下限");
            dt.Rows.Add("INSP-IMP-1", "外径检验", "计量", "10", "10.5", "9.5");
            dt.Rows.Add("INSP-IMP-2", "外观检验", "计数", "", "", "");
        });

        var goodOptionsJson = JsonSerializer.Serialize(new
        {
            headerMapping = new Dictionary<string, string>
            {
                ["code"] = "项目编码",
                ["name"] = "项目名称",
                ["kind"] = "检验类型",
                ["std_value"] = "标准值",
                ["upper"] = "上限",
                ["lower"] = "下限"
            }
        });

        var goodRes = await client.SendAsync(AuthorizedMultipart(
            "/api/v1/lc/qm_inspect_item/import/execute",
            token,
            goodXlsx,
            "inspect_items_valid.xlsx",
            goodOptionsJson));
        goodRes.StatusCode.Should().Be(HttpStatusCode.OK, await goodRes.Content.ReadAsStringAsync());

        var goodData = (await goodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        goodData.GetProperty("status").GetString().Should().Be("Succeeded");
        goodData.GetProperty("successRows").GetInt32().Should().Be(2);
        goodData.GetProperty("failedRows").GetInt32().Should().Be(0);
    }
}
