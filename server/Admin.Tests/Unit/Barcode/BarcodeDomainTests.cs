using System.Diagnostics;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Users.Entities;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.Barcode;

public sealed class BarcodeDomainTests
{
    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId => 2001L;
        public long? TenantId => 1L;
        public long? OrgId => 10L;
        public string? Account => "bc_tester";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => false;
        public bool IsTenantAdmin => true;
        public string? Jti => "bc-test-jti";
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class BarcodeTestScope : IDisposable
    {
        private readonly SqliteConnection _keepAlive;
        private readonly ServiceProvider _sp;
        private readonly IDisposable _tenantScope;

        public ISqlSugarClient Db { get; }
        public ICurrentTenant Tenant { get; }
        public ICurrentUser User { get; }
        public IDbLockManager LockManager { get; }
        public MutableTimeProvider TimeProvider { get; }
        public SerialNumberGenerator SerialGenerator { get; }

        public BarcodeTestScope(long tenantId = 1L, DateTimeOffset? fixedUtc = null)
        {
            var dbName = $"bc_unit_{Guid.NewGuid():N}";
            var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(connStr);
            _keepAlive.Open();

            TimeProvider = new MutableTimeProvider(fixedUtc ?? new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));

            var services = new ServiceCollection();
            services.Configure<DatabaseOptions>(opt =>
            {
                opt.DbType = "Sqlite";
                opt.ConnectionString = connStr;
                opt.EnableSqlLog = false;
            });
            services.AddScoped<ICurrentUser, TestCurrentUser>();
            services.AddScoped<ICurrentTenant, TenantContext>();
            services.AddScoped<IDataScopeContext, DataScopeContext>();
            services.AddSingleton<IDbLockManager, DbLockManager>();
            services.AddAdminSqlSugar();

            _sp = services.BuildServiceProvider();
            Db = _sp.GetRequiredService<ISqlSugarClient>();
            Tenant = _sp.GetRequiredService<ICurrentTenant>();
            User = _sp.GetRequiredService<ICurrentUser>();
            LockManager = _sp.GetRequiredService<IDbLockManager>();
            _tenantScope = Tenant.Change(tenantId);

            Db.CodeFirst.InitTables(
                typeof(SysUser),
                typeof(SysSerialRule),
                typeof(SysSerialCounter),
                typeof(LcHold),
                typeof(LcCommandRequest));
            MasterDataSchemaMigrator.InitializeTables(Db);
            BarcodeSchemaMigrator.InitializeTables(Db);

            SerialGenerator = new SerialNumberGenerator(Db, TimeProvider);
        }

        public BarcodeGenerationService CreateGenerationService()
            => new(Db, LockManager, SerialGenerator, User, Tenant, TimeProvider);

        public BarcodeOperationService CreateOperationService(
            IEnumerable<IBarcodeReplaceStockHook>? replaceHooks = null)
            => new(Db, LockManager, SerialGenerator, User, Tenant, replaceHooks, null, TimeProvider);

        public BarcodePostingApplier CreatePostingApplier()
            => new(Db, LockManager, SerialGenerator, User, Tenant, TimeProvider);

        public void Dispose()
        {
            _tenantScope.Dispose();
            _sp.Dispose();
            _keepAlive.Dispose();
        }
    }

    private sealed class RecordingReplaceStockHook : IBarcodeReplaceStockHook
    {
        public List<BarcodeReplaceContext> Calls { get; } = [];

        public Task OnBarcodeReplacedAsync(BarcodeReplaceContext context, CancellationToken ct = default)
        {
            Calls.Add(context);
            return Task.CompletedTask;
        }
    }

    private static async Task<MdUom> InsertUomAsync(ISqlSugarClient db, string code, string name, int precision = 2)
    {
        var uom = new MdUom { Code = code, Name = name, Precision = precision, Status = MasterDataStatus.Enabled };
        await db.Insertable(uom).ExecuteCommandAsync();
        return uom;
    }

    private static async Task<MdMaterial> InsertMaterialAsync(
        ISqlSugarClient db,
        string code,
        string name,
        long uomId,
        string controlType = MaterialControlTypes.Lot,
        string inspectMode = MaterialInspectModes.Exempt,
        int? shelfLifeDays = null,
        long? defaultPackageSpecId = null)
    {
        var mat = new MdMaterial
        {
            Code = code,
            Name = name,
            StockUomId = uomId,
            ControlType = controlType,
            InspectMode = inspectMode,
            ShelfLifeDays = shelfLifeDays,
            DefaultPackageSpecId = defaultPackageSpecId,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(mat).ExecuteCommandAsync();
        return mat;
    }

    [Fact]
    public async Task SerialNumberGenerator_PreviewBatchAndNextBatch_ShouldNotConsumeOnPreviewOrRollback()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var gen = scope.SerialGenerator;

        // 1. 规则不存在且提供 fallbackPattern 时，预览按 1..N 本地预测，绝不落库 sys_serial_rule / sys_serial_counter
        var previewMissing = await gen.PreviewBatchAsync(1L, "bc_preview_only", 3, "PRE-{yyyyMMdd}-{seq:4}");
        previewMissing.Should().Equal("PRE-20261130-0001", "PRE-20261130-0002", "PRE-20261130-0003");
        (await db.Queryable<SysSerialRule>().Where(r => r.Code == "bc_preview_only").AnyAsync()).Should().BeFalse();
        (await db.Queryable<SysSerialCounter>().AnyAsync()).Should().BeFalse();

        // 2. 批量发号 1000 个连续编号
        var batch1000 = await gen.NextBatchAsync(1L, "bc_lot_batch_test", 1000, "LOTB-{yyyyMMdd}-{seq:6}");
        batch1000.Should().HaveCount(1000);
        batch1000[0].Should().Be("LOTB-20261130-000001");
        batch1000[999].Should().Be("LOTB-20261130-001000");

        // 3. 预览接下来 2 个号码不占号
        var previewAfter = await gen.PreviewBatchAsync(1L, "bc_lot_batch_test", 2);
        previewAfter.Should().Equal("LOTB-20261130-001001", "LOTB-20261130-001002");

        // 4. 外层事务回滚时不占号
        await db.Ado.BeginTranAsync();
        var rolledBack = await gen.NextBatchAsync(1L, "bc_lot_batch_test", 5);
        rolledBack[0].Should().Be("LOTB-20261130-001001");
        await db.Ado.RollbackTranAsync();

        var afterRollback = await gen.PreviewBatchAsync(1L, "bc_lot_batch_test", 1);
        afterRollback[0].Should().Be("LOTB-20261130-001001");

        // 5. 溢出上限（如 {seq:2} 最大 99）时抛出 422 且不消耗计数器
        var overflowAct = () => gen.NextBatchAsync(1L, "bc_small_rule", 100, "S-{seq:2}");
        var ex = await overflowAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        (await db.Queryable<SysSerialRule>().Where(r => r.Code == "bc_small_rule").AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Generate_ShouldHandleRemainderPackCount_UomPrecision_DefaultPkg_And_ShelfLife()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;

        var uomKg = await InsertUomAsync(db, "KG", "千克", precision: 2);
        var pkg = new MdPackageSpec
        {
            Code = "PKG-30",
            Name = "30KG袋装",
            QtyPerPack = 30m,
            UomId = uomKg.Id,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(pkg).ExecuteCommandAsync();

        var mat = await InsertMaterialAsync(
            db,
            "MAT-LOT-01",
            "树脂粒子",
            uomKg.Id,
            controlType: MaterialControlTypes.Lot,
            inspectMode: MaterialInspectModes.Required,
            shelfLifeDays: 180,
            defaultPackageSpecId: pkg.Id);

        var genSvc = scope.CreateGenerationService();
        var produceDate = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        // 1. 超过单位精度（2 位小数）应被 422 拦截
        var badPrecisionAct = () => genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = false,
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            TotalQty = 10.123m
        });
        (await badPrecisionAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 2. 预览（不传 PerPackQty 取默认包装规格 30，不传 LotNo 按规则预览），100 -> 30, 30, 30, 10（4 张）
        var preview = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = true,
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            TotalQty = 100m,
            ProduceDate = produceDate
        });
        preview.Batch.Should().BeNull();
        preview.Barcodes.Should().BeEmpty();
        preview.PackCount.Should().Be(4);
        preview.PerPackQty.Should().Be(30m);
        preview.PreviewCodes.Should().HaveCount(4);
        preview.LotNo.Should().NotBeNullOrWhiteSpace();
        preview.ExpireDate.Should().Be(produceDate.AddDays(180));
        preview.QualityStatus.Should().Be(BarcodeQualityStatuses.Uninspected);

        // 预览不得写入任何 bc_generate_batch 或 bc_barcode
        (await db.Queryable<BcGenerateBatch>().AnyAsync()).Should().BeFalse();
        (await db.Queryable<BcBarcode>().AnyAsync()).Should().BeFalse();

        // 3. 确认生成（含尾数 10），检查与预览号一致
        var generated = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = false,
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            TotalQty = 100m,
            ProduceDate = produceDate,
            IdempotencyKey = "gen-lot-100"
        });
        generated.Duplicated.Should().BeFalse();
        generated.Batch.Should().NotBeNull();
        generated.Batch!.PackCount.Should().Be(4);
        generated.Barcodes.Select(b => b.Code).Should().Equal(preview.PreviewCodes);
        generated.Barcodes.Select(b => b.Qty).Should().Equal(30m, 30m, 30m, 10m);
        generated.Barcodes.Should().AllSatisfy(b =>
        {
            b.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);
            b.ValidStatus.Should().Be(BarcodeValidStatuses.Normal);
            b.QualityStatus.Should().Be(BarcodeQualityStatuses.Uninspected);
            b.WarehouseId.Should().BeNull();
            b.LocationId.Should().BeNull();
            b.ExpireDate.Should().Be(produceDate.AddDays(180));
        });

        // 4. 幂等重放不重复建批或占号
        var replay = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = false,
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            TotalQty = 100m,
            ProduceDate = produceDate,
            IdempotencyKey = "gen-lot-100"
        });
        replay.Duplicated.Should().BeTrue();
        replay.Batch!.Id.Should().Be(generated.Batch!.Id);
        (await db.Queryable<BcBarcode>().CountAsync()).Should().Be(4);
    }

    [Fact]
    public async Task Generate_ShouldEnforceControlTypeRules_UnitFixedQtyOne_ExemptQualified_And_ItemBlocked()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var uomPcs = await InsertUomAsync(db, "PCS", "件", precision: 0);

        var matItem = await InsertMaterialAsync(db, "MAT-ITEM", "紧固件", uomPcs.Id, MaterialControlTypes.Item, MaterialInspectModes.Exempt);
        var matUnit = await InsertMaterialAsync(db, "MAT-UNIT", "伺服电机", uomPcs.Id, MaterialControlTypes.Unit, MaterialInspectModes.Exempt);
        var matStrict = await InsertMaterialAsync(db, "MAT-STRICT", "精密轴承", uomPcs.Id, MaterialControlTypes.Lot, MaterialInspectModes.Strict);

        var genSvc = scope.CreateGenerationService();

        // 1. 品号管控物料禁止生成条码 (422)
        var itemAct = () => genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = matItem.Id,
            TotalQty = 10m
        });
        (await itemAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 2. 单品管控物料不能生批号码，批号管控不能生单品码 (422)
        var mismatchUnitAct = () => genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = matUnit.Id,
            TotalQty = 5m
        });
        (await mismatchUnitAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        var mismatchLotAct = () => genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Unit,
            MaterialId = matStrict.Id,
            TotalQty = 5m
        });
        (await mismatchLotAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 3. 单品码强制 PerPackQty=1 且免检物料生成后质量状态为 qualified
        var unitRes = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Unit,
            MaterialId = matUnit.Id,
            TotalQty = 3m,
            PerPackQty = 99m // 应被强制覆盖为 1
        });
        unitRes.PerPackQty.Should().Be(1m);
        unitRes.PackCount.Should().Be(3);
        unitRes.Barcodes.Should().HaveCount(3);
        unitRes.Barcodes.Should().AllSatisfy(b =>
        {
            b.Qty.Should().Be(1m);
            b.QualityStatus.Should().Be(BarcodeQualityStatuses.Qualified);
        });

        // 4. 严控物料生成后质量状态为 uninspected
        var strictRes = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = matStrict.Id,
            LotNo = "L-STRICT-01",
            TotalQty = 5m
        });
        strictRes.Barcodes.Should().ContainSingle();
        strictRes.Barcodes[0].QualityStatus.Should().Be(BarcodeQualityStatuses.Uninspected);
    }

    [Fact]
    public async Task Generate_1000LotBarcodes_ShouldSucceedUnderSqliteParamLimitWithinReasonableTime()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var uom = await InsertUomAsync(db, "PCS", "件", precision: 0);
        var mat = await InsertMaterialAsync(db, "MAT-1000", "批量物料", uom.Id, MaterialControlTypes.Lot, MaterialInspectModes.Exempt);

        var genSvc = scope.CreateGenerationService();
        var sw = Stopwatch.StartNew();
        var res = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = false,
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-BULK-1000",
            TotalQty = 1000m,
            PerPackQty = 1m
        });
        sw.Stop();

        res.Barcodes.Should().HaveCount(1000);
        res.Batch!.PackCount.Should().Be(1000);
        (await db.Queryable<BcBarcode>().CountAsync()).Should().Be(1000);
        (await db.Queryable<BcBarcodeLog>().Where(l => l.Action == BarcodeActions.Generate).CountAsync()).Should().Be(1000);
        sw.ElapsedMilliseconds.Should().BeLessThan(10_000);
    }

    [Fact]
    public async Task Void_ShouldRejectInStockReceivedOrInTransit_And_AllowCreatedOrIssued()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var uom = await InsertUomAsync(db, "PCS", "件", precision: 0);
        var mat = await InsertMaterialAsync(db, "MAT-VOID", "作废测试料", uom.Id, MaterialControlTypes.Lot, MaterialInspectModes.Exempt);

        var genSvc = scope.CreateGenerationService();
        var opSvc = scope.CreateOperationService();

        var gen = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-V1",
            TotalQty = 50m,
            PerPackQty = 10m
        });

        var cCreated = gen.Barcodes[0].Code;
        var cReceived = gen.Barcodes[1].Code;
        var cInStock = gen.Barcodes[2].Code;
        var cInTransit = gen.Barcodes[3].Code;
        var cIssued = gen.Barcodes[4].Code;

        await db.Updateable<BcBarcode>().SetColumns(b => b.FlowStatus == BarcodeFlowStatuses.Received).Where(b => b.Code == cReceived).ExecuteCommandAsync();
        await db.Updateable<BcBarcode>().SetColumns(b => b.FlowStatus == BarcodeFlowStatuses.InStock).Where(b => b.Code == cInStock).ExecuteCommandAsync();
        await db.Updateable<BcBarcode>().SetColumns(b => b.FlowStatus == BarcodeFlowStatuses.InTransit).Where(b => b.Code == cInTransit).ExecuteCommandAsync();
        await db.Updateable<BcBarcode>().SetColumns(b => b.FlowStatus == BarcodeFlowStatuses.Issued).Where(b => b.Code == cIssued).ExecuteCommandAsync();

        foreach (var blockedCode in new[] { cReceived, cInStock, cInTransit })
        {
            var act = () => opSvc.VoidAsync(blockedCode, new BarcodeVoidRequest { Reason = "误操作" });
            var ex = await act.Should().ThrowAsync<BizException>();
            ex.Which.HttpStatusCode.Should().Be(422);
            ex.Which.Message.Should().Contain("在库、暂收或途中的条码不能直接作废");
        }

        // created 与 issued 允许作废，且保留原 FlowStatus 供追溯
        var voidCreated = await opSvc.VoidAsync(cCreated, new BarcodeVoidRequest { Reason = "打印作废" });
        voidCreated.Barcode.ValidStatus.Should().Be(BarcodeValidStatuses.Void);
        voidCreated.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);

        var voidIssued = await opSvc.VoidAsync(cIssued, new BarcodeVoidRequest { Reason = "已出库核销" });
        voidIssued.Barcode.ValidStatus.Should().Be(BarcodeValidStatuses.Void);
        voidIssued.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);
    }

    [Fact]
    public async Task HoldGate_ShouldAllowReprint_And_BlockVoidSplitMergeReplace()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var uom = await InsertUomAsync(db, "PCS", "件", precision: 0);
        var mat = await InsertMaterialAsync(db, "MAT-HOLD", "挂起测试料", uom.Id, MaterialControlTypes.Lot, MaterialInspectModes.Exempt);

        var genSvc = scope.CreateGenerationService();
        var opSvc = scope.CreateOperationService();

        var gen = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-HOLD-01",
            TotalQty = 20m,
            PerPackQty = 10m
        });

        var bc1 = gen.Barcodes[0];
        var bc2 = gen.Barcodes[1];

        await db.Insertable(new LcHold
        {
            PageCode = BarcodePageCodes.HoldPageCode,
            RecordId = bc1.Id,
            Reason = "质量异常排查中",
            HeldBy = 2001L,
            HeldAt = DateTime.UtcNow,
            IsActive = true
        }).ExecuteCommandAsync();

        // 1. 挂起时允许补打，仅增加 PrintCount 且不改变状态
        var reprint = await opSvc.ReprintAsync(bc1.Code, new BarcodeReprintRequest { Copies = 2, Remark = "标签脱落补打" });
        reprint.Barcode.PrintCount.Should().Be(2);
        reprint.Barcode.Code.Should().Be(bc1.Code);
        reprint.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.Created);
        reprint.Barcode.ValidStatus.Should().Be(BarcodeValidStatuses.Normal);
        reprint.Barcode.IsHeld.Should().BeTrue();
        reprint.Barcode.HoldReason.Should().Be("质量异常排查中");

        // 2. 挂起时作废/拆分/合并/换码全部返回 422
        (await FluentActions.Awaiting(() => opSvc.VoidAsync(bc1.Code, new BarcodeVoidRequest())).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);

        (await FluentActions.Awaiting(() => opSvc.SplitAsync(bc1.Code, new BarcodeSplitRequest { SplitQty = 4m })).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);

        (await FluentActions.Awaiting(() => opSvc.MergeAsync(bc1.Code, new BarcodeMergeRequest { Codes = [bc1.Code, bc2.Code] })).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);

        (await FluentActions.Awaiting(() => opSvc.ReplaceAsync(bc1.Code, new BarcodeReplaceRequest { Reason = "破损" })).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);
    }

    [Fact]
    public async Task Split_Merge_Replace_ShouldMaintainContainerIsolation_Validation_Relations_And_Hooks()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;
        var hook = new RecordingReplaceStockHook();
        var genSvc = scope.CreateGenerationService();
        var opSvc = scope.CreateOperationService([hook]);

        var uom = await InsertUomAsync(db, "KG", "千克", precision: 2);
        var wh = new MdWarehouse { Code = "WH-01", Name = "一仓" };
        await db.Insertable(wh).ExecuteCommandAsync();
        var loc = new MdLocation { WarehouseId = wh.Id, Code = "L-01", Name = "A01" };
        await db.Insertable(loc).ExecuteCommandAsync();
        var ctType = new MdContainerType { Code = "CT-PALLET", Name = "标准托盘", Kind = ContainerKinds.Pallet };
        await db.Insertable(ctType).ExecuteCommandAsync();

        var containerBc = new BcBarcode { Code = "C-20261130-00001", Kind = BarcodeKinds.Container, FlowStatus = BarcodeFlowStatuses.InStock, ValidStatus = BarcodeValidStatuses.Normal, QualityStatus = BarcodeQualityStatuses.Qualified };
        await db.Insertable(containerBc).ExecuteCommandAsync();
        var container = new BcContainer { BarcodeId = containerBc.Id, Code = containerBc.Code, ContainerTypeId = ctType.Id, Status = ContainerStatuses.InUse, WarehouseId = wh.Id, LocationId = loc.Id };
        await db.Insertable(container).ExecuteCommandAsync();

        var mat = await InsertMaterialAsync(db, "MAT-OP", "合金锭", uom.Id, MaterialControlTypes.Lot, MaterialInspectModes.Exempt);

        var gen = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-A",
            TotalQty = 50m,
            PerPackQty = 25m
        });

        var bcA1 = gen.Barcodes[0];
        var bcA2 = gen.Barcodes[1];

        // 模拟入库并装入容器
        var inDate = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        await db.Updateable<BcBarcode>()
            .SetColumns(b => new BcBarcode
            {
                FlowStatus = BarcodeFlowStatuses.InStock,
                WarehouseId = wh.Id,
                LocationId = loc.Id,
                ContainerId = container.Id,
                InDate = inDate
            })
            .Where(b => b.Id == bcA1.Id || b.Id == bcA2.Id)
            .ExecuteCommandAsync();

        // 1. 拆分：bcA1 (25) 拆出 10.50 -> 原码剩 14.50 仍在容器内，新码 10.50 默认不在任何容器内 (ContainerId=null)
        var splitRes = await opSvc.SplitAsync(bcA1.Code, new BarcodeSplitRequest { SplitQty = 10.5m, Remark = "分包" });
        var childSplit = splitRes.Barcode;
        childSplit.Qty.Should().Be(10.5m);
        childSplit.ContainerId.Should().BeNull();
        childSplit.WarehouseId.Should().Be(wh.Id);
        childSplit.LocationId.Should().Be(loc.Id);
        childSplit.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        childSplit.LotNo.Should().Be("LOT-A");

        var parentDetail = await opSvc.GetDetailAsync(bcA1.Code);
        parentDetail.Barcode.Qty.Should().Be(14.5m);
        parentDetail.Barcode.ContainerId.Should().Be(container.Id);
        parentDetail.Children.Should().ContainSingle(c => c.RelatedCode == childSplit.Code && c.Type == BarcodeRelationTypes.Split && c.Qty == 10.5m);

        // 2. 合并拦截：不同容器归属（childSplit 无容器 vs bcA2 在容器内）或不同批号/状态均被 422 拦截
        var diffContainerMergeAct = () => opSvc.MergeAsync(childSplit.Code, new BarcodeMergeRequest { Codes = [childSplit.Code, bcA2.Code] });
        (await diffContainerMergeAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 生成不同批号 bcB1 在相同仓位与无容器下，也应被拦截
        var genB = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-B",
            TotalQty = 10m
        });
        await db.Updateable<BcBarcode>()
            .SetColumns(b => new BcBarcode { FlowStatus = BarcodeFlowStatuses.InStock, WarehouseId = wh.Id, LocationId = loc.Id, ContainerId = null })
            .Where(b => b.Id == genB.Barcodes[0].Id)
            .ExecuteCommandAsync();

        var diffLotMergeAct = () => opSvc.MergeAsync(childSplit.Code, new BarcodeMergeRequest { Codes = [childSplit.Code, genB.Barcodes[0].Code] });
        (await diffLotMergeAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 同批号、同仓位、同状态、同容器(均在 container 内)的 bcA1(14.5) + bcA2(25) 合并为 39.5
        var mergeRes = await opSvc.MergeAsync(bcA1.Code, new BarcodeMergeRequest { Codes = [bcA1.Code, bcA2.Code] });
        var merged = mergeRes.Barcode;
        merged.Qty.Should().Be(39.5m);
        merged.ContainerId.Should().Be(container.Id);
        merged.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);

        var mergedDetail = await opSvc.GetDetailAsync(merged.Code);
        mergedDetail.Parents.Should().HaveCount(2);
        mergedDetail.Parents.Should().AllSatisfy(p =>
        {
            p.Type.Should().Be(BarcodeRelationTypes.Merge);
            p.RelatedValidStatus.Should().Be(BarcodeValidStatuses.Void);
            p.RelatedFlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        });

        // 3. 换码：继承全部属性、仓位、容器与 InDate，旧码置 void，触发 IBarcodeReplaceStockHook
        var replaceRes = await opSvc.ReplaceAsync(merged.Code, new BarcodeReplaceRequest { Reason = "标签污染换码" });
        var replaced = replaceRes.Barcode;
        replaced.Code.Should().NotBe(merged.Code);
        replaced.Qty.Should().Be(39.5m);
        replaced.ContainerId.Should().Be(container.Id);
        replaced.WarehouseId.Should().Be(wh.Id);
        replaced.LocationId.Should().Be(loc.Id);
        replaced.InDate.Should().Be(inDate);
        replaced.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        replaced.ValidStatus.Should().Be(BarcodeValidStatuses.Normal);

        var oldAfterReplace = await opSvc.GetDetailAsync(merged.Code);
        oldAfterReplace.Barcode.ValidStatus.Should().Be(BarcodeValidStatuses.Void);
        oldAfterReplace.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        oldAfterReplace.Children.Should().ContainSingle(c => c.RelatedCode == replaced.Code && c.Type == BarcodeRelationTypes.Replace);

        hook.Calls.Should().ContainSingle();
        hook.Calls[0].OldCode.Should().Be(merged.Code);
        hook.Calls[0].NewCode.Should().Be(replaced.Code);
        hook.Calls[0].ContainerId.Should().Be(container.Id);
    }

    [Fact]
    public async Task Guards_And_PostingApplier_ShouldBlockControlTypeAndReferenceDeletes_And_ApplyTransitions()
    {
        using var scope = new BarcodeTestScope();
        var db = scope.Db;

        var uom = await InsertUomAsync(db, "PCS", "件", precision: 0);
        var wh = new MdWarehouse { Code = "WH-P", Name = "过账仓" };
        await db.Insertable(wh).ExecuteCommandAsync();
        var loc = new MdLocation { WarehouseId = wh.Id, Code = "L-P1", Name = "P1" };
        await db.Insertable(loc).ExecuteCommandAsync();
        var ctType = new MdContainerType { Code = "CT-BOX", Name = "周转箱", Kind = ContainerKinds.Tote };
        await db.Insertable(ctType).ExecuteCommandAsync();

        var mat = await InsertMaterialAsync(db, "MAT-GRD", "控制板", uom.Id, MaterialControlTypes.Lot, MaterialInspectModes.Required);

        // 生成一条批号码（数量 20）
        var genSvc = scope.CreateGenerationService();
        var gen = await genSvc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = mat.Id,
            LotNo = "LOT-P1",
            TotalQty = 20m
        });
        var bc = gen.Barcodes[0];

        // 1. 管控类型守卫阻止修改管控类型
        var ctGuard = new DefaultMaterialControlTypeChangeGuard(db, [new BarcodeControlTypeUsageProvider(db)]);
        var ctAct = () => ctGuard.EnsureCanChangeAsync(mat.Id, MaterialControlTypes.Unit);
        (await ctAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 2. 引用守卫阻止删除已有条码的物料和单位，但允许停用
        var refGuard = new MasterDataReferenceGuard(db, [new BarcodeMasterDataReferenceChecker(db)]);
        (await FluentActions.Awaiting(() => refGuard.EnsureCanDeleteAsync("md_material", mat.Id)).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);
        (await FluentActions.Awaiting(() => refGuard.EnsureCanDeleteAsync("md_uom", uom.Id)).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);
        await refGuard.EnsureCanDisableAsync("md_material", mat.Id);

        // 3. 过账内核应用器：暂收 -> 检验合格 -> 入库 -> 批号码部分出库拆出新码
        var applier = scope.CreatePostingApplier();
        await applier.ApplyAsync(new BarcodePostingCommand(bc.Id, BarcodePostingActions.Receive, "purchase_receipt", 101, "RCV-01", WarehouseId: wh.Id, LocationId: loc.Id));
        await applier.ApplyAsync(new BarcodePostingCommand(bc.Id, BarcodePostingActions.Inspect, "iqc_inspect", 102, "IQC-01", QualityStatus: BarcodeQualityStatuses.Qualified));
        await applier.ApplyAsync(new BarcodePostingCommand(bc.Id, BarcodePostingActions.Putaway, "purchase_inbound", 103, "IN-01", WarehouseId: wh.Id, LocationId: loc.Id));

        // 绑定后仓库与库位不能删除
        (await FluentActions.Awaiting(() => refGuard.EnsureCanDeleteAsync("md_warehouse", wh.Id)).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);
        (await FluentActions.Awaiting(() => refGuard.EnsureCanDeleteAsync("md_location", loc.Id)).Should().ThrowAsync<BizException>())
            .Which.HttpStatusCode.Should().Be(422);

        // 部分出库 6 个：原码保留 14 在库，拆出新码 6 已出库
        var issueRes = await applier.ApplyAsync(new BarcodePostingCommand(bc.Id, BarcodePostingActions.Issue, "sales_delivery", 104, "OUT-01", Qty: 6m));
        issueRes.SplitChildCode.Should().NotBeNullOrWhiteSpace();
        issueRes.AffectedQty.Should().Be(6m);

        var opSvc = scope.CreateOperationService();
        var parentAfter = await opSvc.GetDetailAsync(bc.Code);
        parentAfter.Barcode.Qty.Should().Be(14m);
        parentAfter.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        parentAfter.Barcode.WarehouseId.Should().Be(wh.Id);

        var childAfter = await opSvc.GetDetailAsync(issueRes.SplitChildCode!);
        childAfter.Barcode.Qty.Should().Be(6m);
        childAfter.Barcode.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);
        childAfter.Barcode.WarehouseId.Should().BeNull();
        childAfter.Barcode.LocationId.Should().BeNull();
        childAfter.Parents.Should().ContainSingle(p => p.RelatedCode == bc.Code && p.Type == BarcodeRelationTypes.Split);
    }
}
