namespace Admin.Framework.Auth;

public interface IPermissionProvider
{
    Task<IReadOnlySet<string>> GetPermissionsAsync(
        long userId,
        long tenantId,
        CancellationToken cancellationToken = default);
}

public sealed class EmptyPermissionProvider : IPermissionProvider
{
    private static readonly IReadOnlySet<string> Empty = new HashSet<string>();

    public Task<IReadOnlySet<string>> GetPermissionsAsync(
        long userId,
        long tenantId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Empty);
}
