using System.Collections.Concurrent;
using System.Diagnostics;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Completion.Services;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Picking.Services;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;
using Xunit.Abstractions;

namespace Admin.Tests.Integration;

/// <summary>
/// S10 B10-02 压测与高频复合索引加固集成测试：
/// 1. 验证 <see cref="PerformanceIndexMigrator"/> 19 组高频复合索引全部就位、部分表场景幂等、且 <c>EXPLAIN QUERY PLAN</c> 命中索引而非全表扫描；
/// 2. 热点 1：库存过账与预留 20 路并发压测（无死锁、无负库存/超预留、一致性核对 0 异常、SLA &lt; 15s）；
/// 3. 热点 2：500+ 条 3 级嵌套 <c>mes_genealogy</c> 谱系正/反向追溯与召回报告响应（SLA &lt; 2000ms）；
/// 4. 热点 3：30 张已审核销售订单 / 90 条明细行按路线自动成波与释放拣货单压测（按库位升序排序、数量守恒、SLA &lt; 10s）。
/// </summary>
public sealed class Stage10PerformanceBenchmarkTests(ITestOutputHelper output)
{
    private sealed class BenchmarkAppFactory : IAsyncLifetime, IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public WebApplicationFactory<Program> Factory { get; }

        public BenchmarkAppFactory()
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

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private sealed record BaseMasterFixture(
        long TenantId,
        long OrgId,
        long AdminUserId,
        long UomId,
        long WarehouseId,
        long LocAId,
        long LocBId,
        long LocCId,
        long CustomerId,
        long SupplierId);

    private static async Task<BaseMasterFixture> SeedBaseMasterAsync(
        BenchmarkAppFactory app,
        bool enableMes = false)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == "default" && !t.IsDeleted)
                .FirstAsync();

            if (enableMes && !tenant.EnableMes)
            {
                await db.Updateable<SysTenant>()
                    .SetColumns(t => t.EnableMes == true)
                    .Where(t => t.Id == tenant.Id)
                    .ExecuteCommandAsync();
            }

            var admin = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == "admin" && !u.IsDeleted)
                .FirstAsync();

            var uom = new MdUom
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"PCS-{Guid.NewGuid():N}"[..12],
                Name = "件",
                Precision = 4,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(uom).ExecuteCommandAsync();

            var wh = new MdWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"WH-BM-{Guid.NewGuid():N}"[..12],
                Name = "压测主仓",
                Type = WarehouseTypes.Normal,
                LocationRequired = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(wh).ExecuteCommandAsync();

            // 刻意乱序插入库位，验证拣货单按 LocationCode 升序排列
            var locC = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                WarehouseId = wh.Id,
                Code = "C-03-01",
                Name = "C区03位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locA = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                WarehouseId = wh.Id,
                Code = "A-01-01",
                Name = "A区01位",
                IsDefault = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var locB = new MdLocation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                WarehouseId = wh.Id,
                Code = "B-02-01",
                Name = "B区02位",
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdLocation> { locC, locA, locB }).ExecuteCommandAsync();

            var customer = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"CUS-{Guid.NewGuid():N}"[..12],
                Name = "压测客户",
                IsCustomer = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            var supplier = new MdPartner
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenant.Id,
                OrgId = admin.OrgId,
                Code = $"SUP-{Guid.NewGuid():N}"[..12],
                Name = "压测供应商",
                IsSupplier = true,
                Status = MasterDataStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(new List<MdPartner> { customer, supplier }).ExecuteCommandAsync();

            return new BaseMasterFixture(
                tenant.Id,
                admin.OrgId,
                admin.Id,
                uom.Id,
                wh.Id,
                locA.Id,
                locB.Id,
                locC.Id,
                customer.Id,
                supplier.Id);
        }
    }

    private static MdMaterial CreateMaterial(
        BaseMasterFixture fx,
        string prefix,
        string name,
        string controlType = MaterialControlTypes.Item)
        => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = fx.TenantId,
            OrgId = fx.OrgId,
            Code = $"{prefix}-{Guid.NewGuid():N}"[..14],
            Name = name,
            Source = MaterialSources.SelfMade,
            ControlType = controlType,
            StockUomId = fx.UomId,
            PurchaseUomId = fx.UomId,
            DefaultWarehouseId = fx.WarehouseId,
            DefaultLocationId = fx.LocAId,
            InspectMode = MaterialInspectModes.Exempt,
            Status = MasterDataStatus.Enabled,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

    private static async Task<List<string>> ExplainQueryPlanDetailsAsync(ISqlSugarClient db, string sql)
    {
        var details = new List<string>();
        using var reader = await db.Ado.GetDataReaderAsync($"EXPLAIN QUERY PLAN {sql}");
        while (reader.Read())
        {
            var detail = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
            details.Add(detail);
        }
        return details;
    }

    [Fact]
    public async Task EnsurePerformanceIndexes_ShouldCreateAllHotIndexesIdempotently_AndHitExplainQueryPlan()
    {
        // 1. 部分初始化库上调用 EnsureIndexes：不破坏、不报错、仅创建已存在表的索引
        var partialCs = $"Data Source=partial-perf-idx-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using (var keepAlive = new SqliteConnection(partialCs))
        {
            keepAlive.Open();
            using var partialDb = new SqlSugarClient(new ConnectionConfig
            {
                DbType = DbType.Sqlite,
                ConnectionString = partialCs,
                IsAutoCloseConnection = true
            });
            partialDb.CodeFirst.InitTables(typeof(InvReservation));
            PerformanceIndexMigrator.EnsureIndexes(partialDb);
            PerformanceIndexMigrator.EnsureIndexes(partialDb);

            var partialIndexes = new List<string>();
            using (var r = await partialDb.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
            {
                while (r.Read()) partialIndexes.Add(r.GetString(0));
            }
            partialIndexes.Should().Contain("ix_perf_inv_reservation_status_wh_mat_loc");
            partialIndexes.Should().Contain("ix_perf_inv_reservation_source");
            partialIndexes.Should().NotContain("ix_perf_wms_pick_list_wh_status_wave");
        }

        // 2. 完整数据库初始化后验证全部 19 个高频复合索引均在 sqlite_master 就位
        using var app = new BenchmarkAppFactory();
        await app.InitializeAsync();

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        // 再次调用验证 100% 幂等
        PerformanceIndexMigrator.EnsureIndexes(db);

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync("SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    indexNames.Add(reader.GetString(0));
                }
            }
        }

        PerformanceIndexMigrator.AllIndexes.Should().HaveCount(19);
        foreach (var spec in PerformanceIndexMigrator.AllIndexes)
        {
            indexNames.Should().Contain(spec.IndexName, $"热点索引 {spec.IndexName} ({spec.TableName}) 应已创建");
        }

        // 3. 验证核心热点 SQL 执行计划命中索引而非全表扫描
        var queries = new (string Label, string Sql)[]
        {
            ("inv_reservation by status+dim",
                "SELECT id FROM inv_reservation WHERE tenant_id = 1 AND status = 'active' AND warehouse_id = 10 AND material_id = 20 AND location_id = 30 AND is_deleted = 0"),
            ("inv_reservation by source",
                "SELECT id FROM inv_reservation WHERE tenant_id = 1 AND source_page = 'sal_order' AND source_id = 100 AND is_deleted = 0"),
            ("mes_genealogy forward child_lot",
                "SELECT id FROM mes_genealogy WHERE tenant_id = 1 AND is_reversed = 0 AND child_lot_no = 'LOT-1' AND is_deleted = 0"),
            ("mes_genealogy forward child_barcode",
                "SELECT id FROM mes_genealogy WHERE tenant_id = 1 AND is_reversed = 0 AND child_barcode_code = 'BC-1' AND is_deleted = 0"),
            ("mes_genealogy backward parent_lot",
                "SELECT id FROM mes_genealogy WHERE tenant_id = 1 AND is_reversed = 0 AND parent_lot_no = 'LOT-2' AND is_deleted = 0"),
            ("mes_genealogy backward parent_barcode",
                "SELECT id FROM mes_genealogy WHERE tenant_id = 1 AND is_reversed = 0 AND parent_barcode_code = 'BC-2' AND is_deleted = 0"),
            ("wms_pick_list by wh+status+wave",
                "SELECT id FROM wms_pick_list WHERE tenant_id = 1 AND warehouse_id = 10 AND status = 'Released' AND wave_id = 50 AND is_deleted = 0")
        };

        foreach (var (label, sql) in queries)
        {
            var planDetails = await ExplainQueryPlanDetailsAsync(db, sql);
            var combined = string.Join(" | ", planDetails);
            output.WriteLine($"EXPLAIN [{label}]: {combined}");

            planDetails.Should().NotBeEmpty();
            planDetails.Should().Contain(
                d => d.Contains("USING INDEX", StringComparison.OrdinalIgnoreCase)
                     || d.Contains("SEARCH ", StringComparison.OrdinalIgnoreCase) && d.Contains("USING", StringComparison.OrdinalIgnoreCase),
                $"[{label}] 执行计划应命中索引，实际为: {combined}");
            planDetails.Should().NotContain(
                d => d.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase),
                $"[{label}] 不应退化为全表扫描，实际为: {combined}");
        }
    }

    [Fact]
    public async Task Hotspot1_ConcurrentReserveAndOutbound_20Tasks_ShouldHaveNoDeadlockNoOverReserveAndPassConsistency()
    {
        using var app = new BenchmarkAppFactory();
        await app.InitializeAsync();
        var fx = await SeedBaseMasterAsync(app);

        MdMaterial mat;
        await using (var setupScope = app.Factory.Services.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            mat = CreateMaterial(fx, "MAT-CONC", "并发压测物料", MaterialControlTypes.Item);
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(mat).ExecuteCommandAsync();
            }

            var tenantCtx = setupScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(fx.TenantId))
            {
                var kernel = setupScope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"bench-in-{Guid.NewGuid():N}",
                    SourcePage = "bench_seed",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "BENCH-IN-100",
                    Action = "inbound",
                    Commands =
                    [
                        PostingCommand.In(
                            new InventoryDimensionKey(mat.Id, fx.WarehouseId, fx.LocAId, string.Empty),
                            100m,
                            InventoryChangeTypes.OtherInbound)
                    ]
                });
            }
        }

        const int totalTasks = 20;
        const decimal unitQty = 8m;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reserveSuccessCount = 0;
        var outboundSuccessCount = 0;
        var rejectedCount = 0;
        var unexpectedErrors = new ConcurrentBag<Exception>();

        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, totalTasks).Select(async idx =>
        {
            await startGate.Task;
            try
            {
                await using var taskScope = app.Factory.Services.CreateAsyncScope();
                var tenantCtx = taskScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using (tenantCtx.Change(fx.TenantId))
                {
                    if (idx % 2 == 0)
                    {
                        var resSvc = taskScope.ServiceProvider.GetRequiredService<IInventoryReservationService>();
                        await resSvc.ReserveAsync(new ReserveStockRequest
                        {
                            WarehouseId = fx.WarehouseId,
                            LocationId = fx.LocAId,
                            MaterialId = mat.Id,
                            LotNo = string.Empty,
                            Qty = unitQty,
                            SourcePage = "bench_order",
                            SourceId = SnowFlakeSingle.Instance.NextId(),
                            SourceNo = $"BM-RES-{idx:00}"
                        });
                        Interlocked.Increment(ref reserveSuccessCount);
                    }
                    else
                    {
                        var kernel = taskScope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                        await kernel.PostAsync(new PostingBatchRequest
                        {
                            IdempotencyKey = $"bench-out-{idx}-{Guid.NewGuid():N}",
                            SourcePage = "bench_out",
                            SourceId = SnowFlakeSingle.Instance.NextId(),
                            SourceNo = $"BM-OUT-{idx:00}",
                            Action = "outbound",
                            Commands =
                            [
                                PostingCommand.Out(
                                    new InventoryDimensionKey(mat.Id, fx.WarehouseId, fx.LocAId, string.Empty),
                                    unitQty,
                                    InventoryChangeTypes.SalesOutbound)
                            ]
                        });
                        Interlocked.Increment(ref outboundSuccessCount);
                    }
                }
            }
            catch (BizException ex) when (ex.Code == 422)
            {
                Interlocked.Increment(ref rejectedCount);
            }
            catch (Exception ex)
            {
                unexpectedErrors.Add(ex);
            }
        }).ToArray();

        startGate.SetResult();
        await Task.WhenAll(tasks);
        sw.Stop();

        var totalSuccess = reserveSuccessCount + outboundSuccessCount;
        output.WriteLine(
            $"Hotspot1 并发压测完成: elapsed={sw.ElapsedMilliseconds}ms, totalSuccess={totalSuccess} (reserve={reserveSuccessCount}, out={outboundSuccessCount}), rejected={rejectedCount}, errors={unexpectedErrors.Count}");

        unexpectedErrors.Should().BeEmpty("并发预留/出库下绝不能出现死锁或未预期异常");
        totalSuccess.Should().Be(12, "初始在库 100 每次申请 8，应恰好成功 12 次 (96 <= 100)");
        rejectedCount.Should().Be(totalTasks - totalSuccess);
        (totalSuccess * unitQty).Should().BeLessThanOrEqualTo(100m);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));

        await using var verifyScope = app.Factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var verifyTenant = verifyScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (verifyTenant.Change(fx.TenantId))
        {
            var bal = await verifyDb.Queryable<InvBalance>()
                .Where(b => b.MaterialId == mat.Id && b.WarehouseId == fx.WarehouseId && b.LocationId == fx.LocAId)
                .FirstAsync();

            bal.Should().NotBeNull();
            bal!.OnHand.Should().Be(100m - outboundSuccessCount * unitQty);
            bal.Reserved.Should().Be(reserveSuccessCount * unitQty);
            bal.Locked.Should().Be(0m);
            bal.OnHand.Should().BeGreaterThanOrEqualTo(0m);
            bal.Reserved.Should().BeGreaterThanOrEqualTo(0m);
            bal.OnHand.Should().BeGreaterThanOrEqualTo(bal.Locked + bal.Reserved);
            bal.Available.Should().Be(4m);

            var consistencySvc = verifyScope.ServiceProvider.GetRequiredService<IInventoryConsistencyService>();
            var checkSummary = await consistencySvc.RunCheckAsync();
            checkSummary.MismatchCount.Should().Be(0);
            checkSummary.NeedsCheckMarkedCount.Should().Be(0);
            checkSummary.Results.Should().AllSatisfy(r => r.Status.Should().Be(InventoryCheckStatuses.Pass));
        }
    }

    [Fact]
    public async Task Hotspot2_MultiLevelGenealogy500PlusRows_ForwardBackwardAndRecall_ShouldMeet2000msSla()
    {
        using var app = new BenchmarkAppFactory();
        await app.InitializeAsync();
        var fx = await SeedBaseMasterAsync(app, enableMes: true);

        var rmMat = CreateMaterial(fx, "RM-GN", "原料铜材", MaterialControlTypes.Lot);
        var s1Mat = CreateMaterial(fx, "S1-GN", "半成品一级", MaterialControlTypes.Lot);
        var s2Mat = CreateMaterial(fx, "S2-GN", "半成品二级", MaterialControlTypes.Lot);
        var fgMat = CreateMaterial(fx, "FG-GN", "成品组件", MaterialControlTypes.Unit);

        const string targetRawLot = "RAW-LOT-00";
        const string targetFgLot = "FG-LOT-00-0-0";
        const string targetFgBarcode = "FG-BC-00-0-0-0";

        await using (var seedScope = app.Factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new List<MdMaterial> { rmMat, s1Mat, s2Mat, fgMat }).ExecuteCommandAsync();

                // 构造 10 个根批次 × (3 一级 + 12 二级 + 48 三级) = 630 条 3 级嵌套谱系记录（>= 500）
                var genealogyRows = new List<MesGenealogy>(630);
                for (var i = 0; i < 10; i++)
                {
                    var rawLot = $"RAW-LOT-{i:00}";
                    for (var j = 0; j < 3; j++)
                    {
                        var s1Lot = $"S1-LOT-{i:00}-{j}";
                        genealogyRows.Add(new MesGenealogy
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = fx.TenantId,
                            CompletionReceiptId = SnowFlakeSingle.Instance.NextId(),
                            WorkOrderId = SnowFlakeSingle.Instance.NextId(),
                            WoNo = $"WO-S1-{i:00}-{j}",
                            ParentMaterialId = s1Mat.Id,
                            ParentLotNo = s1Lot,
                            ParentBarcodeCode = null,
                            ParentQty = 40m,
                            ChildMaterialId = rmMat.Id,
                            ChildLotNo = rawLot,
                            ChildBarcodeCode = null,
                            ChildQty = 40m,
                            ConsumptionType = MesGenealogyConsumptionTypes.Issue,
                            ConsumptionDocNo = $"ISS-S1-{i:00}-{j}",
                            IsReversed = false,
                            LinkedAt = now,
                            CreatedBy = fx.AdminUserId,
                            CreatedAt = now,
                            UpdatedBy = fx.AdminUserId,
                            UpdatedAt = now
                        });

                        for (var k = 0; k < 4; k++)
                        {
                            var s2Lot = $"S2-LOT-{i:00}-{j}-{k}";
                            genealogyRows.Add(new MesGenealogy
                            {
                                Id = SnowFlakeSingle.Instance.NextId(),
                                TenantId = fx.TenantId,
                                CompletionReceiptId = SnowFlakeSingle.Instance.NextId(),
                                WorkOrderId = SnowFlakeSingle.Instance.NextId(),
                                WoNo = $"WO-S2-{i:00}-{j}-{k}",
                                ParentMaterialId = s2Mat.Id,
                                ParentLotNo = s2Lot,
                                ParentBarcodeCode = null,
                                ParentQty = 10m,
                                ChildMaterialId = s1Mat.Id,
                                ChildLotNo = s1Lot,
                                ChildBarcodeCode = null,
                                ChildQty = 10m,
                                ConsumptionType = MesGenealogyConsumptionTypes.Issue,
                                ConsumptionDocNo = $"ISS-S2-{i:00}-{j}-{k}",
                                IsReversed = false,
                                LinkedAt = now,
                                CreatedBy = fx.AdminUserId,
                                CreatedAt = now,
                                UpdatedBy = fx.AdminUserId,
                                UpdatedAt = now
                            });

                            for (var m = 0; m < 4; m++)
                            {
                                var fgLot = $"FG-LOT-{i:00}-{j}-{k}";
                                var fgBc = $"FG-BC-{i:00}-{j}-{k}-{m}";
                                genealogyRows.Add(new MesGenealogy
                                {
                                    Id = SnowFlakeSingle.Instance.NextId(),
                                    TenantId = fx.TenantId,
                                    CompletionReceiptId = SnowFlakeSingle.Instance.NextId(),
                                    WorkOrderId = SnowFlakeSingle.Instance.NextId(),
                                    WoNo = $"WO-FG-{i:00}-{j}-{k}",
                                    ParentMaterialId = fgMat.Id,
                                    ParentLotNo = fgLot,
                                    ParentBarcodeCode = fgBc,
                                    ParentQty = 1m,
                                    ChildMaterialId = s2Mat.Id,
                                    ChildLotNo = s2Lot,
                                    ChildBarcodeCode = null,
                                    ChildQty = 2.5m,
                                    ConsumptionType = MesGenealogyConsumptionTypes.Backflush,
                                    ConsumptionDocNo = $"BF-FG-{i:00}-{j}-{k}",
                                    IsReversed = false,
                                    LinkedAt = now,
                                    CreatedBy = fx.AdminUserId,
                                    CreatedAt = now,
                                    UpdatedBy = fx.AdminUserId,
                                    UpdatedAt = now
                                });
                            }
                        }
                    }
                }

                genealogyRows.Count.Should().BeGreaterThanOrEqualTo(500);
                foreach (var chunk in genealogyRows.Chunk(100))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync();
                }

                // 补充采购入库源头、在库现存量与销售发货记录，确保召回影响报告返回完整链路数据
                var purId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsPurReceiptHeader
                {
                    Id = purId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = "PR-BM-001",
                    DocType = PurchaseDocTypes.Receipt,
                    DocStatus = DocStatuses.Audited,
                    PartnerId = fx.SupplierId,
                    WarehouseId = fx.WarehouseId,
                    ReceiptDate = now.Date,
                    AuditedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsPurReceiptLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = purId,
                    Sort = 10,
                    MaterialId = rmMat.Id,
                    UomId = fx.UomId,
                    Qty = 500m,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocAId,
                    LotNo = targetRawLot,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new InvBalance
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    MaterialId = fgMat.Id,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocAId,
                    LotNo = targetFgLot,
                    OnHand = 12m,
                    Locked = 0m,
                    Reserved = 0m,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                var salId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new WmsSalDeliveryHeader
                {
                    Id = salId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = "SD-BM-001",
                    DocType = SalesDocTypes.Delivery,
                    DocStatus = DocStatuses.Audited,
                    PartnerId = fx.CustomerId,
                    WarehouseId = fx.WarehouseId,
                    DeliveryDate = now.Date,
                    AuditedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new WmsSalDeliveryLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = salId,
                    Sort = 10,
                    MaterialId = fgMat.Id,
                    UomId = fx.UomId,
                    Qty = 3m,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocAId,
                    LotNo = targetFgLot,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();
            }
        }

        await using var queryScope = app.Factory.Services.CreateAsyncScope();
        var tenantCtx = queryScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (tenantCtx.Change(fx.TenantId))
        {
            var genealogySvc = queryScope.ServiceProvider.GetRequiredService<IMesGenealogyService>();

            var swForward = Stopwatch.StartNew();
            var forward = await genealogySvc.ForwardTraceAsync(new GenealogyTraceQuery
            {
                MaterialId = rmMat.Id,
                LotNo = targetRawLot
            });
            swForward.Stop();

            forward.Links.Should().HaveCount(63); // 3 + 12 + 48
            forward.Nodes.Select(n => n.LotNo).Should().Contain([targetRawLot, "S1-LOT-00-0", "S2-LOT-00-0-0", targetFgLot]);
            forward.InStockItems.Should().ContainSingle(x => x.LotNo == targetFgLot && x.OnHand == 12m);
            forward.ShippedDeliveries.Should().ContainSingle(x => x.LotNo == targetFgLot && x.Qty == 3m);
            swForward.ElapsedMilliseconds.Should().BeLessThan(2000);

            var swBackward = Stopwatch.StartNew();
            var backward = await genealogySvc.BackwardTraceAsync(new GenealogyTraceQuery
            {
                MaterialId = fgMat.Id,
                LotNo = targetFgLot,
                BarcodeCode = targetFgBarcode
            });
            swBackward.Stop();

            backward.Links.Should().HaveCount(3); // FG <- S2 <- S1 <- RAW
            backward.Links.Select(l => l.ChildLotNo).Should().Contain(["S2-LOT-00-0-0", "S1-LOT-00-0", targetRawLot]);
            backward.PurchaseSources.Should().ContainSingle(s => s.LotNo == targetRawLot && s.DocNo == "PR-BM-001");
            swBackward.ElapsedMilliseconds.Should().BeLessThan(2000);

            var swRecall = Stopwatch.StartNew();
            var recall = await genealogySvc.GetRecallReportAsync(new GenealogyTraceQuery
            {
                MaterialId = rmMat.Id,
                LotNo = targetRawLot
            });
            swRecall.Stop();

            recall.AffectedLotCount.Should().BeGreaterThanOrEqualTo(16); // 1 raw + 3 s1 + 12 s2 + 12 fg lots
            recall.TotalInStockOnHand.Should().Be(12m);
            recall.TotalShippedQty.Should().Be(3m);
            swRecall.ElapsedMilliseconds.Should().BeLessThan(2000);

            output.WriteLine(
                $"Hotspot2 630条3级谱系查询耗时: forward={swForward.ElapsedMilliseconds}ms, backward={swBackward.ElapsedMilliseconds}ms, recall={swRecall.ElapsedMilliseconds}ms");
        }
    }

    [Fact]
    public async Task Hotspot3_WaveMerge30Orders90Lines_AutoGroupAndRelease_ShouldSortByLocationAndConserveQtyWithinSla()
    {
        using var app = new BenchmarkAppFactory();
        await app.InitializeAsync();
        var fx = await SeedBaseMasterAsync(app);

        var matA = CreateMaterial(fx, "MAT-WA", "波次物料A", MaterialControlTypes.Item);
        var matB = CreateMaterial(fx, "MAT-WB", "波次物料B", MaterialControlTypes.Item);
        var matC = CreateMaterial(fx, "MAT-WC", "波次物料C", MaterialControlTypes.Item);

        var orderInputs = new List<WaveSourceOrderInput>(30);
        const decimal expectedTotalQty = 30m * (2m + 3m + 5m); // 30 orders × 3 lines (10 qty/order) = 300

        await using (var seedScope = app.Factory.Services.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = seedScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var now = DateTime.UtcNow;

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(new List<MdMaterial> { matA, matB, matC }).ExecuteCommandAsync();
            }

            using (tenantCtx.Change(fx.TenantId))
            {
                var kernel = seedScope.ServiceProvider.GetRequiredService<IInventoryPostingKernel>();
                await kernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"wave-bench-in-{Guid.NewGuid():N}",
                    SourcePage = "wave_bench_seed",
                    SourceId = SnowFlakeSingle.Instance.NextId(),
                    SourceNo = "WAVE-SEED-IN",
                    Action = "inbound",
                    Commands =
                    [
                        PostingCommand.In(new InventoryDimensionKey(matA.Id, fx.WarehouseId, fx.LocAId, string.Empty), 1000m, InventoryChangeTypes.OtherInbound),
                        PostingCommand.In(new InventoryDimensionKey(matB.Id, fx.WarehouseId, fx.LocBId, string.Empty), 1000m, InventoryChangeTypes.OtherInbound),
                        PostingCommand.In(new InventoryDimensionKey(matC.Id, fx.WarehouseId, fx.LocCId, string.Empty), 1000m, InventoryChangeTypes.OtherInbound)
                    ]
                });
            }

            // 批量准备 30 张已审核销售订单，共 90 条明细行，故意倒序指定 C -> B -> A 库位以验证拣货路径排序
            var headers = new List<WmsSalOrderHeader>(30);
            var lines = new List<WmsSalOrderLine>(90);
            var routes = new[] { "R-NORTH", "R-SOUTH", "R-EAST" };
            var carriers = new[] { "SF", "JD", "EMS" };

            for (var i = 0; i < 30; i++)
            {
                var headerId = SnowFlakeSingle.Instance.NextId();
                headers.Add(new WmsSalOrderHeader
                {
                    Id = headerId,
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    DocNo = $"SO-BM-{i + 1:000}",
                    DocType = SalesDocTypes.Order,
                    DocStatus = DocStatuses.Audited,
                    Progress = DocProgresses.NotStarted,
                    PartnerId = fx.CustomerId,
                    WarehouseId = fx.WarehouseId,
                    OrderDate = now.Date,
                    AuditedBy = fx.AdminUserId,
                    AuditedAt = now,
                    CreatedBy = fx.AdminUserId,
                    CreatedAt = now,
                    UpdatedBy = fx.AdminUserId,
                    UpdatedAt = now
                });

                lines.Add(new WmsSalOrderLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = headerId,
                    Sort = 10,
                    MaterialId = matC.Id,
                    UomId = fx.UomId,
                    Qty = 5m,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocCId,
                    CreatedBy = fx.AdminUserId,
                    CreatedAt = now,
                    UpdatedBy = fx.AdminUserId,
                    UpdatedAt = now
                });
                lines.Add(new WmsSalOrderLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = headerId,
                    Sort = 20,
                    MaterialId = matB.Id,
                    UomId = fx.UomId,
                    Qty = 3m,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocBId,
                    CreatedBy = fx.AdminUserId,
                    CreatedAt = now,
                    UpdatedBy = fx.AdminUserId,
                    UpdatedAt = now
                });
                lines.Add(new WmsSalOrderLine
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = fx.TenantId,
                    OrgId = fx.OrgId,
                    HeaderId = headerId,
                    Sort = 30,
                    MaterialId = matA.Id,
                    UomId = fx.UomId,
                    Qty = 2m,
                    WarehouseId = fx.WarehouseId,
                    LocationId = fx.LocAId,
                    CreatedBy = fx.AdminUserId,
                    CreatedAt = now,
                    UpdatedBy = fx.AdminUserId,
                    UpdatedAt = now
                });

                orderInputs.Add(new WaveSourceOrderInput
                {
                    SourcePage = SalesDocTypes.Order,
                    SourceId = headerId,
                    RouteCode = routes[i % routes.Length],
                    Carrier = carriers[i % carriers.Length]
                });
            }

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(headers).ExecuteCommandAsync();
                await db.Insertable(lines).ExecuteCommandAsync();
            }
        }

        await using var execScope = app.Factory.Services.CreateAsyncScope();
        var execTenant = execScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (execTenant.Change(fx.TenantId))
        {
            var waveSvc = execScope.ServiceProvider.GetRequiredService<IWaveService>();
            var pickingSvc = execScope.ServiceProvider.GetRequiredService<IPickingService>();

            var sw = Stopwatch.StartNew();

            var waves = await waveSvc.AutoGroupAsync(new AutoGroupWaveRequest
            {
                WarehouseId = fx.WarehouseId,
                GroupBy = WaveGroupByModes.Route,
                PickStrategy = WavePickStrategies.Merge,
                Orders = orderInputs
            });

            waves.Should().HaveCount(3);
            waves.Sum(w => w.OrderCount).Should().Be(30);
            waves.Sum(w => w.TotalQty).Should().Be(expectedTotalQty);

            var releasedDetails = new List<PickListDetailDto>();
            foreach (var wave in waves)
            {
                var relWave = await waveSvc.ReleaseAsync(wave.Id, new ReleaseWaveRequest
                {
                    PickStrategy = WavePickStrategies.Merge
                });
                relWave.Status.Should().Be(WaveStatuses.Released);
                relWave.PickLists.Should().ContainSingle();

                var pickDetail = await pickingSvc.GetByIdAsync(relWave.PickLists[0].Id);
                releasedDetails.Add(pickDetail);
            }

            sw.Stop();
            output.WriteLine(
                $"Hotspot3 30单90行波次合并生成+释放耗时: elapsed={sw.ElapsedMilliseconds}ms, waves={waves.Count}, pickLists={releasedDetails.Count}");

            sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));

            var totalPickLines = 0;
            decimal totalPickPlanQty = 0m;

            foreach (var pick in releasedDetails)
            {
                pick.Status.Should().Be(PickListStatuses.Released);
                pick.Lines.Should().HaveCount(30); // 每个路线 10 单 × 3 行 = 30 行

                // 严格按库位编码升序排序且 PickSeq 连续从 1 递增
                var locationCodes = pick.Lines.Select(l => l.LocationCode).ToList();
                var sortedCodes = locationCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
                locationCodes.Should().Equal(sortedCodes, "拣货单明细行必须按库位路径升序排列");
                pick.Lines.Select(l => l.PickSeq).Should().Equal(Enumerable.Range(1, pick.Lines.Count));

                totalPickLines += pick.Lines.Count;
                totalPickPlanQty += pick.Lines.Sum(l => l.PlanQty);
            }

            totalPickLines.Should().Be(90);
            totalPickPlanQty.Should().Be(expectedTotalQty);
        }
    }
}
