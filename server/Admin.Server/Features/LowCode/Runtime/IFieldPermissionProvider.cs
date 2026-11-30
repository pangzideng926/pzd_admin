namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 字段权限模式常量。
/// </summary>
public static class FieldPermissionMode
{
    public const string Hidden = "Hidden";
    public const string ReadOnly = "ReadOnly";
    public const string Editable = "Editable";
}

/// <summary>
/// 解析用户在指定低代码页面上的字段级权限（Hidden / ReadOnly / Editable）。
/// 键路径格式：单头字段 <c>header.{field}</c>，明细表字段 <c>details.{detailCode}.{field}</c>。
/// </summary>
public interface IFieldPermissionProvider
{
    Task<IReadOnlyDictionary<string, string>> GetFieldPermissionsAsync(
        long pageId,
        long userId,
        long tenantId,
        CancellationToken ct = default);
}
