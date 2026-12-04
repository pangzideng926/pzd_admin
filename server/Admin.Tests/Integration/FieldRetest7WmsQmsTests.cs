using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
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
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 复测 20261203-7 WMS/QMS/库存一致性后端回归集成测试（TDD）：
/// 1) #132：OQC 按销售订单建单时，发货单审核按物料+批号匹配，不再误报“批号「空」不一致”，且仍拦截不匹配批号；
/// 2) #125：采购退货或 IQC 不合格拒收后释放 PO 可收/可下推余量，满额自动关闭的 PO 退货后自动恢复 Audited/Partial；
/// 3) #128：禁止采购超退（即使携带超退原因与超退权限也一律 422 拦截）；
/// 4) #136：在库补码（部分/全额）及后续扫码出库后，库存一致性核对 C-01 保持 Pass；
/// 5) #137：NC 关闭后禁止反审关联采购退货单与报废单，防止库存重新冻结。
/// </summary>
public sealed class FieldRetest7WmsQmsTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Retest7AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Retest7AppFactory()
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
        long WhId,
        long LocId,
        long SupplierId,
        long CustomerId,
        long ExemptMatId,
        long StrictLotMatId,
        long LotMatId,
        long InspectItemId);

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
            req.Headers.Add("X-Idempotency-Key", idempotencyKey);
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        }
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
        _ => throw new InvalidOperationException($"Unexpected token {el.ValueKind}")
    };

    private static string ReadErrorMessage(string rawJson)
    {
        var doc = JsonSerializer.Deserialize<JsonElement>(rawJson, JsonOptions);
        return doc.TryGetProperty("message", out var msg) ? msg.GetString() ?? string.Empty : rawJson;
    }

    private static async Task<(long Id, JsonElement Data)> CreateDocAsync(
        HttpClient client,
        string token,
        string pageCode,
        object body)
    {
        var res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}",
            token,
            body,
            idempotencyKey: $"r7-create-{pageCode}-{Guid.NewGuid():N}"));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} create failed: {raw}");
        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        return (ReadLong(data.GetProperty("id")), data);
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
            idempotencyKey: $"r7-confirm-{pageCode}-{id}-{Guid.NewGuid():N}"));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());

        var aRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}/status",
            token,
            new { ids = new[] { id }, to = 2 },
            idempotencyKey: $"r7-audit-{pageCode}-{id}-{Guid.NewGuid():N}"));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, await aRes.Content.ReadAsStringAsync());
    }

    private static async Task<MasterFixture> SeedMasterAsync(Retest7AppFactory app)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var suffix = Guid.NewGuid().ToString("N")[..6];

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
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
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"WH-R7-{suffix}",
                Name = "复测主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                WarehouseId = wh.Id,
                Code = $"LOC-R7-{suffix}",
                Name = "主货位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var sup = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"SUP-R7-{suffix}",
                Name = "复测供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var cust = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"CUS-R7-{suffix}",
                Name = "复测客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var exemptMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"MAT-EX-{suffix}",
                Name = "免检标准件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var strictLotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"MAT-STL-{suffix}",
                Name = "严检批号件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Strict,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var lotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"MAT-LOT-{suffix}",
                Name = "普通批号件",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Required,
                StockUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var inspectItem = new QmInspectItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"QMI-R7-{suffix}",
                Name = "外观检查",
                Kind = InspectItemKinds.Count,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(loc).ExecuteCommandAsync();
            await db.Insertable(new[] { sup, cust }).ExecuteCommandAsync();
            await db.Insertable(new[] { exemptMat, strictLotMat, lotMat }).ExecuteCommandAsync();
            await db.Insertable(inspectItem).ExecuteCommandAsync();
            await db.Insertable(new MdMaterialInspect
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                HeaderId = strictLotMat.Id,
                Sort = 1,
                InspectItemId = inspectItem.Id,
                SamplingMode = MaterialSamplingModes.Fixed,
                SamplingValue = 2m,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();

            return new MasterFixture(
                tenant.Id,
                admin.OrgId,
                admin.Id,
                uom.Id,
                wh.Id,
                loc.Id,
                sup.Id,
                cust.Id,
                exemptMat.Id,
                strictLotMat.Id,
                lotMat.Id,
                inspectItem.Id);
        }
    }

    // ==================== 1. #132 按销售订单建 OQC 时发货单审核按批号匹配 ====================

    [Fact]
    public async Task Defect132_OqcBySalesOrder_WithLotAndWithoutLot_ShouldPassMatchingDelivery_AndBlockMismatchedLot()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 准备在库批号库存（LOT-OK-1 与 LOT-BAD-2）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stockExec = scope.ServiceProvider.GetRequiredService<IStockExecution>();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"r7-132-seed-{Guid.NewGuid():N}",
                SourcePage = "oth_in",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "OI-R7-132",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines =
                [
                    new StockInboundLine { MaterialId = fx.LotMatId, WarehouseId = fx.WhId, LocationId = fx.LocId, LotNo = "LOT-OK-1", Qty = 50m },
                    new StockInboundLine { MaterialId = fx.LotMatId, WarehouseId = fx.WhId, LocationId = fx.LocId, LotNo = "LOT-BAD-2", Qty = 50m }
                ]
            });
        }

        // 1. 创建并审核 OQC 检验方案
        var planRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"PLAN-OQC-{Guid.NewGuid():N}"[..16],
            PlanName = "OQC 出货检验方案",
            Stage = QmsStages.Oqc,
            MaterialId = fx.LotMatId,
            SamplingMode = "fixed",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            FixedSampleQty = 5m,
            Items =
            [
                new SaveInspectPlanItemRequest
                {
                    Seq = 1,
                    InspectItemId = fx.InspectItemId,
                    InspectType = "qualitative",
                    DefectLevel = "major",
                    IsMandatory = true
                }
            ]
        }));
        planRes.StatusCode.Should().Be(HttpStatusCode.OK, await planRes.Content.ReadAsStringAsync());
        var planId = JsonSerializer.Deserialize<ApiResult<InspectPlanDto>>(await planRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!.Id;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token))).StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. 创建销售订单 SO-A（数量 30，批号 LOT-OK-1）并审核
        var (soId, soData) = await CreateDocAsync(client, token, SalesDocTypes.Order, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-OK-1",
                    qty = 30m,
                    unit_price = 10m,
                    amount = 300m
                }
            }
        });
        var soDocNo = soData.GetProperty("doc_no").GetString()!;
        var soLineId = ReadLong(soData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Order, soId);

        // 3. 按 sal_order 建 OQC 并判定通过（携带批号 LOT-OK-1）
        var oqcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = QmsStages.Oqc,
            SourcePage = SalesDocTypes.Order,
            SourceId = soId,
            LotNo = "LOT-OK-1"
        }));
        var oqcRaw = await oqcRes.Content.ReadAsStringAsync();
        oqcRes.StatusCode.Should().Be(HttpStatusCode.OK, oqcRaw);
        var oqc = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(oqcRaw, JsonOptions)!.Data!;
        oqc.LotNo.Should().Be("LOT-OK-1");

        var judgeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{oqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = QmsStageInspectResults.Pass,
            QualifiedQty = 5m,
            UnqualifiedQty = 0m
        }));
        judgeRes.StatusCode.Should().Be(HttpStatusCode.OK, await judgeRes.Content.ReadAsStringAsync());

        // 4. 场景 A：下推发货单（qty = 10，lot_no = LOT-OK-1）审核放行（不再报“批号「空」不一致”）
        var convRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{soId}/convert", token, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = soId, sourceLineId = soLineId, qty = 10m } }
        }));
        convRes.StatusCode.Should().Be(HttpStatusCode.OK, await convRes.Content.ReadAsStringAsync());
        var pushedDelivId = ReadLong((await convRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, pushedDelivId);

        // 5. 场景 B：手工新建直接关联 sal_order（source_doc_no + line.source_page/source_id/source_line_id）同批号 LOT-OK-1 发货单审核放行
        var (directDelivId, _) = await CreateDocAsync(client, token, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            source_doc_no = soDocNo,
            delivery_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-OK-1",
                    qty = 10m,
                    source_page = SalesDocTypes.Order,
                    source_id = soId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = soLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, directDelivId);

        // 6. 场景 C：发货单携带不匹配批号 LOT-BAD-2 -> 必须仍被 422 拦截！
        var (mismatchDelivId, _) = await CreateDocAsync(client, token, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            delivery_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-BAD-2",
                    qty = 5m,
                    source_page = SalesDocTypes.Order,
                    source_id = soId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = soLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { mismatchDelivId }, to = 1 }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var mismatchAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { mismatchDelivId }, to = 2 }));
        mismatchAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await mismatchAuditRes.Content.ReadAsStringAsync());

        // 7. 场景 D：按 sal_order 建无批号 OQC 通配放行带批号发货单
        var (so2Id, so2Data) = await CreateDocAsync(client, token, SalesDocTypes.Order, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-OK-1",
                    qty = 10m
                }
            }
        });
        var so2LineId = ReadLong(so2Data.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Order, so2Id);

        var wildcardOqcRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", token, new CreateStageInspectionRequest
        {
            Stage = QmsStages.Oqc,
            SourcePage = SalesDocTypes.Order,
            SourceId = so2Id,
            LotNo = null
        }));
        var wildcardOqc = JsonSerializer.Deserialize<ApiResult<StageInspectionDto>>(await wildcardOqcRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
        // 清空 LotNo 模拟无批号通用 OQC
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Updateable<Admin.Server.Features.Quality.StageInspections.Entities.QmStageInspection>()
                    .SetColumns(x => x.LotNo == null)
                    .Where(x => x.Id == wildcardOqc.Id)
                    .ExecuteCommandAsync();
            }
        }
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{wildcardOqc.Id}/judge", token, new JudgeStageInspectionRequest
        {
            Result = QmsStageInspectResults.Pass,
            QualifiedQty = 5m,
            UnqualifiedQty = 0m
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var (wildcardDelivId, _) = await CreateDocAsync(client, token, SalesDocTypes.Delivery, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            delivery_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.LotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-OK-1",
                    qty = 10m,
                    source_page = SalesDocTypes.Order,
                    source_id = so2Id.ToString(CultureInfo.InvariantCulture),
                    source_line_id = so2LineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, SalesDocTypes.Delivery, wildcardDelivId);
    }

    // ==================== 2. #125 + #128 退货/拒收释放 PO 余量 + 禁止超退 ====================

    [Fact]
    public async Task Defect125And128_ReturnReleasesPoAndReopensClosed_IqcRejectReleasesPo_AndOverReturnAlwaysBlocked()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // === A. #125 + #128：PO(50) -> 满额入库(50, PO 自动关闭) -> 禁止超退(51) -> 退货(20) -> PO 自动重开且拉单余量=20 -> 补入库(20) -> PO 再次关闭 ===
        var (po1Id, po1Data) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 50m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var po1LineId = ReadLong(po1Data.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, po1Id);

        var convRcp1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{po1Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receipt",
            selectedLines = new[] { new { sourceId = po1Id, sourceLineId = po1LineId, qty = 50m } }
        }));
        convRcp1.StatusCode.Should().Be(HttpStatusCode.OK, await convRcp1.Content.ReadAsStringAsync());
        var rcp1Id = ReadLong((await convRcp1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, rcp1Id);
        var rcp1LineId = ReadLong((await GetDocAsync(client, token, PurchaseDocTypes.Receipt, rcp1Id)).GetProperty("lines")[0].GetProperty("id"));

        (await GetDocAsync(client, token, PurchaseDocTypes.Order, po1Id)).GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);

        // #128：即使以 admin 超级权限且填写退货原因，超退 51 (> 50) 也必须 422 拦截！
        var overReturnRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Return}",
            token,
            new
            {
                partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                return_reason = "尝试超退",
                sourceLink = new
                {
                    fromPage = PurchaseDocTypes.Receipt,
                    fromId = rcp1Id.ToString(CultureInfo.InvariantCulture),
                    ruleCode = "pur_receipt_to_return",
                    action = "pull",
                    lineLinks = new[]
                    {
                        new
                        {
                            fromId = rcp1Id.ToString(CultureInfo.InvariantCulture),
                            fromLineId = rcp1LineId.ToString(CultureInfo.InvariantCulture),
                            targetRowIndex = 0,
                            qty = 51m
                        }
                    }
                },
                lines = new[]
                {
                    new
                    {
                        material_id = fx.ExemptMatId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty = 51m,
                        warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                        source_page = PurchaseDocTypes.Receipt,
                        source_id = rcp1Id.ToString(CultureInfo.InvariantCulture),
                        source_line_id = rcp1LineId.ToString(CultureInfo.InvariantCulture),
                        return_reason = "行级超退原因"
                    }
                }
            },
            idempotencyKey: $"r7-128-overret-{Guid.NewGuid():N}"));
        var overRetRaw = await overReturnRes.Content.ReadAsStringAsync();
        overReturnRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, overRetRaw);
        ReadErrorMessage(overRetRaw).Should().Contain("禁止超退");

        // 正常退货 20 并审核
        var convRet1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/{rcp1Id}/convert", token, new
        {
            transitionRule = "pur_receipt_to_return",
            selectedLines = new[] { new { sourceId = rcp1Id, sourceLineId = rcp1LineId, qty = 20m } }
        }));
        convRet1.StatusCode.Should().Be(HttpStatusCode.OK, await convRet1.Content.ReadAsStringAsync());
        var ret1Id = ReadLong((await convRet1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, ret1Id);

        // PO 自动恢复为 Audited + Partial，且 pur_order_to_receipt 候选余量 = 20
        var po1AfterRet = await GetDocAsync(client, token, PurchaseDocTypes.Order, po1Id);
        po1AfterRet.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        po1AfterRet.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Partial);

        var poPullRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/pull-candidates", token, new
        {
            ruleCode = "pur_order_to_receipt"
        }));
        var poPullItems = JsonSerializer.Deserialize<JsonElement>(await poPullRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        poPullItems.Single(x => ReadLong(x.GetProperty("sourceId")) == po1Id && ReadLong(x.GetProperty("sourceLineId")) == po1LineId)
            .GetProperty("effectiveRemaining").GetDecimal().Should().Be(20m);

        // 补收 20 并审核 -> PO 再次自动关闭
        var convRcp2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{po1Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receipt",
            selectedLines = new[] { new { sourceId = po1Id, sourceLineId = po1LineId, qty = 20m } }
        }));
        convRcp2.StatusCode.Should().Be(HttpStatusCode.OK, await convRcp2.Content.ReadAsStringAsync());
        var rcp2Id = ReadLong((await convRcp2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, rcp2Id);

        (await GetDocAsync(client, token, PurchaseDocTypes.Order, po1Id)).GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);

        // === B. #125：PO(40) -> 暂收(40) -> IQC(合格25 / 不合格15) -> PO 释放 15 -> 检验入库 25 + MRB 退货 15 -> PO 仍可补暂收 15 ===
        var (po2Id, po2Data) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictLotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-R7-IQC",
                    qty = 40m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var po2LineId = ReadLong(po2Data.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, po2Id);

        var convRcv = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{po2Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = po2Id, sourceLineId = po2LineId, qty = 40m } }
        }));
        var rcvId = ReadLong((await convRcv.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, rcvId);

        long iqcId, iqcLineId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var iqcHdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == rcvId && !h.IsDeleted).SingleAsync();
                var iqcLine = await db.Queryable<WmsPurIqcLine>().Where(l => l.HeaderId == iqcHdr.Id && !l.IsDeleted).SingleAsync();
                iqcId = iqcHdr.Id;
                iqcLineId = iqcLine.Id;
            }
        }

        var iqcDoc = await GetDocAsync(client, token, PurchaseDocTypes.Iqc, iqcId);
        var iqcLineEl = iqcDoc.GetProperty("lines")[0];
        var updIqcRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            doc_no = iqcDoc.GetProperty("doc_no").GetString(),
            version = iqcDoc.GetProperty("version").GetInt32(),
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            receive_id = rcvId.ToString(CultureInfo.InvariantCulture),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.PartialQualified,
            defect_desc = "来料尺寸超差",
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = rcvId.ToString(CultureInfo.InvariantCulture),
                    receive_line_id = iqcLineEl.GetProperty("receive_line_id").GetString(),
                    source_page = PurchaseDocTypes.Receive,
                    source_id = rcvId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = iqcLineEl.GetProperty("receive_line_id").GetString(),
                    material_id = fx.StrictLotMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 40m,
                    inspect_qty = 40m,
                    recheck_count = 0,
                    qualified_qty = 25m,
                    unqualified_qty = 15m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-R7-IQC",
                    defect_desc = "来料尺寸超差"
                }
            }
        }));
        updIqcRes.StatusCode.Should().Be(HttpStatusCode.OK, await updIqcRes.Content.ReadAsStringAsync());
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 检查 pur_order_to_receive 候选余量 = 15
        var po2PullRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receive}/pull-candidates", token, new
        {
            ruleCode = "pur_order_to_receive"
        }));
        var po2PullItems = JsonSerializer.Deserialize<JsonElement>(await po2PullRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        po2PullItems.Single(x => ReadLong(x.GetProperty("sourceId")) == po2Id && ReadLong(x.GetProperty("sourceLineId")) == po2LineId)
            .GetProperty("effectiveRemaining").GetDecimal().Should().Be(15m);

        // 补拉 15 暂收应放行，试图超收 16 应 422 拦截
        var overRecvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{po2Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = po2Id, sourceLineId = po2LineId, qty = 16m } }
        }));
        overRecvRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await overRecvRes.Content.ReadAsStringAsync());

        var okRecvRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{po2Id}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = po2Id, sourceLineId = po2LineId, qty = 15m } }
        }));
        okRecvRes.StatusCode.Should().Be(HttpStatusCode.OK, await okRecvRes.Content.ReadAsStringAsync());
    }

    // ==================== 3. #136 在库补码后库存检查 C-01 保持 Pass ====================

    [Fact]
    public async Task Defect136_BindInStock_ShouldKeepC01Consistent_AcrossPartialBindFullBindAndOutbound()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 无码入库 10（批号管控物料）-> 运行核对 C-01 Pass
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stockExec = scope.ServiceProvider.GetRequiredService<IStockExecution>();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"r7-136-in-{Guid.NewGuid():N}",
                SourcePage = "opening",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "OP-R7-136",
                ChangeType = InventoryChangeTypes.OpeningInbound,
                Lines =
                [
                    new StockInboundLine
                    {
                        MaterialId = fx.LotMatId,
                        WarehouseId = fx.WhId,
                        LocationId = fx.LocId,
                        LotNo = "LOT-R7-136",
                        Qty = 10m
                    }
                ]
            });
        }

        async Task AssertC01PassAsync(string stage)
        {
            var chkRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/inventory/checks/run", token));
            var chkRaw = await chkRes.Content.ReadAsStringAsync();
            chkRes.StatusCode.Should().Be(HttpStatusCode.OK, chkRaw);
            var chkData = JsonSerializer.Deserialize<JsonElement>(chkRaw, JsonOptions).GetProperty("data");
            var results = chkData.GetProperty("results").EnumerateArray().ToList();
            results.Should().NotContain(
                r => r.GetProperty("ruleCode").GetString() == "C-01" && r.GetProperty("status").GetString() == "mismatch",
                $"阶段[{stage}] C-01 不应误报不一致");
            results.Should().Contain(
                r => r.GetProperty("ruleCode").GetString() == "C-01" && r.GetProperty("status").GetString() == "pass");
        }

        await AssertC01PassAsync("无码入库10");

        // 2. 部分补码 4 -> C-01 Pass
        var bind1Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            token,
            new
            {
                materialId = fx.LotMatId,
                warehouseId = fx.WhId,
                locationId = fx.LocId,
                lotNo = "LOT-R7-136",
                kind = "lot",
                totalQty = 4m,
                perPackQty = 4m
            },
            idempotencyKey: $"r7-136-bind1-{Guid.NewGuid():N}"));
        bind1Res.StatusCode.Should().Be(HttpStatusCode.OK, await bind1Res.Content.ReadAsStringAsync());
        var bc1Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await bind1Res.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes")[0].GetProperty("id"));

        await AssertC01PassAsync("部分补码4");

        // 3. 补剩余 6 -> C-01 Pass
        var bind2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/pda/barcodes/bind-in-stock",
            token,
            new
            {
                materialId = fx.LotMatId,
                warehouseId = fx.WhId,
                locationId = fx.LocId,
                lotNo = "LOT-R7-136",
                kind = "lot",
                totalQty = 6m,
                perPackQty = 6m
            },
            idempotencyKey: $"r7-136-bind2-{Guid.NewGuid():N}"));
        bind2Res.StatusCode.Should().Be(HttpStatusCode.OK, await bind2Res.Content.ReadAsStringAsync());
        var bc2Id = ReadLong(JsonSerializer.Deserialize<JsonElement>(await bind2Res.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("data").GetProperty("barcodes")[0].GetProperty("id"));

        await AssertC01PassAsync("补足剩余6（全额10）");

        // 4. 补码后扫码出库 4 -> C-01 Pass；再出库 6 -> C-01 Pass
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stockExec = scope.ServiceProvider.GetRequiredService<IStockExecution>();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = $"r7-136-out1-{Guid.NewGuid():N}",
                SourcePage = "sal_delivery",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "SD-R7-136-1",
                ChangeType = InventoryChangeTypes.SalesOutbound,
                Lines =
                [
                    new StockOutboundLine
                    {
                        MaterialId = fx.LotMatId,
                        WarehouseId = fx.WhId,
                        LocationId = fx.LocId,
                        LotNo = "LOT-R7-136",
                        Qty = 4m,
                        BarcodeIds = [bc1Id]
                    }
                ]
            });
        }

        await AssertC01PassAsync("扫码出库4");

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var stockExec = scope.ServiceProvider.GetRequiredService<IStockExecution>();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            await stockExec.OutboundAsync(new StockOutboundRequest
            {
                IdempotencyKey = $"r7-136-out2-{Guid.NewGuid():N}",
                SourcePage = "sal_delivery",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "SD-R7-136-2",
                ChangeType = InventoryChangeTypes.SalesOutbound,
                Lines =
                [
                    new StockOutboundLine
                    {
                        MaterialId = fx.LotMatId,
                        WarehouseId = fx.WhId,
                        LocationId = fx.LocId,
                        LotNo = "LOT-R7-136",
                        Qty = 6m,
                        BarcodeIds = [bc2Id]
                    }
                ]
            });
        }

        await AssertC01PassAsync("扫码出库6（清零）");
    }

    // ==================== 4. #137 NC 关闭后禁止反审对应退货单与报废单 ====================

    [Fact]
    public async Task Defect137_ClosedNc_ShouldBlockUnauditOfLinkedReturnAndScrap_With422AndNcNo()
    {
        using var app = new Retest7AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        async Task<(long MrbId, NcDto Nc)> CreateIqcFailWithNcAsync(decimal qty, string lotNo)
        {
            var (rcvId, _) = await CreateDocAsync(client, token, PurchaseDocTypes.Receive, new
            {
                partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                receive_date = DateTime.UtcNow.ToString("O"),
                lines = new[]
                {
                    new
                    {
                        material_id = fx.StrictLotMatId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        lot_no = lotNo,
                        warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                    }
                }
            });
            await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receive, rcvId);

            long iqcId, iqcLineId;
            await using (var scope = app.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                using (db.WithoutTenantFilter())
                {
                    var hdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.ReceiveId == rcvId && !h.IsDeleted).SingleAsync();
                    var line = await db.Queryable<WmsPurIqcLine>().Where(l => l.HeaderId == hdr.Id && !l.IsDeleted).SingleAsync();
                    iqcId = hdr.Id;
                    iqcLineId = line.Id;
                }
            }

            var iqcDoc = await GetDocAsync(client, token, PurchaseDocTypes.Iqc, iqcId);
            var lineEl = iqcDoc.GetProperty("lines")[0];
            await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
            {
                doc_no = iqcDoc.GetProperty("doc_no").GetString(),
                version = iqcDoc.GetProperty("version").GetInt32(),
                partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                receive_id = rcvId.ToString(CultureInfo.InvariantCulture),
                recheck_count = 0,
                conclusion = PurchaseIqcConclusions.Unqualified,
                defect_desc = "全部不合格",
                lines = new[]
                {
                    new
                    {
                        id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                        receive_id = rcvId.ToString(CultureInfo.InvariantCulture),
                        receive_line_id = lineEl.GetProperty("receive_line_id").GetString(),
                        source_page = PurchaseDocTypes.Receive,
                        source_id = rcvId.ToString(CultureInfo.InvariantCulture),
                        source_line_id = lineEl.GetProperty("receive_line_id").GetString(),
                        material_id = fx.StrictLotMatId.ToString(CultureInfo.InvariantCulture),
                        uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        qty,
                        inspect_qty = qty,
                        recheck_count = 0,
                        qualified_qty = 0m,
                        unqualified_qty = qty,
                        warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                        lot_no = lotNo,
                        defect_desc = "全部不合格"
                    }
                }
            }));
            await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

            long mrbId;
            long? ncId;
            await using (var scope = app.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                using (db.WithoutTenantFilter())
                {
                    var mrb = await db.Queryable<QmNonconformingReview>().Where(r => r.IqcId == iqcId && !r.IsDeleted).SingleAsync();
                    mrbId = mrb.Id;
                    var iqcHdr = await db.Queryable<WmsPurIqcHeader>().Where(h => h.Id == iqcId).SingleAsync();
                    ncId = iqcHdr.NcId;
                }
            }

            NcDto nc;
            if (ncId is > 0)
            {
                var ncGet = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/qms/nc/{ncId.Value}", token));
                nc = JsonSerializer.Deserialize<ApiResult<NcDto>>(await ncGet.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
            }
            else
            {
                var ncPost = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/qms/nc/from-source", token, new
                {
                    sourceDocPage = "qm_nonconforming_review",
                    reviewId = mrbId,
                    severity = "major",
                    defectCode = "DEF-R7",
                    defectName = "尺寸超差"
                }));
                nc = JsonSerializer.Deserialize<ApiResult<NcDto>>(await ncPost.Content.ReadAsStringAsync(), JsonOptions)!.Data!;
            }

            return (mrbId, nc);
        }

        // 1. 退货路径：MRB Dispose(return) -> pur_return 审核 -> 关闭 NC -> 禁止反审 pur_return (422)
        var (mrbRetId, ncRet) = await CreateIqcFailWithNcAsync(5m, "LOT-137-RET");
        var dispRetRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/quality/nonconforming/{mrbRetId}/dispose", token, new
        {
            disposition = "return",
            reason = "退货处理"
        }));
        dispRetRes.StatusCode.Should().Be(HttpStatusCode.OK, await dispRetRes.Content.ReadAsStringAsync());
        var returnDocId = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(await dispRetRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!.ResultDocId!.Value;

        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, returnDocId);
        var closeRetNcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncRet.Id}/close", token, new { remark = "闭环关闭" }));
        closeRetNcRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeRetNcRes.Content.ReadAsStringAsync());

        var unauditRetRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{PurchaseDocTypes.Return}/status",
            token,
            new { ids = new[] { returnDocId }, to = 1 },
            idempotencyKey: $"r7-137-unret-{returnDocId}"));
        var unauditRetRaw = await unauditRetRes.Content.ReadAsStringAsync();
        unauditRetRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, unauditRetRaw);
        ReadErrorMessage(unauditRetRaw).Should().Contain(ncRet.NcNo).And.Contain("禁止反审核");

        // 2. 报废路径：MRB Dispose(scrap) -> inv_scrap 审核 -> 关闭 NC -> 禁止反审 inv_scrap (422)
        var (mrbScrapId, ncScrap) = await CreateIqcFailWithNcAsync(4m, "LOT-137-SCRAP");
        var dispScrapRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/quality/nonconforming/{mrbScrapId}/dispose", token, new
        {
            disposition = "scrap",
            reason = "报废处理"
        }));
        dispScrapRes.StatusCode.Should().Be(HttpStatusCode.OK, await dispScrapRes.Content.ReadAsStringAsync());
        var scrapDocId = JsonSerializer.Deserialize<ApiResult<NonconformingReviewDto>>(await dispScrapRes.Content.ReadAsStringAsync(), JsonOptions)!.Data!.ResultDocId!.Value;

        await ConfirmAndAuditAsync(client, token, OtherScrapDocTypes.Scrap, scrapDocId);
        var closeScrapNcRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/qms/nc/{ncScrap.Id}/close", token, new { remark = "报废闭环" }));
        closeScrapNcRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeScrapNcRes.Content.ReadAsStringAsync());

        var unauditScrapRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OtherScrapDocTypes.Scrap}/status",
            token,
            new { ids = new[] { scrapDocId }, to = 1 },
            idempotencyKey: $"r7-137-unscrap-{scrapDocId}"));
        var unauditScrapRaw = await unauditScrapRes.Content.ReadAsStringAsync();
        unauditScrapRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, unauditScrapRaw);
        ReadErrorMessage(unauditScrapRaw).Should().Contain(ncScrap.NcNo).And.Contain("禁止反审核");
    }
}
