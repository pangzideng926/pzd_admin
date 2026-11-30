namespace Admin.Framework.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public string DbType { get; set; } = "Sqlite";
    public string ConnectionString { get; set; } = "Data Source=admin.db";
    public bool EnableSqlLog { get; set; }
    public int WorkerId { get; set; } = 1;

    /// <summary>SQL 数据源专用只读连接字符串（可选；未配置时复用主库连接并以只读事务运行）。</summary>
    public string? ReadOnlyConnectionString { get; set; }

    /// <summary>SQL 数据源执行超时秒数（默认 5 秒）。</summary>
    public int SqlDatasourceTimeoutSeconds { get; set; } = 5;
}
