using System.Reflection;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Framework.Persistence;

public static class SqlSugarSetup
{
    private static int _snowFlakeInitialized;

    public static IServiceCollection AddAdminSqlSugar(this IServiceCollection services)
    {
        services.AddScoped<ISqlSugarClient>(sp =>
        {
            var dbOptions = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            var currentUser = sp.GetRequiredService<ICurrentUser>();
            var currentTenant = sp.GetRequiredService<ICurrentTenant>();
            var dataScopeContext = sp.GetRequiredService<IDataScopeContext>();
            var logQueue = sp.GetService<IBackgroundLogQueue>();
            var env = sp.GetService<IHostEnvironment>();
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("Admin.SqlSugar");

            if (Interlocked.Exchange(ref _snowFlakeInitialized, 1) == 0)
            {
                SnowFlakeSingle.WorkId = dbOptions.WorkerId;
            }

            var dbType = ParseDbType(dbOptions.DbType);
            var config = new ConnectionConfig
            {
                DbType = dbType,
                ConnectionString = dbOptions.ConnectionString,
                IsAutoCloseConnection = true,
                InitKeyType = InitKeyType.Attribute,
                ConfigureExternalServices = new ConfigureExternalServices
                {
                    EntityService = (property, column) =>
                    {
                        var nullability = new NullabilityInfoContext().Create(property);
                        if (nullability.ReadState == NullabilityState.Nullable)
                        {
                            column.IsNullable = true;
                        }
                    }
                }
            };

            var db = new SqlSugarClient(config);
            var overrideState = FilterOverrideRegistry.GetOrCreate(db);
            var filterBridge = new DynamicFilterBridge(currentUser, currentTenant, dataScopeContext, overrideState);

            ConfigureAuditAop(db, currentUser, currentTenant);
            ConfigureQueryFilters(db, filterBridge);
            ConfigureDiffLogAop(db, logQueue, currentUser, currentTenant, logger);

            if (dbOptions.EnableSqlLog || (env?.IsDevelopment() ?? false))
            {
                db.Aop.OnLogExecuting = (sql, pars) =>
                {
                    if (logger is not null && logger.IsEnabled(LogLevel.Debug))
                    {
                        var formatted = UtilMethods.GetNativeSql(sql, pars);
                        logger.LogDebug("SQL: {Sql}", formatted);
                    }
                };
            }

            return db;
        });

        return services;
    }

    private static void ConfigureAuditAop(
        SqlSugarClient db,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant)
    {
        db.Aop.DataExecuting = (oldValue, entityInfo) =>
        {
            if (entityInfo.OperationType == DataFilterType.InsertByObject)
            {
                if (entityInfo.EntityValue is PlatformEntityBase)
                {
                    switch (entityInfo.PropertyName)
                    {
                        case nameof(PlatformEntityBase.Id) when oldValue is long id && id == 0:
                            entityInfo.SetValue(SnowFlakeSingle.Instance.NextId());
                            break;
                        case nameof(PlatformEntityBase.CreatedAt) when oldValue is DateTime dt && dt == default:
                            entityInfo.SetValue(DateTime.UtcNow);
                            break;
                        case nameof(PlatformEntityBase.UpdatedAt) when oldValue is DateTime dt && dt == default:
                            entityInfo.SetValue(DateTime.UtcNow);
                            break;
                        case nameof(PlatformEntityBase.CreatedBy) when oldValue is long cb && cb == 0 && currentUser.UserId.HasValue:
                            entityInfo.SetValue(currentUser.UserId.Value);
                            break;
                        case nameof(PlatformEntityBase.UpdatedBy) when oldValue is long ub && ub == 0 && currentUser.UserId.HasValue:
                            entityInfo.SetValue(currentUser.UserId.Value);
                            break;
                    }
                }

                if (entityInfo.EntityValue is ITenantScoped
                    && entityInfo.PropertyName == nameof(ITenantScoped.TenantId)
                    && oldValue is long tid
                    && tid == 0
                    && currentTenant.TenantId.HasValue)
                {
                    entityInfo.SetValue(currentTenant.TenantId.Value);
                }
            }
            else if (entityInfo.OperationType == DataFilterType.UpdateByObject)
            {
                if (entityInfo.EntityValue is PlatformEntityBase)
                {
                    switch (entityInfo.PropertyName)
                    {
                        case nameof(PlatformEntityBase.UpdatedAt):
                            entityInfo.SetValue(DateTime.UtcNow);
                            break;
                        case nameof(PlatformEntityBase.UpdatedBy) when currentUser.UserId.HasValue:
                            entityInfo.SetValue(currentUser.UserId.Value);
                            break;
                    }
                }
            }
        };
    }

    private static void ConfigureQueryFilters(SqlSugarClient db, DynamicFilterBridge bridge)
    {
        // (a) Soft delete filter
        db.QueryFilter.AddTableFilter<ISoftDelete>(it => !it.IsDeleted);

        // (b) Dynamic tenant filter
        db.QueryFilter.AddTableFilter<ITenantScoped>(it =>
            bridge.IsTenantFilterDisabled
            || (bridge.HasTenantId && it.TenantId == bridge.TenantIdValue));

        // (c) Dynamic data scope filter
        db.QueryFilter.AddTableFilter<IOrgScoped>(it =>
            bridge.IsDataScopeBypassedOrAll
            || (bridge.HasAllowedOrgs && bridge.AllowedOrgIds.Contains(it.OrgId))
            || (bridge.IncludeSelf && bridge.HasCurrentUserId && it.CreatedBy == bridge.CurrentUserIdValue));
    }

    private static void ConfigureDiffLogAop(
        SqlSugarClient db,
        IBackgroundLogQueue? logQueue,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant,
        ILogger? logger)
    {
        if (logQueue is null)
            return;

        db.Aop.OnDiffLogEvent = diff =>
        {
            try
            {
                EmitDiffLogs(diff, logQueue, currentUser, currentTenant);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to enqueue SqlSugar diff log");
            }
        };
    }

    private static void EmitDiffLogs(
        DiffLogModel diff,
        IBackgroundLogQueue logQueue,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant)
    {
        var beforeRows = diff.BeforeData ?? [];
        var afterRows = diff.AfterData ?? [];
        var tableName = afterRows.FirstOrDefault()?.TableName ?? beforeRows.FirstOrDefault()?.TableName;

        if (string.IsNullOrWhiteSpace(tableName))
            return;

        if (tableName.StartsWith("sys_log_", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tableName, "sys_refresh_token", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var diffType = diff.DiffType switch
        {
            DiffType.insert => "Insert",
            DiffType.update => "Update",
            DiffType.delete => "Delete",
            _ => diff.DiffType.ToString()
        };

        var count = Math.Max(beforeRows.Count, afterRows.Count);
        if (count == 0)
            return;

        // Index beforeRows by PK when updating multiple rows in one command
        Dictionary<string, DiffLogTableInfo>? beforeByPk = null;
        if (diff.DiffType == DiffType.update && beforeRows.Count > 1 && afterRows.Count > 1)
        {
            beforeByPk = new Dictionary<string, DiffLogTableInfo>(StringComparer.Ordinal);
            foreach (var row in beforeRows)
            {
                var pk = ExtractPrimaryKey(row);
                if (!string.IsNullOrEmpty(pk))
                    beforeByPk.TryAdd(pk, row);
            }
        }

        var operatorId = currentUser.UserId;
        var operatorAccount = currentUser.Account;
        var fallbackTenantId = currentTenant.TenantId ?? currentUser.TenantId;
        var traceId = TraceContext.CurrentTraceId;
        var now = DateTime.UtcNow;

        for (var i = 0; i < count; i++)
        {
            var afterRow = i < afterRows.Count ? afterRows[i] : null;
            var pk = ExtractPrimaryKey(afterRow);

            DiffLogTableInfo? beforeRow = null;
            if (beforeByPk is not null && !string.IsNullOrEmpty(pk) && beforeByPk.TryGetValue(pk, out var matched))
            {
                beforeRow = matched;
            }
            else if (i < beforeRows.Count)
            {
                beforeRow = beforeRows[i];
            }

            pk ??= ExtractPrimaryKey(beforeRow);
            var tenantId = ExtractTenantId(afterRow) ?? ExtractTenantId(beforeRow) ?? fallbackTenantId;

            logQueue.Enqueue(new DiffLogEntry
            {
                TenantId = tenantId,
                TraceId = traceId,
                TableName = tableName,
                PrimaryKey = pk,
                DiffType = diffType,
                BeforeJson = SerializeDiffRow(beforeRow),
                AfterJson = SerializeDiffRow(afterRow),
                OperatorId = operatorId,
                OperatorAccount = operatorAccount,
                CreatedAt = now
            });
        }
    }

    private static string? SerializeDiffRow(DiffLogTableInfo? row)
    {
        if (row?.Columns is null || row.Columns.Count == 0)
            return null;

        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var col in row.Columns)
        {
            if (!string.IsNullOrEmpty(col.ColumnName))
            {
                dict[col.ColumnName] = col.Value;
            }
        }

        return LogSanitizer.SanitizeDictionary(dict);
    }

    private static string? ExtractPrimaryKey(DiffLogTableInfo? row)
    {
        if (row?.Columns is null)
            return null;

        var pkCol = row.Columns.FirstOrDefault(c => c.IsPrimaryKey)
            ?? row.Columns.FirstOrDefault(c => string.Equals(c.ColumnName, "id", StringComparison.OrdinalIgnoreCase));

        return pkCol?.Value?.ToString();
    }

    private static long? ExtractTenantId(DiffLogTableInfo? row)
    {
        var col = row?.Columns?.FirstOrDefault(c => string.Equals(c.ColumnName, "tenant_id", StringComparison.OrdinalIgnoreCase));
        if (col?.Value is null)
            return null;

        if (col.Value is long l)
            return l;

        return long.TryParse(col.Value.ToString(), out var parsed) ? parsed : null;
    }

    private static DbType ParseDbType(string dbType)
        => dbType.Trim().ToLowerInvariant() switch
        {
            "sqlite" => DbType.Sqlite,
            "sqlserver" or "mssql" => DbType.SqlServer,
            "mysql" => DbType.MySql,
            "postgresql" or "postgres" or "pgsql" => DbType.PostgreSQL,
            _ => throw new InvalidOperationException($"Unsupported database type: '{dbType}'.")
        };

    private sealed class DynamicFilterBridge(
        ICurrentUser currentUser,
        ICurrentTenant currentTenant,
        IDataScopeContext dataScopeContext,
        FilterOverrideState overrideState)
    {
        public bool IsTenantFilterDisabled
            => !currentTenant.IsFilterEnabled || overrideState.IsTenantFilterBypassed;

        public bool HasTenantId => currentTenant.TenantId.HasValue;
        public long TenantIdValue => currentTenant.TenantId ?? 0;

        public bool IsDataScopeBypassedOrAll
            => !dataScopeContext.IsFilterEnabled
               || overrideState.IsDataScopeFilterBypassed
               || dataScopeContext.Current.IsAll;

        public bool HasAllowedOrgs => dataScopeContext.Current.AllowedOrgIds.Count > 0;
        public IReadOnlyList<long> AllowedOrgIds => dataScopeContext.Current.AllowedOrgIds;

        public bool IncludeSelf => dataScopeContext.Current.IncludeSelf;
        public bool HasCurrentUserId => currentUser.UserId.HasValue;
        public long CurrentUserIdValue => currentUser.UserId ?? 0;
    }
}
