using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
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

namespace Admin.Tests.Unit.Inventory;

public sealed class InventoryPostingKernelTests
{
    private sealed class TestCurrentUser(long userId = 3001L, long tenantId = 1L) : ICurrentUser
    {
        public long? UserId => userId;
        public long? TenantId => tenantId;
        public long? OrgId => 10L;
        public string? Account => "inv_tester";
        public string? Client => "web";
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => false;
        public bool IsTenantAdmin => true;
        public string? Jti => "inv-test-jti";
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class InventoryTestScope : IDisposable
    {
        private readonly SqliteConnection? _keepAlive;
        private readonly string? _tempFilePath;
        private readonly ServiceProvider _sp;
        private readonly IDisposable _tenantScope;

        public ISqlSugarClient Db { get; }
        public ICurrentTenant Tenant { get; }
        public ICurrentUser User { get; }
        public IDbLockManager LockManager { get; }
        public MutableTimeProvider TimeProvider { get; }
        public SerialNumberGenerator SerialGenerator { get; }
        public IBarcodePostingApplier BarcodeApplier { get; }
        public IContainerService ContainerService { get; }
        public IInventoryFreezeService FreezeService { get; }
        public IInventoryPostingKernel Kernel { get; }
        public string ConnectionString { get; }

        public InventoryTestScope(long tenantId = 1L, bool useFileDb = false, DateTimeOffset? fixedUtc = null)
        {
            if (useFileDb)
            {
                _tempFilePath = Path.Combine(Path.GetTempPath(), $"inv_kernel_test_{Guid.NewGuid():N}.db");
                ConnectionString = $"Data Source={_tempFilePath};Mode=ReadWriteCreate;Cache=Shared;Pooling=False";
            }
            else
            {
                var dbName = $"inv_unit_{Guid.NewGuid():N}";
                ConnectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
                _keepAlive = new SqliteConnection(ConnectionString);
                _keepAlive.Open();
            }

            TimeProvider = new MutableTimeProvider(fixedUtc ?? new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));

            var services = BuildServices(ConnectionString, tenantId, TimeProvider);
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
            InventorySchemaMigrator.InitializeTables(Db);

            SerialGenerator = new SerialNumberGenerator(Db, TimeProvider);
            BarcodeApplier = new BarcodePostingApplier(Db, LockManager, SerialGenerator, User, Tenant, TimeProvider);
            ContainerService = new ContainerService(Db, LockManager, SerialGenerator, User, Tenant, null, TimeProvider);
            FreezeService = new InventoryFreezeService(Db, LockManager, User, Tenant, TimeProvider);
            Kernel = new InventoryPostingKernel(Db, LockManager, FreezeService, User, Tenant, BarcodeApplier, ContainerService, TimeProvider);
        }

        public static ServiceCollection BuildServices(string connectionString, long tenantId, TimeProvider timeProvider)
        {
            var services = new ServiceCollection();
            services.Configure<DatabaseOptions>(opt =>
            {
                opt.DbType = "Sqlite";
                opt.ConnectionString = connectionString;
                opt.EnableSqlLog = false;
            });
            services.AddScoped<ICurrentUser>(_ => new TestCurrentUser(3001L, tenantId));
            services.AddScoped<ICurrentTenant, TenantContext>();
            services.AddScoped<IDataScopeContext, DataScopeContext>();
            services.AddSingleton<IDbLockManager, DbLockManager>();
            services.AddSingleton(timeProvider);
            services.AddAdminSqlSugar();
            services.AddScoped<ISerialNumberGenerator>(sp =>
                new SerialNumberGenerator(sp.GetRequiredService<ISqlSugarClient>(), timeProvider));
            services.AddScoped<IBarcodePostingApplier, BarcodePostingApplier>();
            services.AddScoped<IContainerService>(sp => new ContainerService(
                sp.GetRequiredService<ISqlSugarClient>(),
                sp.GetRequiredService<IDbLockManager>(),
                sp.GetRequiredService<ISerialNumberGenerator>(),
                sp.GetRequiredService<ICurrentUser>(),
                sp.GetRequiredService<ICurrentTenant>(),
                null,
                timeProvider));
            services.AddScoped<IInventoryFreezeService, InventoryFreezeService>();
            services.AddScoped<IInventoryPostingKernel, InventoryPostingKernel>();
            return services;
        }

        public ServiceProvider BuildIndependentServiceProvider(long tenantId = 1L)
            => BuildServices(ConnectionString, tenantId, TimeProvider).BuildServiceProvider();

        public BarcodeGenerationService CreateBarcodeGenerationService()
            => new(Db, LockManager, SerialGenerator, User, Tenant, TimeProvider);

        public BarcodeOperationService CreateBarcodeOperationService(IEnumerable<IBarcodeReplaceStockHook>? hooks = null)
            => new(Db, LockManager, SerialGenerator, User, Tenant, hooks, null, TimeProvider);

        public void Dispose()
        {
            _tenantScope.Dispose();
            _sp.Dispose();
            _keepAlive?.Dispose();
            SqliteConnection.ClearAllPools();
            if (_tempFilePath is not null && File.Exists(_tempFilePath))
            {
                try { File.Delete(_tempFilePath); } catch { /* 忽略临时文件占用 */ }
            }
        }
    }

    private sealed record TestMasterData(
        MdUom Uom,
        MdMaterial Material,
        MdWarehouse Wh1,
        MdLocation Loc1,
        MdLocation Loc2,
        MdWarehouse Wh2,
        MdLocation Wh2Loc1);

    private static async Task<TestMasterData> SeedMasterDataAsync(
        ISqlSugarClient db,
        string controlType = MaterialControlTypes.Lot,
        string inspectMode = MaterialInspectModes.Exempt)
    {
        var uom = new MdUom { Code = "PCS", Name = "件", Precision = 2, Status = MasterDataStatus.Enabled };
        await db.Insertable(uom).ExecuteCommandAsync();

        var material = new MdMaterial
        {
            Code = $"MAT-{Guid.NewGuid():N}"[..12],
            Name = "测试物料",
            StockUomId = uom.Id,
            ControlType = controlType,
            InspectMode = inspectMode,
            Status = MasterDataStatus.Enabled
        };
        await db.Insertable(material).ExecuteCommandAsync();

        var wh1 = new MdWarehouse { Code = "WH-01", Name = "主仓库", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
        var wh2 = new MdWarehouse { Code = "WH-02", Name = "分仓库", Type = WarehouseTypes.Normal, Status = MasterDataStatus.Enabled };
        await db.Insertable(new List<MdWarehouse> { wh1, wh2 }).ExecuteCommandAsync();

        var loc1 = new MdLocation { WarehouseId = wh1.Id, Code = "L-01", Name = "A01", Status = MasterDataStatus.Enabled };
        var loc2 = new MdLocation { WarehouseId = wh1.Id, Code = "L-02", Name = "A02", Status = MasterDataStatus.Enabled };
        var wh2Loc1 = new MdLocation { WarehouseId = wh2.Id, Code = "L-21", Name = "B01", Status = MasterDataStatus.Enabled };
        await db.Insertable(new List<MdLocation> { loc1, loc2, wh2Loc1 }).ExecuteCommandAsync();

        return new TestMasterData(uom, material, wh1, loc1, loc2, wh2, wh2Loc1);
    }

    [Fact]
    public async Task Inbound_Outbound_And_AtomicNegativeStockGuard_ShouldWorkAndIntegrateWithControlTypeGuard()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db, MaterialControlTypes.Item);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, null);

        // 1. 合格入库 100（非批号物料 LotNo 规范为空串 ""）
        var inRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-in-1",
            SourcePage = "purchase_inbound",
            SourceId = 1001,
            SourceNo = "PI-001",
            Action = "execute",
            Commands = [PostingCommand.In(key, 100m, InventoryChangeTypes.PurchaseInbound)]
        });

        inRes.Duplicated.Should().BeFalse();
        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal.Should().NotBeNull();
        bal!.LotNo.Should().Be(string.Empty);
        bal.OnHand.Should().Be(100m);
        bal.Locked.Should().Be(0m);
        bal.Available.Should().Be(100m);
        bal.FirstInDate.Should().Be(scope.TimeProvider.GetUtcNow().UtcDateTime);

        // 验证 DefaultMaterialControlTypeChangeGuard 原生 SQL 查询 inv_balance 生效
        var ctGuard = new DefaultMaterialControlTypeChangeGuard(db);
        var ctAct = () => ctGuard.EnsureCanChangeAsync(md.Material.Id, MaterialControlTypes.Lot);
        (await ctAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 2. 正常出库 35 -> 在库 65，可用 65
        var outRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-out-1",
            SourcePage = "sales_outbound",
            SourceId = 2001,
            SourceNo = "SO-001",
            Action = "execute",
            Commands = [PostingCommand.Out(key, 35m, InventoryChangeTypes.SalesOutbound)]
        });
        outRes.CommandResults[0].BalanceAfter.Should().Be(65m);

        // 3. 批量原子性：第 1 条扣 10、第 2 条扣 80（超可用 65）-> 整批 422 回滚，第 1 条也不能生效
        var badBatch = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-out-fail",
            SourcePage = "sales_outbound",
            SourceId = 2002,
            SourceNo = "SO-002",
            Action = "execute",
            Commands =
            [
                PostingCommand.Out(key, 10m, InventoryChangeTypes.SalesOutbound),
                PostingCommand.Out(key, 80m, InventoryChangeTypes.SalesOutbound)
            ]
        });
        var ex = await badBatch.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        ex.Which.Message.Should().Contain("可用不足，当前可发 55");

        var balAfterFail = await db.Queryable<InvBalance>().Where(b => b.Id == bal.Id).FirstAsync();
        balAfterFail!.OnHand.Should().Be(65m);
        (await db.Queryable<InvLedger>().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task NeedsCheck_Balance_ShouldTreatAvailableAsZero_AndBlockOutbound()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-CHK-01");

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-chk-in",
            SourcePage = "other_inbound",
            SourceId = 101,
            Action = "execute",
            Commands = [PostingCommand.In(key, 50m, InventoryChangeTypes.OtherInbound)]
        });

        await db.Updateable<InvBalance>()
            .SetColumns(b => b.NeedsCheck == true)
            .Where(b => b.MaterialId == md.Material.Id)
            .ExecuteCommandAsync();

        var outAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-chk-out",
            SourcePage = "sales_outbound",
            SourceId = 102,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 5m, InventoryChangeTypes.SalesOutbound)]
        });

        var ex = await outAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        ex.Which.Message.Should().Contain("当前维度库存待核，可用量为 0");
    }

    [Fact]
    public async Task Lock_Unlock_QcPendingInbound_And_AllowedLockConsumption_ShouldFollowSpecTable()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-LOCK-01");

        // 1. 待检入库 40（同步加 qc_pending 锁）：OnHand=40, Locked=40, Available=0
        var inLockedRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-lock-in",
            SourcePage = "purchase_inbound",
            SourceId = 301,
            SourceNo = "PI-301",
            Action = "execute",
            Commands = [PostingCommand.In(key, 40m, InventoryChangeTypes.PurchaseInbound, lockReason: InventoryLockReasons.QcPending)]
        });

        var lockId = inLockedRes.CommandResults[0].LockId!.Value;
        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(40m);
        bal.Locked.Should().Be(40m);
        bal.Available.Should().Be(0m);

        // 常规出库被拦截（可用 0）
        var normalOutAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-lock-normal-out",
            SourcePage = "sales_outbound",
            SourceId = 302,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 5m, InventoryChangeTypes.SalesOutbound)]
        });
        (await normalOutAct.Should().ThrowAsync<BizException>()).Which.Message.Should().Contain("可用不足，当前可发 0");

        // 2. 检验合格解锁 25 -> OnHand=40, Locked=15, Available=25，锁记录状态=partial
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-unlock-1",
            SourcePage = "iqc_inspect",
            SourceId = 303,
            Action = "unlock",
            Commands = [PostingCommand.Unlock(key, 25m, lockId: lockId, detailReason: "抽检合格释放")]
        });

        bal = await db.Queryable<InvBalance>().Where(b => b.Id == bal.Id).FirstAsync();
        bal!.Locked.Should().Be(15m);
        bal.Available.Should().Be(25m);
        var lk = await db.Queryable<InvLock>().Where(l => l.Id == lockId).FirstAsync();
        lk!.Status.Should().Be(InventoryLockStatuses.Partial);
        lk.ReleasedQty.Should().Be(25m);

        // 3. 手动管理锁：对可用 25 中的 10 加 admin_freeze 锁 -> OnHand=40, Locked=25, Available=15
        var adminLockRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-admin-lock",
            SourcePage = "inv_lock",
            SourceId = 304,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 10m, InventoryLockReasons.AdminFreeze, "客服要求冻结")]
        });
        var adminLockId = adminLockRes.CommandResults[0].LockId!.Value;

        bal = await db.Queryable<InvBalance>().Where(b => b.Id == bal.Id).FirstAsync();
        bal!.OnHand.Should().Be(40m);
        bal.Locked.Should().Be(25m);
        bal.Available.Should().Be(15m);

        // 4. 报废出库动用 qc_pending 锁（Spec §11.6 混合消耗）：出库 18 = qc_pending 锁 15 + 可用库存 3
        //    admin_freeze 锁不属于允许原因不得动用；消耗后 OnHand=22, Locked=10, Available=12
        var scrapRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "k-scrap-mixed",
            SourcePage = "scrap_outbound",
            SourceId = 305,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 18m, InventoryChangeTypes.ScrapOutbound, fromLockReasons: [InventoryLockReasons.QcPending])]
        });
        scrapRes.CommandResults[0].ConsumedLocks.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new PostingLockConsumption(lockId, 15m));

        bal = await db.Queryable<InvBalance>().Where(b => b.Id == bal.Id).FirstAsync();
        bal!.OnHand.Should().Be(22m);
        bal.Locked.Should().Be(10m);
        bal.Available.Should().Be(12m);
        lk = await db.Queryable<InvLock>().Where(l => l.Id == lockId).FirstAsync();
        lk!.Status.Should().Be(InventoryLockStatuses.Released);

        // admin_freeze 锁全程未被动用
        var adminLock = await db.Queryable<InvLock>().Where(l => l.Id == adminLockId).FirstAsync();
        adminLock!.ReleasedQty.Should().Be(0m);
        adminLock.Status.Should().Be(InventoryLockStatuses.Active);
    }

    [Fact]
    public async Task Outbound_FromLockReasons_WithPureAvailableStock_ShouldSucceedFromAvailable()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-01");

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 810,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });

        // 无任何锁：退供出库声明可动用 qc_unqualified 锁，锁可消耗为 0，应全部改从可用库存出（Spec §11.6 混合消耗）
        var outRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl-out-6",
            SourcePage = "pur_return",
            SourceId = 811,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 6m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });

        outRes.CommandResults[0].ConsumedLocks.Should().BeEmpty();
        outRes.CommandResults[0].AffectedLockIds.Should().BeEmpty();
        outRes.CommandResults[0].BalanceAfter.Should().Be(4m);
        outRes.CommandResults[0].LockedAfter.Should().Be(0m);

        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(4m);
        bal.Locked.Should().Be(0m);
        bal.Available.Should().Be(4m);
    }

    [Fact]
    public async Task Outbound_FromLockReasons_MixedConsumption_ShouldConsumeLocksFirstThenAvailable()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-02");

        // 在库 10，其中 qc_unqualified 锁 4（Available=6）
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl2-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 820,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });
        var lockRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl2-lock-4",
            SourcePage = "pur_iqc",
            SourceId = 821,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 4m, InventoryLockReasons.QcUnqualified, "复检不合格")]
        });
        var lockId = lockRes.CommandResults[0].LockId!.Value;

        // 出库 7 = 锁消耗 4 + 可用消耗 3 -> OnHand=3, Locked=0，锁全部释放
        var outRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl2-out-7",
            SourcePage = "pur_return",
            SourceId = 822,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 7m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });

        outRes.CommandResults[0].ConsumedLocks.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new PostingLockConsumption(lockId, 4m));
        outRes.CommandResults[0].BalanceAfter.Should().Be(3m);
        outRes.CommandResults[0].LockedAfter.Should().Be(0m);

        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(3m);
        bal.Locked.Should().Be(0m);
        bal.Available.Should().Be(3m);

        var lk = await db.Queryable<InvLock>().Where(l => l.Id == lockId).FirstAsync();
        lk!.ReleasedQty.Should().Be(4m);
        lk.Status.Should().Be(InventoryLockStatuses.Released);
        lk.ReleasedBy.Should().Be(scope.User.UserId);
        lk.ReleasedAt.Should().NotBeNull();

        // 流水只追加一条，数量为整单 7
        var ledgers = await db.Queryable<InvLedger>().Where(l => l.PostingId == outRes.PostingId).ToListAsync();
        ledgers.Should().ContainSingle();
        ledgers[0].Qty.Should().Be(7m);
        ledgers[0].Direction.Should().Be(InventoryDirections.Out);
    }

    [Fact]
    public async Task Outbound_FromLockReasons_LockSufficient_ShouldConsumeOnlyLocks()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-03");

        // 在库 10、锁 8（Available=2），出库 5 -> 全部走锁（回归旧路径）
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl3-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 830,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });
        var lockRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl3-lock-8",
            SourcePage = "pur_iqc",
            SourceId = 831,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 8m, InventoryLockReasons.QcUnqualified, "抽检不合格")]
        });
        var lockId = lockRes.CommandResults[0].LockId!.Value;

        var outRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl3-out-5",
            SourcePage = "pur_return",
            SourceId = 832,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 5m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });

        outRes.CommandResults[0].ConsumedLocks.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new PostingLockConsumption(lockId, 5m));

        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(5m);
        bal.Locked.Should().Be(3m);
        bal.Available.Should().Be(2m);

        var lk = await db.Queryable<InvLock>().Where(l => l.Id == lockId).FirstAsync();
        lk!.ReleasedQty.Should().Be(5m);
        lk.Status.Should().Be(InventoryLockStatuses.Partial);
    }

    [Fact]
    public async Task Outbound_FromLockReasons_InsufficientTotal_ShouldFailAtomically()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-04");

        // 在库 10、qc_unqualified 锁 2、admin_freeze 锁 5 -> Locked=7, Available=3
        // 出库 6：可动用锁 2 + 可用 3 = 5 < 6，整单失败且原子不变
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl4-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 840,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });
        var qcLockRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl4-lock-qc-2",
            SourcePage = "pur_iqc",
            SourceId = 841,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 2m, InventoryLockReasons.QcUnqualified, "复检不合格")]
        });
        var qcLockId = qcLockRes.CommandResults[0].LockId!.Value;
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl4-lock-admin-5",
            SourcePage = "inv_lock",
            SourceId = 842,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 5m, InventoryLockReasons.AdminFreeze, "客服冻结")]
        });

        var ledgerCountBefore = await db.Queryable<InvLedger>().CountAsync();
        var outAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl4-out-6",
            SourcePage = "pur_return",
            SourceId = 843,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 6m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });

        var ex = await outAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        // 提示信息同时携带两个口径：可动用锁定与可用
        ex.Which.Message.Should().Contain("可动用锁定 2");
        ex.Which.Message.Should().Contain("可用 3");

        // 原子性：库存、锁、流水均不变
        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(10m);
        bal.Locked.Should().Be(7m);
        bal.Available.Should().Be(3m);

        var qcLock = await db.Queryable<InvLock>().Where(l => l.Id == qcLockId).FirstAsync();
        qcLock!.ReleasedQty.Should().Be(0m);
        qcLock.Status.Should().Be(InventoryLockStatuses.Active);
        (await db.Queryable<InvLedger>().CountAsync()).Should().Be(ledgerCountBefore);
    }

    [Fact]
    public async Task Outbound_FromLockReasons_ShouldNotConsumeDisallowedLockReasons()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-05");

        // 在库 10、admin_freeze 锁 8 -> Available=2；退货声明 qc_unqualified 不得动用 admin_freeze 锁
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl5-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 850,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });
        var adminLockRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl5-lock-admin-8",
            SourcePage = "inv_lock",
            SourceId = 851,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 8m, InventoryLockReasons.AdminFreeze, "纠纷冻结")]
        });
        var adminLockId = adminLockRes.CommandResults[0].LockId!.Value;

        // 出库 4：可动用锁 0 + 可用 2 < 4 -> 失败
        var overAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl5-out-4",
            SourcePage = "pur_return",
            SourceId = 852,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 4m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });
        var ex = await overAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        ex.Which.Message.Should().Contain("可动用锁定 0");
        ex.Which.Message.Should().Contain("可用 2");

        // 出库 2：全部从可用出，admin_freeze 锁保持原样
        var outRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl5-out-2",
            SourcePage = "pur_return",
            SourceId = 853,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 2m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });
        outRes.CommandResults[0].ConsumedLocks.Should().BeEmpty();

        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(8m);
        bal.Locked.Should().Be(8m);
        bal.Available.Should().Be(0m);

        var adminLock = await db.Queryable<InvLock>().Where(l => l.Id == adminLockId).FirstAsync();
        adminLock!.ReleasedQty.Should().Be(0m);
        adminLock.Status.Should().Be(InventoryLockStatuses.Active);
        adminLock.ReleasedBy.Should().BeNull();
        adminLock.ReleasedAt.Should().BeNull();
    }

    [Fact]
    public async Task Outbound_FromLockReasons_NeedsCheck_ShouldBlockAvailablePart_ButAllowPureLockConsumption()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-FL-06");

        // 在库 10、qc_unqualified 锁 4 -> Available=6；随后整维度标待核
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl6-in-10",
            SourcePage = "purchase_inbound",
            SourceId = 860,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl6-lock-4",
            SourcePage = "pur_iqc",
            SourceId = 861,
            Action = "lock",
            Commands = [PostingCommand.Lock(key, 4m, InventoryLockReasons.QcUnqualified, "复检不合格")]
        });
        await db.Updateable<InvBalance>()
            .SetColumns(b => b.NeedsCheck == true)
            .Where(b => b.MaterialId == md.Material.Id)
            .ExecuteCommandAsync();

        // 混合消耗出库 7（锁 4 + 可用 3）：涉及可用库存消耗，待核拦截
        var mixedAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl6-out-7",
            SourcePage = "pur_return",
            SourceId = 862,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 7m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });
        var ex = await mixedAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        ex.Which.Message.Should().Contain("当前维度库存待核，可用量为 0");

        // 纯锁消耗出库 4（R=0）：保持既有行为不拦截
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "fl6-out-4",
            SourcePage = "pur_return",
            SourceId = 863,
            Action = "execute",
            Commands = [PostingCommand.Out(key, 4m, InventoryChangeTypes.PurchaseReturnOutbound, fromLockReasons: [InventoryLockReasons.QcUnqualified])]
        });

        var bal = await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync();
        bal!.OnHand.Should().Be(6m);
        bal.Locked.Should().Be(0m);
    }

    [Fact]
    public async Task Move_TransitOut_TransitIn_Idempotency_And_Reversal_ShouldWorkEndToEnd()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key1 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-M-01");
        var key2 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc2.Id, "LOT-M-01");
        var keyWh2 = new InventoryDimensionKey(md.Material.Id, md.Wh2.Id, md.Wh2Loc1.Id, "LOT-M-01");

        // 1. 入库 60 + 幂等重放
        var inReq = new PostingBatchRequest
        {
            IdempotencyKey = "idem-in-60",
            SourcePage = "purchase_inbound",
            SourceId = 401,
            SourceNo = "PI-401",
            Action = "execute",
            Commands = [PostingCommand.In(key1, 60m, InventoryChangeTypes.PurchaseInbound)]
        };
        var first = await scope.Kernel.PostAsync(inReq);
        var replay = await scope.Kernel.PostAsync(inReq);
        first.Duplicated.Should().BeFalse();
        replay.Duplicated.Should().BeTrue();
        replay.PostingId.Should().Be(first.PostingId);
        (await db.Queryable<InvBalance>().Where(b => b.MaterialId == md.Material.Id).FirstAsync())!.OnHand.Should().Be(60m);

        // 2. 同仓移库 20：Loc1 -> Loc2（成对产生 move_out / move_in）
        var moveRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-move-20",
            SourcePage = "stock_move",
            SourceId = 402,
            SourceNo = "MV-402",
            Action = "execute",
            Commands = [PostingCommand.Move(key1, key2, 20m)]
        });
        moveRes.CommandResults[0].LedgerIds.Should().HaveCount(2);
        var bal1 = await db.Queryable<InvBalance>().Where(b => b.LocationId == md.Loc1.Id).FirstAsync();
        var bal2 = await db.Queryable<InvBalance>().Where(b => b.LocationId == md.Loc2.Id).FirstAsync();
        bal1!.OnHand.Should().Be(40m);
        bal2!.OnHand.Should().Be(20m);

        // 3. 仓间调出 30（Wh1/Loc1 -> Wh2）
        var toutRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-tout-30",
            SourcePage = "transfer_out",
            SourceId = 403,
            SourceNo = "TO-403",
            Action = "execute",
            Commands = [PostingCommand.TransitOut(key1, md.Wh2.Id, 30m)]
        });
        var transitId = toutRes.CommandResults[0].InTransitId!.Value;
        (await db.Queryable<InvBalance>().Where(b => b.Id == bal1.Id).FirstAsync())!.OnHand.Should().Be(10m);

        var transit = await db.Queryable<InvInTransit>().Where(t => t.Id == transitId).FirstAsync();
        transit!.Status.Should().Be(InventoryInTransitStatuses.Open);
        transit.Qty.Should().Be(30m);

        // 4. 分批调入确认：先确认 12 (partial)，再尝试超额 20 被拒绝 422，最后确认 18 (closed)
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-tin-12",
            SourcePage = "transfer_in",
            SourceId = 404,
            SourceNo = "TI-404",
            Action = "execute",
            Commands = [PostingCommand.TransitIn(keyWh2, 12m, inTransitId: transitId)]
        });
        (await db.Queryable<InvInTransit>().Where(t => t.Id == transitId).FirstAsync())!.Status.Should().Be(InventoryInTransitStatuses.Partial);

        var overTinAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-tin-over",
            SourcePage = "transfer_in",
            SourceId = 405,
            Action = "execute",
            Commands = [PostingCommand.TransitIn(keyWh2, 20m, inTransitId: transitId)]
        });
        (await overTinAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-tin-18",
            SourcePage = "transfer_in",
            SourceId = 406,
            SourceNo = "TI-406",
            Action = "execute",
            Commands = [PostingCommand.TransitIn(keyWh2, 18m, inTransitId: transitId)]
        });
        transit = await db.Queryable<InvInTransit>().Where(t => t.Id == transitId).FirstAsync();
        transit!.Status.Should().Be(InventoryInTransitStatuses.Closed);
        transit.ConfirmedQty.Should().Be(30m);
        (await db.Queryable<InvBalance>().Where(b => b.LocationId == md.Wh2Loc1.Id).FirstAsync())!.OnHand.Should().Be(30m);

        // 5. 冲销校验：
        // 5a. 原入库 60 在 Loc1 只剩 10，欲撤回原入库 60 必须拒绝 422 "库存不足，无法撤销：当前可用 10"
        var revFailAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-rev-in-fail",
            SourcePage = "purchase_inbound",
            SourceId = 401,
            Action = "reverse",
            Commands = [PostingCommand.Reverse(first.PostingId, "尝试撤回已消耗入库")]
        });
        var revEx = await revFailAct.Should().ThrowAsync<BizException>();
        revEx.Which.HttpStatusCode.Should().Be(422);
        revEx.Which.Message.Should().Contain("库存不足，无法撤销：当前可用 10");

        // 5b. 冲销同仓移库 20：Loc2 减 20 回到 0，Loc1 加 20 回到 30；只追加流水不删改原流水
        var ledgerCountBeforeRev = await db.Queryable<InvLedger>().CountAsync();
        var revMoveRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-rev-move",
            SourcePage = "stock_move",
            SourceId = 402,
            Action = "reverse",
            Commands = [PostingCommand.Reverse(moveRes.PostingId, "撤销移库")]
        });

        (await db.Queryable<InvBalance>().Where(b => b.Id == bal1.Id).FirstAsync())!.OnHand.Should().Be(30m);
        (await db.Queryable<InvBalance>().Where(b => b.Id == bal2.Id).FirstAsync())!.OnHand.Should().Be(0m);
        (await db.Queryable<InvLedger>().CountAsync()).Should().Be(ledgerCountBeforeRev + 2);
        var revLedgers = await db.Queryable<InvLedger>().Where(l => l.PostingId == revMoveRes.PostingId).ToListAsync();
        revLedgers.Should().OnlyContain(l => l.ReversalOfId.HasValue);

        // 重复冲销（换新幂等键）返回 422；同幂等键返回 Duplicated
        var dupRev = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-rev-move",
            SourcePage = "stock_move",
            SourceId = 402,
            Action = "reverse",
            Commands = [PostingCommand.Reverse(moveRes.PostingId)]
        });
        dupRev.Duplicated.Should().BeTrue();

        var secondRevAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "idem-rev-move-2",
            SourcePage = "stock_move",
            SourceId = 402,
            Action = "reverse",
            Commands = [PostingCommand.Reverse(moveRes.PostingId)]
        });
        (await secondRevAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);
    }

    [Fact]
    public async Task FreezeService_ShouldBlockNormalPosting_AllowMatchingStocktake_AndSyncWithMasterDataChecker()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key1 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-F1");
        var key2 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc2.Id, "LOT-F1");

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-init",
            SourcePage = "other_inbound",
            SourceId = 500,
            Action = "execute",
            Commands = [PostingCommand.In(key1, 20m, InventoryChangeTypes.OtherInbound)]
        });

        // 抽盘冻结 Loc1（不影响 Loc2）
        const long stocktakeId = 9001L;
        await scope.FreezeService.FreezeLocationsAsync(stocktakeId, "ST-9001", md.Wh1.Id, [md.Loc1.Id], "月度抽盘");

        // 与 MasterData DefaultLocationFreezeChecker 互操作验证
        var locFreezeChecker = new DefaultLocationFreezeChecker(db);
        (await locFreezeChecker.CheckLocationAsync(md.Loc1.Id)).IsFrozen.Should().BeTrue();
        (await locFreezeChecker.CheckLocationAsync(md.Loc2.Id)).IsAvailable.Should().BeTrue();

        // 普通出库被拒绝 422 "库位盘点中"
        var normalOutAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-blocked-out",
            SourcePage = "sales_outbound",
            SourceId = 501,
            Action = "execute",
            Commands = [PostingCommand.Out(key1, 5m, InventoryChangeTypes.SalesOutbound)]
        });
        var ex = await normalOutAct.Should().ThrowAsync<BizException>();
        ex.Which.HttpStatusCode.Should().Be(422);
        ex.Which.Message.Should().Contain("库位盘点中");

        // 其他盘点单号也不豁免
        var otherStAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-wrong-st",
            SourcePage = "stocktake_adjust",
            SourceId = 502,
            Action = "execute",
            AllowedStocktakeId = 9999L,
            Commands = [PostingCommand.Out(key1, 2m, InventoryChangeTypes.StocktakeLoss)]
        });
        (await otherStAct.Should().ThrowAsync<BizException>()).Which.Message.Should().Contain("库位盘点中");

        // Loc2 未冻结可正常入库
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-loc2-ok",
            SourcePage = "other_inbound",
            SourceId = 503,
            Action = "execute",
            Commands = [PostingCommand.In(key2, 10m, InventoryChangeTypes.OtherInbound)]
        });

        // 带本盘点单 AllowedStocktakeId 的盘亏调整单允许在冻结范围执行
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-st-adjust-ok",
            SourcePage = "stocktake_adjust",
            SourceId = 504,
            SourceNo = "SA-9001",
            Action = "execute",
            AllowedStocktakeId = stocktakeId,
            Commands = [PostingCommand.Out(key1, 3m, InventoryChangeTypes.StocktakeLoss)]
        });
        (await db.Queryable<InvBalance>().Where(b => b.LocationId == md.Loc1.Id).FirstAsync())!.OnHand.Should().Be(17m);

        // 解冻后普通过账恢复
        var unfrozenCount = await scope.FreezeService.UnfreezeByStocktakeAsync(stocktakeId, "盘点关闭解冻");
        unfrozenCount.Should().Be(1);
        (await locFreezeChecker.CheckLocationAsync(md.Loc1.Id)).IsAvailable.Should().BeTrue();

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "f-after-unfreeze",
            SourcePage = "sales_outbound",
            SourceId = 505,
            Action = "execute",
            Commands = [PostingCommand.Out(key1, 7m, InventoryChangeTypes.SalesOutbound)]
        });
        (await db.Queryable<InvBalance>().Where(b => b.LocationId == md.Loc1.Id).FirstAsync())!.OnHand.Should().Be(10m);
    }

    [Fact]
    public async Task Barcode_Container_SplitIssue_Reverse_And_ReplaceHook_ShouldMaintainConsistency()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key1 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-BC-01");
        var key2 = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc2.Id, "LOT-BC-01");
        var keyWh2 = new InventoryDimensionKey(md.Material.Id, md.Wh2.Id, md.Wh2Loc1.Id, "LOT-BC-01");

        var ctType = new MdContainerType { Code = "CT-TOTE", Name = "周转箱", Kind = ContainerKinds.Tote, Capacity = 10m, Status = MasterDataStatus.Enabled };
        await db.Insertable(ctType).ExecuteCommandAsync();

        var genBc = scope.CreateBarcodeGenerationService();
        var gen = await genBc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = md.Material.Id,
            LotNo = "LOT-BC-01",
            TotalQty = 30m,
            PerPackQty = 20m // 生成 20 和 10 两张批号码
        });
        var bc20 = gen.Barcodes[0];
        var bc10 = gen.Barcodes[1];

        // 1. 条码总数量与行数量不匹配 -> 422 拦截
        var qtyMismatchAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-bad-qty",
            SourcePage = "purchase_inbound",
            SourceId = 601,
            Action = "execute",
            Commands =
            [
                PostingCommand.In(key1, 25m, InventoryChangeTypes.PurchaseInbound,
                    barcodes: [new BarcodePostingSpec(bc20.Id)])
            ]
        });
        (await qtyMismatchAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        // 2. 入库两张条码合计 30
        var inRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-in-30",
            SourcePage = "purchase_inbound",
            SourceId = 602,
            SourceNo = "PI-602",
            Action = "execute",
            Commands =
            [
                PostingCommand.In(key1, 30m, InventoryChangeTypes.PurchaseInbound,
                    barcodes: [new BarcodePostingSpec(bc20.Id), new BarcodePostingSpec(bc10.Id)])
            ]
        });
        inRes.CommandResults[0].BarcodeResults.Should().HaveCount(2);
        (await db.Queryable<InvLedgerBarcode>().CountAsync()).Should().Be(2);

        // 装箱到容器并执行全移：容器跟随到 Loc2；纯容器操作不得产生库存流水
        var containers = await scope.ContainerService.GenerateAsync(new ContainerGenerateRequest { ContainerTypeId = ctType.Id, Count = 2 });
        var container = containers[0];
        var transferTargetContainer = containers[1];
        var ledgerCountBeforePack = await db.Queryable<InvLedger>().CountAsync();
        await scope.ContainerService.PackAsync(container.Code, new ContainerPackRequest { TargetCodes = [bc20.Code, bc10.Code] });
        (await db.Queryable<InvLedger>().CountAsync()).Should().Be(ledgerCountBeforePack);

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-move-full",
            SourcePage = "stock_move",
            SourceId = 603,
            SourceNo = "MV-603",
            Action = "execute",
            Commands =
            [
                PostingCommand.Move(key1, key2, 30m,
                    barcodes: [new BarcodePostingSpec(bc20.Id), new BarcodePostingSpec(bc10.Id)])
            ]
        });
        var containerAfterMove = await scope.ContainerService.GetDetailAsync(container.Code);
        containerAfterMove.Container.LocationId.Should().Be(md.Loc2.Id);
        containerAfterMove.Container.Status.Should().Be(ContainerStatuses.InUse);

        // 转箱与拆箱只改变容器归属/状态，不写 inv_ledger
        var ledgerCountAfterMove = await db.Queryable<InvLedger>().CountAsync();
        await scope.ContainerService.TransferAsync(container.Code, new ContainerTransferRequest
        {
            ToContainerCode = transferTargetContainer.Code,
            TransferAll = true,
            IdempotencyKey = "container-transfer-no-ledger"
        });
        await scope.ContainerService.UnpackAsync(transferTargetContainer.Code, new ContainerUnpackRequest
        {
            UnpackAll = true,
            IdempotencyKey = "container-unpack-no-ledger"
        });
        (await db.Queryable<InvLedger>().CountAsync()).Should().Be(ledgerCountAfterMove);

        // 3. 对 bc20 部分出库 6（自动拆出新码 6 已出库，bc20 保留 14 在库）
        var splitOutRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-out-split-6",
            SourcePage = "sales_outbound",
            SourceId = 604,
            SourceNo = "SO-604",
            Action = "execute",
            Commands =
            [
                PostingCommand.Out(key2, 6m, InventoryChangeTypes.SalesOutbound,
                    barcodes: [new BarcodePostingSpec(bc20.Id, 6m)])
            ]
        });
        var childId = splitOutRes.CommandResults[0].BarcodeResults[0].SplitChildBarcodeId!.Value;
        (await db.Queryable<BcBarcode>().Where(b => b.Id == bc20.Id).FirstAsync())!.Qty.Should().Be(14m);
        (await db.Queryable<BcBarcode>().Where(b => b.Id == childId).FirstAsync())!.FlowStatus.Should().Be(BarcodeFlowStatuses.Issued);

        // 4. 冲销部分出库 6 -> 拆出的子码恢复 InStock，在库条码合计回到 30 == OnHand
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-rev-split-6",
            SourcePage = "sales_outbound",
            SourceId = 604,
            Action = "reverse",
            Commands = [PostingCommand.Reverse(splitOutRes.PostingId)]
        });
        var inStockQtySum = (await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == md.Material.Id
                         && b.WarehouseId == md.Wh1.Id
                         && b.LocationId == md.Loc2.Id
                         && b.FlowStatus == BarcodeFlowStatuses.InStock
                         && b.ValidStatus == BarcodeValidStatuses.Normal)
                .ToListAsync())
            .Sum(b => b.Qty);
        inStockQtySum.Should().Be(30m);

        // 5. 调出 bc10（10 个，离开容器自动拆箱），在途期间换码触发 InventoryBarcodeReplaceStockHook，再用新码调入 Wh2
        var toutRes = await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-tout-10",
            SourcePage = "transfer_out",
            SourceId = 605,
            SourceNo = "TO-605",
            Action = "execute",
            Commands =
            [
                PostingCommand.TransitOut(key2, md.Wh2.Id, 10m, barcodes: [new BarcodePostingSpec(bc10.Id)])
            ]
        });
        var transitId = toutRes.CommandResults[0].InTransitId!.Value;
        (await db.Queryable<BcBarcode>().Where(b => b.Id == bc10.Id).FirstAsync())!.ContainerId.Should().BeNull();

        var opSvc = scope.CreateBarcodeOperationService([new InventoryBarcodeReplaceStockHook(db)]);
        var replaceRes = await opSvc.ReplaceAsync(bc10.Code, new BarcodeReplaceRequest { Reason = "运输途中标签破损" });
        var replacedId = replaceRes.Barcode.Id;

        var transitAfterReplace = await db.Queryable<InvInTransit>().Where(t => t.Id == transitId).FirstAsync();
        var transitBcIds = JsonSerializer.Deserialize<List<long>>(transitAfterReplace!.BarcodeIdsJson!, AdminJsonOptions.Default)!;
        transitBcIds.Should().Equal(replacedId);

        // 使用旧码调入被拦截，使用新码调入成功
        var oldTinAct = () => scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-tin-old-fail",
            SourcePage = "transfer_in",
            SourceId = 606,
            Action = "execute",
            Commands = [PostingCommand.TransitIn(keyWh2, 10m, inTransitId: transitId, barcodes: [new BarcodePostingSpec(bc10.Id)])]
        });
        (await oldTinAct.Should().ThrowAsync<BizException>()).Which.HttpStatusCode.Should().Be(422);

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "bc-tin-new-ok",
            SourcePage = "transfer_in",
            SourceId = 606,
            Action = "execute",
            Commands = [PostingCommand.TransitIn(keyWh2, 10m, inTransitId: transitId, barcodes: [new BarcodePostingSpec(replacedId)])]
        });

        var replacedAfterIn = await db.Queryable<BcBarcode>().Where(b => b.Id == replacedId).FirstAsync();
        replacedAfterIn!.FlowStatus.Should().Be(BarcodeFlowStatuses.InStock);
        replacedAfterIn.WarehouseId.Should().Be(md.Wh2.Id);
        replacedAfterIn.LocationId.Should().Be(md.Wh2Loc1.Id);
    }

    [Fact]
    public async Task ConcurrentOutbound_OnSqliteFileDb_ShouldSerializeViaBeginImmediate_AndPreventNegativeStock()
    {
        using var scope = new InventoryTestScope(useFileDb: true);
        var md = await SeedMasterDataAsync(scope.Db, MaterialControlTypes.Item);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, null);

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "conc-init-10",
            SourcePage = "purchase_inbound",
            SourceId = 700,
            Action = "execute",
            Commands = [PostingCommand.In(key, 10m, InventoryChangeTypes.PurchaseInbound)]
        });

        using var sp1 = scope.BuildIndependentServiceProvider();
        using var sp2 = scope.BuildIndependentServiceProvider();

        using var barrier = new Barrier(2);
        var results = new List<(bool Success, int? StatusCode, string? Message)>(2);
        var sync = new object();

        async Task RunOutboundAsync(ServiceProvider sp, string idemKey, long sourceId)
        {
            using var s = sp.CreateScope();
            var tenant = s.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using var _ = tenant.Change(1L);
            var kernel = s.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();

            barrier.SignalAndWait();
            try
            {
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = idemKey,
                    SourcePage = "sales_outbound",
                    SourceId = sourceId,
                    Action = "execute",
                    Commands = [PostingCommand.Out(key, 8m, InventoryChangeTypes.SalesOutbound)]
                });
                lock (sync) results.Add((true, 200, null));
            }
            catch (BizException ex)
            {
                lock (sync) results.Add((false, ex.HttpStatusCode, ex.Message));
            }
        }

        await Task.WhenAll(
            Task.Run(() => RunOutboundAsync(sp1, "conc-out-a", 701)),
            Task.Run(() => RunOutboundAsync(sp2, "conc-out-b", 702)));

        results.Should().HaveCount(2);
        results.Count(r => r.Success).Should().Be(1);
        results.Count(r => !r.Success && r.StatusCode == 422 && r.Message!.Contains("可用不足")).Should().Be(1);

        var finalBalance = await scope.Db.Queryable<InvBalance>()
            .Where(b => b.MaterialId == md.Material.Id)
            .FirstAsync();
        finalBalance!.OnHand.Should().Be(2m);
        finalBalance.Available.Should().Be(2m);

        var ledgers = await scope.Db.Queryable<InvLedger>()
            .Where(l => l.MaterialId == md.Material.Id)
            .ToListAsync();
        ledgers.Should().HaveCount(2);
    }

    [Fact]
    public async Task Barcode_PureSplitMergeReplace_InStock_ShouldKeepInventoryFourDimensionsAndLedgerUnchanged()
    {
        using var scope = new InventoryTestScope();
        var db = scope.Db;
        var md = await SeedMasterDataAsync(db);
        var key = new InventoryDimensionKey(md.Material.Id, md.Wh1.Id, md.Loc1.Id, "LOT-PURE-01");

        var genBc = scope.CreateBarcodeGenerationService();
        var gen = await genBc.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            Kind = BarcodeKinds.Lot,
            MaterialId = md.Material.Id,
            LotNo = "LOT-PURE-01",
            TotalQty = 50m,
            PerPackQty = 30m // 生成 30 和 20 两张在库条码
        });
        var bc30 = gen.Barcodes[0];
        var bc20 = gen.Barcodes[1];

        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "pure-in-50",
            SourcePage = "purchase_inbound",
            SourceId = 801,
            SourceNo = "PI-801",
            Action = "execute",
            Commands =
            [
                PostingCommand.In(key, 50m, InventoryChangeTypes.PurchaseInbound,
                    barcodes: [new BarcodePostingSpec(bc30.Id), new BarcodePostingSpec(bc20.Id)])
            ]
        });
        await scope.Kernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = "pure-lock-10",
            SourcePage = "inv_lock",
            SourceId = 802,
            Action = "execute",
            Commands = [PostingCommand.Lock(key, 10m, InventoryLockReasons.AdminFreeze)]
        });

        var ledgerCountBefore = await db.Queryable<InvLedger>().CountAsync();
        var opSvc = scope.CreateBarcodeOperationService([new InventoryBarcodeReplaceStockHook(db)]);

        async Task AssertFourDimensionsAndBarcodesAsync()
        {
            var bal = await db.Queryable<InvBalance>()
                .Where(b => b.MaterialId == md.Material.Id && b.WarehouseId == md.Wh1.Id && b.LocationId == md.Loc1.Id && b.LotNo == "LOT-PURE-01")
                .FirstAsync();
            bal.Should().NotBeNull();
            bal!.OnHand.Should().Be(50m);
            bal.Locked.Should().Be(10m);
            bal.Available.Should().Be(40m);

            var activeTransit = (await db.Queryable<InvInTransit>()
                .Where(t => t.MaterialId == md.Material.Id
                         && !t.IsDeleted
                         && (t.Status == InventoryInTransitStatuses.Open || t.Status == InventoryInTransitStatuses.Partial))
                .ToListAsync()).Sum(t => t.Qty - t.ConfirmedQty);
            activeTransit.Should().Be(0m);

            (await db.Queryable<InvLedger>().CountAsync()).Should().Be(ledgerCountBefore);

            var inStockBarcodeSum = (await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == md.Material.Id
                         && b.WarehouseId == md.Wh1.Id
                         && b.LocationId == md.Loc1.Id
                         && b.LotNo == "LOT-PURE-01"
                         && b.FlowStatus == BarcodeFlowStatuses.InStock
                         && b.ValidStatus == BarcodeValidStatuses.Normal)
                .ToListAsync()).Sum(b => b.Qty);
            inStockBarcodeSum.Should().Be(50m);
        }

        await AssertFourDimensionsAndBarcodesAsync();

        // 1. 纯拆分：30 -> 18 + 12
        var splitRes = await opSvc.SplitAsync(bc30.Code, new BarcodeSplitRequest
        {
            SplitQty = 12m,
            Remark = "纯拆分验证四维不变",
            IdempotencyKey = "pure-split-1"
        });
        splitRes.Barcode.Qty.Should().Be(12m);
        await AssertFourDimensionsAndBarcodesAsync();

        // 2. 纯合并：18（原 bc30 剩余）+ 20（bc20）-> 38
        var mergeRes = await opSvc.MergeAsync(bc30.Code, new BarcodeMergeRequest
        {
            Codes = [bc30.Code, bc20.Code],
            Remark = "纯合并验证四维不变",
            IdempotencyKey = "pure-merge-1"
        });
        mergeRes.Barcode.Qty.Should().Be(38m);
        await AssertFourDimensionsAndBarcodesAsync();

        // 3. 纯换码：38 -> 新码
        var replaceRes = await opSvc.ReplaceAsync(mergeRes.Barcode.Code, new BarcodeReplaceRequest
        {
            Reason = "标签破损换码验证四维不变",
            IdempotencyKey = "pure-replace-1"
        });
        replaceRes.Barcode.Qty.Should().Be(38m);
        await AssertFourDimensionsAndBarcodesAsync();

        // 4. 一致性核对 0 差异
        var consistency = new InventoryConsistencyService(db, scope.LockManager, scope.User, scope.Tenant, scope.TimeProvider);
        var summary = await consistency.RunCheckAsync();
        summary.MismatchCount.Should().Be(0);
    }
}
