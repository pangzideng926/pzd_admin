using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Dashboard;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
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
/// 第 4 阶段：来料检验不合格自动质量冻结、禁止绕过评审直接解锁、生成评审待办及三选一处置（退货/让步接收/报废）全链路测试。
/// </summary>
public sealed class QualityNonconformingTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class QualityAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public QualityAppFactory()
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
                    services.AddOtherScrapServices();
                    services.AddQualityServices();
                    services.AddDashboardServices();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            PurchaseSchemaMigrator.InitializeTables(db);
            OtherScrapSchemaMigrator.InitializeTables(db);
            QualitySchemaMigrator.InitializeTables(db);

            await PurchaseSeeder.SeedAsync(db);
            await OtherScrapSeeder.SeedAsync(db);
            await QualitySeeder.SeedAsync(db);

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
        long ConcessionLocId,
        long SupplierId,
        long MaterialAId,
        long MaterialBId,
        long MaterialCId);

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

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JsonValueKind {el.ValueKind}")
    };

    private static async Task<MasterFixture> SeedFixturesAsync(QualityAppFactory app)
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

            var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "PCS-QM", Name = "件", Precision = 2, Status = 1, CreatedAt = now, UpdatedAt = now };
            var wh = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "WH-QM", Name = "质检主仓", Type = WarehouseTypes.Normal, Status = 1, CreatedAt = now, UpdatedAt = now };
            var loc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, WarehouseId = wh.Id, Code = "LOC-QM-01", Name = "冻结区A1", Status = 1, CreatedAt = now, UpdatedAt = now };
            var concessionLoc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, WarehouseId = wh.Id, Code = "LOC-QM-02", Name = "让步良品区B1", Status = 1, CreatedAt = now, UpdatedAt = now };
            var sup = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenant.Id, OrgId = orgId, Code = "SUP-QM", Name = "质检供应商", IsSupplier = true, Status = 1, CreatedAt = now, UpdatedAt = now };

            MdMaterial MakeMat(string code, string name) => new()
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = orgId,
                Code = code,
                Name = name,
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Strict,
                StockUomId = uom.Id,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            var matA = MakeMat("MAT-QM-A", "测试退货物料");
            var matB = MakeMat("MAT-QM-B", "测试让步物料");
            var matC = MakeMat("MAT-QM-C", "测试报废物料");

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(new[] { loc, concessionLoc }).ExecuteCommandAsync();
            await db.Insertable(sup).ExecuteCommandAsync();
            await db.Insertable(new[] { matA, matB, matC }).ExecuteCommandAsync();

            return new MasterFixture(tenant.Id, orgId, admin.Id, uom.Id, wh.Id, loc.Id, concessionLoc.Id, sup.Id, matA.Id, matB.Id, matC.Id);
        }
    }

    private static async Task ConfirmAndAuditAsync(HttpClient client, string token, string docType, long id)
    {
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{docType}/status", token, new { ids = new[] { id }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{docType} confirm failed: {await cRes.Content.ReadAsStringAsync()}");

        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{docType}/status", token, new { ids = new[] { id }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{docType} audit failed: {await aRes.Content.ReadAsStringAsync()}");
    }

    private static async Task<(long ReceiveId, long IqcId, long IqcLineId)> CreateAuditedUnqualifiedIqcAsync(
        HttpClient client,
        string token,
        QualityAppFactory app,
        MasterFixture fx,
        long materialId,
        decimal totalQty,
        decimal qualifiedQty,
        decimal unqualifiedQty,
        string defectDesc)
    {
        // 1. 创建并审核无源采购暂收单（自动生成草稿来料检验单）
        var recRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receive}", token, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            receive_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = totalQty,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        var recRaw = await recRes.Content.ReadAsStringAsync();
        recRes.StatusCode.Should().Be(HttpStatusCode.OK, recRaw);
        var receiveId = ReadLong(JsonSerializer.Deserialize<JsonElement>(recRaw, JsonOptions).GetProperty("data").GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        long iqcId;
        long iqcLineId;
        long receiveLineId;
        string iqcDocNo;
        int iqcVersion;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcHeader = await db.Queryable<WmsPurIqcHeader>()
                    .Where(h => h.TenantId == fx.TenantId && h.ReceiveId == receiveId && !h.IsDeleted)
                    .SingleAsync();
                var iqcLine = await db.Queryable<WmsPurIqcLine>()
                    .Where(l => l.TenantId == fx.TenantId && l.HeaderId == iqcHeader.Id && !l.IsDeleted)
                    .SingleAsync();
                iqcId = iqcHeader.Id;
                iqcDocNo = iqcHeader.DocNo;
                iqcVersion = iqcHeader.Version;
                iqcLineId = iqcLine.Id;
                receiveLineId = iqcLine.ReceiveLineId ?? iqcLine.SourceLineId ?? 0;
            }
        }

        // 2. 更新检验结果并确认审核
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            doc_no = iqcDocNo,
            version = iqcVersion,
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            receive_id = receiveId.ToString(CultureInfo.InvariantCulture),
            inspect_date = DateTime.UtcNow.ToString("O"),
            inspector_id = fx.AdminId.ToString(CultureInfo.InvariantCulture),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.PartialQualified,
            defect_desc = defectDesc,
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = receiveId.ToString(CultureInfo.InvariantCulture),
                    receive_line_id = receiveLineId.ToString(CultureInfo.InvariantCulture),
                    source_page = PurchaseDocTypes.Receive,
                    source_id = receiveId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = receiveLineId.ToString(CultureInfo.InvariantCulture),
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = totalQty,
                    inspect_qty = totalQty,
                    recheck_count = 0,
                    qualified_qty = qualifiedQty,
                    unqualified_qty = unqualifiedQty,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = string.Empty,
                    defect_desc = defectDesc
                }
            }
        }));
        var updRaw = await updRes.Content.ReadAsStringAsync();
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, updRaw);

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);
        return (receiveId, iqcId, iqcLineId);
    }

    [Fact]
    public async Task IqcAudit_ShouldAutoFreezeQcUnqualified_GenerateReviewAndTask_AndBlockDirectUnlock()
    {
        using var app = new QualityAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedFixturesAsync(app);

        var (_, iqcId, _) = await CreateAuditedUnqualifiedIqcAsync(
            client, token, app, fx, fx.MaterialAId, 10m, 7m, 3m, "尺寸超差");

        // 1. 验证库存自动进入质量冻结区：OnHand=3, Locked=3, Available=0
        var balRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MaterialAId}", token));
        var balItems = (await balRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balItems.Should().ContainSingle();
        balItems[0].GetProperty("onHand").GetDecimal().Should().Be(3m);
        balItems[0].GetProperty("locked").GetDecimal().Should().Be(3m);
        balItems[0].GetProperty("available").GetDecimal().Should().Be(0m);

        // 2. 验证自动生成评审单 & 待办任务 & 工作台待不合格品评审卡片
        var mrbRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/quality/nonconforming?status=pending", token));
        mrbRes.StatusCode.Should().Be(HttpStatusCode.OK, await mrbRes.Content.ReadAsStringAsync());
        var mrbPage = JsonSerializer.Deserialize<ApiResult<NonconformingReviewPageDto>>(
            await mrbRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        mrbPage.Items.Should().ContainSingle(r => r.IqcId == iqcId && r.Qty == 3m && r.Status == NonconformingReviewStatuses.Pending);
        var review = mrbPage.Items.Single();
        review.LockId.Should().BeGreaterThan(0);
        review.TaskId.Should().BeGreaterThan(0);

        var dashRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dashboard/overview", token));
        var dashJson = await dashRes.Content.ReadFromJsonAsync<JsonElement>();
        var todoKeys = dashJson.GetProperty("data").GetProperty("todos").EnumerateArray()
            .Select(t => t.GetProperty("key").GetString()).ToList();
        todoKeys.Should().Contain("pending_mrb");

        // 3. 验证禁止通过普通锁库解锁接口绕过评审直接解锁 qc_unqualified
        var unlockRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/inventory/locks/{review.LockId}/unlock",
            token,
            new { qty = 3m, reason = "尝试直接跳过评审解锁" }));
        unlockRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Dispose_Return_Concession_And_Scrap_ShouldExecuteCleanly_AndCloseTasks()
    {
        using var app = new QualityAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedFixturesAsync(app);

        var (_, iqcA, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.MaterialAId, 10m, 6m, 4m, "退货批瑕疵");
        var (_, iqcB, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.MaterialBId, 10m, 6m, 4m, "轻微外观色差可让步");
        var (_, iqcC, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.MaterialCId, 10m, 6m, 4m, "严重变形需报废");

        var mrbRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/quality/nonconforming?status=pending&pageSize=20", token));
        var reviews = JsonSerializer.Deserialize<ApiResult<NonconformingReviewPageDto>>(
            await mrbRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!.Items;

        var revReturn = reviews.Single(r => r.IqcId == iqcA);
        var revConcession = reviews.Single(r => r.IqcId == iqcB);
        var revScrap = reviews.Single(r => r.IqcId == iqcC);

        // === 分支 1：退货 (pur_return) ===
        var retDisposeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/quality/nonconforming/{revReturn.Id}/dispose",
            token,
            new { disposition = "return", reason = "外观不良退回供应商换货" }));
        var retRaw = await retDisposeRes.Content.ReadAsStringAsync();
        retDisposeRes.StatusCode.Should().Be(HttpStatusCode.OK, retRaw);
        var retReviewDto = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(retRaw, JsonOptions)!.Data!;
        retReviewDto.ResultDocType.Should().Be(PurchaseDocTypes.Return);
        var returnDocId = retReviewDto.ResultDocId!.Value;

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, returnDocId);
        var retExecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Return}/{returnDocId}/actions/execute", token, new { }));
        retExecRes.StatusCode.Should().Be(HttpStatusCode.OK, await retExecRes.Content.ReadAsStringAsync());

        // 退货执行后，冻结与在库均归 0
        var balA = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MaterialAId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        balA.GetProperty("onHand").GetDecimal().Should().Be(0m);
        balA.GetProperty("locked").GetDecimal().Should().Be(0m);

        // 已处置的来源 IQC 禁止反审核
        var unauditDisposedRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/status", token, new { ids = new[] { iqcA }, to = 1 }));
        unauditDisposedRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // === 分支 2：让步接收 (pur_receipt concession) ===
        var conDisposeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/quality/nonconforming/{revConcession.Id}/dispose",
            token,
            new
            {
                disposition = "concession",
                reason = "工程评估不影响装配精度，准予让步接收",
                targetWarehouseId = fx.WhId.ToString(CultureInfo.InvariantCulture),
                targetLocationId = fx.ConcessionLocId.ToString(CultureInfo.InvariantCulture)
            }));
        var conRaw = await conDisposeRes.Content.ReadAsStringAsync();
        conDisposeRes.StatusCode.Should().Be(HttpStatusCode.OK, conRaw);
        var conReviewDto = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(conRaw, JsonOptions)!.Data!;
        conReviewDto.ResultDocType.Should().Be(PurchaseDocTypes.Receipt);
        var concessionReceiptId = conReviewDto.ResultDocId!.Value;

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, concessionReceiptId);

        // 验证原冻结清零，新目标库位增加 4 件正常可用库存（总库存严格等于 4，无双重记账）
        var balBItems = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MaterialBId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        balBItems.Sum(x => x.GetProperty("onHand").GetDecimal()).Should().Be(4m);
        balBItems.Sum(x => x.GetProperty("locked").GetDecimal()).Should().Be(0m);
        balBItems.Sum(x => x.GetProperty("available").GetDecimal()).Should().Be(4m);

        // === 分支 3：报废 (inv_scrap) ===
        var scrDisposeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/quality/nonconforming/{revScrap.Id}/dispose",
            token,
            new { disposition = "scrap", reason = "不可修复变形件当场报废" }));
        var scrRaw = await scrDisposeRes.Content.ReadAsStringAsync();
        scrDisposeRes.StatusCode.Should().Be(HttpStatusCode.OK, scrRaw);
        var scrReviewDto = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(scrRaw, JsonOptions)!.Data!;
        scrReviewDto.ResultDocType.Should().Be(OtherScrapDocTypes.Scrap);
        var scrapDocId = scrReviewDto.ResultDocId!.Value;

        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.Scrap, scrapDocId);
        var scrExecRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/{scrapDocId}/actions/execute", token, new { }));
        scrExecRes.StatusCode.Should().Be(HttpStatusCode.OK, await scrExecRes.Content.ReadAsStringAsync());

        var balC = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MaterialCId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        balC.GetProperty("onHand").GetDecimal().Should().Be(0m);
        balC.GetProperty("locked").GetDecimal().Should().Be(0m);

        // 验证关联的 3 条 SysTask 均已自动闭环
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var reviewIds = new[] { revReturn.Id, revConcession.Id, revScrap.Id };
            var tasks = await db.Queryable<SysTask>()
                .Where(t => t.SourceType == "qm_nonconforming_review" && t.SourceId != null && reviewIds.Contains(t.SourceId.Value) && !t.IsDeleted)
                .ToListAsync();
            tasks.Should().HaveCount(3);
            tasks.Should().OnlyContain(t => t.Status == TaskStatuses.Closed || t.Status == TaskStatuses.Done);
        }
    }

    [Fact]
    public async Task IqcUnaudit_WhenReviewPending_ShouldReverseFreezeAndCancelReview()
    {
        using var app = new QualityAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAdminAsync(client);
        var fx = await SeedFixturesAsync(app);

        var (_, iqcId, _) = await CreateAuditedUnqualifiedIqcAsync(
            client, token, app, fx, fx.MaterialAId, 8m, 5m, 3m, "错判需反审核");

        var uRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Iqc}/status",
            token,
            new { ids = new[] { iqcId }, to = 1 }));
        uRes.StatusCode.Should().Be(HttpStatusCode.OK, await uRes.Content.ReadAsStringAsync());

        var bal = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/inventory/balances?materialId={fx.MaterialAId}", token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")[0];
        bal.GetProperty("onHand").GetDecimal().Should().Be(0m);
        bal.GetProperty("locked").GetDecimal().Should().Be(0m);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var review = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.IqcId == iqcId && !r.IsDeleted)
                .SingleAsync();
            review.Status.Should().Be(NonconformingReviewStatuses.Cancelled);
        }
    }
}
