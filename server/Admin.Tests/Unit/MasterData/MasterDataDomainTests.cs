using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Params;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.MasterData;

public sealed class MasterDataDomainTests
{
    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId => 1001L;
        public long? TenantId => 1L;
        public long? OrgId => 10L;
        public string? Account => "tester";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => false;
        public bool IsTenantAdmin => true;
        public string? Jti => "test-jti";
    }

    private sealed class MasterDataTestScope : IDisposable
    {
        private readonly SqliteConnection _keepAlive;
        private readonly ServiceProvider _sp;
        private readonly IDisposable _tenantScope;

        public ISqlSugarClient Db { get; }
        public ICurrentTenant Tenant { get; }

        public MasterDataTestScope(long tenantId = 1L)
        {
            var dbName = $"md_unit_{Guid.NewGuid():N}";
            var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(connStr);
            _keepAlive.Open();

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
            services.AddAdminSqlSugar();

            _sp = services.BuildServiceProvider();
            Db = _sp.GetRequiredService<ISqlSugarClient>();
            Tenant = _sp.GetRequiredService<ICurrentTenant>();
            _tenantScope = Tenant.Change(tenantId);

            MasterDataSchemaMigrator.InitializeTables(Db);
        }

        public void Dispose()
        {
            _tenantScope.Dispose();
            _sp.Dispose();
            _keepAlive.Dispose();
        }
    }

    private sealed class FakeControlTypeUsageProvider(Func<long, string, string, MaterialControlTypeUsageResult> check)
        : IMaterialControlTypeUsageProvider
    {
        public Task<MaterialControlTypeUsageResult> CheckUsageAsync(
            long materialId,
            string currentControlType,
            string targetControlType,
            CancellationToken ct = default)
            => Task.FromResult(check(materialId, currentControlType, targetControlType));
    }

    private sealed class FakeLocationFreezeContributor(Func<long, long, long?, LocationFreezeCheckResult?> check)
        : ILocationFreezeContributor
    {
        public Task<LocationFreezeCheckResult?> CheckLocationAsync(
            long locationId,
            long warehouseId,
            long? zoneId,
            CancellationToken ct = default)
            => Task.FromResult(check(locationId, warehouseId, zoneId));
    }

    private sealed class FakeExternalRefChecker(Func<string, long, MasterDataReferenceOperation, MasterDataReferenceCheckResult> check)
        : IMasterDataExternalReferenceChecker
    {
        public Task<MasterDataReferenceCheckResult> CheckAsync(
            string entityType,
            long id,
            MasterDataReferenceOperation operation,
            CancellationToken ct = default)
            => Task.FromResult(check(entityType, id, operation));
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
        long stockUomId,
        string controlType = MaterialControlTypes.Lot,
        long? defaultWarehouseId = null,
        long? defaultLocationId = null,
        int status = MasterDataStatus.Enabled)
    {
        var mat = new MdMaterial
        {
            Code = code,
            Name = name,
            StockUomId = stockUomId,
            ControlType = controlType,
            DefaultWarehouseId = defaultWarehouseId,
            DefaultLocationId = defaultLocationId,
            Status = status
        };
        await db.Insertable(mat).ExecuteCommandAsync();
        return mat;
    }

    [Fact]
    public async Task SchemaMigrator_ShouldCreateAllTablesAndAllowReuseCodeAfterSoftDelete()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        MasterDataSchemaMigrator.AllEntityTypes.Should().HaveCount(24);
        foreach (var entityType in MasterDataSchemaMigrator.AllEntityTypes)
        {
            var tableName = db.EntityMaintenance.GetEntityInfo(entityType).DbTableName;
            db.DbMaintenance.IsAnyTable(tableName, false).Should().BeTrue($"table {tableName} should exist");
        }

        var pcs = await InsertUomAsync(db, "PCS", "件", 0);
        await db.SoftDeleteByIdAsync<MdUom>(pcs.Id, 1001);

        var pcsReborn = await InsertUomAsync(db, "PCS", "件(重建)", 0);
        pcsReborn.Id.Should().NotBe(pcs.Id);
    }

    [Fact]
    public async Task UomConversion_ShouldPrioritizeMaterialConversionOverGlobalAndSupportReverseAndPrecision()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        var kg = await InsertUomAsync(db, "KG", "千克", precision: 3);
        var box = await InsertUomAsync(db, "BOX", "箱", precision: 2);
        var pallet = await InsertUomAsync(db, "PLT", "托", precision: 0);
        var ton = await InsertUomAsync(db, "TON", "吨", precision: 3);

        // 全局换算：1 BOX = 10 KG；1 TON = 1000 KG
        await db.Insertable(new MdUomConversion { FromUomId = box.Id, ToUomId = kg.Id, Rate = 10m }).ExecuteCommandAsync();
        await db.Insertable(new MdUomConversion { FromUomId = ton.Id, ToUomId = kg.Id, Rate = 1000m }).ExecuteCommandAsync();

        // 物料专属换算：1 BOX = 12.5 KG（应覆盖全局 10）；1 PLT = 100 KG
        var mat = await InsertMaterialAsync(db, "M-UOM-01", "铜棒", kg.Id);
        await db.Insertable(new MdMaterialUom { HeaderId = mat.Id, Sort = 1, UomId = box.Id, Rate = 12.5m }).ExecuteCommandAsync();
        await db.Insertable(new MdMaterialUom { HeaderId = mat.Id, Sort = 2, UomId = pallet.Id, Rate = 100m }).ExecuteCommandAsync();

        var service = new UomConversionService(db);

        // 1. 物料专属优先于全局：2 BOX -> 25.000 KG
        var matBoxToKg = await service.ConvertQtyAsync(mat.Id, box.Id, kg.Id, 2m);
        matBoxToKg.Should().Be(25m);

        // 2. 不传物料或无物料专属时走全局：2 BOX -> 20 KG
        var globalBoxToKg = await service.ConvertQtyAsync(null, box.Id, kg.Id, 2m);
        globalBoxToKg.Should().Be(20m);

        // 3. 物料专属双向换算（KG -> BOX，目标 BOX 精度 2）：10 KG / 12.5 = 0.80 BOX
        var matKgToBox = await service.ConvertQtyAsync(mat.Id, kg.Id, box.Id, 10m);
        matKgToBox.Should().Be(0.8m);

        // 4. 全局反向换算（KG -> TON，目标精度 3）：333.6 KG -> 0.334 TON（四舍五入）
        var kgToTon = await service.ConvertQtyAsync(mat.Id, kg.Id, ton.Id, 333.6m);
        kgToTon.Should().Be(0.334m);

        // 5. 物料专属双非库存单位桥接（BOX -> PLT，精度 0）：9 BOX = 112.5 KG = 1.125 PLT -> 1 PLT
        var boxToPallet = await service.ConvertQtyAsync(mat.Id, box.Id, pallet.Id, 9m);
        boxToPallet.Should().Be(1m);

        // 6. 找不到换算关系抛出 422 BizException
        var otherUom = await InsertUomAsync(db, "L", "升", precision: 2);
        var act = () => service.ConvertQtyAsync(mat.Id, box.Id, otherUom.Id, 1m);
        var ex = await act.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
    }

    [Fact]
    public async Task SceneLocationQuery_ShouldFollowPrioritySkipDisabledOrFrozenAndHandleZoneFallback()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        var uom = await InsertUomAsync(db, "PCS", "件", 0);

        var whMain = new MdWarehouse { Code = "WH-MAIN", Name = "主仓", LocationRequired = true };
        var whDoc = new MdWarehouse { Code = "WH-DOC", Name = "单据仓", LocationRequired = false };
        await db.Insertable(whMain).ExecuteCommandAsync();
        await db.Insertable(whDoc).ExecuteCommandAsync();

        var zoneA = new MdZone { WarehouseId = whMain.Id, Code = "Z-A", Name = "A区" };
        var zoneFrozen = new MdZone { WarehouseId = whMain.Id, Code = "Z-FRZ", Name = "冻结区", IsFrozen = true };
        await db.Insertable(zoneA).ExecuteCommandAsync();
        await db.Insertable(zoneFrozen).ExecuteCommandAsync();

        var locDisabled = new MdLocation { WarehouseId = whMain.Id, ZoneId = zoneA.Id, Code = "A-01", Name = "停用库位", Status = MasterDataStatus.Disabled };
        var locFrozen = new MdLocation { WarehouseId = whMain.Id, ZoneId = zoneA.Id, Code = "A-02", Name = "冻结库位", IsFrozen = true };
        var locPdaFrozen = new MdLocation { WarehouseId = whMain.Id, ZoneId = zoneA.Id, Code = "A-03", Name = "盘点冻结库位" };
        var locGood = new MdLocation { WarehouseId = whMain.Id, ZoneId = zoneA.Id, Code = "A-04", Name = "可用库位" };
        var locPreset = new MdLocation { WarehouseId = whMain.Id, ZoneId = zoneA.Id, Code = "A-PRESET", Name = "物料预设库位" };
        var locDocDefault = new MdLocation { WarehouseId = whDoc.Id, Code = "DEFAULT", Name = "默认库位", IsDefault = true };
        await db.Insertable(new[] { locDisabled, locFrozen, locPdaFrozen, locGood, locPreset, locDocDefault }).ExecuteCommandAsync();

        var mat = await InsertMaterialAsync(
            db,
            "M-LOC-01",
            "铝板",
            uom.Id,
            defaultWarehouseId: whMain.Id,
            defaultLocationId: locPreset.Id);

        // 优先级 1: 停用；优先级 2: 库位冻结；优先级 3: 外部盘点冻结；优先级 4: 可用库位
        await db.Insertable(new[]
        {
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 1, SceneCode = MaterialLocationScenes.Inbound, Priority = 1, WarehouseId = whMain.Id, ZoneId = zoneA.Id, LocationId = locDisabled.Id },
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 2, SceneCode = MaterialLocationScenes.Inbound, Priority = 2, WarehouseId = whMain.Id, ZoneId = zoneA.Id, LocationId = locFrozen.Id },
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 3, SceneCode = MaterialLocationScenes.Inbound, Priority = 3, WarehouseId = whMain.Id, ZoneId = zoneA.Id, LocationId = locPdaFrozen.Id },
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 4, SceneCode = MaterialLocationScenes.Inbound, Priority = 4, WarehouseId = whMain.Id, ZoneId = zoneA.Id, LocationId = locGood.Id },
            // 发料场景配置了库区默认（先尝试冻结库区，再尝试可用库区 Z-A）
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 5, SceneCode = MaterialLocationScenes.Issue, Priority = 1, WarehouseId = whMain.Id, ZoneId = zoneFrozen.Id, LocationId = null },
            new MdMaterialLocation { HeaderId = mat.Id, Sort = 6, SceneCode = MaterialLocationScenes.Issue, Priority = 2, WarehouseId = whMain.Id, ZoneId = zoneA.Id, LocationId = null }
        }).ExecuteCommandAsync();

        var checker = new DefaultLocationFreezeChecker(
            db,
            [new FakeLocationFreezeContributor((locId, _, _) =>
                locId == locPdaFrozen.Id
                    ? new LocationFreezeCheckResult(false, false, true, "库位盘点中")
                    : null)]);

        var query = new SceneLocationQueryService(db, checker);
        var resolver = new MasterDataSceneDefaultResolver(query);

        // 1. 入库场景跳过 P1(停用), P2(冻结), P3(盘点冻结) -> 命中 P4 (locGood)
        var inbound = await resolver.ResolveAsync(new SceneDefaultResolveContext(
            TargetPage: "purchase_receipt",
            TargetDetail: "lines",
            SceneCode: MaterialLocationScenes.Inbound,
            MaterialId: mat.Id,
            WarehouseId: whDoc.Id));
        inbound.Should().NotBeNull();
        inbound!.WarehouseId.Should().Be(whMain.Id);
        inbound.ZoneId.Should().Be(zoneA.Id);
        inbound.LocationId.Should().Be(locGood.Id);
        inbound.WarehouseCode.Should().Be("WH-MAIN");
        inbound.LocationCode.Should().Be("A-04");

        // 2. 发料场景跳过冻结库区 -> 从可用库区 Z-A 解析出第一个可用库位 (locGood)
        var issue = await query.ResolveSceneLocationAsync(mat.Id, MaterialLocationScenes.Issue, whDoc.Id);
        issue.Should().NotBeNull();
        issue!.ZoneId.Should().Be(zoneA.Id);
        issue.LocationId.Should().Be(locGood.Id);

        // 3. 未配置场景（如 scrap）时回落到物料预设仓位 (locPreset)
        var scrap = await query.ResolveSceneLocationAsync(mat.Id, MaterialLocationScenes.Scrap, whDoc.Id);
        scrap.Should().NotBeNull();
        scrap!.LocationId.Should().Be(locPreset.Id);
        scrap.LocationCode.Should().Be("A-PRESET");

        // 4. 无物料预设时回落到单据仓库默认库位 (locDocDefault)
        var matNoPreset = await InsertMaterialAsync(db, "M-LOC-02", "无预设物料", uom.Id);
        var docFallback = await query.ResolveSceneLocationAsync(matNoPreset.Id, MaterialLocationScenes.Inbound, whDoc.Id);
        docFallback.Should().NotBeNull();
        docFallback!.WarehouseId.Should().Be(whDoc.Id);
        docFallback.LocationId.Should().Be(locDocDefault.Id);
        docFallback.LocationCode.Should().Be("DEFAULT");

        // 5. 都没有时返回 null
        var none = await query.ResolveSceneLocationAsync(matNoPreset.Id, MaterialLocationScenes.Inbound, warehouseId: null);
        none.Should().BeNull();
    }

    [Fact]
    public async Task BomQueryService_ShouldDetectDirectAndMultiHopCyclesAndAllowDiamondDag()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        var uom = await InsertUomAsync(db, "PCS", "件", 0);
        var mA = await InsertMaterialAsync(db, "MAT-A", "成品A", uom.Id);
        var mB = await InsertMaterialAsync(db, "MAT-B", "半成品B", uom.Id);
        var mC = await InsertMaterialAsync(db, "MAT-C", "半成品C", uom.Id);
        var mD = await InsertMaterialAsync(db, "MAT-D", "原料D", uom.Id);

        // 已存在：B -> C，C -> D，B -> D（菱形无环）
        var bomB = new MdBom { ParentMaterialId = mB.Id, BomVersion = "V1", Status = MasterDataStatus.Enabled };
        var bomC = new MdBom { ParentMaterialId = mC.Id, BomVersion = "V1", Status = MasterDataStatus.Enabled };
        await db.Insertable(bomB).ExecuteCommandAsync();
        await db.Insertable(bomC).ExecuteCommandAsync();
        await db.Insertable(new[]
        {
            new MdBomLine { HeaderId = bomB.Id, Sort = 1, ChildMaterialId = mC.Id, Qty = 1m, UomId = uom.Id },
            new MdBomLine { HeaderId = bomB.Id, Sort = 2, ChildMaterialId = mD.Id, Qty = 2m, UomId = uom.Id },
            new MdBomLine { HeaderId = bomC.Id, Sort = 1, ChildMaterialId = mD.Id, Qty = 1m, UomId = uom.Id }
        }).ExecuteCommandAsync();

        var bomQuery = new BomQueryService(db);

        // 1. 合法菱形有向无环图 A -> {B, C}（B->C->D, B->D）应通过
        await bomQuery.ValidateBomNoCycleAsync(mA.Id, [mB.Id, mC.Id]);

        // 2. 直接自环 A -> A 应拦截并包含环路路径
        var selfAct = () => bomQuery.ValidateBomNoCycleAsync(mA.Id, [mA.Id]);
        var selfEx = await selfAct.Should().ThrowAsync<BizException>();
        selfEx.Which.HttpStatusCode.Should().Be(422);
        selfEx.Which.Message.Should().Contain("MAT-A -> MAT-A");

        // 3. 多跳环路：保存 A -> B（已有）后若再将 C 改为包含 A（C -> A -> B -> C），应检测出环路
        var bomA = new MdBom { ParentMaterialId = mA.Id, BomVersion = "V1", Status = MasterDataStatus.Enabled };
        await db.Insertable(bomA).ExecuteCommandAsync();
        await db.Insertable(new MdBomLine { HeaderId = bomA.Id, Sort = 1, ChildMaterialId = mB.Id, Qty = 1m, UomId = uom.Id }).ExecuteCommandAsync();

        var multiHopAct = () => bomQuery.ValidateBomNoCycleAsync(mC.Id, [mA.Id]);
        var multiEx = await multiHopAct.Should().ThrowAsync<BizException>();
        multiEx.Which.HttpStatusCode.Should().Be(422);
        multiEx.Which.Message.Should().Contain("MAT-C -> MAT-A -> MAT-B -> MAT-C");

        // 4. 读取生效 BOM 明细
        var lines = await bomQuery.GetActiveBomLinesAsync(mB.Id);
        lines.Should().HaveCount(2);
        lines.Select(l => l.ChildMaterialCode).Should().ContainInOrder("MAT-C", "MAT-D");
    }

    [Fact]
    public async Task ParamDefinitionProvider_ShouldRegisterAllEightSpec98Parameters()
    {
        var provider = new MasterDataParamDefinitionProvider();
        var defs = provider.GetDefinitions().ToList();

        defs.Should().HaveCount(9);
        var byKey = defs.ToDictionary(d => d.Key, StringComparer.Ordinal);

        byKey.Keys.Should().BeEquivalentTo(
        [
            "inv.over_receipt_percent",
            "inv.fifo_level",
            "inv.fifo_order",
            "doc.auto_audit",
            "doc.allow_over_issue",
            "qm.recheck_max_times",
            "barcode.container_allow_mixed",
            "stocktake.recount_threshold",
            "stocktake.blind_count"
        ]);

        byKey["inv.over_receipt_percent"].ValueType.Should().Be(ParamValueTypes.Decimal);
        byKey["inv.over_receipt_percent"].DefaultValue.Should().Be("0");
        byKey["inv.over_receipt_percent"].Scopes.Should().ContainInOrder(
            ParamScopeTypes.Material, ParamScopeTypes.Partner, ParamScopeTypes.Category, ParamScopeTypes.Global);

        byKey["inv.fifo_level"].ValueType.Should().Be(ParamValueTypes.Enum);
        byKey["inv.fifo_level"].EnumOptions.Should().HaveCount(4);
        byKey["inv.fifo_level"].Scopes.Should().ContainInOrder(
            ParamScopeTypes.Material, ParamScopeTypes.Category, ParamScopeTypes.Warehouse, ParamScopeTypes.Global);

        byKey["inv.fifo_order"].ValueType.Should().Be(ParamValueTypes.Enum);
        byKey["inv.fifo_order"].EnumOptions.Should().HaveCount(4);

        byKey["doc.auto_audit"].ValueType.Should().Be(ParamValueTypes.Bool);
        byKey["doc.auto_audit"].Scopes.Should().ContainInOrder(ParamScopeTypes.Warehouse, ParamScopeTypes.Global);

        byKey["doc.allow_over_issue"].ValueType.Should().Be(ParamValueTypes.Bool);
        byKey["qm.recheck_max_times"].ValueType.Should().Be(ParamValueTypes.Int);
        byKey["barcode.container_allow_mixed"].ValueType.Should().Be(ParamValueTypes.Bool);
        byKey["stocktake.recount_threshold"].ValueType.Should().Be(ParamValueTypes.Decimal);
        byKey["stocktake.blind_count"].ValueType.Should().Be(ParamValueTypes.Bool);
        byKey["stocktake.blind_count"].DefaultValue.Should().Be("false");
        byKey["stocktake.blind_count"].Scopes.Should().ContainInOrder(ParamScopeTypes.Warehouse, ParamScopeTypes.Global);

        defs.Should().AllSatisfy(d => d.Description.Should().NotBeNullOrWhiteSpace());
    }

    [Fact]
    public async Task GuardsAndQueries_ShouldEnforceControlTypeReferenceAndPartnerConstraints()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        var uom = await InsertUomAsync(db, "PCS", "件", 0);
        var mat = await InsertMaterialAsync(db, "M-GRD-01", "控制器", uom.Id, MaterialControlTypes.Lot);
        var parentMat = await InsertMaterialAsync(db, "M-GRD-PARENT", "整机", uom.Id, MaterialControlTypes.Unit);

        // 1. 管控类型变更守卫：无库存/条码时允许变更，有外部占用时拦截 422
        var guardAllow = new DefaultMaterialControlTypeChangeGuard(db);
        await guardAllow.EnsureCanChangeAsync(mat.Id, MaterialControlTypes.Item);

        var guardBlocked = new DefaultMaterialControlTypeChangeGuard(
            db,
            [new FakeControlTypeUsageProvider((id, _, _) =>
                id == mat.Id
                    ? new MaterialControlTypeUsageResult(true, "物料已有库存或条码记录，请先清空库存")
                    : new MaterialControlTypeUsageResult(false))]);

        var ctAct = () => guardBlocked.EnsureCanChangeAsync(mat.Id, MaterialControlTypes.Unit);
        var ctEx = await ctAct.Should().ThrowAsync<BizException>();
        ctEx.Which.HttpStatusCode.Should().Be(422);

        // 若专属包装规格每包数量 != 1，切换为单品码应被拦截
        await db.Insertable(new MdPackageSpec
        {
            Code = "PKG-10",
            Name = "10件装",
            MaterialId = mat.Id,
            QtyPerPack = 10m,
            UomId = uom.Id
        }).ExecuteCommandAsync();

        var pkgAct = () => guardAllow.EnsureCanChangeAsync(mat.Id, MaterialControlTypes.Unit);
        var pkgEx = await pkgAct.Should().ThrowAsync<BizException>();
        pkgEx.Which.HttpStatusCode.Should().Be(422);

        // 2. 引用守卫：被 BOM 引用时禁止删除物料，外部引用禁止停用
        var bom = new MdBom { ParentMaterialId = parentMat.Id, BomVersion = "V1", Status = MasterDataStatus.Enabled };
        await db.Insertable(bom).ExecuteCommandAsync();
        await db.Insertable(new MdBomLine { HeaderId = bom.Id, Sort = 1, ChildMaterialId = mat.Id, Qty = 1m, UomId = uom.Id }).ExecuteCommandAsync();

        var refGuard = new MasterDataReferenceGuard(
            db,
            [new FakeExternalRefChecker((entityType, id, op) =>
                entityType == "md_material" && id == mat.Id && op == MasterDataReferenceOperation.Disable
                    ? new MasterDataReferenceCheckResult(true, "物料存在未关闭单据")
                    : new MasterDataReferenceCheckResult(false))]);

        var delMatAct = () => refGuard.EnsureCanDeleteAsync("md_material", mat.Id);
        (await delMatAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        var disMatAct = () => refGuard.EnsureCanDisableAsync("md_material", mat.Id);
        (await disMatAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 被物料引用的计量单位也禁止删除
        var delUomAct = () => refGuard.EnsureCanDeleteAsync("md_uom", uom.Id);
        (await delUomAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 3. 往来单位角色校验 + 仓库库位归属校验
        var customerOnly = new MdPartner { Code = "C-001", Name = "仅客户", IsCustomer = true, IsSupplier = false };
        await db.Insertable(customerOnly).ExecuteCommandAsync();
        var partnerQueries = new PartnerQueries(db);
        var supAct = () => partnerQueries.EnsureEnabledAsync(customerOnly.Id, requireSupplier: true);
        (await supAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        var wh1 = new MdWarehouse { Code = "WH-1", Name = "一仓" };
        var wh2 = new MdWarehouse { Code = "WH-2", Name = "二仓" };
        await db.Insertable(wh1).ExecuteCommandAsync();
        await db.Insertable(wh2).ExecuteCommandAsync();
        var locWh2 = new MdLocation { WarehouseId = wh2.Id, Code = "L-01", Name = "二仓库位" };
        await db.Insertable(locWh2).ExecuteCommandAsync();

        var whQueries = new WarehouseQueries(db);
        var locBelongAct = () => whQueries.EnsureLocationBelongsToWarehouseAsync(locWh2.Id, wh1.Id);
        (await locBelongAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        var matQueries = new MaterialQueries(db);
        var profile = await matQueries.GetProfileAsync(mat.Id);
        profile.Should().NotBeNull();
        profile!.Material.Code.Should().Be("M-GRD-01");
    }

    [Fact]
    public async Task EdgeCases_ShouldCoverPhysicalStockTableFallbackSameUomRoundingZoneNoLocationsAndUniqueChecks()
    {
        using var scope = new MasterDataTestScope();
        var db = scope.Db;

        var uom2 = await InsertUomAsync(db, "M", "米", precision: 2);
        var uom3 = await InsertUomAsync(db, "KM", "千米", precision: 3);
        await db.Insertable(new MdUomConversion
        {
            FromUomId = uom3.Id,
            ToUomId = uom2.Id,
            Rate = 1000m,
            Status = MasterDataStatus.Disabled
        }).ExecuteCommandAsync();

        var uomSvc = new UomConversionService(db);
        // 同单位换算按目标单位精度四舍五入
        (await uomSvc.ConvertQtyAsync(null, uom2.Id, uom2.Id, 12.345m)).Should().Be(12.35m);

        // 已停用的全局换算不应生效
        var disabledConvAct = () => uomSvc.ConvertQtyAsync(null, uom3.Id, uom2.Id, 1m);
        (await disabledConvAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 模拟存在 inv_balance 物理表时的兜底拦截
        var mat = await InsertMaterialAsync(db, "M-EDGE-01", "铜线", uom2.Id, MaterialControlTypes.Lot);
        await db.Ado.ExecuteCommandAsync(
            "CREATE TABLE \"inv_balance\" (\"id\" INTEGER PRIMARY KEY, \"tenant_id\" INTEGER NOT NULL, \"is_deleted\" INTEGER NOT NULL, \"material_id\" INTEGER NOT NULL, \"on_hand\" NUMERIC NOT NULL, \"locked\" NUMERIC NOT NULL)");
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO \"inv_balance\" (\"id\", \"tenant_id\", \"is_deleted\", \"material_id\", \"on_hand\", \"locked\") VALUES (1, 1, 0, @mid, 5, 0)",
            new[] { new SugarParameter("@mid", mat.Id) });

        var ctGuard = new DefaultMaterialControlTypeChangeGuard(db);
        var stockTableAct = () => ctGuard.EnsureCanChangeAsync(mat.Id, MaterialControlTypes.Item);
        (await stockTableAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 库区默认下无库位时返回 ZoneId；SourceHeader 覆盖 scene_code
        var wh = new MdWarehouse { Code = "WH-Z", Name = "库区仓" };
        await db.Insertable(wh).ExecuteCommandAsync();
        var zoneEmpty = new MdZone { WarehouseId = wh.Id, Code = "Z-EMPTY", Name = "空库区" };
        await db.Insertable(zoneEmpty).ExecuteCommandAsync();
        await db.Insertable(new MdMaterialLocation
        {
            HeaderId = mat.Id,
            Sort = 1,
            SceneCode = MaterialLocationScenes.TransferIn,
            Priority = 1,
            WarehouseId = wh.Id,
            ZoneId = zoneEmpty.Id,
            LocationId = null
        }).ExecuteCommandAsync();

        var sceneSvc = new SceneLocationQueryService(db, new DefaultLocationFreezeChecker(db));
        var resolver = new MasterDataSceneDefaultResolver(sceneSvc);
        var resolved = await resolver.ResolveAsync(new SceneDefaultResolveContext(
            TargetPage: "transfer_in",
            TargetDetail: "lines",
            SceneCode: "rule_code_ignored",
            MaterialId: mat.Id,
            WarehouseId: wh.Id,
            SourceHeader: new Dictionary<string, object?> { ["scene_code"] = MaterialLocationScenes.TransferIn }));

        resolved.Should().NotBeNull();
        resolved!.WarehouseId.Should().Be(wh.Id);
        resolved.ZoneId.Should().Be(zoneEmpty.Id);
        resolved.LocationId.Should().BeNull();

        // 物料/往来编码唯一性与停用校验
        var matQueries = new MaterialQueries(db);
        var dupMatAct = () => matQueries.EnsureCodeUniqueAsync("M-EDGE-01");
        (await dupMatAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);
        await matQueries.EnsureCodeUniqueAsync("M-EDGE-01", excludeId: mat.Id);

        var partner = new MdPartner { Code = "P-DUAL", Name = "双身份伙伴", IsSupplier = true, IsCustomer = true };
        await db.Insertable(partner).ExecuteCommandAsync();
        await db.Insertable(new MdPartnerContact { HeaderId = partner.Id, Sort = 1, Name = "张三", IsDefault = true }).ExecuteCommandAsync();

        var partnerQueries = new PartnerQueries(db);
        var okPartner = await partnerQueries.EnsureEnabledAsync(partner.Id, requireSupplier: true, requireCustomer: true);
        okPartner.Code.Should().Be("P-DUAL");
        (await partnerQueries.GetContactsAsync(partner.Id)).Should().ContainSingle(c => c.Name == "张三");
    }
}
