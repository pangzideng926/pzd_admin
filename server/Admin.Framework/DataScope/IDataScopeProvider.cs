namespace Admin.Framework.DataScope;

public interface IDataScopeProvider
{
    Task<EffectiveDataScope> GetEffectiveScopeAsync(
        long userId,
        long tenantId,
        long? orgId,
        CancellationToken cancellationToken = default);
}

public sealed class DefaultDataScopeProvider : IDataScopeProvider
{
    public Task<EffectiveDataScope> GetEffectiveScopeAsync(
        long userId,
        long tenantId,
        long? orgId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(EffectiveDataScope.All());
}
