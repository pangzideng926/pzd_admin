using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.LowCode;

public sealed class LowCodeMetaAndDdlTests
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
    public void ValidateDesign_ShouldRejectInvalidCodesReservedColumnsDictAndBounds()
    {
        const string invalidDesign = """
        {
          "layout": { "columns": 2, "labelWidth": 120 },
          "main": {
            "code": "MainTable",
            "name": "主表",
            "fields": [
              { "id": "f1", "code": "tenant_id", "label": "租户", "widget": "input", "dataType": "string", "length": 50 },
              { "id": "f2", "code": "title", "label": "标题", "widget": "input", "dataType": "string", "length": 5000 },
              { "id": "f3", "code": "title", "label": "重复", "widget": "input", "dataType": "string", "length": 0 },
              { "id": "f4", "code": "status", "label": "状态", "widget": "select", "dataType": "dict" },
              { "id": "f5", "code": "amount", "label": "金额", "widget": "number", "dataType": "decimal", "precision": 10, "scale": 12 },
              { "id": "f6", "code": "big_num", "label": "大数", "widget": "number", "dataType": "decimal", "precision": 40, "scale": 2 }
            ]
          },
          "details": [
            { "id": "d1", "code": "items", "name": "明细", "columns": [ { "id": "c1", "code": "main_id", "label": "主表ID", "widget": "input", "dataType": "int" } ] },
            { "id": "d2", "code": "items", "name": "重复明细", "columns": [] }
          ]
        }
        """;

        var failures = LowCodeMetaValidator.Validate("123_bad_form", invalidDesign, out _);

        failures.Should().Contain(f => f.PropertyName == "code");
        failures.Should().Contain(f => f.PropertyName == "designJson.main.code");
        failures.Should().Contain(f => f.ErrorMessage.Contains("tenant_id"));
        failures.Should().Contain(f => f.ErrorMessage.Contains("main_id"));
        failures.Should().Contain(f => f.ErrorMessage.Contains("重复"));
        failures.Should().Contain(f => f.PropertyName.EndsWith(".dictCode", StringComparison.Ordinal));
        failures.Should().Contain(f => f.PropertyName.EndsWith(".scale", StringComparison.Ordinal));
        failures.Should().Contain(f => f.PropertyName.EndsWith(".precision", StringComparison.Ordinal));
        failures.Should().Contain(f => f.PropertyName.EndsWith(".length", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateDesign_ShouldCompileValidMainAndDetailMeta()
    {
        const string validDesign = """
        {
          "layout": { "columns": 2, "labelWidth": 120 },
          "main": {
            "code": "main",
            "name": "采购单",
            "fields": [
              { "id": "f1", "code": "order_no", "label": "单号", "widget": "input", "dataType": "string", "length": 64, "required": true, "unique": true },
              { "id": "f2", "code": "total_amount", "label": "总金额", "widget": "number", "dataType": "decimal", "precision": 18, "scale": 2 },
              { "id": "f3", "code": "order_status", "label": "状态", "widget": "select", "dataType": "dict", "dictCode": "sys_common_status" },
              { "id": "f4", "code": "order_date", "label": "日期", "widget": "date", "dataType": "date" },
              { "id": "f5", "code": "is_urgent", "label": "加急", "widget": "switch", "dataType": "bool", "defaultValue": false },
              { "id": "f6", "code": "remark", "label": "备注", "widget": "textarea", "dataType": "text" }
            ]
          },
          "details": [
            {
              "id": "d1",
              "code": "items",
              "name": "采购明细",
              "columns": [
                { "id": "c1", "code": "sku_name", "label": "商品名称", "widget": "input", "dataType": "string", "length": 100, "required": true },
                { "id": "c2", "code": "qty", "label": "数量", "widget": "number", "dataType": "int", "required": true }
              ]
            }
          ]
        }
        """;

        var meta = LowCodeMetaValidator.ParseValidateAndCompile("purchase_order", validDesign);

        meta.MainTable.PhysicalName.Should().Be("lc_purchase_order_main");
        meta.MainTable.Columns.Should().HaveCount(6);
        meta.DetailTables.Should().ContainSingle();
        meta.DetailTables[0].PhysicalName.Should().Be("lc_purchase_order_items");
        meta.DetailTables[0].Columns.Should().HaveCount(2);
    }

    [Fact]
    public void DdlDiffCalculator_ShouldClassifySafeAndDestructiveChangesAccurately()
    {
        var existingMain = new LcTable
        {
            Id = 10,
            FormId = 1,
            Role = LcTableRole.Main,
            Code = "main",
            PhysicalName = "lc_po_main",
            Name = "主表",
            Status = LcMetaStatus.Active
        };
        var existingDetail = new LcTable
        {
            Id = 20,
            FormId = 1,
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

        // 1. Safe changes: widen length, widen decimal (10,2)->(12,4), relax required, drop unique, add column, add new detail
        var safeTarget = new CompiledFormMeta(
            "po",
            new CompiledTableMeta(LcTableRole.Main, "main", "lc_po_main", "主表", 0,
            [
                new("title", "标题", "string", 100, null, null, Required: false, Unique: false, null, null, 1),
                new("amount", "金额", "decimal", null, 12, 4, Required: false, Unique: false, null, null, 2),
                new("to_drop", "旧字段", "string", 50, null, null, Required: false, Unique: false, null, null, 3),
                new("memo", "备注", "text", null, null, null, Required: false, Unique: false, null, null, 4)
            ]),
            [
                new CompiledTableMeta(LcTableRole.Detail, "items", "lc_po_items", "明细", 1,
                [
                    new("sku", "SKU", "string", 50, null, null, Required: false, Unique: false, null, null, 1)
                ]),
                new CompiledTableMeta(LcTableRole.Detail, "logs", "lc_po_logs", "记录", 2,
                [
                    new("note", "说明", "string", 100, null, null, Required: false, Unique: false, null, null, 1)
                ])
            ]);

        var safeDiff = DdlDiffCalculator.Calculate(safeTarget, [existingMain, existingDetail], existingCols);
        safeDiff.HasDestructiveChanges.Should().BeFalse();
        safeDiff.Changes.Select(c => c.ChangeType).Should().Contain(
        [
            DdlChangeTypes.WidenLength,
            DdlChangeTypes.RelaxRequired,
            DdlChangeTypes.DropUnique,
            DdlChangeTypes.WidenDecimal,
            DdlChangeTypes.AddColumn,
            DdlChangeTypes.AddTable
        ]);

        // 2. Destructive changes: change dataType, narrow length, narrow decimal (10,2)->(10,4), tighten required, add unique, remove column, remove detail table
        var destructiveTarget = new CompiledFormMeta(
            "po",
            new CompiledTableMeta(LcTableRole.Main, "main", "lc_po_main", "主表", 0,
            [
                new("title", "标题", "string", 30, null, null, Required: true, Unique: true, null, null, 1),
                new("amount", "金额", "int", null, null, null, Required: true, Unique: true, null, null, 2)
                // to_drop removed!
            ]),
            []); // items detail removed!

        var destructiveDiff = DdlDiffCalculator.Calculate(destructiveTarget, [existingMain, existingDetail], existingCols);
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
    public async Task SqliteExecutor_ShouldCreateAddAndRebuildPreservingRowsAndKeepingDisabledColumns()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var executor = new SqliteLowCodeDdlExecutor();

        // 1. Initial table creation (main + detail)
        var initialMeta = new CompiledFormMeta(
            "demo",
            new CompiledTableMeta(LcTableRole.Main, "main", "lc_demo_main", "主表", 0,
            [
                new("code", "编码", "string", 100, null, null, Required: true, Unique: true, null, null, 1),
                new("old_col", "旧列", "string", 50, null, null, Required: true, Unique: false, null, null, 2),
                new("qty_text", "数量文本", "string", 20, null, null, Required: false, Unique: false, null, null, 3)
            ]),
            [
                new CompiledTableMeta(LcTableRole.Detail, "items", "lc_demo_items", "明细", 1,
                [
                    new("item_name", "品名", "string", 100, null, null, Required: true, Unique: false, null, null, 1)
                ])
            ]);

        var createDiff = DdlDiffCalculator.Calculate(initialMeta, [], []);
        await executor.ExecuteAsync(db, createDiff);

        var mainCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo_main", false)
            .Select(c => c.DbColumnName).ToList();
        mainCols.Should().Contain(["id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted", "code", "old_col", "qty_text"]);

        var detailCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo_items", false)
            .Select(c => c.DbColumnName).ToList();
        detailCols.Should().Contain(["id", "tenant_id", "org_id", "main_id", "sort", "item_name"]);

        // Insert existing row
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO lc_demo_main (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, code, old_col, qty_text) " +
            "VALUES (1001, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 'PO-01', 'legacy-val', '42')");

        // 2. Add nullable column (safe ALTER TABLE ADD COLUMN)
        var existingMain = new LcTable { Id = 1, Role = LcTableRole.Main, Code = "main", PhysicalName = "lc_demo_main", Name = "主表", Status = LcMetaStatus.Active };
        var existingDetail = new LcTable { Id = 2, Role = LcTableRole.Detail, Code = "items", PhysicalName = "lc_demo_items", Name = "明细", Status = LcMetaStatus.Active };
        var existingCols = new List<LcColumn>
        {
            new() { Id = 11, TableId = 1, Code = "code", Name = "编码", DataType = "string", Length = 100, Required = true, Unique = true, Status = LcMetaStatus.Active, Sort = 1 },
            new() { Id = 12, TableId = 1, Code = "old_col", Name = "旧列", DataType = "string", Length = 50, Required = true, Unique = false, Status = LcMetaStatus.Active, Sort = 2 },
            new() { Id = 13, TableId = 1, Code = "qty_text", Name = "数量文本", DataType = "string", Length = 20, Required = false, Unique = false, Status = LcMetaStatus.Active, Sort = 3 }
        };

        var addColMeta = initialMeta with
        {
            MainTable = initialMeta.MainTable with
            {
                Columns = [.. initialMeta.MainTable.Columns, new("note", "备注", "string", 200, null, null, false, false, null, null, 4)]
            }
        };
        var addColDiff = DdlDiffCalculator.Calculate(addColMeta, [existingMain, existingDetail], existingCols);
        await executor.ExecuteAsync(db, addColDiff);

        db.DbMaintenance.IsAnyColumn("lc_demo_main", "note", false).Should().BeTrue();
        existingCols.Add(new LcColumn { Id = 14, TableId = 1, Code = "note", Name = "备注", DataType = "string", Length = 200, Required = false, Unique = false, Status = LcMetaStatus.Active, Sort = 4 });

        // 3. Destructive rebuild: narrow code length (100->20), change qty_text string->int, remove old_col (keep physical column!)
        var rebuildMeta = new CompiledFormMeta(
            "demo",
            new CompiledTableMeta(LcTableRole.Main, "main", "lc_demo_main", "主表", 0,
            [
                new("code", "编码", "string", 20, null, null, Required: true, Unique: true, null, null, 1),
                new("qty_text", "数量", "int", null, null, null, Required: false, Unique: false, null, null, 2),
                new("note", "备注", "string", 200, null, null, Required: false, Unique: false, null, null, 3)
            ]),
            [initialMeta.DetailTables[0]]);

        var rebuildDiff = DdlDiffCalculator.Calculate(rebuildMeta, [existingMain, existingDetail], existingCols);
        rebuildDiff.HasDestructiveChanges.Should().BeTrue();
        await executor.ExecuteAsync(db, rebuildDiff);

        // Verify physical column `old_col` is KEPT (and relaxed to nullable so new inserts omitting it succeed)
        var afterCols = db.DbMaintenance.GetColumnInfosByTableName("lc_demo_main", false);
        afterCols.Should().Contain(c => c.DbColumnName == "old_col" && c.IsNullable);
        afterCols.Should().Contain(c => c.DbColumnName == "code" && c.Length == 20 && !c.IsNullable);

        // Verify existing row survived table rebuild with cast value
        var row = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT id, code, old_col, qty_text FROM lc_demo_main WHERE id = 1001");
        ((long)row.id).Should().Be(1001L);
        ((string)row.code).Should().Be("PO-01");
        ((string)row.old_col).Should().Be("legacy-val");
        ((long)row.qty_text).Should().Be(42L);

        // Verify inserting a new row omitting disabled `old_col` succeeds!
        await db.Ado.ExecuteCommandAsync(
            "INSERT INTO lc_demo_main (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, code, qty_text) " +
            "VALUES (1002, 1, 10, 1, '2026-01-01', 1, '2026-01-01', 0, 'PO-02', 7)");
    }

    [Fact]
    public async Task Spec12_DynamicBuilder_QueryFilterRiskVerification()
    {
        using var factory = new TestWebAppFactory();
        var mutableUser = new MutableTestUser { IsAuthenticated = true, UserId = 1001, TenantId = 10, OrgId = 50 };

        using var scopedFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(services => services.AddScoped<ICurrentUser>(_ => mutableUser)));

        using var scope = scopedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var dataScopeCtx = scope.ServiceProvider.GetRequiredService<IDataScopeContext>();

        // 1. Documented failure mode: passing interfaces=[typeof(IOrgScoped)] with CreateProperty throws TypeLoadException
        //    because SqlSugar 5.1.4.221 DynamicBuilder.CreateProperty emits non-virtual accessors.
        var badBuilder = db.DynamicBuilder()
            .CreateClass("LcBadIfaceType", new SugarTable("lc_bad_iface"), typeof(EntityBase), [typeof(IOrgScoped)])
            .WithCache(false);
        badBuilder.CreateProperty("OrgId", typeof(long), new SugarColumn { ColumnName = "org_id" });
        var act = () => badBuilder.BuilderType();
        act.Should().Throw<TypeLoadException>();

        // 2. Verified solution: inheriting LowCodeDynamicEntityBase (EntityBase + IOrgScoped) works natively
        //    with SqlSugar QueryFilter (ISoftDelete + ITenantScoped + IOrgScoped) via db.QueryableByObject(dynType)!
        CompiledColumnMeta[] cols = [new("title", "标题", "string", 100, null, null, true, false, null, null, 1)];
        var dynType = DynamicTypeBuilderHelper.BuildEntityType(db, "lc_risk_verify", LcTableRole.Main, cols);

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
            dt.Rows.Count.Should().Be(2); // T10 Org50 + T10 Org60, excluding T20 and soft-deleted
        }
    }
}
