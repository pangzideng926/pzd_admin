using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.Warehouse;

public sealed class PurchaseFlowDomainTests
{
    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId { get; set; } = 5001L;
        public long? TenantId { get; set; } = 1L;
        public long? OrgId { get; set; } = 10L;
        public string? Account => "pur_tester";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin { get; set; }
        public bool IsTenantAdmin => false;
        public string? Jti => "pur-test-jti";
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
    }

    private sealed class PurchaseTestScope : IDisposable
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string? _tempFilePath;
        private readonly ServiceProvider _sp;
        private readonly IDisposable _tenantScope;
        private readonly long _tenantId;
        private readonly MutableTimeProvider _timeProvider;

        public string ConnectionString { get; }
        public ISqlSugarClient Db { get; }
        public TestCurrentUser User { get; }
        public TestPermissionProvider Permissions { get; }
        public IParamResolver ParamResolver { get; }
        public IInventoryPostingKernel PostingKernel { get; }
        public IDocumentCommands Commands { get; }
        public IDocTypeRegistry Registry { get; }

        public PurchaseTestScope(long tenantId = 1L, bool useFileDb = false)
        {
            _tenantId = tenantId;
            _timeProvider = new MutableTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

            if (useFileDb)
            {
                _tempFilePath = Path.Combine(Path.GetTempPath(), $"pur_flow_test_{Guid.NewGuid():N}.db");
                ConnectionString = $"Data Source={_tempFilePath};Mode=ReadWriteCreate;Cache=Shared;Pooling=False";
            }
            else
            {
                var dbName = $"pur_flow_{Guid.NewGuid():N}";
                ConnectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            }

            _keepAlive = new SqliteConnection(ConnectionString);
            _keepAlive.Open();

            User = new TestCurrentUser { TenantId = tenantId };
            Permissions = new TestPermissionProvider();
            _sp = BuildProvider(User, Permissions);

            Db = _sp.GetRequiredService<ISqlSugarClient>();
            ParamResolver = _sp.GetRequiredService<IParamResolver>();
            PostingKernel = _sp.GetRequiredService<IInventoryPostingKernel>();
            Commands = _sp.GetRequiredService<IDocumentCommands>();
            Registry = _sp.GetRequiredService<IDocTypeRegistry>();
            _tenantScope = _sp.GetRequiredService<ICurrentTenant>().Change(tenantId);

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
                typeof(LcDocLink));

            MasterDataSchemaMigrator.InitializeTables(Db);
            BarcodeSchemaMigrator.InitializeTables(Db);
            InventorySchemaMigrator.InitializeTables(Db);
            PurchaseSchemaMigrator.InitializeTables(Db);

            ParamDefinitionSynchronizer.SyncAsync(
                Db,
                _sp.GetServices<IParamDefinitionProvider>()).GetAwaiter().GetResult();
        }

        public ServiceProvider BuildIndependentServiceProvider()
            => BuildProvider(new TestCurrentUser { TenantId = _tenantId }, Permissions);

        private ServiceProvider BuildProvider(ICurrentUser user, IPermissionProvider perms)
        {
            var services = new ServiceCollection();
            services.Configure<DatabaseOptions>(opt =>
            {
                opt.DbType = "Sqlite";
                opt.ConnectionString = ConnectionString;
                opt.EnableSqlLog = false;
            });

            services.AddMemoryCache();
            services.AddSingleton<TimeProvider>(_timeProvider);
            services.AddScoped<ICurrentUser>(_ => user);
            services.AddScoped<ICurrentTenant, TenantContext>();
            services.AddScoped<IDataScopeContext, DataScopeContext>();
            services.AddSingleton<IPermissionProvider>(perms);
            services.AddSingleton<IDbLockManager, DbLockManager>();
            services.AddSingleton<IBackgroundLogQueue, ChannelBackgroundLogQueue>();
            services.AddAdminSqlSugar();

            services.AddSingleton<IParamDefinitionProvider, MasterDataParamDefinitionProvider>();
            services.AddScoped<IParamResolver, ParamResolver>();
            services.AddScoped<ISerialNumberGenerator>(sp =>
                new SerialNumberGenerator(sp.GetRequiredService<ISqlSugarClient>(), _timeProvider));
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
                _timeProvider));
            services.AddScoped<IScanResolverService, ScanResolverService>();
            services.AddScoped<IInventoryFreezeService, InventoryFreezeService>();
            services.AddScoped<IInventoryPostingKernel, InventoryPostingKernel>();
            services.AddScoped<IStockExecution, StockExecutionService>();

            services.AddPurchaseServices();
            services.AddDocumentKernelServices();

            return services.BuildServiceProvider();
        }

        public void Dispose()
        {
            _tenantScope.Dispose();
            _sp.Dispose();
            _keepAlive.Dispose();
            SqliteConnection.ClearAllPools();
            if (_tempFilePath is not null && File.Exists(_tempFilePath))
            {
                try { File.Delete(_tempFilePath); } catch { /* 忽略临时文件占用 */ }
            }
        }
    }

    private sealed record SeedData(
        MdPartner Supplier,
        MdUom PcsUom,
        MdMaterialCategory RootCategory,
        MdMaterialCategory SubCategory,
        MdMaterial ExemptMat,
        MdMaterial RequiredMat,
        MdMaterial StrictMat,
        MdWarehouse MainWh,
        MdLocation LocA1,
        MdLocation LocA2,
        QmInspectItem InspectItem,
        QmDefect Defect);

    private static async Task<SeedData> SeedMasterDataAsync(ISqlSugarClient db)
    {
        var supplier = new MdPartner
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "SUP-001",
            Name = "测试供应商A",
            IsSupplier = true,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(supplier).ExecuteCommandAsync();

        var uom = new MdUom
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "PCS",
            Name = "件",
            Precision = 0,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(uom).ExecuteCommandAsync();

        var rootCatId = SnowFlakeSingle.Instance.NextId();
        var rootCat = new MdMaterialCategory
        {
            Id = rootCatId,
            ParentId = 0,
            Code = "CAT-ROOT",
            Name = "原材料",
            TreePath = $"/{rootCatId}/",
            Status = MasterDataStatus.Enabled
        };
        var subCatId = SnowFlakeSingle.Instance.NextId();
        var subCat = new MdMaterialCategory
        {
            Id = subCatId,
            ParentId = rootCatId,
            Code = "CAT-SUB",
            Name = "紧固件",
            TreePath = $"/{rootCatId}/{subCatId}/",
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(new List<MdMaterialCategory> { rootCat, subCat }).ExecuteCommandAsync();

        var exemptMat = new MdMaterial
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "MAT-EXEMPT",
            Name = "免检物料",
            CategoryId = subCat.Id,
            StockUomId = uom.Id,
            ControlType = MaterialControlTypes.Item,
            InspectMode = MaterialInspectModes.Exempt,
            Status = MasterDataStatus.Enabled
        };
        var requiredMat = new MdMaterial
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "MAT-REQ",
            Name = "需检物料",
            CategoryId = subCat.Id,
            StockUomId = uom.Id,
            ControlType = MaterialControlTypes.Lot,
            InspectMode = MaterialInspectModes.Required,
            Status = MasterDataStatus.Enabled
        };
        var strictMat = new MdMaterial
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "MAT-STRICT",
            Name = "严控物料",
            CategoryId = subCat.Id,
            StockUomId = uom.Id,
            ControlType = MaterialControlTypes.Lot,
            InspectMode = MaterialInspectModes.Strict,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(new List<MdMaterial> { exemptMat, requiredMat, strictMat }).ExecuteCommandAsync();

        var wh = new MdWarehouse
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "WH-MAIN",
            Name = "原料主仓",
            Type = WarehouseTypes.Normal,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(wh).ExecuteCommandAsync();

        var loc1 = new MdLocation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            WarehouseId = wh.Id,
            Code = "LOC-A1",
            Name = "A1库位",
            Status = MasterDataStatus.Enabled
        };
        var loc2 = new MdLocation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            WarehouseId = wh.Id,
            Code = "LOC-A2",
            Name = "A2库位",
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(new List<MdLocation> { loc1, loc2 }).ExecuteCommandAsync();

        var inspectItem = new QmInspectItem
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "INSP-SIZE",
            Name = "外观与尺寸检查",
            Kind = InspectItemKinds.Count,
            IsKey = true,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(inspectItem).ExecuteCommandAsync();

        await db.Insertable(new List<MdMaterialInspect>
        {
            new()
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                HeaderId = requiredMat.Id,
                Sort = 1,
                InspectItemId = inspectItem.Id,
                SamplingMode = MaterialSamplingModes.Percent,
                SamplingValue = 10m
            },
            new()
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                HeaderId = strictMat.Id,
                Sort = 1,
                InspectItemId = inspectItem.Id,
                SamplingMode = MaterialSamplingModes.Fixed,
                SamplingValue = 5m
            }
        }).ExecuteCommandAsync();

        var defectCat = new QmDefectCategory
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = "DC-01",
            Name = "外观不良",
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(defectCat).ExecuteCommandAsync();

        var defect = new QmDefect
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            CategoryId = defectCat.Id,
            Code = "DEF-SCRATCH",
            Name = "表面划伤",
            Level = DefectLevels.Major,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(defect).ExecuteCommandAsync();

        return new SeedData(supplier, uom, rootCat, subCat, exemptMat, requiredMat, strictMat, wh, loc1, loc2, inspectItem, defect);
    }

    private static async Task<BcBarcode> SeedBarcodeAsync(
        ISqlSugarClient db,
        string code,
        long materialId,
        long uomId,
        string? lotNo,
        decimal qty)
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
            FlowStatus = BarcodeFlowStatuses.Created,
            ValidStatus = BarcodeValidStatuses.Normal,
            QualityStatus = BarcodeQualityStatuses.Uninspected
        };
        await db.Insertable(bc).ExecuteCommandAsync();
        return bc;
    }

    private static async Task<DocumentAggregate> CreateAndAuditAsync(
        IDocumentCommands commands,
        string docType,
        DocumentAggregate doc,
        string keyPrefix)
    {
        var saved = await commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = docType,
            Document = doc,
            IdempotencyKey = $"{keyPrefix}-save"
        });
        await commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = docType,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm,
            IdempotencyKey = $"{keyPrefix}-confirm"
        });
        var audited = await commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = docType,
            DocumentId = saved.Document.Id,
            Action = DocAction.Audit,
            IdempotencyKey = $"{keyPrefix}-audit"
        });
        return audited.Document;
    }

    // ==================== 1. 注册表与 Schema ====================

    [Fact]
    public void PurchaseRegistry_ShouldRegisterAll7DocTypes_AndInitialize22Tables()
    {
        using var scope = new PurchaseTestScope();
        var defs = scope.Registry.GetAll();
        defs.Select(d => d.Code).Should().BeEquivalentTo(PurchaseDocTypes.All);

        foreach (var table in new[]
        {
            PurchaseTables.OrderHeader, PurchaseTables.OrderLine, PurchaseTables.OrderBarcode,
            PurchaseTables.DeliveryHeader, PurchaseTables.DeliveryLine, PurchaseTables.DeliveryBarcode,
            PurchaseTables.ReceiveHeader, PurchaseTables.ReceiveLine, PurchaseTables.ReceiveBarcode,
            PurchaseTables.IqcHeader, PurchaseTables.IqcLine, PurchaseTables.IqcBarcode, PurchaseTables.IqcItem,
            PurchaseTables.ReceiptHeader, PurchaseTables.ReceiptLine, PurchaseTables.ReceiptBarcode,
            PurchaseTables.TempReceiptHeader, PurchaseTables.TempReceiptLine, PurchaseTables.TempReceiptBarcode,
            PurchaseTables.ReturnHeader, PurchaseTables.ReturnLine, PurchaseTables.ReturnBarcode
        })
        {
            scope.Db.DbMaintenance.IsAnyTable(table, false).Should().BeTrue($"物理表 {table} 必须存在");
        }
    }

    // ==================== 2. P1 + 采购订单审核只读 + 自动关闭 + 反审核恢复 ====================

    [Fact]
    public async Task P1_OrderToReceipt_ShouldEnforceOrderReadonly_AutoCloseOrder_AndReopenOnUnaudit()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var orderAgg = new DocumentAggregate
        {
            PartnerId = seed.Supplier.Id,
            WarehouseId = seed.MainWh.Id,
            Remark = "初始订单"
        };
        orderAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["unit_price"] = 12.5m,
                ["amount"] = 1250m
            }
        });

        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, orderAgg, "p1-ord");
        var orderLine = order.Lines[0];

        // 审核后修改数量/单价/供应商均必须 422 拦截
        var editQty = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        editQty.Lines[0].Qty = 120m;
        var exQty = await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Order,
            Document = editQty,
            ExpectedVersion = editQty.Version
        })).Should().ThrowAsync<BizException>();
        exQty.Which.HttpStatusCode.Should().Be(422);
        exQty.Which.Message.Should().Contain("采购订单审核后数量、单价、供应商只读");

        var editPrice = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        editPrice.Lines[0].ExtraFields["unit_price"] = 99m;
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Order,
            Document = editPrice,
            ExpectedVersion = editPrice.Version
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        var editPartner = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        editPartner.PartnerId = seed.Supplier.Id + 999;
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Order,
            Document = editPartner,
            ExpectedVersion = editPartner.Version
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // 第一次 P1 入库 60
        var r1Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        r1Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 60m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = orderLine.Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, r1Agg, "p1-r1");

        var ordAfterR1 = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfterR1.DocStatus.Should().Be(DocStatuses.Audited);
        ordAfterR1.Progress.Should().Be(DocProgresses.Partial);
        ordAfterR1.Lines[0].ExecutedQty.Should().Be(60m);

        // 第二次 P1 入库 40 -> 订单全部入完自动关闭
        var r2Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        r2Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 40m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = orderLine.Id
        });
        var r2 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, r2Agg, "p1-r2");

        var ordAfterR2 = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfterR2.DocStatus.Should().Be(DocStatuses.Closed);
        ordAfterR2.Progress.Should().Be(DocProgresses.Completed);
        ordAfterR2.ClosedAt.Should().NotBeNull();
        ordAfterR2.Lines[0].ExecutedQty.Should().Be(100m);

        var bal = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.ExemptMat.Id && b.LocationId == seed.LocA1.Id)
            .FirstAsync();
        bal!.OnHand.Should().Be(100m);

        // 反审核 r2 -> 库存冲回 40，订单恢复 Audited + Partial
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            DocumentId = r2.Id,
            Action = DocAction.Unaudit,
            IdempotencyKey = "p1-r2-unaudit"
        });

        var balAfterRev = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.ExemptMat.Id && b.LocationId == seed.LocA1.Id)
            .FirstAsync();
        balAfterRev!.OnHand.Should().Be(60m);

        var ordAfterRev = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfterRev.DocStatus.Should().Be(DocStatuses.Audited);
        ordAfterRev.Progress.Should().Be(DocProgresses.Partial);
        ordAfterRev.ClosedAt.Should().BeNull();
        ordAfterRev.Lines[0].ExecutedQty.Should().Be(60m);
    }

    // ==================== 3. P2 + 严控拦截与需检提示 ====================

    [Fact]
    public async Task P2_DeliveryToReceipt_And_InspectModePath_ShouldBlockStrict_AndWarnRequired()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 创建含严控、需检、免检三行物料的采购订单
        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var lStrict = ordAgg.AddLine(new DocumentLine { MaterialId = seed.StrictMat.Id, UomId = seed.PcsUom.Id, Qty = 10m, LotNo = "LOT-S1" });
        var lReq = ordAgg.AddLine(new DocumentLine { MaterialId = seed.RequiredMat.Id, UomId = seed.PcsUom.Id, Qty = 20m, LotNo = "LOT-R1" });
        var lExempt = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 30m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "p2-ord");

        // 严控物料走 P1 直接入库 -> 422 拦截
        var strictDirect = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        strictDirect.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 10m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-S1",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = lStrict.Id
        });
        var exStrict = await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = strictDirect
        })).Should().ThrowAsync<BizException>();
        exStrict.Which.HttpStatusCode.Should().Be(422);
        exStrict.Which.Message.Should().Contain("严控物料必须先走暂收与来料检验");

        // 需检物料走 P1 直接入库 -> 允许保存与审核，但产生 Warnings 提示
        var reqDirect = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        reqDirect.AddLine(new DocumentLine
        {
            MaterialId = seed.RequiredMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 20m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-R1",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = lReq.Id
        });
        var reqSaved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = reqDirect
        });
        reqSaved.Warnings.Should().Contain(w => w.Contains("需检物料建议先暂收检验"));

        // 免检物料走 P2（订单 -> 送货单 -> 采购入库）
        var dlvAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var dlvLine = dlvAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 30m,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = lExempt.Id
        });
        var dlv = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Delivery, dlvAgg, "p2-dlv");

        var rcpAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcpAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 30m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA2.Id,
            SourcePage = PurchaseDocTypes.Delivery,
            SourceId = dlv.Id,
            SourceLineId = dlvLine.Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcpAgg, "p2-rcp");

        var dlvAfter = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Delivery, dlv.Id))!;
        dlvAfter.Lines[0].ExecutedQty.Should().Be(30m);
        dlvAfter.Progress.Should().Be(DocProgresses.Completed);

        var ordAfter = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfter.Lines.Single(l => l.Id == lExempt.Id).ExecutedQty.Should().Be(30m);
        ordAfter.Lines.Single(l => l.Id == lExempt.Id).ReceivedQty.Should().Be(30m);
    }

    // ==================== 4. P3 & P4 暂收与暂收入库 ====================

    [Fact]
    public async Task P3_And_P4_Receive_ShouldOnlyUpdateBarcodeWithoutStock_AndTempReceiptPostsAndWritesBackChain()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var l1 = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 25m });
        var l2 = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 15m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "p34-ord");

        // P3: order -> delivery -> receive -> temp_receipt
        var dlvAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var dlvLine = dlvAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 25m,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = l1.Id
        });
        var dlv = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Delivery, dlvAgg, "p3-dlv");

        var bcP3 = await SeedBarcodeAsync(scope.Db, "BC-P3-01", seed.ExemptMat.Id, seed.PcsUom.Id, null, 25m);
        var rcvP3Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcvP3Line = rcvP3Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 25m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Delivery,
            SourceId = dlv.Id,
            SourceLineId = dlvLine.Id
        });
        rcvP3Agg.AddBarcode(new DocumentBarcodeRecord
        {
            LineId = rcvP3Line.Id,
            BarcodeId = bcP3.Id,
            BarcodeCode = bcP3.Code,
            MaterialId = seed.ExemptMat.Id,
            Qty = 25m
        });
        var rcvP3 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcvP3Agg, "p3-rcv");

        // 暂收审核绝不写库存，只把条码转为 received 并写仓库库位，且 ExecutedQty 仍为 0 供暂收入库扣减
        var balBeforeTemp = await scope.Db.Queryable<InvBalance>().Where(b => b.MaterialId == seed.ExemptMat.Id).CountAsync();
        balBeforeTemp.Should().Be(0);

        var bcAfterRcv = await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcP3.Id).FirstAsync();
        bcAfterRcv!.FlowStatus.Should().Be(BarcodeFlowStatuses.Received);
        bcAfterRcv.WarehouseId.Should().Be(seed.MainWh.Id);
        bcAfterRcv.LocationId.Should().Be(seed.LocA1.Id);
        rcvP3.Lines[0].ExecutedQty.Should().Be(0m);
        rcvP3.Lines[0].ReceivedQty.Should().Be(25m);

        // P4: order -> receive -> temp_receipt
        var rcvP4Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcvP4Line = rcvP4Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 15m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA2.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = l2.Id
        });
        var rcvP4 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcvP4Agg, "p4-rcv");

        // 暂收入库（合并 P3 与 P4）
        var tmpAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        tmpAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 25m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Receive,
            SourceId = rcvP3.Id,
            SourceLineId = rcvP3Line.Id
        });
        tmpAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 15m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA2.Id,
            SourcePage = PurchaseDocTypes.Receive,
            SourceId = rcvP4.Id,
            SourceLineId = rcvP4Line.Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.TempReceipt, tmpAgg, "p34-tmp");

        var ordAfter = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfter.DocStatus.Should().Be(DocStatuses.Closed);
        ordAfter.Progress.Should().Be(DocProgresses.Completed);
        ordAfter.Lines.Sum(l => l.ExecutedQty).Should().Be(40m);

        var dlvAfter = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Delivery, dlv.Id))!;
        dlvAfter.Lines[0].ExecutedQty.Should().Be(25m);

        var rcvP3After = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcvP3.Id))!;
        rcvP3After.Lines[0].ExecutedQty.Should().Be(25m);
    }

    // ==================== 5. P5 暂收 -> 自动生 IQC -> 检验入库 -> 共用池与防绕过 ====================

    [Fact]
    public async Task P5_ReceiveAutoIqc_ShouldSyncReceive_EnforcePoolAndNoTempReceipt_AndProtectUnaudit()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            LotNo = "LOT-P5"
        });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "p5-ord");

        var bcQual = await SeedBarcodeAsync(scope.Db, "BC-P5-Q", seed.StrictMat.Id, seed.PcsUom.Id, "LOT-P5", 70m);
        var bcUnqual = await SeedBarcodeAsync(scope.Db, "BC-P5-U", seed.StrictMat.Id, seed.PcsUom.Id, "LOT-P5", 30m);

        var rcvAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcvLine = rcvAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-P5",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        rcvAgg.AddBarcode(new DocumentBarcodeRecord { LineId = rcvLine.Id, BarcodeId = bcQual.Id, BarcodeCode = bcQual.Code, MaterialId = seed.StrictMat.Id, LotNo = "LOT-P5", Qty = 70m });
        rcvAgg.AddBarcode(new DocumentBarcodeRecord { LineId = rcvLine.Id, BarcodeId = bcUnqual.Id, BarcodeCode = bcUnqual.Code, MaterialId = seed.StrictMat.Id, LotNo = "LOT-P5", Qty = 30m });

        var rcv = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcvAgg, "p5-rcv");

        // 自动生成来料检验单草稿 + 检验项目 + 回标 HasIqc
        var rcvLoaded = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv.Id))!;
        Convert.ToBoolean(rcvLoaded.Lines[0].ExtraFields["has_iqc"]).Should().BeTrue();
        var iqcId = Convert.ToInt64(rcvLoaded.Lines[0].ExtraFields["iqc_id"]);
        iqcId.Should().BeGreaterThan(0);

        var iqcDraft = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId))!;
        iqcDraft.DocStatus.Should().Be(DocStatuses.Draft);
        iqcDraft.Lines.Should().HaveCount(1);
        iqcDraft.Lines[0].Qty.Should().Be(100m);

        var iqcItems = await scope.Db.Queryable<WmsPurIqcItem>().Where(i => i.HeaderId == iqcId).ToListAsync();
        iqcItems.Should().HaveCount(1);
        iqcItems[0].InspectItemId.Should().Be(seed.InspectItem.Id);
        iqcItems[0].SampleQty.Should().Be(5m);

        // 已有检验单的暂收行禁止走暂收入库
        var forbiddenTemp = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        forbiddenTemp.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 10m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-P5",
            SourcePage = PurchaseDocTypes.Receive,
            SourceId = rcv.Id,
            SourceLineId = rcvLine.Id
        });
        var exTemp = await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.TempReceipt,
            Document = forbiddenTemp
        })).Should().ThrowAsync<BizException>();
        exTemp.Which.HttpStatusCode.Should().Be(422);
        exTemp.Which.Message.Should().Contain("已生成来料检验单的暂收行只能走检验入库");

        // IQC 审核校验：合格+不合格 != 报检数 拦截；有不合格但无不良信息拦截；复检超次拦截
        iqcDraft.Lines[0].QualifiedQty = 70m;
        iqcDraft.Lines[0].UnqualifiedQty = 20m; // != 100
        iqcDraft.Lines[0].ExtraFields["defect_id"] = seed.Defect.Id;
        await scope.Commands.SaveAsync(new DocumentSaveRequest { DocType = PurchaseDocTypes.Iqc, Document = iqcDraft, ExpectedVersion = iqcDraft.Version });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId, Action = DocAction.Confirm });
        await FluentActions.Invoking(() => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            DocumentId = iqcId,
            Action = DocAction.Audit
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // 退回草稿补全 70 合格 + 30 不合格但清空不良项 -> 拦截
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId, Action = DocAction.Unconfirm });
        var iqcEdit = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId))!;
        iqcEdit.Lines[0].QualifiedQty = 70m;
        iqcEdit.Lines[0].UnqualifiedQty = 30m;
        iqcEdit.Lines[0].ExtraFields["defect_id"] = null;
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            Document = iqcEdit,
            ExpectedVersion = iqcEdit.Version
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("不良"));

        // 复检次数超过 qm.recheck_max_times (默认 2) -> 拦截
        iqcEdit.Lines[0].ExtraFields["defect_id"] = seed.Defect.Id;
        iqcEdit.Lines[0].ExtraFields["recheck_count"] = 3;
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            Document = iqcEdit,
            ExpectedVersion = iqcEdit.Version
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("复检次数"));

        // 正常保存并审核 IQC (recheck_count = 1)
        iqcEdit.Lines[0].ExtraFields["recheck_count"] = 1;
        await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            Document = iqcEdit,
            ExpectedVersion = iqcEdit.Version
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId, Action = DocAction.Confirm });
        var iqcAudited = (await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            DocumentId = iqcId,
            Action = DocAction.Audit
        })).Document;

        // 回写暂收行质量统计 + 条码质量状态
        var rcvAfterIqc = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv.Id))!;
        rcvAfterIqc.Lines[0].QualifiedQty.Should().Be(70m);
        rcvAfterIqc.Lines[0].UnqualifiedQty.Should().Be(30m);

        (await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcQual.Id).FirstAsync())!
            .QualityStatus.Should().Be(BarcodeQualityStatuses.Qualified);
        (await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcUnqual.Id).FirstAsync())!
            .QualityStatus.Should().Be(BarcodeQualityStatuses.Unqualified);

        // 关联检验单已审核时，禁止反审核暂收单
        await FluentActions.Invoking(() => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Receive,
            DocumentId = rcv.Id,
            Action = DocAction.Unaudit
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // P5 检验入库超额（请求 75 > 合格 70）-> 422 拦截
        var overInspectReceipt = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        overInspectReceipt.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 75m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-P5",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqcAudited.Id,
            SourceLineId = iqcAudited.Lines[0].Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = overInspectReceipt
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // P5 正常检验入库 70（严控物料走 P5 放行！）
        var p5Receipt = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        p5Receipt.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 70m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-P5",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqcAudited.Id,
            SourceLineId = iqcAudited.Lines[0].Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, p5Receipt, "p5-rcp");

        var iqcAfterRcp = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId))!;
        iqcAfterRcp.Lines[0].ExecutedQty.Should().Be(70m);

        var rcvAfterRcp = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv.Id))!;
        rcvAfterRcp.Lines[0].ExecutedQty.Should().Be(70m);

        var ordAfterRcp = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfterRcp.Lines[0].ExecutedQty.Should().Be(70m);

        // 已有检验入库引用时，禁止反审核检验单
        await FluentActions.Invoking(() => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Iqc,
            DocumentId = iqcId,
            Action = DocAction.Unaudit
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);
    }

    // ==================== 6. 超收比例参数 inv.over_receipt_percent ====================

    [Fact]
    public async Task OverReceiptPercent_10Percent_ShouldAllow110_AndBlock111()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 在分类层级设置 10% 超收（Material > Partner > Category > Global）
        await scope.Db.Insertable(new SysParamValue
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = 1L,
            Key = PurchaseParamKeys.OverReceiptPercent,
            ScopeType = ParamScopeTypes.Category,
            ScopeId = seed.RootCategory.Id,
            Value = "10"
        }).ExecuteCommandAsync();
        scope.ParamResolver.InvalidateCache(1L);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 100m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "over-ord");

        // 111 超出 110 -> 422 拦截
        var over111 = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        over111.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 111m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = over111
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // 110 允许通过并自动关闭订单
        var allow110 = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        allow110.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 110m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, allow110, "over-110");

        var bal = await scope.Db.Queryable<InvBalance>().Where(b => b.MaterialId == seed.ExemptMat.Id).FirstAsync();
        bal!.OnHand.Should().Be(110m);

        var ordAfter = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfter.DocStatus.Should().Be(DocStatuses.Closed);
        ordAfter.Lines[0].ExecutedQty.Should().Be(110m);
    }

    // ==================== 7. 采购退货：qc_unqualified 锁 + 超退/无源权限 ====================

    [Fact]
    public async Task PurchaseReturn_ShouldConsumeQcUnqualifiedLock_WriteBackReturnedQty_AndEnforcePermissions()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 订单 50 + P1 入库 50
        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 50m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "ret-ord");

        var rcpAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcpLine = rcpAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 50m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        var receipt = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcpAgg, "ret-rcp");

        // 锁定 20 件为 qc_unqualified（质量不合格锁）
        var dimKey = new InventoryDimensionKey(seed.ExemptMat.Id, seed.MainWh.Id, seed.LocA1.Id, null);
        await scope.PostingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "lock-qc-unqual-20",
            SourcePage = "pur_iqc",
            SourceId = 9001,
            Action = "lock",
            Commands = [PostingCommand.Lock(dimKey, 20m, InventoryLockReasons.QcUnqualified, "来料检验不合格")]
        });

        // 建采购退货单 20 件（关联原入库行）
        var retAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        retAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 20m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Receipt,
            SourceId = receipt.Id,
            SourceLineId = rcpLine.Id
        });
        var retSaved = await scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Return,
            Document = retAgg
        });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = retSaved.Document.Id,
            Action = DocAction.Confirm
        });

        // 审核阶段即过账：动用 qc_unqualified 锁扣减库存并回写 ReturnedQty
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = retSaved.Document.Id,
            Action = DocAction.Audit
        });

        var balAfterExec = await scope.Db.Queryable<InvBalance>().Where(b => b.MaterialId == seed.ExemptMat.Id).FirstAsync();
        balAfterExec!.OnHand.Should().Be(30m);
        balAfterExec.Locked.Should().Be(0m);
        balAfterExec.Available.Should().Be(30m);

        var rcpAfterRet = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receipt, receipt.Id))!;
        rcpAfterRet.Lines[0].ReturnedQty.Should().Be(20m);

        var ordAfterRet = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordAfterRet.Lines[0].ReturnedQty.Should().Be(20m);

        // 反审核退货：恢复库存与 qc_unqualified 锁，并扣减 ReturnedQty
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = retSaved.Document.Id,
            Action = DocAction.Unaudit
        });
        var balAfterUnexec = await scope.Db.Queryable<InvBalance>().Where(b => b.MaterialId == seed.ExemptMat.Id).FirstAsync();
        balAfterUnexec!.OnHand.Should().Be(50m);
        balAfterUnexec.Locked.Should().Be(20m);
        (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receipt, receipt.Id))!.Lines[0].ReturnedQty.Should().Be(0m);

        // 超退校验：取消确认并删除原退货单，释放待退占用
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Return, DocumentId = retSaved.Document.Id, Action = DocAction.Unconfirm });
        await scope.Commands.DeleteAsync(PurchaseDocTypes.Return, retSaved.Document.Id);

        DocumentAggregate BuildOverReturn(string? reason = null)
        {
            var agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
            if (!string.IsNullOrWhiteSpace(reason))
            {
                agg.ExtraFields["return_reason"] = reason;
            }
            agg.AddLine(new DocumentLine
            {
                MaterialId = seed.ExemptMat.Id,
                UomId = seed.PcsUom.Id,
                Qty = 55m,
                WarehouseId = seed.MainWh.Id,
                LocationId = seed.LocA1.Id,
                SourcePage = PurchaseDocTypes.Receipt,
                SourceId = receipt.Id,
                SourceLineId = rcpLine.Id
            });
            return agg;
        }

        // #128：禁止采购超退——无论是否填写原因或持有 ReturnOverReturn 权限，一律 422 拦截
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Return,
            Document = BuildOverReturn()
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("禁止超退"));

        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Return,
            Document = BuildOverReturn("整批质量抽检不合格全退")
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("禁止超退"));

        scope.Permissions.GrantedPermissions.Add(PurchasePermissions.ReturnOverReturn);
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Return,
            Document = BuildOverReturn("整批质量抽检不合格全退")
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("禁止超退"));

        // 无源采购退货单审核权限拦截与放行
        var noSrcRet = new DocumentAggregate
        {
            NoSource = true,
            PartnerId = seed.Supplier.Id,
            WarehouseId = seed.MainWh.Id
        };
        noSrcRet.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 5m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id
        });
        var noSrcSaved = await scope.Commands.SaveAsync(new DocumentSaveRequest { DocType = PurchaseDocTypes.Return, Document = noSrcRet });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Return, DocumentId = noSrcSaved.Document.Id, Action = DocAction.Confirm });

        await FluentActions.Invoking(() => scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = noSrcSaved.Document.Id,
            Action = DocAction.Audit
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 403 && e.Message.Contains(PurchasePermissions.ReturnAuditNoSource));

        scope.Permissions.GrantedPermissions.Add(PurchasePermissions.ReturnAuditNoSource);
        var noSrcAudited = await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = noSrcSaved.Document.Id,
            Action = DocAction.Audit
        });
        noSrcAudited.Document.DocStatus.Should().Be(DocStatuses.Audited);
    }

    // ==================== 8. SQLite 文件库并发抢收防超收测试 ====================

    [Fact]
    public async Task ConcurrentReceipt_OnSqliteFileDb_ShouldSerializeViaBeginImmediate_AndPreventOverReceipt()
    {
        using var scope = new PurchaseTestScope(useFileDb: true);
        var seed = await SeedMasterDataAsync(scope.Db);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 100m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "conc-ord");

        using var sp1 = scope.BuildIndependentServiceProvider();
        using var sp2 = scope.BuildIndependentServiceProvider();
        using var barrier = new Barrier(2);

        var outcomes = new List<(bool Success, int? StatusCode, string? Message)>(2);
        var sync = new object();

        async Task SubmitReceiptAsync(ServiceProvider sp, string idemKey)
        {
            using var s = sp.CreateScope();
            using var _ = s.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(1L);
            var commands = s.ServiceProvider.GetRequiredService<IDocumentCommands>();

            var rcpAgg = new DocumentAggregate
            {
                PartnerId = seed.Supplier.Id,
                WarehouseId = seed.MainWh.Id,
                AutoAudit = true
            };
            rcpAgg.AddLine(new DocumentLine
            {
                MaterialId = seed.ExemptMat.Id,
                UomId = seed.PcsUom.Id,
                Qty = 80m,
                WarehouseId = seed.MainWh.Id,
                LocationId = seed.LocA1.Id,
                SourcePage = PurchaseDocTypes.Order,
                SourceId = order.Id,
                SourceLineId = ordLine.Id
            });

            barrier.SignalAndWait();
            try
            {
                await commands.SaveAsync(new DocumentSaveRequest
                {
                    DocType = PurchaseDocTypes.Receipt,
                    Document = rcpAgg,
                    IdempotencyKey = idemKey
                });
                lock (sync) outcomes.Add((true, 200, null));
            }
            catch (BizException ex)
            {
                lock (sync) outcomes.Add((false, ex.HttpStatusCode, ex.Message));
            }
        }

        await Task.WhenAll(
            Task.Run(() => SubmitReceiptAsync(sp1, "conc-rcp-1")),
            Task.Run(() => SubmitReceiptAsync(sp2, "conc-rcp-2")));

        outcomes.Should().HaveCount(2);
        outcomes.Count(o => o.Success).Should().Be(1);
        outcomes.Count(o => !o.Success && o.StatusCode == 422).Should().Be(1);

        var bal = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == seed.ExemptMat.Id && b.LocationId == seed.LocA1.Id)
            .FirstAsync();
        bal!.OnHand.Should().Be(80m);

        var ordFinal = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordFinal.Lines[0].ExecutedQty.Should().Be(80m);
        ordFinal.DocStatus.Should().Be(DocStatuses.Audited);
    }

    // ==================== 9. IQC 反审核恢复、共用池 min 约束与参数优先级 ====================

    [Fact]
    public async Task IqcUnaudit_ReceiveUnaudit_SharedPoolMinConstraint_And_OverReceiptPriority_ShouldWork()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        // 验证 inv.over_receipt_percent 优先级：Material (5%) > Partner (15%) > Category (20%) > Global (30%)
        await scope.Db.Insertable(new List<SysParamValue>
        {
            new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = 1L, Key = PurchaseParamKeys.OverReceiptPercent, ScopeType = ParamScopeTypes.Global, ScopeId = 0, Value = "30" },
            new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = 1L, Key = PurchaseParamKeys.OverReceiptPercent, ScopeType = ParamScopeTypes.Category, ScopeId = seed.RootCategory.Id, Value = "20" },
            new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = 1L, Key = PurchaseParamKeys.OverReceiptPercent, ScopeType = ParamScopeTypes.Partner, ScopeId = seed.Supplier.Id, Value = "15" },
            new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = 1L, Key = PurchaseParamKeys.OverReceiptPercent, ScopeType = ParamScopeTypes.Material, ScopeId = seed.ExemptMat.Id, Value = "5" }
        }).ExecuteCommandAsync();
        scope.ParamResolver.InvalidateCache(1L);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordExemptLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 100m });
        var ordReqLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.RequiredMat.Id, UomId = seed.PcsUom.Id, Qty = 100m, LotNo = "LOT-POOL" });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "prio-ord");

        // ExemptMat 应命中 Material 优先级 (5%)：106 拦截，105 允许
        var r106 = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        r106.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 106m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordExemptLine.Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = r106
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        // 需检物料暂收 100 -> 自动生 IQC（草稿）
        var bcReq = await SeedBarcodeAsync(scope.Db, "BC-POOL-01", seed.RequiredMat.Id, seed.PcsUom.Id, "LOT-POOL", 100m);
        var rcvAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcvLine = rcvAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.RequiredMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-POOL",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordReqLine.Id
        });
        rcvAgg.AddBarcode(new DocumentBarcodeRecord { LineId = rcvLine.Id, BarcodeId = bcReq.Id, BarcodeCode = bcReq.Code, MaterialId = seed.RequiredMat.Id, LotNo = "LOT-POOL", Qty = 100m });
        var rcv = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcvAgg, "pool-rcv");

        var iqcId = Convert.ToInt64((await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv.Id))!.Lines[0].ExtraFields["iqc_id"]);

        // 在 IQC 仍为草稿时反审核暂收单 -> 自动软删草稿 IQC 并恢复条码状态
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Receive,
            DocumentId = rcv.Id,
            Action = DocAction.Unaudit
        });
        (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId)).Should().BeNull();
        (await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcReq.Id).FirstAsync())!
            .FlowStatus.Should().Be(BarcodeFlowStatuses.Created);

        // 取消确认并删除旧暂收单，再新建暂收单并审核生成新 IQC，判定合格 90 / 不合格 10
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Receive, DocumentId = rcv.Id, Action = DocAction.Unconfirm });
        await scope.Commands.DeleteAsync(PurchaseDocTypes.Receive, rcv.Id);

        var rcv2Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcv2Line = rcv2Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.RequiredMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-POOL",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordReqLine.Id
        });
        rcv2Agg.AddBarcode(new DocumentBarcodeRecord { LineId = rcv2Line.Id, BarcodeId = bcReq.Id, BarcodeCode = bcReq.Code, MaterialId = seed.RequiredMat.Id, LotNo = "LOT-POOL", Qty = 100m });
        var rcvReAudited = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcv2Agg, "pool-rcv2");
        var iqcId2 = Convert.ToInt64(rcvReAudited.Lines[0].ExtraFields["iqc_id"]);
        var iqc2 = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId2))!;
        iqc2.Lines[0].QualifiedQty = 90m;
        iqc2.Lines[0].UnqualifiedQty = 10m;
        iqc2.Lines[0].ExtraFields["defect_id"] = seed.Defect.Id;
        await scope.Commands.SaveAsync(new DocumentSaveRequest { DocType = PurchaseDocTypes.Iqc, Document = iqc2, ExpectedVersion = iqc2.Version });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId2, Action = DocAction.Confirm });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId2, Action = DocAction.Audit });

        (await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcReq.Id).FirstAsync())!
            .QualityStatus.Should().Be(BarcodeQualityStatuses.Qualified);

        // 反审核 IQC（尚未入库时允许）-> 清空暂收行质量统计并恢复条码为 uninspected
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId2, Action = DocAction.Unaudit });
        var rcvAfterIqcUn = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcvReAudited.Id))!;
        rcvAfterIqcUn.Lines[0].QualifiedQty.Should().Be(0m);
        rcvAfterIqcUn.Lines[0].UnqualifiedQty.Should().Be(0m);
        (await scope.Db.Queryable<BcBarcode>().Where(b => b.Id == bcReq.Id).FirstAsync())!
            .QualityStatus.Should().Be(BarcodeQualityStatuses.Uninspected);

        // 重新审核 IQC，并验证共用池 min(iqc剩余, 暂收行剩余) 约束
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId2, Action = DocAction.Audit });

        // 人为模拟暂收行已被其他出口消耗 40，此时暂收剩余 = 60 < IQC 合格剩余 90
        await scope.Db.Updateable<WmsPurReceiveLine>()
            .SetColumns(l => l.ExecutedQty == 40m)
            .Where(l => l.Id == rcvReAudited.Lines[0].Id)
            .ExecuteCommandAsync();

        var exceedPool = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        exceedPool.AddLine(new DocumentLine
        {
            MaterialId = seed.RequiredMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 70m, // > min(90, 60) = 60
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-POOL",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqcId2,
            SourceLineId = iqc2.Lines[0].Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = exceedPool
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422 && e.Message.Contains("共享池"));
    }

    // ==================== 10. #125 采购退货/拒收释放 PO 余量与自动重开 ====================

    [Fact]
    public async Task P1_ReturnAfterFullReceipt_ShouldReleasePoRemaining_ReopenClosedOrder_AndAllowReReceipt()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine { MaterialId = seed.ExemptMat.Id, UomId = seed.PcsUom.Id, Qty = 100m });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "d125-p1-ord");

        var rcp1Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var rcp1Line = rcp1Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        var rcp1 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcp1Agg, "d125-p1-rcp1");

        var ordClosed = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordClosed.DocStatus.Should().Be(DocStatuses.Closed);
        ordClosed.Progress.Should().Be(DocProgresses.Completed);

        // 退货 20 -> PO 恢复 Audited + Partial，且释放可收余量 20
        var retAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        retAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 20m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Receipt,
            SourceId = rcp1.Id,
            SourceLineId = rcp1Line.Id
        });
        var ret = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Return, retAgg, "d125-p1-ret");

        var ordReopened = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordReopened.DocStatus.Should().Be(DocStatuses.Audited);
        ordReopened.Progress.Should().Be(DocProgresses.Partial);
        ordReopened.ClosedAt.Should().BeNull();
        ordReopened.Lines[0].ReturnedQty.Should().Be(20m);

        // 反审退货 -> PO 恢复 Closed + Completed
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = ret.Id,
            Action = DocAction.Unaudit,
            IdempotencyKey = "d125-p1-unret"
        });
        var ordReClosed = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordReClosed.DocStatus.Should().Be(DocStatuses.Closed);
        ordReClosed.Progress.Should().Be(DocProgresses.Completed);

        // 再次审核退货后，允许重新入库 20（禁止超收 21），入满 20 后 PO 再次自动关闭
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = PurchaseDocTypes.Return,
            DocumentId = ret.Id,
            Action = DocAction.Audit,
            IdempotencyKey = "d125-p1-reret"
        });

        var rcpOverAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcpOverAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 21m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = rcpOverAgg
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        var rcp2Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcp2Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.ExemptMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 20m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcp2Agg, "d125-p1-rcp2");

        var ordFinal = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordFinal.DocStatus.Should().Be(DocStatuses.Closed);
        ordFinal.Progress.Should().Be(DocProgresses.Completed);
    }

    [Fact]
    public async Task P5_IqcUnqualifiedRejection_AndIqcReturn_ShouldReleasePoRemaining_WithoutDoubleRelease()
    {
        using var scope = new PurchaseTestScope();
        var seed = await SeedMasterDataAsync(scope.Db);

        var ordAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        var ordLine = ordAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            LotNo = "LOT-D125"
        });
        var order = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Order, ordAgg, "d125-p5-ord");

        var rcv1Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcv1Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 100m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        var rcv1 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcv1Agg, "d125-p5-rcv1");
        var iqcId = Convert.ToInt64((await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv1.Id))!.Lines[0].ExtraFields["iqc_id"]);
        var iqc = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqcId))!;
        iqc.Lines[0].QualifiedQty = 70m;
        iqc.Lines[0].UnqualifiedQty = 30m;
        iqc.Lines[0].ExtraFields["defect_id"] = seed.Defect.Id;
        await scope.Commands.SaveAsync(new DocumentSaveRequest { DocType = PurchaseDocTypes.Iqc, Document = iqc, ExpectedVersion = iqc.Version });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId, Action = DocAction.Confirm });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqcId, Action = DocAction.Audit });

        // 合格 70 检验入库
        var rcp1Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcp1Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 70m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqcId,
            SourceLineId = iqc.Lines[0].Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcp1Agg, "d125-p5-rcp1");

        // 不合格 30 按 pur_iqc 退货后，PO 余量仍只释放 30（禁止超收 31，绝不双倍释放为 60）
        var retAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        retAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 30m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqcId,
            SourceLineId = iqc.Lines[0].Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Return, retAgg, "d125-p5-ret");

        // 允许按 PO 补收 30（禁止超收 31）
        var rcvOverAgg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcvOverAgg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 31m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        await FluentActions.Invoking(() => scope.Commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receive,
            Document = rcvOverAgg
        })).Should().ThrowAsync<BizException>().Where(e => e.HttpStatusCode == 422);

        var rcv2Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcv2Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 30m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Order,
            SourceId = order.Id,
            SourceLineId = ordLine.Id
        });
        var rcv2 = await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receive, rcv2Agg, "d125-p5-rcv2");
        var iqc2Id = Convert.ToInt64((await scope.Commands.GetByIdAsync(PurchaseDocTypes.Receive, rcv2.Id))!.Lines[0].ExtraFields["iqc_id"]);
        var iqc2 = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Iqc, iqc2Id))!;
        iqc2.Lines[0].QualifiedQty = 30m;
        iqc2.Lines[0].UnqualifiedQty = 0m;
        await scope.Commands.SaveAsync(new DocumentSaveRequest { DocType = PurchaseDocTypes.Iqc, Document = iqc2, ExpectedVersion = iqc2.Version });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqc2Id, Action = DocAction.Confirm });
        await scope.Commands.ExecuteActionAsync(new DocumentActionRequest { DocType = PurchaseDocTypes.Iqc, DocumentId = iqc2Id, Action = DocAction.Audit });

        var rcp2Agg = new DocumentAggregate { PartnerId = seed.Supplier.Id, WarehouseId = seed.MainWh.Id };
        rcp2Agg.AddLine(new DocumentLine
        {
            MaterialId = seed.StrictMat.Id,
            UomId = seed.PcsUom.Id,
            Qty = 30m,
            WarehouseId = seed.MainWh.Id,
            LocationId = seed.LocA1.Id,
            LotNo = "LOT-D125",
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = iqc2Id,
            SourceLineId = iqc2.Lines[0].Id
        });
        await CreateAndAuditAsync(scope.Commands, PurchaseDocTypes.Receipt, rcp2Agg, "d125-p5-rcp2");

        var ordFinal = (await scope.Commands.GetByIdAsync(PurchaseDocTypes.Order, order.Id))!;
        ordFinal.DocStatus.Should().Be(DocStatuses.Closed);
        ordFinal.Progress.Should().Be(DocProgresses.Completed);
        ordFinal.Lines[0].ExecutedQty.Should().Be(100m);
    }
}
