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
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Menus.Entities;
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
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 一期现场评审 WMS &amp; QMS 缺陷修复回归集成测试（TDD）：
/// 1) #105 + #122：NC 与 MRB 双向联动 + 退货/报废审核释放及反审核恢复冻结状态；
/// 2) #108：暂收入库需检物料报错指明行号与物料；
/// 3) #109 + #118：候选余量跨路径实时计算 + IQC 合格量口径；
/// 4) #110：PO/SO 关闭后支持重开，带权限与下游完结校验；
/// 5) #111：盘点调整单审核后（含由 diff_doc_id 回溯）自动释放盘点冻结及反审核兼容恢复。
/// </summary>
public sealed class FieldReviewWmsQmsTests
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
            });
        }

        public Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            return Task.CompletedTask;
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
        long WarehouseId,
        long LocId,
        long ScrapWhId,
        long ScrapLocId,
        long SupplierId,
        long CustomerId,
        long ExemptMatId,
        long RequiredMatId,
        long StrictMatId);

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

    private static async Task<string> LoginAsync(HttpClient client, string account = "admin", string password = "Admin@123")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = "web"
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)!
            .GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static string ReadErrorMessage(string rawJson)
    {
        var doc = JsonSerializer.Deserialize<JsonElement>(rawJson, JsonOptions);
        return doc.TryGetProperty("message", out var msg) ? msg.GetString() ?? string.Empty : rawJson;
    }

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JSON token {el.ValueKind} when reading long")
    };

    private static async Task<long> CreateDocAsync(HttpClient client, string token, string pageCode, object body)
    {
        var res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}",
            token,
            body,
            idempotencyKey: $"fr-create-{pageCode}-{Guid.NewGuid():N}"));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        return ReadLong(data.GetProperty("id"));
    }

    private static async Task<JsonElement> GetDocAsync(HttpClient client, string token, string pageCode, long id)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{pageCode}/{id}", token));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
    }

    private static async Task ConfirmAndAuditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var cRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}/status",
            token,
            new { ids = new[] { id }, to = 1 },
            idempotencyKey: $"fr-confirm-{pageCode}-{id}-{Guid.NewGuid():N}"));
        var cRaw = await cRes.Content.ReadAsStringAsync();
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, cRaw);

        var aRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}/status",
            token,
            new { ids = new[] { id }, to = 2 },
            idempotencyKey: $"fr-audit-{pageCode}-{id}-{Guid.NewGuid():N}"));
        var aRaw = await aRes.Content.ReadAsStringAsync();
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, aRaw);
    }

    private static async Task<MasterFixture> SeedMasterAsync(FieldReviewAppFactory app, decimal initialExemptStock = 0m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

        long tenantId, orgId, adminId, uomId, whId, locId, scrapWhId, scrapLocId, supId, custId, exemptMatId, reqMatId, strictMatId;
        var suffix = Guid.NewGuid().ToString("N")[..6];

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            tenantId = tenant.Id;
            orgId = admin.OrgId;
            adminId = admin.Id;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{suffix}",
                Name = "件",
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
                Code = $"WH-FR-{suffix}",
                Name = "评审测试主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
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
                Code = $"LOC-FR-{suffix}",
                Name = "主货位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var scrapWh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WH-SC-{suffix}",
                Name = "报废仓",
                Type = WarehouseTypes.Scrap,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var scrapLoc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = scrapWh.Id,
                Code = $"LOC-SC-{suffix}",
                Name = "报废货位01",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var sup = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"SUP-FR-{suffix}",
                Name = "测试供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var cust = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"CUS-FR-{suffix}",
                Name = "测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var exemptMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-EX-{suffix}",
                Name = "免检标准件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var reqMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-REQ-{suffix}",
                Name = "需检精密件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                InspectMode = MaterialInspectModes.Required,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var strictMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"MAT-STR-{suffix}",
                Name = "严检关键件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                InspectMode = MaterialInspectModes.Strict,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(new List<MdWarehouse> { wh, scrapWh }).ExecuteCommandAsync();
            await db.Insertable(new List<MdLocation> { loc, scrapLoc }).ExecuteCommandAsync();
            await db.Insertable(new List<MdPartner> { sup, cust }).ExecuteCommandAsync();
            await db.Insertable(new List<MdMaterial> { exemptMat, reqMat, strictMat }).ExecuteCommandAsync();

            uomId = uom.Id;
            whId = wh.Id;
            locId = loc.Id;
            scrapWhId = scrapWh.Id;
            scrapLocId = scrapLoc.Id;
            supId = sup.Id;
            custId = cust.Id;
            exemptMatId = exemptMat.Id;
            reqMatId = reqMat.Id;
            strictMatId = strictMat.Id;
        }

        if (initialExemptStock > 0m)
        {
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenantId))
            {
                await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"fr-init-stock-{exemptMatId}",
                    SourcePage = "oth_in",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "OI-FR-INIT",
                    Action = "init_stock",
                    Commands =
                    [
                        PostingCommand.In(
                            new InventoryDimensionKey(exemptMatId, whId, locId, string.Empty),
                            initialExemptStock,
                            InventoryChangeTypes.OtherInbound)
                    ]
                });
            }
        }

        return new MasterFixture(
            tenantId,
            orgId,
            adminId,
            uomId,
            whId,
            locId,
            scrapWhId,
            scrapLocId,
            supId,
            custId,
            exemptMatId,
            reqMatId,
            strictMatId);
    }

    private static async Task<(long ReceiveId, long IqcId, long IqcLineId)> CreateAuditedUnqualifiedIqcAsync(
        HttpClient client,
        string token,
        FieldReviewAppFactory app,
        MasterFixture fx,
        long materialId,
        decimal totalQty,
        decimal qualifiedQty,
        decimal unqualifiedQty,
        string defectDesc)
    {
        var receiveId = await CreateDocAsync(client, token, PurchaseDocTypes.Receive, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = totalQty,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        long iqcId, iqcVersion, iqcLineId, receiveLineId;
        string iqcDocNo;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcHdr = await db.Queryable<WmsPurIqcHeader>()
                    .Where(h => h.TenantId == fx.TenantId && h.ReceiveId == receiveId && !h.IsDeleted)
                    .SingleAsync();
                var iqcLine = await db.Queryable<WmsPurIqcLine>()
                    .Where(l => l.TenantId == fx.TenantId && l.HeaderId == iqcHdr.Id && !l.IsDeleted)
                    .SingleAsync();
                iqcId = iqcHdr.Id;
                iqcDocNo = iqcHdr.DocNo;
                iqcVersion = iqcHdr.Version;
                iqcLineId = iqcLine.Id;
                receiveLineId = iqcLine.ReceiveLineId ?? iqcLine.SourceLineId ?? 0;
            }
        }

        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            doc_no = iqcDocNo,
            version = iqcVersion,
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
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
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = string.Empty,
                    defect_desc = defectDesc
                }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);
        return (receiveId, iqcId, iqcLineId);
    }

    [Fact]
    public async Task Defect105And122_NcMrbBidirectionalSync_CloseGuards_AndReturnScrapLockLifecycle()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedMasterAsync(app);

        // === 路径 A：NC Dispose(return) 自动触发 MRB Dispose + 退货审核释放冻结 -> NC 允许关闭 + 退货反审核恢复 Active ===
        var (_, iqcA, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.RequiredMatId, 10m, 6m, 4m, "表面碰伤退货");
        var mrbPageA = JsonSerializer.Deserialize<ApiResult<NonconformingReviewPageDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/quality/nonconforming?status=pending&pageSize=20", token)))
                .Content.ReadAsStringAsync(),
            JsonOptions)!.Data!;
        var mrbA = mrbPageA.Items.Single(r => r.IqcId == iqcA);
        mrbA.LockId.Should().BeGreaterThan(0);

        var ncARes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc/from-source", token, new
        {
            sourceDocPage = "qm_nonconforming_review",
            reviewId = mrbA.Id,
            severity = "major",
            defectCode = "DEF-DENT",
            defectName = "表面压痕"
        }));
        var ncARaw = await ncARes.Content.ReadAsStringAsync();
        ncARes.StatusCode.Should().Be(HttpStatusCode.OK, ncARaw);
        var ncA = JsonSerializer.Deserialize<ApiResult<NcDto>>(ncARaw, JsonOptions)!.Data!;

        // 1. 直接在 NC 上执行 return 处置 -> 自动联动处置 pending MRB 生成 pur_return 且 MRB 变为 disposed
        var ncADisposeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncA.Id}/dispose", token, new
        {
            disposition = "return",
            reason = "联动退货给供应商"
        }));
        var ncADisposeRaw = await ncADisposeRes.Content.ReadAsStringAsync();
        ncADisposeRes.StatusCode.Should().Be(HttpStatusCode.OK, ncADisposeRaw);

        long returnDocId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var updatedMrbA = await db.Queryable<QmNonconformingReview>().Where(r => r.Id == mrbA.Id).FirstAsync();
                updatedMrbA.Status.Should().Be(NonconformingReviewStatuses.Disposed);
                updatedMrbA.Disposition.Should().Be(NonconformingDispositions.Return);
                updatedMrbA.ResultDocType.Should().Be(PurchaseDocTypes.Return);
                updatedMrbA.ResultDocId.Should().BeGreaterThan(0);
                returnDocId = updatedMrbA.ResultDocId!.Value;
            }
        }

        // 2. 退货单尚未审核过账时 InvLock 仍为 Active -> 阻止关闭 NC (422)
        var closeBlockedBeforeReturnAudit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncA.Id}/close", token, new { remark = "尝试提前关闭" }));
        closeBlockedBeforeReturnAudit.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await closeBlockedBeforeReturnAudit.Content.ReadAsStringAsync());

        // 3. 审核过账 pur_return -> InvLock.Status 更新为 Released
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, returnDocId);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var lk = await db.Queryable<InvLock>().Where(l => l.Id == mrbA.LockId!.Value).FirstAsync();
                lk.Status.Should().Be(InventoryLockStatuses.Released);
                lk.ReleasedAt.Should().NotBeNull();
                lk.ReleasedBy.Should().NotBeNull();
            }
        }

        // 4. #122：NC 关闭前反审 pur_return 恢复冻结库存时，InvLock.Status 同步恢复为 Active，且 NC 关闭被 422 拦截
        var unauditReturnRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Return}/status",
            token,
            new { ids = new[] { returnDocId }, to = 1 },
            idempotencyKey: $"fr-unret-{returnDocId}"));
        unauditReturnRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditReturnRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var lk = await db.Queryable<InvLock>().Where(l => l.Id == mrbA.LockId!.Value).FirstAsync();
                lk.Status.Should().Be(InventoryLockStatuses.Active);
            }
        }

        var closeBlockedAfterUnauditReturn = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncA.Id}/close", token, new { remark = "退货反审核后不可关闭" }));
        closeBlockedAfterUnauditReturn.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. 重新审核 pur_return 释放冻结 -> 关闭 NC (200) -> #137：NC 关闭后禁止反审退货单 (422)
        var reAuditReturnRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Return}/status",
            token,
            new { ids = new[] { returnDocId }, to = 2 },
            idempotencyKey: $"fr-reret-{returnDocId}"));
        reAuditReturnRes.StatusCode.Should().Be(HttpStatusCode.OK, await reAuditReturnRes.Content.ReadAsStringAsync());

        var closeNcARes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncA.Id}/close", token, new { remark = "退货过账后闭环" }));
        closeNcARes.StatusCode.Should().Be(HttpStatusCode.OK, await closeNcARes.Content.ReadAsStringAsync());
        var closedNcA = JsonSerializer.Deserialize<ApiResult<NcDto>>(await closeNcARes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        closedNcA.Status.Should().Be(QmsNcStatuses.Closed);

        var blockedUnauditAfterNcClose = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Return}/status",
            token,
            new { ids = new[] { returnDocId }, to = 1 },
            idempotencyKey: $"fr-unret-closed-{returnDocId}"));
        blockedUnauditAfterNcClose.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await blockedUnauditAfterNcClose.Content.ReadAsStringAsync());
        ReadErrorMessage(await blockedUnauditAfterNcClose.Content.ReadAsStringAsync()).Should().Contain(closedNcA.NcNo);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var lk = await db.Queryable<InvLock>().Where(l => l.Id == mrbA.LockId!.Value).FirstAsync();
                lk.Status.Should().Be(InventoryLockStatuses.Released);
            }
        }

        // === 路径 B：MRB Dispose(scrap) 同步回写 NC + inv_scrap 审核释放/反审核恢复 InvLock ===
        var (_, iqcB, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.StrictMatId, 8m, 5m, 3m, "严重变形报废");
        var mrbPageB = JsonSerializer.Deserialize<ApiResult<NonconformingReviewPageDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/quality/nonconforming?status=pending&pageSize=20", token)))
                .Content.ReadAsStringAsync(),
            JsonOptions)!.Data!;
        var mrbB = mrbPageB.Items.Single(r => r.IqcId == iqcB);

        var ncBRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc/from-source", token, new
        {
            sourceDocPage = "qm_nonconforming_review",
            reviewId = mrbB.Id,
            severity = "critical",
            defectCode = "DEF-DEFORM",
            defectName = "结构变形"
        }));
        ncBRes.StatusCode.Should().Be(HttpStatusCode.OK, await ncBRes.Content.ReadAsStringAsync());
        var ncB = JsonSerializer.Deserialize<ApiResult<NcDto>>(await ncBRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;

        // 验证 MRB 仍为 pending 时若绕过直接调 CloseAsync 也会被 422 拦截（包括强制把 NC 标为 disposed 的情况在 Pending MRB 守卫也拦截）
        var pendingCloseRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncB.Id}/close", token, new { remark = "pending mrb" }));
        pendingCloseRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 通过 MRB 处置为 scrap -> 同步回写 NC 为 Disposed
        var mrbBDisposeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/quality/nonconforming/{mrbB.Id}/dispose", token, new
        {
            disposition = "scrap",
            reason = "不可修复报废处理"
        }));
        var mrbBDipRaw = await mrbBDisposeRes.Content.ReadAsStringAsync();
        mrbBDisposeRes.StatusCode.Should().Be(HttpStatusCode.OK, mrbBDipRaw);
        var mrbBDisposed = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(mrbBDipRaw, JsonOptions)!.Data!;
        mrbBDisposed.ResultDocType.Should().Be(OtherScrapDocTypes.Scrap);
        var scrapDocId = mrbBDisposed.ResultDocId!.Value;

        var ncBAfterMrb = JsonSerializer.Deserialize<ApiResult<NcDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{ncB.Id}", token))).Content.ReadAsStringAsync(),
            JsonOptions)!.Data!;
        ncBAfterMrb.Status.Should().Be(QmsNcStatuses.Disposed);
        ncBAfterMrb.Disposition.Should().Be(QmsNcDispositions.Scrap);
        ncBAfterMrb.DispositionReason.Should().Contain("不可修复报废处理");

        // inv_scrap 未审核前 InvLock 为 Active -> 阻止关闭 NC (422)
        var closeBlockedBeforeScrapAudit = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncB.Id}/close", token, new { remark = "未审核报废前关闭" }));
        closeBlockedBeforeScrapAudit.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 审核 inv_scrap -> InvLock 变为 Released
        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.Scrap, scrapDocId);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var lk = await db.Queryable<InvLock>().Where(l => l.Id == mrbB.LockId!.Value).FirstAsync();
                lk.Status.Should().Be(InventoryLockStatuses.Released);
                lk.ReleasedAt.Should().NotBeNull();
                lk.ReleasedBy.Should().NotBeNull();
            }
        }

        // 反审核 inv_scrap -> InvLock 恢复为 Active -> NC 再次被 422 拦截关闭
        var unauditScrapRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/status",
            token,
            new { ids = new[] { scrapDocId }, to = 1 },
            idempotencyKey: $"fr-unscrap-{scrapDocId}"));
        unauditScrapRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditScrapRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var lk = await db.Queryable<InvLock>().Where(l => l.Id == mrbB.LockId!.Value).FirstAsync();
                lk.Status.Should().Be(InventoryLockStatuses.Active);
            }
        }

        var closeBlockedAfterUnauditScrap = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncB.Id}/close", token, new { remark = "反审核后" }));
        closeBlockedAfterUnauditScrap.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 重新审核 inv_scrap -> 冻结释放 -> NC 成功关闭
        var reAuditScrapRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/status",
            token,
            new { ids = new[] { scrapDocId }, to = 2 },
            idempotencyKey: $"fr-rescrap-{scrapDocId}"));
        reAuditScrapRes.StatusCode.Should().Be(HttpStatusCode.OK, await reAuditScrapRes.Content.ReadAsStringAsync());

        var closeNcBRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncB.Id}/close", token, new { remark = "报废完成闭环" }));
        closeNcBRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeNcBRes.Content.ReadAsStringAsync());

        // === 路径 C：验证 NC Disposed 但 MRB 被重置回 pending 时 CloseAsync 同样被 422 拦截 ===
        var (_, iqcC, _) = await CreateAuditedUnqualifiedIqcAsync(client, token, app, fx, fx.RequiredMatId, 6m, 4m, 2m, "未闭环MRB守卫");
        var mrbC = JsonSerializer.Deserialize<ApiResult<NonconformingReviewPageDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/quality/nonconforming?status=pending&pageSize=20", token)))
                .Content.ReadAsStringAsync(),
            JsonOptions)!.Data!.Items.Single(r => r.IqcId == iqcC);
        var ncC = JsonSerializer.Deserialize<ApiResult<NcDto>>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc/from-source", token, new
            {
                sourceDocPage = "qm_nonconforming_review",
                reviewId = mrbC.Id,
                severity = "minor",
                defectCode = "DEF-GUARD",
                defectName = "待评审守卫"
            }))).Content.ReadAsStringAsync(),
            JsonOptions)!.Data!;
        // 使用 rework（不联动处置 MRB）使 NC 进入 Disposed 但 MRB 仍为 pending
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncC.Id}/dispose", token, new
        {
            disposition = "rework",
            reason = "标记返工"
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var closeWithPendingMrb = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncC.Id}/close", token, new { remark = "试图关闭" }));
        closeWithPendingMrb.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        ReadErrorMessage(await closeWithPendingMrb.Content.ReadAsStringAsync()).Should().Contain(mrbC.ReviewNo);
    }

    [Fact]
    public async Task Defect108_TempReceipt_RequiredAndStrictMaterial_ShouldIndicateRowNoAndMaterial()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedMasterAsync(app);

        string reqCode, reqName, strictCode, strictName;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var reqMat = await db.Queryable<MdMaterial>().Where(m => m.Id == fx.RequiredMatId).FirstAsync();
                var strictMat = await db.Queryable<MdMaterial>().Where(m => m.Id == fx.StrictMatId).FirstAsync();
                reqCode = reqMat.Code;
                reqName = reqMat.Name;
                strictCode = strictMat.Code;
                strictName = strictMat.Name;
            }
        }

        // 第 1 行免检 + 第 2 行需检(Required) -> 422 必须指明 "第 2 行" + 物料编码 + 物料名称 + 不允许暂收入库
        var reqRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.TempReceipt}", token, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                },
                new
                {
                    material_id = fx.RequiredMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 3m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        var reqRaw = await reqRes.Content.ReadAsStringAsync();
        reqRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, reqRaw);
        var reqMsg = ReadErrorMessage(reqRaw);
        reqMsg.Should().Contain("第 2 行");
        reqMsg.Should().Contain(reqCode);
        reqMsg.Should().Contain(reqName);
        reqMsg.Should().Contain("不允许暂收入库");

        // 第 1 行严检(Strict) -> 422 指明 "第 1 行" + 物料编码 + 物料名称
        var strictRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.TempReceipt}", token, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        var strictRaw = await strictRes.Content.ReadAsStringAsync();
        strictRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, strictRaw);
        var strictMsg = ReadErrorMessage(strictRaw);
        strictMsg.Should().Contain("第 1 行");
        strictMsg.Should().Contain(strictCode);
        strictMsg.Should().Contain(strictName);
        strictMsg.Should().Contain("不允许暂收入库");
    }

    [Fact]
    public async Task Defect109And118_PullCandidates_IqcQualifiedQtyAndCrossPathPool_ShouldComputeAccurateRemaining()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedMasterAsync(app);

        // === #118：IQC 送检 20，合格 15，不合格 5 -> 候选仅显示 15；入库 15 后候选余量为 0 且行被过滤 ===
        var (_, iqcId, iqcLineId) = await CreateAuditedUnqualifiedIqcAsync(
            client, token, app, fx, fx.RequiredMatId, 20m, 15m, 5m, "IQC部分合格");

        var iqcCandRes1 = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates",
            token,
            new { ruleCode = "pur_iqc_to_receipt" }));
        var iqcCandRaw1 = await iqcCandRes1.Content.ReadAsStringAsync();
        iqcCandRes1.StatusCode.Should().Be(HttpStatusCode.OK, iqcCandRaw1);
        var iqcCandItems1 = JsonSerializer.Deserialize<JsonElement>(iqcCandRaw1, JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        var iqcLineCand1 = iqcCandItems1.Single(x => ReadLong(x.GetProperty("sourceId")) == iqcId && ReadLong(x.GetProperty("sourceLineId")) == iqcLineId);
        iqcLineCand1.GetProperty("effectiveRemaining").GetDecimal().Should().Be(15m, "IQC 可拉单上限必须为 QualifiedQty(15) 而非 Qty(20)");

        // 拉取 15 合格入库并审核
        var iqcReceiptId = await CreateDocAsync(client, token, PurchaseDocTypes.Receipt, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Iqc,
                fromId = iqcId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_iqc_to_receipt",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = iqcId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = iqcLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 15m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.RequiredMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 15m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    source_page = PurchaseDocTypes.Iqc,
                    source_id = iqcId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = iqcLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, iqcReceiptId);

        var iqcCandRes2 = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates",
            token,
            new { ruleCode = "pur_iqc_to_receipt" }));
        var iqcCandItems2 = JsonSerializer.Deserialize<JsonElement>(await iqcCandRes2.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        iqcCandItems2.Should().NotContain(x => ReadLong(x.GetProperty("sourceId")) == iqcId && ReadLong(x.GetProperty("sourceLineId")) == iqcLineId,
            "合格量 15 已全部入库后剩余为 0，应过滤掉");

        // === #109：PO 100 跨路径（送货 40 + 直入 60）共用池扣减 + 已收满行不返回 ===
        var poId = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 100m,
                    unit_price = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, poId);
        var poDoc = await GetDocAsync(client, token, PurchaseDocTypes.Order, poId);
        var poLineId = ReadLong(poDoc.GetProperty("lines")[0].GetProperty("id"));

        // 路径 A：先送货 40 并审核
        var delivId = await CreateDocAsync(client, token, PurchaseDocTypes.Delivery, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            delivery_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Order,
                fromId = poId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_order_to_delivery",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = poId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = poLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 40m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 40m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Delivery, delivId);
        var delivDoc = await GetDocAsync(client, token, PurchaseDocTypes.Delivery, delivId);
        var delivLineId = ReadLong(delivDoc.GetProperty("lines")[0].GetProperty("id"));

        // 检查 pur_order_to_receipt / pur_order_to_delivery 候选余量均必须扣减跨路径送货占用 40 -> 仅剩 60
        var poToRec1 = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates", token, new { ruleCode = "pur_order_to_receipt" })))
                .Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        poToRec1.Single(x => ReadLong(x.GetProperty("sourceId")) == poId && ReadLong(x.GetProperty("sourceLineId")) == poLineId)
            .GetProperty("effectiveRemaining").GetDecimal().Should().Be(60m);

        var poToDeliv1 = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/pull-candidates", token, new { ruleCode = "pur_order_to_delivery" })))
                .Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        poToDeliv1.Single(x => ReadLong(x.GetProperty("sourceId")) == poId && ReadLong(x.GetProperty("sourceLineId")) == poLineId)
            .GetProperty("effectiveRemaining").GetDecimal().Should().Be(60m);

        // 路径 B：PO 剩余 60 直入库（pur_receipt）并审核 -> PO 总占用 40 + 60 = 100
        var directReceiptId = await CreateDocAsync(client, token, PurchaseDocTypes.Receipt, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Order,
                fromId = poId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_order_to_receipt",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = poId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = poLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 60m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 60m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, directReceiptId);

        // 已占满 100 后，PO 在 pur_order_to_receipt 候选应过滤（余量 0）
        var poToRec2 = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates", token, new { ruleCode = "pur_order_to_receipt" })))
                .Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        poToRec2.Should().NotContain(x => ReadLong(x.GetProperty("sourceId")) == poId && ReadLong(x.GetProperty("sourceLineId")) == poLineId);

        // 送货单 40 转暂收 40（审核）-> 送货单跨路径占用满 40 后 pur_delivery_to_receipt 不再显示该行
        var recvFromDelivId = await CreateDocAsync(client, token, PurchaseDocTypes.Receive, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receive_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Delivery,
                fromId = delivId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_delivery_to_receive",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = delivId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = delivLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 40m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 40m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, recvFromDelivId);

        var delivToRec = JsonSerializer.Deserialize<JsonElement>(
            await (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates", token, new { ruleCode = "pur_delivery_to_receipt" })))
                .Content.ReadAsStringAsync(),
            JsonOptions).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        delivToRec.Should().NotContain(x => ReadLong(x.GetProperty("sourceId")) == delivId && ReadLong(x.GetProperty("sourceLineId")) == delivLineId);
    }

    [Fact]
    public async Task Defect110_OrderCloseAndReopen_ShouldRequirePermission_AllowPartialWithDownstream_AndBlockCompleted()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var adminToken = await LoginAsync(client);
        var fx = await SeedMasterAsync(app, initialExemptStock: 200m);

        // 1. 创建并审核 PO(100) 与 SO(100)
        var poId = await CreateDocAsync(client, adminToken, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 100m,
                    unit_price = 10m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, adminToken, PurchaseDocTypes.Order, poId);
        var poLineId = ReadLong((await GetDocAsync(client, adminToken, PurchaseDocTypes.Order, poId)).GetProperty("lines")[0].GetProperty("id"));

        var soId = await CreateDocAsync(client, adminToken, SalesDocTypes.Order, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 100m,
                    unit_price = 20m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, adminToken, SalesDocTypes.Order, soId);
        var soLineId = ReadLong((await GetDocAsync(client, adminToken, SalesDocTypes.Order, soId)).GetProperty("lines")[0].GetProperty("id"));

        // 2. 部分收货 40（带 LcDocLink 与实体 source 引用）、部分发货 30
        var partialRecId = await CreateDocAsync(client, adminToken, PurchaseDocTypes.Receipt, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Order,
                fromId = poId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_order_to_receipt",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = poId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = poLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 40m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 40m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    source_page = PurchaseDocTypes.Order,
                    source_id = poId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = poLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, adminToken, PurchaseDocTypes.Receipt, partialRecId);

        var partialDelivId = await CreateDocAsync(client, adminToken, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            delivery_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = SalesDocTypes.Order,
                fromId = soId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "sal_order_to_delivery",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = soId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = soLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 30m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 30m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    source_page = SalesDocTypes.Order,
                    source_id = soId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = soLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, adminToken, SalesDocTypes.Delivery, partialDelivId);

        // 3. 人工关闭 PO 与 SO
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/actions/close", adminToken, new { reason = "暂停余量采购" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{soId}/actions/close", adminToken, new { reason = "暂停余量发货" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. 创建只读用户（无审核/重开权限）和有审核重开权限的业务用户
        var viewerAccount = $"po_viewer_{Guid.NewGuid():N}"[..16];
        var auditorAccount = $"po_auditor_{Guid.NewGuid():N}"[..16];
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var now = DateTime.UtcNow;
                var menus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted
                             && (m.PermissionCode == $"lc:{PurchaseDocTypes.Order}:select"
                              || m.PermissionCode == $"lc:{PurchaseDocTypes.Order}:audit"
                              || m.PermissionCode == $"lc:{SalesDocTypes.Order}:select"
                              || m.PermissionCode == $"lc:{SalesDocTypes.Order}:audit"))
                    .ToListAsync();

                var viewerRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"VIEW_{Guid.NewGuid():N}"[..16],
                    Name = "订单只读员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var auditorRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    Code = $"AUD_{Guid.NewGuid():N}"[..16],
                    Name = "订单重开审核员",
                    DataScope = DataScopeType.All,
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new List<SysRole> { viewerRole, auditorRole }).ExecuteCommandAsync();

                var roleMenus = new List<SysRoleMenu>();
                foreach (var m in menus)
                {
                    if (m.PermissionCode!.EndsWith(":select", StringComparison.Ordinal))
                    {
                        roleMenus.Add(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, RoleId = viewerRole.Id, MenuId = m.Id, CreatedAt = now, UpdatedAt = now });
                    }
                    roleMenus.Add(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, RoleId = auditorRole.Id, MenuId = m.Id, CreatedAt = now, UpdatedAt = now });
                }
                if (roleMenus.Count > 0)
                {
                    await db.Insertable(roleMenus).ExecuteCommandAsync();
                }

                var viewerUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = viewerAccount,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                    Name = "只读员",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var auditorUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Account = auditorAccount,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass@123"),
                    Name = "审核员",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new List<SysUser> { viewerUser, auditorUser }).ExecuteCommandAsync();
                await db.Insertable(new List<SysUserRole>
                {
                    new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = viewerUser.Id, RoleId = viewerRole.Id, CreatedAt = now, UpdatedAt = now },
                    new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = auditorUser.Id, RoleId = auditorRole.Id, CreatedAt = now, UpdatedAt = now }
                }).ExecuteCommandAsync();
                await db.Insertable(new List<SysUserWarehouse>
                {
                    new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = viewerUser.Id, WarehouseId = fx.WarehouseId, CreatedAt = now, UpdatedAt = now },
                    new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = fx.TenantId, UserId = auditorUser.Id, WarehouseId = fx.WarehouseId, CreatedAt = now, UpdatedAt = now }
                }).ExecuteCommandAsync();
            }
        }

        var viewerToken = await LoginAsync(client, viewerAccount, "Pass@123");
        var auditorToken = await LoginAsync(client, auditorAccount, "Pass@123");

        // 无重开权限返回 403
        var forbidPo = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/actions/reopen", viewerToken, new { reason = "尝试越权重开" }));
        forbidPo.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 有审核/重开权限且未执行完毕的 PO/SO，即使已有下游引用单据仍应重开成功 (200) -> Audited(2)
        var reopenPoRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/actions/reopen", auditorToken, new { reason = "供应商恢复供货" }));
        reopenPoRes.StatusCode.Should().Be(HttpStatusCode.OK, await reopenPoRes.Content.ReadAsStringAsync());

        var reopenSoRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{soId}/actions/reopen", auditorToken, new { reason = "客户恢复要货" }));
        reopenSoRes.StatusCode.Should().Be(HttpStatusCode.OK, await reopenSoRes.Content.ReadAsStringAsync());

        var reopenedPo = await GetDocAsync(client, adminToken, PurchaseDocTypes.Order, poId);
        reopenedPo.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        reopenedPo.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Partial);
        reopenedPo.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(40m, "重开不得冲回已收货数量");

        var reopenedSo = await GetDocAsync(client, adminToken, SalesDocTypes.Order, soId);
        reopenedSo.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        reopenedSo.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Partial);

        // 5. 继续入库剩余 60 -> PO 全部执行完成并自动关闭 (docStatus=3, progress=2)
        var finalRecId = await CreateDocAsync(client, adminToken, PurchaseDocTypes.Receipt, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            receipt_date = DateTime.UtcNow.ToString("O"),
            sourceLink = new
            {
                fromPage = PurchaseDocTypes.Order,
                fromId = poId.ToString(CultureInfo.InvariantCulture),
                ruleCode = "pur_order_to_receipt",
                action = "pull",
                lineLinks = new[]
                {
                    new
                    {
                        fromId = poId.ToString(CultureInfo.InvariantCulture),
                        fromLineId = poLineId.ToString(CultureInfo.InvariantCulture),
                        targetRowIndex = 0,
                        qty = 60m
                    }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 60m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, adminToken, PurchaseDocTypes.Receipt, finalRecId);

        var completedPo = await GetDocAsync(client, adminToken, PurchaseDocTypes.Order, poId);
        completedPo.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);
        completedPo.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);

        // 6. 下游已全部执行完毕的关闭订单禁止重开 -> 返回 422 提示已执行完毕无需重开（两条管线均拦截）
        var completedReopenLc = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/actions/reopen", auditorToken, new { reason = "已完结强行重开" }));
        var completedReopenLcRaw = await completedReopenLc.Content.ReadAsStringAsync();
        completedReopenLc.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, completedReopenLcRaw);
        ReadErrorMessage(completedReopenLcRaw).Should().Contain("已执行完毕");

        var completedReopenDoc = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{PurchaseDocTypes.Order}/{poId}/actions/reopen", adminToken, new { opinion = "已完结强行重开" }));
        var completedReopenDocRaw = await completedReopenDoc.Content.ReadAsStringAsync();
        completedReopenDoc.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, completedReopenDocRaw);
        ReadErrorMessage(completedReopenDocRaw).Should().Contain("已执行完毕");
    }

    [Fact]
    public async Task Defect111_StocktakeAdjustAudit_ViaDiffOrMultiDocs_ShouldAutoUnfreeze_AndUnauditShouldRestorePlan()
    {
        using var app = new FieldReviewAppFactory();
        await app.InitializeAsync();
        var client = app.CreateClient();
        var token = await LoginAsync(client);
        var fx = await SeedMasterAsync(app, initialExemptStock: 10m);

        // 1. 创建全盘计划（启用冻结）并确认审核
        var planId = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, planId);

        var planAfterAudit = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        var planLine = planAfterAudit.GetProperty("lines").EnumerateArray().Single();

        // 2. 录入盘亏(实盘 8, 盘亏 2)并提交执行 -> 生成 stk_diff
        var updPlanRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}", token, new
        {
            version = planAfterAudit.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true,
            lines = new[]
            {
                new
                {
                    id = planLine.GetProperty("id").GetString(),
                    material_id = planLine.GetProperty("material_id").GetString(),
                    uom_id = planLine.GetProperty("uom_id").GetString(),
                    qty = planLine.GetProperty("qty").GetDecimal(),
                    warehouse_id = planLine.GetProperty("warehouse_id").GetString(),
                    location_id = planLine.GetProperty("location_id").GetString(),
                    first_count_qty = 8m
                }
            }
        }));
        updPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await updPlanRes.Content.ReadAsStringAsync());

        var execPlanRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}/actions/execute", token, new { }, idempotencyKey: $"fr-stk-exec-{planId}"));
        execPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await execPlanRes.Content.ReadAsStringAsync());

        var planAfterExec = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        var diffDocId = ReadLong(planAfterExec.GetProperty("diff_doc_id"));
        var diffDoc = await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId);
        var diffLines = diffDoc.GetProperty("lines").EnumerateArray().ToList();

        var updDiffRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}", token, new
        {
            version = diffDoc.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = diffLines.Select(l => new
            {
                id = l.GetProperty("id").GetString(),
                material_id = l.GetProperty("material_id").GetString(),
                uom_id = l.GetProperty("uom_id").GetString(),
                qty = l.GetProperty("qty").GetDecimal(),
                warehouse_id = l.GetProperty("warehouse_id").GetString(),
                location_id = l.GetProperty("location_id").GetString(),
                recount_qty = 8m,
                diff_reason = "货位实盘损耗核实确认"
            }).ToList()
        }));
        updDiffRes.StatusCode.Should().Be(HttpStatusCode.OK, await updDiffRes.Content.ReadAsStringAsync());
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Diff, diffDocId);

        var adjustDocId = ReadLong((await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId)).GetProperty("adjust_doc_id"));

        // 模拟调整单仅保留 diff_doc_id / source_id 关联而缺失 stocktake_id 字段，验证通过 stk_diff.StocktakeId 自动溯源并释放冻结
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<WmsStkAdjustHeader>()
                    .SetColumns(a => a.StocktakeId == 0)
                    .Where(a => a.Id == adjustDocId)
                    .ExecuteCommandAsync();
            }
        }

        // 3. 审核 stk_adjust -> 应成功通过 diff_doc_id 解析 planId、过账盘亏、释放盘点冻结并关闭盘点计划
        var auditAdjRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Adjust}/status",
            token,
            new { ids = new[] { adjustDocId }, to = DocStatuses.Audited },
            idempotencyKey: $"fr-adj-audit-{adjustDocId}"));
        auditAdjRes.StatusCode.Should().Be(HttpStatusCode.OK, await auditAdjRes.Content.ReadAsStringAsync());

        var planAfterAdjust = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planAfterAdjust.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);
        planAfterAdjust.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);
        planAfterAdjust.GetProperty("is_frozen").GetBoolean().Should().BeFalse();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<InvFreeze>()
                    .Where(f => f.StocktakeId == planId && f.Status == InventoryFreezeStatuses.Frozen)
                    .CountAsync()).Should().Be(0);
            }
        }

        // 4. 反审核 stk_adjust -> 冲销盘点调整且先前自动关闭的盘点计划应恢复为 Audited / Partial
        var unauditAdjRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Adjust}/status",
            token,
            new { ids = new[] { adjustDocId }, to = DocStatuses.Confirmed },
            idempotencyKey: $"fr-adj-unaudit-{adjustDocId}"));
        unauditAdjRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditAdjRes.Content.ReadAsStringAsync());

        var planAfterUnaudit = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planAfterUnaudit.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        planAfterUnaudit.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Partial);
    }
}
