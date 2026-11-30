using System.Reflection;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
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
