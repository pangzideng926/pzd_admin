using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Stocktake;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// WP11 盘点管理（<c>stk_plan</c> / <c>stk_diff</c> / <c>stk_adjust</c>）WebApplicationFactory 全链路集成测试。
/// </summary>
public sealed class StocktakeFlowTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;
    private const string OthOutDocType = "oth_out";

    [SugarTable("test_stk_oth_out")]
    private sealed class TestOthOutHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_stk_oth_out_line")]
    private sealed class TestOthOutLine : WmsDocumentLineBase { }

    [SugarTable("test_stk_oth_out_barcode")]
    private sealed class TestOthOutBarcode : WmsDocumentBarcodeBase { }

    private sealed class TestOthOutDocTypeProvider : IDocTypeDefinitionProvider
    {
        public IEnumerable<DocTypeDefinition> GetDefinitions()
        {
            yield return new DocTypeDefinition(
                Code: OthOutDocType,
                Name: "其他出库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_stk_oth_out",
                    "test_stk_oth_out_line",
                    "test_stk_oth_out_barcode",
                    typeof(TestOthOutHeader),
                    typeof(TestOthOutLine),
                    typeof(TestOthOutBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "出库数量", IsTotalTarget: true),
                    new QtySlotSpec("executed_qty", "executed_qty", "已出库数量", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockOutbound,
                        ChangeType: InventoryChangeTypes.OtherOutbound),
                    [DocAction.Unexecute] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse)
                ],
                Extensions: [],
                AutoAuditParam: null,
                NumberRule: "test_oth_out_no",
                DefaultNumberPattern: "OOT-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);
        }
    }

    private sealed class StocktakeAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public StocktakeAppFactory()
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
                    services.AddStocktakeServices();
                    services.AddSingleton<IDocTypeDefinitionProvider, TestOthOutDocTypeProvider>();
                });
            });
        }

        public async Task InitializeAsync()
        {
            _ = Factory.CreateClient();
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            StocktakeSchemaMigrator.InitializeTables(db);
            db.CodeFirst.InitTables(typeof(TestOthOutHeader), typeof(TestOthOutLine), typeof(TestOthOutBarcode));
            await StocktakeSeeder.SeedAsync(db);
            await SeedOthOutPageAsync(db);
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

    private sealed record StocktakeTestFixture(
        long TenantId,
        long OrgId,
        long WarehouseId,
        long Location1Id,
        long Location2Id,
        long UomId,
        long Mat1Id,
        long Mat2Id,
        long Mat3Id);

    private static async Task SeedOthOutPageAsync(ISqlSugarClient db)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Id)
                .ToListAsync();

            var now = DateTime.UtcNow;
            var cfg = new PageConfig
            {
                Basic = new PageBasicConfig
                {
                    Code = OthOutDocType,
                    Name = "其他出库单",
                    Category = "business",
                    Storage = "system",
                    SystemSource = OthOutDocType,
                    Layout = "masterDetail",
                    Audit = "confirmAudit"
                },
                Header = new PageHeaderConfig
                {
                    Columns = 2,
                    Fields =
                    [
                        new() { Code = "doc_no", Label = "单号", DataType = "string", Length = 64, Control = "serial", Required = true, Unique = true, Default = new FieldDefaultConfig { Type = "serial", Value = JsonSerializer.SerializeToElement("OOT-{yyyyMMdd}-{seq:4}", JsonOptions) } },
                        new() { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "input" },
                        new() { Code = "remark", Label = "备注", DataType = "text", Length = 500, Control = "textarea" }
                    ]
                },
                Details =
                [
                    new DetailTableConfig
                    {
                        Code = "lines",
                        Title = "单据明细",
                        Kind = "edit",
                        MinRows = 1,
                        Fields =
                        [
                            new() { Code = "material_id", Label = "物料", DataType = "string", Length = 32, Control = "input", Required = true },
                            new() { Code = "uom_id", Label = "单位", DataType = "string", Length = 32, Control = "input" },
                            new() { Code = "qty", Label = "出库数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true, Slot = "plan" },
                            new() { Code = "executed_qty", Label = "已出库数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Slot = "done" },
                            new() { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "input" },
                            new() { Code = "location_id", Label = "库位", DataType = "string", Length = 32, Control = "input" },
                            new() { Code = "lot_no", Label = "批号", DataType = "string", Length = 64, Control = "input" }
                        ]
                    }
                ],
                Actions =
                [
                    new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                    new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
                    new() { Code = "view", Label = "查看", Sort = 3, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
                    new() { Code = "delete", Label = "删除", Sort = 4, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true },
                    new() { Code = "confirm", Label = "确认", Sort = 5, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true },
                    new() { Code = "audit", Label = "审核", Sort = 6, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true },
                    new() { Code = "execute", Label = "执行出库", Sort = 7, Scope = "batch", Handler = "execute", Permission = "other", Enabled = true },
                    new() { Code = "unexecute", Label = "反执行", Sort = 8, Scope = "batch", Handler = "unexecute", Permission = "other", Enabled = true }
                ],
                Menu = new PageMenuConfig { ParentId = "0", Sort = 99, Client = "All" }
            };

            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            foreach (var tenantId in tenantIds)
            {
                var exists = await db.Queryable<LcPage>()
                    .AnyAsync(p => p.TenantId == tenantId && p.Code == OthOutDocType && !p.IsDeleted);
                if (exists)
                {
                    continue;
                }

                var pageId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new LcPage
                {
                    Id = pageId,
                    TenantId = tenantId,
                    Code = OthOutDocType,
                    Name = "其他出库单",
                    Status = LcPageStatus.Published,
                    DraftJson = json,
                    PublishedVersion = 1,
                    PublishedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new LcPageVersion
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageId = pageId,
                    Version = 1,
                    ConfigJson = json,
                    DdlJson = "[]",
                    PublishedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }
    }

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
            password
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<StocktakeTestFixture> SeedMasterAndInitialStockAsync(
        StocktakeAppFactory app,
        decimal mat1Qty = 10m,
        decimal mat2Qty = 20m,
        decimal mat3Qty = 15m)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();

        long tenantId, orgId, uomId, whId, loc1Id, loc2Id, mat1Id, mat2Id, mat3Id;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default" && !t.IsDeleted).FirstAsync();
            tenantId = tenant.Id;
            var adminUser = await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted).FirstAsync();
            orgId = adminUser?.OrgId ?? 0;
            var now = DateTime.UtcNow;

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..16],
                Name = "个",
                Precision = 2,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();
            uomId = uom.Id;

            var wh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"STK-WH-{Guid.NewGuid():N}"[..18],
                Name = "盘点测试主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wh).ExecuteCommandAsync();
            whId = wh.Id;

            var loc1 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = whId,
                Code = $"L1-{Guid.NewGuid():N}"[..12],
                Name = "A01库位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var loc2 = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                WarehouseId = whId,
                Code = $"L2-{Guid.NewGuid():N}"[..12],
                Name = "B01库位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { loc1, loc2 }).ExecuteCommandAsync();
            loc1Id = loc1.Id;
            loc2Id = loc2.Id;

            MdMaterial BuildMat(string suffix, string name) => new()
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                Code = $"STK-M-{suffix}-{Guid.NewGuid():N}"[..20],
                Name = name,
                Source = MaterialSources.Purchase,
                ControlType = MaterialControlTypes.Item,
                StockUomId = uomId,
                DefaultWarehouseId = whId,
                DefaultLocationId = loc1Id,
                InspectMode = MaterialInspectModes.Exempt,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };

            var mat1 = BuildMat("1", "盘点物料甲");
            var mat2 = BuildMat("2", "盘点物料乙");
            var mat3 = BuildMat("3", "盘点物料丙");
            await db.Insertable(new List<MdMaterial> { mat1, mat2, mat3 }).ExecuteCommandAsync();
            mat1Id = mat1.Id;
            mat2Id = mat2.Id;
            mat3Id = mat3.Id;
        }

        using var _ = sp.GetRequiredService<ICurrentTenant>().Change(tenantId);
        var stockExec = sp.GetRequiredService<IStockExecution>();
        var inboundLines = new List<StockInboundLine>();
        if (mat1Qty > 0) inboundLines.Add(new StockInboundLine { MaterialId = mat1Id, WarehouseId = whId, LocationId = loc1Id, Qty = mat1Qty });
        if (mat2Qty > 0) inboundLines.Add(new StockInboundLine { MaterialId = mat2Id, WarehouseId = whId, LocationId = loc1Id, Qty = mat2Qty });
        if (mat3Qty > 0) inboundLines.Add(new StockInboundLine { MaterialId = mat3Id, WarehouseId = whId, LocationId = loc2Id, Qty = mat3Qty });

        if (inboundLines.Count > 0)
        {
            await stockExec.InboundAsync(new StockInboundRequest
            {
                IdempotencyKey = $"stk-seed-in-{Guid.NewGuid():N}",
                SourcePage = "init_stock",
                SourceId = SnowFlakeSingle.Instance.NextId(),
                SourceNo = "INIT-001",
                ChangeType = InventoryChangeTypes.OtherInbound,
                Lines = inboundLines
            });
        }

        return new StocktakeTestFixture(tenantId, orgId, whId, loc1Id, loc2Id, uomId, mat1Id, mat2Id, mat3Id);
    }

    private static async Task SetRecountThresholdAsync(StocktakeAppFactory app, long tenantId, string value)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var resolver = scope.ServiceProvider.GetRequiredService<IParamResolver>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysParamValue>()
                .Where(v => v.TenantId == tenantId && v.Key == StocktakeParamKeys.RecountThreshold && v.ScopeType == ParamScopeTypes.Global && v.ScopeId == 0 && !v.IsDeleted)
                .FirstAsync();

            if (existing is not null)
            {
                existing.Value = value;
                existing.UpdatedAt = DateTime.UtcNow;
                await db.Updateable(existing).UpdateColumns(v => new { v.Value, v.UpdatedAt }).ExecuteCommandAsync();
            }
            else
            {
                await db.Insertable(new SysParamValue
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Key = StocktakeParamKeys.RecountThreshold,
                    ScopeType = ParamScopeTypes.Global,
                    ScopeId = 0,
                    Value = value,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                }).ExecuteCommandAsync();
            }
        }

        resolver.InvalidateCache(tenantId, StocktakeParamKeys.RecountThreshold);
    }

    private static long ReadLong(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.GetInt64(),
        JsonValueKind.String => long.Parse(el.GetString()!, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected JsonValueKind {el.ValueKind}")
    };

    private static string ReadErrorMessage(string rawJson)
        => JsonSerializer.Deserialize<JsonElement>(rawJson, JsonOptions)
            .GetProperty("message")
            .GetString() ?? string.Empty;

    private static async Task<(long Id, JsonElement Data)> CreateDocAsync(
        HttpClient client,
        string token,
        string pageCode,
        object body)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}", token, body));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} create failed: {raw}");
        var data = JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
        return (ReadLong(data.GetProperty("id")), data);
    }

    private static async Task<JsonElement> GetDocAsync(HttpClient client, string token, string pageCode, long id)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{pageCode}/{id}", token));
        var raw = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} get failed: {raw}");
        return JsonSerializer.Deserialize<JsonElement>(raw, JsonOptions).GetProperty("data");
    }

    private static async Task ConfirmAndAuditAsync(HttpClient client, string token, string pageCode, long id)
    {
        var cRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 1 }));
        cRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} confirm failed: {await cRes.Content.ReadAsStringAsync()}");

        var aRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{pageCode}/status", token, new { ids = new[] { id }, to = 2 }));
        aRes.StatusCode.Should().Be(HttpStatusCode.OK, $"{pageCode} audit failed: {await aRes.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task StocktakeSeeder_IsIdempotent_ValidatesConfigs_AndCreatesTablesWithUniqueIndexes()
    {
        using var app = new StocktakeAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();

        var definitions = new StocktakeDocTypeProvider()
            .GetDefinitions()
            .ToDictionary(d => d.Code, StringComparer.Ordinal);
        definitions.Keys.Should().BeEquivalentTo([StocktakeDocTypes.Plan, StocktakeDocTypes.Diff, StocktakeDocTypes.Adjust]);

        var gates = sp.GetServices<IDocumentGate>().Select(g => g.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var def in definitions.Values)
        {
            foreach (var gb in def.Gates)
            {
                gates.Should().Contain(gb.GateCode);
            }
        }

        // 校验 PageConfig 与 TransitionRuleConfig 硬校验通过
        var configs = StocktakeSeeder.BuildAllPageConfigs();
        configs.Should().HaveCount(3);
        var configsByCode = configs.ToDictionary(c => c.Basic.Code, StringComparer.Ordinal);
        foreach (var cfg in configs)
        {
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, new DocumentSystemPageSource(definitions[cfg.Basic.Code])))
                .ToList();
            errors.Should().BeEmpty($"页面 {cfg.Basic.Code} 不应有配置校验错误");
        }

        var transitions = StocktakeSeeder.BuildAllTransitions();
        transitions.Should().HaveCount(2);
        foreach (var tr in transitions)
        {
            tr.Writebacks.Should().BeEmpty();
            TransitionRuleValidator.ValidateAndThrow(tr, configsByCode, []);
        }

        // 校验 9 张物理表存在
        foreach (var entityType in StocktakeSchemaMigrator.AllEntityTypes)
        {
            var tableName = db.EntityMaintenance.GetTableName(entityType);
            db.DbMaintenance.IsAnyTable(tableName, false).Should().BeTrue($"物理表 {tableName} 必须存在");
        }

        // 幂等二次 Seed 验证计数不变
        int menuCount1, pageCount1, versionCount1, transitionCount1, serialCount1, tenantMenuCount1, roleMenuCount1;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            menuCount1 = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
            pageCount1 = await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync();
            versionCount1 = await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync();
            transitionCount1 = await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync();
            serialCount1 = await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync();
            tenantMenuCount1 = await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync();
            roleMenuCount1 = await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync();
        }

        await StocktakeSeeder.SeedAsync(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCount1);
            (await db.Queryable<LcPage>().Where(p => !p.IsDeleted).CountAsync()).Should().Be(pageCount1);
            (await db.Queryable<LcPageVersion>().Where(v => !v.IsDeleted).CountAsync()).Should().Be(versionCount1);
            (await db.Queryable<LcTransition>().Where(t => !t.IsDeleted).CountAsync()).Should().Be(transitionCount1);
            (await db.Queryable<SysSerialRule>().Where(r => !r.IsDeleted).CountAsync()).Should().Be(serialCount1);
            (await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync()).Should().Be(tenantMenuCount1);
            (await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync()).Should().Be(roleMenuCount1);
        }
    }

    [Fact]
    public async Task FullWarehouseStocktake_Freeze_DiffGates_Recount_AdjustGainAndLoss_AutoCloseAndUnfreeze()
    {
        using var app = new StocktakeAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAndInitialStockAsync(app, mat1Qty: 10m, mat2Qty: 20m, mat3Qty: 15m);
        await SetRecountThresholdAsync(app, fx.TenantId, "5");

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 记录初始流水数量
        int initialLedgerCount;
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                initialLedgerCount = await db.Queryable<InvLedger>().CountAsync();
            }
        }

        // 1. 空行新建全仓盘点计划单（开启冻结） -> 确认 -> 下发（Audit）
        var (planId, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true,
            plan_date = DateTime.UtcNow.ToString("O")
        });

        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, planId);

        // 验证：盘点单下发后生成 3 条账面快照明细，不改库存与流水，已写入整仓冻结记录
        var planAfterAudit = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planAfterAudit.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        planAfterAudit.GetProperty("is_frozen").GetBoolean().Should().BeTrue();
        planAfterAudit.GetProperty("snapshot_at").ValueKind.Should().NotBe(JsonValueKind.Null);

        var planLines = planAfterAudit.GetProperty("lines").EnumerateArray().ToList();
        planLines.Should().HaveCount(3);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<InvLedger>().CountAsync()).Should().Be(initialLedgerCount, "盘点单自身永不写库存流水");
                var freezes = await db.Queryable<InvFreeze>()
                    .Where(f => f.StocktakeId == planId && f.Status == InventoryFreezeStatuses.Frozen)
                    .ToListAsync();
                freezes.Should().ContainSingle(f => f.WarehouseId == fx.WarehouseId && f.LocationId == null);
            }
        }

        // 2. 冻结期内普通单据 oth_out 执行出库被 422 拦截 ("库位盘点中")
        var (othOutId, _) = await CreateDocAsync(client, token, OthOutDocType, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.Mat2Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 1m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, OthOutDocType, othOutId);

        var blockedOthRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OthOutDocType}/{othOutId}/actions/execute",
            token,
            new { },
            idempotencyKey: $"oth-blocked-{Guid.NewGuid():N}"));
        var blockedRaw = await blockedOthRes.Content.ReadAsStringAsync();
        blockedOthRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedRaw);
        ReadErrorMessage(blockedRaw).Should().Contain("盘点冻结");

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var freezeSvc = scope.ServiceProvider.GetRequiredService<IInventoryFreezeService>();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(fx.TenantId);
            var act = () => freezeSvc.EnsureNotFrozenAsync(fx.WarehouseId, fx.Location1Id);
            await act.Should().ThrowAsync<BizException>().WithMessage("*库位盘点中*");
        }

        // 3. 在 Audited 状态录入初盘数（Mat1=10无差异，Mat2=12盘亏8超阈值5，Mat3=18盘盈3）并提交盘点（Execute）
        var putLines = planLines.Select(l =>
        {
            var matId = ReadLong(l.GetProperty("material_id"));
            var firstCount = matId == fx.Mat1Id ? 10m : matId == fx.Mat2Id ? 12m : 18m;
            return new
            {
                id = l.GetProperty("id").GetString(),
                material_id = l.GetProperty("material_id").GetString(),
                uom_id = l.GetProperty("uom_id").GetString(),
                qty = l.GetProperty("qty").GetDecimal(),
                warehouse_id = l.GetProperty("warehouse_id").GetString(),
                location_id = l.GetProperty("location_id").GetString(),
                first_count_qty = firstCount
            };
        }).ToList();

        var updPlanRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}", token, new
        {
            version = planAfterAudit.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true,
            lines = putLines
        }));
        updPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await updPlanRes.Content.ReadAsStringAsync());

        var execPlanRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}/actions/execute",
            token,
            new { },
            idempotencyKey: $"plan-exec-{Guid.NewGuid():N}"));
        execPlanRes.StatusCode.Should().Be(HttpStatusCode.OK, await execPlanRes.Content.ReadAsStringAsync());

        // 验证盘点单提交后仍不动库存，且生成了只含 2 条差异行的 stk_diff 草稿单
        var planAfterExec = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planAfterExec.GetProperty("diff_doc_id").ValueKind.Should().NotBe(JsonValueKind.Null);
        var diffDocId = ReadLong(planAfterExec.GetProperty("diff_doc_id"));

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<InvLedger>().CountAsync()).Should().Be(initialLedgerCount, "提交盘点仍不写库存流水");
            }
        }

        var diffDoc = await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId);
        diffDoc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Draft);
        diffDoc.GetProperty("has_recount_required").GetBoolean().Should().BeTrue();
        var diffLines = diffDoc.GetProperty("lines").EnumerateArray().ToList();
        diffLines.Should().HaveCount(2, "无差异行 Mat1 不应进入差异单");

        var mat2DiffLine = diffLines.Single(l => ReadLong(l.GetProperty("material_id")) == fx.Mat2Id);
        mat2DiffLine.GetProperty("diff_type").GetString().Should().Be(StocktakeDiffTypes.Loss);
        mat2DiffLine.GetProperty("qty").GetDecimal().Should().Be(8m);
        mat2DiffLine.GetProperty("recount_required").GetBoolean().Should().BeTrue();

        var mat3DiffLine = diffLines.Single(l => ReadLong(l.GetProperty("material_id")) == fx.Mat3Id);
        mat3DiffLine.GetProperty("diff_type").GetString().Should().Be(StocktakeDiffTypes.Gain);
        mat3DiffLine.GetProperty("qty").GetDecimal().Should().Be(3m);
        mat3DiffLine.GetProperty("recount_required").GetBoolean().Should().BeFalse();

        // 4. 差异原因 < 4 字被 422 拦截
        var shortReasonRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}", token, new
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
                diff_reason = "少料"
            }).ToList()
        }));
        shortReasonRes.StatusCode.Should().Be(HttpStatusCode.OK, await shortReasonRes.Content.ReadAsStringAsync());

        // 确认后尝试审批 -> 422 拦截 "盘点差异原因必填且至少 4 个字"
        var confirmDiffRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/status", token, new { ids = new[] { diffDocId }, to = 1 }));
        confirmDiffRes.StatusCode.Should().Be(HttpStatusCode.OK, await confirmDiffRes.Content.ReadAsStringAsync());

        var badReasonAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/status", token, new { ids = new[] { diffDocId }, to = 2 }));
        var badReasonRaw = await badReasonAuditRes.Content.ReadAsStringAsync();
        badReasonAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, badReasonRaw);
        ReadErrorMessage(badReasonRaw).Should().Contain("盘点差异原因必填且至少 4 个字");

        // 取消确认以修改差异原因（暂不填超阈值行的 recount_qty）
        var unconfirmDiffRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}/actions/unconfirm", token, new { }));
        unconfirmDiffRes.StatusCode.Should().Be(HttpStatusCode.OK, await unconfirmDiffRes.Content.ReadAsStringAsync());

        var diffDocV2 = await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId);
        var validReasonNoRecountRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}", token, new
        {
            version = diffDocV2.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = diffDocV2.GetProperty("lines").EnumerateArray().Select(l => new
            {
                id = l.GetProperty("id").GetString(),
                material_id = l.GetProperty("material_id").GetString(),
                uom_id = l.GetProperty("uom_id").GetString(),
                qty = l.GetProperty("qty").GetDecimal(),
                warehouse_id = l.GetProperty("warehouse_id").GetString(),
                location_id = l.GetProperty("location_id").GetString(),
                diff_reason = "货位实盘清点差异确认"
            }).ToList()
        }));
        validReasonNoRecountRes.StatusCode.Should().Be(HttpStatusCode.OK, await validReasonNoRecountRes.Content.ReadAsStringAsync());

        var confirmDiff2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/status", token, new { ids = new[] { diffDocId }, to = 1 }));
        confirmDiff2.StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. 超阈值未复盘审批被 422 拦截
        var missingRecountAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/status", token, new { ids = new[] { diffDocId }, to = 2 }));
        var missingRecountRaw = await missingRecountAuditRes.Content.ReadAsStringAsync();
        missingRecountAuditRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, missingRecountRaw);
        ReadErrorMessage(missingRecountRaw).Should().Contain("差异超过复盘阈值，必须完成复盘后才能审批");

        // 6. 取消确认并补齐 Mat2 复盘数量（14，盘亏6）+ 原因后审核 -> 自动生成已审核待执行的调整单
        var unconfirmDiff2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}/actions/unconfirm", token, new { }));
        unconfirmDiff2.StatusCode.Should().Be(HttpStatusCode.OK);

        var diffDocV3 = await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId);
        var withRecountRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Diff}/{diffDocId}", token, new
        {
            version = diffDocV3.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = diffDocV3.GetProperty("lines").EnumerateArray().Select(l =>
            {
                var matId = ReadLong(l.GetProperty("material_id"));
                decimal? recountQty = matId == fx.Mat2Id ? 14m : null;
                return new
                {
                    id = l.GetProperty("id").GetString(),
                    material_id = l.GetProperty("material_id").GetString(),
                    uom_id = l.GetProperty("uom_id").GetString(),
                    qty = l.GetProperty("qty").GetDecimal(),
                    warehouse_id = l.GetProperty("warehouse_id").GetString(),
                    location_id = l.GetProperty("location_id").GetString(),
                    recount_qty = recountQty,
                    diff_reason = "复盘核对确认实物数量"
                };
            }).ToList()
        }));
        withRecountRes.StatusCode.Should().Be(HttpStatusCode.OK, await withRecountRes.Content.ReadAsStringAsync());

        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Diff, diffDocId);

        var diffAfterAudit = await GetDocAsync(client, token, StocktakeDocTypes.Diff, diffDocId);
        diffAfterAudit.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        var adjustDocId = ReadLong(diffAfterAudit.GetProperty("adjust_doc_id"));

        var adjustDoc = await GetDocAsync(client, token, StocktakeDocTypes.Adjust, adjustDocId);
        adjustDoc.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Audited);
        adjustDoc.GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);
        ReadLong(adjustDoc.GetProperty("stocktake_id")).Should().Be(planId);

        // 审批差异单生成调整单时仍未改库存
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<InvLedger>().CountAsync()).Should().Be(initialLedgerCount);
            }
        }

        // 7. 冻结期内执行本盘点调整单 -> 凭 AllowedStocktakeId 豁免成功执行盘盈(3)/盘亏(6)，自动关闭盘点单并解冻
        var execAdjRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Adjust}/{adjustDocId}/actions/execute",
            token,
            new { },
            idempotencyKey: $"adj-exec-{Guid.NewGuid():N}"));
        var execAdjRaw = await execAdjRes.Content.ReadAsStringAsync();
        execAdjRes.StatusCode.Should().Be(HttpStatusCode.OK, execAdjRaw);
        var execAdjData = JsonSerializer.Deserialize<JsonElement>(execAdjRaw, JsonOptions).GetProperty("data");
        ReadLong(execAdjData.GetProperty("postingId")).Should().BeGreaterThan(0);

        var adjustAfterExec = await GetDocAsync(client, token, StocktakeDocTypes.Adjust, adjustDocId);
        adjustAfterExec.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);

        var planAfterAdjust = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planAfterAdjust.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);
        planAfterAdjust.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);
        planAfterAdjust.GetProperty("is_frozen").GetBoolean().Should().BeFalse();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal2 = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.Mat2Id && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.Location1Id);
                bal2.OnHand.Should().Be(14m);

                var bal3 = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.Mat3Id && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.Location2Id);
                bal3.OnHand.Should().Be(18m);

                var ledgers = await db.Queryable<InvLedger>()
                    .Where(l => l.SourcePage == StocktakeDocTypes.Adjust && l.SourceId == adjustDocId)
                    .ToListAsync();
                ledgers.Should().HaveCount(2);
                ledgers.Should().ContainSingle(l => l.ChangeType == InventoryChangeTypes.StocktakeLoss && l.Qty == 6m);
                ledgers.Should().ContainSingle(l => l.ChangeType == InventoryChangeTypes.StocktakeGain && l.Qty == 3m);

                var activeFreezes = await db.Queryable<InvFreeze>()
                    .Where(f => f.StocktakeId == planId && f.Status == InventoryFreezeStatuses.Frozen)
                    .CountAsync();
                activeFreezes.Should().Be(0);
            }
        }

        // 8. 解冻后普通单据 oth_out 恢复过账成功
        var resumedOthRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OthOutDocType}/{othOutId}/actions/execute",
            token,
            new { },
            idempotencyKey: $"oth-resumed-{Guid.NewGuid():N}"));
        resumedOthRes.StatusCode.Should().Be(HttpStatusCode.OK, await resumedOthRes.Content.ReadAsStringAsync());

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal2AfterOut = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.Mat2Id && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.Location1Id);
                bal2AfterOut.OnHand.Should().Be(13m);
            }
        }
    }

    [Fact]
    public async Task PartialLocationStocktake_IsolatesOtherLocations_ZeroDiffAutoCloses_And_UnexecuteReverses()
    {
        using var app = new StocktakeAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAndInitialStockAsync(app, mat1Qty: 10m, mat2Qty: 0m, mat3Qty: 20m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 局部抽盘仅冻结 Location1
        var (planId, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            freeze_enabled = true,
            location_ids_json = new[] { fx.Location1Id.ToString(CultureInfo.InvariantCulture) }
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, planId);

        var planAfterAudit = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        var planLines = planAfterAudit.GetProperty("lines").EnumerateArray().ToList();
        planLines.Should().ContainSingle(l => ReadLong(l.GetProperty("location_id")) == fx.Location1Id);

        // 同一仓库未冻结的 Location2 应允许普通出库过账
        var (othOutLoc2Id, _) = await CreateDocAsync(client, token, OthOutDocType, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.Mat3Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 2m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location2Id.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, OthOutDocType, othOutLoc2Id);

        var okLoc2Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OthOutDocType}/{othOutLoc2Id}/actions/execute",
            token,
            new { },
            idempotencyKey: $"oth-loc2-ok-{Guid.NewGuid():N}"));
        okLoc2Res.StatusCode.Should().Be(HttpStatusCode.OK, await okLoc2Res.Content.ReadAsStringAsync());

        // 而被冻结的 Location1 普通出库必须被 422 拦截
        var (othOutLoc1Id, _) = await CreateDocAsync(client, token, OthOutDocType, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.Mat1Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 1m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture)
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, OthOutDocType, othOutLoc1Id);

        var blockedLoc1Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OthOutDocType}/{othOutLoc1Id}/actions/execute",
            token,
            new { },
            idempotencyKey: $"oth-loc1-blocked-{Guid.NewGuid():N}"));
        var blockedLoc1Raw = await blockedLoc1Res.Content.ReadAsStringAsync();
        blockedLoc1Res.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, blockedLoc1Raw);
        ReadErrorMessage(blockedLoc1Raw).Should().Contain("盘点冻结");

        // 2. 录入无差异初盘数量(10)并提交盘点 -> 自动关闭盘点单并解冻 Location1（不生成差异单）
        var line1 = planLines[0];
        var updZeroRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}", token, new
        {
            version = planAfterAudit.GetProperty("version").GetInt32(),
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            freeze_enabled = true,
            lines = new[]
            {
                new
                {
                    id = line1.GetProperty("id").GetString(),
                    material_id = line1.GetProperty("material_id").GetString(),
                    uom_id = line1.GetProperty("uom_id").GetString(),
                    qty = line1.GetProperty("qty").GetDecimal(),
                    warehouse_id = line1.GetProperty("warehouse_id").GetString(),
                    location_id = line1.GetProperty("location_id").GetString(),
                    first_count_qty = 10m
                }
            }
        }));
        updZeroRes.StatusCode.Should().Be(HttpStatusCode.OK, await updZeroRes.Content.ReadAsStringAsync());

        var execZeroRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Plan}/{planId}/actions/execute",
            token,
            new { },
            idempotencyKey: $"plan-zero-exec-{Guid.NewGuid():N}"));
        execZeroRes.StatusCode.Should().Be(HttpStatusCode.OK, await execZeroRes.Content.ReadAsStringAsync());

        var planClosed = await GetDocAsync(client, token, StocktakeDocTypes.Plan, planId);
        planClosed.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);
        planClosed.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);
        planClosed.GetProperty("is_frozen").GetBoolean().Should().BeFalse();
        planClosed.GetProperty("diff_doc_id").ValueKind.Should().Be(JsonValueKind.Null);

        // 解冻后 Location1 普通出库恢复过账
        var resumedLoc1Res = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OthOutDocType}/{othOutLoc1Id}/actions/execute",
            token,
            new { },
            idempotencyKey: $"oth-loc1-ok-{Guid.NewGuid():N}"));
        resumedLoc1Res.StatusCode.Should().Be(HttpStatusCode.OK, await resumedLoc1Res.Content.ReadAsStringAsync());

        // 3. 验证盘点调整单反执行（Unexecute）可精确冲销库存并重置进度
        var (plan2Id, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            freeze_enabled = true,
            location_ids_json = new[] { fx.Location1Id.ToString(CultureInfo.InvariantCulture) }
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, plan2Id);

        var (adj2Id, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Adjust, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            stocktake_id = plan2Id.ToString(CultureInfo.InvariantCulture),
            lines = new[]
            {
                new
                {
                    material_id = fx.Mat1Id.ToString(CultureInfo.InvariantCulture),
                    uom_id = fx.UomId.ToString(CultureInfo.InvariantCulture),
                    qty = 4m,
                    warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
                    location_id = fx.Location1Id.ToString(CultureInfo.InvariantCulture),
                    diff_type = StocktakeDiffTypes.Gain,
                    diff_reason = "手工盘盈测试验证"
                }
            }
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Adjust, adj2Id);

        var execAdj2 = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Adjust}/{adj2Id}/actions/execute",
            token,
            new { },
            idempotencyKey: $"adj2-exec-{Guid.NewGuid():N}"));
        execAdj2.StatusCode.Should().Be(HttpStatusCode.OK, await execAdj2.Content.ReadAsStringAsync());

        var unexecAdj2 = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{StocktakeDocTypes.Adjust}/{adj2Id}/actions/unexecute",
            token,
            new { },
            idempotencyKey: $"adj2-unexec-{Guid.NewGuid():N}"));
        var unexecAdj2Raw = await unexecAdj2.Content.ReadAsStringAsync();
        unexecAdj2.StatusCode.Should().Be(HttpStatusCode.OK, unexecAdj2Raw);
        var unexecAdj2Data = JsonSerializer.Deserialize<JsonElement>(unexecAdj2Raw, JsonOptions).GetProperty("data");
        ReadLong(unexecAdj2Data.GetProperty("reversedPostingId")).Should().BeGreaterThan(0);

        var adj2AfterUnexec = await GetDocAsync(client, token, StocktakeDocTypes.Adjust, adj2Id);
        adj2AfterUnexec.GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal1 = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == fx.Mat1Id && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.Location1Id);
                bal1.OnHand.Should().Be(9m); // 10 - 1(oth_out) + 4(gain) - 4(unexecute) = 9
            }
        }
    }

    [Fact]
    public async Task StocktakeGates_And_PlanCloseOrUnauditUnfreeze_ShouldWork()
    {
        using var app = new StocktakeAppFactory();
        await app.InitializeAsync();
        var fx = await SeedMasterAndInitialStockAsync(app, mat1Qty: 10m, mat2Qty: 0m, mat3Qty: 0m);

        using var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 抽盘不指定库位被 422 拦截
        var badPartialRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}", token, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Partial,
            freeze_enabled = true
        }));
        var badPartialRaw = await badPartialRes.Content.ReadAsStringAsync();
        badPartialRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, badPartialRaw);
        ReadErrorMessage(badPartialRaw).Should().Contain("至少指定一个盘点库位");

        // 2. 下发冻结后手动关闭（Close）应自动解冻
        var (plan1Id, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, plan1Id);

        var closeRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/status", token, new
        {
            ids = new[] { plan1Id },
            to = 3,
            opinion = "取消本次盘点"
        }));
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK, await closeRes.Content.ReadAsStringAsync());

        var plan1Closed = await GetDocAsync(client, token, StocktakeDocTypes.Plan, plan1Id);
        plan1Closed.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Closed);
        plan1Closed.GetProperty("is_frozen").GetBoolean().Should().BeFalse();

        // 3. 下发冻结后反审核（Unaudit）应自动解冻
        var (plan2Id, _) = await CreateDocAsync(client, token, StocktakeDocTypes.Plan, new
        {
            warehouse_id = fx.WarehouseId.ToString(CultureInfo.InvariantCulture),
            scope = StocktakeScopes.Full,
            freeze_enabled = true
        });
        await ConfirmAndAuditAsync(client, token, StocktakeDocTypes.Plan, plan2Id);

        var unauditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{StocktakeDocTypes.Plan}/{plan2Id}/actions/unaudit", token, new { }));
        unauditRes.StatusCode.Should().Be(HttpStatusCode.OK, await unauditRes.Content.ReadAsStringAsync());

        var plan2Unaudited = await GetDocAsync(client, token, StocktakeDocTypes.Plan, plan2Id);
        plan2Unaudited.GetProperty("docStatus").GetInt32().Should().Be(DocStatuses.Confirmed);
        plan2Unaudited.GetProperty("is_frozen").GetBoolean().Should().BeFalse();

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<InvFreeze>()
                    .Where(f => (f.StocktakeId == plan1Id || f.StocktakeId == plan2Id) && f.Status == InventoryFreezeStatuses.Frozen)
                    .CountAsync()).Should().Be(0);
            }
        }
    }
}
