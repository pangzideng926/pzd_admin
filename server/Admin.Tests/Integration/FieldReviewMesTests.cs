using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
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
/// 现场评审 MES 缺陷与需求回归测试：
/// #106 领料反审校验已报工消耗/下游完工入库；
/// #119 MES 逆向操作拦截明确指明下游单号；
/// #126 工单关闭后支持重开；
/// #131 工单列表与详情展示已入库数量（receiptedQty）；
/// #124 销售订单下推工单完工入库后自动创建与反审释放库存预留。
/// </summary>
public sealed class FieldReviewMesTests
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

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private sealed record TestFixture(
        long TenantId,
        long OrgId,
        long AdminId,
        long UomId,
        long CustomerId,
        long WhMainId,
        long LocMainId,
        long WhLineSideId,
        long LocLineSideId,
        long WhFgId,
        long LocFgId,
        long WorkCenterId,
        long Op1Id,
        long FgMaterialId,
        long RmPickId,
        long RmBackflushId,
        long BomId,
        long RoutingId);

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
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions)
            .GetProperty("data")
            .GetProperty("accessToken")
            .GetString()!;
    }

    private static string ReadErrorMessage(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.TryGetProperty("message", out var msg)
            ? (msg.GetString() ?? rawJson)
            : rawJson;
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

    private static async Task<TestFixture> SeedBaseFixtureAsync(
        FieldReviewAppFactory app,
        decimal rmPickQty = 200m,
        decimal rmBackflushQty = 200m,
        decimal pickScrapRate = 0m,
        decimal backflushUnitQty = 1m,
        decimal backflushScrapRate = 0m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var postingKernel = scope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            var tenantId = tenant.Id;
            var admin = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            var orgId = admin.OrgId;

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
            await db.Insertable(uom).ExecuteCommandAsync();

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..12],
                Name = "测试客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(customer).ExecuteCommandAsync();

            var whMain = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-M-{Guid.NewGuid():N}"[..12], Name = "主原料仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whLine = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-L-{Guid.NewGuid():N}"[..12], Name = "产线边仓", Type = WarehouseTypes.Lineside, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var whFg = new MdWarehouse { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, Code = $"WH-F-{Guid.NewGuid():N}"[..12], Name = "成品仓", Type = WarehouseTypes.Normal, LocationRequired = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { whMain, whLine, whFg }).ExecuteCommandAsync();

            var locMain = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whMain.Id, Code = "M-01", Name = "主仓位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locLine = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whLine.Id, Code = "L-01", Name = "线边位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            var locFg = new MdLocation { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = orgId, WarehouseId = whFg.Id, Code = "F-01", Name = "成品位01", IsDefault = true, Status = MasterDataStatus.Enabled, CreatedAt = now, UpdatedAt = now };
            await db.Insertable(new[] { locMain, locLine, locFg }).ExecuteCommandAsync();

            var wc = new MesWorkCenter
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"WC-{Guid.NewGuid():N}"[..10],
                Name = "总装线",
                CenterType = WorkCenterTypes.Line,
                WarehouseId = whLine.Id,
                LocationId = locLine.Id,
                DailyCapacityHours = 16m,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wc).ExecuteCommandAsync();

            var op1 = new MdOperation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"OP-{Guid.NewGuid():N}"[..10],
                Name = "装配工序",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(op1).ExecuteCommandAsync();

            var fg = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"FG-{Guid.NewGuid():N}"[..12],
                Name = "产成品A",
                Source = MaterialSources.SelfMade,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = whFg.Id,
                DefaultLocationId = locFg.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var rmPick = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RM-P-{Guid.NewGuid():N}"[..12],
                Name = "领料子件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = whMain.Id,
                DefaultLocationId = locMain.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var rmBf = new MdMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RM-B-{Guid.NewGuid():N}"[..12],
                Name = "倒扣子件",
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Lot,
                StockUomId = uom.Id,
                DefaultWarehouseId = whLine.Id,
                DefaultLocationId = locLine.Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { fg, rmPick, rmBf }).ExecuteCommandAsync();

            var bom = new MdBom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                ParentMaterialId = fg.Id,
                BomVersion = "V1.0",
                IsDefault = true,
                DocStatus = MesMasterDocStatus.Audited,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(bom).ExecuteCommandAsync();

            var bomLine1 = new MdBomLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                HeaderId = bom.Id,
                ChildMaterialId = rmPick.Id,
                Qty = 1m,
                UomId = uom.Id,
                ScrapRate = pickScrapRate,
                IssueMode = BomIssueModes.Pick,
                Sort = 10,
                CreatedAt = now,
                UpdatedAt = now
            };
            var bomLine2 = new MdBomLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                HeaderId = bom.Id,
                ChildMaterialId = rmBf.Id,
                Qty = backflushUnitQty,
                UomId = uom.Id,
                ScrapRate = backflushScrapRate,
                IssueMode = BomIssueModes.Backflush,
                Sort = 20,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new[] { bomLine1, bomLine2 }).ExecuteCommandAsync();

            var routing = new MdRouting
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"RT-{Guid.NewGuid():N}"[..10],
                Name = "标准路线",
                MaterialId = fg.Id,
                RoutingVersion = "V1.0",
                IsDefault = true,
                DocStatus = MesMasterDocStatus.Audited,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(routing).ExecuteCommandAsync();

            var step = new MdRoutingStep
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                HeaderId = routing.Id,
                Seq = 10,
                Sort = 10,
                OperationId = op1.Id,
                WorkCenterId = wc.Id,
                IsReport = true,
                IsInspect = false,
                QcCheckpointType = QcCheckpointTypes.None,
                SetupMinutes = 5m,
                RunMinutes = 2m,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(step).ExecuteCommandAsync();

            using (currentTenant.Change(tenantId))
            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"field-review-init-{Guid.NewGuid():N}",
                SourcePage = "opening_stock",
                SourceId = 1,
                SourceNo = "OP-INIT",
                Action = "audit",
                SeqNo = 1,
                OccurredAt = now,
                Commands =
                [
                    PostingCommand.In(
                        new InventoryDimensionKey(rmPick.Id, whMain.Id, locMain.Id, "LOT-PICK-01"),
                        rmPickQty,
                        InventoryChangeTypes.OpeningInbound),
                    PostingCommand.In(
                        new InventoryDimensionKey(rmBf.Id, whLine.Id, locLine.Id, "LOT-BF-01"),
                        rmBackflushQty,
                        InventoryChangeTypes.OpeningInbound)
                ]
            });

            return new TestFixture(
                tenantId,
                orgId,
                admin.Id,
                uom.Id,
                customer.Id,
                whMain.Id,
                locMain.Id,
                whLine.Id,
                locLine.Id,
                whFg.Id,
                locFg.Id,
                wc.Id,
                op1.Id,
                fg.Id,
                rmPick.Id,
                rmBf.Id,
                bom.Id,
                routing.Id);
        }
    }

    [Fact]
    public async Task UnauditIssue_ShouldBlockWithReportOrCompletionDocNos_WhenConsumedByReportOrReceipt_Issue106()
    {
        await using var app = new FieldReviewAppFactory();
        await app.SetTenantMesEnabledAsync(true);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateFqcEnabled, "false");
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateIpqcEnabled, "false");

        var fix = await SeedBaseFixtureAsync(app);

        // 创建并下达工单（计划 10 件）
        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fix.FgMaterialId,
            planQty = 10m,
            bomId = fix.BomId,
            routingId = fix.RoutingId,
            workCenterId = fix.WorkCenterId,
            lineSideWarehouseId = fix.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        var opId = ReadLong(woData.GetProperty("operations")[0].GetProperty("id"));
        var pickWoMatId = ReadLong(woData.GetProperty("materials")[0].GetProperty("id"));
        var pickMatCode = woData.GetProperty("materials")[0].GetProperty("materialCode").GetString()!;

        // 领料 10 件并审核
        var issueData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/materials/issues", token, new
        {
            issueType = "issue",
            workOrderId = woId,
            warehouseId = fix.WhMainId,
            lineSideWarehouseId = fix.WhLineSideId,
            lines = new[]
            {
                new
                {
                    woMaterialId = pickWoMatId,
                    materialId = fix.RmPickId,
                    uomId = fix.UomId,
                    warehouseId = fix.WhMainId,
                    locationId = fix.LocMainId,
                    lotNo = "LOT-PICK-01",
                    qty = 10m
                }
            }
        }));
        var issueId = ReadLong(issueData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/audit", token, new { }));

        // 报工 6 件（不生成完工入库）
        var reportData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = opId,
            goodQty = 6m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 10m
        }));
        var reportId = ReadLong(reportData.GetProperty("id"));
        var reportNo = reportData.GetProperty("reportNo").GetString()!;

        // 尝试反审领料单 -> 应被 422 拦截，且提示关联报工单号与子件编码，杜绝零领料已报工
        var unauditAfterReportRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/unaudit", token));
        var unauditAfterReportRaw = await unauditAfterReportRes.Content.ReadAsStringAsync();
        unauditAfterReportRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, unauditAfterReportRaw);
        ReadErrorMessage(unauditAfterReportRaw).Should().Contain(reportNo).And.Contain(pickMatCode);

        // 先生成并审核完工入库单（6 件） -> 再次反审领料单应提示下游完工入库单号 CR-...
        var crData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "CR-LOT-106",
            qty = 6m
        }));
        var crId = ReadLong(crData.GetProperty("id"));
        var crNo = crData.GetProperty("receiptNo").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/audit", token, new { }));

        var unauditAfterCrRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/unaudit", token));
        var unauditAfterCrRaw = await unauditAfterCrRes.Content.ReadAsStringAsync();
        unauditAfterCrRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, unauditAfterCrRaw);
        ReadErrorMessage(unauditAfterCrRaw).Should().Contain(crNo);

        // 依次反审完工入库单 -> 冲回报工 -> 反审领料单应成功
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/unaudit", token));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{reportId}/reverse", token, new { reason = "回退重做" }));
        var unauditOk = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/materials/issues/{issueId}/unaudit", token));
        unauditOk.GetProperty("docStatus").GetInt32().Should().Be(MesMaterialDocStatuses.Draft);
    }

    [Fact]
    public async Task ReverseReportAndUnauditCompletion_ShouldPointOutDownstreamDocNos_Issue119()
    {
        await using var app = new FieldReviewAppFactory();
        await app.SetTenantMesEnabledAsync(true);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateFqcEnabled, "false");
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateIpqcEnabled, "false");
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateOqcEnabled, "false");
        await SetGlobalParamAsync(client, token, InventoryParamKeys.EnableReservation, "false");

        var fix = await SeedBaseFixtureAsync(app, backflushUnitQty: 1.2m, backflushScrapRate: 0.05m);

        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fix.FgMaterialId,
            planQty = 10m,
            bomId = fix.BomId,
            routingId = fix.RoutingId,
            workCenterId = fix.WorkCenterId,
            lineSideWarehouseId = fix.WhLineSideId,
            releaseImmediately = true
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        var woNo = woData.GetProperty("woNo").GetString()!;
        var opId = ReadLong(woData.GetProperty("operations")[0].GetProperty("id"));

        // 报工 10 件（触发倒扣 1.2 * 1.05 * 10 = 12.6）
        var reportData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woId,
            woOperationId = opId,
            goodQty = 10m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 15m
        }));
        var reportId = ReadLong(reportData.GetProperty("id"));

        // 完工入库 10 件并审核（消耗掉 12.6 WIP）
        var crData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "LOT-FG-119",
            qty = 10m
        }));
        var crId = ReadLong(crData.GetProperty("id"));
        var crNo = crData.GetProperty("receiptNo").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/audit", token, new { }));

        // 1) 未反审 CR 时直接冲回报工 -> 应明确提示存在已审核完工入库单 CR-...，不得暴露 -12.6 负 WIP 错误
        var revReportRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{reportId}/reverse", token, new { reason = "测试拦截" }));
        var revReportRaw = await revReportRes.Content.ReadAsStringAsync();
        revReportRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, revReportRaw);
        ReadErrorMessage(revReportRaw).Should().Contain(woNo).And.Contain(crNo).And.Contain("请先反审核完工入库单后再冲回报工");
        ReadErrorMessage(revReportRaw).Should().NotContain("-12.6");

        // 2) 创建无来源销售发货单引用该批次出库 4 件并审核，使可用库存仅剩 6 < 10
        var sdData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}", token, new
        {
            partner_id = fix.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fix.WhFgId.ToString(CultureInfo.InvariantCulture),
            no_source = true,
            delivery_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fix.FgMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fix.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fix.WhFgId.ToString(CultureInfo.InvariantCulture),
                    location_id = fix.LocFgId.ToString(CultureInfo.InvariantCulture),
                    lot_no = "LOT-FG-119",
                    qty = 4m,
                    unit_price = 100m,
                    amount = 400m
                }
            }
        }));
        var sdId = ReadLong(sdData.GetProperty("id"));
        var sdNo = sdData.GetProperty("doc_no").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { sdId }, to = 1 }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { sdId }, to = 2 }));

        // 尝试反审完工入库单 -> 应明确提示被下游发货单 SD-... 出库占用及当前可用库存 6 不足
        var unauditCrRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/unaudit", token));
        var unauditCrRaw = await unauditCrRes.Content.ReadAsStringAsync();
        unauditCrRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, unauditCrRaw);
        ReadErrorMessage(unauditCrRaw).Should().Contain(crNo).And.Contain("LOT-FG-119").And.Contain(sdNo).And.Contain("6");

        // 反审发货单后再反审完工入库单与冲回报工均应成功
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Delivery}/status", token, new { ids = new[] { sdId }, to = 1 }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{crId}/unaudit", token));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/reports/{reportId}/reverse", token, new { reason = "正常冲回" }));
    }

    [Fact]
    public async Task ReopenWorkOrderAndReceiptedQty_ShouldWorkAcrossLifecycle_Issue126And131()
    {
        await using var app = new FieldReviewAppFactory();
        await app.SetTenantMesEnabledAsync(true);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateFqcEnabled, "false");
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateIpqcEnabled, "false");

        var fix = await SeedBaseFixtureAsync(app);

        // 工单 A：未发生报工/领料即关闭 -> 重开应恢复为 Released
        var woAData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders", token, new
        {
            materialId = fix.FgMaterialId,
            planQty = 10m,
            bomId = fix.BomId,
            routingId = fix.RoutingId,
            workCenterId = fix.WorkCenterId,
            lineSideWarehouseId = fix.WhLineSideId,
            releaseImmediately = true
        }));
        var woAId = ReadLong(woAData.GetProperty("id"));

        // 未关闭工单禁止重开（422）
        var badReopenRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/reopen", token));
        badReopenRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/close", token));
        var reopenedA = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/reopen", token));
        reopenedA.GetProperty("status").GetString().Should().Be("Released");
        reopenedA.GetProperty("closedAt").ValueKind.Should().Be(JsonValueKind.Null);

        // 报工 8 件 + 完工入库已审 5 件 + 草稿 3 件（草稿不应计入已入库）
        var opAId = ReadLong(reopenedA.GetProperty("operations")[0].GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woAId,
            woOperationId = opAId,
            goodQty = 8m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 10m
        }));
        var crAudited = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woAId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "LOT-131-A",
            qty = 5m
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{ReadLong(crAudited.GetProperty("id"))}/audit", token, new { }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woAId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "LOT-131-DRAFT",
            qty = 3m
        }));

        // 验证 #131：列表与详情均返回 receiptedQty = 5（区别于 goodQty = 8 与 planQty = 10）
        var detailA = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders/{woAId}", token));
        detailA.GetProperty("planQty").GetDecimal().Should().Be(10m);
        detailA.GetProperty("goodQty").GetDecimal().Should().Be(8m);
        detailA.GetProperty("receiptedQty").GetDecimal().Should().Be(5m);

        var listData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Get, $"/api/v1/mes/work-orders?keyword={detailA.GetProperty("woNo").GetString()}", token));
        var listItem = listData.GetProperty("items")[0];
        listItem.GetProperty("receiptedQty").GetDecimal().Should().Be(5m);

        // 关闭后再重开（已有部分产出 8 < 10）-> 应恢复为 InProgress
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/close", token));
        var reopenedInProgress = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/reopen", token));
        reopenedInProgress.GetProperty("status").GetString().Should().Be("InProgress");

        // 继续报工 2 件达到 PlanQty=10 -> Completed，关闭后重开 -> 应恢复为 Completed
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/reports/complete", token, new
        {
            workOrderId = woAId,
            woOperationId = opAId,
            goodQty = 2m,
            ngQty = 0m,
            scrapQty = 0m,
            workMinutes = 5m
        }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/close", token));
        var reopenedCompleted = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/reopen", token));
        reopenedCompleted.GetProperty("status").GetString().Should().Be("Completed");

        // 关闭 MES 开关时应返回 403
        await app.SetTenantMesEnabledAsync(false);
        var disabledRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woAId}/reopen", token));
        disabledRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CompletionFromSalesOrder_ShouldAutoReserveAndReleaseOnUnaudit_Issue124()
    {
        await using var app = new FieldReviewAppFactory();
        await app.SetTenantMesEnabledAsync(true);
        using var client = app.CreateClient();
        var token = await LoginAsync(client);
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateFqcEnabled, "false");
        await SetGlobalParamAsync(client, token, QmsEngineParamKeys.GateIpqcEnabled, "false");
        await SetGlobalParamAsync(client, token, InventoryParamKeys.EnableReservation, "true");

        var fix = await SeedBaseFixtureAsync(app);

        // 创建并审核销售订单（10 件），审核时因无现货先不预留或设置无库存后补充下推
        // 先创建 SO 并审核（使用无库存检查或先暂时关闭预留审核 SO 后再开启预留，模拟按单生产 MTO 场景）
        await SetGlobalParamAsync(client, token, InventoryParamKeys.EnableReservation, "false");
        var soData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}", token, new
        {
            partner_id = fix.CustomerId.ToString(CultureInfo.InvariantCulture),
            warehouse_id = fix.WhFgId.ToString(CultureInfo.InvariantCulture),
            order_date = DateTime.UtcNow.ToString("O"),
            lines = new[]
            {
                new
                {
                    material_id = fix.FgMaterialId.ToString(CultureInfo.InvariantCulture),
                    uom_id = fix.UomId.ToString(CultureInfo.InvariantCulture),
                    warehouse_id = fix.WhFgId.ToString(CultureInfo.InvariantCulture),
                    location_id = fix.LocFgId.ToString(CultureInfo.InvariantCulture),
                    qty = 10m,
                    unit_price = 100m,
                    amount = 1000m
                }
            }
        }));
        var soId = ReadLong(soData.GetProperty("id"));
        var soNo = soData.GetProperty("doc_no").GetString()!;
        var soLineId = ReadLong(soData.GetProperty("lines")[0].GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { soId }, to = 1 }));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/lc/{SalesDocTypes.Order}/status", token, new { ids = new[] { soId }, to = 2 }));

        // 开启库存预留参数
        await SetGlobalParamAsync(client, token, InventoryParamKeys.EnableReservation, "true");

        // 从 SO 下推生成工单并下达
        var woData = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/work-orders/from-sales-order", token, new
        {
            salesOrderId = soId,
            salesOrderLineId = soLineId,
            planQty = 10m,
            bomId = fix.BomId,
            routingId = fix.RoutingId,
            workCenterId = fix.WorkCenterId,
            lineSideWarehouseId = fix.WhLineSideId
        }));
        var woId = ReadLong(woData.GetProperty("id"));
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/work-orders/{woId}/release", token));

        // 完工入库 6 件并审核 -> 应自动为来源 SO 创建 6 件库存预留
        var cr1Data = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "LOT-MTO-01",
            qty = 6m
        }));
        var cr1Id = ReadLong(cr1Data.GetProperty("id"));
        var cr1No = cr1Data.GetProperty("receiptNo").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", token, new { }));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var reservations = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fix.TenantId && !r.IsDeleted && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && r.SourceLineId == soLineId)
                    .ToListAsync();
                reservations.Should().ContainSingle();
                reservations[0].Status.Should().Be(InventoryReservationStatuses.Active);
                reservations[0].ReservedQty.Should().Be(6m);
                reservations[0].LotNo.Should().Be("LOT-MTO-01");
                reservations[0].Remark.Should().Contain(cr1No);
                reservations[0].SourceNo.Should().Be(soNo);

                var bal = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fix.TenantId && b.MaterialId == fix.FgMaterialId && b.WarehouseId == fix.WhFgId && b.LocationId == fix.LocFgId && b.LotNo == "LOT-MTO-01")
                    .FirstAsync();
                bal.OnHand.Should().Be(6m);
                bal.Reserved.Should().Be(6m);
                bal.Available.Should().Be(0m);
            }
        }

        // 第二笔超产完工入库 6 件（累计 12 > SO 需求 10）-> 仅自动预留剩余需求 4 件，总预留不超过 10
        var cr2Data = await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, "/api/v1/mes/completions", token, new
        {
            workOrderId = woId,
            warehouseId = fix.WhFgId,
            locationId = fix.LocFgId,
            lotNo = "LOT-MTO-02",
            qty = 6m,
            isOverProduce = true,
            overProduceReason = "备品多产"
        }));
        var cr2Id = ReadLong(cr2Data.GetProperty("id"));
        var cr2No = cr2Data.GetProperty("receiptNo").GetString()!;
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr2Id}/audit", token, new
        {
            overProduceReason = "备品多产"
        }));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var activeRes = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fix.TenantId && !r.IsDeleted && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && r.Status == InventoryReservationStatuses.Active)
                    .OrderBy(r => r.Id)
                    .ToListAsync();
                activeRes.Sum(r => r.RemainingQty).Should().Be(10m);
                activeRes.Single(r => r.LotNo == "LOT-MTO-02").ReservedQty.Should().Be(4m);
                activeRes.Single(r => r.LotNo == "LOT-MTO-02").Remark.Should().Contain(cr2No);
            }
        }

        // 反审第一笔完工入库单 -> 应精准自动释放 CR1 对应的 6 件预留并成功回冲库存，且 CR2 的 4 件预留不受影响
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/unaudit", token));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var bal1 = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == fix.TenantId && b.MaterialId == fix.FgMaterialId && b.WarehouseId == fix.WhFgId && b.LocationId == fix.LocFgId && b.LotNo == "LOT-MTO-01")
                    .FirstAsync();
                bal1.OnHand.Should().Be(0m);
                bal1.Reserved.Should().Be(0m);

                var res1 = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fix.TenantId && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && r.LotNo == "LOT-MTO-01")
                    .FirstAsync();
                res1.Status.Should().Be(InventoryReservationStatuses.Released);

                var res2 = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fix.TenantId && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && r.LotNo == "LOT-MTO-02")
                    .FirstAsync();
                res2.Status.Should().Be(InventoryReservationStatuses.Active);
                res2.RemainingQty.Should().Be(4m);
            }
        }

        // 关闭预留开关后，再次审核 CR1 不应生成预留（此时累计 6+6=12 超出计划 10 需附超产原因）
        await SetGlobalParamAsync(client, token, InventoryParamKeys.EnableReservation, "false");
        await SendAndUnwrapOkAsync(client, Authorized(HttpMethod.Post, $"/api/v1/mes/completions/{cr1Id}/audit", token, new
        {
            overProduceReason = "关闭预留后重审"
        }));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var activeForCr1 = await db.Queryable<InvReservation>()
                    .Where(r => r.TenantId == fix.TenantId && r.SourcePage == SalesDocTypes.Order && r.SourceId == soId && r.Status == InventoryReservationStatuses.Active && r.LotNo == "LOT-MTO-01")
                    .ToListAsync();
                activeForCr1.Should().BeEmpty();
            }
        }
    }
}
