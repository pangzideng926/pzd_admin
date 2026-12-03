using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Services;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniExcelLibs;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S3 B3-01（BOM 升级：审核状态、版本生效/失效、替代料、多级展开与导出、Where-Used 反查）
/// 与 B3-02（工艺路线升级：审核状态、多版本有效期、工作中心、检验点、标准工时、前后工序拓扑与环路拦截）集成测试。
/// </summary>
public sealed class MesBomRoutingUpgradeTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class MesUpgradeAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public MesUpgradeAppFactory()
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
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task SetTenantMesEnabledAsync(bool enabled)
        {
            using var scope = Factory.Services.CreateScope();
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

        public async Task<long> GetDefaultTenantIdAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                return (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
            }
        }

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

    private static async Task<string> LoginAsync(HttpClient client, string tenantCode = "default", string account = "admin")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode, account, password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<(long UomId, long MatAId, long MatBId, long MatCId, long MatSId, long Op1Id, long Op2Id, long Op3Id)>
        SeedBaseDataAsync(MesUpgradeAppFactory app)
    {
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantId = await app.GetDefaultTenantIdAsync();

        using (db.WithoutTenantFilter())
        {
            var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "PCS", Name = "件", Precision = 2, Status = 1 };
            await db.Insertable(uom).ExecuteCommandAsync();

            var mA = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "FG-A", Name = "成品A", StockUomId = uom.Id, Status = 1 };
            var mB = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "SFG-B", Name = "半成品B", StockUomId = uom.Id, Status = 1 };
            var mC = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "RM-C", Name = "原料C", StockUomId = uom.Id, Status = 1 };
            var mS = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "RM-S", Name = "替代料S", StockUomId = uom.Id, Status = 1 };
            await db.Insertable(new[] { mA, mB, mC, mS }).ExecuteCommandAsync();

            var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "OP-10", Name = "下料", Status = 1 };
            var op2 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "OP-20", Name = "加工", Status = 1 };
            var op3 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Code = "OP-30", Name = "包装", Status = 1 };
            await db.Insertable(new[] { op1, op2, op3 }).ExecuteCommandAsync();

            return (uom.Id, mA.Id, mB.Id, mC.Id, mS.Id, op1.Id, op2.Id, op3.Id);
        }
    }

    [Fact]
    public async Task LegacySqliteSchema_ShouldMigrateBomRoutingColumnsAndSubstituteTableIdempotently()
    {
        var cs = $"Data Source=legacy_md_upgrade_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();
        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        // 构造一期旧版表结构（无 doc_status/effective_to/routing_version/work_center_id 等新列，无 md_bom_substitute）
        db.Ado.ExecuteCommand("""
            CREATE TABLE "md_bom" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "org_id" INTEGER NOT NULL DEFAULT 0,
                "parent_material_id" INTEGER NOT NULL,
                "bom_version" VARCHAR(32) NOT NULL,
                "effective_date" TEXT NOT NULL,
                "status" INTEGER NOT NULL,
                "remark" TEXT NULL,
                "version" INTEGER NOT NULL DEFAULT 1,
                "progress" INTEGER NOT NULL DEFAULT 0,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );
            INSERT INTO "md_bom" ("id","org_id","parent_material_id","bom_version","effective_date","status","version","progress","tenant_id","created_by","created_at","updated_by","updated_at","is_deleted")
            VALUES (1001, 0, 5001, 'V1.0', '2026-11-30', 1, 1, 0, 1, 0, '2026-11-30', 0, '2026-11-30', 0);

            CREATE TABLE "md_routing" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "org_id" INTEGER NOT NULL DEFAULT 0,
                "code" VARCHAR(64) NOT NULL,
                "name" VARCHAR(120) NOT NULL,
                "material_id" INTEGER NULL,
                "status" INTEGER NOT NULL,
                "remark" TEXT NULL,
                "version" INTEGER NOT NULL DEFAULT 1,
                "progress" INTEGER NOT NULL DEFAULT 0,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );
            INSERT INTO "md_routing" ("id","org_id","code","name","material_id","status","version","progress","tenant_id","created_by","created_at","updated_by","updated_at","is_deleted")
            VALUES (2001, 0, 'RT-LEGACY', '旧版路线', 5001, 1, 1, 0, 1, 0, '2026-11-30', 0, '2026-11-30', 0);

            CREATE TABLE "md_routing_step" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "org_id" INTEGER NOT NULL DEFAULT 0,
                "header_id" INTEGER NOT NULL,
                "sort" INTEGER NOT NULL,
                "seq" INTEGER NOT NULL,
                "operation_id" INTEGER NOT NULL,
                "is_report" INTEGER NOT NULL,
                "is_inspect" INTEGER NOT NULL,
                "std_minutes" DECIMAL(12,2) NOT NULL,
                "remark" TEXT NULL,
                "version" INTEGER NOT NULL DEFAULT 1,
                "progress" INTEGER NOT NULL DEFAULT 0,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );
            INSERT INTO "md_routing_step" ("id","org_id","header_id","sort","seq","operation_id","is_report","is_inspect","std_minutes","version","progress","tenant_id","created_by","created_at","updated_by","updated_at","is_deleted")
            VALUES (3001, 0, 2001, 1, 10, 6001, 1, 0, 12.5, 1, 0, 1, 0, '2026-11-30', 0, '2026-11-30', 0);
            """);

        // 连续两次调用保证幂等无报错
        MasterDataSchemaMigrator.InitializeTables(db);
        MasterDataSchemaMigrator.InitializeTables(db);

        db.DbMaintenance.IsAnyTable("md_bom_substitute", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_bom", "doc_status", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_bom", "effective_to", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_bom", "is_default", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_bom", "audited_by", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_bom", "audited_at", false).Should().BeTrue();

        db.DbMaintenance.IsAnyColumn("md_routing", "routing_version", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing", "doc_status", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing", "effective_from", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing", "effective_to", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing", "is_default", false).Should().BeTrue();

        db.DbMaintenance.IsAnyColumn("md_routing_step", "work_center_id", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing_step", "qc_checkpoint_type", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing_step", "predecessor_step_seq", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing_step", "successor_step_seq", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing_step", "setup_minutes", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("md_routing_step", "run_minutes", false).Should().BeTrue();

        db.Ado.GetInt("SELECT \"doc_status\" FROM \"md_bom\" WHERE \"id\" = 1001").Should().Be(0);
        db.Ado.GetString("SELECT \"routing_version\" FROM \"md_routing\" WHERE \"id\" = 2001").Should().Be("V1.0");
        db.Ado.GetString("SELECT \"qc_checkpoint_type\" FROM \"md_routing_step\" WHERE \"id\" = 3001").Should().Be("none");
        db.Ado.GetDecimal("SELECT \"setup_minutes\" FROM \"md_routing_step\" WHERE \"id\" = 3001").Should().Be(0m);
    }

    [Fact]
    public async Task MesFeatureGuard_ShouldReturn403ForAllMesBomAndRoutingEndpoints_WhenDisabled()
    {
        using var app = new MesUpgradeAppFactory();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(false);
        var token = await LoginAsync(client);

        var endpoints = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/mes/bom/1", null),
            (HttpMethod.Post, "/api/v1/mes/bom/1/audit", null),
            (HttpMethod.Post, "/api/v1/mes/bom/1/unaudit", null),
            (HttpMethod.Post, "/api/v1/mes/bom/1/disable", null),
            (HttpMethod.Post, "/api/v1/mes/bom/1/new-version", null),
            (HttpMethod.Get, "/api/v1/mes/bom/1/substitutes", null),
            (HttpMethod.Post, "/api/v1/mes/bom/1/substitutes", new { bomLineId = 1, substituteMaterialId = 2 }),
            (HttpMethod.Put, "/api/v1/mes/bom/1/substitutes/1", new { bomLineId = 1, substituteMaterialId = 2 }),
            (HttpMethod.Delete, "/api/v1/mes/bom/1/substitutes/1", null),
            (HttpMethod.Get, "/api/v1/mes/bom/1/explode?qty=1", null),
            (HttpMethod.Get, "/api/v1/mes/bom/1/explode/export?qty=1", null),
            (HttpMethod.Get, "/api/v1/mes/bom/where-used?materialId=1", null),
            (HttpMethod.Get, "/api/v1/mes/routing/1", null),
            (HttpMethod.Get, "/api/v1/mes/routing/effective?materialId=1", null),
            (HttpMethod.Post, "/api/v1/mes/routing/1/audit", null),
            (HttpMethod.Post, "/api/v1/mes/routing/1/unaudit", null),
            (HttpMethod.Post, "/api/v1/mes/routing/1/disable", null),
            (HttpMethod.Post, "/api/v1/mes/routing/1/new-version", null)
        };

        foreach (var (method, url, body) in endpoints)
        {
            var res = await client.SendAsync(Authorized(method, url, token, body));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {url} should return 403 when enable_mes=false");
        }
    }

    [Fact]
    public async Task BomUpgrade_ShouldEnforceAuditReadOnly_Substitutes_MultiLevelExplode_Export_And_WhereUsed()
    {
        using var app = new MesUpgradeAppFactory();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var (uomId, matAId, matBId, matCId, matSId, _, _, _) = await SeedBaseDataAsync(app);

        // 1. 有效期倒挂应被 422 拦截
        var badDateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matAId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-12-10",
            effective_to = "2026-12-01",
            status = 1,
            lines = new[] { new { child_material_id = matBId.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.1m, issue_mode = "pick" } }
        }));
        badDateRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 2. 空明细 BOM 无法审核（422）
        var emptyBomRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matAId.ToString(),
            bom_version = "V0.9",
            effective_date = "2026-12-01",
            status = 0,
            lines = Array.Empty<object>()
        }));
        emptyBomRes.StatusCode.Should().Be(HttpStatusCode.OK, await emptyBomRes.Content.ReadAsStringAsync());
        var emptyBomId = (await emptyBomRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var auditEmptyRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{emptyBomId}/audit", token));
        auditEmptyRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 创建两级 BOM：B -> C (qty=3, scrap=0.05)，A -> B (qty=2, scrap=0.1)
        var bomBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matBId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-12-01",
            is_default = true,
            status = 1,
            lines = new[]
            {
                new { child_material_id = matCId.ToString(), qty = 3m, uom_id = uomId.ToString(), scrap_rate = 0.05m, issue_mode = "backflush" }
            }
        }));
        bomBRes.StatusCode.Should().Be(HttpStatusCode.OK, await bomBRes.Content.ReadAsStringAsync());
        var bomBData = (await bomBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var bomBId = long.Parse(bomBData.GetProperty("id").GetString()!);
        var bomBLineId = long.Parse(bomBData.GetProperty("lines")[0].GetProperty("id").GetString()!);

        var bomARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", token, new
        {
            parent_material_id = matAId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-12-01",
            effective_to = "2027-12-31",
            is_default = true,
            status = 1,
            lines = new[]
            {
                new { child_material_id = matBId.ToString(), qty = 2m, uom_id = uomId.ToString(), scrap_rate = 0.1m, issue_mode = "pick" }
            }
        }));
        bomARes.StatusCode.Should().Be(HttpStatusCode.OK, await bomARes.Content.ReadAsStringAsync());
        var bomAId = long.Parse((await bomARes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        // 4. 替代料校验与 CRUD：禁止同主料、禁止形成环路
        var sameAsMainRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/substitutes", token, new
        {
            bomLineId = bomBLineId,
            substituteMaterialId = matCId,
            priority = 1,
            ratio = 1m
        }));
        sameAsMainRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var cycleSubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/substitutes", token, new
        {
            bomLineId = bomBLineId,
            substituteMaterialId = matAId, // B -> sub(A) -> B 环路
            priority = 1,
            ratio = 1m
        }));
        cycleSubRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await cycleSubRes.Content.ReadAsStringAsync());

        var addSubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/substitutes", token, new
        {
            bomLineId = bomBLineId,
            substituteMaterialId = matSId,
            priority = 1,
            ratio = 2m,
            effectiveFrom = "2026-12-01",
            effectiveTo = "2027-12-31",
            remark = "主选替代"
        }));
        addSubRes.StatusCode.Should().Be(HttpStatusCode.OK, await addSubRes.Content.ReadAsStringAsync());
        var subId = long.Parse((await addSubRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        var updSubRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/mes/bom/{bomBId}/substitutes/{subId}", token, new
        {
            bomLineId = bomBLineId,
            substituteMaterialId = matSId,
            priority = 2,
            ratio = 2m,
            effectiveFrom = "2026-12-01",
            effectiveTo = "2027-12-31",
            status = 1,
            remark = "调整优先级"
        }));
        updSubRes.StatusCode.Should().Be(HttpStatusCode.OK, await updSubRes.Content.ReadAsStringAsync());

        // 5. 审核 BOM B 与 BOM A，验证审核后只读拦截（422）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var auditARes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomAId}/audit", token));
        auditARes.StatusCode.Should().Be(HttpStatusCode.OK, await auditARes.Content.ReadAsStringAsync());
        var auditAData = (await auditARes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        auditAData.GetProperty("docStatus").GetInt32().Should().Be(2);
        auditAData.GetProperty("version").GetInt32().Should().Be(2);

        // 审核后通过低代码接口修改/删除以及替代料变更全部返回 422
        var editAuditedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_bom/{bomAId}", token, new
        {
            version = 2,
            parent_material_id = matAId.ToString(),
            bom_version = "V1.0",
            effective_date = "2026-12-01",
            status = 1,
            lines = new[] { new { child_material_id = matBId.ToString(), qty = 5m, uom_id = uomId.ToString(), scrap_rate = 0m, issue_mode = "pick" } }
        }));
        editAuditedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var delAuditedRes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_bom", token, new { ids = new[] { bomAId.ToString() } }));
        delAuditedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var subOnAuditedRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/mes/bom/{bomBId}/substitutes/{subId}", token));
        subOnAuditedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 6. 多级 BOM 展开验证累计净/毛需求与替代料
        // qty=10: B net=20, gross=22; C net=66, gross=69.3; Sub S qty=138.6
        var explodeRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/bom/{bomAId}/explode?qty=10&asOfDate=2026-12-15", token));
        explodeRes.StatusCode.Should().Be(HttpStatusCode.OK, await explodeRes.Content.ReadAsStringAsync());
        var explodeData = (await explodeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var items = explodeData.GetProperty("items").EnumerateArray().ToList();
        items.Should().HaveCount(2);

        items[0].GetProperty("level").GetInt32().Should().Be(1);
        items[0].GetProperty("childMaterialCode").GetString().Should().Be("SFG-B");
        items[0].GetProperty("netQty").GetDecimal().Should().Be(20m);
        items[0].GetProperty("grossQty").GetDecimal().Should().Be(22m);
        items[0].GetProperty("hasChildBom").GetBoolean().Should().BeTrue();

        items[1].GetProperty("level").GetInt32().Should().Be(2);
        items[1].GetProperty("childMaterialCode").GetString().Should().Be("RM-C");
        items[1].GetProperty("netQty").GetDecimal().Should().Be(66m);
        items[1].GetProperty("grossQty").GetDecimal().Should().Be(69.3m);
        var subs = items[1].GetProperty("substitutes").EnumerateArray().ToList();
        subs.Should().ContainSingle();
        subs[0].GetProperty("substituteMaterialCode").GetString().Should().Be("RM-S");
        subs[0].GetProperty("substituteQty").GetDecimal().Should().Be(138.6m);

        // 7. 导出多级展开 Excel (.xlsx) 非空且可解析
        var exportRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/bom/{bomAId}/explode/export?qty=10&asOfDate=2026-12-15", token));
        exportRes.StatusCode.Should().Be(HttpStatusCode.OK);
        exportRes.Content.Headers.ContentType!.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var xlsxBytes = await exportRes.Content.ReadAsByteArrayAsync();
        xlsxBytes.Length.Should().BeGreaterThan(0);
        using (var ms = new MemoryStream(xlsxBytes))
        {
            var rows = MiniExcel.Query(ms, useHeaderRow: true).Cast<IDictionary<string, object>>().ToList();
            rows.Should().HaveCount(2);
            rows[1]["子件编码"]?.ToString().Should().Be("RM-C");
        }

        // 8. BOM 反查（Where-Used）：查 RM-C（作为主料）与 RM-S（作为替代料）
        var whereCRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/bom/where-used?materialId={matCId}&includeSubstitutes=true", token));
        whereCRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var whereCItems = (await whereCRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        whereCItems.Should().Contain(x => x.GetProperty("parentMaterialCode").GetString() == "SFG-B" && x.GetProperty("level").GetInt32() == 1);
        whereCItems.Should().Contain(x => x.GetProperty("parentMaterialCode").GetString() == "FG-A" && x.GetProperty("level").GetInt32() == 2);

        var whereSWithSubRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/bom/where-used?materialId={matSId}&includeSubstitutes=true", token));
        var whereSItems = (await whereSWithSubRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        whereSItems.Should().Contain(x => x.GetProperty("usageType").GetString() == "substitute" && x.GetProperty("parentMaterialCode").GetString() == "SFG-B");
        whereSItems.Should().Contain(x => x.GetProperty("parentMaterialCode").GetString() == "FG-A" && x.GetProperty("level").GetInt32() == 2);

        var whereSNoSubRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/bom/where-used?materialId={matSId}&includeSubstitutes=false", token));
        (await whereSNoSubRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().Should().BeEmpty();

        // 9. 反审核、创建新版本（含明细与替代料复制）、停用失效
        var unauditARes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomAId}/unaudit", token));
        unauditARes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await unauditARes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("docStatus").GetInt32().Should().Be(0);

        var newBomBVerRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/new-version", token));
        newBomBVerRes.StatusCode.Should().Be(HttpStatusCode.OK, await newBomBVerRes.Content.ReadAsStringAsync());
        var newBomBData = (await newBomBVerRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        newBomBData.GetProperty("bomVersion").GetString().Should().Be("V2.0");
        newBomBData.GetProperty("docStatus").GetInt32().Should().Be(0);
        newBomBData.GetProperty("lines").GetArrayLength().Should().Be(1);
        newBomBData.GetProperty("lines")[0].GetProperty("substitutes").GetArrayLength().Should().Be(1);

        var disableBRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/disable", token));
        disableBRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await disableBRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("docStatus").GetInt32().Should().Be(3);

        // 停用失效后禁止审核/删除
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomBId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 10. 内部服务 GetEffectiveBomAsync 验证（供 S3-B 工单快照调用）
        var tenantId = await app.GetDefaultTenantIdAsync();
        using var scope = app.Factory.Services.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        var bomSvc = scope.ServiceProvider.GetRequiredService<IBomService>();
        var effBom = await bomSvc.GetEffectiveBomAsync(matAId, new DateTime(2026, 12, 15));
        effBom.Should().NotBeNull();
        effBom!.BomVersion.Should().Be("V1.0");
    }

    [Fact]
    public async Task RoutingUpgrade_ShouldEnforceTopology_VersionDates_AuditReadOnly_And_EffectiveQuery()
    {
        using var app = new MesUpgradeAppFactory();
        var client = app.CreateClient();
        await app.SetTenantMesEnabledAsync(true);
        var token = await LoginAsync(client);
        var (_, matAId, _, _, _, op1Id, op2Id, op3Id) = await SeedBaseDataAsync(app);

        // 1. 前后工序引用不存在工序号或环路应被 422 拦截
        var badStepRefRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = "RT-BAD-REF",
            name = "无效引用路线",
            material_id = matAId.ToString(),
            routing_version = "V1.0",
            steps = new[]
            {
                new { seq = 10, operation_id = op1Id.ToString(), predecessor_step_seq = 99 }
            }
        }));
        badStepRefRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var stepCycleRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = "RT-CYCLE",
            name = "环路路线",
            material_id = matAId.ToString(),
            routing_version = "V1.0",
            steps = new[]
            {
                new { seq = 10, operation_id = op1Id.ToString(), successor_step_seq = 20 },
                new { seq = 20, operation_id = op2Id.ToString(), successor_step_seq = 10 }
            }
        }));
        stepCycleRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await stepCycleRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()!
            .Should().Contain("循环引用");

        // 2. 创建合法工艺路线 V1.0（有效期 2026-12-01 ~ 2026-12-31，含工作中心/检验点/工时/前后工序）
        var v1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = "RT-A-V1",
            name = "成品A工艺路线",
            material_id = matAId.ToString(),
            routing_version = "V1.0",
            effective_from = "2026-12-01",
            effective_to = "2026-12-31",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new
                {
                    seq = 10, operation_id = op1Id.ToString(), work_center_id = "9001",
                    qc_checkpoint_type = "first", successor_step_seq = 20,
                    is_report = true, is_inspect = true, setup_minutes = 5m, run_minutes = 10m
                },
                new
                {
                    seq = 20, operation_id = op2Id.ToString(), work_center_id = "9002",
                    qc_checkpoint_type = "patrol", predecessor_step_seq = 10, successor_step_seq = 30,
                    is_report = true, is_inspect = false, setup_minutes = 2m, run_minutes = 18m
                },
                new
                {
                    seq = 30, operation_id = op3Id.ToString(), work_center_id = "9003",
                    qc_checkpoint_type = "final", predecessor_step_seq = 20,
                    is_report = true, is_inspect = true, setup_minutes = 1m, run_minutes = 4m
                }
            }
        }));
        v1Res.StatusCode.Should().Be(HttpStatusCode.OK, await v1Res.Content.ReadAsStringAsync());
        var v1Id = long.Parse((await v1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!);

        // 同物料同版本 V1.0 唯一性拦截（422）
        var dupMatVerRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = "RT-A-DUP",
            name = "重复版本",
            material_id = matAId.ToString(),
            routing_version = "V1.0",
            steps = new[] { new { seq = 10, operation_id = op1Id.ToString() } }
        }));
        dupMatVerRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 审核 V1.0 并校验只读
        var auditV1Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{v1Id}/audit", token));
        auditV1Res.StatusCode.Should().Be(HttpStatusCode.OK, await auditV1Res.Content.ReadAsStringAsync());
        var auditV1Data = (await auditV1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        auditV1Data.GetProperty("docStatus").GetInt32().Should().Be(2);
        auditV1Data.GetProperty("steps")[0].GetProperty("stdMinutes").GetDecimal().Should().Be(15m);
        auditV1Data.GetProperty("steps")[0].GetProperty("qcCheckpointType").GetString().Should().Be("first");

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/md_routing/{v1Id}", token, new
        {
            version = 2,
            code = "RT-A-V1",
            name = "企图篡改",
            material_id = matAId.ToString(),
            routing_version = "V1.0",
            steps = new[] { new { seq = 10, operation_id = op1Id.ToString() } }
        }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lc/md_routing", token, new { ids = new[] { v1Id.ToString() } })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 4. 基于 V1.0 创建新版本 V2.0（有效期 2027-01-01 ~ 2027-12-31），未审核前按 2027-01-15 查询应返回 null
        var v2Res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{v1Id}/new-version", token, new
        {
            effectiveFrom = "2027-01-01",
            effectiveTo = "2027-12-31",
            isDefault = false
        }));
        v2Res.StatusCode.Should().Be(HttpStatusCode.OK, await v2Res.Content.ReadAsStringAsync());
        var v2Data = (await v2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var v2Id = long.Parse(v2Data.GetProperty("id").GetString()!);
        v2Data.GetProperty("routingVersion").GetString().Should().Be("V2.0");
        v2Data.GetProperty("docStatus").GetInt32().Should().Be(0);
        v2Data.GetProperty("steps").GetArrayLength().Should().Be(3);

        // 审核 V2.0 后，2026-12-15 匹配 V1.0，2027-01-15 匹配 V2.0
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{v2Id}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var effDec = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/routing/effective?materialId={matAId}&asOfDate=2026-12-15", token));
        effDec.StatusCode.Should().Be(HttpStatusCode.OK);
        (await effDec.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("routingVersion").GetString().Should().Be("V1.0");

        var effJan = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/routing/effective?materialId={matAId}&asOfDate=2027-01-15", token));
        effJan.StatusCode.Should().Be(HttpStatusCode.OK);
        (await effJan.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("routingVersion").GetString().Should().Be("V2.0");

        // 5. 反审核与停用失效
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{v2Id}/unaudit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{v2Id}/disable", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 停用后 2027-01-15 不再匹配 V2.0
        var effAfterDisable = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/routing/effective?materialId={matAId}&asOfDate=2027-01-15", token));
        (await effAfterDisable.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null);

        // 6. 内部服务 IRoutingService.GetEffectiveRoutingAsync 验证（供 S3-B 工单快照调用）
        var tenantId = await app.GetDefaultTenantIdAsync();
        using var scope = app.Factory.Services.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        var routingSvc = scope.ServiceProvider.GetRequiredService<IRoutingService>();
        var effRouting = await routingSvc.GetEffectiveRoutingAsync(matAId, new DateTime(2026, 12, 15));
        effRouting.Should().NotBeNull();
        effRouting!.RoutingVersion.Should().Be("V1.0");
        effRouting.Steps.Should().HaveCount(3);
    }
}
