namespace Admin.Framework.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public string DbType { get; set; } = "Sqlite";
    public string ConnectionString { get; set; } = "Data Source=admin.db";
    public bool EnableSqlLog { get; set; }
    public int WorkerId { get; set; } = 1;
}
