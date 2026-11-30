namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// Phase 3 default field permission provider: returns an empty map (all fields default to Editable).
/// Phase 4 replaces this with role-based sys_field_perm resolution.
/// </summary>
public sealed class DefaultFieldPermissionProvider : IFieldPermissionProvider
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public Task<IReadOnlyDictionary<string, string>> GetFieldPermissionsAsync(
        long formId,
        long userId,
        long tenantId,
        CancellationToken ct = default)
        => Task.FromResult(Empty);
}
