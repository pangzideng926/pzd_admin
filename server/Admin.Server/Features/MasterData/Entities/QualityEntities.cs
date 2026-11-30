using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 不良分类实体（<c>qm_defect_category</c>，树形结构，Spec §9.7）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("qm_defect_category")]
public class QmDefectCategory : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "parent_id")]
    public long ParentId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "tree_path", Length = 500)]
    public string TreePath { get; set; } = "/";

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 不良信息实体（<c>qm_defect</c>，Spec §9.7）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("qm_defect")]
public class QmDefect : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "category_id", IsNullable = true)]
    public long? CategoryId { get; set; }

    /// <summary>严重等级：critical(严重) / major(一般) / minor(轻微)。</summary>
    [SugarColumn(ColumnName = "level", Length = 16)]
    public string Level { get; set; } = DefectLevels.Minor;

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 检验项目实体（<c>qm_inspect_item</c>，Spec §9.7）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("qm_inspect_item")]
public class QmInspectItem : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>检验类型：count(计数) / measure(计量) / text(文本)。</summary>
    [SugarColumn(ColumnName = "kind", Length = 16)]
    public string Kind { get; set; } = InspectItemKinds.Count;

    [SugarColumn(ColumnName = "unit", Length = 32, IsNullable = true)]
    public string? Unit { get; set; }

    [SugarColumn(ColumnName = "std_value", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? StdValue { get; set; }

    [SugarColumn(ColumnName = "upper", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? Upper { get; set; }

    [SugarColumn(ColumnName = "lower", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? Lower { get; set; }

    [SugarColumn(ColumnName = "is_key")]
    public bool IsKey { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
