using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.Quality.Entities;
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
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using SqlSugar;

namespace Admin.Server.Persistence;

public static class DatabaseInitializer
{
    public static void Initialize(ISqlSugarClient db)
    {
        db.DbMaintenance.CreateDatabase();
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

        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            var tenantCols = db.DbMaintenance.GetColumnInfosByTableName("sys_tenant", false);
            if (!tenantCols.Any(c => string.Equals(c.DbColumnName, "enable_mes", StringComparison.OrdinalIgnoreCase)))
            {
                db.Ado.ExecuteCommand("ALTER TABLE \"sys_tenant\" ADD COLUMN \"enable_mes\" INTEGER NOT NULL DEFAULT 0");
            }
            db.Ado.ExecuteCommand(
                "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_print_request_tenant_request_id\" ON \"print_request\" (\"tenant_id\", \"request_id\") WHERE \"is_deleted\" = 0");
            db.Ado.ExecuteCommand(
                "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_sys_user_warehouse_tenant_user_wh\" ON \"sys_user_warehouse\" (\"tenant_id\", \"user_id\", \"warehouse_id\") WHERE \"is_deleted\" = 0");
        }
        else
        {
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

        MasterDataSchemaMigrator.InitializeTables(db);
        BarcodeSchemaMigrator.InitializeTables(db);
        InventorySchemaMigrator.InitializeTables(db);
        PurchaseSchemaMigrator.InitializeTables(db);
        SalesSchemaMigrator.InitializeTables(db);
        OtherScrapSchemaMigrator.InitializeTables(db);
        TransferSchemaMigrator.InitializeTables(db);
        StocktakeSchemaMigrator.InitializeTables(db);
        OpeningSchemaMigrator.InitializeTables(db);
        QualitySchemaMigrator.InitializeTables(db);
    }
}
