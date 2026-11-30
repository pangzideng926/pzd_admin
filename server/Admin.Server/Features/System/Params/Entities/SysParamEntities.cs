using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Params.Entities;

/// <summary>
/// 平台级参数定义实体，对应表 <c>sys_param_def</c>。
/// 参数定义由代码通过 <see cref="IParamDefinitionProvider"/> 注册并同步，不提供页面新增入口。
/// </summary>
[SugarTable("sys_param_def")]
public class SysParamDef : PlatformEntityBase
{
    /// <summary>参数唯一键（如 <c>sys.file.max_size_mb</c>）。</summary>
    [SugarColumn(ColumnName = "param_key", Length = 100)]
    public string Key { get; set; } = string.Empty;

    /// <summary>参数显示名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>所属功能模块名称。</summary>
    [SugarColumn(ColumnName = "module", Length = 64)]
    public string Module { get; set; } = string.Empty;

    /// <summary>值类型：<c>int</c> / <c>decimal</c> / <c>bool</c> / <c>string</c> / <c>enum</c>。</summary>
    [SugarColumn(ColumnName = "value_type", Length = 32)]
    public string ValueType { get; set; } = ParamValueTypes.String;

    /// <summary>系统默认值字符串表示。</summary>
    [SugarColumn(ColumnName = "default_value", Length = 500)]
    public string DefaultValue { get; set; } = string.Empty;

    /// <summary>允许覆盖的维度顺序 JSON（由细到粗，如 <c>["material","partner","category","warehouse","global"]</c>）。</summary>
    [SugarColumn(ColumnName = "scopes_json", ColumnDataType = "text")]
    public string ScopesJson { get; set; } = "[\"global\"]";

    /// <summary>枚举选项 JSON（仅 <c>ValueType == "enum"</c> 时使用）。</summary>
    [SugarColumn(ColumnName = "enum_options_json", ColumnDataType = "text", IsNullable = true)]
    public string? EnumOptionsJson { get; set; }

    /// <summary>参数用途说明。</summary>
    [SugarColumn(ColumnName = "description", Length = 500, IsNullable = true)]
    public string? Description { get; set; }
}

/// <summary>
/// 租户级参数覆盖值实体，对应表 <c>sys_param_value</c>。
/// </summary>
[SugarTable("sys_param_value")]
public class SysParamValue : EntityBase
{
    /// <summary>关联参数键。</summary>
    [SugarColumn(ColumnName = "param_key", Length = 100)]
    public string Key { get; set; } = string.Empty;

    /// <summary>覆盖维度类型：<c>material</c> / <c>partner</c> / <c>category</c> / <c>warehouse</c> / <c>global</c>。</summary>
    [SugarColumn(ColumnName = "scope_type", Length = 32)]
    public string ScopeType { get; set; } = ParamScopeTypes.Global;

    /// <summary>覆盖维度对象 ID（<c>global</c> 固定为 0）。</summary>
    [SugarColumn(ColumnName = "scope_id")]
    public long ScopeId { get; set; }

    /// <summary>覆盖值字符串表示。</summary>
    [SugarColumn(ColumnName = "param_value", Length = 500)]
    public string Value { get; set; } = string.Empty;
}
