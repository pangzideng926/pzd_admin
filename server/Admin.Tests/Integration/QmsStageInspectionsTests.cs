using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Execution;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.Quality.StageInspections.Services;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// S6 B6-03（IPQC：报工触发首/巡/末检、不合格拦截下道工序并冻结在制、评审放行解冻）
/// 与 B6-04（FQC 完工检、OQC 出货检与销售发货审核门禁联动）全链路集成测试。
/// </summary>
public sealed class QmsStageInspectionsTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class StageInspectionsAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public StageInspectionsAppFactory()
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
                    services.AddMesWorkOrderServices();
                    services.AddMesExecutionServices();
                    services.AddQmsEngineServices();
                    services.AddQmsClosedLoopServices();
                    services.AddQmsStageInspectionServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            SalesSchemaMigrator.InitializeTables(db);
            MesWorkOrderSchemaMigrator.InitializeTables(db);
            MesExecutionSchemaMigrator.InitializeTables(db);
            QmsEngineSchemaMigrator.InitializeTables(db);
            QmsClosedLoopSchemaMigrator.InitializeTables(db);
            QmsStageInspectionSchemaMigrator.InitializeTables(db);

            await SalesSeeder.SeedAsync(db);
            await MesWorkOrderSeeder.SeedAsync(db);
            await MesExecutionSeeder.SeedAsync(db);
            await QmsEngineSeeder.SeedAsync(db);
            await QmsClosedLoopSeeder.SeedAsync(db);
            await QmsStageInspectionSeeder.SeedAsync(db);

            var synchronizer = scope.ServiceProvider.GetRequiredService<IParamDefinitionSynchronizer>();
            await synchronizer.SyncAsync();
        }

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

        public HttpClient CreateClient() => Factory.CreateClient();

        public Task DisposeAsync()
        {
            Dispose();
            return Task.CompletedTask;
        }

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
        long WorkCenterId,
        long Op1Id,
        long Op2Id,
        long CustomerAId,
        long CustomerBId,
        long MaterialId,
        long InspectItemMeasureId,
        long InspectItemAppearId);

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

    private static long ReadLong(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Number => element.GetInt64(),
            JsonValueKind.String => long.Parse(element.GetString()!, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind}")
        };

    private static async Task<MasterFixture> SeedMasterAsync(StageInspectionsAppFactory app, decimal initialStockQty = 500m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        long tenantId, orgId, adminId, uomId, whId, locId, wcId, op1Id, op2Id, custAId, custBId, matId, itemMId, itemAId;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var now = DateTime.UtcNow;
            tenantId = tenant.Id;
            orgId = admin.OrgId;
            adminId = admin.Id;

            var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"PCS-S6-{Guid.NewGuid():N}"[..14], Name = "件", Precision = 2, Status = 1, CreatedAt = now, UpdatedAt = now };
            var wh = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-S6-{Guid.NewGuid():N}"[..14], Name = "成品检验仓", Type = WarehouseTypes.Normal, Status = 1, CreatedAt = now, UpdatedAt = now };
            var loc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = wh.Id, Code = $"LOC-S6-{Guid.NewGuid():N}"[..14], Name = "A01", IsDefault = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var wc = new MesWorkCenter { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WC-S6-{Guid.NewGuid():N}"[..14], Name = "精密加工线", CenterType = WorkCenterTypes.Line, DailyCapacityHours = 16m, Status = 1, CreatedAt = now, UpdatedAt = now };
            var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP1-S6-{Guid.NewGuid():N}"[..14], Name = "粗加工", Status = 1, CreatedAt = now, UpdatedAt = now };
            var op2 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP2-S6-{Guid.NewGuid():N}"[..14], Name = "精加工", Status = 1, CreatedAt = now, UpdatedAt = now };
            var custA = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"CUSA-S6-{Guid.NewGuid():N}"[..14], Name = "重点客户A", IsCustomer = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var custB = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"CUSB-S6-{Guid.NewGuid():N}"[..14], Name = "豁免客户B", IsCustomer = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var mat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-S6-{Guid.NewGuid():N}"[..14],
                Name = "伺服减速器总成",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Required,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            var itemM = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"QMI-OD-{Guid.NewGuid():N}"[..14],
                Name = "轴径尺寸",
                Kind = InspectItemKinds.Measure,
                Unit = "mm",
                StdValue = 25.0m,
                Lower = 24.95m,
                Upper = 25.05m,
                IsKey = true,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            var itemA = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"QMI-APP-{Guid.NewGuid():N}"[..14],
                Name = "表面划伤检查",
                Kind = InspectItemKinds.Count,
                IsKey = false,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(loc).ExecuteCommandAsync();
            await db.Insertable(wc).ExecuteCommandAsync();
            await db.Insertable(new[] { op1, op2 }).ExecuteCommandAsync();
            await db.Insertable(new[] { custA, custB }).ExecuteCommandAsync();
            await db.Insertable(mat).ExecuteCommandAsync();
            await db.Insertable(new[] { itemM, itemA }).ExecuteCommandAsync();

            uomId = uom.Id;
            whId = wh.Id;
            locId = loc.Id;
            wcId = wc.Id;
            op1Id = op1.Id;
            op2Id = op2.Id;
            custAId = custA.Id;
            custBId = custB.Id;
            matId = mat.Id;
            itemMId = itemM.Id;
            itemAId = itemA.Id;
        }

        if (initialStockQty > 0m)
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (currentTenant.Change(tenantId))
            {
                var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"s6-seed-stock-{Guid.NewGuid():N}",
                    SourcePage = "s6_seed",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "SEED-S6",
                    Action = "inbound",
                    Commands =
                    [
                        PostingCommand.In(
                            new InventoryDimensionKey(matId, whId, locId, string.Empty),
                            initialStockQty,
                            InventoryChangeTypes.OtherInbound,
                            remark: "初始化阶段检验测试库存")
                    ]
                });
            }
        }

        return new MasterFixture(tenantId, orgId, adminId, uomId, whId, locId, wcId, op1Id, op2Id, custAId, custBId, matId, itemMId, itemAId);
    }

    private static async Task<InspectPlanDto> CreateAndAuditPlanAsync(
        HttpClient client,
        string token,
        string stage,
        long materialId,
        long inspectItemMeasureId,
        long inspectItemAppearId,
        string samplingMode = "aql",
        decimal defaultAql = 1.0m,
        decimal? fixedQty = null)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"PLAN-{stage}-{Guid.NewGuid():N}"[..18],
            PlanName = $"{stage}标准检验方案",
            Stage = stage,
            MaterialId = materialId,
            SamplingMode = samplingMode,
            InspectionLevel = "II",
            DefaultAql = defaultAql,
            FixedSampleQty = fixedQty,
            Items =
            [
                new SaveInspectPlanItemRequest
                {
                    Seq = 1,
                    InspectItemId = inspectItemMeasureId,
                    InspectType = "quantitative",
                    DefectLevel = "critical",
                    IsMandatory = true
                },
                new SaveInspectPlanItemRequest
                {
                    Seq = 2,
                    InspectItemId = inspectItemAppearId,
                    InspectType = "qualitative",
                    DefectLevel = "major",
                    IsMandatory = true
                }
            ]
        }));
        var createBody = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createBody);
        var plan = JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(createBody, JsonOptions)!.Data!;

        var auditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{plan.Id}/audit", token));
        var auditBody = await auditRes.Content.ReadAsStringAsync();
        auditRes.StatusCode.Should().Be(HttpStatusCode.OK, auditBody);
        return JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(auditBody, JsonOptions)!.Data!;
    }

    [Fact]
    public async Task QmsStageInspectionSchemaMigrator_And_Seeder_ShouldBeIdempotent()
    {
        var cs = $"Data Source=qms_stage_schema_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();

        using var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        Admin.Server.Persistence.DatabaseInitializer.Initialize(db);
        await Admin.Server.Persistence.DatabaseSeeder.SeedAsync(db);

        QmsStageInspectionSchemaMigrator.InitializeTables(db);
        QmsStageInspectionSchemaMigrator.InitializeTables(db);
        await QmsStageInspectionSeeder.SeedAsync(db);
        await QmsStageInspectionSeeder.SeedAsync(db);

        db.DbMaintenance.IsAnyTable("qm_stage_inspection", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("qm_stage_inspection_item", false).Should().BeTrue();

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) indexNames.Add(reader.GetString(0));
            }
        }

        indexNames.Should().Contain([
            "uq_qm_stage_inspect_no",
            "ix_qm_stage_inspect_stage_res",
            "ix_qm_stage_inspect_source",
            "ix_qm_stage_inspect_wo",
            "ix_qm_stage_inspect_report",
            "ix_qm_stage_inspect_item_hdr"
        ]);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var menus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Path == "/qms/stage-inspections")
                .ToListAsync();
            menus.Should().HaveCount(1);

            var permCodes = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode.StartsWith("qm:stage_inspect:"))
                .Select(m => m.PermissionCode!)
                .ToListAsync();

            permCodes.Should().Contain([
                QmsStageInspectPermissions.Select,
                QmsStageInspectPermissions.Create,
                QmsStageInspectPermissions.Judge,
                QmsStageInspectPermissions.Release,
                QmsStageInspectPermissions.Delete
            ]);
            permCodes.Should().OnlyHaveUniqueItems();
        }
    }

    [Fact]
    public async Task Ipqc_ReportHook_FreezeNextOperation_And_ReleaseWipFreeze_ShouldWorkEndToEnd()
    {
        using var app = new StageInspectionsAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedMasterAsync(app);

        // 1. 创建并审核 IPQC 检验方案（AQL 1.0, 水平 II）
        var ipqcPlan = await CreateAndAuditPlanAsync(client, token, "IPQC", fx.MaterialId, fx.InspectItemMeasureId, fx.InspectItemAppearId);

        // 2. 创建工艺路线（Op10 首检 first -> Op20 末检 final）并创建下达工单
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-IPQC-{Guid.NewGuid():N}"[..14],
            name = "IPQC测试工艺路线",
            material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = fx.Op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "first", successor_step_seq = 20, is_report = true, is_inspect = true, setup_minutes = 10m, run_minutes = 5m },
                new { seq = 20, operation_id = fx.Op2Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "final", predecessor_step_seq = 10, is_report = true, is_inspect = true, setup_minutes = 10m, run_minutes = 5m }
            }
        }));
        var routingRaw = await routingRes.Content.ReadAsStringAsync();
        routingRes.StatusCode.Should().Be(HttpStatusCode.OK, routingRaw);
        var routingId = ReadLong(JsonSerializer.Deserialize<JsonElement>(routingRaw, JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.MaterialId,
            planQty = 100m,
            routingId,
            workCenterId = fx.WorkCenterId,
            priority = 20,
            releaseImmediately = true
        }));
        var woRaw = await woRes.Content.ReadAsStringAsync();
        woRes.StatusCode.Should().Be(HttpStatusCode.OK, woRaw);
        var woData = JsonSerializer.Deserialize<JsonElement>(woRaw, JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var opsArr = woData.GetProperty("operations");
        var op10Id = ReadLong(opsArr[0].GetProperty("id"));
        var op20Id = ReadLong(opsArr[1].GetProperty("id"));

        // 3. 开工与完工报工 Op10 -> 自动幂等生成 IPQC 首检单，带出抽样数与 Ac/Re
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op10Id,
            startQty = 100m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var comp10Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op10Id,
            goodQty = 100m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 30m
        }));
        var comp10Raw = await comp10Res.Content.ReadAsStringAsync();
        comp10Res.StatusCode.Should().Be(HttpStatusCode.OK, comp10Raw);
        var report10Data = JsonSerializer.Deserialize<JsonElement>(comp10Raw, JsonOptions).GetProperty("data");
        var report10Id = ReadLong(report10Data.GetProperty("id"));
        var report10No = report10Data.GetProperty("reportNo").GetString()!;

        // 验证自动生成的 IPQC 检验单（Lot=100, Level II -> 字码 F, n=20, AQL 1.0 -> 箭头跳转至字码 E n=13, Ac=0, Re=1）
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections?stage=IPQC&workOrderId={woId}", token));
        var listRaw = await listRes.Content.ReadAsStringAsync();
        listRes.StatusCode.Should().Be(HttpStatusCode.OK, listRaw);
        var paged = JsonSerializer.Deserialize<ApiResult<PagedResult<StageInspectionDto>>>(listRaw, JsonOptions)!.Data!;
        paged.Items.Should().ContainSingle();
        var ipqcSummary = paged.Items[0];
        ipqcSummary.Stage.Should().Be("IPQC");
        ipqcSummary.SubType.Should().Be("first");
        ipqcSummary.WorkOrderId.Should().Be(woId);
        ipqcSummary.WoOperationId.Should().Be(op10Id);
        ipqcSummary.ReportId.Should().Be(report10Id);
        ipqcSummary.PlanId.Should().Be(ipqcPlan.Id);
        ipqcSummary.SampleQty.Should().Be(13m);
        ipqcSummary.Ac.Should().Be(0);
        ipqcSummary.Re.Should().Be(1);
        ipqcSummary.Result.Should().Be("pending");

        // 幂等验证：重复触发钩子不重复建单
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var hook = scope.ServiceProvider.GetServices<IMesReportHook>().OfType<MesReportIpqcHook>().Single();
            await hook.OnReportCompletedAsync(new MesReportHookContext
            {
                TenantId = fx.TenantId,
                ReportId = report10Id,
                ReportNo = report10No,
                WorkOrderId = woId,
                WoOperationId = op10Id,
                StepSeq = 10,
                GoodQty = 100m
            });
        }
        var listAfterHook = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections?stage=IPQC&workOrderId={woId}", token));
        var pagedAfterHook = JsonSerializer.Deserialize<ApiResult<PagedResult<StageInspectionDto>>>(await listAfterHook.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        pagedAfterHook.Items.Should().HaveCount(1);

        // 读取详情确认带出检验项目
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections/{ipqcSummary.Id}", token));
        var detail = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await detailRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        detail.Items.Should().HaveCount(2);

        // 4. 判定 IPQC 不合格 -> 自动冻结在制、创建 NC 与任务中心待办、推进 AQL 状态机
        var judgeFailRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{detail.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "fail",
            QualifiedQty = 11m,
            UnqualifiedQty = 2m,
            DefectCode = "DIM-NG",
            DefectName = "轴径超差",
            Severity = "major",
            Remark = "首件外径超上限",
            Items =
            [
                new JudgeStageInspectionItemRequest
                {
                    ItemId = detail.Items[0].Id,
                    MeasuredValue = "25.09",
                    DefectQty = 2m
                },
                new JudgeStageInspectionItemRequest
                {
                    ItemId = detail.Items[1].Id,
                    MeasuredValue = "OK",
                    DefectQty = 0m
                }
            ]
        }));
        var judgeFailRaw = await judgeFailRes.Content.ReadAsStringAsync();
        judgeFailRes.StatusCode.Should().Be(HttpStatusCode.OK, judgeFailRaw);
        var judgedFail = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(judgeFailRaw, JsonOptions)!.Data!;
        judgedFail.Result.Should().Be("fail");
        judgedFail.IsWipFrozen.Should().BeTrue();
        judgedFail.WipFreezeReleased.Should().BeFalse();
        judgedFail.NcId.Should().NotBeNull();
        judgedFail.TaskId.Should().NotBeNull();
        judgedFail.Items[0].ItemResult.Should().Be("fail");
        judgedFail.Items[1].ItemResult.Should().Be("pass");

        // 确认 NC 与 SysTask 已生成
        var ncRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{judgedFail.NcId!.Value}", token));
        ncRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ncDto = JsonSerializer.Deserialize<ApiResult<NcDto>>(await ncRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        ncDto.SourceStage.Should().Be("IPQC");
        ncDto.SourceDocId.Should().Be(detail.Id);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var task = await db.Queryable<SysTask>().Where(t => t.Id == judgedFail.TaskId!.Value).FirstAsync();
                task.Should().NotBeNull();
                task.Status.Should().Be(TaskStatuses.Open);
            }
        }

        // 5. 在制冻结期间：下道工序 Op20 开工与完工报工必须被 422 拦截
        var blockedStart20 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            startQty = 50m
        }));
        blockedStart20.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var blockedComplete20 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            goodQty = 50m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 20m
        }));
        blockedComplete20.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 6. 评审放行解冻 -> 同步处置 NC 与关闭任务中心待办 -> 下道工序 Op20 恢复放行！
        var releaseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{detail.Id}/release-wip-freeze", token, new ReleaseWipFreezeRequest
        {
            Disposition = "rework",
            Reason = "工装校调并返修首件验证合格，准予解冻流入下道工序"
        }));
        var releaseRaw = await releaseRes.Content.ReadAsStringAsync();
        releaseRes.StatusCode.Should().Be(HttpStatusCode.OK, releaseRaw);
        var released = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(releaseRaw, JsonOptions)!.Data!;
        released.WipFreezeReleased.Should().BeTrue();

        var ncAfterRelease = JsonSerializer.Deserialize<ApiResult<NcDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{judgedFail.NcId!.Value}", token))).Content.ReadAsStringAsync(),
            JsonOptions)!.Data!;
        ncAfterRelease.Status.Should().Be(QmsNcStatuses.Disposed);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var task = await db.Queryable<SysTask>().Where(t => t.Id == judgedFail.TaskId!.Value).FirstAsync();
                task.Status.Should().Be(TaskStatuses.Closed);
            }
        }

        // Op20 恢复放行，且完工后自动生成 SubType="final" 的末检单
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            startQty = 80m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var comp20Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            goodQty = 80m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 40m
        }));
        comp20Res.StatusCode.Should().Be(HttpStatusCode.OK, await comp20Res.Content.ReadAsStringAsync());

        var finalListRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections?stage=IPQC&subType=final&workOrderId={woId}", token));
        var finalPaged = JsonSerializer.Deserialize<ApiResult<PagedResult<StageInspectionDto>>>(await finalListRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        finalPaged.Items.Should().ContainSingle(x => x.WoOperationId == op20Id && x.SubType == "final");
    }

    [Fact]
    public async Task Fqc_And_Oqc_WithSalesDeliveryGate_ShouldEnforcePassBlockAndParamBypass()
    {
        using var app = new StageInspectionsAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedMasterAsync(app, initialStockQty: 500m);

        // 1. 为物料创建并审核 FQC 与 OQC 检验方案
        await CreateAndAuditPlanAsync(client, token, "FQC", fx.MaterialId, fx.InspectItemMeasureId, fx.InspectItemAppearId, samplingMode: "aql", defaultAql: 1.0m);
        await CreateAndAuditPlanAsync(client, token, "OQC", fx.MaterialId, fx.InspectItemMeasureId, fx.InspectItemAppearId, samplingMode: "fixed", fixedQty: 5m);

        // 创建一个工单用于测试 FQC 门禁联动
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-FQC-{Guid.NewGuid():N}"[..14],
            name = "FQC测试工艺",
            material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = fx.Op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "none", is_report = true, is_inspect = false, setup_minutes = 5m, run_minutes = 2m }
            }
        }));
        var routingId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await routingRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.MaterialId,
            planQty = 50m,
            routingId,
            workCenterId = fx.WorkCenterId,
            releaseImmediately = true
        }));
        var woData = JsonSerializer.Deserialize<JsonElement>(await woRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;

        // 2. FQC 检验前质量门禁检查 -> Blocked
        var fqcGateBefore = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/gates/check", token, new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo
        }));
        var fqcBeforeResult = JsonSerializer.Deserialize<ApiResult<QualityGateResult>>(await fqcGateBefore.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        fqcBeforeResult.Allowed.Should().BeFalse();
        fqcBeforeResult.Decision.Should().Be("Blocked");

        // 创建 FQC 检验单并判定通过
        var fqcCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = woId,
            LotNo = "LOT-FQC-01",
            LotQty = 50m
        }));
        var fqcCreateRaw = await fqcCreateRes.Content.ReadAsStringAsync();
        fqcCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, fqcCreateRaw);
        var fqc = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(fqcCreateRaw, JsonOptions)!.Data!;
        fqc.Stage.Should().Be("FQC");
        fqc.SubType.Should().Be("fqc");
        fqc.SourcePage.Should().Be("mes_work_order");
        fqc.SourceId.Should().Be(woId);
        fqc.Items.Should().HaveCount(2);

        var fqcPassRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = fqc.SampleQty,
            UnqualifiedQty = 0m
        }));
        fqcPassRes.StatusCode.Should().Be(HttpStatusCode.OK, await fqcPassRes.Content.ReadAsStringAsync());

        // FQC 通过后质量门禁放行 -> Pass，并验证 AQL 状态机记录 1 次接收
        var fqcGateAfter = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/gates/check", token, new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo
        }));
        var fqcAfterResult = JsonSerializer.Deserialize<ApiResult<QualityGateResult>>(await fqcGateAfter.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        fqcAfterResult.Allowed.Should().BeTrue();
        fqcAfterResult.Decision.Should().Be("Pass");
        fqcAfterResult.InspectionId.Should().Be(fqc.Id);

        var switchStateRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/sampling/switch-state?stage=FQC&materialId={fx.MaterialId}", token));
        var switchState = JsonSerializer.Deserialize<ApiResult<AqlSwitchStateDto>>(await switchStateRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        switchState.ConsecutiveAccepted.Should().Be(1);

        // 3. OQC 与销售发货单（sal_delivery）审核门禁联动
        async Task<(long OrderId, long OrderLineId)> CreateAndAuditSalesOrderAsync(long partnerId, decimal qty)
        {
            var soRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order", token, new
            {
                partner_id = partnerId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                order_date = DateTime.UtcNow.ToString("O"),
                lines = new[]
                {
                    new
                    {
                        material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        unit_price = 100m,
                        amount = qty * 100m
                    }
                }
            }));
            var soRaw = await soRes.Content.ReadAsStringAsync();
            soRes.StatusCode.Should().Be(HttpStatusCode.OK, soRaw);
            var soData = JsonSerializer.Deserialize<JsonElement>(soRaw, JsonOptions).GetProperty("data");
            var soId = ReadLong(soData.GetProperty("id"));
            var soLineId = ReadLong(soData.GetProperty("lines")[0].GetProperty("id"));

            (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order/status", token, new { ids = new[] { soId }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_order/status", token, new { ids = new[] { soId }, to = 2 }))).StatusCode.Should().Be(HttpStatusCode.OK);
            return (soId, soLineId);
        }

        async Task<long> CreateConfirmedDeliveryAsync(long partnerId, long orderLineId, decimal qty)
        {
            var delRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery", token, new
            {
                partner_id = partnerId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                delivery_date = DateTime.UtcNow.ToString("O"),
                lines = new[]
                {
                    new
                    {
                        material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        source_page = "sal_order",
                        source_line_id = orderLineId.ToString(CultureInfo.InvariantCulture)
                    }
                }
            }));
            var delRaw = await delRes.Content.ReadAsStringAsync();
            delRes.StatusCode.Should().Be(HttpStatusCode.OK, delRaw);
            var delId = ReadLong(JsonSerializer.Deserialize<JsonElement>(delRaw, JsonOptions).GetProperty("data").GetProperty("id"));
            (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery/status", token, new { ids = new[] { delId }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
            return delId;
        }

        var (_, orderLineAId) = await CreateAndAuditSalesOrderAsync(fx.CustomerAId, 40m);
        var delAId = await CreateConfirmedDeliveryAsync(fx.CustomerAId, orderLineAId, 40m);

        // 未检 OQC 时审核 sal_delivery -> 422 拦截
        var blockedAuditA = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery/status", token, new { ids = new[] { delAId }, to = 2 }));
        blockedAuditA.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 创建 OQC 检验单并先判定不合格 -> 自动创建 NC，且审核仍为 422
        var oqc1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "OQC",
            SourcePage = "sal_delivery",
            SourceId = delAId
        }));
        var oqc1Raw = await oqc1Res.Content.ReadAsStringAsync();
        oqc1Res.StatusCode.Should().Be(HttpStatusCode.OK, oqc1Raw);
        var oqc1 = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(oqc1Raw, JsonOptions)!.Data!;
        oqc1.PartnerId.Should().Be(fx.CustomerAId);
        oqc1.MaterialId.Should().Be(fx.MaterialId);
        oqc1.LotQty.Should().Be(40m);
        oqc1.SampleQty.Should().Be(5m);

        var oqc1FailRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{oqc1.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "fail",
            QualifiedQty = 4m,
            UnqualifiedQty = 1m,
            DefectName = "包装破损"
        }));
        var oqc1Fail = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await oqc1FailRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        oqc1Fail.NcId.Should().NotBeNull();
        oqc1Fail.IsWipFrozen.Should().BeFalse();

        var blockedAfterFail = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery/status", token, new { ids = new[] { delAId }, to = 2 }));
        blockedAfterFail.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 重新复检 OQC 并判定合格 -> sal_delivery 审核放行 (200 OK)
        var oqc2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "OQC",
            SourcePage = "sal_delivery",
            SourceId = delAId
        }));
        var oqc2 = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await oqc2Res.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{oqc2.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = 5m,
            UnqualifiedQty = 0m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var passedAuditA = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery/status", token, new { ids = new[] { delAId }, to = 2 }));
        passedAuditA.StatusCode.Should().Be(HttpStatusCode.OK, await passedAuditA.Content.ReadAsStringAsync());

        // 4. 当 qm.gate.oqc_enabled = false（例如客户维度关闭 OQC 门禁）时，未检 OQC 发货单直接放行
        var setParamRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateOqcEnabled}/values", token, new ParamValueSaveRequest
        {
            ScopeType = ParamScopeTypes.Partner,
            ScopeId = fx.CustomerBId,
            Value = "false"
        }));
        setParamRes.StatusCode.Should().Be(HttpStatusCode.OK, await setParamRes.Content.ReadAsStringAsync());

        var (_, orderLineBId) = await CreateAndAuditSalesOrderAsync(fx.CustomerBId, 30m);
        var delBId = await CreateConfirmedDeliveryAsync(fx.CustomerBId, orderLineBId, 30m);
        var bypassedAuditB = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sal_delivery/status", token, new { ids = new[] { delBId }, to = 2 }));
        bypassedAuditB.StatusCode.Should().Be(HttpStatusCode.OK, await bypassedAuditB.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ipqc_PendingFirstInspection_ShouldBlockNextOperationUntilJudged_AndRespectGateSwitch()
    {
        using var app = new StageInspectionsAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedMasterAsync(app);

        await CreateAndAuditPlanAsync(client, token, "IPQC", fx.MaterialId, fx.InspectItemMeasureId, fx.InspectItemAppearId);

        // 开启 IPQC 门禁参数
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateIpqcEnabled}/values", token, new ParamValueSaveRequest
        {
            ScopeType = ParamScopeTypes.Global,
            ScopeId = 0,
            Value = "true"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 创建两道工序工艺路线（Op10 首检 -> Op20 末检）及工单
        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-PEND-{Guid.NewGuid():N}"[..14],
            name = "IPQC待判定拦截工艺",
            material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = fx.Op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "first", successor_step_seq = 20, is_report = true, is_inspect = true, setup_minutes = 5m, run_minutes = 2m },
                new { seq = 20, operation_id = fx.Op2Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "final", predecessor_step_seq = 10, is_report = true, is_inspect = true, setup_minutes = 5m, run_minutes = 2m }
            }
        }));
        var routingId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await routingRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", token)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.MaterialId,
            planQty = 10m,
            routingId,
            workCenterId = fx.WorkCenterId,
            priority = 20,
            releaseImmediately = true
        }));
        var woData = JsonSerializer.Deserialize<JsonElement>(await woRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var opsArr = woData.GetProperty("operations");
        var op10Id = ReadLong(opsArr[0].GetProperty("id"));
        var op20Id = ReadLong(opsArr[1].GetProperty("id"));

        // Op10 开工与完工报工 -> 自动生成 Result="pending" 的 IPQC 首检单
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op10Id,
            startQty = 10m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op10Id,
            goodQty = 10m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 20m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections?stage=IPQC&workOrderId={woId}", token));
        var ipqcPaged = JsonSerializer.Deserialize<ApiResult<PagedResult<StageInspectionDto>>>(await listRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        ipqcPaged.Items.Should().ContainSingle();
        var pendingIpqc = ipqcPaged.Items[0];
        pendingIpqc.Result.Should().Be("pending");

        // 首检尚未判定时，直接对 Op20 开工与完工报工均应返回 422
        var blockedStartRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            startQty = 10m
        }));
        var blockedStartBody = await blockedStartRes.Content.ReadAsStringAsync();
        blockedStartRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedStartBody);
        blockedStartBody.Should().Contain(pendingIpqc.InspectNo);

        var blockedCompleteRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            goodQty = 10m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 20m
        }));
        var blockedCompleteBody = await blockedCompleteRes.Content.ReadAsStringAsync();
        blockedCompleteRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedCompleteBody);
        blockedCompleteBody.Should().Contain(pendingIpqc.InspectNo);

        // 判定首检合格 -> Op20 开工与完工报工恢复 200 OK
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{pendingIpqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = pendingIpqc.SampleQty,
            UnqualifiedQty = 0m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            startQty = 10m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = op20Id,
            goodQty = 10m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 20m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 当关闭 qm.gate.ipqc_enabled 后，即使存在未判定 IPQC 检验单也不再阻断下道工序
        var wo2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.MaterialId,
            planQty = 10m,
            routingId,
            workCenterId = fx.WorkCenterId,
            priority = 20,
            releaseImmediately = true
        }));
        var wo2Data = JsonSerializer.Deserialize<JsonElement>(await wo2Res.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var wo2Id = ReadLong(wo2Data.GetProperty("id"));
        var wo2Op10Id = ReadLong(wo2Data.GetProperty("operations")[0].GetProperty("id"));
        var wo2Op20Id = ReadLong(wo2Data.GetProperty("operations")[1].GetProperty("id"));

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new { workOrderId = wo2Id, woOperationId = wo2Op10Id, startQty = 10m }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new { workOrderId = wo2Id, woOperationId = wo2Op10Id, goodQty = 10m, ngQty = 0m, scrapQty = 0m, workMinutes = 15m }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/params/{QmsEngineParamKeys.GateIpqcEnabled}/values", token, new ParamValueSaveRequest
        {
            ScopeType = ParamScopeTypes.Global,
            ScopeId = 0,
            Value = "false"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", token, new { workOrderId = wo2Id, woOperationId = wo2Op20Id, startQty = 10m }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new { workOrderId = wo2Id, woOperationId = wo2Op20Id, goodQty = 10m, ngQty = 0m, scrapQty = 0m, workMinutes = 15m }))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task QualityGate_FqcStageInspection_ShouldEnforceLotNoAndSourceMatch()
    {
        using var app = new StageInspectionsAppFactory();
        await app.InitializeAsync();
        await app.SetTenantMesEnabledAsync(true);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedMasterAsync(app, initialStockQty: 100m);

        await CreateAndAuditPlanAsync(client, token, "FQC", fx.MaterialId, fx.InspectItemMeasureId, fx.InspectItemAppearId, samplingMode: "fixed", fixedQty: 2m);

        var routingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", token, new
        {
            code = $"RT-LOT-{Guid.NewGuid():N}"[..14],
            name = "FQC批号门禁工艺",
            material_id = fx.MaterialId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = fx.Op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = fx.WorkCenterId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "none", is_report = true, is_inspect = false }
            }
        }));
        var routingId = ReadLong(JsonSerializer.Deserialize<JsonElement>(await routingRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data").GetProperty("id"));
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        var woRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fx.MaterialId,
            planQty = 20m,
            routingId,
            workCenterId = fx.WorkCenterId,
            releaseImmediately = true
        }));
        var woData = JsonSerializer.Deserialize<JsonElement>(await woRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;

        var fqcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = woId,
            LotNo = "QA-FG-LOT-003",
            LotQty = 20m
        }));
        var fqc = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await fqcRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = fqc.SampleQty,
            UnqualifiedQty = 0m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<QualityGateResult> CheckGateAsync(QualityGateCheckRequest req)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/gates/check", token, req));
            var raw = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
            return JsonSerializer.Deserialize<ApiResult<QualityGateResult>>(raw, JsonOptions)!.Data!;
        }

        // 1. 显式传入 InspectionId 且批号不一致 -> Blocked
        var mismatchExplicit = await CheckGateAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo,
            LotNo = "003B",
            InspectionId = fqc.Id
        });
        mismatchExplicit.Allowed.Should().BeFalse();
        mismatchExplicit.Decision.Should().Be("Blocked");
        mismatchExplicit.Message.Should().Contain("QA-FG-LOT-003").And.Contain("003B");

        // 2. 自动查找且传入不匹配的 LotNo -> Blocked
        var mismatchAuto = await CheckGateAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo,
            LotNo = "003B"
        });
        mismatchAuto.Allowed.Should().BeFalse();
        mismatchAuto.Decision.Should().Be("Blocked");

        // 3. 批号一致（忽略大小写和前后空格）-> Pass
        var matched = await CheckGateAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo,
            LotNo = " qa-fg-lot-003 ",
            InspectionId = fqc.Id
        });
        matched.Allowed.Should().BeTrue();
        matched.Decision.Should().Be("Pass");
        matched.InspectionId.Should().Be(fqc.Id);

        // 4. 整单通用 FQC（LotNo 为空）可放行指定批号 003B
        var genericFqcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = "FQC",
            WorkOrderId = woId,
            LotNo = null,
            LotQty = 20m
        }));
        var genericFqc = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await genericFqcRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{genericFqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = "pass",
            QualifiedQty = genericFqc.SampleQty,
            UnqualifiedQty = 0m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var allowedByGeneric = await CheckGateAsync(new QualityGateCheckRequest
        {
            Stage = "FQC",
            MaterialId = fx.MaterialId,
            SourcePage = "mes_work_order",
            SourceId = woId,
            SourceNo = woNo,
            LotNo = "003B"
        });
        allowedByGeneric.Allowed.Should().BeTrue();
        allowedByGeneric.Decision.Should().Be("Pass");
        allowedByGeneric.InspectionId.Should().Be(genericFqc.Id);
    }
}
