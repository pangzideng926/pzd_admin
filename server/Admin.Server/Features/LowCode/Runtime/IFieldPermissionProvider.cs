namespace Admin.Server.Features.LowCode.Runtime;

public static class FieldPermissionMode
{
    public const string Hidden = "Hidden";
    public const string ReadOnly = "ReadOnly";
    public const string Editable = "Editable";
}

/// <summary>
/// Resolves per-field permissions (Hidden / ReadOnly / Editable) for a low-code form and user.
/// Keys follow Formily paths: main field code (e.g. "order_no"), sub-table code (e.g. "items"),
/// and sub-table column path (e.g. "items.qty").
/// </summary>
public interface IFieldPermissionProvider
{
    Task<IReadOnlyDictionary<string, string>> GetFieldPermissionsAsync(
        long formId,
        long userId,
        long tenantId,
        CancellationToken ct = default);
}
