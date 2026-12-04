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
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Pda;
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
/// 复测 20261203-8 后端集成回归测试：
/// 1) #143：PDA 采购待办与详情实时剩余数量纳入采购退货与 IQC 不合格拒收释放量，与服务端完全一致；
/// 2) #144：非批次（Item）物料可用库存查询支持无批号库存，工单用料明细分发 ControlType；
/// 3) #145：库存不足及采购/销售超限报错均明确包含具体物料编码与名称。
/// </summary>
public sealed class FieldRetest8Tests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class Retest8AppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public Retest8AppFactory()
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

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == true)
                    .Where(t => t.Code == "default" && !t.IsDeleted)
                    .ExecuteCommandAsync();
            }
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
        long UomId,
        long WhId,
        long LocId,
        long SupplierId,
        long ItemMatId,
        string ItemMatCode,
        string ItemMatName,
        long StrictItemMatId,
        long LotMatId,
        string LotMatCode,
        string LotMatName);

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
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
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
            idempotencyKey: $"r8-create-{pageCode}-{Guid.NewGuid():N}"));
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
            idempotencyKey: $"r8-confirm-{pageCode}-{id}-{Guid.NewGuid():N}"));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, await cRes.Content.ReadAsStringAsync());

        var aRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{pageCode}/status",
            token,
            new { ids = new[] { id }, to = 2 },
            idempotencyKey: $"r8-audit-{pageCode}-{id}-{Guid.NewGuid():N}"));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, await aRes.Content.ReadAsStringAsync());
    }

    private static async Task<MasterFixture> SeedMasterAsync(Retest8AppFactory app)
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
                Code = $"PCS8-{suffix}",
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
                Code = $"WH-R8-{suffix}",
                Name = "复测八主仓",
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
                Code = $"LOC-R8-{suffix}",
                Name = "A01货位",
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
                Code = $"SUP-R8-{suffix}",
                Name = "复测八供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            var itemCode = $"MAT-R8-ITEM-{suffix}";
            var itemName = $"非批次铜螺母-{suffix}";
            var itemMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = itemCode,
                Name = itemName,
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

            var strictItemMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"MAT-R8-ST-{suffix}",
                Name = $"严检外购件-{suffix}",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                InspectMode = MaterialInspectModes.Strict,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            var lotCode = $"MAT-R8-LOT-{suffix}";
            var lotName = $"批次精密轴-{suffix}";
            var lotMat = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = lotCode,
                Name = lotName,
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                InspectMode = MaterialInspectModes.Exempt,
                StockUomId = uom.Id,
                PurchaseUomId = uom.Id,
                DefaultWarehouseId = wh.Id,
                DefaultLocationId = loc.Id,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            await db.Insertable(uom).ExecuteCommandAsync();
            await db.Insertable(wh).ExecuteCommandAsync();
            await db.Insertable(loc).ExecuteCommandAsync();
            await db.Insertable(sup).ExecuteCommandAsync();
            await db.Insertable(new[] { itemMat, strictItemMat, lotMat }).ExecuteCommandAsync();

            return new MasterFixture(
                tenant.Id,
                admin.OrgId,
                uom.Id,
                wh.Id,
                loc.Id,
                sup.Id,
                itemMat.Id,
                itemCode,
                itemName,
                strictItemMat.Id,
                lotMat.Id,
                lotCode,
                lotName);
        }
    }

    private static async Task SeedStockAsync(
        Retest8AppFactory app,
        long tenantId,
        long materialId,
        long warehouseId,
        long locationId,
        decimal qty,
        string? lotNo = null)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
        var kernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
        await kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"r8-seed:{Guid.NewGuid():N}",
            SourcePage = "opening_stock",
            SourceId = SnowFlakeSingle.Instance.NextId(),
            SourceNo = "INIT-R8",
            Action = "audit",
            OccurredAt = DateTime.UtcNow,
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(materialId, warehouseId, locationId, lotNo),
                    qty,
                    InventoryChangeTypes.OpeningInbound)
            ]
        });
    }

    [Fact]
    public async Task Defect143_PdaPurchaseTodosAndDetail_ShouldIncludeRejectionAndReturnReleasedRemaining()
    {
        using var app = new Retest8AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 创建并审核 PO（qty = 10）
        var (poId, poData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.StrictItemMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var poLineId = ReadLong(poData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, poId);

        // 2. 暂收 8 -> IQC 合格 5 / 不合格 3（释放 3，PO 剩余=5）
        var convRcv = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Order}/{poId}/convert", token, new
        {
            transitionRule = "pur_order_to_receive",
            selectedLines = new[] { new { sourceId = poId, sourceLineId = poLineId, qty = 8m } }
        }));
        convRcv.StatusCode.Should().Be(HttpStatusCode.OK, await convRcv.Content.ReadAsStringAsync());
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
            defect_desc = "3件外观划伤拒收",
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
                    material_id = fx.StrictItemMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 8m,
                    inspect_qty = 8m,
                    recheck_count = 0,
                    qualified_qty = 5m,
                    unqualified_qty = 3m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture),
                    defect_desc = "3件外观划伤拒收"
                }
            }
        }));
        updIqcRes.StatusCode.Should().Be(HttpStatusCode.OK, await updIqcRes.Content.ReadAsStringAsync());
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Iqc, iqcId);

        // 3. 合格 5 入库 -> 采购退货 2 -> 净入库 3，服务端 PO 可收余量应为 10 - 3 = 7（而非 10 - 8 = 2！）
        var convRcp = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Iqc}/{iqcId}/convert", token, new
        {
            transitionRule = "pur_iqc_to_receipt",
            selectedLines = new[] { new { sourceId = iqcId, sourceLineId = iqcLineId, qty = 5m } }
        }));
        convRcp.StatusCode.Should().Be(HttpStatusCode.OK, await convRcp.Content.ReadAsStringAsync());
        var rcpId = ReadLong((await convRcp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Receipt, rcpId);
        var rcpLineId = ReadLong((await GetDocAsync(client, token, PurchaseDocTypes.Receipt, rcpId)).GetProperty("lines")[0].GetProperty("id"));

        var convRet = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receipt}/{rcpId}/convert", token, new
        {
            transitionRule = "pur_receipt_to_return",
            selectedLines = new[] { new { sourceId = rcpId, sourceLineId = rcpLineId, qty = 2m } }
        }));
        convRet.StatusCode.Should().Be(HttpStatusCode.OK, await convRet.Content.ReadAsStringAsync());
        var retId = ReadLong((await convRet.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("targetId"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Return, retId);

        // 对照服务端 Transition pull-candidates 余量 = 7
        var pullRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{PurchaseDocTypes.Receive}/pull-candidates", token, new
        {
            ruleCode = "pur_order_to_receive"
        }));
        pullRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var pullItems = JsonSerializer.Deserialize<JsonElement>(await pullRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        pullItems.Single(x => ReadLong(x.GetProperty("sourceId")) == poId && ReadLong(x.GetProperty("sourceLineId")) == poLineId)
            .GetProperty("effectiveRemaining").GetDecimal().Should().Be(7m);

        // 验证 PDA 待办列表 (pur_order/todos)
        var orderTodoRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/{PurchaseDocTypes.Order}/todos", token));
        orderTodoRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var orderTodos = JsonSerializer.Deserialize<JsonElement>(await orderTodoRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        var poTodo = orderTodos.Single(x => ReadLong(x.GetProperty("id")) == poId);
        poTodo.GetProperty("remainingQty").GetDecimal().Should().Be(7m);
        poTodo.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(7m);

        // 验证 PDA 单据详情 (documents/pur_order/{poId})
        var poDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/{PurchaseDocTypes.Order}/{poId}", token));
        poDetailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var poDetail = JsonSerializer.Deserialize<JsonElement>(await poDetailRes.Content.ReadAsStringAsync(), JsonOptions).GetProperty("data");
        poDetail.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(7m);

        // 验证 PDA 收货待办拉单候选 (pur_receive/todos)
        var rcvTodoRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/pda/documents/{PurchaseDocTypes.Receive}/todos", token));
        rcvTodoRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var rcvTodos = JsonSerializer.Deserialize<JsonElement>(await rcvTodoRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        var poPullTodo = rcvTodos.Single(x => ReadLong(x.GetProperty("id")) == poId && x.GetProperty("docType").GetString() == PurchaseDocTypes.Order);
        poPullTodo.GetProperty("remainingQty").GetDecimal().Should().Be(7m);
        poPullTodo.GetProperty("lines")[0].GetProperty("remainingQty").GetDecimal().Should().Be(7m);
    }

    [Fact]
    public async Task Defect144_AvailableLots_ShouldReturnUnbatchedStockForItemMaterial_AndExposeControlTypeOnWorkOrder()
    {
        using var app = new Retest8AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 非批次物料（Item）入库 143（LotNo=""）；批次物料入库无批号 10 + 批次 LOT-X 20
        await SeedStockAsync(app, fx.TenantId, fx.ItemMatId, fx.WhId, fx.LocId, 143m, lotNo: null);
        await SeedStockAsync(app, fx.TenantId, fx.LotMatId, fx.WhId, fx.LocId, 10m, lotNo: null);
        await SeedStockAsync(app, fx.TenantId, fx.LotMatId, fx.WhId, fx.LocId, 20m, lotNo: "LOT-X");

        // 2. Item 物料调用 available-lots 应返回在库 143（lotNo == ""）
        var itemLotsRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.ItemMatId}&warehouseId={fx.WhId}",
            token));
        var itemLotsRaw = await itemLotsRes.Content.ReadAsStringAsync();
        itemLotsRes.StatusCode.Should().Be(HttpStatusCode.OK, itemLotsRaw);
        var itemLots = JsonSerializer.Deserialize<JsonElement>(itemLotsRaw, JsonOptions).GetProperty("data").EnumerateArray().ToList();
        itemLots.Should().ContainSingle();
        itemLots[0].GetProperty("available").GetDecimal().Should().Be(143m);
        itemLots[0].GetProperty("lotNo").GetString().Should().BeEmpty();
        itemLots[0].GetProperty("warehouseId").GetString().Should().Be(fx.WhId.ToString(CultureInfo.InvariantCulture));

        // 3. Lot 物料仍只返回非空批号 LOT-X，不返回空批号记录
        var lotLotsRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            $"/api/v1/pda/inventory/available-lots?materialId={fx.LotMatId}&warehouseId={fx.WhId}",
            token));
        lotLotsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var lotLots = JsonSerializer.Deserialize<JsonElement>(await lotLotsRes.Content.ReadAsStringAsync(), JsonOptions)
            .GetProperty("data").EnumerateArray().ToList();
        lotLots.Should().ContainSingle();
        lotLots[0].GetProperty("lotNo").GetString().Should().Be("LOT-X");

        // 4. 创建含 Item 与 Lot 用料的工单并验证详情 materials[].controlType 透传
        long woId;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var fg = new MdMaterial
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    Code = $"FG-R8-{Guid.NewGuid():N}"[..12],
                    Name = "复测八成品",
                    Source = MaterialSources.SelfMade,
                    ControlType = MaterialControlTypes.Item,
                    InspectMode = MaterialInspectModes.Exempt,
                    StockUomId = fx.UomId,
                    DefaultWarehouseId = fx.WhId,
                    DefaultLocationId = fx.LocId,
                    Status = MasterDataStatus.Enabled,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(fg).ExecuteCommandAsync();

                var wo = new MesWorkOrder
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    WoNo = $"WO-R8-{Guid.NewGuid():N}"[..14],
                    MaterialId = fg.Id,
                    UomId = fx.UomId,
                    PlanQty = 5m,
                    LineSideWarehouseId = fx.WhId,
                    Status = MesWorkOrderStatuses.Released,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(wo).ExecuteCommandAsync();
                woId = wo.Id;

                await db.Insertable(new[]
                {
                    new MesWorkOrderMaterial
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        WorkOrderId = wo.Id,
                        LineNo = 1,
                        MaterialId = fx.ItemMatId,
                        UomId = fx.UomId,
                        UnitQty = 2m,
                        RequiredQty = 10m,
                        IssueMode = "pick",
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    },
                    new MesWorkOrderMaterial
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = fx.TenantId,
                        WorkOrderId = wo.Id,
                        LineNo = 2,
                        MaterialId = fx.LotMatId,
                        UomId = fx.UomId,
                        UnitQty = 1m,
                        RequiredQty = 5m,
                        IssueMode = "pick",
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    }
                }).ExecuteCommandAsync();
            }
        }

        var woRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woId}", token));
        var woRaw = await woRes.Content.ReadAsStringAsync();
        woRes.StatusCode.Should().Be(HttpStatusCode.OK, woRaw);
        var woMats = JsonSerializer.Deserialize<JsonElement>(woRaw, JsonOptions)
            .GetProperty("data").GetProperty("materials").EnumerateArray().ToList();
        woMats.Single(x => ReadLong(x.GetProperty("materialId")) == fx.ItemMatId).GetProperty("controlType").GetString().Should().Be("item");
        woMats.Single(x => ReadLong(x.GetProperty("materialId")) == fx.LotMatId).GetProperty("controlType").GetString().Should().Be("lot");
    }

    [Fact]
    public async Task Defect145_StockShortageAndOverLimitErrors_ShouldIncludeMaterialCodeAndName()
    {
        using var app = new Retest8AppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAsync(app);
        using var client = app.CreateClient();
        var token = await LoginAdminAsync(client);

        // 1. 出库库存不足（可用 2，申请 5）-> 报错必须含物料编码和名称
        await SeedStockAsync(app, fx.TenantId, fx.ItemMatId, fx.WhId, fx.LocId, 2m, lotNo: null);
        var shortOutRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/{OtherScrapDocTypes.OthOut}/submit",
            token,
            new
            {
                warehouseId = fx.WhId.ToString(CultureInfo.InvariantCulture),
                noSource = true,
                submitAndExecute = true,
                extraFields = new { biz_reason = "测试出库不足报错带物料" },
                lines = new[]
                {
                    new
                    {
                        materialId = fx.ItemMatId.ToString(CultureInfo.InvariantCulture),
                        uomId = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        warehouseId = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        locationId = fx.LocId.ToString(CultureInfo.InvariantCulture),
                        qty = 5m
                    }
                }
            },
            idempotencyKey: $"r8-short-out-{Guid.NewGuid():N}"));
        var shortOutRaw = await shortOutRes.Content.ReadAsStringAsync();
        shortOutRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, shortOutRaw);
        var shortOutMsg = ReadErrorMessage(shortOutRaw);
        shortOutMsg.Should().Contain(fx.ItemMatCode);
        shortOutMsg.Should().Contain(fx.ItemMatName);
        shortOutMsg.Should().Contain("可用不足");

        // 2. 采购超收（PO=5，尝试入 6）-> 报错必须含物料编码与名称
        var (poId, poData) = await CreateDocAsync(client, token, PurchaseDocTypes.Order, new
        {
            partner_id = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fx.ItemMatId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 5m,
                    warehouse_id = fx.WhId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.LocId.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        var poLineId = ReadLong(poData.GetProperty("lines")[0].GetProperty("id"));
        await ConfirmAndAuditAsync(client, token, PurchaseDocTypes.Order, poId);

        var overRcpRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/pda/documents/{PurchaseDocTypes.Receipt}/submit",
            token,
            new
            {
                sourceDocNo = poData.GetProperty("doc_no").GetString(),
                partnerId = fx.SupplierId.ToString(CultureInfo.InvariantCulture),
                warehouseId = fx.WhId.ToString(CultureInfo.InvariantCulture),
                submitAndExecute = true,
                lines = new[]
                {
                    new
                    {
                        materialId = fx.ItemMatId.ToString(CultureInfo.InvariantCulture),
                        uomId = fx.UomId.ToString(CultureInfo.InvariantCulture),
                        warehouseId = fx.WhId.ToString(CultureInfo.InvariantCulture),
                        locationId = fx.LocId.ToString(CultureInfo.InvariantCulture),
                        sourcePage = PurchaseDocTypes.Order,
                        sourceId = poId.ToString(CultureInfo.InvariantCulture),
                        sourceLineId = poLineId.ToString(CultureInfo.InvariantCulture),
                        qty = 6m
                    }
                }
            },
            idempotencyKey: $"r8-over-rcp-{Guid.NewGuid():N}"));
        var overRcpRaw = await overRcpRes.Content.ReadAsStringAsync();
        overRcpRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, overRcpRaw);
        var overRcpMsg = ReadErrorMessage(overRcpRaw);
        overRcpMsg.Should().Contain(fx.ItemMatCode);
        overRcpMsg.Should().Contain(fx.ItemMatName);
        overRcpMsg.Should().Contain("超出采购订单");
    }
}
