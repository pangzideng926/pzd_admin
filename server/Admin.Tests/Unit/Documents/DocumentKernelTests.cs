using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Core;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.Documents;

public sealed class DocumentKernelTests
{
    // ==================== 仅在测试中构造的临时单据实体 ====================

    [SugarTable("test_doc_inbound")]
    private sealed class TestInboundHeader : WmsDocumentHeaderBase
    {
        [SugarColumn(ColumnName = "ext_source_tag", Length = 64, IsNullable = true)]
        public string? ExtSourceTag { get; set; }
    }

    [SugarTable("test_doc_inbound_line")]
    private sealed class TestInboundLine : WmsDocumentLineBase { }

    [SugarTable("test_doc_inbound_barcode")]
    private sealed class TestInboundBarcode : WmsDocumentBarcodeBase { }

    [SugarTable("test_doc_outbound")]
    private sealed class TestOutboundHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_doc_outbound_line")]
    private sealed class TestOutboundLine : WmsDocumentLineBase { }

    [SugarTable("test_doc_outbound_barcode")]
    private sealed class TestOutboundBarcode : WmsDocumentBarcodeBase { }

    [SugarTable("test_doc_receive")]
    private sealed class TestReceiveHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_doc_receive_line")]
    private sealed class TestReceiveLine : WmsDocumentLineBase { }

    [SugarTable("test_doc_receive_barcode")]
    private sealed class TestReceiveBarcode : WmsDocumentBarcodeBase { }

    [SugarTable("test_doc_move")]
    private sealed class TestMoveHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_doc_move_line")]
    private sealed class TestMoveLine : WmsDocumentLineBase { }

    [SugarTable("test_doc_move_barcode")]
    private sealed class TestMoveBarcode : WmsDocumentBarcodeBase { }

    [SugarTable("test_doc_transfer")]
    private sealed class TestTransferHeader : WmsDocumentHeaderBase { }

    [SugarTable("test_doc_transfer_line")]
    private sealed class TestTransferLine : WmsDocumentLineBase { }

    [SugarTable("test_doc_transfer_barcode")]
    private sealed class TestTransferBarcode : WmsDocumentBarcodeBase { }

    // ==================== 测试基础设施与替身 ====================

    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId { get; set; } = 4001L;
        public long? TenantId { get; set; } = 1L;
        public long? OrgId { get; set; } = 10L;
        public string? Account => "doc_tester";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin { get; set; }
        public bool IsTenantAdmin => true;
        public string? Jti => "doc-test-jti";
    }

    private sealed class TestPermissionProvider : IPermissionProvider
    {
        public HashSet<string> GrantedPermissions { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlySet<string>> GetPermissionsAsync(
            long userId,
            long tenantId,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<string>>(GrantedPermissions);
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class TestParamDefinitionProvider : IParamDefinitionProvider
    {
        public IEnumerable<ParamDefinition> GetDefinitions()
        {
            yield return new ParamDefinition(
                Key: "test.auto_audit_inbound",
                Name: "测试入库保存即审核",
                Module: "单据测试",
                ValueType: ParamValueTypes.Bool,
                DefaultValue: "false",
                Scopes: [ParamScopeTypes.Global, ParamScopeTypes.Warehouse]);
        }
    }

    private sealed class RecordingExtension : IDocumentExtension
    {
        public string Code => "ext.test_recorder";
        public List<string> Events { get; } = [];

        public Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
        {
            Events.Add($"BeforeSave:{context.Definition.Code}");
            return Task.CompletedTask;
        }

        public Task AfterSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
        {
            Events.Add($"AfterSave:{context.Definition.Code}");
            return Task.CompletedTask;
        }

        public Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
        {
            Events.Add($"Before:{context.Action}:{context.Definition.Code}");
            return Task.CompletedTask;
        }

        public Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
        {
            Events.Add($"After:{context.Action}:{context.Definition.Code}");
            return Task.CompletedTask;
        }
    }

    private sealed class TestDocTypeProvider : IDocTypeDefinitionProvider
    {
        public const string InboundCode = "test_inbound";
        public const string OutboundCode = "test_outbound";
        public const string ReceiveCode = "test_receive";
        public const string MoveCode = "test_move";
        public const string TransferOutCode = "test_transfer_out";
        public const string TransferInCode = "test_transfer_in";

        public IEnumerable<DocTypeDefinition> GetDefinitions()
        {
            yield return new DocTypeDefinition(
                Code: InboundCode,
                Name: "测试入库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_inbound",
                    "test_doc_inbound_line",
                    "test_doc_inbound_barcode",
                    typeof(TestInboundHeader),
                    typeof(TestInboundLine),
                    typeof(TestInboundBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "计划数量", IsTotalTarget: true),
                    new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Audit] = new(
                        PostingMode: DocPostingMode.StockInbound,
                        ChangeType: InventoryChangeTypes.PurchaseInbound,
                        BarcodeAction: BarcodePostingActions.Putaway,
                        SupportsAutoAudit: true),
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockInbound,
                        ChangeType: InventoryChangeTypes.PurchaseInbound,
                        BarcodeAction: BarcodePostingActions.Putaway),
                    [DocAction.Unexecute] = new(ReverseOnAction: true),
                    [DocAction.Unaudit] = new(ReverseOnAction: true),
                    [DocAction.RevokeLine] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: ["ext.test_recorder"],
                AutoAuditParam: "test.auto_audit_inbound",
                NumberRule: "test_inbound_no",
                DefaultNumberPattern: "TIN-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: OutboundCode,
                Name: "测试出库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_outbound",
                    "test_doc_outbound_line",
                    "test_doc_outbound_barcode",
                    typeof(TestOutboundHeader),
                    typeof(TestOutboundLine),
                    typeof(TestOutboundBarcode)),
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
                        BarcodeAction: BarcodePostingActions.Issue,
                        SupportsAutoAudit: true),
                    [DocAction.Unexecute] = new(ReverseOnAction: true),
                    [DocAction.RevokeLine] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                    new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: ["ext.test_recorder"],
                AutoAuditParam: null,
                NumberRule: "test_outbound_no",
                DefaultNumberPattern: "TOUT-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: ReceiveCode,
                Name: "测试暂收单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_receive",
                    "test_doc_receive_line",
                    "test_doc_receive_barcode",
                    typeof(TestReceiveHeader),
                    typeof(TestReceiveLine),
                    typeof(TestReceiveBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "暂收数量", IsTotalTarget: true),
                    new QtySlotSpec("received_qty", "received_qty", "已暂收数量"),
                    new QtySlotSpec("executed_qty", "executed_qty", "已执行数量", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.BarcodeOnly,
                        BarcodeAction: BarcodePostingActions.Receive,
                        BarcodeFlowStatus: BarcodeFlowStatuses.Received),
                    [DocAction.Unexecute] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                    new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
                ],
                Extensions: ["ext.test_recorder"],
                AutoAuditParam: null,
                NumberRule: "test_receive_no",
                DefaultNumberPattern: "TRCV-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: MoveCode,
                Name: "测试移库单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_move",
                    "test_doc_move_line",
                    "test_doc_move_barcode",
                    typeof(TestMoveHeader),
                    typeof(TestMoveLine),
                    typeof(TestMoveBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots:
                [
                    new QtySlotSpec("qty", "qty", "移库数量", IsTotalTarget: true),
                    new QtySlotSpec("executed_qty", "executed_qty", "已移库数量", IsExecutionTarget: true)
                ],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockMove,
                        ChangeType: InventoryChangeTypes.MoveOut,
                        BarcodeAction: BarcodePostingActions.Move),
                    [DocAction.Unexecute] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.SameWarehouseOnly),
                    new GateBinding(DocGateStage.Execute, DocumentGateCodes.SameWarehouseOnly)
                ],
                Extensions: ["ext.test_recorder"],
                AutoAuditParam: null,
                NumberRule: "test_move_no",
                DefaultNumberPattern: "TMOV-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: TransferOutCode,
                Name: "测试调出单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_transfer",
                    "test_doc_transfer_line",
                    "test_doc_transfer_barcode",
                    typeof(TestTransferHeader),
                    typeof(TestTransferLine),
                    typeof(TestTransferBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots: [new QtySlotSpec("qty", "qty", "调出数量", IsTotalTarget: true)],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockTransitOut,
                        ChangeType: InventoryChangeTypes.TransferOut),
                    [DocAction.RevokeLine] = new(ReverseOnAction: true)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.DiffWarehouseRequired)
                ],
                Extensions: ["ext.test_recorder"],
                AutoAuditParam: null,
                NumberRule: "test_tout_no",
                DefaultNumberPattern: "TTO-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);

            yield return new DocTypeDefinition(
                Code: TransferInCode,
                Name: "测试调入单",
                Category: DocCategory.Business,
                AuditMode: DocAuditMode.ConfirmAudit,
                Tables: new DocTables(
                    "test_doc_transfer",
                    "test_doc_transfer_line",
                    "test_doc_transfer_barcode",
                    typeof(TestTransferHeader),
                    typeof(TestTransferLine),
                    typeof(TestTransferBarcode)),
                States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
                Slots: [new QtySlotSpec("qty", "qty", "调入数量", IsTotalTarget: true)],
                Execution: new Dictionary<DocAction, ExecutionSpec>
                {
                    [DocAction.Execute] = new(
                        PostingMode: DocPostingMode.StockTransitIn,
                        ChangeType: InventoryChangeTypes.TransferIn)
                },
                Gates:
                [
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                    new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse)
                ],
                Extensions: [],
                AutoAuditParam: null,
                NumberRule: "test_tin_no",
                DefaultNumberPattern: "TTI-{yyyyMMdd}-{seq:4}",
                SupportsProgress: true);
        }
    }

    private sealed class DocumentTestScope : IDisposable
    {
        private readonly SqliteConnection _keepAlive;
        private readonly ServiceProvider _sp;
        private readonly IDisposable _tenantScope;

        public ISqlSugarClient Db { get; }
        public ICurrentTenant Tenant { get; }
        public TestCurrentUser User { get; }
        public TestPermissionProvider Permissions { get; }
        public IMemoryCache Cache { get; }
        public IParamResolver ParamResolver { get; }
        public IInventoryPostingKernel PostingKernel { get; }
        public IBarcodePostingApplier BarcodeApplier { get; }
        public IDocumentCommands Commands { get; }
        public RecordingExtension Recorder { get; }
        public ChannelBackgroundLogQueue LogQueue { get; }
        public MutableTimeProvider Clock { get; }

        public DocumentTestScope(long tenantId = 1L, DateTimeOffset? initialUtc = null)
        {
            var dbName = $"doc_kernel_{Guid.NewGuid():N}";
            var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(connStr);
            _keepAlive.Open();

            var services = new ServiceCollection();
            var timeProvider = new MutableTimeProvider(initialUtc ?? new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
            Clock = timeProvider;
            var testUser = new TestCurrentUser { TenantId = tenantId };
            var testPerms = new TestPermissionProvider();
            var recorder = new RecordingExtension();
            var logQueue = new ChannelBackgroundLogQueue();

            services.Configure<DatabaseOptions>(opt =>
            {
                opt.DbType = "Sqlite";
                opt.ConnectionString = connStr;
                opt.EnableSqlLog = false;
            });

            services.AddMemoryCache();
            services.AddSingleton<TimeProvider>(timeProvider);
            services.AddScoped<ICurrentUser>(_ => testUser);
            services.AddScoped<ICurrentTenant, TenantContext>();
            services.AddScoped<IDataScopeContext, DataScopeContext>();
            services.AddSingleton<IPermissionProvider>(testPerms);
            services.AddSingleton<IDbLockManager, DbLockManager>();
            services.AddSingleton<IBackgroundLogQueue>(logQueue);
            services.AddAdminSqlSugar();

            services.AddSingleton<IParamDefinitionProvider, TestParamDefinitionProvider>();
            services.AddScoped<IParamResolver, ParamResolver>();
            services.AddScoped<ISerialNumberGenerator>(sp =>
                new SerialNumberGenerator(sp.GetRequiredService<ISqlSugarClient>(), timeProvider));
            services.AddScoped<IUomConversionService, UomConversionService>();
            services.AddScoped<ILocationFreezeChecker>(sp =>
                new DefaultLocationFreezeChecker(sp.GetRequiredService<ISqlSugarClient>()));
            services.AddScoped<IFifoService, FifoService>();
            services.AddScoped<IBarcodePostingApplier, BarcodePostingApplier>();
            services.AddScoped<IContainerService>(sp => new ContainerService(
                sp.GetRequiredService<ISqlSugarClient>(),
                sp.GetRequiredService<IDbLockManager>(),
                sp.GetRequiredService<ISerialNumberGenerator>(),
                sp.GetRequiredService<ICurrentUser>(),
                sp.GetRequiredService<ICurrentTenant>(),
                sp.GetRequiredService<IParamResolver>(),
                timeProvider));
            services.AddScoped<IScanResolverService, ScanResolverService>();
            services.AddScoped<IInventoryFreezeService, InventoryFreezeService>();
            services.AddScoped<IInventoryPostingKernel, InventoryPostingKernel>();
            services.AddScoped<IStockExecution, StockExecutionService>();

            services.AddSingleton<IDocTypeDefinitionProvider, TestDocTypeProvider>();
            services.AddSingleton<IDocTypeRegistry, DocTypeRegistry>();
            services.AddScoped<DocumentRepository>();
            services.AddSingleton<IDocumentExtension>(recorder);

            services.AddScoped<IDocumentGate, LinesNotEmptyGate>();
            services.AddScoped<IDocumentGate, MaterialEnabledGate>();
            services.AddScoped<IDocumentGate, LotRequiredGate>();
            services.AddScoped<IDocumentGate, LocationBelongsToWarehouseGate>();
            services.AddScoped<IDocumentGate, SameWarehouseOnlyGate>();
            services.AddScoped<IDocumentGate, DiffWarehouseRequiredGate>();
            services.AddScoped<IDocumentGate, BarcodeMatchesLineGate>();
            services.AddScoped<IDocumentGate, StockAvailableWarnOnAuditGate>();
            services.AddScoped<IDocumentGate, UomPrecisionGate>();
            services.AddScoped<IDocumentGate, NoSourcePermissionGate>();

            services.AddScoped<IDocumentCommands, DocumentCommandService>();

            _sp = services.BuildServiceProvider();
            Db = _sp.GetRequiredService<ISqlSugarClient>();
            Tenant = _sp.GetRequiredService<ICurrentTenant>();
            User = testUser;
            Permissions = testPerms;
            Cache = _sp.GetRequiredService<IMemoryCache>();
            ParamResolver = _sp.GetRequiredService<IParamResolver>();
            PostingKernel = _sp.GetRequiredService<IInventoryPostingKernel>();
            BarcodeApplier = _sp.GetRequiredService<IBarcodePostingApplier>();
            Commands = _sp.GetRequiredService<IDocumentCommands>();
            Recorder = recorder;
            LogQueue = logQueue;
            _tenantScope = Tenant.Change(tenantId);

            Db.CodeFirst.InitTables(
                typeof(SysUser),
                typeof(SysSerialRule),
                typeof(SysSerialCounter),
                typeof(SysParamDef),
                typeof(SysParamValue),
                typeof(LcHold),
                typeof(LcOpinion),
                typeof(LcRevokeLog),
                typeof(LcCommandRequest),
                typeof(TestInboundHeader),
                typeof(TestInboundLine),
                typeof(TestInboundBarcode),
                typeof(TestOutboundHeader),
                typeof(TestOutboundLine),
                typeof(TestOutboundBarcode),
                typeof(TestReceiveHeader),
                typeof(TestReceiveLine),
                typeof(TestReceiveBarcode),
                typeof(TestMoveHeader),
                typeof(TestMoveLine),
                typeof(TestMoveBarcode),
                typeof(TestTransferHeader),
                typeof(TestTransferLine),
                typeof(TestTransferBarcode));

            MasterDataSchemaMigrator.InitializeTables(Db);
            BarcodeSchemaMigrator.InitializeTables(Db);
            InventorySchemaMigrator.InitializeTables(Db);

            ParamDefinitionSynchronizer.SyncAsync(
                Db,
                _sp.GetServices<IParamDefinitionProvider>()).GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            _tenantScope.Dispose();
            _sp.Dispose();
            _keepAlive.Dispose();
            SqliteConnection.ClearAllPools();
        }
    }

    private sealed record SeedData(
        MdUom IntUom,
        MdUom DecUom,
        MdMaterial LotMaterial,
        MdMaterial ItemMaterial,
        MdWarehouse Wh1,
        MdLocation Loc1,
        MdLocation Loc2,
        MdWarehouse Wh2,
        MdLocation Wh2Loc1);

    private static async Task<SeedData> SeedMasterDataAsync(ISqlSugarClient db)
    {
        var intUom = new MdUom { Code = "PCS", Name = "件", Precision = 0, Status = MasterDataStatus.Enabled };
        var decUom = new MdUom { Code = "KG", Name = "千克", Precision = 2, Status = MasterDataStatus.Enabled };
        await db.Insertable(new List<MdUom> { intUom, decUom }).ExecuteCommandAsync();

        var lotMat = new MdMaterial
        {
            Code = "MAT-001",
            Name = "测试批号物料",
            StockUomId = intUom.Id,
            ControlType = MaterialControlTypes.Lot,
            InspectMode = MaterialInspectModes.Exempt,
            Status = MasterDataStatus.Enabled
        };
        var itemMat = new MdMaterial
        {
            Code = "MAT-002",
            Name = "测试品号物料",
            StockUomId = decUom.Id,
            ControlType = MaterialControlTypes.Item,
            InspectMode = MaterialInspectModes.Exempt,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(new List<MdMaterial> { lotMat, itemMat }).ExecuteCommandAsync();

        var wh1 = new MdWarehouse { Code = "WH-01", Name = "一厂主仓", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
        var wh2 = new MdWarehouse { Code = "WH-02", Name = "二厂分仓", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
        await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

        var loc1 = new MdLocation { WarehouseId = wh1.Id, Code = "L-01", Name = "A区01", Status = MasterDataStatus.Enabled };
        var loc2 = new MdLocation { WarehouseId = wh1.Id, Code = "L-02", Name = "A区02", Status = MasterDataStatus.Enabled };
        var wh2Loc1 = new MdLocation { WarehouseId = wh2.Id, Code = "L-21", Name = "B区01", Status = MasterDataStatus.Enabled };
        await db.Insertable(new List<MdLocation> { loc1, loc2, wh2Loc1 }).ExecuteCommandAsync();

        return new SeedData(intUom, decUom, lotMat, itemMat, wh1, loc1, loc2, wh2, wh2Loc1);
    }

    private static async Task<BcBarcode> SeedBarcodeAsync(
        ISqlSugarClient db,
        string code,
        long materialId,
        long uomId,
        string? lotNo,
        decimal qty,
        string flowStatus = BarcodeFlowStatuses.Created,
        long? warehouseId = null,
        long? locationId = null)
    {
        var bc = new BcBarcode
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = 1L,
            Code = code,
            Kind = string.IsNullOrWhiteSpace(lotNo) ? BarcodeKinds.Unit : BarcodeKinds.Lot,
            MaterialId = materialId,
            LotNo = lotNo,
            Qty = qty,
            UomId = uomId,
            FlowStatus = flowStatus,
            ValidStatus = BarcodeValidStatuses.Normal,
            QualityStatus = BarcodeQualityStatuses.Uninspected,
            WarehouseId = warehouseId,
            LocationId = locationId
        };
        await db.Insertable(bc).ExecuteCommandAsync();
        return bc;
    }

    // ==================== TDD 用例 ====================

    [Fact]
    public async Task Save_ShouldGenerateSerialDocNo_AndReplayIdempotently()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var agg = new DocumentAggregate
        {
            WarehouseId = seed.Wh1.Id,
            Remark = "首批入库",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ext_source_tag"] = "PDA-01"
            }
        };
        agg.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 10m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-20261130-01"
        });

        var first = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = agg,
            IdempotencyKey = "save-inbound-001"
        });

        first.Duplicated.Should().BeFalse();
        first.AutoAudited.Should().BeFalse();
        first.Document.DocNo.Should().StartWith("TIN-");
        first.Document.DocStatus.Should().Be(DocStatuses.Draft);
        first.Document.Progress.Should().Be(DocProgresses.NotStarted);
        first.Document.Lines.Should().HaveCount(1);

        var loaded = await scope.Commands.GetByIdAsync(TestDocTypeProvider.InboundCode, first.Document.Id);
        loaded.Should().NotBeNull();
        loaded!.DocNo.Should().Be(first.Document.DocNo);
        loaded.ExtraFields["ext_source_tag"].Should().Be("PDA-01");

        var replay = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = new DocumentAggregate(),
            IdempotencyKey = "save-inbound-001"
        });

        replay.Duplicated.Should().BeTrue();
        replay.Document.Id.Should().Be(first.Document.Id);
        replay.Document.DocNo.Should().Be(first.Document.DocNo);
    }

    [Fact]
    public async Task Save_WithAutoAuditParamEnabled_ShouldConfirmAuditAndPostInboundInSameTransaction()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        await scope.Db.Insertable(new SysParamValue
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = 1L,
            Key = "test.auto_audit_inbound",
            ScopeType = ParamScopeTypes.Global,
            ScopeId = 0,
            Value = "true"
        }).ExecuteCommandAsync();
        scope.ParamResolver.InvalidateCache(1L);

        var bc = await SeedBarcodeAsync(scope.Db, "L-IN-001", seed.LotMaterial.Id, seed.IntUom.Id, "LOT-A1", 20m);

        var agg = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        var line = agg.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 20m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-A1"
        });
        agg.AddBarcode(new DocumentBarcodeRecord
        {
            LineId = line.Id,
            BarcodeId = bc.Id,
            BarcodeCode = bc.Code,
            MaterialId = seed.LotMaterial.Id,
            LotNo = "LOT-A1",
            Qty = 20m
        });

        var res = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = agg,
            IdempotencyKey = "auto-audit-001"
        });

        res.AutoAudited.Should().BeTrue();
        res.Document.AutoAudit.Should().BeTrue();
        res.Document.DocStatus.Should().Be(DocStatuses.Audited);
        res.Document.Progress.Should().Be(DocProgresses.Completed);
        res.PostingId.Should().NotBeNull();
        res.Document.Lines[0].ExecutedQty.Should().Be(20m);

        var bal = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.LotMaterial.Id && b.LocationId == seed.Loc1.Id && b.LotNo == "LOT-A1")
            .FirstAsync();
        bal.Should().NotBeNull();
        bal!.OnHand.Should().Be(20m);

        var updatedBc = await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bc.Id).FirstAsync();
        updatedBc.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        updatedBc.LocationId.Should().Be(seed.Loc1.Id);
    }

    [Fact]
    public async Task OutboundAudit_ShouldEmitAvailableQtyWarningWithoutBlocking_EvenWhenStockInsufficient()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 先入库 15 件可用库存
        await scope.PostingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "seed-bal-out-warn",
            SourcePage = "seed",
            SourceId = 1,
            Action = "in",
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(seed.LotMaterial.Id, seed.Wh1.Id, seed.Loc1.Id, "LOT-W1"),
                    15m,
                    InventoryChangeTypes.OtherInbound)
            ]
        });

        // 建一张需求 50 件（大于可用 15）的出库单
        var agg = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        agg.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 50m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-W1"
        });

        var saved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            Document = agg
        });

        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        });

        // 审核阶段不拦截且必须产生 "当前可用 15" 警告，且不动库存
        var audited = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit
        });

        audited.Document.DocStatus.Should().Be(DocStatuses.Audited);
        audited.Document.Progress.Should().Be(DocProgresses.NotStarted);
        audited.PostingId.Should().BeNull();
        audited.Warnings.Should().Contain(w => w.Contains("当前可用 15"));
    }

    [Fact]
    public async Task OutboundExecuteAndUnexecute_ShouldPostStock_UpdateProgress_AndBlockReversalWhenInsufficient()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 1. 先入库 30 件（非空库存）
        await scope.PostingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "seed-out-exec-1",
            SourcePage = "seed",
            SourceId = 2,
            Action = "in",
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(seed.LotMaterial.Id, seed.Wh1.Id, seed.Loc1.Id, "LOT-EX1"),
                    30m,
                    InventoryChangeTypes.OtherInbound)
            ]
        });

        // 2. 创建并审核出库单（10 件）
        var outDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        var line = outDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 10m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-EX1"
        });

        var saved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            Document = outDoc
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit
        });

        // 3. 部分执行（先出库 4 件）-> Progress 应为 Partial(1)
        var partialExec = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Execute,
            LineId = line.Id,
            Qty = 4m,
            IdempotencyKey = "exec-part-1"
        });

        partialExec.PostingId.Should().NotBeNull();
        partialExec.Document.Progress.Should().Be(DocProgresses.Partial);
        partialExec.Document.Lines[0].ExecutedQty.Should().Be(4m);
        partialExec.Document.Lines[0].Progress.Should().Be(DocProgresses.Partial);

        // 4. 再执行剩余 6 件 -> Progress 应为 Completed(2)
        var fullExec = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Execute,
            IdempotencyKey = "exec-part-2"
        });

        fullExec.PostingId.Should().NotBeNull();
        fullExec.Document.Progress.Should().Be(DocProgresses.Completed);
        fullExec.Document.Lines[0].ExecutedQty.Should().Be(10m);

        var balAfterOut = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.LotMaterial.Id && b.LocationId == seed.Loc1.Id && b.LotNo == "LOT-EX1")
            .FirstAsync();
        balAfterOut.OnHand.Should().Be(20m);

        // 5. 反执行冲销出库 -> 库存恢复至 30 件
        var reversed = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Unexecute,
            IdempotencyKey = "unexec-out-1"
        });

        reversed.ReversedPostingId.Should().NotBeNull();
        reversed.Document.Progress.Should().Be(DocProgresses.NotStarted);
        reversed.Document.Lines[0].ExecutedQty.Should().Be(0m);

        var balAfterReverse = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.LotMaterial.Id && b.LocationId == seed.Loc1.Id && b.LotNo == "LOT-EX1")
            .FirstAsync();
        balAfterReverse.OnHand.Should().Be(30m);

        // 6. 校验入库反执行库存不足 422 拦截
        var inDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        inDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 10m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc2.Id,
            LotNo = "LOT-IN-REV"
        });
        var savedIn = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = inDoc
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            DocumentId = savedIn.Document.Id,
            Action = DocAction.Confirm
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            DocumentId = savedIn.Document.Id,
            Action = DocAction.Audit
        });

        // 消耗掉 Loc2 全部 10 件库存
        await scope.PostingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "consume-loc2-10",
            SourcePage = "seed",
            SourceId = 99,
            Action = "out",
            Commands =
            [
                PostingCommand.Out(
                    new InventoryDimensionKey(seed.LotMaterial.Id, seed.Wh1.Id, seed.Loc2.Id, "LOT-IN-REV"),
                    10m,
                    InventoryChangeTypes.OtherOutbound)
            ]
        });

        var act = () => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            DocumentId = savedIn.Document.Id,
            Action = DocAction.Unexecute,
            IdempotencyKey = "unexec-in-fail"
        });

        var ex = await act.Should().ThrowAsync<BizException>();
        ex.Which.Code.Should().Be(422);
        ex.Which.Message.Should().Contain("库存不足");
    }

    [Fact]
    public async Task ReceiveDocument_ShouldOnlyUpdateBarcodeToReceived_WithoutWritingInventory()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);
        var bc = await SeedBarcodeAsync(scope.Db, "L-RCV-001", seed.LotMaterial.Id, seed.IntUom.Id, "LOT-RCV", 25m);

        var rcvDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        var line = rcvDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 25m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-RCV"
        });
        rcvDoc.AddBarcode(new DocumentBarcodeRecord
        {
            LineId = line.Id,
            BarcodeId = bc.Id,
            BarcodeCode = bc.Code,
            MaterialId = seed.LotMaterial.Id,
            LotNo = "LOT-RCV",
            Qty = 25m
        });

        var saved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.ReceiveCode,
            Document = rcvDoc
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.ReceiveCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.ReceiveCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit
        });

        var exec = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.ReceiveCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Execute
        });

        exec.PostingId.Should().BeNull();
        exec.Document.Progress.Should().Be(DocProgresses.Completed);
        exec.Document.Lines[0].ReceivedQty.Should().Be(25m);

        // 条码流转状态变为 received
        var updatedBc = await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bc.Id).FirstAsync();
        updatedBc.FlowStatus.Should().Be(BarcodeFlowStatuses.Received);

        // 绝对不写库存与库存流水
        var balCount = await scope.Db.Queryable<InvBalance>().CountAsync();
        var ledgerCount = await scope.Db.Queryable<InvLedger>().CountAsync();
        balCount.Should().Be(0);
        ledgerCount.Should().Be(0);

        // 反执行暂收将条码回退至 created
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.ReceiveCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Unexecute
        });
        var revertedBc = await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bc.Id).FirstAsync();
        revertedBc.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);
    }

    [Fact]
    public async Task SameWarehouseOnlyGate_ShouldBlockCrossWarehouseMoveWith422()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var moveDoc = new DocumentAggregate
        {
            WarehouseId = seed.Wh1.Id,
            ToWarehouseId = seed.Wh2.Id
        };
        moveDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            UomId = seed.DecUom.Id,
            Qty = 5m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            ToWarehouseId = seed.Wh2.Id,
            ToLocationId = seed.Wh2Loc1.Id
        });

        var act = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.MoveCode,
            Document = moveDoc
        });

        var ex = await act.Should().ThrowAsync<BizException>();
        ex.Which.Code.Should().Be(422);
        ex.Which.Message.Should().Contain("同仓移库不允许跨仓库");
    }

    [Fact]
    public async Task LotRequiredAndUomPrecisionGates_ShouldBlockInvalidInputsWith422()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 1. 批号管控物料缺少批号 -> 422
        var missingLotDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        missingLotDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 5m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = null
        });

        var lotAct = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = missingLotDoc
        });
        var lotEx = await lotAct.Should().ThrowAsync<BizException>();
        lotEx.Which.Code.Should().Be(422);
        lotEx.Which.Message.Should().Contain("批号");

        // 2. 单位精度超限（PCS Precision=0，传入 5.5）-> 422
        var badPrecisionDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        badPrecisionDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id,
            UomId = seed.IntUom.Id,
            Qty = 5.5m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-OK"
        });

        var precAct = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = badPrecisionDoc
        });
        var precEx = await precAct.Should().ThrowAsync<BizException>();
        precEx.Which.Code.Should().Be(422);
        precEx.Which.Message.Should().Contain("精度");
    }

    [Fact]
    public async Task ScanAsync_WhenScannedMaterialMismatchesOrder_ShouldThrowClearChineseMessage422()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var wrongBarcode = await SeedBarcodeAsync(
            scope.Db,
            "U-WRONG-002",
            seed.ItemMaterial.Id,
            seed.DecUom.Id,
            null,
            1m);

        var orderDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
        var line = orderDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.LotMaterial.Id, // 订单要求 MAT-001
            UomId = seed.IntUom.Id,
            Qty = 1m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            LotNo = "LOT-001"
        });

        var saved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = orderDoc
        });

        var act = () => scope.Commands.ScanAsync(new DocumentScanRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            DocumentId = saved.Document.Id,
            LineId = line.Id,
            ScanValue = wrongBarcode.Code
        });

        var ex = await act.Should().ThrowAsync<BizException>();
        ex.Which.Code.Should().Be(422);
        ex.Which.Message.Should().Contain("扫到的物料是 MAT-002");
        ex.Which.Message.Should().Contain("与订单物料不符");
    }

    [Fact]
    public async Task Reject_NoSourcePermission_Hold_And_OptimisticLock_ShouldEnforceKernelContracts()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var doc = new DocumentAggregate
        {
            NoSource = true,
            WarehouseId = seed.Wh1.Id
        };
        var line = doc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            UomId = seed.DecUom.Id,
            Qty = 2m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id
        });

        var saved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            Document = doc
        });

        // 1. 乐观并发冲突 409
        var conflictAct = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            Document = saved.Document,
            ExpectedVersion = 99
        });
        var conflictEx = await conflictAct.Should().ThrowAsync<BizException>();
        conflictEx.Which.Code.Should().Be(409);

        // 2. 确认后驳回必须写原因并落 lc_opinion
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        });

        var rejected = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Reject,
            Opinion = "数量需复核"
        });
        rejected.Document.DocStatus.Should().Be(DocStatuses.Draft);

        var opinionRow = await scope.Db.Queryable<LcOpinion>()
            .Where(o => o.PageCode == TestDocTypeProvider.OutboundCode && o.RecordId == saved.Document.Id)
            .FirstAsync();
        opinionRow.Should().NotBeNull();
        opinionRow!.Opinion.Should().Be("数量需复核");

        // 3. 再次确认后尝试无源审核：缺少 lc:test_outbound:action:audit_no_source 应 403
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        });

        var noPermAct = () => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit
        });
        var noPermEx = await noPermAct.Should().ThrowAsync<BizException>();
        noPermEx.Which.Code.Should().Be(403);

        // 授予权限后审核放行
        scope.Permissions.GrantedPermissions.Add($"lc:{TestDocTypeProvider.OutboundCode}:action:audit_no_source");
        var audited = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit
        });
        audited.Document.DocStatus.Should().Be(DocStatuses.Audited);

        // 4. 挂起拦截
        await scope.Db.Insertable(new LcHold
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = 1L,
            PageCode = TestDocTypeProvider.OutboundCode,
            RecordId = saved.Document.Id,
            Reason = "财务冻结核查",
            HeldBy = 4001L,
            HeldAt = DateTime.UtcNow,
            IsActive = true
        }).ExecuteCommandAsync();

        var heldAct = () => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.OutboundCode,
            DocumentId = saved.Document.Id,
            Action = DocAction.Execute,
            LineId = line.Id
        });
        var heldEx = await heldAct.Should().ThrowAsync<BizException>();
        heldEx.Which.Code.Should().Be(422);
        heldEx.Which.Message.Should().Contain("挂起");

        // 扩展点 Before/After 钩子确认被调用
        scope.Recorder.Events.Should().Contain($"BeforeSave:{TestDocTypeProvider.OutboundCode}");
        scope.Recorder.Events.Should().Contain($"AfterSave:{TestDocTypeProvider.OutboundCode}");
        scope.Recorder.Events.Should().Contain($"Before:{DocAction.Audit}:{TestDocTypeProvider.OutboundCode}");
        scope.Recorder.Events.Should().Contain($"After:{DocAction.Audit}:{TestDocTypeProvider.OutboundCode}");
    }

    [Fact]
    public async Task TransitTransfer_DiffWarehouseGate_RevokeLine_And_Delete_ShouldWorkEndToEnd()
    {
        using var scope = new DocumentTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 先在 Wh1 Loc1 入库 20 件
        await scope.PostingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "seed-transit-20",
            SourcePage = "seed",
            SourceId = 77,
            Action = "in",
            Commands =
            [
                PostingCommand.In(
                    new InventoryDimensionKey(seed.ItemMaterial.Id, seed.Wh1.Id, seed.Loc1.Id, string.Empty),
                    20m,
                    InventoryChangeTypes.OtherInbound)
            ]
        });

        // 1. gate.diff_warehouse_required：同仓调拨被拦截
        var sameWhDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id, ToWarehouseId = seed.Wh1.Id };
        sameWhDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            Qty = 5m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            ToWarehouseId = seed.Wh1.Id
        });
        var diffWhAct = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            Document = sameWhDoc
        });
        var diffWhEx = await diffWhAct.Should().ThrowAsync<BizException>();
        diffWhEx.Which.Code.Should().Be(422);

        // 2. gate.location_belongs_to_warehouse：Wh2Loc1 不属于 Wh1 拦截
        var wrongLocDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id, ToWarehouseId = seed.Wh2.Id };
        wrongLocDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            Qty = 5m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Wh2Loc1.Id,
            ToWarehouseId = seed.Wh2.Id
        });
        var locAct = () => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            Document = wrongLocDoc
        });
        var locEx = await locAct.Should().ThrowAsync<BizException>();
        locEx.Which.Code.Should().Be(422);

        // 3. 合法仓间调出 -> 调入 -> 撤销调出前先测草稿删除
        var draftDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id, ToWarehouseId = seed.Wh2.Id };
        draftDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            Qty = 8m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            ToWarehouseId = seed.Wh2.Id
        });
        var savedDraft = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            Document = draftDoc
        });
        await scope.Commands.DeleteAsync(TestDocTypeProvider.TransferOutCode, savedDraft.Document.Id);
        (await scope.Commands.GetByIdAsync(TestDocTypeProvider.TransferOutCode, savedDraft.Document.Id)).Should().BeNull();

        // 4. 正式调拨调出与 RevokeLine 撤销明细
        var toutDoc = new DocumentAggregate { WarehouseId = seed.Wh1.Id, ToWarehouseId = seed.Wh2.Id };
        var toutLine = toutDoc.AddLine(new DocumentLine
        {
            MaterialId = seed.ItemMaterial.Id,
            Qty = 8m,
            WarehouseId = seed.Wh1.Id,
            LocationId = seed.Loc1.Id,
            ToWarehouseId = seed.Wh2.Id
        });
        var savedTout = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            Document = toutDoc
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            DocumentId = savedTout.Document.Id,
            Action = DocAction.Confirm
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            DocumentId = savedTout.Document.Id,
            Action = DocAction.Audit
        });

        var execTout = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            DocumentId = savedTout.Document.Id,
            Action = DocAction.Execute
        });
        execTout.Document.Lines[0].InTransitId.Should().NotBeNull();

        // 撤销明细 -> 冲销在途 & 写 lc_revoke_log
        var revoked = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = TestDocTypeProvider.TransferOutCode,
            DocumentId = savedTout.Document.Id,
            Action = DocAction.RevokeLine,
            LineId = toutLine.Id,
            Reason = "调拨路线变更"
        });
        revoked.Document.Lines[0].ExecutedQty.Should().Be(0m);
        revoked.Document.Progress.Should().Be(DocProgresses.NotStarted);

        var revokeLog = await scope.Db.Queryable<LcRevokeLog>()
            .Where(r => r.PageCode == TestDocTypeProvider.TransferOutCode && r.LineId == toutLine.Id)
            .FirstAsync();
        revokeLog.Should().NotBeNull();
        revokeLog!.Reason.Should().Be("调拨路线变更");

        var balRestored = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.ItemMaterial.Id && b.WarehouseId == seed.Wh1.Id && b.LocationId == seed.Loc1.Id)
            .FirstAsync();
        balRestored.OnHand.Should().Be(20m);
    }

    [Fact]
    public async Task Save_IdempotencyKey_WithFrozenHistoricalTimeProvider_ShouldReplayAndExpireByInjectedClock()
    {
        var frozenStart = new DateTimeOffset(2025, 1, 15, 8, 0, 0, TimeSpan.Zero);
        using var scope = new DocumentTestScope(initialUtc: frozenStart);
        var seed = await SeedMasterDataAsync(scope.Db);

        DocumentAggregate BuildDoc()
        {
            var doc = new DocumentAggregate { WarehouseId = seed.Wh1.Id };
            doc.AddLine(new DocumentLine
            {
                MaterialId = seed.LotMaterial.Id,
                UomId = seed.IntUom.Id,
                Qty = 5m,
                WarehouseId = seed.Wh1.Id,
                LocationId = seed.Loc1.Id,
                LotNo = "LOT-CLK-01"
            });
            return doc;
        }

        var first = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = BuildDoc(),
            IdempotencyKey = "doc-clock-001"
        });
        first.Duplicated.Should().BeFalse();

        var req = await scope.Db.Queryable<LcCommandRequest>()
            .Where(r => r.PageCode == TestDocTypeProvider.InboundCode && r.IdempotencyKey == "doc-clock-001")
            .FirstAsync();
        req.Should().NotBeNull();
        req!.ExpireAt.Should().Be(frozenStart.UtcDateTime.AddHours(24));

        // +1h 仍在有效期内 -> 命中幂等重放
        scope.Clock.Advance(TimeSpan.FromHours(1));
        var replay = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = BuildDoc(),
            IdempotencyKey = "doc-clock-001"
        });
        replay.Duplicated.Should().BeTrue();
        replay.Document.Id.Should().Be(first.Document.Id);

        // 再推进 +24h（累计 +25h）-> 幂等过期，重新生成第 2 张单据
        scope.Clock.Advance(TimeSpan.FromHours(24));
        var second = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = TestDocTypeProvider.InboundCode,
            Document = BuildDoc(),
            IdempotencyKey = "doc-clock-001"
        });
        second.Duplicated.Should().BeFalse();
        second.Document.Id.Should().NotBe(first.Document.Id);
    }
}
