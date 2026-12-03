using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Actions.Entities;
using Admin.Server.Features.System.Auth.Entities;
using Admin.Server.Features.System.Config.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Files.Entities;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Outbox.Entities;
using Admin.Server.Features.System.Params.Entities;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Stocktake.CycleCount;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using SqlSugar;

namespace Admin.Server.Persistence;

public static class DatabaseInitializer
{
    public static void Initialize(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);

        db.DbMaintenance.CreateDatabase();

        // 必须在 CodeFirst.InitTables 之前补齐存量表的新增非空列（带 DEFAULT），
        // 避免 SqlSugar CodeFirst 在旧 SQLite 表上添加无 DEFAULT 的列导致失败或遗留 NULL 值。
        EnsureLegacyColumnsBeforeInitTables(db);

        db.CodeFirst.InitTables(
            typeof(SysTenant),
            typeof(SysTenantMenu),
            typeof(SysOrg),
            typeof(SysPost),
            typeof(SysUser),
            typeof(SysUserRole),
            typeof(SysUserPost),
            typeof(SysUserWarehouse),
            typeof(SysRole),
            typeof(SysRoleMenu),
            typeof(SysRoleOrg),
            typeof(SysFieldPerm),
            typeof(SysAction),
            typeof(SysMenu),
            typeof(SysDictType),
            typeof(SysDictData),
            typeof(SysRefreshToken),
            typeof(SysConfig),
            typeof(SysOutbox),
            typeof(SysFile),
            typeof(SysFileBind),
            typeof(SysSerialRule),
            typeof(SysSerialCounter),
            typeof(SysParamDef),
            typeof(SysParamValue),
            typeof(SysTask),
            typeof(SysTaskGroup),
            typeof(SysTaskGroupMember),
            typeof(SysTaskEscalation),
            typeof(SysTaskLog),
            typeof(SysLoginLog),
            typeof(SysOpLog),
            typeof(SysExLog),
            typeof(SysDiffLog),
            typeof(LcPage),
            typeof(LcPageVersion),
            typeof(LcTable),
            typeof(LcColumn),
            typeof(LcSerialSeq),
            typeof(LcDatasource),
            typeof(LcUserScheme),
            typeof(LcUserColumns),
            typeof(LcImportMapping),
            typeof(LcImportLog),
            typeof(LcChangeLog),
            typeof(LcCommandRequest),
            typeof(LcHold),
            typeof(LcRevokeLog),
            typeof(LcOpinion),
            typeof(LcDocLink),
            typeof(LcTransition),
            typeof(LcPushLog),
            typeof(LcWritebackLog),
            typeof(SysDemoOrder),
            typeof(SysDemoOrderLine),
            typeof(PrintTemplate),
            typeof(PrintRequest));

        BackfillLegacyNullDefaults(db);
        EnsureUniqueIndexes(db);

        MasterDataSchemaMigrator.InitializeTables(db);
        BarcodeSchemaMigrator.InitializeTables(db);
        InventorySchemaMigrator.InitializeTables(db);
        PurchaseSchemaMigrator.InitializeTables(db);
        SalesSchemaMigrator.InitializeTables(db);
        PickingSchemaMigrator.InitializeTables(db);
        OtherScrapSchemaMigrator.InitializeTables(db);
        TransferSchemaMigrator.InitializeTables(db);
        StocktakeSchemaMigrator.InitializeTables(db);
        CycleCountSchemaMigrator.InitializeTables(db);
        PutawayReplenishSchemaMigrator.InitializeTables(db);
        OpeningSchemaMigrator.InitializeTables(db);
        QualitySchemaMigrator.InitializeTables(db);
        QmsEngineSchemaMigrator.InitializeTables(db);
        QmsClosedLoopSchemaMigrator.InitializeTables(db);
        QmsStageInspectionSchemaMigrator.InitializeTables(db);
        MesSchemaMigrator.InitializeTables(db);
        MesWorkOrderSchemaMigrator.InitializeTables(db);
        MesMaterialSchemaMigrator.InitializeTables(db);
        MesExecutionSchemaMigrator.InitializeTables(db);
        MesCompletionSchemaMigrator.InitializeTables(db);
        MesEquipmentSchemaMigrator.InitializeTables(db);
        PerformanceIndexMigrator.EnsureIndexes(db);
    }

    private static void EnsureLegacyColumnsBeforeInitTables(ISqlSugarClient db)
    {
        EnsureColumnIfTableExists(
            db,
            tableName: "sys_tenant",
            columnName: "enable_mes",
            sqliteAddColumnSql: "ALTER TABLE \"sys_tenant\" ADD COLUMN \"enable_mes\" INTEGER NOT NULL DEFAULT 0",
            nonSqliteColumn: new DbColumnInfo
            {
                DbColumnName = "enable_mes",
                PropertyName = nameof(SysTenant.EnableMes),
                DataType = "bit",
                DefaultValue = "0",
                IsNullable = false,
                PropertyType = typeof(bool)
            });

        EnsureColumnIfTableExists(
            db,
            tableName: "lc_doc_link",
            columnName: "is_superseded",
            sqliteAddColumnSql: "ALTER TABLE \"lc_doc_link\" ADD COLUMN \"is_superseded\" INTEGER NOT NULL DEFAULT 0",
            nonSqliteColumn: new DbColumnInfo
            {
                DbColumnName = "is_superseded",
                PropertyName = nameof(LcDocLink.IsSuperseded),
                DataType = "bit",
                DefaultValue = "0",
                IsNullable = false,
                PropertyType = typeof(bool)
            });

        EnsureColumnIfTableExists(
            db,
            tableName: "lc_doc_link",
            columnName: "superseded_by_id",
            sqliteAddColumnSql: "ALTER TABLE \"lc_doc_link\" ADD COLUMN \"superseded_by_id\" INTEGER NULL",
            nonSqliteColumn: new DbColumnInfo
            {
                DbColumnName = "superseded_by_id",
                PropertyName = nameof(LcDocLink.SupersededById),
                DataType = "bigint",
                IsNullable = true,
                PropertyType = typeof(long?)
            });

        EnsureColumnIfTableExists(
            db,
            tableName: "print_template",
            columnName: "template_type",
            sqliteAddColumnSql: $"ALTER TABLE \"print_template\" ADD COLUMN \"template_type\" VARCHAR(32) NOT NULL DEFAULT '{PrintTemplateTypes.Document}'",
            nonSqliteColumn: new DbColumnInfo
            {
                DbColumnName = "template_type",
                PropertyName = nameof(PrintTemplate.TemplateType),
                DataType = "varchar",
                Length = 32,
                DefaultValue = $"'{PrintTemplateTypes.Document}'",
                IsNullable = false,
                PropertyType = typeof(string)
            });

        EnsureColumnIfTableExists(
            db,
            tableName: "print_template",
            columnName: "required_fields_json",
            sqliteAddColumnSql: "ALTER TABLE \"print_template\" ADD COLUMN \"required_fields_json\" TEXT NULL",
            nonSqliteColumn: new DbColumnInfo
            {
                DbColumnName = "required_fields_json",
                PropertyName = nameof(PrintTemplate.RequiredFieldsJson),
                DataType = "text",
                IsNullable = true,
                PropertyType = typeof(string)
            });
    }

    private static void EnsureColumnIfTableExists(
        ISqlSugarClient db,
        string tableName,
        string columnName,
        string sqliteAddColumnSql,
        DbColumnInfo nonSqliteColumn)
    {
        if (!db.DbMaintenance.IsAnyTable(tableName, false))
        {
            return;
        }

        var cols = db.DbMaintenance.GetColumnInfosByTableName(tableName, false);
        if (cols.Any(c => string.Equals(c.DbColumnName, columnName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            db.Ado.ExecuteCommand(sqliteAddColumnSql);
            return;
        }

        db.DbMaintenance.AddColumn(tableName, nonSqliteColumn);
    }

    private static void BackfillLegacyNullDefaults(ISqlSugarClient db)
    {
        if (db.DbMaintenance.IsAnyTable("sys_tenant", false)
            && db.DbMaintenance.IsAnyColumn("sys_tenant", "enable_mes", false))
        {
            db.Ado.ExecuteCommand("UPDATE \"sys_tenant\" SET \"enable_mes\" = 0 WHERE \"enable_mes\" IS NULL");
        }

        if (db.DbMaintenance.IsAnyTable("lc_doc_link", false)
            && db.DbMaintenance.IsAnyColumn("lc_doc_link", "is_superseded", false))
        {
            db.Ado.ExecuteCommand("UPDATE \"lc_doc_link\" SET \"is_superseded\" = 0 WHERE \"is_superseded\" IS NULL");
        }

        if (db.DbMaintenance.IsAnyTable("print_template", false)
            && db.DbMaintenance.IsAnyColumn("print_template", "template_type", false))
        {
            db.Ado.ExecuteCommand(
                $"UPDATE \"print_template\" SET \"template_type\" = '{PrintTemplateTypes.Document}' WHERE \"template_type\" IS NULL");
        }
    }

    private static void EnsureUniqueIndexes(ISqlSugarClient db)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            db.Ado.ExecuteCommand(
                "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_print_request_tenant_request_id\" ON \"print_request\" (\"tenant_id\", \"request_id\") WHERE \"is_deleted\" = 0");
            db.Ado.ExecuteCommand(
                "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_sys_user_warehouse_tenant_user_wh\" ON \"sys_user_warehouse\" (\"tenant_id\", \"user_id\", \"warehouse_id\") WHERE \"is_deleted\" = 0");
            return;
        }

        if (!db.DbMaintenance.IsAnyIndex("uq_print_request_tenant_request_id"))
        {
            db.DbMaintenance.CreateIndex(
                "print_request",
                ["tenant_id", "request_id"],
                "uq_print_request_tenant_request_id",
                isUnique: true);
        }

        if (!db.DbMaintenance.IsAnyIndex("uq_sys_user_warehouse_tenant_user_wh"))
        {
            db.DbMaintenance.CreateIndex(
                "sys_user_warehouse",
                ["tenant_id", "user_id", "warehouse_id"],
                "uq_sys_user_warehouse_tenant_user_wh",
                isUnique: true);
        }
    }
}
