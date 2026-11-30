using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.LowCode;

public sealed class PageDdlDiffTests
{
    private sealed class MutableTestUser : ICurrentUser
    {
        public long? UserId { get; set; }
        public long? TenantId { get; set; }
        public long? OrgId { get; set; }
        public string? Account { get; set; }
        public string? Client { get; set; }
        public bool IsAuthenticated { get; set; }
        public bool IsSuperAdmin { get; set; }
        public bool IsTenantAdmin { get; set; }
        public string? Jti { get; set; }
    }

    [Fact]
    public void DdlDiffCalculator_ShouldClassifySafeAndDestructiveChangesAccurately()
    {
        var existingHeader = new LcTable
        {
            Id = 10,
            PageId = 1,
            Role = LcTableRole.Header,
            Code = "header",
            PhysicalName = "lc_po",
            Name = "采购单",
            Status = LcMetaStatus.Active
        };
        var existingDetail = new LcTable
        {
            Id = 20,
            PageId = 1,
            Role = LcTableRole.Detail,
            Code = "items",
            PhysicalName = "lc_po_items",
            Name = "明细",
            Status = LcMetaStatus.Active
        };

        var existingCols = new List<LcColumn>
        {
            new() { Id = 101, TableId = 10, Code = "title", Name = "标题", DataType = "string", Length = 50, Required = true, Unique = true, Status = LcMetaStatus.Active },
            new() { Id = 102, TableId = 10, Code = "amount", Name = "金额", DataType = "decimal", Precision = 10, Scale = 2, Required = false, Unique = false, Status = LcMetaStatus.Active },
            new() { Id = 103, TableId = 10, Code = "to_drop", Name = "旧字段", DataType = "string", Length = 50, Status = LcMetaStatus.Active },
            new() { Id = 201, TableId = 20, Code = "sku", Name = "SKU", DataType = "string", Length = 50, Status = LcMetaStatus.Active }
        };

        // 1. 安全变更：加长字符串、扩大 decimal、放宽必填、取消唯一、新增列、新增明细表、启用审核
        var safeTarget = new CompiledPageMeta(
            "po",
            HasAuditColumns: true,
            new CompiledTableMeta(LcTableRole.Header, "header", "lc_po", "采购单", 0, HasAuditColumns: true,
            [
                new("title", "标题", "string", 100, null, null, Required: false, Unique: false, null, null, 1),
                new("amount", "金额", "decimal", null, 12, 4, Required: false, Unique: false, null, null, 2),
                new("to_drop", "旧字段", "string", 50, null, null, Required: false, Unique: false, null, null, 3),
                new("memo", "备注", "text", null, null, null, Required: false, Unique: false, null, null, 4)
            ]),
            [
                new CompiledTableMeta(LcTableRole.Detail, "items", "lc_po_items", "明细", 1, HasAuditColumns: false,
                [
                    new("sku", "SKU", "string", 50, null, null, Required: false, Unique: false, null, null, 1)
                ]),
                new CompiledTableMeta(LcTableRole.Detail, "logs", "lc_po_logs", "记录", 2, HasAuditColumns: false,
                [
                    new("note", "说明", "string", 100, null, null, Required: false, Unique: false, null, null, 1)
                ])
            ]);

        var safeDiff = DdlDiffCalculator.Calculate(safeTarget, [existingHeader, existingDetail], existingCols, previouslyHadAudit: false);
        safeDiff.HasDestructiveChanges.Should().BeFalse();
        safeDiff.Changes.Select(c => c.ChangeType).Should().Contain(
        [
            DdlChangeTypes.EnableAudit,
            DdlChangeTypes.WidenLength,
            DdlChangeTypes.RelaxRequired,
            DdlChangeTypes.DropUnique,
            DdlChangeTypes.WidenDecimal,
            DdlChangeTypes.AddColumn,
            DdlChangeTypes.AddTable
        ]);

        // 2. 有损变更：改类型、缩短长度、缩小 decimal、收紧必填、新增唯一、删除字段、删除明细表
        var destructiveTarget = new CompiledPageMeta(
            "po",
            HasAuditColumns: false,
            new CompiledTableMeta(LcTableRole.Header, "header", "lc_po", "采购单", 0, HasAuditColumns: false,
            [
                new("title", "标题", "string", 30, null, null, Required: true, Unique: true, null, null, 1),
                new("amount", "金额", "int", null, null, null, Required: true, Unique: true, null, null, 2)
            ]),
            []);

        var destructiveDiff = DdlDiffCalculator.Calculate(destructiveTarget, [existingHeader, existingDetail], existingCols);
        destructiveDiff.HasDestructiveChanges.Should().BeTrue();
        destructiveDiff.Changes.Where(c => c.IsDestructive).Select(c => c.ChangeType).Should().Contain(
        [
            DdlChangeTypes.NarrowLength,
            DdlChangeTypes.ChangeDataType,
            DdlChangeTypes.TightenRequired,
            DdlChangeTypes.AddUnique,
            DdlChangeTypes.RemoveColumn,
            DdlChangeTypes.RemoveTable
        ]);
    }

    [Fact]
    public async Task SqliteExecutor_ShouldCreateAddAuditAndRebuildPreservingRowsAndDisabledColumns()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var executor = new SqliteLowCodeDdlExecutor();

        // 1. 初次建表（无审核流）
        var initialMeta = new CompiledPageMeta(
            "demo",
            HasAuditColumns: false,
            new CompiledTableMeta(LcTableRole.Header, "header", "lc_demo", "单头", 0, HasAuditColumns: false,
            [
                new("code", "编码", "string", 100, null, null, Required: true, Unique: true, null, null, 1),
                new("old_col", "旧列", "string", 50, null, null, Required: true, Unique: false, null, null, 2),
                new("qty_text", "数量文本", "string", 20, null, null, Required: false, Unique: false, null, null, 3)
            ]),
            [
                new CompiledTableMeta(LcTableRole.Detail, "items", "lc_demo_items", "明细", 1, HasAuditColumns: false,
                [
                    new("item_name", "品名", "string", 100, null, null, Required: true, Unique: false, null, null, 1)
                ])
            ]);

        var createDiff = DdlDiffCalculator.Calculate(initialMeta, [], []);
        await executor.ExecuteAsync(db, createDiff);

        var headerCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo", false)
            .Select(c => c.DbColumnName).ToList();
        headerCols.Should().Contain(["id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted", "version", "progress", "code", "old_col", "qty_text"]);
        headerCols.Should().NotContain("doc_status");

        var detailCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo_items", false)
            .Select(c => c.DbColumnName).ToList();
        detailCols.Should().Contain(["id", "tenant_id", "org_id", "version", "progress", "header_id", "sort", "item_name"]);

        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO lc_demo (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, code, old_col, qty_text) " +
            "VALUES (1001, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 'PO-01', 'legacy-val', '42')");

        // 2. 安全追加可空字段 + 启用审核流
        var existingHeader = new LcTable { Id = 1, Role = LcTableRole.Header, Code = "header", PhysicalName = "lc_demo", Name = "单头", Status = LcMetaStatus.Active };
        var existingDetail = new LcTable { Id = 2, Role = LcTableRole.Detail, Code = "items", PhysicalName = "lc_demo_items", Name = "明细", Status = LcMetaStatus.Active };
        var existingCols = new List<LcColumn>
        {
            new() { Id = 11, TableId = 1, Code = "code", Name = "编码", DataType = "string", Length = 100, Required = true, Unique = true, Status = LcMetaStatus.Active, Sort = 1 },
            new() { Id = 12, TableId = 1, Code = "old_col", Name = "旧列", DataType = "string", Length = 50, Required = true, Unique = false, Status = LcMetaStatus.Active, Sort = 2 },
            new() { Id = 13, TableId = 1, Code = "qty_text", Name = "数量文本", DataType = "string", Length = 20, Required = false, Unique = false, Status = LcMetaStatus.Active, Sort = 3 }
        };

        var addColMeta = initialMeta with
        {
            HasAuditColumns = true,
            HeaderTable = initialMeta.HeaderTable with
            {
                HasAuditColumns = true,
                Columns = [.. initialMeta.HeaderTable.Columns, new("note", "备注", "string", 200, null, null, false, false, null, null, 4)]
            }
        };
        var addColDiff = DdlDiffCalculator.Calculate(addColMeta, [existingHeader, existingDetail], existingCols, previouslyHadAudit: false);
        await executor.ExecuteAsync(db, addColDiff);

        db.DbMaintenance.IsAnyColumn("lc_demo", "note", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "doc_status", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "confirmed_by", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "audited_at", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "closed_by", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "closed_at", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_demo", "no_source", false).Should().BeTrue();

        existingCols.Add(new LcColumn { Id = 14, TableId = 1, Code = "note", Name = "备注", DataType = "string", Length = 200, Required = false, Unique = false, Status = LcMetaStatus.Active, Sort = 4 });

        // 3. 有损重建：缩短 code 长度、变更 qty_text 类型、删除 old_col（物理列保留并放宽为可空）
        var rebuildMeta = new CompiledPageMeta(
            "demo",
            HasAuditColumns: true,
            new CompiledTableMeta(LcTableRole.Header, "header", "lc_demo", "单头", 0, HasAuditColumns: true,
            [
                new("code", "编码", "string", 20, null, null, Required: true, Unique: true, null, null, 1),
                new("qty_text", "数量", "int", null, null, null, Required: false, Unique: false, null, null, 2),
                new("note", "备注", "string", 200, null, null, Required: false, Unique: false, null, null, 3)
            ]),
            [initialMeta.DetailTables[0]]);

        var rebuildDiff = DdlDiffCalculator.Calculate(rebuildMeta, [existingHeader, existingDetail], existingCols, previouslyHadAudit: true);
        rebuildDiff.HasDestructiveChanges.Should().BeTrue();
        await executor.ExecuteAsync(db, rebuildDiff);

        var afterCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo", false);
        afterCols.Should().Contain(c => c.DbColumnName == "old_col" && c.IsNullable);
        afterCols.Should().Contain(c => c.DbColumnName == "code" && c.Length == 20 && !c.IsNullable);
        afterCols.Should().Contain(c => c.DbColumnName == "doc_status");

        var row = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT id, code, old_col, qty_text, doc_status FROM lc_demo WHERE id = 1001");
        ((long)row.id).Should().Be(1001L);
        ((string)row.code).Should().Be("PO-01");
        ((string)row.old_col).Should().Be("legacy-val");
        ((long)row.qty_text).Should().Be(42L);
        ((long)row.doc_status).Should().Be(0L);

        // 忽略已停用列插入新行应正常成功
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO lc_demo (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, doc_status, no_source, code, qty_text) " +
            "VALUES (1002, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 0, 0, 'PO-02', 7)");
    }

    [Fact]
    public async Task DynamicBuilder_ShouldIntegrateWithSqlSugarQueryFilters()
    {
        using var factory = new TestWebAppFactory();
        var mutableUser = new MutableTestUser { IsAuthenticated = true, UserId = 1001, TenantId = 10, OrgId = 50 };

        using var scopedFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(services => services.AddScoped<ICurrentUser>(_ => mutableUser)));

        using var scope = scopedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var dataScopeCtx = scope.ServiceProvider.GetRequiredService<IDataScopeContext>();

        CompiledColumnMeta[] cols = [new("title", "标题", "string", 100, null, null, true, false, null, null, 1)];
        var dynType = DynamicTypeBuilderHelper.BuildEntityType(db, "lc_filter_verify", LcTableRole.Header, cols, hasAuditColumns: true);

        typeof(ITenantScoped).IsAssignableFrom(dynType).Should().BeTrue();
        typeof(IOrgScoped).IsAssignableFrom(dynType).Should().BeTrue();
        typeof(ISoftDelete).IsAssignableFrom(dynType).Should().BeTrue();

        db.CodeFirst.InitTables(dynType);

        void InsertRow(long id, long tenantId, long orgId, long createdBy, string title, bool isDeleted = false)
        {
            var obj = db.DynamicBuilder().CreateObjectByType(dynType, new Dictionary<string, object>
            {
                ["Id"] = id,
                ["TenantId"] = tenantId,
                ["OrgId"] = orgId,
                ["CreatedBy"] = createdBy,
                ["CreatedAt"] = DateTime.UtcNow,
                ["UpdatedBy"] = createdBy,
                ["UpdatedAt"] = DateTime.UtcNow,
                ["IsDeleted"] = isDeleted,
                ["Version"] = 1,
                ["Progress"] = 0,
                ["DocStatus"] = 0,
                ["NoSource"] = false,
                ["Title"] = title
            });
            db.InsertableByObject(obj).ExecuteCommand();
        }

        InsertRow(1, tenantId: 10, orgId: 50, createdBy: 1001, title: "T10-Org50-Active");
        InsertRow(2, tenantId: 10, orgId: 60, createdBy: 1002, title: "T10-Org60-OtherOrg");
        InsertRow(3, tenantId: 20, orgId: 50, createdBy: 2001, title: "T20-Org50-OtherTenant");
        InsertRow(4, tenantId: 10, orgId: 50, createdBy: 1001, title: "T10-Org50-Deleted", isDeleted: true);

        using (tenantCtx.Change(10))
        using (dataScopeCtx.Change(EffectiveDataScope.From(isAll: false, includeSelf: false, [50L])))
        {
            var dt = (System.Data.DataTable)await db.QueryableByObject(dynType).ToDataTableAsync();
            dt.Rows.Count.Should().Be(1);
            dt.Rows[0]["title"].Should().Be("T10-Org50-Active");
        }

        using (tenantCtx.Change(10))
        using (dataScopeCtx.Change(EffectiveDataScope.All()))
        {
            var dt = (System.Data.DataTable)await db.QueryableByObject(dynType).ToDataTableAsync();
            dt.Rows.Count.Should().Be(2);
        }
    }

    [Fact]
    public async Task CalculateSystemBindingDiff_ShouldOnlyDiffExtensionColumnsAndNeverTouchSystemColumns()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        db.CodeFirst.InitTables(typeof(SysDemoOrder), typeof(SysDemoOrderLine));

        var source = new DemoOrderSystemPageSource();
        var executor = new SqliteLowCodeDdlExecutor();

        var configV1 = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "demo_order_page",
                Name = "示例销售订单",
                Storage = "system",
                SystemSource = "demo_order",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Required = true },
                    new FieldConfig { Code = "customer_name", Label = "客户名称", DataType = "string", Length = 120, Control = "input", Required = true },
                    new FieldConfig { Code = "project_code", Label = "项目编码", DataType = "string", Length = 50, Control = "input" },
                    new FieldConfig { Code = "ext_priority", Label = "优先级", DataType = "int", Control = "int" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "订单明细",
                    Fields =
                    [
                        new FieldConfig { Code = "item_name", Label = "品名", DataType = "string", Length = 120, Control = "input", Required = true },
                        new FieldConfig { Code = "line_tag", Label = "行标签", DataType = "string", Length = 40, Control = "input" }
                    ]
                }
            ]
        };

        var diff1 = DdlDiffCalculator.CalculateSystemBindingDiff(configV1, source, [], []);
        diff1.HasDestructiveChanges.Should().BeFalse();
        diff1.Changes.Select(c => c.ChangeType).Should().AllBe(DdlChangeTypes.AddColumn);
        diff1.Changes.Select(c => c.ColumnCode).Should().BeEquivalentTo(["ext_project_code", "ext_priority", "ext_line_tag"]);
        diff1.TablePlans.Should().AllSatisfy(p => p.IsSystemTable.Should().BeTrue());
        diff1.TablePlans.Should().NotContain(p => p.Action == TableDdlAction.CreateTable);

        await executor.ExecuteAsync(db, diff1);

        // 写入一条已有数据并确认扩展列已加入物理表
        db.DbMaintenance.IsAnyColumn("sys_demo_order", "ext_project_code", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("sys_demo_order", "ext_priority", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("sys_demo_order_line", "ext_line_tag", false).Should().BeTrue();

        await db.Insertable(new SysDemoOrder
        {
            Id = 9001,
            TenantId = 1,
            OrgId = 1,
            OrderNo = "DO-9001",
            CustomerName = "系统客户",
            DocStatus = 1,
            Version = 1,
            Progress = 0
        }).ExecuteCommandAsync();

        // 二次变更：缩短 ext_project_code 长度、删除 ext_priority（仅对 ext_* 计算有损重建/停用，系统列 order_no 原样保留）
        var existingTables = new List<LcTable>
        {
            new() { Id = 1, Role = LcTableRole.Header, Code = "header", PhysicalName = "sys_demo_order", Name = "示例销售订单", Status = LcMetaStatus.Active },
            new() { Id = 2, Role = LcTableRole.Detail, Code = "lines", PhysicalName = "sys_demo_order_line", Name = "订单明细", Status = LcMetaStatus.Active }
        };
        var existingCols = new List<LcColumn>
        {
            new() { Id = 11, TableId = 1, Code = "ext_project_code", Name = "项目编码", DataType = "string", Length = 50, Status = LcMetaStatus.Active, Sort = 1 },
            new() { Id = 12, TableId = 1, Code = "ext_priority", Name = "优先级", DataType = "int", Status = LcMetaStatus.Active, Sort = 2 },
            new() { Id = 21, TableId = 2, Code = "ext_line_tag", Name = "行标签", DataType = "string", Length = 40, Status = LcMetaStatus.Active, Sort = 1 }
        };

        var configV2 = new PageConfig
        {
            Basic = configV1.Basic,
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Required = true },
                    new FieldConfig { Code = "project_code", Label = "项目编码", DataType = "string", Length = 24, Control = "input" }
                ]
            },
            Details = configV1.Details
        };

        var diff2 = DdlDiffCalculator.CalculateSystemBindingDiff(configV2, source, existingTables, existingCols);
        diff2.HasDestructiveChanges.Should().BeTrue();
        diff2.Changes.Select(c => c.ColumnCode).Should().BeEquivalentTo(["ext_project_code", "ext_priority"]);
        diff2.Changes.Select(c => c.ChangeType).Should().BeEquivalentTo([DdlChangeTypes.NarrowLength, DdlChangeTypes.RemoveColumn]);

        await executor.ExecuteAsync(db, diff2);

        using (db.WithoutTenantFilter())
        {
            var sysOrder = await db.Queryable<SysDemoOrder>().Where(o => o.Id == 9001).FirstAsync();
            sysOrder.OrderNo.Should().Be("DO-9001");
            sysOrder.CustomerName.Should().Be("系统客户");
        }
        db.DbMaintenance.IsAnyColumn("sys_demo_order", "ext_priority", false).Should().BeTrue();
    }

    [Fact]
    public async Task LowCodeSystemColumnsMigrator_ShouldMigrateRowVersionToVersionAndBeIdempotent()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        db.CodeFirst.InitTables(typeof(LcTable));

        // 模拟旧版低代码单头与明细物理表（使用 row_version，缺少 progress/closed_by/closed_at/no_source/doc_status）
        await db.Ado.ExecuteCommandAsync(
            "CREATE TABLE \"lc_legacy_hdr\" (" +
            "\"id\" INTEGER PRIMARY KEY, \"tenant_id\" INTEGER NOT NULL, \"org_id\" INTEGER NOT NULL, " +
            "\"is_deleted\" INTEGER NOT NULL DEFAULT 0, \"row_version\" INTEGER NOT NULL DEFAULT 1, \"title\" VARCHAR(100))");
        await db.Ado.ExecuteCommandAsync(
            "CREATE UNIQUE INDEX \"uq_lc_legacy_hdr_title\" ON \"lc_legacy_hdr\" (\"tenant_id\", \"title\") WHERE \"is_deleted\" = 0");
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO \"lc_legacy_hdr\" (\"id\", \"tenant_id\", \"org_id\", \"is_deleted\", \"row_version\", \"title\") " +
            "VALUES (100, 1, 1, 0, 5, 'legacy-row')");

        await db.Ado.ExecuteCommandAsync(
            "CREATE TABLE \"lc_legacy_dtl\" (" +
            "\"id\" INTEGER PRIMARY KEY, \"tenant_id\" INTEGER NOT NULL, \"org_id\" INTEGER NOT NULL, " +
            "\"is_deleted\" INTEGER NOT NULL DEFAULT 0, \"row_version\" INTEGER NOT NULL DEFAULT 1, " +
            "\"header_id\" INTEGER NOT NULL, \"sort\" INTEGER NOT NULL)");
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO \"lc_legacy_dtl\" (\"id\", \"tenant_id\", \"org_id\", \"is_deleted\", \"row_version\", \"header_id\", \"sort\") " +
            "VALUES (200, 1, 1, 0, 3, 100, 1)");

        var now = DateTime.UtcNow;
        await db.Insertable(new List<LcTable>
        {
            new() { Id = 1, TenantId = 1, PageId = 1, Role = LcTableRole.Header, Code = "header", PhysicalName = "lc_legacy_hdr", Name = "旧单头", CreatedAt = now, UpdatedAt = now },
            new() { Id = 2, TenantId = 1, PageId = 1, Role = LcTableRole.Detail, Code = "items", PhysicalName = "lc_legacy_dtl", Name = "旧明细", CreatedAt = now, UpdatedAt = now }
        }).ExecuteCommandAsync();

        var firstRun = await LowCodeSystemColumnsMigrator.MigrateAsync(db);
        firstRun.Should().Be(2);

        var hdrCols = db.DbMaintenance.GetColumnInfosByTableName("lc_legacy_hdr", false).Select(c => c.DbColumnName).ToList();
        hdrCols.Should().Contain(["version", "progress", "doc_status", "closed_by", "closed_at", "no_source"]);
        hdrCols.Should().NotContain("row_version");

        var dtlCols = db.DbMaintenance.GetColumnInfosByTableName("lc_legacy_dtl", false).Select(c => c.DbColumnName).ToList();
        dtlCols.Should().Contain(["version", "progress"]);
        dtlCols.Should().NotContain("row_version");

        var migratedHdr = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT version, progress, doc_status, no_source, title FROM lc_legacy_hdr WHERE id = 100");
        ((long)migratedHdr.version).Should().Be(5L);
        ((long)migratedHdr.progress).Should().Be(0L);
        ((long)migratedHdr.doc_status).Should().Be(0L);
        ((long)migratedHdr.no_source).Should().Be(0L);
        ((string)migratedHdr.title).Should().Be("legacy-row");

        var migratedDtl = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT version, progress FROM lc_legacy_dtl WHERE id = 200");
        ((long)migratedDtl.version).Should().Be(3L);
        ((long)migratedDtl.progress).Should().Be(0L);

        // 二次迁移完全幂等
        var secondRun = await LowCodeSystemColumnsMigrator.MigrateAsync(db);
        secondRun.Should().Be(0);

        // 验证重建表回退路径也可无损重命名并保留唯一索引
        await db.Ado.ExecuteCommandAsync("ALTER TABLE \"lc_legacy_hdr\" RENAME COLUMN \"version\" TO \"row_version\"");
        await LowCodeSystemColumnsMigrator.RebuildSqliteTableRenamingColumnAsync(db, "lc_legacy_hdr", "row_version", "version");
        var afterFallbackCols = db.DbMaintenance.GetColumnInfosByTableName("lc_legacy_hdr", false).Select(c => c.DbColumnName).ToList();
        afterFallbackCols.Should().Contain("version").And.NotContain("row_version");
        var afterFallbackRow = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT version, title FROM lc_legacy_hdr WHERE id = 100");
        ((long)afterFallbackRow.version).Should().Be(5L);
        ((string)afterFallbackRow.title).Should().Be("legacy-row");
    }
}
