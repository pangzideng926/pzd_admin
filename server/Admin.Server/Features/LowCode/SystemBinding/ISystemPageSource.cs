namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 系统表绑定字段元数据描述（供配置面板选择与发布校验）。
/// </summary>
public sealed record SystemFieldDescriptor(
    string Code,
    string Label,
    string DataType,
    int? Length = null,
    int? Precision = null,
    int? Scale = null,
    string Control = "input",
    bool Editable = true,
    bool Required = false,
    bool Unique = false,
    bool Filterable = false,
    bool Sortable = false);

/// <summary>
/// 系统表绑定明细表元数据描述。
/// </summary>
public sealed record SystemDetailDescriptor(
    string Code,
    string Title,
    string PhysicalTable,
    IReadOnlyList<SystemFieldDescriptor> Fields);

/// <summary>
/// 系统数据源对外描述 DTO（返回给配置面板展示与绑定）。
/// </summary>
public sealed record SystemPageSourceDescriptor(
    string Code,
    string Name,
    string Category,
    string AuditMode,
    string HeaderTable,
    IReadOnlyList<SystemDetailDescriptor> DetailTables,
    IReadOnlyList<SystemFieldDescriptor> HeaderFields,
    IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<string> StatusFields,
    IReadOnlyList<string> FilterableFields,
    IReadOnlyList<string> SortableFields);

/// <summary>
/// 可绑定的系统表数据源声明接口（Spec §7.1）。
/// </summary>
public interface ISystemPageSource
{
    string Code { get; }
    string Name { get; }

    /// <summary>单据身份：master | source | business | quality。</summary>
    string Category { get; }

    /// <summary>审核流程：none | confirmAudit。</summary>
    string AuditMode { get; }

    string HeaderTable { get; }
    IReadOnlyList<SystemDetailDescriptor> DetailTables { get; }
    IReadOnlyList<SystemFieldDescriptor> HeaderFields { get; }
    IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable { get; }
    IReadOnlyList<string> AllowedActions { get; }
    IReadOnlyList<string> StatusFields { get; }
    IReadOnlyList<string> FilterableFields { get; }
    IReadOnlyList<string> SortableFields { get; }

    SystemPageSourceDescriptor ToDescriptor()
        => new(
            Code,
            Name,
            Category,
            AuditMode,
            HeaderTable,
            DetailTables,
            HeaderFields,
            DetailFieldsByTable,
            AllowedActions,
            StatusFields,
            FilterableFields,
            SortableFields);
}
