using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// DDL 变更类型常量。
/// </summary>
public static class DdlChangeTypes
{
    public const string AddTable = "AddTable";
    public const string RemoveTable = "RemoveTable";
    public const string AddColumn = "AddColumn";
    public const string RemoveColumn = "RemoveColumn";
    public const string ChangeDataType = "ChangeDataType";
    public const string WidenLength = "WidenLength";
    public const string NarrowLength = "NarrowLength";
    public const string WidenDecimal = "WidenDecimal";
    public const string NarrowDecimal = "NarrowDecimal";
    public const string RelaxRequired = "RelaxRequired";
    public const string TightenRequired = "TightenRequired";
    public const string DropUnique = "DropUnique";
    public const string AddUnique = "AddUnique";
    public const string EnableAudit = "EnableAudit";
}

/// <summary>
/// 单条 DDL 变更描述项。
/// </summary>
public sealed record DdlChangeItem(
    string TableCode,
    string TableName,
    string PhysicalName,
    string? ColumnCode,
    string? ColumnName,
    string ChangeType,
    bool IsDestructive,
    string Description,
    string? OldValue = null,
    string? NewValue = null);

public enum TableDdlAction
{
    None,
    CreateTable,
    AlterTable,
    DisableTable
}

public enum ColumnDdlAction
{
    None,
    Add,
    Alter,
    ReEnable,
    Disable
}

/// <summary>
/// 单列 DDL 执行计划。
/// </summary>
public sealed record ColumnDdlPlan(
    CompiledColumnMeta? Target,
    LcColumn? Existing,
    ColumnDdlAction Action,
    bool RequiresColumnRebuild,
    bool AddUniqueIndex,
    bool DropUniqueIndex);

/// <summary>
/// 单表 DDL 执行计划。
/// </summary>
public sealed record TableDdlPlan(
    TableDdlAction Action,
    int Role,
    string Code,
    string PhysicalName,
    string Name,
    int Sort,
    bool HasAuditColumns,
    bool AddAuditColumns,
    LcTable? ExistingTable,
    IReadOnlyList<ColumnDdlPlan> Columns,
    bool IsSystemTable = false);

/// <summary>
/// 页面整体 DDL 差异计算结果。
/// </summary>
public sealed record DdlDiffResult(
    bool HasDestructiveChanges,
    IReadOnlyList<DdlChangeItem> Changes,
    IReadOnlyList<TableDdlPlan> TablePlans);

/// <summary>
/// 根据目标页面元数据与现有物理元数据计算 DDL 变更差异。
/// </summary>
public static class DdlDiffCalculator
{
    /// <summary>计算目标页面配置与现存表/列之间的结构差异与有损标记。</summary>
    public static DdlDiffResult Calculate(
        CompiledPageMeta target,
        IReadOnlyList<LcTable> existingTables,
        IReadOnlyList<LcColumn> existingColumns,
        bool previouslyHadAudit = false)
    {
        var changes = new List<DdlChangeItem>();
        var tablePlans = new List<TableDdlPlan>();

        var columnsByTableId = existingColumns
            .GroupBy(c => c.TableId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var existingHeader = existingTables.FirstOrDefault(t => t.Role == LcTableRole.Header);
        var existingDetailsByCode = existingTables
            .Where(t => t.Role == LcTableRole.Detail)
            .ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);

        // 1. 单头表
        var headerNeedsAuditColumns = existingHeader is not null && target.HasAuditColumns && !previouslyHadAudit;
        tablePlans.Add(BuildTablePlan(
            target.HeaderTable,
            existingHeader,
            existingHeader is not null && columnsByTableId.TryGetValue(existingHeader.Id, out var headerCols)
                ? headerCols
                : [],
            headerNeedsAuditColumns,
            changes));

        // 2. 目标单身明细表
        var targetDetailCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var targetDetail in target.DetailTables)
        {
            targetDetailCodes.Add(targetDetail.Code);
            existingDetailsByCode.TryGetValue(targetDetail.Code, out var existingDetail);
            var existingDetailCols = existingDetail is not null && columnsByTableId.TryGetValue(existingDetail.Id, out var cols)
                ? cols
                : [];

            tablePlans.Add(BuildTablePlan(targetDetail, existingDetail, existingDetailCols, addAuditColumns: false, changes));
        }

        // 3. 已从配置移除但元数据中仍启用的明细表（保留物理表，标为 Disabled）
        foreach (var existingDetail in existingTables.Where(t => t.Role == LcTableRole.Detail && t.Status == LcMetaStatus.Active))
        {
            if (targetDetailCodes.Contains(existingDetail.Code))
                continue;

            changes.Add(new DdlChangeItem(
                TableCode: existingDetail.Code,
                TableName: existingDetail.Name,
                PhysicalName: existingDetail.PhysicalName,
                ColumnCode: null,
                ColumnName: null,
                ChangeType: DdlChangeTypes.RemoveTable,
                IsDestructive: true,
                Description: $"删除明细表 '{existingDetail.Name}' ({existingDetail.PhysicalName})（将标记停用并保留物理表）"));

            var existingCols = columnsByTableId.TryGetValue(existingDetail.Id, out var cols)
                ? cols
                : [];

            tablePlans.Add(new TableDdlPlan(
                Action: TableDdlAction.DisableTable,
                Role: existingDetail.Role,
                Code: existingDetail.Code,
                PhysicalName: existingDetail.PhysicalName,
                Name: existingDetail.Name,
                Sort: existingDetail.Sort,
                HasAuditColumns: false,
                AddAuditColumns: false,
                ExistingTable: existingDetail,
                Columns: existingCols.Select(c => new ColumnDdlPlan(
                    Target: null,
                    Existing: c,
                    Action: c.Status == LcMetaStatus.Active ? ColumnDdlAction.Disable : ColumnDdlAction.None,
                    RequiresColumnRebuild: false,
                    AddUniqueIndex: false,
                    DropUniqueIndex: false)).ToArray()));
        }

        return new DdlDiffResult(
            HasDestructiveChanges: changes.Any(c => c.IsDestructive),
            Changes: changes,
            TablePlans: tablePlans);
    }

    /// <summary>
    /// 计算绑定系统表页面（<c>storage == "system"</c>）的扩展列（<c>ext_*</c>）DDL 差异；
    /// 绝不创建、修改或删除系统表与系统列。
    /// </summary>
    public static DdlDiffResult CalculateSystemBindingDiff(
        PageConfig config,
        ISystemPageSource source,
        IReadOnlyList<LcTable> existingTables,
        IReadOnlyList<LcColumn> existingColumns)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(source);

        var changes = new List<DdlChangeItem>();
        var tablePlans = new List<TableDdlPlan>();

        var columnsByTableId = existingColumns
            .GroupBy(c => c.TableId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var existingHeader = existingTables.FirstOrDefault(t => t.Role == LcTableRole.Header);
        var existingDetailsByCode = existingTables
            .Where(t => t.Role == LcTableRole.Detail)
            .ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);

        // 1. 系统单头表的扩展列
        var sysHeaderFieldCodes = source.HeaderFields
            .Select(f => f.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targetHeaderExtColumns = CompileExtensionColumns(
            config.Header?.Fields ?? [],
            sysHeaderFieldCodes);

        var targetHeaderMeta = new CompiledTableMeta(
            Role: LcTableRole.Header,
            Code: "header",
            PhysicalName: source.HeaderTable,
            Name: string.IsNullOrWhiteSpace(config.Basic?.Name) ? source.Name : config.Basic.Name.Trim(),
            Sort: 0,
            HasAuditColumns: false,
            Columns: targetHeaderExtColumns);

        var existingHeaderExtCols = existingHeader is not null && columnsByTableId.TryGetValue(existingHeader.Id, out var hCols)
            ? hCols.Where(c => c.Code.StartsWith("ext_", StringComparison.OrdinalIgnoreCase)).ToList()
            : [];

        tablePlans.Add(BuildSystemTableExtensionPlan(targetHeaderMeta, existingHeader, existingHeaderExtCols, changes));

        // 2. 系统明细表的扩展列
        var sysDetailsByCode = source.DetailTables.ToDictionary(d => d.Code, StringComparer.OrdinalIgnoreCase);
        var targetDetailCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var details = config.Details ?? [];
        for (var idx = 0; idx < details.Count; idx++)
        {
            var detail = details[idx];
            if (!sysDetailsByCode.TryGetValue(detail.Code, out var sysDetail))
                continue;

            targetDetailCodes.Add(sysDetail.Code);

            var sysDetailFieldCodes = source.DetailFieldsByTable.TryGetValue(sysDetail.Code, out var sysFields)
                ? sysFields.Select(f => f.Code).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var targetDetailExtColumns = CompileExtensionColumns(detail.Fields ?? [], sysDetailFieldCodes);
            var targetDetailMeta = new CompiledTableMeta(
                Role: LcTableRole.Detail,
                Code: sysDetail.Code,
                PhysicalName: sysDetail.PhysicalTable,
                Name: string.IsNullOrWhiteSpace(detail.Title) ? sysDetail.Title : detail.Title.Trim(),
                Sort: idx + 1,
                HasAuditColumns: false,
                Columns: targetDetailExtColumns);

            existingDetailsByCode.TryGetValue(sysDetail.Code, out var existingDetail);
            var existingDetailExtCols = existingDetail is not null && columnsByTableId.TryGetValue(existingDetail.Id, out var dCols)
                ? dCols.Where(c => c.Code.StartsWith("ext_", StringComparison.OrdinalIgnoreCase)).ToList()
                : [];

            tablePlans.Add(BuildSystemTableExtensionPlan(targetDetailMeta, existingDetail, existingDetailExtCols, changes));
        }

        // 3. 若配置不再包含某明细表，仅停用其遗留的 ext_* 扩展列元数据，不删除/停用系统明细表本身
        foreach (var existingDetail in existingTables.Where(t => t.Role == LcTableRole.Detail && t.Status == LcMetaStatus.Active))
        {
            if (targetDetailCodes.Contains(existingDetail.Code))
                continue;

            var existingExtCols = columnsByTableId.TryGetValue(existingDetail.Id, out var cols)
                ? cols.Where(c => c.Code.StartsWith("ext_", StringComparison.OrdinalIgnoreCase)).ToList()
                : [];

            if (existingExtCols.Count == 0)
                continue;

            var emptyMeta = new CompiledTableMeta(
                Role: LcTableRole.Detail,
                Code: existingDetail.Code,
                PhysicalName: existingDetail.PhysicalName,
                Name: existingDetail.Name,
                Sort: existingDetail.Sort,
                HasAuditColumns: false,
                Columns: []);

            tablePlans.Add(BuildSystemTableExtensionPlan(emptyMeta, existingDetail, existingExtCols, changes));
        }

        return new DdlDiffResult(
            HasDestructiveChanges: changes.Any(c => c.IsDestructive),
            Changes: changes,
            TablePlans: tablePlans);
    }

    private static IReadOnlyList<CompiledColumnMeta> CompileExtensionColumns(
        IReadOnlyList<FieldConfig> fields,
        HashSet<string> systemFieldCodes)
    {
        var result = new List<CompiledColumnMeta>();
        var sort = 1;
        foreach (var f in fields)
        {
            if (string.IsNullOrWhiteSpace(f.Code) || systemFieldCodes.Contains(f.Code))
                continue;

            var physicalColCode = DynamicTypeBuilderHelper.ToPhysicalColumnName(f.Code, isExtension: true);
            var length = f.DataType == "string" ? (f.Length ?? 200) : (int?)null;
            var precision = f.DataType == "decimal" ? (f.Precision ?? 18) : (int?)null;
            var scale = f.DataType == "decimal" ? (f.Scale ?? (f.Precision.HasValue ? 0 : 2)) : (int?)null;
            var dictCode = string.Equals(f.Source?.Type, "dict", StringComparison.Ordinal)
                ? f.Source?.DictCode?.Trim()
                : null;

            result.Add(new CompiledColumnMeta(
                Code: physicalColCode,
                Name: string.IsNullOrWhiteSpace(f.Label) ? physicalColCode : f.Label.Trim(),
                DataType: f.DataType,
                Length: length,
                Precision: precision,
                Scale: scale,
                Required: f.Required,
                Unique: f.Unique,
                DefaultValue: null,
                DictCode: dictCode,
                Sort: sort++));
        }

        return result;
    }

    private static TableDdlPlan BuildSystemTableExtensionPlan(
        CompiledTableMeta targetTable,
        LcTable? existingTable,
        IReadOnlyList<LcColumn> existingExtColumns,
        List<DdlChangeItem> changes)
    {
        var columnPlans = DiffColumns(
            targetTable,
            existingTable?.PhysicalName ?? targetTable.PhysicalName,
            existingExtColumns,
            changes,
            out var anyStructuralAlter);

        return new TableDdlPlan(
            Action: anyStructuralAlter ? TableDdlAction.AlterTable : TableDdlAction.None,
            Role: targetTable.Role,
            Code: targetTable.Code,
            PhysicalName: existingTable?.PhysicalName ?? targetTable.PhysicalName,
            Name: targetTable.Name,
            Sort: targetTable.Sort,
            HasAuditColumns: false,
            AddAuditColumns: false,
            ExistingTable: existingTable,
            Columns: columnPlans,
            IsSystemTable: true);
    }

    private static TableDdlPlan BuildTablePlan(
        CompiledTableMeta targetTable,
        LcTable? existingTable,
        IReadOnlyList<LcColumn> existingColumns,
        bool addAuditColumns,
        List<DdlChangeItem> changes)
    {
        if (existingTable is null)
        {
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: targetTable.PhysicalName,
                ColumnCode: null,
                ColumnName: null,
                ChangeType: DdlChangeTypes.AddTable,
                IsDestructive: false,
                Description: $"新增{(targetTable.Role == LcTableRole.Header ? "单头表" : "明细表")} '{targetTable.Name}' ({targetTable.PhysicalName})"));

            var colPlans = targetTable.Columns
                .Select(c => new ColumnDdlPlan(
                    Target: c,
                    Existing: null,
                    Action: ColumnDdlAction.Add,
                    RequiresColumnRebuild: false,
                    AddUniqueIndex: c.Unique,
                    DropUniqueIndex: false))
                .ToArray();

            return new TableDdlPlan(
                Action: TableDdlAction.CreateTable,
                Role: targetTable.Role,
                Code: targetTable.Code,
                PhysicalName: targetTable.PhysicalName,
                Name: targetTable.Name,
                Sort: targetTable.Sort,
                HasAuditColumns: targetTable.HasAuditColumns,
                AddAuditColumns: false,
                ExistingTable: null,
                Columns: colPlans);
        }

        if (existingTable.Status == LcMetaStatus.Disabled)
        {
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: existingTable.PhysicalName,
                ColumnCode: null,
                ColumnName: null,
                ChangeType: DdlChangeTypes.AddTable,
                IsDestructive: false,
                Description: $"恢复明细表 '{targetTable.Name}' ({existingTable.PhysicalName})"));
        }

        var anyStructuralAlter = false;
        if (addAuditColumns)
        {
            anyStructuralAlter = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: existingTable.PhysicalName,
                ColumnCode: "doc_status",
                ColumnName: "单据状态",
                ChangeType: DdlChangeTypes.EnableAudit,
                IsDestructive: false,
                Description: $"表 '{targetTable.Name}' 启用审核流程，自动补充审核系统字段"));
        }

        var columnPlans = DiffColumns(
            targetTable,
            existingTable.PhysicalName,
            existingColumns,
            changes,
            out var columnsChanged);
        if (columnsChanged)
            anyStructuralAlter = true;

        return new TableDdlPlan(
            Action: anyStructuralAlter ? TableDdlAction.AlterTable : TableDdlAction.None,
            Role: targetTable.Role,
            Code: targetTable.Code,
            PhysicalName: existingTable.PhysicalName,
            Name: targetTable.Name,
            Sort: targetTable.Sort,
            HasAuditColumns: targetTable.HasAuditColumns,
            AddAuditColumns: addAuditColumns,
            ExistingTable: existingTable,
            Columns: columnPlans);
    }

    private static List<ColumnDdlPlan> DiffColumns(
        CompiledTableMeta targetTable,
        string physicalName,
        IReadOnlyList<LcColumn> existingColumns,
        List<DdlChangeItem> changes,
        out bool anyStructuralAlter)
    {
        anyStructuralAlter = false;
        var existingByCode = existingColumns.ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
        var columnPlans = new List<ColumnDdlPlan>();
        var targetCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var targetCol in targetTable.Columns)
        {
            targetCodes.Add(targetCol.Code);

            if (!existingByCode.TryGetValue(targetCol.Code, out var existingCol))
            {
                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: targetCol.Code,
                    ColumnName: targetCol.Name,
                    ChangeType: DdlChangeTypes.AddColumn,
                    IsDestructive: false,
                    Description: $"表 '{targetTable.Name}' 新增字段 '{targetCol.Name}' ({targetCol.Code})"));

                columnPlans.Add(new ColumnDdlPlan(
                    Target: targetCol,
                    Existing: null,
                    Action: ColumnDdlAction.Add,
                    RequiresColumnRebuild: false,
                    AddUniqueIndex: targetCol.Unique,
                    DropUniqueIndex: false));
                anyStructuralAlter = true;
                continue;
            }

            if (existingCol.Status == LcMetaStatus.Disabled)
            {
                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: targetCol.Code,
                    ColumnName: targetCol.Name,
                    ChangeType: DdlChangeTypes.AddColumn,
                    IsDestructive: false,
                    Description: $"表 '{targetTable.Name}' 恢复字段 '{targetCol.Name}' ({targetCol.Code})"));
            }

            var rebuildNeeded = DiffExistingColumn(
                targetTable,
                physicalName,
                targetCol,
                existingCol,
                changes,
                out var addUnique,
                out var dropUnique);

            var action = existingCol.Status == LcMetaStatus.Disabled
                ? ColumnDdlAction.ReEnable
                : (rebuildNeeded || addUnique || dropUnique ? ColumnDdlAction.Alter : ColumnDdlAction.None);

            if (action != ColumnDdlAction.None)
                anyStructuralAlter = true;

            columnPlans.Add(new ColumnDdlPlan(
                Target: targetCol,
                Existing: existingCol,
                Action: action,
                RequiresColumnRebuild: rebuildNeeded,
                AddUniqueIndex: addUnique,
                DropUniqueIndex: dropUnique));
        }

        // 从配置移除的字段保留物理列并标为停用
        foreach (var existingCol in existingColumns)
        {
            if (targetCodes.Contains(existingCol.Code))
                continue;

            if (existingCol.Status == LcMetaStatus.Active)
            {
                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: existingCol.Code,
                    ColumnName: existingCol.Name,
                    ChangeType: DdlChangeTypes.RemoveColumn,
                    IsDestructive: true,
                    Description: $"表 '{targetTable.Name}' 删除字段 '{existingCol.Name}' ({existingCol.Code})（将标记停用并保留物理列）"));

                var requiresRelaxRebuild = existingCol.Required;
                var dropUniqueOnDisable = existingCol.Unique;
                if (requiresRelaxRebuild || dropUniqueOnDisable)
                    anyStructuralAlter = true;

                columnPlans.Add(new ColumnDdlPlan(
                    Target: null,
                    Existing: existingCol,
                    Action: ColumnDdlAction.Disable,
                    RequiresColumnRebuild: requiresRelaxRebuild,
                    AddUniqueIndex: false,
                    DropUniqueIndex: dropUniqueOnDisable));
            }
            else
            {
                columnPlans.Add(new ColumnDdlPlan(
                    Target: null,
                    Existing: existingCol,
                    Action: ColumnDdlAction.None,
                    RequiresColumnRebuild: false,
                    AddUniqueIndex: false,
                    DropUniqueIndex: false));
            }
        }

        return columnPlans;
    }

    private static bool DiffExistingColumn(
        CompiledTableMeta targetTable,
        string physicalName,
        CompiledColumnMeta targetCol,
        LcColumn existingCol,
        List<DdlChangeItem> changes,
        out bool addUnique,
        out bool dropUnique)
    {
        var requiresRebuild = false;
        addUnique = false;
        dropUnique = false;

        if (!string.Equals(existingCol.DataType, targetCol.DataType, StringComparison.Ordinal))
        {
            requiresRebuild = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: physicalName,
                ColumnCode: targetCol.Code,
                ColumnName: targetCol.Name,
                ChangeType: DdlChangeTypes.ChangeDataType,
                IsDestructive: true,
                Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 类型变更: {existingCol.DataType} -> {targetCol.DataType}",
                OldValue: existingCol.DataType,
                NewValue: targetCol.DataType));
        }
        else if (targetCol.DataType == "string")
        {
            var oldLen = existingCol.Length ?? 200;
            var newLen = targetCol.Length ?? 200;
            if (newLen > oldLen)
            {
                requiresRebuild = true;
                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: targetCol.Code,
                    ColumnName: targetCol.Name,
                    ChangeType: DdlChangeTypes.WidenLength,
                    IsDestructive: false,
                    Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 长度扩大: {oldLen} -> {newLen}",
                    OldValue: oldLen.ToString(),
                    NewValue: newLen.ToString()));
            }
            else if (newLen < oldLen)
            {
                requiresRebuild = true;
                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: targetCol.Code,
                    ColumnName: targetCol.Name,
                    ChangeType: DdlChangeTypes.NarrowLength,
                    IsDestructive: true,
                    Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 长度缩短: {oldLen} -> {newLen}",
                    OldValue: oldLen.ToString(),
                    NewValue: newLen.ToString()));
            }
        }
        else if (targetCol.DataType == "decimal")
        {
            var oldP = existingCol.Precision ?? 18;
            var oldS = existingCol.Scale ?? 2;
            var newP = targetCol.Precision ?? 18;
            var newS = targetCol.Scale ?? 2;

            if (newP != oldP || newS != oldS)
            {
                requiresRebuild = true;
                var isSafeWiden = newP >= oldP
                    && newS >= oldS
                    && (newP - newS) >= (oldP - oldS);

                changes.Add(new DdlChangeItem(
                    TableCode: targetTable.Code,
                    TableName: targetTable.Name,
                    PhysicalName: physicalName,
                    ColumnCode: targetCol.Code,
                    ColumnName: targetCol.Name,
                    ChangeType: isSafeWiden ? DdlChangeTypes.WidenDecimal : DdlChangeTypes.NarrowDecimal,
                    IsDestructive: !isSafeWiden,
                    Description: isSafeWiden
                        ? $"字段 '{targetCol.Name}' ({targetCol.Code}) 精度扩大: ({oldP},{oldS}) -> ({newP},{newS})"
                        : $"字段 '{targetCol.Name}' ({targetCol.Code}) 精度缩小: ({oldP},{oldS}) -> ({newP},{newS})",
                    OldValue: $"({oldP},{oldS})",
                    NewValue: $"({newP},{newS})"));
            }
        }

        var effectiveOldRequired = existingCol.Status == LcMetaStatus.Active && existingCol.Required;
        if (effectiveOldRequired && !targetCol.Required)
        {
            requiresRebuild = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: physicalName,
                ColumnCode: targetCol.Code,
                ColumnName: targetCol.Name,
                ChangeType: DdlChangeTypes.RelaxRequired,
                IsDestructive: false,
                Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 取消必填限制",
                OldValue: "true",
                NewValue: "false"));
        }
        else if (!effectiveOldRequired && targetCol.Required)
        {
            requiresRebuild = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: physicalName,
                ColumnCode: targetCol.Code,
                ColumnName: targetCol.Name,
                ChangeType: DdlChangeTypes.TightenRequired,
                IsDestructive: true,
                Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 变更为必填",
                OldValue: "false",
                NewValue: "true"));
        }

        var effectiveOldUnique = existingCol.Status == LcMetaStatus.Active && existingCol.Unique;
        if (effectiveOldUnique && !targetCol.Unique)
        {
            dropUnique = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: physicalName,
                ColumnCode: targetCol.Code,
                ColumnName: targetCol.Name,
                ChangeType: DdlChangeTypes.DropUnique,
                IsDestructive: false,
                Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 取消唯一约束",
                OldValue: "true",
                NewValue: "false"));
        }
        else if (!effectiveOldUnique && targetCol.Unique)
        {
            addUnique = true;
            changes.Add(new DdlChangeItem(
                TableCode: targetTable.Code,
                TableName: targetTable.Name,
                PhysicalName: physicalName,
                ColumnCode: targetCol.Code,
                ColumnName: targetCol.Name,
                ChangeType: DdlChangeTypes.AddUnique,
                IsDestructive: true,
                Description: $"字段 '{targetCol.Name}' ({targetCol.Code}) 新增唯一约束",
                OldValue: "false",
                NewValue: "true"));
        }

        return requiresRebuild;
    }
}
