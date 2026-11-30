using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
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
        headerCols.Should().Contain(["id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted", "row_version", "code", "old_col", "qty_text"]);
        headerCols.Should().NotContain("doc_status");

        var detailCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo_items", false)
            .Select(c => c.DbColumnName).ToList();
        detailCols.Should().Contain(["id", "tenant_id", "org_id", "row_version", "header_id", "sort", "item_name"]);

        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO lc_demo (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, row_version, code, old_col, qty_text) " +
            "VALUES (1001, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 'PO-01', 'legacy-val', '42')");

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
            "INSERT INTO lc_demo (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, row_version, doc_status, code, qty_text) " +
            "VALUES (1002, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 'PO-02', 7)");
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
                ["RowVersion"] = 1,
                ["DocStatus"] = 0,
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
}
