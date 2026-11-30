using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码物理表角色常量。
/// </summary>
public static class LcTableRole
{
    /// <summary>单头（主表）。</summary>
    public const int Header = 1;

    /// <summary>单身（明细表）。</summary>
    public const int Detail = 2;
}

/// <summary>
/// 低代码元数据启用状态常量。
/// </summary>
public static class LcMetaStatus
{
    /// <summary>已停用（删除字段/明细表时保留物理结构，仅标为停用）。</summary>
    public const int Disabled = 0;

    /// <summary>启用中。</summary>
    public const int Active = 1;
}

/// <summary>
/// 低代码物理表元数据实体，对应表 <c>lc_table</c>。
/// </summary>
[SugarTable("lc_table")]
public class LcTable : EntityBase
{
    /// <summary>所属低代码页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>表角色：1=单头(Header)，2=明细(Detail)。</summary>
    [SugarColumn(ColumnName = "role")]
    public int Role { get; set; } = LcTableRole.Header;

    /// <summary>表逻辑编码（单头为 header，明细为明细表编码）。</summary>
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>物理表名（单头为 <c>lc_{pageCode}</c>，明细为 <c>lc_{pageCode}_{detailCode}</c>）。</summary>
    [SugarColumn(ColumnName = "physical_name", Length = 128)]
    public string PhysicalName { get; set; } = string.Empty;

    /// <summary>表显示名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>排序号。</summary>
    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    /// <summary>元数据状态：0=停用，1=启用。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcMetaStatus.Active;
}
