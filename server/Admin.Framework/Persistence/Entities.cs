using SqlSugar;

namespace Admin.Framework.Persistence;

public interface ISoftDelete
{
    bool IsDeleted { get; set; }
}

public interface ITenantScoped
{
    long TenantId { get; set; }
}

public interface IOrgScoped
{
    long OrgId { get; set; }
    long CreatedBy { get; set; }
}

public abstract class PlatformEntityBase : ISoftDelete
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "id")]
    public long Id { get; set; }

    [SugarColumn(ColumnName = "created_by")]
    public long CreatedBy { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "updated_by")]
    public long UpdatedBy { get; set; }

    [SugarColumn(ColumnName = "updated_at")]
    public DateTime UpdatedAt { get; set; }

    [SugarColumn(ColumnName = "is_deleted")]
    public bool IsDeleted { get; set; }
}

public abstract class EntityBase : PlatformEntityBase, ITenantScoped
{
    [SugarColumn(ColumnName = "tenant_id")]
    public long TenantId { get; set; }
}
