using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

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
        var activeColumns = plan.Columns
            .Where(c => c.Target is not null)
            .Select(c => c.Target!)
            .ToArray();

        var dynamicType = DynamicTypeBuilderHelper.BuildEntityType(
            db,
            plan.PhysicalName,
            plan.Role,
            activeColumns);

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
        foreach (var colPlan in plan.Columns)
        {
            if (colPlan.Action == ColumnDdlAction.Add && colPlan.Target is not null)
            {
                var dbCol = DynamicTypeBuilderHelper.ToDbColumnInfo(colPlan.Target);
                db.DbMaintenance.AddColumn(plan.PhysicalName, dbCol);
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

    private static string BuildUniqueIndexName(string physicalName, string columnCode)
        => $"uq_{physicalName}_{columnCode}";
}
