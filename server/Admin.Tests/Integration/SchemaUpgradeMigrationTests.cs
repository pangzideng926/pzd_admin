using Admin.Framework.Persistence;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;
using Admin.Server.Persistence;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

/// <summary>
/// 存量旧版 SQLite 数据库平滑升级迁移集成测试（覆盖 <c>sys_tenant.enable_mes</c>、近期新增列、新表与索引）。
/// </summary>
public sealed class SchemaUpgradeMigrationTests
{
    private static (SqliteConnection KeepAlive, SqlSugarClient Db) CreateSharedMemorySqliteDb()
    {
        var cs = $"Data Source=schema-upgrade-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var keepAlive = new SqliteConnection(cs);
        keepAlive.Open();

        var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = cs,
            IsAutoCloseConnection = true
        });

        return (keepAlive, db);
    }

    [Fact]
    public async Task InitializeAndSeed_OnLegacySqliteDatabase_ShouldUpgradeSmoothlyAndBackfillDefaults()
    {
        var (keepAlive, db) = CreateSharedMemorySqliteDb();
        using var _ = keepAlive;
        using var __ = db;

        // 1. 构造缺少近期新增列与新表的旧版 SQLite 表结构并写入存量数据
        db.Ado.ExecuteCommand("""
            CREATE TABLE "sys_tenant" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "name" TEXT NOT NULL,
                "code" TEXT NOT NULL,
                "status" INTEGER NOT NULL,
                "expire_at" TEXT NULL,
                "admin_user_id" INTEGER NULL,
                "remark" TEXT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "sys_tenant" ("id", "name", "code", "status", "expire_at", "admin_user_id", "remark", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES
                (1001, '默认租户', 'default', 1, NULL, NULL, 'legacy-default', 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0),
                (1002, '历史客户', 'legacy_corp', 1, NULL, NULL, 'legacy-tenant', 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);

            CREATE TABLE "print_template" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "code" TEXT NOT NULL,
                "name" TEXT NOT NULL,
                "paper_type" TEXT NOT NULL,
                "width" REAL NOT NULL,
                "height" REAL NOT NULL,
                "orientation" TEXT NOT NULL,
                "template_json" TEXT NOT NULL,
                "sample_data_json" TEXT NULL,
                "fields_json" TEXT NULL,
                "low_code_form_id" INTEGER NULL,
                "status" INTEGER NOT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "print_template" ("id", "code", "name", "paper_type", "width", "height", "orientation", "template_json", "status", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (2001, 'legacy_tpl', '旧版打印模板', 'A4', 210, 297, 'portrait', '{}', 1, 1001, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);

            CREATE TABLE "lc_doc_link" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "from_page" TEXT NOT NULL,
                "from_id" INTEGER NOT NULL,
                "from_line_id" INTEGER NULL,
                "to_page" TEXT NOT NULL,
                "to_id" INTEGER NOT NULL,
                "to_line_id" INTEGER NULL,
                "qty" REAL NOT NULL,
                "rule_code" TEXT NULL,
                "action" TEXT NOT NULL,
                "is_active" INTEGER NOT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "lc_doc_link" ("id", "from_page", "from_id", "from_line_id", "to_page", "to_id", "to_line_id", "qty", "rule_code", "action", "is_active", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (3001, 'pur_order', 10, 11, 'pur_receipt', 20, 21, 5, 'pur_order_to_receipt', 'convert', 1, 1001, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);

            CREATE TABLE "lc_user_columns" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "page_id" INTEGER NOT NULL,
                "page_code" TEXT NOT NULL,
                "user_id" INTEGER NOT NULL,
                "columns_json" TEXT NOT NULL,
                "show_system_fields" INTEGER NOT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "lc_user_columns" ("id", "page_id", "page_code", "user_id", "columns_json", "show_system_fields", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (4001, 1, 'demo_page', 1, '[]', 0, 1001, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);

            CREATE TABLE "sys_log_login" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "tenant_code" TEXT NOT NULL,
                "account" TEXT NOT NULL,
                "client" TEXT NOT NULL,
                "success" INTEGER NOT NULL,
                "fail_reason" TEXT NULL,
                "ip" TEXT NULL,
                "user_agent" TEXT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            CREATE TABLE "sys_log_op" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "module" TEXT NOT NULL,
                "action" TEXT NOT NULL,
                "method" TEXT NOT NULL,
                "url" TEXT NOT NULL,
                "request_params" TEXT NULL,
                "result_code" INTEGER NOT NULL,
                "elapsed_ms" INTEGER NOT NULL,
                "operator_id" INTEGER NULL,
                "operator_account" TEXT NULL,
                "ip" TEXT NULL,
                "user_agent" TEXT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            CREATE TABLE "sys_log_diff" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "table_name" TEXT NOT NULL,
                "primary_key" TEXT NULL,
                "diff_type" TEXT NOT NULL,
                "before_json" TEXT NULL,
                "after_json" TEXT NULL,
                "operator_id" INTEGER NULL,
                "operator_account" TEXT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            CREATE TABLE "inv_check_result" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "run_id" TEXT NOT NULL,
                "check_date" TEXT NOT NULL,
                "rule_code" TEXT NOT NULL,
                "status" TEXT NOT NULL,
                "material_id" INTEGER NULL,
                "warehouse_id" INTEGER NULL,
                "location_id" INTEGER NULL,
                "lot_no" TEXT NULL,
                "balance_qty" REAL NOT NULL,
                "actual_qty" REAL NOT NULL,
                "diff_qty" REAL NOT NULL,
                "direction" TEXT NULL,
                "marked_needs_check" INTEGER NOT NULL,
                "checked_at" TEXT NOT NULL,
                "trace_id" TEXT NULL,
                "detail_message" TEXT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "inv_check_result" ("id", "run_id", "check_date", "rule_code", "status", "balance_qty", "actual_qty", "diff_qty", "direction", "marked_needs_check", "checked_at", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (5001, 'RUN-LEGACY', '2026-11-30', 'C-01', 'mismatch', 10, 8, 2, 'balance_over', 1, '2026-11-30 00:00:00', 1001, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);
            """);

        // 2. 执行 DatabaseInitializer.Initialize（连续两次验证幂等性）及 DatabaseSeeder.SeedAsync
        DatabaseInitializer.Initialize(db);
        DatabaseInitializer.Initialize(db);
        await DatabaseSeeder.SeedAsync(db);

        // 3. 验证存量租户 enable_mes 列已补齐且回填为 0，并可通过 ORM 正常读写
        db.DbMaintenance.IsAnyColumn("sys_tenant", "enable_mes", false).Should().BeTrue();
        db.Ado.GetInt("SELECT COUNT(1) FROM \"sys_tenant\" WHERE \"enable_mes\" IS NULL").Should().Be(0);
        db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 1001").Should().Be(0);
        db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 1002").Should().Be(0);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var legacyTenant = await db.Queryable<SysTenant>().Where(t => t.Id == 1002).FirstAsync();
            legacyTenant.Should().NotBeNull();
            legacyTenant!.EnableMes.Should().BeFalse();
            (await MesFeatureGuard.IsTenantMesEnabledAsync(db, 1002)).Should().BeFalse();

            // 可写与可回读
            await db.Updateable<SysTenant>()
                .SetColumns(t => new SysTenant { EnableMes = true })
                .Where(t => t.Id == 1002)
                .ExecuteCommandAsync();
            (await MesFeatureGuard.IsTenantMesEnabledAsync(db, 1002)).Should().BeTrue();
            db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 1002").Should().Be(1);

            await db.Updateable<SysTenant>()
                .SetColumns(t => new SysTenant { EnableMes = false })
                .Where(t => t.Id == 1002)
                .ExecuteCommandAsync();
            (await MesFeatureGuard.IsTenantMesEnabledAsync(db, 1002)).Should().BeFalse();
        }

        // 4. 验证近期新增列与遗留数据迁移完整
        db.DbMaintenance.IsAnyColumn("print_template", "template_type", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("print_template", "required_fields_json", false).Should().BeTrue();
        db.Ado.GetString("SELECT \"template_type\" FROM \"print_template\" WHERE \"id\" = 2001").Should().Be(PrintTemplateTypes.Document);

        db.DbMaintenance.IsAnyColumn("lc_doc_link", "is_superseded", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_doc_link", "superseded_by_id", false).Should().BeTrue();
        db.Ado.GetInt("SELECT \"is_superseded\" FROM \"lc_doc_link\" WHERE \"id\" = 3001").Should().Be(0);

        db.DbMaintenance.IsAnyColumn("lc_user_columns", "show_page_summary", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("lc_user_columns", "show_total_summary", false).Should().BeTrue();

        db.DbMaintenance.IsAnyColumn("sys_log_login", "trace_id", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("sys_log_op", "trace_id", false).Should().BeTrue();
        db.DbMaintenance.IsAnyColumn("sys_log_diff", "trace_id", false).Should().BeTrue();

        db.DbMaintenance.IsAnyColumn("inv_check_result", "diff_type", false).Should().BeTrue();
        db.Ado.GetString("SELECT \"diff_type\" FROM \"inv_check_result\" WHERE \"id\" = 5001").Should().Be("balance_over");

        // 5. 验证新表与关键唯一索引齐全且可写入
        db.DbMaintenance.IsAnyTable("sys_user_warehouse", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable(OpeningTables.OpeningHeader, false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable(OpeningTables.OpeningLine, false).Should().BeTrue();
        db.DbMaintenance.IsAnyTable(OpeningTables.OpeningBarcode, false).Should().BeTrue();

        var indexNames = new List<string>();
        using (var reader = await db.Ado.GetDataReaderAsync(
            "SELECT name FROM sqlite_master WHERE type = 'index'"))
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                    indexNames.Add(reader.GetString(0));
            }
        }

        indexNames.Should().Contain("uq_sys_user_warehouse_tenant_user_wh");
        indexNames.Should().Contain("uq_print_request_tenant_request_id");
        indexNames.Should().Contain("uq_qm_mrb_review_no");
        indexNames.Should().Contain($"uq_{OpeningTables.OpeningHeader}_doc_no");

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var uw = new SysUserWarehouse
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = 1001,
                UserId = 1,
                WarehouseId = 88,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            await db.Insertable(uw).ExecuteCommandAsync();
            var reloaded = await db.Queryable<SysUserWarehouse>().Where(x => x.Id == uw.Id).FirstAsync();
            reloaded.Should().NotBeNull();
            reloaded!.WarehouseId.Should().Be(88);
        }
    }

    [Fact]
    public async Task Initialize_WhenExistingEnableMesHasNullValues_ShouldBackfillZero()
    {
        var (keepAlive, db) = CreateSharedMemorySqliteDb();
        using var _ = keepAlive;
        using var __ = db;

        // 模拟中间版本以可空列方式新增 enable_mes / is_superseded 后存量行存在 NULL 的场景
        db.Ado.ExecuteCommand("""
            CREATE TABLE "sys_tenant" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "name" TEXT NOT NULL,
                "code" TEXT NOT NULL,
                "status" INTEGER NOT NULL,
                "expire_at" TEXT NULL,
                "admin_user_id" INTEGER NULL,
                "remark" TEXT NULL,
                "enable_mes" INTEGER NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "sys_tenant" ("id", "name", "code", "status", "enable_mes", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES
                (2001, 'NULL租户', 'null_mes', 1, NULL, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0),
                (2002, '已开启租户', 'on_mes', 1, 1, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);

            CREATE TABLE "lc_doc_link" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "from_page" TEXT NOT NULL,
                "from_id" INTEGER NOT NULL,
                "from_line_id" INTEGER NULL,
                "to_page" TEXT NOT NULL,
                "to_id" INTEGER NOT NULL,
                "to_line_id" INTEGER NULL,
                "qty" REAL NOT NULL,
                "rule_code" TEXT NULL,
                "action" TEXT NOT NULL,
                "is_active" INTEGER NOT NULL,
                "is_superseded" INTEGER NULL,
                "superseded_by_id" INTEGER NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" TEXT NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" TEXT NOT NULL,
                "is_deleted" INTEGER NOT NULL
            );

            INSERT INTO "lc_doc_link" ("id", "from_page", "from_id", "to_page", "to_id", "qty", "action", "is_active", "is_superseded", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted")
            VALUES (3101, 'pur_order', 1, 'pur_receipt', 2, 10, 'convert', 1, NULL, 2001, 0, '2026-11-30 00:00:00', 0, '2026-11-30 00:00:00', 0);
            """);

        DatabaseInitializer.Initialize(db);

        db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 2001").Should().Be(0);
        db.Ado.GetInt("SELECT \"enable_mes\" FROM \"sys_tenant\" WHERE \"id\" = 2002").Should().Be(1);
        db.Ado.GetInt("SELECT COUNT(1) FROM \"sys_tenant\" WHERE \"enable_mes\" IS NULL").Should().Be(0);
        db.Ado.GetInt("SELECT \"is_superseded\" FROM \"lc_doc_link\" WHERE \"id\" = 3101").Should().Be(0);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            (await MesFeatureGuard.IsTenantMesEnabledAsync(db, 2001)).Should().BeFalse();
            (await MesFeatureGuard.IsTenantMesEnabledAsync(db, 2002)).Should().BeTrue();
        }
    }
}
