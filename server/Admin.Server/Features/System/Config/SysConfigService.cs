using Admin.Framework.Persistence;
using Admin.Server.Features.System.Config.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Config;

public interface ISysConfigService
{
    Task<string?> GetValueAsync(long tenantId, string key, CancellationToken cancellationToken = default);
    Task SetValueAsync(long tenantId, string key, string value, string? name = null, CancellationToken cancellationToken = default);
}

public sealed class SysConfigService(ISqlSugarClient db) : ISysConfigService
{
    public async Task<string?> GetValueAsync(long tenantId, string key, CancellationToken cancellationToken = default)
    {
        using (db.WithoutTenantFilter())
        {
            var config = await db.Queryable<SysConfig>()
                .Where(c => c.TenantId == tenantId && c.ConfigKey == key && !c.IsDeleted)
                .FirstAsync(cancellationToken);
            return config?.ConfigValue;
        }
    }

    public async Task SetValueAsync(long tenantId, string key, string value, string? name = null, CancellationToken cancellationToken = default)
    {
        using (db.WithoutTenantFilter())
        {
            var now = DateTime.UtcNow;
            var existing = await db.Queryable<SysConfig>()
                .Where(c => c.TenantId == tenantId && c.ConfigKey == key && !c.IsDeleted)
                .FirstAsync(cancellationToken);

            if (existing is not null)
            {
                existing.ConfigValue = value;
                if (!string.IsNullOrWhiteSpace(name))
                    existing.Name = name;
                existing.UpdatedAt = now;
                await db.Updateable(existing)
                    .UpdateColumns(c => new { c.ConfigValue, c.Name, c.UpdatedAt })
                    .ExecuteCommandAsync(cancellationToken);
                return;
            }

            var entity = new SysConfig
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                ConfigKey = key,
                ConfigValue = value,
                Name = name ?? key,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(entity).ExecuteCommandAsync(cancellationToken);
        }
    }
}
