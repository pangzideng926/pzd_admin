using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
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
/// S10 端到端全链路场景回归（B10-01）：
/// 1) 完整串联 采购→暂收→IQC→原料入库→工单→齐套→领料→派工→报工→IPQC首检与倒扣料→FQC门禁→完工入库与谱系→销售订单预留→波次拣货打包→OQC门禁→销售发货 全链路及终极对账；
/// 2) 默认关闭 MES 与预留的纯 WMS 租户：直入直出顺畅通过、不生成预留、隐藏 MES 菜单、全部 MES 接口返回 403。
/// </summary>
public sealed class Stage10EndToEndChainTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class EndToEndAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public EndToEndAppFactory()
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

    private sealed record ChainMasterFixture(
        long TenantId,
        long OrgId,
        long AdminId,
        long UomId,
        long SupplierId,
        long CustomerId,
        long WhMainId,
        long LocMainId,
        long WhLineSideId,
        long LocLineSideId,
        long WhFgId,
        long LocFgId,
        long WorkCenterId,
        long Op1Id,
        long MatAId,
        long MatBId,
        long MatPId,
        long InspectItemMeasureId,
        long InspectItemAppearId,
        long BomId,
        long RoutingId);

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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string account = "admin",
        string password = "Admin@123",
        string clientType = "web")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account,
            password,
            client = clientType
        });
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString()!;
    }

    private static long ReadLong(JsonElement element)
        => element.ValueKind switch
        {
            JsonValueKind.Number => element.GetInt64(),
            JsonValueKind.String => long.Parse(element.GetString()!, CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unexpected JsonValueKind {element.ValueKind}")
        };

    private static async Task<JsonElement> SendAndUnwrapOkAsync(HttpClient client, HttpRequestMessage req)
    {
        var res = await client.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{req.Method} {req.RequestUri} failed: {raw}");
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
    }

    private static async Task SetGlobalParamAsync(HttpClient client, string token, string key, string value)
    {
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/params/{key}/values", token, new
        {
            scopeType = ParamScopeTypes.Global,
            scopeId = 0L,
            value
        }));
    }

    private static async Task<long> CreateDocAsync(HttpClient client, string token, string pageCode, object body)
    {
        var data = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}", token, body));
        return ReadLong(data.GetProperty("id"));
    }

    private static async Task ConfirmAndAuditDocAsync(HttpClient client, string token, string pageCode, long id)
    {
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
    }

    private static async Task CreateAndAuditInspectPlanAsync(
        HttpClient client,
        string token,
        string stage,
        long materialId,
        long measureItemId,
        long appearItemId)
    {
        var planData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/inspect-plans", token, new SaveInspectPlanRequest
        {
            PlanCode = $"E2E-{stage}-{Guid.NewGuid():N}"[..18],
            PlanName = $"E2E {stage} GB/T 2828.1 AQL方案",
            Stage = stage,
            MaterialId = materialId,
            SamplingMode = "aql",
            InspectionLevel = "II",
            DefaultAql = 1.0m,
            Items =
            [
                new SaveInspectPlanItemRequest
                {
                    Seq = 1,
                    InspectItemId = measureItemId,
                    InspectType = "quantitative",
                    DefectLevel = "critical",
                    IsMandatory = true
                },
                new SaveInspectPlanItemRequest
                {
                    Seq = 2,
                    InspectItemId = appearItemId,
                    InspectType = "qualitative",
                    DefectLevel = "major",
                    IsMandatory = true
                }
            ]
        }));
        var planId = ReadLong(planData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/inspect-plans/{planId}/audit", token));
    }

    private static async Task PurchaseReceiveIqcAndReceiptAsync(
        EndToEndAppFactory app,
        HttpClient client,
        string token,
        long supplierId,
        long materialId,
        long uomId,
        long warehouseId,
        long locationId,
        string lotNo,
        decimal qty,
        DateTime produceDate,
        DateTime expireDate)
    {
        // 1. 采购订单建单 + 确认 + 审核
        var orderData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}", token, new
        {
            partner_id = supplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    qty,
                    warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = locationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = lotNo
                }
            }
        }));
        var orderId = ReadLong(orderData.GetProperty("id"));
        var orderLineId = ReadLong(orderData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditDocAsync(client, token, PurchaseDocTypes.Order, orderId);

        // 2. 下推送货单（携带供应商批次与生产/有效期）并确认审核
        var toDlvData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{orderId}/convert", token, new
        {
            transitionRule = "pur_order_to_delivery",
            selectedLines = new[] { new { sourceId = orderId, sourceLineId = orderLineId, qty } }
        }));
        var deliveryId = ReadLong(toDlvData.GetProperty("targetId"));
        var dlvDetail = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/{deliveryId}", token));
        var dlvVer = dlvDetail.GetProperty("version").GetInt32();
        var dlvLine = dlvDetail.GetProperty("lines")[0];
        var dlvLineId = ReadLong(dlvLine.GetProperty("id"));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/{deliveryId}", token, new
        {
            version = dlvVer,
            doc_no = dlvDetail.GetProperty("doc_no").GetString(),
            partner_id = supplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
            delivery_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    id = dlvLineId.ToString(CultureInfo.InvariantCulture),
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    qty,
                    warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = locationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = lotNo,
                    produce_date = produceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    expire_date = expireDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    source_page = PurchaseDocTypes.Order,
                    source_id = orderId.ToString(CultureInfo.InvariantCulture),
                    source_line_id = orderLineId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        await ConfirmAndAuditDocAsync(client, token, PurchaseDocTypes.Delivery, deliveryId);

        // 3. 送货单下推暂收单 -> 暂收确认审核（自动生成 IQC 草稿）
        var toRecvData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Delivery}/{deliveryId}/convert", token, new
        {
            transitionRule = "pur_delivery_to_receive",
            selectedLines = new[] { new { sourceId = deliveryId, sourceLineId = dlvLineId, qty } }
        }));
        var receiveId = ReadLong(toRecvData.GetProperty("targetId"));
        await ConfirmAndAuditDocAsync(client, token, PurchaseDocTypes.Receive, receiveId);

        // 4. 定位自动生成的 IQC 草稿，录入全部合格结论并确认审核
        long iqcId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var iqcHdr = await db.Queryable<WmsPurIqcHeader>()
                    .Where(h => h.ReceiveId == receiveId && !h.IsDeleted)
                    .FirstAsync();
                iqcHdr.Should().NotBeNull();
                iqcId = iqcHdr.Id;
            }
        }

        var iqcDetail = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token));
        var iqcVer = iqcDetail.GetProperty("version").GetInt32();
        var iqcLine = iqcDetail.GetProperty("lines")[0];
        var iqcLineId = ReadLong(iqcLine.GetProperty("id"));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}", token, new
        {
            version = iqcVer,
            doc_no = iqcDetail.GetProperty("doc_no").GetString(),
            partner_id = supplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
            receive_id = iqcDetail.GetProperty("receive_id").GetString(),
            recheck_count = 0,
            conclusion = PurchaseIqcConclusions.Qualified,
            lines = new[]
            {
                new
                {
                    id = iqcLineId.ToString(CultureInfo.InvariantCulture),
                    receive_id = iqcLine.GetProperty("receive_id").GetString(),
                    receive_line_id = iqcLine.GetProperty("receive_line_id").GetString(),
                    material_id = materialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    qty,
                    inspect_qty = qty,
                    recheck_count = 0,
                    qualified_qty = qty,
                    unqualified_qty = 0m,
                    warehouse_id = warehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = locationId.ToString(CultureInfo.InvariantCulture),
                    lot_no = lotNo
                }
            }
        }));
        await ConfirmAndAuditDocAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 5. IQC 合格下推采购入库单 -> 确认审核过账
        var toReceiptData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}/convert", token, new
        {
            transitionRule = "pur_iqc_to_receipt",
            selectedLines = new[] { new { sourceId = iqcId, sourceLineId = iqcLineId, qty } }
        }));
        var receiptId = ReadLong(toReceiptData.GetProperty("targetId"));
        await ConfirmAndAuditDocAsync(client, token, PurchaseDocTypes.Receipt, receiptId);

        // 透传供应商批次有效期至入库台账/库存余额（记录该批次采购效期）
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<InvBalance>()
                    .SetColumns(b => new InvBalance { ExpireDate = expireDate })
                    .Where(b => b.MaterialId == materialId && b.WarehouseId == warehouseId && b.LocationId == locationId && b.LotNo == lotNo && !b.IsDeleted)
                    .ExecuteCommandAsync();
            }
        }
    }

    private static async Task<ChainMasterFixture> SeedChainMasterAsync(
        EndToEndAppFactory app,
        HttpClient client,
        string adminToken)
    {
        long tenantId, orgId, adminId, uomId, supplierId, customerId;
        long whMainId, locMainId, whLineSideId, locLineSideId, whFgId, locFgId;
        long wcId, op1Id, matAId, matBId, matPId, itemMId, itemAId;

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                adminId = admin.Id;
                orgId = admin.OrgId;

                var uom = new MdUom
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"PCS-{Guid.NewGuid():N}"[..12],
                    Name = "件",
                    Precision = 4,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var supplier = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"SUP-E2E-{Guid.NewGuid():N}"[..14],
                    Name = "精密元器件供应商",
                    IsSupplier = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var customer = new MdPartner
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"CUS-E2E-{Guid.NewGuid():N}"[..14],
                    Name = "核心整机客户",
                    IsCustomer = true,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                var whMain = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-M-{Guid.NewGuid():N}"[..12], Name = "主原料仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var whLine = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-L-{Guid.NewGuid():N}"[..12], Name = "一线边仓", Type = WarehouseTypes.Lineside, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var whFg = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-F-{Guid.NewGuid():N}"[..12], Name = "成品主仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };

                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(new[] { supplier, customer }).ExecuteCommandAsync();
                await db.Insertable(new[] { whMain, whLine, whFg }).ExecuteCommandAsync();

                var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMain.Id, Code = "RM-01", Name = "原料位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLine.Id, Code = "LS-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var locFg = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whFg.Id, Code = "FG-01", Name = "成品位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { locMain, locLine, locFg }).ExecuteCommandAsync();

                var matA = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"RM-A-{Guid.NewGuid():N}"[..12],
                    Name = "原料A(主控板)",
                    Source = MaterialSources.Purchase,
                    ControlType = MaterialControlTypes.Lot,
                    InspectMode = MaterialInspectModes.Strict,
                    StockUomId = uom.Id,
                    PurchaseUomId = uom.Id,
                    DefaultWarehouseId = whMain.Id,
                    DefaultLocationId = locMain.Id,
                    ShelfLifeDays = 365,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var matB = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"RM-B-{Guid.NewGuid():N}"[..12],
                    Name = "原料B(倒扣紧固件)",
                    Source = MaterialSources.Purchase,
                    ControlType = MaterialControlTypes.Lot,
                    InspectMode = MaterialInspectModes.Strict,
                    IsBackflush = true,
                    StockUomId = uom.Id,
                    PurchaseUomId = uom.Id,
                    DefaultWarehouseId = whLine.Id,
                    DefaultLocationId = locLine.Id,
                    ShelfLifeDays = 365,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                var matP = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"FG-P-{Guid.NewGuid():N}"[..12],
                    Name = "成品P(智能驱动器)",
                    Source = MaterialSources.SelfMade,
                    ControlType = MaterialControlTypes.Lot,
                    InspectMode = MaterialInspectModes.Required,
                    StockUomId = uom.Id,
                    DefaultWarehouseId = whFg.Id,
                    DefaultLocationId = locFg.Id,
                    ShelfLifeDays = 180,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(new[] { matA, matB, matP }).ExecuteCommandAsync();

                var op1 = new MdOperation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"OP1-{Guid.NewGuid():N}"[..10], Name = "总装与校验", Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var wc = new MesWorkCenter { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WC1-{Guid.NewGuid():N}"[..10], Name = "智能装配一线", CenterType = WorkCenterTypes.Line, WarehouseId = whLine.Id, LocationId = locLine.Id, DailyCapacityHours = 16m, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(op1).ExecuteCommandAsync();
                await db.Insertable(wc).ExecuteCommandAsync();

                var itemM = new QmInspectItem { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"QMI-DIM-{Guid.NewGuid():N}"[..14], Name = "尺寸公差", Kind = InspectItemKinds.Measure, Unit = "mm", StdValue = 50m, Lower = 49.9m, Upper = 50.1m, IsKey = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var itemA = new QmInspectItem { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"QMI-APP-{Guid.NewGuid():N}"[..14], Name = "外观无划伤", Kind = InspectItemKinds.Count, IsKey = false, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(new[] { itemM, itemA }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new MdMaterialInspect { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, HeaderId = matA.Id, Sort = 1, InspectItemId = itemA.Id, SamplingMode = MaterialSamplingModes.Fixed, SamplingValue = 2m, CreatedAt = now, UpdatedAt = now },
                    new MdMaterialInspect { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, HeaderId = matB.Id, Sort = 1, InspectItemId = itemA.Id, SamplingMode = MaterialSamplingModes.Fixed, SamplingValue = 2m, CreatedAt = now, UpdatedAt = now }
                }).ExecuteCommandAsync();

                uomId = uom.Id;
                supplierId = supplier.Id;
                customerId = customer.Id;
                whMainId = whMain.Id;
                locMainId = locMain.Id;
                whLineSideId = whLine.Id;
                locLineSideId = locLine.Id;
                whFgId = whFg.Id;
                locFgId = locFg.Id;
                wcId = wc.Id;
                op1Id = op1.Id;
                matAId = matA.Id;
                matBId = matB.Id;
                matPId = matP.Id;
                itemMId = itemM.Id;
                itemAId = itemA.Id;
            }
        }

        // 创建并审核 BOM（成品 P = 2 * 原料A(pick) + 1 * 原料B(backflush)）
        var bomData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/lc/md_bom", adminToken, new
        {
            parent_material_id = matPId.ToString(CultureInfo.InvariantCulture),
            bom_version = "V1.0",
            effective_date = "2026-01-01",
            is_default = true,
            status = 1,
            lines = new object[]
            {
                new { child_material_id = matAId.ToString(CultureInfo.InvariantCulture), qty = 2m, uom_id = uomId.ToString(CultureInfo.InvariantCulture), scrap_rate = 0m, issue_mode = "pick" },
                new { child_material_id = matBId.ToString(CultureInfo.InvariantCulture), qty = 1m, uom_id = uomId.ToString(CultureInfo.InvariantCulture), scrap_rate = 0m, issue_mode = "backflush" }
            }
        }));
        var bomId = ReadLong(bomData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/bom/{bomId}/audit", adminToken));

        // 创建并审核工艺路线（带 IPQC 首检点）
        var rtData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/lc/md_routing", adminToken, new
        {
            code = $"RT-E2E-{Guid.NewGuid():N}"[..12],
            name = "E2E标准装配工艺",
            material_id = matPId.ToString(CultureInfo.InvariantCulture),
            routing_version = "V1.0",
            effective_from = "2026-01-01",
            is_default = true,
            status = 1,
            steps = new object[]
            {
                new { seq = 10, operation_id = op1Id.ToString(CultureInfo.InvariantCulture), work_center_id = wcId.ToString(CultureInfo.InvariantCulture), qc_checkpoint_type = "first", is_report = true, is_inspect = true, setup_minutes = 10m, run_minutes = 5m }
            }
        }));
        var routingId = ReadLong(rtData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/routing/{routingId}/audit", adminToken));

        // 创建并审核 IPQC / FQC / OQC 检验方案（GB/T 2828.1 AQL）
        await CreateAndAuditInspectPlanAsync(client, adminToken, "IPQC", matPId, itemMId, itemAId);
        await CreateAndAuditInspectPlanAsync(client, adminToken, "FQC", matPId, itemMId, itemAId);
        await CreateAndAuditInspectPlanAsync(client, adminToken, "OQC", matPId, itemMId, itemAId);

        return new ChainMasterFixture(
            tenantId, orgId, adminId, uomId, supplierId, customerId,
            whMainId, locMainId, whLineSideId, locLineSideId, whFgId, locFgId,
            wcId, op1Id, matAId, matBId, matPId, itemMId, itemAId, bomId, routingId);
    }

    [Fact]
    public async Task FullChain_Purchase_Iqc_Receipt_Wo_Issue_Report_Ipqc_Fqc_Completion_Oqc_Delivery_ReconcilesAll()
    {
        using var app = new EndToEndAppFactory();
        await app.InitializeAsync();
        using var client = app.CreateClient();

        var superToken = await LoginAsync(client, "superadmin", "Admin@123");
        var meRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/auth/me", superToken));
        var tenantIdStr = meRes.GetProperty("user").GetProperty("tenantId").GetString()!;

        // 0. 开启租户 MES 与全链路门禁/预留参数
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Put, $"/api/v1/tenants/{tenantIdStr}", superToken, new
        {
            name = "默认租户",
            code = "default",
            status = 1,
            enableMes = true
        }));

        var adminToken = await LoginAsync(client);
        await SetGlobalParamAsync(client, adminToken, InventoryParamKeys.EnableReservation, "true");
        await SetGlobalParamAsync(client, adminToken, QmsEngineParamKeys.GateIqcEnabled, "true");
        await SetGlobalParamAsync(client, adminToken, QmsEngineParamKeys.GateIpqcEnabled, "true");
        await SetGlobalParamAsync(client, adminToken, QmsEngineParamKeys.GateFqcEnabled, "true");
        await SetGlobalParamAsync(client, adminToken, QmsEngineParamKeys.GateOqcEnabled, "true");

        // 1. 建主数据（供应商、客户、原料 A/B、成品 P、仓库库位、工作中心/工序、BOM、工艺路线、IPQC/FQC/OQC 方案）
        var fx = await SeedChainMasterAsync(app, client, adminToken);

        // 2. 采购 → 送货(带效期) → 暂收 → IQC合格 → 原料 A(30, 主仓) / B(20, 线边仓) 按供应商批次入库
        var lotA = "SUP-LOT-A01";
        var lotB = "SUP-LOT-B01";
        var produceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var expireDateRaw = produceDate.AddDays(365);

        await PurchaseReceiveIqcAndReceiptAsync(
            app, client, adminToken, fx.SupplierId, fx.MatAId, fx.UomId,
            fx.WhMainId, fx.LocMainId, lotA, 30m, produceDate, expireDateRaw);

        await PurchaseReceiveIqcAndReceiptAsync(
            app, client, adminToken, fx.SupplierId, fx.MatBId, fx.UomId,
            fx.WhLineSideId, fx.LocLineSideId, lotB, 20m, produceDate, expireDateRaw);

        // 3. 工单创建并下达(PlanQty=10) → 齐套检查 → 生产领料(原料 A 20 件到线边仓)
        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", adminToken, new
        {
            materialId = fx.MatPId,
            uomId = fx.UomId,
            planQty = 10m,
            bomId = fx.BomId,
            routingId = fx.RoutingId,
            workCenterId = fx.WorkCenterId,
            lineSideWarehouseId = fx.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;
        var woOp10Id = ReadLong(woData.GetProperty("operations")[0].GetProperty("id"));
        var woMatAId = ReadLong(woData.GetProperty("materials").EnumerateArray().First(m => ReadLong(m.GetProperty("materialId")) == fx.MatAId).GetProperty("id"));
        woData.GetProperty("bomVersion").GetString().Should().Be("V1.0");
        woData.GetProperty("routingVersion").GetString().Should().Be("V1.0");

        var kitData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}/kit-check", adminToken));
        kitData.GetProperty("isAllKitted").GetBoolean().Should().BeTrue();
        kitData.GetProperty("overallKitRate").GetDecimal().Should().Be(1m);

        var issueData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", adminToken, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fx.WhMainId,
            lineSideWarehouseId = fx.WhLineSideId,
            reserveOnCreate = true,
            remark = "E2E领料原料A",
            lines = new[]
            {
                new
                {
                    woMaterialId = woMatAId,
                    materialId = fx.MatAId,
                    warehouseId = fx.WhMainId,
                    locationId = fx.LocMainId,
                    lotNo = lotA,
                    qty = 20m
                }
            }
        }));
        var issueId = ReadLong(issueData.GetProperty("id"));
        var auditedIssue = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", adminToken, new { }));
        auditedIssue.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Audited);

        // 4. 派工 → 开工与完工报工 → 验证自动触发 IPQC 首检单（并判定合格）与自动倒扣原料 B（10 件）
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/dispatch/batch", adminToken, new
        {
            defaultWorkCenterId = fx.WorkCenterId,
            defaultAssigneeUserId = fx.AdminId,
            defaultScheduledDate = "2026-12-03",
            items = new[] { new { woOperationId = woOp10Id, planQty = 10m, priority = 10 } }
        }));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/start", adminToken, new
        {
            workOrderId = woId,
            woOperationId = woOp10Id,
            startQty = 10m
        }));

        var repComplete = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", adminToken, new
        {
            workOrderId = woId,
            woOperationId = woOp10Id,
            goodQty = 10m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 60m
        }));
        var reportId = ReadLong(repComplete.GetProperty("id"));

        // 验证自动触发 IPQC 首检单并判定合格
        var ipqcPaged = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/qms/stage-inspections?stage=IPQC&workOrderId={woId}", adminToken));
        var ipqcItems = ipqcPaged.GetProperty("items").EnumerateArray().ToList();
        ipqcItems.Should().ContainSingle();
        ipqcItems[0].GetProperty("subType").GetString().Should().Be("first");
        ReadLong(ipqcItems[0].GetProperty("reportId")).Should().Be(reportId);
        var ipqcId = ReadLong(ipqcItems[0].GetProperty("id"));
        var ipqcSampleQty = ipqcItems[0].GetProperty("sampleQty").GetDecimal();

        var ipqcJudged = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{ipqcId}/judge", adminToken, new
        {
            result = "pass",
            qualifiedQty = ipqcSampleQty,
            unqualifiedQty = 0m
        }));
        ipqcJudged.GetProperty("result").GetString().Should().Be("pass");

        // 验证自动倒扣原料 B：mes_backflush_log 与线边仓库存扣减
        var bfLogs = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/backflush/logs?workOrderId={woId}", adminToken));
        var bfItems = bfLogs.GetProperty("items").EnumerateArray().ToList();
        bfItems.Should().ContainSingle(l =>
            ReadLong(l.GetProperty("materialId")) == fx.MatBId
            && l.GetProperty("lotNo").GetString() == lotB
            && l.GetProperty("deductedQty").GetDecimal() == 10m
            && !l.GetProperty("isReversed").GetBoolean());

        // 5. FQC 门禁 → 完工入库(10件成品 P，生成批号与条码) → 自动写谱系
        var fgLot = "FG-LOT-E2E-01";
        var crData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", adminToken, new
        {
            workOrderId = woId,
            warehouseId = fx.WhFgId,
            locationId = fx.LocFgId,
            lotNo = fgLot,
            produceDate,
            qty = 10m,
            autoGenerateBarcodes = true
        }));
        var crId = ReadLong(crData.GetProperty("id"));

        // 未做 FQC 审核完工入库 -> 必须被 422 拦截
        var crBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/audit", adminToken, new { }));
        crBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await crBlocked.Content.ReadAsStringAsync());

        // 创建并判定 FQC 合格
        var fqcCreated = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", adminToken, new
        {
            stage = "FQC",
            workOrderId = woId,
            lotNo = fgLot,
            lotQty = 10m
        }));
        var fqcId = ReadLong(fqcCreated.GetProperty("id"));
        var fqcSampleQty = fqcCreated.GetProperty("sampleQty").GetDecimal();
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{fqcId}/judge", adminToken, new
        {
            result = "pass",
            qualifiedQty = fqcSampleQty,
            unqualifiedQty = 0m
        }));

        // FQC 通过后审核完工入库 -> 200 OK
        var crAudited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/audit", adminToken, new
        {
            fqcInspectionId = fqcId,
            fqcPassed = true,
            fqcConclusion = "qualified"
        }));
        crAudited.GetProperty("docStatus").GetInt32().Should().Be(MesCompletionDocStatuses.Audited);
        crAudited.GetProperty("workOrderStatus").GetString().Should().Be(MesWorkOrderStatuses.Completed);
        var fgBarcodes = crAudited.GetProperty("generatedBarcodes").EnumerateArray().ToList();
        fgBarcodes.Should().ContainSingle();
        var fgBarcodeId = ReadLong(fgBarcodes[0].GetProperty("barcodeId"));
        var fgBarcodeCode = fgBarcodes[0].GetProperty("code").GetString()!;

        // 6. 销售订单预留(6件) → 波次与拣货单(PDA 拣货打包) → OQC 门禁 → 销售发货过账
        var soData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", adminToken, new
        {
            partner_id = fx.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhFgId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.MatPId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 6m,
                    unit_price = 100m,
                    amount = 600m,
                    warehouse_id = fx.WhFgId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocFgId.ToString(CultureInfo.InvariantCulture),
                    lot_no = fgLot
                }
            }
        }));
        var soId = ReadLong(soData.GetProperty("id"));
        var soLineId = ReadLong(soData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditDocAsync(client, adminToken, SalesDocTypes.Order, soId);

        // 验证创建了 inv_reservation 预留成品 P 6 件
        var resData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/inventory/reservations?sourcePage={SalesDocTypes.Order}&sourceId={soId}&status=active", adminToken));
        var resList = resData.GetProperty("items").EnumerateArray().ToList();
        resList.Should().ContainSingle();
        resList[0].GetProperty("reservedQty").GetDecimal().Should().Be(6m);

        // 生成波次并释放拣货单
        var waveData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/wms/waves", adminToken, new
        {
            warehouseId = fx.WhFgId,
            groupBy = "manual",
            pickStrategy = "merge",
            orders = new[] { new { sourcePage = SalesDocTypes.Order, sourceId = soId } }
        }));
        var waveId = ReadLong(waveData.GetProperty("id"));
        var waveRel = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/wms/waves/{waveId}/release", adminToken, new { }));
        var pickId = ReadLong(waveRel.GetProperty("pickLists")[0].GetProperty("id"));

        // PDA 拣货 + 复核打包
        var pdaToken = await LoginAsync(client, clientType: "app");
        var pickDetail = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/pda/picking/{pickId}", pdaToken));
        var pickLineId = ReadLong(pickDetail.GetProperty("lines")[0].GetProperty("id"));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pick-line", pdaToken, new
        {
            lineId = pickLineId,
            qty = 6m,
            locationCode = "FG-01",
            barcodeCode = fgBarcodeCode
        }, idempotencyKey: $"e2e-pick-{Guid.NewGuid():N}"));

        var packRes = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/pda/picking/{pickId}/pack", pdaToken, new
        {
            carrier = "顺丰速运",
            trackingNo = "SF-E2E-20261203",
            boxCount = 1,
            weightKg = 18.5m,
            remark = "E2E成品复核打包"
        }, idempotencyKey: $"e2e-pack-{Guid.NewGuid():N}"));
        packRes.GetProperty("data").GetProperty("status").GetString().Should().Be("Packed");

        // 下推销售发货单并绑定发货条码
        var convDlv = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{soId}/convert", adminToken, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = soId, sourceLineId = soLineId, qty = 6m } }
        }));
        var dlvId = ReadLong(convDlv.GetProperty("targetId"));
        var dlvData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/lc/{SalesDocTypes.Delivery}/{dlvId}", adminToken));
        var dlvLineId = ReadLong(dlvData.GetProperty("lines")[0].GetProperty("id"));

        // 扫码校验成品条码并绑定发货条码明细（模拟 PDA 扫码出库绑定）
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/documents/{SalesDocTypes.Delivery}/scan", pdaToken, new
        {
            scanValue = fgBarcodeCode,
            documentId = dlvId,
            lineId = dlvLineId
        }));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new WmsSalDeliveryBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = dlvId,
                    LineId = dlvLineId,
                    Sort = 1,
                    BarcodeId = fgBarcodeId,
                    BarcodeCode = fgBarcodeCode,
                    MaterialId = fx.MatPId,
                    LotNo = fgLot,
                    Qty = 6m,
                    WarehouseId = fx.WhFgId,
                    LocationId = fx.LocFgId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        // 确认发货单；未通过 OQC 时审核必须被 422 拦截
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", adminToken, new { ids = new[] { dlvId }, to = 1 }));
        var dlvBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", adminToken, new { ids = new[] { dlvId }, to = 2 }));
        dlvBlocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await dlvBlocked.Content.ReadAsStringAsync());

        // 创建并判定 OQC 合格 -> 销售发货单审核过账成功
        var oqcCreated = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/qms/stage-inspections", adminToken, new
        {
            stage = "OQC",
            sourcePage = SalesDocTypes.Delivery,
            sourceId = dlvId
        }));
        var oqcId = ReadLong(oqcCreated.GetProperty("id"));
        var oqcSampleQty = oqcCreated.GetProperty("sampleQty").GetDecimal();
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/qms/stage-inspections/{oqcId}/judge", adminToken, new
        {
            result = "pass",
            qualifiedQty = oqcSampleQty,
            unqualifiedQty = 0m
        }));

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", adminToken, new { ids = new[] { dlvId }, to = 2 }));

        // 7. 终极全链对账断言
        // 7a. 调用 IInventoryConsistencyService 执行全租户一致性核对：C-01 ~ C-05 0 异常
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var consistencySvc = scope.ServiceProvider.GetRequiredService<IInventoryConsistencyService>();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

            using (currentTenant.Change(fx.TenantId))
            {
                var summary = await consistencySvc.RunCheckAsync();
                summary.MismatchCount.Should().Be(0, "全链路核对 C-01~C-05 必须 0 异常");
                summary.Results.Should().Contain(r => r.RuleCode == InventoryCheckRules.C05 && r.Status == InventoryCheckStatuses.Pass);
            }

            // 7b. 核对原料 A/B 与成品 P 的 InvBalance 余额与 InvLedger 流水完全守恒
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var balA = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.MatAId && b.WarehouseId == fx.WhMainId && b.LotNo == lotA && !b.IsDeleted)
                    .FirstAsync();
                balA.OnHand.Should().Be(10m); // 30 入库 - 20 领料
                balA.Reserved.Should().Be(0m);
                balA.Available.Should().Be(10m);

                var balB = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.MatBId && b.WarehouseId == fx.WhLineSideId && b.LotNo == lotB && !b.IsDeleted)
                    .FirstAsync();
                balB.OnHand.Should().Be(10m); // 20 入库 - 10 倒扣
                balB.Reserved.Should().Be(0m);
                balB.Available.Should().Be(10m);

                var balP = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fx.TenantId && b.MaterialId == fx.MatPId && b.WarehouseId == fx.WhFgId && b.LotNo == fgLot && !b.IsDeleted)
                    .FirstAsync();
                balP.OnHand.Should().Be(4m); // 10 完工入库 - 6 销售发货
                balP.Reserved.Should().Be(0m);
                balP.Available.Should().Be(4m);

                foreach (var matId in new[] { fx.MatAId, fx.MatBId, fx.MatPId })
                {
                    var ledgers = await db.Queryable<InvLedger>()
                        .Where(l => l.TenantId == fx.TenantId && l.MaterialId == matId && !l.IsDeleted)
                        .ToListAsync();
                    var ledgerNet = ledgers.Sum(l => l.Direction == InventoryDirections.In ? l.Qty : -l.Qty);
                    var balSum = await db.Queryable<InvBalance>()
                        .Where(b => b.TenantId == fx.TenantId && b.MaterialId == matId && !b.IsDeleted)
                        .SumAsync(b => b.OnHand);
                    ledgerNet.Should().Be(balSum);
                }

                var consumedRes = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fx.TenantId && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && !r.IsDeleted)
                    .FirstAsync();
                consumedRes.Status.Should().Be(InventoryReservationStatuses.Consumed);
                consumedRes.ConsumedQty.Should().Be(6m);
                consumedRes.RemainingQty.Should().Be(0m);
            }
        }

        // 7c. 核对工单 WIP 余额已正确结清/平衡
        var wipSummary = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/wip/work-orders/{woId}/summary", adminToken));
        wipSummary.GetProperty("isBalanced").GetBoolean().Should().BeTrue();
        wipSummary.GetProperty("totalWipQty").GetDecimal().Should().Be(0m);

        // 7d. 反向一键追溯：从成品批次直达原料供应商与采购入库批次
        var backward = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/genealogy/backward?materialId={fx.MatPId}&lotNo={fgLot}", adminToken));
        var purSources = backward.GetProperty("purchaseSources").EnumerateArray().ToList();
        purSources.Should().Contain(s => s.GetProperty("supplierName").GetString() == "精密元器件供应商" && s.GetProperty("lotNo").GetString() == lotA);
        purSources.Should().Contain(s => s.GetProperty("supplierName").GetString() == "精密元器件供应商" && s.GetProperty("lotNo").GetString() == lotB);

        // 7e. 正向一键追溯 & 召回报告：从原料批次直达客户销售发货单
        var forward = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/genealogy/forward?materialId={fx.MatAId}&lotNo={lotA}", adminToken));
        forward.GetProperty("shippedDeliveries").EnumerateArray().ToList().Should().ContainSingle(d =>
            d.GetProperty("partnerName").GetString() == "核心整机客户"
            && d.GetProperty("lotNo").GetString() == fgLot
            && d.GetProperty("qty").GetDecimal() == 6m);

        var recall = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/genealogy/recall-report?materialId={fx.MatBId}&lotNo={lotB}", adminToken));
        recall.GetProperty("totalWipQty").GetDecimal().Should().Be(0m);
        recall.GetProperty("totalShippedQty").GetDecimal().Should().Be(6m);
        recall.GetProperty("shippedDeliveries").EnumerateArray().ToList().Should().ContainSingle(d =>
            d.GetProperty("partnerName").GetString() == "核心整机客户"
            && d.GetProperty("lotNo").GetString() == fgLot);
    }

    [Fact]
    public async Task WmsOnlyTenant_WithMesDisabledAndReservationOff_RunsDirectPathWithZeroMesLeakage()
    {
        using var app = new EndToEndAppFactory();
        await app.InitializeAsync();
        using var client = app.CreateClient();

        // 默认租户：EnableMes = false，inv.enable_reservation = false
        var adminToken = await LoginAsync(client);
        var pdaToken = await LoginAsync(client, clientType: "app");

        // 1. 验证 /api/v1/auth/me 与 /api/v1/pda/bootstrap 返回 enableMes == false 且不含 /mes 菜单
        var meData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meData.GetProperty("enableMes").GetBoolean().Should().BeFalse();
        meData.GetProperty("menus").GetRawText().Should().NotContain("/mes");

        var pdaBoot = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, "/api/v1/pda/bootstrap", pdaToken));
        pdaBoot.GetProperty("enableMes").GetBoolean().Should().BeFalse();

        // 2. 验证所有 MES 接口 & 低代码 md_bom 返回 403 Forbidden
        var blockedRequests = new (HttpMethod Method, string Url, object? Body, string? IdempKey)[]
        {
            (HttpMethod.Get, "/api/v1/mes/work-orders", null, null),
            (HttpMethod.Get, "/api/v1/mes/work-centers", null, null),
            (HttpMethod.Get, "/api/v1/mes/materials/issues", null, null),
            (HttpMethod.Get, "/api/v1/mes/completions", null, null),
            (HttpMethod.Get, "/api/v1/mes/equipment", null, null),
            (HttpMethod.Post, "/api/v1/pda/mes/andon/call", new { callType = "equipment", workCenterId = 1 }, $"andon-403-{Guid.NewGuid():N}"),
            (HttpMethod.Get, "/api/v1/lc/md_bom/meta", null, null),
            (HttpMethod.Post, "/api/v1/lc/md_bom/page", new { page = 1, pageSize = 10 }, null)
        };

        foreach (var (method, url, body, idempKey) in blockedRequests)
        {
            var res = await client.SendAsync(Authorized(method, url, pdaToken, body, idempKey));
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {url} must return 403 when EnableMes=false");
        }

        // 3. 准备基础 WMS 主数据，走一期简化直入直出路径（采购入库 -> 销售发货），不产生 inv_reservation
        long tenantId, uomId, supplierId, customerId, whId, locId, matId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
                tenant.EnableMes.Should().BeFalse();
                tenantId = tenant.Id;
                var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
                var orgId = admin.OrgId;

                var uom = new MdUom { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"PCS-W-{Guid.NewGuid():N}"[..12], Name = "件", Precision = 2, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var supplier = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"SUP-W-{Guid.NewGuid():N}"[..12], Name = "WMS直采供应商", IsSupplier = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var customer = new MdPartner { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"CUS-W-{Guid.NewGuid():N}"[..12], Name = "WMS直销客户", IsCustomer = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                var wh = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-W-{Guid.NewGuid():N}"[..12], Name = "WMS标准仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(uom).ExecuteCommandAsync();
                await db.Insertable(new[] { supplier, customer }).ExecuteCommandAsync();
                await db.Insertable(wh).ExecuteCommandAsync();

                var loc = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = wh.Id, Code = "W-01", Name = "标准货位", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
                await db.Insertable(loc).ExecuteCommandAsync();

                var mat = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Code = $"MAT-W-{Guid.NewGuid():N}"[..12],
                    Name = "免检标准商品",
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
                await db.Insertable(mat).ExecuteCommandAsync();

                uomId = uom.Id;
                supplierId = supplier.Id;
                customerId = customer.Id;
                whId = wh.Id;
                locId = loc.Id;
                matId = mat.Id;
            }
        }

        // 直入：采购入库 25 件
        var purReceiptId = await CreateDocAsync(client, adminToken, PurchaseDocTypes.Receipt, new
        {
            partner_id = supplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            receipt_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = matId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    qty = 25m,
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = locId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditDocAsync(client, adminToken, PurchaseDocTypes.Receipt, purReceiptId);

        // 销售订单 15 件（预留关闭 -> 不生成 inv_reservation）
        var salOrderData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", adminToken, new
        {
            partner_id = customerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = matId.ToString(CultureInfo.InvariantCulture),
                    uom_id = uomId.ToString(CultureInfo.InvariantCulture),
                    qty = 15m,
                    warehouse_id = whId.ToString(CultureInfo.InvariantCulture),
                    location_id = locId.ToString(CultureInfo.InvariantCulture)
                }
            }
        }));
        var salOrderId = ReadLong(salOrderData.GetProperty("id"));
        var salOrderLineId = ReadLong(salOrderData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditDocAsync(client, adminToken, SalesDocTypes.Order, salOrderId);

        var resData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/inventory/reservations?materialId={matId}", adminToken));
        resData.GetProperty("items").GetArrayLength().Should().Be(0);

        // 销售发货 15 件（直出过账，不走 MES/预留/OQC 阻断）
        var convDlv = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/{salOrderId}/convert", adminToken, new
        {
            transitionRule = "sal_order_to_delivery",
            selectedLines = new[] { new { sourceId = salOrderId, sourceLineId = salOrderLineId, qty = 15m } }
        }));
        var dlvId = ReadLong(convDlv.GetProperty("targetId"));
        await ConfirmAndAuditDocAsync(client, adminToken, SalesDocTypes.Delivery, dlvId);

        // 核对库存剩余 10 件且一致性核对 0 异常
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var consistencySvc = scope.ServiceProvider.GetRequiredService<IInventoryConsistencyService>();

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && b.MaterialId == matId && !b.IsDeleted)
                    .FirstAsync();
                bal.OnHand.Should().Be(10m);
                bal.Reserved.Should().Be(0m);
                bal.Available.Should().Be(10m);

                var resCount = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == tenantId && !r.IsDeleted)
                    .CountAsync();
                resCount.Should().Be(0);
            }

            using (currentTenant.Change(tenantId))
            {
                var summary = await consistencySvc.RunCheckAsync();
                summary.MismatchCount.Should().Be(0);
            }
        }
    }
}
