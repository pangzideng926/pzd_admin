using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tasks.Entities;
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
/// S8 质量闭环全链路集成测试：
/// B8-01（NC 质量异常单与冻结/评审联动/升级 CAPA）、
/// B8-02（CAPA/8D 状态机/422 校验/SysTask 超期扫描升级）、
/// B8-03（供应商质量绩效/扣分评级/预警/准入暂停）、
/// B8-04（质量报表合格率/帕累托/趋势对账）及菜单权限种子。
/// </summary>
public sealed class QmsClosedLoopTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class QmsClosedLoopAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public QmsClosedLoopAppFactory()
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
                    services.AddQualityServices();
                    services.AddQmsEngineServices();
                    services.AddQmsClosedLoopServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            PurchaseSchemaMigrator.InitializeTables(db);
            QualitySchemaMigrator.InitializeTables(db);
            QmsEngineSchemaMigrator.InitializeTables(db);
            QmsClosedLoopSchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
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

    private sealed record MasterFixture(
        long TenantId,
        long OrgId,
        long AdminId,
        long UomId,
        long WhId,
        long LocId,
        long MaterialId,
        long SupplierAId,
        long SupplierBId);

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

    private static async Task<MasterFixture> SeedFixtureAsync(QmsClosedLoopAppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

        long tenantId, orgId, adminId, uomId, whId, locId, matId, supAId, supBId;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            tenantId = tenant.Id;
            orgId = admin.OrgId;
            adminId = admin.Id;
            var now = DateTime.UtcNow;

            var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = "PCS-QMS8", Name = "件", Precision = 2, Status = 1, CreatedAt = now, UpdatedAt = now };
            var wh = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = "WH-QMS8", Name = "QMS闭环仓", Type = WarehouseTypes.Normal, Status = 1, CreatedAt = now, UpdatedAt = now };
            var loc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = wh.Id, Code = "LOC-QMS8-01", Name = "检验区01", Status = 1, CreatedAt = now, UpdatedAt = now };
            var supA = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = "SUP-Q8-A", Name = "优质供应商A", IsSupplier = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var supB = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = "SUP-Q8-B", Name = "风险供应商B", IsSupplier = true, Status = 1, CreatedAt = now, UpdatedAt = now };
            var mat = new MdMaterial { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = "MAT-Q8-01", Name = "伺服电机壳体", ControlType = MaterialControlTypes.Lot, InspectMode = MaterialInspectModes.Required, StockUomId = uom.Id, Status = 1, CreatedAt = now, UpdatedAt = now };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(loc).ExecuteCommandAsync();
            await db.Insertable(new List<MdPartner> { supA, supB }).ExecuteCommandAsync();
            await db.Insertable(mat).ExecuteCommandAsync();

            uomId = uom.Id;
            whId = wh.Id;
            locId = loc.Id;
            matId = mat.Id;
            supAId = supA.Id;
            supBId = supB.Id;
        }

        // 入库 100 件用于验证 NC 联动创建库存质量冻结（InvLock）
        var tenantCtx = scope.ServiceProvider.GetRequiredService<Admin.Framework.Tenancy.ICurrentTenant>();
        using (tenantCtx.Change(tenantId))
        {
            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"qms8-init-stock-{matId}",
                SourcePage = "pur_receipt",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "PR-QMS8-INIT",
                Action = "init_stock",
                Commands =
                [
                    PostingCommand.In(
                        new InventoryDimensionKey(matId, whId, locId, "LOT-Q8-01"),
                        100m,
                        InventoryChangeTypes.PurchaseInbound)
                ]
            });
        }

        return new MasterFixture(tenantId, orgId, adminId, uomId, whId, locId, matId, supAId, supBId);
    }

    [Fact]
    public async Task Seeder_Should_Create_Menus_And_Permissions_Idempotently()
    {
        using var app = new QmsClosedLoopAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        // 二次播种验证幂等
        await QmsClosedLoopSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var menus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && (m.Path == "/qms/nc-capa" || m.Path == "/qms/supplier-quality" || m.Path == "/qms/reports"))
                .ToListAsync();

            menus.Should().HaveCount(3);
            menus.Select(m => m.PermissionCode).Should().BeEquivalentTo(
            [
                QmsClosedLoopPermissions.NcSelect,
                QmsClosedLoopPermissions.SupplierQualitySelect,
                QmsClosedLoopPermissions.ReportSelect
            ]);
        }
    }

    [Fact]
    public async Task B8_01_Nc_Lifecycle_FreezeLock_FromSource_And_EscalateToCapa()
    {
        using var app = new QmsClosedLoopAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 手工创建客诉 NC 并联动创建库存质量冻结 InvLock
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc", token, new
        {
            sourceStage = "CustomerComplaint",
            severity = "critical",
            materialId = fx.MaterialId,
            partnerId = fx.SupplierBId,
            lotNo = "LOT-Q8-01",
            warehouseId = fx.WhId,
            locationId = fx.LocId,
            defectQty = 15m,
            defectCode = "DEF-SCRATCH",
            defectName = "壳体表面划伤",
            description = "客户反馈壳体大面积划伤",
            createInventoryFreeze = true
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);

        var createdNc = JsonSerializer.Deserialize<ApiResult<NcDto>>(createRaw, JsonOptions)!.Data!;
        createdNc.NcNo.Should().StartWith("NC-");
        createdNc.Status.Should().Be(QmsNcStatuses.Open);
        createdNc.FreezeLockId.Should().NotBeNull();
        createdNc.FreezeLockStatus.Should().Be(InventoryLockStatuses.Active);

        // 验证数据库 InvBalance 锁定数量=15，可用=85，InvLock 存在且为 qc_unqualified
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.MaterialId == fx.MaterialId && b.WarehouseId == fx.WhId && b.LocationId == fx.LocId && b.LotNo == "LOT-Q8-01")
                    .FirstAsync();
                bal.Locked.Should().Be(15m);
                bal.Available.Should().Be(85m);

                var lk = await db.Queryable<InvLock>().Where(l => l.Id == createdNc.FreezeLockId!.Value).FirstAsync();
                lk.Reason.Should().Be(InventoryLockReasons.QcUnqualified);
                lk.Qty.Should().Be(15m);
            }
        }

        // 2. 未处置直接关闭应返回 422
        var prematureClose = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{createdNc.Id}/close", token, new { }));
        prematureClose.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 一键升级 CAPA/8D 并联动关联 CapaId
        var escRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{createdNc.Id}/escalate-capa", token, new
        {
            containmentAction = "隔离库存 15 件"
        }));
        var escRaw = await escRes.Content.ReadAsStringAsync();
        escRes.StatusCode.Should().Be(HttpStatusCode.OK, escRaw);
        var capa = JsonSerializer.Deserialize<ApiResult<CapaDto>>(escRaw, JsonOptions)!.Data!;
        capa.NcId.Should().Be(createdNc.Id);
        capa.CapaNo.Should().StartWith("CAPA-");

        var fetchedNcRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{createdNc.Id}", token));
        var fetchedNc = JsonSerializer.Deserialize<ApiResult<NcDto>>(await fetchedNcRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        fetchedNc.CapaId.Should().Be(capa.Id);
        fetchedNc.Status.Should().Be(QmsNcStatuses.UnderReview);

        // 4. 处置并关闭 NC
        var disposeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{createdNc.Id}/dispose", token, new
        {
            disposition = "rework",
            reason = "返工抛光并全检"
        }));
        disposeRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var closeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{createdNc.Id}/close", token, new { remark = "处置闭环" }));
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var closedNc = JsonSerializer.Deserialize<ApiResult<NcDto>>(await closeRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        closedNc.Status.Should().Be(QmsNcStatuses.Closed);
        closedNc.ClosedAt.Should().NotBeNull();

        // 5. 从现有不合格品评审单自动生成 NC
        long reviewId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var review = new QmNonconformingReview
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = fx.TenantId,
                ReviewNo = "MRB-Q8-001",
                IqcId = SnowFlakeSingle.Instance.NextId(),
                IqcLineId = SnowFlakeSingle.Instance.NextId(),
                IqcDocNo = "IQC-Q8-001",
                PartnerId = fx.SupplierBId,
                MaterialId = fx.MaterialId,
                UomId = fx.UomId,
                WarehouseId = fx.WhId,
                LocationId = fx.LocId,
                LotNo = "LOT-Q8-01",
                Qty = 8m,
                FreezePostingId = 1,
                LockId = createdNc.FreezeLockId,
                DefectDesc = "来料孔径偏大",
                Status = NonconformingReviewStatuses.Pending,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            await db.Insertable(review).ExecuteCommandAsync();
            reviewId = review.Id;
        }

        var fromSrcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc/from-source", token, new
        {
            sourceDocPage = "qm_nonconforming_review",
            reviewId,
            severity = "major",
            defectCode = "DEF-HOLE",
            defectName = "孔径超差"
        }));
        fromSrcRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var mrbNc = JsonSerializer.Deserialize<ApiResult<NcDto>>(await fromSrcRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        mrbNc.ReviewId.Should().Be(reviewId);
        mrbNc.SourceStage.Should().Be(QmsNcSourceStages.Iqc);
        mrbNc.DefectQty.Should().Be(8m);
        mrbNc.FreezeLockId.Should().Be(createdNc.FreezeLockId);
    }

    [Fact]
    public async Task B8_02_Capa_8D_StateMachine_Guards_Tasks_And_OverdueEscalation()
    {
        using var app = new QmsClosedLoopAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        var pastDue = DateTime.UtcNow.AddDays(-2);

        // 1. 创建 CAPA（带附件与超期截止日期 + 1 个明细措施）
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/capa", token, new
        {
            title = "主轴孔径超差 8D 改善",
            problemDesc = "连续两批来料外径超上限",
            containmentAction = "全检现有在库批次",
            ownerUserId = fx.AdminId,
            dueDate = pastDue,
            attachments = new[]
            {
                new { name = "8D-report.pdf", url = "/files/8d-report.pdf" }
            },
            actions = new[]
            {
                new
                {
                    actionType = "corrective",
                    description = "校准供应商 CNC 刀具补偿",
                    assigneeUserId = fx.AdminId,
                    dueDate = pastDue
                }
            }
        }));
        var createRaw = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, createRaw);
        var capa = JsonSerializer.Deserialize<ApiResult<CapaDto>>(createRaw, JsonOptions)!.Data!;
        capa.Status.Should().Be(QmsCapaStatuses.Open);
        capa.TaskId.Should().NotBeNull();
        capa.Actions.Should().HaveCount(1);
        capa.Actions[0].TaskId.Should().NotBeNull();
        capa.Attachments.Should().HaveCount(1);

        // 验证 SysTask 已创建
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var capaTaskId = capa.TaskId!.Value;
                var capaTask = await db.Queryable<SysTask>().Where(t => t.Id == capaTaskId).FirstAsync();
                capaTask.Should().NotBeNull();
                capaTask.Type.Should().Be("QMS_CAPA");

                var actionTaskId = capa.Actions[0].TaskId!.Value;
                var actionTask = await db.Queryable<SysTask>().Where(t => t.Id == actionTaskId).FirstAsync();
                actionTask.Should().NotBeNull();
                actionTask.Type.Should().Be("QMS_CAPA_ACTION");
            }
        }

        // 2. 严格状态机：跳级（Open -> Actioning）必须返回 422
        var skipRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/start-action", token, new { }));
        skipRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 3. 触发超期扫描升级
        var scanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/capa/scan-overdue", token, new { }));
        var scanRaw = await scanRes.Content.ReadAsStringAsync();
        scanRes.StatusCode.Should().Be(HttpStatusCode.OK, scanRaw);
        var scanResult = JsonSerializer.Deserialize<ApiResult<CapaOverdueScanResult>>(scanRaw, JsonOptions)!.Data!;
        scanResult.EscalatedCapaIds.Should().Contain(capa.Id);
        scanResult.EscalatedActionIds.Should().Contain(capa.Actions[0].Id);
        scanResult.CreatedWarningTaskCount.Should().BeGreaterThanOrEqualTo(2);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var dbCapa = await db.Queryable<QmCapa>().Where(c => c.Id == capa.Id).FirstAsync();
                dbCapa.Escalated.Should().BeTrue();

                var capaTask = await db.Queryable<SysTask>().Where(t => t.Id == capa.TaskId!.Value).FirstAsync();
                capaTask.EscalationLevel.Should().BeGreaterThanOrEqualTo(1);

                var warnTasks = await db.Queryable<SysTask>()
                    .Where(t => t.SourceType == "qm_capa_overdue" && t.SourceId == capa.Id)
                    .ToListAsync();
                warnTasks.Should().HaveCount(1);
            }
        }

        // 4. 正常推进：Open -> Investigating -> Actioning -> Verifying
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/investigate", token, new
        {
            rootCause = "CNC 刀具磨损未触发自动换刀"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/start-action", token, new
        {
            correctivePlan = "增加每 50 件自动对刀检测",
            preventivePlan = "纳入所有同系列机台作业指导书"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/submit-verify", token, new
        {
            verificationResult = "连续 3 批抽检全数合格"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. 仍有未完成措施时关闭必须拦截（422）
        var closeBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/close", token, new { }));
        closeBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 6. 完成措施但清空预防措施也必须拦截（422）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/actions/{capa.Actions[0].Id}/complete", token, new
        {
            evidenceAttachments = new[] { new { name = "proof.png", url = "/files/proof.png" } },
            note = "已完成对刀参数更新"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var closeMissingPreventive = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/close", token, new
        {
            preventivePlan = ""
        }));
        closeMissingPreventive.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 7. 补全预防措施后成功关闭，并自动关闭关联 SysTask
        var closeOk = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/capa/{capa.Id}/close", token, new
        {
            preventivePlan = "纳入 SOP-CNC-02 标准作业程序",
            verificationResult = "连续 3 批 Cpk >= 1.67，验证关闭"
        }));
        var closeOkRaw = await closeOk.Content.ReadAsStringAsync();
        closeOk.StatusCode.Should().Be(HttpStatusCode.OK, closeOkRaw);
        var closedCapa = JsonSerializer.Deserialize<ApiResult<CapaDto>>(closeOkRaw, JsonOptions)!.Data!;
        closedCapa.Status.Should().Be(QmsCapaStatuses.Closed);
        closedCapa.ClosedAt.Should().NotBeNull();
        closedCapa.VerifiedAt.Should().NotBeNull();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var capaTask = await db.Queryable<SysTask>().Where(t => t.Id == capa.TaskId!.Value).FirstAsync();
                capaTask.Status.Should().Be(TaskStatuses.Closed);
            }
        }
    }

    [Fact]
    public async Task B8_03_And_B8_04_SupplierQuality_Reports_Pareto_And_Trend_Reconciliation()
    {
        using var app = new QmsClosedLoopAppFactory();
        await app.InitializeAsync();
        var fx = await SeedFixtureAsync(app);
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        var day1 = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 12, 2, 14, 0, 0, DateTimeKind.Utc);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

            // 供应商 A：4 批来料全合格（每批 100，共 400 合格）
            for (var i = 1; i <= 4; i++)
            {
                var hid = SnowFlakeSingle.Instance.NextId();
                var inspectAt = i <= 2 ? day1 : day2;
                await db.Insertable(new WmsPurIqcHeader
                {
                    Id = hid,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = $"IQC-SUPA-{i}",
                    DocType = PurchaseDocTypes.Iqc,
                    DocStatus = DocStatuses.Audited,
                    PartnerId = fx.SupplierAId,
                    WarehouseId = fx.WhId,
                    InspectDate = inspectAt,
                    AuditedAt = inspectAt,
                    Conclusion = PurchaseIqcConclusions.Qualified,
                    CreatedAt = inspectAt,
                    UpdatedAt = inspectAt
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsPurIqcLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = hid,
                    Sort = 1,
                    MaterialId = fx.MaterialId,
                    Qty = 100m,
                    InspectQty = 100m,
                    QualifiedQty = 100m,
                    UnqualifiedQty = 0m,
                    Conclusion = PurchaseIqcConclusions.Qualified,
                    WarehouseId = fx.WhId,
                    LocationId = fx.LocId,
                    CreatedAt = inspectAt,
                    UpdatedAt = inspectAt
                }).ExecuteCommandAsync();
            }

            // 供应商 B：2 批来料，1 批合格（100）、1 批不合格（InspectQty=100, Qualified=60, Unqualified=40）
            var supBPassId = SnowFlakeSingle.Instance.NextId();
            await db.Insertable(new WmsPurIqcHeader
            {
                Id = supBPassId,
                TenantId = fx.TenantId,
                OrgId = fx.OrgId,
                DocNo = "IQC-SUPB-1",
                DocType = PurchaseDocTypes.Iqc,
                DocStatus = DocStatuses.Audited,
                PartnerId = fx.SupplierBId,
                WarehouseId = fx.WhId,
                InspectDate = day1,
                AuditedAt = day1,
                Conclusion = PurchaseIqcConclusions.Qualified,
                CreatedAt = day1,
                UpdatedAt = day1
            }).ExecuteCommandAsync();
            await db.Insertable(new WmsPurIqcLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = fx.TenantId,
                OrgId = fx.OrgId,
                HeaderId = supBPassId,
                Sort = 1,
                MaterialId = fx.MaterialId,
                Qty = 100m,
                InspectQty = 100m,
                QualifiedQty = 100m,
                UnqualifiedQty = 0m,
                Conclusion = PurchaseIqcConclusions.Qualified,
                CreatedAt = day1,
                UpdatedAt = day1
            }).ExecuteCommandAsync();

            var supBFailId = SnowFlakeSingle.Instance.NextId();
            await db.Insertable(new WmsPurIqcHeader
            {
                Id = supBFailId,
                TenantId = fx.TenantId,
                OrgId = fx.OrgId,
                DocNo = "IQC-SUPB-2",
                DocType = PurchaseDocTypes.Iqc,
                DocStatus = DocStatuses.Audited,
                PartnerId = fx.SupplierBId,
                WarehouseId = fx.WhId,
                InspectDate = day2,
                AuditedAt = day2,
                Conclusion = PurchaseIqcConclusions.PartialQualified,
                CreatedAt = day2,
                UpdatedAt = day2
            }).ExecuteCommandAsync();
            await db.Insertable(new WmsPurIqcLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = fx.TenantId,
                OrgId = fx.OrgId,
                HeaderId = supBFailId,
                Sort = 1,
                MaterialId = fx.MaterialId,
                Qty = 100m,
                InspectQty = 100m,
                QualifiedQty = 60m,
                UnqualifiedQty = 40m,
                Conclusion = PurchaseIqcConclusions.PartialQualified,
                CreatedAt = day2,
                UpdatedAt = day2
            }).ExecuteCommandAsync();

            // 门禁日志（IPQC 1 Pass + 1 Blocked）
            await db.Insertable(new List<QmGateLog>
            {
                new()
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Stage = QmsStages.Ipqc,
                    MaterialId = fx.MaterialId,
                    Decision = QmsGateDecisions.Pass,
                    EvaluatedAt = day1,
                    CreatedAt = day1,
                    UpdatedAt = day1
                },
                new()
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Stage = QmsStages.Ipqc,
                    MaterialId = fx.MaterialId,
                    Decision = QmsGateDecisions.Blocked,
                    EvaluatedAt = day2,
                    CreatedAt = day2,
                    UpdatedAt = day2
                }
            }).ExecuteCommandAsync();

            // NC 异常单（3 条用于帕累托与多阶段对账：50 + 30 + 20 = 100）
            await db.Insertable(new List<QmNonconformance>
            {
                new()
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    NcNo = "NC-RPT-01",
                    SourceStage = QmsNcSourceStages.Iqc,
                    Severity = QmsNcSeverities.Critical,
                    MaterialId = fx.MaterialId,
                    PartnerId = fx.SupplierBId,
                    DefectQty = 50m,
                    DefectCode = "DEF-DIM",
                    DefectName = "尺寸超差",
                    Status = QmsNcStatuses.Open,
                    CreatedAt = day1,
                    UpdatedAt = day1
                },
                new()
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    NcNo = "NC-RPT-02",
                    SourceStage = QmsNcSourceStages.Ipqc,
                    Severity = QmsNcSeverities.Major,
                    MaterialId = fx.MaterialId,
                    PartnerId = fx.SupplierBId,
                    DefectQty = 30m,
                    DefectCode = "DEF-BURR",
                    DefectName = "毛刺",
                    Status = QmsNcStatuses.Disposed,
                    CreatedAt = day2,
                    UpdatedAt = day2
                },
                new()
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    NcNo = "NC-RPT-03",
                    SourceStage = QmsNcSourceStages.CustomerComplaint,
                    Severity = QmsNcSeverities.Minor,
                    MaterialId = fx.MaterialId,
                    DefectQty = 20m,
                    DefectCode = "DEF-PKG",
                    DefectName = "包装破损",
                    Status = QmsNcStatuses.Closed,
                    ClosedAt = day2,
                    CreatedAt = day2,
                    UpdatedAt = day2
                }
            }).ExecuteCommandAsync();
        }

        // B8-03 计算供应商质量绩效
        var calcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/supplier-quality/calculate", token, new
        {
            period = "2026-12",
            periodStart = "2026-12-01T00:00:00Z",
            periodEnd = "2026-12-31T23:59:59Z"
        }));
        var calcRaw = await calcRes.Content.ReadAsStringAsync();
        calcRes.StatusCode.Should().Be(HttpStatusCode.OK, calcRaw);
        var snapshots = JsonSerializer.Deserialize<ApiResult<List<SupplierQualityDto>>>(calcRaw, JsonOptions)!.Data!;

        var snapA = snapshots.Single(s => s.PartnerId == fx.SupplierAId);
        snapA.TotalLots.Should().Be(4);
        snapA.PassedLots.Should().Be(4);
        snapA.LotPassRate.Should().Be(100m);
        snapA.LotRejectRate.Should().Be(0m);
        snapA.Score.Should().Be(100m);
        snapA.Grade.Should().Be(QmsSupplierGrades.A);
        snapA.WarningFlag.Should().BeFalse();

        var snapB = snapshots.Single(s => s.PartnerId == fx.SupplierBId);
        snapB.TotalLots.Should().Be(2);
        snapB.PassedLots.Should().Be(1);
        snapB.RejectedLots.Should().Be(1);
        snapB.LotPassRate.Should().Be(50m);
        snapB.LotRejectRate.Should().Be(50m);
        snapB.NcCount.Should().Be(2);
        snapB.CriticalNcCount.Should().Be(1);
        // 100 - 50*0.4(=20) - 1*15 - 1*5 = 60.00 -> D + WarningFlag
        snapB.Score.Should().Be(60m);
        snapB.Grade.Should().Be(QmsSupplierGrades.D);
        snapB.WarningFlag.Should().BeTrue();
        snapB.QualificationSuspended.Should().BeFalse();

        // 切换供应商 B 准入暂停并验证公共接口 IsSupplierSuspendedAsync
        var suspendRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/supplier-quality/{snapB.Id}/toggle-suspension", token, new
        {
            suspended = true,
            reason = "批退率 50% 且含严重质量异常"
        }));
        suspendRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var statusRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/supplier-quality/partners/{fx.SupplierBId}/suspended", token));
        var statusDto = JsonSerializer.Deserialize<ApiResult<SupplierSuspensionStatusDto>>(await statusRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        statusDto.QualificationSuspended.Should().BeTrue();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<ISupplierQualityService>();
            (await svc.IsSupplierSuspendedAsync(fx.TenantId, fx.SupplierBId)).Should().BeTrue();
            (await svc.IsSupplierSuspendedAsync(fx.TenantId, fx.SupplierAId)).Should().BeFalse();
        }

        // B8-04 质量报表汇总对账
        var summaryRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/qms/reports/summary?startDate=2026-12-01&endDate=2026-12-31", token));
        var summaryRaw = await summaryRes.Content.ReadAsStringAsync();
        summaryRes.StatusCode.Should().Be(HttpStatusCode.OK, summaryRaw);
        var summary = JsonSerializer.Deserialize<ApiResult<QualityReportSummaryDto>>(summaryRaw, JsonOptions)!.Data!;

        // 6 IQC lots + 2 IPQC gate lots = 8 lots (5 + 1 passed = 6 passed -> 75%)
        summary.TotalInspectionLots.Should().Be(8);
        summary.TotalPassedLots.Should().Be(6);
        summary.TotalFailedLots.Should().Be(2);
        summary.OverallLotPassRate.Should().Be(75m);
        summary.TotalInspectQty.Should().Be(600m);
        summary.TotalQualifiedQty.Should().Be(560m);
        summary.TotalUnqualifiedQty.Should().Be(40m);
        summary.TotalNcCount.Should().Be(3);
        summary.TotalNcDefectQty.Should().Be(100m);
        summary.OpenNcCount.Should().Be(2);
        summary.ClosedNcCount.Should().Be(1);

        var iqcStage = summary.Stages.Single(s => s.Stage == QmsNcSourceStages.Iqc);
        iqcStage.InspectionLots.Should().Be(6);
        iqcStage.PassedLots.Should().Be(5);
        iqcStage.NcCount.Should().Be(1);
        iqcStage.NcDefectQty.Should().Be(50m);

        // B8-04 帕累托校验：降序 + 单项占比 + 累计占比 = 100%
        var paretoRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/qms/reports/pareto?startDate=2026-12-01&endDate=2026-12-31", token));
        var pareto = JsonSerializer.Deserialize<ApiResult<QualityParetoDto>>(await paretoRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        pareto.TotalNcCount.Should().Be(3);
        pareto.TotalDefectQty.Should().Be(100m);
        pareto.Items.Should().HaveCount(3);
        pareto.Items[0].DefectCode.Should().Be("DEF-DIM");
        pareto.Items[0].SharePercent.Should().Be(50m);
        pareto.Items[0].CumulativePercent.Should().Be(50m);
        pareto.Items[1].DefectCode.Should().Be("DEF-BURR");
        pareto.Items[1].SharePercent.Should().Be(30m);
        pareto.Items[1].CumulativePercent.Should().Be(80m);
        pareto.Items[2].DefectCode.Should().Be("DEF-PKG");
        pareto.Items[2].SharePercent.Should().Be(20m);
        pareto.Items[2].CumulativePercent.Should().Be(100m);

        // B8-04 趋势校验：按日聚合且加和严格对账
        var trendRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/qms/reports/trend?startDate=2026-12-01&endDate=2026-12-31&granularity=day", token));
        var trend = JsonSerializer.Deserialize<ApiResult<QualityTrendDto>>(await trendRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        trend.Points.Should().HaveCount(2);
        trend.Points.Sum(p => p.InspectionLots).Should().Be(summary.TotalInspectionLots);
        trend.Points.Sum(p => p.PassedLots).Should().Be(summary.TotalPassedLots);
        trend.Points.Sum(p => p.NcCount).Should().Be(summary.TotalNcCount);
        trend.Points.Sum(p => p.NcDefectQty).Should().Be(summary.TotalNcDefectQty);
    }
}
