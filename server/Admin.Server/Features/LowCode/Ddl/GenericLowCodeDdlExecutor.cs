using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// 通用关系型数据库（SQL Server / MySQL / PostgreSQL）低代码 DDL 执行器。
/// </summary>
public sealed class GenericLowCodeDdlExecutor : ILowCodeDdlExecutor
{
    public Task ExecuteAsync(ISqlSugarClient db, DdlDiffResult diff, CancellationToken ct = default)
    {
        foreach (var plan in diff.TablePlans)
        {
            ct.ThrowIfCancellationRequested();

            switch (plan.Action)
            {
                case TableDdlAction.CreateTable:
                    CreateTable(db, plan);
                    break;
                case TableDdlAction.AlterTable:
                    AlterTable(db, plan);
                    break;
                case TableDdlAction.DisableTable:
                case TableDdlAction.None:
                    break;
            }
        }

        return Task.CompletedTask;
    }

    private static void CreateTable(ISqlSugarClient db, TableDdlPlan plan)
    {
        if (plan.IsSystemTable)
            return;

        var activeColumns = plan.Columns
            .Where(c => c.Target is not null)
            .Select(c => c.Target!)
            .ToArray();

        var dynamicType = DynamicTypeBuilderHelper.BuildEntityType(
            db,
            plan.PhysicalName,
            plan.Role,
            activeColumns,
            plan.HasAuditColumns);

        db.CodeFirst.InitTables(dynamicType);

        foreach (var col in activeColumns.Where(c => c.Unique))
        {
            db.DbMaintenance.CreateIndex(
                plan.PhysicalName,
                ["tenant_id", col.Code],
                BuildUniqueIndexName(plan.PhysicalName, col.Code),
                isUnique: true);
        }
    }

    private static void AlterTable(ISqlSugarClient db, TableDdlPlan plan)
    {
        if (!plan.IsSystemTable && plan.Role == LcTableRole.Header && plan.HasAuditColumns)
        {
            EnsureAuditColumnsExist(db, plan.PhysicalName);
        }

        foreach (var colPlan in plan.Columns)
        {
            if (colPlan.Action == ColumnDdlAction.Add && colPlan.Target is not null)
            {
                if (!db.DbMaintenance.IsAnyColumn(plan.PhysicalName, colPlan.Target.Code, false))
                {
                    var dbCol = DynamicTypeBuilderHelper.ToDbColumnInfo(colPlan.Target);
                    db.DbMaintenance.AddColumn(plan.PhysicalName, dbCol);
                }
            }
            else if (colPlan.RequiresColumnRebuild)
            {
                if (colPlan.Target is not null)
                {
                    var dbCol = DynamicTypeBuilderHelper.ToDbColumnInfo(colPlan.Target);
                    db.DbMaintenance.UpdateColumn(plan.PhysicalName, dbCol);
                }
                else if (colPlan.Action == ColumnDdlAction.Disable && colPlan.Existing is not null)
                {
                    var relaxed = DynamicTypeBuilderHelper.ToDbColumnInfo(
                        DynamicTypeBuilderHelper.ToCompiledColumn(colPlan.Existing) with { Required = false });
                    db.DbMaintenance.UpdateColumn(plan.PhysicalName, relaxed);
                }
            }

            if (colPlan.DropUniqueIndex)
            {
                var colCode = colPlan.Target?.Code ?? colPlan.Existing?.Code;
                if (!string.IsNullOrEmpty(colCode))
                {
                    db.DbMaintenance.DropIndex(BuildUniqueIndexName(plan.PhysicalName, colCode), plan.PhysicalName);
                }
            }

            if (colPlan.AddUniqueIndex && colPlan.Target is not null)
            {
                db.DbMaintenance.CreateIndex(
                    plan.PhysicalName,
                    ["tenant_id", colPlan.Target.Code],
                    BuildUniqueIndexName(plan.PhysicalName, colPlan.Target.Code),
                    isUnique: true);
            }
        }
    }

    private static void EnsureAuditColumnsExist(ISqlSugarClient db, string physicalName)
    {
        foreach (var (colName, propName) in new (string, string)[]
        {
            ("progress", "Progress"),
            ("doc_status", "DocStatus")
        })
        {
            if (!db.DbMaintenance.IsAnyColumn(physicalName, colName, false))
            {
                db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
                {
                    DbColumnName = colName,
                    PropertyName = propName,
                    DataType = "integer",
                    DefaultValue = "0",
                    IsNullable = false,
                    PropertyType = typeof(int)
                });
            }
        }

        if (!db.DbMaintenance.IsAnyColumn(physicalName, "no_source", false))
        {
            db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
            {
                DbColumnName = "no_source",
                PropertyName = "NoSource",
                DataType = "bit",
                DefaultValue = "0",
                IsNullable = false,
                PropertyType = typeof(bool)
            });
        }

        foreach (var (colName, propName, dataType, propType) in new (string, string, string, Type)[]
        {
            ("confirmed_by", "ConfirmedBy", "bigint", typeof(long?)),
            ("confirmed_at", "ConfirmedAt", "datetime", typeof(DateTime?)),
            ("audited_by", "AuditedBy", "bigint", typeof(long?)),
            ("audited_at", "AuditedAt", "datetime", typeof(DateTime?)),
            ("closed_by", "ClosedBy", "bigint", typeof(long?)),
            ("closed_at", "ClosedAt", "datetime", typeof(DateTime?))
        })
        {
            if (!db.DbMaintenance.IsAnyColumn(physicalName, colName, false))
            {
                db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
                {
                    DbColumnName = colName,
                    PropertyName = propName,
                    DataType = dataType,
                    IsNullable = true,
                    PropertyType = propType
                });
            }
        }
    }

    private static string BuildUniqueIndexName(string physicalName, string columnCode)
        => $"uq_{physicalName}_{columnCode}";
}
