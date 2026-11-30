using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class DocumentKernelIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private const string InboundDocType = "test_int_inbound";
    private const string OutboundDocType = "test_int_outbound";

    [SugarTable("test_int_inbound")]
    private sealed class TestIntInboundHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_int_inbound_line")]
    private sealed class TestIntInboundLine : WmsDocumentLineBase { }

    [SugarTable("test_int_inbound_barcode")]
    private sealed class TestIntInboundBarcode : WmsDocumentBarcodeBase { }

    [SugarTable("test_int_outbound")]
    private sealed class TestIntOutboundHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_int_outbound_line")]
    private sealed class TestIntOutboundLine : WmsDocumentLineBase { }

    [SugarTable("test_int_outbound_barcode")]
    private sealed class TestIntOutboundBarcode : WmsDocumentBarcodeBase { }

    private sealed class TestIntegrationDocTypeProvider : IDocTypeDefinitionProvider
    {
        public IEnumerable<DocTypeDefinition> GetDefinitions()
        {
            yield return new DocTypeDefinition(
                Code: InboundDocType,
                Name: "集成测试入库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_int_inbound",
                    "test_int_inbound_line",
                    "test_int_inbound_barcode",
                    typeof(TestIntInboundHeader),
                    typeof(TestIntInboundLine),
                    typeof(TestIntInboundBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "计划入库数", IsTotalTarget: true),
                    new QtySlotSpec("executed_qty", "executed_qty", "已入库数", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockInbound,
                        ChangeType: InventoryChangeTypes.PurchaseInbound,
                        BarcodeAction: BarcodePostingActions.Putaway),
                    [DocAction.Unexecute] = new(ReverseOnAction: true),
                    [DocAction.RevokeLine] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: [],
                AutoAuditParam: null,
                NumberRule: "test_int_inbound_no",
                DefaultNumberPattern: "TII-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: OutboundDocType,
                Name: "集成测试出库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_int_outbound",
                    "test_int_outbound_line",
                    "test_int_outbound_barcode",
                    typeof(TestIntOutboundHeader),
                    typeof(TestIntOutboundLine),
                    typeof(TestIntOutboundBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "计划出库数", IsTotalTarget: true),
                    new QtySlotSpec("executed_qty", "executed_qty", "已出库数", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockOutbound,
                        ChangeType: InventoryChangeTypes.SalesOutbound,
                        BarcodeAction: BarcodePostingActions.Issue),
                    [DocAction.Unexecute] = new(ReverseOnAction: true),
                    [DocAction.RevokeLine] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: [],
                AutoAuditParam: null,
                NumberRule: "test_int_outbound_no",
                DefaultNumberPattern: "TIO-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);
        }
    }

    private sealed class DocumentKernelAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public DocumentKernelAppFactory()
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
                    services.AddSingleton<IDocTypeDefinitionProvider, TestIntegrationDocTypeProvider>();
                    services.AddDocumentKernelServices();
                });
            });

            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(
                typeof(TestIntInboundHeader),
                typeof(TestIntInboundLine),
                typeof(TestIntInboundBarcode),
                typeof(TestIntOutboundHeader),
                typeof(TestIntOutboundLine),
                typeof(TestIntOutboundBarcode));
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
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
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new { tenantCode = "default", account = "admin", password = "Admin@123" });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static async Task<(string PageId, JsonElement PreviewData)> CreateAndPublishPageAsync(
        HttpClient client,
        string token,
        PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var previewRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/pages/{pageId}/publish-preview",
            token));
        previewRes.StatusCode.Should().Be(HttpStatusCode.OK, await previewRes.Content.ReadAsStringAsync());
        var previewData = (await previewRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        var pubRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/pages/{pageId}/publish",
            token,
            new { confirmDestructive = false }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return (pageId, previewData);
    }

    private static PageActionCollection BuildDocumentActions() =>
    [
        new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
        new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
        new() { Code = "view", Label = "查看", Sort = 3, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
        new() { Code = "delete", Label = "删除", Sort = 4, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "confirm", Label = "确认", Sort = 5, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "unconfirm", Label = "取消确认", Sort = 6, Scope = "batch", Handler = "builtin.flow.unconfirm", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "audit", Label = "审核", Sort = 7, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "unaudit", Label = "反审核", Sort = 8, Scope = "batch", Handler = "builtin.flow.unaudit", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "reject", Label = "驳回", Sort = 9, Scope = "row", Handler = "builtin.flow.reject", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "close", Label = "关闭", Sort = 10, Scope = "row", Handler = "builtin.flow.close", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "reopen", Label = "重新打开", Sort = 11, Scope = "row", Handler = "builtin.flow.reopen", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "execute", Label = "执行过账", Sort = 12, Scope = "row", Handler = "execute", Permission = "other", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "unexecute", Label = "反执行", Sort = 13, Scope = "row", Handler = "unexecute", Permission = "other", Enabled = true, BlockedWhenHeld = true },
        new() { Code = "revoke_line", Label = "撤销明细", Sort = 14, Scope = "row", Handler = "revokeLine", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true }
    ];

    private static PageConfig BuildSystemDocumentPageConfig(string pageCode, string name, string systemSource, bool withExtCarrier)
    {
        var headerFields = new List<FieldConfig>
        {
            new() { Code = "doc_no", Label = "单据编号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "lookup", Source = new() { Type = "options", Options = [] }, List = new() { Show = true } },
            new() { Code = "remark", Label = "备注", DataType = "text", Length = 500, Control = "textarea" }
        };

        // 覆盖 source 字段类型：lookup 在 PageConfigValidator 中需合法数据源或改用 input；此处使用 input 方便不依赖页面 lookup 约束
        headerFields[1] = new() { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "input", List = new() { Show = true } };

        if (withExtCarrier)
        {
            headerFields.Add(new()
            {
                Code = "carrier",
                Label = "承运商",
                DataType = "string",
                Length = 64,
                Control = "input",
                List = new() { Show = true, QuickFilter = true }
            });
        }

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = pageCode,
                Name = name,
                Category = "business",
                Storage = "system",
                SystemSource = systemSource,
                Layout = "masterDetail",
                Audit = "confirmAudit"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = headerFields
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "单据明细",
                    Kind = "edit",
                    Fields =
                    [
                        new() { Code = "material_id", Label = "物料", DataType = "string", Length = 32, Control = "input", Required = true },
                        new() { Code = "uom_id", Label = "计量单位", DataType = "string", Length = 32, Control = "input" },
                        new() { Code = "qty", Label = "数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true, Slot = "plan" },
                        new() { Code = "executed_qty", Label = "已执行数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Slot = "done" },
                        new() { Code = "warehouse_id", Label = "仓库", DataType = "string", Length = 32, Control = "input" },
                        new() { Code = "location_id", Label = "库位", DataType = "string", Length = 32, Control = "input" },
                        new() { Code = "lot_no", Label = "批号", DataType = "string", Length = 64, Control = "input" }
                    ]
                },
                new DetailTableConfig
                {
                    Code = "barcodes",
                    Title = "条码明细",
                    Kind = "record",
                    Fields =
                    [
                        new() { Code = "barcode_code", Label = "条码编号", DataType = "string", Length = 64, Control = "input", Required = true },
                        new() { Code = "qty", Label = "数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal" },
                        new() { Code = "lot_no", Label = "批号", DataType = "string", Length = 64, Control = "input" }
                    ]
                }
            ],
            Actions = BuildDocumentActions(),
            Menu = new PageMenuConfig { ParentId = "0", Sort = 60, Client = "All" }
        };
    }

    private static PageConfig BuildAutoSourceOrderPageConfig(string pageCode) => new()
    {
        Basic = new PageBasicConfig
        {
            Code = pageCode,
            Name = "测试来源通知单",
            Category = "source",
            Storage = "auto",
            Layout = "masterDetail",
            Audit = "confirmAudit"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new() { Code = "doc_no", Label = "通知单号", DataType = "string", Length = 64, Control = "serial", Default = new FieldDefaultConfig { Type = "serial" }, Required = true, Unique = true, List = new() { Show = true } }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "lines",
                Title = "明细",
                Kind = "edit",
                Fields =
                [
                    new() { Code = "material_id", Label = "物料", DataType = "string", Length = 32, Control = "input", Required = true },
                    new() { Code = "qty", Label = "计划数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true, Slot = "plan" },
                    new() { Code = "done_qty", Label = "已出库数量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Slot = "done" }
                ]
            }
        ],
        Actions =
        [
            new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
            new() { Code = "confirm", Label = "确认", Sort = 2, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true },
            new() { Code = "audit", Label = "审核", Sort = 3, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true }
        ],
        Menu = new PageMenuConfig { ParentId = "0", Sort = 59, Client = "All" }
    };

    [Fact]
    public async Task SystemBinding_And_DocumentKernel_ShouldShareSameCore_AcrossWebAndPda_WithExtColumnsAndTransitions()
    {
        using var app = new DocumentKernelAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        // 1. 验证 GET /api/v1/lowcode/system-sources 自动包含动态投影的两个单据类型数据源
        var sysSrcRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/system-sources", token));
        sysSrcRes.StatusCode.Should().Be(HttpStatusCode.OK, await sysSrcRes.Content.ReadAsStringAsync());
        var sysSources = (await sysSrcRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var sourceCodes = sysSources.EnumerateArray().Select(s => s.GetProperty("code").GetString()!).ToList();
        sourceCodes.Should().Contain(InboundDocType);
        sourceCodes.Should().Contain(OutboundDocType);

        var outMeta = sysSources.EnumerateArray().First(s => s.GetProperty("code").GetString() == OutboundDocType);
        outMeta.GetProperty("category").GetString().Should().Be("business");
        outMeta.GetProperty("auditMode").GetString().Should().Be("confirmAudit");
        outMeta.GetProperty("headerTable").GetString().Should().Be("test_int_outbound");
        outMeta.GetProperty("detailTables").EnumerateArray().Select(d => d.GetProperty("code").GetString())
            .Should().Contain(["lines", "barcodes"]);
        outMeta.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString())
            .Should().Contain(["builtin.new", "builtin.flow.confirm", "builtin.flow.audit", "execute", "unexecute", "revokeLine"]);

        // 2. 验证 GET /api/v1/documents/types
        var docTypesRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/documents/types", token));
        docTypesRes.StatusCode.Should().Be(HttpStatusCode.OK, await docTypesRes.Content.ReadAsStringAsync());
        var docTypes = (await docTypesRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        docTypes.EnumerateArray().Select(t => t.GetProperty("code").GetString())
            .Should().Contain([InboundDocType, OutboundDocType]);

        // 3. 准备基础主数据（物料、单位、仓库、库位、条码）
        long tenantId, userId, orgId;
        long uomId, matId, whId, locId;
        string barcodeCode = "BC-INT-001";
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (db.WithoutTenantFilter())
            {
                var tenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default");
                tenantId = tenant.Id;
                var adminUser = await db.Queryable<SysUser>().FirstAsync(u => u.TenantId == tenantId && u.Account == "admin");
                userId = adminUser.Id;
                orgId = adminUser.OrgId;
            }

            using (tenantCtx.Change(tenantId))
            {
                var uom = new MdUom { TenantId = tenantId, Code = "PCS", Name = "件", Precision = 0, Status = MasterDataStatus.Enabled };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var mat = new MdMaterial
                {
                    TenantId = tenantId,
                    Code = "MAT-INT-01",
                    Name = "集成测试物料",
                    StockUomId = uom.Id,
                    ControlType = MaterialControlTypes.Lot,
                    InspectMode = MaterialInspectModes.Exempt,
                    Status = MasterDataStatus.Enabled
                };
                await db.Insertable(mat).ExecuteCommandAsync();
                matId = mat.Id;

                var wh = new MdWarehouse { TenantId = tenantId, Code = "WH-INT", Name = "集成测试仓", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
                await db.Insertable(wh).ExecuteCommandAsync();
                whId = wh.Id;

                var loc = new MdLocation { TenantId = tenantId, WarehouseId = wh.Id, Code = "L-INT-01", Name = "库位01", Status = MasterDataStatus.Enabled };
                await db.Insertable(loc).ExecuteCommandAsync();
                locId = loc.Id;

                var bc = new BcBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = barcodeCode,
                    Kind = BarcodeKinds.Lot,
                    MaterialId = mat.Id,
                    LotNo = "LOT-INT-01",
                    Qty = 10m,
                    UomId = uom.Id,
                    FlowStatus = BarcodeFlowStatuses.Created,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = BarcodeQualityStatuses.Uninspected
                };
                await db.Insertable(bc).ExecuteCommandAsync();
            }
        }

        // 4. 创建并发布：来源单据（auto）+ 入库单（system）+ 出库单（system + ext_carrier 扩展列）
        await CreateAndPublishPageAsync(client, token, BuildAutoSourceOrderPageConfig("test_src_req"));
        await CreateAndPublishPageAsync(client, token, BuildSystemDocumentPageConfig(InboundDocType, "测试入库单", InboundDocType, withExtCarrier: false));
        var (_, outPubData) = await CreateAndPublishPageAsync(
            client,
            token,
            BuildSystemDocumentPageConfig(OutboundDocType, "测试出库单", OutboundDocType, withExtCarrier: true));

        // 校验仅对扩展列 ext_carrier 执行 DDL，不改动系统表结构
        var ddlChanges = outPubData.GetProperty("changes").EnumerateArray().ToList();
        ddlChanges.Should().ContainSingle(c =>
            c.GetProperty("changeType").GetString() == "AddColumn"
            && c.GetProperty("columnCode").GetString() == "ext_carrier"
            && c.GetProperty("physicalName").GetString() == "test_int_outbound");

        // 创建上游来源单并确认+审核
        var srcCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/test_src_req", token, new
        {
            lines = new[] { new { material_id = matId.ToString(), qty = 10m } }
        }));
        srcCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await srcCreateRes.Content.ReadAsStringAsync());
        var srcDoc = (await srcCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var srcIdStr = srcDoc.GetProperty("id").GetString()!;
        var srcLineIdStr = srcDoc.GetProperty("lines")[0].GetProperty("id").GetString()!;

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/test_src_req/{srcIdStr}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/test_src_req/{srcIdStr}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 配置 lc_transition：test_int_outbound 审核时回写 test_src_req.done_qty（触发进度计算与自动关闭）
        var ruleCfg = new TransitionRuleConfig
        {
            Code = "tr_src_to_out",
            Name = "通知单出库回写",
            Enabled = true,
            RequireSourceStatus = "audited",
            Sources = [new TransitionEndpointRef { Page = "test_src_req", Detail = "lines" }],
            Target = new TransitionTargetRef { Page = OutboundDocType, Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            OverLimit = new TransitionOverLimitSpec { Mode = "forbid" },
            Writebacks =
            [
                new TransitionWritebackSpec
                {
                    On = "audited",
                    Via = "source",
                    Page = "test_src_req",
                    Detail = "lines",
                    Field = "done_qty",
                    Op = "add",
                    From = "plan"
                }
            ]
        };

        var createTrRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/transitions", token, new { config = ruleCfg }));
        createTrRes.StatusCode.Should().Be(HttpStatusCode.OK, await createTrRes.Content.ReadAsStringAsync());

        // 5. 先测试低代码运行时新建出库单并审核：返回警告 "当前可用 0" 且不扣库存
        var outCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OutboundDocType}", token, new
        {
            warehouse_id = whId.ToString(),
            carrier = "顺丰速运",
            sourceLink = new
            {
                fromPage = "test_src_req",
                fromId = srcIdStr,
                ruleCode = "tr_src_to_out",
                lineLinks = new[]
                {
                    new { fromId = srcIdStr, fromLineId = srcLineIdStr, qty = 10m, targetRowIndex = 0 }
                }
            },
            lines = new[]
            {
                new
                {
                    material_id = matId.ToString(),
                    uom_id = uomId.ToString(),
                    qty = 10m,
                    warehouse_id = whId.ToString(),
                    location_id = locId.ToString(),
                    lot_no = "LOT-INT-01"
                }
            }
        }));
        outCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await outCreateRes.Content.ReadAsStringAsync());
        var outCreated = (await outCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var outIdStr = outCreated.GetProperty("id").GetString()!;
        var outId = long.Parse(outIdStr);
        outCreated.GetProperty("version").GetInt32().Should().Be(1);
        outCreated.GetProperty("carrier").GetString().Should().Be("顺丰速运");

        // 确认 -> 审核（此时库存为 0，应透传 "当前可用 0" 警告且不扣库存，并触发 lc_transition 回写）
        var outConfirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OutboundDocType}/{outIdStr}/actions/confirm", token, new { }));
        outConfirmRes.StatusCode.Should().Be(HttpStatusCode.OK, await outConfirmRes.Content.ReadAsStringAsync());

        var outAuditRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{OutboundDocType}/{outIdStr}/actions/audit", token, new { }));
        outAuditRes.StatusCode.Should().Be(HttpStatusCode.OK, await outAuditRes.Content.ReadAsStringAsync());
        outAuditRes.Headers.TryGetValues(DocumentSystemPageWriter.WarningsHeaderName, out var warnHeaderVals).Should().BeTrue();
        var auditWarnings = JsonSerializer.Deserialize<string[]>(warnHeaderVals!.First())!;
        auditWarnings.Should().Contain(w => w.Contains("当前可用 0", StringComparison.Ordinal));

        // 校验审核不动库存、ext_carrier 正常落库、以及 lc_transition 回写协同成功
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var balCount = await db.Queryable<InvBalance>().CountAsync();
                balCount.Should().Be(0);

                var outHeader = await db.Queryable<TestIntOutboundHeader>().FirstAsync(h => h.Id == outId);
                outHeader.DocStatus.Should().Be(DocStatuses.Audited);
                outHeader.Progress.Should().Be(DocProgresses.NotStarted);
                outHeader.Version.Should().Be(3); // 1(create) -> 2(confirm) -> 3(audit)

                var extCarrier = await db.Ado.GetStringAsync(
                    "SELECT \"ext_carrier\" FROM \"test_int_outbound\" WHERE \"id\" = @id",
                    new[] { new SugarParameter("@id", outId) });
                extCarrier.Should().Be("顺丰速运");
            }
        }

        // 检查上游来源单被 lc_transition 回写后进度=2、自动关闭(doc_status=3)
        var srcAfterAuditRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/test_src_req/{srcIdStr}", token));
        srcAfterAuditRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var srcAfterAudit = (await srcAfterAuditRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        srcAfterAudit.GetProperty("progress").GetInt32().Should().Be(2);
        srcAfterAudit.GetProperty("docStatus").GetInt32().Should().Be(3);
        srcAfterAudit.GetProperty("lines")[0].GetProperty("done_qty").GetDecimal().Should().Be(10m);

        // 6. 通过 Web 低代码动作创建、确认、审核并执行入库单（绑定条码过账），然后通过 DocumentsController 扫码 + 反执行
        var inCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}", token, new
        {
            warehouse_id = whId.ToString(),
            lines = new[]
            {
                new
                {
                    material_id = matId.ToString(),
                    uom_id = uomId.ToString(),
                    qty = 10m,
                    warehouse_id = whId.ToString(),
                    location_id = locId.ToString(),
                    lot_no = "LOT-INT-01"
                }
            }
        }));
        inCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await inCreateRes.Content.ReadAsStringAsync());
        var inCreated = (await inCreateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var inIdStr = inCreated.GetProperty("id").GetString()!;
        var inId = long.Parse(inIdStr);
        var inLineId = long.Parse(inCreated.GetProperty("lines")[0].GetProperty("id").GetString()!);

        // 先通过 DocumentsController 扫码校验（模拟 PDA 扫码确认物料匹配）
        var scanRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/documents/{InboundDocType}/scan", token, new
        {
            scanValue = barcodeCode,
            documentId = inId,
            lineId = inLineId
        }));
        scanRes.StatusCode.Should().Be(HttpStatusCode.OK, await scanRes.Content.ReadAsStringAsync());
        var scanData = (await scanRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        scanData.GetProperty("matchedLineId").GetString().Should().Be(inLineId.ToString());

        // 将条码记录绑定到入库单，并通过 Web 低代码确认+审核+执行入库过账
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenantId))
            {
                await db.Insertable(new TestIntInboundBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    HeaderId = inId,
                    LineId = inLineId,
                    Sort = 1,
                    BarcodeCode = barcodeCode,
                    MaterialId = matId,
                    LotNo = "LOT-INT-01",
                    Qty = 10m,
                    WarehouseId = whId,
                    LocationId = locId,
                    Version = 1
                }).ExecuteCommandAsync();
            }
        }

        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{inIdStr}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{inIdStr}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var inExecRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{InboundDocType}/{inIdStr}/actions/execute",
            token,
            new { },
            idempotencyKey: "web-exec-in-001"));
        inExecRes.StatusCode.Should().Be(HttpStatusCode.OK, await inExecRes.Content.ReadAsStringAsync());
        var inExecData = (await inExecRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        inExecData.GetProperty("progress").GetInt32().Should().Be(DocProgresses.Completed);
        inExecData.GetProperty("postingId").GetString().Should().NotBeNullOrEmpty();

        // 验证入库库存与条码状态
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == matId && b.WarehouseId == whId && b.LocationId == locId);
                bal.Should().NotBeNull();
                bal!.OnHand.Should().Be(10m);

                var bc = await db.Queryable<BcBarcode>().FirstAsync(b => b.Code == barcodeCode);
                bc.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
                bc.LocationId.Should().Be(locId);

                var inLine = await db.Queryable<TestIntInboundLine>().FirstAsync(l => l.Id == inLineId);
                inLine.ExecutedQty.Should().Be(10m);
                inLine.Progress.Should().Be(DocProgresses.Completed);
            }
        }

        // 7. 直接通过 IDocumentCommands（模拟 PDA）执行出库单过账，验证与 Web 共用同一内核且保留 ext_carrier
        using (var scope = app.Factory.Services.CreateScope())
        {
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var httpAccessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            httpAccessor.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("sub", userId.ToString()),
                    new Claim("tenant_id", tenantId.ToString()),
                    new Claim("org_id", orgId.ToString()),
                    new Claim("account", "admin"),
                    new Claim("is_tenant_admin", "true")
                ], "test"))
            };
            using (tenantCtx.Change(tenantId))
            {
                var commands = scope.ServiceProvider.GetRequiredService<IDocumentCommands>();
                var pdaExecOut = await commands.ExecuteActionAsync(new DocumentActionRequest
                {
                    DocType = OutboundDocType,
                    DocumentId = outId,
                    Action = DocAction.Execute,
                    IdempotencyKey = "pda-exec-out-001"
                });

                pdaExecOut.PostingId.Should().NotBeNull();
                pdaExecOut.Document.Progress.Should().Be(DocProgresses.Completed);
                pdaExecOut.Document.Lines[0].ExecutedQty.Should().Be(10m);
                pdaExecOut.Document.ExtraFields["ext_carrier"].Should().Be("顺丰速运");
            }
        }

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == matId && b.WarehouseId == whId && b.LocationId == locId);
                bal!.OnHand.Should().Be(0m);
            }
        }

        // 8. 通过 Web 低代码动作反执行出库单，验证冲回库存且 ext_carrier 保留
        var webUnexecOut = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{OutboundDocType}/{outIdStr}/actions/unexecute",
            token,
            new { },
            idempotencyKey: "web-unexec-out-001"));
        webUnexecOut.StatusCode.Should().Be(HttpStatusCode.OK, await webUnexecOut.Content.ReadAsStringAsync());
        var webUnexecOutData = (await webUnexecOut.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        webUnexecOutData.GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);
        webUnexecOutData.GetProperty("reversedPostingId").GetString().Should().NotBeNullOrEmpty();

        // 9. 通过 DocumentsController（模拟 PDA HTTP）反执行入库单并验证幂等重放与库存/条码/Progress 冲回
        var docUnexecIn = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/documents/{InboundDocType}/{inIdStr}/actions/unexecute",
            token,
            new { opinion = "PDA冲销入库" },
            idempotencyKey: "doc-ctrl-unexec-in-001"));
        docUnexecIn.StatusCode.Should().Be(HttpStatusCode.OK, await docUnexecIn.Content.ReadAsStringAsync());
        var docUnexecInData = (await docUnexecIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        docUnexecInData.GetProperty("reversedPostingId").GetString().Should().NotBeNullOrEmpty();
        docUnexecInData.GetProperty("document").GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);

        // 幂等重放
        var replayUnexecIn = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/documents/{InboundDocType}/{inIdStr}/actions/unexecute",
            token,
            new { opinion = "PDA冲销入库" },
            idempotencyKey: "doc-ctrl-unexec-in-001"));
        replayUnexecIn.StatusCode.Should().Be(HttpStatusCode.OK);
        replayUnexecIn.Headers.TryGetValues("X-Idempotent-Replayed", out var replayHeader).Should().BeTrue();
        replayHeader!.First().Should().Be("true");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var bal = await db.Queryable<InvBalance>()
                    .FirstAsync(b => b.MaterialId == matId && b.WarehouseId == whId && b.LocationId == locId);
                bal!.OnHand.Should().Be(0m);

                var bc = await db.Queryable<BcBarcode>().FirstAsync(b => b.Code == barcodeCode);
                bc.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);

                var inLine = await db.Queryable<TestIntInboundLine>().FirstAsync(l => l.Id == inLineId);
                inLine.ExecutedQty.Should().Be(0m);
                inLine.Progress.Should().Be(DocProgresses.NotStarted);

                var outRow = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{OutboundDocType}/{outIdStr}", token));
                outRow.StatusCode.Should().Be(HttpStatusCode.OK);
                var outJson = (await outRow.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
                outJson.GetProperty("carrier").GetString().Should().Be("顺丰速运");
                outJson.GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);
                outJson.GetProperty("lines")[0].GetProperty("executed_qty").GetDecimal().Should().Be(0m);
            }
        }
    }

    [Fact]
    public async Task SystemBinding_Update_OptimisticLock_RevokeLine_And_Delete_ShouldNotDoubleIncrementVersion()
    {
        using var app = new DocumentKernelAppFactory();
        var client = app.CreateClient();
        var token = await LoginAsync(client);

        long tenantId, uomId, matId, whId, locId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (db.WithoutTenantFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default")).Id;
            }

            using (tenantCtx.Change(tenantId))
            {
                var uom = new MdUom { TenantId = tenantId, Code = "EA", Name = "个", Precision = 0, Status = MasterDataStatus.Enabled };
                await db.Insertable(uom).ExecuteCommandAsync();
                uomId = uom.Id;

                var mat = new MdMaterial
                {
                    TenantId = tenantId,
                    Code = "MAT-UPD-01",
                    Name = "更新测试物料",
                    StockUomId = uom.Id,
                    ControlType = MaterialControlTypes.Item,
                    InspectMode = MaterialInspectModes.Exempt,
                    Status = MasterDataStatus.Enabled
                };
                await db.Insertable(mat).ExecuteCommandAsync();
                matId = mat.Id;

                var wh = new MdWarehouse { TenantId = tenantId, Code = "WH-UPD", Name = "更新测试仓", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
                await db.Insertable(wh).ExecuteCommandAsync();
                whId = wh.Id;

                var loc = new MdLocation { TenantId = tenantId, WarehouseId = wh.Id, Code = "L-UPD-01", Name = "更新库位", Status = MasterDataStatus.Enabled };
                await db.Insertable(loc).ExecuteCommandAsync();
                locId = loc.Id;
            }
        }

        await CreateAndPublishPageAsync(client, token, BuildSystemDocumentPageConfig(InboundDocType, "测试入库单", InboundDocType, withExtCarrier: true));

        // 1. 新建入库单（version = 1）
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}", token, new
        {
            warehouse_id = whId.ToString(),
            carrier = "京东物流",
            lines = new[]
            {
                new { material_id = matId.ToString(), uom_id = uomId.ToString(), qty = 5m, warehouse_id = whId.ToString(), location_id = locId.ToString() }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var created = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var idStr = created.GetProperty("id").GetString()!;
        created.GetProperty("version").GetInt32().Should().Be(1);
        created.GetProperty("carrier").GetString().Should().Be("京东物流");

        // 2. 过期版本号返回 409
        var staleRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{InboundDocType}/{idStr}", token, new
        {
            version = 99,
            warehouse_id = whId.ToString(),
            carrier = "不应成功",
            lines = new[]
            {
                new { material_id = matId.ToString(), uom_id = uomId.ToString(), qty = 8m, warehouse_id = whId.ToString(), location_id = locId.ToString() }
            }
        }));
        staleRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 3. 正确版本号更新后仅自增一次（version = 2），ext_carrier 同步更新
        var updRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/{InboundDocType}/{idStr}", token, new
        {
            version = 1,
            warehouse_id = whId.ToString(),
            carrier = "德邦快递",
            lines = new[]
            {
                new { material_id = matId.ToString(), uom_id = uomId.ToString(), qty = 8m, warehouse_id = whId.ToString(), location_id = locId.ToString() }
            }
        }));
        updRes.StatusCode.Should().Be(HttpStatusCode.OK, await updRes.Content.ReadAsStringAsync());
        var updated = (await updRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updated.GetProperty("version").GetInt32().Should().Be(2);
        updated.GetProperty("carrier").GetString().Should().Be("德邦快递");
        var lineIdStr = updated.GetProperty("lines")[0].GetProperty("id").GetString()!;

        // 4. 确认 -> 审核 -> 执行 -> revokeLine（撤销明细）
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{idStr}/actions/confirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{idStr}/actions/audit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{idStr}/actions/execute", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var revokeRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            $"/api/v1/lc/{InboundDocType}/{idStr}/actions/revoke_line",
            token,
            new { payload = new { lineId = lineIdStr, reason = "录入数量有误撤销" } }));
        revokeRes.StatusCode.Should().Be(HttpStatusCode.OK, await revokeRes.Content.ReadAsStringAsync());
        var revokeData = (await revokeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        revokeData.GetProperty("progress").GetInt32().Should().Be(DocProgresses.NotStarted);
        revokeData.GetProperty("reversedPostingId").GetString().Should().NotBeNullOrEmpty();

        // 5. 反审核 -> 取消确认 -> 软删除
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{idStr}/actions/unaudit", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/{InboundDocType}/{idStr}/actions/unconfirm", token, new { })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/{InboundDocType}", token, new { ids = new[] { idStr } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/{InboundDocType}/{idStr}", token)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
