namespace Admin.Framework.Auth;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class PermissionAttribute(string code) : Attribute
{
    public string Code { get; } = code;
}
